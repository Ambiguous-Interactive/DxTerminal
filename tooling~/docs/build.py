"""Build Material guides with an optional DocFX reference from Unity assemblies."""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path
from typing import NotRequired, TypedDict

DOCS_DIR = Path(__file__).resolve().parent
REQUIRED_API_PAGES = (
    "WallstopStudios.DxCommandTerminal.Backend.Terminal",
    "WallstopStudios.DxCommandTerminal.Backend.CommandShell",
    "WallstopStudios.DxCommandTerminal.Backend.CommandArg",
    "WallstopStudios.DxCommandTerminal.Backend.CommandBuilder",
    "WallstopStudios.DxCommandTerminal.Backend.CommandInfo",
    "WallstopStudios.DxCommandTerminal.Backend.CommandAutoComplete",
    "WallstopStudios.DxCommandTerminal.Attributes.RegisterCommandAttribute",
    "WallstopStudios.DxCommandTerminal.UI.TerminalUI",
    "WallstopStudios.DxCommandTerminal.UI.CommandPaletteUI",
    "WallstopStudios.DxCommandTerminal.Themes.TerminalThemePack",
    "WallstopStudios.DxCommandTerminal.Themes.TerminalFontPack",
)
API_LINK = re.compile(
    r"\[([^\]]+)\]\(https://ambiguous-interactive\.github\.io/DxTerminal/api/([\w.]+)\.html(#[^)]*)?\)"
)
SAMPLE = re.compile(
    r"^\[([^\]]+)\]\(\.\./Samples~/TerminalCommands/([\w.-]+\.cs)\)(?=\r?$)", re.MULTILINE
)


class CatalogEntry(TypedDict):
    group: str
    summary: str
    baselined: NotRequired[bool]


class Resolution(TypedDict):
    width: int
    height: int


class Environment(TypedDict):
    unityVersion: str
    graphicsApi: str
    colorSpace: str
    resolution: Resolution
    logicalScale: int | float
    pinned: NotRequired[bool]


class Screenshot(TypedDict):
    png: str
    capturedUtc: str
    theme: NotRequired[str | None]
    font: NotRequired[str | None]


class BaselineIndex(TypedDict):
    environment: Environment
    scenarios: dict[str, Screenshot]


def remove_tree(path: Path) -> None:
    try:
        shutil.rmtree(path)
    except FileNotFoundError:
        pass


def build_api(docs_dir: Path) -> int:
    references = docs_dir / "obj/unity-refs"
    api = docs_dir / "obj/api"
    try:
        managed = os.environ.get("UNITY_EDITOR_MANAGED")
        if not managed or not (Path(managed) / "UnityEngine.CoreModule.dll").is_file():
            raise ValueError(
                "Set UNITY_EDITOR_MANAGED to the installed Unity 2021.3 engine modules for "
                "docs:build. Use npm --prefix tooling~ run docs:guides for a standalone preview."
            )
        remove_tree(references)
        references.mkdir(parents=True)
        modules = sorted(
            file for file in Path(managed).iterdir()
            if re.fullmatch(r"UnityEngine.*\.dll", file.name)
        )
        for file in modules:
            shutil.copyfile(file, references / file.name)
        remove_tree(api)
        subprocess.run(["dotnet", "docfx", "metadata", "docfx.json"], cwd=docs_dir, check=True)
    finally:
        remove_tree(references)

    # DocFX can report success even when source errors suppress API pages.
    missing = []
    for uid in REQUIRED_API_PAGES:
        page = api / f"{uid}.yml"
        if not page.is_file() or "items:" not in page.read_text(encoding="utf-8"):
            missing.append(uid)
    if missing:
        raise ValueError(
            f"API extraction dropped {len(missing)} required page(s):\n" + "\n".join(missing)
        )
    return len(modules)


def stage_guides(repo_root: Path, docs_dir: Path, *, guides_only: bool) -> tuple[int, int]:
    guides = docs_dir / "obj/guides"
    remove_tree(guides)
    samples = guides / "samples"
    samples.mkdir(parents=True)
    shutil.copytree(repo_root / "Documentation~" / "assets", guides / "assets")
    for family, files in (
        ("IBM_Plex_Sans", ("IBMPlexSans-Regular.ttf", "IBMPlexSans-SemiBold.ttf")),
        ("JetBrains_Mono", ("static/JetBrainsMono-Regular.ttf", "static/JetBrainsMono-Bold.ttf")),
    ):
        folder = guides / "assets/fonts" / family
        folder.mkdir(parents=True)
        for filename in (*files, "OFL.txt"):
            shutil.copyfile(repo_root / "Fonts" / family / filename, folder / Path(filename).name)
    changelog = (repo_root / "CHANGELOG.md").read_text(encoding="utf-8")
    (guides / "changelog.md").write_text(
        changelog.replace("](Documentation~/", "]("), encoding="utf-8"
    )
    sample_sources = sorted((repo_root / "Samples~/TerminalCommands").glob("*.cs"))
    for file in sample_sources:
        shutil.copyfile(file, samples / file.name)

    api = guides / "api"
    api.mkdir()
    index = ["# API reference", ""]
    if guides_only:
        index.extend((
            "This preview contains the guides. The published reference comes from",
            "the Runtime sources compiled against the minimum supported Unity Editor.",
            "",
            "[Browse the Runtime source on GitHub]"
            "(https://github.com/Ambiguous-Interactive/DxTerminal/tree/master/Runtime)",
        ))
    else:
        subprocess.run(["dotnet", "docfx", "build", "docfx.json"], cwd=docs_dir, check=True)
        # This DocFX build log includes the absolute Windows checkout path.
        (api / "manifest.json").unlink(missing_ok=True)
        index.extend(("## Common types", ""))
        for uid in REQUIRED_API_PAGES:
            index.append(f"- [`{uid.rsplit('.', 1)[-1]}`]({uid}.html)")
        namespaces = sorted(
            page for page in api.glob("WallstopStudios.DxCommandTerminal.*.html")
            if page.stem.count(".") == 2
        )
        if namespaces:
            index.extend(("", "## All namespaces", ""))
            for page in namespaces:
                index.append(f"- [`{page.stem}`]({page.name})")
    (api / "index.md").write_text("\n".join(index) + "\n", encoding="utf-8")

    def example(match: re.Match[str]) -> str:
        source = samples / match[2]
        if not source.is_file():
            raise ValueError(f"Missing sample file: {source.name}")
        code = source.read_text(encoding="utf-8-sig").rstrip()
        return f"```csharp\n{code}\n```\n\n[{match[1]}](samples/{source.name})"

    def api_link(match: re.Match[str]) -> str:
        if guides_only:
            return f"[{match[1]}](api/index.md)"
        filename = f"{match[2]}.html"
        if not (api / filename).is_file():
            raise ValueError(f"Missing API page: {filename}")
        return f"[{match[1]}](api/{filename}{match[3] or ''})"

    sources = sorted((repo_root / "Documentation~").glob("*.md"))
    for file in sources:
        text = file.read_bytes().decode("utf-8")
        if "[!code-" in text or "](xref:" in text or "<xref:" in text:
            raise ValueError(f"Use GitHub Markdown links in {file.name}")
        text = API_LINK.sub(api_link, text)
        text = SAMPLE.sub(example, text).replace("](../Samples~/TerminalCommands/", "](samples/")
        (guides / file.name).write_bytes(text.encode("utf-8"))
    return len(sources), len(sample_sources)


def provenance(value: str | None) -> str:
    return "—" if value is None else f"`{value}`"


def environment_label(environment: Environment) -> str:
    resolution = environment["resolution"]
    return (
        f"{environment['unityVersion']} · {environment['graphicsApi']} · "
        f"{environment['colorSpace']} · {resolution['width']}x{resolution['height']} "
        f"@ {str(environment['logicalScale']).removesuffix('.0')}x"
    )


def generate_screenshots(t11: Path, store: Path, guides: Path) -> tuple[int, int]:
    catalog: dict[str, dict[str, CatalogEntry]] = json.loads(
        (t11 / "scenario-catalog.json").read_text(encoding="utf-8")
    )
    registry: dict[str, list[str]] = json.loads(
        (t11 / "scenario-registry.json").read_text(encoding="utf-8")
    )
    group_order = [group for group in registry["groups"] if group != "negative"]

    environments: list[tuple[Path, BaselineIndex]] = [
        (directory, json.loads((directory / "index.json").read_text(encoding="utf-8")))
        for directory in sorted(store.iterdir(), key=lambda path: path.name)
        if not directory.is_symlink() and directory.is_dir()
    ]
    # Prefer pinned captures and keep the environment selection stable across hosts.
    environments.sort(key=lambda item: item[1]["environment"].get("pinned") is False)
    images = guides / "images"
    images.mkdir()
    grouped: dict[str, list[str]] = {}
    negatives = []
    copied = 0
    for name, entry in catalog["scenarios"].items():
        if entry.get("baselined") is False:
            negatives.append(f"- **{name}** - {entry['summary']}")
            continue
        baseline = next(
            ((directory, index) for directory, index in environments if name in index["scenarios"]),
            None,
        )
        if baseline is None:
            raise ValueError(f"scenario {name} has no committed baseline to render")
        directory, index = baseline
        screenshot = index["scenarios"][name]
        source = directory / screenshot["png"]
        if not source.is_file():
            raise ValueError(f"scenario {name} baseline PNG is missing: {source}")
        shutil.copyfile(source, images / f"{name}.png")
        copied += 1
        grouped.setdefault(entry["group"], []).extend((
            f"### {name}",
            "",
            entry["summary"],
            "",
            f"![{name}](images/{name}.png)",
            "",
            f"`{environment_label(index['environment'])}` · captured {screenshot['capturedUtc']} · "
            f"theme {provenance(screenshot.get('theme'))} · font {provenance(screenshot.get('font'))}",
            "",
        ))

    leftover_groups = grouped.keys() - set(group_order)
    if leftover_groups:
        raise ValueError(
            f"catalog groups not rendered on the screenshots page: {', '.join(sorted(leftover_groups))}"
            " (add them to groups in tooling~/scripts/t11/scenario-registry.json)"
        )
    lines = [
        "# Screenshots",
        "",
        "Every surface the visual harness pins: the T04 capture fixtures render each",
        "scenario on the pinned Unity host, and the T11 golden baselines keep these",
        "images byte-stable per environment. Regenerate every image with one command:",
        "`npm run t4:capture` (captures, validates manifests, and promotes baselines",
        "through the T11 gate).",
        "",
        "<!-- generated by tooling~/docs/build.py from scenario-catalog.json; do not edit -->",
        "",
    ]
    for group in group_order:
        if group in grouped:
            lines.extend((f"## {group}", "", *grouped[group]))
    if negatives:
        lines.extend(("## negative controls", "", *negatives, ""))
    (guides / "screenshots.md").write_text("\n".join(lines), encoding="utf-8", newline="\n")
    return copied, len(negatives)


def build(docs_dir: Path, guides_only: bool) -> None:
    repo_root = docs_dir.parents[1]
    if not guides_only:
        subprocess.run(["dotnet", "tool", "restore"], cwd=repo_root, check=True)
    mode = "guides-only" if guides_only else f"{build_api(docs_dir)} reference DLLs"
    guides, samples = stage_guides(repo_root, docs_dir, guides_only=guides_only)
    screenshots, negatives = generate_screenshots(
        repo_root / "tooling~/scripts/t11",
        repo_root / "Tests/Runtime/Capture/Baselines~",
        docs_dir / "obj/guides",
    )
    site = docs_dir / "obj/_site"
    remove_tree(site)
    subprocess.run(
        [
            "uv", "run", "--isolated", "--project", "..", "--group", "docs", "--python", "3.13.18",
            "mkdocs", "build", "--strict", "--config-file", "mkdocs.yml",
        ],
        cwd=docs_dir,
        check=True,
    )
    if not guides_only:
        for uid in REQUIRED_API_PAGES:
            if not (site / f"api/{uid}.html").is_file():
                raise ValueError(f"Published API is missing {uid}.html")
    pages = sum(1 for _ in site.glob("*.html"))
    try:
        display_path = os.path.relpath(site)
    except ValueError:  # The script and the caller can be on different Windows drives.
        display_path = str(site)
    print(
        f"[docs] ok: {mode}, {guides} guides, {samples} sample sources, "
        f"{screenshots} screenshots (+{negatives} negative controls), "
        f"site at {display_path} ({pages} root pages)"
    )


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--guides-only", action="store_true", help="skip API extraction")
    args = parser.parse_args()
    try:
        build(DOCS_DIR, args.guides_only)
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        print(f"[docs] {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
