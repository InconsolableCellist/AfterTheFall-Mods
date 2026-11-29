using System;
using AtfAvatarProbe;
using CustomAvatars;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(Core), "CustomAvatars", "0.9.3", "Foxipso")]
[assembly: MelonGame("Vertigo Games", "AfterTheFall")]

namespace CustomAvatars
{
    /// <summary>
    /// Shows a custom avatar, loaded from a neutral avatar file, in place of the local player's
    /// body at the hub mirror, posed from <c>PlayerBodyBehaviour.GetBonePosition</c>, and a
    /// second copy of it in first person, posed by this mod from the head camera and the game's
    /// hands, whose own hands stand in for the game's gloves.
    ///
    /// Rules this mod keeps:
    ///   - the face tracking socket is bound to 127.0.0.1 and talks only to VRCFaceTracking on
    ///     this PC; the only traffic to other players is Net/NetSync's, through the game's own
    ///     message layer, under the gate in Net/NetCore.cs (never in the hub, nothing but the
    ///     hello to a player without the mod);
    ///   - the only writes to game objects are forceRenderingOff on a body's MeshRenderer and the
    ///     hand-hidden blocker on the local player's two hands, both undone when the avatar goes,
    ///     when the setting is off, and on quit;
    ///   - every entry point catches its own exceptions and logs each kind of failure once,
    ///     to this mod's own files and the MelonLoader console, never to Unity's log.
    /// </summary>
    public class Core : MelonMod
    {
        public const string Version = "0.9.3";
        private const float ScanInterval = 1f;

        public static Core Instance { get; private set; }
        public static MelonLogger.Instance Log => Instance?.LoggerInstance;
        public static bool ProbeLoaded { get; private set; }

        private float _nextScan;
        private bool _quitting;
        private string _rebuildKey;

        public override void OnInitializeMelon()
        {
            try
            {
                Instance = this;
                ModLog.Headline($"CustomAvatars {Version}: avatars and face tracking, synced with other players who have the mod (setting `net`; nothing is sent in the hub, and nothing but a tiny hello reaches a player without the mod; face tracking listens on 127.0.0.1 only). " +
                                "Keys: F2 next avatar, F3 avatar on/off. One render-only Harmony patch draws the game's two local gloves at zero size while your avatar's hands stand in for them; " +
                                "the only other change to game objects is forceRenderingOff on the mesh of a body that wears an avatar, undone afterwards.");
                ModLog.Line($"- status page: `{Status.FilePath}`, settings: `{Settings.FilePath}`, material table: `{MaterialTable.FilePath}`, avatars: `{AvatarSource.AvatarsDir}`");
                Settings.Poll(0f, true);
                _wasEnabled = Settings.Current.Enabled;
                MaterialTable.Poll(0f, true);
                _rebuildKey = Settings.Current.RebuildKey();
                ApplyCallbackSetting();
            }
            catch (Exception e) { ModLog.Fail("OnInitializeMelon", e); }
        }

        public override void OnLateInitializeMelon()
        {
            try
            {
                foreach (var m in MelonMod.RegisteredMelons)
                {
                    if (m?.Info?.Name != "AtfAvatarProbe") continue;
                    ProbeLoaded = true;
                    ModLog.Headline($"{ModLog.Stamp} WARNING: AtfAvatarProbe {m.Info.Version} is loaded too. Both mods hide your body and draw something in its place, " +
                                    "so they should not run together. Remove AtfAvatarProbe.dll from the Mods folder for a clean test.");
                }
            }
            catch (Exception e) { ModLog.Fail("checking for AtfAvatarProbe", e); }
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            try
            {
                ModLog.Section($"{ModLog.Stamp} scene initialized: `{sceneName}` (build index {buildIndex})");
                Bodies.OnScene();
                RemoteHands.Clear();
                try { NetWatch.OnScene(sceneName); } catch (Exception e) { ModLog.Fail("Net: reading at the scene change", e); }
                Net.NetSync.OnScene(sceneName);
                CameraWatch.OnScene();
                LocalRig.OnScene();
                Gloves.OnScene();
                FirstPerson.ResetHeight($"scene `{sceneName}`");
                _nextScan = 0f;
            }
            catch (Exception e) { ModLog.Fail("OnSceneWasInitialized", e); }
        }

        public override void OnSceneWasUnloaded(int buildIndex, string sceneName)
        {
            try
            {
                ModLog.Line($"- {ModLog.Stamp} scene unloaded: `{sceneName}`");
                _nextScan = 0f;
                Hider.RemoveAll($"the scene `{sceneName}` was unloaded");
            }
            catch (Exception e) { ModLog.Fail("OnSceneWasUnloaded", e); }
        }

        public override void OnUpdate()
        {
            if (_quitting) return;
            try
            {
                Clock.Tick();
                var now = Clock.Now;
                Perf.EndFrame(now, Clock.UnscaledDt);
                Fast.Tick(now);
                var t = Perf.Begin();
                var w = Slow.Start();
                var sm = Perf.SubBegin();
                if (Settings.Poll(now)) OnSettingsChanged();
                if (MaterialTable.Poll(now)) AvatarSource.Assets?.RebuildMaterials("materials.txt changed");
                w = Slow.Check("settings and material files", w);
                Perf.SubEnd(Perf.Sub.SettingsFiles, sm);

                sm = Perf.SubBegin();
                try { AvatarSource.Tick(now); }
                catch (Exception e) { ModLog.Fail("loading the avatar", e); }
                w = Slow.Check("loading or building your avatar (within build_budget_ms)", w);
                try { AvatarLibrary.Tick(now); }
                catch (Exception e) { ModLog.Fail("loading the avatars for others", e); }
                Slow.Check("loading or building another player's avatar", w);
                Perf.SubEnd(Perf.Sub.AvatarLoad, sm);
                Perf.End(Perf.Part.Scans, t);

                t = Perf.Begin();
                try { if (Settings.Current.Net) NetWatch.Tick(now); }
                catch (Exception e) { ModLog.Fail("Net: watching the network", e); }
                Net.NetSync.Tick(now);
                Perf.End(Perf.Part.Net, t);

                t = Perf.Begin();
                w = Slow.Start();
                sm = Perf.SubBegin();
                try { CameraWatch.Refresh(now); }
                catch (Exception e) { ModLog.Fail("watching the cameras", e); }
                w = Slow.Check("the cameras (main camera, mirrors)", w);
                Perf.SubEnd(Perf.Sub.Cameras, sm);

                sm = Perf.SubBegin();
                try { LocalRig.Refresh(now); }
                catch (Exception e) { ModLog.Fail("finding the local rig", e); }
                Slow.Check("the local rig (play space, renderer switch, local pawn)", w);
                Perf.SubEnd(Perf.Sub.LocalRig, sm);
                Perf.End(Perf.Part.Scans, t);

                t = Perf.Begin();
                // Your gloves matter only while your avatar is on (F3): off, nothing about them is read or decided.
                try { if (Settings.Current.Enabled) Gloves.Scan(now); }
                catch (Exception e) { ModLog.Fail("finding the local hands", e); }
                Perf.End(Perf.Part.Hands, t);

                if (now >= _nextScan)
                {
                    _nextScan = now + ScanInterval;
                    ApplyCallbackSetting();
                    t = Perf.Begin();
                    w = Slow.Start();
                    var bm = Perf.SubBegin();
                    Bodies.Scan(CameraWatch.Main);
                    w = Slow.Check("the bodies' once-a-second check", w);
                    Perf.SubEnd(Perf.Sub.BodyScan, bm);
                    bm = Perf.SubBegin();
                    // After a rebuild (F7 or a held T-pose) nothing is built for a second, so the
                    // new instances are built from a clean start, as the other game's re-wear does.
                    var held = now < _holdBuildsUntil;
                    var built = !held && Bodies.Sync();
                    w = Slow.Check(built ? "building an avatar on a body" : "putting avatars on and off bodies", w);
                    Perf.SubEnd(Perf.Sub.BodySync, bm);
                    bm = Perf.SubBegin();
                    Bodies.CheckAll();
                    Slow.Check("the avatars' once-a-second check", w);
                    Perf.SubEnd(Perf.Sub.BodyCheck, bm);
                    Perf.End(Perf.Part.Scans, t);
                    t = Perf.Begin();
                    try { if (Bodies.OthersWearing > 0) RemoteHands.Scan(); }
                    catch (Exception e) { ModLog.Fail("pairing the other bodies' hands", e); }
                    Perf.End(Perf.Part.Hands, t);
                    t = Perf.Begin();
                    bm = Perf.SubBegin();
                    try { if (!held) FirstPerson.Sync(!built); FirstPerson.CheckOncePerSecond(); }
                    catch (Exception e) { ModLog.Fail("the first-person avatar", e); }
                    Perf.SubEnd(Perf.Sub.FirstPersonSecond, bm);
                    Perf.End(Perf.Part.Local, t);
                }

                try { Overlay.Keys(); }
                catch (Exception e) { ModLog.Fail("the overlay keys", e); }
                try { WatchTpose(now); }
                catch (Exception e) { ModLog.Fail("watching for a T-pose", e); }
                t = Perf.Begin();
                try { Face.FaceTracking.Tick(now); }
                catch (Exception e) { ModLog.Fail("face tracking", e); }
                Perf.End(Perf.Part.Face, t);
                t = Perf.Begin();
                Status.Tick(now);
                Perf.End(Perf.Part.Status, t);
                if (now >= _nextSummary) { _nextSummary = now + 10f; Summary(); }
            }
            catch (Exception e) { ModLog.Fail("OnUpdate", e); }
        }

        private float _nextSummary = 10f;

        /// <summary>Every 10 s: one line in place of the per-second lines that log_verbose turns on.</summary>
        private static void Summary()
        {
            try
            {
                var shown = 0; var detailed = 0; var others = 0;
                foreach (var b in Bodies.List)
                {
                    if (b == Bodies.Local || b.Avatar == null) continue;
                    others++;
                    if (b.Avatar.Shown) shown++;
                    if (b.Avatar.Shown && b.Avatar.Detailed) detailed++;
                }
                ModLog.Line($"- {ModLog.Stamp} summary (every 10 s): mirror avatar {(Bodies.Local?.Avatar != null ? (Bodies.Local.Avatar.Shown ? "shown" : "built, hidden") : "none")}; " +
                            $"first person {FirstPerson.StateLine}; other avatars {others} ({shown} shown, {detailed} near and drawn: fingers, springs, correction); " +
                            $"hand pairs {RemoteHands.Paired} (assigned {RemoteHands.Assigns} times, {RemoteHands.Reuses} reusing set-up gloves, {RemoteHands.Switches} switches, {RemoteHands.Drops} drops so far); " +
                            $"log lines so far {ModLog.LinesQueued:N0}; {(Settings.Current.LogVerbose ? "log_verbose on" : "log_verbose off (per-second lines off)")}");
            }
            catch (Exception e) { ModLog.Fail("the 10 s summary", e); }
        }

        public override void OnLateUpdate()
        {
            if (_quitting) return;
            var t = Perf.Begin();
            var gm = Perf.SubBegin();
            try { if (Settings.Current.Enabled) Gloves.Update(); }
            catch (Exception e) { ModLog.Fail("reading the gloves", e); }
            Perf.SubEnd(Perf.Sub.GloveRead, gm);
            gm = Perf.SubBegin();
            try { RemoteHands.Update(); }
            catch (Exception e) { ModLog.Fail("reading the other bodies' gloves", e); }
            Perf.SubEnd(Perf.Sub.RemoteGloves, gm);
            Perf.End(Perf.Part.Hands, t);
            try { Bodies.DriveAll(); }
            catch (Exception e) { ModLog.Fail("OnLateUpdate", e); }
            t = Perf.Begin();
            try { FirstPerson.Drive(); }
            catch (Exception e)
            {
                ModLog.Fail("driving the first-person avatar", e);
                FirstPerson.Remove("driving it threw; it is not rebuilt until the settings or the avatar change");
                FirstPerson.MarkFailed();
            }
            Perf.End(Perf.Part.Local, t);
            t = Perf.Begin();
            try { Face.FaceTracking.Drive(); }
            catch (Exception e) { ModLog.Fail("driving the face", e); }
            try { Net.NetSync.DriveFaces(); }
            catch (Exception e) { ModLog.Fail("driving the peers' faces", e); }
            Perf.End(Perf.Part.Face, t);
        }

        private float _holdBuildsUntil, _tposeSince = -1f, _lastRebuild = -100f;

        /// <summary>Re-reads settings.txt now, for the keys that write it.</summary>
        public void ReloadSettings()
        {
            if (Settings.Poll(Time.realtimeSinceStartup, true)) OnSettingsChanged();
        }

        /// <summary>
        /// The T-pose reset: both instances off now, built again from the loaded file a second
        /// later (the two-step re-wear of the other game's mod, tpose-rebind-two-step).
        /// </summary>
        public void Rebuild(string why)
        {
            var now = Time.realtimeSinceStartup;
            _lastRebuild = now;
            _holdBuildsUntil = now + 1f;
            ModLog.Headline($"{ModLog.Stamp} rebuilding the avatar ({why}): off now, built again in 1 s");
            FirstPerson.Remove($"rebuild: {why}");
            Bodies.RemoveAll($"rebuild: {why}");
            Bodies.ClearFailures();
            FirstPerson.ClearFailure();
            _nextScan = now + 1.05f;
        }

        /// <summary>
        /// A T-pose held for 1.5 s: both controllers at about shoulder height (5 to 45 cm below
        /// the head camera) and further apart horizontally than 0.8 of the head's height above the
        /// floor. Not again within 10 s.
        /// </summary>
        private void WatchTpose(float now)
        {
            if (!Settings.Current.TposeRebind || !Settings.Current.Enabled || !LocalRig.Ready || !Interop.Alive(LocalRig.LeftController) || !Interop.Alive(LocalRig.RightController)) { _tposeSince = -1f; return; }
            var cam = LocalRig.HeadTr.Pos();
            var l = LocalRig.LeftController.Pos();
            var r = LocalRig.RightController.Pos();
            var height = cam.y - FirstPerson.LastFloor;
            var span = new Vector2(l.x - r.x, l.z - r.z).magnitude;
            var tpose = height > 0.8f && span > 0.8f * height &&
                        l.y < cam.y - 0.05f && l.y > cam.y - 0.45f && r.y < cam.y - 0.05f && r.y > cam.y - 0.45f;
            if (!tpose) { _tposeSince = -1f; return; }
            if (_tposeSince < 0f) _tposeSince = now;
            if (now - _tposeSince > 1.5f && now - _lastRebuild > 10f)
            {
                _tposeSince = -1f;
                Rebuild($"T-pose held 1.5 s: hands {span:0.00} m apart at {cam.y - l.y:0.00} and {cam.y - r.y:0.00} m below the head, head {height:0.00} m above the floor");
            }
        }

        private int _guiCalls, _guiSeconds;
        private float _guiSince = -1f;

        public override void OnGUI()
        {
            // Whether OnGUI runs at all: the count per second for the first ten seconds.
            try
            {
                var now = Clock.Now;
                if (_guiSince < 0f) _guiSince = now;
                _guiCalls++;
                if (_guiSeconds < 10 && now - _guiSince >= 1f)
                {
                    _guiSeconds++;
                    ModLog.Line($"- {ModLog.Stamp} overlay: OnGUI called {_guiCalls} times in the last second{(_guiSeconds == 1 ? " (it draws the panel at the top left of the desktop window)" : "")}");
                    _guiCalls = 0;
                    _guiSince = now;
                }
            }
            catch { }
            try { Overlay.Draw(); }
            catch { /* a GUI exception every frame would bury the log */ }
        }

        private bool _wasEnabled = true;

        private void OnSettingsChanged()
        {
            var enabled = Settings.Current.Enabled;
            if (enabled && !_wasEnabled)
            {
                // F3 turned your avatar on: a real trigger for the searches that stay quiet while it is off.
                LocalRig.OnAvatarOn();
                Scans.Trigger("hands", "F3 (your avatar on)");
                Scans.Trigger("mirrors", "F3 (your avatar on)");
            }
            _wasEnabled = enabled;
            ApplyCallbackSetting();
            var key = Settings.Current.RebuildKey();
            if (key != _rebuildKey)
            {
                // A changed avatar name is handled by AvatarSource itself; the other keys in the
                // rebuild key need the avatars on bodies built again.
                var avatarChanged = _rebuildKey == null || !_rebuildKey.StartsWith(Settings.Current.Avatar + "|", StringComparison.OrdinalIgnoreCase);
                _rebuildKey = key;
                if (!avatarChanged)
                {
                    Bodies.RemoveAll("a setting that shapes the avatar on the body changed (scale, hand_roll or update_when_offscreen)");
                    Bodies.ClearFailures();
                    FirstPerson.Remove("a setting that shapes the avatar changed (scale, hand_roll or update_when_offscreen)");
                }
            }
            if (MaterialBinder.OnnrChanged()) AvatarSource.Assets?.RebuildMaterials("the onnr setting changed");
            FirstPerson.ClearFailure();
            if (!Settings.Current.HideGloves) Hider.RemoveAll("hide_gloves = off");
            Bodies.Sync();
        }

        /// <summary>
        /// The render callback (RenderPipelineManager.beginCameraRendering, once per camera per
        /// frame) is only for the mirror evidence that picks your body when the game does not name
        /// it. It is on only while your avatar is on and the game names no local body.
        /// </summary>
        private static void ApplyCallbackSetting()
        {
            var want = Settings.Current.RenderCallback && Settings.Current.Enabled && LocalRig.BodyHint == null;
            if (want) CameraWatch.Subscribe();
            else CameraWatch.Unsubscribe();
        }

        public override void OnApplicationQuit() => Shutdown("the game is quitting");

        public override void OnDeinitializeMelon() => Shutdown("the mod is unloading");

        private void Shutdown(string why)
        {
            Fast.OnQuit();
            if (_quitting) return;
            _quitting = true;
            try { CameraWatch.Unsubscribe(); } catch (Exception e) { ModLog.Fail("shutdown: unsubscribe", e); }
            try { Hider.RemoveAll(why); } catch (Exception e) { ModLog.Fail("shutdown: show the gloves", e); }
            try { FirstPerson.Remove(why); } catch (Exception e) { ModLog.Fail("shutdown: first-person avatar", e); }
            try { Bodies.RemoveAll(why); } catch (Exception e) { ModLog.Fail("shutdown: restore", e); }
            try { Face.FaceTracking.Shutdown(why); } catch (Exception e) { ModLog.Fail("shutdown: face socket", e); }
            try { Net.NetSync.Shutdown(why); } catch (Exception e) { ModLog.Fail("shutdown: net sync", e); }
            try { Status.Write(true); } catch { }
            try { ModLog.Close(); } catch { }
        }
    }
}
