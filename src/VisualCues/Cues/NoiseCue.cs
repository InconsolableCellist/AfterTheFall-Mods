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
    ///    through <see cref="EnemyTracker"/>; the behaviour becomes the label (ALERT, ATTACK,
    ///    ROAR).
    ///  - every positioned sound the game plays (<see cref="SoundHook"/>), put down to the
    ///    nearest enemy within <c>noise_attribute_radius</c> unless you are closer to it (your
    ///    own gun, footsteps, hands). That is the DoE mod's AudioManager.PlaySoundAt source; it
    ///    covers footsteps and attack sounds.
    ///
    /// Distance and urgency: the label carries the distance, a marker closer than
    /// <c>noise_urgent_meters</c> turns red and keeps pulsing, and an enemy whose distance shrank
    /// by a metre or more in the last half second is labelled "closing".
    ///
    /// "Seen" is the DoE rule: inside <c>noise_facing_angle</c> of straight ahead, or inside
    /// <c>noise_seen_angle</c> with a clear ray from the eyes. Turning to look dismisses the
    /// marker; one that goes quiet fades after <c>noise_duration_seconds</c>; one up for
    /// <c>noise_max_seconds</c> fades anyway and that enemy is left alone for
    /// <c>noise_repeat_seconds</c>.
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
        private static bool _losFailed;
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

            if (!force)
            {
                var seen = IsSeen(enemy.Head, enemy);
                if (seen && !Settings.NoiseIncludeVisible)
                {
                    if (e != null) Entries.Remove(key);
                    return;
                }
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

        /// <summary>Inside the view cone, and nothing solid between the eyes and the enemy's head.</summary>
        public static bool IsSeen(Vector3 target, EnemyTracker.Enemy enemy)
        {
            var origin = GameRefs.HeadPosition;
            var dir = target - origin;
            var d = dir.magnitude;
            if (d < 0.05f) return true;
            var angle = Vector3.Angle(GameRefs.HeadForward, dir);
            if (angle > Settings.NoiseSeenAngle) return false;
            if (angle <= Settings.NoiseFacingAngle) return true;
            if (_losFailed) return true;
            try
            {
                var n = dir / d;
                if (Physics.Raycast(origin + n * 0.2f, n, out RaycastHit hit, Mathf.Max(0.01f, d - 0.2f), Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                {
                    // Something in the way, unless it is the enemy itself or right beside its head.
                    return Vector3.Distance(hit.point, target) < 0.9f;
                }
                return true;
            }
            catch (Exception e)
            {
                _losFailed = true;
                CueLog.Headline($"Line-of-sight test unavailable ({e.GetType().Name}: {e.Message}); the view cone alone decides what counts as seen.");
                return true;
            }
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
                    if (!Settings.NoiseIncludeVisible && now - e.LastSeenCheck > 0.15f)
                    {
                        e.LastSeenCheck = now;
                        if (IsSeen(e.Pos, e.Enemy)) { Scratch.Add(e); continue; }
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

            Scratch.Clear();
            Scratch.AddRange(Entries.Values);
            Scratch.Sort((a, b) => a.Dist.CompareTo(b.Dist));
            var urgentAt = Settings.NoiseUrgentMeters;
            for (var i = 0; i < Scratch.Count && i < Settings.NoiseMaxMarkers; i++)
            {
                var e = Scratch[i];
                var urgent = urgentAt > 0f && e.Dist <= urgentAt;
                var name = EnemyTracker.Label(e.Enemy);
                var label = name;
                if (!string.IsNullOrEmpty(e.Label)) label = label.Length == 0 ? e.Label : $"{label} {e.Label}";
                if (e.Closing) label = label.Length == 0 ? "closing" : $"{label} closing";
                CueHud.Submit(new CueHud.Cue
                {
                    Key = $"noise:{e.Key}",
                    World = e.Pos,
                    Label = label,
                    Color = e.Big ? CueHud.BossColor : urgent ? CueHud.UrgentColor : CueHud.NoiseColor,
                    Started = e.Started,
                    Until = e.Until,
                    Priority = e.Big ? 60 : urgent ? 55 : 50,
                    Urgent = urgent,
                });
            }
        }

        /// <summary>Ctrl+Shift+1: mark the nearest enemy whether or not it is seen, to check the HUD without a fight.</summary>
        public static bool Test()
        {
            if (!GameRefs.HeadValid) return false;
            EnemyTracker.Enemy best = null; var bestD = float.MaxValue;
            foreach (var e in EnemyTracker.List)
            {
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
        }

        public static string Describe() => $"enemy voices heard {Voices}, noise reports {Reports}, markers shown {Shown}, active {Entries.Count}";
    }
}
