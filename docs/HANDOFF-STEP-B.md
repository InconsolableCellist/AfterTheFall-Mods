# Handoff: After the Fall custom avatars, step B (a real avatar at the mirror)

Written 2026-11-22. Read first, in this order: `/CLAUDE.md`, `docs/INVESTIGATION.md`, `atf/HANDOFF-PHASE-1A.md` (rules, environment and interop facts all still apply), then `atf/AvatarProbe/` (working code for this game: bone table, local-body detection, hiding the vanilla body, figure lifecycle, settings file, logging). This file covers only what is new.

## Why this design

- The game is Unity 2021.3.8. The owner's avatars are exported from Unity 2022.3 VRChat projects, and nobody exporting an avatar will install another Unity. Asset bundles are out.
- AvatarProbe proved that this game lets a mod build a skinned mesh in code: mesh data, bone weights, bind poses, blend shapes, `SkinnedMeshRenderer`, and textures from raw RGBA32, DXT5, BC7 and PNG data all worked (22 of 22 steps).
- So the exporter writes a neutral file in whatever Unity the avatar project uses, and the mod builds the avatar from it at runtime. The format must not depend on a Unity version or on this game. The other game's mod may adopt it later.

## Deliverables

1. **Exporter side** (`unity/AvatarExport/Editor/`): a writer for the neutral file, added beside the existing bundle export without changing what the existing export produces.
2. **`atf/CustomAvatars`**: a MelonLoader mod (`AtfCustomAvatars`, version 0.1.0) that loads a neutral file, builds the avatar, binds its materials to shaders the game has, and shows it in place of the local player's body at the mirror, driven from the game's bone poses.
3. READMEs for both (version in the title for the mod), and a short format description in `atf/FORMAT.md`.

Out of scope: networking of any kind, other players seeing anything, face tracking, spring bones, finger poses, first-person body, hands. Shape the code so those can be added, and do not start them.

## The neutral file

Decide the details yourself and write them down in `atf/FORMAT.md`. Requirements:

- One file per avatar next to the existing `<name>.manifest.json`, which keeps its schema. The manifest's `bundle`/`sha256` handling must not break the other game: add fields, do not repurpose them.
- A version number in the file, checked on load, with a clear log line on mismatch.
- Contents: the transform hierarchy (name, parent, local position, rotation, scale); each renderer (which mesh, bones in order, root bone, material slots, starting blend shape weights, bounds); each mesh (positions, normals, tangents, up to four UV sets, vertex colours, up to four bone weights per vertex, bind poses, submeshes with their index data and topology, blend shapes with every frame); each texture; each material.
- Blend shape deltas are mostly zero. Store them sparsely. An avatar here has around a hundred shapes on a mesh of tens of thousands of vertices.
- Textures: store GPU-ready data with format, size, mip count and the linear/sRGB flag, so the mod can call `LoadRawTextureData` and never decode an image at load. DXT1, DXT5, BC7, BC5 and BC4 are all fine on this PC-only target; check `SystemInfo.SupportsTextureFormat` at load and log a clear line for anything unsupported. Crunch-compressed and non-readable source textures need handling in the editor (copy through a readable texture, recompress if needed). Normal maps must keep their meaning (note how Unity packs them per platform).
- Materials: store the source shader's name, every property with its value (floats, colours, vectors, texture references with scale and offset), keywords and render queue. Also store a small normalized description that a game-specific binder can use without knowing the source shader: base colour texture, tint, normal map, emission texture and colour, alpha mode (opaque, cutout, blend) and cutoff, cull mode. Fill that description from Poiyomi, lilToon and Standard property names; record which rule matched.
- No Unity object serialization, no type names that only one Unity version understands.
- Reading must be safe on bad input: a truncated or corrupt file produces one clear log line and no avatar, never an exception out of the loader.
- Reading the file and decoding its tables may happen off the main thread. Unity objects are created on the main thread. Spread creation over frames if it would otherwise hitch for more than a few milliseconds per frame in VR; log how long each stage took.

The existing exporter (`unity/AvatarExport/Editor/DoEAvatarExporter.cs`) already clones the avatar, bakes VRCFury armature links (`ArmatureLinker.cs`), strips VRChat components and writes the manifest. Write the neutral file from that same prepared clone, at the point where the bundle is built today. Put the writer in a new file and keep the hook in the exporter small. Keep the existing menu items working and add one for the neutral file.

### Exporter practicalities

- The exporter exists twice. Unity compiles a copy inside the owner's avatar project, not the repo's. Read `/home/user/.claude/projects/-mnt-c-git-DoE-mod/memory/exporter-lives-in-two-places.md` for the path, the copy rule (never overwrite `.meta` files) and a way to compile-check editor scripts without opening Unity. Compile-check your changes that way. After that passes, copy the changed and new `.cs` files into the project copy.
- Also read, in the same folder, `armature-link-scale-factor.md` and `prefab-root-scale.md`. Both describe real avatars that broke an earlier assumption about scale. The neutral file must carry the hierarchy's scales as they are.
- You cannot run the export. The owner runs the menu item in Unity. So the writer must log a report (counts, sizes, per-texture format decisions, anything skipped and why) to the existing export report, and the README must say exactly what to click and where the file lands and where to copy it.
- The owner's existing exports are in `C:\Games\Steam\steamapps\common\Dungeons of Eternity\UserData\CustomAvatars\Avatars\` (`*.manifest.json` beside `*.avatar`). Read a manifest to see real values.

## Building the avatar in the game

- Avatar files live in `UserData\AtfCustomAvatars\Avatars\`. A settings text file (same mechanism as AvatarProbe's) names the avatar to wear.
- Linked or copied source: reuse `AvatarProbe`'s `BoneTable.cs`, `Interop.cs`, the log class with its name redaction, the settings reader, the local-body decision in `Bodies.cs` and the hide/restore of the vanilla renderer. Copy rather than link if you need to change them, and leave AvatarProbe building.
- The manifest reader in `src/CustomAvatars/Avatars/AvatarManifest.cs` can be linked as source (see how `src/CustomEnemies/CustomEnemies.csproj` links it with a shim). Do not edit anything under `src/`.

### Layer, visibility, lifetime (all measured in the probe sessions)

- At the mirror the local body is on layer 27 (`TextureRender`) and only the mirror cameras draw it. The avatar's renderers go on the body's current layer, re-read when the body becomes active. Do not hardcode 27.
- The body is switched on and off by the game. The avatar is shown only while the body is active and initialized, and hidden (not destroyed) otherwise.
- `forceRenderingOff` on the body's `MeshRenderer` hides the vanilla mesh and the game does not undo it. Restore it when the avatar is removed, when the mod is switched off and on quit.
- Poses read in `OnLateUpdate` were within about 1 to 3 mm of the poses at render. Use `OnLateUpdate`.
- Default target is the local body only. A setting `targets = all` applies the avatar to every active body, for a solo mission with AI companions. Building one avatar per body from the same file should share meshes, textures and materials.

### Shaders: what the game offers

`Universal Render Pipeline/Lit` is a one-pass stub that draws error pink. `Shader.Find` returning a shader and `isSupported` being true do not show that it draws. Only the game's own shaders are usable. The owner looked at a gallery of skinned quads, each with a checker texture on the base texture property and a tint on any colour property. Their notes, matched to the gallery order in the probe's `status.md`:

| Shader | What the owner saw | Base texture | Notes |
|---|---|---|---|
| `Vertigo/Character/Skin` | checker, grey and black | `_MainTex` | Draws lit on a skinned mesh. No tint property. Has `_ONNR`, expression maps and `_AlphaCutoff` |
| `Vertigo/Character/Eye` | checker, whitish and black | `_Albedo` | `_NormalIris`, a cubemap |
| `Vertigo/SimpleLit/Albedo` | checker | `_Albedo` | Simplest lit candidate |
| `Vertigo/PBR/Hand` | yellow textured stripes | `_Albedo` | Probably drew texture and reacted to the orange tint (`_PlayerColor`?) |
| `Vertigo/Unlit/MuzzleFlash` | checker, white and black | see log | Unlit, probably additive |
| `Vertigo/Unlit/Tutorial` | orange, translucent | see log | Tint works, blended |
| `Vertigo/PBR/Glass_Transparent` | translucent grey | see log | Blended |
| `Vertigo/Character/Hair` | black | `_Albedo` | Queue 3000, `_Transparent`. Black may be a missing `_ONNR` or lighting, not a failure |
| `Vertigo/Character/Background_Characters` | black | see log | Same caveat |
| `Vertigo/PBR/Gun`, `Emission`, `AmmoPouch` | grey, cyan, whitish | see log | Drew something |
| `Universal Render Pipeline/Lit` | purple | | Broken, never use |

The first gallery row (`Vertigo/PBR/Base`, `Vertigo/Character/Clothing`, `Vertigo/Unlit/Color`, `Standard`, `Sprites/Default`, `UI/Default`) was shown during loading and the owner did not see it. Those are unknown, not failed. Array shaders (`*_Array`, `Vertigo/Character/Combined`) need `Texture2DArray` inputs.

Full property lists for all 56 candidates are in the game folder at `UserData\AtfAvatarProbe\probe-20261122-194031.md` (grep for the shader name followed by `properties`).

What this means for the binder:

- Start with a small table from the normalized material description to a game shader and its property names: opaque and cutout to `Vertigo/Character/Skin` by default, with `Vertigo/SimpleLit/Albedo` as the plain fallback. Make the table data in a text file the owner can edit without a rebuild, per material name and as defaults, because shader behaviour here is learned by trying.
- These shaders have no tint. Where a source material has a tint that is not white, bake it into the texture at export time, or note in the log that it was dropped. Prefer baking in the exporter and recording it in the normalized description.
- `_ONNR` is a packed map. Its exact channel layout is not known (the name suggests occlusion, two normal channels and roughness). Left unset, a material may render black or flat. Give it a neutral texture built in code first (try mid-grey normal channels, full occlusion, medium roughness), make the four channel values a setting, and log what was used. Getting real normal maps into `_ONNR` is a later step.
- Set every float the shader has to a sane default explicitly and log the final property values per material, so a wrong look can be diagnosed from the log.
- Blended materials are uncertain. Map them to cutout for now and log it.

One known mistake to fix if you reuse the probe's shader audit: it decided offscreen rendering did not work because the clear colour (0, 0.5, 0) read back as (0, 0.22, 0). That is the same colour in linear space (0.5 sRGB is 0.214 linear). Offscreen rendering works. The check has to compare in the render texture's colour space. A working audit that renders each avatar material on a quad and logs the average colour would let the owner's next session report facts rather than impressions. It is optional here; if you include it, keep the rig on a layer no game camera draws and place it near the player so lit shaders get the scene's real lighting.

### Driving the avatar from the game's pose

- Source: `PlayerBodyBehaviour.GetBonePosition` for world poses, `GetLocalBonePosition` for local ones, the named bone indices, and `BoneTable`'s derived parents. `BoneTable` in the probe fits all 37 non-root bones with zero error using rotated rest poses; ties between `Knee` and `Leg` bones (same rest position) are expected.
- Target: the avatar's bones, identified by the manifest's `rig.humanoidBones` map (humanoid bone name to transform path). There is no Unity `Avatar` asset and no humanoid `Animator` on either side.
- Read `src/CustomAvatars/Avatars/PoseRetargeter.cs` and `src/CustomEnemies/Skins/BundleModel.cs` to see how the other game maps one rig's pose onto another: per-bone rest rotations captured once, world-space deltas applied each frame, hips position scaled. That code takes Transforms and an `Animator`. Here, either write a retargeter that works from bone poses directly, or build a proxy skeleton of empty Transforms from `BoneTable` and feed a copy of that retargeter. Choose whichever is less code to get right, and say which in the README.
- The two rest poses differ and this is the main risk. The game rig rests with upper arms out sideways and forearms pointing forward (not a T-pose). VRChat avatars are exported in a T-pose or near it; check the exporter and manifests for what is guaranteed. A world-space delta retarget needs both rigs in the same reference pose. Build that reference pose for the game rig from data: for each limb, the rest direction of a bone is the direction from its rest position to its child's rest position, and the avatar's rest directions come from its own hierarchy. Align per bone by direction (and a second axis where the data gives one, such as the hand's palm or the foot's forward) rather than assuming either rig's bone axes. The game exposes `RigBoneState.worldRotation` and `worldPosition` at rest for every bone.
- The game rig has roll (twist) bones and "secondary" elbow and knee indices. The humanoid bones to drive are hips, spine, chest, upper chest, neck, head, shoulders, upper arms, lower arms, hands, upper legs, lower legs, feet. Read the forearm's twist from the game's hand rotation, not from the roll bones, unless the avatar has matching twist bones.
- The game rig has no fingers, toes or jaw to copy. Leave the avatar's fingers in their rest pose. Eye bones exist in the game rig; copying them is optional.
- Scale: bodies are scaled per player (0.97 to 1.06 seen, and it changed during a session). Size the avatar so its head height matches the game body's head height at the body's current scale, using the manifest's rig measurements and the game rig's rest pose. Respect a prefab root scale already present in the avatar's hierarchy: multiply, never overwrite. Never change the game body's scale.
- Proportions differ between the game rig and an avatar (the owner's avatars include digitigrade ones). The first version may copy rotations and place the hips; hands and feet will then not land exactly where the game's do. Log the miss distances for both hands and both feet once a second while the avatar is shown, so the next step (IK to the game's hand and foot positions) starts from numbers.

## What the log and status file must answer after one session

The owner tests in a headset, sits most of the time and stands at times, and cannot describe details. They will walk to the hub mirror, move their arms, look around and crouch. From the log alone it must be possible to tell:

- whether the file loaded, its version, counts and sizes, and how long each stage took;
- every texture: format, size, whether the format was supported;
- every material: the source shader, the game shader chosen and why, every property set;
- every humanoid bone: found or missing on each side, and the rest-pose alignment used;
- the scale applied and the numbers it came from;
- whether the avatar was shown, on which layer, whether it was drawn by a camera, and whether the vanilla mesh stayed hidden;
- hand and foot miss distances, and the largest per-bone rotation difference from the game pose, sampled once a second;
- any failure, in full, once.

Write a one-page `status.md` as the probe does. Never ask the owner to paste a log.

## Rules, repeated because they matter

- Local visuals only. No networking types, no Harmony patches, no hotkeys. Nothing may reach Unity's log.
- The only writes to game objects are `forceRenderingOff` on a body's `MeshRenderer`, restored afterwards. Everything else the mod touches is its own.
- No AI attribution anywhere. Do not commit, do not push.
- Do not edit anything under `src/`. You may edit `unity/AvatarExport/Editor/` (additively) and copy those files into the owner's Unity project copy as described above. Everything else you write goes under `atf/`.
- Derive from data. No hardcoded bone indices, layer numbers, heights or one avatar's values.
- Build with `dotnet.exe build -c Release -nologo -v q`, zero errors and zero warnings. The game cannot be run by you. In the final report, mark what is verified by compilation only, list every assumption the headset session has to confirm, and state plainly anything in this handoff that turned out wrong.
- Leave `AtfAvatarProbe.dll` and `AtfAvatarRecon.dll` in the game's `Mods` folder alone, but note in the README that the probe and this mod both hide the local body and should not run together; make this mod log a clear line if it sees the probe loaded.
