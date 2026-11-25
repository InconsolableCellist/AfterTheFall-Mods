# Networking in After the Fall (static read of the IL2CPP dump)

This file records what the Il2CppDumper output says about the game's network stack. The goal is to
decide how mod traffic could be sent later, and what a mod can read at runtime, with no Harmony
patches, to see which transport is live.

Line numbers refer to `dump/dump.cs`. The dump holds signatures, fields, constants and RVAs. It holds
no method bodies. Anything that depends on a body is marked **inferred** or **unknown**.

Interop naming: MelonLoader's interop assemblies prefix every dump namespace with `Il2Cpp`. I
checked the metadata strings: `Il2CppVertigo.Networking`, `Il2CppPhoton.Realtime` and
`Il2CppExitGames.Client.Photon` all exist. Photon Realtime (`LoadBalancingClient`, `Room`, `Player`,
`RoomOptions`) is compiled into `Il2CppVertigo.Networking.dll`, not into its own assembly. Photon's
low-level library (`PhotonPeer`, `TrafficStats`, `EventData`) is in `Il2CppPhoton3Unity3D.dll`.
Private fields are exposed as public properties under their field names, and private nested types
become public nested types.

## 1. The architecture in one paragraph

The game uses its own client/server layer, `Vertigo.Networking`. Every session has a `Server` (a
`LocalHost`) and one `Client` per player. Game messages travel as Vertigo messages between hosts,
which are identified by `Host.HostId`. Photon is only one of several byte pipes under that layer. A
pipe is a `Connection` subclass. The four subclasses are `TCPUDPConnection`,
`UnityTransportConnection` (UNet low-level `NetworkTransport`), `PhotonRealtimeConnection` and
`OfflineConnection` (`Connection.EConnectionType`, line 1041458: TCPUDP=0, UnityTransport=1,
PhotonRealtime=2, Offline=3).

## 2. What is known

### 2.1 Transceivers and who owns them

- `INetworkTransceiver` (line 1066922) has only `ReceivePackets()` and `SendPackets()`. It is a pump,
  not a selector.
- `Vertigo.Networking.NetworkManager` (line 1063399) owns all three transceivers as readonly
  auto-properties: `PhotonTransceiver` (0x10), `NetworkTransportTransceiver` (0x18) and
  `OfflineTransceiver` (0x20). It also holds `List<INetworkTransceiver> networkTransceivers` (0x38).
  Its constructor is `.ctor(ILogger logger, ushort maxHosts = 16)`. It has a static
  `SessionLived<int> instanceCount`, so more than one NetworkManager can exist.
- `NetworkManager` is the only type in the dump with a `PhotonTransceiver` field (grep, line 1063405).
- `PhotonTransceiver` (internal, line 1040921) holds `Client` (`LoadBalancingClient`, 0x10),
  `Dictionary<int, Connection> connectionsByActorId` (0x18), a send queue, and a dedicated
  `Thread photonClientThread` with `PhotonThreadUpdate()`. Photon is serviced on its own thread.
- `NetworkTransportTransceiver` (line 1065795) and `OfflineTransceiver` (line 1041386) are
  process-wide singletons through `SessionLived<>` statics: `NetworkTransportTransceiver.Instance`
  (internal static) and `IsInitialized`; `OfflineTransceiver.Instance` and `HasInstance`.
- `Vertigo.Snowbreed.NetworkGameSystem` (line 564162) is the base of every game-side network system.
  It holds `protected readonly NetworkManager manager` (0x28) and `Network network` (0x30). Its
  constructor is `.ctor(IHandshaker, ILogger)`. It does not take a NetworkManager.
- Subclasses: `Vertigo.Snowbreed.Client.ClientNetwork` (line 45560),
  `Vertigo.Snowbreed.ServerOrientedNetworkSystem` (line 564383) and under it
  `Vertigo.Snowbreed.Server.ServerNetwork` (line 494805) and `Vertigo.Snowbreed.Hub.HubNetwork`
  (line 1271920).

### 2.2 How a session picks a transport

The choice is made by the connector factories, not by the transceivers.

- `ServerConfiguration` (line 1063655) has `AddTCPUDPDirectServerConnector`,
  `AddPhotonRealtimeCloudServerConnector`, `AddPhotonRealtimeHostedServerServerConnector`,
  `AddOfflineServerConnector`, three `AddUnityTransportDirectServerConnector` overloads (plain,
  UPnP, NAT traversal) and `AddUnityTransportRelayServerConnector`.
- `ClientConfiguration` (line 1063583) has the matching client connectors.
- A `Server` keeps `List<Connector> connectors` (0xF0). A `Client` keeps `List<Connector> connectors`
  (0x120) and a `ConnectionStack` (0x118). So one server listens on several transports at once.
- `ServerOrientedNetworkSystem.StartPeerToPeerServer(ip, port, uPnPPortRange, region,
  natTraversalServerIpAddress, natTraversalMatchId, photonRoomName, photonRegion, maxConnections = 4)`
  (line 564492) starts one P2P server with a direct port, UPnP, NAT traversal, a Unity relay match and
  a Photon room. It returns `PeerToPeerServerInformation` (line 564296), which carries
  `relayMatchId`, `uPnPForwardedPort`, `photonRoomName` and `photonRegion`.
- The party leader sends those details to the party through Firebase as
  `Vertigo.Snowbreed.Client.PartyLeaderConnectionDetailsMessageData` (line 129666, message context
  `"PartyLeaderConnectionDetails"`). It has `publicIp`, `privateIp`, `port`, `uPnPForwardedPort`,
  `matchId`, `relayRegion`, `natTraversalServerIp`, `natTraversalMatchGuid`, `photonRoomName`,
  `photonRegion` and `partyId`.
- The member side is `ClientNetwork.Connect(string ip, ClientNetwork.ConnectTarget)`.
  `ClientNetwork.ConnectTarget` (line 45306) carries the same set. `ClientNetwork` also has
  `ConnectDirect`, `ConnectUnityTransport`, `ConnectPhotonCloud` and `ConnectPhotonDirect`.
- `Vertigo.Snowbreed.Client.ClientConnectionHelper` (line 45022) does the attempts. It holds
  `HashSet<EConnectionType> attemptedConnectionTypes` (0x78) and `succeededConnectionTypes` (0x80).
  Its `ClientConnectionHelper.EConnectionType` (line 44951) is HubDirect=0, GameDirect=1,
  GameDirectUPnP=2, GameDirectNatP=3, GameRelay=4, GamePhotonRealtimeCloud=5,
  GamePhotonRealtimeServer=6. It has `static bool IsConnectionToHub(EConnectionType)`.
- A command-line override exists: `-forceGameNetwork`, read into
  `SnowbreedCommandLineArguments.ForceGameNetwork` (line 540053). The log strings are
  `"Forcing game network: {0}"` and `"Forcing server game network: {0}"`.
- A config file path exists too: `ConnectionConfigTO` (line 574842) with `EConnectionType`
  (line 575154: Direct=0, NetworkTransportRelay=1, PhotonCloud=2, PhotonHostedServer=3),
  `PhotonRegion`, `UseDefaultPhotonCustomServer`, `PhotonServerAddress`, `PhotonServerPort`,
  `PhotonRoomName`.
- Photon settings come from a ScriptableObject `Vertigo.Networking.PhotonConfig` (line 1040867) with
  `appId`, `serverAddress`, `port`, loaded by `PhotonConfig.Load(resourceName)`. The resource name
  string is `"PhotonConfig-AfterTheFall"`. The default name server is `"ns.photonengine.io"`
  (`PhotonUtility.PhotonDefaultNameServer`). Regions are `EPhotonRealtimeRegion` Asia=0, Europe=1,
  UsaWest=2, ChinaMainland=3.

### 2.3 Hub versus mission

- The hub is a Vertigo server, not a Photon room. `HubServerResolverGameSystem` (line 107087) has
  `EHubConnectionState` (line 107010): None=0, Multiplay=1, Self=2, Party=3. Strings include
  `"Found Multiplay hub server at {0}:{1}, connecting to it... "`,
  `"Connected to Multiplay hub server"` and `"MultiplayLightweightAPI-FindServer"`.
  `ClientFirebaseMultiplayGameSystem.FindServer` asks Firebase for a Unity Multiplay server.
- The fallback is a self-hosted hub. `HubServerResolverGameSystem` holds
  `HubGame selfHostedHubGameInstance` (0x80) and has `StartSelfHostedServer` and
  `ConnectToSelfHostedHub(ushort port)`. `HubNetwork` has `defaultMaxPlayers = 30`.
- The only hub connection type in `ClientConnectionHelper.EConnectionType` is `HubDirect`. All Photon
  values are named `Game...`.
- Missions with friends are peer-to-peer. The party leader runs a `ServerGame`
  (`Vertigo.Snowbreed.Server.ServerGame`, line 494765) in the same process and starts
  `StartPeerToPeerServer`. `ClientSceneSwitcherGameSystem.<TrySwitchScene>d__41` (around line 129720)
  holds `isPartyLeader`, `ServerNetwork serverNetwork`, `natTraversalMatchGuid`, `photonRegion` and
  `PeerToPeerServerInformation serverInformation`. `ServerNetwork` has `defaultMaxPlayers = 8`.
- Host migration exists (`HostMigrationStartServerSystem`, `EClientDisconnectReason.MigratingHost`).

### 2.4 Photon members (Photon.Realtime and ExitGames.Client.Photon)

`Photon.Realtime.LoadBalancingClient` (line 1036872):

- `LoadBalancingPeer LoadBalancingPeer { get; set; }`
- `ClientState State { get; set; }`. `ClientState` (line 1036719) has Joined=9, Disconnected=14,
  ConnectedToMasterServer=15, PeerCreated=0.
- `ServerConnection Server { get; set; }`: MasterServer=0, GameServer=1, NameServer=2.
- `bool IsConnected`, `bool IsConnectedAndReady`, `bool InRoom`, `bool InLobby`
- `Room CurrentRoom`, `Player LocalPlayer`, `string UserId`, `string NickName`
- `string AppId`, `string AppVersion`, `string CloudRegion`, `string CurrentCluster`,
  `string CurrentServerAddress`, `string GameServerAddress`, `string MasterServerAddress`
- `DisconnectCause DisconnectedCause`
- `event Action<EventData> EventReceived` (`add_EventReceived`), `event Action<ClientState, ClientState> StateChanged`
- `void AddCallbackTarget(object)`, `void RemoveCallbackTarget(object)`
- `virtual bool OpRaiseEvent(byte eventCode, object customEventContent, RaiseEventOptions, SendOptions)`

`Photon.Realtime.Room : RoomInfo` (line 1038960): `Name`, `PlayerCount` (byte), `MaxPlayers`,
`IsOpen`, `IsVisible`, `MasterClientId`, `Dictionary<int, Player> Players`, `PlayerTtl`,
`EmptyRoomTtl`, `PublishUserId`, `SuppressRoomEvents`, `AutoCleanUp`, `IsOffline`.
`RoomInfo.masterClientId` is a public field (0x48).

`Photon.Realtime.Player` (line 1038521): `ActorNumber`, `IsLocal` (public field), `IsMasterClient`,
`UserId`, `NickName`, `IsInactive`, `CustomProperties`.

`Photon.Realtime.LoadBalancingPeer : ExitGames.Client.Photon.PhotonPeer` (lines 1037727, 1217974).
PhotonPeer has:

- Always counted: `long BytesIn`, `long BytesOut`, `int RoundTripTime`, `int RoundTripTimeVariance`,
  `PeerStateValue PeerState`, `string ServerAddress`, `string ServerIpAddress`,
  `ConnectionProtocol UsedProtocol`, `int QueuedIncomingCommands`, `int QueuedOutgoingCommands`,
  `int ResentReliableCommands`, `int SentReliableCommandsCount`, `int PacketLossByCrc`.
- Only filled while `bool TrafficStatsEnabled { get; set; }` is true (Photon SDK behaviour, inferred
  from the SDK, not visible in the dump): `TrafficStats TrafficStatsIncoming`,
  `TrafficStats TrafficStatsOutgoing`, `TrafficStatsGameLevel TrafficStatsGameLevel`,
  `long TrafficStatsElapsedMs`.
- `TrafficStats` (line 1220338): `TotalPacketCount`, `TotalPacketBytes`, `TotalCommandBytes`,
  `TotalCommandCount`, `ReliableCommandCount`, `UnreliableCommandCount`, `FragmentCommandCount`,
  `ControlCommandCount`, `TimestampOfLastAck`.
- `TrafficStatsGameLevel` (line 1220065): `EventCount`, `EventByteCount`, `OperationCount`,
  `OperationByteCount`, `TotalIncomingByteCount`, `TotalOutgoingByteCount`, `TotalMessageCount`,
  `LongestEventCallbackCode`.

`TrafficStatsEnabled` has a setter, so a mod can switch it on without a patch.

### 2.5 Events and unknown event codes

- The game's own Photon event codes are `Vertigo.Networking.EPhotonRealtimeEventType` (byte,
  line 1040857): Default=0, Test=1.
- Photon's reserved codes are in `Photon.Realtime.EventCode` (line 1037964): Join=255, Leave=254,
  PropertiesChanged=253, ErrorInfo=251, CacheSliceChanged=250, AppStats=226, LobbyStats=224,
  AuthEvent=223, plus 227–230.
- `PhotonTransceiver.OnEvent(EventData)` (slot 7, `IOnEventCallback`), private
  `HandleDataEvent(EventData)` and private `bool TryHandlePhotonEvent(EventData)` exist. The send
  side uses `PhotonSendJob { ActorId, Buffer, ByteCount, Connection, Channel, IsReliable }` and
  `SendOptionsExtensions.SendReliableUnsequenced` / `SendUnreliableUnsequenced`.
- The string pool next to `PhotonTransceiver.cs` holds `"TryHandlePhotonEvent"`,
  `"PhotonThreadUpdate"`, `"[{0}] Unknown Photon {1}: {2}"` and `"EventCode"` (stringliteral.json,
  entries 815–827).
- `ExitGames.Client.Photon.EventData` (line 1218572): `byte Code`, `int Sender`, `object CustomData`,
  `ParameterDictionary Parameters`.
- No game type outside Vertigo.Networking references `LoadBalancingClient`, `OpRaiseEvent` or a
  Photon event code. Photon Chat (`ChatClient`) is compiled in but no game field holds one.

### 2.6 Room options

- `RoomOptions` (line 1038173) has `Plugins` (string[]), `PublishUserId`, `CleanupCacheOnLeave`,
  `SuppressRoomEvents`, `MaxPlayers`, `PlayerTtl`, `EmptyRoomTtl`, `IsOpen`, `IsVisible`.
- The connectors keep `private readonly EnterRoomParams roomConfig` (`PhotonRealtimeClientConnector`
  0x50, `PhotonRealtimeServerConnector` 0x50) and `AppSettings config` (0x48).
- `EventCaching` and `RaiseEventOptions.CachingOption` exist as Photon types only.

### 2.7 PartyGameSystem

`Vertigo.Snowbreed.Client.PartyGameSystem` (line 110217, `Il2CppSnowbreed.Client.dll`):

- Properties: `IsLocalUserPartyLeader`, `IsInParty`, `IsInPvpParty`, `IsInPrivateParty`,
  `IsInLobbyOrPlaying`, `FirebaseParty Party`, `string PartyId`, `Vertigo.Firebase.User LocalUser`,
  `PlayerInfo LocalPlayerInfo`.
- `Vertigo.Firebase.FirebaseParty` (line 1211554): `LeaderUserId`,
  `Dictionary<string, FirebasePartyUser> Users`, `OpenSlots`, `IsInGame`, `SessionId`, `TeamSize`,
  `RoomCode`, `Joinability`. Party size is `Party.Users.Count`.
- `Vertigo.Firebase.FirebasePartyUser` (struct, line 1211839): `UserId`, `DisplayName`, `Platform`.
- It is an `IGameSystem`. Game systems live in `Vertigo.GameInstance` (line 687629):
  `List<GameInstance.GameSystem> systems` (0x10), `Dictionary<Type, GameInstance.GameSystem>
  systemsByType` (0x18), `T GetSystem<T>()`, `ERetrieveGameSystemResult TryGetSystem<T>(out T)`,
  `bool HasSystem<T>()`. `GameInstance.GameSystem.System` returns the `IGameSystem`.
- Static entry points: `Vertigo.Game.Instance` (current instance), `Vertigo.Game.GetSystem<T>()`,
  `Vertigo.Snowbreed.Client.ClientGame.Instance` and `ClientGame.Exists`.

### 2.8 Remote player body and hands to host and actor

- `Vertigo.Snowbreed.HandBehaviour` (line 26143) has `private Entity pawn` (0xE8).
- `Vertigo.Snowbreed.PlayerBodyBehaviour` (line 27928) has no Entity field. It has
  `private NativeEntityPositionModule nativeEntityPositionModule` (0x1A8). That type is a
  `Vertigo.ECS.Module`, and `Module.Entity` (line 706009) returns its owner Entity.
- The pawn of a player is a `Vertigo.Snowbreed.Client.ClientPlayerEntity : Entity` (line 120716).
  It exposes `SnowbreedIdentityModule`, `BodyReferencesModule` (with `LeftHandBehaviour`,
  `RightHandBehaviour`, `HeadBehaviour`), `FirebaseUserModule` and others as properties.
- `Vertigo.Snowbreed.Client.FirebaseUserModule` (line 112075): `Host Host` and
  `Nullable<Vertigo.Firebase.User> FirebaseUser`. `User.UserId` is the Firebase user id. This is the
  same id that keys `FirebaseParty.Users`.
- `Vertigo.Snowbreed.SnowbreedIdentityModule` (line 566268): `SlotId`, `PawnName` (IString),
  `Platform`, `PlayerVRType`. Base `Vertigo.VRShooter.PlayerIdentityModule`: `IsLocal`,
  `IsSpectator`, `IsAI`.
- `Vertigo.Snowbreed.PlayerNetworking` (line 25589): `MirroredDictionary<Host, Entity> pawnsByHost`
  (0x68), `TryGetHostForPawn(Entity, out Host)`, `TryGetPawnForHost(Host, out Entity)`. It is reached
  through `SnowbreedPlayerGameSystem.PlayerNetworking` (line 122365).
  `SnowbreedPlayerGameSystem` also has `LocalPawn` and `RemotePlayers`.
- `Vertigo.Networking.Host` (line 1042800): `HostId`, `IsServer`, `IsLocal`, `Ping`, internal
  `Bus Bus`. `Bus` (line 1066302): `Connection Connection`, `RemoteHost RemoteHost`,
  `LocalHost LocalHost`. `PhotonRealtimeConnection` (line 1040359): `ActorId`, `RoomName`,
  `Region`, `ConnectionType` (`EPhotonConnectionType` Cloud=0, Server=1).
- `Vertigo.Firebase.FirebaseUserToNetworkMappingSystem` (line 1207909) maps `Host` to Firebase
  `User` and back (`TryGetFirebaseUserForHost`, `TryGetHostForFirebaseUserId`).

## 3. Runtime paths a mod can read without patches

Each hop gives the exact member name. "(static)" marks a static member.

1. Client NetworkManager:
   `Vertigo.Snowbreed.Client.ClientGame.Instance` (static) → `GetSystem<ClientNetwork>()` →
   `manager` (NetworkGameSystem field) → `PhotonTransceiver` → `Client` (LoadBalancingClient) →
   `LoadBalancingPeer` (PhotonPeer). Alternative to the generic call: walk `GameInstance.systems`
   and `TryCast<ClientNetwork>()` on each `GameSystem.System`.
2. The live transport of the local client:
   `ClientNetwork.Client` (Vertigo.Networking.Client, may be null) → `Bus` → `Connection` → `Type`
   (`Connection.EConnectionType`). Or `Client.ServerHost` (RemoteServer) → `Bus` → `Connection`.
   If the connection is a `PhotonRealtimeConnection`, read `ActorId` (the host's actor) and
   `RoomName`.
3. Which connector types were tried and won:
   `ClientNetwork.clientConnectionHelper` → `attemptedConnectionTypes`,
   `succeededConnectionTypes`, `CurrentClient`.
4. Host side, only on the party leader:
   `Vertigo.Snowbreed.Server.ServerGame.Exists` (static) → `ServerGame.Instance` (static) →
   `GetSystem<ServerNetwork>()` → `Server` (Vertigo.Networking.Server) → `ConnectedHosts`
   (RemoteHost list) → each `HostId` and `Bus.Connection`. Also `manager.PhotonTransceiver.Client`
   for the room the server created, and `manager.PhotonTransceiver.connectionsByActorId`
   (actor → Connection → `Bus.RemoteHost.HostId`).
5. Self-hosted hub: `Vertigo.Snowbreed.Hub.HubGame.IsActive` (static) → `HubGame.Instance` →
   `GetSystem<HubNetwork>()` → same as path 4.
6. Hub state: `ClientGame.Instance.GetSystem<HubServerResolverGameSystem>()` →
   `HubConnectionState`, `IsConnectingToSelfHostedHub`.
7. Singletons: `Vertigo.Networking.NetworkTransportTransceiver.IsInitialized` (static);
   `Vertigo.Networking.OfflineTransceiver.HasInstance` (static) then `Instance` →
   `ActiveConnections`.
8. Party: `ClientGame.Instance.GetSystem<PartyGameSystem>()` → the properties in 2.7.
9. Body or hand to Firebase id, host id and actor:
   `HandBehaviour.pawn`, or `PlayerBodyBehaviour.nativeEntityPositionModule.Entity` →
   `TryCast<ClientPlayerEntity>()` → `FirebaseUserModule` → `FirebaseUser.Value.UserId` and
   `Host.HostId`. Then on the leader only, path 4 gives `HostId` → `Bus.Connection` →
   `PhotonRealtimeConnection.ActorId`.

Avoid touching `OfflineTransceiver.Instance` before `HasInstance`. `SessionLived<T>` has a
`CreateValueFunc`, and `OfflineTransceiver.<>c.<.cctor>b__25_0` returns a new instance, so the
getter can create one. Use `ServerGame.Exists` and `HubGame.IsActive` for the same reason.

## 4. What is inferred

- Each `NetworkGameSystem` creates its own `NetworkManager`, because its constructor takes none. So
  on the party leader there are two `LoadBalancingClient`s: one under `ClientNetwork` (likely idle)
  and one under `ServerNetwork` (the one that creates the room). The leader's own client probably
  joins its server through the offline connector.
- `PhotonTransceiver` creates its `LoadBalancingClient` and its thread in the constructor (both are
  readonly). So `Client` is never null, even when Photon is not used. `State`, `InRoom` and
  `CurrentRoom` tell whether Photon is live.
- `PhotonTransceiver` sends game packets with `OpRaiseEvent` using event code 0
  (`EPhotonRealtimeEventType.Default`), targeted at one actor (`PhotonSendJob.ActorId`).
- `OnEvent` calls `TryHandlePhotonEvent` first for Photon's reserved codes. Then it calls
  `HandleDataEvent` for code 0. Any other code is logged as `"[...] Unknown Photon EventCode: N"`
  and dropped. A mod event with a code from 2 to 199 should therefore cost a log line on vanilla
  peers and nothing else. Code 0 would be parsed as game packet data and must never be used.
- Photon callbacks, including `EventReceived`, fire on the Photon thread (`PhotonThreadUpdate`), not
  on Unity's main thread.
- A client likely starts all connectors at once and keeps the first that connects
  (`ConnectionStack`, `succeededConnectionTypes`). Direct or relay may win over Photon.
- On a non-leader client, remote players are synchronized hosts. Their `Bus.Connection` is probably
  the client's single connection to the leader. So a non-leader cannot get another player's actor
  number from the Vertigo layer. It would need `CurrentRoom.Players`.
- The hub never uses Photon.

## 5. What is unknown

- The `RoomOptions` the connectors build: `Plugins`, `PublishUserId`, `CleanupCacheOnLeave`,
  `MaxPlayers`, `IsVisible`. These are set in method bodies.
- Whether Photon `AuthValues.UserId` or `NickName` is set to the Firebase user id. This decides
  whether `Player.UserId` can be matched to `FirebaseUserModule.FirebaseUser.UserId`.
- Whether `PhotonTransceiver` sends `byte[]` or `ByteArraySlice`, and with which `RaiseEventOptions`.
- How often each transport wins in practice.
- The exact branch order inside `OnEvent`, and whether an unknown code throws.

## 6. What still needs a two-player test

1. On both machines, log path 2 (`Connection.Type`) in a mission. Also log path 3. This shows which
   transport won.
2. On both machines, log `PhotonTransceiver.Client.State`, `InRoom`, `CurrentRoom.Name`,
   `PlayerCount`, `MasterClientId` and `LocalPlayer.ActorNumber`. Do it for both NetworkManagers on
   the leader.
3. Dump `CurrentRoom.Players` (`ActorNumber`, `UserId`, `NickName`) and compare with
   `FirebaseUserModule.FirebaseUser.UserId` of each remote pawn.
4. Read `Room.PublishUserId`, `AutoCleanUp` and the connectors' `roomConfig.RoomOptions.Plugins`
   through the interop fields (`PhotonRealtimeServerConnector.roomConfig`). The connectors can be
   found through `Server.connectors` on the leader.
5. Only after 1–4: send one `OpRaiseEvent` with a code like 150 from one machine and watch the other
   machine's log for `Unknown Photon`. Subscribe to `EventReceived` on the receiver and confirm the
   payload arrives. Do this with a vanilla peer too.
6. Turn on `TrafficStatsEnabled` and compare `BytesIn`/`BytesOut` with the TrafficStats totals.

## Runtime recon in CustomAvatars 0.5.0

`src/CustomAvatars/NetWatch.cs` reads the paths above once a second and writes `Net` lines to the
session log (a change line whenever the transport, the Photon state or room, the hub connection or
the party changes; a summary every 10 s with the Photon byte counters) and a `Net` block to
status.md. It reads only:

- `ClientGame.Exists`, then `ClientGame.Instance`, then the game systems in `GameInstance.systems`,
  each cast with `TryCast` to `ClientNetwork`, `HubServerResolverGameSystem` and `PartyGameSystem`
  (no generic `GetSystem<T>()` call);
- `ClientNetwork.Client.ServerHost.Bus.Connection.Type` and, for a `PhotonRealtimeConnection`, its
  `ActorId`, `RoomName` (hashed) and `Region`; `clientConnectionHelper.succeededConnectionTypes` and
  `AttemptCount`;
- `ClientNetwork.manager.PhotonTransceiver.Client`: `State`, `Server`, `InRoom`, `CurrentRoom`
  (`Name` hashed, `PlayerCount`, `MaxPlayers`, `IsOpen`, `IsVisible`, `MasterClientId`,
  `PublishUserId`), `LocalPlayer.ActorNumber`, and `LoadBalancingPeer.BytesIn`, `BytesOut` and
  `RoundTripTime`. `TrafficStatsEnabled` is read but never set, so packet counts appear only if the
  game itself has switched them on;
- `PartyGameSystem.IsInParty`, `IsInPrivateParty`, `IsLocalUserPartyLeader`, `IsInLobbyOrPlaying`,
  `Party.Users.Count` and `PartyId` (hashed).

The Photon client runs on its own thread (`photonClientThread`); these reads happen on Unity's main
thread and may see a value mid-update. They are plain reads of numbers and references, so the worst
case is one stale or torn line in the log. Nothing is sent, nothing is patched and nothing is written.
