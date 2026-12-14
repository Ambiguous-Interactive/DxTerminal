"""Handle temporary files shared with a just-exited Unity process."""
from __future__ import annotations

from contextlib import contextmanager
from pathlib import Path
import sys
import tempfile
from threading import Thread
import time
from typing import Callable, Generator, TypeVar

T = TypeVar("T")
ERROR_SHARING_VIOLATION = 32
MAX_SHARING_RETRIES = 20
SHARING_RETRY_DELAY = 0.5


def _file_users(path: Path) -> tuple[int, ...] | None:
    # Ask Windows Restart Manager about one log. Discard all names, service details and session data.
    import ctypes

    class ProcessInfo(ctypes.Structure):
        _fields_ = [
            ("pid", ctypes.c_uint32),
            ("created", ctypes.c_uint32 * 2),
            ("application", ctypes.c_uint16 * 256),
            ("service", ctypes.c_uint16 * 64),
            ("kind", ctypes.c_uint32),
            ("status", ctypes.c_uint32),
            ("session", ctypes.c_uint32),
            ("restartable", ctypes.c_int32),
        ]

    manager = ctypes.WinDLL("Rstrtmgr.dll", winmode=0x0800)  # LOAD_LIBRARY_SEARCH_SYSTEM32
    number = ctypes.c_uint32
    pointer = ctypes.POINTER(number)
    manager.RmStartSession.argtypes = [pointer, number, ctypes.c_wchar_p]
    manager.RmRegisterResources.argtypes = [number, number, ctypes.POINTER(ctypes.c_wchar_p), number, ctypes.c_void_p, number, ctypes.c_void_p]
    manager.RmGetList.argtypes = [number, pointer, pointer, ctypes.POINTER(ProcessInfo), pointer]
    manager.RmEndSession.argtypes = [number]
    handle = number()
    if manager.RmStartSession(ctypes.byref(handle), 0, ctypes.create_unicode_buffer(33)):
        return None
    try:
        names = (ctypes.c_wchar_p * 1)(str(path))
        if manager.RmRegisterResources(handle, 1, names, 0, None, 0, None):
            return None
        users = (ProcessInfo * 16)()
        needed, count, reason = number(), number(len(users)), number()
        if manager.RmGetList(handle, ctypes.byref(needed), ctypes.byref(count), users, ctypes.byref(reason)):
            return None
        return tuple(sorted({user.pid for user in users[:count.value] if user.pid}))
    finally:
        manager.RmEndSession(handle)


class _SharingWait:
    def __init__(self, path: Path | None) -> None:
        self.started = time.monotonic_ns()
        self.file = "other"
        self.users = "unavailable"
        if path is None or path.name not in {"activation.log", "create-project.log", "create-project-retry.log", "EditMode.log", "PlayMode.log"}:
            return
        self.file = path.name
        if sys.platform == "win32" and path.is_absolute():
            # Keep the retry loop independent of the optional Windows lookup.
            self.users = "pending"
            try:
                Thread(target=self._observe, args=(path,), daemon=True).start()
            except (OSError, RuntimeError):
                self.users = "unavailable"

    def _observe(self, path: Path) -> None:
        try:
            users = _file_users(path)
            if users is not None:
                self.users = ",".join(str(pid) for pid in users) or "none"
                return
        except Exception:
            # This optional diagnostic must never expose a path or replace the workspace error.
            pass
        self.users = "unavailable"

    def report(self, operation: str, retries: int, outcome: str) -> None:
        elapsed = (time.monotonic_ns() - self.started) // 1_000_000
        print(f"Windows sharing retry operation={operation} first_file={self.file} retries={retries} "
              f"elapsed_ms={elapsed} outcome={outcome} candidate_pids={self.users}", file=sys.stderr, flush=True)


def retry_sharing_violation(operation: Callable[[], T], *, log: Path | None = None) -> T:
    wait: _SharingWait | None = None
    retries = 0
    outcome = "interrupted"
    try:
        while True:
            try:
                result = operation()
            except OSError as exc:
                if getattr(exc, "winerror", None) != ERROR_SHARING_VIOLATION:
                    raise
                if retries == MAX_SHARING_RETRIES:
                    outcome = "exhausted"
                    raise
                if wait is None:
                    path = log
                    if path is None and isinstance(exc.filename, str):
                        path = Path(exc.filename)
                    wait = _SharingWait(path)
                    print("Waiting for Windows to release a Unity workspace file.", file=sys.stderr, flush=True)
                retries += 1
                time.sleep(SHARING_RETRY_DELAY)
            else:
                outcome = "recovered"
                return result
    finally:
        if wait is not None:
            wait.report("read" if log is not None else "cleanup", retries, outcome)


def read_editor_text(path: Path) -> str | None:
    try:
        return retry_sharing_violation(lambda: path.read_text(encoding="utf-8-sig", errors="replace"), log=path)
    except FileNotFoundError:
        return None


@contextmanager
def temporary_workspace(*, prefix: str, directory: str | None) -> Generator[Path, None, None]:
    scratch = tempfile.TemporaryDirectory(prefix=prefix, dir=directory)
    try:
        yield Path(scratch.name)
    finally:
        retry_sharing_violation(scratch.cleanup)
