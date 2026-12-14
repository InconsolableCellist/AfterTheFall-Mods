using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppVertigo.Snowbreed.Client;
using Il2CppVertigo.Snowbreed.Zombies;
using UnityEngine;

namespace VisualCues.Game
{
    /// <summary>
    /// The game objects every cue reads, found by reference without a patch, the route
    /// CustomAvatars and StayPutVR use: <c>ClientGame.Instance</c> (after <c>ClientGame.Exists</c>),
    /// its game systems walked and cast with <c>TryCast</c> (no generic <c>GetSystem&lt;T&gt;</c>), and
    /// from those:
    ///
    ///  - <c>SnowbreedPlayerGameSystem</c>: <c>LocalPawn</c> and <c>remotePawns</c>, each a
    ///    <c>ClientPlayerEntity</c> with its <c>BodyReferencesModule</c> (head and hands),
    ///    <c>ClientSnowbreedPlayerHealthModule</c> (<c>IsDowned</c>) and
    ///    <c>SnowbreedIdentityModule</c> (<c>PawnName</c>, <c>IsAI</c>);
    ///  - <c>EnemyGameSystem.EnemyManager</c>: <c>aliveEntities</c>, the enemies (see
    ///    <see cref="EnemyTracker"/>);
    ///  - <c>ThreatGameSystem.EntityThreatManager</c>: <c>ThreatPhase</c>, the state behind the
    ///    game's combat music.
    ///
    /// Looked up again once a second, or at once after a scene change. Main thread only.
    /// </summary>
    public static class GameRefs
    {
        public sealed class Teammate
        {
            public IntPtr Ptr;
            public ClientPlayerEntity Pawn;
            public Transform Head;
            public string Name;
            public bool IsAI;
        }

        private static IntPtr _gamePtr;
        private static float _next;
        private static string _state = "";

        public static SnowbreedPlayerGameSystem Players { get; private set; }
        public static EnemyManager Enemies { get; private set; }
        public static ThreatGameSystem Threat { get; private set; }
        public static ClientPlayerEntity LocalPawn { get; private set; }
        public static Transform LocalLeftHand { get; private set; }
        public static Transform LocalRightHand { get; private set; }
        public static readonly List<Teammate> Teammates = new List<Teammate>();

        /// <summary>The eyes this frame (camera, set by <see cref="Hud.CueHud"/>); also read from the hooks, so a plain field.</summary>
        public static Vector3 HeadPosition;
        public static Vector3 HeadForward = Vector3.forward;
        /// <summary>Where you face, flat (y = 0, unit length); stays sensible looking straight up or down. Left-right "in view" is measured from it.</summary>
        public static Vector3 HeadFlatForward = Vector3.forward;
        public static bool HeadValid;

        public static void Tick()
        {
            var now = Clock.Now;
            if (now < _next) return;
            _next = now + 1f;
            try { Refresh(); }
            catch (Exception e) { Set($"reading the game threw {e.GetType().Name}: {e.Message}"); }
        }

        public static void OnScene()
        {
            _next = 0f;
            _gamePtr = IntPtr.Zero;
            Players = null; Enemies = null; Threat = null; LocalPawn = null;
            LocalLeftHand = LocalRightHand = null;
            Teammates.Clear();
        }

        private static void Refresh()
        {
            ClientGame game = null;
            try { if (ClientGame.Exists) game = ClientGame.Instance; } catch { }
            if (game == null) { Players = null; Enemies = null; Threat = null; LocalPawn = null; Teammates.Clear(); Set("no game instance"); return; }
            if (game.Pointer != _gamePtr || Players == null || Enemies == null || Threat == null)
            {
                _gamePtr = game.Pointer;
                FindSystems(game);
            }

            LocalPawn = null; LocalLeftHand = LocalRightHand = null;
            try
            {
                var pawn = Players?.LocalPawn?.TryCast<ClientPlayerEntity>();
                if (pawn != null)
                {
                    LocalPawn = pawn;
                    var body = pawn.BodyReferencesModule;
                    try { LocalLeftHand = body?.LeftHandBehaviour?.transform; } catch { }
                    try { LocalRightHand = body?.RightHandBehaviour?.transform; } catch { }
                }
            }
            catch { }

            RefreshTeammates();
            Set($"players {(Players == null ? "-" : "ok")}, enemies {(Enemies == null ? "-" : "ok")}, threat {(Threat == null ? "-" : "ok")}, local pawn {(LocalPawn == null ? "-" : "ok")}, teammates {Teammates.Count}");
        }

        private static void FindSystems(ClientGame game)
        {
            Players = null; Enemies = null; Threat = null;
            var systems = game.systems;
            if (systems == null) return;
            for (var i = 0; i < systems.Count; i++)
            {
                Il2CppSystem.Object sys = null;
                try { sys = systems[i]?.System?.TryCast<Il2CppSystem.Object>(); } catch { }
                if (sys == null) continue;
                try { if (Players == null) { var p = sys.TryCast<SnowbreedPlayerGameSystem>(); if (p != null) { Players = p; continue; } } } catch { }
                try { if (Enemies == null) { var e = sys.TryCast<EnemyGameSystem>(); if (e != null) { Enemies = e.EnemyManager; continue; } } } catch { }
                try { if (Threat == null) { var t = sys.TryCast<ThreatGameSystem>(); if (t != null) { Threat = t; continue; } } } catch { }
            }
        }

        private static readonly List<IntPtr> SeenPtrs = new List<IntPtr>();

        private static void RefreshTeammates()
        {
            SeenPtrs.Clear();
            Il2CppSystem.Collections.Generic.List<Il2CppVertigo.ECS.Entity> list = null;
            try { list = Players?.remotePawns; } catch { }
            if (list != null)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    try
                    {
                        var pawn = list[i]?.TryCast<ClientPlayerEntity>();
                        if (pawn == null) continue;
                        SeenPtrs.Add(pawn.Pointer);
                        var t = Teammates.Find(x => x.Ptr == pawn.Pointer);
                        if (t == null)
                        {
                            t = new Teammate { Ptr = pawn.Pointer, Pawn = pawn };
                            try { t.IsAI = pawn.SnowbreedIdentityModule?.IsAI ?? false; } catch { }
                            Teammates.Add(t);
                        }
                        if (!Interop.Alive(t.Head)) { try { t.Head = pawn.BodyReferencesModule?.HeadBehaviour?.transform; } catch { t.Head = null; } }
                        if (string.IsNullOrEmpty(t.Name)) t.Name = NameOf(pawn);
                    }
                    catch { }
                }
            }
            Teammates.RemoveAll(x => !SeenPtrs.Contains(x.Ptr));
        }

        public static string NameOf(ClientPlayerEntity pawn)
        {
            try
            {
                var s = pawn?.SnowbreedIdentityModule?.PawnName?.Text;
                if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
            }
            catch { }
            return "";
        }

        public static string LocalName => LocalPawn == null ? "" : NameOf(LocalPawn);

        /// <summary>Distance from <paramref name="p"/> to the nearest part of the local player (head, hands), or infinity.</summary>
        public static float DistanceToLocalPlayer(Vector3 p)
        {
            var best = float.PositiveInfinity;
            if (HeadValid) best = (p - HeadPosition).magnitude;
            try { if (Interop.Alive(LocalLeftHand)) best = Mathf.Min(best, (p - LocalLeftHand.position).magnitude); } catch { }
            try { if (Interop.Alive(LocalRightHand)) best = Mathf.Min(best, (p - LocalRightHand.position).magnitude); } catch { }
            return best;
        }

        public static ThreatPhase? Phase
        {
            get
            {
                try { var m = Threat?.EntityThreatManager; return m == null ? (ThreatPhase?)null : m.ThreatPhase; }
                catch { return null; }
            }
        }

        private static void Set(string state)
        {
            if (state == _state) return;
            _state = state;
            CueLog.Line($"game: {state}");
        }

        public static string Describe() => _state;
    }
}
