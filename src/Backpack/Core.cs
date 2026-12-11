using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Backpack;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppVertigo.Snowbreed;
using Il2CppVertigo.Snowbreed.Client;
using MelonLoader;

[assembly: MelonInfo(typeof(Core), "Backpack", "0.2.0", "Foxipso")]
[assembly: MelonGame("Vertigo Games", "AfterTheFall")]

namespace Backpack
{
    /// <summary>
    /// A backpack behind your head: let go of an item the wrist slot would take with your hand
    /// over your shoulder and it goes in; grip there with an empty hand and the top item comes out.
    /// The items go into hidden slots of your own inventory (Bag), and other players' stored items
    /// show above their name tags (NameTags). README.md has the research.
    ///
    /// One Harmony prefix, on SessionTrackingModule.HandleOnPreSessionStateChangedEvent (acting at mission end only), so
    /// floppy disks in the backpack can go into your slots before the game counts them. Everything
    /// else is polled in OnUpdate. The mod sends nothing of its own; the game's own slot inserts and
    /// slot hides go out as they would for the selection wheel. Every entry point catches
    /// its own exceptions and logs to UserData\Backpack\log.md, never to Unity's log.
    /// </summary>
    public class Core : MelonMod
    {
        public const string Version = "0.2.0";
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
            catch (Exception e) { Log.Fail("installing the mission-end patch (the interop types may have changed after a game update)", e); }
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

        public static void Install(HarmonyLib.Harmony harmony)
        {
            var cls = Il2CppClassPointerStore<SessionTrackingModule>.NativeClassPtr;
            var target = AccessTools.Method(typeof(SessionTrackingModule), Target);
            if (cls == IntPtr.Zero || target == null) { Log.Headline($"patch: OFF, SessionTrackingModule.{Target} is not in the game; floppies in the backpack at mission end are not moved into your slots"); return; }
            var native = NativePointer(cls, Target, 3);
            var stub = NativePointer(Il2CppClassPointerStore<Il2CppSystem.Object>.NativeClassPtr, ".ctor", 0);
            var rva = native.ToInt64() - GameAssemblyBase();
            Log.Line($"patch: native {Target} RVA 0x{rva:X} (dump 0x{DumpRva:X}), the empty-method stub 0x{stub.ToInt64() - GameAssemblyBase():X}");
            if (native == IntPtr.Zero || native == stub) { Log.Headline("patch: OFF, the native method is unknown or shared with other methods; floppies in the backpack at mission end are not moved into your slots"); return; }
            if (rva != DumpRva) Log.Headline("patch: the game changed since the dump of 2026-12-08 (the RVA differs). The target is not the empty stub, so it is patched.");
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(Patches).GetMethod(nameof(PrePrefix))));
            Log.Line($"patch: installed a prefix on SessionTrackingModule.{Target} (acts on the state Ended only)");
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
