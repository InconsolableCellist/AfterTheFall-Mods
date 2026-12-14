# Backpack

A backpack behind your head for After the Fall, so floppy disks and other wrist items don't have to take up your wrist slots.

- **Store:** hold an item your wrist slot would take, reach over your shoulder and let go. It goes into the backpack.
- **Take out:** reach over your shoulder with an empty hand and grip. The last item you stored comes out into that hand. It is a stack: last in, first out.

You feel a short pulse when your hand enters the zone, and a stronger one when an item goes in or comes out. An item going in should also play a sound (`store_sound`), but that does not work yet in 0.2.1. While a hand is in the zone a small dot sits on it. It is green when the held item can go in, blue when there is something to take out, red when the backpack is full or the item isn't accepted, and grey when there is nothing to do.

Other players' stored items show as small icons just above their name tags, if you have the mod.

Version 0.2.1. Stored items go into hidden slots of your own inventory (since 0.2.0), so other players don't see them on the floor or pick them up, and LootBeam doesn't mark them. 0.2.1 fixes the three bugs of the first 0.2.0 session: items couldn't be taken out, a stored item jumped onto an empty wrist slot, and storing made no sound (see **Fixed in 0.2.1**). The first three-player session with 0.2.1 (2026-12-13) stored 8 items and took 5 out by hand, all kept off the wrists, and moved a floppy onto the wrist at the mission end. Two boosters left in the backpack were lost with the mission, as **Limits** says. **Known problem: the store sound does not play** (a `TypeLoadException` in the log). Please read **Limits** before you put mission loot in it.

**Known issue: the backpack doesn't work if you use the selection wheel for your items.** Use the holster instead. You choose between them at the calibration machine.

## Install

Copy `Backpack.dll` into the game's `Mods` folder. The first start writes `UserData\Backpack\settings.txt`.

## Settings

All settings are in `UserData\Backpack\settings.txt`. Saved changes apply within a second, also while the game runs.

| Key | Default | Meaning |
|---|---|---|
| `enabled` | on | Off stores nothing new. Items already in the backpack stay there, and you can still take them out |
| `capacity` | 8 | 1 to 64 items, but never more than the slots the backpack uses (see **Where the items go**) |
| `accept` | wrist | `wrist`: floppy disks, boosters (syringes), grenades, key heads, fuel cells and grabbable mission items. Guns, melee weapons, ammo and junk stay out. `floppies`: floppy disks only |
| `zone_radius` | 22 | cm. The radius of the sphere your hand reaches into |
| `zone_up` | 5 | cm above your eyes |
| `zone_back` | 20 | cm behind your eyes, along the direction you face (looking up or down doesn't move it) |
| `zone_right` | 0 | cm to your right. Negative values move it left |
| `grip_retrieve` | on | Gripping with an empty hand in the zone takes the top item out |
| `haptics`, `haptic_strength` | on, 0.6 | Pulses through the game's own controller haptics |
| `store_sound` | on | The sound when an item goes in. `on` is the game's `event:/ATF_PC/Character/Player/Player_pickup_object`, `off` is silence, and any other game FMOD event path (`event:/...`) plays that one instead |
| `indicator` | on | The dot on your hand |
| `mission_end_floppies` | on | At the end of a mission, moves floppy disks from the backpack into your empty slots so the game counts them |
| `keys` | on | Desktop test keys, listed below |
| `log_verbose` | off | Also logs each time a hand enters or leaves the zone |
| `name_tags` | on | Icons above other players' name tags for the items they keep hidden in their slots |
| `name_tag_icons` | 4 | 1 to 8. More items than this show as `+N` after the icons |

`coop` (0.1.x) is no longer used and is ignored if your file still has it.

**Keys.** The keys work only while the game window is in front.

- **F5** writes the backpack's contents to the log, with every backpack slot and whether it is empty, hidden or shown.
- **F6** stores what your right hand holds (the left hand's item if the right is empty), without the zone.
- **F7** puts the top item into your right hand (the left if the right is full).

## Logs

The mod logs to `UserData\Backpack\log.md`, and the previous session's log is kept as `log-previous.md`. Every store, take-out, refusal and item that leaves the backpack is a line there and on the MelonLoader console, with the item's type, name and network id. A status line is written once a minute.

If the game crashes inside one of the mod's calls into the game, `crash-guard.txt` names the call. The next start then does nothing until you delete that file.

## Where the items go

The game already has a hidden inventory: the **selection wheel**. Its items sit in real player slots, and when the wheel closes, each slot hides its item (`SelectionWheelHandleSlotBehaviour.OnDisable` calls `InteractableSlot.SetInteractableHidden`). Every player has both a selection wheel and a holster, on the server too, and uses one of them, chosen at the calibration machine. The backpack uses the slots of the **other** one:

- If you use the holster, the backpack uses the selection wheel's slots.
- If you use the selection wheel, the backpack is meant to use the holster's slots, but **this does not work in 0.2.1**.

An item goes in with the game's own insert, and then the slot hides it with the game's own hide. Both are slot actions that the game sends to the server and the server sends to everyone, exactly as for the wheel. So on every PC the item is in your slot and hidden, not on the floor. Taking it out unhides the slot and moves the item into your hand with the game's slot-to-slot move (`InteractableSlot.SwapWithSlot`), the move the game's own containers use.

The game itself empties some wheel slots: the frame after an item goes into one of the selection wheel's single-hand slots, `ClientPlayerEquipment.UpdateWristSlotState` moves it into the holster container, whose free slots include your wrists. A Harmony prefix on `ClientPlayerEquipment.MoveItemsFromSlotToContainer` (the slot guard) skips that move for backpack slots, so stored items stay where they are. If the slot guard can't be installed (after a game update), the log says `slot guard: OFF` and the mod stores nothing.

The game lets go of the item first (that is how the mod sees that you let go), and the insert follows a frame later. Other players may see it start to fall for as long as the messages take to reach them.

The log's `storage:` line says which slots it uses and how many. The backpack never holds more items than there are slots. **F5** lists them.

## Limits

**Items belong to their scene.** When a mission or the hub unloads, the player's slots are rebuilt, and the mod expects items still in the backpack to go with the scene; the log reports each one. If the game does carry an item over in the same slot, the mod finds it there (`found in backpack slot ...`) and it is in the backpack again. Don't count on either: take out what you want to keep.

**Floppy disks.** The game counts floppies once, when a mission ends: `SessionTrackingModule.CollectFloppiesOnPlayer` looks at the floppies in your hand and wrist slots and nothing else.

- With `mission_end_floppies = on`, the mod moves floppies from the backpack into your **empty** wrist slots, then your empty hand slots, just before the game counts. These are the equipment's own `Left/RightWristSlot` and `Left/RightHandSlot`, which are the slots the game counts, and the game's `CanAcceptInteractable` decides whether a slot takes the floppy. It uses the game's own slot-to-slot move, so the game counts them as if you had put them there. This is the only time the mod puts anything into a wrist slot.
- That is at most four floppies, fewer if your slots are full. Any floppies left over stay in the backpack, aren't counted, and are named in the log.
- The mod never credits a floppy itself. **Before you extract, keep your wrists free, or take the floppies out and hold them.**

**Not every item may fit every slot.** A selection wheel slot takes only some kinds of item (`SelectionWheelHandleSlot` keeps a list of item categories), and a holster slot only some types. In the session of 2026-12-11 (a holster player, 4 wheel slots), wheel slots 1 and 2 refused floppies, boosters and pipe bombs, and only slots 3 and 4 took them, so the backpack held two wrist items, not four. The mod tries each free slot and stores the item in the first one that takes it. If none does, the item drops as usual and the log line `store REFUSED ... no backpack slot took it` names each slot's answer. Please send that line if it happens.

**Switching between holster and wheel** at the calibration machine makes the game move the items of the old container into the new one, so backpack items would come out into your new holster or wheel. Empty the backpack first.

**In the hub** the game may not say which container you use. The backpack then uses the wheel's slots, and if you use the wheel, the items show up in it.

**Name tags** need the mod on the PC that draws them, not on the player who carries the items. They count what a player keeps hidden in their wheel and holster slots. For a player who uses the selection wheel, that includes their wheel items, because the game hides those the same way and another PC can't tell them apart.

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

**Hidden inventory slots (0.2.0, from the dump of 2026-12-11).** Found while fixing the co-op test of 2026-12-11, in which other players saw a stored pipe bomb and a floppy on the floor and picked them up (`LEFT the backpack: ... another player picked it up`, four times).

- `ClientPlayerEquipment` holds `Holster Holster`, `SelectionWheel SelectionWheel` and `InventoryItemContainer ActiveItemContainer`. `UpdateActiveItemContainer(EInventoryItemContainerMode)` makes one of the two active and moves items over with `MoveItemsFromSlotToContainer`. The mode is a player setting (`EInventoryItemContainerMode`: None, Holster, SelectionWheel), chosen at the calibration machine.
- `ServerPlayerEquipment.Create` (RVA 0x2B4D2B0) builds, for every player: hand slots with a stack of 2, power and wrist slots of 1, then `selectionWheelSlots` wheel slots (a `PlayerSettingsTO` field) and the holster slots of the chest, all of 1, through `ServerInteractableSlotFactory.CreateInteractableSlot`. So the wheel and holster slots have server ids whichever container the player uses.
- `InteractableSlot<T>.SetInteractableHidden` and `SetInteractableUnhidden` (RVA 0xE223C0 and 0xE225D0) raise `OnInteractableHiddenEvent`, which `ClientInteractableSlotNetworking.OnInteractableHiddenEvent` sends and `ServerInteractableSlotNetworking.OnInteractableHiddenEvent` applies. Their callers in the game: `SelectionWheelHandleSlotBehaviour.OnDisable` and `OnEnable` (the wheel closing and opening), `PlayerInitializationSystem.InitInventoryContainerDBLocal`, `ItemUtility.EquipItemsToSlot`, `DeathViewModule`, the workbench and machines. A slot's view hides the item in `SnowbreedInteractableHandleSlotBehaviour.HandleOnInteractableHiddenEvent`, through `TrySetVisibilityOfItem`.
- `SnowbreedThrowableInteractor.TryInsertItemIntoSlot` (RVA 0x24779C0; floppies, boosters, grenades, fuel cells and grabbable items all have interactors derived from it) is `InteractableSlot.InsertInteractable` on the item's main handle, which checks the slot's `CanAcceptInteractable` first.
- `SnowbreedInteractor.HandleOnHandleInsertedIntoSlotEvent` (RVA 0x246DC50) asks `PawnUtils.GetPawnForSlot_Internal` whose slot it is and calls the item's `OnInsertedIntoInventory`, which raises `OnInsertedIntoInventoryEvent`. LootBeam (`Mods\LootBeam.dll`, 0.3.0) listens to that event through `SnowbreedSpawnableItemBehaviour.HandleOnItemInsertedIntoInventoryEvent` and takes the beam off ("stowed"); it puts it back on the next release of the item. Its beam is its own object, not the game's. 0.1.x let the game drop the item and only hid it on your PC, so LootBeam saw a dropped item and kept a beam on it where the mod parked it, inside your body.
- Wrist items in other players' name tags: `PlayerNameViewModule`'s constructor (RVA 0x26B6550) subscribes `HandleOnInteractableInsertedEvent` and `HandleOnInteractableRemovedEvent` to the slot of each `HandBehaviour.grabbableInventorySlotBehaviour` (the wrist), and passes the items to `PlayerNamePlateBehaviour.AddItemToInventory`. `CombinedPlayerNamePlateBehaviour` draws them with two shader properties, `_Inventory1Icon` and `_Inventory2Icon` (static constructor, RVA 0x2855910), from `ClientSnowbreedItem.InventoryIcon`. Two places only, one per wrist, so the backpack draws its own row of the same icons above the plate.
- A wrist slot is a `SnowbreedGrabReleaseInteractableHandleSlot`; on another player's pawn it is built with `isRemotePlayerSlot`, and its `CanBeTargeted` override keeps other players' hands off it. An item is "on your wrist" for everyone because the slot is yours on the server, not because of anything done to the item.

**Fixed in 0.2.1 (from the first 0.2.0 session, 2026-12-11, and the dump of 2026-12-11).** The mod's log, `MelonLoader\Latest.log` and the game's own `Player.log` of that session show all three.

- **Taking out never worked.** Each grip in the zone logged `insert: ... TryInsertItemIntoSlot returned False, the item is in SelectionWheelHandleSlot`. `SnowbreedThrowableInteractor.TryInsertItemIntoSlot` (RVA 0x24779C0) returns false at once when the item's main handle is already in a slot, and `InteractableSlot.InsertInteractable` (RVA 0xE21860) refuses such a handle too, with the message "interactable is already inserted into a slot. Use SwapWithSlot". A stored item is always in its backpack slot. 0.2.1 takes it out with `InteractableSlot.SwapWithSlot` (RVA 0xE22A90), which removes it from the backpack slot and inserts it into the empty hand (or wrist, at mission end) slot after `CanSwapWithSlot` has asked both slots. The game's containers move items between slots the same way (`InventoryItemContainer.TryInteractWithHandle`). The mission-end floppy move had the same bug: at 18:57:56 it logged the same refusal and the floppy was not counted.
- **A stored item went to an empty wrist slot.** The log shows `stored ... in backpack slot 3` and then, 8 to 190 ms later, `LEFT the backpack: ... the game moved it into another slot (SnowbreedGrabReleaseInteractableHandleSlot)`, four times. `Player.log` gives the call chain at the same moment: `ClientPlayerEquipment.UpdateWristSlotState`, then `MoveItemsFromSlotToContainer`, `InventoryItemContainer.TryInteractWithHandle`, `SwapWithSlot`, and `Saved items for RightWrist`. `UpdateWristSlotState` (RVA 0x27522F0) runs the frame after an item goes into a wheel slot marked `OnlyEnabledInSingleHandMode` (`HandleOnSingleHandSelectionWheelSlotInsertedEvent`, then `UnityExecutor.ExecuteNextFrame`). When you play with two controllers, it moves everything in those slots into the holster container, and the free slots there include your wrists. Wheel slots 3 and 4, the only ones that took wrist items, are such slots. When both wrists were full the move failed (`Could not find eligible empty slot for handle` in `Player.log`), which is why some items stayed. 0.2.1 puts a Harmony prefix on `ClientPlayerEquipment.MoveItemsFromSlotToContainer` (RVA 0x27526E0, called only by `UpdateWristSlotState` and `UpdateActiveItemContainer`). It skips the move for a slot that holds a backpack item, and, on another player's equipment, for a slot whose item is hidden. Every other move runs as in the game. The slot is claimed before the insert, so the item never reaches a wrist, not even for a frame.
- **No sound.** The game has no sound of its own for a slot taking an item: the slot behaviours play none, and `HolsterHandleSlotAudio` has only a "failed to insert" sound. The sound an item makes when it lands in a slot or a hand after a tween is its grab sound (`ItemAudio.HandleOnTweenCompletedEvent` plays `grabbedAudio`). For most items that is `event:/ATF_PC/Character/Player/Player_pickup_object`, which VisualCues' log shows the game playing. 0.2.1 plays that event at your hand through `Vertigo.Audio.AudioUtils.PlayOneShotAt(string eventPath, ...)` when an item goes in. It plays on your PC only, like the haptic pulse. `store_sound` changes it.

**Haptics.** The mod uses `Vertigo.Haptics.ControllerHapticsSystem.PlayHaptics(EControllerRole, duration, frequency, intensity)`, found among `ClientGame.Instance.systems`.

## Test plan (VR)

Keep the MelonLoader console visible, or open `UserData\Backpack\log.md` afterwards. Both of you should have LootBeam installed, if you normally do.

**Solo, first.** Start a solo mission with **both wrists empty**: that is when 0.2.0 moved stored items onto a wrist.

1. **Startup.** The console shows `Backpack 0.2.1`. The log has `slot guard: installed a prefix on ClientPlayerEquipment.MoveItemsFromSlotToContainer`, `patch: installed a prefix ...`, two `hands:` lines, a `game:` line, and a `storage:` line such as `storage: 4 selection wheel slot(s): the holster is your inventory, ...`. If it says `slot guard: OFF`, stop and send the log: nothing will be stored.
2. **Store goes straight in (fix 3), with a sound (fix 2).** Pick up a floppy, reach back over your shoulder and let go. You hear the item pick-up sound at your shoulder and feel a strong pulse. The floppy vanishes and does **not** appear on either wrist, not even briefly. Look at both wrists: they are still empty. The log has `stored (...) in backpack slot N` and, the first time, a `sound: played` line naming `event:/ATF_PC/Character/Player/Player_pickup_object`. Within a second it may add `slot guard: kept FloppyDiskItem ... in your backpack slot`, which means the game tried to move it to your wrist and was stopped. There must be **no** `LEFT the backpack: ... SnowbreedGrabReleaseInteractableHandleSlot` line.
3. **A second item.** Store a syringe or a grenade the same way: the same sound, wrists still empty. With 4 wheel slots expect room for two wrist items. A third gives `store REFUSED ... no backpack slot took it` and drops as usual.
4. **F5** (desktop) lists every backpack slot. The two stored items say `hidden`.
5. **Take out (fix 1).** Reach back with an empty hand and grip. The last item you stored comes into that hand (`retrieved (grip in the zone) into the left hand: ...`, or `right hand`). Keep gripping, bring it forward, and throw it on the floor. It stays there and gets its loot beam back. Take out the other one with the other hand. There must be no `TryInsertItemIntoSlot returned False` or `move: ... CanSwapWithSlot` line. Grip in the zone once more with the backpack empty: a weak pulse, `the backpack is empty`.
6. **Store, take out, store again.** Store an item, take it out, and store it again. Each store plays the sound, each take-out puts it in your hand, and the wrists stay empty throughout.
7. **Your inventory still works.** Use your holster as usual while something is in the backpack: holster a gun, draw it, put a syringe on your wrist yourself and take it off again. Nothing from the backpack appears there, and the wrist takes the syringe as before.
8. **Mission end.** Finish with one or two floppies in the backpack and your wrists empty. The log shows `mission end:` lines with `retrieved (mission end) into the left wrist ...`, and the end screen counts them. This is the only time a backpack item goes onto a wrist, on purpose.

**Co-op (host and client).** Both of you have Backpack 0.2.1. Play one mission; do each step as host first, then swap roles in the next mission.

9. **Host stores, client watches.** The host stands still in view of the client and stores a floppy and a grenade. Client: you see the items vanish into the host. They don't appear on the host's wrists or land anywhere, there is nothing to pick up on the floor, and there is no loot beam on or near the host. Host's log: `stored`, and no `LEFT the backpack` line.
10. **Client tries to take it.** Client: walk to where the host stood and to the host's back, and try to grab. Nothing should be grabbable. Host's log must not show `another player took it`.
11. **Name tag.** Client: look at the host. Two small icons sit just above the host's name tag (the floppy and the grenade). The client's log has `name tags: remote player 1 keeps 2 item(s) hidden in their inventory slots`.
12. **Host takes out and drops.** The host takes the grenade out and drops it. Client: it appears in the host's hand, then on the floor with a loot beam, and can be picked up. The icon row above the host's name drops to one icon.
13. **Swap roles** and repeat 9 to 12 with the client storing.
14. **Mission end with floppies in the backpack** (host and client each): both end screens count them.

**Send back** both players' `UserData\Backpack\log.md` and `MelonLoader\Latest.log`, the game's `%USERPROFILE%\AppData\LocalLow\Vertigo Games\AfterTheFall\Player.log`, and `crash-guard.txt` if there is one.

## Building

```
cd src/Backpack
dotnet build -c Release
```

The build copies the DLL into `release/` and into the game's `Mods` folder, as the other mods do. Set `GameDir` if the game is not in the default folder (see `src/Directory.Build.props`). To build without touching the game, use:

```
dotnet build -c Release -p:GameModsDir=<folder> -p:NoRelease=true
```

The tests of the decisions that need no game (`Plan.cs`: which container holds the backpack, the capacity, the name tag row) run without the game:

```
cd src/BackpackTest
dotnet run -c Release
```
