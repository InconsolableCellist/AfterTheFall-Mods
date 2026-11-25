using System;
using System.Collections.Generic;
using CustomAvatars.Face;

namespace CustomAvatars.Net
{
    /// <summary>
    /// Face values on the wire, one byte each. Pure, so src/NetTest runs it.
    ///
    /// The table of names is fixed by the protocol version: the Unified Expressions shapes in
    /// their canonical order (Face/UEShapes.cs), then the eye parameters, then the combined
    /// parameters (Face/FaceParams.cs), sorted. A packet carries (index, value) pairs. Gaze and
    /// the combined parameters run from -1 to 1 and are sent signed, 0 exactly at 127 (error at most 1/254);
    /// everything else runs from 0 to 1 (error at most 1/510).
    /// </summary>
    public static class FaceCodec
    {
        public static readonly string[] Table = BuildTable();
        private static readonly Dictionary<string, int> IndexOf = BuildIndex();
        private static readonly HashSet<string> Signed = BuildSigned();

        private static string[] BuildTable()
        {
            var list = new List<string>(UEShapes.Canonical);
            foreach (var e in FaceParams.EyeParameters) if (!list.Contains(e)) list.Add(e);
            var combined = new List<string>();
            foreach (var c in FaceParams.Combined.Values) if (!combined.Contains(c.Parameter) && !list.Contains(c.Parameter)) combined.Add(c.Parameter);
            combined.Sort(StringComparer.Ordinal);
            list.AddRange(combined);
            if (list.Count > 256) throw new InvalidOperationException("the face table needs more than 256 entries");
            return list.ToArray();
        }

        private static Dictionary<string, int> BuildIndex()
        {
            var d = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < Table.Length; i++) d[Table[i]] = i;
            return d;
        }

        private static HashSet<string> BuildSigned()
        {
            var s = new HashSet<string>(StringComparer.Ordinal) { "EyeLeftX", "EyeRightX", "EyeY" };
            foreach (var c in FaceParams.Combined.Values) s.Add(c.Parameter);
            return s;
        }

        /// <summary>The OSC address each table entry is stored under on the receiving side, as VRCFaceTracking would send it.</summary>
        public static readonly string[] Address = Array.ConvertAll(Table, n => "/avatar/parameters/v2/" + n);

        /// <summary>
        /// The sender's values: every parameter in <paramref name="read"/> that the face state
        /// holds (read as FaceDriver reads it) and the face table knows.
        /// </summary>
        public static List<KeyValuePair<string, float>> Collect(FaceState state, IEnumerable<string> read)
        {
            var list = new List<KeyValuePair<string, float>>();
            if (state == null || read == null) return list;
            foreach (var name in read)
                if (Index(name) >= 0 && FaceParams.TryRaw(state, name, out var v)) list.Add(new KeyValuePair<string, float>(name, v));
            list.Sort((a, b) => Index(a.Key).CompareTo(Index(b.Key)));
            return list;
        }

        public static int Index(string name) => name != null && IndexOf.TryGetValue(name, out var i) ? i : -1;
        public static bool IsSigned(int index) => index >= 0 && index < Table.Length && Signed.Contains(Table[index]);

        public static byte Quantise(int index, float v)
        {
            if (float.IsNaN(v)) v = 0f;
            if (IsSigned(index)) { v = Math.Max(-1f, Math.Min(1f, v)); return (byte)(127 + (int)Math.Round(v * 127f)); }
            v = Math.Max(0f, Math.Min(1f, v));
            return (byte)Math.Round(v * 255f);
        }

        public static float Dequantise(int index, byte q) => IsSigned(index) ? Math.Max(-1f, (q - 127) / 127f) : q / 255f;

        /// <summary>
        /// The sending side. Each call gets the current values of the names the wearer's avatar
        /// reads and returns a packet, or null when nothing changed. A value goes out when it moved
        /// at least <see cref="Threshold"/> steps since it was last sent; every
        /// <see cref="FullEvery"/> seconds (and on <see cref="RequestFull"/>) every value goes.
        /// </summary>
        public sealed class Encoder
        {
            public int Threshold = 2;
            public float FullEvery = 1f;
            private readonly Dictionary<int, byte> _sent = new Dictionary<int, byte>();
            private float _lastFull = -100f;
            private ushort _seq;
            private bool _fullWanted = true;

            public void RequestFull() => _fullWanted = true;

            public NetProtocol.Face Next(IEnumerable<KeyValuePair<string, float>> values, float now)
            {
                var full = _fullWanted || now - _lastFull >= FullEvery;
                var f = new NetProtocol.Face { Full = full };
                foreach (var kv in values)
                {
                    var i = Index(kv.Key);
                    if (i < 0) continue;
                    var q = Quantise(i, kv.Value);
                    if (!full && _sent.TryGetValue(i, out var old) && Math.Abs(q - old) < Threshold) continue;
                    if (f.Values.Count >= 90) break;
                    f.Values.Add(((byte)i, q));
                }
                if (f.Values.Count == 0 && !full) return null;
                foreach (var (i, q) in f.Values) _sent[i] = q;
                if (full) { _lastFull = now; _fullWanted = false; }
                f.Seq = ++_seq;
                return f;
            }
        }

        /// <summary>
        /// The receiving side: writes a packet's values into a FaceState, which the FaceDriver
        /// reads exactly as it reads the local VRCFaceTracking stream. A packet older than the
        /// last one applied (sequence numbers wrap) is dropped.
        /// </summary>
        public sealed class Decoder
        {
            private bool _have;
            private ushort _last;
            public int Applied, Stale;

            public bool Apply(NetProtocol.Face f, FaceState state)
            {
                if (_have && (short)(f.Seq - _last) <= 0) { Stale++; return false; }
                _have = true;
                _last = f.Seq;
                foreach (var (i, q) in f.Values) state.Set(Address[i], Dequantise(i, q));
                Applied++;
                return true;
            }
        }
    }
}
