# Backpack

A backpack behind your head for After the Fall, so floppy disks and other wrist items don't have to take up your wrist slots.

- **Store:** hold an item your wrist slot would take, reach over your shoulder and let go. It goes into the backpack.
- **Take out:** reach over your shoulder with an empty hand and grip. The last item you stored comes out into that hand. It is a stack: last in, first out.

You feel a short pulse when your hand enters the zone, and a stronger one when an item goes in or comes out. While a hand is in the zone a small dot sits on it. It is green when the held item can go in, blue when there is something to take out, red when the backpack is full or the item isn't accepted, and grey when there is nothing to do.

Version 0.1.1. Version 0.1.0 refused every item in the first VR test, and 0.1.1 fixes that; taking items out has not been played yet. Please read **Limits** before you put mission loot in it.

## Install

Copy `Backpack.dll` into the game's `Mods` folder. The first start writes `UserData\Backpack\settings.txt`.

## Settings

All settings are in `UserData\Backpack\settings.txt`. Saved changes apply within a second, also while the game runs.

| Key | Default | Meaning |
|---|---|---|
| `enabled` | on | Off stores nothing new. Items already in the backpack stay there, and you can still take them out |
| `capacity` | 8 | 1 to 64 items |
| `accept` | wrist | `wrist`: floppy disks, boosters (syringes), grenades, key heads, fuel cells and grabbable mission items. Guns, melee weapons, ammo and junk stay out. `floppies`: floppy disks only |
| `zone_radius` | 22 | cm. The radius of the sphere your hand reaches into |
| `zone_up` | 5 | cm above your eyes |
| `zone_back` | 20 | cm behind your eyes, along the direction you face (looking up or down doesn't move it) |
| `zone_right` | 0 | cm to your right. Negative values move it left |
| `grip_retrieve` | on | Gripping with an empty hand in the zone takes the top item out |
| `haptics`, `haptic_strength` | on, 0.6 | Pulses through the game's own controller haptics |
| `indicator` | on | The dot on your hand |
| `coop` | on | Off refuses to store while other players are in the session (see Co-op). Taking items out always works |
| `mission_end_floppies` | on | At the end of a mission, moves floppy disks from the backpack into your empty slots so the game counts them |
| `keys` | on | Desktop test keys, listed below |
| `log_verbose` | off | Also logs each time a hand enters or leaves the zone |

**Keys.** The keys work only while the game window is in front.

- **F5** writes the backpack's contents to the log.
- **F6** stores what your right hand holds (the left hand's item if the right is empty), without the zone.
- **F7** puts the top item into your right hand (the left if the right is full).

## Logs

The mod logs to `UserData\Backpack\log.md`, and the previous session's log is kept as `log-previous.md`. Every store, take-out, refusal and item that leaves the backpack is a line there and on the MelonLoader console, with the item's type, name and network id. A status line is written once a minute.

If the game crashes inside one of the mod's calls into the game, `crash-guard.txt` names the call. The next start then does nothing until you delete that file.

## Limits

**The backpack exists only on your PC.** The game has no backpack slot, and a mod can't add one. Every player slot has a network id that the server created, and the server checks every insert and removal. So "in the backpack" means this: the game releases the item as it would anywhere else, and then the mod hides it on your PC. To the server and to other players, the item is a loose item where it fell.

**Items belong to their scene.** When a mission or the hub unloads, everything still in the backpack is destroyed with it, exactly as items lying on the floor would be. The log reports each one as it disappears. Nothing carries over from a mission to the hub, or from one mission to the next. The game itself saves only combat devices on the wrists.

**Floppy disks.** The game counts floppies once, when a mission ends: `SessionTrackingModule.CollectFloppiesOnPlayer` looks at the floppies in your hand and wrist slots and nothing else.

- With `mission_end_floppies = on`, the mod moves floppies from the backpack into your **empty** wrist slots, then your empty hand slots, just before the game counts. These are the equipment's own `Left/RightWristSlot` and `Left/RightHandSlot`, which are the slots the game counts, and the game's `CanAcceptInteractable` decides whether a slot takes the floppy. It uses the game's own insert, so the game counts them as if you had put them there.
- That is at most four floppies, fewer if your slots are full. Any floppies left over stay in the backpack, aren't counted, and are named in the log.
- The mod never credits a floppy itself. **Before you extract, keep your wrists free, or take the floppies out and hold them.**

**Co-op.** The mod sends nothing of its own. What other players see comes from the game's own messages: you let go of the item, and later the game puts it in your hand.

- They see the item fall behind you and lie on the floor, and they can pick it up. If they do, it leaves your backpack and the log says so. The item is never duplicated, because there is only ever the game's one copy of it.
- `coop = off` refuses to store while other players are in the session. AI companions may count as other players.

**Taking an item out after walking far away.** The server still has the item where it fell, and the game's insert into your hand is checked by the server. If the server refuses the insert, the game puts things back the way the server sees them. The log will show the item leaving the backpack.

**F6 and F7 are test keys.** F6 removes the item from the hand slot directly, without the game's grip-release handling. F7 inserts into a hand that isn't gripping. Use the zone in normal play.

## What the game's code allows (research, 2026-12-10)

These findings come from the Il2CppDumper output of the installed build (`dump.cs`, `script.json`, 2026-12-08), with `GameAssembly.dll` disassembled at the listed RVAs. The interop assemblies in `MelonLoader\Il2CppAssemblies` have the same names under `Il2Cpp*` namespaces.

**Slots.** Everything a hand holds or a body stores is a slot: `Vertigo.InteractableSlot<InteractableHandle>`, then `NetworkInteractableSlot`, then `InteractableHandleSlot`, then `Vertigo.Snowbreed.Client.SnowbreedInteractableHandleSlot`.

- A slot is a stack (`RingBuffer`, `MaxInteractableStackCount`, `InsertedInteractables`) and has a server network id (`NetId`).
- Holding an item means that the item's handle is in the hand slot.
- `HandBehaviour` holds three slots: `handSlot`, `wristSlot` and `inventorySlot`. Despite its name, `wristSlot` is the combat-device **power** slot: `ClientPlayerEquipment.Create` (RVA 0x2751900) builds it with `CreatePowerSlot`. The slot that keeps a floppy, syringe or grenade on your wrist is `inventorySlot`, a grab-release slot built with `CreateGrabReleaseSlot`. `HandInteractor` exposes the same three as `HandleSlot`, `WristSlot` and `GrabReleaseSlot`.
- `ClientPlayerEquipment` (a `PlayerEquipment<,>`) names `Left/RightHandSlot`, `Left/RightPowerSlot` (combat devices) and `Left/RightWristSlot`. Together these are its `HandleSlots`.

**What the wrist takes.** `ClientPlayerEquipment.WristSlotAcceptedTypes` is filled by the class's static constructor (RVA 0x2752EA0) with these types:

- `BoosterItem` (syringes)
- `ClientExplosiveItem` (grenades)
- `GeneratorFuelCell`
- `HarvesterKeyHeadItem`
- `FloppyDiskItem`
- `GrabbableItem`

`PowerSlotAcceptedTypes` holds the three combat devices. Version 0.1.0 asked `HandBehaviour.wristSlot` (the power slot) whether it takes an item, so it refused every floppy and booster. Version 0.1.1 accepts by item type, using the list above.

**Networking of slots.** `ClientInteractableSlotNetworking` watches the registered slots. Each local insert, remove, hide, unhide or stack-size change becomes an `InteractableSlotAction` in an `InteractableSlotClientChangeTransactionNetworkMessage`. On the server, `ServerInteractableSlotTransactionChecker.IsClientTransactionValid` replays the transaction on copies of the slots and accepts it or not, and the server sends the slot states back (`InteractableSlotStatesNetworkMessage`). A slot the mod creates would have no server id, so it can't be a real slot.

**Grab and release.** `SnowbreedInteractableHandleSlotUser` does the hand's grabbing, using `StartInteractWithEquippableHandle` and the slot inserts.

- `HandInputHandler.IsGrabbing` is the grip button as the game reads it. It is reached as `SnowbreedPlayerGameSystem.LocalPawnController` (a `LocalPlayerController`), then `.InputHandler`, then `Left/RightHandInputHandler`.
- Each item has a `SnowbreedInteractor`, found with `SnowbreedItemSystem.TryGetInteractorByHandle`. Its `TryInsertItemIntoSlot(slot)` is the game's own way to put an item into a slot, and the mod uses it to take an item out.
- On release the game sends `ItemThrownNetworkMessage`.

**Floppies.** `SessionTrackingModule.CollectFloppiesOnPlayer` (RVA 0x26990B0) is called only from `HandleOnPreSessionStateChangedEvent` (RVA 0x2699BB0), on every session state change (Inactive, Active, Ended). The mod's prefix on `HandleOnPreSessionStateChangedEvent` acts only for `Ended`. Version 0.1.0 hooked `CollectFloppiesOnPlayer` directly, which also fired at the start of a mission.

- It walks `PlayerEquipment.HandleSlots` and calls `CollectFloppyFromSlot` (RVA 0x26995D0) on each slot.
- `CollectFloppyFromSlot` adds each floppy's resource with `Inventory.AddResource` and reports it with `ClientSessionGameSystem.OnFloppyCollected`, which sends `SessionFloppyCollectedNetworkMessage`.
- The only other caller of `OnFloppyCollected` is the personal item vendor's floppy slot.

**What persists.** `LoadoutPersistenceSettings` saves wrist items only of type `CombatDeviceTO`, hand items of type `GunTO`, and grab-release items of type `ExplosiveItemTO` or `BoosterTO` (static constructor, RVA 0x26EEA60). Floppies are never saved with the loadout.

**Haptics.** The mod uses `Vertigo.Haptics.ControllerHapticsSystem.PlayHaptics(EControllerRole, duration, frequency, intensity)`, found among `ClientGame.Instance.systems`.

## Test plan (VR)

Start a solo mission. Keep the MelonLoader console visible, or open `UserData\Backpack\log.md` afterwards.

1. **Startup.** The console shows the `Backpack 0.1.1` line. The log has a `patch: installed a prefix ...` line, two `hands:` lines naming each hand's slot types, and a `game:` line in which the hands, the head and the item system are `found`.
2. **Zone.** Reach over each shoulder with an empty hand. You should feel a small pulse and see a grey dot on the hand. If the zone is in the wrong place, change `zone_back`, `zone_up` and `zone_radius` while the game runs.
3. **Store a floppy.** Pick one up, reach back and let go. Check:
   - there is a strong pulse;
   - it disappears and doesn't fall to the floor;
   - the log has a `stored (...)` line.

   Store a second item, such as a syringe or a grenade, the same way.
4. **Refusal.** Let go of a gun or a junk item behind your head. It should drop normally, and the log should have a `store REFUSED` line.
5. **Take out.** Reach back with an empty hand and grip. The last item stored should appear in your hand, held normally, with a `retrieved (...)` line in the log. Do it again for the next item. Also check that the item can be thrown, put on the wrist and used afterwards.
6. **Walk, then take out.** Store something, walk or teleport about 30 m, then take it out. Watch for a `LEFT the backpack` line or the item snapping somewhere else. That would mean the server refused the insert.
7. **Mission end.** Finish a mission with two or three floppies in the backpack and your wrists empty. The log should show `session: state changing to Ended`, then `mission end:` lines with `retrieved (mission end) into the left wrist ...`. At mission start there should be `session: state changing to Active` and no `mission end:` line. Check that the end screen counts all of them.
8. **Desktop keys** (optional). While holding an item, press F6, then F7, then F5. The log should show each step.
9. **Co-op** (later, with a friend who has no mod). Store an item and ask what they saw. Then try a mission end with floppies in the backpack.

**Send back** `UserData\Backpack\log.md`, `MelonLoader\Latest.log`, and `crash-guard.txt` if there is one.

## Building

```
cd src/Backpack
dotnet build -c Release
```

The build copies the DLL into `release/` and into the game's `Mods` folder, as the other mods do. Set `GameDir` if the game is not in the default folder (see `src/Directory.Build.props`). To build without touching the game, use:

```
dotnet build -c Release -p:GameModsDir=<folder> -p:NoRelease=true
```
