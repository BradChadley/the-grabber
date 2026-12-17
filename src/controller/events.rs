use super::*;
impl State {
    pub(super) fn discard_removed(&mut self, w: &App) {
        if self.lib.cleanup.is_empty() || self.lib.write(&self.path).is_err() {
            return;
        }
        let before = self.lib.cleanup.len();
        let mut budget = 8usize;
        self.lib.cleanup.retain(|p| {
            if self.lib.jobs.iter().any(|j| j.id == p.id) {
                return false;
            }
            if self.undo.iter().any(|(_, j)| j.id == p.id)
                || self.workers.contains_key(&p.id)
                || budget == 0
            {
                return true;
            }
            budget -= 1;
            p.discard().is_err()
        });
        if before != self.lib.cleanup.len() {
            self.save(w)
        }
    }
    pub fn tick(&mut self, w: &App) {
        if self.tick % 500 == 1 {
            self.discard_removed(w)
        }
        if self.tick % 30000 == 50
            && std::env::var_os("GRAB_RUST_DATA").is_none()
            && self.workers.is_empty()
            && self.reader.is_none()
        {
            self.update(false)
        }
        self.tick = self.tick.wrapping_add(1);
        if self.tick % 25 == 1 {
            let receipts = crate::bridge::collect(&home().join("receipts"), &mut self.lib);
            if !receipts.is_empty() {
                if self.lib.write(&self.path).is_ok() {
                    for p in receipts {
                        let _ = fs::remove_file(p);
                    }
                } else {
                    w.set_msg("Could not save browser download history. Retrying…".into())
                }
                self.rows(w);
            }
        }
        if self.tick % 8 == 0 && w.get_link().is_empty() && !w.get_settings() {
            let urls = crate::inbox::take(&home());
            if !urls.is_empty() {
                self.changed(w);
                w.set_link(urls.join(" ").into());
                w.set_msg(
                    format!(
                        "Received {} browser link{}. Press Enter to review.",
                        urls.len(),
                        if urls.len() == 1 { "" } else { "s" }
                    )
                    .into(),
                );
            }
        }
        let mut dirty = false;
        let mut progress = false;
        while let Ok(event) = self.rx.try_recv() {
            match event {
                Event::Cover(id, data) if id == self.read_id => {
                    let p = slint::SharedPixelBuffer::<slint::Rgb8Pixel>::clone_from_slice(
                        &data, 192, 108,
                    );
                    w.set_cover(slint::Image::from_rgb8(p));
                    w.set_has_cover(true);
                }
                Event::Tool(i, v) => match i {
                    0 => w.set_engine_state(v.into()),
                    1 => w.set_ff_state(v.into()),
                    _ => w.set_deno_state(v.into()),
                },
                Event::ReleaseStatus(status, ready) => {
                    w.set_release_status(status.into());
                    w.set_restart_ready(ready);
                }
                Event::Maintenance(manual, msg) => {
                    w.set_updating(false);
                    self.tools(w);
                    if manual || msg.contains("ready on exit") {
                        w.set_msg(if msg.is_empty() {
                            "Helpers up to date".into()
                        } else {
                            msg.into()
                        })
                    }
                }
                Event::Read(id, res) if id == self.read_id => {
                    let checking = self.checking.take();
                    self.reader = None;
                    w.set_busy(false);
                    if let Some(url) = checking {
                        if let Some(f) = self.lib.follows.iter_mut().find(|f| f.url == url) {
                            f.checked = now();
                            dirty = true;
                            match res {
                                Ok(p) => {
                                    if !Path::new(f.options.folder()).is_dir() {
                                        f.problem =
                                            "Folder missing. Reconnect it or choose a folder."
                                                .into();
                                        self.follows(w);
                                        continue;
                                    }
                                    let fresh = match f.fresh(p, &self.lib.history) {
                                        Ok(e) => e,
                                        Err(e) => {
                                            f.problem = e.clone();
                                            self.follows(w);
                                            w.set_msg(e.into());
                                            continue;
                                        }
                                    };
                                    let opts = f.options.clone();
                                    let list = f.list_id.clone();
                                    f.last_new = fresh.len();
                                    f.problem.clear();
                                    let mut retry = 0;
                                    if !list.is_empty() {
                                        for j in &mut self.lib.jobs {
                                            if j.list_id == list
                                                && j.phase == Phase::Failed
                                                && (1..3).contains(&j.follow_attempt)
                                                && !self
                                                    .lib
                                                    .history
                                                    .downloaded
                                                    .get(&list)
                                                    .is_some_and(|ids| ids.contains(&j.video_id))
                                            {
                                                j.phase = Phase::Queued;
                                                j.follow_attempt += 1;
                                                j.detail = format!(
                                                    "Followed · attempt {} of 3",
                                                    j.follow_attempt
                                                );
                                                retry += 1;
                                            }
                                        }
                                    }
                                    let n = self.enqueue(fresh, opts, 0, 0);
                                    for j in self.lib.jobs.iter_mut().take(n) {
                                        j.follow_attempt = 1;
                                    }
                                    self.follows(w);
                                    w.set_msg(format!("Following  ·  {n} new videos queued  ·  {retry} retries").into())
                                }
                                Err(e) => {
                                    f.problem = e.clone();
                                    w.set_msg(e.into());
                                    self.follows(w)
                                }
                            }
                        }
                    } else {
                        match res {
                            Ok(p) => {
                                w.set_msg("".into());
                                if !p.cover.is_empty() {
                                    let cover = p.cover.clone();
                                    let tx = self.tx.clone();
                                    thread::spawn(move || {
                                        if let Some(data) = engine::thumbnail(&cover) {
                                            let _ = tx.send(Event::Cover(id, data));
                                        }
                                    });
                                }
                                let mut p = p;
                                if let Some(req) = self
                                    .review
                                    .and_then(|id| self.lib.jobs.iter().find(|j| j.id == id))
                                    .and_then(|j| j.selection.as_ref())
                                {
                                    match req.apply(&mut p, &self.lib.history) {
                                        Ok(m) => w.set_msg(m.into()),
                                        Err(e) => {
                                            w.set_msg(e.into());
                                            self.review = None;
                                            continue;
                                        }
                                    }
                                } else if self.lib.history.new_only.contains(&p.list_id) {
                                    for e in &mut p.entries {
                                        e.selected = !self.lib.history.has(e)
                                            && !self.lib.jobs.iter().any(|j| {
                                                j.list_id == e.list_id
                                                    && j.video_id == e.video_id
                                                    && !matches!(
                                                        j.phase,
                                                        Phase::Failed | Phase::Done
                                                    )
                                            })
                                    }
                                }
                                self.page = p;
                                self.preview(w)
                            }
                            Err(e) => {
                                if engine::needs_login(&e)
                                    && self.lib.sign_in_origin(w.get_link().trim()).is_ok()
                                {
                                    w.set_access(true);
                                    w.set_msg("".into())
                                } else {
                                    w.set_msg(if engine::needs_login(&e) && self.lib.anonymous_sites.contains(&crate::browser::site(w.get_link().trim()).unwrap_or_default()) {
 "This site needs sign-in. Choose Allow in Settings → Browser and try again."
 }else{failure_hint(&e)}.into())
                                }
                            }
                        }
                    }
                }
                Event::Progress(id, p, msg, speed, received, bytes) => {
                    if let Some(j) = self
                        .lib
                        .jobs
                        .iter_mut()
                        .find(|j| j.id == id && j.phase == Phase::Running)
                    {
                        j.progress = p;
                        j.speed = speed;
                        if speed > 100_000.
                            && speed.is_finite()
                            && j.options.rate.is_empty()
                            && j.start == 0
                            && j.end == 0
                        {
                            j.line_speed = if j.line_speed > 0. {
                                j.line_speed * 0.7 + speed * 0.3
                            } else {
                                speed
                            };
                        }
                        j.received = received;
                        if bytes > 0. {
                            j.bytes = bytes
                        }
                        j.detail = msg;
                        progress = true
                    }
                }
                Event::End(id, r) => {
                    self.workers.remove(&id);
                    dirty = true;
                    if let Some(j) = self
                        .lib
                        .jobs
                        .iter_mut()
                        .find(|j| j.id == id && (j.phase == Phase::Running || r.is_ok()))
                    {
                        match r {
                            Ok(file) => {
                                j.phase = Phase::Done;
                                if j.line_speed > 100_000.
                                    && j.start == 0
                                    && j.end == 0
                                    && j.options.rate.is_empty()
                                {
                                    self.lib.line_speed = j.line_speed;
                                }
                                j.bytes = fs::metadata(&file)
                                    .map(|m| m.len() as f64)
                                    .unwrap_or(j.bytes);
                                j.file = file;
                                j.progress = 1.;
                                j.when = now();
                                j.detail = "Done".into();
                                self.lib.history.note(&j.list_id, &j.video_id);
                                if !j.key.is_empty() && !self.lib.taken.contains(&j.key) {
                                    self.lib.taken.push(j.key.clone())
                                }
                            }
                            Err(e) => {
                                j.phase = Phase::Failed;
                                j.detail = e
                            }
                        }
                    }
                }
                _ => {}
            }
        }
        if dirty {
            self.pump();
            self.save(w)
        }
        if dirty || progress {
            self.rows(w)
        }
        if self.reader.is_none() && !self.pending_checks.is_empty() {
            while let Some(url) = self.pending_checks.pop_front() {
                if self.lib.follows.iter().any(|f| f.url == url) {
                    self.start_read(w, vec![url], true);
                    break;
                }
            }
            self.follows(w)
        }
        if self.tick % 100 == 0
            && self.reader.is_none()
            && !w.get_ready()
            && !w.get_settings()
            && w.get_link().is_empty()
        {
            if let Some(f) = self.lib.follows.iter().find(|f| {
                now().saturating_sub(f.checked)
                    >= if f.problem.is_empty() {
                        3600 * i64::from(self.lib.settings.follow_hours.clamp(1, 24))
                    } else {
                        3600
                    }
            }) {
                self.start_read(w, vec![f.url.clone()], true)
            }
        }
    }
}
