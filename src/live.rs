//! Opt-in smoke tests. No user accounts or user data are used.
use super::engine::*;
use super::state::*;
#[test]
#[ignore]
fn websites() {
    let mut failures = vec![];
    let root = std::env::var("GRAB_RUST_DATA").expect("specify a scratch directory");
    let stop = Stop::default();
    for (name, url) in [
        (
            "MDN",
            "https://interactive-examples.mdn.mozilla.net/media/cc0-videos/flower.mp4",
        ),
        ("W3C", "https://media.w3.org/2010/05/sintel/trailer.mp4"),
        ("YouTube", "https://www.youtube.com/watch?v=aqz-KE-bpKQ"),
        ("Vimeo", "https://vimeo.com/1084537"),
    ] {
        let result = (|| -> Result<_, String> {
            let p = read(url, &stop)?;
            let mut j = Job {
                url: url.into(),
                ..Default::default()
            };
            j.options.quality = "480p".into();
            j.options.dir = format!("{root}/{name}");
            if name != "MDN" {
                j.end = 3
            }
            let (tx, _rx) = std::sync::mpsc::channel();
            let file = download(&j, &stop, &tx)?;
            let probe = std::process::Command::new("ffprobe")
                .args([
                    "-v",
                    "error",
                    "-show_entries",
                    "stream=codec_name:format=duration",
                    "-of",
                    "csv=p=0",
                    &file,
                ])
                .output()
                .map_err(|e| e.to_string())?;
            if !probe.status.success() {
                return Err("invalid file".into());
            }
            Ok((
                p.title,
                String::from_utf8_lossy(&probe.stdout)
                    .trim()
                    .replace('\n', " "),
            ))
        })();
        match result {
            Ok((title, info)) => println!("PASS {name} {title} {info}"),
            Err(e) => {
                println!("FAIL {name} {}", e.chars().take(250).collect::<String>());
                failures.push(name)
            }
        }
    }
    assert!(failures.is_empty(), "{failures:?}");
}
