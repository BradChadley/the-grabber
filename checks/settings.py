"""Settings, end to end: every control by mouse and by keyboard, saving, and bad input.
   cargo build --features drive, then: python checks/settings.py <exe> <scratch folder> [mouse keyboard bad_input lists vanishing]
Runs on a hidden desktop and its own profiles. Dialogs, the registry and browsers are never reached."""
import json, pathlib, shutil, sys, time

sys.path.insert(0, str(pathlib.Path(__file__).parent))
from hidden import run

exe, root = sys.argv[1], pathlib.Path(sys.argv[2])
results = []


def check(name, ok, seen=""):
    results.append((name, bool(ok)))
    print(("PASS  " if ok else "FAIL  ") + name + ("" if ok else f"   saw {seen}"), flush=True)


def fresh(name, **settings):
    p = root / name
    shutil.rmtree(p, ignore_errors=True)
    p.mkdir(parents=True)
    if settings:
        (p / "library.json").write_text(json.dumps({"jobs": [], "settings": settings}))
    return p


def follows(p):
    rows = [dict(url=f"https://example.org/{i}", title=f"List {i}", list_id=f"l{i}", checked=int(time.time()), seen=["a"], options={"dir": str(p)}) for i in range(4)]
    (p / "library.json").write_text(json.dumps({"jobs": [], "follows": rows, "anonymous_sites": ["https://media.example.org"]}))
    return p


SAVED = dict(parallel="parallel", rate="rate", dir="dir", sound="sound", names="names", bitrate="bitrate", subs="subs", lang="lang", sponsors="sponsors", browser="browser", separate="separate", follow_hours="frequency")


def reopened(p, size, want, name):
    """Start the app again on the same profile and read every value back."""
    st, _, lib = run(exe, p, [f"size {size}", "key ctrl+,", "wait 300", "state again"])
    for k, v in want.items():
        check(f"{name}: {k} is still {v!r} after a restart", st[0][SAVED[k]] == v and lib["settings"][k] == v, (st[0][SAVED[k]], lib["settings"][k]))


WANT = dict(parallel=6, rate="3.5M", names="date", bitrate="192K", subs=True, lang="pt-BR", sponsors=True, browser="edge", separate=False, follow_hours=6)


def mouse(size):
    w, h = map(int, size.split())
    sw, sh = min(752, w - 36), min(h - 58, 488)
    x, y = (w - sw) / 2, max(46, (h - sh) / 2)
    left, right = x + 187, x + sw - 23
    at = lambda px, py: f"click {px:.0f} {y + py:.0f}"
    part = lambda i, n, py, a=left, b=right: at(a + (b - a) * (i + 0.5) / n, py)
    nav = lambda i: [at(x + 80, 89 + 45 * i), "wait 120"]
    p = fresh("mouse " + size)
    gear = f"click {w - 161} 18"
    st, acts, lib = run(exe, p, [
        f"size {size}", "wait 100", gear, "wait 300", "state opened",
        part(5, 8, 116), part(3, 6, 194, left, right - 116), "state rate-strip",
        at(right - 50, 194), "key ctrl+a", "type 3.5M",
        at(right - 106, 261), at(right - 38, 261), at(right - 106, 321), at(right - 38, 321), "wait 100", "shot downloads", "state downloads",
        *nav(1), "state files", part(2, 3, 116), part(2, 4, 215), at(right - 20, 265), at(right - 60, 308), "key ctrl+a", "type pt-BR", at(right - 20, 351), "shot files", "state filesdone",
        *nav(2), "state browser", at(left + 86, 113), at(right - 20, 156), at(right - 25, 318), "wait 100", "state guide", at(right - 25, 318), "wait 100", at(right - 35, 378), "shot browser", "state browserdone",
        *nav(3), "state following", part(1, 4, 116), "shot following", "state followingdone",
        *nav(4), "state application", at(right - 40, 97), at(right - 40, 217), at(right - 40, 277), "wait 100", "state versions", at(right - 40, 277), "wait 100", at(right - 25, 329), "wait 100", "state about", "shot application",
        at(sw - 33 + x - left + left, 33), "wait 200", "state closed",
    ])
    s = {v["at"]: v for v in st}
    n = f"mouse {size}"
    check(n + ": the gear opens Downloads", s["opened"]["open"] and s["opened"]["section"] == 1, s["opened"])
    check(n + ": the 5M choice works", s["rate-strip"]["rate"] == "5M", s["rate-strip"]["rate"])
    for a, sec in (("files", 4), ("browser", 2), ("following", 3), ("application", 0)):
        check(f"{n}: the list opens {a}", s[a]["section"] == sec, s[a]["section"])
    for a in ("open-video 0", "open-audio 0", "folder 0", "folder 1", "bookmark 0", "update 0", "guide 0"):
        check(f"{n}: {a} is asked for once", acts.count(a) == 1, acts)
    check(n + ": the extension steps open and close", s["guide"]["edit"] == "guide" and s["browserdone"]["edit"] == "", s["guide"]["edit"])
    check(n + ": versions and credits open", s["versions"]["edit"] == "advanced" and s["about"]["edit"] == "about", (s["versions"]["edit"], s["about"]["edit"]))
    check(n + ": the X closes Settings", not s["closed"]["open"])
    reopened(p, size, WANT | {"dir": str((p / "videos").resolve()), "sound": str((p / "audio").resolve())}, n)


def keyboard(size):
    p = fresh("keys " + size)
    tab, enter, space = "key Tab", "key Enter", "key Space"
    st, acts, lib = run(exe, p, [
        f"size {size}", "key ctrl+,", "wait 300", "state opened",
        tab, tab, *["key Right"] * 3, tab, "key Right", "key Right", "state strip", tab, "key ctrl+a", "type 3.5M",
        tab, enter, tab, enter, tab, enter, tab, enter, "wait 100", "state downloads",
        "key Esc", "wait 200", "state esc", "key ctrl+,", "wait 300", "state again",
        "key Down", "wait 100", tab, tab, "key Right", "key Right", tab, "key Right", "key Right", tab, space, tab, "key ctrl+a", "type pt-BR", tab, space, "state files",
        tab, "wait 50", tab, "wait 100", "key Down", "wait 100", "state browser", tab, tab, tab, enter, tab, tab, space, "wait 50", "state browserdone",
        tab, tab, enter, "wait 100", "state guide", enter, "wait 100",
        tab, enter, "wait 50", tab, "wait 50", tab, "wait 100", "key Down", "wait 100", "state following", tab, tab, "key Left", "key Left", "state followingdone",
        "key shift+Tab", "key shift+Tab", "wait 100", "key Down", "wait 100", "state application", tab, tab, enter, "wait 50", *[tab] * 4, enter, tab, enter, "wait 100", "state versions", enter, "wait 100", tab, enter, "wait 100", "state about",
        "key shift+Tab", "key shift+Tab", "key shift+Tab", "key shift+Tab", "key shift+Tab", enter, "wait 200", "state closed",
    ])
    s = {v["at"]: v for v in st}
    n = f"keyboard {size}"
    check(n + ": Ctrl+, opens Downloads", s["opened"]["open"] and s["opened"]["section"] == 1)
    check(n + ": arrows move in the choices", s["strip"]["parallel"] == 6 and s["strip"]["rate"] == "2M", s["strip"])
    check(n + ": Esc closes, and Ctrl+, opens again", not s["esc"]["open"] and s["again"]["open"])
    for a, sec in (("files", 4), ("browser", 2), ("following", 3), ("application", 0)):
        check(f"{n}: arrows reach {a}", s[a]["section"] == sec, s[a]["section"])
    for a in ("open-video 0", "open-audio 0", "folder 0", "folder 1", "bookmark 0", "update 0", "guide 0"):
        check(f"{n}: {a} is asked for once", acts.count(a) == 1, acts)
    check(n + ": the extension steps open", s["guide"]["edit"] == "guide", s["guide"]["edit"])
    check(n + ": versions and credits open", s["versions"]["edit"] == "advanced" and s["about"]["edit"] == "about", (s["versions"]["edit"], s["about"]["edit"]))
    check(n + ": Shift+Tab reaches the X, and Enter closes", not s["closed"]["open"], s["closed"])
    check(n + ": nothing was typed into the page behind", all(v["link"] == "" for v in st))
    reopened(p, size, WANT | {"dir": str((p / "videos").resolve()), "sound": str((p / "audio").resolve())}, n)


def bad_input():
    opened = ["size 680 500", "key ctrl+,", "wait 300"]
    field = "click 580 240"
    lang = ["click 90 180", "wait 120", "click 600 354", "key ctrl+a"]
    for text in ("5MB", "5G", "0", "-1", "abc", "5 M", ".5M", "5.", "+5M", "1e5", "inf", "NaN", "1.2.3M", "M", "5MM"):
        p = fresh("bad", rate="2M", parallel=2)
        st, _, lib = run(exe, p, [*opened, field, "key ctrl+a", "type " + text, "click 260 162", "wait 80", "state typed", "shot typed", "key Esc", "wait 200", "state closed"])
        ok = st[0]["warning"] and not st[1]["open"] and st[1]["msg"] and lib["settings"]["rate"] == "2M" and lib["settings"]["parallel"] == 1
        check(f"speed {text!r} is refused, the old one and the other change stay", ok, (st, lib["settings"]))
    for text, want in (("800k", "800k"), ("2.5M", "2.5M"), ("500000", "500000"), (" 5M ", "5M")):
        p = fresh("good", rate="2M")
        st, _, lib = run(exe, p, [*opened, field, "key ctrl+a", "type " + text, "wait 80", "state typed", "key Esc", "wait 200", "state closed"])
        check(f"speed {text!r} is saved", not st[0]["warning"] and lib["settings"]["rate"] == want, (st[0]["warning"], lib["settings"]["rate"]))
    for subs in (False, True):
        for text in ("bad!", "en,de", "p t"):
            p = fresh("badlang", lang="de", subs=subs)
            st, _, lib = run(exe, p, [*opened, *lang, "type " + text, "wait 80", "state typed", "shot typed", "key Esc", "wait 200", "state closed"])
            check(f"language {text!r} is refused with subtitles {'on' if subs else 'off'}", st[0]["warning"] and st[1]["msg"] and lib["settings"]["lang"] == "de", (st, lib["settings"]["lang"]))
        p = fresh("nolang", lang="de", subs=subs)
        st, _, lib = run(exe, p, [*opened, *lang, "key Backspace", "wait 80", "state typed", "key Esc", "wait 200", "state closed"])
        check(f"an empty language keeps the old one with subtitles {'on' if subs else 'off'}", bool(st[0]["warning"]) == subs and lib["settings"]["lang"] == "de", (st, lib["settings"]["lang"]))
    p = fresh("quit", rate="2M")
    _, _, lib = run(exe, p, [*opened, "click 450 162", field, "key ctrl+a", "type abc", "quit"])
    check("closing the app with Settings open keeps the good change and drops the bad one", lib["settings"]["parallel"] == 5 and lib["settings"]["rate"] == "2M", lib["settings"])
    p = fresh("old", rate=".5M", lang="bad!", parallel=2)
    _, _, lib = run(exe, p, [*opened, "click 450 162", "key Esc", "wait 200"])
    s = lib["settings"]
    check("values an older version let through are cleared, not kept", (s["rate"], s["lang"], s["parallel"]) == ("", "en", 5), s)


def lists():
    p = follows(fresh("lists"))
    st, acts, lib = run(exe, p, [
        "size 680 500", "grant https://video.example.test", "key ctrl+,", "wait 300",
        "click 90 225", "wait 150", "shot signed-in", "click 480 303", "wait 100", "state blocked", "shot blocked", "click 620 350", "wait 100", "state allowed",
        "grant https://video.example.test", "wait 50", "key Esc", "wait 150", "key ctrl+,", "wait 250", "click 90 225", "wait 150", "shot again", "click 600 303", "wait 100", "state disconnected",
        "click 90 270", "wait 150", "shot lists", "click 606 251", "click 606 309", "wait 100", "state unfollowed", "shot unfollowed",
        "click 90 225", "wait 150", "shot signin", "click 608 256", "wait 250", "state signin", "shot signin-panel",
    ])
    s = {v["at"]: v for v in st}
    print("      lists acts:", acts)
    check("Stay signed out blocks the synthetic site", "block-site 0" in acts, acts)
    check("Allow takes a site off the list", any(a.startswith("allow-site") for a in acts), acts)
    check("Disconnect drops the synthetic sign-in", "disconnect-one 0" in acts, acts)
    check("Check all and Unfollow work", "check-all 0" in acts and "unfollow 0" in acts and len(lib["follows"]) == 3, (acts, len(lib["follows"])))
    check("Sign in closes Settings and opens the sign-in card", s["signin"]["access"] and not s["signin"]["open"], s["signin"])


def vanishing():
    """A button that removes itself hands the keyboard back, and messages aren't hidden by a warning."""
    tab, enter, gone = "key Tab", "key Enter", ["wait 150", "key Esc", "wait 200"]
    opened = ["size 680 500", "grant https://video.example.test", "key ctrl+,", "wait 300"]
    p = follows(fresh("vanish"))
    lib = json.loads((p / "library.json").read_text())
    lib["settings"] = {"sound": "C:\\Sound", "lang": "de"}
    (p / "library.json").write_text(json.dumps(lib))
    steps = [
        ("Reset", 1, [*[tab] * 7, enter]),
        ("Stay signed out", 2, ["key Down", "key Down", "wait 100", *[tab] * 7, enter]),
        ("Disconnect", 2, ["key Down", "key Down", "wait 100", *[tab] * 8, enter]),
        ("Disconnect all", 2, ["key Down", "key Down", "wait 100", *[tab] * 9, enter]),
        ("Allow", 2, ["key Down", "key Down", "wait 100", *[tab] * 10, enter]),
        ("Unfollow", 3, ["key Down", "key Down", "key Down", "wait 100", *[tab] * 6, enter]),
    ]
    for name, section, keys in steps:
        st, acts, lib = run(exe, p, [*opened, *keys, "wait 150", "state after", "shot after " + name, "type x", "key Down", "wait 100", "state moved", "key Esc", "wait 200", "state closed"])
        s = {v["at"]: v for v in st}
        check(f"after {name} the keyboard is on the section list", s["after"]["section"] == section and s["moved"]["section"] != section and not s["closed"]["open"] and all(v["link"] == "" for v in st), (acts, s["after"], s["moved"]["section"], s["closed"]["open"]))
        print("      ", acts)
    unfollow = ["key Down", "key Down", "key Down", "wait 100", *[tab] * 6]
    p = follows(fresh("background"))
    st, acts, lib = run(exe, p, ["size 680 500", "key ctrl+,", "wait 300", *unfollow, "act cancel-checks", "wait 150", "act cancel-checks", "wait 100", "key Down", "wait 80", "state held", enter, "wait 150", "key Up", "wait 100", "state first", "key Down", "wait 100", *[tab] * 6, enter, "wait 150", "key Up", "wait 100", "state second"])
    s = {v["at"]: v for v in st}
    check("a check that finishes in the background leaves the keyboard on Unfollow", s["held"]["section"] == 3 and acts.count("unfollow 0") == 2 and len(lib["follows"]) == 2, (s["held"]["section"], acts))
    check("the keyboard comes back after Unfollow every time", s["first"]["section"] == 2 and s["second"]["section"] == 2, (s["first"]["section"], s["second"]["section"]))
    p = follows(fresh("typing"))
    lib = json.loads((p / "library.json").read_text())
    lib["settings"] = {"sound": "C:\\Sound"}
    (p / "library.json").write_text(json.dumps(lib))
    st, _, _ = run(exe, p, ["size 680 500", "key ctrl+,", "wait 300", *[tab] * 7, "click 90 180", "wait 150", "click 600 354", "key ctrl+a", "type p", "act cancel-checks", "wait 150", "type t", "msg Something finished", "type !", "wait 100", "type x", "state typed"])
    check("nothing takes the keyboard from a field while you type", st[0]["lang"] == "pt!x" and st[0]["section"] == 4, st[0])
    st, _, _ = run(exe, fresh("mouse-reset", sound="C:\\Sound"), ["size 680 500", "key ctrl+,", "wait 300", "click 580 240", "type 3", "click 478 368", "wait 150", "type M", "wait 80", "state reset"])
    check("Reset by mouse leaves the keyboard in the field", st[0]["sound"] == "" and st[0]["rate"] == "3M", st[0])
    st, _, _ = run(exe, fresh("dismiss"), ["size 680 500", "key ctrl+,", "wait 300", "msg Something finished", "wait 100", "key shift+Tab", "key shift+Tab", "wait 80", "shot on-dismiss", "msg", "wait 150", "state gone", "key Esc", "wait 200", "state closed"])
    check("Esc still works when the message you were on goes away", st[0]["msg"] == "" and not st[1]["open"], st)
    st, acts, lib = run(exe, follows(fresh("checking")), ["size 680 500", "key ctrl+,", "wait 300", "click 90 270", "wait 100", "checking on", "wait 100", "shot checking", "click 476 309", "click 534 309", "wait 100"])
    check("Folder and Check wait, dimmed, while a check runs", not any(a.startswith(("follow-folder", "check ")) for a in acts), acts)
    st, _, _ = run(exe, fresh("updating"), ["size 680 500", "key ctrl+,", "wait 300", "key Up", "wait 100", tab, tab, enter, "updating on", "wait 150", "state after", "key Up", "wait 100", "state moved"])
    check("when an update starts the keyboard is on the section list", st[0]["section"] == 0 and st[1]["section"] == 3, (st[0]["section"], st[1]["section"]))
    for subs, text in ((False, "bad!"), (True, "bad!"), (False, "")):
        p = fresh("restart", lang="de", rate="2M", subs=subs)
        typed = ["type " + text] if text else ["key Backspace"]
        st, acts, lib = run(exe, p, ["size 680 500", "key ctrl+,", "wait 300", "click 450 162", "click 580 240", "key ctrl+a", "type 5MB", "click 90 180", "wait 100", "click 600 354", "key ctrl+a", *typed, "ready", "click 90 315", "wait 100", "click 600 148", "wait 200", "state after", "shot after"])
        s = lib["settings"]
        check(f"Restart now keeps good values (language {text!r}, subtitles {'on' if subs else 'off'})", "restart 0" in acts and (s["lang"], s["rate"], s["parallel"]) == ("de", "2M", 5), (acts, s))
        print("       says:", st[0]["msg"])
    p = fresh("messages", rate="2M")
    st, _, lib = run(exe, p, ["size 680 500", "key ctrl+,", "wait 300", "click 580 240", "type abc", "wait 80", "state warned", "click 90 315", "wait 120", "click 600 208", "wait 120", "state import", "shot import", "click 629 462", "wait 100", "state dismissed", "shot dismissed", "key Esc", "wait 150"])
    s = {v["at"]: v for v in st}
    check("a message shows over a warning, and the warning is back after Dismiss", s["warned"]["warning"] and "0.8" in s["import"]["msg"] and s["dismissed"]["msg"] == "" and s["dismissed"]["warning"], s)


wanted = sys.argv[3:] or ["mouse", "keyboard", "bad_input", "lists", "vanishing"]
for size in ("680 500", "880 835"):
    for part in (mouse, keyboard):
        if part.__name__ in wanted:
            part(size)
for part in (bad_input, lists, vanishing):
    if part.__name__ in wanted:
        part()
failed = [n for n, ok in results if not ok]
print(f"{len(results) - len(failed)} of {len(results)} passed")
sys.exit(bool(failed))
