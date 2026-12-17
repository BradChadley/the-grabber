//! Draw one continuous caption with Settings alongside the system commands.
//! Keep Windows in charge of moving, resizing, snapping and the system menu.
use crate::ui::App;
use raw_window_handle::{HasWindowHandle, RawWindowHandle};
use slint::{ComponentHandle, Timer};
use std::{
    cell::Cell,
    rc::Rc,
    time::{Duration, Instant},
};
use windows_sys::Win32::{
    Foundation::POINT,
    UI::{
        HiDpi::GetDpiForWindow,
        Input::KeyboardAndMouse::{GetCapture, ReleaseCapture, SetCapture},
        Shell::{DefSubclassProc, RemoveWindowSubclass, SetWindowSubclass},
    },
};
use windows_sys::Win32::{
    Foundation::{HWND, RECT},
    Graphics::{Dwm::*, Gdi::*},
    UI::WindowsAndMessaging::*,
};

// The callback is attached only to the UI thread's own top-level window.
// No Rust object or borrowed pointer is stored in the subclass.
unsafe extern "system" fn caption(
    hwnd: HWND,
    msg: u32,
    wp: usize,
    lp: isize,
    id: usize,
    scale: usize,
) -> isize {
    unsafe {
        // Bit zero records an active press on the maximize button.
        let dpi = if scale >> 1 == 0 {
            GetDpiForWindow(hwnd).max(1)
        } else {
            (scale >> 1) as u32
        };
        match msg {
            WM_GETMINMAXINFO if lp != 0 => {
                let result = DefSubclassProc(hwnd, msg, wp, lp);
                let info = &mut *(lp as *mut MINMAXINFO);
                info.ptMinTrackSize.y = (509 * dpi as i32 + 48) / 96;
                return result;
            }
            WM_NCCALCSIZE if wp != 0 && lp != 0 => {
                let params = lp as *mut NCCALCSIZE_PARAMS;
                let before = (*params).rgrc[0];
                DefSubclassProc(hwnd, msg, wp, lp);
                let rect = &mut (*params).rgrc[0];
                // Keep the system's side/bottom borders and maximized work-area inset.
                rect.top = before.top
                    + if IsZoomed(hwnd) != 0 {
                        (rect.left - before.left).max(0)
                    } else {
                        1
                    };
                return 0;
            }
            WM_NCHITTEST => {
                let mut pt = POINT {
                    x: lp as i16 as i32,
                    y: (lp >> 16) as i16 as i32,
                };
                let mut rect = RECT::default();
                if ScreenToClient(hwnd, &mut pt) != 0
                    && GetClientRect(hwnd, &mut rect) != 0
                    && pt.x >= 0
                    && pt.x < rect.right
                    && pt.y >= 0
                    && pt.y < rect.bottom
                {
                    let unit = |v: i32| v as f32 * 96. / dpi as f32;
                    let y = unit(pt.y);
                    let right = unit(rect.right - pt.x);
                    if y < 5. && IsZoomed(hwnd) == 0 {
                        if right < 8. {
                            return HTTOPRIGHT as isize;
                        }
                        if unit(pt.x) < 8. {
                            return HTTOPLEFT as isize;
                        }
                        return HTTOP as isize;
                    }
                    if y < 36. {
                        if right > 46. && right <= 92. {
                            return HTMAXBUTTON as isize;
                        }
                        if right <= 184. || unit(pt.x) < 80. {
                            return HTCLIENT as isize;
                        }
                        return HTCAPTION as isize;
                    }
                    return HTCLIENT as isize;
                }
            }
            // Expose HTMAXBUTTON to Snap Layouts. Capture the press so that
            // dragging off the button cancels the action, even across DPI changes.
            WM_NCLBUTTONDOWN | WM_NCLBUTTONDBLCLK if wp == HTMAXBUTTON as usize => {
                SetCapture(hwnd);
                SetWindowSubclass(hwnd, Some(caption), id, scale | 1);
                return 0;
            }
            WM_CAPTURECHANGED if scale & 1 != 0 => {
                SetWindowSubclass(hwnd, Some(caption), id, scale & !1);
            }
            WM_LBUTTONUP if scale & 1 != 0 && GetCapture() == hwnd => {
                let mut rect = RECT::default();
                GetClientRect(hwnd, &mut rect);
                let right = (rect.right - lp as i16 as i32) as f32 * 96. / dpi as f32;
                let y = (lp >> 16) as i16 as f32 * 96. / dpi as f32;
                ReleaseCapture();
                if right > 46. && right <= 92. && (0.0..36.0).contains(&y) {
                    let cmd = if IsZoomed(hwnd) != 0 {
                        SC_RESTORE
                    } else {
                        SC_MAXIMIZE
                    };
                    PostMessageW(hwnd, WM_SYSCOMMAND, cmd as usize, 0);
                }
                return 0;
            }
            WM_NCDESTROY => {
                RemoveWindowSubclass(hwnd, Some(caption), id);
            }
            _ => {}
        }
        DefSubclassProc(hwnd, msg, wp, lp)
    }
}

fn motion_enabled() -> bool {
    let mut enabled = 1i32;
    unsafe {
        SystemParametersInfoW(SPI_GETCLIENTAREAANIMATION, 0, (&raw mut enabled).cast(), 0);
    }
    enabled != 0
}

fn frame_rect(hwnd: HWND) -> Option<RECT> {
    let mut r = RECT::default();
    (unsafe { GetWindowRect(hwnd, &mut r) } != 0).then_some(r)
}

// Return whether the current 500px height is temporary, so it never
// replaces the user's preferred working height on an idle close.
pub fn install(w: &App, expanded: f32, pending: Rc<Cell<bool>>) {
    let motion = motion_enabled();
    w.set_motion(motion);
    let handle = w.window().window_handle();
    let Ok(handle) = handle.window_handle() else {
        return;
    };
    let RawWindowHandle::Win32(win) = handle.as_raw() else {
        return;
    };
    let hwnd = win.hwnd.get() as HWND;
    // Unsupported attributes simply fall back to the OS theme on Windows 10.
    unsafe {
        for (attr, value) in [
            (DWMWA_USE_IMMERSIVE_DARK_MODE, 1u32),
            (DWMWA_CAPTION_COLOR, 0x0f0f0f),
            (DWMWA_TEXT_COLOR, 0xaaaaaa),
            (DWMWA_BORDER_COLOR, 0x232323),
        ] {
            DwmSetWindowAttribute(hwnd, attr as u32, (&raw const value).cast(), 4);
        }
        if let Some(instance) = win.hinstance {
            let icon = LoadIconW(instance.get() as _, 1usize as _);
            if !icon.is_null() {
                for size in [ICON_SMALL, ICON_BIG] {
                    SendMessageW(hwnd, WM_SETICON, size as usize, icon as isize);
                }
            }
        }
    }
    let override_dpi = if std::env::var_os("SLINT_SCALE_FACTOR").is_some() {
        (96. * w.window().scale_factor()).round() as usize
    } else {
        0
    };
    let initial = w.window().size();
    if unsafe { SetWindowSubclass(hwnd, Some(caption), 1, override_dpi << 1) } != 0 {
        w.on_window_command(move |command| unsafe {
            let cmd = match command {
                0 => SC_MINIMIZE,
                1 if IsZoomed(hwnd) != 0 => SC_RESTORE,
                1 => SC_MAXIMIZE,
                2 => SC_CLOSE,
                _ => return,
            };
            PostMessageW(hwnd, WM_SYSCOMMAND, cmd as usize, 0);
        });
        w.set_custom_caption(true);
        unsafe {
            SetWindowPos(
                hwnd,
                std::ptr::null_mut(),
                0,
                0,
                0,
                0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER | SWP_FRAMECHANGED,
            );
        }
        if !w.window().is_maximized() {
            // Winit includes the native caption in its outer-size calculation.
            // Subtract the extra client area introduced by WM_NCCALCSIZE.
            if let Some(outer) = frame_rect(hwnd) {
                let mut client = RECT::default();
                unsafe {
                    if GetClientRect(hwnd, &mut client) != 0 {
                        let height =
                            outer.bottom - outer.top - client.bottom + initial.height as i32;
                        SetWindowPos(
                            hwnd,
                            std::ptr::null_mut(),
                            0,
                            0,
                            outer.right - outer.left,
                            height,
                            SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOZORDER,
                        );
                    }
                }
            }
        }
    }
    if !pending.get() {
        return;
    }

    let weak = w.as_weak();
    let once = pending.clone();
    w.on_expand_window(move || {
        if !once.replace(false) {
            return;
        }
        let Some(w) = weak.upgrade() else { return };
        let window = w.window();
        if window.is_maximized() || window.is_minimized() || window.size() != initial {
            return;
        }
        let Some(from) = frame_rect(hwnd) else { return };
        let mut info = MONITORINFO {
            cbSize: size_of::<MONITORINFO>() as _,
            ..Default::default()
        };
        if unsafe { GetMonitorInfoW(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), &mut info) }
            == 0
        {
            return;
        }
        let work = info.rcWork;
        let start = from.bottom - from.top;
        let extra = (expanded * window.scale_factor()).round() as i32 - initial.height as i32;
        let growth = extra.min(work.bottom - work.top - start);
        if growth <= 0 {
            return;
        }
        let target_top = from.top.min(work.bottom - start - growth).max(work.top);
        resize(
            weak.clone(),
            hwnd,
            from,
            growth,
            target_top,
            Instant::now(),
            motion,
            start,
        );
    });
    if w.get_compact() {
        w.invoke_expand_window();
    }
}

fn resize(
    weak: slint::Weak<App>,
    hwnd: HWND,
    from: RECT,
    growth: i32,
    top: i32,
    clock: Instant,
    motion: bool,
    expected: i32,
) {
    let Some(app) = weak.upgrade() else { return };
    let Some(current) = frame_rect(hwnd) else {
        return;
    };
    if app.window().is_maximized()
        || app.window().is_minimized()
        || current.bottom - current.top != expected
        || current.left != from.left
        || current.right != from.right
    {
        return;
    }
    let t = if motion {
        (clock.elapsed().as_secs_f32() / 0.30).min(1.)
    } else {
        1.
    };
    let ease = 1. - (1. - t).powi(3);
    let height = from.bottom - from.top + (growth as f32 * ease).round() as i32;
    let y = from.top + ((top - from.top) as f32 * ease).round() as i32;
    unsafe {
        SetWindowPos(
            hwnd,
            std::ptr::null_mut(),
            from.left,
            y,
            from.right - from.left,
            height,
            SWP_NOACTIVATE | SWP_NOZORDER,
        );
    }
    if t < 1. {
        Timer::single_shot(Duration::from_millis(16), move || {
            resize(weak, hwnd, from, growth, top, clock, motion, height)
        });
    }
}
