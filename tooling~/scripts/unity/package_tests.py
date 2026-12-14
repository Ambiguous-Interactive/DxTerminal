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
    stripped = list((project / "Library/Bee").glob("artifacts/**/ManagedStripped/Assembly-CSharp.dll"))
    if dest.name == "WebGL":
        payloads = list((dest / "Player/Build").glob("*.data"))
    else:
        payloads = list((dest / "Player").rglob("global-metadata.dat"))
    results: list[dict[str, Any]] = []
    for path in stripped + payloads:
        source = path.read_bytes()
        found = {name: name.encode("ascii") in source for name in expected}
        results.append({"file": path.name, "sha256": hashlib.sha256(source).hexdigest(), "methods": found})
    (output / "methods.json").write_text(json.dumps(results, indent=2), encoding="utf-8")
    if not stripped or not payloads:
        raise ValueError("Both the stripped project assembly and the shipped player metadata must be present")
    if not all(item["methods"] == expected for item in results):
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


def observed_component_failure(evidence: Path, started: int) -> dict[str, int] | None:
    # A failed historical run has no completion time. Only count the recorded panel lookup defect.
    source = (evidence / "editor.log").read_text(encoding="utf-8-sig", errors="replace")
    markers = ("ArgumentException: Asset path cannot be null or empty.", "TerminalUIEditor.LoadAll",
               "UnityEditor.ObjectFactory", "InvalidOperationException: The terminal needs a themed document.")
    if any(marker not in source for marker in markers):
        return None
    if (evidence / "result.png").exists() or (evidence / "FirstRun.unity").exists():
        return None
    steps = evidence / "steps.txt"
    stages = ["imported"]
    if len(steps.read_text(encoding="utf-8-sig").splitlines()) == 2:
        stages.append("component")
    times = [stamp - started for stamp in setup_steps(steps, stages)]
    if times[0] < 0 or times[-1] > 300_000:
        return None
    return dict(zip(stages, times))


def verify_menu(unity: Path, raw: Path, out: Path, version: str, revision: str) -> None:
    """Measure unattended setup in clean local UPM projects. This does not measure participant time or SUS."""
    results: list[dict[str, Any]] = []
    historical = revision == STUDY_CONTROL
    prefix = "component" if historical else "first-run"
    profiles = (2,) * 5 if historical else (2, 2, 2, 2, 2, 0, 1, 0)
    for attempt, profile in enumerate(profiles, start=1):
        label = f"{prefix}-{attempt}"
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
            stage_setup(project / "Assets", historical=historical)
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
            if ("com.unity.inputsystem" in lock) != receipt["inputPackage"]:
                raise ValueError("Unexpected Input System dependency")
            if legacy_only and (evidence / "editor-tests.txt").read_text(encoding="utf-8-sig") != "Tests.Editor":
                raise ValueError("Editor tests missing from the legacy-only package")
            if historical and code in (1, 7):
                steps = observed_component_failure(evidence, started)
                if steps is not None:
                    receipt["baselineFailure"] = "missing panel after Add Component"
                    receipt["observedMs"] = steps
                    continue
            if code or (project / "failure.txt").exists() or not (project / "Assets/FirstRun.unity").is_file():
                raise ValueError(f"The menu trial failed, exit {code}")
            receipt["elapsedMs"] = menu_timings(project / "steps.txt", started, "component" if historical else "menu")
            media_frames.pixels((evidence / "result.png").read_bytes(), (1280, 720))
            receipt["passed"] = True
        except (ValueError, OSError, subprocess.SubprocessError) as exc:
            receipt["error"] = redact(str(exc))
        finally:
            (out / f"{prefix}.json").write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")
    if failures := [entry["attempt"] for entry in results if not entry["passed"] and not (historical and entry.get("baselineFailure"))]:
        raise ValueError(f"Quick start failed in new projects {failures}. See {prefix}.json")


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


EDITOR_CONTROLS = {
    "appearance": ("dd6ded44f54c9f3f23388611a20b6491d13e0272", "theme"),
    "old": ("9e9bb84a3e40aa100c0f5b0b1d6908148349fa98", "project,settings,profiles.immediate"),
    "new": ("c19ff404921384573fe3cc8a75971f2ba4cef3c1", "project,settings,profiles"),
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
    if "profiles" in states:
        code = code.replace("/* profile */", '"profiles" => ScriptableObject.CreateInstance<TerminalBuildProfile>(),')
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
                for width in (300, 320, 360, 480):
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
    for before, after, count in (("old", "new", 12),):
        if before in results and after in results:
            names = (results[before].keys() & results[after].keys()) - {"commit"}
            if len(names) != count or any(results[before][name] == results[after][name] for name in names):
                failures.append(f"Missing change for {before} and {after}")
    if failures:
        raise ValueError(". ".join(failures))


CARD_CONTROLS = {
    "first": "c19ff404921384573fe3cc8a75971f2ba4cef3c1",
    "mobile": "c32e0a165ac16f054d1cb3cf7cc1e509a1351a3f",
    "symbols": "0c1d71bd881e1643de2801590c06937dabfd8e6a",
    "colors": "121cc7424be5d13008b2265c4eece835cfc0196c",
    "quick": "e4fd831405a194c16a05278a4f86460f634b4e73",
    "compose": "c785d6e29c98ca90ee11013bd96f802901af0f57",
    "keep": "4988f2edc5c75b1272d8052ca59fc9444f3ee281",
    "notices": "fe8a3eea092e31a3043f784ca3861afbfaa6ec9c",
    "cards": "aaad4a6a4f4e8f82c3a86aa08575ca86684fbe3b",
    "command": "74598f162315c9bffdbdef66ca25a1b786b5fe01",
    "search": "b307c39f4a385045cae7a10debba7e993d661833"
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
        "resize": "ReviewResize",
        "suggestions": "CompletionReview"
    },
    "keep": {
        "resize": "ReviewResize",
        "suggestions": "CompletionReview"
    },
    "notices": {
        "form-classic": "S2ReviewClassic"
    },
    "cards": {
        "form-classic": "S2ReviewClassic",
        "command-classic": "CommandClassic",
        "launch-classic": "LaunchClassic"
    },
    "command": {
        "command-classic": "CommandClassic",
        "launch-classic": "LaunchClassic",
        "command-dark": "CommandDark",
        "rebound-dark": "ReboundDark",
        "form-classic": "S2ReviewClassic",
        "gamepad": "S6Gamepad"
    },
    "search": {
        "command-classic": "CommandClassic",
        "command-dark": "CommandDark",
        "rebound-dark": "ReboundDark",
        "form-classic": "S2ReviewClassic",
        "gamepad": "S6Gamepad"
    }
}

PAIR_VIEWS: list[tuple[str, str, list[str]]] = [
    ("first", "mobile", ["keys"]),
    ("mobile", "symbols", ["symbols"]),
    ("symbols", "colors", ["classic", "watches", "launch"]),
    ("colors", "quick", ["correction", "palette"]),
    ("compose", "keep", ["resize", "suggestions"]),
    ("notices", "cards", ["form-classic"]),
    ("cards", "command", ["command-classic", "launch-classic"]),
    ("command", "search", ["command-classic", "command-dark", "rebound-dark", "form-classic", "gamepad"]),
]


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
    pixels: dict[str, dict[str, str]] = {}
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
            pixels[label] = {}
            for theme in layouts:
                for layout, size in (("wide", (1280, 720)), ("touch", (390, 844))):
                    name = f"{theme}-{layout}.png"
                    data = (media / "review" / name).read_bytes()
                    if theme in ("palette", "gamepad"):
                        size = (640, 360) if layout == "wide" else (397, 489)
                    pixels[label][name] = hashlib.sha256(media_frames.pixels(data, size)).hexdigest()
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
        for first, second, views in PAIR_VIEWS:
            before, after = pixels[first], pixels[second]
            for view in views:
                if all(before[f"{view}-{width}.png"] == after[f"{view}-{width}.png"]
                       for width in ("wide", "touch")):
                    failures.append(f"No change in {first} to {second} for {view}")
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
            if args.graphics and args.version == "6000.5.2f1":
                for compare in (compare_editors, compare_card_controls):
                    try:
                        compare(unity, raw, out, args.version, project)
                    except Exception as exc:
                        report["errors"].append(f"{compare.__name__}: {exc}")
                for name, drill in (
                    ("Win64", lambda: verify_release(unity, project, raw, out, "Win64", args.version)),
                    ("WebGL", lambda: verify_release(unity, project, raw, out, "WebGL", args.version)),
                    ("Quick start", lambda: verify_menu(unity, raw, out, args.version, revision)),
                    ("Upgrade", lambda: verify_upgrade(unity, raw, out, args.version, revision)),
                ):
                    try:
                        drill()
                    except (OSError, ValueError, subprocess.SubprocessError, RuntimeError) as exc:
                        report["errors"].append(f"{name}: {exc}")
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
