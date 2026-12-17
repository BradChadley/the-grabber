use crate::{controller::State, state::*, ui::App};
use slint::{ComponentHandle, Timer, TimerMode};
use std::{cell::RefCell, env, fs, rc::Rc, time::Duration};
pub fn start() -> Result<(), Box<dyn std::error::Error>> {
    let dir = home();
    fs::create_dir_all(&dir)?;
    let lock = fs::File::create(dir.join("instance.lock"))?;
    let sent = env::args()
        .skip(1)
        .find_map(|s| crate::browser::incoming(&s));
    if lock.try_lock().is_err() {
        if let Some(url) = sent {
            crate::inbox::send(&dir, &url)?;
            return Ok(());
        }
        return Err("This library is already open in The Grabber.".into());
    }
    for e in fs::read_dir(&dir)?.flatten() {
        let name = e.file_name();
        let s = name.to_string_lossy();
        if s.starts_with("session-")
            && s.ends_with(".tmp")
            && s[8..s.len() - 4]
                .chars()
                .all(|c| c.is_ascii_digit() || c == '-')
        {
            let _ = fs::remove_file(e.path());
        }
    }
    let path = dir.join("library.json");
    if cfg!(feature = "stable-channel") {
        Library::upgrade(&path, &old())?;
    }
    let lib = loop {
        match Library::read(&path) {
            Ok(l) => break l,
            Err(e) => {
                let backup = path.with_extension("bak");
                let usable = backup.is_file()
                    && Library::read(&backup).is_ok()
                    && e.kind() == std::io::ErrorKind::InvalidData;
                let msg = if usable {
                    "Restore the previous save? The damaged library will be preserved."
                } else {
                    "Retry opening the library?"
                };
                if rfd::MessageDialog::new()
                    .set_title("The Grabber")
                    .set_description(format!("{e}\n{msg}"))
                    .set_buttons(rfd::MessageButtons::YesNo)
                    .show()
                    != rfd::MessageDialogResult::Yes
                {
                    return Ok(());
                }
                if usable {
                    fs::rename(
                        &path,
                        path.with_extension(format!(
                            "damaged-{}",
                            chrono::Utc::now().timestamp_millis()
                        )),
                    )?;
                    fs::copy(&backup, &path)?;
                }
            }
        }
    };
    let w = App::new()?;
    w.on_settings_error(|rate, subtitles, language| {
        let options = Options {
            rate: rate.trim().into(),
            subs: subtitles,
            lang: language.trim().into(),
            ..Options::default()
        };
        options
            .validate_rate()
            .and_then(|_| options.check_lang())
            .err()
            .unwrap_or_default()
            .into()
    });
    if cfg!(feature = "stable-channel") {
        w.set_release(env!("CARGO_PKG_VERSION").into());
    }
    if lib.width >= 680. && lib.height >= 500. {
        w.window().set_size(slint::LogicalSize::new(
            lib.width.min(1920.),
            lib.height.min(1080.),
        ));
    }
    let expanded_height = if lib.height >= 500. {
        lib.height.min(1080.)
    } else {
        835.
    };
    if lib.jobs.is_empty() {
        let width = if lib.width >= 680. {
            lib.width.min(1920.)
        } else {
            880.
        };
        w.window().set_size(slint::LogicalSize::new(width, 500.));
    }
    let state = Rc::new(RefCell::new(State::new(lib, path)));
    state.borrow().display(&w);
    if let Some(url) = sent {
        w.set_link(url.into());
        w.set_msg("Link received. Choose Read link to continue.".into());
    }
    macro_rules! bind{
 ($name:ident,|$s:ident,$ui:ident $(,$arg:ident)*|$body:expr)=>{{
 let weak=w.as_weak();let data=state.clone();
 w.$name(move|$($arg),*|{let $ui=weak.unwrap();let Ok(mut borrow)=data.try_borrow_mut() else{return};let $s=&mut *borrow;$body});
 }}
 }
    bind!(
        on_act,
        |s, u, a, id| if let Err(e) = s.action(&u, &a, id as usize) {
            u.set_msg(e.into())
        }
    );
    bind!(on_inspect, |s, u| if let Err(e) = s.inspect(&u) {
        u.set_msg(e.into())
    });
    bind!(on_filter, |s, u| s.rows(&u));
    let debounce = Timer::default();
    bind!(on_changed, |s, u| {
        s.changed(&u);
        debounce.stop();
        let weak = u.as_weak();
        let text = u.get_link();
        if !text.is_empty() && text.split_whitespace().all(valid_url) {
            debounce.start(
                TimerMode::SingleShot,
                Duration::from_millis(650),
                move || {
                    if let Some(w) = weak.upgrade() {
                        if w.get_link() == text
                            && !w.get_busy()
                            && !w.get_settings()
                            && !w.get_access()
                            && !w.get_ready()
                        {
                            w.invoke_inspect()
                        }
                    }
                },
            );
        }
    });
    bind!(on_drop_row, |s, u, a, b| s
        .drop_row(&u, a as usize, b as usize));
    bind!(on_pick, |s, u, q| s.pick(&u, q));
    if env::var_os("GRAB_RUST_DATA").is_some()
        && env::args().any(|a| a == "--queue-test")
        && state.borrow().lib.jobs.is_empty()
    {
        use slint::Model;
        let mut st = state.borrow_mut();
        let n = if env::args().any(|a| a == "--stress") {
            10000
        } else {
            1000
        };
        st.lib.jobs = (1..=n)
            .map(|id| Job {
                id,
                title: format!("Video {id}"),
                phase: if id <= 2 {
                    Phase::Running
                } else if id == 3 {
                    Phase::Queued
                } else if id >= n - 1 {
                    Phase::Done
                } else {
                    Phase::Paused
                },
                speed: 1048576.,
                received: 4194304.,
                bytes: 12582912.,
                ..Default::default()
            })
            .collect();
        st.rows(&w);
        assert_eq!(w.get_jobs().row_count(), 40);
        assert_eq!(w.get_pages(), n as i32 / 40);
        w.set_page_no(n as i32 / 40);
        st.rows(&w);
        assert_eq!(w.get_jobs().row_data(39).unwrap().id, n as i32);
        w.set_query(format!("video {n}").into());
        st.rows(&w);
        assert_eq!(w.get_matches(), 1);
        assert_eq!(w.get_page_no(), 1);
        assert!(w.get_transfer().contains("14 sec left"));
        st.lib.jobs[2].bytes = 0.;
        st.rows(&w);
        assert!(w.get_transfer().contains("time unknown"));
        for j in &mut st.lib.jobs[..3] {
            j.phase = Phase::Paused;
        }
        st.action(&w, "clean", 0)?;
        assert_eq!(st.lib.jobs.len(), n as usize - 1);
        assert_eq!(st.lib.jobs.last().unwrap().id, n - 1);
        st.action(&w, "undo", 0)?;
        assert!(st.lib.jobs.iter().map(|j| j.id).eq(1..=n));
        st.sample_playlist(&w);
        let dest = w.get_destination();
        assert!(dest.contains("Playlist - "));
        st.lib.anonymous_only("https://example.org/playlist")?;
        st.sample_playlist(&w);
        assert_eq!(w.get_destination(), dest);
        w.set_start("0:03".into());
        w.set_end("0:15".into());
        w.set_link("https://example.org/new".into());
        st.changed(&w);
        assert!(w.get_start().is_empty() && w.get_end().is_empty());
        fs::write(home().join("result.txt"), "PASS")?;
        return Ok(());
    }
    let timer = Timer::default();
    let data = state.clone();
    let weak = w.as_weak();
    timer.start(TimerMode::Repeated, Duration::from_millis(120), move || {
        if let Some(u) = weak.upgrade() {
            if let Ok(mut s) = data.try_borrow_mut() {
                u.set_maximized_frame(u.window().is_maximized());
                s.tick(&u)
            }
        }
    });
    let flow = Timer::default();
    if env::var_os("GRAB_RUST_DATA").is_some() && env::args().any(|a| a == "--fixture-test") {
        let weak = w.as_weak();
        let data = state.clone();
        let mut step = 0;
        let mut ticks = 0;
        flow.start(TimerMode::Repeated, Duration::from_millis(150), move || {
            let u = weak.unwrap();
            ticks += 1;
            let mut result = None;
            match step {
                0 => {
                    if env::args().any(|a| a == "--recover-fixture") {
                        let ok = {
                            let st = data.borrow();
                            st.lib.jobs.len() == 1
                                && st.lib.jobs[0].phase == Phase::Paused
                                && st.lib.jobs[0].url == "http://127.0.0.1:19487/sample.mp4"
                        };
                        if !ok {
                            fs::write(home().join("result.txt"), "Unexpected recovery state")
                                .unwrap();
                            slint::quit_event_loop().unwrap();
                            return;
                        }
                        u.invoke_act("row".into(), 1);
                        step = 2;
                        return;
                    }
                    u.set_dir(home().join("saved").to_string_lossy().to_string().into());
                    u.set_rate("28K".into());
                    u.set_link("http://127.0.0.1:19487/sample.mp4".into());
                    u.invoke_inspect();
                    step = 1
                }
                1 if u.get_ready() => {
                    u.invoke_pick("720p".into());
                    u.invoke_act("download".into(), 0);
                    step = 3
                }
                1 if !u.get_busy() => result = Some(format!("read failed {}", u.get_msg())),
                3 => {
                    let ready = data
                        .borrow()
                        .lib
                        .jobs
                        .first()
                        .is_some_and(|j| j.progress > 0. && j.phase == Phase::Running);
                    if ready {
                        if env::args().any(|a| a == "--interrupt-fixture") {
                            fs::write(home().join("in-flight"), "started").unwrap();
                            return;
                        }
                        u.invoke_act("row".into(), 1);
                        step = 4
                    } else if data
                        .borrow()
                        .lib
                        .jobs
                        .first()
                        .is_some_and(|j| j.phase == Phase::Failed || j.phase == Phase::Done)
                    {
                        result = Some("No intermediate progress".into())
                    }
                }
                4 => {
                    if data.borrow().lib.jobs[0].phase != Phase::Paused {
                        result = Some("Pause failed".into())
                    } else {
                        u.invoke_act("row".into(), 1);
                        step = 2
                    }
                }
                2 => {
                    let status = data
                        .borrow()
                        .lib
                        .jobs
                        .first()
                        .map(|j| (j.phase.clone(), j.detail.clone()));
                    match status {
                        Some((Phase::Done, _)) => {
                            u.invoke_act("clean".into(), 0);
                            let empty = u.get_count() == 0;
                            u.invoke_act("undo".into(), 0);
                            result = Some(if empty && u.get_count() == 1 {
                                "PASS".into()
                            } else {
                                "undo failed".into()
                            })
                        }
                        Some((Phase::Failed, e)) => result = Some(e),
                        None => result = Some(u.get_msg().into()),
                        _ => {}
                    }
                }
                _ => {}
            }
            if ticks > 220 {
                result = Some("timeout".into())
            }
            if let Some(s) = result {
                let _ = fs::write(home().join("result.txt"), s);
                let _ = slint::quit_event_loop();
            }
        });
    }
    if env::var_os("GRAB_RUST_DATA").is_some()
        && env::args().any(|a| a == "--subscriptions-test")
        && state.borrow().lib.jobs.is_empty()
        && state.borrow().lib.follows.is_empty()
    {
        let weak = w.as_weak();
        let data = state.clone();
        let mut step = 0;
        let mut count = 0;
        flow.start(TimerMode::Repeated, Duration::from_millis(180), move || {
            let u = weak.unwrap();
            count += 1;
            let mut result = None;
            match step {
                0 => {
                    let mut st = data.borrow_mut();
                    for name in ["missing", "list-one", "list-two"] {
                        let mut f = Follow {
                            title: name.into(),
                            url: format!("http://127.0.0.1:19487/{name}.html"),
                            seen: vec!["__baseline__".into()],
                            ..Default::default()
                        };
                        f.options.dir = home().join(name).to_string_lossy().into();
                        fs::create_dir_all(f.options.folder()).unwrap();
                        if name == "list-two" {
                            let mut unavailable = f.clone();
                            unavailable.url.push_str("#offline");
                            unavailable.options.dir =
                                home().join("offline").to_string_lossy().into();
                            st.lib.follows.push(unavailable);
                        }
                        st.lib.follows.push(f)
                    }
                    drop(st);
                    u.invoke_act("check-all".into(), 0);
                    u.invoke_act("cancel-checks".into(), 0);
                    if u.get_checking_lists() {
                        result = Some("cancel failed".to_string())
                    }
                    u.invoke_act("check-all".into(), 0);
                    step = 1;
                }
                1 if !u.get_checking_lists() => {
                    let st = data.borrow();
                    let f = &st.lib.follows;
                    let ok = !f[0].problem.is_empty()
                        && f[2].problem.starts_with("Folder missing")
                        && f[2].seen == ["__baseline__"]
                        && !home().join("offline").exists()
                        && [&f[1], &f[3]].iter().all(|l| {
                            l.checked > 0
                                && l.problem.is_empty()
                                && !l.seen.is_empty()
                                && l.last_new == 0
                        })
                        && st.lib.jobs.is_empty();
                    result = Some(if ok {
                        "PASS".into()
                    } else {
                        format!(
                            "Series check failed {:?}",
                            f.iter()
                                .map(|l| (&l.problem, l.checked, l.seen.len()))
                                .collect::<Vec<_>>()
                        )
                    })
                }
                _ => {}
            }
            if count > 180 {
                result = Some("timed out".into())
            }
            if let Some(s) = result {
                let _ = fs::write(home().join("result.txt"), s);
                let _ = slint::quit_event_loop();
            }
        });
    }
    if env::var_os("GRAB_RUST_DATA").is_some() && env::args().any(|a| a == "--settings-test") {
        use slint::platform::{Key, PointerEventButton, WindowEvent};
        w.window().set_size(slint::LogicalSize::new(752., 780.));
        let weak = w.as_weak();
        let mut step = 0;
        flow.start(TimerMode::Repeated, Duration::from_millis(380), move || {
            let u = weak.unwrap();
            let click = |x, y| {
                let position = slint::LogicalPosition::new(x, y);
                let button = PointerEventButton::Left;
                for ev in [
                    WindowEvent::PointerMoved { position },
                    WindowEvent::PointerPressed { position, button },
                    WindowEvent::PointerReleased { position, button },
                ] {
                    u.window().dispatch_event(ev)
                }
            };
            let mut result = None;
            match step {
                0 => click(591., 18.),
                1 if u.get_settings() && u.get_section() == 1 => {
                    u.window().dispatch_event(WindowEvent::KeyPressed {
                        text: Key::DownArrow.into(),
                    });
                    u.window().dispatch_event(WindowEvent::KeyReleased {
                        text: Key::DownArrow.into(),
                    });
                }
                2 if u.get_section() == 4 => click(90., 231.),
                3 if u.get_section() == 1 => {
                    click(556., 260.);
                    assert_eq!(u.get_parallel(), 6);
                    u.set_frequency(12);
                    u.set_browser_name("edge".into());
                    u.set_separate(true);
                    click(702., 180.);
                }
                4 if !u.get_settings() && u.get_parallel() == 6 => click(591., 18.),
                5 if u.get_settings() => {
                    u.set_parallel(5);
                    u.set_rate("invalid".into());
                    u.window().dispatch_event(WindowEvent::KeyPressed {
                        text: Key::Escape.into(),
                    });
                    u.window().dispatch_event(WindowEvent::KeyReleased {
                        text: Key::Escape.into(),
                    });
                }
                6 if !u.get_settings()
                    && u.get_parallel() == 5
                    && u.get_rate().is_empty()
                    && u.get_msg().contains("wasn’t saved") =>
                {
                    click(591., 18.)
                }
                7 if u.get_settings() => {
                    u.set_subs(true);
                    u.set_lang("bad!".into());
                    click(6., 600.);
                }
                8 if !u.get_settings() && u.get_lang() != "bad!" => {
                    u.set_link("https://sample.example.test/private?token=demo".into());
                    u.invoke_act("block-current".into(), 0);
                }
                9 if Library::read(&home().join("library.json"))
                    .unwrap()
                    .anonymous_sites
                    .contains("https://sample.example.test") =>
                {
                    u.invoke_act("connect".into(), 0);
                    if !u.get_msg().contains("disabled") {
                        result = Some("Site restriction failed".into())
                    }
                    u.invoke_act("allow-site".into(), 0);
                }
                10 if !u.get_settings() => {
                    let lib = Library::read(&home().join("library.json")).unwrap();
                    result = Some(
                        if lib.settings.parallel == 5
                            && lib.settings.rate.is_empty()
                            && lib.settings.lang == "en"
                            && lib.settings.follow_hours == 12
                            && lib.settings.browser == "edge"
                            && lib.settings.separate
                            && lib.anonymous_sites.is_empty()
                            && crate::browser::sites().is_empty()
                        {
                            "PASS".into()
                        } else {
                            "Preference check failed".into()
                        },
                    );
                }
                _ => {
                    result = Some(format!(
                        "Settings failed at step {step}, section {}, open {}, edit {}",
                        u.get_section(),
                        u.get_settings(),
                        u.get_edit_setting()
                    ))
                }
            }
            step += 1;
            if let Some(s) = result {
                let _ = fs::write(home().join("result.txt"), s);
                let _ = slint::quit_event_loop();
            }
        });
    }
    let check = Timer::default();
    if env::var_os("GRAB_RUST_DATA").is_some() && env::args().any(|a| a == "--preview-test") {
        let weak = w.as_weak();
        let mut step = 0;
        let data = state.clone();
        check.start(TimerMode::Repeated, Duration::from_millis(600), move || {
            let u = weak.unwrap();
            let image = u.window().take_snapshot().unwrap();
            let f = fs::File::create(home().join(format!("screen{step}.png"))).unwrap();
            let mut out = png::Encoder::new(f, image.width(), image.height());
            out.set_color(png::ColorType::Rgba);
            out.set_depth(png::BitDepth::Eight);
            out.write_header()
                .unwrap()
                .write_image_data(image.as_bytes())
                .unwrap();
            match step {
                0 => {
                    u.invoke_act("settings".into(), 0);
                }
                1 => {
                    u.invoke_act("settings".into(), 0);
                    data.borrow_mut().sample_playlist(&u);
                    u.set_extra(true);
                }
                2 => {
                    u.set_ready(false);
                    u.set_list(false);
                    u.set_extra(false);
                    u.set_link("".into());
                    u.window().set_size(slint::LogicalSize::new(752., 780.));
                    u.set_count(1);
                    u.set_matches(1);
                    u.set_completed(0);
                    u.set_grabbing(1);
                    u.set_can_pause(true);
                    u.set_failed(0);
                    u.set_can_resume(false);
                    u.set_queue_note("".into());
                    u.set_total(0.78);
                    u.set_transfer("27.99 KiB/s  ·  1 sec left".into());
                    u.set_jobs(slint::ModelRc::new(slint::VecModel::from(vec![
                        crate::ui::Row {
                            id: 1,
                            title: "sample".into(),
                            info: "720p  ·  MP4  ·  78%  ·  27.99 KiB/s".into(),
                            progress: 0.78,
                            status: "Running".into(),
                            action: "Pause".into(),
                            ..Default::default()
                        },
                    ])));
                }
                3 => {
                    u.set_link("https://example.org/watch".into());
                    u.set_access(true);
                }
                4 => {
                    u.set_access(false);
                    u.set_link("".into());
                    u.invoke_act("settings".into(), 0);
                    u.set_section(1);
                    u.set_dir(r"C:\Media\Videos".into());
                }
                5 => {
                    u.set_section(2);
                    u.set_blocked(slint::ModelRc::new(slint::VecModel::from(vec![
                        crate::ui::Row {
                            title: "https://media.example.org".into(),
                            ..Default::default()
                        },
                    ])));
                }
                6 => u.set_section(3),
                7 => u.set_section(0),
                8 => {
                    u.set_section(2);
                    u.set_blocked(Default::default());
                    u.set_edit_setting("guide".into());
                }
                9 if env::args().any(|a| a == "--panels") => {
                    u.invoke_act("settings".into(), 0);
                    data.borrow_mut().sample_playlist(&u);
                    u.set_extra(false);
                }
                10 if env::args().any(|a| a == "--panels") => {
                    u.invoke_act("none".into(), 0);
                    assert_eq!(u.get_chosen(), 0);
                }
                11 if env::args().any(|a| a == "--panels") => {
                    u.invoke_act("all".into(), 0);
                    u.invoke_act("select".into(), 1);
                    assert_eq!(u.get_chosen(), 2);
                    u.set_choosing("quality".into());
                }
                12 if env::args().any(|a| a == "--panels") => {
                    u.invoke_pick("720p".into());
                    u.set_choosing("format".into());
                }
                13 if env::args().any(|a| a == "--panels") => {
                    u.invoke_act("set-format".into(), 1);
                    assert_eq!(u.get_format(), "WEBM");
                    u.set_choosing("".into());
                    u.set_extra(true);
                    u.set_subs(true);
                }
                9 if env::args().any(|a| a == "--small") => {
                    u.invoke_act("settings".into(), 0);
                    u.window().set_size(slint::LogicalSize::new(680., 500.));
                    data.borrow_mut().sample_playlist(&u);
                    u.set_extra(true);
                    u.set_subs(true);
                }
                10 if env::args().any(|a| a == "--small") => {
                    u.invoke_act("settings".into(), 0);
                    u.set_section(1);
                    u.set_dir(r"C:\Media\Videos".into());
                }
                11 if env::args().any(|a| a == "--small") => {
                    u.set_section(4);
                    u.set_subs(true);
                    u.set_names("channel".into());
                }
                12 if env::args().any(|a| a == "--small") => {
                    u.set_section(1);
                    u.set_rate("5MB".into());
                }
                13 if env::args().any(|a| a == "--small") => {
                    u.set_rate("".into());
                    u.set_section(0);
                    u.set_edit_setting("advanced".into());
                }
                14 if env::args().any(|a| a == "--small") => {
                    u.invoke_act("settings".into(), 0);
                    u.set_link("https://example.org/sample".into());
                    u.set_access(true);
                    u.set_login_step(true);
                }
                9 if env::args().any(|a| a == "--wide") => {
                    u.invoke_act("settings".into(), 0);
                    u.window().set_size(slint::LogicalSize::new(1920., 1080.));
                }
                _ => slint::quit_event_loop().unwrap(),
            }
            step += 1;
        });
    }
    #[cfg(feature = "drive")]
    let _drive = crate::drive::start(&w, state.clone());
    w.show()?;
    let frame = Rc::new(std::cell::Cell::new(state.borrow().lib.jobs.is_empty()));
    let pending = frame.clone();
    let weak = w.as_weak();
    // Winit creates the native window when the event loop starts.
    Timer::single_shot(Duration::from_millis(32), move || {
        if let Some(w) = weak.upgrade() {
            crate::frame::install(&w, expanded_height, pending);
        }
    });
    slint::run_event_loop()?;
    let preserve = frame.get();
    w.hide()?;

    state
        .borrow_mut()
        .shutdown(&w, preserve.then_some(expanded_height));
    if !w.get_restarting() && env::var_os("GRAB_RUST_DATA").is_none() {
        crate::updates::apply()
    }
    Ok(())
}
