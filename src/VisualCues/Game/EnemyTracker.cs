using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppVertigo.Snowbreed.Client;
using UnityEngine;

namespace VisualCues.Game
{
    /// <summary>
    /// A snapshot of the living enemies, ten times a second, from
    /// <c>EnemyManager.aliveEntities</c>: for each, its head position
    /// (<c>HumanoidSkinnedTransformModule.HeadPosition</c>), its class from
    /// <c>EnemyIdModule</c> (<c>EnemyType</c>: Common, Uncommon, Special, Boss;
    /// <c>IsBackgroundZombie</c>), whether it was spawned already hunting
    /// (<c>ZombieSpawnSettingsModule.SpawnSettings.StartsAggro</c>), and a name for the label
    /// (the skin object's name, matched against the game's <c>EEnemyForm</c> names: Smasher,
    /// Jock, Brute and so on).
    ///
    /// The DoE mod searched Sauron's active-AI list inside every sound hook. Here the hooks read
    /// this snapshot instead (plain managed data, no interop call per sound), and the snapshot
    /// also yields the spawns: an entity that was not there 0.1 s ago is new, which is what
    /// <see cref="Cues.SwarmCue"/> counts. The first snapshot after a scene change is the
    /// baseline and yields no spawns.
    ///
    /// Background zombies (the distant crowds in some levels) are left out entirely.
    /// </summary>
    public static class EnemyTracker
    {
        public sealed class Enemy
        {
            public IntPtr Ptr;
            public ClientZombieEntity Entity;
            public uint Key;
            public Vector3 Head;
            public bool Alive;
            public EEnemyType Type;
            public bool Special;
            public bool StartsAggro;
            public string Form;     // "SMASHER", "" when regular
            public string SkinName; // for the log
            public IntPtr VoicePtr; // ZombieVoiceAudio, for NoiseCue's voice hook
            public float FirstSeen;
            public bool Spawned;    // appeared after the baseline
        }

        /// <summary>
        /// Skin-name fragment to the label a player sees, first match wins. The EEnemyForm names
        /// plus the skin names the 2026-12-10 headset test logged for specials that matched none
        /// of them: <c>Juggernaut_LMG</c> (the gunner), <c>Juggernaut_Charge</c> (the charger) and
        /// <c>Loot_Goblin</c>. Regular zombies are <c>Common_Fast</c> and <c>Common_Slow</c>.
        /// </summary>
        private static readonly (string Needle, string Label)[] Forms =
        {
            ("Juggernaut_LMG", "GUNNER"), ("Juggernaut_Charge", "CHARGER"), ("Juggernaut", "JUGGERNAUT"),
            ("Loot_Goblin", "LOOT GOBLIN"), ("Goblin", "LOOT GOBLIN"),
            ("Smasher", "SMASHER"), ("Eater", "EATER"), ("Spitter", "SPITTER"), ("Jock", "JOCK"), ("Crawler", "CRAWLER"),
            ("Brute", "BRUTE"), ("Skimmer", "SKIMMER"), ("Gunner", "GUNNER"), ("Charger", "CHARGER"), ("Popper", "POPPER"),
        };

        private static readonly Dictionary<IntPtr, Enemy> ByPtr = new Dictionary<IntPtr, Enemy>();
        private static readonly Dictionary<IntPtr, Enemy> ByVoice = new Dictionary<IntPtr, Enemy>();
        public static readonly List<Enemy> List = new List<Enemy>();
        private static readonly HashSet<IntPtr> Seen = new HashSet<IntPtr>();
        private static readonly List<IntPtr> Gone = new List<IntPtr>();
        private static float _next;
        private static bool _baseline = true;
        private static bool _readFailed;
        private static int _formsLogged, _otherLogged;

        /// <summary>A new enemy after the baseline. Main thread.</summary>
        public static event Action<Enemy> Spawned;

        public static int Count => List.Count;

        public static void OnScene()
        {
            ByPtr.Clear(); ByVoice.Clear(); List.Clear();
            _baseline = true;
            _next = 0f;
        }

        public static void Tick()
        {
            var now = Clock.Now;
            if (now < _next) return;
            _next = now + 0.1f;
            var mgr = GameRefs.Enemies;
            if (mgr == null) { if (List.Count > 0) { ByPtr.Clear(); ByVoice.Clear(); List.Clear(); } _baseline = true; return; }

            Il2CppSystem.Collections.Generic.List<Il2CppVertigo.ECS.Entity> alive;
            try { alive = mgr.aliveEntities; }
            catch (Exception e)
            {
                if (!_readFailed) { _readFailed = true; CueLog.Headline($"Enemy list unreadable ({e.GetType().Name}: {e.Message}); noise, swarm and big-enemy cues are off until it reads."); }
                return;
            }
            if (alive == null) return;

            Seen.Clear();
            var n = 0;
            try { n = alive.Count; } catch { return; }
            for (var i = 0; i < n; i++)
            {
                Il2CppVertigo.ECS.Entity ent;
                try { ent = alive[i]; } catch { continue; }
                if (ent == null) continue;
                var ptr = ent.Pointer;
                if (ptr == IntPtr.Zero) continue;
                var fresh = false;
                if (!ByPtr.TryGetValue(ptr, out var e))
                {
                    e = Describe(ent, ptr, now);
                    if (e == null) continue;
                    ByPtr[ptr] = e;
                    if (e.VoicePtr != IntPtr.Zero) ByVoice[e.VoicePtr] = e;
                    e.Spawned = !_baseline && e.Ptr != IntPtr.Zero;
                    fresh = e.Spawned;
                }
                if (e.Ptr == IntPtr.Zero) { Seen.Add(ptr); continue; } // background zombie: remembered, skipped
                Seen.Add(ptr);
                try { e.Head = e.Entity.HumanoidSkinnedTransformModule.HeadPosition; e.Alive = true; }
                catch { e.Alive = false; }
                // Announced only now that Head is read. 0.1.0 raised Spawned before it, so every
                // new enemy stood at the world origin: specials were "260 to 516 m away" in the
                // headset test and no swarm was ever in range.
                if (fresh)
                {
                    try { Spawned?.Invoke(e); } catch (Exception x) { CueLog.Line($"a spawn listener threw {x.GetType().Name}: {x.Message}"); }
                }
            }

            Gone.Clear();
            foreach (var kv in ByPtr) if (!Seen.Contains(kv.Key)) Gone.Add(kv.Key);
            foreach (var g in Gone)
            {
                var e = ByPtr[g];
                if (e.VoicePtr != IntPtr.Zero) ByVoice.Remove(e.VoicePtr);
                ByPtr.Remove(g);
            }
            List.Clear();
            foreach (var e in ByPtr.Values) if (e.Ptr != IntPtr.Zero && e.Alive) List.Add(e);
            _baseline = false;
        }

        private static Enemy Describe(Il2CppVertigo.ECS.Entity ent, IntPtr ptr, float now)
        {
            ClientZombieEntity z;
            try { z = ent.TryCast<ClientZombieEntity>(); } catch { return null; }
            if (z == null)
            {
                // Not a zombie we can read: remembered as a placeholder so it is not looked at again.
                if (_otherLogged++ < 5) { string tn; try { tn = ent.GetIl2CppType().FullName; } catch { tn = "?"; } CueLog.Line($"enemy list holds a {tn}, not a ClientZombieEntity; it gets no cues"); }
                return new Enemy();
            }
            var e = new Enemy { Ptr = ptr, Entity = z, FirstSeen = now, Form = "", SkinName = "" };
            try
            {
                var id = z.IdModule;
                if (id != null)
                {
                    if (id.IsBackgroundZombie) return new Enemy();
                    e.Key = id.EntityId;
                    e.Type = id.EnemyType;
                    e.Special = id.IsSpecial || e.Type == EEnemyType.Special || e.Type == EEnemyType.Boss;
                }
            }
            catch { }
            if (e.Key == 0) e.Key = (uint)ptr.ToInt64();
            try { e.StartsAggro = z.ZombieSpawnSettingsModule.SpawnSettings.StartsAggro; } catch { }
            try { e.VoicePtr = z.ZombieAudioModule?.ZombieVoiceAudio?.Pointer ?? IntPtr.Zero; } catch { }
            try { var go = z.ZombieViewModule?.skinGO; if (Interop.Alive(go)) e.SkinName = go.name ?? ""; } catch { }
            string tname = "";
            try { tname = z.HumanoidSkinnedTransformModule?.Name ?? ""; } catch { }
            foreach (var f in Forms)
            {
                if (e.SkinName.IndexOf(f.Needle, StringComparison.OrdinalIgnoreCase) >= 0 || tname.IndexOf(f.Needle, StringComparison.OrdinalIgnoreCase) >= 0)
                { e.Form = f.Label; break; }
            }
            if (e.SkinName.Length == 0) e.SkinName = tname;
            // Every named form is a special to a player, whatever EnemyType says.
            if (e.Form.Length > 0) e.Special = true;
            if (_formsLogged < 60 && (e.Special || _formsLogged < 20))
            {
                _formsLogged++;
                CueLog.Line($"enemy {e.Key}: type {e.Type}{(e.Special ? " (special)" : "")}, form {(e.Form.Length == 0 ? "-" : e.Form)}, skin `{e.SkinName}`, transform `{tname}`, starts aggro {e.StartsAggro}, voice {(e.VoicePtr == IntPtr.Zero ? "unknown" : "known")}");
            }
            return e;
        }

        public static Enemy ByVoiceAudio(IntPtr voice) => voice != IntPtr.Zero && ByVoice.TryGetValue(voice, out var e) && e.Alive ? e : null;

        /// <summary>The living enemy whose head is nearest <paramref name="p"/> within <paramref name="radius"/>, or null.</summary>
        public static Enemy Nearest(Vector3 p, float radius, out float dist)
        {
            Enemy best = null;
            dist = radius;
            foreach (var e in List)
            {
                var d = (e.Head - p).magnitude;
                // A sound at the feet (footsteps) is about a body height below the head.
                var feet = (e.Head + Vector3.down * 1.5f - p).magnitude;
                if (feet < d) d = feet;
                if (d < dist) { dist = d; best = e; }
            }
            return best;
        }

        public static Enemy Find(uint key)
        {
            foreach (var e in List) if (e.Key == key) return e;
            return null;
        }

        public static string Label(Enemy e)
        {
            if (e == null || !e.Special) return "";
            if (e.Form.Length > 0) return e.Form;
            return e.Type == EEnemyType.Boss ? "BOSS" : "SPECIAL";
        }

        public static string Describe() => $"{List.Count} enemies tracked";
    }
}
