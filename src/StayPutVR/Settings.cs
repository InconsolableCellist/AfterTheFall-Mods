using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using MelonLoader.Utils;

namespace StayPutVR
{
    /// <summary>Wall-clock seconds that cost no interop call.</summary>
    public static class Clock
    {
        private static readonly double TickToSec = 1.0 / Stopwatch.Frequency;
        private static readonly long Start = Stopwatch.GetTimestamp();
        public static double Now => (Stopwatch.GetTimestamp() - Start) * TickToSec;
    }

    /// <summary>Where the mod keeps its files: <c>UserData\StayPutVR\</c>.</summary>
    public static class ModPaths
    {
        public static string Root => Path.Combine(MelonEnvironment.UserDataDirectory, "StayPutVR");
        public static string LogDir => Path.Combine(Root, "logs");
        public static string SettingsFile => Path.Combine(Root, "settings.txt");
    }

    /// <summary>
    /// One snapshot of <c>UserData\StayPutVR\settings.txt</c>, re-read within a second of a change,
    /// also while the game runs. Deliberately short; everything else is a constant.
    /// </summary>
    public sealed class Settings
    {
        public bool Armed;
        /// <summary><c>sources = all</c>: every hit shocks, not only a zombie's.</summary>
        public bool AllSources;
        public float CooldownSeconds = 2f;
        public int MaxPerMinute = 15;
        public float SeverityCurve = 0.5f;
        public bool Bite = true;
        public bool BiteVictim = true;
        public bool HealVibrate = true;
        public string Host = "127.0.0.1";
        public int Port = 9001;
        public bool Panel = true;

        public static Settings Current = new Settings();

        private static DateTime _stamp;
        private static double _nextPoll;

        private static readonly (string key, string value, string comment)[] Defaults =
        {
            ("armed", "off", "on or off. Off sends nothing at all. Clicking both thumbsticks in changes it and writes it here, so it is remembered."),
            ("sources", "zombies", "zombies or all. zombies: only a zombie hitting you shocks. all: every hit does, also friendly fire, your own explosives and falls."),
            ("cooldown_seconds", "2", "seconds. No second shock inside this window. The hit that downs you is let through."),
            ("max_per_minute", "15", "most shocks in any minute. 0 = no ceiling. The hit that downs you is let through."),
            ("severity_curve", "0.5", "0.05 to 3. How hard a hit shocks is the share of the health you had that it took, raised to this power. Below 1 lifts small hits."),
            ("bite", "on", "on or off. Your chomp (face tracking through CustomAvatars) bites another player who accepts bites."),
            ("bite_victim", "on", "on or off. Other players' bites fire your device. Only while armed."),
            ("heal_vibrate", "on", "on or off. A syringe healing you sends a vibration (StayPutVR app 1.5.6 or newer), never a shock."),
            ("host", "127.0.0.1", "where the StayPutVR app is, used only while it is not found over OSC Query."),
            ("port", "9001", "the app's OSC receive port, used only while it is not found over OSC Query."),
            ("panel", "on", "on or off. The small panel at the top right of the desktop window."),
        };

        /// <summary>Reads the file on the first call and whenever it changed, at most once a second. True when it was (re)read.</summary>
        public static bool Poll(bool force = false)
        {
            var now = Clock.Now;
            if (!force && now < _nextPoll) return false;
            _nextPoll = now + 1.0;
            try
            {
                Directory.CreateDirectory(ModPaths.Root);
                if (!File.Exists(ModPaths.SettingsFile)) WriteDefaults();
                var stamp = File.GetLastWriteTimeUtc(ModPaths.SettingsFile);
                if (!force && stamp == _stamp) return false;
                _stamp = stamp;
                Current = Read(out var summary);
                ShockLog.Line($"settings: read `{ModPaths.SettingsFile}`: {summary}");
                return true;
            }
            catch (Exception e) { ShockLog.Headline($"settings.txt could not be read ({e.GetType().Name}: {e.Message}); the last good values stay."); return false; }
        }

        /// <summary>Sets one key in the file, keeping every other line and comment as it is.</summary>
        public static void Write(string key, string value)
        {
            try
            {
                var lines = new List<string>(File.Exists(ModPaths.SettingsFile) ? File.ReadAllLines(ModPaths.SettingsFile) : Array.Empty<string>());
                var done = false;
                for (var i = 0; i < lines.Count; i++)
                {
                    var t = lines[i].Trim();
                    if (t.Length == 0 || t[0] == '#') continue;
                    var eq = t.IndexOf('=');
                    if (eq > 0 && t.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) { lines[i] = $"{key} = {value}"; done = true; }
                }
                if (!done) lines.Add($"{key} = {value}");
                File.WriteAllLines(ModPaths.SettingsFile, lines, new UTF8Encoding(false));
                _stamp = File.GetLastWriteTimeUtc(ModPaths.SettingsFile);
            }
            catch (Exception e) { ShockLog.Headline($"Could not write `{key} = {value}` to settings.txt: {e.Message}"); }
        }

        private static void WriteDefaults()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# StayPutVR settings. Saved changes apply within a second, also while the game runs.");
            sb.AppendLine("# Delete this file to get the defaults back. How hard a shock or vibration is, is set in the StayPutVR app.");
            foreach (var d in Defaults)
            {
                sb.AppendLine();
                sb.AppendLine("# " + d.comment);
                sb.AppendLine($"{d.key} = {d.value}");
            }
            File.WriteAllText(ModPaths.SettingsFile, sb.ToString(), new UTF8Encoding(false));
            ShockLog.Line($"settings: wrote the defaults to `{ModPaths.SettingsFile}`");
        }

        private static Settings Read(out string summary)
        {
            var s = new Settings();
            var seen = new HashSet<string>();
            var problems = new List<string>();
            foreach (var raw in File.ReadAllLines(ModPaths.SettingsFile))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) { problems.Add($"not `key = value`: `{line}`"); continue; }
                var key = line.Substring(0, eq).Trim().ToLowerInvariant();
                var val = line.Substring(eq + 1).Trim();
                seen.Add(key);
                switch (key)
                {
                    case "armed": s.Armed = Bool(val, false, key, problems); break;
                    case "sources":
                        switch (val.ToLowerInvariant())
                        {
                            case "zombies": case "zombie": s.AllSources = false; break;
                            case "all": s.AllSources = true; break;
                            default: problems.Add($"`sources`: `{val}` is not zombies or all, using zombies"); break;
                        }
                        break;
                    case "cooldown_seconds": s.CooldownSeconds = Num(val, 2f, 0f, 600f, key, problems); break;
                    case "max_per_minute": s.MaxPerMinute = (int)Num(val, 15f, 0f, 600f, key, problems); break;
                    case "severity_curve": s.SeverityCurve = Num(val, 0.5f, 0.05f, 3f, key, problems); break;
                    case "bite": s.Bite = Bool(val, true, key, problems); break;
                    case "bite_victim": s.BiteVictim = Bool(val, true, key, problems); break;
                    case "heal_vibrate": s.HealVibrate = Bool(val, true, key, problems); break;
                    case "host": s.Host = val.Length == 0 ? "127.0.0.1" : val; break;
                    case "port": s.Port = (int)Num(val, 9001f, 1f, 65535f, key, problems); break;
                    case "panel": s.Panel = Bool(val, true, key, problems); break;
                    default: problems.Add($"unknown key `{key}`"); break;
                }
            }
            var missing = new StringBuilder();
            foreach (var d in Defaults)
                if (!seen.Contains(d.key)) missing.AppendLine().AppendLine("# " + d.comment).AppendLine($"{d.key} = {d.value}");
            if (missing.Length > 0)
            {
                File.AppendAllText(ModPaths.SettingsFile, missing.ToString());
                _stamp = File.GetLastWriteTimeUtc(ModPaths.SettingsFile);
                ShockLog.Line("settings: added the keys this version knows and the file lacked, with their defaults");
            }
            summary = string.Format(CultureInfo.InvariantCulture,
                "armed {0}, sources {1}, cooldown_seconds {2:0.##}, max_per_minute {3}, severity_curve {4:0.##}, bite {5}, bite_victim {6}, heal_vibrate {7}, host {8}, port {9}, panel {10}",
                On(s.Armed), s.AllSources ? "all" : "zombies", s.CooldownSeconds, s.MaxPerMinute, s.SeverityCurve, On(s.Bite), On(s.BiteVictim), On(s.HealVibrate), s.Host, s.Port, On(s.Panel));
            if (problems.Count > 0) summary += "; problems: " + string.Join("; ", problems);
            return s;
        }

        private static string On(bool b) => b ? "on" : "off";

        private static bool Bool(string v, bool def, string key, List<string> problems)
        {
            switch (v.ToLowerInvariant())
            {
                case "on": case "true": case "yes": case "1": return true;
                case "off": case "false": case "no": case "0": return false;
            }
            problems.Add($"`{key}`: `{v}` is not on or off, using {(def ? "on" : "off")}");
            return def;
        }

        private static float Num(string v, float def, float min, float max, string key, List<string> problems)
        {
            if (!float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) || float.IsNaN(f))
            {
                problems.Add($"`{key}`: `{v}` is not a number, using {def.ToString(CultureInfo.InvariantCulture)}");
                return def;
            }
            if (f < min || f > max) problems.Add($"`{key}`: {v} clamped to {min.ToString(CultureInfo.InvariantCulture)}..{max.ToString(CultureInfo.InvariantCulture)}");
            return Math.Clamp(f, min, max);
        }
    }
}
