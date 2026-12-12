"""Check the Callgrind input contract with small, inspectable profiles."""

from __future__ import annotations

import sys
from pathlib import Path
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from log_search_profile import attribute, summarize

MAP = [
    "0x1020 10 instance bool [testhost] B::Hit()[Optimized]",
    "0x1000 10 instance void [testhost] A::Scan()[Optimized]",
]
HEADER = ["positions: instr line", "events: Ir", "summary: 61"]


class Attribution(unittest.TestCase):
    def test_charges_each_instruction_once_and_excludes_the_call_edge(self) -> None:
        lines = [
            *HEADER, "fn=???", "0x1000 0 5", "0x100c 0 11", "calls=1 0x1020 0",
            "0x100c 0 19", "0x1010 0 13", "0x1020 0 19", "0x2000 0 13",
        ]
        self.assertEqual(attribute(MAP, lines), {
            "instance void [testhost] A::Scan()[Optimized]": 16,
            "instance bool [testhost] B::Hit()[Optimized]": 19,
        })

    def test_refuses_empty_maps_and_mismatched_profiles(self) -> None:
        for perf, profile in [
            ([], [*HEADER, "0x1000 0 8"]),
            (MAP, [*HEADER, "0x8000 0 8"]),
            (MAP, ["positions: line", "events: Ir", "0x1000 0 8"]),
            (MAP, ["positions: instr line", "events: Dr", "0x1000 0 8"]),
            (MAP, [*HEADER, "0x1000 0 8", "+1 0 12"]),
            (MAP, [*HEADER, "0x1000 0 8", "calls=2 0x1020 0"]),
        ]:
            with self.subTest(perf=perf, profile=profile), self.assertRaises(ValueError):
                attribute(perf, profile)

    def test_summarizes_all_samples_without_discarding_the_maximum(self) -> None:
        samples = list(range(1000, 0, -1))
        self.assertEqual(summarize(samples), {"n": 1000, "median": 500.5, "p95": 950, "max": 1000})
        self.assertEqual(samples[0], 1000)
