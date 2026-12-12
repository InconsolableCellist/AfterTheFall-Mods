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
    /// What "in the backpack" means (0.2.0). The item goes into a real slot of the player, the
    /// way the game keeps an item on the wrist or in the selection wheel: one of the slots of the
    /// inventory container the player does not use (<see cref="Game.BagSlots"/>, chosen by
    /// <see cref="Plan.Storage"/>). The insert is the game's own (SnowbreedInteractor.TryInsertItemIntoSlot),
    /// so ClientInteractableSlotNetworking sends it to the server as a slot transaction and every
    /// PC sees the item in this player's slot, not on the ground. Then the slot hides it with the
    /// game's own InteractableSlot.SetInteractableHidden, which is what SelectionWheelHandleSlotBehaviour.OnDisable
    /// does to every wheel item when the wheel closes; the hide is a networked slot action too.
    /// On this PC the item's renderers are also switched off and its handles made untargetable,
    /// in case the slot has no view that reacts to the hide.
    ///
    /// 0.1.x let the game drop the item and hid it on this PC only, so other players saw it on
    /// the floor and could take it, and LootBeam kept marking it as a dropped item.
    ///
    /// Taking an item out unhides the slot and moves the item into the hand slot with the game's
    /// slot-to-slot move, InteractableSlot.SwapWithSlot (0.2.1; see <see cref="Plan.RouteOut"/>).
    ///
    /// 0.2.1: the game itself moves items out of the selection wheel's single-hand slots into
    /// the holster container, wrists included, the frame after one goes in
    /// (ClientPlayerEquipment.UpdateWristSlotState). A prefix (<see cref="Patches"/>) stops that
    /// for backpack slots, so a stored item never reaches a wrist.
    /// </summary>
    public static class Bag
    {
        public sealed class Stored
        {
            public SnowbreedInteractor Interactor;
            public ClientSnowbreedItem Item;
            public SnowbreedInteractableHandle Handle;
            public readonly List<SnowbreedInteractableHandle> Handles = new List<SnowbreedInteractableHandle>();
            public SnowbreedInteractableHandleSlot Slot;
            public IntPtr ItemPtr;
            public string Name;
            public bool IsFloppy;
            public double At;
            public readonly List<(Renderer r, bool was)> Renderers = new List<(Renderer, bool)>();
            public readonly List<(Light l, bool was)> Lights = new List<(Light, bool)>();
            public int Reasserts;
        }

        private static readonly List<Stored> Stack = new List<Stored>();
        public static int Count => Stack.Count;

        /// <summary>The backpack slot an insert is going into right now, or zero.</summary>
        private static IntPtr _claimed;
        private static int _movesBlocked;

        /// <summary>
        /// True when <paramref name="slot"/> is a backpack slot holding (or about to hold) a stored
        /// item. Asked by the prefix on ClientPlayerEquipment.MoveItemsFromSlotToContainer.
        /// </summary>
        public static bool Keeps(SnowbreedInteractableHandleSlot slot)
        {
            if (!Game.Alive(slot)) return false;
            var p = slot.Pointer;
            if (p == _claimed) return true;
            foreach (var e in Stack) if (Game.Alive(e.Slot) && e.Slot.Pointer == p) return true;
            return false;
        }

        /// <summary>Called by the prefix each time it stops the game's move of a slot's item.</summary>
        public static void NoteBlockedMove(SnowbreedInteractableHandleSlot slot, bool mine)
        {
            _movesBlocked++;
            if (_movesBlocked > 5 && !Settings.Current.Verbose) return;
            string what = "?";
            try { var hd = slot.Interactable?.TryCast<SnowbreedInteractableHandle>(); what = Describe(Game.InteractorOf(hd)?.Item); } catch { }
            Log.Line($"slot guard: kept {what} in {(mine ? "your backpack slot" : "another player's hidden slot")} ({Game.TypeName(slot)}); the game wanted to move it into the active inventory container (your wrist or holster){(_movesBlocked == 5 ? ". Later ones are logged only with log_verbose on." : "")}");
        }

        private static int _frame;
        private static double _nextCheck, _nextStatus = 60.0;
        private static int _stored, _retrieved, _refused, _lost, _adopted, _floppiesSlotted, _floppiesUncounted;

        // ---------------------------------------------------------------- per frame

        public static void Tick()
        {
            _frame++;
            Game.Refresh();
            var s = Settings.Current;
            if (Clock.Now >= _nextCheck) { _nextCheck = Clock.Now + 0.25; Check(); Adopt(); }
            NameTags.Tick(s);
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

            // Release detection: the hand held a handle last frame and holds nothing now. The
            // release happened between the two frames, so either frame being in the zone counts.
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

        /// <summary>The backpack's capacity now: the setting, capped by the slots it has.</summary>
        public static int Capacity => Plan.Capacity(Settings.Current.Capacity, Game.BagSlots.Count);

        /// <summary>Puts an item that the game has just released (or that F6 releases) into a backpack slot.</summary>
        private static bool Store(Game.HandState h, SnowbreedInteractableHandle handle, SnowbreedInteractor it, string why)
        {
            var item = it.Item;
            var name = Describe(item);
            // The game must have let go of it: not in any slot, not held by anyone. Checked first,
            // so an item the game put into one of its own slots is never reported as refused.
            if (handle.IsInsertedIntoSlot) { Log.Line($"store: {name} went into a game slot when released ({SlotName(handle)}); left there"); return false; }
            if (HeldBySomeone(item, out var holder)) { Log.Line($"store: {name} is still held ({holder}); not stored"); return false; }
            if (!Accepts(item, out var reason)) return Refuse(h, why, name, reason);
            var blocked = Plan.StoreBlocked(Patches.MoveGuardInstalled);
            if (blocked != null) return Refuse(h, why, name, blocked);
            if (Game.BagSlots.Count == 0) return Refuse(h, why, name, $"there are no backpack slots ({Game.BagSlotsWhere})");
            if (Stack.Count >= Capacity) return Refuse(h, why, name, $"the backpack is full ({Stack.Count}/{Capacity})");
            foreach (var e in Stack) if (e.ItemPtr == item.Pointer) { Log.Line($"store: {name} is already in the backpack"); return false; }

            var entry = new Stored { Interactor = it, Item = item, Handle = handle, ItemPtr = item.Pointer, Name = name, IsFloppy = item.TryCast<FloppyDiskItem>() != null, At = Clock.Now };
            try
            {
                var handles = it.Handles;
                if (handles != null) for (var i = 0; i < handles.Count; i++) { var x = handles[i]; if (Game.Alive(x)) entry.Handles.Add(x); }
            }
            catch (Exception e) { Log.Fail("reading an item's handles", e); }
            if (entry.Handles.Count == 0) entry.Handles.Add(handle);

            var tried = new StringBuilder();
            for (var i = 0; i < Game.BagSlots.Count; i++)
            {
                var slot = Game.BagSlots[i];
                if (!Game.Alive(slot) || slot.HasInteractableInserted) continue;
                bool takes;
                try { takes = slot.CanAcceptInteractable(handle); }
                catch (Exception e) { Log.Fail("asking a backpack slot whether it takes an item", e); takes = false; }
                if (!takes) { tried.Append(tried.Length > 0 ? ", " : "").Append($"slot {i + 1} ({Game.TypeName(slot)}) does not take it"); continue; }
                // Claimed before the insert: the game's move out of this slot is blocked from the
                // moment the item lands, whatever runs in between (Patches.MovePrefix asks Keeps).
                _claimed = slot.Pointer;
                bool inserted;
                try { inserted = Insert(entry, slot, $"backpack slot {i + 1}"); }
                finally { _claimed = IntPtr.Zero; }
                if (!inserted)
                {
                    tried.Append(tried.Length > 0 ? ", " : "").Append($"slot {i + 1} refused the insert");
                    if (handle.IsInsertedIntoSlot) break;   // it went somewhere else; nothing more to try
                    continue;
                }
                entry.Slot = slot;
                HideInSlot(entry);
                Stack.Add(entry);
                _stored++;
                Game.Pulse(h, 0.08f, 0.9f);
                Sound.Store(h.Position);
                Log.Headline($"stored ({why}, {h.Name} hand): {name} in backpack slot {i + 1} ({Game.TypeName(slot)}). The backpack holds {Stack.Count}/{Capacity}: {Contents()}");
                return true;
            }
            return Refuse(h, why, name, tried.Length > 0 ? $"no backpack slot took it: {tried}" : "every backpack slot is in use");
        }

        private static bool Refuse(Game.HandState h, string why, string name, string reason)
        {
            _refused++;
            Log.Headline($"store REFUSED ({why}, {h.Name} hand): {name}: {reason}. The game dropped it as usual.");
            Game.Pulse(h, 0.02f, 0.25f);
            return false;
        }

        private static bool Accepts(ClientSnowbreedItem item, out string reason)
        {
            if (Settings.Current.Accept == "floppies")
            {
                var floppy = item.TryCast<FloppyDiskItem>() != null;
                reason = floppy ? "a floppy disk" : "not a floppy disk and `accept = floppies`";
                return floppy;
            }
            // By item type: ClientPlayerEquipment.WristSlotAcceptedTypes from the game's static
            // constructor, what a wrist keeps besides guns, melee weapons, ammo and junk.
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

        /// <summary>The game's own insert, checked afterwards: the handle must be in that very slot.</summary>
        private static bool Insert(Stored e, SnowbreedInteractableHandleSlot slot, string slotName)
        {
            if (!Guard.Enter("insert an item into a slot")) return false;
            try
            {
                var ok = e.Interactor.TryInsertItemIntoSlot(slot);
                var there = IsIn(e.Handle, slot);
                if (!there) Log.Line($"insert: {e.Name} into the {slotName}: TryInsertItemIntoSlot returned {ok}, the item is {(e.Handle.IsInsertedIntoSlot ? "in " + SlotName(e.Handle) : "in no slot")}");
                return there;
            }
            catch (Exception ex) { Log.Fail($"inserting an item into the {slotName}", ex); return false; }
            finally { Guard.Leave("insert an item into a slot"); }
        }

        /// <summary>
        /// Moves a stored item from its backpack slot into an empty <paramref name="target"/> slot
        /// (a hand, or a wrist at mission end), checked afterwards. The item is in a slot, so the
        /// game's insert would refuse it (<see cref="Plan.RouteOut"/>); the move is the game's
        /// InteractableSlot.SwapWithSlot, which removes it from the backpack slot and inserts it
        /// into the target in one networked step, as the game's own containers do.
        /// </summary>
        private static bool MoveOut(Stored e, SnowbreedInteractableHandleSlot target, string slotName)
        {
            bool inSlot;
            try { inSlot = e.Handle.IsInsertedIntoSlot; } catch { inSlot = true; }
            if (Plan.RouteOut(inSlot) == Plan.MoveRoute.Insert) return Insert(e, target, slotName);   // not in a slot after all (the game took it out): a plain insert
            if (!Game.Alive(target) || !Game.Alive(e.Slot)) return false;
            if (!Guard.Enter("move an item out of a backpack slot")) return false;
            try
            {
                bool can;
                try { can = target.CanSwapWithSlot(e.Slot); }
                catch (Exception ex) { Log.Fail("InteractableSlot.CanSwapWithSlot", ex); can = false; }
                var ok = can && target.SwapWithSlot(e.Slot);
                var there = IsIn(e.Handle, target);
                if (!there) Log.Line($"move: {e.Name} into the {slotName}: CanSwapWithSlot {can}, SwapWithSlot {(can ? ok.ToString() : "not called")}, the item is {(e.Handle.IsInsertedIntoSlot ? "in " + SlotName(e.Handle) : "in no slot")}");
                return there;
            }
            catch (Exception ex) { Log.Fail($"moving an item into the {slotName}", ex); return false; }
            finally { Guard.Leave("move an item out of a backpack slot"); }
        }

        private static bool IsIn(SnowbreedInteractableHandle handle, SnowbreedInteractableHandleSlot slot)
        {
            try
            {
                if (!Game.Alive(handle) || !Game.Alive(slot) || !handle.IsInsertedIntoSlot) return false;
                var s = handle.Slot;
                return s != null && s.Pointer == slot.Pointer;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- hide and show

        /// <summary>
        /// The game's networked hide on the slot, then the same locally. The renderers' states are
        /// read before the game's hide, so taking the item out restores what it looked like.
        /// </summary>
        private static void HideInSlot(Stored e)
        {
            var go = e.Item.Behaviour?.gameObject;
            if (e.Renderers.Count == 0 && Game.Alive(go))
            {
                foreach (var r in go.GetComponentsInChildren<Renderer>(true)) if (Game.Alive(r)) e.Renderers.Add((r, r.enabled));
                foreach (var l in go.GetComponentsInChildren<Light>(true)) if (Game.Alive(l)) e.Lights.Add((l, l.enabled));
            }
            if (Guard.Enter("hide a slot's item"))
            {
                try { if (Game.Alive(e.Slot) && e.Slot.HasInteractableInserted && !e.Slot.IsInteractableHidden) e.Slot.SetInteractableHidden(); }
                catch (Exception ex) { Log.Fail("InteractableSlot.SetInteractableHidden", ex); }
                finally { Guard.Leave("hide a slot's item"); }
            }
            foreach (var (r, _) in e.Renderers) if (Game.Alive(r)) r.enabled = false;
            foreach (var (l, _) in e.Lights) if (Game.Alive(l)) l.enabled = false;
            foreach (var x in e.Handles) SetTargetable(x, false);
        }

        private static void ShowInSlot(Stored e)
        {
            if (Guard.Enter("show a slot's item"))
            {
                try { if (Game.Alive(e.Slot) && e.Slot.HasInteractableInserted && e.Slot.IsInteractableHidden) e.Slot.SetInteractableUnhidden(); }
                catch (Exception ex) { Log.Fail("InteractableSlot.SetInteractableUnhidden", ex); }
                finally { Guard.Leave("show a slot's item"); }
            }
            RestoreLocal(e);
        }

        private static void RestoreLocal(Stored e)
        {
            foreach (var (r, was) in e.Renderers) if (Game.Alive(r)) r.enabled = was;
            foreach (var (l, was) in e.Lights) if (Game.Alive(l)) l.enabled = was;
            foreach (var x in e.Handles) SetTargetable(x, true);
        }

        private static void SetTargetable(SnowbreedInteractableHandle x, bool targetable)
        {
            if (!Game.Alive(x)) return;
            try { x.SetOverrideCanBeTargeted(targetable ? new Il2CppSystem.Nullable<bool>() : new Il2CppSystem.Nullable<bool>(false)); }
            catch (Exception ex) { Log.Fail("InteractableHandle.SetOverrideCanBeTargeted", ex); }
        }

        /// <summary>Four times a second: drops entries the game took out of their slot, hides again what the game showed.</summary>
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
                    else if (!Game.Alive(e.Slot)) gone = "its slot is gone (scene end or the player was rebuilt)";
                    else if (!IsIn(e.Handle, e.Slot)) gone = HeldBySomeone(e.Item, out var holder) ? $"{holder} took it" : e.Handle.IsInsertedIntoSlot ? $"the game moved it into another slot ({SlotName(e.Handle)})" : "the game took it out of its slot";
                }
                catch (Exception ex) { gone = $"it could not be read any more ({ex.GetType().Name})"; }
                if (gone != null)
                {
                    Stack.RemoveAt(i);
                    _lost++;
                    try { if (Game.Alive(e.Item)) RestoreLocal(e); } catch { }
                    Log.Headline($"LEFT the backpack: {e.Name}{(e.IsFloppy ? " (a floppy disk)" : "")}: {gone}. The backpack holds {Stack.Count}: {Contents()}");
                    continue;
                }
                // The game may show the item again (a slot unhide from the server, an item state
                // message); keep it hidden.
                var shown = false;
                try { shown = !e.Slot.IsInteractableHidden; } catch { }
                foreach (var (r, _) in e.Renderers) if (Game.Alive(r) && r.enabled) shown = true;
                if (shown)
                {
                    if (e.Reasserts++ < 3) Log.Line($"hide: {e.Name} was showing again; hidden again");
                    HideInSlot(e);
                }
            }
        }

        /// <summary>
        /// Items found in a backpack slot that the stack does not know: after a restart of the
        /// mod, or if the game put something there. They are added on top, so nothing hidden in a
        /// backpack slot is out of reach. Only when the game named the container the player uses:
        /// otherwise (the hub) the slots may be the player's own wheel.
        /// </summary>
        private static void Adopt()
        {
            if (!Game.Ready || Guard.Tripped != null || !Game.BagSlotsCertain) return;
            for (var i = 0; i < Game.BagSlots.Count; i++)
            {
                var slot = Game.BagSlots[i];
                try
                {
                    if (!Game.Alive(slot) || !slot.HasInteractableInserted) continue;
                    var known = false;
                    foreach (var e in Stack) if (Game.Alive(e.Slot) && e.Slot.Pointer == slot.Pointer) { known = true; break; }
                    if (known) continue;
                    var handle = slot.Interactable?.TryCast<SnowbreedInteractableHandle>();
                    var it = Game.InteractorOf(handle);
                    if (it == null || !Game.Alive(it.Item)) continue;
                    var entry = new Stored { Interactor = it, Item = it.Item, Handle = handle, Slot = slot, ItemPtr = it.Item.Pointer, Name = Describe(it.Item), IsFloppy = it.Item.TryCast<FloppyDiskItem>() != null, At = Clock.Now };
                    try { var hs = it.Handles; if (hs != null) for (var j = 0; j < hs.Count; j++) if (Game.Alive(hs[j])) entry.Handles.Add(hs[j]); } catch { }
                    if (entry.Handles.Count == 0) entry.Handles.Add(handle);
                    HideInSlot(entry);
                    Stack.Add(entry);
                    _adopted++;
                    Log.Headline($"found in backpack slot {i + 1}: {entry.Name}; it is in the backpack now. The backpack holds {Stack.Count}: {Contents()}");
                }
                catch (Exception e) { Log.Fail("checking the backpack slots for items", e); }
            }
        }

        // ---------------------------------------------------------------- retrieve

        /// <summary>Takes the top item out into the hand, through the game's own slot-to-slot move.</summary>
        public static bool Retrieve(Game.HandState h, string why)
        {
            if (Stack.Count == 0) { Log.Line($"retrieve ({why}, {h.Name} hand): the backpack is empty"); Game.Pulse(h, 0.02f, 0.25f); return false; }
            if (h.Held() != null) { Log.Line($"retrieve ({why}, {h.Name} hand): the hand already holds something"); return false; }
            var e = Stack[Stack.Count - 1];
            Stack.RemoveAt(Stack.Count - 1);
            return InsertInto(e, h.HandSlot, $"{h.Name} hand", why, h);
        }

        /// <summary>
        /// Shows the item and moves it from its backpack slot into <paramref name="slot"/> with the
        /// game's slot swap (<see cref="MoveOut"/>). On a refusal it goes back on the stack, hidden
        /// again, if it is still in its backpack slot.
        /// </summary>
        private static bool InsertInto(Stored e, SnowbreedInteractableHandleSlot slot, string slotName, string why, Game.HandState pulse)
        {
            if (!Game.Alive(e.Item) || !Game.Alive(e.Interactor)) { _lost++; Log.Headline($"retrieve ({why}): {e.Name} is gone (the game destroyed it); removed from the backpack"); return false; }
            ShowInSlot(e);
            if (!MoveOut(e, slot, $"{slotName} slot"))
            {
                if (IsIn(e.Handle, e.Slot))
                {
                    HideInSlot(e);
                    Stack.Add(e);
                    Log.Headline($"retrieve ({why}): the game did not move {e.Name} into the {slotName} slot; it stays in the backpack");
                }
                else
                {
                    _lost++;
                    Log.Headline($"retrieve ({why}): the game did not move {e.Name} into the {slotName} slot, and it is no longer in its backpack slot ({(e.Handle.IsInsertedIntoSlot ? SlotName(e.Handle) : "in no slot")}); removed from the backpack");
                }
                if (pulse != null) Game.Pulse(pulse, 0.02f, 0.25f);
                return false;
            }
            _retrieved++;
            if (pulse != null) Game.Pulse(pulse, 0.08f, 0.9f);
            Log.Headline($"retrieved ({why}) into the {slotName}: {e.Name}. The backpack holds {Stack.Count}: {Contents()}");
            return true;
        }

        // ---------------------------------------------------------------- mission end

        /// <summary>
        /// Called (Harmony prefix on SessionTrackingModule.HandleOnPreSessionStateChangedEvent, only
        /// for the state Ended) just before the game runs CollectFloppiesOnPlayer, which counts the
        /// floppy disks in your hand, power and wrist slots (PlayerEquipment.HandleSlots) and
        /// nothing else. Floppies in the backpack go into your empty wrist slots, then empty hand
        /// slots, through the game's own insert. Floppies left over are logged; the mod does not
        /// credit anything itself.
        /// </summary>
        public static void BeforeFloppyCollection()
        {
            var floppies = 0;
            foreach (var e in Stack) if (e.IsFloppy) floppies++;
            Log.Headline($"mission end: the game is counting the floppy disks in your slots now. The backpack holds {Stack.Count} item(s), {floppies} floppy disk(s): {Contents()}");
            if (floppies == 0) return;
            if (!Settings.Current.MissionEndFloppies) { _floppiesUncounted += floppies; Log.Headline($"mission end: `mission_end_floppies = off`, so the {floppies} floppy disk(s) in the backpack are NOT counted"); return; }
            if (!Game.Ready) Game.Refresh();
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
            if (!Accepts(it.Item, out var reason)) { _refused++; Log.Headline($"F6: {Describe(it.Item)} is not stored: {reason}; it stays in the {h.Name} hand"); return; }
            if (Stack.Count >= Capacity) { _refused++; Log.Headline($"F6: the backpack is full ({Stack.Count}/{Capacity}); it stays in the {h.Name} hand"); return; }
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
                var ok = it != null && Accepts(it.Item, out _) && Stack.Count < Capacity && s.Enabled;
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
            Log.Headline($"{why}: the backpack holds {Stack.Count}/{Capacity}: {Contents()}");
            Log.Line($"{why}: storage {Game.BagSlotsWhere}");
            for (var i = 0; i < Game.BagSlots.Count; i++)
            {
                var slot = Game.BagSlots[i];
                string state;
                try { state = !Game.Alive(slot) ? "gone" : !slot.HasInteractableInserted ? "empty" : (slot.IsInteractableHidden ? "hidden " : "SHOWN ") + Describe(Game.InteractorOf(slot.Interactable?.TryCast<SnowbreedInteractableHandle>())?.Item); }
                catch (Exception e) { state = "unreadable (" + e.GetType().Name + ")"; }
                Log.Line($"{why}: backpack slot {i + 1} {Game.TypeName(slot)}: {state}");
            }
            Status();
        }

        public static void Status()
        {
            Log.Line($"status: {Stack.Count} in the backpack; this session stored {_stored}, retrieved {_retrieved}, refused {_refused}, left the backpack {_lost}, found in slots {_adopted}; " +
                     $"mission-end floppies put into slots {_floppiesSlotted}, not counted {_floppiesUncounted}; game {(Game.Ready ? "ready" : "not ready")}; " +
                     $"storage {Game.BagSlotsWhere}; other players {Game.OtherPlayers()}; name tags {NameTags.Summary()}; failures: {Log.FailureSummary()}");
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
