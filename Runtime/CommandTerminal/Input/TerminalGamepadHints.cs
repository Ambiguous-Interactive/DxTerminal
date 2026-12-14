namespace WallstopStudios.DxCommandTerminal.Input
{
#if ENABLE_INPUT_SYSTEM
    using System;
    using UnityEngine.InputSystem;
    using UnityEngine.InputSystem.Controls;
    using UnityEngine.UIElements;

    // Create the strip only when a pad actually drives the Actions tab.
    internal sealed class TerminalGamepadHints : IDisposable
    {
        private readonly VisualElement _terminal;
        private readonly VisualElement _row;
        private readonly Hint _submit;
        private readonly Hint _cancel;
        private readonly Hint _edit;
        private readonly Hint _previous;
        private readonly Hint _next;
        private readonly Label _chord;
        private Gamepad _pad;
        private VisualElement _card;
        private InputAction _toggle;
        private bool _bindingsChanged;

        internal TerminalGamepadHints(VisualElement terminal, VisualElement actions)
        {
            _terminal = terminal;
            _row = new VisualElement { name = "ActionPadHints", pickingMode = PickingMode.Ignore };
            _row.AddToClassList("terminal-pad-hints");
            _submit = new Hint(_row, "PadSubmit", "Select");
            _cancel = new Hint(_row, "PadCancel", "Close");
            _edit = new Hint(_row, "PadEdit", "Edit values");
            _previous = new Hint(_row, "PadPrevious", "Previous tab");
            _next = new Hint(_row, "PadNext", "Next tab");
            _chord = new Label("Hold View + Menu 1 s to close") { name = "PadChord", pickingMode = PickingMode.Ignore };
            _chord.AddToClassList("terminal-pad-chord");
            _row.Add(_chord);
            actions.parent.Insert(actions.parent.IndexOf(actions) + 1, _row);
            _terminal.RegisterCallback<FocusInEvent>(OnFocus);
            _terminal.RegisterCallback<KeyDownEvent>(HideForOtherInput, TrickleDown.TrickleDown);
            _terminal.RegisterCallback<PointerDownEvent>(HideForOtherInput, TrickleDown.TrickleDown);
        }

        private static bool UsesDefaultChord(InputAction toggle, Gamepad pad)
        {
            if (toggle == null || !toggle.enabled || toggle.actionMap == null || toggle.actionMap.id != TerminalPlayerInputController.PackageMapId)
            {
                return false;
            }

            int first = toggle.GetBindingIndexForControl(pad.selectButton);
            int second = toggle.GetBindingIndexForControl(pad.startButton);
            if (first < 1 || second != first + 1)
            {
                return false;
            }
            InputBinding chord = toggle.bindings[first - 1];
            return chord.isComposite
                && toggle.bindings[first].isPartOfComposite
                && toggle.bindings[second].isPartOfComposite
                && string.Equals(chord.effectivePath, "OneModifier(modifiersOrder=2)", StringComparison.OrdinalIgnoreCase)
                && string.Equals(chord.effectiveInteractions, "hold(duration=1)", StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            Hide();
            _terminal.UnregisterCallback<FocusInEvent>(OnFocus);
            _terminal.UnregisterCallback<KeyDownEvent>(HideForOtherInput, TrickleDown.TrickleDown);
            _terminal.UnregisterCallback<PointerDownEvent>(HideForOtherInput, TrickleDown.TrickleDown);
            _row.RemoveFromHierarchy();
        }

        internal void Show(Gamepad pad, InputAction submit, InputAction cancel, InputAction edit, InputAction previous, InputAction next, InputAction toggle)
        {
            if (_pad == null)
            {
                InputSystem.onActionChange += OnActionChange;
            }
            _bindingsChanged |= _pad != pad || _toggle != toggle;
            _pad = pad;
            _toggle = toggle;
            _bindingsChanged |= _submit.Bind(submit) | _cancel.Bind(cancel) | _edit.Bind(edit) | _previous.Bind(previous) | _next.Bind(next);
            RefreshBindings();
            UpdateLabels(_terminal.panel?.focusController?.focusedElement as VisualElement);
        }

        internal void Hide()
        {
            if (_pad == null)
            {
                return;
            }
            InputSystem.onActionChange -= OnActionChange;
            _pad = null;
            MarkCard(null);
            _row.style.display = DisplayStyle.None;
            _terminal.RemoveFromClassList("terminal-root--gamepad");
        }

        internal void RefreshBindings()
        {
            if (_pad == null)
            {
                return;
            }
            if (!_pad.added || !_pad.enabled)
            {
                Hide();
                return;
            }
            if (!_bindingsChanged)
            {
                return;
            }

            _bindingsChanged = false;
            bool visible = _submit.Refresh(_pad) | _cancel.Refresh(_pad) | _edit.Refresh(_pad);
            bool previous = _previous.Refresh(_pad);
            bool next = _next.Refresh(_pad);
            _previous.Action.text = next ? string.Empty : "Previous tab";
            _next.Action.text = previous ? "Tabs" : "Next tab";
            bool chordVisible = UsesDefaultChord(_toggle, _pad);
            _chord.style.display = chordVisible ? new StyleEnum<DisplayStyle>(StyleKeyword.Null) : new StyleEnum<DisplayStyle>(DisplayStyle.None);
            bool hasKeys = visible || previous || next || chordVisible;
            _row.style.display = hasKeys ? DisplayStyle.Flex : DisplayStyle.None;
            // Navigate can still move focus when every button prompt is unbound.
            _terminal.AddToClassList("terminal-root--gamepad");
        }

        private void OnActionChange(object source, InputActionChange change)
        {
            if (
                change
                is InputActionChange.BoundControlsChanged
                    or InputActionChange.ActionEnabled
                    or InputActionChange.ActionDisabled
                    or InputActionChange.ActionMapEnabled
                    or InputActionChange.ActionMapDisabled
            )
            {
                _bindingsChanged = true;
            }
        }

        private void HideForOtherInput(EventBase evt)
        {
            if (_pad != null)
            {
                Hide();
            }
        }

        private void OnFocus(FocusInEvent evt)
        {
            if (_pad != null)
            {
                UpdateLabels(evt.target as VisualElement);
            }
        }

        private void MarkCard(VisualElement focused)
        {
            while (focused != null && !focused.ClassListContains("terminal-actions-card"))
            {
                focused = focused.parent;
            }
            if (_card != focused)
            {
                _card?.RemoveFromClassList("terminal-actions-card--pad");
                _card = focused;
                _card?.AddToClassList("terminal-actions-card--pad");
            }
        }

        private void UpdateLabels(VisualElement focused)
        {
            MarkCard(focused);
            bool text = focused is TextField || focused?.GetFirstAncestorOfType<TextField>() != null;
            _submit.Action.text = focused switch
            {
                Button button when button.ClassListContains("terminal-actions-run") => "Run",
                Toggle => "Toggle",
                _ => "Select",
            };
            _cancel.Action.text = text ? "Back" : "Close";
        }

        private sealed class Hint
        {
            internal readonly Label Action;
            private readonly VisualElement _item;
            private readonly Label _key;
            private InputAction _binding;

            internal Hint(VisualElement parent, string name, string text)
            {
                _item = new VisualElement { name = name, pickingMode = PickingMode.Ignore };
                _item.AddToClassList("terminal-pad-hint");
                _key = new Label { name = name + "Key", pickingMode = PickingMode.Ignore };
                _key.AddToClassList("terminal-pad-key");
                Action = new Label(text) { name = name + "Action", pickingMode = PickingMode.Ignore };
                Action.AddToClassList("terminal-pad-action");
                _item.Add(_key);
                _item.Add(Action);
                parent.Add(_item);
            }

            private static string ButtonName(ButtonControl button, Gamepad pad)
            {
                if (!string.Equals(pad.layout, "Gamepad", StringComparison.Ordinal))
                {
                    return button.shortDisplayName ?? button.displayName;
                }
                return button.name switch
                {
                    "buttonSouth" => "A",
                    "buttonEast" => "B",
                    "buttonWest" => "X",
                    "buttonNorth" => "Y",
                    "leftShoulder" => "LB",
                    "rightShoulder" => "RB",
                    _ => button.shortDisplayName ?? button.displayName,
                };
            }

            internal bool Bind(InputAction action)
            {
                bool changed = action != _binding;
                _binding = action;
                return changed;
            }

            internal bool Refresh(Gamepad pad)
            {
                if (_binding != null && _binding.enabled)
                {
                    foreach (InputControl control in _binding.controls)
                    {
                        if (control is ButtonControl button && button.device == pad)
                        {
                            int index = _binding.GetBindingIndexForControl(button);
                            if (0 <= index && !_binding.bindings[index].isPartOfComposite)
                            {
                                _key.text = ButtonName(button, pad);
                                _item.style.display = DisplayStyle.Flex;
                                return true;
                            }
                        }
                    }
                }
                _item.style.display = DisplayStyle.None;
                return false;
            }
        }
    }
#endif
}
