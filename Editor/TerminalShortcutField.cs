#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor
{
    using System;
    using System.Globalization;
    using Input;
    using UI;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;

    internal sealed class TerminalShortcutField
    {
        private readonly VisualElement _keys;
        private readonly Label _notice;
        private readonly Button _button;
        private readonly Func<string> _read;
        private readonly Func<string, bool> _write;
        private bool _recording;

        internal TerminalShortcutField(VisualElement parent, string title, string id, Func<string> read, Func<string, bool> write)
        {
            _read = read;
            _write = write;
            VisualElement row = TerminalEditorControls.Row(parent, title);
            _keys = new VisualElement { name = id };
            _keys.AddToClassList("dx-field");
            _keys.AddToClassList("dx-keys");
            row.Add(_keys);
            _button = new Button(() =>
            {
                SetRecording(!_recording && !EditorApplication.isPlayingOrWillChangePlaymode);
            })
            {
                name = $"Record{id}",
                text = "Record",
                tooltip = "Press a shortcut. Escape cancels recording.",
            };
            _button.RegisterCallback<KeyDownEvent>(ReceiveKey, TrickleDown.TrickleDown);
            _button.RegisterCallback<BlurEvent>(evt =>
            {
                if (_recording)
                {
                    SetRecording(false);
                }
            });
            TerminalEditorControls.EditModeOnly(_button);
            row.Add(_button);
            _notice = TerminalEditorStyles.Text(string.Empty, "dx-detail");
            parent.Add(_notice);
            SetRecording(false);
            Refresh();
        }

        internal static bool TryEncode(KeyCode key, EventModifiers modifiers, out string shortcut)
        {
            if (HasModifier(modifiers, EventModifiers.Alt) || HasModifier(modifiers, EventModifiers.Command))
            {
                shortcut = string.Empty;
                return false;
            }

            string name = key switch
            {
                >= KeyCode.A and <= KeyCode.Z => key.ToString().ToLowerInvariant(),
                >= KeyCode.Alpha0 and <= KeyCode.Alpha9 => ((int)key - (int)KeyCode.Alpha0).ToString(CultureInfo.InvariantCulture),
                >= KeyCode.F1 and <= KeyCode.F12 => key.ToString().ToLowerInvariant(),
                KeyCode.BackQuote => "`",
                KeyCode.Space => "space",
                KeyCode.Minus => "-",
                KeyCode.Equals => "=",
                KeyCode.LeftBracket => "[",
                KeyCode.RightBracket => "]",
                KeyCode.Semicolon => ";",
                KeyCode.Quote => "'",
                KeyCode.Backslash => "\\",
                KeyCode.Comma => ",",
                KeyCode.Period => ".",
                KeyCode.Slash => "/",
                KeyCode.Tab => "tab",
                KeyCode.LeftArrow => "left",
                KeyCode.RightArrow => "right",
                KeyCode.UpArrow => "up",
                KeyCode.DownArrow => "down",
                _ => string.Empty,
            };
            if (name.Length == 0)
            {
                shortcut = string.Empty;
                return false;
            }

            string control = HasModifier(modifiers, EventModifiers.Control) ? "ctrl+" : string.Empty;
            string shift = HasModifier(modifiers, EventModifiers.Shift) ? "shift+" : string.Empty;
            shortcut = $"{control}{shift}{name}";
            return true;
        }

        private static bool HasModifier(EventModifiers modifiers, EventModifiers value)
        {
            return (modifiers & value) != 0;
        }

        internal void Refresh()
        {
            _keys.Clear();
            string value = _read();
            if (string.IsNullOrEmpty(value))
            {
                AddKey("None");
                return;
            }
            InputHelpers.CachedKeyName chord = InputHelpers.ResolveKeyName(value);
            if (chord.CtrlRequired)
            {
                AddKey("Ctrl");
            }
            if (chord.ShiftRequired)
            {
                AddKey("Shift");
            }
            string name = chord.Name;
            AddKey(string.IsNullOrEmpty(name) ? value : $"{char.ToUpperInvariant(name[0])}{name.Substring(1)}");
        }

        private void AddKey(string name)
        {
            _keys.Add(TerminalEditorStyles.Text(name, "dx-key"));
        }

        private void SetRecording(bool active)
        {
            _recording = active;
            _button.text = active ? "Cancel" : "Record";
            _button.EnableInClassList("dx-selected", active);
            _notice.text = active ? "Press a key with optional Ctrl or Shift. Escape cancels." : string.Empty;
            _notice.style.display = active ? DisplayStyle.Flex : DisplayStyle.None;
            if (active)
            {
                _button.Focus();
            }
        }

        private void ReceiveKey(KeyDownEvent evt)
        {
            if (!_recording)
            {
                return;
            }

            KeyEvents.Consume(_button, evt);
            evt.StopImmediatePropagation();
            if (EditorApplication.isPlayingOrWillChangePlaymode || evt.keyCode == KeyCode.Escape)
            {
                SetRecording(false);
                return;
            }
            if (evt.keyCode is KeyCode.LeftControl or KeyCode.RightControl or KeyCode.LeftShift or KeyCode.RightShift or KeyCode.None)
            {
                return;
            }

            if (!TryEncode(evt.keyCode, evt.modifiers, out string shortcut))
            {
                _notice.text = "Try a letter, digit, punctuation, Space, Tab, arrow or F1–F12.";
                return;
            }
            SetRecording(false);
            if (!_write(shortcut))
            {
                _notice.text = "The shortcut source changed. Check the settings and record again.";
                _notice.style.display = DisplayStyle.Flex;
            }
            Refresh();
        }
    }
}
#endif
