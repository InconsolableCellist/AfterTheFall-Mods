using System;
using System.Collections.Generic;
using UnityEngine;
using VisualCues.Game;
using VisualCues.Hud;

namespace VisualCues.Cues
{
    /// <summary>
    /// A teammate goes down. The game plays their cry and a downed sound; the revive prompt is
    /// only visible near them. Four times a second each remote player's
    /// <c>ClientSnowbreedPlayerHealthModule.IsDowned</c> is read (AI companions included: they
    /// go down too); a teammate who is down gets a white X-marked marker with their name until
    /// they are back up or gone. No patch: the downed state is replicated to every client.
    /// </summary>
    public static class TeamCue
    {
        private sealed class State
        {
            public bool Downed;
            public float Since;
        }

        private static readonly Dictionary<IntPtr, State> States = new Dictionary<IntPtr, State>();
        private static float _next;
        public static int Shown { get; private set; }

        public static void Tick()
        {
            var now = Clock.Now;
            if (now >= _next)
            {
                _next = now + 0.25f;
                foreach (var t in GameRefs.Teammates)
                {
                    bool down;
                    try { down = t.Pawn.ClientSnowbreedPlayerHealthModule?.IsDowned ?? false; } catch { continue; }
                    if (!States.TryGetValue(t.Ptr, out var s)) { s = new State { Downed = down, Since = now }; States[t.Ptr] = s; continue; }
                    if (down == s.Downed) continue;
                    s.Downed = down; s.Since = now;
                    var where = Interop.Alive(t.Head) ? $"{Vector3.Distance(GameRefs.HeadPosition, t.Head.position):0} m, {NoiseCue.Bearing(t.Head.position)}" : "position unknown";
                    if (down) { Shown++; CueLog.Headline($"Cue teammate downed: \"{Who(t)}\", {where}."); }
                    else CueLog.Line($"teammate \"{Who(t)}\" is back up");
                }
                var gone = new List<IntPtr>();
                foreach (var k in States.Keys) if (GameRefs.Teammates.Find(x => x.Ptr == k) == null) gone.Add(k);
                foreach (var k in gone) States.Remove(k);
            }

            if (!Settings.Enabled || !Settings.TeammateDowned) return;
            foreach (var t in GameRefs.Teammates)
            {
                if (!States.TryGetValue(t.Ptr, out var s) || !s.Downed || !Interop.Alive(t.Head)) continue;
                Vector3 pos;
                try { pos = t.Head.position; } catch { continue; }
                CueHud.Submit(new CueHud.Cue
                {
                    Key = $"down:{t.Ptr}",
                    World = pos,
                    Label = $"DOWN {Who(t)}",
                    Color = CueHud.DownedColor,
                    Started = s.Since,
                    Until = now + 1f,
                    Priority = 90,
                    Shape = CueHud.CueShape.Cross,
                    Urgent = true,
                });
            }
        }

        private static string Who(GameRefs.Teammate t) => string.IsNullOrEmpty(t.Name) ? (t.IsAI ? "companion" : "teammate") : t.Name;

        public static void Clear() => States.Clear();
        public static string Describe() => $"teammates downed seen {Shown}";
    }
}
