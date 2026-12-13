"""Check capture catalog coverage, baseline staleness, and guide links."""

from __future__ import annotations

import json
import os
import re
import sys
from pathlib import Path
from typing import Never, cast
from urllib.parse import unquote

REPO_ROOT = Path(__file__).resolve().parents[2]
T11 = REPO_ROOT / "tooling~/scripts/t11"
FENCE = re.compile(r"```.*?```", re.DOTALL)
SNIPPET = re.compile(r"\[!code-(?a:\w+)\[[^\]]*\]\(([^)]+)\)\]")
LINK = re.compile(r'!?\[[^\]]*\]\(([^)\s]+)(?:\s+"[^"]*")?\)')
REFERENCE = re.compile(r"^[^\S\n]*\[[^\]]+\]:\s*(\S+)\s*$", re.MULTILINE)
XREF = re.compile(r"<xref:([^>]+)>")
PUBLIC_API = "https://ambiguous-interactive.github.io/DxTerminal/api/"
EXTERNAL = re.compile(r"^(https?:|mailto:|#|/)", re.IGNORECASE)
URI_RESERVED = re.compile(r"%(?:23|24|26|2[bBcCfF]|3[aAbBdDfF]|40)")


def reject_constant(value: str) -> Never:
    raise ValueError(f"{value} is not a JSON value")


def load_json(path: Path) -> object:
    return json.loads(path.read_text(encoding="utf-8"), parse_constant=reject_constant)


def fields(value: object) -> dict[str, object]:
    return cast(dict[str, object], value) if isinstance(value, dict) else {}


def describe_field(record: dict[str, object], name: str) -> str:
    if name not in record:
        return "undefined"
    return json.dumps(record[name], ensure_ascii=False, separators=(",", ":"))


def registry() -> tuple[dict[str, str], list[str]]:
    data = cast(dict[str, list[str]], load_json(T11 / "scenario-registry.json"))
    origins = {name: kind for kind in ("canon", "variant", "incomplete") for name in data[kind]}
    return origins, data["groups"]


def catalog_problems(
    catalog: object, origins: dict[str, str], groups: list[str]
) -> list[str]:
    if not isinstance(catalog, dict):
        return ["catalog is not a JSON object"]
    record = fields(catalog)
    if not isinstance(record.get("scenarios"), dict):
        return ["catalog carries no scenarios map"]
    scenarios = fields(record["scenarios"])
    if not scenarios:
        return ["catalog describes no scenarios"]

    problems: list[str] = []
    version = record.get("version")
    if isinstance(version, bool) or version != 1:
        problems.append(f"unsupported catalog version {describe_field(record, 'version')}")
    allowed = {
        "canon": [group for group in groups if group not in ("environment-variant", "negative")],
        "variant": ["environment-variant"],
        "incomplete": ["negative"],
    }
    problems.extend(f"scenario {name} has no catalog entry" for name in origins if name not in scenarios)
    for name, value in scenarios.items():
        origin = origins.get(name)
        if origin is None:
            problems.append(f"catalog names unknown scenario {name}")
            continue
        if not isinstance(value, dict):
            problems.append(f"scenario {name} entry is not an object")
            continue
        entry = fields(value)
        summary, group = entry.get("summary"), entry.get("group")
        if not isinstance(summary, str) or not summary.strip():
            problems.append(f"scenario {name} needs a non-empty summary")
        if group not in groups:
            problems.append(f"scenario {name} group {describe_field(entry, 'group')} is not one of {', '.join(groups)}")
        elif group not in allowed[origin]:
            problems.append(f"scenario {name} is a {origin} scenario and cannot use group {describe_field(entry, 'group')}")
        if origin == "incomplete" and entry.get("baselined") is not False:
            problems.append(f"expected-incomplete scenario {name} must declare baselined: false")
        if origin != "incomplete" and entry.get("baselined") is False:
            problems.append(f"scenario {name} must not declare baselined: false")
    return problems


def store_problems(
    scenarios: dict[str, object], directory: Path, origins: dict[str, str]
) -> list[str]:
    with os.scandir(directory) as entries:
        environments = sorted(entry.name for entry in entries if entry.is_dir(follow_symlinks=False))
    if not environments:
        return [f"no baseline environments under {directory}; the store was not scanned"]

    problems: list[str] = []
    baselined: set[str] = set()
    pinned: set[str] = set()
    for environment in environments:
        try:
            index = fields(load_json(directory / environment / "index.json"))
        except (OSError, ValueError) as error:
            problems.append(f"{environment}/index.json is unreadable ({error})")
            continue
        is_pinned = fields(index.get("environment")).get("pinned") is not False
        for name in fields(index.get("scenarios")):
            baselined.add(name)
            if is_pinned:
                pinned.add(name)
            if name not in scenarios:
                problems.append(f"baseline {name} ({environment}) is missing from the catalog")
            elif fields(scenarios[name]).get("baselined") is False:
                problems.append(f"baseline {name} ({environment}) is cataloged as never-baselined")

    for name in origins:
        if name in scenarios and fields(scenarios[name]).get("baselined") is not False and name not in baselined:
            problems.append(f"cataloged scenario {name} has no committed baseline")
    for name, origin in origins.items():
        if origin == "canon" and name not in pinned:
            problems.append(f"canon scenario {name} has no baseline in a pinned environment")
    return problems


def collect_api_uids(directory: Path) -> set[str] | None:
    if not directory.exists():
        return None
    uids: set[str] = set()
    for file in directory.iterdir():
        if file.name.endswith(".yml"):
            text = file.read_text(encoding="utf-8")
            uids.update(re.findall(r"^\s*-?\s*uid:\s*(\S+)", text, re.MULTILINE))
    return uids


def mask(match: re.Match[str]) -> str:
    return re.sub(r"[^\n]", " ", match[0])


def decode_target(target: str) -> str:
    if re.search(r"%(?![0-9a-fA-F]{2})", target):
        return target
    # decodeURI leaves URI delimiters escaped. Preserve the existing filename lookup.
    escaped = URI_RESERVED.sub(lambda match: "%25" + match[0][1:], target)
    try:
        return unquote(escaped, errors="strict")
    except UnicodeDecodeError:
        return target


def guide_problems(
    text: str, guide_name: str, guide_directory: Path, samples: Path, uids: set[str] | None
) -> list[str]:
    problems: list[str] = []

    def location(offset: int) -> str:
        line = text.count("\n", 0, offset) + 1
        return f"Documentation~/{guide_name}:{line}"

    def check_xref(uid: str, offset: int) -> None:
        if uids is not None and uid not in uids:
            problems.append(f"{location(offset)}: xref target '{uid}' is not in the generated API model")

    stripped = FENCE.sub(mask, text)
    for match in SNIPPET.finditer(stripped):
        sample = match[1].split("#", 1)[0].removeprefix("samples/")
        if not os.path.exists(samples / sample.lstrip("/")):
            problems.append(f"{location(match.start())}: snippet reference '{match[1]}' does not match a shipped sample source")

    without_snippets = SNIPPET.sub(mask, stripped)
    for pattern in (LINK, REFERENCE):
        for match in pattern.finditer(without_snippets):
            target = match[1]
            if target.startswith(PUBLIC_API):
                page = target.removeprefix(PUBLIC_API).split("#", 1)[0]
                if page and page != "index.html":
                    # DocFX writes a generic arity as -1 in a filename and `1 in a UID.
                    uid = re.sub(r"-(?=\d)", "`", page.removesuffix(".html"))
                    check_xref(uid, match.start())
                continue
            if EXTERNAL.match(target):
                continue
            if target.startswith("xref:"):
                check_xref(target.removeprefix("xref:"), match.start())
                continue
            resolved = os.path.abspath(guide_directory / decode_target(target.split("#", 1)[0]))
            if not os.path.exists(resolved):
                display_path = resolved
                if Path(resolved).drive.casefold() == REPO_ROOT.drive.casefold():
                    display_path = os.path.relpath(resolved, REPO_ROOT)
                problems.append(
                    f"{location(match.start())}: broken link '{target}' (resolved {display_path})"
                )

    for match in XREF.finditer(stripped):
        check_xref(match[1], match.start())
    return problems


def guides_problems(directory: Path, samples: Path, uids: set[str] | None) -> list[str]:
    problems: list[str] = []
    scanned = False
    # os.walk can skip unreadable subdirectories unless its onerror handler raises.
    def raise_walk_error(error: OSError) -> Never:
        raise error

    for root, subdirectories, files in os.walk(directory, onerror=raise_walk_error):
        subdirectories.sort()
        for name in sorted(files):
            if name.endswith(".md"):
                path = Path(root) / name
                text = path.read_text(encoding="utf-8")
                problems.extend(guide_problems(text, str(path.relative_to(directory)), directory, samples, uids))
                scanned = True
    if not scanned:
        problems.append(f"no guide markdown found under {directory}; nothing was scanned")
    return problems


def configured_path(key: str, default: Path) -> Path:
    override = os.environ.get(key)
    if override == "":
        raise ValueError(f"{key} is empty")
    return default if override is None else Path(override)


def main() -> int:
    try:
        catalog = load_json(configured_path("DOCS_CATALOG", T11 / "scenario-catalog.json"))
        origins, groups = registry()
    except (OSError, ValueError) as error:
        print(f"[docs-catalog] ERROR: catalog unreadable: {error}", file=sys.stderr)
        return 1

    problems = catalog_problems(catalog, origins, groups)
    scenarios = fields(fields(catalog).get("scenarios"))
    try:
        store = configured_path("DOCS_BASELINES_DIR", REPO_ROOT / "Tests/Runtime/Capture/Baselines~")
        problems.extend(store_problems(scenarios, store, origins))
    except (OSError, ValueError) as error:
        problems.append(f"baseline store scan failed: {error}")

    try:
        api_override = os.environ.get("DOCS_API_DIR")
        uids = None if api_override == "" else collect_api_uids(
            configured_path("DOCS_API_DIR", REPO_ROOT / "tooling~/docs/obj/api")
        )
        if uids is None:
            print("[docs-catalog] no docfx API model yet; skipping xref checks")
        guides = configured_path("DOCS_GUIDES_DIR", REPO_ROOT / "Documentation~")
        samples = Path(os.environ.get("DOCS_SAMPLES_DIR", REPO_ROOT / "Samples~/TerminalCommands"))
        problems.extend(guides_problems(guides, samples, uids))
    except (OSError, ValueError) as error:
        problems.append(f"guide link scan failed: {error}")

    if problems:
        for problem in problems:
            print(f"[docs-catalog] {problem}", file=sys.stderr)
        return 1
    print(f"[docs-catalog] {len(scenarios)} scenario(s) cataloged, store scanned, guides scanned")
    return 0


if __name__ == "__main__":
    sys.exit(main())
