using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using MelonLoader;
using Stats;

[assembly: MelonInfo(typeof(Core), "Stats", "0.2.0", "Foxipso")]
[assembly: MelonGame("Vertigo Games", "AfterTheFall")]

namespace Stats
{
    /// <summary>
    /// A live version of the end-of-mission stats on a small panel on your forearm: every player
    /// in the session in rank order, you marked, the leader of each stat in yellow.
    ///
    /// What the game lets it know (from the interop assemblies, see README.md):
    ///  - your own end-screen counters live (<see cref="Tracker"/>);
    ///  - everyone's kills live, from the enemy death events every client receives (<see cref="KillHook"/>),
    ///    and everyone's downs from their health modules;
    ///  - other players' damage, headshots, accuracy, revives, harvest and frozen only at the end,
    ///    when the game itself sends them for the end screen, unless that player runs Stats too:
    ///    then their own Stats shares them live (<see cref="Share"/>, share = on, over
    ///    CustomAvatars' extension channel).
    ///
    /// Read-only: no game value is written. The only thing sent is your own counters, to the other
    /// Stats players, and only with share = on and CustomAvatars installed. One Harmony postfix that
    /// only copies three numbers. Every entry point catches its own exceptions; nothing goes to
    /// Unity's log. The log is UserData\Stats\log.md; the settings are UserData\Stats\settings.txt.
    /// </summary>
    public class Core : MelonMod
    {
        public const string Version = "0.2.0";
        public static MelonLogger.Instance Logger;

        public override void OnInitializeMelon()
        {
            Logger = LoggerInstance;
            Log.Open();
            Log.Headline($"Stats {Version}: the end-of-mission stats, live, on a panel on your forearm. Read-only: no game value changes; with share = on your own counters go to the other Stats players over CustomAvatars.");
            Log.Line($"files: settings `{Settings.FilePath}`, log `{Log.FilePath}`");
            Settings.Poll(true);
            Log.Headline($"Press {Settings.Current.DumpKeyName} (game window in front) to write the current table and every raw counter to this console and the log.");
            Guard.CheckAtStartup();
            KillHook.Install(HarmonyInstance);
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            try
            {
                Log.Line($"scene initialized: `{sceneName}` (build index {buildIndex})");
                Game.OnScene();
                Anchor.OnScene();
            }
            catch (Exception e) { Log.Fail("OnSceneWasInitialized", e); }
        }

        public override void OnUpdate()
        {
            try
            {
                var now = Clock.Now;
                Settings.Poll();
                Game.Tick(now);
                Board.Tick(now);
                Share.Tick(now);
                if (Keys.Pressed(Settings.Current.DumpKey)) Board.Dump($"{Settings.Current.DumpKeyName} pressed", true);
            }
            catch (Exception e) { Log.Fail("OnUpdate", e); }
        }

        public override void OnLateUpdate()
        {
            try
            {
                var now = Clock.Now;
                Anchor.Update(now);
                Panel.Update(now);
            }
            catch (Exception e) { Log.Fail("OnLateUpdate", e); }
        }

        public override void OnApplicationQuit()
        {
            try { Board.Dump("at quit", false); } catch { }
            Log.Line($"failures this run: {Log.FailureSummary()}");
            Share.Unhook();
            Guard.Disarm("clean quit");
            Log.Close();
        }
    }

    /// <summary>
    /// The dump key, read with Win32 <c>GetAsyncKeyState</c> while the game's window is in front
    /// (CustomAvatars found that the Input System has no keyboard device in this game). Only reads:
    /// the game still gets the key.
    /// </summary>
    public static class Keys
    {
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        private static uint _pid;
        private static bool _wasDown, _dead;
        private static int _lastKey;

        public static bool Pressed(int vk)
        {
            if (_dead || vk == 0) return false;
            try
            {
                if (vk != _lastKey) { _lastKey = vk; _wasDown = true; }
                if (_pid == 0) _pid = (uint)Process.GetCurrentProcess().Id;
                GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
                var down = pid == _pid && (GetAsyncKeyState(vk) & 0x8000) != 0;
                var pressed = down && !_wasDown;
                _wasDown = down;
                return pressed;
            }
            catch (Exception e) { _dead = true; Log.Fail("reading the dump key (it is off for this run)", e); return false; }
        }
    }
}
