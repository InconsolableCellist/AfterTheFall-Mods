using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using MelonLoader.Utils;

namespace LaserBeam
{
    /// <summary>Wall-clock seconds and a frame counter that cost no interop call.</summary>
    public static class Clock
    {
        private static readonly double TickToSec = 1.0 / Stopwatch.Frequency;
        private static readonly long Start = Stopwatch.GetTimestamp();

        /// <summary>Incremented once per frame in <see cref="Core.OnUpdate"/>.</summary>
        public static int Frame;

        public static double Now => (Stopwatch.GetTimestamp() - Start) * TickToSec;
        public static double Micros(long ticks) => ticks * 1e6 / Stopwatch.Frequency;
    }

    /// <summary>
    /// UserData\LaserBeam\log.md. The previous session's file is kept as log-previous.md.
    /// Written on the main thread, a line at a time; the mod writes a few dozen lines per session
    /// and one every 30 s, so there is no queue. Never writes to Unity's log.
    /// </summary>
    public static class Log
    {
        private static StreamWriter _w;
        private static readonly Dictionary<string, int> Failures = new Dictionary<string, int>();

        public static string Dir => Path.Combine(MelonEnvironment.UserDataDirectory, "LaserBeam");
        public static string FilePath => Path.Combine(Dir, "log.md");
        public static string Stamp => DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

        public static void Open()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var prev = Path.Combine(Dir, "log-previous.md");
                if (File.Exists(FilePath))
                {
                    if (File.Exists(prev)) File.Delete(prev);
                    File.Move(FilePath, prev);
                }
                _w = new StreamWriter(FilePath, false, new UTF8Encoding(false)) { AutoFlush = false };
                _w.WriteLine($"# LaserBeam {Core.Version}, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                _w.WriteLine();
                _w.Flush();
            }
            catch (Exception e) { Core.Logger?.Warning($"LaserBeam: cannot open {FilePath}: {e.Message}"); }
        }

        /// <summary>A line in the file only.</summary>
        public static void Line(string text)
        {
            try
            {
                if (_w == null) return;
                _w.WriteLine($"- [{Stamp}] {text}");
                _w.Flush();
            }
            catch { /* disk full or file gone: nothing else to do */ }
        }

        /// <summary>A line in the file and on the MelonLoader console.</summary>
        public static void Headline(string text)
        {
            Line(text);
            try { Core.Logger?.Msg(text); } catch { }
        }

        public static void Raw(string text)
        {
            try { _w?.WriteLine(text); _w?.Flush(); } catch { }
        }

        /// <summary>The first failure of each context in full, later ones only counted. Returns the count.</summary>
        public static int Fail(string context, Exception e)
        {
            int n;
            lock (Failures)
            {
                Failures.TryGetValue(context, out n);
                Failures[context] = ++n;
            }
            if (n > 1) return n;
            Headline($"FAILED: {context}: {e.GetType().Name}: {e.Message} (later failures of this kind are only counted)");
            Raw("  ```");
            foreach (var l in e.ToString().Split('\n')) Raw("  " + l.TrimEnd());
            Raw("  ```");
            return n;
        }

        public static string FailureSummary()
        {
            lock (Failures)
            {
                if (Failures.Count == 0) return "none";
                var sb = new StringBuilder();
                foreach (var kv in Failures) sb.Append(sb.Length > 0 ? ", " : "").Append(kv.Key).Append(" x").Append(kv.Value);
                return sb.ToString();
            }
        }

        public static void Close()
        {
            try { Line("closed"); _w?.Dispose(); } catch { }
            _w = null;
        }
    }

    /// <summary>One snapshot of settings.txt.</summary>
    public sealed class Settings
    {
        public bool Enabled = true;
        /// <summary>Core width in metres (the file says millimetres).</summary>
        public float Width = 0.0025f;
        /// <summary>Glow width in metres (the file says millimetres).</summary>
        public float GlowWidth = 0.009f;
        public float Brightness = 1f;
        public float Glow = 0.35f;
        /// <summary>Metres over which the beam fades in from the emitter (the file says centimetres).</summary>
        public float FadeIn = 0.05f;
        /// <summary>Metres at which the beam has faded to about a third of its brightness.</summary>
        public float FadeDistance = 15f;
        /// <summary>Extra width per metre of distance, in metres (the file says millimetres).</summary>
        public float WidthPerMetre = 0.0008f;
        /// <summary>Halo at the dot, as a brightness; 0 turns it off.</summary>
        public float Halo = 0.35f;
        /// <summary>Metres of beam, fading out, when the laser hits nothing; 0 turns it off.</summary>
        public float NoHitLength = 4f;
        public string Shader = "auto";
        /// <summary>0 = the clean, even beam of 0.1.0; 1 = light scattering in patchy haze.</summary>
        public float Scatter = 1f;
        /// <summary>Dust specks twinkling in the beam: 0 off, 1 default, up to 3.</summary>
        public float Motes = 1f;
        public float SmokeResponse = 1f;
        public float FogResponse = 1f;
        public float LightResponse = 1f;
        public float ViewAngle = 0.5f;

        public static Settings Current = new Settings();
        public static string FilePath => Path.Combine(Log.Dir, "settings.txt");

        private static DateTime _stamp;
        private static double _nextPoll;

        private static readonly (string key, string value, string comment)[] Defaults =
        {
            ("enabled", "on", "on or off. Off draws nothing; the game's own dot stays."),
            ("width", "2.5", "millimetres. Width of the bright core of the beam."),
            ("glow_width", "9", "millimetres. Width of the soft glow around the core."),
            ("brightness", "1", "0 to 3. Brightness of the whole beam."),
            ("glow", "0.35", "0 to 1. Strength of the glow around the core, relative to the core."),
            ("fade_in", "5", "centimetres. The beam fades in over this length from the gun, so it does not blob at the muzzle."),
            ("fade_distance", "15", "metres. Far beams get dimmer; at this distance the beam is about a third as bright as near the gun."),
            ("width_per_metre", "0.8", "millimetres added to the width per metre of distance, so a far beam stays about a pixel wide instead of flickering."),
            ("halo", "0.35", "0 to 1. A faint glow on the surface around the laser dot. 0 turns it off."),
            ("no_hit_length", "4", "metres. When the laser hits nothing (no dot), draw this much beam, fading out. 0 turns it off."),
            ("scatter", "1", "0 to 2. How much the beam looks like light scattering in air: patchy haze drifting through it. 0 is the clean, even beam of 0.1.0 (and turns off the motes and the responses below)."),
            ("motes", "1", "0 to 3. Dust specks that twinkle where the beam catches them, near you. 0 turns them off."),
            ("smoke_response", "1", "0 to 3. How much the beam blooms (brighter, wider, softer) where it passes through smoke, steam or dust effects."),
            ("fog_response", "1", "0 to 3. How much the scene's fog thickens and widens the beam."),
            ("light_response", "1", "0 to 2. How much brighter the beam is in dark places and fainter in daylight. 0 ignores the lighting."),
            ("view_angle", "0.5", "0 to 1. Scattering is stronger looking along the beam than from the side. 0 turns this off."),
            ("shader", "auto", "auto, or the exact name of a shader the game has loaded (the log lists them). Try Sprites/Default if the beam shows in one eye only."),
        };

        /// <summary>Reads the file on the first call and whenever it changed, at most once a second. True when it was (re)read.</summary>
        public static bool Poll(bool force = false)
        {
            var now = Clock.Now;
            if (!force && now < _nextPoll) return false;
            _nextPoll = now + 1.0;
            try
            {
                Directory.CreateDirectory(Log.Dir);
                if (!File.Exists(FilePath)) WriteDefaults();
                var stamp = File.GetLastWriteTimeUtc(FilePath);
                if (!force && stamp == _stamp) return false;
                _stamp = stamp;
                Current = Read(out var summary);
                Log.Line($"settings: read `{FilePath}`: {summary}");
                return true;
            }
            catch (Exception e) { Log.Fail("reading settings.txt", e); return false; }
        }

        private static void WriteDefaults()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# LaserBeam settings. Saved changes apply within a second, also while the game runs.");
            sb.AppendLine("# Delete this file to get the defaults back.");
            foreach (var d in Defaults)
            {
                sb.AppendLine();
                sb.AppendLine("# " + d.comment);
                sb.AppendLine($"{d.key} = {d.value}");
            }
            File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            Log.Line($"settings: wrote the defaults to `{FilePath}`");
        }

        private static Settings Read(out string summary)
        {
            var s = new Settings();
            var seen = new HashSet<string>();
            var problems = new List<string>();
            foreach (var raw in File.ReadAllLines(FilePath))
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
                    case "enabled": s.Enabled = Bool(val, true, key, problems); break;
                    case "width": s.Width = Num(val, 2.5f, 0.2f, 50f, key, problems) / 1000f; break;
                    case "glow_width": s.GlowWidth = Num(val, 9f, 0f, 100f, key, problems) / 1000f; break;
                    case "brightness": s.Brightness = Num(val, 1f, 0f, 3f, key, problems); break;
                    case "glow": s.Glow = Num(val, 0.35f, 0f, 1f, key, problems); break;
                    case "fade_in": s.FadeIn = Num(val, 5f, 0f, 100f, key, problems) / 100f; break;
                    case "fade_distance": s.FadeDistance = Num(val, 15f, 0.5f, 1000f, key, problems); break;
                    case "width_per_metre": s.WidthPerMetre = Num(val, 0.8f, 0f, 10f, key, problems) / 1000f; break;
                    case "halo": s.Halo = Num(val, 0.35f, 0f, 1f, key, problems); break;
                    case "no_hit_length": s.NoHitLength = Num(val, 4f, 0f, 100f, key, problems); break;
                    case "scatter": s.Scatter = Num(val, 1f, 0f, 2f, key, problems); break;
                    case "motes": s.Motes = Num(val, 1f, 0f, 3f, key, problems); break;
                    case "smoke_response": s.SmokeResponse = Num(val, 1f, 0f, 3f, key, problems); break;
                    case "fog_response": s.FogResponse = Num(val, 1f, 0f, 3f, key, problems); break;
                    case "light_response": s.LightResponse = Num(val, 1f, 0f, 2f, key, problems); break;
                    case "view_angle": s.ViewAngle = Num(val, 0.5f, 0f, 1f, key, problems); break;
                    case "shader": s.Shader = val.Length == 0 ? "auto" : val; break;
                    default: problems.Add($"unknown key `{key}`"); break;
                }
            }
            // Keys added by a later version go at the end of an older file, with their comments.
            var missing = new StringBuilder();
            foreach (var d in Defaults)
                if (!seen.Contains(d.key)) missing.AppendLine().AppendLine("# " + d.comment).AppendLine($"{d.key} = {d.value}");
            if (missing.Length > 0) { Log.Line("settings: added the keys this version knows and the file lacked, with their defaults; existing values unchanged"); File.AppendAllText(FilePath, missing.ToString()); _stamp = File.GetLastWriteTimeUtc(FilePath); }

            summary = string.Format(CultureInfo.InvariantCulture,
                "enabled {0}, width {1:0.0} mm, glow_width {2:0.0} mm, brightness {3:0.##}, glow {4:0.##}, fade_in {5:0.#} cm, fade_distance {6:0.#} m, width_per_metre {7:0.##} mm, halo {8:0.##}, no_hit_length {9:0.#} m, shader `{10}`, scatter {11:0.##}, motes {12:0.##}, smoke_response {13:0.##}, fog_response {14:0.##}, light_response {15:0.##}, view_angle {16:0.##}",
                s.Enabled ? "on" : "off", s.Width * 1000f, s.GlowWidth * 1000f, s.Brightness, s.Glow, s.FadeIn * 100f, s.FadeDistance, s.WidthPerMetre * 1000f, s.Halo, s.NoHitLength, s.Shader, s.Scatter, s.Motes, s.SmokeResponse, s.FogResponse, s.LightResponse, s.ViewAngle);
            if (problems.Count > 0) summary += "; problems: " + string.Join("; ", problems);
            return s;
        }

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
            if (!float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f))
            {
                problems.Add($"`{key}`: `{v}` is not a number, using {def.ToString(CultureInfo.InvariantCulture)}");
                return def;
            }
            if (f < min || f > max) problems.Add($"`{key}`: {v} clamped to {min.ToString(CultureInfo.InvariantCulture)}..{max.ToString(CultureInfo.InvariantCulture)}");
            return Math.Clamp(f, min, max);
        }
    }
}
