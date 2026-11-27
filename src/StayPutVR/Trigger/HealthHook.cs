using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Runtime;
using Il2CppVertigo.Snowbreed;
using Il2CppVertigo.Snowbreed.Client;

namespace StayPutVR.Trigger
{
    /// <summary>
    /// Hears every hit and every heal on the LOCAL player's health module, without a Harmony patch.
    ///
    /// <c>ClientSnowbreedPlayerHealthModule.ApplyDamage</c> (RVA 0x26749F0) has a
    /// <c>Nullable&lt;Vector3&gt;</c> parameter, which the generated interop wrappers handle
    /// wrongly, so it is not patched. Instead the mod adds its own delegate to the module's
    /// <c>OnDamagedEvent</c> (field 0x98) and <c>OnHealedEvent</c> (0xA0) through the game's own
    /// <c>add_</c> methods. The calling convention, read from the disassembly of this build:
    ///
    ///  * ApplyDamage builds a 40-byte <c>DamagedEventArgs</c> on its stack and calls
    ///    <c>delegate->invoke_impl(delegate->method_code, &amp;args, delegate->method)</c> (it inlines
    ///    <c>Action&lt;DamagedEventArgs&gt;.Invoke</c>, RVA 0x1862630, which does the same).
    ///  * With more than one subscriber the event holds a multicast delegate whose invoke_impl is
    ///    the multicast invoker its first delegate's constructor stored in <c>extra_arg</c> (0x38):
    ///    RVA 0x1A59F0 for this type. It copies the 40 bytes again for each delegate in the list and
    ///    calls each one the same way: (method_code, pointer to the copy, method).
    ///  * ApplyHeal (RVA 0x2674940) does the same with the 24-byte <c>HealedEventArgs</c>; its
    ///    multicast invoker is RVA 0x1A5230. Passive regeneration does not go through it (ApplyRegenTick
    ///    raises OnRegenHealthTickEvent instead).
    ///
    /// So the struct always arrives as a pointer in the second argument. The delegate is built by
    /// hand, as CustomAvatars' GameCarrier builds its subscriber: an il2cpp object of the exact
    /// delegate class whose method_ptr and invoke_impl point at an <c>[UnmanagedCallersOnly]</c>
    /// function, method at a copy of the class's own Invoke MethodInfo, method_code and m_target at
    /// a plain object, and extra_arg at the same multicast invoker the game's own subscribers carry
    /// (read from the delegate already in the event), so that any later Delegate.Combine that starts
    /// from ours still builds a valid multicast delegate (<c>MulticastDelegate.CombineImpl</c>,
    /// RVA 0x1DE8970, copies the first delegate's extra_arg into the new invoke_impl). Every field
    /// offset and both struct sizes are checked against the il2cpp metadata at run time; anything
    /// unexpected refuses and says why.
    ///
    /// The callback runs inside the game's call. It reads only the argument struct and, when the
    /// struct's Module is the local module, that module's health fields (raw reads at metadata
    /// offsets, checked readable), queues one record and returns. Everything else happens on the
    /// main thread in <see cref="Drain"/>. The first subscription and the first event of each kind
    /// are crash-guarded (<see cref="Guard"/>).
    /// </summary>
    public static unsafe class HealthHook
    {
        public struct Hit
        {
            public uint Dealer, AmountPrecise;
            public float Amount;
            public bool Killed, Downed, HealthRead;
            public int HealthPrecise, MaxPrecise;
            public float Factor;
        }

        public struct Heal
        {
            public uint Healer, AmountPrecise;
            public float Amount;
            public bool Downed, HealthRead;
            public int HealthPrecise, MaxPrecise;
            public float Factor;
        }

        private const string StepDamageSubscribe = "damage: subscribe to OnDamagedEvent";
        private const string StepDamageFirst = "damage: the first OnDamagedEvent call";
        private const string StepDamageUnsubscribe = "damage: unsubscribe";
        private const string StepHealSubscribe = "heal: subscribe to OnHealedEvent";
        private const string StepHealFirst = "heal: the first OnHealedEvent call";
        private const string StepHealUnsubscribe = "heal: unsubscribe";

        // The sizes and multicast invokers seen in the disassembly of this build (2026-11 dump).
        private const int DamagedArgsSize = 0x28, HealedArgsSize = 0x18;
        private const long DamageInvokerRva = 0x1A59F0, HealInvokerRva = 0x1A5230;

        private static readonly ConcurrentQueue<Hit> Hits = new ConcurrentQueue<Hit>();
        private static readonly ConcurrentQueue<Heal> Heals = new ConcurrentQueue<Heal>();

        private static ClientSnowbreedPlayerHealthModule _module;   // keeps a strong GC handle on the object
        private static IntPtr _modulePtr;
        private static volatile bool _damageOn, _healOn;
        private static Il2CppSystem.Action<SnowbreedPlayerHealthModule.DamagedEventArgs> _damageDelegate;
        private static Il2CppSystem.Action<SnowbreedPlayerHealthModule.HealedEventArgs> _healDelegate;
        private static readonly List<object> KeepAlive = new List<object>();

        // Layout, from the il2cpp metadata.
        private static bool _layoutRead, _layoutOk;
        private static string _layoutWhy = "";
        private static int _dModule, _dDealer, _dAmountP, _dAmount, _dKilled;
        private static int _hModule, _hHealer, _hAmountP, _hAmount;
        private static int _fHealth, _fDowned, _fDamagedEvent, _fHealedEvent, _fMaxP, _fHealthP, _fInv;
        private static IntPtr _damageClass, _healClass;

        private static volatile bool _damageProven, _healProven;
        private static int _damageCalls, _healCalls, _foreign, _errors, _overflow;

        public static string DamageState { get; private set; } = "not attached";
        public static string HealState { get; private set; } = "not attached";
        public static bool DamageOn => _damageOn;
        public static bool HealOn => _healOn;
        public static IntPtr ModulePtr => _modulePtr;

        public static string Stats() => $"{_damageCalls} damage and {_healCalls} heal event(s) heard, {_foreign} for another player's module, {_errors} read error(s), {_overflow} dropped (queue full)";

        // ------------------------------------------------------------------ attach and detach

        /// <summary>
        /// Once a second from <see cref="LocalPlayer"/>: subscribes on a new local module (and
        /// unsubscribes from the old one), or retries a subscription that had to wait.
        /// </summary>
        public static void Attach(ClientSnowbreedPlayerHealthModule module)
        {
            var ptr = module?.Pointer ?? IntPtr.Zero;
            if (ptr != _modulePtr)
            {
                Detach("the local player changed");
                _module = module;
                _modulePtr = ptr;
                if (ptr == IntPtr.Zero) { DamageState = HealState = "no local player"; return; }
                ShockLog.Line($"local health module found (0x{ptr.ToInt64():X}); subscribing");
            }
            if (ptr == IntPtr.Zero) return;
            if (!_damageOn) TrySubscribeDamage();
            if (!_healOn) TrySubscribeHeal();
        }

        public static void Detach(string why)
        {
            var m = _module;
            if (m != null && _damageOn && _damageDelegate != null && Guard.Enter(Guard.Damage, StepDamageUnsubscribe))
            {
                try { m.remove_OnDamagedEvent(_damageDelegate); ShockLog.Line($"unsubscribed from OnDamagedEvent ({why})"); }
                catch (Exception e) { ShockLog.Line($"unsubscribing from OnDamagedEvent threw {e.GetType().Name}: {e.Message}"); }
                finally { Guard.Leave(Guard.Damage, StepDamageUnsubscribe); }
            }
            if (m != null && _healOn && _healDelegate != null && Guard.Enter(Guard.Heal, StepHealUnsubscribe))
            {
                try { m.remove_OnHealedEvent(_healDelegate); ShockLog.Line($"unsubscribed from OnHealedEvent ({why})"); }
                catch (Exception e) { ShockLog.Line($"unsubscribing from OnHealedEvent threw {e.GetType().Name}: {e.Message}"); }
                finally { Guard.Leave(Guard.Heal, StepHealUnsubscribe); }
            }
            _damageOn = _healOn = false;
            _module = null;
            _modulePtr = IntPtr.Zero;
            DamageState = HealState = "not attached";
            while (Hits.TryDequeue(out _)) { }
            while (Heals.TryDequeue(out _)) { }
        }

        private static string _lastDamageWait = "", _lastHealWait = "";

        private static void TrySubscribeDamage()
        {
            if (Guard.IsTripped(Guard.Damage)) { DamageState = $"OFF this run: the last run died in `{Guard.TrippedStep(Guard.Damage)}`"; return; }
            if (!ReadLayout(out var why)) { DamageState = $"refused: {why}"; return; }
            var invoker = ExistingInvoker(_fDamagedEvent, _damageClass, DamageInvokerRva, "OnDamagedEvent", out why);
            if (invoker == IntPtr.Zero)
            {
                DamageState = $"waiting: {why}";
                if (why != _lastDamageWait) { _lastDamageWait = why; ShockLog.Line($"damage subscription waits: {why}"); }
                return;
            }
            if (_damageDelegate == null)
            {
                delegate* unmanaged<IntPtr, IntPtr, IntPtr, void> fp = &OnDamagedRaw;
                var obj = BuildDelegate(_damageClass, (IntPtr)fp, invoker, out why);
                if (obj == IntPtr.Zero) { DamageState = $"refused: {why}"; return; }
                _damageDelegate = new Il2CppSystem.Action<SnowbreedPlayerHealthModule.DamagedEventArgs>(obj);
                KeepAlive.Add(_damageDelegate);
            }
            if (!Guard.Enter(Guard.Damage, StepDamageSubscribe)) { DamageState = "OFF this run (crash guard)"; return; }
            try
            {
                _module.add_OnDamagedEvent(_damageDelegate);
                _damageOn = true;
                DamageState = "subscribed";
                ShockLog.Headline("Damage hook: subscribed to the local player's OnDamagedEvent.");
            }
            catch (Exception e) { DamageState = $"subscribing threw {e.GetType().Name}: {e.Message}"; ShockLog.Headline($"Damage hook: {DamageState}"); }
            finally { Guard.Leave(Guard.Damage, StepDamageSubscribe); }
        }

        private static void TrySubscribeHeal()
        {
            if (Guard.IsTripped(Guard.Heal)) { HealState = $"OFF this run: the last run died in `{Guard.TrippedStep(Guard.Heal)}`"; return; }
            if (!ReadLayout(out var why)) { HealState = $"refused: {why}"; return; }
            var invoker = ExistingInvoker(_fHealedEvent, _healClass, HealInvokerRva, "OnHealedEvent", out why);
            if (invoker == IntPtr.Zero)
            {
                HealState = $"waiting: {why}";
                if (why != _lastHealWait) { _lastHealWait = why; ShockLog.Line($"heal subscription waits: {why}"); }
                return;
            }
            if (_healDelegate == null)
            {
                delegate* unmanaged<IntPtr, IntPtr, IntPtr, void> fp = &OnHealedRaw;
                var obj = BuildDelegate(_healClass, (IntPtr)fp, invoker, out why);
                if (obj == IntPtr.Zero) { HealState = $"refused: {why}"; return; }
                _healDelegate = new Il2CppSystem.Action<SnowbreedPlayerHealthModule.HealedEventArgs>(obj);
                KeepAlive.Add(_healDelegate);
            }
            if (!Guard.Enter(Guard.Heal, StepHealSubscribe)) { HealState = "OFF this run (crash guard)"; return; }
            try
            {
                _module.add_OnHealedEvent(_healDelegate);
                _healOn = true;
                HealState = "subscribed";
                ShockLog.Headline("Heal hook: subscribed to the local player's OnHealedEvent.");
            }
            catch (Exception e) { HealState = $"subscribing threw {e.GetType().Name}: {e.Message}"; ShockLog.Headline($"Heal hook: {HealState}"); }
            finally { Guard.Leave(Guard.Heal, StepHealSubscribe); }
        }

        // ------------------------------------------------------------------ layout

        private static int FieldOffset(IntPtr klass, string name, int header, out bool ok)
        {
            ok = false;
            var f = IL2CPP.il2cpp_class_get_field_from_name(klass, name);
            if (f == IntPtr.Zero) return -1;
            ok = true;
            return (int)IL2CPP.il2cpp_field_get_offset(f) - header;
        }

        private static bool ReadLayout(out string why)
        {
            if (_layoutRead) { why = _layoutWhy; return _layoutOk; }
            _layoutRead = true;
            why = "";
            try
            {
                var header = 2 * IntPtr.Size;
                var dArgs = Il2CppClassPointerStore<SnowbreedPlayerHealthModule.DamagedEventArgs>.NativeClassPtr;
                var hArgs = Il2CppClassPointerStore<SnowbreedPlayerHealthModule.HealedEventArgs>.NativeClassPtr;
                var client = Il2CppClassPointerStore<ClientSnowbreedPlayerHealthModule>.NativeClassPtr;
                var health = Il2CppClassPointerStore<SnowbreedHealth>.NativeClassPtr;
                _damageClass = Il2CppClassPointerStore<Il2CppSystem.Action<SnowbreedPlayerHealthModule.DamagedEventArgs>>.NativeClassPtr;
                _healClass = Il2CppClassPointerStore<Il2CppSystem.Action<SnowbreedPlayerHealthModule.HealedEventArgs>>.NativeClassPtr;
                if (dArgs == IntPtr.Zero || hArgs == IntPtr.Zero || client == IntPtr.Zero || health == IntPtr.Zero || _damageClass == IntPtr.Zero || _healClass == IntPtr.Zero)
                { why = "a class pointer is not initialised (the interop types changed?)"; goto done; }

                uint align = 0;
                var dSize = (int)IL2CPP.il2cpp_class_value_size(dArgs, ref align);
                var hSize = (int)IL2CPP.il2cpp_class_value_size(hArgs, ref align);
                if (dSize != DamagedArgsSize || hSize != HealedArgsSize)
                { why = $"DamagedEventArgs is {dSize} bytes and HealedEventArgs {hSize} (the disassembly showed {DamagedArgsSize} and {HealedArgsSize}); the calling convention was only checked for those sizes"; goto done; }

                bool a, b, c, d, e2;
                _dModule = FieldOffset(dArgs, "<Module>k__BackingField", header, out a);
                _dDealer = FieldOffset(dArgs, "<DamagerId>k__BackingField", header, out b);
                _dAmountP = FieldOffset(dArgs, "<DamageAmountPrecise>k__BackingField", header, out c);
                _dAmount = FieldOffset(dArgs, "<DamageAmount>k__BackingField", header, out d);
                _dKilled = FieldOffset(dArgs, "<IsKilled>k__BackingField", header, out e2);
                if (!(a && b && c && d && e2) || _dModule != 0 || _dDealer != 8 || _dAmountP != 0xC || _dAmount != 0x10 || _dKilled != 0x14)
                { why = $"DamagedEventArgs fields are not where the dump has them (Module {_dModule}, DamagerId {_dDealer}, DamageAmountPrecise {_dAmountP}, DamageAmount {_dAmount}, IsKilled {_dKilled})"; goto done; }
                _hModule = FieldOffset(hArgs, "<Module>k__BackingField", header, out a);
                _hHealer = FieldOffset(hArgs, "<HealerId>k__BackingField", header, out b);
                _hAmountP = FieldOffset(hArgs, "<HealedAmountPrecise>k__BackingField", header, out c);
                _hAmount = FieldOffset(hArgs, "<HealedAmount>k__BackingField", header, out d);
                if (!(a && b && c && d) || _hModule != 0 || _hHealer != 8 || _hAmountP != 0xC || _hAmount != 0x10)
                { why = $"HealedEventArgs fields are not where the dump has them (Module {_hModule}, HealerId {_hHealer}, HealedAmountPrecise {_hAmountP}, HealedAmount {_hAmount})"; goto done; }

                _fHealth = FieldOffset(client, "health", 0, out a);
                _fDowned = FieldOffset(client, "<IsDowned>k__BackingField", 0, out b);
                _fDamagedEvent = FieldOffset(client, "OnDamagedEvent", 0, out c);
                _fHealedEvent = FieldOffset(client, "OnHealedEvent", 0, out d);
                if (!(a && b && c && d) || _fHealth <= 0 || _fDowned <= 0 || _fDamagedEvent <= 0 || _fHealedEvent <= 0)
                { why = $"a field of ClientSnowbreedPlayerHealthModule is missing (health {_fHealth}, IsDowned {_fDowned}, OnDamagedEvent {_fDamagedEvent}, OnHealedEvent {_fHealedEvent})"; goto done; }
                _fMaxP = FieldOffset(health, "maxHealthPrecise", 0, out a);
                _fHealthP = FieldOffset(health, "healthPrecise", 0, out b);
                _fInv = FieldOffset(health, "fInverseDecimalFactor", 0, out c);
                if (!(a && b && c) || _fMaxP <= 0 || _fHealthP <= 0 || _fInv <= 0)
                { why = $"a field of SnowbreedHealth is missing (maxHealthPrecise {_fMaxP}, healthPrecise {_fHealthP}, fInverseDecimalFactor {_fInv})"; goto done; }

                if (!DelegateLayoutOk(out why)) goto done;
                _layoutOk = true;
                ShockLog.Line($"layout: DamagedEventArgs {dSize} bytes, HealedEventArgs {hSize} bytes; module health 0x{_fHealth:X}, IsDowned 0x{_fDowned:X}, OnDamagedEvent 0x{_fDamagedEvent:X}, OnHealedEvent 0x{_fHealedEvent:X}; SnowbreedHealth max 0x{_fMaxP:X}, health 0x{_fHealthP:X}, inverse factor 0x{_fInv:X}");
            }
            catch (Exception e) { why = $"{e.GetType().Name}: {e.Message}"; }
            done:
            _layoutWhy = why;
            if (!_layoutOk) ShockLog.Headline($"Damage and heal hooks REFUSED: {why}. No hit will shock and no heal will vibrate this run.");
            return _layoutOk;
        }

        // System.Delegate's fields in this game's mscorlib (dump.cs line 291630).
        private static readonly (string name, int offset)[] DelegateFields =
        {
            ("method_ptr", 0x10), ("invoke_impl", 0x18), ("m_target", 0x20), ("method", 0x28), ("extra_arg", 0x38), ("method_code", 0x40),
        };
        private const int MulticastDelegatesField = 0x78;

        private static bool DelegateLayoutOk(out string why)
        {
            why = "";
            var delClass = Il2CppClassPointerStore<Il2CppSystem.Delegate>.NativeClassPtr;
            var mcClass = Il2CppClassPointerStore<Il2CppSystem.MulticastDelegate>.NativeClassPtr;
            if (delClass == IntPtr.Zero || mcClass == IntPtr.Zero) { why = "System.Delegate class pointer not initialised"; return false; }
            foreach (var (name, offset) in DelegateFields)
            {
                var f = IL2CPP.il2cpp_class_get_field_from_name(delClass, name);
                if (f == IntPtr.Zero) { why = $"System.Delegate has no field {name}"; return false; }
                var got = (int)IL2CPP.il2cpp_field_get_offset(f);
                if (got != offset) { why = $"System.Delegate.{name} is at 0x{got:X}, expected 0x{offset:X}"; return false; }
            }
            var del = IL2CPP.il2cpp_class_get_field_from_name(mcClass, "delegates");
            if (del == IntPtr.Zero || (int)IL2CPP.il2cpp_field_get_offset(del) != MulticastDelegatesField) { why = "MulticastDelegate.delegates is not at 0x78"; return false; }
            foreach (var k in new[] { _damageClass, _healClass })
                if (!IL2CPP.il2cpp_class_is_subclass_of(k, mcClass, false)) { why = "an event's Action type is not a MulticastDelegate in il2cpp"; return false; }
            return true;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string name);

        /// <summary>
        /// The multicast invoker the game's own subscribers carry in extra_arg, read from the
        /// delegate already in the event, checked to be code inside GameAssembly.dll. Zero, with
        /// the reason, while the event has no subscriber yet or anything looks wrong.
        /// </summary>
        private static IntPtr ExistingInvoker(int eventField, IntPtr klass, long expectedRva, string name, out string why)
        {
            why = "";
            var m = _modulePtr;
            if (m == IntPtr.Zero || !Readable(m, eventField + 8)) { why = "the module is not readable"; return IntPtr.Zero; }
            var existing = *(IntPtr*)((byte*)m + eventField);
            if (existing == IntPtr.Zero) { why = $"the game has not subscribed to its own {name} yet"; return IntPtr.Zero; }
            if (!Readable(existing, 0x80)) { why = $"the delegate in {name} is not readable"; return IntPtr.Zero; }
            if (*(IntPtr*)existing != klass) { why = $"the delegate in {name} is not of the expected class"; return IntPtr.Zero; }
            var invoker = *(IntPtr*)((byte*)existing + 0x38);
            var ga = GetModuleHandleW("GameAssembly.dll");
            if (invoker == IntPtr.Zero || ga == IntPtr.Zero) { why = $"no multicast invoker in {name}'s delegate"; return IntPtr.Zero; }
            if (VirtualQuery(invoker, out var info, (UIntPtr)(uint)Marshal.SizeOf<MemoryBasicInformation>()) == UIntPtr.Zero
                || info.AllocationBase != ga || (info.Protect & (0x10 | 0x20 | 0x40 | 0x80)) == 0)
            { why = $"the multicast invoker in {name}'s delegate is not code in GameAssembly.dll"; return IntPtr.Zero; }
            var rva = invoker.ToInt64() - ga.ToInt64();
            ShockLog.Line($"{name}: the game's multicast invoker is at RVA 0x{rva:X} ({(rva == expectedRva ? "the one read in the disassembly" : $"NOT 0x{expectedRva:X} from the disassembly; the game was updated? the layout checks passed, so it is used")})");
            return invoker;
        }

        /// <summary>The delegate object, built by hand (see the class comment). Zero with a reason when anything is off.</summary>
        private static IntPtr BuildDelegate(IntPtr klass, IntPtr fp, IntPtr invoker, out string why)
        {
            why = "";
            var invoke = IL2CPP.il2cpp_class_get_method_from_name(klass, "Invoke", 1);
            if (invoke == IntPtr.Zero) { why = "Action.Invoke with 1 parameter not found"; return IntPtr.Zero; }
            var size = UnityVersionHandler.MethodSize();
            if (size < 0x40 || size > 0x400) { why = $"implausible MethodInfo size {size}"; return IntPtr.Zero; }
            var mi = Marshal.AllocHGlobal(size);   // never freed: the delegate points at it for the rest of the run
            Buffer.MemoryCopy((void*)invoke, (void*)mi, size, size);
            var w = UnityVersionHandler.Wrap((Il2CppMethodInfo*)mi);
            w.MethodPointer = fp;
            w.VirtualMethodPointer = fp;

            var target = new Il2CppSystem.Object();
            var obj = IL2CPP.il2cpp_object_new(klass);
            if (obj == IntPtr.Zero) { why = "il2cpp_object_new returned null"; return IntPtr.Zero; }
            KeepAlive.Add(new Il2CppSystem.Object(obj));   // a GC handle on it at once, before the fields are set
            var b = (byte*)obj;
            *(IntPtr*)(b + 0x10) = fp;
            *(IntPtr*)(b + 0x18) = fp;
            IL2CPP.il2cpp_gc_wbarrier_set_field(obj, (IntPtr)(b + 0x20), target.Pointer);
            *(IntPtr*)(b + 0x28) = mi;
            *(IntPtr*)(b + 0x38) = invoker;
            *(IntPtr*)(b + 0x40) = target.Pointer;
            KeepAlive.Add(target);
            ShockLog.Line($"delegate built by hand (offsets checked, MethodInfo copy of {size} bytes, extra_arg from the game's own subscriber)");
            return obj;
        }

        // ------------------------------------------------------------------ memory checks

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryBasicInformation
        {
            public IntPtr BaseAddress, AllocationBase;
            public uint AllocationProtect;
            public IntPtr RegionSize;
            public uint State, Protect, Type;
        }

        [DllImport("kernel32.dll")]
        private static extern UIntPtr VirtualQuery(IntPtr address, out MemoryBasicInformation info, UIntPtr length);

        /// <summary>Committed, readable, not a guard page, for the whole range.</summary>
        private static bool Readable(IntPtr p, int bytes)
        {
            if (p == IntPtr.Zero || bytes <= 0 || ((long)p & 7) != 0) return false;
            if (VirtualQuery(p, out var m, (UIntPtr)(uint)Marshal.SizeOf<MemoryBasicInformation>()) == UIntPtr.Zero) return false;
            const uint Commit = 0x1000, NoAccess = 0x01, GuardPage = 0x100;
            const uint ReadFlags = 0x02 | 0x04 | 0x08 | 0x20 | 0x40 | 0x80;
            if (m.State != Commit || (m.Protect & NoAccess) != 0 || (m.Protect & GuardPage) != 0 || (m.Protect & ReadFlags) == 0) return false;
            return (long)p + bytes <= (long)m.BaseAddress + (long)m.RegionSize;
        }

        /// <summary>The module's health after the event (ApplyDamage and ApplyHeal change it before raising the event).</summary>
        private static void ReadHealth(IntPtr module, out int healthP, out int maxP, out float factor, out bool downed, out bool ok)
        {
            healthP = maxP = 0; factor = 0f; downed = false; ok = false;
            if (!Readable(module, Math.Max(_fHealth, _fDowned) + 8)) return;
            downed = *((byte*)module + _fDowned) != 0;
            var h = *(IntPtr*)((byte*)module + _fHealth);
            if (!Readable(h, Math.Max(_fMaxP, Math.Max(_fHealthP, _fInv)) + 4)) return;
            maxP = *(int*)((byte*)h + _fMaxP);
            healthP = *(int*)((byte*)h + _fHealthP);
            factor = *(float*)((byte*)h + _fInv);
            ok = maxP > 0;
        }

        /// <summary>The game's IsDowned on the local module, read raw (main thread, no allocation). False when unknown.</summary>
        public static bool LocalDowned
        {
            get
            {
                var m = _modulePtr;
                if (m == IntPtr.Zero || !_layoutOk) return false;
                return *((byte*)m + _fDowned) != 0;
            }
        }

        // ------------------------------------------------------------------ the callbacks

        /// <summary>(method_code, pointer to the DamagedEventArgs copy, method). Never throws, never calls Unity.</summary>
        [UnmanagedCallersOnly]
        private static void OnDamagedRaw(IntPtr code, IntPtr args, IntPtr method)
        {
            var first = !_damageProven;
            try
            {
                if (first && !Guard.Enter(Guard.Damage, StepDamageFirst)) return;
                _damageCalls++;
                if (args == IntPtr.Zero) { _errors++; return; }
                var b = (byte*)args;
                var mine = _modulePtr;
                var mod = *(IntPtr*)(b + _dModule);
                if (mod == IntPtr.Zero || mod != mine) { _foreign++; return; }
                var hit = new Hit
                {
                    Dealer = *(uint*)(b + _dDealer),
                    AmountPrecise = *(uint*)(b + _dAmountP),
                    Amount = *(float*)(b + _dAmount),
                    Killed = *(b + _dKilled) != 0,
                };
                ReadHealth(mine, out hit.HealthPrecise, out hit.MaxPrecise, out hit.Factor, out hit.Downed, out hit.HealthRead);
                if (Hits.Count < 64) Hits.Enqueue(hit); else _overflow++;
            }
            catch { _errors++; }
            finally
            {
                if (first) { _damageProven = true; try { Guard.Leave(Guard.Damage, StepDamageFirst); } catch { } }
            }
        }

        /// <summary>(method_code, pointer to the HealedEventArgs copy, method). Never throws, never calls Unity.</summary>
        [UnmanagedCallersOnly]
        private static void OnHealedRaw(IntPtr code, IntPtr args, IntPtr method)
        {
            var first = !_healProven;
            try
            {
                if (first && !Guard.Enter(Guard.Heal, StepHealFirst)) return;
                _healCalls++;
                if (args == IntPtr.Zero) { _errors++; return; }
                var b = (byte*)args;
                var mine = _modulePtr;
                var mod = *(IntPtr*)(b + _hModule);
                if (mod == IntPtr.Zero || mod != mine) { _foreign++; return; }
                var heal = new Heal
                {
                    Healer = *(uint*)(b + _hHealer),
                    AmountPrecise = *(uint*)(b + _hAmountP),
                    Amount = *(float*)(b + _hAmount),
                };
                ReadHealth(mine, out heal.HealthPrecise, out heal.MaxPrecise, out heal.Factor, out heal.Downed, out heal.HealthRead);
                if (Heals.Count < 64) Heals.Enqueue(heal); else _overflow++;
            }
            catch { _errors++; }
            finally
            {
                if (first) { _healProven = true; try { Guard.Leave(Guard.Heal, StepHealFirst); } catch { } }
            }
        }

        /// <summary>Main thread: hands every queued hit and heal on.</summary>
        public static void Drain(Action<Hit> onHit, Action<Heal> onHeal)
        {
            var n = 0;
            while (n++ < 32 && Hits.TryDequeue(out var h)) onHit(h);
            n = 0;
            while (n++ < 32 && Heals.TryDequeue(out var e)) onHeal(e);
        }
    }
}
