# Handoff: After the Fall custom avatars, step C (first-person avatar and avatar hands)

Written 2026-11-22. Read first: `/CLAUDE.md`, `docs/INVESTIGATION.md`, `atf/HANDOFF-STEP-B.md`, `atf/CustomAvatars/README.md` and the code in `atf/CustomAvatars/`. This file covers only what is new. You are extending `AtfCustomAvatars` from 0.1.0 to 0.2.0.

## Where things stand (headset session, 2026-11-22 20:47)

Step B works. The owner exported `Rex_Quest_12_No_Feathers_Modified_FurCheeks.navatar` (31.6 MB) and saw the avatar in the hub mirror, correctly posed, with acceptable shading from `Vertigo/Character/Skin`. From `UserData\AtfCustomAvatars\status.md` and `session-20261122-204655.md` in the game folder:

- No failures. 16 textures, 3 meshes (59,242 vertices, 296 blend shapes), 7 materials. The build took 1009 ms of main-thread time over 174 frames. The longest frame was 47.8 ms, and the blend shapes of one mesh took 915 ms.
- The "game rotation check" was 0.1 to 0.3 degrees in a normal pose, so `GetBonePosition` rotations and `RigBoneState` rest rotations share a convention. It rose to 5.7 degrees at the chest for a while, with the head miss at 0.127 m. Find out from the log what the body was doing then.
- Miss to the game's bones: hands 0.02 to 0.08 m, feet 0.06 to 0.09 m, head 0.01 to 0.04 m.
- The body's scale changed during the session, from 1.06 to 1.1 and then down in steps to 0.925, while the owner stood and sat at the mirror. The avatar followed.
- The owner's note: in first person the game's gloved hands are still shown, and in the mirror the avatar's hands sit a few inches lower than the gloves.

## What the owner wants from this step

1. The avatar's own hands replace the game's gloves in first person, lined up well enough to handle weapons comfortably.
2. The avatar's body is visible when the owner looks down, as in the Dungeons of Eternity mod.

Networking and face tracking come later and are out of scope. Do not start them.

## Facts for this step

From the static dump (`atf/dump/dump.cs`, 52 MB, grep only) and the recon transcripts in the game's `UserData\AtfAvatarRecon\`. None of the hand facts below has been exercised at runtime by a mod yet, so treat method behaviour as unproven and log what you observe.

### The local body is not available in first person

The local player's `PlayerBodyBehaviour` is inactive outside the mirror, with `IsAnimationInitialized == false` and stale poses. Do not activate it and do not call its pose methods while it is inactive. The first-person avatar is driven by the mod's own IK from the head camera and the two hands.

`LocalPlayerRendererBehaviour` (namespace `Vertigo.Snowbreed.Client`) is the game's class for the mirror switch. It has `mirrorOnlyRenderLayer` and `hideInMirrorRenderLayer`. Read both at runtime and log them. They are the authoritative layer numbers for "only the mirror draws this" and "the mirror does not draw this".

### Hands

- Each player has a scene root named after the player with `LeftHand` and `RightHand` children. Under each is `Hand_Hierarchy(Clone)` with `Vertigo.Snowbreed.HandBehaviour`, and under that `Player_Hand(Clone)` with `Vertigo.VR.GpuSkinnedHand.GpuSkinnedPosableHandBehaviour`. All on layer 14 (`PlayerPawn`). The local player's hands have the same layout as a remote player's and are not under the camera rig.
- The local rig is `PlaySpace_OpenVR(Clone)` in the DontDestroyOnLoad scene, holding `Camera (head)` and the two controllers.
- Nothing in the object tree says which hands are the local player's. Decide it from data: the pair of hands that stays closest to the local rig's controllers over time, with hysteresis as in `Bodies.cs`. `PosableHandBehaviour.IsLeftHand` gives the side. Log the decision and its evidence.
- Gloves are not drawn by a `Renderer`. `HandsManager.OnRenderHands()` queues every visible hand into a `GpuSkinnedHandRender` (subclasses `HandFadeRenderer`, `HandOutlineRenderer`), which draws instanced meshes from compute buffers. `forceRenderingOff` cannot hide a glove.
- `PosableHandBehaviour` has `AddHandHiddenBlocker(object)`, `RemoveHandHiddenBlocker(object)` and `ShouldHideHand()`. `GpuSkinnedPosableHandBehaviour.IsVisible` and `HandBehaviour.IsHandHidden` report the result. This is the game's own switch for hiding a hand and is the first choice for hiding the gloves. What else it affects is not known. See "Hiding the gloves" below.
- Finger pose: `GpuSkinnedPosableHandBehaviour.FingerBoneMatrices` is a `NativeArray<float4x4>` with 17 entries per hand. Its space is not known (hand-local or world, with or without bind poses). The wrist is bone index 1 (`SnowbreedAttachHandsToArmsPlayerBodyModule.posableHandWristBoneIndex`).
- The hand's static data is a `GpuSkinnedPosableHandScriptable`: `Mesh`, `Material`, `Bindposes`, `DefaultPose` (position and rotation per bone), `FingerParentIndices`, `FingerCount`, `VertexSkinningData`. `HandsManager` holds `defaultLocalHand` and `defaultRemoteHand`. Find a route to the config for the local hands that does not need a non-MonoBehaviour game system; `Resources.FindObjectsOfTypeAll` on the scriptable type is one.
- `HandBehaviour` exposes `HandCenter`, `PosableHandBehaviourPosition`, `PosableHandBehaviourRotation`, `PosableHandBehaviour`, `FadeFraction`, `IsHandTransitioning`.
- At the mirror the game attaches hands to the body's arms (`SnowbreedAttachHandsToArmsPlayerBodyModule`, `AttachHandToCharacterArm`).

### Cameras and layers

- `Camera (head)` draws mask `0x27FFFF37` in normal play, which includes layers 14 and 29 and excludes 27. The mirror cameras draw `0x08000E01` (layers 0, 9, 10, 11, 27).
- So an object on the local hands' layer is seen in first person and not in the mirror, and an object on the body's mirror layer is seen only in the mirror. Read the layers from the game's objects at runtime, as step B does.

## What to build

### 1. A first-person avatar instance

- A second instance of the avatar for the local player, sharing meshes, textures and materials with the mirror instance. It is shown whenever local hands and the head camera exist, in the hub and in missions. It sits on the local hands' layer.
- The mirror instance stays as it is, driven by the game's body pose on the body's layer, so the mirror keeps showing the game's own idea of the pose.
- The head must not block the view. Read how the Dungeons of Eternity mod does this in `src/CustomAvatars/Avatars/AvatarSwapper.cs` and do the same or better. Hair, ears and muzzle attached under the head must go with it. Log the head camera's near clip plane.
- Shadows off. No colliders, no rigidbodies, nothing the game's physics or raycasts can hit. Check the layer collision question: a Transform-only hierarchy with renderers has no physics presence, keep it that way.

### 2. Body IK from head and hands

- Inputs: the head camera's pose, the two local hands' wrist poses, and the floor height. Outputs: the avatar's spine, arms and legs.
- Read the Dungeons of Eternity mod's solvers before writing anything: `src/CustomAvatars/Avatars/ArmIK.cs`, `LegIK.cs`, `WalkState.cs`, `FloorProbe.cs`, and how `AvatarSwapper.cs` drives them. They work on avatar Transforms and were tuned over many headset sessions. Copy what applies into `atf/CustomAvatars` (do not link, do not edit `src/`), and say in the README what you copied and what you changed. Read the memory notes `arm-miss-investigation.md`, `wrist-offset-is-per-rig.md`, `bow-draw-hand-snap.md`, `leg-knee-roll-fix.md`, `never-resize-the-player.md` and `build-for-every-avatar-not-just-this-one.md` in `/home/user/.claude/projects/-mnt-c-git-DoE-mod/memory/` first. Each records a failure that cost a session.
- The owner plays seated most of the time and stands at times. The game keeps its own body scale (0.925 to 1.1 seen in one session, changing as the owner stood and sat). The first-person avatar must stay plausible in both cases: hips under the head, feet on the floor, knees bending when the head is low, never legs through the floor or a stretched torso. Find what the game uses as the floor for the local player (the play space root, the pawn, or the inactive local body's root) and log the candidates' heights so the choice can be checked from the log.
- Scale: the first-person avatar's scale should match the mirror instance's when both exist. When the body is inactive, read what is still valid from it (its Transform scale is the game's body scale; check whether it stays current while inactive and log it), and fall back to the head height above the floor. Never write a scale to anything of the game's.
- Arms: the wrist reaches the hand target exactly when it is within reach. When it is out of reach, the arm points at it and the miss is logged. Elbow placement follows the copied solver.
- Legs: simple and stable beats clever. Feet under the hips on the floor, following turns without sliding every frame. Use what `LegIK.cs` and `WalkState.cs` already do.

### 3. Avatar hands in place of the gloves

- The avatar's wrist bone goes where the game's hand is. Work out from the hand config (`DefaultPose`, `Bindposes`, `FingerParentIndices`) and `FingerBoneMatrices` where the glove's wrist, palm and each finger chain are, in world space. Derive the mapping from geometry: which chain is the thumb, which the index and so on, from the chains' positions across the palm and the side of the hand. No hardcoded bone indices beyond the game's own named constant for the wrist.
- Align the avatar's hand to the glove by direction, as step B aligns limbs: wrist to middle-finger base gives the hand's forward, the spread of the finger bases gives the palm plane. The owner's avatar has paws that differ from the glove in size and shape. Line up the grip, meaning the palm and the finger bases, not the wrist joint, when the two cannot both fit, and make that choice a setting (`hand_anchor = palm | wrist`).
- Fingers: apply each glove finger bone's rotation relative to its rest pose onto the matching avatar finger bone, in the aligned frame. The manifest's `rig.humanoidBones` names the avatar's finger bones. A finger the avatar lacks is skipped. Read `src/CustomAvatars/Avatars/HandPoser.cs` for how the other game's mod handles differing finger axes.
- A setting `hand_fit = off | scale` (default `off`) scales the avatar's hand bones so the distance from wrist to middle-finger base matches the glove's. Log both lengths either way.
- At the mirror, the mirror instance's arms should end where the game's body puts its hands. Add a two-bone correction on the mirror instance's arms and legs so wrists and ankles land on the game's bone positions (the logged misses were 2 to 9 cm). Apply the same finger pose to the mirror instance's hands.

### 4. Hiding the gloves

- Setting `hide_gloves = on | off`, default `on`, re-read while the game runs like the other settings.
- When on and the first-person avatar's hands are shown, call `AddHandHiddenBlocker` on the two local posable hands with one object the mod keeps. Remove the blocker when the avatar is hidden or removed, when the setting goes off, on scene change before the hands are destroyed if they still exist, and on quit.
- This is the one new write to a game object in this step, and its side effects are unknown. Before and after the first call, log `IsVisible`, `ShouldHideHand()`, `HandBehaviour.IsHandHidden`, `FadeFraction` and `IsHandTransitioning` for both hands, and log them again once a second for the first ten seconds. Log whether `FingerBoneMatrices` and the hand Transform keep updating while hidden. If they stop, the avatar hands would freeze, so detect that (pose unchanged for one second while the controller moves), remove the blocker, set a flag that keeps it off for the session and write a clear line to the status file.
- Only ever touch the local player's two hands. Never a remote player's.
- If you find by reading the dump that a held weapon or the wrist menu is tied to the hand's visibility, say so in the README and in your report.

### 5. Build cost

- The blend-shape build of one mesh took 915 ms and one frame took 47.8 ms. Split blend-shape creation across frames if `Mesh.AddBlendShapeFrame` allows it (frames can be added over several frames before the mesh is assigned), and keep the avatar hidden until its meshes are complete. Target no frame over 11 ms of mod time during the build; log the longest.

## What the log and status file must answer after one session

The owner will spend one session in the hub and a short solo mission: look down, look at both hands, open and close the hands, pick up and fire a weapon, reload, stand up and sit down, and visit the mirror. They cannot describe detail. From the files alone it must be possible to tell:

- which hands were chosen as local and why, and the layers and the two `LocalPlayerRendererBehaviour` layer values;
- the glove's bone layout as derived (chains, which finger each is, rest lengths) and the avatar finger bones matched to it;
- the space `FingerBoneMatrices` turned out to be in and how that was decided;
- glove hiding: every state value listed above, and whether hand poses kept updating;
- once a second while shown: head height above the floor, the floor candidates, the scale and where it came from, wrist miss per hand, arm reach used as a fraction of arm length, elbow and knee angles, foot heights, and whether each hand held something if that can be read without touching game systems;
- at the mirror: wrist and ankle misses of the mirror instance before and after the correction;
- build timings and the longest frame;
- every failure, in full, once.

Keep `status.md` to one page and put the detail in the session log.

## Rules

- Everything in `atf/HANDOFF-STEP-B.md` under "Rules" still holds, with two changes: the hand-hidden blocker on the local player's hands is allowed as described above, and you may copy code from `src/` into `atf/CustomAvatars` (still never edit `src/`).
- No Harmony patches, no networking types, no hotkeys, nothing into Unity's log. Every entry point catches its own exceptions.
- Derive from data. No hardcoded bone indices, layer numbers, heights or one avatar's values.
- Do not commit, do not push, no AI attribution anywhere.
- Build with `dotnet.exe build -c Release -nologo -v q` in `atf/CustomAvatars`, zero errors and zero warnings. Run `atf/FormatTest` if you touch the format (you should not need to). The game cannot be run by you.
- Bump the version to 0.2.0 in the MelonInfo, the README title and the status header. Update the 1a-B and 1b rows of the phase table in `docs/INVESTIGATION.md`.
- In the final report: files changed, settings added with defaults, what was copied from `src/` and what was changed in the copy, what is verified by compilation only, every assumption the headset session must confirm, and anything in this handoff that turned out wrong.
