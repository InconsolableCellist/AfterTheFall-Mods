using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

namespace CustomAvatars
{
    /// <summary>
    /// A small panel at the top left of the desktop window (IMGUI: the desktop window only, not
    /// the headset): your avatar, the two keys, the other players who have the mod, and a warning
    /// when something needs you. The keys: F2 next avatar, F3 avatar on/off. Both write the new
    /// value into settings.txt, so it stays. overlay_detail = on adds the diagnostic lines.
    /// </summary>
    public static class Overlay
    {
        private const int Width = 420, Pad = 8, LineHeight = 19;

        public static void Keys()
        {
            if (!Hotkeys.BeginFrame()) return;
            if (Hotkeys.Down(Key.F2)) NextAvatar();
            if (Hotkeys.Down(Key.F3))
            {
                var on = !Settings.Current.Enabled;
                ModLog.Headline($"{ModLog.Stamp} F3: your avatar {(on ? "on" : "off")}");
                Set("enabled", on ? "on" : "off");
            }
        }

        private static void Set(string key, string value)
        {
            ModLog.Line($"- {ModLog.Stamp} key: {key} = {value}");
            Settings.Write(key, value);
            Core.Instance?.ReloadSettings();
        }

        private static void NextAvatar()
        {
            try
            {
                var files = Directory.GetFiles(AvatarSource.AvatarsDir, "*" + AvatarSource.Extension)
                                     .Select(Path.GetFileNameWithoutExtension).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                if (files.Count == 0) { ModLog.Line($"- {ModLog.Stamp} F2: no avatar files in `{AvatarSource.AvatarsDir}`"); return; }
                var current = AvatarSource.FilePath != null ? Path.GetFileNameWithoutExtension(AvatarSource.FilePath) : Settings.Current.Avatar;
                var i = files.FindIndex(f => string.Equals(f, current, StringComparison.OrdinalIgnoreCase));
                var next = files[(i + 1) % files.Count];
                ModLog.Line($"- {ModLog.Stamp} F2: next avatar `{next}` ({files.Count} files)");
                Settings.Write("avatar", next);
                // F2 while the avatar is off puts it on, with the next file.
                if (!Settings.Current.Enabled) Settings.Write("enabled", "on");
                Core.Instance?.ReloadSettings();
            }
            catch (Exception e) { ModLog.Fail("F2: choosing the next avatar", e); }
        }

        public static void Draw()
        {
            if (!Settings.Current.Overlay) return;
            var lines = Lines();
            var rect = new Rect(Pad, Pad, Width, Pad * 2 + lines.Count * LineHeight);
            GUI.Box(rect, "");
            var y = rect.y + Pad;
            foreach (var line in lines)
            {
                GUI.Label(new Rect(rect.x + Pad, y, Width - Pad * 2, LineHeight + 4), line);
                y += LineHeight;
            }
        }

        private static string Cut(string t, int n) => t == null ? "" : t.Length <= n ? t : t.Substring(0, n) + "...";

        /// <summary>What the panel says. Public for the status page.</summary>
        public static List<string> Lines()
        {
            var s = Settings.Current;
            var lines = new List<string> { $"CustomAvatars {Core.Version}", $"Avatar: {AvatarLine()}", "F2 next avatar    F3 avatar on/off" };
            try { lines.AddRange(Net.NetSync.PeerLines()); } catch { }
            foreach (var w in Warnings()) lines.Add("! " + w);
            if (s.OverlayDetail)
            {
                lines.Add("");
                lines.Add($"First person: {(s.FirstPerson ? Cut(FirstPerson.StateLine, 50) : "off")}, body {s.FirstPersonBody.ToString().ToLowerInvariant()}");
                lines.Add($"Hands: {Cut(FirstPerson.HandsSummary, 60)}");
                lines.Add($"Gloves: {(s.HideGloves ? Cut(GloveRenderPatch.State, 50) : "shown (hide_gloves = off)")}");
                lines.Add($"Mirror avatar: {(Bodies.Local?.Avatar != null ? (Bodies.Local.Avatar.Shown ? "shown" : "built, hidden") : "none")}; other players' avatars: {Bodies.OthersWearing}");
                lines.Add(Cut(Face.FaceTracking.OverlayLine, 70));
                lines.Add(Cut(Net.NetSync.OverlayLine, 90));
                lines.Add($"Mod time: {Perf.AverageMs:0.00} ms per frame, worst {Perf.WorstMs:0.00} ms");
                lines.Add($"Keys: {Hotkeys.State}");
            }
            return lines;
        }

        private static string AvatarLine()
        {
            if (!Settings.Current.Enabled) return "off";
            var name = AvatarLibrary.WornName ?? (Settings.Current.Avatar == "auto" ? "" : Settings.Current.Avatar);
            switch (AvatarSource.State)
            {
                case AvatarSource.Stage.Ready: return Cut(name, 48);
                case AvatarSource.Stage.Reading:
                case AvatarSource.Stage.Building:
                case AvatarSource.Stage.NotStarted: return $"loading {Cut(name, 40)}";
                case AvatarSource.Stage.NoFile: return "none (no avatar file found)";
                default: return $"{Cut(name, 40)} (failed)";
            }
        }

        private static IEnumerable<string> Warnings()
        {
            if (AvatarSource.State == AvatarSource.Stage.NoFile && Settings.Current.Enabled)
                yield return Cut($"No avatar: put a .navatar file in UserData\\CustomAvatars\\Avatars", 70);
            if (AvatarSource.State == AvatarSource.Stage.Failed && Settings.Current.Enabled)
                yield return Cut($"Your avatar failed to load: {AvatarSource.StateText}", 80);
            var net = Net.NetSync.Warning;
            if (net != null) yield return net;
        }
    }
}
