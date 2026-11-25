using System;
using AtfAvatarProbe;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(Core), "AtfAvatarProbe", "0.2.0", "Foxipso")]
[assembly: MelonGame("Vertigo Games", "AfterTheFall")]

namespace AtfAvatarProbe
{
    /// <summary>
    /// Draws a figure of cubes in place of a vanilla player body and follows the body's pose
    /// from <c>PlayerBodyBehaviour.GetBonePosition</c>. Phase 1a of the After the Fall avatar
    /// work: it settles layer, shader, hiding and timing for a real avatar.
    ///
    /// Rules this mod keeps:
    ///   - no Harmony patches, no hotkeys, no networking types;
    ///   - the only write to a game object is forceRenderingOff on a body's MeshRenderer, and
    ///     it is put back when the figure goes, when the setting is off, and on quit;
    ///   - every entry point catches its own exceptions and logs each kind of failure once.
    /// </summary>
    public class Core : MelonMod
    {
        public const string Version = "0.2.0";
        private const float ScanInterval = 1f;

        public static Core Instance { get; private set; }
        public static MelonLogger.Instance Log => Instance?.LoggerInstance;

        private float _nextScan;
        private bool _quitting;

        public override void OnInitializeMelon()
        {
            try
            {
                Instance = this;
                ProbeLog.Headline($"AtfAvatarProbe {Version}: local visuals only. No patches, nothing sent; the only change to a game object is forceRenderingOff on a body's MeshRenderer.");
                ProbeLog.Line($"- status page: `{Status.FilePath}`, settings: `{Settings.FilePath}`");
                Settings.Poll(0f, true);
                ApplyCallbackSetting();
            }
            catch (Exception e) { ProbeLog.Fail("OnInitializeMelon", e); }
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            try
            {
                ProbeLog.Section($"{ProbeLog.Stamp} scene initialized: `{sceneName}` (build index {buildIndex})");
                Bodies.OnScene();
                CameraWatch.OnScene();
                SelfTests.OnScene(Time.realtimeSinceStartup);
                ShaderAudit.OnScene(Time.realtimeSinceStartup, sceneName);
                _nextScan = 0f;
            }
            catch (Exception e) { ProbeLog.Fail("OnSceneWasInitialized", e); }
        }

        public override void OnSceneWasUnloaded(int buildIndex, string sceneName)
        {
            try { ProbeLog.Line($"- {ProbeLog.Stamp} scene unloaded: `{sceneName}`"); _nextScan = 0f; }
            catch (Exception e) { ProbeLog.Fail("OnSceneWasUnloaded", e); }
        }

        public override void OnUpdate()
        {
            if (_quitting) return;
            try
            {
                var now = Time.realtimeSinceStartup;
                if (Settings.Poll(now)) OnSettingsChanged();

                CameraWatch.Refresh(now);
                CameraWatch.Sample(0);

                if (now >= _nextScan)
                {
                    _nextScan = now + ScanInterval;
                    Bodies.Scan(CameraWatch.Main);
                    Bodies.Sync();
                    Bodies.CheckVisibility();
                }

                try { ShaderAudit.Tick(now); }
                catch (Exception e) { ProbeLog.Fail("shader audit", e); ShaderAudit.Shutdown(); }
                try { Gallery.Tick(now); }
                catch (Exception e) { ProbeLog.Fail("gallery", e); Gallery.Hide("it threw"); }
                SelfTests.Tick(now);
                Status.Tick(now);
            }
            catch (Exception e) { ProbeLog.Fail("OnUpdate", e); }
        }

        public override void OnLateUpdate()
        {
            if (_quitting) return;
            try
            {
                CameraWatch.Sample(1);
                // With place = render the callback places the figures; without a working
                // callback they are placed here either way.
                if (!Settings.Current.PlaceAtRender || !CameraWatch.CallbackActive) Bodies.PlaceFigures();
                if (!CameraWatch.CallbackActive && Interop.Alive(CameraWatch.Main)) Lag.Sample(CameraWatch.Main, false);
            }
            catch (Exception e) { ProbeLog.Fail("OnLateUpdate", e); }
        }

        private void OnSettingsChanged()
        {
            ApplyCallbackSetting();
            if (Settings.Current.PlaceAtRender && !CameraWatch.CallbackActive)
                ProbeLog.Line($"- {ProbeLog.Stamp} place = render needs render_callback = on and a working callback; placing in LateUpdate instead");
            Bodies.Sync();
        }

        private static void ApplyCallbackSetting()
        {
            if (Settings.Current.RenderCallback) CameraWatch.Subscribe();
            else CameraWatch.Unsubscribe();
        }

        public override void OnApplicationQuit() => Shutdown("the game is quitting");

        public override void OnDeinitializeMelon() => Shutdown("the mod is unloading");

        private void Shutdown(string why)
        {
            if (_quitting) return;
            _quitting = true;
            try { CameraWatch.Unsubscribe(); } catch (Exception e) { ProbeLog.Fail("shutdown: unsubscribe", e); }
            try { Bodies.RestoreAll(why); } catch (Exception e) { ProbeLog.Fail("shutdown: restore", e); }
            try { SelfTests.Cleanup(); } catch (Exception e) { ProbeLog.Fail("shutdown: self-test cleanup", e); }
            try { ShaderAudit.Shutdown(); } catch (Exception e) { ProbeLog.Fail("shutdown: shader audit", e); }
            try { Gallery.Hide("the game is quitting"); } catch (Exception e) { ProbeLog.Fail("shutdown: gallery", e); }
            try { Status.Write(true); } catch { }
            try { ProbeLog.Close(); } catch { }
        }
    }
}
