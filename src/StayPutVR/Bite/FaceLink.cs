using System;
using System.Reflection;

namespace StayPutVR.Bite
{
    /// <summary>
    /// Reads the live jaw value from CustomAvatars' face tracking, by reflection:
    /// <c>CustomAvatars.Face.FaceTracking.LocalState</c>, a FaceState, and its
    /// <c>TryGet(name, out value)</c>. CustomAvatars owns the socket VRCFaceTracking sends to, and two
    /// listeners cannot share a port, so StayPutVR never opens one of its own. The state is keyed by
    /// the full OSC address; several spellings are tried because which one arrives depends on the
    /// tracking module. TryGet is bound once as a direct delegate, so the per-frame read allocates
    /// nothing.
    /// </summary>
    public static class FaceLink
    {
        private static readonly string[] Candidates =
        {
            "/avatar/parameters/FT/v2/JawOpen",
            "/avatar/parameters/v2/JawOpen",
            "/avatar/parameters/JawOpen",
        };

        private delegate bool TryGetFn(string name, out float value);

        private static PropertyInfo _localState;
        private static object _state;
        private static TryGetFn _tryGet;
        private static string _param;
        private static double _checkAt, _scanAt;
        public static string Why { get; private set; } = "not looked for yet";
        public static string Param => _param;

        /// <summary>The jaw-open value, 0 to 1. False when there is none to read (and <see cref="Why"/> says why).</summary>
        public static bool TryJaw(double now, out float value)
        {
            value = 0f;
            if (!Bind(now)) return false;
            if (_param != null)
            {
                try { if (_tryGet(_param, out value)) return true; } catch { }
                _param = null;
            }
            if (now < _scanAt) return false;
            _scanAt = now + 1;
            foreach (var name in Candidates)
            {
                try
                {
                    if (!_tryGet(name, out value)) continue;
                    _param = name;
                    Why = "";
                    ShockLog.Line($"jaw read from CustomAvatars' face tracking: {name}");
                    return true;
                }
                catch { }
            }
            Why = "face tracking sends no JawOpen (is VRCFaceTracking running with a face tracker?)";
            return false;
        }

        /// <summary>Finds the face state, and checks once a second that it is still the same object.</summary>
        private static bool Bind(double now)
        {
            if (_tryGet != null && now < _checkAt) return true;
            _checkAt = now + 1;
            try
            {
                if (_localState == null)
                {
                    Assembly asm = null;
                    foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) if (a.GetName().Name == "CustomAvatars") { asm = a; break; }
                    if (asm == null) { Why = "CustomAvatars is not installed (it owns the face tracking)"; return false; }
                    _localState = asm.GetType("CustomAvatars.Face.FaceTracking")?.GetProperty("LocalState", BindingFlags.Public | BindingFlags.Static);
                    if (_localState == null) { Why = "CustomAvatars has no FaceTracking.LocalState"; return false; }
                }
                var state = _localState.GetValue(null);
                if (state == null) { _tryGet = null; _state = null; Why = "CustomAvatars' face tracking is off (face = off, or its socket is not open)"; return false; }
                if (!ReferenceEquals(state, _state))
                {
                    var m = state.GetType().GetMethod("TryGet", BindingFlags.Public | BindingFlags.Instance);
                    if (m == null) { Why = "the face state has no TryGet"; return false; }
                    _tryGet = (TryGetFn)Delegate.CreateDelegate(typeof(TryGetFn), state, m);
                    _state = state;
                    _param = null;
                }
                return true;
            }
            catch (Exception e) { _tryGet = null; Why = $"reading CustomAvatars' face state threw {e.GetType().Name}"; return false; }
        }
    }
}
