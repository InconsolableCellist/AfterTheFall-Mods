using System;

namespace StayPutVR.Trigger
{
    /// <summary>Who dealt a hit, as far as the game's entity ids say.</summary>
    public enum Dealer
    {
        /// <summary>Id 0, the game's <c>EntitySystem.InvalidEntityId</c>.</summary>
        None,
        /// <summary>Id 1, the game's <c>EntitySystem.EnvironmentEntityId</c>: falls, hazards and the like.</summary>
        Environment,
        /// <summary>Your own player entity: your own explosives, mostly.</summary>
        Self,
        /// <summary>Another player's entity: friendly fire.</summary>
        Player,
        /// <summary>An entity the game's EntitySystem lists as an enemy.</summary>
        Zombie,
        /// <summary>None of the above. Treated as not a zombie, and logged with its id.</summary>
        Unknown,
    }

    /// <summary>
    /// Sorts the dealer id of a hit (<c>DamagedEventArgs.DamagerId</c>) and decides whether it may
    /// shock. Pure, so the tests run it: the lookups into the game's EntitySystem are passed in.
    /// </summary>
    public static class DamageSource
    {
        public const uint InvalidId = 0;
        public const uint EnvironmentId = 1;

        /// <param name="localId">Your own player id, or 0 when it could not be read.</param>
        /// <param name="isPlayer">EntitySystem.TryGetPlayerForId.</param>
        /// <param name="isEnemy">EntitySystem.TryGetEnemyForId.</param>
        public static Dealer Classify(uint id, uint localId, Func<uint, bool> isPlayer, Func<uint, bool> isEnemy)
        {
            if (id == InvalidId) return Dealer.None;
            if (id == EnvironmentId) return Dealer.Environment;
            if (localId != 0 && id == localId) return Dealer.Self;
            bool player = false, enemy = false;
            try { player = isPlayer != null && isPlayer(id); } catch { }
            if (player) return Dealer.Player;
            try { enemy = isEnemy != null && isEnemy(id); } catch { }
            return enemy ? Dealer.Zombie : Dealer.Unknown;
        }

        /// <summary>Null when a hit from this dealer may shock under the <c>sources</c> setting; otherwise why not.</summary>
        public static string Hold(Dealer dealer, bool allSources, uint id)
        {
            if (allSources || dealer == Dealer.Zombie) return null;
            switch (dealer)
            {
                case Dealer.None: return "not a zombie (no dealer)";
                case Dealer.Environment: return "not a zombie (the environment: a fall or a hazard)";
                case Dealer.Self: return "not a zombie (your own damage)";
                case Dealer.Player: return $"not a zombie (another player, id {id})";
                default: return $"not a zombie (dealer id {id} is neither a player nor an enemy the game lists)";
            }
        }

        public static string Name(Dealer d) => d switch
        {
            Dealer.None => "nobody",
            Dealer.Environment => "the environment",
            Dealer.Self => "yourself",
            Dealer.Player => "a player",
            Dealer.Zombie => "a zombie",
            _ => "unknown",
        };
    }
}
