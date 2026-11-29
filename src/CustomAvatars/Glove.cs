using System;
using System.Collections.Generic;
using System.Text;
using AtfAvatarProbe;
using AtfGloveMath;
using Il2CppVertigo.Snowbreed;
using Il2CppVertigo.VR.GpuSkinnedHand;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// One of the local player's two game hands (a glove): where its bones are, what they mean,
    /// and their world pose each frame.
    ///
    /// The game draws a glove from <c>GpuSkinnedPosableHandBehaviour.FingerBoneMatrices</c>
    /// (17 float4x4 per hand). The dump shows the renderer multiplies them by the bind poses and
    /// draws each hand with its own local-to-world matrix, which suggests bone-to-hand matrices,
    /// but that is decided here from data (<see cref="GloveMath.Passing"/>).
    ///
    /// The 0.2.0 session showed the real hierarchy: the five finger chains hang from bone 0 (the
    /// root) and bone 1, the game's wrist constant, is a childless child of the root. The layout
    /// is now read from the hierarchy whatever its parent indices are
    /// (<see cref="GloveMath.FindLayout"/>), and the wrist target no longer depends on it: see
    /// <see cref="Target"/>.
    ///
    /// Read only. Nothing here writes to a game object.
    /// </summary>
    public sealed class Glove
    {
        /// <summary>
        /// The wrist bone, from the game's own constant
        /// <c>SnowbreedAttachHandsToArmsPlayerBodyModule.posableHandWristBoneIndex</c> (a private
        /// const in the dump, so it cannot be read at run time).
        /// </summary>
        public const int WristBone = 1;

        public static readonly string[] FingerNames = GloveMath.FingerNames;

        public enum TargetSource { None, Live, RestOnHandObject, HandObjectOnly }

        public readonly GpuSkinnedPosableHandBehaviour Posable;
        public readonly HandBehaviour Behaviour;
        public readonly Transform Tr;
        public readonly bool IsLeft;
        public readonly string Side;
        public readonly int Id;

        // The skeleton.
        public int Count { get; private set; }
        public int[] Parent;
        public V3[] RestPos;                 // hand space
        public Quaternion[] RestRot;         // hand space
        public M4[] BindInverse;             // bone-to-hand at bind, null when there are no bind poses
        public string RestSource = "none";
        public string ConfigName = "not matched";
        public readonly Matrix4x4[] Raw = new Matrix4x4[64];
        public readonly M4[] RawM = new M4[64];
        public string OrientationsLine = "";

        // The layout, from the rest pose.
        public GloveMath.Layout Layout { get; private set; } = new GloveMath.Layout();
        public int[][] Chains => Layout.Chains;
        public bool LayoutOk => Layout.Ok;
        public readonly List<string> LayoutLines = new List<string>();

        // The space decision.
        public GloveMath.SpaceKind Space { get; private set; } = GloveMath.SpaceKind.Unknown;
        public bool SpaceDecided => Space != GloveMath.SpaceKind.Unknown && Space != GloveMath.SpaceKind.Failed;
        public string SpaceLine { get; private set; } = "not decided yet";
        private readonly Dictionary<GloveMath.SpaceKind, int> _passes = new Dictionary<GloveMath.SpaceKind, int>();
        private int _spaceChecks;
        /// <summary>The space is the fallback after a failed decision: used for the fingers, never copied or remembered.</summary>
        public bool SpaceIsFallback { get; private set; }
        /// <summary>The space came from glove-space.txt and is checked against the scores for a while.</summary>
        public bool SpaceBeingVerified { get; private set; }
        private bool _memoryChecked;
        private string _memoryKey;
        private readonly Dictionary<GloveMath.SpaceKind, int> _verifyPasses = new Dictionary<GloveMath.SpaceKind, int>();
        private int _verifyChecks;
        public const int PluralityAfter = 300, FailAfter = 1200, VerifyChecks = 600;
        private string _lastScores = "";

        // Mirroring, decided by Gloves from both hands: -1 none, else the hand-space axis.
        public int MirrorAxis { get; private set; } = -1;
        public bool MirrorDecided { get; private set; }
        /// <summary>False when the skeleton needs mirroring along an axis nobody could find: the rotation of this glove cannot be trusted.</summary>
        public bool RotationKnown { get; private set; }
        public string MirrorLine = "not decided yet";

        /// <summary>Why the fingers or the knuckle frame cannot be used (the wrist target may still be).</summary>
        public string FingersWhy = "";

        // Per frame, world space.
        public readonly Vector3[] WorldPos = new Vector3[64];
        public readonly Quaternion[] WorldRot = new Quaternion[64];
        public bool PoseValid { get; private set; }
        public Quaternion Frame;            // z from the wrist to the middle base, y = z x (little base to index base)
        public Vector3 Wrist, Grip;
        public float WristToMiddle;
        public bool RestFrameOk { get; private set; }
        public Quaternion RestFrame;        // the same frame in hand space at rest (after mirroring)
        public Quaternion[] RestInFrame;
        public Vector3[] RestDirInFrame;
        public Vector3 RestWristLocal, RestGripLocal;   // hand space, after mirroring
        public float RestWristToMiddle;

        // Update tracking, for the frozen-pose check while the glove is hidden.
        public float LastPoseChange = -1f, LastMoveChange = -1f;
        private float _lastSignature = float.NaN;
        private Vector3 _lastTrPos;
        public long FramesRead;

        public string Label => $"{Side} glove";

        public Glove(GpuSkinnedPosableHandBehaviour posable, HandBehaviour behaviour, bool isLeft)
        {
            Posable = posable;
            Behaviour = behaviour;
            Tr = posable.transform;
            IsLeft = isLeft;
            Side = isLeft ? "Left" : "Right";
            Id = posable.GetInstanceID();
        }

        public bool Alive => Interop.Alive(Posable) && Interop.Alive(Tr);

        public static M4 ToM4(Matrix4x4 m) => new M4
        {
            m00 = m.m00, m01 = m.m01, m02 = m.m02, m03 = m.m03, m10 = m.m10, m11 = m.m11, m12 = m.m12, m13 = m.m13,
            m20 = m.m20, m21 = m.m21, m22 = m.m22, m23 = m.m23, m30 = m.m30, m31 = m.m31, m32 = m.m32, m33 = m.m33,
        };

        public static Matrix4x4 ToUnity(M4 m)
        {
            var r = new Matrix4x4();
            r.m00 = m.m00; r.m01 = m.m01; r.m02 = m.m02; r.m03 = m.m03; r.m10 = m.m10; r.m11 = m.m11; r.m12 = m.m12; r.m13 = m.m13;
            r.m20 = m.m20; r.m21 = m.m21; r.m22 = m.m22; r.m23 = m.m23; r.m30 = m.m30; r.m31 = m.m31; r.m32 = m.m32; r.m33 = m.m33;
            return r;
        }

        public static V3 ToV3(Vector3 v) => new V3(v.x, v.y, v.z);
        public static Vector3 ToUnity(V3 v) => new Vector3(v.X, v.Y, v.Z);

        /// <summary>Reads the matrices straight from the NativeArray's buffer. Returns the count, or -1.</summary>
        private static int _matricesOffset = int.MinValue;

        /// <summary>
        /// The hand's finger matrices, read straight from its fingerBoneMatrices field (a
        /// NativeArray: buffer pointer at 0, length at 8, dump.cs). The FingerBoneMatrices property
        /// returns the struct through il2cpp_runtime_invoke, which boxed it on the il2cpp heap for
        /// every hand every frame.
        /// </summary>
        public unsafe int ReadRaw()
        {
            if (_matricesOffset == int.MinValue)
            {
                _matricesOffset = -1;
                try
                {
                    var f = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_field_from_name(Il2CppInterop.Runtime.Il2CppClassPointerStore<GpuSkinnedPosableHandBehaviour>.NativeClassPtr, "fingerBoneMatrices");
                    if (f != IntPtr.Zero) _matricesOffset = (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_offset(f);
                }
                catch { _matricesOffset = -1; }
                ModLog.Line($"- {ModLog.Stamp} gloves: finger matrices read {(_matricesOffset > 0 ? $"from the fingerBoneMatrices field at offset 0x{_matricesOffset:X}" : "through the FingerBoneMatrices property (the field was not found)")}");
            }
            int n;
            float* p;
            var obj = Posable.Pointer;
            if (_matricesOffset > 0 && obj != IntPtr.Zero)
            {
                var field = (byte*)obj + _matricesOffset;
                p = *(float**)field;
                n = *(int*)(field + 8);
            }
            else
            {
                var arr = Posable.FingerBoneMatrices;
                n = arr.m_Length;
                p = (float*)arr.m_Buffer;
            }
            if (p == null || n <= 0 || n > Raw.Length) return -1;
            for (var i = 0; i < n; i++)
            {
                var o = p + i * 16;
                // float4x4 is stored column by column, as Matrix4x4 is.
                Raw[i] = new Matrix4x4(new Vector4(o[0], o[1], o[2], o[3]), new Vector4(o[4], o[5], o[6], o[7]),
                                       new Vector4(o[8], o[9], o[10], o[11]), new Vector4(o[12], o[13], o[14], o[15]));
                RawM[i] = ToM4(Raw[i]);
            }
            return n;
        }

        private static unsafe int[] ReadHierarchy(GpuSkinnedPosableHandBehaviour h)
        {
            try
            {
                var arr = h.fingerHierarchy;
                var n = arr.m_Length;
                var p = (int*)arr.m_Buffer;
                if (p == null || n <= 0 || n > 64) return null;
                var r = new int[n];
                for (var i = 0; i < n; i++) r[i] = p[i];
                return r;
            }
            catch { return null; }
        }

        /// <summary>fingerBoneOrientations, read as float3 relativePosition then quaternion relativeRotation, 28 bytes each.</summary>
        private static unsafe (Vector3[] pos, Quaternion[] rot) ReadOrientations(GpuSkinnedPosableHandBehaviour h)
        {
            try
            {
                var arr = h.fingerBoneOrientations;
                var n = arr.m_Length;
                var p = (float*)arr.m_Buffer;
                if (p == null || n <= 0 || n > 64) return (null, null);
                var pos = new Vector3[n];
                var rot = new Quaternion[n];
                for (var i = 0; i < n; i++)
                {
                    var o = p + i * 7;
                    pos[i] = new Vector3(o[0], o[1], o[2]);
                    rot[i] = new Quaternion(o[3], o[4], o[5], o[6]);
                }
                return (pos, rot);
            }
            catch { return (null, null); }
        }

        /// <summary>Reads the hierarchy, the config's rest pose and the finger layout. Logs what it found.</summary>
        public void Setup(List<string> log)
        {
            var count = -1;
            try { count = ReadRaw(); } catch (Exception e) { log.Add($"{Label}: FingerBoneMatrices could not be read: {e.GetType().Name}: {e.Message}"); }
            Count = count;
            if (count <= WristBone) { FingersWhy = $"FingerBoneMatrices has {count} entries"; log.Add($"{Label}: {FingersWhy}"); return; }

            var hierarchy = ReadHierarchy(Posable);
            log.Add($"{Label}: {count} finger bone matrices; fingerHierarchy {(hierarchy == null ? "not readable" : $"[{string.Join(", ", hierarchy)}]")}");
            var config = MatchConfig(hierarchy, log);
            Parent = hierarchy != null && hierarchy.Length == count ? hierarchy : null;
            if (Parent == null && config != null)
            {
                try
                {
                    var fp = config.FingerParentIndices;
                    if (fp != null && fp.Length == count) { Parent = new int[count]; for (var i = 0; i < count; i++) Parent[i] = fp[i]; }
                }
                catch { }
            }
            if (Parent == null) { FingersWhy = "no bone hierarchy"; log.Add($"{Label}: {FingersWhy}"); return; }

            // Rest pose in hand space: the bind poses, else DefaultPose, which the 0.2.0 session
            // showed holds hand-space positions (0.0 mm from the bind poses).
            RestPos = new V3[count];
            RestRot = new Quaternion[count];
            if (config != null)
            {
                try
                {
                    var bp = config.Bindposes;
                    if (bp != null && bp.Length == count)
                    {
                        BindInverse = new M4[count];
                        for (var i = 0; i < count; i++)
                        {
                            var inv = ((Matrix4x4)bp[i]).inverse;
                            BindInverse[i] = ToM4(inv);
                            RestPos[i] = ToV3(inv.GetColumn(3));
                            RestRot[i] = Rot(inv);
                        }
                        RestSource = "the config's bind poses";
                    }
                }
                catch (Exception e) { log.Add($"{Label}: Bindposes not readable: {e.GetType().Name}"); }
                if (RestSource == "none")
                {
                    try
                    {
                        var dp = config.DefaultPose;
                        if (dp != null && dp.Length == count)
                        {
                            for (var i = 0; i < count; i++) { RestPos[i] = ToV3(dp[i].Position); RestRot[i] = dp[i].Rotation; }
                            RestSource = "the config's DefaultPose, read as hand-space poses";
                        }
                    }
                    catch (Exception e) { log.Add($"{Label}: DefaultPose not readable: {e.GetType().Name}"); }
                }
            }
            if (RestSource == "none")
            {
                for (var i = 0; i < count; i++) { RestPos[i] = ToV3(Raw[i].GetColumn(3)); RestRot[i] = Rot(Raw[i]); }
                RestSource = "the first frame's matrices read as hand-space poses (no config matched)";
            }
            log.Add($"{Label}: rest pose from {RestSource}; config {ConfigName}");
            CheckOrientations(log);

            Layout = GloveMath.FindLayout(Parent, RestPos, WristBone);
            foreach (var l in Layout.Lines) { LayoutLines.Add($"{Label} layout: {l}"); log.Add($"{Label} layout: {l}"); }
            if (!Layout.Ok) { FingersWhy = Layout.Why; log.Add($"{Label}: no finger layout: {Layout.Why}; the arm still follows the hand object"); return; }
            if (!Layout.HasFrame) FingersWhy = "no index, middle and little or ring chain for the knuckle frame";
            RestWristToMiddle = (RestPos[Layout.Chains[2][0]] - RestPos[Layout.Wrist]).Length;
        }

        /// <summary>
        /// What fingerBoneOrientations is: compared with this frame's matrices read as hand-space
        /// poses, and with the rest pose. Logged, not used.
        /// </summary>
        public void CheckOrientations(List<string> log)
        {
            var (op, or) = ReadOrientations(Posable);
            if (op == null || op.Length != Count) { OrientationsLine = $"{Label}: fingerBoneOrientations not readable or of another length"; log.Add(OrientationsLine); return; }
            float toLive = 0f, toRest = 0f, rotLive = 0f;
            for (var i = 0; i < Count; i++)
            {
                toLive = Math.Max(toLive, (op[i] - (Vector3)Raw[i].GetColumn(3)).magnitude);
                toRest = Math.Max(toRest, (op[i] - ToUnity(RestPos[i])).magnitude);
                rotLive = Math.Max(rotLive, Quaternion.Angle(Norm(or[i]), Rot(Raw[i])));
            }
            OrientationsLine = $"{Label}: fingerBoneOrientations positions are at most {toLive * 1000f:0.0} mm from this frame's matrix translations " +
                               $"(rotations {rotLive:0.0} degrees apart) and {toRest * 1000f:0.0} mm from the rest pose";
            log.Add(OrientationsLine);
        }

        /// <summary>
        /// The config (a GpuSkinnedPosableHandScriptable) whose parents match this hand's and whose
        /// bind-pose bone lengths are closest to this frame's matrices. fingerBoneOrientations is
        /// no longer used for this: 0.2.0 showed it is not the default pose.
        /// </summary>
        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<GpuSkinnedPosableHandScriptable> _configs;
        private static float _configsAt = -100f;

        private static bool AllAlive(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<GpuSkinnedPosableHandScriptable> a)
        {
            for (var i = 0; i < a.Length; i++) if (!Interop.Alive(a[i])) return false;
            return true;
        }

        private GpuSkinnedPosableHandScriptable MatchConfig(int[] hierarchy, List<string> log)
        {
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<GpuSkinnedPosableHandScriptable> all;
            // The configs are assets: one search serves every glove (0.7.2 searched the whole object
            // table once per glove, sixteen times a second with eight other bodies).
            var now = Clock.Now;
            // Kept for the whole run while every config in it is alive (they are assets; 0.8.2 searched again after 60 s).
            if (_configs != null && AllAlive(_configs)) all = _configs;
            else
            {
                try { all = Resources.FindObjectsOfTypeAll<GpuSkinnedPosableHandScriptable>(); }
                catch (Exception e) { log.Add($"{Label}: FindObjectsOfTypeAll<GpuSkinnedPosableHandScriptable> failed: {e.GetType().Name}"); return null; }
                _configs = all;
                _configsAt = now;
            }
            GpuSkinnedPosableHandScriptable best = null;
            var bestScore = float.MaxValue;
            var sb = new StringBuilder();
            for (var k = 0; all != null && k < all.Length; k++)
            {
                var s = all[k];
                if (!Interop.Alive(s)) continue;
                try
                {
                    var fp = s.FingerParentIndices;
                    var n = fp?.Length ?? -1;
                    var parentsMatch = hierarchy != null && fp != null && n == hierarchy.Length;
                    for (var i = 0; parentsMatch && i < n; i++) parentsMatch = fp[i] == hierarchy[i];
                    // Bone lengths of the bind poses against this frame's matrices read as hand-space poses.
                    var lengthDiff = float.NaN;
                    var bp = s.Bindposes;
                    if (fp != null && bp != null && bp.Length == Count && n == Count)
                    {
                        lengthDiff = 0f;
                        for (var i = 0; i < Count; i++)
                        {
                            var p = fp[i];
                            if (p < 0 || p >= Count) continue;
                            var rest = ((Vector3)((Matrix4x4)bp[i]).inverse.GetColumn(3) - (Vector3)((Matrix4x4)bp[p]).inverse.GetColumn(3)).magnitude;
                            var live = ((Vector3)Raw[i].GetColumn(3) - (Vector3)Raw[p].GetColumn(3)).magnitude;
                            lengthDiff = Math.Max(lengthDiff, Math.Abs(rest - live));
                        }
                    }
                    var score = (hierarchy == null || parentsMatch ? 0f : 10f) + (n == Count ? 0f : 100f) + (float.IsNaN(lengthDiff) ? 1f : Math.Min(lengthDiff, 1f));
                    if (sb.Length > 0) sb.Append("; ");
                    sb.Append($"`{s.name}` {n} bones, parents {(parentsMatch ? "match" : "differ")}, bone lengths {(float.IsNaN(lengthDiff) ? "not compared" : $"up to {lengthDiff * 1000f:0.0} mm from this frame's")}");
                    if (score < bestScore) { bestScore = score; best = s; }
                }
                catch (Exception e) { sb.Append($"; one config unreadable ({e.GetType().Name})"); }
            }
            log.Add($"{Label}: hand configs loaded: {(sb.Length == 0 ? "none" : sb.ToString())}");

            // The config the game's local hand renders were made from, by their mesh: the 0.3.0
            // session matched `RemoteHand_Rambo_Green` by bone lengths alone, because every
            // config has the same hierarchy. LocalPlayerRendererBehaviour.skinHandRender (a skin)
            // first, then defaultHandRender.
            foreach (var (label, render) in new[] { ("skinHandRender", LocalRig.SkinHandRender), ("defaultHandRender", LocalRig.DefaultHandRender) })
            {
                Mesh mesh = null;
                try { mesh = render?.mesh; } catch { }
                if (!Interop.Alive(mesh)) continue;
                for (var k = 0; all != null && k < all.Length; k++)
                {
                    var s = all[k];
                    if (!Interop.Alive(s)) continue;
                    Mesh cm = null;
                    try { cm = s.Mesh; } catch { }
                    if (!Interop.Alive(cm) || cm.Pointer != mesh.Pointer) continue;
                    ConfigName = $"`{s.name}` (its mesh `{mesh.name}` is the one LocalPlayerRendererBehaviour.{label} draws)";
                    log.Add($"{Label}: config {ConfigName}");
                    return s;
                }
                log.Add($"{Label}: LocalPlayerRendererBehaviour.{label} draws mesh `{mesh.name}`, which no loaded config has");
            }
            if (best == null || bestScore >= 10f) { ConfigName = best == null ? "none loaded" : $"none matches (closest `{best.name}`)"; return null; }
            ConfigName = $"`{best.name}`";
            return best;
        }

        /// <summary>Once in a few frames until decided: which reading of the matrices this hand's data fits.</summary>
        /// <summary>
        /// Decides how FingerBoneMatrices are to be read, called every third frame until decided.
        /// In order: a decision remembered in glove-space.txt for this hand config's shape is used at
        /// once and checked against the scores for the next 600 checks; else 20 frames where only
        /// one reading passed decide; else, after 300 checks, a clear plurality (at least 5 sole
        /// passes and three times the next reading) decides; else at 1200 checks the decision has
        /// failed and the most common remembered answer is used as a fallback, logged as one. A
        /// fallback is not remembered or passed on, so a new hand (a scene, a rebuild) tries again.
        /// </summary>
        public void DecideSpace(List<string> log)
        {
            if (Parent == null || RestPos == null) return;
            if (SpaceBeingVerified) { Verify(log); return; }
            if (Space != GloveMath.SpaceKind.Unknown) return;
            if (!_memoryChecked)
            {
                _memoryChecked = true;
                _memoryKey = GloveSpaceMemory.Key(Count, Parent);
                if (GloveSpaceMemory.TryGet(_memoryKey, out var known, out var times))
                {
                    Space = known;
                    SpaceBeingVerified = true;
                    SpaceLine = $"{Label}: FingerBoneMatrices read as {Describe(known)}, remembered in glove-space.txt for this hand config ({_memoryKey}, decided {times} times before); checking it against the scores for the next {VerifyChecks} checks";
                    log.Add(SpaceLine);
                    return;
                }
            }
            _spaceChecks++;
            if (Tr.Pos().magnitude < 1f) return;   // hand space and world space could look alike near the origin
            var passing = GloveMath.Passing(RawM, BindInverse, Parent, Layout.Root >= 0 ? Layout.Root : 0, WristBone, RestPos,
                                            ToM4(Tr.L2W()), Tr.Lossy().x, out _lastScores);
            if (passing.Count == 1)
            {
                _passes.TryGetValue(passing[0], out var n);
                _passes[passing[0]] = n + 1;
                if (n + 1 >= 20) { Decided(passing[0], $"after {_spaceChecks} checks ({n + 1} where only it passed)", log); return; }
            }
            if (_spaceChecks >= PluralityAfter && _passes.Count > 0)
            {
                var best = GloveMath.SpaceKind.Unknown; int bestN = 0, nextN = 0;
                foreach (var kv in _passes)
                {
                    if (kv.Value > bestN) { nextN = bestN; bestN = kv.Value; best = kv.Key; }
                    else if (kv.Value > nextN) nextN = kv.Value;
                }
                if (bestN >= 5 && bestN >= 3 * nextN)
                {
                    Decided(best, $"by plurality after {_spaceChecks} checks (sole passes per reading: {string.Join(", ", _passes)})", log);
                    return;
                }
            }
            if (_spaceChecks > FailAfter)
            {
                var fallback = GloveSpaceMemory.MostCommon(out var why);
                Space = fallback;
                SpaceIsFallback = true;
                SpaceLine = $"{Label}: FAILED to decide the space of FingerBoneMatrices in {_spaceChecks} checks; passes per reading: {string.Join(", ", _passes)}. " +
                            $"Using {fallback} as a FALLBACK ({why}); a new hand (scene change, rebuild) decides again. Last scores: {_lastScores}";
                log.Add(SpaceLine);
            }
        }

        private void Decided(GloveMath.SpaceKind kind, string how, List<string> log)
        {
            Space = kind;
            SpaceIsFallback = false;
            SpaceLine = $"{Label}: FingerBoneMatrices decided as {Describe(kind)} {how}; remembered in glove-space.txt. Last scores: {_lastScores}";
            log.Add(SpaceLine);
            GloveSpaceMemory.Remember(_memoryKey ?? GloveSpaceMemory.Key(Count, Parent), kind);
        }

        /// <summary>A remembered decision against the live scores: confirmed by 5 sole passes, replaced when another reading has 20 and it has none.</summary>
        private void Verify(List<string> log)
        {
            if (Tr.Pos().magnitude < 1f) return;
            _verifyChecks++;
            var passing = GloveMath.Passing(RawM, BindInverse, Parent, Layout.Root >= 0 ? Layout.Root : 0, WristBone, RestPos,
                                            ToM4(Tr.L2W()), Tr.Lossy().x, out _lastScores);
            if (passing.Count == 1) { _verifyPasses.TryGetValue(passing[0], out var n); _verifyPasses[passing[0]] = n + 1; }
            _verifyPasses.TryGetValue(Space, out var mine);
            if (mine >= 5)
            {
                SpaceBeingVerified = false;
                log.Add($"{Label}: the remembered reading {Space} is confirmed by the scores ({mine} sole passes in {_verifyChecks} checks)");
                return;
            }
            foreach (var kv in _verifyPasses)
            {
                if (kv.Key == Space || kv.Value < 20 || mine > 0) continue;
                var was = Space;
                SpaceBeingVerified = false;
                Decided(kv.Key, $"instead of the remembered {was}: {kv.Value} sole passes against none for it in {_verifyChecks} checks", log);
                return;
            }
            if (_verifyChecks >= VerifyChecks)
            {
                SpaceBeingVerified = false;
                log.Add($"{Label}: the remembered reading {Space} is kept; the scores neither confirmed nor contradicted it in {_verifyChecks} checks (sole passes: {(_verifyPasses.Count == 0 ? "none" : string.Join(", ", _verifyPasses))}). Last scores: {_lastScores}");
            }
        }

        /// <summary>
        /// A remote player's glove takes the local glove of the same side's decisions: the same
        /// game code builds every hand's matrices and every hand config has the same hierarchy, so
        /// the reading of the matrices and the mirroring of a side hold for all hands. Logged as an
        /// assumption.
        /// </summary>
        public void CopyDecisions(Glove from, List<string> log)
        {
            if (from == null) return;
            if (from.SpaceDecided && !from.SpaceIsFallback && !SpaceDecided) AdoptSpace(from.Space, $"local {from.Label}", log);
            if (from.MirrorDecided && !MirrorDecided && SpaceDecided)
                SetMirror(from.MirrorAxis, from.RotationKnown,
                          $"{Label}: mirroring taken from the local {from.Label} ({(from.MirrorAxis >= 0 ? $"along {"xyz"[from.MirrorAxis]}" : "none")}{(from.RotationKnown ? "" : ", rotation not known")})", log);
        }

        /// <summary>Takes the other glove's decision: both hands run the same game code, so one decision holds for both.</summary>
        public void AdoptSpace(GloveMath.SpaceKind kind, string from, List<string> log)
        {
            if (Space != GloveMath.SpaceKind.Unknown && Space != GloveMath.SpaceKind.Failed && !SpaceIsFallback && !SpaceBeingVerified) return;
            Space = kind;
            SpaceIsFallback = false;
            SpaceBeingVerified = false;
            SpaceLine = $"{Label}: FingerBoneMatrices read as {Describe(kind)}, the decision made on the {from} (both hands run the same game code). " +
                        $"This hand's own last scores: {(_lastScores.Length > 0 ? _lastScores : "none yet")}";
            log.Add(SpaceLine);
        }

        public static string Describe(GloveMath.SpaceKind k)
        {
            switch (k)
            {
                case GloveMath.SpaceKind.BoneToHand: return "bone-to-hand matrices (each bone's pose in the hand object's space, no bind pose in them)";
                case GloveMath.SpaceKind.SkinToHand: return "skinning matrices in the hand object's space (bone pose times bind pose)";
                case GloveMath.SpaceKind.BoneToWorld: return "bone-to-world matrices";
                case GloveMath.SpaceKind.SkinToWorld: return "skinning matrices in world space";
                default: return k.ToString();
            }
        }

        /// <summary>This frame's bone-to-hand positions under the decided reading, or null when it is world space or undecided.</summary>
        public V3[] HandSpacePositions()
        {
            if (!SpaceDecided || GloveMath.IsWorld(Space)) return null;
            var p = new V3[Count];
            for (var i = 0; i < Count; i++) p[i] = GloveMath.Candidate(Space, RawM[i], BindInverse, i).Translation;
            return p;
        }

        /// <summary>Set by Gloves once both hands are known. <paramref name="axis"/> -1 for none.</summary>
        public void SetMirror(int axis, bool rotationKnown, string line, List<string> log)
        {
            MirrorDecided = true;
            MirrorAxis = axis;
            RotationKnown = rotationKnown;
            MirrorLine = line;
            log.Add(line);
            if (rotationKnown) BuildRestFrame(log);
        }

        private Matrix4x4 Mirror(Matrix4x4 m)
        {
            if (MirrorAxis < 0) return m;
            var s = Matrix4x4.identity;
            s[MirrorAxis, MirrorAxis] = -1f;
            return s * m * s;
        }

        private void BuildRestFrame(List<string> log)
        {
            if (!Layout.HasFrame) return;
            var rp = new Vector3[Count];
            var rr = new Quaternion[Count];
            for (var i = 0; i < Count; i++)
            {
                var m = Mirror(Matrix4x4.TRS(ToUnity(RestPos[i]), RestRot[i], Vector3.one));
                rp[i] = m.GetColumn(3);
                rr[i] = Rot(m);
            }
            if (!FrameFrom(rp, out RestFrame, out var grip)) { log.Add($"{Label}: the rest pose gives no knuckle frame"); return; }
            var inv = Quaternion.Inverse(RestFrame);
            RestInFrame = new Quaternion[Count];
            RestDirInFrame = new Vector3[Count];
            for (var i = 0; i < Count; i++) RestInFrame[i] = inv * rr[i];
            for (var f = 0; f < 5; f++)
            {
                var c = Chains[f];
                if (c == null) continue;
                for (var j = 0; j < c.Length; j++)
                {
                    var d = j + 1 < c.Length ? rp[c[j + 1]] - rp[c[j]] : rp[c[j]] - (j > 0 ? rp[c[j - 1]] : rp[Layout.Wrist]);
                    RestDirInFrame[c[j]] = inv * d;
                }
            }
            RestWristLocal = rp[Layout.Wrist];
            RestGripLocal = grip;
            RestFrameOk = true;
        }

        private bool FrameFrom(Vector3[] pos, out Quaternion frame, out Vector3 grip)
        {
            frame = Quaternion.identity;
            grip = Vector3.zero;
            if (!Layout.HasFrame) return false;
            var w = pos[Layout.Wrist];
            var f = pos[Chains[2][0]] - w;
            var a = pos[Chains[1][0]] - pos[Layout.Outer];
            var n = Vector3.Cross(f, a);
            if (f.sqrMagnitude < 1e-10f || n.sqrMagnitude < 1e-12f) return false;
            frame = Quaternion.LookRotation(f, n);
            var count = 0;
            for (var k = 1; k < 5; k++) if (Chains[k] != null) { grip += pos[Chains[k][0]]; count++; }
            grip /= Math.Max(1, count);
            return true;
        }

        /// <summary>Per frame: reads the matrices and, once everything is decided, the world pose and the knuckle frame.</summary>
        public void Update(float now)
        {
            PoseValid = false;
            if (!Alive) return;
            var n = ReadRaw();
            if (n != Count || n <= 0) return;
            FramesRead++;

            var sig = 0f;
            for (var i = 0; i < n; i++) { var m = Raw[i]; sig += m.m03 * 1.3f + m.m13 * 1.7f + m.m23 * 1.9f + m.m00 + m.m11 * 0.7f + m.m21 * 0.3f; }
            if (sig != _lastSignature) { _lastSignature = sig; LastPoseChange = now; }
            var trPos = Tr.Pos();
            if ((trPos - _lastTrPos).sqrMagnitude > 1e-8f) { _lastTrPos = trPos; LastMoveChange = now; }

            if (!SpaceDecided || !MirrorDecided || !RotationKnown || !RestFrameOk) return;
            var world = GloveMath.IsWorld(Space);
            var toWorld = Tr.L2W();
            for (var i = 0; i < n; i++)
            {
                var m = Mirror(ToUnity(GloveMath.Candidate(Space, RawM[i], BindInverse, i)));
                if (!world) m = toWorld * m;
                WorldPos[i] = m.GetColumn(3);
                WorldRot[i] = Rot(m);
            }
            if (!FrameFrom(WorldPos, out Frame, out Grip)) return;
            Wrist = WorldPos[Layout.Wrist];
            WristToMiddle = (WorldPos[Chains[2][0]] - Wrist).magnitude;
            PoseValid = TwoBone.Finite(Wrist) && TwoBone.Finite(Grip);
        }

        /// <summary>
        /// The wrist target for the avatar's arm, from the best source there is:
        /// the live bones (<see cref="TargetSource.Live"/>), else the rest pose carried by the hand
        /// object (<see cref="TargetSource.RestOnHandObject"/>, fingers at rest), else the hand
        /// object alone (<see cref="TargetSource.HandObjectOnly"/>): its position only. Since 0.4.0
        /// no rotation is taken from the hand object: in 0.3.0 its axes, read as z along the fingers,
        /// put one paw 180 degrees out until the decisions were made.
        /// </summary>
        public TargetSource Target(out Vector3 wrist, out Quaternion frame, out Vector3 grip, out float wristToMiddle)
        {
            if (PoseValid) { wrist = Wrist; frame = Frame; grip = Grip; wristToMiddle = WristToMiddle; return TargetSource.Live; }
            if (Alive && RestFrameOk)
            {
                wrist = Tr.TPoint(RestWristLocal);
                grip = Tr.TPoint(RestGripLocal);
                frame = Tr.Rot() * RestFrame;
                wristToMiddle = RestWristToMiddle * Tr.Lossy().x;
                return TargetSource.RestOnHandObject;
            }
            if (Alive)
            {
                wrist = Count > WristBone && RestPos != null ? Tr.TPoint(ToUnity(RestPos[WristBone])) : Tr.Pos();
                grip = wrist;
                frame = Tr.Rot();
                wristToMiddle = 0f;
                return TargetSource.HandObjectOnly;
            }
            wrist = grip = Vector3.zero; frame = Quaternion.identity; wristToMiddle = 0f;
            return TargetSource.None;
        }

        /// <summary>The bone's rotation now, relative to its rest rotation, both measured in the hand frame.</summary>
        public Quaternion DeltaInFrame(int bone) =>
            Quaternion.Inverse(Frame) * WorldRot[bone] * Quaternion.Inverse(RestInFrame[bone]);

        public static Quaternion Rot(Matrix4x4 m)
        {
            Vector3 z = m.GetColumn(2), y = m.GetColumn(1);
            if (z.sqrMagnitude < 1e-12f || y.sqrMagnitude < 1e-12f) return Quaternion.identity;
            return Quaternion.LookRotation(z, y);
        }

        private static Quaternion Norm(Quaternion q)
        {
            var n = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return n < 1e-6f ? Quaternion.identity : new Quaternion(q.x / n, q.y / n, q.z / n, q.w / n);
        }
    }
}
