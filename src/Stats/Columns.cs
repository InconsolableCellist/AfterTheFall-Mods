namespace Stats
{
    /// <summary>The columns the panel can show, in the order the settings name them.</summary>
    public enum Col { Kills, Damage, Headshots, Accuracy, Revives, Harvest, Downs, Frozen }

    /// <summary>
    /// Where a value in the table came from, per cell, for the log (F8 and the end-of-mission
    /// tables). The panel shows every known value the same way; only <see cref="None"/> is "-".
    /// </summary>
    public enum Src : byte
    {
        /// <summary>Nothing known: the panel shows "-".</summary>
        None,
        /// <summary>Your own counters, from your SessionTrackingModule.</summary>
        Own,
        /// <summary>Counted on this PC: kills from enemy death events, downs from health modules.</summary>
        Counted,
        /// <summary>Sent live by that player's own Stats (share = on), read from their tracking module.</summary>
        Shared,
        /// <summary>The game's end-screen results for that player.</summary>
        EndScreen,
    }
}
