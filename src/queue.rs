use crate::state::*;
pub const PAGE: usize = 40;
pub fn key(s: &str) -> String {
    let Ok(u) = url::Url::parse(s) else {
        return s.into();
    };
    let host = u
        .host_str()
        .unwrap_or("")
        .trim_start_matches("www.")
        .trim_start_matches("m.");
    let p = u.path().trim_matches('/').split('/').collect::<Vec<_>>();
    let query = |k: &str| {
        u.query_pairs()
            .find(|(n, _)| *n == k)
            .map(|(_, v)| v.to_string())
    };
    let id = match host {
        "youtube.com" | "youtu.be" => {
            let v = if host == "youtu.be" {
                Some(p[0].into())
            } else if ["shorts", "live", "embed"].contains(&p[0]) {
                p.get(1).map(|s| s.to_string())
            } else {
                query("v")
            };
            v.map(|v| format!("yt:{v}:{}", query("list").unwrap_or_default()))
        }
        "twitter.com" | "x.com" if p.get(1) == Some(&"status") => {
            p.get(2).map(|s| format!("x:{s}"))
        }
        "instagram.com" if ["reel", "p", "tv"].contains(&p[0]) => {
            p.get(1).map(|id| format!("ig:{id}"))
        }
        _ => None,
    };
    id.unwrap_or_else(|| s.into())
}
pub fn links(s: &str) -> Vec<String> {
    let mut seen = std::collections::HashSet::new();
    s.split_whitespace()
        .filter(|s| seen.insert(key(s)))
        .map(str::to_string)
        .collect()
}
pub fn matches(j: &Job, q: &str, kind: &str) -> bool {
    let phase = match kind {
        "Done" => j.phase == Phase::Done,
        "Active" => j.phase == Phase::Running,
        "Waiting" => j.phase == Phase::Queued,
        "Paused" => j.phase == Phase::Paused,
        "Failed" => j.phase == Phase::Failed,
        _ => true,
    };
    phase
        && (q.is_empty()
            || j.title.to_lowercase().contains(q)
            || j.url.to_lowercase().contains(q)
            || j.file.to_lowercase().contains(q))
}
pub fn reorder(jobs: &mut [Job], from: usize, to: usize, q: &str, kind: &str) {
    let slots: Vec<_> = jobs
        .iter()
        .enumerate()
        .filter(|(_, j)| matches!(j.phase, Phase::Paused | Phase::Queued) && matches(j, q, kind))
        .map(|(i, _)| i)
        .collect();
    let ix = |id| slots.iter().position(|&i| jobs[i].id == id);
    if let (Some(a), Some(b)) = (ix(from), ix(to)) {
        if a < b {
            for i in a..b {
                jobs.swap(slots[i], slots[i + 1]);
            }
        } else {
            for i in (b..a).rev() {
                jobs.swap(slots[i], slots[i + 1]);
            }
        }
    }
}
pub fn summary<'a>(jobs: impl IntoIterator<Item = &'a Job>) -> String {
    let mut speed = 0.;
    let mut left = 0.;
    let mut known = true;
    let mut running = 0;
    for j in jobs {
        match j.phase {
            Phase::Running => {
                speed += j.speed;
                running += 1;
                left += (j.bytes - j.received).max(0.);
                known &= j.bytes > 0. && j.speed > 0.
            }
            Phase::Queued => {
                left += j.bytes;
                known &= j.bytes > 0.
            }
            _ => {}
        }
    }
    if running == 0 {
        return String::new();
    }
    let rate = if speed >= 1048576. {
        format!("{:.2} MiB/s", speed / 1048576.)
    } else if speed >= 1024. {
        format!("{:.2} KiB/s", speed / 1024.)
    } else if speed > 0. {
        format!("{:.0} B/s", speed.ceil())
    } else {
        "Starting".into()
    };
    let eta = if known && speed > 0. {
        let n = (left / speed).ceil() as u64;
        if n >= 60 {
            format!("{}m {:02}s left", n / 60, n % 60)
        } else {
            format!("{n} sec left")
        }
    } else {
        "time unknown".into()
    };
    format!("{rate}  ·  {eta}")
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn aliases() {
        for s in [
            "https://youtu.be/Ab1c2d3e4f5?t=8 https://www.youtube.com/watch?v=Ab1c2d3e4f5 https://youtube.com/shorts/Ab1c2d3e4f5",
            "https://twitter.com/name/status/123?t=99 https://x.com/name/status/123",
            "https://www.instagram.com/reel/Ab_C/ https://instagram.com/p/Ab_C/?ref=abc",
        ] {
            assert_eq!(links(s).len(), 1)
        }
        for s in [
            "https://example.org/a?v=1 https://example.org/a?v=2",
            "https://youtu.be/Ab1c2d3e4f5 https://youtube.com/watch?v=Ab1c2d3e4f5&list=other",
        ] {
            assert_eq!(links(s).len(), 2)
        }
    }
    #[test]
    fn drag() {
        let mut jobs: Vec<_> = (0..5)
            .map(|id| Job {
                id,
                title: if id == 1 { "hidden" } else { "visible" }.into(),
                ..Default::default()
            })
            .collect();
        jobs[3].phase = Phase::Running;
        jobs[4].phase = Phase::Paused;
        reorder(&mut jobs, 0, 4, "visible", "");
        assert_eq!(
            jobs.iter().map(|j| j.id).collect::<Vec<_>>(),
            [2, 1, 4, 3, 0]
        );
        reorder(&mut jobs, 0, 2, "visible", "");
        reorder(&mut jobs, 3, 4, "", "");
        assert_eq!(
            jobs.iter().map(|j| j.id).collect::<Vec<_>>(),
            [0, 1, 2, 3, 4]
        )
    }
    #[test]
    fn transfers() {
        let mut jobs = vec![
            Job {
                phase: Phase::Running,
                speed: 2e6,
                bytes: 20e6,
                received: 2e6,
                ..Default::default()
            },
            Job {
                bytes: 10e6,
                ..Default::default()
            },
            Job {
                phase: Phase::Paused,
                bytes: 20e6,
                ..Default::default()
            },
        ];
        assert!(summary(&jobs).contains("14 sec left"));
        jobs[0].speed = 28661.76;
        assert!(summary(&jobs).contains("27.99 KiB/s"));
        jobs[1].bytes = 0.;
        assert!(summary(&jobs).contains("unknown"))
    }
}

pub fn retry_list(jobs: &mut [Job], list: &str) -> usize {
    let mut count = 0;
    for j in jobs {
        if !list.is_empty()
            && j.list_id == list
            && j.phase == Phase::Failed
            && j.selection.is_none()
        {
            j.phase = Phase::Queued;
            j.detail = "Queued".into();
            count += 1;
        }
    }
    count
}
#[test]
fn scoped_retry_and_priority() {
    let mut jobs = [
        (1, "a", Phase::Failed),
        (2, "b", Phase::Failed),
        (3, "a", Phase::Done),
        (4, "a", Phase::Queued),
    ]
    .map(|(id, l, phase)| Job {
        id,
        list_id: l.into(),
        phase,
        ..Job::default()
    });
    assert_eq!(retry_list(&mut jobs, "a"), 1);
    assert_eq!(retry_list(&mut jobs, "a"), 0);
    reorder(&mut jobs, 1, 4, "", "Waiting");
    assert_eq!(jobs.map(|j| j.id), [4, 2, 3, 1]);
}
