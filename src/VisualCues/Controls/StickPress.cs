using System;

namespace VisualCues.Controls
{
    /// <summary>
    /// The call gesture, from the stick clicks <see cref="OpenVrInput"/> reads. As in the DoE
    /// mod the default is a double click (two clicks within <c>call_double_click_seconds</c>),
    /// so the game's own single click keeps working; <c>call_press</c> switches to a single click
    /// or a hold.
    ///
    /// What a stick click does in After the Fall: the movement stick's click is sprint (the
    /// game's <c>ToggleSprint</c> mode toggles it, and StayPutVR's README notes the same), and
    /// sliding hangs off sprinting. A double click there would start and stop a sprint, so the
    /// default stick is the right one (the turning stick), whose click the game does not use
    /// for anything we found. <c>call_stick = left</c> or <c>either</c> is there for left-handed
    /// players who swapped the sticks.
    ///
    /// StayPutVR arms and disarms with both sticks clicked in together, so a click that comes
    /// while the other stick is also held in is not counted here at all.
    /// </summary>
    public static class StickPress
    {
        /// <summary>"left" or "right".</summary>
        public static event Action<string> Pressed;

        private static bool _lastL, _lastR, _firedL, _firedR, _readyLogged;
        private static float _sinceL = -1f, _sinceR = -1f;
        private static float _prevClickL = -100f, _prevClickR = -100f;

        public static void Tick()
        {
            if (!OpenVrInput.Read(out var l, out var r)) return;
            if (!_readyLogged) { _readyLogged = true; CueLog.Line($"call gesture: stick {Settings.CallStick}, {Settings.CallPress} press"); }

            var which = (Settings.CallStick ?? "right").Trim().ToLowerInvariant();
            var mode = (Settings.CallPress ?? "double").Trim().ToLowerInvariant();
            if (which == "left" || which == "either") Edge("left", l, r, ref _lastL, ref _sinceL, ref _firedL, ref _prevClickL, mode);
            if (which == "right" || which == "either") Edge("right", r, l, ref _lastR, ref _sinceR, ref _firedR, ref _prevClickR, mode);
            _lastL = l; _lastR = r;
        }

        private static void Edge(string name, bool down, bool otherDown, ref bool last, ref float since, ref bool fired, ref float prevClick, string mode)
        {
            var now = Clock.Now;
            if (!down) { since = -1f; fired = false; return; }
            var edge = !last;
            if (edge) since = now;
            if (otherDown)
            {
                // Both sticks in: StayPutVR's gesture, not ours. Forget any half-made double click.
                prevClick = -100f;
                fired = true;
                return;
            }
            if (fired) return;
            switch (mode)
            {
                case "single":
                    if (edge) { fired = true; Fire(name); }
                    break;
                case "hold":
                    if (since >= 0f && now - since >= Settings.CallHoldSeconds) { fired = true; Fire(name); }
                    break;
                default: // double
                    if (!edge) break;
                    if (now - prevClick <= Settings.CallDoubleClickSeconds)
                    {
                        prevClick = -100f;
                        fired = true;
                        Fire(name);
                    }
                    else prevClick = now;
                    break;
            }
        }

        private static void Fire(string name)
        {
            try { Pressed?.Invoke(name); }
            catch (Exception e) { CueLog.Headline($"The call gesture's handler threw {e.GetType().Name}: {e.Message}"); }
        }
    }
}
