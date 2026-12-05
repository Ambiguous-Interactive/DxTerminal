"""Repair cache mounts before the devcontainer lifecycle writes to them."""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
from pathlib import Path

CACHE_HOME = Path("/home/vscode")
HOME_MOUNTS = (".nuget", ".dotnet/tools", ".local/share/powershell", ".cache/pip", ".npm")
WORKSPACE_MOUNT = "tooling~/node_modules"


def cache_mounts(workspace: Path) -> tuple[Path, ...]:
    return (*(CACHE_HOME / path for path in HOME_MOUNTS), workspace / WORKSPACE_MOUNT)


def probe_write(directory: Path) -> None:
    with tempfile.NamedTemporaryFile(prefix=".dxt-write-probe-", dir=directory):
        pass


def repair_cache_permissions(checkout: Path) -> bool:
    """Repair managed paths and check writes as the lifecycle user."""
    configured_workspace = os.environ.get("WORKSPACE_FOLDER")
    workspace = Path(configured_workspace).absolute() if configured_workspace else checkout
    home = Path.home()
    uid, gid = str(os.getuid()), str(os.getgid())
    owner = f"{uid}:{gid}"
    sudo = ["sudo", "-n"]

    # Keep the recursive walk inside each managed cache or npm's global prefix.
    for target in (*cache_mounts(workspace), home / ".local"):
        try:
            if not target.is_dir():
                subprocess.run([*sudo, "install", "-d", "-o", uid, "-g", gid, str(target)], check=True)
            subprocess.run(
                [*sudo, "find", str(target), "-xdev", "!", "-uid", uid, "-exec", "chown", "-h", owner, "{}", "+"],
                check=True,
            )
            probe_write(target)
        except (OSError, subprocess.CalledProcessError) as error:
            print(f"[cache] Could not repair {target}: {error}", file=sys.stderr)
            return False

    for target in (home / ".npmrc", workspace / "tooling~/package-lock.json", workspace / "package.json"):
        if target.is_file() and not os.access(target, os.W_OK):
            # The host mount can allow writes even when it rejects chown.
            try:
                subprocess.run([*sudo, "chown", "-h", owner, str(target)])
            except OSError:
                pass
            if not os.access(target, os.W_OK):
                print(f"[cache] {target} is not writable. Fix its host permissions.", file=sys.stderr)
                return False

    try:
        probe_write(workspace)
    except OSError as error:
        print(f"[cache] Could not write to {workspace}: {error}", file=sys.stderr)
        return False
    return True
