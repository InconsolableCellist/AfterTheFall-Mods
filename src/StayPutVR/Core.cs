using System;
using MelonLoader;
using StayPutVR;
using StayPutVR.Bite;
using StayPutVR.Hud;
using StayPutVR.Osc;
using StayPutVR.Trigger;

[assembly: MelonInfo(typeof(Core), "StayPutVR", "0.1.0", "Foxipso")]
[assembly: MelonGame("Vertigo Games", "AfterTheFall")]

namespace StayPutVR
{
    /// <summary>
    /// StayPutVR for After the Fall: a zombie hitting you fires your shock device through the
    /// StayPutVR app, a syringe healing you sends it a vibration, and a chomp next to another
    /// player who allows it fires theirs. Ported from the Dungeons of Eternity mod.
    ///
    /// The hit and heal come from the local player's own health module events
    /// (<see cref="HealthHook"/>), with no Harmony patch. <see cref="PolicyCore"/> decides;
    /// <see cref="OscSender"/> sends one OSC datagram to the app, which <see cref="Discovery"/> finds
    /// over OSC Query (the host and port settings are the fallback). Arming is both thumbsticks
    /// clicked in (<see cref="VrToggle"/>), read from SteamVR Input; there are no keyboard keys.
    /// Biting rides on CustomAvatars' network sync, if installed (<see cref="BiteSense"/>).
    ///
    /// Nothing is written to the game's state and nothing gameplay-affecting is sent. Every entry
    /// point catches its own exceptions; nothing is written to Unity's log.
    /// </summary>
    public class Core : MelonMod
    {
        public const string Version = "0.1.0";

        public static MelonLogger.Instance Logger;
        /// <summary>The console, for the files ported unchanged from DoE (Osc/).</summary>
        public static MelonLogger.Instance Log => Logger;

        private static bool _started, _quit;

        public override void OnInitializeMelon()
        {
            Logger = LoggerInstance;
            try
            {
                ShockLog.Headline($"StayPutVR {Version}: a zombie hitting you fires {ShockPolicy.ShockPath} at the StayPutVR app (1.5.2 or newer), a syringe heal sends {ShockPolicy.VibratePath} (app 1.5.6), found over OSC Query. Session logs in {ModPaths.LogDir}");
                Guard.CheckAtStartup();
                Settings.Poll(true);
                ShockPolicy.Apply(Settings.Current);
                ShockLog.Headline(ShockPolicy.Armed ? "ARMED (remembered in settings.txt). Click both thumbsticks in for a moment to disarm." : "Disarmed. Hold both thumbsticks in for a second and a half to arm. There are no keyboard keys.");
                var (host, port) = Discovery.Target(Settings.Current.Host, Settings.Current.Port);
                OscSender.Ensure(host, port);
                Discovery.Start();
                _started = true;
            }
            catch (Exception e) { try { LoggerInstance.Warning($"StayPutVR failed to start: {e}"); } catch { } }
        }

        public override void OnUpdate()
        {
            if (!_started) return;
            _now = Clock.Now;
            // The steps are cached delegates, so a frame allocates nothing here.
            Step("settings", SettingsStep);
            Step("discovery", DiscoveryStep);
            Step("local player", PlayerStep);
            Step("events", EventsStep);
            Step("policy", PolicyStep);
            Step("sticks", SticksStep);
            Step("bite", BiteStep);
        }

        private static double _now;
        private static readonly Action<HealthHook.Hit> OnHit = ShockPolicy.OnHit;
        private static readonly Action<HealthHook.Heal> OnHeal = ShockPolicy.OnHeal;
        private static readonly Action SettingsStep = () => { if (Settings.Poll()) ShockPolicy.Apply(Settings.Current); };
        private static readonly Action DiscoveryStep = Discovery.Pump;
        private static readonly Action PlayerStep = () => LocalPlayer.Tick(_now);
        private static readonly Action EventsStep = () => HealthHook.Drain(OnHit, OnHeal);
        private static readonly Action PolicyStep = () => ShockPolicy.Tick(_now);
        private static readonly Action SticksStep = () => VrToggle.Tick(_now);
        private static readonly Action BiteStep = () => BiteSense.Tick(_now);

        private static readonly System.Collections.Generic.HashSet<string> Failed = new System.Collections.Generic.HashSet<string>();

        private static void Step(string what, Action a)
        {
            try { a(); }
            catch (Exception e)
            {
                if (Failed.Add(what)) ShockLog.Headline($"FAILED in {what}: {e.GetType().Name}: {e.Message} (later failures of this kind are not logged)\n  {e.StackTrace?.Replace("\n", "\n  ")}");
            }
        }

        public override void OnGUI()
        {
            if (!_started) return;
            try
            {
                if (UnityEngine.Event.current != null && UnityEngine.Event.current.type != UnityEngine.EventType.Repaint) return;
                StatusHud.Draw();
            }
            catch (Exception e) { if (Failed.Add("panel")) ShockLog.Headline($"FAILED drawing the panel: {e.GetType().Name}: {e.Message}"); }
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            if (!_started) return;
            try
            {
                ShockLog.Line($"scene `{sceneName}`");
                LocalPlayer.OnScene();
                BiteSense.OnScene();
            }
            catch (Exception e) { ShockLog.Line($"scene change threw {e.GetType().Name}: {e.Message}"); }
        }

        public override void OnApplicationQuit()
        {
            if (_quit || !_started) return;
            _quit = true;
            try { ShockPolicy.FlushReleases(); } catch { }
            // No unsubscribe on the way out: the game is tearing down, and a native call into a
            // module being disposed is the last thing to risk.
            try
            {
                ShockLog.Headline($"Quit. {ShockPolicy.Stats()}; {HealthHook.Stats()}; {Discovery.Stats()}; {BiteSense.Describe()}; crash guard: {Guard.Describe()}.");
            }
            catch { }
            try { Discovery.Stop(); } catch { }
            try { OscSender.Close(); } catch { }
            ShockLog.Close();
        }
    }
}
