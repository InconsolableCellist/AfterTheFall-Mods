using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;

namespace VisualCues
{
    /// <summary>
    /// Guarded Harmony patching, carried over from the DoE mod. IL2CPP folds methods with an
    /// identical body into one native function, so a patch on a trivial method can land on
    /// thousands of others and kill the process. The DoE copy compared every target with one
    /// known empty method; this game has no such address on record (no dump in the tree), so
    /// the AtF copy reads the target's first bytes instead and refuses anything that is a bare
    /// <c>ret</c>, a constant return, or a jump thunk into other code. It also refuses a target
    /// that shares its native address with one already patched. Every target is an exact
    /// overload, its native pointer read from the interop-generated method-info field. The RVA
    /// of each target is logged so it can be checked in a disassembly later.
    /// </summary>
    public static class Hooks
    {
        private static HarmonyLib.Harmony _harmony;
        private static readonly List<string> Installed = new List<string>();
        private static readonly List<string> Failed = new List<string>();
        private static readonly List<string> Refused = new List<string>();
        private static readonly Dictionary<IntPtr, string> PatchedPointers = new Dictionary<IntPtr, string>();
        private static IntPtr _gameAssembly;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);

        public static int InstalledCount => Installed.Count;

        public static void Init(HarmonyLib.Harmony harmony)
        {
            _harmony = harmony;
            try { _gameAssembly = GetModuleHandleW("GameAssembly.dll"); } catch { }
        }

        public static IntPtr NativePointer(MethodInfo method)
        {
            try
            {
                // The utility lives in Il2CppInterop.Common, not Runtime: 0.1.0 looked it up by
                // reflection in the Runtime assembly, found nothing, and refused every patch
                // ("native method not found", the 2026-12-10 headset test).
                var field = Il2CppInterop.Common.Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(method);
                if (field != null)
                {
                    var methodInfoPtr = (IntPtr)field.GetValue(null);
                    if (methodInfoPtr != IntPtr.Zero) return Marshal.ReadIntPtr(methodInfoPtr);
                }
            }
            catch (Exception e) { Failed.Add($"pointer lookup for {method.DeclaringType?.Name}.{method.Name} threw {e.GetType().Name}"); }
            return IntPtr.Zero;
        }

        /// <summary>Why the code at <paramref name="ptr"/> looks like a shared trivial body, or null.</summary>
        private static string Trivial(IntPtr ptr)
        {
            var b = new byte[8];
            Marshal.Copy(ptr, b, 0, b.Length);
            if (b[0] == 0xC3) return "a bare ret";
            if (b[0] == 0xE9 || (b[0] == 0xFF && b[1] == 0x25) || (b[0] == 0x48 && b[1] == 0xFF && b[2] == 0x25)) return "a jump thunk into other code";
            // xor eax,eax / ret ; mov al,1 / ret ; mov eax,imm32 / ret
            if ((b[0] == 0x33 || b[0] == 0x31 || b[0] == 0x32 || b[0] == 0x30) && b[1] == 0xC0 && b[2] == 0xC3) return "a constant return";
            if (b[0] == 0xB0 && b[2] == 0xC3) return "a constant return";
            if (b[0] == 0xB8 && b[5] == 0xC3) return "a constant return";
            if (b[0] == 0x0F && b[1] == 0x57 && b[2] == 0xC0 && b[3] == 0xC3) return "a constant return";
            return null;
        }

        public static bool Patch(MethodInfo target, MethodInfo prefix, MethodInfo postfix, string label)
        {
            if (target == null) { Failed.Add($"{label}: method not found in this game build"); return false; }
            IntPtr ptr;
            try { ptr = NativePointer(target); }
            catch (Exception e) { Refused.Add($"{label}: pointer lookup threw {e.GetType().Name}"); return false; }
            if (ptr == IntPtr.Zero) { Refused.Add($"{label}: native method not found"); return false; }
            string why;
            try { why = Trivial(ptr); }
            catch (Exception e) { Refused.Add($"{label}: its code could not be read ({e.GetType().Name})"); return false; }
            if (why != null) { Refused.Add($"{label}: its code is {why}, which IL2CPP may share with other methods"); return false; }
            if (PatchedPointers.TryGetValue(ptr, out var other) && other != label) { Refused.Add($"{label}: shares native code with the already patched {other}"); return false; }

            var rva = _gameAssembly != IntPtr.Zero ? $"RVA 0x{(ptr.ToInt64() - _gameAssembly.ToInt64()):X}" : $"@0x{ptr.ToInt64():X}";
            try
            {
                _harmony.Patch(target,
                    prefix: prefix == null ? null : new HarmonyMethod(prefix),
                    postfix: postfix == null ? null : new HarmonyMethod(postfix));
                PatchedPointers[ptr] = label;
                Installed.Add($"{label} ({rva})");
                return true;
            }
            catch (Exception e)
            {
                Failed.Add($"{label} ({rva}): {e.GetType().Name}: {e.Message}");
                return false;
            }
        }

        /// <summary>The declared overload of <paramref name="name"/> whose parameter types are exactly <paramref name="args"/>.</summary>
        public static MethodInfo Exact(Type owner, string name, params Type[] args) =>
            owner.GetMethod(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, args, null);

        public static MethodInfo Of(Type owner, string name) =>
            owner.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        public static void Report()
        {
            foreach (var s in Installed) CueLog.Line($"patch ok: {s}");
            foreach (var s in Refused) CueLog.Headline($"patch REFUSED: {s}");
            foreach (var s in Failed) CueLog.Headline($"patch FAILED: {s}");
            CueLog.Headline($"Patches: {Installed.Count} installed, {Refused.Count} refused, {Failed.Count} failed.");
        }

        public static string Describe() => $"{Installed.Count} installed, {Refused.Count} refused, {Failed.Count} failed";
    }
}
