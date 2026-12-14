using System;
using System.Collections.Generic;
using Il2CppVertigo.Snowbreed.Client;
using UnityEngine;
using VisualCues.Game;
using VisualCues.Hud;

namespace VisualCues.Cues
{
    /// <summary>
    /// A teammate goes down. The game plays their cry and a downed sound; the revive prompt is
    /// only visible near them. Four times a second each remote player's
    /// <c>ClientSnowbreedPlayerHealthModule.IsDowned</c> is read (AI companions included: they
    /// go down too). No patch: the downed state is replicated to every client.
    ///
    /// 0.1.0 put a large pulsing marker on the downed teammate until they were up. The headset
    /// test on 2026-12-10 found it distracting and more than a hearing player gets (it gave away
    /// where they fell), so now a teammate going down is one small line of text, "&lt;name&gt;
    /// is down", with no direction. It waits a second and is skipped when the game's own
    /// killfeed (<c>KillfeedHudControllerBehaviour.HandlePawnDownedEvent</c> feeds it) is
    /// already showing an entry with that name.
    /// </summary>
    public static class TeamCue
    {
        private sealed class State
        {
            public bool Downed;
            public float Since;
            public bool Pending;
            public string Name;
        }

        private static readonly Dictionary<IntPtr, State> States = new Dictionary<IntPtr, State>();
        private static float _next;
        private const float Wait = 1f;
        public static int Shown { get; private set; }
        public static int Skipped { get; private set; }

        public static void Tick()
        {
            var now = Clock.Now;
            if (now < _next) return;
            _next = now + 0.25f;
            foreach (var t in GameRefs.Teammates)
            {
                bool down;
                try { down = t.Pawn.ClientSnowbreedPlayerHealthModule?.IsDowned ?? false; } catch { continue; }
                if (!States.TryGetValue(t.Ptr, out var s)) { s = new State { Downed = down, Since = now }; States[t.Ptr] = s; continue; }
                if (down == s.Downed) continue;
                s.Downed = down; s.Since = now; s.Name = Who(t);
                s.Pending = down;
                if (down) CueLog.Line($"teammate \"{s.Name}\" is down");
                else CueLog.Line($"teammate \"{s.Name}\" is back up");
            }
            foreach (var s in States.Values)
            {
                if (!s.Pending || now - s.Since < Wait) continue;
                s.Pending = false;
                if (!s.Downed || !Settings.Enabled || !Settings.TeammateDowned) continue;
                if (KillfeedShows(s.Name, out var entry))
                {
                    Skipped++;
                    CueLog.Headline($"Cue teammate downed: \"{s.Name}\"; the game's killfeed already shows it (`{entry}`), no notice.");
                    continue;
                }
                Shown++;
                CueLog.Headline($"Cue teammate downed: \"{s.Name}\" is down (a small notice, no direction).");
                CueHud.Flash($"{s.Name} is down", CueHud.DownedColor, 3f, small: true);
            }
            var gone = new List<IntPtr>();
            foreach (var k in States.Keys) if (GameRefs.Teammates.Find(x => x.Ptr == k) == null) gone.Add(k);
            foreach (var k in gone) States.Remove(k);
        }

        /// <summary>An active killfeed line whose victim text contains <paramref name="name"/>.</summary>
        private static bool KillfeedShows(string name, out string entry)
        {
            entry = null;
            try
            {
                foreach (var item in UnityEngine.Object.FindObjectsOfType<KillfeedItemBehaviour>())
                {
                    if (item == null || !item.isActiveAndEnabled) continue;
                    var text = item.killedName != null ? item.killedName.text : null;
                    if (!string.IsNullOrEmpty(text) && text.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) { entry = text; return true; }
                }
            }
            catch (Exception e) { CueLog.Line($"killfeed check failed ({e.GetType().Name}); showing the notice"); }
            return false;
        }

        private static string Who(GameRefs.Teammate t) => string.IsNullOrEmpty(t.Name) ? (t.IsAI ? "Companion" : "Teammate") : t.Name;

        public static void Clear() => States.Clear();
        public static string Describe() => $"teammates downed: notices {Shown}, left to the killfeed {Skipped}";
    }
}
