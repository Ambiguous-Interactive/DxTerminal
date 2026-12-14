"""Run the committed UPM package in an isolated, already-licensed Unity Editor."""
from __future__ import annotations

import argparse
import hashlib
from collections import Counter
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time
from typing import Any, TypedDict
import xml.etree.ElementTree as ET
import zipfile

if __package__:
    from . import media_frames
    from .runner_workspace import read_editor_text, temporary_workspace
else:
    # The embeddable Windows Python can omit the script directory.
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    import media_frames
    from runner_workspace import read_editor_text, temporary_workspace

ROOT = Path(__file__).resolve().parents[3]
SCRIPTS = ROOT / "tooling~" / "scripts"
PACKAGE = "com.wallstop-studios.dxcommandterminal"
SAMPLE_FOLDER = "TerminalCommands"
SAMPLE_ASSEMBLY = "WallstopStudios.DxCommandTerminal.Samples.TerminalCommands.dll"
ASSEMBLIES = {"EditMode": "WallstopStudios.DxCommandTerminal.Tests.Editor",
              "PlayMode": "WallstopStudios.DxCommandTerminal.Tests.Runtime"}

CLIPBOARD_CLASSES = ("TextFieldCopyCutTests", "TextFieldPasteTests")
INPUT_TEST = "WallstopStudios.DxCommandTerminal.Tests.Runtime.InputHelpersDeviceTests.ModifierChordsRequireTheModifierHeld"
PAD_TEST = "WallstopStudios.DxCommandTerminal.Tests.Runtime.ShippedPadTests.ViewAndMenuToHealWithVisibleFocus"
SAMPLE_TEST = ASSEMBLIES["PlayMode"] + ".TerminalActionsTests.ImportedSampleCommandsExposeTheExpectedControls"

T13_LEGS = {
    "2021.3.45f1": ("unity-2021",),
    "2022.3.45f1": ("unity-2022",),
    "6000.5.2f1": ("unity-6", "unity-6-no-reload"),
}


def redact(text: str) -> str:
    # The Editor can print licensing-client identifiers even when credentials
    # are absent from its environment and command line. Exclude these lines.
    text = re.sub(r"(?im)^.*(?:\[Licensing::|\[LicensingClient\]|Authorization:\s*Bearer|access[ _-]?token|"
                  r"<License\s+id=|\bSC-[A-Za-z0-9-]{8,}|^\s*(?:(?:machine|session|(?:external )?correlation) )?"
                  r"Id\s*:).*$", "[redacted licensing diagnostic]", text)
    return re.sub(r"(?im)^(?:.*(?:UNITY_SERIAL|UNITY_EMAIL|UNITY_PASSWORD|GITHUB_TOKEN|API_KEY)\s*=.*|"
                  r"\s*-(?:username|password|serial)\s*\n[^\n]*)$", "[redacted credential]", text)


def redact_json(value: Any) -> Any:
    if isinstance(value, dict):
        return {key: redact_json(item) for key, item in value.items()}
    if isinstance(value, list):
        return [redact_json(item) for item in value]
    return redact(value) if isinstance(value, str) else value


def copy_text(source: Path, target: Path) -> None:
    text = read_editor_text(source)
    if text is None:
        return
    target.parent.mkdir(parents=True, exist_ok=True)
    if target.suffix == ".json":
        try:
            contents = json.loads(text)
        except ValueError:
            pass
        else:
            target.write_text(json.dumps(redact_json(contents), indent=2) + "\n", encoding="utf-8")
            return
    if target.suffix == ".xml":
        try:
            root = ET.fromstring(text)
        except ET.ParseError:
            pass  # A malformed report is still diagnostic evidence.
        else:
            for node in root.iter():
                if node.text:
                    node.text = redact(node.text)
                if node.tail:
                    node.tail = redact(node.tail)
                for key, value in node.attrib.items():
                    node.set(key, redact(value))
            ET.ElementTree(root).write(target, encoding="utf-8", xml_declaration=True)
            return
    target.write_text(redact(text), encoding="utf-8")


def read_results(path: Path, assembly: str) -> dict[str, int]:
    try:
        root = ET.parse(path).getroot()
    except (ET.ParseError, OSError) as exc:
        raise ValueError(f"Missing or invalid {path.name}: {exc}") from exc
    suites = root.findall(".//test-suite[@type='Assembly']")
    if (root.tag != "test-run" or len(suites) != 1
            or suites[0].get("name") not in (assembly, assembly + ".dll")):
        raise ValueError(f"{path.name} must contain exactly the requested assembly {assembly}")
    suite = suites[0]
    cases = list(suite.iter("test-case"))
    counts = Counter(case.get("result") for case in cases)
    total = sum(counts.values())
    # Unity's NUnit adapter can aggregate ignored fixtures to Skipped even
    # when the assembly ran successfully and passed hundreds of cases.
    summary = (root.get("result"), suite.get("result"), suite.get("label"))
    mixed_result = summary == ("Skipped:Ignored", "Skipped", "Ignored") and counts["Skipped"] > 0
    if (not (summary[:2] == ("Passed", "Passed") or mixed_result)
            or set(counts) - {"Passed", "Skipped"} or counts["Passed"] < 1
            or root.get("total") != str(total) or root.get("passed") != str(counts["Passed"])
            or root.get("failed") != "0" or root.get("inconclusive") != "0"
            or root.get("skipped") != str(counts["Skipped"])):
        # Keep the method list if the upload fails. Arguments and messages stay in the report.
        for case in cases:
            if case.get("result") != "Failed":
                continue
            name = case.get("classname", "") + "." + case.get("methodname", "")
            if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*(?:[.][A-Za-z_][A-Za-z0-9_]*)+", name):
                name = "(unknown method)"
            print(f"Unity case failed {name}", file=sys.stderr, flush=True)
        raise ValueError(f"{assembly} did not pass: result={root.get('result')}, cases={dict(counts)}")
    if assembly == ASSEMBLIES["PlayMode"]:
        for required in (INPUT_TEST, PAD_TEST, SAMPLE_TEST):
            results = [case.get("result") for case in cases if case.get("fullname") == required]
            if results != ["Passed"]:
                raise ValueError(f"Expected one pass for {required} under the Both profile, got {results}")
    return {"total": total, "passed": counts["Passed"], "skipped": counts["Skipped"]}


def needs_panel_clipboard(version: str, graphics: bool) -> bool:
    return graphics and version.startswith("6000.")


def verify_panel_clipboard(detached: Path, panel: Path) -> int:
    """Compare parameterized identities across assemblies, including ignored Edit Mode cases."""
    names = {ASSEMBLIES["PlayMode"] + "." + name for name in CLIPBOARD_CLASSES}

    def collect(path: Path, require_pass: bool) -> set[str]:
        seen: set[str] = set()
        classes: set[str] = set()
        try:
            tests = ET.parse(path).iter("test-case")
        except ET.ParseError as exc:
            raise ValueError(f"Cannot read clipboard cases from {path.name}") from exc
        for test in tests:
            owner = test.get("classname", "")
            if owner not in names:
                continue
            case = test.get("fullname", "")
            if not case.startswith(owner + ".") or case in seen or (require_pass and test.get("result") != "Passed"):
                raise ValueError(f"Invalid, duplicate or unverified clipboard case in {path.name}: {case}")
            seen.add(case)
            classes.add(owner)
        if classes != names:
            raise ValueError(f"Missing clipboard fixture in {path.name}")
        return seen

    expected = collect(detached, False)
    played = collect(panel, True)
    if expected != played:
        raise ValueError(f"Different clipboard cases in Edit and Play Mode: {sorted(played ^ expected)}")
    return len(played)


def fixture_dependencies(version: str) -> dict[str, str]:
    editor = [int(part) for part in version.split(".")[:2]]
    profiles = json.loads((ROOT / "tooling~/compat/fixture-packages.json").read_text(encoding="utf-8"))
    for profile in profiles:
        if editor >= profile["minimumEditor"]:
            return profile["dependencies"]
    raise ValueError(f"No fixture package versions for Unity {version}")


def create_project(project: Path, version: str, revision: str, *, graphics: bool = False) -> Path:
    package = project / "Packages" / PACKAGE
    package.mkdir(parents=True)
    # Embedded staging also supports tests that read package-relative files
    # or write capture images. Only tracked files at the recorded SHA enter.
    roots = ("Editor", "Fonts", "Packs", "Runtime", "Styles", "Tests")
    archive = project.parent / "sources.zip"
    subprocess.run(["git", "archive", "--format=zip", "-o", str(archive), revision, "--",
                    "package.json", "package.json.meta", "Samples~", *roots, *(s + ".meta" for s in roots)],
                   cwd=ROOT, check=True, timeout=90)
    with zipfile.ZipFile(archive) as source:
        source.extractall(package)
    runtime = package / "Tests/Runtime"
    if needs_panel_clipboard(version, graphics):
        # Compile the same cases in Play Mode with a live panel. Leave the Edit Mode cases in place.
        shutil.copyfile(runtime / "Fixture~/PanelClipboard.cs", runtime / "PanelClipboard.cs")
        for fixture in CLIPBOARD_CLASSES:
            name = fixture + ".cs"
            shutil.copyfile(package / "Tests/Editor" / name, runtime / name)
    # Unity compiles samples only after they move out of the tilde folder.
    shutil.copytree(package / "Samples~" / SAMPLE_FOLDER, project / "Assets/Samples" / SAMPLE_FOLDER)
    # Only this disposable test project opts into InputTestFixture.
    definition = runtime / (ASSEMBLIES["PlayMode"] + ".asmdef")
    assembly = json.loads(definition.read_text(encoding="utf-8"))
    assembly["references"].append("Unity.InputSystem.TestFramework")
    definition.write_text(json.dumps(assembly, indent=4) + "\n", encoding="utf-8")
    if revision != T5_BASELINE:
        for name in ("ShippedPadTests.cs", "ImportedActionTests.cs"):
            shutil.copyfile(runtime / "Fixture~" / name, runtime / name)
    (project / "ProjectSettings").mkdir(exist_ok=True)
    (project / "ProjectSettings/ProjectVersion.txt").write_text(f"m_EditorVersion: {version}\n", encoding="utf-8")
    dependencies = {
        PACKAGE: "file:" + PACKAGE,
        **fixture_dependencies(version),
        "com.unity.modules.uielements": "1.0.0",
        "com.unity.modules.imageconversion": "1.0.0",
        "com.unity.modules.jsonserialize": "1.0.0",
        "com.unity.modules.imgui": "1.0.0",
        "com.unity.modules.physics": "1.0.0",
    }
    (project / "Packages/manifest.json").write_text(
        json.dumps({"dependencies": dependencies, "testables": [PACKAGE, "com.unity.inputsystem"]}, indent=2) + "\n", encoding="utf-8")
    return package


def verify_sample_assembly(project: Path) -> str:
    assembly = project / "Library/ScriptAssemblies" / SAMPLE_ASSEMBLY
    if not assembly.is_file() or not assembly.stat().st_size:
        raise ValueError(f"Unity did not compile the imported sample assembly {SAMPLE_ASSEMBLY}")
    return assembly.name


def run_process(command: list[str], timeout: int, console: Path) -> int:
    with console.open("wb") as stream, subprocess.Popen(
        command, cwd=ROOT, stdout=stream, stderr=subprocess.STDOUT,
        env={k: v for k, v in os.environ.items() if k not in {"UNITY_SERIAL", "UNITY_EMAIL", "UNITY_PASSWORD"}},
    ) as process:
        try:
            return process.wait(timeout=timeout)
        finally:
            if process.poll() is None:
                try:
                    if os.name == "nt":
                        subprocess.run(["taskkill", "/PID", str(process.pid), "/T", "/F"],
                                       timeout=30, stdout=subprocess.DEVNULL, check=False)
                finally:
                    process.kill()
                    process.wait(timeout=30)


def prepare_profile(unity: Path, project: Path, raw: Path, out: Path) -> Path:
    # Let each supported Editor serialize its own PlayerSettings schema.
    for suffix in ("", "-retry"):
        log = raw / f"create-project{suffix}.log"
        console = raw / f"create-console{suffix}.log"
        retained_log = out / log.name
        try:
            code = run_process([str(unity), "-batchmode", "-nographics", "-quit", "-createProject",
                                str(project), "-logFile", str(log)], 300, console)
        finally:
            copy_text(console, out / console.name)
            copy_text(log, retained_log)
        if code == 0:
            break
        diagnostic = read_editor_text(retained_log) if not suffix and code == 1 else None
        if not (diagnostic
                and re.search(r"(?m)^IPCStream \(Upm-\d+\): IPC stream failed to read \(Not connected\)$", diagnostic)
                and "[Package Manager] Failed to resolve packages: operation cancelled." in diagnostic.splitlines()):
            evidence = f" See {retained_log.name} in the package evidence." if retained_log.is_file() else ""
            raise ValueError(f"Creating the consumer project failed (exit {code}).{evidence}")
        print("Unity Package Manager disconnected during project creation. Retrying in a fresh project.", flush=True)
        project = project.with_name(project.name + "-retry")
    settings = project / "ProjectSettings/ProjectSettings.asset"
    yaml = settings.read_text(encoding="utf-8-sig")
    replacement, count = re.subn(r"(?m)^([ \t]*activeInputHandler:[ \t]*)[012]([ \t]*)$", r"\g<1>2\2", yaml)
    if count != 1:
        raise ValueError("The generated PlayerSettings must contain one supported activeInputHandler field")
    settings.write_text(replacement, encoding="utf-8")
    return project


def request_media(package: Path, version: str, graphics: bool, revision: str) -> Path | None:
    if not graphics or not version.startswith(("2022.3.", "6000.")):
        return None
    folder = package / ".artifacts/media"
    folder.mkdir(parents=True)
    (folder / "request").write_text(f"all\n{revision}\n", encoding="ascii")
    return folder / revision


def retain_media(source: Path, target: Path, revision: str) -> int:
    frames = media_frames.verify(source, "all", revision)
    for path in [source / "revision", *frames]:
        destination = target / path.relative_to(source)
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(path, destination)
    return len(frames)


def retain_captures(captures: Path, out: Path, version: str) -> None:
    required = {
        "CapturesTerminalSmallSurface",
        "CapturesLightThemeSurface",
        "CapturesDarkThemeSurface",
    }
    verified: set[str] = set()
    for file in captures.glob("*/*"):
        if file.suffix not in (".json", ".png") or not file.is_file():
            continue
        target = out / "captures" / file.relative_to(captures)
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(file, target)
        scenario = file.name.removesuffix(".manifest.json")
        if scenario in required and file.name.endswith(".manifest.json"):
            data = json.loads(file.read_text(encoding="utf-8-sig"))
            png = file.with_name(scenario + ".png")
            if (data.get("scenario") == scenario and data.get("complete") is True and data.get("unityVersion") == version
                    and data.get("graphicsApi") not in ("Null", "", None) and data.get("png") == png.name
                    and png.is_file() and png.stat().st_size > 8
                    and data.get("metrics", {}).get("pngBytes") == png.stat().st_size):
                with png.open("rb") as image:
                    if image.read(8) == b"\x89PNG\r\n\x1a\n":
                        verified.add(scenario)
    missing = required - verified
    if missing:
        raise ValueError(f"Missing complete Unity {version} captures with matching PNGs: {', '.join(sorted(missing))}")


def package_suites(unity: Path, project: Path, raw: Path, out: Path, graphics: bool,
                   report: dict[str, Any]) -> None:
    for mode, assembly in ASSEMBLIES.items():
        started = time.monotonic()
        print(f"Running {assembly} in {mode}", flush=True)
        log, xml = raw / (mode + ".log"), raw / (mode + ".xml")
        phase: dict[str, Any] = {"assembly": assembly}
        report["suites"][mode] = phase
        try:
            code = run_process([str(unity), "-batchmode", *([] if graphics else ["-nographics"]),
                                "-projectPath", str(project), "-runTests", "-testPlatform", mode,
                                "-assemblyNames", assembly, "-testResults", str(xml), "-logFile", str(log)],
                               1200, raw / (mode + "-console.log"))
            phase["exitCode"] = code
            phase.update(read_results(xml, assembly))
            if mode == "PlayMode" and needs_panel_clipboard(report.get("editorVersion", ""), graphics):
                phase["panelClipboardCases"] = verify_panel_clipboard(raw / "EditMode.xml", xml)
            if code != 0:
                raise ValueError(f"{mode} Editor exited {code}")
            if not log.is_file() or not log.stat().st_size:
                raise ValueError(f"{mode} Editor produced no log")
        except (OSError, ValueError, subprocess.SubprocessError) as exc:
            phase["error"] = str(exc)
            report["errors"].append(f"{mode}: {exc}")
        finally:
            phase["elapsedSeconds"] = round(time.monotonic() - started, 3)
            copy_text(raw / (mode + "-console.log"), out / (mode + "-console.log"))
            copy_text(log, out / log.name)
            copy_text(xml, out / xml.name)


def run_t13(unity: Path, legs: list[str], raw: Path, out: Path, errors: list[str]) -> None:
    artifact = raw / "package.unitypackage"
    export_log = raw / "export.log"
    try:
        if run_process([sys.executable, str(SCRIPTS / "release/export_unitypackage.py"), "--out", str(artifact)], 300, export_log):
            raise ValueError("T13 package export failed")
    finally:
        copy_text(export_log, out / "export.log")
    for leg in legs:
        print(f"Running T13 compatibility fixture {leg}", flush=True)
        workspace = raw / ("t13-" + leg)
        try:
            code = run_process([sys.executable, str(SCRIPTS / "t13/compatibility_fixtures.py"),
                                "--unity", str(unity), "--artifact", str(artifact), "--only", leg,
                                "--out", str(workspace), "--timeout-minutes", "12"], 3000, raw / (leg + ".log"))
            if code:
                errors.append(f"T13 {leg} exited {code}")
            else:
                manifest = json.loads((workspace / "matrix-manifest.json").read_text(encoding="utf-8"))
                if (manifest.get("complete") is not True or manifest.get("failed") is not False
                        or manifest.get("selectedLegs") != [leg]
                        or not all((workspace / leg / file).is_file() for file in
                                   ("manifest.json", "results.xml", "playmode-results.xml"))):
                    errors.append(f"T13 {leg} produced an incomplete matrix report")
        finally:
            target = out / leg
            copy_text(raw / (leg + ".log"), target / "runner.log")
            copy_text(workspace / "matrix-manifest.json", target / "matrix-manifest.json")
            for name in ["manifest.json", "results.xml", "playmode-results.xml", "fixture-persistence.json"]:
                copy_text(workspace / leg / name, target / name)
            for log in (workspace / leg / "logs").glob("*.log"):
                copy_text(log, target / "logs" / log.name)


T5_BASELINE = "84ffdbc4d43cde823dde6a2a50854a15f23e959e"
T5_TEST = ASSEMBLIES["PlayMode"] + ".TerminalSurfaceCaptureTests.MeasuresT5RenderedLogBudget"


def stage_budget(work: Path, version: str, revision: str, settings: Path) -> Path:
    project = work / "p"
    (project / "Assets").mkdir(parents=True)
    shutil.copytree(settings, project / "ProjectSettings")
    package = create_project(project, version, revision)
    fixture = package / "Tests/Runtime/Capture/TerminalSurfaceCaptureTests.cs"
    text = fixture.read_text(encoding="utf-8-sig")
    if revision != T5_BASELINE:
        key = "    using Object = UnityEngine.Object;"
        marker = "        [UnityTest]\n        public IEnumerator CapturesTerminalSmallSurface()"
        if text.count(key) != 1 or text.count(marker) != 1 or "MeasuresT5RenderedLogBudget" in text:
            raise ValueError("The T5 host fixture changed")
        extra = Path(__file__).with_name("measure_t5.cs.txt").read_text(encoding="utf-8")
        text = text.replace(key, key + "\n    using Stopwatch = System.Diagnostics.Stopwatch;")
        text = text.replace(marker, extra + "\n" + marker)
        fixture.write_text(text, encoding="utf-8")
    if text.count("public IEnumerator MeasuresT5RenderedLogBudget()") != 1:
        raise ValueError("Missing T5 control")
    return package


def budget_counts(xml: Path, virtual: bool) -> dict[str, list[int]]:
    cases = list(ET.parse(xml).iter("test-case"))
    if len(cases) != 1 or cases[0].get("fullname") != T5_TEST or cases[0].get("result") != "Passed":
        raise ValueError("T5 did not pass exactly once")
    text = cases[0].findtext("output") or ""
    data: dict[str, list[int]] = {}

    def numbers(label: str, count: int) -> list[int]:
        lines = re.findall("^T5 " + re.escape(label) + " ([-0-9,]+)$", text.replace("\r", ""), re.M)
        if len(lines) != 1:
            raise ValueError(f"Missing or duplicate {label}")
        result = [int(n) for n in lines[0].split(",")]
        if len(result) != count:
            raise ValueError(f"Invalid sample count for {label}")
        data[label] = result
        return result

    for phase in ("rebuild-empty", "reopen-10000"):
        if numbers(phase + " frequency", 1)[0] <= 0:
            raise ValueError("Invalid timer")
        open_ticks = numbers(phase + " open", 30)
        frames = numbers(phase + " frame", 30)
        if any(start <= 0 or end < start for start, end in zip(open_ticks, frames)):
            raise ValueError("Invalid open or rendered frame timing")
        if min(numbers(phase + " elements", 30)) <= 0:
            raise ValueError("Missing visual tree")
    if data["rebuild-empty frequency"] != data["reopen-10000 frequency"]:
        raise ValueError("Mismatched clocks")
    rows = numbers("reopen-10000 rows", 1)[0]
    if (virtual and not 1 <= rows <= 256) or (not virtual and rows != 10000):
        raise ValueError(f"Wrong pool size: {rows}")
    if min(numbers("idle ticks", 1000)) < 0:
        raise ValueError("Invalid steady measurement")
    if set(numbers("idle verified event-free, thread bytes (-1 means unavailable)", 1000)) not in ({-1}, {0}):
        raise ValueError("Missing or nonzero thread samples")
    if virtual:
        previous = -1
        for name in ("idle", "filtered"):
            frames = numbers(name + " refresh frames", 30)
            for frame in frames:
                if frame <= previous:
                    raise ValueError("Frame replay")
                previous = frame
            for unit in ("bytes", "events"):
                row = numbers(name + " profiler " + unit, 32)
                if min(row[0], row[-1]) <= 0 or any(row[1:-1]):
                    raise ValueError("Invalid allocation controls or nonzero idle samples")
    return data


def compare_budget(unity: Path, raw: Path, out: Path, version: str, project: Path) -> None:
    revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True, timeout=20).strip()
    failures = []
    for label, source in (("retained", T5_BASELINE), ("virtual", revision)):
        work = raw / "b" / label
        evidence = out / "budget" / label
        evidence.mkdir(parents=True)
        log, xml, console = (work / name for name in ("PlayMode.log", "PlayMode.xml", "console.log"))
        try:
            package = stage_budget(work, version, source, project / "ProjectSettings")
            fixture = package / "Tests/Runtime/Capture/TerminalSurfaceCaptureTests.cs"
            normalized = fixture.read_text(encoding="utf-8-sig").encode("utf-8")
            provenance = {"revision": source, "editorVersion": version, "fixture": hashlib.sha256(fixture.read_bytes()).hexdigest(),
                          "normalized": hashlib.sha256(normalized).hexdigest()}
            for folder in ("Runtime", "Styles", "Fonts", "Packs"):
                provenance[folder] = subprocess.check_output(["git", "rev-parse", source + ":" + folder],
                                                             cwd=ROOT, text=True, timeout=20).strip()
            (evidence / "source.json").write_text(json.dumps(provenance, indent=2) + "\n", encoding="utf-8")
            code = run_process([str(unity), "-batchmode", "-projectPath", str(work / "p"), "-runTests",
                                "-testPlatform", "PlayMode", "-assemblyNames", ASSEMBLIES["PlayMode"], "-testFilter", T5_TEST,
                                "-testResults", str(xml), "-logFile", str(log)], 540, console)
            if code or not log.is_file() or not log.stat().st_size:
                raise ValueError(f"T5 editor exit {code} or missing editor log")
            values = budget_counts(xml, label == "virtual")
            (evidence / "raw.json").write_text(json.dumps(values, indent=2) + "\n", encoding="utf-8")
        except (OSError, ValueError, RuntimeError, ET.ParseError, subprocess.SubprocessError) as error:
            failures.append(f"{label}: {error}")
        finally:
            for file in (log, xml, console):
                copy_text(file, evidence / file.name)
            copy_text(work / "p/Packages/packages-lock.json", evidence / "packages-lock.json")
            copy_text(work / "p/Packages/manifest.json", evidence / "manifest.json")
    if failures:
        raise ValueError(". ".join(failures))


GROUP_BASE = "03e65756be31c11ee3162fb1bf39cb32be2a26df"
GROUP_TESTS = [ASSEMBLIES["PlayMode"] + ".TerminalMediaCaptureTests." + key
               for key in ["S2Actions", "S3Watches", "S6Gamepad"]]


def group_frames(root: Path, revision: str) -> dict[str, str]:
    if (root / "revision").read_text(encoding="ascii") != revision:
        raise ValueError("Group controls have the wrong source revision")
    frames = {}
    for width, height in [(397, 489), (640, 360)]:
        for size in ("s", "m", "l"):
            for state in ("S2", "S3", "S6"):
                filename = f"baseline/{width}x{height}/{size}/{state}.png"
                data = media_frames.pixels((root / filename).read_bytes(), (width, height))
                frames[filename] = hashlib.sha256(data).hexdigest()
    return frames


def verify_group_frames(earlier: dict[str, str], current: dict[str, str]) -> None:
    if len(earlier) != 18 or earlier.keys() != current.keys():
        raise ValueError("Missing paired frames")
    for name, digest in earlier.items():
        if (digest == current[name]) != name.endswith("/S3.png"):
            raise ValueError("Unexpected group image difference for " + name)


def compare_groups(unity: Path, raw: Path, out: Path, version: str, project: Path) -> None:
    evidence = out / "groups"
    evidence.mkdir()
    work = raw / "g"
    control = work / "p"
    (control / "Assets").mkdir(parents=True)
    shutil.copytree(project / "ProjectSettings", control / "ProjectSettings")
    package = create_project(control, version, GROUP_BASE)
    root = package / ".artifacts/media"
    root.mkdir(parents=True)
    (root / "request").write_text(f"baseline\n{GROUP_BASE}\n", encoding="ascii")
    log, xml, console = (work / name for name in ("PlayMode.log", "PlayMode.xml", "console.log"))
    try:
        code = run_process([str(unity), "-batchmode", "-projectPath", str(control), "-runTests",
                            "-testPlatform", "PlayMode", "-assemblyNames", ASSEMBLIES["PlayMode"], "-testFilter",
                            ";".join(GROUP_TESTS), "-testResults", str(xml), "-logFile", str(log)], 360, console)
        records = list(ET.parse(xml).iter("test-case"))
        if code or sorted(t.get("fullname", "") for t in records) != sorted(GROUP_TESTS):
            raise ValueError(f"Could not run each group control once (exit {code})")
        if any(t.get("result") != "Passed" for t in records):
            raise ValueError("The group controls did not all pass")
        before = group_frames(root / GROUP_BASE, GROUP_BASE)
        head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True, timeout=20).strip()
        after = group_frames(out / "media", head)
        verify_group_frames(before, after)
        (evidence / "pairs.json").write_text(json.dumps({GROUP_BASE: before, head: after}, indent=2) + "\n", encoding="utf-8")
    finally:
        for file in (log, xml, console):
            copy_text(file, evidence / file.name)
        if (root / GROUP_BASE).is_dir():
            shutil.copytree(root / GROUP_BASE, evidence / "original")


def github_actions_args() -> list[str]:
    version = os.environ["UNITY_VERSION"]
    run_id = os.environ["GITHUB_RUN_ID"]
    attempt = os.environ["GITHUB_RUN_ATTEMPT"]
    out = Path(os.environ["RUNNER_TEMP"]) / f"dxterminal-{run_id}-{attempt}-{version}"
    args = ["--unity", os.environ["UNITY_EDITOR_PATH"], "--version", version, "--out", str(out)]
    if os.getenv("FULL_MATRIX", "").casefold() == "true":
        if version not in T13_LEGS:
            raise ValueError(f"No T13 legs for Unity {version}")
        for leg in T13_LEGS[version]:
            args.extend(("--t13", leg))
    if os.getenv("CAPTURE_GRAPHICS", "").casefold() == "true":
        args.append("--graphics")
    return args


EDITOR_CONTROLS = {
    "old": ("3f01c8854197dcb245a24d8b30ef48b1deca5f32", "project,settings"),
    "new": ("66699fd38781bc7070f1eea9d6ad0f8798170aee", "project,settings"),
}


def stage_editor(work: Path, version: str, revision: str, states: str, settings: Path) -> Path:
    project = work / "p"
    (project / "Assets").mkdir(parents=True)
    shutil.copytree(settings, project / "ProjectSettings")
    package = create_project(project, version, revision)
    fixture = package / "Tests/Runtime/Capture/TerminalSurfaceCaptureTests.cs"
    text = fixture.read_text(encoding="utf-8-sig")
    code = Path(__file__).with_name("review_editors.cs.txt").read_text(encoding="utf-8")
    code = code.replace("/* states */", ", ".join(json.dumps(name) for name in states.split(",")))
    marker = "        [UnityTest]\n        public IEnumerator CapturesTerminalSmallSurface()"
    if text.count(marker) != 1:
        raise ValueError("The Editor control fixture changed")
    baseline = "            _renderTexturesBefore = TerminalSurfaceCapture.CountRenderTextures();"
    guard = "            if (_renderTexturesBefore.HasValue)"
    if text.count(baseline) != 1 or text.count(guard) != 1:
        raise ValueError("Unexpected render target accounting")
    text = text.replace(baseline, "            yield return PrepareInspectorHost();\n" + baseline)
    text = text.replace(guard, "            VerifyInspectorHost();\n" + guard)
    fixture.write_text(text.replace(marker, code + "\n" + marker), encoding="utf-8")
    return package


def compare_editors(unity: Path, raw: Path, out: Path, version: str, project: Path) -> None:
    failures = []
    results: dict[str, dict[str, str]] = {}
    for label, (revision, states) in EDITOR_CONTROLS.items():
        work = raw / "i" / label
        evidence = out / "inspectors" / label
        evidence.mkdir(parents=True)
        log, xml, console = (work / name for name in ("PlayMode.log", "PlayMode.xml", "console.log"))
        try:
            stage_editor(work, version, revision, states, project / "ProjectSettings")
            assembly = ASSEMBLIES["PlayMode"]
            test = assembly + ".TerminalSurfaceCaptureTests.CompareInspector"
            code = run_process([str(unity), "-batchmode", "-projectPath", str(work / "p"), "-runTests",
                                "-testPlatform", "PlayMode", "-assemblyNames", assembly, "-testFilter", test,
                                "-testResults", str(xml), "-logFile", str(log)], 240, console)
            cases = ET.parse(xml).findall(".//test-case")
            if code or len(cases) != 1 or cases[0].get("fullname") != test or cases[0].get("result") != "Passed":
                raise ValueError(f"Inspector control failed at {revision} (exit {code})")
            results[label] = {"commit": revision}
            for state in states.split(","):
                for width in (300, 320, 480):
                    name = f"{state.split('.')[0]}-{width}.png"
                    data = (work / "p/EditorReview" / name).read_bytes()
                    rows = media_frames.pixels(data, (width, 1152))
                    results[label][name] = hashlib.sha256(rows).hexdigest()
        except (OSError, ValueError, subprocess.SubprocessError, ET.ParseError) as exc:
            failures.append(f"{label}: {exc}")
        finally:
            for file in (xml, log, console):
                if file.is_file():
                    copy_text(file, evidence / file.name)
            for file in (work / "p/EditorReview").glob("*.png"):
                shutil.copyfile(file, evidence / file.name)
    (out / "inspectors/control.json").write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")
    for before, after, count in (("old", "new", 6),):
        if before in results and after in results:
            names = (results[before].keys() & results[after].keys()) - {"commit"}
            if len(names) != count or any(results[before][name] == results[after][name] for name in names):
                failures.append(f"Missing change for {before} and {after}")
    if failures:
        raise ValueError(". ".join(failures))


CARD_CONTROLS = {
    "first": "fb0129e85b5c6022a2fd578ccf1ba6e4a91f3831",
    "mobile": "0b0505abf4a0c6bf0308e63e5dbd251115e9ef18",
    "symbols": "f067ae91fabb0b172cc2a2c3e48e411d45959450",
    "colors": "a516c0afdbe435f1dc5553700fb0bc71e962f87a",
    "quick": "5b0f931658ec2fcd1fee71dc1c89ff50a40799ea",
    "compose": "da5d482dc3aa455585e91411dce9f2ee39cdd1e8",
    "keep": "b3e765d023a794b3dc968347a6108626b680eb47",
    "docs": "18651b2b369b68691d404493eb784d79b5b4a89c",
    "touch": "aee2e2fd0eaa57366454b96e8b92965bd81353a7"
}

VIEWS = {
    "first": {
        "keys": "ReviewKeyboard"
    },
    "mobile": {
        "keys": "ReviewKeyboard",
        "symbols": "ReviewSymbols"
    },
    "symbols": {
        "symbols": "ReviewSymbols",
        "watches": "ReviewClassicWatches",
        "classic": "ReviewClassicValidation",
        "launch": "ReviewClassicLaunch"
    },
    "colors": {
        "watches": "ReviewClassicWatches",
        "classic": "ReviewClassicValidation",
        "launch": "ReviewClassicLaunch",
        "correction": "ReviewValidation",
        "palette": "ReviewShortPalette"
    },
    "quick": {
        "correction": "ReviewValidation",
        "palette": "ReviewShortPalette"
    },
    "compose": {
        "resize": "ReviewResize"
    },
    "keep": {
        "resize": "ReviewResize"
    },
    "docs": {
        "suggestions": "CompletionReview"
    },
    "touch": {
        "suggestions": "CompletionReview"
    }
}


def stage_cards(work: Path, version: str, revision: str, settings: Path, label: str) -> tuple[Path, list[str], list[str]]:
    archive = work / "p"
    (archive / "Assets").mkdir(parents=True)
    shutil.copytree(settings, archive / "ProjectSettings")
    package = create_project(archive, version, revision)
    scene = Path("Tests/Runtime/Capture/TerminalMediaCaptureTests.cs")
    source = Path(__file__).with_name("compare_views.cs.txt")
    body = source.read_text(encoding="utf-8")
    extra = "" if label == "first" else ", new Rect(0, 0, width, 240)"
    (package / scene).write_text(body.replace("/* keyboard */", extra), encoding="utf-8")
    shutil.copyfile(ROOT / scene.with_suffix(".cs.meta"), package / scene.with_suffix(".cs.meta"))
    media = package / ".artifacts/media"
    (media / revision / "review").mkdir(parents=True)
    (media / "request").write_text(f"review\n{revision}\n", encoding="ascii")
    names = [ASSEMBLIES["PlayMode"] + ".TerminalMediaCaptureTests." + name for name in VIEWS[label].values()]
    return media / revision, names, list(VIEWS[label])


class CardResult(TypedDict):
    revision: str
    tests: list[str]
    sha256: dict[str, str]


def compare_card_controls(unity: Path, raw: Path, out: Path, version: str, project: Path) -> None:
    failures = []
    record: dict[str, CardResult] = {}
    for label, revision in CARD_CONTROLS.items():
        work = raw / "forms" / label
        evidence = out / "forms" / label
        evidence.mkdir(parents=True)
        results = work / "PlayMode.xml"
        log = work / "PlayMode.log"
        console = work / "console.log"
        try:
            media, names, layouts = stage_cards(work, version, revision, project / "ProjectSettings", label)
            code = run_process([str(unity), "-batchmode", "-projectPath", str(work / "p"), "-runTests",
                                "-testPlatform", "PlayMode", "-assemblyNames", ASSEMBLIES["PlayMode"], "-testFilter", ";".join(names),
                                "-testResults", str(results), "-logFile", str(log)], 600, console)
            tests = list(ET.parse(results).iter("test-case"))
            if (code or sorted(t.get("fullname", "") for t in tests) != sorted(names)
                    or any(t.get("result") != "Passed" for t in tests)):
                raise ValueError(f"Failed input controls at {revision} (exit {code})")
            if (media / "revision").read_text(encoding="ascii") != revision:
                raise ValueError("Source revision mismatch")
            hashes = {}
            for theme in layouts:
                for layout, size in (("wide", (1280, 720)), ("touch", (390, 844))):
                    name = f"{theme}-{layout}.png"
                    data = (media / "review" / name).read_bytes()
                    if theme == "palette":
                        size = (640, 360) if layout == "wide" else (397, 489)
                    media_frames.pixels(data, size)
                    hashes[name] = hashlib.sha256(data).hexdigest()
            record[label] = {"revision": revision, "tests": names, "sha256": hashes}
            (evidence / "result.json").write_text(json.dumps(record[label], indent=2) + "\n", encoding="utf-8")
        except (OSError, ValueError, RuntimeError, ET.ParseError, subprocess.SubprocessError) as error:
            failures.append(f"{label}: {error}")
        finally:
            for file in (log, results, console):
                copy_text(file, evidence / file.name)
            for frame in (work / "p/Packages" / PACKAGE / ".artifacts/media" / revision / "review").glob("*.png"):
                shutil.copyfile(frame, evidence / frame.name)
    if len(record) == len(CARD_CONTROLS):
        for view in {name for group in VIEWS.values() for name in group}:
            before, after = [record[key] for key, group in VIEWS.items() if view in group]
            if all(before["sha256"][f"{view}-{width}.png"] == after["sha256"][f"{view}-{width}.png"]
                   for width in ("wide", "touch")):
                failures.append(f"No change in {view}")
    report = {"forms": record, "errors": failures}
    (out / "forms/controls.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    if failures:
        raise ValueError(". ".join(failures))


def main() -> int:
    parser = argparse.ArgumentParser(
        description=__doc__,
        epilog="Use --github-actions by itself to read the workflow environment.",
    )
    parser.add_argument("--unity", type=Path, required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--graphics", action="store_true", help="Require rendered capture evidence")
    parser.add_argument("--t13", action="append", default=[],
                        choices=tuple(leg for legs in T13_LEGS.values() for leg in legs))
    argv = sys.argv[1:]
    if argv == ["--github-actions"]:
        try:
            argv = github_actions_args()
        except KeyError as exc:
            parser.error(f"Missing GitHub Actions environment variable {exc.args[0]}")
        except ValueError as exc:
            parser.error(str(exc))
    args = parser.parse_args(argv)
    started = time.monotonic()
    out = args.out.resolve()
    out.mkdir(parents=True, exist_ok=False)
    report: dict[str, Any] = {"requestedEditor": args.version, "graphics": args.graphics,
                              "package": PACKAGE, "t13": args.t13, "suites": {}, "errors": [], "passed": False}
    try:
        unity = args.unity.resolve(strict=True)
        version = subprocess.check_output([str(unity), "-version"], timeout=60, text=True, stderr=subprocess.STDOUT)
        if args.version not in [line.strip().lstrip("\ufeff") for line in version.splitlines()]:
            raise ValueError(f"Editor did not report the requested version {args.version}")
        report["editorVersion"] = args.version
        revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True, timeout=20).strip()
        report["commit"] = revision
        with temporary_workspace(prefix="dxt-", directory=os.getenv("RUNNER_TEMP")) as raw:
            project = prepare_profile(unity, raw / "p", raw, out)
            report["inputProfile"] = "both"
            package = create_project(project, args.version, revision, graphics=args.graphics)
            shutil.copyfile(project / "Packages/manifest.json", out / "package-manifest.json")
            media = request_media(package, args.version, args.graphics, revision)
            package_suites(unity, project, raw, out, args.graphics, report)
            copy_text(project / "Packages/packages-lock.json", out / "packages-lock.json")
            if media:
                try:
                    report["mediaFrames"] = retain_media(media, out / "media", revision)
                except (OSError, ValueError) as exc:
                    report["errors"].append(f"Publication frames: {exc}")
            if args.graphics:
                try:
                    retain_captures(package / ".artifacts/t4", out, args.version)
                except (OSError, ValueError) as exc:
                    report["errors"].append(str(exc))
            if args.t13:
                run_t13(unity, args.t13, raw, out, report["errors"])
            report["sampleAssembly"] = verify_sample_assembly(project)
            if args.graphics and args.version.startswith("6000."):
                for control in (compare_budget, compare_groups, compare_editors, compare_card_controls):
                    try:
                        control(unity, raw, out, args.version, project)
                    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as exc:
                        report["errors"].append(f"{control.__name__}: {exc}")
        report["passed"] = not report["errors"]
    except (OSError, ValueError, subprocess.SubprocessError) as exc:
        report["errors"].append(str(exc))
    finally:
        report["elapsedSeconds"] = round(time.monotonic() - started, 3)
        (out / "run.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    for error in report["errors"]:
        print(f"Unity validation: {error}", file=sys.stderr)
    return int(bool(report["errors"]))


if __name__ == "__main__":
    sys.exit(main())
