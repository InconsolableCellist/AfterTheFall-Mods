using System;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace VisualCues
{
    /// <summary>
    /// Defensive helpers for Il2CppInterop proxies (the same ones the other mods carry). A proxy
    /// is a C# object around a native pointer, so <c>== null</c> says nothing about an object
    /// the engine has destroyed; <see cref="Alive"/> checks Unity's own cached pointer too.
    /// </summary>
    public static class Interop
    {
        public static bool Alive(Il2CppObjectBase o)
        {
            if (ReferenceEquals(o, null)) return false;
            try
            {
                if (o.Pointer == IntPtr.Zero) return false;
                if (o is UnityEngine.Object unityObject) return unityObject.m_CachedPtr != IntPtr.Zero;
                return true;
            }
            catch { return false; }
        }

        public static string Name(UnityEngine.Object o)
        {
            if (!Alive(o)) return "<null>";
            try { return o.name; }
            catch (Exception e) { return $"<name unavailable: {e.GetType().Name}>"; }
        }

        /// <summary>Full scene path of a transform, e.g. "Level/Props/Drawer_02/Handle", at most <paramref name="depth"/> levels.</summary>
        public static string ScenePath(Transform t, int depth = 64)
        {
            if (!Alive(t)) return "<null>";
            try
            {
                var sb = new StringBuilder(t.name);
                var p = t.parent;
                var guard = 0;
                while (Alive(p) && guard++ < depth)
                {
                    sb.Insert(0, p.name + "/");
                    p = p.parent;
                }
                return sb.ToString();
            }
            catch (Exception e) { return $"<path unavailable: {e.GetType().Name}>"; }
        }

        public static string Vec(Vector3 v) => $"({v.x:0.##}, {v.y:0.##}, {v.z:0.##})";
    }
}
