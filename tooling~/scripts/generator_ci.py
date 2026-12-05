"""Run generator CI steps and retain their diagnostic artifacts."""

from __future__ import annotations

import argparse
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path
from typing import TextIO

PROJECT_NAME = "WallstopStudios.DxCommandTerminal.SourceGenerators.Tests"
RUNTIMECONFIG = Path("Generator~") / PROJECT_NAME / "bin/Release/net11.0" / f"{PROJECT_NAME}.runtimeconfig.json"
RUNNER_FIELDS = {
    "workflow": "GITHUB_WORKFLOW",
    "job": "GITHUB_JOB",
    "run_id": "GITHUB_RUN_ID",
    "run_attempt": "GITHUB_RUN_ATTEMPT",
    "runner_os": "RUNNER_OS",
    "runner_arch": "RUNNER_ARCH",
    "event_sha": "GITHUB_SHA",
}
DOTNET_TUNING = (
    "DOTNET_TieredCompilation", "COMPlus_TieredCompilation",
    "DOTNET_TieredPGO", "COMPlus_TieredPGO",
    "DOTNET_TC_QuickJit", "COMPlus_TC_QuickJit",
    "DOTNET_TC_QuickJitForLoops", "COMPlus_TC_QuickJitForLoops",
    "DOTNET_ReadyToRun", "COMPlus_ReadyToRun",
    "DOTNET_GCServer", "DOTNET_gcServer", "COMPlus_gcServer",
    "DOTNET_gcConcurrent", "COMPlus_gcConcurrent",
)


def report_command(report: TextIO, label: str, command: list[str]) -> None:
    report.write(label)
    report.flush()
    try:
        subprocess.run(command, stdout=report, stderr=subprocess.STDOUT, check=False)
    except OSError as error:
        print(f"<unavailable> ({error})", file=report)


def proc_lines(path: str) -> list[str]:
    try:
        return Path(path).read_text(encoding="utf-8", errors="replace").splitlines()
    except OSError:
        return []


def record_runner(directory: Path) -> None:
    try:
        requested_sdk = json.loads(Path("global.json").read_text(encoding="utf-8"))["sdk"]["version"]
    except (OSError, ValueError, KeyError, TypeError):
        requested_sdk = "<unavailable>"

    cpu_model = next(
        (line.partition(":")[2].strip() for line in proc_lines("/proc/cpuinfo") if line.startswith("model name")),
        "<unavailable>",
    )
    with (directory / "runner.txt").open("w", encoding="utf-8") as report:
        for name, key in RUNNER_FIELDS.items():
            print(f"{name}={os.environ.get(key, '')}", file=report)
        report_command(report, "checkout_revision=", ["git", "rev-parse", "HEAD"])
        print(f"nuget_cache_hit={os.environ.get('NUGET_CACHE_HIT', '')}", file=report)
        print(f"dotnet_setup_outcome={os.environ.get('DOTNET_SETUP_OUTCOME', '')}", file=report)
        print(f"requested_sdk={requested_sdk}", file=report)
        print(f"cpu_model={cpu_model}", file=report)
        report_command(report, "logical_cpus=", ["getconf", "_NPROCESSORS_ONLN"])
        report_command(report, "available_cpus=", ["nproc"])
        for line in proc_lines("/proc/meminfo"):
            if line.startswith(("MemTotal:", "MemAvailable:")):
                print(line, file=report)
        load = next(iter(proc_lines("/proc/loadavg")), "<unavailable>")
        print(f"loadavg={load}", file=report)
        for key in DOTNET_TUNING:
            print(f"{key}={os.environ.get(key, '<unset>')}", file=report)
        report_command(report, "selected_sdk=", ["dotnet", "--version"])
        report_command(report, "available_sdks:\n", ["dotnet", "--list-sdks"])
        report_command(report, "available_runtimes:\n", ["dotnet", "--list-runtimes"])


def run_logged(log_path: Path, command: list[str]) -> int:
    with log_path.open("wb") as log:
        try:
            # Buffered reads can wait for a full chunk while a test is still running.
            process = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, bufsize=0)
        except (FileNotFoundError, PermissionError) as error:
            message = f"{error}\n".encode("utf-8")
            log.write(message)
            sys.stdout.buffer.write(message)
            return 127 if isinstance(error, FileNotFoundError) else 126
        with process:
            assert process.stdout is not None
            while chunk := process.stdout.read(64 * 1024):
                log.write(chunk)
                log.flush()
                sys.stdout.buffer.write(chunk)
                sys.stdout.buffer.flush()
            status = process.wait()
        return status if 0 <= status else 128 - status


def retain_runtimeconfig(directory: Path) -> None:
    status = "unavailable"
    if RUNTIMECONFIG.is_file():
        shutil.copyfile(RUNTIMECONFIG, directory / "test.runtimeconfig.json")
        status = "retained"
    (directory / "runtimeconfig-status.txt").write_text(f"test_runtimeconfig={status}\n", encoding="utf-8")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    steps = parser.add_subparsers(dest="step", required=True)
    steps.add_parser("record")
    steps.add_parser("retain-runtimeconfig")
    logged = steps.add_parser("run")
    logged.add_argument("log")
    logged.add_argument("command", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    if args.step == "run" and not args.command:
        logged.error("a command is required")

    directory = Path(os.environ["RUNNER_TEMP"]) / os.environ["GENERATOR_DIAGNOSTICS_DIR"]
    directory.mkdir(parents=True, exist_ok=True)
    if args.step == "record":
        record_runner(directory)
    elif args.step == "retain-runtimeconfig":
        retain_runtimeconfig(directory)
    else:
        return run_logged(directory / args.log, args.command)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
