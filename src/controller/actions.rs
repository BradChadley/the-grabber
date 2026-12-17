use super::*;
impl State {
    pub fn action(&mut self, w: &App, what: &str, id: usize) -> Res {
        w.set_msg("".into());
        match what {
            "paste-links" => {
                let clip = arboard::Clipboard::new()
                    .and_then(|mut c| c.get_text())
                    .map_err(|_| "Copy a video link first.")?;
                let urls = queue::links(&clip);
                if urls.is_empty() || !urls.iter().all(|s| valid_url(s)) {
                    return Err("Copy one or more video links first.".into());
                }
                self.changed(w);
                w.set_link(urls.join(" ").into());
                return self.inspect(w);
            }
            "signin-row" => {
                if w.get_busy() {
                    return Err("Finish reading the current link first.".into());
                }
                let j = self
                    .lib
                    .jobs
                    .iter()
                    .find(|j| j.id == id)
                    .ok_or("Download removed.")?;
                let url = j.url.clone();
                let origin = self.lib.sign_in_origin(&url)?;
                self.clear(w);
                w.set_link(url.into());
                w.set_access(true);
                w.set_msg(format!("Retrying requires access to {origin}.").into());
                return Ok(());
            }
            "previous" => {
                let j = self
                    .lib
                    .jobs
                    .iter()
                    .find(|j| j.id == w.get_previous() as usize)
                    .ok_or("The previous download was removed.")?;
                return open(Path::new(&j.file), true);
            }
            "forget-separate" => {
                if self.reader.is_some() || !self.workers.is_empty() {
                    return Err("Finish or pause downloads and link checks first.".into());
                }
                let result =
                    crate::browser::remove_separate(w.get_link().trim(), &w.get_browser_name());
                self.connections(w);
                self.rows(w);
                result?;
                w.set_msg("Separate browser profile removed.".into());
                return Ok(());
            }
            "signin" => {
                self.lib.sign_in_origin(w.get_link().trim())?;
                crate::browser::launch(
                    w.get_link().trim(),
                    &w.get_browser_name(),
                    w.get_separate(),
                )?;
                w.set_login_step(true);
                return Ok(());
            }
            "connect" | "file-session" => {
                let name = w.get_browser_name();
                self.lib.sign_in_origin(w.get_link().trim())?;
                crate::browser::connect(
                    w.get_link().trim(),
                    if what == "connect" {
                        name.as_str()
                    } else {
                        "file"
                    },
                    w.get_separate(),
                )?;
                self.connections(w);
                self.rows(w);
                w.set_access(false);
                let origin = crate::browser::site(w.get_link().trim())?;
                let failed = self
                    .lib
                    .jobs
                    .iter_mut()
                    .filter(|j| {
                        j.phase == Phase::Failed
                            && j.selection.is_none()
                            && engine::needs_login(&j.detail)
                            && crate::browser::site(&j.url).ok().as_ref() == Some(&origin)
                    })
                    .collect::<Vec<_>>();
                if !failed.is_empty()
                    && rfd::MessageDialog::new()
                        .set_title("Retry downloads")
                        .set_description(format!(
                            "Retry {} downloads that required sign-in at {origin}?",
                            failed.len()
                        ))
                        .set_buttons(rfd::MessageButtons::YesNo)
                        .show()
                        == rfd::MessageDialogResult::Yes
                {
                    for j in failed {
                        j.phase = Phase::Queued;
                        j.detail = "Queued".into();
                    }
                    self.pump();
                    self.rows(w);
                    self.save(w);
                }
                let review = self.review;
                self.changed(w);
                let result = self.inspect(w);
                self.review = review;
                return result;
            }
            "block-current" | "block-site" | "allow-site" => {
                if what == "allow-site" {
                    let origin = self
                        .lib
                        .anonymous_sites
                        .iter()
                        .nth(id)
                        .cloned()
                        .ok_or("Site already removed.")?;
                    self.lib.anonymous_sites.remove(&origin);
                    w.set_msg(
                        "You can sign in to this site again. The Grabber still asks you first."
                            .into(),
                    );
                } else {
                    let link = if what == "block-current" {
                        w.get_link().trim().to_string()
                    } else {
                        crate::browser::origins()
                            .get(id)
                            .cloned()
                            .ok_or("Site disconnected.")?
                    };
                    self.lib.anonymous_only(&link)?;
                    w.set_access(false);
                    w.set_msg(
                        "The Grabber won’t use a sign-in on this site. You can change that in Settings, under Browser."
                            .into(),
                    );
                }
                self.connections(w);
                self.rows(w);
                self.save(w);
                return Ok(());
            }
            "copy-extension" => {
                arboard::Clipboard::new()
                    .and_then(|mut c| c.set_text(home().join("extension").display().to_string()))
                    .map_err(|e| e.to_string())?;
                w.set_msg("Extension folder copied.".into());
                return Ok(());
            }
            "disconnect-one" => {
                let origins = crate::browser::origins();
                crate::browser::disconnect(origins.get(id).ok_or("Site disconnected.")?);
                self.connections(w);
                self.rows(w);
                w.set_msg("Disconnected. The Grabber won’t use your sign-in there anymore.".into());
                return Ok(());
            }
            "disconnect" => {
                crate::browser::forget();
                self.connections(w);
                self.rows(w);
                w.set_msg("Disconnected. The Grabber won’t use your sign-ins anymore.".into());
                return Ok(());
            }
            "bookmark" => return crate::browser::register(false),
            "extension" => {
                crate::browser::register(true)?;
                w.set_edit_setting("guide".into());
                w.set_msg("On your browser’s Extensions page, turn on Developer mode, choose Load unpacked and pick the folder that opened.".into());
                return Ok(());
            }
            "restart" => {
                if !self.workers.is_empty() || self.reader.is_some() {
                    return Err(
                        "Pause downloads and finish checking links before restarting.".into(),
                    );
                }
                self.apply_fields(w, w.get_settings())?;
                self.lib
                    .write(&self.path)
                    .map_err(|e| format!("Could not save before restart. {e}"))?;
                crate::updates::restart().map_err(|e| e.to_string())?;
                w.set_restarting(true);
                slint::quit_event_loop().map_err(|e| e.to_string())?;
                return Ok(());
            }
            "engine-update" => {
                w.set_updating(true);
                let tx = self.tx.clone();
                w.set_msg("Updating yt-dlp…".into());
                thread::spawn(move || {
                    let _ = tx.send(Event::Maintenance(true, crate::updates::engine_only()));
                });
                return Ok(());
            }
            "update" => {
                w.set_msg("Checking the app and media tools…".into());
                w.set_updating(true);
                self.update(true);
                return Ok(());
            }
            "settings" => {
                if w.get_settings() {
                    if let Err(reason) = self.apply_fields(w, true) {
                        w.set_msg(format!("Your changes weren’t saved. {reason}").into());
                    }
                } else if let Err(reason) = self.sync(w) {
                    w.set_msg(format!("Using the saved settings. {reason}").into());
                }
                w.set_edit_setting("".into());
                w.set_settings(!w.get_settings());
                if w.get_settings() {
                    w.set_section(1);
                    w.set_installed(crate::updates::installed());
                    if !w.get_updating() {
                        let tx = self.tx.clone();
                        thread::spawn(move || {
                            if let Some(v) = crate::updates::ready() {
                                let _ = tx
                                    .send(Event::ReleaseStatus(format!("{v} ready on exit"), true));
                            }
                        });
                    }
                }
                self.display(w);
                self.destination(w);
            }
            "folder" => {
                if !w.get_settings() && self.review.is_some() {
                    return Err("This playlist uses its original folder. Start a new download to change it.".into());
                }
                if let Some(p) = rfd::FileDialog::new().pick_folder() {
                    let s = p.to_string_lossy().to_string().into();
                    if id == 0 {
                        w.set_dir(s)
                    } else {
                        w.set_sound(s)
                    }
                    self.destination(w);
                }
            }
            "open-video" | "open-audio" => {
                let folder = if what == "open-video" || w.get_sound().is_empty() {
                    w.get_dir()
                } else {
                    w.get_sound()
                };
                let path = Path::new(folder.as_str());
                fs::create_dir_all(path).map_err(|e| e.to_string())?;
                open(path, false)?
            }
            "open-dir" => {
                let path = Path::new(self.lib.settings.folder());
                fs::create_dir_all(path).map_err(|e| e.to_string())?;
                open(path, false)?
            }
            "guide" => {
                let p = std::env::current_exe()
                    .map_err(|e| e.to_string())?
                    .with_file_name("Setup.txt");
                open(&p, false)?
            }
            "import" => {
                let raw = fs::read(old().join("state.json"))
                    .map_err(|_| "Couldn’t read your settings from The Grabber 0.8.")?;
                let data = serde_json::from_slice(&raw).map_err(|e| e.to_string())?;
                let mut merged = self.lib.clone();
                let count = merged.import(&data)?;
                let lists =
                    merged
                        .history
                        .load(&old().join("lists"), &data, &mut merged.follows)?;
                merged.write(&self.path).map_err(|e| e.to_string())?;
                self.lib = merged;
                self.display(w);
                w.set_msg(
                    format!("Imported {count} rows and {lists} playlist histories. Review unfinished lists before downloading.")
                        .into(),
                )
            }
            "set-format" => {
                let o = &mut self.lib.settings;
                if o.quality == "Audio" {
                    o.audio = ["mp3", "m4a", "orig"][id.min(2)].into()
                } else {
                    o.video = ["mp4", "webm", "orig"][id.min(2)].into()
                }
                self.fmt(w)
            }
            "select" | "all" | "none" | "new" => {
                if !self.page.list_id.is_empty() {
                    if what == "new" {
                        self.lib.history.new_only.insert(self.page.list_id.clone());
                    } else {
                        self.lib.history.new_only.remove(&self.page.list_id);
                    }
                    self.save(w)
                }
                for (i, e) in self.page.entries.iter_mut().enumerate() {
                    match what {
                        "select" if i == id => e.selected = !e.selected,
                        "all" => e.selected = true,
                        "none" => e.selected = false,
                        "new" => {
                            e.selected = if e.list_id.is_empty() {
                                !self.lib.taken.contains(&e.key)
                            } else {
                                !self.lib.history.has(e)
                            } && !self.lib.jobs.iter().any(|j| {
                                !matches!(j.phase, Phase::Failed | Phase::Done)
                                    && queue::key(&j.url) == queue::key(&e.url)
                            })
                        }
                        _ => {}
                    }
                }
                self.preview(w);
                return Ok(());
            }
            "follow" => {
                self.sync(w)?;
                let url = w.get_link().to_string();
                if let Some(i) = self.lib.follows.iter().position(|f| f.url == url) {
                    self.lib.follows.remove(i);
                } else {
                    let follow = Follow {
                        list_id: self.page.list_id.clone(),
                        url,
                        title: self.page.title.clone(),
                        last_new: 0,
                        problem: String::new(),
                        options: if let Some(folder) = self
                            .lib
                            .history
                            .folder(&self.page.list_id, self.lib.settings.folder())
                        {
                            let mut o = self.lib.settings.clone();
                            o.dir = folder.into();
                            o.sound.clear();
                            o
                        } else {
                            playlist_options(self.lib.settings.clone(), &self.page.title)
                        },
                        seen: self.page.entries.iter().map(|e| e.key.clone()).collect(),
                        checked: now(),
                    };
                    fs::create_dir_all(follow.options.folder())
                        .map_err(|e| format!("Cannot create the playlist folder. {e}"))?;
                    self.lib.follows.push(follow);
                    w.set_msg("Following. Check the schedule in Settings.".into())
                }
                self.follows(w)
            }
            "check-all" => {
                if self.reader.is_some() {
                    return Err("Finish reading the current link first.".into());
                }
                self.pending_checks = self.lib.follows.iter().map(|f| f.url.clone()).collect();
                self.follows(w);
                return Ok(());
            }
            "cancel-checks" => {
                self.pending_checks.clear();
                if self.checking.is_some() {
                    self.stop_read(w)
                }
                self.follows(w);
                return Ok(());
            }
            "check" => {
                if self.reader.is_some() {
                    return Err("A link is already being read.".into());
                }
                if let Some(f) = self.lib.follows.get(id) {
                    self.start_read(w, vec![f.url.clone()], true);
                    w.set_msg("Checking for new videos…".into())
                }
            }
            "follow-folder" => {
                if let Some(f) = self.lib.follows.get_mut(id)
                    && let Some(p) = rfd::FileDialog::new().pick_folder()
                {
                    f.options.dir = p.to_string_lossy().into();
                    f.options.sound.clear();
                    if f.problem.starts_with("Folder missing") {
                        f.problem.clear();
                        f.checked = 0;
                    }
                    self.follows(w);
                }
            }
            "unfollow" => {
                if id < self.lib.follows.len() {
                    let f = self.lib.follows.remove(id);
                    self.pending_checks.retain(|url| url != &f.url);
                    if self.checking.as_ref() == Some(&f.url) {
                        self.stop_read(w)
                    }
                    self.follows(w)
                }
            }
            "download" => {
                self.sync(w)?;
                let start = seconds(&w.get_start()).ok_or("Enter a start like 1:30.")?;
                let end = seconds(&w.get_end()).ok_or("Enter an end like 2:30.")?;
                if end != 0 && end <= start {
                    return Err("The end must come after the start.".into());
                }
                let entries = self
                    .page
                    .entries
                    .iter()
                    .filter(|e| e.selected)
                    .cloned()
                    .collect();
                let opts = self.output_options(w);
                if !self.page.list
                    && self
                        .page
                        .entries
                        .first()
                        .is_some_and(|e| e.duration > 0. && start as f64 >= e.duration)
                {
                    return Err("Start is past the end of the video.".into());
                }
                if self.page.list && valid_url(w.get_link().trim()) && self.review.is_none() {
                    self.lib.history.remember(
                        &self.page.list_id,
                        self.lib.settings.folder(),
                        &opts.dir,
                    );
                }
                if self.enqueue(entries, opts, start, end) == 0 {
                    return Err("Select a video that isn't already in the queue.".into());
                }
                if w.get_has_cover() && !self.page.list {
                    self.pictures.insert(self.lib.next, w.get_cover());
                }
                if let Some(id) = self.review {
                    let queued: std::collections::BTreeSet<_> = self
                        .lib
                        .jobs
                        .iter()
                        .filter(|j| j.list_id == self.page.list_id)
                        .map(|j| j.video_id.clone())
                        .collect();
                    if let Some(job) = self.lib.jobs.iter_mut().find(|j| j.id == id) {
                        if let Some(selection) = &mut job.selection {
                            let mut remaining = selection.ids.clone().unwrap_or_default();
                            remaining.retain(|video| {
                                !queued.contains(video)
                                    && !selection.complete.contains(video)
                                    && !self
                                        .lib
                                        .history
                                        .downloaded
                                        .get(&selection.list)
                                        .is_some_and(|set| set.contains(video))
                            });
                            if remaining.is_empty() {
                                self.lib.jobs.retain(|j| j.id != id)
                            } else {
                                job.detail = format!("{} still to review", remaining.len());
                                selection.ids = Some(remaining)
                            }
                        }
                    }
                }
                self.clear(w);
                w.set_kind("All".into());
                w.set_page_no(1);
                w.set_query("".into());
                w.set_search(false)
            }
            "clear" => {
                if !w.get_link().is_empty() {
                    self.cleared = w.get_link().into();
                    self.undo.clear()
                }
                self.clear(w)
            }
            "undo" => {
                if !self.cleared.is_empty() {
                    self.changed(w);
                    w.set_link(std::mem::take(&mut self.cleared).into())
                } else {
                    for (i, j) in self.undo.drain(..).rev() {
                        self.lib.cleanup.retain(|p| p.id != j.id);
                        self.lib.jobs.insert(i.min(self.lib.jobs.len()), j)
                    }
                }
            }
            "clean" => {
                self.undo.clear();
                self.cleared.clear();
                for i in (0..self.lib.jobs.len()).rev() {
                    if matches!(self.lib.jobs[i].phase, Phase::Done | Phase::Failed)
                        && queue::matches(
                            &self.lib.jobs[i],
                            &w.get_query().to_lowercase(),
                            &w.get_kind(),
                        )
                    {
                        if let Some(p) = crate::stage::Pending::for_job(&self.lib.jobs[i]) {
                            self.lib.cleanup.push(p)
                        }
                        self.undo.push((i, self.lib.jobs.remove(i)))
                    }
                }
            }
            "resume" | "retry" | "pause" => {
                let q = w.get_query().to_lowercase();
                let kind = w.get_kind();
                for j in &mut self.lib.jobs {
                    if j.selection.is_some() || !queue::matches(j, &q, &kind) {
                        continue;
                    }
                    if what == "pause" && matches!(j.phase, Phase::Running | Phase::Queued) {
                        if let Some(s) = self.workers.get(&j.id) {
                            s.store(true, Ordering::Relaxed)
                        }
                        j.pause();
                        continue;
                    }
                    if (what == "resume" && j.phase == Phase::Paused)
                        || (what == "retry" && j.phase == Phase::Failed)
                    {
                        j.phase = Phase::Queued;
                        j.detail = "Queued".into()
                    }
                }
            }
            "next" | "last" => {
                let mut waiting = self.lib.jobs.iter().filter(|j| j.phase == Phase::Queued);
                if let Some(to) = if what == "next" {
                    waiting.next_back()
                } else {
                    waiting.next()
                }
                .map(|j| j.id)
                {
                    queue::reorder(&mut self.lib.jobs, id, to, "", "Waiting");
                }
            }
            "again" | "page" | "details" | "list-retry" => {
                let j = self
                    .lib
                    .jobs
                    .iter()
                    .find(|j| j.id == id)
                    .ok_or("Download removed.")?;
                match what {
                    "details" => {
                        rfd::MessageDialog::new()
                            .set_title(&j.title)
                            .set_description(&j.detail)
                            .show();
                    }
                    "list-retry" => {
                        let list = j.list_id.clone();
                        if list.is_empty() {
                            return Err("This video has no playlist.".into());
                        }
                        let count = queue::retry_list(&mut self.lib.jobs, &list);
                        w.set_msg(format!("Queued {count} failed playlist entries.").into());
                    }
                    _ if !valid_url(&j.url) => return Err("No page address available.".into()),
                    "page" => webbrowser::open(&j.url).map_err(|e| e.to_string())?,
                    _ => {
                        if w.get_busy() {
                            return Err("Finish reading the current link first.".into());
                        }
                        w.set_link(j.url.clone().into());
                        w.set_start("".into());
                        w.set_end("".into());
                        return self.inspect(w);
                    }
                }
            }
            "copy-file" => {
                if let Some(j) = self.lib.jobs.iter().find(|j| j.id == id) {
                    let p = Path::new(&j.file);
                    if !p.is_file() {
                        return Err("The file is no longer available.".into());
                    }
                    arboard::Clipboard::new()
                        .and_then(|mut c| c.set().file_list(&[p]))
                        .map_err(|e| e.to_string())?;
                    w.set_msg("File copied".into())
                }
            }
            "copy" => {
                if let Some(j) = self.lib.jobs.iter().find(|j| j.id == id) {
                    arboard::Clipboard::new()
                        .and_then(|mut c| c.set_text(j.url.clone()))
                        .map_err(|e| e.to_string())?;
                    w.set_msg("Link copied".into())
                }
            }
            "row" | "remove" | "show" => {
                let Some(i) = self.lib.jobs.iter().position(|j| j.id == id) else {
                    return Ok(());
                };
                if what == "row"
                    && self.lib.jobs[i].phase == Phase::Paused
                    && self.lib.jobs[i].selection.is_some()
                {
                    let old = self.lib.jobs[i].clone();
                    if w.get_busy() {
                        return Err("Finish reading the current link first.".into());
                    }
                    w.set_link(old.url.into());
                    self.lib.settings.quality = old.options.quality;
                    self.lib.settings.video = old.options.video;
                    self.lib.settings.audio = old.options.audio;
                    self.fmt(w);
                    w.set_lang(old.options.lang.into());
                    w.set_subs(old.options.subs);
                    w.set_sponsors(old.options.sponsors);
                    w.set_start("".into());
                    w.set_end("".into());
                    self.inspect(w)?;
                    self.review = Some(id);
                    return Ok(());
                }
                let j = &mut self.lib.jobs[i];
                if what == "show" || (what == "row" && j.phase == Phase::Done) {
                    return open(Path::new(&j.file), what == "show");
                }
                if let Some(s) = self.workers.get(&id) {
                    s.store(true, Ordering::Relaxed)
                }
                if what == "remove" {
                    if matches!(j.phase, Phase::Running | Phase::Queued) {
                        j.pause()
                    }
                    self.cleared.clear();
                    if let Some(p) = crate::stage::Pending::for_job(j) {
                        self.lib.cleanup.push(p)
                    }
                    self.undo = vec![(i, self.lib.jobs.remove(i))]
                } else if matches!(j.phase, Phase::Running | Phase::Queued) {
                    j.pause()
                } else {
                    j.phase = Phase::Queued;
                    j.detail = "Queued".into()
                }
            }
            _ => {}
        }
        self.pump();
        self.rows(w);
        self.save(w);
        Ok(())
    }
}
