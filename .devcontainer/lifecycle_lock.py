"""Bounded file locks shared by the devcontainer lifecycle hooks."""
from __future__ import annotations

import errno
import os
from pathlib import Path
import time
from typing import BinaryIO

try:
    import fcntl
except ImportError:  # pragma: no cover - the lifecycle runs on Linux
    fcntl = None  # type: ignore[assignment]


def tmp_dir() -> Path:
    return Path(os.environ.get("TMPDIR") or "/tmp")


def acquire_lock(path: Path, wait: float) -> BinaryIO | None:
    """Return the handle that owns the lock, or None on failure."""
    try:
        handle = path.open("a+b")
    except OSError:
        return None
    if fcntl is None:
        return handle

    deadline = time.monotonic() + wait
    try:
        while True:
            try:
                fcntl.flock(handle.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
                return handle
            except OSError as error:
                if error.errno not in (errno.EACCES, errno.EAGAIN):
                    break
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                break
            time.sleep(min(0.2, remaining))
    except BaseException:
        handle.close()
        raise
    handle.close()
    return None
