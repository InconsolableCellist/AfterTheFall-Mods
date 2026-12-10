# Sync design study: small mod packets between party members

This started as a paper study. CustomAvatars 0.7.0 builds option a; the section "Checked for
0.7.0" right below says which claims were verified, how, and which were wrong. The rest of the
text is corrected in place where it was wrong. The goal is to send small packets (face
tracking, 10 to 20 Hz, a few dozen bytes) only between party members who run the mod, only in a
party session, and never in the hub.

Sources:

- `dump/dump.cs` (Il2CppDumper output). "Line N" means a line in that file.
- `dump/stringliteral.json` and `dump/script.json`. "String N" means an index in
  `stringliteral.json`.
- `GameAssembly.dll`, disassembled with `objdump` at the RVAs that the dump gives. The dump has no
  method bodies, so every claim about what a method does comes from this disassembly. I name the
  RVA each time. I also scanned the code section for direct `call`/`jmp` instructions to a few
  RVAs ("direct callers" below). That scan finds no virtual or delegate calls.
- `docs/NETWORK.md` (the earlier static study) and the NetWatch observations from CustomAvatars
  0.5.0 (hub, and a solo mission with AI companions).

## Checked for 0.7.0

Each claim the build relies on, checked again against `dump/dump.cs` and the disassembly of the
game's `GameAssembly.dll` (`objdump -d -M intel` at the dump's RVAs, image base 0x180000000):

- **verified** `Client.SendAll<BufferDataNetworkMessage<User>>` exists (shared body at RVA
  0x9F7450 with `Client.SendAll<VoipInitNetworkMessage>`), and so do
  `MessagePublisher.Subscribe<BufferDataNetworkMessage<User>>` (RVA 0xAF4700) and the delegate
  `MessagePublisher.Publisher.OnMessage<BufferDataNetworkMessage<User>>` (`.ctor` and `Invoke`
  at RVA 0x1159A30). In the interop assemblies the delegate is
  `MessagePublisher.Publisher<T>.OnMessage`. The mod's code over these types compiles: the
  struct constructors, the generic `SendAll`, `Subscribe` and `Unsubscribe`, and the implicit
  conversion from `Action<LocalHost, RemoteHost, BufferDataNetworkMessage<User>>` to the delegate.
  Whether the generic calls and the delegate work at run time is still **needs test**; the
  carrier catches the failure and stays off.
- **verified** There is no targeted send for this message type: `SendTo<...>` has no
  `BufferDataNetworkMessage<User>` instance, only `LocalHost.SendAll`, `Client.SendAll` and
  `Server.SendAll`. Every mod packet is therefore a broadcast to the whole session, which shaped
  gate rule 7 in section 6.
- **verified** The blind relay. `Server.ReceiveMessage` (RVA 0x4221280) reads
  `header.Target` at offset 0x10: Receiver (1) jumps straight to the end; All (0) walks
  `ConnectedHosts` (field 0x80), skips the host whose `HostId` (0x18) equals the origin's, and
  calls `host.Bus` (0x30) `.SendOnPipeline` (RVA 0x42491F0) for every other host. It never looks
  at the type.
- **verified** The unknown-type skip. `Bus.Publish` (RVA 0x42494B0) looks the type up in the
  publisher dictionary first, resolves the origin through `remoteHostsById` (0xA0) unless it is
  the local host, calls the virtual `ReceiveMessage` (the relay above) and only then, when a
  publisher was found, calls `Publishing.DeserializeMessage` (RVA 0x4226150) and enqueues the
  result (`ConcurrentQueue.Enqueue`, RVA 0x1792A30) for dispatch. With no publisher nothing is
  deserialized and nothing is logged. The reliable-channel retry of step 4 in 2.3 is in the same
  function (it returns 0 when the channel is reliable, the relay ran, `processedCount` is 0 and
  no publisher consumed the message). The mod sends on `UnreliableSequenced`, so it never hits it.
- **corrected** The free id range. The dump does have `const ushort` values between 3051 and
  59998, but none is a message type: they are ports (7889, 8888, 8889, 8989, 9888, 12370, 13601,
  13610 to 13612) and `MaxFragmentedPacketSize = 10620`. The message type constants end at 3050
  and start again at 59999, as 2.1 says. The mod uses 47101 and checks at run time that the
  publisher has no entry for it before it subscribes.
- **wrong** The `stringCache` growth caveat. `User.Serialize` (RVA 0x4179A60) calls
  `Encoding.get_UTF8` (RVA 0x1BCE210), then the encoding's `GetBytes(string, int, int, byte[],
  int)` straight into the buffer, then `WritableBuffer.Write(ushort)` (RVA 0x4337300) for the
  length. It never touches `WritableBuffer.stringCache` (that cache is used only by
  `WritableBuffer.Write(string, ..., useCache)`, RVA 0x4337A30). `User.Deserialize` (RVA
  0x4179C50) likewise reads a `ushort` and decodes UTF-8. A new payload string per packet adds
  nothing to any cache, so the mod does nothing about it.
- **new** AI companions are network clients: `ServerNetwork.CreateAIClientConnection`. Their
  pawns carry `PlayerIdentityModule.IsAI` (through `ClientPlayerEntity.SnowbreedIdentityModule`).
  The gate does not count them as players; they get the broadcasts and drop them like any vanilla
  client.
- **new** On the leader, the in-process server receives the mod's own broadcasts (the relay
  returns true, so the server publishes them too). The self-test subscribes on
  `Server.ReceivedMessagePublisher` (through `ServerGame.Instance` and `ServerNetwork.Server`) and
  takes only its own echo there.
- **inferred, stronger than before** A client knows the other clients as remote hosts, so a
  relayed packet arrives with the original sender: the game's own `FirebaseUserChanged` (59999)
  goes out with `SendAll` and `FirebaseUserToNetworkMappingSystem` maps the sending host to the
  user from it, which only works if the sender is resolved on the receiving client.
- **needs test** Whether `onMessageCreated` may be null (the mod passes null), and whether
  `Client.ConnectedHosts` lists the other players on a client that does not lead.

## Interop findings after the 0.7.0 crash (for 0.7.1)

0.7.0 crashed in the hub (access violation in `il2cpp_string_length` under `User.get_UserId`).
The generated interop code, read with ilspycmd from `MelonLoader\Il2CppAssemblies`, shows why,
and shows which of the carrier's paths are sound:

- **unsound** `FirebaseUserToNetworkMappingSystem.TryGetFirebaseUserForHost(Host, out User)`.
  The wrapper passes the address of one `nint` as the `out` slot and afterwards does
  `new User(slot)`. `User` is a 16-byte struct (string, StaticString), so the game writes 16 bytes
  into an 8-byte local, and the wrapper then treats the struct's first field, the user id string,
  as a boxed `User`. `UserId` unboxes that string (+0x10) and reads a "string" pointer out of its
  characters. This was the crash.
- **unsound** `FirebaseUserModule.FirebaseUser` (`Nullable<User>`). `il2cpp_runtime_invoke` boxes
  a `Nullable<T>` return as a boxed `T` (or null); the wrapper wraps it as a boxed
  `Nullable<User>` and reads `hasValue` and `value` at the wrong offsets.
- **unsound** the subscriber delegate. Il2CppInterop's native-to-managed trampoline
  (`DelegateSupport.GenerateNativeToManagedTrampoline`) receives every non-primitive parameter as
  `IntPtr` and does `new T(ptr)`. The game passes `BufferDataNetworkMessage<User>` (24 bytes) by
  value, which on x64 is a pointer to a raw copy without an object header, so `.Data` would read
  16 bytes past it. 0.7.1 keeps the il2cpp delegate object that `ConvertDelegate` builds and
  replaces its `method_ptr`, `invoke_impl` and the method info's entry points with its own
  `[UnmanagedCallersOnly]` function, which reads the raw data with offsets from the il2cpp
  metadata and validates the string pointer before reading it.
- **refused (0.7.1 run)** `DelegateSupport.ConvertDelegate` throws for this delegate type
  ("non-blittable struct"), so 0.7.1 never subscribed. 0.7.2 builds the il2cpp delegate object
  itself. The call path, from the disassembly: `Publisher<BufferDataNetworkMessage<User>>
  .InvokeSubscribers` (RVA 0x11AAEC0) copies the message to its stack and calls
  `OnMessage.Invoke` (RVA 0x1159A30) through the generic method's pointer with (delegate,
  receiver from the connection, origin host, pointer to the copy, method). `Invoke` copies the
  24 bytes again and calls `[delegate+0x18]` (invoke_impl) with rcx = `[delegate+0x40]`
  (method_code), rdx = receiver, r8 = sender, r9 = pointer to its copy, and the stack argument
  `[delegate+0x28]` (method). `System.Delegate`'s fields (dump line 291630): method_ptr 0x10,
  invoke_impl 0x18, m_target 0x20, method 0x28, method_code 0x40; the mod checks them at run time.
- **sound** `MessagePublisher.Subscribe<T>`, `Unsubscribe<T>`, `Client.SendAll<T>` and
  `Server.SendAll<T>` have no managed-side checks in their interop code: they pass the arguments
  (the delegate as an object pointer, the message as `il2cpp_object_unbox`) to
  `il2cpp_runtime_invoke` on the generic method that `MethodInfoStoreGeneric<T>` resolves.
- **sound** the send. `new User(string, string)` and `new BufferDataNetworkMessage<User>(...)`
  allocate boxed objects with `il2cpp_object_new` and run the constructors on the unboxed data;
  `Client.SendAll<T>` passes `il2cpp_object_unbox(message)`, the pointer to the struct data that
  `il2cpp_runtime_invoke` expects for a value-type argument.
- **sound** `out` parameters of reference types (`TryGetHostForFirebaseUserId(string, out Host)`,
  `PlayerNetworking.TryGetPawnForHost(Host, out Entity)`): the slot receives an object pointer.
  Non-`Nullable` struct returns (enumerators, `KeyValuePair`) come back properly boxed.

Each claim is tagged:

- **known**: read directly from the dump, the disassembly or a NetWatch log line.
- **inferred**: follows from known facts, but a method body or runtime state was not fully read.
- **needs test**: only a run in the game can settle it.

## Extension packets for other mods (CustomAvatars 0.9.1)

Another mod may send small packets through this sync instead of building a carrier of its own
(StayPutVR does, for biting, on channel 1; VisualCues 0.1.0 uses channel 2 for its call, its hello and the call's acknowledgement). The packet type is `Extension` (value 24): a channel byte, the
handshake nonce of the target player (0 for everyone) and up to 64 bytes of data. Everything in
sections 2 and 6 holds unchanged, because the packet goes through the same send point:

- the gate (`NetGate.Allows`): nothing in the hub, nothing before every other player in the
  session completed the handshake, so a player without CustomAvatars never receives one;
- the hard limits (`NetLimits`, 4 a second for the type) and, before those, the extension's own
  refusal above 3 a second, so another mod cannot stop the session by sending too much;
- delivery only from players who completed the handshake, and only when the nonce is ours or 0.

The carrier has no targeted send (section 2.2), so "to one player" is a broadcast that names the
player by nonce; the others drop it. 0.9.0 and older drop the unknown type in `NetProtocol.Peek`
and count it (the first 40 drops of a run are logged as `drop:` lines, the rest only counted).

## 1. Short answer

Use the game's own Vertigo message layer (option a). Every client sends one broadcast message with
a message type id that the game does not use. The party leader's in-process server forwards it to
every other client without needing to understand it, so **the leader does not need the mod**.
Vanilla clients drop the unknown type silently on the unreliable channel. No Harmony patch is
needed on any machine. The send path that exists in the game today is
`Client.SendAll<BufferDataNetworkMessage<User>>`, with the payload carried in the `User.UserId`
string. The receive path is `MessagePublisher.Subscribe<BufferDataNetworkMessage<User>>` on the
client's `ReceivedMessagePublisher`.

Photon events (option b) are now a real fallback. The solo run showed that the local client stays
joined to the leader's Photon room even when the direct route won. Steam P2P (option c) works only
after the mod learns each member's Steam ID. The game's party data does not carry Steam IDs, so
option c would need option a or b to bootstrap anyway.

The gate cannot be `PartyGameSystem.IsInPrivateParty` alone. The solo run started from the hub
reported `private False`. Section 6 defines the gate from data that holds in a normal party.

## 2. Option a: the game's own client/server layer (Vertigo.Networking)

### 2.1 How a message type is defined

- **known** Every message implements `Vertigo.Networking.INetworkMessage` (line 1066498). It
  has `ushort MessageType` and `EChannel Channel`, and it extends `IBufferData`
  (`Serialize(ref WritableBuffer)`, `Deserialize(ref ReadableBuffer)`).
- **known** Message ids are plain `ushort` constants. There is no registry object and no
  attribute.
  - `InternalMessageTypes` (line 1066448) holds the transport's own ids: DISCONNECT=1,
    CLIENT_CONNECT_REQUEST..CLIENT_HEARTBEAT=100..154, VOIP 600..607, LARGE_DATA 987..989,
    NETWORK_TIME_SYNC 998/999 and `HIGHEST = 1000`.
  - `Vertigo.Snowbreed.SnowbreedMessageTypes : InternalMessageTypes` (lines 565429 to 565795) holds
    358 game ids. They span 1001 to 3050, then `FirebaseUserChanged = 59999`,
    `HUB_OFFSET = 60000`, and hub/party ids 60001 to 61099.
  - A second class `MessageTypes : InternalMessageTypes` (line 702440) holds test and horde ids
    1001 to 3025.
  - No message type constant falls between 3051 and 59998. (Corrected for 0.7.0: some `const
    ushort` values do, but they are ports and a packet size, not message types.)
- **known** Registration happens at subscribe time. `MessagePublisher` (line 1060593) keeps
  `Dictionary<ushort, MessagePublisher.IPublisher> publisherByMessageType`.
  `Subscribe<TMessage>(ushort messageType, Publisher.OnMessage<TMessage> subscriber,
  Action<TMessage> onMessageCreated)` adds an entry. The subscriber delegate is
  `Invoke(LocalHost receiver, RemoteHost sender, TMessage message)` (line 1052381), so the handler
  learns the original sender's host.
- **known** Game messages are mostly structs, for example
  `AmmoItemConsumedRequestNetworkMessage` (line 565856). Generic code over a struct exists only
  where IL2CPP compiled that exact instantiation. Unity 2021.3 IL2CPP has no full generic sharing
  for value types (inferred from the Unity version). A mod therefore cannot invent a new struct
  message type and call `SendAll<MyStruct>`.
- **known** The game ships generic carrier messages whose type id is a constructor argument:
  `ByteArrayNetworkMessage(byte[] data, ushort messageType, EChannel channel)` (line 1062414),
  `ByteArraySegmentNetworkMessage`, `IntegerNetworkMessage`, `StringNetworkMessage`,
  `EmptyNetworkMessage` and `BufferDataNetworkMessage<T>(T value, ushort messageType, EChannel
  channel)` (line 1051594).
  - `ByteArrayNetworkMessage.Serialize` (RVA 0x4229000) copies the bytes raw with no length
    prefix. `Deserialize` (RVA 0x4229050) reads the rest of the message.
  - The instantiations that exist are the problem. The dump lists
    `ClientNetwork.Subscribe<ByteArrayNetworkMessage>` (line 46096) but **no** `Send*` instance for
    `ByteArrayNetworkMessage`. The only client-to-all send of a settable-type carrier with a
    payload is `Client.SendAll<BufferDataNetworkMessage<User>>` (line 1043522, also
    `LocalHost.SendAll<...>` line 1043169). The receive side
    `MessagePublisher.Subscribe<BufferDataNetworkMessage<User>>` is at line 1060632.
    `Client.SendAll<EmptyNetworkMessage>` also exists, but it carries no payload.
- **known** `Vertigo.Firebase.User` (line 1214888) is `string UserId` plus
  `StaticString DisplayName`, with constructor `.ctor(string userId, string displayName)`.
  `User.Serialize` (RVA 0x4179A60) writes each string as a `ushort` length plus UTF-8 bytes.
  `Deserialize` (RVA 0x4179C50) reads them back. The game itself broadcasts this exact message
  with `SendAll` under id 59999 (`FirebaseUserChanged`), so the path is used in every session.
- **wrong, corrected for 0.7.0** This said that `User.Serialize` adds each string to a static
  cache (`WritableBuffer.stringCache`), so a new payload per packet would grow it. The
  disassembly shows `User.Serialize` writes the UTF-8 bytes straight into the buffer and uses no
  cache (see "Checked for 0.7.0").
- Second route, **needs test**: `Client.SendAll<object>` (RVA 0x9F7E70) and
  `Client.SendTo<object>(T, IList<int>)` (RVA 0x9F8BA0) are the shared reference-type
  instantiations. A class that the mod injects with Il2CppInterop `ClassInjector` and that
  implements `INetworkMessage`/`IBufferData` could ride them. That removes the string cache issue
  and allows targeted sends. Whether ClassInjector can implement `Serialize(ref WritableBuffer)`
  (a struct passed by ref) is the open risk.

### 2.2 Wire format and addressing

- **known** `MessageHeader` (line 1062160) holds `Target` (`EMessageTarget`), `Type`, `Size`,
  `OriginHostId`, `TargetHostIds` and `HeaderSize`. `MessageHeader.Serialize` (RVA 0x4227630)
  writes the following fields in order:
  1. One flag byte: the target in the low bits, plus 0x10 when the type fits in a byte.
  2. The type as one byte or a `ushort`.
  3. A two-byte size, filled in afterwards.
  4. `OriginHostId`, zigzag packed.
  5. For `Multiple` only, a count byte and then the target host ids, each zigzag packed.
- **known** `EMessageTarget` (line 1066273): All=0, Receiver=1, Multiple=2. `EChannel`
  (line 1066252): Unreliable=0, UnreliableSequenced=1, ReliableSequenced=2.
- **known** A client always sends to its server. `Client.SendAll<object>` and
  `Client.SendTo<object>(IList<int>)` build a `SendJob` (line 1065707), call
  `SendJob.Target(hostIds)` (RVA 0x423F510) for the list form, and enqueue it on the client's own
  `Bus` to the server. The client code has no check against targeting other clients. String 1905
  ("Targeting specific hosts is only supported on Server hosts") exists, but these two methods do
  not reference it.
- **known** The server relays at the byte level. `Server.ReceiveMessage` (RVA 0x4221280) does
  the following:
  - `Receiver`: returns true. The message is for the server only.
  - `All`: for every host in `ConnectedHosts` whose `HostId` differs from the origin, it calls
    `host.Bus.SendOnPipeline(ReadableBuffer, header.Type, channel, sendInstantly)` (RVA 0x42491F0)
    with the buffer rewound to include the original header. It then returns true, so the server
    also gets the message itself.
  - `Multiple`: for each id in `TargetHostIds`, the server's own id means "receive locally". Any
    other id goes through `TryGetRemoteHostForSending` and `SendOnPipeline`. String 1951 is the log
    for an unknown id. The origin is **not** skipped, so a client can target itself and get an
    echo.
  - Anything else throws `NotSupportedException`.
  - The forward never looks at the message type and never deserializes the payload. It happens in
    `Bus.Publish` (RVA 0x42494B0) **before** the publisher lookup, so it runs whether or not the
    server has a subscriber.
- **known** `Bus.SendOnPipeline` drops non-`ReliableSequenced` messages to a host whose
  `RemoteHost.IsUnresponsive` (offset 0x58, line 1044366) is set, except ids 153/154.
- **known** On receipt, `Bus.Publish` resolves `OriginHostId` through
  `LocalHost.remoteHostsById`. A relayed message therefore arrives with the original client as
  `sender`, not the server.

### 2.3 What a host does with a type it does not know

From the disassembly of `Bus.Publish` (RVA 0x42494B0), `Bus.Receive` (RVA 0x4249380) and
`ReliableReceivePipeline.Flush` (RVA 0x423D1C0), all **known**:

1. `Publish` looks the type up in `publisherByMessageType`. An unknown type gives no publisher.
   Nothing is deserialized and nothing is logged.
2. It calls `LocalHost.ReceiveMessage` (the relay step above on a server).
   `LocalHost.ReceiveMessage` on a client is a shared stub that returns true (RVA 0xC9B940).
3. On the **unreliable** channels it returns `Size + HeaderSize`, so the pipeline skips the
   message cleanly.
4. On the **reliable** channel, a message with no publisher returns 0 on the first pass. The
   reliable pipeline treats 0 as "retry on the next flush" and keeps the packet. On the retry
   `processedCount > 0`, so the relay is not repeated and the message is skipped. The cost is one
   flush of delay on the reliable stream, not a disconnect.
5. The only type that disconnects is DISCONNECT=1 (the log string is "because it received a
   disconnect message from").

So a vanilla receiver, or a vanilla leader, ignores a mod message on channel 0 or 1 with no log
line and no state change. String 470 ("Unrecognized message type {0}") exists, but no function
read here references it. **needs test**: grep a vanilla peer's `Player.log` for it once.

### 2.4 Who must have the mod

- Sender and receiver: yes.
- Leader: **no**. A vanilla server forwards `All` and `Multiple` messages blind (2.2). A modded
  leader's own client receives forwards like any client. On the leader, the local client's
  connection in the solo run was UnityTransport Direct to the in-process server (NetWatch).
- What a vanilla player's game sees: a few dozen extra bytes per packet on its connection from the
  leader, dropped in `Bus.Publish`. No log line, no UI.

### 2.5 What to call (no patches)

- Sender, on Unity's main thread (the game's own systems send from there, which is inferred):
  `ClientGame.Instance` → `ClientNetwork` → `Client` →
  `SendAll<BufferDataNetworkMessage<User>>(new BufferDataNetworkMessage<User>(new User(payload,
  ""), ModType, EChannel.UnreliableSequenced))`. `payload` is base64 of the packet, which is about
  88 characters for 64 bytes.
- Receiver: `Client.ReceivedMessagePublisher.Subscribe<BufferDataNetworkMessage<User>>(ModType,
  handler, null)`. The handler gets `(LocalHost, RemoteHost sender, message)`. Map `sender` to a
  Firebase id with `FirebaseUserToNetworkMappingSystem.TryGetFirebaseUserForHost` (NETWORK.md 2.8).
  - **inferred** The subscription is per `Client`. `ClientNetwork` creates a new `Client` per
    connection, so the mod must subscribe again on each new local host, for example through
    `NetworkGameSystem.OnLocalHostAddedEvent`.
  - **inferred** Handlers run on the main thread, because `Bus.Publish` only enqueues a
    `Publishing` into a `ConcurrentQueue` for later dispatch.
  - **needs test**: whether `onMessageCreated` may be null.
- Leader: nothing.
- Choose `ModType` in the unused range, for example 47100 to 47109. Before the first send, check at
  runtime that `publisherByMessageType` on both the client and (on the leader) the server has no
  entry for it. This guards against a game update.
- Il2CppInterop must call an existing generic instantiation (`SendAll<BufferDataNetworkMessage<
  User>>`, `Subscribe<...>`, the `OnMessage<BufferDataNetworkMessage<User>>` delegate constructor
  at line 1052275 area). **needs test**: interop generic calls over that value type, plus the
  delegate conversion.

### 2.6 Failure modes

- The interop generic call fails at runtime. This is the main build risk; the loopback in section
  7 tests it first.
- String cache growth (2.1). Mitigate by removing keys.
- Unreliable packets dropped while a host is marked unresponsive. This is acceptable for face data.
- A game update reuses the chosen id. The runtime check in 2.5 refuses to send.
- Bandwidth to vanilla peers. `SendAll` reaches everyone in the session, about 1 to 2 KB/s per
  modded sender at 15 Hz. The injected-class route could use `SendTo(IList<int>)` to reach only
  modded peers.
- In the hub the same call would go to a Unity Multiplay dedicated server and be forwarded to up
  to 30 hub players (`HubNetwork.defaultMaxPlayers = 30`). The gate in section 6 must stop this.

## 3. Option b: Photon events in the leader's room

### 3.1 Connectors and the room

- **known** The `Client` constructor (RVA 0x421CA30) builds every connector from
  `ClientConfiguration` and calls `StartConnecting` (vtable slot 7, `Connector` line 1041979) on
  each one in a loop. All routes race at once.
- **known** `Client.HandleConnect` (RVA 0x421EBF0) compares `Connection.Quality`
  (`EConnectionQuality` line 1041473: Relay=0 .. Direct=3, Local=4, Offline=5).
  - A newer connection with higher quality is queued in `ConnectionStack` (line 1041806) and
    swapped in (CLIENT_SWAP_CONNECTION_* ids 102 to 107).
  - A connection that is not better is disconnected with "because there was already a better
    connection: {0}".
  - `PhotonRealtimeConnection.Quality` is the constant 0 (RVA 0x9F6490). `OfflineConnection` is 5
    (RVA 0x1155DC0).
- **known (solo NetWatch)** In a solo mission, the client's winning route was GameDirect,
  UnityTransport, quality Direct. **At the same time**, the client's `LoadBalancingClient` was
  `Joined` to a room on the GameServer with 2 players, `MaxPlayers 0`, open, visible, master
  actor 1, local actor 2, `PublishUserId False`. It carried 50 to 58 bytes/s each way at about
  88 ms round trip, which is keepalive level, not game traffic.
- **inferred** Photon joined first or in parallel, then Direct swapped in. The swap closes the
  Vertigo connection over Photon, but the Photon client does not leave the room. The room idles.
- **inferred, supported by the dump** Two `LoadBalancingClient`s live in one process.
  `NetworkManager.PhotonTransceiver` is a per-instance readonly property (NETWORK.md 2.1).
  `NetworkGameSystem`'s constructor takes no manager, so `ClientNetwork` and `ServerNetwork` each
  own one. `NetworkManager.instanceCount` is a static counter. Actor 1 (master) is then the
  in-process server's Photon client and actor 2 is the local client.
- **needs test** Whether a non-leader member's Photon client also stays in the room after its
  direct route wins, and whether it stays for a whole mission. The solo run shows it for the
  leader's own client only.

### 3.2 Using it

- Send with `OpRaiseEvent(code, content, RaiseEventOptions { TargetActors = [...] },
  SendOptions)` on `ClientNetwork.manager.PhotonTransceiver.Client`, with a code in 2 to 199 (code
  0 is game data, NETWORK.md 4).
- **inferred** A vanilla peer, and the leader's server transceiver (actor 1), log "Unknown Photon
  EventCode" (string 826) for each event they get. At 15 Hz that is log spam. Target only actors
  known to run the mod. Send one discovery event to everyone, or better, discover over option a.
- Mapping actor to player: `PublishUserId` was False, so `Player.UserId` is probably empty
  (NETWORK.md 5). The mod must exchange its own id in a handshake.
- Who needs the mod: sender and receiver. The leader does not, because Photon Cloud routes events.
- Threading: callbacks run on the Photon thread (`photonClientThread`). The mod must queue to the
  main thread, the way `ModNet` does in the DoE sister mod
  (`src/CustomAvatars/Net/ModNet.cs`).
- Failure modes:
  - Room membership may drop mid-mission (needs test).
  - Host migration (`HostMigrationStartServerSystem`) creates a new room.
  - Photon Cloud adds latency (88 ms round trip seen).
  - Traffic counts against the game's Photon app and CCU.
  - The mod depends on `PhotonTransceiver` internals and on the client staying in a room the game
    no longer uses.
- **Don't** join the room with a separate mod-owned Photon client. The leader's
  `PhotonRealtimeServerConnector` would likely treat the new actor as a connecting player and wait
  for a handshake that never comes. That is inferred, and it is risky.

## 4. Option c: Steam networking outside the game

- **known** The game ships an old Steamworks.NET: `CSteamworks.dll` and `steam_api64.dll` in
  `AfterTheFall_Data/Plugins/x86_64`, and `steam_appid.txt` = 751630.
  - Only the legacy `Steamworks.SteamNetworking` exists (line 964048: `SendP2PPacket` RVA
    0x34D30A0, `ReadP2PPacket`, `IsP2PPacketAvailable`, `AcceptP2PSessionWithUser`).
  - There is no `SteamNetworkingMessages` or `SteamNetworkingSockets` anywhere in the dump.
- **known** The game initializes Steam itself. `Vertigo.Platform.Steam.SteamPlatform.Initialize`
  (RVA 0x4272660) calls `SteamAPI_RestartAppIfNecessary` and `SteamAPI_Init`. `SteamPlatform.
  OnUpdate` (RVA 0x4272100) calls `SteamAPI_RunCallbacks`. The other direct callers of
  `SteamAPI_Init` are `SteamFirebaseAuthenticator<>.Initialize` and `SteamAPI.InitSafe`. A mod can
  call `SteamNetworking` without its own init.
- **known (direct-call scan)** The game makes no direct calls to `SendP2PPacket`,
  `ReadP2PPacket`, `SteamMatchmaking.CreateLobby`, `JoinLobby` or `SendLobbyChatMsg`. The P2P
  channels are free, and the game does not put parties in a Steam lobby.
  `SteamUser.GetSteamID` has 7 direct callers, including `SteamUserSystem.InitializeLocalUser`.
- **known** The game's party and player data do not carry Steam IDs:
  - `FirebasePartyUser` (line 1211839) is `UserId`, `DisplayName` and `Platform` only.
  - `PlayerInfo` (line 127217) is `UserId`, `DisplayName` and `Nullable<EFirebaseUserPlatform>`.
  - `SnowbreedIdentityModule` has `Platform`. `EFirebaseUserPlatform` (line 1215024) uses Steam=2.
  - The only `PlatformUserId` is on `Vertigo.Snowbreed.Client.Friend` (line 63330), which covers
    in-game friends only.
- Consequence: the mod must learn each member's `CSteamID` from another channel (option a or b),
  or from the friends list when every member is an in-game friend.
- Who needs the mod: sender and receiver. A vanilla player sees nothing.
- Risks:
  - Only Steam players can take part. Quest-link or Oculus-store players cannot.
  - The legacy P2P API is deprecated.
  - The receiver must accept sessions (`AcceptP2PSessionWithUser`) and poll `ReadP2PPacket` every
    frame.
  - The mod would talk to Steam on its own, outside the game's code paths.
  - The complexity is moderate, but it adds nothing once option a works.

## 5. Comparison

| | a. Vertigo message | b. Photon event | c. Steam P2P |
|---|---|---|---|
| Leader needs mod | no (blind relay, known) | no | no |
| Vanilla peers see | dropped bytes, no log (known) | log line per event (inferred) unless targeted | nothing |
| Route | the winning game route | Photon Cloud room | Steam relay / P2P |
| Patches | none | none | none |
| Main unknown | interop generic call; string cache | members stay in room | Steam ID bootstrap |
| Works in hub | yes, so it must be gated | no room in hub (NetWatch) | yes, so it must be gated |

## 6. Confining it to a party session, never the hub

`IsInPrivateParty` alone is wrong.

- **known** `PartyGameSystem.get_IsInPrivateParty` (RVA 0x265F850) is
  `Party != null && Party.Joinability == Private (2)` (`EFirebasePartyJoinability` line 1212239:
  Open=0, FriendsOnly=1, Private=2, Closed=3).
- **known (solo NetWatch)** The solo run from the hub reported `private False` with the room open
  and visible.
- So the gate checks every condition below. Nothing is sent unless all of them hold, and the check
  sits at the single send function, as in the sister mod's `ModNet`:

1. Not the hub:
   - `HubServerResolverGameSystem.HubConnectionState == None`. The solo mission showed `None`; the
     hub showed `Multiplay`.
   - `HubGame.IsActive` is false.
   - `clientConnectionHelper.succeededConnectionTypes` holds no `HubDirect`.
2. A leader-run game server: the client is connected through a `Game*` connection type. On the
   leader, `ServerGame.Exists` is also true.
3. `PartyGameSystem.IsInParty` and `Party.Users.Count >= 2`.
4. Every `RemoteHost` in `Client.ConnectedHosts` that is a player maps through
   `FirebaseUserToNetworkMappingSystem` to a user id present in `Party.Users`. One unknown host
   stops all sending.
5. A peer counts as modded only after it answers the mod handshake. The handshake is one small
   message per peer, sent on join and again on change.
6. Optional, owner's choice: also require `IsInPrivateParty` or FriendsOnly. **needs test**:
   which joinability a normal friends party has.

What 0.7.0 built (`NetGate.Allows` in `src/CustomAvatars/Net/NetCore.cs`, README "Networking"):
conditions 1 to 5 as above, with these changes. The hub state fails closed when it cannot be
read. "A player" is a remote host in `Client.ConnectedHosts` that is neither the server host nor
an AI client (`PlayerIdentityModule.IsAI` on its pawn); a host whose pawn is not found yet counts
as a player. A player is a party member when its Firebase id (from
`FirebaseUserToNetworkMappingSystem`, else its pawn's `FirebaseUserModule`) is in `Party.Users`.
Because the carrier can only broadcast, condition 5 is applied to the whole session: until every
player has completed the handshake, only the handshake goes out. Condition 6 is not used (the
solo run showed `private False`, and the party membership check already excludes strangers).
The self-test echo is the one exception to the party rules: it needs only 1 to 3, this PC
running the server, and (since 0.7.4) nobody else in the session at all, because the echo and
the server's reply are broadcasts; only `SendAll` exists for this message type.

## 7. What one person can build and test alone

1. Solo mission loopback over option a.
   - **known** For a `Target All` message, `Server.ReceiveMessage` returns true, so the in-process
     server also publishes it.
   - Subscribe the mod's id on the leader's server
     (`ServerGame.Instance` → `ServerNetwork` → `Server.ReceivedMessagePublisher`) and on the
     client.
   - Send with `Client.SendAll<BufferDataNetworkMessage<User>>`. The server handler must fire with
     `sender` = the local client's host. This proves the interop generic call, the header, the id
     and the payload round trip.
   - With the injected-class route, `SendTo(IList<int>{ ownHostId })` echoes back to the sender
     (2.2) for a full client-to-client loop.
2. Same run, check the unknown-type claim: subscribe on the server only, send on the client with
   the mod's client subscription off, and confirm the local client logs nothing. Also send once on
   `ReliableSequenced` and confirm the game runs on normally.
3. Photon loopback (option b): from actor 2, raise one event targeted at actor 1. Watch the log for
   "Unknown Photon EventCode" to confirm or kill the inference in 3.2. Then raise one event with
   `ReceiverGroup.All` and confirm `EventReceived` on actor 2 itself.
4. Log `publisherByMessageType.Keys` on client and server to confirm the chosen id is free.
5. Two instances on one PC: **needs test, and risky**.
   - The dump shows dev command-line flags `-firebaseUniqueIdPostfix` (string 9093,
     `FirebaseConfigTO.UniqueIdPostfix` line 575212) and an auth method enum with `DeviceId = 1`
     (`EFirebaseAuthenticationMethod` line 1203320). These might give a second instance its own
     Firebase identity.
   - That would create an account on the live backend, and it may be refused.
   - Both instances would also share the Steam account and the VR runtime.
   - I found no single-instance mutex string. `SteamAPI_RestartAppIfNecessary` is called, but it
     does not block when `steam_appid.txt` is present (Steamworks behaviour).
   - Treat this as a last resort, not a plan.

### What the solo mission gave NetWatch that the hub did not (known, from the log)

- An in-process leader server.
- The local client on UnityTransport Direct (GameDirect), not Offline.
- `hub connection None`.
- A joined Photon room on the client's own `LoadBalancingClient` (2 actors, master 1, local 2).
- Party flags in party True, private False, leader True, size 1.

NetWatch 0.5.0 does not read the server side. Adding NETWORK.md path 4 (`ServerGame` →
`ServerNetwork.Server.ConnectedHosts` and `ServerNetwork.manager.PhotonTransceiver.Client`) would
show actor 1's state and the host list that the gate needs.

## 8. Recommendation and the smallest two-player test

Build option a with the `BufferDataNetworkMessage<User>` carrier, the gate from section 6, and a
handshake. Keep option b as a fallback if the interop generic call fails. Leave option c alone.

Order:

1. Run solo loopbacks 7.1, 7.2 and 7.4.
2. Then run the two-player test below.

Smallest two-player test: two players, one party, one mission. Player A is the leader with the mod.
Player B runs the mod. Each mod sends a 1 Hz counter packet and logs every received packet with
the sender's Firebase id.

- Pass: A logs B's counter, and B logs A's.
- Then repeat with a **vanilla leader** and two modded members, if a third person is available.
  This confirms the blind relay.
- In the same session, log on B the Photon room state, actors and `succeededConnectionTypes` to
  settle 3.1 for non-leaders.
- Grep B's and A's `Player.log` for "Unrecognized message type" and "Unknown Photon".
