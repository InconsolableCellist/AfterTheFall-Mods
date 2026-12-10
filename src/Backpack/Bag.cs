using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Il2CppVertigo.Snowbreed.Client;
using UnityEngine;

namespace Backpack
{
    /// <summary>
    /// The backpack: a stack of items the local player put behind their head.
    ///
    /// What "in the backpack" means. The game has no slot for it, and a mod cannot make one: every
    /// player slot has a network id the server created, and every insert or removal is a
    /// transaction the server checks (InteractableSlotClientChangeTransactionNetworkMessage). So an
    /// item goes in like this: the player lets go of it with the hand in the zone, the game
    /// releases it as it would anywhere (its own release and throw messages), and then the mod
    /// hides it on this PC only: renderers, lights and colliders off, rigidbodies kinematic, its
    /// handles not targetable (InteractableHandle.SetOverrideCanBeTargeted(false)), parked at your
    /// body. Nothing is sent by the mod. Taking it out undoes all that, puts it at the hand and
    /// asks the game to insert it into the hand slot (SnowbreedInteractor.TryInsertItemIntoSlot),
    /// which is the game's own transaction, exactly as if the hand had grabbed it.
    ///
    /// Consequences, all logged: to the server and other players the item is a loose item where it
    /// fell, so a teammate can pick it up (it then leaves the backpack); the item belongs to the
    /// scene and is gone when the scene ends; and floppies are counted at the end of a mission only
    /// from your slots, which <see cref="BeforeFloppyCollection"/> handles.
    /// </summary>
    public static class Bag
    {
        public sealed class Stored
        {
            public SnowbreedInteractor Interactor;
            public ClientSnowbreedItem Item;
            public SnowbreedInteractableHandle Handle;
            public readonly List<SnowbreedInteractableHandle> Handles = new List<SnowbreedInteractableHandle>();
            public IntPtr ItemPtr;
            public string Name;
            public bool IsFloppy;
            public double At;
            public readonly List<(Renderer r, bool was)> Renderers = new List<(Renderer, bool)>();
            public readonly List<(Light l, bool was)> Lights = new List<(Light, bool)>();
            public readonly List<(Collider c, bool was)> Colliders = new List<(Collider, bool)>();
            public readonly List<(Rigidbody b, bool kinematic, bool detect)> Bodies = new List<(Rigidbody, bool, bool)>();
            public int Reasserts;
        }

        private static readonly List<Stored> Stack = new List<Stored>();
        public static int Count => Stack.Count;

        private static int _frame;
        private static double _nextCheck, _nextStatus = 60.0;
        private static int _stored, _retrieved, _refused, _lost, _floppiesSlotted, _floppiesUncounted;

        // ---------------------------------------------------------------- per frame

        public static void Tick()
        {
            _frame++;
            Game.Refresh();
            var s = Settings.Current;
            if (Clock.Now >= _nextCheck) { _nextCheck = Clock.Now + 0.25; Check(); }
            Park();
            if (!Game.Ready || Guard.Tripped != null) { Indicator.Hide(); return; }

            foreach (var h in Game.Hands) TickHand(h, s);

            if (s.Keys && Keys.BeginFrame())
            {
                if (Keys.Down(Keys.F5)) LogContents("F5");
                if (Keys.Down(Keys.F6)) KeyStore();
                if (Keys.Down(Keys.F7)) KeyRetrieve();
            }

            UpdateIndicator(s);
            if (Clock.Now >= _nextStatus) { _nextStatus = Clock.Now + 60.0; Status(); }
        }

        private static void TickHand(Game.HandState h, Settings s)
        {
            var pos = h.Position;
            h.WasInZone = h.InZone;
            h.InZone = InZone(pos, s, out var dist);
            if (h.InZone != h.WasInZone)
            {
                if (h.InZone) Game.Pulse(h, 0.03f, 0.4f);
                if (s.Verbose) Log.Line($"zone: {h.Name} hand {(h.InZone ? "entered" : "left")} ({dist * 100f:0} cm from the centre)");
            }

            // Release detection: the hand held a handle last frame and holds nothing (or another
            // handle) now. The release happened between the two frames, so either frame being in
            // the zone counts.
            var held = h.Held();
            var heldPtr = held?.Pointer ?? IntPtr.Zero;
            if (h.HeldPtr != IntPtr.Zero && heldPtr != h.HeldPtr && heldPtr == IntPtr.Zero && (h.InZone || h.WasInZone) && s.Enabled)
                OnReleasedInZone(h, h.HeldHandle);
            h.HeldHandle = held;
            h.HeldPtr = heldPtr;

            // Retrieval: a grip press with an empty hand in the zone. The game handles the press
            // first; the pop waits a frame and only happens if the game did not grab something.
            var grabbing = h.IsGrabbing;
            if (grabbing && !h.WasGrabbing && h.InZone && s.GripRetrieve && heldPtr == IntPtr.Zero && Stack.Count > 0)
            {
                h.PopAtFrame = _frame + 1;
                h.PopWhy = "grip in the zone";
            }
            h.WasGrabbing = grabbing;
            if (h.PopAtFrame >= 0 && _frame >= h.PopAtFrame)
            {
                h.PopAtFrame = -1;
                if (h.Held() != null) Log.Line($"retrieve: {h.Name} hand gripped in the zone but the game gave it something else to hold; nothing taken out");
                else Retrieve(h, h.PopWhy);
            }
        }

        public static bool InZone(Vector3 p, Settings s, out float dist)
        {
            dist = float.MaxValue;
            var head = Game.Head;
            if (!Game.Alive(head)) return false;
            var fwd = head.forward; fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-4f) { fwd = -head.up; fwd.y = 0f; }   // looking straight up or down
            if (fwd.sqrMagnitude < 1e-4f) return false;
            fwd.Normalize();
            var right = new Vector3(fwd.z, 0f, -fwd.x);
            var centre = head.position + Vector3.up * s.ZoneUp - fwd * s.ZoneBack + right * s.ZoneRight;
            dist = Vector3.Distance(p, centre);
            return dist <= s.ZoneRadius;
        }

        // ---------------------------------------------------------------- store

        private static void OnReleasedInZone(Game.HandState h, SnowbreedInteractableHandle handle)
        {
            try
            {
                if (!Game.Alive(handle)) { Log.Line($"store: {h.Name} hand let go in the zone, but the handle is already gone"); return; }
                var it = Game.InteractorOf(handle);
                if (it == null) { Log.Line($"store: {h.Name} hand let go of a handle in the zone that is not an item (no interactor); ignored"); return; }
                Store(h, handle, it, "let go in the zone");
            }
            catch (Exception e) { Log.Fail("storing a released item", e); }
        }

        /// <summary>Puts an item that the game has just released (or that F6 releases) into the backpack.</summary>
        private static bool Store(Game.HandState h, SnowbreedInteractableHandle handle, SnowbreedInteractor it, string why)
        {
            var s = Settings.Current;
            var item = it.Item;
            var name = Describe(item);
            // The game must have let go of it: not in any slot, not held by anyone. Checked first,
            // so an item the game put into one of its own slots is never reported as refused.
            if (handle.IsInsertedIntoSlot) { Log.Line($"store: {name} went into a game slot when released ({SlotName(handle)}); left there"); return false; }
            if (HeldBySomeone(item, out var holder)) { Log.Line($"store: {name} is still held ({holder}); not stored"); return false; }
            if (!Accepts(h, handle, item, out var reason))
            {
                _refused++;
                Log.Headline($"store REFUSED ({why}, {h.Name} hand): {name}: {reason}. The game dropped it as usual.");
                Game.Pulse(h, 0.02f, 0.25f);
                return false;
            }
            if (Stack.Count >= s.Capacity)
            {
                _refused++;
                Log.Headline($"store REFUSED ({why}, {h.Name} hand): {name}: the backpack is full ({Stack.Count}/{s.Capacity}). The game dropped it as usual.");
                Game.Pulse(h, 0.02f, 0.25f);
                return false;
            }
            var others = Game.OtherPlayers();
            if (!s.Coop && others > 0)
            {
                _refused++;
                Log.Headline($"store REFUSED ({why}, {h.Name} hand): {name}: {others} other player(s) in the session and `coop = off`. The game dropped it as usual.");
                return false;
            }
            foreach (var e in Stack) if (e.ItemPtr == item.Pointer) { Log.Line($"store: {name} is already in the backpack"); return false; }

            var entry = new Stored { Interactor = it, Item = item, Handle = handle, ItemPtr = item.Pointer, Name = name, IsFloppy = item.TryCast<FloppyDiskItem>() != null, At = Clock.Now };
            try
            {
                var handles = it.Handles;
                if (handles != null) for (var i = 0; i < handles.Count; i++) { var x = handles[i]; if (Game.Alive(x)) entry.Handles.Add(x); }
            }
            catch (Exception e) { Log.Fail("reading an item's handles", e); }
            if (entry.Handles.Count == 0) entry.Handles.Add(handle);

            if (!Guard.Enter("hide an item")) return false;
            try { Hide(entry); }
            finally { Guard.Leave("hide an item"); }

            Stack.Add(entry);
            _stored++;
            Game.Pulse(h, 0.08f, 0.9f);
            Log.Headline($"stored ({why}, {h.Name} hand): {name}. The backpack holds {Stack.Count}/{s.Capacity}: {Contents()}" +
                         (others > 0 ? $". Note: {others} other player(s) in the session see it as a loose item where it fell and can pick it up." : ""));
            return true;
        }

        private static bool Accepts(Game.HandState h, SnowbreedInteractableHandle handle, ClientSnowbreedItem item, out string reason)
        {
            if (Settings.Current.Accept == "floppies")
            {
                var floppy = item.TryCast<FloppyDiskItem>() != null;
                reason = floppy ? "a floppy disk" : "not a floppy disk and `accept = floppies`";
                return floppy;
            }
            // By item type. 0.1.0 asked HandBehaviour.wristSlot, which is the combat-device power
            // slot, so it refused every floppy and booster (test of 2026-12-10). The types below are
            // ClientPlayerEquipment.WristSlotAcceptedTypes from the game's static constructor:
            // what a wrist or hand keeps besides guns, melee weapons, ammo and junk.
            string kind = null;
            if (item.TryCast<FloppyDiskItem>() != null) kind = "a floppy disk";
            else if (item.TryCast<BoosterItem>() != null) kind = "a booster (syringe)";
            else if (item.TryCast<ClientExplosiveItem>() != null) kind = "an explosive (grenade)";
            else if (item.TryCast<HarvesterKeyHeadItem>() != null) kind = "a key head";
            else if (item.TryCast<GeneratorFuelCell>() != null) kind = "a fuel cell";
            else if (item.TryCast<GrabbableItem>() != null) kind = "a grabbable mission item";
            reason = kind ?? $"not a wrist item ({Game.TypeName(item)}; guns, melee weapons, ammo and junk stay out)";
            return kind != null;
        }

        /// <summary>
        /// Held by another player, or one of its handles is in one of your hand slots. The item's
        /// own IsGrabbed flag is not trusted alone: it may lag the hand slot by a frame.
        /// </summary>
        private static bool HeldBySomeone(ClientSnowbreedItem item, out string holder)
        {
            holder = null;
            try { if (item.IsGrabbedRemotely) { holder = "another player"; return true; } } catch { }
            foreach (var h in Game.Hands)
            {
                var held = h.Held();
                if (held == null) continue;
                var it = Game.InteractorOf(held);
                if (it != null && Game.Alive(it.Item) && it.Item.Pointer == item.Pointer) { holder = $"your {h.Name} hand"; return true; }
            }
            return false;
        }

        // ---------------------------------------------------------------- hide, park, restore

        private static void Hide(Stored e)
        {
            var go = e.Item.Behaviour?.gameObject;
            if (Game.Alive(go))
            {
                foreach (var r in go.GetComponentsInChildren<Renderer>(true)) if (Game.Alive(r)) { e.Renderers.Add((r, r.enabled)); r.enabled = false; }
                foreach (var l in go.GetComponentsInChildren<Light>(true)) if (Game.Alive(l)) { e.Lights.Add((l, l.enabled)); l.enabled = false; }
                foreach (var c in go.GetComponentsInChildren<Collider>(true)) if (Game.Alive(c)) { e.Colliders.Add((c, c.enabled)); c.enabled = false; }
                foreach (var b in go.GetComponentsInChildren<Rigidbody>(true))
                    if (Game.Alive(b))
                    {
                        e.Bodies.Add((b, b.isKinematic, b.detectCollisions));
                        if (!b.isKinematic) { b.velocity = Vector3.zero; b.angularVelocity = Vector3.zero; }
                        b.isKinematic = true;
                        b.detectCollisions = false;
                    }
            }
            else Log.Line($"hide: {e.Name} has no item GameObject; only its handles are made untargetable");
            foreach (var x in e.Handles) SetTargetable(x, false);
        }

        private static void Restore(Stored e)
        {
            foreach (var (r, was) in e.Renderers) if (Game.Alive(r)) r.enabled = was;
            foreach (var (l, was) in e.Lights) if (Game.Alive(l)) l.enabled = was;
            foreach (var (c, was) in e.Colliders) if (Game.Alive(c)) c.enabled = was;
            foreach (var (b, kin, det) in e.Bodies) if (Game.Alive(b)) { b.isKinematic = kin; b.detectCollisions = det; }
            foreach (var x in e.Handles) SetTargetable(x, true);
        }

        private static void SetTargetable(SnowbreedInteractableHandle x, bool targetable)
        {
            if (!Game.Alive(x)) return;
            try { x.SetOverrideCanBeTargeted(targetable ? new Il2CppSystem.Nullable<bool>() : new Il2CppSystem.Nullable<bool>(false)); }
            catch (Exception ex) { Log.Fail("InteractableHandle.SetOverrideCanBeTargeted", ex); }
        }

        /// <summary>Stored items ride along inside your body, out of reach of your hands, so they are never left behind in another room.</summary>
        private static void Park()
        {
            if (Stack.Count == 0 || !Game.Alive(Game.Head)) return;
            var p = Game.Head.position + Vector3.down * 0.6f;
            foreach (var e in Stack)
            {
                try { var tr = e.Item.Behaviour?.transform; if (Game.Alive(tr)) tr.position = p; }
                catch { }
            }
        }

        /// <summary>Four times a second: drops entries the game took back, re-hides anything the game showed again.</summary>
        private static void Check()
        {
            for (var i = Stack.Count - 1; i >= 0; i--)
            {
                var e = Stack[i];
                string gone = null;
                try
                {
                    if (!Game.Alive(e.Item) || !Game.Alive(e.Interactor) || !Game.Alive(e.Handle)) gone = "the game destroyed it (scene end or the item was removed)";
                    else if (e.Handle.IsDisposed) gone = "the game disposed of it";
                    else if (!Game.Alive(e.Item.Behaviour)) gone = "its GameObject was destroyed (scene end, or the game removed it)";
                    else if (HeldBySomeone(e.Item, out var holder)) gone = $"{holder} picked it up";
                    else if (e.Handle.IsInsertedIntoSlot) gone = $"the game put it into a slot ({SlotName(e.Handle)})";
                }
                catch (Exception ex) { gone = $"it could not be read any more ({ex.GetType().Name})"; }
                if (gone != null)
                {
                    Stack.RemoveAt(i);
                    _lost++;
                    try { if (Game.Alive(e.Item)) Restore(e); } catch { }
                    Log.Headline($"LEFT the backpack: {e.Name}{(e.IsFloppy ? " (a floppy disk)" : "")}: {gone}. The backpack holds {Stack.Count}: {Contents()}");
                    continue;
                }
                // The game may switch a renderer back on (item state messages); keep it hidden.
                foreach (var (r, _) in e.Renderers)
                {
                    if (!Game.Alive(r) || !r.enabled) continue;
                    r.enabled = false;
                    if (e.Reasserts++ < 3) Log.Line($"hide: the game showed {e.Name} again ({r.name}); hidden again");
                }
            }
        }

        // ---------------------------------------------------------------- retrieve

        /// <summary>Takes the top item out into the hand, through the game's own slot insert.</summary>
        public static bool Retrieve(Game.HandState h, string why)
        {
            if (Stack.Count == 0) { Log.Line($"retrieve ({why}, {h.Name} hand): the backpack is empty"); Game.Pulse(h, 0.02f, 0.25f); return false; }
            if (h.Held() != null) { Log.Line($"retrieve ({why}, {h.Name} hand): the hand already holds something"); return false; }
            var e = Stack[Stack.Count - 1];
            Stack.RemoveAt(Stack.Count - 1);
            return InsertInto(e, h.HandSlot, $"{h.Name} hand", why, h);
        }

        /// <summary>
        /// Shows the item, puts it at the slot and asks the game to insert it. On a refusal the item
        /// goes back on the stack, hidden again, so nothing is dropped by the mod.
        /// </summary>
        private static bool InsertInto(Stored e, SnowbreedInteractableHandleSlot slot, string slotName, string why, Game.HandState pulse)
        {
            if (!Game.Alive(e.Item) || !Game.Alive(e.Interactor)) { _lost++; Log.Headline($"retrieve ({why}): {e.Name} is gone (the game destroyed it); removed from the backpack"); return false; }
            if (!Guard.Enter("insert an item into a slot")) { Stack.Add(e); return false; }
            var ok = false;
            try
            {
                Restore(e);
                try
                {
                    var tr = e.Item.Behaviour?.transform;
                    if (Game.Alive(tr) && pulse != null) { tr.position = pulse.Position; tr.rotation = pulse.Rotation; }
                }
                catch { }
                ok = e.Interactor.TryInsertItemIntoSlot(slot);
                var inserted = ok && slot.HasInteractableInserted && e.Handle.IsInsertedIntoSlot;
                if (!inserted)
                {
                    Log.Headline($"retrieve ({why}): the game did not insert {e.Name} into the {slotName} slot (TryInsertItemIntoSlot returned {ok}); it stays in the backpack");
                    Hide(e);
                    Stack.Add(e);
                    if (pulse != null) Game.Pulse(pulse, 0.02f, 0.25f);
                    return false;
                }
            }
            catch (Exception ex)
            {
                Log.Fail($"inserting an item into the {slotName} slot", ex);
                try { if (Game.Alive(e.Item) && !e.Handle.IsInsertedIntoSlot) { Hide(e); Stack.Add(e); Log.Line($"retrieve: {e.Name} stays in the backpack after the failure"); } } catch { }
                return false;
            }
            finally { Guard.Leave("insert an item into a slot"); }
            _retrieved++;
            if (pulse != null) Game.Pulse(pulse, 0.08f, 0.9f);
            Log.Headline($"retrieved ({why}) into the {slotName}: {e.Name}. The backpack holds {Stack.Count}: {Contents()}");
            return true;
        }

        // ---------------------------------------------------------------- mission end

        /// <summary>
        /// Called (Harmony prefix on SessionTrackingModule.HandleOnPreSessionStateChangedEvent, only
        /// for the state Ended) just before the game runs CollectFloppiesOnPlayer. That method runs
        /// on every session state change (0.1.0 hooked it directly and so fired at mission start
        /// too), but only the Ended call matters: it counts the floppy disks in your hand, power
        /// and wrist slots (PlayerEquipment.HandleSlots) and nothing else. Floppies still in the
        /// backpack would not count, so they go into your empty wrist slots, then empty hand slots,
        /// through the game's own insert. Floppies left over (more floppies than empty slots) are
        /// logged; the mod does not credit anything itself.
        /// </summary>
        public static void BeforeFloppyCollection()
        {
            var floppies = 0;
            foreach (var e in Stack) if (e.IsFloppy) floppies++;
            Log.Headline($"mission end: the game is counting the floppy disks in your slots now. The backpack holds {Stack.Count} item(s), {floppies} floppy disk(s): {Contents()}");
            if (floppies == 0) return;
            if (!Settings.Current.MissionEndFloppies) { _floppiesUncounted += floppies; Log.Headline($"mission end: `mission_end_floppies = off`, so the {floppies} floppy disk(s) in the backpack are NOT counted"); return; }
            if (!Game.Ready) Game.Refresh();
            // The slots the game counts are PlayerEquipment.HandleSlots, so the candidates come from
            // the equipment itself: its wrist slots first, then its hand slots. The game's own
            // CanAcceptInteractable decides (type, and that the slot has room).
            var slots = new List<(SnowbreedInteractableHandleSlot slot, string name)>();
            var eq = Game.Alive(Game.LeftHand.Equipment) ? Game.LeftHand.Equipment : Game.RightHand.Equipment;
            if (Game.Alive(eq))
            {
                try { slots.Add((eq.LeftWristSlot, "left wrist")); slots.Add((eq.RightWristSlot, "right wrist")); slots.Add((eq.LeftHandSlot, "left hand")); slots.Add((eq.RightHandSlot, "right hand")); }
                catch (Exception ex) { Log.Fail("reading the equipment's slots at mission end", ex); }
            }
            if (slots.Count == 0)
            {
                Log.Line("mission end: no ClientPlayerEquipment; trying the hands' own wrist item and hand slots");
                slots.Add((Game.LeftHand.ItemSlot, "left wrist")); slots.Add((Game.RightHand.ItemSlot, "right wrist"));
                slots.Add((Game.LeftHand.HandSlot, "left hand")); slots.Add((Game.RightHand.HandSlot, "right hand"));
            }
            foreach (var (slot, name) in slots) Log.Line($"mission end: candidate {name} slot {Game.TypeName(slot)}, {(Game.Alive(slot) && slot.HasInteractableInserted ? "holds an item" : "empty")}");
            for (var i = Stack.Count - 1; i >= 0; i--)
            {
                var e = Stack[i];
                if (!e.IsFloppy) continue;
                var placed = false;
                foreach (var (slot, name) in slots)
                {
                    try
                    {
                        if (!Game.Alive(slot) || slot.HasInteractableInserted) continue;
                        if (!slot.CanAcceptInteractable(e.Handle)) { Log.Line($"mission end: the {name} slot does not take {e.Name}"); continue; }
                    }
                    catch (Exception ex) { Log.Fail($"checking the {name} slot at mission end", ex); continue; }
                    Stack.RemoveAt(i);
                    if (InsertInto(e, slot, name, "mission end", null)) { placed = true; _floppiesSlotted++; }
                    else { var j = Stack.IndexOf(e); if (j >= 0 && j != i) { Stack.RemoveAt(j); Stack.Insert(i, e); } }
                    break;
                }
                if (!placed) { _floppiesUncounted++; Log.Headline($"mission end: {e.Name} stays in the backpack and is NOT counted by the game: no empty slot took it"); }
            }
        }

        public static void OnScene(string what)
        {
            if (Stack.Count == 0) return;
            Log.Line($"scene {what}: the backpack holds {Stack.Count}: {Contents()}. Items belong to their scene; any the scene took with it are reported as they disappear.");
        }

        // ---------------------------------------------------------------- desktop keys

        private static Game.HandState HandWith(bool holding)
        {
            if ((Game.RightHand.Held() != null) == holding) return Game.RightHand;
            if ((Game.LeftHand.Held() != null) == holding) return Game.LeftHand;
            return null;
        }

        /// <summary>F6: stores what a hand holds, without the zone. The game releases it first (the hand slot's own removal), then it is stored as if let go in the zone.</summary>
        private static void KeyStore()
        {
            var h = HandWith(true);
            if (h == null) { Log.Headline("F6: neither hand holds anything to store"); return; }
            var handle = h.Held();
            var it = Game.InteractorOf(handle);
            if (it == null) { Log.Headline($"F6: the {h.Name} hand holds something that is not an item"); return; }
            if (!Accepts(h, handle, it.Item, out var reason)) { _refused++; Log.Headline($"F6: {Describe(it.Item)} is not stored: {reason}; it stays in the {h.Name} hand"); return; }
            if (Stack.Count >= Settings.Current.Capacity) { _refused++; Log.Headline($"F6: the backpack is full ({Stack.Count}/{Settings.Current.Capacity}); it stays in the {h.Name} hand"); return; }
            if (!Guard.Enter("release from a hand slot")) return;
            try
            {
                // The game's slot removal: the same call a release ends in (InteractableSlot.RemoveInteractable at the hand's pose).
                h.HandSlot.RemoveInteractable(h.Position, h.Rotation, false, false);
            }
            catch (Exception e) { Log.Fail("releasing the held item for F6", e); return; }
            finally { Guard.Leave("release from a hand slot"); }
            h.HeldHandle = null; h.HeldPtr = IntPtr.Zero;   // no zone release on the next frame
            if (handle.IsInsertedIntoSlot) { Log.Headline($"F6: the game did not release {Describe(it.Item)} from the {h.Name} hand"); return; }
            Store(h, handle, it, "F6");
        }

        private static void KeyRetrieve()
        {
            var h = HandWith(false);
            if (h == null) { Log.Headline("F7: both hands are full"); return; }
            Retrieve(h, "F7");
        }

        // ---------------------------------------------------------------- indicator and logging

        private static void UpdateIndicator(Settings s)
        {
            if (!s.Indicator) { Indicator.Hide(); return; }
            Game.HandState shown = null;
            foreach (var h in Game.Hands) if (h.InZone) { shown = h; break; }
            if (shown == null) { Indicator.Hide(); return; }
            Color c;
            var held = shown.HeldHandle;
            if (held != null)
            {
                var it = Game.InteractorOf(held);
                var ok = it != null && Accepts(shown, held, it.Item, out _) && Stack.Count < s.Capacity && s.Enabled;
                c = ok ? new Color(0.2f, 1f, 0.3f) : new Color(1f, 0.25f, 0.2f);
            }
            else c = Stack.Count > 0 ? new Color(0.25f, 0.55f, 1f) : new Color(0.6f, 0.6f, 0.6f);
            Indicator.Show(shown.Position, c);
        }

        public static string Describe(ClientSnowbreedItem item)
        {
            if (!Game.Alive(item)) return "(gone)";
            var sb = new StringBuilder();
            try { sb.Append(item.GetIl2CppType().Name); } catch { sb.Append("item"); }
            try { var d = item.Data; if (d != null && !string.IsNullOrEmpty(d.Name)) sb.Append(" `").Append(d.Name).Append('`'); } catch { }
            try { sb.Append(" #").Append(item.NetId.ToString(CultureInfo.InvariantCulture)); } catch { }
            return sb.ToString();
        }

        private static string SlotName(SnowbreedInteractableHandle h)
        {
            try { var s = h.Slot; return s == null ? "unknown" : s.GetIl2CppType().Name; } catch { return "unknown"; }
        }

        public static string Contents()
        {
            if (Stack.Count == 0) return "empty";
            var sb = new StringBuilder();
            for (var i = Stack.Count - 1; i >= 0; i--) sb.Append(i == Stack.Count - 1 ? "top " : ", ").Append(Stack[i].Name);
            return sb.ToString();
        }

        private static void LogContents(string why)
        {
            Log.Headline($"{why}: the backpack holds {Stack.Count}/{Settings.Current.Capacity}: {Contents()}");
            Status();
        }

        public static void Status()
        {
            Log.Line($"status: {Stack.Count} in the backpack; this session stored {_stored}, retrieved {_retrieved}, refused {_refused}, left the backpack {_lost}; " +
                     $"mission-end floppies put into slots {_floppiesSlotted}, not counted {_floppiesUncounted}; game {(Game.Ready ? "ready" : "not ready")}; " +
                     $"other players {Game.OtherPlayers()}; failures: {Log.FailureSummary()}");
        }
    }

    /// <summary>A small dot at the hand while it is in the zone. Local only, no collider.</summary>
    public static class Indicator
    {
        private static GameObject _dot;
        private static Material _mat;
        private static bool _failed;

        public static void Show(Vector3 at, Color c)
        {
            if (_failed) return;
            try
            {
                if (!Game.Alive(_dot)) Create();
                if (_dot == null) return;
                _dot.transform.position = at;
                _mat.color = c;
                if (!_dot.activeSelf) _dot.SetActive(true);
            }
            catch (Exception e) { _failed = true; Log.Fail("showing the zone indicator", e); }
        }

        public static void Hide()
        {
            try { if (Game.Alive(_dot) && _dot.activeSelf) _dot.SetActive(false); } catch { }
        }

        private static void Create()
        {
            Shader sh = null;
            foreach (var n in new[] { "Sprites/Default", "Vertigo/SimpleLit/Albedo", "Universal Render Pipeline/Unlit" })
            {
                sh = Shader.Find(n);
                if (sh != null) { Log.Line($"indicator: shader `{n}`"); break; }
            }
            if (sh == null) { _failed = true; Log.Line("indicator: no usable shader found; no dot is drawn"); return; }
            _dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _dot.name = "Backpack zone indicator";
            var col = _dot.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.Destroy(col);
            _dot.transform.localScale = Vector3.one * 0.035f;
            _mat = new Material(sh);
            var r = _dot.GetComponent<Renderer>();
            r.sharedMaterial = _mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            UnityEngine.Object.DontDestroyOnLoad(_dot);
            _dot.SetActive(false);
        }
    }
}
