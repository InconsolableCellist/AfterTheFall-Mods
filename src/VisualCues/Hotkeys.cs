using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VisualCues
{
    /// <summary>
    /// Desktop keys, read with Win32 <c>GetAsyncKeyState</c> while the game's window is in front,
    /// the way CustomAvatars reads F2 and F3. The DoE mod read the Input System's
    /// <c>Keyboard.current</c>, which stays null all session in this game (CustomAvatars 0.3.0
    /// found that out), so this is the AtF route. It only reads: the game still gets every key.
    /// F6 to F9 are used; CustomAvatars has F2 and F3, the game binds only Escape, F10 is
    /// Windows' menu key and F12 is Steam's screenshot key.
    /// </summary>
    public static class Hotkeys
    {
        public const int F6 = 0x75, F7 = 0x76, F8 = 0x77, F9 = 0x78;

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        private static readonly Dictionary<int, bool> Previous = new Dictionary<int, bool>();
        private static bool _dead, _front;
        private static uint _pid;

        /// <summary>Call once per frame before <see cref="Pressed"/>. False when the game window is not in front.</summary>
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
                    CueLog.Line($"keys: the game window is {(front ? "in front; F6 to F9 work" : "not in front; keys are not read")}");
                }
                return front;
            }
            catch (Exception e)
            {
                _dead = true;
                CueLog.Headline($"Desktop keys off for this run: {e.GetType().Name}: {e.Message}");
                return false;
            }
        }

        /// <summary>The key went down since the last frame.</summary>
        public static bool Pressed(int vk)
        {
            if (_dead) return false;
            try
            {
                var down = (GetAsyncKeyState(vk) & 0x8000) != 0;
                var was = Previous.TryGetValue(vk, out var w) && w;
                Previous[vk] = down;
                return down && !was;
            }
            catch { return false; }
        }
    }
}
