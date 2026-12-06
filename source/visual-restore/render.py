"""Render the visual-restore target boards to PNG captures and static HTML.

Needs no Claude or GitHub login. Run from the branch root:

    uv run --isolated --with playwright python -m playwright install chromium
    uv run --isolated --with playwright python source/visual-restore/render.py

On a bare Linux host, also run `playwright install-deps chromium` once.
"""

import json
from pathlib import Path

from playwright.sync_api import sync_playwright

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
CAPTURES = ROOT / "captures" / "visual-restore"
BOARDS = ROOT / "boards" / "visual-restore"
CANVAS = json.loads((HERE / "canvas.json").read_text())

# (board file, props, state overrides, output name, crop height or None)
CASES = [
    ("Main.dc.html", {}, {}, "target-audit", None),
    ("Tokens.dc.html", {}, {}, "target-tokens", None),
    ("Terminal.dc.html", {"theme": "Dx Dark"}, {}, "target-terminal-dark", 660),
    ("Terminal.dc.html", {"theme": "Dx Paper"}, {}, "target-terminal-paper", 660),
    ("Terminal.dc.html", {"theme": "Phosphor"}, {}, "target-terminal-phosphor", 660),
    ("Terminal.dc.html", {"theme": "Dx Dark"}, {"off": {"warning": True, "message": True}}, "target-terminal-dark-chips-off", 660),
    ("QuickLaunch.dc.html", {"theme": "Dx Dark"}, {}, "target-ql-dark", 480),
    ("QuickLaunch.dc.html", {"theme": "Dx Paper"}, {}, "target-ql-paper", 480),
    ("QuickLaunch.dc.html", {"theme": "Phosphor"}, {}, "target-ql-phosphor", 480),
    ("QuickLaunch.dc.html", {"theme": "Dx Dark"}, {"q": "", "sel": 0}, "target-ql-dark-empty", 480),
    ("QuickLaunch.dc.html", {"theme": "Dx Dark"}, {"q": "c", "sel": 1}, "target-ql-dark-second-row", 480),
    ("QuickLaunch.dc.html", {"theme": "Dx Dark"}, {"q": "captur3", "failed": True}, "target-ql-dark-no-match", 480),
]


def main() -> None:
    CAPTURES.mkdir(parents=True, exist_ok=True)
    BOARDS.mkdir(parents=True, exist_ok=True)
    harness = (HERE / "harness.js").read_text()
    # A page file inside this folder lets relative image paths resolve.
    host = HERE / "_render_host.html"
    host.write_text("<!doctype html><html><head><meta charset='utf-8'></head><body style='margin:0'><div id='root'></div></body></html>")
    try:
        with sync_playwright() as p:
            browser = p.chromium.launch(args=["--disable-dev-shm-usage", "--no-sandbox", "--disable-gpu", "--allow-file-access-from-files"])
            for name, props, state, slug, crop in CASES:
                board = CANVAS["boards"][name]
                w, h = board["w"], board["h"]
                page = browser.new_page(viewport={"width": w, "height": h})
                page.goto(host.as_uri())
                page.add_script_tag(content=harness)
                page.evaluate("([s,p,st]) => renderDc(s,p,st)", [(HERE / name).read_text(), props, state])
                try:
                    page.wait_for_load_state("networkidle", timeout=8000)
                except Exception:
                    pass
                page.evaluate("document.fonts.ready")
                page.wait_for_timeout(400)
                page.screenshot(path=str(CAPTURES / f"{slug}.png"), clip={"x": 0, "y": 0, "width": w, "height": crop or h})
                html = page.evaluate("() => { document.querySelectorAll('script').forEach(s => s.remove()); return '<!doctype html>\\n' + document.documentElement.outerHTML; }")
                (BOARDS / f"{slug}.html").write_text(html)
                print(slug)
                page.close()
            browser.close()
    finally:
        host.unlink(missing_ok=True)


if __name__ == "__main__":
    main()
