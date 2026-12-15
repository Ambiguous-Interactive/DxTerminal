"""Exercise contention in one private directory on a hosted Windows worker."""
from __future__ import annotations

import contextlib
import hashlib
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from unity import runner_workspace
import capture_media as command


# Open only the fresh log provided by this trial. Hold until the observer returns.
HOLDER = """
import ctypes as c, sys
from ctypes import wintypes as w
api = c.WinDLL('kernel32', use_last_error=True)
acquire = api.CreateFileW
acquire.argtypes = (w.LPCWSTR, w.DWORD, w.DWORD, c.c_void_p, w.DWORD, w.DWORD, w.HANDLE)
acquire.restype = w.HANDLE
api.CloseHandle.argtypes = (w.HANDLE,)
handle = acquire(sys.argv[1], 0x80000000, 0, None, 3, 0, None)
if handle == w.HANDLE(-1).value:
    raise c.WinError(c.get_last_error())
try:
    print("ready", flush=True)
    assert input() == "close"
finally:
    assert api.CloseHandle(handle)
"""


def held_log(folder: Path, cleanup: bool) -> None:
    log = folder / ("activation.log" if cleanup else "create-project.log")
    log.write_bytes(b"private text")
    lookup = runner_workspace._SharingWait._observe
    observed = threading.Event()
    diagnostic = io.StringIO()
    turns = []

    def observe(wait: runner_workspace._SharingWait, file: Path) -> None:
        try:
            lookup(wait, file)
        finally:
            observed.set()

    with subprocess.Popen([sys.executable, "-IS", "-c", HOLDER, str(log)], stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, text=True) as child:
        try:
            assert child.stdout is not None and child.stdout.readline().strip() == "ready"
            assert child.pid in (runner_workspace._file_users(log) or ())

            def release(delay: float) -> None:
                assert delay == 0.5 and not turns
                turns.append(delay)
                assert observed.wait(20)
                assert child.stdin is not None
                child.stdin.write("close\n")
                child.stdin.flush()
                assert child.wait(timeout=15) == 0

            with (patch.object(runner_workspace._SharingWait, "_observe", observe),
                  patch.object(runner_workspace.time, "sleep", release), contextlib.redirect_stderr(diagnostic)):
                if cleanup:
                    runner_workspace.retry_sharing_violation(log.unlink)
                    assert not log.exists()
                else:
                    assert runner_workspace.read_editor_text(log) == "private text"
                    log.unlink()
        finally:
            if child.poll() is None:
                child.kill()
                child.wait(timeout=5)
    msg = diagnostic.getvalue()
    assert "private text" not in msg and str(folder) not in msg
    assert len(turns) == 1 and msg.count("outcome=recovered") == 1
    assert f"first_file={log.name} retries=1" in msg
    users = msg.split("candidate_pids=")[1].strip().split(",")
    assert str(child.pid) in users
    print(log.name, "real sharing error, holder identified, recovered after release, output private", flush=True)


def inspect(media: Path, folder: Path) -> None:
    revision = "9e908fe1fdeb34cb835f2c18a6e47f9d2e1d5ff4"
    accepted = sorted(command.frames.verified_frames(media, "docs", revision))
    assert len(accepted) == 33
    ref = {path.relative_to(media / "docs").as_posix(): hashlib.sha256(data).hexdigest() for path, data in accepted}
    assert hashlib.sha256(json.dumps(ref, sort_keys=True).encode()).hexdigest() == "2492b88ef2834486f99da074ec24bb48dc0f248a8025a3bd25921d215e9b492e"
    state = folder / ".artifacts/capture-publish"
    base = folder / command.DESTINATIONS["docs"]
    expected = {base / path.relative_to(media / "docs"): data for path, data in accepted}
    first, second, *rest = list(expected)
    last = rest[-1]
    for path in (first, second, last):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(path.name.encode())
    replace = Path.replace
    seen = []

    def save(path: Path, target: Path) -> Path:
        try:
            final = replace(path, target)
        except PermissionError as error:
            assert error.winerror in (5, 32)
            seen.append((target, error.winerror))
            raise
        if target == second:
            opened.enter_context(second.open("rb"))
            contender = subprocess.run(
                [sys.executable, str(Path(command.__file__)), "--set", "docs", "--revision", revision, "--source", str(media), "--output", str(folder)],
                timeout=30, capture_output=True, text=True,
            )
            assert contender.returncode == 1 and "Capture publication is active" in contender.stderr
        return final

    with contextlib.ExitStack() as opened, patch.object(Path, "replace", save):
        opened.enter_context(last.open("rb"))
        try:
            command.publish(media, folder, "docs", revision)
        except OSError as error:
            assert isinstance(error.__cause__, PermissionError)
            assert str(state / ".prior") in str(error) and str(second) in str(error)
            assert error.__cause__.filename2 == str(last)
            assert str(error).startswith(str(error.__cause__) + ". Could not restore ")
        else:
            raise AssertionError("Expected a real file error")
    assert [target for target, code in seen] == [last, second]
    assert first.read_bytes() == first.name.encode() and last.read_bytes() == last.name.encode()
    assert second.read_bytes() == expected[second]
    original = state / ".prior" / second.relative_to(folder)
    assert original.read_bytes() == second.name.encode()
    assert set(path for path in base.rglob("*") if path.is_file()) == {first, second, last}
    try:
        command.publish(media, folder, "docs", revision)
    except FileExistsError:
        assert original.read_bytes() == second.name.encode()
    else:
        raise AssertionError("Occupied output")
    original.replace(second)
    state.rename(folder.parent / "recovery")
    assert second.read_bytes() == second.name.encode()
    assert command.publish(media, folder, "docs", revision) == 33
    assert {path: path.read_bytes() for path in base.rglob("*") if path.is_file()} == expected
    assert not state.exists()
    print("Real write and rollback errors", [code for _, code in seen], "backup recovered, 33 exact files after retry", flush=True)


def main() -> None:
    if os.name != "nt" or os.environ["RUNNER_ENVIRONMENT"] != "github-hosted" or not __debug__:
        raise ValueError("Hosted Windows with checks enabled required")
    with tempfile.TemporaryDirectory() as directory:
        folder = Path(directory)
        for cleanup in (False, True):
            held_log(folder, cleanup)
        inspect(Path(os.environ["RUNNER_TEMP"]) / "published/media", folder / "review images")


if __name__ == "__main__":
    main()
