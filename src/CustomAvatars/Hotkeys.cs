using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using UnityEngine.InputSystem;

namespace CustomAvatars
{
    /// <summary>
    /// The overlay's keys, read with Win32 <c>GetAsyncKeyState</c> while the game's window is the
    /// foreground window.
    ///
    /// 0.3.0 read the Input System's <c>Keyboard.current</c>, which stayed null the whole session
    /// in this game (its input is VR controllers; no keyboard device is ever added), so no key
    /// worked. GetAsyncKeyState asks Windows directly and needs no Unity input system at all;
    /// the legacy <c>UnityEngine.Input</c> is never called. It only reads: the game still gets
    /// the key as it would without the mod, which is why only F2 and F3 are used (the only
    /// keyboard binding in the game's code is Escape) and never F12 (Steam's screenshot key).
    /// The <c>Key</c> enum of the Input System is kept only as the name of a key.
    /// </summary>
    public static class Hotkeys
    {
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        private static readonly Dictionary<int, bool> Previous = new Dictionary<int, bool>();
        private static bool _dead, _front, _firstRead;
        private static uint _pid;

        public static string State { get; private set; } = "not read yet";
        private static bool _stateFront;
        private static int _statePresses = -1;
        public static int Presses { get; private set; }

        public static bool BeginFrame()
        {
            if (_dead) return false;
            try
            {
                if (_pid == 0) _pid = (uint)Process.GetCurrentProcess().Id;
                GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
                var front = pid == _pid;
                if (front != _front)
                {
                    _front = front;
                    ModLog.Line($"- {ModLog.Stamp} keys: the game window is {(front ? "in front; F2 and F3 work" : "not in front; keys are not read")}");
                }
                // Rebuilt only when it changes (it was a new string every frame).
                if (front != _stateFront || Presses != _statePresses)
                {
                    _stateFront = front; _statePresses = Presses;
                    State = front ? $"on (Win32 GetAsyncKeyState), {Presses} presses" : "the game window is not in front";
                }
                return front;
            }
            catch (Exception e)
            {
                _dead = true;
                State = $"off: {e.GetType().Name}: {e.Message}";
                ModLog.Headline($"{ModLog.Stamp} keys {State}");
                return false;
            }
        }

        private static int VirtualKey(Key key)
        {
            var name = key.ToString();
            if (name.Length >= 2 && name[0] == 'F' && int.TryParse(name.Substring(1), out var n) && n >= 1 && n <= 11) return 0x6F + n;   // VK_F1 = 0x70
            return 0;
        }

        /// <summary>True on the frame the key goes down. F1 to F11 only.</summary>
        public static bool Down(Key key)
        {
            if (_dead || !_front) return false;
            var vk = VirtualKey(key);
            if (vk == 0) return false;
            try
            {
                var down = (GetAsyncKeyState(vk) & 0x8000) != 0;
                if (!_firstRead) { _firstRead = true; ModLog.Line($"- {ModLog.Stamp} keys: first key read worked (Win32 GetAsyncKeyState)"); }
                Previous.TryGetValue(vk, out var was);
                Previous[vk] = down;
                if (!down || was) return false;
                Presses++;
                ModLog.Line($"- {ModLog.Stamp} key {key} pressed");
                return true;
            }
            catch (Exception e)
            {
                _dead = true;
                State = $"off: {e.GetType().Name}: {e.Message}";
                ModLog.Headline($"{ModLog.Stamp} keys {State}");
                return false;
            }
        }
    }
}
