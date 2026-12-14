namespace WallstopStudios.DxCommandTerminal.Input
{
    using UnityEngine;

    /// <summary>Tracks a single chord across frames, independent of touch slot order and game time.</summary>
    internal sealed class ThreeFingerTap
    {
        private const double MaximumDuration = 0.35;
        private const float MaximumTravel = 24f;
        private readonly int[] _ids = new int[3];
        private readonly Vector2[] _origins = new Vector2[3];
        private int _count;
        private int _active;
        private int _seen;
        private int _held;
        private bool _cancelled;
        private bool _overlapped;
        private double _start;
        private bool _tracking;

        internal void Cancel()
        {
            _cancelled = true;
        }

        internal void Read(int id, Vector2 position, bool began, bool ended)
        {
            int index = 0;
            while (index < _count && _ids[index] != id)
            {
                ++index;
            }

            if (index == _count)
            {
                if (!began || index == _ids.Length || _active != (1 << _count) - 1)
                {
                    Cancel();
                    return;
                }
                _ids[index] = id;
                _origins[index] = position;
                ++_count;
                _active |= 1 << index;
            }
            else if (began)
            {
                Cancel();
            }

            int bit = 1 << index;
            if ((_active & bit) == 0 || (_seen & bit) != 0 || MaximumTravel * MaximumTravel < (position - _origins[index]).sqrMagnitude)
            {
                Cancel();
            }
            _seen |= bit;
            if (!ended)
            {
                _held |= bit;
            }
        }

        internal bool FinishFrame(double now)
        {
            if (!_tracking)
            {
                _tracking = true;
                _start = now;
            }
            // Evaluate a whole frame so a lift and a new contact cannot form a chord in either slot order.
            if (_count == _ids.Length && _held == _active)
            {
                _overlapped = true;
            }
            if (_active != _seen || MaximumDuration < now - _start || (!_overlapped && _held != _seen))
            {
                Cancel();
            }

            bool released = _held == 0;
            bool tapped = released && !_cancelled && _overlapped;
            _active = _held;
            _seen = 0;
            _held = 0;
            if (released)
            {
                _count = 0;
                _tracking = false;
                _cancelled = false;
                _overlapped = false;
            }
            return tapped;
        }
    }
}
