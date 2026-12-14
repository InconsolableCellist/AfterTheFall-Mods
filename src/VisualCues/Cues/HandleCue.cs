using System;
using System.Collections.Generic;
using Il2CppVertigo.Snowbreed.Client;
using UnityEngine;
using VisualCues.Game;
using VisualCues.Hud;

namespace VisualCues.Cues
{
    /// <summary>
    /// Someone else opens a drawer, a locker, a door: anything the game moves by a handle. In
    /// After the Fall these are all a <c>SnowbreedMovableHandle</c> (doors through
    /// <c>ClientDoorTransformableBehaviour.movableHandle</c>), whose open fraction is set by
    /// <c>SetFraction(int index, float fraction, bool isNetworkUpdate)</c>, from the local hand or
    /// from the network when another player moves it. Its sounds
    /// (<c>SnowbreedMovableHandleAudio</c>) play for other players' handles too, at a lower volume
    /// (<c>nonLocalPlayerVolumeMultiplier</c>), which is the cue a deaf player misses.
    ///
    /// A prefix reads the fraction before the call (<c>GetFraction</c>); the postfix raises a
    /// marker when it went from shut (at most 0.1) to open (at least 0.15) and neither of your
    /// hands nor your head is within 1.3 m of the handle (so your own drawers and doors never
    /// mark). The label is taken from the object's name (DRAWER, LOCKER, DOOR, CABINET ...),
    /// OPENED when none fits; the scene path of every one is logged for tuning. One marker per
    /// handle at most every 4 seconds.
    /// </summary>
    public static class HandleCue
    {
        private static readonly Dictionary<IntPtr, float> Cooldown = new Dictionary<IntPtr, float>();
        private static readonly (string word, string label)[] Words =
        {
            ("drawer", "DRAWER"), ("locker", "LOCKER"), ("door", "DOOR"), ("cabinet", "CABINET"), ("fridge", "FRIDGE"),
            ("freezer", "FREEZER"), ("safe", "SAFE"), ("crate", "CRATE"), ("chest", "CHEST"), ("hatch", "HATCH"),
            ("gate", "GATE"), ("shutter", "SHUTTER"), ("box", "BOX"), ("cupboard", "CUPBOARD"), ("lid", "LID"),
        };
        public static int Shown { get; private set; }

        public static void Install()
        {
            var t = typeof(SnowbreedMovableHandle);
            Hooks.Patch(Hooks.Exact(t, "SetFraction", typeof(int), typeof(float), typeof(bool)),
                Hooks.Of(typeof(HandleCue), nameof(Prefix)), Hooks.Of(typeof(HandleCue), nameof(Postfix)),
                "SnowbreedMovableHandle.SetFraction(int, float, bool)");
        }

        private static int _quiet;
        private static void Quiet(string where, Exception e)
        {
            if (_quiet++ < 5) CueLog.Headline($"Handle cue {where} threw: {e.GetType().Name}: {e.Message}");
        }

        private static void Prefix(SnowbreedMovableHandle __instance, int __0, float __1, out float __state)
        {
            __state = -1f;
            try
            {
                if (!Core.OnMainThread || !Settings.Enabled || !Settings.Handles) return;
                if (__1 < 0.15f) return; // closing or barely moving: never a marker
                __state = __instance.GetFraction(__0);
            }
            catch (Exception e) { Quiet("prefix", e); }
        }

        private static void Postfix(SnowbreedMovableHandle __instance, int __0, float __1, bool __2, float __state)
        {
            try
            {
                if (__state < 0f || __state > 0.1f || __1 < 0.15f) return;
                if (!GameRefs.HeadValid) return;
                var now = Clock.Now;
                var ptr = __instance.Pointer;
                if (Cooldown.TryGetValue(ptr, out var until) && now < until) return;
                Cooldown[ptr] = now + 4f;
                if (Cooldown.Count > 512) Cooldown.Clear();

                Transform tr = null;
                try { tr = __instance.movableHandleBehaviour?.transform; } catch { }
                if (!Interop.Alive(tr)) return;
                var pos = tr.position;
                var mine = GameRefs.DistanceToLocalPlayer(pos);
                var dist = Vector3.Distance(GameRefs.HeadPosition, pos);
                var path = Interop.ScenePath(tr, 4);
                var label = LabelFor(path);
                if (mine < 1.3f) { CueLog.Line($"handle `{path}` opened by you ({mine:0.0} m, network {__2}): no marker"); return; }
                if (dist > Settings.HandleRangeMeters) { CueLog.Line($"handle `{path}` opened {dist:0} m away: beyond handle_range_meters"); return; }
                Shown++;
                CueLog.Line($"cue handle {label}: `{path}` opened by someone else (network {__2}), {dist:0.0} m, {NoiseCue.Bearing(pos)}");
                PointCues.Add($"handle:{ptr}", pos, tr, label, CueHud.HandleColor, Settings.HandleDurationSeconds, 40);
            }
            catch (Exception e) { Quiet("postfix", e); }
        }

        private static string LabelFor(string path)
        {
            foreach (var (word, label) in Words) if (path.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return label;
            return "OPENED";
        }

        public static void Clear() => Cooldown.Clear();
        public static string Describe() => $"handle markers {Shown}";
    }
}
