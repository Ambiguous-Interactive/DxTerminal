"""Drive only the fixture in its private Xvfb display and read the X11 clipboard."""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import subprocess
import sys
import time
from typing import Any
import zipfile

if os.name != "nt":
    from Xlib import display, X, XK
    from Xlib.ext import xtest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "scripts/unity"))
import media_frames

SIZE = (960, 720)
COPY = {"symbols": "Bot 🤖 🔒", "clipboard": "marker", "range": "MARKER", "line": "marker failed", "trace": "marker failed\n  at Game.Start () (at Assets/S.cs:1)"}
FRAMES = ("initial", "selection", "expanded", "filters", "matches", "narrow", "next", "cut", "pasted", "choices", "chosen", "input", "preedit", "committed", "keys", "keys-selected", "keys-accepted", "symbols", "symbols-selected")


def require(condition: bool, reason: str) -> None:
    if not condition:
        raise ValueError(reason)


class Desktop:
    def __init__(self, pid: int, directory: Path) -> None:
        require(bool(re.fullmatch(r":[0-9]+", os.environ["DISPLAY"])), "Expected an isolated local display")
        require(os.environ["DX_TERMINAL_XVFB"] == os.environ["DISPLAY"], "Run under the dedicated Xvfb session")
        self.session = display.Display()
        self.root = self.session.screen().root
        require(self.session.has_extension("XTEST"), "The test display must accept pointer and keyboard input")
        # This Xvfb display belongs to one fixture. A stalled driver must not type extra characters.
        self.session.change_keyboard_control(auto_repeat_mode=X.AutoRepeatModeOff)
        self.session.sync()
        require(self.session.get_keyboard_control().global_auto_repeat == X.AutoRepeatModeOff, "Auto-repeat active")
        self.pid = pid
        self.directory = directory
        self.events: list[dict[str, Any]] = []
        self.clipboard: dict[str, str] = {}
        self.modifiers: list[int] = []
        self.window: Any = None
        self.down = False

    def focus(self) -> None:
        require(self.window is None, "Unexpected focus request")
        pid_atom = self.session.intern_atom("_NET_WM_PID")
        candidates = []
        for window in self.root.query_tree().children:
            if window.get_attributes().map_state != X.IsViewable:
                continue
            size = window.get_geometry()
            if (size.width, size.height) != SIZE:
                continue
            owner = window.get_full_property(pid_atom, X.AnyPropertyType)
            title = window.get_wm_name() or ""
            if owner is not None:
                if tuple(owner.value) == (self.pid,):
                    candidates.append(window)
            elif title == "InputTrial":
                candidates.append(window)
        require(len(candidates) == 1, f"Expected one fixture window, found {len(candidates)}")
        self.window = candidates[0]
        self.window.set_input_focus(X.RevertToParent, X.CurrentTime)
        self.session.sync()

    def demand_focus(self) -> None:
        focus = self.session.get_input_focus().focus
        require(self.window is not None and getattr(focus, "id", None) == self.window.id, "Test game lost window focus")

    def key(self, key: str, down: bool) -> None:
        self.demand_focus()
        code = self.session.keysym_to_keycode(XK.string_to_keysym(key))
        require(code > 0, "Key is unavailable on the test keyboard")
        trace = {"event": len(self.events) + 1, "symbol": key, "down": down, "code": code,
                 "map": [self.session.keycode_to_keysym(code, column) for column in (0, 1)],
                 "before": self.root.query_pointer().mask}
        xtest.fake_input(self.session, X.KeyPress if down else X.KeyRelease, code)
        self.session.sync()
        trace["after"] = self.root.query_pointer().mask
        with (self.directory / "keycodes.jsonl").open("a", encoding="utf-8") as stream:
            print(json.dumps(trace), file=stream)
        time.sleep(0.06)

    def pointer(self, data: dict[str, Any]) -> None:
        x, y, down = (data[name] for name in ("x", "y", "down"))
        require(type(x) is int and type(y) is int and type(down) is bool, "Invalid pointer state")
        require(0 <= x < SIZE[0] and 0 <= y < SIZE[1], "Pointer outside game")
        position = self.root.translate_coords(self.window, x, y)
        xtest.fake_input(self.session, X.MotionNotify, x=position.x, y=position.y, root=self.root)
        self.session.sync()
        if self.down != down:
            xtest.fake_input(self.session, X.ButtonPress if down else X.ButtonRelease, 1)
            self.session.sync()
            self.down = down
        physical = self.root.query_pointer()
        require(bool(physical.mask & X.Button1Mask) == down, "X11 missed a button transition")
        require((physical.root_x, physical.root_y) == (position.x, position.y), "X11 did not reach the target")

    def step(self) -> None:
        order = len(self.events) + 1
        request = self.directory / f"event-{order}.json"
        if not request.is_file():
            time.sleep(0.01)
            return
        data = json.loads(request.read_text(encoding="utf-8-sig"))
        require(order <= 100 and data["id"] == order, "Unexpected event order")
        action = data["action"]
        if action == "focus":
            self.focus()
        self.demand_focus()
        if order == 78:
            require(action == "mouse" and self.events[-1]["action"] == "commit" and not data["down"], "Expected a post-IME move")
            # Check every modifier transition, including a direct move with no intervening keys.
            self.modifiers.append(self.root.query_pointer().mask)
            require(self.modifiers == [0], "Modifier held after input")
        if order == 87:
            require(action == "prefix" and self.modifiers == [0], "Expected typing after the first two buttons")
            # These four controls exercise recovery only after history navigation and field focus.
            variant = os.environ["DX_VARIANT"]
            for modifier in {"usctrl": ("Control_L",), "usshift": ("Shift_L",),
                             "usboth": ("Control_L", "Shift_L"), "frboth": ("Control_L", "Shift_L")}.get(variant, ()):
                self.key(modifier, True)
                self.key(modifier, False)
            require(self.root.query_pointer().mask == 0, "Key held before typing")
        if action == "mouse":
            self.pointer(data)
        elif action in ("copy", "select", "cut", "paste"):
            key = {"copy": "c", "select": "a", "cut": "x", "paste": "v"}[action]
            if action == "select" and os.environ["DX_VARIANT"].startswith("fr"):
                # The same physical key as US A on an AZERTY keyboard.
                key = "q"
            self.key("Control_L", True)
            self.key(key, True)
            self.key(key, False)
            self.key("Control_L", False)
        elif action in ("marker", "prefix"):
            for character in ("marker" if action == "marker" else "spawn go"):
                if character == " ":
                    character = "space"
                self.key(character, True)
                self.key(character, False)
        elif action == "down":
            self.key("Down", True)
            self.key("Down", False)
        elif action == "replace":
            for k in ("e", "c", "h", "o", "space", "t"):
                self.key(k, True)
                self.key(k, False)
        elif action in ("preedit", "commit"):
            variant = os.environ["DX_VARIANT"]
            if variant.startswith("us"):
                if action == "preedit":
                    self.key("Control_L", True)
                    self.key("Shift_L", True)
                    self.key("u", True)
                    self.key("u", False)
                    self.key("Shift_L", False)
                    self.key("Control_L", False)
                    for key in ("0", "0", "e", "9"):
                        self.key(key, True)
                        self.key(key, False)
                else:
                    self.key("space", True)
                    self.key("space", False)
            elif variant in ("frspace", "frreturn", "frrelease", "frreverse"):
                # The top row gives digits on French AZERTY while Shift is held.
                if action == "preedit":
                    self.key("Control_L", True)
                    self.key("Shift_L", True)
                    for symbol in ("u", "0", "0", "e", "9"):
                        self.key(symbol, True)
                        self.key(symbol, False)
                else:
                    if variant in ("frspace", "frreturn"):
                        commit_key = "space" if variant == "frspace" else "Return"
                        self.key(commit_key, True)
                        self.key(commit_key, False)
                    first, last = ("Control_L", "Shift_L") if variant == "frreverse" else ("Shift_L", "Control_L")
                    self.key(first, False)
                    self.key(last, False)
            else:
                # AZERTY needs Shift for digits. Releasing it can commit the codepoint.
                keys = [("Control_L", True), ("Shift_L", True), ("u", True), ("u", False),
                        ("Shift_L", False), ("Control_L", False)]
                for name in ("0", "0", "e", "9"):
                    if name.isdigit():
                        keys.append(("Shift_L", True))
                    keys.extend(((name, True), (name, False)))
                    if name.isdigit():
                        keys.append(("Shift_L", False))
                keys.extend((("space", True), ("space", False)))
                require(variant == "frboth", "Unknown AZERTY input")
                boundary = 19
                for key, down in (keys[:boundary] if action == "preedit" else keys[boundary:]):
                    self.key(key, down)
        elif action in COPY:
            result = subprocess.run(["xclip", "-selection", "clipboard", "-o"], timeout=5, capture_output=True, check=True)
            require(result.stdout == COPY[action].encode("utf-8"), f"Unexpected X11 clipboard after {action}")
            self.clipboard[action] = hashlib.sha256(result.stdout).hexdigest()
        elif action != "focus":
            raise ValueError("Unknown desktop request")
        self.events.append(data)
        request.with_suffix(".done").touch(exist_ok=False)
        print("Delivered", order, action, flush=True)

    def save(self) -> None:
        try:
            data = {"events": self.events, "clipboard": self.clipboard, "pid": self.pid, "postImeModifiers": self.modifiers}
            (self.directory / "native.json").write_text(json.dumps(data, indent=2), encoding="utf-8")
        finally:
            self.session.close()


def check_player(directory: Path, token: str, *, windows: bool = False) -> None:
    report = json.loads((directory / "screen.json").read_text(encoding="utf-8-sig"))
    require(report.get("platform") == ("WindowsPlayer" if windows else "LinuxPlayer") and report.get("batchMode") is False, "Expected the requested graphical player")
    require(report.get("version") == "6000.5.2f1" and report.get("token") == token, "Unexpected test identity")
    require(report.get("graphics") in ({"Direct3D11"} if windows else {"OpenGLCore", "Vulkan"}), "Expected a real graphics device")
    require((report.get("width"), report.get("height")) == SIZE, "Unexpected display size")
    for flag in ("nativeMouse", "nativeKeyboard", "focus", "drag", "range", "line", "trace", "filters", "search", "resized", "navigated", "cut", "pasted", "chosen", "narrow", "seeded", "restored", "keyBar", "cornerAbsent", "escapeClosed", "symbolsReady", "passed"):
        require(report.get(flag) is True, f"Missing {flag} at {report.get('phase')}")
    require(report.get("phase") == "done" and report.get("failure") == "", "Player did not finish")
    require(report.get("presses") == report.get("releases") == 24 and report.get("keys") == 2 and report.get("ordinaryCharacterEvents") == 14,
            "Missing or duplicate input")
    require(report.get("panelPresses") == 24 and type(report.get("panelReleases")) is int
            and 0 <= report["panelReleases"] <= 24, "Unexpected panel input")
    require(report.get("symbolCopy") == COPY["symbols"] and type(report.get("symbolStart")) is int
            and report["symbolStart"] == 0 and type(report.get("symbolEnd")) is int
            and report["symbolEnd"] == len(COPY["symbols"]), "Invalid player symbol selection")
    require(report.get("ime") is (not windows) and report.get("unicodeKey") is windows, "Wrong text input case")
    method = () if windows else ("composing", "nativeVisible")
    for flag in ("highlightedBefore", "highlightRestored", *method):
        require(report.get(flag) is True, f"Missing native composition witness {flag}")
    require(report.get("selectedDraft") == "spawn golem"
            and type(report.get("selectionStart")) is int and report["selectionStart"] == 0
            and type(report.get("selectionEnd")) is int and report["selectionEnd"] == len(report["selectedDraft"]),
            "Command selection was incomplete")
    require(report.get("before") == "echo t" and report.get("committed") == "echo té", "Input method result differs")
    if not windows:
        preedit = report.get("preedit")
        expected = "u00e9"
        require(isinstance(preedit, str) and preedit.lower() == expected, "No observed Unicode input")
    require(report.get("preloadedCaption") == "Execute from preload" and type(report.get("preloadedRows")) is int
            and report["preloadedRows"] == 7, "Wrong settings in the player")
    require(43.99 <= report["choiceHeight"] <= 44.01, "Unexpected touch target")
    require(type(report.get("keyFrames")) is int and report["keyFrames"] >= 8 and report.get("keyPresses") == 5,
            "Missing simulated-inset frames or native presses")
    require(report.get("keyClicks") == "Previous command|Next command|Complete command|Close terminal|", "Missing button click")
    require(report.get("previous") == "spawn goblin" and report.get("next") == "" and report.get("accepted") == "spawn golem",
            "Touch history or selected completion differs")
    require(all(type(report.get(k)) in (float, int) and 0 <= report[k] <= SIZE[0] for k in ("keyTop", "keyBottom", "keyWidth", "keyHeight"))
            and 43.99 <= report["keyHeight"] <= report["keyBottom"] - report["keyTop"] + 0.01 and 43.99 <= report["keyWidth"]
            and report["keyBottom"] <= SIZE[1] - 180 + 1, "Small or obscured touch row")
    native = json.loads((directory / "native.json").read_text())
    expected = {name: hashlib.sha256(value.encode("utf-8")).hexdigest() for name, value in COPY.items()}
    states = native.get("postImeModifiers")
    require(states == [0] and all(type(v) is int for v in states), "Missing post-IME releases")
    require(native.get("clipboard") == expected, "Missing external clipboard checks")
    events = native["events"]
    require([e["id"] for e in events] == list(range(1, len(events) + 1)), "Broken event sequence")
    text_entry = ["unicode"] if windows else ["preedit", "commit"]
    require([e["action"] for e in events if e["action"] != "mouse"] == ["focus", "copy", "range", "line", "trace", "marker", "select", "cut", "clipboard", "paste", "prefix", "select", "replace", *text_entry, "prefix", "down", "select", "copy", "symbols"],
            "Missing desktop interaction")
    pressed = [e["down"] for e in events if e["action"] == "mouse"]
    require(pressed == [False] + [True] * 9 + [False] + [False, True, False] * 23, "Unexpected pointer sequence")
    require(len(events) == (99 if windows else 100) and [e["action"] for e in events[-6:]] == ["mouse", "mouse", "mouse", "select", "copy", "symbols"],
            "Missing final symbol selection")
    frames = {}
    scenarios = [name for name in FRAMES if not (windows and name == "preedit")]
    for scenario in scenarios:
        data = (directory / (scenario + ".png")).read_bytes()
        scanlines = media_frames.pixels(data, SIZE)
        require(len(set(scanlines)) >= 12, f"Blank {scenario} frame")
        frames[scenario] = hashlib.sha256(data).hexdigest()
    require(len(set(frames.values())) == len(scenarios), "Repeated frames")
    (directory / "frames.json").write_text(json.dumps(frames, indent=2), encoding="utf-8")


def extract_player(bundle: Path, target: Path, sha: str, *, windows: bool = False) -> Path:
    receipt = json.loads((bundle / "build.json").read_text())
    require(receipt["sha"] == sha and receipt["version"] == "6000.5.2f1", "Unexpected build")
    archive = bundle / ("windows.zip" if windows else "linux.zip")
    require(hashlib.sha256(archive.read_bytes()).hexdigest() == receipt["digest"], "Wrong player digest")
    target.mkdir()
    with zipfile.ZipFile(archive) as z:
        require(sorted(z.namelist()) == sorted(receipt["files"]), "Unexpected player file list")
        for name in z.namelist():
            require(not any(part in {"", ".", ".."} for part in name.split("/")) and ":" not in name and "\\" not in name
                    and (target / name).resolve().is_relative_to(target.resolve()), "Unsafe player path")
            path = Path(z.extract(name, target))
            require(hashlib.sha256(path.read_bytes()).hexdigest() == receipt["files"][name], "Corrupted player data")
    player = target / ("Game.exe" if windows else "Game.x86_64")
    require(player.is_file(), "Missing executable")
    if not windows:
        player.chmod(0o700)
    return player


def seed_clipboard(token: str) -> None:
    require(bool(re.fullmatch(r":[0-9]+", os.environ["DISPLAY"])), "Expected an isolated local display")
    require(os.environ["DX_TERMINAL_XVFB"] == os.environ["DISPLAY"], "Use a private X11 session")
    require(bool(re.fullmatch("[0-9a-f]{32}", token)), "Expected a one-time challenge")
    value = ("dx-" + token).encode("utf-8")
    command = ["xclip", "-selection", "clipboard"]
    subprocess.run([*command, "-in"], input=value, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=True, timeout=5)
    result = subprocess.run([*command, "-out"], capture_output=True, check=True, timeout=5)
    require(result.stdout == value, "Unable to establish the starting value")


def main() -> None:
    job = Path(os.environ["RUNNER_TEMP"])
    out = job / "visual-input"
    out.mkdir()
    player = extract_player(job / "screen-game", job / "game", '15bbc252869ebf148b1fbc1fe4b1dfdbc8a38458')
    token = secrets.token_hex(16)
    home = Path(os.environ["HOME"])
    require(home.is_relative_to(job) and home.name == "unit-home", "Use a private home")
    seed_clipboard(token)
    env = {k: v for k, v in os.environ.items() if k in ("PATH", "LANG", "DISPLAY", "XAUTHORITY", "LD_LIBRARY_PATH", "XDG_RUNTIME_DIR",
                                                       "DBUS_SESSION_BUS_ADDRESS", "XDG_CONFIG_HOME", "IBUS_ADDRESS", "SDL_IM_MODULE",
                                                       "SDL_IME_INTERNAL_EDITING", "SDL_IME_SUPPORT_EXTENDED_TEXT", "XMODIFIERS", "LC_ALL")}
    env.update(HOME=str(home), LIBGL_ALWAYS_SOFTWARE="1", SDL_VIDEODRIVER="x11")
    command = [str(player), "-force-glcore", "-screen-fullscreen", "0", "-screen-width", str(SIZE[0]),
               "-screen-height", str(SIZE[1]), "-dxScreen", str(out), "-dxToken", token, "-logFile", str(out / "player.log")]
    with (out / "console.log").open("wb") as log, subprocess.Popen(command, cwd=player.parent, env=env, stdout=log, stderr=log) as game:
        deadline = time.monotonic() + 150
        desktop = None
        try:
            desktop = Desktop(game.pid, out)
            while game.poll() is None:
                require(time.monotonic() < deadline, "Player did not quit")
                desktop.step()
            require(game.returncode == 0, f"Player exit {game.returncode}")
        finally:
            if game.poll() is None:
                game.kill()
                game.wait(timeout=10)
            if desktop is not None:
                desktop.save()
    check_player(out, token)
    print("Native mouse, keyboard, clipboard, search, narrow layout, operating system IME and all four soft keys passed")


if __name__ == "__main__":
    main()
