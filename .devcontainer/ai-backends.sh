#!/usr/bin/env bash
# Preserve manual invocations and links installed before the Python port.
set -euo pipefail
script_path="$(realpath -- "${BASH_SOURCE[0]}")"
case "${0##*/}" in
    codex-zai|claude-zai|codex-openrouter|claude-openrouter|agy-gemini)
        set -- "${0##*/}" "$@"
        ;;
esac
LC_ALL="${LC_ALL:-${LC_CTYPE:-${LANG:-C}}}" exec python3 -I "${script_path%/*}/ai_backends.py" "$@"
