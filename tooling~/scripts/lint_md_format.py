"""Check or fix tracked Markdown with the repository's pinned Prettier."""

import os
from pathlib import Path
import subprocess
import sys


REPO_ROOT = Path(__file__).resolve().parents[2]
PRETTIER_BIN = REPO_ROOT / "tooling~" / "node_modules" / "prettier" / "bin" / "prettier.cjs"


def main(args: list[str]) -> int:
    fix = "--fix" in args
    try:
        listing = subprocess.check_output(["git", "ls-files", "-z", "--", "*.md"], cwd=REPO_ROOT)
    except (OSError, subprocess.CalledProcessError) as error:
        print(f"[lint-md-format] cannot list tracked Markdown: {error}", file=sys.stderr)
        return 1

    # The skills index must match its generator byte for byte.
    tracked = [
        os.fsdecode(path)
        for path in listing.split(b"\0")
        if path and path != b".llm/skills/index.md"
    ]
    if not PRETTIER_BIN.is_file():
        print("[lint-md-format] prettier is not installed; run: npm --prefix tooling~ install", file=sys.stderr)
        return 1
    if not tracked:
        print("[lint-md-format] no tracked markdown files; nothing to check")
        return 0

    try:
        result = subprocess.run(
            ["node", str(PRETTIER_BIN), "--write" if fix else "--check", *tracked],
            cwd=REPO_ROOT,
            stdin=subprocess.DEVNULL,
            capture_output=True,
            check=False,
        )
    except OSError as error:
        print(f"[lint-md-format] cannot run prettier: {error}", file=sys.stderr)
        return 1

    if result.returncode != 0:
        output = b"\n".join(part for part in (result.stdout, result.stderr) if part)
        if output:
            # Preserve Unicode paths when the parent console uses a legacy code page.
            sys.stdout.buffer.write(output.rstrip() + b"\n")
        if not fix:
            print(
                "\n[lint-md-format] markdown is not prettier-formatted; run: npm --prefix tooling~ run lint:md:fix",
                file=sys.stderr,
            )
        return 1
    if not fix:
        print("[lint-md-format] all tracked markdown files are prettier-formatted")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
