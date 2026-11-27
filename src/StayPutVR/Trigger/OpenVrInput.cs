using System;
using System.Runtime.InteropServices;

namespace StayPutVR.Trigger
{
    /// <summary>
    /// The thumbstick clicks and the controller haptics, straight from SteamVR's IVRInput, the
    /// same interface the game reads its own input from. Native calls only: no il2cpp, no Unity, no
    /// allocation per frame.
    ///
    /// The game runs on SteamVR Input with its own action manifest
    /// (<c>AfterTheFall_Data\StreamingAssets\SteamVR\actions.json</c>): the stick click is the
    /// boolean action <c>/actions/Vertigo/in/Axis0_Press</c> on both hands (joystick click on Touch,
    /// thumbstick click on Index), and the haptics are <c>/actions/Vertigo/out/Haptic</c>. The game
    /// updates the action state every frame; the mod only reads it, per hand, with
    /// GetDigitalActionData restricted to /user/hand/left and /user/hand/right, and pulses the
    /// haptic action with TriggerHapticVibrationAction.
    ///
    /// The function table is <c>FnTable:IVRInput_010</c> from openvr_api.dll's
    /// VR_GetGenericInterface (the game's own SteamVR plugin binds IVRInput_010). Slot offsets come
    /// from the game's own binding struct <c>Valve.VR.IVRInput</c> in the dump: GetActionHandle 0x10,
    /// GetInputSourceHandle 0x18, GetDigitalActionData 0x28, TriggerHapticVibrationAction 0xA8.
    /// InputDigitalActionData_t is 24 bytes (bActive 0x0, activeOrigin 0x8, bState 0x10, bChanged
    /// 0x11, fUpdateTime 0x14), also from the dump. Every step is crash-guarded (feature `input`).
    /// </summary>
    public static unsafe class OpenVrInput
    {
        public const string PressAction = "/actions/Vertigo/in/Axis0_Press";
        public const string HapticAction = "/actions/Vertigo/out/Haptic";
        private const string Version = "FnTable:IVRInput_010";

        private const string StepInterface = "input: VR_GetGenericInterface(IVRInput_010) and the handles";
        private const string StepRead = "input: the first GetDigitalActionData";
        private const string StepHaptic = "input: the first TriggerHapticVibrationAction";

        [StructLayout(LayoutKind.Sequential)]
        private struct DigitalData
        {
            public byte Active;
            public ulong Origin;
            public byte State;
            public byte Changed;
            public float UpdateTime;
        }

        [DllImport("openvr_api", EntryPoint = "VR_GetGenericInterface", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        private static extern IntPtr VR_GetGenericInterface(string version, ref int error);

        private static delegate* unmanaged<byte*, ulong*, int> _getActionHandle, _getInputSourceHandle;
        private static delegate* unmanaged<ulong, DigitalData*, uint, ulong, int> _getDigital;
        private static delegate* unmanaged<ulong, float, float, float, float, ulong, int> _haptic;
        private static ulong _press, _hapticAction, _left, _right;
        private static bool _tried, _ready, _readProven, _hapticProven;
        private static double _retryAt;
        public static string State { get; private set; } = "not started";
        private static string _logged = "";

        public static bool Ready => _ready;

        private static bool Init()
        {
            if (_ready) return true;
            if (Guard.IsTripped(Guard.Input)) { State = $"OFF this run: the last run died in `{Guard.TrippedStep(Guard.Input)}`; arm with `armed = on` in settings.txt"; return false; }
            var now = Clock.Now;
            if (_tried && now < _retryAt) return false;
            _tried = true;
            _retryAt = now + 10;
            if (Marshal.SizeOf<DigitalData>() != 24) { State = "InputDigitalActionData_t is not 24 bytes here"; return false; }
            if (!Guard.Enter(Guard.Input, StepInterface)) return false;
            try
            {
                var err = 0;
                var table = VR_GetGenericInterface(Version, ref err);
                if (table == IntPtr.Zero || err != 0) { State = $"VR_GetGenericInterface({Version}) failed with error {err}; retrying every 10 s"; return false; }
                var t = (IntPtr*)table;
                _getActionHandle = (delegate* unmanaged<byte*, ulong*, int>)t[0x10 / 8];
                _getInputSourceHandle = (delegate* unmanaged<byte*, ulong*, int>)t[0x18 / 8];
                _getDigital = (delegate* unmanaged<ulong, DigitalData*, uint, ulong, int>)t[0x28 / 8];
                _haptic = (delegate* unmanaged<ulong, float, float, float, float, ulong, int>)t[0xA8 / 8];
                if (_getActionHandle == null || _getInputSourceHandle == null || _getDigital == null || _haptic == null) { State = "a slot of the IVRInput function table is empty"; return false; }
                var e1 = Handle(_getActionHandle, PressAction, out _press);
                var e2 = Handle(_getActionHandle, HapticAction, out _hapticAction);
                var e3 = Handle(_getInputSourceHandle, "/user/hand/left", out _left);
                var e4 = Handle(_getInputSourceHandle, "/user/hand/right", out _right);
                if (e1 != 0 || e3 != 0 || e4 != 0 || _press == 0 || _left == 0 || _right == 0)
                { State = $"the stick click action or a hand could not be resolved (errors {e1}, {e3}, {e4}); retrying every 10 s"; return false; }
                if (e2 != 0) _hapticAction = 0;
                _ready = true;
                State = $"reading {PressAction} on both hands{(_hapticAction == 0 ? $"; no haptics (error {e2})" : "")}";
                ShockLog.Headline($"Stick clicks: {State}. Click BOTH sticks in: a quarter second disarms, a second and a half arms.");
                return true;
            }
            catch (Exception e) { State = $"OpenVR threw {e.GetType().Name}: {e.Message}; retrying every 10 s"; return false; }
            finally
            {
                Guard.Leave(Guard.Input, StepInterface);
                if (!_ready && State != _logged) { _logged = State; ShockLog.Line($"stick clicks: {State}"); }
            }
        }

        private static int Handle(delegate* unmanaged<byte*, ulong*, int> fn, string path, out ulong handle)
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(path + "\0");
            ulong h = 0;
            int err;
            fixed (byte* p = bytes) err = fn(p, &h);
            handle = h;
            return err;
        }

        /// <summary>Both stick clicks this frame. False when they cannot be read.</summary>
        public static bool BothPressed(out bool readable)
        {
            readable = false;
            if (!Init()) return false;
            var first = !_readProven;
            if (first && !Guard.Enter(Guard.Input, StepRead)) { _ready = false; return false; }
            try
            {
                DigitalData l, r;
                var size = (uint)sizeof(DigitalData);
                var el = _getDigital(_press, &l, size, _left);
                var er = _getDigital(_press, &r, size, _right);
                if (el != 0 || er != 0) return false;
                readable = l.Active != 0 || r.Active != 0;
                return l.Active != 0 && r.Active != 0 && l.State != 0 && r.State != 0;
            }
            finally
            {
                if (first) { _readProven = true; Guard.Leave(Guard.Input, StepRead); }
            }
        }

        /// <summary>One haptic pulse on both controllers, starting now.</summary>
        public static void Pulse(float seconds, float frequency, float amplitude)
        {
            if (!_ready || _hapticAction == 0) return;
            var first = !_hapticProven;
            if (first && !Guard.Enter(Guard.Input, StepHaptic)) return;
            try
            {
                _haptic(_hapticAction, 0f, seconds, frequency, amplitude, _left);
                _haptic(_hapticAction, 0f, seconds, frequency, amplitude, _right);
            }
            finally
            {
                if (first) { _hapticProven = true; Guard.Leave(Guard.Input, StepHaptic); }
            }
        }
    }
}
