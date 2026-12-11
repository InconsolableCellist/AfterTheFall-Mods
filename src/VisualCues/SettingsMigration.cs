using System;
using System.Collections.Generic;
using System.Globalization;

namespace VisualCues
{
    /// <summary>
    /// Brings a settings.txt written by 0.1.0 or 0.2.0 up to 0.3.0, line by line, keeping the
    /// player's own comments, order and values. Pure text in, text out, so the test project can
    /// compile it without the game.
    ///
    ///  - <b>Retired keys</b> are commented out with the reason, so the file says why they no
    ///    longer do anything (unknown keys are only logged and otherwise ignored).
    ///  - <b>Merged keys</b>: <c>noise_seen_angle</c> and <c>noise_facing_angle</c> became the one
    ///    <c>view_angle</c>. A value the player changed from the 0.2.0 default is carried over
    ///    (the larger of the two); left at the old defaults, the new default applies.
    ///  - <b>Quieter defaults</b>: a key still at its 0.2.0 default takes the 0.3.0 default (0.3.0
    ///    is the quiet set the second headset session asked for). A value the player chose is
    ///    kept.
    ///
    /// <c>hud_scale</c> is retired rather than carried over: <c>hud_size</c> 1 is already about
    /// half the old size, so an old <c>hud_scale = 0.6</c> applied on top would be unreadable.
    /// </summary>
    public static class SettingsMigration
    {
        public const string Version = "0.3.0";

        public static readonly Dictionary<string, string> Retired = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["call_stick"] = "0.2.0 renamed it call_thumbstick",
            ["call_dismiss_meters"] = "0.2.0 renamed it call_clear_meters",
            ["noise_include_visible"] = "nothing is drawn on a source in view any more",
            ["hud_show_distance"] = "markers carry no distance text any more",
            ["hud_scale"] = "replaced by hud_size, whose 1 is about half the old size",
            ["noise_seen_angle"] = "replaced by view_angle",
            ["noise_facing_angle"] = "replaced by view_angle",
        };

        /// <summary>Old keys whose user-chosen value becomes the new key's value (the largest wins), with their 0.2.0 defaults.</summary>
        private static readonly (string Old, string OldDefault, string New)[] Merged =
        {
            ("noise_seen_angle", "40", "view_angle"),
            ("noise_facing_angle", "15", "view_angle"),
        };

        /// <summary>Keys whose default changed in 0.3.0: (key, 0.2.0 default, 0.3.0 default).</summary>
        public static readonly (string Key, string Old, string New)[] Quieter =
        {
            ("noise_max_markers", "8", "2"),
            ("swarm_min_count", "5", "6"),
            ("big_enemy_duration_seconds", "6", "4"),
            ("combat_flash_seconds", "4", "2"),
            ("combat_end_seconds", "4", "8"),
            ("handles", "on", "off"),
            ("teammate_downed", "on", "off"),
            ("sound_rules", "on", "off"),
            ("log_sounds", "on", "off"),
        };

        public sealed class Result
        {
            public List<string> Lines = new List<string>();
            public List<string> Notes = new List<string>();
            public bool Changed;
        }

        /// <summary>
        /// The line that says a file has been through this migration. Without it a value the
        /// player later sets back to an old default would be bumped again on every start.
        /// </summary>
        public const string Stamp = "# settings version " + Version;

        public static Result Apply(IReadOnlyList<string> lines)
        {
            var r = new Result();
            foreach (var raw in lines)
                if (raw.Trim().Equals(Stamp, StringComparison.OrdinalIgnoreCase)) { r.Lines.AddRange(lines); return r; }
            r.Lines.Add(Stamp);
            r.Changed = true;
            // First pass: what the merged keys hold, and whether the new key is already there.
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var carry = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in lines)
            {
                if (!Split(raw, out var key, out var val)) continue;
                present.Add(key);
                foreach (var m in Merged)
                {
                    if (!key.Equals(m.Old, StringComparison.OrdinalIgnoreCase)) continue;
                    if (SameValue(val, m.OldDefault)) continue;
                    if (!float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) continue;
                    if (!carry.TryGetValue(m.New, out var had) || f > had) carry[m.New] = f;
                }
            }
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in lines)
            {
                if (!Split(raw, out var key, out var val)) { r.Lines.Add(raw); continue; }

                if (Retired.TryGetValue(key, out var why))
                {
                    r.Lines.Add($"# no longer read since {(key.StartsWith("call_", StringComparison.OrdinalIgnoreCase) ? "0.2.0" : Version)} ({why}): {raw.Trim()}");
                    r.Notes.Add($"`{key} = {val}` is no longer read ({why}); commented out");
                    r.Changed = true;
                    foreach (var m in Merged)
                    {
                        if (!key.Equals(m.Old, StringComparison.OrdinalIgnoreCase)) continue;
                        if (present.Contains(m.New) || written.Contains(m.New) || !carry.TryGetValue(m.New, out var v)) continue;
                        written.Add(m.New);
                        var s = v.ToString("0.##", CultureInfo.InvariantCulture);
                        r.Lines.Add($"# degrees either side of straight ahead (left-right only) that count as in view: nothing is drawn for a source inside it. Carried over from {m.Old}.");
                        r.Lines.Add($"{m.New} = {s}");
                        r.Notes.Add($"`{m.New} = {s}` carried over from `{m.Old}`");
                    }
                    continue;
                }

                var bumped = false;
                foreach (var q in Quieter)
                {
                    if (!key.Equals(q.Key, StringComparison.OrdinalIgnoreCase) || !SameValue(val, q.Old)) continue;
                    r.Lines.Add($"{key} = {q.New}");
                    r.Notes.Add($"`{key}` was at the 0.2.0 default {q.Old}; now the {Version} default {q.New}");
                    r.Changed = true;
                    bumped = true;
                    break;
                }
                if (!bumped) r.Lines.Add(raw);
            }
            return r;
        }

        /// <summary>A <c>key = value</c> line (not a comment).</summary>
        public static bool Split(string raw, out string key, out string val)
        {
            key = val = null;
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') return false;
            var eq = line.IndexOf('=');
            if (eq <= 0) return false;
            key = line.Substring(0, eq).Trim();
            val = line.Substring(eq + 1).Trim();
            return true;
        }

        private static bool SameValue(string a, string b)
        {
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            if (float.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var fa) &&
                float.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var fb)) return Math.Abs(fa - fb) < 1e-4f;
            var ba = Bool(a); var bb = Bool(b);
            return ba != null && ba == bb;
        }

        private static bool? Bool(string v) => v.ToLowerInvariant() switch
        {
            "on" or "true" or "yes" or "1" => true,
            "off" or "false" or "no" or "0" => false,
            _ => null,
        };
    }
}
