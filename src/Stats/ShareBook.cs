using System.Collections.Generic;

namespace Stats
{
    /// <summary>
    /// What the other players' Stats have shared, by the entity id each says is theirs, and how it
    /// goes into their row. Pure code (no game types), so src/StatsTest checks it.
    ///
    /// Rules:
    ///  - a packet is kept when nothing fresh is known for its id, or its sequence is newer than
    ///    the kept one's (a later packet that arrives first wins, a repeat is dropped);
    ///  - one sender, one id: a sender (CustomAvatars' host) that names a new id (a new pawn or
    ///    mission) drops what it shared under the old one;
    ///  - an entry not refreshed for <see cref="StaleSeconds"/> is dropped, and the row goes back
    ///    to what this PC counts itself ("-" for most columns);
    ///  - packets from one sender closer together than <see cref="MinGapSeconds"/> are dropped
    ///    (a sender sends every 3 s and at the mission end, and never twice in a second).
    /// </summary>
    public sealed class ShareBook
    {
        public const double StaleSeconds = 15.0;
        public const double MinGapSeconds = 0.5;

        public sealed class Entry
        {
            public int Host;
            public double At;
            public ShareWire.Payload P;
            public int Packets;
        }

        public enum Outcome { New, Updated, Old, Throttled }

        private readonly Dictionary<uint, Entry> _byId = new Dictionary<uint, Entry>();
        private readonly Dictionary<int, uint> _idByHost = new Dictionary<int, uint>();
        private readonly Dictionary<int, double> _lastFromHost = new Dictionary<int, double>();
        private readonly List<uint> _scratch = new List<uint>();

        public int Count => _byId.Count;
        public IEnumerable<KeyValuePair<uint, Entry>> Entries => _byId;

        public Outcome Accept(int host, in ShareWire.Payload p, double now)
        {
            if (_lastFromHost.TryGetValue(host, out var last) && now - last < MinGapSeconds && now >= last) return Outcome.Throttled;
            _lastFromHost[host] = now;

            if (_idByHost.TryGetValue(host, out var oldId) && oldId != p.EntityId)
            {
                if (_byId.TryGetValue(oldId, out var o) && o.Host == host) _byId.Remove(oldId);
            }
            _idByHost[host] = p.EntityId;

            if (_byId.TryGetValue(p.EntityId, out var e) && now - e.At <= StaleSeconds && e.Host == host)
            {
                if ((sbyte)(p.Seq - e.P.Seq) <= 0) return Outcome.Old;
                e.P = p; e.At = now; e.Packets++;
                return Outcome.Updated;
            }
            _byId[p.EntityId] = new Entry { Host = host, At = now, P = p, Packets = 1 };
            return Outcome.New;
        }

        /// <summary>The fresh entry for an id, if any.</summary>
        public bool TryGet(uint id, double now, out Entry e)
        {
            if (_byId.TryGetValue(id, out e) && now - e.At <= StaleSeconds) return true;
            e = null;
            return false;
        }

        /// <summary>Drops the stale entries; the ids dropped go into <paramref name="dropped"/> (may be null).</summary>
        public int Prune(double now, List<uint> dropped)
        {
            _scratch.Clear();
            foreach (var kv in _byId) if (now - kv.Value.At > StaleSeconds) _scratch.Add(kv.Key);
            foreach (var id in _scratch)
            {
                var host = _byId[id].Host;
                _byId.Remove(id);
                if (_idByHost.TryGetValue(host, out var h) && h == id) _idByHost.Remove(host);
                dropped?.Add(id);
            }
            return _scratch.Count;
        }

        public void Clear()
        {
            _byId.Clear();
            _idByHost.Clear();
            _lastFromHost.Clear();
        }

        /// <summary>
        /// Puts a shared entry into a row's values: every column it carries becomes
        /// <see cref="Src.Shared"/>; accuracy stays unknown when the sender has fired no shot.
        /// </summary>
        public static void Merge(Entry e, int[] v, Src[] src)
        {
            var p = e.P;
            Set(v, src, Col.Kills, p.Kills);
            Set(v, src, Col.Damage, p.Damage);
            Set(v, src, Col.Headshots, p.Headshots);
            Set(v, src, Col.Accuracy, p.Accuracy);
            Set(v, src, Col.Revives, p.Revives);
            Set(v, src, Col.Harvest, p.Harvest);
            Set(v, src, Col.Frozen, p.Frozen);
            Set(v, src, Col.Downs, p.Downs);
        }

        private static void Set(int[] v, Src[] src, Col c, int value)
        {
            v[(int)c] = value < 0 ? -1 : value;
            src[(int)c] = value < 0 ? Src.None : Src.Shared;
        }
    }
}
