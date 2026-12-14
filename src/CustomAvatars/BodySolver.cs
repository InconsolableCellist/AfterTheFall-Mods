using System;
using System.Collections.Generic;
using AtfAvatarProbe;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// Poses the first-person avatar from the head camera, the two glove wrist targets and the
    /// floor. The game shows no body in first person, so this is the whole pose.
    ///
    /// The body hangs from the head. The head bone goes where the camera's eyes are; the hips go
    /// below it, one rest torso length away, behind it by the avatar's own rest offset; the spine
    /// bends between them; the feet stand on the floor under the hips. When the head is lower
    /// than standing (seated, crouching) the hips come down and the feet move forward by up to a
    /// thigh's length, so the knees bend and the shins stand; when the hips would go lower than a
    /// low seat, the body bends forward at the hips instead. The torso follows the head's turn
    /// with a dead band, and the feet step only when the hips have moved a quarter of a leg's
    /// length from them or the body has turned 30 degrees, so they do not slide every frame.
    ///
    /// Every driven bone starts each frame from its rest rotation, so nothing accumulates.
    /// </summary>
    public sealed class BodySolver
    {
        private const float TurnDeadBand = 40f;         // degrees the head may turn before the torso is dragged
        private const float TurnFollowRate = 1.5f;      // 1/s, the torso's slow follow inside the dead band
        private const float StepSeconds = 0.3f;
        private const float StepTurn = 30f;

        private readonly AvatarModel _model;
        private readonly Transform _root, _hips, _head;
        private readonly Transform[] _spine;
        private readonly float[] _spineWeights;
        private readonly Quaternion[] _restLocalRot;
        private readonly Vector3[] _restLocalPos, _restLocalScale;
        private readonly int[] _parentIndex;
        private readonly Vector3[] _recordedPos;
        private readonly Quaternion[] _recordedRot;
        private readonly float[] _recordedScale;
        private readonly Vector3 _headRestScale;
        private readonly Quaternion _viewRest;          // the model's body frame: forward and up at rest
        private readonly Quaternion _headRestRot;
        private readonly Vector3 _eyeOffsetInHead;      // model units
        private readonly Vector3 _hipsModel, _hipsToHeadInBody;
        private readonly float _torso, _hipsHeight, _kneeHeight, _thigh, _leg;
        private readonly Vector3[] _footInBody = new Vector3[2];   // foot rest offset from the hips in the body frame (model units)
        private readonly float[] _ankle = new float[2];
        private readonly Quaternion[] _footRestRot = new Quaternion[2];

        public readonly ArmSolver Arms = new ArmSolver();
        public readonly LegSolver Legs = new LegSolver();
        public readonly List<string> BuildLines = new List<string>();
        public bool Ok { get; private set; }

        // State.
        private bool _started;
        private float _bodyYaw;
        private Vector3 _hipsXZ;
        private Vector3 _basePos;
        private float _baseYaw;
        private bool _hasBase;
        private sealed class Foot { public Vector3 Pos, From; public float Yaw, FromYaw, T = -1f; }
        private readonly Foot[] _feet = { new Foot(), new Foot() };
        public int Steps { get; private set; }

        // For the log.
        public float HeadYaw, BodyYaw, Sitting, HipsHeight, HeadMiss;
        public string Bent = "";
        public bool HipsCapped;
        private Vector3 _lastHipsFloor;
        public float HipsSpeed;
        public float HipsLag;                           // m the hips are in front of (+) or behind (-) their place under the head

        public BodySolver(AvatarModel model)
        {
            _model = model;
            _root = model.Nodes[0];
            _hips = model.Bone("Hips");
            _head = model.Bone("Head");
            var spine = new List<Transform>();
            var weights = new List<float>();
            foreach (var (name, w) in new[] { ("Spine", 0.3f), ("Chest", 0.3f), ("UpperChest", 0.2f), ("Neck", 0.2f) })
            {
                var t = model.Bone(name);
                if (t == null) continue;
                spine.Add(t);
                weights.Add(w);
            }
            var sum = 0f;
            foreach (var w in weights) sum += w;
            for (var i = 0; i < weights.Count; i++) weights[i] /= Math.Max(1e-6f, sum);
            _spine = spine.ToArray();
            _spineWeights = weights.ToArray();

            var count = model.Nodes.Length;
            _restLocalRot = new Quaternion[count];
            _restLocalPos = new Vector3[count];
            _restLocalScale = new Vector3[count];
            _parentIndex = new int[count];
            _recordedPos = new Vector3[count];
            _recordedRot = new Quaternion[count];
            _recordedScale = new float[count];
            for (var i = 0; i < count; i++)
            {
                var t = model.Nodes[i];
                _restLocalRot[i] = t.LRot();
                _restLocalPos[i] = t.LPos();
                _restLocalScale[i] = t.LScale();
                _parentIndex[i] = model.Assets.File.Nodes[i].Parent;
            }
            if (_hips == null || _head == null) { BuildLines.Add("no hips or head bone: the first-person avatar cannot be posed"); return; }
            _headRestScale = _head.LScale();

            // Rest measurements, with the root at the origin: model space with the stored root
            // scale. The avatar's origin is taken as its floor (the exporter's avatars stand on it).
            var lUp = model.Bone("LeftUpperLeg");
            var rUp = model.Bone("RightUpperLeg");
            var lFoot = model.Bone("LeftFoot");
            var rFoot = model.Bone("RightFoot");
            var feetMid = lFoot != null && rFoot != null ? 0.5f * (lFoot.Pos() + rFoot.Pos()) : new Vector3(_hips.Pos().x, 0f, _hips.Pos().z);
            var up = (_head.Pos() - feetMid).normalized;
            var right = lUp != null && rUp != null ? rUp.Pos() - lUp.Pos() : Vector3.right;
            var forward = Vector3.ProjectOnPlane(Vector3.Cross(right, up), up);
            if (forward.sqrMagnitude < 1e-8f) forward = Vector3.forward;
            _viewRest = Quaternion.LookRotation(forward, up);
            _headRestRot = _head.Rot();

            var lEye = model.Bone("LeftEye");
            var rEye = model.Bone("RightEye");
            Vector3 eyes;
            string eyesFrom;
            var neck = model.Bone("Neck");
            if (lEye != null && rEye != null) { eyes = 0.5f * (lEye.Pos() + rEye.Pos()); eyesFrom = "the eye bones"; }
            else
            {
                var headLen = neck != null ? (_head.Pos() - neck.Pos()).magnitude : 0.1f * (_head.Pos() - feetMid).magnitude;
                eyes = _head.Pos() + up * headLen * 0.5f + forward * headLen * 0.5f;
                eyesFrom = "an estimate (no eye bones): half a neck length above and in front of the head bone";
            }
            _eyeOffsetInHead = Quaternion.Inverse(_headRestRot) * (eyes - _head.Pos());

            _hipsModel = _hips.Pos();
            var inv = Quaternion.Inverse(_viewRest);
            _hipsToHeadInBody = inv * (_head.Pos() - _hips.Pos());
            _torso = (_head.Pos() - _hips.Pos()).magnitude;
            _hipsHeight = _hips.Pos().y;
            var lKnee = model.Bone("LeftLowerLeg");
            var rKnee = model.Bone("RightLowerLeg");
            _kneeHeight = lKnee != null ? lKnee.Pos().y : _hipsHeight * 0.5f;
            if (lUp != null && lKnee != null && lFoot != null)
            {
                _thigh = (lKnee.Pos() - lUp.Pos()).magnitude;
                _leg = _thigh + (lFoot.Pos() - lKnee.Pos()).magnitude;
            }
            else { _thigh = _hipsHeight * 0.5f; _leg = _hipsHeight; }
            var feet = new[] { lFoot, rFoot };
            for (var s = 0; s < 2; s++)
            {
                if (feet[s] == null) continue;
                _footInBody[s] = inv * (feet[s].Pos() - _hips.Pos());
                _ankle[s] = feet[s].Pos().y;
                _footRestRot[s] = feet[s].Rot();
            }

            BuildLines.Add($"body frame at rest: forward {Interop.Vec(forward.normalized)}, up {Interop.Vec(up)}; eyes from {eyesFrom}, {(eyes - _head.Pos()).magnitude:0.000} m from the head bone");
            BuildLines.Add($"rest (stored root scale): torso hips to head {_torso:0.000} m, hips height {_hipsHeight:0.000} m, knee height {_kneeHeight:0.000} m, " +
                           $"thigh {_thigh:0.000} m, leg {_leg:0.000} m, ankles {_ankle[0]:0.000} / {_ankle[1]:0.000} m above the avatar's origin; " +
                           $"spine bones driven: {string.Join(", ", Array.ConvertAll(_spine, t => $"`{t.name}`"))}");
            BuildLines.Add("arms: " + Arms.Build(model));
            BuildLines.Add("legs: " + Legs.Build(model));
            Ok = true;
        }

        /// <summary>
        /// Poses the avatar. <paramref name="m"/> multiplies the stored root scale. A side whose
        /// target is null hangs at rest. <paramref name="playSpace"/> is the object the headset is
        /// tracked in, which the stick moves and turns; null when unknown.
        /// </summary>
        public void Solve(Vector3 camPos, Quaternion camRot, float floor, float m, float dt,
                          (Vector3 pos, Quaternion rot, Vector3 fingers)? left, (Vector3 pos, Quaternion rot, Vector3 fingers)? right,
                          (Vector3 pos, Quaternion rot)? playSpace)
        {
            dt = Mathf.Clamp(dt, 0f, 0.1f);
            for (var i = 1; i < _model.Nodes.Length; i++)
            {
                var t = _model.Nodes[i];
                t.SetLRot(_restLocalRot[i]);
                t.SetLPos(_restLocalPos[i]);
                t.SetLScale(_restLocalScale[i]);
            }
            _root.SetLScale(_model.StoredRootScale * m);

            // The head.
            var headRot = camRot * Quaternion.Inverse(_viewRest) * _headRestRot;
            var headPos = camPos - headRot * (_eyeOffsetInHead * m);

            var walking = CarryWithPlaySpace(playSpace, dt);

            // The torso's turn: the head's heading, which still works looking straight down or up.
            var cf = camRot * Vector3.forward;
            var cu = camRot * Vector3.up;
            var h = Vector3.ProjectOnPlane(cf, Vector3.up) - Vector3.ProjectOnPlane(cu, Vector3.up) * cf.y;
            HeadYaw = h.sqrMagnitude > 1e-8f ? Mathf.Atan2(h.x, h.z) * Mathf.Rad2Deg : _bodyYaw;
            if (!_started) _bodyYaw = HeadYaw;
            var diff = Mathf.DeltaAngle(_bodyYaw, HeadYaw);
            if (Mathf.Abs(diff) > TurnDeadBand) _bodyYaw += diff - Mathf.Sign(diff) * TurnDeadBand;
            _bodyYaw += Mathf.DeltaAngle(_bodyYaw, HeadYaw) * (1f - Mathf.Exp(-TurnFollowRate * dt));
            BodyYaw = _bodyYaw;
            var bodyRot = Quaternion.AngleAxis(_bodyYaw, Vector3.up);
            var bodyFwd = bodyRot * Vector3.forward;
            var bodyRight = bodyRot * Vector3.right;
            var rootRot = bodyRot * Quaternion.Inverse(_viewRest);

            // The hips.
            var torso = _torso * m;
            var offset = bodyRot * new Vector3(_hipsToHeadInBody.x, 0f, _hipsToHeadInBody.z) * m;
            var desired = new Vector3(headPos.x - offset.x, 0f, headPos.z - offset.z);
            if (!_started || (desired - _hipsXZ).magnitude > 1.5f) { _hipsXZ = desired; _started = false; }
            // The hips stay put while the head leans within a dead zone (larger when seated, where
            // a lean moves the head and not the hips), are pulled toward it outside the zone, and
            // never lag more than twice the zone.
            var zone = (0.15f + 0.45f * Sitting) * torso;
            _hipsXZ = HipsFollow.Step(_hipsXZ, desired, zone, walking, dt);
            HipsLag = Vector3.Dot(_hipsXZ - desired, bodyFwd);
            var toHead = new Vector3(headPos.x - _hipsXZ.x, 0f, headPos.z - _hipsXZ.z);
            if (toHead.magnitude > 0.8f * torso) { _hipsXZ = new Vector3(headPos.x, 0f, headPos.z) - toHead.normalized * 0.8f * torso; toHead = toHead.normalized * 0.8f * torso; }
            var hipsY = headPos.y - Mathf.Sqrt(Mathf.Max(0f, torso * torso - toHead.sqrMagnitude));
            var lowest = floor + (Mathf.Max(_ankle[0], _ankle[1]) + 0.15f * _leg) * m;
            Bent = "";
            if (hipsY < lowest)
            {
                hipsY = lowest;
                var reach = Mathf.Sqrt(Mathf.Max(0f, torso * torso - (headPos.y - hipsY) * (headPos.y - hipsY)));
                _hipsXZ = new Vector3(headPos.x, 0f, headPos.z) - bodyFwd * reach;
                Bent = ", bent forward at the hips (the hips are at their lowest)";
            }
            // The hips never go higher than the avatar stands with its feet on the floor. 0.3.0
            // put them one torso below the head wherever the head was, and at the mirror the head
            // was 0.15 to 0.3 m above what the avatar, at the game's capped scale, can reach: the
            // legs hung straight with the feet 0.2 m in the air. Now the body stands on the
            // floor and the head bone stays below the camera by the difference (hidden in first
            // person anyway).
            var highest = floor + _hipsHeight * m;
            HipsCapped = hipsY > highest;
            if (HipsCapped)
            {
                Bent += $", hips held at standing height ({hipsY - highest:0.00} m below where the head would put them)";
                hipsY = highest;
            }
            var hipsTarget = new Vector3(_hipsXZ.x, hipsY, _hipsXZ.z);
            HipsHeight = hipsY - floor;

            _root.SetRot(rootRot);
            _root.SetPos(hipsTarget - rootRot * (_hipsModel * m));

            // The spine: a share of the head's turn, then bend until the head bone is at the head.
            if (_spine.Length > 0)
            {
                var twist = Mathf.Clamp(Mathf.DeltaAngle(_bodyYaw, HeadYaw), -70f, 70f) * 0.6f;
                for (var k = 0; k < _spine.Length; k++)
                    _spine[k].SetRot(Quaternion.AngleAxis(twist * _spineWeights[k], Vector3.up) * _spine[k].Rot());
                for (var pass = 0; pass < 3; pass++)
                {
                    var v0 = _head.Pos() - _hips.Pos();
                    var v1 = headPos - _hips.Pos();
                    if (v0.sqrMagnitude < 1e-8f || v1.sqrMagnitude < 1e-8f) break;
                    var r = Quaternion.FromToRotation(v0, v1);
                    for (var k = 0; k < _spine.Length; k++)
                        _spine[k].SetRot(Quaternion.Slerp(Quaternion.identity, r, _spineWeights[k]) * _spine[k].Rot());
                }
            }
            var residual = headPos - _head.Pos();
            HeadMiss = residual.magnitude;
            if (HipsCapped && residual.y > 0f) residual.y = 0f;   // never lift the feet off the floor to reach the head
            if (HeadMiss < 0.5f) _root.SetPos(_root.Pos() + (residual));
            _head.SetRot(headRot);
            _head.SetLScale(Settings.Current.HideHead ? _headRestScale * 1e-4f : _headRestScale);

            // The legs.
            var standing = _hipsHeight * m;
            var seated = _kneeHeight * m;
            Sitting = Mathf.Clamp01((standing - (_hips.Pos().y - floor)) / Mathf.Max(0.05f, standing - seated));
            PlaceFeet(floor, m, dt, bodyRot, bodyFwd);
            var legs = new[] { Legs.Left, Legs.Right };
            for (var s = 0; s < 2; s++)
            {
                var leg = legs[s];
                if (leg == null) continue;
                leg.HasTarget = true;
                leg.Target = _feet[s].Pos;
                leg.FootRotation = Quaternion.AngleAxis(Mathf.DeltaAngle(_bodyYaw, _feet[s].Yaw), Vector3.up) * rootRot * _footRestRot[s];
            }
            Legs.Apply(bodyRight, bodyFwd);

            // The arms.
            SetArm(Arms.Left, left);
            SetArm(Arms.Right, right);
            Arms.Apply();
            _started = true;
        }

        /// <summary>
        /// Moves the hips and the torso's turn with the play space, so walking or turning with
        /// the stick is not taken for a lean. Returns whether the stick is walking the player.
        /// </summary>
        private bool CarryWithPlaySpace((Vector3 pos, Quaternion rot)? playSpace, float dt)
        {
            if (!playSpace.HasValue) { _hasBase = false; return false; }
            var pos = playSpace.Value.pos;
            var f = playSpace.Value.rot * Vector3.forward;
            var yaw = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
            var had = _hasBase && _started;
            var oldPos = _basePos;
            var turn = Mathf.DeltaAngle(_baseYaw, yaw);
            _basePos = pos;
            _baseYaw = yaw;
            _hasBase = true;
            if (!had) return false;
            var step = new Vector2(pos.x - oldPos.x, pos.z - oldPos.z).magnitude;
            // A turn swings the play space's origin around the head, so only a step without one is walking.
            if (step > HipsFollow.Teleport && Mathf.Abs(turn) < 1f) { _started = false; return false; }
            _hipsXZ = HipsFollow.Carry(_hipsXZ, oldPos, pos, turn);
            _bodyYaw += turn;
            return dt > 1e-4f && Mathf.Abs(turn) < 1f && step / dt > HipsFollow.WalkSpeed;
        }

        private static void SetArm(ArmSolver.Arm arm, (Vector3 pos, Quaternion rot, Vector3 fingers)? target)
        {
            if (arm == null) return;
            arm.HasTarget = target.HasValue;
            if (!target.HasValue) return;
            arm.TargetPos = target.Value.pos;
            arm.TargetRot = target.Value.rot;
            arm.TargetFingers = target.Value.fingers;
        }

        private void PlaceFeet(float floor, float m, float dt, Quaternion bodyRot, Vector3 bodyFwd)
        {
            var hipsFloor = new Vector3(_hips.Pos().x, floor, _hips.Pos().z);
            var threshold = 0.25f * _leg * m;
            // Moving (smooth locomotion, 0.3.0's leg misses before the mirror): above 0.5 m/s the
            // feet glide under the hips instead of stepping, which one step at a time could not
            // keep up with.
            HipsSpeed = _started && dt > 1e-4f ? new Vector2(hipsFloor.x - _lastHipsFloor.x, hipsFloor.z - _lastHipsFloor.z).magnitude / dt : 0f;
            _lastHipsFloor = hipsFloor;
            var gliding = HipsSpeed > 0.5f;
            for (var s = 0; s < 2; s++)
            {
                var rest = _footInBody[s];
                var ideal = hipsFloor + bodyRot * new Vector3(rest.x, 0f, rest.z) * m + bodyFwd * (Sitting * _thigh * m);
                ideal.y = floor + _ankle[s] * m;
                var f = _feet[s];
                if (!_started) { f.Pos = ideal; f.Yaw = _bodyYaw; f.T = -1f; continue; }
                var other = _feet[1 - s];
                if (gliding)
                {
                    f.T = -1f;
                    f.Pos = Vector3.Lerp(f.Pos, ideal, 1f - Mathf.Exp(-12f * dt));
                    f.Pos.y = ideal.y;
                    f.Yaw = _bodyYaw;
                    continue;
                }
                // A planted foot beyond the leg's reach steps at once, whatever the other foot does.
                var hipJoint = _hips.Pos();
                var tooFar = (f.Pos - hipJoint).magnitude > 1.02f * _leg * m + (_hipsHeight - _ankle[s] - _leg) * m;
                if (f.T < 0f && tooFar) { f.T = 0f; f.From = f.Pos; f.FromYaw = f.Yaw; Steps++; }
                if (f.T < 0f)
                {
                    var away = new Vector2(f.Pos.x - ideal.x, f.Pos.z - ideal.z).magnitude;
                    var turned = Mathf.Abs(Mathf.DeltaAngle(f.Yaw, _bodyYaw));
                    if ((away > threshold || turned > StepTurn) && other.T < 0f)
                    {
                        f.T = 0f; f.From = f.Pos; f.FromYaw = f.Yaw; Steps++;
                    }
                    else f.Pos.y = ideal.y;   // the floor may move under a planted foot
                }
                if (f.T >= 0f)
                {
                    f.T += dt / StepSeconds;
                    var t = Mathf.Clamp01(f.T);
                    var e = t * t * (3f - 2f * t);
                    f.Pos = Vector3.Lerp(f.From, ideal, e);
                    f.Pos.y += Mathf.Sin(Mathf.PI * t) * 0.08f * _leg * m * (1f - Sitting);
                    f.Yaw = f.FromYaw + Mathf.DeltaAngle(f.FromYaw, _bodyYaw) * e;
                    if (f.T >= 1f) f.T = -1f;
                }
            }
        }

        /// <summary>Where the chest bone and the body frame were this frame, before any part of the body was hidden. For the display check.</summary>
        public Vector3 ChestPosition, BodyRight, BodyUp = Vector3.up, BodyForward = Vector3.forward;
        public string BodyModeLine { get; private set; } = "not applied yet";

        /// <summary>
        /// Hides the parts of the body that <c>first_person_body</c> leaves out, after the pose is
        /// final. Every bone below the hips is shrunk to nothing where it stands, so the skin
        /// weighted to it collapses onto its own joint, inside the body, and the skin of a kept
        /// limb is pulled at most to the joint next to it. The kept limbs (the upper arms, and the
        /// upper legs with <c>limbs</c>) are put back exactly where they were. With <c>full</c>
        /// only the head is hidden, as before. The game's ammo belt, holsters and pouch sit in
        /// front of the torso, so <c>arms</c> is the default: nothing of the avatar's torso or
        /// legs can cover them.
        /// </summary>
        public void ApplyBodyMode(bool trianglesRemoved = false)
        {
            var chest = _model.Bone("UpperChest") ?? _model.Bone("Chest") ?? _model.Bone("Spine") ?? _hips;
            if (chest != null) ChestPosition = chest.Pos();
            BodyRight = Quaternion.AngleAxis(_bodyYaw, Vector3.up) * Vector3.right;
            BodyForward = Quaternion.AngleAxis(_bodyYaw, Vector3.up) * Vector3.forward;
            var mode = Settings.Current.FirstPersonBody;
            if (mode == FirstPersonBody.Full || _hips == null) { BodyModeLine = "full body, head hidden"; return; }
            if (trianglesRemoved)
            {
                // The left-out parts are not in the meshes; the head is still shrunk, so nothing
                // that reads the head's size (the face driver) treats it as shown.
                if (_head != null) _head.SetLScale(_headRestScale * 1e-4f);
                BodyModeLine = $"{(mode == FirstPersonBody.Limbs ? "arms and legs" : "arms")} only, with the other triangles removed from the meshes";
                return;
            }

            var keep = new List<Transform>();
            foreach (var name in mode == FirstPersonBody.Limbs
                         ? new[] { "LeftUpperArm", "RightUpperArm", "LeftUpperLeg", "RightUpperLeg" }
                         : new[] { "LeftUpperArm", "RightUpperArm" })
            {
                var t = _model.Bone(name);
                if (t != null) keep.Add(t);
            }
            var nodes = _model.Nodes;
            var hipsIndex = Array.IndexOf(nodes, _hips);
            if (hipsIndex < 0)
            {
                for (var i = 0; i < nodes.Length; i++) if (nodes[i].Pointer == _hips.Pointer) { hipsIndex = i; break; }
                if (hipsIndex < 0) return;
            }
            // Below the hips, and whether inside a kept limb (the limb's root or under it).
            var below = new bool[nodes.Length];
            var kept = new bool[nodes.Length];
            var keepRoot = new bool[nodes.Length];
            for (var i = 0; i < nodes.Length; i++)
                foreach (var k in keep) if (nodes[i].Pointer == k.Pointer) keepRoot[i] = true;
            for (var i = 0; i < nodes.Length; i++)
            {
                var p = _parentIndex[i];
                below[i] = i == hipsIndex || (p >= 0 && below[p]);
                kept[i] = keepRoot[i] || (p >= 0 && kept[p] && below[p]);
            }
            for (var i = 0; i < nodes.Length; i++)
            {
                if (!below[i]) continue;
                _recordedPos[i] = nodes[i].Pos();
                _recordedRot[i] = nodes[i].Rot();
                _recordedScale[i] = nodes[i].Lossy().y;
            }
            _hips.SetLScale(_restLocalScale[hipsIndex] * 1e-4f);
            var hidden = 0;
            // Parents come before their children in the file, so one pass in order is enough.
            for (var i = 0; i < nodes.Length; i++)
            {
                if (!below[i] || i == hipsIndex) continue;
                var t = nodes[i];
                if (keepRoot[i])
                {
                    var now = t.Lossy().y;
                    if (now > 1e-12f) t.SetLScale(t.LScale() * (_recordedScale[i] / now));
                    t.SetPositionAndRotation(_recordedPos[i], _recordedRot[i]);
                }
                else if (!kept[i])
                {
                    t.SetPos(_recordedPos[i]);
                    hidden++;
                }
            }
            BodyModeLine = $"{(mode == FirstPersonBody.Limbs ? "arms and legs" : "arms")} only: {hidden} bones of the torso{(mode == FirstPersonBody.Arms ? ", legs" : "")} and head shrunk where they stand, " +
                           $"{keep.Count} limbs kept";
        }

        public void Release()
        {
            Arms.Release();
            Legs.Release();
            if (Interop.Alive(_head)) _head.SetLScale(_headRestScale);
        }
    }
}
