# StayPutVR 0.1.0

A mod for **After the Fall** that drives a shock device through the [StayPutVR](https://github.com/InconsolableCellist/StayPutVR) app. When a zombie hits you, your device fires. When a syringe heals you, it vibrates. Bite another player who allows it, and theirs fires.

The mod is named after the app it talks to. Below, "the app" is the StayPutVR desktop app.

## What it does

- **A zombie hits you: a shock.** How hard depends on how much of the health you had left the hit took. A small scratch at full health is a light shock, the same scratch when you are nearly down is a strong one, and the hit that downs you is the strongest. The app decides what "strongest" means: the mod only says how hard, from 0 to 1, and the app scales that by the max intensity you set there.
- **Only zombies, by default.** Friendly fire, your own explosives, falls and the environment do not shock. Set `sources = all` to change that.
- **A syringe heals you: a vibration**, never a shock. Bigger heals vibrate harder. It works whether you use the syringe on yourself or a teammate uses it on you. Passive regeneration, revives and health refills do not vibrate.
- **Biting.** Open your mouth and snap it shut next to another player's head or hand, and their device fires. This needs face tracking through CustomAvatars, and both players must allow it (see Biting below).

## What it never does

- It never sends anything while disarmed. It starts disarmed on a new install.
- It never changes the game. It does not touch health, damage, items or anything the game saves or sends. A bite does not damage anyone; it only fires the other player's device.
- It never shocks for a hit from another player, yourself or the environment unless you set `sources = all`.
- It never shocks more than once every 2 seconds or more than 15 times a minute (both settings). The one exception is the hit that downs you, which always fires. Hits while you are down do not fire.
- It sends nothing over the network itself. Biting goes through CustomAvatars' connection, under its rules: nothing in the hub, and nothing at all while a player without the mod is in the session.
- It has no keyboard keys.

## What you need

- **The StayPutVR app 1.5.2 or newer** for shocks. Leave OSC Query on in the app (*Settings > OSC*, on by default). The mod finds the app's port by itself and follows it when the app restarts.
- **The StayPutVR app 1.5.6 or newer** for the heal vibration. An older app ignores it.
- **CustomAvatars 0.9.1 or newer, with face tracking**, for biting only. Without it everything else works.
- MelonLoader 0.7.3.

In the app, enable the **Shock** trigger (*Integrations > OSC Triggers*) and set its max intensity and duration there. For biting, enable **Bite** too; a bite fires the app's Bite trigger at full strength. For the heal vibration, enable the vibrate trigger (app 1.5.6).

## Install

1. Install **MelonLoader 0.7.3** into the game folder, start the game once and quit.
2. Copy `StayPutVR.dll` into `<After the Fall>\Mods\`.
3. Start the game. The mod creates `<After the Fall>\UserData\StayPutVR\` with `settings.txt` and a `logs` folder.

To remove it, delete `Mods\StayPutVR.dll`.

## First test

Do the first session with the device switched off, or with the app's max intensity at its lowest. Arm, get hit by a zombie, and check that the app shows the trigger and that the session log says `fired`. Then raise the intensity.

## Arming and disarming

**Click both thumbsticks in at the same time.** Holding them for a moment (a quarter of a second) disarms. Holding them for a second and a half arms. One gesture: how long you hold it decides which way it goes, so the quick version is the one that gets you out.

Both controllers buzz when it changes: **three short strong pulses for armed, one long soft pulse for disarmed**.

The state is written to `settings.txt` (`armed = on` or `off`), so it is the same next time you play. You can also arm and disarm by editing that line, even while the game runs.

Holding both sticks can start a sprint, since the game uses a single stick click for sprinting. That is harmless.

## The panel

A small panel at the top right of the desktop window (not in the headset) shows whether you are armed, where the app is, what last happened and, if it did not fire, why. It turns amber when something is wrong: the app cannot be reached, or the mod cannot hear your hits. `panel = off` hides it.

## Biting

You need CustomAvatars with face tracking (VRCFaceTracking sending your jaw). A bite is a chomp: open your mouth wide, hold it briefly, and snap it shut. Talking, yawning and laughing do not count. It lands when your teeth meet, on the nearest other player whose head or hand is within about 40 cm of your head and in front of you.

Both sides must agree. `bite = on` lets you bite. `bite_victim = on` lets others bite you, and only while you are armed. Your mod tells the other players whether you accept bites, a biter's mod only sends a bite to a player who said yes, and your own mod checks again before your device fires. At most 6 bites a minute fire, inside the same 2-second cooldown as hits. A player without StayPutVR never receives a bite.

## Settings

`UserData\StayPutVR\settings.txt`. Saved changes apply within a second, also while you play. Delete the file to get the defaults back.

| Key | Default | What |
|---|---|---|
| `armed` | `off` | `on` sends, `off` sends nothing. The thumbstick gesture writes it. |
| `sources` | `zombies` | `zombies`: only a zombie hitting you shocks. `all`: every hit does. |
| `cooldown_seconds` | `2` | No second shock inside this window. |
| `max_per_minute` | `15` | Most shocks in a minute. `0` = no ceiling. |
| `severity_curve` | `0.5` | Below 1 makes small hits stronger, 1 is linear, above 1 makes them fainter. |
| `bite` | `on` | You can bite. |
| `bite_victim` | `on` | Others can bite you (only while armed). |
| `heal_vibrate` | `on` | A syringe heal sends a vibration. |
| `host` / `port` | `127.0.0.1` / `9001` | Where the app is, used only while it is not found over OSC Query. |
| `panel` | `on` | The desktop panel. |

## If something is wrong

Every session writes `UserData\StayPutVR\logs\shocks-<date>-<time>.md`: every hit, heal and bite the mod saw, and whether it fired (with the strength) or was held back (with the reason).

- **Nothing fires.** Is it armed? Then read the panel's `App:` line. `via OSC Query` means the app was found. `Port setting` means it was not: OSC Query is off in the app or the app is older than 1.5.2, and `port` must match the app's receive port.
- **"no damage hook".** The mod could not attach to your health. The log says why.
- **"OFF this run" / CRASH GUARD.** The game closed during one of the mod's native steps last time, so that feature stays off. The log names the file to delete (`UserData\StayPutVR\crash-guard-<feature>.txt`) to try again.
- **Biting unavailable.** The panel says why: no CustomAvatars, an older one, or no jaw value from face tracking.
