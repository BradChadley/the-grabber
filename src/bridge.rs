//! The browser owns the transfer. A receipt carries only the completed local
//! media path and its byte count. No source URL, headers or session data.
use crate::state::{Job, Library, Phase, home};
use serde::{Deserialize, Serialize};
use std::{
    fs,
    io::{self, Read, Write},
    os::windows::process::CommandExt,
    path::{Path, PathBuf},
    process::Command,
};
pub const HOST: &str = if cfg!(feature = "stable-channel") {
    "app.thegrabber.win"
} else {
    "app.thegrabber.rust"
};
const ORIGIN: &str = "chrome-extension://fbiiecjceflckccnkdliobbkceeaiadp/";
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Receipt {
    path: PathBuf,
    bytes: u64,
}
impl Receipt {
    fn valid(&self) -> bool {
        let p = &self.path;
        if !matches!(p.components().next(),Some(std::path::Component::Prefix(pre)) if matches!(pre.kind(),std::path::Prefix::Disk(_)))
            || !p.is_absolute()
        {
            return false;
        }
        if !matches!(
            p.extension()
                .and_then(|s| s.to_str())
                .unwrap_or("")
                .to_ascii_lowercase()
                .as_str(),
            "mp4"
                | "m4v"
                | "mkv"
                | "webm"
                | "mp3"
                | "wav"
                | "m4a"
                | "mov"
                | "ogg"
                | "flac"
                | "opus"
                | "aac"
                | "avi"
                | "ts"
        ) {
            return false;
        }
        if p.to_string_lossy()
            .chars()
            .skip(2)
            .any(|c| c == ':' || c.is_control())
        {
            return false;
        }
        fs::symlink_metadata(p).is_ok_and(|m| m.is_file() && m.len() > 0 && m.len() == self.bytes)
    }
}
pub fn install(reg: &Path, exe: &Path) -> Result<(), String> {
    let json = serde_json::json!({"name":HOST,"description":"The Grabber Rust download receipts","path":exe,"type":"stdio","allowed_origins":[ORIGIN]});
    let file = home().join("browser-receipts.json");
    fs::write(&file, json.to_string()).map_err(|e| e.to_string())?;
    for browser in [
        r"Google\Chrome",
        r"Microsoft\Edge",
        r"BraveSoftware\Brave-Browser",
        r"Chromium",
    ] {
        let key = format!(r"HKCU\Software\{browser}\NativeMessagingHosts\{HOST}");
        if !Command::new(reg)
            .args(["add", &key, "/ve", "/t", "REG_SZ", "/d"])
            .arg(&file)
            .arg("/f")
            .creation_flags(0x08000000)
            .status()
            .is_ok_and(|s| s.success())
        {
            return Err("Could not set up browser download history.".into());
        }
    }
    Ok(())
}
fn accept(mut input: impl Read, folder: &Path) -> io::Result<()> {
    let mut header = [0u8; 4];
    input.read_exact(&mut header)?;
    let len = u32::from_le_bytes(header) as usize;
    if !(1..=16384).contains(&len) {
        return Err(io::ErrorKind::InvalidInput.into());
    }
    let mut body = vec![0; len];
    input.read_exact(&mut body)?;
    if body == br#"{"check":true}"# {
        return Ok(());
    }
    let receipt: Receipt = serde_json::from_slice(&body)?;
    if !receipt.valid() {
        return Err(io::ErrorKind::InvalidData.into());
    }
    fs::create_dir_all(folder)?;
    let mut tmp = tempfile::NamedTempFile::new_in(folder)?;
    tmp.write_all(&body)?;
    tmp.flush()?;
    let key = format!(
        "{}-{}.json",
        chrono::Utc::now().timestamp_nanos_opt().unwrap_or_default(),
        std::process::id()
    );
    tmp.persist_noclobber(folder.join(key))?;
    Ok(())
}
pub fn serve() -> bool {
    if std::env::args().nth(1).as_deref() != Some(ORIGIN) {
        return false;
    }
    let result = accept(io::stdin().lock(), &home().join("receipts"));
    let payload = serde_json::json!({"ok":result.is_ok()}).to_string();
    let mut out = io::stdout().lock();
    let _ = out.write_all(&(payload.len() as u32).to_le_bytes());
    let _ = out.write_all(payload.as_bytes());
    let _ = out.flush();
    true
}
pub fn collect(dir: &Path, lib: &mut Library) -> Vec<PathBuf> {
    let Ok(list) = fs::read_dir(dir) else {
        return vec![];
    };
    let mut receipts = vec![];
    for e in list.flatten() {
        let p = e.path();
        if p.extension().and_then(|s| s.to_str()) != Some("json")
            || !e.metadata().is_ok_and(|m| m.is_file() && m.len() <= 16384)
        {
            continue;
        }
        let Some(item) = fs::read(&p)
            .ok()
            .and_then(|b| serde_json::from_slice::<Receipt>(&b).ok())
        else {
            continue;
        };
        if !item.valid() {
            continue;
        }
        let file = item.path.to_string_lossy().to_string();
        if !lib.jobs.iter().any(|j| j.file == file) {
            lib.next += 1;
            lib.jobs.insert(
                0,
                Job {
                    id: lib.next,
                    title: item
                        .path
                        .file_stem()
                        .unwrap_or_default()
                        .to_string_lossy()
                        .into(),
                    file,
                    detail: "Saved in browser".into(),
                    phase: Phase::Done,
                    when: chrono::Utc::now().timestamp(),
                    progress: 1.,
                    bytes: item.bytes as f64,
                    ..Default::default()
                },
            );
        }
        receipts.push(p);
    }
    receipts
}
#[test]
fn receipt_only() {
    let dir = tempfile::tempdir().unwrap();
    let folder = dir.path().join("receipts");
    let path = dir.path().join("demo.mp4");
    fs::write(&path, b"1234").unwrap();
    fn submit(v: serde_json::Value, p: &Path) -> bool {
        let bytes = serde_json::to_vec(&v).unwrap();
        let mut b = (bytes.len() as u32).to_le_bytes().to_vec();
        b.extend(bytes);
        accept(&b[..], p).is_ok()
    }
    assert!(!submit(serde_json::json!({"path":path,"bytes":3}), &folder));
    assert!(!submit(
        serde_json::json!({"path":path,"bytes":4,"url":"sensitive"}),
        &folder
    ));
    assert!(submit(serde_json::json!({"path":path,"bytes":4}), &folder));
    let mut l = Library::default();
    assert_eq!(collect(&folder, &mut l).len(), 1);
    collect(&folder, &mut l);
    assert_eq!(l.jobs.len(), 1);
    assert!(l.jobs[0].url.is_empty());
}
