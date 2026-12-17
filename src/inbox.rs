//! Each sender commits a separate file. Only the library lock holder drains the inbox.
use crate::state::valid_url;
use std::{
    fs,
    io::{self, Write},
    path::Path,
};
pub fn send(root: &Path, link: &str) -> io::Result<()> {
    let dir = root.join("inbox");
    fs::create_dir_all(&dir)?;
    let mut file = tempfile::NamedTempFile::new_in(&dir)?;
    file.write_all(link.as_bytes())?;
    file.flush()?;
    let target = file.path().with_extension("url");
    file.persist_noclobber(target)?;
    Ok(())
}
pub fn take(root: &Path) -> Vec<String> {
    let mut files = Vec::new();
    let old = root.join("incoming.url");
    if old.is_file() {
        files.push(old)
    }
    if let Ok(entries) = fs::read_dir(root.join("inbox")) {
        for e in entries.flatten() {
            let p = e.path();
            if p.extension().is_some_and(|x| x == "url") {
                files.push(p)
            }
        }
    }
    files.sort_by_cached_key(|p| (p.metadata().and_then(|m| m.modified()).ok(), p.clone()));
    let mut links = Vec::new();
    for p in files.into_iter().take(100) {
        if !p
            .symlink_metadata()
            .is_ok_and(|m| m.is_file() && m.len() <= 4096)
        {
            continue;
        }
        if let Ok(s) = fs::read_to_string(&p)
            && valid_url(&s)
            && fs::remove_file(p).is_ok()
        {
            links.push(s)
        }
    }
    links
}
#[test]
fn simultaneous_handoffs() {
    let root = tempfile::tempdir().unwrap();
    fs::write(
        root.path().join("incoming.url"),
        "https://example.org/legacy",
    )
    .unwrap();
    std::thread::scope(|scope| {
        for n in 0..12 {
            let d = root.path();
            scope.spawn(move || send(d, &format!("https://example.org/{n}")).unwrap());
        }
    });
    let mut got = take(root.path());
    got.sort();
    got.dedup();
    assert_eq!(got.len(), 13);
    assert!(take(root.path()).is_empty());
}
