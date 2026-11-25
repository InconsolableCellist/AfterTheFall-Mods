using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using CustomAvatars.Face;

namespace AtfFaceTest
{
    /// <summary>
    /// Checks the OSC parser on hand-built messages and bundles, on every truncation and on
    /// random corruption; the parameter-to-shape mapping (raw, combined and eye parameters, the
    /// three address prefixes); the classification of incoming names; and the loopback socket:
    /// a datagram sent to 127.0.0.1 reaches the face state, a second bind of the same port is
    /// refused as taken, and Dispose returns at once.
    /// </summary>
    public static class Program
    {
        private static int _failed, _passed;

        private static void Check(bool ok, string what)
        {
            if (ok) _passed++; else _failed++;
            Console.WriteLine($"{(ok ? "pass" : "FAIL")}  {what}");
        }

        private static bool Near(float a, float b) => Math.Abs(a - b) < 1e-4f;

        // A small OSC writer, independent of the parser under test.
        private static void Str(List<byte> o, string s)
        {
            o.AddRange(Encoding.ASCII.GetBytes(s));
            o.Add(0);
            while (o.Count % 4 != 0) o.Add(0);
        }

        private static void Int(List<byte> o, int v) { o.Add((byte)(v >> 24)); o.Add((byte)(v >> 16)); o.Add((byte)(v >> 8)); o.Add((byte)v); }

        private static byte[] Msg(string address, string tags, params object[] args)
        {
            var o = new List<byte>();
            Str(o, address);
            Str(o, "," + tags);
            foreach (var a in args)
            {
                switch (a)
                {
                    case float f: Int(o, BitConverter.SingleToInt32Bits(f)); break;
                    case int i: Int(o, i); break;
                    case string s: Str(o, s); break;
                    case double d: { var bits = BitConverter.DoubleToInt64Bits(d); Int(o, (int)(bits >> 32)); Int(o, (int)bits); break; }
                    case byte[] blob: Int(o, blob.Length); o.AddRange(blob); while (o.Count % 4 != 0) o.Add(0); break;
                }
            }
            return o.ToArray();
        }

        private static byte[] Bundle(params byte[][] elements)
        {
            var o = new List<byte>();
            Str(o, "#bundle");
            Int(o, 0); Int(o, 1);   // timetag "immediately"
            foreach (var e in elements) { Int(o, e.Length); o.AddRange(e); }
            return o.ToArray();
        }

        private static List<OscParser.Message> Parse(byte[] d)
        {
            var list = new List<OscParser.Message>();
            OscParser.Parse(d, d.Length, list);
            return list;
        }

        public static int Main()
        {
            Osc();
            Mapping();
            Classification();
            Socket();
            Console.WriteLine();
            Console.WriteLine($"{_passed} passed, {_failed} failed");
            return _failed == 0 ? 0 : 1;
        }

        private static void Osc()
        {
            var m = Parse(Msg("/avatar/parameters/v2/JawOpen", "f", 0.25f));
            Check(m.Count == 1 && m[0].Address == "/avatar/parameters/v2/JawOpen" && m[0].HasFloat && Near(m[0].Float, 0.25f), "float message");

            m = Parse(Msg("/avatar/parameters/v2/MouthX", "f", -0.5f));
            Check(m.Count == 1 && Near(m[0].Float, -0.5f), "negative float (big-endian)");

            m = Parse(Msg("/a/i", "i", 3));
            Check(m.Count == 1 && m[0].HasFloat && Near(m[0].Float, 3f), "int message reads as a float");

            m = Parse(Msg("/a/t", "T"));
            Check(m.Count == 1 && m[0].HasBool && m[0].Bool && !m[0].HasFloat, "T message");
            m = Parse(Msg("/a/f", "F"));
            Check(m.Count == 1 && m[0].HasBool && !m[0].Bool, "F message");

            m = Parse(Msg("/a/sf", "sdbf", "name", 1.5, new byte[] { 1, 2, 3, 4, 5 }, 0.75f));
            Check(m.Count == 1 && m[0].HasFloat && Near(m[0].Float, 0.75f), "string, double and blob before the float are skipped");

            var bundle = Bundle(Msg("/avatar/parameters/v2/JawOpen", "f", 0.1f),
                                Bundle(Msg("/avatar/parameters/v2/EyeY", "f", -0.3f), Msg("/x", "T")));
            m = Parse(bundle);
            Check(m.Count == 3 && m[0].Address.EndsWith("JawOpen") && Near(m[1].Float, -0.3f) && m[2].HasBool, "bundle with a nested bundle");

            var built = OscParser.BuildBool("/vrcft/settings/forceRelevant", true);
            m = Parse(built);
            Check(built.Length % 4 == 0 && m.Count == 1 && m[0].Address == "/vrcft/settings/forceRelevant" && m[0].HasBool && m[0].Bool,
                  "BuildBool(forceRelevant, true) parses back");

            m = Parse(Msg("nope", "f", 1f));
            Check(m.Count == 0, "an address without a leading / is refused");

            // A blob whose size is negative or larger than the datagram ends the message.
            var bad = new List<byte>(); Str(bad, "/b"); Str(bad, ",bf"); Int(bad, -8); Int(bad, BitConverter.SingleToInt32Bits(1f));
            var threw = false;
            try { m = Parse(bad.ToArray()); } catch { threw = true; }
            Check(!threw && m.Count == 0, "negative blob size: no exception, no message");
            bad = new List<byte>(); Str(bad, "/b"); Str(bad, ",bf"); Int(bad, 1 << 30);
            threw = false;
            try { m = Parse(bad.ToArray()); } catch { threw = true; }
            Check(!threw && m.Count == 0, "oversized blob: no exception, no message");

            // Every truncation of the bundle, and 20,000 corrupted copies, never throw.
            threw = false;
            for (var n = 0; n <= bundle.Length && !threw; n++)
            {
                var cut = new byte[n];
                Array.Copy(bundle, cut, n);
                try { OscParser.Parse(cut, n, new List<OscParser.Message>()); } catch { threw = true; }
            }
            Check(!threw, $"all {bundle.Length + 1} truncations of the bundle parse without an exception");

            var rng = new Random(1234);
            threw = false;
            var exception = "";
            for (var k = 0; k < 20000 && !threw; k++)
            {
                var copy = (byte[])bundle.Clone();
                var flips = 1 + rng.Next(6);
                for (var f = 0; f < flips; f++) copy[rng.Next(copy.Length)] = (byte)rng.Next(256);
                try { OscParser.Parse(copy, copy.Length, new List<OscParser.Message>()); }
                catch (Exception e) { threw = true; exception = e.GetType().Name; }
            }
            Check(!threw, $"20,000 corrupted bundles parse without an exception{(threw ? $" (threw {exception})" : "")}");
        }

        private static FaceState State(params (string address, float value)[] values)
        {
            var s = new FaceState();
            foreach (var (a, v) in values) s.Set(a, v);
            return s;
        }

        private static float Read(FaceState s, string ue, out bool found)
        {
            found = FaceParams.TryRead(s, ue, 0.75f, out var v);
            return v;
        }

        private static void Mapping()
        {
            var s = State(("/avatar/parameters/v2/JawOpen", 0.4f));
            Check(Near(Read(s, "JawOpen", out var f), 0.4f) && f, "raw shape on /avatar/parameters/v2/");
            s = State(("/avatar/parameters/FT/v2/JawOpen", 0.3f));
            Check(Near(Read(s, "JawOpen", out f), 0.3f) && f, "raw shape on /avatar/parameters/FT/v2/");
            s = State(("/avatar/parameters/JawOpen", 0.2f));
            Check(Near(Read(s, "JawOpen", out f), 0.2f) && f, "raw shape on the bare prefix");
            s = State(("/avatar/parameters/v2/JawOpen", 0.4f), ("/avatar/parameters/FT/v2/JawOpen", 0.9f));
            Check(Near(Read(s, "JawOpen", out _), 0.4f), "v2 wins over FT/v2, as in the other mod");

            s = State();
            Check(Read(s, "JawOpen", out f) == 0f && !f, "nothing sent: 0 and not found");

            s = State(("/avatar/parameters/FT/v2/SmileFrownLeft", 0.6f));
            Check(Near(Read(s, "MouthCornerPullLeft", out f), 0.6f) && f && Near(Read(s, "MouthFrownLeft", out _), 0f), "SmileFrownLeft +0.6: smile 0.6, frown 0");
            s = State(("/avatar/parameters/FT/v2/SmileFrownLeft", -0.4f));
            Check(Near(Read(s, "MouthFrownLeft", out _), 0.4f) && Near(Read(s, "MouthCornerPullLeft", out _), 0f), "SmileFrownLeft -0.4: frown 0.4, smile 0");
            s = State(("/avatar/parameters/v2/MouthCornerPullLeft", 0.2f), ("/avatar/parameters/v2/SmileFrownLeft", 0.9f));
            Check(Near(Read(s, "MouthCornerPullLeft", out _), 0.2f), "a raw shape wins over its combined parameter");
            s = State(("/avatar/parameters/v2/JawX", -0.5f));
            Check(Near(Read(s, "JawLeft", out _), 0.5f) && Near(Read(s, "JawRight", out _), 0f), "JawX -0.5: JawLeft 0.5");
            s = State(("/avatar/parameters/v2/LipFunnel", 0.7f));
            Check(Near(Read(s, "LipFunnelLowerRight", out _), 0.7f), "LipFunnel (unsigned) feeds LipFunnelLowerRight");
            s = State(("/avatar/parameters/FT/v2/LipSuckLower", 0.175f), ("/avatar/parameters/FT/v2/MouthPress", 0.5f), ("/avatar/parameters/FT/v2/MouthDimple", 0.25f));
            Check(Near(Read(s, "LipSuckLowerLeft", out _), 0.175f) && Near(Read(s, "MouthPressRight", out _), 0.5f) && Near(Read(s, "MouthDimpleLeft", out _), 0.25f),
                  "the added combined parameters LipSuckLower, MouthPress, MouthDimple");

            s = State(("/avatar/parameters/v2/EyeLidLeft", 0.75f));
            Check(Near(Read(s, "EyeClosedLeft", out f), 0f) && f && Near(Read(s, "EyeWideLeft", out _), 0f), "EyeLid 0.75 (the open point): not closed, not wide");
            s = State(("/avatar/parameters/v2/EyeLidLeft", 0f));
            Check(Near(Read(s, "EyeClosedLeft", out _), 1f), "EyeLid 0: fully closed");
            s = State(("/avatar/parameters/v2/EyeLidLeft", 0.375f));
            Check(Near(Read(s, "EyeClosedLeft", out _), 0.5f), "EyeLid 0.375: half closed");
            s = State(("/avatar/parameters/v2/EyeLidRight", 1f));
            Check(Near(Read(s, "EyeWideRight", out _), 1f) && Near(Read(s, "EyeClosedRight", out _), 0f), "EyeLid 1: fully wide");
            Check(Near(FaceParams.Closure(0.5f, 1f), 0.5f) && Near(FaceParams.Widen(0.9f, 1f), 0f), "an open point of 1: no widening");

            s = State(("/avatar/parameters/v2/EyeLeftX", 0.5f), ("/avatar/parameters/v2/EyeRightX", -0.25f), ("/avatar/parameters/v2/EyeY", -0.6f));
            Check(Near(Read(s, "EyeLookOutLeft", out _), 0.5f) && Near(Read(s, "EyeLookInLeft", out _), 0f), "EyeLeftX +0.5: EyeLookOutLeft 0.5 (the other mod's halves)");
            Check(Near(Read(s, "EyeLookOutRight", out _), 0.25f) && Near(Read(s, "EyeLookInRight", out _), 0f), "EyeRightX -0.25: EyeLookOutRight 0.25");
            Check(Near(Read(s, "EyeLookDownLeft", out _), 0.6f) && Near(Read(s, "EyeLookUpRight", out _), 0f), "EyeY -0.6: both eyes look down 0.6");

            s = State(("/avatar/parameters/v2/JawOpen", 3f));
            Check(Near(Read(s, "JawOpen", out _), 3f), "a raw value is returned as sent (the driver clamps it)");
            Check(FaceParams.Clamp01(float.NaN) == 0f && FaceParams.Clamp01(2f) == 1f && FaceParams.Clamp01(-1f) == 0f, "Clamp01 handles NaN and both ends");

            var allCanonical = true;
            foreach (var k in FaceParams.Combined.Keys) if (UEShapes.IdOf(k) < 0) { allCanonical = false; Console.WriteLine($"      not a UE shape: {k}"); }
            Check(allCanonical, "every shape in the combined table is a Unified Expressions shape");
        }

        private static void Classification()
        {
            var read = FaceParams.ParametersRead(new[] { "MouthCornerPullLeft", "JawOpen", "EyeClosedLeft", "EyeLookUpLeft" }, false);
            FaceParams.Kind K(string a, out string n) => FaceParams.Classify(a, read, out n);

            Check(K("/avatar/parameters/FT/v2/SmileFrownLeft", out var n) == FaceParams.Kind.Used && n == "SmileFrownLeft", "SmileFrownLeft is read through MouthCornerPullLeft");
            Check(K("/avatar/parameters/v2/JawOpen", out _) == FaceParams.Kind.Used, "JawOpen is read");
            Check(K("/avatar/parameters/v2/EyeLidLeft", out _) == FaceParams.Kind.Used, "EyeLidLeft is read through EyeClosedLeft");
            Check(K("/avatar/parameters/v2/EyeY", out _) == FaceParams.Kind.Used, "EyeY is read through EyeLookUpLeft");
            Check(K("/avatar/parameters/v2/EyeLidRight", out n) == FaceParams.Kind.Lacking && n == "EyeLidRight", "EyeLidRight: the avatar lacks it");
            Check(K("/avatar/parameters/FT/v2/TongueOut", out _) == FaceParams.Kind.Lacking, "TongueOut: the avatar lacks it");
            Check(K("/avatar/parameters/FT/v2/MouthPress", out _) == FaceParams.Kind.Lacking, "MouthPress (combined): the avatar lacks it");
            Check(K("/avatar/parameters/FT/v2/JawOpen1", out n) == FaceParams.Kind.Binary && n == "JawOpen", "JawOpen1 is a binary bit of JawOpen");
            Check(K("/avatar/parameters/FT/v2/MouthXNegative", out n) == FaceParams.Kind.Binary && n == "MouthX", "MouthXNegative is a binary bit of MouthX");
            Check(K("/avatar/parameters/FT/v2/MouthX8", out _) == FaceParams.Kind.Binary, "MouthX8 is a binary bit");
            Check(K("/avatar/parameters/v2/EyeTrackingActive", out _) == FaceParams.Kind.Other, "EyeTrackingActive is not a face shape");
            Check(K("/tracking/eye/LeftRightPitchYaw", out _) == FaceParams.Kind.NotAParameter, "/tracking/eye/... is not an avatar parameter");
            Check(K("/avatar/parameters/v2/EyeLeftX", out _) == FaceParams.Kind.Lacking, "EyeLeftX without eye bones or EyeLook*Left shapes: lacking");
            var withBones = FaceParams.ParametersRead(new[] { "JawOpen" }, true);
            Check(FaceParams.Classify("/avatar/parameters/v2/EyeLeftX", withBones, out _) == FaceParams.Kind.Used
                  && FaceParams.Classify("/avatar/parameters/v2/EyeRightX", withBones, out _) == FaceParams.Kind.Used, "eye bones read EyeLeftX and EyeRightX");
            Check(FaceParams.BaseName("/avatar/parameters/FT/v2/JawOpen") == "JawOpen" && FaceParams.BaseName("/avatar/parameters/v2/JawOpen") == "JawOpen"
                  && FaceParams.BaseName("/avatar/parameters/JawOpen") == "JawOpen" && FaceParams.BaseName("/other") == null, "BaseName strips each prefix");
        }

        private static int FreePort()
        {
            var l = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var p = ((IPEndPoint)l.Client.LocalEndPoint).Port;
            l.Close();
            return p;
        }

        private static void Socket()
        {
            var port = FreePort();
            var vrcft = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));   // stands in for VRCFaceTracking's OSCInPort
            vrcft.Client.ReceiveTimeout = 2000;
            var vrcftPort = ((IPEndPoint)vrcft.Client.LocalEndPoint).Port;

            var bridge = new VrcftBridge(port, vrcftPort);
            var ok = bridge.Start(out var error, out var taken);
            Check(ok, $"bridge binds 127.0.0.1:{port}{(ok ? "" : $" ({error})")}");
            if (!ok) return;

            using (var sender = new UdpClient())
            {
                var packet = Bundle(Msg("/avatar/parameters/v2/JawOpen", "f", 0.5f), Msg("/avatar/parameters/v2/EyeY", "f", -0.2f));
                sender.Send(packet, packet.Length, new IPEndPoint(IPAddress.Loopback, port));
                sender.Send(new byte[] { 1, 2, 3 }, 3, new IPEndPoint(IPAddress.Loopback, port));
            }
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline && (bridge.Datagrams < 2 || bridge.State.Count < 2)) Thread.Sleep(10);
            Check(bridge.State.TryGet("/avatar/parameters/v2/JawOpen", out var jaw) && Near(jaw, 0.5f) && bridge.State.TryGet("/avatar/parameters/v2/EyeY", out var y) && Near(y, -0.2f),
                  "a bundle sent to 127.0.0.1 reaches the face state");
            Check(bridge.Datagrams == 2 && bridge.EmptyDatagrams == 1 && bridge.Errors == 0, $"datagrams counted: {bridge.Datagrams} in all, {bridge.EmptyDatagrams} without a message, {bridge.Errors} errors");
            Check(bridge.State.SecondsSinceLastMessage >= 0 && bridge.State.SecondsSinceLastMessage < 3, "the last arrival time is recorded");

            var sendError = bridge.SendForceRelevant();
            var from = new IPEndPoint(IPAddress.Any, 0);
            byte[] got = null;
            try { got = vrcft.Receive(ref from); } catch { }
            var parsed = got != null ? Parse(got) : new List<OscParser.Message>();
            Check(sendError == null && parsed.Count == 1 && parsed[0].Address == "/vrcft/settings/forceRelevant" && parsed[0].Bool,
                  "forceRelevant reaches the VRCFaceTracking port");
            Check(from.Address.Equals(IPAddress.Loopback) && from.Port == port, $"forceRelevant comes from the listening socket, 127.0.0.1:{port} (seen {from})");

            // Nobody listens on the VRCFaceTracking port any more: Windows would report a
            // connection reset on the next receive. The thread must survive it.
            vrcft.Close();
            bridge.SendForceRelevant();
            Thread.Sleep(100);
            using (var sender = new UdpClient())
            {
                var packet = Msg("/avatar/parameters/v2/JawOpen", "f", 0.8f);
                sender.Send(packet, packet.Length, new IPEndPoint(IPAddress.Loopback, port));
            }
            deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline && !(bridge.State.TryGet("/avatar/parameters/v2/JawOpen", out jaw) && Near(jaw, 0.8f))) Thread.Sleep(10);
            Check(Near(jaw, 0.8f) && bridge.Errors == 0, "after a forceRelevant to a closed port the socket still receives, with no error");

            var second = new VrcftBridge(port, vrcftPort);
            var ok2 = second.Start(out var error2, out var taken2);
            Check(!ok2 && taken2, $"a second bind of 127.0.0.1:{port} is refused as taken ({error2})");
            second.Dispose();

            var t0 = DateTime.UtcNow;
            bridge.Dispose();
            var ms = (DateTime.UtcNow - t0).TotalMilliseconds;
            Check(ms < 50 && !bridge.Running, $"Dispose returns at once ({ms:0} ms)");

            var again = new VrcftBridge(port, vrcftPort);
            Thread.Sleep(50);
            var ok3 = again.Start(out var error3, out _);
            Check(ok3, $"the port can be bound again after Dispose{(ok3 ? "" : $" ({error3})")}");
            again.Dispose();

            // Another program holding the port on every interface (as VRChat might).
            var wildPort = FreePort();
            var wild = new UdpClient();
            wild.Client.Bind(new IPEndPoint(IPAddress.Any, wildPort));
            var overWild = new VrcftBridge(wildPort, vrcftPort);
            var ok4 = overWild.Start(out var error4, out var taken4);
            Check(!ok4 && taken4, $"a port another program holds on 0.0.0.0 is refused as taken, not shared{(ok4 ? " (THE BIND SUCCEEDED)" : $" ({error4})")}");
            // Windows itself would allow it; this is what the listener table check is for.
            var raw = new System.Net.Sockets.Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true };
            var rawOk = true;
            try { raw.Bind(new IPEndPoint(IPAddress.Loopback, wildPort)); } catch (SocketException) { rawOk = false; }
            raw.Close();
            Console.WriteLine($"      (for the record: a plain exclusive bind of 127.0.0.1 over that 0.0.0.0 holder {(rawOk ? "succeeds on this system" : "fails on this system")})");
            overWild.Dispose();
            wild.Close();

        }
    }
}
