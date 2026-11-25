using System;
using System.Collections.Generic;
using Il2CppVertigo.VR.GpuSkinnedHand;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

namespace AtfAvatarRecon
{
    /// <summary>
    /// What a custom avatar has to fit into: the render pipeline and its renderers, the stereo
    /// mode, the layers, the cameras, the loaded shaders, the local player's rig and the
    /// first-person hands. Reads only.
    /// </summary>
    public static class EnvironmentRecon
    {
        private const float LocalHandRadius = 1.3f;

        private static bool _globalsDone;
        private static int _localHandsDumped;
        private static int _remoteHandsDumped;
        private static readonly HashSet<int> HandsSeen = new HashSet<int>();
        private static readonly HashSet<string> ShadersSeen = new HashSet<string>();
        private static readonly Dictionary<int, HashSet<int>> MasksSeen = new Dictionary<int, HashSet<int>>();

        /// <summary>Once per session: settings that do not change from scene to scene.</summary>
        public static void Globals()
        {
            if (_globalsDone) return;
            _globalsDone = true;

            ReconLog.Section("Environment");
            ReconLog.TryKeyValue("game version / Unity", () => $"{Application.version} / {Application.unityVersion}");
            ReconLog.TryKeyValue("graphics device", () => $"{SystemInfo.graphicsDeviceType}, {SystemInfo.graphicsDeviceName}");
            ReconLog.TryKeyValue("color space", () => QualitySettings.activeColorSpace);
            ReconLog.TryKeyValue("quality level", () => $"{QualitySettings.GetQualityLevel()} of {QualitySettings.names.Length}");
            ReconLog.TryKeyValue("skin weights", () => QualitySettings.skinWeights);
            ReconLog.TryKeyValue("XR device", () => XRSettings.loadedDeviceName);
            ReconLog.TryKeyValue("stereo rendering mode", () => XRSettings.stereoRenderingMode);
            ReconLog.TryKeyValue("eye texture", () => $"{XRSettings.eyeTextureWidth}x{XRSettings.eyeTextureHeight}, scale {XRSettings.eyeTextureResolutionScale}");
            ReconLog.TryKeyValue("fixed timestep", () => Time.fixedDeltaTime);

            ReconLog.Line();
            ReconLog.Line("Layers:");
            ReconLog.Line("```");
            for (var i = 0; i < 32; i++)
            {
                try
                {
                    var name = LayerMask.LayerToName(i);
                    if (!string.IsNullOrEmpty(name)) ReconLog.Line($"{i,2}  {name}");
                }
                catch { }
            }
            ReconLog.Line("```");

            ReconLog.Try("render pipeline", Pipeline);
        }

        /// <summary>
        /// The URP asset and each renderer it holds. The main camera's own culling mask leaves
        /// out the layer remote players are on, so the layer masks and renderer features here
        /// are where to look for how those players get drawn.
        /// </summary>
        private static void Pipeline()
        {
            ReconLog.Line();
            ReconLog.Line("### Render pipeline");
            var rp = GraphicsSettings.currentRenderPipeline;
            if (!Interop.Alive(rp)) { ReconLog.Line("_none (built-in pipeline)_"); return; }
            ReconLog.KeyValue("asset", $"`{rp.name}` ({Dump.TypeName(rp)})");

            var urp = rp.TryCast<UniversalRenderPipelineAsset>();
            if (urp == null) { ReconLog.Line("_not a UniversalRenderPipelineAsset_"); return; }

            ReconLog.TryKeyValue("MSAA / render scale / HDR", () => $"{urp.msaaSampleCount} / {urp.renderScale} / {urp.supportsHDR}");
            ReconLog.TryKeyValue("SRP batcher / dynamic batching", () => $"{urp.useSRPBatcher} / {urp.supportsDynamicBatching}");
            ReconLog.TryKeyValue("main light shadows / additional lights", () =>
                $"{urp.supportsMainLightShadows} / {urp.additionalLightsRenderingMode} (max {urp.maxAdditionalLightsCount})");
            ReconLog.TryKeyValue("shadow distance / cascades", () => $"{urp.shadowDistance} / {urp.shadowCascadeCount}");
            ReconLog.TryKeyValue("depth texture / opaque texture", () => $"{urp.supportsCameraDepthTexture} / {urp.supportsCameraOpaqueTexture}");
            ReconLog.TryKeyValue("default renderer index", () => urp.m_DefaultRendererIndex);

            var list = urp.m_RendererDataList;
            if (list == null) { ReconLog.Line("_renderer data list is null_"); return; }
            for (var i = 0; i < list.Length; i++)
            {
                var data = list[i];
                if (!Interop.Alive(data)) { ReconLog.Line($"- renderer [{i}]: null"); continue; }
                ReconLog.Line($"- renderer [{i}]: `{data.name}` ({Dump.TypeName(data)})");

                var universal = data.TryCast<UniversalRendererData>();
                if (universal != null)
                {
                    ReconLog.TryKeyValue("  opaque / transparent layer mask", () =>
                        $"0x{universal.opaqueLayerMask.value:X8} / 0x{universal.transparentLayerMask.value:X8}");
                    ReconLog.TryKeyValue("  rendering mode / depth priming", () => $"{universal.renderingMode} / {universal.depthPrimingMode}");
                }

                try
                {
                    var features = data.rendererFeatures;
                    var n = features == null ? 0 : features.Count;
                    for (var f = 0; f < n; f++)
                    {
                        var feature = features[f];
                        if (!Interop.Alive(feature)) continue;
                        ReconLog.Line($"  - feature `{feature.name}` ({Dump.TypeName(feature)}), active={feature.isActive}");
                    }
                }
                catch (Exception e) { ReconLog.Line($"  - features unavailable: {e.GetType().Name}"); }
            }
        }

        /// <summary>A few seconds after each scene load, once things have spawned.</summary>
        public static void SceneSettled(string sceneName)
        {
            ReconLog.Section($"Scene `{sceneName}` after it settled");
            ReconLog.Try("loaded scenes", Roots);
            ReconLog.Try("cameras", Cameras);
            ReconLog.Try("shaders", Shaders);
            ReconLog.Try("local rig", LocalRig);
        }

        /// <summary>Root objects per loaded scene, with repeated names counted once.</summary>
        private static void Roots()
        {
            ReconLog.Line("Loaded scenes and their root objects:");
            ReconLog.Line("```");
            for (var s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                var roots = scene.GetRootGameObjects();
                ReconLog.Line($"{scene.name} (build index {scene.buildIndex}, {roots.Length} roots)");

                var counts = new Dictionary<string, int>();
                var order = new List<string>();
                for (var r = 0; r < roots.Length; r++)
                {
                    if (!Interop.Alive(roots[r])) continue;
                    var comps = Dump.ComponentList(roots[r].transform);
                    if (comps.Length > 160) comps = comps.Substring(0, 160) + "…";
                    var key = $"{roots[r].name}{(roots[r].activeSelf ? "" : " [inactive]")}  {comps}";
                    if (counts.ContainsKey(key)) counts[key]++;
                    else { counts[key] = 1; order.Add(key); }
                }
                for (var i = 0; i < order.Count && i < 70; i++)
                    ReconLog.Line($"  {(counts[order[i]] > 1 ? counts[order[i]] + " x " : "")}{order[i]}");
                if (order.Count > 70) ReconLog.Line($"  … {order.Count - 70} more distinct roots");
            }
            ReconLog.Line("```");
        }

        /// <summary>Every camera, enabled or not, because mirrors and spectator views start disabled.</summary>
        private static void Cameras()
        {
            var cams = Resources.FindObjectsOfTypeAll<Camera>();
            ReconLog.Line();
            ReconLog.Line($"Cameras ({(cams == null ? 0 : cams.Length)}):");
            if (cams == null) return;
            for (var i = 0; i < cams.Length && i < 24; i++)
            {
                var c = cams[i];
                if (!Interop.Alive(c)) continue;
                try
                {
                    var scene = c.gameObject.scene.name;
                    if (string.IsNullOrEmpty(scene)) continue; // a prefab asset, not a scene object
                    ReconLog.Line($"- `{Interop.ScenePath(c.transform)}` (scene {scene}): enabled={c.enabled} active={c.gameObject.activeInHierarchy}, " +
                                  $"depth {c.depth}, cullingMask 0x{c.cullingMask:X8}, stereoTargetEye {c.stereoTargetEye}, " +
                                  $"near/far {c.nearClipPlane:0.###}/{c.farClipPlane:0.#}, " +
                                  $"target {(Interop.Alive(c.targetTexture) ? $"{c.targetTexture.name} {c.targetTexture.width}x{c.targetTexture.height}" : "screen")}, tag {c.tag}");
                    var extra = c.GetComponent<UniversalAdditionalCameraData>();
                    if (Interop.Alive(extra))
                        ReconLog.Line($"  - URP: renderType {extra.renderType}, renderer `{RendererName(extra)}`, " +
                                      $"stack {(extra.cameraStack == null ? 0 : extra.cameraStack.Count)}, renderShadows {extra.renderShadows}, " +
                                      $"volumeLayerMask 0x{extra.volumeLayerMask.value:X8}");
                    ReconLog.Line($"  - components {Dump.ComponentList(c.transform)}");
                }
                catch (Exception e) { ReconLog.Line($"- <camera {i} unavailable: {e.GetType().Name}: {e.Message}>"); }
            }
        }

        private static string RendererName(UniversalAdditionalCameraData extra)
        {
            try { return Dump.TypeName(extra.scriptableRenderer); }
            catch (Exception e) { return $"<{e.GetType().Name}>"; }
        }

        /// <summary>
        /// Called every tick. The culling mask read in Update left out most layers, so either
        /// the game rewrites it around rendering or it draws through something else. Each new
        /// value seen on an enabled camera is printed once.
        /// </summary>
        public static void SampleCullingMasks(string when)
        {
            Camera[] cams;
            try { cams = Camera.allCameras; } catch { return; }
            if (cams == null) return;
            for (var i = 0; i < cams.Length; i++)
            {
                var c = cams[i];
                if (!Interop.Alive(c)) continue;
                try
                {
                    var id = c.GetInstanceID();
                    if (!MasksSeen.TryGetValue(id, out var seen)) MasksSeen[id] = seen = new HashSet<int>();
                    if (seen.Count >= 8) continue;
                    var mask = c.cullingMask;
                    if (seen.Add(mask))
                        ReconLog.Line($"- [{DateTime.Now:HH:mm:ss}] camera `{Interop.Name(c)}` cullingMask 0x{mask:X8} seen in {when}");
                }
                catch { }
            }
        }

        /// <summary>Names of loaded shaders, printing only the ones not seen in an earlier scene.</summary>
        private static void Shaders()
        {
            var all = Resources.FindObjectsOfTypeAll<Shader>();
            if (all == null) return;
            var fresh = new List<string>();
            for (var i = 0; i < all.Length; i++)
            {
                if (!Interop.Alive(all[i])) continue;
                var name = all[i].name;
                if (ShadersSeen.Add(name)) fresh.Add(name);
            }
            fresh.Sort(StringComparer.Ordinal);
            ReconLog.Line();
            ReconLog.Line($"Loaded shaders: {all.Length}, of which {fresh.Count} are new since the last scene:");
            ReconLog.Line("```");
            for (var i = 0; i < fresh.Count; i++) ReconLog.Line(fresh[i]);
            ReconLog.Line("```");
        }

        /// <summary>The object the main camera hangs under: the local player's own rig.</summary>
        private static void LocalRig()
        {
            var cam = Camera.main;
            if (!Interop.Alive(cam)) return;
            var top = cam.transform.root;
            ReconLog.Line();
            ReconLog.Line($"### Local rig: top object of the main camera, `{Interop.Name(top)}`");
            ReconLog.TryKeyValue("camera position / rig position", () => $"{Interop.Vec(cam.transform.position)} / {Interop.Vec(top.position)}");
            ReconLog.Try("renderers", () => Dump.Renderers(top, 40));
            ReconLog.Try("tree", () => Dump.Tree(top, 6, 250));
        }

        /// <summary>
        /// Hands are skinned on the GPU and sit under an object named after the player. Every
        /// such name is registered for redaction before anything about the hand is written.
        /// Two hands near the camera (the local player's) and two others get a full dump.
        /// </summary>
        public static void Hands()
        {
            GpuSkinnedPosableHandBehaviour[] hands;
            try { hands = UnityEngine.Object.FindObjectsOfType<GpuSkinnedPosableHandBehaviour>(); }
            catch { return; }
            if (hands == null) return;

            var cam = Camera.main;
            var camPos = Interop.Alive(cam) ? cam.transform.position : Vector3.zero;
            var camRoot = Interop.Alive(cam) ? cam.transform.root : null;

            for (var i = 0; i < hands.Length; i++)
            {
                var hand = hands[i];
                if (!Interop.Alive(hand)) continue;
                try
                {
                    var root = hand.transform.root;
                    var underCamera = Interop.Alive(camRoot) && root.Pointer == camRoot.Pointer;
                    if (!underCamera) ReconLog.Redact(root.name);

                    var id = hand.GetInstanceID();
                    if (HandsSeen.Contains(id)) continue;

                    var distance = (hand.transform.position - camPos).magnitude;
                    var local = underCamera || (Interop.Alive(cam) && distance < LocalHandRadius);
                    if (local ? _localHandsDumped >= 2 : _remoteHandsDumped >= 2) continue;
                    HandsSeen.Add(id);
                    if (local) _localHandsDumped++; else _remoteHandsDumped++;

                    Hand(hand, local, distance);
                }
                catch (Exception e) { ReconLog.Error("hand", e); }
            }
        }

        private static void Hand(GpuSkinnedPosableHandBehaviour hand, bool local, float distance)
        {
            ReconLog.Section($"GPU-skinned hand, {(local ? "near the camera (probably yours)" : "another player's")}");
            ReconLog.TryKeyValue("path", () => Interop.ScenePath(hand.transform));
            ReconLog.KeyValue("distance to the camera", $"{distance:0.##} m");
            ReconLog.TryKeyValue("IsVisible", () => hand.IsVisible);
            ReconLog.TryKeyValue("finger bone matrices", () => hand.FingerBoneMatrices.Length);
            ReconLog.TryKeyValue("world position / scale", () => $"{Interop.Vec(hand.transform.position)} / {Interop.Vec(hand.transform.lossyScale)}");
            ReconLog.Try("parents", () => Dump.Ancestors(hand.transform));
            ReconLog.Try("renderers", () => Dump.Renderers(hand.transform.parent, 20));
            ReconLog.Try("materials", () =>
            {
                var rs = hand.transform.parent.GetComponentsInChildren<Renderer>(true);
                if (rs != null && rs.Length > 0 && Interop.Alive(rs[0]))
                    Dump.Materials($"Materials on `{Interop.Name(rs[0])}`", rs[0].sharedMaterials);
            });
            ReconLog.Try("tree", () => Dump.Tree(hand.transform.parent, 8, 150));
            ReconLog.Try("top tree", () =>
            {
                ReconLog.Line();
                ReconLog.Line("Top object of this hand:");
                Dump.Tree(hand.transform.root, 3, 60);
            });
        }
    }
}
