using System.Collections.Generic;

namespace StayPutVR.Trigger
{
    /// <summary>
    /// Every rule between "something happened to you" and "a datagram may go out", without the
    /// game, the socket or Unity, so the tests run it. <see cref="ShockPolicy"/> feeds it and sends.
    ///
    /// Shocks (hits and bites) share one cooldown and one per-minute ceiling. The arm switch is
    /// checked first, so nothing can talk a disarmed link into firing. The hit that downs you is
    /// the one hit allowed past the cooldown and the ceiling; hits after it, while you are down,
    /// are held until you are up again (one shock per down). Bites have their own ceiling on top.
    ///
    /// Heal vibrations have their own, lighter rule: armed, not while down, at least
    /// <see cref="VibrateGapSeconds"/> apart. They never touch the shock cooldown or ceiling.
    /// </summary>
    public sealed class PolicyCore
    {
        public struct Verdict
        {
            public bool Fire;
            public float Magnitude;
            /// <summary>Why not, when <see cref="Fire"/> is false.</summary>
            public string Hold;
            /// <summary>This hit downed you.</summary>
            public bool Lethal;
            /// <summary>Lethal and inside the cooldown or over the ceiling, so it went past them.</summary>
            public bool PastLimits;
        }

        public const float FallSeverityFloor = 0.5f;
        public const int BiteMaxPerMinute = 6;
        public const float VibrateGapSeconds = 1f;
        /// <summary>After a downing hit, you count as down for at least this long even when the game's down flag is not set.</summary>
        public const float DownHoldSeconds = 5f;

        public bool Armed;
        public float CooldownSeconds = 2f;
        /// <summary>0 = no ceiling.</summary>
        public int MaxPerMinute = 15;
        public float SeverityCurve = 0.5f;

        private double _lastShock = -1e9, _lastVibrate = -1e9;
        private readonly List<double> _shocks = new List<double>();
        private readonly List<double> _bites = new List<double>();
        private bool _down;
        private double _downAt = -1e9;

        public bool Down => _down;
        public double LastShockAt => _lastShock;

        /// <summary>
        /// One hit on you. <paramref name="fraction"/> is the share of max health it took,
        /// <paramref name="remaining"/> the share left after it. <paramref name="killed"/> is the
        /// game's IsKilled for this hit, <paramref name="downedFlag"/> the game's IsDowned when the
        /// hit arrived. <paramref name="sourceHold"/> is non-null when the dealer may not shock
        /// (<see cref="DamageSource.Hold"/>).
        /// </summary>
        public Verdict Hit(double now, float fraction, float remaining, bool killed, bool downedFlag, string sourceHold, string damageType = "Zombie")
        {
            var wasDown = IsDown(now, downedFlag);
            var lethal = killed && !wasDown;
            if (killed) { _down = true; if (lethal) _downAt = now; }

            var v = new Verdict { Lethal = lethal };
            v.Magnitude = Severity.Compute(fraction, remaining, damageType, killed, SeverityCurve, FallSeverityFloor);
            if (!Armed) v.Hold = "disarmed";
            else if (sourceHold != null) v.Hold = sourceHold;
            else if (wasDown) v.Hold = "already down; one shock per down";
            else if (!lethal && InCooldown(now)) v.Hold = $"cooldown, {CooldownSeconds - (now - _lastShock):0.0} s left";
            else if (!lethal && OverCeiling(now)) v.Hold = $"per-minute ceiling of {MaxPerMinute} reached";
            if (v.Hold != null) return v;
            v.Fire = true;
            v.PastLimits = lethal && (InCooldown(now) || OverCeiling(now));
            return v;
        }

        /// <summary>A bite from another player arrived. <paramref name="victimOn"/> is this player's own bite_victim switch.</summary>
        public Verdict Bite(double now, bool victimOn)
        {
            var v = new Verdict { Magnitude = 1f };
            if (!Armed) v.Hold = "disarmed";
            else if (!victimOn) v.Hold = "bite_victim is off";
            else if (IsDown(now, false)) v.Hold = "you are down";
            else if (InCooldown(now)) v.Hold = $"cooldown, {CooldownSeconds - (now - _lastShock):0.0} s left";
            else if (Count(_bites, now) >= BiteMaxPerMinute) v.Hold = $"bite ceiling of {BiteMaxPerMinute}/min reached";
            else if (OverCeiling(now)) v.Hold = $"per-minute ceiling of {MaxPerMinute} reached";
            v.Fire = v.Hold == null;
            return v;
        }

        /// <summary>A syringe healed you by <paramref name="healed"/> of <paramref name="maxHealth"/>.</summary>
        public Verdict Heal(double now, float healed, float maxHealth, bool vibrateOn, bool downedFlag)
        {
            var v = new Verdict { Magnitude = HealStrength.Compute(healed, maxHealth) };
            if (!vibrateOn) v.Hold = "heal_vibrate is off";
            else if (!Armed) v.Hold = "disarmed";
            else if (downedFlag) v.Hold = "you are down (a revive does not vibrate)";
            else if (now - _lastVibrate < VibrateGapSeconds) v.Hold = $"less than {VibrateGapSeconds:0} s after the last vibration";
            v.Fire = v.Hold == null;
            return v;
        }

        /// <summary>A shock went out (the send succeeded).</summary>
        public void RecordShock(double now, bool bite)
        {
            _lastShock = now;
            _shocks.Add(now);
            if (bite) _bites.Add(now);
        }

        public void RecordVibrate(double now) => _lastVibrate = now;

        /// <summary>Every frame: forgets old fires, and ends the down state once the game says you are up.</summary>
        public void Tick(double now, bool downedFlag)
        {
            Prune(_shocks, now);
            Prune(_bites, now);
            if (_down && !downedFlag && now - _downAt >= DownHoldSeconds) _down = false;
        }

        /// <summary>A new body (scene change, respawn): nobody arrives already down.</summary>
        public void ClearDown() { _down = false; _downAt = -1e9; }

        public int ShocksThisMinute(double now) => Count(_shocks, now);
        public int BitesThisMinute(double now) => Count(_bites, now);

        private bool IsDown(double now, bool downedFlag) => downedFlag || _down;
        private bool InCooldown(double now) => CooldownSeconds > 0f && now - _lastShock < CooldownSeconds;
        private bool OverCeiling(double now) => MaxPerMinute > 0 && Count(_shocks, now) >= MaxPerMinute;

        private static int Count(List<double> list, double now)
        {
            var n = 0;
            foreach (var t in list) if (now - t < 60.0) n++;
            return n;
        }

        private static void Prune(List<double> list, double now)
        {
            for (var i = list.Count - 1; i >= 0; i--) if (now - list[i] >= 60.0) list.RemoveAt(i);
        }
    }
}
