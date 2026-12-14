# CustomAvatars 0.9.4

Wear your own avatar in **After the Fall**. You see it in the hub mirror and when you look down in first person, and its own hands stand in for the game's gloves. Its face follows VRCFaceTracking if you run it. Friends who also have the mod see your avatar, and its face, in your missions.

The technical notes (how the avatar is built and posed, the network design, every version's changes) are in [docs/DEVELOPER.md](../../docs/DEVELOPER.md).

## Install

1. Install **MelonLoader 0.7.3** into the game folder, start the game once and quit.
2. Copy `CustomAvatars.dll` into `<After the Fall>\Mods\`.
3. Start the game once more. The mod creates `<After the Fall>\UserData\CustomAvatars\`, with `settings.txt` and an empty `Avatars` folder.
4. Put your avatar in `UserData\CustomAvatars\Avatars\`. An avatar is two files: `<name>.navatar` and `<name>.manifest.json`.

## Making an avatar file

Import `Avatar Exporter (DoE + AtF).unitypackage` into the Unity project of your VRChat avatar. Select the avatar, then click **Tools > Foxipso > DoE Avatar Export > Export Selected Avatar + Neutral File (After the Fall)**. Unity writes `<name>.navatar` and `<name>.manifest.json` into `<avatar project>\DoEExport\`. Copy both into the Avatars folder.

## Keys

The game window must be in front.

| Key | What |
|---|---|
| F2 | next avatar (the next file in the Avatars folder) |
| F3 | your avatar on or off. Off is the plain game on this PC, and other players see your normal body |

Holding a T-pose (arms straight out at shoulder height) for 1.5 seconds rebuilds your avatar, if it ever looks wrong.

The small panel at the top left of the desktop window shows your avatar, the two keys, and the other players who have the mod.

## Playing with friends

- Everyone needs the mod, and everyone needs everyone else's avatar files (the `.navatar` and the `.manifest.json`) in their Avatars folder. Swap the files before you play. The mod recognises a file by its contents, so the file name does not matter, but an edited or re-exported file does not match. There is no file transfer.
- In a mission or lobby with your party, each player's mod says hello to the others. The ones that answer exchange which avatar they wear and their face tracking. The panel lists them: `Player #a0fa7aed: <their avatar>`, or `file missing: <name>` when you lack their file. Then that player looks normal to you.
- Nothing is ever sent in the hub. A player without the mod only gets the tiny hello, which their game drops unread, and as long as one player in the session lacks the mod, nothing else is sent.
- AI companions are never changed.
- To switch networking off, set `net = off` in `settings.txt`.
- Other mods can send a few small messages through the same sync (0.9.1). StayPutVR uses it for biting. Those messages follow every rule above: nothing in the hub, and nothing while a player without the mod is in the session. Players on 0.9.0 or older drop them.

## Settings

`UserData\CustomAvatars\settings.txt`. Saved changes apply within two seconds, also while the game runs. The defaults need no editing.

| Key | Default | What |
|---|---|---|
| `avatar` | `auto` | the avatar file name without `.navatar`, or `auto` (the first by name). F2 changes it |
| `enabled` | `on` | your avatar on or off. F3 changes it |
| `overlay` | `on` | the panel at the top left |
| `net` | `on` | show your avatar to friends with the mod, and theirs to you |
| `face` | `on` | face tracking from VRCFaceTracking |
| `hand_fit` | `0` | 0 keeps your avatar's own hand size, 1 makes the hands the size of the game's gloves |
| `first_person_body` | `full` | what you see when you look down: `arms`, `limbs` or `full` (everything but the head) |

Below those, the file has an "Advanced" section that is normally left alone.

## Face tracking

Run VRCFaceTracking and point its OSC output at `127.0.0.1`, port `9000`: `OSCAddress` and `OSCOutPort` in `%AppData%\VRCFaceTracking\VRCFaceTracking\ApplicationData\LocalSettings.json`. VRChat must not be running, because it holds the same port. The mod only listens on `127.0.0.1`.

## Troubleshooting

- **Read `UserData\CustomAvatars\status.md` first.** It is rewritten every five seconds and starts with what the panel shows. The full log of each session is the `session-<time>.md` beside it.
- **The game stutters:** the session log has a `frame time` line every 10 s with how long the mod took per frame and how often the game's memory was cleaned up. Send those lines to the mod's author.
- **No avatar:** the panel says so when the Avatars folder has no `.navatar` file. Check that both files of the avatar are there.
- **A friend looks normal:** their line on the panel says `file missing: <name>` (copy their files into your Avatars folder) or `avatar off`. If they have no line at all, their mod did not answer: check that they run the mod, that you are in a mission or lobby together, and that `net = on` on both PCs.
- **"Networking is off this run":** the game crashed inside the mod's network code last time. The mod keeps networking off for one run so the game stays playable. Delete `UserData\CustomAvatars\net-crash-guard.txt` to try again, and send the session log to the mod's author.
- **Your fingers do not move but the hands do:** the mod decides once how the game's finger data is to be read and keeps the answer in `UserData\CustomAvatars\glove-space.txt`. Delete that file to make it decide again, and send the session log (its `FingerBoneMatrices` lines) to the mod's author.
- **Your face does not move:** check that VRCFaceTracking sends to `127.0.0.1:9000` and that VRChat is closed. The log's `face:` lines say whether data arrives.
- **A see-through part looks wrong:** in `UserData\CustomAvatars\materials.txt`, add a section `[material <name>]` with `alpha = opaque` (solid) or `alpha = hide` (not drawn). The material names are in the session log.
- **Uninstall:** delete `Mods\CustomAvatars.dll`. Nothing else in the game is changed.
