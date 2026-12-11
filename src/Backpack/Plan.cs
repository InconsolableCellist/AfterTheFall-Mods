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
    }
}
