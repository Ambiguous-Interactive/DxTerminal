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
    if [git("rev-parse", primary + suffix) for suffix in ("^^", "^", "")] != list(HEADER_REFS.values()):
        raise ValueError("Header sources changed")
    changed = set(git("diff", "--name-only", primary, revision).splitlines())
    allowed = {".github/workflows/unity-tests.yml", "tooling~/scripts/unity/package_tests.py"}
    allowed.add("tooling~/scripts/unity/HeaderTrial.cs.txt")
    allowed.add("tooling~/scripts/unity/ReplayControls.cs.txt")
    if git("rev-parse", revision + "^3", revision + "^3^").splitlines() != [REPLAY_HEAD, REPLAY_BASE]:
        raise ValueError("Unexpected sidebar parents")
    allowed.update("tooling~/compat/setup-trial/" + name for name in (
        "component.cs.txt", "FirstRunProbe.cs", "Upgrade.cs", "Legacy.cs", "rc25.zip"))
    if changed != allowed:
        raise ValueError("The setup trial must preserve the original package sources")
    return primary


REPLAY_BASE = "3b9b29e35928d2252596a6e29ada65cdc72c3845"
REPLAY_HEAD = "5052dee4bff7f95f98e6fb5e472e93808bdd1256"
REPLAY_SHA = "ca4ff936265a023efccfdb8d3743eaa6b91f48bf54a5283ed0caa416c6cbc0ca"
REPLAY_CASES = [ASSEMBLIES["PlayMode"] + ".TerminalActionsTests." + method for method in ("ReplayWide", "ReplayPhone")]


SIDEBAR_CASES = [
    *REPLAY_CASES,
    *(ASSEMBLIES["PlayMode"] + ".TerminalActionsTests." + name for name in (
        "LongActionGroupsKeepTheirCountsInsideTheSidebar", "NarrowActionsKeepTouchTargetsInsideTheCards",
        "ProjectGroupNamedRecentKeepsItsOtherCommandsAfterRun", "ReplayingAnActionKeepsFocusAndOtherRecentEdits",
        "GamepadDrivesFullActionsFlowOnHealWithFocusAlwaysVisible", "ImportedSampleCommandsExposeTheExpectedControls",
        "SmallWindowKeepsGamepadFocusAboveTheHints")),
    ASSEMBLIES["PlayMode"] + ".ShippedPadTests.ViewAndMenuToHealWithVisibleFocus",
    ASSEMBLIES["PlayMode"] + ".TerminalUISemanticTests.NarrowCompletionKeepsAFullTouchRowAndTheActiveArgumentWhenResized",
]


def replay_case(project: Path, version: str, ref: str, *, prepare: bool) -> None:
    if version != "6000.5.2f1" or ref not in (REPLAY_BASE, REPLAY_HEAD):
        raise ValueError("Unexpected replay source")
    package = create_project(project, version, ref, graphics=True) if prepare else project / "Packages" / PACKAGE
    source = Path(__file__).with_name("ReplayControls.cs.txt")
    if hashlib.sha256(source.read_bytes()).hexdigest() != REPLAY_SHA:
        raise ValueError("Different replay fixture")
    dest = package / "Tests/Runtime/ReplayControls.cs"
    if dest.exists():
        raise ValueError("Replay fixture already present")
    shutil.copyfile(source, dest)


def replay_report(project: Path, out: Path, label: str, xml: Path, revision: str) -> dict[str, str]:
    directory = out / label
    directory.mkdir(parents=True, exist_ok=True)
    results = project / "ReplayControls"
    sizes = {"wide": (1280, 720), "phone": (390, 844), "wide-groups": (1280, 720), "phone-groups": (390, 844)}
    missing = []
    for name in sizes:
        for ext in ("txt", "png"):
            path = results / (name + "." + ext)
            if path.is_file() and not path.is_symlink():
                shutil.copyfile(path, directory / path.name)
            else:
                missing.append(path.name)
    if missing:
        raise ValueError(f"Missing replay evidence from the current run: {missing}")
    seen: list[str] = []
    cases = list(ET.parse(xml).iter("test-case"))
    for test in cases:
        key = test.get("fullname", "")
        if key in REPLAY_CASES:
            if test.get("result") != "Passed":
                raise ValueError(f"Unsuccessful replay case: {key}")
            seen.append(key)
    if sorted(seen) != sorted(REPLAY_CASES):
        raise ValueError(f"Missing or duplicate successful replay case in {label}")
    if {"before": REPLAY_BASE, "after": REPLAY_HEAD}.get(label) != revision:
        raise ValueError("Unexpected group source")
    if sorted(t.get("fullname", "") for t in cases if t.get("result") == "Passed") != sorted(SIDEBAR_CASES) or len(cases) != len(SIDEBAR_CASES):
        raise ValueError("Incomplete group, pad or touch coverage")
    choice = "named=1 active=1 accessible=True"
    expected = "runs=2 retained=True focused=True field=True value=True"
    hashes = {}
    for name, size in sizes.items():
        trace = (directory / (name + ".txt")).read_text(encoding="utf-8-sig")
        if trace != (choice if name.endswith("-groups") else expected + " visible=True"):
            raise ValueError(f"{label} {name} replay differs: {trace}")
        data = (directory / (name + ".png")).read_bytes()
        hashes[name] = hashlib.sha256(media_frames.pixels(data, size)).hexdigest()
    record = {"ref": revision, "fixture": REPLAY_SHA, "cases": seen, "pixels": hashes}
    (directory / "result.json").write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
    return hashes


def verify_sidebar(unity: Path, raw: Path, out: Path, version: str, project: Path, errors: list[str]) -> None:
    evidence = out / "replay"
    frames = {}
    for label, ref in (("before", REPLAY_BASE), ("after", REPLAY_HEAD)):
        work = raw / ("sidebar-" + label)
        trial = work / "p"
        target = evidence / label
        target.mkdir(parents=True)
        xml, log, console = work / "PlayMode.xml", work / "PlayMode.log", work / "console.log"
        try:
            (trial / "Assets").mkdir(parents=True)
            shutil.copytree(project / "ProjectSettings", trial / "ProjectSettings")
            replay_case(trial, version, ref, prepare=True)
            status = run_process([str(unity), "-batchmode", "-projectPath", str(trial), "-runTests",
                                  "-testPlatform", "PlayMode", "-assemblyNames", ASSEMBLIES["PlayMode"],
                                  "-testFilter", ";".join(SIDEBAR_CASES), "-testResults", str(xml),
                                  "-logFile", str(log)], 600, console)
            frames[label] = replay_report(trial, evidence, label, xml, ref)
            if status != 0 or not log.stat().st_size:
                raise ValueError(f"Exit {status} or no editor log")
        except (OSError, ValueError, RuntimeError, subprocess.SubprocessError, ET.ParseError) as exc:
            errors.append(f"Sidebar {label}: {exc}")
        finally:
            for path in (xml, log, console):
                copy_text(path, target / path.name)
    if len(frames) == 2:
        for name in ("phone", "wide"):
            if frames["before"][name] == frames["after"][name]:
                errors.append(f"The {name} sidebar did not change")


HEADER_REFS = {
    "base": "c677102f28000ad218ca080fe10f59fd1595ff3e",
    "before": "467501cd138275a4018048dfd2fc2716234a42ef",
    "after": "d8889aea21ae7d019bc0d261744a40ddb52b9b3c",
}
HEADER_CASES = [ASSEMBLIES["PlayMode"] + ".TerminalUIChromeTests.MeasureClassicHeader" + size for size in ("Wide", "Narrow")]


def stage_header(package: Path, ref: str) -> None:
    root = package / "Tests/Runtime"
    script = Path(__file__).with_name("HeaderTrial.cs.txt").read_text(encoding="utf-8")
    if hashlib.sha256(script.encode()).hexdigest() != "e2903f839a71528c29eebb8528757b07c7aade112072d6a35a127adb59a98364":
        raise ValueError("Unexpected header probe")
    if ref not in HEADER_REFS.values():
        raise ValueError("Unexpected header revision")
    for suffix in (".uss", ".uss.meta"):
        path = root / ("HeaderColorOverrides" + suffix)
        expected = subprocess.check_output(["git", "show", HEADER_REFS["after"] + ":Tests/Runtime/" + path.name], cwd=ROOT, timeout=30)
        if ref == HEADER_REFS["after"]:
            if path.read_bytes() != expected:
                raise ValueError("Unexpected header override")
        else:
            with path.open("xb") as out:
                out.write(expected)
    case = root / "TerminalUIChromeTests.cs"
    if case.read_bytes() != subprocess.check_output(["git", "show", ref + ":Tests/Runtime/" + case.name], cwd=ROOT, timeout=30):
        raise ValueError("Source mismatch")
    text = case.read_text(encoding="utf-8-sig")
    marker = "        private static void Submit(Button button)"
    if text.count(marker) != 1:
        raise ValueError("Missing fixture insertion point")
    case.write_text(text.replace(marker, script + "\n" + marker), encoding="utf-8")


def retain_header(project: Path, evidence: Path, xml: Path, stage: str) -> None:
    files = project / "HeaderTrial"
    if files.is_dir():
        shutil.copytree(files, evidence / "frames")
    cases = [t for t in ET.parse(xml).iter("test-case") if t.get("fullname") in HEADER_CASES]
    if {c.get("fullname") for c in cases if c.get("result") == "Passed"} != set(HEADER_CASES) or len(cases) != 2:
        raise ValueError(f"Missing results for {stage}")
    traces = {}
    for size, bounds in (("wide", (1280, 720)), ("phone", (390, 844))):
        for theme in ("dark", "translucent", "black"):
            stem = size + "-" + theme
            media_frames.pixels((files / (stem + ".png")).read_bytes(), bounds)
            fields = (files / (stem + ".txt")).read_text(encoding="utf-8-sig").split()
            label = "TerminalWatchesSamplingRate" if size == "wide" else "TerminalWatchesTabText"
            if len(fields) != 9 or fields[0] != label or any(not re.fullmatch("[A-F0-9]{8}", c) for c in fields[1:4]):
                raise ValueError(f"Unexpected header trace {stem}")
            ratio, x, y, w, h = map(float, fields[4:])
            if not (1 <= ratio <= 21.01 and 0 <= x < x + w <= bounds[0] and 0 <= y < y + h <= bounds[1]):
                raise ValueError(f"Outside header {fields}")
            if stage == "after" and ratio < 4.5:
                raise ValueError(f"Low contrast {stem}: {ratio}")
            if stage == "before" and theme == "translucent" and not 4.1 < ratio < 4.5:
                raise ValueError(f"Failed to reproduce {stem}: {ratio}")
            traces[stem] = fields
    (evidence / "header.json").write_text(json.dumps({"commit": HEADER_REFS[stage], "samples": traces}, indent=2), encoding="utf-8")


def check_headers(unity: Path, raw: Path, out: Path, version: str, project: Path, errors: list[str]) -> None:
    for label, ref in HEADER_REFS.items():
        target = out / "header" / label
        target.mkdir(parents=True)
        try:
            if label == "after":
                retain_header(project, target, raw / "PlayMode.xml", label)
                continue
            trial = raw / ("header-" + label)
            older = trial / "p"
            (older / "Assets").mkdir(parents=True)
            shutil.copytree(project / "ProjectSettings", older / "ProjectSettings")
            stage_header(create_project(older, version, ref, graphics=True), ref)
            xml, log, console = trial / "PlayMode.xml", trial / "PlayMode.log", trial / "console.log"
            try:
                status = run_process([str(unity), "-batchmode", "-projectPath", str(older), "-runTests",
                                      "-testPlatform", "PlayMode", "-assemblyNames", ASSEMBLIES["PlayMode"],
                                      "-testFilter", ";".join(HEADER_CASES), "-testResults", str(xml), "-logFile", str(log)], 600, console)
            finally:
                for path in (xml, log, console):
                    copy_text(path, target / path.name)
            retain_header(older, target, xml, label)
            if status != 0 or not log.stat().st_size:
                raise ValueError(f"Failed comparison, exit {status}")
        except (OSError, ET.ParseError, ValueError, RuntimeError, subprocess.SubprocessError) as exc:
            errors.append(f"{label} header: {exc}")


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
            if os.getenv("DX_SETUP_PAIR", "").casefold() == "true":
                stage_header(package, setup_primary(revision))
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
            if os.getenv("DX_SETUP_PAIR", "").casefold() == "true":
                if not args.graphics or args.version != "6000.5.2f1":
                    raise ValueError("First-run trials require graphics on Unity 6")
                primary = setup_primary(revision)
                report["setupPrimary"] = primary
                check_headers(unity, raw, out, args.version, project, report["errors"])
                verify_sidebar(unity, raw, out, args.version, project, report["errors"])
                for exercise in (verify_menu, verify_upgrade):
                    try:
                        exercise(unity, raw, out, args.version, primary)
                    except (OSError, ValueError, subprocess.SubprocessError) as exc:
                        report["errors"].append(f"{exercise.__name__}: {exc}")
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
