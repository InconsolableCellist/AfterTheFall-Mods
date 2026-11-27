using System;
using System.Collections.Generic;
using StayPutVR.Net;
using StayPutVR.Trigger;
using UnityEngine;

namespace StayPutVR.Bite
{
    /// <summary>
    /// Biting, both ends of it, over CustomAvatars' extension channel (<see cref="AvatarLink"/>).
    ///
    /// <b>Consent.</b> Every client with StayPutVR tells the other players whether it accepts bites
    /// (bite_victim on and armed): when the players with the mod change, when the answer changes,
    /// and every ten seconds, since the channel is unreliable. A bite is sent only to a player whose
    /// last presence said yes, addressed to that player alone. The bitten client checks again (armed,
    /// bite_victim, its own bite ceiling, the shock cooldown) before its own device fires, through
    /// the same policy and log as a hit. A player without StayPutVR is never sent a bite, and
    /// CustomAvatars itself only sends while every other player in the session has it.
    ///
    /// <b>A bite only fires the bitten player's device.</b> It does not damage anyone: the game's
    /// health is the host's, and nothing gameplay-affecting goes over the network.
    ///
    /// <b>As the biter:</b> a chomp from <see cref="ChompDetector"/> with a willing player's head or
    /// hand in reach of your head (<see cref="BiteReach"/>) sends one bite. Nothing happens on your
    /// own device.
    /// </summary>
    public static class BiteSense
    {
        private const float SendGapSeconds = 3f;

        private static readonly ChompDetector Jaw = new ChompDetector();
        private static readonly BiteRoster Roster = new BiteRoster();
        private static readonly List<int> Peers = new List<int>();
        private static double _nextSecond, _lastSent = -1e9;
        private static ushort _seq;
        private static bool _subscribed;
        private static string _lastRefusal = "";

        public static int Sent { get; private set; }
        public static int Missed { get; private set; }
        public static int Received { get; private set; }
        public static string LastOutcome { get; private set; } = "";
        public static ChompDetector Detector => Jaw;
        public static int Bitable => Roster.Bitable(Clock.Now);
        public static int ModPeers => Roster.Peers.Count;

        private static bool WeAccept => Settings.Current.BiteVictim && ShockPolicy.Armed;

        /// <summary>Why biting is not available, or null when it is.</summary>
        public static string Unavailable
        {
            get
            {
                if (!AvatarLink.Ready) return AvatarLink.Why;
                if (Settings.Current.Bite && FaceLink.Param == null) return FaceLink.Why;
                return null;
            }
        }

        public static void Tick(double now)
        {
            var s = Settings.Current;
            if (!s.Bite && !s.BiteVictim) return;
            if (!AvatarLink.Resolve(now)) return;
            if (!_subscribed) { AvatarLink.Received += OnMessage; _subscribed = true; }

            if (now >= _nextSecond)
            {
                _nextSecond = now + 1;
                AvatarLink.Peers(Peers);
                if (Roster.Refresh(Peers, WeAccept, now, out var why))
                {
                    var accept = WeAccept;
                    if (AvatarLink.Send(AvatarLink.Everyone, BiteWire.Presence(accept), out var sendWhy))
                    {
                        Roster.Advertised(accept, now);
                        if (why != "heartbeat") ShockLog.Line($"bite presence sent ({why}): you {(accept ? "accept" : "do not accept")} bites");
                    }
                    else if (sendWhy != _lastRefusal) { _lastRefusal = sendWhy; ShockLog.Line($"bite presence not sent ({why}): {sendWhy}"); }
                }
            }

            if (!s.Bite) return;
            if (!FaceLink.TryJaw(now, out var jaw)) { Jaw.Lost(); return; }
            if (!Jaw.Feed(now, jaw)) return;
            ShockLog.Line($"chomp #{Jaw.Chomps}: open {Jaw.LastHeld:0.00} s to {Jaw.LastPeak:0.00}, shut in {Jaw.LastSnap:0.00} s");
            Chomp(now);
        }

        private static void Chomp(double now)
        {
            if (now - _lastSent < SendGapSeconds) { Outcome($"chomp ignored: less than {SendGapSeconds:0} s after the last bite"); return; }
            if (Roster.Bitable(now) == 0) { Missed++; Outcome("chomp with no target: nobody here accepts bites"); return; }
            Transform head;
            try { var cam = Camera.main; head = cam != null ? cam.transform : null; } catch { head = null; }
            if (head == null) { Missed++; Outcome("chomp with no target: no main camera"); return; }
            var hp = head.position;
            var fw = head.forward;

            var best = int.MinValue;
            var bestFlat = float.MaxValue;
            var refused = "nobody in reach";
            var refusedFlat = float.MaxValue;
            foreach (var host in Peers)
            {
                if (!Roster.Accepts(host, now)) continue;
                if (!AvatarLink.Points(host, out var h, out var l, out var r)) { if (refusedFlat == float.MaxValue) refused = $"{AvatarLink.Tag(host)}: body not found yet"; continue; }
                foreach (var p in new[] { h, l, r })
                {
                    var why = BiteReach.Test(hp.x, hp.y, hp.z, fw.x, fw.z, p.x, p.y, p.z, out var flat);
                    if (why == null) { if (flat < bestFlat) { bestFlat = flat; best = host; } }
                    else if (flat < refusedFlat) { refusedFlat = flat; refused = $"{AvatarLink.Tag(host)} is {why}"; }
                }
            }
            if (best == int.MinValue) { Missed++; Outcome($"chomp with no target: {refused}"); return; }
            if (AvatarLink.Send(best, BiteWire.Bite(++_seq), out var sendWhy))
            {
                Sent++;
                _lastSent = now;
                Outcome($"bit {AvatarLink.Tag(best)} at {bestFlat:0.00} m", headline: true);
            }
            else { Missed++; Outcome($"bite to {AvatarLink.Tag(best)} not sent: {sendWhy}"); }
        }

        private static void Outcome(string text, bool headline = false)
        {
            LastOutcome = text;
            if (headline) ShockLog.Headline(text); else ShockLog.Line(text);
        }

        private static void OnMessage(int from, byte[] data)
        {
            var now = Clock.Now;
            switch (BiteWire.Read(data, out var accepts, out var seq))
            {
                case BiteWire.Kind.Presence:
                    var known = Roster.Peers.TryGetValue(from, out var before);
                    var was = known && before.Accepts;
                    Roster.OnPresence(from, accepts, now);
                    if (!known || was != accepts) ShockLog.Line($"player {AvatarLink.Tag(from)} runs StayPutVR and {(accepts ? "accepts" : "does not accept")} bites");
                    break;
                case BiteWire.Kind.Bite:
                    Received++;
                    ShockPolicy.OnBite($"player {AvatarLink.Tag(from)} (bite {seq})");
                    break;
                default:
                    ShockLog.Line($"a message on StayPutVR's channel from {AvatarLink.Tag(from)} is not one this version reads ({data?.Length ?? 0} bytes); dropped");
                    break;
            }
        }

        public static void OnScene() => Roster.Clear();

        public static string Describe() => $"chomps {Jaw.Chomps}, bites sent {Sent}, chomps with no target {Missed}, bites received {Received}; link: {(AvatarLink.Ready ? "CustomAvatars" : AvatarLink.Why)}";
    }
}
