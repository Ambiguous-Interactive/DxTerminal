# DxCommandTerminal Dev Container

## Develop from a package checkout

Open this repository in VS Code and choose **Dev Containers: Reopen in Container**. The checkout is the only host directory the container needs. Run the standalone C# tests on each
change.

```bash
npm run test:logic -- --where="class =~ CommandArg"
npm run test:logic
npm run preflight
```

The Windows **Unity Tests** workflow runs the package's EditMode and PlayMode assemblies on trusted PRs. Scheduled and manual runs add older Editors and the T13 compatibility
fixtures. Download the `unity-<editor>-<attempt>` artifact from the Actions run for test XML, logs, the tested revision and timings. Use the manual graphics option for UI captures.
Use a built player for player performance measurements.

Docs Build creates a guide preview. To include the Unity screenshots, run **Unity Tests** on `master` with **capture_graphics**. The hosted gallery job combines the Unity 2021.3
API pages with the Unity 6 captures from that commit. Review the `docs-site` artifact. Check the home page, the three text sizes in the gallery and the API links. Scheduled and
manual runs without graphics build the full API site with the reference images only.

At phone width, press Tab to reach **Navigation**. Open it with Enter, then open **Get started**. Check that Tab reaches **Install**, Escape returns to **Navigation** and Tab can
reach the page without visiting links in the closed menu. Check **Copy C#** once with the keyboard and once on a touchscreen.

To publish the reviewed artifact on `Ambiguous-Interactive/DxTerminal`, run **Docs Build** manually on `master` at the same commit. Enter the successful Unity Tests run ID in
`licensed_run_id`. Leave it empty for a preview. The deployment checks the gallery revision, the links on `screenshots.html` and all 33 images before uploading the site. To check a
downloaded site locally, check out the same commit and run `python tooling~/docs/build.py --verify-pages path/to/docs-site`.

Enable the licensed job by setting the repository Actions variable `DXT_UNITY_CI_ENABLED=true` after the organization enrollment is accepted and the runner subscription is verified
for unattended testing. The hosted preflight reports a disabled job until then. Require `Unity CI Success` on the default branch after a failed test and a passing rerun both return
the seat cleanly.

Unity describes the limits for user seats and headless testing in the [Editor Software Terms](https://unity.com/legal/editor-terms-of-service/software). For interactive agent
access, use the [official Unity CLI](https://docs.unity.com/en-us/unity-cli/replace-mcp-server-unity-cli) under the
[Unity Terms of Service](https://unity.com/legal/terms-of-service).

## Connect a licensed workstation

1. On the workstation, check out the revision to inspect in the Unity project. Open it with Unity 6 and install Unity Pipeline through the official CLI.
2. In that checkout's gitignored `.env.local`, set `UNITY_MCP_ENABLED=1` and `UNITY_PROJECT_PATH` to the project's absolute path. Run `npm install --prefix tooling~`, then
   `npm run unity:mcp:install-capture` for captures and `npm run unity:mcp:bridge -- --port 27444`. The bridge binds to loopback and generates a bearer token if needed.
3. In a container terminal, open a private tunnel to the workstation. For example, `ssh -N -L 127.0.0.1:27444:127.0.0.1:27444 user@workstation`. Set `UNITY_MCP_ENABLED=1`,
   `UNITY_MCP_BRIDGE_HOST=127.0.0.1`, and `UNITY_MCP_BRIDGE_PORT=27444` in the container checkout's `.env.local`. Copy the workstation's bearer token to `UNITY_MCP_BEARER_TOKEN`
   through your secret store. Set `UNITY_PROJECT_PATH` to the same workstation path when using capture.
4. Run `npm run unity:mcp:configure -- --offline`, reconnect the agent, then run `npm run unity:mcp:probe`. Interactive commands operate on the workstation's checkout. Run
   `npm run unity:capture -- --no-install` to write captures there. To disconnect, set `UNITY_MCP_ENABLED=0`, reconfigure, restart the agent and close the tunnel. Process
   environment takes precedence over the file. A fresh terminal picks up changes to exported settings.

The old `sst-dev.opencode` extension is not installed: it launches the removed v1 `--port` interface. Use the integrated terminal command `opencode`, or an ACP client that starts
`opencode acp`.

## What the image bakes in

| Layer        | Contents                                                                                                                                                                                                                                                          |
| ------------ | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Base         | `mcr.microsoft.com/devcontainers/dotnet:3-11.0-resolute` + SDK from `global.json` + .NET 10 (C# Dev Kit)                                                                                                                                                          |
| Repo tooling | PowerShell (lint scripts), CSharpier, prek, yamllint, git-lfs                                                                                                                                                                                                     |
| Node LTS     | NodeSource LTS; user-global npm prefix is `~/.local` (no sudo, ever)                                                                                                                                                                                              |
| Agent CLIs   | `@anthropic-ai/claude-code`, `@openai/codex`, `@opencode/cli`, `@nanocollective/nanocoder` (npm `latest`; refreshed on every start), Antigravity CLI (`agy`, native binary from the vendor manifest with SHA-512 verification; self-updates through `agy update`) |
| MCP servers  | `mcp-server-git`, `mcp-server-fetch` (uv), `@z_ai/mcp-server` (vision), `@upstash/context7-mcp` (docs), `mcp-remote` (Z.AI↔Codex adapter), baked MCP TypeScript SDK v2, `smol-toml`, and `jsonc-parser` under `/opt/dxt-mcp`                                      |

Offline launches keep working: configure uses the baked dependencies, and the image copies of the CLIs remain until a refresh succeeds.

The image and lifecycle track the latest Codex release. Each checks it in a temporary npm prefix before installing it, because npm can install the wrapper while the native package
is still being published.

## Updating the agent CLIs

The refresh baseline is the user prefix (`~/.local`), never the image copy: `opencode upgrade` updates the npm prefix that owns the running binary, so `opencode`, `claude`,
`codex`, and `nanocoder` each need their own user-owned copy before self-updates can work. Post-create and the start refresh seed or update that copy from npm `latest`; the
root-owned `/usr/local` copies stay as an offline fallback and are masked by `PATH` once the user copy exists.

- Manual refresh: `python3 .devcontainer/install_agent_clis.py` (or `.devcontainer/install-agent-clis.sh`).
- On a fresh image the seed runs once at post-create; until then `opencode upgrade` fails with an npm `EACCES` on `/usr/local`, which the seed fixes without sudo.
- A mid-session update needs `opencode service restart` to take effect: the background service keeps running the binary it started with.
- npm gates install scripts behind an allowlist. The image sets `NPM_CONFIG_ALLOW_SCRIPTS` for the two CLIs with postinstalls (`@opencode/cli`, `@anthropic-ai/claude-code`); the
  `@opencode/cli` postinstall hardlinks its platform binary into `bin/`, so an install that skips it leaves a dangling command.

## Lifecycle

| Hook                   | Script                    | Work                                                                                                                                                                          |
| ---------------------- | ------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `updateContentCommand` | `post_start.py --prepare` | Repair caches, verify OpenCode v2 or later, and configure MCP offline                                                                                                         |
| `postCreateCommand`    | `post_create.py`          | npm prefix, agent CLI refresh (npm plus native `agy update`), `dotnet tool restore`, `npm install`, MCP configure, launcher install, prek hooks, welcome panel; VS Code waits |
| `postStartCommand`     | `post_start.py`           | Ownership repair, offline MCP configure, OpenCode service credential refresh, and background CLI refresh (npm plus `agy update`)                                              |
| `postAttachCommand`    | `post_start.py --attach`  | Refresh credentials, MCP config, and an existing OpenCode service after reattach                                                                                              |

The hooks run with the image's `python3` before project dependencies are installed. The Bash commands remain available for manual use. The hooks share `ai_backends.py`,
`cache_contract.py`, `install_env_autoload.py`, `verify_opencode.py`, and `install_agent_clis.py`.

Logs for the background refresh: `/tmp/dxt-agent-cli-refresh.log`.

## No sudo, by construction

- npm global prefix is `/home/vscode/.local`, first on `PATH`.
- `cache_contract.py` repairs the cache mounts and npm paths before setup. It reports the path if a write still fails.
- Cache repair uses `sudo -n` to create missing directories and repair ownership. npm runs as `vscode`.

## Credentials

`.env.local` (gitignored) is the preferred source; process environment wins over the file; empty forwarded variables never hide file values. Supported aliases:

- GitHub: `GITHUB_TOKEN`, `GH_TOKEN`, `GITHUB_PERSONAL_ACCESS_TOKEN`, `GITHUB_PAT`, `GITHUB_MCP_PAT`
- Z.AI: `Z_AI_API_KEY`, `ZAI_API_KEY`
- OpenRouter: `OPENROUTER_API_KEY`
- Google Antigravity CLI: `GEMINI_API_KEY` (used by `agy-gemini`; plain `agy` keeps Google sign-in)
- Unity bridge: `UNITY_PROJECT_PATH`, `UNITY_PROJECT_CONTAINER_PATH`, `UNITY_MCP_BRIDGE_PORT`, `UNITY_MCP_BEARER_TOKEN`

The launchers and shell autoload use the Python 3 resolver in `backend_credentials.py`. The resolver and MCP config generator read `.env.local` as data.

**Interactive shell loading:** post-create installs a guarded shell block, which sources `.devcontainer/env-autoload.sh` in the interactive shell. The container does not set
`BASH_ENV`, so arbitrary Bash subprocesses do not inherit credentials. Native agents launched from the integrated terminal (`claude`, `codex`, `opencode`, `nanocoder`, and `gh`)
receive the managed exports. The OpenCode Z.AI provider uses the loader's `ZHIPU_API_KEY` mirror. Provider launchers disable autoloading before starting their agent subprocesses.
If an OpenCode background service was already running, `post_start.py` restarts it from the credential-bearing lifecycle shell, so a window reload ends any running OpenCode
session. Non-interactive contexts can still evaluate the exports explicitly:

```bash
eval "$(uv run --project tooling~ python -I .devcontainer/ai_backends.py env)"
```

The loader prints one `export KEY='value'` line per credential found (single-quote escaped) and omits keys absent from both the environment and `.env.local`.

`configure --offline` writes all eight client configs (Claude Code, Codex, OpenCode, Nanocoder, VS Code, Cursor, Copilot CLI, Antigravity CLI) in one transaction with rollback,
mode 0600. Antigravity reads the workspace-scoped `.agents/mcp_config.json`; its remote entries use `serverUrl` (Streamable HTTP only) and its stdio entries use a bare
`command`/`args` pair. Generated configs are gitignored. The OpenCode v2 config adds the published schema, uses native `mcp.servers` entries, enables Code Mode, and registers the
shared `.llm/skills` catalog. The 300-second execution timeout covers a Play Mode suite over the bridge. Generated OpenCode credentials use `{env:NAME}` references; they are not
written into the config. It also converts existing v1 MCP and skill fields without replacing explicit values. Session `share` stays `disabled` so transcripts never sync to a public
URL. OpenCode references the variable that supplied each credential: the accepted alias itself when it supplied the value, else the canonical `GITHUB_TOKEN` / `ZAI_API_KEY` names.
`ai_backends.py env` exports that supplying name as well as the canonical one, so `{env:NAME}` resolves outside the devcontainer too. After editing `.env.local`, run
`npm run unity:mcp:configure -- --offline` and restart the agents' MCP connections.

## Alternate agent backends (`claude-zai` / `codex-zai` / `claude-openrouter` / `codex-openrouter` / `agy-gemini`)

`npm run ai:backends -- install` installs process-scoped launchers that never touch the native `claude`/`codex`/`agy` defaults:

- `claude-zai` — isolated `CLAUDE_CONFIG_DIR`, `ANTHROPIC_BASE_URL=https://api.z.ai/api/anthropic`, model defaults `glm-5.3[1m]` / `glm-5.3-flash[1m]`, sandbox handling tuned for
  running inside (sandbox off, container is the boundary) vs outside (scrubber on). `ZAI_API_KEY`/`Z_AI_API_KEY` resolve from the environment or `.env.local`.
- `codex-zai` — dedicated Codex profile + model catalog (`glm-5.3`, Responses API `https://api.z.ai/api/v1`), shell environment filtered so the key never reaches subprocesses or
  stdio MCP servers.

Z.AI overrides: `CODEX_ZAI_MODEL`, `CODEX_ZAI_REASONING_EFFORT`, `CLAUDE_ZAI_*_MODEL`, `ZAI_API_TIMEOUT_MS` (default 3000000, matching the GLM coding-plan guidance),
`CLAUDE_ZAI_CONFIG_DIR`, `AI_BACKENDS_CONTAINER_MODE`, `CLAUDE_ZAI_SUBPROCESS_ENV_SCRUB`. The launchers are regression-tested (`tooling~/scripts/tests/test_ai_backends.py`).

### OpenRouter (API key, any model)

Put `OPENROUTER_API_KEY` in the environment or `.env.local` (the launcher parses `.env.local` as data), then:

- `claude-openrouter` — OpenRouter's Anthropic Messages-compatible endpoint (`ANTHROPIC_BASE_URL=https://openrouter.ai/api`, `ANTHROPIC_API_KEY` explicitly empty per OpenRouter's
  Claude Code guide, gateway model picker enabled). Model slots default to `anthropic/claude-sonnet-5` (sonnet), `anthropic/claude-opus-5` (opus), `anthropic/claude-haiku-4.5`
  (haiku), `anthropic/claude-fable-5.1` (fable) and `anthropic/claude-sonnet-5` (subagents); override with `CLAUDE_OPENROUTER_{SONNET,OPUS,HAIKU,FABLE,SUBAGENT}_MODEL` — any
  OpenRouter slug works.
- `codex-openrouter` — Codex profile `devcontainer-openrouter` against OpenRouter's Responses API (`https://openrouter.ai/api/v1`, `wire_api="responses"`; chat was removed in codex
  0.15x). Authentication uses a command-backed auth block (per OpenRouter's Codex guide) so Codex fetches the live model catalog — `env_key` would run non-OpenAI models on fallback
  metadata. The key still never reaches agent subprocesses (shell environment filter). Default model `openai/gpt-5.6-sol`; override with `CODEX_OPENROUTER_MODEL`.

More overrides: `OPENROUTER_API_TIMEOUT_MS`, `CLAUDE_OPENROUTER_CONFIG_DIR`, `CLAUDE_OPENROUTER_GATEWAY_DISCOVERY` (0/1), `CLAUDE_OPENROUTER_SUBPROCESS_ENV_SCRUB`,
`AI_BACKENDS_CONTAINER_MODE`.

### Google Antigravity CLI (`agy-gemini`)

The image bakes the latest `agy` from Google's per-platform manifest (SHA-512 verified) into `/home/vscode/.local/bin`, and every start runs `agy update`. Plain `agy` keeps Google
sign-in: a browser flow locally, or the printed URL/code loop over a remote terminal. Set `AGY_ADC_AUTH=true` for Application Default Credentials in enterprise headless runs.

For a browser-free or CI path, put `GEMINI_API_KEY` in the environment or `.env.local` (create it in Google AI Studio), then:

```bash
agy-gemini              # interactive TUI
agy-gemini -p "..."     # headless, prints the response
```

`agy-gemini` exports the key, then passes `--settings '{"modelProvider":"gemini"}'` for that process only. The provider is never written to
`~/.gemini/antigravity-cli/settings.json`, so plain `agy` is unaffected and the CLI never refuses to start after the key is removed. `AGY_GEMINI_MODEL` is forwarded as `--model`;
`GOOGLE_GEMINI_BASE_URL` passes through for a custom Gemini-compatible endpoint.

Antigravity's MCP server is configured per workspace in `.agents/mcp_config.json` (gitignored). If a user-global server of the same name is already running, keep the names
distinct: Antigravity keeps the server that started first.

## Caches and mounts

The container uses `tooling~/.venv-container-linux` for uv, so container and host environments stay separate. On a native host, `uv run --project tooling~` shares one
`tooling~/.venv` across host platforms - delete it when switching host OS or architecture. Set `UV_PROJECT_ENVIRONMENT` to use an explicit path; container setup preserves this
override.

Deterministic named volumes survive full rebuilds: NuGet, dotnet tools, PowerShell modules, pip, npm cache, and the Linux `node_modules` tree. A project directory is needed only
for direct access to files on the Editor machine. For an explicitly mounted project, set `UNITY_PROJECT_CONTAINER_PATH` to the mount point.

## Verify

```bash
npm test                                   # node --test tooling~/scripts/mcp/__tests__
python3 -m unittest discover -s tooling~/scripts/tests -p test_ai_backends.py   # provider launcher regression suite
python3 -m unittest discover -s tooling~/scripts/tests -p test_devcontainer.py   # image, installer, and lifecycle contract
agy --version                              # baked Antigravity CLI from the user prefix
npm run unity:mcp:probe                    # host editor readiness (bridge running)
```
