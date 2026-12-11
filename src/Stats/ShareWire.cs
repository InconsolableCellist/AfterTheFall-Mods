using System;

namespace Stats
{
    /// <summary>
    /// The one packet Stats sends (share = on): your own end-screen counters, so the other players'
    /// Stats can show your row live instead of "-" until the end screen. Pure code (no game, Unity
    /// or MelonLoader types), so src/StatsTest checks it without the game.
    ///
    /// It travels on CustomAvatars' extension channel <see cref="Channel"/> (StayPutVR has 1,
    /// VisualCues 2), whose data is at most 64 bytes. Layout, little-endian:
    ///
    ///   0     'S' (0x53), the message type
    ///   1     format version, <see cref="FormatVersion"/>
    ///   2     flags: bit 0 = the sender's session has ended (these are its final numbers);
    ///         other bits are 0 and ignored
    ///   3     sequence, +1 per packet (wraps), so a late packet cannot replace a newer one
    ///   4-7   the sender's entity id (uint32), the id the game's enemy death events name the
    ///         killer by; the receiver matches it to a table row the way the kill counts are
    ///   8-    kills, damage, headshots, revives, harvest, frozen, downs: unsigned LEB128 varints,
    ///         each at most 5 bytes and at most int.MaxValue
    ///   then  accuracy, one byte: 0 to 100 percent, or 255 when the sender has fired no shot
    ///
    /// 16 bytes at the least, 44 at the most, about 20 in a mission. Bytes after the accuracy are
    /// ignored, so fields can be appended later under the same version; a change to these fields
    /// gets a new version, which older copies ignore. Anything else that does not parse is
    /// dropped with a reason.
    /// </summary>
    public static class ShareWire
    {
        public const byte Channel = 3;
        public const byte Kind = (byte)'S';
        public const byte FormatVersion = 1;
        public const int MaxData = 64;
        public const int MinLength = 8 + 7 + 1;
        public const byte NoAccuracy = 255;
        private const int FlagEnded = 1;

        /// <summary>One player's numbers as sent. A value below 0 means unknown (only accuracy can be).</summary>
        public struct Payload
        {
            public bool Ended;
            public byte Seq;
            public uint EntityId;
            public int Kills, Damage, Headshots, Revives, Harvest, Frozen, Downs;
            /// <summary>0 to 100, or -1 for no shots yet.</summary>
            public int Accuracy;
        }

        public enum Result { Ok, NotStats, UnknownVersion, Malformed }

        public static byte[] Encode(in Payload p)
        {
            var b = new byte[MaxData];
            var n = 0;
            b[n++] = Kind;
            b[n++] = FormatVersion;
            b[n++] = (byte)(p.Ended ? FlagEnded : 0);
            b[n++] = p.Seq;
            b[n++] = (byte)p.EntityId;
            b[n++] = (byte)(p.EntityId >> 8);
            b[n++] = (byte)(p.EntityId >> 16);
            b[n++] = (byte)(p.EntityId >> 24);
            Var(b, ref n, p.Kills);
            Var(b, ref n, p.Damage);
            Var(b, ref n, p.Headshots);
            Var(b, ref n, p.Revives);
            Var(b, ref n, p.Harvest);
            Var(b, ref n, p.Frozen);
            Var(b, ref n, p.Downs);
            b[n++] = p.Accuracy >= 0 && p.Accuracy <= 100 ? (byte)p.Accuracy : NoAccuracy;
            var r = new byte[n];
            Array.Copy(b, r, n);
            return r;
        }

        /// <summary>A negative value goes out as 0 (only accuracy has an "unknown").</summary>
        private static void Var(byte[] b, ref int n, int value)
        {
            var v = (uint)Math.Max(0, value);
            while (v >= 0x80) { b[n++] = (byte)(v | 0x80); v >>= 7; }
            b[n++] = (byte)v;
        }

        /// <summary>Parses a packet from the extension channel. <paramref name="why"/> says what was wrong.</summary>
        public static Result Decode(byte[] data, out Payload p, out string why)
        {
            p = default;
            why = "";
            if (data == null || data.Length == 0) { why = "empty"; return Result.Malformed; }
            if (data[0] != Kind) { why = $"type 0x{data[0]:X2}, not 'S'"; return Result.NotStats; }
            if (data.Length < 2) { why = "1 byte"; return Result.Malformed; }
            if (data[1] != FormatVersion) { why = $"format version {data[1]} (this copy reads {FormatVersion})"; return Result.UnknownVersion; }
            if (data.Length > MaxData) { why = $"{data.Length} bytes, over {MaxData}"; return Result.Malformed; }
            if (data.Length < MinLength) { why = $"{data.Length} bytes, under {MinLength}"; return Result.Malformed; }
            p.Ended = (data[2] & FlagEnded) != 0;
            p.Seq = data[3];
            p.EntityId = data[4] | ((uint)data[5] << 8) | ((uint)data[6] << 16) | ((uint)data[7] << 24);
            if (p.EntityId == 0) { why = "entity id 0"; return Result.Malformed; }
            var n = 8;
            if (!Read(data, ref n, out p.Kills) || !Read(data, ref n, out p.Damage) || !Read(data, ref n, out p.Headshots)
                || !Read(data, ref n, out p.Revives) || !Read(data, ref n, out p.Harvest) || !Read(data, ref n, out p.Frozen)
                || !Read(data, ref n, out p.Downs))
            { why = $"a bad or cut-off number at byte {n}"; return Result.Malformed; }
            if (n >= data.Length) { why = "no accuracy byte"; return Result.Malformed; }
            var acc = data[n];
            if (acc > 100 && acc != NoAccuracy) { why = $"accuracy {acc}"; return Result.Malformed; }
            p.Accuracy = acc == NoAccuracy ? -1 : acc;
            return Result.Ok;
        }

        /// <summary>An unsigned LEB128 varint of at most 5 bytes whose value fits an int.</summary>
        private static bool Read(byte[] d, ref int n, out int value)
        {
            value = 0;
            uint v = 0;
            for (var i = 0; i < 5; i++)
            {
                if (n >= d.Length) return false;
                var b = d[n++];
                if (i == 4 && b > 0x07) return false; // past int.MaxValue, or a 6th byte
                v |= (uint)(b & 0x7F) << (7 * i);
                if ((b & 0x80) == 0) { value = (int)v; return true; }
            }
            return false;
        }
    }
}
