# VisualCues 0.3.0

A mod for **After the Fall** that shows what a Deaf or hard-of-hearing player would otherwise have to hear. It is built for a player who can see fine: it stays out of the way, at the edge of the view, and draws nothing on what you are already looking at. It is a port of the **VisualCues mod for Dungeons of Eternity** (same author): the call and the noise cue come from that mod, and the After the Fall cues below are new.

- **Enemy noise.** An enemy that moans, shouts, attacks or walks nearby **beside or behind you** gets a slim orange arc at the edge of your view, on the side to turn to. Close enemies make it red, and it pulses while an enemy is close or closing in. No text. Noises from one direction share one arc, and at most two arcs show (`noise_max_markers`, up to 3). Turn to look and it goes away.
- **Swarms.** When a horde arrives from one side, a pink arc with the word **SWARM** points at it. One per wave.
- **Special enemies.** When an Eater, Jock, Brute, Gunner, Charger, Loot Goblin or other special appears or roars outside your view, a pink arc with its kind (*EATER*) points at it. Only the nearest one shows.
- **Combat.** A small **COMBAT** line low in your view for 2 seconds when a fight starts (the moment the game's music changes), and **OUT OF COMBAT** once the fight has been over for 8 seconds.
- **Calls.** Double-click a thumbstick and every other VisualCues player in your session gets a cyan arc pointing at you with your name, and *<name> calls you*.

Off by default, each one setting away: drawers, lockers and doors others open (`handles`), a teammate going down (`teammate_downed`), sound rules for alarms and the like (`sound_rules`), and a text line naming each special (`big_enemy_notice`).

Everything except the call works in any session, whoever else is in it, and needs nobody else to have the mod. The mod never changes the game, your profile or your progress.

## How it looks

Nothing is ever drawn on something in view. "In view" means within `view_angle` (60 degrees) left or right of where you face; up and down do not count, so an enemy on the ceiling ahead of you, or behind a wall in front of you, gets nothing. Anything outside that gets a short, slim arc on a ring around the middle of your view: right of you on the right side of the ring, behind you at the bottom, left of you on the left, with a small tip pointing the way to turn. Arcs pulse once when they appear and fade out at the end.

| Colour | Cue |
|---|---|
| Orange, red when close | Enemy noise (no text) |
| Pink | Swarm (*SWARM*), special enemy (*EATER*, *JOCK* ...) |
| Cyan | A call (the caller's name) |
| Small text, low in the view | COMBAT, OUT OF COMBAT, *<name> calls you* |

The only marker ever drawn on something you are looking at is a faint thin circle on a caller (`call_in_view_marker = off` removes it too).

The game has its own close-enemy marker: with the game's *enemy attack telegraph* option on, an enemy that is after you shows a marker when it starts an attack. Keep it on; VisualCues adds to it.

### Deaf preset

0.3.0's defaults are the deaf preset: noise, swarm and special arcs, the small combat line and calls, nothing else. To make it quieter still, set `noise_max_markers = 1`, `hud_opacity = 0.35` or `combat_flash = off`; to see more of the sides, lower `view_angle` (45) so enemies just beside you also get an arc. A hearing player who only wants to send calls sets `call_show_incoming = off`, `noise = off`, `swarm = off`, `big_enemy = off` and `combat_flash = off`.

## The call

**Double-click the left thumbstick.** The hand buzzes and *Call sent* flashes. Every other player in the session with VisualCues sees *<name> calls you* and a cyan arc with your name, for 8 seconds, however near or far you are (looking at you, a faint thin circle instead). Calling again restarts it.

- The left stick's click is also the game's sprint, so the double click toggles sprint twice. With toggle sprint you end up as you were; with other sprint modes you may get a short sprint. Set `call_thumbstick = right` (or `either`) to use the right stick instead.
- To have the marker go away when you reach the caller, set `call_clear_meters` (for example `6`).
- A double click while the other stick is held in does nothing, so it never clashes with StayPutVR's "both sticks" gesture.
- If *Nobody to call* flashes instead, the session log says why.

**The call needs CustomAvatars 0.9.1 or newer** on every player in the session, because it travels on CustomAvatars' connection under its rules: nothing in the hub, and nothing at all while a player without CustomAvatars is in the session. VisualCues only sends to players who also have VisualCues (each copy says hello on CustomAvatars' connection first). It sends nothing to anyone else, and nothing to Steam or the internet. A hearing player who only wants to send calls can set `call_show_incoming = off` and turn the other cues off.

## Install

1. Install **MelonLoader 0.7.3** into the game folder, start the game once and quit (see the [main README](../../README.md)).
2. Copy `VisualCues.dll` into `<After the Fall>\Mods\`.
3. For calls, also install **CustomAvatars 0.9.1 or newer**. Everything else works without it.
4. Start the game. The console shows `VisualCues 0.3.0, a port of the Dungeons of Eternity mod ...` and `Patches: 4 installed, 0 refused, 0 failed.` (0.1.0 showed `0 installed, 4 refused`; that was its bug.)

To remove it, delete `Mods\VisualCues.dll`.

## Settings

`UserData\VisualCues\settings.txt`, created on the first start. Saved changes apply within a second, also while the game runs. Each setting has a comment above it. The main ones:

| Setting | Default | What it does |
|---|---|---|
| `enabled` | `on` | Everything on or off. |
| `view_angle` | `60` | Degrees left or right of where you face that count as in view. Nothing is drawn for anything inside it. |
| `noise` | `on` | Arcs for enemy noise outside your view. |
| `noise_max_markers` | `2` | Most noise arcs at once, 1 to 3. One arc per direction. |
| `noise_range_meters` | `20` | Enemies farther away get no arc. |
| `noise_urgent_meters` | `6` | Closer than this the arc turns red and pulses. |
| `swarm` | `on` | The SWARM arc. `swarm_min_count` (6) enemies from one direction within `swarm_window_seconds` (6) is a swarm; none again for `swarm_cooldown_seconds` (20). |
| `big_enemy` | `on` | The special-enemy arc, within `big_enemy_range_meters` (80). |
| `big_enemy_notice` | `off` | Also a small text line naming each special. |
| `combat_flash` | `on` | The small COMBAT / OUT OF COMBAT line. |
| `combat_flash_seconds` | `2` | How long it stays. |
| `combat_end_seconds` | `8` | How long the fight must be over before OUT OF COMBAT. |
| `call_thumbstick` | `left` | `left`, `right` or `either`. |
| `call_press` | `double` | `double`, `single`, or `hold` (`call_hold_seconds`). |
| `call_show_incoming` | `on` | Show other players' calls. |
| `call_in_view_marker` | `on` | A faint circle on a caller you are looking at. |
| `call_clear_meters` | `0` | Above 0, the caller's arc goes away this close, facing them. |
| `call_duration_seconds` | `8` | How long the caller's arc stays. |
| `handles` | `off` | Arcs toward drawers, lockers and doors others open. |
| `teammate_downed` | `off` | A small *<name> is down* line. |
| `sound_rules` | `off` | Arcs for game sounds matching `sound_rule_words`. |
| `hud_size` | `1` | Size of arcs and text; 1 is about half what 0.2.0 drew. |
| `hud_opacity` | `0.5` | How solid arcs and text are, 0.15 to 1. |
| `hud_text_degrees` | `28` | How far below straight ahead the text lines sit. |
| `hud_ring_degrees` | `24` | Radius of the ring the arcs sit on. |
| `hud_distance` | `1.2` | How far in front of your eyes the HUD floats, in metres. |
| `log_sounds` | `off` | Log the game's sounds for tuning. |

**Upgrading from 0.2.0.** The first start of 0.3.0 updates your settings.txt once and keeps the old one as `settings.txt.bak-0.2`. Your own values and comments stay. Keys 0.3.0 no longer reads are commented out with the reason: `noise_seen_angle` and `noise_facing_angle` became `view_angle` (a value you changed is carried over, the larger of the two), `hud_scale` became `hud_size` (not carried over, because the new size 1 is already about half the old one), and `noise_include_visible` and `hud_show_distance` are gone. A setting still at its 0.2.0 default takes the quieter 0.3.0 default: `noise_max_markers` 8 to 2, `combat_flash_seconds` 4 to 2, `combat_end_seconds` 4 to 8, `swarm_min_count` 5 to 6, `big_enemy_duration_seconds` 6 to 4, and `handles`, `teammate_downed`, `sound_rules` and `log_sounds` off. New keys are added with their defaults. Unknown keys are logged and otherwise ignored.

## Keys

With the game window in front: **Ctrl+Shift+1** test cue (an arc toward the nearest enemy outside your view, or a TEST arc toward a point 15 m to your right), **Ctrl+Shift+2** send a call, **Ctrl+Shift+3** fake an incoming call 8 m behind you, **Ctrl+Shift+4** write every sound event the game has to `UserData\VisualCues\fmod-events.txt`. The function keys are left alone: CustomAvatars, Stats and Backpack use them and read the bare key, so even Ctrl+Shift+F6 would also fire Backpack's F6.

## Logs

The console prints `[VisualCues]` lines; `MelonLoader\Latest.log` keeps them. `UserData\VisualCues\logs\cues-<time>.md` has the full record: every cue raised (what, distance, direction), every call sent, received and acknowledged, every sound near you with its name and what the mod made of it, the names of special enemies, and a list of the sounds heard at each level change. Send that file when something is wrong.

## What it does not cover yet

- Enemies you hear only through walls but that make no sound the mod can put down to them.
- What the radio and the game's characters say: the game's own subtitles cover that.
- Gunfire from teammates, and the direction of a teammate talking on voice chat.
- A teammate's ping or emote: the game has none to read.

## Test plan for 0.3.0

0.2.0's second headset run (2026-12-11, two players) logged 1744 noise cues, 419 special-enemy cues (401 of them ordinary enemies' arrival roars taken for a special's) and 104 swarm cues in 28 minutes, and drew a circle and a label on enemies in view, on the ceiling and behind walls. 0.3.0 draws nothing in view, merges noise by direction, takes only real specials, keeps one swarm per wave and moves all text low and small. Each step names the log line that proves it.

**Solo**

1. Start the game. The console must show `VisualCues 0.3.0` and `Patches: 4 installed`. The session log says `brought settings.txt up to 0.3.0` once, with what it changed; `settings.txt.bak-0.2` holds the old file.
2. With `keys = on`, in the hub, press **Ctrl+Shift+3**: a cyan arc with *Test* at the bottom of the ring (the call is 8 m behind you). Turn round to face it: the arc goes and a faint thin circle shows instead.
3. Press **Ctrl+Shift+1** with no enemy around: a pink arc with *TEST* on the right of the ring for 5 s. Turn right to face it: it goes away.
4. In a mission, stand still and let enemies come from behind and the sides. Expect at most two orange arcs, one per direction, red and pulsing when one is close, and no text on them (`noise arc behind-left: nearest enemy ...`). Look at the enemies, including any on the ceiling or behind a wall in front of you: nothing is drawn on them.
5. At a horde, one *SWARM* arc (`Cue swarm:`), and for 20 s after it `swarm: N more enemies within the cooldown ... joined the swarm on show` instead of new ones.
6. Ordinary enemies' roars give no pink arc and no text. A real special outside your view gives one pink arc with its kind (`Cue big enemy: EATER appeared ...`); in view, the line ends `(in view: nothing drawn)`.
7. A fight start shows a small *COMBAT* low in the view for 2 s; *OUT OF COMBAT* once it has been over 8 s (`Cue combat:`).

**Co-op (two players with CustomAvatars 0.9.1+ and VisualCues; 0.2.0 and 0.3.0 can call each other)**

1. Player A double-clicks the left stick out of B's view: B sees a cyan arc with A's name and *A calls you*, small and low. B turns to A: a faint circle on A, nothing else.
