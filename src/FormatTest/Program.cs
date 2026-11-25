using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NeutralAvatar;

namespace AtfAvatarFormatTest
{
    /// <summary>
    /// Checks the parts of the neutral avatar format that do not touch Unity: that what the
    /// writer writes, the reader reads back unchanged, and that a truncated, corrupt or
    /// wrong-version file ends in one error message and never in an exception.
    /// With a file path as the argument it reads that file and prints a summary instead.
    /// </summary>
    public static class Program
    {
        private static int _failures;
        private static int _checks;

        public static int Main(string[] args)
        {
            if (args.Length > 0) return Inspect(args[0]);

            var file = Sample();
            var bytes = Write(file);
            Console.WriteLine($"sample file: {bytes.Length} bytes, {file.Nodes.Count} nodes, {file.Meshes.Count} meshes, {file.Textures.Count} textures, {file.Materials.Count} materials, {file.Renderers.Count} renderers");

            RoundTrip(file, bytes);
            Truncation(bytes);
            Corruption(bytes);
            WrongVersion(bytes);
            WrongMagic(bytes);
            BadReferences();
            TextureSizeRules();
            UnknownChunkIsSkipped(file);
            AvatarSized();

            Console.WriteLine();
            Console.WriteLine(_failures == 0 ? $"PASS: {_checks} checks" : $"FAIL: {_failures} of {_checks} checks failed");
            return _failures == 0 ? 0 : 1;
        }

        private static void Check(bool ok, string what)
        {
            _checks++;
            if (ok) return;
            _failures++;
            Console.WriteLine("  FAILED: " + what);
        }

        private static byte[] Write(AvatarFile f)
        {
            using var ms = new MemoryStream();
            AvatarWriter.Write(f, ms);
            return ms.ToArray();
        }

        // ------------------------------------------------------------ sample

        private static AvatarFile Sample()
        {
            var f = new AvatarFile { Name = "Test Avatar ü", Exporter = "test", SourceUnity = "2022.3.22f1", ExportedAt = "2026-11-22T00:00:00Z" };
            f.Nodes.Add(new Node { Name = "Root", Parent = -1, Scale = new[] { 0.024f, 0.024f, 0.024f } });
            f.Nodes.Add(new Node { Name = "Armature", Parent = 0, Scale = new[] { 100f, 100f, 100f } });
            f.Nodes.Add(new Node { Name = "Hips", Parent = 1, Position = new[] { 0f, 0.9f, 0.01f }, Rotation = new[] { 0.1f, 0.2f, 0.3f, 0.927f } });
            f.Nodes.Add(new Node { Name = "Spine", Parent = 2, Position = new[] { 0f, 0.1f, 0f } });
            f.Nodes.Add(new Node { Name = "Body", Parent = 0, Active = false });
            f.Humanoid.Add(new HumanoidEntry { Bone = "Hips", Node = 2 });
            f.Humanoid.Add(new HumanoidEntry { Bone = "Spine", Node = 3 });

            const int v = 7;
            var rnd = new Random(1);
            float[] R(int n) => Enumerable.Range(0, n).Select(_ => (float)(rnd.NextDouble() * 2 - 1)).ToArray();
            var mesh = new MeshData
            {
                Name = "BodyMesh", VertexCount = v, Positions = R(v * 3), Normals = R(v * 3), Tangents = R(v * 4),
                Colors = Enumerable.Range(0, v * 4).Select(i => (byte)i).ToArray(),
                BoneIndices = Enumerable.Range(0, v * 4).Select(i => i % 2).ToArray(),
                BoneWeights = Enumerable.Range(0, v * 4).Select(i => i % 4 == 0 ? 1f : 0f).ToArray(),
                BindPoses = R(32),
                BoundsCenter = new[] { 0f, 1f, 0f }, BoundsExtents = new[] { 0.5f, 1f, 0.3f },
            };
            mesh.Uvs[0] = new UvSet { Dimension = 2, Data = R(v * 2) };
            mesh.Uvs[2] = new UvSet { Dimension = 4, Data = R(v * 4) };
            mesh.SubMeshes.Add(new SubMesh { Topology = 0, Indices = new[] { 0, 1, 2, 2, 3, 4 } });
            mesh.SubMeshes.Add(new SubMesh { Topology = 2, Indices = new[] { 3, 4, 5, 6 } });
            var shape = new BlendShape { Name = "JawOpen" };
            shape.Frames.Add(new BlendFrame { Weight = 100f, Vertices = new[] { 1, 5 }, DeltaPositions = R(6), DeltaNormals = R(6), DeltaTangents = null });
            mesh.BlendShapes.Add(shape);
            var two = new BlendShape { Name = "TwoFrames" };
            two.Frames.Add(new BlendFrame { Weight = 50f, Vertices = new int[0], DeltaPositions = new float[0] });
            two.Frames.Add(new BlendFrame { Weight = 100f, Vertices = new[] { 6 }, DeltaPositions = R(3), DeltaTangents = R(3) });
            mesh.BlendShapes.Add(two);
            f.Meshes.Add(mesh);

            // A second mesh with the optional arrays left out.
            var bare = new MeshData { Name = "Bare", VertexCount = 3, Positions = R(9) };
            bare.SubMeshes.Add(new SubMesh { Topology = 0, Indices = new[] { 0, 1, 2 } });
            f.Meshes.Add(bare);

            f.Textures.Add(new TextureData { Name = "Albedo", Width = 8, Height = 4, MipCount = 3, Format = "DXT5", Data = new byte[(long)TextureSizes.Expected("DXT5", 8, 4, 3)], Note = "copied as stored" });
            f.Textures.Add(new TextureData { Name = "Normal", Width = 4, Height = 4, MipCount = 1, Format = "RGBA32", Linear = true, NormalPacking = "ag", WrapMode = 1, FilterMode = 2, AnisoLevel = 4, Data = Enumerable.Range(0, 64).Select(i => (byte)(i * 3)).ToArray() });

            var mat = new MaterialData { Name = "Skin", Shader = ".poiyomi/Poiyomi 8.1/Poiyomi Toon", RenderQueue = 2450 };
            mat.Keywords.Add("_ALPHATEST_ON");
            mat.Properties.Add(new MaterialProperty { Name = "_MainTex", Type = PropertyType.Texture, Texture = 0, TextureName = "Albedo", ScaleOffset = new[] { 2f, 2f, 0.5f, 0f } });
            mat.Properties.Add(new MaterialProperty { Name = "_Color", Type = PropertyType.Color, Value = new[] { 1f, 0.5f, 0.25f, 1f } });
            mat.Properties.Add(new MaterialProperty { Name = "_Cutoff", Type = PropertyType.Range, Value = new[] { 0.3f, 0f, 0f, 0f } });
            mat.Properties.Add(new MaterialProperty { Name = "_Matcap", Type = PropertyType.Texture, Texture = -1, TextureName = "not stored" });
            mat.Normalized = new NormalizedMaterial
            {
                Rule = "poiyomi", BaseTexture = 0, BaseScaleOffset = new[] { 2f, 2f, 0.5f, 0f }, BaseColor = new[] { 1f, 0.5f, 0.25f, 1f }, TintBaked = true,
                NormalTexture = 1, NormalScale = 0.8f, EmissionTexture = -1, EmissionColor = new[] { 2f, 1f, 0f, 1f },
                Alpha = AlphaMode.Cutout, Cutoff = 0.3f, Cull = CullMode.Off, Notes = "base _MainTex",
            };
            f.Materials.Add(mat);

            f.Renderers.Add(new RendererData
            {
                Name = "Body", Skinned = true, Node = 4, Mesh = 0, Bones = new[] { 2, 3 }, RootBone = 2, Materials = new[] { 0, -1 },
                BlendWeights = new[] { 0f, 25f }, BoundsCenter = new[] { 0f, 0.1f, 0f }, BoundsExtents = new[] { 1f, 1f, 1f },
            });
            f.Renderers.Add(new RendererData { Name = "Prop", Skinned = false, Enabled = false, Node = 3, Mesh = 1, Materials = new[] { 0 } });
            return f;
        }

        // ------------------------------------------------------------ tests

        private static void RoundTrip(AvatarFile original, byte[] bytes)
        {
            Console.WriteLine("round trip:");
            var ok = AvatarReader.TryRead(bytes, out var back, out var error);
            Check(ok, $"the sample reads back ({error})");
            if (!ok) return;
            var again = Write(back);
            Check(again.SequenceEqual(bytes), "writing what was read gives the same bytes");
            Check(back.Name == original.Name, "name with a non-ASCII letter");
            Check(back.Nodes.Count == original.Nodes.Count && back.Nodes[1].Scale[0] == 100f && back.Nodes[0].Scale[1] == 0.024f, "node scales as written (x100 inside, 0.024 on the root)");
            Check(back.Nodes[4].Active == false, "inactive node flag");
            Check(back.Nodes[2].Rotation.SequenceEqual(original.Nodes[2].Rotation), "rotation");
            var m = back.Meshes[0];
            Check(m.Uvs[0]?.Dimension == 2 && m.Uvs[1] == null && m.Uvs[2]?.Dimension == 4 && m.Uvs[3] == null, "UV sets with gaps and dimensions");
            Check(m.Positions.SequenceEqual(original.Meshes[0].Positions), "positions");
            Check(m.Tangents.SequenceEqual(original.Meshes[0].Tangents), "tangents");
            Check(m.Colors.SequenceEqual(original.Meshes[0].Colors), "colours");
            Check(m.BindPoseCount == 2, "bind pose count");
            Check(m.SubMeshes[1].Topology == 2 && m.SubMeshes[1].Indices.SequenceEqual(new[] { 3, 4, 5, 6 }), "second submesh with quad topology");
            Check(m.BlendShapes[0].Frames[0].DeltaTangents == null && m.BlendShapes[0].Frames[0].DeltaNormals != null, "blend frame with normals and without tangents");
            Check(m.BlendShapes[1].Frames.Count == 2 && m.BlendShapes[1].Frames[0].Vertices.Length == 0, "two frames, one of them empty");
            var bare = back.Meshes[1];
            Check(bare.Normals == null && bare.Tangents == null && bare.Colors == null && bare.BoneIndices == null && bare.BindPoses == null, "optional mesh arrays stay null");
            Check(back.Textures[1].NormalPacking == "ag" && back.Textures[1].Linear && back.Textures[1].AnisoLevel == 4, "texture flags");
            var n = back.Materials[0].Normalized;
            Check(n.Rule == "poiyomi" && n.TintBaked && n.Alpha == AlphaMode.Cutout && n.Cull == CullMode.Off && n.NormalScale == 0.8f, "normalized material");
            Check(back.Materials[0].Properties[3].Texture == -1 && back.Materials[0].Properties[3].TextureName == "not stored", "texture property that was not stored");
            Check(back.Renderers[0].Materials.SequenceEqual(new[] { 0, -1 }) && back.Renderers[1].Enabled == false && !back.Renderers[1].Skinned, "renderers");
            Check(back.Humanoid.Count == 2 && back.Humanoid[1].Bone == "Spine" && back.Humanoid[1].Node == 3, "humanoid map");
            Check(AvatarReader.PeekVersion(bytes) == AvatarFile.Version, "PeekVersion");
        }

        private static void Truncation(byte[] bytes)
        {
            Console.WriteLine($"truncation: every length from 0 to {bytes.Length - 1} bytes");
            var unexpected = 0;
            var accepted = 0;
            string firstUnexpected = null;
            for (var len = 0; len < bytes.Length; len++)
            {
                var cut = new byte[len];
                Buffer.BlockCopy(bytes, 0, cut, 0, len);
                bool ok;
                string error;
                try { ok = AvatarReader.TryRead(cut, out _, out error); }
                catch (Exception e) { ok = false; error = "THREW " + e.GetType().Name; unexpected++; firstUnexpected ??= error; continue; }
                if (ok) accepted++;
                if (!ok && (error == null || error.StartsWith("unexpected", StringComparison.Ordinal))) { unexpected++; firstUnexpected ??= $"length {len}: {error}"; }
            }
            Check(accepted == 0, $"no truncated file is accepted ({accepted} were)");
            Check(unexpected == 0, $"every truncated file fails with a bounds message, not an exception ({unexpected}; first: {firstUnexpected})");
            AvatarReader.TryRead(bytes.Take(bytes.Length / 2).ToArray(), out _, out var sample);
            Console.WriteLine($"  example message at half length: {sample}");
        }

        private static void Corruption(byte[] bytes)
        {
            const int trials = 20000;
            Console.WriteLine($"corruption: {trials} files with 1 to 8 random bytes changed");
            var rnd = new Random(7);
            var unexpected = 0;
            var rejected = 0;
            string firstUnexpected = null;
            for (var t = 0; t < trials; t++)
            {
                var copy = (byte[])bytes.Clone();
                var flips = 1 + rnd.Next(8);
                for (var k = 0; k < flips; k++) copy[rnd.Next(copy.Length)] = (byte)rnd.Next(256);
                try
                {
                    if (!AvatarReader.TryRead(copy, out _, out var error))
                    {
                        rejected++;
                        if (error == null || error.StartsWith("unexpected", StringComparison.Ordinal)) { unexpected++; firstUnexpected ??= error; }
                    }
                }
                catch (Exception e) { unexpected++; firstUnexpected ??= "THREW " + e.GetType().Name + ": " + e.Message; }
            }
            Console.WriteLine($"  {rejected} rejected, {trials - rejected} still valid (changed bytes inside float data or names)");
            Check(unexpected == 0, $"no corrupt file throws or fails outside the bounds checks ({unexpected}; first: {firstUnexpected})");
        }

        private static void WrongVersion(byte[] bytes)
        {
            Console.WriteLine("wrong version:");
            var copy = (byte[])bytes.Clone();
            BitConverter.GetBytes(AvatarFile.Version + 1).CopyTo(copy, 8);
            var ok = AvatarReader.TryRead(copy, out _, out var error);
            Check(!ok && error.Contains("format version " + (AvatarFile.Version + 1)), $"a newer version is refused with its number in the message ({error})");
            Console.WriteLine($"  message: {error}");
            Check(AvatarReader.PeekVersion(copy) == AvatarFile.Version + 1, "PeekVersion reports the file's version");
        }

        private static void WrongMagic(byte[] bytes)
        {
            Console.WriteLine("not a neutral file:");
            var copy = (byte[])bytes.Clone();
            copy[0] = (byte)'U';
            var ok = AvatarReader.TryRead(copy, out _, out var error);
            Check(!ok && error.Contains("NAVATAR"), $"wrong magic is refused ({error})");
            Check(AvatarReader.PeekVersion(copy) == -1, "PeekVersion gives -1 for a foreign file");
            Check(!AvatarReader.TryRead(new byte[0], out _, out _) && !AvatarReader.TryRead(null, out _, out _), "empty and null input are refused");
        }

        private static void BadReferences()
        {
            Console.WriteLine("references that point outside their tables:");
            void Expect(Action<AvatarFile> spoil, string what, string needle)
            {
                var f = Sample();
                spoil(f);
                var ok = AvatarReader.TryRead(Write(f), out _, out var error);
                Check(!ok && error != null && error.Contains(needle), $"{what} is refused ({error})");
            }
            Expect(f => f.Nodes[3].Parent = 3, "a node that is its own parent", "parents must come first");
            Expect(f => f.Renderers[0].Mesh = 9, "a renderer with a missing mesh", "uses mesh 9");
            Expect(f => f.Renderers[0].Bones = new[] { 2, 99 }, "a bone past the nodes", "bone node 99");
            Expect(f => f.Meshes[0].SubMeshes[0].Indices[2] = 7, "an index past the vertices", "index 2 is 7");
            Expect(f => f.Meshes[0].BlendShapes[0].Frames[0].Vertices = new[] { 5, 1 }, "blend vertices out of order", "out of order");
            Expect(f => f.Textures[0].Data = new byte[3], "texture data of the wrong size", "needs");
            Expect(f => f.Materials[0].Normalized.BaseTexture = 5, "a normalized base texture past the table", "normalized description");
            Expect(f => f.Meshes[0].BoneIndices[0] = 7, "a vertex weighted to a bone without a bind pose", "uses bone 7");
            Expect(f => f.Humanoid.Add(new HumanoidEntry { Bone = "Head", Node = 40 }), "a humanoid bone past the nodes", "humanoid bone Head");
            Expect(f => f.Nodes[2].Position[1] = float.NaN, "a NaN node position", "non-finite");
            Expect(f => f.Meshes[0].Positions[4] = float.PositiveInfinity, "an infinite vertex position", "non-finite vertex position");
            Expect(f => f.Renderers[0].BoundsExtents[0] = float.NaN, "NaN renderer bounds", "non-finite bounds");
        }

        private static void TextureSizeRules()
        {
            Console.WriteLine("texture sizes:");
            Check(TextureSizes.Expected("DXT1", 2048, 2048, 12) == 2796216, "DXT1 2048 with 12 mips (the last three mips take a whole block each)");
            Check(TextureSizes.Expected("DXT5", 2048, 2048, 12) == 5592432, "DXT5 2048 with 12 mips");
            Check(TextureSizes.Expected("BC7", 4, 4, 1) == 16, "BC7 one block");
            Check(TextureSizes.Expected("DXT5", 6, 6, 2) == 4 * 16 + 1 * 16, "DXT5 6x6 rounds up to whole blocks per mip");
            Check(TextureSizes.Expected("RGBA32", 4, 2, 3) == 32 + 8 + 4, "RGBA32 4x2 with 3 mips");
            Check(TextureSizes.Expected("RGB24", 3, 3, 1) == 27, "RGB24 without row padding");
            Check(TextureSizes.Expected("ASTC_6x6", 64, 64, 1) == -1, "an unknown format gives -1");
        }

        private static void UnknownChunkIsSkipped(AvatarFile f)
        {
            Console.WriteLine("a chunk this reader does not know:");
            var bytes = Write(f);
            // Insert a chunk "XTRA" with 5 bytes of payload right after the header.
            var extra = new List<byte>();
            extra.AddRange(System.Text.Encoding.ASCII.GetBytes("XTRA"));
            extra.AddRange(BitConverter.GetBytes(5L));
            extra.AddRange(new byte[] { 1, 2, 3, 4, 5 });
            var withExtra = bytes.Take(12).Concat(extra).Concat(bytes.Skip(12)).ToArray();
            var ok = AvatarReader.TryRead(withExtra, out var back, out var error);
            Check(ok && back.Meshes.Count == f.Meshes.Count, $"is skipped ({error})");
        }

        /// <summary>
        /// A file the size of a real avatar: one 60,000-vertex mesh with 120 blend shapes that
        /// each move 4% of it, and twelve DXT5 2048x2048 textures. Prints how long writing and
        /// reading take and how much smaller the sparse blend shapes are than dense ones.
        /// </summary>
        private static void AvatarSized()
        {
            Console.WriteLine("avatar-sized file:");
            const int v = 60000, shapes = 120, textures = 12;
            var rnd = new Random(3);
            float[] R(int n) { var a = new float[n]; for (var i = 0; i < n; i++) a[i] = (float)rnd.NextDouble(); return a; }
            var f = new AvatarFile { Name = "big" };
            f.Nodes.Add(new Node { Name = "root" });
            var m = new MeshData { Name = "Body", VertexCount = v, Positions = R(v * 3), Normals = R(v * 3), Tangents = R(v * 4), BoneIndices = new int[v * 4], BoneWeights = R(v * 4), BindPoses = R(16) };
            m.Uvs[0] = new UvSet { Dimension = 2, Data = R(v * 2) };
            var tris = new int[v * 3];
            for (var i = 0; i < tris.Length; i++) tris[i] = rnd.Next(v);
            m.SubMeshes.Add(new SubMesh { Topology = 0, Indices = tris });
            for (var s = 0; s < shapes; s++)
            {
                var start = rnd.Next(v - v / 25);
                var idx = Enumerable.Range(start, v / 25).ToArray();
                var b = new BlendShape { Name = "shape" + s };
                b.Frames.Add(new BlendFrame { Weight = 100f, Vertices = idx, DeltaPositions = R(idx.Length * 3), DeltaNormals = R(idx.Length * 3) });
                m.BlendShapes.Add(b);
            }
            f.Meshes.Add(m);
            for (var t = 0; t < textures; t++)
                f.Textures.Add(new TextureData { Name = "t" + t, Width = 2048, Height = 2048, MipCount = 12, Format = "DXT5", Data = new byte[TextureSizes.Expected("DXT5", 2048, 2048, 12)] });
            f.Materials.Add(new MaterialData { Name = "m" });
            f.Renderers.Add(new RendererData { Name = "Body", Skinned = true, Node = 0, Mesh = 0, Bones = new[] { 0 }, Materials = new[] { 0 } });

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var bytes = Write(f);
            var writeMs = sw.ElapsedMilliseconds;
            sw.Restart();
            var ok = AvatarReader.TryRead(bytes, out var back, out var error);
            var readMs = sw.ElapsedMilliseconds;
            Check(ok && back.Meshes[0].BlendShapes.Count == shapes, $"reads back ({error})");
            long dense = (long)shapes * v * 2 * 12;
            long sparse = (long)shapes * (v / 25) * (4 + 2 * 12);
            Console.WriteLine($"  {bytes.Length / 1048576.0:F1} MB written in {writeMs} ms, read and checked in {readMs} ms");
            Console.WriteLine($"  blend shapes: {sparse / 1048576.0:F1} MB sparse against {dense / 1048576.0:F1} MB dense");
        }

        // ------------------------------------------------------------ a real file

        private static int Inspect(string path)
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (Exception e) { Console.WriteLine($"cannot read {path}: {e.Message}"); return 2; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!AvatarReader.TryRead(bytes, out var f, out var error))
            {
                Console.WriteLine($"{path}: NOT READ: {error}");
                return 1;
            }
            Console.WriteLine($"{path}: {bytes.Length:N0} bytes, version {AvatarFile.Version}, read in {sw.ElapsedMilliseconds} ms");
            Console.WriteLine($"name `{f.Name}`, exporter `{f.Exporter}`, Unity {f.SourceUnity}, exported {f.ExportedAt}");
            Console.WriteLine($"{f.Nodes.Count} nodes, {f.Humanoid.Count} humanoid bones, {f.Meshes.Count} meshes, {f.Textures.Count} textures, {f.Materials.Count} materials, {f.Renderers.Count} renderers");
            Console.WriteLine($"root scale ({f.Nodes[0].Scale[0]}, {f.Nodes[0].Scale[1]}, {f.Nodes[0].Scale[2]})");
            foreach (var m in f.Meshes)
            {
                var frames = m.BlendShapes.Sum(b => b.Frames.Count);
                var stored = m.BlendShapes.Sum(b => b.Frames.Sum(fr => fr.Vertices.Length));
                Console.WriteLine($"  mesh `{m.Name}`: {m.VertexCount:N0} vertices, {m.SubMeshes.Count} submeshes, {m.BindPoseCount} bind poses, {m.BlendShapes.Count} blend shapes ({frames} frames, {stored:N0} stored vertex deltas of {(long)frames * m.VertexCount:N0})");
            }
            foreach (var t in f.Textures)
                Console.WriteLine($"  texture `{t.Name}`: {t.Format} {t.Width}x{t.Height}, {t.MipCount} mips, {(t.Linear ? "linear" : "sRGB")}, normal packing {t.NormalPacking}, {t.Data.Length:N0} bytes; {t.Note}");
            foreach (var m in f.Materials)
            {
                var n = m.Normalized;
                Console.WriteLine($"  material `{m.Name}`: shader `{m.Shader}`, rule {n.Rule}, base {n.BaseTexture}, tint baked {n.TintBaked}, normal {n.NormalTexture}, emission {n.EmissionTexture}, alpha {n.Alpha} cutoff {n.Cutoff}, cull {n.Cull}; {m.Properties.Count} properties");
            }
            foreach (var r in f.Renderers)
                Console.WriteLine($"  renderer `{r.Name}`: {(r.Skinned ? "skinned" : "static")}, mesh {r.Mesh}, {r.Bones.Length} bones, materials [{string.Join(", ", r.Materials)}]");
            return 0;
        }
    }
}
