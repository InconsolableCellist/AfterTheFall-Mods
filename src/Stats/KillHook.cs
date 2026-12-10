using System;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppVertigo.ECS;
using Il2CppVertigo.Snowbreed.Client;
using KillableArgs = Il2Cpp.KillableArgs;

namespace Stats
{
    /// <summary>
    /// Hears every enemy death on this client, with who killed it, through one read-only Harmony
    /// postfix on <c>ClientEnemyManager.OnEntityDeath(Entity, KillableArgs)</c>.
    ///
    /// Why: the game keeps the end-screen counters (damage, headshots, accuracy, revives) for the
    /// LOCAL player only (<c>SessionTrackingModule.TrackingData</c>), and other players send theirs
    /// once, when the session ends (<c>EndScreenSessionResultsNetworkMessage</c>). But every client
    /// is told about every zombie death, with <c>KillableArgs.killerId</c> naming the killer's
    /// entity id; the game's kill feed and its kill-zombies objectives read the same thing. So other
    /// players' kills can be counted live from data the game already has, and nothing is sent.
    ///
    /// The postfix only copies three numbers into a fixed ring buffer; <see cref="Drain"/> reads it
    /// on the main thread at the panel's refresh. It runs inside the game's call and never throws.
    /// It checks that the instance really is a ClientEnemyManager (il2cpp can fold identical method
    /// bodies, so a patched address could be shared), and the install refuses a target that shares
    /// its native address with the empty-method stub or the base class's method.
    /// </summary>
    public static class KillHook
    {
        public struct Death { public uint Killer; public int Bone; public IntPtr Entity; }

        private const int Capacity = 512;
        private static readonly Death[] Ring = new Death[Capacity];
        private static volatile int _head, _tail; // the postfix writes head, Drain (main thread) writes tail
        private static IntPtr _class;
        private static bool _firstDone;

        public static bool Installed { get; private set; }
        public static string State { get; private set; } = "not installed";
        public static int Heard, Foreign, Dropped, Errors;

        public static void Install(HarmonyLib.Harmony harmony)
        {
            if (!Settings.Current.OthersKills) { State = "off (others_kills = off at startup)"; Log.Line("kill hook: off by the setting others_kills; other players' kills are not counted live"); return; }
            if (Guard.Tripped != null) { State = "off this run (crash guard)"; return; }
            try
            {
                _class = Il2CppClassPointerStore<ClientEnemyManager>.NativeClassPtr;
                var baseClass = Il2CppClassPointerStore<Il2Cpp.EnemyManager>.NativeClassPtr;
                if (_class == IntPtr.Zero) { State = "off: ClientEnemyManager is not in the game"; Log.Headline($"kill hook: {State}"); return; }
                var target = AccessTools.Method(typeof(ClientEnemyManager), "OnEntityDeath", new[] { typeof(Entity), typeof(KillableArgs) });
                if (target == null) { State = "off: ClientEnemyManager.OnEntityDeath is not in the interop assembly"; Log.Headline($"kill hook: {State}"); return; }
                var native = NativePointer(_class, "OnEntityDeath", 2);
                var baseNative = NativePointer(baseClass, "OnEntityDeath", 2);
                var stub = NativePointer(Il2CppClassPointerStore<Il2CppSystem.Object>.NativeClassPtr, ".ctor", 0);
                Log.Line($"kill hook: native ClientEnemyManager.OnEntityDeath 0x{native.ToInt64():X}, EnemyManager.OnEntityDeath 0x{baseNative.ToInt64():X}, empty-method stub 0x{stub.ToInt64():X}");
                if (native == IntPtr.Zero) { State = "off: the native method address is unknown"; Log.Headline($"kill hook: {State}"); return; }
                if (native == stub || native == baseNative) { State = "off: the target shares its native code with another method, so patching it would patch that one too"; Log.Headline($"kill hook: {State}"); return; }

                Guard.Arm("installing the kill hook, or the first enemy death through it");
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(KillHook).GetMethod(nameof(Postfix))));
                Installed = true;
                State = "installed, no enemy death heard yet";
                Log.Headline("kill hook: installed a read-only postfix on ClientEnemyManager.OnEntityDeath; other players' kills are counted live");
            }
            catch (Exception e) { State = $"off: installing threw {e.GetType().Name}"; Log.Fail("installing the kill hook (the interop types may have changed after a game update)", e); }
        }

        private static IntPtr NativePointer(IntPtr klass, string name, int argc)
        {
            if (klass == IntPtr.Zero) return IntPtr.Zero;
            var mi = IL2CPP.il2cpp_class_get_method_from_name(klass, name, argc);
            return mi == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(mi);
        }

        public static void Postfix(ClientEnemyManager __instance, Entity entity, KillableArgs args)
        {
            try
            {
                Heard++;
                var self = __instance == null ? IntPtr.Zero : __instance.Pointer;
                if (self == IntPtr.Zero || IL2CPP.il2cpp_object_get_class(self) != _class) { Foreign++; return; }
                var next = (_head + 1) % Capacity;
                if (next == _tail) { Dropped++; return; }
                Ring[_head] = new Death { Killer = args.killerId, Bone = args.hitBoneId, Entity = entity == null ? IntPtr.Zero : entity.Pointer };
                _head = next;
                if (!_firstDone) { _firstDone = true; Guard.Disarm("the first enemy death went through the kill hook"); }
            }
            catch { Errors++; }
        }

        /// <summary>Main thread: hands each queued death to <paramref name="sink"/>.</summary>
        public static void Drain(Action<Death> sink)
        {
            while (_tail != _head)
            {
                var d = Ring[_tail];
                _tail = (_tail + 1) % Capacity;
                sink(d);
            }
            if (Installed && Heard > 0) State = "installed";
        }
    }
}
