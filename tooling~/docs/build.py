"""Build Material guides with an optional DocFX reference from Unity assemblies."""

from __future__ import annotations

import argparse
import html
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from html.parser import HTMLParser
from pathlib import Path
from typing import NotRequired, TypedDict

DOCS_DIR = Path(__file__).resolve().parent
sys.path.insert(0, str(DOCS_DIR.parent / "scripts"))
from unity import media_frames

REQUIRED_API_PAGES = {
    "WallstopStudios.DxCommandTerminal.Backend.Terminal":
        "Access the current session and write messages to its log.",
    "WallstopStudios.DxCommandTerminal.Backend.CommandShell":
        "Register and run commands and manage shell variables.",
    "WallstopStudios.DxCommandTerminal.Backend.CommandArg":
        "Read a token as a typed value.",
    "WallstopStudios.DxCommandTerminal.Backend.CommandBuilder":
        "Define a command with typed arguments, validation and suggestions.",
    "WallstopStudios.DxCommandTerminal.Backend.CommandInfo":
        "Inspect a registered command and its help text.",
    "WallstopStudios.DxCommandTerminal.Backend.CommandAutoComplete":
        "Find matches for a command prefix.",
    "WallstopStudios.DxCommandTerminal.Attributes.RegisterCommandAttribute":
        "Expose a C# method as a command.",
    "WallstopStudios.DxCommandTerminal.UI.TerminalUI":
        "Open the terminal, switch tabs and control its appearance.",
    "WallstopStudios.DxCommandTerminal.UI.CommandPaletteUI":
        "Configure the quick-launch bar.",
    "WallstopStudios.DxCommandTerminal.Themes.TerminalThemePack":
        "Define and share terminal colors.",
    "WallstopStudios.DxCommandTerminal.Themes.TerminalFontPack":
        "Set the list of fonts available in the terminal.",
}
API_LINK = re.compile(
    r"\[([^\]]+)\]\(https://ambiguous-interactive\.github\.io/DxTerminal/api/([\w.-]+)\.html(#[^)]*)?\)"
)
SAMPLE = re.compile(
    r"^\[([^\]]+)\]\(\.\./Samples~/TerminalCommands/([\w.-]+\.cs)\)(?=\r?$)", re.MULTILINE
)


class CatalogEntry(TypedDict):
    group: str
    title: NotRequired[str]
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


def api_markdown(page: Path) -> str:
    """Keep DocFX member IDs and links, exposing the outline to Material and search."""
    source = page.read_text(encoding="utf-8-sig")
    # The pinned DocFX template emits XHTML inside the article, except for
    # the presence-only attribute on overload anchors.
    article = re.findall(r"<article\b[^>]*>.*?</article>", source, re.DOTALL)
    if len(article) != 1:
        raise ValueError(f"Expected one DocFX article in {page.name}")
    try:
        root = ET.fromstring(article[0].replace(" data-overload>", ' data-overload="">'))
    except ET.ParseError as error:
        raise ValueError(f"Invalid DocFX article in {page.name}: {error}") from error
    if len(root.findall("h1")) != 1:
        raise ValueError(f"Missing unique DocFX title in {page.name}")

    # Keep prose in HTML blocks. Expose headings and fenced C# signatures
    # so Material can highlight and copy code without changing the tokens.
    result: list[str] = []
    aliases: set[str] = set()
    namespace = root.find("h2") is None
    for node in root:
        if node.tag in {"h1", "h2", "h3"}:
            heading = " ".join("".join(node.itertext()).split())
            anchor = node.get("id")
            if not heading or not anchor or not re.fullmatch(r"[\w.-]+", anchor):
                raise ValueError(f"Invalid DocFX heading in {page.name}")
            level = 2 if namespace and node.tag == "h3" else int(node.tag[1])
            title = re.sub(r"([_*\[\]])", r"\\\1", html.escape(heading, quote=False))
            if node.tag == "h3":
                title = re.sub(r"\((?!\))", "(<wbr>", title, count=1)
            result.append(f"{'#' * level} {title} {{ #{anchor} .dx-api-heading }}")
            continue
        if node.tag == "div" and not len(node) and not (node.text or "").strip():
            continue
        if node.get("class") == "codewrapper":
            signature = node.find("pre/code")
            if signature is None:
                raise ValueError(f"Missing DocFX signature in {page.name}")
            code = "".join(signature.itertext()).rstrip()
            fence = "```"
            while fence in code:
                fence += "`"
            result.append(f"{fence}csharp\n{code}\n{fence}")
            continue
        # DocFX repeats the group ID on every overload. One link to the first
        # signature keeps that URL and each overload's distinct heading valid.
        if node.tag == "a" and "data-overload" in node.attrib:
            alias = node.attrib["id"]
            if alias in aliases:
                continue
            aliases.add(alias)
        # Material removes the definition list tags from search results.
        # Keep a space between the label and value in the remaining text.
        for term in node.iter("dt"):
            if term.tail is None:
                term.tail = " "
        node.tail = None
        body = ET.tostring(node, encoding="unicode", method="html")
        if node.get("class") == "typelist inheritedMembers":
            body = '<details data-search-exclude><summary>Inherited Members</summary>' + body + '</details>'
        result.append(f'<div class="dx-api">{body}</div>')
    return "\n\n".join(result) + "\n"


def changelog_markdown(source: str) -> str:
    # MkDocs numbers repeated headings by position. Keep the published fragments when
    # releases move down the page. Both old Changed groups now point to the same notes.
    published = {
        "1.0.2": {"Added": "added_1", "Changed": "changed_2", "Fixed": "fixed_1"},
        "1.0.1": {"Added": "added_2", "Changed": "changed_3", "Fixed": "fixed_2"},
        "1.0.0-rc25.0": {"Added": "added_3", "Changed": "changed_4", "Removed": "removed", "Fixed": "fixed_3"},
    }
    grouped = "1.1.0" if re.search(r"^## \[1\.1\.0\] - ", source, re.MULTILINE) else "Unreleased"
    release = ""
    lines = source.replace("](Documentation~/", "](").split("\n")
    for index, line in enumerate(lines):
        if match := re.fullmatch(r"## (Unreleased|\[[0-9][\w.+-]*\])(?: - .+)?", line):
            release = match[1].strip("[]")
        elif release and (group := re.fullmatch(r"### (Added|Changed|Deprecated|Fixed|Removed|Security)", line)):
            title = group[1]
            if release == grouped and title == "Changed":
                lines[index] = '### Changed <span id="changed_1"></span> { #changed }'
            elif anchor := published.get(release, {}).get(title):
                lines[index] = f"{line} {{ #{anchor} }}"
            elif release != grouped:
                lines[index] = f"{line} {{ #{release.lower()}-{title.lower()} }}"
    return "\n".join(lines)


def stage_guides(
    repo_root: Path, docs_dir: Path, *, guides_only: bool, licensed_api: Path | None = None
) -> tuple[int, int]:
    guides = docs_dir / "obj/guides"
    remove_tree(guides)
    samples = guides / "samples"
    samples.mkdir(parents=True)
    shutil.copytree(repo_root / "Documentation~" / "assets", guides / "assets")
    # The four Unity themes use CSS custom properties. Serve the same declarations to the demo.
    shutil.copyfile(repo_root / "Styles/Themes/DxThemes.uss", guides / "assets/demo-themes.css")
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
        changelog_markdown(changelog), encoding="utf-8"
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
        if licensed_api is not None:
            shutil.copyfile(licensed_api / "xrefmap.yml", api / "xrefmap.yml")
            for page in licensed_api.glob("*.md"):
                if page.name != "index.md":
                    shutil.copyfile(page, api / page.name)
        else:
            rendered = docs_dir / "obj/docfx"
            remove_tree(rendered)
            subprocess.run(["dotnet", "docfx", "build", "docfx.json"], cwd=docs_dir, check=True)
            # Leave the second theme and absolute checkout paths in DocFX's scratch tree.
            shutil.copyfile(rendered / "xrefmap.yml", api / "xrefmap.yml")
            for page in sorted(rendered.glob("*.html")):
                if page.name != "toc.html":
                    (api / (page.stem + ".md")).write_text(api_markdown(page), encoding="utf-8")
        index.extend((
            "Search for a type or method such as `RunCommand`. Open a result to see",
            "its C# signature and a link you can share with your team.",
            "",
            "## Common types",
            "",
        ))
        for uid, description in REQUIRED_API_PAGES.items():
            index.append(f"- [`{uid.rsplit('.', 1)[-1]}`]({uid}.md) · {description}")
        namespaces = sorted(
            page for page in api.glob("WallstopStudios.DxCommandTerminal.*.md")
            if page.stem.count(".") == 2
        )
        if namespaces:
            index.extend(("", "## All namespaces", ""))
            for page in namespaces:
                index.append(f"- [`{page.stem.rsplit('.', 1)[-1]}`]({page.name})")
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
        filename = f"{match[2]}.md"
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


GALLERY_GROUPS = {
    "terminal": "Terminal",
    "palette": "Quick launch",
    "theme": "Themes",
    "inspector": "Unity Inspector",
    "environment-variant": "Screen sizes and fonts",
}


GAME_VIEWS = {
    "S1": ("Command log", "Read the expanded error and check the next argument as you type."),
    "Search": ("Log search", "Follow the matching words and the marker on the current result."),
    "S2": ("Actions", "Set an amount and a target, then review the command before you run it."),
    "S3": ("Watches", "Track values while the game runs."),
    "S4": ("Quick launch", "Find a command without opening the full log."),
    "S5": ("Touch controls", "See how the terminal fits on a narrow screen."),
    "S6": ("Gamepad", "Follow the focus ring and button hints in Actions."),
}
EDITOR_VIEWS = {
    "E1": ("Terminal Inspector", "Check the terminal on a GameObject."),
    "E2": ("Setup", "Review the setup options for a new scene."),
    "E3": ("Build profile", "Choose which commands a player build includes."),
    "E4": ("Theme", "Inspect the colors of a theme asset."),
}


def stage_publication(source: Path, images: Path) -> tuple[list[str], int]:
    """Keep game and Editor captures separate from the historic renderer baselines."""
    if not source.exists():
        print("[docs] Preview with reference images. A Pages deployment requires the Unity gallery.")
        return [], 0
    expected = {Path(name).relative_to("docs"): size for name, size in media_frames.expected("docs").items()}
    if {path.stem for path in expected} != set(GAME_VIEWS) | set(EDITOR_VIEWS):
        raise ValueError("Update the screenshot gallery for the new capture list")
    missing = sorted(str(name) for name in expected if not (source / name).is_file())
    if missing:
        raise ValueError(f"Missing Unity captures: {', '.join(missing)}")
    for name, dimensions in expected.items():
        data = (source / name).read_bytes()
        media_frames.pixels(data, dimensions)
        dest = images / "captures" / name
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)

    lines = [
        "Open a Unity screenshot to inspect the details. Choose Small, Medium or Large to compare text sizes.",
        "",
        "[In game](#in-game) · [In the Unity Editor](#in-the-unity-editor) · [Reference images](#reference-images)",
        "",
    ]
    for title, views in (("In game", GAME_VIEWS), ("In the Unity Editor", EDITOR_VIEWS)):
        lines.extend((f"## {title}", "", '<div class="dx-scenes">'))
        for state, (label, caption) in views.items():
            files = {size: f"images/captures/{size}/{state}.png" for size in media_frames.SIZES}
            label, caption = html.escape(label), html.escape(caption)
            links = " ".join(
                f'<a href="{files[size]}" data-size="{size}" aria-label="{label}, {name}">{name}</a>'
                for size, name in (("s", "Small"), ("m", "Medium"), ("l", "Large"))
            )
            lines.extend((
                '<section class="dx-scene">',
                f'<a class="dx-scene-preview" href="{files["m"]}" data-size="m">',
                f'<img loading="lazy" src="{files["m"]}" width="1600" height="900" alt="">',
                f'<strong>{label}</strong></a>',
                f'<p>{caption}</p>',
                f'<div class="dx-scene-sizes">{links}</div>',
                '</section>',
            ))
        lines.extend(('</div>', ''))
    lines.extend(("## Reference images", ""))
    return lines, len(expected)


def generate_screenshots(
    t11: Path, store: Path, guides: Path, *, publication: Path | None = None
) -> tuple[int, int]:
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
    published, copied = stage_publication(publication, images) if publication is not None else ([], 0)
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
        # Keep the original fixture-based fragments when changing the displayed headings.
        title = entry.get("title", name)
        image = f"images/{name}.png"
        grouped.setdefault(entry["group"], []).extend((
            '<section class="dx-capture" markdown="1">',
            "",
            f"### {title} {{ #{name.lower()} }}",
            "",
            f"[![{entry['summary']}]({image}){{ loading=lazy }}]({image})",
            "",
            '<details markdown="1">',
            "<summary>Capture details</summary>",
            "",
            f"Unity `{environment_label(index['environment'])}`",
            "",
            f"Terminal theme {provenance(screenshot.get('theme'))} · font {provenance(screenshot.get('font'))}",
            "",
            f"Captured {screenshot['capturedUtc']}",
            "",
            f"`{name}`",
            "",
            "</details>",
            "</section>",
            "",
        ))

    leftover_groups = grouped.keys() - set(group_order)
    if leftover_groups:
        raise ValueError(
            f"catalog groups not rendered on the screenshots page: {', '.join(sorted(leftover_groups))}"
            " (add them to groups in tooling~/scripts/t11/scenario-registry.json)"
        )
    labels = {group: GALLERY_GROUPS.get(group, group.replace("-", " ").capitalize()) for group in group_order}
    links = [f"[{labels[group]}](#{group})" for group in group_order if group in grouped]
    lines = [
        "# Screenshots",
        "",
        *published,
        "Explore the reference images from earlier Unity runs. The current interface may differ. "
        "Select an image to open the full-size PNG.",
        "",
        " · ".join(links),
        "",
        "<!-- generated by tooling~/docs/build.py from scenario-catalog.json; do not edit -->",
        "",
    ]
    for group in group_order:
        if group in grouped:
            lines.extend((
                f"## {labels[group]} {{ #{group} }}",
                "",
                '<div class="dx-gallery" markdown="1">',
                "",
                *grouped[group],
                "</div>",
                "",
            ))
    if negatives:
        lines.extend(("## Negative controls", "", *negatives, ""))
    lines.extend((
        "## Reproduce a capture",
        "",
        "From the repository root, run `npm --prefix tooling~ run t4:capture` with the pinned "
        "Unity Editor connected through MCP. The command captures the scenarios, checks their manifests "
        "and compares the images with any matching baselines.",
        "",
    ))
    (guides / "screenshots.md").write_text("\n".join(lines), encoding="utf-8", newline="\n")
    return copied, len(negatives)


def check_guides(docs_dir: Path) -> None:
    """Run the strict check without replacing a local site or its API sources."""
    with tempfile.TemporaryDirectory(prefix="dx-guides-") as temporary:
        preview = Path(temporary)
        for name in ("mkdocs.yml", "api_nav.py"):
            shutil.copyfile(docs_dir / name, preview / name)
        shutil.copytree(docs_dir / "overrides", preview / "overrides")
        build(preview, guides_only=True, repo_root=docs_dir.parents[1])


def build(
    docs_dir: Path, guides_only: bool, *, repo_root: Path | None = None, graphics: Path | None = None
) -> None:
    if repo_root is None:
        repo_root = docs_dir.parents[1]
    publication = repo_root / "Documentation~/images/captures"
    licensed_api = None
    revision = ""
    if graphics is not None:
        if guides_only:
            raise ValueError("A graphics build requires the full API")
        revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=repo_root, text=True).strip()
        licensed_api = graphics / "api"
        receipt = licensed_api / "revision"
        if not receipt.is_file() or receipt.read_text(encoding="ascii").strip() != revision:
            raise ValueError(f"API revision must match {revision}")
        media_frames.verify(graphics / "media", "docs", revision)
        publication = graphics / "media/docs"
        mode = f"licensed API and Unity captures from {revision}"
    elif guides_only:
        mode = "guides-only"
    else:
        subprocess.run(["dotnet", "tool", "restore"], cwd=repo_root, check=True)
        mode = f"{build_api(docs_dir)} reference DLLs"
    guides, samples = stage_guides(repo_root, docs_dir, guides_only=guides_only, licensed_api=licensed_api)
    screenshots, negatives = generate_screenshots(
        repo_root / "tooling~/scripts/t11",
        repo_root / "Tests/Runtime/Capture/Baselines~",
        docs_dir / "obj/guides",
        publication=publication,
    )
    site = docs_dir / "obj/_site"
    remove_tree(site)
    subprocess.run(
        [
            "uv", "run", "--isolated", "--project", str(repo_root / "tooling~"), "--group", "docs", "--python", "3.13.18",
            "mkdocs", "build", "--strict", "--config-file", "mkdocs.yml",
        ],
        cwd=docs_dir,
        check=True,
    )
    if not guides_only:
        for uid in REQUIRED_API_PAGES:
            if not (site / f"api/{uid}.html").is_file():
                raise ValueError(f"Published API is missing {uid}.html")
    if graphics is not None:
        published = site / "images/captures"
        for name in media_frames.expected("docs"):
            path = Path(name).relative_to("docs")
            if (published / path).read_bytes() != (publication / path).read_bytes():
                raise ValueError(f"Published frame changed: {name}")
        (published / "revision").write_text(revision + "\n", encoding="ascii")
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


class GalleryLinks(HTMLParser):
    def __init__(self) -> None:
        super().__init__()
        self.links: set[str] = set()

    def handle_starttag(self, tag: str, attrs: list[tuple[str, str | None]]) -> None:
        if tag == "a":
            href = dict(attrs).get("href")
            if href:
                self.links.add(href)


def verify_pages(site: Path, revision: str) -> None:
    """Check the downloaded site before publishing. A valid guide preview can omit the gallery."""
    receipt = site / "images/captures/revision"
    if not receipt.is_file() or receipt.read_text(encoding="ascii").strip() != revision:
        raise ValueError(f"The gallery revision must match {revision}. Run Unity Tests with capture_graphics.")
    # The gallery lives at screenshots.html, beside the images directory.
    gallery = GalleryLinks()
    gallery.feed((site / "screenshots.html").read_text(encoding="utf-8"))
    gallery.close()
    for name, dimensions in media_frames.expected("docs").items():
        path = "images/captures/" + name.removeprefix("docs/")
        if path not in gallery.links:
            raise ValueError(f"Missing gallery link to {path}")
        try:
            media_frames.pixels((site / path).read_bytes(), dimensions)
        except (OSError, ValueError) as error:
            raise ValueError(f"Invalid gallery image {path}: {error}") from error


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--guides-only", action="store_true", help="build the preview without API extraction")
    mode.add_argument("--check-guides", action="store_true", help="check the guides in a temporary directory")
    mode.add_argument("--from-graphics", type=Path, help="combine the api and media folders from one Unity run")
    mode.add_argument("--verify-pages", type=Path, help="check a downloaded Pages gallery against this commit")
    args = parser.parse_args()
    try:
        if args.verify_pages is not None:
            revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=DOCS_DIR, text=True).strip()
            verify_pages(args.verify_pages, revision)
            print(f"[docs] Verified the Unity gallery for {revision}")
        elif args.check_guides:
            check_guides(DOCS_DIR)
        else:
            build(DOCS_DIR, args.guides_only, graphics=args.from_graphics)
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        print(f"[docs] {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
