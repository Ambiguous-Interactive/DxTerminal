"""Measure full-window searches in the Release test host without starting Unity."""

from __future__ import annotations

import argparse
from bisect import bisect_right
from collections import Counter
from collections.abc import Iterable
from datetime import datetime, timezone
import json
import math
import os
from pathlib import Path
import platform
import shutil
import statistics
import subprocess
import sys
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
HOST = ROOT / "tooling~/compat/testhost"
TARGET = "WallstopStudios.DxCommandTerminal.UI.LogFilter::Apply("


def summarize(samples: list[int]) -> dict[str, float]:
    ordered = sorted(samples)
    return {
        "n": len(ordered), "median": statistics.median(ordered),
        "p95": ordered[math.ceil(len(ordered) * 0.95) - 1], "max": ordered[-1],
    }


def attribute(perf: Iterable[str], profile: Iterable[str]) -> dict[str, int]:
    """Sum exclusive Ir per JIT method, for the uncompressed single-event format below."""
    ranges = sorted(
        (int(start, 16), int(length, 16), method)
        for line in perf if line.strip()
        for start, length, method in [line.strip().split(maxsplit=2)]
    )
    starts = [item[0] for item in ranges]
    totals: Counter[str] = Counter()
    edge = False
    addresses = instructions = False
    for raw in profile:
        line = raw.strip()
        if line.startswith("positions:"):
            addresses = line == "positions: instr line"
        elif line.startswith("events:"):
            instructions = line == "events: Ir"
        elif line.startswith("calls="):
            edge = True
        elif line.startswith("0x"):
            if not (instructions and addresses):
                raise ValueError("Expected absolute instruction addresses and the Ir event")
            # The cost after calls= is already included at the called instructions.
            if edge:
                edge = False
                continue
            address, _, cost = line.split()
            pc = int(address, 16)
            index = bisect_right(starts, pc) - 1
            if index >= 0:
                start, length, method = ranges[index]
                if pc < start + length:
                    totals[method] += int(cost)
        elif line.startswith(("+", "-", "*")) or edge:
            raise ValueError(f"Unexpected Callgrind line: {line}")
    if not totals or edge:
        raise ValueError("No matched JIT instructions or incomplete call edge")
    return dict(totals.most_common())


def measure(output: Path, callgrind: bool) -> None:
    env = {**os.environ, "DOTNET_TieredCompilation": "0"}
    subprocess.run(["dotnet", "build", str(HOST / "testhost.csproj"), "-c", "Release", "--nologo"],
                   cwd=ROOT, check=True, env=env, timeout=180)
    command = ["dotnet", str(HOST / "bin/Release/net11.0/testhost.dll"), "--log-search"]
    output.mkdir(parents=True, exist_ok=False)
    report: dict[str, object] = {
        "architecture": platform.machine(), "system": platform.system(),
        "commit": subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip(),
        "sdk": subprocess.check_output(["dotnet", "--version"], cwd=ROOT, text=True).strip(),
        "dirty": bool(subprocess.check_output(["git", "status", "--short"], cwd=ROOT)),
    }
    for mode in ("ticks", "bytes"):
        raw = subprocess.check_output([*command, mode], cwd=ROOT, text=True, env=env, timeout=120)
        frequency, values = raw.strip().splitlines()
        samples = [int(value) for value in values.split(",")]
        if len(samples) != 1000 or min(samples) < 0:
            raise ValueError(f"Invalid {mode} measurements")
        (output / f"{mode}.json").write_text(json.dumps(samples) + "\n", encoding="utf-8")
        report["ticksPerSecond"] = int(frequency)
        report[mode] = summarize(samples)
    if callgrind:
        with TemporaryDirectory(prefix="dx-profile-") as temporary:
            directory = Path(temporary)
            flags = ["valgrind", "--tool=callgrind", "--dump-instr=yes", "--compress-pos=no",
                     "--compress-strings=no", f"--callgrind-out-file={directory}/instructions.%p"]
            report["valgrind"] = subprocess.check_output(["valgrind", "--version"], text=True).strip()
            subprocess.run([*flags, *command, "instructions"], cwd=ROOT, check=True, timeout=300,
                           stdout=subprocess.DEVNULL, env={**env, "DOTNET_PerfMapEnabled": "3",
                                                          "DOTNET_PerfMapJitDumpPath": str(directory)})
            profile, = directory.glob("instructions.*")
            mapping = directory / f"perf-{profile.suffix[1:]}.map"
            with mapping.open(encoding="utf-8") as perf, profile.open(encoding="utf-8", errors="replace") as data:
                methods = attribute(perf, data)
            cost = sum(value for name, value in methods.items() if TARGET in name)
            if not cost:
                raise ValueError("Callgrind recorded no instructions in LogFilter.Apply")
            report["applySelfIr"] = cost
            (output / "methods.json").write_text(json.dumps(methods, indent=2) + "\n", encoding="utf-8")
            for file in (profile, mapping):
                shutil.copyfile(file, output / file.name)

    summary = json.dumps(report, indent=2)
    (output / "summary.json").write_text(summary + "\n", encoding="utf-8")
    print(f"{output}\n{summary}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--callgrind", action="store_true", help="also collect Linux JIT instruction counts")
    args = parser.parse_args()
    if args.callgrind and (sys.platform != "linux" or not shutil.which("valgrind")):
        parser.error("--callgrind needs Linux with Valgrind on PATH")
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
    try:
        measure(ROOT / ".artifacts/log-search" / stamp, args.callgrind)
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        print(f"[log-search] {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
