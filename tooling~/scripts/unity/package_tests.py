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
import tempfile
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

INPUT_TEST = "WallstopStudios.DxCommandTerminal.Tests.Runtime.InputHelpersDeviceTests.ModifierChordsRequireTheModifierHeld"
PAGING_CONTROL = "5dfe610f6567c09df0bd2b46a585ed41b500df17"
PAD_TEST = "WallstopStudios.DxCommandTerminal.Tests.Runtime.ShippedPadTests.ViewAndMenuToHealWithVisibleFocus"

ACTION_CONTROL = "ac8bf57be9bd5f3d9d4e6d44110ee8ac38adf9b2"
BASE_CONTROL = "e1df06d9860fe17629491cae34be23ecb08ceac9"
SELECTION_CONTROL = "a86b8b6840c6acd37c79fa9c276a651ea18d6e60"
SETTINGS_CONTROL = "663446adcd40f06d499d7c2c241b3c16a9b3b930"
WATCH_CONTROL = "ce5eefdf86675b9ff825c7a595cfc2cd921c3f56"
ROWS_CONTROL = "b02c9203092ba3d6ae0d52056dde5bb51cd42897"
LIST_CONTROL = "2c83e41d6cf96781389df14e63936abca57da1f7"
COUNT_CONTROL = "711952ca3a7d2b89578ea3783627d57dd8154184"
HUD_CONTROL = "1c6b7e7398ae7df400852fa40577fbe22b07b75a"
INK_CONTROL = "f5b9c0fb365d91d83d9711a0d1dd722b126e5f3f"
TRACE_CONTROL = "f873ebb159bb225a1eb9cf726fa99191671a99ee"
MATCH_CONTROL = "87d381397029bb3c53f0f782724406c2e9767d6f"
HOST_CONTROL = "c3bb546db0f4ca54f8128268819afef76b931882"
ACTIONS_CONTROL = "d3a0324242961797e33591eff4ac4687e5f2403b"
CARDS_CONTROL = "8f255002d1ba2e821cd1782da75698b373b0e117"
STATES_CONTROL = "219c5e34d03c55b5c28eb1e046e72b0d0610c49e"
BINDINGS_CONTROL = "2e02b097f9f8bf492206979986975f80d844e751"
RESPONSIVE_CONTROL = "079f66e5f869f310c938e1a8cadd69eaef7018c3"
SCROLL_CONTROL = "e1df06d9860fe17629491cae34be23ecb08ceac9"
CARD_CONTROLS = {
    "host": HOST_CONTROL,
    "actions": ACTIONS_CONTROL,
    "cards": CARDS_CONTROL,
    "states": STATES_CONTROL,
    "bindings": BINDINGS_CONTROL,
    "responsive": RESPONSIVE_CONTROL,
    "scroll": SCROLL_CONTROL,
}
CLIPBOARD_CLASSES = ("TextFieldCopyCutTests", "TextFieldPasteTests")
ACTION_FILTER = ASSEMBLIES["PlayMode"] + ".TerminalMediaCaptureTests.S2Review"
ACTION_TESTS = (ACTION_FILTER + "Dark", ACTION_FILTER + "Classic")
READER_TEST = ASSEMBLIES["PlayMode"] + ".TerminalActionsTests.ScreenReaderTrialMapsVisibleControls"

RENDERED_TESTS = tuple(f"{ASSEMBLIES['PlayMode']}.{name}" for name in (
    "RenderedDeviceChecks.PointerSelectsCharactersAndCopiesToSystemClipboard",
    "RenderedDeviceChecks.PointerExpandsTheErrorAndCopiesTheTrace",
    "RenderedDeviceChecks.PointerFiltersAndCollapsesWithoutLosingSeverity",
    "RenderedDeviceChecks.PointerAndNativeTextFindTheSameMatchesAsTheCommand",
    "RenderedDeviceChecks.NarrowPanelIsBottomAnchoredWithLargeControls",
    "TerminalUILifecycleTests.EmojiFallbackLoadsOnDemandAndLeavesTheSourceFontAndTextIntact",
    "TerminalSurfaceCaptureTests.CapturesEmojiAbsentFromPlatform",
    "TerminalSurfaceCaptureTests.CapturesEmojiGlyphFallback",
    "TerminalSurfaceCaptureTests.MeasuresT5RenderedLogBudget",
    "TerminalActionsTests.ImportedSampleCommandsExposeTheExpectedControls",
))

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


def read_results(path: Path, assembly: str, *, revision: str = "", rendered: bool = False) -> dict[str, int]:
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
        raise ValueError(f"{assembly} did not pass: result={root.get('result')}, cases={dict(counts)}")
    if assembly == ASSEMBLIES["PlayMode"]:
        passed = {case.get("fullname") for case in cases if case.get("result") == "Passed"}
        requirements = (INPUT_TEST,) if revision == PAGING_CONTROL else (INPUT_TEST, PAD_TEST)
        if revision == ACTION_CONTROL:
            if passed != set(ACTION_TESTS) or total != len(ACTION_TESTS):
                raise ValueError("Actions control requires exactly the two review tests")
            requirements = ACTION_TESTS
        elif rendered:
            requirements = (*requirements, READER_TEST, *RENDERED_TESTS, *ACTION_TESTS)
        for required in requirements:
            if required not in passed:
                raise ValueError(f"PlayMode lacks {required} under the Both profile")
    return {"total": total, "passed": counts["Passed"], "skipped": counts["Skipped"]}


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


def needs_reader(version: str, graphics: bool) -> bool:
    return graphics and version.startswith("6000.")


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
    # Unity compiles samples only after they move out of the tilde folder.
    shutil.copytree(package / "Samples~" / SAMPLE_FOLDER, project / "Assets/Samples" / SAMPLE_FOLDER)
    testables = [PACKAGE]
    if revision not in CARD_CONTROLS.values() and revision not in (PAGING_CONTROL, BASE_CONTROL, SELECTION_CONTROL, WATCH_CONTROL, SETTINGS_CONTROL, ROWS_CONTROL, LIST_CONTROL, COUNT_CONTROL, HUD_CONTROL, INK_CONTROL, MATCH_CONTROL, TRACE_CONTROL):
        testables.append("com.unity.inputsystem")
        # Only this disposable test project opts into InputTestFixture.
        runtime = package / "Tests/Runtime"
        definition = runtime / (ASSEMBLIES["PlayMode"] + ".asmdef")
        assembly = json.loads(definition.read_text(encoding="utf-8"))
        assembly["references"].append("Unity.InputSystem.TestFramework")
        definition.write_text(json.dumps(assembly, indent=4) + "\n", encoding="utf-8")
        shutil.copyfile(runtime / "Fixture~/ShippedPadTests.cs", runtime / "ShippedPadTests.cs")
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
    if needs_reader(version, graphics):
        dependencies["com.unity.modules.accessibility"] = "1.0.0"
        trial = package / "Tests/Runtime"
        for name in ("TerminalReaderTrial.cs", "ReaderHierarchyTests.cs"):
            shutil.copyfile(trial / "Fixture~" / name, trial / name)
        if revision != ACTION_CONTROL:
            for fixture in ("ImportedActionTests.cs", "PanelClipboard.cs"):
                shutil.copyfile(trial / "Fixture~" / fixture, trial / fixture)
            for test in CLIPBOARD_CLASSES:
                shutil.copyfile(package / "Tests/Editor" / (test + ".cs"), trial / (test + ".cs"))
    (project / "Packages/manifest.json").write_text(
        json.dumps({"dependencies": dependencies, "testables": testables}, indent=2) + "\n", encoding="utf-8")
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


def prepare_profile(unity: Path, project: Path, raw: Path, out: Path, *, input_profile: int = 2) -> Path:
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
    replacement, count = re.subn(r"(?m)^([ \t]*activeInputHandler:[ \t]*)[012]([ \t]*)$", rf"\g<1>{input_profile}\2", yaml)
    if count != 1:
        raise ValueError("The generated PlayerSettings must contain one supported activeInputHandler field")
    settings.write_text(replacement, encoding="utf-8")
    return project


def verify_devices(folder: Path) -> int:
    log = (folder / "devices.txt").read_text(encoding="utf-8-sig")
    sizes = set(re.findall(r"^start \S+ graphics=(?!Null )\S+ screen=([1-9]\d{0,4})x([1-9]\d{0,4}) ", log, re.MULTILINE))
    if len(sizes) != 1:
        raise ValueError("devices.txt must record a consistent rendered Game view size")
    width, height = sizes.pop()
    names = ("selection", "expanded", "triage", "severity", "matches", "narrow")
    seen: set[bytes] = set()
    for name in names:
        frame = folder / (name + ".png")
        try:
            rows = media_frames.pixels(frame.read_bytes(), (int(width), int(height)))
            digest = hashlib.sha256(rows).digest()
            if digest in seen:
                raise ValueError("Two different controls produced the same capture")
            seen.add(digest)
        except (OSError, ValueError) as exc:
            raise ValueError(f"{frame.name}: {exc}") from exc
    return len(names)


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
            rendered = needs_reader(report.get("editorVersion", ""), graphics)
            phase.update(read_results(xml, assembly, rendered=rendered))
            if rendered and mode == "PlayMode":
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


def find_browser() -> Path:
    for root in ("ProgramFiles", "ProgramFiles(x86)"):
        for path in ("Microsoft/Edge/Application/msedge.exe", "Google/Chrome/Application/chrome.exe"):
            folder = os.environ.get(root)
            if folder and (Path(folder) / path).is_file():
                return Path(folder) / path
    raise ValueError("No browser installed in the standard program directories")


def verify_methods(project: Path, dest: Path, output: Path) -> None:
    expected = {
        "ProfileTrialPrivateKept": True,
        "ProfileTrialPlayerKept": True,
        "ProfileTrialDeveloperRemoved": False,
        "ProfileTrialTesterRemoved": False,
        "ProfileTrialEditorRemoved": False,
        "ProfileTrialUnusedRemoved": False,
    }
    candidates = list((project / "Library/Bee").glob("artifacts/**/ManagedStripped/Assembly-CSharp.dll"))
    candidates.extend((dest / "Player").rglob("global-metadata.dat"))
    if not candidates:
        candidates.extend((dest / "Player/Build").glob("*.data"))
    results: list[dict[str, Any]] = []
    for path in candidates:
        source = path.read_bytes()
        found = {name: name.encode("ascii") in source for name in expected}
        results.append({"file": path.name, "sha256": hashlib.sha256(source).hexdigest(), "methods": found})
    (output / "methods.json").write_text(json.dumps(results, indent=2), encoding="utf-8")
    if not results or not all(item["methods"] == expected for item in results):
        raise ValueError("Release assembly lacks the two retained methods or has an unexpected root. See methods.json")


def check_release_report(report: object, version: str, platform: str) -> None:
    if not isinstance(report, dict) or report.get("error"):
        raise ValueError("Missing release report or player exception. See player-report.json")
    expected = {"Win64": "WindowsPlayer", "WebGL": "WebGLPlayer"}
    if platform not in expected or report.get("platform") != expected[platform] or report.get("version") != version:
        raise ValueError(f"Expected a {platform} release report from Unity {version}")
    for field in ("aot", "symbols", "catalog", "calls", "filtered", "playerTier", "passed"):
        if report.get(field) is not True:
            raise ValueError(f"Release player did not confirm {field}")
    if platform == "WebGL":
        browser = report.get("browserUserAgent")
        if not isinstance(browser, str) or not browser.strip():
            raise ValueError("WebGL release report missing browserUserAgent")
        clipboard = report.get("clipboard")
        if not isinstance(clipboard, str) or "did not keep" not in clipboard:
            raise ValueError("Browser without a gesture did not report a clipboard refusal")


def verify_release(unity: Path, source: Path, raw: Path, out: Path, platform: str, version: str) -> None:
    trial = ROOT / "tooling~/compat/profile-trial"
    dest = raw / platform
    project = dest / "p"
    output = out / ("profile-" + platform)
    output.mkdir()
    # Use a fresh Library so stripped assemblies cannot come from another invocation.
    for folder in ("Assets", "ProjectSettings", "Packages"):
        shutil.copytree(source / folder, project / folder)
    editor = project / "Assets/Editor"
    editor.mkdir(exist_ok=True)
    shutil.copyfile(trial / "Runtime.cs", project / "Assets/ProfileHandlers.cs")
    shutil.copyfile(trial / "Editor.cs", editor / "ProfileBuild.cs")
    if platform == "WebGL":
        plugins = project / "Assets/Plugins/WebGL"
        plugins.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(trial.parent / "player-smoke/Report.jslib.txt", plugins / "Report.jslib")

    log = dest / "build.log"
    try:
        code = run_process([str(unity), "-batchmode", "-nographics", "-projectPath", str(project),
                            "-buildTarget", platform, "-executeMethod", "DxTerminalProfileCheck.Build.Run",
                            "-dxOutput", str(dest), "-logFile", str(log)], 1100, dest / "build-console.log")
        if code or not (dest / "build.txt").exists():
            raise ValueError(f"Release job exited {code}. See {output.name}/build.log")
        result = dest / "player-report.json"
        reasons: list[str] = []
        try:
            verify_methods(project, dest, output)
        except ValueError as exc:
            reasons.append(str(exc))
        if platform == "WebGL":
            sys.path.insert(0, str(SCRIPTS / "t13"))
            from player_smoke import owned_process, run_browser

            run_browser(find_browser(), dest, 150, owned_process)
        else:
            code = run_process([str(dest / "Player/Trial.exe"), "-batchmode", "-nographics",
                                "-dxReport", str(result), "-logFile", str(dest / "player.log")], 90, dest / "native.log")
            if code:
                reasons.append(f"Standalone release exited {code}")
        try:
            check_release_report(json.loads(result.read_text(encoding="utf-8-sig")), version, platform)
        except (OSError, ValueError) as exc:
            reasons.append(str(exc))
        if reasons:
            raise ValueError(". ".join(reasons))
    finally:
        for file in (log, dest / "build-console.log", dest / "build.txt", dest / "player.log", dest / "player-report.json",
                     dest / "native.log", dest / "browser.log",
                     project / "Library/scene-check.txt", project / "Temp/DxCommandTerminalCompatibilityBake.link.xml"):
            copy_text(file, output / file.name)


def compare_action_frames(before: Path, after: Path) -> dict[str, list[str]]:
    hashes = {}
    for theme in ("dark", "classic"):
        for layout, size in (("wide", (1280, 720)), ("touch", (390, 844))):
            name = f"{theme}-{layout}.png"
            pair = [(folder / name).read_bytes() for folder in (before, after)]
            if media_frames.pixels(pair[0], size) == media_frames.pixels(pair[1], size):
                raise ValueError(f"No change in {name}")
            hashes[name] = [hashlib.sha256(data).hexdigest() for data in pair]
    return hashes


def stage_comparison(work: Path, version: str, revision: str, settings: Path) -> Path:
    archive = work / "p"
    (archive / "Assets").mkdir(parents=True)
    shutil.copytree(settings, archive / "ProjectSettings")
    package = create_project(archive, version, revision)
    fixture = package / "Tests/Runtime/Capture/TerminalSurfaceCaptureTests.cs"
    marker = "        [UnityTest]\n        public IEnumerator CapturesTerminalSmallSurface()"
    source = fixture.read_text(encoding="utf-8")
    if source.count(marker) != 1:
        raise ValueError(f"Missing surface harness at {revision}")
    method = Path(__file__).with_name("log_and_watches.cs.txt").read_text(encoding="utf-8")
    if revision == LIST_CONTROL:
        method += Path(__file__).with_name("expanded_row.cs.txt").read_text(encoding="utf-8")
    if revision in (INK_CONTROL, MATCH_CONTROL, TRACE_CONTROL):
        check = "CheckSelectedInk(scenario, collapsed.Frame.Value.Pixels, _lastOutcome.Frame.Value.Pixels, 4.5);"
        method = method.replace("// Verify the selected ink.", check)
    if revision in (COUNT_CONTROL, HUD_CONTROL, INK_CONTROL, MATCH_CONTROL, TRACE_CONTROL):
        check = "Assert.That(count.text, Is.EqualTo((previous + 1).ToString(CultureInfo.InvariantCulture)));"
        method = method.replace("// Verify the current count.", check)
    if revision in (HUD_CONTROL, INK_CONTROL, MATCH_CONTROL, TRACE_CONTROL):
        method = method.replace("// Verify reserved space.", "Assert.That(overlap, Is.False, scenario);")
    sample = "            _renderTexturesBefore = TerminalSurfaceCapture.CountRenderTextures();"
    cleanup = "            if (_renderTexturesBefore.HasValue)"
    if source.count(sample) != 1 or source.count(cleanup) != 1:
        raise ValueError(f"Missing leak assertion at {revision}")
    source = source.replace(sample, "            yield return WarmComparisonPanel();\n" + sample)
    source = source.replace(cleanup, '            yield return null;\n            ReportComparisonTextures("After");\n' + cleanup)
    fixture.write_text(source.replace(marker, method + "\n" + marker), encoding="utf-8")
    return package


def stage_settings(work: Path, version: str, revision: str, settings: Path) -> Path:
    project = work / "p"
    (project / "Assets").mkdir(parents=True)
    shutil.copytree(settings, project / "ProjectSettings")
    package = create_project(project, version, revision)
    fixture = package / "Tests/Runtime/Capture/TerminalSurfaceCaptureTests.cs"
    original = fixture.read_text(encoding="utf-8")
    code = Path(__file__).with_name("project_settings.cs.txt").read_text(encoding="utf-8")
    warm = Path(__file__).with_name("log_and_watches.cs.txt").read_text(encoding="utf-8").split("        [UnityTest]")[0]
    sample = "            _renderTexturesBefore = TerminalSurfaceCapture.CountRenderTextures();"
    marker = "        [UnityTest]\n        public IEnumerator CapturesTerminalSmallSurface()"
    cleanup = "            if (_renderTexturesBefore.HasValue)"
    if (revision not in (BASE_CONTROL, SETTINGS_CONTROL) or code.count("/* project */ false") != 1
            or any(original.count(token) != 1 for token in (marker, sample, cleanup))):
        raise ValueError("The project settings capture needs two known versions")
    code = code.replace("/* project */ false", "true" if revision == SETTINGS_CONTROL else "false")
    original = original.replace(sample, "            yield return WarmComparisonPanel();\n" + sample)
    original = original.replace(cleanup, '            yield return null;\n            ReportComparisonTextures("After");\n' + cleanup)
    fixture.write_text(original.replace(marker, warm + code + "\n" + marker), encoding="utf-8")
    return package


def settings_frames(source: Path) -> dict[str, str]:
    hashes: dict[str, str] = {}
    for width in (300, 480, 720):
        for section in ("general", "shortcut"):
            name = f"Settings-{width}-{section}.png"
            png, = list(source.glob(f"*/{name}"))
            data = json.loads(png.with_suffix(".manifest.json").read_text(encoding="utf-8-sig"))
            if (data.get("complete") is not True or data.get("png") != name or data.get("violations") != []
                    or data.get("scenario") != png.stem or data.get("logicalScale") != 1
                    or data.get("resolution") != {"width": width, "height": 616}):
                raise ValueError("Incomplete settings capture " + name)
            pixels = png.read_bytes()
            media_frames.pixels(pixels, (width, 616))
            hashes[name] = hashlib.sha256(pixels).hexdigest()
    return hashes


def compare_settings(unity: Path, raw: Path, out: Path, version: str) -> None:
    failures: list[str] = []
    pairs: dict[str, dict[str, str]] = {}
    for label, revision in (("before", BASE_CONTROL), ("after", SETTINGS_CONTROL)):
        work = raw / "config" / label
        evidence = out / "config" / label
        evidence.mkdir(parents=True)
        package = stage_settings(work, version, revision, raw / "cards/settings")
        log = work / "PlayMode.log"
        xml = work / "PlayMode.xml"
        console = work / "console.log"
        assembly = ASSEMBLIES["PlayMode"]
        name = assembly + ".TerminalSurfaceCaptureTests.CompareProjectSettings"
        try:
            code = run_process([str(unity), "-batchmode", "-projectPath", str(work / "p"), "-runTests",
                                "-testPlatform", "PlayMode", "-assemblyNames", assembly, "-testFilter", name,
                                "-testResults", str(xml), "-logFile", str(log)], 600, console)
            cases = ET.parse(xml).findall(".//test-case")
            if code or len(cases) != 1 or cases[0].get("fullname") != name or cases[0].get("result") != "Passed":
                raise ValueError(f"Project settings failed at {revision} (exit {code})")
            pairs[revision] = settings_frames(package / ".artifacts/t4")
        except (ValueError, OSError, ET.ParseError) as error:
            failures.append(f"{label}: {error}")
        finally:
            for file in (xml, log, console):
                copy_text(file, evidence / file.name)
            for file in (package / ".artifacts/t4").glob("*/Settings-*"):
                if file.is_file() and file.suffix in {".png", ".json"}:
                    shutil.copyfile(file, evidence / file.name)
    if failures:
        raise ValueError(". ".join(failures))
    if any(pairs[BASE_CONTROL][name] == pairs[SETTINGS_CONTROL][name] for name in pairs[BASE_CONTROL]):
        raise ValueError("No difference between the asset inspector and the project settings")
    (out / "config/control.json").write_text(json.dumps(pairs, indent=2) + "\n", encoding="utf-8")


def compare_log_and_watches(unity: Path, raw: Path, out: Path, version: str) -> None:
    hashes: dict[str, list[str]] = {}
    failures: list[str] = []
    controls = {"before": ROWS_CONTROL, "list": LIST_CONTROL, "count": COUNT_CONTROL, "hud": HUD_CONTROL, "ink": INK_CONTROL, "hits": MATCH_CONTROL}
    trace_hashes: dict[str, list[str]] = {}
    for label, revision in {**controls, "trace": TRACE_CONTROL}.items():
        work = raw / "appearance" / label
        evidence = out / "appearance" / label
        evidence.mkdir(parents=True)
        package = stage_comparison(work, version, revision, raw / "cards/settings")
        log = work / "PlayMode.log"
        xml = work / "PlayMode.xml"
        console = work / "console.log"
        assembly = ASSEMBLIES["PlayMode"]
        names = [assembly + ".TerminalSurfaceCaptureTests." + action for action in ["CompareLogAndWatches", "CompareClassicLogs"]]
        if revision == INK_CONTROL:
            names.append(assembly + ".TerminalSurfaceCaptureTests.EachSelectedLogLineHasAContrastingEdge")
        if revision == LIST_CONTROL:
            names.append(assembly + ".TerminalSurfaceCaptureTests.CheckExpandedVirtualRow")
        if revision == TRACE_CONTROL:
            names = [assembly + ".TerminalUIChromeTests." + method for method in (
                "HeaderMarkLeavesRoomForSearchAndTheNarrowFontProbe", "NarrowTraceActionsHaveRoomToTap",
                "TraceButtonsKeepTheirSizeAndShowTheDxFocusRing", "TraceButtonsUseReadableClassicTextAndFocusRings")]
        if revision in (MATCH_CONTROL, TRACE_CONTROL):
            names.append(assembly + ".TerminalUIChromeTests.SearchKeepsTheRowInkAndAdaptsToClassicThemeChanges")
            names.extend([assembly + ".TerminalSurfaceCaptureTests." + method
                          for method in ("CompareTraceActions", "CompareClassicTraceActions")])
        test = ";".join(names)
        try:
            code = run_process([str(unity), "-batchmode", "-projectPath", str(work / "p"), "-runTests",
                                "-testPlatform", "PlayMode", "-assemblyNames", assembly, "-testFilter", test,
                                "-testResults", str(xml), "-logFile", str(log)], 600, console)
            tests = ET.parse(xml).findall(".//test-case")
            if (code or len(tests) != len(names) or sorted(t.get("fullname", "") for t in tests) != sorted(names)
                    or any(t.get("result") != "Passed" for t in tests)):
                raise ValueError(f"Log and pinned values failed at {revision} (exit {code})")
            for theme in ("dx-dark-theme", "dx-paper-theme", "berry-smoothie-theme", "slime-theme"):
                layouts = ["selected-wide", "selected-touch", "pinned-wide", "pinned-touch", "count-wide"] if theme.startswith("dx-") else ["classic-wide", "classic-touch"]
                if theme == "dx-dark-theme":
                    layouts.extend(["volume-wide", "volume-touch"])
                layouts.extend(["hits-wide", "hits-touch"])
                if revision == TRACE_CONTROL:
                    layouts = []
                if revision in (MATCH_CONTROL, TRACE_CONTROL):
                    layouts.extend(["trace-wide", "trace-touch"])
                for layout in layouts:
                    size = (1280, 720) if layout.endswith("wide") else (390, 844)
                    name = f"{theme}-{layout}"
                    png, = (package / ".artifacts/t4").glob(f"*/{name}.png")
                    manifest = png.with_suffix(".manifest.json")
                    data = json.loads(manifest.read_text(encoding="utf-8"))
                    if not data["complete"] or data["theme"] != theme or data["png"] != png.name:
                        raise ValueError(f"Incomplete {name} at {revision}")
                    pixels = png.read_bytes()
                    media_frames.pixels(pixels, size)
                    target = trace_hashes if layout.startswith("trace-") else hashes
                    target.setdefault(name, []).append(hashlib.sha256(pixels).hexdigest())
                    if layout.startswith("selected"):
                        collapsed = png.with_name(name + "-collapsed.png").read_bytes()
                        if media_frames.pixels(collapsed, size) == media_frames.pixels(pixels, size):
                            raise ValueError(f"Missing native highlight at {revision} in {name}")
        except (ValueError, OSError, ET.ParseError) as error:
            failures.append(f"{label}: {error}")
        finally:
            for file in (log, xml, console):
                copy_text(file, evidence / file.name)
            for file in (package / ".artifacts/t4").glob("*/*-theme-*"):
                if file.is_file() and file.suffix in {".png", ".json"}:
                    shutil.copyfile(file, evidence / file.name)
    if failures:
        status = {"failed": failures, "sources": controls, "sha256": hashes}
        (out / "appearance/incomplete.json").write_text(json.dumps(status, indent=2) + "\n", encoding="utf-8")
        raise ValueError(". ".join(failures))
    if len(hashes) != 24 or any(len(series) != len(controls) for series in hashes.values()):
        raise ValueError("Missing comparison frames")
    traces = {"renders": [MATCH_CONTROL, TRACE_CONTROL], "sha256": trace_hashes}
    (out / "appearance/trace.json").write_text(json.dumps(traces, indent=2) + "\n", encoding="utf-8")
    if len(trace_hashes) != 8 or any(len(series) != 2 for series in trace_hashes.values()):
        raise ValueError("Missing trace controls")
    for key, pair in trace_hashes.items():
        if key.startswith("dx-") and pair[0] == pair[1]:
            failures.append(f"No visible header or trace change in {key}")
    result = {"renders": list(controls.values()), "sha256": hashes}
    for name, series in hashes.items():
        for token, i in (("-count-", 1), ("-pinned-", 2), ("-selected-", 3), ("-hits-", 4)):
            if token in name and series[i] == series[i + 1]:
                failures.append(f"No visible {token} change in {name}")
    (out / "appearance/control.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    if failures:
        raise ValueError(". ".join(failures))


def stage_cards(work: Path, version: str, revision: str, settings: Path, label: str) -> tuple[Path, list[str], list[str]]:
    archive = work / "p"
    (archive / "Assets").mkdir(parents=True)
    shutil.copytree(settings, archive / "ProjectSettings")
    package = create_project(archive, version, revision)
    scene = Path("Tests/Runtime/Capture/TerminalMediaCaptureTests.cs")
    fixture = Path(__file__).with_name("compare_cards.cs.txt").read_text(encoding="utf-8")
    methods = []
    layouts = []
    if label != "host":
        methods.extend(["S2ReviewDark", "S2ReviewClassic"])
        layouts.extend(["dark", "classic"])
    if label in ("host", "actions"):
        methods.append("S2Parents")
        layouts.append("parent")
        test = "Is.Null" if label == "host" else "Is.Not.Null"
        fixture = fixture.replace("// Verify the parent card.", f'Assert.That(_content.Q("ActionCard-weather"), {test});')
    if label in ("states", "bindings", "responsive", "scroll"):
        methods.append("S6Gamepad")
        layouts.append("gamepad")
    if label in ("responsive", "scroll"):
        methods.append("CompletionReview")
        layouts.append("suggestions")
    if label not in ("bindings", "responsive", "scroll"):
        fixture = fixture.replace("HasPadHints = true;", "HasPadHints = false;")
    (package / scene).write_text(fixture, encoding="utf-8")
    shutil.copyfile(ROOT / scene.with_suffix(".cs.meta"), package / scene.with_suffix(".cs.meta"))
    media = package / ".artifacts/media"
    (media / revision / "review").mkdir(parents=True)
    (media / "request").write_text(f"review\n{revision}\n", encoding="ascii")
    extra = {
        "actions": ["TerminalActionsTests.FocusTracksTheActiveCardAfterNavigationAndResize",
                    "TerminalActionsTests.GamepadDrivesFullActionsFlowOnHealWithFocusAlwaysVisible"],
        "cards": ["TerminalActionsTests.ActionCardsWrapWithoutLosingEditsOrTheArgumentRange"],
        "states": ["TerminalActionsTests.UnavailableCommandShowsReasonAndDisablesRun"],
        "bindings": ["TerminalActionsTests.GamepadHintsFollowRemappedBindingsAndLeaveWithTheController"],
        "responsive": ["TerminalWatchesTests.PinnedValuesLeaveRoomForTheWatchesTableInEveryCorner",
                       "TerminalWatchesTests.TextSizeReachesWatchReadingsAndTheSeparatePinnedOverlay",
                       "TerminalUIChromeTests.ActionsKeepsWindowControlsOnTheTabRowAndSlashRevealsLogSearch"],
        "scroll": ["TerminalUIChromeTests.NarrowTraceActionsAndWatchPinsHaveRoomToTap",
                   "TerminalActionsTests.NarrowActionsKeepTouchTargetsInsideTheCards",
                   "TerminalUISemanticTests.CompletionListScrollsPastSixRowsAndShowsDescriptions"],
    }
    tests = ["TerminalMediaCaptureTests." + name for name in methods] + extra.get(label, [])
    return media / revision, [ASSEMBLIES["PlayMode"] + "." + name for name in tests], layouts


class CardResult(TypedDict):
    revision: str
    tests: list[str]
    sha256: dict[str, str]


def compare_card_controls(unity: Path, raw: Path, out: Path, version: str) -> None:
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
            media, names, layouts = stage_cards(work, version, revision, raw / "cards/settings", label)
            code = run_process([str(unity), "-batchmode", "-projectPath", str(work / "p"), "-runTests",
                                "-testPlatform", "PlayMode", "-assemblyNames", ASSEMBLIES["PlayMode"], "-testFilter", ";".join(names),
                                "-testResults", str(results), "-logFile", str(log)], 600, console)
            tests = list(ET.parse(results).iter("test-case"))
            if (code or sorted(t.get("fullname", "") for t in tests) != sorted(names)
                    or any(t.get("result") != "Passed" for t in tests)):
                raise ValueError(f"Failed Actions tests at {revision} (exit {code})")
            if (media / "revision").read_text(encoding="ascii") != revision:
                raise ValueError("Source revision mismatch")
            hashes = {}
            for theme in layouts:
                for layout, size in (("wide", (1280, 720)), ("touch", (390, 844))):
                    name = f"{theme}-{layout}.png"
                    data = (media / "review" / name).read_bytes()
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
    for before, after, names in (
        ("host", "actions", ("parent-wide", "parent-touch")),
        ("actions", "cards", ("dark-touch", "classic-touch")),
        ("cards", "states", ("dark-wide", "classic-wide")),
        ("states", "bindings", ("gamepad-wide", "gamepad-touch")),
        ("bindings", "responsive", ("dark-touch", "gamepad-touch")),
        ("responsive", "scroll", ("dark-touch", "suggestions-touch")),
    ):
        if before not in record or after not in record:
            continue
        if all(record[before]["sha256"][name + ".png"] == record[after]["sha256"][name + ".png"] for name in names):
            failures.append(f"No visible change from {before} to {after}")
    report = {"forms": record, "errors": failures}
    (out / "forms/controls.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    if failures:
        raise ValueError(". ".join(failures))


def compare_actions(unity: Path, project: Path, raw: Path, out: Path, version: str, revision: str) -> None:
    # Reuse the clean Both settings. Only the capture test differs from the archived control.
    work = raw / "cards"
    archive = work / "p"
    evidence = out / "cards"
    evidence.mkdir()
    (archive / "Assets").mkdir(parents=True)
    shutil.copytree(work / "settings", archive / "ProjectSettings")
    package = create_project(archive, version, ACTION_CONTROL, graphics=True)
    scene = Path("Tests/Runtime/Capture/TerminalMediaCaptureTests.cs")
    fixture = project / "Packages" / PACKAGE / scene
    shutil.copyfile(fixture, package / scene)
    media = package / ".artifacts/media"
    media.mkdir(parents=True)
    (media / "request").write_text(f"all\n{ACTION_CONTROL}\n", encoding="ascii")
    log = work / "PlayMode.log"
    xml = work / "PlayMode.xml"
    console = work / "console.log"
    assembly = ASSEMBLIES["PlayMode"]
    try:
        code = run_process([str(unity), "-batchmode", "-projectPath", str(archive), "-runTests",
                            "-testPlatform", "PlayMode", "-assemblyNames", assembly, "-testFilter", ACTION_FILTER,
                            "-testResults", str(xml), "-logFile", str(log)], 600, console)
        summary = read_results(xml, assembly, revision=ACTION_CONTROL)
        if code:
            raise ValueError(f"Actions control exited {code}")
        frames = compare_action_frames(media / ACTION_CONTROL / "review", out / "media/review")
        report = {"renders": [ACTION_CONTROL, revision], "results": summary, "sha256": frames,
                  "fixture": str(scene.as_posix()), "fixtureSha256": hashlib.sha256(fixture.read_bytes()).hexdigest()}
        (evidence / "control.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    finally:
        if (media / ACTION_CONTROL / "review").is_dir():
            shutil.copytree(media / ACTION_CONTROL / "review", evidence / "before")
        for file in (log, xml, console):
            copy_text(file, evidence / file.name)


def verify_paging(unity: Path, raw: Path, out: Path, version: str) -> None:
    # Verify the precise fix from the UI branch without any ListView changes.
    revision = PAGING_CONTROL
    work = raw / "paging"
    evidence = out / "paging"
    work.mkdir()
    evidence.mkdir()
    project = prepare_profile(unity, work / "p", work, evidence)
    create_project(project, version, revision)
    log = work / "PlayMode.log"
    results = work / "PlayMode.xml"
    console = work / "console.log"
    assembly = ASSEMBLIES["PlayMode"]
    try:
        code = run_process([str(unity), "-batchmode", "-nographics", "-projectPath", str(project),
                            "-runTests", "-testPlatform", "PlayMode", "-assemblyNames", assembly,
                            "-testResults", str(results), "-logFile", str(log)], 600, console)
        summary = read_results(results, assembly, revision=revision)
        required = {"PageDownReturnsToWherePagingStarted", "AFullBufferStillFollowsNewOutput",
                    "CommandEndReturnsToTheTailAndFollowsAgain"}
        passed = {case.get("name") for case in ET.parse(results).iter("test-case") if case.get("result") == "Passed"}
        log_cases = [case for case in ET.parse(results).iter("test-case")
                     if case.get("classname", "").split(".")[-1] in ("TerminalUILogScrollTests", "TerminalUILogTailTests")]
        if (code != 0 or not required.issubset(passed) or len(log_cases) != 15
                or any(case.get("result") != "Passed" for case in log_cases)):
            raise ValueError(f"Paging control failed, exit {code}")
        (evidence / "control.json").write_text(json.dumps({"commit": revision, "results": summary}), encoding="utf-8")
    finally:
        for file in (log, results, console):
            copy_text(file, evidence / file.name)


def install_archive(directory: Path, revision: str, version: str, *, with_tests: bool = False) -> dict[str, str]:
    archive = directory / "local.zip"
    roots = ("Editor", "Fonts", "Packs", "Runtime", "Styles")
    if with_tests:
        roots += ("Tests",)
    subprocess.run(["git", "archive", "--format=zip", "-o", str(archive), revision, "--",
                    "package.json", "package.json.meta", "Samples~", *roots, *(s + ".meta" for s in roots)],
                   cwd=ROOT, check=True, timeout=90)
    with zipfile.ZipFile(archive) as package:
        package.extractall(directory / "local")
    return {
        PACKAGE: "file:../../local",
        **fixture_dependencies(version),
        "com.unity.modules.uielements": "1.0.0",
        "com.unity.modules.imageconversion": "1.0.0",
        "com.unity.modules.jsonserialize": "1.0.0",
        "com.unity.modules.imgui": "1.0.0",
        "com.unity.modules.physics": "1.0.0",
    }


def stage_setup(assets: Path) -> None:
    source = ROOT / "tooling~/compat/setup-trial"
    for name in ("FirstRunProbe.cs", "Upgrade.cs"):
        shutil.copyfile(source / name, assets / name)
    install = (ROOT / "Documentation~/install.md").read_text(encoding="utf-8")
    snippet = install.split("```csharp\n", 1)[1].split("```", 1)[0]
    (assets / "HelloGameCommand.cs").write_text(snippet, encoding="utf-8")


def setup_steps(path: Path, expected: list[str]) -> list[int]:
    lines = path.read_text(encoding="utf-8-sig").splitlines()
    if len(lines) != len(expected) or any(
        not re.fullmatch(r"[0-9]+ " + stage, line)
        for stage, line in zip(expected, lines)
    ):
        raise ValueError(f"Incomplete setup or first command: {lines!r}")
    stamps = [int(line.split()[0]) for line in lines]
    if stamps != sorted(stamps):
        raise ValueError("The first command steps must be chronological")
    return stamps


def verify_upgrade_steps(path: Path) -> None:
    setup_steps(path, ["imported", "migrated", "setup-offscreen", "configured", "playing", "submitted", "visible"])


def menu_timings(path: Path, started: int) -> dict[str, int]:
    stages = ["imported", "menu", "configured", "playing", "submitted", "visible"]
    elapsed = [stamp - started for stamp in setup_steps(path, stages)]
    if elapsed[0] < 0 or 300_000 < elapsed[-1]:
        raise ValueError(f"Expected all first-run steps in five minutes, got {elapsed} ms")
    return dict(zip(stages, elapsed))


def verify_menu(unity: Path, raw: Path, out: Path, version: str, revision: str) -> None:
    """Measure unattended setup in clean local UPM projects. This does not measure participant time or SUS."""
    results: list[dict[str, Any]] = []
    for attempt, profile in enumerate((2, 2, 2, 2, 2, 0, 1, 0), start=1):
        label = f"first-run-{attempt}"
        directory = raw / label
        evidence = out / label
        directory.mkdir()
        evidence.mkdir()
        print(f"Checking Quick start in {label}, input {profile}", flush=True)
        receipt: dict[str, Any] = {"commit": revision, "attempt": attempt, "profile": profile, "passed": False}
        results.append(receipt)
        try:
            project = prepare_profile(unity, directory / "p", directory, evidence, input_profile=profile)
            legacy_only = attempt == 8
            dependencies = install_archive(directory, revision, version, with_tests=legacy_only)
            options: dict[str, Any] = {"dependencies": dependencies}
            extra = []
            if legacy_only:
                # Keep the original seven controls and exercise a project without the optional package.
                dependencies.pop("com.unity.inputsystem")
                options["testables"] = [PACKAGE]
                extra.append("-dxNoInputPackage")
            receipt["inputPackage"] = not legacy_only
            manifest = project / "Packages/manifest.json"
            if PACKAGE in manifest.read_text(encoding="utf-8"):
                raise ValueError("The new project already has DxTerminal")
            log = directory / "editor.log"
            console = directory / "console.log"
            started = time.time_ns() // 1_000_000
            manifest.write_text(json.dumps(options) + "\n", encoding="utf-8")
            stage_setup(project / "Assets")
            try:
                code = run_process([str(unity), "-batchmode", "-projectPath", str(project), "-dxQuickStart", *extra,
                                    "-executeMethod", "FirstRun.FirstRunProbe.Setup", "-logFile", str(log)], 300, console)
                receipt["exit"] = code
            finally:
                for file in (log, console, manifest, project / "steps.txt", project / "failure.txt",
                             project / "Packages/packages-lock.json", project / "Assets/FirstRun.unity", project / "input-profile.txt",
                             project / "editor-tests.txt"):
                    copy_text(file, evidence / file.name)
                if (project / "result.png").is_file():
                    shutil.copyfile(project / "result.png", evidence / "result.png")
            if code or (project / "failure.txt").exists() or not (project / "Assets/FirstRun.unity").is_file():
                raise ValueError(f"The menu trial failed, exit {code}")
            if (evidence / "input-profile.txt").read_text(encoding="utf-8-sig") != str(profile):
                raise ValueError(f"The compiled input symbols did not match profile {profile}")
            lock = json.loads((evidence / "packages-lock.json").read_text(encoding="utf-8-sig"))["dependencies"]
            if ("com.unity.inputsystem" in lock) != receipt["inputPackage"]:
                raise ValueError("Unexpected Input System dependency")
            if legacy_only and (evidence / "editor-tests.txt").read_text(encoding="utf-8-sig") != "Tests.Editor":
                raise ValueError("Editor tests missing from the legacy-only package")
            receipt["elapsedMs"] = menu_timings(project / "steps.txt", started)
            media_frames.pixels((evidence / "result.png").read_bytes(), (1280, 720))
            receipt["passed"] = True
        except (ValueError, OSError, subprocess.SubprocessError) as exc:
            receipt["error"] = redact(str(exc))
        finally:
            (out / "first-run.json").write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")
    if failures := [entry["attempt"] for entry in results if not entry["passed"]]:
        raise ValueError(f"Quick start failed in new projects {failures}. See first-run.json")


def verify_upgrade(unity: Path, raw: Path, out: Path, version: str, revision: str) -> None:
    # The zip is git archive of package.json, Runtime.meta and Runtime at rc25.0, 95fa7c2f.
    source = ROOT / "tooling~/compat/setup-trial"
    directory = raw / "upgrade"
    evidence = out / "upgrade"
    directory.mkdir()
    evidence.mkdir()
    project = prepare_profile(unity, directory / "p", directory, evidence)
    legacy = source / "rc25.zip"
    if hashlib.sha256(legacy.read_bytes()).hexdigest() != "ebdcf59fe514d3907c05464d45493ef0c81ea5adcb76c7ac781595e21d074a1e":
        raise ValueError("Unexpected rc25 archive")
    with zipfile.ZipFile(legacy) as package:
        package.extractall(directory / "old")
    dependencies = install_archive(directory, revision, version)
    manifest = project / "Packages/manifest.json"
    assets = project / "Assets"
    for label in ("legacy", "upgrade"):
        log = directory / f"{label}.log"
        console = directory / f"{label}-console.log"
        if label == "legacy":
            dependencies[PACKAGE] = "file:../../old"
            shutil.copyfile(source / "Legacy.cs", assets / "Legacy.cs")
            flags = ["-quit", "-executeMethod", "SetupTrial.Legacy.Save"]
        else:
            dependencies[PACKAGE] = "file:../../local"
            (assets / "Legacy.cs").unlink()
            stage_setup(assets)
            flags = ["-executeMethod", "FirstRun.FirstRunProbe.Setup"]
        manifest.write_text(json.dumps({"dependencies": dependencies}) + "\n", encoding="utf-8")
        code = run_process([str(unity), "-batchmode", "-projectPath", str(project), *flags, "-logFile", str(log)], 240, console)
        for file in (log, console, manifest, assets / "FromRc25.unity", project / "Packages/packages-lock.json",
                     project / "steps.txt", project / "failure.txt", project / "migrated.json"):
            copy_text(file, evidence / f"{label}-{file.name}")
        if (project / "result.png").exists():
            shutil.copyfile(project / "result.png", evidence / "result.png")
        if code != 0 or not (assets / "FromRc25.unity").is_file():
            raise ValueError(f"{label} editor failed while testing the saved rc25 project, exit {code}")
    if not (project / "result.png").exists() or not (project / "migrated.json").exists():
        raise ValueError("No first-command result or upgrade evidence")
    verify_upgrade_steps(project / "steps.txt")
    media_frames.pixels((evidence / "result.png").read_bytes(), (1280, 720))


def save_screen_build(source: Path, bundle: Path, version: str, revision: str) -> None:
    # Only the disposable demo game crosses to the unlicensed virtual display runner.
    if not re.fullmatch("[0-9a-f]{40}", revision):
        raise ValueError("Missing screen build identity")
    # Publish a bundle only once every file and the manifest have been checked.
    with tempfile.TemporaryDirectory(dir=bundle.parent) as directory:
        stage = Path(directory) / "player"
        stage.mkdir()
        allowed = {"Game.x86_64", "UnityPlayer.so", "UnityCrashHandler64", "libdecor-0.so.0", "libdecor-cairo.so"}
        payload: dict[str, str] = {}
        target = stage / "linux.zip"
        with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED, compresslevel=2) as archive:
            for file in sorted(source.rglob("*")):
                if not file.is_file():
                    continue
                name = file.relative_to(source).as_posix()
                if "DoNotShip" in name or "DontShip" in name or file.suffix.lower() in {".pdb", ".mdb", ".log"}:
                    continue
                if file.is_symlink() or not file.resolve().is_relative_to(source.resolve()):
                    raise ValueError("Unexpected game file")
                if name not in allowed and not name.startswith(("Game_Data/", "MonoBleedingEdge/")):
                    raise ValueError(f"Unexpected build output {name}")
                payload[name] = hashlib.sha256(file.read_bytes()).hexdigest()
                archive.write(file, name)
        for name in ("Game.x86_64", "UnityPlayer.so", "Game_Data/Managed/Assembly-CSharp.dll",
                     "Game_Data/Managed/WallstopStudios.DxCommandTerminal.dll"):
            if name not in payload:
                raise ValueError(f"Missing player file {name}")
        digest = hashlib.sha256(target.read_bytes()).hexdigest()
        data = {"sha": revision, "version": version, "files": payload, "digest": digest}
        (stage / "build.json").write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
        stage.rename(bundle)


def verify_screen(unity: Path, project: Path, raw: Path, out: Path, version: str, revision: str) -> None:
    # This is the final check on the disposable editor project. Keep the production
    # profile proof isolated and reuse the imported package and Library here.
    dest = raw / "screen"
    dest.mkdir()
    evidence = out / "screen"
    evidence.mkdir()
    trial = ROOT / "tooling~/compat/screen-trial"
    editor = project / "Assets/Editor"
    editor.mkdir(exist_ok=True)
    shutil.copyfile(trial / "ScreenTrial.cs", project / "Assets/ScreenTrial.cs")
    shutil.copyfile(trial / "Build.cs", editor / "BuildScreenTrial.cs")
    manifest = project / "Packages/manifest.json"
    data = json.loads(manifest.read_text(encoding="utf-8-sig"))
    data["dependencies"]["com.unity.modules.screencapture"] = "1.0.0"
    manifest.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
    try:
        code = run_process([str(unity), "-batchmode", "-nographics", "-projectPath", str(project),
                            "-buildTarget", "Linux64", "-executeMethod", "DxTerminalScreenTrial.Build.Run",
                            "-dxOutput", str(dest), "-logFile", str(dest / "build.log")], 450, dest / "build-console.log")
        if code or not (dest / "screen-build.txt").is_file():
            raise ValueError(f"Menu scene build exited {code}")
        bundle = out.with_name(out.name + "-game")
        save_screen_build(dest / "Player", bundle, version, revision)
        shutil.copyfile(bundle / "build.json", evidence / "build.json")
    finally:
        for filename in ("build.log", "build-console.log", "screen-build.txt"):
            copy_text(dest / filename, evidence / filename)


def verify_pipeline(unity: Path, project: Path, raw: Path, out: Path) -> None:
    evidence = out / "pipeline"
    evidence.mkdir()
    trial = project / "Library/trial"
    trial.mkdir()
    scripts = ROOT / "tooling~/compat/pipeline-trial"
    editor = project / "Assets/Editor"
    editor.mkdir(exist_ok=True)
    shutil.copyfile(SCRIPTS / "mcp/DxTerminalTestRunReporter.cs.txt", editor / "DxTerminalTestRunReporter.cs")
    shutil.copyfile(scripts / "PipelineTrial.cs", editor / "PipelineTrial.cs")
    manifest = project / "Packages/manifest.json"
    data = json.loads(manifest.read_text(encoding="utf-8"))
    data["dependencies"]["com.unity.pipeline"] = "0.8.0-exp.1"
    manifest.write_text(json.dumps(data, indent=2), encoding="utf-8")
    config = project / "ProjectSettings/Packages/com.unity.pipeline/EditorPipelineConfig.json"
    config.parent.mkdir(parents=True, exist_ok=True)
    config.write_text(json.dumps({"m_AutoStart": False, "m_EvalTelemetryEnabled": False}), encoding="utf-8")
    log = raw / "pipeline-editor.log"
    console = raw / "pipeline-console.log"
    output = raw / "pipeline-node.log"
    command = [str(unity), "-batchmode", "-nographics", "-projectPath", str(project),
               "-logFile", str(log), "-executeMethod", "DxTerminalDevTools.PipelineTrial.Main"]
    try:
        with console.open("wb") as stream, subprocess.Popen(
            command, cwd=ROOT, stdout=stream, stderr=subprocess.STDOUT,
            env={k: v for k, v in os.environ.items() if k not in {"UNITY_SERIAL", "UNITY_EMAIL", "UNITY_PASSWORD"}},
        ) as process:
            try:
                limit = time.monotonic() + 240
                while not (trial / "ready").is_file():
                    if process.poll() is not None or limit <= time.monotonic():
                        raise ValueError(f"Pipeline did not initialize, editor exit {process.poll()}")
                    time.sleep(0.1)
                code = run_process(["node", str(scripts / "trial.mjs"), str(project)], 145, output)
                if code:
                    raise ValueError(f"Bridge trial failed with exit {code}")
                if process.wait(timeout=60):
                    raise ValueError("Pipeline editor failed to close cleanly")
            finally:
                if process.poll() is None:
                    (trial / "done").touch()
                    try:
                        process.wait(timeout=25)
                    except subprocess.TimeoutExpired:
                        process.kill()
                        process.wait(timeout=30)
    finally:
        for source in (log, console, output, trial / "controls.json", project / "Packages/packages-lock.json"):
            if source.is_file():
                copy_text(source, evidence / source.name)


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
            media = package / ".artifacts/media"
            if args.graphics:
                shutil.copytree(project / "ProjectSettings", raw / "cards/settings")
                media.mkdir(parents=True)
                (media / "request").write_text(f"all\n{revision}\n", encoding="ascii")
            package_suites(unity, project, raw, out, args.graphics, report)
            copy_text(project / "Packages/packages-lock.json", out / "packages-lock.json")
            if args.graphics:
                try:
                    if (media / revision).is_dir():
                        shutil.copytree(media / revision, out / "media")
                    frames = media_frames.verify(out / "media", "all", revision)
                    report["mediaFrames"] = len(frames)
                except (OSError, ValueError) as exc:
                    report["errors"].append(f"Publication frames: {exc}")
                try:
                    shutil.copytree(project / "DeviceEvidence", out / "devices")
                    report["deviceFrames"] = verify_devices(out / "devices")
                except (OSError, ValueError) as exc:
                    report["errors"].append(f"Device evidence: {exc}")
                try:
                    retain_captures(package / ".artifacts/t4", out, args.version)
                except (OSError, ValueError) as exc:
                    report["errors"].append(str(exc))
            if args.t13:
                run_t13(unity, args.t13, raw, out, report["errors"])
            if args.version == "2022.3.45f1":
                verify_paging(unity, raw, out, args.version)
            report["sampleAssembly"] = verify_sample_assembly(project)
            if args.graphics and (project / "Library/ScriptAssemblies/WallstopStudios.DxCommandTerminal.Editor.dll").is_file():
                for check, action in (
                    ("Log and pinned values", lambda: compare_log_and_watches(unity, raw, out, args.version)),
                    ("Actions and controls", lambda: compare_card_controls(unity, raw, out, args.version)),
                    ("Project settings", lambda: compare_settings(unity, raw, out, args.version)),
                    ("Linux player build", lambda: verify_screen(unity, project, raw, out, args.version, revision)),
                ):
                    try:
                        action()
                    except (OSError, ValueError, subprocess.SubprocessError, RuntimeError) as exc:
                        report["errors"].append(f"{check}: {exc}")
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
