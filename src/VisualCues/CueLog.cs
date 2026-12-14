using System;
using System.IO;
using System.Text;
using System.Threading;

namespace VisualCues
{
    /// <summary>
    /// Session log under <c>UserData\VisualCues\logs\</c>: every cue the mod raised or refused,
    /// every call sent and received, and, with <c>log_sounds</c> on, the positioned game sounds
    /// it looked at. That last stream is the tuning tool: it says which FMOD event paths came
    /// from where, at what distance, and whether they were put down to an enemy, so the
    /// attribution radius and the sound rules can be set from a real session.
    ///
    /// Lines are buffered and written to disk once a second from a timer thread (as in the DoE
    /// mod since 0.1.5), so a burst of lines never becomes a disk write per line on the game's
    /// main thread. At worst the last second is missing after a hard crash.
    /// </summary>
    public static class CueLog
    {
        private static StreamWriter _writer;
        private static bool _closed;
        private static Timer _flushTimer;
        private static readonly object Gate = new object();

        public static string CurrentFile { get; private set; }

        private static StreamWriter Writer
        {
            get
            {
                if (_writer != null) return _writer;
                if (_closed) return StreamWriter.Null;
                Directory.CreateDirectory(ModPaths.LogDir);
                CurrentFile = Path.Combine(ModPaths.LogDir, $"cues-{DateTime.Now:yyyyMMdd-HHmmss}.md");
                _writer = new StreamWriter(CurrentFile, append: true, new UTF8Encoding(false)) { AutoFlush = false };
                _flushTimer = new Timer(_ => FlushNow(), null, 1000, 1000);
                _writer.WriteLine($"# VisualCues session, {DateTime.Now:yyyy-MM-dd HH:mm:ss}, mod {Core.Version}");
                _writer.WriteLine();
                return _writer;
            }
        }

        private static string Stamp => $"[{DateTime.Now:HH:mm:ss.fff}]";

        /// <summary>File plus console.</summary>
        public static void Headline(string text)
        {
            lock (Gate)
            {
                try { Core.Log?.Msg(text); } catch { }
                try { Writer.WriteLine($"{Stamp} {text}"); } catch { }
            }
        }

        /// <summary>File only (console too with <c>verbose = on</c>).</summary>
        public static void Line(string text)
        {
            lock (Gate)
            {
                try { Writer.WriteLine($"{Stamp} {text}"); } catch { }
                if (Settings.Verbose) { try { Core.Log?.Msg(text); } catch { } }
            }
        }

        /// <summary>Writes the buffer now (before a risky native step, so the log shows how far it got).</summary>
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
