"""Check compatibility and build API docs with the minimum supported Editor."""

import os
from pathlib import Path
import shutil
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[3]


def main() -> int:
    editor = os.environ.get("UNITY_EDITOR_PATH")
    if not editor:
        print("Set UNITY_EDITOR_PATH to the installed Unity Editor executable.", file=sys.stderr)
        return 1
    npm = shutil.which("npm.cmd" if os.name == "nt" else "npm")
    if npm is None:
        print("npm is required for the compatibility check.", file=sys.stderr)
        return 1

    env = {**os.environ, "UNITY_EDITOR_MANAGED": str(Path(editor).parent / "Data/Managed/UnityEngine")}
    commands = (
        [npm, "run", "compat:check"],
        ["dotnet", "build", "tooling~/compat/tests/tests-2021.3.csproj", "-c", "Release", "--nologo"],
        [sys.executable, "tooling~/docs/build.py"],
        [sys.executable, "tooling~/scripts/lint_docs_catalog.py"],
    )
    for command in commands:
        try:
            status = subprocess.run(command, cwd=ROOT, env=env).returncode
        except OSError as exc:
            print(f"Could not start {command[0]}: {exc}", file=sys.stderr)
            return 1
        if status:
            return status
    return 0


if __name__ == "__main__":
    sys.exit(main())
