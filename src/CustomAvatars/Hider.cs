using System;
using System.Collections.Generic;
using System.Text;
using AtfAvatarProbe;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// Hides the game's two local gloves with the game's own switch,
    /// <c>PosableHandBehaviour.AddHandHiddenBlocker(object)</c>, while the first-person avatar's
    /// hands stand in for them, and takes the blocker off again with
    /// <c>RemoveHandHiddenBlocker</c>. The blocker is one object this mod keeps for the session.
    ///
    /// This is the one new write to a game object in this step and its side effects are unknown,
    /// so every state value is logged before and after the first call and once a second for ten
    /// seconds, and the hand's pose is watched: if the finger matrices and the hand object stop
    /// changing for a second while the controller moves, the hidden hand has frozen, the blocker
    /// comes off, and it stays off for the rest of the session.
    /// </summary>
    public static class Hider
    {
        private static Il2CppSystem.Object _blocker;
        private static readonly HashSet<int> Blocked = new HashSet<int>();
        private static readonly Dictionary<int, Glove> BlockedGloves = new Dictionary<int, Glove>();

        public static bool DisabledForSession { get; private set; }
        public static string DisabledWhy { get; private set; } = "";
        public static string StateLine { get; private set; } = "the gloves have not been hidden";
        public static string UpdatesLine { get; private set; } = "not watched yet";
        public static int Adds, Removes;

        private static float _firstAddAt = -1f;
        private static float _nextStateLog;
        private static int _stateLogs;
        private static bool _loggedNextFrame;

        // The frozen-pose watch, per glove.
        private sealed class Watch
        {
            public float WindowStart;
            public Vector3 ControllerAtStart;
            public bool PoseChangedSinceHidden, MoveChangedSinceHidden;
            public string LastPattern = "";
            public int Windows;
        }
        private static readonly Dictionary<int, Watch> Watches = new Dictionary<int, Watch>();

        public static bool IsBlocked(Glove g) => g != null && Blocked.Contains(g.Id);

        /// <summary>
        /// Per frame: hides or shows each glove. <paramref name="wantLeft"/> and
        /// <paramref name="wantRight"/> say whether the avatar's own hand of that side is shown.
        /// </summary>
        public static void Apply(bool wantLeft, bool wantRight)
        {
            var mode = Settings.Current.GloveHiding;
            var allowed = mode != GloveHide.Off && Gloves.ModuleAgrees;
            if (mode != _lastMode)
            {
                ModLog.Line($"- {ModLog.Stamp} glove hiding: {_lastMode.ToString().ToLowerInvariant()} -> {mode.ToString().ToLowerInvariant()}");
                _lastMode = mode;
            }

            // The game's blocker: only with hide_gloves = blocker, since 0.3.0 showed it also
            // hides the item the hand holds.
            var blocker = allowed && mode == GloveHide.Blocker && !DisabledForSession;
            Set(Gloves.Left, blocker && wantLeft);
            Set(Gloves.Right, blocker && wantRight);
            if (_firstAddAt >= 0f) LogStatesWhileNew();
            WatchForFreeze();

            // The render patch: zero-size instances of the two local gloves only.
            var patch = allowed && mode == GloveHide.Patch;
            if (patch && !GloveRenderPatch.Installed && !GloveRenderPatch.Broken && Core.Instance != null) GloveRenderPatch.TryInstall(Core.Instance.HarmonyInstance);
            GloveRenderPatch.HideLeft = patch && GloveRenderPatch.Installed && wantLeft;
            GloveRenderPatch.HideRight = patch && GloveRenderPatch.Installed && wantRight;

            // The material: both gloves together, only when both hands stand in.
            GloveMaterial.Apply(allowed && mode == GloveHide.Material && wantLeft && wantRight);
        }

        private static GloveHide _lastMode = GloveHide.Off;

        /// <summary>Whether this glove is hidden this frame, by whichever method.</summary>
        public static bool IsHidden(Glove g)
        {
            if (g == null) return false;
            if (Blocked.Contains(g.Id)) return true;
            if (GloveRenderPatch.Installed && !GloveRenderPatch.Broken && (g.IsLeft ? GloveRenderPatch.HideLeft : GloveRenderPatch.HideRight)) return true;
            return GloveMaterial.Hidden;
        }

        private static void Set(Glove g, bool hide)
        {
            if (g == null || !g.Alive) return;
            var blocked = Blocked.Contains(g.Id);
            if (hide == blocked) return;
            if (hide && !Gloves.IsLocal(g.Posable)) return;   // never a remote player's hand
            _blocker ??= new Il2CppSystem.Object();
            var first = _firstAddAt < 0f && hide;
            if (first) ModLog.Section($"{ModLog.Stamp} hiding the gloves for the first time");
            if (first) LogStates("before AddHandHiddenBlocker");
            try
            {
                if (hide)
                {
                    g.Posable.AddHandHiddenBlocker(_blocker);
                    Blocked.Add(g.Id);
                    BlockedGloves[g.Id] = g;
                    Adds++;
                    Watches[g.Id] = new Watch { WindowStart = Time.realtimeSinceStartup, ControllerAtStart = Controller(g) };
                    ModLog.Line($"- {ModLog.Stamp} AddHandHiddenBlocker on the {g.Label}");
                }
                else
                {
                    g.Posable.RemoveHandHiddenBlocker(_blocker);
                    Blocked.Remove(g.Id);
                    BlockedGloves.Remove(g.Id);
                    Watches.Remove(g.Id);
                    Removes++;
                    ModLog.Line($"- {ModLog.Stamp} RemoveHandHiddenBlocker on the {g.Label}");
                }
            }
            catch (Exception e)
            {
                ModLog.Fail(hide ? "AddHandHiddenBlocker" : "RemoveHandHiddenBlocker", e);
                Disable($"{(hide ? "AddHandHiddenBlocker" : "RemoveHandHiddenBlocker")} threw {e.GetType().Name}: {e.Message}");
                return;
            }
            if (first)
            {
                _firstAddAt = Time.realtimeSinceStartup;
                _nextStateLog = _firstAddAt + 1f;
                LogStates("right after AddHandHiddenBlocker (same frame)");
            }
            StateLine = $"{ModLog.Stamp} left {(Blocked.Contains(Gloves.Left?.Id ?? 0) ? "hidden" : "shown")}, right {(Blocked.Contains(Gloves.Right?.Id ?? 0) ? "hidden" : "shown")}; " +
                        $"{Adds} adds and {Removes} removes this session";
        }

        private static Vector3 Controller(Glove g)
        {
            var t = g.IsLeft ? LocalRig.LeftController : LocalRig.RightController;
            return Interop.Alive(t) ? t.position : Vector3.zero;
        }

        private static void LogStatesWhileNew()
        {
            var now = Time.realtimeSinceStartup;
            if (!_loggedNextFrame) { _loggedNextFrame = true; LogStates("one frame after the first AddHandHiddenBlocker"); }
            if (_stateLogs >= 10 || now < _nextStateLog) return;
            _nextStateLog = now + 1f;
            _stateLogs++;
            LogStates($"{now - _firstAddAt:0} s after the first AddHandHiddenBlocker");
        }

        public static string States()
        {
            var sb = new StringBuilder();
            foreach (var g in new[] { Gloves.Left, Gloves.Right })
            {
                if (g == null || !g.Alive) continue;
                if (sb.Length > 0) sb.Append("; ");
                sb.Append($"{g.Side}: blocked={Blocked.Contains(g.Id)}");
                try { sb.Append($", IsVisible={g.Posable.IsVisible}"); } catch (Exception e) { sb.Append($", IsVisible unreadable ({e.GetType().Name})"); }
                try { sb.Append($", ShouldHideHand()={g.Posable.ShouldHideHand()}"); } catch (Exception e) { sb.Append($", ShouldHideHand unreadable ({e.GetType().Name})"); }
                if (g.Behaviour != null)
                {
                    try { sb.Append($", IsHandHidden={g.Behaviour.IsHandHidden}"); } catch (Exception e) { sb.Append($", IsHandHidden unreadable ({e.GetType().Name})"); }
                    try { sb.Append($", FadeFraction={g.Behaviour.FadeFraction:0.###}"); } catch (Exception e) { sb.Append($", FadeFraction unreadable ({e.GetType().Name})"); }
                    try { sb.Append($", IsHandTransitioning={g.Behaviour.IsHandTransitioning}"); } catch (Exception e) { sb.Append($", IsHandTransitioning unreadable ({e.GetType().Name})"); }
                }
                else sb.Append(", no HandBehaviour");
                var now = Time.realtimeSinceStartup;
                sb.Append($", finger matrices last changed {Ago(now, g.LastPoseChange)}, hand object last moved {Ago(now, g.LastMoveChange)}");
                var held = Gloves.Holding(g);
                sb.Append($", holding {(held == null ? "unreadable" : held.Value ? "something" : "nothing")}");
            }
            return sb.ToString();
        }

        private static string Ago(float now, float t) => t < 0f ? "never" : now - t < 0.05f ? "this frame" : $"{now - t:0.0} s ago";

        private static void LogStates(string when) => ModLog.Line($"- {ModLog.Stamp} glove states {when}: {States()}");

        /// <summary>
        /// While a glove is hidden: within each one-second window, if the controller moved more
        /// than 3 cm and neither the finger matrices nor the hand object changed, the hidden hand
        /// has stopped updating and the avatar's hand would freeze with it.
        /// </summary>
        private static void WatchForFreeze()
        {
            var now = Time.realtimeSinceStartup;
            foreach (var g in new[] { Gloves.Left, Gloves.Right })
            {
                if (g == null || !Blocked.Contains(g.Id) || !Watches.TryGetValue(g.Id, out var w)) continue;
                if (g.LastPoseChange > w.WindowStart) w.PoseChangedSinceHidden = true;
                if (g.LastMoveChange > w.WindowStart) w.MoveChangedSinceHidden = true;
                if (now - w.WindowStart < 1f) continue;
                var moved = (Controller(g) - w.ControllerAtStart).magnitude;
                var poseChanged = g.LastPoseChange > w.WindowStart;
                var handMoved = g.LastMoveChange > w.WindowStart;
                var line = $"while hidden, over the last second: controller moved {moved:0.000} m, finger matrices {(poseChanged ? "changed" : "did not change")}, hand object {(handMoved ? "moved" : "did not move")}";
                var pattern = $"{poseChanged}/{handMoved}/{moved > 0.03f}";
                if (pattern != w.LastPattern || w.Windows < 10) ModLog.Line($"- {ModLog.Stamp} {g.Label} {line}");
                w.LastPattern = pattern;
                w.Windows++;
                UpdatesLine = $"{g.Label}: {line}; since it was hidden the matrices {(w.PoseChangedSinceHidden ? "have" : "have not")} changed and the hand object {(w.MoveChangedSinceHidden ? "has" : "has not")} moved";
                if (moved > 0.03f && !poseChanged && !handMoved)
                {
                    Disable($"the {g.Label}'s pose stopped updating while it was hidden (the controller moved {moved:0.000} m in a second and the hand did not)");
                    return;
                }
                w.WindowStart = now;
                w.ControllerAtStart = Controller(g);
            }
        }

        private static void Disable(string why)
        {
            if (DisabledForSession) return;
            DisabledForSession = true;
            DisabledWhy = why;
            ModLog.Headline($"{ModLog.Stamp} GLOVE HIDING OFF FOR THIS SESSION: {why}. The game's gloves stay visible; restart the game to try again.");
            RemoveAll("glove hiding is off for this session");
        }

        /// <summary>Takes the blocker off every hand it is on. Safe to call at any time.</summary>
        public static void RemoveAll(string why)
        {
            GloveRenderPatch.HideLeft = GloveRenderPatch.HideRight = false;
            GloveMaterial.Restore(why);
            if (Blocked.Count == 0) return;
            foreach (var kv in new List<KeyValuePair<int, Glove>>(BlockedGloves))
            {
                var g = kv.Value;
                try
                {
                    if (g.Alive && _blocker != null)
                    {
                        g.Posable.RemoveHandHiddenBlocker(_blocker);
                        Removes++;
                        ModLog.Line($"- {ModLog.Stamp} RemoveHandHiddenBlocker on the {g.Label} ({why})");
                    }
                    else ModLog.Line($"- {ModLog.Stamp} the {g.Label} is already destroyed; nothing to take off ({why})");
                }
                catch (Exception e) { ModLog.Fail("RemoveHandHiddenBlocker", e); }
            }
            Blocked.Clear();
            BlockedGloves.Clear();
            Watches.Clear();
            StateLine = $"{ModLog.Stamp} both gloves shown ({why}); {Adds} adds and {Removes} removes this session";
        }

        public static string Describe()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"- hide_gloves {Settings.Current.GloveHiding.ToString().ToLowerInvariant()}{(DisabledForSession ? $"; the blocker is OFF FOR THIS SESSION: {DisabledWhy}" : "")}");
            sb.AppendLine($"- render patch: {GloveRenderPatch.State}");
            sb.AppendLine($"- material: {GloveMaterial.State}");
            sb.AppendLine($"- last change: {StateLine}");
            sb.AppendLine($"- pose updates: {UpdatesLine}");
            sb.AppendLine($"- states now: {States()}");
            return sb.ToString();
        }
    }
}
