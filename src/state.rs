use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::{
    env, fs, io,
    path::{Path, PathBuf},
};

pub fn local() -> PathBuf {
    env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from("."))
}
pub fn home() -> PathBuf {
    env::var_os("GRAB_RUST_DATA")
        .map(PathBuf::from)
        .unwrap_or_else(|| {
            if cfg!(feature = "stable-channel") {
                old().join("rust")
            } else {
                local().join("TheGrabberRust")
            }
        })
}
pub fn old() -> PathBuf {
    if env::var_os("GRAB_RUST_DATA").is_some() {
        return home().join("legacy-fixture");
    }
    local().join("TheGrabber")
}
pub fn valid_url(s: &str) -> bool {
    url::Url::parse(s).is_ok_and(|u| {
        matches!(u.scheme(), "http" | "https")
            && u.host().is_some()
            && u.username().is_empty()
            && u.password().is_none()
    }) && !s.contains(char::is_whitespace)
}
pub fn seconds(s: &str) -> Option<u32> {
    if s.trim().is_empty() {
        return Some(0);
    }
    let mut n = 0u32;
    for (i, p) in s.trim().split(':').enumerate() {
        let v = p.parse::<u32>().ok()?;
        if i > 2 || (i > 0 && v > 59) {
            return None;
        }
        n = n.checked_mul(60)?.checked_add(v)?;
    }
    Some(n)
}
#[derive(Serialize, Deserialize, Default, Clone, PartialEq, Debug)]
pub enum Phase {
    #[default]
    Queued,
    Running,
    Paused,
    Done,
    Failed,
}
#[derive(Serialize, Deserialize, Clone)]
#[serde(default)]
pub struct Options {
    pub browser: String,
    pub separate: bool,
    pub dir: String,
    pub sound: String,
    pub quality: String,
    pub video: String,
    pub audio: String,
    pub bitrate: String,
    pub names: String,
    pub subs: bool,
    pub lang: String,
    pub sponsors: bool,
    pub rate: String,
    pub parallel: usize,
    pub follow_hours: i32,
}
impl Default for Options {
    fn default() -> Self {
        Self {
            browser: "firefox".into(),
            separate: true,
            dir: PathBuf::from(env::var_os("USERPROFILE").unwrap_or_default())
                .join("Downloads")
                .to_string_lossy()
                .into(),
            sound: String::new(),
            quality: "1080p".into(),
            video: "mp4".into(),
            audio: "mp3".into(),
            bitrate: "0".into(),
            names: "title".into(),
            subs: false,
            lang: "en".into(),
            sponsors: false,
            rate: String::new(),
            parallel: 3,
            follow_hours: 24,
        }
    }
}
impl Options {
    pub fn folder(&self) -> &str {
        if self.quality == "Audio" && !self.sound.is_empty() {
            &self.sound
        } else {
            &self.dir
        }
    }
    pub fn validate(&self) -> Result<(), String> {
        if !Path::new(self.folder()).is_absolute() {
            return Err("Choose a download folder in Settings.".into());
        }
        if !(1..=8).contains(&self.parallel) {
            return Err("Choose between 1 and 8 downloads.".into());
        }
        self.validate_rate()?;
        self.validate_lang()
    }
    pub fn validate_rate(&self) -> Result<(), String> {
        if !self.rate.is_empty() {
            // yt-dlp takes plain digits with one optional decimal part, so 1e5, .5M and +5M fail there.
            let raw = self
                .rate
                .strip_suffix(['M', 'K', 'm', 'k'])
                .unwrap_or(&self.rate);
            let plain = raw.split('.').count() <= 2
                && raw
                    .split('.')
                    .all(|p| !p.is_empty() && p.chars().all(|c| c.is_ascii_digit()));
            if !plain || !raw.parse::<f64>().is_ok_and(|v| v.is_finite() && v > 0.) {
                return Err("Use a speed like 5M or 800K.".into());
            }
        }
        Ok(())
    }
    pub fn validate_lang(&self) -> Result<(), String> {
        if self.subs { self.check_lang() } else { Ok(()) }
    }
    /// Settings checks what was typed even while subtitles are off, so a bad code is never saved.
    pub fn check_lang(&self) -> Result<(), String> {
        if (self.subs && self.lang.is_empty())
            || !self
                .lang
                .chars()
                .all(|c| c.is_ascii_alphanumeric() || c == '-')
        {
            return Err("Enter a subtitle language like en or pt-BR.".into());
        }
        Ok(())
    }
}
#[derive(Serialize, Deserialize, Clone, Default)]
#[serde(default)]
pub struct Job {
    pub follow_attempt: u8,
    pub list_id: String,
    pub video_id: String,
    pub selection: Option<crate::playlists::Selection>,
    pub original_id: String,
    pub id: usize,
    pub url: String,
    pub title: String,
    pub options: Options,
    pub phase: Phase,
    pub file: String,
    pub detail: String,
    pub progress: f32,
    pub duration: f64,
    pub bytes: f64,
    #[serde(skip)]
    pub speed: f64,
    #[serde(skip)]
    pub line_speed: f64,
    #[serde(skip)]
    pub received: f64,
    pub start: u32,
    pub end: u32,
    pub key: String,
    pub when: i64,
}
impl Job {
    pub fn label(&self) -> String {
        if self.url.is_empty() && self.phase == Phase::Done {
            return Path::new(&self.file)
                .extension()
                .unwrap_or_default()
                .to_string_lossy()
                .to_uppercase();
        }
        let o = &self.options;
        let fmt = if o.quality == "Audio" {
            &o.audio
        } else {
            &o.video
        };
        format!("{}  ·  {}", o.quality, fmt.to_uppercase())
    }
    pub fn pause(&mut self) {
        self.phase = Phase::Paused;
        self.detail = "Paused".into()
    }
}
#[derive(Serialize, Deserialize, Default, Clone)]
#[serde(default)]
pub struct Follow {
    pub last_new: usize,
    pub problem: String,
    pub list_id: String,
    pub url: String,
    pub title: String,
    pub options: Options,
    pub seen: Vec<String>,
    pub checked: i64,
}
#[derive(Serialize, Deserialize, Default, Clone)]
#[serde(default)]
pub struct Library {
    pub cleanup: Vec<crate::stage::Pending>,
    pub line_speed: f64,
    pub width: f32,
    pub height: f32,
    pub history: crate::playlists::History,
    pub settings: Options,
    pub anonymous_sites: std::collections::BTreeSet<String>,
    pub jobs: Vec<Job>,
    pub follows: Vec<Follow>,
    pub next: usize,
    pub taken: Vec<String>,
}
fn string(v: &Value, k: &str, default: &str) -> String {
    v[k].as_str().unwrap_or(default).into()
}
fn quality(n: i64) -> String {
    match n {
        0 => "Audio".into(),
        1..=4320 => format!("{n}p"),
        _ => "Best".into(),
    }
}
impl Library {
    pub fn upgrade(path: &Path, legacy: &Path) -> Result<(), String> {
        if path.try_exists().map_err(|e| e.to_string())? {
            return Ok(());
        }
        let raw = match fs::read(legacy.join("state.json")) {
            Ok(x) => x,
            Err(e) if e.kind() == io::ErrorKind::NotFound => return Ok(()),
            Err(e) => return Err(e.to_string()),
        };
        let v = serde_json::from_slice(&raw)
            .map_err(|e| format!("Could not read the 0.8 library. {e}"))?;
        let mut lib = Self::default();
        lib.import(&v)?;
        lib.history
            .load(&legacy.join("lists"), &v, &mut lib.follows)?;
        lib.write(path).map_err(|e| e.to_string())
    }

    pub fn read(path: &Path) -> io::Result<Self> {
        let mut lib: Self = match fs::read(path) {
            Ok(data) => {
                let json: Value = serde_json::from_slice(&data)?;
                if !json["jobs"].is_array() {
                    return Err(io::Error::new(
                        io::ErrorKind::InvalidData,
                        "Invalid library format",
                    ));
                }
                serde_json::from_value(json)?
            }
            Err(e) if e.kind() == io::ErrorKind::NotFound => Self::default(),
            Err(e) => return Err(e),
        };
        // 0.9.2 saved speeds and languages that stop every download. Drop them here.
        if lib.settings.validate_rate().is_err() {
            lib.settings.rate.clear();
        }
        if lib.settings.check_lang().is_err() {
            lib.settings.lang = "en".into();
        }
        for j in &mut lib.jobs {
            lib.next = lib.next.max(j.id);
            if matches!(j.phase, Phase::Queued | Phase::Running) {
                j.pause()
            }
        }
        Ok(lib)
    }
    pub fn write(&self, path: &Path) -> io::Result<()> {
        let tmp = path.with_extension("tmp");
        fs::create_dir_all(path.parent().unwrap())?;
        fs::write(&tmp, serde_json::to_vec(self)?)?;
        if path.is_file() {
            let backup = path.with_extension("bak");
            let next = path.with_extension("bak.tmp");
            fs::copy(path, &next)?;
            fs::rename(next, backup)?;
        }
        fs::rename(tmp, path)
    }
    pub fn import(&mut self, v: &Value) -> Result<usize, String> {
        if !v["Items"].is_array() {
            return Err("Unrecognized 0.8 history.".into());
        }
        self.width = v["Width"].as_f64().unwrap_or_default() as f32;
        self.height = v["Height"].as_f64().unwrap_or_default() as f32;
        let s = &mut self.settings;
        s.dir = string(v, "SaveDir", &s.dir);
        s.sound = string(v, "SoundDir", "");
        self.line_speed = v["LineSpeed"].as_f64().unwrap_or_default();
        s.quality = quality(v["Pref"].as_i64().unwrap_or(1080));
        s.parallel = v["AtOnce"].as_u64().unwrap_or(3).clamp(1, 8) as usize;
        s.video = string(v, "VideoType", "mp4");
        s.audio = string(v, "AudioType", "mp3");
        s.bitrate = string(v, "Mp3Quality", "0");
        s.lang = string(v, "SubLang", "en");
        s.names = string(v, "Names", "title");
        s.rate = string(v, "RateLimit", "");
        s.subs = v["Subs"] == true;
        s.sponsors = v["Sponsors"] == true;
        if let Some(lists) = v["Follows"].as_array() {
            for x in lists {
                let url = string(x, "Url", "");
                if !valid_url(&url) || self.follows.iter().any(|f| f.url == url) {
                    continue;
                }
                let mut o = s.clone();
                o.quality = quality(x["Height"].as_i64().unwrap_or(1080));
                o.dir = string(x, "Dir", &s.dir);
                if o.quality == "Audio" {
                    o.audio = string(x, "Type", "mp3")
                } else {
                    o.video = string(x, "Type", "mp4")
                }
                let title = string(x, "Title", &url);
                o.sound.clear();
                o.subs = x["Subs"] == true;
                o.lang = string(x, "SubLang", "en");
                o.names = string(x, "Names", &o.names);
                o.bitrate = string(x, "Quality", &o.bitrate);
                self.follows.push(Follow {
                    last_new: x["LastNew"].as_u64().unwrap_or_default() as usize,
                    problem: string(x, "Problem", ""),
                    list_id: string(x, "ListId", ""),
                    title,
                    url,
                    options: o,
                    checked: x["Checked"]
                        .as_i64()
                        .unwrap_or(0)
                        .clamp(0, chrono::Utc::now().timestamp()),
                    seen: vec!["__baseline__".into()],
                })
            }
        }
        let mut n = 0;
        for item in v["Items"].as_array().unwrap() {
            let r = &item["Req"];
            let url = string(r, "Url", "");
            let file = string(item, "File", "");
            let original_id = string(item, "Id", "");
            let selection = crate::playlists::Selection::from(r);
            if let Some(existing) = self.jobs.iter_mut().find(|j| {
                if !original_id.is_empty() && !j.original_id.is_empty() {
                    j.original_id == original_id
                } else {
                    j.url == url && j.file == file
                }
            }) {
                if existing.original_id.is_empty() && existing.phase == Phase::Paused {
                    existing.selection = selection;
                    existing.original_id = original_id;
                }
                continue;
            }
            let mut o = s.clone();
            o.dir = string(r, "Dir", &s.dir);
            o.sound.clear();
            o.quality = quality(r["Height"].as_i64().unwrap_or(1080));
            if o.quality == "Audio" {
                o.audio = string(r, "Type", "mp3")
            } else {
                o.video = string(r, "Type", "mp4")
            }
            o.bitrate = string(r, "Quality", &o.bitrate);
            o.names = string(r, "Names", &o.names);
            o.subs = r["Subs"] == true;
            o.lang = string(r, "SubLang", "en");
            o.sponsors = r["Sponsors"] == true;
            let done = item["State"] == 4;
            let failed = item["State"] == 5 && selection.is_none();
            self.next += 1;
            self.jobs.push(Job {
                id: self.next,
                original_id,
                selection,
                url,
                title: string(item, "Title", "Imported download"),
                file,
                options: o,
                phase: if done {
                    Phase::Done
                } else if failed {
                    Phase::Failed
                } else {
                    Phase::Paused
                },
                detail: if done {
                    "Done".into()
                } else if failed {
                    string(item, "Error", "Imported · failed")
                } else {
                    "Imported · paused".into()
                },
                progress: if done { 1. } else { 0. },
                start: r["Start"].as_f64().unwrap_or_default() as u32,
                end: r["End"].as_f64().unwrap_or_default() as u32,
                when: item["When"].as_i64().unwrap_or_default(),
                key: string(r, "VideoKey", ""),
                ..Job::default()
            });
            n += 1;
        }
        Ok(n)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn upgrade_is_once_and_preserves_original() {
        let d = tempfile::tempdir().unwrap();
        let root = d.path();
        let old = root.join("state.json");
        let new = root.join("library.json");
        fs::write(&old, "{").unwrap();
        assert!(Library::upgrade(&new, root).is_err());
        assert!(!new.exists());
        let raw = r#"{"Items":[{"State":5,"Req":{"Url":"https://example.org/test"}},{"State":1,"Req":{"Url":"https://example.org/2"}}],"AtOnce":6}"#;
        fs::write(&old, raw).unwrap();
        Library::upgrade(&new, root).unwrap();
        assert_eq!(fs::read_to_string(&old).unwrap(), raw);
        let mut l = Library::read(&new).unwrap();
        assert_eq!(l.jobs[0].phase, Phase::Failed);
        assert_eq!(l.jobs[1].phase, Phase::Paused);
        assert_eq!(l.settings.parallel, 6);
        l.jobs.clear();
        l.write(&new).unwrap();
        Library::upgrade(&new, root).unwrap();
        assert!(Library::read(&new).unwrap().jobs.is_empty());
    }
    #[test]
    fn clips() {
        assert_eq!(seconds("1:02:03"), Some(3723));
        assert_eq!(seconds("00:60"), None);
        assert_eq!(seconds("-2"), None);
        assert_eq!(seconds(""), Some(0))
    }
    #[test]
    fn links() {
        assert!(valid_url("https://example.com/a?b=3"));
        for s in [
            "--exec",
            "file:///a",
            "https://user:pass@example.com/",
            "a b",
        ] {
            assert!(!valid_url(s))
        }
    }
    #[test]
    fn migrate() {
        let mut l = Library::default();
        let v = serde_json::json!({"Items":[{"Title":"one","State":1,"Req":{"Url":"https://example.com","Height":720}},{"State":4,"File":"abc","Req":{}}],"AtOnce":2});
        assert_eq!(l.import(&v), Ok(2));
        assert_eq!(l.jobs[0].phase, Phase::Paused);
        assert_eq!(l.jobs[1].phase, Phase::Done);
        assert_eq!(l.import(&v), Ok(0));
        assert_eq!(l.settings.parallel, 2)
    }
}

#[cfg(test)]
mod recovery {
    use super::*;
    #[test]
    fn saves() {
        let d = tempfile::tempdir().unwrap();
        let p = d.path().join("library.json");
        let mut l = Library::default();
        l.jobs.push(Job {
            id: 1,
            phase: Phase::Running,
            ..Default::default()
        });
        l.write(&p).unwrap();
        l.jobs.push(Job {
            id: 2,
            ..Default::default()
        });
        l.write(&p).unwrap();
        assert_eq!(Library::read(&p).unwrap().jobs[0].phase, Phase::Paused);
        fs::write(&p, b"{}").unwrap();
        assert!(Library::read(&p).is_err());
        assert_eq!(
            Library::read(&p.with_extension("bak")).unwrap().jobs.len(),
            1
        )
    }
}
#[test]
fn settings_accept_only_what_yt_dlp_reads() {
    let check = |rate: &str, lang: &str, subs| {
        let o = Options {
            rate: rate.into(),
            lang: lang.into(),
            subs,
            ..Default::default()
        };
        (o.validate_rate().is_ok(), o.check_lang().is_ok())
    };
    for good in ["", "5M", "800k", "2.5M", "500000"] {
        assert!(check(good, "en", true).0, "{good}");
    }
    for bad in [
        "5MB", "5MM", "0", "-1", ".5M", "5.", "+5M", "1e5", "inf", "1.2.3M", "M",
    ] {
        assert!(!check(bad, "en", true).0, "{bad}");
    }
    assert!(check("", "pt-BR", true).1 && check("", "", false).1);
    assert!(!check("", "", true).1 && !check("", "bad!", false).1);
}
