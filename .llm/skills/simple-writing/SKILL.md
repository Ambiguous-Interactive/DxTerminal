---
name: simple-writing
description: Write user-facing copy in Simplified Technical English (STE), extremely short and to the point - a few sentences max for PRs, commits, issues, comments, and CHANGELOG entries, covering how (plus why/what for PRs). Use when writing or editing any text a human will read in this repo.
metadata:
  category: Core
---

# Simple Writing (STE)

All human-readable text uses Simplified Technical English. Extremely short. Direct. No fluff, no verbosity. Default to fewer sentences than feel comfortable; cut before adding. A
reader should get the point in seconds.

## Rules

1. One idea per sentence. Max ~20 words. Active voice. Present tense.
2. Common words. No idioms, hype ("powerful", "blazing"), or filler ("very", "in order to", "it should be noted").
3. Lists over prose. Links over restatement. Never restate a diff in prose.
4. Write for a reader who knows Unity/C# but not this repo's history.
5. ASCII only. No em-dashes, smart quotes, or emoji.
6. Length budgets are hard limits. Cut before adding. When in doubt, delete the line.
7. **Revise a comment in place. Never add a second one above it.** A corrected block beside the stale one leaves two statements of one rule, and the stale one still asserts the
   rule as it was - a second place for it to be wrong, and the reader cannot tell which is current. The same applies to a rule restated in a comment and in `.llm/context.md`: state
   the reason once, at the point where it is not obvious, and link the rest.

## Structure by artifact

| Artifact        | Structure                                                                                                                                                                                                                                                                                                        | Budget        |
| --------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------- |
| PR title        | Imperative, <= 72 chars. "Add X", "Fix Y".                                                                                                                                                                                                                                                                       | 1 line        |
| PR description  | `**Why:**` the problem, one sentence, plus the `Closes #N` line. `**What:**` one-line bullets (3-6, <= 12 words each) - the how. Use the evidence section below for visual changes. Test lists, CI results, measurements, and review narration go in the commit body or the linked issue.                        | <= ~10 lines  |
| CHANGELOG entry | One sentence, <= 300 chars, in the unity-helpers style: verb first (`Add`, `Fix`, `Change`), the user-visible effect, issue reference at the end. Keep bullets in the same category together without blank lines. A second sentence only to name what is preserved or refused. No root cause, no mechanism tour. | 1-2 sentences |
| Commit subject  | Imperative, <= 72 chars, no trailing period.                                                                                                                                                                                                                                                                     | 1 line        |
| Commit body     | `Why` 1-2 sentences, then `What changed` one-line bullets (2-5). Optional one-line `How we know`. Wrap at ~72 chars.                                                                                                                                                                                             | <= ~8 lines   |
| Review comments | 1-3 sentences. Say what to change and why.                                                                                                                                                                                                                                                                       | 3 lines       |
| Code comments   | Minimal. State only what the code cannot say (constraints, invariants, non-obvious why). No narration of the next line. Max ~4 lines per comment block.                                                                                                                                                          | 4 lines       |
| Issues          | `Problem`, `Evidence`, `Fix` - one short paragraph each.                                                                                                                                                                                                                                                         | short         |

A few sentences is the ceiling, not the target. Two sentences that cover the point beat six that cover it plus context. No nested sub-bullets, no per-file tours, no process
narration (review rounds, sub-agents, commits list), no restated context already in linked issues or PLAN. Numbers only as evidence lines. LLM-posted GitHub text keeps the
`DISCLOSURE: LLM-GENERATED TEXT` first line (see llm-attribution); it does not count against the budget.

Use this PR body shape. Add the evidence section for visual changes.

```
DISCLOSURE: LLM-GENERATED TEXT

**Why:**
<the problem, one sentence>
Closes #N

**What:**

- <one change, one line, <= 12 words>
- <three to six bullets>
```

Reference for these shapes: unity-helpers' `ship-changes` and `update-documentation` skills (MIT) - the pull request template and the one-sentence CHANGELOG rule.

## Visual review evidence

For any visual change, attach a labeled before and after comparison to the PR description under `**How we know:**`. Use PNGs for stills and animated WebP or GIF clips at 45 fps or
higher for motion, hosted on an orphan `evidence/...` branch and validated with `pr_media.py check`. Fit the 3-line `**How we know:**` budget. Full workflow:
[show-visual-changes](../show-visual-changes/SKILL.md) and [capture-unity-state](../capture-unity-state/SKILL.md).

## Enforcement (PRs)

PR copy is mechanically enforced, not just documented:

```sh
uv run --project tooling~ python tooling~/scripts/lint_pr_copy.py --title "Add X" --body-file body.md
```

Checks: disclosure first line, `**Why:**` 1-2 lines, `**What:**` 3-6 one-line bullets, optional `**How we know:**` 1-3 lines, no other sections or preamble, title <= 72 chars, body
<= 16 content lines. The Cursor Bugbot summary block (`<!-- CURSOR_SUMMARY -->` ... `<!-- /CURSOR_SUMMARY -->`) is stripped before checking - the bot appends it and it is not
authored copy. A PR titled `release: vX.Y.Z` skips the body checks: release-prepare generates that body as the machine-generated changelog excerpt. CI runs the same check on every
PR open/edit (`.github/workflows/pr-copy-lint.yml`). Run the command before opening or editing any PR.

## Example

Bad:

```
This PR implements a comprehensive overhaul of the discovery subsystem, leveraging
cutting-edge source-generation technology to dramatically improve performance. The
generator emits one deterministic catalog per affected assembly, binds delegates for
accessible methods, falls back to cached exact-identity reflection for private
methods, and carries name inference, bounds, help, hints, and filters into the
generated descriptors, while the shell collects catalogs first and uses the
reflection walk as fallback through one shared registration loop.
```

Good:

```
Discovery walked every type in every assembly. A generated catalog binds commands
directly. Cold discovery drops from 2316 ms to 5.6 ms.

**What:**

- Ship a netstandard2.0 source generator emitting one catalog per assembly.
- Bind catalogs first; keep the reflection walk as fallback.
```
