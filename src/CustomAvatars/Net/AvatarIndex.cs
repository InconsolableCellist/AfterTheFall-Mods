using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace CustomAvatars.Net
{
    /// <summary>
    /// The Avatars folder by sha256: which local file a peer's announced hash names. The folder is
    /// listed every 10 s on the main thread (names, sizes, write times only); when that listing
    /// changes, the files whose size or time changed are hashed again on a worker thread. A file's
    /// avatar is then loaded through AvatarLibrary by its name, like any `others` file.
    /// </summary>
    public static class AvatarIndex
    {
        private sealed class Known { public long Length; public DateTime Written; public string Hex; }

        private static readonly Dictionary<string, Known> ByPath = new Dictionary<string, Known>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, string> _byHash = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static Task<(Dictionary<string, Known> files, string error, double ms)> _task;
        private static string _listing = "";
        private static float _next;
        public static string Line { get; private set; } = "not indexed yet";
        public static int Count => _byHash.Count;

        /// <summary>The file name (no extension) whose sha256 is <paramref name="sha"/>, or null.</summary>
        public static string FileFor(byte[] sha)
        {
            if (sha == null || sha.Length != 32) return null;
            return _byHash.TryGetValue(NetProtocol.Hex(sha), out var name) ? name : null;
        }

        /// <summary>From NetSync.Tick on the main thread.</summary>
        public static void Tick(float now)
        {
            if (_task != null)
            {
                if (!_task.IsCompleted) return;
                var (files, error, ms) = _task.Result;
                _task = null;
                if (error != null) { Line = $"indexing failed: {error}"; ModLog.Line($"- {ModLog.Stamp} Net sync: avatar index failed: {error}"); return; }
                ByPath.Clear();
                foreach (var kv in files) ByPath[kv.Key] = kv.Value;
                var byHash = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in ByPath) byHash[kv.Value.Hex] = Path.GetFileNameWithoutExtension(kv.Key);
                _byHash = byHash;
                Line = $"{byHash.Count} files indexed by sha256 ({ms:0} ms)";
                ModLog.Line($"- {ModLog.Stamp} Net sync: avatar index: {Line}: {string.Join(", ", byHash.Select(kv => $"`{kv.Value}` {kv.Key.Substring(0, 8)}.."))}");
                return;
            }
            if (now < _next) return;
            _next = now + 10f;
            string[] paths;
            try { paths = Directory.GetFiles(AvatarSource.AvatarsDir, "*" + AvatarSource.Extension); }
            catch (Exception e) { Line = $"cannot list the Avatars folder: {e.GetType().Name}"; return; }
            var entries = new List<(string path, long len, DateTime t)>();
            foreach (var p in paths)
            {
                try { var fi = new FileInfo(p); entries.Add((p, fi.Length, fi.LastWriteTimeUtc)); } catch { }
            }
            var listing = string.Join("|", entries.OrderBy(e => e.path, StringComparer.OrdinalIgnoreCase).Select(e => $"{e.path}/{e.len}/{e.t.Ticks}"));
            if (listing == _listing) return;
            _listing = listing;
            var old = new Dictionary<string, Known>(ByPath, StringComparer.OrdinalIgnoreCase);
            _task = Task.Run(() => Hash(entries, old));
        }

        /// <summary>Worker thread: hashes new and changed files. Touches no Unity object.</summary>
        private static (Dictionary<string, Known>, string, double) Hash(List<(string path, long len, DateTime t)> entries, Dictionary<string, Known> old)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var result = new Dictionary<string, Known>(StringComparer.OrdinalIgnoreCase);
                using var sha = SHA256.Create();
                foreach (var (path, len, t) in entries)
                {
                    if (old.TryGetValue(path, out var k) && k.Length == len && k.Written == t) { result[path] = k; continue; }
                    try
                    {
                        using var fs = File.OpenRead(path);
                        result[path] = new Known { Length = len, Written = t, Hex = NetProtocol.Hex(sha.ComputeHash(fs)) };
                    }
                    catch { }
                }
                return (result, null, sw.Elapsed.TotalMilliseconds);
            }
            catch (Exception e) { return (null, $"{e.GetType().Name}: {e.Message}", sw.Elapsed.TotalMilliseconds); }
        }
    }
}
