//! Only clean up an installed copy's own Rust data. Ignore reparse points.
use std::{
    fs,
    os::windows::{fs::MetadataExt, process::CommandExt},
    path::Path,
    process::Command,
};
fn plain(p: &Path) -> bool {
    fs::symlink_metadata(p).is_ok_and(|m| m.file_attributes() & 0x400 == 0)
}
fn files(dir: &Path, names: &[&str]) {
    if !plain(dir) {
        return;
    }
    for n in names {
        let p = dir.join(n);
        if plain(&p) {
            let _ = fs::remove_file(p);
        }
    }
    let _ = fs::remove_dir(dir);
}
fn hashed(root: &Path, mut action: impl FnMut(&Path)) {
    if !plain(root) {
        return;
    }
    if let Ok(entries) = fs::read_dir(root) {
        for e in entries.flatten() {
            let n = e.file_name();
            let s = n.to_string_lossy();
            if s.len() == 64 && s.bytes().all(|b| b.is_ascii_hexdigit()) && plain(&e.path()) {
                action(&e.path())
            }
        }
    }
    let _ = fs::remove_dir(root);
}
fn contains_media(dir: &Path) -> bool {
    let Ok(entries) = fs::read_dir(dir) else {
        return true;
    };
    for entry in entries {
        let Ok(entry) = entry else { return true };
        let path = entry.path();
        if !plain(&path) {
            return true;
        }
        if path.is_dir() {
            if contains_media(&path) {
                return true;
            }
        } else if path.extension().is_some_and(|v| {
            matches!(
                v.to_string_lossy().to_ascii_lowercase().as_str(),
                "mp4"
                    | "mp3"
                    | "mkv"
                    | "m4a"
                    | "webm"
                    | "opus"
                    | "ogg"
                    | "mov"
                    | "avi"
                    | "wav"
                    | "flac"
                    | "aac"
                    | "part"
            )
        }) {
            return true;
        }
    }
    false
}
pub fn remove_profile(p: &Path) -> std::io::Result<()> {
    let marker = p.join(".grabber-profile");
    if !p.ancestors().take(4).all(plain)
        || !plain(&marker)
        || fs::read(&marker)? != b"Grabber dedicated profile"
    {
        return Err(std::io::Error::other(
            "This folder cannot be verified as a separate Grabber profile.",
        ));
    }
    if contains_media(p) {
        return Err(std::io::Error::other(
            "Check the separate profile for saved media, linked folders or files still in use.",
        ));
    }
    fs::remove_dir_all(p)
}
fn cleanup(root: &Path) {
    if !plain(root) {
        return;
    }
    let tools = root.join("tools");
    hashed(&tools, |p| {
        files(p, &["yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe", "deno.exe"])
    });
    files(
        &tools,
        &["yt-dlp.current", "ffmpeg.current", "deno.current"],
    );
    files(
        &root.join("extension"),
        &[
            "manifest.json",
            "popup.html",
            "worker.js",
            "stream.js",
            "popup.js",
        ],
    );
    let profiles = root.join("profiles");
    if plain(&profiles) {
        for name in ["firefox", "chrome", "edge", "brave"] {
            hashed(&profiles.join(name), |p| {
                let _ = remove_profile(p);
            });
        }
        let _ = fs::remove_dir(profiles);
    }
    files(
        root,
        &[
            "library.json",
            "library.tmp",
            "library.bak",
            "library.bak.tmp",
            "instance.lock",
            "browser-receipts.json",
            "grab-it.html",
            "pending.json",
            "incoming.url",
            "retry.checked",
            "ffmpeg.checked",
            "deno.checked",
            "yt-dlp.checked",
            "app.checked",
            "startup-error.txt",
        ],
    );
}
fn unregister(reg: &Path, key: &str, expected: &str) {
    let Ok(out) = Command::new(reg)
        .args(["query", key, "/ve"])
        .creation_flags(0x08000000)
        .output()
    else {
        return;
    };
    if out.status.success()
        && String::from_utf8_lossy(&out.stdout).lines().any(|s| {
            s.split_once("REG_SZ")
                .is_some_and(|(_, v)| v.trim().eq_ignore_ascii_case(expected))
        })
    {
        let _ = Command::new(reg)
            .args(["delete", key, "/ve", "/f"])
            .creation_flags(0x08000000)
            .status();
    }
}
pub fn installed() {
    if std::env::var_os("GRAB_RUST_DATA").is_some() || !crate::updates::installed() {
        return;
    }
    let root = crate::state::home();
    if !plain(&root) || !root.parent().is_some_and(plain) {
        return;
    }
    if let (Some(win), Ok(exe)) = (std::env::var_os("SystemRoot"), std::env::current_exe()) {
        let reg = Path::new(&win).join("System32/reg.exe");
        unregister(
            &reg,
            &format!(
                r"HKCU\Software\Classes\{}\shell\open\command",
                crate::browser::SCHEME
            ),
            &format!("\"{}\" \"%1\"", exe.display()),
        );
        for b in [
            r"Google\Chrome",
            r"Microsoft\Edge",
            r"BraveSoftware\Brave-Browser",
            r"Chromium",
        ] {
            unregister(
                &reg,
                &format!(
                    r"HKCU\Software\{b}\NativeMessagingHosts\{}",
                    crate::bridge::HOST
                ),
                &root.join("browser-receipts.json").to_string_lossy(),
            );
        }
    }
    cleanup(&root);
}
#[test]
fn preserve_downloads() {
    let d = tempfile::tempdir().unwrap();
    let r = d.path();
    let p = r.join("profiles/firefox").join("a".repeat(64));
    let q = p.with_file_name("b".repeat(64));
    fs::create_dir_all(&p).unwrap();
    fs::create_dir_all(&q).unwrap();
    fs::write(p.join(".grabber-profile"), b"Grabber dedicated profile").unwrap();
    fs::write(r.join("library.json"), "{}").unwrap();
    fs::write(r.join("holiday.mp4"), "video").unwrap();
    fs::write(q.join("other"), "x").unwrap();
    fs::write(p.join("saved.mp4"), "media").unwrap();
    assert!(remove_profile(&p).is_err());
    assert!(p.join("saved.mp4").exists());
    fs::remove_file(p.join("saved.mp4")).unwrap();
    assert!(remove_profile(&q).is_err());
    cleanup(r);
    assert!(!r.join("library.json").exists());
    assert!(!p.exists());
    assert!(q.join("other").exists());
    assert!(r.join("holiday.mp4").exists());
}
