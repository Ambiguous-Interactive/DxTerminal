"""Content keys and successful-result storage for local preflight."""

from __future__ import annotations

import hashlib
import json
import os
import platform
import stat
import subprocess
import sys
import tempfile
from dataclasses import dataclass
from functools import cached_property
from pathlib import Path
from typing import Protocol

REPO_ROOT = Path(__file__).resolve().parents[2]
CACHE_DIRECTORY = REPO_ROOT / "tooling~/scripts/.preflight-cache"
CACHE_VERSION = 8
CONTENT_LIMIT = 1024 * 1024
PYTHON_COMMAND = "python" if os.name == "nt" else "python3"
NPM_COMMAND = "npm.cmd" if os.name == "nt" else "npm"
SINGLE_PATH_ENV = frozenset("""
DOCS_CATALOG DOCS_GUIDES_DIR DOCS_SAMPLES_DIR DOCS_BASELINES_DIR DOCS_API_DIR
NPM_CONFIG_USERCONFIG NPM_CONFIG_GLOBALCONFIG BASH_ENV
""".split())
LIST_PATH_ENV = frozenset("""
COMPARISON_DIRECTION_ROOTS NESTED_TYPE_PLACEMENT_ROOTS MULTILINE_COMMENT_ROOTS
LINQ_PRODUCTION_ROOTS STRING_EQUALITY_ROOTS OUT_PARAM_DISCIPLINE_ROOTS UNITY_NULL_ROOTS THEME_TOKEN_ROOTS
""".split())
RUNTIME_ENV = frozenset("""
PATH PATHEXT SHELL COMSPEC NODE_OPTIONS NODE_PATH TAR_OPTIONS GZIP TMPDIR TEMP TMP HOME
USERPROFILE DOTNET_ROOT DOTNET_ROOT_X64 DOTNET_CLI_HOME DOTNET_MULTILEVEL_LOOKUP NUGET_PACKAGES
NPM_CONFIG_USERCONFIG NPM_CONFIG_GLOBALCONFIG GIT_CONFIG_GLOBAL GIT_CONFIG_SYSTEM GIT_CONFIG_NOSYSTEM
GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE GIT_OBJECT_DIRECTORY GIT_COMMON_DIR GIT_CEILING_DIRECTORIES
""".split())


class Digest(Protocol):
    def update(self, data: bytes, /) -> None: ...


@dataclass(frozen=True)
class Check:
    name: str
    command: str
    cwd: str | None = None
    cache: bool = True
    start_before_cache: bool = False
    paths: tuple[str, ...] = ()
    excludes: tuple[str, ...] = ()
    environment: tuple[str, ...] = ()
    runtimes: tuple[str, ...] = ()
    inputs: tuple[str, ...] = ()
    tracked_paths: tuple[str, ...] = ()
    runtime_environment: bool = False


@dataclass(frozen=True)
class GitStatus:
    changed: tuple[str, ...]
    dirty_paths: frozenset[str]


@dataclass(frozen=True)
class GitListings:
    tracked: dict[str, bytes]
    status: bytes
    state: GitStatus
    eol: bytes


def parse_status_records(output: bytes) -> GitStatus:
    records = iter(output.split(b"\0"))
    changed: list[str] = []
    dirty: set[str] = set()
    for record in records:
        if len(record) < 4 or record[2:3] != b" ":
            continue
        index, worktree = record[:1], record[1:2]
        name = os.fsdecode(record[3:])
        if index != b" " or worktree != b" ":
            changed.append(name)
        if (index != b" " or worktree != b" ") and index != b"?":
            dirty.add(name)
        if index in (b"R", b"C"):
            next(records, None)
    return GitStatus(tuple(changed), frozenset(dirty))


def digest_text(value: str | bytes) -> str:
    return hashlib.sha256(value if isinstance(value, bytes) else os.fsencode(value)).hexdigest()


def state_bytes(info: os.stat_result) -> bytes:
    return f"{info.st_mode}\0{info.st_size}\0{info.st_mtime_ns}\0{info.st_ctime_ns}\0{info.st_ino}\0".encode("ascii")


def stat_or_bytes(path: Path, info: os.stat_result) -> bytes:
    if stat.S_ISREG(info.st_mode) and info.st_size <= CONTENT_LIMIT:
        return path.read_bytes()
    return state_bytes(info)


def contains(path: str, root: str) -> bool:
    return path == root or path.startswith(root + "/")


def excluded(relative: str, roots: tuple[str, ...]) -> bool:
    return any(contains(relative, root) for root in roots)


def cacheable(check: Check) -> bool:
    opaque_node = check.runtime_environment and (os.environ.get("NODE_OPTIONS") or os.environ.get("NODE_PATH"))
    return check.cache and not opaque_node


class CacheContext:
    """Memoize stable identities for one preflight invocation."""

    def __init__(self, root: Path = REPO_ROOT) -> None:
        self.root = root
        self._paths: dict[tuple[str, tuple[str, ...]], str] = {}
        self._listings: dict[tuple[str, ...], str] = {}
        self._tools: dict[str, tuple[str, ...]] = {}
        self._inputs: dict[str, str] = {}

    def git(self, *args: str) -> bytes:
        return subprocess.check_output(["git", *args], cwd=self.root, stderr=subprocess.DEVNULL, timeout=30)

    @cached_property
    def listings(self) -> GitListings | None:
        try:
            index = self.git("ls-files", "-s", "-z")
            status = self.git("status", "--porcelain=v1", "-z", "--untracked-files=all")
        except (OSError, subprocess.SubprocessError):
            return None
        tracked: dict[str, bytes] = {}
        for record in index.split(b"\0"):
            meta, tab, relative = record.partition(b"\t")
            if tab:
                mode, blob, _ = meta.split()
                tracked[os.fsdecode(relative)] = mode + b" " + blob
        settings: list[bytes] = []
        for name in ("core.autocrlf", "core.eol"):
            try:
                settings.append(self.git("config", "--get", name).strip())
            except subprocess.CalledProcessError as error:
                if error.returncode != 1:
                    raise
                settings.append(b"<unset>")
        return GitListings(tracked, status, parse_status_records(status), b"\0".join(settings))

    def relative(self, path: Path) -> str:
        try:
            return path.relative_to(self.root).as_posix()
        except ValueError:
            return ""

    def flagged(self, name: str) -> bytes:
        path = self.root / name
        try:
            info = path.lstat()
            if stat.S_ISLNK(info.st_mode):
                hashed = hashlib.sha256()
                self.walk(path, name, hashed, set(), ())
                return hashed.digest()
            mode = str(info.st_mode).encode("ascii")
            return mode + b"\0" + stat_or_bytes(path, info)
        except FileNotFoundError:
            return b"missing"

    def path_from_listing(self, path: Path, excludes: tuple[str, ...]) -> str | None:
        listing = self.listings
        relative = self.relative(path)
        if listing is None or not relative or relative == ".":
            return None
        names = [name for name in listing.tracked if contains(name, relative) and not excluded(name, excludes)]
        untracked = [
            name for name in listing.state.changed
            if name not in listing.tracked and contains(name, relative) and not excluded(name, excludes)
        ]
        if not names and not untracked:
            return None
        hashed = hashlib.sha256()
        for name in sorted(names):
            hashed.update(os.fsencode(name) + b"\0")
            if listing.tracked[name].startswith(b"120000 "):
                self.walk(self.root / name, name, hashed, set(), excludes)
            elif name in listing.state.dirty_paths:
                hashed.update(hashlib.sha256(self.flagged(name)).digest())
            else:
                hashed.update(b"git\0" + listing.tracked[name] + b"\0" + listing.eol + b"\0")
        for name in sorted(untracked):
            hashed.update(os.fsencode(name) + b"\0")
            hashed.update(hashlib.sha256(self.flagged(name)).digest())
        return hashed.hexdigest()

    def walk(self, path: Path, label: str, hashed: Digest, seen: set[tuple[int, int]], excludes: tuple[str, ...]) -> None:
        hashed.update(os.fsencode(label) + b"\0")
        try:
            info = path.lstat()
        except FileNotFoundError:
            hashed.update(b"missing\0")
            return
        if stat.S_ISLNK(info.st_mode):
            hashed.update(b"symlink\0" + os.fsencode(os.readlink(path)) + b"\0")
            try:
                info = path.stat()
            except FileNotFoundError:
                hashed.update(b"broken\0")
                return
        if stat.S_ISREG(info.st_mode):
            hashed.update(stat_or_bytes(path, info))
            return
        if not stat.S_ISDIR(info.st_mode):
            hashed.update(state_bytes(info))
            return
        identity = (info.st_dev, info.st_ino)
        if identity in seen:
            hashed.update(b"cycle\0")
            return
        seen.add(identity)
        for child in sorted(path.iterdir(), key=lambda item: item.name):
            if excluded(self.relative(child), excludes):
                continue
            self.walk(child, f"{label}/{child.name}", hashed, seen, excludes)

    def path_state(self, entries: tuple[str, ...], excludes: tuple[str, ...] = ()) -> str:
        if entries == ("",):
            return "empty"
        combined = hashlib.sha256()
        for entry in entries:
            key = (entry, excludes)
            if key not in self._paths:
                path = Path(os.path.abspath(self.root / entry))
                state = self.path_from_listing(path, excludes)
                if state is None:
                    walked = hashlib.sha256()
                    self.walk(path, entry, walked, set(), excludes)
                    state = walked.hexdigest()
                self._paths[key] = state
            combined.update(os.fsencode(entry) + b"\0" + self._paths[key].encode("ascii"))
        return combined.hexdigest()

    @cached_property
    def repository_snapshot(self) -> str:
        listing = self.listings
        if listing is None:
            raise ValueError("git is unavailable; cannot key repository state")
        hashed = hashlib.sha256(listing.status)
        for name, blob in listing.tracked.items():
            hashed.update(os.fsencode(name) + b"\0" + blob + b"\0" + listing.eol + b"\0")
        for name in listing.state.changed:
            hashed.update(os.fsencode(name) + b"\0")
            hashed.update(hashlib.sha256(self.flagged(name)).digest())
        return hashed.hexdigest()

    def tracked_listing(self, specs: tuple[str, ...]) -> str:
        if not specs:
            raise ValueError("cacheTrackedPaths needs at least one git pathspec")
        if specs not in self._listings:
            listing = self.git("ls-files", "-s", "-z", "--", *specs)
            status = self.git("status", "--porcelain=v1", "-z", "--untracked-files=no", "--", *specs)
            hashed = hashlib.sha256(listing + status)
            for name in sorted(parse_status_records(status).dirty_paths):
                hashed.update(os.fsencode(name) + b"\0")
                hashed.update(hashlib.sha256(self.flagged(name)).digest())
            self._listings[specs] = hashed.hexdigest()
        return self._listings[specs]

    def resolve_executable(self, name: str, directory: Path | None = None) -> Path | None:
        working = directory or self.root
        if any(separator in name for separator in ("/", "\\")):
            candidates = (working / name,)
        else:
            extensions = (os.environ.get("PATHEXT", ".COM;.EXE;.BAT;.CMD").split(os.pathsep)
                          if os.name == "nt" and not Path(name).suffix else [""])
            directories = [working] if os.name == "nt" else []
            directories.extend(working / item for item in os.environ.get("PATH", "").split(os.pathsep))
            candidates = tuple(directory / (name + extension) for directory in directories for extension in extensions)
        return next((item for item in candidates if item.is_file() and os.access(item, os.X_OK)), None)

    def executable_state(self, name: str, directory: Path | None = None) -> str:
        resolved = self.resolve_executable(name, directory)
        return "missing" if resolved is None else self.path_state((str(resolved),))

    def command_output(self, command: str, *args: str) -> bytes:
        executable = self.resolve_executable(command)
        if executable is None:
            return b"unavailable"
        try:
            return subprocess.check_output(
                [str(executable), *args], cwd=self.root, stderr=subprocess.DEVNULL, timeout=15,
            ).strip()
        except (OSError, subprocess.SubprocessError):
            return b"unavailable"

    def npm_executable_state(self, command: str = NPM_COMMAND) -> str:
        candidate = self.resolve_executable(command)
        if candidate is None:
            return "missing"
        for root in list(candidate.resolve().parents)[:6]:
            try:
                manifest: object = json.loads((root / "package.json").read_bytes())
            except (ValueError, OSError):
                continue
            if isinstance(manifest, dict) and manifest.get("name") == "npm":
                return self.path_state(tuple(map(str, (candidate, root))))
        return self.path_state(tuple(map(str, (candidate, candidate.parent / "node_modules/npm"))))

    def dependency_state(self, modules: Path | None = None, baked: Path = Path("/opt/dxt-mcp")) -> str:
        return self.path_state(tuple(map(str, (modules or self.root / "tooling~/node_modules", baked))))

    def dotnet_tool_state(self, name: str) -> str:
        try:
            manifest = json.loads((self.root / ".config/dotnet-tools.json").read_bytes())
            version = manifest["tools"][name]["version"]
        except (ValueError, OSError, KeyError, TypeError):
            return "missing"
        if not isinstance(version, str) or not version:
            raise ValueError(f"invalid version for .NET tool {name}")
        cli_home = Path(os.environ.get("DOTNET_CLI_HOME", Path.home()))
        nuget = Path(os.environ.get("NUGET_PACKAGES", cli_home / ".nuget/packages"))
        return self.path_state(tuple(map(str, (cli_home / ".dotnet/tools/.store" / name, nuget / name / version))))

    def config_state(self, name: str) -> str:
        home = Path.home()
        if name == "npm":
            paths = (
                self.root / ".npmrc", self.root / "tooling~/.npmrc",
                os.environ.get("NPM_CONFIG_USERCONFIG", home / ".npmrc"),
                os.environ.get("NPM_CONFIG_GLOBALCONFIG", home / ".config/npm/npmrc"),
            )
            output = self.command_output(NPM_COMMAND, "--prefix", "tooling~", "config", "list", "--json")
        else:
            paths = (
                os.environ.get("GIT_CONFIG_GLOBAL", home / ".gitconfig"),
                os.environ.get("GIT_CONFIG_SYSTEM", home / ".config/git/config"),
                home / ".config/git/ignore",
            )
            output = self.command_output("git", "config", "--includes", "--list", "--show-origin")
        return digest_text(self.path_state(tuple(map(str, paths))) + digest_text(output))

    def runtime_state(self, name: str, directory: Path) -> tuple[str, ...]:
        command = {"python": PYTHON_COMMAND, "npm": NPM_COMMAND,
                   "shell": os.environ.get("ComSpec", "cmd.exe") if os.name == "nt" else "/bin/sh"}.get(name, name)
        key = f"{name}\0{directory}"
        if key not in self._tools:
            root_state = self.npm_executable_state(command) if name == "npm" else self.executable_state(command)
            child_state = self.executable_state(command, directory) if directory != self.root else root_state
            version = b"" if name in ("shell", "bash") else self.command_output(command, "--version")
            self._tools[key] = (root_state, child_state, digest_text(version))
        return self._tools[key]

    def input_state(self, name: str) -> str:
        if name not in self._inputs:
            if name == "dependencies":
                state = self.dependency_state()
            elif name == "docfx_tool":
                state = self.dotnet_tool_state("docfx")
            elif name == "docs_api":
                state = self.path_state(("tooling~/docs/obj/api",))
            elif name == "git_tracked":
                state = digest_text(self.git("ls-files", "-z"))
            elif name == "repository":
                state = self.repository_snapshot
            else:
                state = self.config_state(name.removesuffix("_config"))
            self._inputs[name] = state
        return self._inputs[name]

    def environment_state(self, check: Check) -> dict[str, str]:
        keys = set(check.environment)
        if check.runtime_environment:
            keys.update(RUNTIME_ENV)
            keys.update(key for key in os.environ if key.startswith(("NPM_CONFIG_", "DOTNET_", "MSBUILD", "NUGET_")))
        state: dict[str, str] = {}
        for key in keys:
            value = os.environ.get(key)
            if value is None:
                state[key] = "unset"
            elif key in SINGLE_PATH_ENV:
                state[key] = self.path_state((value,))
            elif key in LIST_PATH_ENV:
                state[key] = self.path_state(tuple(value.split(os.pathsep)))
            else:
                state[key] = digest_text(value)
        return state

    def key_for(self, check: Check) -> str:
        directory = self.root / check.cwd if check.cwd else self.root
        # Include the runtime that executes preflight and the child's command resolver.
        base_paths = ("tooling~/scripts/preflight.py", "tooling~/scripts/preflight_cache.py", "tooling~/scripts/preflight_checks.py")
        identity = (
            CACHE_VERSION, check.name, check.command, str(self.root.resolve()), str(directory), sys.version,
            platform.system(), platform.machine(), self.path_state((sys.executable,)), self.path_state(base_paths),
            tuple((name, self.runtime_state(name, directory)) for name in ("node", "shell", *check.runtimes)),
            tuple((name, self.input_state(name)) for name in check.inputs),
            self.environment_state(check), check.paths, check.excludes, self.path_state(check.paths, check.excludes),
            check.tracked_paths, self.tracked_listing(check.tracked_paths) if check.tracked_paths else None,
        )
        return digest_text(json.dumps(identity, sort_keys=True))


class ResultCache:
    def __init__(self, directory: Path = CACHE_DIRECTORY) -> None:
        self.directory = directory

    def entry(self, check: Check, key: str) -> Path:
        return self.directory / f"{digest_text(check.name)[:16]}-{digest_text(key)}.json"

    def safe_directory(self) -> bool:
        try:
            return stat.S_ISDIR(self.directory.lstat().st_mode)
        except OSError:
            return False

    def read(self, check: Check, key: str) -> bool:
        if os.environ.get("CI") or not cacheable(check) or not self.safe_directory():
            return False
        path = self.entry(check, key)
        try:
            before = path.lstat()
            if not stat.S_ISREG(before.st_mode):
                return False
            flags = os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_NONBLOCK", 0)
            with os.fdopen(os.open(path, flags), "rb") as stream:
                opened = os.fstat(stream.fileno())
                after = path.lstat()
                if not stat.S_ISREG(opened.st_mode) or not os.path.samestat(before, opened) or not os.path.samestat(after, opened):
                    return False
                data: object = json.load(stream)
            return isinstance(data, dict) and data.get("version") == CACHE_VERSION and data.get("key") == key and data.get("ok") is True
        except (OSError, ValueError):
            return False

    def write(self, check: Check, key: str) -> bool:
        if os.environ.get("CI") or not cacheable(check):
            return False
        temporary: Path | None = None
        try:
            self.directory.mkdir(parents=True, exist_ok=True)
            if not self.safe_directory():
                return False
            with tempfile.NamedTemporaryFile("w", dir=self.directory, encoding="utf-8", delete=False) as stream:
                temporary = Path(stream.name)
                json.dump({"version": CACHE_VERSION, "key": key, "ok": True}, stream)
            temporary.replace(self.entry(check, key))
            temporary = None
            return True
        except OSError:
            return False
        finally:
            if temporary is not None:
                try:
                    temporary.unlink(missing_ok=True)
                except OSError:
                    pass

    def clear(self, check: Check, key: str) -> None:
        if self.safe_directory():
            try:
                self.entry(check, key).unlink(missing_ok=True)
            except OSError:
                pass
