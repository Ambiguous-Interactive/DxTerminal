"""Run the committed UPM package in an isolated, already-licensed Unity Editor."""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
from typing import Any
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
        raise ValueError(f"{assembly} did not pass: result={root.get('result')}, cases={dict(counts)}")
    if assembly == ASSEMBLIES["PlayMode"]:
        for required in (INPUT_TEST, PAD_TEST, SAMPLE_TEST):
            results = [case.get("result") for case in cases if case.get("fullname") == required]
            if results != ["Passed"]:
                raise ValueError(f"Expected one pass for {required} under the Both profile, got {results}")
    return {"total": total, "passed": counts["Passed"], "skipped": counts["Skipped"]}


def needs_reader_trial(version: str, graphics: bool) -> bool:
    return graphics and version == "6000.5.2f1" and os.environ.get("DX_PLAYER_INPUT") == "true"


def verify_reader(xml: Path, path: Path) -> None:
    name = ASSEMBLIES["PlayMode"] + ".TerminalActionsTests.ScreenReaderTrialMapsVisibleControls"
    try:
        records = ET.parse(xml).iter("test-case")
        fields = json.loads(path.read_bytes())
    except (OSError, ET.ParseError, ValueError) as exc:
        raise ValueError("No readable accessibility evidence") from exc
    if [e.get("result") for e in records if e.get("fullname") == name] != ["Passed"]:
        raise ValueError("Expected one passing reader test")
    if not isinstance(fields, dict) or fields.get("version") != "6000.5.2f1":
        raise ValueError("Wrong reader version")
    for key in ("width", "height", "frequency"):
        if type(fields.get(key)) is not int or fields[key] <= 0:
            raise ValueError(f"Invalid reader field {key}")
    ticks = fields.get("ticks")
    if (not isinstance(ticks, list) or len(ticks) != 1000 or not any(ticks)
            or any(type(t) is not int or t < 0 for t in ticks)):
        raise ValueError("Invalid reader samples")
    total = fields.get("allocationBytes")
    control = fields.get("allocationControl")
    if (type(fields.get("allocationSamples")) is not int or fields["allocationSamples"] != 1000
            or type(total) is not int or type(control) is not int
            or not ((total == -1 and control == -1) or (total >= 0 and control >= 2048))):
        raise ValueError("Invalid reader allocation control")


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
        if graphics:
            # git archive records its source commit in the ZIP comment. The disposable
            # Unity project has no .git directory for the capture fixture to query.
            if source.comment != revision.encode("ascii") or not re.fullmatch("[0-9a-f]{40}", revision):
                raise ValueError(f"Capture source archive does not match commit {revision}")
            (project / ".dxt-capture-revision").write_text(revision + "\n", encoding="ascii")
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
    if needs_reader_trial(version, graphics):
        dependencies["com.unity.modules.accessibility"] = "1.0.0"
        for name in ("TerminalReaderTrial.cs", "ReaderHierarchyTests.cs"):
            shutil.copyfile(SCRIPTS.parent / "compat/accessibility-trial" / name, runtime / name)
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


def request_media(package: Path, version: str, graphics: bool, revision: str) -> Path | None:
    if not graphics or not version.startswith("6000."):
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


def retain_captures(captures: Path, out: Path, version: str, revision: str) -> None:
    required = {
        "CapturesTerminalSmallSurface",
        "CapturesLightThemeSurface",
        "CapturesDarkThemeSurface",
    }
    manifests: list[Path] = []
    for file in captures.glob("*/*"):
        if file.suffix not in (".json", ".png") or not file.is_file():
            continue
        target = out / "captures" / file.relative_to(captures)
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(file, target)
        if file.name.endswith(".manifest.json"):
            manifests.append(target)

    # Preserve all PNGs and diagnostics even if the first manifest fails.
    verified: set[str] = set()
    for file in manifests:
        data = json.loads(file.read_text(encoding="utf-8-sig"))
        if not isinstance(data, dict) or data.get("revision") != revision:
            raise ValueError(f"{file.name} must identify capture revision {revision}")
        scenario = file.name.removesuffix(".manifest.json")
        if scenario in required:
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
            if mode == "PlayMode" and needs_reader_trial(report.get("editorVersion", ""), graphics):
                verify_reader(xml, project / "Library/reader.json")
                phase["readerTrial"] = True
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
            if mode == "PlayMode" and needs_reader_trial(report.get("editorVersion", ""), graphics):
                copy_text(project / "Library/reader.json", out / "reader.json")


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


def install_archive(directory: Path, revision: str, version: str, *, with_tests: bool = False) -> dict[str, str]:
    archive = directory / "local.zip"
    roots = ("Editor", "Fonts", "Packs", "Runtime", "Styles")
    if with_tests:
        roots += ("Tests",)
    subprocess.run(["git", "archive", "--format=zip", "-o", str(archive), revision, "--",
                    "package.json", "package.json.meta", "Samples~", *roots, *(s + ".meta" for s in roots)],
                   cwd=ROOT, check=True, timeout=90)
    with zipfile.ZipFile(archive) as package:
        if package.comment.decode("ascii") != revision or package.testzip() is not None:
            raise ValueError("Archive is corrupt or from the wrong revision")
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


def stage_setup(assets: Path, *, historical: bool = False) -> None:
    source = ROOT / "tooling~/compat/setup-trial"
    if historical:
        # Exercise the Add Component instructions from the pre-menu package.
        shutil.copyfile(source / "component.cs.txt", assets / "FirstRunProbe.cs")
    else:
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


def menu_timings(path: Path, started: int, creation: str = "menu") -> dict[str, int]:
    stages = ["imported", creation, "configured", "playing", "submitted", "visible"]
    elapsed = [stamp - started for stamp in setup_steps(path, stages)]
    if elapsed[0] < 0 or 300_000 < elapsed[-1]:
        raise ValueError(f"Expected all first-run steps in five minutes, got {elapsed} ms")
    return dict(zip(stages, elapsed))


STUDY_CONTROL = "f3d775f08f9d516891e8a33e1892166e32c3d034"


def setup_plan(revision: str):
    for pair in range(1, 6):
        for historical in ((True, False) if pair % 2 else (False, True)):
            yield "embedded", STUDY_CONTROL if historical else revision, pair, 2
    for attempt, profile in enumerate((2, 2, 2, 2, 2, 0, 1, 0), start=1):
        yield "local", revision, attempt, profile


def verify_menu(unity: Path, raw: Path, out: Path, version: str, primary: str) -> None:
    """Unattended same-layout controls. No participant data or SUS scores."""
    results: list[dict[str, Any]] = []
    for layout, revision, attempt, profile in setup_plan(primary):
        embedded = layout == "embedded"
        historical = revision == STUDY_CONTROL
        creation = "component" if historical else "menu"
        label = f"{layout}-{creation}-{attempt}"
        directory = raw / label
        evidence = out / label
        directory.mkdir()
        evidence.mkdir()
        print(f"Checking Quick start in {label}, input {profile}", flush=True)
        receipt: dict[str, Any] = {"commit": revision, "attempt": attempt, "profile": profile, "passed": False}
        receipt.update(label=label, layout=layout, creation=creation)
        results.append(receipt)
        try:
            project = prepare_profile(unity, directory / "p", directory, evidence, input_profile=profile)
            legacy_only = attempt == 8
            dependencies = install_archive(directory, revision, version, with_tests=legacy_only)
            receipt["archiveSha256"] = hashlib.sha256((directory / "local.zip").read_bytes()).hexdigest()
            if embedded:
                del dependencies[PACKAGE]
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
            receipt["startMs"] = started
            if embedded:
                (directory / "local").rename(project / "Packages" / PACKAGE)
            manifest.write_text(json.dumps(options) + "\n", encoding="utf-8")
            stage_setup(project / "Assets", historical=historical)
            command = project / "Assets/HelloGameCommand.cs"
            receipt["snippetSha256"] = hashlib.sha256(command.read_bytes()).hexdigest()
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
            if (evidence / "input-profile.txt").read_text(encoding="utf-8-sig") != str(profile):
                raise ValueError(f"The compiled input symbols did not match profile {profile}")
            lock = json.loads((evidence / "packages-lock.json").read_text(encoding="utf-8-sig"))["dependencies"]
            if json.loads((evidence / "manifest.json").read_text(encoding="utf-8-sig")) != options:
                raise ValueError("The manifest changed during the setup trial")
            for field, name in (("manifestSha256", "manifest.json"), ("lockSha256", "packages-lock.json")):
                receipt[field] = hashlib.sha256((evidence / name).read_bytes()).hexdigest()
            path = "file:" + PACKAGE if embedded else "file:../../local"
            if lock.get(PACKAGE) != {"source": layout, "version": path, "depth": 0, "dependencies": {}}:
                raise ValueError("The resolved package is not installed in the trial layout")
            if ("com.unity.inputsystem" in lock) != receipt["inputPackage"]:
                raise ValueError("Unexpected Input System dependency")
            if legacy_only and (evidence / "editor-tests.txt").read_text(encoding="utf-8-sig") != "Tests.Editor":
                raise ValueError("Editor tests missing from the legacy-only package")
            if code or (project / "failure.txt").exists() or not (project / "Assets/FirstRun.unity").is_file():
                raise ValueError(f"The {creation} trial failed, exit {code}")
            receipt["elapsedMs"] = menu_timings(project / "steps.txt", started, creation)
            media_frames.pixels((evidence / "result.png").read_bytes(), (1280, 720))
            receipt["passed"] = True
        except (ValueError, OSError, subprocess.SubprocessError) as exc:
            receipt["error"] = redact(str(exc))
        finally:
            (out / "paired.json").write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")
    if failures := [entry["label"] for entry in results if not entry["passed"]]:
        raise ValueError(f"Quick start failed in {failures}. See paired.json")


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


def setup_primary(revision: str) -> str:
    def git(*args: str) -> str:
        return subprocess.check_output(["git", *args], cwd=ROOT, text=True, timeout=60).strip()
    primary, control = git("rev-parse", revision + "^1", revision + "^2").splitlines()
    if control != STUDY_CONTROL or primary == control:
        raise ValueError("Expected the pre-menu control as the second commit parent")
    changed = set(git("diff", "--name-only", primary, revision).splitlines())
    allowed = {
        ".github/workflows/unity-tests.yml",
        "tooling~/compat/accessibility-trial/ReaderHierarchyTests.cs",
        "tooling~/compat/accessibility-trial/TerminalReaderTrial.cs",
        "tooling~/compat/screen-trial/Build.cs",
        "tooling~/compat/screen-trial/ScreenTrial.cs",
        "tooling~/compat/screen-trial/desktop.py",
        "tooling~/compat/screen-trial/replay.sh",
        "tooling~/compat/screen-trial/winapi.py",
        "tooling~/compat/screen-trial/windows.py",
        "tooling~/compat/setup-trial/FirstRunProbe.cs",
        "tooling~/compat/setup-trial/Legacy.cs",
        "tooling~/compat/setup-trial/Upgrade.cs",
        "tooling~/compat/setup-trial/component.cs.txt",
        "tooling~/compat/setup-trial/rc25.zip",
        "tooling~/scripts/unity/package_tests.py",
    }
    if changed != allowed:
        raise ValueError("Unexpected edits outside the diagnostic fixtures")
    return primary


def save_screen_build(source: Path, bundle: Path, version: str, revision: str, windows: bool) -> None:
    # Only the disposable demo game crosses to the unlicensed virtual display runner.
    if not re.fullmatch("[0-9a-f]{40}", revision):
        raise ValueError("Missing screen build identity")
    # Publish a bundle only once every file and the manifest have been checked.
    with tempfile.TemporaryDirectory(dir=bundle.parent) as directory:
        stage = Path(directory) / "player"
        stage.mkdir()
        allowed = {"Game.x86_64", "UnityPlayer.so", "UnityCrashHandler64", "libdecor-0.so.0", "libdecor-cairo.so"}
        if windows:
            allowed = {"Game.exe", "UnityPlayer.dll", "UnityCrashHandler64.exe", "D3D12/D3D12Core.dll", "dstorage.dll", "dstoragecore.dll"}
        payload: dict[str, str] = {}
        target = stage / ("windows.zip" if windows else "linux.zip")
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
        required = ("Game.exe", "UnityPlayer.dll") if windows else ("Game.x86_64", "UnityPlayer.so")
        for name in (*required, "Game_Data/Managed/Assembly-CSharp.dll",
                     "Game_Data/Managed/WallstopStudios.DxCommandTerminal.dll"):
            if name not in payload:
                raise ValueError(f"Missing player file {name}")
        digest = hashlib.sha256(target.read_bytes()).hexdigest()
        data = {"sha": revision, "version": version, "files": payload, "digest": digest}
        (stage / "build.json").write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
        stage.rename(bundle)


def install_keyboard_input(package: Path) -> None:
    source = package / "Runtime/CommandTerminal/UI/TerminalUI.cs"
    data = source.read_bytes()
    anchor = b"            ResetWindowIdempotent(viewport, Screen.safeArea, screenSize, keyboard);"
    if data.count(anchor) != 1:
        raise ValueError("Unexpected keyboard input source")
    prefix = (
        b'            if (System.AppDomain.CurrentDomain.GetData("DxTerminal.ScreenTrial.Keyboard") is Rect inset)\r\n'
        b"            {\r\n                keyboard = inset;\r\n            }\r\n"
    )
    source.write_bytes(data.replace(anchor, prefix + anchor))


def verify_screen(unity: Path, project: Path, raw: Path, out: Path, version: str, revision: str, windows: bool) -> None:
    # This is the final check on the disposable editor project. Keep the production
    # profile proof isolated and reuse the imported package and Library here.
    name = "windows" if windows else "linux"
    stamp = project / ".dxt-capture-revision"
    if stamp.read_text(encoding="ascii").strip() != revision:
        raise ValueError("Input fixture and capture source differ")
    if windows:
        duplicate = raw / "w"
        for part in ("Assets", "Packages", "ProjectSettings"):
            shutil.copytree(project / part, duplicate / part, ignore=shutil.ignore_patterns(".artifacts"))
        shutil.copyfile(stamp, duplicate / stamp.name)
        project = duplicate
    dest = raw / name
    dest.mkdir()
    evidence = out / name
    evidence.mkdir()
    trial = ROOT / "tooling~/compat/screen-trial"
    editor = project / "Assets/Editor"
    editor.mkdir(exist_ok=True)
    # Only the disposable input driver uses a simulated keyboard. Set the single platform reading
    # before layout. A second layout call after LateUpdate hides the key row during pointer capture.
    install_keyboard_input(project / "Packages" / PACKAGE)
    shutil.copyfile(trial / "ScreenTrial.cs", project / "Assets/ScreenTrial.cs")
    shutil.copyfile(trial / "Build.cs", editor / "BuildScreenTrial.cs")
    manifest = project / "Packages/manifest.json"
    data = json.loads(manifest.read_text(encoding="utf-8-sig"))
    data["dependencies"]["com.unity.modules.screencapture"] = "1.0.0"
    manifest.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
    try:
        code = run_process([str(unity), "-batchmode", "-nographics", "-projectPath", str(project),
                            "-buildTarget", "Win64" if windows else "Linux64", "-executeMethod", "DxTerminalScreenTrial.Build.Run",
                            "-dxOutput", str(dest), "-logFile", str(dest / "build.log")], 450, dest / "build-console.log")
        if code or not (dest / "screen-build.txt").is_file():
            raise ValueError(f"Menu scene build exited {code}")
        bundle = out.with_name(out.name + "-" + name)
        expected = "StandaloneWindows64" if windows else "StandaloneLinux64"
        if not (dest / "screen-build.txt").read_text(encoding="utf-8-sig").startswith(expected + " Mono Low "):
            raise ValueError("Wrong input player platform")
        save_screen_build(dest / "Player", bundle, version, revision, windows)
        shutil.copyfile(bundle / "build.json", evidence / "build.json")
    finally:
        for filename in ("build.log", "build-console.log", "screen-build.txt"):
            copy_text(dest / filename, evidence / filename)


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
                    retain_captures(package / ".artifacts/t4", out, args.version, revision)
                except (OSError, ValueError) as exc:
                    report["errors"].append(str(exc))
            if args.t13:
                run_t13(unity, args.t13, raw, out, report["errors"])
            report["sampleAssembly"] = verify_sample_assembly(project)
            if os.environ.get("DX_PLAYER_INPUT") == "true":
                if not media or not report["sampleAssembly"] or args.version != "6000.5.2f1" or not args.graphics:
                    raise ValueError("Missing required Unity 6 input fixtures")
                for name in ("TerminalReaderTrial.cs", "ReaderHierarchyTests.cs"):
                    (package / "Tests/Runtime" / name).unlink()
                staged = project / "Packages/manifest.json"
                content = json.loads(staged.read_bytes())
                if content["dependencies"].pop("com.unity.modules.accessibility") != "1.0.0":
                    raise ValueError("Unexpected reader dependency")
                staged.write_text(json.dumps(content, indent=2) + "\n", encoding="utf-8")
                primary = setup_primary(revision)
                report["setupPrimary"] = primary
                for exercise in (verify_menu, verify_upgrade):
                    try:
                        exercise(unity, raw, out, args.version, primary)
                    except (OSError, ValueError, subprocess.SubprocessError) as exc:
                        report["errors"].append(f"{exercise.__name__}: {exc}")
                for windows in (True, False):
                    try:
                        verify_screen(unity, project, raw, out, args.version, revision, windows)
                    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as exc:
                        report["errors"].append(f"Desktop build (windows={windows}): {exc}")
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
