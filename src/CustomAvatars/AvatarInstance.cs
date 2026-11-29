using System;
using System.Collections.Generic;
using System.Diagnostics;
using AtfAvatarProbe;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using NeutralAvatar;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace CustomAvatars
{
    /// <summary>
    /// One avatar on one body: its own GameObjects and renderers, using the shared meshes,
    /// textures and materials of <see cref="AvatarAssets"/>. Shown only while the body is active
    /// and initialized, on the body's current layer. The only change it makes to a game object is
    /// <c>forceRenderingOff</c> on the body's MeshRenderer, and it puts that back.
    /// </summary>
    public sealed class AvatarInstance
    {
        private const int MaxTransitionLines = 20;   // per avatar; shown/hidden and drawn/not drawn flip often as players stream in and out
        private const int MaxUndoneLines = 10;
        private const int MaxPoseLines = 3600;

        private static int _numbered;
        private int _poseLines;   // per instance, so many other bodies do not use up the local one's lines
        /// <summary>The retarget table of the first avatar built this session, for status.md.</summary>
        public static readonly List<string> FirstBoneLines = new List<string>();
        public static string FirstFrameLine = "";

        public readonly TrackedBody Owner;
        public readonly AvatarAssets Assets;
        public readonly int Number;
        public int Layer = -1;
        public bool Shown { get; private set; }
        public bool RootLost { get; private set; }

        private AvatarModel _model;
        /// <summary>This instance's objects, for the face driver (Face/FaceTracking.cs).</summary>
        public AvatarModel Model => _model;
        private Retarget _rig;
        private AvatarHands _hands;
        private SpringBones _springs;
        private int _transitionLines;

        // The vanilla body's MeshRenderer.
        private bool _hidVanilla;
        private bool _originalForceRenderingOff;
        public int VanillaUndone;

        // Visibility, sampled once a second.
        public bool EverVisible, VisibleNow;
        public string FirstVisibleAt = "never";
        public readonly string CreatedAt = DateTime.Now.ToString("HH:mm:ss");
        public string BuildLine = "";

        public string ScaleLine => _rig?.ScaleLine ?? "no retargeting";
        public float Multiplier => _rig?.Multiplier ?? 0f;
        public string CorrectionLine => _rig == null ? "" : $"{_rig.CorrectionLine}; worst this session before {_rig.WorstCorrectionBefore:0.000} m, after {_rig.WorstCorrectionAfter:0.000} m";
        public string PoseLine => _rig?.LastPoseLine ?? "no retargeting";
        public string WorstLine => _rig == null ? "" :
            $"worst this session: hand or foot miss {_rig.WorstMiss:0.000} m, direction difference {_rig.WorstDirection:0.0} degrees, game rotation check {_rig.WorstGameCheck:0.0} degrees";

        private AvatarInstance(TrackedBody owner, AvatarAssets assets)
        {
            Owner = owner;
            Assets = assets;
            Number = ++_numbered;
        }

        public static AvatarInstance Create(TrackedBody owner, BoneTable table, NamedBone[] named, AvatarAssets assets)
        {
            var sw = Stopwatch.StartNew();
            var a = new AvatarInstance(owner, assets);
            try
            {
                var ok = a.Build(table, named);
                if (!ok) { a.DestroyObjects(); return null; }
            }
            catch
            {
                a.DestroyObjects();
                throw;
            }
            a.BuildLine = $"avatar #{a.Number} `{assets.Name}` built for body {owner.Label} in {sw.Elapsed.TotalMilliseconds:F1} ms: {a._model.Nodes.Length} objects, " +
                          $"{a._model.Renderers.Count} renderers, layer {a.Layer} ({LayerMask.LayerToName(Math.Max(a.Layer, 0))}), body scale {owner.Tr.Lossy().y:0.###}";
            ModLog.Headline($"{ModLog.Stamp} {a.BuildLine}");
            ModLog.Line($"  - {a.ScaleLine}");
            return a;
        }

        private bool Build(BoneTable table, NamedBone[] named)
        {
            var f = Assets.File;
            var log = new List<string>();
            ModLog.Section($"{ModLog.Stamp} avatar #{Number} for body {Owner.Label}");

            // The hierarchy, at the origin with the stored root scale, inactive while it is built.
            _model = new AvatarModel(Assets);
            if (!_model.Build($"CustomAvatars #{Number}", Owner.Go.scene, log))
            {
                foreach (var l in log) ModLog.Line("- " + l);
                ModLog.Problem($"avatar for body {Owner.Label}", $"no avatar on body {Owner.Label}: none of its {f.Renderers.Count} renderers has a mesh");
                return false;
            }
            var bonesByName = _model.Bones;

            // The retargeter reads the rest pose now, with the root at the origin.
            _rig = Retarget.Build(Owner.Body, Owner.Tr, table, named, _model.Nodes[0], bonesByName, _model.StoredRootScale, Assets.Manifest, log);
            foreach (var l in log) ModLog.Line("- " + l);
            if (_rig == null)
            {
                ModLog.Problem($"avatar for body {Owner.Label}", $"no avatar on body {Owner.Label}: it cannot be posed (see the section `avatar #{Number}`)");
                return false;
            }
            if (FirstBoneLines.Count == 0) { FirstBoneLines.AddRange(_rig.BoneLines); FirstFrameLine = _rig.FrameLine; }

            // The finger pose of the local player's gloves, applied to this instance's hands
            // when its body is the local one. Built now, while the avatar stands at rest.
            _hands = AvatarHands.Build(_model, $"avatar #{Number}", false);
            _springs = new SpringBones();
            ModLog.Line($"- spring bones: {_springs.Build(_model, Assets.Manifest)}");
            foreach (var l in _springs.Lines) ModLog.Line($"  - {l}");

            // Other players' avatars: skinned only while a camera can see them (their exported
            // bounds follow the root bone), unless others_update_when_offscreen is on.
            if (Owner != Bodies.Local)
            {
                var offscreen = Settings.Current.OthersUpdateWhenOffscreen;
                foreach (var r in _model.Renderers) if (Interop.Alive(r) && r is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = offscreen;
            }

            ApplyLayer();
            CheckVanilla();
            _mathCheck = new MathCheck($"avatar #{Number} `{Assets.Name}`");
            return true;
        }

        private int _frame;
        private MathCheck _mathCheck;
        private bool _init, _initKnown;
        private bool _wasDetailed = true;

        /// <summary>
        /// Another body's avatar is near (within others_detail_distance of the camera) and drawn by
        /// a camera: it gets its fingers, mirror correction and spring bones. Re-read every sixth
        /// frame. Always true for your own body.
        /// </summary>
        public bool Detailed { get; private set; } = true;
        public bool DrawnNow { get; private set; } = true;
        public float Distance { get; private set; }

        private void UpdateDetail()
        {
            if (Owner == Bodies.Local) { Detailed = true; DrawnNow = true; return; }
            var cam = CameraWatch.Main;
            Distance = Interop.Alive(cam) && Interop.Alive(Owner.Tr) ? (cam.transform.Pos() - Owner.Tr.Pos()).magnitude : float.PositiveInfinity;
            DrawnNow = _model.AnyVisible();
            Detailed = DrawnNow && Distance <= Settings.Current.OthersDetailDistance;
        }

        /// <summary>Per frame, from OnLateUpdate.</summary>
        public void Drive()
        {
            if (!_model.Alive) { RootLost = true; return; }

            var body = Owner.Body;
            var show = false;
            // IsAnimationInitialized is a game property (boxed through il2cpp_runtime_invoke): read
            // every fifteenth frame while shown, every third otherwise (0.9.2 read it every frame
            // while hidden, one boxed bool a frame for each hidden avatar).
            if (Interop.Alive(body) && Owner.Go.ActiveInHierarchy())
            {
                if (_frame % (Shown ? 15 : 3) == 0 || !_initKnown)
                {
                    try { _init = body.IsAnimationInitialized; } catch { _init = false; }
                    _initKnown = true;
                }
                show = _init;
            }
            else _initKnown = false;

            if (show != Shown)
            {
                Shown = show;
                _model.Root.SetActive(show);
                if (show) _springs?.Reset();
                if (_transitionLines++ < MaxTransitionLines)
                    ModLog.Line($"- {ModLog.Stamp} avatar #{Number} {(show ? "shown: its body is active and initialized" : "hidden: its body is inactive or not initialized")}" +
                                $"{(show ? $", body layer {Owner.Go.layer} ({LayerMask.LayerToName(Owner.Go.layer)})" : "")}");
            }

            { var __m = Perf.SubBegin(); CheckVanilla(); Perf.SubEnd(Perf.Sub.Vanilla, __m); }
            if (!show) return;

            ApplyLayer();
            _model.RefreshMaterials();
            if (_frame++ % 6 == 0) UpdateDetail();
            // Not drawn by any camera: posed every fourth frame only, enough to keep its bounds
            // (which follow the root bone) where the body is, so it is drawn again when it comes into view.
            if (!DrawnNow && Owner != Bodies.Local && _frame % 4 != 0) return;
            { var __m = Perf.SubBegin(); _rig.Drive(); Perf.SubEnd(Perf.Sub.Retarget, __m); }
            if (!Detailed) { _wasDetailed = false; return; }
            if (!_wasDetailed) { _wasDetailed = true; _springs?.Reset(); }
            { var __m = Perf.SubBegin(); if (Settings.Current.MirrorCorrection) _rig.Correct(); Perf.SubEnd(Perf.Sub.Correction, __m); }
            if (_hands != null)
            {
                if (Owner == Bodies.Local) { var __f = Perf.SubBegin(); _hands.ApplyFingersOnly(Gloves.Left, Gloves.Right); Perf.SubEnd(Perf.Sub.Fingers, __f); }
                else
                {
                    // Another body: its own gloves, once RemoteHands has paired them with it.
                    var pair = RemoteHands.For(Owner);
                    if (pair?.Left != null && pair.Right != null) { var __f = Perf.SubBegin(); _hands.ApplyFingersOnly(pair.Left, pair.Right); Perf.SubEnd(Perf.Sub.Fingers, __f); }
                }
            }
            _mathCheck?.Step(_model.Nodes);
            // Last, once the pose is final.
            if (Settings.Current.SpringBones && _springs != null)
            {
                var t0 = Perf.Begin();
                _springs.Simulate(Clock.Dt);
                Perf.End(Perf.Part.Springs, t0);
            }
        }

        private void ApplyLayer()
        {
            var target = Owner.Go.Layer();
            if (target == Layer) return;
            var previous = Layer;
            Layer = target;
            _model.SetLayer(target);
            if (previous >= 0)
                ModLog.Headline($"{ModLog.Stamp} avatar #{Number} moved from layer {previous} to {target} ({LayerMask.LayerToName(target)}), following its body");
        }

        /// <summary>Hides the vanilla mesh, notices when the game shows it again, and restores it when the setting is off.</summary>
        private void CheckVanilla()
        {
            var mr = Owner.Renderer;
            if (!Interop.Alive(mr)) return;
            // Only while the avatar is shown: a hidden avatar leaves the game's own body visible.
            var setting = Owner == Bodies.Local ? Settings.Current.HideVanilla : Settings.Current.OthersHideVanilla;
            // The game's see-through outline of another player is this same renderer with its
            // materials swapped (SwapMaterialOutlineStrategy), so forceRenderingOff hides it too.
            // With others_outline = game the vanilla renderer draws again while the outline is on.
            var outline = Owner != Bodies.Local && WatchOutline(mr);
            if (setting && Shown && !(outline && Settings.Current.OthersOutline == OutlineMode.Game))
            {
                var off = mr.ForceRenderingOff();
                if (!_hidVanilla)
                {
                    _originalForceRenderingOff = off;
                    mr.forceRenderingOff = true;
                    _hidVanilla = true;
                    ModLog.Line($"- {ModLog.Stamp} avatar #{Number}: vanilla MeshRenderer of body {Owner.Label} hidden (forceRenderingOff was {off}, now True)");
                }
                else if (!off)
                {
                    VanillaUndone++;
                    if (VanillaUndone <= MaxUndoneLines || VanillaUndone % 100 == 0)
                        ModLog.Headline($"{ModLog.Stamp} avatar #{Number}: the game set forceRenderingOff back to False on body {Owner.Label} " +
                                        $"(time {VanillaUndone}; active={Owner.Go.activeInHierarchy}); set it again");
                    mr.forceRenderingOff = true;
                }
            }
            else if (_hidVanilla) RestoreVanilla(!setting ? (Owner == Bodies.Local ? "hide_vanilla = off" : "others_hide_vanilla = off") : !Shown ? "the avatar is hidden" : "others_outline = game and the game's outline is on");
        }

        private bool _outline;
        private int _outlineChecks, _outlineLines;
        public int OutlineChanges { get; private set; }

        /// <summary>
        /// Whether the game draws this body as its see-through outline now: one of the body
        /// renderer's materials uses an obscured-view shader (the dump's SwapMaterialOutlineStrategy
        /// swaps them in while RemotePlayerBodyOutlineRaycaster finds the player obstructed, or when
        /// it is downed far away, or forced). Read every third frame; each change is logged with the
        /// body's distance, since what triggered it is in game systems this mod does not read.
        /// </summary>
        private static readonly Dictionary<IntPtr, string> ObscuredShaders = new Dictionary<IntPtr, string>();

        private bool WatchOutline(MeshRenderer mr)
        {
            // The body has one material; the outline swaps it (SwapMaterialOutlineStrategy). Its
            // shader is read through sharedMaterial (no array) and named once per shader object: the
            // 0.8.2 check read the material array and every shader's name four times a second.
            if (_outlineChecks++ % 15 != 0) return _outline;
            var now = false;
            string shader = "";
            try
            {
                var m = mr.sharedMaterial;
                var sh = Interop.Alive(m) ? m.shader : null;
                if (Interop.Alive(sh))
                {
                    var key = sh.Pointer;
                    if (!ObscuredShaders.TryGetValue(key, out var hit))
                    {
                        var name = sh.name;
                        hit = name.IndexOf("Obscured", StringComparison.OrdinalIgnoreCase) >= 0 ? name : null;
                        if (ObscuredShaders.Count > 64) ObscuredShaders.Clear();
                        ObscuredShaders[key] = hit;
                    }
                    if (hit != null) { now = true; shader = hit; }
                }
                // Once a second the whole material array too, in case the outline is an added material.
                if (!now && _outlineChecks % 120 == 1)
                {
                    var mats = mr.sharedMaterials;
                    for (var i = 1; mats != null && i < mats.Length && !now; i++)
                    {
                        var mi = mats[i];
                        if (!Interop.Alive(mi) || !Interop.Alive(mi.shader)) continue;
                        var name = mi.shader.name;
                        if (name.IndexOf("Obscured", StringComparison.OrdinalIgnoreCase) >= 0) { now = true; shader = name; }
                    }
                }
            }
            catch { return _outline; }
            if (now != _outline)
            {
                _outline = now;
                OutlineChanges++;
                if (_outlineLines++ < 200)
                    ModLog.Line($"- {ModLog.Stamp} avatar #{Number}: the game's outline of body {Owner.Label} is {(now ? $"ON (shader `{shader}`)" : "off")}, " +
                                $"{Bodies.Dist(Owner.Horizontal)} away; others_outline = {Settings.Current.OthersOutline.ToString().ToLowerInvariant()}");
            }
            return _outline;
        }

        private void RestoreVanilla(string why)
        {
            if (!_hidVanilla) return;
            _hidVanilla = false;
            var mr = Owner.Renderer;
            if (!Interop.Alive(mr)) { ModLog.Line($"- {ModLog.Stamp} avatar #{Number}: vanilla MeshRenderer already destroyed, nothing to restore ({why})"); return; }
            mr.forceRenderingOff = _originalForceRenderingOff;
            ModLog.Line($"- {ModLog.Stamp} avatar #{Number}: vanilla MeshRenderer of body {Owner.Label} restored to forceRenderingOff={_originalForceRenderingOff} ({why})");
        }

        /// <summary>Once a second: was any renderer drawn, is the vanilla mesh still hidden, and the pose numbers.</summary>
        public void CheckOncePerSecond()
        {
            if (!Shown) { VisibleNow = false; return; }
            var visible = _model.AnyVisible();

            if (visible != VisibleNow && _transitionLines++ < MaxTransitionLines)
            {
                var vanilla = Interop.Alive(Owner.Renderer)
                    ? $"vanilla isVisible={Owner.Renderer.isVisible} forceRenderingOff={Owner.Renderer.forceRenderingOff}"
                    : "vanilla renderer gone";
                ModLog.Line($"- {ModLog.Stamp} avatar #{Number} {(visible ? "is drawn by a camera" : "is no longer drawn by any camera")} " +
                            $"(layer {Layer}; {vanilla}; {CameraWatch.MirrorState()})");
            }
            VisibleNow = visible;
            if (visible && !EverVisible)
            {
                EverVisible = true;
                FirstVisibleAt = DateTime.Now.ToString("HH:mm:ss");
                ModLog.Headline($"{ModLog.Stamp} avatar #{Number} drawn by a camera for the first time (layer {Layer} {LayerMask.LayerToName(Layer)})");
            }

            // The per-second pose lines: the first three per avatar, then only with log_verbose
            // (the line itself is built only then: it is a few hundred bytes of text).
            if (_poseLines++ < 3 || (Settings.Current.LogVerbose && _poseLines < MaxPoseLines))
            {
                var line = _rig.Sample();
                ModLog.Line($"- {ModLog.Stamp} avatar #{Number} pose: {line}");
                if (_springs != null && _springs.ChainCount > 0) ModLog.Line($"  - spring bones: {(Settings.Current.SpringBones ? _springs.Sample() : "off (spring_bones = off)")}");
                ModLog.Line($"  - {_rig.CorrectionLine}{(_hands != null && Owner == Bodies.Local ? "; fingers: " + _hands.FingerLine + $"; curls L {_hands.CurlLine(_hands.Left, Gloves.Left)}; R {_hands.CurlLine(_hands.Right, Gloves.Right)}" : "")}");
                if (Owner != Bodies.Local) ModLog.Line($"  - {OthersLine()}");
            }
        }

        /// <summary>For another body: what the log needs once a second.</summary>
        public string OthersLine()
        {
            var pair = RemoteHands.For(Owner);
            var gloves = pair?.Left == null ? "gloves left alone" :
                $"gloves L {(RemoteHands.Hidden(pair.Left) ? "hidden" : "shown")} R {(RemoteHands.Hidden(pair.Right) ? "hidden" : "shown")}, " +
                $"L {(pair.Left.PoseValid ? "live" : AvatarHands.Why(_hands?.Left, pair.Left))}, R {(pair.Right.PoseValid ? "live" : AvatarHands.Why(_hands?.Right, pair.Right))}";
            return $"other body {Owner.Label} (id {Owner.Id}) wears `{Assets.Name}`: {Bodies.Dist(Owner.Horizontal)} away, layer {Layer} ({LayerMask.LayerToName(Math.Max(Layer, 0))}), " +
                   $"{(Shown ? "shown" : "hidden")}, game outline {(_outline ? "on" : "off")} ({OutlineChanges} changes), body scale {(Interop.Alive(Owner.Tr) ? Owner.Tr.Lossy().y.ToString("0.###") : "- (body destroyed)")}; hand pair: {pair?.Line ?? "not looked for yet"}; {gloves}" +
                   $"{(_hands != null && pair?.Left != null ? $"; fingers: {_hands.FingerLine}" : "")}";
        }

        public void Destroy(string why)
        {
            RestoreVanilla(why);
            DestroyObjects();
            ModLog.Headline($"{ModLog.Stamp} avatar #{Number} on body {Owner.Label} removed: {why}");
        }

        private void DestroyObjects()
        {
            _model?.Destroy();
        }

        public string Describe() =>
            $"avatar #{Number} `{Assets.Name}` created {CreatedAt}, layer {Layer} ({LayerMask.LayerToName(Math.Max(Layer, 0))}), shown={Shown}, drawn now={VisibleNow}, " +
            $"first drawn {FirstVisibleAt}, vanilla hidden={_hidVanilla}, game undid the hiding {VanillaUndone} times";
    }
}
