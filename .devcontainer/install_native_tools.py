"""Install checksum-verified native CLI archives during the devcontainer build."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import platform
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import zipfile
from collections.abc import Sequence
from pathlib import Path
from urllib.parse import urlsplit
from urllib.request import urlopen

ANTIGRAVITY_MANIFEST = "https://antigravity-cli-auto-updater-974169037036.us-central1.run.app/manifests"
POWERSHELL_VERSION = "7.7.0"
POWERSHELL_ARCHIVES = {
    "amd64": ("x64", "c89d9c682d2c403dfe726f3df948e359675235a5bd6fab535776de69729ca0cb"),
    "arm64": ("arm64", "e59c89776eaa59790d44b3edd14277435225ab08b6e7603763101b89de83d935"),
}
DPRINT_VERSION = "0.66.2"
DPRINT_ARCHIVES = {
    "amd64": ("x86_64", "3d2156e7b1efb45405257d55913d5ab640179673b9b10a4cd08dfea0c9f576d1"),
    "arm64": ("aarch64", "72a5d3852aec6b0017f0cc67b10f397d104f312274dc26783bca501df77fb185"),
}
AGY = Path("/home/vscode/.local/bin/agy")
DPRINT = Path("/usr/local/bin/dprint")
POWERSHELL = Path("/opt/microsoft/powershell")


def architecture(requested: str) -> str:
    if not requested:
        machine = platform.machine()
        requested = {"x86_64": "amd64", "aarch64": "arm64"}.get(machine, machine)
    if requested not in POWERSHELL_ARCHIVES:
        raise ValueError(f"unsupported target architecture: {requested!r}")
    return requested


def is_https_url(value: object) -> bool:
    if not isinstance(value, str):
        return False
    url = urlsplit(value)
    return url.scheme == "https" and bool(url.hostname) and url.username is None and url.password is None


def download(url: str, path: Path, checksum: str, algorithm: str) -> None:
    if not is_https_url(url):
        raise ValueError("native archive URL must be HTTPS")
    with urlopen(url, timeout=60) as response, path.open("wb") as stream:
        if not is_https_url(response.geturl()):
            raise ValueError("native archive redirected to a non-HTTPS URL")
        shutil.copyfileobj(response, stream)
    with path.open("rb") as stream:
        actual = hashlib.file_digest(stream, algorithm).hexdigest()
    if actual != checksum.lower():
        raise ValueError(f"{algorithm} checksum mismatch for native archive")


def install_antigravity(arch: str, destination: Path = AGY, owner: str | None = "vscode") -> None:
    manifest_url = f"{ANTIGRAVITY_MANIFEST}/linux_{arch}.json"
    with urlopen(manifest_url, timeout=60) as response:
        if not is_https_url(response.geturl()):
            raise ValueError("Antigravity manifest redirected to a non-HTTPS URL")
        manifest: object = json.load(response)
    if not isinstance(manifest, dict):
        raise ValueError("Antigravity manifest must be an object")
    version, url, digest = (manifest.get(field) for field in ("version", "url", "sha512"))
    if not isinstance(version, str) or not version or not isinstance(url, str):
        raise ValueError("Antigravity manifest must specify a release version and URL")
    if not isinstance(digest, str) or not re.fullmatch(r"[a-fA-F0-9]{128}", digest):
        raise ValueError("Antigravity manifest must specify a SHA-512 digest")
    with tempfile.TemporaryDirectory(prefix="antigravity-") as work:
        archive = Path(work) / "antigravity.tar.gz"
        download(url, archive, digest, "sha512")
        with tarfile.open(archive, "r:gz") as package:
            try:
                binary = package.getmember("antigravity")
            except KeyError as error:
                raise ValueError("Antigravity archive must contain the antigravity binary") from error
            if not binary.isfile():
                raise ValueError("Antigravity archive member must be a regular file")
            source = package.extractfile(binary)
            assert source is not None
            destination.parent.mkdir(parents=True, exist_ok=True, mode=0o755)
            if owner is not None:
                shutil.chown(destination.parent, user=owner, group=owner)
            fd, name = tempfile.mkstemp(prefix=".agy-", dir=destination.parent)
            staged = Path(name)
            try:
                with source, os.fdopen(fd, "wb") as target:
                    shutil.copyfileobj(source, target)
                staged.chmod(0o755)
                if owner is not None:
                    shutil.chown(staged, user=owner, group=owner)
                staged.replace(destination)
            finally:
                staged.unlink(missing_ok=True)


def install_powershell(arch: str, destination: Path = POWERSHELL) -> None:
    target, checksum = POWERSHELL_ARCHIVES[arch]
    release = f"v{POWERSHELL_VERSION}/powershell-{POWERSHELL_VERSION}-linux-{target}.tar.gz"
    url = f"https://github.com/PowerShell/PowerShell/releases/download/{release}"
    with tempfile.TemporaryDirectory(prefix="powershell-") as work:
        archive = Path(work) / "pwsh.tar.gz"
        download(url, archive, checksum, "sha256")
        destination.mkdir(parents=True, exist_ok=True)
        subprocess.run(["tar", "-xzf", str(archive), "-C", str(destination)], check=True, timeout=120)
    binary = destination / "pwsh"
    binary.chmod(binary.stat().st_mode | 0o111)


def install_dprint(arch: str, destination: Path = DPRINT) -> None:
    target, checksum = DPRINT_ARCHIVES[arch]
    url = f"https://github.com/dprint/dprint/releases/download/{DPRINT_VERSION}/dprint-{target}-unknown-linux-gnu.zip"
    with tempfile.TemporaryDirectory(prefix="dprint-") as work:
        archive = Path(work) / "dprint.zip"
        download(url, archive, checksum, "sha256")
        with zipfile.ZipFile(archive) as package:
            try:
                binary = package.getinfo("dprint")
            except KeyError as error:
                raise ValueError("dprint archive must contain the dprint binary") from error
            if binary.is_dir():
                raise ValueError("dprint archive member must be a regular file")
            destination.parent.mkdir(parents=True, exist_ok=True)
            fd, name = tempfile.mkstemp(prefix=".dprint-", dir=destination.parent)
            staged = Path(name)
            try:
                with package.open(binary) as source, os.fdopen(fd, "wb") as stream:
                    shutil.copyfileobj(source, stream)
                staged.chmod(0o755)
                staged.replace(destination)
            finally:
                staged.unlink(missing_ok=True)


def main(argv: Sequence[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("tool", choices=("antigravity", "dprint", "powershell"))
    parser.add_argument("--arch", default=os.environ.get("TARGETARCH", ""))
    args = parser.parse_args(argv)
    try:
        target = architecture(args.arch)
        if args.tool == "antigravity":
            install_antigravity(target)
        elif args.tool == "dprint":
            install_dprint(target)
        else:
            install_powershell(target)
    except (OSError, ValueError, tarfile.TarError, zipfile.BadZipFile, subprocess.SubprocessError) as error:
        print(f"[native-tools] {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
