using System;
using AtfAvatarRecon;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(Core), "AtfAvatarRecon", "0.2.0", "Foxipso")]
[assembly: MelonGame("Vertigo Games", "AfterTheFall")]

namespace AtfAvatarRecon
{
    /// <summary>
    /// Read-only recon for After the Fall. It writes a transcript of how the game builds and
    /// draws player bodies to UserData/AtfAvatarRecon/recon-&lt;time&gt;.md.
    ///
    /// Rules this mod keeps, on purpose:
    ///   - no Harmony patches,
    ///   - no network calls and no access to the Photon client,
    ///   - no writes to any game object, material, mesh or setting,
    ///   - no input handling: every dump is triggered by time or by an object appearing.
    /// </summary>
    public class Core : MelonMod
    {
        public const string Version = "0.2.0";

        private const float TickInterval = 0.5f;
        private const float SceneSettleSeconds = 6f;
        private const float CensusSeconds = 25f;
        private const float HandsInterval = 3f;

        public static Core Instance { get; private set; }
        public static MelonLogger.Instance Log => Instance.LoggerInstance;

        private float _nextTick;
        private float _sceneSettledAt = -1f;
        private float _censusAt = -1f;
        private float _nextHands;
        private bool _sampleLate;
        private string _sceneName;
        private bool _failedOnce;

        public override void OnInitializeMelon()
        {
            Instance = this;
            ReconLog.Headline($"AtfAvatarRecon {Version}: read-only. No patches, nothing sent, nothing changed.");
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            try
            {
                ReconLog.Headline($"[{DateTime.Now:HH:mm:ss}] scene initialized: `{sceneName}` (build index {buildIndex})");
                _sceneName = sceneName;
                _sceneSettledAt = Time.realtimeSinceStartup + SceneSettleSeconds;
                _censusAt = Time.realtimeSinceStartup + CensusSeconds;
                BodyRecon.Reset();
            }
            catch (Exception e) { ReconLog.Error("OnSceneWasInitialized", e); }
        }

        public override void OnUpdate()
        {
            try
            {
                var now = Time.realtimeSinceStartup;
                if (now < _nextTick) return;
                _nextTick = now + TickInterval;

                if (_sceneSettledAt > 0f && now >= _sceneSettledAt)
                {
                    _sceneSettledAt = -1f;
                    EnvironmentRecon.Globals();
                    EnvironmentRecon.SceneSettled(_sceneName);
                }

                if (_censusAt > 0f && now >= _censusAt)
                {
                    _censusAt = -1f;
                    BodyRecon.InactiveCensus();
                }

                // Hands come before bodies so player names are registered for redaction first.
                if (now >= _nextHands)
                {
                    _nextHands = now + HandsInterval;
                    EnvironmentRecon.Hands();
                }

                EnvironmentRecon.SampleCullingMasks("Update");
                _sampleLate = true;

                BodyRecon.Tick(now);
            }
            catch (Exception e)
            {
                // Never let an exception reach Unity's own log, and never repeat it every tick.
                if (_failedOnce) return;
                _failedOnce = true;
                ReconLog.Error("OnUpdate", e);
            }
        }

        public override void OnLateUpdate()
        {
            if (!_sampleLate) return;
            _sampleLate = false;
            try { EnvironmentRecon.SampleCullingMasks("LateUpdate"); }
            catch { /* sampled again on the next tick */ }
        }

        public override void OnApplicationQuit() => ReconLog.Close();
    }
}
