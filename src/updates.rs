use crate::state::home;
use sha2::{Digest, Sha256};
use std::{
    fs,
    io::{self, Read},
    path::PathBuf,
    sync::Mutex,
    time::Duration,
};
use velopack::{UpdateCheck, UpdateManager, sources::GithubSource};
type Result<T> = std::result::Result<T, Box<dyn std::error::Error + Send + Sync>>;
const STABLE: bool = cfg!(feature = "stable-channel");
const PACKAGE: &str = if STABLE {
    "TheGrabberApp"
} else {
    "TheGrabberRustApp"
};
const CHANNEL: &str = if STABLE { "win" } else { "rust" };
fn filename(version: &str) -> String {
    let suffix = if STABLE { "" } else { "-rust" };
    format!("{PACKAGE}-{version}{suffix}-full.nupkg")
}
static LOCK: Mutex<()> = Mutex::new(());
pub fn installed() -> bool {
    manager().is_some()
}
fn manager() -> Option<UpdateManager> {
    let options = velopack::UpdateOptions {
        ExplicitChannel: Some(CHANNEL.into()),
        MaximumDeltasBeforeFallback: -1,
        ..Default::default()
    };
    let src = GithubSource::new("https://github.com/BradChadley/the-grabber", None, !STABLE);
    let m = UpdateManager::new(src, Some(options), None).ok()?;
    (m.get_app_id() == PACKAGE && !m.get_is_portable()).then_some(m)
}
fn approved(a: &velopack::VelopackAsset) -> bool {
    a.Version
        .parse::<semver::Version>()
        .is_ok_and(|v| !STABLE || v.pre.is_empty())
        && a.PackageId == PACKAGE
        && a.Type.eq_ignore_ascii_case("full")
        && a.FileName == filename(&a.Version)
        && a.SHA256.len() == 64
        && a.SHA256.bytes().all(|b| b.is_ascii_hexdigit())
        && a.Size > 0
}
use crate::engine::Event;
use std::sync::mpsc::Sender;
pub fn ready() -> Option<String> {
    manager().and_then(|m| pending(&m)).map(|a| a.Version)
}
pub fn restart() -> Result<()> {
    let m = manager().ok_or("Installed copy required")?;
    let a = pending(&m).ok_or("The staged package could not be verified")?;
    m.wait_exit_then_apply_updates(a, true, true, Vec::<String>::new())?;
    Ok(())
}
fn download(m: &UpdateManager, info: &velopack::UpdateInfo, tx: Sender<Event>) -> Result<()> {
    let v = info.TargetFullRelease.Version.clone();
    let (send, recv) = std::sync::mpsc::channel::<i16>();
    let worker = std::thread::spawn(move || {
        for p in recv {
            let _ = tx.send(Event::ReleaseStatus(
                format!("Downloading {v} · {}%", p.clamp(0, 100)),
                false,
            ));
        }
    });
    let result = m.download_updates(info, Some(send));
    let _ = worker.join();
    result?;
    Ok(())
}
fn app(tx: &Sender<Event>) -> Result<String> {
    let Some(m) = manager() else {
        return Ok("Portable build".into());
    };
    if let Some(a) = pending(&m) {
        return Ok(format!("{} ready on exit", a.Version));
    }
    if let UpdateCheck::UpdateAvailable(info) = m.check_for_updates()? {
        if info.IsDowngrade || !approved(&info.TargetFullRelease) {
            return Err("Unexpected update package".into());
        }
        download(&m, &info, tx.clone())?;
        fs::write(
            home().join("pending.json"),
            serde_json::to_vec(&info.TargetFullRelease)?,
        )?;
        if pending(&m).is_none() {
            return Err("Package failed verification".into());
        }
        return Ok(format!("{} ready on exit", info.TargetFullRelease.Version));
    }
    Ok("No newer Rust release".into())
}
fn pending(m: &UpdateManager) -> Option<velopack::VelopackAsset> {
    let saved: velopack::VelopackAsset =
        serde_json::from_slice(&fs::read(home().join("pending.json")).ok()?).ok()?;
    let actual = m.get_update_pending_restart()?;
    let root = std::env::current_exe()
        .ok()?
        .parent()?
        .parent()?
        .join("packages");
    verified(&saved, &actual, &root).then_some(saved)
}
fn verified(
    saved: &velopack::VelopackAsset,
    actual: &velopack::VelopackAsset,
    root: &std::path::Path,
) -> bool {
    if !approved(saved)
        || actual.PackageId != PACKAGE
        || actual.Version != saved.Version
        || actual.FileName != saved.FileName
        || actual.Size != saved.Size
    {
        return false;
    }
    let Ok(mut f) = fs::File::open(root.join(&saved.FileName)) else {
        return false;
    };
    let mut hash = Sha256::new();
    let mut buf = [0; 65536];
    loop {
        match f.read(&mut buf) {
            Ok(0) => break,
            Ok(n) => hash.update(&buf[..n]),
            Err(_) => return false,
        }
    }
    hash.finalize()
        .iter()
        .map(|b| format!("{b:02x}"))
        .collect::<String>()
        .eq_ignore_ascii_case(&saved.SHA256)
}
pub fn apply() {
    if let Some(m) = manager() {
        if let Some(a) = pending(&m) {
            let _ = m.wait_exit_then_apply_updates(a, true, false, Vec::<String>::new());
        }
    }
}
fn now() -> i64 {
    chrono::Utc::now().timestamp()
}
fn due(name: &str, seconds: i64) -> bool {
    let p = home().join(format!("{name}.checked"));
    fs::read_to_string(p)
        .ok()
        .and_then(|s| s.parse::<i64>().ok())
        .is_none_or(|t| !(0..seconds).contains(&now().saturating_sub(t)))
}
fn mark(name: &str) {
    let _ = fs::write(home().join(format!("{name}.checked")), now().to_string());
}
fn tools() -> PathBuf {
    home().join("tools")
}
pub fn managed(name: &str) -> Option<PathBuf> {
    let tool = if name == "ffprobe" { "ffmpeg" } else { name };
    let v = fs::read_to_string(tools().join(format!("{tool}.current"))).ok()?;
    if v.len() != 64 || !v.bytes().all(|c| c.is_ascii_hexdigit()) {
        return None;
    }
    let path = tools().join(v).join(format!("{name}.exe"));
    path.is_file().then_some(path)
}
fn release(name: &str) -> Result<(&'static str, &'static str)> {
    Ok(match name {
        "yt-dlp" => ("yt-dlp/yt-dlp", "yt-dlp.exe"),
        "deno" => ("denoland/deno", "deno-x86_64-pc-windows-msvc.zip"),
        "ffmpeg" => ("yt-dlp/FFmpeg-Builds", "ffmpeg-master-latest-win64-gpl.zip"),
        _ => return Err("Unsupported helper".into()),
    })
}
fn get(url: &str) -> Result<ureq::Body> {
    let agent: ureq::Agent = ureq::Agent::config_builder()
        .timeout_global(Some(Duration::from_secs(240)))
        .https_only(true)
        .build()
        .into();
    Ok(agent
        .get(url)
        .header("User-Agent", "TheGrabberRust")
        .call()?
        .into_body())
}
fn fetch(name: &str) -> Result<()> {
    let (repo, file) = release(name)?;
    let meta = get(&format!(
        "https://api.github.com/repos/{repo}/releases/latest"
    ))?
    .with_config()
    .limit(8_000_000)
    .read_to_vec()?;
    let v: serde_json::Value = serde_json::from_slice(&meta)?;
    let a = v["assets"]
        .as_array()
        .and_then(|a| a.iter().find(|x| x["name"] == file))
        .ok_or("Missing release asset")?;
    let hash = a["digest"]
        .as_str()
        .and_then(|s| s.strip_prefix("sha256:"))
        .filter(|s| s.len() == 64 && s.bytes().all(|c| c.is_ascii_hexdigit()))
        .ok_or("Release lacks a SHA-256 digest")?;
    let url = a["browser_download_url"]
        .as_str()
        .filter(|s| s.starts_with(&format!("https://github.com/{repo}/releases/download/")))
        .ok_or("Invalid release URL")?;
    let root = tools();
    fs::create_dir_all(&root)?;
    let ready = root.join(hash);
    if !ready.join(format!("{name}.exe")).is_file() {
        let stage = root.join(format!("{hash}.stage-{}", std::process::id()));
        fs::create_dir_all(&stage)?;
        let tmp = stage.join("package.part");
        let mut source = get(url)?.into_reader().take(450_000_000);
        let mut sha = Sha256::new();
        {
            use io::Write;
            let mut out = fs::File::create(&tmp)?;
            let mut buf = [0u8; 65536];
            loop {
                let n = source.read(&mut buf)?;
                if n == 0 {
                    break;
                }
                sha.update(&buf[..n]);
                out.write_all(&buf[..n])?
            }
            out.sync_all()?;
        }
        if sha
            .finalize()
            .iter()
            .map(|b| format!("{b:02x}"))
            .collect::<String>()
            != hash
        {
            let _ = fs::remove_file(&tmp);
            return Err("Helper digest mismatch".into());
        }
        if name == "yt-dlp" {
            fs::rename(&tmp, stage.join("yt-dlp.exe"))?
        } else {
            let mut zip = zip::ZipArchive::new(fs::File::open(&tmp)?)?;
            for target in if name == "deno" {
                &["deno.exe"][..]
            } else {
                &["ffmpeg.exe", "ffprobe.exe"][..]
            } {
                let path = zip
                    .file_names()
                    .find(|n| n.rsplit('/').next() == Some(*target))
                    .ok_or("Incomplete archive")?
                    .to_owned();
                let mut entry = zip.by_name(&path)?;
                if entry.size() > 550_000_000 {
                    return Err("Unexpected archive size".into());
                }
                let mut dest = fs::File::create(stage.join(target))?;
                io::copy(&mut entry, &mut dest)?;
                dest.sync_all()?;
            }
            drop(zip);
            fs::remove_file(tmp)?;
        }
        fs::rename(stage, &ready)?;
    }
    let next = root.join(format!("{name}.next"));
    fs::write(&next, hash)?;
    fs::rename(next, root.join(format!("{name}.current")))?;
    mark(name);
    Ok(())
}
pub fn ensure(name: &str) -> Result<()> {
    if crate::engine::tool(name).is_file() {
        return Ok(());
    }
    let _guard = LOCK.lock().map_err(|_| "Update lock unavailable")?;
    if !crate::engine::tool(name).is_file() {
        fetch(name)?
    }
    Ok(())
}
pub fn refresh_engine() -> bool {
    let Ok(_guard) = LOCK.lock() else {
        return false;
    };
    if !due("retry", 3600) {
        return false;
    }
    mark("retry");
    let prev = managed("yt-dlp");
    fetch("yt-dlp").is_ok() && prev != managed("yt-dlp")
}
pub fn check(manual: bool, tx: &Sender<Event>) -> String {
    let Ok(_guard) = LOCK.try_lock() else {
        return "Already checking for updates".into();
    };
    let mut notes = vec![];
    if manual || due("app", 86400) {
        let _ = tx.send(Event::ReleaseStatus("Checking…".into(), false));
        match app(tx) {
            Ok(s) => {
                mark("app");
                let _ = tx.send(Event::ReleaseStatus(
                    s.clone(),
                    s.ends_with("ready on exit"),
                ));
                notes.push(s)
            }
            Err(_) => {
                let _ = tx.send(Event::ReleaseStatus(
                    "Could not check for updates".into(),
                    false,
                ));
                notes.push("App update unavailable".into())
            }
        }
    }
    for (name, delay) in [("yt-dlp", 86400), ("deno", 86400), ("ffmpeg", 30 * 86400)] {
        if manual || due(name, delay) {
            if !manual
                && managed(name).is_none()
                && crate::engine::tool(name).is_file()
                && !home().join(format!("{name}.checked")).exists()
            {
                mark(name);
                continue;
            }
            if let Err(e) = fetch(name) {
                notes.push(format!("{name}: {e}"))
            }
        }
    }
    notes.join("  ·  ")
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn rejects_other_channels() {
        let mut a = velopack::VelopackAsset {
            PackageId: PACKAGE.into(),
            Type: "Full".into(),
            FileName: filename("1.0.0"),
            Version: "1.0.0".into(),
            SHA256: "a".repeat(64),
            Size: 1,
            ..Default::default()
        };
        assert!(approved(&a));
        a.FileName = "wrong-channel.nupkg".into();
        assert!(!approved(&a));
        a.FileName = filename("1.0.0");
        a.PackageId = "OtherApp".into();
        assert!(!approved(&a));
    }
    #[test]
    #[ignore]
    fn helpers() {
        assert!(std::env::var_os("GRAB_RUST_DATA").is_some());
        for n in ["yt-dlp", "deno", "ffmpeg"] {
            fetch(n).unwrap();
            assert!(managed(n).is_some());
            println!("Verified {n}")
        }
        assert!(managed("ffprobe").is_some())
    }
}

#[test]
#[ignore]
fn staged_update() {
    let base = PathBuf::from(std::env::var_os("GRAB_TEST_APP").unwrap());
    let root = home();
    let packages = root.join("packages");
    fs::create_dir_all(&packages).unwrap();
    let conf = velopack::locator::VelopackLocatorConfig {
        RootAppDir: root.clone(),
        UpdateExePath: base.join("Squirrel.exe"),
        PackagesDir: packages.clone(),
        ManifestPath: base.join("sq.version"),
        CurrentBinaryDir: base.clone(),
        IsPortable: false,
    };
    let src = velopack::sources::FileSource::new(std::env::var_os("GRAB_TEST_FEED").unwrap());
    let m = UpdateManager::new(src, None, Some(conf)).unwrap();
    let UpdateCheck::UpdateAvailable(info) = m.check_for_updates().unwrap() else {
        panic!("missing package")
    };
    assert!(approved(&info.TargetFullRelease));
    let (tx, rx) = std::sync::mpsc::channel();
    download(&m, &info, tx).unwrap();
    let progress = rx
        .try_iter()
        .filter(|e| matches!(e,Event::ReleaseStatus(label,false) if label.contains("%")))
        .count();
    println!("Download progress events {progress}");
    let local = m.get_update_pending_restart().unwrap();
    assert!(verified(&info.TargetFullRelease, &local, &packages));
    let mut tampered = info.TargetFullRelease.clone();
    tampered.SHA256 = "0".repeat(64);
    assert!(!verified(&tampered, &local, &packages));
    println!(
        "Verified {} to {}. Rejected incorrect SHA-256.",
        m.get_current_version_as_string(),
        local.Version
    );
}

pub fn engine_only() -> String {
    let Ok(_guard) = LOCK.try_lock() else {
        return "Already checking for updates".into();
    };
    match fetch("yt-dlp") {
        Ok(()) => "yt-dlp is up to date".into(),
        Err(e) => format!("Could not update yt-dlp. {e}"),
    }
}
