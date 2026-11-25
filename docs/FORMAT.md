# Neutral avatar file, format version 1

A `<name>.navatar` file holds one avatar as plain data: hierarchy, meshes, textures, materials and renderers. It does not depend on a Unity version or on a game. The exporter writes it from Unity 2022.3 (`unity/AvatarExport/Editor/NeutralAvatarWriter.cs`), and the After the Fall mod reads it in a 2021.3 player (`src/CustomAvatars` in this repo). Both use the same code for the layout, `NeutralAvatarFormat.cs` (in the DoE-mod repo at `unity/AvatarExport/Editor/`, copied here to `shared/`), which has no UnityEngine types. `src/FormatTest` checks it from a console.

The file sits beside `<name>.manifest.json`. The manifest keeps its schema. The exporter adds one object, `neutral`, with `file`, `formatVersion`, `sha256`, `bytes` and counts. The bundle's `bundle` and `sha256` fields are unchanged.

## Layout

Everything is little-endian. A string is an int32 byte count and UTF-8 bytes. An array is an int32 element count (`-1` for none) and the elements. A float is 32-bit IEEE.

```
header   8 bytes  "NAVATAR" and a zero byte
         int32    format version (1)
chunks   repeated until the END chunk:
         4 bytes  ASCII tag
         int64    payload length
         payload
```

A reader skips a chunk whose tag it does not know. A change that an old reader would misread raises the version, and a reader refuses any version but its own.

| Tag | Count | Payload |
|---|---|---|
| `INFO` | 1 | name, exporter, source Unity version, export time (ISO 8601). Four strings |
| `HUMN` | 1 | int32 count, then per entry: humanoid bone name (Unity `HumanBodyBones` name), int32 node index |
| `NODE` | 1 | int32 count, then per node: name, int32 parent, position (3 floats), rotation (x, y, z, w), scale (3 floats), bool active |
| `MESH` | one per mesh | see below |
| `TEXR` | one per texture | see below |
| `MATL` | one per material | see below |
| `RNDR` | 1 | int32 count, then per renderer: see below |
| `END ` | 1 | empty |

Meshes, textures and materials are numbered in the order their chunks appear.

### Nodes

Depth first: a node's parent always has a lower index, and node 0 is the avatar's root with parent -1. Transforms are local to the parent. The root keeps its scale exactly as the avatar had it in the scene (an inch or centimetre rig carries a compensating factor there), but its position and rotation are written as zero. Every other scale in the hierarchy is written as it is, including the x100 of a garment armature (see the memory note on armature link scale).

### MESH

```
name, int32 vertexCount
float[] positions (3 per vertex), normals (3 or none), tangents (4 or none)
4 times: int32 UV dimension (0 = no set, else 2 to 4), and if not 0: float[] data
byte[]  colours (RGBA8, 4 per vertex, or none)
int32[] bone indices (4 per vertex, or none)
float[] bone weights (4 per vertex, or none)
float[] bind poses (16 per bone, row major: m00 m01 m02 m03 m10 ...)
int32 submesh count, then per submesh: int32 topology (UnityEngine.MeshTopology), int32[] indices
bounds centre (3 floats), bounds extents (3 floats)
int32 blend shape count, then per shape:
    name, int32 frame count, then per frame:
        float weight, int32[] vertices, float[] position deltas,
        float[] normal deltas (or none), float[] tangent deltas (or none)
```

- Indices are absolute (any base vertex is already applied).
- Bone weights are the four strongest per vertex, as `Mesh.boneWeights` gives them. A zero weight may name bone 0.
- Blend shapes are sparse. A frame lists, in ascending order, only the vertices it moves (any delta component above 1e-7), with 3 floats per listed vertex for each delta array. A frame whose normal or tangent deltas are all zero stores none. An avatar with a hundred shapes on a 60,000-vertex mesh, each moving 4% of it, stores about 8 MB instead of 165 MB.

### TEXR

```
name, int32 width, int32 height, int32 mip count
string format, bool linear, string normal packing
int32 wrap mode (UnityEngine.TextureWrapMode), int32 filter mode, int32 aniso level
string note
byte[] data
```

- The data is GPU-ready: every mip level, largest first, exactly what `Texture2D.GetRawTextureData` returns and `LoadRawTextureData` expects. The reader never decodes an image.
- `format` is a `UnityEngine.TextureFormat` name. The exporter writes `DXT1`, `DXT5`, `BC4`, `BC5`, `BC7`, `RGBA32`, `ARGB32`, `BGRA32`, `RGB24`, `R8`, `Alpha8` or `RG16`. The reader checks the data length against the format: block formats take whole 4x4 blocks per mip (8 bytes for DXT1 and BC4, 16 for DXT5, BC5 and BC7), so mips smaller than a block still take one block.
- `linear` is true for data such as normal maps and masks, false for sRGB colour.
- `normal packing` says how a normal map stores x and y: `none` (not a normal map), `ag` (x in alpha, y in green: Unity's DXT5nm layout on Windows), `rg` (x and y in red and green: BC5), `rgb` (x, y, z in red, green, blue).
- `note` says what the exporter did: "copied as stored", or how it went through a readable copy and what it was compressed to. For the logs only.

### MATL

```
name, shader name, int32 render queue
int32 keyword count, keywords (strings)
int32 property count, then per property:
    name, int32 type (0 Color, 1 Vector, 2 Float, 3 Range, 4 Texture, 5 Int; as ShaderPropertyType)
    value (4 floats: x for Float, Range and Int; r g b a for Color, as stored on the material; x y z w for Vector)
    int32 texture index (-1 when not a texture, unset, or not stored)
    texture name (empty when unset)
    scale and offset (4 floats: scale x, scale y, offset x, offset y)
normalized description:
    rule (string)
    int32 base texture, base scale and offset (4 floats), base colour (4 floats, sRGB), bool tint baked
    int32 normal texture, float normal scale
    int32 emission texture, emission colour (4 floats, linear, may exceed 1)
    int32 alpha mode (0 opaque, 1 cutout, 2 blend), float cutoff
    int32 cull mode (0 off, 1 front, 2 back, as UnityEngine.Rendering.CullMode)
    notes (string)
```

The property list is every property of the source shader with its value. Only textures that the normalized description uses are stored. Other texture properties keep their texture's name with index -1.

The normalized description lets a game-specific binder work without knowing the source shader. The exporter fills it by one of these rules, recorded in `rule`:

| Rule | Shader names | Base | Tint | Normal | Emission on when | Alpha | Cull |
|---|---|---|---|---|---|---|---|
| `poiyomi` | containing "poiyomi" | `_MainTex` | `_Color` | `_BumpMap`, `_BumpScale` | `_EnableEmission` = 1; colour `_EmissionColor` x `_EmissionStrength`, texture `_EmissionMap` | render queue and `_DstBlend` | `_Cull` |
| `liltoon` | containing "liltoon" | `_MainTex` | `_Color` | `_BumpMap` when `_UseBumpMap` = 1 | `_UseEmission` = 1 | "Cutout" or "Trans" in the shader name, else render queue | `_Cull` |
| `standard` | `Standard`, `Standard (Specular setup)` | `_MainTex` | `_Color` | `_BumpMap` | keyword `_EMISSION` | `_Mode` (0 opaque, 1 cutout, 2 and 3 blend) | back |
| `generic` | anything else | first of `_MainTex`, `_BaseMap`, `_BaseColorMap`, `_Albedo`, `_AlbedoMap` | first of `_Color`, `_BaseColor`, `_TintColor` | `_BumpMap` or `_NormalMap` | `_EmissionColor` exists | render queue and `_DstBlend` | `_Cull` or `_CullMode`, else back |

"Render queue and `_DstBlend`" means: blend when the queue is 2900 or more or `_DstBlend` is not zero, cutout when the queue is 2400 or more or the keyword `_ALPHATEST_ON` is on, opaque otherwise. The cutoff is `_Cutoff` (also `_AlphaCutoff` for `generic`), 0.5 when absent.

A tint that is not white is baked: the exporter multiplies the base texture by it (in linear space for an sRGB texture) and stores that copy as the base texture, with `tint baked` true. A tint without a base texture becomes a 4x4 texture of that colour. The base colour field keeps the original tint either way.

### RNDR entry

```
name, bool skinned, bool enabled, int32 node, int32 mesh
int32[] bones (node index per bind pose; -1 for an empty slot), int32 root bone (-1 for none)
int32[] materials (material index per submesh slot; -1 for an empty slot)
float[] starting blend shape weights (0 to 100, one per shape of the mesh)
bounds centre (3 floats), bounds extents (3 floats)
```

For a skinned renderer the bounds are `SkinnedMeshRenderer.localBounds`, relative to the root bone (or to the renderer's own node when there is none). For a static renderer (a `MeshRenderer` with a `MeshFilter` on the same node) they are the mesh's bounds. Inactive objects and disabled renderers are not exported.

## Reading

A reader must not trust any count. `AvatarReader.TryRead` checks each length against the bytes left in its chunk, then cross-checks the whole file: parents before children, every index inside its table, index buffers inside the vertex count, blend shape vertex lists ascending and in range, texture data the exact size for its format, finite transforms, positions and bounds. A truncated or corrupt file gives `false` and one message that names the chunk and what is wrong. It never throws. `src/FormatTest` tries every truncation of a sample file and 20,000 randomly corrupted copies.

## What the exporter does to textures

- A texture that is readable, not crunch-compressed and in one of the formats above is copied as stored.
- Anything else goes through a readable copy: the texture is blitted into a render texture of the same colour space (sRGB into sRGB, linear into linear, so stored values do not change), read back, tinted if needed, mips rebuilt with a box filter, and compressed with `EditorUtility.CompressTexture`. Crunched DXT1 and DXT5 become DXT1 and DXT5, BC4, BC5 and BC7 stay what they were, other formats become DXT5 with alpha or DXT1 without. A normal map keeps its packing, because the blit copies channels as they are.
- Cubemaps, texture arrays and render textures are not stored, and the export report says so.
