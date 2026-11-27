using System;
using System.Collections.Generic;
using System.IO;

namespace StayPutVR
{
    /// <summary>
    /// Crash guard for the native steps, the pattern of CustomAvatars' NetGuard. A native fault
    /// cannot be caught: the game just closes. So before a step that has not yet returned once in
    /// this run, a marker file <c>UserData\StayPutVR\crash-guard-&lt;feature&gt;.txt</c> naming the
    /// step is written and the session log is flushed; when the step returns, the file is deleted.
    /// A file found at startup means the previous run died inside that step: the feature stays off
    /// for this run, the console and the session log say so, and the panel shows it. Deleting the
    /// file turns it back on at the next start.
    ///
    /// Features: <c>damage</c> (the hit subscription and the first hit it delivers), <c>heal</c>
    /// (the same for heals), <c>input</c> (the OpenVR calls for the stick gesture and the
    /// controller haptics).
    /// </summary>
    public static class Guard
    {
        public const string Damage = "damage", Heal = "heal", Input = "input";

        private static readonly Dictionary<string, string> TrippedSteps = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly HashSet<string> Passed = new HashSet<string>(StringComparer.Ordinal);

        public static string FileFor(string feature) => Path.Combine(ModPaths.Root, $"crash-guard-{feature}.txt");

        /// <summary>Once, at startup: reads the markers left by the previous run.</summary>
        public static void CheckAtStartup()
        {
            foreach (var f in new[] { Damage, Heal, Input })
            {
                try
                {
                    var path = FileFor(f);
                    if (!File.Exists(path)) continue;
                    var text = File.ReadAllText(path).Trim();
                    var nl = text.IndexOf('\n');
                    var step = (nl < 0 ? text : text.Substring(0, nl)).Trim();
                    TrippedSteps[f] = step;
                    ShockLog.Headline($"CRASH GUARD: the previous run of the game ended inside the step `{step}`, so `{f}` stays OFF this run. Delete `{path}` to try it again at the next start.");
                }
                catch (Exception e) { ShockLog.Headline($"Could not read the crash guard file for `{f}`: {e.Message}"); }
            }
        }

        public static bool IsTripped(string feature) => TrippedSteps.ContainsKey(feature);
        public static string TrippedStep(string feature) => TrippedSteps.TryGetValue(feature, out var s) ? s : null;

        /// <summary>Before a native step. False when the feature is off this run. Pair with <see cref="Leave"/> in a finally.</summary>
        public static bool Enter(string feature, string step)
        {
            lock (Passed) return EnterLocked(feature, step);
        }

        private static bool EnterLocked(string feature, string step)
        {
            if (TrippedSteps.ContainsKey(feature)) return false;
            if (Passed.Contains(step)) return true;
            try
            {
                ShockLog.Line($"native step `{step}`: about to run for the first time");
                ShockLog.FlushNow();
                File.WriteAllText(FileFor(feature), $"{step}\nwritten {DateTime.Now:yyyy-MM-dd HH:mm:ss} by StayPutVR {Core.Version} before a native step that had not returned yet in that run. If the game closed, this is where. Delete this file to try again.\n");
            }
            catch (Exception e) { ShockLog.Line($"could not write the crash guard file for `{step}`: {e.Message}"); }
            return true;
        }

        public static void Leave(string feature, string step)
        {
            lock (Passed) LeaveLocked(feature, step);
        }

        private static void LeaveLocked(string feature, string step)
        {
            if (TrippedSteps.ContainsKey(feature) || Passed.Contains(step)) return;
            Passed.Add(step);
            try { File.Delete(FileFor(feature)); } catch { }
            ShockLog.Line($"native step `{step}` returned for the first time");
        }

        public static string Describe()
        {
            if (TrippedSteps.Count == 0) lock (Passed) return $"no feature off; steps proven this run: {(Passed.Count == 0 ? "none yet" : string.Join(", ", Passed))}";
            var parts = new List<string>();
            foreach (var kv in TrippedSteps) parts.Add($"{kv.Key} OFF (last run died in `{kv.Value}`)");
            return string.Join("; ", parts);
        }
    }
}
