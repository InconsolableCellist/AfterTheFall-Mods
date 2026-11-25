using System;
using System.Collections.Generic;
using System.Text;
using AtfAvatarProbe;
using Il2CppVertigo.VR.GpuSkinnedHand;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// <c>hide_gloves = material</c>: the material of the game's local hand render draws nothing.
    ///
    /// LocalPlayerRendererBehaviour holds the two GpuSkinnedHandRender objects of the local hands
    /// (defaultHandRender and skinHandRender, dump). Each holds its own material. Every pass of
    /// that material, and the URP pass tags, are switched off with
    /// <c>Material.SetShaderPassEnabled</c>, and each one's earlier value is put back exactly on
    /// unhide, scene change and quit. A render whose material is also the material of another
    /// hand config (which remote hands could share) is refused, so no other player's hands can
    /// vanish. One render draws both local hands, so both are hidden or neither.
    /// </summary>
    public static class GloveMaterial
    {
        private static readonly string[] Tags = { "UniversalForward", "UniversalForwardOnly", "SRPDefaultUnlit", "ShadowCaster", "DepthOnly", "DepthNormals", "Universal2D", "Meta" };

        private sealed class Saved
        {
            public Material Material;
            public readonly Dictionary<string, bool> Passes = new Dictionary<string, bool>();
        }

        private static readonly List<Saved> SavedList = new List<Saved>();
        public static bool Hidden { get; private set; }
        public static string State { get; private set; } = "not used";
        private static string _lastRefusal = "";

        public static void Apply(bool want)
        {
            if (want && !Hidden) Hide();
            else if (!want && Hidden) Restore("the avatar's hands no longer stand in for both gloves, or the setting changed");
        }

        private static void Hide()
        {
            var sb = new StringBuilder();
            foreach (var (label, render) in new[] { ("skinHandRender", LocalRig.SkinHandRender), ("defaultHandRender", LocalRig.DefaultHandRender) })
            {
                if (render == null) continue;
                Material mat = null;
                Mesh mesh = null;
                try { mat = render.material; mesh = render.mesh; } catch { }
                if (!Interop.Alive(mat)) continue;
                if (SharedWithOtherConfig(mat, mesh, out var other))
                {
                    var refusal = $"{label}'s material `{mat.name}` is also the material of the config `{other}`, which other hands may use; not touched";
                    if (refusal != _lastRefusal) { _lastRefusal = refusal; ModLog.Line($"- {ModLog.Stamp} glove material: {refusal}"); }
                    sb.Append(refusal).Append("; ");
                    continue;
                }
                var saved = new Saved { Material = mat };
                var names = new List<string>(Tags);
                try { for (var i = 0; i < mat.passCount; i++) { var n = mat.GetPassName(i); if (!string.IsNullOrEmpty(n) && !names.Contains(n)) names.Add(n); } } catch { }
                foreach (var n in names)
                {
                    try
                    {
                        saved.Passes[n] = mat.GetShaderPassEnabled(n);
                        mat.SetShaderPassEnabled(n, false);
                    }
                    catch { }
                }
                SavedList.Add(saved);
                sb.Append($"{label}'s material `{mat.name}` (shader `{Interop.Name(mat.shader)}`, {mat.passCount} passes): {saved.Passes.Count} pass names switched off; ");
            }
            Hidden = SavedList.Count > 0;
            State = Hidden ? $"hiding: {sb}" : $"nothing hidden: {(sb.Length == 0 ? "no local hand render found" : sb.ToString())}";
            ModLog.Line($"- {ModLog.Stamp} glove material: {State}");
            if (!Hidden) Hidden = false;
        }

        private static bool SharedWithOtherConfig(Material mat, Mesh mesh, out string other)
        {
            other = "";
            try
            {
                var all = Resources.FindObjectsOfTypeAll<GpuSkinnedPosableHandScriptable>();
                for (var k = 0; all != null && k < all.Length; k++)
                {
                    var c = all[k];
                    if (!Interop.Alive(c)) continue;
                    Mesh cm = null; Material cmat = null;
                    try { cm = c.Mesh; cmat = c.Material; } catch { }
                    if (Interop.Alive(cm) && Interop.Alive(mesh) && cm.Pointer == mesh.Pointer) continue;   // the local config itself
                    if (Interop.Alive(cmat) && cmat.Pointer == mat.Pointer) { other = c.name; return true; }
                }
            }
            catch { other = "(the configs could not be read)"; return true; }
            return false;
        }

        public static void Restore(string why)
        {
            if (!Hidden && SavedList.Count == 0) return;
            foreach (var s in SavedList)
            {
                if (!Interop.Alive(s.Material)) continue;
                foreach (var kv in s.Passes) { try { s.Material.SetShaderPassEnabled(kv.Key, kv.Value); } catch { } }
            }
            ModLog.Line($"- {ModLog.Stamp} glove material: {SavedList.Count} material(s) restored to their earlier pass states ({why})");
            SavedList.Clear();
            Hidden = false;
            State = $"restored ({why})";
        }
    }
}
