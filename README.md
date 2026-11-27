# After the Fall: custom avatars, investigation

Work toward porting CustomAvatars to After the Fall (Vertigo Games, Steam app 751630). This folder is separate from `src/`, which targets Dungeons of Eternity.

## Other mods in this repo

- [LaserBeam](src/LaserBeam/README.md) 0.2.0: a soft beam of light from a gun's laser attachment to the game's laser dot, scattering in haze, fog and smoke. Local and visual only.
- [StayPutVR](src/StayPutVR/README.md) 0.1.0: zombie hits fire your shock device through the StayPutVR app, syringe heals vibrate it, and consenting players can bite each other (over CustomAvatars' sync). Sends nothing while disarmed; changes nothing in the game.

## What is known (2026-11-22)

- Unity 2021.3.8f1, IL2CPP, metadata version 29. Names are not obfuscated.
- MelonLoader 0.7.3 boots the game and generates the interop assemblies.
- No third-party anti-cheat files. The game has its own checks on hand, head and navmesh positions (`PlayerHandAntiCheatStrategy`, `PlayerHeadAntiCheatStrategy`, `NavMeshAntiCheat`).
- Player bodies are `Vertigo.Snowbreed.PlayerBodyBehaviour`. The body is a `MeshRenderer` skinned on the GPU from compute buffers, not a `SkinnedMeshRenderer`. `GetBonePosition(boneIndex, out position, out rotation)` and about thirty named bone indices give the pose.
- Sessions run over Photon Realtime with the server inside one player's client. The game also reports to Firebase and Sentry.

## Conduct rules

The game puts everyone in a shared hub before a private party forms, so strangers and Vertigo's relays are always nearby. Every mod in this folder follows these rules.

1. **Local first.** The avatar is drawn on the wearer's own machine. Nothing about it is sent unless rule 3 allows it.
2. **Read, do not write, the game's state.** No changes to position, scale, hit boxes, hands, skins, unlocks, currency or anything the game saves or sends. The avatar is an extra object that follows the game's pose.
3. **Send only to players who have the mod, and only in a party session.** Nothing is sent in the hub. The only packet a player without the mod can receive is the handshake hello, which the game drops unread. The game's message layer has no targeted send for the mod's message type, so every packet reaches the whole session; beyond the hello, nothing is sent while anyone in the session has not answered it. Face tracking goes at a fixed low rate (15 Hz, capped at 20) in a few dozen bytes. The party's private flag is not required: a solo mission from the hub reported `private False`, and the gate checks party membership instead (`CustomAvatars/README.md`, "Networking").
4. **The channel is the game's own message layer, under the gate.** The owner approved this for `CustomAvatars` 0.7.0 after `docs/SYNC-DESIGN.md` showed that the leader's server forwards an unknown message type without reading it and every client skips it without a log line. Steam peer-to-peer messaging would need each member's Steam ID, which the game's party data does not carry; Photon events were left out (README of CustomAvatars, "What 0.7.0 changed").
5. **Never throw into Unity's log.** The game uploads errors to Sentry. Every entry point catches its own exceptions.
6. **The recon mod does none of the above.** It has no patches, sends nothing and changes nothing.

No public statement from Vertigo on client mods has been found, so no mod here can be called safe from a ban. These rules keep the mod invisible to other players and to the servers, which is the most that can be done.

## Phases

| Phase | What | State |
|---|---|---|
| 0a | Static dump, MelonLoader boot | Done |
| 0b | `AvatarRecon`: runtime dump of bodies, hands, cameras, shaders | 0.1.0 and 0.2.0 run on 2026-11-22 (findings below). Done |
| 0c | Read the dump for the network layer: how a party differs from the hub, where a player's Steam ID is, which Photon event codes the game uses. Static only | Static read done 2026-11-22, see `docs/NETWORK.md`. The runtime read (`NetWatch`, read only) is in `CustomAvatars` 0.5.0, not yet run |
| 1a | `AvatarProbe`: a runtime-built figure in place of a vanilla body (your own in the mirror, AI companions for testing), driven from `GetBonePosition`. Settles layer, shader, hiding and timing. See `HANDOFF-PHASE-1A.md` and `AvatarProbe/README.md` | 0.1.0 run 2026-11-22 (findings below). 0.1.0 and 0.2.0 run 2026-11-22 (findings below). Done |
| 1a-B | Real avatar at the mirror: a neutral avatar file written by the exporter in any Unity version, built into a skinned mesh at runtime, bound to the game's own shaders. See `HANDOFF-STEP-B.md`, `FORMAT.md` and `CustomAvatars/README.md` | `CustomAvatars` 0.1.0 run 2026-11-22 20:47: the owner's avatar showed in the hub mirror, correctly posed, no failures. 0.2.0 adds the arm and leg correction to the game's wrists and ankles and the game's finger pose; built 2026-11-22, not yet run. Done apart from that |
| 1b | First-person body and hands: the game shows none, so this is the mod's own IK from the head camera and the game's hands, as in the DoE mod, with the avatar's hands posed from the game's finger matrices in place of the gloves. See `HANDOFF-STEP-C.md` and `CustomAvatars/README.md` | 0.3.0 run 2026-11-22 21:50: arms visible and following, equipment visible; the blocker hid the held gun, paws did not animate, keys did not work. 0.4.0 built 2026-11-22 (render patch for the gloves, shared space decision, real triangle removal, legs held on the floor, Win32 keys); not yet run |
| 2 | Peer avatars and face tracking between modded friends, under rules 3 and 4 | The local half of face tracking is in `CustomAvatars` 0.4.0. The network half (avatar announce by sha256, face at 15 Hz, handshake, gate, self-test, loopback) is in `CustomAvatars` 0.7.0, built 2026-11-23, console-tested (`src/NetTest`), not yet run in the game |

## Recon findings (0.1.0, one session: hub, then a solo mission with AI companions)

- **A player body is one object.** It is a scene root named `Male` or `Female` with a `MeshFilter`, a `MeshRenderer` and `PlayerBodyBehaviour`. There is no Animator, no bone Transform and no `SkinnedMeshRenderer`.
- **The rig has 38 bones and no fingers.** Names are `Player_F_Hips`, `Player_M_Hips` and so on. Rig id 0 is female, 1 is male. The rest pose is stored per bone. Twist bones exist for upper and lower arms and legs.
- **`GetBonePosition` gives live world poses.** All 30 named bones moved between two samples three seconds apart on every body sampled. This is the pose source for a custom avatar.
- **Skins are one mesh and one material.** About 15,000 vertices, shader `Vertigo/Character/Combined`, with texture arrays for albedo and for a packed ONNR map. Meshes are not readable.
- **Bodies are scaled per player**, between 0.97 and 1.0 in this session (`PlayerBodyScaler` allows 0.9 to 1.1).
- **Remote players and AI companions are on layer 29 (`RemotePlayerPawn`).** Hands are separate objects under a root named after the player, on layer 14, GPU-skinned with their own finger matrices.
- **No active body belongs to the local player.** The nearest body in the hub was 5.9 m away. The mission scene had four body roots but only three active ones, so the fourth is probably the local player's, switched off.
- **The main camera's culling mask was `0x00C44000` in Update**, which leaves out layer 29 and the default layer. Players are drawn anyway, so the mask is rewritten around rendering or the URP renderer draws them another way. A custom avatar's layer cannot be chosen until this is understood.
- **Rendering:** URP, Direct3D 11, linear colour, single-pass instanced stereo. Avatar shaders have to support stereo instancing.
- **A solo mission runs the server in the local client** (`ServerGameplaySceneBehaviour` is on the scene's `Gameplay` root).

### Added by 0.2.0 (one hub session, ending at the mirror)

- **The local player does have a body, and it is switched off.** It is a scene root like the others, at the player's feet, on layer 29, inactive with its animation not initialized. It became active when the player reached the mirror, so the mirror shows the real body object. This corrects the 0.1.0 guess that the fourth mission body was simply unused.
- **Remote bodies are switched on and off as well.** Six of sixteen bodies in the hub were inactive at one moment. The hub has `VisibilityRooms`, and bodies outside the visible rooms are deactivated. A custom avatar has to follow its body's active state.
- **The culling mask is not rewritten in Update or LateUpdate.** The main camera stayed at `0x00C44000` at both points. The mirror cameras (`XRMirrorCamera-LeftEye`, `-RightEye`) have `0x08000E01`, which also leaves out layer 29. The URP asset has one renderer, `VertigoForwardRenderer` (`VertigoForwardRendererData`), with opaque and transparent masks of `0xFFFFFFFF` and one feature, LIV. So how layer 29 reaches the screen is still not explained. The practical rule for Phase 1: put an avatar's renderers on the same layer as the vanilla object it stands in for, and confirm with a test object before building on it.
- **URP settings:** no MSAA, no HDR, SRP batcher off, main light shadows off, up to 8 per-pixel additional lights, opaque texture on, depth texture off.
- **Local rig:** `PlaySpace_OpenVR(Clone)` holds `Camera (head)` and the two controllers, in the DontDestroyOnLoad scene. The local player's hands are not under it. They sit under a root named after the player, the same layout as a remote player's, with 17 finger matrices per hand.
- **Names are replaced.** Roots named after a player are written as `<player N>`, including the local player's. The three 0.1.0 transcripts still contain two other players' names in the hand sections.

### Still open after recon

- The full dump of the local body while it is active at the mirror (0.2.0 had used its four full dumps by then).
- Which hand root belongs to which body. Nothing in the object tree links them, so this needs the static dump (`RemotePlayerController` and the pawn classes).
- How layer 29 is drawn (above). Likely answer, unconfirmed: scenes open in a void intro that narrows the camera mask, and it returns to `0x27FFFF37`, which includes layer 29. Recon printed each mask once per camera and had already printed that value in the start scene.

## Probe findings (AvatarProbe 0.1.0, one hub session ending at the mirror)

- **Building a skinned mesh in code works.** All 22 steps passed: mesh data, bone weights, bind poses, a blend shape, a `SkinnedMeshRenderer`, and textures from raw RGBA32, PNG, DXT5 and BC7 data. The skinned quad was seen in the headset. An avatar can be built at runtime from a neutral file, with no asset bundle.
- **`Universal Render Pipeline/Lit` is a stub in this game.** It has one pass and draws as the pink error shader, although `Shader.Find` returns it and `isSupported` is true. Neither check shows that a shader draws.
- **Camera masks are settled.** The head camera's normal mask is `0x27FFFF37`. The void intro at scene start narrows it to `0x00C44000`. The mirror cameras use `0x08000E01`.
- **At the mirror the local body moves from layer 29 to layer 27 (`TextureRender`).** Only the mirror cameras draw layer 27, so the game never shows you your own body in first person. A first-person body is entirely the mod's to draw (Phase 1b).
- **Hiding the vanilla body with `forceRenderingOff` works** and the game did not undo it.
- **Pose timing is fine.** The head bone moved about 3 mm between LateUpdate and rendering.
- **Inactive bodies keep stale positions.** Other players' inactive bodies near the mirror made the probe's local-body rule ambiguous, and the figure flickered. Only active bodies may be candidates.

### Added by AvatarProbe 0.2.0 (hub, shader gallery, then the mirror)

- **The flicker is fixed.** One figure was created and it stayed. The local body was chosen by mirror evidence.
- **Game shaders draw on a skinned mesh in both eyes.** `Vertigo/Character/Skin`, `Vertigo/Character/Eye` and `Vertigo/SimpleLit/Albedo` showed the test checker. Several others drew something. `Universal Render Pipeline/Lit` was pink again. The table is in `HANDOFF-STEP-B.md`.
- **The automatic audit misjudged itself.** It reported that offscreen rendering does not work because the clear colour (0, 0.5, 0) read back as (0, 0.22, 0). That is the same colour in linear space, so offscreen rendering works and the check was wrong. Because of it the figure fell back to URP Lit and was pink.
- **One row of the gallery ran during loading** and was not seen (`Vertigo/PBR/Base`, `Vertigo/Character/Clothing`, `Vertigo/Unlit/Color`, `Standard`, `Sprites/Default`, `UI/Default`). Those are unknown.
- **The owner's right hand disappeared once near the mirror** and came back after the headset switched to hand tracking. The probe changes no global shader state and touches no hand object, and its log shows no failure, so this is probably a controller tracking drop. Not explained.

## Findings from CustomAvatars 0.1.0 (hub mirror, 2026-11-22 20:47)

- **The game rescales your body to your head height, slowly downward.** At the mirror the body's scale went 1.01 to 1.06 within a quarter of a second, then 1.1, then down in steps of about 0.03 every 20 seconds to 0.925 while the owner sat. This matches `PlayerBodyScaler` in the dump (0.9 to 1.1, up when a higher head height holds for 2 s, down by at most 0.05 per 20 s).
- **The 5.7 degree "game rotation check" at the chest was the owner sitting down.** From 20:49:05 the head miss rose to 0.12 to 0.13 m and the chest check to 5 to 6 degrees, at body scale 1.1. Both fell step by step as the game scaled the body down (1.071, 1.042, 1.013, 0.983, 0.954, 0.925), to 0.04 m and 0.3 degrees at 0.925. So the game's IK squeezed a too-tall body under a seated head, moving bone positions without matching rotations at the chest, until its scaler caught up.

## Findings from CustomAvatars 0.2.0 (hub, 2026-11-22 21:26)

- **The glove hierarchy** is `[-1, 0, 0, 2, 3, 0, 5, 6, 0, 8, 9, 0, 11, 12, 0, 14, 15]`: five three-bone finger chains under bone 0, and bone 1 (the wrist constant) a childless child of bone 0. The local hand config is `Hand`; `RemotePlayerHand` has the same parents. `DefaultPose` holds hand-space positions equal to the bind poses; `fingerBoneOrientations` is something else (47 mm off).
- **The two hands' `HandCenter` objects are at the same place** in their hand spaces (0, -0.01, 0.08), so they do not show a mirror axis.
- **The play space's base is about 0.30 m above the ground.** Whenever the local body was active its root was 0.30 m below the base, and the game's body scaler measured the head from the body's root.
- **The inactive local body has scale 1.** The game raises it when it switches the body on (1.0 to 1.1 within seconds for the owner, who stood).
- **The local hands' layer is 14 (`PlayerPawn`)**, which is also `LocalPlayerRendererBehaviour.hideInMirrorRenderLayer`; `mirrorOnlyRenderLayer` is 27. `playerBodyIKModule` read as null the whole session.
- **The game's ammo belt, holsters and pouch** are under the player's root at `Chest/Chest_Hierarchy(Clone)`, and an avatar torso covers them in first person.

## Findings from CustomAvatars 0.3.0 (hub and mirror, 2026-11-22 21:50)

- **The game's hand-hidden blocker hides the held item too** (the gun vanished with the glove). The hand poses kept updating while hidden.
- **`fingerBoneOrientations` is the live hand-space pose of each bone** (0.0 mm, 0.0 degrees from `FingerBoneMatrices`), and the matrices are bone-to-hand.
- **The left glove's matrices change only now and then** (last changed 15 s earlier) while the right's change every frame; the left failed the space test with a 14% spread of bone lengths.
- **The two hand objects sit on their controllers as mirror images** across controller x (offsets (-0.044, 0.052, -0.156) and (0.044, 0.052, -0.156)), and the mirror axis in hand space is x. The rest skeleton is a right hand, so the left glove is drawn mirrored.
- **At the mirror the game moves the hands half a metre from the controllers** (onto the body's arms).
- **The floor.** The ray straight down from the head camera hits the ground (`MD_Metro_Floor_*`, `Collision`, layer 0) at 0.00 in the hub; the hands' root stays at y 0.010 and does not follow the player (it was 45 m away). The play space's base is 0.30 m above the local body's root.
- **At the mirror the camera rose.** Standing still, the owner's camera was 1.70 to 1.80 m above the ground in the hub and 2.05 to 2.32 m at the mirror, with the ground (ray 0.067, body root 0.08 to 0.09) unchanged. The play space's base stayed at 0.38, so the camera's height inside the play space went from about 1.40 to about 1.75 m: the game raised the view at the mirror. The game's body scale stopped at its maximum, 1.1, so the body's head reached 1.732 x 1.1 = 1.905 m and no higher.
- **1.146 is the game's 1.1 times the rig ratio.** The avatar's scale factor is the game rig's rest head height (1.732 m for the male rig) times the body scale (1.1) over the avatar's rest head height (1.663 m). It is not a body scale above the game's range.
- **The player's root object (named after the player) is not the pawn's position.** It stayed put while the player walked 45 m.

## AvatarRecon

Build: `dotnet build -c Release` in `AvatarRecon/`. It deploys to the game's `Mods` folder. Set `ATF_GAME_DIR` if the game is not in `C:\games\Steam\steamapps\common\After The Fall`.

Output: `UserData\AtfAvatarRecon\recon-<time>.md` in the game folder.

A useful session: start the game in VR, stand in the hub for a minute near other players, look at a mirror if there is one, then start any mission and play for a minute. The first four player bodies get a full dump. Later ones get one line each.

Each full dump answers:
- Does the body have bone Transforms, or only the bone index table?
- Do the poses from `GetBonePosition` move (sampled twice, three seconds apart)?
- Which shader and properties does the skin use?
- How does the local body differ from a remote one (parents, layer, renderers)?

## Static dump

`dump/` holds the Il2CppDumper output (git-ignored, 330 MB). Regenerate it with the dumper in `tools/` after a game update.
