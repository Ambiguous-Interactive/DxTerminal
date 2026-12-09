---
name: source-generator-emission-safety
description: Emission-safety rules for DxCommandTerminal source generators (EnumHelpersGenerator, CommandCatalogGenerator) - full qualification, BCL parity, shape completeness, constant-bound arithmetic, Unity Mono cctor hoisting, payload ordering. Use when writing or reviewing generator emission code, generated-source contracts, or the contract tests that pin them.
metadata:
  category: Feature
---

# Source Generator Emission Safety

Lessons from the enum-helpers generator PR review rounds (#480, PR #520). Every rule here corresponds to a finding a reviewer bot or a red CI lane caught.

## Generated files import nothing

A generated file that emits `using E = ...` or `using System;` collides with a consumer that declares its own type `E` or namespace/type `System` (CS0576, CS0246). Emit every
reference fully qualified (`global::Namespace.Type`), including method parameters, array types, generic arguments, and literal casts. Extension methods get the static-call form
instead of an import: `global::System.MemoryExtensions.AsSpan(name)`.

## Parse and name surfaces must match the BCL contract

- The parse tables read EVERY declared member name, alias names included; an alias parses to its shared value (`enum E { First = 1, Alias = 1 }` parses "Alias" to 1). Building them
  from the deduplicated distinct-entry list silently drops alias names.
- The case-folded (OrdinalIgnoreCase) table keeps the FIRST name of each fold group in GetNames order - exactly the name an ignore-case `Enum.TryParse` answers. Two members whose
  names differ only by case are legal and distinct; a dictionary initializer with both keys throws at type initialization and takes the whole helper class down.
- Keyed name tables (GetName, display names, membership) EXCLUDE aliased values and fall back to the runtime's own `ToString`, which owns which alias name is reported.

## Shape completeness: the emitted member set is invariant

An enum can be empty, all-alias (no lookup entries), display-annotated without lookup entries, flags, any width, or sparse. Whatever the plan shape, the generated helper exposes
the same member names - a method body must never reference a table the shape did not emit (the GetDisplayName branch that referenced a display map no shape had emitted was a
compile error in the consumer). Pin the matrix: one contract fixture per shape (empty, all-alias, all-alias-with-display, case-collide, small window, wide switch, sparse
dictionary, every width) that compiles the emitted source AND invokes the full surface through reflection.

## Constant-bound arithmetic: guard before multiplying

`pattern * 2UL` wraps to zero at 2^63, and a wrapped zero passes a post-multiply `<= int.MaxValue` check while emitting a bogus `FlagSpan = 0`. Check the operand against the
emission bound BEFORE multiplying, then check the doubled value too (a uint flag at bit 30 doubles to 2^31, which does not fit the `int` constant the consumer declares). The wrap
fix that drops the second check reintroduces the overflow one width over.

## Reflection caches: metadata eagerly, values lazily

A reflection cache over static fields must store FieldInfo metadata eagerly but read `GetValue` lazily - only after the requested name matches. Eager reads at cache build
initialize every self-typed member's declaring type during an unrelated parse, and a side-effecting or throwing static initializer then surfaces from (or poisons) parses the
pre-cache code answered cleanly. Const and readonly members are fixed after that first matched read, so their box caches for subsequent hits; plain mutable static fields keep the
live per-hit read. Both review bots flagged the eager variant from opposite angles (failed-parse poisoning and side-effect runs), and one name-first lookup satisfies both.

## Unconstrained generic runtime caches must initialize safely for every T

Unity Mono hoists the type-initializer check of a referenced static class past runtime guards: `TryGet<T>` for bool/int/string runs `EnumCache<T>`'s initializer even though the
access sits inside a `type.IsEnum` branch CoreCLR never executes. CoreCLR initializes lazily per access, so a CoreCLR-only test lane cannot see the poison. The initializer must
answer something safe for every T (empty tables), and the zero-allocation/behavior pins for those paths run in the Unity suite, not `test:logic`.

## Boxed enum reads: no IConvertible, no GetValue per call

`IConvertible.To*` on a boxed enum and `FieldInfo.GetValue(null)` per lookup both allocate on Unity Mono. Read constant values once at cache build (they are immutable literals),
store the boxes made at build time, and compare with `Enum.Equals`, which unboxes without allocating. Type-pattern matching (`case sbyte s:`) is NOT a substitute: a boxed custom
enum type matches none of the eight primitive patterns.

## Payload ordering

`verify_analyzer_payload.py --two-checkout` rebuilds the COMMITTED tree. Commit the generator sources first, then rebuild the Release payload (`dotnet build ... -c Release`), run
the verifier, and amend. A Debug-built payload or a pre-commit payload drifts and fails the byte-comparison; a Format-after-build also drifts (run CSharpier before the build).

## Contract tests that earn their keep

- Red-first: write the fixture + assertion before the fix; the round-1..3 findings each got a named test that failed against the unfixed emitter.
- Compile AND invoke: extracting generated text asserts shape; compiling the emitted source and invoking methods through reflection asserts behavior (out-parameter tuples via
  `object[]`).
- Determinism, per-enum hint-name uniqueness, collision suffixes, and the timing gate stay in the suite alongside every new shape.
