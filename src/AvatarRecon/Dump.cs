using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace AtfAvatarRecon
{
    /// <summary>
    /// Printers for GameObject trees, renderers, meshes and materials. Everything here only
    /// reads. It uses sharedMesh and sharedMaterials throughout, because Renderer.materials and
    /// MeshFilter.mesh make private copies and would change the object being looked at.
    /// </summary>
    public static class Dump
    {
        public static void Tree(Transform root, int maxDepth, int maxLines)
        {
            if (!Interop.Alive(root)) { ReconLog.Line("_(null root)_"); return; }
            var budget = maxLines;
            ReconLog.Line("```");
            Walk(root, 0, maxDepth, ref budget);
            if (budget <= 0) ReconLog.Line($"… stopped after {maxLines} lines");
            ReconLog.Line("```");
        }

        private static void Walk(Transform t, int depth, int maxDepth, ref int budget)
        {
            if (!Interop.Alive(t) || budget <= 0) return;
            budget--;

            var indent = new string(' ', depth * 2);
            var flags = new StringBuilder();
            try
            {
                if (!t.gameObject.activeSelf) flags.Append(" [inactive]");
                if (t.gameObject.layer != 0) flags.Append($" [layer {t.gameObject.layer}]");
            }
            catch { /* keep walking */ }

            ReconLog.Line($"{indent}{SafeName(t)}{flags}  {ComponentList(t)}");

            int children;
            try { children = t.childCount; } catch { return; }
            if (children == 0) return;

            if (depth >= maxDepth)
            {
                ReconLog.Line($"{indent}  … {children} children (depth limit)");
                return;
            }

            for (var i = 0; i < children && budget > 0; i++)
            {
                try { Walk(t.GetChild(i), depth + 1, maxDepth, ref budget); }
                catch (Exception e) { ReconLog.Line($"{indent}  <child {i} unavailable: {e.GetType().Name}>"); }
            }
        }

        private static string SafeName(Transform t)
        {
            try { return t.name; } catch { return "<unnamed>"; }
        }

        public static string ComponentList(Transform t)
        {
            try
            {
                var comps = t.GetComponents<Component>();
                if (comps == null || comps.Length == 0) return "";
                var names = new List<string>(comps.Length);
                for (var i = 0; i < comps.Length; i++)
                {
                    var c = comps[i];
                    names.Add(!Interop.Alive(c) ? "<missing script>" : TypeName(c));
                }
                return "<" + string.Join(", ", names) + ">";
            }
            catch (Exception e) { return $"<components unavailable: {e.GetType().Name}>"; }
        }

        /// <summary>
        /// GetComponents&lt;Component&gt; returns proxies typed as Component, so the real class
        /// name has to come from the Il2Cpp object itself.
        /// </summary>
        public static string TypeName(Il2CppSystem.Object o)
        {
            if (o == null) return "null";
            try
            {
                var t = o.GetIl2CppType();
                return t.FullName ?? t.Name;
            }
            catch
            {
                var n = o.GetType().FullName ?? o.GetType().Name;
                return n.StartsWith("Il2Cpp", StringComparison.Ordinal) ? n.Substring(6).TrimStart('.') : n;
            }
        }

        /// <summary>The chain of parents above a transform, each with its components.</summary>
        public static void Ancestors(Transform t)
        {
            ReconLog.Line("Parents, nearest first:");
            ReconLog.Line("```");
            var guard = 0;
            Transform p = null;
            try { p = t.parent; } catch { }
            if (!Interop.Alive(p)) ReconLog.Line("(none: this is a scene root)");
            while (Interop.Alive(p) && guard++ < 32)
            {
                var layer = "";
                try { layer = $" [layer {p.gameObject.layer}]"; } catch { }
                ReconLog.Line($"{SafeName(p)}{layer}  {ComponentList(p)}");
                try { p = p.parent; } catch { break; }
            }
            ReconLog.Line("```");
        }

        /// <summary>One line per renderer under a root, of any renderer type.</summary>
        public static void Renderers(Transform root, int max)
        {
            Renderer[] rs;
            try { rs = root.GetComponentsInChildren<Renderer>(true); }
            catch (Exception e) { ReconLog.Error("GetComponentsInChildren<Renderer>", e); return; }
            if (rs == null || rs.Length == 0) { ReconLog.Line("_(no renderers)_"); return; }

            ReconLog.Line($"{rs.Length} renderer(s):");
            ReconLog.Line("```");
            for (var i = 0; i < rs.Length && i < max; i++)
            {
                var r = rs[i];
                if (!Interop.Alive(r)) continue;
                try
                {
                    var shaders = new List<string>();
                    var mats = r.sharedMaterials;
                    if (mats != null)
                        for (var m = 0; m < mats.Length; m++)
                            shaders.Add(Interop.Alive(mats[m]) && Interop.Alive(mats[m].shader) ? mats[m].shader.name : "<none>");
                    ReconLog.Line($"{TypeName(r)}  {Interop.ScenePath(r.transform)}  enabled={r.enabled} active={r.gameObject.activeInHierarchy} " +
                                  $"layer={r.gameObject.layer} shadows={r.shadowCastingMode}  shaders: {string.Join(" | ", shaders)}");
                }
                catch (Exception e) { ReconLog.Line($"<renderer {i} unavailable: {e.GetType().Name}>"); }
            }
            if (rs.Length > max) ReconLog.Line($"… {rs.Length - max} more");
            ReconLog.Line("```");
        }

        public static void MeshInfo(string label, Mesh mesh)
        {
            if (!Interop.Alive(mesh)) { ReconLog.KeyValue(label, "null"); return; }
            ReconLog.TryKeyValue(label, () =>
                $"`{Interop.Name(mesh)}`: {mesh.vertexCount} verts, {mesh.subMeshCount} submesh(es), " +
                $"{mesh.blendShapeCount} blend shape(s), readable={mesh.isReadable}, " +
                $"bounds center {Interop.Vec(mesh.bounds.center)} size {Interop.Vec(mesh.bounds.size)}");
            ReconLog.TryKeyValue($"{label} bind poses on the Mesh", () => mesh.bindposes == null ? "null" : mesh.bindposes.Length.ToString());

            ReconLog.Try($"{label} blend shapes", () =>
            {
                var count = mesh.blendShapeCount;
                if (count == 0) return;
                ReconLog.Line("```");
                for (var i = 0; i < count && i < 80; i++) ReconLog.Line($"{i,4}  {mesh.GetBlendShapeName(i)}");
                ReconLog.Line("```");
            });
        }

        /// <summary>Shader, keywords and every shader property with its current value.</summary>
        public static void Materials(string label, Material[] mats)
        {
            if (mats == null || mats.Length == 0) { ReconLog.KeyValue(label, "none"); return; }
            ReconLog.Line();
            ReconLog.Line($"{label}:");
            for (var i = 0; i < mats.Length; i++)
            {
                var m = mats[i];
                if (!Interop.Alive(m)) { ReconLog.Line($"- [{i}] <null>"); continue; }
                try { MaterialInfo(i, m); }
                catch (Exception e) { ReconLog.Line($"- [{i}] <unavailable: {e.GetType().Name}: {e.Message}>"); }
            }
        }

        private static void MaterialInfo(int index, Material m)
        {
            var shader = m.shader;
            var shaderName = Interop.Alive(shader) ? shader.name : "<null shader>";
            ReconLog.Line($"- [{index}] `{Interop.Name(m)}`, shader `{shaderName}`, renderQueue {m.renderQueue}, " +
                          $"instancing {m.enableInstancing}, passes {m.passCount}");
            try
            {
                var kw = m.shaderKeywords;
                if (kw != null && kw.Length > 0) ReconLog.Line($"  - keywords: {string.Join(" ", kw)}");
            }
            catch { }

            if (!Interop.Alive(shader)) return;
            int count;
            try { count = shader.GetPropertyCount(); }
            catch (Exception e) { ReconLog.Line($"  - properties unavailable: {e.GetType().Name}"); return; }

            ReconLog.Line("  ```");
            for (var p = 0; p < count && p < 120; p++)
            {
                try
                {
                    var name = shader.GetPropertyName(p);
                    var type = shader.GetPropertyType(p);
                    ReconLog.Line($"  {type,-8} {name} = {PropertyValue(m, name, type)}");
                }
                catch (Exception e) { ReconLog.Line($"  <property {p} unavailable: {e.GetType().Name}>"); }
            }
            ReconLog.Line("  ```");
        }

        private static string PropertyValue(Material m, string name, UnityEngine.Rendering.ShaderPropertyType type)
        {
            try
            {
                switch (type)
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Color:
                        var c = m.GetColor(name);
                        return $"({c.r:0.###}, {c.g:0.###}, {c.b:0.###}, {c.a:0.###})";
                    case UnityEngine.Rendering.ShaderPropertyType.Vector:
                        var v = m.GetVector(name);
                        return $"({v.x:0.###}, {v.y:0.###}, {v.z:0.###}, {v.w:0.###})";
                    case UnityEngine.Rendering.ShaderPropertyType.Float:
                    case UnityEngine.Rendering.ShaderPropertyType.Range:
                        return m.GetFloat(name).ToString("0.####");
                    case UnityEngine.Rendering.ShaderPropertyType.Texture:
                        var t = m.GetTexture(name);
                        return Interop.Alive(t) ? $"`{t.name}` {t.width}x{t.height} ({TypeName(t)})" : "none";
                    default:
                        return "?";
                }
            }
            catch (Exception e) { return $"<{e.GetType().Name}>"; }
        }
    }
}
