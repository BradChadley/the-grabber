"""Run The Grabber on a desktop of its own, so its window never shows or takes the keyboard."""
import ctypes as C, json, os, pathlib, subprocess, sys
from ctypes import wintypes as W

k, u = C.WinDLL("kernel32", use_last_error=True), C.WinDLL("user32", use_last_error=True)


class SI(C.Structure):
    _fields_ = [("cb", W.DWORD), ("r", W.LPWSTR), ("desktop", W.LPWSTR), ("title", W.LPWSTR)] + [
        (n, W.DWORD) for n in ("x", "y", "xs", "ys", "xc", "yc", "fill", "flags")
    ] + [("show", W.WORD), ("r2", W.WORD), ("r3", C.c_void_p), ("i", W.HANDLE), ("o", W.HANDLE), ("e", W.HANDLE)]


class PI(C.Structure):
    _fields_ = [("process", W.HANDLE), ("thread", W.HANDLE), ("pid", W.DWORD), ("tid", W.DWORD)]


u.CreateDesktopW.restype = W.HANDLE
u.CreateDesktopW.argtypes = [W.LPCWSTR, C.c_void_p, C.c_void_p, W.DWORD, W.DWORD, C.c_void_p]
k.TerminateProcess.argtypes = [W.HANDLE, W.UINT]
k.WaitForSingleObject.argtypes = [W.HANDLE, W.DWORD]
k.GetStdHandle.argtypes, k.GetStdHandle.restype = [W.DWORD], W.HANDLE
k.GetExitCodeProcess.argtypes = [W.HANDLE, C.c_void_p]
DESKTOP = u.CreateDesktopW("GrabberChecks", None, None, 0, 0x10000000, None)
assert DESKTOP, C.get_last_error()


def run(exe, profile, steps, seconds=60):
    """Play the steps on the profile. Returns the log and the saved library."""
    exe, profile = pathlib.Path(exe).resolve(), pathlib.Path(profile).resolve()
    profile.mkdir(parents=True, exist_ok=True)
    (profile / "drive.log").unlink(missing_ok=True)
    script = profile / "steps.txt"
    script.write_text("\n".join(["focus", *steps]), encoding="utf8")
    # Its own app data too, or it would ask the installed copy's yt-dlp for a version.
    env = dict(os.environ, GRAB_RUST_DATA=str(profile), LOCALAPPDATA=str(profile / "local"), SLINT_SCALE_FACTOR=os.environ.get("GRAB_CHECK_SCALE", "1"))
    block = C.create_unicode_buffer("".join(f"{a}={b}\0" for a, b in sorted(env.items(), key=lambda x: x[0].upper())) + "\0")
    si, pi = SI(desktop="GrabberChecks"), PI()
    si.cb = C.sizeof(SI)
    line = C.create_unicode_buffer(f'"{exe}" "--drive={script}"')
    if not k.CreateProcessW(None, line, None, None, False, 0x400, block, str(profile), C.byref(si), C.byref(pi)):
        raise C.WinError(C.get_last_error())
    done = k.WaitForSingleObject(pi.process, seconds * 1000) == 0
    if not done:
        k.TerminateProcess(pi.process, 1)
    k.CloseHandle(pi.thread), k.CloseHandle(pi.process)
    log = profile / "drive.log"
    lines = log.read_text(encoding="utf8").splitlines() if log.exists() else []
    assert done, ("timed out", lines[-5:])
    err = profile / "startup-error.txt"
    assert not err.exists(), err.read_text()
    states = [json.loads(x[6:]) for x in lines if x.startswith("state ")]
    acts = [x[4:] for x in lines if x.startswith("act ")]
    return states, acts, json.loads((profile / "library.json").read_text(encoding="utf8"))


if __name__ == "__main__":
    # python checks/hidden.py <command ...>: anything else that opens windows, such as check.ps1
    info, made = SI(desktop="GrabberChecks"), PI()
    info.cb = C.sizeof(SI)
    info.flags, info.i, info.o, info.e = 0x100, *(k.GetStdHandle(n) for n in (0xFFFFFFF6, 0xFFFFFFF5, 0xFFFFFFF4))
    if not k.CreateProcessW(None, C.create_unicode_buffer(subprocess.list2cmdline(sys.argv[1:])), None, None, True, 0, None, None, C.byref(info), C.byref(made)):
        raise C.WinError(C.get_last_error())
    k.WaitForSingleObject(made.process, 0xFFFFFFFF)
    code = W.DWORD()
    k.GetExitCodeProcess(made.process, C.byref(code))
    sys.exit(code.value)
