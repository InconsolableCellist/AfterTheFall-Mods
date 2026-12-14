using System.Collections.Generic;
using UnityEngine;
using VisualCues.Game;
using VisualCues.Hud;

namespace VisualCues.Cues
{
    /// <summary>
    /// Timed markers on a point in the world, optionally following a transform: the drawer,
    /// door and sound-rule cues. A second cue with the same key restarts the first.
    /// </summary>
    public static class PointCues
    {
        private sealed class Entry
        {
            public string Key, Label;
            public Vector3 Pos;
            public Transform Follow;
            public Color Color;
            public float Started, Until;
            public int Priority;
        }

        private static readonly List<Entry> Entries = new List<Entry>();

        public static void Add(string key, Vector3 pos, Transform follow, string label, Color color, float seconds, int priority)
        {
            var now = Clock.Now;
            var e = Entries.Find(x => x.Key == key);
            if (e == null) { e = new Entry { Key = key }; Entries.Add(e); }
            e.Pos = pos; e.Follow = follow; e.Label = label; e.Color = color; e.Priority = priority;
            e.Started = now; e.Until = now + seconds;
        }

        public static void Tick()
        {
            if (Entries.Count == 0) return;
            var now = Clock.Now;
            for (var i = Entries.Count - 1; i >= 0; i--)
            {
                var e = Entries[i];
                if (now >= e.Until || !Settings.Enabled) { Entries.RemoveAt(i); continue; }
                if (e.Follow != null)
                {
                    if (Interop.Alive(e.Follow)) { try { e.Pos = e.Follow.position; } catch { e.Follow = null; } }
                    else e.Follow = null;
                }
                CueHud.Submit(new CueHud.Cue { Key = e.Key, World = e.Pos, Label = e.Label, Color = e.Color, Started = e.Started, Until = e.Until, Priority = e.Priority });
            }
        }

        public static void Clear() => Entries.Clear();
        public static int Count => Entries.Count;
    }
}
