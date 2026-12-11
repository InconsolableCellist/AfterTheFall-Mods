// Console tests of Stats' pure parts (src/Stats), run without the game or Unity:
//   cd src/StatsTest && dotnet.exe run -c Release
// They compile the mod's real ShareWire.cs, ShareBook.cs and Columns.cs: the shared-stats packet
// (encode, decode, every way a packet can be wrong) and how received packets are kept and go into
// a row (sequence order, one id per sender, the 15 s staleness, the throttle, the merge).
using System;
using System.Collections.Generic;
using Stats;

class Program
{
    static int fails, passes;

    static void Check(bool ok, string what)
    {
        if (ok) passes++; else fails++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
    }

    static ShareWire.Payload Sample(uint id = 4242, byte seq = 7) => new ShareWire.Payload
    {
        Ended = false, Seq = seq, EntityId = id,
        Kills = 34, Damage = 5120, Headshots = 12, Revives = 2, Harvest = 310, Frozen = 1, Downs = 3, Accuracy = 61,
    };

    static bool Same(ShareWire.Payload a, ShareWire.Payload b) =>
        a.Ended == b.Ended && a.Seq == b.Seq && a.EntityId == b.EntityId && a.Kills == b.Kills && a.Damage == b.Damage
        && a.Headshots == b.Headshots && a.Revives == b.Revives && a.Harvest == b.Harvest && a.Frozen == b.Frozen
        && a.Downs == b.Downs && a.Accuracy == b.Accuracy;

    static ShareWire.Result Dec(byte[] d, out ShareWire.Payload p) => ShareWire.Decode(d, out p, out _);

    static void Wire()
    {
        // Round trips.
        var a = Sample();
        var bytes = ShareWire.Encode(a);
        Check(Dec(bytes, out var b) == ShareWire.Result.Ok && Same(a, b), $"round trip, typical mission ({bytes.Length} bytes)");
        Check(bytes.Length <= 24, "a typical packet is small (<= 24 bytes)");
        Check(bytes[0] == (byte)'S' && bytes[1] == 1, "starts with 'S' and format version 1");
        Check(bytes[4] == 0x92 && bytes[5] == 0x10 && bytes[6] == 0 && bytes[7] == 0, "entity id little-endian at bytes 4-7");

        var zero = new ShareWire.Payload { EntityId = 1, Accuracy = -1 };
        var zb = ShareWire.Encode(zero);
        Check(zb.Length == ShareWire.MinLength, $"all zero and no shots is the minimum length ({zb.Length})");
        Check(Dec(zb, out var z2) == ShareWire.Result.Ok && Same(zero, z2) && z2.Accuracy == -1, "no shots round-trips as accuracy -1");

        var max = new ShareWire.Payload
        {
            Ended = true, Seq = 255, EntityId = uint.MaxValue, Kills = int.MaxValue, Damage = int.MaxValue, Headshots = int.MaxValue,
            Revives = int.MaxValue, Harvest = int.MaxValue, Frozen = int.MaxValue, Downs = int.MaxValue, Accuracy = 100,
        };
        var mb = ShareWire.Encode(max);
        Check(mb.Length == 44 && mb.Length <= ShareWire.MaxData, $"largest packet is 44 bytes, within the 64-byte channel ({mb.Length})");
        Check(Dec(mb, out var m2) == ShareWire.Result.Ok && Same(max, m2), "largest values and the ended flag round-trip");

        foreach (var v in new[] { 0, 1, 127, 128, 255, 16383, 16384, 2097151, 2097152, 268435455, 268435456, int.MaxValue })
        {
            var p = Sample(); p.Damage = v;
            Check(Dec(ShareWire.Encode(p), out var q) == ShareWire.Result.Ok && q.Damage == v, $"varint boundary {v}");
        }

        var neg = Sample(); neg.Kills = -5; neg.Accuracy = 150;
        Check(Dec(ShareWire.Encode(neg), out var n2) == ShareWire.Result.Ok && n2.Kills == 0 && n2.Accuracy == -1, "a negative count goes out as 0, an impossible accuracy as unknown");

        // Wrong packets.
        Check(ShareWire.Decode(null, out _, out _) == ShareWire.Result.Malformed, "null is malformed");
        Check(Dec(new byte[0], out _) == ShareWire.Result.Malformed, "empty is malformed");
        Check(Dec(new byte[] { (byte)'H', 0, 3, 0, 0 }, out _) == ShareWire.Result.NotStats, "another type is not Stats");
        Check(Dec(new byte[] { (byte)'S' }, out _) == ShareWire.Result.Malformed, "type byte only is malformed");
        var v2 = (byte[])bytes.Clone(); v2[1] = 2;
        Check(Dec(v2, out _) == ShareWire.Result.UnknownVersion, "format version 2 is an unknown version");
        var v0 = (byte[])bytes.Clone(); v0[1] = 0;
        Check(Dec(v0, out _) == ShareWire.Result.UnknownVersion, "format version 0 is an unknown version");
        for (var len = 1; len < bytes.Length; len++)
        {
            var cut = new byte[len]; Array.Copy(bytes, cut, len);
            if (Dec(cut, out _) == ShareWire.Result.Ok) { Check(false, $"a packet cut to {len} bytes decoded"); goto cutDone; }
        }
        Check(true, "every truncation of a packet is refused");
        cutDone:
        var id0 = (byte[])bytes.Clone(); id0[4] = id0[5] = id0[6] = id0[7] = 0;
        Check(Dec(id0, out _) == ShareWire.Result.Malformed, "entity id 0 is malformed");
        var badAcc = (byte[])bytes.Clone(); badAcc[^1] = 101;
        Check(Dec(badAcc, out _) == ShareWire.Result.Malformed, "accuracy 101 is malformed");
        var big = new List<byte>(bytes); while (big.Count <= ShareWire.MaxData) big.Add(0);
        Check(Dec(big.ToArray(), out _) == ShareWire.Result.Malformed, "over 64 bytes is malformed");
        var tail = new List<byte>(bytes) { 9, 9, 9 };
        Check(Dec(tail.ToArray(), out var t2) == ShareWire.Result.Ok && Same(a, t2), "bytes appended after the accuracy are ignored (room for later fields)");
        var sixByte = new List<byte> { (byte)'S', 1, 0, 1, 1, 0, 0, 0, 0x80, 0x80, 0x80, 0x80, 0x80, 0x01 };
        for (var i = 0; i < 7; i++) sixByte.Add(0);
        Check(Dec(sixByte.ToArray(), out _) == ShareWire.Result.Malformed, "a varint longer than 5 bytes is malformed");
        var over = new List<byte> { (byte)'S', 1, 0, 1, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0x08 };
        for (var i = 0; i < 7; i++) over.Add(0);
        Check(Dec(over.ToArray(), out _) == ShareWire.Result.Malformed, "a varint past int.MaxValue is malformed");

        // Random bytes never throw.
        var rng = new Random(1234);
        var threw = false;
        for (var i = 0; i < 20000; i++)
        {
            var junk = new byte[rng.Next(0, 70)];
            rng.NextBytes(junk);
            if (junk.Length > 1 && rng.Next(2) == 0) { junk[0] = (byte)'S'; junk[1] = 1; }
            try { ShareWire.Decode(junk, out var jp, out _); if (jp.Accuracy > 100) threw = true; }
            catch { threw = true; }
        }
        Check(!threw, "20000 random packets: no exception, no accuracy above 100");
    }

    static void Book()
    {
        const int Alice = 11, Bob = 22;
        var book = new ShareBook();
        var p = Sample(100, 1);
        Check(book.Accept(Alice, p, 0) == ShareBook.Outcome.New, "first packet is new");
        Check(book.TryGet(100, 1, out var e) && e.P.Kills == 34, "it can be read back by entity id");
        Check(!book.TryGet(101, 1, out _), "another id has nothing");

        p.Seq = 2; p.Kills = 40;
        Check(book.Accept(Alice, p, 3) == ShareBook.Outcome.Updated && book.TryGet(100, 3, out e) && e.P.Kills == 40, "a newer packet updates");
        p.Seq = 1; p.Kills = 35;
        Check(book.Accept(Alice, p, 6) == ShareBook.Outcome.Old && book.TryGet(100, 6, out e) && e.P.Kills == 40, "an older packet that arrives late is dropped");
        p.Seq = 2;
        Check(book.Accept(Alice, p, 9) == ShareBook.Outcome.Old, "a repeat is dropped");
        p.Seq = 3; p.Kills = 41;
        Check(book.Accept(Alice, p, 9.2) == ShareBook.Outcome.Throttled && book.TryGet(100, 9.2, out e) && e.P.Kills == 40, "a packet 0.2 s after the last one is dropped as too fast");

        // Sequence wrap.
        var w = new ShareBook();
        var wp = Sample(5, 254);
        w.Accept(Alice, wp, 0);
        wp.Seq = 255; Check(w.Accept(Alice, wp, 1) == ShareBook.Outcome.Updated, "254 -> 255 is newer");
        wp.Seq = 0; Check(w.Accept(Alice, wp, 2) == ShareBook.Outcome.Updated, "255 -> 0 (wrap) is newer");
        wp.Seq = 250; Check(w.Accept(Alice, wp, 3) == ShareBook.Outcome.Old, "0 -> 250 is older");

        // Staleness: 3 s period, 15 s limit.
        var s = new ShareBook();
        s.Accept(Alice, Sample(7, 1), 100);
        Check(s.TryGet(7, 115, out _), "fresh at exactly 15 s");
        Check(!s.TryGet(7, 115.1, out _), "stale after 15 s: not handed out");
        var dropped = new List<uint>();
        Check(s.Prune(110, dropped) == 0 && s.Count == 1, "prune keeps a fresh entry");
        Check(s.Prune(116, dropped) == 1 && dropped.Count == 1 && dropped[0] == 7 && s.Count == 0, "prune drops the stale entry and names it");
        Check(s.Accept(Alice, Sample(7, 1), 120) == ShareBook.Outcome.New, "after going stale, even an old sequence starts afresh (the sender restarted)");

        // A stale entry is replaced even by a lower sequence without prune.
        var s2 = new ShareBook();
        s2.Accept(Alice, Sample(8, 200), 0);
        Check(s2.Accept(Alice, Sample(8, 3), 20) == ShareBook.Outcome.New, "a stale entry is replaced by any packet");

        // One id per sender.
        var h = new ShareBook();
        h.Accept(Alice, Sample(1, 1), 0);
        h.Accept(Bob, Sample(2, 1), 0);
        Check(h.Count == 2, "two senders, two entries");
        h.Accept(Alice, Sample(3, 2), 2);
        Check(!h.TryGet(1, 2, out _) && h.TryGet(3, 2, out _) && h.TryGet(2, 2, out _), "a sender naming a new id drops its old one, the other sender keeps its");
        h.Clear();
        Check(h.Count == 0 && h.Accept(Alice, Sample(3, 2), 2.1) == ShareBook.Outcome.New, "clear (a new mission) forgets everything, including the throttle");

        // Two senders claiming one id: the latest claim wins.
        var c = new ShareBook();
        c.Accept(Alice, Sample(9, 50), 0);
        var bp = Sample(9, 1); bp.Kills = 1;
        Check(c.Accept(Bob, bp, 1) == ShareBook.Outcome.New && c.TryGet(9, 1, out var ce) && ce.Host == Bob && ce.P.Kills == 1, "another sender claiming the same id replaces it (no sequence carried over)");
    }

    static void Merge()
    {
        var v = new int[8];
        var src = new Src[8];
        for (var i = 0; i < 8; i++) { v[i] = -1; src[i] = Src.None; }
        var e = new ShareBook.Entry { P = Sample() };
        ShareBook.Merge(e, v, src);
        Check(v[(int)Col.Kills] == 34 && v[(int)Col.Damage] == 5120 && v[(int)Col.Headshots] == 12 && v[(int)Col.Accuracy] == 61
            && v[(int)Col.Revives] == 2 && v[(int)Col.Harvest] == 310 && v[(int)Col.Frozen] == 1 && v[(int)Col.Downs] == 3,
            "merge fills every column from the shared numbers");
        var allShared = true;
        foreach (var x in src) allShared &= x == Src.Shared;
        Check(allShared, "every merged column is marked shared");

        var noShots = new ShareBook.Entry { P = Sample() };
        noShots.P.Accuracy = -1;
        ShareBook.Merge(noShots, v, src);
        Check(v[(int)Col.Accuracy] == -1 && src[(int)Col.Accuracy] == Src.None && src[(int)Col.Damage] == Src.Shared, "no shots: accuracy stays '-' (source none), the rest shared");
    }

    static int Main()
    {
        Wire();
        Book();
        Merge();
        Console.WriteLine();
        Console.WriteLine($"{passes} passed, {fails} failed");
        return fails == 0 ? 0 : 1;
    }
}
