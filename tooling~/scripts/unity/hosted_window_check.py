"""Check input delivery to a private test window on a GitHub-hosted Windows worker."""
from __future__ import annotations

import ctypes as c
from ctypes import wintypes as w
import os
import secrets
import time


def require(value, reason: str) -> None:
    if not value:
        raise RuntimeError(reason)


def hosted() -> None:
    require(os.name == "nt" and os.environ.get("RUNNER_ENVIRONMENT") == "github-hosted"
            and os.environ.get("GITHUB_EVENT_NAME") == "workflow_dispatch", "Requires hosted Windows CI")


class Mouse(c.Structure):
    _fields_ = [("x", w.LONG), ("y", w.LONG), ("data", w.DWORD), ("flags", w.DWORD),
                ("time", w.DWORD), ("extra", c.c_size_t)]


class Key(c.Structure):
    _fields_ = [("code", w.WORD), ("scan", w.WORD), ("flags", w.DWORD), ("time", w.DWORD), ("extra", c.c_size_t)]


class Payload(c.Union):
    _fields_ = [("mouse", Mouse), ("key", Key)]


class Input(c.Structure):
    _fields_ = [("kind", w.DWORD), ("payload", Payload)]


def attach(dll, name, result, *params):
    proc = getattr(dll, name)
    proc.argtypes, proc.restype = params, result
    return proc


class Window:
    def __init__(self) -> None:
        hosted()
        require(c.sizeof(Input) == 40, "Expected 64-bit Windows input")
        kernel = c.WinDLL("kernel32.dll", use_last_error=True, winmode=0x0800)
        query = attach(kernel, "ProcessIdToSessionId", w.BOOL, w.DWORD, c.POINTER(w.DWORD))
        session = w.DWORD()
        require(query(os.getpid(), c.byref(session)), "Missing session")
        print("Interactive session", session.value != 0, flush=True)
        require(session.value != 0, "No interactive session on this host")
        api = c.WinDLL("user32.dll", use_last_error=True, winmode=0x0800)
        self.api = api
        attach(api, "SetProcessDPIAware", w.BOOL)()
        size = attach(api, "GetSystemMetrics", c.c_int, c.c_int)
        print("Display", size(0), size(1), flush=True)
        require(size(0) >= 650 and size(1) >= 400, "Unexpected display size")
        self.create = attach(api, "CreateWindowExW", w.HWND, w.DWORD, w.LPCWSTR, w.LPCWSTR, w.DWORD,
                             c.c_int, c.c_int, c.c_int, c.c_int, w.HWND, w.HANDLE, w.HANDLE, c.c_void_p)
        self.destroy = attach(api, "DestroyWindow", w.BOOL, w.HWND)
        self.foreground = attach(api, "GetForegroundWindow", w.HWND)
        self.focus = attach(api, "SetForegroundWindow", w.BOOL, w.HWND)
        self.pid = attach(api, "GetWindowThreadProcessId", w.DWORD, w.HWND, c.POINTER(w.DWORD))
        self.transform = attach(api, "ClientToScreen", w.BOOL, w.HWND, c.POINTER(w.POINT))
        self.cursor = attach(api, "SetCursorPos", w.BOOL, c.c_int, c.c_int)
        self.position = attach(api, "GetCursorPos", w.BOOL, c.POINTER(w.POINT))
        self.at = attach(api, "WindowFromPoint", w.HWND, w.POINT)
        self.send_input = attach(api, "SendInput", w.UINT, w.UINT, c.POINTER(Input), c.c_int)
        self.message = attach(api, "SendMessageW", c.c_ssize_t, w.HWND, w.UINT, c.c_size_t, c.c_ssize_t)
        self.peek = attach(api, "PeekMessageW", w.BOOL, c.POINTER(w.MSG), w.HWND, w.UINT, w.UINT, w.UINT)
        self.translate = attach(api, "TranslateMessage", w.BOOL, c.POINTER(w.MSG))
        self.dispatch = attach(api, "DispatchMessageW", c.c_ssize_t, c.POINTER(w.MSG))
        self.sequence = attach(api, "GetClipboardSequenceNumber", w.DWORD)
        self.owner = attach(api, "GetClipboardOwner", w.HWND)
        self.get = attach(api, "GetWindowTextW", c.c_int, w.HWND, w.LPWSTR, c.c_int)
        self.received = []

    def pump(self, seconds: float) -> None:
        msg = w.MSG()
        until = time.monotonic() + seconds
        while time.monotonic() < until:
            while self.peek(c.byref(msg), None, 0, 0, 1):
                if msg.hWnd == self.hwnd:
                    self.received.append(msg.message)
                self.translate(c.byref(msg))
                self.dispatch(c.byref(msg))
            time.sleep(0.004)

    def require_owner(self) -> None:
        pid = w.DWORD()
        require(self.hwnd and self.foreground() == self.hwnd, "Test window is not in the foreground")
        require(self.pid(self.hwnd, c.byref(pid)) and pid.value == os.getpid(), "Unexpected window owner")

    def move(self, index: int) -> None:
        self.require_owner()
        pos = self.message(self.hwnd, 0xd6, index, 0)  # EM_POSFROMCHAR
        require(pos >= 0, "Missing character position")
        point = w.POINT((pos & 65535) + 1, (pos >> 16) + 4)
        require(self.transform(self.hwnd, c.byref(point)) and self.at(point) == self.hwnd, "Target covered")
        require(self.cursor(point.x, point.y), "Could not move the cursor")
        self.pump(0.12)
        actual = w.POINT()
        require(self.position(c.byref(actual)) and (actual.x, actual.y) == (point.x, point.y), "Missing cursor move")

    def submit(self, *events: Input) -> None:
        self.require_owner()
        batch = (Input * len(events))(*events)
        require(self.send_input(len(events), batch, c.sizeof(Input)) == len(events), "Input was not delivered")
        self.pump(0.12)
        self.require_owner()

    def button(self, down: bool) -> None:
        point = w.POINT()
        require(self.position(c.byref(point)) and self.at(point) == self.hwnd, "Pointer outside test window")
        self.submit(Input(0, Payload(mouse=Mouse(flags=2 if down else 4))))

    def chord(self, key: str) -> None:
        self.submit(*(Input(1, Payload(key=Key(code, 0, flags))) for code, flags in
                      [(17, 0), (ord(key), 0), (ord(key), 2), (17, 2)]))

    def value(self) -> str:
        text = c.create_unicode_buffer(64)
        self.get(self.hwnd, text, len(text))
        return text.value

    def check(self) -> None:
        seed = "TEST" + secrets.token_hex(14)
        self.hwnd = self.create(0, "EDIT", seed, 0x10cf0080, 50, 70, 550, 95, None, None, None, None)
        require(self.hwnd, "Could not open test window")
        try:
            self.focus(self.hwnd)
            self.pump(0.45)
            self.require_owner()
            require(self.value() == seed, "Initial value missing")
            print("Foreground and owner confirmed", flush=True)
            self.move(4)
            self.button(True)
            self.move(12)
            self.button(False)
            region = self.message(self.hwnd, 0xb0, 0, 0)  # EM_GETSEL
            print("Selection", region & 65535, region >> 16, flush=True)
            require((region & 65535, region >> 16) == (4, 12), "Incorrect selection")
            require(self.received.count(0x201) == self.received.count(0x202) == 1, "Missing pointer transitions")
            for key in ("C", "X"):
                start = self.sequence()
                self.chord(key)
                require(self.sequence() != start and self.owner() == self.hwnd, "Clipboard was not set by the test")
            require(self.value() == seed[:4] + seed[12:], "Unexpected cut")
            require(self.owner() == self.hwnd, "Clipboard ownership changed")
            self.chord("V")
            require(self.value() == seed, "Unexpected paste")
            require(self.received.count(0x100) == self.received.count(0x101) == 6, "Missing key transitions")
            print("Private selection, copy, cut and paste passed with 12 key and two mouse transitions", flush=True)
        finally:
            self.destroy(self.hwnd)


if __name__ == "__main__":
    Window().check()
