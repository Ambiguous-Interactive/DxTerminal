"""Drive the disposable Windows player. The Linux job checks live IME preedit separately."""
from __future__ import annotations

from contextlib import contextmanager
import ctypes as c
from ctypes import wintypes as w
import hashlib
import json
import os
from pathlib import Path
import secrets
import subprocess
import time

from desktop import COPY, SIZE, check_player, extract_player
from winapi import Input, Key, Mouse, Payload, Window, require

EXPECTED = {
    1: "focus", 13: "copy", 14: "range", 21: "line", 25: "trace", 41: "marker", 57: "select",
    58: "cut", 59: "clipboard", 60: "paste", 67: "prefix", 74: "select", 75: "replace",
    76: "unicode", 86: "prefix", 87: "down", 97: "select", 98: "copy", 99: "symbols",
}


class Desktop(Window):
    def __init__(self, directory: Path) -> None:
        super().__init__()
        self.directory = directory
        self.hwnd = None
        self.game = None
        self.down = False
        self.events = []
        self.hashes = {}
        self.transitions = []
        self.key_events = []
        self.moves = []
        self.last = None
        self.modifiers = []

    @contextmanager
    def opened(self):
        deadline = time.monotonic() + 2
        while not self.open(self.clip):
            require(time.monotonic() < deadline, "Clipboard did not open")
            self.pump(0.02)
        try:
            yield
        finally:
            require(self.close(), "Clipboard did not close")

    def seed(self, value: str) -> None:
        raw = (value + "\0").encode("utf-16-le")
        with self.opened():
            require(self.empty(), "Could not initialize clipboard")
            data = self.alloc(2, len(raw))  # GMEM_MOVEABLE
            require(data, "Missing clipboard memory")
            try:
                point = self.lock(data)
                require(point, "Clipboard memory unavailable")
                try:
                    c.memmove(point, raw, len(raw))
                finally:
                    self.unlock(data)
                require(self.write(13, data), "Cannot set CF_UNICODETEXT")
                data = None
            finally:
                if data:
                    self.free(data)
        require(self.owner() == self.clip and self.contents() == value, "Clipboard challenge differs")
        self.last = self.sequence()

    def contents(self) -> str:
        with self.opened():
            block = self.read(13)
            require(block and 2 <= self.length(block) <= 4096, "Missing or oversized clipboard value")
            point = self.lock(block)
            require(point, "Clipboard text unavailable")
            try:
                raw = c.string_at(point, self.length(block))
                units = [raw[n:n + 2] for n in range(0, len(raw), 2)]
                require(b"\0\0" in units, "Unterminated clipboard value")
                return raw[:2 * units.index(b"\0\0")].decode("utf-16-le")
            finally:
                self.unlock(block)

    def owned(self, hwnd) -> bool:
        pid = w.DWORD()
        return bool(hwnd and self.game.poll() is None and self.pid(hwnd, c.byref(pid)) and pid.value == self.game.pid)

    def dimensions(self, hwnd) -> tuple[int, int]:
        rect = w.RECT()
        require(self.bounds(hwnd, c.byref(rect)), "Cannot inspect game bounds")
        return rect.right - rect.left, rect.bottom - rect.top

    def claim(self) -> None:
        matches = []
        target = None
        for _ in range(512):
            target = self.find(None, target, None, None)
            if not target:
                break
            if self.owned(target) and self.visible(target):
                size = self.dimensions(target)
                print("Player client", size, flush=True)
                if size == SIZE:
                    matches.append(target)
        require(len(matches) == 1, "Missing or ambiguous owned player window")
        self.hwnd = matches[0]
        require(self.owned(self.hwnd), "Player exited")
        require(self.move_window(self.hwnd, None, 8, 4, 0, 0, 1), "Cannot position game")
        self.focus(self.hwnd)
        self.pump(0.4)
        self.demand_focus()
        require(not any(self.state(code) & 0x8000 for code in (1, 16, 17, 18)), "Held button or modifier")

    def demand_focus(self) -> None:
        require(self.owned(self.hwnd) and self.foreground() == self.hwnd and self.visible(self.hwnd), "Lost game focus")
        require(self.dimensions(self.hwnd) == SIZE, "Unexpected client size")

    def send(self, event: Input, delay: float) -> None:
        self.demand_focus()
        require(self.send_input(1, c.byref(event), c.sizeof(Input)) == 1, "Input not delivered")
        self.pump(delay)
        self.demand_focus()

    def key(self, code: int, pressed: bool, unicode: bool = False) -> None:
        scan = code if unicode else self.scan(code, 0)
        require(0 < scan < 256, "Unexpected code")
        flags = (4 if unicode else 8) | (1 if code == 40 else 0) | (0 if pressed else 2)
        self.send(Input(1, Payload(key=Key(0, scan, flags))), 0.08)
        self.key_events.append([len(self.events) + 1, code, scan, flags])

    def tap(self, code: int, unicode: bool = False) -> None:
        self.key(code, True, unicode)
        self.key(code, False, unicode)

    def pointer(self, item: dict) -> None:
        x, y, down = (item[name] for name in ("x", "y", "down"))
        require(type(x) is int and type(y) is int and type(down) is bool, "Invalid pointer state")
        require(0 <= x < SIZE[0] and 0 <= y < SIZE[1], "Outside the client")
        point = w.POINT(x, y)
        require(self.transform(self.hwnd, c.byref(point)) and self.at(point) == self.hwnd, "Game target obscured")
        px, py = point.x, point.y
        width, height = self.display
        require(0 <= px < width and 0 <= py < height, "Outside the display")
        mx = ((2 * px + 1) * 32768) // width
        my = ((2 * py + 1) * 32768) // height
        self.send(Input(0, Payload(mouse=Mouse(mx, my, 0, 0x8001))), 0.035)
        current = w.POINT()
        require(self.position(c.byref(current)) and (current.x, current.y) == (px, py), "Pointer position differs")
        require(self.at(current) == self.hwnd, "Moved outside game")
        self.moves.append([px, py])
        if self.down != down:
            self.send(Input(0, Payload(mouse=Mouse(flags=2 if down else 4))), 0.06)
            self.down = down
            self.transitions.append([len(self.events) + 1, down])
        require(bool(self.state(1) & 0x8000) == down, "Left button state differs")

    def step(self) -> None:
        order = len(self.events) + 1
        request = self.directory / f"event-{order}.json"
        if not request.is_file():
            self.pump(0.01)
            return
        item = json.loads(request.read_text(encoding="utf-8-sig"))
        action = item["action"]
        require(item["id"] == order <= 99 and action == EXPECTED.get(order, "mouse"), "Unexpected event")
        if order == 1:
            self.claim()
        self.demand_focus()
        if order == 77:
            self.modifiers.append(sum(1 for code in (16, 17, 18) if self.state(code) & 0x8000))
            require(self.modifiers == [0], "Held modifier after Unicode key")
        if action == "mouse":
            self.pointer(item)
        elif action in ("copy", "select", "cut", "paste"):
            if action == "paste":
                require(self.last == self.sequence() and self.contents() == COPY["clipboard"], "Unexpected paste source")
            self.key(162, True)
            self.tap(ord({"copy": "C", "select": "A", "cut": "X", "paste": "V"}[action]))
            self.key(162, False)
        elif action in ("prefix", "marker", "replace"):
            for ch in {"prefix": "SPAWN GO", "marker": "MARKER", "replace": "ECHO T"}[action]:
                self.tap(ord(ch))
        elif action == "down":
            self.tap(40)
        elif action == "unicode":
            self.tap(0xe9, True)
        elif action in COPY:
            require(self.last != self.sequence(), "Clipboard did not change")
            value = self.contents().replace("\r\n", "\n")
            require(value == COPY[action], f"Clipboard differs after {action}")
            self.hashes[action] = hashlib.sha256(value.encode("utf-8")).hexdigest()
            self.last = self.sequence()
        self.events.append(item)
        request.with_suffix(".done").touch(exist_ok=False)
        print("Delivered", order, action, flush=True)

    def save(self) -> None:
        data = {"events": self.events, "clipboard": self.hashes, "pid": self.game.pid, "postImeModifiers": self.modifiers,
                "transitions": self.transitions, "keys": self.key_events, "moves": self.moves}
        (self.directory / "native.json").write_text(json.dumps(data, indent=2), encoding="utf-8")


def run(player: Path, out: Path, challenge: str, desktop: Desktop) -> None:
    # Use the popup client to fit the full 960 by 720 viewport on a 1024 by 768 display.
    command = [str(player), "-force-d3d11", "-force-d3d11-bitblt-model", "-popupwindow", "-screen-fullscreen", "0",
               "-screen-width", str(SIZE[0]), "-screen-height", str(SIZE[1]), "-dxScreen", str(out),
               "-dxToken", challenge, "-logFile", str(out / "player.log")]
    env = {k: v for k, v in os.environ.items() if k.upper() in {
        "PATH", "USERPROFILE", "SYSTEMROOT", "WINDIR", "TEMP", "TMP", "LOCALAPPDATA", "APPDATA", "PROGRAMDATA",
        "PROGRAMFILES", "PROGRAMFILES(X86)", "HOMEDRIVE", "HOMEPATH", "USERNAME", "COMSPEC", "SYSTEMDRIVE",
    }}
    desktop.seed("dx-" + challenge)
    with (out / "console.log").open("wb") as log, subprocess.Popen(command, cwd=player.parent, env=env, stdout=log, stderr=log) as game:
        desktop.game = game
        deadline = time.monotonic() + 210
        try:
            while game.poll() is None:
                require(time.monotonic() < deadline, "Player did not quit")
                desktop.step()
            require(game.returncode == 0, f"Player exit {game.returncode}")
        finally:
            if game.poll() is None:
                game.kill()
                game.wait(timeout=10)
            desktop.save()
    require(desktop.contents() == "dx-" + challenge, "Initial clipboard state was not restored")
    require(len(desktop.moves) == 80 and [v for _, v in desktop.transitions] == [True, False] * 24, "Button events differ")
    require(len(desktop.key_events) == 88 and len(desktop.hashes) == 5, "Incomplete key or clipboard evidence")
    check_player(out, challenge, windows=True)


def main() -> None:
    job = Path(os.environ["RUNNER_TEMP"])
    out = job / "visual-input"
    out.mkdir()
    desktop = Desktop(out)
    try:
        exe = extract_player(job / "window-hosted", job / "game", os.environ["GITHUB_SHA"], windows=True)
        run(exe, out, secrets.token_hex(16), desktop)
    finally:
        desktop.destroy(desktop.clip)
    print("Windows input passed with 24 button pairs, 44 key pairs, five clipboard checks and 18 distinct frames")


if __name__ == "__main__":
    main()
