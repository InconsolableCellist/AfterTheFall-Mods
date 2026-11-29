using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using CustomAvatars.Face;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppVertigo.ECS;
using Il2CppVertigo.Firebase;
using Il2CppVertigo.Networking;
using Il2CppVertigo.Snowbreed.Client;
using Il2CppVertigo.Snowbreed.Server;
using Interop = AtfAvatarProbe.Interop;

namespace CustomAvatars.Net
{
    /// <summary>
    /// The game side of the network sync: reads the session from the game once a second into the
    /// gate (NetSession.Gate), runs the carrier, sends the worn avatar's announce and the face, and
    /// tells Bodies which avatar each peer's body wears. All decisions about sending are in
    /// NetGate; everything here only reads the game, apart from the carrier's subscriptions and
    /// sends. Names and ids are logged only as short hashes.
    /// </summary>
    public static class NetSync
    {
        public enum Choice { NotPeer, Vanilla, Wear }

        private static NetSession _s;
        private static readonly GameCarrier Carrier = new GameCarrier();
        private static float _nextSecond, _nextFace, _next10 = 10f, _last10At;
        private static NetCounters _last10 = new NetCounters();
        private static bool _wasConnected, _netWas = true, _started, _dead;
        private static string _announceKey;
        private static int _facePrune;
        private static float _drainNow;
        private static Action<int, byte[]> _deliver;
        private static Action<byte[]> _echoAtServer;
        private static Action<string> _dropLog;
        private static float _connectedSince = -1f;
        private static bool _serverWaitLogged;
        private static HubServerResolverGameSystem _hub;
        private static string _readLine = "not read yet";
        private static int _aiHosts, _hostsSeen;
        private static readonly Dictionary<int, int> BodyHost = new Dictionary<int, int>();
        private static readonly Dictionary<int, bool> BodyIsAI = new Dictionary<int, bool>();
        private static readonly Dictionary<int, FaceDriver> Faces = new Dictionary<int, FaceDriver>();
        private static readonly HashSet<AvatarModel> FaceFailed = new HashSet<AvatarModel>();
        private static readonly HashSet<string> CrossChecked = new HashSet<string>();
        private static readonly List<string> History = new List<string>();
        private static int _faceBytesWindow, _facePacketsWindow;
        private static float _faceBytesSince;

        public static NetSession Session => _s;

        private static void Note(string line)
        {
            if (History.Count >= 30) History.RemoveAt(0);
            History.Add($"{DateTime.Now:HH:mm:ss} {line}");
        }

        private static void Start()
        {
            _started = true;
            var rearm = Settings.Current.NetRearm;
            NetGuard.CheckAtStartup(rearm);
            if (rearm) { try { Settings.Write("net_rearm", "off"); } catch { } }
            var bytes = new byte[4];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var nonce = BitConverter.ToUInt32(bytes, 0) | 1u;
            _s = new NetSession(nonce, () => { var b = new byte[4]; using var r = RandomNumberGenerator.Create(); r.GetBytes(b); return BitConverter.ToUInt32(b, 0); })
            {
                Carrier = Carrier,
                ModVersion = Core.Version,
                Log = l => ModLog.Line($"- {ModLog.Stamp} Net sync: {l}"),
                Headline = l => { Note(l); ModLog.Headline($"{ModLog.Stamp} {l}"); },
                FileForHash = AvatarIndex.FileFor,
                AnnounceChanged = _ => { },
                ExtensionReceived = DeliverExtension,
                ReflectAllowed = () => Carrier.ServerClientCount() - 1 <= _aiHosts,
            };
            ModLog.Section($"{ModLog.Stamp} Net sync {Core.Version} (protocol {NetProtocol.Version}, message type {GameCarrier.MessageType})");
            ModLog.Line("Lines starting `Net sync` give every gate change with its reason, each handshake step per player (short hashes only), the self-test, announces sent and received, and every 10 s the packets and bytes by type next to the game's own Photon traffic. Nothing is sent in the hub; only the hello reaches a player without the mod. README \"Networking\".");
        }

        // ------------------------------------------------------------------ per frame

        public static void Tick(float now)
        {
            if (_dead) return;
            try
            {
                if (!_started) Start();
                if (NetGuard.Tripped != null) return;   // the previous run died in a network step: nothing runs this time
                var s = Settings.Current;
                AvatarIndex.Tick(now);

                if (s.Net != _netWas)
                {
                    if (!s.Net) { _s.Goodbye(2, now, "net switched off"); Note("net switched off"); }
                    else { _s.Resume(); _s.Reset("net switched on"); Note("net switched on"); }
                    _netWas = s.Net;
                }

                // net = off: nothing is read from the game and nothing is sent; the bodies and hands
                // of other players are forgotten (0.9.1 still read the session once a second).
                if (!s.Net)
                {
                    if (PeerBodies.Count > 0 || BodyHost.Count > 0) { PeerBodies.Clear(); PeerHands.Clear(); BodyHost.Clear(); BodyIsAI.Clear(); }
                    _s.Gate.NetOn = false;
                    return;
                }

                if (now >= _nextSecond)
                {
                    _nextSecond = now + 1f;
                    var rg = Perf.SubBegin();
                    ReadGame(now);
                    Perf.SubEnd(Perf.Sub.NetRead, rg);
                    Announce(now);
                }

                // The hub state is read again every tenth frame while connected, so a stale
                // once-a-second reading cannot let a packet out in the hub.
                // Only while connected to a game server: in the hub the gate is closed anyway.
                try { if (_hub != null && _s.Gate.GameConnected && Clock.Frame % 10 == 0) _s.Gate.HubState = _hub.HubConnectionState.ToString(); }
                catch { _s.Gate.HubState = "unreadable"; _hub = null; }

                // The three callbacks are made once (lambdas capturing `now` were three new delegates a frame).
                _drainNow = now;
                _deliver ??= (from, bytes) => _s.OnPacket(from, bytes, _drainNow);
                _echoAtServer ??= bytes => _s.OnEchoAtServer(bytes, _drainNow);
                _dropLog ??= why => _s.Log($"drop: {why}");
                Carrier.Drain(_deliver, _echoAtServer, _dropLog);
                _s.Tick(now);

                if (now >= _nextFace)
                {
                    _nextFace = now + 1f / Math.Max(1, Math.Min(20, s.NetFaceHz));
                    SendFace(now, s);
                }

                if (now >= _next10)
                {
                    var span = _last10At > 0 ? now - _last10At : 10f;
                    _next10 = now + 10f;
                    var c = _s.Counters.Copy();
                    ModLog.Line($"- {ModLog.Stamp} Net sync (every 10 s): gate {_s.GateLine}; {c.Since(_last10, span)}; carrier {Carrier.State}{(Carrier.Overflow > 0 ? $", {Carrier.Overflow} packets refused at the subscriber" : "")}; game: {NetWatch.LastCounters.TrimStart(';', ' ')}");
                    _last10 = c;
                    _last10At = now;
                }
            }
            catch (Exception e)
            {
                ModLog.Fail("Net sync", e);
                try { _s?.Stop($"the mod's own network code threw {e.GetType().Name}: {e.Message}"); } catch { }
            }
        }

        private static string _faceWhy = "";
        public static string FaceLine { get; private set; } = "not checked yet";

        /// <summary>
        /// The local face stream. The conditions are in FaceSend.Why (Net/NetCore.cs): face on,
        /// the socket open, face data arriving, a face driver on your avatar (mirror or first
        /// person) with at least one of its parameters present, and the gate open. Nothing else is
        /// required: no peer body, no first-person head. The reason is logged once per change.
        /// </summary>
        private static void SendFace(float now, ModSettings s)
        {
            var state = FaceTracking.LocalState;
            var read = FaceTracking.LocalRead;
            var age = state?.SecondsSinceLastMessage ?? -1;
            List<KeyValuePair<string, float>> values = null;
            if (state != null && read != null && age >= 0 && age <= s.Face.StaleSeconds) values = FaceCodec.Collect(state, read);
            var gateOpen = NetGate.Allows(_s.Gate, NetProtocol.Type.Face, _s.Hs.IsComplete, out var gateWhy);
            var why = FaceSend.Why(s.Face.On, state != null, read != null, read?.Count ?? 0, age, s.Face.StaleSeconds, FaceTracking.LocalDatagrams, state?.Count ?? 0, values?.Count ?? 0, gateOpen, gateWhy);
            var line = why == null ? $"sent at {Math.Min(20, Math.Max(1, s.NetFaceHz))} Hz ({values.Count} values)" : $"not sent: {why}";
            var key = why ?? "sent";
            if (key != _faceWhy)
            {
                _faceWhy = key;
                _s.Log($"face stream {line}");
            }
            FaceLine = line;
            if (why != null) return;
            var n = _s.SendFace(values, now);
            if (n > 0) { _faceBytesWindow += n; _facePacketsWindow++; }
            if (now - _faceBytesSince >= 10f)
            {
                if (_facePacketsWindow > 0) _s.Log($"face: {_facePacketsWindow} packets, {_faceBytesWindow / (now - _faceBytesSince):0} bytes/s before the game's own framing (base64 and message header add about 40 %)");
                _faceBytesWindow = 0; _facePacketsWindow = 0; _faceBytesSince = now;
            }
        }

        /// <summary>The worn avatar's announce, queued again whenever the file or targets change.</summary>
        private static void Announce(float now)
        {
            var assets = AvatarSource.Assets;
            var sha = AvatarSource.Sha256;
            // F3 off (enabled = off) announces "no avatar", so other players see your normal body.
            var wearing = Settings.Current.Enabled && assets != null && sha != null;
            var key = wearing ? sha : "none";
            if (key == _announceKey) return;
            if (_announceKey == null && !wearing) { _announceKey = key; return; }   // nothing worn yet; nothing to take back
            _announceKey = key;
            if (!wearing) { _s.SetAvatar("", null, 0f, 0f, true, now); return; }
            var rig = assets.Manifest?.rig;
            _s.SetAvatar(AvatarLibrary.WornName ?? assets.Name, HexBytes(sha), rig?.headHeight ?? 0f, rig?.suggestedScale ?? 0f, false, now);
        }

        private static byte[] HexBytes(string hex)
        {
            var b = new byte[32];
            for (var i = 0; i < 32 && 2 * i + 1 < hex.Length; i++) b[i] = Convert.ToByte(hex.Substring(2 * i, 2), 16);
            return b;
        }

        // ------------------------------------------------------------------ reading the game

        private static void ReadGame(float now)
        {
            var g = _s.Gate;
            var s = Settings.Current;
            g.NetOn = s.Net;
            g.OtherPlayers.Clear();
            g.Strangers = 0;
            g.GameConnected = false;
            g.LocalServer = false;
            g.HubDirect = false;
            g.HubGameActive = false;
            g.HubState = "unread";
            g.PartySize = 0;
            var line = new StringBuilder();

            ClientGame game = null;
            try { if (ClientGame.Exists) game = ClientGame.Instance; } catch { }
            if (game == null)
            {
                Carrier.Attach(null, null);
                if (_wasConnected) _s.OnDisconnect(now, "the game instance went away");
                _wasConnected = false;
                Finish(now, "no ClientGame; ");
                return;
            }

            ClientNetwork net = null;
            Client client = null;
            try { net = NetWatch.Find<ClientNetwork>(game); client = net?.Client; } catch { }

            // The hub: fail closed when it cannot be read.
            _hub = null;
            try
            {
                var hub = NetWatch.Find<HubServerResolverGameSystem>(game);
                g.HubState = hub != null ? hub.HubConnectionState.ToString() : "not found";
                _hub = hub;
            }
            catch (Exception e) { g.HubState = $"unreadable ({e.GetType().Name})"; }
            try
            {
                var set = net?.clientConnectionHelper?.succeededConnectionTypes;
                if (set != null) { var en = set.GetEnumerator(); while (en.MoveNext()) if (en.Current.ToString() == "HubDirect") g.HubDirect = true; }
            }
            catch { g.HubDirect = true; }
            try { g.HubGameActive = Il2CppVertigo.Snowbreed.Hub.HubGame.IsActive; } catch { g.HubGameActive = true; }

            // In the hub (or when the hub state cannot be read) the gate is closed whatever else
            // is true, so nothing more is read: no hosts, no pawns, no party, no subscription.
            var inHub = g.HubState != "None" || g.HubDirect || g.HubGameActive;
            if (inHub)
            {
                Carrier.Attach(null, null);
                if (_wasConnected) _s.OnDisconnect(now, "the mission connection gave way to the hub");
                _wasConnected = false;
                Finish(now, "in the hub, nothing else read; ");
                return;
            }

            try { g.GameConnected = net != null && net.IsConnected && client != null && client.ServerHost != null; } catch { }

            // This PC's server, when it leads.
            Server server = null;
            if (!NetGuard.Enter("leader server")) return;
            try
            {
                if (ServerGame.Exists)
                {
                    g.LocalServer = true;
                    server = NetWatch.Find<ServerNetwork>(ServerGame.Instance)?.Server;
                }
            }
            catch { }
            finally { NetGuard.Leave("leader server"); }

            // The server subscription waits until this PC's own client has been connected to the
            // server for 3 s, so nothing the mod does touches the server while its connectors
            // (and the AI companions' connections) are still being set up.
            if (!g.GameConnected) _connectedSince = -1f;
            else if (_connectedSince < 0f) _connectedSince = now;
            var serverReady = server != null && _connectedSince >= 0f && now - _connectedSince >= 3f;
            if (server != null && !serverReady && !Carrier.ServerSubscribed && !_serverWaitLogged) { _serverWaitLogged = true; _s.Log("carrier: the server subscription waits until this PC's client has been connected for 3 s"); }
            var change = Carrier.Attach(g.GameConnected ? client : null, serverReady ? server : null);
            if (change != null) { _s.Log($"carrier: {change}"); if (change.StartsWith("subscribed on the game client")) _s.Reset("a new game connection"); }

            g.CarrierReady = Carrier.Attached;
            g.CarrierWhy = Carrier.State;
            _s.SelfTest = Settings.Current.NetSelfTest && Carrier.ServerSubscribed;
            if (_wasConnected && !g.GameConnected) _s.OnDisconnect(now, "the game connection closed");
            _wasConnected = g.GameConnected;
            if (!g.GameConnected) { Finish(now, line.ToString()); return; }

            FirebaseUserToNetworkMappingSystem mapping = null;
            Il2CppVertigo.Snowbreed.PlayerNetworking players = null;
            try { mapping = NetWatch.Find<FirebaseUserToNetworkMappingSystem>(game); } catch { }
            SnowbreedPlayerGameSystem playerSystem = null;
            try { playerSystem = NetWatch.Find<SnowbreedPlayerGameSystem>(game); players = playerSystem?.PlayerNetworking; } catch { }
            HostByBodyPtr.Clear();
            AiBodyPtrs.Clear();
            PeerBodies.Clear();
            PeerHands.Clear();
            _localBodyPtr = 0;
            try { var lp = playerSystem?.LocalPawn?.TryCast<ClientPlayerEntity>(); var lb = lp?.SnowbreedPlayerBodyIKModule?.PlayerBodyBehaviour; if (lb != null) _localBodyPtr = (long)lb.Pointer; } catch { }

            // The party, as the set of host ids its members have in this session. No Firebase
            // `User` struct is read anywhere (0.7.0 crashed reading one): the member ids are the
            // string keys of Party.Users, and each goes through
            // FirebaseUserToNetworkMappingSystem.TryGetHostForFirebaseUserId, whose out parameter
            // is a reference (Host), which the interop code receives correctly.
            var partyHosts = new HashSet<int>();
            if (!NetGuard.Enter("party hosts")) return;
            try
            {
                var party = NetWatch.Find<PartyGameSystem>(game);
                var users = party?.Party?.Users;
                if (users != null)
                {
                    g.PartySize = users.Count;
                    var keys = users.Keys;
                    var en = keys?.GetEnumerator();
                    var n = 0;
                    while (en != null && en.MoveNext() && n++ < 16)
                    {
                        var id = en.Current;
                        if (string.IsNullOrEmpty(id) || mapping == null) continue;
                        if (mapping.TryGetHostForFirebaseUserId(id, out var host) && host != null) partyHosts.Add(host.HostId);
                    }
                }
            }
            catch (Exception e) { line.Append($"party unreadable ({e.GetType().Name}); "); }
            finally { NetGuard.Leave("party hosts"); }

            // Every remote host the client knows, minus the server and AI clients.
            _aiHosts = 0;
            _hostsSeen = 0;
            if (!NetGuard.Enter("session hosts")) return;
            try
            {
                var hosts = client.ConnectedHosts;
                var serverId = Carrier.ServerHostId;
                var selfId = Carrier.ClientHostId;
                for (var i = 0; hosts != null && i < hosts.Count && i < 64; i++)
                {
                    var h = hosts[i];
                    if (h == null) continue;
                    int id;
                    try { id = h.HostId; } catch { continue; }
                    if (id == serverId || id == selfId) continue;
                    try { if (h.IsServer) continue; } catch { }
                    _hostsSeen++;
                    var ai = false;
                    ClientPlayerEntity pawn = null;
                    // Out parameter of a reference type (Entity), and a bool property: both sound in the interop code.
                    try { if (players != null && players.TryGetPawnForHost(h, out var e) && e != null) pawn = e.TryCast<ClientPlayerEntity>(); } catch { }
                    try { if (pawn != null) ai = pawn.SnowbreedIdentityModule != null && pawn.SnowbreedIdentityModule.IsAI; } catch { }
                    long bodyPtr = 0;
                    Il2CppVertigo.Snowbreed.PlayerBodyBehaviour bodyObj = null;
                    try { bodyObj = pawn?.SnowbreedPlayerBodyIKModule?.PlayerBodyBehaviour; if (bodyObj != null) bodyPtr = (long)bodyObj.Pointer; } catch { }
                    if (!ai && bodyObj != null)
                    {
                        PeerBodies[id] = bodyObj;
                        try
                        {
                            var refs = pawn.BodyReferencesModule;
                            if (refs != null) PeerHands[id] = (refs.LeftHandBehaviour, refs.RightHandBehaviour);
                        }
                        catch { }
                    }
                    if (ai) { _aiHosts++; if (bodyPtr != 0) AiBodyPtrs.Add(bodyPtr); continue; }
                    if (bodyPtr != 0) HostByBodyPtr[bodyPtr] = id;
                    else if (!_noPawnBodyLogged.Contains(id)) { _noPawnBodyLogged.Add(id); _s.Log($"body to host: player {_s.Short(id)} has {(pawn == null ? "no pawn yet (PlayerNetworking.TryGetPawnForHost)" : "a pawn whose SnowbreedPlayerBodyIKModule names no body")}"); }
                    g.OtherPlayers.Add(id);
                    if (!partyHosts.Contains(id)) g.Strangers++;
                }
            }
            catch (Exception e) { line.Append($"hosts unreadable ({e.GetType().Name}); "); g.Strangers++; }
            finally { NetGuard.Leave("session hosts"); }
            Finish(now, line.ToString(), true);
        }

        private static void Finish(float now, string extra, bool mission = false)
        {
            if (mission) MapBodies();
            else { BodyHost.Clear(); BodyIsAI.Clear(); _localBodyId = int.MinValue; PeerBodies.Clear(); PeerHands.Clear(); }
            var g = _s.Gate;
            var line = $"hub {g.HubState}{(g.HubDirect ? " (HubDirect)" : "")}{(g.HubGameActive ? " (self-hosted hub)" : "")}, game connected {g.GameConnected}, leader server here {g.LocalServer}, party {g.PartySize}, " +
                       $"{g.OtherPlayers.Count} other players ({g.Strangers} not in the party), {_aiHosts} AI clients, {extra}carrier {Carrier.State}";
            if (line != _readLine) { _readLine = line; _s.Log($"session: {line}"); }
        }

        private static readonly Dictionary<long, int> HostByBodyPtr = new Dictionary<long, int>();
        /// <summary>The body and hands of each other player in the session, from the host side, refreshed once a second in a mission.</summary>
        public static readonly Dictionary<int, Il2CppVertigo.Snowbreed.PlayerBodyBehaviour> PeerBodies = new Dictionary<int, Il2CppVertigo.Snowbreed.PlayerBodyBehaviour>();
        public static readonly Dictionary<int, (Il2CppVertigo.Snowbreed.HandBehaviour left, Il2CppVertigo.Snowbreed.HandBehaviour right)> PeerHands = new Dictionary<int, (Il2CppVertigo.Snowbreed.HandBehaviour, Il2CppVertigo.Snowbreed.HandBehaviour)>();

        /// <summary>The players whose body should be tracked: completed the handshake and announced an avatar that is here.</summary>
        public static string Short(int host) => _s?.Short(host) ?? "-";

        public static bool WantsBody(int host)
        {
            if (_s == null || !_s.Hs.IsComplete(host) || !_s.Peers.TryGetValue(host, out var p) || p.Announce == null || p.Announce.None) return false;
            return AvatarIndex.FileFor(p.Announce.Sha256) != null;
        }
        private static readonly HashSet<long> AiBodyPtrs = new HashSet<long>();
        private static readonly HashSet<int> _noPawnBodyLogged = new HashSet<int>();
        private static readonly Dictionary<int, string> MapReason = new Dictionary<int, string>();
        private static long _localBodyPtr;
        private static int _localBodyId = int.MinValue;

        /// <summary>
        /// Each body's host, through Net/NetCore.cs BodyMap: first from the host side (the host's
        /// pawn names its body), then from the body's own module (the 0.7.2 route), then by
        /// elimination. Every decision is logged once per change.
        /// </summary>
        private static void MapBodies()
        {
            BodyHost.Clear();
            BodyIsAI.Clear();
            var list = new List<BodyMap.Body>();
            if (!NetGuard.Enter("body to host")) return;
            try
            {
                foreach (var t in Bodies.List)
                {
                    if (!Interop.Alive(t.Body)) continue;
                    var b = new BodyMap.Body { Id = t.Id, Ptr = (long)t.Body.Pointer, Usable = t.Active && t.Initialized && t != Bodies.Local };
                    try
                    {
                        var pawn = t.Body.NativeEntityPositionModule?.Entity?.TryCast<ClientPlayerEntity>();
                        var host = pawn?.FirebaseUserModule?.Host;
                        if (host != null) b.ModuleHost = host.HostId;
                    }
                    catch { }
                    list.Add(b);
                }
            }
            finally { NetGuard.Leave("body to host"); }
            var r = BodyMap.Map(list, HostByBodyPtr, AiBodyPtrs, _localBodyPtr, _s.Gate.OtherPlayers);
            foreach (var kv in r.HostByBody) BodyHost[kv.Key] = kv.Value;
            foreach (var id in r.AiBodies) BodyIsAI[id] = true;
            _localBodyId = r.LocalBody;
            foreach (var kv in r.Reason)
            {
                if (MapReason.TryGetValue(kv.Key, out var old) && old == kv.Value) continue;
                MapReason[kv.Key] = kv.Value;
                _s.Log($"body to host: player {_s.Short(kv.Key)}: {kv.Value}");
            }

        }

        /// <summary>For the local-body decision: a body that belongs to another player or an AI companion (known only in a mission).</summary>
        public static bool IsKnownRemote(TrackedBody t) => t != null && (BodyHost.ContainsKey(t.Id) || BodyIsAI.ContainsKey(t.Id));

        /// <summary>The body of the local pawn, when the game says which one it is (in a mission).</summary>
        public static int KnownLocalBodyId => _localBodyId;

        // ------------------------------------------------------------------ for Bodies

        private static PeerState PeerFor(TrackedBody t)
        {
            if (_s == null || t == null) return null;
            return BodyHost.TryGetValue(t.Id, out var h) && _s.Peers.TryGetValue(h, out var p) ? p : null;
        }

        /// <summary>
        /// What a body wears because of the network: nothing to do with it (not a peer, or no
        /// announce yet), vanilla (the peer wears nothing, or its file is not here), or the file
        /// whose sha256 the peer announced. A peer's announce always wins over `others`.
        /// </summary>
        public static Choice For(TrackedBody t, out string file, out string why)
        {
            file = null;
            why = "";
            var p = PeerFor(t);
            var a = p?.Announce;
            if (a == null) return Choice.NotPeer;
            if (a.None) { why = "the player announced no avatar"; return Choice.Vanilla; }
            file = AvatarIndex.FileFor(a.Sha256);
            if (file == null) { why = $"the player's avatar `{a.Name}` (sha256 {NetProtocol.Hex(a.Sha256, 4)}..) is not in your Avatars folder"; return Choice.Vanilla; }
            CrossCheck(file, a);
            return Choice.Wear;
        }

        private static void CrossCheck(string file, NetProtocol.Announce a)
        {
            var key = file + "/" + NetProtocol.Hex(a.Sha256, 4);
            if (!CrossChecked.Add(key)) return;
            var assets = AvatarLibrary.Get(file, out _);
            var rig = assets?.Manifest?.rig;
            if (assets == null) { CrossChecked.Remove(key); return; }
            if (rig == null) { _s.Log($"`{file}`: no manifest here; the sender's head {a.HeadHeight:0.00} m, scale {a.SuggestedScale:0.###}"); return; }
            var same = Math.Abs(rig.headHeight - a.HeadHeight) < 0.005f && Math.Abs(rig.suggestedScale - a.SuggestedScale) < 0.001f;
            _s.Log($"`{file}`: manifest {(same ? "matches the sender's" : $"DIFFERS from the sender's (here head {rig.headHeight:0.00} m, scale {rig.suggestedScale:0.###}; theirs {a.HeadHeight:0.00} m, {a.SuggestedScale:0.###}); copy the sender's manifest beside the file")}");
        }

        // ------------------------------------------------------------------ faces on peers

        /// <summary>From OnLateUpdate after the bodies are posed: the received face on each peer's avatar.</summary>
        public static void DriveFaces()
        {
            if (_s == null || _dead) return;
            var f = Settings.Current.Face;
            var dt = Clock.Dt;
            foreach (var t in Bodies.List)
            {
                if (t == Bodies.Local) continue;
                try
                {
                    var p = PeerFor(t);
                    var inst = t.Avatar;
                    var model = inst?.Model;
                    if (p == null || inst == null || model == null || !model.Alive || !f.On) { Faces.Remove(t.Id); continue; }
                    if (!Faces.TryGetValue(t.Id, out var d) || !ReferenceEquals(d.Model, model))
                    {
                        if (FaceFailed.Contains(model)) continue;
                        try { d = FaceDriver.Build(model, $"peer {_s.Short(p.Host)}"); }
                        catch (Exception e) { FaceFailed.Add(model); ModLog.Fail("Net sync: building a peer's face driver", e); continue; }
                        Faces[t.Id] = d;
                        _s.Log($"face for {_s.Short(p.Host)} on body {t.Label}: {d.Summary}; {d.EyeLine}");
                    }
                    if (!inst.Shown) continue;
                    var age = p.Face.SecondsSinceLastMessage;
                    d.Apply(p.Face, f, dt, age >= 0 && age < f.StaleSeconds);
                }
                catch (Exception e) { ModLog.Fail("Net sync: a peer's face", e); Faces.Remove(t.Id); if (t.Avatar?.Model != null) FaceFailed.Add(t.Avatar.Model); }
            }
            if (Faces.Count > 0 && (_facePrune++ & 63) == 0)
                foreach (var id in Faces.Keys.ToList()) if (!Bodies.List.Any(b => b.Id == id)) Faces.Remove(id);
        }

        // ------------------------------------------------------------------ extension channel (0.9.1), for other mods

        /// <summary>
        /// (from host, channel, data): an extension packet from another player who completed the
        /// handshake, for this player or for everyone. Raised on the main thread from
        /// <see cref="Tick"/>. A handler that throws is logged and does not affect the sync.
        /// Channel 1 is StayPutVR's.
        /// </summary>
        public static event Action<int, byte, byte[]> ExtensionReceived;

        /// <summary>The <c>toHost</c> for every player.</summary>
        public const int ExtensionEveryone = NetSession.Everyone;

        private static void DeliverExtension(int from, byte channel, byte[] data)
        {
            var h = ExtensionReceived;
            if (h == null) return;
            foreach (Action<int, byte, byte[]> one in h.GetInvocationList())
            {
                try { one(from, channel, data); }
                catch (Exception e) { ModLog.Fail($"Net sync: an extension handler for channel {channel}", e); }
            }
        }

        /// <summary>
        /// Sends up to 64 bytes to one player who completed the handshake, or to every one
        /// (<see cref="ExtensionEveryone"/>), under every rule the sync has: nothing in the hub,
        /// only when every other player in the session completed the handshake, the hard limits,
        /// and at most 3 extension packets a second for all channels together. False when it was not
        /// sent. Main thread only.
        /// </summary>
        public static bool SendExtension(byte channel, int toHost, byte[] data)
        {
            if (_s == null || _dead || NetGuard.Tripped != null) return false;
            try { return _s.SendExtension(channel, toHost, data, Clock.Now, out _); }
            catch (Exception e) { ModLog.Fail("Net sync: SendExtension", e); return false; }
        }

        public static bool SendExtension(byte channel, int toHost, ReadOnlySpan<byte> data) => SendExtension(channel, toHost, data.ToArray());

        /// <summary>The same, with the reason when it was not sent.</summary>
        public static bool TrySendExtension(byte channel, int toHost, byte[] data, out string why)
        {
            why = "";
            if (_s == null || _dead) { why = "the network sync has not started"; return false; }
            if (NetGuard.Tripped != null) { why = "the network sync is off this run (crash guard)"; return false; }
            try { return _s.SendExtension(channel, toHost, data, Clock.Now, out why); }
            catch (Exception e) { why = $"{e.GetType().Name}: {e.Message}"; return false; }
        }

        /// <summary>Fills <paramref name="into"/> with the host ids of the other players who completed the handshake.</summary>
        public static void ExtensionPeers(List<int> into)
        {
            into.Clear();
            if (_s == null || _dead || NetGuard.Tripped != null) return;
            foreach (var h in _s.Gate.OtherPlayers) if (_s.Hs.IsComplete(h)) into.Add(h);
        }

        /// <summary>
        /// The head and hand bones of another player's game body, in world space, when the body is
        /// known (in a mission) and initialized. A hand that cannot be read is reported at the head.
        /// </summary>
        public static bool TryGetPeerPoints(int host, out UnityEngine.Vector3 head, out UnityEngine.Vector3 leftHand, out UnityEngine.Vector3 rightHand)
        {
            head = leftHand = rightHand = default;
            if (_s == null || _dead) return false;
            foreach (var kv in BodyHost)
            {
                if (kv.Value != host) continue;
                TrackedBody t = null;
                foreach (var b in Bodies.List) if (b.Id == kv.Key) { t = b; break; }
                if (t == null || !t.Initialized || t.HeadIndex < 0 || !Interop.Alive(t.Body)) return false;
                try
                {
                    t.Body.GetBonePosition(t.HeadIndex, out head, out _);
                    leftHand = rightHand = head;
                    if (t.LeftHandIndex >= 0) t.Body.GetBonePosition(t.LeftHandIndex, out leftHand, out _);
                    if (t.RightHandIndex >= 0) t.Body.GetBonePosition(t.RightHandIndex, out rightHand, out _);
                    return true;
                }
                catch { return false; }
            }
            return false;
        }

        /// <summary>
        /// The other player (completed the handshake) whose head or hand bone is nearest to
        /// <paramref name="point"/>, or <see cref="ExtensionEveryone"/> when there is none.
        /// </summary>
        public static int NearestPeerTo(UnityEngine.Vector3 point, out float distance)
        {
            distance = float.PositiveInfinity;
            var best = ExtensionEveryone;
            if (_s == null || _dead) return best;
            foreach (var h in _s.Gate.OtherPlayers)
            {
                if (!_s.Hs.IsComplete(h) || !TryGetPeerPoints(h, out var hd, out var l, out var r)) continue;
                var d = Math.Min((hd - point).magnitude, Math.Min((l - point).magnitude, (r - point).magnitude));
                if (d < distance) { distance = d; best = h; }
            }
            return best;
        }

        /// <summary>For the status page: the extension packets so far.</summary>
        public static string ExtensionLine => _s == null ? "not started" : $"{_s.ExtensionsSent} sent, {_s.ExtensionsRefused} refused, {_s.ExtensionsReceived} received for this PC; {(ExtensionReceived == null ? "no mod listens" : $"{ExtensionReceived.GetInvocationList().Length} listener(s)")}";

        // ------------------------------------------------------------------ lifecycle

        public static void OnScene(string scene)
        {
            if (_s == null || NetGuard.Tripped != null) return;
            try
            {
                var now = Clock.Now;
                ReadGame(now);   // fresh, so a goodbye never goes out in the hub on a stale reading
                _s.Goodbye(1, now, $"scene `{scene}`");
                _s.Reset($"scene `{scene}`");
                Faces.Clear();
            }
            catch (Exception e) { ModLog.Fail("Net sync: the scene change", e); }
        }

        public static void Shutdown(string why)
        {
            if (_s == null || NetGuard.Tripped != null) { _dead = true; return; }
            try { _s.Goodbye(3, Clock.Now, why); } catch { }
            try { Carrier.Shutdown(); } catch { }
            _dead = true;
        }

        // ------------------------------------------------------------------ overlay and status

        private static int PeersWithMod => _s == null ? 0 : _s.Gate.OtherPlayers.Count(_s.Hs.IsComplete);
        private static int PeersMissing => _s == null ? 0 : _s.Peers.Values.Count(p => p.Announce != null && !p.Announce.None && AvatarIndex.FileFor(p.Announce.Sha256) == null);

        private static string Rates()
        {
            var c = _s.Counters;
            var span = Math.Max(1f, Clock.Now - _last10At);
            if (_last10At <= 0) return $"{c.TotalPacketsOut} out, {c.TotalPacketsIn} in";
            return $"{(c.TotalPacketsOut - _last10.TotalPacketsOut) / span:0.0}/s out, {(c.TotalPacketsIn - _last10.TotalPacketsIn) / span:0.0}/s in";
        }

        public static string OverlayLine
        {
            get
            {
                if (_s == null) return "Net: not started";
                if (NetGuard.Tripped != null) return $"Net: OFF this run, the last run crashed in `{NetGuard.Tripped}`; delete {NetGuard.FileName} or set net_rearm = on, then restart";
                if (!Settings.Current.Net) return "Net: off (net = off in settings.txt)";
                var state = _s.Gate.Stopped ? "STOPPED" : _s.GateLine.StartsWith("open") ? "open" : _s.GateLine.StartsWith("handshake") ? "handshake only" : "closed";
                return $"Net: {state}, self-test {(_s.CarrierUsable == null ? "-" : _s.CarrierUsable.Value ? "ok" : "failed")}; players {_s.Gate.OtherPlayers.Count}, with the mod {PeersWithMod}, file missing {PeersMissing}; {Rates()}";
            }
        }

        /// <summary>For the panel: one short line per other player who completed the handshake.</summary>
        public static List<string> PeerLines()
        {
            var lines = new List<string>();
            if (_s == null || NetGuard.Tripped != null || !Settings.Current.Net) return lines;
            foreach (var h in _s.Gate.OtherPlayers)
            {
                if (!_s.Hs.IsComplete(h)) continue;
                _s.Peers.TryGetValue(h, out var p);
                var a = p?.Announce;
                string what;
                if (a == null) what = "has the mod, no avatar announced yet";
                else if (a.None) what = "avatar off";
                else
                {
                    var file = AvatarIndex.FileFor(a.Sha256);
                    what = file == null ? $"file missing: {Cut(a.Name, 40)}" : Cut(file, 40) + (BodyHost.ContainsValue(h) ? "" : " (body not found yet)");
                }
                lines.Add($"Player {_s.Short(h)}: {what}");
            }
            return lines;
        }

        private static string Cut(string t, int n) => t == null ? "" : t.Length <= n ? t : t.Substring(0, n) + "...";

        /// <summary>For the panel: a warning only when networking needs the user, else null.</summary>
        public static string Warning
        {
            get
            {
                if (NetGuard.Tripped != null) return $"Networking is off this run (the last run crashed in it). Delete {NetGuard.FileName} to try again.";
                if (_s != null && _s.Gate.Stopped && Settings.Current.Net) return Cut($"Networking stopped for this session: {_s.Gate.StopReason}", 80);
                return null;
            }
        }

        public static string Describe()
        {
            var sb = new StringBuilder();
            if (_s == null) { sb.AppendLine("- not started"); return sb.ToString(); }
            var g = _s.Gate;
            if (NetGuard.Tripped != null) sb.AppendLine($"- **OFF for this run: the previous run of the game ended inside the network step `{NetGuard.Tripped}`.** Delete `{NetGuard.FilePath}` or set `net_rearm = on` in settings.txt, then restart.");
            sb.AppendLine($"- **gate: {_s.GateLine}**");
            sb.AppendLine($"- crash guard: {NetGuard.Line}");
            sb.AppendLine($"- setting net = {(Settings.Current.Net ? "on" : "off")}; carrier `game` (message type {GameCarrier.MessageType}): {Carrier.State}; self-test: {_s.SelfTestLine}");
            sb.AppendLine($"- session: {_readLine}");
            sb.AppendLine($"- players: {g.OtherPlayers.Count} others, {PeersWithMod} completed the handshake, {PeersMissing} announced a file this PC lacks; hellos sent {_s.Hs.HellosSent} of at most {Handshake.Budget}");
            foreach (var h in g.OtherPlayers)
            {
                _s.Hs.Peers.TryGetValue(h, out var hp);
                _s.Peers.TryGetValue(h, out var p);
                var a = p?.Announce;
                var file = a != null && !a.None ? AvatarIndex.FileFor(a.Sha256) : null;
                var body = BodyHost.FirstOrDefault(kv => kv.Value == h);
                sb.AppendLine($"  - {_s.Short(h)}: {(hp == null ? "no hello yet" : hp.Complete ? $"mod {hp.ModVersion}, handshake complete" : $"mod {hp.ModVersion}, has {(hp.HeardUs ? "" : "not ")}heard us")}; " +
                              $"avatar {(a == null ? "not announced" : a.None ? "none" : file != null ? $"`{file}` (found)" : $"`{a.Name}` MISSING ({NetProtocol.Hex(a.Sha256, 4)}..)")}; " +
                              $"face {(p == null || p.Face.SecondsSinceLastMessage < 0 ? "none" : $"{p.Face.SecondsSinceLastMessage:0.0} s ago")}; body {(body.Value == h && BodyHost.ContainsKey(body.Key) ? Bodies.List.FirstOrDefault(b => b.Id == body.Key)?.Label ?? "-" : "not found")} ({(MapReason.TryGetValue(h, out var mr) ? mr : "not mapped yet")})");
            }
            sb.AppendLine($"- our announce: {NetSession.Describe(_s.Ann.Current)}; avatar index: {AvatarIndex.Line}");
            sb.AppendLine($"- our face stream: {FaceLine}");
            sb.AppendLine($"- extension packets (other mods): {ExtensionLine}");
            var c = _s.Counters;
            sb.AppendLine($"- traffic since start: {c.TotalPacketsOut} packets out ({c.TotalBytesOut:N0} B), {c.TotalPacketsIn} in ({c.TotalBytesIn:N0} B), {c.Dropped} dropped; now {Rates()}");
            if (_s.Drops.Count > 0) sb.AppendLine($"- last drops: {string.Join("; ", _s.Drops.Skip(Math.Max(0, _s.Drops.Count - 5)))}");
            foreach (var h in History.Skip(Math.Max(0, History.Count - 8))) sb.AppendLine($"  - {h}");
            return sb.ToString();
        }
    }
}
