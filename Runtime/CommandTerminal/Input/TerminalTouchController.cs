namespace WallstopStudios.DxCommandTerminal.Input
{
    using System;
    using UnityEngine;
#if ENABLE_INPUT_SYSTEM
    using EnhancedTouchSupport = UnityEngine.InputSystem.EnhancedTouch.EnhancedTouchSupport;
    using EnhancedPhase = UnityEngine.InputSystem.TouchPhase;
    using EnhancedTouch = UnityEngine.InputSystem.EnhancedTouch.Touch;
#endif

    /// <summary>Reads one touch backend and balances its subscription on disable.</summary>
    internal sealed class TerminalTouchController : IDisposable
    {
        private readonly ThreeFingerTap _tap = new();
        private readonly InputMode _mode;
        private bool _disposed;

        internal TerminalTouchController(InputMode mode)
        {
            _mode = InputHelpers.ResolveInputMode(mode);
#if ENABLE_INPUT_SYSTEM
            if (_mode == InputMode.NewInputSystem)
            {
                EnhancedTouchSupport.Enable();
            }
#endif
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
#if ENABLE_INPUT_SYSTEM
            if (_mode == InputMode.NewInputSystem)
            {
                EnhancedTouchSupport.Disable();
            }
#endif
        }

        internal bool Tapped()
        {
            if (_disposed)
            {
                return false;
            }
#if ENABLE_INPUT_SYSTEM
            if (_mode == InputMode.NewInputSystem)
            {
                foreach (EnhancedTouch touch in EnhancedTouch.activeTouches)
                {
                    EnhancedPhase phase = touch.phase;
                    if (phase == EnhancedPhase.Canceled)
                    {
                        _tap.Cancel();
                    }
                    _tap.Read(touch.touchId, touch.screenPosition, phase == EnhancedPhase.Began, phase is EnhancedPhase.Ended or EnhancedPhase.Canceled);
                }
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            if (_mode == InputMode.LegacyInputSystem)
            {
                int count = UnityEngine.Input.touchCount;
                for (int index = 0; index < count; ++index)
                {
                    Touch touch = UnityEngine.Input.GetTouch(index);
                    TouchPhase phase = touch.phase;
                    if (phase == TouchPhase.Canceled)
                    {
                        _tap.Cancel();
                    }
                    _tap.Read(touch.fingerId, touch.position, phase == TouchPhase.Began, phase is TouchPhase.Ended or TouchPhase.Canceled);
                }
            }
#endif
            return _tap.FinishFrame(Time.unscaledTimeAsDouble);
        }
    }
}
