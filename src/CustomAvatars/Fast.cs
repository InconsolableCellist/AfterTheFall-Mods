using System;
using System.Runtime.CompilerServices;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// Transform, GameObject and Renderer reads and writes without garbage.
    ///
    /// Il2CppInterop calls every Unity property through il2cpp_runtime_invoke, and that boxes a
    /// value-type result on the il2cpp heap: each <c>transform.position</c> read is a new 28-byte
    /// object for the Boehm collector. The mod reads a few thousand of them per second while
    /// avatars are shown, and the collector stopped the game for about 110 ms every 20 s in the
    /// 0.8.2 two-player session. These helpers call Unity's own native functions (the
    /// <c>_Injected</c> icalls, which write their result through a pointer) directly, resolved
    /// once with il2cpp_resolve_icall. Nothing is allocated on either heap.
    ///
    /// A native icall on a destroyed object raises an il2cpp exception that would not unwind
    /// through managed code, so every call first checks the object's m_CachedPtr (the field Unity's
    /// own null check reads) and falls back to the interop property, which turns the error into
    /// a managed exception as before. An icall that does not resolve also falls back.
    /// </summary>
    public static unsafe class Fast
    {
        private static bool _init;
        private static int _cachedPtrOffset = -1;
        private static delegate* unmanaged<IntPtr, Vector3*, void> _getPos, _getLocalPos, _getLocalScale, _getLossy, _setPos, _setLocalPos, _setLocalScale;
        private static delegate* unmanaged<IntPtr, Quaternion*, void> _getRot, _getLocalRot, _setRot, _setLocalRot;
        private static delegate* unmanaged<IntPtr, Matrix4x4*, void> _l2w, _w2l;
        private static delegate* unmanaged<IntPtr, byte> _activeInHierarchy, _isVisible, _forceRenderingOff;
        private static delegate* unmanaged<IntPtr, int> _layer;
        private static delegate* unmanaged<float> _realtime, _delta, _unscaledDelta;
        public static string State { get; private set; } = "not initialised";

        // A wrong native call cannot be caught: the game just closes. So the first run that uses
        // these calls leaves a marker file, removed once the mod has run 20 s with them. A marker
        // found at start means the last run died inside those 20 s, and the calls stay off until
        // the file is deleted.
        private static string GuardPath => System.IO.Path.Combine(ModLog.OutputDir, "fast-crash-guard.txt");
        private static float _provenAt = -1f;
        private static bool _guardPending;

        /// <summary>From Core.OnUpdate: removes the marker after 20 s of running with the native calls on.</summary>
        public static void Tick(float now)
        {
            if (!_guardPending) return;
            if (_provenAt < 0f) { _provenAt = now + 20f; return; }
            if (now < _provenAt) return;
            _guardPending = false;
            try { System.IO.File.Delete(GuardPath); } catch { }
            ModLog.Line($"- {ModLog.Stamp} fast transform access: ran 20 s without a crash; guard file removed");
        }

        /// <summary>From the quit handler: a normal quit inside the 20 s is not a crash.</summary>
        public static void OnQuit()
        {
            if (!_guardPending) return;
            _guardPending = false;
            try { System.IO.File.Delete(GuardPath); } catch { }
        }

        private static void Init()
        {
            _init = true;
            try
            {
                if (System.IO.File.Exists(GuardPath))
                {
                    State = "off: the last run closed within 20 s of first using the native calls (delete fast-crash-guard.txt in UserData\\CustomAvatars to try again)";
                    ModLog.Headline($"{ModLog.Stamp} fast transform access {State}");
                    return;
                }
                System.IO.File.WriteAllText(GuardPath, $"written {DateTime.Now:yyyy-MM-dd HH:mm:ss}; removed after 20 s of running\n");
                _guardPending = true;
                ModLog.FlushNow();
            }
            catch { }
            var missing = 0;
            IntPtr R(string name) { var p = IL2CPP.il2cpp_resolve_icall(name); if (p == IntPtr.Zero) missing++; return p; }
            try
            {
                _getPos = (delegate* unmanaged<IntPtr, Vector3*, void>)R("UnityEngine.Transform::get_position_Injected");
                _setPos = (delegate* unmanaged<IntPtr, Vector3*, void>)R("UnityEngine.Transform::set_position_Injected");
                _getLocalPos = (delegate* unmanaged<IntPtr, Vector3*, void>)R("UnityEngine.Transform::get_localPosition_Injected");
                _setLocalPos = (delegate* unmanaged<IntPtr, Vector3*, void>)R("UnityEngine.Transform::set_localPosition_Injected");
                _getLocalScale = (delegate* unmanaged<IntPtr, Vector3*, void>)R("UnityEngine.Transform::get_localScale_Injected");
                _setLocalScale = (delegate* unmanaged<IntPtr, Vector3*, void>)R("UnityEngine.Transform::set_localScale_Injected");
                _getLossy = (delegate* unmanaged<IntPtr, Vector3*, void>)R("UnityEngine.Transform::get_lossyScale_Injected");
                _getRot = (delegate* unmanaged<IntPtr, Quaternion*, void>)R("UnityEngine.Transform::get_rotation_Injected");
                _setRot = (delegate* unmanaged<IntPtr, Quaternion*, void>)R("UnityEngine.Transform::set_rotation_Injected");
                _getLocalRot = (delegate* unmanaged<IntPtr, Quaternion*, void>)R("UnityEngine.Transform::get_localRotation_Injected");
                _setLocalRot = (delegate* unmanaged<IntPtr, Quaternion*, void>)R("UnityEngine.Transform::set_localRotation_Injected");
                _l2w = (delegate* unmanaged<IntPtr, Matrix4x4*, void>)R("UnityEngine.Transform::get_localToWorldMatrix_Injected");
                _w2l = (delegate* unmanaged<IntPtr, Matrix4x4*, void>)R("UnityEngine.Transform::get_worldToLocalMatrix_Injected");
                _activeInHierarchy = (delegate* unmanaged<IntPtr, byte>)R("UnityEngine.GameObject::get_activeInHierarchy");
                _layer = (delegate* unmanaged<IntPtr, int>)R("UnityEngine.GameObject::get_layer");
                _isVisible = (delegate* unmanaged<IntPtr, byte>)R("UnityEngine.Renderer::get_isVisible");
                _realtime = (delegate* unmanaged<float>)R("UnityEngine.Time::get_realtimeSinceStartup");
                _delta = (delegate* unmanaged<float>)R("UnityEngine.Time::get_deltaTime");
                _unscaledDelta = (delegate* unmanaged<float>)R("UnityEngine.Time::get_unscaledDeltaTime");
                _forceRenderingOff = (delegate* unmanaged<IntPtr, byte>)R("UnityEngine.Renderer::get_forceRenderingOff");
                var field = IL2CPP.il2cpp_class_get_field_from_name(Il2CppClassPointerStore<UnityEngine.Object>.NativeClassPtr, "m_CachedPtr");
                if (field != IntPtr.Zero) _cachedPtrOffset = (int)IL2CPP.il2cpp_field_get_offset(field);
                State = _cachedPtrOffset <= 0 ? "off: m_CachedPtr not found; every read goes through the interop properties"
                      : missing == 0 ? "on: all 20 native functions resolved"
                      : $"on, {missing} of 20 native functions not resolved (those use the interop properties)";
            }
            catch (Exception e) { _cachedPtrOffset = -1; State = $"off: {e.GetType().Name}: {e.Message}"; }
            ModLog.Line($"- {ModLog.Stamp} fast transform access {State}");
        }

        /// <summary>The native object pointer when the object is alive and the fast path is on, else zero.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static IntPtr Live(UnityEngine.Object o)
        {
            if (!_init) Init();
            if (_cachedPtrOffset <= 0 || ReferenceEquals(o, null)) return IntPtr.Zero;
            var p = o.Pointer;
            if (p == IntPtr.Zero || *(IntPtr*)((byte*)p + _cachedPtrOffset) == IntPtr.Zero) return IntPtr.Zero;
            return p;
        }

        public static Vector3 Pos(this Transform t) { var p = Live(t); if (p == IntPtr.Zero || _getPos == null) return t.position; Vector3 v; _getPos(p, &v); return v; }
        public static Vector3 LPos(this Transform t) { var p = Live(t); if (p == IntPtr.Zero || _getLocalPos == null) return t.localPosition; Vector3 v; _getLocalPos(p, &v); return v; }
        public static Vector3 LScale(this Transform t) { var p = Live(t); if (p == IntPtr.Zero || _getLocalScale == null) return t.localScale; Vector3 v; _getLocalScale(p, &v); return v; }
        public static Vector3 Lossy(this Transform t) { var p = Live(t); if (p == IntPtr.Zero || _getLossy == null) return t.lossyScale; Vector3 v; _getLossy(p, &v); return v; }
        public static Quaternion Rot(this Transform t) { var p = Live(t); if (p == IntPtr.Zero || _getRot == null) return t.rotation; Quaternion q; _getRot(p, &q); return q; }
        public static Quaternion LRot(this Transform t) { var p = Live(t); if (p == IntPtr.Zero || _getLocalRot == null) return t.localRotation; Quaternion q; _getLocalRot(p, &q); return q; }
        public static Matrix4x4 L2W(this Transform t) { var p = Live(t); if (p == IntPtr.Zero || _l2w == null) return t.localToWorldMatrix; Matrix4x4 m; _l2w(p, &m); return m; }
        public static Matrix4x4 W2L(this Transform t) { var p = Live(t); if (p == IntPtr.Zero || _w2l == null) return t.worldToLocalMatrix; Matrix4x4 m; _w2l(p, &m); return m; }
        /// <summary>PlayerBodyBehaviour.GetBonePosition into this mod's math types (its out parameters are Unity's).</summary>
        public static void Bone(Il2CppVertigo.Snowbreed.PlayerBodyBehaviour body, int index, out Vector3 position, out Quaternion rotation)
        {
            body.GetBonePosition(index, out UnityEngine.Vector3 p, out UnityEngine.Quaternion q);
            position = p;
            rotation = q;
        }

        public static Vector3 Fwd(this Transform t) => t.Rot() * Vector3.forward;
        public static Vector3 Up(this Transform t) => t.Rot() * Vector3.up;
        public static Vector3 Right(this Transform t) => t.Rot() * Vector3.right;
        public static Vector3 TPoint(this Transform t, Vector3 v) => t.L2W().MultiplyPoint3x4(v);
        public static Vector3 ITPoint(this Transform t, Vector3 v) => t.W2L().MultiplyPoint3x4(v);
        public static Vector3 TDir(this Transform t, Vector3 v) => t.Rot() * v;
        public static Vector3 ITDir(this Transform t, Vector3 v) => Quaternion.Inverse(t.Rot()) * v;

        public static void SetPos(this Transform t, Vector3 v) { var p = Live(t); if (p == IntPtr.Zero || _setPos == null) { t.position = v; return; } _setPos(p, &v); }
        public static void SetLPos(this Transform t, Vector3 v) { var p = Live(t); if (p == IntPtr.Zero || _setLocalPos == null) { t.localPosition = v; return; } _setLocalPos(p, &v); }
        public static void SetLScale(this Transform t, Vector3 v) { var p = Live(t); if (p == IntPtr.Zero || _setLocalScale == null) { t.localScale = v; return; } _setLocalScale(p, &v); }
        public static void SetRot(this Transform t, Quaternion q) { var p = Live(t); if (p == IntPtr.Zero || _setRot == null) { t.rotation = q; return; } _setRot(p, &q); }
        public static void SetLRot(this Transform t, Quaternion q) { var p = Live(t); if (p == IntPtr.Zero || _setLocalRot == null) { t.localRotation = q; return; } _setLocalRot(p, &q); }

        public static bool ActiveInHierarchy(this GameObject g) { var p = Live(g); if (p == IntPtr.Zero || _activeInHierarchy == null) return g.activeInHierarchy; return _activeInHierarchy(p) != 0; }
        public static int Layer(this GameObject g) { var p = Live(g); if (p == IntPtr.Zero || _layer == null) return g.layer; return _layer(p); }
        public static bool ForceRenderingOff(this Renderer r) { var p = Live(r); if (p == IntPtr.Zero || _forceRenderingOff == null) return r.forceRenderingOff; return _forceRenderingOff(p) != 0; }
        /// <summary>Unity's clock without the interop's boxed float (static icalls, no object involved).</summary>
        public static float RealtimeSinceStartup() { if (!_init) Init(); return _cachedPtrOffset > 0 && _realtime != null ? _realtime() : UnityEngine.Time.realtimeSinceStartup; }
        public static float DeltaTime() { if (!_init) Init(); return _cachedPtrOffset > 0 && _delta != null ? _delta() : UnityEngine.Time.deltaTime; }
        public static float UnscaledDeltaTime() { if (!_init) Init(); return _cachedPtrOffset > 0 && _unscaledDelta != null ? _unscaledDelta() : UnityEngine.Time.unscaledDeltaTime; }

        public static bool Visible(this Renderer r) { var p = Live(r); if (p == IntPtr.Zero || _isVisible == null) return r.isVisible; return _isVisible(p) != 0; }
    }
}
