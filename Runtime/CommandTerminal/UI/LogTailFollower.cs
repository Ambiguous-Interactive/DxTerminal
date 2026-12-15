namespace WallstopStudios.DxCommandTerminal.UI
{
    /*
        Whether the log view follows its own tail: new output scrolls into
        view until the developer scrolls away, and follows again when they
        scroll back to the end.

        The trigger is "the buffer gained an entry", never "the view has more
        children". A ring buffer holds its count once full, so a child-count
        trigger stops following exactly when a session starts logging
        continuously, which is the normal case in Play Mode.

        `Detached` is false on a default instance, so a terminal that has not
        observed a scroll yet follows its output.
     */
    internal struct LogTailFollower
    {
        /*
            Slack between the scroller's value and its high value that still
            reads as the end. Both are floats read out of float layout, and a
            scripted scroll can land a fraction under the extent, so an exact
            comparison would detach the tail for no reason a developer could
            see. A wheel notch is several points, so this is far below any
            scroll they make.
         */
        public const float EndTolerance = 0.5f;
        public const int RestoreFrameBudget = 8;

        public bool Detached { get; private set; }

        public bool AwaitingRow
        {
            get { return 0 < _rowPasses; }
        }

        private float? _pinned;
        private bool _scrollRequested;
        private int _rowPasses;
        private float _savedOffset;
        private int _restorePasses;
        private int _stablePasses;

        public void ReplaceView(float value, float highValue)
        {
            _rowPasses = 0;
            if (0 < _restorePasses)
            {
                // An intermediate view can still report zero while the next document loads.
                _stablePasses = 0;
                _restorePasses = RestoreFrameBudget;
                return;
            }
            // Read a scroll that arrived on the same frame as the new line.
            Observe(value, highValue, false);
            _pinned = null;
            _savedOffset = value;
            _stablePasses = 0;
            _restorePasses = Detached ? RestoreFrameBudget : 0;
        }

        public bool TryRestoreOffset(float value, float highValue, out float offset)
        {
            offset = _savedOffset;
            if (_restorePasses == 0)
            {
                return false;
            }

            // The new scroller can report an empty or partial range until layout.
            --_restorePasses;
            if (highValue <= offset + EndTolerance)
            {
                _stablePasses = 0;
                return _restorePasses == 0 && 0f < highValue;
            }

            // Focusing a clipped row can reset the offset after the first write.
            if (EndTolerance < System.Math.Abs(value - offset))
            {
                _stablePasses = 0;
                return true;
            }

            if (2 <= ++_stablePasses)
            {
                _restorePasses = 0;
            }
            return false;
        }

        /*
            A developer's scroll, or a request to pin the view to the end.
            `value` and `highValue` are the scroller's, read once by the
            caller; `newLogs` says the buffer gained an entry since the last
            observation.
         */
        public bool Observe(float value, float highValue, bool newLogs, bool rowReady = true, bool resized = false)
        {
            if (0 < _restorePasses)
            {
                return false;
            }

            // A layout pass can clamp a pin before the viewport and the range agree.
            bool layoutMovedPin = resized && !_scrollRequested;
            _scrollRequested = false;

            /*
                The dynamic list can reset a pending scroll to the old offset
                during its first layout. The last row must bind as well as
                reach the end. A wheel, drag or key cancels the request.
             */
            if (AwaitingRow)
            {
                --_rowPasses;
                if (0f < highValue && (!rowReady || value < highValue - EndTolerance))
                {
                    if (AwaitingRow)
                    {
                        return true;
                    }

                    // If every write was clamped, do not start a new request on every idle frame.
                    if (value < highValue - EndTolerance)
                    {
                        Detach(value, highValue);
                        return false;
                    }
                }

                _rowPasses = 0;
            }

            if (highValue - EndTolerance <= value)
            {
                /*
                    At the end, or nothing to scroll: following, and the pin
                    describes this position. Refreshing it here is what keeps
                    a pin from outliving the extent it was taken at - a
                    cleared log clamps the scroller to an empty view, and the
                    old pin would then read the refilled view as a
                    developer's scroll and detach the tail for good.
                 */
                Detached = false;
                _pinned = value;
            }
            else if (!layoutMovedPin && _pinned.HasValue && value < _pinned.GetValueOrDefault())
            {
                /* Moved up from a pin this terminal made: the developer scrolled. */
                Detached = true;
            }

            /*
                A pin whose content has since grown is re-pinned. The layout
                pass that grows the extent runs after the write, so without
                this the view would rest a line short of the new end until
                the next log arrived - and, with the pin still equal to the
                value, nothing would read as a developer scroll either.
             */
            return !Detached && 0f < highValue && (newLogs || value < highValue);
        }

        /*
            Records the value a pin landed on. The write is clamped to the
            extent the scroller holds now, and that clamped number is what
            separates a developer's scroll from the layout pass that follows.
         */
        public void Pin(float value, bool awaitingRow = false)
        {
            if (awaitingRow && !AwaitingRow)
            {
                _rowPasses = RestoreFrameBudget;
            }

            _restorePasses = 0;
            _pinned = value;
        }

        public void CancelRowRequest()
        {
            _scrollRequested = true;
            _rowPasses = 0;
            _restorePasses = 0;
        }

        /*
            Follow the tail again from a position the developer did not pick:
            a command they just ran, whose output they asked for, or a log
            view rebuilt from nothing. The pin goes with the detach, or the
            view still parked where it was would read as their scroll on the
            next pass.
         */
        public void Attach()
        {
            _scrollRequested = false;
            _rowPasses = 0;
            _restorePasses = 0;
            Detached = false;
            _pinned = null;
        }

        /*
            A scroll the developer made, from the terminal that placed it. This
            is the one move `Observe` cannot infer on its own, and the reason
            is the window above: `Attach` clears the pin, and a developer who
            pages back before the terminal's next pin has landed has no pin to
            be "below". The caller is the only thing that knows this was a
            scroll, so it says so.

            The position and the extent are read back so the end rule stays
            here, where the tolerance lives, rather than being restated at
            every call site. A scroll that lands on the end is not a scroll
            away from it: the developer paged down to the bottom and wants to
            follow, and recording a detach there would freeze the view a line
            short of an end that is still growing - the last press of a
            catch-up sweep is exactly the press that did it.

            Replace the old pin with the end the reader reached. The old pin
            can describe a taller log. Remember this position so the next
            refresh can recognize a wheel scroll that follows End.
         */
        public void Detach(float value, float highValue)
        {
            if (highValue - EndTolerance <= value)
            {
                Attach();
                _pinned = value;
                return;
            }

            _rowPasses = 0;
            _restorePasses = 0;
            Detached = true;
        }
    }
}
