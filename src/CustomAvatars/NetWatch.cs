using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppVertigo;
using Il2CppVertigo.Networking;
using Il2CppVertigo.Snowbreed.Client;

namespace CustomAvatars
{
    /// <summary>
    /// Network recon, read only: which of the game's transports is live, the Photon client's
    /// state if there is one, the party, and the game's own traffic counters. Nothing is sent,
    /// nothing is patched and nothing is written, not even Photon's TrafficStatsEnabled switch:
    /// only counters the client already keeps are read (PhotonPeer.BytesIn and BytesOut).
    ///
    /// The routes, all from docs/NETWORK.md: ClientGame.Instance's game systems (walked, then
    /// TryCast) give ClientNetwork, PartyGameSystem and HubServerResolverGameSystem;
    /// ClientNetwork.Client.ServerHost.Bus.Connection is the live connection and its Type the
    /// transport; ClientNetwork.manager.PhotonTransceiver.Client is the LoadBalancingClient. Room
    /// names and user ids are never logged in clear, only as a short hash.
    /// </summary>
    public static class NetWatch
    {
        private static float _next, _nextSummary;
        private static string _lastKey = "";
        private static long _lastIn = -1, _lastOut = -1;
        private static float _lastCountersAt;
        public static string Summary { get; private set; } = "not read yet";
        /// <summary>The game's Photon traffic over the last 10 s, for the Net sync lines to compare with.</summary>
        public static string LastCounters { get; private set; } = "";
        public static readonly List<string> Changes = new List<string>();

        public static void OnScene(string scene)
        {
            FindCache.Clear();
            FindMissAt.Clear();
            _next = 0f;
            ModLog.Line($"- {ModLog.Stamp} Net: scene `{scene}`: {Read(out _)}");
        }

        private static bool _sectionWritten;

        public static void Tick(float now)
        {
            if (now < _next) return;
            if (!_sectionWritten)
            {
                _sectionWritten = true;
                ModLog.Section($"{ModLog.Stamp} Net (NetWatch reads only; what the mod sends is in the `Net sync` lines)");
                ModLog.Line("Lines starting `Net` give the live transport, the Photon client's state, the hub connection, the party, and every 10 s the game's Photon traffic. Room names and ids are short hashes. See docs/NETWORK.md.");
            }
            // Every 5 s (was every second): a read-only diagnostic that walks the Photon client and
            // the party with a few dozen boxed interop reads and builds a long line each time.
            _next = now + 5f;
            string line;
            try { line = Read(out var key); if (key != _lastKey) { _lastKey = key; Change(line); } }
            catch (Exception e) { ModLog.Fail("Net: reading the network state", e); return; }
            if (now >= _nextSummary)
            {
                _nextSummary = now + 10f;
                LastCounters = Counters(now);
                ModLog.Line($"- {ModLog.Stamp} Net (every 10 s): {line}{LastCounters}");
            }
            Summary = line;
        }

        private static void Change(string line)
        {
            if (Changes.Count >= 12) Changes.RemoveAt(0);
            Changes.Add($"{DateTime.Now:HH:mm:ss} {line}");
            ModLog.Line($"- {ModLog.Stamp} Net change: {line}");
        }

        private static string Hash(string s)
        {
            if (string.IsNullOrEmpty(s)) return "-";
            using var sha = SHA256.Create();
            return "#" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s)), 0, 4).Replace("-", "").ToLowerInvariant();
        }

        private static readonly Dictionary<(IntPtr, Type), Il2CppObjectBase> FindCache = new Dictionary<(IntPtr, Type), Il2CppObjectBase>();
        private static readonly Dictionary<(IntPtr, Type), float> FindMissAt = new Dictionary<(IntPtr, Type), float>();

        /// <summary>
        /// A game system of the game instance, found once by walking its list and then cached per
        /// game instance: each walk wrapped every system (about two hundred) and the mod walked the
        /// list several times a second in 0.8.2.
        /// </summary>
        internal static T Find<T>(GameInstance game) where T : Il2CppObjectBase
        {
            if (game == null) return null;
            var key = (game.Pointer, typeof(T));
            if (FindCache.TryGetValue(key, out var cached))
            {
                if (cached is T hit && hit.Pointer != IntPtr.Zero) return hit;
                if (cached == null && FindMissAt.TryGetValue(key, out var at) && UnityEngine.Time.realtimeSinceStartup - at < 5f) return null;
            }
            T found = null;
            var systems = game.systems;
            if (systems == null) return null;
            for (var i = 0; i < systems.Count && found == null; i++)
            {
                try
                {
                    var sys = systems[i]?.System;
                    var cast = sys?.TryCast<T>();
                    if (cast != null) found = cast;
                }
                catch { }
            }
            // A miss is remembered for 5 s (a system can appear after the game instance), a hit until
            // its object dies or the next scene (OnScene clears the cache).
            FindCache[key] = found;
            if (found == null) FindMissAt[key] = UnityEngine.Time.realtimeSinceStartup;
            if (FindCache.Count > 64) { FindCache.Clear(); FindMissAt.Clear(); }
            return found;
        }

        private static Il2CppPhoton.Realtime.LoadBalancingClient _client;

        /// <summary>One line, and a key of the facts that count as a change (transport, room, party, state).</summary>
        private static string Read(out string key)
        {
            var sb = new StringBuilder();
            var k = new StringBuilder();
            _client = null;
            ClientGame game = null;
            try { if (ClientGame.Exists) game = ClientGame.Instance; } catch { }
            if (game == null) { key = "no ClientGame"; return "no ClientGame instance"; }

            // The live transport.
            ClientNetwork net = null;
            try { net = Find<ClientNetwork>(game); } catch { }
            if (net == null) sb.Append("ClientNetwork not found; ");
            else
            {
                try
                {
                    var c = net.Client;
                    Connection conn = null;
                    try { conn = c?.ServerHost?.Bus?.Connection; } catch { }
                    var type = conn != null ? conn.Type.ToString() : "none";
                    sb.Append($"connected={net.IsConnected}, transport {type}");
                    k.Append(type);
                    var photonConn = conn?.TryCast<PhotonRealtimeConnection>();
                    if (photonConn != null) sb.Append($" (Photon actor {photonConn.ActorId}, room {Hash(photonConn.RoomName)}, region {photonConn.Region})");
                    try { if (conn != null) sb.Append($", quality {conn.Quality}"); } catch { }
                    sb.Append("; ");
                }
                catch (Exception e) { sb.Append($"client unreadable ({e.GetType().Name}); "); }
                try
                {
                    var helper = net.clientConnectionHelper;
                    if (helper != null)
                    {
                        var won = new List<string>();
                        var set = helper.succeededConnectionTypes;
                        if (set != null) { var en = set.GetEnumerator(); while (en.MoveNext()) won.Add(en.Current.ToString()); }
                        sb.Append($"connectors that succeeded: {(won.Count == 0 ? "none" : string.Join(", ", won))}, attempts {helper.AttemptCount}; ");
                        k.Append('/').Append(string.Join(",", won));
                    }
                }
                catch { }
                try { _client = net.manager?.PhotonTransceiver?.Client; } catch { }
            }

            // Photon.
            if (_client == null) sb.Append("Photon client: none; ");
            else
            {
                try
                {
                    var room = _client.CurrentRoom;
                    sb.Append($"Photon state {_client.State}, server {_client.Server}, in room {_client.InRoom}");
                    k.Append($"/{_client.State}/{_client.InRoom}");
                    if (room != null)
                    {
                        sb.Append($" ({Hash(room.Name)}: {room.PlayerCount} of {room.MaxPlayers} players, open {room.IsOpen}, visible {room.IsVisible}, master {room.MasterClientId}, publish user id {room.PublishUserId})");
                        k.Append($"/{Hash(room.Name)}/{room.PlayerCount}");
                    }
                    try { sb.Append($", local actor {_client.LocalPlayer?.ActorNumber}"); } catch { }
                    sb.Append("; ");
                }
                catch (Exception e) { sb.Append($"Photon client unreadable ({e.GetType().Name}); "); }
            }

            // The hub.
            try
            {
                var hub = Find<HubServerResolverGameSystem>(game);
                if (hub != null) { sb.Append($"hub connection {hub.HubConnectionState}{(hub.IsConnectingToSelfHostedHub ? ", connecting to a self-hosted hub" : "")}; "); k.Append('/').Append(hub.HubConnectionState); }
            }
            catch { }

            // The party.
            try
            {
                var party = Find<PartyGameSystem>(game);
                if (party != null)
                {
                    var size = -1;
                    try { size = party.Party?.Users?.Count ?? -1; } catch { }
                    sb.Append($"party: in party {party.IsInParty}, private {party.IsInPrivateParty}, leader {party.IsLocalUserPartyLeader}, in lobby or playing {party.IsInLobbyOrPlaying}, size {(size < 0 ? "-" : size.ToString())}, party {Hash(party.PartyId)}");
                    k.Append($"/{party.IsInParty}/{party.IsInPrivateParty}/{size}");
                }
            }
            catch (Exception e) { sb.Append($"party unreadable ({e.GetType().Name})"); }

            key = k.ToString();
            return sb.ToString();
        }

        /// <summary>The game's own traffic since the last call, from the counters Photon always keeps.</summary>
        private static string Counters(float now)
        {
            if (_client == null) return "";
            try
            {
                var peer = _client.LoadBalancingPeer;
                if (peer == null) return "";
                long bin = peer.BytesIn, bout = peer.BytesOut;
                var line = "";
                if (_lastIn >= 0 && now > _lastCountersAt)
                {
                    var s = now - _lastCountersAt;
                    line = $"; Photon traffic over {s:0} s: {(bout - _lastOut) / s:0} bytes/s out, {(bin - _lastIn) / s:0} bytes/s in (totals {bout:N0} out, {bin:N0} in), round trip {peer.RoundTripTime} ms" +
                           $"{(peer.TrafficStatsEnabled ? $", packets {peer.TrafficStatsOutgoing?.TotalPacketCount} out, {peer.TrafficStatsIncoming?.TotalPacketCount} in" : ", packet counts off (TrafficStatsEnabled is false; not switched on)")}";
                }
                _lastIn = bin; _lastOut = bout; _lastCountersAt = now;
                return line;
            }
            catch (Exception e) { return $"; counters unreadable ({e.GetType().Name})"; }
        }

        public static string Describe()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"- now: {Summary}");
            foreach (var c in Changes) sb.AppendLine($"  - {c}");
            return sb.ToString();
        }
    }
}
