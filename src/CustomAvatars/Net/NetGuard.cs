using System;
using System.Collections.Generic;
using System.IO;

namespace CustomAvatars.Net
{
    /// <summary>
    /// A crash guard for the network code's native calls. A native fault (an access violation in
    /// GameAssembly) cannot be caught, so before a step that has not yet returned once in this run,
    /// the step's name is written to <see cref="FilePath"/> and the log is flushed; when the step
    /// returns, the file is deleted. A file found at startup means the previous run died inside
    /// that step. Networking then stays off for this run, with a headline and the panel's Net line
    /// saying why, until the file is deleted or `net_rearm = on` is set.
    ///
    /// The first few runs of each step are also logged before they run, flushed, so the log of a
    /// crash names the step without a dump.
    /// </summary>
    public static class NetGuard
    {
        public const string FileName = "net-crash-guard.txt";
        private const int LoggedRuns = 3;

        public static string FilePath => Path.Combine(ModLog.OutputDir, FileName);
        /// <summary>The step the previous run died in, or null.</summary>
        public static string Tripped { get; private set; }
        public static string TrippedAt { get; private set; } = "";

        private static readonly HashSet<string> Passed = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> Runs = new Dictionary<string, int>(StringComparer.Ordinal);
        private static bool _checked;
        private static string _open;

        /// <summary>Once, before any network step: reads a marker left by the previous run.</summary>
        public static void CheckAtStartup(bool rearm)
        {
            if (_checked) return;
            _checked = true;
            try
            {
                if (!File.Exists(FilePath)) return;
                var text = File.ReadAllText(FilePath).Trim();
                if (rearm)
                {
                    File.Delete(FilePath);
                    ModLog.Headline($"{ModLog.Stamp} Net sync re-armed by `net_rearm = on`: the marker of the previous run's crash in step `{FirstLine(text)}` is deleted, and the network code runs again this time.");
                    return;
                }
                Tripped = FirstLine(text);
                TrippedAt = text;
                ModLog.Headline($"{ModLog.Stamp} Net sync is OFF for this run: the previous run of the game ended inside the network step `{Tripped}` ({FileName} was left behind). Nothing is sent or read for the network this run. " +
                                $"To try again, delete `{FilePath}` or set `net_rearm = on` in settings.txt, then restart the game.");
            }
            catch (Exception e) { ModLog.Fail("Net sync: reading the crash guard file", e); }
        }

        private static string FirstLine(string text)
        {
            var i = text.IndexOf('\n');
            return (i < 0 ? text : text.Substring(0, i)).Trim();
        }

        /// <summary>
        /// Before a risky native step. Returns false when networking must not run at all this
        /// session (the guard tripped). Must be paired with <see cref="Leave"/> in a finally.
        /// </summary>
        public static bool Enter(string step)
        {
            if (Tripped != null) return false;
            Runs.TryGetValue(step, out var n);
            Runs[step] = n + 1;
            if (n < LoggedRuns)
            {
                ModLog.Line($"- {ModLog.Stamp} Net sync step `{step}`: about to run ({n + 1}{(n + 1 == LoggedRuns ? ", last logged" : "")})");
                ModLog.FlushNow();
            }
            if (Passed.Contains(step)) return true;
            try
            {
                File.WriteAllText(FilePath, $"{step}\nwritten {DateTime.Now:yyyy-MM-dd HH:mm:ss} by CustomAvatars {Core.Version} before a network step that has not returned in this run yet. If the game crashed, this is where. Delete this file or set net_rearm = on to try again.\n");
                _open = step;
            }
            catch (Exception e) { ModLog.Fail("Net sync: writing the crash guard file", e); }
            return true;
        }

        public static void Leave(string step)
        {
            if (Tripped != null || Passed.Contains(step)) return;
            Passed.Add(step);
            try { if (_open == step && File.Exists(FilePath)) File.Delete(FilePath); _open = null; }
            catch (Exception e) { ModLog.Fail("Net sync: deleting the crash guard file", e); }
            ModLog.Line($"- {ModLog.Stamp} Net sync step `{step}` returned for the first time");
        }

        public static string Line => Tripped == null
            ? $"armed; steps proven this run: {(Passed.Count == 0 ? "none yet" : string.Join(", ", Passed))}"
            : $"TRIPPED: the previous run died in `{Tripped}`; delete {FileName} or set net_rearm = on";
    }
}
