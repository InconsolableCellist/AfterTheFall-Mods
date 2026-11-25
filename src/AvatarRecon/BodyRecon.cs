using System;
using System.Collections.Generic;
using Il2CppVertigo.Snowbreed;
using Il2CppVertigo.Snowbreed.Client;
using UnityEngine;

namespace AtfAvatarRecon
{
    /// <summary>
    /// Finds every PlayerBodyBehaviour as it appears and writes down how the game draws it:
    /// the object tree, the renderer, the skin, the skinning buffers and the bone poses.
    ///
    /// This class only reads. It installs no patches, changes no object, and sends nothing.
    /// The first few bodies get a full dump; later ones get one line each, so a hub full of
    /// other players costs a handful of lines rather than megabytes.
    /// </summary>
    public static class BodyRecon
    {
        private const float ScanInterval = 2f;
        private const float WaitForAnimationSeconds = 10f;
        private const float SecondSampleDelay = 3f;
        private const int MaxFullDumps = 4;

        private sealed class Tracked
        {
            public PlayerBodyBehaviour Body;
            public int Number;
            public float FirstSeen;
            public bool Dumped;
            public bool Full;
            public Vector3[] FirstSample;
            public float SecondSampleAt;
        }

        private static readonly Dictionary<int, Tracked> Seen = new Dictionary<int, Tracked>();
        private static readonly List<int> Dead = new List<int>();
        private static float _nextScan;
        private static int _numbered;
        private static int _fullDumps;
        private static int _lastCount = -1;

        // The body keeps an index per humanoid bone; these are the ones a retargeter needs.
        private static readonly (string Name, Func<PlayerBodyBehaviour, int> Index)[] NamedBones =
        {
            ("Hip", b => b.HipTransformIndex),
            ("Spine", b => b.SpineTransformIndex),
            ("Chest", b => b.ChestTransformIndex),
            ("UpperChest", b => b.UpperChestTransformIndex),
            ("Neck", b => b.NeckTransformIndex),
            ("Head", b => b.HeadTransformIndex),
            ("LeftEye", b => b.LeftEyeTransformIndex),
            ("RightEye", b => b.RightEyeTransformIndex),
            ("LeftShoulder", b => b.LeftShoulderTransformIndex),
            ("LeftUpperArm", b => b.LeftUpperArmTransformIndex),
            ("LeftElbow", b => b.LeftElbowTransformIndex),
            ("LeftHand", b => b.LeftHandTransformIndex),
            ("RightShoulder", b => b.RightShoulderTransformIndex),
            ("RightUpperArm", b => b.RightUpperArmTransformIndex),
            ("RightElbow", b => b.RightElbowTransformIndex),
            ("RightHand", b => b.RightHandTransformIndex),
            ("LeftUpperLeg", b => b.LeftUpperLegTransformIndex),
            ("LeftKnee", b => b.LeftKneeTransformIndex),
            ("LeftFoot", b => b.LeftFootTransformIndex),
            ("RightUpperLeg", b => b.RightUpperLegTransformIndex),
            ("RightKnee", b => b.RightKneeTransformIndex),
            ("RightFoot", b => b.RightFootTransformIndex),
            ("LeftUpperArmRoll", b => b.LeftUpperArmRollTransformIndex),
            ("LeftLowerArmRoll", b => b.LeftLowerArmRollTransformIndex),
            ("RightUpperArmRoll", b => b.RightUpperArmRollTransformIndex),
            ("RightLowerArmRoll", b => b.RightLowerArmRollTransformIndex),
            ("LeftUpperLegRoll", b => b.LeftUpperLegRollTransformIndex),
            ("LeftLowerLegRoll", b => b.LeftLowerLegRollTransformIndex),
            ("RightUpperLegRoll", b => b.RightUpperLegRollTransformIndex),
            ("RightLowerLegRoll", b => b.RightLowerLegRollTransformIndex),
        };

        public static void Tick(float now)
        {
            if (now >= _nextScan)
            {
                _nextScan = now + ScanInterval;
                Scan(now);
            }

            foreach (var pair in Seen)
            {
                var t = pair.Value;
                if (!Interop.Alive(t.Body)) continue;

                if (!t.Dumped)
                {
                    var ready = false;
                    try { ready = t.Body.IsAnimationInitialized; } catch { }
                    if (!ready && now - t.FirstSeen < WaitForAnimationSeconds) continue;

                    t.Dumped = true;
                    t.Full = _fullDumps < MaxFullDumps;
                    if (t.Full)
                    {
                        _fullDumps++;
                        ReconLog.Try($"player body #{t.Number} dump", () => FullDump(t, ready));
                        t.SecondSampleAt = now + SecondSampleDelay;
                    }
                    else
                    {
                        ReconLog.Try($"player body #{t.Number} line", () => Brief(t));
                    }
                }
                else if (t.Full && t.FirstSample != null && now >= t.SecondSampleAt)
                {
                    ReconLog.Try($"player body #{t.Number} second pose sample", () => SecondSample(t));
                    t.FirstSample = null;
                }
            }
        }

        private static void Scan(float now)
        {
            PlayerBodyBehaviour[] bodies;
            try { bodies = UnityEngine.Object.FindObjectsOfType<PlayerBodyBehaviour>(); }
            catch (Exception e) { ReconLog.Error("FindObjectsOfType<PlayerBodyBehaviour>", e); return; }

            var count = bodies == null ? 0 : bodies.Length;
            if (count != _lastCount)
            {
                ReconLog.Headline($"[{DateTime.Now:HH:mm:ss}] player bodies in the scene: {(_lastCount < 0 ? 0 : _lastCount)} -> {count}");
                _lastCount = count;
            }

            for (var i = 0; i < count; i++)
            {
                var body = bodies[i];
                if (!Interop.Alive(body)) continue;
                int id;
                try { id = body.GetInstanceID(); } catch { continue; }
                if (Seen.ContainsKey(id)) continue;
                Seen[id] = new Tracked { Body = body, Number = ++_numbered, FirstSeen = now };
            }

            Dead.Clear();
            foreach (var pair in Seen)
                if (!Interop.Alive(pair.Value.Body)) Dead.Add(pair.Key);
            for (var i = 0; i < Dead.Count; i++) Seen.Remove(Dead[i]);
        }

        private static void Brief(Tracked t)
        {
            var body = t.Body;
            var skin = body.CurrentSkin;
            ReconLog.Line($"- [{DateTime.Now:HH:mm:ss}] player body #{t.Number}: `{Interop.ScenePath(body.transform)}`, " +
                          $"skin {(Interop.Alive(skin) ? $"`{skin.name}` id {skin.SkinId}" : "null")}, " +
                          $"{DistanceToCamera(body.transform)}, parents: {ParentTypes(body.transform)}");
        }

        private static void FullDump(Tracked t, bool animationReady)
        {
            var body = t.Body;
            var tr = body.transform;

            ReconLog.Section($"Player body #{t.Number}");
            ReconLog.KeyValue("time", DateTime.Now.ToString("HH:mm:ss"));
            ReconLog.TryKeyValue("scene", () => body.gameObject.scene.name);
            ReconLog.TryKeyValue("path", () => Interop.ScenePath(tr));
            ReconLog.TryKeyValue("active / layer", () => $"{body.gameObject.activeInHierarchy} / {body.gameObject.layer} ({LayerMask.LayerToName(body.gameObject.layer)})");
            ReconLog.TryKeyValue("components", () => Dump.ComponentList(tr));
            ReconLog.TryKeyValue("world position / scale", () => $"{Interop.Vec(tr.position)} / {Interop.Vec(tr.lossyScale)}");
            ReconLog.TryKeyValue("camera", () => DistanceToCamera(tr));
            ReconLog.KeyValue("IsAnimationInitialized", animationReady);
            ReconLog.TryKeyValue("IsAnimationsLoaded", () => body.IsAnimationsLoaded);
            ReconLog.TryKeyValue("IsInRagdoll", () => body.IsInRagdoll);
            ReconLog.TryKeyValue("transformPresetName", () => body.transformPresetName);
            ReconLog.TryKeyValue("head tracker offset", () =>
                $"pivot {Interop.Vec(body.HeadVrTrackerPivotPosition)}, to head bone {Interop.Vec(body.HeadVrTrackingToHeadBoneLocalOffsetPosition)}");
            ReconLog.Line();
            ReconLog.Try("parents", () => Dump.Ancestors(tr));

            ReconLog.Line();
            ReconLog.Line("### Animator");
            ReconLog.Try("animator", () => AnimatorInfo(body.animator));

            ReconLog.Line();
            ReconLog.Line("### Generation data (the rig the body was built from)");
            ReconLog.Try("generation data", () => GenerationData(body));

            ReconLog.Line();
            ReconLog.Line("### Current skin");
            ReconLog.Try("skin", () => Skin(body.CurrentSkin));

            ReconLog.Line();
            ReconLog.Line("### Skinning buffers");
            ReconLog.Try("bindPosesBuffer", () => Buffer("bindPosesBuffer", body.bindPosesBuffer));
            ReconLog.Try("boneWeightsBuffer", () => Buffer("boneWeightsBuffer", body.boneWeightsBuffer));
            ReconLog.Try("boneMatricesBuffer", () => Buffer("boneMatricesBuffer", body.boneMatricesBuffer));
            ReconLog.TryKeyValue("transformBoneMatrices", () => body.transformBoneMatrices == null ? "null" : $"{body.transformBoneMatrices.Length} matrices");
            ReconLog.TryKeyValue("SkinnedMeshColliders", () => body.SkinnedMeshColliders == null ? "null" : body.SkinnedMeshColliders.Length.ToString());

            ReconLog.Line();
            ReconLog.Line("### Bone poses from PlayerBodyBehaviour.GetBonePosition");
            if (animationReady) ReconLog.Try("bone poses", () => t.FirstSample = BonePoses(body, true));
            else ReconLog.Line("_skipped: the animation was not initialized after 10 s_");

            Transform top = null;
            try { top = tr.root; } catch { }

            ReconLog.Line();
            ReconLog.Line($"### Every renderer under the top object `{Interop.Name(top)}`");
            ReconLog.Try("renderers", () => Dump.Renderers(top, 80));

            ReconLog.Line();
            ReconLog.Line("### SkinnedMeshRenderers under the top object");
            ReconLog.Try("skinned meshes", () => SkinnedMeshes(top));

            ReconLog.Line();
            ReconLog.Line("### Object tree of the body itself");
            ReconLog.Try("body tree", () => Dump.Tree(tr, 12, 400));

            if (Interop.Alive(top) && top.Pointer != tr.Pointer)
            {
                ReconLog.Line();
                ReconLog.Line($"### Object tree of the top object `{Interop.Name(top)}`");
                ReconLog.Try("top tree", () => Dump.Tree(top, 6, 500));
            }
        }

        private static void AnimatorInfo(Animator a)
        {
            if (!Interop.Alive(a)) { ReconLog.Line("_no Animator on the body_"); return; }
            ReconLog.TryKeyValue("path", () => Interop.ScenePath(a.transform));
            ReconLog.TryKeyValue("enabled", () => a.enabled);
            ReconLog.TryKeyValue("avatar", () => Interop.Alive(a.avatar) ? $"`{a.avatar.name}` isHuman={a.avatar.isHuman} isValid={a.avatar.isValid}" : "null");
            ReconLog.TryKeyValue("isHuman", () => a.isHuman);
            ReconLog.TryKeyValue("hasTransformHierarchy", () => a.hasTransformHierarchy);
            ReconLog.TryKeyValue("controller", () => Interop.Name(a.runtimeAnimatorController));
            ReconLog.TryKeyValue("hasBoundPlayables", () => a.hasBoundPlayables);
            ReconLog.TryKeyValue("updateMode / cullingMode", () => $"{a.updateMode} / {a.cullingMode}");
            ReconLog.TryKeyValue("applyRootMotion", () => a.applyRootMotion);

            bool human;
            try { human = a.isHuman; } catch { return; }
            if (!human) return;
            ReconLog.Line();
            ReconLog.Line("Humanoid bone Transforms from Animator.GetBoneTransform:");
            ReconLog.Line("```");
            var bones = new[]
            {
                HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest,
                HumanBodyBones.Neck, HumanBodyBones.Head, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm,
                HumanBodyBones.LeftHand, HumanBodyBones.RightHand, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftFoot,
                HumanBodyBones.LeftIndexProximal, HumanBodyBones.Jaw,
            };
            foreach (var b in bones)
            {
                try
                {
                    var bt = a.GetBoneTransform(b);
                    ReconLog.Line($"{b,-18} {(Interop.Alive(bt) ? Interop.ScenePath(bt) : "<none>")}");
                }
                catch (Exception e) { ReconLog.Line($"{b,-18} <{e.GetType().Name}>"); }
            }
            ReconLog.Line("```");
        }

        private static void GenerationData(PlayerBodyBehaviour body)
        {
            var gen = body.GenerationDataBehaviour;
            if (!Interop.Alive(gen)) { ReconLog.Line("_null_"); return; }

            ReconLog.TryKeyValue("path", () => Interop.ScenePath(gen.transform));
            ReconLog.TryKeyValue("RigId", () => gen.RigId);
            ReconLog.TryKeyValue("RigBoneState entries", () => gen.RigBoneState == null ? "null" : gen.RigBoneState.Length.ToString());
            ReconLog.TryKeyValue("RagdollRoot", () => Interop.Alive(gen.RagdollRoot) ? Interop.ScenePath(gen.RagdollRoot.transform) : "null");
            ReconLog.TryKeyValue("PhysicsBones", () => gen.PhysicsBones == null ? "null" : gen.PhysicsBones.Length.ToString());
            ReconLog.TryKeyValue("ColliderData", () => gen.ColliderData == null ? "null" : gen.ColliderData.Length.ToString());

            ReconLog.Try("MeshRenderer", () =>
            {
                var mr = gen.MeshRenderer;
                if (!Interop.Alive(mr)) { ReconLog.KeyValue("MeshRenderer", "null"); return; }
                ReconLog.KeyValue("MeshRenderer", $"`{Interop.ScenePath(mr.transform)}` enabled={mr.enabled} layer={mr.gameObject.layer} " +
                                                  $"shadows={mr.shadowCastingMode} receiveShadows={mr.receiveShadows}");
                ReconLog.TryKeyValue("MeshRenderer bounds", () => $"center {Interop.Vec(mr.bounds.center)} size {Interop.Vec(mr.bounds.size)}");
                ReconLog.TryKeyValue("MeshRenderer has a property block", () => mr.HasPropertyBlock());
                ReconLog.Try("MeshRenderer materials", () => Dump.Materials("Materials on the MeshRenderer", mr.sharedMaterials));
            });

            ReconLog.Try("MeshFilter", () =>
            {
                var mf = gen.MeshFilter;
                if (!Interop.Alive(mf)) { ReconLog.KeyValue("MeshFilter", "null"); return; }
                Dump.MeshInfo("MeshFilter.sharedMesh", mf.sharedMesh);
            });

            ReconLog.Try("bone names", () =>
            {
                var names = gen.BoneNames;
                if (names == null) { ReconLog.KeyValue("BoneNames", "null"); return; }
                var states = gen.RigBoneState;
                ReconLog.Line();
                ReconLog.Line($"BoneNames ({names.Length}), with the rig's rest pose where it is stored:");
                ReconLog.Line("```");
                for (var i = 0; i < names.Length; i++)
                {
                    var rest = "";
                    if (states != null && i < states.Length)
                    {
                        var s = states[i];
                        rest = $"  local {Interop.Vec(s.localPosition)} world {Interop.Vec(s.worldPosition)}";
                    }
                    ReconLog.Line($"{i,4}  {names[i]}{rest}");
                }
                ReconLog.Line("```");
            });
        }

        private static void Skin(PlayerBodySkinScriptableObject skin)
        {
            if (!Interop.Alive(skin)) { ReconLog.Line("_null_"); return; }
            ReconLog.TryKeyValue("name", () => skin.name);
            ReconLog.TryKeyValue("SkinId / CompatibleRigId", () => $"{skin.SkinId} / {skin.CompatibleRigId}");
            ReconLog.Try("CombinedMesh", () => Dump.MeshInfo("CombinedMesh", skin.CombinedMesh));
            ReconLog.TryKeyValue("CombinedBoneWeights", () => skin.CombinedBoneWeights == null ? "null" : skin.CombinedBoneWeights.Length.ToString());
            ReconLog.TryKeyValue("CombinedBindPoses", () => skin.CombinedBindPoses == null ? "null" : skin.CombinedBindPoses.Length.ToString());
            ReconLog.Try("CombinedMaterials", () => Dump.Materials("CombinedMaterials", skin.CombinedMaterials));
        }

        private static void Buffer(string name, ComputeBuffer buffer)
        {
            if (buffer == null) { ReconLog.KeyValue(name, "null"); return; }
            ReconLog.KeyValue(name, $"{buffer.count} elements of {buffer.stride} bytes, valid={buffer.IsValid()}");
        }

        /// <summary>
        /// Reads the world pose of every named bone. Returns the positions so a later sample
        /// can show whether they move, which is what tells us these are live poses.
        /// </summary>
        private static Vector3[] BonePoses(PlayerBodyBehaviour body, bool print)
        {
            var result = new Vector3[NamedBones.Length];
            var tr = body.transform;
            if (print)
            {
                ReconLog.Line("World position, position relative to the body object, world rotation (euler):");
                ReconLog.Line("```");
            }
            for (var i = 0; i < NamedBones.Length; i++)
            {
                var index = -1;
                try
                {
                    index = NamedBones[i].Index(body);
                    if (index < 0)
                    {
                        if (print) ReconLog.Line($"{NamedBones[i].Name,-18} index {index}");
                        continue;
                    }
                    body.GetBonePosition(index, out var pos, out var rot);
                    result[i] = pos;
                    if (print)
                        ReconLog.Line($"{NamedBones[i].Name,-18} index {index,3}  world {Interop.Vec(pos)}  body-local {Interop.Vec(tr.InverseTransformPoint(pos))}  rot {Interop.Vec(rot.eulerAngles)}");
                }
                catch (Exception e)
                {
                    if (print) ReconLog.Line($"{NamedBones[i].Name,-18} index {index}  <{e.GetType().Name}: {e.Message}>");
                }
            }
            if (print) ReconLog.Line("```");
            return result;
        }

        private static void SecondSample(Tracked t)
        {
            var second = BonePoses(t.Body, false);
            var moved = 0;
            var largest = 0f;
            var largestName = "";
            for (var i = 0; i < second.Length; i++)
            {
                var d = (second[i] - t.FirstSample[i]).magnitude;
                if (d > 0.001f) moved++;
                if (d > largest) { largest = d; largestName = NamedBones[i].Name; }
            }
            ReconLog.Line();
            ReconLog.Line($"- [{DateTime.Now:HH:mm:ss}] player body #{t.Number}, bone poses {SecondSampleDelay:0} s later: " +
                          $"{moved} of {second.Length} named bones moved more than 1 mm; the largest move was {largest:0.###} m ({largestName}).");
        }

        private static void SkinnedMeshes(Transform top)
        {
            if (!Interop.Alive(top)) { ReconLog.Line("_(no top object)_"); return; }
            var smrs = top.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (smrs == null || smrs.Length == 0) { ReconLog.Line("_(none)_"); return; }
            for (var i = 0; i < smrs.Length && i < 12; i++)
            {
                var smr = smrs[i];
                if (!Interop.Alive(smr)) continue;
                ReconLog.Line();
                ReconLog.Line($"#### `{Interop.ScenePath(smr.transform)}`");
                ReconLog.TryKeyValue("enabled / layer", () => $"{smr.enabled} / {smr.gameObject.layer}");
                ReconLog.TryKeyValue("rootBone", () => Interop.ScenePath(smr.rootBone));
                ReconLog.TryKeyValue("bones", () => smr.bones == null ? "null" : smr.bones.Length.ToString());
                ReconLog.Try("mesh", () => Dump.MeshInfo("sharedMesh", smr.sharedMesh));
                ReconLog.Try("materials", () => Dump.Materials("Materials", smr.sharedMaterials));
            }
        }

        private static string DistanceToCamera(Transform t)
        {
            var cam = Camera.main;
            if (!Interop.Alive(cam)) return "no main camera";
            var d = (cam.transform.position - t.position).magnitude;
            return $"{d:0.##} m from the main camera `{Interop.Name(cam)}`";
        }

        /// <summary>Class names on the parents, as a one-line hint of local vs remote.</summary>
        private static string ParentTypes(Transform t)
        {
            var parts = new List<string>();
            var p = t.parent;
            var guard = 0;
            while (Interop.Alive(p) && guard++ < 6)
            {
                parts.Add($"{p.name} {Dump.ComponentList(p)}");
                p = p.parent;
            }
            return parts.Count == 0 ? "none" : string.Join(" < ", parts);
        }

        /// <summary>
        /// Bodies that exist but are switched off, which FindObjectsOfType skips. The local
        /// player has no active body in first person, so theirs should show up here.
        /// </summary>
        public static void InactiveCensus()
        {
            PlayerBodyBehaviour[] all;
            try { all = Resources.FindObjectsOfTypeAll<PlayerBodyBehaviour>(); }
            catch (Exception e) { ReconLog.Error("FindObjectsOfTypeAll<PlayerBodyBehaviour>", e); return; }
            if (all == null) return;

            ReconLog.Section("Every PlayerBodyBehaviour, active or not");
            var dumped = 0;
            for (var i = 0; i < all.Length; i++)
            {
                var body = all[i];
                if (!Interop.Alive(body)) continue;
                try
                {
                    var go = body.gameObject;
                    var scene = go.scene.name;
                    var where = string.IsNullOrEmpty(scene) ? "not in a scene (prefab or pooled asset)" : $"scene {scene}";
                    var skin = body.CurrentSkin;
                    var mr = body.GetComponent<MeshRenderer>();
                    ReconLog.Line($"- `{Interop.ScenePath(body.transform)}`: {where}, activeSelf={go.activeSelf} activeInHierarchy={go.activeInHierarchy}, " +
                                  $"behaviour enabled={body.enabled}, renderer enabled={(Interop.Alive(mr) ? mr.enabled.ToString() : "none")}, " +
                                  $"layer {go.layer} ({LayerMask.LayerToName(go.layer)}), skin {(Interop.Alive(skin) ? skin.name : "null")}, " +
                                  $"animation initialized={body.IsAnimationInitialized}, {DistanceToCamera(body.transform)}");

                    if (go.activeInHierarchy || string.IsNullOrEmpty(scene) || dumped >= 2) continue;
                    dumped++;
                    ReconLog.Line();
                    ReconLog.Line($"#### Inactive body `{Interop.Name(go)}` in detail");
                    ReconLog.TryKeyValue("components", () => Dump.ComponentList(body.transform));
                    ReconLog.TryKeyValue("world position / scale", () => $"{Interop.Vec(body.transform.position)} / {Interop.Vec(body.transform.lossyScale)}");
                    ReconLog.Try("parents", () => Dump.Ancestors(body.transform));
                    ReconLog.Try("renderers", () => Dump.Renderers(body.transform, 10));
                    ReconLog.Try("tree", () => Dump.Tree(body.transform, 4, 60));
                    ReconLog.Line();
                }
                catch (Exception e) { ReconLog.Line($"- <body {i} unavailable: {e.GetType().Name}: {e.Message}>"); }
            }
        }

        public static void Reset()
        {
            // A new scene: bodies that survive it keep their numbers because the dictionary
            // is keyed by instance id; only the count line is forced to print again.
            _lastCount = -1;
            _nextScan = 0f;
        }
    }
}
