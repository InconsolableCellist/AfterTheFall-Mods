using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace VisualCues.Net
{
    /// <summary>
    /// The mod's whole network surface: CustomAvatars' extension channel <see cref="Channel"/>
    /// (StayPutVR has channel 1), reached by reflection exactly the way StayPutVR's AvatarLink
    /// does, so VisualCues loads and every local cue works without CustomAvatars. Nothing here
    /// opens a socket, raises a Photon event or touches Steam: every packet goes through
    /// <c>CustomAvatars.Net.NetSync.TrySendExtension</c>, which carries it inside the game's own
    /// session messages (docs/SYNC-DESIGN.md) under all of CustomAvatars' rules:
    ///
    ///  - nothing in the hub;
    ///  - nothing at all until every other player in the session has completed CustomAvatars'
    ///    handshake, so a vanilla player never receives a byte (and while one is in the session,
    ///    no call can be sent: the flash says why);
    ///  - at most 3 extension packets a second for all mods together, 64 bytes each.
    ///
    /// The DoE mod marked its users with a Photon player property (<c>vc.v</c>) and sent the call
    /// only to players who carried it. The AtF version of that rule: each copy says
    /// <see cref="Kind.Hello"/> with its version on the extension channel, and the call is sent
    /// only when at least one other player has said hello. When every handshaken player runs
    /// VisualCues the call goes out once to all of them; otherwise it goes to each VisualCues
    /// player by name (CustomAvatars' targeted send), so a CustomAvatars player without
    /// VisualCues is not even addressed.
    ///
    /// Packets (little-endian):
    ///   Hello: 'H', version major, minor, patch, flags (1 = please answer)
    ///   Call:  'C', version x3, sequence, head x, y, z (float32), name length, name (UTF-8, at most 40 bytes)
    ///   Ack:   'A', sequence
    ///
    /// The channel is unreliable, so a call that is not acknowledged by every VisualCues player
    /// within 0.8 s is sent again, at most twice; receivers drop the repeats by sequence number.
    /// </summary>
    public static class CueNet
    {
        public const byte Channel = 2;

        private enum Kind : byte { Hello = (byte)'H', Call = (byte)'C', Ack = (byte)'A' }

        private sealed class Peer
        {
            public int Host;
            public string Version = "?";
            public float LastHeard;
            public float LastAnswered = -100f;
            public byte LastSeq;
            public float LastSeqAt = -100f;
        }

        // ---- the link to CustomAvatars (reflection) -----------------------------------------------

        private delegate bool PointsFn(int host, out Vector3 head, out Vector3 left, out Vector3 right);
        private static MethodInfo _trySend;
        private static Action<List<int>> _peers;
        private static PointsFn _points;
        private static float _retryAt;
        private static bool _ready;
        private static int _everyone = int.MinValue;
        public static string Why { get; private set; } = "not looked for yet";
        public static bool Ready => _ready;

        /// <summary>(host, name, version, head position). Main thread.</summary>
        public static event Action<int, string, string, Vector3> CallReceived;

        private static readonly Dictionary<int, Peer> Peers = new Dictionary<int, Peer>();
        private static readonly List<int> Handshaken = new List<int>();
        private static string _signature = "";
        private static int _helloRetries;
        private static float _nextHelloAt, _nextTick;

        private static byte _seq;
        private static float _callSentAt = -100f;
        private static readonly HashSet<int> AwaitingAck = new HashSet<int>();
        private static byte[] _lastCall;
        private static int _callRetries;

        public static long Sent { get; private set; }
        public static long Received { get; private set; }

        private static bool Resolve(float now)
        {
            if (_ready) return true;
            if (now < _retryAt) return false;
            _retryAt = now + 5f;
            try
            {
                Assembly asm = null;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) if (a.GetName().Name == "CustomAvatars") { asm = a; break; }
                if (asm == null) { SetWhy("CustomAvatars is not installed (the call travels on its network sync)"); return false; }
                var t = asm.GetType("CustomAvatars.Net.NetSync");
                var ev = t?.GetEvent("ExtensionReceived", BindingFlags.Public | BindingFlags.Static);
                var send = t?.GetMethod("TrySendExtension", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(byte), typeof(int), typeof(byte[]), typeof(string).MakeByRefType() }, null);
                var peers = t?.GetMethod("ExtensionPeers", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(List<int>) }, null);
                var points = t?.GetMethod("TryGetPeerPoints", BindingFlags.Public | BindingFlags.Static);
                var everyone = t?.GetField("ExtensionEveryone", BindingFlags.Public | BindingFlags.Static);
                if (ev == null || send == null || peers == null || points == null)
                { SetWhy($"CustomAvatars {asm.GetName().Version} has no extension channel; the call needs CustomAvatars 0.9.1 or newer"); return false; }
                _peers = (Action<List<int>>)Delegate.CreateDelegate(typeof(Action<List<int>>), peers);
                _points = (PointsFn)Delegate.CreateDelegate(typeof(PointsFn), points);
                _trySend = send;
                if (everyone != null) _everyone = (int)everyone.GetValue(null);
                ev.AddEventHandler(null, new Action<int, byte, byte[]>(OnExtension));
                _ready = true;
                Why = "";
                CueLog.Headline($"Linked to CustomAvatars {asm.GetName().Version}: calls travel on its network sync (extension channel {Channel}).");
                return true;
            }
            catch (Exception e) { SetWhy($"linking to CustomAvatars threw {e.GetType().Name}: {e.Message}"); return false; }
        }

        private static void SetWhy(string why)
        {
            if (why == Why) return;
            Why = why;
            CueLog.Line($"net: {why}");
        }

        private static bool Send(int toHost, byte[] data, out string why)
        {
            why = Why;
            if (!_ready) return false;
            try
            {
                var args = new object[] { Channel, toHost, data, null };
                var ok = (bool)_trySend.Invoke(null, args);
                why = args[3] as string ?? "";
                if (ok) Sent++;
                return ok;
            }
            catch (Exception e) { why = $"{e.GetType().Name}: {e.Message}"; return false; }
        }

        public static bool PeerHead(int host, out Vector3 head)
        {
            head = default;
            if (!_ready) return false;
            try { return _points(host, out head, out _, out _); } catch { return false; }
        }

        public static string Tag(int host)
        {
            using var sha = SHA256.Create();
            return "#" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes("host" + host)), 0, 4).Replace("-", "").ToLowerInvariant();
        }

        // ---- per frame ---------------------------------------------------------------------------

        public static void Tick()
        {
            var now = Clock.Now;
            if (!Settings.Enabled || !Settings.Call) return;
            if (!Resolve(now)) return;

            // A call not yet acknowledged by everyone: send it again (at most twice).
            if (_lastCall != null && AwaitingAck.Count > 0 && now - _callSentAt >= 0.8f)
            {
                if (_callRetries < 2)
                {
                    _callRetries++;
                    _callSentAt = now;
                    var ok = SendToVisualCues(_lastCall, AwaitingAck, out var why);
                    CueLog.Line($"call #{_seq}: no answer yet from {Names(AwaitingAck)}; sent again ({_callRetries}/2){(ok ? "" : $", refused: {why}")}");
                }
                else
                {
                    CueLog.Line($"call #{_seq}: never acknowledged by {Names(AwaitingAck)}");
                    AwaitingAck.Clear();
                    _lastCall = null;
                }
            }

            if (now < _nextTick) return;
            _nextTick = now + 1f;
            Handshaken.Clear();
            try { _peers(Handshaken); } catch { Handshaken.Clear(); }

            var dropped = new List<int>();
            foreach (var h in Peers.Keys) if (!Handshaken.Contains(h)) dropped.Add(h);
            foreach (var h in dropped) { Peers.Remove(h); CueLog.Line($"net: VisualCues player {Tag(h)} left the session"); }

            Handshaken.Sort();
            var sig = string.Join(",", Handshaken);
            if (sig != _signature) { _signature = sig; _helloRetries = 0; _nextHelloAt = now; }
            if (Handshaken.Count == 0 || now < _nextHelloAt || _helloRetries > 2) return;
            var unknown = false;
            foreach (var h in Handshaken) if (!Peers.ContainsKey(h)) { unknown = true; break; }
            if (!unknown) return;
            if (Send(_everyone, Hello(ask: true), out var w))
            {
                _helloRetries++;
                _nextHelloAt = now + (_helloRetries == 1 ? 3f : 10f);
                CueLog.Line($"net: said hello to {Handshaken.Count} CustomAvatars player(s) (try {_helloRetries})");
            }
            else
            {
                _nextHelloAt = now + 3f;
                CueLog.Line($"net: hello not sent yet: {w}");
            }
        }

        private static byte[] Hello(bool ask)
        {
            var v = Version3();
            return new[] { (byte)Kind.Hello, v.Item1, v.Item2, v.Item3, (byte)(ask ? 1 : 0) };
        }

        private static (byte, byte, byte) Version3()
        {
            var p = Core.Version.Split('.');
            byte P(int i) => i < p.Length && byte.TryParse(p[i], out var b) ? b : (byte)0;
            return (P(0), P(1), P(2));
        }

        // ---- the call -----------------------------------------------------------------------------

        /// <summary>Hosts of the other players who said hello.</summary>
        public static int PeerCount => Peers.Count;

        /// <summary>Sends a call. False (with the reason) when nobody could be called.</summary>
        public static bool SendCall(Vector3 head, string name, out string why)
        {
            why = "";
            if (!Resolve(Clock.Now)) { why = Why; return false; }
            if (Peers.Count == 0)
            {
                why = Handshaken.Count == 0 ? "no other player has CustomAvatars' handshake (hub, solo, or a player without CustomAvatars is in the session)" : "no other player here has VisualCues";
                return false;
            }
            _seq++;
            var nameBytes = Encoding.UTF8.GetBytes(name ?? "");
            var len = Math.Min(nameBytes.Length, 40);
            var data = new byte[1 + 3 + 1 + 12 + 1 + len];
            var v = Version3();
            data[0] = (byte)Kind.Call; data[1] = v.Item1; data[2] = v.Item2; data[3] = v.Item3;
            data[4] = _seq;
            BitConverter.GetBytes(head.x).CopyTo(data, 5);
            BitConverter.GetBytes(head.y).CopyTo(data, 9);
            BitConverter.GetBytes(head.z).CopyTo(data, 13);
            data[17] = (byte)len;
            Array.Copy(nameBytes, 0, data, 18, len);

            AwaitingAck.Clear();
            foreach (var h in Peers.Keys) AwaitingAck.Add(h);
            var ok = SendToVisualCues(data, AwaitingAck, out why);
            if (!ok) { AwaitingAck.Clear(); _lastCall = null; return false; }
            _lastCall = data;
            _callRetries = 0;
            _callSentAt = Clock.Now;
            CueLog.Line($"call #{_seq} sent to {Names(AwaitingAck)} ({data.Length} bytes)");
            return true;
        }

        /// <summary>One packet to everyone when every handshaken player runs VisualCues, else one per VisualCues player.</summary>
        private static bool SendToVisualCues(byte[] data, ICollection<int> targets, out string why)
        {
            why = "";
            var allAreVc = Handshaken.Count > 0;
            foreach (var h in Handshaken) if (!Peers.ContainsKey(h)) { allAreVc = false; break; }
            if (allAreVc && targets.Count > 1) return Send(_everyone, data, out why);
            var any = false;
            foreach (var h in targets)
            {
                if (Send(h, data, out var w)) any = true;
                else why = w;
            }
            return any;
        }

        private static string Names(IEnumerable<int> hosts)
        {
            var sb = new StringBuilder();
            foreach (var h in hosts) { if (sb.Length > 0) sb.Append(", "); sb.Append(Tag(h)); }
            return sb.Length == 0 ? "nobody" : sb.ToString();
        }

        // ---- receiving ----------------------------------------------------------------------------

        private static void OnExtension(int from, byte channel, byte[] data)
        {
            if (channel != Channel || data == null || data.Length < 2) return;
            try
            {
                Received++;
                var now = Clock.Now;
                if (!Peers.TryGetValue(from, out var peer))
                {
                    peer = new Peer { Host = from };
                    Peers[from] = peer;
                    CueLog.Line($"net: VisualCues player {Tag(from)} found");
                }
                peer.LastHeard = now;
                switch ((Kind)data[0])
                {
                    case Kind.Hello:
                        if (data.Length < 5) return;
                        peer.Version = $"{data[1]}.{data[2]}.{data[3]}";
                        CueLog.Line($"net: hello from {Tag(from)} (VisualCues {peer.Version}){((data[4] & 1) != 0 ? ", answering" : "")}");
                        if ((data[4] & 1) != 0 && now - peer.LastAnswered > 2f)
                        {
                            peer.LastAnswered = now;
                            if (!Send(from, Hello(ask: false), out var why)) CueLog.Line($"net: could not answer {Tag(from)}: {why}");
                        }
                        break;
                    case Kind.Call:
                        if (data.Length < 18) return;
                        peer.Version = $"{data[1]}.{data[2]}.{data[3]}";
                        var seq = data[4];
                        Send(from, new[] { (byte)Kind.Ack, seq }, out _);
                        if (seq == peer.LastSeq && now - peer.LastSeqAt < 5f) { CueLog.Line($"call #{seq} from {Tag(from)} again (a resend), acknowledged"); return; }
                        peer.LastSeq = seq; peer.LastSeqAt = now;
                        var pos = new Vector3(BitConverter.ToSingle(data, 5), BitConverter.ToSingle(data, 9), BitConverter.ToSingle(data, 13));
                        var len = Math.Min((int)data[17], data.Length - 18);
                        var name = len > 0 ? Sanitize(Encoding.UTF8.GetString(data, 18, len)) : "";
                        CallReceived?.Invoke(from, name, peer.Version, pos);
                        break;
                    case Kind.Ack:
                        if (data.Length < 2 || data[1] != _seq) return;
                        if (AwaitingAck.Remove(from)) CueLog.Line($"call #{_seq}: {Tag(from)} got it");
                        if (AwaitingAck.Count == 0) _lastCall = null;
                        break;
                    default:
                        CueLog.Line($"net: unknown packet '{(char)data[0]}' from {Tag(from)} ({data.Length} bytes), ignored");
                        break;
                }
            }
            catch (Exception e) { CueLog.Line($"net: a packet from {Tag(from)} could not be read: {e.GetType().Name}: {e.Message}"); }
        }

        private static string Sanitize(string s)
        {
            var sb = new StringBuilder();
            foreach (var c in s) if (!char.IsControl(c) && c != '<' && c != '>') sb.Append(c);
            return sb.ToString().Trim();
        }

        public static void OnScene()
        {
            AwaitingAck.Clear();
            _lastCall = null;
            _signature = "";
        }

        public static string Describe() => _ready
            ? $"linked, {Handshaken.Count} handshaken player(s), {Peers.Count} with VisualCues, {Sent} packets sent, {Received} received"
            : $"not linked: {Why}";
    }
}
