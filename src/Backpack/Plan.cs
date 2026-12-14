using System;

namespace Backpack
{
    /// <summary>
    /// The decisions the backpack makes that need no game object, kept apart so BackpackTest can
    /// run them without the game or Unity.
    /// </summary>
    public static class Plan
    {
        /// <summary>The player's two inventory containers. ClientPlayerEquipment builds both for every player.</summary>
        public enum Container { Wheel, Holster }

        /// <summary>
        /// Which container's slots hold the backpack: the one the player does not use.
        /// ClientPlayerEquipment.ActiveItemContainer is the container the player chose at the
        /// calibration machine (EInventoryItemContainerMode Holster or SelectionWheel); the other
        /// one's slots exist on the client and on the server (ServerPlayerEquipment.SelectionWheelSlots
        /// and HolsterSlots) but nothing of the game puts items there while it is inactive. When
        /// the active container is unknown, IsActive decides, and failing that the wheel, whose
        /// slots the game itself keeps hidden.
        /// </summary>
        public static Container Storage(bool activeIsHolster, bool activeIsWheel, bool holsterIsActive, bool wheelIsActive, out string why)
        {
            if (activeIsHolster && !activeIsWheel) { why = "the holster is your inventory, so the selection wheel's slots are free"; return Container.Wheel; }
            if (activeIsWheel && !activeIsHolster) { why = "the selection wheel is your inventory, so the holster's slots are free"; return Container.Holster; }
            if (holsterIsActive && !wheelIsActive) { why = "the holster is active, so the selection wheel's slots are free"; return Container.Wheel; }
            if (wheelIsActive && !holsterIsActive) { why = "the selection wheel is active, so the holster's slots are free"; return Container.Holster; }
            why = "no inventory container is active (the hub, or not set yet), so the selection wheel's slots are used";
            return Container.Wheel;
        }

        /// <summary>How many items fit: the setting, but never more than the slots there are.</summary>
        public static int Capacity(int setting, int slots) => Math.Max(0, Math.Min(setting, slots));

        /// <summary>What a name tag shows for a player with <paramref name="total"/> stored items.</summary>
        public struct Tag
        {
            /// <summary>Item icons drawn, at most the setting.</summary>
            public int Icons;
            /// <summary>Items not drawn as icons; shown as "+N" when above zero.</summary>
            public int More;
            public bool Visible => Icons > 0;
        }

        public static Tag TagFor(int total, int maxIcons)
        {
            if (total <= 0 || maxIcons <= 0) return new Tag { Icons = 0, More = Math.Max(0, total) };
            var icons = Math.Min(total, maxIcons);
            return new Tag { Icons = icons, More = total - icons };
        }

        /// <summary>
        /// Horizontal offset of icon <paramref name="index"/> in a row of <paramref name="count"/>
        /// icons of width <paramref name="size"/> with <paramref name="gap"/> between them, centred
        /// on the name tag. A "+N" label takes one more place at the right end.
        /// </summary>
        public static float IconX(int index, int count, bool more, float size, float gap)
        {
            var places = count + (more ? 1 : 0);
            var width = places * size + Math.Max(0, places - 1) * gap;
            return -width / 2f + size / 2f + index * (size + gap);
        }

        /// <summary>The text of the "+N" label, or empty.</summary>
        public static string MoreText(int more) => more > 0 ? "+" + more.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";

        /// <summary>
        /// Whether the mod's prefix on ClientPlayerEquipment.MoveItemsFromSlotToContainer stops
        /// the game from moving a slot's item into the active container (0.2.1). The game calls it
        /// from UpdateWristSlotState, which runs the frame after anything goes into one of the
        /// selection wheel's single-hand slots: every item in those slots is moved into the
        /// holster container, whose free slots include the two wrists. That is how 0.2.0 put
        /// every stored item on a wrist. Blocked: a slot that holds a backpack item, and, on
        /// another player's equipment, a slot whose item is hidden (their backpack, as this PC
        /// sees it; only the owner's PC moves its items). Everything else runs as in the game.
        /// </summary>
        public static bool BlockContainerMove(bool slotHoldsBackpackItem, bool equipmentIsRemote, bool slotItemHidden)
            => slotHoldsBackpackItem || (equipmentIsRemote && slotItemHidden);

        /// <summary>
        /// Why an item may not be stored now, or null. Without the guard above the game moves a
        /// stored item to an empty wrist slot within a frame, so the backpack stores nothing.
        /// </summary>
        public static string StoreBlocked(bool moveGuardInstalled)
            => moveGuardInstalled ? null : "the slot guard (a prefix on ClientPlayerEquipment.MoveItemsFromSlotToContainer) is not installed, so the game would move the item to your wrist";

        /// <summary>How an item gets into a hand or wrist slot.</summary>
        public enum MoveRoute { Insert, Swap }

        /// <summary>
        /// The game's InsertInteractable refuses a handle that is already in a slot
        /// (SnowbreedThrowableInteractor.TryInsertItemIntoSlot returns false at once when its main
        /// handle is inserted somewhere; InteractableSlot.InsertInteractable logs "interactable is
        /// already inserted into a slot. Use SwapWithSlot"). A stored item is always in its backpack
        /// slot, so taking it out is the slot-to-slot move InteractableSlot.SwapWithSlot, the call
        /// the game's own containers use (InventoryItemContainer.TryInteractWithHandle). 0.2.0 used
        /// the insert, and every retrieval failed.
        /// </summary>
        public static MoveRoute RouteOut(bool handleIsInSlot) => handleIsInSlot ? MoveRoute.Swap : MoveRoute.Insert;

        /// <summary>The game sound a store plays by default: the one an item makes when it lands in a slot or a hand.</summary>
        public const string DefaultStoreSound = "event:/ATF_PC/Character/Player/Player_pickup_object";

        /// <summary>
        /// The FMOD event path for the `store_sound` setting, or null for no sound. "off" (or no,
        /// false, 0, none) is silence, an empty value or "on" the default, and anything else must
        /// be an FMOD event path (event:/...), else the default is used and <paramref name="problem"/> says so.
        /// </summary>
        public static string StoreSound(string setting, out string problem)
        {
            problem = null;
            var v = (setting ?? "").Trim();
            switch (v.ToLowerInvariant())
            {
                case "": case "on": case "default": case "true": case "yes": case "1": return DefaultStoreSound;
                case "off": case "none": case "false": case "no": case "0": return null;
            }
            if (v.StartsWith("event:/", StringComparison.Ordinal) && v.Length > "event:/".Length && v.IndexOfAny(new[] { ' ', '\t' }) < 0) return v;
            problem = $"`store_sound`: `{v}` is not off or an FMOD event path (event:/...), using the default";
            return DefaultStoreSound;
        }
    }
}
