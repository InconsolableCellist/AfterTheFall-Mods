using System;
using StayPutVR.Osc;

namespace StayPutVR.Trigger
{
    /// <summary>
    /// Between "something happened to you" and "a datagram left the process": feeds
    /// <see cref="PolicyCore"/>, sends what it lets through to the StayPutVR app, sends the release
    /// that follows, and writes every decision to the session log.
    ///
    /// Intensity is the app's. What the mod says is how hard, as a float from 0 to 1 that the app
    /// scales by its own max for that parameter. Shocks go to <see cref="ShockPath"/> (the legacy
    /// name, which the app accepts from 1.5.2; apps from 1.5.4 also have SPVR_Shock), bites to
    /// <see cref="BitePath"/> at 1, heal vibrations to <see cref="VibratePath"/> (app 1.5.6).
    /// Each trigger is followed by a 0 after <see cref="ReleaseSeconds"/>; disarming and quitting
    /// send any release still pending, so no parameter is ever left on in the app.
    /// </summary>
    public static class ShockPolicy
    {
        /// <summary>The legacy shock parameter, accepted by every app from 1.5.2. Apps from 1.5.4 also take /avatar/parameters/SPVR_Shock.</summary>
        public const string ShockPath = "/avatar/parameters/Shock";
        public const string BitePath = "/avatar/parameters/SPVR_Bite";
        public const string VibratePath = "/avatar/parameters/SPVR_Vibrate";
        public const float ReleaseSeconds = 0.15f;

        public static readonly PolicyCore Core = new PolicyCore();

        public static int Fired { get; private set; }
        public static int Vibrations { get; private set; }
        public static int HeldBack { get; private set; }
        public static int Bites { get; private set; }
        /// <summary>The last event the mod acted on or held back, as one phrase.</summary>
        public static string Last { get; private set; } = "";
        /// <summary>Why the last event did not fire; empty after one that did.</summary>
        public static string LastHold { get; private set; } = "";
        public static double LastAt { get; private set; } = -1;

        private static string _pendingShock, _pendingVibrate;
        private static double _shockReleaseAt, _vibrateReleaseAt;

        public static bool Armed => Core.Armed;

        // ---- arming ----------------------------------------------------------------------

        /// <summary>Sets the arm state; <paramref name="save"/> writes it to settings.txt.</summary>
        public static void SetArmed(bool armed, string why, bool save)
        {
            if (Core.Armed == armed) return;
            Core.Armed = armed;
            if (save) Settings.Write("armed", armed ? "on" : "off");
            Settings.Current.Armed = armed;
            ShockLog.Headline(armed ? $"ARMED ({why}): zombie hits now fire {ShockPath} at {OscSender.TargetDescription}" : $"DISARMED ({why}): nothing will be sent");
            if (!armed) FlushReleases();
        }

        /// <summary>The settings file changed: the limits and, if edited by hand, the arm state.</summary>
        public static void Apply(Settings s)
        {
            Core.CooldownSeconds = s.CooldownSeconds;
            Core.MaxPerMinute = s.MaxPerMinute;
            Core.SeverityCurve = s.SeverityCurve;
            if (s.Armed != Core.Armed) SetArmed(s.Armed, "armed in settings.txt", false);
        }

        public static string LimitSummary() =>
            (Core.CooldownSeconds > 0f ? $"{Core.CooldownSeconds:0.#} s apart" : "no cooldown") +
            (Core.MaxPerMinute > 0 ? $", at most {Core.MaxPerMinute}/min" : "") + "; the hit that downs you always fires";

        // ---- events ----------------------------------------------------------------------

        public static void OnHit(HealthHook.Hit h)
        {
            var now = Clock.Now;
            var dealer = LocalPlayer.Classify(h.Dealer);
            float maxP = h.MaxPrecise, fraction, remaining;
            if (h.HealthRead && maxP > 0)
            {
                fraction = Math.Clamp(h.AmountPrecise / maxP, 0f, 1f);
                remaining = Math.Clamp(h.HealthPrecise / maxP, 0f, 1f);
            }
            else { fraction = 0f; remaining = 1f; }   // unreadable: the lightest reading, the safe one
            if (h.Killed) remaining = 0f;
            var hold = DamageSource.Hold(dealer, Settings.Current.AllSources, h.Dealer);
            var v = Core.Hit(now, fraction, remaining, h.Killed, h.Downed, hold);
            var what = $"hit {h.Amount:0.#} HP ({fraction * 100f:0}% of max, {Severity.Share(fraction, remaining) * 100f:0}% of what was left) from {DamageSource.Name(dealer)} (id {h.Dealer}){(h.Killed ? ", downed you" : "")}{(h.HealthRead ? "" : ", health unreadable")}";
            Decide(now, what, v, ShockPath, bite: false);
        }

        public static void OnHeal(HealthHook.Heal e)
        {
            var now = Clock.Now;
            var healer = LocalPlayer.Classify(e.Healer);
            var max = e.HealthRead ? e.MaxPrecise * e.Factor : 0f;
            var what = $"heal {e.Amount:0.#} HP{(max > 0 ? $" ({e.Amount / max * 100f:0}% of max)" : "")} from {(healer == Dealer.Self ? "yourself" : healer == Dealer.Player ? $"a teammate (id {e.Healer})" : $"{DamageSource.Name(healer)} (id {e.Healer})")}";
            // A syringe (BoosterHealthCommand.ApplyBoost) heals in the user's name, a player entity.
            if (healer != Dealer.Self && healer != Dealer.Player)
            {
                HeldBack++;
                Note(now, what, "not a syringe (the healer is not a player)");
                ShockLog.Line($"{what}: held back: not a syringe (the healer is not a player)");
                return;
            }
            var v = Core.Heal(now, e.Amount, max, Settings.Current.HealVibrate, e.Downed);
            if (!v.Fire)
            {
                HeldBack++;
                Note(now, what, v.Hold);
                ShockLog.Line($"{what}: held back: {v.Hold}");
                return;
            }
            if (Send(VibratePath, v.Magnitude, what))
            {
                Core.RecordVibrate(now);
                Vibrations++;
                if (_pendingVibrate != null) SendRelease(_pendingVibrate);
                _pendingVibrate = VibratePath;
                _vibrateReleaseAt = now + ReleaseSeconds;
                Note(now, what + $", vibrated {v.Magnitude:0.00}", "");
                ShockLog.Line($"{what}: fired {VibratePath} at {v.Magnitude:0.00}");
            }
        }

        /// <summary>A bite from another player arrived on the extension channel.</summary>
        public static void OnBite(string from)
        {
            var now = Clock.Now;
            var v = Core.Bite(now, Settings.Current.BiteVictim);
            Decide(now, $"bite from {from}", v, BitePath, bite: true);
            if (v.Fire) Bites++;
        }

        private static void Decide(double now, string what, PolicyCore.Verdict v, string path, bool bite)
        {
            if (!v.Fire)
            {
                HeldBack++;
                Note(now, what, v.Hold);
                ShockLog.Line($"{what}: held back: {v.Hold}");
                return;
            }
            if (!Send(path, v.Magnitude, what)) return;
            Core.RecordShock(now, bite);
            Fired++;
            if (_pendingShock != null) SendRelease(_pendingShock);
            _pendingShock = path;
            _shockReleaseAt = now + ReleaseSeconds;
            Note(now, $"{what}, fired {v.Magnitude:0.00}", "");
            var line = $"{what}: fired {path} at {v.Magnitude:0.00}{(v.PastLimits ? " (it downed you, so it went past the limits)" : "")}";
            if (bite) ShockLog.Headline(line); else ShockLog.Line(line);
        }

        private static void Note(double now, string what, string hold)
        {
            Last = what;
            LastHold = hold ?? "";
            LastAt = now;
        }

        // ---- sending ---------------------------------------------------------------------

        private static bool Send(string path, float magnitude, string what)
        {
            var s = Settings.Current;
            var (host, port) = Discovery.Target(s.Host, s.Port);
            if (!OscSender.Ensure(host, port))
            {
                HeldBack++;
                LastHold = "no OSC socket";
                ShockLog.Line($"{what}: held back: no OSC socket ({OscSender.LastError})");
                return false;
            }
            if (!OscSender.Send(OscPacket.Float(path, Math.Clamp(magnitude, Severity.Least, 1f)), what))
            {
                HeldBack++;
                LastHold = "the send failed";
                ShockLog.Line($"{what}: held back: the send failed ({OscSender.LastError})");
                return false;
            }
            return true;
        }

        private static void SendRelease(string path) => OscSender.Send(OscPacket.Float(path, 0f), "release");

        /// <summary>Sends any release still pending, now.</summary>
        public static void FlushReleases()
        {
            if (_pendingShock != null) { SendRelease(_pendingShock); _pendingShock = null; }
            if (_pendingVibrate != null) { SendRelease(_pendingVibrate); _pendingVibrate = null; }
        }

        /// <summary>Every frame: the releases that are due, and the down state.</summary>
        public static void Tick(double now)
        {
            if (_pendingShock != null && now >= _shockReleaseAt) { SendRelease(_pendingShock); _pendingShock = null; }
            if (_pendingVibrate != null && now >= _vibrateReleaseAt) { SendRelease(_pendingVibrate); _pendingVibrate = null; }
            Core.Tick(now, HealthHook.LocalDowned);
        }

        /// <summary>A new local body: nobody arrives already down.</summary>
        public static void NewBody() => Core.ClearDown();

        public static string Stats() => $"{Fired} shock(s) sent ({Bites} from bites), {Vibrations} heal vibration(s), {HeldBack} held back; {OscSender.Stats()}";
    }
}
