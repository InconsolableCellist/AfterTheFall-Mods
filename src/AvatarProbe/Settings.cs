using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AtfAvatarProbe
{
    public enum TargetMode { Self, All, Off }

    /// <summary>One snapshot of the settings file. A new one is made on every reload.</summary>
    public sealed class ProbeSettings
    {
        public TargetMode Targets = TargetMode.Self;
        public string Shader = "auto";
        public int LayerOverride = -1;          // -1: the vanilla body's current layer
        public bool HideVanilla = true;
        public bool PlaceAtRender;              // false: place in OnLateUpdate
        public bool RenderCallback = true;
        public bool SkinnedTest = true;
        public bool SelfTests = true;
        public bool BundleTest;                 // off: a refused bundle makes Unity log an error
        public float JointSize = 0.04f;
        public float LinkWidth = 0.015f;
        public float LocalHeadRadius = 0.3f;

        public string Describe() =>
            $"targets={Targets.ToString().ToLowerInvariant()}, shader={Shader}, layer={(LayerOverride < 0 ? "body" : LayerOverride.ToString())}, " +
            $"hide_vanilla={OnOff(HideVanilla)}, place={(PlaceAtRender ? "render" : "lateupdate")}, render_callback={OnOff(RenderCallback)}, " +
            $"skinned_test={OnOff(SkinnedTest)}, self_tests={OnOff(SelfTests)}, bundle_test={OnOff(BundleTest)}, joint_size={F(JointSize)}, link_width={F(LinkWidth)}, " +
            $"local_head_radius={F(LocalHeadRadius)}";

        private static string OnOff(bool b) => b ? "on" : "off";
        private static string F(float f) => f.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Reads UserData/AtfAvatarProbe/settings.txt and re-reads it when its timestamp changes.
    /// MelonPreferences are not used because the game overwrites them on quit.
    /// </summary>
    public static class Settings
    {
        private const float PollInterval = 2f;

        public static ProbeSettings Current { get; private set; } = new ProbeSettings();

        public static string FilePath => Path.Combine(ProbeLog.OutputDir, "settings.txt");

        private static DateTime _stamp = DateTime.MinValue;
        private static float _nextPoll;

        private const string DefaultFile =
@"# AtfAvatarProbe settings. Saved changes are picked up within two seconds, also while the game runs.
# Lines are key = value. A line starting with # is a comment.

# Which bodies get a figure: self (your own body, seen in the hub mirror), all (every body;
# meant for a solo mission with AI companions, not the hub), off (no figures).
targets = self

# Shader for the figure: auto (the first shader that passed the shader audit, by the order in
# the README), or an exact shader name, which is used even if the audit saw it fail.
shader = auto

# Layer for the figure: body (the vanilla body's current layer) or a number from 0 to 31.
layer = body

# Hide the vanilla body while its figure exists (on or off).
hide_vanilla = on

# When the figure is moved to the pose: lateupdate, or render (just before a camera renders).
place = lateupdate

# Listen to the render pipeline's camera callback, to log the culling mask each camera really
# renders with and to measure lag. Turn off if the game crashes after the line about it.
render_callback = on

# A small waving flag above the figure's head, drawn by a SkinnedMeshRenderer (on or off).
skinned_test = on

# The two one-off self-tests a few seconds after the first scene settles (on or off).
self_tests = on

# The foreign-bundle part of the self-tests: load the first *.avatar file in this folder.
# Off by default. If the game refuses the bundle, Unity writes an error to its own log, and
# the game uploads its errors to Sentry. Turn on only if that is acceptable.
bundle_test = off

# Size of the figure's pieces in metres, before the body's own scale.
joint_size = 0.04
link_width = 0.015

# How the local body is recognised: active, with its head bone within this distance of the
# camera (metres). Once chosen it is kept while its head stays within twice this distance.
local_head_radius = 0.3
";

        /// <summary>Returns true when the settings changed.</summary>
        public static bool Poll(float now, bool force = false)
        {
            if (!force && now < _nextPoll) return false;
            _nextPoll = now + PollInterval;

            try
            {
                if (!File.Exists(FilePath))
                {
                    Directory.CreateDirectory(ProbeLog.OutputDir);
                    File.WriteAllText(FilePath, DefaultFile, Encoding.UTF8);
                    ProbeLog.Line($"- {ProbeLog.Stamp} wrote the default settings file `{FilePath}`");
                }

                var stamp = File.GetLastWriteTimeUtc(FilePath);
                if (stamp == _stamp) return false;
                _stamp = stamp;

                var previous = Current;
                var problems = new List<string>();
                var next = Parse(File.ReadAllLines(FilePath), problems);
                Current = next;

                var described = next.Describe();
                ProbeLog.Headline($"{ProbeLog.Stamp} settings loaded from settings.txt: {described}");
                for (var i = 0; i < problems.Count; i++) ProbeLog.Line($"  - settings problem: {problems[i]}");
                return previous.Describe() != described;
            }
            catch (Exception e)
            {
                ProbeLog.Fail("reading settings.txt", e);
                return false;
            }
        }

        private static ProbeSettings Parse(string[] lines, List<string> problems)
        {
            var s = new ProbeSettings();
            for (var n = 0; n < lines.Length; n++)
            {
                var line = lines[n].Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) { problems.Add($"line {n + 1} has no `=`: `{line}`"); continue; }
                var key = line.Substring(0, eq).Trim().ToLowerInvariant();
                var value = line.Substring(eq + 1).Trim();
                var lower = value.ToLowerInvariant();

                switch (key)
                {
                    case "targets":
                        if (lower == "self") s.Targets = TargetMode.Self;
                        else if (lower == "all") s.Targets = TargetMode.All;
                        else if (lower == "off") s.Targets = TargetMode.Off;
                        else problems.Add($"targets `{value}` is not self, all or off; using self");
                        break;
                    case "shader":
                        s.Shader = value.Length == 0 ? "auto" : value;
                        break;
                    case "layer":
                        if (lower == "body") s.LayerOverride = -1;
                        else if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var layer) && layer >= 0 && layer < 32) s.LayerOverride = layer;
                        else problems.Add($"layer `{value}` is not body or 0 to 31; using body");
                        break;
                    case "hide_vanilla": s.HideVanilla = Bool(value, true, key, problems); break;
                    case "render_callback": s.RenderCallback = Bool(value, true, key, problems); break;
                    case "skinned_test": s.SkinnedTest = Bool(value, true, key, problems); break;
                    case "self_tests": s.SelfTests = Bool(value, true, key, problems); break;
                    case "bundle_test": s.BundleTest = Bool(value, false, key, problems); break;
                    case "place":
                        if (lower == "lateupdate") s.PlaceAtRender = false;
                        else if (lower == "render") s.PlaceAtRender = true;
                        else problems.Add($"place `{value}` is not lateupdate or render; using lateupdate");
                        break;
                    case "joint_size": s.JointSize = Float(value, s.JointSize, 0.001f, 1f, key, problems); break;
                    case "link_width": s.LinkWidth = Float(value, s.LinkWidth, 0.001f, 1f, key, problems); break;
                    case "local_feet_radius": problems.Add("local_feet_radius is no longer used: the local body is recognised by its head bone and the mirror layer"); break;
                    case "local_head_radius": s.LocalHeadRadius = Float(value, s.LocalHeadRadius, 0.05f, 5f, key, problems); break;
                    default: problems.Add($"unknown key `{key}` on line {n + 1}"); break;
                }
            }
            return s;
        }

        private static bool Bool(string value, bool fallback, string key, List<string> problems)
        {
            var v = value.ToLowerInvariant();
            if (v == "on" || v == "true" || v == "yes" || v == "1") return true;
            if (v == "off" || v == "false" || v == "no" || v == "0") return false;
            problems.Add($"{key} `{value}` is not on or off; using {(fallback ? "on" : "off")}");
            return fallback;
        }

        private static float Float(string value, float fallback, float min, float max, string key, List<string> problems)
        {
            if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f >= min && f <= max) return f;
            problems.Add($"{key} `{value}` is not a number from {min} to {max}; using {fallback}");
            return fallback;
        }
    }
}
