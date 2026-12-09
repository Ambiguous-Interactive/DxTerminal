"""Refresh the user-scoped agent CLIs so an offline launch keeps the image copy while an online launch tracks npm.

The npm-managed CLIs refresh from the registry. Antigravity CLI is a native
single binary with its own updater, so it refreshes through `agy update`
instead; a missing copy is an old image's warning, never a failure.

The baseline for "installed" is the user prefix's own copy, never a PATH
lookup: `opencode upgrade` updates the npm prefix that owns the running
binary, so letting the image's root-owned system copy on PATH stand in for a
missing user copy would send every self-update at `/usr/local` and fail.
"""
from __future__ import annotations

import argparse
import fcntl
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
from typing import BinaryIO

CODEX_PACKAGE = "@openai/codex@latest"
PACKAGES = (
    CODEX_PACKAGE,
    "@opencode/cli@latest",
    "@nanocollective/nanocoder@latest",
    "@anthropic-ai/claude-code@latest",
)
COMMANDS = ("codex", "opencode", "nanocoder", "claude")
KNOWN_VERSION_COMMANDS = frozenset((*COMMANDS, "opencode2", "agy"))
INSTALL_ALLOW_SCRIPTS = "@opencode/cli,@anthropic-ai/claude-code"
LOCK_NAME = "dxt-install-agent-clis.lock"
ANTIGRAVITY_COMMAND = "agy"
ANTIGRAVITY_UPDATE_TIMEOUT_SECONDS = 300
VERSION_PATTERN = re.compile(r"[0-9]+\.[0-9]+\.[0-9]+([-+][0-9A-Za-z.-]+)?")


def log(message: str) -> None:
    print(f"[agent-clis] {message}")


def warn(message: str) -> None:
    print(f"[agent-clis] WARN: {message}", file=sys.stderr)


def run(command: list[str], timeout: float | None = None) -> subprocess.CompletedProcess[str]:
    # A timed-out or unlaunchable command reads as a failed attempt, the way
    # the timeout(1) calls this port replaced did.
    try:
        # Non-UTF-8 bytes from a third-party CLI must not abort the refresh.
        return subprocess.run(command, capture_output=True, text=True, errors="replace",
                              timeout=timeout, check=False)
    except (OSError, subprocess.SubprocessError):
        return subprocess.CompletedProcess(command, 1, stdout="", stderr="")


def command_version(command_name: str, prefix: Path | None = None) -> str:
    if command_name not in KNOWN_VERSION_COMMANDS:
        return ""
    executable = command_name if prefix is None else str(prefix / "bin" / command_name)
    result = run([executable, "--version"], timeout=10)
    if result.returncode != 0:
        return ""
    match = VERSION_PATTERN.search(result.stdout)
    return match.group(0) if match else ""


def version_sort_key(version: str) -> tuple[int, ...]:
    # A non-numeric component reads as zero, mirroring the jq filter this port
    # replaced: "2.0.16-beta" sorts below "2.0.16". isascii keeps unicode
    # digits (isdigit accepts "1²") out of int().
    return tuple(int(part) if part.isascii() and part.isdigit() else 0
                 for part in version.split(".")[:3])


def resolve_latest_version(package_spec: str) -> str:
    # An empty range or a null answer must read as "no answer" so the caller
    # keeps the installed CLI instead of failing on the string "null".
    result = run(["npm", "view", package_spec, "version", "--json"], timeout=20)
    if result.returncode != 0:
        # npm writes its payload only on success; anything else reads as
        # "no answer" too.
        return ""
    try:
        payload = json.loads(result.stdout)
    except (ValueError, RecursionError):
        return ""
    if isinstance(payload, list):
        # jq 1.6 failed the whole answer when any entry was not a string; the
        # port salvages the valid strings instead.
        entries = [entry for entry in payload if isinstance(entry, str)]
    elif isinstance(payload, str):
        entries = [payload]
    else:
        return ""
    if not entries:
        return ""
    best = entries[0]
    # jq's max_by keeps the last of tied entries, so a prerelease string must
    # not shadow a later distinct value that collapses to the same key.
    for entry in entries[1:]:
        if version_sort_key(entry) >= version_sort_key(best):
            best = entry
    return "".join(best.split())


def npm_prefix() -> Path:
    configured = os.environ.get("NPM_CONFIG_PREFIX")
    return Path(configured) if configured else Path.home() / ".local"


def acquire_refresh_lock() -> BinaryIO | None:
    lock_path = Path(os.environ.get("TMPDIR") or "/tmp") / LOCK_NAME
    handle = lock_path.open("ab")
    try:
        fcntl.flock(handle.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
    except OSError:
        handle.close()
        return None
    return handle


def remove_legacy_package() -> None:
    if run(["npm", "list", "--global", "--depth=0", "opencode-ai"]).returncode != 0:
        return
    log("removing legacy opencode-ai package.")
    # A stale v1 package is not worth blocking the v2 refresh for.
    if run(["npm", "uninstall", "--global", "opencode-ai", "--silent", "--no-fund", "--no-audit"],
           timeout=300).returncode != 0:
        warn("failed to remove the legacy opencode-ai package.")


def install_package(package_spec: str, options: list[str]) -> bool:
    return run(
        ["npm", "install", "-g", package_spec, *options,
         f"--allow-scripts={INSTALL_ALLOW_SCRIPTS}", "--silent", "--no-fund", "--no-audit"],
        timeout=300,
    ).returncode == 0


def install_codex(version: str) -> bool:
    package = f"@openai/codex@{version}"
    with tempfile.TemporaryDirectory(prefix="dxt-codex-") as directory:
        stage = Path(directory)
        if not install_package(package, ["--prefix", directory, "--prefer-online"]):
            warn(f"{package} could not install in the staging prefix.")
            return False
        if command_version("codex", stage) != version:
            warn(f"{package} could not run in the staging prefix.")
            return False
        # Reuse the verified version and its native package from the npm cache.
        return install_package(package, ["--offline"])


def refresh_package(package_spec: str, command_name: str, prefix: Path) -> int:
    package_name = package_spec.rsplit("@", 1)[0]
    # Baseline on the user prefix's own copy so the image's system copy on
    # PATH cannot mask a missing or stale user copy. The PATH copy still
    # answers the registry-unavailable branch: an offline launch with no user
    # copy yet keeps the system copy instead of failing the refresh.
    installed = command_version(command_name, prefix)
    image_version = command_version(command_name)
    latest = resolve_latest_version(package_spec)
    if not latest:
        kept = installed or image_version
        if kept:
            log(f"registry unavailable; keeping {package_name}@{kept}.")
        else:
            warn(f"registry unavailable and {package_name} is not runnable.")
            return 1
        return 0
    if installed == latest:
        log(f"{package_name}@{installed} is current.")
        return 0
    if not VERSION_PATTERN.fullmatch(latest):
        warn(f"Registry returned an invalid version for {package_name}.")
        return 1
    current = installed or (f"image copy {image_version}" if image_version else "missing")
    log(f"installing {package_spec} (current: {current})...")
    for attempt in (1, 2, 3):
        installed_ok = install_codex(latest) if command_name == "codex" else install_package(package_spec, [])
        if installed_ok and command_version(command_name, prefix) == latest:
            log(f"{package_name}@{latest} is ready.")
            return 0
        warn(f"{package_name} install attempt {attempt}/3 failed.")
        time.sleep(attempt * 2)
    return 1


def refresh_antigravity() -> int:
    """Refresh the native CLI through the updater it ships.

    The baked copy lives in the user's prefix so this write is allowed; an
    update failure keeps the installed copy usable, and a missing copy means
    the image predates the bake. Neither changes the npm refresh verdict.
    """
    if shutil.which(ANTIGRAVITY_COMMAND) is None:
        warn(f"antigravity CLI ({ANTIGRAVITY_COMMAND}) is not installed; rebuild the image to bake it.")
        return 0
    installed = command_version(ANTIGRAVITY_COMMAND)
    result = run([ANTIGRAVITY_COMMAND, "update"], timeout=ANTIGRAVITY_UPDATE_TIMEOUT_SECONDS)
    current = command_version(ANTIGRAVITY_COMMAND)
    if result.returncode != 0:
        warn(f"antigravity CLI update failed; keeping {current or installed or 'the installed copy'}.")
        return 0
    if installed and current and installed != current:
        log(f"antigravity CLI updated {installed} -> {current}.")
    else:
        log(f"antigravity CLI {current or installed or 'is'} is current.")
    return 0


def verify_opencode() -> int:
    opencode_version = command_version("opencode")
    if not opencode_version or int(opencode_version.split(".", 1)[0]) < 2:
        warn(f"OpenCode v2 or later is required; found {opencode_version or 'missing'}.")
        return 1
    if shutil.which("opencode2") and command_version("opencode2") != opencode_version:
        warn(f"opencode2 does not match opencode {opencode_version}.")
        return 1
    return 0


def refresh_all(prefix: Path) -> int:
    remove_legacy_package()
    failures = sum(refresh_package(package_spec, command_name, prefix)
                   for package_spec, command_name in zip(PACKAGES, COMMANDS))
    refresh_antigravity()
    failures += verify_opencode()
    if failures:
        warn(f"{failures} agent CLI refresh(es) failed; see messages above.")
        return 1
    return 0


def main(codex_only: bool = False) -> int:
    if shutil.which("npm") is None:
        warn("npm is unavailable; keeping the image-provided agent CLIs.")
        return int(codex_only)
    prefix = npm_prefix()
    prefix.joinpath("bin").mkdir(parents=True, exist_ok=True)
    prefix.joinpath("lib").mkdir(parents=True, exist_ok=True)
    os.environ["PATH"] = f"{prefix / 'bin'}{os.pathsep}{os.environ.get('PATH', '')}"
    lock = acquire_refresh_lock()
    if lock is None:
        log("another agent CLI refresh is already running.")
        return 0
    try:
        if codex_only:
            return refresh_package(CODEX_PACKAGE, "codex", prefix)
        return refresh_all(prefix)
    finally:
        lock.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--codex-only", action="store_true", help="Install or refresh only Codex.")
    try:
        sys.exit(main(codex_only=parser.parse_args().codex_only))
    except KeyboardInterrupt:
        raise SystemExit(130)
    except OSError as error:
        print(f"[agent-clis] ERROR: {error}", file=sys.stderr)
        raise SystemExit(1)
