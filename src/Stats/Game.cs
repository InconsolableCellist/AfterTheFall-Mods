using System;
using Il2CppVertigo.Snowbreed;
using Il2CppVertigo.Snowbreed.Client;
using ESessionState = Il2CppVertigo.Snowbreed.SessionGameSystem.ESessionState;
using EHubConnectionState = Il2CppVertigo.Snowbreed.Client.HubServerResolverGameSystem.EHubConnectionState;

namespace Stats
{
    /// <summary>
    /// The game objects the mod reads, found by reference once a second (the routes CustomAvatars
    /// and StayPutVR use): <c>ClientGame.Instance</c> and its game systems, walked once per game
    /// instance and TryCast to <c>SnowbreedPlayerGameSystem</c> (players, scores),
    /// <c>ClientSessionGameSystem</c> (session state, other players' end-screen results) and
    /// <c>HubServerResolverGameSystem</c> (hub or not); the local pawn as a
    /// <c>ClientPlayerEntity</c>, whose <c>InventoryModule</c> (or harvest module) holds the
    /// <c>SessionTrackingModule</c> that the end screen reads. Nothing here writes.
    /// </summary>
    public static class Game
    {
        private static double _next;
        private static IntPtr _gamePtr;

        public static SnowbreedPlayerGameSystem Players { get; private set; }
        public static ClientSessionGameSystem Session { get; private set; }
        public static HubServerResolverGameSystem Hub { get; private set; }
        public static ClientPlayerEntity LocalPawn { get; private set; }
        public static SessionTrackingModule Tracking { get; private set; }
        public static EntitySystem Entities { get; private set; }

        public static bool InHub { get; private set; }
        public static ESessionState SessionState { get; private set; }
        public static bool SessionKnown { get; private set; }
        public static string State { get; private set; } = "not looked for yet";
        private static string _loggedState = "", _loggedPlace = "";

        /// <summary>
        /// True in a mission: the session is active or ended (the end screen). The hub connection
        /// state is logged beside it but not required, so a hub state the mods have not seen in a
        /// mission cannot keep the panel away there.
        /// </summary>
        public static bool InMission => SessionKnown && SessionState != ESessionState.Inactive;

        public static void OnScene() { _next = 0; _gamePtr = IntPtr.Zero; }

        public static void Tick(double now)
        {
            if (now < _next) return;
            _next = now + 1.0;
            try { Read(); }
            catch (Exception e) { Clear("reading the game threw " + e.GetType().Name); Log.Fail("reading the game's systems", e); }
        }

        private static void Read()
        {
            ClientGame game = null;
            try { if (ClientGame.Exists) game = ClientGame.Instance; } catch { }
            if (game == null) { Clear("no game instance"); return; }
            if (game.Pointer != _gamePtr || !Alive(Players))
            {
                _gamePtr = game.Pointer;
                FindSystems(game);
            }
            if (Players == null) { Clear("no SnowbreedPlayerGameSystem"); return; }

            InHub = false;
            if (Alive(Hub)) { try { InHub = Hub.HubConnectionState != EHubConnectionState.None; } catch { } }
            SessionKnown = false;
            if (Alive(Session)) { try { SessionState = Session.SessionState; SessionKnown = true; } catch { } }

            ClientPlayerEntity pawn = null;
            try { pawn = Players.LocalPawn?.TryCast<ClientPlayerEntity>(); } catch { }
            if ((pawn?.Pointer ?? IntPtr.Zero) != (LocalPawn?.Pointer ?? IntPtr.Zero))
            {
                LocalPawn = pawn;
                Tracking = null;
                Entities = null;
                if (pawn != null)
                {
                    try { Tracking = pawn.InventoryModule?.sessionTrackingModule; } catch { }
                    if (Tracking == null) { try { Tracking = pawn.ClientSnowbreedHarvestModule?.sessionTrackingModule; } catch { } }
                    try { Entities = pawn.ClientSnowbreedPlayerHealthModule?.entitySystem; } catch { }
                    Log.Line($"local pawn: found; session tracking module {(Tracking == null ? "NOT found (no live counters for you)" : "found")}, entity system {(Entities == null ? "NOT found (kills cannot be matched to players)" : "found")}");
                }
            }
            else if (pawn != null && Tracking == null)
            {
                // The inventory module's reference is set after the pawn appears: look again.
                try { Tracking = pawn.InventoryModule?.sessionTrackingModule; } catch { }
                if (Tracking == null) { try { Tracking = pawn.ClientSnowbreedHarvestModule?.sessionTrackingModule; } catch { } }
                if (Tracking != null) Log.Line("local pawn: session tracking module found");
            }

            var place = $"{(SessionKnown ? SessionState.ToString() : "-")}/{InHub}";
            if (place != _loggedPlace) { _loggedPlace = place; Log.Headline($"place: session {(SessionKnown ? SessionState.ToString() : "system not found")}, hub connection {(InHub ? "on" : "none")} ({(InMission ? "mission: the panel may show" : "not a mission")})"); }
            SetState(pawn == null ? "no local pawn" : Tracking == null ? "local pawn without a tracking module" : "found");
        }

        private static void FindSystems(ClientGame game)
        {
            Players = null; Session = null; Hub = null;
            var systems = game.systems;
            if (systems == null) return;
            for (var i = 0; i < systems.Count; i++)
            {
                try
                {
                    var s = systems[i]?.System;
                    if (s == null) continue;
                    Players ??= s.TryCast<SnowbreedPlayerGameSystem>();
                    Session ??= s.TryCast<ClientSessionGameSystem>();
                    Hub ??= s.TryCast<HubServerResolverGameSystem>();
                }
                catch { }
            }
            Log.Line($"game systems ({systems.Count}): player system {(Players != null ? "found" : "NOT found")}, session system {(Session != null ? "found" : "NOT found")}, hub resolver {(Hub != null ? "found" : "NOT found")}");
        }

        private static void Clear(string why)
        {
            Players = null; Session = null; Hub = null; LocalPawn = null; Tracking = null; Entities = null;
            SessionKnown = false; InHub = false;
            SetState(why);
        }

        private static void SetState(string s)
        {
            State = s;
            if (s != _loggedState) { _loggedState = s; Log.Line($"game: {s}"); }
        }

        public static bool Alive(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase o)
        {
            if (ReferenceEquals(o, null)) return false;
            try
            {
                if (o.Pointer == IntPtr.Zero) return false;
                if (o is UnityEngine.Object u) return u.m_CachedPtr != IntPtr.Zero;
                return true;
            }
            catch { return false; }
        }
    }
}
