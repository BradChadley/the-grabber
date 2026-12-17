use crate::state::*;
use serde_json::Value;
use std::{
    env, fs,
    io::{BufRead, BufReader},
    os::windows::{io::AsRawHandle, process::CommandExt},
    path::{Path, PathBuf},
    process::{Child, Command, Stdio},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::Sender,
    },
    thread,
    time::Duration,
};
use windows_sys::Win32::{
    Foundation::{CloseHandle, HANDLE},
    System::JobObjects::*,
};

pub type Stop = Arc<AtomicBool>;
#[derive(Clone, Default, Debug)]
pub struct Entry {
    pub list_id: String,
    pub video_id: String,
    pub title: String,
    pub url: String,
    pub key: String,
    pub meta: String,
    pub selected: bool,
    pub bytes: f64,
    pub duration: f64,
}
#[derive(Default, Debug)]
pub struct Page {
    pub heights: Vec<u64>,
    pub languages: Vec<String>,
    pub list_id: String,
    pub cover: String,
    pub title: String,
    pub entries: Vec<Entry>,
    pub list: bool,
}
#[derive(Debug)]
pub enum Event {
    Cover(usize, Vec<u8>),
    Maintenance(bool, String),
    Tool(usize, String),
    ReleaseStatus(String, bool),
    Read(usize, Result<Page, String>),
    Progress(usize, f32, String, f64, f64, f64),
    End(usize, Result<String, String>),
}
pub fn tool(name: &str) -> PathBuf {
    if let Some(p) = crate::updates::managed(name) {
        return p;
    }
    let exe = format!("{name}.exe");
    let bin = local().join("TheGrabber/bin");
    let own = env::current_exe()
        .unwrap_or_default()
        .parent()
        .unwrap_or(Path::new("."))
        .join("bin");
    for p in [
        own.join(name).join(&exe),
        own.join(&exe),
        bin.join(name).join(&exe),
        bin.join(&exe),
        local().join("Microsoft/WinGet/Links").join(&exe),
    ] {
        if p.is_file() {
            return p;
        }
    }
    if let Some(paths) = env::var_os("PATH") {
        for dir in env::split_paths(&paths) {
            let p = dir.join(&exe);
            if p.is_absolute() && p.is_file() {
                return p;
            }
        }
    }
    own.join(exe)
}
fn common() -> Result<Command, String> {
    crate::updates::ensure("yt-dlp").map_err(|e| format!("yt-dlp setup failed. {e}"))?;
    let path = tool("yt-dlp");
    if !path.is_file() {
        return Err("yt-dlp is missing. Open Settings for setup.".into());
    }
    let mut cmd = Command::new(path);
    cmd.args([
        "--ignore-config",
        "--no-colors",
        "--encoding",
        "utf-8",
        "--socket-timeout",
        "25",
        "--no-warnings",
    ]);
    let ff = tool("ffmpeg");
    if ff.is_file() {
        cmd.arg("--ffmpeg-location").arg(ff);
    }
    let deno = tool("deno");
    if deno.is_file() {
        cmd.args(["--js-runtimes", &format!("deno:{}", deno.display())]);
    }
    Ok(cmd)
}
// A private Windows job also stops FFmpeg if a download is paused or the app exits.
struct Tree(HANDLE);
impl Tree {
    fn attach(child: &Child) -> Result<Self, String> {
        unsafe {
            let h = CreateJobObjectW(std::ptr::null(), std::ptr::null());
            if h.is_null() {
                return Err("Could not create a Windows job.".into());
            }
            let job = Self(h);
            let mut info: JOBOBJECT_EXTENDED_LIMIT_INFORMATION = std::mem::zeroed();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if SetInformationJobObject(
                h,
                JobObjectExtendedLimitInformation,
                &info as *const _ as _,
                size_of_val(&info) as u32,
            ) == 0
                || AssignProcessToJobObject(h, child.as_raw_handle()) == 0
            {
                return Err(std::io::Error::last_os_error().to_string());
            }
            Ok(job)
        }
    }
}
impl Drop for Tree {
    fn drop(&mut self) {
        unsafe {
            CloseHandle(self.0);
        }
    }
}
fn run(mut cmd: Command, stop: &Stop, mut line: impl FnMut(String)) -> Result<(), String> {
    let mut child = cmd
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .creation_flags(0x08000000)
        .spawn()
        .map_err(|e| e.to_string())?;
    let tree = Tree::attach(&child).inspect_err(|_| {
        let _ = child.kill();
        let _ = child.wait();
    })?;
    let err = child.stderr.take().unwrap();
    let errors = thread::spawn(move || {
        BufReader::new(err)
            .lines()
            .map_while(Result::ok)
            .filter(|s| !s.is_empty())
            .fold(String::new(), |prior, line| {
                if needs_login(&prior) && !needs_login(&line) {
                    prior
                } else {
                    line
                }
            })
    });
    let out = child.stdout.take().unwrap();
    let (tx, rx) = std::sync::mpsc::channel();
    thread::spawn(move || {
        for s in BufReader::new(out).lines().map_while(Result::ok) {
            if tx.send(s).is_err() {
                break;
            }
        }
    });
    let status = loop {
        if stop.load(Ordering::Relaxed) {
            drop(tree);
            let _ = child.wait();
            return Err("Stopped".into());
        }
        while let Ok(s) = rx.try_recv() {
            line(s)
        }
        if let Some(status) = child.try_wait().map_err(|e| e.to_string())? {
            break status;
        }
        thread::sleep(Duration::from_millis(65));
    };
    drop(tree);
    for s in rx {
        line(s)
    }
    let error = errors.join().unwrap_or_default();
    if !status.success() {
        return Err(if error.is_empty() {
            format!("yt-dlp exited with {status}")
        } else {
            error.trim_start_matches("ERROR: ").into()
        });
    }
    Ok(())
}
fn parse_page(v: &Value, url: &str) -> Result<Page, String> {
    let list_id = if v["entries"].is_array() {
        v["id"]
            .as_str()
            .filter(|id| !id.is_empty())
            .map(|id| format!("{}-{id}", v["extractor_key"].as_str().unwrap_or("")))
            .unwrap_or_default()
    } else {
        String::new()
    };
    let mut heights: Vec<_> = v["formats"]
        .as_array()
        .into_iter()
        .flatten()
        .filter(|f| f["vcodec"] != "none")
        .filter_map(|f| f["height"].as_u64())
        .filter(|n| *n > 0 && *n <= 16384)
        .collect();
    heights.sort_unstable_by(|a, b| b.cmp(a));
    heights.dedup();
    let mut languages: Vec<_> = ["subtitles", "automatic_captions"]
        .into_iter()
        .filter_map(|k| v[k].as_object())
        .flat_map(|m| m.keys())
        .filter(|code| {
            code.len() <= 20 && code.chars().all(|c| c.is_ascii_alphanumeric() || c == '-')
        })
        .cloned()
        .collect();
    languages.sort();
    languages.dedup();
    let mut page = Page {
        heights,
        languages,
        list_id: list_id.clone(),
        cover: v["thumbnail"].as_str().unwrap_or_default().to_owned(),
        title: v["title"].as_str().unwrap_or(url).into(),
        list: v["entries"].is_array(),
        entries: vec![],
    };
    let entries = v["entries"]
        .as_array()
        .map(|a| a.as_slice())
        .unwrap_or_else(|| std::slice::from_ref(v));
    for e in entries {
        let u = if page.list {
            e["webpage_url"]
                .as_str()
                .or(e["url"].as_str())
                .unwrap_or("")
        } else {
            url
        };
        if !valid_url(u) || non_media(u) {
            continue;
        }
        let title = e["title"].as_str().unwrap_or(u).to_string();
        let mut meta = vec![];
        if let Some(name) = e["channel"].as_str().or(e["uploader"].as_str()) {
            meta.push(name.to_string())
        }
        if let Some(t) = e["duration"].as_f64() {
            let t = t as u64;
            meta.push(format!("{}:{:02}", t / 60, t % 60))
        }
        if let Some(h) = e["formats"]
            .as_array()
            .and_then(|a| a.iter().filter_map(|f| f["height"].as_u64()).max())
        {
            meta.push(format!("Up to {h}p"))
        }
        if let Some(n) = e["filesize"]
            .as_u64()
            .or_else(|| e["filesize_approx"].as_u64())
        {
            meta.push(format!("≈ {:.1} MB", n as f64 / 1_000_000.));
        }
        let key = match e["id"].as_str() {
            Some(id) => format!(
                "{}-{id}",
                e["ie_key"]
                    .as_str()
                    .or(e["extractor_key"].as_str())
                    .unwrap_or("video")
            ),
            None => u.into(),
        };
        page.entries.push(Entry {
            list_id: list_id.clone(),
            video_id: e["id"].as_str().unwrap_or_default().into(),
            title,
            url: u.into(),
            key,
            meta: meta.join("  ·  "),
            selected: true,
            duration: e["duration"].as_f64().unwrap_or_default(),
            bytes: e["filesize"]
                .as_f64()
                .or(e["filesize_approx"].as_f64())
                .unwrap_or_default(),
        });
    }
    if page.entries.is_empty() {
        return Err("No available videos in this link.".into());
    }
    Ok(page)
}
fn number(s: Option<&str>) -> f64 {
    s.and_then(|s| s.parse::<f64>().ok())
        .filter(|n| n.is_finite() && *n >= 0.)
        .unwrap_or_default()
}
fn stale(e: &str) -> bool {
    let e = e.to_lowercase();
    [
        "unable to extract",
        "signature extraction",
        "outdated",
        "update yt-dlp",
        "challenge solving",
        "nsig extraction",
    ]
    .iter()
    .any(|p| e.contains(p))
}
pub fn needs_login(error: &str) -> bool {
    let e = error.to_ascii_lowercase();
    [
        "login",
        "log in",
        "logged-in",
        "sign in",
        "sign-in",
        "authentication",
        "members-only",
        "cookies",
        "http error 403",
        "http error 401",
        "private video",
    ]
    .iter()
    .any(|p| e.contains(p))
}
fn non_media(url: &str) -> bool {
    let Ok(u) = url::Url::parse(url) else {
        return true;
    };
    let path = u.path().to_ascii_lowercase();
    matches!(
        path.rsplit_once('.').map(|(_, e)| e),
        Some(
            "exe"
                | "msi"
                | "ps1"
                | "scr"
                | "cmd"
                | "bat"
                | "dll"
                | "zip"
                | "rar"
                | "7z"
                | "iso"
                | "pdf"
        )
    )
}
pub fn read(url: &str, stop: &Stop) -> Result<Page, String> {
    if non_media(url) {
        return Err("This link points to a non-media file.".into());
    }
    let mut result = inspect(url, stop, false);
    if result.as_ref().is_err_and(|e| stale(e))
        && !stop.load(Ordering::Relaxed)
        && crate::updates::refresh_engine()
    {
        result = inspect(url, stop, false)
    }
    if result.as_ref().is_err_and(|e| needs_login(e))
        && !stop.load(Ordering::Relaxed)
        && crate::browser::authorized(url)
    {
        return inspect(url, stop, true);
    }
    result
}
fn inspect(url: &str, stop: &Stop, signed: bool) -> Result<Page, String> {
    if !valid_url(url) {
        return Err("Paste an HTTP or HTTPS link.".into());
    }
    if url::Url::parse(url)
        .ok()
        .and_then(|u| u.domain().map(|s| s.to_string()))
        .is_some_and(|d| d == "youtu.be" || d == "youtube.com" || d.ends_with(".youtube.com"))
    {
        let _ = crate::updates::ensure("deno");
    }
    let mut cmd = common()?;
    let _session = if signed {
        crate::browser::configure(&mut cmd, url)?
    } else {
        None
    };
    cmd.args([
        "--flat-playlist",
        "--dump-single-json",
        "--skip-download",
        "--",
        url,
    ]);
    let mut page = Err("No video information returned.".into());
    run(cmd, stop, |line| {
        if let Ok(v) = serde_json::from_str(&line) {
            page = parse_page(&v, url)
        }
    })?;
    page
}
fn args(job: &Job) -> Vec<String> {
    let o = &job.options;
    let mut a: Vec<String> = vec![];
    let mut add = |s: &[&str]| a.extend(s.iter().map(|x| x.to_string()));
    add(&[
        "--no-playlist",
        "--newline",
        "--progress",
        "--no-simulate",
        "--continue",
        "--no-overwrites",
        "--abort-on-unavailable-fragments",
        "--fragment-retries",
        "2",
        "--windows-filenames",
        "--trim-filenames",
        "180",
        "--progress-template",
        "download:PROG|%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s|%(progress.speed)s|%(progress.downloaded_bytes)s|%(progress.total_bytes,total_bytes_estimate)s",
        "--print",
        "after_move:FILE|%(filepath)s",
        "--embed-metadata",
        "--embed-chapters",
    ]);
    let prefix = match o.names.as_str() {
        "date" => "%(upload_date>%Y-%m-%d)s - ",
        "channel" => "%(uploader)s - ",
        _ => "",
    };
    let clip = if job.start > 0 || job.end > 0 {
        format!(" [{}-{}]", job.start, job.end)
    } else {
        String::new()
    };
    add(&[
        "-P",
        o.folder(),
        "-o",
        &format!(
            "{prefix}%(title).130B [%(id)s]{clip} [{}].%(ext)s",
            o.quality
        ),
    ]);
    if o.quality == "Audio" {
        add(&["-f", "ba/b", "-x"]);
        if o.audio != "orig" {
            add(&["--audio-format", &o.audio, "--audio-quality", &o.bitrate])
        }
    } else {
        let (height, selector) = match o.quality.trim_end_matches('p').parse::<u32>() {
            Ok(n) => (
                format!("height:{n}"),
                format!("bv*[height<={n}]+ba/b[height<={n}]/wv*+ba/w"),
            ),
            Err(_) => ("height".into(), "bv*+ba/b".into()),
        };
        add(&["-f", &selector]);
        match o.video.as_str() {
            "mp4" => add(&[
                "-S",
                &format!("{height},vcodec:h264,acodec:aac"),
                "--merge-output-format",
                "mp4",
                "--remux-video",
                "mp4",
            ]),
            "webm" => add(&[
                "-S",
                &format!("{height},vcodec:av01,acodec:opus"),
                "--merge-output-format",
                "webm/mp4",
            ]),
            _ => add(&["-S", &height]),
        }
        if o.subs {
            add(&[
                "--write-subs",
                "--write-auto-subs",
                "--sub-langs",
                &format!("{}.*", o.lang),
                "--embed-subs",
            ])
        }
    }
    if o.video == "mp4" && o.quality != "Audio" {
        add(&["--embed-thumbnail"])
    }
    if o.sponsors {
        add(&["--sponsorblock-remove", "sponsor"])
    }
    if !o.rate.is_empty() {
        add(&["--limit-rate", &o.rate])
    }
    if job.start > 0 || job.end > 0 {
        let end = if job.end == 0 {
            "inf".into()
        } else {
            job.end.to_string()
        };
        add(&[
            "--download-sections",
            &format!("*{}-{end}", job.start),
            "--force-keyframes-at-cuts",
        ])
    }
    add(&["--", &job.url]);
    a
}
pub fn download(job: &Job, stop: &Stop, tx: &Sender<Event>) -> Result<String, String> {
    if !valid_url(&job.url) || non_media(&job.url) {
        return Err("Invalid video URL.".into());
    }
    if local_faster(job) {
        match local_clip(job, stop, tx) {
            Ok(p) => return Ok(p),
            Err(e) if stop.load(Ordering::Relaxed) => return Err(e),
            Err(_) => {}
        }
    }
    let result = save_file(job, stop, tx);
    if result.as_ref().is_err_and(|e| stale(e))
        && !stop.load(Ordering::Relaxed)
        && crate::updates::refresh_engine()
    {
        return save_file(job, stop, tx);
    }
    result
}
fn save_file(job: &Job, stop: &Stop, tx: &Sender<Event>) -> Result<String, String> {
    let result = attempt(job, stop, tx, false);
    if result.as_ref().is_err_and(|e| needs_login(e))
        && !stop.load(Ordering::Relaxed)
        && crate::browser::authorized(&job.url)
    {
        return attempt(job, stop, tx, true);
    }
    result
}
fn attempt(job: &Job, stop: &Stop, tx: &Sender<Event>, signed: bool) -> Result<String, String> {
    job.options.validate()?;
    crate::updates::ensure("ffmpeg").map_err(|e| format!("FFmpeg setup failed. {e}"))?;
    if !tool("ffmpeg").is_file() {
        return Err("FFmpeg is missing. See Settings.".into());
    }
    fs::create_dir_all(job.options.folder()).map_err(|e| e.to_string())?;
    let mut cmd = common()?;
    let _session = if signed {
        crate::browser::configure(&mut cmd, &job.url)?
    } else {
        None
    };
    let stage = crate::stage::Stage::open(job).map_err(|e| e.to_string())?;
    let mut staged = job.clone();
    staged.options.dir = stage.dir.to_string_lossy().into();
    staged.options.sound.clear();
    cmd.args(args(&staged));
    let mut file = String::new();
    run(cmd, stop, |s| {
        if let Some(f) = s.strip_prefix("FILE|") {
            file = f.into()
        }
        if let Some(p) = s.strip_prefix("PROG|") {
            let mut parts = p.split('|').map(str::trim);
            let percent = parts
                .next()
                .unwrap_or("")
                .trim_end_matches('%')
                .parse::<f32>()
                .unwrap_or(0.)
                .clamp(0., 100.);
            let speed = parts.next().unwrap_or("");
            let eta = parts.next().unwrap_or("");
            let msg = if percent >= 100. {
                "Finishing…".into()
            } else {
                if eta == "00:00" || eta == "Unknown" || eta == "NA" {
                    format!("{percent:.0}%  ·  {speed}")
                } else {
                    format!("{percent:.0}%  ·  {speed}  ·  {eta} left")
                }
            };
            let _ = tx.send(Event::Progress(
                job.id,
                percent / 100.,
                msg,
                number(parts.next()),
                number(parts.next()),
                number(parts.next()),
            ));
        }
    })?;
    if !Path::new(&file).is_file() {
        return Err("The engine did not report a saved file.".into());
    }
    stage.finish(Path::new(&file)).map_err(|e| e.to_string())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn playlist() {
        let p=parse_page(&serde_json::json!({"entries":[null,{"id":"a","url":"https://example.org/a"},{"url":"file:///bad"}]}),"https://example.org").unwrap();
        assert!(p.list);
        assert_eq!(p.entries.len(), 1)
    }
    #[test]
    fn flags() {
        let mut j = Job {
            url: "https://example.org/a?a=1&b=2".into(),
            start: 15,
            end: 90,
            ..Job::default()
        };
        j.options.quality = "Audio".into();
        let a = args(&j);
        assert!(a.contains(&"*15-90".into()));
        assert!(a.contains(&"-x".into()));
        assert_eq!(a.last(), Some(&j.url));
    }
}

#[cfg(test)]
mod integration {
    use super::*;
    #[test]
    #[ignore = "requires a local fixture server and installed yt-dlp and FFmpeg"]
    fn local_video() {
        let url = env::var("GRAB_FIXTURE").unwrap();
        let dir = env::var("GRAB_RUST_DATA").unwrap();
        let stop = Stop::default();
        let page = read(&url, &stop).unwrap();
        assert_eq!(page.entries.len(), 1);
        for (i, q) in ["720p", "Audio", "Best"].iter().enumerate() {
            let mut job = Job {
                url: url.clone(),
                ..Job::default()
            };
            job.options.dir = format!("{dir}/{i}");
            job.options.quality = q.to_string();
            if i == 2 {
                job.end = 1
            }
            let (tx, _rx) = std::sync::mpsc::channel();
            let path = download(&job, &stop, &tx).unwrap();
            assert!(fs::metadata(&path).unwrap().len() > 100);
            println!("{path}");
            if i == 0 {
                let second = download(&job, &stop, &tx).unwrap();
                assert_ne!(second, path);
                assert!(second.ends_with(" (2).mp4"));
                let mut clip = job.clone();
                clip.end = 1;
                let part = local_clip(&clip, &stop, &tx).unwrap();
                assert!(fs::metadata(part).unwrap().len() > 100);
            }
        }
    }
}

pub fn thumbnail(url: &str) -> Option<Vec<u8>> {
    let u = url::Url::parse(url).ok()?;
    if u.scheme() != "https" || !valid_url(url) || u.domain().is_none() {
        return None;
    }
    let agent: ureq::Agent = ureq::Agent::config_builder()
        .timeout_global(Duration::from_secs(7).into())
        .https_only(true)
        .build()
        .into();
    let data = agent
        .get(url)
        .call()
        .ok()?
        .into_body()
        .with_config()
        .limit(5_000_000)
        .read_to_vec()
        .ok()?;
    let mut reader = image::ImageReader::new(std::io::Cursor::new(data))
        .with_guessed_format()
        .ok()?;
    let mut limits = image::Limits::default();
    limits.max_image_width = Some(4096);
    limits.max_image_height = Some(4096);
    limits.max_alloc = Some(72_000_000);
    reader.limits(limits);
    Some(
        reader
            .decode()
            .ok()?
            .resize_to_fill(192, 108, image::imageops::FilterType::Triangle)
            .to_rgb8()
            .into_raw(),
    )
}

fn local_faster(j: &Job) -> bool {
    let len = if j.end > 0 {
        (j.end as f64).min(j.duration)
    } else {
        j.duration
    } - j.start as f64;
    if len < 5.
        || j.options.quality == "Audio"
        || j.options.video != "mp4"
        || j.options.sponsors
        || j.options.subs
        || (j.start == 0 && j.end == 0)
        || !crate::queue::key(&j.url).starts_with("yt:")
    {
        return false;
    }
    let line = if j.line_speed > 100_000. {
        j.line_speed
    } else {
        4e6
    };
    let speed = line.min(match j.options.rate.chars().last() {
        None => line,
        Some(c) => {
            j.options
                .rate
                .trim_end_matches(['K', 'k', 'M', 'm'])
                .parse::<f64>()
                .unwrap_or(1.)
                * match c {
                    'k' | 'K' => 1024.,
                    'm' | 'M' => 1048576.,
                    _ => 1.,
                }
        }
    });
    let height = j
        .options
        .quality
        .trim_end_matches('p')
        .parse::<f64>()
        .unwrap_or(2160.);
    let fetch = if j.bytes > 0. {
        j.bytes / speed
    } else {
        j.duration / 20. * 4e6 / speed
    };
    fetch + len * 0.1 * (height / 720.).powi(2).max(0.3) < len / 1.8
}
#[test]
fn plan_uses_measured_speed_and_cap() {
    let mut j = Job {
        url: "https://www.youtube.com/watch?v=aqz-KE-bpKQ".into(),
        duration: 600.,
        end: 120,
        bytes: 300e6,
        ..Default::default()
    };
    j.options.quality = "720p".into();
    assert!(!local_faster(&j));
    j.line_speed = 10e6;
    assert!(local_faster(&j));
    j.options.rate = "1M".into();
    assert!(!local_faster(&j));
}
fn local_clip(j: &Job, stop: &Stop, tx: &Sender<Event>) -> Result<String, String> {
    let dir = Path::new(j.options.folder());
    fs::create_dir_all(dir).map_err(|e| e.to_string())?;
    let stage = tempfile::Builder::new()
        .prefix(".grabber-")
        .tempdir_in(dir)
        .map_err(|e| e.to_string())?;
    let mut full = j.clone();
    full.start = 0;
    full.end = 0;
    full.options.dir = stage.path().to_string_lossy().into();
    let path = save_file(&full, stop, tx)?;
    let src = Path::new(&path);
    if src.parent() != Some(stage.path()) {
        return Err("Unexpected video location".into());
    }
    let name = src.file_stem().ok_or("No file name")?.to_string_lossy();
    let output = dir.join(format!("{name} [{}-{}].mp4", j.start, j.end));
    let tmp = stage.path().join("clip.mp4");
    let _ = tx.send(Event::Progress(
        j.id,
        0.95,
        "Cutting on this PC…".into(),
        0.,
        0.,
        0.,
    ));
    let mut c = Command::new(tool("ffmpeg"));
    c.args(["-nostdin", "-v", "error", "-ss", &j.start.to_string(), "-i"])
        .arg(src);
    if j.end > 0 {
        c.args(["-t", &(j.end - j.start).to_string()]);
    }
    c.args([
        "-map",
        "0:V:0",
        "-map",
        "0:a?",
        "-c:v",
        "libx264",
        "-preset",
        "veryfast",
        "-crf",
        "18",
        "-c:a",
        "aac",
        "-movflags",
        "+faststart",
        "-n",
    ])
    .arg(&tmp);
    run(c, stop, |_| {})?;
    Ok(crate::stage::publish(&tmp, &output)
        .map_err(|e| e.to_string())?
        .to_string_lossy()
        .into())
}

#[test]
fn format_ceiling_and_fallback() {
    let mut j = Job::default();
    j.options.quality = "720p".into();
    j.options.video = "mp4".into();
    let a = args(&j);
    assert!(
        a.iter()
            .any(|s| s == "bv*[height<=720]+ba/b[height<=720]/wv*+ba/w")
    );
    assert!(a.iter().any(|s| s == "--remux-video"));
    j.options.quality = "Best".into();
    j.options.video = "webm".into();
    let a = args(&j);
    assert!(a.iter().any(|s| s == "bv*+ba/b"));
    assert!(a.iter().any(|s| s == "webm/mp4"));
}

#[test]
fn available_choices() {
    let p=parse_page(&serde_json::json!({"formats":[{"height":720},{"height":720},{"height":1080},{"height":240,"vcodec":"none"}],"subtitles":{"fr":[],"en":[]},"automatic_captions":{"fr":[],"pt-BR":[]}}),"https://example.org/movie").unwrap();
    assert_eq!(p.heights, [1080, 720]);
    assert_eq!(p.languages, ["en", "fr", "pt-BR"]);
    assert!(non_media("https://example.org/x.EXE?download=1"));
    assert!(!non_media("https://example.org/movie.mp4"));
}

fn version_text(name: &str, text: &str) -> Option<String> {
    let mut words = text.lines().next()?.split_whitespace();
    let raw = match name {
        "ffmpeg" => words.nth(2)?,
        "deno" => words.nth(1)?,
        _ => words.next()?,
    };
    if !raw.bytes().any(|c| c.is_ascii_digit()) {
        return None;
    }
    Some(raw.split('-').next()?.chars().take(24).collect())
}
pub fn describe_tool(name: &str) -> String {
    let path = tool(name);
    if !path.is_file() {
        return "Missing".into();
    }
    let origin = if crate::updates::managed(name).as_ref() == Some(&path) {
        "Managed"
    } else if path.starts_with(local().join("TheGrabber/bin")) {
        "From 0.8"
    } else {
        "External"
    };
    let mut cmd = Command::new(&path);
    if name == "yt-dlp" {
        cmd.arg("--ignore-config");
    }
    let Ok(mut child) = cmd
        .arg(if name == "ffmpeg" {
            "-version"
        } else {
            "--version"
        })
        .creation_flags(0x08000000)
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()
    else {
        return "Could not start".into();
    };
    let mut output = child.stdout.take().unwrap();
    let reader = thread::spawn(move || {
        let mut line = String::new();
        let _ = BufReader::new(&mut output).read_line(&mut line);
        std::io::copy(&mut output, &mut std::io::sink()).ok();
        line
    });
    for _ in 0..120 {
        if let Ok(Some(status)) = child.try_wait() {
            if status.success()
                && let Some(v) = reader.join().ok().and_then(|s| version_text(name, &s))
            {
                return format!("{v}  ·  {origin}");
            }
            return format!("Unknown version  ·  {origin}");
        }
        thread::sleep(Duration::from_millis(50));
    }
    let _ = child.kill();
    let _ = child.wait();
    format!("Timed out  ·  {origin}")
}
#[test]
fn version_parsing() {
    assert_eq!(
        version_text("ffmpeg", "ffmpeg version 7.1-full_build Copyright").as_deref(),
        Some("7.1")
    );
    assert_eq!(
        version_text("deno", "deno 2.2.9 (stable)").as_deref(),
        Some("2.2.9")
    );
    assert_eq!(
        version_text("yt-dlp", "2026.03.01").as_deref(),
        Some("2026.03.01")
    );
    assert!(version_text("ffmpeg", "bad").is_none());
}
