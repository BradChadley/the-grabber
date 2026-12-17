//! Checks only, behind the `drive` feature: play a script of clicks and keys into the window
//! without the real mouse or keyboard. Anything that would leave the app (dialogs, the registry,
//! Explorer, a browser, updates) is written down and not run.
use crate::{controller::State, state::home, ui::App};
use slint::{
    ComponentHandle, LogicalPosition, SharedString, Timer, TimerMode,
    platform::{Key, PointerEventButton, WindowEvent},
};
use std::{
    cell::RefCell,
    env, fs,
    io::Write,
    rc::Rc,
    time::{Duration, Instant},
};

const OUTSIDE: &[&str] = &[
    "open-video",
    "open-audio",
    "open-dir",
    "extension",
    "copy-extension",
    "bookmark",
    "guide",
    "update",
    "engine-update",
    "signin",
    "connect",
    "file-session",
    "forget-separate",
    "follow-folder",
    "paste-links",
    "check",
    "check-all",
    "show",
    "page",
];

fn log(line: String) {
    let mut f = fs::OpenOptions::new()
        .create(true)
        .append(true)
        .open(home().join("drive.log"))
        .unwrap();
    writeln!(f, "{line}").unwrap();
}

fn key(u: &App, name: &str) {
    let (mods, name) = match name.rsplit_once('+') {
        Some((mods, name)) if !name.is_empty() => (mods, name),
        _ => ("", name),
    };
    let text: SharedString = match name {
        "Tab" => Key::Tab.into(),
        "Backtab" => Key::Backtab.into(),
        "Enter" => Key::Return.into(),
        "Space" => " ".into(),
        "Esc" => Key::Escape.into(),
        "Up" => Key::UpArrow.into(),
        "Down" => Key::DownArrow.into(),
        "Left" => Key::LeftArrow.into(),
        "Right" => Key::RightArrow.into(),
        "Backspace" => Key::Backspace.into(),
        other => other.into(),
    };
    let held: Vec<SharedString> = mods
        .split('+')
        .filter_map(|m| match m {
            "ctrl" => Some(Key::Control.into()),
            "shift" => Some(Key::Shift.into()),
            _ => None,
        })
        .collect();
    let win = u.window();
    for m in &held {
        win.dispatch_event(WindowEvent::KeyPressed { text: m.clone() });
    }
    win.dispatch_event(WindowEvent::KeyPressed { text: text.clone() });
    win.dispatch_event(WindowEvent::KeyReleased { text });
    for m in &held {
        win.dispatch_event(WindowEvent::KeyReleased { text: m.clone() });
    }
}

fn shot(u: &App, name: &str) {
    let image = u.window().take_snapshot().unwrap();
    let f = fs::File::create(home().join(format!("{name}.png"))).unwrap();
    let mut out = png::Encoder::new(f, image.width(), image.height());
    out.set_color(png::ColorType::Rgba);
    out.set_depth(png::BitDepth::Eight);
    out.write_header()
        .unwrap()
        .write_image_data(image.as_bytes())
        .unwrap();
}

pub fn start(w: &App, state: Rc<RefCell<State>>) -> Option<Timer> {
    env::var_os("GRAB_RUST_DATA")?;
    let script = env::args().find_map(|a| a.strip_prefix("--drive=").map(str::to_string))?;
    let steps: Vec<String> = fs::read_to_string(script)
        .unwrap()
        .lines()
        .map(str::to_string)
        .filter(|l| !l.trim().is_empty())
        .collect();
    let weak = w.as_weak();
    w.on_act(move |what, id| {
        let u = weak.unwrap();
        log(format!("act {what} {id}"));
        if what == "folder" {
            let picked = home().join(if id == 0 { "videos" } else { "audio" });
            let picked = picked.display().to_string().into();
            if id == 0 {
                u.set_dir(picked)
            } else {
                u.set_sound(picked)
            }
            return;
        }
        // Restart may run on a build that was never installed: it saves, then finds nothing to restart.
        if OUTSIDE.contains(&what.as_str()) || (what == "restart" && u.get_installed()) {
            return;
        }
        if let Ok(mut s) = state.try_borrow_mut()
            && let Err(e) = s.action(&u, &what, id as usize)
        {
            u.set_msg(e.into())
        }
    });
    let weak = w.as_weak();
    let timer = Timer::default();
    let mut at = 0;
    let mut asked: Option<Vec<f32>> = None;
    let mut until = Instant::now() + Duration::from_millis(500);
    timer.start(TimerMode::Repeated, Duration::from_millis(25), move || {
        if Instant::now() < until {
            return;
        }
        let u = weak.unwrap();
        if let Some(want) = asked.take() {
            // The drawn caption adds to the height that was asked for, so ask again without it.
            let win = u.window();
            let got = win.size().to_logical(win.scale_factor());
            if got.height != want[1] {
                let ask = want[1] * 2. - got.height;
                win.set_size(slint::LogicalSize::new(want[0], ask));
            }
            until = Instant::now() + Duration::from_millis(200);
            return;
        }
        let Some(line) = steps.get(at) else {
            slint::quit_event_loop().unwrap();
            return;
        };
        at += 1;
        let (cmd, rest) = line.split_once(' ').unwrap_or((line, ""));
        let nums: Vec<f32> = rest.split(' ').filter_map(|n| n.parse().ok()).collect();
        let win = u.window();
        match cmd {
            "size" => {
                win.set_size(slint::LogicalSize::new(nums[0], nums[1]));
                asked = Some(nums);
                until = Instant::now() + Duration::from_millis(200);
            }
            "focus" => win.dispatch_event(WindowEvent::WindowActiveChanged(true)),
            "move" | "click" => {
                let position = LogicalPosition::new(nums[0], nums[1]);
                let button = PointerEventButton::Left;
                win.dispatch_event(WindowEvent::PointerMoved { position });
                if cmd == "click" {
                    win.dispatch_event(WindowEvent::PointerPressed { position, button });
                    win.dispatch_event(WindowEvent::PointerReleased { position, button });
                }
            }
            "wheel" => win.dispatch_event(WindowEvent::PointerScrolled {
                position: LogicalPosition::new(nums[0], nums[1]),
                delta_x: 0.,
                delta_y: nums[2],
            }),
            "key" => key(&u, rest),
            "type" => rest.chars().for_each(|c| key(&u, &c.to_string())),
            "shot" => shot(&u, rest),
            "wait" => until = Instant::now() + Duration::from_millis(nums[0] as u64),
            "grant" => {
                crate::browser::stand_in(rest);
                u.invoke_act("none".into(), 0);
            }
            "msg" => u.set_msg(rest.into()),
            "link" => u.set_link(rest.into()),
            "act" => u.invoke_act(rest.into(), 0),
            "checking" => u.set_checking_lists(rest == "on"),
            "ready" => u.set_restart_ready(true),
            "updating" => u.set_updating(rest == "on"),
            "tools" => {
                u.set_engine_state("2026.12.10  ·  managed copy".into());
                u.set_ff_state("8.1  ·  from PATH".into());
                u.set_deno_state("2.6.1  ·  managed copy".into());
            }
            "state" => log(format!(
                "state {}",
                serde_json::json!({
                    "at": rest, "open": u.get_settings(), "section": u.get_section(),
                    "parallel": u.get_parallel(), "rate": u.get_rate().as_str(),
                    "dir": u.get_dir().as_str(), "sound": u.get_sound().as_str(),
                    "names": u.get_names().as_str(), "bitrate": u.get_bitrate().as_str(),
                    "subs": u.get_subs(), "lang": u.get_lang().as_str(),
                    "sponsors": u.get_sponsors(), "browser": u.get_browser_name().as_str(),
                    "separate": u.get_separate(), "frequency": u.get_frequency(),
                    "edit": u.get_edit_setting().as_str(), "warning": u.get_warning().as_str(),
                    "msg": u.get_msg().as_str(), "link": u.get_link().as_str(),
                    "access": u.get_access(),
                })
            )),
            "quit" => slint::quit_event_loop().unwrap(),
            other => panic!("unknown step {other}"),
        }
    });
    Some(timer)
}
