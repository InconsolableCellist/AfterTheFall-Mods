using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using MelonLoader.Utils;

namespace CustomAvatars
{
    /// <summary>
    /// The session log, UserData/CustomAvatars/session-&lt;time&gt;.md. Copied from
    /// AtfAvatarProbe's ProbeLog: the file is the main sink and the MelonLoader console gets
    /// headlines only, never Unity's log. Player names registered with <see cref="Redact"/> never
    /// reach the file. Safe to call from any thread.
    ///
    /// Since 0.7.3 the calling thread only queues the line; a timer thread writes the queue to the
    /// file and flushes it twice a second, so the main thread never waits for the disk or for the
    /// lock the flush holds. <see cref="FlushNow"/> writes the queue and flushes synchronously,
    /// for the crash-critical network step lines.
    /// </summary>
    public static class ModLog
    {
        private static StreamWriter _writer;
        private static bool _closed;
        private static Timer _flushTimer;
        private static readonly object Gate = new object();
        private static readonly ConcurrentQueue<string> Queue = new ConcurrentQueue<string>();

        private static readonly List<KeyValuePair<string, string>> Redactions = new List<KeyValuePair<string, string>>();

        // Failures per context. The first one of each context is written in full, later ones
        // are only counted, so a failure that repeats every frame costs one log entry.
        private static readonly Dictionary<string, int> Failures = new Dictionary<string, int>();

        public static string OutputDir => Path.Combine(MelonEnvironment.UserDataDirectory, "CustomAvatars");

        public static string CurrentFile { get; private set; }

        public static string Stamp => $"[{DateTime.Now:HH:mm:ss.fff}]";

        /// <summary>Lines queued since the start, for the 10 s summary.</summary>
        public static long LinesQueued;

        /// <summary>Registers a player name to hide. Returns the placeholder used for it.</summary>
        public static string Redact(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length < 3) return name;
            lock (Redactions)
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
            if (text == null) return "";
            lock (Redactions)
            {
                for (var i = 0; i < Redactions.Count; i++)
                    if (text.Contains(Redactions[i].Key)) text = text.Replace(Redactions[i].Key, Redactions[i].Value);
            }
            return text;
        }

        /// <summary>Under <see cref="Gate"/>.</summary>
        private static StreamWriter Writer
        {
            get
            {
                if (_writer != null) return _writer;
                if (_closed) return StreamWriter.Null;
                Directory.CreateDirectory(OutputDir);
                CurrentFile = Path.Combine(OutputDir, $"session-{DateTime.Now:yyyyMMdd-HHmmss}.md");
                _writer = new StreamWriter(CurrentFile, append: true, Encoding.UTF8, 1 << 16) { AutoFlush = false };
                _writer.WriteLine($"# After the Fall custom avatars, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                _writer.WriteLine($"mod version {Core.Version}");
                _writer.WriteLine();
                return _writer;
            }
        }

        private static void Enqueue(string line)
        {
            var t0 = Stopwatch.GetTimestamp();
            Queue.Enqueue(Clean(line));
            Interlocked.Increment(ref LinesQueued);
            if (_flushTimer == null && !_closed)
            {
                lock (Gate)
                {
                    if (_flushTimer == null && !_closed)
                    {
                        _ = Writer;
                        _flushTimer = new Timer(_ => FlushNow(), null, 500, 500);
                    }
                }
            }
            Perf.Logging(Stopwatch.GetTimestamp() - t0);
        }

        /// <summary>Goes to the MelonLoader console and the file.</summary>
        public static void Headline(string text)
        {
            text = Clean(text);
            Core.Log?.Msg(text);
            Enqueue(text);
        }

        /// <summary>File only.</summary>
        public static void Line(string text = "") => Enqueue(text);

        public static void Section(string title)
        {
            title = Clean(title);
            Enqueue("");
            Enqueue($"## {title}");
            Enqueue("");
            Core.Log?.Msg($"--- custom avatars: {title} ---");
        }

        /// <summary>
        /// Logs a failure. The first failure of a context is written with its stack trace; later
        /// ones only raise the count shown in the status file.
        /// </summary>
        public static void Fail(string context, Exception e)
        {
            lock (Failures)
            {
                Failures.TryGetValue(context, out var n);
                Failures[context] = n + 1;
                if (n > 0) return;
            }
            Core.Log?.Warning($"custom avatars: {context} failed: {e.GetType().Name}: {e.Message} (later failures of this kind are only counted)");
            Enqueue($"- {Stamp} **{context} FAILED**: {e.GetType().Name}: {e.Message}");
            var trace = e.StackTrace;
            if (!string.IsNullOrEmpty(trace))
            {
                Enqueue("  ```");
                var lines = trace.Split('\n');
                for (var i = 0; i < lines.Length && i < 16; i++) Enqueue("  " + lines[i].TrimEnd());
                Enqueue("  ```");
            }
        }

        /// <summary>A failure that is not an exception: one line, the first time per context.</summary>
        public static void Problem(string context, string text)
        {
            lock (Failures)
            {
                Failures.TryGetValue(context, out var n);
                Failures[context] = n + 1;
                if (n > 0) return;
            }
            Core.Log?.Warning($"custom avatars: {text}");
            Enqueue($"- {Stamp} **{context} FAILED**: {text}");
        }

        public static void Try(string context, Action action)
        {
            try { action(); }
            catch (Exception e) { Fail(context, e); }
        }

        public static List<KeyValuePair<string, int>> FailureCounts()
        {
            lock (Failures) return new List<KeyValuePair<string, int>>(Failures);
        }

        /// <summary>Writes every queued line and flushes the file. Synchronous: the caller waits for the disk.</summary>
        public static void FlushNow()
        {
            lock (Gate)
            {
                try
                {
                    var w = Writer;
                    while (Queue.TryDequeue(out var line)) w.WriteLine(line);
                    w.Flush();
                }
                catch (Exception) { /* disk full or file gone: the next flush tries again */ }
            }
        }

        public static void Close()
        {
            FlushNow();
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
