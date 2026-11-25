using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using MelonLoader;
using MelonLoader.Utils;

namespace AtfAvatarRecon
{
    /// <summary>
    /// Session-scoped recon transcript. Hierarchy and blendshape dumps run to thousands of
    /// lines, which is unusable in the MelonLoader console but exactly right in a file you
    /// can grep after taking the headset off — so the file is the primary sink and the
    /// console gets headlines only.
    /// </summary>
    public static class ReconLog
    {
        private static StreamWriter _writer;
        private static bool _closed;
        // Lines are buffered and written to disk once a second from a timer thread, so a
        // burst of log lines never turns into a synchronous disk write per line on the
        // game's main thread. At worst the last second is missing after a hard crash.
        private static Timer _flushTimer;
        private static readonly object Gate = new object();

        // Remote players' objects are named after the player. Those names are replaced before
        // a line is written, so a transcript never holds another person's name.
        private static readonly List<KeyValuePair<string, string>> Redactions = new List<KeyValuePair<string, string>>();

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

        public static string OutputDir => Path.Combine(MelonEnvironment.UserDataDirectory, "AtfAvatarRecon");

        public static string CurrentFile { get; private set; }

        private static StreamWriter Writer
        {
            get
            {
                if (_writer != null) return _writer;
                // OnApplicationQuit fires while Update is still running for a few frames;
                // without this the shutdown ticks opened a second, near-empty transcript.
                if (_closed) return StreamWriter.Null;
                Directory.CreateDirectory(OutputDir);
                CurrentFile = Path.Combine(OutputDir, $"recon-{DateTime.Now:yyyyMMdd-HHmmss}.md");
                _writer = new StreamWriter(CurrentFile, append: true, Encoding.UTF8) { AutoFlush = false };
                _flushTimer = new Timer(_ => FlushNow(), null, 1000, 1000);
                _writer.WriteLine($"# After the Fall avatar recon — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                _writer.WriteLine($"mod version {Core.Version}");
                _writer.WriteLine();
                return _writer;
            }
        }

        /// <summary>A headline: goes to both the console and the file.</summary>
        public static void Headline(string text)
        {
            lock (Gate)
            {
                text = Clean(text);
                Core.Log.Msg(text);
                Writer.WriteLine(text);
            }
        }

        /// <summary>Detail: file only.</summary>
        public static void Line(string text = "")
        {
            lock (Gate)
            {
                Writer.WriteLine(Clean(text));
            }
        }

        public static void Section(string title)
        {
            lock (Gate)
            {
                title = Clean(title);
                Writer.WriteLine();
                Writer.WriteLine($"## {title}");
                Writer.WriteLine();
                Core.Log.Msg($"--- recon: {title} ---");
            }
        }

        public static void KeyValue(string key, object value) => Line($"- **{key}**: {Describe(value)}");

        public static void Error(string context, Exception e)
        {
            lock (Gate)
            {
                Core.Log.Warning($"recon: {context}: {e.GetType().Name}: {e.Message}");
                Writer.WriteLine(Clean($"- _{context} FAILED: {e.GetType().Name}: {e.Message}_"));
            }
        }

        /// <summary>
        /// Wraps a probe so one unavailable member can't abort a whole dump — half a recon
        /// pass is still worth a headset session, and the failure line names what to fix.
        /// </summary>
        public static void Try(string context, Action probe)
        {
            try { probe(); }
            catch (Exception e) { Error(context, e); }
        }

        public static void TryKeyValue(string key, Func<object> probe)
        {
            try { KeyValue(key, probe()); }
            catch (Exception e) { Line($"- **{key}**: _unavailable ({e.GetType().Name}: {e.Message})_"); }
        }

        private static string Describe(object value) => value == null ? "null" : value.ToString();

        /// <summary>Writes buffered lines to disk. Called once a second by the timer.</summary>
        private static void FlushNow()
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
                if (_writer == null) { _closed = true; return; }
                _closed = true;
                _writer.WriteLine();
                _writer.WriteLine($"_closed {DateTime.Now:HH:mm:ss}_");
                _writer.Dispose();
                _writer = null;
            }
        }
    }
}
