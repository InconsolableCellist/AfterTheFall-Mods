// Console tests of StayPutVR's pure parts (src/StayPutVR), run without the game or Unity:
//   cd src/StayPutVRTest && dotnet.exe run -c Release
// The OSC, mDNS, Discovery and severity checks are the Dungeons of Eternity mod's, unchanged,
// against the same files. The policy, dealer, heal strength and bite checks are new for After
// the Fall. Every suite compiles the mod's real source; Stubs.cs stands in for the logger, the
// session log and UnityEngine.Time.
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using StayPutVR.Osc;
using StayPutVR.Trigger;
using StayPutVR.Bite;

class Tests
{
    static int fails = 0;

    static void Say(bool ok, string what)
    {
        if (!ok) fails++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
    }

    static void Check(string what, byte[] got, byte[] want)
    {
        var ok = got.Length == want.Length;
        if (ok) for (var i = 0; i < got.Length; i++) if (got[i] != want[i]) { ok = false; break; }
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}  len={got.Length}  {BitConverter.ToString(got)}");
        if (!ok) { fails++; Console.WriteLine($"     wanted len={want.Length}  {BitConverter.ToString(want)}"); }
    }

    /// <summary>Builds an expected packet: strings go in as ASCII, ints mean that many nul bytes.</summary>
    static byte[] B(params object[] parts)
    {
        var list = new List<byte>();
        foreach (var p in parts)
        {
            if (p is string s) foreach (var c in s) list.Add((byte)c);
            else if (p is int n) for (var i = 0; i < n; i++) list.Add(0);
        }
        return list.ToArray();
    }

    static UdpClient Listen(int port) => new UdpClient(new IPEndPoint(IPAddress.Loopback, port));

    static byte[] ReceiveOne(UdpClient listener, int millis)
    {
        listener.Client.ReceiveTimeout = millis;
        var buffer = new byte[2048];
        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            var n = listener.Client.ReceiveFrom(buffer, ref from);
            var got = new byte[n];
            Array.Copy(buffer, got, n);
            return got;
        }
        catch (SocketException) { return null; }
    }

    static bool Same(byte[] a, byte[] b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    // ---- OscPacket: the bytes against the OSC 1.0 layout ---------------------------------
    static void Encoder()
    {
        Console.WriteLine("== OscPacket ==");

        const string Shock = "/avatar/parameters/Shock";   // 24 chars -> a whole extra word of nuls

        Check("bool true, 24-char address", OscPacket.Bool(Shock, true), B(Shock, 4, ",T", 2));
        Check("bool false", OscPacket.Bool(Shock, false), B(Shock, 4, ",F", 2));
        Check("bool, 10-char address", OscPacket.Bool("/SPVR_Bite", true), B("/SPVR_Bite", 2, ",T", 2));
        Check("address already on a word boundary still gets a terminator",
              OscPacket.Bool("/abc", true), B("/abc", 4, ",T", 2));

        // int 1 big-endian = 00 00 00 01
        Check("int 1 is big-endian", OscPacket.Int(Shock, 1),
              B(Shock, 4, ",i", 2, 3, ""));

        // 1.0f = 0x3F800000
        var wantFloat = new List<byte>(B(Shock, 4, ",f", 2));
        wantFloat.AddRange(new byte[] { 0x3F, 0x80, 0x00, 0x00 });
        Check("float 1.0 is big-endian IEEE754", OscPacket.Float(Shock, 1f), wantFloat.ToArray());

        var addresses = new (string addr, bool want)[]
        {
            (Shock, true), ("/a", true), ("/SPVR_Bite_Thigh_Left", true),
            ("", false), (null, false), ("   ", false),
            ("avatar/parameters/Shock", false),
            ("/has space", false), ("/wild*card", false), ("/q?", false),
            ("/br[a]cket", false), ("/cur{ly}", false), ("/ha#sh", false), ("/com,ma", false),
            ("/unié", false),
        };
        foreach (var (addr, want) in addresses)
        {
            var got = OscPacket.IsUsableAddress(addr);
            if (got != want) fails++;
            Console.WriteLine($"{(got == want ? "PASS" : "FAIL")} IsUsableAddress({(addr == null ? "null" : "\"" + addr + "\"")}) = {got}");
        }

        // Every OSC packet must be a whole number of 4-byte words.
        var ragged = 0;
        for (var len = 1; len <= 40; len++)
        {
            var addr = "/" + new string('x', len - 1);
            foreach (var d in new[] { OscPacket.Bool(addr, true), OscPacket.Int(addr, 1), OscPacket.Float(addr, 1f) })
                if (d.Length % 4 != 0) { ragged++; Console.WriteLine($"FAIL address length {len} produced {d.Length} bytes"); }
        }
        fails += ragged;
        if (ragged == 0) Console.WriteLine("PASS every packet, address lengths 1..40, is a multiple of 4 bytes");
    }

    // ---- OscSender: the real socket, over loopback ---------------------------------------
    static void Sender()
    {
        Console.WriteLine("\n== OscSender ==");

        const string Shock = "/avatar/parameters/Shock";

        // ---- 1. a trigger and its release arrive byte-identical -------------------------
        var portA = 19001;
        using (var listener = Listen(portA))
        {
            Say(OscSender.Ensure("127.0.0.1", portA), "Ensure opens a socket to 127.0.0.1:" + portA);
            Say(OscSender.TargetDescription == $"127.0.0.1:{portA}", $"TargetDescription is \"127.0.0.1:{portA}\", got \"{OscSender.TargetDescription}\"");

            var trigger = OscPacket.Bool(Shock, true);
            Say(OscSender.Send(trigger, "trigger"), "the trigger reports sent");
            var got = ReceiveOne(listener, 1500);
            Say(Same(got, trigger), $"the trigger arrives byte-identical ({(got == null ? "nothing arrived" : got.Length + " bytes")})");
            if (got != null) Console.WriteLine("      " + BitConverter.ToString(got));

            var release = OscPacket.Bool(Shock, false);
            Say(OscSender.Send(release, "release"), "the release reports sent");
            Say(Same(ReceiveOne(listener, 1500), release), "the release arrives byte-identical");

            // Every value type, so a config change cannot silently produce garbage.
            foreach (var (name, datagram) in new (string, byte[])[]
                     { ("int", OscPacket.Int(Shock, 1)), ("float", OscPacket.Float(Shock, 1f)) })
            {
                OscSender.Send(datagram, name);
                Say(Same(ReceiveOne(listener, 1500), datagram), $"a {name} trigger arrives byte-identical");
            }
        }

        // ---- 2. changing the port retargets, and the old port stops receiving -----------
        var portB = 19002;
        using (var listenerB = Listen(portB))
        {
            Say(OscSender.Ensure("127.0.0.1", portB), "Ensure retargets to " + portB);
            var trigger = OscPacket.Bool(Shock, true);
            OscSender.Send(trigger, "trigger");
            Say(Same(ReceiveOne(listenerB, 1500), trigger), "the trigger arrives at the new port");
        }

        // ---- 3. sending with nothing listening must not poison the next send ------------
        // This is the reason the socket is left unconnected: a connected UDP socket turns the
        // ICMP port-unreachable into a ConnectionReset on the NEXT send.
        var portC = 19003;
        OscSender.Ensure("127.0.0.1", portC);
        var before = OscSender.Failed;
        for (var i = 0; i < 3; i++) OscSender.Send(OscPacket.Bool(Shock, true), "into the void");
        Say(OscSender.Failed == before, $"three sends to a dead port report no failure (Failed {before} -> {OscSender.Failed})");

        using (var listenerC = Listen(portC))
        {
            var trigger = OscPacket.Bool(Shock, true);
            Say(OscSender.Send(trigger, "trigger"), "a send right after those still reports sent");
            Say(Same(ReceiveOne(listenerC, 1500), trigger), "and it arrives — the dead-port sends did not poison the socket");
        }

        // ---- 4. a bad target is refused, not thrown -------------------------------------
        Say(!OscSender.Ensure("127.0.0.1", 0), "port 0 is refused");
        Say(!OscSender.Ensure("127.0.0.1", 70000), "port 70000 is refused");
        Say(!OscSender.Ensure("no.such.host.invalid", 9001), "an unresolvable host is refused");
        Say(!OscSender.Send(OscPacket.Bool(Shock, true), "no socket"), "a send with no socket reports failure rather than throwing");
        Say(OscSender.LastFailureAt > 0f, "the failure timestamp is set, so the overlay can show trouble");

        Say(OscSender.Ensure("127.0.0.1", 9001), "and it recovers on the next good target");
        OscSender.Close();
    }

    // ---- MdnsPacket: the question, and the app's answer ------------------------------------
    // The answer bytes are what the StayPutVR app sends back: tests/MdnsAnswerDump.cpp calls
    // the app's own vendored mdns library with the records common/OSCQueryServer.cpp answers
    // with (StayPutVR on DESKTOP-TEST.local., port 51234, address 192.168.1.20, id 0x1234).
    // Re-run that program and re-copy if the app's answer ever changes.
    static readonly byte[] AppAnswer =
    {
        0x12, 0x34, 0x84, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x02, 0x04, 0x5F, 0x6F, 0x73,
        0x63, 0x04, 0x5F, 0x75, 0x64, 0x70, 0x05, 0x6C, 0x6F, 0x63, 0x61, 0x6C, 0x00, 0x00, 0x0C, 0x80,
        0x01, 0xC0, 0x0C, 0x00, 0x0C, 0x00, 0x01, 0x00, 0x00, 0x00, 0x0A, 0x00, 0x0C, 0x09, 0x53, 0x74,
        0x61, 0x79, 0x50, 0x75, 0x74, 0x56, 0x52, 0xC0, 0x0C, 0xC0, 0x2D, 0x00, 0x21, 0x00, 0x01, 0x00,
        0x00, 0x00, 0x78, 0x00, 0x15, 0x00, 0x00, 0x00, 0x00, 0xC8, 0x22, 0x0C, 0x44, 0x45, 0x53, 0x4B,
        0x54, 0x4F, 0x50, 0x2D, 0x54, 0x45, 0x53, 0x54, 0xC0, 0x16, 0xC0, 0x4B, 0x00, 0x01, 0x00, 0x01,
        0x00, 0x00, 0x00, 0x78, 0x00, 0x04, 0xC0, 0xA8, 0x01, 0x14,
    };

    // The question the mod sends for id 0x1234; MdnsAnswerDump.cpp carries the same bytes and
    // pushes them through the app library's listen path.
    static readonly byte[] ModQuery =
    {
        0x12, 0x34, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x04, (byte)'_', (byte)'o', (byte)'s', (byte)'c', 0x04, (byte)'_', (byte)'u', (byte)'d', (byte)'p',
        0x05, (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l', 0x00,
        0x00, 0x0C, 0x80, 0x01,
    };

    static byte[] WithId(byte[] packet, ushort id)
    {
        var c = (byte[])packet.Clone();
        c[0] = (byte)(id >> 8);
        c[1] = (byte)id;
        return c;
    }

    /// <summary>The fixture with its SRV port (0xC8 0x22 = 51234, the only such pair in it) replaced.</summary>
    static byte[] WithPort(byte[] packet, ushort port)
    {
        var c = (byte[])packet.Clone();
        var at = -1;
        for (var i = 0; i + 1 < c.Length; i++) if (c[i] == 0xC8 && c[i + 1] == 0x22) { at = i; break; }
        if (at < 0) throw new Exception("port bytes not found in the fixture");
        c[at] = (byte)(port >> 8);
        c[at + 1] = (byte)port;
        return c;
    }

    /// <summary>The fixture advertising a different instance of the same length, so every compression pointer still lands.</summary>
    static byte[] Renamed(byte[] packet, string from, string to)
    {
        if (from.Length != to.Length) throw new ArgumentException("same length only");
        var c = (byte[])packet.Clone();
        var f = System.Text.Encoding.ASCII.GetBytes(from);
        for (var i = 0; i + f.Length <= c.Length; i++)
        {
            var hit = true;
            for (var j = 0; j < f.Length && hit; j++) hit = c[i + j] == f[j];
            if (hit) { for (var j = 0; j < f.Length; j++) c[i + j] = (byte)to[j]; return c; }
        }
        throw new Exception($"'{from}' not found in the fixture");
    }

    static void Mdns()
    {
        Console.WriteLine("\n== MdnsPacket ==");

        Check("PTR question for _osc._udp.local., id 0x1234, unicast-response bit",
              MdnsPacket.Query(0x1234, "_osc._udp.local."), ModQuery);
        Say(Same(MdnsPacket.Query(0x1234, "_osc._udp.local"), ModQuery), "the name without its trailing dot encodes the same");

        Say(MdnsPacket.TryParse(AppAnswer, AppAnswer.Length, out var id, out var records), "the app's answer parses");
        Say(id == 0x1234, $"the id is echoed back (got 0x{id:X4})");
        Say(records.Count == 3, $"three records: one answer and two additionals (got {records.Count}: {string.Join("; ", records)})");

        var ptr = records.Find(r => r.Type == MdnsPacket.TypePtr);
        Say(ptr != null && ptr.Name == "_osc._udp.local." && ptr.Target == "StayPutVR._osc._udp.local.",
            $"the PTR's compressed names are followed (got {ptr})");
        var srv = records.Find(r => r.Type == MdnsPacket.TypeSrv);
        Say(srv != null && srv.Name == "StayPutVR._osc._udp.local." && srv.Target == "DESKTOP-TEST.local." && srv.Port == 51234,
            $"the SRV carries the host and port (got {srv})");
        var a = records.Find(r => r.Type == MdnsPacket.TypeA);
        Say(a != null && a.Name == "DESKTOP-TEST.local." && a.Address.ToString() == "192.168.1.20", $"the A record carries the address (got {a})");

        Say(MdnsPacket.TryFindService(records, "StayPutVR", "_osc._udp.local.", out var port, out var host, out var address)
            && port == 51234 && host == "DESKTOP-TEST.local." && address != null && address.ToString() == "192.168.1.20",
            $"TryFindService finds StayPutVR at {host}:{port} = {address}");
        Say(MdnsPacket.TryFindService(records, "stayputvr", "_OSC._udp.local", out var port2, out _, out _) && port2 == 51234,
            "matching is case-insensitive and does not need the trailing dot");
        Say(!MdnsPacket.TryFindService(records, "VRChat", "_osc._udp.local.", out _, out _, out _), "another instance name is not matched");
        Say(!MdnsPacket.TryFindService(records, "StayPutVR", "_oscjson._tcp.local.", out _, out _, out _), "another service type is not matched");

        var renamed = Renamed(AppAnswer, "StayPutVR", "VRChatXYZ");
        Say(MdnsPacket.TryParse(renamed, renamed.Length, out _, out var r2)
            && !MdnsPacket.TryFindService(r2, "StayPutVR", "_osc._udp.local.", out _, out _, out _)
            && MdnsPacket.TryFindService(r2, "VRChatXYZ", "_osc._udp.local.", out var p3, out _, out _) && p3 == 51234,
            "the same answer from another app is parsed but not taken for StayPutVR");

        Say(!MdnsPacket.TryParse(ModQuery, ModQuery.Length, out _, out _), "a query is not accepted as a response");

        // Anything can arrive on a UDP socket; a cut-off packet must be refused, never thrown on.
        var threw = 0;
        var accepted = 0;
        for (var len = 0; len < AppAnswer.Length; len++)
        {
            try
            {
                if (MdnsPacket.TryParse(AppAnswer, len, out _, out var rr)
                    && MdnsPacket.TryFindService(rr, "StayPutVR", "_osc._udp.local.", out _, out _, out _)) accepted++;
            }
            catch (Exception e) { threw++; Console.WriteLine($"      len {len} threw {e.GetType().Name}"); }
        }
        Say(threw == 0 && accepted == 0, $"every truncation of the answer (0..{AppAnswer.Length - 1} bytes) is refused without throwing ({threw} threw, {accepted} accepted)");
    }

    // ---- Discovery: the thread, against a fake app on loopback ----------------------------
    sealed class FakeApp : IDisposable
    {
        private readonly UdpClient _sock;
        private readonly Thread _thread;
        private volatile bool _running = true;
        public volatile bool Answer = true;
        public volatile byte[] Reply;
        public readonly int Port;
        public int Seen;

        public FakeApp(byte[] reply)
        {
            Reply = reply;
            _sock = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            _sock.Client.ReceiveTimeout = 200;
            Port = ((IPEndPoint)_sock.Client.LocalEndPoint).Port;
            _thread = new Thread(Run) { IsBackground = true };
            _thread.Start();
        }

        private void Run()
        {
            while (_running)
            {
                var from = new IPEndPoint(IPAddress.Any, 0);
                byte[] q;
                try { q = _sock.Receive(ref from); } catch (SocketException) { continue; }
                Seen++;
                if (!Answer || q.Length < 2) continue;
                // Legacy unicast: straight back to the asker's own port, with its id.
                var reply = WithId(Reply, (ushort)((q[0] << 8) | q[1]));
                _sock.Send(reply, reply.Length, from);
            }
        }

        public void Dispose()
        {
            _running = false;
            _thread.Join(1000);
            _sock.Dispose();
        }
    }

    static bool WaitFor(Func<bool> condition, int millis)
    {
        var until = DateTime.UtcNow.AddMilliseconds(millis);
        while (DateTime.UtcNow < until)
        {
            Discovery.Pump();
            if (condition()) return true;
            Thread.Sleep(50);
        }
        Discovery.Pump();
        return condition();
    }

    static int LogCount(string fragment) => StayPutVR.Logger.Lines.FindAll(l => l.Contains(fragment)).Count;

    static void Finder()
    {
        Console.WriteLine("\n== Discovery ==");
        Discovery.SearchIntervalSeconds = 0.3;
        Discovery.RefreshIntervalSeconds = 0.3;
        Discovery.LostAfterSeconds = 1.0;
        Discovery.ReplyWaitMillis = 300;

        using (var app = new FakeApp(AppAnswer))
        {
            Discovery.QueryTarget = new IPEndPoint(IPAddress.Loopback, app.Port);
            var (h0, p0) = Discovery.Target("127.0.0.1", 9001);
            Say(h0 == "127.0.0.1" && p0 == 9001, "before anything answers, Target is the fallback");
            Say(Discovery.Describe().StartsWith("Port setting"), $"and the panel says so (\"{Discovery.Describe()}\")");

            Discovery.Start();
            Say(WaitFor(() => Discovery.Endpoint != null, 3000), $"the app is found within 3 s ({Discovery.Stats()})");
            var ep = Discovery.Endpoint;
            Say(ep != null && IPAddress.IsLoopback(ep.Address) && ep.Port == 51234, $"an app on this machine is reached as loopback:51234 (got {ep})");
            var (h1, p1) = Discovery.Target("127.0.0.1", 9001);
            Say(h1 == "127.0.0.1" && p1 == 51234, $"Target is now the advertised port ({h1}:{p1})");
            Say(Discovery.Describe() == "via OSC Query", $"the panel says via OSC Query (\"{Discovery.Describe()}\")");
            Say(LogCount("the StayPutVR app is at 127.0.0.1:51234") == 1, "the arrival was logged, once");
            Thread.Sleep(800);
            Say(LogCount("the StayPutVR app is at 127.0.0.1:51234") == 1, "and repeated answers do not log again");
            Say(app.Seen >= 2, $"the question is repeated while the app is known ({app.Seen} seen)");

            // The app goes quiet: after LostAfterSeconds the Port setting takes over.
            app.Answer = false;
            Say(WaitFor(() => Discovery.Endpoint == null, 4000), "after the app stops answering, the endpoint is dropped");
            var (h2, p2) = Discovery.Target("127.0.0.1", 9001);
            Say(h2 == "127.0.0.1" && p2 == 9001, "Target is the fallback again");
            Say(LogCount("no answer from the StayPutVR app") == 1, "the loss was logged, once");
            Say(Discovery.Describe().Contains("stopped answering"), $"the panel says the app stopped answering (\"{Discovery.Describe()}\")");

            // It comes back on another port, as a restarted app does.
            app.Reply = WithPort(AppAnswer, 51235);
            app.Answer = true;
            Say(WaitFor(() => Discovery.Endpoint != null && Discovery.Endpoint.Port == 51235, 3000), $"the app back on another port is picked up ({Discovery.Endpoint})");
            Say(LogCount("the StayPutVR app is at 127.0.0.1:51235") == 1, "the return was logged");

            // And moves without going quiet first.
            app.Reply = WithPort(AppAnswer, 51236);
            Say(WaitFor(() => Discovery.Endpoint != null && Discovery.Endpoint.Port == 51236, 3000), $"a port change is picked up ({Discovery.Endpoint})");
            Say(LogCount("moved to 127.0.0.1:51236") == 1, "the move was logged");

            Discovery.Stop();
            Say(!Discovery.Running && Discovery.Endpoint == null, "Stop clears the endpoint");
        }

        // Another OSC app answering the same question is not taken for StayPutVR.
        using (var other = new FakeApp(Renamed(AppAnswer, "StayPutVR", "VRChatXYZ")))
        {
            Discovery.QueryTarget = new IPEndPoint(IPAddress.Loopback, other.Port);
            Discovery.Start();
            var found = WaitFor(() => Discovery.Endpoint != null, 1500);
            Say(!found && other.Seen > 0, $"an answer for another instance name is ignored ({other.Seen} question(s) seen, {Discovery.Answers} taken)");
            Discovery.Stop();
        }

        // Nothing listening at all: no answer, no error, still the fallback.
        Discovery.QuietQuestions = 3;
        Discovery.QueryTarget = new IPEndPoint(IPAddress.Loopback, 19004);
        Discovery.Start();
        Thread.Sleep(1000);
        Discovery.Pump();
        Say(Discovery.Endpoint == null && Discovery.LastError.Length == 0, $"a dead target is silence, not an error ({Discovery.Stats()})");
        // Silence long enough reads as an app older than 1.5.2 (or OSC Query off), said once.
        Say(WaitFor(() => Discovery.NeverAnswered, 4000), $"after {Discovery.QuietQuestions} unanswered questions NeverAnswered is set ({Discovery.Stats()})");
        Thread.Sleep(800);
        Discovery.Pump();
        Say(LogCount("older than 1.5.2") == 1, "the old-app warning is logged, once");
        Discovery.Stop();
        Say(!Discovery.NeverAnswered, "Stop clears it");

        // An app that answered once and went quiet is not an old app.
        using (var app = new FakeApp(AppAnswer))
        {
            Discovery.QueryTarget = new IPEndPoint(IPAddress.Loopback, app.Port);
            Discovery.Start();
            WaitFor(() => Discovery.Endpoint != null, 3000);
            app.Answer = false;
            Thread.Sleep(2500);
            Discovery.Pump();
            Say(!Discovery.NeverAnswered && LogCount("older than 1.5.2") == 1, $"an app that has answered never triggers the warning ({Discovery.Stats()})");
            Discovery.Stop();
        }
    }

    // ---- Severity: how hard a hit shocks ---------------------------------------------------
    static void Hurt()
    {
        Console.WriteLine("\n== Severity ==");
        const float curve = 0.5f, fallFloor = 0.5f;
        float V(float fraction, float remaining, string type = "Melee", bool downed = false) =>
            Severity.Compute(fraction, remaining, type, downed, curve, fallFloor);
        bool Near(float a, float b) => Math.Abs(a - b) < 0.005f;

        var chip = V(0.10f, 0.90f);
        var lowChip = V(0.10f, 0.10f);
        var half = V(0.50f, 0.50f);
        var fatal = V(0.20f, 0f, downed: true);
        Say(Near(chip, 0.32f), $"10% at full health -> {chip:0.00} (share 0.10 ^ 0.5)");
        Say(Near(lowChip, 0.71f), $"10% with 20% left -> {lowChip:0.00} (share 0.50 ^ 0.5)");
        Say(Near(half, 0.71f), $"50% at full health -> {half:0.00}, the same as 10% at 20%");
        Say(chip < lowChip && lowChip < fatal, "the ordering is chip < low chip < fatal");
        Say(Near(fatal, 1f), $"the killing blow is 1 ({fatal:0.00})");
        Say(Near(V(1f, 0f), 1f), "taking the whole bar is 1 even when not flagged downed");
        Say(Near(Severity.Share(0.10f, 0.90f), 0.10f) && Near(Severity.Share(0.10f, 0.10f), 0.50f), "Share is damage over what you had");

        var fallSmall = V(0.05f, 0.95f, "Fall");
        var fallBig = V(0.80f, 0.20f, "Fall");
        Say(Near(fallSmall, half), $"a small fall reads as the floor, 0.5 share -> {fallSmall:0.00}");
        Say(fallBig > fallSmall, $"a big fall still reads bigger ({fallBig:0.00})");
        Say(Near(V(0.05f, 0.95f, "fall"), fallSmall), "the type match is case-insensitive");

        Say(Near(Severity.Compute(0.10f, 0.90f, "Melee", false, 1f, 0.5f), 0.10f), "curve 1 is linear");
        Say(Near(Severity.Compute(0.10f, 0.90f, "Melee", false, 0f, 0.5f), 0.10f), "a curve of 0 is treated as 1, not as 'everything is max'");
        Say(V(0f, 1f) == Severity.Least, $"a zero-damage hit sends the least, not zero ({Severity.Least})");
        Say(Near(V(0f, 0f), 1f), "damage into an empty bar is 1, not a division by zero");

        var mono = true;
        var last = 0f;
        for (var f = 0.01f; f <= 1f; f += 0.01f)
        {
            var v = V(f, 1f - f);
            if (v < last) mono = false;
            last = v;
            if (v < Severity.Least || v > 1f) mono = false;
        }
        Say(mono, "from a full bar, harder hits never shock less, and every value is within [Least, 1]");
    }

    // ---- HealStrength: how strong a syringe's vibration is ----------------------------------
    static void HealVibe()
    {
        Console.WriteLine("\n== Heal strength ==");
        bool Near(float a, float b) => Math.Abs(a - b) < 0.005f;
        Say(Near(HealStrength.Compute(50f, 100f), 0.71f), $"half the bar -> {HealStrength.Compute(50f, 100f):0.00}");
        Say(Near(HealStrength.Compute(10f, 100f), 0.32f), $"a tenth -> {HealStrength.Compute(10f, 100f):0.00}");
        Say(HealStrength.Compute(2f, 100f) == HealStrength.Floor, $"a small top-up is still felt: the floor {HealStrength.Floor}");
        Say(HealStrength.Compute(500f, 100f) == 1f, "more than the bar is 1");
        Say(HealStrength.Compute(10f, 0f) == HealStrength.Floor && HealStrength.Compute(0f, 100f) == HealStrength.Floor, "unknown max or nothing healed sends the floor, never zero");
        Say(HealStrength.Compute(float.NaN, 100f) == HealStrength.Floor, "NaN sends the floor");
        var mono = true; var last = 0f;
        for (var h = 1f; h <= 100f; h += 1f) { var v = HealStrength.Compute(h, 100f); if (v < last || v < HealStrength.Floor || v > 1f) mono = false; last = v; }
        Say(mono, "a bigger heal never vibrates less, and every value is within [Floor, 1]");
    }

    // ---- DamageSource: who dealt the hit ----------------------------------------------------
    static void Dealers()
    {
        Console.WriteLine("\n== Damage source ==");
        Func<uint, bool> players = id => id == 2 || id == 3;
        Func<uint, bool> enemies = id => id >= 100 && id < 200;
        Say(DamageSource.Classify(0, 2, players, enemies) == Dealer.None, "id 0 is nobody");
        Say(DamageSource.Classify(1, 2, players, enemies) == Dealer.Environment, "id 1 is the environment");
        Say(DamageSource.Classify(2, 2, players, enemies) == Dealer.Self, "your own id is yourself, though it is also a player");
        Say(DamageSource.Classify(3, 2, players, enemies) == Dealer.Player, "another player's id is a player");
        Say(DamageSource.Classify(150, 2, players, enemies) == Dealer.Zombie, "an enemy id is a zombie");
        Say(DamageSource.Classify(999, 2, players, enemies) == Dealer.Unknown, "an id in neither list is unknown");
        Say(DamageSource.Classify(2, 0, players, enemies) == Dealer.Player, "with your own id unreadable, your id reads as a player (still not a zombie)");
        Say(DamageSource.Classify(150, 2, _ => throw new Exception("lookup"), enemies) == Dealer.Zombie, "a lookup that throws counts as no");
        Say(DamageSource.Classify(150, 2, null, null) == Dealer.Unknown, "no entity system: unknown");
        Say(DamageSource.Hold(Dealer.Zombie, false, 150) == null, "zombies: a zombie may shock");
        foreach (var d in new[] { Dealer.None, Dealer.Environment, Dealer.Self, Dealer.Player, Dealer.Unknown })
            Say(DamageSource.Hold(d, false, 77) is string w && w.StartsWith("not a zombie"), $"zombies: {d} is held back ({DamageSource.Hold(d, false, 77)})");
        Say(DamageSource.Hold(Dealer.Unknown, false, 77).Contains("77"), "an unknown dealer's id is in the reason, so it can be learned from the log");
        foreach (var d in new[] { Dealer.None, Dealer.Environment, Dealer.Self, Dealer.Player, Dealer.Unknown, Dealer.Zombie })
            Say(DamageSource.Hold(d, true, 77) == null, $"sources = all: {d} may shock");
    }

    // ---- PolicyCore: the arm switch, the limits, one shock per down --------------------------
    static void Policy()
    {
        Console.WriteLine("\n== Policy ==");
        var p = new PolicyCore { CooldownSeconds = 2f, MaxPerMinute = 15 };
        var t = 100.0;
        PolicyCore.Verdict Hit(double at, bool killed = false, bool downed = false, string src = null)
        {
            var v = p.Hit(at, 0.1f, killed ? 0f : 0.5f, killed, downed, src);
            if (v.Fire) p.RecordShock(at, false);
            return v;
        }

        var d = Hit(t);
        Say(!d.Fire && d.Hold == "disarmed", $"disarmed: held ({d.Hold})");
        var dk = p.Hit(t, 1f, 0f, false, false, null);
        Say(!dk.Fire && dk.Hold == "disarmed", "disarmed: even a whole-bar hit is held");
        p.Armed = true;
        p.ClearDown();
        var a = Hit(t);
        Say(a.Fire && a.Magnitude > Severity.Least, $"armed: a zombie hit fires at {a.Magnitude:0.00}");
        var b = Hit(t + 1);
        Say(!b.Fire && b.Hold.StartsWith("cooldown"), $"1 s later: held ({b.Hold})");
        var c = Hit(t + 2.1);
        Say(c.Fire, "2.1 s later: fires");
        var s = p.Hit(t + 5, 0.1f, 0.5f, false, false, "not a zombie (another player, id 3)");
        Say(!s.Fire && s.Hold.Contains("another player"), $"a non-zombie: held ({s.Hold})");

        // Ceiling: 15 a minute.
        var q = new PolicyCore { Armed = true, CooldownSeconds = 0f, MaxPerMinute = 15 };
        var fired = 0;
        for (var i = 0; i < 30; i++) { var v = q.Hit(i * 1.0, 0.1f, 0.5f, false, false, null); if (v.Fire) { fired++; q.RecordShock(i, false); } }
        Say(fired == 15, $"30 hits in 30 s with no cooldown: {fired} fire (ceiling 15)");
        var lethal = q.Hit(31, 0.5f, 0f, true, false, null);
        Say(lethal.Fire && lethal.Lethal && lethal.PastLimits && lethal.Magnitude == 1f, "over the ceiling, the hit that downs you still fires, at 1, past the limits");
        q.RecordShock(31, false);
        var after = q.Hit(31.5, 0.1f, 0f, false, false, null);
        Say(!after.Fire && after.Hold.StartsWith("already down"), $"a hit while down: held ({after.Hold})");
        var second = q.Hit(40, 0.1f, 0f, true, false, null);
        Say(!second.Fire && !second.Lethal && second.Hold.StartsWith("already down"), "a second 'killed' hit while down is not a second death");
        q.Tick(43, true);
        Say(q.Down, "still down while the game says IsDowned");
        q.Tick(50, false);
        Say(!q.Down, "up again once the game clears IsDowned (and at least 5 s passed)");
        var flagged = q.Hit(100, 0.1f, 0.5f, false, true, null);
        Say(!flagged.Fire && flagged.Hold.StartsWith("already down"), "a hit while the game's IsDowned is set is held even without a downing hit seen");
        var killedNotZombie = new PolicyCore { Armed = true };
        var fall = killedNotZombie.Hit(1, 1f, 0f, true, false, "not a zombie (the environment: a fall or a hazard)");
        Say(!fall.Fire && fall.Lethal && killedNotZombie.Down, "a downing fall is held (not a zombie) but still counts as the down");
        var bitten = killedNotZombie.Bite(2, true);
        Say(!bitten.Fire && bitten.Hold == "you are down", "and a bite while down is held");

        // Ceiling off.
        var free = new PolicyCore { Armed = true, CooldownSeconds = 0f, MaxPerMinute = 0 };
        var n = 0;
        for (var i = 0; i < 40; i++) { var v = free.Hit(i * 0.5, 0.1f, 0.5f, false, false, null); if (v.Fire) { n++; free.RecordShock(i * 0.5, false); } }
        Say(n == 40, "max_per_minute 0 and cooldown 0: every hit fires");

        // Bites.
        var bp = new PolicyCore { Armed = true, CooldownSeconds = 2f, MaxPerMinute = 15 };
        Say(!bp.Bite(0, false).Fire && bp.Bite(0, false).Hold == "bite_victim is off", "bite_victim off: a bite is held");
        var bv = bp.Bite(0, true);
        Say(bv.Fire && bv.Magnitude == 1f, "a bite fires at 1");
        bp.RecordShock(0, true);
        Say(bp.Bite(1, true).Hold.StartsWith("cooldown"), "a bite inside the shock cooldown is held");
        var bites = 1;
        for (var i = 1; i < 20; i++) { var v = bp.Bite(i * 3.0, true); if (v.Fire) { bites++; bp.RecordShock(i * 3.0, true); } }
        Say(bites == PolicyCore.BiteMaxPerMinute, $"a bite every 3 s for a minute: {bites} fire (bite ceiling {PolicyCore.BiteMaxPerMinute} a minute)");
        Say(bp.Bite(200, true).Fire, "a minute later bites fire again");
        var dis = new PolicyCore();
        Say(dis.Bite(0, true).Hold == "disarmed", "disarmed: a bite is held");

        // Heals: their own rule, never the shock limits.
        var hp = new PolicyCore { Armed = true, CooldownSeconds = 2f, MaxPerMinute = 1 };
        hp.RecordShock(0, false);
        var h1 = hp.Heal(0.5, 50f, 100f, true, false);
        Say(h1.Fire && Math.Abs(h1.Magnitude - 0.71f) < 0.01f, $"a syringe right after a shock and over the shock ceiling still vibrates ({h1.Magnitude:0.00})");
        hp.RecordVibrate(0.5);
        Say(!hp.Heal(1.0, 50f, 100f, true, false).Fire, "a second heal within 1 s is held");
        Say(hp.Heal(1.6, 50f, 100f, true, false).Fire, "after 1 s it vibrates again");
        Say(hp.ShocksThisMinute(1.6) == 1 && hp.LastShockAt == 0, "vibrations never count as shocks");
        var hv = hp.Heal(0.6, 50f, 100f, true, false);
        hp.RecordVibrate(0.6);
        var shockAfter = hp.Hit(2.5, 0.1f, 0.5f, false, false, null);
        Say(!shockAfter.Hold?.StartsWith("cooldown") ?? true, "a shock is not delayed by a vibration (only by the last shock)");
        Say(hp.Heal(5, 50f, 100f, false, false).Hold == "heal_vibrate is off", "heal_vibrate off: held");
        Say(new PolicyCore().Heal(5, 50f, 100f, true, false).Hold == "disarmed", "disarmed: held");
        Say(hp.Heal(9, 50f, 100f, true, true).Hold.StartsWith("you are down"), "while down (a revive): held");
    }

    // ---- Bite wire format and consent ---------------------------------------------------------
    static void BiteConsent()
    {
        Console.WriteLine("\n== Bite messages and consent ==");
        Say(BiteWire.Read(BiteWire.Presence(true), out var acc, out _) == BiteWire.Kind.Presence && acc, "presence 'yes' round trip");
        Say(BiteWire.Read(BiteWire.Presence(false), out acc, out _) == BiteWire.Kind.Presence && !acc, "presence 'no' round trip");
        Say(BiteWire.Read(BiteWire.Bite(0xBEEF), out _, out var seq) == BiteWire.Kind.Bite && seq == 0xBEEF, "bite round trip");
        var bad = 0;
        foreach (var m in new[] { null, new byte[0], new byte[] { (byte)'S', 1 }, new byte[] { (byte)'X', 1, (byte)'B', 0, 0 }, new byte[] { (byte)'S', 2, (byte)'B', 0, 0 },
                                  new byte[] { (byte)'S', 1, (byte)'P', 2 }, new byte[] { (byte)'S', 1, (byte)'B', 0 }, new byte[] { (byte)'S', 1, (byte)'B', 0, 0, 0 }, new byte[] { (byte)'S', 1, (byte)'Q', 0 } })
            if (BiteWire.Read(m, out _, out _) != BiteWire.Kind.Bad) bad++;
        Say(bad == 0, "malformed, foreign, future-format and wrong-length messages are refused");
        var rng = new Random(5); var fuzz = 0;
        for (var i = 0; i < 100000; i++) { var b = new byte[rng.Next(0, 70)]; rng.NextBytes(b); try { BiteWire.Read(b, out _, out _); } catch { fuzz++; } }
        Say(fuzz == 0, "100,000 random messages never throw");

        var r = new BiteRoster();
        var present = new List<int>();
        Say(!r.Refresh(present, true, 0, out _), "nobody with the mod here: no presence goes out");
        present.Add(7);
        Say(r.Refresh(present, true, 1, out var why) && why.StartsWith("first"), $"a player with the mod appears: our presence goes out ({why})");
        r.Advertised(true, 1);
        Say(!r.Refresh(present, true, 2, out _), "then nothing until something changes");
        Say(r.Refresh(present, false, 3, out why) && why.Contains("no longer"), $"disarming (or bite_victim off) sends at once ({why})");
        r.Advertised(false, 3);
        present.Add(8);
        Say(r.Refresh(present, false, 4, out why) && why == "a player joined", "a new player gets it at once");
        r.Advertised(false, 4);
        Say(r.Refresh(present, false, 4 + BiteRoster.HeartbeatSeconds, out why) && why == "heartbeat", "and every ten seconds, since the channel can drop packets");
        r.Advertised(false, 14);

        Say(!r.Accepts(7, 5), "a player who never sent a presence is not bitable");
        r.OnPresence(7, true, 5);
        Say(r.Accepts(7, 6) && r.Bitable(6) == 1, "after their 'yes' they are");
        r.OnPresence(7, false, 7);
        Say(!r.Accepts(7, 8), "after their 'no' they are not");
        r.OnPresence(7, true, 9);
        Say(!r.Accepts(7, 9 + BiteRoster.ExpireSeconds + 1), "a 'yes' that went quiet for 35 s expires (fail closed)");
        r.OnPresence(8, true, 10);
        present.Remove(8);
        r.Refresh(present, false, 11, out _);
        Say(!r.Accepts(8, 11), "a player who left the session (no longer an extension peer) is dropped at once");
        r.Clear();
        Say(r.Bitable(12) == 0 && r.Peers.Count == 0, "a scene change clears the roster");
    }

    // ---- The chomp and the reach --------------------------------------------------------------
    static void Chomps()
    {
        Console.WriteLine("\n== Chomp and reach ==");
        int Run(params (double t, float v)[] frames) { var c = new ChompDetector(); var n = 0; foreach (var (t, v) in frames) if (c.Feed(t, v)) n++; return n; }
        Say(Run((0, 0f), (0.1, 0.8f), (0.3, 0.8f), (0.35, 0.4f), (0.45, 0.05f)) == 1, "open, hold 0.25 s, snap shut in 0.1 s: one chomp");
        Say(Run((0, 0f), (0.1, 0.8f), (0.12, 0.4f), (0.2, 0.05f)) == 0, "a twitch (open 0.02 s) is not a chomp");
        Say(Run((0, 0f), (0.1, 0.8f), (2.0, 0.8f), (2.05, 0.4f), (2.1, 0.0f)) == 0, "a yawn (open 1.9 s) is not a chomp");
        Say(Run((0, 0f), (0.1, 0.8f), (0.4, 0.4f), (0.5, 0.3f), (0.7, 0.2f), (0.8, 0.05f)) == 0, "a slow close (0.4 s) is not a chomp");
        Say(Run((0, 0f), (0.1, 0.4f), (0.3, 0.5f), (0.4, 0.0f)) == 0, "talking under the open threshold is not a chomp");
        Say(Run((0, 0f), (0.1, 0.8f), (0.3, 0.8f), (0.33, 0.3f), (0.36, 0.0f), (0.5, 0.8f), (0.7, 0.8f), (0.73, 0.3f), (0.76, 0.0f), (1.3, 0.8f), (1.5, 0.8f), (1.53, 0.3f), (1.56, 0.0f)) == 2, "two chomps 0.4 s apart count once (0.6 s gap), a third later counts");

        float flat;
        Say(BiteReach.Test(0, 1.6f, 0, 0, 1, 0, 1.5f, 0.3f, out flat) == null, "a head 0.3 m in front, 0.1 m lower: in reach");
        Say(BiteReach.Test(0, 1.6f, 0, 0, 1, 0, 1.5f, 0.6f, out flat) is string far && far.Contains("away"), "0.6 m away: out of reach");
        Say(BiteReach.Test(0, 1.6f, 0, 0, 1, 0, 1.0f, 0.2f, out flat) is string low && low.Contains("below"), "0.6 m lower: out of the window");
        Say(BiteReach.Test(0, 1.6f, 0, 0, 1, 0, 1.6f, -0.3f, out flat) is string behind && behind.Contains("gaze"), "behind you: not facing");
        Say(BiteReach.Test(0, 1.6f, 0, 0, 1, 0.05f, 1.6f, -0.05f, out flat) == null, "touching your face (under 0.12 m): facing is not checked");
        Say(BiteReach.Test(0, 1.6f, 0, 0, 1, float.NaN, 1.6f, 0f, out flat) != null, "NaN is out of reach");
    }

    static void Main()
    {
        Encoder();
        Sender();
        Mdns();
        Finder();
        Hurt();
        HealVibe();
        Dealers();
        Policy();
        BiteConsent();
        Chomps();
        Console.WriteLine(fails == 0 ? "\nALL PASS" : $"\n{fails} FAILURE(S)");
        Environment.Exit(fails == 0 ? 0 : 1);
    }
}
