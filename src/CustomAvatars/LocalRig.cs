using System;
using AtfAvatarProbe;
using Il2CppVertigo.Snowbreed;
using Il2CppVertigo.Snowbreed.Client;
using Il2CppVertigo.VR;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// The local VR rig and the game's local-player renderer switch, read once a second:
    /// <c>PlaySpaceBehaviour</c> (the head camera, the two controllers, the play space's base),
    /// and <c>LocalPlayerRendererBehaviour</c> (the two layers the game uses for its mirror
    /// switch, and through its body module the local body and the local hands). Read only.
    /// </summary>
    public static class LocalRig
    {
        public static PlaySpaceBehaviour PlaySpace { get; private set; }
        public static Camera Head { get; private set; }
        public static Transform LeftController { get; private set; }
        public static Transform RightController { get; private set; }
        public static Transform Base { get; private set; }

        public static int MirrorOnlyLayer { get; private set; } = -1;
        public static int HideInMirrorLayer { get; private set; } = -1;
        public static string RendererLine { get; private set; } = "LocalPlayerRendererBehaviour not found yet";
        /// <summary>The local body as the game's renderer switch knows it, or null.</summary>
        public static PlayerBodyBehaviour BodyHint { get; private set; }
        public static HandBehaviour LeftHandHint { get; private set; }
        public static HandBehaviour RightHandHint { get; private set; }
        public static string RigLine { get; private set; } = "PlaySpaceBehaviour not found yet";
        /// <summary>The game's local-player renderer switch and the two hand renders it holds for the local hands (dump: defaultHandRender, skinHandRender).</summary>
        public static LocalPlayerRendererBehaviour Renderer { get; private set; }
        public static Il2CppVertigo.VR.GpuSkinnedHand.GpuSkinnedHandRender DefaultHandRender { get; private set; }
        public static Il2CppVertigo.VR.GpuSkinnedHand.GpuSkinnedHandRender SkinHandRender { get; private set; }

        private static int _playSpaceId, _rendererId;
        private static (IntPtr, IntPtr, IntPtr) _hintKey;
        private static bool _nearClipLogged;
        private static float _nextRefresh, _lastPlaySpaceTrigger = -100f, _lastRendererTrigger = -100f;

        public static bool Ready => Interop.Alive(Head) && Interop.Alive(PlaySpace);

        /// <summary>
        /// Once a second: checks that the play space and the renderer switch it holds are still
        /// alive, and reads the renderer's links to the local body and hands. The two scene-wide
        /// searches run only through <see cref="Scans"/>: after a scene was initialised or when the
        /// object they found died, with back-off until found, and never on a fixed beat (0.8.2 ran
        /// one every 5 s for the whole session).
        /// </summary>
        public static void Refresh(float now)
        {
            if (now < _nextRefresh) return;
            _nextRefresh = now + 1f;
            if (!(Interop.Alive(PlaySpace) && Interop.Alive(Head)))
            {
                if (!Scans.Schedule.Wanted("play space") && now - _lastPlaySpaceTrigger > 30f) { _lastPlaySpaceTrigger = now; Scans.Trigger("play space", PlaySpace == null ? "no play space yet" : "the play space was destroyed"); }
                if (Scans.Due("play space", out var why)) FindPlaySpace(why);
            }
            if (!Interop.Alive(Renderer) && !Scans.Schedule.Wanted("local renderer") && now - _lastRendererTrigger > 30f)
            {
                _lastRendererTrigger = now;
                Scans.Trigger("local renderer", Renderer == null ? "no LocalPlayerRendererBehaviour yet" : "it was destroyed");
            }
            if (Scans.Due("local renderer", out var rwhy)) FindRenderer(rwhy);
            if (Interop.Alive(Renderer)) ReadHints(Renderer);
            else { BodyHint = null; LeftHandHint = RightHandHint = null; }
            if (Settings.Current.Enabled && (BodyHint == null || LeftHandHint == null || RightHandHint == null)) ReadLocalPawn();
        }

        public static string HintSource { get; private set; } = "none";

        /// <summary>
        /// The second route to your body and hands: the game's player system names the local pawn
        /// (SnowbreedPlayerGameSystem.LocalPawn), whose modules name its body and hand objects. The
        /// 0.8.2 session showed the renderer switch's module unreadable all session; this route is
        /// the one the network code already uses for every player. Reference reads only.
        /// </summary>
        private static void ReadLocalPawn()
        {
            if (!Net.NetGuard.Enter("local pawn")) return;
            try
            {
                Il2CppVertigo.Snowbreed.Client.ClientGame game = null;
                try { if (Il2CppVertigo.Snowbreed.Client.ClientGame.Exists) game = Il2CppVertigo.Snowbreed.Client.ClientGame.Instance; } catch { }
                if (game == null) return;
                var players = NetWatch.Find<SnowbreedPlayerGameSystem>(game);
                var pawn = players?.LocalPawn?.TryCast<ClientPlayerEntity>();
                if (pawn == null) return;
                PlayerBodyBehaviour body = null;
                HandBehaviour left = null, right = null;
                try { body = pawn.SnowbreedPlayerBodyIKModule?.PlayerBodyBehaviour; } catch { }
                try { var refs = pawn.BodyReferencesModule; if (refs != null) { left = refs.LeftHandBehaviour; right = refs.RightHandBehaviour; } } catch { }
                if (BodyHint == null && Interop.Alive(body)) BodyHint = body;
                if (LeftHandHint == null && Interop.Alive(left)) LeftHandHint = left;
                if (RightHandHint == null && Interop.Alive(right)) RightHandHint = right;
                var key = (BodyHint?.Pointer ?? IntPtr.Zero, LeftHandHint?.Pointer ?? IntPtr.Zero, RightHandHint?.Pointer ?? IntPtr.Zero);
                if (key != _pawnKey)
                {
                    _pawnKey = key;
                    HintSource = "the local pawn";
                    ModLog.Line($"- {ModLog.Stamp} SnowbreedPlayerGameSystem.LocalPawn: local body {(BodyHint == null ? "not readable" : "found")}, hands {(LeftHandHint == null ? "-" : "left found")} {(RightHandHint == null ? "-" : "right found")}");
                }
            }
            catch (Exception e) { ModLog.Fail("reading the local pawn", e); }
            finally { Net.NetGuard.Leave("local pawn"); }
        }

        private static (IntPtr, IntPtr, IntPtr) _pawnKey;

        private static void FindPlaySpace(string why)
        {
            var t0 = Scans.Start();
            PlaySpace = null; Head = null; LeftController = RightController = Base = null;
            var all = Resources.FindObjectsOfTypeAll<PlaySpaceBehaviour>();
            var count = all?.Length ?? 0;
            for (var i = 0; all != null && i < all.Length; i++)
            {
                var p = all[i];
                if (!Interop.Alive(p) || !p.gameObject.activeInHierarchy) continue;
                if (!p.gameObject.scene.IsValid()) continue;
                Camera cam = null;
                try { cam = p.HeadCamera; } catch { }
                if (!Interop.Alive(cam)) continue;
                PlaySpace = p;
                Head = cam;
                try { LeftController = p.LeftTrackerTransform; } catch { }
                try { RightController = p.RightTrackerTransform; } catch { }
                try { Base = p.BaseTransform; } catch { }
                if (!Interop.Alive(Base)) Base = p.transform;
                break;
            }
            Scans.Done("play space", why, t0, count, PlaySpace != null, PlaySpace != null ? "the active play space" : "no active play space with a head camera");
            if (PlaySpace == null) return;
            var id = PlaySpace.GetInstanceID();
            if (id == _playSpaceId) return;
            _playSpaceId = id;
            RigLine = $"play space `{Interop.ScenePath(PlaySpace.transform)}` (scene {PlaySpace.gameObject.scene.name}): head camera `{Interop.Name(Head)}`, " +
                      $"left controller `{Interop.ScenePath(LeftController)}`, right controller `{Interop.ScenePath(RightController)}`, base `{Interop.ScenePath(Base)}`";
            ModLog.Headline($"{ModLog.Stamp} {RigLine}");
            if (!_nearClipLogged)
            {
                _nearClipLogged = true;
                ModLog.Line($"- {ModLog.Stamp} head camera near clip plane {Head.nearClipPlane:0.###} m, far {Head.farClipPlane:0.#} m, field of view {Head.fieldOfView:0.#} degrees");
            }
        }

        private static void FindRenderer(string why)
        {
            LocalPlayerRendererBehaviour found = null;
            var t0 = Scans.Start();
            var count = 0;
            var active = false;
            try
            {
                var all = Resources.FindObjectsOfTypeAll<LocalPlayerRendererBehaviour>();
                count = all?.Length ?? 0;
                for (var i = 0; all != null && i < all.Length; i++)
                {
                    var r = all[i];
                    if (!Interop.Alive(r) || !r.gameObject.scene.IsValid() || string.IsNullOrEmpty(r.gameObject.scene.name)) continue;
                    found = r;
                    if (r.isActiveAndEnabled) { active = true; break; }
                }
            }
            catch (Exception e) { ModLog.Fail("finding LocalPlayerRendererBehaviour", e); Scans.Done("local renderer", why, t0, count, false, "it threw"); return; }
            // An inactive one is used but searched for again later, with back-off, in case the active one loads after it.
            Scans.Done("local renderer", why, t0, count, active, found == null ? "none in a loaded scene" : active ? "the local player's renderer switch" : "only an inactive one so far");

            if (found == null)
            {
                BodyHint = null; LeftHandHint = RightHandHint = null;
                return;
            }
            var id = found.GetInstanceID();
            if (id != _rendererId)
            {
                _rendererId = id;
                try { MirrorOnlyLayer = found.mirrorOnlyRenderLayer; } catch (Exception e) { ModLog.Fail("reading mirrorOnlyRenderLayer", e); }
                try { HideInMirrorLayer = found.hideInMirrorRenderLayer; } catch (Exception e) { ModLog.Fail("reading hideInMirrorRenderLayer", e); }
                RendererLine = $"LocalPlayerRendererBehaviour `{Interop.ScenePath(found.transform)}`: mirrorOnlyRenderLayer {MirrorOnlyLayer} ({LayerName(MirrorOnlyLayer)}), " +
                               $"hideInMirrorRenderLayer {HideInMirrorLayer} ({LayerName(HideInMirrorLayer)})";
                ModLog.Headline($"{ModLog.Stamp} {RendererLine}");
            }

            Renderer = found;
            ReadHints(found);
        }

        /// <summary>Once a second from the known renderer switch: its links to the local body and hands (reference reads only).</summary>
        private static void ReadHints(LocalPlayerRendererBehaviour found)
        {
            // The game's own links to the local body and hands, through its body module. Only
            // read, and only used as evidence beside this mod's own decisions.
            PlayerBodyBehaviour body = null;
            HandBehaviour left = null, right = null;
            try
            {
                var module = found.playerBodyIKModule;
                if (module != null)
                {
                    try { body = module.PlayerBodyBehaviour; } catch { }
                    try
                    {
                        var hands = module.handsModule;
                        if (hands != null) { left = hands.LeftHandBehaviour; right = hands.RightHandBehaviour; }
                    }
                    catch { }
                }
            }
            catch { }
            try { DefaultHandRender = found.defaultHandRender; } catch { DefaultHandRender = null; }
            try { SkinHandRender = found.skinHandRender; } catch { SkinHandRender = null; }
            BodyHint = Interop.Alive(body) ? body : null;
            LeftHandHint = Interop.Alive(left) ? left : null;
            RightHandHint = Interop.Alive(right) ? right : null;
            if (BodyHint != null) HintSource = "the game's renderer switch";
            var key = (BodyHint?.Pointer ?? IntPtr.Zero, LeftHandHint?.Pointer ?? IntPtr.Zero, RightHandHint?.Pointer ?? IntPtr.Zero);
            if (key != _hintKey)
            {
                _hintKey = key;
                ModLog.Line($"- {ModLog.Stamp} LocalPlayerRendererBehaviour.playerBodyIKModule: local body {(BodyHint == null ? "not readable" : $"`{BodyHint.gameObject.name}` (id {BodyHint.GetInstanceID()}, active={BodyHint.gameObject.activeInHierarchy})")}, " +
                            $"hands module left {(LeftHandHint == null ? "not readable" : $"id {LeftHandHint.GetInstanceID()}")}, right {(RightHandHint == null ? "not readable" : $"id {RightHandHint.GetInstanceID()}")}");
            }
        }

        public static string LayerName(int layer) => layer >= 0 && layer < 32 ? LayerMask.LayerToName(layer) : "-";

        public static void OnScene()
        {
            _nextRefresh = 0f;
            Scans.Trigger("play space", "a scene was initialised");
            Scans.Trigger("local renderer", "a scene was initialised");
            _lastPlaySpaceTrigger = _lastRendererTrigger = Clock.Now;
        }
    }
}
