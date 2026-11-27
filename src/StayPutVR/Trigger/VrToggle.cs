using System;

namespace StayPutVR.Trigger
{
    /// <summary>
    /// Arming and disarming in the headset: <b>both thumbsticks clicked in at once</b>. A quarter
    /// of a second disarms, a second and a half arms; the gesture then latches until both sticks
    /// are let go, so holding on past the disarm cannot walk straight back into arming. The quick
    /// version is the one that gets you out. There are no keyboard keys.
    ///
    /// What the game does with a single stick click (its input table in resources.assets, the
    /// "Controls A/B" schemes): the movement stick's click is Sprint (action 7); the other stick's
    /// click is bound to action 46, which is not in the shipped action table (ids 0 to 36), so
    /// nothing named. Holding both for the gesture can therefore start a sprint, which is harmless.
    ///
    /// Feedback, through the game's own SteamVR haptic action on both controllers: arming is three
    /// short strong pulses, disarming one longer soft one.
    /// </summary>
    public static class VrToggle
    {
        private const float DisarmHoldSeconds = 0.25f;
        private const float ArmHoldSeconds = 1.5f;

        private static bool _lastBoth, _fired;
        private static double _bothSince = -1;
        private static int _failures;
        private static bool _warned;

        // A pattern of pulses, played from Tick: (start time, seconds, amplitude).
        private static readonly double[] PatternAt = new double[3];
        private static readonly float[] PatternLen = new float[3], PatternAmp = new float[3];
        private static int _patternCount, _patternNext;

        public static void Tick(double now)
        {
            PlayPattern(now);
            try
            {
                var both = OpenVrInput.BothPressed(out _);
                if (!both)
                {
                    _bothSince = -1;
                    _fired = false;
                    _lastBoth = false;
                    return;
                }
                if (!_lastBoth) { _bothSince = now; _fired = false; }
                _lastBoth = true;
                if (_fired || _bothSince < 0) return;
                var held = now - _bothSince;
                if (ShockPolicy.Armed)
                {
                    if (held >= DisarmHoldSeconds) { _fired = true; ShockPolicy.SetArmed(false, "both sticks clicked", true); Disarmed(now); }
                }
                else if (held >= ArmHoldSeconds) { _fired = true; ShockPolicy.SetArmed(true, "both sticks held in", true); Armed(now); }
            }
            catch (Exception e)
            {
                _failures++;
                if (!_warned) { _warned = true; ShockLog.Headline($"Stick clicks not readable ({e.GetType().Name}: {e.Message}). Arm and disarm with `armed` in settings.txt."); }
            }
        }

        private static void Armed(double now)
        {
            _patternCount = 3; _patternNext = 0;
            for (var i = 0; i < 3; i++) { PatternAt[i] = now + i * 0.2; PatternLen[i] = 0.08f; PatternAmp[i] = 1f; }
        }

        private static void Disarmed(double now)
        {
            _patternCount = 1; _patternNext = 0;
            PatternAt[0] = now; PatternLen[0] = 0.45f; PatternAmp[0] = 0.45f;
        }

        private static void PlayPattern(double now)
        {
            while (_patternNext < _patternCount && now >= PatternAt[_patternNext])
            {
                try { OpenVrInput.Pulse(PatternLen[_patternNext], 160f, PatternAmp[_patternNext]); } catch { }
                _patternNext++;
            }
        }
    }
}
