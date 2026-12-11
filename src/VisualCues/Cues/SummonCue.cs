using System;
using System.Collections.Generic;
using UnityEngine;
using VisualCues.Game;
using VisualCues.Hud;
using VisualCues.Net;

namespace VisualCues.Cues
{
    /// <summary>
    /// The call, ported from the DoE mod's summon. Sending: a double click of a thumbstick (or
    /// Ctrl+Shift+2) sends one packet with your head position and your in-game name, buzzes the hand that
    /// clicked, and flashes "Call sent" (or why nobody could be called). Receiving: a marker to
    /// the caller with their name and distance for <c>call_duration_seconds</c>, refreshed by
    /// every new call, however near the caller is (0.1.0 hid a call at once when the caller
    /// was within 6 m and you faced them; the headset test asked for every call to show). Each
    /// call also flashes "&lt;name&gt; calls you". <c>call_clear_meters</c> above 0 brings the
    /// early clearing back.
    ///
    /// The marker follows the caller's live head: CustomAvatars' view of their body when it has
    /// one (<c>NetSync.TryGetPeerPoints</c>), otherwise the head of the teammate standing nearest
    /// the position in the call, otherwise that position.
    /// </summary>
    public static class SummonCue
    {
        private sealed class Entry
        {
            public int Host;
            public string Name;
            public Transform Head;
            public Vector3 LastPos;
            public float Started, Until;
            public bool Fake;
        }

        private static readonly List<Entry> Entries = new List<Entry>();
        private static float _lastSentAt = -100f;
        public static int Sent { get; private set; }
        public static int Received { get; private set; }

        public static void Init()
        {
            Controls.StickPress.Pressed += stick => Fire(stick);
            CueNet.CallReceived += OnRemote;
        }

        /// <summary>Send the call. <paramref name="source"/> is "left", "right" or "key".</summary>
        public static void Fire(string source)
        {
            if (!Settings.Enabled || !Settings.Call) return;
            var now = Clock.Now;
            if (now - _lastSentAt < Settings.CallCooldownSeconds) { CueLog.Line($"call from {source} ignored: inside call_cooldown_seconds"); return; }
            _lastSentAt = now;

            var head = GameRefs.HeadValid ? GameRefs.HeadPosition : Vector3.zero;
            var name = GameRefs.LocalName;
            var ok = CueNet.SendCall(head, name, out var why);
            if (ok) Sent++;
            CueLog.Headline(ok ? $"Call sent ({source} stick) from {Interop.Vec(head)} as \"{name}\" to {CueNet.PeerCount} VisualCues player(s)." : $"Call from {source} NOT sent: {why}");

            if (Settings.CallSentFlash || !ok) CueHud.Flash(ok ? "Call sent" : "Nobody to call", ok ? CueHud.SummonColor : Color.gray, ok ? 1.2f : 2f, small: true);
            if (ok && Settings.CallHaptics && source != "key")
            {
                try { Controls.OpenVrInput.Pulse(source, 0.15f, 160f, 0.8f); }
                catch (Exception e) { CueLog.Line($"haptics unavailable: {e.GetType().Name}"); }
            }
        }

        private static void OnRemote(int host, string name, string version, Vector3 pos)
        {
            if (!Settings.Enabled || !Settings.Call) return;
            Received++;
            if (string.IsNullOrEmpty(name)) name = "Teammate";
            var dist = GameRefs.HeadValid ? Vector3.Distance(GameRefs.HeadPosition, pos) : -1f;
            CueLog.Headline($"Call received from {CueNet.Tag(host)} \"{name}\" (VisualCues {version}), {dist:0.0} m away{(Settings.CallShowIncoming ? "" : "; not shown (call_show_incoming = off)")}.");
            if (version != Core.Version) CueLog.Line($"the caller runs VisualCues {version}, this is {Core.Version}; the call still works");
            if (!Settings.CallShowIncoming) return;
            Show(host, name, pos, fake: false);
            CueHud.Flash($"{name} calls you", CueHud.SummonColor, 2.5f);
        }

        private static void Show(int host, string name, Vector3 pos, bool fake)
        {
            var now = Clock.Now;
            var entry = Entries.Find(e => e.Host == host && e.Fake == fake);
            var fresh = entry == null;
            if (fresh) { entry = new Entry { Host = host, Fake = fake }; Entries.Add(entry); }
            entry.Name = name;
            entry.LastPos = pos;
            entry.Started = now;   // restart the pulse on every call
            entry.Until = now + Settings.CallDurationSeconds;
            if (!fake) entry.Head = NearestTeammateHead(pos);
        }

        /// <summary>Ctrl+Shift+3: a call from nobody, 8 m behind you, to check the marker and the dismissal alone.</summary>
        public static void FakeIncoming()
        {
            if (!GameRefs.HeadValid) { CueLog.Headline("Fake call: no head position yet."); return; }
            var back = -GameRefs.HeadForward; back.y = 0f;
            if (back.sqrMagnitude < 0.01f) back = Vector3.back;
            var pos = GameRefs.HeadPosition + back.normalized * 8f;
            CueLog.Headline($"Fake incoming call placed 8 m behind you at {Interop.Vec(pos)}. {(Settings.CallClearMeters > 0 ? $"Turn and walk to it: it goes away within {Settings.CallClearMeters:0} m while you face it." : "It stays for call_duration_seconds.")}");
            Show(-1, "Test call", pos, fake: true);
        }

        private static Transform NearestTeammateHead(Vector3 pos)
        {
            Transform best = null;
            var bestD = 6f;
            foreach (var t in GameRefs.Teammates)
            {
                if (t.IsAI || !Interop.Alive(t.Head)) continue;
                try
                {
                    var d = Vector3.Distance(t.Head.position, pos);
                    if (d < bestD) { bestD = d; best = t.Head; }
                }
                catch { }
            }
            return best;
        }

        public static void Tick()
        {
            if (Entries.Count == 0) return;
            var now = Clock.Now;
            for (var i = Entries.Count - 1; i >= 0; i--)
            {
                var e = Entries[i];
                if (now >= e.Until || !Settings.Call || !Settings.Enabled) { Entries.RemoveAt(i); continue; }
                if (!e.Fake)
                {
                    if (CueNet.PeerHead(e.Host, out var h)) e.LastPos = h;
                    else if (Interop.Alive(e.Head)) { try { e.LastPos = e.Head.position; } catch { e.Head = null; } }
                }
                if (ReachedCaller(e.LastPos))
                {
                    CueLog.Line($"call from \"{e.Name}\" cleared: within {Settings.CallClearMeters:0} m and facing them");
                    Entries.RemoveAt(i);
                    continue;
                }
                CueHud.Submit(new CueHud.Cue
                {
                    Key = $"call:{e.Host}:{e.Fake}",
                    World = e.LastPos,
                    Label = ShortName(e.Name),
                    Color = CueHud.SummonColor,
                    Started = e.Started,
                    Until = e.Until,
                    Priority = 100,
                    ShowInView = Settings.CallInViewMarker,
                });
            }
        }

        /// <summary>The caller's name as the arc's one word: the first word, at most 12 letters.</summary>
        private static string ShortName(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return "CALL";
            var sp = name.IndexOf(' ');
            if (sp > 0) name = name.Substring(0, sp);
            return name.Length > 12 ? name.Substring(0, 12) : name;
        }

        private static bool ReachedCaller(Vector3 callerHead)
        {
            var limit = Settings.CallClearMeters;
            if (limit <= 0f || !GameRefs.HeadValid) return false;
            var dir = callerHead - GameRefs.HeadPosition;
            if (dir.magnitude > limit) return false;
            dir.y = 0f;
            var fwd = GameRefs.HeadForward; fwd.y = 0f;
            if (dir.sqrMagnitude < 0.01f || fwd.sqrMagnitude < 0.01f) return true;
            return Vector3.Angle(fwd, dir) <= Settings.CallFacingAngle;
        }

        public static void Clear(string why)
        {
            if (Entries.Count > 0) CueLog.Line($"dropping {Entries.Count} call marker(s): {why}");
            Entries.Clear();
        }

        public static string Describe() => $"calls sent {Sent}, received {Received}, showing {Entries.Count}";
    }
}
