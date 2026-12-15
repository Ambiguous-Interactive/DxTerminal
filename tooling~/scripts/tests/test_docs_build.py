"""Exercise strict guide builds and the DocFX handoff in a scratch checkout."""

from __future__ import annotations

import html
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))

from docs import api_nav
from docs import build as docs_build


class DocsBuildTests(unittest.TestCase):
    def setUp(self) -> None:
        temporary = tempfile.TemporaryDirectory(prefix="dx-docs-")
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.docs = self.root / "tooling~/docs"
        self.obj = self.docs / "obj"
        self.guides = self.obj / "guides"
        self.api = self.obj / "api"
        self.refs = self.obj / "unity-refs"
        self.guide = (
            b"See [Terminal](https://ambiguous-interactive.github.io/DxTerminal/api/Terminal.html)"
            b" and [`CommandArg`](https://ambiguous-interactive.github.io/DxTerminal/api/CommandArg.html).\r\n"
        )
        self.write("tooling~/docs/mkdocs.yml", b"site_name: DxTerminal")
        self.write("Documentation~/guide.md", self.guide)
        self.write("Styles/Themes/DxThemes.uss", b".dx-dark-theme { --dxt-ink: rgba(230, 237, 243, 1); }")
        for font in ("IBMPlexSans-Regular", "IBMPlexSans-SemiBold"):
            self.write(f"Fonts/IBM_Plex_Sans/{font}.ttf", b"plex")
        for font in ("JetBrainsMono-Regular", "JetBrainsMono-Bold"):
            self.write(f"Fonts/JetBrains_Mono/static/{font}.ttf", b"mono")
        for family in ("IBM_Plex_Sans", "JetBrains_Mono"):
            self.write(f"Fonts/{family}/OFL.txt", b"OFL")
        self.write("Documentation~/assets/brand/dxterminal-mark.svg", b"<svg/>")
        self.write("Documentation~/assets/brand/dxterminal-banner.png", b"\x89PNG\r\n\x1a\n")
        self.write("Samples~/TerminalCommands/Example.cs", b"// sample\r\n")
        self.write("Documentation~/index.md", b"# Start here")
        self.write("Documentation~/sample.md", b"[Example.cs](../Samples~/TerminalCommands/Example.cs)")
        self.write("CHANGELOG.md", b"# Changelog\n\n[Guide](Documentation~/guide.md)")

        self.write_json("tooling~/scripts/t11/scenario-registry.json", {"groups": ["theme", "negative"]})
        self.write_json("tooling~/scripts/t11/scenario-catalog.json", {
            "scenarios": {
                "Visible": {"group": "theme", "title": "Small terminal", "summary": "Visible terminal"},
                "Variant": {"group": "theme", "summary": "Alternate layout"},
                "Closed": {"group": "negative", "summary": "Closed terminal", "baselined": False},
            },
        })
        self.add_baseline("a-variant", False, {"Visible": "other.png", "Variant": "variant.png"})
        self.add_baseline("z-pinned", True, {"Visible": "primary.png"})

    def write(self, name: str, contents: bytes) -> None:
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(contents)

    def write_json(self, name: str, value: object) -> None:
        self.write(name, json.dumps(value).encode("utf-8"))

    def add_baseline(self, name: str, pinned: bool, screenshots: dict[str, str]) -> None:
        relative = f"Tests/Runtime/Capture/Baselines~/{name}"
        self.write_json(f"{relative}/index.json", {
            "environment": {
                "unityVersion": "2021.3.45f1", "graphicsApi": "D3D11", "colorSpace": "Linear",
                "resolution": {"width": 400, "height": 500}, "logicalScale": 1, "pinned": pinned,
            },
            "scenarios": {
                scenario: {"png": png, "capturedUtc": "2026-01-01T00:00:00Z", "theme": "dark"}
                for scenario, png in screenshots.items()
            },
        })
        for png in screenshots.values():
            self.write(f"{relative}/{png}", png.encode("utf-8"))

    def render_site(self, command: list[str], *, cwd: Path, check: bool) -> None:
        self.assertTrue(check)
        if command == ["dotnet", "tool", "restore"]:
            self.assertEqual(cwd, self.root)
            return
        self.assertEqual(cwd, self.docs)
        if command == ["dotnet", "docfx", "build", "docfx.json"]:
            self.write("tooling~/docs/obj/docfx/manifest.json", b'{"source_base_path":"/home/user"}')
            self.write("tooling~/docs/obj/docfx/xrefmap.yml", b"references: []")
            self.write("tooling~/docs/obj/docfx/public/main.js", b"old theme")
            for name in [*docs_build.REQUIRED_API_PAGES, "Terminal", "CommandArg", "Parser-1",
                         "WallstopStudios.DxCommandTerminal.Backend"]:
                self.write(f"tooling~/docs/obj/docfx/{name}.html", (
                    f'<header>Old menu</header><article data-uid="{name}">'
                    f'<h1 id="type"><span>Class {name}</span></h1>'
                    '<div class="facts"><dl><dt>Namespace</dt><dd><span>Example</span>.Game</dd></dl></div>'
                    '<dl class="typelist inheritedMembers"><dt>Inherited Members</dt>'
                    '<dd><div>Base.GetHashCode()</div></dd></dl>'
                    '<h2 id="methods">Methods</h2><a id="group" data-overload></a>'
                    '<h3 id="method"><span>Get&lt;T&gt;(int[])</span></h3>'
                    '<div class="codewrapper"><pre><code>Get&lt;T&gt;(int[] data)</code></pre></div>'
                    '<a id="group" data-overload></a><h3 id="number">Get(int)</h3>'
                    '<div><a href="CommandArg.html#type">Argument</a></div>'
                    '</article><footer>Footer</footer>'
                ).encode("utf-8"))
            return

        self.assertEqual(command[0:2], ["uv", "run"])
        self.assertIn("--isolated", command)
        self.assertEqual(command[-5:], ["mkdocs", "build", "--strict", "--config-file", "mkdocs.yml"])
        self.assertFalse(self.refs.exists())
        self.assertFalse((self.obj / "_site").exists())
        self.assertFalse((self.guides / "api/manifest.json").exists())
        self.write("tooling~/docs/obj/_site/index.html", b"<html></html>")
        if (self.guides / "api/Terminal.md").exists():
            for name in docs_build.REQUIRED_API_PAGES:
                self.write(f"tooling~/docs/obj/_site/api/{name}.html", b"api")

    def test_changelog_bookmarks_keep_their_release_after_grouping_and_rotation(self) -> None:
        past = "".join(f"## [{tag}] - date\n### Added\n### Changed\n" for tag in ("1.0.2", "1.0.1", "1.0.0-rc25.0"))
        release = "## [1.1.0] - date\n"
        for heading in ("", release, "### Changed\n## [1.1.1] - date\n### Changed\n" + release):
            source = "## Unreleased\n" + heading + "### Changed\n" + past
            self.write("CHANGELOG.md", source.encode())
            docs_build.stage_guides(self.root, self.docs, guides_only=True)
            text = (self.guides / "changelog.md").read_text(encoding="utf-8")
            self.assertEqual(text.count('id="changed_1"'), 1)
            if heading.startswith("###"):
                self.assertIn("### Changed { #unreleased-changed }", text)
                self.assertIn("### Changed { #1.1.1-changed }", text)
            self.assertIn('### Changed <span id="changed_1"></span> { #changed }', text)
            for index, tag in enumerate(("1.0.2", "1.0.1", "1.0.0-rc25.0"), 1):
                self.assertIn(
                    f"## [{tag}] - date\n### Added {{ #added_{index} }}\n### Changed {{ #changed_{index + 1} }}", text,
                )
            self.assertEqual((self.root / "CHANGELOG.md").read_text(encoding="utf-8"), source)

    def test_demo_uses_the_current_package_theme_colors(self) -> None:
        source = self.root / "Styles/Themes/DxThemes.uss"
        output = self.guides / "assets/demo-themes.css"
        for palette in (source.read_bytes(), source.read_bytes().replace(b"230", b"200")):
            source.write_bytes(palette)
            docs_build.stage_guides(self.root, self.docs, guides_only=True)
            self.assertEqual(output.read_bytes(), palette)
        source.unlink()
        with self.assertRaises(FileNotFoundError):
            docs_build.stage_guides(self.root, self.docs, guides_only=True)
        self.assertFalse(output.exists())

    def test_preflight_keeps_the_previous_site_on_success_and_failure(self) -> None:
        self.write("tooling~/docs/overrides/main.html", b"template")
        self.write("tooling~/docs/api_nav.py", b"# navigation hook")
        self.write("tooling~/docs/obj/_site/api/Terminal.html", b"published")
        self.write("tooling~/docs/obj/guides/api/Terminal.md", b"reference")
        builds: list[Path] = []
        fail = False

        def check_preview(command: list[str], *, cwd: Path, check: bool) -> None:
            self.assertTrue(check)
            self.assertIn("--strict", command)
            project = cwd / command[command.index("--project") + 1]
            self.assertEqual(project.resolve(), self.docs.parent.resolve())
            self.assertNotEqual(cwd, self.docs)
            self.assertEqual((cwd / "mkdocs.yml").read_bytes(), (self.docs / "mkdocs.yml").read_bytes())
            self.assertEqual((cwd / "overrides/main.html").read_bytes(), b"template")
            self.assertEqual((cwd / "api_nav.py").read_bytes(), b"# navigation hook")
            self.assertTrue((cwd / "obj/guides/screenshots.md").is_file())
            self.assertTrue((cwd / "obj/guides/guide.md").is_file())
            builds.append(cwd)
            if fail:
                raise subprocess.CalledProcessError(1, command)
            (cwd / "obj/_site").mkdir()
            (cwd / "obj/_site/index.html").write_bytes(b"preview")

        with patch.object(docs_build.subprocess, "run", side_effect=check_preview):
            docs_build.check_guides(self.docs)
            fail = True
            with self.assertRaises(subprocess.CalledProcessError):
                docs_build.check_guides(self.docs)

        self.assertEqual(len(builds), 2)
        for folder in builds:
            self.assertFalse(folder.exists())
        self.assertEqual((self.obj / "_site/api/Terminal.html").read_bytes(), b"published")
        self.assertEqual((self.guides / "api/Terminal.md").read_bytes(), b"reference")

    def test_publication_baselines_do_not_enter_the_pinned_environment_catalog(self) -> None:
        sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
        try:
            from capture_media import DESTINATIONS
        finally:
            sys.path.pop(0)
        sample = DESTINATIONS["baseline"] / "397x489/m/S1.png"
        self.write(sample.as_posix(), b"publication")
        with patch.object(docs_build.subprocess, "run", side_effect=self.render_site):
            docs_build.build(self.docs, guides_only=True)
        self.assertEqual((self.guides / "images/Visible.png").read_bytes(), b"primary.png")

    def test_incomplete_publication_does_not_fall_back_to_the_old_gallery(self) -> None:
        self.write("Documentation~/images/captures/m/S1.png", b"partial")
        with patch.object(docs_build.subprocess, "run", side_effect=self.render_site):
            with self.assertRaisesRegex(ValueError, "Missing Unity captures"):
                docs_build.build(self.docs, guides_only=True)

    def test_all_sizes_are_staged_without_changing_the_reference_gallery(self) -> None:
        frames = ("S1", "Search", "S2", "S3", "S4", "S5", "S6", "E1", "E2", "E3", "E4")
        for state in frames:
            for size in ("s", "m", "l"):
                self.write(f"Documentation~/images/captures/{size}/{state}.png", (size + state).encode())
        with patch.object(docs_build.subprocess, "run", side_effect=self.render_site):
            with self.assertRaisesRegex(ValueError, "signature"):
                docs_build.build(self.docs, guides_only=True)
            with patch.object(docs_build.media_frames, "pixels") as validate:
                docs_build.build(self.docs, guides_only=True)
        self.assertEqual(validate.call_count, 33)
        screen = (self.guides / "screenshots.md").read_text(encoding="utf-8")
        self.assertIn("## In game", screen)
        self.assertIn("## In the Unity Editor", screen)
        self.assertIn("## Reference images", screen)
        self.assertIn("### Small terminal { #visible }", screen)
        self.assertIn("![Visible terminal](images/Visible.png)", screen)
        for state in frames:
            for size in ("s", "m", "l"):
                name = f"images/captures/{size}/{state}.png"
                self.assertIn(f'href="{name}"', screen)
                self.assertEqual((self.guides / name).read_bytes(), (size + state).encode())
                validate.assert_any_call((size + state).encode(), (1600, 900))

    def test_graphics_site_joins_the_licensed_api_and_all_three_sizes_at_one_revision(self) -> None:
        inputs = self.root / "licensed"
        sha = "b" * 40
        self.write("licensed/api/revision", (sha + "\r\n").encode())
        self.write("licensed/api/xrefmap.yml", b"references: []")
        self.write("licensed/api/ignored.js", b"not for the site")
        for uid in [*docs_build.REQUIRED_API_PAGES, "Terminal", "CommandArg"]:
            self.write(f"licensed/api/{uid}.md", f"# {uid}".encode())
        self.write("licensed/media/revision", sha.encode())
        from test_media_frames import sample

        # Tiny, distinct RGB files exercise the actual decoder and duplicate check.
        sizes = {name: (i, 1) for i, name in enumerate(docs_build.media_frames.expected("docs"), 1)}
        for frame, dimensions in sizes.items():
            self.write("licensed/media/" + frame, sample(*dimensions))
        self.write("Documentation~/images/captures/m/S1.png", b"out of date")

        def render(command: list[str], *, cwd: Path, check: bool) -> None:
            self.assertEqual(command[0], "uv")
            self.render_site(command, cwd=cwd, check=check)
            shutil.copytree(self.guides / "images", self.obj / "_site/images")

        with (
            patch.object(docs_build.subprocess, "check_output", return_value=sha),
            patch.object(docs_build.subprocess, "run", side_effect=render) as run,
            patch.object(docs_build.media_frames, "expected", return_value=sizes),
        ):
            docs_build.build(self.docs, guides_only=False, graphics=inputs)
            self.assertEqual(run.call_count, 1)
            site = self.obj / "_site"
            self.assertEqual((site / "images/captures/revision").read_text().strip(), sha)
            self.assertEqual((site / "images/captures/m/S1.png").read_bytes(), sample(*sizes["docs/m/S1.png"]))
            self.assertEqual(len(list((site / "images/captures").rglob("*.png"))), 33)
            self.assertEqual((self.guides / "api/Terminal.md").read_text(), "# Terminal")
            self.assertFalse((self.guides / "api/ignored.js").exists())
            self.assertIn("(api/CommandArg.md)", (self.guides / "guide.md").read_text())
            for folder, message in (("api", "API revision"), ("media", "Capture revision")):
                with self.subTest(folder=folder):
                    self.write(f"licensed/{folder}/revision", b"bad")
                    with self.assertRaisesRegex(ValueError, message):
                        docs_build.build(self.docs, guides_only=False, graphics=inputs)
                    self.write(f"licensed/{folder}/revision", sha.encode())
            (inputs / "media/docs/l/E4.png").unlink()
            with self.assertRaisesRegex(ValueError, "Capture missing"):
                docs_build.build(self.docs, guides_only=False, graphics=inputs)
            self.assertEqual(run.call_count, 1)

    def test_pages_rejects_a_preview_missing_an_image_or_link(self) -> None:
        from test_media_frames import sample

        site = self.root / "published"
        sha = "b" * 40
        self.write("published/screenshots.html", b"<h1>Screenshots</h1>")
        with self.assertRaisesRegex(ValueError, "gallery revision"):
            docs_build.verify_pages(site, sha)
        self.write("published/images/captures/revision", ("a" * 40).encode())
        with self.assertRaisesRegex(ValueError, "gallery revision"):
            docs_build.verify_pages(site, sha)
        self.write("published/images/captures/revision", (sha + "\n").encode())
        sizes = {name: (i, 1) for i, name in enumerate(docs_build.media_frames.expected("docs"), 1)}
        links = []
        for name, dimensions in sizes.items():
            frame = "images/captures/" + name.removeprefix("docs/")
            self.write("published/" + frame, sample(*dimensions))
            links.append(f'<a href="{frame}">Open</a>')
        with patch.object(docs_build.media_frames, "expected", return_value=sizes):
            text = "".join(links)
            page = site / "screenshots.html"
            page.write_text(text, encoding="utf-8")
            docs_build.verify_pages(site, sha)
            page.write_text(text.replace("images/", "../images/", 1), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "gallery link"):
                docs_build.verify_pages(site, sha)
            page.write_text(text, encoding="utf-8")
            missing = site / "images/captures/l/E4.png"
            missing.unlink()
            with self.assertRaisesRegex(ValueError, "l/E4.png"):
                docs_build.verify_pages(site, sha)
            missing.write_bytes(b"partial")
            with self.assertRaisesRegex(ValueError, "l/E4.png"):
                docs_build.verify_pages(site, sha)

    def test_graphics_site_cannot_fall_back_to_a_guide_preview(self) -> None:
        with self.assertRaisesRegex(ValueError, "API"):
            docs_build.build(self.docs, guides_only=True, graphics=self.root)

    def test_preview_keeps_sample_bytes_and_prefers_pinned_images(self) -> None:
        self.write("tooling~/docs/obj/_site/stale.html", b"stale")
        self.write("tooling~/docs/obj/api/toc.yml", b"stale")
        with patch.object(docs_build.subprocess, "run", side_effect=self.render_site):
            docs_build.build(self.docs, guides_only=True)
        self.assertEqual(
            (self.guides / "guide.md").read_bytes(), b"See [Terminal](api/index.md) and [`CommandArg`](api/index.md).\r\n"
        )
        fonts = self.guides / "assets/fonts"
        self.assertEqual((fonts / "IBM_Plex_Sans/IBMPlexSans-Regular.ttf").read_bytes(), b"plex")
        self.assertEqual((fonts / "JetBrains_Mono/JetBrainsMono-Bold.ttf").read_bytes(), b"mono")
        for family in ("IBM_Plex_Sans", "JetBrains_Mono"):
            self.assertEqual((fonts / family / "OFL.txt").read_bytes(), b"OFL")
        self.assertNotIn("stale", (self.guides / "api/index.md").read_text(encoding="utf-8"))
        self.assertIn("```csharp\n// sample\n```", (self.guides / "sample.md").read_text(encoding="utf-8"))
        self.assertIn("[Example.cs](samples/Example.cs)", (self.guides / "sample.md").read_text(encoding="utf-8"))
        self.assertIn("[Guide](guide.md)", (self.guides / "changelog.md").read_text(encoding="utf-8"))
        self.assertEqual((self.guides / "samples/Example.cs").read_bytes(), b"// sample\r\n")
        self.assertEqual((self.guides / "images/Visible.png").read_bytes(), b"primary.png")
        self.assertEqual((self.guides / "images/Variant.png").read_bytes(), b"variant.png")
        self.assertFalse((self.guides / "images/Closed.png").exists())
        for name in ("dxterminal-mark.svg", "dxterminal-banner.png"):
            asset = Path("assets/brand") / name
            self.assertEqual((self.guides / asset).read_bytes(), (self.root / "Documentation~" / asset).read_bytes())
        screenshots = (self.guides / "screenshots.md").read_text(encoding="utf-8")
        self.assertIn("## Themes { #theme }", screenshots)
        self.assertIn("### Small terminal { #visible }", screenshots)
        self.assertIn("### Variant { #variant }", screenshots)
        self.assertIn("![Visible terminal](images/Visible.png)", screenshots)
        self.assertEqual(screenshots.count("](images/Visible.png)"), 2)
        self.assertEqual(screenshots.count("<details"), 2)
        self.assertIn("2026-01-01T00:00:00Z", screenshots)
        self.assertIn("`Visible`", screenshots)
        self.assertIn("400x500 @ 1x", screenshots)
        self.assertIn("theme `dark`", screenshots)
        self.assertIn("- **Closed** - Closed terminal", screenshots)

    def test_full_build_checks_fresh_metadata_and_cleans_reference_files(self) -> None:
        managed = self.root / "editor modules"
        self.write("editor modules/UnityEngine.CoreModule.dll", b"module")
        self.write("editor modules/Unrelated.dll", b"skip")

        for failure in (None, "incomplete", "docfx"):
            with self.subTest(failure=failure):
                self.write("tooling~/docs/obj/api/stale.yml", b"items:")
                self.write("tooling~/docs/obj/unity-refs/old.dll", b"stale")

                def run(command: list[str], *, cwd: Path, check: bool) -> None:
                    if command != ["dotnet", "docfx", "metadata", "docfx.json"]:
                        self.render_site(command, cwd=cwd, check=check)
                        return
                    self.assertTrue(check)
                    self.assertEqual(cwd, self.docs)
                    self.assertFalse(self.api.exists())
                    self.assertEqual([file.name for file in self.refs.iterdir()], ["UnityEngine.CoreModule.dll"])
                    if failure == "docfx":
                        raise subprocess.CalledProcessError(7, command)
                    self.api.mkdir()
                    (self.api / "toc.yml").write_bytes(b"")
                    for uid in docs_build.REQUIRED_API_PAGES:
                        (self.api / f"{uid}.yml").write_bytes(b"toc:" if failure else b"items:")

                with (
                    patch.dict(os.environ, {"UNITY_EDITOR_MANAGED": str(managed)}),
                    patch.object(docs_build.subprocess, "run", side_effect=run) as child,
                ):
                    if failure == "docfx":
                        with self.assertRaises(subprocess.CalledProcessError):
                            docs_build.build(self.docs, guides_only=False)
                    elif failure == "incomplete":
                        with self.assertRaisesRegex(ValueError, "API extraction dropped 11 required"):
                            docs_build.build(self.docs, guides_only=False)
                    else:
                        docs_build.build(self.docs, guides_only=False)
                        guide = (self.guides / "guide.md").read_text(encoding="utf-8")
                        self.assertIn("[Terminal](api/Terminal.md)", guide)
                        self.assertIn("[`CommandArg`](api/CommandArg.md)", guide)
                        index = (self.guides / "api/index.md").read_text(encoding="utf-8")
                        self.assertIn("Terminal.md", index)
                        namespaces = index.split("## All namespaces")[1]
                        self.assertIn("(WallstopStudios.DxCommandTerminal.Backend.md)", namespaces)
                        self.assertNotIn("Backend.CommandArg", namespaces)
                self.assertEqual(child.call_count, 2 if failure else 4)
                self.assertFalse(self.refs.exists())

    def test_api_preserves_member_links_and_removes_the_second_theme(self) -> None:
        self.write("tooling~/docs/obj/docfx/Stale.html", b"stale")
        with patch.object(docs_build.subprocess, "run", side_effect=self.render_site):
            docs_build.stage_guides(self.root, self.docs, guides_only=False)
        api = self.guides / "api"
        page = (api / "Terminal.md").read_text(encoding="utf-8")
        self.assertIn("# Class Terminal", page)
        self.assertIn("Namespace Example.Game", re.sub(r"<[^>]*>", "", page))
        self.assertIn("## Methods", page)
        self.assertIn("#method", page)
        self.assertEqual(page.count('id="group"'), 1)
        self.assertIn("Get(<wbr>int) { #number", page)
        self.assertIn('href="CommandArg.html#type"', page)
        self.assertIn("```csharp\nGet<T>(int[] data)\n```", page)
        self.assertIn("Base.GetHashCode()", page)
        self.assertIn("<summary>Inherited Members</summary>", page)
        self.assertNotIn("Old menu", page)
        self.assertNotIn("Footer", page)
        self.assertEqual((api / "xrefmap.yml").read_bytes(), b"references: []")
        for name in ("Stale.md", "manifest.json", "public", "Terminal.html"):
            self.assertFalse((api / name).exists(), name)

    def test_home_uses_the_new_unity_frame_only_in_builds_with_a_gallery(self) -> None:
        config: api_nav.SiteConfig = {"docs_dir": str(self.guides), "nav": [], "extra": {"other": True}}
        api_nav.on_config(config)
        self.assertEqual(config["extra"], {"other": True, "unity_gallery": False})
        self.write("tooling~/docs/obj/guides/images/captures/m/S1.png", b"published")
        api_nav.on_config(config)
        self.assertEqual(config["extra"], {"other": True, "unity_gallery": True})

    def test_api_navigation_keeps_namespaces_and_nested_types_together(self) -> None:
        config: api_nav.SiteConfig = {"docs_dir": str(self.guides), "nav": [{"API": "api/index.md"}], "extra": {}}
        api_nav.on_config(config)
        self.assertEqual(config["nav"], [{"API": "api/index.md"}])
        prefix = "WallstopStudios.DxCommandTerminal."
        for name in ("UI", "UI.Bindings.Key", "Backend", "Backend.Parser-1"):
            self.write(f"tooling~/docs/obj/guides/api/{prefix}{name}.md", b"# Example")
        api_nav.on_config(config)
        self.assertEqual(config["nav"], [{"API": [
            {"API reference": "api/index.md"},
            {"Namespaces": [
                {"Backend": [
                    {"Backend namespace": f"api/{prefix}Backend.md"},
                    {"Parser&lt;T&gt;": f"api/{prefix}Backend.Parser-1.md"},
                ]},
                {"UI": [
                    {"UI namespace": f"api/{prefix}UI.md"},
                    {"Bindings.Key": f"api/{prefix}UI.Bindings.Key.md"},
                ]},
            ]},
        ]}])

    def test_missing_or_incomplete_api_body_aborts_build(self) -> None:
        for body in ("", "<article></article>", '<article><h1 id="a">Broken</h1>'):
            with self.subTest(body=body):
                page = self.obj / "Terminal.html"
                self.write("tooling~/docs/obj/Terminal.html", body.encode("utf-8"))
                with self.assertRaisesRegex(ValueError, "Terminal.html"):
                    docs_build.api_markdown(page)

    def test_strict_build_failure_propagates(self) -> None:
        def reject(command: list[str], *, cwd: Path, check: bool) -> None:
            self.assertTrue(check)
            if "mkdocs" in command:
                raise subprocess.CalledProcessError(2, command)

        with patch.object(docs_build.subprocess, "run", side_effect=reject):
            with self.assertRaises(subprocess.CalledProcessError):
                docs_build.build(self.docs, guides_only=True)

    def test_public_generic_api_link_keeps_its_member_anchor(self) -> None:
        self.write(
            "Documentation~/guide.md",
            b"[Parser](https://ambiguous-interactive.github.io/DxTerminal/api/Parser-1.html#type)",
        )
        with patch.object(docs_build.subprocess, "run", side_effect=self.render_site):
            docs_build.stage_guides(self.root, self.docs, guides_only=False)
        self.assertEqual((self.guides / "guide.md").read_text(encoding="utf-8"), "[Parser](api/Parser-1.md#type)")

    def test_unknown_public_api_link_aborts_the_complete_site(self) -> None:
        self.write(
            "Documentation~/missing.md",
            b"[Missing](https://ambiguous-interactive.github.io/DxTerminal/api/Unknown.Type.html)",
        )
        with patch.object(docs_build.subprocess, "run", side_effect=self.render_site):
            with self.assertRaisesRegex(ValueError, "Unknown.Type"):
                docs_build.stage_guides(self.root, self.docs, guides_only=False)

    def test_missing_example_is_an_error(self) -> None:
        (self.root / "Samples~/TerminalCommands/Example.cs").unlink()
        with patch.object(docs_build.subprocess, "run"):
            with self.assertRaisesRegex(ValueError, r"Example\.cs"):
                docs_build.build(self.docs, guides_only=True)


class PublishedGuideTests(unittest.TestCase):
    """Compare the shipped reference tables with the declarations they describe."""

    root = Path(__file__).resolve().parents[3]
    guides = root / "Documentation~"
    runtime = root / "Runtime/CommandTerminal"

    def test_demo_offers_each_dx_theme_and_uses_defined_roles(self) -> None:
        styles = (self.root / "Styles/Themes/DxThemes.uss").read_text(encoding="utf-8-sig")
        template = (self.root / "tooling~/docs/overrides/main.html").read_text(encoding="utf-8")
        home = (self.guides / "assets/home.css").read_text(encoding="utf-8")
        blocks = dict(re.findall(r"\.([\w-]+-theme)\s*\{([^}]+)\}", styles))
        choices = re.findall(r'<option value="([\w-]+-theme)">', template)
        roles = set(re.findall(r"var\((--dxt-[\w-]+)\)", home))
        self.assertIn("--dxt-accent", roles)
        self.assertIn("dx-dark-theme", choices)
        self.assertCountEqual(blocks.keys(), choices)
        for name, block in blocks.items():
            with self.subTest(theme=name):
                declared = set(re.findall(r"(--dxt-[\w-]+)\s*:", block))
                self.assertFalse(roles - declared, f"Missing theme roles in {name}")

    def test_gallery_titles_identify_each_screenshot(self) -> None:
        catalog = self.root / "tooling~/scripts/t11/scenario-catalog.json"
        entries = json.loads(catalog.read_text(encoding="utf-8"))["scenarios"]
        titles = []
        for name, entry in entries.items():
            if entry.get("baselined") is False:
                continue
            with self.subTest(name=name):
                title = entry.get("title", "").strip()
                self.assertTrue(title)
                self.assertNotEqual(title, name)
                self.assertNotEqual(entry["summary"], title)
                titles.append(title)
        self.assertTrue(titles)
        self.assertEqual(len(titles), len(set(titles)))

    def test_homepage_example_has_one_copy_control(self) -> None:
        template = (self.root / "tooling~/docs/overrides/main.html").read_text(encoding="utf-8")
        self.assertEqual(template.count('id="copy-code"'), 1)
        # Without no-copy, Material inserts another button before the example.
        self.assertRegex(template, r'<pre [^>]*class="no-copy"[^>]*>\s*<code id="dx-source">')

    def test_homepage_names_the_command_field_and_focusable_example(self) -> None:
        template = (self.root / "tooling~/docs/overrides/main.html").read_text(encoding="utf-8")
        self.assertIn('<label for="dx-input" aria-hidden="true">', template)
        self.assertRegex(template, r'<input id="dx-input" [^>]*aria-label="Example command"')
        self.assertRegex(template, r'<pre [^>]*tabindex="0" role="region" aria-label="C# example"')

    def test_guide_scripts_load_together(self) -> None:
        config = (self.root / "tooling~/docs/mkdocs.yml").read_text(encoding="utf-8")
        sections = re.findall(r"^extra_javascript:\n((?: +[^\n]+\n)+)", config, re.MULTILINE)
        self.assertEqual(len(sections), 1)
        for script in ("assets/search.js", "assets/tables.js", "assets/navigation.js"):
            self.assertIn(f"- {script}\n", sections[0])
            self.assertTrue((self.guides / script).is_file())

    def test_search_splits_generic_type_names_as_readers_type_them(self) -> None:
        config = (self.root / "tooling~/docs/mkdocs.yml").read_text(encoding="utf-8")
        separators = re.findall(r"^ +separator: '([^']+)'$", config, re.MULTILINE)
        self.assertEqual(len(separators), 1)
        for title, expected in (
            ("Class CommandArgumentSpec<T>", ["Class", "CommandArgumentSpec", "T"]),
            ("TryGet<T>(out T)", ["TryGet", "T", "(out", "T)"]),
            ("Built-in commands", ["Built", "in", "commands"]),
            ("Copy with trace", ["Copy", "with", "trace"]),
        ):
            for text in (title, html.escape(title)):
                with self.subTest(text=text):
                    tokens = [word for word in re.split(separators[0], text) if word]
                    self.assertEqual(tokens, expected)

    def test_required_topics_are_reachable_from_navigation(self) -> None:
        config = (self.root / "tooling~/docs/mkdocs.yml").read_text(encoding="utf-8")
        nav = config.split("\nnav:\n", 1)[1]
        for topic in ("open", "actions", "watches", "build-profiles", "touch-and-gamepad", "builtins", "settings"):
            with self.subTest(topic=topic):
                self.assertIn(f": {topic}.md\n", nav)
                self.assertTrue((self.guides / f"{topic}.md").is_file())

    def test_builtin_table_lists_each_command_and_its_tier(self) -> None:
        code = (self.runtime / "Backend/BuiltinCommands.cs").read_text(encoding="utf-8")
        names = []
        for match in re.finditer(r"\[RegisterCommand\((.*?)\)\]", code, re.DOTALL):
            args = match[1]
            name = re.search(r'Name\s*=\s*"([^"]+)"', args)
            tier = re.search(r'Tier\s*=\s*CommandTier\.(\w+)', args)
            if not name:
                self.fail(f"Built-in command needs a name: {args}")
            names.append((name[1], tier[1] if tier else "Developer"))
        self.assertTrue(names)
        table = (self.guides / "builtins.md").read_text(encoding="utf-8")
        rows = re.findall(r"^\|\s*`([a-z-]+)(?: [^`]+)?`\s*\|\s*(\w+)\s*\|", table, re.MULTILINE)
        self.assertCountEqual(rows, names)

    def test_input_guide_lists_default_player_input_messages(self) -> None:
        code = (self.runtime / "Input/TerminalPlayerInputController.cs").read_text(encoding="utf-8")
        names = re.findall(r'public string \w+ActionName\s*=\s*"([^"]+)"', code)
        self.assertTrue(names)
        guide = (self.guides / "touch-and-gamepad.md").read_text(encoding="utf-8")
        for name in names:
            self.assertIn(f"`{name}`", guide)

    def test_quick_start_covers_the_creation_menu_and_a_first_command(self) -> None:
        code = (self.root / "Editor/TerminalSetup.cs").read_text(encoding="utf-8")
        menu = re.findall(r'\[MenuItem\("(GameObject/[^"]+)"', code)
        self.assertEqual(len(menu), 1)
        path = menu[0].replace("/", " > ")
        for page in (self.root / "README.md", self.guides / "install.md"):
            with self.subTest(page=page.name):
                self.assertIn(path, page.read_text(encoding="utf-8"))
        guide = (self.guides / "install.md").read_text(encoding="utf-8")
        examples = re.findall(r"^```csharp\n(.*?)^```", guide, re.MULTILINE | re.DOTALL)
        self.assertTrue(examples)
        names = re.findall(r'\[RegisterCommand\("([^"]+)"', examples[0])
        self.assertEqual(len(names), 1)
        self.assertIn(f"`{names[0]}`", guide.split(examples[0])[1])

    def test_readme_and_quick_start_commands_can_share_a_project(self) -> None:
        class_names: set[str] = set()
        for page in (self.root / "README.md", self.guides / "install.md"):
            text = page.read_text(encoding="utf-8")
            examples = re.findall(r"^```csharp\n(.*?)^```", text, re.MULTILINE | re.DOTALL)
            self.assertTrue(examples)
            names = re.findall(r"public static class (\w+)", examples[0])
            self.assertEqual(len(names), 1)
            self.assertIn(f"{names[0]}.cs", text)
            self.assertNotIn(names[0], class_names)
            class_names.add(names[0])

    def test_gamepad_guide_covers_the_shipped_action_map(self) -> None:
        asset = self.runtime / "Input/DxTerminal.inputactions"
        data = json.loads(asset.read_text(encoding="utf-8"))
        guide = (self.guides / "touch-and-gamepad.md").read_text(encoding="utf-8")
        self.assertIn(asset.name, guide)
        for action in data["maps"][0]["actions"]:
            self.assertIn(f"`{action['name']}`", guide)

    def test_package_readme_is_short_and_links_to_the_guides(self) -> None:
        readme = (self.root / "README.md").read_bytes()
        self.assertLessEqual(len(readme), 8192)
        # Tarballs omit Documentation~, so these links must also work away from GitHub.
        text = readme.decode("utf-8")
        self.assertNotIn("](Documentation~/", text)
        paths = re.findall(r"\]\(https://ambiguous-interactive\.github\.io/DxTerminal/([\w-]+)\.html\)", text)
        self.assertIn("topics", paths)
        for path in paths:
            self.assertTrue((self.guides / f"{path}.md").is_file(), f"README link missing: {path}")

    def test_readme_keeps_links_to_the_original_media_without_embedding_them(self) -> None:
        text = (self.root / "README.md").read_text(encoding="utf-8")
        archive = "https://raw.githubusercontent.com/Ambiguous-Interactive/DxTerminal/master/Media/"
        for name in ("Hotkeys.png", "ManagedStrippingLevel.png", "demo.gif"):
            with self.subTest(name=name):
                self.assertTrue((self.root / "Media" / name).is_file())
                self.assertRegex(text, rf"(?<!!)\[[^\]\n]+\]\({re.escape(archive + name)}\)")
