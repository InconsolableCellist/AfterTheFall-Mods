using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using CustomAvatars.Avatars;
using NeutralAvatar;
using Newtonsoft.Json.Linq;

namespace CustomAvatars
{
    /// <summary>
    /// Which avatar file is worn and how far loading it has got. Reading the file, checking its
    /// hash and decoding its tables run on a worker thread; building Unity objects from it runs
    /// on the main thread in <see cref="AvatarAssets"/>, a few milliseconds per frame.
    /// </summary>
    public static class AvatarSource
    {
        public enum Stage { NotStarted, NoFile, Reading, Building, Ready, Failed }

        private const float SearchInterval = 10f;

        public static Stage State { get; private set; } = Stage.NotStarted;
        public static string StateText { get; private set; } = "not started";
        public static string FilePath { get; private set; }
        public static readonly List<string> Summary = new List<string>();

        private static AvatarAssets _assets;
        /// <summary>The built assets, or null until every texture, mesh and material is built.</summary>
        public static AvatarAssets Assets => State == Stage.Ready ? _assets : null;
        /// <summary>The sha256 of the worn file as lowercase hex, once it was read (for Net/NetSync's announce).</summary>
        public static string Sha256 { get; private set; }
        public static AvatarAssets Building => _assets;

        private static string _requested;
        private static string _lastSearchNote;
        private static float _nextSearch;
        private static Task<LoadResult> _task;
        private static int _generation;

        public static string AvatarsDir => Path.Combine(ModLog.OutputDir, "Avatars");

        private sealed class LoadResult
        {
            public int Generation;
            public string Path;
            public long Bytes;
            public int Version = -1;
            public AvatarFile File;
            public string Error;
            public double ReadMs, HashMs, DecodeMs;
            public string Sha256;
            public AvatarManifest Manifest;
            public string ManifestPath;
            public string ManifestError;
            public string ManifestNeutralSha;
            public int ManifestNeutralVersion = -1;
        }

        public static void Tick(float now)
        {
            var want = Settings.Current.Avatar;
            if (!string.Equals(want, _requested, StringComparison.OrdinalIgnoreCase))
            {
                if (_requested != null) Unload($"the avatar setting changed from `{_requested}` to `{want}`");
                _requested = want;
                State = Stage.NotStarted;
                _lastSearchNote = null;
            }

            switch (State)
            {
                case Stage.NotStarted:
                    Start();
                    break;
                case Stage.NoFile:
                    if (now >= _nextSearch) Start();
                    break;
                case Stage.Reading:
                    if (_task != null && _task.IsCompleted) Finish();
                    break;
                case Stage.Building:
                    try
                    {
                        if (_assets.Step(Settings.Current.BuildBudgetMs))
                        {
                            State = Stage.Ready;
                            StateText = $"ready: {_assets.Name}";
                            _assets.LogFinished();
                            Bodies.ClearFailures();
                            FirstPerson.ClearFailure();
                        }
                    }
                    catch (Exception e)
                    {
                        ModLog.Fail("building the avatar's textures, meshes and materials", e);
                        State = Stage.Failed;
                        StateText = $"FAILED while building: {e.GetType().Name}: {e.Message}";
                        ModLog.Headline($"{ModLog.Stamp} no avatar: building it failed ({e.GetType().Name}: {e.Message})");
                        try { _assets.Destroy(); } catch { }
                        _assets = null;
                    }
                    break;
            }
        }

        private static void Start()
        {
            _nextSearch = UnityEngine.Time.realtimeSinceStartup + SearchInterval;
            string path;
            string note;
            try
            {
                Directory.CreateDirectory(AvatarsDir);
                var files = Directory.GetFiles(AvatarsDir, "*" + Extension).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
                if (string.Equals(_requested, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    path = files.Length > 0 ? files[0] : null;
                    note = path == null
                        ? $"no avatar: `{AvatarsDir}` has no {Extension} file. Export one with the Unity menu item and copy it there (see the README)."
                        : $"avatar = auto: using `{System.IO.Path.GetFileName(path)}`, the first of {files.Length} {Extension} files by name";
                }
                else
                {
                    var wanted = System.IO.Path.Combine(AvatarsDir, _requested + Extension);
                    path = File.Exists(wanted) ? wanted : null;
                    note = path == null
                        ? $"no avatar: `{_requested}{Extension}` is not in `{AvatarsDir}`. Files there: {(files.Length == 0 ? "none" : string.Join(", ", files.Select(System.IO.Path.GetFileName)))}"
                        : $"avatar = {_requested}: using `{System.IO.Path.GetFileName(path)}`";
                }
            }
            catch (Exception e)
            {
                ModLog.Fail("looking for avatar files", e);
                State = Stage.NoFile;
                StateText = $"could not list `{AvatarsDir}`: {e.GetType().Name}";
                return;
            }

            if (path == null)
            {
                State = Stage.NoFile;
                StateText = note;
                if (note != _lastSearchNote) ModLog.Headline($"{ModLog.Stamp} {note}");
                _lastSearchNote = note;
                return;
            }

            ModLog.Section($"{ModLog.Stamp} loading avatar file `{System.IO.Path.GetFileName(path)}`");
            ModLog.Line($"- {note}");
            ModLog.Line($"- reading, hashing and decoding on a worker thread");
            FilePath = path;
            State = Stage.Reading;
            StateText = $"reading `{System.IO.Path.GetFileName(path)}`";
            var generation = ++_generation;
            _task = Task.Run(() => Load(path, generation));
        }

        public const string Extension = ".navatar";

        /// <summary>Worker thread. Touches no Unity object.</summary>
        private static LoadResult Load(string path, int generation)
        {
            var r = new LoadResult { Generation = generation, Path = path };
            try
            {
                var sw = Stopwatch.StartNew();
                var bytes = File.ReadAllBytes(path);
                r.ReadMs = sw.Elapsed.TotalMilliseconds;
                r.Bytes = bytes.Length;
                r.Version = AvatarReader.PeekVersion(bytes);

                sw.Restart();
                using (var sha = SHA256.Create()) r.Sha256 = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                r.HashMs = sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                if (!AvatarReader.TryRead(bytes, out var file, out var error)) r.Error = error;
                else r.File = file;
                r.DecodeMs = sw.Elapsed.TotalMilliseconds;
            }
            catch (Exception e) { r.Error = $"{e.GetType().Name}: {e.Message}"; }

            // The manifest that the exporter writes beside it, for the humanoid map and rig numbers.
            try
            {
                var basePath = path.Substring(0, path.Length - Extension.Length);
                r.ManifestPath = basePath + ".manifest.json";
                if (!File.Exists(r.ManifestPath)) r.ManifestError = "no manifest beside the file";
                else
                {
                    r.Manifest = AvatarManifest.Load(r.ManifestPath, out var merr);
                    r.ManifestError = merr;
                    var neutral = JObject.Parse(File.ReadAllText(r.ManifestPath))["neutral"];
                    if (neutral != null)
                    {
                        r.ManifestNeutralSha = (string)neutral["sha256"];
                        r.ManifestNeutralVersion = neutral["formatVersion"] != null ? (int)neutral["formatVersion"] : -1;
                    }
                }
            }
            catch (Exception e) { r.ManifestError = $"{e.GetType().Name}: {e.Message}"; }
            return r;
        }

        private static void Finish()
        {
            LoadResult r;
            try { r = _task.Result; }
            catch (Exception e) { r = new LoadResult { Generation = _generation, Error = $"{e.GetType().Name}: {e.Message}" }; }
            _task = null;
            if (r.Generation != _generation) return;   // a load for a setting that has changed since

            Sha256 = r.Error == null ? r.Sha256 : null;
            Summary.Clear();
            var name = System.IO.Path.GetFileName(r.Path);
            Summary.Add($"file `{name}`, {r.Bytes / 1048576.0:F1} MB, format version {(r.Version < 0 ? "unreadable" : r.Version.ToString())} (this mod reads {AvatarFile.Version})");
            Summary.Add($"read {r.ReadMs:F0} ms, sha256 {r.HashMs:F0} ms, decode {r.DecodeMs:F0} ms (worker thread)");
            foreach (var s in Summary) ModLog.Line("- " + s);

            if (r.Error != null)
            {
                State = Stage.Failed;
                var why = r.Version >= 0 && r.Version != AvatarFile.Version
                    ? $"format version {r.Version} does not match this mod's version {AvatarFile.Version}: {r.Error}"
                    : r.Error;
                StateText = $"FAILED to read `{name}`: {why}";
                Summary.Add(StateText);
                ModLog.Problem("reading the avatar file", $"no avatar: `{name}` could not be read: {why}");
                return;
            }

            var f = r.File;
            Summary.Add($"`{f.Name}` exported {f.ExportedAt} by {f.Exporter} in Unity {f.SourceUnity}");
            Summary.Add($"{f.Nodes.Count} nodes, {f.Humanoid.Count} humanoid bones, {f.Renderers.Count} renderers, {f.Meshes.Count} meshes " +
                        $"({f.Meshes.Sum(m => (long)m.VertexCount):N0} vertices, {f.Meshes.Sum(m => m.BlendShapes.Count)} blend shapes), " +
                        $"{f.Textures.Count} textures ({f.Textures.Sum(t => (long)t.Data.Length) / 1048576.0:F1} MB), {f.Materials.Count} materials");
            var root = f.Nodes[0].Scale;
            Summary.Add($"root node `{f.Nodes[0].Name}` scale ({root[0]:0.####}, {root[1]:0.####}, {root[2]:0.####})");
            if (r.Manifest == null) Summary.Add($"manifest: not used ({r.ManifestError}); the humanoid map comes from the file");
            else
            {
                Summary.Add($"manifest `{System.IO.Path.GetFileName(r.ManifestPath)}`: {r.Manifest.rig?.humanoidBones?.Count ?? 0} humanoid bones, headHeight {r.Manifest.rig?.headHeight:0.###}, rootScale {r.Manifest.rig?.rootScale:0.####}");
                if (r.ManifestNeutralSha == null) Summary.Add("manifest has no `neutral` entry (exported with the plain menu item?); the hash is not checked");
                else if (!string.Equals(r.ManifestNeutralSha, r.Sha256, StringComparison.OrdinalIgnoreCase))
                    Summary.Add($"WARNING: the manifest's sha256 for the neutral file is {r.ManifestNeutralSha}, the file's is {r.Sha256}: the two files come from different exports");
                else Summary.Add("sha256 matches the manifest");
            }
            for (var i = 2; i < Summary.Count; i++) ModLog.Line("- " + Summary[i]);

            _assets = new AvatarAssets(f, r.Manifest, System.IO.Path.GetFileNameWithoutExtension(r.Path));
            State = Stage.Building;
            StateText = $"building `{name}`";
            ModLog.Headline($"{ModLog.Stamp} avatar file `{name}` read ({r.Bytes / 1048576.0:F1} MB, version {r.Version}); building it over the next frames");
        }

        /// <summary>Removes every avatar and destroys the shared assets.</summary>
        public static void Unload(string why)
        {
            FirstPerson.Remove(why);
            Bodies.RemoveAll(why);
            if (_assets != null)
            {
                ModLog.Line($"- {ModLog.Stamp} avatar `{_assets.Name}` unloaded: {why}");
                try { _assets.Destroy(); } catch (Exception e) { ModLog.Fail("destroying the avatar's assets", e); }
            }
            _assets = null;
            _task = null;
            Sha256 = null;
            _generation++;
            Summary.Clear();
            MaterialBinder.ClearStatus();
            AvatarInstance.FirstBoneLines.Clear();
            State = Stage.NotStarted;
            StateText = $"unloaded: {why}";
            Bodies.ClearFailures();
        }

        /// <summary>Reloads the same file from disk, for a changed setting that affects the build.</summary>
        public static void Reload(string why)
        {
            Unload(why);
            _lastSearchNote = null;
        }
    }
}
