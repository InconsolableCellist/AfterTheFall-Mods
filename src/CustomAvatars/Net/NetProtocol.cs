using System;
using System.Collections.Generic;
using System.Text;

namespace CustomAvatars.Net
{
    /// <summary>
    /// The wire format of the mod's packets. Pure: no Unity or game type, so src/NetTest runs it.
    ///
    /// Every packet: two magic bytes (0xA7 0xF1), the protocol version, the message type, then
    /// the body. Every field is bounds-checked on decode; a packet that is short, long, of
    /// another version or of an unknown type decodes to null and is dropped. Nothing in a packet
    /// is trusted: names are length-capped and filtered to printable characters, counts are
    /// capped, indices are range-checked against the face table.
    /// </summary>
    public static class NetProtocol
    {
        public const byte Magic0 = 0xA7, Magic1 = 0xF1;
        public const byte Version = 1;
        /// <summary>The hard cap on one packet, before base64. Larger packets are never sent and never accepted.</summary>
        public const int MaxPacket = 200;
        public const int MaxName = 64;
        public const int MaxModVersion = 16;
        public const int MaxEchoes = 8;
        /// <summary>The most data one extension packet carries.</summary>
        public const int MaxExtensionData = 64;

        /// <summary>
        /// Extension (0.9.1) is a packet for another mod: a channel byte, the nonce of the one player
        /// it is for (0: everyone) and up to <see cref="MaxExtensionData"/> bytes. 0.9.0 and older
        /// do not know the type and drop it in Peek (the drop is logged for the first 40 drops of a
        /// run, then only counted). Its value is 24 rather than 7 so that no single flipped bit turns
        /// another type's header into it (7 is one bit from 3, 5 and 6; 24 is at least three bits
        /// from every other type).
        /// </summary>
        public enum Type : byte { Hello = 1, Announce = 2, AnnounceAck = 3, Face = 4, Goodbye = 5, Echo = 6, Extension = 24 }

        public sealed class Hello
        {
            public uint Nonce;
            public string ModVersion = "";
            /// <summary>The nonces of the peers this sender has heard from; a peer that finds its own nonce here knows the sender heard it.</summary>
            public readonly List<uint> Heard = new List<uint>();
        }

        public sealed class Announce
        {
            public ushort Seq;
            public string Name = "";
            public byte[] Sha256 = new byte[32];
            /// <summary>
            /// The manifest's rig.headHeight and rig.suggestedScale (0 when the file has no
            /// manifest). The receiver compares them with its own copy of the manifest: a
            /// difference means the two players have different manifests for the same file.
            /// </summary>
            public float HeadHeight, SuggestedScale;
            /// <summary>No avatar worn (a goodbye for the avatar only).</summary>
            public bool None;
        }

        public sealed class AnnounceAck
        {
            public uint ToNonce;
            public ushort Seq;
        }

        public sealed class Face
        {
            public ushort Seq;
            public bool Full;
            public readonly List<(byte index, byte value)> Values = new List<(byte, byte)>();
        }

        public sealed class Goodbye { public byte Reason; }

        public sealed class Echo { public uint Nonce; public uint SentMs; }

        public sealed class Extension
        {
            public byte Channel;
            /// <summary>The handshake nonce of the player the packet is for; 0 for everyone.</summary>
            public uint ToNonce;
            public byte[] Data = Array.Empty<byte>();
        }

        // ------------------------------------------------------------------ encode

        private static List<byte> Start(Type t) => new List<byte>(48) { Magic0, Magic1, Version, (byte)t };

        private static void U16(List<byte> b, int v) { b.Add((byte)v); b.Add((byte)(v >> 8)); }
        private static void U32(List<byte> b, uint v) { b.Add((byte)v); b.Add((byte)(v >> 8)); b.Add((byte)(v >> 16)); b.Add((byte)(v >> 24)); }
        private static void F32(List<byte> b, float f) => U32(b, BitConverter.ToUInt32(BitConverter.GetBytes(f), 0));
        private static void Str(List<byte> b, string s, int max)
        {
            var bytes = Encoding.UTF8.GetBytes(Clean(s ?? "", max));
            if (bytes.Length > max) Array.Resize(ref bytes, max);
            b.Add((byte)bytes.Length);
            b.AddRange(bytes);
        }

        /// <summary>Printable ASCII and common letters only, at most <paramref name="max"/> characters.</summary>
        public static string Clean(string s, int max)
        {
            var sb = new StringBuilder();
            foreach (var c in s)
            {
                if (sb.Length >= max) break;
                if (c >= 0x20 && c != 0x7F && c != '`' && !char.IsControl(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static byte[] Done(List<byte> b) => b.Count <= MaxPacket ? b.ToArray() : null;

        public static byte[] Encode(Hello h)
        {
            var b = Start(Type.Hello);
            U32(b, h.Nonce);
            Str(b, h.ModVersion, MaxModVersion);
            var n = Math.Min(h.Heard.Count, MaxEchoes);
            b.Add((byte)n);
            for (var i = 0; i < n; i++) U32(b, h.Heard[i]);
            return Done(b);
        }

        public static byte[] Encode(Announce a)
        {
            var b = Start(Type.Announce);
            U16(b, a.Seq);
            b.Add((byte)(a.None ? 1 : 0));
            Str(b, a.Name, MaxName);
            var sha = a.Sha256 ?? new byte[32];
            for (var i = 0; i < 32; i++) b.Add(i < sha.Length ? sha[i] : (byte)0);
            F32(b, a.HeadHeight);
            F32(b, a.SuggestedScale);
            return Done(b);
        }

        public static byte[] Encode(AnnounceAck a)
        {
            var b = Start(Type.AnnounceAck);
            U32(b, a.ToNonce);
            U16(b, a.Seq);
            return Done(b);
        }

        public static byte[] Encode(Face f)
        {
            var b = Start(Type.Face);
            U16(b, f.Seq);
            b.Add((byte)(f.Full ? 1 : 0));
            var n = Math.Min(f.Values.Count, 90);
            b.Add((byte)n);
            for (var i = 0; i < n; i++) { b.Add(f.Values[i].index); b.Add(f.Values[i].value); }
            return Done(b);
        }

        public static byte[] Encode(Goodbye g) { var b = Start(Type.Goodbye); b.Add(g.Reason); return Done(b); }

        public static byte[] Encode(Echo e) { var b = Start(Type.Echo); U32(b, e.Nonce); U32(b, e.SentMs); return Done(b); }

        /// <summary>Null when the data is longer than <see cref="MaxExtensionData"/>.</summary>
        public static byte[] Encode(Extension x)
        {
            var data = x.Data ?? Array.Empty<byte>();
            if (data.Length > MaxExtensionData) return null;
            var b = Start(Type.Extension);
            b.Add(x.Channel);
            U32(b, x.ToNonce);
            b.Add((byte)data.Length);
            b.AddRange(data);
            return Done(b);
        }

        // ------------------------------------------------------------------ decode

        private sealed class Reader
        {
            private readonly byte[] _b;
            private int _p;
            public bool Bad;
            public Reader(byte[] b, int start) { _b = b; _p = start; }
            public bool AtEnd => _p == _b.Length;
            public byte U8() { if (_p + 1 > _b.Length) { Bad = true; return 0; } return _b[_p++]; }
            public ushort U16() { if (_p + 2 > _b.Length) { Bad = true; return 0; } var v = (ushort)(_b[_p] | _b[_p + 1] << 8); _p += 2; return v; }
            public uint U32() { if (_p + 4 > _b.Length) { Bad = true; return 0; } var v = (uint)(_b[_p] | _b[_p + 1] << 8 | _b[_p + 2] << 16 | _b[_p + 3] << 24); _p += 4; return v; }
            public float F32() { var u = U32(); return BitConverter.ToSingle(BitConverter.GetBytes(u), 0); }
            public string Str(int max)
            {
                var n = U8();
                if (Bad || n > max || _p + n > _b.Length) { Bad = true; return ""; }
                string s;
                try { s = new UTF8Encoding(false, true).GetString(_b, _p, n); } catch { Bad = true; return ""; }
                _p += n;
                return Clean(s, max);
            }
            public byte[] Bytes(int n) { if (_p + n > _b.Length) { Bad = true; return new byte[n]; } var r = new byte[n]; Array.Copy(_b, _p, r, 0, n); _p += n; return r; }
        }

        /// <summary>The message type of a well-formed header, or 0 for anything else (wrong magic, version or a short packet).</summary>
        public static Type Peek(byte[] p)
        {
            if (p == null || p.Length < 4 || p.Length > MaxPacket || p[0] != Magic0 || p[1] != Magic1 || p[2] != Version) return 0;
            return Enum.IsDefined(typeof(Type), p[3]) ? (Type)p[3] : 0;
        }

        /// <summary>
        /// Decodes one packet. Returns the message object (Hello, Announce, AnnounceAck, Face,
        /// Goodbye, Echo or Extension), or null with a reason for anything malformed. A packet must be used
        /// to its last byte; trailing bytes are an error.
        /// </summary>
        public static object Decode(byte[] p, int faceTableSize, out string why)
        {
            why = "";
            var t = Peek(p);
            if (t == 0) { why = p == null ? "null" : p.Length > MaxPacket ? $"too long ({p.Length} bytes)" : "not a packet of this protocol version"; return null; }
            var r = new Reader(p, 4);
            object m;
            switch (t)
            {
                case Type.Hello:
                {
                    var h = new Hello { Nonce = r.U32(), ModVersion = r.Str(MaxModVersion) };
                    var n = r.U8();
                    if (n > MaxEchoes) { why = $"{n} heard nonces"; return null; }
                    for (var i = 0; i < n && !r.Bad; i++) h.Heard.Add(r.U32());
                    if (h.Nonce == 0) r.Bad = true;
                    m = h;
                    break;
                }
                case Type.Announce:
                {
                    var a = new Announce { Seq = r.U16() };
                    var flags = r.U8();
                    if (flags > 1) r.Bad = true;
                    a.None = flags == 1;
                    a.Name = r.Str(MaxName);
                    a.Sha256 = r.Bytes(32);
                    a.HeadHeight = r.F32();
                    a.SuggestedScale = r.F32();
                    if (!InRange(a.HeadHeight, 0.05f, 50f) || !InRange(a.SuggestedScale, 1e-4f, 1e4f)) r.Bad = true;
                    m = a;
                    break;
                }
                case Type.AnnounceAck: m = new AnnounceAck { ToNonce = r.U32(), Seq = r.U16() }; break;
                case Type.Face:
                {
                    var f = new Face { Seq = r.U16() };
                    var flags = r.U8();
                    if (flags > 1) r.Bad = true;
                    f.Full = flags == 1;
                    var n = r.U8();
                    if (n > 90) r.Bad = true;
                    for (var i = 0; i < n && !r.Bad; i++)
                    {
                        var idx = r.U8();
                        var v = r.U8();
                        if (idx >= faceTableSize) r.Bad = true;
                        f.Values.Add((idx, v));
                    }
                    m = f;
                    break;
                }
                case Type.Goodbye: m = new Goodbye { Reason = r.U8() }; break;
                case Type.Echo: m = new Echo { Nonce = r.U32(), SentMs = r.U32() }; break;
                case Type.Extension:
                {
                    var x = new Extension { Channel = r.U8(), ToNonce = r.U32() };
                    var n = r.U8();
                    if (n > MaxExtensionData) { why = $"an extension with {n} bytes of data"; return null; }
                    x.Data = r.Bytes(n);
                    m = x;
                    break;
                }
                default: why = "unknown type"; return null;
            }
            if (r.Bad) { why = $"{t}: a field is out of range or the packet is short"; return null; }
            if (!r.AtEnd) { why = $"{t}: {p.Length} bytes, trailing bytes after the last field"; return null; }
            return m;
        }

        /// <summary>0 (unknown) or a finite value strictly between the bounds.</summary>
        private static bool InRange(float v, float lo, float hi) => v == 0f || (v > lo && v < hi);

        /// <summary>A short, stable, non-reversible tag for logs: the first 4 bytes of a hash as hex.</summary>
        public static string Tag(string s)
        {
            if (string.IsNullOrEmpty(s)) return "-";
            using var sha = System.Security.Cryptography.SHA256.Create();
            return "#" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s)), 0, 4).Replace("-", "").ToLowerInvariant();
        }

        public static string Hex(byte[] b, int n = 32)
        {
            if (b == null) return "-";
            return BitConverter.ToString(b, 0, Math.Min(n, b.Length)).Replace("-", "").ToLowerInvariant();
        }
    }
}
