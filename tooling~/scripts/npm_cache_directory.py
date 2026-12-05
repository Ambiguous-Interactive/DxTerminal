"""Write npm's cache path to the GitHub Actions step output."""

import os
from pathlib import Path
import shutil
import subprocess
import sys


def main() -> int:
    output = os.environ.get("GITHUB_OUTPUT")
    if not output:
        print("GITHUB_OUTPUT is required.", file=sys.stderr)
        return 1

    npm = shutil.which("npm.cmd" if os.name == "nt" else "npm")
    if npm is None:
        print("npm is required to resolve the cache directory.", file=sys.stderr)
        return 1

    try:
        result = subprocess.run(
            [npm, "config", "get", "cache"],
            stdout=subprocess.PIPE,
            encoding="utf-8",
            check=False,
            timeout=30,
        )
        if result.returncode:
            print(f"npm cache lookup exited with status {result.returncode}.", file=sys.stderr)
            return 1

        directory = result.stdout.removesuffix("\n")
        if not Path(directory).is_absolute() or any(character in directory for character in "\n\r\0"):
            print("npm must return one absolute cache path.", file=sys.stderr)
            return 1

        with Path(output).open("a", encoding="utf-8", newline="\n") as stream:
            stream.write(f"dir={directory}\n")
    except (OSError, UnicodeError, subprocess.TimeoutExpired) as error:
        print(f"Could not resolve the npm cache directory: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
