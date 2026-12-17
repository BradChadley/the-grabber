//! User-initiated sign-in only. A grant belongs to one HTTPS origin and this process.
//! Delegate browser compatibility to the media engine. Never log or serialize a grant.
use crate::state::{home, valid_url};
use std::{fs, path::PathBuf, process::Command, sync::Mutex};
#[derive(Clone)]
enum Choice {
    Browser(String),
    File(PathBuf),
}
static GRANTS: Mutex<std::collections::BTreeMap<String, Choice>> =
    Mutex::new(std::collections::BTreeMap::new());
pub fn site(link: &str) -> Result<String, String> {
    let u = url::Url::parse(link).map_err(|_| "Paste one link first.")?;
    if !valid_url(link)
        || !(u.scheme() == "https" || cfg!(test) && u.host_str() == Some("127.0.0.1"))
    {
        return Err("Sign-in requires one HTTPS link.".into());
    }
    Ok(u.origin().ascii_serialization())
}
fn allow(origin: String, source: Choice) {
    GRANTS.lock().unwrap().insert(origin, source);
}
#[cfg(feature = "drive")]
pub fn stand_in(origin: &str) {
    allow(origin.into(), Choice::File(home().join("stand-in.txt")));
}
pub fn forget() {
    GRANTS.lock().unwrap().clear()
}
pub fn origins() -> Vec<String> {
    GRANTS.lock().unwrap().keys().cloned().collect()
}
pub fn disconnect(origin: &str) {
    GRANTS.lock().unwrap().remove(origin);
}
impl crate::state::Library {
    pub fn sign_in_origin(&self, link: &str) -> Result<String, String> {
        let origin = site(link)?;
        if self.anonymous_sites.contains(&origin) {
            return Err(
                "Sign-in disabled for this site. Select Allow in Settings → Browser.".into(),
            );
        }
        Ok(origin)
    }
    pub fn anonymous_only(&mut self, link: &str) -> Result<(), String> {
        let origin = site(link)?;
        disconnect(&origin);
        self.anonymous_sites.insert(origin);
        Ok(())
    }
}
#[test]
fn anonymous_preference_is_scoped_and_persistent() {
    let mut l = crate::state::Library::default();
    let url = "https://media.example.test:8443/path?token=private";
    let origin = site(url).unwrap();
    allow(origin.clone(), Choice::Browser("firefox".into()));
    l.anonymous_only(url).unwrap();
    assert!(!authorized(url));
    let data = serde_json::to_string(&l).unwrap();
    assert!(!data.contains("private"));
    let mut loaded: crate::state::Library = serde_json::from_str(&data).unwrap();
    assert!(
        loaded
            .sign_in_origin("https://media.example.test:8443/other")
            .is_err()
    );
    assert!(loaded.sign_in_origin("https://media.example.test/").is_ok());
    assert!(loaded.anonymous_only("http://example.test").is_err());
    loaded.anonymous_sites.remove(&origin);
    assert!(loaded.sign_in_origin(url).is_ok());
    assert!(!authorized(url));
}
pub fn sites() -> Vec<String> {
    GRANTS
        .lock()
        .unwrap()
        .iter()
        .map(|(origin, c)| {
            let name = match c {
                Choice::Browser(s) => s.split(':').next().unwrap_or("Browser"),
                Choice::File(_) => "Selected file",
            };
            format!("{origin}  ·  {name}")
        })
        .collect()
}
pub fn label() -> String {
    let names = sites();
    match names.len() {
        0 => "None right now".into(),
        1 => names[0].clone(),
        n => format!("{n} sites connected"),
    }
}
pub fn authorized(link: &str) -> bool {
    site(link).is_ok_and(|origin| GRANTS.lock().unwrap().contains_key(&origin))
}
pub fn remove_separate(link: &str, browser: &str) -> Result<(), String> {
    let origin = site(link)?;
    if !matches!(browser, "firefox" | "edge" | "chrome" | "brave") {
        return Err("Choose a browser.".into());
    }
    let path = profile(&origin, browser);
    if !path.is_dir() {
        return Err(format!("No separate {browser} profile for {origin}."));
    }
    if rfd::MessageDialog::new().set_title("Forget separate sign-in").set_description(format!("Delete the separate {browser} profile for {origin}, including its local browser data? Close that window first. Your regular browser profile stays unchanged.")).set_buttons(rfd::MessageButtons::YesNo).show()!=rfd::MessageDialogResult::Yes{return Err("Cancelled.".into())}
    GRANTS.lock().unwrap().remove(&origin);
    crate::uninstall::remove_profile(&path).map_err(|e| e.to_string())
}
fn profile(origin: &str, browser: &str) -> PathBuf {
    use sha2::{Digest, Sha256};
    let id = Sha256::digest(origin.as_bytes())
        .iter()
        .map(|b| format!("{b:02x}"))
        .collect::<String>();
    home().join("profiles").join(browser).join(id)
}
pub fn launch(link: &str, browser: &str, separate: bool) -> Result<(), String> {
    let origin = site(link)?;
    if let Some(exe) = browser_exe(browser) {
        let mut cmd = Command::new(exe);
        if separate {
            let dir = profile(&origin, browser);
            if !dir.try_exists().map_err(|e| e.to_string())? {
                fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
                fs::write(dir.join(".grabber-profile"), b"Grabber dedicated profile")
                    .map_err(|e| e.to_string())?;
            }
            if browser == "firefox" {
                cmd.args(["-no-remote", "-profile"]).arg(dir);
            } else {
                cmd.arg(format!("--user-data-dir={}", dir.display()))
                    .arg("--new-window");
            }
        }
        cmd.arg(link).spawn().map_err(|e| e.to_string())?;
        return Ok(());
    }
    Err(format!(
        "Could not find {browser} for {origin}. Choose another browser."
    ))
}
pub fn connect(link: &str, name: &str, separate: bool) -> Result<(), String> {
    let origin = site(link)?;
    let source = match name {
        "file" => Choice::File(
            rfd::FileDialog::new()
                .set_title("Select your Netscape cookies file for this site")
                .add_filter("Text", &["txt"])
                .pick_file()
                .ok_or("No file selected.")?,
        ),
        "chrome" | "edge" | "brave" | "firefox" => {
            let ok=rfd::MessageDialog::new().set_title("Use your browser sign-in?").set_description(format!("Allow yt-dlp to use your {name} browser session for links on {origin} until you disconnect or close The Grabber? The browser integration can access the browser cookie store. Only continue on a computer you control.")).set_buttons(rfd::MessageButtons::YesNo).show();
            if ok != rfd::MessageDialogResult::Yes {
                return Err("Sign-in cancelled.".into());
            }
            if separate {
                let mut dir = profile(&origin, name);
                if name != "firefox" {
                    dir.push("Default")
                }
                if !dir.is_dir() {
                    return Err("Open the separate window and sign in first.".into());
                }
                Choice::Browser(format!("{name}:{}", dir.display()))
            } else {
                Choice::Browser(name.into())
            }
        }
        _ => return Err("Unsupported browser.".into()),
    };
    allow(origin, source);
    Ok(())
}
pub struct Temporary(PathBuf);
impl Drop for Temporary {
    fn drop(&mut self) {
        let _ = fs::remove_file(&self.0);
    }
}
pub fn configure(command: &mut Command, link: &str) -> Result<Option<Temporary>, String> {
    let current = site(link).ok();
    let grant = current.and_then(|origin| GRANTS.lock().ok()?.get(&origin).cloned());
    let mut tmp = None;
    if let Some(source) = grant {
        match source {
            Choice::Browser(name) => {
                command.args(["--cookies-from-browser", &name]);
            }
            Choice::File(path) => {
                // The engine writes its jar back on exit. Always protect the selected original.
                let p = home().join(format!(
                    "session-{}-{}.tmp",
                    std::process::id(),
                    chrono::Utc::now().timestamp_nanos_opt().unwrap_or_default()
                ));
                let mut input =
                    fs::File::open(path).map_err(|_| "The selected site file is unavailable.")?;
                let mut out =
                    fs::File::create_new(&p).map_err(|_| "Could not stage the selected file.")?;
                tmp = Some(Temporary(p.clone()));
                std::io::copy(&mut input, &mut out)
                    .map_err(|_| "Could not read the selected file.")?;
                command.arg("--cookies").arg(p);
            }
        }
    }
    Ok(tmp)
}
pub fn incoming(s: &str) -> Option<String> {
    let encoded = s
        .strip_prefix("grabber-rust:")
        .or_else(|| {
            if cfg!(feature = "stable-channel") {
                s.strip_prefix("grabber:")
            } else {
                None
            }
        })?
        .trim_start_matches("//");
    let link = percent_encoding::percent_decode_str(encoded)
        .decode_utf8()
        .ok()?;
    (link.len() <= 4096 && valid_url(&link)).then(|| link.into_owned())
}
pub const SCHEME: &str = if cfg!(feature = "stable-channel") {
    "grabber"
} else {
    "grabber-rust"
};
pub fn register(extension: bool) -> Result<(), String> {
    use std::os::windows::process::CommandExt;
    let root = format!(r"HKCU\Software\Classes\{SCHEME}");
    let exe = std::env::current_exe().map_err(|e| e.to_string())?;
    let reg = PathBuf::from(std::env::var_os("SystemRoot").ok_or("Windows not found")?)
        .join("System32/reg.exe");
    for (key, option, value) in [
        (
            root.to_string(),
            vec!["/ve"],
            "URL:The Grabber Rust".to_string(),
        ),
        (root.to_string(), vec!["/v", "URL Protocol"], String::new()),
        (
            format!(r"{root}\shell\open\command"),
            vec!["/ve"],
            format!("\"{}\" \"%1\"", exe.display()),
        ),
    ] {
        if !Command::new(&reg)
            .arg("add")
            .arg(key)
            .args(option)
            .args(["/t", "REG_SZ", "/d", &value, "/f"])
            .creation_flags(0x08000000)
            .status()
            .is_ok_and(|s| s.success())
        {
            return Err("Windows could not register browser links.".into());
        }
    }
    if extension {
        crate::bridge::install(&reg, &exe)?;
        let dir = home().join("extension");
        fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
        for (name, body) in [
            ("manifest.json", include_str!("../extension/manifest.json")),
            ("popup.html", include_str!("../extension/popup.html")),
            ("popup.js", include_str!("../extension/popup.js")),
            ("worker.js", include_str!("../extension/worker.js")),
            ("stream.js", include_str!("../extension/stream.js")),
        ] {
            fs::write(
                dir.join(name),
                body.replace("grabber-rust:", &format!("{SCHEME}:"))
                    .replace("app.thegrabber.rust", crate::bridge::HOST),
            )
            .map_err(|e| e.to_string())?;
        }
        Command::new("explorer.exe")
            .arg(dir)
            .spawn()
            .map_err(|e| e.to_string())?;
        return Ok(());
    }
    let page = home().join("grab-it.html");
    fs::write(
        &page,
        include_str!("../grab-it.html").replace("grabber-rust:", &format!("{SCHEME}:")),
    )
    .map_err(|e| e.to_string())?;
    webbrowser::open(
        url::Url::from_file_path(page)
            .map_err(|_| "Invalid bookmark path")?
            .as_str(),
    )
    .map_err(|e| e.to_string())?;
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn schemes() {
        assert_eq!(
            incoming("grabber-rust:https%3A%2F%2Fexample.org%2Fa").unwrap(),
            "https://example.org/a"
        );
        assert!(incoming("grabber-rust:file:///C:/x").is_none());
        assert!(site("http://example.org/").is_err());
        assert_ne!(
            site("https://example.org").unwrap(),
            site("https://example.org.attacker.test").unwrap()
        )
    }
    #[test]
    #[ignore]
    fn session_fixture() {
        let url = std::env::var("GRAB_SESSION_FIXTURE").unwrap();
        assert!(url.starts_with("http://127.0.0.1:"));
        let path = home().join("example.txt");
        fs::create_dir_all(home()).unwrap();
        let sample =
            "# Netscape HTTP Cookie File\n127.0.0.1\tFALSE\t/\tFALSE\t0\tfixture\tlocal-only\n";
        fs::write(&path, sample).unwrap();
        let stop = crate::engine::Stop::default();
        assert!(crate::engine::read(&url, &stop).is_err());
        allow(site(&url).unwrap(), Choice::File(path.clone()));
        let result = crate::engine::read(&url, &stop);
        result.unwrap();
        let mut job = crate::state::Job {
            url: url.clone(),
            ..Default::default()
        };
        job.options.dir = home().join("members").to_string_lossy().into();
        let (tx, _) = std::sync::mpsc::channel();
        let file = crate::engine::download(&job, &stop, &tx).unwrap();
        assert!(fs::metadata(file).unwrap().len() > 100);
        forget();
        assert_eq!(fs::read_to_string(path).unwrap(), sample);
        assert!(crate::engine::read(&url, &stop).is_err());
    }
}

#[cfg(test)]
#[test]
#[ignore]
fn disposable_firefox() {
    use std::os::windows::process::CommandExt;
    let url = "http://127.0.0.1:19487/members.mp4";
    let stop = crate::engine::Stop::default();
    let dir = tempfile::tempdir().unwrap();
    let clean = dir.path().join("empty-profile");
    fs::create_dir(&clean).unwrap();
    let firefox = PathBuf::from(std::env::var_os("ProgramFiles").unwrap())
        .join("Mozilla Firefox/firefox.exe");
    let status = Command::new(firefox)
        .args(["-headless", "-no-remote", "-wait-for-browser", "-profile"])
        .arg(&clean)
        .arg("--screenshot")
        .arg(dir.path().join("login.png"))
        .arg("http://127.0.0.1:19487/test-login")
        .creation_flags(0x08000000)
        .status()
        .unwrap();
    assert!(status.success());
    for _ in 0..150 {
        if dir.path().join("login.png").is_file() && clean.join("cookies.sqlite").is_file() {
            break;
        }
        std::thread::sleep(std::time::Duration::from_millis(100));
    }
    assert!(
        dir.path().join("login.png").is_file(),
        "Login page did not finish loading"
    );
    assert!(clean.join("cookies.sqlite").is_file());
    let mut job = crate::state::Job {
        url: url.into(),
        ..Default::default()
    };
    job.options.dir = dir.path().join("output").to_string_lossy().into();
    assert!(crate::engine::read(url, &stop).is_err());
    allow(
        site(url).unwrap(),
        Choice::Browser(format!("firefox:{}", clean.display())),
    );
    assert!(!authorized("https://example.org/not-connected"));
    assert!(!authorized("http://127.0.0.1:19488/other-port"));
    allow(
        "https://example.org".into(),
        Choice::File(dir.path().join("dummy")),
    );
    assert_eq!(sites().len(), 2);
    disconnect("https://example.org");
    assert!(authorized(url));
    assert!(!authorized("https://example.org/"));
    let info = crate::engine::read(url, &stop).unwrap();
    assert_eq!(info.entries.len(), 1);
    let (tx, _) = std::sync::mpsc::channel();
    let path = crate::engine::download(&job, &stop, &tx).unwrap();
    let mut broken = job.clone();
    broken.url = "http://127.0.0.1:19487/broken.m3u8".into();
    broken.options.dir = dir.path().join("broken").to_string_lossy().into();
    assert!(
        crate::engine::download(&broken, &stop, &tx).is_err(),
        "missing segment must fail"
    );
    for name in ["stream", "private"] {
        let stream = format!("http://127.0.0.1:19487/{name}.m3u8");
        let mut segmented = job.clone();
        segmented.url = stream.clone();
        segmented.options.dir = dir.path().join(name).to_string_lossy().into();
        let info = crate::engine::read(&stream, &stop).unwrap();
        assert_eq!(info.entries.len(), 1);
        let saved = crate::engine::download(&segmented, &stop, &tx).unwrap();
        let probe = Command::new("ffprobe")
            .args([
                "-v",
                "error",
                "-show_entries",
                "format=duration",
                "-of",
                "csv=p=0",
                &saved,
            ])
            .output()
            .unwrap();
        assert!(probe.status.success());
        let duration = String::from_utf8_lossy(&probe.stdout)
            .trim()
            .parse::<f64>()
            .unwrap();
        assert!((2.9..3.5).contains(&duration));
        println!("Verified {name} HLS {duration}");
    }
    forget();
    assert!(crate::engine::read("http://127.0.0.1:19487/private.m3u8", &stop).is_err());
    assert!(fs::metadata(path).unwrap().len() > 100);
    assert!(crate::engine::read(url, &stop).is_err());
}

pub fn browser_exe(browser: &str) -> Option<PathBuf> {
    let rel = match browser {
        "firefox" => "Mozilla Firefox/firefox.exe",
        "edge" => "Microsoft/Edge/Application/msedge.exe",
        "chrome" => "Google/Chrome/Application/chrome.exe",
        "brave" => "BraveSoftware/Brave-Browser/Application/brave.exe",
        _ => return None,
    };
    for root in ["ProgramFiles", "ProgramFiles(x86)", "LOCALAPPDATA"]
        .into_iter()
        .filter_map(std::env::var_os)
    {
        let exe = PathBuf::from(root).join(rel);
        if exe.is_file() {
            return Some(exe);
        }
    }
    None
}
