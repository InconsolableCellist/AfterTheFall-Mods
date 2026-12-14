using System;
using System.Collections.Generic;
using System.Text;
using AtfAvatarProbe;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// The first-person avatar: a second copy of the avatar for the local player, sharing the
    /// meshes, textures and materials, posed by <see cref="BodySolver"/> from the head camera and
    /// the gloves, on a layer the head camera draws and the mirror does not. Shown whenever the
    /// local hands and the head camera exist, in the hub and in missions. The mirror instance
    /// (<see cref="AvatarInstance"/>) stays as it was, so the mirror shows the game's own pose.
    /// </summary>
    public static class FirstPerson
    {
        private const int MaxLines = 3600;

        public static AvatarModel Model { get; private set; }
        private static BodySolver _solver;
        private static AvatarHands _hands;
        private static FirstPersonMeshes _meshes;
        private static SpringBones _springs;
        public static bool Shown { get; private set; }
        public static bool Failed { get; private set; }
        public static string StateLine { get; private set; } = "not built yet";
        public static string BuildLine { get; private set; } = "";
        public static string LayerLine { get; private set; } = "";
        public static string LastLine { get; private set; } = "";
        public static string ScaleLine { get; private set; } = "";
        public static string FloorLine { get; private set; } = "";
        public static string EquipmentLine { get; private set; } = "";
        public static float LastFloor => _floor;

        /// <summary>One short line for the overlay.</summary>
        public static string HandsSummary => Model == null ? "-" : $"L {Short(_sources[0])}{(Hider.IsHidden(Gloves.Left) ? ", glove hidden" : "")}, R {Short(_sources[1])}{(Hider.IsHidden(Gloves.Right) ? ", glove hidden" : "")}";

        private static string Short(Glove.TargetSource s) => s == Glove.TargetSource.Live ? "live" : s == Glove.TargetSource.RestOnHandObject ? "rest pose" : s == Glove.TargetSource.HandObjectOnly ? "hand object" : "none";
        public static readonly List<string> SetupLines = new List<string>();
        public static float WorstWristMiss, WorstHeadMiss;
        private static int _lines, _built, _transitions;

        private static float _multiplier = 1f, _floor, _avatarHead = 1f;
        private static string _scaleSource = "", _floorSource = "";
        private static float _heldHead = float.NaN;
        /// <summary>Your standing head height above the floor (HeightEstimate.cs), reset at every scene, rebuild, F2 and F3.</summary>
        public static readonly HeightEstimate Height = new HeightEstimate();
        private static bool _floorAgreed;

        public static void ResetHeight(string why)
        {
            Height.Reset(Clock.Now);
            ModLog.Line($"- {ModLog.Stamp} first person: the standing-height estimate starts over ({why})");
        }
        private static float _lastBodyScale = float.NaN;
        private static bool _lastBodyActive;
        private static bool _usableLeft, _usableRight;

        /// <summary>Once a second: build, rebuild or remove.</summary>
        public static void Sync(bool mayBuild)
        {
            var assets = AvatarSource.Assets;
            if (Model != null && !Model.Alive) Remove("its objects were destroyed by the game (scene unload?); it is rebuilt");
            if (Model != null && (assets == null || Model.Assets != assets)) Remove(assets == null ? "the avatar file is unloaded" : "another avatar file was loaded");
            var wanted = Settings.Current.Enabled;
            if (Model != null && !wanted) Remove("your avatar is off (F3)");
            if (Model != null || Failed || !mayBuild || assets == null || !wanted) return;
            if (!LocalRig.Ready || !Gloves.Ready) { StateLine = !LocalRig.Ready ? "waiting for the head camera" : "waiting for the local hands"; return; }
            try { Create(assets); }
            catch (Exception e)
            {
                ModLog.Fail("building the first-person avatar", e);
                Failed = true;
                StateLine = $"FAILED to build: {e.GetType().Name}: {e.Message}";
                Model?.Destroy();
                Model = null;
            }
        }

        /// <summary>Forgets an earlier failure, for a new avatar file or changed settings.</summary>
        public static void ClearFailure() => Failed = false;

        public static void MarkFailed() { Failed = true; StateLine = "FAILED while driving (see the session log); not rebuilt until the avatar or the settings change"; }

        private static void Create(AvatarAssets assets)
        {
            ResetHeight("the first-person avatar is built: a scene, a rebuild, F2 or F3");
            var number = ++_built;
            ModLog.Section($"{ModLog.Stamp} first-person avatar #{number}");
            var log = new List<string>();
            var model = new AvatarModel(assets);
            if (!model.Build($"CustomAvatars first person #{number}", Gloves.Left.Tr.gameObject.scene, log))
            {
                foreach (var l in log) ModLog.Line("- " + l);
                model.Destroy();
                Failed = true;
                StateLine = "FAILED: none of the avatar's renderers has a mesh";
                ModLog.Problem("first-person avatar", StateLine);
                return;
            }
            var head = model.Bone("Head");
            _avatarHead = head != null ? Math.Max(1e-3f, head.Pos().y) : 1f;
            var hands = AvatarHands.Build(model, "first-person", false);
            var springs = new SpringBones();
            log.Add($"spring bones: {springs.Build(model, assets.Manifest)}");
            log.AddRange(springs.Lines);
            var solver = new BodySolver(model);
            log.AddRange(solver.BuildLines);
            log.AddRange(hands.Lines);
            log.Add($"fingers: {hands.SkinCheck(model)}");
            log.Add("physics: the hierarchy has Transforms, SkinnedMeshRenderers and MeshRenderers only, no collider and no rigidbody, so nothing of the game's can collide with it or hit it with a raycast");
            SetupLines.Clear();
            SetupLines.AddRange(log);
            foreach (var l in log) ModLog.Line("- " + l);
            if (!solver.Ok)
            {
                model.Destroy();
                Failed = true;
                StateLine = "FAILED: the avatar cannot be posed (no hips or head bone)";
                ModLog.Problem("first-person avatar", StateLine);
                return;
            }
            foreach (var r in model.Renderers) if (Interop.Alive(r) && r is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = true;
            Model = model;
            _solver = solver;
            _hands = hands;
            _meshes = new FirstPersonMeshes(model);
            _springs = springs;
            Shown = false;
            ChooseLayer();
            BuildLine = $"first-person avatar #{number} `{assets.Name}` built in {model.BuildMs:F1} ms: {model.Nodes.Length} objects, {model.Renderers.Count} renderers; {LayerLine}";
            StateLine = "built";
            ModLog.Headline($"{ModLog.Stamp} {BuildLine}");
        }

        /// <summary>
        /// The local hands' layer, which the head camera draws and the mirror cameras do not. If
        /// the cameras' masks say otherwise, the game's hideInMirrorRenderLayer is tried; the
        /// choice and the check are logged.
        /// </summary>
        private static void ChooseLayer()
        {
            var main = CameraWatch.WidestMainMask;
            var mirror = CameraWatch.MirrorMask;
            bool Fits(int layer) => layer >= 0 && layer < 32 && (main == 0 || (main & (1 << layer)) != 0) && (mirror & (1 << layer)) == 0;
            var hands = Gloves.HandLayer;
            var alt = LocalRig.HideInMirrorLayer;
            int layer;
            string why;
            if (Fits(hands)) { layer = hands; why = "the local hands' layer"; }
            else if (Fits(alt)) { layer = alt; why = $"the game's hideInMirrorRenderLayer, because the hands' layer {hands} does not fit the camera masks"; }
            else { layer = hands >= 0 ? hands : 0; why = $"the local hands' layer, although the camera masks do not confirm it (hideInMirrorRenderLayer {alt})"; }
            var check = $"head camera mask {(main == 0 ? "not seen yet" : $"0x{main:X8} {((main & (1 << layer)) != 0 ? "draws it" : "DOES NOT draw it")}")}, " +
                        $"mirror masks {(mirror == 0 ? "not seen yet" : $"0x{mirror:X8} {((mirror & (1 << layer)) != 0 ? "DRAW it" : "do not draw it")}")}";
            if (Model.SetLayer(layer) || LayerLine.Length == 0)
            {
                LayerLine = $"layer {layer} ({LocalRig.LayerName(layer)}), {why}; {check}; hideInMirrorRenderLayer {alt} ({LocalRig.LayerName(alt)}), mirrorOnlyRenderLayer {LocalRig.MirrorOnlyLayer} ({LocalRig.LayerName(LocalRig.MirrorOnlyLayer)})";
                ModLog.Line($"- {ModLog.Stamp} first-person avatar on {LayerLine}");
            }
        }

        /// <summary>Per frame, from OnLateUpdate, after the gloves are read.</summary>
        public static void Drive()
        {
            if (Model == null) { Hider.Apply(false, false); return; }
            if (!Model.Alive) { Hider.Apply(false, false); return; }
            var show = LocalRig.Ready && Gloves.Ready;
            if (show != Shown)
            {
                Shown = show;
                Model.Root.SetActive(show);
                if (show) _springs?.Reset();
                StateLine = show ? "shown" : "hidden: no head camera or no local hands";
                if (_transitions++ < 100) ModLog.Line($"- {ModLog.Stamp} first-person avatar {StateLine}");
            }
            if (!show) { Hider.Apply(false, false); return; }

            if (Clock.Frame % 60 == 0) ChooseLayer();
            Model.RefreshMaterials();
            var cam = LocalRig.HeadTr;
            var __fl = Perf.SubBegin();
            _floor = Floor();
            _multiplier = Multiplier(cam.Pos().y - _floor);
            Perf.SubEnd(Perf.Sub.Floor, __fl);

            var __tg = Perf.SubBegin();
            var l = Target(true, out _usableLeft);
            var r = Target(false, out _usableRight);
            Perf.SubEnd(Perf.Sub.HandTargets, __tg);
            var __bs = Perf.SubBegin();
            var space = LocalRig.Base;
            _solver.Solve(cam.Pos(), cam.Rot(), _floor, _multiplier, Clock.Dt, l, r,
                          Interop.Alive(space) ? (space.Pos(), space.Rot()) : ((Vector3, Quaternion)?)null);
            Perf.SubEnd(Perf.Sub.BodySolve, __bs);
            if (_hands.Usable(_hands.Left, Gloves.Left)) _hands.ApplyFingers(_hands.Left, Gloves.Left, Gloves.Left.Frame);
            if (_hands.Usable(_hands.Right, Gloves.Right)) _hands.ApplyFingers(_hands.Right, Gloves.Right, Gloves.Right.Frame);
            _meshes?.Update(Settings.Current.FirstPersonBody, Settings.Current.FpKeepWeight, Settings.Current.BuildBudgetMs);
            _solver.ApplyBodyMode(_meshes != null && _meshes.ReadyFor(Settings.Current.FirstPersonBody));
            // Last, once the pose is final: chains under the hidden head are skipped.
            if (Settings.Current.SpringBones) _springs?.Simulate(Clock.Dt);
            if (Clock.Frame % 45 == 0)
            {
                // Right after posing; the once-a-second line measures again, so a finger pose
                // that something overwrites between frames shows as a difference.
                _curlAfterApply[0] = _hands.CurlLine(_hands.Left, Gloves.Left);
                _curlAfterApply[1] = _hands.CurlLine(_hands.Right, Gloves.Right);
            }
            var __h = Perf.SubBegin();
            Hider.Apply(_usableLeft, _usableRight);
            Perf.SubEnd(Perf.Sub.Hider, __h);
            WorstHeadMiss = Math.Max(WorstHeadMiss, _solver.HeadMiss);
        }

        private static readonly Glove.TargetSource[] _sources = new Glove.TargetSource[2];
        private static readonly string[] _curlAfterApply = { "", "" };

        /// <summary>
        /// The arm target for one side, from whatever the glove gives. The glove may be hidden
        /// (<paramref name="hideGlove"/>) only when the avatar's hand rotation comes from the glove's
        /// own bones (live, or the rest pose on the hand object) and the avatar has a knuckle frame.
        /// </summary>
        private static (Vector3, Quaternion, Vector3)? Target(bool left, out bool hideGlove)
        {
            var s = _hands.For(left);
            var g = left ? Gloves.Left : Gloves.Right;
            var arm = left ? _solver.Arms.Left : _solver.Arms.Right;
            hideGlove = false;
            var source = _hands.WristTarget(s, g, out var pos, out var rot, out var fingers);
            _sources[left ? 0 : 1] = source;
            if (source == Glove.TargetSource.None) { if (arm != null) arm.HandFit = 1f; return null; }
            if (arm != null) arm.HandFit = s.Fit;
            // A hand's rotation is taken from the glove only once its decisions are made (the
            // live bones or the rest pose on the hand object). Before that the paw keeps its rest
            // angle on the forearm and the glove stays.
            var rotationFromGlove = s.Ok && g.RotationKnown && (source == Glove.TargetSource.Live || source == Glove.TargetSource.RestOnHandObject);
            if (arm != null) arm.UseRotation = rotationFromGlove;
            hideGlove = rotationFromGlove;
            if (!rotationFromGlove) fingers = Vector3.zero;

            // A target that cannot be the player's hand: the arm eases to a rest at the side and
            // the glove shows again until the target is sane (see Implausible).
            var e = _episodes[left ? 0 : 1];
            var bad = Implausible(left, g, arm, pos, out var why);
            var dt = Mathf.Clamp(Clock.Dt, 0f, 0.1f);
            if (bad) { e.BadFor += dt; e.GoodFor = 0f; } else { e.GoodFor += dt; e.BadFor = 0f; }
            if (!e.Active && e.BadFor > 0.2f) { e.Active = true; e.Since = Clock.Now; Episode(left, g, true, why); }
            else if (e.Active && e.GoodFor > 0.5f) { e.Active = false; Episode(left, g, false, $"sane again after {Clock.Now - e.Since:0.0} s"); }
            e.Blend = Mathf.MoveTowards(e.Blend, e.Active ? 1f : 0f, dt / 0.3f);
            if (e.Blend > 0f && arm != null && Interop.Alive(arm.Upper))
            {
                var outward = left ? -_solver.BodyRight : _solver.BodyRight;
                var length = arm.LastNatural > 0.05f ? arm.LastNatural : 0.6f * Model.Nodes[0].Lossy().y;
                var side = arm.Upper.Pos() + Vector3.down * (0.92f * length) + outward * (0.12f * length) + _solver.BodyForward * (0.08f * length);
                pos = Vector3.Lerp(pos, side, e.Blend);
                if (e.Active)
                {
                    arm.UseRotation = false;
                    hideGlove = false;
                    fingers = Vector3.zero;
                }
            }
            return (pos, rot, fingers);
        }

        private sealed class EpisodeState
        {
            public bool Active;
            public float BadFor, GoodFor, Blend, Since, SeenMove = -2f;
            public Vector3 CtrlAtMove;
        }

        private static readonly EpisodeState[] _episodes = { new EpisodeState(), new EpisodeState() };
        public static int Episodes { get; private set; }

        /// <summary>
        /// The glove target cannot be where the player's hand is when it is more than 1.2 arm
        /// lengths from the shoulder, or when the game's hand object has not moved for half a second
        /// while the controller has moved more than 5 cm. The 0.5.0 session showed the second: the
        /// right glove's hand object and finger matrices both stayed put for 22 s (the finger curls
        /// did not change by a degree) while the owner walked away from them.
        /// </summary>
        private static bool Implausible(bool left, Glove g, ArmSolver.Arm arm, Vector3 target, out string why)
        {
            why = "";
            var e = _episodes[left ? 0 : 1];
            var ctrl = left ? LocalRig.LeftController : LocalRig.RightController;
            var now = Clock.Now;
            if (g == null || !Interop.Alive(ctrl)) return false;
            if (g.LastMoveChange != e.SeenMove) { e.SeenMove = g.LastMoveChange; e.CtrlAtMove = ctrl.Pos(); }
            var ctrlMoved = (ctrl.Pos() - e.CtrlAtMove).magnitude;
            if (g.LastMoveChange >= 0f && now - g.LastMoveChange > 0.5f && ctrlMoved > 0.05f)
            {
                why = $"the hand object has not moved for {now - g.LastMoveChange:0.0} s while the controller moved {ctrlMoved:0.00} m";
                return true;
            }
            if (arm != null && arm.LastNatural > 0.05f && Interop.Alive(arm.Upper))
            {
                var d = (target - arm.Upper.Pos()).magnitude;
                if (d > 1.2f * arm.LastNatural) { why = $"the target is {d:0.00} m from the shoulder, {d / arm.LastNatural:0.0} arm lengths"; return true; }
            }
            return false;
        }

        private static void Episode(bool left, Glove g, bool start, string why)
        {
            if (start) Episodes++;
            var ctrl = left ? LocalRig.LeftController : LocalRig.RightController;
            string P(Transform t) => Interop.Alive(t) ? Interop.Vec(t.Pos()) : "-";
            ModLog.Headline($"{ModLog.Stamp} {(left ? "left" : "right")} hand: {(start ? "IMPLAUSIBLE TARGET, the arm rests at the side and the glove shows" : "target back to normal")} ({why}); " +
                            $"hand object {P(g?.Tr)}, controller {P(ctrl)}, head {P(LocalRig.Head?.transform)}; " +
                            $"finger matrices last changed {(g == null || g.LastPoseChange < 0 ? "never" : $"{Clock.Now - g.LastPoseChange:0.0} s ago")}");
        }

        // Floor evidence.
        private static float _offsetSum, _offsetCount, _activeSince = -1f;
        private static float _learnedOffset = float.NaN;
        private static float _rayY = float.NaN;
        private static string _rayHit = "not cast yet";
        private static long _rayFrame;

        /// <summary>
        /// The ground the player stands on. The 0.2.0 session showed the play space's base about
        /// 0.30 m above the local body's root whenever the body was active (base 0.377 to 0.399,
        /// body root 0.078 to 0.093), and the game's own body scaler measured the head from the
        /// body's root (head 1.85 m above it at scale 1.1). So the body's root is the ground.
        /// Choice, in order: the local body's root while it is active and initialized; the play
        /// space's base minus the offset learned while the body was active; the ground found by a
        /// ray cast straight down from the head camera (colliders only, triggers and the players'
        /// own layers left out); the play space's base. Every candidate is logged once a second,
        /// including the hands' root (the object named after the player), with its horizontal
        /// distance from the camera.
        /// </summary>
        /// <summary>Every 30th frame: the frame the per-frame code also writes its text for the log and status page.</summary>
        private static bool TextFrame => Clock.Frame % 30 == 0;

        private static Transform _bodyTr;
        private static GameObject _bodyGo;
        private static IntPtr _bodyTrOf;
        private static bool _bodyActive, _bodyInit;
        private static long _bodyActiveFrame = -1, _bodyInitFrame = -100;

        /// <summary>
        /// The local body active and its animation initialised: read once per frame for both users,
        /// and the game's IsAnimationInitialized (boxed through the interop) every tenth frame.
        /// </summary>
        private static bool BodyActive(Il2CppVertigo.Snowbreed.PlayerBodyBehaviour body)
        {
            if (_bodyActiveFrame == Clock.Frame) return _bodyActive;
            _bodyActiveFrame = Clock.Frame;
            BodyTr(body);
            var active = _bodyGo.ActiveInHierarchy();
            if (!active) { _bodyInitFrame = -100; _bodyActive = false; return false; }
            if (Clock.Frame - _bodyInitFrame >= 10) { _bodyInitFrame = Clock.Frame; try { _bodyInit = body.IsAnimationInitialized; } catch { _bodyInit = false; } }
            _bodyActive = _bodyInit;
            return _bodyActive;
        }

        /// <summary>The body's transform, fetched once per body object (each `.transform` call makes a new wrapper).</summary>
        private static Transform BodyTr(Il2CppVertigo.Snowbreed.PlayerBodyBehaviour body)
        {
            if (body.Pointer != _bodyTrOf || !Interop.Alive(_bodyTr)) { _bodyTr = body.transform; _bodyGo = body.gameObject; _bodyTrOf = body.Pointer; _bodyActiveFrame = -1; _bodyInitFrame = -100; }
            return _bodyTr;
        }

        private static float Floor()
        {
            var body = Bodies.Local?.Body ?? LocalRig.BodyHint;
            var bodyActive = false;
            var bodyY = float.NaN;
            try
            {
                if (Interop.Alive(body))
                {
                    bodyY = BodyTr(body).Pos().y;
                    bodyActive = BodyActive(body);
                }
            }
            catch { }
            var baseY = Interop.Alive(LocalRig.Base) ? LocalRig.Base.Pos().y : float.NaN;
            var cam = LocalRig.HeadTr.Pos();
            var now = Clock.Now;

            // Learn the base-to-ground offset while the body stands on the ground.
            if (bodyActive && !float.IsNaN(bodyY) && !float.IsNaN(baseY))
            {
                if (_activeSince < 0f) _activeSince = now;
                if (now - _activeSince > 2f && Math.Abs(baseY - bodyY) < 1.5f)
                {
                    _offsetSum += baseY - bodyY;
                    _offsetCount++;
                    var learned = _offsetSum / _offsetCount;
                    if (float.IsNaN(_learnedOffset) || Math.Abs(learned - _learnedOffset) > 0.02f)
                        ModLog.Line($"- {ModLog.Stamp} floor: the play space's base is {learned:0.000} m above the local body's root (mean of {_offsetCount:0} frames while the body was active)");
                    _learnedOffset = learned;
                }
            }
            else _activeSince = -1f;

            // The ray, every frame: cheap, and it follows uneven ground.
            // Every third frame: the ray's bool result is boxed through the interop.
            if (Clock.Frame - _rayFrame >= 3)
            {
                _rayFrame = Clock.Frame;
                _rayY = float.NaN;
                try
                {
                    var mask = ~0;
                    if (Gloves.HandLayer >= 0) mask &= ~(1 << Gloves.HandLayer);
                    var bodyLayer = Bodies.ReferenceLayer;
                    if (bodyLayer >= 0) mask &= ~(1 << bodyLayer);
                    if (Physics.Raycast(cam, Vector3.down, out var hit, 3f, mask, QueryTriggerInteraction.Ignore))
                    {
                        _rayY = hit.m_Point.y;   // the field: the point property is boxed through the interop
                        if (Clock.Frame % 90 == 0)
                            _rayHit = $"`{Interop.Name(hit.collider)}` layer {hit.collider.gameObject.layer} ({LocalRig.LayerName(hit.collider.gameObject.layer)}) at {hit.point.y:0.000}";
                    }
                    else if (Clock.Frame % 90 == 0) _rayHit = "nothing within 3 m";
                }
                catch (Exception e) { ModLog.Fail("casting the floor ray", e); }
            }

            float floor;
            var rayOk = !float.IsNaN(_rayY) && cam.y - _rayY > 0.4f && cam.y - _rayY < 2.6f;
            // For the standing-height estimate: the floor under you is the one the ray sees, and the
            // play space's base (less its learned offset when known) agrees with it within 10 cm.
            var baseFloor = float.IsNaN(baseY) ? float.NaN : float.IsNaN(_learnedOffset) ? baseY : baseY - _learnedOffset;
            _floorAgreed = rayOk && (float.IsNaN(baseFloor) || Math.Abs(baseFloor - _rayY) < 0.1f);
            if (bodyActive && !float.IsNaN(bodyY)) { floor = bodyY; _floorSource = "the local body's root (active)"; }
            else if (!float.IsNaN(_learnedOffset) && !float.IsNaN(baseY)) { floor = baseY - _learnedOffset; _floorSource = !TextFrame ? _floorSource : $"the play space's base minus the learned {_learnedOffset:0.000} m"; }
            else if (rayOk) { floor = _rayY; _floorSource = "the ray cast down from the head camera"; }
            else if (!float.IsNaN(baseY)) { floor = baseY; _floorSource = "the play space's base (nothing better known)"; }
            else { floor = cam.y - 1.6f; _floorSource = "nothing: 1.6 m below the camera"; }

            var handsRoot = Gloves.RootTransform;
            var rootXZ = !TextFrame ? float.NaN : Interop.Alive(handsRoot) ? new Vector2(handsRoot.Pos().x - cam.x, handsRoot.Pos().z - cam.z).magnitude : float.NaN;
            if (TextFrame) FloorLine = $"floor {floor:0.000} from {_floorSource}; camera at {cam.y:0.000}; candidates: local body root {Y(bodyY)}{(float.IsNaN(bodyY) ? "" : bodyActive ? " (active)" : " (inactive)")}, " +
                        $"play space base {Y(baseY)}, learned base offset {Y(_learnedOffset)}, ray {Y(_rayY)} (hit {_rayHit}), " +
                        $"hands' root {Y(Gloves.RootY)} ({(float.IsNaN(rootXZ) ? "-" : $"{rootXZ:0.00} m from the camera horizontally")})";
            return floor;
        }

        private static string Y(float y) => float.IsNaN(y) ? "-" : y.ToString("0.000");

        private static float _lastActiveScale = float.NaN, _activeScaleSince = -1f, _shownMultiplier = float.NaN;

        /// <summary>
        /// The factor on the avatar's stored root scale. The mirror instance's when it is shown,
        /// so both match. Else the game's body scale last seen while the body was active and
        /// steady: 0.2.0 showed the inactive body keeps scale 1 until it is switched on and the
        /// game's scaler then raises it (to 1.1 for the owner), so the inactive scale is not the
        /// player's. Before the body was ever active, an estimate the way the game's
        /// PlayerBodyScaler works: the head's height above the ground held for 2 s, over the game
        /// rig's rest head height, clamped to the scaler's 0.9 to 1.1. The result moves at most 0.2
        /// per second, so the first-person avatar does not jump when the mirror instance appears.
        /// Nothing measured here is ever written to anything of the game's.
        /// </summary>
        private static float Multiplier(float headHeight)
        {
            var setting = Settings.Current.Scale;
            var mirror = Bodies.Local?.Avatar;
            var body = Bodies.Local?.Body ?? LocalRig.BodyHint;
            var rigBody = body ?? Bodies.NearestToCamera()?.Body;
            var bodyScale = float.NaN;
            var bodyActive = false;
            var now = Clock.Now;
            try
            {
                if (Interop.Alive(body))
                {
                    bodyScale = BodyTr(body).Lossy().y;
                    bodyActive = BodyActive(body);
                }
            }
            catch { }
            if (!float.IsNaN(bodyScale) && (float.IsNaN(_lastBodyScale) || Math.Abs(bodyScale - _lastBodyScale) > 1e-4f || bodyActive != _lastBodyActive))
            {
                if (_bodyScaleLines++ < 20 || Settings.Current.LogVerbose) ModLog.Line($"- {ModLog.Stamp} local body scale {(float.IsNaN(_lastBodyScale) ? "first read" : $"{_lastBodyScale:0.###} ->")} {bodyScale:0.###} while the body is {(bodyActive ? "active" : "inactive")}");
                _lastBodyScale = bodyScale;
                _lastBodyActive = bodyActive;
                _activeScaleSince = now;
            }
            if (bodyActive && now - _activeScaleSince > 2f) _lastActiveScale = bodyScale;

            Height.Add(now, headHeight, _floorAgreed);
            _heldHead = Height.Value;
            var gameScale = LocalRig.GameScale;

            var gameHead = Interop.Alive(rigBody) ? Bodies.GameRestHead(rigBody) : float.NaN;
            float m;
            if (mirror != null && mirror.Shown && mirror.Multiplier > 0f) { m = mirror.Multiplier; _scaleSource = "the mirror instance's"; }
            else if (!float.IsNaN(_lastActiveScale) && !float.IsNaN(gameHead))
            {
                m = gameHead * _lastActiveScale / _avatarHead * setting;
                _scaleSource = !TextFrame ? _scaleSource : $"the game's body scale {_lastActiveScale:0.###} last seen while the body was active x game head {gameHead:0.###} m / avatar head {_avatarHead:0.###} m x scale {ModSettings.F(setting)}";
            }
            else if (!float.IsNaN(gameScale) && !float.IsNaN(gameHead))
            {
                // The game's own scaler for the local player (PlayerBodyScaler.Scale through the
                // local pawn): what the other players see this body at.
                m = gameHead * gameScale / _avatarHead * setting;
                _scaleSource = !TextFrame ? _scaleSource : $"the game's body scale {gameScale:0.###} from its PlayerBodyScaler x game head {gameHead:0.###} m / avatar head {_avatarHead:0.###} m x scale {ModSettings.F(setting)}";
            }
            else if (!float.IsNaN(_heldHead) && !float.IsNaN(gameHead))
            {
                var estimate = Mathf.Clamp(_heldHead / gameHead, 0.9f, 1.1f);
                m = gameHead * estimate / _avatarHead * setting;
                _scaleSource = !TextFrame ? _scaleSource : $"an estimate of the game's body scale, {estimate:0.###} = standing head height {_heldHead:0.###} m (80th percentile of {Height.Count} standing samples) / game head {gameHead:0.###} m ({(body != null ? "local body's rig" : "the nearest body's rig")}) clamped to 0.9..1.1, x game head / avatar head {_avatarHead:0.###} m x scale {ModSettings.F(setting)}";
            }
            else if (!float.IsNaN(_heldHead))
            {
                m = _heldHead / _avatarHead * setting;
                _scaleSource = !TextFrame ? _scaleSource : $"no game rig known: standing head height {_heldHead:0.###} m / avatar head {_avatarHead:0.###} m x scale {ModSettings.F(setting)}";
            }
            else { m = setting; _scaleSource = "nothing to measure yet: the setting scale alone"; }

            // At most 0.2 per second, after the first value.
            if (float.IsNaN(_shownMultiplier)) _shownMultiplier = m;
            else
            {
                var step = 0.2f * Mathf.Clamp(Clock.Dt, 0f, 0.1f);
                _shownMultiplier = Mathf.MoveTowards(_shownMultiplier, m, step);
            }
            var handScale = TextFrame && Gloves.Left != null && Gloves.Left.Alive ? Gloves.Left.Tr.Lossy().y : float.NaN;
            if (TextFrame) ScaleLine = $"x{_shownMultiplier:0.###} (moving toward x{m:0.###}) from {_scaleSource}; for comparison: mirror instance {(mirror != null ? $"x{mirror.Multiplier:0.###}{(mirror.Shown ? "" : " (hidden)")}" : "none")}, " +
                        $"local body scale {Y(bodyScale)}{(float.IsNaN(bodyScale) ? "" : bodyActive ? " (active)" : " (inactive)")}, last active scale {Y(_lastActiveScale)}, hand object scale {Y(handScale)}, standing head height {Y(_heldHead)} m ({Height.Count} samples, {Height.LastReason}, {Height.Jumps} jumps), game scaler {Y(LocalRig.GameScale)}";
            return _shownMultiplier;
        }

        /// <summary>Once a second while shown: the numbers the next session is read from.</summary>
        private static int _bodyScaleLines;

        private static int _checks;

        /// <summary>
        /// The first-person state line. Built every second for the first ten seconds of an
        /// avatar and with log_verbose, otherwise every tenth second: it reads the game's equipment
        /// (GetComponentsInChildren arrays) and builds a long string, and nothing needs it more often.
        /// </summary>
        public static void CheckOncePerSecond()
        {
            if (Model == null || !Shown || _solver == null) return;
            if (_checks++ > 10 && !Settings.Current.LogVerbose && _checks % 10 != 0) return;
            var cam = LocalRig.HeadTr;
            var sb = new StringBuilder();
            sb.Append($"head {cam.Pos().y - _floor:0.000} m above the floor; {FloorLine}; scale {ScaleLine}; ");
            sb.Append($"hips {_solver.HipsHeight:0.000} m above the floor, sitting {_solver.Sitting:0.00}{_solver.Bent}, torso yaw {_solver.BodyYaw:0} vs head {_solver.HeadYaw:0}, head bone miss {_solver.HeadMiss:0.000} m, {_solver.Steps} steps, hips {_solver.HipsLag:+0.00;-0.00} m in front of their place under the head, moving {_solver.HipsSpeed:0.0} m/s{(_solver.HipsSpeed > 0.5f ? " (feet glide)" : "")}; ");
            foreach (var left in new[] { true, false })
            {
                var arm = left ? _solver.Arms.Left : _solver.Arms.Right;
                var leg = left ? _solver.Legs.Left : _solver.Legs.Right;
                var g = left ? Gloves.Left : Gloves.Right;
                var s = _hands.For(left);
                var held = Gloves.Holding(g);
                var source = _sources[left ? 0 : 1];
                sb.Append($"{(left ? "L" : "R")} arm: target from {SourceText(source)}; {(source != Glove.TargetSource.None ? ArmSolver.Describe(arm) : "hangs at rest")}; " +
                          $"fingers {(_hands.Usable(s, g) ? "from the glove" : $"at rest ({AvatarHands.Why(s, g)})")}; ");
                if (g != null && s != null && s.Ok)
                    sb.Append($"hand size: glove wrist to middle base {(s.GloveLength > 0f ? $"{s.GloveLength:0.000} m" : "-")}, avatar {s.RestWristToMiddle * Model.Nodes[0].Lossy().y:0.000} m" +
                              $"{(s.GloveLength > 0f ? $", ratio avatar/glove {s.RestWristToMiddle * Model.Nodes[0].Lossy().y / s.GloveLength:0.00}" : "")} (hand_fit x{s.Fit:0.00}); ");
                sb.Append($"curls in degrees, right after posing: {_curlAfterApply[left ? 0 : 1]}; now: {_hands.CurlLine(s, g)}; ");
                sb.Append($"holding {(held == null ? "unreadable" : held.Value ? "something" : "nothing")}{(Hider.IsHidden(g) ? ", glove hidden" : ", glove shown")}; ");
                sb.Append($"{(left ? "L" : "R")} leg: {LegSolver.Describe(leg, _floor)}; ");
                if (source != Glove.TargetSource.None && arm != null && arm.LastMiss > WorstWristMiss) WorstWristMiss = arm.LastMiss;
            }
            sb.Append($"spring bones: {(_springs == null ? "-" : Settings.Current.SpringBones ? _springs.Sample() : "off")}; ");
            sb.Append($"body shown: {_solver.BodyModeLine}; meshes: {(_meshes != null ? _meshes.Line : "-")}; ");
            sb.Append($"glove hiding {Settings.Current.GloveHiding.ToString().ToLowerInvariant()}: {(Settings.Current.GloveHiding == GloveHide.Patch ? GloveRenderPatch.Sample() : Settings.Current.GloveHiding == GloveHide.Material ? GloveMaterial.State : Settings.Current.GloveHiding == GloveHide.Blocker ? Hider.StateLine : "off")}; ");
            try
            {
                EquipmentLine = Displays.Describe(_solver.ChestPosition, _solver.BodyRight, _solver.BodyForward, cam.Pos());
                sb.Append(EquipmentLine);
            }
            catch (Exception e) { ModLog.Fail("describing the equipment", e); }
            LastLine = sb.ToString();
            // The first three, then only with log_verbose (the 10 s summary has the state).
            if (_lines++ < 3 || (Settings.Current.LogVerbose && _lines < MaxLines)) ModLog.Line($"- {ModLog.Stamp} first person: {LastLine}");
        }

        private static string SourceText(Glove.TargetSource s)
        {
            switch (s)
            {
                case Glove.TargetSource.Live: return "the glove's live bones";
                case Glove.TargetSource.RestOnHandObject: return "the glove's rest pose on its hand object (fingers at rest)";
                case Glove.TargetSource.HandObjectOnly: return "the hand object's position alone (rotation not from the glove until its decisions are made; glove kept)";
                default: return "nothing";
            }
        }

        /// <summary>The hand-size line for status.md: the avatar's and the glove's wrist-to-middle lengths and their ratio.</summary>
        public static string HandSizeLine()
        {
            if (_hands == null || Model == null) return "no first-person avatar";
            var sb = new StringBuilder();
            foreach (var left in new[] { true, false })
            {
                var s = _hands.For(left);
                if (s == null || !s.Ok) continue;
                var avatar = s.RestWristToMiddle * Model.Nodes[0].Lossy().y;
                sb.Append($"{s.Name}: avatar wrist to middle base {avatar:0.000} m, glove {(s.GloveLength > 0f ? $"{s.GloveLength:0.000} m, avatar/glove {avatar / s.GloveLength:0.00}" : "not measured yet")}; ");
            }
            return sb.Length == 0 ? "no hand frame on the avatar" : sb + $"hand_fit {ModSettings.F(Settings.Current.HandFitAmount)}";
        }

        public static void Remove(string why)
        {
            Hider.RemoveAll(why);
            if (Model == null) return;
            try { _solver?.Release(); } catch { }
            try { _meshes?.Dispose(); } catch { }
            _meshes = null;
            Model.Destroy();
            Model = null;
            _solver = null;
            _hands = null;
            Shown = false;
            StateLine = $"removed: {why}";
            ModLog.Headline($"{ModLog.Stamp} first-person avatar removed: {why}");
        }

        public static string Describe()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"- state: {StateLine}{(Failed ? " (not retried until the avatar or the settings change)" : "")}");
            if (BuildLine.Length > 0) sb.AppendLine($"- {BuildLine}");
            if (LayerLine.Length > 0) sb.AppendLine($"- {LayerLine}");
            foreach (var l in SetupLines) if (l.StartsWith("rest") || l.StartsWith("arms") || l.StartsWith("legs")) sb.AppendLine($"- {l}");
            if (_hands != null) foreach (var l in _hands.Lines) sb.AppendLine($"- {l}");
            sb.AppendLine($"- hand size: {HandSizeLine()}");
            sb.AppendLine($"- body shown in first person: {(_solver != null ? _solver.BodyModeLine : "-")}; meshes: {(_meshes != null ? _meshes.Line : "-")}");
            sb.AppendLine($"- worst this session: wrist miss {WorstWristMiss:0.000} m, head bone miss {WorstHeadMiss:0.000} m");
            if (LastLine.Length > 0) sb.AppendLine($"- last second: {LastLine}");
            return sb.ToString();
        }
    }
}
