# Co-op coverage checklist

A code-coverage and runtime-verification checklist per gameplay area of YokWare
Branch. For the rules themselves see [HOW_COOP_WORKS.md](HOW_COOP_WORKS.md).

**Current baseline:** the product version and protocol in the README, message IDs
as listed in `NetMessageType.cs`, host-authoritative N-player LAN. Steam uses the same
message contracts through its separate networking transport.

Code coverage and runtime coverage are different:

- **Code covered** means the current source contains the intended authority and
  apply path.
- **Runtime pending** means a Unity dual-box or three-player check is still
  required.
- **Deferred** means the behavior is intentionally not implemented or is
  outside the current stabilization scope.

---

## Verification rules

For each domain, check:

1. host action observed by every client;
2. client action observed by the host and other clients;
3. a third player joining while the domain is active;
4. disconnect and reconnect cleanup;
5. players in different locations when location state matters;
6. duplicate, delayed, malformed, or out-of-order packets.

State must be keyed by `PlayerId`. Host fan-out must reach every ready peer,
not only the first connection. A late join must receive the relevant bulk
state without changing existing players' state.

---

## Coverage summary

| Domain | Main code paths | Current status |
|---|---|---|
| Session and handshake | `LanNetworkManager`, `ConnectionBackend`, `HostMigration`, `LinkLossReconnect` (a client that lost the host dials it again for `ReconnectSeconds`, keeping its world, before migration; HUD/chat notices) | Code covered; runtime pending |
| World share and saves | `WorldSaveShareService` (chunks paced by each recipient's link backlog; Steam links raise their own send rate, `SteamCoopTransport.SendRate`), `ClientStateBackup` (also written by a client on leave / link loss), `SaveSyncPatches`, `CampaignFiles` (a manual save slot keeps every player's character and the co-op records of its own save) | Code covered; runtime pending |
| Clock and pause | `ClientTimeAuthorityPatches`, `SleepSyncPatches`, `TimeSync`, `WeatherSync` (Rain/Lightning/fog host→client), `NoWorldPausePatch` (menus do not pause; the skill wheel's 0.2x slowdown is skipped in co-op) | Code covered; runtime pending |
| Flags and reset | `FlagSyncPatches` (story sync; `player_in*` local-only ephemeral), achievements ride the same channel (`achievement:` names, every peer grants locally), `NetworkApplyGuard`, `NetworkResetRegistry` | Code covered; runtime pending |
| Player state | `PlayerStateMessage`, player proxy and animation paths; the stand-in plays positions back on the sender's beat (`RemotePoseTimeline`, unit tested); players push each other through the pushed player's own game (`PeerPush`, `CoHold` mode 5) | Code covered; runtime pending |
| Prologue and new characters | `PersonalPrologue` (each player's own prologue, day 1 held while anyone is in it), `PrologueFreshCharacterOvenPatch` (a new character's home) | Code covered; runtime pending |
| Night death and spectating | `DeathStateTracker` (held night death, morning release home; a down-and-eligible party at the morning edge runs the permadeath outcome instead), `SpectatorModeController` (F4, follow a living player; a living spectator's body stays put and can be hurt, a hit returns to it), night body and bag (`PlayerCorpses`, `NightBodyBag`) | Code covered; runtime pending |
| Party characters and homes | `PartyCharacter` (177, every copy keeps every player's character), `OvenHomes` (the party moves home together; a player at home when it leaves stays; walking into a lit hideout by day makes it that player's home), `PartyHomeMoves` (178, the moves kept with the world for players who missed one) | Code covered; runtime pending |
| Oxygen tanks (chapter 2) | `OxygenTankParty`, `OxygenTankSet` (174), `OxygenTankRecords` (176) | Code covered; runtime pending |
| Entity AI and snapshots | `EntityStateBroadcastService` (20 Hz near remotes, host clock), `ClientEntityInterpolationService` (host-timeline interpolation), `DefenderAttackPatches` + `EnemyAttackNetHandlers` (enemy attacks judged by the defender), `ClientAIDisablePatches`, `BirdAreaSyncPatches` (host birds + proxy presence), `PorterSpawnerSyncPatches` (host porter + multi-avatar `InSightOfPlayer`), `CharacterSpawnPointSyncPatches` (host actuallySpawn) | Code covered; runtime pending |
| Physics and world objects | `WorldPhysicsSyncService`, door, generator, trap, drag, ChainParent (`ChainState` 134), ShadowArmor (`ShadowArmorState` 135), world Burn (`WorldBurnState` 137), Infection via `EntitySpawn` 86, RandomObject/Object/ObjectPool/SpawnPrefab/RandomSpawnArea/CharacterSpawnPoint host-auth, `GameEventsBulk` destroyOnFire latch, early-gen `WorldGenerator`/`WorldChunk`/`ObjectPoolSpawnerController` host-auth, EventTriggers sight `AnyInSight` | Code covered; runtime pending |
| Locations and grids | `LocationEnter` / `LocationExit`, location visibility patches, `LocationTransport` (a client's use of any action that carries it into a location, with the landing point), `StuckRecovery` (back to the hideout) | Code covered; split-map runtime pending |
| Map discoveries | Live msg 69 from a 2 s `isOnMap` scan of the local map (vanilla `Map.showElement` is inlined, so no patch on it), late-join `MapStateSync`, each piece by name + place (`MapPieceWire`); a joining client sends its earlier finds | Code covered; runtime pending |
| Party map board (pins, pings) | `MapPinRequest` (166) → host → `MapPinEvent` (167); late join in `MapStateSync`; `Sync.MapPinBoard` | Code covered; runtime pending |
| Inventory and containers | container, dropped-item, death-bag, journal, trade, UniqueItemSpawner TeddyBear, InventoryRandom, Feeder **116** / Lure **117**, ExperienceMachine (hideout oven) enable + flags | Code covered; runtime pending |
| Combat and threats | combat handlers, proxy damage, projectiles, shadows, night death, mid-fight ShadowArmor HP, Flame/molotov world Burn (137; Character/Player still 41/44), client gasoline pour (`GasTrailSpawn`) + client torch/melee ignite (`GasIgnite`), night scenario late-join latch (`ScenarioStateBulk` 138) | Code covered; runtime pending |
| Story and dialogue | `DialogOutcome`, `DialogTreeState`, `GameEventsFired` + late-join `GameEventsBulk` (136), Examinable **110** (host onExamine; DescriptionPool draw personal) | Code covered; runtime pending |
| Dreams and epilogue | `DreamSession`, `DreamSyncManager`, dream door and scene paths, `EpilogueNetHandlers` | Code covered (all-dead grace, chain roster, epilogue gate). Every dream played through by three players in the automated pilot (arrival, every trigger area and usable object, the Doctor chain); human playtest pending |
| Audio and spectator mode | player/entity audio, culling, spectator listener and grid | Code covered; runtime pending |
| Voice and walkie | `VoiceData` (129) in Opus (`VoiceCodec`, `ThirdParty/Concentus`), `VoiceMic`, `VoiceChatService` (proximity, radio channel, walkie speakers), `VoiceMicChain` (`RnNoise`, `VoiceResampler`), `WorldSoundPickup`, `PlayerState` `WalkieState` byte, `VoiceAlertsEnemies` on the host | Code covered; runtime pending |
| Names and chat | `PlayerName` (168), `PeerRoster` names, `Nameplates` (sight-tested), hover health bar (`PeerHealthBarHoverPatch`, `PlayerEffectSync` health), chat relayed and stamped by the host | Code covered; runtime pending |
| Multiplayer menus | `MultiplayerScreens` on `UI/VanillaMenu` (Host, Join, Settings, Voice, Host settings, world-copy picker), Apply / Revert to default | Code covered; runtime pending |
| Balance features | loot sharing (world containers and creature bodies only: not trade/crafting/oven panes, death bags or players' drops) and allowlisted dream NPC presence | Code covered; runtime pending |

---

## Current stabilization coverage

### Reoccurring Nightmare v1.1g

The opt-in build has explicit paths for edition checks, isolated campaign saves,
world transfer, profile modes, shared permadeath, night events and storms,
reinforced doors, attack context, mounted lights and Nail Bomb fuses. The
upstream [feature list](https://www.moddb.com/mods/darkwood-reoccurring-nightmare)
and [v1.1g notes](https://www.moddb.com/mods/darkwood-reoccurring-nightmare/news/v11g-patch-released)
set the scope for the overhaul's gameplay checks.

Windows GOG/BepInEx LAN passed the title handshake, Chapter 1 world download,
post-load reconnect, player proxies and shared clock with each copy as host.
These smoke runs started fresh profiles with the prologue skipped.

The longer Windows pilots exercised these paths in isolated saves:

- The host and joiner played their separate intro movies and both tutorial
  scenes. The joiner woke at the hideout, reconnected, and released the Day 1
  hold. An earlier run timed out during tutorial scene loading.
- A BepInEx host, BepInEx client and MelonLoader client agreed on the mode
  fields, unlock preferences, workbench rolls and one-life starting count in a
  fixture combining Ironman, Supernature, Expanded World and Gung-ho.
- The host and client both landed sickle hits on the same host-owned enemy.
  The remote final hit removed the enemy on the host. All three displayed the
  surviving player's night event state, split-hideout dawn and a fallen
  player's corpse until shared morning recovery.
- The host and client entered the bunker dream together. The client opened
  the corridor through the talking door and the host applied the event.
- After travelling to Chapter 2, both clients needed the host's world package
  to replace their initial generated layouts. All three agreed on the same 94
  named locations and coordinates after reconnecting.
- LAN refused a vanilla copy joining a Reoccurring Nightmare host before
  sending any world data. Both sides showed the installed editions.
- With the playtest disabled, a verified install loaded its saved world offline.
  The chapter reader stayed active, the co-op night spawner was skipped, and
  LAN and Steam launch invites were refused. With it enabled, two new clients
  joined a Day 4 dawn save and reconnected without replaying the morning event.
- A Windows release check ran a MelonLoader host and two BepInEx clients. One
  client quit at 8% of the Chapter 2 transfer, then rejoined its original slot
  from the encrypted chapter file. The other client completed the live handoff.
  Both empty-kit characters kept their own lives
  (four and three) while the host kept zero. A subsequent party chapter restart
  discarded the old character backups on all three copies.
- The MelonLoader host upgraded a workbench to level two and a BepInEx client
  upgraded it to level three. Each observer kept the bench open and saw the
  newly unlocked recipes. A second BepInEx client joined at level three and
  saw the same 17 unlocked and four future recipes.
- A three-copy Windows pilot ran at the Dry Meadow and Silent Forest hideouts.
  The late joiner received live Mutated Dogs, and the night included door
  knocking at both hideouts. The first run reached morning early after all
  three players fell. The repeat protected one survivor and ran the full
  night on the shared clock. The Silent Forest survivor gained 160 trader
  reputation, and the two fallen players returned to their own hideouts.
  One client stalled on the Day 4 reload while an NPC was searching under a
  roof for a waypoint. After the fix, all three copies reopened the same
  morning with their own day, life counts, and trader reputation intact.
- The Windows overhaul build initialized Steamworks with an authenticated
  Steam client and received confirmation of a private lobby. A two-account
  invite and join still needs a live check.
- The host and client reinforced different doors. Each observer saw type 200
  and 100/102 health, including the late-joining MelonLoader peer. Both host
  and client threw a Nail Bomb that reached the other side. A client who held
  one until detonation took the host's damage at that player's position. A
  retest loaded the scorch mark on the receiver. The late joiner picked up a
  dropped firearm with its original 42% mounted flashlight charge. The gun
  kept 42% through a shared cabinet transfer and a full client reconnect.
- Chapter 2 pilots armed existing wardrobes and exercised both initiators.
  The connected client and a later-joining observer received the Chomper from
  the host-triggered ambush. On the reverse run, the Chomper started with the
  triggering client as its target even though the host moved closer before it
  spawned.
- In a three-player Chapter 2 pilot, an unchased client could examine while
  the Tank chased the host. After the Tank switched to that client, the
  observer could still examine. The host rejected a request sent with stale
  chase state and restored the requester's examine flags. Examination worked
  for that player again when the chase ended.
- In a three-player LAN pilot, the host lit a flare before either client joined.
  Both clients saw the creature animate at 75% speed after joining and return
  to normal when the last flare was removed. Overlapping flares applied the
  slowdown once, and burning out the first left the slowdown in place. A
  nearby neutral creature kept its original movement and animation rates.
  A flare held by either the host or a client slowed the creature on the
  host. A client that left sync range dropped the cached slowdown and saw
  it again on returning while the flare was still burning.

- In a three-player LAN pilot on Protocol 87, all three Reoccurring Nightmare
  v1.1g instances applied 737 Harmony patch classes with zero critical or
  optional failures, reached the shared world, completed both late-join heavy
  bulks, teleported together, and shut down with zero mod errors or exceptions.

| Area | What still needs verification or implementation |
|---|---|
| Night population | `NightmareNightPopulation` runs the v1.1g spawn body per occupied hideout. A three-player BepInEx/MelonLoader pilot spawned Human Spiders at the two occupied hideouts. A client received 100/100 armor for a dynamically spawned Mutated Dog. A separate three-player armor pilot attached armor to a creature already in the world. A client light tick left it at 100, the host tick took it to 97, and a client hit took it below 80. The late joiner received the damaged armor and both clients saw it break. In the reverse direction the host's lethal hit sent just the break, which the client received. A client's own armor took a local light tick and broke locally. Check late join into a full night roster and the spawn and replacement rules for other species. |
| Daily mutators and dawn | The host's native `xtraSpawn` branch targeted a remote player, and a client could not consume its own ticket. The host reopened the pending ticket and consumed it by spawning a Mutated Dog around the remote player. The native mutator also set and cleared its ticket in a solo Hardcore run. At split-hideout dawn a fallen player received −20 reputation in one run and +20 at their new home in the next. A survivor received +80 and saturation. Check ambient moving lights and the remaining hazards. |
| Mode persistence and unlocks | Both clients had campaign unlocks absent from their personal preferences. Entering the shared epilogue granted six personal unlocks, including True Ironman, Dense Woods, Expanded World and Gung-ho. A surviving client became host in the epilogue and kept the shared bench rolls, modes and borrowed unlocks. A copied Day 3 slot retained the same settings after relaunch. Returning a client to the title and opening an empty slot let its native difficulty selector switch from Normal to Hardcore to Nightmare. Nightmare exposed six additional toggles. Check each toggle against a clean title profile and its corresponding unlock. |
| Lives and chapter transitions | Ironman client deaths reached zero lives and recovered at dawn. After fixing the delayed dead-slot marker, the client relaunched and continued the shared slot at zero lives. A life potion restored one life in that copy and granted none in a solo True Ironman fixture, whose defeat still deleted its slot on restart. Hardcore started with seven lives and respawned after death. Plain Nightmare started with five lives. A separate shared death stayed held across a disconnect and rejoin. A host who lost their last life while both clients survived returned at dawn, and the host saved the shared world. A later three-player wipe started the permadeath outcome on all peers. The Expanded World map transfer passed. A BepInEx client rejoined a MelonLoader host in Chapter 2 from the plain JSON chapter file without the Base64 error. Their four bench variant values, level-one recipe slots, and the Three's inventory and quantities at dawn matched. |
| Combat and shared items | A MelonLoader host confirmed two lethal hits from a BepInEx client with the combat mutator enabled. The first armed the attacker's personal buff and left the host's flag untouched. In Chapter 2 the client switched to burst mode and the host confirmed three hits from one trigger pull, with three rounds used. The host also fired three rounds per trigger pull. The moving target took no damage in the host-fired run. The homemade flamethrower damaged creatures from both roles, with matching damage on the receiving side. Check the later buff's visible effect, rush and chained attacks, stealth bleeding, the military flamethrower, and host-fired burst damage. Check battery and toolbox interactions initiated from a shared container, including a simultaneous take and reconnect. Verify a reinforced door and a cooked Nail Bomb with a third player joining during the action. |
| Scenes and transports | The BepInEx client triggered the bunker forest spirit. The MelonLoader host spawned it with that client as its target, and a third peer joined the running dream. After the wake fix, both clients, including the late joiner, returned from the church dream to the overworld with dream state cleared. Host migration passed in the epilogue. Two BepInEx peers joined the active road-home epilogue in sequence and reached the same pad as the MelonLoader host. Shared rain and fog reached the client. From the underground bunker the host started scripted rain and ran the scheduled Supernature storm while the client stayed outside. The client received the wind start and end while rain continued. The normal wind effect appeared and cleared. When a short storm ended before its delayed wind effect was due, the effect stayed gone. A Day 6 pilot kept the bunker dark while the outdoor client saw Dark Day lighting. Forced rolls produced the shadow wave, Banshee and forest spirit aboveground. A third peer received the live shadow during late join without taking on the targeted player's curse. In the repeat, the selected client received the two-shadow count and the wave cleared from both machines at the end of the window. A host aboveground still rolled its own native wave, visible to the client. A real Steam invite needs a second Steam account and installation. |
| Native parity pass (unit-tested, live playtest pending) | Scoped campaign checkpoints (`dwmp_nightmare.json`), ManualSaves slot RN state, personal Syringe B (`int2`) separation, restored non-progression skills (`enemyOfTheForest`, `electrician`, `cook`), level-4 dream slot gating, first-open container and lazy trader stock authority, `NightmareItemExtras` full item fidelity, map markers, location enter/cull/theft/padlock/cabinet/return-clock authority, intentional `timeFreeze` party clock holds, Weak Oven Nights, Sow kill and Talking Tree burning-villager spawns, `WormsSpawner` hideout resolution, outdoor host+client Dark Day targeting, Wolfman visibility departure, poison health-bar tint, Swamper 1.5x melee, Rabbit bites/loot, Feeder ambush, Lure drain, explosion 0.70x/Mutator 14, Third-Eye 451f exclusion / Hardened Torch radius, pellet cut rolls, RN footstep/silencer alert ranges, host-authoritative Generator hidden-loot examination + live/late-join `Examinable` strip, `Prefix`-captured `maxAmmo == 451` enemy barks, `Item.init` and `Character.Start` client startup RNG guards, same-frame scaled bloodsplat forwarding (`0.85–1.6x`), and 2D `ShadowArmor` nearest-player distance checks are implemented and unit-tested; live three-player human campaign soak, mixed BepInEx/MelonLoader, Linux case-sensitive, and two-account Steam invite playtests remain open before graduating out of playtest gating. |

### Ordered snapshots

`PlayerState`, `EntityState`, and `PhysicsState` carry sequence metadata.
Unreliable duplicate or older snapshots are rejected per sender and session.
Reliable physics events use a separate ordering stream.

Runtime checks still needed: reorder snapshots on both host and client paths,
cross a session reset, and verify a late unreliable update cannot overwrite a
reliable door, trap, or generator event.

### Saves and death bags

Check a vanilla save and the F3 save action during a client reconnect gap.
They should leave the world files alone until a host-coordinated save runs.
For an F3 slot, save just after editing a party pin, edit it again, then load
the slot offline and host that world. The board should reflect the save.

For death bags, drop two near each other and empty one as the host, then repeat
as a client with a third observer. Check the last item, the correct remaining
bag and any entrance marker. At night, check that the original bag still
contains the whole kit.

### Combat authority

The host derives the attacker from the receiving peer. It uses the host proxy
for attack origin and range checks (melee and ranged limits, attacker drift),
validates finite positions and damage, rate-limits each peer (hits and damage
per second), rejects attackers that are dead, night-dead or in a dream the host
is not in, accepts only known target types, and rejects unknown victims. A
rejected attack is never relayed. Client authority is trust-limited co-op, not
anti-cheat.

Runtime checks still needed: host attacks client, client attacks host, client A
attacks client B, melee and projectile paths, friendly fire on and off, and
dead or missing targets.

### Enemy attacks ("defender decides")

The host fans out every enemy attack frame near a remote player (`EnemyAttack` 147:
melee sensor, ranged `SensorType`, activity projectile). Each client re-creates it on
its own copy of the enemy; the copy can hit only that client's player. The host
original hits the host player, enemies and the world, and skips remote stand-ins.
Hits are reported back (`EnemyHitConfirm` 148) for blood and sound on the stand-in.
Client copies of enemies never fire their own attack frame (event 997). Aura,
flier dive, `Shooter`, explosions, shadows, traps and fire stay host-decided.

Runtime checks still needed: client dodge vs hit, repeated swings, ranged and thrown
enemies, 3 players next to one enemy, blood for a third player, late attack drop.

### Client AI suppression

Client suppression applies directly to `Sniffer` and `AIPath` components. It
does not require a `Character` component to be present.

Runtime checks still needed: inactive and component-only objects, remote
player proxies, and scene reloads.

### BirdArea presence

Host owns `BirdArea.Start` bird spawn and aggro routines. Clients skip Start
and local trigger side effects. Host trigger presence accepts `Player` and
`RemotePlayerProxy` (refcount so one peer leaving does not clear while another
remains). Proxy enterers are dove via `attackCharacter`, not host-only
`attackPlayer`.

Runtime checks still needed: host walks in, client walks in, both inside then
one exits, and birds visible/diving on the observing peer.

### PorterSpawner / InSightOfPlayer

Host owns Porter NPC spawn (`PorterSpawner.Start` / `waitToSpawn`). Clients
Prefix-skip both so independent out-of-sight timers cannot place a second
Porter. Host `InSightOfPlayer.checkSight` uses `HostPlayerIdentity.AnyInSight`
(local `Player.isInSight` OR each remote proxy as viewer via the same method).
Observation: entity snapshots.

Client bike-bell (`porterWhistle` → `Location.spawnPorter`): defers to host via
existing `ItemSpawn` type sentinel `porterWhistle`. Host places
`Events/porterSpawner`; personal consume stays on the caller. No new message id.

Runtime checks still needed: client alone near the volume (host treats proxy
FOV as in/out of sight), host-only Porter appear on peers, host near volume
cancels client-driven spawn path, client rings bike bell by day at hideout.

### Dream and world scoping

When a dream pad is active, dream objects are resolved under
`Dreams.dreamLocation`. Cleanup does not use a global name lookup because the
overworld and dream copies can have the same names.

Runtime checks still needed: dream entry, leave-door dialogue, cleanup,
re-entry, late scene loading, and a peer remaining in the overworld.

Before multiplayer outside-location transport, `OutsideLocationSpawnRepairPatch`
restores a missing `playerSpawn` reference from that location's direct `PlayerSpawn`
child, matching vanilla initialization. An absent location or absent child is not
reconstructed. This addresses one possible cause of the reported bunker transport
null reference; the original failure and doctor-to-bunker sequence need playtesting.

The radio tower's darkness and reveal volumes and both repeatable Road Home
entrances use the local player's area triggers. Test with one player still in
the tower volume while the other leaves, and enter each Road Home route with
overlapping arrivals in both role orders. The host chooses the village well's
layout before its slot reaches the clients. Test simultaneous first entry and
a late entry into an already spawned well. Re-enter after crossing back out, walk
into a trigger while the host spawns another player's pad, and leave the tower
while a mask tween is queued. For the well, interrupt the connection after slot
receipt, and check the host's own entry when a client's arrival is already
loading the well on the host.

### Packet validation and relay

`NetReader` bounds primitive and byte-array reads. Every message reads exactly
what it writes (the handshake alone is tolerant, so a peer on another protocol
still gets a clear mismatch); out-of-range counts are rejected as malformed, and
a malformed packet is never relayed. `WireSymmetryTests` round-trips every
message type.

Before any handler, the host drops traffic from unknown or refused peers, all
gameplay traffic from a peer that has not completed its handshake, and
`[HostOnly]` message types sent by a client. Client messages of `[Forwardable]`
types reach the other clients only after the host applied them; a handler that
rejects one calls `SuppressRelay()`, and a handler that corrects one relays the
host-stamped copy (`RelayStamped`). Relays keep the inbound delivery method.

Runtime checks still needed: truncated and oversized payloads through both
transports, a client sending a host-only type, and a third client observing a
rejected request.

### Session lifetime

Per-peer bookkeeping lives in `LinkState` (replaced whenever the transport
stops) inside `SessionState` (replaced on `StopNetwork`); `WorldPhysicsSyncService`
keeps its session in one replaceable object. Every other static in the runtime
folders is either reset through `NetworkResetRegistry` or marked process-scoped,
which `StaticStateResetTests` enforces.

Runtime checks still needed: host, leave to title and host again; join, leave
and join a different host; host migration followed by a reconnect.

---

## Authority decisions

- The host owns world simulation, combat damage, entity AI, story world
  mutations, and the day/night clock.
- Clients own their personal inventory, skills, and morning-trader reputation.
- Shared journal identity and shared story-NPC reputation are host-authoritative.
- Physical dialogue item rewards remain personal to the speaking player.
- Client AI and autonomous client time progression are suppressed while
  connected.
- **BirdArea:** host-only AreaBird spawn + trigger AI; clients suppress local
  `BirdArea.Start` / triggers. Host presence includes remote proxies; no
  dedicated bird message (entity snapshots). Dual-box runtime pending.
- **PorterSpawner:** host-only `Start` / `waitToSpawn` (clients Prefix-skip).
  Host `InSightOfPlayer` sight considers any session avatar
  (`HostPlayerIdentity.AnyInSight`). Dual-box runtime pending.
- Dream objects and dream cleanup are scoped to the active dream location.
- A lost host link is first retried against the same host (`ReconnectSeconds`,
  default 20); host migration runs only after that window.
- Host migration elects the lowest positive surviving `PlayerId`; a migration
  during a dream carries the dream over (done in code, not playtested; see the
  deferred list below).
- **UniqueItemSpawner (TeddyBear):** host-only `spawn` (clients Prefix-skip).
  Observation: host `ContainerItem` PlaceItem when peers are connected at
  spawn time; otherwise client open → `ContainerStateRequest` /
  `ContainerStateSync`. No dedicated TeddyBear message. Runtime dual-box
  pending (host place → client open same chest; reverse open order; join after
  host already spawned).
- **InventoryRandom:** host-only `randomize` + `spawnItems` (clients
  Prefix-skip, set `spawnedItems`). Location difficulty calls `spawnItems`
  directly (must gate both). Observation: host Broadcast `ContainerStateSync`
  (76) when peers are connected at spawn time (multi-slot chests + NPC trader
  new-day refresh, including empty NPC wipe); otherwise client open →
  `ContainerStateRequest` / `ContainerStateSync` (`ContainerSearchedPatch`) —
  same late path as UniqueItemSpawner. No dedicated message. Reverse-check:
  host rolled → client open matches; client must not roll; late joiner open
  still requests host snapshot; trader day-roll with peers present pushes
  snapshot (not open-only). Runtime dual-box pending.
- **RandomSpawnArea:** host-only `spawnPrefab` (clients Prefix-skip).
  Observation via entity / WorldSaveShare — no dedicated message. Runtime
  dual-box pending.
- **RandomObjectSpawner:** host-only `spawnObject` (clients Prefix-skip;
  Offline allowed until Role is Client). Observation: Characters via
  `EntityStateBroadcast` + client pending match / `SpawnEntityLocally`;
  Items/saveables via WorldSaveShare / save load (Awake/worldgen timing).
  No dedicated message. Runtime dual-box pending (host NPC/loot present on
  client; reverse initiator N/A — clients must not roll).
- **ObjectSpawner:** host-only private `spawnObject` (clients Prefix-skip;
  same Role gate as RandomObjectSpawner). Vanilla `Start` → interval routine
  with optional `randomOffset` / `loop` / AddPrefab|AddPooledPrefab.
  Observation rides existing entity / WorldSaveShare paths — no dedicated
  message. Runtime dual-box pending.
- **WormsSpawner / Location.spawnWorm:** host-only (clients Prefix-skip).
  Decompile: `Location.spawnWorm` picks a distant `WormsSpawner` and calls
  `spawn()` → nightMushroom prefab. No other C# callers found (likely
  animation/UnityEvent). No dedicated message. Runtime dual-box pending.
- **CharacterSpawnPoint:** host-only `actuallySpawn` + `waitToSpawnCharacter`
  (clients Prefix-skip). Decompile: `Location.spawnCharacters` →
  `spawnCharacter` (instant or delayed wait); WorldGenerator BigBiome also
  calls `actuallySpawn` directly. Chance roll + `AddPrefab("Characters/"+type)`.
  Observation via `EntityStateBroadcast` — no dedicated message. Runtime
  dual-box pending (host NPC present on client; reverse N/A — clients must
  not roll).
- **SpawnPrefab:** host-only `Start` (clients Prefix-skip). Decompile:
  `Core.AddPrefab(prefab GameObject, …)` then `Destroy(self)`. Both peers
  would place duplicates. Observation via entity / WorldSaveShare —
  GameObject-overload AddPrefab is not string-path PhysicsSpawnSync. No
  dedicated message. Runtime dual-box pending (reverse N/A — clients must
  not Start-spawn).
- **ObjectPoolSpawner:** host-only `spawnObject` + `tryToSpawn` (clients
  Prefix-skip). Awake still registers with `ObjectPoolSpawnerController` on
  all peers so host worldgen can drive spawn. Observation via entity /
  WorldSaveShare — no dedicated message. Runtime dual-box pending.

---

## Deferred or incomplete areas

- **Full dual-box / three-player campaign soak — parked (runtime verification,
  not a static coverage gap).** Every domain row above is **code covered** with
  host↔client send/apply/authority paths (or an explicit parked bullet with
  decompile citation). This soak is the Unity dual-box / three-player playtest
  that flips those rows from "runtime pending" to "runtime verified." It is
  a runtime activity: no static pass can mark a row verified.
- **`AnimationPlay` — shared seed (code).** Decompile
  `AnimationPlay.cs`: `init` picks `randomAnims` / `randomizeStartFrame` /
  twitch frame, its coroutines draw replay delays and twitch pauses. `init`
  waits for the final placement and starts the component's own random stream
  on the object's seed; `waitToPlayAgain` / `OnTwitch` / `waitToResumeAni`
  draw only from it (`Sync.CosmeticRolls`, `CosmeticRollPatches`). Rigidbody
  Push on anim events is unchanged (physics props are host-sent).
- **`MagicContainer` — parked (empty stub).** Decompile `MagicContainer.cs`
  has empty `Start`/`Update` only. No co-op surface.
- **`DescriptionPool` / Examinable onExamine — host-auth triggers, one deck
  (code).** Decompile `Examinable.examine` draws
  `DescriptionPool.getDescriptionFromPool` (removes a string, refills an empty
  pool on the next draw) then `Core.sendTriggerInfo(..., onExamine)`. Clients
  keep the local HUD and draw at once; client `onExamine` triggers are
  Prefix-blocked; the request (msg **110**) carries the drawn line, the host
  takes that same line out of its deck when it re-runs the examine (HUD
  suppressed) and its state broadcast carries the line to everyone else
  (`Sync.DescriptionDeck`). Late join: every pool's remaining lines
  (`CosmeticState` **164**). Dual-box still runtime-pending.
- **`SpriteRandomizer` / `Parallax` — shared seed (code).**
  Decompile `SpriteRandomizer.cs`: `init` rolls color / lightness / alpha /
  rotation / mirror / height / anim clip / sprite from the global RNG, then
  `Destroy(this)`; about 70,000 instances in the scene data, 85% with
  `randomizeOnLoad`. `Parallax.ParallaxObject.init` rolls each layer's ease.
  The mod's roll replays vanilla's draws on a seed from the object's place
  (location name, root placement, authored path; world position outside a
  location). Every roll under a saved object is stored by that object's save
  id and the names below it in `savcos.dat` next to the save (written on every
  save, read on every load, carried by the world share; co-op worlds only: a
  world started in a session or a slot that has the file, single player stays vanilla), so a load rolls the
  seed the host rolled, free of the float noise saved positions pick up. A
  load rolls every randomizer and keeps saved rotation / height (the save's
  A* graph was built from them). Creatures carry the host's key in their
  entity descriptor; props that moved since they rolled get it in the
  late-join bulk (`CosmeticState` **164**).
- **`QuestRandomizer` — parked (unused / rare debug Bring-me-X).** Decompile
  `QuestRandomizer.cs`: `onPlayerEnter` rolls `itemAmount` 2–3 and a type from
  `allowedInvItemRequirements`, then `Core.displayMessage("Bring me {0} of
  {1} till the end of the day.")` — hardcoded English (not localization keys).
  `checkContents` marks `questComplete` from a referenced `inventory`;
  `onNewDay` clears that inventory and, if complete, drops
  `weapon_rifle_01_boltAction` + ammo. No other C# type references in the
  Assembly-CSharp tree; no campaign dialogue/localization tied to this
  component (story “bring me” lines are Wolf/Musician dialogue, not this
  MonoBehaviour). Co-op tension if ever placed: personal HUD message + shared
  world inventory would need a deliberate design (not invent sync now).
- **`Underwater` — parked (host Character AI / ClientAIDisable).** Decompile
  `Underwater.cs`: no `Update`; submerge/emerge/teleport attack are driven from
  `Character` AI paths (`checkStuff`, attack finish, hit reactions). Clients
  already Prefix-skip those Character methods via `ClientAIDisablePatches`;
  peers observe pose/anim via `EntityStateBroadcast`. Do **not** invent a
  dedicated Underwater message unless a future find shows client-local
  Underwater state that must diverge from host Character snapshots.
- **`Player.craftedItems` / `CraftingRecipes.timesCraftedLimit` — parked
  (personal by design, no sync).** Decompile:
  - `CraftingRecipes.reachedMaxNumberOfTimesCrafted` gates on
    `Player.Instance.getCraftedItem(InvItem.type)._int >= timesCraftedLimit`
    (`CraftingRecipes.cs`); `doCraft` only calls `Player.Instance.addToCraftedItems`
    when `timesCraftedLimit > 0`.
  - `Player.craftedItems` (`List<StringAndInt>`) lives on the **Player** and is
    saved/restored in `Player.SaveState` beside personal `recipes`, health,
    skills — not on `Controller` / world save.
  - UI copy is first-person personal (`Playermsg_cantCraftMoreOfThis`: "I can't
    craft more items of this type.").
  - Shared craft progression that *is* world state is
    `Controller.workbenchLevel` (already live + late-join via `WorkbenchLevel` /
    `WorkbenchLevelSync`); the mod `doCraft` Harmony emits workbench
    upgrades (`JournalSyncPatches.WorkbenchUpgradePatch`) and shared-pile
    ContainerItem diffs (`CraftSharedPileSyncPatch` / repair / upgrade /
    `ConstructSharedPileSyncPatch` / `HammerWorkSharedPileSyncPatch`).
  - `removeOnCraft` is a serialized field with **no C# readers** in the
    decompile; the live limit path is timesCraftedLimit → craftedItems.
  Host-gated craft-count sync would wrongly lock peer B out of B's personal
  limit after A crafts. World-unique story items stay on UniqueItemSpawner /
  containers / GameEvents, not craft counts. No new message.
- Late-join bulk for night scenarios: **`ScenarioStateBulk` (138)** in light
  phase. Host snapshots scenario name + fired latch flags from decompile
  `CustomEvent.started`, `RandomEvent.startedToday` / `disabled`, and
  `NightScenario.currentEvent` (+ `timeStarted` day/time). Client apply sets
  those fields only — does **not** call `CustomEvent.fire` /
  `RandomEvent.fire` / `checkFrequencies` (avoids re-spawn;
  `ClientBlockRandomEventFirePatch` remains a second line of defense). Live
  path stays host `NightScenario.checkFrequencies` → `ScenarioEventFired`
  (40) → client pending `frequencyMet` → `CustomEvent.fire` (RandomEvent
  body blocked on clients). Spawned night uniques still arrive via entity
  snapshots; GE side effects via `GameEventsBulk` (136). Dual-box late-join
  still runtime-pending.
  **GameEvents late-join is no longer deferred** —
  host heavy phase sends `GameEventsBulk` (136) for components with
  `fired && !multipleFire` (skips `multipleFire`, `isSavedDelayedEvent`,
  ephemeral `def_glow` / `def_shadow`, and `dream_*` when no dream is active).
  Joiner applies via the live `GameEventsFired` path under `NetworkApplyGuard`.
  Host also records one-shot `destroyOnFire` identities at live fire time
  (decompile `GameEvents.fire` destroys the GO after event delays) and merges
  them into the bulk so joiners still apply shells missing from the host scan.
  **First-enter pad resync:** when a peer's first
  `LocationEnter` resolves an outside pad, host
  `ResyncOutsideLocationPadForPeer` re-sends barricades / opened doors /
  unlocked padlocks / unlocked key Locked / pad-scoped fired GEs /
  InteractiveItem isOn / constructed / traps / world Burn / chains /
  ShadowArmor / saw·feeder·lure / ReputationBulk (ActorPlayerId=0; not a
  second full join), limited to objects on that pad. Lights/gens go via
  `ResyncWorldLightsForPeer`, also pad-scoped and batched.
  Containers stay on-open request. Dreams still skip this path. Client settle
  invalidates matching scene scans so SoftMatch sees virgin-pad children.
  Dual-box late-join still runtime-pending.
  (MapElement discoveries are no longer deferred — `MapStateSync` populates
  from host `isOnMap` elements; dual-box late-join still runtime-pending.)
  (Infection ground splats are no longer deferred — heavy phase 9
  `SendInfectionStatesTo` reuses live `EntitySpawn` 86; dual-box still
  runtime-pending.)
- **`Resonator` / `RoadConnector` — parked (no co-op mutation).** Decompile
  `Resonator.onNightStart` is empty (dead `waitToSpawnWorm`); `RoadConnector`
  is worldgen pathfinding only (host gen + WorldSaveShare).
- **`RandomEvent.randomizeStartTime` — host-auth (code).** Decompile rolls
  `timeToStart` from `Events.initialize` and each `onNewDay`. Clients already
  Prefix-skip `RandomEvent.fire`; now also skip schedule rolls so early gen /
  day edges cannot diverge from host. Late-join latch remains
  `ScenarioStateBulk` (138). Dual-box still runtime-pending.
- **`RandomNumberGenerator` / `ChapterPreset.initFlags` — host-auth (code).**
  Decompile: `RandomNumberGenerator.Awake` → `init()` rolls digit tables used by
  `Padlock.Start` (`randomCombination` + `numbersDict`); `WorldGenerator.generateWorld`
  picks a `ChapterPreset` and may call `initFlags` (`randomFlags` story outcomes)
  before finish. Connected clients Prefix-skip both so early gen cannot diverge
  from host; WorldSaveShare / FlagSync supply truth. Dual-box still runtime-pending.
- **WorldGenerator early-gen spawns — host-auth (code).** Clients Prefix-skip
  `spawnMiscObjects`, `spawnFreeRoamingCharacters`, `spawnGlobalCharacters`,
  `spawnNightObjects`, `respawnAllEnemies`, and `ObjectPoolSpawnerController.spawn`
  in addition to `spawnRandomObjects`
  (early `generateWorld` before `WorldGenSharePatch` blocks `onFinished`).
  Dual-box still runtime-pending.
- **`RandomWorldObjects` / `WorldChunk.spawnRandomObjects` — host-auth (code).**
  Decompile: `Controller.startDay` (hard night) and `WorldGenerator.generateWorld`
  → `spawnRandomObjects` → per-chunk `getUnspawnedObject` RNG + `AddPrefab` +
  `addToSaveable`. Clients Prefix-skip `WorldChunk` /
  `WorldGenerator.spawnRandomObjects` (early gen can run before
  `WorldGenSharePatch` blocks `onFinished`; startDay world edges already
  suppressed). Host share / host startDay own placements. `MoveOnSpawned` is
  Awake jitter on host-placed prefabs — no separate sync. Dual-box still
  runtime-pending.
- **ObjectStages — parked (no dedicated msg).** Decompile
  `ObjectStages.cs`: each stage is only `duration` + `List<GameEvents>`;
  `setStage` updates private `currentStage` / `timeSpent` / `isActive` then
  calls `gameEvents[i].fire()` — no mesh, collider, or other world state of
  its own. Player-visible effects are therefore the same as any other GE:
  live host fire → `GameEventsFired` (65) via `GameEventsFiredPatch`; late
  join → `GameEventsBulk` (136). Client one-shot fires from a local stage
  timer are blocked by that patch. `Trigger` only `Destroy`s the component
  after use. Do **not** invent `StageState` unless a future find shows
  stage index itself must be visible without going through GameEvents
  (msg **137** is `WorldBurnState`, not StageState).
- **`VineSpawner` host-only Start — parked (clients must spawn locally).**
  Decompile `VineSpawner.Start`: `Core.AddPrefab` inactive vines, then wires
  `GameEvents.events[0].targetGameObjects[i]` to those instances (plus
  optional background). Awake sets `spawned` when `Core.loadingGame`; Start
  early-outs on `spawned`.
  Mod apply path (`GameEventNetHandlers.ApplyGameEventsFired`) resolves the
  `GameEvents` component by name/pos then calls `best.fire()` under
  `NetworkApplyGuard`. Vanilla `GameEvent.fire` acts on the **local**
  `targetGameObjects` list refs — not name/pos lookup of vine GOs. If clients
  Prefix-skipped `VineSpawner.Start`, those list slots stay null and
  `GameEventsFired` / `GameEventsBulk` apply would no-op vine activate on
  clients. The vine rotations (`Core.getRandomHalfRotation()`) roll on the
  spawner's seed, so every peer turns them the same way.
  Do **not** host-auth skip Start without a separate vine-identity sync.
- **`ActionWhenTurnedOn` — parked (covered by LightState / Item.turnOn).**
  Decompile: `Item.turnOn` / `turnOff` set `ActionWhenTurnedOn.turnedOn`
  true/false; `powerDown` clears it. Live + late-join lamp sync already
  applies via `LightState` (6) → `ApplyLightState` → `item.turnOn()` /
  `turnOff()` under `NetworkApplyGuard`, which re-arms the same `turnedOn`
  latch and therefore `Action.Update` damage/refresh ticks. No dedicated
  `ActionWhenTurnedOn` message.
- **`EventTrigger.fired` / `firedExit` late-join — parked (no dedicated msg).**
  Decompile `EventTrigger.cs` / `EventTriggers.cs`:
  - `fire(...)` early-outs on `(fired && !multipleFire)`; on success sets
    `fired=true` / `firedExit=false` then calls `gameEvents.fire()` only
    (optional `RemovePooledPrefab` for item triggers). SaveState persists
    `fired` / `firedExit` for SP reload — not a separate world mesh.
  - `fireExit` early-outs on `firedExit`; sets `firedExit=true` (and clears
    `fired` when `multipleFire`) then `gameEventsExit.fire()`.
  - Area path: `OnTriggerEnter` → `fireEventTrigger(area)` (Player.Instance
    only in vanilla); MP adds proxy enter via `EventTriggersProxyPatches`
    without suppressing local-body enter (needed for `multipleFire` ambients).
  Live MP: one-shot GEs are host-auth (`GameEventsFiredPatch` Prefix blocks
  client `!multipleFire` `fire()` unless `NetworkApplyGuard`); host fan-out
  is `GameEventsFired` (65); late join is `GameEventsBulk` (136) which
  latches the same `GameEvents.fired` one-shots. CustomCursorAction
  `onActivate` is client→host via `ActivateCursorAction`, not a local
  one-shot fire. After late join, a joiner with `EventTrigger.fired=false`
  can still *enter* `EventTrigger.fire` on area/sight, but linked GE
  side effects are blocked by bulk latch and/or the client one-shot Prefix.
  Do **not** add `EventTriggerBulk` unless a future find shows trigger-local
  state (not GE) that must be visible without re-entering the volume.
  (Msg **138** is `ScenarioStateBulk`, not EventTrigger.)
- Wrong-save warning UI: **code shipped.** Join slot picker marks
  `[DIFFERENT CAMPAIGN]` when slot meta CampaignId ≠ host package and warns
  on overwrite confirm. Host-push / RestoreSelf refuse paths call
  `WrongSaveWarning` (HUD `displayMessage` + join label `WRONG SAVE`).
  Terminal share failure (`WORLD SHARE FAILED:`) unchanged. Dual-box soak
  still pending.
- Complete interaction-lock coverage, including simultaneous container and
  crafting races. **Workbench exclusive lock: not implemented by product
  decision** — both players may open and use the same bench (vanilla
  `Workbench.open` has no exclusive latch). Message id **119** (`WorkbenchLock`)
  stays reserved and is accepted and ignored; the old stub lock class is gone.
  Re-add a host grant/deny only if a playtest asks for one-crafter-at-a-time.
  **Container simultaneous-open:** parked as incomplete exclusive UI — loot
  mutations are host-validated (`ContainerItem` Take/Place/Remove checked against
  the host's slot, amount and stack bounds, denied with an exact refund, never
  relayed when denied; `ContainerStateRequest`/`Sync` on open). Dual open only
  means dual UI; the host denies the losing take. Do not invent a container lock unless playtest shows a
  remaining race after host validation.
- Host migration during an active dream: **done in code, not playtested.** The
  dream carries over (`DreamSyncManager.Migration.cs`): the elected survivor owns
  the session and runs the pad AI, the others rejoin while staying on their pad
  and confirm with `DreamEntered`. A peer not yet inside the dream leaves it.
- Exact proxy field-of-view parity for general EventTrigger sight checks:
  **done in code** — host `EventTriggers.isCurrentlyInSightOfPlayer` uses
  `HostPlayerIdentity.AnyInSight` (`Player.isInSight` + proxy `_transform`
  swap, including `inSightOfPlayerRadius`), same as Porter /
  `InSightOfPlayer.checkSight`. Dual-box sight-trigger runtime still pending.
  **PorterSpawner / `InSightOfPlayer.checkSight` improved** via
  `HostPlayerIdentity.AnyInSight` + client spawn skip — see stabilization
  section above.
- Some dream, spectator, and dialogue presentation edge cases — **parked as
  presentation-only (not world-authority gaps):**
  - Portrait / dialogue overlay edge cases after world-only drains (live
    DialogOutcome + lookKeyhole drain are host-auth).
  - Lost dream-chain packet fallback (DreamSession / DreamChainStart exist —
    soak missing packet recovery).
  Cosmetic variance is not left alone by default: a client sees what the host
  sees unless it really cannot be matched (`HOW_COOP_WORKS.md`, "Cosmetic
  divergence is a last resort").
- **`PlayerSpawn` / `PlayerSpawnPoint` / `PossibleRespawnLocation` — parked
  (local registry / storage example).** Decompile: `PlayerSpawn` registers into
  `WorldGenerator.playerRespawnPoints` when `isRandomRespawn`; `PossibleRespawnLocation`
  Awake registers into `possibleRespawnLocations`; `PlayerSpawnPoint` is a
  Storage example (`PlayerLocator`) unused by campaign co-op paths. Host owns
  respawn picks; per-peer list registration is local scene bookkeeping.
- **`WaitAndDie` — parked (FX / timer; onTime → GE host-auth).** Decompile
  `WaitAndDie.die2`: optional `fireTrigger` → `Core.sendTriggerInfo(..., onTime)`
  else `RemovePooledPrefab`. CharacterMessage / epilogue UI paths are local.
  Story side effects are EventTrigger → `GameEvents.fire` (client one-shots
  blocked by `GameEventsFiredPatch`; host fan-out live 65 / bulk 136). Do **not**
  invent WaitAndDie sync.
- **`Broadcaster` — parked (serializer interest util).** Decompile static
  reflection helper for LevelSerializer interests — not gameplay mutation.
- **`UpgradeItemMenu` / `UpgradeItemBtn` — personal upgrade result; pile
  materials synced.** Decompile: progress bar →
  `ItemUpgrade.removeIngredients` + `addUpgrade` on the local inv item.
  Materials use `includeAdditionalInventory: true` (can drain
  `openedItemInventory2`); `UpgradeSharedPileSyncPatch` fans ContainerItem
  diffs. Upgrade stays personal. Shared bench world state remains
  `workbenchLevel` (synced). No upgrade-craft msg.
- **`Constructible.construct` — world prop already synced; pile drain.** Live+bulk `ConstructibleConstruction` (61). Manual place drains
  via `ConstructionRequirement.removeIngredients` (`includeAdditionalInventory:
  true`); `ConstructSharedPileSyncPatch` fans ContainerItem diffs. Remote apply
  uses `manual: false` (no drain).
- **`Player` HammerWork barricade finish — plank world already synced; pile
  drain.** `BarricadeEvent` fans built/destroyed. Finish
  (`doneBuilding`) drains via `removeItemAmountFromPlayer(...,
  includeAdditionalInventory: true)`; `HammerWorkSharedPileSyncPatch` fans
  ContainerItem diffs. Mid-swing hammers do not drain. The remote AI noise
  alert stays on BarricadeEvent apply.
- **`WhereAmI` `player_in*Hideout` flags — already local-only (code).** Decompile
  clears/sets `player_inFirstHideout` / Second / Third each 1.5s tick from local
  `Player` position. `PerPlayerFlagPolicy.IsPerPlayer` (FlagSync, join bulk, desync
  check, host replay) skips any `player_in*` / `player_at*` / `player_entering*` name
  (playtest thrash if synced) and the per-player experience flags (help popups, first
  oven talk, the player's night). Story flags still FlagSync.

Do not mark these items as runtime-verified from static or unit tests alone.
