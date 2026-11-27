namespace StayPutVR.Bite
{
    /// <summary>
    /// Turns a stream of jaw-open values into discrete bites. Ported from the Dungeons of Eternity
    /// mod's JawWatch with the same thresholds, made pure (the time is passed in) so the tests run it.
    ///
    /// A bite is a chomp: the mouth opens past <see cref="Open"/>, stays open between
    /// <see cref="MinOpenSeconds"/> and <see cref="MaxOpenSeconds"/>, then shuts to
    /// <see cref="Shut"/> within <see cref="SnapSeconds"/> of starting to close. Talking never
    /// crosses the open threshold for long, a yawn stays open too long, a laugh drifts shut instead
    /// of snapping. Reported once, on the closing edge, so a bite lands when the teeth meet.
    /// </summary>
    public sealed class ChompDetector
    {
        public const float Open = 0.55f;
        public const float Shut = 0.15f;
        public const float MinOpenSeconds = 0.08f;
        public const float MaxOpenSeconds = 1.2f;
        public const float SnapSeconds = 0.2f;
        public const float GapSeconds = 0.6f;

        private enum Phase { Shut, Open, Closing }

        private Phase _phase = Phase.Shut;
        private double _openedAt, _fellAt, _lastChomp = -1e9;
        private float _peak;

        public int Chomps { get; private set; }
        public float Last { get; private set; }
        public string PhaseName => _phase.ToString().ToLowerInvariant();
        /// <summary>Hold, snap and peak of the last chomp, for the log.</summary>
        public double LastHeld { get; private set; }
        public double LastSnap { get; private set; }
        public float LastPeak { get; private set; }

        /// <summary>No jaw value this frame (tracking lost): the gesture starts over.</summary>
        public void Lost() { _phase = Phase.Shut; Last = 0f; }

        /// <summary>One frame's jaw value. True on the frame a chomp completes.</summary>
        public bool Feed(double now, float value)
        {
            Last = value;
            switch (_phase)
            {
                case Phase.Shut:
                    if (value >= Open) { _phase = Phase.Open; _openedAt = now; _peak = value; }
                    break;
                case Phase.Open:
                    if (value > _peak) _peak = value;
                    if (now - _openedAt > MaxOpenSeconds) _phase = Phase.Shut;
                    else if (value < Open) { _phase = Phase.Closing; _fellAt = now; }
                    break;
                case Phase.Closing:
                    if (value >= Open) { _phase = Phase.Open; _openedAt = now; _peak = value; }
                    else if (value <= Shut)
                    {
                        var held = _fellAt - _openedAt;
                        var snap = now - _fellAt;
                        _phase = Phase.Shut;
                        if (held >= MinOpenSeconds && snap <= SnapSeconds && now - _lastChomp >= GapSeconds)
                        {
                            _lastChomp = now;
                            Chomps++;
                            LastHeld = held; LastSnap = snap; LastPeak = _peak;
                            return true;
                        }
                    }
                    else if (now - _fellAt > SnapSeconds) _phase = Phase.Shut;
                    break;
            }
            return false;
        }
    }
}
