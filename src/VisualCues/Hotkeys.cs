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
    ///
    /// Every key is Ctrl+Shift plus a number key (1 to 4). The function keys are taken by the
    /// other mods that share the Mods folder, and those read the bare key without looking at
    /// the modifiers, so even Ctrl+Shift+F6 would also fire theirs: CustomAvatars F2 and F3,
    /// Stats F1, F2, F3, F8 and F12, Backpack F5, F6 (takes the held item out of the hand) and
    /// F7. No mod here and nothing in the game uses the number keys (the game binds only
    /// Escape).
    /// </summary>
    public static class Hotkeys
    {
        public const int Key1 = 0x31, Key2 = 0x32, Key3 = 0x33, Key4 = 0x34;
        private const int VkShift = 0x10, VkControl = 0x11;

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
                    CueLog.Line($"keys: the game window is {(front ? "in front; Ctrl+Shift+1 to 4 work" : "not in front; keys are not read")}");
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

        /// <summary>Ctrl and Shift are both held.</summary>
        public static bool Modifiers()
        {
            if (_dead) return false;
            try { return (GetAsyncKeyState(VkControl) & 0x8000) != 0 && (GetAsyncKeyState(VkShift) & 0x8000) != 0; }
            catch { return false; }
        }

        /// <summary>The key went down since the last frame (modifiers not checked; see <see cref="Modifiers"/>).</summary>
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
