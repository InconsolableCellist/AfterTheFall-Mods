using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using MelonLoader.Utils;

namespace Backpack
{
    /// <summary>Wall-clock seconds that cost no interop call.</summary>
    public static class Clock
    {
        private static readonly double TickToSec = 1.0 / Stopwatch.Frequency;
        private static readonly long Start = Stopwatch.GetTimestamp();
        public static double Now => (Stopwatch.GetTimestamp() - Start) * TickToSec;
    }

    /// <summary>
    /// UserData\Backpack\log.md. The previous session's file is kept as log-previous.md. Written
    /// on the main thread a line at a time: the mod writes a line per store, retrieve or refusal
    /// and a status line every 60 s, so there is no queue. Never writes to Unity's log (the game
    /// uploads errors to Sentry).
    /// </summary>
    public static class Log
    {
        private static StreamWriter _w;
        private static readonly Dictionary<string, int> Failures = new Dictionary<string, int>();

        public static string Dir => Path.Combine(MelonEnvironment.UserDataDirectory, "Backpack");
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
                _w.WriteLine($"# Backpack {Core.Version}, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                _w.WriteLine();
                _w.Flush();
            }
            catch (Exception e) { Core.Logger?.Warning($"Backpack: cannot open {FilePath}: {e.Message}"); }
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

    /// <summary>
    /// A crash guard for the calls into the game that change an item: the game's own slot insert,
    /// and hiding or showing a slot's item. A native fault in GameAssembly cannot be caught, so before such a step has
    /// returned once in this run, its name is written to crash-guard.txt; when it returns, the
    /// file is deleted. A file found at startup means the previous run died inside that step:
    /// storing and retrieving then stay off for this run (the backpack does nothing), with a
    /// headline saying why, until the file is deleted. The same pattern as CustomAvatars' NetGuard.
    /// </summary>
    public static class Guard
    {
        public static string FilePath => Path.Combine(Log.Dir, "crash-guard.txt");
        /// <summary>The step the previous run died in, or null.</summary>
        public static string Tripped { get; private set; }

        private static readonly HashSet<string> Passed = new HashSet<string>(StringComparer.Ordinal);
        private static string _open;

        public static void CheckAtStartup()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var text = File.ReadAllText(FilePath).Trim();
                var nl = text.IndexOf('\n');
                Tripped = (nl < 0 ? text : text.Substring(0, nl)).Trim();
                Log.Headline($"Backpack is OFF for this run: the previous run of the game ended inside the step `{Tripped}` (crash-guard.txt was left behind). " +
                             $"Nothing is stored or retrieved. To try again, delete `{FilePath}` and restart the game.");
            }
            catch (Exception e) { Log.Fail("reading crash-guard.txt", e); }
        }

        /// <summary>False when the guard tripped at startup. Pair with <see cref="Leave"/> in a finally.</summary>
        public static bool Enter(string step)
        {
            if (Tripped != null) return false;
            if (Passed.Contains(step)) return true;
            try
            {
                File.WriteAllText(FilePath, $"{step}\nwritten {DateTime.Now:yyyy-MM-dd HH:mm:ss} by Backpack {Core.Version} before a step that had not returned in this run yet. If the game crashed, this is where. Delete this file to try again.\n");
                _open = step;
                Log.Line($"guard: step `{step}` runs for the first time this session");
            }
            catch (Exception e) { Log.Fail("writing crash-guard.txt", e); }
            return true;
        }

        public static void Leave(string step)
        {
            if (Tripped != null || Passed.Contains(step)) return;
            Passed.Add(step);
            try { if (_open == step && File.Exists(FilePath)) File.Delete(FilePath); _open = null; }
            catch (Exception e) { Log.Fail("deleting crash-guard.txt", e); }
            Log.Line($"guard: step `{step}` returned for the first time");
        }
    }

    /// <summary>
    /// Desktop keys, read with Win32 GetAsyncKeyState while the game window is in front (the
    /// Input System's keyboard is null in this game; see CustomAvatars' Hotkeys). Only reads: the
    /// game still gets the key. F5, F6 and F7 are not used by the game or the other mods here.
    /// </summary>
    public static class Keys
    {
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        public const int F5 = 0x74, F6 = 0x75, F7 = 0x76;
        private static readonly Dictionary<int, bool> Previous = new Dictionary<int, bool>();
        private static bool _dead, _front;
        private static uint _pid;

        public static bool BeginFrame()
        {
            if (_dead) return false;
            try
            {
                if (_pid == 0) _pid = (uint)Process.GetCurrentProcess().Id;
                GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
                var front = pid == _pid;
                if (front != _front)
                {
                    _front = front;
                    Log.Line($"keys: the game window is {(front ? "in front; F5 (status), F6 (store) and F7 (retrieve) work" : "not in front; keys are not read")}");
                }
                return front;
            }
            catch (Exception e) { _dead = true; Log.Fail("reading the keys", e); return false; }
        }

        /// <summary>True on the frame the key goes down.</summary>
        public static bool Down(int vk)
        {
            if (_dead || !_front) return false;
            try
            {
                var down = (GetAsyncKeyState(vk) & 0x8000) != 0;
                Previous.TryGetValue(vk, out var was);
                Previous[vk] = down;
                return down && !was;
            }
            catch (Exception e) { _dead = true; Log.Fail("reading the keys", e); return false; }
        }
    }

    /// <summary>One snapshot of settings.txt.</summary>
    public sealed class Settings
    {
        public bool Enabled = true;
        public int Capacity = 8;
        /// <summary>wrist: anything the wrist slot takes. floppies: floppy disks only.</summary>
        public string Accept = "wrist";
        /// <summary>Zone radius in metres (the file says centimetres).</summary>
        public float ZoneRadius = 0.22f;
        /// <summary>Zone centre above the head camera, metres (the file says centimetres).</summary>
        public float ZoneUp = 0.05f;
        /// <summary>Zone centre behind the head camera, metres (the file says centimetres).</summary>
        public float ZoneBack = 0.20f;
        /// <summary>Zone centre to the right of the head camera, metres (negative is left; the file says centimetres).</summary>
        public float ZoneRight = 0f;
        public bool GripRetrieve = true;
        public bool Haptics = true;
        public float HapticStrength = 0.6f;
        public bool Indicator = true;
        /// <summary>Draw other players' stored items above their name tags.</summary>
        public bool NameTags = true;
        /// <summary>At most this many icons per name tag; more are a "+N".</summary>
        public int NameTagIcons = 4;
        public bool MissionEndFloppies = true;
        /// <summary>FMOD event path played when an item goes in, or null for none (<see cref="Plan.StoreSound"/>).</summary>
        public string StoreSound = Plan.DefaultStoreSound;
        public bool Keys = true;
        public bool Verbose = false;

        public static Settings Current = new Settings();
        public static string FilePath => Path.Combine(Log.Dir, "settings.txt");

        private static DateTime _stamp;
        private static double _nextPoll;

        private static readonly (string key, string value, string comment)[] Defaults =
        {
            ("enabled", "on", "on or off. Off stores nothing new. Items already in the backpack stay there and F7 still gives them back."),
            ("capacity", "8", "1 to 64. How many items the backpack holds. It never holds more than the slots it uses (the log line `storage:` says how many there are)."),
            ("accept", "wrist", "wrist or floppies. wrist: anything the game's wrist slot takes (floppy disks, syringes, grenades, fuel cells, key heads, mission items). floppies: floppy disks only."),
            ("zone_radius", "22", "centimetres. Radius of the sphere your hand reaches into, behind your head."),
            ("zone_up", "5", "centimetres. The sphere's centre above your eyes."),
            ("zone_back", "20", "centimetres. The sphere's centre behind your eyes (along the direction you face, ignoring looking up or down)."),
            ("zone_right", "0", "centimetres. The sphere's centre to your right; negative moves it to your left."),
            ("grip_retrieve", "on", "on or off. Gripping with an empty hand in the zone takes the top item out."),
            ("haptics", "on", "on or off. A pulse when a hand enters the zone, and when an item goes in or comes out."),
            ("haptic_strength", "0.6", "0 to 1."),
            ("store_sound", "on", "on, off, or one of the game's FMOD event paths (event:/...). The sound when an item goes in. on: " + Plan.DefaultStoreSound + ", the sound an item makes when it lands in a slot or your hand."),
            ("indicator", "on", "on or off. A small dot at your hand while it is in the zone: green when the held item can go in, blue when the backpack has something to take out, red when it is full or the item is not accepted, grey when there is nothing to do."),
            ("mission_end_floppies", "on", "on or off. When a mission ends, move floppy disks from the backpack into your empty wrist and hand slots, so the game counts them. The game counts only floppies in your slots."),
            ("keys", "on", "on or off. F5 logs the backpack, F6 stores what your right hand (else left) holds, F7 puts the top item in your right hand (else left). Desktop tests; the zone is not needed."),
            ("log_verbose", "off", "on or off. Also log zone entries and exits."),
            ("name_tags", "on", "on or off. Small icons above other players' name tags for the items they keep hidden in their inventory slots (their backpack, and their selection wheel items if they use the wheel)."),
            ("name_tag_icons", "4", "1 to 8. At most this many icons per name tag; the rest are shown as +N."),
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
            sb.AppendLine("# Backpack settings. Saved changes apply within a second, also while the game runs.");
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
                    case "capacity": s.Capacity = (int)Math.Round(Num(val, 8f, 1f, 64f, key, problems)); break;
                    case "accept":
                        var a = val.ToLowerInvariant();
                        if (a == "wrist" || a == "floppies") s.Accept = a;
                        else problems.Add($"`accept`: `{val}` is not wrist or floppies, using wrist");
                        break;
                    case "zone_radius": s.ZoneRadius = Num(val, 22f, 5f, 60f, key, problems) / 100f; break;
                    case "zone_up": s.ZoneUp = Num(val, 5f, -50f, 50f, key, problems) / 100f; break;
                    case "zone_back": s.ZoneBack = Num(val, 20f, -20f, 60f, key, problems) / 100f; break;
                    case "zone_right": s.ZoneRight = Num(val, 0f, -50f, 50f, key, problems) / 100f; break;
                    case "grip_retrieve": s.GripRetrieve = Bool(val, true, key, problems); break;
                    case "haptics": s.Haptics = Bool(val, true, key, problems); break;
                    case "haptic_strength": s.HapticStrength = Num(val, 0.6f, 0f, 1f, key, problems); break;
                    case "store_sound":
                        s.StoreSound = Plan.StoreSound(val, out var soundProblem);
                        if (soundProblem != null) problems.Add(soundProblem);
                        break;
                    case "indicator": s.Indicator = Bool(val, true, key, problems); break;
                    case "coop": break;   // 0.1.x only: stored items were loose items to other players then. 0.2.0 keeps them in your own slots.
                    case "name_tags": s.NameTags = Bool(val, true, key, problems); break;
                    case "name_tag_icons": s.NameTagIcons = (int)Math.Round(Num(val, 4f, 1f, 8f, key, problems)); break;
                    case "mission_end_floppies": s.MissionEndFloppies = Bool(val, true, key, problems); break;
                    case "keys": s.Keys = Bool(val, true, key, problems); break;
                    case "log_verbose": s.Verbose = Bool(val, false, key, problems); break;
                    default: problems.Add($"unknown key `{key}`"); break;
                }
            }
            // Keys added by a later version go at the end of an older file, with their comments.
            var missing = new StringBuilder();
            foreach (var d in Defaults)
                if (!seen.Contains(d.key)) missing.AppendLine().AppendLine("# " + d.comment).AppendLine($"{d.key} = {d.value}");
            if (missing.Length > 0) { Log.Line("settings: added the keys this version knows and the file lacked, with their defaults; existing values unchanged"); File.AppendAllText(FilePath, missing.ToString()); _stamp = File.GetLastWriteTimeUtc(FilePath); }

            summary = string.Format(CultureInfo.InvariantCulture,
                "enabled {0}, capacity {1}, accept {2}, zone radius {3:0} cm at {4:0} cm up, {5:0} cm back, {6:0} cm right; grip_retrieve {7}, haptics {8} ({9:0.##}), indicator {10}, mission_end_floppies {11}, keys {12}, log_verbose {13}, name_tags {14} ({15} icons), store_sound {16}",
                On(s.Enabled), s.Capacity, s.Accept, s.ZoneRadius * 100f, s.ZoneUp * 100f, s.ZoneBack * 100f, s.ZoneRight * 100f,
                On(s.GripRetrieve), On(s.Haptics), s.HapticStrength, On(s.Indicator), On(s.MissionEndFloppies), On(s.Keys), On(s.Verbose), On(s.NameTags), s.NameTagIcons, s.StoreSound ?? "off");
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
