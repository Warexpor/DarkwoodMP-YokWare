# Architecture

How the mod is put together, and the rules a change has to follow. For
the co-op design rules themselves (who owns what, and how each gameplay area
behaves), see [HOW_COOP_WORKS.md](HOW_COOP_WORKS.md).

---

## Source layout (`DarkwoodMP.Mod/`)

| Folder | What lives there |
|---|---|
| `Bootstrap/` | Loader entry points (BepInEx `DWMPEntry`, MelonLoader `MelonModMain`), `ModRuntime` (start/stop, patch application, reset registrations), `PluginInfo` (the single source of version and protocol), `AddOnApi` (all the manual-saves add-on may call: session state, save rules, the crash-safe save-set copy, a slot's co-op files). |
| `Harmony/` | Patch application per class (`PatchApplier`), the `[OptionalPatch]` marker, coroutine helpers. |
| `Networking/` | `LanNetworkManager` (the network component), transports, dispatch, messages, session services. |
| `Networking/Transport/` | `IPeerTable` with `LanPeerTable` (LiteNetLib) and `SteamPeerTable` (SNS + host-password gate). |
| `Networking/Steam/` | Steam lobby and SteamNetworkingSockets backend. |
| `Networking/Dispatch/` | The inbound handler table and the host relay. |
| `Networking/Messages/` | Wire message structs and `NetMessageType`. |
| `Networking/Session/` | Handshake, late join, save sync, world identity, `SessionState` / `LinkState`. |
| `Networking/Services/` | World save share, client backups, host migration, entity broadcast/interpolation, reset registry. |
| `Domains/<Area>/` | Net handlers and sync services per gameplay area (Combat, Dialogue, Doors, Dream, Inventory, Map, Night, Players, World), plus `Diagnostics` (the desync check, the test pilot; the pilot is built in only with `-p:Pilot=true`). |
| `Domains/<Area>/Patches/` | Harmony patches for that area. |
| `Core/` | Pure policy helpers (unit-tested), death state, guards, gameplay constants. |
| `Audio/` | Peer and world sound routing, voice chat (`VoiceMic` capture, `VoiceCodec` over the Opus port in `ThirdParty/Concentus`, `VoiceChatService` proximity, walkie and radio), per-player voice volumes. |
| `Items/` | Mod-added items (`WalkieItem`: the walkie template, icon and workbench recipe). |
| `UI/` | Multiplayer screens (`MultiplayerScreens`), title and pause menu injection, chat HUD, nameplates, spectator mode. |
| `UI/VanillaMenu/` | Menu screens cloned from the game's own menu pieces: `VmScreen`, `VmBuilder` (rows, sliders, key and text fields), `VmSettingsPage` (Apply, Revert to default, the apply-changes question). Shared with the manual-saves add-on. |
| `Patches/`, `Config/`, `Logging/` | Cross-cutting patches (save path, world gen share, pause); `ModConfig` and its loader-agnostic store; `ModLog`. |

---

## Wire

- Every packet is one type byte (`NetMessageType`) plus the message body. Each
  message struct has `Serialize(NetWriter)` and a static `Deserialize(NetReader)`
  that reads exactly what `Serialize` wrote. There are no optional trailers:
  peers on another protocol are refused at the handshake, so `HandshakeMessage`
  is the only tolerant reader.
- Any wire change (a field added, removed or reordered, or a new message id)
  bumps `PluginInfo.ProtocolVersion`. New ids go after the current highest.
  The highest assigned message ID is 185 (`WorkbenchCraft`). Voice uses message 129.
- The product version in `PluginInfo.Version` appears in the multiplayer UI,
  handshake, logs and ZIP filenames. Loader registration and numeric DLL
  metadata use `PluginInfo.LoaderVersion`. The `-RO` suffix marks the first
  Reoccurring Nightmare compatibility build.
- Both ends compare the game edition in the handshake. The host waits for a
  matching protocol and edition before sending world data.
- Reoccurring Nightmare world packages include the host's profile options and
  campaign preferences. The profile options are copied into the received slot.
  The preference values are read from that slot's co-op metadata when playing
  the campaign. The package records both the values and which keys exist. Players
  keep their own unlocks and settings in Unity.
- A client can receive the host clock during the title-screen handshake. It
  records the prologue hold immediately and applies the world clock once the
  local profile and player location exist. The host sends the clock again
  during late-join sync and continues sending it during play.
- The overhaul's mounted flashlight charge travels with inventory metadata in
  both container updates and ground drops. Receivers apply the charge after
  restoring the weapon's upgrades.
- The joiner plays its prologue offline while the host holds Day 1. The
  prologue watchdog leaves the dream prepared while `OutsidePadSlots` is
  still loading its first tutorial scene.
- `NetMessageType` attributes:
  - `[Forwardable]`: a client may send it; after the host applied it, the host
    relays the body to the other clients.
  - `[ForwardablePlayer]`: same, wrapped in `RemotePlayerForward` so receivers
    know which player it came from.
  - `[HostOnly]`: only the host sends it; the host drops it unread from clients.
    A type is never both host-only and forwardable (a test checks this).

## Reoccurring Nightmare integration

At startup, YokWare identifies v1.1g by matching the SHA-256 hashes of the
loaded `Assembly-CSharp.dll` and `resources.assets`. One matching file, or an
overhaul code marker with a different pair, blocks multiplayer. Installs with
neither marker nor matching file follow the vanilla path. This detection is
specific to Reoccurring Nightmare.

On a verified install, `EnableNightmarePlaytest` selects the multiplayer
patches at startup and is required on the host and every client. The
Multiplayer setup screen and the Nightmare co-op settings screen write the
same preference for the next launch. A verified Steam install can receive
invites before enabling co-op and uses them to open setup. With co-op disabled,
the overhaul still gets its own save root,
shared campaign preferences and chapter reader. The bounded waypoint search
and creature sight cleanup also apply to solo play.

The Harmony patch classes name the game methods they modify. Their `Prepare`
checks select the code for the installed edition. Transpilers with specific
call sites check that the expected instructions are present. A critical patch
failure blocks LAN and Steam sessions, including invite and reconnect paths.
For example, the night spawner reads the native scenario's species and spawn
rules on the host. YokWare runs those rules around each occupied hideout and
sends the resulting creatures and effects through its existing entity and
night-event messages.

## Inbound dispatch (`Networking/Dispatch/`)

Each message type registers exactly one handler, once, in `Awake`:

```csharp
On(NetMessageType.DoorOpen, DoorOpenMessage.Deserialize, m => DoorHandlers.HandleDoorOpen(m));
OnRaw(NetMessageType.LocationEnter, payload => { /* stamp sender, then RelayStamped(...) */ });
```

`ProcessInboundMessage` then, for every packet:

1. On the host, drops it if the sender is unknown or refused, has not completed
   its handshake (anything but `Handshake`), or sent a `[HostOnly]` type.
2. Runs the handler inside `NetworkApplyGuard` (`IsApplyingRemoteState` is true
   for *every* inbound message, so it never means "came from the host").
3. Relays a forwardable client message unless the handler threw, could not
   parse it, or called `SuppressRelay()`. `RelayStamped(...)` replaces the raw
   body with a host-corrected copy. The relay keeps the inbound delivery method.
4. Clears all per-message state. `CurrentReceivePlayerId` is the sender only
   while a handler runs; it is -1 everywhere else, so deferred work must carry
   the sender itself.

Host handlers use `CurrentReceivePlayerId > 0` to mean "a client sent this",
validate against the host's own world, and on rejection call `SuppressRelay()`
(and send the client a correction or refund where the client acted
optimistically).

## Sending

`LanNetworkManager` exposes `SendToPlayer`, `SendToAll`, `SendToAllExcept`,
`Broadcast` (host: everyone, client: the host) and the hot-path variants
(`BroadcastHot`, `SendRawToReadyPeers`). All of them go through one fan-out
loop over the active `IPeerTable`, which skips refused peers and (Steam) lobby
members that have not proved the host password. A packet is built once in a
pooled writer (one per nesting depth) and every peer send copies its bytes at
once, so nothing may keep a reference to a packet buffer after the send call.
Hot senders cache their write delegates instead of capturing locals per call. Unreliable streams are chunked
below the MTU by their senders; LAN promotes an oversized unreliable packet to
reliable as a backstop, and the Steam reliable backlog is capped per connection.

## Session lifetime

- `ModRuntime.Network` is the one way to reach the network manager (null when
  the mod is not running). `NetGuard.Connected/Host/ConnectedHost(out net)` is
  the standard check at the top of a sync patch.
- Per-peer bookkeeping lives in `LinkState` (replaced whenever the transport
  stops: network stop, host migration, soft reconnect) inside `SessionState`
  (replaced on `StopNetwork`). Add new per-peer or per-session collections there
  instead of to `LanNetworkManager`.
- Static state: register a reset with `NetworkResetRegistry` in
  `ModRuntime.RegisterNetworkResets`, or mark the declaration `// process-scoped` (or
  `// reset-in: Method` when another partial resets it). `StaticStateResetTests`
  fails on any static in the runtime folders that does neither.

## Harmony patches

- Patches are applied class by class. A class that fails is logged by name; if
  it is not `[OptionalPatch]`, Host and Join are refused for that run.
- Every patch no-ops outside a session unless it is pure vanilla parity. The one
  exception is the cosmetic seeding (`Sync.CosmeticRolls`): it also runs offline in a
  co-op world (a slot with `savcos.dat`), so a co-op world keeps its looks between
  sessions. A single-player world runs as vanilla.
- A flag set in a Prefix and cleared in a Postfix also needs a Finalizer
  (Harmony skips the Postfix when the original throws). A Prefix that skips an
  `IEnumerator` method assigns `__result`. A Finalizer that returns null must
  test for a specific exception type. `HarmonyPatchRulesTests` checks all three.
- Some hot targets have one patch class that runs every feature in a fixed order
  (`Core.AddPrefab` per overload, `DialogueWindow.displayNextBoard`); add to
  those classes instead of adding a second patch on the same method.

## Tests (`DarkwoodMP.PathB.Tests/`)

The test project compiles the pure parts of the mod (policy helpers, every
message file, the wire codec) against small stubs for the few game types they
touch, plus whole-tree rule tests that read the sources:

- `WireSymmetryTests`: every message re-serializes to the same bytes with nothing
  left unread; `CarriedStateRoundTripTests` / `MessageRoundTripTests`: values
  survive the wire.
- `DispatchCoverageTests`: every message type has exactly one handler.
- `HarmonyPatchRulesTests`, `StaticStateResetTests`, `ProductInvariantTests`:
  the rules above, plus a few tree-wide bans.
- `ReleaseConsistencyTests`, `ConfigDocTests`: version, README, CHANGELOG and
  CONFIG.md agree with the code.

CI runs them on every push and pull request to `dev` and `main`. The mod DLL
itself needs a local game install to build (see the README).
