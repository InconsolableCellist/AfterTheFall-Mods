using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using MelonLoader.Utils;

namespace VisualCues
{
    /// <summary>Wall-clock seconds that cost no interop call.</summary>
    public static class Clock
    {
        private static readonly double TickToSec = 1.0 / Stopwatch.Frequency;
        private static readonly long Start = Stopwatch.GetTimestamp();
        public static float Now => (float)((Stopwatch.GetTimestamp() - Start) * TickToSec);
    }

    /// <summary>Where the mod keeps its files: <c>UserData\VisualCues\</c>.</summary>
    public static class ModPaths
    {
        public static string Root => Path.Combine(MelonEnvironment.UserDataDirectory, "VisualCues");
        public static string LogDir => Path.Combine(Root, "logs");
        public static string SettingsFile => Path.Combine(Root, "settings.txt");
    }

    /// <summary>
    /// <c>UserData\VisualCues\settings.txt</c>, the convention of the other mods in this repo
    /// (plain <c>key = value</c> lines with a comment above each, re-read within a second of a
    /// save, also while the game runs; keys a newer version adds are appended with their
    /// defaults). The DoE original kept these in MelonPreferences.cfg; the names are the DoE
    /// names in snake case where the setting carried over.
    /// </summary>
    public static class Settings
    {
        private enum Kind { Bool, Num, Text }

        private sealed class Entry
        {
            public string Key, Default, Comment;
            public Kind Kind;
            public float Min, Max;
            public bool B; public float F; public string S;
        }

        private static readonly List<Entry> Entries = new List<Entry>();
        private static readonly Dictionary<string, Entry> ByKey = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private static DateTime _stamp;
        private static float _nextPoll;

        private static Entry Add(string key, string def, Kind kind, string comment, float min = 0f, float max = 0f)
        {
            var e = new Entry { Key = key, Default = def, Kind = kind, Comment = comment, Min = min, Max = max };
            Entries.Add(e);
            ByKey[key] = e;
            Parse(e, def, null);
            return e;
        }
        private static Entry B(string key, bool def, string comment) => Add(key, def ? "on" : "off", Kind.Bool, comment);
        private static Entry N(string key, float def, float min, float max, string comment) => Add(key, def.ToString(CultureInfo.InvariantCulture), Kind.Num, comment, min, max);
        private static Entry T(string key, string def, string comment) => Add(key, def, Kind.Text, comment);

        // ---- the call ----------------------------------------------------------------------
        private static readonly Entry _enabled = B("enabled", true, "on or off. Off: nothing is drawn, nothing is sent.");
        private static readonly Entry _call = B("call", true, "on or off. Double-click a thumbstick to call the other VisualCues players to you (needs CustomAvatars 0.9.1 or newer on every player in the session).");
        private static readonly Entry _callStick = T("call_thumbstick", "left", "left, right or either. Which stick's click sends the call. Left is the default (the first headset test asked for it). The left stick's click is also the game's sprint, so a double click toggles sprint twice: with toggle sprint you end up where you started.");
        private static readonly Entry _callPress = T("call_press", "double", "double (two clicks within call_double_click_seconds), single, or hold (call_hold_seconds). A click while the other stick is also held in is ignored (StayPutVR's arm gesture).");
        private static readonly Entry _callDouble = N("call_double_click_seconds", 0.45f, 0.15f, 1.5f, "seconds. Two clicks closer together than this are a double click.");
        private static readonly Entry _callHold = N("call_hold_seconds", 0.6f, 0.1f, 5f, "seconds the stick must stay clicked, when call_press = hold.");
        private static readonly Entry _callShow = B("call_show_incoming", true, "on or off. Show other players' calls. A hearing player who only wants to send sets this off.");
        private static readonly Entry _callFlash = B("call_sent_flash", true, "on or off. Flash 'Call sent' on your own view.");
        private static readonly Entry _callDismiss = N("call_clear_meters", 0f, 0f, 100f, "metres. 0 (the default): every call shows for call_duration_seconds, however near the caller is. Above 0: the marker goes away once you are this close and facing them.");
        private static readonly Entry _callFacing = N("call_facing_angle", 30f, 5f, 90f, "degrees. How squarely you must face the caller for call_clear_meters to count.");
        private static readonly Entry _callCooldown = N("call_cooldown_seconds", 1.5f, 0.5f, 60f, "seconds. No second call inside this window.");
        private static readonly Entry _callDuration = N("call_duration_seconds", 8f, 1f, 120f, "seconds the caller's marker stays (a new call restarts it).");
        private static readonly Entry _callHaptics = B("call_haptics", true, "on or off. Buzz the hand that clicked when the call went out.");

        // ---- enemy noise -------------------------------------------------------------------
        private static readonly Entry _noise = B("noise", true, "on or off. A slim arc at the edge of your view toward a nearby enemy making noise outside it (beside or behind you). Orange, red and pulsing when close or closing in. Nothing is drawn for an enemy in view.");
        private static readonly Entry _noiseRange = N("noise_range_meters", 20f, 2f, 100f, "metres. Enemies farther away get no noise marker.");
        private static readonly Entry _noiseUrgent = N("noise_urgent_meters", 6f, 0f, 50f, "metres. Closer than this the marker turns red and keeps pulsing. 0 = never.");
        private static readonly Entry _noiseDuration = N("noise_duration_seconds", 2.5f, 0.5f, 30f, "seconds a marker lingers after the enemy's last sound.");
        private static readonly Entry _noiseMax = N("noise_max_seconds", 6f, 0f, 120f, "seconds. A marker fades after this long even if the enemy keeps making noise. 0 = never.");
        private static readonly Entry _noiseRepeat = N("noise_repeat_seconds", 4f, 0f, 120f, "seconds. After a marker timed out, that enemy gets no new one for this long.");
        private static readonly Entry _noiseVoices = B("noise_voices", true, "on or off. Enemy voices (moans, taunts, the roar when one notices you, attack shouts) raise a marker.");
        private static readonly Entry _noiseSounds = B("noise_sounds", true, "on or off. Any positioned game sound close to an enemy (footsteps, attacks) counts as that enemy's noise.");
        private static readonly Entry _noiseRadius = N("noise_attribute_radius", 2.0f, 0.25f, 10f, "metres. A positioned sound this close to an enemy is that enemy's, unless you are closer to it.");
        private static readonly Entry _noiseMarkers = N("noise_max_markers", 2f, 1f, 3f, "most noise arcs at once (1 to 3). Noises from one direction share one arc; the nearest directions win.");

        // ---- swarms, big enemies, combat ---------------------------------------------------
        private static readonly Entry _swarm = B("swarm", true, "on or off. A marker toward a swarm: many enemies appearing in one direction within a few seconds.");
        private static readonly Entry _swarmCount = N("swarm_min_count", 6f, 2f, 100f, "enemies. At least this many appearing in one direction within swarm_window_seconds is a swarm.");
        private static readonly Entry _swarmWindow = N("swarm_window_seconds", 6f, 1f, 60f, "seconds over which appearing enemies are counted together.");
        private static readonly Entry _swarmRange = N("swarm_range_meters", 80f, 5f, 500f, "metres. Enemies appearing farther away are not counted.");
        private static readonly Entry _swarmAggro = B("swarm_aggro_only", true, "on or off. Count only enemies that arrive already hunting (a horde), not ones placed idle in the level.");
        private static readonly Entry _swarmDuration = N("swarm_duration_seconds", 6f, 1f, 60f, "seconds the swarm marker stays; it follows the swarm as it moves.");
        private static readonly Entry _swarmCooldown = N("swarm_cooldown_seconds", 20f, 0f, 300f, "seconds after a swarm marker in which no new one shows: a wave that keeps arriving is one swarm.");
        private static readonly Entry _big = B("big_enemy", true, "on or off. A pink arc with the enemy's kind (EATER, JOCK ...) toward a special or boss enemy outside your view when it appears or roars. Ordinary enemies' roars are noise, not this.");
        private static readonly Entry _bigRange = N("big_enemy_range_meters", 80f, 5f, 500f, "metres. Special enemies farther away get no marker.");
        private static readonly Entry _bigNotice = B("big_enemy_notice", false, "on or off. Also a small text line with the special's kind when it appears.");
        private static readonly Entry _bigDuration = N("big_enemy_duration_seconds", 4f, 1f, 60f, "seconds the big-enemy marker stays.");
        private static readonly Entry _combat = B("combat_flash", true, "on or off. A small COMBAT line low in your view when the fight starts (when the game's music switches to combat), and OUT OF COMBAT when it has been over for combat_end_seconds.");
        private static readonly Entry _combatSeconds = N("combat_flash_seconds", 2f, 1f, 20f, "seconds the COMBAT and OUT OF COMBAT notices stay.");
        private static readonly Entry _combatEnd = N("combat_end_seconds", 8f, 0f, 60f, "seconds the game must stay out of combat before OUT OF COMBAT shows. The game's threat phase flickers in and out of combat during a fight; this keeps that from flashing.");

        // ---- the world ---------------------------------------------------------------------
        private static readonly Entry _handles = B("handles", false, "on or off. A marker on a drawer, locker, door or anything with a handle that someone else opens.");
        private static readonly Entry _handleRange = N("handle_range_meters", 30f, 2f, 200f, "metres. Handles farther away get no marker.");
        private static readonly Entry _handleDuration = N("handle_duration_seconds", 4f, 1f, 60f, "seconds the handle marker stays.");
        private static readonly Entry _downed = B("teammate_downed", false, "on or off. A short text notice, '<name> is down', when a teammate goes down, unless the game's own killfeed already shows them. No marker and no direction.");
        private static readonly Entry _rules = B("sound_rules", false, "on or off. Markers for positioned game sounds whose FMOD event path contains a word from sound_rule_words.");
        private static readonly Entry _ruleWords = T("sound_rule_words", "alarm=ALARM, siren=ALARM, horde=HORDE, scream=SCREAM, explosion=BLAST",
            "word=LABEL pairs, comma separated, matched case-blind against the sound's FMOD event path. log_sounds and Ctrl+Shift+4 show the real paths.");
        private static readonly Entry _ruleRange = N("sound_rule_range_meters", 40f, 2f, 500f, "metres. Rule sounds farther away get no marker.");

        // ---- HUD ---------------------------------------------------------------------------
        private static readonly Entry _hudDistance = N("hud_distance", 1.2f, 0.4f, 5f, "metres in front of your eyes the markers float.");
        private static readonly Entry _hudRing = N("hud_ring_degrees", 24f, 8f, 45f, "degrees. The radius of the ring that off-screen markers sit on, as an angle from straight ahead.");
        private static readonly Entry _hudSize = N("hud_size", 1.0f, 0.3f, 3f, "size of arcs and text. 1 is about half the size 0.2.0 drew.");
        private static readonly Entry _hudOpacity = N("hud_opacity", 0.5f, 0.15f, 1f, "how solid arcs and text are, 0.15 to 1. Pulses go a little above it.");
        private static readonly Entry _viewAngle = N("view_angle", 60f, 20f, 150f, "degrees either side of straight ahead (left-right only) that count as in view: nothing is drawn for a source inside it, whether you can see it, it is behind a wall or on the ceiling. Outside it, an arc at the edge of the view on the side to turn to; behind you at the bottom.");
        private static readonly Entry _hudTextDegrees = N("hud_text_degrees", 28f, 0f, 45f, "degrees below straight ahead where the text lines (COMBAT, calls) sit: low in the view, not at eye level.");
        private static readonly Entry _callInView = B("call_in_view_marker", true, "on or off. A faint thin circle on a caller you are looking at. The only marker ever drawn on something in view.");
        private static readonly Entry _hudOnTop = B("hud_on_top", true, "on or off. Draw markers over walls and enemies (needs the UI/Default shader; the log says if it got it).");

        // ---- logging and keys --------------------------------------------------------------
        private static readonly Entry _logSounds = B("log_sounds", false, "on or off. Write positioned game sounds (FMOD path, distance, enemy or not) to the session log, for tuning. Turn off once tuned.");
        private static readonly Entry _verbose = B("verbose", false, "on or off. Echo every session-log line to the MelonLoader console too.");
        private static readonly Entry _keys = B("keys", true, "on or off. Desktop keys while the game window is in front: Ctrl+Shift+1 test cue, Ctrl+Shift+2 send a call, Ctrl+Shift+3 fake an incoming call, Ctrl+Shift+4 list the game's sound events.");

        public static bool Enabled => _enabled.B;
        public static bool Call => _call.B;
        public static string CallStick => _callStick.S;
        public static string CallPress => _callPress.S;
        public static float CallDoubleClickSeconds => _callDouble.F;
        public static float CallHoldSeconds => _callHold.F;
        public static bool CallShowIncoming => _callShow.B;
        public static bool CallSentFlash => _callFlash.B;
        public static float CallClearMeters => _callDismiss.F;
        public static float CallFacingAngle => _callFacing.F;
        public static float CallCooldownSeconds => _callCooldown.F;
        public static float CallDurationSeconds => _callDuration.F;
        public static bool CallHaptics => _callHaptics.B;

        public static bool Noise => _noise.B;
        public static float NoiseRangeMeters => _noiseRange.F;
        public static float NoiseUrgentMeters => _noiseUrgent.F;
        public static float NoiseDurationSeconds => _noiseDuration.F;
        public static float NoiseMaxSeconds => _noiseMax.F;
        public static float NoiseRepeatSeconds => _noiseRepeat.F;
        public static bool NoiseVoices => _noiseVoices.B;
        public static bool NoiseSounds => _noiseSounds.B;
        public static float NoiseAttributeRadius => _noiseRadius.F;
        public static int NoiseMaxMarkers => Math.Clamp((int)_noiseMarkers.F, 1, 3);

        public static bool Swarm => _swarm.B;
        public static int SwarmMinCount => (int)_swarmCount.F;
        public static float SwarmWindowSeconds => _swarmWindow.F;
        public static float SwarmRangeMeters => _swarmRange.F;
        public static bool SwarmAggroOnly => _swarmAggro.B;
        public static float SwarmDurationSeconds => _swarmDuration.F;
        public static float SwarmCooldownSeconds => _swarmCooldown.F;
        public static bool BigEnemy => _big.B;
        public static float BigEnemyRangeMeters => _bigRange.F;
        public static float BigEnemyDurationSeconds => _bigDuration.F;
        public static bool BigEnemyNotice => _bigNotice.B;
        public static bool CombatFlash => _combat.B;
        public static float CombatFlashSeconds => _combatSeconds.F;
        public static float CombatEndSeconds => _combatEnd.F;

        public static bool Handles => _handles.B;
        public static float HandleRangeMeters => _handleRange.F;
        public static float HandleDurationSeconds => _handleDuration.F;
        public static bool TeammateDowned => _downed.B;
        public static bool SoundRules => _rules.B;
        public static string SoundRuleWords => _ruleWords.S;
        public static float SoundRuleRangeMeters => _ruleRange.F;

        public static float HudDistance => _hudDistance.F;
        public static float HudRingDegrees => _hudRing.F;
        public static float HudSize => _hudSize.F;
        public static float HudOpacity => _hudOpacity.F;
        public static float ViewAngle => _viewAngle.F;
        public static float HudTextDegrees => _hudTextDegrees.F;
        public static bool CallInViewMarker => _callInView.B;
        public static bool HudOnTop => _hudOnTop.B;

        public static bool LogSounds => _logSounds.B;
        public static bool Verbose => _verbose.B;
        public static bool Keys => _keys.B;

        /// <summary>Raised after a (re)read.</summary>
        public static event Action Changed;

        /// <summary>Reads the file on the first call and whenever it changed, at most once a second. True when it was (re)read.</summary>
        public static bool Poll(bool force = false)
        {
            var now = Clock.Now;
            if (!force && now < _nextPoll) return false;
            _nextPoll = now + 1f;
            try
            {
                Directory.CreateDirectory(ModPaths.Root);
                if (!File.Exists(ModPaths.SettingsFile)) WriteDefaults();
                var stamp = File.GetLastWriteTimeUtc(ModPaths.SettingsFile);
                if (!force && stamp == _stamp) return false;
                _stamp = stamp;
                Read(out var problems);
                CueLog.Line($"settings: read `{ModPaths.SettingsFile}`{(problems.Count == 0 ? "" : "; problems: " + string.Join("; ", problems))}");
                if (problems.Count > 0) Core.Log.Warning($"settings.txt: {string.Join("; ", problems)}");
                try { Changed?.Invoke(); } catch (Exception e) { CueLog.Line($"settings: a listener threw {e.GetType().Name}: {e.Message}"); }
                return true;
            }
            catch (Exception e) { CueLog.Headline($"settings.txt could not be read ({e.GetType().Name}: {e.Message}); the last good values stay."); return false; }
        }

        public static string Describe()
        {
            var sb = new StringBuilder();
            foreach (var e in Entries)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(e.Key).Append('=').Append(e.Kind == Kind.Bool ? (e.B ? "on" : "off") : e.Kind == Kind.Num ? e.F.ToString("0.##", CultureInfo.InvariantCulture) : e.S);
            }
            return sb.ToString();
        }

        private static void WriteDefaults()
        {
            var sb = new StringBuilder();
            sb.AppendLine(SettingsMigration.Stamp);
            sb.AppendLine("# VisualCues settings. Saved changes apply within a second, also while the game runs.");
            sb.AppendLine("# Delete this file to get the defaults back.");
            foreach (var e in Entries)
            {
                sb.AppendLine();
                sb.AppendLine("# " + e.Comment);
                sb.AppendLine($"{e.Key} = {e.Default}");
            }
            File.WriteAllText(ModPaths.SettingsFile, sb.ToString(), new UTF8Encoding(false));
            CueLog.Line($"settings: wrote the defaults to `{ModPaths.SettingsFile}`");
        }

        private static readonly HashSet<string> _ignoredLogged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// A file from an older version goes through <see cref="SettingsMigration"/> once: retired
        /// keys commented out, the view angles merged, keys still at an old default moved to the
        /// quieter 0.3.0 default. The file as it was is kept beside it as settings.txt.bak-0.2.
        /// </summary>
        private static void Migrate()
        {
            var before = File.ReadAllLines(ModPaths.SettingsFile);
            var r = SettingsMigration.Apply(before);
            if (!r.Changed) return;
            var bak = ModPaths.SettingsFile + ".bak-0.2";
            if (!File.Exists(bak)) File.Copy(ModPaths.SettingsFile, bak);
            File.WriteAllLines(ModPaths.SettingsFile, r.Lines, new UTF8Encoding(false));
            _stamp = File.GetLastWriteTimeUtc(ModPaths.SettingsFile);
            CueLog.Headline($"settings: brought settings.txt up to {SettingsMigration.Version} (the old file is settings.txt.bak-0.2){(r.Notes.Count == 0 ? "." : ": " + string.Join("; ", r.Notes))}");
        }

        private static void Read(out List<string> problems)
        {
            problems = new List<string>();
            try { Migrate(); }
            catch (Exception ex) { CueLog.Headline($"settings: could not update settings.txt ({ex.GetType().Name}: {ex.Message}); reading it as it is."); }
            foreach (var e in Entries) Parse(e, e.Default, null);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in File.ReadAllLines(ModPaths.SettingsFile))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (!SettingsMigration.Split(raw, out var key, out var val)) { problems.Add($"not `key = value`: `{line}`"); continue; }
                // Retired and unknown keys are harmless: logged once, otherwise ignored.
                if (SettingsMigration.Retired.TryGetValue(key, out var why)) { if (_ignoredLogged.Add(key)) CueLog.Line($"settings: `{key}` is no longer read ({why}); its value `{val}` is ignored"); continue; }
                if (!ByKey.TryGetValue(key, out var e)) { if (_ignoredLogged.Add(key)) CueLog.Line($"settings: unknown key `{key}` ignored"); continue; }
                seen.Add(key);
                Parse(e, val, problems);
            }
            var missing = new StringBuilder();
            foreach (var e in Entries)
                if (!seen.Contains(e.Key)) missing.AppendLine().AppendLine("# " + e.Comment).AppendLine($"{e.Key} = {e.Default}");
            if (missing.Length > 0)
            {
                File.AppendAllText(ModPaths.SettingsFile, missing.ToString());
                _stamp = File.GetLastWriteTimeUtc(ModPaths.SettingsFile);
                CueLog.Line("settings: added the keys this version knows and the file lacked, with their defaults");
            }
        }

        private static void Parse(Entry e, string v, List<string> problems)
        {
            switch (e.Kind)
            {
                case Kind.Bool:
                    switch (v.ToLowerInvariant())
                    {
                        case "on": case "true": case "yes": case "1": e.B = true; return;
                        case "off": case "false": case "no": case "0": e.B = false; return;
                    }
                    problems?.Add($"`{e.Key}`: `{v}` is not on or off, using {e.Default}");
                    e.B = e.Default == "on";
                    return;
                case Kind.Num:
                    if (!float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) || float.IsNaN(f))
                    {
                        problems?.Add($"`{e.Key}`: `{v}` is not a number, using {e.Default}");
                        f = float.Parse(e.Default, CultureInfo.InvariantCulture);
                    }
                    if (f < e.Min || f > e.Max) problems?.Add($"`{e.Key}`: {v} clamped to {e.Min.ToString(CultureInfo.InvariantCulture)}..{e.Max.ToString(CultureInfo.InvariantCulture)}");
                    e.F = Math.Clamp(f, e.Min, e.Max);
                    return;
                default:
                    e.S = v ?? "";
                    return;
            }
        }
    }
}
