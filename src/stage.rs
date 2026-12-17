//! Isolate retries and publish a completed file without replacing another job's output.
use crate::state::Job;
use sha2::{Digest, Sha256};
use std::{
    fs, io,
    os::windows::{ffi::OsStrExt, fs::MetadataExt},
    path::{Path, PathBuf},
};
use windows_sys::Win32::Storage::FileSystem::{
    FILE_ATTRIBUTE_HIDDEN, FILE_ATTRIBUTE_REPARSE_POINT, MoveFileW, SetFileAttributesW,
};
fn wide(p: &Path) -> Vec<u16> {
    p.as_os_str().encode_wide().chain(Some(0)).collect()
}
fn plain(p: &Path, dir: bool) -> io::Result<()> {
    let m = fs::symlink_metadata(p)?;
    if m.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0
        || (if dir { !m.is_dir() } else { !m.is_file() })
    {
        return Err(io::Error::other(
            "Unexpected link or folder in download workspace.",
        ));
    }
    Ok(())
}
pub fn publish(from: &Path, to: &Path) -> io::Result<PathBuf> {
    plain(from, false)?;
    if fs::metadata(from)?.len() == 0 {
        return Err(io::Error::other("Empty download."));
    }
    let stem = to
        .file_stem()
        .ok_or_else(|| io::Error::other("Missing filename."))?
        .to_string_lossy();
    let ext = to
        .extension()
        .map(|s| format!(".{}", s.to_string_lossy()))
        .unwrap_or_default();
    let src = wide(from);
    for n in 1..=10000 {
        let target = if n == 1 {
            to.to_owned()
        } else {
            to.with_file_name(format!("{stem} ({n}){ext}"))
        };
        // Windows MoveFileW fails atomically when a competing writer wins this name.
        if unsafe { MoveFileW(src.as_ptr(), wide(&target).as_ptr()) } != 0 {
            return Ok(target);
        }
        let e = io::Error::last_os_error();
        if e.kind() != io::ErrorKind::AlreadyExists {
            return Err(e);
        }
    }
    Err(io::Error::other("No available download name."))
}
pub struct Stage {
    pub dir: PathBuf,
    key: String,
}
#[derive(Clone, serde::Serialize, serde::Deserialize)]
pub struct Pending {
    pub id: usize,
    root: PathBuf,
    key: String,
}
impl Pending {
    pub fn for_job(j: &Job) -> Option<Self> {
        let root = PathBuf::from(j.options.folder());
        if !root.is_absolute() || j.url.is_empty() || j.phase == crate::state::Phase::Done {
            return None;
        }
        Some(Self {
            id: j.id,
            root,
            key: Stage::key(j).ok()?,
        })
    }
    // Only discard known unfinished artifacts in an owned directory. Never follow links.
    pub fn discard(&self) -> io::Result<()> {
        if self.key.len() != 32
            || !self.key.bytes().all(|b| b.is_ascii_hexdigit())
            || !self.root.is_absolute()
        {
            return Ok(());
        }
        let dir = self.root.join(format!(".grabbing-{}", self.key));
        if !dir.try_exists()? {
            return Ok(());
        }
        let stage = Stage {
            dir,
            key: self.key.clone(),
        };
        stage.verify()?;
        let mut keep = false;
        for entry in fs::read_dir(&stage.dir)? {
            let p = entry?.path();
            let name = p.file_name().unwrap().to_string_lossy();
            if name == ".the-grabber" {
                continue;
            }
            if name.ends_with(".part")
                || name.ends_with(".ytdl")
                || name
                    .rsplit_once(".part-Frag")
                    .is_some_and(|(_, n)| !n.is_empty() && n.bytes().all(|c| c.is_ascii_digit()))
            {
                plain(&p, false)?;
                fs::remove_file(p)?;
            } else {
                keep = true
            }
        }
        if !keep {
            fs::remove_file(stage.dir.join(".the-grabber"))?;
            fs::remove_dir(stage.dir)?;
        }
        Ok(())
    }
}
impl Stage {
    fn key(j: &Job) -> io::Result<String> {
        let mut opts = j.options.clone();
        opts.rate.clear();
        let bytes =
            serde_json::to_vec(&(crate::state::home(), j.id, &j.url, j.start, j.end, opts))?;
        let key = Sha256::digest(bytes)
            .iter()
            .take(16)
            .map(|b| format!("{b:02x}"))
            .collect::<String>();
        Ok(key)
    }
    pub fn open(j: &Job) -> io::Result<Self> {
        let key = Self::key(j)?;
        let root = Path::new(j.options.folder());
        fs::create_dir_all(root)?;
        let dir = root.join(format!(".grabbing-{key}"));
        let marker = dir.join(".the-grabber");
        match fs::create_dir(&dir) {
            Ok(()) => {
                use std::io::Write;
                fs::File::create_new(&marker)?.write_all(key.as_bytes())?;
                unsafe {
                    SetFileAttributesW(wide(&dir).as_ptr(), FILE_ATTRIBUTE_HIDDEN);
                }
            }
            Err(e) if e.kind() == io::ErrorKind::AlreadyExists => {}
            Err(e) => return Err(e),
        }
        let s = Self { dir, key };
        s.verify()?;
        Ok(s)
    }
    fn verify(&self) -> io::Result<()> {
        plain(&self.dir, true)?;
        let mark = self.dir.join(".the-grabber");
        plain(&mark, false)?;
        if fs::metadata(&mark)?.len() != self.key.len() as u64
            || fs::read(mark)? != self.key.as_bytes()
        {
            return Err(io::Error::other(
                "Download workspace belongs to another job.",
            ));
        }
        for f in fs::read_dir(&self.dir)? {
            plain(&f?.path(), false)?;
        }
        Ok(())
    }
    pub fn finish(self, file: &Path) -> io::Result<String> {
        self.verify()?;
        let name = file
            .file_name()
            .ok_or_else(|| io::Error::other("Missing filename."))?;
        if file.parent() != Some(&self.dir) || name == ".the-grabber" {
            return Err(io::Error::other("Unexpected download location."));
        }
        let result = publish(file, &self.dir.parent().unwrap().join(name))?;
        // Keep unexpected files in place. Never recursively delete a user-selected directory.
        let mark = self.dir.join(".the-grabber");
        if fs::read_dir(&self.dir)
            .is_ok_and(|mut entries| entries.all(|e| e.is_ok_and(|f| f.path() == mark)))
        {
            let _ = fs::remove_file(mark);
            let _ = fs::remove_dir(self.dir);
        }
        Ok(result.to_string_lossy().into())
    }
}
#[test]
fn resume_and_collision() {
    let d = tempfile::tempdir().unwrap();
    let mut job = Job::default();
    job.options.dir = d.path().to_string_lossy().into();
    let a = Stage::open(&job).unwrap();
    let p = a.dir.join("song.mp4");
    fs::write(&p, b"new").unwrap();
    job.options.rate = "2M".into();
    let b = Stage::open(&job).unwrap();
    assert_eq!(a.dir, b.dir);
    let old = d.path().join("song.mp4");
    fs::write(&old, b"old").unwrap();
    let dest = b.finish(&p).unwrap();
    assert!(dest.ends_with("song (2).mp4"));
    assert_eq!(fs::read(old).unwrap(), b"old");
    assert_eq!(fs::read(dest).unwrap(), b"new");
    assert!(!a.dir.exists());
}
#[test]
fn refuses_foreign_stage() {
    let d = tempfile::tempdir().unwrap();
    let mut job = Job::default();
    job.options.dir = d.path().to_string_lossy().into();
    let a = Stage::open(&job).unwrap();
    let foreign = d.path().join("other.mp4");
    fs::write(&foreign, b"keep").unwrap();
    let mark = a.dir.join(".the-grabber");
    assert!(a.finish(&foreign).is_err());
    fs::write(&mark, "wrong").unwrap();
    assert!(Stage::open(&job).is_err());
    assert_eq!(fs::read(foreign).unwrap(), b"keep");
}

#[test]
fn cleanup_preserves_unrelated_files_and_rejects_changed_marker() {
    let tmp = tempfile::tempdir().unwrap();
    let mut j = Job {
        url: "https://example.org/video".into(),
        id: 45,
        ..Default::default()
    };
    j.options.dir = tmp.path().to_string_lossy().into();
    let a = Stage::open(&j).unwrap();
    let pending = Pending::for_job(&j).unwrap();
    let part = a.dir.join("video.mp4.part");
    fs::write(&part, "unfinished").unwrap();
    let mark = a.dir.join(".the-grabber");
    fs::write(&mark, "wrong").unwrap();
    assert!(pending.discard().is_err());
    assert!(part.exists());
    fs::write(mark, a.key.as_bytes()).unwrap();
    fs::write(a.dir.join("personal.mp4"), "saved").unwrap();
    pending.discard().unwrap();
    assert!(!part.exists());
    assert_eq!(fs::read(a.dir.join("personal.mp4")).unwrap(), b"saved");
    j.id += 1;
    let b = Stage::open(&j).unwrap();
    fs::write(b.dir.join("audio.part-Frag123"), "incomplete").unwrap();
    let encoded = serde_json::to_vec(&Pending::for_job(&j).unwrap()).unwrap();
    serde_json::from_slice::<Pending>(&encoded)
        .unwrap()
        .discard()
        .unwrap();
    assert!(!b.dir.exists());
}
