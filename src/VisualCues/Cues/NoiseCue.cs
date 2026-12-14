using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppVertigo.Snowbreed.Shared;
using Il2CppVertigo.Snowbreed.Zombies;
using UnityEngine;
using VisualCues.Game;
using VisualCues.Hud;

namespace VisualCues.Cues
{
    /// <summary>
    /// The noise cue, ported from the DoE mod: a marker toward every nearby enemy that just made
    /// a sound you could not see. Two sources, both local (every client plays every enemy's
    /// sounds):
    ///
    ///  - <c>ZombieVoiceAudio.PlayVoice(EZombieVoiceBehaviour)</c>, every enemy voice: idle
    ///    moans, taunts, the shout when it notices you (<c>Aggro</c>), the shout before an attack
    ///    (<c>AttackTelegraph</c>, <c>SpecialAttackPerform</c>), feeding, and <c>Announce</c>, the
    ///    roar a special enemy gives when it arrives. The voice object is matched to its enemy
    ///    through <see cref="EnemyTracker"/>; the behaviour (ALERT, ATTACK, ROAR) goes to the
    ///    log only.
    ///  - every positioned sound the game plays (<see cref="SoundHook"/>), put down to the
    ///    nearest enemy within <c>noise_attribute_radius</c> unless you are closer to it (your
    ///    own gun, footsteps, hands). That is the DoE mod's AudioManager.PlaySoundAt source; it
    ///    covers footsteps and attack sounds.
    ///
    /// 0.3.0, for a player who can see fine and only cannot hear: nothing at all for an enemy in
    /// view (<c>view_angle</c> left or right, <see cref="CueHud.InView"/>), whether you can see
    /// it, it is behind a wall or on the ceiling. Enemies outside it are grouped by direction
    /// (45-degree sectors, <see cref="ViewMath.Sector"/>) into one slim arc per direction, and
    /// only the <c>noise_max_markers</c> (1 to 3) nearest directions show. The arc has no text:
    /// orange, red when its nearest enemy is within <c>noise_urgent_meters</c>, and pulsing
    /// while that enemy is close or closing in (its distance shrank by a metre in half a
    /// second). Turning to look dismisses the arc; one that goes quiet fades after
    /// <c>noise_duration_seconds</c>; one up for <c>noise_max_seconds</c> fades anyway and that
    /// enemy is left alone for <c>noise_repeat_seconds</c>. 0.2.0 drew a circle and a label on
    /// each enemy, up to eight, and the second headset session found that far too much.
    /// </summary>
    public static class NoiseCue
    {
        private sealed class Entry
        {
            public uint Key;
            public EnemyTracker.Enemy Enemy;
            public Vector3 Pos;
            public float Started, Until, LastReport, LastSeenCheck, LastDistAt;
            public string Kind, Label;
            public float Dist, LastDist;
            public bool Closing, Big, Shout;
        }

        private static readonly Dictionary<uint, Entry> Entries = new Dictionary<uint, Entry>();
        private static readonly Dictionary<uint, float> Suppressed = new Dictionary<uint, float>();
        private static readonly List<Entry> Scratch = new List<Entry>();
        private static readonly List<uint> ScratchKeys = new List<uint>();
        public static int Reports { get; private set; }
        public static int Shown { get; private set; }
        public static int Voices { get; private set; }

        public static void Install()
        {
            Hooks.Patch(Hooks.Exact(typeof(ZombieVoiceAudio), "PlayVoice", typeof(EZombieVoiceBehaviour)),
                null, Hooks.Of(typeof(NoiseCue), nameof(VoicePostfix)), "ZombieVoiceAudio.PlayVoice(EZombieVoiceBehaviour)");
        }

        private static int _quiet;
        private static void Quiet(string where, Exception e)
        {
            if (_quiet++ < 5) CueLog.Headline($"Noise cue {where} threw: {e.GetType().Name}: {e.Message}");
        }

        // ---- the voice hook: never throw out of here, it runs inside the game's audio path.

        private static void VoicePostfix(ZombieVoiceAudio __instance, EZombieVoiceBehaviour __0)
        {
            try
            {
                if (!Core.OnMainThread || !Settings.Enabled || !GameRefs.HeadValid) return;
                Voices++;
                var behaviour = __0;
                var enemy = EnemyTracker.ByVoiceAudio(__instance.Pointer);
                Vector3 origin;
                if (enemy != null) origin = enemy.Head;
                else
                {
                    try { origin = __instance.VoiceOrigin; } catch { return; }
                    enemy = EnemyTracker.Nearest(origin, 2.5f, out _);
                }
                if (behaviour == EZombieVoiceBehaviour.Announce && enemy != null) SwarmCue.OnRoar(enemy);
                if (!Settings.NoiseVoices || !Settings.Noise || enemy == null) return;
                if (behaviour == EZombieVoiceBehaviour.Death) return;
                string label = behaviour switch
                {
                    EZombieVoiceBehaviour.Aggro => "ALERT",
                    EZombieVoiceBehaviour.AttackTelegraph => "ATTACK",
                    EZombieVoiceBehaviour.SpecialAttackPerform => "ATTACK",
                    EZombieVoiceBehaviour.Announce => "ROAR",
                    _ => "",
                };
                Report(enemy, "voice:" + behaviour, label, false);
            }
            catch (Exception e) { Quiet("PlayVoice", e); }
        }

        /// <summary>From <see cref="SoundHook"/>: a positioned sound near the player. True when it was put down to an enemy.</summary>
        public static bool OnPositionedSound(Vector3 pos, string path, out string decision)
        {
            decision = "";
            var enemy = EnemyTracker.Nearest(pos, Settings.NoiseAttributeRadius, out var d);
            var mine = GameRefs.DistanceToLocalPlayer(pos);
            if (enemy == null) { decision = "no enemy within radius"; return false; }
            if (mine < d) { decision = $"enemy {enemy.Key} at {d:0.0} m but you are closer ({mine:0.0} m)"; return false; }
            decision = $"ENEMY {enemy.Key} at {d:0.0} m";
            if (Settings.NoiseSounds && Settings.Noise && Settings.Enabled) Report(enemy, "sound", "", false);
            return true;
        }

        // ---- reports ----------------------------------------------------------------------

        /// <summary>An enemy made a noise. <paramref name="force"/> skips the seen test (the test key).</summary>
        public static void Report(EnemyTracker.Enemy enemy, string kind, string label, bool force)
        {
            if (!Settings.Enabled || !Settings.Noise || enemy == null || !GameRefs.HeadValid) return;
            var head = GameRefs.HeadPosition;
            var dist = Vector3.Distance(head, enemy.Head);
            if (dist > Settings.NoiseRangeMeters && !force) return;

            var key = enemy.Key;
            var now = Clock.Now;
            if (!force && Suppressed.TryGetValue(key, out var allowedAt))
            {
                if (now < allowedAt) return;
                Suppressed.Remove(key);
            }
            Entries.TryGetValue(key, out var e);
            if (e != null && now - e.LastReport < 0.2f && string.IsNullOrEmpty(label))
            {
                e.Until = now + Settings.NoiseDurationSeconds;
                return;
            }
            Reports++;

            if (!force && CueHud.InView(enemy.Head))
            {
                if (e != null) Entries.Remove(key);
                return;
            }

            var big = enemy.Special;
            var name = EnemyTracker.Label(enemy);
            if (e == null)
            {
                e = new Entry { Key = key, Started = now, LastDist = dist, LastDistAt = now };
                Entries[key] = e;
                Shown++;
                CueLog.Line($"cue noise: {kind} from enemy {key}{(name.Length > 0 ? " " + name : "")}, {dist:0.0} m, {Bearing(enemy.Head)}");
            }
            else if (!string.IsNullOrEmpty(label) && label != e.Label)
            {
                CueLog.Line($"cue noise: {kind} from enemy {key}{(name.Length > 0 ? " " + name : "")}, {dist:0.0} m, {Bearing(enemy.Head)} (now {label})");
            }
            e.Enemy = enemy; e.Pos = enemy.Head; e.Dist = dist; e.Kind = kind; e.LastReport = now; e.LastSeenCheck = now;
            e.Big = big;
            if (!string.IsNullOrEmpty(label)) { e.Label = label; e.Shout = true; }
            e.Until = now + Settings.NoiseDurationSeconds;
        }

        /// <summary>"ahead", "left", "behind right" and so on, for the log: where the sound is relative to where you look.</summary>
        /// <summary>"behind-left" and so on, without the degrees, for a text notice.</summary>
        public static string BearingWord(Vector3 target)
        {
            var b = Bearing(target);
            var cut = b.IndexOf(" (", StringComparison.Ordinal);
            return cut > 0 ? b.Substring(0, cut) : b;
        }

        public static string Bearing(Vector3 target)
        {
            if (!GameRefs.HeadValid) return "direction unknown";
            var dir = target - GameRefs.HeadPosition; dir.y = 0f;
            var fwd = GameRefs.HeadForward; fwd.y = 0f;
            if (dir.sqrMagnitude < 0.01f || fwd.sqrMagnitude < 0.01f) return "right here";
            var a = Vector3.SignedAngle(fwd, dir, Vector3.up);
            var side = a < 0 ? "left" : "right";
            var abs = Mathf.Abs(a);
            var where = abs < 30f ? "ahead" : abs < 70f ? $"ahead-{side}" : abs < 110f ? side : abs < 150f ? $"behind-{side}" : "behind";
            return $"{where} ({a:0} deg)";
        }

        // ---- per frame --------------------------------------------------------------------

        public static void Tick()
        {
            if (Entries.Count == 0 && Suppressed.Count == 0) return;
            var now = Clock.Now;
            Scratch.Clear();
            var maxLife = Settings.NoiseMaxSeconds;
            foreach (var e in Entries.Values)
            {
                if (now >= e.Until || !Settings.Noise || !Settings.Enabled) { Scratch.Add(e); continue; }
                if (maxLife > 0f && now - e.Started >= maxLife)
                {
                    Suppressed[e.Key] = now + Settings.NoiseRepeatSeconds;
                    Scratch.Add(e);
                    continue;
                }
                if (e.Enemy == null || !e.Enemy.Alive || EnemyTracker.Find(e.Key) == null) { Scratch.Add(e); continue; }
                e.Pos = e.Enemy.Head;
                if (GameRefs.HeadValid)
                {
                    e.Dist = Vector3.Distance(GameRefs.HeadPosition, e.Pos);
                    if (now - e.LastDistAt >= 0.5f)
                    {
                        e.Closing = e.LastDist - e.Dist >= 1f;
                        e.LastDist = e.Dist;
                        e.LastDistAt = now;
                    }
                    if (now - e.LastSeenCheck > 0.15f)
                    {
                        e.LastSeenCheck = now;
                        if (CueHud.InView(e.Pos)) { Scratch.Add(e); continue; }
                    }
                }
            }
            foreach (var dead in Scratch) Entries.Remove(dead.Key);
            if (Suppressed.Count > 0)
            {
                ScratchKeys.Clear();
                foreach (var kv in Suppressed) if (now >= kv.Value) ScratchKeys.Add(kv.Key);
                foreach (var k in ScratchKeys) Suppressed.Remove(k);
            }
            if (Entries.Count == 0) return;

            // One arc per direction: the nearest enemy in each sector leads it.
            Directions.Clear();
            foreach (var e in Entries.Values)
            {
                var b = CueHud.Bearing(GameRefs.HeadPosition, GameRefs.HeadFlatForward, e.Pos, out _);
                var sector = ViewMath.Sector(b);
                if (!Directions.TryGetValue(sector, out var d))
                {
                    d = new Direction { Sector = sector, Nearest = e, Started = e.Started, Until = e.Until };
                    Directions[sector] = d;
                }
                if (e.Dist < d.Nearest.Dist) d.Nearest = e;
                d.Started = Mathf.Min(d.Started, e.Started);
                d.Until = Mathf.Max(d.Until, e.Until);
                d.Closing |= e.Closing;
            }
            Ordered.Clear();
            Ordered.AddRange(Directions.Values);
            Ordered.Sort((a, b) => a.Nearest.Dist.CompareTo(b.Nearest.Dist));
            var urgentAt = Settings.NoiseUrgentMeters;
            for (var i = 0; i < Ordered.Count && i < Settings.NoiseMaxMarkers; i++)
            {
                var d = Ordered[i];
                var close = urgentAt > 0f && d.Nearest.Dist <= urgentAt;
                if (!_sectorShown.TryGetValue(d.Sector, out var shownUntil) || now >= shownUntil)
                    CueLog.Line($"noise arc {ViewMath.SectorWord(d.Sector)}: nearest enemy {d.Nearest.Key} at {d.Nearest.Dist:0.0} m{(close ? ", close" : "")}{(d.Closing ? ", closing" : "")}");
                _sectorShown[d.Sector] = d.Until;
                CueHud.Submit(new CueHud.Cue
                {
                    Key = $"noise:{d.Sector}",
                    World = d.Nearest.Pos,
                    Label = "",
                    Color = close ? CueHud.UrgentColor : CueHud.NoiseColor,
                    Started = d.Started,
                    Until = d.Until,
                    Priority = close ? 55 : 50,
                    Urgent = close || d.Closing,
                });
            }
        }

        private sealed class Direction
        {
            public int Sector;
            public Entry Nearest;
            public float Started, Until;
            public bool Closing;
        }
        private static readonly Dictionary<int, Direction> Directions = new Dictionary<int, Direction>();
        private static readonly List<Direction> Ordered = new List<Direction>();
        private static readonly Dictionary<int, float> _sectorShown = new Dictionary<int, float>();

        /// <summary>Ctrl+Shift+1: mark the nearest enemy outside your view (in view nothing is drawn), to check the HUD without a fight.</summary>
        public static bool Test()
        {
            if (!GameRefs.HeadValid) return false;
            EnemyTracker.Enemy best = null; var bestD = float.MaxValue;
            foreach (var e in EnemyTracker.List)
            {
                if (CueHud.InView(e.Head)) continue;
                var d = Vector3.Distance(GameRefs.HeadPosition, e.Head);
                if (d < bestD) { bestD = d; best = e; }
            }
            if (best == null) return false;
            CueLog.Headline($"Test cue: marking enemy {best.Key} at {bestD:0.0} m, {Bearing(best.Head)}.");
            Report(best, "test", "TEST", true);
            return true;
        }

        public static void Clear(string why)
        {
            if (Entries.Count > 0) CueLog.Line($"dropping {Entries.Count} noise marker(s): {why}");
            Entries.Clear();
            Suppressed.Clear();
            _sectorShown.Clear();
        }

        public static string Describe() => $"enemy voices heard {Voices}, noise reports {Reports}, markers shown {Shown}, active {Entries.Count}";
    }
}
