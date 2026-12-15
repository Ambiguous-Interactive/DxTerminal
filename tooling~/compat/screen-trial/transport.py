"""Verify private desktop transport independently of Unity."""
from __future__ import annotations

import json
import os
from pathlib import Path
import secrets
import subprocess
import tempfile
import time

from windows import Desktop, EXPECTED, require

MOUSE = [
    (129, 37, False), (129, 37, True), (134, 37, True), (138, 37, True),
    (142, 37, True), (147, 37, True), (152, 37, True), (156, 37, True),
    (160, 37, True), (165, 37, True), (165, 37, False), (528, 88, False),
    (528, 88, True), (528, 88, False), (136, 141, False), (136, 141, True),
    (136, 141, False), (229, 141, False), (229, 141, True), (229, 141, False),
    (849, 15, False), (849, 15, True), (849, 15, False), (764, 15, False),
    (764, 15, True), (764, 15, False), (764, 15, False), (764, 15, True),
    (764, 15, False), (849, 15, False), (849, 15, True), (849, 15, False),
    (392, 15, False), (392, 15, True), (392, 15, False), (475, 15, False),
    (475, 15, True), (475, 15, False), (517, 15, False), (517, 15, True),
    (517, 15, False), (788, 372, False), (788, 372, True), (788, 372, False),
    (678, 372, False), (678, 372, True), (678, 372, False), (314, 372, False),
    (314, 372, True), (314, 372, False), (904, 262, False), (904, 262, True),
    (904, 262, False), (206, 698, False), (206, 698, True), (206, 698, False),
    (195, 491, False), (195, 491, True), (195, 491, False), (206, 698, False),
    (206, 698, True), (206, 698, False), (147, 516, False), (147, 516, True),
    (147, 516, False), (244, 516, False), (244, 516, True), (244, 516, False),
    (206, 470, False), (206, 470, True), (206, 470, False), (50, 516, False),
    (50, 516, True), (50, 516, False), (340, 516, False), (340, 516, True),
    (340, 516, False), (549, 80, False), (549, 80, True), (549, 80, False),
]


def replay(root: Path, desktop: Desktop) -> None:
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    exe = root / "Test.exe"
    subprocess.run([str(compiler), "/nologo", "/warnaserror", "/target:winexe", "/out:" + str(exe),
                    "/reference:System.Windows.Forms.dll", "/reference:System.Drawing.dll",
                    str(Path(__file__).with_name("Transport.cs"))], check=True)
    seed = "dx-" + secrets.token_hex(16)
    desktop.seed(seed)
    with subprocess.Popen([str(exe), seed], cwd=root) as game:
        try:
            desktop.game = game
            deadline = time.monotonic() + 12
            while not (root / "ready").is_file():
                require(game.poll() is None and time.monotonic() < deadline, "Fixture did not start")
                desktop.pump(0.01)
            controls = iter(MOUSE)
            for n in range(1, 100):
                action = EXPECTED.get(n, "mouse")
                x, y, down = next(controls) if action == "mouse" else (0, 0, False)
                event = dict(id=n, action=action, x=x, y=y, down=down)
                (root / f"event-{n}.json").write_text(json.dumps(event))
                desktop.step()
                require((root / f"event-{n}.done").exists(), "Incomplete input")
            require(next(controls, None) is None and len(desktop.key_events) == 88, "Unexpected event count")
            require(len(desktop.moves) == 80 and [v for _, v in desktop.transitions] == [True, False] * 24, "Button events differ")
            require(len(desktop.hashes) == 5, "Missing clipboard values")
            (root / "finish").touch()
            require(game.wait(timeout=10) == 0, "Fixture failed")
            result = (root / "result").read_text(encoding="utf-8-sig")
            print("Result", result, flush=True)
            require(result.startswith("True,24,24,44,44,3,2,1,1,1,29"), "Invalid fixture response")
            require(desktop.contents() == seed, "Failure restoring clipboard")
        finally:
            if game.poll() is None:
                game.kill()
                game.wait(timeout=5)
    print("Native transport passed all 99 requests, 44 key pairs, 24 button pairs and five distinct clipboard checks")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as tmp:
        out = Path(tmp)
        link = Desktop(out)
        try:
            replay(out, link)
        finally:
            link.destroy(link.clip)
