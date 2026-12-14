"""Connect staged Unity captures and API reference pages to the site."""

from __future__ import annotations

from pathlib import Path
from typing import TypedDict


class SiteConfig(TypedDict):
    docs_dir: str
    extra: dict[str, object]
    nav: list[dict[str, object]]


def on_config(config: SiteConfig) -> None:
    guides = Path(config["docs_dir"])
    config["extra"]["unity_gallery"] = (guides / "images/captures/m/S1.png").is_file()
    folder = guides / "api"
    pages = sorted(folder.glob("WallstopStudios.DxCommandTerminal.*.md"))
    if not pages:
        return
    groups: list[dict[str, object]] = []
    for namespace in pages:
        if namespace.stem.count(".") != 2:
            continue
        label = namespace.stem.rsplit(".", 1)[1]
        members = [
            {page.stem.removeprefix(namespace.stem + ".").replace("-1", "&lt;T&gt;"): f"api/{page.name}"}
            for page in pages if page.stem.startswith(namespace.stem + ".")
        ]
        groups.append({label: [{f"{label} namespace": f"api/{namespace.name}"}, *members]})
    for item in config["nav"]:
        if item.get("API") == "api/index.md":
            item["API"] = [{"API reference": "api/index.md"}, {"Namespaces": groups}]
