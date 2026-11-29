using System;
using System.Collections.Generic;
using System.IO;
using AtfGloveMath;

namespace CustomAvatars
{
    /// <summary>
    /// The FingerBoneMatrices space decisions, kept in UserData\CustomAvatars\glove-space.txt
    /// across scenes and runs, one line per hand config: `key = Reading, decided N times`. The
    /// key is the config's shape (bone count and parent list hash), so any hand config gets its
    /// own line and no one rig is assumed. Only decisions made from the scores are written, never
    /// a fallback. Deleting the file makes the mod decide afresh.
    /// </summary>
    public static class GloveSpaceMemory
    {
        private static Dictionary<string, (GloveMath.SpaceKind kind, int times)> _known;
        private static string PathName => Path.Combine(ModLog.OutputDir, "glove-space.txt");

        public static string Key(int count, int[] parent)
        {
            unchecked
            {
                var h = 2166136261u;
                for (var i = 0; i < count && parent != null && i < parent.Length; i++) { h ^= (uint)(parent[i] + 2); h *= 16777619u; }
                return $"{count} bones, parents {h:x8}";
            }
        }

        private static void Load()
        {
            if (_known != null) return;
            _known = new Dictionary<string, (GloveMath.SpaceKind, int)>();
            try
            {
                if (!File.Exists(PathName)) return;
                foreach (var line in File.ReadAllLines(PathName))
                {
                    var eq = line.IndexOf('=');
                    if (eq <= 0 || line.StartsWith("#")) continue;
                    var key = line.Substring(0, eq).Trim();
                    var rest = line.Substring(eq + 1).Trim();
                    var comma = rest.IndexOf(',');
                    var name = (comma > 0 ? rest.Substring(0, comma) : rest).Trim();
                    var times = 1;
                    if (comma > 0)
                    {
                        var digits = new string(Array.FindAll(rest.Substring(comma).ToCharArray(), char.IsDigit));
                        int.TryParse(digits, out times);
                    }
                    if (Enum.TryParse<GloveMath.SpaceKind>(name, out var kind) && kind != GloveMath.SpaceKind.Unknown && kind != GloveMath.SpaceKind.Failed)
                        _known[key] = (kind, Math.Max(1, times));
                }
            }
            catch (Exception e) { ModLog.Fail("reading glove-space.txt", e); }
        }

        public static bool TryGet(string key, out GloveMath.SpaceKind kind, out int times)
        {
            Load();
            if (_known.TryGetValue(key, out var v)) { kind = v.kind; times = v.times; return true; }
            kind = GloveMath.SpaceKind.Unknown; times = 0; return false;
        }

        /// <summary>The answer decided most often over every config, for a fallback; BoneToHand (every session so far) when none is known.</summary>
        public static GloveMath.SpaceKind MostCommon(out string why)
        {
            Load();
            var votes = new Dictionary<GloveMath.SpaceKind, int>();
            foreach (var v in _known.Values) { votes.TryGetValue(v.kind, out var n); votes[v.kind] = n + v.times; }
            var best = GloveMath.SpaceKind.Unknown; var bestN = 0;
            foreach (var kv in votes) if (kv.Value > bestN) { best = kv.Key; bestN = kv.Value; }
            if (best == GloveMath.SpaceKind.Unknown) { why = "no decision in glove-space.txt; BoneToHand, the answer of every session so far"; return GloveMath.SpaceKind.BoneToHand; }
            why = $"the answer decided most often in glove-space.txt ({bestN} times)";
            return best;
        }

        public static void Remember(string key, GloveMath.SpaceKind kind)
        {
            Load();
            _known.TryGetValue(key, out var v);
            _known[key] = (kind, v.kind == kind ? v.times + 1 : 1);
            try
            {
                var lines = new List<string> { "# CustomAvatars: how each hand config's FingerBoneMatrices are read, decided from the scores. Delete this file to decide afresh." };
                foreach (var kv in _known) lines.Add($"{kv.Key} = {kv.Value.kind}, decided {kv.Value.times} times");
                File.WriteAllLines(PathName, lines);
            }
            catch (Exception e) { ModLog.Fail("writing glove-space.txt", e); }
        }
    }
}
