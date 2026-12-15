"""Use a fixed key sequence only on this game's private Xvfb display."""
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
STAGES = ("replace", "preedit", "commit", "tail", "recover", "end")
ACTIONS = ("focus", "mouse", "mouse", "mouse", *STAGES)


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
        require(order <= len(ACTIONS) and data["id"] == order, "Unexpected event order")
        action = data["action"]
        require(action == ACTIONS[order - 1], "Unexpected event")
        if action == "focus":
            self.focus()
        self.demand_focus()
        if action == "mouse":
            require(data["down"] is (order == 3), "Unexpected button")
            self.pointer(data)
        elif action in ("tail", "recover", "end"):
            self.modifiers.append(self.root.query_pointer().mask)
            require(not any(self.modifiers), "An X11 modifier remained active")
            keys = {"tail": ("g", "o"), "recover": ("Control_L", "Shift_L"), "end": ("o", "k")}
            for symbol in keys[action]:
                self.key(symbol, True)
                self.key(symbol, False)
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
            elif variant in ("frspace", "frrelease", "frreverse"):
                # The top row gives digits on French AZERTY while Shift is held.
                if action == "preedit":
                    self.key("Control_L", True)
                    self.key("Shift_L", True)
                    for symbol in ("u", "0", "0", "e", "9"):
                        self.key(symbol, True)
                        self.key(symbol, False)
                else:
                    if variant == "frspace":
                        commit_key = "space"
                        self.key(commit_key, True)
                        self.key(commit_key, False)
                    first, last = ("Control_L", "Shift_L") if variant == "frreverse" else ("Shift_L", "Control_L")
                    self.key(first, False)
                    self.key(last, False)
            else:
                raise ValueError("Unexpected variant")
        elif action != "focus":
            raise ValueError("Unknown desktop request")
        self.events.append(data)
        request.with_suffix(".done").touch(exist_ok=False)
        print("Delivered", order, action, flush=True)

    def save(self) -> None:
        try:
            data = {"events": self.events, "pid": self.pid, "postImeModifiers": self.modifiers}
            (self.directory / "native.json").write_text(json.dumps(data, indent=2), encoding="utf-8")
        finally:
            self.session.close()


def check_player(directory: Path, token: str, target: str, variant: str) -> dict[str, Any]:
    report = json.loads((directory / "screen.json").read_text(encoding="utf-8-sig"))
    native = json.loads((directory / "native.json").read_text())
    require(report.get("platform") == "LinuxPlayer" and report.get("batchMode") is False, "Expected a Linux window")
    require(report.get("version") == "6000.5.2f1" and report.get("token") == token and report.get("target") == target,
            "Unexpected test identity")
    require(report.get("graphics") == "OpenGLCore" and (report.get("width"), report.get("height")) == SIZE, "Missing rendered screen")
    require(report.get("terminalActive") is (target == "prompt"), "Wrong target")
    require(report.get("nativeMouse") is True and report.get("nativeKeyboard") is True, "Expected both native devices")
    require(report.get("phase") == "done" and report.get("failure") == "", "Player did not finish")
    require(report.get("presses") == report.get("releases") == 1, "Expected one player click")
    require(tuple(e["action"] for e in native["events"]) == ACTIONS, "Lost desktop events")
    require([e["id"] for e in native["events"]] == list(range(1, len(ACTIONS) + 1)), "Invalid native event order")
    require(native["postImeModifiers"] == [0, 0, 0], "X11 modifier still active")
    require(tuple(s["phase"] for s in report["samples"]) == STAGES, "Missing a sample")
    samples = {s["phase"]: s for s in report["samples"]}
    require(all(s["focused"] is True for s in samples.values()), "Field lost focus")
    require(samples["replace"]["draft"] == "echo t", "Wrong initial draft")
    require(samples["preedit"]["composition"].lower() == "u00e9", "No observed Unicode composition")
    require(samples["commit"]["draft"] == "echo té" and samples["commit"]["composition"] == "", "Unexpected commit")
    require(samples["recover"]["draft"] == samples["tail"]["draft"], "Recovery altered text")
    require(samples["end"]["draft"] == samples["tail"]["draft"] + "ok", "Recovery failed")
    require(all(not samples["end"][flag] for flag in ("oldShift", "oldControl", "newShift", "newControl")),
            "A modifier remained active after recovery")
    require(any(k["phase"] == "replace" and k["down"] for k in report["keys"]), "Expected keyboard events")
    frames = {}
    for phase in STAGES:
        data = (directory / (phase + ".png")).read_bytes()
        require(len(set(media_frames.pixels(data, SIZE))) >= 12, f"Blank {phase} frame")
        frames[phase] = hashlib.sha256(data).hexdigest()
    require(len({frames[p] for p in ("replace", "commit", "end")}) == 3, "Repeated frames")
    post = samples["tail"]
    result = {"target": target, "variant": variant, "frames": frames, "unchangedTyping": post["draft"] == "echo tégo",
              "tail": post, "commit": samples["commit"], "transitions": [k for k in report["keys"] if k["phase"] == "tail"]}
    (directory / "comparison.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
    require(variant != "frspace" or result["unchangedTyping"], "Held-key control failed")
    return result


def extract_player(bundle: Path, target: Path, sha: str) -> Path:
    receipt = json.loads((bundle / "build.json").read_text())
    require(receipt["sha"] == sha and receipt["version"] == "6000.5.2f1", "Unexpected build")
    archive = bundle / "linux.zip"
    require(hashlib.sha256(archive.read_bytes()).hexdigest() == receipt["digest"], "Wrong player digest")
    target.mkdir()
    with zipfile.ZipFile(archive) as z:
        require(sorted(z.namelist()) == sorted(receipt["files"]), "Unexpected player file list")
        for name in z.namelist():
            require(not any(part in {"", ".", ".."} for part in name.split("/")) and ":" not in name and "\\" not in name
                    and (target / name).resolve().is_relative_to(target.resolve()), "Unsafe player path")
            path = Path(z.extract(name, target))
            require(hashlib.sha256(path.read_bytes()).hexdigest() == receipt["files"][name], "Corrupted player data")
    player = target / "Game.x86_64"
    require(player.is_file(), "Missing executable")
    player.chmod(0o700)
    return player


def main() -> None:
    job = Path(os.environ["RUNNER_TEMP"])
    out = job / "visual-input"
    out.mkdir()
    target = os.environ["DX_FIELD"]
    variant = os.environ["DX_VARIANT"]
    require(target in ("plain", "prompt") and variant in ("usdirect", "frspace", "frrelease", "frreverse"), "Unexpected case")
    player = extract_player(job / "screen-game", job / "game", os.environ["GITHUB_SHA"])
    token = secrets.token_hex(16)
    home = Path(os.environ["HOME"])
    require(home.is_relative_to(job) and home.name == "unit-home", "Use a private home")
    env = {k: v for k, v in os.environ.items() if k in ("PATH", "LANG", "DISPLAY", "XAUTHORITY", "LD_LIBRARY_PATH", "XDG_RUNTIME_DIR",
                                                       "DBUS_SESSION_BUS_ADDRESS", "XDG_CONFIG_HOME", "IBUS_ADDRESS", "SDL_IM_MODULE",
                                                       "SDL_IME_INTERNAL_EDITING", "SDL_IME_SUPPORT_EXTENDED_TEXT", "XMODIFIERS", "LC_ALL")}
    env.update(HOME=str(home), LIBGL_ALWAYS_SOFTWARE="1", SDL_VIDEODRIVER="x11")
    command = [str(player), "-force-glcore", "-screen-fullscreen", "0", "-screen-width", str(SIZE[0]),
               "-screen-height", str(SIZE[1]), "-dxScreen", str(out), "-dxToken", token, "-dxTarget", target, "-logFile", str(out / "player.log")]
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
    result = check_player(out, token, target, variant)
    print("Compared", target, variant, "ordinary typing preserved", result["unchangedTyping"], result["tail"])


if __name__ == "__main__":
    main()
