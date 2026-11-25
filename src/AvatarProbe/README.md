# AtfAvatarProbe 0.2.0

A MelonLoader mod for **After the Fall** that draws a simple figure of cubes in place of a vanilla player body and moves it with that body's pose. It uses no asset bundle. Its job is to settle, in one headset session, what a real custom avatar depends on: which layer it must be on, which shader draws it in both eyes, whether the vanilla body can be hidden, and whether the pose lags a frame. This is Phase 1a in `src/README.md`. The task is in `src/HANDOFF-PHASE-1A.md`.

## What it does and does not do

- By default it acts on your own body only. The game keeps your body switched off and switches it on at the hub mirror, so the figure shows in the mirror.
- It reads the pose with `PlayerBodyBehaviour.GetBonePosition` and places one cube per named bone index (`HipTransformIndex`, `LeftElbowTransformIndex` and so on) and one stretched cube per link between them.
- It hides the vanilla mesh by setting `forceRenderingOff` on the body's `MeshRenderer`. This is the only change it makes to a game object. It puts the old value back when the figure is removed, when `hide_vanilla` is turned off, and when the game quits.
- It has no Harmony patches and no hotkeys, and it touches no networking type. Nothing it makes is sent anywhere. Other players see your normal body.
- It subscribes to `RenderPipelineManager.beginCameraRendering` (setting `render_callback`) to read the culling mask each camera really renders with. This is an event subscription, not a patch.
- It measures which loaded shaders really draw (the shader audit, below) and gives the figure the first one that passed. In 0.1.0, `Universal Render Pipeline/Lit` reported `isSupported=True` but drew as the pink error shader, so `isSupported` and a successful `Shader.Find` do not show that a shader draws.

## What 0.1.0 settled (headset session, 2026-11-22)

- The head camera's normal culling mask is `0x27FFFF37`. The void intro narrows it to `0x00C44000`.
- At the mirror the game moves the local body from layer 29 (`RemotePlayerPawn`) to layer 27 (`TextureRender`), which only the mirror cameras draw. A figure on the body's layer was drawn by the mirror cameras. The mirror cameras stay disabled and are rendered on demand.
- The pose moves about 3 mm between LateUpdate and rendering.
- Every runtime-construction step worked, and a `SkinnedMeshRenderer` drew.
- The figure flickered: six figures were created and destroyed. Inactive bodies of other players keep stale positions, and several sat close enough to count as a second local candidate. 0.2.0 never counts an inactive body.

## How the local body is chosen

- A candidate is a body that is active, initialized, and has its head bone within `local_head_radius` of the camera. An inactive or uninitialized body is never a candidate.
- Mirror evidence comes first. A body that is on a layer the mirror draws and the main camera does not (layer 27 in practice), while a mirror camera is rendering, is the local one.
- Once a body is chosen, it is kept while it stays initialized and its head bone stays within twice the radius, or while it has mirror evidence. Only then are the candidates looked at again.
- If two bodies qualify, the one whose head bone is nearer wins, and both are logged.
- If nothing qualifies and the chosen body is only switched off, it stays chosen. Its figure is hidden while the body is off.
- The decision is logged only when it changes.

Colours: **red** is a `Left*` bone, **blue** is a `Right*` bone, **yellow** is a centre bone (hips, spine, neck, head). A **cyan flag** above the head waves from side to side. It is drawn by a `SkinnedMeshRenderer`. It was magenta in 0.1.0, which looks like the error shader. If the whole figure is pink or purple, its shader does not draw and the colours mean nothing.

## Build

`dotnet.exe build -c Release -nologo -v q` in this folder (from WSL) or `dotnet build -c Release` on Windows. The build copies `AtfAvatarProbe.dll` into the game's `Mods` folder. A copy failure means the game is running. Set `ATF_GAME_DIR` if the game is not in `C:\games\Steam\steamapps\common\After The Fall`.

`AtfAvatarRecon.dll` can stay in `Mods`. The two mods do not interact.

## Files

All in `UserData\AtfAvatarProbe\` in the game folder.

| File | What |
|---|---|
| `settings.txt` | Settings. Written with defaults and comments on the first run. Saved changes apply within two seconds, also while the game runs. |
| `status.md` | One page that answers the session's questions. Rewritten every five seconds and on quit. Read this first. |
| `probe-<time>.md` | The full timeline of the session. |
| `*.avatar` | Optional input for the foreign-bundle self-test (below). |

## Settings

| Key | Default | Values |
|---|---|---|
| `targets` | `self` | `self` (your body only), `all` (every body; for a solo mission with AI companions, not the hub), `off` |
| `shader` | `auto` | `auto` uses the first shader in the preference order below that passed the audit on both renderers. If none passed, it uses the first that drew the tint without the checker. Before the audit has run, it tries `Universal Render Pipeline/Lit`, `Vertigo/PBR/Simple`, `Vertigo/PBR/Base`, `Universal Render Pipeline/Unlit`, `Vertigo/Unlit/Color` and skips any the audit saw fail. An exact shader name is always tried first, even if the audit failed it. |
| `layer` | `body` | `body` (the vanilla body's layer at that moment) or 0 to 31 |
| `hide_vanilla` | `on` | `on`, `off` |
| `place` | `lateupdate` | `lateupdate`, or `render` (just before each frame's first camera renders; needs `render_callback = on`) |
| `render_callback` | `on` | `on`, `off`. Turn off if the game crashes right after the log line about subscribing. |
| `skinned_test` | `on` | `on`, `off` (the magenta flag) |
| `self_tests` | `on` | `on`, `off` (the two one-off tests below; the shader audit always runs) |
| `bundle_test` | `off` | `on`, `off`. The foreign-bundle test. Off by default: if the game refuses the bundle, Unity writes an error to its own log, and the game uploads its errors to Sentry. The test file's header says bundle format 8 from Unity 2022.3.62f2, which a 2021.3.8 player is expected to refuse |
| `joint_size` | `0.04` | metres, before the body's own scale |
| `link_width` | `0.015` | metres, before the body's own scale |
| `local_head_radius` | `0.3` | metres. A candidate's head bone must be this close to the camera. The chosen body is kept while its head stays within twice this. (`local_feet_radius` from 0.1.0 is no longer used. If it is still in the file, the log says so.) |

## What to test, and what to look at

The owner sits for much of a session and stands at times. Do each step both ways.

1. **Hub, walk to the mirror.** Is the figure in the mirror, in both eyes, where your body would be, and does it move with you? Do red and blue swap sides compared with your real left and right hands? Does any part of the figure show in first person (look down, look at your hands)?
2. **Solo mission with `targets = all`.** Edit `settings.txt` before the mission or during it. Do the AI companions show as figures, in both eyes, at any distance? Do they vanish and come back correctly when they go out of sight or out of a room?
3. **Anything that looks one frame behind.** Shake your head or wave a hand at the mirror. Does the figure trail behind your hand or head?
4. **The cyan flag** above the figure's head. Is it there in both eyes, and does it wave? If it is there but does not wave, skinning is not working. If it is missing while the cubes show, a `SkinnedMeshRenderer` does not draw.
5. **The self-test quad.** After the first shader audit, a small white-and-blue checkered quad appears 1.2 m in front of you for ten seconds. Its top edge is bent toward you by a blend shape. It appears again for ten seconds beside the first figure that shows (at the mirror). Is it in both eyes? Is it checkered, and is the top bent?
6. **The gallery.** After each shader audit that finds new passing shaders, a row of up to eight quads shows 1.5 m in front of you for 30 seconds. It waits for the void intro to end. Each quad has a white-and-grey checker and its own tint, in this order from left to right: red, orange, yellow, green, cyan, blue, white, grey. Position k has k small cubes under it, and a label above it when the game has a font loaded. `status.md` lists which shader is at which position, under "Gallery". Which positions show the checker and their tint correctly in both eyes? Which look wrong in one eye only, and which are pink, black or missing? The audit camera sees one eye only, so this question is for you.
7. **The figure's colours at the mirror.** With the shader the audit picked (named under "Shader" in `status.md`), are the figure's limbs red and blue and its centre yellow, not pink or purple?

## Reading the log

Read `status.md` first. Its sections:

- **Shader**: which shader was used and why the others were not.
- **Figures**: whether a figure was created, its layer, whether a camera drew it ("drawn now", "first drawn"), whether the vanilla mesh was hidden, and how often the game undid the hiding.
- **Local body**: the current decision with its evidence (head bone distance, layer, mirror evidence), and a short history of every change.
- **Body layer changes**: each change with a timestamp and whether a mirror camera was rendering then.
- **Camera culling masks**: each distinct mask per camera, with the time it was first seen and the phase (`Update`, `LateUpdate`, or `render` for the value at render time). Each mask is written out as a layer list, with `IN` or `OUT` for the body's layer and the figure's layer.
- **Audit**: whether offscreen rendering works, each audit run, and the shaders grouped by result: passed, tint only, failed pink, failed black or nothing drawn, other, and those whose base colour texture is a `Texture2DArray` ("needs an array").
- **Gallery**: each showing, with the shader at each position from left to right.
- **Lag**: the last measurement (see below).
- **Self-tests**: one line per test result.
- **Failures**: each kind of failure with a count. The first of each kind is written in full in the session log.

To find things in `probe-<time>.md`, search for `figure #`, `local body`, `evidence`, `cullingMask`, `layer`, `forceRenderingOff`, `lag,`, `Shader audit`, `gallery`, `Self-test`, `FAILED`.

**The lag line.** While your figure is shown, the log writes one line a second, for example: `head bone 0.110 m from the camera; spread of the head in camera space 3.0 mm against this frame's camera, 14.0 mm against the previous frame's; camera speed 0.40 m/s; head bone moved between LateUpdate and rendering by 0.0 mm`. While the camera moves, the smaller spread tells you which frame the pose belongs to. A smaller spread against the previous frame's camera means the body is one frame behind. A non-zero move between LateUpdate and rendering means the game updates the pose after LateUpdate, and `place = render` should remove that lag.

**The rig section.** The first figure of each rig writes a table of all bones with the parent derived from the rest pose, the fit error, and which named index points at each bone. It also states how many bones the simpler rule (parent world position plus own local position, no rotation) fits. A bone marked `(tie)` had more than one fitting parent.

## Self-tests

Two tests run once per session, after the first shader audit has finished. Each writes its own section in the session log (`Self-test: foreign bundle`, `Self-test: runtime construction`) and a summary line in `status.md`. Neither leaves anything behind.

- **Foreign bundle.** Runs only with `bundle_test = on`. If `UserData\AtfAvatarProbe\` holds any `*.avatar` file, the first by name is loaded with MelonLoader's `Il2CppAssetBundleManager.LoadFromFile`. The log shows the file header (which Unity version built it), whether the bundle loaded, its asset names, and for the first GameObject asset: whether it loads and instantiates (inactive, 5 km below the floor, destroyed right after), its Transforms, renderers, meshes (`vertexCount`, `subMeshCount`, `blendShapeCount`, `bindposes`), materials (shader name, `isSupported`) and textures (name, size, `format`). The bundle is then unloaded with `Unload(true)`. When Unity refuses a bundle it may write its own error line to the game's log, which the game may upload. The mod cannot stop that.
- **Runtime construction.** Builds a skinned, blend-shaped mesh and four textures in code, logging each call on its own line as `ok` or `FAILED`: the `Mesh` setters, `AddBlendShapeFrame`, the `SkinnedMeshRenderer` setup and `SetBlendShapeWeight`, an RGBA32 texture through `LoadRawTextureData`, a PNG through `ImageConversion.LoadImage`, and DXT5 and BC7 textures through `LoadRawTextureData` with zeroed blocks (after `SystemInfo.SupportsTextureFormat` for each). The quad is the one in step 5 above.

## Shader audit

The audit runs a few seconds after each scene settles and has a main camera. It tests only shaders it has not tested before, so the hub adds the shaders the start scene did not have.

- **Candidates.** Loaded shaders (`Resources.FindObjectsOfTypeAll<Shader>()`) whose names start with `Vertigo/PBR/`, `Vertigo/Character/`, `Vertigo/Unlit/`, `Vertigo/SimpleLit/`, `Universal Render Pipeline/` or `Unlit/`, plus `Standard`, `Sprites/Default` and `UI/Default`. Names under `Hidden/` are left out, and so are names containing `Particle`, `VFX` or (other than `UI/Default`) `UI`.
- **Test material.** Each shader gets a material with a 4x4 checker texture and an orange tint. The checker goes on every 2D texture property whose name suggests base colour: `_BaseMap`, `_MainTex`, `_Albedo`, `_AlbedoMap`, or any name containing `Albedo` or `BaseColor`. The tint goes on colour properties named `_BaseColor`, `_Color`, `_MainColor`, `_TintColor`, or containing `Tint`, `BaseColor` or `Albedo`. When the base colour property is a `Texture2DArray`, the shader is noted as "needs an array".
- **Render.** The quad is drawn once by a `MeshRenderer` and once by a `SkinnedMeshRenderer` with one bone. A camera the mod creates renders each into a 32x32 RenderTexture. The camera is disabled, renders on demand, sits 5 km below the floor, and has a culling mask of one layer that no game camera was seen to draw. Each quad's renderer is enabled only for the instant of its render.
- **Classification.** The 16 checker cells are read back and classified as: pass (checker and tint as set), checker with the wrong tint, tint without checker, another colour, error pink, black, or nothing drawn. The quad has no light of its own, so a lit shader can read dark. It still passes if the checker shows.
- **Property list.** For each shader the log lists every property (type, name, texture dimension, flags). It adds one line saying where an avatar's base colour texture, tint, normal map, emission, alpha cutoff, cull mode and blend settings would go.
- **Pacing and cleanup.** One shader is tested every third frame, and a run stops after 90 s. Everything the audit creates is destroyed when the run ends.
- **Fallback.** If `Camera.Render()` into a RenderTexture does not work, the log says so plainly. The gallery then shows the untested candidates eight at a time, for up to four rows.

Preference order for the figure: `Universal Render Pipeline/Lit`, `Universal Render Pipeline/Simple Lit`, `Vertigo/PBR/Simple`, `Vertigo/PBR/Base`, `Vertigo/Character/Skin`, `Vertigo/Character/Clothing`, `Universal Render Pipeline/Unlit`, `Vertigo/Unlit/Base`, `Vertigo/Unlit/Color`, `Standard`, `Sprites/Default`, `UI/Default`, then any other by name. The gallery uses the same order.

## Notes for step B

`BoneTable.cs` does not depend on the figure. `BoneTable.Build` gives bone names, rest pose and the derived `Parent` per bone, which is what a proxy skeleton for the retargeter needs. `NamedBones.Read` gives the game's named indices with their property names as labels, which is the bone map.
