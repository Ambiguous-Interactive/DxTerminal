#!/usr/bin/env bash
set -euo pipefail
case "$1" in usdirect|frrelease|frspace|frreverse) export DX_VARIANT="$1";; *) exit 2;; esac
case "$2" in plain|prompt) export DX_FIELD="$2";; *) exit 2;; esac
source_bundle="$RUNNER_TEMP/screen-game"
export RUNNER_TEMP="$RUNNER_TEMP/variant-$DX_VARIANT-$DX_FIELD"
mkdir -m 700 "$RUNNER_TEMP"
cp -R "$source_bundle" "$RUNNER_TEMP/screen-game"
xvfb-run -a -s '-screen 0 1280x1024x24 -nolisten tcp -noreset' dbus-run-session -- bash -eu -s <<'DESKTOP'
export DX_TERMINAL_XVFB="$DISPLAY"
export HOME="$RUNNER_TEMP/unit-home"
export XDG_CONFIG_HOME="$HOME/.config" XDG_RUNTIME_DIR="$HOME/run" LC_ALL=C.UTF-8
mkdir -m 700 "$HOME" "$XDG_CONFIG_HOME" "$XDG_RUNTIME_DIR"
export GSETTINGS_BACKEND=memory IBUS_ENABLE_CTRL_SHIFT_U=1 IBUS_ENABLE_CONTROL_SHIFT_U=1
export SDL_IM_MODULE=ibus XMODIFIERS=@im=ibus SDL_IME_INTERNAL_EDITING=0 SDL_IME_SUPPORT_EXTENDED_TEXT=0
ibus-daemon --single --cache=none --emoji-extension=disable > "$HOME/ibus.log" 2>&1 &
ibus_pid=$!
trap 'kill "$ibus_pid" 2>/dev/null || true' EXIT
engine=xkb:us::eng
if [[ "$DX_VARIANT" == fr* ]]; then engine=xkb:fr::fra; fi
for retry in {1..60}; do
  if ibus engine "$engine" 2>/dev/null; then break; fi
  sleep 0.2
done
test "$(ibus engine)" = "$engine"
case "$DX_VARIANT" in
  fr*) setxkbmap -layout fr ;;
  us*) setxkbmap -layout us ;;
  *) exit 2 ;;
esac
setxkbmap -query
ibus engine
address=$(find "$XDG_CONFIG_HOME/ibus/bus" -type f -print -quit)
test -s "$address"
IBUS_ADDRESS="$address" /usr/bin/python3 tooling~/compat/screen-trial/desktop.py
DESKTOP
