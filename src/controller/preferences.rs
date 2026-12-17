use super::*;
impl State {
    pub(super) fn connections(&self, w: &App) {
        w.set_connection(crate::browser::label().into());
        w.set_connected(!crate::browser::origins().is_empty());
        w.set_blocked(model(
            self.lib
                .anonymous_sites
                .iter()
                .enumerate()
                .map(|(i, name)| Row {
                    id: i as i32,
                    title: name.as_str().into(),
                    ..Default::default()
                })
                .collect(),
        ));
        w.set_sites(model(
            crate::browser::sites()
                .into_iter()
                .enumerate()
                .map(|(i, name)| Row {
                    id: i as i32,
                    title: name.into(),
                    ..Default::default()
                })
                .collect(),
        ))
    }
    pub fn display(&self, w: &App) {
        let s = &self.lib.settings;
        self.connections(w);
        let choices = ["firefox", "edge", "chrome", "brave"]
            .into_iter()
            .filter(|b| crate::browser::browser_exe(b).is_some())
            .collect::<Vec<_>>();
        let selected = choices
            .iter()
            .copied()
            .find(|b| *b == s.browser)
            .or_else(|| choices.first().copied())
            .unwrap_or("firefox");
        w.set_browser_name(selected.into());
        w.set_browsers(ModelRc::new(VecModel::from(
            choices
                .into_iter()
                .map(SharedString::from)
                .collect::<Vec<_>>(),
        )));
        w.set_separate(s.separate);
        w.set_dir(s.dir.clone().into());
        w.set_sound(s.sound.clone().into());
        w.set_parallel(s.parallel as i32);
        w.set_frequency(s.follow_hours.clamp(1, 24));
        w.set_lang(s.lang.clone().into());
        w.set_subs(s.subs);
        w.set_sponsors(s.sponsors);
        w.set_names(s.names.clone().into());
        w.set_bitrate(s.bitrate.clone().into());
        w.set_rate(s.rate.clone().into());
        self.fmt(w);
        self.tools(w);
        self.rows(w);
        self.follows(w)
    }
    pub(super) fn tools(&self, w: &App) {
        if !w.get_settings() {
            return;
        }
        for (i, name) in ["yt-dlp", "ffmpeg", "deno"].into_iter().enumerate() {
            let tx = self.tx.clone();
            thread::spawn(move || {
                let _ = tx.send(Event::Tool(i, engine::describe_tool(name)));
            });
        }
    }
    pub(super) fn fmt(&self, w: &App) {
        let o = &self.lib.settings;
        w.set_quality(o.quality.clone().into());
        w.set_format(
            if o.quality == "Audio" {
                &o.audio
            } else {
                &o.video
            }
            .to_uppercase()
            .into(),
        )
    }
    pub fn sync(&mut self, w: &App) -> Res {
        self.apply_fields(w, false)
    }
    pub(super) fn apply_fields(&mut self, w: &App, closing: bool) -> Res {
        let mut s = self.lib.settings.clone();
        s.browser = w.get_browser_name().into();
        s.separate = w.get_separate();
        s.dir = w.get_dir().into();
        s.sound = w.get_sound().into();
        s.parallel = w.get_parallel() as usize;
        s.follow_hours = w.get_frequency().clamp(1, 24);
        s.rate = w.get_rate().trim().into();
        s.lang = w.get_lang().trim().into();
        s.subs = w.get_subs();
        s.sponsors = w.get_sponsors();
        s.bitrate = w.get_bitrate().into();
        s.names = w.get_names().into();
        let mut errors = Vec::new();
        if closing {
            if let Err(reason) = s.validate_rate() {
                s.rate = self.lib.settings.rate.clone();
                if s.validate_rate().is_err() {
                    s.rate.clear();
                }
                errors.push(reason);
            }
            let checked = s.check_lang();
            if checked.is_err() || s.lang.is_empty() {
                s.lang = self.lib.settings.lang.clone();
                if s.lang.is_empty() || s.check_lang().is_err() {
                    s.lang = "en".into();
                }
            }
            errors.extend(checked.err());
        }
        s.validate()?;
        if !errors.is_empty() {
            let what = if errors.len() == 1 {
                "That entry wasn’t saved."
            } else {
                "Those entries weren’t saved."
            };
            w.set_msg(format!("{what} {}", errors.join(" ")).into());
        }
        self.lib.settings = s;
        Ok(())
    }
    pub fn pick(&mut self, w: &App, q: SharedString) {
        self.lib.settings.quality = q.into();
        self.fmt(w);
        self.destination(w);
        self.save(w)
    }
}
