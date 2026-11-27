# LaserBeam 0.2.0

A small mod for **After the Fall**. When a gun has the laser attachment, the game draws only a dot where the laser hits. This mod adds a thin, softly glowing beam of light from the laser on the gun to that dot, in the colour you chose for the laser in the game's settings.

The beam is bright in the middle with soft edges. It fades in over the first few centimetres from the gun and gets dimmer with distance, so a long beam does not look like a solid bar. A faint glow also lights the surface around the dot, with a slight flicker like laser speckle. When the laser hits nothing (no dot), a short beam fades out in front of the gun.

Since 0.2.0 the beam behaves like light scattering in air:

- Its brightness varies along its length in soft patches, like haze drifting through it. The patches belong to the air, not to the gun, so they stay in place when you move the gun.
- Small dust specks twinkle briefly where the beam catches them, within a few metres of you.
- Where the beam passes through smoke, steam or dust effects in the scene, it gets brighter, wider and softer. Thicker scene fog makes the whole beam a little denser.
- It is a little brighter in dark places and fainter in daylight.
- It is brighter when you look along it than from the side, as real scattered light is, without turning into a glare bar at your own gun.

The mod follows the game's own rules for when the laser is on. You see a beam exactly when the game draws the dot: on guns you are holding that have the laser attachment, with the laser setting on. Other players' guns get no dot from the game on your PC, so they get no beam either.

It is visual only and local to your PC. It sends nothing over the network and changes nothing in the game: no damage, no aim, no settings. Other players do not see the beam.

## Install

1. Install **MelonLoader 0.7.3** into the game folder, start the game once and quit.
2. Copy `LaserBeam.dll` into `<After the Fall>\Mods\`.
3. Start the game. The mod creates `<After the Fall>\UserData\LaserBeam\` with `settings.txt` and `log.md`.

To remove it, delete `Mods\LaserBeam.dll`.

## Settings

`UserData\LaserBeam\settings.txt` is written with comments on the first run. A file from an older version gets the new keys added at its end, and your values stay as they are. Saved changes apply within a second, also while you play. Delete the file to get the defaults back.

| Key | Default | What |
|---|---|---|
| `enabled` | `on` | `off` draws no beam. The game's dot stays either way. |
| `width` | `2.5` | Width of the bright core, in millimetres. |
| `glow_width` | `9` | Width of the soft glow around the core, in millimetres. |
| `brightness` | `1` | Brightness of the whole beam, 0 to 3. |
| `glow` | `0.35` | Strength of the glow relative to the core, 0 to 1. |
| `fade_in` | `5` | Length in centimetres over which the beam fades in from the gun. |
| `fade_distance` | `15` | Distance in metres at which the beam is about a third as bright as near the gun. |
| `width_per_metre` | `0.8` | Millimetres added to the width per metre of distance. This keeps a far beam about a pixel wide, so it does not flicker. |
| `halo` | `0.35` | Brightness of the glow on the surface around the dot, 0 to 1. `0` turns it off. |
| `no_hit_length` | `4` | Metres of fading beam shown when the laser hits nothing. `0` turns it off. |
| `scatter` | `1` | 0 to 2. How much the beam looks like light scattering in haze. `0` is the clean, even beam of 0.1.0 and also turns off the motes and the responses below. |
| `motes` | `1` | 0 to 3. The twinkling dust specks. `0` turns them off. |
| `smoke_response` | `1` | 0 to 3. How much the beam blooms in smoke, steam or dust effects. |
| `fog_response` | `1` | 0 to 3. How much the scene's fog thickens and widens the beam. |
| `light_response` | `1` | 0 to 2. How much brighter the beam is in the dark and fainter in daylight. `0` ignores the lighting. |
| `view_angle` | `0.5` | 0 to 1. How much brighter the beam is when you look along it. `0` turns this off. |
| `shader` | `auto` | Which of the game's shaders draws the beam. `auto` picks one; the log names it and lists the others. If the beam shows in one eye only, try `Sprites/Default`. |

There are no keys to press.

## The log

`UserData\LaserBeam\log.md` describes the session: whether the patch went in, which shader was chosen and why, each gun's laser the first time it is used, colour changes, the fog read in each scene, the smoke and dust effects found and what each search cost, any error, and a summary line every 30 seconds. The previous session's log is kept as `log-previous.md`. If something looks wrong, that file is what to send.

## How it works

The mod has two render-only Harmony postfixes on the game's `GunLaserPointerView`. `DrawLaserPointer` is where the game draws the dot, and the postfix records the hit point. `OnUpdate` is the game's per-frame laser callback, and its postfix draws the beam with `Graphics.DrawMesh` from the gun's `LaserPointerPositionRotation` to the recorded point. If a frame has no fresh raycast result, the beam keeps the last dot for up to 0.1 s. A dot whose distance disagrees with the game's own ray distance (the game sometimes draws one frame at an old hit when a gun is picked up) is not used. The beam then goes straight ahead for the game's distance.

The haze is smooth noise sampled at each point's world position, drifting slowly. The fog comes from the game's own fog values (`VertigoShaderHelper.fogParams`) and Unity's `RenderSettings`. Smoke and dust are the scene's particle and visual effects whose object, material or shader name contains a word such as smoke, steam, dust, mist or fog. They are searched for after a scene loads, at 2, 8, 30 and 90 seconds and then every 3 minutes, and each search only looks closely at effects it has not seen before. The ambient brightness comes from the fog colour and `RenderSettings.ambientLight`, read every 2 seconds. Light probes are not read, because their API returns its result through an `out` struct, which is unsafe through the interop layer. No object is added to the scene, and every mesh, material and buffer is created once and reused, so the mod allocates almost nothing per frame.

Build: `dotnet.exe build -c Release` in this folder (from WSL) or `dotnet build -c Release` on Windows. The build copies `LaserBeam.dll` to `release\` and to the game's `Mods` folder.
