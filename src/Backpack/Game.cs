using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppVertigo;
using Il2CppVertigo.Haptics;
using Il2CppVertigo.Snowbreed;
using Il2CppVertigo.Snowbreed.Client;
using Il2CppVertigo.VertigoInput;
using Il2CppVertigo.VR;
using UnityEngine;

namespace Backpack
{
    /// <summary>
    /// The game objects the backpack works with, found through the game's own systems (the same
    /// routes CustomAvatars uses): ClientGame.Instance's systems give SnowbreedPlayerGameSystem
    /// (the local pawn, its controller and the remote players), SnowbreedItemSystem (handle to
    /// item) and ControllerHapticsSystem. The local pawn's SnowbreedHandsModule gives the two
    /// HandBehaviours, each of which holds its hand slot and wrist slot, and the player's
    /// ClientPlayerEquipment, whose inactive inventory container gives the backpack its slots.
    /// The head is the active PlaySpaceBehaviour's head camera. Read once a second, and again
    /// whenever an object died.
    /// </summary>
    public static class Game
    {
        public sealed class HandState
        {
            public readonly bool Left;
            public readonly string Name;
            public HandBehaviour Behaviour;
            /// <summary>
            /// HandSlot holds what the hand grips. PowerSlot is HandBehaviour.wristSlot: the combat
            /// device slot (ClientPlayerEquipment.Create fills it with CreatePowerSlot), which 0.1.0
            /// took for the wrist and so refused everything. ItemSlot is HandBehaviour.inventorySlot,
            /// the grab-release slot where the game keeps a floppy, syringe or grenade on the wrist.
            /// </summary>
            public SnowbreedInteractableHandleSlot HandSlot, PowerSlot, ItemSlot;
            public ClientPlayerEquipment Equipment;
            public HandInputHandler Input;

            // Per-frame bookkeeping, owned by Bag.
            public SnowbreedInteractableHandle HeldHandle;
            public IntPtr HeldPtr;
            public bool InZone, WasInZone, WasGrabbing;
            public int PopAtFrame = -1;
            public string PopWhy;

            public HandState(bool left) { Left = left; Name = left ? "left" : "right"; }

            public bool Ready => Alive(Behaviour) && Alive(HandSlot);

            public Vector3 Position
            {
                get
                {
                    try { var c = Behaviour.HandCenter; if (Alive(c)) return c.position; } catch { }
                    return Behaviour.transform.position;
                }
            }

            public Quaternion Rotation
            {
                get
                {
                    try { var c = Behaviour.HandCenter; if (Alive(c)) return c.rotation; } catch { }
                    return Behaviour.transform.rotation;
                }
            }

            /// <summary>The handle the hand slot holds, or null.</summary>
            public SnowbreedInteractableHandle Held()
            {
                if (!Alive(HandSlot)) return null;
                if (!HandSlot.HasInteractableInserted) return null;
                var h = HandSlot.Interactable;
                return h?.TryCast<SnowbreedInteractableHandle>();
            }

            public bool IsGrabbing
            {
                get { try { return Alive(Input) && Input.IsGrabbing; } catch { return false; } }
            }
        }

        public static readonly HandState LeftHand = new HandState(true);
        public static readonly HandState RightHand = new HandState(false);
        public static IEnumerable<HandState> Hands { get { yield return LeftHand; yield return RightHand; } }

        public static ClientGame ClientGame { get; private set; }
        public static SnowbreedPlayerGameSystem Players { get; private set; }
        public static SnowbreedItemSystem Items { get; private set; }
        public static ControllerHapticsSystem Haptics { get; private set; }
        public static ClientPlayerEntity Pawn { get; private set; }
        public static Transform Head { get; private set; }

        /// <summary>
        /// The slots the backpack stores into: all slots of the local player's inactive inventory
        /// container (see <see cref="Plan.Storage"/>), in the container's own order. Read with the
        /// rest once a second.
        /// </summary>
        public static readonly List<SnowbreedInteractableHandleSlot> BagSlots = new List<SnowbreedInteractableHandleSlot>();
        public static string BagSlotsWhere { get; private set; } = "not read yet";
        /// <summary>True when ClientPlayerEquipment.ActiveItemContainer named the container the player uses, so the other one is surely free.</summary>
        public static bool BagSlotsCertain { get; private set; }
        private static string _lastStorageLine = "";

        private static double _nextRefresh, _nextHeadSearch;
        private static string _lastLine = "";

        public static bool Ready => Alive(Pawn) && Alive(Head) && Alive(Items) && LeftHand.Ready && RightHand.Ready;

        public static bool Alive(Il2CppObjectBase o)
        {
            if (ReferenceEquals(o, null)) return false;
            try
            {
                if (o.Pointer == IntPtr.Zero) return false;
                if (o is UnityEngine.Object u) return u != null;
                return true;
            }
            catch { return false; }
        }

        public static void Forget()
        {
            ClientGame = null; Players = null; Items = null; Haptics = null; Pawn = null; Head = null;
            BagSlots.Clear(); BagSlotsWhere = "not read yet"; BagSlotsCertain = false;
            foreach (var h in Hands) { h.Behaviour = null; h.HandSlot = h.PowerSlot = h.ItemSlot = null; h.Equipment = null; h.Input = null; h.HeldHandle = null; h.HeldPtr = IntPtr.Zero; h.InZone = h.WasInZone = h.WasGrabbing = false; h.PopAtFrame = -1; }
            FindCache.Clear();
            _nextRefresh = 0;
        }

        /// <summary>Once a second, or at once when something it holds died.</summary>
        public static void Refresh()
        {
            var now = Clock.Now;
            var broken = !Ready;
            if (!broken && now < _nextRefresh) return;
            if (broken && now < _nextRefresh - 0.5) return;   // a broken state is retried twice a second, not every frame
            _nextRefresh = now + 1.0;
            try
            {
                ClientGame game = null;
                try { if (ClientGame.Exists) game = ClientGame.Instance; } catch { }
                if (!Alive(game)) { ClientGame = null; Players = null; Items = null; Pawn = null; Report("no ClientGame yet"); return; }
                if (ClientGame == null || ClientGame.Pointer != game.Pointer) { ClientGame = game; FindCache.Clear(); }
                Players = Find<SnowbreedPlayerGameSystem>(game);
                Items = Find<SnowbreedItemSystem>(game);
                if (!Alive(Haptics)) Haptics = Find<ControllerHapticsSystem>(game);
                Pawn = Players?.LocalPawn?.TryCast<ClientPlayerEntity>();
                if (!Alive(Pawn)) { Report("no local pawn yet"); return; }
                var hands = Pawn.SnowbreedHandsModule;
                ReadHand(LeftHand, hands?.LeftHandBehaviour);
                ReadHand(RightHand, hands?.RightHandBehaviour);
                ReadInput();
                ReadStorage();
                if (!Alive(Head) && now >= _nextHeadSearch) { _nextHeadSearch = now + 2.0; FindHead(); }
                Report(Line());
            }
            catch (Exception e) { Log.Fail("finding the local player, hands and slots", e); }
        }

        private static void ReadHand(HandState h, HandBehaviour hb)
        {
            if (!Alive(hb)) { h.Behaviour = null; h.HandSlot = h.PowerSlot = h.ItemSlot = null; h.Equipment = null; return; }
            if (Alive(h.Behaviour) && h.Behaviour.Pointer == hb.Pointer && Alive(h.HandSlot)) return;
            h.Behaviour = hb;
            h.HandSlot = hb.handSlot;
            h.PowerSlot = hb.wristSlot;
            h.ItemSlot = hb.inventorySlot;
            try { h.Equipment = hb.playerEquipment; } catch { h.Equipment = null; }
            h.HeldHandle = null; h.HeldPtr = IntPtr.Zero;
            Log.Line($"hands: {h.Name} hand slot {TypeName(h.HandSlot)}, power (combat device) slot {TypeName(h.PowerSlot)}, wrist item slot {TypeName(h.ItemSlot)}; equipment {(Alive(h.Equipment) ? "found" : "not found")}");
        }

        /// <summary>
        /// Finds the backpack's slots: the inactive one of ClientPlayerEquipment.Holster and
        /// .SelectionWheel, chosen against ClientPlayerEquipment.ActiveItemContainer. These are
        /// real player slots with a server network id (ServerPlayerEquipment.Create makes the
        /// same wheel and holster slots on the server), so an item in one stays the player's on
        /// every PC, as a wrist item does.
        /// </summary>
        private static void ReadStorage()
        {
            BagSlots.Clear();
            BagSlotsCertain = false;
            var eq = Alive(LeftHand.Equipment) ? LeftHand.Equipment : RightHand.Equipment;
            if (!Alive(eq)) { BagSlotsWhere = "none (no ClientPlayerEquipment)"; ReportStorage(); return; }
            Holster holster = null; SelectionWheel wheel = null; InventoryItemContainer active = null;
            try { holster = eq.Holster; } catch (Exception e) { Log.Fail("reading ClientPlayerEquipment.Holster", e); }
            try { wheel = eq.SelectionWheel; } catch (Exception e) { Log.Fail("reading ClientPlayerEquipment.SelectionWheel", e); }
            try { active = eq.ActiveItemContainer; } catch (Exception e) { Log.Fail("reading ClientPlayerEquipment.ActiveItemContainer", e); }
            var activeIsHolster = Alive(active) && Alive(holster) && active.Pointer == holster.Pointer;
            var activeIsWheel = Alive(active) && Alive(wheel) && active.Pointer == wheel.Pointer;
            bool holsterOn = false, wheelOn = false;
            try { holsterOn = Alive(holster) && holster.IsActive; } catch { }
            try { wheelOn = Alive(wheel) && wheel.IsActive; } catch { }
            var choice = Plan.Storage(activeIsHolster, activeIsWheel, holsterOn, wheelOn, out var why);
            BagSlotsCertain = activeIsHolster != activeIsWheel;
            if (choice == Plan.Container.Wheel) AddSlots(WheelSlots(wheel), BagSlots);
            else AddSlots(HolsterSlots(holster), BagSlots);
            BagSlotsWhere = $"{BagSlots.Count} {(choice == Plan.Container.Wheel ? "selection wheel" : "holster")} slot(s): {why}";
            ReportStorage();
        }

        private static void ReportStorage()
        {
            if (BagSlotsWhere == _lastStorageLine) return;
            _lastStorageLine = BagSlotsWhere;
            Log.Line("storage: " + BagSlotsWhere);
        }

        public static IEnumerable<SnowbreedInteractableHandleSlot> WheelSlots(SelectionWheel wheel)
        {
            if (!Alive(wheel)) yield break;
            Il2CppSystem.Collections.Generic.List<SelectionWheelHandleSlot> list = null;
            try { list = wheel.slots; } catch (Exception e) { Log.Fail("reading SelectionWheel.slots", e); }
            if (list == null) yield break;
            for (var i = 0; i < list.Count; i++) yield return list[i];
        }

        public static IEnumerable<SnowbreedInteractableHandleSlot> HolsterSlots(Holster holster)
        {
            if (!Alive(holster)) yield break;
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<HolsterHandleSlot> arr = null;
            try { arr = holster.slots; } catch (Exception e) { Log.Fail("reading Holster.slots", e); }
            if (arr == null) yield break;
            for (var i = 0; i < arr.Length; i++) yield return arr[i];
        }

        private static void AddSlots(IEnumerable<SnowbreedInteractableHandleSlot> from, List<SnowbreedInteractableHandleSlot> to)
        {
            foreach (var s in from) if (Alive(s)) to.Add(s);
        }

        /// <summary>The equipment of a player pawn, through one of its hands (HandBehaviour.playerEquipment).</summary>
        public static ClientPlayerEquipment EquipmentOf(ClientPlayerEntity pawn)
        {
            try
            {
                var hands = pawn?.SnowbreedHandsModule;
                if (hands == null) return null;
                var eq = hands.LeftHandBehaviour?.playerEquipment;
                if (!Alive(eq)) eq = hands.RightHandBehaviour?.playerEquipment;
                return Alive(eq) ? eq : null;
            }
            catch { return null; }
        }

        /// <summary>The other players' pawns on this PC (AI companions included if the game lists them).</summary>
        public static List<ClientPlayerEntity> RemotePawns()
        {
            var result = new List<ClientPlayerEntity>();
            try
            {
                var list = Players?.RemotePlayers?.TryCast<Il2CppSystem.Collections.Generic.List<Il2CppVertigo.ECS.Entity>>();
                if (list == null) return result;
                for (var i = 0; i < list.Count; i++)
                {
                    var p = list[i]?.TryCast<ClientPlayerEntity>();
                    if (p != null && Alive(p) && (Pawn == null || p.Pointer != Pawn.Pointer)) result.Add(p);
                }
            }
            catch (Exception e) { Log.Fail("listing the other players", e); }
            return result;
        }

        public static string TypeName(Il2CppObjectBase o)
        {
            if (!Alive(o)) return "none";
            try { return o.TryCast<Il2CppSystem.Object>()?.GetIl2CppType().Name ?? "?"; } catch { return "?"; }
        }

        private static void ReadInput()
        {
            try
            {
                var controller = Players?.LocalPawnController?.TryCast<LocalPlayerController>();
                var input = controller?.InputHandler;
                LeftHand.Input = input?.LeftHandInputHandler;
                RightHand.Input = input?.RightHandInputHandler;
            }
            catch (Exception e) { Log.Fail("reading the hands' input handlers", e); }
        }

        private static void FindHead()
        {
            try
            {
                var all = Resources.FindObjectsOfTypeAll<PlaySpaceBehaviour>();
                for (var i = 0; all != null && i < all.Length; i++)
                {
                    var p = all[i];
                    if (!Alive(p) || !p.gameObject.activeInHierarchy || !p.gameObject.scene.IsValid()) continue;
                    Camera cam = null;
                    try { cam = p.HeadCamera; } catch { }
                    if (!Alive(cam)) continue;
                    Head = cam.transform;
                    Log.Line($"head: the head camera `{cam.name}` of the play space `{p.name}`");
                    return;
                }
            }
            catch (Exception e) { Log.Fail("finding the head camera", e); }
        }

        private static string Line()
        {
            string Slot(SnowbreedInteractableHandleSlot s) => !Alive(s) ? "none" : s.HasInteractableInserted ? "holds an item" : "empty";
            return $"local pawn found; head {(Alive(Head) ? "found" : "not found")}; item system {(Alive(Items) ? "found" : "NOT found")}; haptics {(Alive(Haptics) ? "found" : "not found (no pulses)")}; " +
                   $"left hand {(LeftHand.Ready ? "found" : "not found")} (hand slot {Slot(LeftHand.HandSlot)}, wrist item slot {Slot(LeftHand.ItemSlot)}, input {(Alive(LeftHand.Input) ? "found" : "not found")}), " +
                   $"right hand {(RightHand.Ready ? "found" : "not found")} (hand slot {Slot(RightHand.HandSlot)}, wrist item slot {Slot(RightHand.ItemSlot)}, input {(Alive(RightHand.Input) ? "found" : "not found")}); " +
                   $"other players {OtherPlayers()}";
        }

        /// <summary>Logs the state only when its wording changes, so the log is not a once-a-second stream.</summary>
        private static void Report(string line)
        {
            // Strip the per-frame slot contents from the comparison key: they change all the time.
            var key = System.Text.RegularExpressions.Regex.Replace(line, @"(hand|wrist item) slot (holds an item|empty)", "$1 slot");
            if (key == _lastLine) return;
            _lastLine = key;
            Log.Line("game: " + line);
        }

        /// <summary>Remote player pawns in the session (AI companions may count). -1 when unknown.</summary>
        public static int OtherPlayers()
        {
            try
            {
                var list = Players?.RemotePlayers;
                if (list == null) return -1;
                var c = list.TryCast<Il2CppSystem.Collections.Generic.List<Il2CppVertigo.ECS.Entity>>();
                if (c != null) return c.Count;
                return Math.Max(0, Players.PawnCount - 1);
            }
            catch { return -1; }
        }

        /// <summary>The item behind a handle, through the game's item system.</summary>
        public static SnowbreedInteractor InteractorOf(SnowbreedInteractableHandle handle)
        {
            if (!Alive(handle) || !Alive(Items)) return null;
            SnowbreedInteractor it = null;
            try { if (!Items.TryGetInteractorByHandle(handle, out it)) it = null; }
            catch (Exception e) { Log.Fail("SnowbreedItemSystem.TryGetInteractorByHandle", e); it = null; }
            return it;
        }

        /// <summary>A short pulse on one controller through the game's own haptics system.</summary>
        public static void Pulse(HandState h, float duration, float strength)
        {
            var s = Settings.Current;
            if (!s.Haptics || h == null || !Alive(Haptics)) return;
            try { Haptics.PlayHaptics(h.Left ? EControllerRole.Left : EControllerRole.Right, duration, 160f, Mathf.Clamp01(strength * s.HapticStrength), false); }
            catch (Exception e) { Log.Fail("ControllerHapticsSystem.PlayHaptics", e); }
        }

        private static readonly Dictionary<Type, Il2CppObjectBase> FindCache = new Dictionary<Type, Il2CppObjectBase>();

        /// <summary>A game system of the game instance, found by walking its list once and then cached.</summary>
        private static T Find<T>(GameInstance game) where T : Il2CppObjectBase
        {
            if (game == null) return null;
            if (FindCache.TryGetValue(typeof(T), out var cached) && cached is T hit && Alive(hit)) return hit;
            T found = null;
            var systems = game.systems;
            if (systems == null) return null;
            for (var i = 0; i < systems.Count && found == null; i++)
            {
                try
                {
                    var sys = systems[i]?.System;
                    var cast = sys?.TryCast<T>();
                    if (cast != null) found = cast;
                }
                catch { }
            }
            if (found != null) FindCache[typeof(T)] = found;
            return found;
        }

        /// <summary>
        /// True when <paramref name="eq"/> is known to be another player's equipment: the local
        /// player's equipment is known and this is not it. False when unknown.
        /// </summary>
        public static bool IsRemoteEquipment(ClientPlayerEquipment eq)
        {
            if (!Alive(eq)) return false;
            var mine = Alive(LeftHand.Equipment) ? LeftHand.Equipment : Alive(RightHand.Equipment) ? RightHand.Equipment : null;
            return mine != null && mine.Pointer != eq.Pointer;
        }
    }

    /// <summary>
    /// The store sound (0.2.1): one of the game's own FMOD events, played once at the hand through
    /// the game's audio layer (Vertigo.Audio.AudioUtils.PlayOneShotAt with an event path, the
    /// overload the game has for one-shot sounds). Local only: like the haptic pulse, it is
    /// feedback for the player who stores.
    ///
    /// Which event: the game has no sound of its own for a wrist or holster slot taking an item
    /// (HolsterHandleSlotAudio has only "failed to insert"; the slot behaviours play none). What
    /// an item sounds when it lands in a slot or a hand is its grab sound (ItemAudio
    /// .HandleOnTweenCompletedEvent plays grabbedAudio), Player_pickup_object for most items.
    /// That is the default; `store_sound` in settings.txt takes any other event path, or off.
    /// </summary>
    public static class Sound
    {
        private static int _played;
        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Il2CppSystem.Collections.Generic.KeyValuePair<string, float>> NoArgs;

        public static void Store(Vector3 at)
        {
            var path = Settings.Current.StoreSound;
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                // An empty argument array, not null: the game's own callers pass the params array C# makes.
                NoArgs ??= new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Il2CppSystem.Collections.Generic.KeyValuePair<string, float>>(0);
                Il2CppVertigo.Audio.AudioUtils.PlayOneShotAt(path, at, 1f, null, NoArgs);
                if (_played++ == 0) Log.Line($"sound: played `{path}` for the first store of this session");
            }
            catch (Exception e) { Log.Fail($"playing the store sound `{path}` (AudioUtils.PlayOneShotAt)", e); }
        }
    }
}
