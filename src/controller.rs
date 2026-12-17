mod actions;
mod events;
mod preferences;
mod preview;
mod rows;
use crate::{
    engine::{self, Event, Page, Stop},
    queue,
    state::*,
    ui::{App, Row},
};
use slint::{ComponentHandle, Model, ModelRc, SharedString, VecModel};
use std::{
    collections::HashMap,
    fs,
    path::{Path, PathBuf},
    process::Command,
    sync::{
        atomic::Ordering,
        mpsc::{Receiver, Sender, channel},
    },
    thread,
};
fn failure_hint(error: &str) -> &str {
    let e = error.to_ascii_lowercase();
    if e.contains("no space") || e.contains("disk full") || e.contains("not enough space") {
        "Free space or choose another folder, then retry."
    } else if e.contains("permission denied") || e.contains("access is denied") {
        "Check folder permissions or choose another destination."
    } else if e.contains("timed out")
        || e.contains("resolve host")
        || e.contains("network is unreachable")
    {
        "Check your connection and retry."
    } else if e.contains("unsupported url") {
        "Try the video page link instead."
    } else if e.contains("404") || e.contains("not available") || e.contains("unavailable") {
        "Video unavailable. Check the original page."
    } else if engine::needs_login(error) {
        "Access restricted. Check the site or sign in."
    } else {
        error
    }
}
type Res = Result<(), String>;
fn model(rows: Vec<Row>) -> ModelRc<Row> {
    std::rc::Rc::new(VecModel::from(rows)).into()
}
fn now() -> i64 {
    chrono::Utc::now().timestamp()
}
fn open(path: &Path, select: bool) -> Res {
    if !path.exists() {
        return Err("This file or folder is no longer available.".into());
    }
    if !select
        && path.is_file()
        && !matches!(
            path.extension()
                .and_then(|v| v.to_str())
                .unwrap_or("")
                .to_lowercase()
                .as_str(),
            "mp4"
                | "mp3"
                | "m4a"
                | "webm"
                | "mkv"
                | "mov"
                | "opus"
                | "flac"
                | "wav"
                | "ogg"
                | "txt"
        )
    {
        return open(path, true);
    }
    let mut c = Command::new("explorer.exe");
    if select {
        c.arg("/select,");
    }
    c.arg(path).spawn().map_err(|e| e.to_string())?;
    Ok(())
}
pub struct State {
    pub lib: Library,
    path: PathBuf,
    tx: Sender<Event>,
    rx: Receiver<Event>,
    workers: HashMap<usize, Stop>,
    read_id: usize,
    reader: Option<Stop>,
    pictures: HashMap<usize, slint::Image>,
    page: Page,
    review: Option<usize>,
    undo: Vec<(usize, Job)>,
    cleared: String,
    checking: Option<String>,
    pending_checks: std::collections::VecDeque<String>,
    tick: u32,
}
impl State {
    pub fn new(lib: Library, path: PathBuf) -> Self {
        let (tx, rx) = channel();
        Self {
            lib,
            path,
            tx,
            rx,
            workers: HashMap::new(),
            read_id: 0,
            reader: None,
            pictures: HashMap::new(),
            page: Page::default(),
            review: None,
            undo: vec![],
            cleared: String::new(),
            checking: None,
            pending_checks: Default::default(),
            tick: 0,
        }
    }
    pub fn save(&self, w: &App) {
        if let Err(e) = self.lib.write(&self.path) {
            w.set_msg(format!("Could not save changes. {e}").into())
        }
    }
    fn enqueue(
        &mut self,
        entries: Vec<engine::Entry>,
        opts: Options,
        start: u32,
        end: u32,
    ) -> usize {
        let mut batch = vec![];
        for e in entries {
            if self.lib.jobs.iter().chain(batch.iter()).any(|j| {
                queue::key(&j.url) == queue::key(&e.url)
                    && j.start == start
                    && j.end == end
                    && !matches!(j.phase, Phase::Done | Phase::Failed)
            }) {
                continue;
            }
            self.lib.next += 1;
            batch.push(Job {
                id: self.lib.next,
                title: e.title,
                list_id: e.list_id,
                video_id: e.video_id,
                bytes: e.bytes,
                duration: e.duration,
                url: e.url,
                key: e.key,
                options: opts.clone(),
                detail: "Queued".into(),
                start,
                end,
                ..Default::default()
            });
        }
        let len = batch.len();
        batch.reverse();
        self.lib.jobs.splice(0..0, batch);
        len
    }
    fn pump(&mut self) {
        let mut slots = self
            .lib
            .settings
            .parallel
            .clamp(1, 8)
            .saturating_sub(self.workers.len());
        for j in self.lib.jobs.iter_mut().rev() {
            if slots == 0 {
                break;
            }
            if j.selection.is_some() || j.phase != Phase::Queued || self.workers.contains_key(&j.id)
            {
                continue;
            }
            j.phase = Phase::Running;
            j.detail = "Starting…".into();
            j.options.rate = self.lib.settings.rate.clone();
            j.line_speed = self.lib.line_speed;
            let job = j.clone();
            let stop = Stop::default();
            self.workers.insert(j.id, stop.clone());
            slots -= 1;
            let tx = self.tx.clone();
            thread::spawn(move || {
                let r = engine::download(&job, &stop, &tx);
                let _ = tx.send(Event::End(job.id, r));
            });
        }
    }
    fn update(&self, manual: bool) {
        let tx = self.tx.clone();
        thread::spawn(move || {
            let note = crate::updates::check(manual, &tx);
            let _ = tx.send(Event::Maintenance(manual, note));
        });
    }
    fn clear(&mut self, w: &App) {
        self.changed(w);
        w.set_access(false);
        w.set_link("".into());
        w.set_start("".into());
        w.set_end("".into())
    }
    pub fn shutdown(&mut self, w: &App, preferred: Option<f32>) {
        let size = w.window().size().to_logical(w.window().scale_factor());
        if size.width >= 680. && size.height >= 500. {
            self.lib.width = size.width;
            self.lib.height = preferred
                .filter(|_| (size.height - 500.).abs() < 1.)
                .unwrap_or(size.height);
        }
        self.stop_read(w);
        for s in self.workers.values() {
            s.store(true, Ordering::Relaxed)
        }
        for j in &mut self.lib.jobs {
            if matches!(j.phase, Phase::Running | Phase::Queued) {
                j.pause()
            }
        }
        // With Settings still open, one bad entry must not lose the other changes.
        let _ = self.apply_fields(w, w.get_settings());
        self.undo.clear();
        self.discard_removed(w);
        self.save(w)
    }
}

pub fn playlist_options(mut o: Options, title: &str) -> Options {
    let component = title
        .chars()
        .take(75)
        .map(|c| {
            if c.is_control() || "<>:/\\|?*%\"".contains(c) {
                '_'
            } else {
                c
            }
        })
        .collect::<String>();
    let folder =
        Path::new(o.folder()).join(format!("Playlist - {}", component.trim_matches([' ', '.'])));
    o.dir = folder.to_string_lossy().into();
    o.sound.clear();
    o
}
