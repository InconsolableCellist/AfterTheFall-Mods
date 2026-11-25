using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AtfAvatarProbe
{
    /// <summary>
    /// The figure for one body: a cube per joint and a stretched cube per link, placed each
    /// frame from <c>PlayerBodyBehaviour.GetBonePosition</c>, plus an optional waving flag drawn
    /// by a SkinnedMeshRenderer. The only thing it changes on the game's objects is
    /// <c>forceRenderingOff</c> on the body's MeshRenderer, and it puts that back.
    /// </summary>
    public sealed class Figure
    {
        private const int MaxTransitionLines = 100;
        private const int MaxUndoneLines = 10;

        private static int _numbered;

        public readonly TrackedBody Owner;
        public readonly int Number;
        public readonly ProbeSkeleton Skeleton;
        public int Layer = -1;
        public bool Shown { get; private set; }
        public bool RootLost { get; private set; }

        private readonly GameObject _root;
        private readonly Transform[] _joints;
        private readonly MeshRenderer[] _jointRenderers;
        private readonly Transform[] _links;
        private readonly MeshRenderer[] _linkRenderers;
        private readonly Vector3[] _pos;
        private readonly Quaternion[] _rot;
        private int _materialGeneration = -1;
        private float _appliedJoint = -1f, _appliedLink = -1f, _appliedScale = -1f;
        private int _transitionLines;

        // The vanilla body's MeshRenderer.
        private bool _hidVanilla;
        private bool _originalForceRenderingOff;
        public int VanillaUndone;

        // The skinned flag.
        private GameObject _flagRoot;
        private Transform _flagBone1;
        private SkinnedMeshRenderer _flagRenderer;
        private bool _flagFailed;

        // Visibility, sampled once a second.
        public bool EverVisible, VisibleNow, FlagEverVisible, FlagVisibleNow;
        public string FirstVisibleAt = "never";
        public string FlagFirstVisibleAt = "never";
        public readonly string CreatedAt = DateTime.Now.ToString("HH:mm:ss");

        // For the lag measure: the head bone as placed this frame.
        public Vector3 LastHead;
        public int LastHeadFrame = -1;
        public int HeadBone => Skeleton.HeadJoint >= 0 ? Skeleton.JointBone[Skeleton.HeadJoint] : -1;

        private Figure(TrackedBody owner, ProbeSkeleton skeleton)
        {
            Owner = owner;
            Skeleton = skeleton;
            Number = ++_numbered;
            _pos = new Vector3[skeleton.JointBone.Length];
            _rot = new Quaternion[skeleton.JointBone.Length];

            _root = new GameObject($"AtfAvatarProbe figure #{Number}");
            _root.SetActive(false);
            // Tie the figure's lifetime to the body's scene.
            try { SceneManager.MoveGameObjectToScene(_root, owner.Go.scene); }
            catch (Exception e) { ProbeLog.Fail("moving a figure into its body's scene", e); }
            var rootTr = _root.transform;

            _joints = new Transform[skeleton.JointBone.Length];
            _jointRenderers = new MeshRenderer[_joints.Length];
            for (var i = 0; i < _joints.Length; i++)
                _joints[i] = Piece(rootTr, $"joint {skeleton.JointLabel[i]}", skeleton.JointSide[i], out _jointRenderers[i]);

            _links = new Transform[skeleton.LinkChild.Length];
            _linkRenderers = new MeshRenderer[_links.Length];
            for (var i = 0; i < _links.Length; i++)
                _links[i] = Piece(rootTr, $"link {skeleton.JointLabel[skeleton.LinkParent[i]]} to {skeleton.JointLabel[skeleton.LinkChild[i]]}",
                                  skeleton.JointSide[skeleton.LinkChild[i]], out _linkRenderers[i]);
            _materialGeneration = ProbeMaterials.Generation;
        }

        public static Figure Create(TrackedBody owner, ProbeSkeleton skeleton)
        {
            var f = new Figure(owner, skeleton);
            f.ApplyLayer();
            f.CheckVanilla();
            return f;
        }

        private static Transform Piece(Transform parent, string name, int side, out MeshRenderer renderer)
        {
            var go = new GameObject(name);
            var tr = go.transform;
            tr.SetParent(parent, false);
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = ProbeMaterials.Cube;
            renderer = go.AddComponent<MeshRenderer>();
            ProbeMaterials.Prepare(renderer);
            renderer.sharedMaterial = ProbeMaterials.ForSide(side);
            return tr;
        }

        /// <summary>Per frame.</summary>
        public void Place(float time)
        {
            if (!Interop.Alive(_root)) { RootLost = true; return; }

            var body = Owner.Body;
            var show = false;
            if (Interop.Alive(body) && Owner.Go.activeInHierarchy)
            {
                try { show = body.IsAnimationInitialized; } catch { show = false; }
            }

            if (show != Shown)
            {
                Shown = show;
                _root.SetActive(show);
                if (_transitionLines++ < MaxTransitionLines)
                    ProbeLog.Line($"- {ProbeLog.Stamp} figure #{Number} {(show ? "shown: its body is active and initialized" : "hidden: its body is inactive or not initialized")}" +
                                  $"{(show ? $", body layer {Owner.Go.layer}" : "")}");
            }

            CheckVanilla();
            if (!show) return;

            ApplyLayer();
            if (_materialGeneration != ProbeMaterials.Generation) ReassignMaterials();

            var s = Settings.Current;
            var scale = Owner.Tr.lossyScale.y;
            if (s.JointSize != _appliedJoint || s.LinkWidth != _appliedLink || scale != _appliedScale)
            {
                _appliedJoint = s.JointSize;
                _appliedLink = s.LinkWidth;
                _appliedScale = scale;
                var j = s.JointSize * scale;
                for (var i = 0; i < _joints.Length; i++) _joints[i].localScale = new Vector3(j, j, j);
            }

            var bones = Skeleton.JointBone;
            for (var i = 0; i < bones.Length; i++)
            {
                body.GetBonePosition(bones[i], out var p, out var r);
                _pos[i] = p;
                _rot[i] = r;
                _joints[i].SetPositionAndRotation(p, r);
            }

            var w = s.LinkWidth * scale;
            for (var i = 0; i < _links.Length; i++)
            {
                var a = _pos[Skeleton.LinkParent[i]];
                var b = _pos[Skeleton.LinkChild[i]];
                var d = b - a;
                var len = d.magnitude;
                Quaternion rot;
                if (len > 1e-5f)
                {
                    var dir = d / len;
                    rot = Quaternion.LookRotation(dir, Mathf.Abs(dir.y) > 0.99f ? Vector3.forward : Vector3.up);
                }
                else rot = _rot[Skeleton.LinkChild[i]];
                _links[i].SetPositionAndRotation((a + b) * 0.5f, rot);
                _links[i].localScale = new Vector3(w, w, Mathf.Max(len, 1e-4f));
            }

            if (Skeleton.HeadJoint >= 0)
            {
                LastHead = _pos[Skeleton.HeadJoint];
                LastHeadFrame = Time.frameCount;
            }

            PlaceFlag(time, scale);
        }

        private void ApplyLayer()
        {
            var overrideLayer = Settings.Current.LayerOverride;
            var target = overrideLayer >= 0 ? overrideLayer : Owner.Go.layer;
            if (target == Layer) return;
            var previous = Layer;
            Layer = target;
            _root.layer = target;
            for (var i = 0; i < _joints.Length; i++) _joints[i].gameObject.layer = target;
            for (var i = 0; i < _links.Length; i++) _links[i].gameObject.layer = target;
            if (Interop.Alive(_flagRoot)) SetLayerRecursive(_flagRoot.transform, target);
            if (previous >= 0)
                ProbeLog.Headline($"{ProbeLog.Stamp} figure #{Number} moved from layer {previous} to {target} ({LayerMask.LayerToName(target)}), " +
                                  $"{(overrideLayer >= 0 ? "set by the layer setting" : "following its body")}");
        }

        private static void SetLayerRecursive(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (var i = 0; i < t.childCount; i++) SetLayerRecursive(t.GetChild(i), layer);
        }

        private void ReassignMaterials()
        {
            _materialGeneration = ProbeMaterials.Generation;
            for (var i = 0; i < _jointRenderers.Length; i++) _jointRenderers[i].sharedMaterial = ProbeMaterials.ForSide(Skeleton.JointSide[i]);
            for (var i = 0; i < _linkRenderers.Length; i++) _linkRenderers[i].sharedMaterial = ProbeMaterials.ForSide(Skeleton.JointSide[Skeleton.LinkChild[i]]);
            if (Interop.Alive(_flagRenderer)) _flagRenderer.sharedMaterial = ProbeMaterials.Flag;
            ProbeLog.Line($"- {ProbeLog.Stamp} figure #{Number} now uses shader {ProbeMaterials.ShaderName}");
        }

        /// <summary>Hides the vanilla mesh, notices when the game shows it again, and restores it when the setting is off.</summary>
        private void CheckVanilla()
        {
            var mr = Owner.Renderer;
            if (!Interop.Alive(mr)) return;
            if (Settings.Current.HideVanilla)
            {
                var off = mr.forceRenderingOff;
                if (!_hidVanilla)
                {
                    _originalForceRenderingOff = off;
                    mr.forceRenderingOff = true;
                    _hidVanilla = true;
                    ProbeLog.Line($"- {ProbeLog.Stamp} figure #{Number}: vanilla MeshRenderer of body {Owner.Label} hidden (forceRenderingOff was {off}, now True)");
                }
                else if (!off)
                {
                    VanillaUndone++;
                    if (VanillaUndone <= MaxUndoneLines || VanillaUndone % 100 == 0)
                        ProbeLog.Headline($"{ProbeLog.Stamp} figure #{Number}: the game set forceRenderingOff back to False on body {Owner.Label} " +
                                          $"(time {VanillaUndone}; active={Owner.Go.activeInHierarchy}); set it again");
                    mr.forceRenderingOff = true;
                }
            }
            else if (_hidVanilla) RestoreVanilla("hide_vanilla = off");
        }

        private void RestoreVanilla(string why)
        {
            if (!_hidVanilla) return;
            _hidVanilla = false;
            var mr = Owner.Renderer;
            if (!Interop.Alive(mr)) { ProbeLog.Line($"- {ProbeLog.Stamp} figure #{Number}: vanilla MeshRenderer already destroyed, nothing to restore ({why})"); return; }
            mr.forceRenderingOff = _originalForceRenderingOff;
            ProbeLog.Line($"- {ProbeLog.Stamp} figure #{Number}: vanilla MeshRenderer of body {Owner.Label} restored to forceRenderingOff={_originalForceRenderingOff} ({why})");
        }

        private void PlaceFlag(float time, float scale)
        {
            if (!Settings.Current.SkinnedTest || _flagFailed)
            {
                if (Interop.Alive(_flagRoot) && _flagRoot.activeSelf) _flagRoot.SetActive(false);
                return;
            }
            if (!Interop.Alive(_flagRoot)) BuildFlag();
            if (!Interop.Alive(_flagRoot)) return;
            if (!_flagRoot.activeSelf) _flagRoot.SetActive(true);

            var head = Skeleton.HeadJoint >= 0 ? _pos[Skeleton.HeadJoint] : _pos[0];
            var yaw = Quaternion.Euler(0f, Owner.Tr.eulerAngles.y, 0f);
            _flagRoot.transform.SetPositionAndRotation(head + Vector3.up * (0.15f * scale) + yaw * new Vector3(-ProbeMaterials.FlagWidth * 0.5f * scale, 0f, 0f), yaw);
            _flagRoot.transform.localScale = new Vector3(scale, scale, scale);
            _flagBone1.localRotation = Quaternion.Euler(0f, 0f, Mathf.Sin(time * Mathf.PI) * 50f);
        }

        private void BuildFlag()
        {
            try
            {
                _flagRoot = new GameObject("AtfAvatarProbe skinned flag");
                var rootTr = _flagRoot.transform;
                rootTr.SetParent(_root.transform, false);
                var bone0 = new GameObject("flag bone 0").transform;
                bone0.SetParent(rootTr, false);
                _flagBone1 = new GameObject("flag bone 1").transform;
                _flagBone1.SetParent(bone0, false);
                _flagBone1.localPosition = new Vector3(0f, ProbeMaterials.FlagHeight * 0.5f, 0f);

                _flagRenderer = _flagRoot.AddComponent<SkinnedMeshRenderer>();
                ProbeMaterials.Prepare(_flagRenderer);
                _flagRenderer.bones = new[] { bone0, _flagBone1 };
                _flagRenderer.rootBone = bone0;
                _flagRenderer.sharedMesh = ProbeMaterials.FlagMesh;
                _flagRenderer.sharedMaterial = ProbeMaterials.Flag;
                _flagRenderer.updateWhenOffscreen = true;
                SetLayerRecursive(rootTr, Layer);
                ProbeLog.Line($"- {ProbeLog.Stamp} figure #{Number}: skinned flag built (SkinnedMeshRenderer, 2 bones, {ProbeMaterials.FlagMesh.vertexCount} vertices, " +
                              $"quality skinWeights {QualitySettings.skinWeights})");
            }
            catch (Exception e)
            {
                _flagFailed = true;
                ProbeLog.Fail($"building the skinned flag of figure #{Number}", e);
                if (Interop.Alive(_flagRoot)) UnityEngine.Object.Destroy(_flagRoot);
                _flagRoot = null;
            }
        }

        /// <summary>Once a second. Renderer.isVisible is true when any camera drew it last frame.</summary>
        public void CheckVisibility()
        {
            if (!Shown) { VisibleNow = false; FlagVisibleNow = false; return; }
            var visible = false;
            for (var i = 0; i < _jointRenderers.Length && !visible; i++) visible = _jointRenderers[i].isVisible;
            for (var i = 0; i < _linkRenderers.Length && !visible; i++) visible = _linkRenderers[i].isVisible;

            if (visible != VisibleNow && _transitionLines++ < MaxTransitionLines)
            {
                var vanilla = Interop.Alive(Owner.Renderer) ? $"vanilla isVisible={Owner.Renderer.isVisible} forceRenderingOff={Owner.Renderer.forceRenderingOff}" : "vanilla renderer gone";
                ProbeLog.Line($"- {ProbeLog.Stamp} figure #{Number} {(visible ? "is drawn by a camera" : "is no longer drawn by any camera")} " +
                              $"(layer {Layer}; {vanilla}; {CameraWatch.MirrorState()})");
            }
            VisibleNow = visible;
            if (visible && !EverVisible)
            {
                EverVisible = true;
                FirstVisibleAt = DateTime.Now.ToString("HH:mm:ss");
                ProbeLog.Headline($"{ProbeLog.Stamp} figure #{Number} drawn by a camera for the first time (layer {Layer})");
            }

            var flagVisible = Interop.Alive(_flagRenderer) && _flagRenderer.isVisible;
            if (flagVisible && !FlagEverVisible)
            {
                FlagEverVisible = true;
                FlagFirstVisibleAt = DateTime.Now.ToString("HH:mm:ss");
                ProbeLog.Line($"- {ProbeLog.Stamp} figure #{Number}: skinned flag drawn by a camera for the first time, bounds {Interop.Vec(_flagRenderer.bounds.size)}");
            }
            FlagVisibleNow = flagVisible;
        }

        public void Destroy(string why)
        {
            RestoreVanilla(why);
            if (Interop.Alive(_root)) UnityEngine.Object.Destroy(_root);
            ProbeLog.Headline($"{ProbeLog.Stamp} figure #{Number} for body {Owner.Label} destroyed: {why}");
        }

        public string Describe() =>
            $"figure #{Number} created {CreatedAt}, layer {Layer} ({LayerMask.LayerToName(Math.Max(Layer, 0))}), shown={Shown}, drawn now={VisibleNow}, " +
            $"first drawn {FirstVisibleAt}, vanilla hidden={_hidVanilla}, game undid the hiding {VanillaUndone} times, " +
            $"skinned flag: {(_flagFailed ? "FAILED" : Interop.Alive(_flagRenderer) ? $"drawn now={FlagVisibleNow}, first drawn {FlagFirstVisibleAt}" : "not built")}";
    }
}
