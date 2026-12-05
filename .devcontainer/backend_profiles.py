"""Generate the devcontainer's isolated Codex profiles."""

from __future__ import annotations

import argparse
import json
import sys
import tempfile
from pathlib import Path

ZAI_PROFILE_NAME = "devcontainer-zai.config.toml"
ZAI_CATALOG_NAME = "devcontainer-zai-models.json"
OPENROUTER_PROFILE_NAME = "devcontainer-openrouter.config.toml"

# Model metadata follows Z.ai's Codex Responses integration contract.
ZAI_CATALOG = """\
{
  "models": [
    {
      "slug": "glm-5.3",
      "display_name": "glm-5.3",
      "description": "Z.ai flagship coding model",
      "default_reasoning_level": "max",
      "supported_reasoning_levels": [
        {
          "effort": "low",
          "description": "Light reasoning"
        },
        {
          "effort": "high",
          "description": "Enhanced reasoning"
        },
        {
          "effort": "max",
          "description": "Deep reasoning"
        }
      ],
      "shell_type": "shell_command",
      "visibility": "list",
      "supported_in_api": true,
      "priority": 0,
      "base_instructions": "",
      "supports_reasoning_summaries": true,
      "default_reasoning_summary": "none",
      "support_verbosity": false,
      "apply_patch_tool_type": "freeform",
      "truncation_policy": {
        "mode": "bytes",
        "limit": 10000
      },
      "context_window": 1048576,
      "max_context_window": 1048576,
      "effective_context_window_percent": 95,
      "supports_parallel_tool_calls": true,
      "experimental_supported_tools": [],
      "input_modalities": [
        "text"
      ]
    }
  ]
}
"""

ZAI_PROFILE = """\
model_provider = "ZAI"
model = "glm-5.3"
model_reasoning_effort = "max"
model_catalog_json = {catalog_path}

[model_providers.ZAI]
name = "ZAI"
base_url = "https://api.z.ai/api/v1"
env_key = "ZAI_API_KEY"
wire_api = "responses"
request_max_retries = 4
stream_max_retries = 5
stream_idle_timeout_ms = 300000

[shell_environment_policy]
filters = {{ ZAI_API_KEY = "exclude", Z_AI_API_KEY = "exclude" }}
"""

# Command-backed auth lets Codex fetch OpenRouter's live model catalog.
OPENROUTER_PROFILE = r"""model_provider = "OPENROUTER"
model = {default_model}

[model_providers.OPENROUTER]
name = "OPENROUTER"
base_url = "https://openrouter.ai/api/v1"
wire_api = "responses"
request_max_retries = 4
stream_max_retries = 5
stream_idle_timeout_ms = 300000

[model_providers.OPENROUTER.auth]
command = "sh"
args = ["-c", "printf '%s' \"${{OPENROUTER_API_KEY}}\""]

[shell_environment_policy]
filters = {{ OPENROUTER_API_KEY = "exclude" }}
"""


def toml_string(value: str) -> str:
    # JSON escapes the TOML delimiters and C0 controls. TOML also reserves DEL.
    return json.dumps(value, ensure_ascii=False).replace("\x7f", r"\u007f")


def write_profiles(home: Path, files: dict[str, str]) -> None:
    home.mkdir(mode=0o700, parents=True, exist_ok=True)
    home.chmod(0o700)
    for name in files:
        destination = home / name
        if destination.is_dir():
            raise IsADirectoryError(f"Expected a profile file at {destination}")
    with tempfile.TemporaryDirectory(prefix=".backend-profiles-", dir=home) as staging:
        staged = Path(staging)
        for name, contents in files.items():
            path = staged / name
            path.write_bytes(contents.encode("utf-8"))
            path.chmod(0o600)
        for name in files:
            (staged / name).replace(home / name)


def prepare_zai(home: str, launch: bool) -> None:
    directory = Path(home)
    catalog_path = toml_string(f"{home}/{ZAI_CATALOG_NAME}")
    files = {
        ZAI_CATALOG_NAME: ZAI_CATALOG,
        ZAI_PROFILE_NAME: ZAI_PROFILE.format(catalog_path=catalog_path),
    }
    if not launch or not all((directory / name).is_file() for name in files):
        write_profiles(directory, files)
    if launch:
        sys.stdout.buffer.write(f"model_catalog_json={catalog_path}\n".encode("utf-8"))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--home", required=True)
    providers = parser.add_subparsers(dest="provider", required=True)
    zai = providers.add_parser("zai")
    zai.add_argument("--launch", action="store_true")
    openrouter = providers.add_parser("openrouter")
    openrouter.add_argument("--model", required=True)
    args = parser.parse_args()

    try:
        if args.provider == "zai":
            prepare_zai(args.home, args.launch)
        else:
            write_profiles(Path(args.home), {
                OPENROUTER_PROFILE_NAME: OPENROUTER_PROFILE.format(default_model=toml_string(args.model)),
            })
    except (OSError, UnicodeError) as error:
        print(f"[ai-backends] ERROR: Cannot write Codex profile: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
