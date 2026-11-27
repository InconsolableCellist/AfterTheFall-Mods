using System;
using System.Collections.Generic;
using AtfGloveMath;
using AtfAvatarProbe;
using Il2CppVertigo.Snowbreed;
using Il2CppVertigo.VR.GpuSkinnedHand;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// The gloves of the other bodies that wear an avatar (<c>others</c>): which hand pair belongs
    /// to which body, their finger pose for the avatar, and which of their instances the render
    /// patch draws at zero size.
    ///
    /// Nothing in the object tree links a body to its hands (the remote hands sit under a root
    /// named after the player, like the local ones). Once a second each pair's distance to the
    /// body's own hand bones (GetBonePosition of LeftHand and RightHand) is measured and smoothed;
    /// a pair within 0.3 m is taken, kept while within 0.5 m, and replaced only by a pair 0.1 m
    /// closer for three scans. One pair goes to one body: the closest assignments are made first.
    /// A body with no pair keeps its gloves and the log says why.
    /// </summary>
    public static class RemoteHands
    {
        private const float Take = 0.3f, Keep = 0.5f;

        public sealed class Assignment
        {
            public TrackedBody Body;
            /// <summary>The hand pair's root instance id. Instance ids of runtime objects are negative, so "no pair" is <see cref="HasPair"/>, never a sign test.</summary>
            public int PairId;
            public bool HasPair;
            public string PairName = "";
            public float Smoothed = float.NaN;
            public int Better, BetterId;
            public bool Drifted;
            public Glove Left, Right;
            public string Line = "no pair yet";
        }

        private static readonly Dictionary<int, Assignment> ByBody = new Dictionary<int, Assignment>();
        private static readonly Dictionary<(int, int), float> Smooth = new Dictionary<(int, int), float>();
        /// <summary>Glove objects by the hand object's pointer: set up once per hand object, reused when its pair is assigned again.</summary>
        private static readonly Dictionary<IntPtr, Glove> Cache = new Dictionary<IntPtr, Glove>();
        private static readonly List<int> Scratch = new List<int>();
        private static readonly List<string> FrameLog = new List<string>();
        public static int Assigns, Reuses, Switches, Drops;

        public static Assignment For(TrackedBody t) => t != null && ByBody.TryGetValue(t.Id, out var a) ? a : null;

        /// <summary>
        /// Once a second, after Bodies.Scan and Gloves.Scan. An assignment sticks until its body is
        /// gone from the scene or its hand objects are destroyed. It moves only when it drifted
        /// past 0.5 m and a free pair has been within 0.3 m for three scans running.
        ///
        /// 0.5.0 to 0.7.2 dropped every assignment one scan after making it: the "keep" step
        /// skipped assignments with a negative pair id, meant as "no pair", but the pair id is the
        /// hand root's instance id, which is negative for every runtime object. Every remote body
        /// was re-assigned and its two gloves were set up from scratch once a second.
        /// </summary>
        public static void Scan()
        {
            var bodies = new List<TrackedBody>();
            foreach (var t in Bodies.List)
                if (t != Bodies.Local && t.Avatar != null && t.Active && t.Initialized && t.LeftHandIndex >= 0 && t.RightHandIndex >= 0) bodies.Add(t);
            var pairs = PeerPairs();

            // Assignments go only when the body left the scene or its hands were destroyed.
            Scratch.Clear();
            foreach (var kv in ByBody)
            {
                var a = kv.Value;
                if (!Bodies.List.Contains(a.Body)) { Scratch.Add(kv.Key); continue; }
                if (a.HasPair && !pairs.Exists(p => p.id == a.PairId)) Drop(a, "its hand objects were destroyed");
            }
            foreach (var id in Scratch) ByBody.Remove(id);
            PruneCache();
            if (bodies.Count == 0) return;

            var candidates = new List<(float d, TrackedBody body, int pair)>();
            foreach (var b in bodies)
            {
                Vector3 lh, rh;
                try { b.Body.GetBonePosition(b.LeftHandIndex, out lh, out _); b.Body.GetBonePosition(b.RightHandIndex, out rh, out _); }
                catch { continue; }
                foreach (var p in pairs)
                {
                    float d;
                    try { d = 0.5f * ((p.left.transform.Pos() - lh).magnitude + (p.right.transform.Pos() - rh).magnitude); }
                    catch { continue; }
                    var key = (b.Id, p.id);
                    Smooth[key] = Smooth.TryGetValue(key, out var old) ? 0.5f * old + 0.5f * d : d;
                    candidates.Add((Smooth[key], b, p.id));
                }
            }
            candidates.Sort((x, y) => x.d.CompareTo(y.d));
            var usedPairs = new HashSet<int>();
            foreach (var a in ByBody.Values) if (a.HasPair) usedPairs.Add(a.PairId);

            foreach (var (d, body, pair) in candidates)
            {
                if (!ByBody.TryGetValue(body.Id, out var a)) { a = new Assignment { Body = body }; ByBody[body.Id] = a; }
                if (a.HasPair)
                {
                    if (pair == a.PairId)
                    {
                        a.Smoothed = d;
                        var drifted = d > Keep;
                        if (drifted != a.Drifted)
                        {
                            a.Drifted = drifted;
                            ModLog.Line($"- {ModLog.Stamp} others: body {a.Body.Label}'s hands under {a.PairName} are {(drifted ? $"{d:0.00} m from its hand bones; they are kept until a free pair is clearly closer" : "close to its hand bones again")}");
                        }
                        continue;
                    }
                    // Move only off a drifted pair, to a free pair within Take, three scans running.
                    if (a.Drifted && !usedPairs.Contains(pair) && d <= Take)
                    {
                        a.Better = a.BetterId == pair ? a.Better + 1 : 1;
                        a.BetterId = pair;
                        if (a.Better >= 3)
                        {
                            usedPairs.Remove(a.PairId);
                            Switches++;
                            Assign(a, pair, d, pairs, $"switched: its pair drifted past {Keep} m and this one was within {Take} m for three scans");
                            usedPairs.Add(pair);
                        }
                    }
                    continue;
                }
                if (usedPairs.Contains(pair) || d > Take) continue;
                Assign(a, pair, d, pairs, $"chosen: both hands {d:0.00} m from the body's hand bones (limit {Take} m)");
                usedPairs.Add(pair);
            }
            foreach (var b in bodies)
            {
                if (!ByBody.TryGetValue(b.Id, out var a)) { a = new Assignment { Body = b }; ByBody[b.Id] = a; }
                if (a.HasPair) continue;
                var nearest = float.PositiveInfinity;
                foreach (var c in candidates) if (c.body == b) nearest = Math.Min(nearest, c.d);
                a.Line = $"no pair: {(float.IsInfinity(nearest) ? "no other hand pair in the scene" : $"the nearest pair is {nearest:0.00} m from the body's hand bones (needs {Take} m), or it belongs to another body")}; its gloves are left alone";
            }

            // Smoothing entries of bodies or pairs that are gone.
            if (Smooth.Count > 4 * Math.Max(1, bodies.Count * Math.Max(1, pairs.Count)))
            {
                var keep = new HashSet<(int, int)>();
                foreach (var c in candidates) keep.Add((c.body.Id, c.pair));
                var stale = new List<(int, int)>();
                foreach (var k in Smooth.Keys) if (!keep.Contains(k)) stale.Add(k);
                foreach (var k in stale) Smooth.Remove(k);
            }
        }

        /// <summary>
        /// The hand pairs of the other players, from the host side (each pawn's body references
        /// name its two hand objects). 0.8.2 took them from a scene-wide search every second.
        /// </summary>
        private static List<(int id, Transform root, string name, GpuSkinnedPosableHandBehaviour left, GpuSkinnedPosableHandBehaviour right)> PeerPairs()
        {
            var list = new List<(int, Transform, string, GpuSkinnedPosableHandBehaviour, GpuSkinnedPosableHandBehaviour)>();
            foreach (var kv in Net.NetSync.PeerHands)
            {
                var l = Gloves.Posable(kv.Value.left);
                var r = Gloves.Posable(kv.Value.right);
                if (l == null || r == null) continue;
                Transform root = null;
                try { root = l.transform.root; } catch { }
                list.Add((kv.Key, root, $"player {Net.NetSync.Short(kv.Key)}", l, r));
            }
            return list;
        }

        private static void PruneCache()
        {
            if (Cache.Count == 0) return;
            var dead = new List<IntPtr>();
            foreach (var kv in Cache) if (!kv.Value.Alive) dead.Add(kv.Key);
            foreach (var k in dead) Cache.Remove(k);
        }

        private static Glove GloveFor(GpuSkinnedPosableHandBehaviour h, bool left, List<string> log, out bool reused)
        {
            reused = false;
            var key = h.Pointer;
            if (Cache.TryGetValue(key, out var g) && g.Alive) { reused = true; return g; }
            HandBehaviour hb = null;
            try { hb = h.transform.parent != null ? h.transform.parent.GetComponent<HandBehaviour>() : null; } catch { }
            g = new Glove(h, hb, left);
            try { g.Setup(log); }
            catch (Exception e) { log.Add($"{g.Label}: setup threw {e.GetType().Name}: {e.Message}"); }
            Cache[key] = g;
            return g;
        }

        private static void Assign(Assignment a, int pairId, float d, List<(int id, Transform root, string name, GpuSkinnedPosableHandBehaviour left, GpuSkinnedPosableHandBehaviour right)> pairs, string reason)
        {
            var p = pairs.Find(x => x.id == pairId);
            a.PairId = pairId;
            a.HasPair = true;
            a.PairName = p.name;
            a.Smoothed = d;
            a.Better = 0;
            a.Drifted = false;
            var log = new List<string>();
            a.Left = GloveFor(p.left, true, log, out var rl);
            a.Right = GloveFor(p.right, false, log, out var rr);
            Assigns++;
            if (rl && rr) Reuses++;
            a.Line = $"hands under {p.name} ({reason})";
            ModLog.Line($"- {ModLog.Stamp} others: body {a.Body.Label} gets the hands under {p.name}: {reason}{(rl && rr ? " (gloves already set up; reused)" : "")}");
            foreach (var l in log) ModLog.Line($"  - body {a.Body.Label} {l}");
        }

        private static void Drop(Assignment a, string why)
        {
            Drops++;
            ModLog.Line($"- {ModLog.Stamp} others: body {a.Body.Label} loses the hands under {a.PairName}: {why}");
            a.HasPair = false;
            a.Left = a.Right = null;
            a.Line = $"no pair ({why})";
        }

        /// <summary>
        /// Per frame from OnLateUpdate: reads the remote gloves of avatars that pose fingers this
        /// frame (near and drawn, see AvatarInstance.Detailed), gives new gloves the local gloves'
        /// decisions, and lists for the render patch the instances to draw at zero size. A glove
        /// that is not read keeps its last state, so its hiding does not flicker. No allocation.
        /// </summary>
        public static void Update()
        {
            GloveRenderPatch.Others.Clear();
            if (ByBody.Count == 0 || Bodies.OthersWearing == 0) return;
            var now = Clock.Now;
            FrameLog.Clear();
            var hide = Settings.Current.GloveHiding == GloveHide.Patch && GloveRenderPatch.Installed;
            foreach (var a in ByBody.Values)
            {
                if (a.Left == null || a.Right == null) continue;
                var inst = a.Body.Avatar;
                var read = inst != null && inst.Shown && inst.Detailed;
                One(a, a.Left, Gloves.Left, read, hide, now);
                One(a, a.Right, Gloves.Right, read, hide, now);
            }
            for (var i = 0; i < FrameLog.Count; i++) ModLog.Line($"- {ModLog.Stamp} others: {FrameLog[i]}");
        }

        private static void One(Assignment a, Glove g, Glove local, bool read, bool hide, float now)
        {
            if (!g.Alive) return;
            try
            {
                if (read || !g.MirrorDecided) g.Update(now);
                if (!g.MirrorDecided) g.CopyDecisions(local, FrameLog);
                if (hide && a.Body.Avatar != null && a.Body.Avatar.Shown && g.RotationKnown && (g.PoseValid || g.FramesRead > 0))
                    GloveRenderPatch.Others.Add((g.Tr, g.IsLeft));
            }
            catch (Exception e) { ModLog.Fail("reading a remote glove", e); }
        }

        public static bool Hidden(Glove g)
        {
            if (g == null) return false;
            foreach (var (tr, _) in GloveRenderPatch.Others) if (tr.Pointer == g.Tr.Pointer) return true;
            return false;
        }

        public static int Paired { get { var n = 0; foreach (var a in ByBody.Values) if (a.HasPair) n++; return n; } }

        public static void Clear() { ByBody.Clear(); Smooth.Clear(); Cache.Clear(); }
    }
}
