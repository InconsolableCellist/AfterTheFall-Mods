using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AtfAvatarProbe;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Runtime;
using Il2CppVertigo.VR.GpuSkinnedHand;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// <c>hide_gloves = patch</c>: the local player's two gloves are drawn at zero size, and
    /// nothing else changes.
    ///
    /// The gloves are drawn by <c>GpuSkinnedHandRender</c> (and its subclasses for the fade and
    /// the outline), which collects the hands queued this frame in its own arrays
    /// (<c>localToWorldMatrices</c>, <c>isLeftHands</c>, <c>queuedHandCount</c>) and draws them in
    /// <c>Render(ShadowCastingMode, LightProbeUsage)</c>. A Harmony prefix on Render looks through
    /// the queued instances and gives each one that sits on one of the two local hand objects (its
    /// matrix's translation within 3 cm of the hand object, and its left flag matching) a zero
    /// scale, so that instance draws nothing. The queue, the counts and the indices the game
    /// keeps are untouched, which is why Render is patched and not QueueRenderHand: what the int
    /// QueueRenderHand returns is used for is not visible in the dump. Held items, the wrist menu,
    /// the health display (Healthbar under Player_Hand) and the UI ray are separate objects with
    /// their own renderers and are not touched.
    ///
    /// Render's RVA (0x4387C00) is used by no other method in dump.cs, and the native address is
    /// checked again at run time against the shared empty-method address before patching (memory
    /// note il2cpp-shared-stub-patching). The prefix catches its own exceptions and turns itself
    /// off on the first one, so it fails with the gloves shown. The arrays are the game's own,
    /// rebuilt every frame; this write lasts until the frame is drawn.
    /// </summary>
    public static class GloveRenderPatch
    {
        public static bool Installed { get; private set; }
        public static bool Broken { get; private set; }
        public static string State { get; private set; } = "not installed";
        public static volatile bool HideLeft, HideRight;
        /// <summary>Other bodies' hand objects to draw at zero size (only of bodies that wear an avatar), rebuilt each frame by RemoteHands.</summary>
        public static readonly List<(Transform tr, bool left)> Others = new List<(Transform, bool)>();
        public static int OthersZeroed;
        private static int _lastOthersZeroed;

        // Per second, for the log.
        public static int Calls, Zeroed, Seen;
        private static float _minLeft = float.PositiveInfinity, _minRight = float.PositiveInfinity;
        private static int _lastCalls, _lastZeroed, _lastSeen;
        private static bool _loggedFlags;

        public static bool TryInstall(HarmonyLib.Harmony harmony)
        {
            if (Installed || Broken) return Installed;
            try
            {
                var target = AccessTools.Method(typeof(GpuSkinnedHandRender), "Render");
                if (target == null) { Fail("GpuSkinnedHandRender.Render not found in the interop assembly"); return false; }
                var native = NativePointer(typeof(GpuSkinnedHandRender), "Render", 2);
                var stub = NativePointer(typeof(Il2CppSystem.Object), ".ctor", 0);
                if (native == IntPtr.Zero) { Fail("the native address of GpuSkinnedHandRender.Render is unknown"); return false; }
                if (native == stub) { Fail("GpuSkinnedHandRender.Render shares the empty-method address; patching it would patch thousands of methods"); return false; }
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(GloveRenderPatch).GetMethod(nameof(Prefix))));
                Installed = true;
                State = $"installed on GpuSkinnedHandRender.Render (native 0x{native.ToInt64():X}, the empty-method address is 0x{stub.ToInt64():X})";
                ModLog.Headline($"{ModLog.Stamp} hide_gloves = patch: {State}");
                return true;
            }
            catch (Exception e)
            {
                ModLog.Fail("installing the glove render patch", e);
                Fail($"patching threw {e.GetType().Name}: {e.Message}");
                return false;
            }
        }

        private static void Fail(string why)
        {
            Broken = true;
            State = $"OFF: {why}; the gloves stay shown";
            ModLog.Headline($"{ModLog.Stamp} hide_gloves = patch: {State}");
        }

        private static IntPtr NativePointer(Type type, string name, int argc)
        {
            var klass = Il2CppClassPointerStore.GetNativeClassPointer(type);
            if (klass == IntPtr.Zero) return IntPtr.Zero;
            var mi = IL2CPP.il2cpp_class_get_method_from_name(klass, name, argc);
            return mi == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(mi);
        }

        public static void Prefix(GpuSkinnedHandRender __instance)
        {
            if (Broken || (!HideLeft && !HideRight && Others.Count == 0)) return;
            try
            {
                Calls++;
                var left = Gloves.Left;
                var right = Gloves.Right;
                Vector3? lp = HideLeft && left != null && left.Alive ? left.Tr.position : (Vector3?)null;
                Vector3? rp = HideRight && right != null && right.Alive ? right.Tr.position : (Vector3?)null;
                if (lp == null && rp == null && Others.Count == 0) return;
                var count = __instance.queuedHandCount;
                var matrices = __instance.localToWorldMatrices;
                var isLeft = __instance.isLeftHands;
                if (matrices == null || count <= 0) return;
                count = Math.Min(count, matrices.Length);
                for (var i = 0; i < count; i++)
                {
                    var m = matrices[i];
                    var t = new Vector3(m.m03, m.m13, m.m23);
                    Seen++;
                    var flag = isLeft != null && i < isLeft.Length ? isLeft[i] : float.NaN;
                    if (!_loggedFlags && !float.IsNaN(flag)) { _loggedFlags = true; ModLog.Line($"- {ModLog.Stamp} glove render patch: first queued hand's isLeftHands value {flag:0.##}"); }
                    if (lp.HasValue) _minLeft = Math.Min(_minLeft, (t - lp.Value).magnitude);
                    if (rp.HasValue) _minRight = Math.Min(_minRight, (t - rp.Value).magnitude);
                    var match = false;
                    if (lp.HasValue && (t - lp.Value).sqrMagnitude < 0.0009f && (float.IsNaN(flag) || flag > 0.5f)) match = true;
                    if (rp.HasValue && (t - rp.Value).sqrMagnitude < 0.0009f && (float.IsNaN(flag) || flag < 0.5f)) match = true;
                    if (!match)
                    {
                        for (var k = 0; k < Others.Count && !match; k++)
                        {
                            var o = Others[k];
                            if (!Interop.Alive(o.tr)) continue;
                            if ((t - o.tr.position).sqrMagnitude < 0.0009f && (float.IsNaN(flag) || (flag > 0.5f) == o.left)) { match = true; OthersZeroed++; }
                        }
                    }
                    if (!match) continue;
                    var z = new Matrix4x4();
                    z.m03 = m.m03; z.m13 = m.m13; z.m23 = m.m23; z.m33 = 1f;
                    matrices[i] = z;
                    Zeroed++;
                }
            }
            catch (Exception e)
            {
                Broken = true;
                State = $"OFF after an exception in the prefix ({e.GetType().Name}: {e.Message}); the gloves are shown";
                try { ModLog.Fail("the glove render patch", e); } catch { }
            }
        }

        /// <summary>Once a second: the counts since the last call.</summary>
        public static string Sample()
        {
            string D(float d) => float.IsInfinity(d) ? "-" : $"{d:0.000} m";
            var line = $"{State}; last second: {Calls - _lastCalls} Render calls with a glove to hide, {Seen - _lastSeen} queued hands looked at, {Zeroed - _lastZeroed} drawn at zero size; " +
                       $"nearest queued hand to the left hand object {D(_minLeft)}, to the right {D(_minRight)} (3 cm needed)";
            _minLeft = _minRight = float.PositiveInfinity;
            line += $"; of them other bodies' gloves {OthersZeroed - _lastOthersZeroed} (listed {Others.Count})";
            _lastCalls = Calls; _lastSeen = Seen; _lastZeroed = Zeroed; _lastOthersZeroed = OthersZeroed;
            return line;
        }
    }
}
