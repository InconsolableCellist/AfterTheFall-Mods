using System.Collections.Generic;
using StayPutVR.Bite;
using StayPutVR.Osc;
using StayPutVR.Trigger;
using UnityEngine;

namespace StayPutVR.Hud
{
    /// <summary>
    /// A small panel in the top right of the desktop window (IMGUI draws to the desktop window
    /// only, not the headset). CustomAvatars' panel is at the top left (8, 8, 420 wide), so on a
    /// window narrower than both panels this one moves to the bottom right instead of covering it.
    /// The text is rebuilt four times a second, and each line is drawn from a GUIContent made only
    /// when its text changed, so OnGUI makes no new strings.
    /// </summary>
    public static class StatusHud
    {
        private const int Width = 440, Pad = 8, LineHeight = 19, CustomAvatarsRight = 8 + 420;

        private static readonly Color ArmedColor = new Color(1.00f, 0.40f, 0.35f);
        private static readonly Color DisarmedColor = new Color(0.75f, 0.78f, 0.82f);
        private static readonly Color TroubleColor = new Color(1.00f, 0.78f, 0.20f);

        private static readonly List<string> Shown = new List<string>();
        private static readonly List<GUIContent> Contents = new List<GUIContent>();
        private static readonly List<string> Scratch = new List<string>(12);
        private static GUIContent _empty;
        private static GUIStyle _bold;
        private static double _nextBuild = -1;
        private static Color _stateColor;
        private static Rect _rect;

        public static void Draw()
        {
            if (!Settings.Current.Panel) return;
            var now = Clock.Now;
            if (now >= _nextBuild)
            {
                _nextBuild = now + 0.25;
                Build(now);
                var h = Pad * 2 + Contents.Count * LineHeight;
                var sw = Screen.width;
                var x = sw - Width - Pad;
                var y = x < CustomAvatarsRight + Pad ? Screen.height - h - Pad : Pad;
                _rect = new Rect(x, y, Width, h);
            }
            _empty ??= new GUIContent("");
            if (_bold == null) _bold = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
            GUI.Box(_rect, _empty);
            var ly = _rect.y + Pad;
            for (var i = 0; i < Contents.Count; i++)
            {
                if (i == 1)
                {
                    var was = GUI.contentColor;
                    GUI.contentColor = _stateColor;
                    GUI.Label(new Rect(_rect.x + Pad, ly, Width - Pad * 2, LineHeight + 4), Contents[i], _bold);
                    GUI.contentColor = was;
                }
                else GUI.Label(new Rect(_rect.x + Pad, ly, Width - Pad * 2, LineHeight + 4), Contents[i]);
                ly += LineHeight;
            }
        }

        private static void Build(double now)
        {
            var l = Scratch;
            l.Clear();
            l.Add($"StayPutVR {Core.Version}");
            var armed = ShockPolicy.Armed;
            var failing = OscSender.LastFailureAt > 0f && UnityEngine.Time.unscaledTime - OscSender.LastFailureAt < 20f && OscSender.LastError.Length > 0;
            if (failing) { _stateColor = TroubleColor; l.Add("LINK TROUBLE: " + Cut(OscSender.LastError, 56)); }
            else if (!HealthHook.DamageOn) { _stateColor = TroubleColor; l.Add((armed ? "ARMED, " : "DISARMED, ") + "but no damage hook: " + Cut(HealthHook.DamageState, 40)); }
            else { _stateColor = armed ? ArmedColor : DisarmedColor; l.Add(armed ? "ARMED: zombie hits fire your device" : "DISARMED: nothing will be sent"); }
            l.Add($"App: {OscSender.TargetDescription} ({Discovery.Describe()})");
            if (Discovery.NeverAnswered) l.Add("No answer over OSC Query: OSC Query off in the app, or the app is older than 1.5.2.");
            var last = ShockPolicy.LastAt < 0 ? "nothing yet" : $"{now - ShockPolicy.LastAt:0} s ago: {Cut(ShockPolicy.Last, 52)}";
            l.Add($"Last: {last}");
            if (ShockPolicy.LastHold.Length > 0) l.Add($"Held back: {Cut(ShockPolicy.LastHold, 60)}");
            l.Add($"Sent {ShockPolicy.Fired} ({ShockPolicy.Core.ShocksThisMinute(now)} this minute), held {ShockPolicy.HeldBack}; {ShockPolicy.LimitSummary()}");
            var s = Settings.Current;
            if (s.Bite || s.BiteVictim)
            {
                var why = BiteSense.Unavailable;
                if (why != null) l.Add($"Bite: unavailable, {Cut(why, 58)}");
                else l.Add($"Bite: {(s.Bite ? $"jaw {BiteSense.Detector.Last:0.00}, " : "")}{BiteSense.Bitable} of {BiteSense.ModPeers} player(s) accept bites; sent {BiteSense.Sent}, received {BiteSense.Received}");
            }
            l.Add(OpenVrInput.Ready ? "Click both sticks: a moment disarms, 1.5 s arms." : $"Sticks: {Cut(OpenVrInput.State, 70)}");

            while (Contents.Count > l.Count) { Contents.RemoveAt(Contents.Count - 1); Shown.RemoveAt(Shown.Count - 1); }
            for (var i = 0; i < l.Count; i++)
            {
                if (i < Shown.Count) { if (Shown[i] != l[i]) { Shown[i] = l[i]; Contents[i] = new GUIContent(l[i]); } }
                else { Shown.Add(l[i]); Contents.Add(new GUIContent(l[i])); }
            }
        }

        private static string Cut(string s, int n) => s == null ? "" : s.Length <= n ? s : s.Substring(0, n - 3) + "...";
    }
}
