using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using MelonLoader.Utils;

namespace Stats
{
    /// <summary>Wall-clock seconds that cost no interop call.</summary>
    public static class Clock
    {
        private static readonly double TickToSec = 1.0 / Stopwatch.Frequency;
        private static readonly long Start = Stopwatch.GetTimestamp();
        public static double Now => (Stopwatch.GetTimestamp() - Start) * TickToSec;
    }

    /// <summary>
    /// UserData\Stats\log.md. The previous session's file is kept as log-previous.md. Written on
    /// the main thread a line at a time. Never writes to Unity's log (the game uploads errors).
    /// </summary>
    public static class Log
    {
        private static StreamWriter _w;
        private static readonly Dictionary<string, int> Failures = new Dictionary<string, int>();

        public static string Dir => Path.Combine(MelonEnvironment.UserDataDirectory, "Stats");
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
                _w.WriteLine($"# Stats {Core.Version}, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                _w.WriteLine();
                _w.Flush();
            }
            catch (Exception e) { Core.Logger?.Warning($"Stats: cannot open {FilePath}: {e.Message}"); }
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
            catch { }
        }

        /// <summary>A line in the file and on the MelonLoader console.</summary>
        public static void Headline(string text)
        {
            Line(text);
            try { Core.Logger?.Msg(text); } catch { }
        }

        /// <summary>Text as it is, in the file and (when <paramref name="console"/>) on the console.</summary>
        public static void Raw(string text, bool console = false)
        {
            try { _w?.WriteLine(text); _w?.Flush(); } catch { }
            if (console) { try { Core.Logger?.Msg(text); } catch { } }
        }

        /// <summary>The first failure of each context in full, later ones only counted.</summary>
        public static void Fail(string context, Exception e)
        {
            int n;
            lock (Failures)
            {
                Failures.TryGetValue(context, out n);
                Failures[context] = ++n;
            }
            if (n > 1) return;
            Headline($"FAILED: {context}: {e.GetType().Name}: {e.Message} (later failures of this kind are only counted)");
            Raw("  ```");
            foreach (var l in e.ToString().Split('\n')) Raw("  " + l.TrimEnd());
            Raw("  ```");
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

    /// <summary>
    /// Crash guard for the one native step that could take the game down: the Harmony patch on the
    /// enemy death call and the first call through it. A native fault cannot be caught, the game
    /// just closes. So before the patch is installed, <c>UserData\Stats\crash-guard-kills.txt</c>
    /// is written; it is deleted once the first enemy death has gone through the patch, or at a
    /// clean quit. A file found at startup means the previous run died with the patch untested:
    /// the patch stays off for this run and the log says so. Deleting the file turns it back on.
    /// (The pattern of StayPutVR's Guard and CustomAvatars' NetGuard.)
    /// </summary>
    public static class Guard
    {
        public static string FilePath => Path.Combine(Log.Dir, "crash-guard-kills.txt");
        public static string Tripped { get; private set; }
        private static bool _armed;

        public static void CheckAtStartup()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var text = File.ReadAllText(FilePath).Trim();
                var nl = text.IndexOf('\n');
                Tripped = (nl < 0 ? text : text.Substring(0, nl)).Trim();
                Log.Headline($"CRASH GUARD: the previous run of the game ended during `{Tripped}`, so other players' live kill counts stay OFF this run. Delete `{FilePath}` to try again at the next start.");
            }
            catch (Exception e) { Log.Headline($"Could not read the crash guard file: {e.Message}"); }
        }

        public static void Arm(string step)
        {
            try
            {
                Log.Line($"crash guard: armed for `{step}`");
                File.WriteAllText(FilePath, $"{step}\nwritten {DateTime.Now:yyyy-MM-dd HH:mm:ss} by Stats {Core.Version} before a native step that had not completed yet in that run. If the game closed, this is where. Delete this file to try again.\n");
                _armed = true;
            }
            catch (Exception e) { Log.Line($"could not write the crash guard file: {e.Message}"); }
        }

        /// <summary>The step completed, or the game quit cleanly: remove the marker.</summary>
        public static void Disarm(string why)
        {
            if (!_armed) return;
            _armed = false;
            try { File.Delete(FilePath); Log.Line($"crash guard: cleared ({why})"); } catch { }
        }
    }

    public enum Arm { Left, Right }
    public enum ShowMode { Glance, Always }
    public enum Face { Back, Inside }

    /// <summary>One snapshot of UserData\Stats\settings.txt.</summary>
    public sealed class Settings
    {
        public bool Enabled = true;
        public bool ShowInHub;
        public Arm Arm = Arm.Left;
        public ShowMode Show = ShowMode.Glance;
        public float GlanceAngle = 50f;
        public Face Face = Face.Back;
        /// <summary>Metres from the wrist toward the elbow.</summary>
        public float Along = 0.07f;
        /// <summary>Metres off the arm's surface, along the panel's normal.</summary>
        public float Lift = 0.05f;
        /// <summary>0..1: how far the panel turns from lying on the arm toward facing the eye.</summary>
        public float FaceEye = 0.6f;
        /// <summary>Metres the panel is moved toward the eye, in front of the arm.</summary>
        public float TowardEye = 0.04f;
        /// <summary>Extra offset in the panel's own frame (x right, y up, z out of the face), metres.</summary>
        public float OffX, OffY, OffZ;
        /// <summary>Degrees: tilt about the panel's horizontal axis, roll about its normal, turn about its vertical axis.</summary>
        public float Tilt, Roll, Turn;
        /// <summary>Degrees the controller's -z is pitched to give the forearm, when no avatar forearm is known.</summary>
        public float ForearmPitch = -25f;
        public float Scale = 1f;
        public float Refresh = 0.5f;
        public Col[] Columns = { Col.Kills, Col.Damage, Col.Headshots, Col.Accuracy, Col.Revives, Col.Downs };
        public bool OthersKills = true;
        public bool Share = true;
        public string Renderer = "auto";
        public string Font = "auto";
        public bool Background = true;
        public int DumpKey = 0x77; // F8
        public string DumpKeyName = "F8";

        public static Settings Current = new Settings();
        public static string FilePath => Path.Combine(Log.Dir, "settings.txt");

        private static DateTime _stamp;
        private static double _nextPoll;

        private static readonly (string key, string value, string comment)[] Defaults =
        {
            ("enabled", "on", "on or off. Off hides the panel. The log and the dump key keep working."),
            ("show_in_hub", "off", "on or off. Off shows the panel only in a mission (and on its end screen)."),
            ("arm", "left", "left or right: the forearm the panel sits on."),
            ("show", "glance", "glance or always. Glance shows the panel only while its face is turned toward your eyes, like a watch."),
            ("glance_angle", "50", "degrees. With show = glance, how far the panel's face may point away from your eyes and still show."),
            ("face", "back", "back or inside: the panel on the back of the wrist (watch side) or on the inside (palm side)."),
            ("along", "7", "centimetres from the wrist toward the elbow."),
            ("lift", "5", "centimetres off the arm, so the sleeve or the avatar's arm does not cover the text."),
            ("face_eye", "0.6", "0 to 1. How far the panel turns from lying on the arm (0) toward facing your eye (1), like a raised watch face."),
            ("toward_eye", "4", "centimetres the panel is moved toward your eye, in front of the arm and glove."),
            ("offset", "0, 0, 0", "centimetres, x y z in the panel's own frame (x along the text, y up the text, z out of the face): fine placement."),
            ("tilt", "0", "degrees, tips the panel's top toward (+) or away from (-) you."),
            ("roll", "0", "degrees, turns the panel about its face."),
            ("turn", "0", "degrees, turns the panel about its vertical axis."),
            ("forearm_pitch", "-25", "degrees. Without CustomAvatars the forearm is guessed from the controller; this tips that guess (negative: the elbow sits above the controller's axis, as measured on an avatar). The log gives the avatar's measured value when CustomAvatars runs."),
            ("settings_version", "2", "written by the mod: 2 moved the 0.1.0 placement defaults (lift 3.5, forearm_pitch 20) to the new ones. Leave it."),
            ("scale", "1", "0.3 to 3. Size of the panel. 1 is about 5 mm tall letters."),
            ("refresh", "0.5", "seconds between updates of the numbers, 0.25 to 5."),
            ("stats", "kills, damage, headshots, accuracy, revives, downs", "the columns, in order. Any of: kills, damage, headshots, accuracy, revives, harvest, downs, frozen."),
            ("others_kills", "on", "on or off. On counts other players' kills live from the game's enemy death events (one read-only Harmony patch). Off leaves the patch out."),
            ("share", "on", "on or off. On sends your own end-screen counters to the other players' Stats every 3 s, and shows theirs live in their rows. Needs CustomAvatars 0.9.1 or newer on every player in the session (it carries the numbers) and Stats on each player who shares; others keep kills and downs only until the end screen. Off sends nothing and ignores what arrives."),
            ("renderer", "auto", "auto, tmp or textmesh. auto uses the game's TextMeshPro and falls back to Unity's TextMesh."),
            ("font", "auto", "auto, or part of the name of a font the game has loaded (the log lists them)."),
            ("background", "on", "on or off: a dark backing behind the text (TextMeshPro only)."),
            ("dump_key", "F8", "the desktop key that writes the current table and every raw counter to the log: F1 to F12 (CustomAvatars uses F2 and F3), or off."),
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
            sb.AppendLine("# Stats settings. Saved changes apply within a second, also while the game runs.");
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
            Migrate();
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
                    case "show_in_hub": s.ShowInHub = Bool(val, false, key, problems); break;
                    case "arm": s.Arm = Choice(val, Arm.Left, key, problems); break;
                    case "show": s.Show = Choice(val, ShowMode.Glance, key, problems); break;
                    case "glance_angle": s.GlanceAngle = Num(val, 50f, 10f, 90f, key, problems); break;
                    case "face": s.Face = Choice(val, Face.Back, key, problems); break;
                    case "along": s.Along = Num(val, 7f, -10f, 30f, key, problems) / 100f; break;
                    case "lift": s.Lift = Num(val, 5f, -5f, 20f, key, problems) / 100f; break;
                    case "face_eye": s.FaceEye = Num(val, 0.6f, 0f, 1f, key, problems); break;
                    case "toward_eye": s.TowardEye = Num(val, 4f, 0f, 20f, key, problems) / 100f; break;
                    case "settings_version": break;
                    case "offset":
                        var p = val.Split(',');
                        if (p.Length != 3) { problems.Add($"`offset`: `{val}` is not three numbers"); break; }
                        s.OffX = Num(p[0].Trim(), 0f, -30f, 30f, key, problems) / 100f;
                        s.OffY = Num(p[1].Trim(), 0f, -30f, 30f, key, problems) / 100f;
                        s.OffZ = Num(p[2].Trim(), 0f, -30f, 30f, key, problems) / 100f;
                        break;
                    case "tilt": s.Tilt = Num(val, 0f, -180f, 180f, key, problems); break;
                    case "roll": s.Roll = Num(val, 0f, -180f, 180f, key, problems); break;
                    case "turn": s.Turn = Num(val, 0f, -180f, 180f, key, problems); break;
                    case "forearm_pitch": s.ForearmPitch = Num(val, -25f, -90f, 90f, key, problems); break;
                    case "scale": s.Scale = Num(val, 1f, 0.3f, 3f, key, problems); break;
                    case "refresh": s.Refresh = Num(val, 0.5f, 0.25f, 5f, key, problems); break;
                    case "stats": s.Columns = ParseColumns(val, problems); break;
                    case "others_kills": s.OthersKills = Bool(val, true, key, problems); break;
                    case "share": s.Share = Bool(val, true, key, problems); break;
                    case "renderer":
                        var r = val.ToLowerInvariant();
                        if (r == "auto" || r == "tmp" || r == "textmesh") s.Renderer = r; else problems.Add($"`renderer`: `{val}` is not auto, tmp or textmesh");
                        break;
                    case "font": s.Font = val.Length == 0 ? "auto" : val; break;
                    case "background": s.Background = Bool(val, true, key, problems); break;
                    case "dump_key":
                        if (val.Equals("off", StringComparison.OrdinalIgnoreCase)) { s.DumpKey = 0; s.DumpKeyName = "off"; break; }
                        if ((val.StartsWith("F") || val.StartsWith("f")) && int.TryParse(val.Substring(1), out var fk) && fk >= 1 && fk <= 12) { s.DumpKey = 0x70 + fk - 1; s.DumpKeyName = "F" + fk; }
                        else problems.Add($"`dump_key`: `{val}` is not F1 to F12 or off");
                        break;
                    default: problems.Add($"unknown key `{key}`"); break;
                }
            }
            var missing = new StringBuilder();
            foreach (var d in Defaults)
                if (!seen.Contains(d.key)) missing.AppendLine().AppendLine("# " + d.comment).AppendLine($"{d.key} = {d.value}");
            if (missing.Length > 0) { Log.Line("settings: added the keys this version knows and the file lacked, with their defaults"); File.AppendAllText(FilePath, missing.ToString()); _stamp = File.GetLastWriteTimeUtc(FilePath); }

            var cols = new StringBuilder();
            foreach (var c in s.Columns) cols.Append(cols.Length > 0 ? " " : "").Append(c.ToString().ToLowerInvariant());
            summary = string.Format(CultureInfo.InvariantCulture,
                "enabled {0}, show_in_hub {1}, arm {2}, show {3} ({4:0} deg), face {5}, along {6:0.#} cm, lift {7:0.#} cm, face_eye {23:0.##}, toward_eye {24:0.#} cm, offset {8:0.#},{9:0.#},{10:0.#} cm, tilt {11:0} roll {12:0} turn {13:0}, forearm_pitch {14:0}, scale {15:0.##}, refresh {16:0.##} s, stats [{17}], others_kills {18}, renderer {19}, font `{20}`, background {21}, dump_key {22}, share {25}",
                s.Enabled ? "on" : "off", s.ShowInHub ? "on" : "off", s.Arm, s.Show, s.GlanceAngle, s.Face, s.Along * 100f, s.Lift * 100f, s.OffX * 100f, s.OffY * 100f, s.OffZ * 100f,
                s.Tilt, s.Roll, s.Turn, s.ForearmPitch, s.Scale, s.Refresh, cols, s.OthersKills ? "on" : "off", s.Renderer, s.Font, s.Background ? "on" : "off", s.DumpKeyName, s.FaceEye, s.TowardEye * 100f, s.Share ? "on" : "off");
            if (problems.Count > 0) summary += "; problems: " + string.Join("; ", problems);
            return s;
        }

        /// <summary>
        /// A file written by 0.1.0 (no settings_version) still holding its placement defaults gets
        /// the new ones: the first VR test found the arm covering the panel, and the measured
        /// avatar forearm showed the elbow above the controller's axis, not below. Values the
        /// player changed are kept.
        /// </summary>
        private static void Migrate()
        {
            var lines = File.ReadAllLines(FilePath);
            foreach (var l in lines) if (l.TrimStart().StartsWith("settings_version", StringComparison.OrdinalIgnoreCase)) return;
            var changed = new List<string>();
            for (var i = 0; i < lines.Length; i++)
            {
                var t = lines[i].Replace(" ", "");
                if (t == "lift=3.5") { lines[i] = "lift = 5"; changed.Add("lift 3.5 -> 5"); }
                else if (t == "forearm_pitch=20") { lines[i] = "forearm_pitch = -25"; changed.Add("forearm_pitch 20 -> -25"); }
            }
            var text = string.Join(Environment.NewLine, lines) + Environment.NewLine + Environment.NewLine + "# written by the mod: the version of these settings. Leave it." + Environment.NewLine + "settings_version = 2" + Environment.NewLine;
            File.WriteAllText(FilePath, text, new UTF8Encoding(false));
            Log.Line($"settings: moved a 0.1.0 file to version 2{(changed.Count > 0 ? ": " + string.Join(", ", changed) : ", no placement default left to change")}");
        }

        private static Col[] ParseColumns(string v, List<string> problems)
        {
            var list = new List<Col>();
            foreach (var part in v.Split(','))
            {
                var name = part.Trim();
                if (name.Length == 0) continue;
                if (Enum.TryParse<Col>(name, true, out var c) && Enum.IsDefined(typeof(Col), c)) { if (!list.Contains(c)) list.Add(c); }
                else problems.Add($"`stats`: unknown column `{name}`");
            }
            if (list.Count == 0) { problems.Add("`stats`: no column named, using kills"); list.Add(Col.Kills); }
            if (list.Count > 7) { problems.Add("`stats`: at most 7 columns, the rest dropped"); list.RemoveRange(7, list.Count - 7); }
            return list.ToArray();
        }

        private static T Choice<T>(string v, T def, string key, List<string> problems) where T : struct, Enum
        {
            if (Enum.TryParse<T>(v, true, out var r) && Enum.IsDefined(typeof(T), r)) return r;
            problems.Add($"`{key}`: `{v}` is not one of {string.Join(", ", Enum.GetNames(typeof(T))).ToLowerInvariant()}, using {def.ToString().ToLowerInvariant()}");
            return def;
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
