import json, sys
from pathlib import Path
from playwright.sync_api import sync_playwright
HERE = Path(__file__).resolve().parent
P = Path(sys.argv[1]); OUT = Path(sys.argv[2])
C = json.loads((P / "canvas.json").read_text())
CASES = [
  ("Terminal.dc.html", {"theme": "Dx Dark"}, {}, "target-terminal-dark"),
  ("Terminal.dc.html", {"theme": "Dx Paper"}, {}, "target-terminal-paper"),
  ("Terminal.dc.html", {"theme": "Phosphor"}, {}, "target-terminal-phosphor"),
  ("QuickLaunch.dc.html", {"theme": "Dx Dark"}, {}, "target-ql-dark"),
  ("QuickLaunch.dc.html", {"theme": "Dx Paper"}, {}, "target-ql-paper"),
  ("QuickLaunch.dc.html", {"theme": "Phosphor"}, {}, "target-ql-phosphor"),
  ("Tokens.dc.html", {}, {}, "target-tokens"),
]
h = (HERE / "harness.js").read_text()
with sync_playwright() as p:
    b = p.chromium.launch(args=["--disable-dev-shm-usage", "--no-sandbox", "--disable-gpu"])
    for name, props, st, slug in CASES:
        bd = C["boards"][name]
        pg = b.new_page(viewport={"width": bd["w"], "height": bd["h"]})
        pg.set_content("<!doctype html><html><head><meta charset='utf-8'></head><body style='margin:0'><div id='root'></div></body></html>")
        pg.add_script_tag(content=h)
        pg.evaluate("([s,p,st]) => renderDc(s,p,st)", [(P / name).read_text(), props, st])
        try: pg.wait_for_load_state("networkidle", timeout=8000)
        except Exception: pass
        pg.evaluate("document.fonts.ready")
        pg.wait_for_timeout(500)
        ch = pg.evaluate("document.documentElement.scrollHeight")
        print(slug, "content height", ch, "frame", bd["h"])
        pg.screenshot(path=str(OUT / f"{slug}.png"), clip={"x":0,"y":0,"width":bd["w"],"height":bd["h"]})
        pg.close()
    b.close()
