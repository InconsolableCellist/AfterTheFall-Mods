using System;
using System.Threading;
using MelonLoader;
using UnityEngine;
using VisualCues;
using VisualCues.Controls;
using VisualCues.Cues;
using VisualCues.Game;
using VisualCues.Hud;
using VisualCues.Net;

[assembly: MelonInfo(typeof(Core), "VisualCues", "0.1.0", "Foxipso")]
[assembly: MelonGame("Vertigo Games", "AfterTheFall")]

namespace VisualCues
{
    /// <summary>
    /// VisualCues for After the Fall: visual stand-ins for what a deaf or hard-of-hearing player
    /// cannot hear. A port of the Dungeons of Eternity mod of the same name (its HUD, its call,
    /// its noise cue and its logging), with AtF's own cues added:
    ///
    ///  - the call: double-click a thumbstick and every other VisualCues player gets a marker to
    ///    you (CustomAvatars' extension channel; <see cref="CueNet"/>);
    ///  - enemy noise: voices and positioned sounds of enemies you cannot see
    ///    (<see cref="NoiseCue"/>, <see cref="SoundHook"/>);
    ///  - swarms, special enemies, the start of combat (<see cref="SwarmCue"/>);
    ///  - drawers, lockers and doors opened by someone else (<see cref="HandleCue"/>);
    ///  - a teammate going down (<see cref="TeamCue"/>);
    ///  - sound rules: any game sound whose FMOD path matches a word in the settings.
    ///
    /// Everything but the call is local and works in any session with anyone. Nothing is
    /// written to the game's state or the profile.
    /// </summary>
    public class Core : MelonMod
    {
        public const string Version = "0.1.0";

        public static MelonLogger.Instance Log { get; private set; }
        private static int _mainThread;
        public static bool OnMainThread => Thread.CurrentThread.ManagedThreadId == _mainThread;
        private static bool _started;

        public override void OnInitializeMelon()
        {
            Log = LoggerInstance;
            _mainThread = Thread.CurrentThread.ManagedThreadId;
            try
            {
                CueLog.Headline($"VisualCues {Version}, a port of the Dungeons of Eternity mod: thumbstick double-click call (CustomAvatars channel {CueNet.Channel}), enemy noise, swarm, big-enemy, combat, drawer and door, teammate-downed and sound-rule markers. Logs in {ModPaths.LogDir}");
                Guard.CheckAtStartup();
                Settings.Poll(true);

                SummonCue.Init();
                SwarmCue.Init();

                Hooks.Init(HarmonyInstance);
                if (Guard.Enter(Guard.Hooks, "hooks: installing the Harmony patches"))
                {
                    NoiseCue.Install();
                    SoundHook.Install();
                    HandleCue.Install();
                    Guard.Leave(Guard.Hooks, "hooks: installing the Harmony patches");
                }
                Hooks.Report();
                CueLog.Headline("Keys (game window in front): F6 test cue, F7 send a call, F8 fake an incoming call, F9 list the game's sound events. Settings: UserData\\VisualCues\\settings.txt.");
                CueLog.Line($"settings: {Settings.Describe()}");
                _started = true;
            }
            catch (Exception e) { try { LoggerInstance.Warning($"VisualCues failed to start: {e}"); } catch { } }
        }

        public override void OnUpdate()
        {
            if (!_started) return;
            Step("settings", () => Settings.Poll());
            Step("head", CueHud.TrackHead);
            Step("game", GameRefs.Tick);
            Step("enemies", EnemyTracker.Tick);
            Step("net", CueNet.Tick);
            if (Settings.Enabled && Settings.Call) Step("sticks", StickPress.Tick);
            Step("call", SummonCue.Tick);
            Step("noise", NoiseCue.Tick);
            Step("swarm", SwarmCue.Tick);
            Step("team", TeamCue.Tick);
            Step("points", PointCues.Tick);
            if (Settings.Keys) Step("keys", Keys);
            Step("status", Status);
        }

        private static float _nextStatus = 20f;

        /// <summary>Every 30 seconds, one line with what the mod can see, for reading a test session afterwards.</summary>
        private static void Status()
        {
            var now = Clock.Now;
            if (now < _nextStatus) return;
            _nextStatus = now + 30f;
            CueLog.Line($"status: game {GameRefs.Describe()}; {EnemyTracker.Describe()}; sticks {OpenVrInput.State}; net {CueNet.Describe()}; {NoiseCue.Describe()}; {SoundHook.Describe()}; HUD {CueHud.Describe()}");
        }

        private static void Keys()
        {
            if (!Hotkeys.BeginFrame()) return;
            if (Hotkeys.Pressed(Hotkeys.F6))
            {
                CueLog.Headline("F6: test cue.");
                if (!NoiseCue.Test()) SwarmCue.FakeSwarmMarker();
            }
            if (Hotkeys.Pressed(Hotkeys.F7)) { CueLog.Headline("F7: sending a call."); SummonCue.Fire("key"); }
            if (Hotkeys.Pressed(Hotkeys.F8)) SummonCue.FakeIncoming();
            if (Hotkeys.Pressed(Hotkeys.F9)) Dev.FmodDump.Run();
        }

        private static readonly System.Collections.Generic.Dictionary<string, int> Failures = new System.Collections.Generic.Dictionary<string, int>();

        private static void Step(string name, Action a)
        {
            try { a(); }
            catch (Exception e)
            {
                Failures.TryGetValue(name, out var n);
                Failures[name] = n + 1;
                if (n < 3) CueLog.Headline($"{name} threw {e.GetType().Name}: {e.Message}");
            }
        }

        public override void OnLateUpdate()
        {
            if (!_started) return;
            CueHud.LateTick();
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            if (!_started) return;
            var why = $"scene changed to {sceneName}";
            CueLog.Line($"--- {why}");
            Step("scene", () =>
            {
                SoundHook.LogPathCounts(why);
                SummonCue.Clear(why);
                NoiseCue.Clear(why);
                SwarmCue.OnScene();
                TeamCue.Clear();
                HandleCue.Clear();
                PointCues.Clear();
                EnemyTracker.OnScene();
                GameRefs.OnScene();
                CueNet.OnScene();
                CueHud.Reset();
            });
        }

        public override void OnApplicationQuit()
        {
            try
            {
                SoundHook.LogPathCounts("quit");
                CueLog.Headline($"Quit. {SummonCue.Describe()}; {NoiseCue.Describe()}; {SwarmCue.Describe()}; {HandleCue.Describe()}; {TeamCue.Describe()}; {SoundHook.Describe()}; net {CueNet.Describe()}; patches {Hooks.Describe()}; HUD {CueHud.Describe()}");
                CueLog.Close();
            }
            catch { }
        }
    }
}
