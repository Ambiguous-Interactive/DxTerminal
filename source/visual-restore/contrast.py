"""Check tokens.json with the same method as ThemeContrast.Measure.

For each backdrop (black, mid grey, white): put the surface over it, then the
background role over that (unless the background is the surface), then the
foreground. The worst ratio counts. Dx High Contrast uses the stricter limits
from ThemeContrastTests.HighContrastCases.

    python3 source/visual-restore/contrast.py
"""
import json
import re
from pathlib import Path

DATA = json.loads((Path(__file__).resolve().parent / "tokens.json").read_text())
TABLE = {**DATA["roles"], **DATA["syntax"]}
BACKDROPS = [(0.0, 0.0, 0.0, 1.0), (128 / 255, 128 / 255, 128 / 255, 1.0), (1.0, 1.0, 1.0, 1.0)]
HIGH_CONTRAST = "Dx High Contrast"


def parse(value):
    if value.startswith("#"):
        return tuple(int(value[i:i + 2], 16) / 255 for i in (1, 3, 5)) + (1.0,)
    numbers = [float(x) for x in re.findall(r"[\d.]+", value)]
    return (numbers[0] / 255, numbers[1] / 255, numbers[2] / 255, numbers[3] if len(numbers) > 3 else 1.0)


def over(top, bottom):
    a = top[3]
    return tuple(top[i] * a + bottom[i] * (1 - a) for i in range(3)) + (1.0,)


def luminance(c):
    def ch(v):
        return v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4
    return 0.2126 * ch(c[0]) + 0.7152 * ch(c[1]) + 0.0722 * ch(c[2])


def color(theme, role):
    value = TABLE[role][theme]
    return color(theme, value[1:]) if value.startswith("=") else parse(value)


def measure(theme, fg, bg):
    worst = float("inf")
    for backdrop in BACKDROPS:
        base = over(color(theme, "surface"), backdrop)
        back = base if bg == "surface" else over(color(theme, bg), base)
        front = over(color(theme, fg), back)
        lf, lb = luminance(front), luminance(back)
        worst = min(worst, (max(lf, lb) + 0.05) / (min(lf, lb) + 0.05))
    return worst


failures = 0
for theme in DATA["themes"]:
    pairs = [(g, *p) for g in ("existing", "new") for p in DATA["gates"][g]]
    if theme == HIGH_CONTRAST:
        pairs.append(("existing", "line", "surface", 3.0))
    for group, fg, bg, minimum in pairs:
        if theme == HIGH_CONTRAST:
            minimum = DATA["gates"]["highContrastText"] if minimum >= 4.5 else DATA["gates"]["highContrastOutline"]
        worst = measure(theme, fg, bg)
        if worst < minimum:
            failures += 1
        if worst < minimum or group == "new":
            print(f"{'FAIL' if worst < minimum else 'ok  '} {group:8} {theme:26} {fg:12} on {bg:14} {worst:5.2f} (min {minimum})")
print(f"{failures} failing pairs")
raise SystemExit(1 if failures else 0)
