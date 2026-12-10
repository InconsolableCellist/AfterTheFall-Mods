using System;
using System.Collections.Generic;
using System.IO;

namespace VisualCues
{
    /// <summary>
    /// Crash guard for the native steps, the pattern of StayPutVR's Guard and CustomAvatars'
    /// NetGuard. A native fault cannot be caught: the game just closes. So before a step that has
    /// not yet returned once in this run, a marker file
    /// <c>UserData\VisualCues\crash-guard-&lt;feature&gt;.txt</c> naming the step is written and
    /// the session log is flushed; when the step returns, the file is deleted. A file found at
    /// startup means the previous run died inside that step: the feature stays off for this run,
    /// and the console says so. Deleting the file turns it back on at the next start.
    ///
    /// Features: <c>input</c> (the OpenVR calls for the stick click and the haptics),
    /// <c>hooks</c> (installing the Harmony patches), <c>fmod</c> (the Ctrl+Shift+4 event list).
    /// </summary>
    public static class Guard
    {
        public const string Input = "input", Hooks = "hooks", Fmod = "fmod";

        private static readonly Dictionary<string, string> TrippedSteps = new Dictionary<string, string>(StringComparer.Ordinal);

        public static string FileFor(string feature) => Path.Combine(ModPaths.Root, $"crash-guard-{feature}.txt");

        public static void CheckAtStartup()
        {
            foreach (var f in new[] { Input, Hooks, Fmod })
            {
                try
                {
                    var path = FileFor(f);
                    if (!File.Exists(path)) continue;
                    var text = File.ReadAllText(path).Trim();
                    var nl = text.IndexOf('\n');
                    var step = (nl < 0 ? text : text.Substring(0, nl)).Trim();
                    TrippedSteps[f] = step;
                    CueLog.Headline($"CRASH GUARD: the previous run of the game ended inside `{step}`, so `{f}` stays OFF this run. Delete `{path}` to try it again at the next start.");
                }
                catch (Exception e) { CueLog.Headline($"Could not read the crash guard file for `{f}`: {e.Message}"); }
            }
        }

        public static bool IsTripped(string feature) => TrippedSteps.ContainsKey(feature);
        public static string TrippedStep(string feature) => TrippedSteps.TryGetValue(feature, out var s) ? s : null;

        /// <summary>Writes the marker before a risky step. False when the feature is tripped (do not run the step).</summary>
        public static bool Enter(string feature, string step)
        {
            if (IsTripped(feature)) return false;
            try
            {
                Directory.CreateDirectory(ModPaths.Root);
                File.WriteAllText(FileFor(feature), step + "\n" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
                CueLog.Line($"crash guard: entering `{step}`");
                CueLog.FlushNow();
            }
            catch { }
            return true;
        }

        public static void Leave(string feature, string step)
        {
            try { File.Delete(FileFor(feature)); } catch { }
            CueLog.Line($"crash guard: `{step}` returned");
        }
    }
}
