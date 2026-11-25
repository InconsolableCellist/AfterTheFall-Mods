using System;
using System.Collections.Generic;
using System.Text;
using Il2CppVertigo.Snowbreed;
using UnityEngine;

namespace AtfAvatarProbe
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

        public Figure Figure;
        public bool FigureFailed;

        public string Label => $"#{Number} {Name}";
    }

    /// <summary>
    /// Finds every body, decides which one is the local player's, and creates or removes
    /// figures according to the <c>targets</c> setting. Scans once a second; placing the
    /// figures each frame is in <see cref="PlaceFigures"/>.
    /// </summary>
    public static class Bodies
    {
        private const int MaxBodyLines = 400;

        public static readonly List<TrackedBody> List = new List<TrackedBody>();
        private static readonly Dictionary<int, TrackedBody> ById = new Dictionary<int, TrackedBody>();
        private static readonly HashSet<int> SeenThisScan = new HashSet<int>();
        private static readonly Dictionary<string, BoneTable> Rigs = new Dictionary<string, BoneTable>();

        private static int _numbered;
        private static int _bodyLines;
        private static string _decisionKey = "";
        public static readonly List<string> DecisionHistory = new List<string>();

        public static TrackedBody Local { get; private set; }
        public static string LocalDecision { get; private set; } = "not decided yet";
        public static int FiguresCreated;
        public static int FiguresDestroyed;
        public static readonly List<string> LayerChanges = new List<string>();

        /// <summary>The local figure when it exists, for the lag measure.</summary>
        public static Figure LocalFigure => Local?.Figure;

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

        public static void Scan(Camera cam)
        {
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<PlayerBodyBehaviour> all;
            try { all = Resources.FindObjectsOfTypeAll<PlayerBodyBehaviour>(); }
            catch (Exception e) { ProbeLog.Fail("FindObjectsOfTypeAll<PlayerBodyBehaviour>", e); return; }

            SeenThisScan.Clear();
            var count = all == null ? 0 : all.Length;
            for (var i = 0; i < count; i++)
            {
                var body = all[i];
                if (!Interop.Alive(body)) continue;
                try
                {
                    var go = body.gameObject;
                    var scene = go.scene;
                    if (!scene.IsValid() || string.IsNullOrEmpty(scene.name)) continue;   // a prefab or pooled asset
                    var id = body.GetInstanceID();
                    SeenThisScan.Add(id);
                    if (!ById.TryGetValue(id, out var t))
                    {
                        t = new TrackedBody { Body = body, Go = go, Tr = body.transform, Id = id, Number = ++_numbered, Name = go.name };
                        t.Renderer = go.GetComponent<MeshRenderer>();
                        try { var names = body.GenerationDataBehaviour?.BoneNames; t.BoneCount = names == null ? 0 : names.Length; } catch { }
                        try { t.HeadIndex = body.HeadTransformIndex; } catch { }
                        if (t.HeadIndex >= t.BoneCount) t.HeadIndex = -1;
                        ById[id] = t;
                        List.Add(t);
                    }
                    Refresh(t, cam);
                }
                catch (Exception e) { ProbeLog.Fail("reading a body", e); }
            }

            // Bodies that are gone: their figures go with them.
            for (var i = List.Count - 1; i >= 0; i--)
            {
                var t = List[i];
                if (SeenThisScan.Contains(t.Id) && Interop.Alive(t.Body)) continue;
                if (t.Figure != null) DestroyFigure(t, "its body was destroyed");
                BodyLine($"- {ProbeLog.Stamp} body {t.Label} is gone (destroyed or unloaded)");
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
                var line = $"{ProbeLog.Stamp} body {t.Label} layer {t.Layer} ({LayerMask.LayerToName(t.Layer)}) -> {layer} ({LayerMask.LayerToName(layer)}); " +
                           $"active={t.Active}; {CameraWatch.MirrorState()}";
                ProbeLog.Headline(line);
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
                ProbeLog.Line($"  - {ProbeLog.Stamp} evidence: body {t.Label} is on layer {layer} ({LayerMask.LayerToName(layer)}), which the mirror draws and the main camera does not, while a mirror camera is rendering");
            }
            else if (t.MirrorEvidence && !mirrorOnly)
            {
                t.MirrorEvidence = false;
                ProbeLog.Line($"  - {ProbeLog.Stamp} body {t.Label} left the mirror's layer (now {layer}); its mirror evidence is cleared");
            }

            t.Horizontal = float.PositiveInfinity;
            t.HeadToCamera = float.NaN;
            if (Interop.Alive(cam))
            {
                var camPos = cam.transform.position;
                var root = t.Tr.position;
                t.Horizontal = new Vector2(root.x - camPos.x, root.z - camPos.z).magnitude;
                if (t.Initialized && t.HeadIndex >= 0)
                {
                    try
                    {
                        t.Body.GetBonePosition(t.HeadIndex, out var head, out _);
                        t.HeadToCamera = (head - camPos).magnitude;
                    }
                    catch { }
                }
            }

            // Only an active, initialized body whose head bone is near the camera can be the
            // local one. Inactive bodies keep stale positions (0.1.0 saw several by the mirror).
            t.Candidate = t.Initialized && !float.IsNaN(t.HeadToCamera) && t.HeadToCamera <= Settings.Current.LocalHeadRadius;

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
            BodyLine($"- {ProbeLog.Stamp} body {t.Label}{(first ? " first seen" : "")}: active={t.Active} initialized={t.Initialized} " +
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
        private static void DecideLocal()
        {
            var radius = Settings.Current.LocalHeadRadius;
            var current = Local != null && Interop.Alive(Local.Body) && ById.ContainsKey(Local.Id) ? Local : null;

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
                    var ok = pass == 0 ? t.MirrorEvidence && t.Initialized : t.Candidate;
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
                    ? $"{ProbeLog.Stamp} no local body ({reason})"
                    : $"{ProbeLog.Stamp} local body {chosen.Label} ({reason}): active={chosen.Active}, layer {chosen.Layer}, " +
                      $"head bone {(float.IsNaN(chosen.HeadToCamera) ? "not read" : Dist(chosen.HeadToCamera))}, root {Dist(chosen.Horizontal)} horizontally" +
                      $"{(chosen.MirrorEvidence ? $", mirror evidence since {chosen.MirrorEvidenceAt}" : "")}";
                ProbeLog.Headline(LocalDecision);
                if (others != null) ProbeLog.Line($"  - all that qualified: {others}");
                var compact = $"{DateTime.Now:HH:mm:ss} {(chosen == null ? "none" : chosen.Label)}: {reason}" +
                              $"{(chosen != null && !float.IsNaN(chosen.HeadToCamera) ? $", head {Dist(chosen.HeadToCamera)}" : "")}";
                if (DecisionHistory.Count >= 50) DecisionHistory.RemoveAt(0);
                DecisionHistory.Add(compact);
            }

            if (chosen != Local)
            {
                if (Local != null && Local.Figure != null && Settings.Current.Targets == TargetMode.Self)
                    DestroyFigure(Local, "it is no longer the local body");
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

        private static bool Wanted(TrackedBody t)
        {
            if (t.FigureFailed) return false;
            switch (Settings.Current.Targets)
            {
                case TargetMode.All: return true;
                case TargetMode.Self: return t == Local;
                default: return false;
            }
        }

        /// <summary>Creates and removes figures. Called after each scan and when the settings change.</summary>
        public static void Sync()
        {
            for (var i = 0; i < List.Count; i++)
            {
                var t = List[i];
                var wanted = Wanted(t);
                if (t.Figure != null && t.Figure.RootLost)
                {
                    DestroyFigure(t, "its objects were destroyed by the game (scene unload?); it is rebuilt");
                }
                if (!wanted)
                {
                    if (t.Figure != null) DestroyFigure(t, $"it is no longer a target (targets = {Settings.Current.Targets.ToString().ToLowerInvariant()})");
                    continue;
                }
                if (t.Figure != null || !t.Active || !t.Initialized) continue;
                if (!ProbeMaterials.Ensure()) continue;
                CreateFigure(t);
            }
        }

        private static void CreateFigure(TrackedBody t)
        {
            try
            {
                var problems = new List<string>();
                var gen = t.Body.GenerationDataBehaviour;
                var table = RigTable(gen, problems);
                var boneCount = table?.Count ?? 0;
                if (boneCount == 0)
                {
                    ProbeLog.Headline($"{ProbeLog.Stamp} no figure for body {t.Label}: the bone count is unknown, so bone indices cannot be checked. {string.Join("; ", problems)}");
                    t.FigureFailed = true;
                    return;
                }
                var named = NamedBones.Read(t.Body, boneCount, problems);
                var skeleton = ProbeSkeleton.Build(table, named);
                if (skeleton.JointBone.Length == 0)
                {
                    ProbeLog.Headline($"{ProbeLog.Stamp} no figure for body {t.Label}: no named bone index is usable. {string.Join("; ", problems)}");
                    t.FigureFailed = true;
                    return;
                }

                t.Figure = Figure.Create(t, skeleton);
                FiguresCreated++;
                ProbeLog.Headline($"{ProbeLog.Stamp} figure #{t.Figure.Number} created for body {t.Label}: {skeleton.JointBone.Length} joints, {skeleton.LinkChild.Length} links, " +
                                  $"layer {t.Figure.Layer} ({LayerMask.LayerToName(t.Figure.Layer)}), shader {ProbeMaterials.ShaderName}, " +
                                  $"body scale {t.Tr.lossyScale.y:0.###}, root {Dist(t.Horizontal)} from the camera horizontally");
                ProbeLog.Line($"  - links: {skeleton.Describe()}");
                for (var i = 0; i < problems.Count; i++) ProbeLog.Line($"  - problem: {problems[i]}");
            }
            catch (Exception e)
            {
                ProbeLog.Fail($"creating the figure for body {t.Label}", e);
                t.FigureFailed = true;
                if (t.Figure != null) DestroyFigure(t, "creating it failed");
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
                ProbeLog.Section($"Rig {table.RigId} ({table.Count} bones)");
                ProbeLog.Line("Derived from PlayerBodyGenerationDataBehaviour.BoneNames and RigBoneState. Named index columns come from the first body seen with this rig.");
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

        public static void DestroyFigure(TrackedBody t, string why)
        {
            if (t.Figure == null) return;
            var f = t.Figure;
            t.Figure = null;
            FiguresDestroyed++;
            ProbeLog.Try("destroying a figure", () => f.Destroy(why));
        }

        /// <summary>Called each frame from OnLateUpdate, or from the render callback.</summary>
        public static void PlaceFigures()
        {
            var time = Time.time;
            for (var i = 0; i < List.Count; i++)
            {
                var t = List[i];
                var f = t.Figure;
                if (f == null) continue;
                try { f.Place(time); }
                catch (Exception e)
                {
                    ProbeLog.Fail($"placing figure #{f.Number}", e);
                    t.FigureFailed = true;
                    DestroyFigure(t, "placing it threw; it is not rebuilt this session");
                }
            }
        }

        /// <summary>Once a second: whether any camera drew the figures and the vanilla bodies.</summary>
        public static void CheckVisibility()
        {
            for (var i = 0; i < List.Count; i++)
            {
                var f = List[i].Figure;
                if (f == null) continue;
                ProbeLog.Try($"visibility of figure #{f.Number}", f.CheckVisibility);
            }
        }

        public static void RestoreAll(string why)
        {
            for (var i = 0; i < List.Count; i++)
                if (List[i].Figure != null) DestroyFigure(List[i], why);
        }

        private static void BodyLine(string text)
        {
            if (_bodyLines > MaxBodyLines) return;
            _bodyLines++;
            ProbeLog.Line(_bodyLines > MaxBodyLines ? $"- {ProbeLog.Stamp} (more body lines are not written this scene)" : text);
        }

        public static void OnScene()
        {
            _bodyLines = 0;
        }

        public static string Dist(float d) => float.IsInfinity(d) ? "inf" : $"{d:0.00} m";

        public static string Describe()
        {
            var sb = new StringBuilder();
            for (var i = 0; i < List.Count; i++)
            {
                var t = List[i];
                if (t.Figure == null && !t.Candidate && !t.FigureFailed) continue;
                sb.AppendLine($"- body {t.Label}: active={t.Active} initialized={t.Initialized} layer {t.Layer}, root {Dist(t.Horizontal)} horizontally, " +
                              $"head {(float.IsNaN(t.HeadToCamera) ? "not read" : Dist(t.HeadToCamera))}, local={(t == Local ? "yes" : "no")}, " +
                              $"figure {(t.Figure != null ? "#" + t.Figure.Number : t.FigureFailed ? "FAILED" : "none")}");
                if (t.Figure != null) sb.AppendLine("  - " + t.Figure.Describe());
            }
            return sb.Length == 0 ? "- (no figure and no local candidate)\n" : sb.ToString();
        }
    }
}
