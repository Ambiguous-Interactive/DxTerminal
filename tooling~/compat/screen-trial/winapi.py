"""Desktop and input bindings for the private player on a GitHub-hosted Windows worker."""
from __future__ import annotations

import ctypes as c
from ctypes import wintypes as w
import os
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
        self.display = size(0), size(1)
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
        self.peek = attach(api, "PeekMessageW", w.BOOL, c.POINTER(w.MSG), w.HWND, w.UINT, w.UINT, w.UINT)
        self.translate = attach(api, "TranslateMessage", w.BOOL, c.POINTER(w.MSG))
        self.dispatch = attach(api, "DispatchMessageW", c.c_ssize_t, c.POINTER(w.MSG))
        self.sequence = attach(api, "GetClipboardSequenceNumber", w.DWORD)
        self.owner = attach(api, "GetClipboardOwner", w.HWND)
        self.lock = attach(kernel, "GlobalLock", c.c_void_p, w.HANDLE)
        self.unlock = attach(kernel, "GlobalUnlock", w.BOOL, w.HANDLE)
        self.free = attach(kernel, "GlobalFree", w.HANDLE, w.HANDLE)
        self.alloc = attach(kernel, "GlobalAlloc", w.HANDLE, w.UINT, c.c_size_t)
        self.length = attach(kernel, "GlobalSize", c.c_size_t, w.HANDLE)
        self.open = attach(api, "OpenClipboard", w.BOOL, w.HWND)
        self.empty = attach(api, "EmptyClipboard", w.BOOL)
        self.close = attach(api, "CloseClipboard", w.BOOL)
        self.read = attach(api, "GetClipboardData", w.HANDLE, w.UINT)
        self.write = attach(api, "SetClipboardData", w.HANDLE, w.UINT, w.HANDLE)
        self.visible = attach(api, "IsWindowVisible", w.BOOL, w.HWND)
        self.bounds = attach(api, "GetClientRect", w.BOOL, w.HWND, c.POINTER(w.RECT))
        self.find = attach(api, "FindWindowExW", w.HWND, w.HWND, w.HWND, w.LPCWSTR, w.LPCWSTR)
        self.move_window = attach(api, "SetWindowPos", w.BOOL, w.HWND, w.HWND, c.c_int, c.c_int, c.c_int, c.c_int, w.UINT)
        self.scan = attach(api, "MapVirtualKeyW", w.UINT, w.UINT, w.UINT)
        self.state = attach(api, "GetAsyncKeyState", c.c_short, c.c_int)
        self.received = []
        self.clip = self.create(0, "STATIC", "Private test clipboard", 0x80000000, 0, 0, 10, 10, None, None, None, None)
        require(self.clip, "Missing private clipboard owner")

    def pump(self, seconds: float) -> None:
        msg = w.MSG()
        until = time.monotonic() + seconds
        while time.monotonic() < until:
            while self.peek(c.byref(msg), None, 0, 0, 1):
                if msg.hWnd == self.clip:
                    self.received.append(msg.message)
                self.translate(c.byref(msg))
                self.dispatch(c.byref(msg))
            time.sleep(0.004)
