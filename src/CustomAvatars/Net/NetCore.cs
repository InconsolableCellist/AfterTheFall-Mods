using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomAvatars.Net
{
    /// <summary>What the gate knows about the session. Filled from the game by NetSync, by hand in src/NetTest.</summary>
    public sealed class GateInput
    {
        public bool NetOn = true;
        public bool Stopped;
        public string StopReason = "";
        /// <summary>The game's HubServerResolverGameSystem.HubConnectionState as text ("None" when not in the hub).</summary>
        public string HubState = "None";
        /// <summary>ClientNetwork's connection helper lists HubDirect among the connectors that succeeded.</summary>
        public bool HubDirect;
        /// <summary>HubGame.IsActive: this PC runs a self-hosted hub.</summary>
        public bool HubGameActive;
        /// <summary>ClientNetwork is connected to a game server (a mission or lobby server run by the party leader).</summary>
        public bool GameConnected;
        /// <summary>ServerGame.Exists: this PC runs the session's server (it is the party leader).</summary>
        public bool LocalServer;
        /// <summary>The carrier is subscribed and can send (false: <see cref="CarrierWhy"/>).</summary>
        public bool CarrierReady = true;
        public string CarrierWhy = "";
        public int PartySize;
        /// <summary>The host ids of the other human players in the session (remote player pawns that are not AI).</summary>
        public readonly List<int> OtherPlayers = new List<int>();
        /// <summary>How many of <see cref="OtherPlayers"/> are not members of the local player's party (or could not be matched to one).</summary>
        public int Strangers;
    }

    /// <summary>
    /// The one place every send is decided. Pure, so src/NetTest scripts it.
    ///
    /// The rule (README "Networking"):
    ///   1. net is on and the mod has not stopped itself this session;
    ///   2. not the hub: the hub connection state is None, no HubDirect connection succeeded and
    ///      this PC runs no self-hosted hub;
    ///   3. connected to a game server;
    ///   4. the self-test echo also needs this PC to run the session's server, and every other
    ///      player to have completed the handshake (there is usually nobody else);
    ///   5. any other message needs a party of at least two, at least one other player in the
    ///      session, and every other player in the session to be a member of the party;
    ///   6. the handshake (Hello) may then go out. It is the only thing a player without the mod
    ///      ever receives;
    ///   7. everything else needs every other player in the session to have completed the
    ///      handshake. The carrier is a broadcast (the game compiled no targeted send for it), so
    ///      one player without the mod in the session means only the handshake is sent.
    /// The solo mission started from the hub reported `private False`, so the party's
    /// joinability is not part of the rule.
    /// </summary>
    public static class NetGate
    {
        public enum Why : byte { Open, Stopped, NetOff, Hub, NotConnected, CarrierNotReady, NoLocalServer, EchoWithPlayers, SmallParty, NoPlayers, Strangers, Incomplete }

        /// <summary>
        /// The decision without any text, for the per-frame callers: allocates nothing. 0.9.1
        /// formatted a reason string on every call, several times a frame.
        /// </summary>
        public static Why Decide(GateInput g, NetProtocol.Type type, Func<int, bool> completed, out int missing)
        {
            missing = 0;
            if (g.Stopped) return Why.Stopped;
            if (!g.NetOn) return Why.NetOff;
            if (g.HubState != "None" || g.HubDirect || g.HubGameActive) return Why.Hub;
            if (!g.GameConnected) return Why.NotConnected;
            if (!g.CarrierReady) return Why.CarrierNotReady;
            for (var i = 0; i < g.OtherPlayers.Count; i++) if (!completed(g.OtherPlayers[i])) missing++;
            if (type == NetProtocol.Type.Echo)
            {
                // The echo and its reply are broadcasts (no targeted send exists for this message
                // type), so the self-test runs only while no other player is in the session.
                if (!g.LocalServer) return Why.NoLocalServer;
                if (g.OtherPlayers.Count > 0) return Why.EchoWithPlayers;
                return Why.Open;
            }
            if (g.PartySize < 2) return Why.SmallParty;
            if (g.OtherPlayers.Count == 0) return Why.NoPlayers;
            if (g.Strangers > 0) return Why.Strangers;
            if (type == NetProtocol.Type.Hello) return Why.Open;
            if (missing > 0) return Why.Incomplete;
            return Why.Open;
        }

        public static bool Allows(GateInput g, NetProtocol.Type type, Func<int, bool> completed) => Decide(g, type, completed, out _) == Why.Open;

        public static bool Allows(GateInput g, NetProtocol.Type type, Func<int, bool> completed, out string why)
        {
            var w = Decide(g, type, completed, out var missing);
            why = Text(g, w, missing);
            return w == Why.Open;
        }

        public static string Text(GateInput g, Why w, int missing)
        {
            switch (w)
            {
                case Why.Open: return "";
                case Why.Stopped: return $"stopped for this session: {g.StopReason}";
                case Why.NetOff: return "net = off";
                case Why.Hub: return $"in the hub (hub connection {g.HubState}{(g.HubDirect ? ", HubDirect" : "")}{(g.HubGameActive ? ", self-hosted hub" : "")})";
                case Why.NotConnected: return "not connected to a game server";
                case Why.CarrierNotReady: return $"the carrier is not ready: {g.CarrierWhy}";
                case Why.NoLocalServer: return "the self-test needs this PC to run the session's server";
                case Why.EchoWithPlayers: return "another player is in the session; the self-test runs only before anyone joins";
                case Why.SmallParty: return $"party of {g.PartySize}";
                case Why.NoPlayers: return "no other player in the session";
                case Why.Strangers: return $"{g.Strangers} of {g.OtherPlayers.Count} other players are not in the party";
                case Why.Incomplete: return $"{missing} of {g.OtherPlayers.Count} other players have not completed the handshake (only the handshake is sent)";
                default: return w.ToString();
            }
        }
    }

    /// <summary>
    /// Hard limits that the code enforces: packet size, packets per second in total and per type.
    /// The first breach stops all sending for the session.
    /// </summary>
    public sealed class NetLimits
    {
        public const int TotalPerSecond = 30;
        public static int PerType(NetProtocol.Type t)
        {
            switch (t)
            {
                case NetProtocol.Type.Face: return 20;
                case NetProtocol.Type.Hello: return 2;
                case NetProtocol.Type.Announce: return 2;
                case NetProtocol.Type.AnnounceAck: return 6;
                case NetProtocol.Type.Goodbye: return 3;
                case NetProtocol.Type.Echo: return 2;
                // Above the 3 a second NetSession.SendExtension lets through, so another mod's
                // traffic is refused there and never reaches this limit, whose breach stops the session.
                case NetProtocol.Type.Extension: return 4;
                default: return 0;
            }
        }

        private readonly Queue<(float t, NetProtocol.Type type)> _window = new Queue<(float, NetProtocol.Type)>();

        /// <summary>Checks one send at time <paramref name="now"/> (seconds). Returns false and a reason when it would breach a limit.</summary>
        public bool Check(NetProtocol.Type type, int bytes, float now, out string why)
        {
            why = "";
            if (bytes > NetProtocol.MaxPacket) { why = $"a {type} packet of {bytes} bytes is over the {NetProtocol.MaxPacket} byte limit"; return false; }
            while (_window.Count > 0 && now - _window.Peek().t >= 1f) _window.Dequeue();
            if (_window.Count + 1 > TotalPerSecond) { why = $"more than {TotalPerSecond} packets in one second"; return false; }
            var ofType = 0;
            foreach (var e in _window) if (e.type == type) ofType++;
            if (ofType + 1 > PerType(type)) { why = $"more than {PerType(type)} {type} packets in one second"; return false; }
            _window.Enqueue((now, type));
            return true;
        }
    }

    /// <summary>
    /// The handshake per peer, keyed by the game's host id. Pure. Each side picks a random nonce;
    /// a Hello carries the sender's nonce and the nonces it has heard. A peer is complete once we
    /// have its Hello and its Hello lists our nonce. Our Hellos go out on a spaced schedule (now,
    /// then 1, 2, 4 and 8 s apart, never closer than 0.6 s). The schedule starts again when a new
    /// player appears or a peer's Hello shows it has not heard us, and otherwise stops. A session
    /// sends at most <see cref="Budget"/> Hellos in all.
    /// </summary>
    public sealed class Handshake
    {
        public sealed class Peer
        {
            public int Host;
            public uint Nonce;
            public string ModVersion = "";
            public bool HeardUs;
            public float FirstSeen, LastSeen;
            public bool Gone;
            public bool Complete => Nonce != 0 && HeardUs && !Gone;
        }

        public const int Budget = 40;
        public const float MinGap = 0.6f;
        private static readonly float[] Gaps = { 1f, 2f, 4f, 8f };
        public readonly uint OurNonce;
        public readonly Dictionary<int, Peer> Peers = new Dictionary<int, Peer>();
        private int _left;           // Hellos left in the current schedule
        private float _nextAt;
        private float _lastSent = -100f;
        public int HellosSent;
        public bool BudgetSpent => HellosSent >= Budget;
        public readonly List<string> Events = new List<string>();

        public Handshake(uint nonce) { OurNonce = nonce == 0 ? 1u : nonce; }

        public bool IsComplete(int host) => Peers.TryGetValue(host, out var p) && p.Complete;

        /// <summary>(Re)starts the Hello schedule, for a new player in the session or a peer that has not heard us.</summary>
        public void Restart(float now, string why)
        {
            if (_left == Gaps.Length + 1 && _nextAt <= now + MinGap) return;   // a fresh schedule is about to start anyway
            _left = Gaps.Length + 1;
            _nextAt = Math.Max(now, _lastSent + MinGap);
            Events.Add($"hello schedule started ({why})");
        }

        /// <summary>The Hello to send now, or null. Call every frame while the gate allows Hellos.</summary>
        public NetProtocol.Hello Due(float now)
        {
            if (_left <= 0 || now < _nextAt || BudgetSpent) return null;
            var sent = Gaps.Length + 1 - _left;
            _left--;
            _nextAt = now + (sent < Gaps.Length ? Gaps[sent] : 0f);
            _lastSent = now;
            HellosSent++;
            if (BudgetSpent) Events.Add($"hello budget of {Budget} spent; no more Hellos this session");
            var h = new NetProtocol.Hello { Nonce = OurNonce };
            foreach (var p in Peers.Values) if (!p.Gone && p.Nonce != 0 && h.Heard.Count < NetProtocol.MaxEchoes) h.Heard.Add(p.Nonce);
            return h;
        }

        /// <summary>
        /// A Hello from <paramref name="host"/>. Duplicates and reordering are harmless: the state
        /// only moves forward, and a peer that changes its nonce (a restart) starts again.
        /// Returns true when this Hello completed the handshake with that peer.
        /// </summary>
        public bool OnHello(int host, NetProtocol.Hello h, float now)
        {
            if (!Peers.TryGetValue(host, out var p)) { p = new Peer { Host = host, FirstSeen = now }; Peers[host] = p; }
            var was = p.Complete;
            var newNonce = p.Nonce != h.Nonce;
            if (p.Nonce != 0 && newNonce) { p.HeardUs = false; was = false; Events.Add($"peer {host} restarted (new nonce)"); }
            var cameBack = p.Gone;
            p.Nonce = h.Nonce;
            p.ModVersion = h.ModVersion;
            p.LastSeen = now;
            p.Gone = false;
            if (cameBack) was = false;
            var heard = h.Heard.Contains(OurNonce);
            if (p.HeardUs && !heard) Events.Add($"peer {host} no longer lists us (it started over, or this Hello is an old one)");
            p.HeardUs = heard;
            // It has not heard us yet, or it is new to us: it must get a Hello that lists its nonce.
            if (!p.HeardUs) Restart(now, $"peer {host} has not heard us");
            else if (newNonce || cameBack) Restart(now, $"peer {host} is new and needs to hear that we heard it");
            if (!was && p.Complete) { Events.Add($"handshake complete with peer {host} (mod {p.ModVersion})"); return true; }
            return false;
        }

        public void OnGoodbye(int host)
        {
            if (Peers.TryGetValue(host, out var p) && !p.Gone) { p.Gone = true; Events.Add($"peer {host} said goodbye"); }
        }

        /// <summary>Marks peers that are no longer in the session as gone.</summary>
        public void Prune(ICollection<int> present)
        {
            foreach (var p in Peers.Values) if (!p.Gone && !present.Contains(p.Host)) { p.Gone = true; Events.Add($"peer {p.Host} left the session"); }
        }

        public void Reset()
        {
            Peers.Clear();
            _left = 0;
            HellosSent = 0;
            _lastSent = -100f;
        }
    }

    /// <summary>
    /// Our avatar announce, resent every 2 s (at most 10 times) until every complete peer has
    /// acknowledged this sequence number. Pure.
    /// </summary>
    public sealed class AnnounceSender
    {
        public NetProtocol.Announce Current;
        private ushort _seq;
        private float _lastSent = -100f;
        private int _sends;
        private readonly HashSet<int> _acked = new HashSet<int>();

        public void Set(string name, byte[] sha, float headHeight, float suggestedScale, bool none)
        {
            Current = new NetProtocol.Announce { Seq = ++_seq, Name = name ?? "", Sha256 = sha ?? new byte[32], HeadHeight = headHeight, SuggestedScale = suggestedScale, None = none };
            _acked.Clear();
            _sends = 0;
            _lastSent = -100f;
        }

        /// <summary>A peer completed the handshake: it needs the announce too.</summary>
        public void PeerJoined(int host) { _acked.Remove(host); _sends = Math.Min(_sends, 5); _lastSent = -100f; }

        public void OnAck(int host, ushort seq) { if (Current != null && seq == Current.Seq) _acked.Add(host); }

        public bool AllAcked(IEnumerable<int> peers) => Current == null || peers.All(_acked.Contains);

        public NetProtocol.Announce Due(float now, IEnumerable<int> peers)
        {
            if (Current == null || AllAcked(peers) || _sends >= 10 || now - _lastSent < 2f) return null;
            _sends++;
            _lastSent = now;
            return Current;
        }
    }
}

namespace CustomAvatars.Net
{
    /// <summary>
    /// Which game body belongs to which player host. Pure, so src/NetTest runs it. The routes, in
    /// order: (1) the host's pawn names its body (ClientPlayerEntity.SnowbreedPlayerBodyIKModule
    /// .PlayerBodyBehaviour, read from the host side); (2) the body's own module names its host
    /// (the 0.7.2 route, which gave nothing for remote bodies); (3) when exactly one usable body
    /// and exactly one player are left unmapped, they are paired. AI bodies and the local pawn's
    /// body are never given to a player.
    /// </summary>
    public static class BodyMap
    {
        public sealed class Body
        {
            public int Id;
            public long Ptr;
            /// <summary>Active and initialized, and not the body the local-body decision picked.</summary>
            public bool Usable;
            /// <summary>The host the body's own module names, or null.</summary>
            public int? ModuleHost;
        }

        public sealed class Result
        {
            public readonly Dictionary<int, int> HostByBody = new Dictionary<int, int>();
            public readonly HashSet<int> AiBodies = new HashSet<int>();
            public int LocalBody = int.MinValue;
            /// <summary>Per player host: how its body was found, or why it was not.</summary>
            public readonly Dictionary<int, string> Reason = new Dictionary<int, string>();
        }

        public static Result Map(IList<Body> bodies, IDictionary<long, int> hostByBodyPtr, ICollection<long> aiBodyPtrs, long localBodyPtr, IList<int> players)
        {
            var r = new Result();
            var playerSet = new HashSet<int>(players);
            var taken = new HashSet<int>();
            foreach (var b in bodies)
            {
                if (b.Ptr != 0 && b.Ptr == localBodyPtr) { r.LocalBody = b.Id; continue; }
                if (b.Ptr != 0 && aiBodyPtrs.Contains(b.Ptr)) { r.AiBodies.Add(b.Id); continue; }
                if (b.Ptr != 0 && hostByBodyPtr.TryGetValue(b.Ptr, out var h) && playerSet.Contains(h) && taken.Add(h))
                {
                    r.HostByBody[b.Id] = h;
                    r.Reason[h] = $"body #{b.Id}: its pawn's body (host side)";
                }
            }
            foreach (var b in bodies)
            {
                if (r.HostByBody.ContainsKey(b.Id) || r.AiBodies.Contains(b.Id) || b.Id == r.LocalBody) continue;
                if (b.ModuleHost is int mh && playerSet.Contains(mh) && taken.Add(mh))
                {
                    r.HostByBody[b.Id] = mh;
                    r.Reason[mh] = $"body #{b.Id}: the body's own module";
                }
            }
            var freeBodies = new List<Body>();
            foreach (var b in bodies)
                if (b.Usable && !r.HostByBody.ContainsKey(b.Id) && !r.AiBodies.Contains(b.Id) && b.Id != r.LocalBody && !hostByBodyPtr.ContainsKey(b.Ptr)) freeBodies.Add(b);
            var freePlayers = new List<int>();
            foreach (var p in players) if (!taken.Contains(p)) freePlayers.Add(p);
            if (freeBodies.Count == 1 && freePlayers.Count == 1)
            {
                r.HostByBody[freeBodies[0].Id] = freePlayers[0];
                r.Reason[freePlayers[0]] = $"body #{freeBodies[0].Id}: the only unmapped body and the only unmapped player, paired";
                taken.Add(freePlayers[0]);
            }
            foreach (var p in players)
                if (!taken.Contains(p))
                    r.Reason[p] = freePlayers.Count > 1 && freeBodies.Count > 0
                        ? $"no body: {freeBodies.Count} unmapped bodies and {freePlayers.Count} unmapped players, too many to pair by elimination"
                        : freeBodies.Count == 0 ? "no body: its pawn names no body and no unmapped body is active" : "no body found";
            return r;
        }
    }

    /// <summary>Why the local face stream is or is not sent. Pure, so src/NetTest runs it.</summary>
    public static class FaceSend
    {
        /// <summary>Null when a face frame may be built; otherwise the reason it is not.</summary>
        public static string Why(bool faceOn, bool socketOpen, bool driver, int parametersRead, double secondsSinceData, float staleSeconds, long datagrams, int stateCount, int valuesPresent, bool gateOpen, string gateWhy)
        {
            if (!faceOn) return "face = off";
            if (!socketOpen) return "the face tracking socket is not open";
            if (secondsSinceData < 0)
                return datagrams > 0
                    ? $"VRCFaceTracking's {datagrams} datagrams held no readable float or bool message, so no face value arrived (see the `face:` lines)"
                    : "no face data has arrived from VRCFaceTracking";
            if (secondsSinceData > staleSeconds) return $"no face data for {secondsSinceData:0} s";
            if (!driver || parametersRead == 0) return "your avatar has no face driver yet (no face shapes or eye bones mapped, or no avatar shown)";
            if (valuesPresent == 0) return $"none of the {parametersRead} parameters your avatar reads has arrived ({stateCount} other parameters did)";
            if (!gateOpen) return $"the gate: {gateWhy}";
            return null;
        }
    }
}
