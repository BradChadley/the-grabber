#![windows_subsystem = "windows"]
mod app;
mod bridge;
mod browser;
mod controller;
#[cfg(all(feature = "drive", feature = "stable-channel"))]
compile_error!("The drive feature is for checks and never ships.");
#[cfg(feature = "drive")]
mod drive;
mod engine;
mod frame;
mod inbox;
mod playlists;
mod queue;
mod stage;
mod state;
mod ui;
mod uninstall;
mod updates;
fn main() {
    if bridge::serve() {
        return;
    }
    velopack::VelopackApp::build()
        .set_auto_apply_on_startup(false)
        .on_before_uninstall_fast_callback(|_| uninstall::installed())
        .run();
    if let Err(e) = app::start() {
        let _ = std::fs::write(state::home().join("startup-error.txt"), e.to_string());
        rfd::MessageDialog::new()
            .set_title("The Grabber")
            .set_description(e.to_string())
            .set_level(rfd::MessageLevel::Error)
            .show();
    }
}
#[cfg(test)]
mod live;
