using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using AtfAvatarProbe;
using NeutralAvatar;
using UnityEngine;
using UnityEngine.Rendering;

namespace CustomAvatars
{
    /// <summary>
    /// UserData/CustomAvatars/materials.txt: which game shader each avatar material gets and
    /// what goes into which of its properties. Re-read when its timestamp changes; the materials
    /// are then rebuilt without reloading the avatar.
    /// </summary>
    public static class MaterialTable
    {
        public sealed class Section
        {
            public string Title;
            public readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.Ordinal);
            public string Get(string key) => Values.TryGetValue(key, out var v) ? v : null;
        }

        public static Section Defaults { get; private set; } = new Section { Title = "defaults" };
        public static readonly Dictionary<string, Section> Shaders = new Dictionary<string, Section>(StringComparer.Ordinal);
        public static readonly Dictionary<string, Section> Materials = new Dictionary<string, Section>(StringComparer.Ordinal);

        public static string FilePath => Path.Combine(ModLog.OutputDir, "materials.txt");
        private static DateTime _stamp = DateTime.MinValue;
        private static float _nextPoll;

        private const string DefaultFile =
@"# CustomAvatars material table. Saved changes apply within two seconds: the avatar's
# materials are rebuilt with the new values, the avatar itself is not reloaded.
#
# Sections:
#   [defaults]                      the game shader for each alpha mode, and the fallback
#   [shader <game shader name>]     which property of that shader gets what
#   [material <avatar material>]    overrides for one avatar material (names are in the log)
#
# In [shader] and [material] sections:
#   base, cutoff, onnr, emission, emission_color, normal, cull = a property name, auto or none.
#     auto looks the property up in the shader's own property list.
#   A key that starts with _ sets that property directly: a number for a float, or
#     r, g, b, a for a colour or vector (colours as you would pick them, sRGB).
# In [material] sections also:
#   shader = <game shader name>, alpha = opaque | cutout | blend | hide, cutoff = <number>, queue = <number>

[defaults]
opaque = Vertigo/Character/Skin
cutout = Vertigo/Character/Skin
# Blended (see-through) materials: auto, cutout, hide, or the name of a game shader that blends.
blend = auto
# Used when the shader chosen above is not loaded.
fallback = Vertigo/SimpleLit/Albedo

[shader Vertigo/Character/Skin]
base = _MainTex
cutoff = _AlphaCutoff
onnr = _ONNR
emission = auto
emission_color = auto

[shader Vertigo/SimpleLit/Albedo]
base = _Albedo
cutoff = _AlphaCutoff
emission = _Emission
emission_color = _EmissionColor

# [material Body]
# shader = Vertigo/SimpleLit/Albedo
# alpha = cutout
# cutoff = 0.4
";

        /// <summary>Returns true when the table changed.</summary>
        public static bool Poll(float now, bool force = false)
        {
            if (!force && now < _nextPoll) return false;
            _nextPoll = now + 2f;
            try
            {
                if (!File.Exists(FilePath))
                {
                    Directory.CreateDirectory(ModLog.OutputDir);
                    File.WriteAllText(FilePath, DefaultFile, Encoding.UTF8);
                    ModLog.Line($"- {ModLog.Stamp} wrote the default material table `{FilePath}`");
                }
                var stamp = File.GetLastWriteTimeUtc(FilePath);
                if (stamp == _stamp) return false;
                _stamp = stamp;
                Parse(File.ReadAllLines(FilePath));
                return true;
            }
            catch (Exception e) { ModLog.Fail("reading materials.txt", e); return false; }
        }

        private static void Parse(string[] lines)
        {
            Defaults = new Section { Title = "defaults" };
            Shaders.Clear();
            Materials.Clear();
            var problems = new List<string>();
            Section current = null;
            for (var n = 0; n < lines.Length; n++)
            {
                var line = lines[n].Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    var title = line.Substring(1, line.Length - 2).Trim();
                    if (title == "defaults") current = Defaults;
                    else if (title.StartsWith("shader ", StringComparison.Ordinal)) current = Get(Shaders, title.Substring(7).Trim(), title);
                    else if (title.StartsWith("material ", StringComparison.Ordinal)) current = Get(Materials, title.Substring(9).Trim(), title);
                    else { problems.Add($"line {n + 1}: unknown section `[{title}]`"); current = null; }
                    continue;
                }
                var eq = line.IndexOf('=');
                if (eq <= 0) { problems.Add($"line {n + 1} has no `=`: `{line}`"); continue; }
                if (current == null) { problems.Add($"line {n + 1} is outside a known section"); continue; }
                current.Values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            ModLog.Headline($"{ModLog.Stamp} material table loaded from materials.txt: defaults {Describe(Defaults)}; {Shaders.Count} shader sections, {Materials.Count} material sections");
            foreach (var p in problems) ModLog.Line($"  - materials.txt problem: {p}");
        }

        private static Section Get(Dictionary<string, Section> d, string name, string title)
        {
            if (!d.TryGetValue(name, out var s)) d[name] = s = new Section { Title = title };
            return s;
        }

        public static string Describe(Section s)
        {
            var sb = new StringBuilder();
            foreach (var kv in s.Values) { if (sb.Length > 0) sb.Append(", "); sb.Append(kv.Key).Append(" = ").Append(kv.Value); }
            return sb.Length == 0 ? "(empty)" : sb.ToString();
        }
    }

    /// <summary>
    /// Makes a game material for one avatar material from its normalized description and the
    /// material table, sets every property of the chosen shader explicitly, and logs the result.
    /// </summary>
    public static class MaterialBinder
    {
        private static readonly string[] BaseNames = { "_MainTex", "_Albedo", "_BaseMap", "_AlbedoMap", "_BaseColorMap" };
        private static readonly string[] CutoffNames = { "_AlphaCutoff", "_Cutoff" };
        private static readonly string[] EmissionNames = { "_Emission", "_EmissionMap" };
        private static readonly string[] EmissionColorNames = { "_EmissionColor" };
        private static readonly string[] NormalNames = { "_BumpMap", "_NormalMap" };
        private static readonly string[] CullNames = { "_Cull", "_CullMode" };
        private static readonly string[] OnnrNames = { "_ONNR" };

        /// <summary>
        /// The game's alpha-blending shaders for <c>blend = auto</c>, best first. Both are in
        /// resources.assets, not in one level's file. Their blend state is SrcAlpha OneMinusSrcAlpha
        /// with ZWrite off, and the alpha is the base texture's times the vertex colour's. The
        /// shaders for opaque materials have a fixed opaque blend state, so no property or render
        /// queue makes them blend.
        /// </summary>
        private static readonly string[] BlendShaders =
        {
            "Vertigo/FX/Particle/Particle Lit AlphaBlend",
            "Vertigo/FX/Particle/Particle Unlit AlphaBlend",
        };

        /// <summary>The blend default up to 0.9.3. It is still in the materials.txt of every older install and means auto.</summary>
        private const string OldBlendDefault = "Vertigo/Character/Skin";

        /// <summary>A shader with a render queue from here on is drawn after the opaque ones and blends.</summary>
        private const int TransparentQueue = 2900;

        /// <summary>
        /// The passes URP draws, by LightMode tag. A hidden material has them switched off. A high
        /// cutoff would not hide it: the game's Skin and SimpleLit shaders have _AlphaCutoff but
        /// never discard a pixel.
        /// </summary>
        private static readonly string[] DrawnPasses = { "UniversalForward", "UniversalForwardOnly", "SRPDefaultUnlit", "DepthOnly", "DepthNormals", "ShadowCaster" };

        private static readonly Dictionary<string, Shader> ShaderCache = new Dictionary<string, Shader>(StringComparer.Ordinal);
        public static readonly List<string> StatusLines = new List<string>();

        private static Texture2D _onnr;
        private static string _onnrKey;
        public static string OnnrText { get; private set; } = "not made yet";

        private struct Prop
        {
            public string Name;
            public ShaderPropertyType Type;
            public int Index;
        }

        public static void ClearStatus() => StatusLines.Clear();

        public static Material Bind(MaterialData md, AvatarAssets assets)
        {
            var log = new List<string>();
            Material mat = null;
            try
            {
                mat = BindInner(md, assets, log);
            }
            catch (Exception e)
            {
                ModLog.Fail($"binding material `{md.Name}`", e);
                log.Add($"FAILED: {e.GetType().Name}: {e.Message}");
                if (Interop.Alive(mat)) { try { UnityEngine.Object.Destroy(mat); } catch { } }
                mat = null;
            }
            foreach (var l in log) ModLog.Line(l);
            return mat;
        }

        private static Material BindInner(MaterialData md, AvatarAssets assets, List<string> log)
        {
            var n = md.Normalized;
            MaterialTable.Materials.TryGetValue(md.Name, out var matSec);

            // Alpha mode.
            var alpha = n.Alpha;
            var alphaNote = $"{n.Alpha} in the source";
            var hide = false;
            var alphaSetting = matSec?.Get("alpha");
            if (alphaSetting != null)
            {
                if (alphaSetting.Equals("opaque", StringComparison.OrdinalIgnoreCase)) alpha = AlphaMode.Opaque;
                else if (alphaSetting.Equals("cutout", StringComparison.OrdinalIgnoreCase)) alpha = AlphaMode.Cutout;
                else if (alphaSetting.Equals("blend", StringComparison.OrdinalIgnoreCase)) alpha = AlphaMode.Blend;
                else if (alphaSetting.Equals("hide", StringComparison.OrdinalIgnoreCase)) hide = true;
                alphaNote += $", {(hide ? "hidden" : alpha.ToString())} by materials.txt";
            }

            // Shader.
            string why;
            var shaderName = matSec?.Get("shader");
            if (shaderName != null) why = $"[material {md.Name}] in materials.txt";
            else if (alpha == AlphaMode.Blend && !hide) shaderName = BlendShader(n, ref alpha, ref hide, ref alphaNote, out why);
            else shaderName = DefaultShader(alpha, out why);
            if (hide) alpha = AlphaMode.Cutout;
            var shader = FindShader(shaderName);
            if (shader == null)
            {
                var fallback = MaterialTable.Defaults.Get("fallback") ?? "Vertigo/SimpleLit/Albedo";
                why += $"; `{shaderName}` is not loaded, so the fallback `{fallback}`";
                shaderName = fallback;
                shader = FindShader(fallback);
            }
            if (shader == null)
            {
                var line = $"- material `{md.Name}` (source `{md.Shader}`): NO SHADER, neither `{shaderName}` nor the fallback is loaded; its submeshes are not drawn";
                log.Add(line);
                StatusLines.Add(line.Substring(2));
                return null;
            }
            if (shaderName.StartsWith("Universal Render Pipeline/Lit", StringComparison.Ordinal))
                why += "; note: AtfAvatarProbe saw this shader draw error pink in this game";

            var mat = new Material(shader) { name = $"CustomAvatars {md.Name}" };
            mat.hideFlags = HideFlags.DontUnloadUnusedAsset;
            MaterialTable.Shaders.TryGetValue(shader.name, out var shaderSec);
            // A new material has its shader's own queue, which tells whether the shader blends.
            if (alpha == AlphaMode.Blend && mat.renderQueue < TransparentQueue)
            {
                alpha = AlphaMode.Cutout;
                alphaNote += $", drawn as Cutout because `{shader.name}` does not blend (queue {mat.renderQueue})";
            }

            var props = new List<Prop>();
            var count = shader.GetPropertyCount();
            for (var i = 0; i < count; i++) props.Add(new Prop { Name = shader.GetPropertyName(i), Type = shader.GetPropertyType(i), Index = i });

            string Role(string key, string[] names, bool texture)
            {
                var v = matSec?.Get(key) ?? shaderSec?.Get(key) ?? "auto";
                if (v.Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
                if (!v.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var p in props) if (p.Name == v) return v;
                    log.Add($"  - materials.txt names `{v}` for {key}, but `{shader.name}` has no such property");
                    return null;
                }
                foreach (var name in names)
                    foreach (var p in props)
                        if (p.Name == name && (p.Type == ShaderPropertyType.Texture) == texture) return name;
                return null;
            }

            var baseProp = Role("base", BaseNames, true);
            var cutoffProp = Role("cutoff", CutoffNames, false);
            var onnrProp = Role("onnr", OnnrNames, true);
            var emissionProp = Role("emission", EmissionNames, true);
            var emissionColorProp = Role("emission_color", EmissionColorNames, false);
            var normalProp = Role("normal", NormalNames, true);
            var cullProp = Role("cull", CullNames, false);

            var notes = new List<string>();
            var cutoff = alpha == AlphaMode.Cutout ? n.Cutoff : 0f;
            if (matSec?.Get("cutoff") is string cs && float.TryParse(cs, NumberStyles.Float, CultureInfo.InvariantCulture, out var cv)) cutoff = cv;
            var baseTex = n.BaseTexture >= 0 ? assets.Textures[n.BaseTexture] : null;
            var emissionTex = n.EmissionTexture >= 0 ? assets.Textures[n.EmissionTexture] : null;
            var normalTex = n.NormalTexture >= 0 ? assets.Textures[n.NormalTexture] : null;

            foreach (var p in props)
            {
                var overrideValue = matSec?.Get(p.Name) ?? shaderSec?.Get(p.Name);
                switch (p.Type)
                {
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range:
                    {
                        var value = Default(shader, p.Index);
                        if (p.Name == cutoffProp) value = cutoff;
                        if (p.Name == cullProp) value = (float)(int)n.Cull;
                        if (overrideValue != null && float.TryParse(overrideValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var ov)) value = ov;
                        mat.SetFloat(p.Name, value);
                        break;
                    }
                    case ShaderPropertyType.Int:
                    {
                        var value = Default(shader, p.Index);
                        if (overrideValue != null && float.TryParse(overrideValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var ov)) value = ov;
                        mat.SetFloat(p.Name, value);
                        break;
                    }
                    case ShaderPropertyType.Color:
                    case ShaderPropertyType.Vector:
                    {
                        var value = DefaultVector(shader, p.Index);
                        if (p.Name == emissionColorProp)
                        {
                            // Emission colour only with an emission texture: on a shader whose
                            // emission is a plain colour it would light the whole mesh.
                            var ec = n.EmissionColor;
                            var on = emissionTex != null && emissionProp != null && (ec[0] > 0f || ec[1] > 0f || ec[2] > 0f);
                            var linear = on ? new Color(ec[0], ec[1], ec[2], 1f) : Color.black;
                            var c = linear.gamma;
                            value = new Vector4(c.r, c.g, c.b, 1f);
                        }
                        if (overrideValue != null && TryVector(overrideValue, out var ov)) value = ov;
                        if (p.Type == ShaderPropertyType.Color) mat.SetColor(p.Name, new Color(value.x, value.y, value.z, value.w));
                        else mat.SetVector(p.Name, value);
                        break;
                    }
                    case ShaderPropertyType.Texture:
                        if (p.Name == baseProp && baseTex != null)
                        {
                            mat.SetTexture(p.Name, baseTex);
                            var so = n.BaseScaleOffset;
                            mat.SetTextureScale(p.Name, new Vector2(so[0], so[1]));
                            mat.SetTextureOffset(p.Name, new Vector2(so[2], so[3]));
                        }
                        else if (p.Name == onnrProp) mat.SetTexture(p.Name, Onnr());
                        else if (p.Name == emissionProp && emissionTex != null) mat.SetTexture(p.Name, emissionTex);
                        else if (p.Name == normalProp && normalTex != null) mat.SetTexture(p.Name, normalTex);
                        break;
                }
            }

            var queue = alpha == AlphaMode.Cutout ? 2450 : -1;
            if (matSec?.Get("queue") is string qs && int.TryParse(qs, NumberStyles.Integer, CultureInfo.InvariantCulture, out var qv)) queue = qv;
            mat.renderQueue = queue;

            // What was dropped, so a wrong look can be traced to it.
            if (baseTex == null) notes.Add(n.BaseTexture >= 0 ? "the base texture failed to load" : "the source has no base texture");
            else if (baseProp == null) notes.Add("the shader has no base texture property, so the base texture is not shown");
            var tint = n.BaseColor;
            var white = tint[0] > 0.996f && tint[1] > 0.996f && tint[2] > 0.996f && tint[3] > 0.996f;
            if (!white && !n.TintBaked) notes.Add($"tint ({tint[0]:0.##}, {tint[1]:0.##}, {tint[2]:0.##}, {tint[3]:0.##}) DROPPED: the exporter did not bake it and the shader has no tint");
            else if (n.TintBaked) notes.Add($"tint ({tint[0]:0.##}, {tint[1]:0.##}, {tint[2]:0.##}, {tint[3]:0.##}) is baked into the base texture");
            if (n.NormalTexture >= 0 && (normalProp == null || normalTex == null)) notes.Add($"normal map not used ({(normalProp == null ? "the shader has no normal map property; normals into _ONNR are a later step" : "it failed to load")})");
            if (n.EmissionTexture >= 0 && emissionProp == null) notes.Add("emission texture not used (no emission texture property)");
            if (hide)
            {
                foreach (var pass in DrawnPasses) mat.SetShaderPassEnabled(pass, false);
                notes.Add("hidden: its passes are switched off");
            }
            else if (alpha == AlphaMode.Cutout && cutoffProp == null) notes.Add("cutout requested, but the shader has no cutoff property");
            if (n.Cull != NeutralAvatar.CullMode.Back && cullProp == null) notes.Add($"cull {n.Cull} requested, but the shader has no cull property; the shader's own culling applies");
            if (onnrProp != null) notes.Add($"`{onnrProp}` = the neutral texture ({OnnrText})");

            var header = $"- material `{md.Name}`: source shader `{md.Shader}` (rule {n.Rule}), game shader `{shader.name}` ({why}); alpha {alphaNote}; " +
                         $"cutoff {cutoff:0.###}, renderQueue {mat.renderQueue}; roles: base {baseProp ?? "none"}, cutoff {cutoffProp ?? "none"}, onnr {onnrProp ?? "none"}, " +
                         $"emission {emissionProp ?? "none"}, emission colour {emissionColorProp ?? "none"}, normal {normalProp ?? "none"}, cull {cullProp ?? "none"}";
            log.Add(header);
            foreach (var note in notes) log.Add($"  - {note}");
            log.Add($"  - exporter notes: {n.Notes}");
            log.Add($"  - final values: {FinalValues(mat, props)}");
            var kw = mat.shaderKeywords;
            var kws = new List<string>();
            if (kw != null) for (var i = 0; i < kw.Length; i++) kws.Add(kw[i]);
            log.Add($"  - keywords [{string.Join(" ", kws)}]");
            StatusLines.Add($"`{md.Name}`: `{md.Shader}` -> `{shader.name}` ({why}); alpha {(hide ? "hidden" : alpha.ToString())}; {string.Join("; ", notes)}");
            return mat;
        }

        private static string DefaultShader(AlphaMode alpha, out string why)
        {
            var key = alpha == AlphaMode.Cutout ? "cutout" : "opaque";
            why = $"the default for {key}";
            return MaterialTable.Defaults.Get(key) ?? "Vertigo/Character/Skin";
        }

        /// <summary>The shader for a blended material, by the blend default. May turn the material into a cutout or hide it.</summary>
        private static string BlendShader(NormalizedMaterial n, ref AlphaMode alpha, ref bool hide, ref string alphaNote, out string why)
        {
            var setting = MaterialTable.Defaults.Get("blend") ?? "auto";
            if (setting.Equals("cutout", StringComparison.OrdinalIgnoreCase))
            {
                alpha = AlphaMode.Cutout;
                alphaNote += ", Cutout by the blend default";
                return DefaultShader(alpha, out why);
            }
            if (setting.Equals("hide", StringComparison.OrdinalIgnoreCase))
            {
                hide = true;
                alphaNote += ", hidden by the blend default";
                return DefaultShader(AlphaMode.Cutout, out why);
            }
            if (!setting.Equals("auto", StringComparison.OrdinalIgnoreCase) && setting != OldBlendDefault)
            {
                why = "the default for blend";
                return setting;
            }
            foreach (var name in BlendShaders)
            {
                if (FindShader(name) == null) continue;
                why = "the first loaded blending shader";
                return name;
            }
            // Nothing that blends is loaded. A see-through overlay drawn solid covers what is under
            // it, so it is left out. Any other blended material is drawn as a cutout.
            alpha = AlphaMode.Cutout;
            hide = n.BaseColor[3] < 0.9f;
            alphaNote += $", {(hide ? "hidden" : "drawn as Cutout")} because no blending shader is loaded";
            return DefaultShader(alpha, out why);
        }

        private static string FinalValues(Material mat, List<Prop> props)
        {
            var sb = new StringBuilder();
            foreach (var p in props)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(p.Name).Append(" = ");
                try
                {
                    switch (p.Type)
                    {
                        case ShaderPropertyType.Float:
                        case ShaderPropertyType.Range:
                        case ShaderPropertyType.Int:
                            sb.Append(mat.GetFloat(p.Name).ToString("0.###", CultureInfo.InvariantCulture));
                            break;
                        case ShaderPropertyType.Color:
                        {
                            var c = mat.GetColor(p.Name);
                            sb.Append($"({c.r:0.###}, {c.g:0.###}, {c.b:0.###}, {c.a:0.###})");
                            break;
                        }
                        case ShaderPropertyType.Vector:
                        {
                            var v = mat.GetVector(p.Name);
                            sb.Append($"({v.x:0.###}, {v.y:0.###}, {v.z:0.###}, {v.w:0.###})");
                            break;
                        }
                        case ShaderPropertyType.Texture:
                        {
                            var t = mat.GetTexture(p.Name);
                            if (Interop.Alive(t))
                            {
                                var s = mat.GetTextureScale(p.Name);
                                var o = mat.GetTextureOffset(p.Name);
                                sb.Append($"`{t.name}` {t.width}x{t.height}");
                                if (s != Vector2.one || o != Vector2.zero) sb.Append($" scale ({s.x:0.##}, {s.y:0.##}) offset ({o.x:0.##}, {o.y:0.##})");
                            }
                            else
                            {
                                string def;
                                try { def = mat.shader.GetPropertyTextureDefaultName(p.Index); } catch { def = "?"; }
                                sb.Append($"unset (shader default `{def}`)");
                            }
                            break;
                        }
                    }
                }
                catch (Exception e) { sb.Append($"<{e.GetType().Name}>"); }
            }
            return sb.ToString();
        }

        private static float Default(Shader shader, int index)
        {
            try { return shader.GetPropertyDefaultFloatValue(index); }
            catch (Exception e) { ModLog.Fail("Shader.GetPropertyDefaultFloatValue", e); return 0f; }
        }

        private static Vector4 DefaultVector(Shader shader, int index)
        {
            try { return shader.GetPropertyDefaultVectorValue(index); }
            catch (Exception e) { ModLog.Fail("Shader.GetPropertyDefaultVectorValue", e); return Vector4.zero; }
        }

        private static bool TryVector(string s, out Vector4 v)
        {
            v = Vector4.zero;
            var parts = s.Split(',');
            if (parts.Length < 1 || parts.Length > 4) return false;
            var f = new float[] { 0f, 0f, 0f, 1f };
            for (var i = 0; i < parts.Length; i++)
                if (!float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out f[i])) return false;
            v = new Vector4(f[0], f[1], f[2], f[3]);
            return true;
        }

        public static Shader FindShader(string name)
        {
            if (ShaderCache.TryGetValue(name, out var cached) && Interop.Alive(cached)) return cached;
            Shader found = null;
            try
            {
                found = Shader.Find(name);
                if (!Interop.Alive(found))
                {
                    found = null;
                    var all = Resources.FindObjectsOfTypeAll<Shader>();
                    for (var i = 0; all != null && i < all.Length; i++)
                        if (Interop.Alive(all[i]) && all[i].name == name) { found = all[i]; break; }
                }
            }
            catch (Exception e) { ModLog.Fail($"looking up shader `{name}`", e); }
            if (found != null) ShaderCache[name] = found;
            return found;
        }

        /// <summary>The neutral 4x4 texture for _ONNR, made from the onnr setting. Linear data.</summary>
        public static Texture2D Onnr()
        {
            var v = Settings.Current.Onnr;
            var key = $"{v[0]}|{v[1]}|{v[2]}|{v[3]}";
            if (key == _onnrKey && Interop.Alive(_onnr)) return _onnr;
            if (Interop.Alive(_onnr)) { try { UnityEngine.Object.Destroy(_onnr); } catch { } }
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { name = "CustomAvatars neutral ONNR" };
            t.hideFlags = HideFlags.DontUnloadUnusedAsset;
            var c = new Color(v[0], v[1], v[2], v[3]);
            var px = new Color[16];
            for (var i = 0; i < 16; i++) px[i] = c;
            t.SetPixels(px);
            t.Apply(false, false);
            _onnr = t;
            _onnrKey = key;
            OnnrText = $"RGBA ({ModSettings.F(v[0])}, {ModSettings.F(v[1])}, {ModSettings.F(v[2])}, {ModSettings.F(v[3])}) linear, from the onnr setting";
            ModLog.Line($"- {ModLog.Stamp} neutral _ONNR texture made: {OnnrText}");
            return _onnr;
        }

        /// <summary>The onnr setting changed: true when materials need rebuilding.</summary>
        public static bool OnnrChanged()
        {
            var v = Settings.Current.Onnr;
            return _onnrKey != null && _onnrKey != $"{v[0]}|{v[1]}|{v[2]}|{v[3]}";
        }
    }
}
