using System;
using System.Collections.Generic;
using System.Text;
using AtfAvatarProbe;
using Il2CppVertigo.Snowbreed;
using Il2CppVertigo.VR.GpuSkinnedHand;
using AtfGloveMath;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// Finds the local player's two game hands, decides which pair they are from the controllers,
    /// keeps a <see cref="Glove"/> for each, and owns the one new write to a game object in this
    /// step: the hand-hidden blocker on those two hands.
    ///
    /// Which hands are the local player's: nothing in the object tree says so. Every player has a
    /// root with a left and a right GpuSkinnedPosableHandBehaviour under it. Once a second each
    /// pair's distance to the local rig's two controllers is measured and smoothed; the pair that
    /// stays within 0.35 m of the controllers is chosen, and another pair has to be 0.1 m closer
    /// for three scans in a row to take over. The game's own link
    /// (LocalPlayerRendererBehaviour's body module) is logged beside it and must agree before a
    /// glove is hidden.
    /// </summary>
    public static class Gloves
    {
        private const float ChooseDistance = 0.35f, KeepDistance = 0.5f, SwitchMargin = 0.1f;
        private const int SwitchScans = 3;

        private sealed class Pair
        {
            public Transform Root;
            public string Name;
            public GpuSkinnedPosableHandBehaviour Left, Right;
            public float Smoothed = float.NaN;
            public float Last = float.NaN;
            public int Better;
        }

        private static readonly Dictionary<int, Pair> Pairs = new Dictionary<int, Pair>();
        private static readonly List<string> FrameLog = new List<string>();
        private static readonly List<GpuSkinnedPosableHandBehaviour> CandidateHands = new List<GpuSkinnedPosableHandBehaviour>();
        private static readonly List<GpuSkinnedPosableHandBehaviour> _lastSearch = new List<GpuSkinnedPosableHandBehaviour>();
        private static readonly Dictionary<IntPtr, GpuSkinnedPosableHandBehaviour> PosableOf = new Dictionary<IntPtr, GpuSkinnedPosableHandBehaviour>();

        private static string _source = "none yet";

        /// <summary>The posable hand under a game HandBehaviour, found once per hand object.</summary>
        public static GpuSkinnedPosableHandBehaviour Posable(HandBehaviour hb)
        {
            if (!Interop.Alive(hb)) return null;
            if (PosableOf.TryGetValue(hb.Pointer, out var p) && Interop.Alive(p)) return p;
            try { p = hb.GetComponentInChildren<GpuSkinnedPosableHandBehaviour>(true); } catch { p = null; }
            if (PosableOf.Count > 32) PosableOf.Clear();
            PosableOf[hb.Pointer] = p;
            return Interop.Alive(p) ? p : null;
        }
        private static Pair _chosen;
        private static float _nextScan = 0.33f;

        public static Glove Left { get; private set; }
        public static Glove Right { get; private set; }
        public static int HandLayer { get; private set; } = -1;
        public static string DecisionLine { get; private set; } = "no local hands chosen yet";
        public static readonly List<string> DecisionHistory = new List<string>();
        public static readonly List<string> SetupLines = new List<string>();
        public static bool ModuleAgrees { get; private set; }
        public static string ModuleLine { get; private set; } = "not compared yet";
        public static string MirrorAxisLine { get; private set; } = "not compared yet";

        public static bool Ready => Left != null && Right != null && Left.Alive && Right.Alive;

        /// <summary>The height of the chosen hands' root object (the one named after the player), NaN when none.</summary>
        /// <summary>Every pair of hands other than the local one, with both hands alive and active.</summary>
        public static List<(int id, Transform root, string name, GpuSkinnedPosableHandBehaviour left, GpuSkinnedPosableHandBehaviour right)> OtherPairs()
        {
            var list = new List<(int, Transform, string, GpuSkinnedPosableHandBehaviour, GpuSkinnedPosableHandBehaviour)>();
            foreach (var kv in Pairs)
            {
                var p = kv.Value;
                if (p == _chosen || !Interop.Alive(p.Left) || !Interop.Alive(p.Right) || !Interop.Alive(p.Root)) continue;
                list.Add((kv.Key, p.Root, p.Name, p.Left, p.Right));
            }
            return list;
        }

        public static Transform RootTransform => _chosen != null && Interop.Alive(_chosen.Root) ? _chosen.Root : null;

        public static float RootY => _chosen != null && Interop.Alive(_chosen.Root) ? _chosen.Root.Pos().y : float.NaN;

        public static void OnScene()
        {
            _lastSearch.Clear();
            Scans.Trigger("hands", "a scene was initialised");

            // A third of a second after the body scan, so the two scene-wide searches never land in one frame.
            _nextScan = Clock.Now + 0.33f;
        }

        /// <summary>Once a second from OnUpdate.</summary>
        public static void Scan(float now)
        {
            if (now < _nextScan) return;
            _nextScan = now + 1f;
            if (!LocalRig.Ready || !Interop.Alive(LocalRig.LeftController) || !Interop.Alive(LocalRig.RightController)) return;

            // The local hands come from the game's own links (LocalRig's hand hints: the renderer
            // switch's hands module or the local pawn's body references). Only when the game names
            // no hands does a scene-wide search run, through Scans, with back-off. Once the chosen
            // pair is alive nothing is searched. 0.8.2 searched every second for the whole session.
            CandidateHands.Clear();
            var lh = Posable(LocalRig.LeftHandHint);
            var rh = Posable(LocalRig.RightHandHint);
            var chosenAlive = _chosen != null && Interop.Alive(_chosen.Left) && Interop.Alive(_chosen.Right);
            if (lh != null && rh != null) { CandidateHands.Add(lh); CandidateHands.Add(rh); _source = "the game's hand links"; }
            else if (!chosenAlive)
            {
                // A chosen pair that died is a real trigger; "none named" only asks again until a give-up.
                if (_chosen != null) Scans.Trigger("hands", "the chosen hands were destroyed");
                else Scans.Retry("hands", "the game names no local hands and none are chosen");
                if (Scans.Due("hands", out var why))
                {
                    var t0 = Scans.Start();
                    Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<GpuSkinnedPosableHandBehaviour> all = null;
                    try { all = Resources.FindObjectsOfTypeAll<GpuSkinnedPosableHandBehaviour>(); }
                    catch (Exception e) { ModLog.Fail("FindObjectsOfTypeAll<GpuSkinnedPosableHandBehaviour>", e); }
                    for (var i = 0; all != null && i < all.Length; i++) CandidateHands.Add(all[i]);
                    _source = "a scene search";
                    _lastSearch.Clear();
                    _lastSearch.AddRange(CandidateHands);
                    Scans.Done("hands", why, t0, all?.Length ?? 0, false, "candidates for the controller distance test");
                }
                else CandidateHands.AddRange(_lastSearch);
            }
            else { CandidateHands.Add(_chosen.Left); CandidateHands.Add(_chosen.Right); }
            if (_chosen != null && chosenAlive && Scans.Schedule.Wanted("hands")) Scans.Schedule.Found("hands");

            var seen = new HashSet<int>();
            for (var i = 0; i < CandidateHands.Count; i++)
            {
                var h = CandidateHands[i];
                if (!Interop.Alive(h)) continue;
                try
                {
                    var go = h.gameObject;
                    if (!go.scene.IsValid() || string.IsNullOrEmpty(go.scene.name)) continue;
                    var root = h.transform.root;
                    var id = root.GetInstanceID();
                    if (!Pairs.TryGetValue(id, out var p))
                    {
                        p = new Pair { Root = root, Name = ModLog.Redact(root.name) };
                        Pairs[id] = p;
                    }
                    var isLeft = false;
                    try { isLeft = h.IsLeftHand; } catch { continue; }
                    if (isLeft) p.Left = h; else p.Right = h;
                    seen.Add(id);
                }
                catch (Exception e) { ModLog.Fail("reading a game hand", e); }
            }
            var gone = new List<int>();
            foreach (var kv in Pairs) if (!seen.Contains(kv.Key) || !Interop.Alive(kv.Value.Root)) gone.Add(kv.Key);
            foreach (var id in gone) { if (_chosen == Pairs[id]) Drop("its hands were destroyed"); Pairs.Remove(id); }

            var lc = LocalRig.LeftController.Pos();
            var rc = LocalRig.RightController.Pos();
            Pair best = null;
            foreach (var p in Pairs.Values)
            {
                p.Last = float.NaN;
                if (!Interop.Alive(p.Left) || !Interop.Alive(p.Right)) continue;
                // A hand this mod has hidden may be switched off by the game; the chosen pair keeps
                // counting then, or hiding a glove would drop the pair and show it again.
                var hiddenByUs = p == _chosen && (Hider.IsBlocked(Left) || Hider.IsBlocked(Right));
                if (!hiddenByUs && (!p.Left.gameObject.activeInHierarchy || !p.Right.gameObject.activeInHierarchy)) continue;
                var d = 0.5f * ((p.Left.transform.Pos() - lc).magnitude + (p.Right.transform.Pos() - rc).magnitude);
                p.Last = d;
                p.Smoothed = float.IsNaN(p.Smoothed) ? d : 0.5f * p.Smoothed + 0.5f * d;
                if (best == null || p.Smoothed < best.Smoothed) best = p;
            }

            // At the mirror the game moves the hands onto the body's arms, half a metre from the
            // controllers (0.3.0 dropped the pair twice there and lost every decision). The pair
            // the game's own body module names is kept whatever the distance.
            // Since 0.6.0 a drift alone never drops the pair: the 0.5.0 mission dropped it twice
            // when the hands drifted 0.64 m (the headset switching to hand tracking), and every
            // drop hid the first-person avatar and showed both gloves for a few seconds. A hand
            // that has gone wrong is handled per hand by FirstPerson (implausible target: the arm
            // rests and that glove shows). The pair goes only when its hands are gone, or when
            // another pair is clearly closer for three scans (below).
            if (_chosen != null && float.IsNaN(_chosen.Last))
                Drop(float.IsNaN(_chosen.Last) ? "its hands are inactive or gone" : $"its hands drifted {_chosen.Smoothed:0.00} m from the controllers");

            if (_chosen == null)
            {
                if (best != null && best.Smoothed < ChooseDistance) Choose(best, $"chosen: both hands {best.Smoothed:0.00} m from the controllers on average (limit {ChooseDistance} m)");
            }
            else if (best != null && best != _chosen && best.Smoothed < _chosen.Smoothed - SwitchMargin)
            {
                best.Better++;
                if (best.Better >= SwitchScans) Choose(best, $"switched: {best.Smoothed:0.00} m from the controllers against {_chosen.Smoothed:0.00} m for {SwitchScans} scans");
            }
            foreach (var p in Pairs.Values) if (p != best) p.Better = 0;

            CompareWithModule();
            try { VoteControllerAxis(); }
            catch (Exception e) { ModLog.Fail("comparing the hands with their controllers", e); }
        }

        private static string Candidates()
        {
            var sb = new StringBuilder();
            foreach (var p in Pairs.Values)
            {
                if (sb.Length > 0) sb.Append("; ");
                sb.Append($"{p.Name}: {(float.IsNaN(p.Last) ? "not both active" : $"{p.Last:0.00} m now, {p.Smoothed:0.00} m smoothed")}");
            }
            return sb.ToString();
        }

        private static void Choose(Pair p, string reason)
        {
            if (_chosen != null) Drop("another pair of hands was chosen");
            _chosen = p;
            p.Better = 0;
            DecisionLine = $"{ModLog.Stamp} local hands: the pair under {p.Name} ({reason}). Every pair: {Candidates()}";
            ModLog.Headline(DecisionLine);
            if (DecisionHistory.Count >= 20) DecisionHistory.RemoveAt(0);
            DecisionHistory.Add($"{DateTime.Now:HH:mm:ss} {p.Name}: {reason}");

            HandBehaviour HB(GpuSkinnedPosableHandBehaviour h)
            {
                try { return h.transform.parent != null ? h.transform.parent.GetComponent<HandBehaviour>() : null; } catch { return null; }
            }
            // The same two hand objects as before keep their gloves and every decision made on them.
            if (_lastLeft != null && _lastRight != null && _lastLeft.Alive && _lastRight.Alive &&
                _lastLeft.Posable.Pointer == p.Left.Pointer && _lastRight.Posable.Pointer == p.Right.Pointer)
            {
                Left = _lastLeft;
                Right = _lastRight;
                HandLayer = p.Left.gameObject.layer;
                ModLog.Line($"- {ModLog.Stamp} local gloves: the same two hand objects as before; their decisions are kept");
                ModuleAgrees = false;
                ModuleLine = "not compared yet";
                return;
            }
            var prevLeft = _lastLeft;
            var prevRight = _lastRight;
            Left = new Glove(p.Left, HB(p.Left), true);
            Right = new Glove(p.Right, HB(p.Right), false);
            _lastLeft = Left;
            _lastRight = Right;
            HandLayer = p.Left.gameObject.layer;
            SetupLines.Clear();
            ModLog.Section($"{ModLog.Stamp} local gloves");
            ModLog.Line($"- hands layer {HandLayer} ({LocalRig.LayerName(HandLayer)}) on `{Interop.ScenePath(p.Left.transform)}`; right hand layer {p.Right.gameObject.layer}; " +
                        $"hand object scale left {p.Left.transform.Lossy().y:0.###}, right {p.Right.transform.Lossy().y:0.###}");
            ModLog.Line($"- {LocalRig.RendererLine}");
            foreach (var g in new[] { Left, Right })
            {
                var log = new List<string>();
                try { g.Setup(log); }
                catch (Exception e) { ModLog.Fail($"setting up the {g.Label}", e); log.Add($"{g.Label}: setup threw {e.GetType().Name}: {e.Message}"); }
                foreach (var l in log) { ModLog.Line("- " + l); SetupLines.Add(l); }
            }
            // New hand objects (a new scene) run the same game code as the ones before, so the
            // space and mirroring decided on those hold for these too: they are taken over instead
            // of being decided again (0.8.2 failed a fresh decision in the hub after 1201 checks).
            var adopted = new List<string>();
            if (prevLeft != null && prevLeft.SpaceDecided && prevLeft.LayoutOk && Left.LayoutOk && prevLeft.Count == Left.Count) Left.CopyDecisions(prevLeft, adopted);
            if (prevRight != null && prevRight.SpaceDecided && prevRight.LayoutOk && Right.LayoutOk && prevRight.Count == Right.Count) Right.CopyDecisions(prevRight, adopted);
            foreach (var l in adopted) { ModLog.Line($"- {ModLog.Stamp} local gloves (taken over from the previous hand objects): {l}"); SetupLines.Add(l); }
            _chosenAt = Clock.Now;
            _controllerVotes.Clear();
            MirrorAxisLine = "not decided yet";
            ModuleAgrees = false;
            ModuleLine = "not compared yet";
        }

        private static float _chosenAt;
        private static Glove _lastLeft, _lastRight;
        private static readonly Dictionary<int, int> _controllerVotes = new Dictionary<int, int>();
        private static string _lastControllerEvidence = "";

        /// <summary>
        /// Once a second while the mirroring is undecided: the render-side mirror axis from how
        /// each hand object sits on its controller (<see cref="GloveMath.ControllerMirrorAxis"/>),
        /// counted only while neither hand holds anything (a held item moves the hand onto its grip).
        /// </summary>
        private static void VoteControllerAxis()
        {
            if (Left == null || Right == null || (Left.MirrorDecided && Right.MirrorDecided)) return;
            if (!Interop.Alive(LocalRig.LeftController) || !Interop.Alive(LocalRig.RightController) || !Left.Alive || !Right.Alive) return;
            if (Holding(Left) == true || Holding(Right) == true) return;
            var axis = GloveMath.ControllerMirrorAxis(Glove.ToM4(LocalRig.LeftController.L2W()), Glove.ToM4(Left.Tr.L2W()),
                                                      Glove.ToM4(LocalRig.RightController.L2W()), Glove.ToM4(Right.Tr.L2W()), out var evidence);
            _controllerVotes.TryGetValue(axis, out var n);
            _controllerVotes[axis] = n + 1;
            if (evidence != _lastControllerEvidence && _controllerVotes.Count < 6) ModLog.Line($"- {ModLog.Stamp} mirror axis from the controllers: {(axis >= 0 ? "xyz"[axis].ToString() : "none")}; {evidence}");
            _lastControllerEvidence = evidence;
        }

        private static int ControllerAxis(out string evidence)
        {
            var best = -1; var bestCount = 0; var total = 0;
            foreach (var kv in _controllerVotes) { total += kv.Value; if (kv.Key >= 0 && kv.Value > bestCount) { best = kv.Key; bestCount = kv.Value; } }
            evidence = $"controller offsets voted {string.Join(", ", ConvertVotes())} over {total} samples; last: {_lastControllerEvidence}";
            return bestCount >= 3 && bestCount * 2 > total ? best : -1;
        }

        private static IEnumerable<string> ConvertVotes()
        {
            foreach (var kv in _controllerVotes) yield return $"{(kv.Key >= 0 ? "xyz"[kv.Key].ToString() : "none")} x{kv.Value}";
        }

        /// <summary>
        /// Decides per hand whether its skeleton has to be mirrored to match its side, from both
        /// hands' data. Waits for the space of the matrices (up to 15 s), so the data test can run;
        /// then, for a hand whose skeleton is the other side's, takes the axis from the controller
        /// offsets, waiting up to 30 s for three agreeing votes. A hand that needs mirroring along
        /// an axis that cannot be found keeps its arm target but not its rotation.
        /// </summary>
        private static void DecideMirror(List<string> log)
        {
            if (Left == null || Right == null || (Left.MirrorDecided && Right.MirrorDecided)) return;
            var waited = Clock.Now - _chosenAt;
            foreach (var g in new[] { Left, Right })
                if (!g.MirrorDecided && !g.LayoutOk) g.SetMirror(-1, true, $"{g.Label}: no finger layout ({g.FingersWhy}), so no handedness to check; the arm follows the hand object", log);
            if (Left.MirrorDecided && Right.MirrorDecided) return;
            var spacesKnown = Left.SpaceDecided && Right.SpaceDecided;
            if (!spacesKnown && waited < 15f) return;
            // A hand that turns out to be the other side's needs the controller axis: wait for it
            // only as long as needed, not the full 30 s, when three samples agree.

            // The skeleton each hand would have without mirroring, and how its data compares with the other's.
            string dataLine = "the data test needs both hands' matrices in hand space";
            var dataAxis = -2;
            V3[] lp = Left.HandSpacePositions(), rp = Right.HandSpacePositions();
            if (lp != null && rp != null && Left.LayoutOk)
            {
                var bones = new List<int> { Left.Layout.Wrist };
                foreach (var c in Left.Chains) if (c != null) bones.Add(c[0]);
                dataAxis = GloveMath.DataMirrorAxis(lp, rp, bones.ToArray(), out dataLine);
            }
            var controllerAxis = ControllerAxis(out var controllerLine);
            foreach (var g in new[] { Left, Right })
            {
                if (g.MirrorDecided) continue;
                // The config's rest skeleton has one handedness. Whether this hand's data is that
                // skeleton or its mirror image comes from the finger bases, which do not move when
                // the fingers curl; only when that is inconclusive is this frame's curl used.
                var restChir = GloveMath.Chirality(g.RestPos, g.Layout, out var restEv);
                var own = g.HandSpacePositions();
                float chir;
                string how;
                if (own == null) { chir = restChir; how = "the config's rest pose (this hand's data is not in hand space, so it is taken to be that skeleton)"; }
                else
                {
                    var bones = new List<int> { g.Layout.Wrist };
                    foreach (var c in g.Chains) if (c != null) bones.Add(c[0]);
                    var rel = GloveMath.DataMirrorAxis(own, g.RestPos, bones.ToArray(), out var relLine);
                    if (rel == -1) { chir = restChir; how = $"the rest pose, which this hand's data matches ({relLine})"; }
                    else if (rel >= 0) { chir = -restChir; how = $"the rest pose mirrored, as this hand's data is mirrored along {"xyz"[rel]} ({relLine})"; }
                    else { chir = GloveMath.Chirality(own, g.Layout, out var liveEv); how = $"this frame's data ({liveEv}), since it neither matches nor mirrors the rest pose ({relLine})"; }
                }
                var expected = g.IsLeft ? -1f : 1f;
                var head = $"{g.Label}: handedness {chir:+0.00;-0.00} from {how}; rest {restChir:+0.00;-0.00} ({restEv}); positive is a right hand; " +
                           $"between the hands: {dataLine}; ";
                if (Math.Abs(chir) < 0.15f)
                    g.SetMirror(-1, true, head + "the handedness is unclear, so the skeleton is used as the game gives it", log);
                else if (Math.Sign(chir) == Math.Sign(expected))
                    g.SetMirror(-1, true, head + $"the skeleton is a {(chir > 0 ? "right" : "left")} hand, as its side says; no mirroring", log);
                else if (GloveMath.IsWorld(g.Space))
                    g.SetMirror(-1, false, head + "the skeleton is the other side's and its matrices are in world space, which this mod cannot mirror; the hand's rotation is not used", log);
                else if (controllerAxis >= 0)
                    g.SetMirror(controllerAxis, true, head + $"the skeleton is the other side's, so the game draws it mirrored; it is mirrored here along hand-space {"xyz"[controllerAxis]} ({controllerLine})", log);
                else if (waited > 30f)
                    g.SetMirror(-1, false, head + $"the skeleton is the other side's but the mirror axis was not found in 30 s ({controllerLine}); the hand's rotation is not used, its glove stays", log);
            }
            if (Left.MirrorDecided && Right.MirrorDecided) MirrorAxisLine = $"left {(Left.MirrorAxis >= 0 ? "xyz"[Left.MirrorAxis].ToString() : "none")}, right {(Right.MirrorAxis >= 0 ? "xyz"[Right.MirrorAxis].ToString() : "none")}; data test: {dataLine}; {controllerLine}";
        }

        private static void CompareWithModule()
        {
            if (_chosen == null) return;
            var lh = LocalRig.LeftHandHint;
            var rh = LocalRig.RightHandHint;
            string line;
            if (lh == null || rh == null) { line = "the game's body module gives no hands to compare with; the controller decision stands alone"; ModuleAgrees = true; }
            else
            {
                var l = Left?.Behaviour;
                var r = Right?.Behaviour;
                var agree = l != null && r != null && lh.Pointer == l.Pointer && rh.Pointer == r.Pointer;
                ModuleAgrees = agree;
                line = agree ? "the game's body module names the same two hands" : "the game's body module names OTHER hands; the gloves are not hidden";
            }
            if (line != ModuleLine)
            {
                ModuleLine = line;
                ModLog.Line($"- {ModLog.Stamp} local hands cross-check: {line}");
            }
        }

        private static void Drop(string why)
        {
            if (_chosen == null) return;
            Hider.RemoveAll($"the local hands changed ({why})");
            ModLog.Headline($"{ModLog.Stamp} local hands under {_chosen.Name} dropped: {why}");
            if (DecisionHistory.Count >= 20) DecisionHistory.RemoveAt(0);
            DecisionHistory.Add($"{DateTime.Now:HH:mm:ss} dropped {_chosen.Name}: {why}");
            _chosen = null;
            Left = Right = null;
            DecisionLine = $"{ModLog.Stamp} no local hands ({why})";
        }

        /// <summary>Per frame, from OnLateUpdate before the avatars are driven.</summary>
        public static void Update()
        {
            if (Left == null || Right == null) return;
            var now = Clock.Now;
            var log = FrameLog;
            log.Clear();
            for (var k = 0; k < 2; k++)
            {
                var g = k == 0 ? Left : Right;
                if (!g.Alive) continue;
                try
                {
                    g.Update(now);
                    if ((g.Space == AtfGloveMath.GloveMath.SpaceKind.Unknown || g.SpaceBeingVerified) && g.FramesRead % 3 == 0)
                    {
                        g.DecideSpace(log);
                        if (g.SpaceDecided) g.CheckOrientations(log);
                    }
                }
                catch (Exception e) { ModLog.Fail($"reading the {g.Label}", e); }
            }
            // One decision of the matrices' space holds for both hands.
            // A fallback is not passed on: the other hand keeps deciding from its own scores, and a
            // decision from the scores replaces the other hand's fallback.
            if (Left.SpaceDecided && !Left.SpaceIsFallback && (!Right.SpaceDecided || Right.SpaceIsFallback)) Right.AdoptSpace(Left.Space, "left glove", log);
            else if (Right.SpaceDecided && !Right.SpaceIsFallback && (!Left.SpaceDecided || Left.SpaceIsFallback)) Left.AdoptSpace(Right.Space, "right glove", log);
            if (!Left.MirrorDecided || !Right.MirrorDecided)
            {
                try { DecideMirror(log); }
                catch (Exception e) { ModLog.Fail("deciding the gloves' mirroring", e); }
            }
            foreach (var l in log) { ModLog.Line($"- {ModLog.Stamp} {l}"); SetupLines.Add(l); }
        }

        /// <summary>Whether the left and right hand objects belong to the local pair. Used by the hider as a last guard.</summary>
        public static bool IsLocal(GpuSkinnedPosableHandBehaviour h) =>
            _chosen != null && Interop.Alive(h) && (h.Pointer == _chosen.Left?.Pointer || h.Pointer == _chosen.Right?.Pointer);

        /// <summary>Whether a hand holds something, read from its hand slot. Null when it cannot be read.</summary>
        public static bool? Holding(Glove g)
        {
            try
            {
                var slot = g?.Behaviour?.handSlot;
                if (slot == null) return null;
                return slot.HasInteractableInserted;
            }
            catch { return null; }
        }

        public static string Describe()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"- now: {DecisionLine}");
            sb.AppendLine($"- the candidate hands came from {_source}");
            sb.AppendLine($"- cross-check with the game's body module: {ModuleLine}");
            sb.AppendLine($"- layers: hands {HandLayer} ({LocalRig.LayerName(HandLayer)}); {LocalRig.RendererLine}");
            foreach (var g in new[] { Left, Right })
            {
                if (g == null) continue;
                sb.AppendLine($"- {g.Label}: {g.Count} bones, rest from {g.RestSource}, config {g.ConfigName}; space: {(g.SpaceDecided ? Glove.Describe(g.Space) : g.Space.ToString())}; " +
                              $"{(g.MirrorDecided ? (g.MirrorAxis >= 0 ? $"mirrored along {"xyz"[g.MirrorAxis]}" : "not mirrored") + (g.RotationKnown ? "" : ", ROTATION NOT KNOWN") : "mirroring not decided")}" +
                              $"{(g.FingersWhy.Length > 0 ? $"; fingers not used: {g.FingersWhy}" : "")}");
                if (g.OrientationsLine.Length > 0) sb.AppendLine($"  - {g.OrientationsLine}");
                foreach (var l in g.LayoutLines) sb.AppendLine($"  - {l}");
                if (g.Space != AtfGloveMath.GloveMath.SpaceKind.Unknown) sb.AppendLine($"  - {g.SpaceLine}");
                if (g.MirrorDecided) sb.AppendLine($"  - {g.MirrorLine}");
            }
            sb.AppendLine($"- {MirrorAxisLine}");
            return sb.ToString();
        }
    }
}
