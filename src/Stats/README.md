# Stats 0.1.1

A small mod for **After the Fall**. At the end of a mission the game shows each player's kills, damage, headshots, accuracy, revives and harvest, with the best value in each row highlighted. This mod shows the same table **live, during the mission**, on a small panel on your left forearm near the wrist. Turn your wrist toward your face, as you would to read a watch, and the panel appears.

The panel lists every player in the session in rank order (by kills, then damage). Your row is in light blue with a `>` after the rank. In each column, the leader's value is yellow, as on the end screen.

```
STATS live  KIL   DMG  HS  ACC REV DWN
1>Foxipso    34  5120  12  61%   2   0
2 Bob        28     -   -    -   -   1
- : others send these at the end
```

It works with and without CustomAvatars. With it, the panel sits on your avatar's forearm. Without it, the panel follows the game's hand.

It is local and read-only. It sends nothing over the network and changes nothing in the game. Other players do not see the panel and do not need the mod.

## What you see, and why some cells are "-"

The game keeps two kinds of numbers, and the mod can only show what your PC already has:

| Column | You | Other players |
|---|---|---|
| Kills (`KIL`) | live, the game's own counter (the end screen's) | live, counted from the game's enemy death events |
| Downs (`DWN`) | live | live |
| Damage (`DMG`), headshots (`HS`), accuracy (`ACC`), revives (`REV`), harvest (`HRV`), times frozen (`FRZ`) | live, the game's own counters | **only at the end**: the game sends them to everyone when the mission ends |

Each player's game counts that player's damage, headshots and accuracy, and sends them to the others only for the end screen. Until then, those cells show `-` on the other players' rows. When the mission ends and their results arrive, the header changes to `STATS final` and every cell is filled in, so the panel then matches the end screen.

Leaders are yellow in every column except downs and frozen, where lower is better and nothing is highlighted. Downs are not on the end screen. The mod counts them from each player's health and shows them as an extra.

## Install

1. Install **MelonLoader 0.7.3** into the game folder, start the game once and quit.
2. Copy `Stats.dll` into `<After the Fall>\Mods\`.
3. Start the game. The mod creates `<After the Fall>\UserData\Stats\` with `settings.txt` and `log.md`.

To remove it, delete `Mods\Stats.dll`.

## Keys

| Key | What |
|---|---|
| F8 | Writes the current table, and every raw counter behind it, to the MelonLoader console and to `log.md`. The game window must be in front. `dump_key` changes the key or turns it off. |

## Settings

`UserData\Stats\settings.txt` is written with comments on the first run. Saved changes apply within a second, also while you play. Delete the file to get the defaults back.

| Key | Default | What |
|---|---|---|
| `enabled` | `on` | `off` hides the panel. The log and F8 still work. |
| `show_in_hub` | `off` | `on` also shows the panel in the hub. |
| `arm` | `left` | `left` or `right`: the forearm the panel sits on. |
| `show` | `glance` | `glance` shows the panel only while its face is turned toward your eyes, like a watch. `always` shows it all the time. |
| `glance_angle` | `50` | Degrees. With `glance`, how far the panel may face away from your eyes and still show. |
| `face` | `back` | `back` puts the panel on the back of the wrist (the watch side). `inside` puts it on the palm side. |
| `along` | `7` | Centimetres from the wrist toward the elbow. |
| `lift` | `5` | Centimetres off the arm, so your sleeve or avatar does not cover the text. |
| `face_eye` | `0.6` | 0 to 1. How far the panel turns from lying on the arm (0) toward facing your eye (1), like a raised watch face. |
| `toward_eye` | `4` | Centimetres the panel is moved toward your eye, so the forearm and glove stay behind it. |
| `offset` | `0, 0, 0` | Centimetres, x y z in the panel's own frame: x along the text, y up the text, z out of the face. For fine placement. |
| `tilt`, `roll`, `turn` | `0` | Degrees. Tips the top of the panel toward you or away, turns it about its face, or turns it about its vertical axis. If the text is upside down, set `roll = 180`. |
| `forearm_pitch` | `-25` | Degrees. Without CustomAvatars the mod has to guess the forearm from the controller, and this tips that guess (negative: the elbow above the controller's axis, as measured on an avatar in the first test). With CustomAvatars, F8 logs the value measured on your avatar. |
| `scale` | `1` | 0.3 to 3. Size of the panel. At 1 the letters are about 4 mm tall and the panel is about 12 cm wide with six columns. |
| `refresh` | `0.5` | Seconds between updates of the numbers, 0.25 to 5. |
| `stats` | `kills, damage, headshots, accuracy, revives, downs` | The columns, in order, up to 7. Any of `kills`, `damage`, `headshots`, `accuracy`, `revives`, `harvest`, `downs`, `frozen`. |
| `others_kills` | `on` | `off` leaves out the patch that counts other players' kills live. Their kills then show `-` until the end. Takes effect at the next start. |
| `renderer` | `auto` | `auto` uses the game's TextMeshPro and falls back to Unity's TextMesh. `tmp` or `textmesh` forces one. |
| `font` | `auto` | `auto`, or part of the name of a font the game has loaded. The log lists them. |
| `background` | `on` | A dark backing behind the text (TextMeshPro only). |
| `dump_key` | `F8` | `F1` to `F12`, or `off`. CustomAvatars uses F2 and F3. |

## The log

`UserData\Stats\log.md` (the previous session's log is kept as `log-previous.md`) records:

- which game objects were found: the player and session systems, your session tracking module, the play space, the hands, CustomAvatars;
- the panel: which renderer, font and shader it uses;
- every player joining the table, their entity id, and each time someone goes down;
- the place: hub or mission, and each change of session state;
- the full table at the session end, again 8 s later when the other players' results should have arrived, and at quit;
- for each other player, when their end-screen results arrive: their kills as the end screen has them, next to the kills the mod counted live;
- any error, in full the first time.

F8 adds the same table at any moment, plus every key in the game's tracking dictionary, the kill counts by killer id, and the forearm calibration.

## How it works

Everything was found in the interop assemblies MelonLoader generates (`MelonLoader\Il2CppAssemblies`).

- **Your counters.** The end screen is built from `SessionTrackingModule.TrackingData` (`SessionEndScreenViewBehaviour.GenerateSessionResults(TrackingData, remote results, ...)`). TrackingData holds a `Dictionary<StatKey, int>`, where a `StatKey` is an `EStatType` (Misses, Hits, Kills, Headshots, DamageApplied, Heals, HarvestCollected, FrozenSelf, ...) with optional filters (per gun, per zombie type, revive, ...). The mod builds the plain keys once and reads them with `TryGetValue` at each refresh. It reads revives as Heals with `IsRevive`, and accuracy as hits / (hits + misses). The module is reached from the local pawn (`ClientPlayerEntity.InventoryModule.sessionTrackingModule`).
- **Other players' end results.** `ClientSessionGameSystem.playerSessionDataByPawn` (`Dictionary<Entity, EndScreenSessionResults>`) is filled when each player's `EndScreenSessionResultsNetworkMessage` arrives at the end of the session. The mod reads it. That message has kills, damage, headshots, hits, shots, revives, harvest and frozen, and nothing like it is sent during the mission.
- **Everyone's kills, live.** Every client is told about every zombie death with a `KillableArgs` whose `killerId` is the killer's entity id (the game's kill feed and kill-zombies objectives use it). One read-only Harmony postfix on `ClientEnemyManager.OnEntityDeath(Entity, KillableArgs)` copies the killer id into a ring buffer, and the table matches ids to players with `EntitySystem.TryGetIdForPlayer`. The postfix checks that its instance really is the client enemy manager, and the install refuses a target whose native code is shared with another method.
- **Server score.** `SnowbreedPlayerGameSystem.PlayerScoreSystem` keeps per-player kills and deaths, synced by the server (`PlayerScoresUpdatedNetworkMessage`). It is meant for the versus modes: in the first co-op test it stayed at 0/0 for both players. The log still shows it.
- **Downs.** `ClientSnowbreedPlayerHealthModule.IsDowned` on each player's pawn, counted each time it turns on.
- **The panel.** A 3D TextMeshPro object with a font asset the game has loaded and that font's own material, so the shader is one the game's UI already draws in the headset. `<mspace>` lines up the columns, `<color>` marks you and the leaders, and `<mark>` draws the backing. It is on the layer of the game's hands (14, `PlayerPawn`), which the head camera draws and the mirror cameras do not. Its rotation comes from the controller, so it moves with your hand without lag. Its position comes from CustomAvatars' first-person forearm (read by reflection, so the mod does not depend on CustomAvatars) or from the game's hand. The numbers are rebuilt at most twice a second, and the text is handed over only when it changed, so a normal frame allocates nothing.
- **Missions only.** The panel shows while the game's session is active or ended (the end screen), not in the hub, unless `show_in_hub = on`.

**Crash guard.** Before the Harmony patch goes in, `UserData\Stats\crash-guard-kills.txt` is written. It is deleted after the first enemy death has gone through the patch, or at a clean quit. If the game closes before either, the next start finds the file, leaves the patch out (other players' kills then show `-` until the end) and says so in the log. Delete the file to try again.

## Known limits

- Other players' damage, headshots, accuracy, revives, harvest and frozen are not known until the mission ends. The game does not send them earlier.
- Other players' live kills are counted from death events. The end screen's kills come from each player's own tracking. In the first co-op test the other player had 394 kills on the end screen and 360 counted live (9% low; 6 deaths went to ids that were no player, probably explosives or companions). Your own kills match exactly, as they are read from the same counter. When the mission ends, the other players' rows switch to their end-screen numbers.
- If a player's pawn is replaced in a mission (a respawn that makes a new pawn), their downs count starts again from zero.
- Without CustomAvatars, the forearm direction is a guess from the controller's axes (`forearm_pitch`). Use `along`, `lift`, `face_eye`, `toward_eye`, `offset` and the angles to place the panel.

## Changes

- **0.1.1** (after the first VR test): the arm covered the panel, which lay flat on the forearm 3.5 cm up. The panel is now a raised watch face: 5 cm off the arm, turned 60% of the way toward your eye and moved 4 cm toward it (`lift`, `face_eye`, `toward_eye`). "Glance" still uses the arm's own direction, so the panel still hides when you turn your wrist away. `forearm_pitch` is now -25, from the avatar forearm measured in that test. A settings file from 0.1.0 that still has the old `lift` and `forearm_pitch` is moved to the new values; values you changed stay. F8's list of tracking keys no longer fails on keys without a gun filter. With `others_kills = off`, other players' kills show `-` (the server score is 0 in missions).

## Test plan

The first session should answer whether the numbers are right, and where the panel sits.

**Solo mission, with CustomAvatars:**

1. Start a mission. In the MelonLoader console, look for `kill hook: installed`, `panel: made with TextMeshPro, font ..., shader ...` and `place: session Active ... (mission: the panel may show)`.
2. Turn your left wrist toward your face. The panel should appear on the back of your forearm, near the wrist, with your name, a `>` and the numbers. Turn the wrist away and it should disappear. Note whether it is in the right place, the right way up, readable, and not hidden inside your sleeve or avatar.
3. Kill some zombies, take some shots that miss, and get a headshot. The numbers should change within about half a second. Press **F8** now and then (the game window must be in front).
4. Finish the mission. At the end screen, compare the panel (now `STATS final`) and the `session ended` table in the log with the end screen: kills, damage, headshots, accuracy, revives, harvest. Note any that differ.
5. Back in the hub, the panel should not show.

**Co-op mission with a friend (they do not need the mod):**

6. During the mission your friend's row should show kills and downs changing live, with `-` in the other columns. Their kills should rise when they kill, not when you do. Check that the leader of each column is yellow and that the order follows kills.
7. At the end, their row should fill in (`end-screen results arrived for ...` in the log) and match the end screen. The log line gives their end-screen kills next to the kills the mod counted live, and the server score. Note how far apart they are.

**Without CustomAvatars** (F3 turns your avatar off, or remove its DLL): the panel should follow the game's glove. If its angle is off, try `forearm_pitch`, `roll`, `tilt` and `along`, and note the values that work.

**Send:** `UserData\Stats\log.md` and the notes from each step. If the game closed, also send `crash-guard-kills.txt` if it exists.
