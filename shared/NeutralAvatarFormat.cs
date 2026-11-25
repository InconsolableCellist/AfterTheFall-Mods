// Neutral avatar file: data model, writer and reader. Plain C# with no UnityEngine types, so the
// same source compiles into the Unity exporter (C# 9, .NET Standard 2.1), into the After the Fall
// mod (net6) and into a console round-trip test. The layout is described in atf/FORMAT.md.
//
// Not wrapped in #if UNITY_EDITOR on purpose: the mod and the test compile this file as linked
// source. Inside the Unity project it sits in an Editor folder, so it only reaches the editor
// assembly there.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace NeutralAvatar
{
    public enum AlphaMode { Opaque = 0, Cutout = 1, Blend = 2 }

    public enum CullMode { Off = 0, Front = 1, Back = 2 }

    /// <summary>Material property types, numbered like UnityEngine.Rendering.ShaderPropertyType.</summary>
    public enum PropertyType { Color = 0, Vector = 1, Float = 2, Range = 3, Texture = 4, Int = 5 }

    public sealed class AvatarFile
    {
        /// <summary>The first eight bytes of every file: "NAVATAR" and a zero byte.</summary>
        public static readonly byte[] Magic = { (byte)'N', (byte)'A', (byte)'V', (byte)'A', (byte)'T', (byte)'A', (byte)'R', 0 };

        /// <summary>The format version this code writes and reads. A file with another version is refused.</summary>
        public const int Version = 1;

        public string Name = "";
        public string Exporter = "";
        public string SourceUnity = "";
        public string ExportedAt = "";

        /// <summary>Humanoid bone name (Unity HumanBodyBones names) to node index.</summary>
        public List<HumanoidEntry> Humanoid = new List<HumanoidEntry>();

        /// <summary>Depth first: a node's parent always comes before it. Node 0 is the avatar root.</summary>
        public List<Node> Nodes = new List<Node>();
        public List<MeshData> Meshes = new List<MeshData>();
        public List<TextureData> Textures = new List<TextureData>();
        public List<MaterialData> Materials = new List<MaterialData>();
        public List<RendererData> Renderers = new List<RendererData>();
    }

    public struct HumanoidEntry
    {
        public string Bone;
        public int Node;
    }

    public sealed class Node
    {
        public string Name = "";
        public int Parent = -1;
        public float[] Position = { 0f, 0f, 0f };
        /// <summary>x, y, z, w.</summary>
        public float[] Rotation = { 0f, 0f, 0f, 1f };
        public float[] Scale = { 1f, 1f, 1f };
        public bool Active = true;
    }

    public sealed class UvSet
    {
        /// <summary>Components per vertex, 2 to 4.</summary>
        public int Dimension;
        public float[] Data;
    }

    public sealed class SubMesh
    {
        /// <summary>UnityEngine.MeshTopology value: 0 triangles, 2 quads, 3 lines, 4 line strip, 5 points.</summary>
        public int Topology;
        /// <summary>Absolute vertex indices (any base vertex already applied).</summary>
        public int[] Indices;
    }

    public sealed class BlendFrame
    {
        public float Weight;
        /// <summary>The vertices this frame moves, ascending. Every other vertex has zero deltas.</summary>
        public int[] Vertices;
        /// <summary>3 floats per entry of <see cref="Vertices"/>.</summary>
        public float[] DeltaPositions;
        /// <summary>Null when every normal delta is zero, else 3 floats per entry.</summary>
        public float[] DeltaNormals;
        /// <summary>Null when every tangent delta is zero, else 3 floats per entry.</summary>
        public float[] DeltaTangents;
    }

    public sealed class BlendShape
    {
        public string Name = "";
        public List<BlendFrame> Frames = new List<BlendFrame>();
    }

    public sealed class MeshData
    {
        public string Name = "";
        public int VertexCount;
        public float[] Positions;                 // 3 per vertex
        public float[] Normals;                   // 3 per vertex or null
        public float[] Tangents;                  // 4 per vertex or null
        public UvSet[] Uvs = new UvSet[4];        // entries may be null
        public byte[] Colors;                     // RGBA8, 4 per vertex or null
        public int[] BoneIndices;                 // 4 per vertex or null
        public float[] BoneWeights;               // 4 per vertex or null
        public float[] BindPoses;                 // 16 per bone, row major (m00 m01 m02 m03 m10 ...)
        public List<SubMesh> SubMeshes = new List<SubMesh>();
        public float[] BoundsCenter = { 0f, 0f, 0f };
        public float[] BoundsExtents = { 0f, 0f, 0f };
        public List<BlendShape> BlendShapes = new List<BlendShape>();

        public int BindPoseCount => BindPoses == null ? 0 : BindPoses.Length / 16;
    }

    public sealed class TextureData
    {
        public string Name = "";
        public int Width, Height, MipCount = 1;
        /// <summary>A UnityEngine.TextureFormat name: DXT1, DXT5, BC4, BC5, BC7, RGBA32, RGB24, R8, Alpha8, RG16, ARGB32, BGRA32.</summary>
        public string Format = "";
        /// <summary>True for linear data (normal maps, masks), false for sRGB colour.</summary>
        public bool Linear;
        /// <summary>How a normal map stores x and y: "none" (not a normal map), "ag", "rg" or "rgb". See FORMAT.md.</summary>
        public string NormalPacking = "none";
        public int WrapMode;                      // UnityEngine.TextureWrapMode
        public int FilterMode = 1;                // UnityEngine.FilterMode
        public int AnisoLevel = 1;
        /// <summary>What the exporter did to produce the data, for the logs.</summary>
        public string Note = "";
        /// <summary>Every mip level, largest first, exactly as LoadRawTextureData expects.</summary>
        public byte[] Data;
    }

    public sealed class MaterialProperty
    {
        public string Name = "";
        public PropertyType Type;
        /// <summary>Float and Range: x. Int: x. Color and Vector: x, y, z, w (colours as stored on the material, sRGB).</summary>
        public float[] Value = { 0f, 0f, 0f, 0f };
        /// <summary>Texture only: index into <see cref="AvatarFile.Textures"/>, or -1 when the texture was not stored.</summary>
        public int Texture = -1;
        /// <summary>Texture only: the source texture's name, also when it was not stored (empty when unset).</summary>
        public string TextureName = "";
        /// <summary>Texture only: scale x, scale y, offset x, offset y.</summary>
        public float[] ScaleOffset = { 1f, 1f, 0f, 0f };
    }

    /// <summary>
    /// What a binder needs without knowing the source shader. Filled by the exporter from
    /// Poiyomi, lilToon and Standard property names; <see cref="Rule"/> says which rule matched.
    /// </summary>
    public sealed class NormalizedMaterial
    {
        public string Rule = "";
        public int BaseTexture = -1;
        public float[] BaseScaleOffset = { 1f, 1f, 0f, 0f };
        /// <summary>The source tint, sRGB. When <see cref="TintBaked"/> is true it is already in BaseTexture.</summary>
        public float[] BaseColor = { 1f, 1f, 1f, 1f };
        public bool TintBaked;
        public int NormalTexture = -1;
        public float NormalScale = 1f;
        public int EmissionTexture = -1;
        /// <summary>Linear and possibly above 1 (HDR); zero when emission is off.</summary>
        public float[] EmissionColor = { 0f, 0f, 0f, 1f };
        public AlphaMode Alpha;
        public float Cutoff = 0.5f;
        public CullMode Cull = CullMode.Back;
        /// <summary>Plain-text notes from the exporter (what was found where).</summary>
        public string Notes = "";
    }

    public sealed class MaterialData
    {
        public string Name = "";
        public string Shader = "";
        public int RenderQueue;
        public List<string> Keywords = new List<string>();
        public List<MaterialProperty> Properties = new List<MaterialProperty>();
        public NormalizedMaterial Normalized = new NormalizedMaterial();
    }

    public sealed class RendererData
    {
        public string Name = "";
        /// <summary>True for a SkinnedMeshRenderer, false for a MeshRenderer with a MeshFilter.</summary>
        public bool Skinned;
        public bool Enabled = true;
        public int Node;
        public int Mesh;
        /// <summary>Node index per bone, in the mesh's bind pose order; -1 for a bone the source left empty.</summary>
        public int[] Bones = new int[0];
        public int RootBone = -1;
        /// <summary>Material index per submesh slot; -1 for an empty slot.</summary>
        public int[] Materials = new int[0];
        /// <summary>Starting weight per blend shape of the mesh, 0 to 100.</summary>
        public float[] BlendWeights = new float[0];
        /// <summary>SkinnedMeshRenderer.localBounds (relative to the root bone).</summary>
        public float[] BoundsCenter = { 0f, 0f, 0f };
        public float[] BoundsExtents = { 0f, 0f, 0f };
    }

    /// <summary>A file that could not be read: one message that says what and where.</summary>
    public sealed class AvatarFormatException : Exception
    {
        public AvatarFormatException(string message) : base(message) { }
    }

    public static class TextureSizes
    {
        /// <summary>Bytes per 4x4 block for block formats, 0 for others.</summary>
        public static int BlockBytes(string format)
        {
            switch (format)
            {
                case "DXT1": case "BC4": return 8;
                case "DXT5": case "BC5": case "BC7": case "BC6H": return 16;
                default: return 0;
            }
        }

        /// <summary>Bytes per pixel for uncompressed formats, 0 for others.</summary>
        public static int PixelBytes(string format)
        {
            switch (format)
            {
                case "Alpha8": case "R8": return 1;
                case "RG16": case "R16": case "RGB565": case "RGBA4444": case "ARGB4444": case "RHalf": return 2;
                case "RGB24": return 3;
                case "RGBA32": case "ARGB32": case "BGRA32": case "RGHalf": case "RFloat": return 4;
                case "RGBAHalf": case "RGFloat": return 8;
                case "RGBAFloat": return 16;
                default: return 0;
            }
        }

        public static bool Known(string format) => BlockBytes(format) > 0 || PixelBytes(format) > 0;

        /// <summary>
        /// The size of all mip levels together, as Texture2D.GetRawTextureData returns them and
        /// LoadRawTextureData expects them. -1 for an unknown format or impossible size.
        /// </summary>
        public static long Expected(string format, int width, int height, int mips)
        {
            if (width <= 0 || height <= 0 || mips <= 0 || mips > 16) return -1;
            var block = BlockBytes(format);
            var pixel = PixelBytes(format);
            if (block == 0 && pixel == 0) return -1;
            long total = 0;
            int w = width, h = height;
            for (var m = 0; m < mips; m++)
            {
                if (block > 0) total += (long)((w + 3) / 4) * ((h + 3) / 4) * block;
                else total += (long)w * h * pixel;
                w = Math.Max(1, w / 2);
                h = Math.Max(1, h / 2);
            }
            return total;
        }
    }

    // ------------------------------------------------------------------ writing

    public static class AvatarWriter
    {
        public static void Write(AvatarFile file, Stream stream)
        {
            var w = new BinaryWriter(stream, new UTF8Encoding(false), true);
            w.Write(AvatarFile.Magic);
            w.Write(AvatarFile.Version);

            Chunk(w, "INFO", c =>
            {
                Str(c, file.Name); Str(c, file.Exporter); Str(c, file.SourceUnity); Str(c, file.ExportedAt);
            });

            Chunk(w, "HUMN", c =>
            {
                c.Write(file.Humanoid.Count);
                foreach (var h in file.Humanoid) { Str(c, h.Bone); c.Write(h.Node); }
            });

            Chunk(w, "NODE", c =>
            {
                c.Write(file.Nodes.Count);
                foreach (var n in file.Nodes)
                {
                    Str(c, n.Name);
                    c.Write(n.Parent);
                    Fixed(c, n.Position, 3); Fixed(c, n.Rotation, 4); Fixed(c, n.Scale, 3);
                    c.Write(n.Active);
                }
            });

            foreach (var m in file.Meshes) Chunk(w, "MESH", c => WriteMesh(c, m));
            foreach (var t in file.Textures) Chunk(w, "TEXR", c => WriteTexture(c, t));
            foreach (var m in file.Materials) Chunk(w, "MATL", c => WriteMaterial(c, m));

            Chunk(w, "RNDR", c =>
            {
                c.Write(file.Renderers.Count);
                foreach (var r in file.Renderers)
                {
                    Str(c, r.Name);
                    c.Write(r.Skinned); c.Write(r.Enabled);
                    c.Write(r.Node); c.Write(r.Mesh);
                    Ints(c, r.Bones);
                    c.Write(r.RootBone);
                    Ints(c, r.Materials);
                    Floats(c, r.BlendWeights);
                    Fixed(c, r.BoundsCenter, 3); Fixed(c, r.BoundsExtents, 3);
                }
            });

            Chunk(w, "END ", c => { });
            w.Flush();
        }

        private static void WriteMesh(BinaryWriter c, MeshData m)
        {
            Str(c, m.Name);
            c.Write(m.VertexCount);
            Floats(c, m.Positions);
            Floats(c, m.Normals);
            Floats(c, m.Tangents);
            for (var i = 0; i < 4; i++)
            {
                var uv = m.Uvs != null && i < m.Uvs.Length ? m.Uvs[i] : null;
                c.Write(uv == null ? 0 : uv.Dimension);
                if (uv != null) Floats(c, uv.Data);
            }
            Bytes(c, m.Colors);
            Ints(c, m.BoneIndices);
            Floats(c, m.BoneWeights);
            Floats(c, m.BindPoses);
            c.Write(m.SubMeshes.Count);
            foreach (var s in m.SubMeshes) { c.Write(s.Topology); Ints(c, s.Indices); }
            Fixed(c, m.BoundsCenter, 3); Fixed(c, m.BoundsExtents, 3);
            c.Write(m.BlendShapes.Count);
            foreach (var b in m.BlendShapes)
            {
                Str(c, b.Name);
                c.Write(b.Frames.Count);
                foreach (var f in b.Frames)
                {
                    c.Write(f.Weight);
                    Ints(c, f.Vertices);
                    Floats(c, f.DeltaPositions);
                    Floats(c, f.DeltaNormals);
                    Floats(c, f.DeltaTangents);
                }
            }
        }

        private static void WriteTexture(BinaryWriter c, TextureData t)
        {
            Str(c, t.Name);
            c.Write(t.Width); c.Write(t.Height); c.Write(t.MipCount);
            Str(c, t.Format);
            c.Write(t.Linear);
            Str(c, t.NormalPacking);
            c.Write(t.WrapMode); c.Write(t.FilterMode); c.Write(t.AnisoLevel);
            Str(c, t.Note);
            Bytes(c, t.Data);
        }

        private static void WriteMaterial(BinaryWriter c, MaterialData m)
        {
            Str(c, m.Name);
            Str(c, m.Shader);
            c.Write(m.RenderQueue);
            c.Write(m.Keywords.Count);
            foreach (var k in m.Keywords) Str(c, k);
            c.Write(m.Properties.Count);
            foreach (var p in m.Properties)
            {
                Str(c, p.Name);
                c.Write((int)p.Type);
                Fixed(c, p.Value, 4);
                c.Write(p.Texture);
                Str(c, p.TextureName);
                Fixed(c, p.ScaleOffset, 4);
            }
            var n = m.Normalized ?? new NormalizedMaterial();
            Str(c, n.Rule);
            c.Write(n.BaseTexture); Fixed(c, n.BaseScaleOffset, 4); Fixed(c, n.BaseColor, 4); c.Write(n.TintBaked);
            c.Write(n.NormalTexture); c.Write(n.NormalScale);
            c.Write(n.EmissionTexture); Fixed(c, n.EmissionColor, 4);
            c.Write((int)n.Alpha); c.Write(n.Cutoff); c.Write((int)n.Cull);
            Str(c, n.Notes);
        }

        // Each chunk: four ASCII tag bytes, an int64 payload length, the payload.
        private static void Chunk(BinaryWriter w, string tag, Action<BinaryWriter> body)
        {
            using (var ms = new MemoryStream())
            {
                using (var c = new BinaryWriter(ms, new UTF8Encoding(false), true)) { body(c); c.Flush(); }
                w.Write(Encoding.ASCII.GetBytes(tag));
                w.Write(ms.Length);
                ms.Position = 0;
                ms.CopyTo(w.BaseStream);
            }
        }

        private static void Str(BinaryWriter w, string s)
        {
            var b = Encoding.UTF8.GetBytes(s ?? "");
            w.Write(b.Length);
            w.Write(b);
        }

        private static void Fixed(BinaryWriter w, float[] v, int n)
        {
            for (var i = 0; i < n; i++) w.Write(v != null && i < v.Length ? v[i] : 0f);
        }

        // Arrays: an int32 count, -1 for null, then the elements little-endian.
        private static void Floats(BinaryWriter w, float[] a)
        {
            if (a == null) { w.Write(-1); return; }
            w.Write(a.Length);
            Raw(w, a, a.Length * 4);
        }

        private static void Ints(BinaryWriter w, int[] a)
        {
            if (a == null) { w.Write(-1); return; }
            w.Write(a.Length);
            Raw(w, a, a.Length * 4);
        }

        private static void Bytes(BinaryWriter w, byte[] a)
        {
            if (a == null) { w.Write(-1); return; }
            w.Write(a.Length);
            w.Write(a);
        }

        private static void Raw(BinaryWriter w, Array a, int byteCount)
        {
            if (!BitConverter.IsLittleEndian) throw new NotSupportedException("big-endian hosts are not supported");
            var buffer = new byte[Math.Min(byteCount, 1 << 20)];
            for (var offset = 0; offset < byteCount; offset += buffer.Length)
            {
                var n = Math.Min(buffer.Length, byteCount - offset);
                Buffer.BlockCopy(a, offset, buffer, 0, n);
                w.Write(buffer, 0, n);
            }
        }
    }

    // ------------------------------------------------------------------ reading

    /// <summary>
    /// Reads a whole file from memory. Every count and length is checked against the bytes that
    /// are left, and every index against what it points into, so a truncated or corrupt file
    /// ends in <see cref="TryRead"/> returning false with one message, never in another exception.
    /// </summary>
    public static class AvatarReader
    {
        public static bool TryRead(byte[] bytes, out AvatarFile file, out string error)
        {
            file = null;
            error = null;
            try
            {
                file = Read(bytes);
                error = Validate(file);
                if (error == null) return true;
                file = null;
                return false;
            }
            catch (AvatarFormatException e) { error = e.Message; }
            catch (Exception e) { error = $"unexpected {e.GetType().Name} while reading: {e.Message}"; }
            file = null;
            return false;
        }

        /// <summary>Only the version from the header; -1 when the bytes are not a neutral avatar file.</summary>
        public static int PeekVersion(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 12) return -1;
            for (var i = 0; i < AvatarFile.Magic.Length; i++) if (bytes[i] != AvatarFile.Magic[i]) return -1;
            return BitConverter.ToInt32(bytes, 8);
        }

        private static AvatarFile Read(byte[] bytes)
        {
            if (bytes == null) throw new AvatarFormatException("no data");
            if (!BitConverter.IsLittleEndian) throw new AvatarFormatException("big-endian hosts are not supported");
            var r = new Cursor(bytes, 0, bytes.Length, "header");
            var magic = r.RawBytes(AvatarFile.Magic.Length);
            for (var i = 0; i < magic.Length; i++)
                if (magic[i] != AvatarFile.Magic[i]) throw new AvatarFormatException("not a neutral avatar file (the first eight bytes are not NAVATAR)");
            var version = r.Int();
            if (version != AvatarFile.Version)
                throw new AvatarFormatException($"format version {version}, but this reader reads version {AvatarFile.Version} only. Export the avatar again with the matching exporter, or update the mod");

            var file = new AvatarFile();
            var sawEnd = false;
            var sawNodes = false;
            var sawRenderers = false;
            var chunkIndex = 0;
            while (r.Remaining > 0)
            {
                var tag = Encoding.ASCII.GetString(r.RawBytes(4));
                var length = r.Long();
                if (length < 0 || length > r.Remaining)
                    throw new AvatarFormatException($"chunk {chunkIndex} `{tag}` at byte {r.Position - 12} says {length} bytes, but only {r.Remaining} are left (the file is truncated or corrupt)");
                var c = new Cursor(bytes, r.Position, (int)length, $"chunk {chunkIndex} `{tag}`");
                r.Skip((int)length);
                chunkIndex++;
                switch (tag)
                {
                    case "INFO":
                        file.Name = c.Str(); file.Exporter = c.Str(); file.SourceUnity = c.Str(); file.ExportedAt = c.Str();
                        break;
                    case "HUMN":
                    {
                        var n = c.Count(8);
                        for (var i = 0; i < n; i++) file.Humanoid.Add(new HumanoidEntry { Bone = c.Str(), Node = c.Int() });
                        break;
                    }
                    case "NODE":
                    {
                        var n = c.Count(4 + 4 + 40 + 1);
                        for (var i = 0; i < n; i++)
                        {
                            file.Nodes.Add(new Node
                            {
                                Name = c.Str(), Parent = c.Int(),
                                Position = c.FixedFloats(3), Rotation = c.FixedFloats(4), Scale = c.FixedFloats(3),
                                Active = c.Bool(),
                            });
                        }
                        sawNodes = true;
                        break;
                    }
                    case "MESH": file.Meshes.Add(ReadMesh(c)); break;
                    case "TEXR": file.Textures.Add(ReadTexture(c)); break;
                    case "MATL": file.Materials.Add(ReadMaterial(c)); break;
                    case "RNDR":
                    {
                        var n = c.Count(16);
                        for (var i = 0; i < n; i++)
                        {
                            file.Renderers.Add(new RendererData
                            {
                                Name = c.Str(), Skinned = c.Bool(), Enabled = c.Bool(), Node = c.Int(), Mesh = c.Int(),
                                Bones = c.Ints() ?? new int[0], RootBone = c.Int(), Materials = c.Ints() ?? new int[0], BlendWeights = c.Floats() ?? new float[0],
                                BoundsCenter = c.FixedFloats(3), BoundsExtents = c.FixedFloats(3),
                            });
                        }
                        sawRenderers = true;
                        break;
                    }
                    case "END ": sawEnd = true; break;
                    default: break;   // a chunk from a newer exporter of the same version: skipped
                }
                if (sawEnd) break;
            }
            if (!sawEnd) throw new AvatarFormatException($"the file ends after {chunkIndex} chunks without the END chunk (truncated)");
            if (!sawNodes) throw new AvatarFormatException("the file has no NODE chunk");
            if (!sawRenderers) throw new AvatarFormatException("the file has no RNDR chunk");
            return file;
        }

        private static MeshData ReadMesh(Cursor c)
        {
            var m = new MeshData { Name = c.Str(), VertexCount = c.Int() };
            m.Positions = c.Floats(); m.Normals = c.Floats(); m.Tangents = c.Floats();
            for (var i = 0; i < 4; i++)
            {
                var dim = c.Int();
                if (dim == 0) continue;
                if (dim < 2 || dim > 4) throw c.Fail($"UV set {i} has dimension {dim}");
                m.Uvs[i] = new UvSet { Dimension = dim, Data = c.Floats() };
            }
            m.Colors = c.ByteArray();
            m.BoneIndices = c.Ints();
            m.BoneWeights = c.Floats();
            m.BindPoses = c.Floats();
            var subs = c.Count(8);
            for (var i = 0; i < subs; i++) m.SubMeshes.Add(new SubMesh { Topology = c.Int(), Indices = c.Ints() });
            m.BoundsCenter = c.FixedFloats(3); m.BoundsExtents = c.FixedFloats(3);
            var shapes = c.Count(8);
            for (var s = 0; s < shapes; s++)
            {
                var b = new BlendShape { Name = c.Str() };
                var frames = c.Count(20);
                for (var f = 0; f < frames; f++)
                {
                    b.Frames.Add(new BlendFrame
                    {
                        Weight = c.Float(), Vertices = c.Ints(), DeltaPositions = c.Floats(),
                        DeltaNormals = c.Floats(), DeltaTangents = c.Floats(),
                    });
                }
                m.BlendShapes.Add(b);
            }
            return m;
        }

        private static TextureData ReadTexture(Cursor c)
        {
            return new TextureData
            {
                Name = c.Str(), Width = c.Int(), Height = c.Int(), MipCount = c.Int(), Format = c.Str(), Linear = c.Bool(),
                NormalPacking = c.Str(), WrapMode = c.Int(), FilterMode = c.Int(), AnisoLevel = c.Int(), Note = c.Str(),
                Data = c.ByteArray(),
            };
        }

        private static MaterialData ReadMaterial(Cursor c)
        {
            var m = new MaterialData { Name = c.Str(), Shader = c.Str(), RenderQueue = c.Int() };
            var kw = c.Count(4);
            for (var i = 0; i < kw; i++) m.Keywords.Add(c.Str());
            var props = c.Count(48);
            for (var i = 0; i < props; i++)
            {
                var p = new MaterialProperty { Name = c.Str() };
                var type = c.Int();
                if (type < 0 || type > 5) throw c.Fail($"material `{m.Name}` property `{p.Name}` has type {type}");
                p.Type = (PropertyType)type;
                p.Value = c.FixedFloats(4);
                p.Texture = c.Int();
                p.TextureName = c.Str();
                p.ScaleOffset = c.FixedFloats(4);
                m.Properties.Add(p);
            }
            var n = new NormalizedMaterial { Rule = c.Str() };
            n.BaseTexture = c.Int(); n.BaseScaleOffset = c.FixedFloats(4); n.BaseColor = c.FixedFloats(4); n.TintBaked = c.Bool();
            n.NormalTexture = c.Int(); n.NormalScale = c.Float();
            n.EmissionTexture = c.Int(); n.EmissionColor = c.FixedFloats(4);
            var alpha = c.Int();
            if (alpha < 0 || alpha > 2) throw c.Fail($"material `{m.Name}` has alpha mode {alpha}");
            n.Alpha = (AlphaMode)alpha;
            n.Cutoff = c.Float();
            var cull = c.Int();
            if (cull < 0 || cull > 2) throw c.Fail($"material `{m.Name}` has cull mode {cull}");
            n.Cull = (CullMode)cull;
            n.Notes = c.Str();
            m.Normalized = n;
            return m;
        }

        /// <summary>Cross-checks every count and index. Returns null when the file is consistent.</summary>
        public static string Validate(AvatarFile f)
        {
            if (f.Nodes.Count == 0) return "the file has no nodes";
            for (var i = 0; i < f.Nodes.Count; i++)
            {
                var n = f.Nodes[i];
                if (i == 0 && n.Parent != -1) return "node 0 (the root) has a parent";
                if (i > 0 && (n.Parent < 0 || n.Parent >= i)) return $"node {i} `{n.Name}` has parent {n.Parent}; parents must come first";
                if (!Finite(n.Position) || !Finite(n.Rotation) || !Finite(n.Scale)) return $"node {i} `{n.Name}` has a non-finite transform";
            }
            foreach (var h in f.Humanoid)
                if (h.Node < 0 || h.Node >= f.Nodes.Count) return $"humanoid bone {h.Bone} points at node {h.Node} of {f.Nodes.Count}";

            for (var i = 0; i < f.Meshes.Count; i++)
            {
                var m = f.Meshes[i];
                var v = m.VertexCount;
                var where = $"mesh {i} `{m.Name}`";
                if (v <= 0) return $"{where} has {v} vertices";
                if (m.Positions == null || m.Positions.Length != v * 3) return $"{where}: positions do not match the vertex count";
                // Non-finite positions or bounds make Unity write "Invalid AABB" errors to its log.
                if (!Finite(m.Positions)) return $"{where} has a non-finite vertex position";
                if (!Finite(m.BoundsCenter) || !Finite(m.BoundsExtents)) return $"{where} has non-finite bounds";
                if (m.BindPoses != null && !Finite(m.BindPoses)) return $"{where} has a non-finite bind pose";
                if (m.Normals != null && m.Normals.Length != v * 3) return $"{where}: normals do not match the vertex count";
                if (m.Tangents != null && m.Tangents.Length != v * 4) return $"{where}: tangents do not match the vertex count";
                for (var u = 0; u < 4; u++)
                    if (m.Uvs[u] != null && (m.Uvs[u].Data == null || m.Uvs[u].Data.Length != v * m.Uvs[u].Dimension)) return $"{where}: UV set {u} does not match the vertex count";
                if (m.Colors != null && m.Colors.Length != v * 4) return $"{where}: colours do not match the vertex count";
                if ((m.BoneIndices == null) != (m.BoneWeights == null)) return $"{where}: bone indices and weights must come together";
                if (m.BoneIndices != null)
                {
                    if (m.BoneIndices.Length != v * 4 || m.BoneWeights.Length != v * 4) return $"{where}: bone weights do not match the vertex count";
                    var bones = m.BindPoseCount;
                    for (var k = 0; k < m.BoneIndices.Length; k++)
                        if (m.BoneIndices[k] < 0 || (m.BoneIndices[k] >= bones && m.BoneWeights[k] > 0f)) return $"{where}: vertex {k / 4} uses bone {m.BoneIndices[k]} of {bones}";
                }
                if (m.BindPoses != null && m.BindPoses.Length % 16 != 0) return $"{where}: bind poses are not whole matrices";
                if (m.SubMeshes.Count == 0) return $"{where} has no submesh";
                for (var s = 0; s < m.SubMeshes.Count; s++)
                {
                    var sm = m.SubMeshes[s];
                    if (sm.Topology != 0 && sm.Topology != 2 && sm.Topology != 3 && sm.Topology != 4 && sm.Topology != 5) return $"{where} submesh {s} has topology {sm.Topology}";
                    if (sm.Indices == null) return $"{where} submesh {s} has no index array";
                    for (var k = 0; k < sm.Indices.Length; k++)
                        if ((uint)sm.Indices[k] >= (uint)v) return $"{where} submesh {s} index {k} is {sm.Indices[k]} of {v} vertices";
                }
                foreach (var b in m.BlendShapes)
                {
                    if (b.Frames.Count == 0) return $"{where} blend shape `{b.Name}` has no frame";
                    foreach (var fr in b.Frames)
                    {
                        var k = fr.Vertices == null ? -1 : fr.Vertices.Length;
                        if (k < 0 || fr.DeltaPositions == null || fr.DeltaPositions.Length != k * 3) return $"{where} blend shape `{b.Name}`: deltas do not match its vertex list";
                        if (fr.DeltaNormals != null && fr.DeltaNormals.Length != k * 3) return $"{where} blend shape `{b.Name}`: normal deltas do not match its vertex list";
                        if (fr.DeltaTangents != null && fr.DeltaTangents.Length != k * 3) return $"{where} blend shape `{b.Name}`: tangent deltas do not match its vertex list";
                        var last = -1;
                        foreach (var vi in fr.Vertices)
                        {
                            if (vi <= last || vi >= v) return $"{where} blend shape `{b.Name}` lists vertex {vi} out of order or out of range";
                            last = vi;
                        }
                    }
                }
            }

            for (var i = 0; i < f.Textures.Count; i++)
            {
                var t = f.Textures[i];
                var where = $"texture {i} `{t.Name}`";
                if (t.Data == null) return $"{where} has no data";
                var expected = TextureSizes.Expected(t.Format, t.Width, t.Height, t.MipCount);
                // An unknown format is not an error here: the loader logs it and skips the texture.
                if (expected >= 0 && expected != t.Data.Length) return $"{where}: {t.Format} {t.Width}x{t.Height} with {t.MipCount} mips needs {expected} bytes, the file has {t.Data.Length}";
            }

            for (var i = 0; i < f.Materials.Count; i++)
            {
                var m = f.Materials[i];
                foreach (var p in m.Properties)
                    if (p.Type == PropertyType.Texture && p.Texture >= f.Textures.Count) return $"material `{m.Name}` property `{p.Name}` points at texture {p.Texture} of {f.Textures.Count}";
                var n = m.Normalized;
                if (n.BaseTexture >= f.Textures.Count || n.NormalTexture >= f.Textures.Count || n.EmissionTexture >= f.Textures.Count)
                    return $"material `{m.Name}`: its normalized description points past the {f.Textures.Count} textures";
            }

            for (var i = 0; i < f.Renderers.Count; i++)
            {
                var r = f.Renderers[i];
                var where = $"renderer {i} `{r.Name}`";
                if (r.Node < 0 || r.Node >= f.Nodes.Count) return $"{where} sits on node {r.Node} of {f.Nodes.Count}";
                if (!Finite(r.BoundsCenter) || !Finite(r.BoundsExtents) || !Finite(r.BlendWeights)) return $"{where} has non-finite bounds or blend weights";
                if (r.Mesh < 0 || r.Mesh >= f.Meshes.Count) return $"{where} uses mesh {r.Mesh} of {f.Meshes.Count}";
                foreach (var b in r.Bones) if (b < -1 || b >= f.Nodes.Count) return $"{where} has bone node {b} of {f.Nodes.Count}";
                if (r.RootBone < -1 || r.RootBone >= f.Nodes.Count) return $"{where} has root bone node {r.RootBone}";
                foreach (var m in r.Materials) if (m < -1 || m >= f.Materials.Count) return $"{where} uses material {m} of {f.Materials.Count}";
                var mesh = f.Meshes[r.Mesh];
                if (r.Skinned && mesh.BoneIndices != null && r.Bones.Length < mesh.BindPoseCount) return $"{where} has {r.Bones.Length} bones but its mesh has {mesh.BindPoseCount} bind poses";
                if (r.BlendWeights.Length != 0 && r.BlendWeights.Length != mesh.BlendShapes.Count) return $"{where} has {r.BlendWeights.Length} blend weights for {mesh.BlendShapes.Count} shapes";
            }
            return null;
        }

        private static bool Finite(float[] a)
        {
            foreach (var x in a) if (float.IsNaN(x) || float.IsInfinity(x)) return false;
            return true;
        }

        /// <summary>A bounded view into the file. Reading past its end throws AvatarFormatException.</summary>
        private sealed class Cursor
        {
            private readonly byte[] _b;
            private readonly int _end;
            private readonly string _where;
            public int Position { get; private set; }
            public int Remaining => _end - Position;

            public Cursor(byte[] b, int start, int length, string where)
            {
                _b = b; Position = start; _end = start + length; _where = where;
            }

            public AvatarFormatException Fail(string what) => new AvatarFormatException($"{_where}: {what} (the file is corrupt)");

            private void Need(long n)
            {
                if (n < 0 || n > Remaining) throw new AvatarFormatException($"{_where}: needs {n} more bytes at byte {Position}, but only {Remaining} are left (the file is truncated or corrupt)");
            }

            public void Skip(int n) { Need(n); Position += n; }
            public int Int() { Need(4); var v = BitConverter.ToInt32(_b, Position); Position += 4; return v; }
            public long Long() { Need(8); var v = BitConverter.ToInt64(_b, Position); Position += 8; return v; }
            public float Float() { Need(4); var v = BitConverter.ToSingle(_b, Position); Position += 4; return v; }
            public bool Bool() { Need(1); var v = _b[Position] != 0; Position += 1; return v; }

            public byte[] RawBytes(int n)
            {
                Need(n);
                var a = new byte[n];
                Buffer.BlockCopy(_b, Position, a, 0, n);
                Position += n;
                return a;
            }

            /// <summary>A count of items that each take at least <paramref name="minBytes"/>.</summary>
            public int Count(int minBytes)
            {
                var n = Int();
                if (n < 0 || (long)n * minBytes > Remaining) throw Fail($"a count of {n} does not fit in the {Remaining} bytes left");
                return n;
            }

            public string Str()
            {
                var n = Int();
                if (n < 0) throw Fail($"a string length of {n}");
                Need(n);
                var s = Encoding.UTF8.GetString(_b, Position, n);
                Position += n;
                return s;
            }

            public float[] FixedFloats(int n)
            {
                var a = new float[n];
                for (var i = 0; i < n; i++) a[i] = Float();
                return a;
            }

            private int ArrayLength(int elementBytes)
            {
                var n = Int();
                if (n == -1) return -1;
                if (n < 0) throw Fail($"an array length of {n}");
                Need((long)n * elementBytes);
                return n;
            }

            public float[] Floats()
            {
                var n = ArrayLength(4);
                if (n < 0) return null;
                var a = new float[n];
                Buffer.BlockCopy(_b, Position, a, 0, n * 4);
                Position += n * 4;
                return a;
            }

            public int[] Ints()
            {
                var n = ArrayLength(4);
                if (n < 0) return null;
                var a = new int[n];
                Buffer.BlockCopy(_b, Position, a, 0, n * 4);
                Position += n * 4;
                return a;
            }

            public byte[] ByteArray()
            {
                var n = ArrayLength(1);
                return n < 0 ? null : RawBytes(n);
            }
        }
    }
}
