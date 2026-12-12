using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Backpack;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppVertigo.Snowbreed;
using Il2CppVertigo.Snowbreed.Client;
using MelonLoader;

[assembly: MelonInfo(typeof(Core), "Backpack", "0.2.1", "Foxipso")]
[assembly: MelonGame("Vertigo Games", "AfterTheFall")]

namespace Backpack
{
    /// <summary>
    /// A backpack behind your head: let go of an item the wrist slot would take with your hand
    /// over your shoulder and it goes in; grip there with an empty hand and the top item comes out.
    /// The items go into hidden slots of your own inventory (Bag), and other players' stored items
    /// show above their name tags (NameTags). README.md has the research.
    ///
    /// Two Harmony prefixes: on SessionTrackingModule.HandleOnPreSessionStateChangedEvent (acting
    /// at mission end only), so floppy disks in the backpack can go into your slots before the game
    /// counts them; and on ClientPlayerEquipment.MoveItemsFromSlotToContainer (0.2.1), so the game
    /// does not move a stored item out of its backpack slot onto a wrist. Everything else is
    /// polled in OnUpdate. The mod sends nothing of its own; the game's own slot inserts and
    /// slot hides go out as they would for the selection wheel. Every entry point catches
    /// its own exceptions and logs to UserData\Backpack\log.md, never to Unity's log.
    /// </summary>
    public class Core : MelonMod
    {
        public const string Version = "0.2.1";
        public static MelonLogger.Instance Logger;

        public override void OnInitializeMelon()
        {
            Logger = LoggerInstance;
            Log.Open();
            Log.Headline($"Backpack {Version}: let go of a wrist item over your shoulder to store it, grip there with an empty hand to take the top one out. F5 status, F6 store, F7 retrieve.");
            Log.Line($"files: settings `{Settings.FilePath}`, log `{Log.FilePath}`, crash guard `{Guard.FilePath}`");
            Guard.CheckAtStartup();
            Settings.Poll(true);
            try { Patches.Install(HarmonyInstance); }
            catch (Exception e) { Log.Fail("installing the patches (the interop types may have changed after a game update)", e); }
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            try
            {
                Log.Line($"scene initialized: `{sceneName}` (build index {buildIndex})");
                Bag.OnScene($"`{sceneName}` initialized");
            }
            catch (Exception e) { Log.Fail("OnSceneWasInitialized", e); }
        }

        public override void OnSceneWasUnloaded(int buildIndex, string sceneName)
        {
            try { Bag.OnScene($"`{sceneName}` unloaded"); }
            catch (Exception e) { Log.Fail("OnSceneWasUnloaded", e); }
        }

        public override void OnUpdate()
        {
            try
            {
                Settings.Poll();
                Bag.Tick();
            }
            catch (Exception e) { Log.Fail("OnUpdate", e); }
        }

        public override void OnApplicationQuit()
        {
            try { Bag.Status(); } catch { }
            Log.Close();
        }
    }

    public static class Patches
    {
        // From the 2026-12-08 dump: SessionTrackingModule.HandleOnPreSessionStateChangedEvent, one
        // method at this RVA. It calls CollectFloppiesOnPlayer first thing, on every state change
        // (0.1.0 patched CollectFloppiesOnPlayer itself and so also fired at mission start); the
        // prefix acts only when the new state is Ended.
        private const long DumpRva = 0x2699BB0;
        private const string Target = "HandleOnPreSessionStateChangedEvent";

        // From the 2026-12-11 dump: ClientPlayerEquipment.MoveItemsFromSlotToContainer (private,
        // one method at this RVA), called by UpdateWristSlotState and UpdateActiveItemContainer.
        private const long MoveDumpRva = 0x27526E0;
        private const string MoveTarget = "MoveItemsFromSlotToContainer";

        /// <summary>True once the prefix that keeps stored items in their slots is in. Without it nothing is stored (<see cref="Plan.StoreBlocked"/>).</summary>
        public static bool MoveGuardInstalled { get; private set; }

        public static void Install(HarmonyLib.Harmony harmony)
        {
            try { InstallMoveGuard(harmony); }
            catch (Exception e) { Log.Fail("installing the slot guard (the interop types may have changed after a game update); nothing will be stored", e); }
            InstallMissionEnd(harmony);
        }

        private static void InstallMissionEnd(HarmonyLib.Harmony harmony)
        {
            var cls = Il2CppClassPointerStore<SessionTrackingModule>.NativeClassPtr;
            var target = AccessTools.Method(typeof(SessionTrackingModule), Target);
            if (cls == IntPtr.Zero || target == null) { Log.Headline($"patch: OFF, SessionTrackingModule.{Target} is not in the game; floppies in the backpack at mission end are not moved into your slots"); return; }
            var native = NativePointer(cls, Target, 3);
            var stub = EmptyStub();
            var rva = native.ToInt64() - GameAssemblyBase();
            Log.Line($"patch: native {Target} RVA 0x{rva:X} (dump 0x{DumpRva:X}), the empty-method stub 0x{stub.ToInt64() - GameAssemblyBase():X}");
            if (native == IntPtr.Zero || native == stub) { Log.Headline("patch: OFF, the native method is unknown or shared with other methods; floppies in the backpack at mission end are not moved into your slots"); return; }
            if (rva != DumpRva) Log.Headline("patch: the game changed since the dump of 2026-12-08 (the RVA differs). The target is not the empty stub, so it is patched.");
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(Patches).GetMethod(nameof(PrePrefix))));
            Log.Line($"patch: installed a prefix on SessionTrackingModule.{Target} (acts on the state Ended only)");
        }

        /// <summary>
        /// The 0.2.0 bug "an item put in goes to an empty wrist slot first": the frame after an
        /// item goes into one of the selection wheel's single-hand slots,
        /// ClientPlayerEquipment.UpdateWristSlotState moves every item in those slots into the
        /// holster container, wrists included, with MoveItemsFromSlotToContainer (seen in the
        /// game's Player.log of 2026-12-11: InventoryItemContainer.TryInteractWithHandle, then
        /// SwapWithSlot, then "Saved items for RightWrist", 6 ms after each store). The prefix skips
        /// that move for backpack slots (<see cref="Plan.BlockContainerMove"/>).
        /// </summary>
        private static void InstallMoveGuard(HarmonyLib.Harmony harmony)
        {
            var cls = Il2CppClassPointerStore<ClientPlayerEquipment>.NativeClassPtr;
            var target = AccessTools.Method(typeof(ClientPlayerEquipment), MoveTarget);
            if (cls == IntPtr.Zero || target == null) { Log.Headline($"slot guard: OFF, ClientPlayerEquipment.{MoveTarget} is not in the game. Nothing is stored: the game would move it to your wrist."); return; }
            var native = NativePointer(cls, MoveTarget, 2);
            var stub = EmptyStub();
            var rva = native.ToInt64() - GameAssemblyBase();
            Log.Line($"slot guard: native {MoveTarget} RVA 0x{rva:X} (dump 0x{MoveDumpRva:X})");
            if (native == IntPtr.Zero || native == stub) { Log.Headline("slot guard: OFF, the native method is unknown or shared with other methods. Nothing is stored: the game would move it to your wrist."); return; }
            if (rva != MoveDumpRva) Log.Headline("slot guard: the game changed since the dump of 2026-12-11 (the RVA differs). The target is not the empty stub, so it is patched.");
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(Patches).GetMethod(nameof(MovePrefix))));
            MoveGuardInstalled = true;
            Log.Line($"slot guard: installed a prefix on ClientPlayerEquipment.{MoveTarget}; the game no longer moves stored items out of their backpack slots");
        }

        public static void PrePrefix(SessionGameSystem.ESessionState sessionState)
        {
            try
            {
                Log.Line($"session: state changing to {sessionState}");
                if (sessionState == SessionGameSystem.ESessionState.Ended) Bag.BeforeFloppyCollection();
            }
            catch (Exception e) { Log.Fail("moving floppies into slots at mission end", e); }
        }

        /// <summary>False skips the game's move of <paramref name="slot"/>'s items into <paramref name="container"/>.</summary>
        public static bool MovePrefix(ClientPlayerEquipment __instance, SnowbreedInteractableHandleSlot slot, InventoryItemContainer container)
        {
            try
            {
                if (!Game.Alive(slot)) return true;
                var mine = Bag.Keeps(slot);
                var remote = !mine && Game.IsRemoteEquipment(__instance);
                var hidden = false;
                if (remote) { try { hidden = slot.HasInteractableInserted && slot.IsInteractableHidden; } catch { } }
                if (!Plan.BlockContainerMove(mine, remote, hidden)) return true;
                Bag.NoteBlockedMove(slot, mine);
                return false;
            }
            catch (Exception e) { Log.Fail("the slot guard (MoveItemsFromSlotToContainer prefix)", e); return true; }
        }

        private static IntPtr EmptyStub() => NativePointer(Il2CppClassPointerStore<Il2CppSystem.Object>.NativeClassPtr, ".ctor", 0);

        private static IntPtr NativePointer(IntPtr klass, string name, int argc)
        {
            if (klass == IntPtr.Zero) return IntPtr.Zero;
            var mi = IL2CPP.il2cpp_class_get_method_from_name(klass, name, argc);
            return mi == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(mi);
        }

        private static long GameAssemblyBase()
        {
            try
            {
                foreach (ProcessModule m in Process.GetCurrentProcess().Modules)
                    if (string.Equals(m.ModuleName, "GameAssembly.dll", StringComparison.OrdinalIgnoreCase)) return m.BaseAddress.ToInt64();
            }
            catch (Exception e) { Log.Fail("finding GameAssembly.dll", e); }
            return 0;
        }
    }
}
