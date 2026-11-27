using System;
using System.IO;
using System.Text;
using System.Threading;

namespace StayPutVR
{
    /// <summary>
    /// The session log, <c>UserData\StayPutVR\logs\shocks-yyyyMMdd-HHmmss.md</c>, one file per run.
    /// Every hit, bite and heal the mod saw and what it decided goes in here: fired, with the
    /// magnitude, or held back with the reason. A device that fires when you did not expect it, or
    /// stays quiet when you did, can only be explained if the refusals are written down as plainly
    /// as the shots, so nothing here depends on a verbose flag.
    ///
    /// Lines are buffered and written once a second by a timer thread; <see cref="FlushNow"/>
    /// writes at once (used before an unproven native step, so a crash log names the step).
    /// Never writes to Unity's log, which the game uploads.
    /// </summary>
    public static class ShockLog
    {
        private static StreamWriter _writer;
        private static bool _closed;
        private static Timer _flushTimer;
        private static readonly object Gate = new object();

        public static string CurrentFile { get; private set; } = "";

        private static StreamWriter Writer
        {
            get
            {
                if (_writer != null) return _writer;
                if (_closed) return StreamWriter.Null;
                try
                {
                    Directory.CreateDirectory(ModPaths.LogDir);
                    CurrentFile = Path.Combine(ModPaths.LogDir, $"shocks-{DateTime.Now:yyyyMMdd-HHmmss}.md");
                    _writer = new StreamWriter(CurrentFile, append: true, new UTF8Encoding(false)) { AutoFlush = false };
                    _flushTimer = new Timer(_ => FlushNow(), null, 1000, 1000);
                    _writer.WriteLine($"# StayPutVR {Core.Version} session, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                    _writer.WriteLine();
                }
                catch (Exception e)
                {
                    _closed = true;
                    try { Core.Logger?.Warning($"StayPutVR: cannot open the session log in {ModPaths.LogDir}: {e.Message}"); } catch { }
                    return StreamWriter.Null;
                }
                return _writer;
            }
        }

        private static string Stamp => $"[{DateTime.Now:HH:mm:ss.fff}]";

        /// <summary>File and the MelonLoader console.</summary>
        public static void Headline(string text)
        {
            lock (Gate)
            {
                try { Core.Logger?.Msg(text); } catch { }
                try { Writer.WriteLine($"- {Stamp} {text}"); } catch { }
            }
        }

        /// <summary>File only.</summary>
        public static void Line(string text)
        {
            lock (Gate)
            {
                try { Writer.WriteLine($"- {Stamp} {text}"); } catch { }
            }
        }

        public static void FlushNow()
        {
            lock (Gate)
            {
                try { _writer?.Flush(); } catch { }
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
                try
                {
                    _writer.WriteLine();
                    _writer.WriteLine($"_closed {DateTime.Now:HH:mm:ss}_");
                    _writer.Dispose();
                }
                catch { }
                _writer = null;
            }
        }
    }
}
