using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Stats
{
    /// <summary>
    /// Sharing (share = on): each player's Stats sends its own end-screen counters to the other
    /// players' Stats, so their rows show damage, headshots, accuracy, revives, harvest, frozen
    /// and downs live, not "-" until the end screen. Only your own numbers are sent, read from your
    /// own SessionTrackingModule (exactly what your end screen shows); nothing is written to the game.
    ///
    /// The transport is CustomAvatars' extension channel (0.9.1 and newer), reached by reflection
    /// the way VisualCues' CueNet and StayPutVR's AvatarLink do, so Stats loads and works without
    /// CustomAvatars. <c>CustomAvatars.Net.NetSync.TrySendExtension</c> carries the packet inside
    /// the game's own session messages under all of CustomAvatars' rules: nothing in the hub,
    /// nothing until every other player has completed its handshake (so a player without
    /// CustomAvatars never receives a byte, and while one is in the session nothing is sent), at
    /// most 64 bytes, at most 3 extension packets a second for all mods together. Stats uses
    /// <see cref="ShareWire.Channel"/> 3 (StayPutVR has 1, VisualCues 2).
    ///
    /// Sending: one packet to every player every <see cref="Period"/> seconds while a mission is on
    /// and your counters and entity id are known, one at once when the session ends, never two
    /// within <see cref="MinGap"/>. A refused send is tried again a second later. Players without
    /// Stats drop the packet (no listener on the channel). Receiving: <see cref="ShareWire.Decode"/>,
    /// then <see cref="ShareBook"/>; <see cref="Board"/> puts what is fresh into the rows.
    /// </summary>
    public static class Share
    {
        public const double Period = 3.0;
        public const double MinGap = 1.0;

        public static readonly ShareBook Book = new ShareBook();

        private static MethodInfo _trySend;
        private static Action<List<int>> _peers;
        private static readonly List<int> Peers = new List<int>();
        private static Delegate _handler;
        private static EventInfo _event;
        private static int _everyone;
        private static bool _ready, _wasOn, _sentEnded;
        private static double _retryAt, _nextSend, _lastSend = -100, _nextPrune;
        private static byte _seq;
        private static string _lastRefusal = "";
        private static readonly List<uint> Dropped = new List<uint>();
        private static readonly HashSet<string> LoggedOnce = new HashSet<string>();
        private static int _badLogs;

        public static string Why { get; private set; } = "not looked for yet";
        public static long Sent, Refused, Received, Malformed, OtherVersion, Throttled, Repeats, Ignored;

        // ------------------------------------------------------------------ the link

        private static bool Resolve(double now)
        {
            if (_ready) return true;
            if (now < _retryAt) return false;
            _retryAt = now + 5;
            try
            {
                Assembly asm = null;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) if (a.GetName().Name == "CustomAvatars") { asm = a; break; }
                if (asm == null) { SetWhy("CustomAvatars is not installed; sharing travels on its network sync, so other players' rows stay as this PC counts them"); return false; }
                var t = asm.GetType("CustomAvatars.Net.NetSync");
                var ev = t?.GetEvent("ExtensionReceived", BindingFlags.Public | BindingFlags.Static);
                var send = t?.GetMethod("TrySendExtension", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(byte), typeof(int), typeof(byte[]), typeof(string).MakeByRefType() }, null);
                var everyone = t?.GetField("ExtensionEveryone", BindingFlags.Public | BindingFlags.Static);
                var peers = t?.GetMethod("ExtensionPeers", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(List<int>) }, null);
                if (ev == null || send == null || everyone == null || ev.EventHandlerType != typeof(Action<int, byte, byte[]>))
                { SetWhy($"CustomAvatars {asm.GetName().Version} has no extension channel; sharing needs CustomAvatars 0.9.1 or newer"); return false; }
                _everyone = (int)everyone.GetValue(null);
                if (peers != null) _peers = (Action<List<int>>)Delegate.CreateDelegate(typeof(Action<List<int>>), peers);
                _handler = new Action<int, byte, byte[]>(OnExtension);
                ev.AddEventHandler(null, _handler);
                _event = ev;
                _trySend = send;
                _ready = true;
                Why = "";
                Log.Headline($"share: linked to CustomAvatars {asm.GetName().Version}; your own counters go to the other Stats players every {Period:0} s on its extension channel {ShareWire.Channel}, and theirs fill their rows");
                return true;
            }
            catch (Exception e) { SetWhy($"linking to CustomAvatars threw {e.GetType().Name}: {e.Message}"); return false; }
        }

        private static void SetWhy(string why)
        {
            if (why == Why) return;
            Why = why;
            Log.Line($"share: {why}");
        }

        public static string Tag(int host)
        {
            using var sha = SHA256.Create();
            return "#" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes("host" + host)), 0, 4).Replace("-", "").ToLowerInvariant();
        }

        // ------------------------------------------------------------------ per frame

        /// <summary>Main thread, after <see cref="Board.Tick"/>.</summary>
        public static void Tick(double now)
        {
            if (!Settings.Current.Share)
            {
                if (_wasOn) { _wasOn = false; Book.Clear(); Log.Line("share: off by the setting share; nothing is sent, and received numbers are ignored"); }
                return;
            }
            if (!_wasOn) { _wasOn = true; _nextSend = 0; }
            if (!Resolve(now)) return;

            if (now >= _nextPrune)
            {
                _nextPrune = now + 1;
                Dropped.Clear();
                if (Book.Prune(now, Dropped) > 0)
                    foreach (var id in Dropped) Log.Line($"share: nothing from entity id {id} for {ShareBook.StaleSeconds:0} s; their row goes back to what this PC counts");
            }

            if (!Game.InMission) { _sentEnded = false; return; }
            var ended = Game.SessionState == Il2CppVertigo.Snowbreed.SessionGameSystem.ESessionState.Ended;
            if (!ended) _sentEnded = false;
            var endNow = ended && !_sentEnded;
            if (!endNow && now < _nextSend) return;
            if (now - _lastSend < MinGap) return;
            if (_peers != null)
            {
                // Nobody else has completed CustomAvatars' handshake (solo, or still joining): nothing to send to.
                Peers.Clear();
                try { _peers(Peers); } catch { Peers.Clear(); }
                if (Peers.Count == 0) { _nextSend = now + 1; return; }
            }
            if (!Board.TryLocalPayload(ended, out var p)) { _nextSend = now + 1; return; }

            p.Seq = ++_seq;
            var data = ShareWire.Encode(p);
            _lastSend = now;
            if (Send(data, out var why))
            {
                Sent++;
                _nextSend = now + Period;
                if (endNow) { _sentEnded = true; Log.Line($"share: session ended, your final numbers sent ({data.Length} bytes): kills {p.Kills}, damage {p.Damage}, headshots {p.Headshots}, accuracy {(p.Accuracy < 0 ? "-" : p.Accuracy + "%")}, revives {p.Revives}, harvest {p.Harvest}, frozen {p.Frozen}, downs {p.Downs}"); }
                if (Sent == 1) Log.Headline($"share: first packet sent ({data.Length} bytes, entity id {p.EntityId})");
                _lastRefusal = "";
            }
            else
            {
                Refused++;
                _nextSend = now + 1;
                if (why != _lastRefusal) { _lastRefusal = why; Log.Line($"share: not sent: {why}"); }
            }
        }

        private static bool Send(byte[] data, out string why)
        {
            why = Why;
            if (!_ready) return false;
            try
            {
                var args = new object[] { ShareWire.Channel, _everyone, data, null };
                var ok = (bool)_trySend.Invoke(null, args);
                why = args[3] as string ?? "";
                return ok;
            }
            catch (Exception e) { why = $"{e.GetType().Name}: {e.Message}"; return false; }
        }

        // ------------------------------------------------------------------ receiving

        /// <summary>From CustomAvatars' Tick, main thread. Never throws.</summary>
        private static void OnExtension(int from, byte channel, byte[] data)
        {
            if (channel != ShareWire.Channel) return;
            try
            {
                if (!Settings.Current.Share) { Ignored++; return; }
                Received++;
                var r = ShareWire.Decode(data, out var p, out var why);
                if (r != ShareWire.Result.Ok)
                {
                    if (r == ShareWire.Result.UnknownVersion) OtherVersion++; else Malformed++;
                    var key = $"{from}/{r}/{why}";
                    if (_badLogs < 20 && LoggedOnce.Add(key)) { _badLogs++; Log.Line($"share: a packet from {Tag(from)} ignored ({r}: {why})"); }
                    return;
                }
                var me = Board.LocalId;
                if (me != 0 && p.EntityId == me) { Ignored++; if (LoggedOnce.Add($"self/{from}")) Log.Line($"share: {Tag(from)} sent numbers for your own entity id {me}; ignored"); return; }
                var now = Clock.Now;
                switch (Book.Accept(from, p, now))
                {
                    case ShareBook.Outcome.New:
                        Log.Line($"share: {Tag(from)} shares live numbers for entity id {p.EntityId} ({data.Length} bytes{(p.Ended ? ", final" : "")})");
                        break;
                    case ShareBook.Outcome.Old: Repeats++; break;
                    case ShareBook.Outcome.Throttled: Throttled++; break;
                }
            }
            catch (Exception e) { Log.Fail("reading a shared stats packet", e); }
        }

        public static void OnNewMission() => Book.Clear();

        public static void Unhook()
        {
            try { if (_ready && _event != null && _handler != null) _event.RemoveEventHandler(null, _handler); } catch { }
            _ready = false;
        }

        public static string Describe()
        {
            if (!Settings.Current.Share) return "off (share = off)";
            if (!_ready) return $"not linked: {Why}";
            return $"linked to CustomAvatars (channel {ShareWire.Channel}); sent {Sent}, refused {Refused}{(_lastRefusal.Length > 0 ? $" (last: {_lastRefusal})" : "")}; received {Received}, malformed {Malformed}, other versions {OtherVersion}, repeats {Repeats}, too fast {Throttled}, ignored {Ignored}; {Book.Count} player(s) sharing now";
        }
    }
}
