// Console tests of VisualCues' pure parts (src/VisualCues), run without the game or Unity:
//   cd src/VisualCuesTest && dotnet.exe run -c Release
// Pass a settings.txt path to also print what the 0.3.0 migration makes of it (the file itself
// is only read).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VisualCues;
using VisualCues.Hud;

class Tests
{
    static int fails;

    static void Say(bool ok, string what)
    {
        if (!ok) fails++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
    }

    static void Near(float got, float want, string what) => Say(Math.Abs(got - want) < 0.01f, $"{what}: {got:0.###} (want {want:0.###})");

    static string Value(List<string> lines, string key)
    {
        foreach (var l in lines)
            if (SettingsMigration.Split(l, out var k, out var v) && k == key) return v;
        return null;
    }

    static int Main(string[] args)
    {
        // ---- bearings: + right, 180 behind (Unity: x right, z forward) ----
        Near(ViewMath.Bearing(0, 1, 1, 0), 90f, "right of forward");
        Near(ViewMath.Bearing(0, 1, -1, 0), -90f, "left of forward");
        Near(Math.Abs(ViewMath.Bearing(0, 1, 0, -1)), 180f, "behind");
        Near(ViewMath.Bearing(1, 0, 0, -1), 90f, "facing +x, -z is to the right");
        Near(ViewMath.Bearing(0, 1, 1, 1), 45f, "ahead-right");

        // ---- in view: left-right only, ceiling and overhead count as in view ----
        Say(ViewMath.InView(30f, 5f, 60f), "30 deg off, 60 deg view: in view (nothing drawn)");
        Say(ViewMath.InView(-59f, 12f, 60f), "-59 deg: in view");
        Say(!ViewMath.InView(90f, 5f, 60f), "right beside you: out of view (arc)");
        Say(!ViewMath.InView(180f, 5f, 60f), "behind: out of view (arc)");
        Say(ViewMath.InView(170f, 0.4f, 60f), "straight above you (on the ceiling, 0.4 m flat): in view");
        Say(ViewMath.InView(5f, 3f, 60f), "on the ceiling ahead (bearing 5): in view, whatever its height");
        Say(!ViewMath.InView(85f, 5f, 80f), "85 deg with view_angle 80: out of view");

        // ---- where the arc goes ----
        ViewMath.RingDirection(90f, out var x, out var y); Near(x, 1f, "right: ring x"); Near(y, 0f, "right: ring y");
        ViewMath.RingDirection(180f, out x, out y); Near(x, 0f, "behind: ring x"); Near(y, -1f, "behind: ring y (bottom)");
        ViewMath.RingDirection(-90f, out x, out y); Near(x, -1f, "left: ring x");
        ViewMath.RingDirection(135f, out x, out y); Say(x > 0 && y < 0, "behind-right: lower right of the ring");

        // ---- sectors: one arc per direction ----
        Say(ViewMath.Sector(90f) == 2, "90 -> sector 2 (right)");
        Say(ViewMath.Sector(180f) == 4 && ViewMath.Sector(-180f) == 4 && ViewMath.Sector(-170f) == 4, "+-180, -170 -> sector 4 (behind)");
        Say(ViewMath.Sector(-90f) == 6, "-90 -> sector 6 (left)");
        Say(ViewMath.Sector(135f) == 3 && ViewMath.Sector(-135f) == 5, "+-135 -> 3 / 5");
        Say(ViewMath.Sector(100f) == ViewMath.Sector(110f), "100 and 110 share an arc");
        Say(ViewMath.Sector(22f) == 0 && ViewMath.Sector(23f) == 1, "sector edges at 22.5");
        Say(ViewMath.SectorWord(5) == "behind-left", "sector 5 is behind-left");

        // ---- migration: a 0.2.0 file left at its defaults ----
        var defaults = new List<string>
        {
            "# VisualCues settings.", "noise_seen_angle = 40", "noise_facing_angle = 15", "noise_include_visible = off",
            "noise_max_markers = 8", "combat_flash_seconds = 4", "combat_end_seconds = 4", "handles = on",
            "teammate_downed = on", "sound_rules = on", "log_sounds = on", "hud_scale = 1", "hud_show_distance = on",
            "hud_ring_degrees = 24", "some_future_key = 7",
        };
        var r = SettingsMigration.Apply(defaults);
        Say(r.Changed && r.Lines[0] == SettingsMigration.Stamp, "0.2.0 defaults: changed, stamped");
        Say(Value(r.Lines, "view_angle") == null, "0.2.0 defaults: no view_angle carried over (the new default applies)");
        Say(Value(r.Lines, "noise_max_markers") == "2", "noise_max_markers 8 -> 2");
        Say(Value(r.Lines, "combat_flash_seconds") == "2" && Value(r.Lines, "combat_end_seconds") == "8", "combat 4/4 -> 2/8");
        Say(Value(r.Lines, "handles") == "off" && Value(r.Lines, "teammate_downed") == "off" && Value(r.Lines, "sound_rules") == "off" && Value(r.Lines, "log_sounds") == "off", "handles, teammate_downed, sound_rules, log_sounds -> off");
        Say(Value(r.Lines, "hud_scale") == null && r.Lines.Any(l => l.StartsWith("# no longer read") && l.Contains("hud_scale = 1")), "hud_scale commented out");
        Say(Value(r.Lines, "noise_seen_angle") == null && Value(r.Lines, "noise_include_visible") == null && Value(r.Lines, "hud_show_distance") == null, "retired keys commented out");
        Say(Value(r.Lines, "hud_ring_degrees") == "24" && Value(r.Lines, "some_future_key") == "7", "kept and unknown keys left as they are");
        Say(r.Lines[1] == "# VisualCues settings.", "comments kept");

        // ---- migration: values the player chose ----
        var chosen = new List<string> { "# DEAF PRESET", "noise_seen_angle = 80", "noise_facing_angle = 80", "noise_max_markers = 2", "combat_flash_seconds = 3", "sound_rules = off", "handles = on" };
        r = SettingsMigration.Apply(chosen);
        Say(Value(r.Lines, "view_angle") == "80", "chosen seen/facing angle 80 -> view_angle 80");
        Say(r.Lines.Count(l => SettingsMigration.Split(l, out var k, out _) && k == "view_angle") == 1, "view_angle written once");
        Say(Value(r.Lines, "noise_max_markers") == "2" && Value(r.Lines, "combat_flash_seconds") == "3", "chosen values kept");
        Say(Value(r.Lines, "handles") == "off", "handles at the old default on -> off");
        var bigger = SettingsMigration.Apply(new List<string> { "noise_seen_angle = 40", "noise_facing_angle = 70" });
        Say(Value(bigger.Lines, "view_angle") == "70", "only the changed angle carries over (facing 70, seen at default 40)");
        var already = SettingsMigration.Apply(new List<string> { "view_angle = 50", "noise_seen_angle = 90" });
        Say(Value(already.Lines, "view_angle") == "50" && already.Lines.Count(l => l.StartsWith("view_angle")) == 1, "an existing view_angle wins");

        // ---- migration runs once ----
        var again = SettingsMigration.Apply(r.Lines);
        Say(!again.Changed && again.Lines.SequenceEqual(r.Lines), "second run changes nothing");
        var later = new List<string>(r.Lines) { "combat_end_seconds = 4" };
        Say(Value(SettingsMigration.Apply(later).Lines, "combat_end_seconds") == "4", "a value set back to an old default after the migration stays");

        if (args.Length > 0 && File.Exists(args[0]))
        {
            var real = SettingsMigration.Apply(File.ReadAllLines(args[0]));
            Console.WriteLine();
            Console.WriteLine($"---- {args[0]} migrated (changed: {real.Changed}) ----");
            foreach (var n in real.Notes) Console.WriteLine("note: " + n);
            Console.WriteLine();
            foreach (var l in real.Lines) if (l.Length > 0 && l[0] != '#' || l.StartsWith("# no longer") || l.StartsWith("# settings version")) Console.WriteLine(l);
            Say(!SettingsMigration.Apply(real.Lines).Changed, "the migrated real file is stable");
        }

        Console.WriteLine(fails == 0 ? "\nALL PASS" : $"\n{fails} FAILED");
        return fails == 0 ? 0 : 1;
    }
}
