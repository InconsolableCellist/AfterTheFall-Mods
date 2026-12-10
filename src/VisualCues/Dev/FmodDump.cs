using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace VisualCues.Dev
{
    /// <summary>
    /// Ctrl+Shift+4: every FMOD event path in the banks the game has loaded, written to
    /// <c>UserData\VisualCues\fmod-events.txt</c>. That list is what <c>sound_rule_words</c> is
    /// tuned from. The bank file <c>Master Bank.strings.bank</c> stores the paths compressed, so
    /// they are asked from FMOD itself: the Studio system handle from
    /// <c>FMODUnity.RuntimeManager.StudioSystem</c>, then FMOD's own C API in
    /// <c>fmodstudio.dll</c> (already loaded by the game): the bank list, and each bank's string
    /// table. Read-only. Crash-guarded (feature <c>fmod</c>), since these are raw native calls.
    /// </summary>
    public static class FmodDump
    {
        [DllImport("fmodstudio", CallingConvention = CallingConvention.StdCall)] private static extern int FMOD_Studio_System_GetBankCount(IntPtr system, out int count);
        [DllImport("fmodstudio", CallingConvention = CallingConvention.StdCall)] private static extern int FMOD_Studio_System_GetBankList(IntPtr system, IntPtr[] array, int capacity, out int count);
        [DllImport("fmodstudio", CallingConvention = CallingConvention.StdCall)] private static extern int FMOD_Studio_Bank_GetStringCount(IntPtr bank, out int count);
        [DllImport("fmodstudio", CallingConvention = CallingConvention.StdCall)] private static extern int FMOD_Studio_Bank_GetStringInfo(IntPtr bank, int index, out Guid id, byte[] path, int size, out int retrieved);
        [DllImport("fmodstudio", CallingConvention = CallingConvention.StdCall)] private static extern int FMOD_Studio_Bank_GetPath(IntPtr bank, byte[] path, int size, out int retrieved);

        private const string Step = "fmod: listing the event paths of the loaded banks";

        public static void Run()
        {
            if (Guard.IsTripped(Guard.Fmod)) { CueLog.Headline($"FMOD event list is off this run: the last run died in `{Guard.TrippedStep(Guard.Fmod)}`."); return; }
            IntPtr system;
            try { system = Il2CppFMODUnity.RuntimeManager.StudioSystem.handle; }
            catch (Exception e) { CueLog.Headline($"FMOD event list: no Studio system ({e.GetType().Name}: {e.Message})."); return; }
            if (system == IntPtr.Zero) { CueLog.Headline("FMOD event list: the Studio system handle is empty."); return; }

            if (!Guard.Enter(Guard.Fmod, Step)) return;
            try
            {
                var paths = new SortedSet<string>(StringComparer.Ordinal);
                var banks = new List<string>();
                if (FMOD_Studio_System_GetBankCount(system, out var n) != 0 || n <= 0) { CueLog.Headline("FMOD event list: no banks reported."); return; }
                var list = new IntPtr[n];
                if (FMOD_Studio_System_GetBankList(system, list, n, out var got) != 0) { CueLog.Headline("FMOD event list: the bank list could not be read."); return; }
                var buf = new byte[512];
                for (var i = 0; i < got; i++)
                {
                    var bank = list[i];
                    string bankPath = "?";
                    if (FMOD_Studio_Bank_GetPath(bank, buf, buf.Length, out var r0) == 0 && r0 > 1) bankPath = Encoding.UTF8.GetString(buf, 0, r0 - 1);
                    var sc = 0;
                    if (FMOD_Studio_Bank_GetStringCount(bank, out sc) != 0) sc = 0;
                    banks.Add($"{bankPath} ({sc} strings)");
                    for (var j = 0; j < sc; j++)
                    {
                        if (FMOD_Studio_Bank_GetStringInfo(bank, j, out _, buf, buf.Length, out var r) != 0 || r <= 1) continue;
                        paths.Add(Encoding.UTF8.GetString(buf, 0, r - 1));
                    }
                }
                var file = Path.Combine(ModPaths.Root, "fmod-events.txt");
                var sb = new StringBuilder();
                sb.AppendLine($"# FMOD paths in the loaded banks, {DateTime.Now:yyyy-MM-dd HH:mm}. Banks: {string.Join(", ", banks)}");
                foreach (var p in paths) sb.AppendLine(p);
                File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
                CueLog.Headline($"FMOD event list: {paths.Count} paths from {got} bank(s) written to {file}.");
            }
            catch (Exception e) { CueLog.Headline($"FMOD event list failed: {e.GetType().Name}: {e.Message}"); }
            finally { Guard.Leave(Guard.Fmod, Step); }
        }
    }
}
