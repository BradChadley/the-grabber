use super::*;
impl State {
    pub fn drop_row(&mut self, w: &App, a: usize, b: usize) {
        queue::reorder(
            &mut self.lib.jobs,
            a,
            b,
            &w.get_query().to_lowercase(),
            &w.get_kind(),
        );
        self.rows(w);
        self.save(w)
    }
    pub fn rows(&self, w: &App) {
        let kind = w.get_kind();
        let filter = w.get_query().to_lowercase();
        let mut active = 0;
        let mut sum = 0.;
        let filtered: Vec<_> = self
            .lib
            .jobs
            .iter()
            .filter(|j| queue::matches(j, &filter, &kind))
            .collect();
        let n = filtered.len();
        let count = |phase: Phase| filtered.iter().filter(|j| j.phase == phase).count() as i32;
        let running = count(Phase::Running);
        let paused = count(Phase::Paused);
        let waiting = count(Phase::Queued);
        let failed = count(Phase::Failed);
        w.set_grabbing(running);
        w.set_completed(count(Phase::Done));
        w.set_failed(failed);
        w.set_can_pause(running + waiting > 0);
        w.set_can_resume(
            filtered
                .iter()
                .any(|j| j.phase == Phase::Paused && j.selection.is_none()),
        );
        w.set_queue_note(
            [(waiting, "waiting"), (paused, "paused"), (failed, "failed")]
                .into_iter()
                .filter(|(n, _)| *n > 0)
                .map(|(n, s)| format!("{n} {s}"))
                .collect::<Vec<_>>()
                .join("  ·  ")
                .into(),
        );
        w.set_transfer(queue::summary(&self.lib.jobs).into());
        let pages = n.div_ceil(queue::PAGE).max(1) as i32;
        let page = w.get_page_no().clamp(1, pages);
        let mut skip = (page - 1) as usize * queue::PAGE;
        let mut rows = Vec::with_capacity(queue::PAGE);
        let next = self
            .lib
            .jobs
            .iter()
            .rev()
            .find(|j| j.phase == Phase::Queued)
            .map(|j| j.id);
        for j in &self.lib.jobs {
            if j.phase == Phase::Running {
                active += 1;
                sum += j.progress
            }
            if !queue::matches(j, &filter, &kind) {
                continue;
            }
            if skip > 0 {
                skip -= 1;
                continue;
            }
            if rows.len() == queue::PAGE {
                continue;
            }
            let action = match j.phase {
                Phase::Queued | Phase::Running => "Pause",
                Phase::Paused if j.selection.is_some() => "Review",
                Phase::Paused => "Resume",
                Phase::Done => "Open",
                Phase::Failed
                    if engine::needs_login(&j.detail)
                        && self.lib.sign_in_origin(&j.url).is_ok()
                        && !crate::browser::authorized(&j.url) =>
                {
                    "Sign in"
                }
                Phase::Failed => "Retry",
            };
            let extra = if j.phase == Phase::Done && j.when > 0 {
                chrono::DateTime::from_timestamp(j.when, 0)
                    .map(|t| format!("  ·  {}", t.with_timezone(&chrono::Local).format("%b %e")))
                    .unwrap_or_default()
            } else {
                String::new()
            };
            rows.push(Row {
                id: j.id as i32,
                playlist: !j.list_id.is_empty(),
                jump: j.phase == Phase::Queued && next != Some(j.id),
                picture: self.pictures.get(&j.id).cloned().unwrap_or_default(),
                has_picture: self.pictures.contains_key(&j.id),
                title: j.title.clone().into(),
                info: format!(
                    "{}  ·  {}{extra}",
                    j.label(),
                    if j.phase == Phase::Failed {
                        failure_hint(&j.detail)
                    } else {
                        &j.detail
                    }
                )
                .into(),
                action: action.into(),
                status: if j.url.is_empty() && j.phase == Phase::Done {
                    "Browser".into()
                } else {
                    format!("{:?}", j.phase).into()
                },
                progress: j.progress,
            });
        }
        w.set_total(if active == 0 {
            -1.
        } else {
            sum / active as f32
        });
        w.set_page_no(page);
        w.set_pages(pages);
        w.set_matches(n as i32);
        w.set_jobs(model(rows));
        w.set_count(self.lib.jobs.len() as i32);
        w.set_can_undo(!self.undo.is_empty() || !self.cleared.is_empty())
    }
    pub(super) fn follows(&self, w: &App) {
        w.set_checking_lists(self.checking.is_some() || !self.pending_checks.is_empty());
        let rows: Vec<Row> = self
            .lib
            .follows
            .iter()
            .enumerate()
            .map(|(i, f)| Row {
                id: i as i32,
                title: f.title.clone().into(),
                info: if self.checking.as_deref() == Some(&f.url) {
                    "Checking…".into()
                } else if self.pending_checks.contains(&f.url) {
                    "Waiting to check".into()
                } else if f.problem.is_empty() {
                    {
                        let time = chrono::DateTime::from_timestamp(f.checked, 0)
                            .filter(|_| f.checked > 0)
                            .map(|d| {
                                d.with_timezone(&chrono::Local)
                                    .format("%b %e, %H:%M")
                                    .to_string()
                            })
                            .unwrap_or_else(|| "Not checked".into());
                        let fmt = if f.options.quality == "Audio" {
                            &f.options.audio
                        } else {
                            &f.options.video
                        };
                        format!(
                            "{} {}  ·  {time}  ·  {} new",
                            f.options.quality,
                            fmt.to_uppercase(),
                            f.last_new
                        )
                        .into()
                    }
                } else {
                    f.problem.clone().into()
                },
                ..Default::default()
            })
            .collect();
        // Change rows where they stand: a new model would remove the button that has the keyboard.
        let shown = w.get_follows();
        if shown.row_count() == rows.len() {
            for (i, row) in rows.into_iter().enumerate() {
                shown.set_row_data(i, row);
            }
        } else {
            w.set_follows(model(rows));
        }
        w.set_follow_label(
            if !self.page.list || w.get_link().split_whitespace().count() != 1 {
                ""
            } else if self
                .lib
                .follows
                .iter()
                .any(|f| f.url == w.get_link().as_str())
            {
                "Unfollow"
            } else {
                "Follow"
            }
            .into(),
        );
    }
}
