using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using CustomAvatars.Face;

namespace CustomAvatars.Net
{
    /// <summary>Something that puts the mod's packets on the wire. The game carrier in the mod, a fake one in src/NetTest.</summary>
    public interface ICarrier
    {
        string Name { get; }
        /// <summary>Sends one packet to every other player in the session. May throw; the session stops on the first exception.</summary>
        void Send(byte[] packet);
    }

    /// <summary>
    /// A carrier that can also send from this PC's own server (the leader's in-process server),
    /// used only to send the self-test echo back to this PC's client.
    /// </summary>
    public interface IReflectingCarrier
    {
        void SendFromServer(byte[] packet);
    }

    /// <summary>What a peer told us, and its face.</summary>
    public sealed class PeerState
    {
        public int Host;
        public NetProtocol.Announce Announce;
        public float AnnouncedAt;
        public readonly FaceState Face = new FaceState();
        public readonly FaceCodec.Decoder Decoder = new FaceCodec.Decoder();
        public int PacketsIn;
        public float LastPacket = -1f;
    }

    /// <summary>Packets and bytes per message type, out and in.</summary>
    public sealed class NetCounters
    {
        /// <summary>Indexed by the type's value, which is below 32 (Extension is 24).</summary>
        public const int Slots = 32;
        public readonly long[] PacketsOut = new long[Slots], BytesOut = new long[Slots], PacketsIn = new long[Slots], BytesIn = new long[Slots];
        public long Dropped;
        public void Out(NetProtocol.Type t, int bytes) { PacketsOut[(int)t]++; BytesOut[(int)t] += bytes; }
        public void In(NetProtocol.Type t, int bytes) { PacketsIn[(int)t]++; BytesIn[(int)t] += bytes; }
        public long TotalPacketsOut => PacketsOut.Sum();
        public long TotalPacketsIn => PacketsIn.Sum();
        public long TotalBytesOut => BytesOut.Sum();
        public long TotalBytesIn => BytesIn.Sum();

        public NetCounters Copy()
        {
            var c = new NetCounters { Dropped = Dropped };
            Array.Copy(PacketsOut, c.PacketsOut, Slots); Array.Copy(BytesOut, c.BytesOut, Slots);
            Array.Copy(PacketsIn, c.PacketsIn, Slots); Array.Copy(BytesIn, c.BytesIn, Slots);
            return c;
        }

        /// <summary>"Face 150 packets/3,300 bytes out, ..." for the types that moved since <paramref name="before"/>.</summary>
        public string Since(NetCounters before, float seconds)
        {
            var sb = new StringBuilder();
            foreach (NetProtocol.Type t in Enum.GetValues(typeof(NetProtocol.Type)))
            {
                var i = (int)t;
                long po = PacketsOut[i] - before.PacketsOut[i], bo = BytesOut[i] - before.BytesOut[i];
                long pi = PacketsIn[i] - before.PacketsIn[i], bi = BytesIn[i] - before.BytesIn[i];
                if (po == 0 && pi == 0) continue;
                if (sb.Length > 0) sb.Append("; ");
                sb.Append($"{t} {po} out ({bo:N0} B), {pi} in ({bi:N0} B)");
            }
            var d = Dropped - before.Dropped;
            var po2 = TotalPacketsOut - before.TotalPacketsOut;
            var pi2 = TotalPacketsIn - before.TotalPacketsIn;
            var bo2 = TotalBytesOut - before.TotalBytesOut;
            var bi2 = TotalBytesIn - before.TotalBytesIn;
            var s = Math.Max(0.001f, seconds);
            return $"{po2} packets out ({bo2 / s:0} B/s), {pi2} in ({bi2 / s:0} B/s), {d} dropped" + (sb.Length > 0 ? $": {sb}" : "");
        }
    }

    /// <summary>
    /// The mod's side of a network session, without Unity or the game, so src/NetTest drives it
    /// with a fake carrier and simulated peers. NetSync fills <see cref="Gate"/> from the game
    /// once a second, calls <see cref="Tick"/> every frame and <see cref="OnPacket"/> for every
    /// packet the carrier receives.
    ///
    /// Every send goes through <see cref="Send"/>: the gate, then the hard limits, then the
    /// carrier. The first limit breach, carrier exception or disconnect soon after a send stops
    /// sending for the session, with one headline.
    /// </summary>
    public sealed class NetSession
    {
        /// <summary>The host id used for packets fed back by net_loopback.</summary>
        public const int LoopbackHost = int.MinValue + 7;
        public const float DisconnectWindow = 3f;
        public const float EchoTimeout = 5f;

        public readonly GateInput Gate = new GateInput();
        public readonly Handshake Hs;
        public readonly AnnounceSender Ann = new AnnounceSender();
        public readonly FaceCodec.Encoder Enc = new FaceCodec.Encoder();
        public NetLimits Limits = new NetLimits();
        public readonly NetCounters Counters = new NetCounters();
        public readonly Dictionary<int, PeerState> Peers = new Dictionary<int, PeerState>();
        public PeerState LoopbackPeer;

        public ICarrier Carrier;
        public string ModVersion = "";
        public bool SelfTest = true;
        public bool Loopback;
        public Action<string> Log = _ => { };
        public Action<string> Headline = _ => { };
        /// <summary>Called with a peer's host id when its announce changes (a new avatar, none, or the peer left).</summary>
        public Action<int> AnnounceChanged = _ => { };
        /// <summary>The local file name for a sha256, or null when no file in the Avatars folder has it.</summary>
        public Func<byte[], string> FileForHash = _ => null;
        /// <summary>(from host, channel, data): an extension packet for this player or for everyone, from a player who completed the handshake.</summary>
        public Action<int, byte, byte[]> ExtensionReceived = (_, _, _) => { };

        public string GateLine { get; private set; } = "not evaluated yet";
        public string SelfTestLine { get; private set; } = "not run";
        public bool? CarrierUsable { get; private set; }
        public float LastSendAt { get; private set; } = -100f;
        public readonly List<string> Drops = new List<string>();

        private readonly HashSet<int> _known = new HashSet<int>();
        private readonly HashSet<int> _present = new HashSet<int>();
        private readonly List<int> _scratch = new List<int>();
        private readonly List<int> _complete = new List<int>();
        private (int, bool, int, int, int, int, string) _gateKey = (-1, false, -1, -1, -1, -1, null);
        private Func<int, bool> _isCompleteField;
        /// <summary>Hs.IsComplete as one delegate, made once (a method group makes a new delegate on every use).</summary>
        private Func<int, bool> _isComplete => _isCompleteField ??= Hs.IsComplete;
        public const float EarlyHelloSeconds = 3f;
        private readonly List<(int host, byte[] packet, float at)> _early = new List<(int, byte[], float)>();
        /// <summary>
        /// Whether the server's echo reply may go out now: it is a broadcast to every client of
        /// this PC's server, so NetSync allows it only while no client but this PC's own and the
        /// AI companions is connected to it.
        /// </summary>
        public Func<bool> ReflectAllowed = () => true;
        private uint _echoNonce;
        private float _echoSentAt = -1f;
        private bool _echoDone;
        private int _dropLines;
        private readonly Func<uint> _random;

        public NetSession(uint nonce, Func<uint> random)
        {
            Hs = new Handshake(nonce);
            _random = random;
        }

        public string Short(int host) => host == LoopbackHost ? "loopback" : NetProtocol.Tag("host" + host);

        // ------------------------------------------------------------------ the send point

        /// <summary>The single point every packet goes through. Returns true when the carrier took it.</summary>
        public bool Send(NetProtocol.Type type, byte[] packet, float now)
        {
            if (packet == null) { Drop($"a {type} packet did not encode (over {NetProtocol.MaxPacket} bytes)"); return false; }
            if (!NetGate.Allows(Gate, type, _isComplete)) return false;
            if (!Limits.Check(type, packet.Length, now, out var why)) { Stop($"a hard limit was hit: {why}"); return false; }
            if (Carrier == null) { Stop("no carrier"); return false; }
            try { Carrier.Send(packet); }
            catch (Exception e) { Stop($"the {Carrier.Name} carrier threw {e.GetType().Name}: {e.Message}"); return false; }
            Counters.Out(type, packet.Length);
            LastSendAt = now;
            return true;
        }

        public void Stop(string reason)
        {
            if (Gate.Stopped) return;
            Gate.Stopped = true;
            Gate.StopReason = reason;
            Headline($"Net sync STOPPED for this session: {reason}. Nothing more is sent until the next scene or connection; setting net = off and back on clears it sooner.");
        }

        /// <summary>The game reported a disconnect. Stops the session when it came soon after one of our sends.</summary>
        /// <summary>
        /// The game reported a disconnect. A mission's normal end closes the connection while the
        /// face stream is still running, and a scene change follows within a second or two (0.9.2
        /// reported that as a stop). So a disconnect soon after a send is only a suspicion here:
        /// it becomes a stop if no scene change or new connection (<see cref="Reset"/>) follows
        /// within <see cref="EndOfSessionSeconds"/>.
        /// </summary>
        public void OnDisconnect(float now, string what)
        {
            if (now - LastSendAt < DisconnectWindow)
            {
                _pendingStopAt = now;
                _pendingStop = $"the game reported {what} {now - LastSendAt:0.0} s after a send, and no scene change followed within {EndOfSessionSeconds:0} s";
                Log($"the game reported {what} {now - LastSendAt:0.0} s after a send; waiting {EndOfSessionSeconds:0} s for the scene change of a normal session end before calling it a stop");
            }
            else Log($"the game reported {what}; the last send was {(LastSendAt < 0 ? "never" : $"{now - LastSendAt:0} s")} before, so it is not ours");
        }

        public const float EndOfSessionSeconds = 4f;
        private float _pendingStopAt = -1f;
        private string _pendingStop = "";

        private void Drop(string why)
        {
            Counters.Dropped++;
            if (Drops.Count >= 20) Drops.RemoveAt(0);
            Drops.Add(why);
            if (_dropLines++ < 40) Log($"drop: {why}");
            else if (_dropLines == 41) Log("drop: more drops are only counted (see the 10 s lines)");
        }

        // ------------------------------------------------------------------ per frame

        public void Tick(float now)
        {
            if (_pendingStopAt >= 0f && now - _pendingStopAt > EndOfSessionSeconds) { _pendingStopAt = -1f; Stop(_pendingStop); }
            foreach (var e in Hs.Events) Log(e);
            Hs.Events.Clear();

            // Players who joined or left.
            // Reused collections: this runs every frame and allocated four collections a frame in 0.9.1.
            var present = _present;
            present.Clear();
            for (var i = 0; i < Gate.OtherPlayers.Count; i++) present.Add(Gate.OtherPlayers[i]);
            foreach (var h in present)
                if (_known.Add(h)) { Log($"player {Short(h)} joined the session"); Hs.Restart(now, $"player {Short(h)} joined"); }
            if (_known.Count != present.Count)
            {
                _scratch.Clear();
                foreach (var h in _known) if (!present.Contains(h)) _scratch.Add(h);
                foreach (var h in _scratch)
                {
                    _known.Remove(h);
                    Log($"player {Short(h)} left the session");
                    if (Peers.Remove(h)) AnnounceChanged(h);
                }
            }
            Hs.Prune(present);

            // Hellos that arrived before the once-a-second session read listed their sender.
            for (var i = _early.Count - 1; i >= 0; i--)
            {
                var (host, packet, at) = _early[i];
                if (present.Contains(host)) { _early.RemoveAt(i); Log($"an early hello from {Short(host)} is used now that the session lists it ({now - at:0.0} s later)"); OnPacket(host, packet, now); }
                else if (now - at > EarlyHelloSeconds) { _early.RemoveAt(i); Drop($"a hello from {Short(host)}, which is still not another player in the session {EarlyHelloSeconds:0} s later"); }
            }
            foreach (var e in Hs.Events) Log(e);
            Hs.Events.Clear();

            // The gate's state, logged on change. Decided without text; the text is made only when
            // the decision, its reason or the counts in it changed.
            var faceWhy = NetGate.Decide(Gate, NetProtocol.Type.Face, _isComplete, out var missing);
            var helloOpen = NetGate.Decide(Gate, NetProtocol.Type.Hello, _isComplete, out _) == NetGate.Why.Open;
            var key = ((int)faceWhy, helloOpen, Gate.OtherPlayers.Count, missing, Gate.Strangers, Gate.PartySize, Gate.HubState);
            if (!key.Equals(_gateKey))
            {
                _gateKey = key;
                var fullWhy = NetGate.Text(Gate, faceWhy, missing);
                string line;
                if (faceWhy == NetGate.Why.Open) line = $"open: {Gate.OtherPlayers.Count} other players, all completed the handshake";
                else if (helloOpen) line = $"handshake only: {fullWhy}";
                else line = $"closed: {fullWhy}";
                if (line != GateLine) { GateLine = line; Headline($"Net sync gate {line}"); }
            }

            // Hellos.
            if (helloOpen)
            {
                var h = Hs.Due(now);
                if (h != null) h.ModVersion = ModVersion;   // 0.7.0 to 0.7.3 left it empty: peers logged "mod "
                if (h != null && Send(NetProtocol.Type.Hello, NetProtocol.Encode(h), now))
                    Log($"hello sent ({Hs.HellosSent} of at most {Handshake.Budget}), nonce {h.Nonce & 0xFFFF:x4}.., heard {h.Heard.Count} peers");
            }

            // The announce, until every complete peer acknowledged it.
            var complete = _complete;
            complete.Clear();
            for (var i = 0; i < Gate.OtherPlayers.Count; i++) if (Hs.IsComplete(Gate.OtherPlayers[i])) complete.Add(Gate.OtherPlayers[i]);
            if (complete.Count > 0 && NetGate.Allows(Gate, NetProtocol.Type.Announce, _isComplete))
            {
                var a = Ann.Due(now, complete);
                if (a != null && Send(NetProtocol.Type.Announce, NetProtocol.Encode(a), now))
                    Log($"announce sent: {Describe(a)} (seq {a.Seq})");
            }

            // The self-test.
            if (SelfTest && !_echoDone)
            {
                if (_echoSentAt < 0f && NetGate.Allows(Gate, NetProtocol.Type.Echo, _isComplete))
                {
                    _echoNonce = _random() | 1u;
                    var ms = (uint)(now * 1000f);
                    _echoSentAt = now;
                    SelfTestLine = "echo sent, waiting";
                    if (Send(NetProtocol.Type.Echo, NetProtocol.Encode(new NetProtocol.Echo { Nonce = _echoNonce, SentMs = ms }), now))
                        Log("self-test: echo sent to this PC's own server");
                    else if (!_echoDone) { _echoSentAt = -1f; SelfTestLine = "not run"; }
                }
                else if (_echoSentAt >= 0f && now - _echoSentAt > EchoTimeout && Gate.OtherPlayers.Count > 0)
                {
                    // Someone joined while the echo was out: the reply was withheld, which says nothing about the carrier.
                    _echoDone = true;
                    SelfTestLine = "not finished: another player joined before the echo came back";
                    Log($"self-test {SelfTestLine}");
                }
                else if (_echoSentAt >= 0f && now - _echoSentAt > EchoTimeout)
                {
                    _echoDone = true;
                    CarrierUsable = false;
                    SelfTestLine = _serverLeg
                        ? $"FAILED: the echo reached this PC's server but did not come back to the client within {EchoTimeout:0} s (client receive or server send is broken)"
                        : $"FAILED: no echo reached this PC's server within {EchoTimeout:0} s (client send, server subscribe or the raw receive is broken)";
                    Headline($"Net sync self-test {SelfTestLine}. The carrier is marked unusable for this session; nothing else is sent.");
                    Stop("the self-test echo did not come back");
                }
            }
        }

        // ------------------------------------------------------------------ what NetSync sends

        /// <summary>The worn avatar changed (or was taken off: <paramref name="none"/>).</summary>
        public void SetAvatar(string name, byte[] sha, float headHeight, float suggestedScale, bool none, float now)
        {
            Ann.Set(name, sha, headHeight, suggestedScale, none);
            Log($"announce queued: {Describe(Ann.Current)}");
            if (Loopback) LoopIn(NetProtocol.Encode(Ann.Current), now);
        }

        /// <summary>net_loopback was switched on: the loopback body gets the current announce now.</summary>
        public void LoopCurrent(float now)
        {
            if (Loopback && Ann.Current != null) LoopIn(NetProtocol.Encode(Ann.Current), now);
        }

        /// <summary>One face frame from the local face tracking. Returns the packet size, or 0 when nothing went.</summary>
        public int SendFace(IEnumerable<KeyValuePair<string, float>> values, float now)
        {
            var allowed = NetGate.Allows(Gate, NetProtocol.Type.Face, _isComplete);
            if (!allowed && !Loopback) return 0;
            var f = Enc.Next(values, now);
            if (f == null) return 0;
            var p = NetProtocol.Encode(f);
            if (Loopback) LoopIn(p, now);
            if (allowed && Send(NetProtocol.Type.Face, p, now)) return p?.Length ?? 0;
            return 0;
        }

        public void Goodbye(byte reason, float now, string why)
        {
            var p = NetProtocol.Encode(new NetProtocol.Goodbye { Reason = reason });
            if (Loopback) LoopIn(p, now);
            if (Send(NetProtocol.Type.Goodbye, p, now)) Log($"goodbye sent ({why})");
        }

        // ------------------------------------------------------------------ extension packets (0.9.1)

        /// <summary>The <c>toHost</c> of <see cref="SendExtension"/> that means every player.</summary>
        public const int Everyone = int.MinValue;
        /// <summary>Extension packets allowed per second, all channels together. Below NetLimits' 4, so a busy caller is refused here and never stops the session.</summary>
        public const int ExtensionPerSecond = 3;
        private readonly Queue<float> _extensionTimes = new Queue<float>();
        public long ExtensionsSent, ExtensionsRefused, ExtensionsReceived;

        /// <summary>
        /// One extension packet for another mod, to one player who completed the handshake
        /// (<paramref name="toHost"/>) or to all of them (<see cref="Everyone"/>). The carrier is a
        /// broadcast either way: the packet names the player it is for by handshake nonce, and the
        /// others drop it. Goes through the same gate and limits as every other packet. Returns false,
        /// with the reason, when it was not sent.
        /// </summary>
        public bool SendExtension(byte channel, int toHost, byte[] data, float now, out string why)
        {
            why = "";
            if (data != null && data.Length > NetProtocol.MaxExtensionData) { why = $"{data.Length} bytes is over the {NetProtocol.MaxExtensionData} byte limit"; ExtensionsRefused++; return false; }
            uint to = 0;
            if (toHost != Everyone)
            {
                if (!Hs.Peers.TryGetValue(toHost, out var p) || !p.Complete) { why = $"player {Short(toHost)} has not completed the handshake"; ExtensionsRefused++; return false; }
                to = p.Nonce;
            }
            if (!NetGate.Allows(Gate, NetProtocol.Type.Extension, Hs.IsComplete, out why)) { ExtensionsRefused++; return false; }
            while (_extensionTimes.Count > 0 && now - _extensionTimes.Peek() >= 1f) _extensionTimes.Dequeue();
            if (_extensionTimes.Count >= ExtensionPerSecond) { why = $"more than {ExtensionPerSecond} extension packets in one second"; ExtensionsRefused++; return false; }
            var packet = NetProtocol.Encode(new NetProtocol.Extension { Channel = channel, ToNonce = to, Data = data ?? Array.Empty<byte>() });
            if (!Send(NetProtocol.Type.Extension, packet, now)) { why = Gate.Stopped ? $"stopped: {Gate.StopReason}" : "the send was refused"; ExtensionsRefused++; return false; }
            _extensionTimes.Enqueue(now);
            ExtensionsSent++;
            return true;
        }

        /// <summary>A new scene or connection, a new session: peers, handshake, the self-test and an automatic stop start over; the announce stays.</summary>
        public void Reset(string why)
        {
            if (_pendingStopAt >= 0f) { _pendingStopAt = -1f; Log($"the connection closed at the end of the session ({why} followed): a normal end, not a stop"); }
            if (Gate.Stopped) { Log($"the stop of the last session ({Gate.StopReason}) is cleared for the new one"); Gate.Stopped = false; Gate.StopReason = ""; }
            CarrierUsable = null;
            SelfTestLine = "not run";
            Hs.Reset();
            foreach (var h in Peers.Keys.ToList()) { Peers.Remove(h); AnnounceChanged(h); }
            _known.Clear();
            _early.Clear();
            _echoDone = false;
            _echoSentAt = -1f;
            _serverLeg = false;
            Limits = new NetLimits();
            if (Ann.Current != null) Ann.Set(Ann.Current.Name, Ann.Current.Sha256, Ann.Current.HeadHeight, Ann.Current.SuggestedScale, Ann.Current.None);
            Log($"session reset ({why})");
        }

        /// <summary>Clears a stop (the net key pressed off and on).</summary>
        public void Resume()
        {
            if (!Gate.Stopped) return;
            Gate.Stopped = false;
            Gate.StopReason = "";
            Limits = new NetLimits();
            Headline("Net sync resumed by hand");
        }

        private void LoopIn(byte[] p, float now)
        {
            if (p == null) return;
            OnPacket(LoopbackHost, p, now);
        }

        // ------------------------------------------------------------------ receive

        private bool _serverLeg;

        private void EndServerLegOnly(string why)
        {
            _echoDone = true;
            CarrierUsable = true;
            SelfTestLine = $"passed to the server only: client send, server subscribe and receive work; the way back was not tried ({why})";
            Headline($"Net sync self-test {SelfTestLine}");
        }

        /// <summary>
        /// The self-test echo arrived at this PC's own server (the leader's in-process server got
        /// the client's broadcast). The server sends it back to every client, which in a session
        /// where the gate allows the echo is this PC's client only (and AI clients, which drop
        /// it), so the echo then also proves the client's receive path.
        /// </summary>
        public void OnEchoAtServer(byte[] data, float now)
        {
            if (!(NetProtocol.Decode(data, FaceCodec.Table.Length, out _) is NetProtocol.Echo echo)) return;
            if (_echoSentAt < 0f || _echoDone || echo.Nonce != _echoNonce || _serverLeg) return;
            _serverLeg = true;
            Headline($"Net sync self-test: the echo reached this PC's server in {(now - _echoSentAt) * 1000f:0} ms (client send and server receive work); sending it back to the client");
            if (!(Carrier is IReflectingCarrier r)) return;
            string why;
            if (!NetGate.Allows(Gate, NetProtocol.Type.Echo, Hs.IsComplete, out why) || !ReflectAllowed())
            {
                if (why.Length == 0) why = "another player's client is already connected to this PC's server, and the reply (a broadcast) would reach it";
                EndServerLegOnly(why);
                return;
            }
            if (!Limits.Check(NetProtocol.Type.Echo, data.Length, now, out why)) { Stop($"a hard limit was hit: {why}"); return; }
            try { r.SendFromServer(data); Counters.Out(NetProtocol.Type.Echo, data.Length); LastSendAt = now; }
            catch (Exception e) { Stop($"sending the self-test echo back from this PC's server threw {e.GetType().Name}: {e.Message}"); }
        }

        public void OnPacket(int from, byte[] data, float now)
        {
            var type = NetProtocol.Peek(data);
            var m = NetProtocol.Decode(data, FaceCodec.Table.Length, out var why);
            if (m == null) { Drop($"from {Short(from)}: {why}"); return; }
            if (from != LoopbackHost) Counters.In(type, data.Length);

            if (m is NetProtocol.Echo echo)
            {
                if (from == LoopbackHost) return;
                if (_echoSentAt >= 0f && !_echoDone && echo.Nonce == _echoNonce)
                {
                    _echoDone = true;
                    CarrierUsable = true;
                    var ms = (now - _echoSentAt) * 1000f;
                    SelfTestLine = _serverLeg
                        ? $"passed: client send, server receive, server send and client receive, round trip {ms:0} ms ({data.Length} bytes)"
                        : $"passed: the echo came back in {ms:0} ms ({data.Length} bytes)";
                    Headline($"Net sync self-test passed: {SelfTestLine}. The carrier is usable this session.");
                }
                else Drop($"an echo from {Short(from)} that is not ours");
                return;
            }

            if (from == LoopbackHost)
            {
                LoopbackPeer ??= new PeerState { Host = LoopbackHost };
                Apply(LoopbackPeer, m, now);
                return;
            }

            if (!Gate.OtherPlayers.Contains(from))
            {
                // A hello can arrive before the session read lists its sender: kept for a moment.
                if (type == NetProtocol.Type.Hello && _early.Count < 8) { _early.Add((from, data, now)); return; }
                Drop($"a {type} from {Short(from)}, which is not another player in the session");
                return;
            }

            if (m is NetProtocol.Hello hello)
            {
                if (Hs.OnHello(from, hello, now))
                {
                    Ann.PeerJoined(from);
                    Enc.RequestFull();
                    Log($"peer {Short(from)}: handshake complete (mod {hello.ModVersion})");
                }
                foreach (var e in Hs.Events) Log(e);
                Hs.Events.Clear();
                return;
            }

            if (!Hs.IsComplete(from)) { Drop($"a {type} from {Short(from)} before the handshake completed"); return; }

            if (m is NetProtocol.Extension ext)
            {
                if (ext.ToNonce != 0 && ext.ToNonce != Hs.OurNonce) return;   // for another player
                ExtensionsReceived++;
                try { ExtensionReceived(from, ext.Channel, ext.Data); }
                catch (Exception e) { Log($"an extension handler for channel {ext.Channel} threw {e.GetType().Name}: {e.Message}"); }
                return;
            }

            if (m is NetProtocol.AnnounceAck ack)
            {
                if (ack.ToNonce != Hs.OurNonce) return;   // for another player
                Ann.OnAck(from, ack.Seq);
                Log($"peer {Short(from)} acknowledged announce seq {ack.Seq}");
                return;
            }

            if (!Peers.TryGetValue(from, out var peer)) { peer = new PeerState { Host = from }; Peers[from] = peer; }
            if (m is NetProtocol.Announce an)
            {
                if (!Send(NetProtocol.Type.AnnounceAck, NetProtocol.Encode(new NetProtocol.AnnounceAck { ToNonce = Hs.Peers[from].Nonce, Seq = an.Seq }), now))
                    Log($"peer {Short(from)}: could not acknowledge announce seq {an.Seq} now (gate {GateLine}); it will resend");
            }
            Apply(peer, m, now);
            if (m is NetProtocol.Goodbye) Hs.OnGoodbye(from);
        }

        private void Apply(PeerState peer, object m, float now)
        {
            peer.PacketsIn++;
            peer.LastPacket = now;
            switch (m)
            {
                case NetProtocol.Announce a:
                {
                    var same = peer.Announce != null && peer.Announce.Seq == a.Seq && peer.Announce.None == a.None && peer.Announce.Sha256.SequenceEqual(a.Sha256);
                    if (same) return;   // a resend we already have
                    peer.Announce = a;
                    peer.AnnouncedAt = now;
                    var file = a.None ? null : FileForHash(a.Sha256);
                    Log($"announce from {Short(peer.Host)}: {Describe(a)}: {(a.None ? "no avatar, vanilla" : file != null ? $"found here as `{file}` (sha256 matches)" : "NOT in the Avatars folder; this player stays vanilla")}");
                    AnnounceChanged(peer.Host);
                    break;
                }
                case NetProtocol.Face f:
                    if (!peer.Decoder.Apply(f, peer.Face)) return;
                    break;
                case NetProtocol.Goodbye g:
                    Log($"goodbye from {Short(peer.Host)} (reason {g.Reason})");
                    peer.Announce = null;
                    peer.Face.Clear();
                    AnnounceChanged(peer.Host);
                    break;
            }
        }

        public static string Describe(NetProtocol.Announce a) =>
            a == null ? "none" : a.None ? "no avatar" : $"`{a.Name}` sha256 {NetProtocol.Hex(a.Sha256, 4)}.., head {a.HeadHeight:0.00} m, scale {a.SuggestedScale:0.###}";
    }
}
