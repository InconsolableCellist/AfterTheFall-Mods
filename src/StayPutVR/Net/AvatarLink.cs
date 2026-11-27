using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace StayPutVR.Net
{
    /// <summary>
    /// The link to CustomAvatars (0.9.1 or newer), entirely by reflection, so StayPutVR loads and
    /// shocks for damage without it. Through it StayPutVR uses CustomAvatars' existing network sync
    /// rather than a carrier of its own: <c>NetSync.TrySendExtension</c>, the
    /// <c>NetSync.ExtensionReceived</c> event, <c>NetSync.ExtensionPeers</c> (players who completed
    /// the handshake) and <c>NetSync.TryGetPeerPoints</c> (a player's head and hand bones). All of
    /// CustomAvatars' rules apply to what goes out: nothing in the hub, only when every other
    /// player in the session has the mod, its rate limits.
    ///
    /// Without CustomAvatars, or with an older one, every lookup fails and biting is simply
    /// unavailable, with the reason on the panel and in the log.
    /// </summary>
    public static class AvatarLink
    {
        private delegate bool PointsFn(int host, out Vector3 head, out Vector3 left, out Vector3 right);

        private static MethodInfo _trySend;
        private static Action<List<int>> _peers;
        private static PointsFn _points;
        private static double _retryAt;
        private static bool _ready;
        public static int Everyone { get; private set; } = int.MinValue;
        public static string Why { get; private set; } = "not looked for yet";
        public static bool Ready => _ready;

        /// <summary>(from host, data) for StayPutVR's channel. Main thread.</summary>
        public static event Action<int, byte[]> Received;

        public static bool Resolve(double now)
        {
            if (_ready) return true;
            if (now < _retryAt) return false;
            _retryAt = now + 3;
            try
            {
                Assembly asm = null;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) if (a.GetName().Name == "CustomAvatars") { asm = a; break; }
                if (asm == null) { Why = "CustomAvatars is not installed (biting uses its network sync and face tracking)"; return false; }
                var t = asm.GetType("CustomAvatars.Net.NetSync");
                var ev = t?.GetEvent("ExtensionReceived", BindingFlags.Public | BindingFlags.Static);
                var send = t?.GetMethod("TrySendExtension", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(byte), typeof(int), typeof(byte[]), typeof(string).MakeByRefType() }, null);
                var peers = t?.GetMethod("ExtensionPeers", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(List<int>) }, null);
                var points = t?.GetMethod("TryGetPeerPoints", BindingFlags.Public | BindingFlags.Static);
                var everyone = t?.GetField("ExtensionEveryone", BindingFlags.Public | BindingFlags.Static);
                if (ev == null || send == null || peers == null || points == null)
                { Why = $"CustomAvatars {asm.GetName().Version} has no extension channel; biting needs CustomAvatars 0.9.1 or newer"; return false; }
                _peers = (Action<List<int>>)Delegate.CreateDelegate(typeof(Action<List<int>>), peers);
                _points = (PointsFn)Delegate.CreateDelegate(typeof(PointsFn), points);
                _trySend = send;
                if (everyone != null) Everyone = (int)everyone.GetValue(null);
                ev.AddEventHandler(null, new Action<int, byte, byte[]>(OnExtension));
                _ready = true;
                Why = "";
                ShockLog.Headline($"Linked to CustomAvatars {asm.GetName().Version}: bites travel on its network sync (extension channel {Bite.BiteWire.Channel}).");
                return true;
            }
            catch (Exception e) { Why = $"linking to CustomAvatars threw {e.GetType().Name}: {e.Message}"; return false; }
        }

        private static void OnExtension(int from, byte channel, byte[] data)
        {
            if (channel != Bite.BiteWire.Channel) return;
            try { Received?.Invoke(from, data); }
            catch (Exception e) { ShockLog.Line($"a bite message from {Tag(from)} could not be handled: {e.GetType().Name}: {e.Message}"); }
        }

        public static bool Send(int toHost, byte[] data, out string why)
        {
            why = Why;
            if (!_ready) return false;
            try
            {
                var args = new object[] { Bite.BiteWire.Channel, toHost, data, null };
                var ok = (bool)_trySend.Invoke(null, args);
                why = args[3] as string ?? "";
                return ok;
            }
            catch (Exception e) { why = $"{e.GetType().Name}: {e.Message}"; return false; }
        }

        public static void Peers(List<int> into)
        {
            into.Clear();
            if (!_ready) return;
            try { _peers(into); } catch { into.Clear(); }
        }

        public static bool Points(int host, out Vector3 head, out Vector3 left, out Vector3 right)
        {
            head = left = right = default;
            if (!_ready) return false;
            try { return _points(host, out head, out left, out right); } catch { return false; }
        }

        /// <summary>The same short, non-reversible tag CustomAvatars logs for a host.</summary>
        public static string Tag(int host)
        {
            using var sha = SHA256.Create();
            return "#" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes("host" + host)), 0, 4).Replace("-", "").ToLowerInvariant();
        }
    }
}
