using System;
using System.Collections.Generic;
using System.Text;
using AtfAvatarProbe;
using Il2CppVertigo.Snowbreed.Client;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// The game's body-mounted equipment the player has to see: the ammo belt and its pouches,
    /// the holsters, the storing slots, the hip holster roots and the ammo pouch root. They hang
    /// under the player's root object (the one named after the player) at
    /// <c>Chest/Chest_Hierarchy(Clone)</c>, whose <c>ChestBehaviour</c> and
    /// <c>ChestCalibrationPositioningBehaviour</c> hold them (dump: ChestBehaviour.ammoBelt,
    /// holster, storingSlots; ChestCalibrationPositioningBehaviour.leftHipHolsterRoot,
    /// rightHipHolsterRoot, ammoPouchRoot). Read only: once a second the log says where each one
    /// is relative to the avatar's chest, in the body's frame, so the next session shows how the
    /// first-person body and the equipment overlap.
    /// </summary>
    public static class Displays
    {
        private static ChestBehaviour _chest;
        private static int _rootId;
        private static string _foundLine = "";

        public static string Describe(Vector3 chest, Vector3 right, Vector3 forward, Vector3 camera)
        {
            var root = Gloves.RootTransform;
            if (!Interop.Alive(root)) return "equipment: no player root";
            if (!Interop.Alive(_chest) || root.GetInstanceID() != _rootId)
            {
                _rootId = root.GetInstanceID();
                _chest = null;
                try { _chest = root.GetComponentInChildren<ChestBehaviour>(true); } catch (Exception e) { ModLog.Fail("finding the ChestBehaviour", e); }
                _foundLine = Interop.Alive(_chest) ? $"ChestBehaviour `{Interop.ScenePath(_chest.transform)}` on layer {_chest.gameObject.layer}" : "no ChestBehaviour under the player's root";
                ModLog.Line($"- {ModLog.Stamp} equipment: {_foundLine}");
            }
            if (!Interop.Alive(_chest)) return $"equipment: {_foundLine}";
            var items = new List<(string, Transform)>();
            try { items.Add(("ammo belt", _chest.AmmoBelt?.transform)); } catch { }
            try { items.Add(("holster", _chest.Holster?.transform)); } catch { }
            try { items.Add(("storing slots", _chest.StoringSlots?.transform)); } catch { }
            try
            {
                var cal = _chest.ChestCalibrationPositioning;
                if (cal != null)
                {
                    items.Add(("left hip holster", cal.leftHipHolsterRoot?.transform));
                    items.Add(("right hip holster", cal.rightHipHolsterRoot?.transform));
                    items.Add(("ammo pouch", cal.ammoPouchRoot?.transform));
                }
            }
            catch { }
            var up = Vector3.up;
            var sb = new StringBuilder("equipment relative to the avatar's chest (right, up, forward), its distance from the camera, layer, active renderers: ");
            foreach (var (name, t) in items)
            {
                if (!Interop.Alive(t)) { sb.Append($"{name} -; "); continue; }
                var d = t.position - chest;
                var renderers = 0;
                try
                {
                    var rs = t.GetComponentsInChildren<Renderer>(false);
                    for (var i = 0; rs != null && i < rs.Length; i++) if (Interop.Alive(rs[i]) && rs[i].enabled) renderers++;
                }
                catch { }
                sb.Append($"{name} ({Vector3.Dot(d, right):0.00}, {Vector3.Dot(d, up):0.00}, {Vector3.Dot(d, forward):0.00}) m, {(t.position - camera).magnitude:0.00} m, " +
                          $"layer {t.gameObject.layer}, {(t.gameObject.activeInHierarchy ? "active" : "inactive")}, {renderers} renderers; ");
            }
            return sb.ToString();
        }
    }
}
