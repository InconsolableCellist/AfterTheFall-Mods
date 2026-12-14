using System;
using System.Reflection;
using Il2CppVertigo.Snowbreed;
using Il2CppVertigo.VR;
using UnityEngine;

namespace Stats
{
    /// <summary>
    /// Where the panel goes: a frame on the chosen forearm near the wrist, recomputed every frame.
    ///
    /// The frame's rotation comes from the controller (<c>PlaySpaceBehaviour.LeftTrackerTransform</c>
    /// or Right), which the game updates before LateUpdate, so the panel moves rigidly with the
    /// tracked hand and does not lag. The wrist point and the direction to the elbow come from:
    ///  1. CustomAvatars' first-person avatar when that mod runs and shows it
    ///     (<c>CustomAvatars.FirstPerson.Model.Bone("LeftHand"/"LeftLowerArm")</c>, read by
    ///     reflection once a second; no reference to that mod is compiled in, so Stats works with
    ///     and without it), or
    ///  2. the game's own hand (<c>BodyReferencesModule.LeftHandBehaviour</c> of the local pawn)
    ///     for the wrist and the <c>forearm_pitch</c> setting for the forearm, or
    ///  3. the controller alone (the game's hand sits about 16 cm behind it, docs/INVESTIGATION.md).
    /// The wrist and elbow direction are held in the controller's space and smoothed over about a
    /// tenth of a second, so the avatar being posed later in the frame by another mod cannot make
    /// the panel jitter. Controller axes as Unity's XR rigs use them: +z points ahead, +y up, and
    /// the back of the left hand faces -x.
    /// </summary>
    public static class Anchor
    {
        public static Transform Controller, Head, GameHand, AvatarHand, AvatarForearm;
        public static int Layer = 14; // PlayerPawn: the hands' layer, drawn by the head camera and not by mirrors
        public static bool Ready { get; private set; }
        public static Vector3 Position, Normal, Right, Up, ArmNormal;
        public static Quaternion Rotation = Quaternion.identity;
        public static string State { get; private set; } = "not found yet";
        public static string Source { get; private set; } = "-";

        private static Vector3 _wristLocal, _elbowLocal;
        private static bool _haveLocal;
        private static double _nextFind, _nextAvatar;
        private static Arm _arm;
        private static string _loggedSource = "";

        // CustomAvatars, by reflection.
        private static bool _caLooked;
        private static PropertyInfo _caModel, _caShown;
        private static MethodInfo _caBone;
        private static readonly object[] BoneArg = new object[1];
        private static Vector3 _measuredDir;
        private static bool _measured;

        public static void OnScene() { _nextFind = 0; _haveLocal = false; Controller = Head = GameHand = AvatarHand = AvatarForearm = null; }

        /// <summary>Once a frame, in LateUpdate.</summary>
        public static void Update(double now)
        {
            var s = Settings.Current;
            if (s.Arm != _arm) { _arm = s.Arm; _nextFind = 0; _nextAvatar = 0; _haveLocal = false; Controller = null; }
            if (now >= _nextFind) { _nextFind = now + 2.0; Find(); }
            if (now >= _nextAvatar) { _nextAvatar = now + 1.0; FindAvatar(); }

            var ctrl = Game.Alive(Controller) ? Controller : Game.Alive(GameHand) ? GameHand : null;
            if (ctrl == null || !Game.Alive(Head)) { Ready = false; SetState(ctrl == null ? "no controller or hand found" : "no head camera found"); return; }

            // Wrist point and elbow direction in the controller's space.
            Vector3 wristL, elbowL;
            string source;
            var avatar = Game.Alive(AvatarHand) && Game.Alive(AvatarForearm);
            if (avatar)
            {
                var hand = AvatarHand.position;
                wristL = ctrl.InverseTransformPoint(hand);
                elbowL = ctrl.InverseTransformDirection(AvatarForearm.position - hand).normalized;
                source = "CustomAvatars' forearm";
                _measuredDir = Vector3.Lerp(_measured ? _measuredDir : elbowL, elbowL, 0.05f);
                _measured = true;
            }
            else
            {
                wristL = Game.Alive(GameHand) && ctrl != GameHand ? ctrl.InverseTransformPoint(GameHand.position) : new Vector3(_arm == Arm.Left ? -0.044f : 0.044f, 0.052f, -0.156f);
                elbowL = Quaternion.Euler(-s.ForearmPitch, 0f, 0f) * Vector3.back;
                source = ctrl == GameHand ? "the game's hand (no controller found)" : Game.Alive(GameHand) ? "the game's hand" : "the controller";
            }
            if (source != _loggedSource) { _loggedSource = source; Source = source; Log.Line($"anchor: the panel follows {source} on the {_arm.ToString().ToLowerInvariant()} arm"); }

            var k = _haveLocal ? 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.08f) : 1f;
            _wristLocal = Vector3.Lerp(_wristLocal, wristL, k);
            _elbowLocal = Vector3.Slerp(_elbowLocal, elbowL, k).normalized;
            _haveLocal = true;

            var faceL = new Vector3(_arm == Arm.Left ? -1f : 1f, 0f, 0f);
            if (s.Face == Face.Inside) faceL = -faceL;
            faceL = (faceL - Vector3.Dot(faceL, _elbowLocal) * _elbowLocal).normalized;

            var wrist = ctrl.TransformPoint(_wristLocal);
            var elbow = ctrl.TransformDirection(_elbowLocal).normalized;
            var n = ctrl.TransformDirection(faceL).normalized;
            var right = _arm == Arm.Left ? -elbow : elbow;
            var forward = -n;
            var up = Vector3.Cross(forward, right);
            var rot = Quaternion.LookRotation(forward, up) * Quaternion.Euler(s.Tilt, s.Turn, s.Roll);

            // The arm's own frame decides "glance" (is the wrist turned toward you?).
            ArmNormal = rot * Vector3.back;
            var armRight = rot * Vector3.right;
            var armUp = rot * Vector3.up;
            var basePos = wrist + elbow * s.Along + n * s.Lift + armRight * s.OffX + armUp * s.OffY + ArmNormal * s.OffZ;

            // A raised watch face: turned part of the way toward the eye and moved toward it, so
            // the forearm, the glove and an avatar's arm stay behind the text (0.1.0 lay flat on
            // the arm and the arm covered it).
            var toEye = Head.position - basePos;
            var eyeDist = toEye.magnitude;
            if (eyeDist > 1e-3f && (s.FaceEye > 0f || s.TowardEye > 0f))
            {
                toEye /= eyeDist;
                if (s.FaceEye > 0f)
                {
                    var eyeUp = armUp - Vector3.Dot(armUp, toEye) * toEye;
                    if (eyeUp.sqrMagnitude > 1e-6f)
                        rot = Quaternion.Slerp(rot, Quaternion.LookRotation(-toEye, eyeUp), s.FaceEye);
                }
                basePos += toEye * Mathf.Min(s.TowardEye, eyeDist * 0.5f);
            }

            Rotation = rot;
            Normal = rot * Vector3.back;
            Right = rot * Vector3.right;
            Up = rot * Vector3.up;
            Position = basePos;
            Ready = true;
            SetState("ready");
        }

        /// <summary>True when the panel's face is turned toward the eyes within the glance angle.</summary>
        public static bool Facing(float degrees)
        {
            if (!Ready || !Game.Alive(Head)) return false;
            var to = Head.position - Position;
            var d = to.magnitude;
            if (d < 1e-4f) return false;
            return Vector3.Dot(ArmNormal, to / d) >= Mathf.Cos(degrees * Mathf.Deg2Rad);
        }

        private static void Find()
        {
            try
            {
                if (!Game.Alive(Controller) || !Game.Alive(Head))
                {
                    Controller = Head = null;
                    var all = Resources.FindObjectsOfTypeAll<PlaySpaceBehaviour>();
                    for (var i = 0; all != null && i < all.Length; i++)
                    {
                        var p = all[i];
                        if (!Game.Alive(p) || !p.gameObject.activeInHierarchy || !p.gameObject.scene.IsValid()) continue;
                        Camera cam = null;
                        try { cam = p.HeadCamera; } catch { }
                        if (!Game.Alive(cam)) continue;
                        Head = cam.transform;
                        try { Controller = _arm == Arm.Left ? p.LeftTrackerTransform : p.RightTrackerTransform; } catch { }
                        Log.Line($"anchor: play space found: head camera `{cam.name}`, {_arm.ToString().ToLowerInvariant()} controller {(Game.Alive(Controller) ? $"`{Controller.name}`" : "NOT found")}");
                        break;
                    }
                }
                GameHand = null;
                var pawn = Game.LocalPawn;
                if (pawn != null)
                {
                    HandBehaviour hand = null;
                    try { var refs = pawn.BodyReferencesModule; if (refs != null) hand = _arm == Arm.Left ? refs.LeftHandBehaviour : refs.RightHandBehaviour; } catch { }
                    if (Game.Alive(hand))
                    {
                        GameHand = hand.transform;
                        var layer = hand.gameObject.layer;
                        if (layer != Layer) { Layer = layer; Log.Line($"anchor: the game's hands are on layer {layer} ({LayerMask.LayerToName(layer)}); the panel uses it"); }
                    }
                }
            }
            catch (Exception e) { Log.Fail("finding the play space and hands", e); }
        }

        private static void FindAvatar()
        {
            AvatarHand = AvatarForearm = null;
            try
            {
                if (!_caLooked)
                {
                    _caLooked = true;
                    Type fp = null;
                    foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                        if (a.GetName().Name == "CustomAvatars") { fp = a.GetType("CustomAvatars.FirstPerson"); break; }
                    if (fp == null) { Log.Line("anchor: CustomAvatars is not loaded; the panel follows the game's hand"); return; }
                    _caModel = fp.GetProperty("Model", BindingFlags.Public | BindingFlags.Static);
                    _caShown = fp.GetProperty("Shown", BindingFlags.Public | BindingFlags.Static);
                    _caBone = _caModel?.PropertyType.GetMethod("Bone", new[] { typeof(string) });
                    Log.Line(_caModel != null && _caShown != null && _caBone != null
                        ? "anchor: CustomAvatars is loaded; the panel follows its first-person avatar's forearm while it is shown"
                        : "anchor: CustomAvatars is loaded but its FirstPerson.Model / Shown / Bone are not as expected; the panel follows the game's hand");
                }
                if (_caModel == null || _caShown == null || _caBone == null) return;
                if (!(_caShown.GetValue(null) is bool shown) || !shown) return;
                var model = _caModel.GetValue(null);
                if (model == null) return;
                var side = _arm == Arm.Left ? "Left" : "Right";
                BoneArg[0] = side + "Hand";
                var hand = _caBone.Invoke(model, BoneArg) as Transform;
                BoneArg[0] = side + "LowerArm";
                var fore = _caBone.Invoke(model, BoneArg) as Transform;
                if (Game.Alive(hand) && Game.Alive(fore)) { AvatarHand = hand; AvatarForearm = fore; }
            }
            catch (Exception e) { _caModel = null; Log.Fail("reading CustomAvatars' first-person avatar", e); }
        }

        private static string _loggedState = "", _loggedFor = "";
        /// <summary>Called every frame: builds a new string only when the state or the source changed.</summary>
        private static void SetState(string s)
        {
            if (ReferenceEquals(s, _loggedState) && ReferenceEquals(Source, _loggedFor)) return;
            if (s == _loggedState && Source == _loggedFor) return;
            _loggedState = s; _loggedFor = Source;
            State = s == "ready" ? $"ready, following {Source}" : s;
            Log.Line($"anchor: {State}");
        }

        /// <summary>The avatar's forearm direction in the controller's space, as a forearm_pitch value.</summary>
        public static void DumpCalibration(bool console)
        {
            var d = _measuredDir.normalized;
            Log.Raw($"- anchor: {State}; layer {Layer}; wrist in controller space ({_wristLocal.x:0.000}, {_wristLocal.y:0.000}, {_wristLocal.z:0.000}) m, elbow direction ({_elbowLocal.x:0.00}, {_elbowLocal.y:0.00}, {_elbowLocal.z:0.00})", console);
            if (_measured)
                Log.Raw($"- anchor: CustomAvatars' forearm measured in controller space: direction ({d.x:0.00}, {d.y:0.00}, {d.z:0.00}), which is forearm_pitch {Mathf.Asin(Mathf.Clamp(-d.y, -1f, 1f)) * Mathf.Rad2Deg:0} and {Mathf.Atan2(d.x, -d.z) * Mathf.Rad2Deg:0} deg sideways", console);
        }
    }
}
