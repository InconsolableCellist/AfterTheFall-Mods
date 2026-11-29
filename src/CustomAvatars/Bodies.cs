using System;
using System.Collections.Generic;
using System.Text;
using AtfAvatarProbe;
using Il2CppVertigo.Snowbreed;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>One PlayerBodyBehaviour in a loaded scene, active or not.</summary>
    public sealed class TrackedBody
    {
        public PlayerBodyBehaviour Body;
        public GameObject Go;
        public Transform Tr;
        public MeshRenderer Renderer;
        public int Id;
        public int Number;
        public string Name;
        public int BoneCount;          // from BoneNames, 0 when unknown
        public int HeadIndex = -1;

        public bool Active, Initialized;
        public int Layer = -1;
        public float Horizontal = float.PositiveInfinity;
        public float HeadToCamera = float.NaN;
        public bool Candidate;
        public string Signature;

        /// <summary>The body moved onto a layer only the mirror draws while a mirror camera was rendering.</summary>
        public bool MirrorEvidence;
        public string MirrorEvidenceAt;

        public AvatarInstance Avatar;
        public string WantedFile = "";
        public string WhyNoAvatar = "";
        public int LeftHandIndex = -1, RightHandIndex = -1;
        /// <summary>Building or driving the avatar on this body failed; it is not tried again until the avatar changes.</summary>
        public bool AvatarFailed;

        public string Label => $"#{Number} {Name}";
    }

    /// <summary>
    /// Finds every body, decides which one is the local player's, and puts avatars on bodies or
    /// takes them off according to the <c>targets</c> setting. Scans once a second; driving the
    /// avatars each frame is in <see cref="DriveAll"/>. Copied from AtfAvatarProbe's Bodies,
    /// with the figure replaced by <see cref="AvatarInstance"/>; the local-body decision is
    /// unchanged.
    /// </summary>
    public static class Bodies
    {
        private const int MaxBodyLines = 400;

        public static readonly List<TrackedBody> List = new List<TrackedBody>();
        private static readonly Dictionary<int, TrackedBody> ById = new Dictionary<int, TrackedBody>();
        private static readonly HashSet<int> SeenThisScan = new HashSet<int>();
        private static readonly List<PlayerBodyBehaviour> _searched = new List<PlayerBodyBehaviour>();
        private static readonly Dictionary<string, BoneTable> Rigs = new Dictionary<string, BoneTable>();

        private static int _numbered;
        private static int _bodyLines;
        private static string _decisionKey = "";
        public static readonly List<string> DecisionHistory = new List<string>();

        public static TrackedBody Local { get; private set; }
        public static string LocalDecision { get; private set; } = "not decided yet";
        public static int AvatarsCreated;
        public static int AvatarsDestroyed;
        public static readonly List<string> LayerChanges = new List<string>();

        /// <summary>The layer of the local body's avatar, -1 when it has none. For annotating culling masks.</summary>
        public static int LocalAvatarLayer => Local?.Avatar?.Layer ?? -1;

        /// <summary>Layer of the local body, else of any body; used to annotate culling masks.</summary>
        public static int ReferenceLayer
        {
            get
            {
                if (Local != null && Local.Layer >= 0) return Local.Layer;
                for (var i = 0; i < List.Count; i++) if (List[i].Layer >= 0) return List[i].Layer;
                return -1;
            }
        }

        private static readonly List<PlayerBodyBehaviour> Sources = new List<PlayerBodyBehaviour>();
        private static int _hintUsed = -1;   // -1 not decided yet, 0 no hint (search), 1 hint, 2 avatar off

        /// <summary>
        /// Once a second: the bodies the mod has a use for, by reference, not by searching the
        /// scene. Your own body comes from the game's local renderer switch (LocalRig.BodyHint),
        /// the other players' from the host side of the session (NetSync.PeerBodies: each
        /// player's pawn names its body), and only those who completed the handshake and announced
        /// an avatar whose file is here are taken. Only when your avatar is on and the game names no
        /// local body does a scene-wide search run (through <see cref="Scans"/>: after a scene was
        /// initialised, F3 or the hint going away, with back-off). 0.8.2 searched every second.
        /// </summary>
        private static readonly HashSet<IntPtr> InScene = new HashSet<IntPtr>();

        public static void Scan(Camera cam)
        {
            var enabled = Settings.Current.Enabled;
            Sources.Clear();
            var hint = LocalRig.BodyHint;
            if (enabled && Interop.Alive(hint)) Sources.Add(hint);
            foreach (var kv in Net.NetSync.PeerBodies)
                if (Interop.Alive(kv.Value) && Net.NetSync.WantsBody(kv.Key)) Sources.Add(kv.Value);

            var hintNow = enabled && Interop.Alive(hint);
            var state = !enabled ? 2 : hintNow ? 1 : 0;
            if (state != _hintUsed)
            {
                _hintUsed = state;
                BodyLine($"- {ModLog.Stamp} bodies: your body {(hintNow ? "comes from the game's renderer switch; no scene search" : enabled ? "is not named by the game; a search looks for it" : "is not needed (your avatar is off)")}");
                if (!hintNow && enabled) Scans.Trigger("bodies", "the game names no local body");
            }
            if (enabled && !hintNow && Scans.Due("bodies", out var why))
            {
                var t0 = Scans.Start();
                Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<PlayerBodyBehaviour> all = null;
                try { all = Resources.FindObjectsOfTypeAll<PlayerBodyBehaviour>(); }
                catch (Exception e) { ModLog.Fail("FindObjectsOfTypeAll<PlayerBodyBehaviour>", e); }
                var n = all?.Length ?? 0;
                for (var i = 0; i < n; i++) if (Interop.Alive(all[i])) Sources.Add(all[i]);
                _searched.Clear();
                for (var i = 0; i < n; i++) if (Interop.Alive(all[i])) _searched.Add(all[i]);
                Scans.Done("bodies", why, t0, n, false, "searching until the game names the local body");
            }
            else if (enabled && !hintNow) foreach (var b in _searched) if (Interop.Alive(b)) Sources.Add(b);

            SeenThisScan.Clear();
            for (var i = 0; i < Sources.Count; i++)
            {
                var body = Sources[i];
                if (!Interop.Alive(body)) continue;
                try
                {
                    var go = body.gameObject;
                    // The scene test boxes a struct, a bool and a string through the interop: once
                    // per body, not once per body per second (a body never leaves its scene).
                    if (!InScene.Contains(body.Pointer))
                    {
                        var scene = go.scene;
                        if (!scene.IsValid() || string.IsNullOrEmpty(scene.name)) continue;   // a prefab or pooled asset
                        InScene.Add(body.Pointer);
                    }
                    var id = body.GetInstanceID();
                    if (!SeenThisScan.Add(id)) continue;
                    if (!ById.TryGetValue(id, out var t))
                    {
                        t = new TrackedBody { Body = body, Go = go, Tr = body.transform, Id = id, Number = ++_numbered, Name = go.name };
                        t.Renderer = go.GetComponent<MeshRenderer>();
                        try { var names = body.GenerationDataBehaviour?.BoneNames; t.BoneCount = names == null ? 0 : names.Length; } catch { }
                        try { t.HeadIndex = body.HeadTransformIndex; } catch { }
                        try { t.LeftHandIndex = body.LeftHandTransformIndex; t.RightHandIndex = body.RightHandTransformIndex; } catch { }
                        if (t.LeftHandIndex >= t.BoneCount) t.LeftHandIndex = -1;
                        if (t.RightHandIndex >= t.BoneCount) t.RightHandIndex = -1;
                        if (t.HeadIndex >= t.BoneCount) t.HeadIndex = -1;
                        ById[id] = t;
                        List.Add(t);
                    }
                    Refresh(t, cam);
                }
                catch (Exception e) { ModLog.Fail("reading a body", e); }
            }

            // Bodies that are gone: their avatars go with them.
            for (var i = List.Count - 1; i >= 0; i--)
            {
                var t = List[i];
                if (SeenThisScan.Contains(t.Id) && Interop.Alive(t.Body)) continue;
                var dead = !Interop.Alive(t.Body);
                if (t.Avatar != null) DestroyAvatar(t, dead ? "its body was destroyed" : "the mod no longer has a use for this body");
                BodyLine($"- {ModLog.Stamp} body {t.Label} {(dead ? "is gone (destroyed or unloaded)" : "is no longer tracked")}");
                ById.Remove(t.Id);
                List.RemoveAt(i);
                if (Local == t) Local = null;
            }

            DecideLocal();
        }

        private static void Refresh(TrackedBody t, Camera cam)
        {
            var go = t.Go;
            t.Active = go.activeInHierarchy;
            t.Initialized = false;
            try { t.Initialized = t.Active && t.Body.IsAnimationInitialized; } catch { }

            var layer = go.layer;
            if (t.Layer >= 0 && layer != t.Layer)
            {
                var line = $"{ModLog.Stamp} body {t.Label} layer {t.Layer} ({LayerMask.LayerToName(t.Layer)}) -> {layer} ({LayerMask.LayerToName(layer)}); " +
                           $"active={t.Active}; {CameraWatch.MirrorState()}";
                ModLog.Headline(line);
                if (LayerChanges.Count < 60) LayerChanges.Add(line);
            }
            t.Layer = layer;

            // Evidence: the body is on a layer the mirror draws and the main camera does not,
            // while a mirror camera is rendering. Checked every scan, because the layer change
            // and the first mirror render can land in either order.
            var mirrorOnly = (CameraWatch.MirrorMask & (1 << layer)) != 0 && (CameraWatch.WidestMainMask & (1 << layer)) == 0;
            if (!t.MirrorEvidence && mirrorOnly && t.Active && CameraWatch.MirrorRenderedRecently)
            {
                t.MirrorEvidence = true;
                t.MirrorEvidenceAt = DateTime.Now.ToString("HH:mm:ss");
                ModLog.Line($"  - {ModLog.Stamp} evidence: body {t.Label} is on layer {layer} ({LayerMask.LayerToName(layer)}), which the mirror draws and the main camera does not, while a mirror camera is rendering");
            }
            else if (t.MirrorEvidence && !mirrorOnly)
            {
                t.MirrorEvidence = false;
                ModLog.Line($"  - {ModLog.Stamp} body {t.Label} left the mirror's layer (now {layer}); its mirror evidence is cleared");
            }

            t.Horizontal = float.PositiveInfinity;
            t.HeadToCamera = float.NaN;
            if (Interop.Alive(cam))
            {
                var camPos = cam.transform.Pos();
                var root = t.Tr.Pos();
                t.Horizontal = new Vector2(root.x - camPos.x, root.z - camPos.z).magnitude;
                if (t.Initialized && t.HeadIndex >= 0)
                {
                    try
                    {
                        Fast.Bone(t.Body, t.HeadIndex, out var head, out _);
                        t.HeadToCamera = (head - camPos).magnitude;
                    }
                    catch { }
                }
            }

            // Only an active, initialized body whose head bone is near the camera can be the
            // local one. Inactive bodies keep stale positions (0.1.0 saw several by the mirror).
            // Never a body the network code knows belongs to another player or an AI companion, and
            // in a mission, where the game names the local pawn's body, never any other body:
            // 0.7.2 took the other player's body as yours when your heads came within 0.3 m.
            t.Candidate = !NotMine(t) && t.Initialized && !float.IsNaN(t.HeadToCamera) && t.HeadToCamera <= Settings.Current.LocalHeadRadius;

            string skin;
            try
            {
                var cs = t.Body.CurrentSkin;
                skin = Interop.Alive(cs) ? $"{cs.name} (SkinId {cs.SkinId})" : "none";
            }
            catch { skin = "unavailable"; }

            var signature = $"{t.Active}/{t.Initialized}/{t.Layer}/{skin}";
            if (signature == t.Signature) return;
            var first = t.Signature == null;
            t.Signature = signature;
            BodyLine($"- {ModLog.Stamp} body {t.Label}{(first ? " first seen" : "")}: active={t.Active} initialized={t.Initialized} " +
                     $"layer {t.Layer} ({LayerMask.LayerToName(t.Layer)}), skin {skin}, root {Dist(t.Horizontal)} from the camera horizontally, " +
                     $"head bone {(float.IsNaN(t.HeadToCamera) ? "not read" : Dist(t.HeadToCamera))} from the camera, " +
                     $"bones {t.BoneCount}");
        }

        /// <summary>
        /// Chooses the local body. Rules, in order:
        /// 1. Keep the current one while it is active and initialized and its head bone stays
        ///    within twice local_head_radius of the camera, or it carries mirror evidence.
        /// 2. Otherwise prefer bodies with mirror evidence, then any candidate (active,
        ///    initialized, head bone within local_head_radius). Of several, the nearest head wins.
        /// 3. With no candidate, keep the current one while it is merely inactive: the game
        ///    switches the local body off away from the mirror, and nothing else has claimed it.
        /// The decision is logged only when the chosen body or the reason changes.
        /// </summary>
        /// <summary>A body that cannot be yours: mapped to another player's host, an AI companion, or not the local pawn's body when the game names it.</summary>
        private static bool NotMine(TrackedBody t)
        {
            if (Net.NetSync.IsKnownRemote(t)) return true;
            var known = Net.NetSync.KnownLocalBodyId;
            return known != int.MinValue && t.Id != known;
        }

        private static void DecideLocal()
        {
            // The game's own renderer switch names your body: that settles it.
            var hint = LocalRig.BodyHint;
            if (Settings.Current.Enabled && Interop.Alive(hint) && ById.TryGetValue(hint.GetInstanceID(), out var named))
            {
                Decide(named, "named by the game's local renderer switch", null);
                return;
            }
            var radius = Settings.Current.LocalHeadRadius;
            var current = Local != null && Interop.Alive(Local.Body) && ById.ContainsKey(Local.Id) && !NotMine(Local) ? Local : null;

            if (current != null && current.Initialized &&
                (current.MirrorEvidence || (!float.IsNaN(current.HeadToCamera) && current.HeadToCamera <= 2f * radius)))
            {
                Decide(current, current.MirrorEvidence ? "kept: mirror evidence" : "kept: active, head within twice the radius", null);
                return;
            }

            TrackedBody best = null;
            var evidenceOnly = false;
            var count = 0;
            for (var pass = 0; pass < 2 && best == null; pass++)
            {
                count = 0;
                for (var i = 0; i < List.Count; i++)
                {
                    var t = List[i];
                    var ok = pass == 0 ? t.MirrorEvidence && t.Initialized && !NotMine(t) : t.Candidate;
                    if (!ok) continue;
                    count++;
                    if (best == null || Head(t) < Head(best)) best = t;
                }
                evidenceOnly = pass == 0 && best != null;
            }

            if (best != null)
            {
                var reason = evidenceOnly ? "chosen: mirror evidence" : "chosen: active, head within the radius";
                Decide(best, count > 1 ? reason + $", nearest head of {count}" : reason, count > 1 ? (evidenceOnly ? EvidenceList() : Candidates()) : null);
                return;
            }

            if (current != null && !current.Initialized)
            {
                Decide(current, "kept: inactive or not initialized, no other candidate", null);
                return;
            }
            Decide(null, "none: no active body has its head bone within the radius", null);
        }

        private static float Head(TrackedBody t) => float.IsNaN(t.HeadToCamera) ? float.PositiveInfinity : t.HeadToCamera;

        private static void Decide(TrackedBody chosen, string reason, string others)
        {
            var key = $"{(chosen == null ? 0 : chosen.Id)}|{reason}";
            if (key != _decisionKey)
            {
                _decisionKey = key;
                LocalDecision = chosen == null
                    ? $"{ModLog.Stamp} no local body ({reason})"
                    : $"{ModLog.Stamp} local body {chosen.Label} ({reason}): active={chosen.Active}, layer {chosen.Layer}, " +
                      $"head bone {(float.IsNaN(chosen.HeadToCamera) ? "not read" : Dist(chosen.HeadToCamera))}, root {Dist(chosen.Horizontal)} horizontally" +
                      $"{(chosen.MirrorEvidence ? $", mirror evidence since {chosen.MirrorEvidenceAt}" : "")}";
                ModLog.Headline(LocalDecision);
                if (others != null) ModLog.Line($"  - all that qualified: {others}");
                var compact = $"{DateTime.Now:HH:mm:ss} {(chosen == null ? "none" : chosen.Label)}: {reason}" +
                              $"{(chosen != null && !float.IsNaN(chosen.HeadToCamera) ? $", head {Dist(chosen.HeadToCamera)}" : "")}";
                if (DecisionHistory.Count >= 50) DecisionHistory.RemoveAt(0);
                DecisionHistory.Add(compact);
            }

            if (chosen != Local)
            {
                if (Local != null && Local.Avatar != null)
                    DestroyAvatar(Local, "it is no longer the local body");
                Local = chosen;
            }
        }

        private static string EvidenceList()
        {
            var sb = new StringBuilder();
            for (var i = 0; i < List.Count; i++)
            {
                var t = List[i];
                if (!t.MirrorEvidence || !t.Initialized) continue;
                if (sb.Length > 0) sb.Append("; ");
                sb.Append($"{t.Label} layer {t.Layer}, head {(float.IsNaN(t.HeadToCamera) ? "not read" : Dist(t.HeadToCamera))}, evidence since {t.MirrorEvidenceAt}");
            }
            return sb.ToString();
        }

        private static string Candidates()
        {
            var sb = new StringBuilder();
            for (var i = 0; i < List.Count; i++)
            {
                var t = List[i];
                if (!t.Candidate) continue;
                if (sb.Length > 0) sb.Append("; ");
                sb.Append($"{t.Label} root {Dist(t.Horizontal)}, active={t.Active}, head {(float.IsNaN(t.HeadToCamera) ? "not read" : Dist(t.HeadToCamera))}");
            }
            return sb.ToString();
        }

        /// <summary>How many bodies other than yours wear an avatar now.</summary>
        public static int OthersWearing
        {
            get { var n = 0; for (var i = 0; i < List.Count; i++) if (List[i] != Local && List[i].Avatar != null) n++; return n; }
        }

        /// <summary>
        /// Whether this body should wear an avatar, and which assets. Your body wears yours while
        /// <c>enabled</c> is on. Any other body wears an avatar only when its player completed the
        /// handshake and announced an avatar whose file is here; every other body, AI companions
        /// included, is left completely vanilla. Returns false when the body should wear nothing;
        /// <paramref name="assets"/> may still be null while the file loads.
        /// </summary>
        private static bool Desired(TrackedBody t, out AvatarAssets assets, out string why)
        {
            assets = null;
            why = "";
            if (t.AvatarFailed) { why = "building it failed earlier"; return false; }
            var s = Settings.Current;
            if (t == Local)
            {
                if (!s.Enabled) { why = "your avatar is off (F3)"; return false; }
                assets = AvatarSource.Assets;
                return true;
            }
            switch (Net.NetSync.For(t, out var netFile, out var netWhy))
            {
                case Net.NetSync.Choice.Wear:
                    t.WantedFile = netFile;
                    assets = AvatarLibrary.Get(netFile, out why);
                    if (why.Length > 0) why = $"announced by the player: {why}";
                    return true;
                case Net.NetSync.Choice.Vanilla: why = netWhy; return false;
                default: why = "no player with the mod announced an avatar for this body"; return false;
            }
        }

        /// <summary>
        /// Puts avatars on and takes them off. Called after each scan and when the settings
        /// change. At most one avatar is built per call, so building several in `all` mode is
        /// spread over seconds.
        /// </summary>
        /// <summary>Returns true when an avatar was built in this call.</summary>
        public static bool Sync()
        {
            var built = false;
            for (var i = 0; i < List.Count; i++)
            {
                var t = List[i];
                if (t.Avatar != null && t.Avatar.RootLost)
                    DestroyAvatar(t, "its objects were destroyed by the game (scene unload?); it is rebuilt");
                var wanted = Desired(t, out var assets, out var why);
                t.WhyNoAvatar = why;
                if (!wanted)
                {
                    if (t.Avatar != null) DestroyAvatar(t, $"it is no longer a target ({why})");
                    continue;
                }
                if (t.Avatar != null && assets != null && t.Avatar.Assets != assets)
                    DestroyAvatar(t, "another avatar file is wanted for it");
                if (t.Avatar != null && t == Local && assets == null)
                    DestroyAvatar(t, "the avatar file is unloaded");
                if (t.Avatar != null || !t.Active || !t.Initialized || assets == null || built) continue;
                built = true;
                CreateAvatar(t, assets);
            }
            return built;
        }

        /// <summary>Forgets earlier failures, for a new avatar file or changed settings.</summary>
        public static void ClearFailures()
        {
            for (var i = 0; i < List.Count; i++) List[i].AvatarFailed = false;
        }

        private static void CreateAvatar(TrackedBody t, AvatarAssets assets)
        {
            try
            {
                var problems = new List<string>();
                var gen = t.Body.GenerationDataBehaviour;
                var table = RigTable(gen, problems);
                if (table == null || table.Count == 0 || !table.HasRest)
                {
                    ModLog.Problem($"avatar for body {t.Label}", $"no avatar for body {t.Label}: the game rig's bones or rest pose are unknown. {string.Join("; ", problems)}");
                    t.AvatarFailed = true;
                    return;
                }
                var named = NamedBones.Read(t.Body, table.Count, problems);
                for (var i = 0; i < problems.Count; i++) ModLog.Line($"  - problem reading body {t.Label}: {problems[i]}");
                t.Avatar = AvatarInstance.Create(t, table, named, assets);
                if (t.Avatar == null) { t.AvatarFailed = true; return; }
                AvatarsCreated++;
            }
            catch (Exception e)
            {
                ModLog.Fail($"building the avatar for body {t.Label}", e);
                t.AvatarFailed = true;
                if (t.Avatar != null) DestroyAvatar(t, "building it failed");
            }
        }

        private static BoneTable RigTable(Il2CppVertigo.PlayerBody.PlayerBodyGenerationDataBehaviour gen, List<string> problems)
        {
            string key;
            try
            {
                var names = gen.BoneNames;
                key = $"{gen.RigId}/{(names == null ? 0 : names.Length)}/{(names != null && names.Length > 0 ? names[0] : "")}";
            }
            catch { key = null; }
            if (key != null && Rigs.TryGetValue(key, out var cached)) return cached;

            var table = BoneTable.Build(gen, problems);
            if (key != null && table != null)
            {
                Rigs[key] = table;
                ModLog.Section($"Game rig {table.RigId} ({table.Count} bones)");
                ModLog.Line("Derived from PlayerBodyGenerationDataBehaviour.BoneNames and RigBoneState, as in AtfAvatarProbe. Named index columns come from the first body seen with this rig.");
                NamedBone[] named = null;
                try
                {
                    for (var i = 0; i < List.Count && named == null; i++)
                        if (Interop.Alive(List[i].Body) && List[i].Body.GenerationDataBehaviour?.Pointer == gen.Pointer)
                            named = NamedBones.Read(List[i].Body, table.Count, new List<string>());
                }
                catch { }
                table.Log(named);
            }
            return table;
        }

        /// <summary>
        /// The game rig's rest head height (model space, metres) for this body's rig, or NaN.
        /// Read for the first-person avatar's scale when the mirror instance is not there.
        /// </summary>
        /// <summary>The body whose root is nearest the camera horizontally, any state. Only its rig is used (for a rest head height).</summary>
        public static TrackedBody NearestToCamera()
        {
            TrackedBody best = null;
            for (var i = 0; i < List.Count; i++)
                if (Interop.Alive(List[i].Body) && (best == null || List[i].Horizontal < best.Horizontal)) best = List[i];
            return best;
        }

        public static float GameRestHead(PlayerBodyBehaviour body)
        {
            try
            {
                if (!Interop.Alive(body)) return float.NaN;
                var table = RigTable(body.GenerationDataBehaviour, new List<string>());
                if (table == null || !table.HasRest) return float.NaN;
                var head = body.HeadTransformIndex;
                return head >= 0 && head < table.Count ? table.RestWorldPosition[head].y : float.NaN;
            }
            catch { return float.NaN; }
        }

        public static void DestroyAvatar(TrackedBody t, string why)
        {
            if (t.Avatar == null) return;
            var a = t.Avatar;
            t.Avatar = null;
            AvatarsDestroyed++;
            ModLog.Try("removing an avatar", () => a.Destroy(why));
        }

        /// <summary>Called each frame from OnLateUpdate.</summary>
        public static void DriveAll()
        {
            for (var i = 0; i < List.Count; i++)
            {
                var t = List[i];
                var a = t.Avatar;
                if (a == null) continue;
                var t0 = Perf.Begin();
                try { a.Drive(); }
                catch (Exception e)
                {
                    ModLog.Fail($"driving avatar #{a.Number}", e);
                    t.AvatarFailed = true;
                    DestroyAvatar(t, "driving it threw; it is not rebuilt until the settings or the avatar change");
                }
                Perf.End(t == Local ? Perf.Part.Local : Perf.Part.Others, t0);
            }
        }

        /// <summary>Once a second: visibility, the vanilla mesh, and the pose numbers.</summary>
        public static void CheckAll()
        {
            for (var i = 0; i < List.Count; i++)
            {
                var a = List[i].Avatar;
                if (a == null) continue;
                ModLog.Try($"checking avatar #{a.Number}", a.CheckOncePerSecond);
            }
        }

        /// <summary>Takes the avatar off every body that wears these assets.</summary>
        public static void RemoveWearing(AvatarAssets assets, string why)
        {
            if (assets == null) return;
            for (var i = 0; i < List.Count; i++)
                if (List[i].Avatar != null && List[i].Avatar.Assets == assets) DestroyAvatar(List[i], why);
        }

        public static void RemoveAll(string why)
        {
            for (var i = 0; i < List.Count; i++)
                if (List[i].Avatar != null) DestroyAvatar(List[i], why);
        }

        private static void BodyLine(string text)
        {
            if (_bodyLines > MaxBodyLines) return;
            _bodyLines++;
            ModLog.Line(_bodyLines > MaxBodyLines ? $"- {ModLog.Stamp} (more body lines are not written this scene)" : text);
        }

        public static void OnScene()
        {
            _searched.Clear();
            InScene.Clear();
            _hintUsed = -1;
            _bodyLines = 0;
        }

        public static string Dist(float d) => float.IsInfinity(d) ? "inf" : $"{d:0.00} m";

        public static string Describe()
        {
            var sb = new StringBuilder();
            for (var i = 0; i < List.Count; i++)
            {
                var t = List[i];
                if (t.Avatar == null && !t.Candidate && !t.AvatarFailed && t != Local) continue;
                sb.AppendLine($"- body {t.Label}: active={t.Active} initialized={t.Initialized} layer {t.Layer}, root {Dist(t.Horizontal)} horizontally, " +
                              $"head {(float.IsNaN(t.HeadToCamera) ? "not read" : Dist(t.HeadToCamera))}, local={(t == Local ? "yes" : "no")}, " +
                              $"avatar {(t.Avatar != null ? "#" + t.Avatar.Number : t.AvatarFailed ? "FAILED" : "none")}");
                if (t.Avatar != null) sb.AppendLine("  - " + t.Avatar.Describe());
            }
            return sb.Length == 0 ? "- (no avatar and no local candidate)\n" : sb.ToString();
        }
    }
}
