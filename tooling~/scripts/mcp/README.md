# Unity MCP tooling

`unity-mcp.mjs` is the single entry point for agent access to the host Unity editor:

```
node tooling~/scripts/mcp/unity-mcp.mjs <probe|configure|bridge|install-capture|capture> [options]
```

Standalone checkouts configure the general MCP servers offline. Set `UNITY_MCP_ENABLED=1` to register Unity and enable interactive commands. The `bridge` command (host) exposes the
editor through an authenticated HTTP MCP endpoint; `configure`/`probe`/`capture` (container or host) talk to that endpoint. See `.devcontainer/README.md` for the full picture and
[unity-mcp](../../.llm/skills/unity-mcp/SKILL.md) for the agent workflow.

## Commands

| Command           | Where  | Behavior                                                                                                                                               |
| ----------------- | ------ | ------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `bridge`          | host   | Serve the official Unity CLI over authenticated HTTP. Needs `--project` or `UNITY_PROJECT_PATH`.                                                       |
| `probe`           | either | Discover endpoints; verify a live editor answers (`editor_status` / `Unity_ManageEditor`).                                                             |
| `configure`       | either | Probe (unless `--offline`) then write all agent MCP configs in one transaction.                                                                        |
| `install-capture` | host   | Copy the editor dev tools (`DxTerminalStateCapture.cs.txt`, `DxTerminalTestRunReporter.cs.txt`) to `<project>/Assets/Editor/` (backs up prior copies). |
| `capture`         | either | Probe, install when possible, refresh, invoke capture, poll to completion.                                                                             |

Every command that reads editor state or starts a test run first asks the editor to import and compile what changed on disk, then waits for it. The `Assets/Refresh` menu item
answers success without importing a changed script under `Packages/`, so a capture or a leg taken through it reports the assembly the editor already had - a green report on the
previous code, which no caller can detect. Ask for the compile, not just the import: a refresh that finds a change only schedules it, and the wait that follows would otherwise land
before it starts.

## Ports and discovery

- The bridge binds `127.0.0.1` and defaults to a **deterministic per-project port**: FNV-1a of the resolved project path mapped into `27100..27999`. Several editors on one host
  never collide as long as each project has its own path. Override with `UNITY_MCP_BRIDGE_PORT` or `--port`. The path spelling is normalized before hashing (`\` -> `/`, drive
  letter kept root-anchored, lowercased), so the host (`C:\Code\Game`) and a POSIX container (`C:/Code/Game`) derive the same port; a plain `path.resolve` on a drive path inside a
  POSIX container prepends the cwd and made container-side `configure`/`probe` aim at the wrong port.
- Conflicts heal by port source. A flag or process-environment port is binding intent: it fails fast on conflict. A `.env.local` or project-derived port that is busy (and not a
  live bridge, which is reported instead of duplicated) moves to the next free port in the range and persists the choice as `UNITY_MCP_BRIDGE_PORT` in `.env.local`, so every later
  configure and client reads the port the bridge actually bound. A port held on `127.0.0.1` counts as busy even for a `0.0.0.0` bind: Windows accepts that bind, but the loopback
  listener would shadow the bridge.
- The default probes the configured endpoint. Both client and bridge default to loopback. Use `--host` to select another host. On that host, `--discover` tries the project port
  (when known), then `9020` and `9003`. An explicit `--port` fixes the port even with discovery enabled.
- Auth: every MCP request needs `Authorization: Bearer <UNITY_MCP_BEARER_TOKEN>`. The token is minted into `.env.local` on first bridge start. `GET /healthz` is the only
  unauthenticated endpoint (liveness only).

## Credentials

`.env.local` at the repository root, parsed as data (never sourced). Process env beats the file; empty env vars are ignored. Aliases: `GITHUB_TOKEN`, `GH_TOKEN`,
`GITHUB_PERSONAL_ACCESS_TOKEN`, `GITHUB_PAT`, `GITHUB_MCP_PAT`; `Z_AI_API_KEY`, `ZAI_API_KEY`; `UNITY_PROJECT_PATH`, `UNITY_PROJECT_CONTAINER_PATH`, `UNITY_MCP_BEARER_TOKEN`.
`UNITY_PROJECT_PATH` stays the host identity the bridge needs for the port and the capture output path. `UNITY_PROJECT_CONTAINER_PATH` (container only) is the project directory
this process can read and write, used to install the capture script and to pick the artifact layout.

## Generated client configs

| Client                 | File                       | Collection    |
| ---------------------- | -------------------------- | ------------- |
| Claude Code            | `.mcp.json`                | `mcpServers`  |
| Codex                  | `.codex/config.toml`       | `mcp_servers` |
| OpenCode               | `opencode.jsonc`           | `mcp.servers` |
| Nanocoder              | `.nanocoder/mcp.json`      | `mcpServers`  |
| VS Code / Copilot Chat | `.vscode/mcp.json`         | `servers`     |
| Cursor                 | `.cursor/mcp.json`         | `mcpServers`  |
| Copilot CLI            | `.copilot/mcp-config.json` | `mcpServers`  |
| Antigravity CLI        | `.agents/mcp_config.json`  | `mcpServers`  |

All eight are written as one transaction with rollback, mode `0600`, and are gitignored. Unrelated keys and servers survive; malformed files abort configure before anything is
written. OpenCode receives the published schema, native v2 `mcp.servers` entries, a 30-second catalog timeout, a 300-second execution timeout, Code Mode, and the shared
`.llm/skills` catalog. The execution timeout is raised because a Play Mode suite over this bridge outlasts the 30-second default. Generated OpenCode credentials use `{env:NAME}`
references, naming the variable that supplied each credential: the accepted alias itself (`GITHUB_MCP_PAT`, `Z_AI_API_KEY`) when it supplied the value, else the canonical name. The
devcontainer lifecycle and interactive shell normalize accepted aliases before OpenCode starts, and `configure` names any reference it cannot resolve, plus a loud hint when the
github server would be written without any token. Existing v1 MCP fields and skill sources convert in place. The catalog also includes `context7` (library docs,
`@upstash/context7-mcp`). Z.AI remote servers go through `mcp-remote` for Codex only (its HTTP client rejects Z.AI's empty 200s on `initialized` notifications); the key travels via
the child's `ZAI_AUTH_HEADER` env var, never argv. Antigravity CLI entries use `serverUrl` for Streamable HTTP and a bare `command`/`args` pair for stdio, with no `type` field.

## State capture

`install-capture` + `capture` automate the DxMessaging-style observation loop with `DxTerminalStateCapture`: hierarchy, console ring buffer, terminal buffer, passive 1 Hz
editor-state snapshots, and play-mode Game View screenshots, written under `<project>/Packages/com.wallstop-studios.dxcommandterminal/.artifacts/unity-state/`. Details:
[capture-unity-state](../../.llm/skills/capture-unity-state/SKILL.md).

## Documentation and store screenshots

Use `npm run unity:mcp:capture -- --set all` from the repository root. To reuse a licensed graphics run, add `--source .artifacts/unity/media`. See the
[capture guide](../../store-bands/README.md) for the scene list, dimensions, artifact download and output paths.

## Test run claim file

`DxTerminalTestRunReporter` (same install command) makes a test run report itself, so `unity:tests` and `t4:capture` never ask a busy editor for a result. The editor answers MCP
calls on its main thread, and a status poll that lands while a run is winding down returns a main-thread timeout; the npm side then rebuilds the session and retries, but every such
call is a guess. The reporter writes one line to `.artifacts/unity-state/test-run.txt` and the npm side only reads the file:

```text
running  token=<owner|none> mode=<PlayMode|EditMode> started=<o>
pass=<n> fail=<n> skipped=<n> inconclusive=<n> duration=<s> token=<owner|none> mode=<mode> finished=<o> [failed-names=<a,b,c> [failed-more=<n>]]
did-not-run token=<owner|none> mode=<mode> reason=<free text>
```

The first token decides the state, so a refusal never reads as patience and a run in flight is never read as a finished one. The owner token comes from `test-run-request.txt`,
which the command writes before it asks for a run: every line of one run carries the token it started with, so a late callback from an earlier run cannot be read as this run's
result. The command removes the request again once the editor acknowledges the token, so a run nobody asked for cannot adopt it later.

The reporter has one request and one result file per project. The CLI creates the directory `test-run-request.txt.lock` before it writes a request and keeps it until the result,
refusal or timeout. A second CLI stops before sending a start request. Retry after the first run finishes. If an interrupted process left the directory behind, confirm that no CLI
or Unity test run is active for this project before removing the empty lock directory.

`failed-names` is the full name of every failed test case, up to the cap, absent on a green run. It is what makes a red run name itself: the counters alone leave the reader to dig
through the editor console for the names. The reporter percent-encodes every UTF-8 byte outside `A-Z a-z 0-9 . ( ) [ ] _` as `%XX`, so a name with a space, a quote, a comma, an `=`
or a non-ASCII character survives the space-separated, `key=value` claim line intact - a parameterized test whose cases differ only in a quoted argument stays three names. The
reader decodes with `decodeURIComponent`, falls back to the raw text on a malformed escape, and JSON-escapes a decoded name before printing it, so a control character or a bidi
override in a name can neither split its own line nor reorder one. The list is capped at ten, and `failed-more` carries how many failures the cap left unnamed - a separate field,
so the cap cannot be read as a test name. A reporter that predates the field, and the bridge fallback, name nothing; the leg then says so instead of printing counters alone, which
is the output this replaced.

The CLI removes its pending request after acknowledgment, rejection or timeout. It preserves the result file and leaves a newer request alone.

Allow 25 s for Unity to acknowledge a request. A running claim keeps the full `--run-timeout` deadline. A refusal names its reason and the request path. A `token=none` claim on the
first leg can indicate that the editor and CLI resolved different claim directories.

A filter that matches no tests produces no run claim. Pipeline clears the previous status before it answers an asynchronous start. After a matching receipt, the CLI checks
`test_status` for the exact empty discovery result while the owner request is pending. An arriving claim takes priority. A lost reply never triggers a second start. A zero-match
leg fails the command only when every leg matches zero tests.

Without the reporter, the command reads the previous `test_status` within the overall deadline. The 25 s startup window begins when the CLI sends `run_tests`. It compares run keys
to reject a repeated result. A matching Pipeline receipt or a running status allows the full leg deadline. Only a poll that sees `started`, `in_progress` or `running` lets an
identical result count again. A stale reply or a `not_started` status alone cannot extend the 25 s startup window.

## Tests

```bash
npm test            # the node suite: dotenv, ports, configs, capture paths, claim decoding
npm run mcp:grammar # compiles the test run reporter and checks its claim grammar
```

`DxTerminalTestRunReporter` is C# that only ever compiled inside a Unity project, so nothing in CI ran it and its claim grammar was held up by pins read out of its own source text.
`mcp:grammar` links that file into a Unity-free project (`grammar/DxTerminalClaimGrammar.csproj`, `LangVersion 9.0` because 2021.3 is the package minimum), drives it through the
callbacks a real run uses, and decodes every claim it wrote with `parseRunClaim`:

- the file names both sides share, compared rather than read out of the source;
- the acknowledgement, the refusal, the green run, the cap and its remainder, the attribution across a domain reload, and a walk that throws degrading to counters;
- a generated corpus - every printable ASCII character, plus the no-break space, em space, line separator, paragraph separator, surrogate pair and bare percent - that must come
  back name for name.

The stand-in for the Unity types the reporter uses is hand written (`grammar/UnityStubs.cs`) and declares only members the real API has, so a new member is a compile error until it
is declared and a member the editor does not have cannot be reached. The seams the harness needs - a project root, the warnings raised, the callbacks registered - are on a type the
reporter cannot name, so every mirrored type carries nothing the editor lacks. It cannot answer whether a real editor accepts the file on a given version: that is the clean-project
matrix (issue #164), which compiles both dev tools in a real project. The harness runs with invariant globalization, so a formatting culture is not observable there either.
