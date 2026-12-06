"""Check tokens.json against its gates. Translucent colors are composited over each backdrop; the worst case counts.

    python3 source/visual-restore/contrast.py
"""
import json
import re
from pathlib import Path

DATA = json.loads((Path(__file__).resolve().parent / "tokens.json").read_text())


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
    value = DATA["roles"][role][theme]
    if value.startswith("="):
        return color(theme, value[1:])
    return parse(value)


failures = 0
for theme in DATA["themes"]:
    for name, gate in DATA["gates"].items():
        for bg in gate["bg"]:
            for fg in gate["fg"]:
                worst = min(
                    ratio(over(color(theme, fg), over(color(theme, bg), parse(backdrop))), over(color(theme, bg), parse(backdrop)))
                    for backdrop in DATA["backdrops"]
                )
                mark = "ok  " if worst >= gate["min"] else "FAIL"
                failures += worst < gate["min"]
                if worst < gate["min"] or fg == "ink" and bg == "text-selection":
                    print(f"{mark} {theme:9} {fg:15} on {bg:15} {worst:5.2f} (min {gate['min']})")
print(f"{failures} failing pairs")
raise SystemExit(1 if failures else 0)
