"""Contract tests for member ordering, nested types, and enum ordinals."""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from lint_member_ordering import (
    LOG_TYPE_PATH, Member, analyze_file, apply_edits, classify_member, enum_violations,
    mask_noise, region_keys,
)

ENUMCASES = (
    ('explicit ordinals', 'enum E { [Obsolete] Unknown = 0, A = 7, B = -2 }', True),
    ('flags', '[Flags] enum E { [System.ObsoleteAttribute] None = 0, A = 1 << 0, B = 1UL << 63 }', True),
    ('qualified attribute list', 'enum E { [Other(new[] { 1, 2 }), global::System.Obsolete("x,y")] @None = 0x0, A = 0b10 }', True),
    ('multiple attributes', 'class C { enum E : ulong { [Other][Obsolete] Unknown = 0UL, A = 18_446_744_073_709_551_615UL } }', True),
    ('implicit first', 'enum E { Unknown, A = 1 }', False),
    ('implicit later', 'enum E { [Obsolete] Unknown = 0, A }', False),
    ('no sentinel', 'enum E { A = 1 }', False),
    ('empty enum', 'enum E { }', False),
    ('live zero', 'enum E { [Obsolete] Unknown = 0, A = 0 }', False),
    ('nonzero sentinel', 'enum E { [Obsolete] Unknown = 1 }', False),
    ('missing obsolete', 'enum E { None = 0, A = 1 }', False),
    ('enum attribute is not member attribute', '[Obsolete] enum E { None = 0 }', False),
    ('attribute argument is not obsolete', 'enum E { [Other(typeof(Obsolete))] None = 0 }', False),
    ('wrong attribute namespace', 'enum E { [Other.Obsolete] None = 0 }', False),
    ('alias fails closed', 'enum E { [Obsolete] Unknown = 0, A = Unknown }', False),
    ('expression fails closed', 'enum E { [Obsolete] Unknown = 1 - 1 }', False),
    ('conditional implicit member', """\
enum E { [Obsolete] Unknown = 0,
#if FEATURE
 A,
#else
 B = 2,
#endif
}
""", False),
    ('conditional obsolete fails closed', """\
enum E {
#if FEATURE
[Obsolete]
#endif
Unknown = 0 }
""", False),
    ('conditional sentinel fails closed', """\
enum E {
#if FEATURE
[Obsolete] Unknown = 0,
#endif
A = 1 }
""", False),
    ('conditional whole enum', """\
#if FEATURE
enum E { [Obsolete] None = 0, A = 1 }
#endif
""", True),
    ('noise', 'class C { string s = "enum E { A }"; string r = """enum F { B }"""; }', True),
    ('comment noise', '/* enum E { A } */ enum F { [Obsolete] Unknown = 0 }', True),
)

SILENT = (
    ('a nested type already at the end', 'class A { int _x; class B { } }'),
    ('the only member', 'class A { class B { } }'),
    ('two nested types at the end', 'class A { int _x; class B { } class C { } }'),
    ('a class constraint, which is not a declaration', 'class A { int _x; void M<T>() where T : class where U : new() { } }'),
    ('a struct constraint', 'class A { int _x; void M<T>() where T : struct, System.IComparable { } }'),
    ('`record` used as a field name', 'class A { Entry record; int _x; }'),
    ('a brace inside an attribute argument', 'class A { [Values(new[] { 1, 2 })] int _x; int _y; }'),
    ('a brace in a field initializer', 'class A { int[] _a = { 1, 2 }; int _y; }'),
    ('a property with an accessor block and an initializer', 'class A { int Count { get; } = 5; int _y; }'),
    ('the word class inside a comment', """\
class A { // class B is elsewhere
 int _x; }
"""),
    ('the word class inside a string', 'class A { string _s = "class B { }"; int _x; }'),
    ('an enum body, whose members are not types', 'enum E { [Obsolete] Unknown = 0, A = 1, B = 2 }'),
    ('a top-level type after another top-level type', 'namespace N { class A { } class B { } }'),
    ('the canonical tier order', """\
class A
{
    public const int PublicConstant = 1;
    private const int Constant = 2;
    public static int PublicStaticProperty { get; set; }
    private static int StaticProperty { get; set; }
    public static readonly int PublicStaticField = 3;
    private static int _staticField;
    public int PublicProperty { get; set; }
    private int Property => 4;
    public readonly int PublicField = 5;
    private int _field;
    public A() { }
    private A(int value) { _field = value; }
    public static void PublicStaticMethod() { }
    private static void StaticMethod() { }
    public void PublicMethod() { }
    private void Method() { }
}
"""),
    ('an expression-bodied property before a field', 'class A { int Count => 5; int _y; }'),
    ('a tuple-typed field and a tuple-typed property', 'class A { (int X, int Y) Point { get; set; } (int X, int Y) _point; }'),
    ('an indexer is a property', 'class A { int this[int i] => i; int _y; }'),
    ('an operator overload is a static method', 'class A { public static A operator +(A left, A right) => left; }'),
    ('a static constructor sorts with the constructors', 'class A { static A() { } A(int v) { } }'),
    ('a destructor sorts with the constructors', 'class A { ~A() { } public void Method() { } }'),
    ('an event and a delegate sort after const, before static properties', 'class A { private const int C = 1; private event System.Action Happened; private delegate void Handler(int value); private static int P { get; set; } }'),
    ('an accessor-less auto-property before its field', 'class A { public int Count { get; set; } private int _count; }'),
    ('an object-initializer chain that continues past its closing brace', """\
class A
{
    private const char C = 'x';
    private static readonly ImmutableHashSet<char> WordSeparators = new HashSet<char>
    {
        '_',
    }.ToImmutableHashSet();
    private int _z;
}
"""),
    ('an initializer inside a call argument that ends past its brace', """\
class A
{
    private const char C = 'x';
    private static readonly Foo X = Build(new Foo
    {
        A = 1,
    });
    private int _z;
}
"""),
    ('a nested interpolated string inside an interpolation hole', """\
class A
{
    private const char C = 'x';
    private int _z;
    private static string Describe(string platformName, string v) =>
        TestContext.WriteLine(
            $"Input: {(platformName == null ? "(null)" : $"\\u0022{platformName}\\u0022")}, "
                + $"Serialized: \\u0022{v}\\u0022"
        );
}
"""),
    ('a tuple-returning method is a method, not a tuple-typed property', 'class A { private const int C = 1; private static (int Line, string Text) Match(string input) { return (0, null); } }'),
    ('a generic tuple-returning method', 'class A { private const int C = 1; private static (int, T) Pick<T>(int x) { return (x, default); } }'),
)

REPORTED = (
    ('a nested class before a field', 'class A { class B { } int _x; }', 'B'),
    ('a nested enum before a constant', 'class A { enum E { [Obsolete] Unknown = 0, X = 1 } const int C = 1; }', 'E'),
    ('a nested struct before a method', 'class A { struct S { } void M() { } }', 'S'),
    ('a nested interface before a field', 'class A { interface I { } int _x; }', 'I'),
    ('a nested record before a field', 'class A { record R(int X); int _x; }', 'R'),
    ('a nested type inside a nested type', 'class A { int _x; class B { class C { } int _y; } }', 'C'),
    ('a nested class between two fields inside a namespace', 'namespace N { class A { int _x; class B { } int _y; } }', 'B'),
)

ORDER_REPORTED = (
    ('a static property after a static field', 'class A { private static int _f; private static int P { get; set; } }', 'static property', 'P'),
    ('a property after a field', 'class A { private int _f; private int P => 1; }', 'property', 'P'),
    ('a field after a method', 'class A { private void M() { } private int _f; }', 'field', '_f'),
    ('an internal field after a private field of the same tier', 'class A { private int _f; internal int _g; }', 'field', '_g'),
    ('a static method after a method', 'class A { private void M() { } private static void S() { } }', 'static method', 'S'),
    ('a constructor after a method', 'class A { private void M() { } private A() { } }', 'constructor', 'A'),
    ('a const after a static property', 'class A { private static int P { get; set; } private const int C = 1; }', 'const', 'C'),
    ('a public method after a private method of the same tier', 'class A { private void M() { } public void N() { } }', 'method', 'N'),
    ('a tuple-returning static method after a method', 'class A { public void M() { } public static (int A, int B) Run(int x) => (x, x); }', 'static method', 'Run'),
)

FIXES = (
    (
        'ordering: --fix reorders a scrambled body and changes nothing else',
        """\
class A
{
    private void Method() { }

    // keeps its comment
    private int _field = 1;

    private const int Constant = 2;
}\
""",
        """\
class A
{
    private const int Constant = 2;

    // keeps its comment
    private int _field = 1;

    private void Method() { }
}\
""",
    ),
    (
        'ordering: --fix orders access within a tier and keeps nested types last',
        'class A { private int _p; public int P; private void M() { } class B { } }',
        'class A { public int P; private int _p; private void M() { } class B { } }',
    ),
    (
        'ordering: --fix slots an event between const and static properties',
        'class A { private void M() { } private event System.Action E; private const int C = 1; }',
        'class A { private const int C = 1; private event System.Action E; private void M() { } }',
    ),
    (
        '--fix moves the type to the end and changes nothing else',
        'class A { class B { } int _x; }',
        'class A { int _x; class B { } }',
    ),
    (
        '--fix carries the doc comment and attributes with the type',
        """\
class A
{
    /// <summary>Doc.</summary>
    [Serializable]
    private sealed class B { }

    private int _x;
}
""",
        """\
class A
{
    private int _x;

    /// <summary>Doc.</summary>
    [Serializable]
    private sealed class B { }
}
""",
    ),
    (
        '--fix leaves a trailing same-line comment on the member it annotates',
        """\
class A { int _x; // the x
class B { }
int _y; }\
""",
        """\
class A { int _x; // the x
int _y;class B { }
 }\
""",
    ),
    (
        '--fix keeps nested ordering stable',
        'class A { class B { } class C { } int _x; }',
        'class A { int _x; class B { } class C { } }',
    ),
    (
        '--fix refuses a type that only compiles inside a conditional',
        """\
class A
{
#if UNITY_EDITOR
    private class B { }

    private int _x;
#endif
}
""",
        """\
class A
{
#if UNITY_EDITOR
    private class B { }

    private int _x;
#endif
}
""",
    ),
    (
        '--fix moves an unconditional type past a trailing #endif',
        """\
class A
{
    private class B { }

#if UNITY_EDITOR
    private int _x;
#endif
}
""",
        """\
class A
{
#if UNITY_EDITOR
    private int _x;
#endif

    private class B { }
}
""",
    ),
    (
        '--fix still moves a type whose siblings carry a whole conditional inside them',
        """\
class A
{
    private class B { }

    private void M()
    {
#if UNITY_EDITOR
        Log();
#endif
    }
}
""",
        """\
class A
{
    private void M()
    {
#if UNITY_EDITOR
        Log();
#endif
    }

    private class B { }
}
""",
    ),
    (
        'ordering: --fix never moves a self-typed singleton past its dependencies',
        """\
class Noise
{
    private static readonly int[] DefaultPermutations = { 151, 160 };

    public static readonly Noise Instance = new();

    private readonly int[] _permutations = new int[DefaultPermutations.Length];
}\
""",
        """\
class Noise
{
    private static readonly int[] DefaultPermutations = { 151, 160 };

    public static readonly Noise Instance = new();

    private readonly int[] _permutations = new int[DefaultPermutations.Length];
}\
""",
    ),
    (
        'ordering: --fix treats target-typed new(args) as a self-typed construction',
        """\
class Noise
{
    private static readonly int[] Table = { 151, 160 };

    public static readonly Noise Seeded = new(7);

    private readonly int[] _permutations;

    private Noise(int seed)
    {
        _permutations = new int[Table.Length];
    }
}\
""",
        """\
class Noise
{
    private static readonly int[] Table = { 151, 160 };

    public static readonly Noise Seeded = new(7);

    private readonly int[] _permutations;

    private Noise(int seed)
    {
        _permutations = new int[Table.Length];
    }
}\
""",
    ),
    (
        'ordering: a generic-typed member built with new() is not self-typed',
        """\
class Noise
{
    private const int A = 1;
    private static readonly System.Collections.Generic.Dictionary<string, Noise> Map = new();
    private static readonly int[] Entries = { A };
}\
""",
        """\
class Noise
{
    private const int A = 1;
    private static readonly System.Collections.Generic.Dictionary<string, Noise> Map = new();
    private static readonly int[] Entries = { A };
}\
""",
    ),
    (
        'ordering: --fix never moves a static field whose initializer names a sibling',
        """\
class Registry
{
    private static readonly Registry Combined = Build(DefaultEntries);

    private static readonly int[] DefaultEntries = { 1, 2 };
}\
""",
        """\
class Registry
{
    private static readonly Registry Combined = Build(DefaultEntries);

    private static readonly int[] DefaultEntries = { 1, 2 };
}\
""",
    ),
)


def fixed_text(source: str) -> str:
    for _ in range(12):
        updated = apply_edits(source, analyze_file(source).edits)
        if updated == source:
            return source
        source = updated
    return source


class MemberOrderingTests(unittest.TestCase):
    def test_enum_contract(self) -> None:
        for name, source, valid in ENUMCASES:
            with self.subTest(name=name):
                self.assertEqual(not enum_violations(source), valid)
                self.assertEqual(fixed_text(source), source)

    def test_only_exact_unity_serialization_mapping_is_exempt(self) -> None:
        source = (SCRIPTS.parents[1] / LOG_TYPE_PATH).read_text(encoding="utf-8-sig")
        for changed, file, valid in (
            (source, LOG_TYPE_PATH, True),
            (source, LOG_TYPE_PATH.replace("/", "\\"), True),
            (source, "Tests/TerminalLogType.cs", False),
            (source.replace(".Backend", ".Other"), LOG_TYPE_PATH, False),
            (source.replace("enum TerminalLogType", "enum Other"), LOG_TYPE_PATH, False),
            (source.replace("Input = 5", "Input"), LOG_TYPE_PATH, False),
            (source.replace("Input = 5", "Input = 6"), LOG_TYPE_PATH, False),
            (source + "\nenum Other { A = 0 }", LOG_TYPE_PATH, False),
        ):
            with self.subTest(file=file, valid=valid):
                self.assertEqual(not enum_violations(changed, file), valid)

    def test_silent_shapes(self) -> None:
        for name, source in SILENT:
            with self.subTest(name=name):
                self.assertEqual(analyze_file(source).violations, [])

    def test_reported_shapes(self) -> None:
        for name, source, member in REPORTED:
            with self.subTest(name=name):
                reported = analyze_file(source).violations
                self.assertEqual([item.name for item in reported], [member])
        for name, source, kind, member in ORDER_REPORTED:
            with self.subTest(name=name):
                reported = analyze_file(source).violations
                self.assertEqual([(item.kind, item.name) for item in reported], [(kind, member)])

    def test_fixes_are_exact_permutations(self) -> None:
        for name, source, expected in FIXES:
            with self.subTest(name=name):
                self.assertEqual(fixed_text(source), expected)
                self.assertEqual(len(expected.encode("utf-8")), len(source.encode("utf-8")))

    def test_operator_declarations_remain_whole(self) -> None:
        for operator in ("==", "!=", "<=", ">=", "<", ">", "+", "implicit", "explicit"):
            for expression in (False, True):
                with self.subTest(operator=operator, expression=expression):
                    if operator in ("implicit", "explicit"):
                        signature = f"public static {operator} operator int(Value value)"
                        value = "0"
                    else:
                        signature = f"public static bool operator {operator}(Value left, Value right)"
                        value = "true"
                    ending = f"=> {value};" if expression else f"{{ return {value}; }}"
                    declaration = f"{signature} {ending}"
                    member = Member(0, len(declaration), 0)
                    classified = classify_member(mask_noise(declaration), member, "Value")
                    assert classified is not None
                    self.assertEqual((classified.tier, classified.access), ("static method", "public"))
                    source = f"class Value {{ public void M() {{ }} {declaration} private int _field; public Value() {{ }} }}"
                    expected = f"class Value {{ private int _field; public Value() {{ }} {declaration} public void M() {{ }} }}"
                    self.assertEqual(fixed_text(source), expected)

    def test_operator_is_a_legal_verbatim_identifier(self) -> None:
        for declaration, tier in (
            ("public static int @operator = 1;", "static field"),
            ("public static bool Equal = 1 == 1;", "static field"),
            ("public static int @operator { get; set; }", "static property"),
            ("public static bool @operator => 1 == 1;", "static property"),
        ):
            with self.subTest(declaration=declaration):
                result = classify_member(declaration, Member(0, len(declaration), 0), "Value")
                assert result is not None
                self.assertEqual((result.tier, result.access), (tier, "public"))

    def test_conditional_branches_have_independent_ordering(self) -> None:
        source = "class A\n{\n#if A\n    private void M() { }\n#else\n    private int F;\n#endif\n}"
        keys = region_keys(source)
        self.assertNotEqual(keys[source.index("private void")], keys[source.index("private int")])
        self.assertEqual(keys[0], keys[source.rindex("}")])
        self.assertEqual(analyze_file(source).violations, [])

    def test_nested_type_keeps_preceding_directive_in_place(self) -> None:
        source = "class A {\n#pragma warning disable CS0169\nclass B { }\nint _x;\n}"
        result = analyze_file(source)
        self.assertEqual([item.name for item in result.violations], ["B"])
        self.assertEqual(result.edits, [])

    def test_conditional_inside_a_method_does_not_hide_later_descent(self) -> None:
        source = "class A { void M() {\n#if A\nLog();\n#endif\n}\nint _field;\n}"
        self.assertEqual([item.name for item in analyze_file(source).violations], ["_field"])

    def test_noise_preserves_offsets_and_cannot_supply_directives(self) -> None:
        source = 'var a = """\n#if PHANTOM\n};\n"""; // { trailing\r\n'
        masked = mask_noise(source)
        self.assertEqual(len(masked), len(source))
        self.assertEqual(masked.count("\n"), source.count("\n"))
        self.assertNotIn("{", masked)
        self.assertNotIn("}", masked)
        self.assertNotIn("#if", masked)

    def test_cli_empty_red_fix_and_green(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            env = {**os.environ, "NESTED_TYPE_PLACEMENT_ROOTS": directory}
            cli = [sys.executable, str(SCRIPTS / "lint_member_ordering.py")]
            result = subprocess.run(cli, env=env, capture_output=True, text=True)
            self.assertEqual(result.returncode, 1)
            self.assertIn("checked nothing", result.stderr)
            file = Path(directory) / "Probe.cs"
            file.write_bytes(b"\xef\xbb\xbfclass C\r\n{\r\n    class T { }\r\n\r\n    int _x;\r\n}\r\n")
            result = subprocess.run(cli, env=env, capture_output=True, text=True)
            self.assertEqual(result.returncode, 1, result.stderr)
            self.assertIn("Probe.cs:3:", result.stderr)
            result = subprocess.run([*cli, "--fix"], env=env, capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(file.read_bytes(), b"\xef\xbb\xbfclass C\r\n{\r\n    int _x;\r\n\r\n    class T { }\r\n}\r\n")
            file.write_text("enum E {\n [Obsolete] Unknown = 0,\n A\n}", encoding="utf-8")
            result = subprocess.run([*cli, "--fix"], env=env, capture_output=True, text=True)
            self.assertEqual(result.returncode, 1, result.stderr)
            self.assertIn("Probe.cs:3: E: Every enum member needs an explicit assigned value", result.stderr)
            self.assertEqual(file.read_text(encoding="utf-8"), "enum E {\n [Obsolete] Unknown = 0,\n A\n}")


if __name__ == "__main__":
    unittest.main()
