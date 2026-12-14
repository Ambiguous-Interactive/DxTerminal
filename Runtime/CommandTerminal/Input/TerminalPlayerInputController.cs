namespace WallstopStudios.DxCommandTerminal.Input
{
#if ENABLE_INPUT_SYSTEM
    using System;
    using Backend;
    using UI;
    using UnityEngine;
    using UnityEngine.InputSystem;
    using UnityEngine.InputSystem.Controls;
    using UnityEngine.UIElements;

    [DisallowMultipleComponent]
    public class TerminalPlayerInputController : MonoBehaviour
    {
        internal static readonly Guid PackageMapId = new("606fb04d-1d86-42cb-a430-ef4f04fbaa98");

        /// <summary>
        ///     Whether either console surface's text field currently holds
        ///     panel focus. The live read is the shipped behavior; a game
        ///     that wants a non-toggle character binding to keep running
        ///     while the field has focus overrides this to <c>false</c>,
        ///     which restores the pre-rule behavior for non-toggle messages.
        ///     The two toggle messages do not consult this
        ///     property - their key is reserved (#218).
        /// </summary>
        protected virtual bool TextInputOwnsFocus
        {
            get { return TerminalUI.AnyConsoleFieldOwnsFocus(); }
        }

        protected virtual float NavigationTime
        {
            get { return Time.unscaledTime; }
        }

        [Header("System")]
        public bool enableWarnings = true;

        public TerminalUI terminal;

        [Header("Action Names")]
        public string handlePreviousActionName = "HandlePrevious";

        public string handleNextActionName = "HandleNext";

        public string closeActionName = "Close";

        public string toggleSmallActionName = "ToggleSmall";

        public string toggleFullActionName = "ToggleFull";

        public string completeCommandActionName = "CompleteCommand";

        public string reverseCompleteCommandActionName = "ReverseCompleteCommand";

        public string enterCommandActionName = "EnterCommand";

        public string navigateActionName = "Navigate";

        public string submitActionName = "Submit";

        public string cancelActionName = "Cancel";

        public string nextTabActionName = "NextTab";

        public string previousTabActionName = "PreviousTab";

        public string editValuesActionName = "EditValues";

        protected bool _enabled;

        [SerializeField]
        protected PlayerInput _serializedPlayerInput;

        protected PlayerInput _playerInput;

        [SerializeField]
        [HideInInspector]
        internal string _toggleOverride;

        [SerializeField]
        [HideInInspector]
        internal string _fullOverride;

        private VisualElement _navigationRoot;
        private TerminalGamepadHints _padHints;
        private Vector2 _navigationDirection;
        private float? _nextNavigationRepeat;
        private long _navigationCancellationVersion;
        private bool _navigationNeedsNeutral;

        private static bool IsDirectBinding(InputAction action, KeyControl control)
        {
            int index = action.GetBindingIndexForControl(control);
            return 0 <= index && !action.bindings[index].isPartOfComposite;
        }

        public virtual void OnHandlePrevious(InputValue inputValue)
        {
            HandlePrevious();
        }

        public virtual void OnHandleNext(InputValue inputValue)
        {
            HandleNext();
        }

        public virtual void OnClose(InputValue inputValue)
        {
            Close();
        }

        public virtual void OnToggleSmall(InputValue inputValue)
        {
            InputAction action = FindAction(toggleSmallActionName);
            if (AllowsToggle(action) && !RecordedKeyboard(action) && !UsesPackageShortcut(action, toggleFullActionName))
            {
                ToggleSmall();
            }
        }

        public virtual void OnToggleFull(InputValue inputValue)
        {
            InputAction action = FindAction(toggleFullActionName);
            if (AllowsToggle(action) && !RecordedKeyboard(action))
            {
                ToggleFull();
            }
        }

        public virtual void OnCompleteCommand(InputValue input)
        {
            if (!UsesPackageShortcut(FindAction(completeCommandActionName), reverseCompleteCommandActionName))
            {
                CompleteCommand();
            }
        }

        public virtual void OnReverseCompleteCommand(InputValue input)
        {
            ReverseCompleteCommand();
        }

        public virtual void OnEnterCommand(InputValue inputValue)
        {
            EnterCommand();
        }

        public virtual void OnNavigate(InputValue inputValue)
        {
            if (inputValue == null)
            {
                _navigationDirection = Vector2.zero;
                _nextNavigationRepeat = null;
                return;
            }
            if (PrepareNavigationInput())
            {
                Navigate(inputValue.Get<Vector2>());
            }
        }

        public virtual void OnSubmit(InputValue inputValue)
        {
            Submit(inputValue != null && inputValue.isPressed);
        }

        public virtual void OnCancel(InputValue inputValue)
        {
            Cancel(inputValue != null && inputValue.isPressed);
        }

        public virtual void OnNextTab(InputValue inputValue)
        {
            NextTab();
        }

        public virtual void OnPreviousTab(InputValue inputValue)
        {
            PreviousTab();
        }

        public virtual void OnEditValues(InputValue inputValue)
        {
            EditValues();
        }

        protected virtual void HandlePrevious()
        {
            if (!ShouldHandleMessage(handlePreviousActionName))
            {
                return;
            }
            if (!TryCompletionKey(KeyCode.UpArrow))
            {
                terminal.HandlePrevious();
            }
        }

        protected virtual void HandleNext()
        {
            if (!ShouldHandleMessage(handleNextActionName))
            {
                return;
            }
            if (!TryCompletionKey(KeyCode.DownArrow))
            {
                terminal.HandleNext();
            }
        }

        protected virtual void Close()
        {
            if (!ShouldHandleMessage(closeActionName, allowLogFocus: true))
            {
                return;
            }
            if (!TryCompletionKey(KeyCode.Escape))
            {
                terminal.Close();
            }
        }

        protected virtual void ToggleSmall()
        {
            /*
                The toggle key is reserved: it opens and closes the surface
                (#218), so the typing gate that holds a character binding for
                the focused field does not apply to toggles - only the live
                gate does.
             */
            if (!IsLive())
            {
                return;
            }
            terminal.ToggleSmall();
            UpdatePadHints(toggleSmallActionName);
        }

        protected virtual void ToggleFull()
        {
            if (!IsLive())
            {
                return;
            }
            terminal.ToggleFull();
            UpdatePadHints(toggleFullActionName);
        }

        protected virtual void CompleteCommand()
        {
            if (!ShouldHandleMessage(completeCommandActionName))
            {
                return;
            }
            if (!TryCompletionKey(KeyCode.Tab))
            {
                terminal.CompleteCommand(searchForward: true);
            }
        }

        protected virtual void ReverseCompleteCommand()
        {
            if (!ShouldHandleMessage(reverseCompleteCommandActionName))
            {
                return;
            }
            terminal.CompleteCommand(searchForward: false);
        }

        protected virtual void EnterCommand()
        {
            if (!ShouldHandleMessage(enterCommandActionName))
            {
                return;
            }
            terminal.EnterCommand();
        }

        protected virtual void NextTab()
        {
            if (!ShouldHandleMessage(nextTabActionName, allowLogFocus: true))
            {
                return;
            }
            terminal.NextTab();
            UpdatePadHints(nextTabActionName);
        }

        protected virtual void PreviousTab()
        {
            if (!ShouldHandleMessage(previousTabActionName, allowLogFocus: true))
            {
                return;
            }
            terminal.PreviousTab();
            UpdatePadHints(previousTabActionName);
        }

        protected virtual void EditValues()
        {
            if (!ShouldHandleMessage(editValuesActionName, allowLogFocus: true))
            {
                return;
            }
            terminal.EditActionsValues();
            UpdatePadHints(editValuesActionName);
        }

        protected virtual void Awake()
        {
            _playerInput = _serializedPlayerInput;
            if (_playerInput == null)
            {
                if (!TryGetComponent(out _playerInput) && enableWarnings)
                {
                    Debug.LogWarning("No PlayerInput attached, events may not work (which is the point of this component).", this);
                }
            }

            if (terminal != null)
            {
                return;
            }

            if (!TryGetComponent(out terminal))
            {
                Debug.LogError("Failed to find TerminalUI, Input will not work.", this);
            }
        }

        protected virtual void OnEnable()
        {
            _enabled = true;
            if (_playerInput != null)
            {
                _playerInput.onActionTriggered += HandleActionTriggered;
            }
            PrepareNavigation();
        }

        protected virtual void OnDisable()
        {
            _enabled = false;
            if (_playerInput != null)
            {
                _playerInput.onActionTriggered -= HandleActionTriggered;
            }
            ReleaseNavigation();
        }

        protected virtual void Update()
        {
            if (IsLive())
            {
                ObserveNavigationCancellation();
                CheckRecordedKeys();
            }
            bool ownsNavigation = OwnsNavigation(navigateActionName);
            if (!ownsNavigation)
            {
                _navigationNeedsNeutral = false;
            }
            if (!ShouldHandleMessage(navigateActionName, allowLogFocus: true) || !ownsNavigation || terminal.State is not (TerminalState.OpenSmall or TerminalState.OpenFull))
            {
                _navigationDirection = Vector2.zero;
                _nextNavigationRepeat = null;
                return;
            }

            if (_nextNavigationRepeat is float nextRepeat && nextRepeat <= NavigationTime)
            {
                terminal.Navigate(_navigationDirection);
                _nextNavigationRepeat = NavigationTime + 0.1f;
            }
        }

        protected virtual void LateUpdate()
        {
            PrepareNavigation();
            if (_padHints != null)
            {
                if (terminal != null && terminal.ActiveTab == TerminalTab.Actions && terminal.State is TerminalState.OpenSmall or TerminalState.OpenFull)
                {
                    _padHints.RefreshBindings();
                }
                else
                {
                    _padHints.Hide();
                }
            }
        }

        protected virtual void Navigate(Vector2 value)
        {
            if (!float.IsFinite(value.x) || !float.IsFinite(value.y))
            {
                _navigationDirection = Vector2.zero;
                _nextNavigationRepeat = null;
                return;
            }

            float horizontal = Mathf.Abs(value.x);
            float vertical = Mathf.Abs(value.y);
            Vector2 direction =
                Mathf.Max(horizontal, vertical) < 0.5f ? Vector2.zero
                : vertical < horizontal ? new Vector2(Mathf.Sign(value.x), 0f)
                : new Vector2(0f, Mathf.Sign(value.y));
            if (direction == Vector2.zero)
            {
                _navigationNeedsNeutral = false;
                _navigationDirection = Vector2.zero;
                _nextNavigationRepeat = null;
                return;
            }
            if (_navigationNeedsNeutral || direction == _navigationDirection)
            {
                return;
            }

            _navigationDirection = direction;
            terminal.Navigate(direction);
            UpdatePadHints(navigateActionName);
            _nextNavigationRepeat = NavigationTime + 0.5f;
        }

        protected virtual void Submit(bool pressed)
        {
            if (pressed && ShouldHandleMessage(submitActionName, allowLogFocus: true))
            {
                PrepareNavigation();
                terminal.SubmitNavigation();
                UpdatePadHints(submitActionName);
            }
        }

        protected virtual void Cancel(bool pressed)
        {
            if (pressed && ShouldHandleMessage(cancelActionName, allowLogFocus: true))
            {
                PrepareNavigation();
                terminal.CancelNavigation();
                UpdatePadHints(cancelActionName);
            }
        }

        internal bool OwnsCompletionKey(KeyCode key)
        {
            InputAction action = GetCompletionAction(key, out Key expected);
            if (action == null || !action.enabled)
            {
                return false;
            }

            foreach (InputControl control in action.controls)
            {
                if (control is KeyControl keyboardKey && keyboardKey.keyCode == expected && IsDirectBinding(action, keyboardKey))
                {
                    return true;
                }
            }

            return false;
        }

        /*
            A project may let a shortcut and its plain key fire together.
            The package map puts the modifier immediately before the key.
            Check the resolved controls so rebinding either part still works.
         */
        private bool UsesPackageShortcut(InputAction action, string shortcutName)
        {
            if (action == null || action.actionMap == null || action.actionMap.id != PackageMapId || action.activeControl is not KeyControl key || key.device is not Keyboard)
            {
                return false;
            }

            InputAction shortcut = FindAction(shortcutName);
            if (shortcut == null || !shortcut.enabled || shortcut.actionMap != action.actionMap)
            {
                return false;
            }

            int index = shortcut.GetBindingIndexForControl(key);
            if (index < 1 || !shortcut.bindings[index].isPartOfComposite || !string.Equals(shortcut.bindings[index - 1].name, "modifier", StringComparison.Ordinal))
            {
                return false;
            }

            foreach (InputControl control in shortcut.controls)
            {
                if (control is ButtonControl button && button.isPressed && shortcut.GetBindingIndexForControl(control) == index - 1)
                {
                    return true;
                }
            }
            return false;
        }

        private bool PrepareNavigationInput()
        {
            if (!IsLive())
            {
                _navigationDirection = Vector2.zero;
                _nextNavigationRepeat = null;
                return false;
            }
            PrepareNavigation();
            ObserveNavigationCancellation();
            if (!ShouldHandleMessage(navigateActionName, allowLogFocus: true))
            {
                _navigationDirection = Vector2.zero;
                _nextNavigationRepeat = null;
                if (FindAction(navigateActionName)?.phase == InputActionPhase.Canceled)
                {
                    _navigationNeedsNeutral = false;
                }
                return false;
            }
            return true;
        }

        private void HandleActionTriggered(InputAction.CallbackContext context)
        {
            if (!IsLive() || !(context.performed || (context.canceled && context.action.type == InputActionType.Value)))
            {
                return;
            }
            InputAction action = context.action;
            if (action == FindAction(handlePreviousActionName))
            {
                HandlePrevious();
            }
            else if (action == FindAction(handleNextActionName))
            {
                HandleNext();
            }
            else if (action == FindAction(closeActionName))
            {
                Close();
            }
            else if (action == FindAction(toggleSmallActionName))
            {
                if (AllowsToggle(action) && !RecordedKeyboard(action) && !UsesPackageShortcut(action, toggleFullActionName))
                {
                    ToggleSmall();
                }
            }
            else if (action == FindAction(toggleFullActionName))
            {
                if (AllowsToggle(action) && !RecordedKeyboard(action))
                {
                    ToggleFull();
                }
            }
            else if (action == FindAction(completeCommandActionName))
            {
                if (!UsesPackageShortcut(action, reverseCompleteCommandActionName))
                {
                    CompleteCommand();
                }
            }
            else if (action == FindAction(reverseCompleteCommandActionName))
            {
                ReverseCompleteCommand();
            }
            else if (action == FindAction(enterCommandActionName))
            {
                EnterCommand();
            }
            else if (action == FindAction(navigateActionName))
            {
                if (PrepareNavigationInput())
                {
                    Navigate(context.ReadValue<Vector2>());
                }
            }
            else if (action == FindAction(submitActionName))
            {
                Submit(InputSystem.settings.defaultButtonPressPoint <= context.ReadValue<float>());
            }
            else if (action == FindAction(cancelActionName))
            {
                Cancel(InputSystem.settings.defaultButtonPressPoint <= context.ReadValue<float>());
            }
            else if (action == FindAction(nextTabActionName))
            {
                NextTab();
            }
            else if (action == FindAction(previousTabActionName))
            {
                PreviousTab();
            }
            else if (action == FindAction(editValuesActionName))
            {
                EditValues();
            }
        }

        private void PrepareNavigation()
        {
            VisualElement documentRoot = terminal == null || terminal._uiDocument == null ? null : terminal._uiDocument.rootVisualElement;
            if (documentRoot != null && _navigationRoot != null && _navigationRoot.parent == documentRoot)
            {
                return;
            }

            ReleaseNavigation();
            _navigationRoot = documentRoot?.Q<VisualElement>("TerminalRoot");
            _navigationRoot?.RegisterCallback<NavigationMoveEvent>(HandleNativeMove, TrickleDown.TrickleDown);
            _navigationRoot?.RegisterCallback<NavigationSubmitEvent>(HandleNativeSubmit, TrickleDown.TrickleDown);
            _navigationRoot?.RegisterCallback<NavigationCancelEvent>(HandleNativeCancel, TrickleDown.TrickleDown);
        }

        private void UpdatePadHints(string actionName)
        {
            if (
                terminal.ActiveTab != TerminalTab.Actions
                || terminal.State is not (TerminalState.OpenSmall or TerminalState.OpenFull)
                || !TryGetDrivingControl(actionName, out InputControl control)
                || control?.device is not Gamepad pad
            )
            {
                _padHints?.Hide();
                return;
            }
            PrepareNavigation();
            if (_padHints == null)
            {
                if (_navigationRoot == null || terminal.CreateActionPadHints() is not VisualElement row)
                {
                    return;
                }
                _padHints = new TerminalGamepadHints(_navigationRoot, row);
            }
            _padHints.Show(
                pad,
                FindAction(submitActionName),
                FindAction(cancelActionName),
                FindAction(editValuesActionName),
                FindAction(previousTabActionName),
                FindAction(nextTabActionName),
                FindAction(toggleSmallActionName)
            );
        }

        private void ReleaseNavigation()
        {
            _padHints?.Dispose();
            _padHints = null;
            _navigationRoot?.UnregisterCallback<NavigationMoveEvent>(HandleNativeMove, TrickleDown.TrickleDown);
            _navigationRoot?.UnregisterCallback<NavigationSubmitEvent>(HandleNativeSubmit, TrickleDown.TrickleDown);
            _navigationRoot?.UnregisterCallback<NavigationCancelEvent>(HandleNativeCancel, TrickleDown.TrickleDown);
            _navigationRoot = null;
            _navigationDirection = Vector2.zero;
            _nextNavigationRepeat = null;
            _navigationCancellationVersion = terminal == null ? 0 : terminal.NavigationCancellationVersion;
            _navigationNeedsNeutral = false;
        }

        private void ObserveNavigationCancellation()
        {
            long version = terminal.NavigationCancellationVersion;
            if (_navigationCancellationVersion == version)
            {
                return;
            }

            _navigationCancellationVersion = version;
            _navigationNeedsNeutral |= _navigationDirection != Vector2.zero;
            _navigationDirection = Vector2.zero;
            _nextNavigationRepeat = null;
        }

        private bool TryCompletionKey(KeyCode key)
        {
            InputAction action = GetCompletionAction(key, out Key expected);
            return terminal.InputOwnsFocus
                && action?.activeControl is KeyControl keyboardKey
                && keyboardKey.keyCode == expected
                && keyboardKey.device is Keyboard keyboard
                && !keyboard.shiftKey.isPressed
                && !keyboard.ctrlKey.isPressed
                && !keyboard.altKey.isPressed
                && !keyboard.leftMetaKey.isPressed
                && !keyboard.rightMetaKey.isPressed
                && IsDirectBinding(action, keyboardKey)
                && terminal.TryCompletionKey(key);
        }

        private InputAction GetCompletionAction(KeyCode key, out Key expected)
        {
            (string name, Key boundKey) = key switch
            {
                KeyCode.UpArrow => (handlePreviousActionName, Key.UpArrow),
                KeyCode.DownArrow => (handleNextActionName, Key.DownArrow),
                KeyCode.Tab => (completeCommandActionName, Key.Tab),
                KeyCode.Escape => (closeActionName, Key.Escape),
                _ => (null, Key.None),
            };
            expected = boundKey;
            return FindAction(name);
        }

        private bool OwnsNavigation(string actionName)
        {
            InputAction action = FindAction(actionName);
            return action != null && action.enabled && 0 < action.bindings.Count;
        }

        private void HandleNativeMove(NavigationMoveEvent evt)
        {
            SuppressOwnedNavigation(evt, navigateActionName);
        }

        private void HandleNativeSubmit(NavigationSubmitEvent evt)
        {
            SuppressOwnedNavigation(evt, submitActionName);
        }

        private void HandleNativeCancel(NavigationCancelEvent evt)
        {
            SuppressOwnedNavigation(evt, cancelActionName);
        }

        // The configured controller owns this route, including native default bindings.
        private void SuppressOwnedNavigation(EventBase evt, string actionName)
        {
            if (IsLive() && !terminal.IsExplicitNavigationEvent(evt) && OwnsNavigation(actionName))
            {
                evt.StopImmediatePropagation();
                KeyEvents.Consume(_navigationRoot, evt);
            }
        }

        /*
            The shared gate for every message. A disabled component and a
            missing terminal drop the message. A key that types text is left
            to the console field holding focus, exactly as a polled hotkey is
            (see InputHelpers.ProducesTypedText): the character is not
            consumed, so the field keeps it, and the action runs the next time
            it fires with no field focused.

            The serialized action identifier resolves the same action used
            by callback routing and native navigation ownership. Unresolved
            hand-sent messages retain their existing behavior.

            The two toggle messages do not pass through here: their handlers
            answer only <see cref="IsLive"/>, because the stroke that opens a
            surface must be the stroke that closes it (#218).
         */
        private bool ShouldHandleMessage(string actionName, bool allowLogFocus = false)
        {
            if (!IsLive() || (!allowLogFocus && terminal.LogOwnsFocus))
            {
                return false;
            }

            if (!TextInputOwnsFocus)
            {
                return true;
            }

            if (!TryGetDrivingControl(actionName, out InputControl drivingControl) || !InputHelpers.ControlProducesTypedText(drivingControl))
            {
                return true;
            }

            return false;
        }

        private bool HasRecordedKeys()
        {
            return !string.IsNullOrEmpty(_toggleOverride) || !string.IsNullOrEmpty(_fullOverride);
        }

        private bool AllowsToggle(InputAction action)
        {
            OpenGestures device = action?.activeControl?.device switch
            {
                Gamepad => OpenGestures.Gamepad,
                Touchscreen => OpenGestures.Touch,
                _ => OpenGestures.Keys,
            };
            return terminal != null && (terminal.State != TerminalState.Closed || TerminalBuildProfile.Current.OpenGestures.HasFlagNoAlloc(device));
        }

        private bool RecordedKeyboard(InputAction action)
        {
            return HasRecordedKeys() && action != null && action.actionMap != null && action.actionMap.id == PackageMapId && action.activeControl is KeyControl;
        }

        /*
            Each terminal can use different shortcuts. Leave the shared action asset
            and the View + Menu gamepad chord intact, even for the first PlayerInput
            in a scene, which can hold the asset itself instead of a private copy.
         */
        private void CheckRecordedKeys()
        {
            if (!HasRecordedKeys() || !AllowsToggle(null) || _playerInput == null || !_playerInput.inputIsActive)
            {
                return;
            }
            InputActionMap map = _playerInput.currentActionMap;
            Keyboard keyboard = Keyboard.current;
            if (map == null || map.id != PackageMapId || !map.enabled || keyboard == null)
            {
                return;
            }
            bool paired = false;
            foreach (InputDevice device in _playerInput.devices)
            {
                if (ReferenceEquals(keyboard, device))
                {
                    paired = true;
                    break;
                }
            }
            if (!paired)
            {
                return;
            }
            string full = string.IsNullOrEmpty(_fullOverride) ? "shift+`" : _fullOverride;
            string small = string.IsNullOrEmpty(_toggleOverride) ? "`" : _toggleOverride;
            if (InputHelpers.IsRecordedKeyPressed(full, keyboard) && IsRecordedActionEnabled(map, toggleFullActionName))
            {
                ToggleFull();
            }
            else if (InputHelpers.IsRecordedKeyPressed(small, keyboard) && IsRecordedActionEnabled(map, toggleSmallActionName))
            {
                ToggleSmall();
            }
        }

        private bool IsRecordedActionEnabled(InputActionMap map, string actionName)
        {
            InputAction action = FindAction(actionName);
            return action != null && action.actionMap == map && action.enabled;
        }

        private bool IsLive()
        {
            return _enabled && terminal != null;
        }

        /*
            The control that performed the action behind a message. The
            current action map is asked first: the same action name can exist
            in two maps, only one of which is enabled, and an action that
            never ran has no active control - so the wrong map would answer
            "no control" and the rule would not apply. The asset is the
            fallback for an action the map does not carry, and a name that
            resolves to nothing leaves the message to run as it always has.
         */
        private bool TryGetDrivingControl(string actionName, out InputControl control)
        {
            InputAction action = FindAction(actionName);
            control = action == null ? null : action.activeControl;
            return action != null;
        }

        private InputAction FindAction(string actionName)
        {
            if (_playerInput == null || string.IsNullOrWhiteSpace(actionName))
            {
                return null;
            }

            int separator = actionName.IndexOf("/", StringComparison.Ordinal);
            if (separator == 0 || separator == actionName.Length - 1)
            {
                return null;
            }

            InputActionMap currentMap = _playerInput.currentActionMap;
            InputAction action = currentMap == null ? null : currentMap.FindAction(actionName);
            if (action != null)
            {
                return action;
            }

            InputActionAsset actions = _playerInput.actions;
            return actions == null ? null : actions.FindAction(actionName);
        }
    }
#endif
}
