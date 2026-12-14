# CustomAvatars developer notes (up to 0.7.4)

This was the mod's README up to 0.7.4. It is kept for the history and the technical detail: how the avatar is built and posed, the glove work, face tracking, the network design and every version's changes. **0.8.0 cut the keys down to F2 and F3, removed the `others` test feature and reorganised settings.txt**; for those, the player README in `src/CustomAvatars/README.md` and the "0.8.0" section below are current, and the keys and settings tables further down describe 0.7.x.


A MelonLoader mod for **After the Fall** that shows your own avatar in the hub mirror in place of the game's body, and in first person when you look down, with the avatar's own hands in place of the game's gloves. It loads the avatar from a neutral avatar file (`<name>.navatar`, described in `docs/FORMAT.md`), builds it at runtime and gives its materials shaders the game has. At the mirror it poses the avatar from the game body's bones. In first person it poses a second copy with its own IK from the head camera and the game's hands. This is steps B and C and the network half of phase 2 in the root `README.md`; the tasks of B and C are in `docs/HANDOFF-STEP-B.md` and `docs/HANDOFF-STEP-C.md`, the network design in `docs/SYNC-DESIGN.md`.

## What it does and does not do

- By default it acts on your own body only. The game keeps your body switched off and switches it on at the hub mirror, so the mirror instance of the avatar shows there.
- In first person it shows a second instance of the avatar, sharing the meshes, textures and materials. It is shown whenever your hands and the head camera exist, in the hub and in missions. It sits on the layer of your hands (14, `PlayerPawn`, read from the hands), which the head camera draws and the mirror cameras do not. So the mirror keeps showing the game's own pose and first person shows the mod's.
- It hides the game's body mesh by setting `forceRenderingOff` on the body's `MeshRenderer`, and it hides the game's gloves with the game's own switch, `PosableHandBehaviour.AddHandHiddenBlocker`, on your two hands only. These are the only changes it makes to game objects. It undoes both when the avatar is removed, when the setting goes off, when a scene unloads, and when the game quits.
- Since 0.4.0 it has one render-only Harmony patch (`hide_gloves = patch`, below). Since 0.3.0 it has keys for its desktop panel (F1 to F11 and Ctrl+Shift+N, below). Since 0.4.0 it has one socket, for face tracking, bound to 127.0.0.1 and used only with VRCFaceTracking on the same PC ("Face tracking", below). Since 0.7.0 it talks to other players who have the mod, through the game's own message layer: which avatar you wear and your face tracking ("Networking", below). Nothing is sent in the hub, a player without the mod gets only a tiny hello that the game drops unread, and nothing goes to Photon directly, to Steam or to the internet. Players without the mod see your normal body, gloves and face.
- It writes to its own files and the MelonLoader console, never to Unity's log.
- It subscribes to `RenderPipelineManager.beginCameraRendering` (setting `render_callback`) to know when the mirror renders, which is how it recognises your body. This is an event subscription, not a patch.
- The avatar has Transforms and renderers only, no collider and no rigidbody, so nothing of the game's physics or raycasts can hit it. Shadows are off.
- Not in this version: fingers and body pose over the network (each PC poses the other players' avatars from the game's own body and hands), file transfer of avatars.

**Do not run it together with AtfAvatarProbe.** Both hide your body and draw something in its place. If the probe is loaded, the log and `status.md` say so at the top. `AtfAvatarRecon.dll` can stay.

## Build

`dotnet.exe build -c Release -nologo -v q` in this folder (from WSL) or `dotnet build -c Release` on Windows. The build copies `CustomAvatars.dll` into the game's `Mods` folder. A copy failure means the game is running. Set `ATF_GAME_DIR` if the game is not in `C:\games\Steam\steamapps\common\After The Fall`.

The format test runs without the game or Unity: `dotnet.exe run -c Release` in `src/FormatTest`. Given a path after `--`, it reads that `.navatar` file and prints what is in it, which checks a real export before a headset session.

## Exporting an avatar

The exporter is the Dungeons of Eternity one, with one menu item added. Unity compiles the copy inside your avatar project, so the three changed files (`DoEAvatarExporter.cs`, `NeutralAvatarFormat.cs`, `NeutralAvatarWriter.cs`) must be in that project's `AvatarExport/Editor/` folder.

1. In Unity, select the avatar in the scene or the prefab.
2. Click **Tools > Foxipso > DoE Avatar Export > Export Selected Avatar + Neutral File (After the Fall)**.
3. Unity writes three files into `<avatar project>/DoEExport/`: `<name>.avatar` (the bundle, as before), `<name>.manifest.json` (as before, plus a `neutral` entry) and `<name>.navatar` (the neutral file). The export report in the Unity console has a section "Neutral file for After the Fall" with counts, sizes, every texture's format decision, every material's rule, and everything skipped and why.
4. Copy `<name>.navatar` and `<name>.manifest.json` to `<After the Fall>\UserData\CustomAvatars\Avatars\`. The folder is created on the first run of the mod.

The plain **Export Selected Avatar** item works as before and writes no neutral file.

## Files

All in `UserData\CustomAvatars\` in the game folder.

| File | What |
|---|---|
| `settings.txt` | Settings. Written with defaults and comments on the first run. Saved changes apply within two seconds, also while the game runs. |
| `materials.txt` | The material table (below). Same: written on the first run, re-read when saved. |
| `Avatars\*.navatar`, `Avatars\*.manifest.json` | The avatars. |
| `status.md` | One page that answers the session's questions. Rewritten every five seconds and on quit. Read this first. |
| `session-<time>.md` | The full timeline of the session. |

## Settings

| Key | Default | Values |
|---|---|---|
| `avatar` | `auto` | the file name in `Avatars\` without `.navatar`, or `auto` (the first by name) |
| `targets` | `self` | `self` (your body wears the avatar), `off`. The old value `all` means `self` plus `others = same` |
| `others` | `off` | what the other bodies (other players, AI companions) wear, on this PC only: `off`, `same` (your avatar), `cycle` (each body the next file in the Avatars folder in turn), or an avatar file name. F10 steps off, same, cycle |
| `others_max_files` | `4` | at most this many different avatar files loaded at once, yours included |
| `others_max_avatars` | `3` | at most this many other bodies wearing an avatar through `others` (players who announced an avatar are not counted against it). Was 8; 0.7.3 moves an untouched 8 to 3 |
| `others_detail_distance` | `8` | metres. Other bodies' avatars farther from your camera than this, or not seen by any camera, skip their finger pose, mirror correction and spring bones; one no camera sees is posed every fourth frame only |
| `others_update_when_offscreen` | `off` | `on` skins other bodies' avatars even while no camera sees them. `update_when_offscreen` applies to your own avatar only |
| `log_verbose` | `off` | `on` writes the routine per-second lines (each avatar's pose, first person, spring bone timing, other bodies) to the session log. Off writes the first three of each and a summary every 10 s |
| `others_hide_vanilla` | `on` | hide the game's body mesh of the other bodies while their avatar is shown |
| `others_outline` | `off` | `off` or `game`. The game's see-through outline of another player (the white, translucent shape you see when the player is behind a wall or downed far away) is the same body renderer with its materials swapped, so it is hidden with the vanilla mesh. With `off` you no longer see a teammate who wears an avatar through walls. With `game` the game's own outline is drawn, in the vanilla shape, whenever the game draws it. `avatar` is not available yet |
| `hand_reach_slack` | `0.05` | metres. How far past the arm's full reach `hand_lock` may still move the hand |
| `spring_bones` | `on` | `on`, `off`. Tails, ears and hair swing from the manifest's PhysBone chains, on every copy of the avatar. F11 toggles it |
| `hide_vanilla` | `on` | `on`, `off` |
| `net` | `on` | `on`, `off`. Network sync with other players who have the mod ("Networking"). Ctrl+Shift+N toggles it |
| `net_face_hz` | `15` | face frames per second sent while your face tracking delivers data, 1 to 20 (20 is a hard cap) |
| `net_selftest` | `on` | once per mission you lead, one 12-byte echo to your own PC's server; the log says whether and how fast it came back |
| `net_rearm` | `off` | `on` clears the network crash guard at the next start (below) and is written back to `off` |
| `net_loopback` | `off` | test tool: what the mod would send is decoded through the real receive path and shown on one other body here (an AI companion, else the nearest body). No extra traffic |
| `local_head_radius` | `0.3` | metres. How close a body's head bone must be to the camera to count as yours, as in AtfAvatarProbe |
| `render_callback` | `on` | `on`, `off`. Turn off only if the game crashes right after the log line about subscribing |
| `scale` | `1` | a factor on top of matching the head heights |
| `hand_roll` | `0` | degrees, -180 to 180. Mirror instance only: extra roll of both hands about the forearm, mirrored for the left |
| `forearm_twist` | `0.5` | 0 to 1. How much of the hand's roll about the forearm the forearm takes. 0 twists the skin at the wrist only. Applies at once |
| `onnr` | `1, 0.5, 0.5, 0.5` | red, green, blue, alpha of the neutral texture given to the Skin shader's packed `_ONNR` map. The guess is occlusion, normal x, normal y, roughness |
| `build_budget_ms` | `4` | milliseconds per frame that building the avatar may take |
| `update_when_offscreen` | `on` | `on`, `off`. On keeps the mirror instance's skinned meshes updating whatever the camera sees. The first-person instance always updates |
| `first_person` | removed in 0.8.2 | Was `on`, `off`; F3 (`enabled`) is the only switch now. The first-person avatar |
| `hide_gloves` | `patch` | `patch` (the two local gloves drawn at zero size by a render-only Harmony patch), `material` (the local glove material draws nothing; both gloves at once), `blocker` (the game's hand-hidden switch; it also hides the held item), `off`. F6 cycles. A 0.3.0 file's `on` becomes `patch` |
| `fp_keep_weight` | `0.5` | 0.05 to 1. In `arms` and `limbs`, a triangle is kept when each corner has at least this share of its skin weight on kept bones |
| `hand_anchor` | `palm` | `palm` (the avatar's grip, the mean of its four finger bases, goes on the glove's) or `wrist` (the wrist joints line up) |
| `hand_fit` | `0` | 0 to 1: 0 keeps the avatar's own hand size, 1 makes the wrist to middle-finger base distance the glove's, between blends the scale factor; `off` is 0 and `scale` is 1. Follows the avatar's current scale. Both lengths are logged either way. A file whose line is still exactly an old default (`off` before 0.4.0, `scale` in 0.4.0) moves to the new one once; `settings_version` marks it |
| `finger_pose` | `on` | `on`, `off`. Copy the game's finger pose onto the avatar's fingers, in first person and at the mirror |
| `hide_head` | `on` | `on`, `off`. Shrink the first-person avatar's head (and everything under it: hair, ears, muzzle) out of the view |
| `mirror_correction` | `on` | `on`, `off`. At the mirror, bend the arms and legs so the wrists and ankles land on the game's |
| `arm_stretch` | `0` | 0 to 0.5. How much longer than its own length a first-person arm may get to reach the glove |
| `hand_lock` | `on` | `on`, `off`. Put the first-person hand on the glove even when the arm falls short, pulling the wrist skin. Off leaves the hand at the end of the arm |
| `first_person_body` | `full` | `arms` (arms and hands only), `limbs` (arms and legs), `full` (everything but the head). See "The game's equipment" |
| `overlay` | `on` | `on`, `off`. The desktop panel |
| `tpose_rebind` | `on` | `on`, `off`. Hold a T-pose for 1.5 s to rebuild the avatar, as F7 does |
| `face` | `on` | `on`, `off`. Face tracking from VRCFaceTracking on your own avatar. F4 switches it |
| `face_port` | `9000` | the port the mod listens on, on 127.0.0.1. VRCFaceTracking's `OSCOutPort` must match |
| `face_vrcft_port` | `9001` | VRCFaceTracking's `OSCInPort`, where the mod sends its one request |
| `face_force_relevant` | `on` | `on`, `off`. Ask VRCFaceTracking to send every face parameter |
| `face_smoothing` | `0.5` | 0.1 to 10. How quickly the face follows the tracking |
| `face_scale` | `1` | 0 to 2. Strength of every face shape |
| `face_eye_pitch`, `face_eye_yaw` | `50`, `60` | degrees the eye bones turn at full gaze, up and down, left and right |
| `face_eyelid_open` | `0.75` | the eyelid value VRCFaceTracking sends for an open eye |
| `face_stale_seconds` | `3` | after this long without data the face eases back to rest |

Changing `avatar` loads the new file. Changing `scale`, `hand_roll` or `update_when_offscreen` builds both instances again from the loaded file. Changing `onnr` rebuilds the materials. The others apply at once. A `settings.txt` written by an older version gets the new keys added at its end with their defaults and comments; nothing already in it changes.

## The material table

Shader behaviour in this game is learned by trying, so the choice of shader is data in `materials.txt`, not code. Saving it rebuilds the materials without reloading the avatar.

- `[defaults]` names the game shader for each alpha mode (`opaque`, `cutout`, `blend`) and a `fallback`. `opaque` and `cutout` default to `Vertigo/Character/Skin`, with `Vertigo/SimpleLit/Albedo` as the fallback. `blend` is `auto` (a game shader that blends, see 0.9.4), `cutout`, `hide` or a shader name.
- `[shader <name>]` says which property of that shader gets what: `base`, `cutoff`, `onnr`, `emission`, `emission_color`, `normal`, `cull`. Each is a property name, `auto` (look it up in the shader's own property list) or `none`.
- `[material <name>]` overrides one avatar material: `shader`, `alpha` (`opaque`, `cutout`, `blend` or `hide`), `cutoff`, `queue`, and any role above. The material names are in the log.
- A key starting with `_` sets that property directly: a number for a float, `r, g, b, a` for a colour or vector.

Every float, colour and vector of the chosen shader is set explicitly, to the shader's own default unless the table or the avatar says otherwise, and the session log lists the final value of every property per material.

`Universal Render Pipeline/Lit` draws error pink in this game. The game's shaders have no tint, so the exporter bakes a material's tint into its base texture. The Skin shader has no normal map slot, so normal maps are not used yet. Its cull mode cannot be set, so double-sided source materials draw one-sided.

## How the avatar is built and posed

- **Loading.** Reading the file, its sha256 (checked against the manifest's `neutral.sha256`) and decoding the tables run on a worker thread. Textures, meshes, blend shapes and materials are then made on the main thread, a few milliseconds per frame. Since 0.2.0 a mesh's vertex data goes in several steps (positions, normals, tangents, each UV set, colours, weights, bind poses, each submesh), one blend shape is one step, and a step is not started when the last step's time would carry the frame past `build_budget_ms`. No avatar is shown until every mesh is complete. The log gives the time of each stage, the longest frame, how many frames went over 11 ms, and the longest single step by name (one `AddBlendShapeFrame` call on a large mesh cannot be split).
- **Sharing.** With `targets = all`, every body gets its own objects and renderers, and the first-person instance has its own too, but they all share the meshes, textures and materials.
- **Layer and visibility.** The avatar's objects go on the body's current layer, re-read every frame (27, `TextureRender`, at the mirror). The avatar is shown only while its body is active and initialized, and hidden, not destroyed, otherwise.
- **Posing.** This mod drives the avatar's humanoid bones from `PlayerBodyBehaviour.GetBonePosition` directly. It does not build a proxy skeleton for a copy of the Dungeons of Eternity `PoseRetargeter`, because that needs Transforms and an Animator the game does not have, and the direct version is less code. The two rigs rest in different poses, so at build time each avatar bone is aligned onto the game's rest pose (from `RigBoneState`): first the whole body by its frame (up from hips to head, right along the hip line), then each bone by the direction to the next bone of its chain, and by a second line where there is one (the hip line for hips and legs, the shoulder line for spine, neck and head, the shin for a foot). The log lists the alignment of every bone. Driven bones: hips, spine, chest, upper chest, neck, head, shoulders, upper and lower arms, hands, upper and lower legs, feet. Fingers, toes, eyes and everything else keep their rest pose. The hands take the game's hand rotation, and each forearm takes `forearm_twist` of the hand's roll about the forearm, so the skin does not twist only at the wrist. The game's roll bones are not used.
- **Hips.** The avatar's hips go where the game's hips are, their offset from the body's root scaled by the ratio of the two rigs' hip heights.
- **Scale.** The avatar is sized so its head height matches the game body's head height at the body's current scale: the game rig's rest head height times the body's scale, over the avatar's rest head height measured from its own hierarchy. That factor multiplies the avatar's own root scale, never replaces it. The log repeats the line whenever the body's scale changes, and cross-checks the manifest's `headHeight` and `rootScale`.

## Networking (0.7.0)

Players who all have the mod see each other's avatars, and each other's face tracking. Each PC poses the other players' avatars from the game's own body and hands, as `others` does, so fingers and body pose are not sent.

### What both players need

- The mod, 0.7.0 or later (the protocol version is in every packet; another version is dropped).
- Each other's avatar files: `<name>.navatar` and `<name>.manifest.json` in `UserData\CustomAvatars\Avatars\`. The mod finds the file by its sha256, not its name, so a renamed copy works and an edited one does not. There is no file transfer. A player whose file you lack stays vanilla on your PC, and `status.md` and the log name the missing file and the first bytes of its hash.

### What is sent, and when

All packets travel on the game's own message layer: `Client.SendAll<BufferDataNetworkMessage<User>>` with message type 47101 on the unreliable sequenced channel, the packet as base64 in the `User.UserId` string. The party leader's server forwards it to the other players without reading it, whether or not the leader has the mod. No game method is patched for this.

| Packet | Size | When |
|---|---|---|
| hello | 15 to 47 bytes | when another player appears, then 1, 2, 4 and 8 s later; again when a peer shows it has not heard us; at most 40 in a session |
| announce | 48 to 112 bytes | your avatar's file name, sha256, and the manifest's head height and scale; when the handshake completes and when you change avatar (F2) or take it off, every 2 s until each peer acknowledges (at most 10 times) |
| announce ack | 10 bytes | once per announce received |
| face | 8 to 188 bytes | at `net_face_hz` (15) while VRCFaceTracking delivers data: the values your avatar's face reads, one byte each, only those that moved by 2 steps or more, every value once a second |
| goodbye | 5 bytes | when `net` goes off, at a scene change and on quit |
| echo | 12 bytes | the self-test, once per mission you lead, to your own PC's server only |

A realistic face stream (82 parameters, talking, blinking, looking around, sensor noise) measured in `src/NetTest` is about 1.1 kB/s of packets, about 1.6 kB/s per receiver with base64 and the game's message header. The game's own Photon keepalive alone is about 50 B/s each way.

### The gate

One function (`NetGate.Allows` in `Net/NetCore.cs`) decides every send. A packet goes out only when all of these hold:

1. `net` is on, and the mod has not stopped itself this session.
2. You are not in the hub: the game's hub connection state is `None`, no `HubDirect` connection succeeded, and this PC runs no self-hosted hub. If the hub state cannot be read, nothing is sent.
3. You are connected to a game server (a mission or lobby server run by the party leader), and the carrier is subscribed.
4. The self-test echo also needs this PC to run that server, and nobody else in the session: the echo and the server's reply are broadcasts (there is no targeted send for this message type), so the self-test runs only before another player joins. If another player's client is already connected to the server when the echo arrives there, the reply is not sent and the self-test passes at the server leg.
5. Anything else needs a party of at least two, at least one other player in the session, and every other player in the session to be a member of your party (matched by Firebase user id). AI companions do not count as players.
6. Then the hello may go out. It is the only thing a player without the mod ever receives, and the game drops it unread (there is no subscriber for message type 47101 in the game, and on the unreliable channel an unknown type is skipped without a log line).
7. Everything else needs every other player in the session to have completed the handshake. The carrier is a broadcast (the game compiled no targeted send for this message type), so with one player without the mod in the session, only the hello is sent.

The solo mission started from the hub reported `private False` for the party, so the party's private flag is not part of the rule.

Hard limits in code: 200 bytes per packet, 30 packets per second in all, and per second 20 face, 2 hello, 2 announce, 6 acks, 3 goodbyes, 2 echoes. The first breach, an exception from the carrier or from the mod's own network code, a disconnect the game reports within 3 s of a send, or a failed self-test stops all sending for the session (until the next scene or game connection) with one line in the log and on the panel (`STOPPED`). Pressing Ctrl+Shift+N twice clears the stop sooner.

Everything received is checked before it is used: magic bytes, protocol version, every length and count, every face index against the table, names cleaned of control characters and capped at 64 characters, no trailing bytes. Packets from anyone but another player in the session, and anything but a hello from a player who has not completed the handshake, are dropped and counted.

### The crash guard

A fault in native game code (an access violation) cannot be caught by the mod; it ends the game. So before each network step that has not yet returned once in this run (reading the leader's server, the party's hosts, the session's hosts, mapping bodies to hosts, subscribing, the first send, the first receive), the mod writes the step's name into `UserData\CustomAvatars\net-crash-guard.txt` and deletes the file when the step returns. If the file is there at startup, the previous run died inside that step: networking stays off for this run, the log has a headline and the panel's `Net:` line says `OFF this run` with the step. Delete the file or set `net_rearm = on`, then restart, to try again. The log has a line before each of the first three runs of every step (flushed to disk at once) and a line when each step returns for the first time, so the log of a crash ends at the step that crashed.

### Turning it off

`net = off` in `settings.txt`, or Ctrl+Shift+N. Off sends one goodbye (if the gate allows it) and then nothing.

### On one PC

- `net_selftest = on`: in a mission you lead (a solo mission from the hub), with nobody in the session who has not completed the handshake, the mod sends one 12-byte echo from your client. When your PC's server receives it, a headline says `the echo reached this PC's server`; the server then sends it back to every client, which in a solo mission is only yours (AI companions drop it), and a second headline says `self-test passed: client send, server receive, server send and client receive`. A failure says which leg broke. This proves, on one PC, the subscription on both the client and the server, the hand-built subscriber delegate, the raw receive, and `SendAll` from both. It does not prove the relay to another player's PC, that another client resolves the sender's host id, or anything about the handshake with a real peer.
- `net_loopback = on`: your announce and face go through the real receive path and appear on an AI companion or the nearest other body. Sends nothing extra.
- The panel line `Net:` shows the gate (open, handshake only, closed, STOPPED), the self-test, the players found, those with the mod, those whose file is missing, and packets per second out and in. `status.md` has a `Net sync` block at the top.

### What to check in the log

Search for `Net sync`: `gate` lines (every change with its reason), `hello sent`, `handshake complete with peer #xxxx`, `announce sent`, `announce from #xxxx: ... found here as` or `NOT in the Avatars folder`, `acknowledged`, `face for #xxxx on body`, `drop:`, `STOPPED`, and every 10 s `Net sync (every 10 s)` with packets and bytes by type next to the game's own Photon traffic. Players appear only as short hashes of their host id; names and ids are never written in clear.

## What 0.9.4 changed

- **The torso no longer covers the ammo pouches after walking backward.** The first-person hips were a point in the world that followed the head with a dead zone for leaning. Walking backward with the stick left them in front of the head, and they stayed at the zone's edge after stopping (0.08 m standing, 0.33 m seated with a 0.55 m torso). `HipsFollow.cs` now carries them with the play space (`LocalRig.Base`), and walking brings them back under the head. Stick turns carry the torso's heading too. The state line logs how far the hips are in front of their place. `src/MathTest` covers it.
- **Blended materials are see-through.** Up to 0.9.3 they were drawn as cutout, so a lens over the eyes at alpha 0.74 was a solid dark shell. They now get `Vertigo/FX/Particle/Particle Lit AlphaBlend`, or the `Unlit` one if that is not loaded. `Vertigo/Character/Skin` has a fixed opaque blend state, so it cannot blend. The chosen shader was read from the game's files: `SrcAlpha OneMinusSrcAlpha`, ZWrite off, queue 3000, stereo instancing variants, lit by the main light and ambient, and alpha = base texture alpha x vertex colour alpha. Not yet seen in the headset.
- It also multiplies by the vertex colour, which the Skin shader ignores, and it always culls back faces. Meshes without vertex colours count as white.
- `blend = Vertigo/Character/Skin`, the old default that every existing `materials.txt` holds, is read as `auto`. `blend = cutout` brings the old look back; `hide` leaves blended materials out (their passes are switched off). A `[material]` section can say `alpha = blend` or `alpha = hide`.
- A shader whose render queue is below 2900 does not blend, so a blended material given one is drawn as cutout. If no blending shader is loaded, a material with a tint alpha below 0.9 is hidden and any other is drawn as cutout.
- **Cutout materials are drawn solid in this game.** No compiled pixel program of `Vertigo/Character/Skin` or `Vertigo/SimpleLit/Albedo` discards a pixel, so `_AlphaCutoff` and the `cutoff` key have no effect with them. Not changed in this version.

## What 0.9.3 changed

0.9.2 fixed the stalls on a friend's PC (120 Hz, Valve Index). His two test rounds showed three defects and two loose ends.

- **The first-person avatar was 14 % too big for a whole mission.** `FirstPerson.Multiplier` kept the highest head height held for 2 s and never let it come down. At one mission start the camera was about 2.0 m above the floor for the first seconds after spawn while the player stands 1.64 m, so it latched 1.991 m and the scale x1.146 until the game restarted; neither a rebuild nor F3 cleared it. The height now comes from `HeightEstimate.cs` (pure, tested in `src/MathTest`). It counts a sample only after the first 3 s since a reset, only while the head moves up or down slower than 0.3 m/s, and only while the floor ray and the play-space base (less its learned offset) agree within 10 cm. Its value is the 80th percentile of the last 20 s of samples after dropping those more than 0.15 m from their median, so it follows the player down as well as up. A jump of more than 0.25 m between two frames starts it over. It is reset at every scene and every build of the first-person avatar (a rebuild, F2, F3). Before the estimate, the scale now prefers the game's own value for the local player: `PlayerBodyScaler.currentScale`, read as fields from the local pawn's `SnowbreedPlayerBodyIKModule.AnimatedPlayerBodyIkView.playerBodyScaler` once a second inside a crash guard (`game body scale`), used when it is within 0.85 to 1.15, and logged as `the game's PlayerBodyScaler for you: scale …`. The announce to other players never carried this estimate: `NetSync` sends the manifest's `headHeight` and `suggestedScale`.
- **Fingers did not move in the hub on the Index PC.** `GloveMath.ScoreReading` required every finger bone to keep one common fraction of its rest length within 10 %. In the hub one bone (16) read 1.12 to 1.13 of its rest length in every frame while the others read 1.00, so the right reading (`BoneToHand`) passed only 7 and 14 times in 1200 checks and the decision failed. Curl is not needed to tell the readings apart: the wrong ones are 2 to 3 times the rest length or 21 m from the hand, and `src/GloveTest` now shows an open hand at the bind pose read correctly in all four spaces. One bone may now be off by up to 30 %, logged as `one bone allowed off`. `Glove.DecideSpace` also decides by a clear plurality after 300 checks (at least 5 sole passes and three times the next reading). A decision made from the scores is written to `UserData\CustomAvatars\glove-space.txt`, keyed by the hand config's shape (bone count and a hash of the parent list), and used at once in later scenes and runs, then checked against the scores for 600 checks (`confirmed by the scores`, or replaced when another reading has 20 sole passes and it has none). A failure after 1200 checks uses the most common remembered answer, or `BoneToHand` when none is remembered, and says `FALLBACK`. A fallback is never remembered or passed to the other hand or a new hand, so the next hand object (a scene, a rebuild) decides again.
- **Math check differences on one avatar.** `Matrix4x4.rotation` normalised each column separately, which is right for a plain TRS matrix but turns a sheared basis (a non-uniformly scaled parent over a rotated child) by degrees. It now orthonormalises in Unity's `Vector3.OrthoNormalize` order (X kept, Y square to X, Z square to both). `lossyScale` is the diagonal after the rotation is taken out, as Unity defines it, not the column lengths. `Matrix4x4.Inverse` is worked in double and rounded once. `src/MathTest` covers uniform, non-uniform, parent-scaled (sheared), centimetre-rig and negative scales against a double Gauss-Jordan inverse. The in-game `math check` line now names the operation and bone of each largest difference, with the bone's lossy scale and both values, takes a local-space difference back to world units through the bone's matrix, also compares `lossyScale`, and runs again for 10 frames every 60 s (at most 10 times), logging again only when a largest difference grew by a quarter (at most 4 more lines). The mod's posing does not use `Matrix4x4.rotation` or the inverse on avatar bones; only the glove's bind poses use the inverse, so the 0.9.2 difference could not move the avatar.
- **`Net sync STOPPED` at a normal mission end.** The game closed the connection 0.2 s after the last face send and the `Loading` scene followed 1 s later. `NetSession.OnDisconnect` now only notes a disconnect within 3 s of a send, and calls it a stop if no scene change or new connection (`Reset`) follows within 4 s (`EndOfSessionSeconds`). A scene change in that time logs `a normal end, not a stop`. `src/NetTest` covers both.
- **Remaining allocations.** `Clock` reads Unity's three time values through their icalls (three boxed floats a frame before; `fast transform access` now resolves 20 functions). The local body's `IsAnimationInitialized` was read twice a frame by the first-person code; it is read every tenth frame and shared. Mirror and peer avatars read it every 15th frame while shown and every 3rd while hidden, not every frame. The floor ray runs every third frame. `Bodies.Scan` tests a body's scene once instead of every second. The sub-sections are now always measured, with more of them (hand targets, the first-person once-a-second work, settings files, avatar loading, cameras, local rig, body scan, avatars on bodies, avatar checks, the net session read), and the `frame time` line always ends with `most il2cpp objects in:` and the top three by objects per second; `log_verbose` prints them all.

## What 0.9.2 changed

The 0.9.0 counters showed the stalls were il2cpp heap garbage made by the mod: the heap grew 4.6 MB/s with only your avatar shown and 12.3 MB/s with other avatars, against 0.2 to 0.3 MB/s for the game alone, and every 110 to 122 ms stall fell in a frame where that heap was collected.

- **Unity's math went through the interop too.** In the generated `UnityEngine.CoreModule` every member of `Vector3`, `Quaternion`, `Matrix4x4` and `Mathf` is a wrapper around `il2cpp_runtime_invoke`, and a value-type result comes back boxed on the il2cpp heap: `Quaternion * Quaternion`, `Quaternion * Vector3`, `Vector3 + Vector3`, `.magnitude`, `.normalized`, `Vector3.up`, `Mathf.Sin`, even `new Vector3(x, y, z)`. The solvers, retarget, spring bones, fingers and face eyes did tens of thousands per second. `UnityMath.cs` now defines `Vector2`, `Vector3`, `Vector4`, `Quaternion`, `Matrix4x4` and `Mathf` in the mod's own namespace, with Unity's names, memory layout and conventions, in plain managed code. Code in the mod's namespaces finds them before `using UnityEngine;`, so the solvers did not change; at the boundary they convert implicitly to and from the Unity types by reinterpreting the same bytes. `src/MathTest` checks them (layout, multiply order, rotating vectors, Euler angles in Unity's Z-X-Y order and their 0 to 360 range, look and from-to rotations, slerp, matrices stored column by column, inverse, TRS). In the game, the first 30 frames of every avatar compare the mod's math with Unity's on that avatar's live bones and log `math check: max position diff … mm, rotation … deg`.
- Other per-frame garbage removed: the floor ray reads `RaycastHit.m_Point` instead of the boxing `point` property; `GetBonePosition` goes through `Fast.Bone`; the head camera's and the body's transforms are fetched once instead of every frame; the per-second pose text is built only when it is written.
- **CoreCLR side.** The gate decision no longer formats a reason on every call (`NetGate.Decide`, text only when the decision changes), the session's per-frame collections and delegates are reused, the carrier's three callbacks are made once, the keys' state line changes only when it does, and the face socket's OSC parser reuses one string per address instead of making two per message (VRCFaceTracking sends about a hundred parameters 60 times a second). With `net = off` the session is not read and NetWatch does not run.
- **Searches with the avatar off.** With `enabled = off` nothing searches for the play space, the local renderer, your body, hands, cameras or mirrors. With it on, a search that found nothing and gave up stays given up until a real event (a scene initialised, F3, an object it had found died): "still none" no longer starts it again (`ScanSchedule.Retry`). 0.9.1 searched for a local renderer switch through a whole mission on a client, where there is none, at about 6 ms a search. Every search that takes over 1 ms is logged, and so is every other step in `scans` over 1 ms (`slow step:`).
- **Allocations per part.** The `frame time` line now has, per part, il2cpp objects per second (from `il2cpp_stats_get_value(0)`, the object counter GameAssembly.dll increments in its allocation paths; it counts every thread, so these are upper bounds) and CoreCLR kB/s (`GC.GetAllocatedBytesForCurrentThread`, exact), the total inside the mod with an estimate in kB/s, and the whole process's object rate. With `log_verbose = on` it also splits the time and allocations of retarget, mirror correction, fingers, the vanilla mesh and outline check, the first-person body IK, floor and scale, the glove hider, glove reads and remote gloves.

## What 0.9.1 changed

- **An extension channel for other mods** (StayPutVR uses channel 1 for biting). A new packet type, `Extension` (type value 24), carries a channel byte, the handshake nonce of the one player it is for (0 for everyone) and up to 64 bytes. The carrier is still a broadcast, so a packet for one player reaches every player with the mod, and the others drop it by nonce, the way `AnnounceAck` already works. The value is 24 rather than 7 so that no single flipped bit turns another type's header into it (the codec test checks every single-bit corruption).
- The public API, in `Net/NetSync.cs`, made to be found by reflection so a mod can use it without a build reference: `SendExtension(byte channel, int toHost, byte[] data)` (and a `ReadOnlySpan<byte>` overload), `TrySendExtension(..., out string why)`, the event `ExtensionReceived(int fromHost, byte channel, byte[] data)` (main thread, from `Tick`; a handler that throws is logged and does not touch the sync), `ExtensionPeers(List<int>)` (the other players who completed the handshake), `TryGetPeerPoints(host, out head, out leftHand, out rightHand)` (the bones of a player's game body, in a mission), `NearestPeerTo(point, out distance)`, and `ExtensionEveryone` for `toHost`.
- **Every existing rule applies.** `NetSession.SendExtension` goes through `NetGate` (nothing in the hub, only when every other player in the session completed the handshake) and `Send` (the hard limits). It also refuses on its own above 3 extension packets a second for all channels together, below the hard limit of 4 for the type, so a busy mod is refused instead of stopping the session. A packet for one player needs that player to have completed the handshake. Received extensions are delivered only from players who completed the handshake.
- **Old versions.** 0.9.0 and older check the type in `NetProtocol.Peek` with `Enum.IsDefined`, so type 24 reads as "not a packet of this protocol version" and goes to `NetSession.Drop`: counted, logged for the first 40 drops of a run (`drop: from #xxxx: not a packet of this protocol version`), then only counted. Nothing is stopped and no error reaches Unity's log.
- `NetCounters` arrays are indexed by type value and now have 32 slots. `status.md` has a line `extension packets (other mods)` with sent, refused and received counts and the number of listeners.
- src/NetTest covers the codec (round trips, empty data, over the limit, a forged length byte, an unknown future type), targeted and broadcast delivery over the fake network, the rate limit (refused, not stopped), a throwing handler, a player without the mod in the session, the hub, and forged packets (before the handshake, another player's nonce).

## What 0.9.0 changed

The 0.8.2 two-player session played fine but stuttered at 120 Hz. The `frame time` lines showed two causes.

- **A spike every second, even with the avatar off.** The mod searched the whole object table with `Resources.FindObjectsOfTypeAll` on fixed timers: bodies and hands every second, cameras and mirrors every 2 s, the play space and the local renderer switch every 5 s, and the hand configs again every 60 s. In a mission scene each search cost 5 to 10 ms. Now the mod takes what it needs by reference and searches only when triggered, through one schedule (`ScanSchedule.cs`, tested in `src/NetTest`):
  - Your body and hands come from the game's local renderer switch (`LocalPlayerRendererBehaviour.playerBodyIKModule`), or, when that is unreadable as it was all of the 0.8.2 session, from the local pawn (`SnowbreedPlayerGameSystem.LocalPawn`, its `SnowbreedPlayerBodyIKModule.PlayerBodyBehaviour` and `BodyReferencesModule` hands), the same route the network code uses for every player.
  - Other players' bodies and hands come from the host side of the session (`NetSync.PeerBodies`, `PeerHands`), and a body is tracked only for a player who completed the handshake and announced an avatar whose file is here.
  - A search runs only when it is triggered: a scene was initialised, the object it found died, the game names no local body or hands, or the main camera changed. While it finds nothing it runs again after 0.5, 1, 2, 4, 8, 15 and 30 s, and after eight empty runs it gives up until the next trigger. At most one search runs in a frame. Each search is logged with its trigger, the number of objects and its cost.
  - The game systems the mod reads (`NetWatch.Find`) are cached per game instance instead of walking the system list several times a second. NetWatch's diagnostic line is read every 5 s instead of every second.
- **A 110 ms stall about every 20 s while avatars were shown.** Il2CppInterop calls every Unity property through `il2cpp_runtime_invoke`, which boxes a value-type result on the il2cpp heap: every `transform.position` read was a new object for the Boehm collector, and the mod read a few thousand per second. `Fast.cs` now calls Unity's own `_Injected` icalls (position, rotation, local position, rotation and scale, lossy scale, both matrices, `activeInHierarchy`, `layer`, `isVisible`, `forceRenderingOff`) directly, after checking `m_CachedPtr`, so nothing is allocated. The hand's finger matrices are read from the `fingerBoneMatrices` field instead of the boxing property. Unity's `Time` values are read once per frame (`Clock.cs`). The game outline check reads `sharedMaterial` and names each shader once. The panel draws from cached `GUIContent`s rebuilt twice a second. The per-frame finger, floor and scale text for the log is built every 30th or 60th frame instead of every frame, and the first-person state line every tenth second after the first ten.
- **With your avatar off** nothing about your gloves is read or decided, the render callback is off, the local pawn is not read, and the hand-pair code runs only while another player's avatar is shown.
- **Glove decisions** taken on earlier hand objects in the run are taken over by new ones (a new scene) instead of being decided again.
- **The `frame time` line** now also has the number of frames in which the mod took over 2 ms and over 5 ms, the CoreCLR collections (gen 0/1/2) and allocation rate, the il2cpp heap's collections (a drop of its used size by more than 1 MB between frames), its growth per second and its size, and the stalls over 50 ms with how many fell in a frame where either heap was collected. The first window also logs the collectors' settings (incremental time slice, GC mode, CoreCLR latency mode). The CoreCLR latency mode is left as it is: the stalls lined up with the il2cpp heap's churn, and the new counters will say if CoreCLR ever is the one collecting.
- `status.md` lists every kind of scene search with its runs, the state of the fast transform access and where your body and hands came from.

## What 0.8.0 changed

- **Two keys.** F2 next avatar, F3 avatar on/off. F1 and F4 to F11 and Ctrl+Shift+N are gone. F3 off is the plain game on this PC (no mirror avatar, no first-person body, gloves shown) and announces "no avatar" to other players, so they see your normal body; on restores the avatar. F2 while off puts the avatar back on with the next file. The T-pose hold that rebuilds your avatar stays (`tpose_rebind`).
- **No more `others`.** `targets`, `others`, `others_max_files`, `others_max_avatars` and the same/cycle logic are removed. A body other than yours gets an avatar only when its player completed the handshake and announced an avatar whose file is here; every other body, AI companions included, is left completely vanilla (no mesh hiding, no glove work, no per-frame cost). `net_loopback` is removed as a setting, because it put your avatar on an AI companion; the session code it used stays, still covered by src/NetTest.
- **The panel** shows the version, your avatar (or `off`), the two keys, one line per other player with the mod (`Player #a0fa7aed: <avatar>` or `file missing: <name>`), and a warning only when something needs you (no avatar file, the avatar failed to load, networking stopped or switched off by the crash guard). `overlay_detail = on` brings back the diagnostic lines. `status.md` has a copy of the panel at the top.
- **settings.txt** leads with the keys a player might touch (`avatar`, `enabled`, `overlay`, `net`, `face`, `hand_fit`, `first_person_body`), then an "Advanced" section. A file written by an older version (no `enabled` key) is rewritten in the new layout with its values carried over (`targets = off` becomes `enabled = off`, `others_outline` and `others_detail_distance` become `player_outline` and `detail_distance`); the old file is kept as `settings-before-0.8.txt`. Keys the mod no longer reads are ignored with one log line.
- Removed settings, now fixed at their old defaults: `targets`, `others`, `others_max_files`, `others_max_avatars`, `others_hide_vanilla` (on), `others_update_when_offscreen` (off), `net_loopback`, `render_callback` (on), `hide_vanilla` (on), `local_head_radius` (0.3), `hand_roll` (0), `forearm_twist` (0.5), `onnr` (1, 0.5, 0.5, 0.5), `build_budget_ms` (4), `fp_keep_weight` (0.5), `hand_anchor` (palm), `arm_stretch` (0), `hand_lock` (on), `hand_reach_slack` (0.05), `settings_version`. `hide_gloves` is now on or off; its `material` and `blocker` modes were dead ends and are read as on (the render patch).
- The net protocol is unchanged, so 0.7.4 and 0.8.0 work together.

## What 0.7.4 changed

After the first two-player mission (0.7.2), where the handshake, announce and acknowledgements worked both ways:

- **No announced avatar was applied.** The mod maps a body to its player in `NetSync.MapBodies`. It went from the body to its entity (`PlayerBodyBehaviour.NativeEntityPositionModule.Entity`) and from there to `FirebaseUserModule.Host`, and that gave nothing for the other player's body on either PC, so the announce was stored but no body wore it. The mapping now starts from the host side: `PlayerNetworking.TryGetPawnForHost`, which already worked for the player list, then the pawn's `SnowbreedPlayerBodyIKModule.PlayerBodyBehaviour`, matched to the tracked body by object. The old route is the second try, and when exactly one unmapped body (active, not an AI companion, not the local pawn's) and one unmapped player remain, they are paired. Each decision is logged once per change (`body to host:`), and `status.md` gives the reason next to a player without a body.
- **No face packet was sent.** The face sender needs face data arriving, and none did: the face socket counted 56,922 datagrams in that mission but none set a value (no `face: data arriving` line all session), so the sender correctly sent nothing. The cause is on the input side; 0.7.4 logs up to five of the datagrams that set no value (`face: a datagram that set no value`), and the sender logs once per change why the face stream is or is not sent (`face stream`), also on the status page.
- `handshake complete (mod )`: the hello never carried the mod version (the handshake built it without one). It does now.
- **Your avatar jumped onto the other player.** In a mission the game keeps your own body switched off, so when the other player's head came within `local_head_radius` (0.3 m) of your camera, their body was taken as yours. A body mapped to another player or an AI companion is now never yours, and in a mission, where the game names the local pawn's body, no other body is.
- A hello that arrives before the once-a-second session read lists its sender is kept for 3 s instead of being dropped. The self-test runs only before another player joins (see the gate, rule 4).
- The server subscription now waits until this PC's own client has been connected for 3 s.

## What 0.7.3 changed

- **The hub was choppy with `others = cycle`.** Every other body's hand pair was assigned again once a second, and each assignment set up both gloves from scratch: a scene-wide `Resources.FindObjectsOfTypeAll<GpuSkinnedPosableHandScriptable>` per glove (sixteen in one frame with eight bodies), the space and handedness decisions again, and about 25 log lines. The cause was in `RemoteHands.Scan` since 0.5.0: the step that keeps an assignment skipped any with a negative pair id, meant as "no pair", but the pair id is the hand root's instance id, which is negative for every runtime object. So no assignment survived a scan. Now an assignment has its own `HasPair` flag and sticks until its body leaves the scene or its hand objects are destroyed (it moves only off a pair that drifted past 0.5 m, to a free pair within 0.3 m for three scans). Glove objects are cached by hand object and reused when a pair is assigned again, and the hand config search is shared by all gloves for 60 s.
- Other bodies' avatars beyond `others_detail_distance` or out of view skip fingers, mirror correction and spring bones, and their gloves are not read; out of view they are posed every fourth frame and, with `others_update_when_offscreen = off`, not skinned by Unity. The remote glove update allocates nothing per frame. The game outline check reads the materials every 15th frame instead of every third.
- The scene-wide searches no longer land in one frame: the glove scan runs a third of a second after the body scan, the camera scan off the beat, and the local rig search every 5 s once found (it searched every frame while the rig was missing).
- The log: lines are queued and written by a timer thread, so the main thread never waits for the disk; network step lines are still flushed at once. The per-second lines are behind `log_verbose`, and a summary goes out every 10 s.
- Frame timing: every 10 s the log has `frame time`: the mod's main-thread ms per frame on average and at worst, split into local avatar, other avatars, springs, hands, face, net, scans, status page and logging, and Unity's frame time with the count of frames over 11 and 22 ms. The panel shows the mod's average, and `status.md` the last line.
- `others_max_avatars` defaults to 3.

## What 0.7.2 changed

- In the first two-player run of 0.7.1 the carrier never subscribed: Il2CppInterop's `DelegateSupport.ConvertDelegate` refuses a delegate with a non-blittable struct parameter (`BufferDataNetworkMessage<User>`). The subscriber delegate is now built by hand: an il2cpp object of the `OnMessage` class whose `method_ptr` and `invoke_impl` point at the mod's native receive function, `m_target` and `method_code` at a plain il2cpp object the mod keeps, and `method` at a copy of the class's own `Invoke` method info with its pointers set to the same function (in unmanaged memory that is never freed). The field offsets of `System.Delegate` are checked against the il2cpp metadata first; a mismatch leaves the carrier off with the reason.
- The game's call into it was read from the disassembly: `Publisher<T>.InvokeSubscribers` calls `OnMessage.Invoke`, which calls `invoke_impl(method_code, receiver, sender, pointer to a copy of the message, method)`.
- The self-test now goes both ways: client to this PC's server, then back from the server to the client (`Server.SendAll`), with a headline for each leg.

## What 0.7.1 changed

- 0.7.0 crashed the game two seconds after entering the hub, in `NetSync.ReadGame`, reading `User.UserId` from the `User` that `FirebaseUserToNetworkMappingSystem.TryGetFirebaseUserForHost` returned through its `out` parameter. The interop code for that method passes an 8-byte slot for the 16-byte `User` struct and then treats the struct's first field (the user id string) as a boxed `User`, so `UserId` read a string pointer from inside a string. The pawn's `FirebaseUserModule.FirebaseUser` (`Nullable<User>`) is broken in a similar way: il2cpp boxes a `Nullable<T>` return as a boxed `T`, and the wrapper reads it as a boxed `Nullable<T>`.
- `ReadGame` now stops as soon as it knows it is in the hub: no hosts, pawns, party or carrier are touched there. In a mission no `User` is read at all: the party is the set of host ids that `TryGetHostForFirebaseUserId` gives for the string keys of `Party.Users` (its `out` parameter is a reference, which the interop code receives correctly), and a player is a party member when its host id is in that set.
- The receive path no longer goes through Il2CppInterop's delegate trampoline, which would have treated the message (passed by the game as a pointer to the raw 24-byte struct) as a boxed object. The mod builds the delegate with Il2CppInterop, points it at its own native entry point, and reads the payload string itself after checking the layout from the il2cpp metadata, the pointer, the memory and the string class.
- The crash guard and the step lines (above), and the setting `net_rearm`.

## What 0.7.0 changed

- Network sync of avatars and face tracking between players who have the mod ("Networking"). New settings `net`, `net_face_hz`, `net_selftest`, `net_loopback`; new key Ctrl+Shift+N. A player who announced an avatar wears it on your PC whatever `others` says; `others` stays a local test tool for bodies without an announce.
- The received face drives the peer's avatar through the same `FaceDriver` as your own (same smoothing, `face_stale_seconds` and overrides). Spring bones, glove hiding, mirror correction and the outline handling work on a peer's avatar as on an `others` avatar.
- Photon events as a second carrier were left out: the mod would have to raise events in the leader's Photon room, where every vanilla client and the leader's own server transceiver get them, and keeping them to players who answered a handshake needs targeted Photon sends, a second handshake and a second gate. The game's own layer already reaches every player in the session.
- The console test `src/NetTest` covers the codec, the gate, the limits, the handshake over a lossy fake network, the announce and the face.

## What 0.6.0 changed after the headset session of 0.5.0

- **The stuck, stretching paw.** In the 0.5.0 log the right glove's finger curls did not change by a degree for 22 s (23:44:37 to 23:44:59) and the render patch found the queued glove instance exactly on the hand object, while the owner walked away. So the game's own hand object and its finger matrices were both left behind (the headset was switching between controllers and hand tracking); this mod's reads were fresh. Now:
  - `hand_lock` moves the hand at most `hand_reach_slack` (0.05 m) past the arm's full reach; beyond that the arm points at the target at full length and the miss is logged.
  - A target more than 1.2 arm lengths from the shoulder, or a hand object that has not moved for half a second while its controller has moved more than 5 cm, is implausible: after 0.2 s the arm eases over 0.3 s to a rest at the side and that glove shows again, until the target has been sane for 0.5 s. Each episode's start and end is a headline with the hand object's, the controller's and the head's positions.
- **Defaults from the owner's choices**: `hand_fit = 0`, `first_person_body = full`, `others_hide_vanilla = on`, each with a one-time move of a line that is still exactly the previous default (`settings_version = 6`).
- **Other bodies' vanilla meshes** are hidden only while their avatar is shown, and put back when it is hidden or removed (the same for your own body). The 0.5.0 "built 10, removed 10" was players leaving the hub (their bodies destroyed) and the quit, not churn.
- **status.md** builds each section on its own; a failure in one (0.5.0's NullReferenceException from a destroyed body's scale in the others section) is written into that section and the rest of the page is still built.
- **The hand pair is no longer dropped when the hands drift.** The mission log showed the pair dropped twice ("drifted 0.64 m"), and each drop hid the first-person avatar and showed both gloves for a few seconds: the flash the owner saw. Now the pair goes only when its hands are gone or another pair is clearly closer; a hand that has gone wrong is handled by itself (the implausible-target rest above), so only that glove shows.
- **The game's outline of other players.** It is not a second renderer: `RemotePlayerBodyOutlineModule` uses a `SwapMaterialOutlineStrategy`, which swaps the body renderer's materials for an obscured-view material (shader `Vertigo/VertigoObscuredPlayerView`) while its raycaster finds the player behind something, when the player is downed far away, or when forced. So `forceRenderingOff` on that renderer hides the outline too. `others_outline` (above) chooses; each change of a body's outline state is logged with its distance. Drawing the avatar itself as the outline (`avatar`) needs a material that works on a Unity skinned mesh; the game's outline material is made for its GPU-skinned body (inferred: it replaces the materials of that compute-skinned renderer), so a later build has to find or build a see-through material for the avatar and switch it in from the same material check.
- **Spring bones** (`SpringBones.cs`, copied from the Dungeons of Eternity mod, the step in `SpringMath.cs` with no Unity type and tested by src/GloveTest): on the mirror instance, the first-person instance and other bodies' avatars, after each one's pose is final. Lengths and forces follow the avatar's scale and the hand_fit scale, chains under a scaled-away bone (the first-person head) are skipped and reset when they come back, every show and every jump of more than a metre resets them. The log gives per avatar the chains and colliders in the manifest, the chains simulated and skipped and why, and once a second the cost per frame.
- **Sync design** on paper only: `docs/SYNC-DESIGN.md`.

## What 0.5.0 changed after the headset session of 0.4.0

- **The paws' fingers follow the gloves on both hands.** The 0.4.0 curl lines show, on both hands, the paw's curl within a degree or two of the glove's whenever the glove's pose is live (for example a middle finger at 105 degrees on the glove and 105 on the paw); the little finger stays 10 to 20 percent less curled because the paw's chain bends differently. The mirror instance's lines show the same.
- **`hand_fit` is a blend from 0 to 1, default 0.85**: full glove size looked a little small.
- **Other bodies wear avatars on this PC** (`others`), as a test aid. Several files can be loaded at once (`AvatarLibrary`): each is read on a worker thread and built over frames within `build_budget_ms`, one at a time and only while your own avatar is not building, and its size, memory and build time are logged. Other bodies follow the game's switching on and off and their layer as the mirror instance does, get the mirror correction (wrists and ankles onto the game's bones) and take their scale from their own body.
- **Their gloves.** Each other body that wears an avatar is paired with a hand pair by distance from its own hand bones over time (taken within 0.3 m, kept within 0.5 m, replaced only by a pair 0.1 m closer for three scans; one pair per body). The pair's gloves take the local gloves' decisions (the same code builds every hand), are hidden by the same render patch, and pose the avatar's fingers. A body without a pair keeps its gloves, and the log says why.
- **The once-a-second log line per other body**: id, distance, layer, shown or not, the correction's wrist and ankle misses before and after, the hand pair decision and whether its gloves are hidden. Names stay redacted.
- **Network recon** (read only, nothing sent): see `docs/NETWORK.md` and the `Net` lines of the session log.

## What 0.4.0 changed after the headset session of 0.3.0

- **Glove hiding.** The game's hand-hidden blocker did hide the gloves, and the hand poses kept updating, but it hid the gun in the hand as well. It is now only the value `blocker`. The default `patch` is a Harmony prefix on `GpuSkinnedHandRender.Render` (RVA 0x4387C00, used by no other method; the native address is also checked at run time against the shared empty-method address). It finds, among the instances queued for drawing, the ones that sit on the two local hand objects (matrix translation within 3 cm, left flag matching) and gives them zero scale, so they draw nothing. The queue and its counts are untouched, held items, the wrist menu, the health display and the UI ray are separate renderers, and an exception turns the patch off with the gloves shown. `material` switches off every pass of the local hand render's material (`LocalPlayerRendererBehaviour.defaultHandRender` and `skinHandRender`), refuses a material another hand config also has, and restores each pass's earlier state. `patch` is the default because it touches only the two local instances and nothing that stays changed after the frame.
- **One decision of the matrices' space for both hands.** The left glove failed it (bone lengths 1.00 of rest but 14% spread, and its matrices changed only every 15 s) while the right decided bone-to-hand; both hands run the same code, so the right's decision now holds for the left. The score names the bones farthest from their rest length.
- **`fingerBoneOrientations` is the live pose**: 0.0 mm and 0.0 degrees from the matrices, so the matrices are those poses in hand space.
- **The hand config** comes from the mesh LocalPlayerRendererBehaviour's hand render draws (0.3.0 matched `RemoteHand_Rambo_Green` by bone lengths after the hands were chosen again).
- **The pair of hands is kept at the mirror.** The game moves the hands onto the body's arms there, half a metre from the controllers; the pair the game's body module names is now kept whatever the distance, and choosing the same two hand objects again keeps their decisions.
- **No glove rotation before the decisions.** The paw keeps its rest angle on the forearm (and the glove stays) until the space and the handedness of that hand are decided; 0.3.0 used the hand object's axes, which put one paw 180 degrees out for 15 s. With one shared space decision the handedness is decided as soon as three controller samples agree.
- **Finger curls in the log.** The `first person:` line gives per finger the glove's curl and the paw's, right after posing and again a frame later; the mirror's pose lines give the same. The build line says how many finger bones a skinned mesh uses.
- **`hand_fit = scale` by default** (the paws were 1.30 to 1.40 times the gloves).
- **Keys** with Win32, and the log counts OnGUI calls for the first ten seconds.
- **Real removal in `arms` and `limbs`.** The first-person instance gets copies of its skinned meshes with only the triangles whose corners are weighted to kept bones (`fp_keep_weight`), no blend shapes, built a few milliseconds per frame; renderers that are not skinned are switched off unless they hang under a kept bone. Until the copies are ready the bones are shrunk as before. `full` uses the original meshes; the mirror instance always does.
- **Legs.** The hips never go above the avatar's standing height over the floor, so at the mirror (where the head was 2.05 to 2.22 m above the ground) the feet stay on the floor and the head bone stays below the camera. While the hips move faster than 0.5 m/s the feet glide under them instead of stepping, and a foot beyond the leg's reach steps at once.

## What 0.3.0 changed after the first headset session of 0.2.0

- **The glove layout.** The game's hierarchy is `[-1, 0, 0, 2, 3, 0, 5, 6, 0, 8, 9, 0, 11, 12, 0, 14, 15]`: the five finger chains hang from bone 0, the root, and bone 1 (the game's wrist constant) is a childless child of the root. 0.2.0 looked for chains under bone 1, found none, and so gave the arms no target, hid no glove and posed no finger. The chains are now every child of the root that has children, whatever the indices (`GloveMath.FindLayout`).
- **The arms no longer depend on the fingers.** The wrist target comes from the best source the glove has: its live bones; else its rest pose carried by the hand object (fingers at rest); else the hand object alone, with its axes taken as z along the fingers and y up (an assumption; the glove then stays visible). A glove is hidden only when the avatar hand's rotation comes from the glove's own bones.
- **`fingerBoneOrientations` is not the default pose** (47 mm from the bind poses; `DefaultPose` matches them to 0.0 mm). It is now only compared with each frame's matrices and logged, to find out what it is.
- **Mirroring.** The two hands' `HandCenter` objects sit at the same place, so that test was dropped. Now: if the matrices are in hand space, the two hands' finger bases are compared directly (the same data, or mirrored along one axis); a hand whose skeleton is the other side's is mirrored along the axis found from how the two hand objects sit on their controllers (`GloveMath.ControllerMirrorAxis`, three agreeing samples while neither hand holds anything). If none is found in 30 s, that hand's rotation is not used and its glove stays.
- **The floor.** The play space's base sat 0.30 m above the local body's root whenever the body was active, and the game's own scaler measures the head from the body's root. The floor is now: the local body's root while active; else the base minus the offset learned while the body was active; else a ray cast down from the head camera (triggers and the players' layers left out); else the base.
- **The scale.** The inactive local body has scale 1 until the game switches it on and its scaler raises it (to 1.1 for the owner). The first-person scale is now the mirror instance's while it is shown, else the game's body scale last seen while the body was active, else an estimate the way the game's `PlayerBodyScaler` works (head height above the ground over the game rig's rest head height, 0.9 to 1.1). It moves at most 0.2 per second.
- **The game's equipment.** See below. The default first-person body is now arms only.
- **Build cost.** 0.2.0's longest step (45.6 ms) was logged as `mesh Pants submesh 0`, but it was the step after it, which also made the first material. A step now carries both names when it crosses from one to the next, and the materials start in a step of their own.
- **Keys and a desktop panel**, below.

### Tests without the game

`dotnet.exe run -c Release` in `src/GloveTest` runs `GloveMath.cs` (no Unity types) on a synthetic right glove built on the game's exact hierarchy, with the fingers put on the chains in shuffled order: the layout, the finger names, the handedness of the hand and of its mirror image along each axis, the four readings of the matrices, the data mirror test and the controller mirror test. 24 checks, all passing.

### The game's equipment

The ammo belt and its pouches, the holsters, the storing slots, the hip holster roots and the ammo pouch root hang under the player's root object at `Chest/Chest_Hierarchy(Clone)` (`ChestBehaviour`, `ChestCalibrationPositioningBehaviour` in the dump). They sit in front of and beside the torso, and an opaque avatar torso drawn around the player's real body covers them. Hiding triangles near them is not possible cheaply, and the game's shaders give no depth trick to rely on, so `first_person_body` decides what of the avatar is drawn in first person:

- `arms` (default): the arms and hands only. Every bone below the hips is shrunk to nothing where it stands, so the skin weighted to it collapses onto its own joint inside the body, and the upper arms are put back exactly where they were. Nothing of the torso or the legs can cover the equipment.
- `limbs`: the arms and the legs. The thighs may come near the hip holsters.
- `full`: everything but the head, as in 0.2.0.

Once a second the `first person:` line gives each piece of equipment's position relative to the avatar's chest (right, up, forward), its distance from the camera, its layer and how many renderers it has on, so the next session shows the overlap.

### Keys and the desktop panel

A text panel at the top left of the desktop window shows the avatar, the first-person state, where each hand's target comes from, whether the gloves are hidden, and the keys. It is drawn with IMGUI, so only on the desktop, not in the headset. The keys work while the game window has focus:

| Key | What |
|---|---|
| F1 | hide or show the panel |
| F2 | next avatar file; both instances are built again from it |
| F3 | re-read settings.txt now |
| F4 | `face` on or off |
| F5 | `first_person` on or off |
| F6 | `hide_gloves`: patch, material, blocker, off |
| F7 | rebuild the avatar: both instances off now, built again a second later (the T-pose reset; holding a T-pose for 1.5 s does the same) |
| F8 | `first_person_body`: arms, limbs, full |
| F9 | `hand_fit`: 0, 0.5, 0.7, 0.85, 1 |
| F10 | `others`: off, same, cycle |
| F11 | `spring_bones` on or off |
| Ctrl+Shift+N | `net` on or off (switching it on again also clears an automatic stop) |

The keys that change a setting write it into `settings.txt`. Since 0.4.0 the keys are read with Win32 `GetAsyncKeyState` while the game's window is in front: 0.3.0's Input System `Keyboard.current` stayed null all session (the game adds no keyboard device), so no key worked. The legacy `UnityEngine.Input` is never called. Reading a key does not take it from the game, so only F1 to F11 and Ctrl+Shift+N are used: the only keyboard binding in the game's code is Escape, and N needs both modifiers held, so typing never triggers it. F12 is never used, because Steam takes it for screenshots.

## Face tracking (0.4.0)

Your own avatar's face follows VRCFaceTracking on this PC. Since 0.7.0 other players who have the mod and your avatar file see it too ("Networking").

### Setting up VRCFaceTracking

1. Close VRChat. It listens on port 9000 too, and while it holds the port the mod's face tracking stays off.
2. In `%AppData%\VRCFaceTracking\VRCFaceTracking\ApplicationData\LocalSettings.json`, `OSCAddress` must be `127.0.0.1` and `OSCOutPort` must be `face_port` (9000 by default, which is VRCFaceTracking's default). `OSCInPort` must be `face_vrcft_port` (9001).
3. Start VRCFaceTracking before or after the game; the order does not matter.

The avatar needs face tracking shapes in its manifest. The exporter writes them (`faceTracking.shapes`, `eyeUseBones`, `eyeBoneLeft`, `eyeBoneRight`). The current export of the Rex avatar has 75 mapped shapes, all on `Body`, and both eye bones, so it needs no new export.

### What it opens and sends

- One UDP socket, bound to `127.0.0.1:face_port`. It cannot receive anything from another machine.
- Before binding, the mod reads the system's UDP listener table. If any program listens on that port, on any address, it logs one line, leaves face tracking off and checks again every 30 seconds. The test showed why: Windows lets a bind to 127.0.0.1 succeed while VRChat (or anything else) holds the same port on 0.0.0.0, and the mod would then take its data.
- From that same socket, one OSC message, `/vrcft/settings/forceRelevant` = true, to `127.0.0.1:face_vrcft_port`: every 5 seconds until data arrives, then every 30 seconds. Without it VRCFaceTracking sends only what a VRChat avatar declared. `face_force_relevant = off` stops it.
- No OSCQuery server and no mDNS. The Dungeons of Eternity mod found that VRCFaceTracking sends to its configured address and port whatever OSCQuery says, so neither is needed. Nothing listens on or advertises to a network interface.
- The socket is closed when `face` goes off, when a port setting changes, and on quit. Its receive thread only counts and stores values; it never touches Unity and never writes the log.

### Which copies of the avatar get the face

- The mirror instance of your own body, while it is shown. Avatars on other bodies (`targets = all`) do not.
- The first-person instance only while its head is shown. With `hide_head = on` (the default) or a `first_person_body` that shrinks the head, the head bone is shrunk away, and the mod then writes no blend shape weight and no eye bone of that copy. It tells this from the head bone's scale against the rest pose.

### How the face is driven

- Blend shapes: the manifest's `faceTracking.shapes` maps each Unified Expressions name to a renderer path under the avatar's root and a blend shape index. Several names on one shape are combined with the larger value. A name VRCFaceTracking does not send raw is read from its combined parameter (`SmileFrownLeft` for `MouthCornerPullLeft`, `JawX` for `JawLeft`, and so on), and the eyelid and gaze shapes from `EyeLidLeft`, `EyeLidRight`, `EyeLeftX`, `EyeRightX` and `EyeY`. Addresses are read under `/avatar/parameters/v2/`, `/avatar/parameters/FT/v2/` and bare `/avatar/parameters/`.
- Eyes: the manifest's `eyeBoneLeft` and `eyeBoneRight`, when `eyeUseBones` is true. Each eye turns from its rest rotation about the avatar's own up (hips to head) and right (left to right upper leg), by `face_eye_yaw` and `face_eye_pitch` at full gaze. The manifest's `eyeMaxDegrees` is logged and not used, as in the other mod, where 20 and 25 degrees looked too weak in the headset.
- Tuning per avatar: `<avatar>.overrides.json` beside the `.navatar`, as in the other mod (`min`, `max`, `gamma`, `enabled` per Unified Expressions name).
- When no data has arrived for `face_stale_seconds`, or `face` goes off, every shape eases back to its starting weight from the avatar file and the eyes to rest. After that the mod writes nothing until data comes again.

### Copied from the Dungeons of Eternity mod

| Copy | From | Changed |
|---|---|---|
| `Face/OscParser.cs` | `src/CustomAvatars/Face/OscParser.cs` | a `d` or `b` argument past the end of the datagram, or a negative blob size, ends the message instead of reading outside it |
| `Face/FaceState.cs` | `Face/FaceState.cs` | namespace only |
| `Face/UEShapes.cs` | `Face/UEShapes.cs` | comments; the list is only used to tell a face shape from other parameters here |
| `Face/FaceOverrides.cs` | `Face/FaceOverrides.cs` | a non-finite result becomes 0 |
| `Face/FaceParams.cs` | the read path of `Face/FaceDriver.cs` | pure C# for the test; also says whether a value was found; adds `LipSuckUpper`, `LipSuckLower`, `MouthDimple` and `MouthPress` to the combined table (VRCFaceTracking sends them; the other mod's table lacks them); new: which incoming parameters the avatar does not read |
| `Face/VrcftBridge.cs` | `Face/VrcftBridge.cs` | the listener table check; one socket for receiving and for the request (the other mod sent the request from a second, unbound socket); Windows' connection reset reports switched off; no logging from the thread; `Dispose` does not wait |
| `Face/FaceDriver.cs` | `Face/FaceDriver.cs` | renderers from this mod's model; shapes relax to their starting weight, not 0; weights written only when they move; eye axes from the avatar's rest pose; no peer, voice or load-screen paths |

`FaceSync.cs` (the peer stream) is not copied. `Face/FaceTracking.cs` (the socket's lifetime, which copies get a face, the log and the status lines) and `Face/FaceSettings.cs` are new.

### Test without the game

`dotnet.exe run -c Release` in `src/FaceTest`: OSC messages and bundles, every truncation and 20,000 corrupted copies, the shape mapping, the sorting of incoming names, and the socket itself on 127.0.0.1 (a datagram reaches the face state, the request reaches a stand-in VRCFaceTracking port and comes from the listening socket, a taken port is refused, including one held on 0.0.0.0, and `Dispose` returns at once). 61 checks.

`dotnet.exe run -c Release` in `src/NetTest`: the network sync without the game. Round trips of every packet type, every truncation, every single-bit corruption and 200,000 random packets; the face quantisation error bounds and the bytes per second of a realistic stream at 15 Hz; the gate over a scripted session (hub, HubDirect, solo mission, players joining with and without the mod, a stranger, net off, a stop); the hard limits and the automatic stop; the handshake between three players over a fake network that drops, duplicates and reorders packets, with a player without the mod who must receive only hellos; the announce with a missing file; the face end to end; loopback; the self-test both ways and with a broken way back; the body-to-host mapping and its fallbacks, the face-stream conditions, the early hello and the mod version in the hello. 133 checks.

### In the log

`status.md` has a section "Face tracking": whether the socket is bound, packets per second, datagrams in all, the last time data arrived, how many of the manifest's shapes are mapped and how many have data now, which eye bones are driven, which copies are driven, and the face parameters that arrive and that the avatar does not read. The session log has the socket's opening and closing, the full shape table of the first avatar, every shape that could not be mapped and why, a line each time data starts or stops, a summary every 30 seconds while it arrives, and each incoming parameter the avatar does not read, once. Search it for `face`.

### What to test

1. Start VRCFaceTracking, then the game. The panel's `Face:` line should say data is arriving.
2. At the mirror: blink, look left and right, open the jaw, smile. Does the avatar's face follow? Do the eyes turn the right way?
3. Press F4: the face eases to rest. Press F4 again: it follows again.
4. Quit VRCFaceTracking: after three seconds the face eases to rest.

## First person (0.2.0)

### Your hands

- **Which hands are yours.** Nothing in the game's object tree says so. Every player has a root object with a left and a right `GpuSkinnedPosableHandBehaviour` under it. Once a second the mod measures each pair's distance to the two controllers of your rig (`PlaySpaceBehaviour.LeftTrackerTransform`, `RightTrackerTransform`), smoothed. The pair that stays within 0.35 m is chosen; another pair takes over only after being 0.1 m closer for three scans. The game's own link, `LocalPlayerRendererBehaviour.playerBodyIKModule.handsModule`, is read and logged beside it, and the gloves are hidden only when the two agree (or the link cannot be read).
- **The glove's skeleton.** The game draws a glove from `GpuSkinnedPosableHandBehaviour.FingerBoneMatrices`, 17 matrices per hand, read straight from the native buffer. The rest pose comes from the hand's config, the `GpuSkinnedPosableHandScriptable` whose `FingerParentIndices` and `DefaultPose` match the hand's own `fingerHierarchy` and `fingerBoneOrientations` (found with `Resources.FindObjectsOfTypeAll`): its bind poses first, its default pose composed down the hierarchy second. The finger chains are the children of the hierarchy's root that have children (since 0.3.0; bone 1, the game's `posableHandWristBoneIndex`, is the wrist and a leaf). The thumb is the chain that points farthest from the other chains; the others are index, middle, ring and little by their distance from the thumb's base. The log lists the chains, the names and the rest lengths.
- **The space of the matrices.** Not known from the dump. Four readings are tested each frame: bone-to-hand, skinning matrices (bind pose included) in hand space, and the same two in world space. A reading passes when every bone keeps one common fraction of its rest length and the wrist sits on the hand object. The first reading to pass alone for 20 checks wins, with the hand at least a metre from the world origin so the hand space cannot look like world space. If nothing wins in about 40 seconds, the avatar's hands stay hidden and the gloves stay.
- **Mirroring.** The renderer takes an `isLeftHand` flag per hand, so one skeleton may be drawn mirrored for the other side. The mod measures the skeleton's own handedness (which side of the knuckle plane the fingers curl to and the thumb tip sits on) and compares it with the hand's side. If they disagree it mirrors the skeleton along the axis on which the two hands' `HandCenter` objects differ. If that axis cannot be found, that hand's avatar hand stays hidden and its glove stays.

### The avatar's hands

- Both rigs get a hand frame built the same way: forward from the wrist to the middle finger's base, up from forward crossed with the line from the little finger's base to the index finger's base. Because both are built the same way from the bones, they mean the same thing on any rig, whatever its bone axes. The avatar's hand bone gets the glove's frame times its own rest rotation in its frame.
- `hand_anchor = palm` puts the avatar's grip (the mean of its four finger bases) on the glove's grip, so the paw closes round the weapon where the glove did. `wrist` lines up the wrist joints.
- Fingers: each glove finger bone's rotation relative to its rest, measured in the glove's frame, goes onto the matching avatar finger bone (proximal, intermediate, distal in order), after the avatar bone's rest direction is turned onto the glove bone's. A finger the avatar lacks is skipped. The same finger pose goes onto the mirror instance's hands.

### Hiding the gloves

The gloves are drawn by `HandsManager` from compute buffers, so there is no renderer to switch off. The mod uses the game's own switch, `AddHandHiddenBlocker`, with one object it keeps, on your two hands only, and removes it with `RemoveHandHiddenBlocker` when the avatar is hidden or removed, when `hide_gloves` goes off, when a scene unloads and on quit. The game's `TutorialGameSystem` uses the same blocker to swap your hands for controller models during tutorials (`RemoveLeftHandHiddenBlockerDelayed`), which suggests it only affects how the hand looks. `HandBehaviour` does listen to the change (`HandlePosableHandEnabledStateChangedEvent`, then its private `SetHidden`), and what that does is not in the dump. The dump also shows that a held item can hide the hand itself (`InteractableHandle.IsHandHidden`); the log's `ShouldHideHand()` values will show when that happens.

Before and after the first call, and once a second for ten seconds after it, the log has `IsVisible`, `ShouldHideHand()`, `IsHandHidden`, `FadeFraction`, `IsHandTransitioning`, when the matrices and the hand object last changed, and whether the hand holds something. While a glove is hidden the mod watches its pose: if in one second the controller moves more than 3 cm and neither the matrices nor the hand object change, the hand has frozen, the blocker comes off for the rest of the session and `status.md` says so in capitals.

### The body

The body hangs from the head. Each frame every bone starts from its rest rotation. The head bone goes where the camera's eyes are (the eye bones' midpoint, or an estimate logged as such). The hips go one rest torso length below the head and behind it by the avatar's own rest offset, and stay put while the head leans within a dead zone (larger when seated). The spine bends between hips and head in three passes and takes a share of the head's turn. The torso turns with the head once the head has turned 40 degrees from it, and follows slowly inside that. When the head is lower than standing, the hips come down and the feet move forward by up to a thigh's length, so the knees bend and the shins stand (seated). When the hips would go below a low seat, the body bends forward at the hips instead. The feet stand on the floor and step only when the hips are a quarter of a leg away or the body has turned 30 degrees. The head bone and everything under it shrink to nothing (`hide_head`), as the Dungeons of Eternity mod's head chop does. The log gives the head camera's near clip plane.

- **Floor** and **scale**: see "What 0.3.0 changed" above.

### The mirror

The mirror instance is posed as in 0.1.0 and then corrected: each arm and leg is bent so the wrist and ankle land on the game's bone, in the plane of the game's own elbow or knee. The hand and foot keep the game's rotation. The pose lines give the miss before and after.

### Copied from the Dungeons of Eternity mod

Nothing under `src/` is linked or changed; these are copies in this folder.

| Copy | From | Kept | Changed |
|---|---|---|---|
| `ArmSolver.cs` | `src/CustomAvatars/Avatars/ArmIK.cs` | the hand's rest position restored before measuring, the collarbone yield (25 degrees at most), the split stretch, the bend in the pole's plane on a straight arm, the elbow roll toward a body-relative pole with the head clearance, the pronation split with the 75 degree wrist limit, the NaN guard, the final hand lock | the target is a position, rotation and finger direction handed in each frame, not a Transform; `HandFromTargetFrame` is gone because `AvatarHands` gives the rotation in the avatar's own bone axes; the game-rig comparison is gone; ModConfig entries became the settings `arm_stretch` (default 0, the handoff's "points at it"), `hand_lock` and `forearm_twist`, or ArmIK's defaults as constants; an arm with no target hangs at rest |
| `LegSolver.cs` | `src/CustomAvatars/Avatars/LegIK.cs` (with the 0.42.11 kneecap roll) | the foot's rest position restored first, the kneecap axis from the hip line and the hip-to-foot line stored in the thigh's frame, the continuous roll to face the hint, the closed-form bend and swing, the foot keeping its rotation | the target is a planted foot position; the hint is the body's forward, not the vanilla knee; no stretch and no foot lock |
| `TwoBone.cs` | the bend and swing of the same two files | the closed-form solve and ArmIK's bend axis | reduced to one function for the mirror correction, with the game's elbow or knee as the bend plane |
| `BodySolver.cs` head chop | `AvatarSwapper.ApplyHeadChop` | the head bone scaled to 0.0001 | always the head bone (from the manifest), no keep list |

`WalkState.cs` drives the vanilla body's Animator in the other game and has nothing to drive here; `FloorProbe.cs` is about that game's capsule and ground cast. Neither applies. `HandPoser.cs` curls fingers from controller axes; here the game gives the full finger pose, so its per-finger bend axes are replaced by matching each finger bone's direction.

## What to test

You can sit or stand for all of it. The desktop panel shows the keys.

1. Hub, before the mirror: look down. You should see the avatar's arms and hands and nothing of its torso (`first_person_body = arms`). Are the game's ammo belt and holsters visible? Press F8 once (`limbs`) and once more (`full`) to compare, then F8 again to get back to arms.
2. Hold your hands in front of you, open and close them. Are they the avatar's, and are the gloves gone? Do the fingers move?
3. Pick up a weapon, fire it and reload. Does the paw stay on the weapon? Do the weapon and the hand's displays stay visible? F6 cycles the glove hiding (patch, material, blocker, off).
4. Stand up and sit down. Do the arms follow?
5. Walk to the mirror. Does the first-person avatar keep its size? Are the mirror avatar's fingers moving, and does it show gloves too?
6. Hold a T-pose for two seconds: the avatar should disappear for a second and come back.
7. A short solo mission: look down at the floor on uneven ground.

## Reading the log

Read `status.md` first. Its sections:

- **Avatar file**: the file, its format version, counts and sizes, the build times, the longest frame and the longest single build step.
- **Materials**: per material, the source shader, the game shader chosen and why.
- **First-person avatar**: whether it is built and shown, on which layer and why, its rest measurements, the hand frames and the finger bones matched to the gloves, the worst wrist and head misses, and the last per-second line.
- **Local hands and gloves**: which pair was chosen and why, the cross-check with the game's body module, the layers and the two `LocalPlayerRendererBehaviour` values, each glove's layout (chains, fingers, rest lengths), the space its matrices were decided to be in, and the mirroring decision.
- **Glove hiding**: whether the gloves are hidden, whether hiding was turned off for the session and why, whether the hidden hand kept updating, and the state values now.
- **Mirror instance**, **Avatars on bodies**: as in 0.1.0, plus the mirror correction's misses before and after.
- **Local body**, **Body layer changes**, **Cameras**, **Failures**: as in 0.1.0.

The `first person:` line, once a second while it is shown: the head's height above the floor, the floor and every candidate, the scale and where it came from, the hips' height and how seated the pose is, the torso's and the head's headings, per arm the wrist miss, the reach used as a fraction of the arm's length, the stretch, the elbow angle, the glove's and the avatar's wrist-to-middle lengths, whether the hand holds something and whether its glove is hidden, and per leg the knee angle, the ankle's height above the floor and the miss.

To find things in `session-<time>.md`, search for `face`, `first person:`, `local hands`, `layout`, `decided as`, `handedness`, `matched to`, `glove states`, `HiddenBlocker`, `GLOVE HIDING OFF`, `local body scale`, `pose:`, `mirror correction`, `built in`, `layer`, `FAILED`.
