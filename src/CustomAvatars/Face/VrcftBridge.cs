using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace CustomAvatars.Face
{
    /// <summary>
    /// Receives VRCFaceTracking's OSC output by standing in for VRChat, on 127.0.0.1 only.
    ///
    /// Ported from the Dungeons of Eternity mod (src/CustomAvatars/Face/VrcftBridge.cs). As
    /// there, VRCFaceTracking's send target is a plain configured address and port
    /// (`LocalSettings.json`: `OSCAddress`, `OSCOutPort`), so there is no mDNS responder and no
    /// OSCQuery server. The mod listens, and sends VRCFaceTracking one OSC message,
    /// `/vrcft/settings/forceRelevant` = true, so that it sends every parameter instead of only
    /// those a VRChat avatar declared. `/tracking/eye/*` arrives without it.
    ///
    /// Changed from the copy:
    ///   - before binding, the system's UDP listener table is checked for the port on any address,
    ///     so the mod never shares a port VRChat or another program holds on 0.0.0.0;
    ///   - one <see cref="Socket"/>, bound to 127.0.0.1 with <c>ExclusiveAddressUse</c>, does both
    ///     the receiving and the forceRelevant message. The other mod sent that message from a
    ///     second, unbound UdpClient, which Windows binds to every interface on a free port.
    ///     Here no socket of this mod is bound to anything but loopback;
    ///   - Windows' "connection reset" report for a datagram that found no listener (the
    ///     forceRelevant message while VRCFaceTracking is not running) is switched off with
    ///     SIO_UDP_CONNRESET, and is also caught if that call fails;
    ///   - the receive thread never logs. It counts datagrams and keeps the last error, and the
    ///     main thread reports both (<see cref="FaceTracking"/>);
    ///   - <see cref="Dispose"/> does not wait for the thread. Closing the socket ends its wait at
    ///     once, so nothing blocks the main thread;
    ///   - ports and the forceRelevant switch are arguments, not ModConfig entries.
    /// </summary>
    public sealed class VrcftBridge : IDisposable
    {
        // WSAIOCTL SIO_UDP_CONNRESET: _WSAIOW(IOC_VENDOR, 12).
        private const int SioUdpConnReset = -1744830452;

        public FaceState State { get; } = new FaceState();

        /// <summary>
        /// Up to five datagrams that set no value (none readable, or a message without a number),
        /// as text, for the log: 0.7.2 counted 56,922 datagrams in one mission and no value arrived.
        /// </summary>
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Samples = new System.Collections.Concurrent.ConcurrentQueue<string>();

        private static string Preview(byte[] b, int n)
        {
            var len = Math.Min(n, 64);
            var sb = new System.Text.StringBuilder();
            for (var i = 0; i < len; i++) sb.Append(b[i] >= 0x20 && b[i] < 0x7F ? (char)b[i] : '.');
            sb.Append(" | ");
            for (var i = 0; i < Math.Min(len, 32); i++) sb.Append(b[i].ToString("x2"));
            return sb.ToString();
        }
        public int ListenPort { get; }
        public int VrcftPort { get; }
        public bool Running => _running;

        private Socket _socket;
        private Thread _thread;
        private volatile bool _running;
        private readonly byte[] _buffer = new byte[65536];
        private readonly List<OscParser.Message> _scratch = new List<OscParser.Message>();

        private long _datagrams, _emptyDatagrams, _errors;
        private volatile string _lastError;

        /// <summary>Datagrams received since the socket was bound.</summary>
        public long Datagrams => Interlocked.Read(ref _datagrams);
        /// <summary>Datagrams that held no OSC message this parser could read.</summary>
        public long EmptyDatagrams => Interlocked.Read(ref _emptyDatagrams);
        public long Errors => Interlocked.Read(ref _errors);
        public string LastError => _lastError;

        public VrcftBridge(int listenPort, int vrcftPort)
        {
            ListenPort = Math.Clamp(listenPort, 1, 65535);
            VrcftPort = Math.Clamp(vrcftPort, 1, 65535);
        }

        /// <summary>
        /// Binds 127.0.0.1:<see cref="ListenPort"/> and starts the receive thread. Returns false
        /// with the reason when the port cannot be had (another program holds it). Never throws.
        /// </summary>
        public bool Start(out string error, out bool portTaken)
        {
            error = null;
            portTaken = false;
            if (_running) return true;

            // Windows lets a bind to 127.0.0.1 succeed while another program holds the same port
            // on 0.0.0.0, even with ExclusiveAddressUse (src/FaceTest shows it), and loopback
            // traffic would then come to this mod instead. So the machine's UDP listener table
            // is checked first. It is read from the system; no socket is opened for it.
            try
            {
                foreach (var ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners())
                {
                    if (ep.Port != ListenPort) continue;
                    portTaken = true;
                    error = $"another program listens on {ep}";
                    return false;
                }
            }
            catch { /* the table cannot be read: the bind below still refuses an identical address */ }

            Socket socket = null;
            try
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                // Exclusive: no other program can bind this same address and port while the mod
                // holds it.
                try { socket.ExclusiveAddressUse = true; } catch { }
                try { socket.IOControl(SioUdpConnReset, new byte[] { 0, 0, 0, 0 }, null); } catch { }
                socket.ReceiveTimeout = 500;
                socket.Bind(new IPEndPoint(IPAddress.Loopback, ListenPort));
            }
            catch (SocketException e)
            {
                try { socket?.Close(); } catch { }
                portTaken = e.SocketErrorCode == SocketError.AddressAlreadyInUse || e.SocketErrorCode == SocketError.AccessDenied;
                error = $"{e.SocketErrorCode}: {e.Message}";
                return false;
            }
            catch (Exception e)
            {
                try { socket?.Close(); } catch { }
                error = $"{e.GetType().Name}: {e.Message}";
                return false;
            }

            _socket = socket;
            _running = true;
            try
            {
                _thread = new Thread(ReceiveLoop) { IsBackground = true, Name = "CustomAvatars face OSC" };
                _thread.Start();
            }
            catch (Exception e)
            {
                _running = false;
                try { _socket.Close(); } catch { }
                _socket = null;
                error = $"the receive thread could not start: {e.GetType().Name}: {e.Message}";
                return false;
            }
            return true;
        }

        /// <summary>
        /// Asks VRCFaceTracking (127.0.0.1:<see cref="VrcftPort"/>, its OSCInPort) to send every
        /// parameter. One datagram from the listening socket. Returns the error text or null.
        /// </summary>
        public string SendForceRelevant() => SendForceRelevant(VrcftPort);

        /// <summary>The same message to another port on 127.0.0.1 (the OSCInPort VRCFaceTracking's own settings file names).</summary>
        public string SendForceRelevant(int port)
        {
            var socket = _socket;
            if (!_running || socket == null) return "the socket is not open";
            try
            {
                var packet = OscParser.BuildBool("/vrcft/settings/forceRelevant", true);
                socket.SendTo(packet, new IPEndPoint(IPAddress.Loopback, Math.Clamp(port, 1, 65535)));
                return null;
            }
            catch (Exception e) { return $"{e.GetType().Name}: {e.Message}"; }
        }

        private void ReceiveLoop()
        {
            while (_running)
            {
                try
                {
                    var socket = _socket;
                    if (socket == null) return;
                    var n = socket.Receive(_buffer);
                    Interlocked.Increment(ref _datagrams);
                    _scratch.Clear();
                    OscParser.Parse(_buffer, n, _scratch);
                    if (_scratch.Count == 0)
                    {
                        Interlocked.Increment(ref _emptyDatagrams);
                        if (Samples.Count < 5) Samples.Enqueue($"{n} bytes, no readable message: {Preview(_buffer, n)}");
                    }

                    for (var i = 0; i < _scratch.Count; i++)
                    {
                        var message = _scratch[i];
                        if (message.Address == null) continue;
                        if (message.HasFloat) State.Set(message.Address, message.Float);
                        else if (message.HasBool) State.Set(message.Address, message.Bool ? 1f : 0f);
                        else if (Samples.Count < 5) Samples.Enqueue($"`{message.Address}` with no float, int or bool argument: {Preview(_buffer, n)}");
                    }
                }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.TimedOut || e.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // A receive timeout (the loop checks _running), or Windows reporting that a
                    // datagram sent from this socket found no listener.
                }
                catch (ObjectDisposedException) { return; }
                catch (Exception e)
                {
                    if (!_running) return;
                    // One bad datagram must not end the thread. A socket that fails every time
                    // must not spin it either.
                    Interlocked.Increment(ref _errors);
                    _lastError = $"{e.GetType().Name}: {e.Message}";
                    try { Thread.Sleep(100); } catch { }
                }
            }
        }

        public void Dispose()
        {
            _running = false;
            var socket = _socket;
            _socket = null;
            try { socket?.Close(); } catch { }
            _thread = null;
        }
    }
}
