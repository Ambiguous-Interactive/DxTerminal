"""Run the local gates concurrently and cache successes by content."""

from __future__ import annotations

import os
import signal
import subprocess
import sys
import tempfile
import time
from collections.abc import Callable, Generator, Sequence
from concurrent.futures import Future, ThreadPoolExecutor, as_completed
from contextlib import contextmanager, suppress
from dataclasses import dataclass
from pathlib import Path
from threading import Event

from preflight_cache import CacheContext, Check, REPO_ROOT, ResultCache, cacheable
from preflight_checks import build_checks

TIMEOUT_SECONDS = 300.0
OUTPUT_TAIL_LINES = 40


@dataclass(frozen=True)
class Result:
    name: str
    command: str
    ok: bool
    seconds: float = 0.0
    tail: str = ""
    cached: bool = False


def output_tail(text: str, limit: int = OUTPUT_TAIL_LINES) -> str:
    lines = [line for line in text.splitlines() if line]
    prefix = f"... ({len(lines) - limit} earlier lines trimmed)\n" if len(lines) > limit else ""
    return prefix + "\n".join(lines[-limit:])


def kill_worker(child: subprocess.Popen[bytes]) -> None:
    if os.name == "nt":
        try:
            subprocess.run(["taskkill", "/T", "/F", "/PID", str(child.pid)], capture_output=True, timeout=10)
        except (OSError, subprocess.SubprocessError):
            pass
        if child.poll() is None:
            child.kill()
        return
    try:
        os.killpg(child.pid, signal.SIGKILL)
    except ProcessLookupError:
        pass


def wait_for_worker(child: subprocess.Popen[bytes], timeout: float, cancelled: Event | None) -> int | None:
    deadline = time.monotonic() + timeout
    while cancelled is None or not cancelled.is_set():
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            break
        try:
            return child.wait(timeout=remaining if cancelled is None else min(remaining, 0.25))
        except subprocess.TimeoutExpired:
            if cancelled is None:
                break
    return None


def run_one(
    check: Check, root: Path = REPO_ROOT, timeout: float = TIMEOUT_SECONDS, *, cancelled: Event | None = None,
) -> Result:
    started = time.monotonic()
    if cancelled is not None and cancelled.is_set():
        return Result(check.name, check.command, False, tail="[preflight] cancelled")
    directory = root / check.cwd if check.cwd else root
    output = b""
    diagnostic = ""
    ok = False
    try:
        # A detached descendant can keep stdout open after the gate's process group dies.
        with tempfile.TemporaryFile() as stream:
            child = subprocess.Popen(
                check.command, shell=True, cwd=directory, stdin=subprocess.DEVNULL,
                stdout=stream, stderr=subprocess.STDOUT, start_new_session=os.name != "nt",
            )
            code = wait_for_worker(child, timeout, cancelled)
            ok = code == 0
            if code is None:
                kill_worker(child)
                with suppress(subprocess.TimeoutExpired):
                    child.wait(timeout=2)
                diagnostic = ("\n[preflight] cancelled" if cancelled is not None and cancelled.is_set()
                              else f"\n[preflight] check exceeded {timeout:g}s; killed")
            elif code < 0 and os.name != "nt":
                diagnostic = f"\n[preflight] check terminated by signal {-code}"
            elif code != 0:
                diagnostic = f"\n[preflight] check exited with status {code}"
            stream.seek(0)
            output = stream.read(os.fstat(stream.fileno()).st_size)
    except (OSError, subprocess.SubprocessError) as error:
        diagnostic = f"\n[preflight] failed to run: {error}"
    return Result(check.name, check.command, ok, time.monotonic() - started,
                  output_tail(output.decode("utf-8", errors="replace") + diagnostic))


@contextmanager
def worker_pool(count: int) -> Generator[tuple[ThreadPoolExecutor, Event], None, None]:
    cancelled = Event()
    with ThreadPoolExecutor(max_workers=count) as pool:
        try:
            yield pool, cancelled
        except KeyboardInterrupt:
            cancelled.set()
            pool.shutdown(cancel_futures=True)
            raise


def parse_names(argv: Sequence[str], flag: str, known: Sequence[str]) -> set[str]:
    values = iter(argv)
    value = ""
    for item in values:
        if item == flag:
            argument = next(values, None)
            if argument is None or argument.startswith("--"):
                raise ValueError(f"{flag} requires a comma-separated name list")
            value = argument
        elif item.startswith(flag + "="):
            value = item[len(flag) + 1:]
    names = {name.strip() for name in value.split(",") if name.strip()}
    if "node-tests-csharp" in names and "package-export-real" in known:
        names = (names - {"node-tests-csharp"}) | {"package-export-real"}
    missing = names.difference(known)
    if missing:
        name = min(missing)
        raise ValueError(f"unknown {flag} name '{name}' (known: {', '.join(known)})")
    return names


def select(argv: Sequence[str], checks: Sequence[Check]) -> list[Check]:
    known = [check.name for check in checks]
    skipped = parse_names(argv, "--skip", known)
    only = parse_names(argv, "--only", known)
    if skipped and only:
        raise ValueError("--skip and --only are mutually exclusive")
    return [check for check in checks if (check.name in only if only else check.name not in skipped)]


def run_checks(
    checks: Sequence[Check], on_settled: Callable[[Result], None] | None = None,
) -> list[Result]:
    if not checks:
        return []
    with worker_pool(len(checks)) as (pool, cancelled):
        futures = [pool.submit(run_one, check, cancelled=cancelled) for check in checks]
        for future in as_completed(futures):
            result = future.result()
            if on_settled is not None:
                on_settled(result)
        return [future.result() for future in futures]


def cache_key(context: CacheContext, check: Check) -> str | None:
    if not cacheable(check):
        return None
    try:
        return context.key_for(check)
    except (OSError, ValueError, subprocess.SubprocessError):
        return None


def main(
    argv: Sequence[str], checks: Sequence[Check] | None = None,
    *, context: CacheContext | None = None, storage: ResultCache | None = None,
) -> int:
    selected = select(argv, build_checks() if checks is None else checks)
    if not selected:
        print("[preflight] no checks to run; refusing to scan nothing", file=sys.stderr)
        return 1
    use_cache = not os.environ.get("CI") and "--no-cache" not in argv
    started = time.monotonic()
    cached: list[Result] = []
    keys: dict[str, str] = {}
    cache = storage or ResultCache()
    source = context or CacheContext()
    early = [item for item in selected if use_cache and item.start_before_cache and not cacheable(item)]
    pending: list[Check] = []
    results: dict[str, Result] = {}
    futures: dict[Future[Result], Check] = {}

    try:
        with worker_pool(len(selected)) as (pool, cancelled):
            if early:
                print(f"[preflight] running {len(early)} checks while checking caches...", flush=True)
            futures.update((pool.submit(run_one, item, cancelled=cancelled), item) for item in early)
            for check in selected:
                if check in early:
                    continue
                key = cache_key(source, check) if use_cache else None
                if key is not None:
                    keys[check.name] = key
                if key is not None and cache.read(check, key):
                    cached.append(Result(check.name, check.command, True, cached=True))
                    print(f"[preflight] cached {check.name}", flush=True)
                else:
                    pending.append(check)
            additional = "additional " if early else ""
            print(f"[preflight] running {len(pending)} {additional}checks in parallel...", flush=True)
            futures.update((pool.submit(run_one, check, cancelled=cancelled), check) for check in pending)
            for future in as_completed(futures):
                check = futures[future]
                result = future.result()
                results[check.name] = result
                print(f"[preflight] {'ok  ' if result.ok else 'FAIL'} {result.name} ({result.seconds:.1f}s)", flush=True)
    except KeyboardInterrupt:
        print("[preflight] cancelled", file=sys.stderr)
        return 130

    if keys:
        # Observe inputs again after the checks finish, using a new snapshot.
        finished = CacheContext(source.root)
        for check in pending:
            key = keys.get(check.name)
            if results[check.name].ok and key is not None and cache_key(finished, check) == key:
                cache.write(check, key)

    failures = [results[check.name] for check in selected if check.name in results and not results[check.name].ok]
    for failure in failures:
        print(f"\n[preflight] --- {failure.name} failed: {failure.command} ---", file=sys.stderr)
        print(failure.tail, file=sys.stderr)
    passed = len(selected) - len(failures)
    print(f"[preflight] {passed}/{len(selected)} passed, {len(cached)} cached, wall {time.monotonic() - started:.1f}s")
    return int(bool(failures))


if __name__ == "__main__":
    try:
        status = main(sys.argv[1:])
    except ValueError as error:
        print(f"[preflight] {error}", file=sys.stderr)
        status = 1
    raise SystemExit(status)
