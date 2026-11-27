using System;
using Il2CppVertigo.ECS;
using Il2CppVertigo.Snowbreed;
using Il2CppVertigo.Snowbreed.Client;

namespace StayPutVR.Trigger
{
    /// <summary>
    /// Finds the local player's health module by reference, once a second:
    /// <c>ClientGame.Instance</c>, its <c>SnowbreedPlayerGameSystem</c>, <c>LocalPawn</c> as a
    /// <c>ClientPlayerEntity</c>, and that entity's <c>ClientSnowbreedPlayerHealthModule</c> (the
    /// route CustomAvatars uses). A new module (a scene or mission change, a respawn) moves the
    /// subscriptions over. Also keeps the module's EntitySystem and your own player id for sorting
    /// out who dealt a hit and who gave a heal.
    /// </summary>
    public static class LocalPlayer
    {
        private static double _next;
        private static IntPtr _gamePtr;
        private static SnowbreedPlayerGameSystem _players;
        private static EntitySystem _entities;
        private static ClientPlayerEntity _pawn;
        private static IntPtr _pawnPtr;
        public static uint LocalId { get; private set; }
        public static string State { get; private set; } = "not looked for yet";
        private static string _loggedState = "";

        public static void Tick(double now)
        {
            if (now < _next) return;
            _next = now + 1.0;
            ClientSnowbreedPlayerHealthModule module = null;
            try
            {
                ClientGame game = null;
                try { if (ClientGame.Exists) game = ClientGame.Instance; } catch { }
                if (game == null) { Set(null, null, "no game instance"); return; }
                if (game.Pointer != _gamePtr || _players == null || _players.Pointer == IntPtr.Zero)
                {
                    _gamePtr = game.Pointer;
                    _players = Find(game);
                }
                if (_players == null) { Set(null, null, "no SnowbreedPlayerGameSystem"); return; }
                var pawn = _players.LocalPawn?.TryCast<ClientPlayerEntity>();
                if (pawn == null) { Set(null, null, "no local pawn"); return; }
                module = pawn.ClientSnowbreedPlayerHealthModule;
                if (module == null) { Set(null, null, "the local pawn has no health module"); return; }
                Set(pawn, module, "found");
            }
            catch (Exception e) { Set(null, null, $"reading the local player threw {e.GetType().Name}"); }
        }

        private static void Set(ClientPlayerEntity pawn, ClientSnowbreedPlayerHealthModule module, string state)
        {
            var ptr = pawn?.Pointer ?? IntPtr.Zero;
            if (ptr != _pawnPtr)
            {
                _pawnPtr = ptr;
                _pawn = pawn;
                _entities = null;
                LocalId = 0;
                ShockPolicy.NewBody();
                if (pawn != null)
                {
                    try { _entities = module.entitySystem; } catch { }
                    try { if (_entities != null && _entities.TryGetIdForPlayer(pawn, out var id)) LocalId = id; } catch { }
                    ShockLog.Line($"local player: pawn found, your entity id {LocalId}{(_entities == null ? ", NO EntitySystem (every hit will read as an unknown dealer)" : "")}");
                }
            }
            State = state;
            if (state != _loggedState) { _loggedState = state; ShockLog.Line($"local player: {state}"); }
            HealthHook.Attach(module);
        }

        private static SnowbreedPlayerGameSystem Find(ClientGame game)
        {
            var systems = game.systems;
            if (systems == null) return null;
            for (var i = 0; i < systems.Count; i++)
            {
                try
                {
                    var cast = systems[i]?.System?.TryCast<SnowbreedPlayerGameSystem>();
                    if (cast != null) return cast;
                }
                catch { }
            }
            return null;
        }

        public static Dealer Classify(uint id)
        {
            var es = _entities;
            return DamageSource.Classify(id, LocalId,
                x => es != null && es.TryGetPlayerForId(x, out var p) && p != null,
                x => es != null && es.TryGetEnemyForId(x, out var e) && e != null);
        }

        /// <summary>Scene change: look again at once.</summary>
        public static void OnScene() { _next = 0; _players = null; }
    }
}
