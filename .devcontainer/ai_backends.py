#!/usr/bin/env -S python3 -I
"""Install and launch isolated provider backends."""

from __future__ import annotations

import os
import re
import shutil
import signal
import subprocess
import sys
from collections.abc import Sequence
from pathlib import Path
from typing import NoReturn

SCRIPT_DIR = Path(__file__).resolve().parent
OPENROUTER_MODEL = "openai/gpt-5.6-sol"
CLAUDE_MODELS = {
    "zai": {"HAIKU": "glm-5.3-flash[1m]", "SONNET": "glm-5.3[1m]", "OPUS": "glm-5.3[1m]"},
    "openrouter": {
        "FABLE": "anthropic/claude-fable-5.1",
        "HAIKU": "anthropic/claude-haiku-4.5",
        "SONNET": "anthropic/claude-sonnet-5",
        "OPUS": "anthropic/claude-opus-5",
    },
}
CLAUDE_PROVIDER_KEYS = (
    "ANTHROPIC_API_KEY", "ANTHROPIC_MODEL", "ANTHROPIC_DEFAULT_MODEL",
    "ANTHROPIC_SMALL_FAST_MODEL", "CLAUDE_CODE_USE_ANTHROPIC_AWS",
    "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY",
    "CLAUDE_CODE_USE_MANTLE", "CLAUDE_CODE_USE_GATEWAY",
)
MISSING_KEY = {
    "zai": "Set ZAI_API_KEY (or Z_AI_API_KEY) in the environment or the checkout's .env.local before launching a Z.ai backend.",
    "openrouter": "Set OPENROUTER_API_KEY (environment or the checkout's .env.local) before launching an OpenRouter backend.",
    "gemini": "Set GEMINI_API_KEY (environment or the checkout's .env.local) before launching agy-gemini.",
}


def setting(name: str, default: str) -> str:
    return os.environ.get(name) or default


def credentials(args: Sequence[str], *, capture: bool = False) -> subprocess.CompletedProcess[bytes]:
    # CPython may synthesize LC_CTYPE=C.UTF-8 at startup for LANG=C.
    language = setting("LANG", "C")
    character_locale = setting("LC_CTYPE", language)
    if language in ("C", "POSIX") and character_locale == "C.UTF-8":
        character_locale = language
    locale_name = setting("LC_ALL", character_locale)
    return subprocess.run(
        [sys.executable, "-I", str(SCRIPT_DIR / "backend_credentials.py"), *args],
        env={**os.environ, "LC_ALL": locale_name},
        stdout=subprocess.PIPE if capture else None,
    )


def find_credential(*names: str) -> str:
    result = credentials(("get", *names), capture=True)
    return os.fsdecode(result.stdout) if result.returncode == 0 else ""


def require_credential(provider: str, *names: str) -> str:
    value = find_credential(*names)
    if not value:
        raise ValueError(MISSING_KEY[provider])
    return value


def home_setting(name: str, suffix: str) -> str:
    override = os.environ.get(name)
    if override:
        return override
    user_home = os.environ.get("HOME")
    if user_home is None:
        raise ValueError(f"Set HOME or {name}.")
    return f"{user_home}/{suffix}"


def profiles(home: str, *args: str, capture: bool = False) -> str:
    result = subprocess.run(
        [sys.executable, "-I", str(SCRIPT_DIR / "backend_profiles.py"), f"--home={home}", *args],
        stdout=subprocess.PIPE if capture else None,
        check=True,
    )
    return result.stdout.decode("utf-8").rstrip("\n") if capture else ""


def require_cli(name: str) -> str:
    executable = shutil.which(name)
    if executable is None:
        raise ValueError(f"{name} is not installed.")
    return executable


def launch(executable: str, name: str, args: Sequence[str], environment: dict[str, str]) -> NoReturn:
    environment.update(DXT_ENV_AUTOLOAD_DISABLED="1", BASH_ENV=os.devnull)
    # Python ignores SIGPIPE. The interactive CLI expects the shell default.
    signal.signal(signal.SIGPIPE, signal.SIG_DFL)
    os.execve(executable, [name, *args], environment)


def claude_sandbox(request: str, environment: dict[str, str]) -> tuple[str, list[str]]:
    mode = setting("AI_BACKENDS_CONTAINER_MODE", "auto")
    if mode == "auto":
        in_container = Path("/.dockerenv").is_file() or Path("/run/.containerenv").is_file()
    elif mode in ("yes", "no"):
        in_container = mode == "yes"
    else:
        raise ValueError("AI_BACKENDS_CONTAINER_MODE must be auto, yes, or no.")
    if request == "auto":
        scrub = "0" if in_container else "1"
    elif request in ("0", "1"):
        scrub = request
    else:
        raise ValueError("The subprocess env scrub must be auto, 0, or 1.")

    if sys.platform.startswith("linux") and scrub == "1":
        if shutil.which("bwrap") is None:
            raise ValueError("bubblewrap is required for Claude subprocess isolation; install bubblewrap and socat.")
        if shutil.which("socat") is None:
            raise ValueError("socat is required for Claude sandbox networking; install bubblewrap and socat.")
        # The shell probe must not reload keys that the launcher removed.
        probe_env = {**environment, "DXT_ENV_AUTOLOAD_DISABLED": "1", "BASH_ENV": os.devnull}
        result = subprocess.run(
            ["bwrap", "--unshare-user", "--ro-bind", "/", "/", "--bind", "/proc", "/proc", "--dev", "/dev", "true"],
            env=probe_env,
        )
        if result.returncode:
            raise ValueError(
                "Claude subprocess isolation cannot create its nested sandbox. "
                "Set the subprocess env scrub to 0 to rely on the outer devcontainer boundary."
            )
    sandbox = '{"sandbox":{"enabled":false,"enableWeakerNestedSandbox":true}}'
    return scrub, ["--settings", sandbox] if in_container else []


def launch_codex(provider: str, args: Sequence[str]) -> NoReturn:
    executable = require_cli("codex")
    environment = dict(os.environ)
    if provider == "zai":
        environment["ZAI_API_KEY"] = require_credential(provider, "ZAI_API_KEY", "Z_AI_API_KEY")
        environment.pop("Z_AI_API_KEY", None)
        environment.pop("ZHIPU_API_KEY", None)
        home = home_setting("CODEX_HOME", ".codex")
        catalog = profiles(home, "zai", "--launch", capture=True)
        model = setting("CODEX_ZAI_MODEL", "glm-5.3")
        effort = setting("CODEX_ZAI_REASONING_EFFORT", "max")
        if effort not in ("low", "high", "max"):
            raise ValueError("CODEX_ZAI_REASONING_EFFORT must be low, high, or max.")
        options = ["--config", f'model_reasoning_effort="{effort}"', "--config", catalog]
    else:
        environment["OPENROUTER_API_KEY"] = require_credential(provider, "OPENROUTER_API_KEY")
        home = home_setting("CODEX_HOME", ".codex")
        if not (Path(home) / "devcontainer-openrouter.config.toml").is_file():
            profiles(home, "openrouter", f"--model={OPENROUTER_MODEL}")
        model = setting("CODEX_OPENROUTER_MODEL", OPENROUTER_MODEL)
        options = []
    launch(executable, "codex", [
        "--profile", f"devcontainer-{provider}", "--model", model,
        "--config", f'model_provider="{provider.upper()}"', *options, *args,
    ], environment)


def launch_claude(provider: str, args: Sequence[str]) -> NoReturn:
    executable = require_cli("claude")
    prefix = f"CLAUDE_{provider.upper()}"
    if provider == "zai":
        provider_keys = ("ZAI_API_KEY", "Z_AI_API_KEY", "ZHIPU_API_KEY")
        key = require_credential(provider, *provider_keys[:2])
        base_url = "https://api.z.ai/api/anthropic"
        timeout_name, default_timeout = "ZAI_API_TIMEOUT_MS", "3000000"
    else:
        provider_keys = ("OPENROUTER_API_KEY",)
        key = require_credential(provider, *provider_keys)
        base_url = "https://openrouter.ai/api"
        timeout_name, default_timeout = "OPENROUTER_API_TIMEOUT_MS", "300000"
    config = home_setting(f"{prefix}_CONFIG_DIR", f".claude-{provider}")
    timeout = setting(timeout_name, default_timeout)
    if re.fullmatch(r"[0-9]+", timeout) is None:
        raise ValueError(f"{timeout_name} must be a positive integer.")
    if timeout == "0":
        raise ValueError(f"{timeout_name} must be greater than zero.")
    directory = Path(config)
    directory.mkdir(parents=True, exist_ok=True)
    directory.chmod(0o700)
    environment = dict(os.environ)
    for name in provider_keys:
        environment.pop(name, None)

    scrub, options = claude_sandbox(setting(f"{prefix}_SUBPROCESS_ENV_SCRUB", "auto"), environment)
    for name in CLAUDE_PROVIDER_KEYS:
        environment.pop(name, None)
    for role, default in CLAUDE_MODELS[provider].items():
        environment[f"ANTHROPIC_DEFAULT_{role}_MODEL"] = setting(f"{prefix}_{role}_MODEL", default)
    environment.update(
        ANTHROPIC_AUTH_TOKEN=key,
        ANTHROPIC_BASE_URL=base_url,
        API_TIMEOUT_MS=timeout,
        CLAUDE_CODE_AUTO_COMPACT_WINDOW="1000000",
        CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC="1",
        CLAUDE_CODE_PROVIDER_MANAGED_BY_HOST="1",
        CLAUDE_CODE_SUBPROCESS_ENV_SCRUB=scrub,
        CLAUDE_CONFIG_DIR=config,
    )
    if provider == "openrouter":
        environment.update(
            ANTHROPIC_API_KEY="",
            CLAUDE_CODE_SUBAGENT_MODEL=setting("CLAUDE_OPENROUTER_SUBAGENT_MODEL", CLAUDE_MODELS[provider]["SONNET"]),
            CLAUDE_CODE_ENABLE_GATEWAY_MODEL_DISCOVERY=setting("CLAUDE_OPENROUTER_GATEWAY_DISCOVERY", "1"),
        )
    launch(executable, "claude", [*options, *args], environment)


def launch_gemini(args: Sequence[str]) -> NoReturn:
    executable = require_cli("agy")
    key = require_credential("gemini", "GEMINI_API_KEY")
    model = find_credential("AGY_GEMINI_MODEL")
    options = ["--model", model] if model else []
    launch(executable, "agy", [
        "--settings", '{"modelProvider":"gemini"}', *options, *args,
    ], {**os.environ, "GEMINI_API_KEY": key})


LAUNCHERS = {
    "codex-zai": (launch_codex, "zai"),
    "codex-openrouter": (launch_codex, "openrouter"),
    "claude-zai": (launch_claude, "zai"),
    "claude-openrouter": (launch_claude, "openrouter"),
}

HELP = """\
Usage:
  python3 .devcontainer/ai_backends.py install
  python3 .devcontainer/ai_backends.py env
  codex-zai [codex arguments...]
  claude-zai [claude arguments...]
  codex-openrouter [codex arguments...]
  claude-openrouter [claude arguments...]
  agy-gemini [agy arguments...]

The ordinary `codex`, `claude`, and `agy` commands retain their native backends.

`env` prints `export KEY='value'` lines for every managed credential found in
the environment or the checkout's .env.local (never sourced, parsed as data):
ZAI_API_KEY, ZHIPU_API_KEY (for native opencode's Z.AI Coding Plan provider),
OPENROUTER_API_KEY, GEMINI_API_KEY (for agy-gemini), GITHUB_TOKEN (from any
GitHub alias), UNITY_MCP_BEARER_TOKEN, UNITY_MCP_ENABLED, and
UNITY_PROJECT_PATH. A credential an alias supplied is exported under the
alias's own name as well, because generated OpenCode configs reference that
name ({env:GITHUB_MCP_PAT}, {env:Z_AI_API_KEY}) and the lookup resolves only
against the exact exported key. Native tools can pick the credentials up with:
eval "$(python3 .devcontainer/ai_backends.py env)".

Z.ai backends: set ZAI_API_KEY (or Z_AI_API_KEY) in the environment or the
checkout's .env.local. Optional overrides: CODEX_ZAI_MODEL,
CODEX_ZAI_REASONING_EFFORT, ZAI_API_TIMEOUT_MS (default 3000000),
CLAUDE_ZAI_CONFIG_DIR,
CLAUDE_ZAI_HAIKU_MODEL, CLAUDE_ZAI_SONNET_MODEL, CLAUDE_ZAI_OPUS_MODEL,
AI_BACKENDS_CONTAINER_MODE, CLAUDE_ZAI_SUBPROCESS_ENV_SCRUB (auto, 0, or 1).

OpenRouter backends: set OPENROUTER_API_KEY in the environment or the
checkout's .env.local (parsed as data, never sourced). Optional overrides:
CODEX_OPENROUTER_MODEL (default openai/gpt-5.6-sol),
CLAUDE_OPENROUTER_FABLE_MODEL (default anthropic/claude-fable-5.1),
CLAUDE_OPENROUTER_OPUS_MODEL (default anthropic/claude-opus-5),
CLAUDE_OPENROUTER_SONNET_MODEL (default anthropic/claude-sonnet-5),
CLAUDE_OPENROUTER_HAIKU_MODEL (default anthropic/claude-haiku-4.5),
CLAUDE_OPENROUTER_SUBAGENT_MODEL, CLAUDE_OPENROUTER_CONFIG_DIR,
CLAUDE_OPENROUTER_GATEWAY_DISCOVERY (0 or 1, default 1),
OPENROUTER_API_TIMEOUT_MS, AI_BACKENDS_CONTAINER_MODE,
CLAUDE_OPENROUTER_SUBPROCESS_ENV_SCRUB (auto, 0, or 1).

Antigravity CLI: set GEMINI_API_KEY in the environment or the checkout's
.env.local, then run agy-gemini. The launcher applies modelProvider=gemini for
that session only, so plain `agy` keeps Google sign-in and no setting is
persisted. Optional override: AGY_GEMINI_MODEL (passed as --model).
"""


def main(invoked_as: str, args: Sequence[str]) -> int:
    action = Path(invoked_as).name
    if action not in LAUNCHERS and action != "agy-gemini":
        action = (args[0] or "help") if args else "help"
        args = args[1:]
    try:
        launcher = LAUNCHERS.get(action)
        if launcher is not None:
            run, provider = launcher
            run(provider, args)
        if action == "agy-gemini":
            launch_gemini(args)
        if action == "install":
            profiles(home_setting("CODEX_HOME", ".codex"), "install", f"--model={OPENROUTER_MODEL}")
        elif action == "env":
            return credentials(("env",)).returncode
        elif action in ("help", "-h", "--help"):
            print(HELP, end="")
        else:
            raise ValueError(f"Unknown action: {action}")
    except subprocess.CalledProcessError as error:
        return error.returncode if error.returncode >= 0 else 128 - error.returncode
    except (OSError, ValueError) as error:
        print(f"[ai-backends] ERROR: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[0], sys.argv[1:]))
