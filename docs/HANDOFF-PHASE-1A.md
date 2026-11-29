# Handoff: After the Fall custom avatars, Phase 1a

Written 2026-11-22 for the agent that implements Phase 1a. Read `docs/INVESTIGATION.md` first (plan, conduct rules, recon findings). This file adds what the implementer needs and does not repeat it.

## Goal of this handoff

Build `atf/AvatarProbe`, a MelonLoader mod that draws a simple figure in place of a vanilla player body and follows that body's pose. It uses no asset bundle. Its job is to prove, in one headset session, the things a real avatar depends on. The real avatar (bundle, retargeting) is step B and is blocked on two things described at the end.

## Rules that are not negotiable

- Follow the conduct rules in `docs/INVESTIGATION.md`. In short: local visuals only, nothing sent, no change to anything the game saves or sends, no exception may reach Unity's log (the game uploads errors to Sentry).
- The hub is full of strangers. By default the probe acts on the local player's body only. Acting on other bodies is an opt-in setting meant for a solo mission with AI companions.
- No Harmony patches in this step. Nothing so far has needed one, and no patch has been tried in this game yet.
- No access to Photon, Firebase, Steam networking or any `Vertigo.Networking` type.
- Repo rules in `/CLAUDE.md` at the repo root apply: no AI attribution anywhere. Do not commit and do not push; the owner does both.
- Derive from the game's data. Do not hardcode bone indices, bone counts, heights or one skin's numbers.
- The agent cannot run the game. Everything is verified by the owner in a headset, so the mod must log enough to diagnose a failure from the log alone. Never ask the owner to paste logs; say which file to read.

## Environment

- Game: `C:\games\Steam\steamapps\common\After The Fall` (`/mnt/c/games/...` from WSL). Unity 2021.3.8f1, IL2CPP, URP, Direct3D 11, single-pass instanced stereo, linear colour.
- MelonLoader 0.7.3 is installed and has generated `MelonLoader\Il2CppAssemblies`.
- Build from WSL with `dotnet.exe build -c Release -nologo -v q` in the project folder. The build copies the DLL into the game's `Mods` folder. A locked DLL means the game is running.
- Copy the project layout from `atf/AvatarRecon` (`AvatarRecon.csproj`, and `atf/Directory.Build.props` is picked up automatically). `MelonGame("Vertigo Games", "AfterTheFall")`, author `Foxipso`.
- `atf/AvatarRecon` is the working reference for interop in this game. Reuse `Interop.cs`, `ReconLog.cs` (including its player-name redaction) and `Dump.cs` by linking or copying.
- Static dump: `atf/dump/dump.cs` (52 MB; grep it, never read it whole). `tools/xref.py` and `tools/disasm.py` are hardwired to the other game and need their paths changed before use here.
- Recon transcripts: `UserData\AtfAvatarRecon\recon-*.md` in the game folder. The newest two are the useful ones. They are large; grep for `^## ` to navigate.
- The owner removes `AtfAvatarRecon.dll` or leaves it; the two mods do not conflict. Say in the final report which DLLs are in `Mods`.

## Interop facts already proven in this game

- Namespaces: game types get an `Il2Cpp` prefix (`Il2CppVertigo.Snowbreed`, `Il2CppVertigo.Snowbreed.Client`, `Il2CppVertigo.VR.GpuSkinnedHand`). `UnityEngine.*`, including `UnityEngine.Rendering.Universal`, keeps its name.
- Private fields are reachable as properties (`body.animator`, `body.bindPosesBuffer`, `urp.m_RendererDataList`).
- `UnityEngine.Object.FindObjectsOfType<T>()`, `Resources.FindObjectsOfTypeAll<T>()`, `TryCast<T>()`, `GetComponentsInChildren<T>(true)` and `out` parameters all work.
- A proxy from `GetComponents<Component>()` is typed `Component`. Use `GetIl2CppType().FullName` for the real class name.
- A destroyed Unity object keeps a non-null proxy. Use `Interop.Alive`.
- Use `sharedMesh` and `sharedMaterials`. `mesh` and `materials` make copies on the object.
- Which input backend is live is unknown (both the Input System and the legacy module are present). Do not add hotkeys. Use settings.
- MelonPreferences edited while the game runs are overwritten on quit. For anything the owner should change between or during sessions, read a small text file from `UserData\AtfAvatarProbe\` and re-read it when its timestamp changes.

## What the game gives you

All of this is from `Il2CppVertigo.Snowbreed.PlayerBodyBehaviour` unless noted. Field lists are in `atf/dump/dump.cs`; search `class PlayerBodyBehaviour `.

- A body is one scene-root GameObject named `Male` or `Female` with `MeshFilter`, `MeshRenderer`, `PlayerBodyBehaviour`, `PlayerBodyGenerationDataBehaviour`. No Animator, no bone Transforms.
- `GetBonePosition(int boneIndex, out Vector3 worldPosition, out Quaternion worldRotation)` returns the live pose. `GetLocalBonePosition` returns the local one. Only call them when `IsAnimationInitialized` is true and the object is active.
- Named indices: `HipTransformIndex`, `SpineTransformIndex`, `ChestTransformIndex`, `UpperChestTransformIndex`, `NeckTransformIndex`, `HeadTransformIndex`, `Left/RightEyeTransformIndex`, `Left/RightShoulderTransformIndex`, `Left/RightUpperArmTransformIndex`, `Left/RightElbowTransformIndex`, `Left/RightHandTransformIndex`, `Left/RightUpperLegTransformIndex`, `Left/RightKneeTransformIndex`, `Left/RightFootTransformIndex`, plus roll and secondary indices. `atf/AvatarRecon/BodyRecon.cs` has the table.
- `GenerationDataBehaviour.BoneNames` (38 names such as `Player_F_Hips`) and `GenerationDataBehaviour.RigBoneState` (`localPosition`, `localRotation`, `worldPosition`, `worldRotation` at rest, per bone). The parent of a bone is not stored. It can be derived: a bone's rest world position equals its parent's rest world position plus its own rest local position, when rest rotations are identity. Check that assumption against `worldRotation` before relying on it.
- The rest pose is not a T-pose. The upper arms point sideways and the forearms point forward: `LeftElbow` rests at x = -0.457, z = -0.032 and `LeftHand` at x = -0.463, z = 0.260. Any retargeting has to account for that. This matters for step B, not for the probe.
- The rig has no finger bones and no toes beyond `ToeBase`. Fingers live on the hands (below).
- `RigId` 0 is the female rig, 1 the male. Bodies are scaled per player through the object's Transform (0.97 to 1.0 seen; the game allows 0.9 to 1.1). World poses from `GetBonePosition` already include that scale.
- The vanilla mesh is drawn by the body's `MeshRenderer` with shader `Vertigo/Character/Combined`, which skins in the vertex shader from compute buffers. That shader cannot be used on anything else.
- Every body seen so far is on layer 29 (`RemotePlayerPawn`), the local player's included, but the local body's layer was only read while it was inactive.
- Bodies are switched on and off by the game (`VisibilityRooms` in the hub). An inactive body has `IsAnimationInitialized == false`.
- The local player's body exists as an inactive scene root at the player's feet and is switched on at the hub mirror. The mirror is two cameras, `XRMirrorCamera-LeftEye` and `-RightEye`, driven by `Vertigo.Snowbreed.Client.MirrorBehaviour` with its own `layerMask`.
- Hands are separate: `<player name>/LeftHand|RightHand/Hand_Hierarchy(Clone)/Player_Hand(Clone)` with `GpuSkinnedPosableHandBehaviour` (`FingerBoneMatrices`, 17 per hand), on layer 14. This is the same for the local player. Nothing in the object tree links a hand root to a body. Leave hands alone in this step.
- Local rig: `PlaySpace_OpenVR(Clone)` in the DontDestroyOnLoad scene, holding `Camera (head)` (tagged MainCamera), `Controller (left)` and `Controller (right)`.
- AI companions use the same body class and layer as human players. Nothing found yet tells them apart from the body alone.

## Telling the local body from the others

There is no proven flag. Use this and log the evidence each time:

- The local body's root sits at the player's feet: horizontal distance from `Camera.main` under about 0.5 m, and the head bone (when the body is active) within about 0.3 m of the camera.
- It is inactive almost all the time.
- Log, for every body the probe considers: horizontal distance to the camera, active state, layer, skin name. If two bodies qualify, act on neither and log why.

A better answer probably exists in the pawn and module classes (`SnowbreedPlayerBodyIKModule`, `SnowbreedPlayerBodyController`, `AnimatedPlayerBodyIkView` all hold a `PlayerBodyBehaviour`). Finding it is welcome but not required for the probe.

## The culling mask, as far as it is understood

- Recon read `Camera (head).cullingMask` as `0x00C44000` (layers 14, 18, 22, 23) after loading the hub and a mission. That leaves out layer 29 and the default layer.
- Likely explanation, not confirmed: scenes open in a "void" intro (`HubIntroVoidViewBehaviour`, `SetPlayerCameraCullingMaskCommand`) that narrows the mask, and the mask then returns to `0x27FFFF37`, which includes layer 29. Recon printed each value once per camera, and `0x27FFFF37` had already been printed in the start scene, so the return was never logged.
- The mirror cameras read `0x08000E01` (layers 0, 9, 10, 11, 27) while disabled. That also leaves out 29, so either the mask or the body's layer changes when the mirror is in use.
- The probe must settle this: log the main camera's mask, each enabled mirror camera's mask, and the body's layer every time any of them changes, with a timestamp.
- Until settled, the figure goes on the same layer the vanilla body is on at that moment, re-read whenever the body becomes active.

## What to build: AvatarProbe

A figure made at runtime, one per body the probe acts on:

1. Make one small primitive per named bone and a thin stretched primitive per parent-child pair (hips to spine, upper arm to elbow, and so on). `GameObject.CreatePrimitive` should work; remove the collider it adds immediately. If primitives are unavailable, build a cube mesh in code.
2. Each frame, place the pieces from `GetBonePosition`. Start in `OnLateUpdate`. The game animates bodies in jobs and raises an internal "animation instance updated" event, so a one-frame lag is possible. Log a measure of it: for the local body at the mirror, the distance between the head bone and the camera each second.
3. Material: find a shader already loaded that draws a plain `MeshRenderer` in both eyes. Candidates, in order: `Universal Render Pipeline/Lit`, `Vertigo/PBR/Simple`, `Vertigo/PBR/Base`, `Universal Render Pipeline/Unlit`. `Shader.Find` may fail for shaders not in the always-included list; fall back to `Resources.FindObjectsOfTypeAll<Shader>()` by name. Log which one was used and its keyword state. Give left and right limbs different colours so mirroring and left-right swaps are visible. Make the shader choice a setting so the owner can try another without a rebuild.
4. Layer: the vanilla body's current layer. A setting can override it for the layer experiment.
5. Vanilla mesh: hide it by setting `forceRenderingOff` on the body's `MeshRenderer`, behind a setting that is on by default. Check every tick whether the game undid it and log if it did. Restore it when the probe is switched off, when the figure is destroyed and on quit.
6. Active state: the figure is shown only while its body is active and initialized. Destroy the figure when the body is destroyed. Handle scene changes.
7. Targets, as a setting: `self` (default), `all` (every active body, for a solo mission with AI companions), `off`.
8. A status file or log section that answers, without the owner describing anything: was a figure created, on which layer, with which shader, was the vanilla mesh hidden and did it stay hidden, which camera masks were seen and when, did the body's layer change at the mirror.

Keep the per-frame work small: 16 bodies of about 30 bones is roughly 500 `GetBonePosition` calls a frame in `all` mode. Cache indices. Do not allocate per frame.

## What the owner will test, and what to ask them to look at

Write this into `atf/AvatarProbe/README.md` (version in the title, as the repo's other mod READMEs do):

1. Hub, walk to the mirror: is the figure in the mirror, in both eyes, in place of the body, moving with them? Does anything of the figure show in first person?
2. Solo mission with `all`: do the AI companions show as figures, in both eyes, at any distance, and do they vanish and return correctly?
3. Anything that looks one frame behind.

The owner sits for much of a session and stands at times. Both must work.

## Step B, after the probe: the real avatar, and its two blockers

Not part of this handoff's build. Recorded so the probe's code is shaped for it.

- **Bundles need a Unity 2021.3 editor.** This machine has only 2022.3.22f1, 2022.3.60f1 and 2022.3.62f1. A bundle built by 2022.3 will not load in a 2021.3.8 player. The existing avatar bundles for the other game cannot be reused as files. The exporter (`unity/AvatarExport/Editor/DoEAvatarExporter.cs`) has to run in a 2021.3 project.
- **Shaders need URP.** The other game uses the built-in pipeline, and its avatars use Poiyomi and lilToon built for it. URP does not draw those passes. Options to evaluate: lilToon's URP build in a URP 12 project, `Universal Render Pipeline/Lit`, or rebinding materials at load to shaders the game already has (`Vertigo/Character/Skin`, `Clothing`, `Hair`, `Eye` exist and are presumably for skinned NPCs; unverified).
- **Reusable code:** `src/CustomAvatars/Avatars/AvatarBundle.cs`, `AvatarManifest.cs`, `PoseRetargeter.cs`, `SpringBones.cs`, `HandPoser.cs`. `src/CustomEnemies` already compiles these as linked source through `src/CustomEnemies/Shared/CustomAvatarsShim.cs` and drives a bundle model from another creature's pose. It is the closest existing example of what step B does. Read `src/CustomEnemies/Skins/BundleModel.cs`.
- **Retargeter input:** `PoseRetargeter.Build` takes an `Animator` and reads source bones as Transforms. This game has neither. The planned adapter is a proxy skeleton: one empty Transform per game bone, parented from the derived hierarchy, written each frame from `GetLocalBonePosition`, plus a way to give the retargeter the bone map from the game's named indices instead of from an Animator. The probe's bone table and parent derivation should be written so step B can reuse them.
- **Whether `SkinnedMeshRenderer` draws correctly in this game** is unproven. The game itself uses none on players. If the probe has spare scope, a single skinned quad made in code would answer it early.
