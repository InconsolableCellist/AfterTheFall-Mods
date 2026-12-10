using System;
using System.Collections.Generic;
using Il2CppVertigo.Snowbreed.Zombies;
using UnityEngine;
using VisualCues.Game;
using VisualCues.Hud;

namespace VisualCues.Cues
{
    /// <summary>
    /// Three cues a hearing player gets from the game's sound design and music, read from the
    /// enemy snapshot rather than from audio:
    ///
    ///  - <b>Swarm.</b> A horde is heard before it is seen: many enemies arriving from one side.
    ///    Here it is <c>swarm_min_count</c> or more enemies appearing (new in
    ///    <see cref="EnemyTracker"/>) within <c>swarm_window_seconds</c> inside an 80 degree
    ///    slice of directions around you. With <c>swarm_aggro_only</c>, only enemies spawned
    ///    already hunting count (<c>EnemySpawnSettings.StartsAggro</c>), which is what a horde
    ///    is; enemies placed idle in the level do not. The marker, labelled SWARM and the count,
    ///    follows the middle of that group as it moves in.
    ///  - <b>Big enemy.</b> A special or boss enemy (<c>EnemyIdModule.EnemyType</c> Special or
    ///    Boss, or any named form by its skin: Eater, Jock, Brute, Juggernaut_LMG the gunner,
    ///    Juggernaut_Charge the charger, Loot_Goblin, ...) gets a text notice with its kind and
    ///    direction ("EATER behind-left") wherever it is, and a pink marker with its name when
    ///    it is within <c>big_enemy_range_meters</c>; so does its <c>Announce</c> roar
    ///    (<see cref="NoiseCue"/>'s voice hook). The notice waits half a second after the enemy
    ///    appears, so it reads where the enemy was placed, not where it was pooled. The game
    ///    marks a special's arrival only in the music (MusicAudioEventField's
    ///    MUSIC_SPECIAL_SMASHER and _JOCK parameters).
    ///  - <b>Combat.</b> The game's music switches when a fight starts; that switch is
    ///    <c>EnemyThreatManager.ThreatPhase</c> going to <c>InActiveCombat</c>. VisualCues flashes
    ///    COMBAT for <c>combat_flash_seconds</c>, and OUT OF COMBAT once the phase has stayed
    ///    out of combat for <c>combat_end_seconds</c>. In the headset test the phase flickered
    ///    out and back within a second several times per fight, which 0.1.0 showed as a new
    ///    COMBAT each time.
    ///
    /// Nothing is counted in the first 10 seconds after a scene loads, while the level fills.
    /// </summary>
    public static class SwarmCue
    {
        private sealed class Spawn
        {
            public EnemyTracker.Enemy Enemy;
            public float At;
            public Vector3 Pos;
            public bool Used;
        }

        private sealed class Swarm
        {
            public int Id;
            public List<EnemyTracker.Enemy> Members = new List<EnemyTracker.Enemy>();
            public Vector3 Pos;
            public float Started, Until;
        }

        private sealed class Big
        {
            public EnemyTracker.Enemy Enemy;
            public string Label;
            public float Started, Until;
        }

        private static readonly List<Spawn> Spawns = new List<Spawn>();
        private static readonly List<Swarm> Swarms = new List<Swarm>();
        private static readonly List<Big> Bigs = new List<Big>();
        private static readonly List<Spawn> PendingBig = new List<Spawn>();
        private static float _sceneAt, _nextEval, _nextPhase, _calmSince = -1f;
        private static ThreatPhase? _phase;
        private static bool _inCombat;
        private const float PlaceDelay = 0.5f;
        private static int _swarmIds;
        public static int SwarmsShown { get; private set; }
        public static int BigsShown { get; private set; }
        private const float Settle = 10f;

        public static void Init()
        {
            EnemyTracker.Spawned += OnSpawn;
        }

        private static void OnSpawn(EnemyTracker.Enemy e)
        {
            var now = Clock.Now;
            if (now - _sceneAt < Settle) return;
            if (e.Special) PendingBig.Add(new Spawn { Enemy = e, At = now, Pos = e.Head });
            Spawns.Add(new Spawn { Enemy = e, At = now, Pos = e.Head });
        }

        /// <summary>From the voice hook: an enemy gave its arrival roar.</summary>
        public static void OnRoar(EnemyTracker.Enemy e)
        {
            if (Clock.Now - _sceneAt < Settle) return;
            ShowBig(e, "ROAR", "roared");
        }

        private static void ShowBig(EnemyTracker.Enemy e, string extra, string what)
        {
            if (!Settings.Enabled || !Settings.BigEnemy || !GameRefs.HeadValid) return;
            var dist = Vector3.Distance(GameRefs.HeadPosition, e.Head);
            var name = EnemyTracker.Label(e);
            if (name.Length == 0) name = extra.Length > 0 ? "ENEMY" : "";
            if (name.Length == 0) return;
            var notice = extra.Length > 0 ? $"{name} {extra}" : name;
            CueHud.Flash($"{notice} {NoiseCue.BearingWord(e.Head)}", CueHud.BossColor, 3f);
            if (dist > Settings.BigEnemyRangeMeters)
            {
                CueLog.Headline($"Cue big enemy: {name} {what}, {dist:0} m, {NoiseCue.Bearing(e.Head)}; text notice only (beyond big_enemy_range_meters).");
                return;
            }
            var now = Clock.Now;
            var b = Bigs.Find(x => x.Enemy.Key == e.Key);
            if (b == null) { b = new Big { Enemy = e }; Bigs.Add(b); BigsShown++; }
            b.Label = extra.Length > 0 ? $"{name} {extra}" : name;
            b.Started = now;
            b.Until = now + Settings.BigEnemyDurationSeconds;
            CueLog.Headline($"Cue big enemy: {name} {what}, {dist:0} m, {NoiseCue.Bearing(e.Head)}.");
        }

        public static void OnScene()
        {
            _sceneAt = Clock.Now;
            Spawns.Clear(); Swarms.Clear(); Bigs.Clear(); PendingBig.Clear();
            _phase = null; _inCombat = false; _calmSince = -1f;
        }

        public static void Tick()
        {
            var now = Clock.Now;
            if (now >= _nextPhase)
            {
                _nextPhase = now + 0.5f;
                var p = GameRefs.Phase;
                if (p != _phase)
                {
                    if (_phase != null && p != null) CueLog.Line($"threat phase {_phase} -> {p}");
                    _phase = p;
                }
                Combat(now, p);
            }

            for (var i = PendingBig.Count - 1; i >= 0; i--)
            {
                var s = PendingBig[i];
                if (now - s.At < PlaceDelay) continue;
                PendingBig.RemoveAt(i);
                if (!s.Enemy.Alive || EnemyTracker.Find(s.Enemy.Key) == null) continue;
                var moved = Vector3.Distance(s.Pos, s.Enemy.Head);
                if (moved > 5f) CueLog.Line($"big enemy {s.Enemy.Key} moved {moved:0} m in its first {PlaceDelay} s (placed after spawning)");
                ShowBig(s.Enemy, "", "appeared");
            }

            if (now >= _nextEval)
            {
                _nextEval = now + 0.25f;
                Spawns.RemoveAll(s => now - s.At > Settings.SwarmWindowSeconds);
                if (Settings.Enabled && Settings.Swarm && GameRefs.HeadValid) Evaluate(now);
            }

            Submit(now);
        }

        /// <summary>COMBAT on entering the fight; OUT OF COMBAT after combat_end_seconds outside it.</summary>
        private static void Combat(float now, ThreatPhase? p)
        {
            if (p == null) return;
            var fighting = p == ThreatPhase.InActiveCombat;
            var show = Settings.Enabled && Settings.CombatFlash && now - _sceneAt >= Settle;
            if (fighting)
            {
                _calmSince = -1f;
                if (_inCombat) return;
                _inCombat = true;
                if (now - _sceneAt < Settle) return; // already fighting as the scene loaded
                CueLog.Headline("Cue combat: the fight started (the game's combat music).");
                if (show) CueHud.Flash("COMBAT", CueHud.NoiseColor, Settings.CombatFlashSeconds);
                return;
            }
            if (!_inCombat) return;
            if (_calmSince < 0f) _calmSince = now;
            if (now - _calmSince < Settings.CombatEndSeconds) return;
            _inCombat = false;
            _calmSince = -1f;
            CueLog.Headline($"Cue combat: out of combat ({p} for {Settings.CombatEndSeconds:0} s).");
            if (show) CueHud.Flash("OUT OF COMBAT", CueHud.SummonColor, Settings.CombatFlashSeconds);
        }

        private static readonly List<Spawn> Pool = new List<Spawn>();
        private static readonly List<Spawn> Group = new List<Spawn>();

        private static void Evaluate(float now)
        {
            Pool.Clear();
            var head = GameRefs.HeadPosition;
            foreach (var s in Spawns)
            {
                if (s.Used) continue;
                if (s.Enemy.Alive) s.Pos = s.Enemy.Head; // where it is now, not where it spawned
                if (Settings.SwarmAggroOnly && !s.Enemy.StartsAggro) continue;
                if (Vector3.Distance(head, s.Pos) > Settings.SwarmRangeMeters) continue;
                Pool.Add(s);
            }
            if (Pool.Count < Settings.SwarmMinCount) return;

            // The 80 degree slice of directions that holds the most new enemies.
            Group.Clear();
            foreach (var a in Pool)
            {
                var ba = Yaw(a.Pos - head);
                var n = 0;
                foreach (var b in Pool) if (Mathf.Abs(Mathf.DeltaAngle(ba, Yaw(b.Pos - head))) <= 40f) n++;
                if (n > Group.Count)
                {
                    Group.Clear();
                    foreach (var b in Pool) if (Mathf.Abs(Mathf.DeltaAngle(ba, Yaw(b.Pos - head))) <= 40f) Group.Add(b);
                }
            }
            if (Group.Count < Settings.SwarmMinCount) return;

            var sw = new Swarm { Id = ++_swarmIds, Started = now, Until = now + Settings.SwarmDurationSeconds };
            foreach (var s in Group) { s.Used = true; sw.Members.Add(s.Enemy); }
            sw.Pos = Centre(sw.Members, head);
            Swarms.Add(sw);
            SwarmsShown++;
            CueLog.Headline($"Cue swarm: {Group.Count} enemies appeared within {Settings.SwarmWindowSeconds:0} s, {Vector3.Distance(head, sw.Pos):0} m, {NoiseCue.Bearing(sw.Pos)} ({Pool.Count} new in range in all).");
        }

        private static float Yaw(Vector3 d) => Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;

        private static Vector3 Centre(List<EnemyTracker.Enemy> members, Vector3 fallback)
        {
            var sum = Vector3.zero; var n = 0;
            foreach (var m in members) if (m.Alive && EnemyTracker.Find(m.Key) != null) { sum += m.Head; n++; }
            return n == 0 ? fallback : sum / n;
        }

        private static void Submit(float now)
        {
            for (var i = Swarms.Count - 1; i >= 0; i--)
            {
                var s = Swarms[i];
                if (now >= s.Until || !Settings.Swarm || !Settings.Enabled) { Swarms.RemoveAt(i); continue; }
                var alive = 0;
                foreach (var m in s.Members) if (m.Alive && EnemyTracker.Find(m.Key) != null) alive++;
                if (alive == 0) { Swarms.RemoveAt(i); continue; }
                s.Pos = Centre(s.Members, s.Pos);
                CueHud.Submit(new CueHud.Cue { Key = $"swarm:{s.Id}", World = s.Pos, Label = $"SWARM {alive}", Color = CueHud.SwarmColor, Started = s.Started, Until = s.Until, Priority = 80, Urgent = true });
            }
            for (var i = Bigs.Count - 1; i >= 0; i--)
            {
                var b = Bigs[i];
                if (now >= b.Until || !Settings.BigEnemy || !Settings.Enabled || !b.Enemy.Alive || EnemyTracker.Find(b.Enemy.Key) == null) { Bigs.RemoveAt(i); continue; }
                CueHud.Submit(new CueHud.Cue { Key = $"big:{b.Enemy.Key}", World = b.Enemy.Head, Label = b.Label, Color = CueHud.BossColor, Started = b.Started, Until = b.Until, Priority = 70 });
            }
        }

        /// <summary>Ctrl+Shift+1 with no enemy around: a fake swarm 15 m to your right, to check the HUD.</summary>
        public static void FakeSwarmMarker()
        {
            if (!GameRefs.HeadValid) return;
            var right = Vector3.Cross(Vector3.up, GameRefs.HeadForward); right.y = 0f;
            if (right.sqrMagnitude < 0.01f) right = Vector3.right;
            var pos = GameRefs.HeadPosition + right.normalized * 15f;
            PointCues.Add("test", pos, null, "TEST", CueHud.SwarmColor, 5f, 90);
            CueLog.Headline($"Test cue: no enemy to mark, so a TEST marker 15 m to your right at {Interop.Vec(pos)}.");
        }

        public static string Describe() => $"swarms shown {SwarmsShown}, big enemies shown {BigsShown}";
    }
}
