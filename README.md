# After the Fall mods

Mods for **After the Fall**, the co-op VR zombie shooter by Vertigo Games, on Steam (PC VR).

**CustomAvatars** lets you wear your VRChat avatar in the game. You see it in the hub mirror and when you look down in first person, and its hands replace the game's gloves, with finger tracking. Its face follows VRCFaceTracking if you run it. Friends who also have the mod see your avatar and its face in your missions, and you see theirs.

**Backpack** gives you a backpack behind your head for floppy disks, syringes, grenades and other wrist items. Let go of an item over your shoulder to store it, and grip there with an empty hand to take the last one out.

**LaserBeam** adds a soft beam of light from a gun's laser attachment to the laser dot, which scatters in haze, fog and smoke. Only you see it.

**Stats** shows the end-of-mission stats live, on a small panel on your forearm: every player in rank order, with the leader of each stat in yellow. Only you see it. Players who all have CustomAvatars and Stats share their numbers, so every column is live for them.

**StayPutVR** connects the game to the [StayPutVR](https://github.com/InconsolableCellist/StayPutVR) app. A zombie hit fires your shock device, a syringe heal vibrates it, and players who both allow it can bite each other.

**VisualCues** shows what a Deaf or hard-of-hearing player cannot hear, quietly, at the edge of the view: enemies making noise beside or behind you, swarms, special enemies, the start and end of a fight, and a thumbstick call that points your friends to you. A port of the Dungeons of Eternity mod of the same name.

## Quickstart

Find your game folder under Steam, usually `C:\Program Files (x86)\Steam\steamapps\common\After The Fall`. In Steam: **right-click the game → Manage → Browse local files**.

1. **Install MelonLoader 0.7.3.** Download `MelonLoader.Installer.exe` from the [MelonLoader releases page](https://github.com/LavaGang/MelonLoader/releases) and run it. Pick After the Fall in its list of games, or add the game by hand by selecting `AfterTheFall.exe` in the game folder. Choose version 0.7.3 and click Install.
2. **Start the game once, then quit.** The first start takes several minutes while MelonLoader unpacks the game's code so mods can talk to it. It may look frozen. Wait for the menu.
3. **Download the mod DLLs** from the [release folder](release) of this repository and copy the ones you want into `Mods` inside the game folder. Create the folder if it is not there. Any combination works.
4. **Start the game.** A console window opens beside the game, and each mod prints a line with its name and version.

CustomAvatars also needs an avatar file. See [Your avatar](#your-avatar) below.

**Settings** are plain text files that each mod creates on its first run, in `UserData\<mod name>\settings.txt` in the game folder. Saved changes apply while the game runs. The defaults need no editing.

**Logs** are in `UserData\CustomAvatars\` (`status.md` and one `session-<time>.md` per run), `UserData\StayPutVR\logs\`, `UserData\VisualCues\logs\`, and `log.md` in `UserData\Backpack\`, `UserData\LaserBeam\` and `UserData\Stats\`. MelonLoader's own log is `MelonLoader\Latest.log`. Those are the files to send when something breaks.

**Removing a mod** is deleting its DLL from `Mods`. Deleting `version.dll` from the game folder switches MelonLoader off entirely. Nothing is installed outside the game folder.

## The mods

| Mod | Version | Do your friends need it? |
|---|---|---|
| [CustomAvatars](src/CustomAvatars/README.md) | 0.9.4 | Only to see your avatar. Players without it see your normal body |
| [Backpack](src/Backpack/README.md) | 0.2.1 | No. With it, they see small icons above your name tag for what you have stored |
| [LaserBeam](src/LaserBeam/README.md) | 0.2.0 | No |
| [Stats](src/Stats/README.md) | 0.2.0 | No. To see each other's full rows live, everyone needs CustomAvatars and Stats |
| [StayPutVR](src/StayPutVR/README.md) | 0.1.0 | Only for biting, which also needs CustomAvatars |
| [VisualCues](src/VisualCues/README.md) | 0.3.0 | Only for the call, which also needs CustomAvatars |

Each mod's page has its settings, keys and troubleshooting. CustomAvatars, Backpack, Stats and VisualCues have been played together in a three-player mission. LaserBeam 0.2.0 and StayPutVR 0.1.0 are new and have had little testing.

Known problem: Backpack 0.2.1 stores and returns items, but the sound it should play when you store one does not play.

Known issue: the backpack doesn't work if you use the selection wheel for your items. Use the holster instead. You choose between them at the calibration machine.

## Your avatar

An avatar is two files, `<name>.navatar` and `<name>.manifest.json`, made from the Unity project of your VRChat avatar.

1. Download the avatar exporter `.unitypackage` from the [latest release](https://github.com/InconsolableCellist/AfterTheFall-Mods/releases/latest) and import it into that Unity project.
2. Select the avatar and click **Tools > Foxipso > DoE Avatar Export > Export Selected Avatar + Neutral File (After the Fall)**. Unity writes both files into `<avatar project>\DoEExport\`.
3. Copy both files into `UserData\CustomAvatars\Avatars\` in the game folder. The mod creates that folder on its first run.
4. Start the game. **F2** switches to the next avatar in the folder and **F3** turns your avatar on or off. The game window must be in front for the keys to work.

To see each other's avatars, everyone needs the mod (use the same version, to be safe), and everyone needs a copy of everyone else's two avatar files in their own Avatars folder. Swap the files before you play. The mod does not transfer them.

For face tracking, run VRCFaceTracking with its OSC output set to `127.0.0.1`, port `9000`, and keep VRChat closed. The [CustomAvatars page](src/CustomAvatars/README.md) has the details.

## What the mods do and do not do

After the Fall puts everyone in a shared hub before a party forms, so strangers and the game's servers are always nearby. Every mod here follows these rules.

- **Local first.** Your avatar, the laser beam, the stats panel and the visual cues are drawn on your own PC.
- **No mod changes your stats or your progress.** None touches position, size, hit boxes, damage, health, skins, unlocks, currency or your save.
- **Backpack is the one mod that moves game items.** It puts your items into inventory slots you already have but don't use, and takes them out again, with the game's own slot moves. The game's server sees those moves and checks them like any other.
- **Nothing is sent in the hub.** In a mission or lobby with your party, CustomAvatars sends a small hello. A player without the mod drops it unread. Nothing else is sent while anyone in the session has not answered it.
- **What is sent is small.** Which avatar you wear, and your face tracking at 15 times a second in a few dozen bytes. Over the same connection, Stats sends your own end-screen numbers every 3 seconds, VisualCues sends your calls, and StayPutVR sends bites. None of these three sends anything unless every player in the session has CustomAvatars.

Vertigo Games has made no public statement on client mods that I have found, so no mod here can be called safe from a ban. These rules keep what other players and the servers can see to a minimum, which is the most a mod can do. Use them at your own risk.

## Building from source

Build with `dotnet build -c Release`, after MelonLoader has run once in the game folder so its generated assemblies exist:

```
cd src/<mod>
dotnet build -c Release
```

The build copies the DLL into `release/` and into the game's `Mods` folder. If the game is in another folder, set `GameDir` (see `src/Directory.Build.props`).

## Documentation

- [docs/DEVELOPER.md](docs/DEVELOPER.md): how CustomAvatars builds and poses an avatar, and what each version changed.
- [docs/SYNC-DESIGN.md](docs/SYNC-DESIGN.md) and [docs/NETWORK.md](docs/NETWORK.md): the network design and what is known about the game's network layer.
- [docs/FORMAT.md](docs/FORMAT.md): the `.navatar` file format.
- [docs/INVESTIGATION.md](docs/INVESTIGATION.md): the recon and probe findings about the game, and the conduct rules in full.

## AI disclosure

The code in this project was written largely with the help of AI-assisted coding tools.

## Support

If these mods are useful to you, you can support my work on Patreon: **[patreon.com/c/foxipso](https://www.patreon.com/c/foxipso)**.
