using System;
using System.Collections.Generic;
using System.Diagnostics;
using AtfAvatarProbe;
using AtfGloveMath;
using CustomAvatars.Avatars;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// Secondary motion for the avatar's tails, ears and hair, from the PhysBone setup the
    /// exporter captured in the manifest (<c>dynamics</c>: chains and colliders).
    ///
    /// Copied from the Dungeons of Eternity mod's src/CustomAvatars/Avatars/SpringBones.cs. Kept:
    /// the Verlet tip per bone with inertia, the pull toward the animated direction, gravity and
    /// drag from the PhysBone values; the virtual endpoint past the last bone; the Angle, Hinge
    /// and Polar limits in the limit's own frame; the sphere colliders with their radius in the
    /// units of their bone; the removal of a root several chains share (memory note
    /// physbone-multi-child-roots) and of a bone that turns up in two chains. Changed for this
    /// mod:
    ///   - a bone's length and the forces follow the avatar's scale every frame (the game rescales
    ///     bodies, and hand_fit scales hand bones), instead of being measured once at build;
    ///   - a chain whose first bone is scaled away (the first-person head, the arms-only body) is
    ///     skipped and reset when it comes back;
    ///   - <see cref="Reset"/> on every show, and on a jump of the avatar's root of more than a
    ///     metre in one frame, so a chain never flies after a teleport;
    ///   - the tip step itself is <see cref="SpringMath.Step"/>, with no Unity type, so the
    ///     console test runs it;
    ///   - the tuning is the other mod's defaults as constants, the switch is <c>spring_bones</c>.
    /// </summary>
    public sealed class SpringBones
    {
        private const float MaxAngleFallback = 75f;   // the other mod's SpringMaxAngleFallback

        private sealed class Node
        {
            public Transform Bone;
            public Quaternion RestLocalRotation;
            public Vector3 BoneAxis;
            public float LengthPerScale;     // rest length over the bone's world scale at build
            public float BuildScale;
            public Vector3 CurrentTip, PreviousTip;
        }

        private sealed class Chain
        {
            public string Name;
            public readonly List<Node> Nodes = new List<Node>();
            public float Stiffness01, Spring01, Gravity01, Immobile01;
            public string LimitType;
            public float MaxAngleX, MaxAngleZ;
            public Quaternion LimitFrame;
            public bool Skipped;
        }

        private sealed class Collider
        {
            public Transform Transform;
            public Vector3 Offset;
            public float Radius;
        }

        private readonly List<Chain> _chains = new List<Chain>();
        private readonly List<Collider> _colliders = new List<Collider>();
        private Transform _root;
        private float _rootScaleAtBuild = 1f;
        private Vector3 _lastRoot;
        private bool _haveLast;
        private readonly Stopwatch _sw = new Stopwatch();
        private double _msSum;
        private int _frames, _skippedNow;

        public string Summary { get; private set; } = "not built";
        public readonly List<string> Lines = new List<string>();
        public int ChainCount => _chains.Count;

        /// <summary>Builds the chains on an avatar standing at rest. Returns a one-line summary.</summary>
        public string Build(AvatarModel model, AvatarManifest manifest)
        {
            _root = model.Nodes[0];
            _rootScaleAtBuild = Mathf.Max(1e-6f, _root.lossyScale.y);
            var dyn = manifest?.dynamics;
            var inChains = dyn?.chains?.Count ?? 0;
            var inColliders = dyn?.colliders?.Count ?? 0;
            if (inChains == 0) { Summary = "no dynamics in the manifest (no PhysBone chains captured); nothing swings"; return Summary; }

            var missing = 0;
            var skippedColliders = 0;
            if (dyn.colliders != null)
                foreach (var c in dyn.colliders)
                {
                    if (!string.IsNullOrEmpty(c.shape) && !c.shape.Equals("Sphere", StringComparison.OrdinalIgnoreCase)) { skippedColliders++; continue; }
                    var t = Find(c.path);
                    if (t == null) { missing++; continue; }
                    _colliders.Add(new Collider { Transform = t, Offset = V(c.position), Radius = Mathf.Max(0.001f, c.radius) });
                }

            var skippedChains = new List<string>();
            foreach (var info in dyn.chains)
            {
                if (info?.bones == null || info.bones.Count < 1) { skippedChains.Add($"`{info?.name}`: no bones"); continue; }
                var chain = new Chain
                {
                    Name = info.name ?? "chain",
                    Stiffness01 = Mathf.Clamp01(Mathf.Max(info.stiffness, info.pull)),
                    Spring01 = Mathf.Clamp01(info.spring),
                    Gravity01 = Mathf.Clamp01(info.gravity),
                    Immobile01 = Mathf.Clamp01(info.immobile),
                    LimitType = string.IsNullOrEmpty(info.limitType) ? "None" : info.limitType,
                    MaxAngleX = info.maxAngleX,
                    MaxAngleZ = info.maxAngleZ,
                    LimitFrame = info.limitRotation != null && info.limitRotation.Count >= 3 ? Quaternion.Euler(info.limitRotation[0], info.limitRotation[1], info.limitRotation[2]) : Quaternion.identity,
                };
                if (chain.LimitType.Equals("None", StringComparison.OrdinalIgnoreCase)) { chain.LimitType = "Angle"; chain.MaxAngleX = MaxAngleFallback; }
                var bones = new List<Transform>();
                foreach (var path in info.bones)
                {
                    var t = Find(path);
                    if (t == null) { missing++; bones.Clear(); break; }
                    bones.Add(t);
                }
                if (bones.Count < 1) { skippedChains.Add($"`{chain.Name}`: a bone path does not exist on this avatar"); continue; }
                for (var i = 0; i < bones.Count - 1; i++) AddNode(chain, bones[i], bones[i + 1].position);
                var endpoint = V(info.endpointPosition);
                if (endpoint.sqrMagnitude > 1e-8f) AddNode(chain, bones[bones.Count - 1], bones[bones.Count - 1].TransformPoint(endpoint));
                if (chain.Nodes.Count == 0) { skippedChains.Add($"`{chain.Name}`: no bone with a length"); continue; }
                _chains.Add(chain);
            }

            // A root several chains share stays with the pose; a bone in two chains is driven by one.
            var sharedRoots = 0; var duplicates = 0;
            var firstCounts = new Dictionary<IntPtr, int>();
            foreach (var c in _chains) { var p = c.Nodes[0].Bone.Pointer; firstCounts[p] = firstCounts.TryGetValue(p, out var n) ? n + 1 : 1; }
            foreach (var c in _chains) if (firstCounts[c.Nodes[0].Bone.Pointer] > 1) { c.Nodes.RemoveAt(0); sharedRoots++; }
            var claimed = new HashSet<IntPtr>();
            foreach (var c in _chains)
                for (var i = c.Nodes.Count - 1; i >= 0; i--)
                    if (!claimed.Add(c.Nodes[i].Bone.Pointer)) { c.Nodes.RemoveAt(i); duplicates++; }
            var emptied = _chains.RemoveAll(c => c.Nodes.Count == 0);

            foreach (var c in _chains)
                Lines.Add($"chain `{c.Name}`: {c.Nodes.Count} bones, stiffness {c.Stiffness01:0.##}, spring {c.Spring01:0.##}, gravity {c.Gravity01:0.##}, immobile {c.Immobile01:0.##}, limit {c.LimitType} {c.MaxAngleX:0}/{c.MaxAngleZ:0}");
            foreach (var s in skippedChains) Lines.Add($"skipped {s}");
            Summary = $"manifest: {inChains} chains, {inColliders} colliders; simulated: {_chains.Count} chains, {_colliders.Count} sphere colliders; " +
                      $"skipped: {skippedChains.Count} chains ({string.Join("; ", skippedChains)}), {skippedColliders} colliders that are not spheres, " +
                      $"{missing} paths not found, {sharedRoots} shared roots left to the pose, {duplicates} bones in two chains kept in one, {emptied} chains left empty";
            return Summary;
        }

        private void AddNode(Chain chain, Transform bone, Vector3 tipWorld)
        {
            var length = Vector3.Distance(bone.position, tipWorld);
            if (length < 1e-4f) return;
            var scale = Mathf.Max(1e-6f, bone.lossyScale.x);
            chain.Nodes.Add(new Node
            {
                Bone = bone,
                RestLocalRotation = bone.localRotation,
                BoneAxis = bone.InverseTransformDirection(tipWorld - bone.position).normalized,
                LengthPerScale = length / scale,
                BuildScale = scale,
                CurrentTip = tipWorld,
                PreviousTip = tipWorld,
            });
        }

        private Transform Find(string path)
        {
            if (string.IsNullOrEmpty(path)) return _root;
            try { var t = _root.Find(path); return Interop.Alive(t) ? t : null; } catch { return null; }
        }

        private static Vector3 V(List<float> v) => v != null && v.Count >= 3 ? new Vector3(v[0], v[1], v[2]) : Vector3.zero;

        /// <summary>One step per chain. Call after the instance's pose is final for the frame.</summary>
        public void Simulate(float deltaTime)
        {
            if (_chains.Count == 0 || !Interop.Alive(_root)) return;
            _sw.Restart();
            var rootPos = _root.position;
            if (_haveLast && (rootPos - _lastRoot).sqrMagnitude > 1f) Reset();
            _lastRoot = rootPos;
            _haveLast = true;
            var forceScale = _root.lossyScale.y / _rootScaleAtBuild;
            var tuning = SpringMath.Tuning.Default;
            _skippedNow = 0;
            foreach (var chain in _chains)
            {
                // A chain whose first bone is scaled away (the hidden head) is not simulated.
                var first = chain.Nodes[0].Bone;
                var hidden = !Interop.Alive(first) || first.lossyScale.x < 0.01f * chain.Nodes[0].BuildScale * forceScale;
                if (hidden) { if (!chain.Skipped) chain.Skipped = true; _skippedNow++; continue; }
                if (chain.Skipped) { chain.Skipped = false; ResetChain(chain); }
                foreach (var node in chain.Nodes)
                {
                    if (!Interop.Alive(node.Bone)) continue;
                    try { StepNode(chain, node, deltaTime, forceScale, tuning); } catch { }
                }
            }
            _msSum += _sw.Elapsed.TotalMilliseconds;
            _frames++;
        }

        private void StepNode(Chain chain, Node node, float dt, float forceScale, SpringMath.Tuning tuning)
        {
            var bone = node.Bone;
            var parentRotation = Interop.Alive(bone.parent) ? bone.parent.rotation : Quaternion.identity;
            var restDir = parentRotation * node.RestLocalRotation * node.BoneAxis;
            var length = node.LengthPerScale * Mathf.Max(1e-6f, bone.lossyScale.x);
            var isAngle = chain.LimitType.Equals("Angle", StringComparison.OrdinalIgnoreCase);
            var origin = bone.position;
            var next = Glove.ToUnity(SpringMath.Step(Glove.ToV3(origin), Glove.ToV3(restDir), length, Glove.ToV3(node.CurrentTip), Glove.ToV3(node.PreviousTip), dt,
                                                     chain.Stiffness01, chain.Spring01, chain.Gravity01, chain.Immobile01, forceScale,
                                                     isAngle ? Mathf.Max(0f, chain.MaxAngleX) : -1f, tuning));
            if (!isAngle) next = ApplyLimit(chain, node, origin, parentRotation, next, length);
            next = PushOutOfColliders(next, origin, length);
            if (!TwoBone.Finite(next)) { ResetChain(chain); return; }
            node.PreviousTip = node.CurrentTip;
            node.CurrentTip = next;
            var to = next - origin;
            if (to.sqrMagnitude < 1e-10f) return;
            bone.rotation = Quaternion.FromToRotation(restDir, to) * parentRotation * node.RestLocalRotation;
        }

        /// <summary>Hinge and Polar, as in the other mod (Angle is in SpringMath).</summary>
        private static Vector3 ApplyLimit(Chain chain, Node node, Vector3 origin, Quaternion parentRotation, Vector3 tip, float length)
        {
            var dir = tip - origin;
            if (dir.sqrMagnitude < 1e-10f) return tip;
            dir.Normalize();
            var frame = parentRotation * node.RestLocalRotation * chain.LimitFrame;
            var refDir = (frame * node.BoneAxis).normalized;
            Vector3 result;
            if (chain.LimitType.Equals("Hinge", StringComparison.OrdinalIgnoreCase))
            {
                var hinge = (frame * Vector3.right).normalized;
                var flat = Vector3.ProjectOnPlane(dir, hinge);
                if (flat.sqrMagnitude < 1e-8f) return origin + refDir * length;
                var signed = Vector3.SignedAngle(refDir, flat.normalized, hinge);
                var max = Mathf.Max(0f, chain.MaxAngleX);
                result = Quaternion.AngleAxis(Mathf.Clamp(signed, -max, max), hinge) * refDir;
            }
            else if (chain.LimitType.Equals("Polar", StringComparison.OrdinalIgnoreCase))
            {
                var ax = (frame * Vector3.right).normalized;
                var az = (frame * Vector3.forward).normalized;
                var angleX = Vector3.SignedAngle(refDir, Vector3.ProjectOnPlane(dir, az).normalized, az);
                var angleZ = Vector3.SignedAngle(refDir, Vector3.ProjectOnPlane(dir, ax).normalized, ax);
                var maxX = Mathf.Max(0f, chain.MaxAngleX);
                var maxZ = Mathf.Max(0f, chain.MaxAngleZ > 0.01f ? chain.MaxAngleZ : chain.MaxAngleX);
                result = Quaternion.AngleAxis(Mathf.Clamp(angleZ, -maxZ, maxZ), ax) * Quaternion.AngleAxis(Mathf.Clamp(angleX, -maxX, maxX), az) * refDir;
            }
            else return tip;
            return origin + result.normalized * length;
        }

        private Vector3 PushOutOfColliders(Vector3 tip, Vector3 origin, float length)
        {
            foreach (var col in _colliders)
            {
                if (!Interop.Alive(col.Transform)) continue;
                var center = col.Transform.TransformPoint(col.Offset);
                var s = col.Transform.lossyScale;
                var radius = col.Radius * Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
                var delta = tip - center;
                var distance = delta.magnitude;
                if (distance >= radius || distance < 1e-6f) continue;
                tip = center + delta / distance * radius;
                tip = origin + (tip - origin).normalized * length;
            }
            return tip;
        }

        /// <summary>Every chain back to its posed direction: on show and after a jump.</summary>
        public void Reset()
        {
            foreach (var c in _chains) ResetChain(c);
        }

        private static void ResetChain(Chain chain)
        {
            foreach (var node in chain.Nodes)
            {
                if (!Interop.Alive(node.Bone)) continue;
                try
                {
                    var parentRotation = Interop.Alive(node.Bone.parent) ? node.Bone.parent.rotation : Quaternion.identity;
                    var length = node.LengthPerScale * Mathf.Max(1e-6f, node.Bone.lossyScale.x);
                    node.CurrentTip = node.PreviousTip = node.Bone.position + parentRotation * node.RestLocalRotation * node.BoneAxis * length;
                }
                catch { }
            }
        }

        /// <summary>The cost since the last call, for the once-a-second line.</summary>
        public string Sample()
        {
            var line = _chains.Count == 0 ? "no chains" :
                $"{_chains.Count - _skippedNow} of {_chains.Count} chains simulated ({_skippedNow} under a hidden bone), {(_frames > 0 ? _msSum / _frames : 0):0.000} ms per frame";
            _msSum = 0; _frames = 0;
            return line;
        }
    }
}
