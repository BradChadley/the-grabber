use super::*;
impl State {
    pub fn sample_playlist(&mut self, w: &App) {
        self.page = Page {
            title: "A weekend on the coast".into(),
            list: true,
            list_id: "fixture".into(),
            entries: [
                "Taking the ferry",
                "A walk along the cliffs",
                "Sunset at the lighthouse",
            ]
            .into_iter()
            .enumerate()
            .map(|(i, title)| engine::Entry {
                title: title.into(),
                url: format!("https://example.org/sample/{i}"),
                key: format!("video{i}"),
                selected: true,
                meta: ["4:28", "12:06", "6:17"][i].into(),
                ..Default::default()
            })
            .collect(),
            ..Default::default()
        };
        w.set_link("https://example.org/playlist".into());
        self.preview(w);
    }
    pub(super) fn output_options(&self, w: &App) -> Options {
        let mut opts = self.lib.settings.clone();
        opts.dir = w.get_dir().into();
        opts.sound = w.get_sound().into();
        if let Some(j) = self
            .review
            .and_then(|id| self.lib.jobs.iter().find(|j| j.id == id))
        {
            opts.dir = j.options.dir.clone();
            opts.sound.clear();
        }
        if self.page.list && valid_url(w.get_link().trim()) {
            let root = opts.folder().to_owned();
            if let Some(folder) = self.lib.history.folder(&self.page.list_id, &root) {
                opts.dir = folder.into();
                opts.sound.clear();
            } else {
                opts = playlist_options(opts, &self.page.title);
            }
        }
        opts
    }
    pub(super) fn destination(&self, w: &App) {
        let options = self.output_options(w);
        w.set_destination(options.folder().into());
    }
    pub(super) fn preview(&self, w: &App) {
        self.destination(w);
        w.set_new_only(self.lib.history.new_only.contains(&self.page.list_id));
        w.set_ready(!self.page.entries.is_empty());
        w.set_list(self.page.list);
        let mut sizes = vec![SharedString::from("Best")];
        let heights = if self.page.heights.is_empty() {
            &[4320, 2160, 1440, 1080, 720, 480, 360, 240, 144][..]
        } else {
            &self.page.heights[..]
        };
        sizes.extend(heights.iter().map(|n| SharedString::from(format!("{n}p"))));
        sizes.push("Audio".into());
        if !sizes.contains(&w.get_quality()) {
            sizes.push(w.get_quality());
        }
        w.set_sizes(ModelRc::new(VecModel::from(sizes)));
        w.set_tracks(ModelRc::new(VecModel::from(
            self.page
                .languages
                .iter()
                .map(|s| SharedString::from(s.as_str()))
                .collect::<Vec<_>>(),
        )));
        w.set_heading(self.page.title.clone().into());
        w.set_chosen(self.page.entries.iter().filter(|e| e.selected).count() as i32);
        let have = |e: &engine::Entry| {
            if !e.list_id.is_empty() {
                return self.lib.history.has(e);
            }
            self.lib.taken.contains(&e.key)
                || self.lib.jobs.iter().any(|j| {
                    j.phase == Phase::Done
                        && (queue::key(&j.url) == queue::key(&e.url) || j.key == e.key)
                })
        };
        let previous = if self.page.list {
            None
        } else {
            self.page.entries.first().and_then(|e| {
                self.lib.jobs.iter().find(|j| {
                    j.phase == Phase::Done
                        && (queue::key(&j.url) == queue::key(&e.url)
                            || (!e.key.is_empty() && j.key == e.key))
                        && Path::new(&j.file).is_file()
                })
            })
        };
        w.set_previous(previous.map_or(0, |j| j.id as i32));
        w.set_subheading(
            if self.page.list {
                format!(
                    "{} videos  ·  {} selected",
                    self.page.entries.len(),
                    w.get_chosen()
                )
            } else if let Some(e) = self.page.entries.first() {
                if have(e) {
                    "Already grabbed  ·  Download again if you want another copy".into()
                } else {
                    e.meta.clone()
                }
            } else {
                String::new()
            }
            .into(),
        );
        w.set_entries(model(
            self.page
                .entries
                .iter()
                .enumerate()
                .map(|(i, e)| Row {
                    id: i as i32,
                    title: e.title.clone().into(),
                    status: if e.selected { "✓" } else { " " }.into(),
                    info: if have(e) {
                        "Already grabbed".into()
                    } else {
                        e.meta.clone().into()
                    },
                    ..Default::default()
                })
                .collect(),
        ));
        self.follows(w)
    }
    pub fn changed(&mut self, w: &App) {
        if self.checking.is_none() {
            self.stop_read(w)
        }
        w.set_start("".into());
        w.set_end("".into());
        w.set_login_step(false);
        w.set_login_options(false);
        self.page = Page::default();
        self.review = None;
        w.set_has_cover(false);
        w.set_ready(false);
        w.set_extra(false);
        w.set_msg("".into());
    }
    pub(super) fn stop_read(&mut self, w: &App) {
        if let Some(s) = self.reader.take() {
            s.store(true, Ordering::Relaxed)
        }
        self.read_id += 1;
        self.checking = None;
        w.set_busy(false)
    }
    pub(super) fn start_read(&mut self, w: &App, urls: Vec<String>, follow: bool) {
        self.stop_read(w);
        let id = self.read_id;
        let stop = Stop::default();
        self.reader = Some(stop.clone());
        let tx = self.tx.clone();
        if follow {
            self.checking = Some(urls[0].clone());
            self.follows(w)
        } else {
            w.set_busy(true);
            w.set_msg("Reading video details…".into());
        }
        thread::spawn(move || {
            let mut errors = vec![];
            let mut result = Page {
                list: urls.len() > 1,
                title: format!("{} links", urls.len()),
                ..Default::default()
            };
            for url in urls {
                if stop.load(Ordering::Relaxed) {
                    return;
                }
                match engine::read(&url, &stop) {
                    Ok(p) => {
                        if !result.list {
                            result = p
                        } else {
                            result.entries.extend(p.entries)
                        }
                    }
                    Err(e) => {
                        errors.push(e);
                        continue;
                    }
                }
            }
            if result.entries.is_empty() {
                let _ = tx.send(Event::Read(id, Err(errors.join(" · "))));
                return;
            }
            if !errors.is_empty() {
                result
                    .title
                    .push_str(&format!("  ·  {} unavailable", errors.len()))
            }
            let _ = tx.send(Event::Read(id, Ok(result)));
        });
    }
    pub fn inspect(&mut self, w: &App) -> Res {
        if w.get_busy() {
            self.stop_read(w);
            w.set_msg("".into());
            return Ok(());
        }
        if w.get_link().trim().is_empty() {
            let clip = arboard::Clipboard::new()
                .and_then(|mut c| c.get_text())
                .map_err(|_| "Copy a video link first.")?;
            w.set_link(clip.split_whitespace().collect::<Vec<_>>().join(" ").into())
        }
        let urls: Vec<_> = queue::links(&w.get_link());
        if urls.is_empty() || urls.iter().any(|s| !valid_url(s)) {
            return Err("Paste one or more HTTP or HTTPS links.".into());
        }
        self.changed(w);
        w.set_link(urls.join(" ").into());
        self.start_read(w, urls, false);
        Ok(())
    }
}
