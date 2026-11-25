using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.Runtime;
using Il2CppVertigo.Firebase;
using Il2CppVertigo.Networking;
using Interop = AtfAvatarProbe.Interop;

namespace CustomAvatars.Net
{
    /// <summary>
    /// The default carrier: the game's own message layer (Vertigo.Networking), as checked in
    /// docs/SYNC-DESIGN.md section 2.
    ///
    /// Send: <c>Client.SendAll&lt;BufferDataNetworkMessage&lt;User&gt;&gt;</c> with message type
    /// <see cref="MessageType"/> on <c>EChannel.UnreliableSequenced</c>. The packet travels as base64
    /// in <c>User.UserId</c>; <c>DisplayName</c> is empty. The client sends to its server; the
    /// server (the party leader's in-process ServerGame, vanilla or not) forwards an `All` message
    /// to every other connected host without reading the type, and drops it itself because it has
    /// no publisher for the type.
    ///
    /// The send path goes through the interop wrappers, which handle it soundly: the `User` and
    /// the message are boxed il2cpp objects made with il2cpp_object_new, their constructors run on
    /// the unboxed data, and the generic SendAll passes il2cpp_object_unbox(message), a pointer to
    /// the struct's data, which is what il2cpp_runtime_invoke expects for a value-type argument.
    ///
    /// Receive does NOT go through the interop wrappers. Il2CppInterop's delegate trampoline turns
    /// the message argument into <c>new BufferDataNetworkMessage&lt;User&gt;(pointer)</c>, treating it
    /// as a boxed object, but the game passes a 24-byte struct by value, which the x64 calling
    /// convention passes as a pointer to the raw data (no object header). Reading `.Data.UserId`
    /// through that wrapper would read 16 bytes past the data. So the delegate is built by
    /// Il2CppInterop (for a valid il2cpp delegate object) and its function pointers are then
    /// replaced with <see cref="RawOnMessage"/>, which takes the same five native arguments as
    /// IntPtr and reads the payload itself: the field offsets come from the il2cpp class metadata
    /// and are checked against the struct size; the string pointer is checked to be non-null,
    /// aligned, in committed readable memory (VirtualQuery) and of the il2cpp string class before
    /// its length and characters are read, and the length is checked before the characters are.
    /// The subscriber only queues the text; <see cref="Drain"/> hands it to the session.
    ///
    /// Before subscribing, the carrier checks that the publisher has no entry for the type, so a
    /// game update that starts using it turns the carrier off instead of colliding.
    /// </summary>
    public sealed class GameCarrier : ICarrier, IReflectingCarrier
    {
        /// <summary>In the range no game constant uses (3051 to 59998, see SYNC-DESIGN 2.1).</summary>
        public const ushort MessageType = 47101;
        /// <summary>Base64 of <see cref="NetProtocol.MaxPacket"/> bytes is 268 characters; anything longer is not ours.</summary>
        public const int MaxChars = 272;

        public string Name => "game";
        public string State { get; private set; } = "not attached";
        public bool Attached => _client != null;
        /// <summary>This PC's server has the echo subscriber (only on the leader).</summary>
        public bool ServerSubscribed => _server != null;
        public int ClientHostId { get; private set; } = int.MinValue;
        public int ServerHostId { get; private set; } = int.MinValue;

        private Client _client;
        private IntPtr _clientPtr;
        private Server _server;
        private IntPtr _serverPtr;
        private MessagePublisher.Publisher<BufferDataNetworkMessage<User>>.OnMessage _clientHandler, _serverHandler;
        private static readonly ConcurrentQueue<(int from, string payload, bool viaServer)> Inbox = new ConcurrentQueue<(int, string, bool)>();
        private static int _overflow;
        public int Overflow => _overflow;

        // The receive path's layout, read once from the il2cpp class metadata.
        private static bool _layoutRead, _layoutOk;
        private static string _layoutWhy = "";
        private static int _userIdOffset;   // in the message's raw data
        private static IntPtr _stringClass;
        private static IntPtr _clientReceiver, _serverReceiver;
        private static bool _firstReceive = true;
        private static bool _unknownReceiverLogged;
        private static int _receives;

        /// <summary>Once a second: (re)subscribes on a new client or server instance. Returns a change line, or null.</summary>
        public string Attach(Client client, Server server)
        {
            string change = null;
            var cp = client?.Pointer ?? IntPtr.Zero;
            if (cp != _clientPtr)
            {
                Detach(ref _client, ref _clientHandler);
                _clientPtr = cp;
                _clientReceiver = IntPtr.Zero;
                ClientHostId = int.MinValue;
                ServerHostId = int.MinValue;
                if (client != null)
                {
                    if (Subscribe(client.ReceivedMessagePublisher, "subscribe on the client", out _clientHandler, out var why))
                    {
                        _client = client;
                        _clientReceiver = cp;
                        change = "subscribed on the game client";
                    }
                    else change = $"could not subscribe on the game client: {why}";
                    State = change;
                }
                else { State = "no game client"; change = _client == null && cp == IntPtr.Zero ? null : "the game client is gone"; }
            }
            if (_client != null)
            {
                try { ClientHostId = _client.HostId; } catch { }
                try { var sh = _client.ServerHost; ServerHostId = sh != null ? sh.HostId : int.MinValue; } catch { }
            }

            var sp = server?.Pointer ?? IntPtr.Zero;
            if (sp != _serverPtr)
            {
                Detach(ref _server, ref _serverHandler);
                _serverPtr = sp;
                _serverReceiver = IntPtr.Zero;
                if (server != null)
                {
                    if (Subscribe(server.ReceivedMessagePublisher, "subscribe on this PC's server", out _serverHandler, out var why)) { _server = server; _serverReceiver = sp; change = (change == null ? "" : change + "; ") + "subscribed on this PC's server for the self-test echo"; }
                    else change = (change == null ? "" : change + "; ") + $"could not subscribe on this PC's server: {why}";
                }
            }
            return change;
        }

        /// <summary>The offsets of Data and Data.UserId in the raw message, from the il2cpp metadata, checked.</summary>
        private static unsafe bool ReadLayout(out string why)
        {
            if (_layoutRead) { why = _layoutWhy; return _layoutOk; }
            _layoutRead = true;
            why = "";
            try
            {
                var header = 2 * IntPtr.Size;   // klass + monitor in front of a boxed value
                var msgClass = Il2CppClassPointerStore<BufferDataNetworkMessage<User>>.NativeClassPtr;
                var userClass = Il2CppClassPointerStore<User>.NativeClassPtr;
                if (msgClass == IntPtr.Zero || userClass == IntPtr.Zero) { why = "class pointers not initialised"; goto done; }
                if (!IL2CPP.il2cpp_class_is_valuetype(msgClass) || !IL2CPP.il2cpp_class_is_valuetype(userClass)) { why = "the message or User is not a value type"; goto done; }
                uint align = 0;
                var msgSize = (int)IL2CPP.il2cpp_class_value_size(msgClass, ref align);
                var userSize = (int)IL2CPP.il2cpp_class_value_size(userClass, ref align);
                // A struct of 1, 2, 4 or 8 bytes would be passed in a register, not by pointer.
                if (msgSize == 1 || msgSize == 2 || msgSize == 4 || msgSize == 8 || msgSize <= 0 || msgSize > 256) { why = $"the message is {msgSize} bytes; the x64 by-pointer rule does not apply"; goto done; }
                var dataField = IL2CPP.il2cpp_class_get_field_from_name(msgClass, "<Data>k__BackingField");
                var idField = IL2CPP.il2cpp_class_get_field_from_name(userClass, "<UserId>k__BackingField");
                if (dataField == IntPtr.Zero || idField == IntPtr.Zero) { why = "the Data or UserId field was not found"; goto done; }
                var dataOff = (int)IL2CPP.il2cpp_field_get_offset(dataField) - header;
                var idOff = (int)IL2CPP.il2cpp_field_get_offset(idField) - header;
                var idType = IL2CPP.il2cpp_field_get_type(idField);
                const int Il2CppTypeString = 0x0e;
                if (idType == IntPtr.Zero || IL2CPP.il2cpp_type_get_type(idType) != Il2CppTypeString) { why = "UserId is not a string field"; goto done; }
                if (dataOff < 0 || idOff < 0 || idOff + IntPtr.Size > userSize || dataOff + userSize > msgSize) { why = $"offsets out of range (Data {dataOff}, UserId {idOff}, User {userSize} bytes, message {msgSize} bytes)"; goto done; }
                _userIdOffset = dataOff + idOff;
                _stringClass = IL2CPP.il2cpp_object_get_class(IL2CPP.ManagedStringToIl2Cpp("x"));
                if (_stringClass == IntPtr.Zero) { why = "no string class"; goto done; }
                _layoutOk = true;
                ModLog.Line($"- {ModLog.Stamp} Net sync carrier: raw receive layout: message {msgSize} bytes, Data at {dataOff}, UserId at {_userIdOffset} (User {userSize} bytes)");
            }
            catch (Exception e) { why = $"{e.GetType().Name}: {e.Message}"; }
            done:
            _layoutWhy = why;
            return _layoutOk;
        }

        private bool Subscribe(MessagePublisher publisher, string step, out MessagePublisher.Publisher<BufferDataNetworkMessage<User>>.OnMessage handler, out string why)
        {
            handler = null;
            why = "";
            if (!ReadLayout(out why)) { why = $"the raw receive layout could not be read: {why}"; return false; }
            if (!NetGuard.Enter(step)) { why = "the crash guard is tripped"; return false; }
            try
            {
                if (publisher == null) { why = "no ReceivedMessagePublisher"; return false; }
                var map = publisher.publisherByMessageType;
                if (map != null && map.ContainsKey(MessageType)) { why = $"message type {MessageType} already has a publisher (a game update uses it?); the carrier stays off"; return false; }
                handler = MakeHandler(out why);
                if (handler == null) return false;
                publisher.Subscribe<BufferDataNetworkMessage<User>>(MessageType, handler, null);
                return true;
            }
            catch (Exception e) { why = $"{e.GetType().Name}: {e.Message}"; handler = null; return false; }
            finally { NetGuard.Leave(step); }
        }

        /// <summary>Objects that must outlive every subscription: the delegates, their targets. Never cleared.</summary>
        private static readonly System.Collections.Generic.List<object> KeepAlive = new System.Collections.Generic.List<object>();

        // System.Delegate's fields in this game's mscorlib (dump.cs line 291630), checked at run time.
        private static readonly (string name, int offset)[] DelegateFields =
        {
            ("method_ptr", 0x10), ("invoke_impl", 0x18), ("m_target", 0x20), ("method", 0x28), ("method_code", 0x40),
        };

        /// <summary>
        /// Builds the il2cpp OnMessage delegate by hand. Il2CppInterop's ConvertDelegate refuses
        /// the type (it rejects a delegate with a non-blittable struct parameter), and its
        /// trampoline would read the message wrongly anyway.
        ///
        /// What the game does with it (disassembly): Publisher&lt;BufferDataNetworkMessage&lt;User&gt;&gt;
        /// .InvokeSubscribers (RVA 0x11AAEC0) copies the message to its stack and calls
        /// OnMessage.Invoke (RVA 0x1159A30) with (delegate, receiver, origin host, pointer to the
        /// copy, method). Invoke copies the 24 bytes again and calls
        /// <c>delegate->invoke_impl(delegate->method_code, receiver, sender, pointer to its copy,
        /// delegate->method)</c>. Only invoke_impl (0x18), method_code (0x40) and method (0x28) are
        /// read on that path. So invoke_impl and method_ptr point at <see cref="RawOnMessage"/>,
        /// method_code and m_target at a plain il2cpp object the mod keeps, and method at a copy
        /// of the delegate class's own Invoke MethodInfo (UnityVersionHandler.MethodSize bytes, in
        /// unmanaged memory that is never freed) with its two method pointers set to
        /// RawOnMessage, so anything that inspects the delegate's method sees a real one.
        /// Every field offset is checked against the il2cpp metadata first; any mismatch refuses.
        /// </summary>
        private static unsafe MessagePublisher.Publisher<BufferDataNetworkMessage<User>>.OnMessage MakeHandler(out string why)
        {
            why = "";
            var delClass = Il2CppClassPointerStore<Il2CppSystem.Delegate>.NativeClassPtr;
            var klass = Il2CppClassPointerStore<MessagePublisher.Publisher<BufferDataNetworkMessage<User>>.OnMessage>.NativeClassPtr;
            if (delClass == IntPtr.Zero || klass == IntPtr.Zero) { why = "the delegate class pointers are not initialised"; return null; }
            if (!IL2CPP.il2cpp_class_is_subclass_of(klass, delClass, false)) { why = "OnMessage is not a System.Delegate in il2cpp"; return null; }
            foreach (var (name, offset) in DelegateFields)
            {
                var f = IL2CPP.il2cpp_class_get_field_from_name(delClass, name);
                if (f == IntPtr.Zero) { why = $"System.Delegate has no field {name}"; return null; }
                var got = (int)IL2CPP.il2cpp_field_get_offset(f);
                if (got != offset) { why = $"System.Delegate.{name} is at 0x{got:X}, expected 0x{offset:X}"; return null; }
            }
            var invoke = IL2CPP.il2cpp_class_get_method_from_name(klass, "Invoke", 3);
            if (invoke == IntPtr.Zero) { why = "OnMessage.Invoke with 3 parameters not found"; return null; }
            var size = UnityVersionHandler.MethodSize();
            if (size < 0x40 || size > 0x400) { why = $"implausible MethodInfo size {size}"; return null; }

            delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void> fp = &RawOnMessage;
            var mi = Marshal.AllocHGlobal(size);   // never freed: the delegate points at it for the rest of the run
            Buffer.MemoryCopy((void*)invoke, (void*)mi, size, size);
            var w = UnityVersionHandler.Wrap((Il2CppInterop.Runtime.Runtime.Il2CppMethodInfo*)mi);
            w.MethodPointer = (IntPtr)fp;
            w.VirtualMethodPointer = (IntPtr)fp;

            var target = new Il2CppSystem.Object();
            var obj = IL2CPP.il2cpp_object_new(klass);
            if (obj == IntPtr.Zero) { why = "il2cpp_object_new returned null"; return null; }
            var handler = new MessagePublisher.Publisher<BufferDataNetworkMessage<User>>.OnMessage(obj);   // holds a GC handle on the object
            var b = (byte*)obj;
            *(IntPtr*)(b + 0x10) = (IntPtr)fp;
            *(IntPtr*)(b + 0x18) = (IntPtr)fp;
            IL2CPP.il2cpp_gc_wbarrier_set_field(obj, (IntPtr)(b + 0x20), target.Pointer);
            *(IntPtr*)(b + 0x28) = mi;
            *(IntPtr*)(b + 0x40) = target.Pointer;
            KeepAlive.Add(handler);
            KeepAlive.Add(target);
            ModLog.Line($"- {ModLog.Stamp} Net sync carrier: subscriber delegate built by hand (offsets checked, MethodInfo copy of {size} bytes)");
            return handler;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryBasicInformation
        {
            public IntPtr BaseAddress, AllocationBase;
            public uint AllocationProtect;
            public IntPtr RegionSize;
            public uint State, Protect, Type;
        }

        [DllImport("kernel32.dll")]
        private static extern UIntPtr VirtualQuery(IntPtr address, out MemoryBasicInformation info, UIntPtr length);

        /// <summary>Committed, readable, not a guard page, for the whole range.</summary>
        private static bool Readable(IntPtr p, int bytes)
        {
            if (p == IntPtr.Zero || bytes <= 0) return false;
            if (VirtualQuery(p, out var m, (UIntPtr)(uint)Marshal.SizeOf<MemoryBasicInformation>()) == UIntPtr.Zero) return false;
            const uint Commit = 0x1000, NoAccess = 0x01, Guard = 0x100;
            const uint ReadFlags = 0x02 | 0x04 | 0x08 | 0x20 | 0x40 | 0x80;   // READONLY, READWRITE, WRITECOPY, EXECUTE_READ, EXECUTE_READWRITE, EXECUTE_WRITECOPY
            if (m.State != Commit || (m.Protect & NoAccess) != 0 || (m.Protect & Guard) != 0 || (m.Protect & ReadFlags) == 0) return false;
            var end = (long)p + bytes;
            return end <= (long)m.BaseAddress + (long)m.RegionSize;
        }

        /// <summary>
        /// The native entry of the subscriber: (delegate target, receiver LocalHost, sender
        /// RemoteHost, pointer to the message's raw data, method info), the same five arguments
        /// Il2CppInterop's own trampoline takes. Runs inside the game's dispatch on its thread.
        /// Never throws, never calls Unity, touches only memory it has checked.
        /// </summary>
        [UnmanagedCallersOnly]
        private static unsafe void RawOnMessage(IntPtr target, IntPtr receiver, IntPtr sender, IntPtr message, IntPtr method)
        {
            var first = _firstReceive;
            try
            {
                if (first && !NetGuard.Enter("first receive")) return;
                if (_receives++ < 3) { ModLog.Line($"- {ModLog.Stamp} Net sync step `receive`: a packet is being read ({_receives})"); ModLog.FlushNow(); }
                if (!_layoutOk || message == IntPtr.Zero) { _overflow++; return; }
                var viaServer = receiver != IntPtr.Zero && receiver == _serverReceiver;
                if (!viaServer && receiver != _clientReceiver && !_unknownReceiverLogged)
                {
                    _unknownReceiverLogged = true;
                    ModLog.Line($"- {ModLog.Stamp} Net sync carrier: a packet arrived for a receiver that is neither the subscribed client nor this PC's server; it is treated as the client's");
                }
                if (Inbox.Count > 256) { _overflow++; return; }
                // The struct is the game's own stack copy; its size was checked against the offset.
                var str = *(IntPtr*)((byte*)message + _userIdOffset);
                if (str == IntPtr.Zero || ((long)str & 7) != 0 || !Readable(str, 0x14)) { _overflow++; return; }
                if (*(IntPtr*)str != _stringClass) { _overflow++; return; }
                var len = *(int*)((byte*)str + 0x10);
                if (len < 0 || len > MaxChars || !Readable(str, 0x14 + 2 * len)) { _overflow++; return; }
                var payload = new string((char*)((byte*)str + 0x14), 0, len);
                var from = int.MinValue;
                if (sender != IntPtr.Zero) from = new RemoteHost(sender).HostId;   // a reference to a live game object
                Inbox.Enqueue((from, payload, viaServer));
            }
            catch { _overflow++; }
            finally
            {
                if (first) { _firstReceive = false; try { NetGuard.Leave("first receive"); } catch { } }
            }
        }

        private static void Detach<T>(ref T host, ref MessagePublisher.Publisher<BufferDataNetworkMessage<User>>.OnMessage handler) where T : LocalHost
        {
            try { if (host != null && handler != null && Interop.Alive(host)) host.ReceivedMessagePublisher?.Unsubscribe<BufferDataNetworkMessage<User>>(MessageType, handler); }
            catch { }
            host = null;
            handler = null;
        }

        /// <summary>
        /// Main thread: hands every queued packet to <paramref name="deliver"/>. On the server
        /// subscriber only this PC's own echo is taken (to <paramref name="echoAtServer"/>); on the
        /// client subscriber an echo is taken only when it comes from this PC's server.
        /// </summary>
        public void Drain(Action<int, byte[]> deliver, Action<byte[]> echoAtServer, Action<string> drop)
        {
            var n = 0;
            while (n++ < 128 && Inbox.TryDequeue(out var item))
            {
                byte[] bytes;
                try { bytes = Convert.FromBase64String(item.payload); }
                catch { drop($"a packet from host {NetProtocol.Tag("host" + item.from)} is not base64"); continue; }
                var type = NetProtocol.Peek(bytes);
                if (item.viaServer)
                {
                    // The leader's server sees every broadcast; it only matters for our own echo.
                    if (type == NetProtocol.Type.Echo && item.from == ClientHostId) echoAtServer(bytes);
                    continue;
                }
                if (type == NetProtocol.Type.Echo && item.from != ServerHostId) continue;
                deliver(item.from, bytes);
            }
        }

        private bool _sentOnce;

        public void Send(byte[] packet)
        {
            var c = _client;
            if (c == null || !Interop.Alive(c)) throw new InvalidOperationException("no game client");
            var payload = Convert.ToBase64String(packet);
            var first = !_sentOnce;
            if (first && !NetGuard.Enter("first send")) throw new InvalidOperationException("the crash guard is tripped");
            try
            {
                var user = new User(payload, "");
                var message = new BufferDataNetworkMessage<User>(user, MessageType, EChannel.UnreliableSequenced);
                c.SendAll<BufferDataNetworkMessage<User>>(message, false);
                GC.KeepAlive(user);
                GC.KeepAlive(message);
            }
            finally
            {
                if (first) { _sentOnce = true; NetGuard.Leave("first send"); }
            }
        }

        private bool _serverSentOnce;

        /// <summary>The clients connected to this PC's server (its own, AI companions, other players), or a large number when unreadable.</summary>
        public int ServerClientCount()
        {
            try { var hosts = _server?.ConnectedHosts; return hosts == null ? int.MaxValue : hosts.Count; }
            catch { return int.MaxValue; }
        }

        /// <summary>Sends from this PC's own server to every client (the self-test's way back).</summary>
        public void SendFromServer(byte[] packet)
        {
            var sv = _server;
            if (sv == null || !Interop.Alive(sv)) throw new InvalidOperationException("no server subscription");
            var first = !_serverSentOnce;
            if (first && !NetGuard.Enter("first server send")) throw new InvalidOperationException("the crash guard is tripped");
            try
            {
                var user = new User(Convert.ToBase64String(packet), "");
                var message = new BufferDataNetworkMessage<User>(user, MessageType, EChannel.UnreliableSequenced);
                sv.SendAll<BufferDataNetworkMessage<User>>(message, false);
                GC.KeepAlive(user);
                GC.KeepAlive(message);
            }
            finally
            {
                if (first) { _serverSentOnce = true; NetGuard.Leave("first server send"); }
            }
        }

        public void Shutdown()
        {
            Detach(ref _client, ref _clientHandler);
            Detach(ref _server, ref _serverHandler);
            _clientPtr = IntPtr.Zero;
            _serverPtr = IntPtr.Zero;
            _clientReceiver = IntPtr.Zero;
            _serverReceiver = IntPtr.Zero;
            State = "detached";
        }
    }
}
