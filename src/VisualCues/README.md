# VisualCues 0.1.0

A mod for **After the Fall** that shows on screen what a Deaf or hard-of-hearing player would otherwise have to hear. It is a port of the **VisualCues mod for Dungeons of Eternity** (same author): the markers around your view, the noise cue and the networked call come from that mod, and the After the Fall cues below are new.

- **Calls.** Double-click a thumbstick and every other VisualCues player in your session gets a marker pointing at you, with your name and distance. It goes away when they reach you.
- **Enemy noise.** An enemy you cannot see that moans, shouts, attacks or walks nearby gets a short marker in its direction with its distance. It turns red and keeps pulsing when the enemy is close, and says *closing* when it is coming at you. Turn to face it and the marker goes away.
- **Swarms.** When a horde arrives from one side (several enemies appearing in one direction within a few seconds), a **SWARM** marker with the count points at it and follows it in.
- **Big enemies.** A Smasher, Jock, Brute or other special enemy that appears or roars gets a pink marker with its name.
- **Combat.** **COMBAT** flashes when a fight starts, the moment the game's music changes.
- **Drawers, lockers and doors.** When someone else opens one, a yellow marker labelled DRAWER, LOCKER, DOOR and so on points to it.
- **Teammate down.** A teammate (or AI companion) who goes down gets a white marker with an X and their name until they are back up.
- **Sound rules.** Any other game sound whose name contains a word you choose (alarm, siren, scream ...) can get its own marker.

Everything except the call works in any session, whoever else is in it, and needs nobody else to have the mod. The mod never changes the game, your profile or your progress.

## How the markers look

The markers float about a metre in front of your eyes. A marker whose source is in view is a thin circle around it. One that is out of view is a short arc on a ring around the middle of your view, on the side of the shorter turn, with a small tip pointing the way to turn; a source behind you says *behind*. Markers pulse when they appear and fade out at the end.

| Colour | Cue |
|---|---|
| Cyan | A call |
| Orange, red when close | Enemy noise |
| Pink | Big enemy, swarm (pink-red, keeps pulsing) |
| Yellow | Drawer, locker, door |
| White with an X | Teammate down |
| Violet | A sound rule |

The game has its own close-enemy marker: with the game's *enemy attack telegraph* option on, an enemy that is after you shows a marker when it starts an attack. Keep it on; VisualCues adds to it.

## The call

**Double-click the right thumbstick** (the turning stick). The hand buzzes and *Call sent* flashes. Every other player in the session with VisualCues sees a cyan marker labelled *CALL* and your name, for 8 seconds. Calling again restarts it. Walk to within 6 metres of the caller while facing them and it goes away.

- The left stick's click is sprint in this game, so the right stick is the default. Left-handed players who swapped the sticks can set `call_stick = left`.
- A double click while the other stick is held in does nothing, so it never clashes with StayPutVR's "both sticks" gesture.
- If *Nobody to call* flashes instead, the session log says why.

**The call needs CustomAvatars 0.9.1 or newer** on every player in the session, because it travels on CustomAvatars' connection under its rules: nothing in the hub, and nothing at all while a player without CustomAvatars is in the session. VisualCues only sends to players who also have VisualCues (each copy says hello on CustomAvatars' connection first). It sends nothing to anyone else, and nothing to Steam or the internet. A hearing player who only wants to send calls can set `call_show_incoming = off` and turn the other cues off.

## Install

1. Install **MelonLoader 0.7.3** into the game folder, start the game once and quit (see the [main README](../../README.md)).
2. Copy `VisualCues.dll` into `<After the Fall>\Mods\`.
3. For calls, also install **CustomAvatars 0.9.1 or newer**. Everything else works without it.
4. Start the game. The console shows `VisualCues 0.1.0, a port of the Dungeons of Eternity mod ...` and `Patches: 4 installed, 0 refused, 0 failed.`

To remove it, delete `Mods\VisualCues.dll`.

## Settings

`UserData\VisualCues\settings.txt`, created on the first start. Saved changes apply within a second, also while the game runs. Each setting has a comment above it. The main ones:

| Setting | Default | What it does |
|---|---|---|
| `enabled` | `on` | Everything on or off. |
| `call_stick` | `right` | `right`, `left` or `either`. |
| `call_press` | `double` | `double`, `single`, or `hold` (`call_hold_seconds`). |
| `call_show_incoming` | `on` | Show other players' calls. |
| `call_dismiss_meters` | `6` | The caller's marker goes away this close, facing them. |
| `call_duration_seconds` | `8` | How long the caller's marker stays. |
| `noise_range_meters` | `20` | Enemies farther away get no noise marker. |
| `noise_urgent_meters` | `6` | Closer than this, the noise marker turns red and keeps pulsing. |
| `swarm_min_count` | `5` | This many enemies from one direction within `swarm_window_seconds` (6) is a swarm. |
| `big_enemy` | `on` | Special and boss enemies. |
| `handles` | `on` | Drawers, lockers and doors others open. |
| `teammate_downed` | `on` | Downed teammates. |
| `sound_rule_words` | `alarm=ALARM, siren=ALARM, ...` | `word=LABEL` pairs matched against the game's sound names. |
| `hud_scale` | `1` | Bigger or smaller markers and text. |
| `hud_distance` | `1.2` | How far in front of your eyes the markers float, in metres. |
| `log_sounds` | `on` | Log the game's sounds for tuning. Turn off once tuned. |

## Keys

With the game window in front: **Ctrl+Shift+1** test cue (marks the nearest enemy, or puts a TEST marker 15 m to your right), **Ctrl+Shift+2** send a call, **Ctrl+Shift+3** fake an incoming call 8 m behind you, **Ctrl+Shift+4** write every sound event the game has to `UserData\VisualCues\fmod-events.txt`. The function keys are left alone: CustomAvatars, Stats and Backpack use them and read the bare key, so even Ctrl+Shift+F6 would also fire Backpack's F6.

## Logs

The console prints `[VisualCues]` lines; `MelonLoader\Latest.log` keeps them. `UserData\VisualCues\logs\cues-<time>.md` has the full record: every cue raised (what, distance, direction), every call sent, received and acknowledged, every sound near you with its name and what the mod made of it, the names of special enemies, and a list of the sounds heard at each level change. Send that file when something is wrong.

## What it does not cover yet

- Enemies you hear only through walls but that make no sound the mod can put down to them.
- What the radio and the game's characters say: the game's own subtitles cover that.
- Gunfire from teammates, and the direction of a teammate talking on voice chat.
- A teammate's ping or emote: the game has none to read.

## Test plan for 0.1.0

The mod has not been in a headset yet. Each step names the log line that proves it.

**Solo (no other players)**

1. Start the game. The console must show `Patches: 4 installed`. If any is REFUSED or FAILED, the line says which cue is affected.
2. In the hub, press **Ctrl+Shift+3**. A cyan *CALL Test call* arc must show behind you. Turn to it: it becomes a circle. Walk to it: it goes away within 6 m (`dismissed` in the log). This proves the HUD and the font (`HUD font captured`, `HUD markers use shader`).
3. Double-click the **right** stick. *Nobody to call* must flash, and the log must say `Call from right NOT sent: ...` with the reason. Click the **left** stick twice: nothing (sprint toggles, as the game does). Hold both sticks: nothing from VisualCues.
4. Start a mission. Within a few seconds the log must show `First positioned sound seen` and `enemy N: type ...` lines. Press **Ctrl+Shift+1** near an enemy: an orange marker on it.
5. Let enemies come at you from behind and the sides without looking. Expect orange arcs on their side, red and pulsing when close, *closing* when they rush, *ALERT* when one notices you. `cue noise:` lines give the direction and distance of each. Note any you heard but did not see marked.
6. At a horde (a crowd running in from one side), expect a **SWARM** marker (`Cue swarm:`). If none came, the `enemy` lines say whether they had `starts aggro True`; try `swarm_aggro_only = off`.
7. When a Smasher or other special appears, expect a pink marker with its name (`Cue big enemy:`). If the name is missing, the `enemy` line with `(special)` shows its skin name.
8. When the fight starts, *COMBAT* flashes (`Cue combat:`).
9. Open a drawer and a door yourself: no marker (`opened by you` in the log). Watch an AI companion open one, if they do.
10. Press **Ctrl+Shift+4** once in a mission and keep `fmod-events.txt`; with the end-of-level sound list in the log it shows which words to put in `sound_rule_words`.

**Co-op (two players, both with CustomAvatars 0.9.1+ and VisualCues 0.1.0)**

1. In the mission, both logs must show `net: VisualCues player #xxxx found` and `hello from`. The 30-second `status:` line shows `1 with VisualCues`.
2. Player A double-clicks the right stick. A sees *Call sent* and feels the buzz; A's log shows `call #1 sent` and `#xxxx got it`. B sees a cyan marker *CALL* and A's name; B's log shows `Call received from #xxxx "name", N m away`.
3. B walks to A while facing them: the marker goes away within 6 m. A calls from behind a wall: B's marker points through it and follows A as A moves.
4. A opens a drawer, a locker and a door near B but out of B's view: B sees DRAWER / LOCKER / DOOR markers (`cue handle`). If B sees OPENED instead, the logged path gives the word to add.
5. A goes down: B sees a white X marker *DOWN* and A's name until A is revived.
6. With a third player who has no CustomAvatars: a call must give *Nobody to call* on both, and that player must notice nothing at all.
