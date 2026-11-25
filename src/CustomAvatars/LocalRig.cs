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
        private static string _hintKey = "";
        private static bool _nearClipLogged;
        private static float _nextRefresh;

        public static bool Ready => Interop.Alive(Head) && Interop.Alive(PlaySpace);

        public static void Refresh(float now)
        {
            if (now < _nextRefresh) return;
            // Two scene-wide searches: once a second while the rig is missing, every 5 s once found.
            _nextRefresh = now + (Ready ? 5f : 1f) + 0.37f;
            FindPlaySpace();
            FindRenderer();
        }

        private static void FindPlaySpace()
        {
            if (Interop.Alive(PlaySpace) && Interop.Alive(Head)) return;
            PlaySpace = null; Head = null; LeftController = RightController = Base = null;
            var all = Resources.FindObjectsOfTypeAll<PlaySpaceBehaviour>();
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

        private static void FindRenderer()
        {
            LocalPlayerRendererBehaviour found = null;
            try
            {
                var all = Resources.FindObjectsOfTypeAll<LocalPlayerRendererBehaviour>();
                for (var i = 0; all != null && i < all.Length; i++)
                {
                    var r = all[i];
                    if (!Interop.Alive(r) || !r.gameObject.scene.IsValid() || string.IsNullOrEmpty(r.gameObject.scene.name)) continue;
                    found = r;
                    if (r.isActiveAndEnabled) break;
                }
            }
            catch (Exception e) { ModLog.Fail("finding LocalPlayerRendererBehaviour", e); return; }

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
            Renderer = found;
            try { DefaultHandRender = found.defaultHandRender; } catch { DefaultHandRender = null; }
            try { SkinHandRender = found.skinHandRender; } catch { SkinHandRender = null; }
            BodyHint = Interop.Alive(body) ? body : null;
            LeftHandHint = Interop.Alive(left) ? left : null;
            RightHandHint = Interop.Alive(right) ? right : null;
            var key = $"{(BodyHint == null ? 0 : BodyHint.GetInstanceID())}/{(LeftHandHint == null ? 0 : LeftHandHint.GetInstanceID())}/{(RightHandHint == null ? 0 : RightHandHint.GetInstanceID())}";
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
        }
    }
}
