using System;
using System.Collections.Generic;
using System.Linq;
using CustomAvatars.Face;
using CustomAvatars.Net;

namespace AtfNetTest
{
    /// <summary>
    /// Console tests of the network sync (src/CustomAvatars/Net). Nothing here touches a socket:
    /// the carrier is a fake broadcast network that can drop, duplicate and reorder packets, with
    /// two or three simulated players, one of whom can be without the mod.
    /// </summary>
    public static class Program
    {
        private static int _failed, _passed;

        private static void Check(bool ok, string what)
        {
            if (ok) _passed++; else _failed++;
            Console.WriteLine($"{(ok ? "pass" : "FAIL")}  {what}");
        }

        // ------------------------------------------------------------------ the fake network

        private sealed class Node
        {
            public int Host;
            public NetSession S;   // null: a player without the mod
            public readonly List<NetProtocol.Type> Received = new List<NetProtocol.Type>();
            public readonly List<string> Log = new List<string>();
            public readonly Dictionary<string, string> Files = new Dictionary<string, string>();
        }

        private sealed class FakeCarrier : ICarrier
        {
            public FakeNet Net; public Node From; public bool Throw;
            public string Name => "fake";
            public void Send(byte[] packet)
            {
                if (Throw) throw new InvalidOperationException("fake carrier failure");
                Net.Broadcast(From, packet);
            }
        }

        private sealed class FakeNet
        {
            public float Now;
            public double Drop, Dup, Jitter;
            public readonly Random Rng;
            public readonly List<Node> Nodes = new List<Node>();
            private readonly List<(float at, Node to, int from, byte[] p)> _queue = new List<(float, Node, int, byte[])>();
            public long Packets, Bytes;

            public FakeNet(int seed) { Rng = new Random(seed); }

            public Node Add(int host, bool mod)
            {
                var n = new Node { Host = host };
                if (mod)
                {
                    var s = new NetSession((uint)Rng.Next(1, int.MaxValue), () => (uint)Rng.Next());
                    s.Carrier = new FakeCarrier { Net = this, From = n };
                    s.ModVersion = "0.7.0";
                    s.Log = l => n.Log.Add(l);
                    s.Headline = l => n.Log.Add("HEADLINE " + l);
                    s.FileForHash = sha => n.Files.TryGetValue(NetProtocol.Hex(sha), out var f) ? f : null;
                    n.S = s;
                }
                Nodes.Add(n);
                return n;
            }

            /// <summary>Everyone is in one party and one mission.</summary>
            public void Session(int partySize = -1)
            {
                foreach (var n in Nodes)
                {
                    if (n.S == null) continue;
                    var g = n.S.Gate;
                    g.HubState = "None"; g.GameConnected = true; g.PartySize = partySize < 0 ? Nodes.Count : partySize;
                    g.OtherPlayers.Clear();
                    g.OtherPlayers.AddRange(Nodes.Where(o => o != n).Select(o => o.Host));
                }
            }

            public void Broadcast(Node from, byte[] p)
            {
                Packets++;
                Bytes += p.Length;
                foreach (var to in Nodes)
                {
                    if (to == from) continue;
                    if (Rng.NextDouble() < Drop) continue;
                    var copies = Rng.NextDouble() < Dup ? 2 : 1;
                    for (var c = 0; c < copies; c++)
                        _queue.Add((Now + 0.03f + (float)(Rng.NextDouble() * Jitter), to, from.Host, (byte[])p.Clone()));
                }
            }

            public void Run(float seconds, float dt = 1f / 60f, Action<float> each = null)
            {
                var end = Now + seconds;
                while (Now < end)
                {
                    Now += dt;
                    var due = _queue.Where(q => q.at <= Now).OrderBy(q => q.at).ToList();
                    _queue.RemoveAll(q => q.at <= Now);
                    foreach (var (_, to, from, p) in due)
                    {
                        to.Received.Add(NetProtocol.Peek(p));
                        to.S?.OnPacket(from, p, Now);
                    }
                    each?.Invoke(Now);
                    foreach (var n in Nodes) n.S?.Tick(Now);
                }
            }
        }

        // ------------------------------------------------------------------ codec

        private static List<(string what, byte[] packet)> Samples()
        {
            var sha = Enumerable.Range(0, 32).Select(i => (byte)(i * 7 + 1)).ToArray();
            var hello = new NetProtocol.Hello { Nonce = 0xDEADBEEF, ModVersion = "0.7.0" };
            hello.Heard.Add(0x12345678); hello.Heard.Add(0x9ABCDEF1);
            var face = new NetProtocol.Face { Seq = 65535, Full = true };
            for (var i = 0; i < 40; i++) face.Values.Add(((byte)(i * 2), (byte)(i * 6)));
            return new List<(string, byte[])>
            {
                ("hello", NetProtocol.Encode(hello)),
                ("announce", NetProtocol.Encode(new NetProtocol.Announce { Seq = 7, Name = "Fox avatar", Sha256 = sha, HeadHeight = 1.52f, SuggestedScale = 0.987f })),
                ("announce none", NetProtocol.Encode(new NetProtocol.Announce { Seq = 8, None = true })),
                ("announce ack", NetProtocol.Encode(new NetProtocol.AnnounceAck { ToNonce = 0x01020304, Seq = 7 })),
                ("face", NetProtocol.Encode(face)),
                ("goodbye", NetProtocol.Encode(new NetProtocol.Goodbye { Reason = 3 })),
                ("echo", NetProtocol.Encode(new NetProtocol.Echo { Nonce = 99, SentMs = 123456 })),
                ("extension", NetProtocol.Encode(new NetProtocol.Extension { Channel = 1, ToNonce = 0x0A0B0C0D, Data = new byte[] { 1, 2, 3, 250 } })),
                ("extension, full", NetProtocol.Encode(new NetProtocol.Extension { Channel = 255, ToNonce = 0, Data = Enumerable.Range(0, NetProtocol.MaxExtensionData).Select(i => (byte)i).ToArray() })),
            };
        }

        private static void Codec()
        {
            Console.WriteLine("\n== codec round trips");
            var sha = Enumerable.Range(0, 32).Select(i => (byte)(i * 7 + 1)).ToArray();
            var all = Samples();
            foreach (var (what, p) in all) Check(p != null && p.Length <= NetProtocol.MaxPacket, $"{what} encodes to {p?.Length} bytes (limit {NetProtocol.MaxPacket})");

            var h = NetProtocol.Decode(all[0].packet, FaceCodec.Table.Length, out _) as NetProtocol.Hello;
            Check(h != null && h.Nonce == 0xDEADBEEF && h.ModVersion == "0.7.0" && h.Heard.SequenceEqual(new uint[] { 0x12345678, 0x9ABCDEF1 }), "hello round trip");
            var a = NetProtocol.Decode(all[1].packet, FaceCodec.Table.Length, out _) as NetProtocol.Announce;
            Check(a != null && a.Seq == 7 && a.Name == "Fox avatar" && a.Sha256.SequenceEqual(sha) && Math.Abs(a.HeadHeight - 1.52f) < 1e-6 && Math.Abs(a.SuggestedScale - 0.987f) < 1e-6 && !a.None, "announce round trip");
            var an = NetProtocol.Decode(all[2].packet, FaceCodec.Table.Length, out _) as NetProtocol.Announce;
            Check(an != null && an.None && an.Seq == 8, "announce of no avatar round trip");
            var ack = NetProtocol.Decode(all[3].packet, FaceCodec.Table.Length, out _) as NetProtocol.AnnounceAck;
            Check(ack != null && ack.ToNonce == 0x01020304 && ack.Seq == 7, "announce ack round trip");
            var f = NetProtocol.Decode(all[4].packet, FaceCodec.Table.Length, out _) as NetProtocol.Face;
            Check(f != null && f.Seq == 65535 && f.Full && f.Values.Count == 40 && f.Values[39] == (78, 234), "face round trip");
            var g = NetProtocol.Decode(all[5].packet, FaceCodec.Table.Length, out _) as NetProtocol.Goodbye;
            Check(g != null && g.Reason == 3, "goodbye round trip");
            var e = NetProtocol.Decode(all[6].packet, FaceCodec.Table.Length, out _) as NetProtocol.Echo;
            Check(e != null && e.Nonce == 99 && e.SentMs == 123456, "echo round trip");

            Console.WriteLine("\n== truncation and corruption");
            foreach (var (what, p) in all)
            {
                var truncOk = true;
                for (var n = 0; n < p.Length; n++)
                {
                    var cut = p.Take(n).ToArray();
                    try { if (NetProtocol.Decode(cut, FaceCodec.Table.Length, out _) != null) truncOk = false; } catch { truncOk = false; }
                }
                Check(truncOk, $"{what}: every truncation (0 to {p.Length - 1} bytes) is refused without an exception");
                var longer = p.Concat(new byte[] { 0 }).ToArray();
                Check(NetProtocol.Decode(longer, FaceCodec.Table.Length, out _) == null, $"{what}: a trailing byte is refused");

                var threw = 0; var accepted = 0; var header = 0;
                for (var i = 0; i < p.Length; i++)
                    for (var bit = 0; bit < 8; bit++)
                    {
                        var c = (byte[])p.Clone();
                        c[i] ^= (byte)(1 << bit);
                        try
                        {
                            var m = NetProtocol.Decode(c, FaceCodec.Table.Length, out _);
                            if (m != null) { accepted++; if (i < 4) header++; }
                        }
                        catch { threw++; }
                    }
                Check(threw == 0 && header == 0, $"{what}: all {p.Length * 8} single-bit corruptions decode without an exception; none in the header is accepted ({accepted} in the body decode to another valid value)");
            }

            var rng = new Random(5);
            var fuzzThrew = 0; var fuzzAccepted = 0;
            for (var i = 0; i < 200000; i++)
            {
                var len = rng.Next(0, 260);
                var b = new byte[len];
                rng.NextBytes(b);
                if (len >= 4 && rng.Next(2) == 0) { b[0] = NetProtocol.Magic0; b[1] = NetProtocol.Magic1; b[2] = NetProtocol.Version; b[3] = (byte)rng.Next(0, 8); }
                try { if (NetProtocol.Decode(b, FaceCodec.Table.Length, out _) != null) fuzzAccepted++; } catch { fuzzThrew++; }
            }
            Check(fuzzThrew == 0, $"200,000 random packets (half with a valid header) decode without an exception ({fuzzAccepted} happen to be well formed)");
            Check(NetProtocol.Decode(new byte[NetProtocol.MaxPacket + 1], FaceCodec.Table.Length, out _) == null, "a packet over the size limit is refused");
            Check(NetProtocol.Decode(null, FaceCodec.Table.Length, out _) == null, "null is refused");

            var badIdx = new NetProtocol.Face { Seq = 1 };
            badIdx.Values.Add(((byte)FaceCodec.Table.Length, 10));
            Check(NetProtocol.Decode(NetProtocol.Encode(badIdx), FaceCodec.Table.Length, out _) == null, $"a face index past the table ({FaceCodec.Table.Length} entries) is refused");
            var weird = NetProtocol.Encode(new NetProtocol.Announce { Seq = 1, Name = "a\u0001b`c\nd" + new string('x', 100), Sha256 = sha, HeadHeight = 1.5f, SuggestedScale = 1f });
            var wa = NetProtocol.Decode(weird, FaceCodec.Table.Length, out _) as NetProtocol.Announce;
            Check(wa != null && wa.Name.Length <= NetProtocol.MaxName && !wa.Name.Any(char.IsControl) && !wa.Name.Contains('`'), $"names are cleaned and capped on encode and decode (`{wa?.Name.Substring(0, 6)}..`, {wa?.Name.Length} chars)");
            var nan = NetProtocol.Encode(new NetProtocol.Announce { Seq = 1, Name = "x", Sha256 = sha, HeadHeight = float.NaN, SuggestedScale = 1f });
            Check(NetProtocol.Decode(nan, FaceCodec.Table.Length, out _) == null, "an announce with a NaN head height is refused");
            var zero = NetProtocol.Encode(new NetProtocol.Hello { Nonce = 0 });
            Check(NetProtocol.Decode(zero, FaceCodec.Table.Length, out _) == null, "a hello with nonce 0 is refused");
        }

        // ------------------------------------------------------------------ face

        private static void Quantisation()
        {
            Console.WriteLine("\n== face quantisation");
            Check(FaceCodec.Table.Length <= 256 && FaceCodec.Table.Distinct().Count() == FaceCodec.Table.Length, $"face table: {FaceCodec.Table.Length} distinct names, fits a byte index");
            float worstU = 0, worstS = 0;
            for (var i = 0; i < FaceCodec.Table.Length; i++)
            {
                for (var k = -300; k <= 300; k++)
                {
                    var v = k / 200f;
                    var signed = FaceCodec.IsSigned(i);
                    var want = signed ? Math.Max(-1f, Math.Min(1f, v)) : Math.Max(0f, Math.Min(1f, v));
                    var got = FaceCodec.Dequantise(i, FaceCodec.Quantise(i, v));
                    var err = Math.Abs(got - want);
                    if (signed) worstS = Math.Max(worstS, err); else worstU = Math.Max(worstU, err);
                }
            }
            Check(worstU <= 1f / 510f + 1e-6f, $"0..1 values: worst error {worstU:0.00000} (bound 1/510 = {1f / 510f:0.00000})");
            Check(worstS <= 1f / 254f + 1e-6f, $"-1..1 values (gaze, combined): worst error {worstS:0.00000} (bound 1/254 = {1f / 254f:0.00000})");
            Check(FaceCodec.Dequantise(FaceCodec.Index("EyeY"), FaceCodec.Quantise(FaceCodec.Index("EyeY"), 0f)) is var z && z == 0f, $"gaze 0 comes back as exactly {z:0.0000}");
            Check(FaceCodec.Quantise(0, float.NaN) == 0, "NaN is sent as 0");

            var enc = new FaceCodec.Encoder();
            var vals = new List<KeyValuePair<string, float>> { new("JawOpen", 0.5f), new("EyeLeftX", -0.3f) };
            var f1 = enc.Next(vals, 0f);
            var f2 = enc.Next(vals, 0.07f);
            vals[0] = new("JawOpen", 0.5f + 1.5f / 255f);
            var f3 = enc.Next(vals, 0.14f);
            vals[0] = new("JawOpen", 0.6f);
            var f4 = enc.Next(vals, 0.21f);
            var f5 = enc.Next(vals, 1.3f);
            Check(f1 != null && f1.Full && f1.Values.Count == 2, "the first frame is full");
            Check(f2 == null && f3 == null, "an unchanged frame and a change below the threshold send nothing");
            Check(f4 != null && !f4.Full && f4.Values.Count == 1, "a change sends only the value that moved");
            Check(f5 != null && f5.Full && f5.Values.Count == 2, "a full frame goes out every second");

            var state = new FaceState();
            var dec = new FaceCodec.Decoder();
            dec.Apply(f4, state);
            var stale = dec.Apply(f1, state);
            Check(!stale && dec.Stale == 1, "an older face packet after a newer one is dropped");
            Check(FaceParams.TryRaw(state, "JawOpen", out var jaw) && Math.Abs(jaw - 0.6f) < 0.003f, $"the receiver's face state reads JawOpen {jaw:0.000} through FaceParams, as FaceDriver does");
        }

        /// <summary>A realistic stream: talking, blinking, saccades, slow brows, tracker noise.</summary>
        private static List<KeyValuePair<string, float>> Stream(float t, Random noise, IEnumerable<string> names)
        {
            var list = new List<KeyValuePair<string, float>>();
            float N() => (float)(noise.NextDouble() - 0.5) * 0.012f;
            var talk = Math.Max(0f, MathF.Sin(t * 2f * MathF.PI * 0.2f));   // talks in bursts
            var blink = (t % 4.1f) < 0.15f ? 0.05f : 0.78f;
            var gx = (float)Math.Round(MathF.Sin(t * 0.7f) * 3f) / 6f;      // saccade steps
            foreach (var n in names)
            {
                float v;
                switch (n)
                {
                    case "JawOpen": v = talk * (0.5f + 0.4f * MathF.Sin(t * 2f * MathF.PI * 4.3f)); break;
                    case "MouthClosed": v = 0.1f * talk; break;
                    case "EyeLidLeft": case "EyeLidRight": v = blink; break;
                    case "EyeLeftX": case "EyeRightX": v = gx; break;
                    case "EyeY": v = 0.1f * MathF.Sin(t * 0.3f); break;
                    default:
                        var h = (n.GetHashCode() & 0xFFFF) / 65535f;
                        v = n.StartsWith("Mouth") || n.StartsWith("Lip") ? talk * 0.3f * (0.5f + 0.5f * MathF.Sin(t * 9f + h * 6f)) : 0.15f + 0.1f * MathF.Sin(t * 0.25f + h * 6f);
                        if (FaceCodec.IsSigned(FaceCodec.Index(n))) v = v * 2f - 0.3f;
                        break;
                }
                list.Add(new KeyValuePair<string, float>(n, v + N()));
            }
            return list;
        }

        private static void Bandwidth()
        {
            Console.WriteLine("\n== bytes per second at 15 Hz");
            // A VRCFT-template avatar: every combined parameter, the eyes, jaw, cheeks, tongue.
            var ue = new List<string>(FaceParams.Combined.Keys) { "JawOpen", "MouthClosed", "EyeClosedLeft", "EyeClosedRight", "EyeWideLeft", "EyeWideRight", "EyeLookUpLeft", "TongueOut", "CheekPuffLeft", "CheekPuffRight", "BrowInnerUpLeft", "BrowInnerUpRight", "MouthUpperUpLeft", "MouthUpperUpRight", "MouthLowerDownLeft", "MouthLowerDownRight", "LipFunnelUpperLeft", "LipPuckerUpperLeft" };
            var read = FaceParams.ParametersRead(ue, true).Where(n => FaceCodec.Index(n) >= 0).ToList();
            var enc = new FaceCodec.Encoder();
            var noise = new Random(3);
            long raw = 0, wire = 0; var packets = 0; var largest = 0; var fulls = 0;
            const float hz = 15f, seconds = 60f;
            for (var i = 0; i < hz * seconds; i++)
            {
                var t = i / hz;
                var f = enc.Next(Stream(t, noise, read), t);
                if (f == null) continue;
                var p = NetProtocol.Encode(f);
                packets++;
                if (f.Full) fulls++;
                raw += p.Length;
                largest = Math.Max(largest, p.Length);
                // On the game's wire: message header (flag, ushort type, size, origin: about 6 bytes),
                // User (ushort length + base64, ushort length of the empty name).
                wire += 6 + 2 + Convert.ToBase64String(p).Length + 2;
            }
            Console.WriteLine($"      {read.Count} parameters read by the avatar; {packets} packets in {seconds:0} s ({fulls} full), largest {largest} bytes");
            Console.WriteLine($"      payload {raw / seconds:0} B/s; with base64 and the game's message header {wire / seconds:0} B/s (before the transport's own packet header)");
            Check(largest <= NetProtocol.MaxPacket, $"the largest face packet ({largest} bytes) is within the limit");
            Check(wire / seconds < 2500, $"face traffic {wire / seconds:0} B/s per receiver is well under 2.5 kB/s");
        }

        // ------------------------------------------------------------------ gate

        private static void Gate()
        {
            Console.WriteLine("\n== gate over a scripted session");
            var g = new GateInput();
            var done = new HashSet<int>();
            bool A(NetProtocol.Type t) => NetGate.Allows(g, t, done.Contains, out _);
            string W(NetProtocol.Type t) { NetGate.Allows(g, t, done.Contains, out var w); return w; }

            g.HubState = "Multiplay"; g.GameConnected = true; g.PartySize = 2; g.OtherPlayers.AddRange(new[] { 11 }); g.LocalServer = true;
            Check(!A(NetProtocol.Type.Hello) && !A(NetProtocol.Type.Echo) && !A(NetProtocol.Type.Face), $"hub: nothing, not even the echo ({W(NetProtocol.Type.Echo)})");
            g.HubState = "None"; g.HubDirect = true;
            Check(!A(NetProtocol.Type.Hello) && !A(NetProtocol.Type.Echo), "a HubDirect connection: nothing");
            g.HubDirect = false; g.HubGameActive = true;
            Check(!A(NetProtocol.Type.Hello), "a self-hosted hub: nothing");
            g.HubGameActive = false;

            g.OtherPlayers.Clear(); g.PartySize = 1;
            Check(A(NetProtocol.Type.Echo), "solo mission led by this PC: the self-test echo may go");
            Check(!A(NetProtocol.Type.Hello) && !A(NetProtocol.Type.Announce), $"solo mission: no hello, no announce ({W(NetProtocol.Type.Hello)})");
            g.LocalServer = false;
            Check(!A(NetProtocol.Type.Echo), "mission led by someone else: no echo");
            g.GameConnected = false;
            Check(!A(NetProtocol.Type.Echo) && !A(NetProtocol.Type.Hello), "not connected: nothing");
            g.GameConnected = true;

            g.PartySize = 3; g.OtherPlayers.AddRange(new[] { 11, 12 });
            Check(A(NetProtocol.Type.Hello) && !A(NetProtocol.Type.Announce) && !A(NetProtocol.Type.Face), "two players join: hello only");
            done.Add(11);
            Check(!A(NetProtocol.Type.Face) && W(NetProtocol.Type.Face).Contains("1 of 2"), $"one has the mod, one does not: still hello only ({W(NetProtocol.Type.Face)})");
            done.Add(12);
            Check(A(NetProtocol.Type.Face) && A(NetProtocol.Type.Announce) && A(NetProtocol.Type.AnnounceAck) && A(NetProtocol.Type.Goodbye), "both completed the handshake: everything may go");
            g.Strangers = 1;
            Check(!A(NetProtocol.Type.Hello) && !A(NetProtocol.Type.Face), "a player outside the party in the session: nothing");
            g.Strangers = 0;
            g.OtherPlayers.Add(13); g.PartySize = 4;
            Check(!A(NetProtocol.Type.Face) && A(NetProtocol.Type.Hello), "a third player joins: back to hello only until it answers");
            g.OtherPlayers.Remove(13);
            Check(A(NetProtocol.Type.Face), "it leaves: open again");
            g.NetOn = false;
            Check(!A(NetProtocol.Type.Hello) && !A(NetProtocol.Type.Echo), "net = off: nothing");
            g.NetOn = true; g.Stopped = true; g.StopReason = "test";
            Check(!A(NetProtocol.Type.Hello) && !A(NetProtocol.Type.Echo), "stopped: nothing");
            g.Stopped = false;
            g.HubState = "Connecting";
            Check(!A(NetProtocol.Type.Hello), "hub connection in any state but None: nothing");
            g.HubState = "unread";
            Check(!A(NetProtocol.Type.Hello), "hub state unreadable: nothing (fails closed)");
        }

        // ------------------------------------------------------------------ limits

        private static void Limits()
        {
            Console.WriteLine("\n== hard limits");
            var l = new NetLimits();
            var ok = 0;
            for (var i = 0; i < 20; i++) if (l.Check(NetProtocol.Type.Face, 50, i * 0.04f, out _)) ok++;
            Check(ok == 20, "20 face packets in one second pass");
            Check(!l.Check(NetProtocol.Type.Face, 50, 0.9f, out var why), $"the 21st is refused ({why})");
            Check(l.Check(NetProtocol.Type.Face, 50, 1.5f, out _), "a second later it passes again");
            Check(!new NetLimits().Check(NetProtocol.Type.Face, NetProtocol.MaxPacket + 1, 0f, out _), "an oversize packet is refused");
            var h = new NetLimits();
            Check(h.Check(NetProtocol.Type.Hello, 10, 0f, out _) && h.Check(NetProtocol.Type.Hello, 10, 0.6f, out _) && !h.Check(NetProtocol.Type.Hello, 10, 0.7f, out _), "more than 2 hellos in a second are refused");

            var net = new FakeNet(1);
            var a = net.Add(1, true); net.Add(2, true);
            net.Session();
            net.Run(5f);
            a.S.Limits = new NetLimits();
            var sent = 0;
            for (var i = 0; i < 40; i++) if (a.S.Send(NetProtocol.Type.Face, NetProtocol.Encode(new NetProtocol.Face { Seq = (ushort)i }), net.Now)) sent++;
            Check(sent == 20 && a.S.Gate.Stopped && a.Log.Count(x => x.Contains("STOPPED")) == 1, $"a burst stops the session after {sent} packets with one headline: \"{a.Log.FirstOrDefault(x => x.Contains("STOPPED"))?.Substring(9, 60)}..\"");
            var after = net.Packets;
            net.Run(5f);
            Check(net.Packets == after || net.Nodes[1].S.Gate.Stopped == false && a.S.Counters.TotalPacketsOut == sent + a.S.Counters.PacketsOut[(int)NetProtocol.Type.Hello] + a.S.Counters.PacketsOut[(int)NetProtocol.Type.Announce] + a.S.Counters.PacketsOut[(int)NetProtocol.Type.AnnounceAck], "after the stop the stopped side sends nothing more");

            var net2 = new FakeNet(2);
            var c = net2.Add(1, true); net2.Add(2, true);
            net2.Session();
            ((FakeCarrier)c.S.Carrier).Throw = true;
            net2.Run(2f);
            Check(c.S.Gate.Stopped && c.S.Gate.StopReason.Contains("threw"), $"a carrier exception stops the session ({c.S.Gate.StopReason})");

            var net3 = new FakeNet(3);
            var d = net3.Add(1, true); net3.Add(2, true);
            net3.Session();
            net3.Run(3f);
            var at = d.S.LastSendAt + 1f;
            d.S.OnDisconnect(at, "a test disconnect");
            Check(!d.S.Gate.Stopped, "a disconnect 1 s after a send is not a stop at once (a mission's end looks the same)");
            d.S.Tick(at + CustomAvatars.Net.NetSession.EndOfSessionSeconds + 0.5f);
            Check(d.S.Gate.Stopped, "it becomes a stop when no scene change follows within 4 s");
            var net3b = new FakeNet(33);
            var d2 = net3b.Add(1, true); net3b.Add(2, true);
            net3b.Session();
            net3b.Run(3f);
            var at2 = d2.S.LastSendAt + 0.2f;
            d2.S.OnDisconnect(at2, "the game connection closed");
            d2.S.Reset("scene `Loading`");
            d2.S.Tick(at2 + 10f);
            Check(!d2.S.Gate.Stopped && d2.Log.Exists(l => l.Contains("a normal end, not a stop")), "a disconnect followed by a scene change is a normal session end (the 0.9.2 mission end)");
            var e = net3.Nodes[1];
            e.S.OnDisconnect(e.S.LastSendAt + 30f, "a late disconnect");
            Check(!e.S.Gate.Stopped, "a disconnect 30 s after the last send does not");

            var net4 = new FakeNet(4);
            var f = net4.Add(1, true); net4.Add(2, true);
            net4.Session();
            var stream = new Random(9);
            var names = FaceParams.ParametersRead(FaceParams.Combined.Keys, true).Where(n => FaceCodec.Index(n) >= 0).ToList();
            var next = 0f;
            net4.Run(60f, 1f / 72f, now => { if (now >= next) { next = now + 1f / 15f; f.S.SendFace(Stream(now, stream, names), now); } });
            Check(!f.S.Gate.Stopped, $"a minute of face at 15 Hz with the handshake and announce never hits a limit ({f.S.Counters.PacketsOut[(int)NetProtocol.Type.Face]} face packets)");
        }

        // ------------------------------------------------------------------ handshake

        private static void Handshakes()
        {
            Console.WriteLine("\n== handshake");
            var net = new FakeNet(10);
            var a = net.Add(101, true); var b = net.Add(102, true); var v = net.Add(103, false);
            net.Session();
            net.Run(30f);
            Check(a.S.Hs.IsComplete(102) && b.S.Hs.IsComplete(101), "two modded players complete the handshake");
            Check(!a.S.Hs.IsComplete(103) && !b.S.Hs.IsComplete(103), "the player without the mod never completes");
            Check(v.Received.All(t => t == NetProtocol.Type.Hello) && v.Received.Count > 0, $"the player without the mod received only hellos ({v.Received.Count})");
            Check(a.S.Hs.HellosSent <= 10 && b.S.Hs.HellosSent <= 10, $"hellos are sparse: {a.S.Hs.HellosSent} and {b.S.Hs.HellosSent} in 30 s");
            var before = a.S.Hs.HellosSent;
            net.Run(60f);
            Check(a.S.Hs.HellosSent == before, "and then they stop");
            Check(a.S.Counters.PacketsOut[(int)NetProtocol.Type.Face] == 0 && a.S.Counters.PacketsOut[(int)NetProtocol.Type.Announce] == 0, "with a player without the mod present, nothing but hellos went out");

            foreach (var (drop, dup, jitter, seed) in new[] { (0.3, 0.0, 0.0, 11), (0.0, 0.5, 0.0, 12), (0.0, 0.0, 0.8, 13), (0.3, 0.3, 0.8, 14), (0.6, 0.2, 0.5, 15) })
            {
                var n = new FakeNet(seed) { Drop = drop, Dup = dup, Jitter = jitter };
                var p = n.Add(1, true); var q = n.Add(2, true); var r = n.Add(3, true);
                n.Session();
                var completeAt = -1f;
                n.Run(40f, 1f / 60f, now => { if (completeAt < 0 && n.Nodes.All(x => n.Nodes.Where(o => o != x).All(o => x.S.Hs.IsComplete(o.Host)))) completeAt = now; });
                var hellos = n.Nodes.Max(x => x.S.Hs.HellosSent);
                Check(completeAt > 0, $"three players, drop {drop:P0}, duplicate {dup:P0}, reorder up to {jitter * 1000:0} ms: all complete after {completeAt:0.0} s, at most {hellos} hellos each (budget {Handshake.Budget})");
            }

            // A player restarts its game: new nonce.
            var m = new FakeNet(20);
            var x1 = m.Add(1, true); var y1 = m.Add(2, true);
            m.Session();
            m.Run(20f);
            var restarted = new NetSession(777, () => 5) { Carrier = new FakeCarrier { Net = m, From = y1 }, ModVersion = "0.7.0" };
            restarted.Gate.HubState = "None"; restarted.Gate.GameConnected = true; restarted.Gate.PartySize = 2; restarted.Gate.OtherPlayers.Add(1);
            y1.S = restarted;
            m.Run(30f);
            Check(x1.S.Hs.IsComplete(2) && y1.S.Hs.IsComplete(1), "a player who restarts (new nonce) completes the handshake again");

            // A player leaves and comes back.
            x1.S.Gate.OtherPlayers.Clear();
            m.Run(2f);
            Check(!x1.S.Hs.IsComplete(2), "a player who left is no longer complete");
            x1.S.Gate.OtherPlayers.Add(2);
            y1.S.Reset("rejoined");
            m.Run(20f);
            Check(x1.S.Hs.IsComplete(2) && y1.S.Hs.IsComplete(1), "and completes again when it comes back");
        }

        // ------------------------------------------------------------------ announce and face end to end

        private static void Announces()
        {
            Console.WriteLine("\n== avatar announce");
            var sha = Enumerable.Range(0, 32).Select(i => (byte)(255 - i)).ToArray();
            var hex = NetProtocol.Hex(sha);
            var net = new FakeNet(30) { Drop = 0.3 };
            var a = net.Add(1, true); var b = net.Add(2, true); var c = net.Add(3, true);
            b.Files[hex] = "FoxAvatar";   // b has the file, c does not
            net.Session();
            a.S.SetAvatar("FoxAvatar", sha, 1.5f, 1f, false, 0f);
            net.Run(40f);
            var bp = b.S.Peers.TryGetValue(1, out var x) ? x : null;
            var cp = c.S.Peers.TryGetValue(1, out var y) ? y : null;
            Check(bp?.Announce != null && bp.Announce.Sha256.SequenceEqual(sha), "the announce arrives at both peers despite 30 % loss");
            Check(b.Log.Any(l => l.Contains("found here as `FoxAvatar`")), "the peer with the file finds it by sha256");
            Check(cp?.Announce != null && c.Log.Any(l => l.Contains("NOT in the Avatars folder")), "the peer without the file logs the missing name and hash, and keeps the announce (it stays vanilla)");
            var sends = a.S.Counters.PacketsOut[(int)NetProtocol.Type.Announce];
            Check(a.S.Ann.AllAcked(new[] { 2, 3 }), $"both acknowledged; the announce went out {sends} times");
            net.Run(30f);
            Check(a.S.Counters.PacketsOut[(int)NetProtocol.Type.Announce] == sends, "no more resends after the acks");
            a.S.SetAvatar("", null, 0f, 0f, true, net.Now);
            net.Run(20f);
            Check(b.S.Peers[1].Announce.None, "taking the avatar off reaches the peer as an announce of no avatar");

            Console.WriteLine("\n== face end to end");
            var names = new List<string> { "JawOpen", "EyeLidLeft", "EyeLeftX", "SmileFrownLeft" };
            var next = 0f;
            net.Drop = 0.05;
            net.Run(10f, 1f / 72f, now =>
            {
                if (now < next) return;
                next = now + 1f / 15f;
                a.S.SendFace(new[] { new KeyValuePair<string, float>("JawOpen", 0.42f), new KeyValuePair<string, float>("EyeLidLeft", 0.75f), new KeyValuePair<string, float>("EyeLeftX", -0.4f), new KeyValuePair<string, float>("SmileFrownLeft", 0.3f) }, now);
            });
            var face = b.S.Peers[1].Face;
            Check(FaceParams.TryRead(face, "JawOpen", 0.75f, out var jaw) && Math.Abs(jaw - 0.42f) < 0.003f, $"the peer reads JawOpen {jaw:0.000} through FaceParams");
            var gazeOk = FaceParams.TryRead(face, "EyeLookInLeft", 0.75f, out var inL);
            Check(gazeOk && Math.Abs(inL - 0.4f) < 0.005f, $"gaze arrives signed: EyeLookInLeft {inL:0.000}");
            Check(FaceParams.TryRead(face, "MouthCornerPullLeft", 0.75f, out var pull) && Math.Abs(pull - 0.3f) < 0.005f, $"a combined parameter arrives: MouthCornerPullLeft {pull:0.000}");

            // Goodbye.
            a.S.Goodbye(1, net.Now, "test");
            net.Run(1f);
            Check(b.S.Peers[1].Announce == null && !b.S.Hs.IsComplete(1), "after a goodbye the peer forgets the avatar and the handshake");

            // Loopback: everything is decoded locally, nothing extra is sent.
            var solo = new FakeNet(40);
            var s = solo.Add(1, true);
            s.S.Loopback = true;
            s.S.Gate.HubState = "None"; s.S.Gate.GameConnected = true; s.S.Gate.PartySize = 1;
            s.S.SetAvatar("FoxAvatar", sha, 1.5f, 1f, false, 0f);
            s.S.SendFace(new[] { new KeyValuePair<string, float>("JawOpen", 0.8f) }, 0.1f);
            solo.Run(3f);
            Check(s.S.LoopbackPeer?.Announce != null && s.S.LoopbackPeer.Face.TryGet(FaceCodec.Address[FaceCodec.Index("JawOpen")], out var lj) && Math.Abs(lj - 0.8f) < 0.003f, "loopback: the announce and the face go through the real receive path");
            Check(solo.Packets == 0, "loopback in a solo session sends nothing (no echo either: this node does not lead)");

            // Self-test.
            var st = new FakeNet(41);
            var lead = st.Add(5, true);
            lead.S.Gate.HubState = "None"; lead.S.Gate.GameConnected = true; lead.S.Gate.PartySize = 1; lead.S.Gate.LocalServer = true;
            lead.S.Carrier = new EchoCarrier { Session = lead.S, Net = st, Host = 5 };
            st.Run(2f);
            Check(lead.S.CarrierUsable == true && lead.S.SelfTestLine.StartsWith("passed"), $"self-test with an echoing server: {lead.S.SelfTestLine}");
            Check(lead.S.SelfTestLine.Contains("server receive, server send and client receive"), "the self-test covers both legs: client to server, and server back to client");
            Check(lead.S.Counters.PacketsOut[(int)NetProtocol.Type.Echo] == 2, "exactly one echo per session, and one reply from the server");
            var half = new FakeNet(43);
            var hl = half.Add(7, true);
            hl.S.Gate.HubState = "None"; hl.S.Gate.GameConnected = true; hl.S.Gate.PartySize = 1; hl.S.Gate.LocalServer = true;
            hl.S.Carrier = new EchoCarrier { Session = hl.S, Net = half, Host = 7, NoWayBack = true };
            half.Run(8f);
            Check(hl.S.CarrierUsable == false && hl.S.SelfTestLine.Contains("reached this PC's server but did not come back"), $"a broken way back is named: {hl.S.SelfTestLine}");
            var silent = new FakeNet(42);
            var lone = silent.Add(6, true);
            lone.S.Gate.HubState = "None"; lone.S.Gate.GameConnected = true; lone.S.Gate.PartySize = 1; lone.S.Gate.LocalServer = true;
            silent.Run(8f);
            Check(lone.S.CarrierUsable == false && lone.S.Gate.Stopped, $"self-test without an echo: {lone.S.SelfTestLine}; sending stops");
        }

        /// <summary>
        /// Stands for the leader's own server: the client's echo reaches the server subscriber
        /// (OnEchoAtServer), and the server's send comes back to the client (OnPacket), unless
        /// <see cref="NoWayBack"/>.
        /// </summary>
        private sealed class EchoCarrier : ICarrier, IReflectingCarrier
        {
            public NetSession Session; public FakeNet Net; public int Host; public bool NoWayBack; public int ServerSends;
            public string Name => "echo";
            public void Send(byte[] packet) { if (NetProtocol.Peek(packet) == NetProtocol.Type.Echo) Session.OnEchoAtServer(packet, Net.Now + 0.002f); }
            public void SendFromServer(byte[] packet) { ServerSends++; if (!NoWayBack) Session.OnPacket(Host, packet, Net.Now + 0.004f); }
        }

        // ------------------------------------------------------------------ 0.7.4

        private static void BodyMapping()
        {
            Console.WriteLine("\n== body to host");
            BodyMap.Body B(int id, long ptr, bool usable = true, int? module = null) => new BodyMap.Body { Id = id, Ptr = ptr, Usable = usable, ModuleHost = module };
            var players = new List<int> { 101, 102 };
            var r = BodyMap.Map(new[] { B(1, 1000), B(2, 2000), B(3, 3000) }, new Dictionary<long, int> { [1000] = 101, [2000] = 102 }, new HashSet<long>(), 3000, players);
            Check(r.HostByBody.Count == 2 && r.HostByBody[1] == 101 && r.HostByBody[2] == 102 && r.LocalBody == 3, "host side: each pawn's body is mapped; the local pawn's body is never given to a player");
            r = BodyMap.Map(new[] { B(1, 1000, true, 101), B(2, 2000) }, new Dictionary<long, int>(), new HashSet<long>(), 0, new List<int> { 101 });
            Check(r.HostByBody.Count == 1 && r.HostByBody[1] == 101 && r.Reason[101].Contains("own module"), "the body's own module is the second route");
            r = BodyMap.Map(new[] { B(5, 5000), B(6, 6000, false), B(7, 7000) }, new Dictionary<long, int>(), new HashSet<long> { 7000 }, 0, new List<int> { 101 });
            Check(r.HostByBody.Count == 1 && r.HostByBody[5] == 101 && r.Reason[101].Contains("paired") && r.AiBodies.Contains(7), "one unmapped usable body and one unmapped player are paired (inactive and AI bodies are not counted)");
            r = BodyMap.Map(new[] { B(5, 5000), B(8, 8000) }, new Dictionary<long, int>(), new HashSet<long>(), 0, players);
            Check(r.HostByBody.Count == 0 && r.Reason[101].Contains("too many"), $"two unmapped bodies and two players are not guessed: {r.Reason[101]}");
            r = BodyMap.Map(new[] { B(1, 1000), B(5, 5000) }, new Dictionary<long, int> { [1000] = 101 }, new HashSet<long>(), 0, players);
            Check(r.HostByBody.Count == 2 && r.HostByBody[5] == 102, "a mix: one by the host side, the last one by elimination");
            r = BodyMap.Map(new[] { B(1, 1000), B(2, 1000) }, new Dictionary<long, int> { [1000] = 101 }, new HashSet<long>(), 0, new List<int> { 101 });
            Check(r.HostByBody.Count == 1, "a host is never given two bodies");
        }

        private static void FaceConditions()
        {
            Console.WriteLine("\n== face stream conditions");
            string W(bool on = true, bool sock = true, bool drv = true, int read = 80, double age = 0.1, long dg = 100, int count = 90, int present = 60, bool gate = true)
                => FaceSend.Why(on, sock, drv, read, age, 3f, dg, count, present, gate, "1 of 1 other players have not completed the handshake");
            Check(W() == null, "face on, data arriving, a driver, values present, gate open: sent");
            Check(W(on: false) == "face = off", "face = off");
            Check(W(age: -1, dg: 56922)?.Contains("56922 datagrams held no readable") == true, $"datagrams but no value (the 0.7.2 mission): {W(age: -1, dg: 56922)}");
            Check(W(age: 5)?.Contains("no face data for 5 s") == true, "stale data");
            Check(W(drv: false)?.Contains("no face driver") == true, "no face driver");
            Check(W(present: 0)?.Contains("none of the 80 parameters") == true, "none of the avatar's parameters arrived");
            Check(W(gate: false)?.StartsWith("the gate") == true, "the gate");
        }

        private static void EarlyHelloAndVersion()
        {
            Console.WriteLine("\n== early hello, mod version, self-test with a player present");
            var net = new FakeNet(50);
            var a = net.Add(1, true); var b = net.Add(2, true);
            net.Session();
            a.S.Gate.OtherPlayers.Clear();   // a's session read does not list b yet
            net.Run(1.0f);
            Check(a.Log.All(l => !l.Contains("which is not another player")), "a hello before the session lists its sender is kept, not dropped");
            a.S.Gate.OtherPlayers.Add(2);
            net.Run(10f);
            Check(a.Log.Any(l => l.Contains("early hello")) && a.S.Hs.IsComplete(2) && b.S.Hs.IsComplete(1), "and used once the sender is listed; the handshake completes");
            Check(a.S.Hs.Peers[2].ModVersion == "0.7.0", $"the peer's mod version is filled (`{a.S.Hs.Peers[2].ModVersion}`)");
            var late = new FakeNet(51);
            var c = late.Add(1, true); late.Add(2, true);
            late.Session();
            c.S.Gate.OtherPlayers.Clear();
            late.Run(5f);
            Check(c.Log.Any(l => l.Contains("still not another player")), "an early hello whose sender never shows up is dropped after 3 s");

            var g = new GateInput { HubState = "None", GameConnected = true, LocalServer = true, PartySize = 2 };
            g.OtherPlayers.Add(5);
            Check(!NetGate.Allows(g, NetProtocol.Type.Echo, _ => true, out var why) && why.Contains("before anyone joins"), $"no self-test echo once another player is present, even after the handshake ({why})");
            var st = new FakeNet(52);
            var lead = st.Add(5, true);
            lead.S.Gate.HubState = "None"; lead.S.Gate.GameConnected = true; lead.S.Gate.PartySize = 1; lead.S.Gate.LocalServer = true;
            var ec = new EchoCarrier { Session = lead.S, Net = st, Host = 5 };
            lead.S.Carrier = ec;
            lead.S.ReflectAllowed = () => false;
            st.Run(2f);
            Check(ec.ServerSends == 0 && lead.S.CarrierUsable == true && lead.S.SelfTestLine.StartsWith("passed to the server only") && !lead.S.Gate.Stopped, $"another client on the server: no reply, server leg passed, nothing stops ({lead.S.SelfTestLine.Substring(0, 40)}..)");
        }

        // ------------------------------------------------------------------ 0.9.0

        private static void Searches()
        {
            Console.WriteLine("\n== scene search schedule");
            var s = new CustomAvatars.ScanSchedule();
            long frame = 0;
            float now = 0f;
            Check(!s.Due("bodies", now, ++frame, out _), "nothing runs before a trigger");
            s.Trigger("bodies", "scene", now);
            s.Trigger("hands", "scene", now);
            Check(s.Due("bodies", now, ++frame, out var why) && why == "scene", "a trigger runs at once, with its reason");
            Check(!s.Due("hands", now, frame, out _), "a second search in the same frame waits");
            Check(s.Due("hands", now, ++frame, out _), "and runs in the next frame");
            s.Found("hands");
            Check(!s.Due("hands", now + 100f, ++frame, out _), "a search that found its object does not run again");

            // Back-off while nothing is found.
            var times = new List<float>();
            for (var i = 0; i < 20000 && times.Count < 12; i++)
            {
                now += 0.05f;
                if (s.Due("bodies", now, ++frame, out _)) { times.Add(now); if (!s.NotFound("bodies", now)) break; }
            }
            var gaps = new List<float>();
            for (var i = 1; i < times.Count; i++) gaps.Add(times[i] - times[i - 1]);
            Check(gaps.Count >= 6 && gaps[0] < 0.6f && gaps[1] > 0.9f && gaps[2] > 1.9f && gaps[5] > 14f, $"the gaps grow: {string.Join(", ", gaps.ConvertAll(g => g.ToString("0.0")))} s");
            Check(times.Count + 1 == s.GiveUpAfter && !s.Wanted("bodies"), $"after {s.GiveUpAfter} empty runs (one before the loop) it gives up until the next trigger ({times.Count} runs in {times[times.Count - 1]:0} s)");
            s.Trigger("bodies", "F3", now);
            Check(s.Due("bodies", now, ++frame, out var w2) && w2 == "F3", "a new trigger starts again at once");

            // 0.9.2: after a give-up, "still missing" (Retry) does not start it again; only a real trigger does.
            var g = new CustomAvatars.ScanSchedule();
            float gt = 0f; long gf = 1000;
            g.Trigger("local renderer", "scene", gt);
            var gRuns = 0;
            for (var i = 0; i < 40000; i++)
            {
                gt += 1f / 120f; gf++;
                g.Retry("local renderer", "no LocalPlayerRendererBehaviour yet", gt);   // asked every frame, as the mod's once-a-second check would
                if (g.Due("local renderer", gt, gf, out _)) { gRuns++; g.NotFound("local renderer", gt); }
            }
            Check(gRuns == g.GiveUpAfter && g.GaveUp("local renderer") && !g.Wanted("local renderer"), $"a search that gave up stays given up for {gt:0} s of Retry calls ({gRuns} runs in all)");
            g.Trigger("local renderer", "a scene was initialised", gt);
            Check(!g.GaveUp("local renderer") && g.Due("local renderer", gt, ++gf, out var gw) && gw == "a scene was initialised", "a real trigger starts it again");
            var r2 = new CustomAvatars.ScanSchedule();
            r2.Retry("hands", "none named", 0f);
            Check(r2.Due("hands", 0f, 1, out _), "Retry on a kind that never gave up asks for a search");

            // Steady state: no search at all over ten minutes once everything is found.
            var steady = new CustomAvatars.ScanSchedule();
            foreach (var n in new[] { "bodies", "hands", "mirrors", "play space", "local renderer" }) steady.Trigger(n, "scene", 0f);
            var runs = 0;
            for (var t = 0f; t < 600f; t += 1f / 120f)
            {
                frame++;
                foreach (var n in new[] { "bodies", "hands", "mirrors", "play space", "local renderer" })
                    if (steady.Due(n, t, frame, out _)) { runs++; steady.Found(n); }
            }
            Check(runs == 5, $"ten minutes at 120 Hz with everything found: {runs} searches in all, one per kind after the scene trigger");
        }

        // ------------------------------------------------------------------ extension packets (0.9.1)

        private static void Extensions()
        {
            Console.WriteLine("\n== extension packets");
            var x = NetProtocol.Decode(NetProtocol.Encode(new NetProtocol.Extension { Channel = 1, ToNonce = 0x0A0B0C0D, Data = new byte[] { 1, 2, 3, 250 } }), FaceCodec.Table.Length, out _) as NetProtocol.Extension;
            Check(x != null && x.Channel == 1 && x.ToNonce == 0x0A0B0C0D && x.Data.SequenceEqual(new byte[] { 1, 2, 3, 250 }), "extension round trip");
            var empty = NetProtocol.Decode(NetProtocol.Encode(new NetProtocol.Extension { Channel = 9 }), FaceCodec.Table.Length, out _) as NetProtocol.Extension;
            Check(empty != null && empty.Data.Length == 0, "an extension with no data round trips");
            Check(NetProtocol.Encode(new NetProtocol.Extension { Data = new byte[NetProtocol.MaxExtensionData + 1] }) == null, $"more than {NetProtocol.MaxExtensionData} bytes does not encode");
            var forged = NetProtocol.Encode(new NetProtocol.Extension { Data = new byte[4] });
            forged[9] = NetProtocol.MaxExtensionData + 1;   // the length byte claims more than the limit
            Check(NetProtocol.Decode(forged, FaceCodec.Table.Length, out _) == null, "a length byte over the limit is refused");
            var future = NetProtocol.Encode(new NetProtocol.Goodbye { Reason = 1 });
            future[3] = 8;
            var futureDecoded = NetProtocol.Decode(future, FaceCodec.Table.Length, out var fw);
            Check(NetProtocol.Peek(future) == 0 && futureDecoded == null, $"a kind this version does not know is dropped by Peek, as 0.9.0 drops kind 24 ({fw})");

            var net = new FakeNet(40);
            var a = net.Add(201, true); var b = net.Add(202, true); var c = net.Add(203, true);
            net.Session();
            var got = new Dictionary<Node, List<(int from, byte ch, byte[] d)>>();
            foreach (var n in new[] { a, b, c }) { var list = new List<(int, byte, byte[])>(); got[n] = list; n.S.ExtensionReceived = (f, ch, d) => list.Add((f, ch, d)); }
            Check(!a.S.SendExtension(1, 202, new byte[] { 1 }, net.Now, out var early), $"before the handshake an extension is refused ({early})");
            net.Run(20f);
            Check(a.S.SendExtension(1, 202, new byte[] { 7, 8 }, net.Now, out var w1), $"after the handshake an extension to one player is sent ({w1})");
            net.Run(1f);
            Check(got[b].Count == 1 && got[b][0].from == 201 && got[b][0].ch == 1 && got[b][0].d.SequenceEqual(new byte[] { 7, 8 }), "the player it is for receives it with the sender's host, the channel and the data");
            Check(got[c].Count == 0, "the third player, whom it is not for, drops it (the carrier is a broadcast)");
            Check(c.Received.Contains(NetProtocol.Type.Extension), "the third player did receive the packet on the wire");
            Check(a.S.SendExtension(2, NetSession.Everyone, new byte[] { 9 }, net.Now, out _), "an extension to everyone is sent");
            net.Run(1f);
            Check(got[b].Count == 2 && got[c].Count == 1 && got[a].Count == 0, "everyone else receives it, the sender does not");

            // The rate limit refuses, it does not stop the session.
            var sent = 0;
            for (var i = 0; i < 6; i++) if (a.S.SendExtension(1, NetSession.Everyone, new byte[] { (byte)i }, net.Now, out _)) sent++;
            Check(sent == NetSession.ExtensionPerSecond && !a.S.Gate.Stopped, $"{sent} of 6 extensions in one instant go out (limit {NetSession.ExtensionPerSecond} a second) and the session is not stopped");
            net.Run(1.1f);
            Check(a.S.SendExtension(1, NetSession.Everyone, new byte[] { 1 }, net.Now, out _), "a second later extensions go out again");
            Check(!a.S.SendExtension(1, 999, new byte[] { 1 }, net.Now, out var unknown), $"to a host that is not a completed peer: refused ({unknown})");
            Check(!a.S.SendExtension(1, 202, new byte[NetProtocol.MaxExtensionData + 1], net.Now, out var big), $"too much data: refused ({big})");

            // A handler that throws is logged and the session carries on.
            b.S.ExtensionReceived = (_, _, _) => throw new InvalidOperationException("handler bug");
            net.Run(1.1f);
            a.S.SendExtension(1, 202, new byte[] { 1 }, net.Now, out _);
            net.Run(1f);
            Check(!b.S.Gate.Stopped && b.Log.Any(l => l.Contains("extension handler for channel 1 threw")), "a handler that throws is logged and does not stop the receiver");

            // A player without the mod in the session: only hellos, so no extension.
            var m = new FakeNet(41);
            var p = m.Add(301, true); var q = m.Add(302, true); var v = m.Add(303, false);
            m.Session();
            m.Run(20f);
            Check(!p.S.SendExtension(1, 302, new byte[] { 1 }, m.Now, out var vw) && vw.Contains("handshake"), $"with a player without the mod in the session, no extension is sent ({vw})");
            Check(!v.Received.Contains(NetProtocol.Type.Extension), "and the player without the mod never receives one");

            // The hub: nothing.
            a.S.Gate.HubState = "Connected";
            Check(!a.S.SendExtension(1, 202, new byte[] { 1 }, net.Now, out var hub) && hub.Contains("hub"), $"in the hub, no extension ({hub})");
            a.S.Gate.HubState = "None";

            // Forged: an extension from a player who has not completed the handshake is dropped.
            var r = new FakeNet(42);
            var r1 = r.Add(401, true); var r2 = r.Add(402, true);
            r.Session();
            var rgot = 0;
            r1.S.ExtensionReceived = (_, _, _) => rgot++;
            r1.S.OnPacket(402, NetProtocol.Encode(new NetProtocol.Extension { Channel = 1, Data = new byte[] { 1 } }), 0.01f);
            Check(rgot == 0, "an extension from a player before the handshake completed is dropped");
            r.Run(20f);
            r1.S.OnPacket(402, NetProtocol.Encode(new NetProtocol.Extension { Channel = 1, ToNonce = r1.S.Hs.OurNonce ^ 0x55u, Data = new byte[] { 1 } }), r.Now);
            Check(rgot == 0, "an extension naming another player's nonce is dropped");
            r1.S.OnPacket(402, NetProtocol.Encode(new NetProtocol.Extension { Channel = 1, ToNonce = r1.S.Hs.OurNonce, Data = new byte[] { 1 } }), r.Now);
            Check(rgot == 1, "one naming ours is delivered");
        }

        public static int Main()
        {
            try
            {
                Codec();
                Quantisation();
                Bandwidth();
                Gate();
                Limits();
                Handshakes();
                Announces();
                BodyMapping();
                FaceConditions();
                EarlyHelloAndVersion();
                Searches();
                Extensions();
            }
            catch (Exception e) { _failed++; Console.WriteLine($"FAIL  unexpected {e}"); }
            Console.WriteLine($"\n{_passed} passed, {_failed} failed");
            return _failed == 0 ? 0 : 1;
        }
    }
}
