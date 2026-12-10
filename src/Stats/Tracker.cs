using System;
using System.Collections.Generic;
using System.Text;
using Il2CppVertigo.Snowbreed.Client;

namespace Stats
{
    /// <summary>
    /// Reads your own session counters from the game's <c>SessionTrackingModule.TrackingData</c>,
    /// the object the end screen is built from (<c>SessionEndScreenViewBehaviour.GenerateSessionResults(TrackingData, ...)</c>).
    ///
    /// TrackingData keeps a <c>Dictionary&lt;StatKey, int&gt;</c>. A StatKey is a stat type
    /// (<c>EStatType</c>: Misses 0, Hits 1, Kills 2, Headshots 3, DamageApplied 4, Heals 6,
    /// HarvestCollected 8, FrozenSelf 10, ...) plus optional filters (gun, zombie type, item,
    /// revive, consecutive...). Its constructor gives every filter a default, so the plain key
    /// (type only) is the natural total; the keys are built once and reused, so a refresh makes no
    /// new il2cpp objects. If a plain key is missing, the value falls back to a sum over the
    /// filtered keys of that type (one filter family, see <see cref="Fallback"/>) and the log says
    /// so; the dump key lists every key in the dictionary so the two can be checked against the
    /// end screen.
    /// </summary>
    public static class Tracker
    {
        public static int Kills, Damage, Headshots, Accuracy, Revives, Harvest, Frozen, Hits, Misses;
        private static StatKey _kills, _damage, _headshots, _hits, _misses, _revives, _harvest, _frozen;
        private static bool _built, _broken;
        private static readonly HashSet<string> FallbackLogged = new HashSet<string>();

        private static StatKey Key(EStatType type, bool revive = false)
        {
            var k = new StatKey();
            k.Type = type;
            k.IsRevive = revive;
            return k;
        }

        /// <summary>Reads every counter. False when there is no tracking data to read.</summary>
        public static bool Read(SessionTrackingModule module)
        {
            if (module == null || _broken) return false;
            SessionTrackingModule.TrackingData data;
            try { data = module.Data; } catch { return false; }
            if (data == null) return false;
            try
            {
                if (!_built)
                {
                    _kills = Key(EStatType.Kills); _damage = Key(EStatType.DamageApplied); _headshots = Key(EStatType.Headshots);
                    _hits = Key(EStatType.Hits); _misses = Key(EStatType.Misses); _revives = Key(EStatType.Heals, true);
                    _harvest = Key(EStatType.HarvestCollected); _frozen = Key(EStatType.FrozenSelf);
                    _built = true;
                }
                Kills = Get(data, _kills, EStatType.Kills, false);
                Damage = Get(data, _damage, EStatType.DamageApplied, false);
                Headshots = Get(data, _headshots, EStatType.Headshots, false);
                Hits = Get(data, _hits, EStatType.Hits, false);
                Misses = Get(data, _misses, EStatType.Misses, false);
                Revives = Get(data, _revives, EStatType.Heals, true);
                Harvest = Get(data, _harvest, EStatType.HarvestCollected, false);
                Frozen = Get(data, _frozen, EStatType.FrozenSelf, false);
                var shots = Hits + Misses;
                Accuracy = shots > 0 ? (int)Math.Round(100.0 * Hits / shots) : Row.Unknown;
                return true;
            }
            catch (Exception e)
            {
                Log.Fail("reading your session counters (TrackingData)", e);
                _broken = true;
                Log.Headline("your live counters are OFF for this run after that failure; other columns keep working");
                return false;
            }
        }

        private static int Get(SessionTrackingModule.TrackingData data, StatKey key, EStatType type, bool revive)
        {
            if (data.TryGetValue(key, out var v)) return v;
            return Fallback(data, type, revive);
        }

        /// <summary>
        /// No plain key of this type: sum the filtered keys of the type, by filter family (gun,
        /// zombie type, item, usage, reload), taking the gun family when it has entries, else the
        /// largest family, so a value counted per gun and per zombie type is not counted twice.
        /// Allocates (it walks the dictionary), but only while a stat has no plain key; 0 when the
        /// type has no entry at all (nothing happened yet).
        /// </summary>
        private static int Fallback(SessionTrackingModule.TrackingData data, EStatType type, bool revive)
        {
            var stats = data.stats;
            if (stats == null || stats.Count == 0) return 0;
            int gun = 0, zombie = 0, item = 0, usage = 0, reload = 0;
            var any = false;
            foreach (var kv in stats)
            {
                var k = kv.Key;
                if (k.Type != type || k.IsRevive != revive || k.Consecutive) continue;
                any = true;
                if (k.GunMeshId.HasValue) gun += kv.Value;
                else if (k.ZombieType.HasValue) zombie += kv.Value;
                else if (k.ItemTypeTableId.HasValue || k.ItemCellId.HasValue) item += kv.Value;
                else if (k.UsageType.HasValue) usage += kv.Value;
                else if (k.ReloadType.HasValue) reload += kv.Value;
            }
            if (!any) return 0;
            var v = gun > 0 ? gun : Math.Max(Math.Max(zombie, item), Math.Max(usage, reload));
            var what = $"{type}{(revive ? " (revive)" : "")}";
            if (FallbackLogged.Add(what)) Log.Line($"tracking: no plain key for {what}; using the sum over filtered keys (gun {gun}, zombie type {zombie}, item {item}, usage {usage}, reload {reload})");
            return v;
        }

        /// <summary>Every key in the tracking dictionary, for the dump.</summary>
        public static void DumpAll(SessionTrackingModule module, bool console)
        {
            if (module == null) { Log.Raw("- tracking: no session tracking module", console); return; }
            try
            {
                var data = module.Data;
                if (data == null) { Log.Raw("- tracking: the module has no data", console); return; }
                var stats = data.stats;
                Log.Raw($"- tracking: session state {data.SessionState}, {stats?.Count ?? 0} keys. Read: kills {Kills}, damage {Damage}, headshots {Headshots}, hits {Hits}, misses {Misses} (accuracy {(Accuracy < 0 ? "-" : Accuracy + "%")}), revives {Revives}, harvest {Harvest}, frozen {Frozen}", console);
                if (stats == null) return;
                var lines = new List<string>();
                foreach (var kv in stats) lines.Add($"{Describe(kv.Key)} = {kv.Value}");
                lines.Sort(StringComparer.Ordinal);
                var sb = new StringBuilder("  keys: ");
                foreach (var l in lines) sb.Append(l).Append("; ");
                Log.Raw(sb.ToString(), console);
            }
            catch (Exception e) { Log.Fail("listing the tracking dictionary", e); }
        }

        private static string Describe(StatKey k)
        {
            var sb = new StringBuilder(k.Type.ToString());
            if (k.GunMeshId.HasValue) sb.Append(" gun ").Append(k.GunMeshId.Value);
            if (k.ZombieType.HasValue) sb.Append(" zombie ").Append(k.ZombieType.Value);
            if (k.ItemTypeTableId.HasValue) sb.Append(" itemTable ").Append(k.ItemTypeTableId.Value);
            if (k.ItemCellId.HasValue) sb.Append(" itemCell ").Append(k.ItemCellId.Value);
            if (k.UsageType.HasValue) sb.Append(" usage ").Append(k.UsageType.Value);
            if (k.ReloadType.HasValue) sb.Append(" reload ").Append(k.ReloadType.Value);
            if (k.Consecutive) sb.Append(" consecutive");
            if (k.IsRevive) sb.Append(" revive");
            if (k.IsSelfHeal) sb.Append(" selfheal");
            if (k.IsGunModded) sb.Append(" modded");
            if (k.IsSessionBonusHarvest) sb.Append(" bonus");
            return sb.ToString();
        }
    }
}
