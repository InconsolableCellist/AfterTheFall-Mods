using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CustomAvatars
{
    public enum HandAnchor { Palm, Wrist }
    public enum FirstPersonBody { Arms, Limbs, Full }
    public enum GloveHide { Patch, Material, Blocker, Off }
    public enum OutlineMode { Off, Game }

    /// <summary>
    /// One snapshot of settings.txt. A new one is made on every reload. Fields without a key in
    /// settings.txt (since 0.8.0) are fixed at the values the earlier versions settled on.
    /// </summary>
    public sealed class ModSettings
    {
        // ---- the player section
        public string Avatar = "auto";
        /// <summary>Your avatar on (F3 toggles). Off: fully vanilla on this PC, and peers are told "no avatar".</summary>
        public bool Enabled = true;
        public bool Overlay = true;
        /// <summary>Network sync with other players who have the mod.</summary>
        public bool Net = true;
        /// <summary>0 = the avatar's own hand size, 1 = the glove's; between blends the scale factor.</summary>
        public float HandFitAmount = 0f;
        public bool HandFit => HandFitAmount > 1e-4f;
        public FirstPersonBody FirstPersonBody = FirstPersonBody.Full;
        /// <summary>The face tracking keys (Face/FaceSettings.cs).</summary>
        public CustomAvatars.Face.FaceSettings Face = new CustomAvatars.Face.FaceSettings();

        // ---- the advanced section
        public bool FirstPerson = true;
        public float Scale = 1f;
        public bool SpringBones = true;
        public bool MirrorCorrection = true;
        public GloveHide GloveHiding = GloveHide.Patch;
        public bool HideGloves => GloveHiding != GloveHide.Off;
        public bool FingerPose = true;
        public bool HideHead = true;
        public bool TposeRebind = true;
        /// <summary>The game's see-through outline of another player who wears an avatar: off, or the game's own (vanilla shape).</summary>
        public OutlineMode OthersOutline = OutlineMode.Off;
        /// <summary>Metres from the camera within which another player's avatar gets fingers, mirror correction and spring bones.</summary>
        public float OthersDetailDistance = 8f;
        /// <summary>Your own avatar's skinned meshes update while no camera sees them (the mirror needs it).</summary>
        public bool UpdateWhenOffscreen = true;
        /// <summary>Face frames per second sent to peers; hard cap 20.</summary>
        public int NetFaceHz = 15;
        public bool NetSelfTest = true;
        /// <summary>Clears the network crash guard once at startup (Net/NetGuard.cs); written back to off.</summary>
        public bool NetRearm;
        public bool LogVerbose;
        /// <summary>The diagnostic lines on the desktop panel.</summary>
        public bool OverlayDetail;

        // ---- fixed since 0.8.0 (no key): what the earlier versions' defaults settled on
        public readonly bool HideVanilla = true;
        public readonly bool OthersHideVanilla = true;
        public readonly bool OthersUpdateWhenOffscreen = false;
        public readonly bool RenderCallback = true;
        public readonly float LocalHeadRadius = 0.3f;
        public readonly float HandRoll = 0f;
        public readonly float ForearmTwist = 0.5f;
        public readonly float[] Onnr = { 1f, 0.5f, 0.5f, 0.5f };
        public readonly float BuildBudgetMs = 4f;
        public readonly float FpKeepWeight = 0.5f;
        public readonly HandAnchor HandAnchor = HandAnchor.Palm;
        public readonly float ArmStretch = 0f;
        public readonly bool HandLock = true;
        public readonly float HandReachSlack = 0.05f;

        public string Describe() => DescribeBody() + ", " + Face.Describe();

        private string DescribeBody() =>
            $"avatar={Avatar}, enabled={OnOff(Enabled)}, overlay={OnOff(Overlay)}, net={OnOff(Net)}, hand_fit={F(HandFitAmount)}, first_person_body={FirstPersonBody.ToString().ToLowerInvariant()}, " +
            $"first_person={OnOff(FirstPerson)}, scale={F(Scale)}, spring_bones={OnOff(SpringBones)}, mirror_correction={OnOff(MirrorCorrection)}, hide_gloves={OnOff(HideGloves)}, finger_pose={OnOff(FingerPose)}, hide_head={OnOff(HideHead)}, " +
            $"tpose_rebind={OnOff(TposeRebind)}, player_outline={OthersOutline.ToString().ToLowerInvariant()}, detail_distance={F(OthersDetailDistance)}, update_when_offscreen={OnOff(UpdateWhenOffscreen)}, " +
            $"net_face_hz={NetFaceHz}, net_selftest={OnOff(NetSelfTest)}, net_rearm={OnOff(NetRearm)}, log_verbose={OnOff(LogVerbose)}, overlay_detail={OnOff(OverlayDetail)}";

        /// <summary>The settings whose change needs the avatar instances rebuilt.</summary>
        public string RebuildKey() => $"{Avatar}|{F(Scale)}|{UpdateWhenOffscreen}";

        private static string OnOff(bool b) => b ? "on" : "off";
        public static string F(float f) => f.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Reads UserData/CustomAvatars/settings.txt and re-reads it when its timestamp changes.
    /// MelonPreferences are not used because the game overwrites them on quit. The same
    /// mechanism as AtfAvatarProbe's settings.
    /// </summary>
    public static class Settings
    {
        private const float PollInterval = 2f;

        public static ModSettings Current { get; private set; } = new ModSettings();

        public static string FilePath => Path.Combine(ModLog.OutputDir, "settings.txt");

        private static DateTime _stamp = DateTime.MinValue;
        private static float _nextPoll;

        private const string PlayerFile =
@"# CustomAvatars settings. Saved changes are picked up within two seconds, also while the game runs.
# Lines are key = value. A line starting with # is a comment. The defaults need no editing.

# Which avatar to wear: its file name in the Avatars folder without .navatar, or auto (the first
# by name). F2 steps to the next file.
avatar = auto

# Your avatar on or off. Off is the plain game on this PC, and other players see your normal
# body. F3 switches it.
enabled = on

# The small text panel at the top left of the desktop window (on or off).
overlay = on

# Show your avatar to other players who have this mod, and theirs to you (on or off). Nothing
# is ever sent in the hub, and a player without the mod gets only a tiny hello.
net = on
" + CustomAvatars.Face.FaceSettings.PlayerText + @"
# Your avatar's hands toward the size of the game's gloves, 0 to 1: 0 keeps the avatar's own hand
# size, 1 makes them the size of the gloves.
hand_fit = 0

# What of your avatar you see when you look down: arms, limbs (arms and legs) or full
# (everything but the head).
first_person_body = full
";

        private const string AdvancedFile =
@"
# ---------------------------------------------------------------------------------------------
# Advanced: normally leave these alone.
# ---------------------------------------------------------------------------------------------

# Show your avatar in first person at all (on or off). Off leaves only the mirror.
first_person = on

# Extra size factor on top of matching the avatar's head height to the game body's (1 = none).
scale = 1

# Tails, ears and hair swing (the avatar's PhysBones from the export), on or off.
spring_bones = on

# At the mirror, bend your avatar's arms and legs so its wrists and ankles land on the game's.
mirror_correction = on

# Hide the game's gloves while your avatar's own hands stand in for them (on or off).
hide_gloves = on

# Copy the game's finger pose onto your avatar's fingers (on or off).
finger_pose = on

# Shrink your avatar's head in first person so it does not block the view (on or off).
hide_head = on

# Hold a T-pose (arms straight out at shoulder height) for 1.5 seconds to rebuild your avatar.
tpose_rebind = on

# The game's see-through outline of a teammate who wears an avatar (behind a wall, downed far
# away): off, or game (the game's own outline, in the normal body's shape).
player_outline = off

# Other players' avatars farther than this from you, in metres, or out of view, skip their
# finger pose, spring bones and mirror correction.
detail_distance = 8

# Let your own avatar's meshes update while no camera sees them (the mirror needs it).
update_when_offscreen = on

# Face frames per second sent to other players while your face tracking runs (1 to 20).
net_face_hz = 15

# In a mission you lead, before anyone joins, one tiny echo to your own PC's server checks that
# the game carries the mod's messages (on or off).
net_selftest = on

# If the game ever crashed inside the mod's network code, networking stays off at the next start.
# Set this to on (or delete net-crash-guard.txt) to try again; it goes back to off by itself.
net_rearm = off

# More detail in the session log (on or off), and on the panel (on or off).
log_verbose = off

overlay_detail = off
" + CustomAvatars.Face.FaceSettings.AdvancedText;

        private const string DefaultFile = PlayerFile + AdvancedFile;

        /// <summary>Keys earlier versions wrote that 0.8.0 no longer reads; ignored with one line.</summary>
        private static readonly HashSet<string> Removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "targets", "others", "others_max_files", "others_max_avatars", "others_hide_vanilla", "others_update_when_offscreen",
            "net_loopback", "render_callback", "hide_vanilla", "local_head_radius", "hand_roll", "forearm_twist", "onnr",
            "build_budget_ms", "fp_keep_weight", "hand_anchor", "arm_stretch", "hand_lock", "hand_reach_slack", "settings_version",
        };

        /// <summary>Returns true when the settings changed.</summary>
        public static bool Poll(float now, bool force = false)
        {
            if (!force && now < _nextPoll) return false;
            _nextPoll = now + PollInterval;

            try
            {
                if (!File.Exists(FilePath))
                {
                    Directory.CreateDirectory(ModLog.OutputDir);
                    File.WriteAllText(FilePath, DefaultFile, Encoding.UTF8);
                    ModLog.Line($"- {ModLog.Stamp} wrote the default settings file `{FilePath}`");
                }

                var stamp = File.GetLastWriteTimeUtc(FilePath);
                if (stamp == _stamp) return false;
                _stamp = stamp;

                var previous = Current;
                var problems = new List<string>();
                UpgradeOldFile(problems);
                var next = Parse(File.ReadAllLines(FilePath), problems);
                Current = next;

                AppendMissingKeys(problems);
                var described = next.Describe();
                ModLog.Headline($"{ModLog.Stamp} settings loaded from settings.txt: {described}");
                for (var i = 0; i < problems.Count; i++) ModLog.Line($"  - settings problem: {problems[i]}");
                return previous.Describe() != described;
            }
            catch (Exception e)
            {
                ModLog.Fail("reading settings.txt", e);
                return false;
            }
        }

        /// <summary>
        /// Sets one key in settings.txt to <paramref name="value"/>: the first line that sets it is
        /// replaced, or the line is added at the end. Everything else in the file stays.
        /// </summary>
        public static void Write(string key, string value)
        {
            try
            {
                var lines = File.Exists(FilePath) ? new List<string>(File.ReadAllLines(FilePath)) : new List<string>();
                var done = false;
                for (var i = 0; i < lines.Count && !done; i++)
                {
                    var t = lines[i].Trim();
                    if (t.StartsWith("#")) continue;
                    var eq = t.IndexOf('=');
                    if (eq <= 0 || !string.Equals(t.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase)) continue;
                    lines[i] = $"{key} = {value}";
                    done = true;
                }
                if (!done) lines.Add($"{key} = {value}");
                File.WriteAllLines(FilePath, lines, new UTF8Encoding(false));
            }
            catch (Exception e) { ModLog.Fail($"writing {key} to settings.txt", e); }
        }

        /// <summary>
        /// A file written before 0.8.0 (no `enabled` key) is rewritten in the new layout: the values of
        /// the keys 0.8.0 still reads are carried over, `targets = off` becomes `enabled = off`,
        /// `others_outline` and `others_detail_distance` become `player_outline` and
        /// `detail_distance`. The old file is kept as settings-before-0.8.txt.
        /// </summary>
        private static void UpgradeOldFile(List<string> problems)
        {
            try
            {
                var lines = File.ReadAllLines(FilePath);
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in lines)
                {
                    var t = raw.Trim();
                    if (t.Length == 0 || t.StartsWith("#")) continue;
                    var eq = t.IndexOf('=');
                    if (eq > 0) values[t.Substring(0, eq).Trim()] = t.Substring(eq + 1).Trim();
                }
                if (values.ContainsKey("enabled") || values.Count == 0) return;
                if (values.TryGetValue("targets", out var targets) && targets.Equals("off", StringComparison.OrdinalIgnoreCase)) values["enabled"] = "off";
                if (values.TryGetValue("others_outline", out var outline)) values["player_outline"] = outline.Equals("game", StringComparison.OrdinalIgnoreCase) ? "game" : "off";
                if (values.TryGetValue("others_detail_distance", out var dd)) values["detail_distance"] = dd;
                if (values.TryGetValue("hide_gloves", out var hg)) values["hide_gloves"] = hg.Equals("off", StringComparison.OrdinalIgnoreCase) ? "off" : "on";
                var output = new List<string>();
                foreach (var l in DefaultFile.Replace("\r\n", "\n").Split('\n'))
                {
                    var t = l.Trim();
                    var eq = t.IndexOf('=');
                    if (!t.StartsWith("#") && eq > 0 && values.TryGetValue(t.Substring(0, eq).Trim(), out var v)) output.Add($"{t.Substring(0, eq).Trim()} = {v}");
                    else output.Add(l);
                }
                File.Copy(FilePath, Path.Combine(ModLog.OutputDir, "settings-before-0.8.txt"), true);
                File.WriteAllLines(FilePath, output, new UTF8Encoding(false));
                problems.Add("settings.txt was written by an older version: rewritten in the 0.8.0 layout with your values carried over (the old file is settings-before-0.8.txt)");
            }
            catch (Exception e) { problems.Add($"could not rewrite the old settings.txt: {e.GetType().Name}: {e.Message}"); }
        }

        /// <summary>
        /// Adds to settings.txt the keys a newer version of the mod knows and the file lacks,
        /// each with its comment and default value, so a file written by an older version shows
        /// every setting. Nothing already in the file is changed.
        /// </summary>
        private static void AppendMissingKeys(List<string> problems)
        {
            try
            {
                var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in File.ReadAllLines(FilePath))
                {
                    var line = raw.Trim().TrimStart('#').Trim();
                    var eq = line.IndexOf('=');
                    if (eq > 0 && !raw.Trim().StartsWith("#")) present.Add(line.Substring(0, eq).Trim());
                }
                var add = new StringBuilder();
                var added = new List<string>();
                foreach (var block in DefaultFile.Replace("\r\n", "\n").Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string key = null;
                    foreach (var l in block.Split('\n'))
                    {
                        var t = l.Trim();
                        if (t.Length == 0 || t.StartsWith("#")) continue;
                        var eq = t.IndexOf('=');
                        if (eq > 0) key = t.Substring(0, eq).Trim();
                    }
                    if (key == null || present.Contains(key)) continue;
                    add.Append("\n").Append(block.TrimEnd()).Append("\n");
                    added.Add(key);
                }
                if (added.Count == 0) return;
                File.AppendAllText(FilePath, add.ToString(), Encoding.UTF8);
                problems.Add($"added the settings this version knows and the file lacked, with their defaults: {string.Join(", ", added)}");
            }
            catch (Exception e) { problems.Add($"could not add the missing settings to settings.txt: {e.GetType().Name}: {e.Message}"); }
        }

        private static ModSettings Parse(string[] lines, List<string> problems)
        {
            var s = new ModSettings();
            var ignored = new List<string>();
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
                    case "avatar":
                        s.Avatar = value.Length == 0 ? "auto" : value;
                        if (s.Avatar.EndsWith(".navatar", StringComparison.OrdinalIgnoreCase)) s.Avatar = s.Avatar.Substring(0, s.Avatar.Length - 8);
                        break;
                    case "enabled": s.Enabled = Bool(value, true, key, problems); break;
                    case "overlay": s.Overlay = Bool(value, true, key, problems); break;
                    case "net": s.Net = Bool(value, true, key, problems); break;
                    case "hand_fit":
                        if (lower == "scale" || lower == "on") s.HandFitAmount = 1f;
                        else if (lower == "off") s.HandFitAmount = 0f;
                        else s.HandFitAmount = Float(value, 0f, 0f, 1f, key, problems);
                        break;
                    case "first_person_body":
                        if (lower == "arms") s.FirstPersonBody = FirstPersonBody.Arms;
                        else if (lower == "limbs") s.FirstPersonBody = FirstPersonBody.Limbs;
                        else if (lower == "full") s.FirstPersonBody = FirstPersonBody.Full;
                        else problems.Add($"first_person_body `{value}` is not arms, limbs or full; using full");
                        break;
                    case "first_person": s.FirstPerson = Bool(value, true, key, problems); break;
                    case "scale": s.Scale = Float(value, s.Scale, 0.1f, 10f, key, problems); break;
                    case "spring_bones": s.SpringBones = Bool(value, true, key, problems); break;
                    case "mirror_correction": s.MirrorCorrection = Bool(value, true, key, problems); break;
                    case "hide_gloves":
                        // patch, material and blocker were the 0.4.0 to 0.7.x modes; only the patch is left.
                        s.GloveHiding = lower == "off" ? GloveHide.Off : GloveHide.Patch;
                        if (lower != "off" && lower != "on" && lower != "patch") problems.Add($"hide_gloves `{value}` is on or off since 0.8.0; using on");
                        break;
                    case "finger_pose": s.FingerPose = Bool(value, true, key, problems); break;
                    case "hide_head": s.HideHead = Bool(value, true, key, problems); break;
                    case "tpose_rebind": s.TposeRebind = Bool(value, true, key, problems); break;
                    case "player_outline":
                    case "others_outline":
                        if (lower == "game") s.OthersOutline = OutlineMode.Game;
                        else if (lower == "off") s.OthersOutline = OutlineMode.Off;
                        else problems.Add($"{key} `{value}` is not off or game; using off");
                        break;
                    case "detail_distance":
                    case "others_detail_distance": s.OthersDetailDistance = Float(value, s.OthersDetailDistance, 0f, 1000f, key, problems); break;
                    case "update_when_offscreen": s.UpdateWhenOffscreen = Bool(value, true, key, problems); break;
                    case "net_face_hz": s.NetFaceHz = (int)Float(value, s.NetFaceHz, 1f, 20f, key, problems); break;
                    case "net_selftest": s.NetSelfTest = Bool(value, true, key, problems); break;
                    case "net_rearm": s.NetRearm = Bool(value, false, key, problems); break;
                    case "log_verbose": s.LogVerbose = Bool(value, false, key, problems); break;
                    case "overlay_detail": s.OverlayDetail = Bool(value, false, key, problems); break;
                    default:
                        if (CustomAvatars.Face.FaceSettings.TryParse(s.Face, key, value, problems)) break;
                        if (Removed.Contains(key)) ignored.Add(key);
                        else problems.Add($"unknown key `{key}` on line {n + 1}; ignored");
                        break;
                }
            }
            if (ignored.Count > 0) problems.Add($"ignored {ignored.Count} keys that this version no longer uses: {string.Join(", ", ignored)}");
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
