"""Capture Unity documentation, baseline and store frames or use a licensed CI artifact."""

import argparse
import os
from pathlib import Path
import re
import shutil
import subprocess
import uuid

from compose_store_shots import compose
from unity import media_frames as frames

ROOT = Path(__file__).resolve().parents[2]
DESTINATIONS = {
    "baseline": Path("Tests/Runtime/Capture/Publication~"),
    "docs": Path("Documentation~/images/captures"),
    "store": Path("Media~/store"),
}


def record(root: Path, selection: str, revision: str) -> Path:
    """Run the single media fixture in an active Unity bridge linked to this checkout."""
    directory = root / ".artifacts/media"
    directory.mkdir(parents=True, exist_ok=True)
    request = directory / "request"
    output = directory / revision
    with request.open("x", encoding="ascii") as stream:
        stream.write(f"{selection}\n{revision}\n")
    try:
        if output.exists():
            output.rename(directory / f"{revision}-{uuid.uuid4().hex}")
        subprocess.run(["node", "tooling~/scripts/mcp/unity-mcp.mjs", "tests", "--mode", "playmode",
                        "--filter", "TerminalMediaCaptureTests"], cwd=root, check=True)
    finally:
        request.unlink(missing_ok=True)
    return output


def _stage_frames(source: Path, stage: Path, selection: str, revision: str) -> int:
    count = 0
    for path, data in frames.verified_frames(source, selection, revision):
        kind, *location = path.relative_to(source).parts
        relative = DESTINATIONS[kind].joinpath(*location)
        dest = stage / relative
        dest.parent.mkdir(parents=True, exist_ok=True)
        if kind == "store":
            final = compose(path, data)
            frames.pixels(final, (2400, 1600))
            dest.write_bytes(final)
            dest = dest.parent / "raw" / path.name
            dest.parent.mkdir(exist_ok=True)
        dest.write_bytes(data)
        count += 1
    return count


def _restore(changes: list[tuple[Path, Path | None]]) -> list[str]:
    failures = []
    for target, backup in reversed(changes):
        try:
            if backup is None:
                target.unlink(missing_ok=True)
            else:
                backup.replace(target)
        except OSError as error:
            failures.append(f"{target} ({error})")
    return failures


def publish(source: Path, root: Path, selection: str, revision: str) -> int:
    """Reserve one output tree through staging, replacement and any recovery."""
    state = root / ".artifacts"
    if state.is_symlink() or state.resolve() != root.resolve() / state.name:
        raise ValueError(f"Unexpected capture state directory {state}")
    stage = state / "capture-publish"
    prior = stage / ".prior"
    try:
        # Exclusive creation keeps other writers out. A crash leaves the backups intact.
        stage.mkdir(parents=True)
    except FileExistsError as error:
        raise FileExistsError(
            f"Capture publication is active or was interrupted. Check {stage} before retrying."
        ) from error

    changes: list[tuple[Path, Path | None]] = []
    try:
        count = _stage_frames(source, stage, selection, revision)
        for item in sorted(stage.rglob("*.png")):
            relative = item.relative_to(stage)
            target = root / relative
            if target.is_symlink() or target.resolve() != root.resolve() / relative:
                raise ValueError(f"Unexpected capture destination {target}")
            target.parent.mkdir(parents=True, exist_ok=True)
            backup = None
            if target.exists():
                backup = prior / relative
                backup.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(target, backup)
            item.replace(target)
            changes.append((target, backup))
    except BaseException as error:
        failures = _restore(changes)
        if failures:
            detail = ", ".join(failures)
            raise OSError(f"{error}. Could not restore {detail}. Check backups in {prior}.") from error
        try:
            shutil.rmtree(stage)
        except OSError as cleanup:
            raise OSError(f"{error}. Could not remove {stage} ({cleanup}).") from error
        raise
    shutil.rmtree(stage)
    return count


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--set", required=True, choices=frames.SETS, dest="selection")
    parser.add_argument("--source", type=Path, help="Use the media directory from an existing CI artifact")
    parser.add_argument("--revision", help="Require this full commit SHA for a CI artifact (default HEAD)")
    parser.add_argument("--output", type=Path, help="Stage the output tree outside the checkout")
    args = parser.parse_args(argv)
    if args.revision and not args.source:
        parser.error("--revision requires --source")
    revision = args.revision or subprocess.check_output(
        ["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    if not re.fullmatch("[0-9a-f]{40}", revision):
        parser.error("Expected a full commit SHA")
    base = Path(os.environ.get("INIT_CWD", Path.cwd()))
    root = (base / args.output).resolve() if args.output else ROOT
    try:
        source = (base / args.source).resolve() if args.source else record(ROOT, args.selection, revision)
        root.mkdir(parents=True, exist_ok=True)
        count = publish(source, root, args.selection, revision)
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Capture failed: {error}\n")
    print(f"Wrote {count} verified frames ({args.selection}) from {revision} to {root}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
