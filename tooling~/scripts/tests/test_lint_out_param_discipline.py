"""Contract tests for out-parameter assignment discipline."""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from lint_braced_bodies import tokenize
from lint_out_param_discipline import Parser, analyze_source

EXEMPT = (
    ('per-path arm assignments joining a shared return (TryEatArgument shape)', """\
bool TryEat(string s, out int arg) {
        if (s.Length == 0) {
            arg = 0;
            return false;
        }
        if (s[0] == '"') {
            arg = Parse(s);
        } else {
            arg = Parse(s);
        }
        return true;
    }
"""),
    ('a straight-line assignment before the return', """\
bool TryOne(out int v) { v = Compute(); return 0 < v; }
"""),
    ('a tail run of out-param assignments before the return (TrySerializeValue shape)', """\
bool TryTail(out string insertion, out bool quoted) {
        insertion = Wrap(value);
        quoted = false;
        return !wrapped;
    }
"""),
    ('an assignment used by plain statements before the return (TryWriteManifestFile tail)', """\
bool TryWrite(out string path) {
        string name = Unique();
        path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        return true;
    }
"""),
    ('a retry loop whose out parameter is only assigned at the call site', """\
bool TryRetry(out Lease lease) {
        for (int attempt = 0; attempt < 3; attempt++) {
            if (pool.TryClaim(out lease)) {
                return true;
            }
        }
        lease = null;
        return false;
    }
"""),
    ('assignments inside a loop body', """\
int FirstEven(List<int> items, out int found) {
        foreach (int item in items) {
            found = item;
            if (item % 2 == 0) {
                return item;
            }
        }
        found = 0;
        return -1;
    }
"""),
    ('per-path try/catch assignment', """\
bool TryLoad(out string text) {
        try {
            text = File.ReadAllText(p);
            return true;
        } catch (Exception e) {
            Log(e.Message);
            text = null;
            return false;
        }
    }
"""),
    ('switch sections: assignment then break, and fall-through into the next section', """\
bool TryMode(int mode, out int value) {
        switch (mode) {
            case Mode.A:
                value = 1;
                break;
            case Mode.B:
                value = 2;
                if (!ready) {
                    return false;
                }
                break;
            default:
                value = 0;
                break;
        }
        return true;
    }
"""),
    ('an expression-bodied member', """\
bool TryParse(string s, out int v) => int.TryParse(s, out v);
"""),
    ('discarded out arguments', """\
int Count(object o) { return o is Foo { Bar: int _ } ? 1 : 0; }
"""),
    ('call-site `out var` is an argument, not a parameter', """\
void Caller() {
        if (map.TryGetValue(key, out var value)) {
            Use(value);
        }
    }
"""),
    ('a delegate declaration has no body', """\
delegate bool TryParser(string input, out int value);
"""),
    ('attributes on the out parameter', """\
bool TryRead([Out] out int value) { value = Read(); return 0 < value; }
"""),
    ('a local function with its own out params is independent of the enclosing one', """\
bool Outer(out int v) {
        v = Compute();
        return Inner(out int inner, v);
        bool Inner(out int inner, int seed) {
            inner = seed + 1;
            return true;
        }
    }
"""),
    ('an else-if chain where every arm assigns before the shared return', """\
bool TryMode(bool a, bool b, out int v) {
        if (a) {
            v = 1;
        } else if (b) {
            v = 2;
        } else {
            v = 3;
        }
        return 0 < v;
    }
"""),
    ('a dangling if arm whose call assigns the out parameter', """\
bool TryHit(bool ready, out int v) {
        if (ready) {
            return TryHitInner(out v);
        }
        v = 0;
        return false;
    }
"""),
)

VIOLATIONS = (
    ('blanket entry assignment with per-path re-assignment (the PR #118 TryWriteManifestFile shape)', """\
bool TryWriteManifest(out string path) {
        path = null;
        if (string.IsNullOrWhiteSpace(manifest)) {
            path = null;
            return false;
        }
        path = Build();
        return true;
    }
""", [2]),
    ('entry null-out with a re-assignment on the success path (AddCommand shape)', """\
bool Add(CommandBuilder builder, out Handle handle) {
        handle = null;
        if (!Register(builder)) {
            return false;
        }
        handle = new Handle(builder.Name);
        return true;
    }
""", [2]),
    ('early defaults re-assigned inside a conditional (tokenizer shape; both params of the pair)', """\
bool TryPrepare(out int start, out int length) {
        start = 0;
        length = 0;
        if (quoted) {
            start = 1;
            length = 2;
        }
        return done;
    }
""", [2, 3]),
    ('an entry default re-assigned inside a try arm (TryComplete shape)', """\
bool TryComplete(out Context context) {
        context = default;
        try {
            if (empty) {
                context = default;
                return false;
            }
            context = Build();
            return true;
        } finally {
            depth--;
        }
    }
""", [2]),
    ('an entry null re-assigned inside a loop (GetEnclosingObject shape)', """\
object Walk(out FieldInfo fieldInfo) {
        fieldInfo = null;
        for (int i = 0; i < parts.Length - 1; i++) {
            fieldInfo = GetField(parts[i]);
            if (fieldInfo == null) {
                return null;
            }
        }
        return obj;
    }
""", [2]),
    ('compound assignment operators count: `??=` then a later `=`', """\
bool TryValue(out string value) {
        value ??= fallback;
        if (ready) {
            value = Load();
        }
        return ready;
    }
""", [2]),
    ('a block that ends walking outward to a later re-assignment', """\
bool TryJoin(bool flag, out int v) {
        if (flag) {
            v = 1;
        }
        v = 2;
        return true;
    }
""", [3]),
    ('an implicit lambda out parameter re-assigned', """\
var handler = (string s, out int v) => {
        v = 0;
        if (s.Length == 0) {
            return false;
        }
        v = Parse(s);
        return true;
    };
""", [2]),
    ('a generic-typed out parameter (depth-zero comma split)', """\
bool TryMap(out Dictionary<string, int> map) {
        map = new Dictionary<string, int>();
        if (ready) {
            map = Build();
            return true;
        }
        return false;
    }
""", [2]),
    ('a tuple-typed out parameter', """\
bool TryPair(out (int A, int B) pair) {
        pair = (0, 0);
        if (flag) {
            pair = (1, 1);
            return true;
        }
        return false;
    }
""", [2]),
    ('a re-assignment behind nested unbraced ifs', """\
bool TryDangling(bool a, bool b, out int v) {
        v = 0;
        if (a) if (b) v = 2;
        return true;
    }
""", [2]),
)


class OutParameterTests(unittest.TestCase):
    def test_exempt_shapes(self) -> None:
        for name, source in EXEMPT:
            with self.subTest(name=name):
                self.assertEqual(analyze_source(source), [])

    def test_fallback_shapes(self) -> None:
        for name, source, expected in VIOLATIONS:
            with self.subTest(name=name):
                violations = analyze_source(source)
                self.assertEqual([violation.line for violation in violations], expected)
                self.assertTrue(all("re-assigned" in violation.message for violation in violations))

    def test_a_chain_flags_each_fallback_link(self) -> None:
        source = """\
bool TryChain(out int v)
{
    v = 0;
    if (a)
    {
        v = 1;
    }
    v = 2;
    return true;
}
"""
        self.assertEqual([violation.line for violation in analyze_source(source)], [3, 6])

    def test_checked_and_unchecked_blocks_expose_assignments(self) -> None:
        for keyword in ("checked", "unchecked", "unsafe"):
            with self.subTest(keyword=keyword):
                source = f"bool T(out int v) {{\n    v = 0;\n    {keyword} {{ v = 1; }}\n    return true;\n}}"
                self.assertEqual([item.line for item in analyze_source(source)], [2])

    def test_switch_break_reaches_assignment_after_switch(self) -> None:
        source = """\
bool T(out int v) {
    switch (input) {
        case 0: v = 0; break;
        case 1: v = 1; if (ready) break; return true;
        default: v = 2; return true;
    }
    v = 3;
    return true;
}
"""
        self.assertEqual([item.line for item in analyze_source(source)], [3, 4])

    def test_finally_reaches_assignments_before_a_return_or_throw(self) -> None:
        for exit_statement in ("return true;", "throw new Exception();"):
            with self.subTest(exit_statement=exit_statement):
                source = f"""\
bool T(out int v) {{
    try {{ v = 0; {exit_statement} }}
    finally {{ v = 1; }}
}}
"""
                self.assertEqual([item.line for item in analyze_source(source)], [2])

    def test_diagnostics_report_malformed_and_excessively_nested_input(self) -> None:
        cases = (
            ("bool T(out ) { v = 0; v = 1; return true; }", "could not be parsed"),
            (
                "class D { bool T(out int v) { v = 0; " + "if (a) { " * 4000 +
                "v = 1; " + "} " * 4000 + "return true; } }",
                "statement walk",
            ),
        )
        for source, expected in cases:
            with self.subTest(expected=expected):
                violations = analyze_source(source)
                self.assertEqual(len(violations), 1)
                self.assertIn(expected, violations[0].message)

    def test_supported_parameter_spellings(self) -> None:
        for signature, expected in (
            ("bool T(out int v)", ["v"]),
            ("bool T(out var v)", ["v"]),
            ("bool T(int a, out string text, bool flag)", ["text"]),
            ("(string s, out int v) =>", ["v"]),
            ("(string s, out v) =>", ["v"]),
            ("bool T([Out] out int value)", ["value"]),
            ("bool T(out int _)", []),
            ("bool T(int a)", []),
        ):
            with self.subTest(signature=signature):
                parser = Parser(signature, tokenize(signature))
                opening = next(index for index in parser.brackets if parser.value(index) == "(")
                self.assertEqual(parser.parameters(opening, parser.brackets[opening]), expected)

    def test_cli_rejects_empty_scan_and_reports_fallback(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            cli = [sys.executable, str(SCRIPTS / "lint_out_param_discipline.py")]
            env = {**os.environ, "OUT_PARAM_DISCIPLINE_ROOTS": directory}
            empty = subprocess.run(cli, env=env, capture_output=True, text=True)
            self.assertEqual(empty.returncode, 1, empty.stderr)
            self.assertIn("checked nothing", empty.stderr)
            fixture = Path(directory) / "Probe.cs"
            fixture.write_text("bool T(out int v) {\n    v = 0;\n    v = 1;\n    return true;\n}", encoding="utf-8")
            red = subprocess.run(cli, env=env, capture_output=True, text=True)
            self.assertEqual(red.returncode, 1)
            self.assertIn("Probe.cs:2:", red.stderr)
            self.assertIn("1 file(s) scanned", red.stdout)
            fixture.write_text("bool T(out int v) { v = 1; return true; }", encoding="utf-8")
            green = subprocess.run(cli, env=env, capture_output=True, text=True)
            self.assertEqual(green.returncode, 0, green.stderr)
            self.assertIn("1 file(s) scanned", green.stdout)


if __name__ == "__main__":
    unittest.main()
