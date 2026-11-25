using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CustomAvatars.Avatars;
using NeutralAvatar;

namespace CustomAvatars
{
    /// <summary>
    /// The avatar files loaded for other bodies (<c>others</c>), besides the one you wear
    /// (<see cref="AvatarSource"/>). Each file is read and decoded on a worker thread and built on
    /// the main thread one at a time, within <c>build_budget_ms</c>, only while the worn avatar is
    /// not building. Its textures, meshes and materials are shared by every body that wears it.
    /// At most <c>others_max_files</c> distinct files are loaded, the worn one included; a file no
    /// body has worn for 30 s is unloaded. Each file's size, memory and build time are logged.
    /// </summary>
    public static class AvatarLibrary
    {
        private sealed class Entry
        {
            public string Name, Path;
            public Task<(AvatarFile file, AvatarManifest manifest, string error, long bytes, double ms)> Load;
            public AvatarAssets Assets;
            public bool Ready, Failed;
            public string Line = "";
            public float LastWanted;
            public readonly Stopwatch Wall = Stopwatch.StartNew();
        }

        private const int MaxFiles = 4;
        private static readonly Dictionary<string, Entry> Entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private static List<string> _files = new List<string>();
        private static float _filesAt = -100f;
        public static readonly List<string> Lines = new List<string>();

        /// <summary>The avatar files in the Avatars folder, by name, without the extension (re-listed every 10 s).</summary>
        public static List<string> Files()
        {
            var now = UnityEngine.Time.realtimeSinceStartup;
            if (now - _filesAt < 10f) return _files;
            _filesAt = now;
            try
            {
                _files = Directory.GetFiles(AvatarSource.AvatarsDir, "*" + AvatarSource.Extension)
                                  .Select(System.IO.Path.GetFileNameWithoutExtension).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch { _files = new List<string>(); }
            return _files;
        }

        /// <summary>The worn avatar's file name, or null.</summary>
        public static string WornName => AvatarSource.FilePath != null ? System.IO.Path.GetFileNameWithoutExtension(AvatarSource.FilePath) : null;

        /// <summary>
        /// The built assets for a file, or null while it loads (asking starts the load), when the
        /// file does not exist, or when the cap on distinct files is reached.
        /// </summary>
        public static AvatarAssets Get(string name, out string why)
        {
            why = "";
            if (string.IsNullOrEmpty(name)) { why = "no file name"; return null; }
            if (string.Equals(name, WornName, StringComparison.OrdinalIgnoreCase))
            {
                why = AvatarSource.Assets == null ? "the worn avatar is still loading" : "";
                return AvatarSource.Assets;
            }
            var now = UnityEngine.Time.realtimeSinceStartup;
            if (Entries.TryGetValue(name, out var e))
            {
                e.LastWanted = now;
                if (e.Failed) why = $"`{name}` failed: {e.Line}";
                else if (!e.Ready) why = $"`{name}` is loading";
                return e.Ready ? e.Assets : null;
            }
            // Other players' files: at most MaxFiles besides your own (a party has at most three others).
            if (Entries.Count >= MaxFiles) { why = $"{MaxFiles} other players' avatar files are loaded already"; return null; }
            var path = System.IO.Path.Combine(AvatarSource.AvatarsDir, name + AvatarSource.Extension);
            if (!File.Exists(path)) { why = $"`{name}{AvatarSource.Extension}` is not in the Avatars folder"; return null; }
            e = new Entry { Name = name, Path = path, LastWanted = now };
            e.Load = Task.Run(() => Read(path));
            Entries[name] = e;
            ModLog.Line($"- {ModLog.Stamp} other players: loading `{name}` ({Entries.Count} files besides yours)");
            why = $"`{name}` is loading";
            return null;
        }

        /// <summary>Worker thread: read, decode and read the manifest. Touches no Unity object.</summary>
        private static (AvatarFile, AvatarManifest, string, long, double) Read(string path)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var bytes = File.ReadAllBytes(path);
                if (!AvatarReader.TryRead(bytes, out var file, out var error)) return (null, null, error, bytes.Length, sw.Elapsed.TotalMilliseconds);
                AvatarManifest manifest = null;
                var manifestPath = path.Substring(0, path.Length - AvatarSource.Extension.Length) + ".manifest.json";
                if (File.Exists(manifestPath)) manifest = AvatarManifest.Load(manifestPath, out _);
                return (file, manifest, null, bytes.Length, sw.Elapsed.TotalMilliseconds);
            }
            catch (Exception e) { return (null, null, $"{e.GetType().Name}: {e.Message}", 0, sw.Elapsed.TotalMilliseconds); }
        }

        /// <summary>Per frame from OnUpdate: finishes loads and builds one file, only while the worn avatar is not building.</summary>
        public static void Tick(float now)
        {
            if (Entries.Count == 0) return;
            var busy = AvatarSource.State == AvatarSource.Stage.Building;
            Entry building = null;
            foreach (var e in Entries.Values)
            {
                if (e.Failed || e.Ready) continue;
                if (e.Assets == null && e.Load != null && e.Load.IsCompleted)
                {
                    try
                    {
                        var r = e.Load.Result;
                        if (r.file == null) { Fail(e, $"could not be read: {r.error}"); continue; }
                        e.Assets = new AvatarAssets(r.file, r.manifest, e.Name) { Primary = false };
                        e.Line = $"{r.bytes / 1048576.0:F1} MB file, read and decoded in {r.ms:F0} ms on a worker thread";
                    }
                    catch (Exception ex) { Fail(e, $"{ex.GetType().Name}: {ex.Message}"); continue; }
                }
                if (e.Assets != null && building == null) building = e;
            }
            if (building != null && !busy)
            {
                try
                {
                    if (building.Assets.Step(Settings.Current.BuildBudgetMs))
                    {
                        building.Ready = true;
                        var a = building.Assets;
                        building.Line = $"`{building.Name}`: {building.Line}; {a.TextureBytes / 1048576.0:F1} MB of textures, {a.Vertices:N0} vertices; " +
                                        $"built in {a.MainThreadMs:F0} ms of main-thread time, longest frame {a.LongestFrameMs:F1} ms, {building.Wall.Elapsed.TotalSeconds:F1} s wall time";
                        ModLog.Headline($"{ModLog.Stamp} others: {building.Line}");
                        Lines.Add(building.Line);
                        if (Lines.Count > 16) Lines.RemoveAt(0);
                        Bodies.ClearFailures();
                    }
                }
                catch (Exception ex) { ModLog.Fail($"building `{building.Name}` for others", ex); Fail(building, $"building threw {ex.GetType().Name}: {ex.Message}"); }
            }

            // Files nobody has worn for 30 s go.
            foreach (var name in Entries.Keys.ToList())
            {
                var e = Entries[name];
                if (now - e.LastWanted < 30f || !e.Ready && !e.Failed) continue;
                Unload(name, "no other body has worn it for 30 s");
            }
        }

        private static void Fail(Entry e, string why)
        {
            e.Failed = true;
            e.Line = why;
            ModLog.Problem($"others: `{e.Name}`", $"others: `{e.Name}` {why}");
        }

        public static void Unload(string name, string why)
        {
            if (!Entries.TryGetValue(name, out var e)) return;
            Bodies.RemoveWearing(e.Assets, why);
            try { e.Assets?.Destroy(); } catch { }
            Entries.Remove(name);
            ModLog.Line($"- {ModLog.Stamp} others: `{name}` unloaded ({why})");
        }

        public static void UnloadAll(string why)
        {
            foreach (var name in Entries.Keys.ToList()) Unload(name, why);
        }

        public static string Describe()
        {
            var parts = new List<string>();
            foreach (var e in Entries.Values) parts.Add($"`{e.Name}` {(e.Ready ? "ready" : e.Failed ? "FAILED" : "loading")}");
            return parts.Count == 0 ? "no extra files loaded" : string.Join(", ", parts);
        }
    }
}
