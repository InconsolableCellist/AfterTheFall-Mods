using System.Collections.Generic;

namespace StayPutVR.Bite
{
    /// <summary>
    /// StayPutVR's two messages on CustomAvatars' extension channel (channel <see cref="Channel"/>).
    /// Pure, so the tests run it. Every message starts with a magic byte and a format version, so a
    /// stray packet on the channel is refused.
    ///
    ///   presence: 'S' 1 'P' flags     flags bit 0: "I accept bites" (bite_victim on and armed)
    ///   bite:     'S' 1 'B' seq(2)    sent to one player
    ///
    /// The receiver of a bite re-checks its own switches before anything happens; a presence only
    /// lets the biter skip players who would refuse anyway.
    /// </summary>
    public static class BiteWire
    {
        public const byte Channel = 1;
        public const byte Magic = (byte)'S';
        public const byte Format = 1;
        public const byte KindPresence = (byte)'P';
        public const byte KindBite = (byte)'B';

        public enum Kind { Bad, Presence, Bite }

        public static byte[] Presence(bool acceptsBites) => new[] { Magic, Format, KindPresence, (byte)(acceptsBites ? 1 : 0) };

        public static byte[] Bite(ushort seq) => new[] { Magic, Format, KindBite, (byte)seq, (byte)(seq >> 8) };

        /// <summary>The kind of a well-formed message, with its fields; <see cref="Kind.Bad"/> for anything else.</summary>
        public static Kind Read(byte[] d, out bool acceptsBites, out ushort seq)
        {
            acceptsBites = false;
            seq = 0;
            if (d == null || d.Length < 3 || d[0] != Magic || d[1] != Format) return Kind.Bad;
            if (d[2] == KindPresence && d.Length == 4 && d[3] <= 1) { acceptsBites = d[3] == 1; return Kind.Presence; }
            if (d[2] == KindBite && d.Length == 5) { seq = (ushort)(d[3] | d[4] << 8); return Kind.Bite; }
            return Kind.Bad;
        }
    }

    /// <summary>
    /// Who among the other players runs StayPutVR and accepts bites, from their presence messages.
    /// Pure. Fail closed: a player is bitable only while their last presence said so, they are still
    /// a peer of the extension channel, and they spoke within <see cref="ExpireSeconds"/>.
    /// </summary>
    public sealed class BiteRoster
    {
        public const float ExpireSeconds = 35f;
        public const float HeartbeatSeconds = 10f;

        public sealed class Peer { public int Host; public bool Accepts; public double LastSeen; }

        public readonly Dictionary<int, Peer> Peers = new Dictionary<int, Peer>();
        private readonly List<int> _scratch = new List<int>();
        private readonly HashSet<int> _known = new HashSet<int>();
        private bool _lastAdvertised, _everAdvertised;
        private double _nextHeartbeat;

        /// <summary>A presence arrived. True when this player was not in the roster before.</summary>
        public bool OnPresence(int host, bool accepts, double now)
        {
            var isNew = !Peers.TryGetValue(host, out var p);
            if (isNew) { p = new Peer { Host = host }; Peers[host] = p; }
            p.Accepts = accepts;
            p.LastSeen = now;
            return isNew;
        }

        public bool Accepts(int host, double now) => Peers.TryGetValue(host, out var p) && p.Accepts && now - p.LastSeen <= ExpireSeconds;

        public int Bitable(double now)
        {
            var n = 0;
            foreach (var p in Peers.Values) if (p.Accepts && now - p.LastSeen <= ExpireSeconds) n++;
            return n;
        }

        /// <summary>
        /// Called once a second with the extension peers (players who completed CustomAvatars'
        /// handshake). Drops players who left or went quiet. Returns true when our own presence
        /// should go out now: a new peer appeared, our answer changed, or the heartbeat is due.
        /// </summary>
        public bool Refresh(IList<int> present, bool weAccept, double now, out string why)
        {
            why = null;
            _scratch.Clear();
            foreach (var kv in Peers)
                if (!present.Contains(kv.Key) || now - kv.Value.LastSeen > ExpireSeconds) _scratch.Add(kv.Key);
            foreach (var h in _scratch) Peers.Remove(h);

            var newPeer = false;
            foreach (var h in present) if (_known.Add(h)) newPeer = true;
            _scratch.Clear();
            foreach (var h in _known) if (!present.Contains(h)) _scratch.Add(h);
            foreach (var h in _scratch) _known.Remove(h);

            if (present.Count == 0) { _everAdvertised = false; return false; }
            if (!_everAdvertised) why = "first presence to the players here";
            else if (newPeer) why = "a player joined";
            else if (weAccept != _lastAdvertised) why = weAccept ? "you now accept bites" : "you no longer accept bites";
            else if (now >= _nextHeartbeat) why = "heartbeat";
            return why != null;
        }

        /// <summary>The presence went out.</summary>
        public void Advertised(bool weAccept, double now)
        {
            _lastAdvertised = weAccept;
            _everAdvertised = true;
            _nextHeartbeat = now + HeartbeatSeconds;
        }

        public void Clear()
        {
            Peers.Clear();
            _known.Clear();
            _everAdvertised = false;
        }
    }
}
