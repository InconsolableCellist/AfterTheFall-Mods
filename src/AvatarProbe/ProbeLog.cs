using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using MelonLoader.Utils;

namespace AtfAvatarProbe
{
    /// <summary>
    /// The session log, UserData/AtfAvatarProbe/probe-&lt;time&gt;.md. Adapted from
    /// AtfAvatarRecon's ReconLog: the file is the main sink and the MelonLoader console gets
    /// headlines only. Lines are buffered and flushed once a second from a timer thread.
    /// Player names registered with <see cref="Redact"/> never reach the file.
    /// </summary>
    public static class ProbeLog
    {
        private static StreamWriter _writer;
        private static bool _closed;
        private static Timer _flushTimer;
        private static readonly object Gate = new object();

        private static readonly List<KeyValuePair<string, string>> Redactions = new List<KeyValuePair<string, string>>();

        // Failures per context. The first one of each context is written in full, later ones
        // are only counted, so a failure that repeats every frame costs one log entry.
        private static readonly Dictionary<string, int> Failures = new Dictionary<string, int>();

        public static string OutputDir => Path.Combine(MelonEnvironment.UserDataDirectory, "AtfAvatarProbe");

        public static string CurrentFile { get; private set; }

        public static string Stamp => $"[{DateTime.Now:HH:mm:ss.fff}]";

        /// <summary>Registers a player name to hide. Returns the placeholder used for it.</summary>
        public static string Redact(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length < 3) return name;
            lock (Gate)
            {
                for (var i = 0; i < Redactions.Count; i++)
                    if (Redactions[i].Key == name) return Redactions[i].Value;
                var placeholder = $"<player {Redactions.Count + 1}>";
                Redactions.Add(new KeyValuePair<string, string>(name, placeholder));
                return placeholder;
            }
        }

        private static string Clean(string text)
        {
            if (text == null || Redactions.Count == 0) return text;
            for (var i = 0; i < Redactions.Count; i++)
                if (text.Contains(Redactions[i].Key)) text = text.Replace(Redactions[i].Key, Redactions[i].Value);
            return text;
        }

        private static StreamWriter Writer
        {
            get
            {
                if (_writer != null) return _writer;
                if (_closed) return StreamWriter.Null;
                Directory.CreateDirectory(OutputDir);
                CurrentFile = Path.Combine(OutputDir, $"probe-{DateTime.Now:yyyyMMdd-HHmmss}.md");
                _writer = new StreamWriter(CurrentFile, append: true, Encoding.UTF8) { AutoFlush = false };
                _flushTimer = new Timer(_ => FlushNow(), null, 1000, 1000);
                _writer.WriteLine($"# After the Fall avatar probe, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                _writer.WriteLine($"mod version {Core.Version}");
                _writer.WriteLine();
                return _writer;
            }
        }

        /// <summary>Goes to the console and the file.</summary>
        public static void Headline(string text)
        {
            lock (Gate)
            {
                text = Clean(text);
                Core.Log?.Msg(text);
                Writer.WriteLine(text);
            }
        }

        /// <summary>File only.</summary>
        public static void Line(string text = "")
        {
            lock (Gate) Writer.WriteLine(Clean(text));
        }

        public static void Section(string title)
        {
            lock (Gate)
            {
                title = Clean(title);
                Writer.WriteLine();
                Writer.WriteLine($"## {title}");
                Writer.WriteLine();
                Core.Log?.Msg($"--- probe: {title} ---");
            }
        }

        /// <summary>
        /// Logs a failure. The first failure of a context is written with its stack trace; later
        /// ones only raise the count shown in the status file.
        /// </summary>
        public static void Fail(string context, Exception e)
        {
            lock (Gate)
            {
                Failures.TryGetValue(context, out var n);
                Failures[context] = n + 1;
                if (n > 0) return;
                Core.Log?.Warning($"probe: {context} failed: {e.GetType().Name}: {e.Message} (later failures of this kind are only counted)");
                Writer.WriteLine(Clean($"- {Stamp} **{context} FAILED**: {e.GetType().Name}: {e.Message}"));
                var trace = e.StackTrace;
                if (!string.IsNullOrEmpty(trace))
                {
                    Writer.WriteLine("  ```");
                    var lines = trace.Split('\n');
                    for (var i = 0; i < lines.Length && i < 12; i++) Writer.WriteLine("  " + lines[i].TrimEnd());
                    Writer.WriteLine("  ```");
                }
            }
        }

        public static void Try(string context, Action action)
        {
            try { action(); }
            catch (Exception e) { Fail(context, e); }
        }

        public static List<KeyValuePair<string, int>> FailureCounts()
        {
            lock (Gate) return new List<KeyValuePair<string, int>>(Failures);
        }

        /// <summary>Writes buffered lines now, for the line before a call that might crash the game.</summary>
        public static void FlushNow()
        {
            lock (Gate)
            {
                try { _writer?.Flush(); }
                catch (Exception) { /* disk full or file gone: the next flush tries again */ }
            }
        }

        public static void Close()
        {
            lock (Gate)
            {
                _flushTimer?.Dispose();
                _flushTimer = null;
                _closed = true;
                if (_writer == null) return;
                _writer.WriteLine();
                _writer.WriteLine($"_closed {DateTime.Now:HH:mm:ss}_");
                _writer.Dispose();
                _writer = null;
            }
        }
    }
}
