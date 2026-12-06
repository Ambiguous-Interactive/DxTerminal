"""Check tokens.json: ThemeContrast.Pairs plus the pairs F2 adds.

Translucent colors are composited over black, mid grey and white; the worst case counts.
The repo gate is Runtime/CommandTerminal/Themes/ThemeContrast.cs; this script mirrors it.

    python3 source/visual-restore/contrast.py
"""
import json
import re
from pathlib import Path

DATA = json.loads((Path(__file__).resolve().parent / "tokens.json").read_text())
TABLE = {**DATA["roles"], **DATA["syntax"]}
BACKDROPS = [(0, 0, 0, 1.0), (128, 128, 128, 1.0), (255, 255, 255, 1.0)]


def parse(value):
    if value.startswith("#"):
        return tuple(int(value[i:i + 2], 16) for i in (1, 3, 5)) + (1.0,)
    r, g, b, a = (float(x) for x in re.findall(r"[\d.]+", value))
    return (r, g, b, a)


def over(top, bottom):
    a = top[3]
    return tuple(top[i] * a + bottom[i] * (1 - a) for i in range(3)) + (1.0,)


def luminance(c):
    def ch(v):
        v /= 255
        return v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4
    return 0.2126 * ch(c[0]) + 0.7152 * ch(c[1]) + 0.0722 * ch(c[2])


def ratio(a, b):
    hi, lo = sorted((luminance(a), luminance(b)), reverse=True)
    return (hi + 0.05) / (lo + 0.05)


def color(theme, role):
    value = TABLE[role][theme]
    return color(theme, value[1:]) if value.startswith("=") else parse(value)


failures = 0
for theme in DATA["themes"]:
    for group in ("existing", "new"):
        for fg, bg, minimum in DATA["gates"][group]:
            if theme == "Dx High Contrast" and minimum >= 4.5:
                minimum = DATA["gates"]["highContrastText"]
            worst = min(ratio(over(color(theme, fg), over(color(theme, bg), b)), over(color(theme, bg), b)) for b in BACKDROPS)
            if worst < minimum or group == "new":
                failures += worst < minimum
                print(f"{'FAIL' if worst < minimum else 'ok  '} {group:8} {theme:16} {fg:12} on {bg:14} {worst:5.2f} (min {minimum})")
print(f"{failures} failing pairs")
raise SystemExit(1 if failures else 0)
