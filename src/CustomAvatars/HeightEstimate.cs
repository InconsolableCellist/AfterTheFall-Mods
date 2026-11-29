using System;
using System.Collections.Generic;

namespace CustomAvatars
{
    /// <summary>
    /// Your standing head height above the floor, for the first-person avatar's size when the
    /// game gives no body scale. Pure (no Unity), so src/MathTest runs it.
    ///
    /// 0.9.2 kept the highest height held for 2 s and never let it come down: at one mission start
    /// the camera was 2.0 m above the floor for the first seconds after spawn (the player stands
    /// 1.64 m), that peak latched, and the avatar was 14 % too big until the game was restarted.
    /// Now a sample counts only after the first 3 s since a reset, while the head is not moving
    /// up or down faster than 0.3 m/s and the floor readings agree; the value is the 80th
    /// percentile of the last 20 s of such samples after dropping those more than 0.15 m from
    /// their median, so it follows the player both ways and a few seconds of something else
    /// cannot hold it. It is reset at every scene, rebuild, F2 and F3, and starts over after a
    /// jump of more than 0.25 m between two frames.
    /// </summary>
    public sealed class HeightEstimate
    {
        public const float SettleSeconds = 3f, WindowSeconds = 20f, SampleInterval = 0.1f, MaxSpeed = 0.3f, Outlier = 0.15f;
        public const int MinSamples = 15;
        public const float Jump = 0.25f;
        public int Jumps { get; private set; }

        private readonly List<(float t, float h)> _samples = new List<(float, float)>();
        private readonly List<float> _sorted = new List<float>();
        private float _resetAt = float.NegativeInfinity, _lastSample = float.NegativeInfinity;
        private float _prevT = float.NaN, _prevH = float.NaN;
        public float Value { get; private set; } = float.NaN;
        public int Count => _samples.Count;
        public string LastReason { get; private set; } = "no sample yet";

        public void Reset(float now)
        {
            _samples.Clear();
            _resetAt = now;
            _lastSample = float.NegativeInfinity;
            _prevT = _prevH = float.NaN;
            Value = float.NaN;
            LastReason = "reset";
        }

        /// <summary>One frame's head height above the floor; <paramref name="floorAgreed"/> when the floor readings agree.</summary>
        public void Add(float now, float height, bool floorAgreed)
        {
            var speed = float.IsNaN(_prevT) || now <= _prevT ? 0f : MathF.Abs(height - _prevH) / (now - _prevT);
            // A jump of more than 0.25 m between two frames (a spawn, a teleport, the play space
            // settling) makes every earlier sample meaningless: start over, settling again.
            if (!float.IsNaN(_prevH) && MathF.Abs(height - _prevH) > Jump)
            {
                _samples.Clear();
                _resetAt = now;
                Value = float.NaN;
                Jumps++;
            }
            _prevT = now; _prevH = height;
            if (now - _resetAt < SettleSeconds) { LastReason = "settling after a reset"; return; }
            if (!floorAgreed) { LastReason = "the floor readings disagree"; return; }
            if (float.IsNaN(height) || height < 0.8f || height > 2.4f) { LastReason = "outside 0.8 to 2.4 m"; return; }
            if (speed > MaxSpeed) { LastReason = "the head is moving up or down"; return; }
            if (now - _lastSample < SampleInterval) return;
            _lastSample = now;
            _samples.Add((now, height));
            while (_samples.Count > 0 && now - _samples[0].t > WindowSeconds) _samples.RemoveAt(0);
            LastReason = "standing";
            Value = Compute();
        }

        private float Compute()
        {
            if (_samples.Count < MinSamples) return float.NaN;
            _sorted.Clear();
            for (var i = 0; i < _samples.Count; i++) _sorted.Add(_samples[i].h);
            _sorted.Sort();
            var median = _sorted[_sorted.Count / 2];
            var kept = 0;
            for (var i = 0; i < _sorted.Count; i++) if (MathF.Abs(_sorted[i] - median) <= Outlier) _sorted[kept++] = _sorted[i];
            if (kept == 0) return median;
            var idx = (int)MathF.Floor(0.8f * (kept - 1));
            return _sorted[idx];
        }
    }
}
