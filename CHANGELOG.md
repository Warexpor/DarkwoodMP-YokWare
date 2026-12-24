# Changelog

## Versioning

The current product line is `0.9.x`. The product version is
**0.9.45-RO**. The current Horde wire protocol is **94**. Every install in a session
needs the same DLL; the protocol is checked on join.

## 0.9.45-RO — Underground pad ambient & forest-noise leak fix

- **Fixed daytime ambient light flooding underground tunnel edges (and overworld forest noises playing underground) while a teammate stays on the overworld:** several vanilla underground outside-location scenes (notably `outside_bunker_underground_02`, whose root `Location` `BoxCollider` spans only `X [-2750, +2750]` while the west collapsed rubble sits at `-3504..-3822` and its ambient mask ends at `-3000`) let a player walk outside the root trigger box, causing `WhereAmI.checkWhereAmI` to clear `location` and `bigLocation` to `null`. Solo Darkwood hides this because entering an outside location pauses the game clock; in co-op, a teammate up on the overworld keeps the shared clock ticking, so `Controller.updateAmbientLight` saw `bigLocation == null` and flooded unmasked tunnel areas (including behind the rubble) with daytime ambient light until the player stepped back east, while `RandomWorldSounds` fired overworld forest noises underground. Added `UndergroundPadBigLocationPatch` (backed by `CoopWorldPresencePolicy.ShouldFallbackToUndergroundPad`) on `WhereAmI.bigLocation` to fall back to the active underground outside-location pad whenever the local player is still inside its pad slot, not dreaming, and not loading/returning to the world.

## 0.9.44-RO — Torch burn sync, blank trader menu, trader slot backgrounds, Workbench hover label, Black Chomper targeting, Supernature mushroom layering, wardrobe drag guard & Floor Gore ward check

- **Fixed client torch/incendiary attacks igniting enemies only on the host:** `CombatAttackNetHandlers.HandlePlayerAttack` runs inside `NetworkApplyGuard` (which sets `TraverseHack.ApplyingFromNetwork = true`) and wraps hit/effect application in `HostApplyGuard.Run(...)`. `HostBurnStartSyncPatch` and `HostBurnStopSyncPatch` previously returned whenever `TraverseHack.ApplyingFromNetwork` was true, silently dropping `EntityBurning` fan-out whenever a client's torch or flaming weapon ignited an enemy. Both patches now allow host fan-out when `HostApplyGuard.Active` is set (and no explicit echo-suppression flag is active), so clients see enemies ignite and extinguish in sync with the host.
- **Fixed blank trader window when entering a trader while another player is trading:** three compounding bugs left the left pane completely empty behind the trader portrait. `DialogMirror.OnPromote` and `NightmareTradeOpenPatch.FinishOpen` both ran inside `NetworkApplyGuard` (`LanNetworkManager.IsApplyingRemoteState == true`), causing `DialogMirror.OwnerCapturing` to drop `KindTrade` and `KindOptions` reports so the host session kept a `null` screen; `DialogMirror.HandOver` cleared `Session.Screen` even when the promoted owner was mid-trade; and `DialogMirror._autoTradeDone` was never reset in `BeginView()` or `AfterClose()`. Added a call-scoped `AllowOwnerCaptureDuringApply` bypass for `OnPromote` and `FinishOpen`, preserved `KindTrade` across `HandOver`, reset `_autoTradeDone` on view start/close, and added a `RenderTradeChoice` fallback when opening a trader view with no screen yet.
- **Fixed items sold by another player while you have the trader open rendering without a slot background:** `TradeCommit.ApplyNightmareStockChange` populated newly occupied trader slots directly via `new InvItemClass` + `initialize(slot)` instead of `slot.createItem(sale.Item, sale.Amount)`, and `HostApply` / `TradeInventorySync.ApplyToNpc` only called `refreshIcons()` without `slot.switchTexture()`, leaving `UIInvSlot` on its empty dark tile (`emptyInv`) instead of the framed `fullInv` tile. Replaced direct assignment with `slot.createItem` and added `TradeInventorySync.RefreshOpenTradeSlots` across host and client live trade refreshes.
- **Fixed Workbenches showing `(Searched)` on hover:** `ContainerDeathDropNetHandlers.HandleContainerStateRequest` unconditionally set `openItem.searched = true` and broadcast `ContainerAction.Searched` even for `WorkbenchStorage` requests, and `ContainerStateFanout` / `ContainerPendingNetHandlers` / `ContainerLootNetHandlers` propagated that flag. Workbenches never mark `searched` in vanilla or Reoccurring Nightmare. Added `ContainerSyncHelpers.IsWorkbenchInventory` so Workbench inventories never broadcast or apply `searched = true` and clear any previously saved `searched` flag on open/sync.
- **Fixed Night 3 Black Chomper (and other `onlyAttackPlayer` enemies) failing to target remote players on sight:** Reoccurring Nightmare spawns the Night 3 `ChomperBlack` with `onlyAttackPlayer = true`. `HostCanSeeEnemyPatch` previously gated stand-in target assignment on `!c.onlyAttackPlayer`, blocking remote player proxies from ever becoming `target` on sight while vanilla's own `onlyAttackPlayer` branch only matched `GetComponent<Player>()`. Separated player-body target assignment from non-player assignment so `onlyAttackPlayer` creatures treat remote player stand-ins the same as the host.
- **Fixed Reoccurring Nightmare Supernature mushroom clusters floating above the player:** `expObj_mushrooms_area_01.prefab` is authored flat on XZ (`identity` root with children already rotated 90° X), while Reoccurring Nightmare spawns it at `Euler(90, yaw, 0)`, tipping the wide cluster vertically so half its blue-tinted mushrooms rise above `PosType.player`. `CoreAddPrefabStringPatch` now flattens that 90° X spawn pitch to `Euler(0, yaw, 0)` in Reoccurring Nightmare so clusters render on the ground beneath players on both host and clients.
- **Guarded host-dragged wardrobes/furniture from incoming client `PhysicsState` locks:** `WorldPhysicsSyncService.ApplyPhysicsState`'s `fromClient` branch checked `DragClaims` and `RemoteDragItemNames`, but did not check `Player.Instance.itemBeingDragged`, `item.beingDragged`, or `IsLocalPushOrDragOwner`, allowing a concurrent client `PhysicsState` to kinematic-lock and snap a wardrobe out from under the host's active `HingeJoint`. Added the local-drag ownership guard and kinematic release on the host branch.
- **Added host-side `shadowWard` physics fallback for Floor Gore (`NightWorms_01`):** `HardNightPartySpawn.CollectUnwardedBodies` and `HostWardScopePatch.FleePeerWard` previously relied solely on `proxy.RemoteHasShadowWard`, which could lag on join or hideout entry and trigger Floor Gore near the hideout for a warded client. Both now also check via a non-alloc layer-4096 downward raycast whether the proxy stands inside an active host-side `shadowWard` `AreaEffect`.

## 0.9.43-RO — Save-loaded firearm container takes, Y-drifted container lookup, NPC death sync & join-screen drop guard

- **Fixed save-loaded firearms getting stuck unlootable in containers (or leaving ghost copies when moved):** vanilla `InvItemClass.SaveState.loadValues` writes `ammo` on `hasAmmo` weapons and leaves `amount == 0`, while live `InvSlot.createItem` clamps non-stackable items to `1`. Previously `TryHostValidateContainerTake` rejected client takes (`amount 1 > slot 0` / `bad amount`), `HandleContainerItem` called `removeAmount(0)` on host-moved firearms (leaving a ghost copy behind), `PlaceItem` / `ReturnToContainer` could merge same-type non-stackables onto one slot, and death-bag / Nightmare shared-tool checks compared raw `0 != 1`. Added `ContainerItemAmountPolicy` and `ContainerSyncHelpers.EffectiveItemAmount` across container takes/places/snapshots/refunds, death bags, dropped items, and Nightmare shared tools so non-stackables always normalize to count `1`, always clear the whole slot on removal, and redirect instead of merging on same-slot place races.
- **Fixed containers becoming unlootable when standing vs broken Y draw-layering differs:** Darkwood lays out rooms and locations on XZ while Y is draw-layer height (breaking a wardrobe drops its Y by ~56 units). `WorldQueryHelper.FindInventoryByPos`, `ContainerLootNetHandlers.FindTraderShop`, `ContainerDeathDropNetHandlers` dead-corpse fallback, `PendingActionQueue.DropForContainer`, and `ContainerSyncHelpers.TryCancelCursorItem` previously checked 3D distance or 3D `PosKey`, so a broken wardrobe on one peer (`Y = -50`) and standing copy on the other (`Y = +6`) missed each other completely (or let 3D overlap return a neighboring crate within 2.5 m) and denied every loot/place action. Container fallback lookups now match on horizontal XZ distance with `|dy|` tie-breaking, 3D overlap only short-circuits on a tight exact-spot hit (`<= 0.5 m`), and `PendingActionQueue.DropForContainer` drops superseded edits by XZ distance.
- **Fixed story NPC deaths (e.g., Wolfman) never syncing `NPCState.dead` to clients:** vanilla `Character.die2` does not write `Flags.NPCState.dead` or `deadID` — `Character.setDeathCollider` does (when the death animation finishes). `NpcDeadStateHostFanPatch` previously patched `Character.die2`, so killing a story NPC left `dead=0` on clients for the rest of the session. Repointed `NpcDeadStateHostFanPatch` to `Character.setDeathCollider` (capturing `NpcName` in `Prefix`) so `ReputationSync` fans `dead=true` + `deadID` reliably to every peer.
- **Guarded pre-world ground drops and quieted routine journal/wreck-pose warnings:** `PlayerFXNetHandlers.HandleDroppedItemSpawn` and `WreckPoseSync.Handle` now return early on clients before world entry (`!ClientCanApplyWorldBulk()`) instead of failing `ItemsDatabase` lookups on the Join screen (late-join `SyncExistingDroppedItems` delivers all live drops once in-world); `JournalNetHandlers.DestroyWorldJournalObject` now handles `JournalItemKind.Remove` cleanly; and `WreckPoseSync` logs a missing piece at most once per session key instead of repeating every 60 s re-assert. Nothing on the wire changed.

## 0.9.42-RO — Fix Chapter 2 Steam lobby loss and client character overwrite with host's stats/inventory

- **Fixed Steam host destroying its kept lobby on chapter transition:** `LanNetworkManager.StartHostSteam(reuseLobbyId)` called `StopNetwork()` with default `keepSteamLobby: false` right before re-listening on the kept lobby, causing `SteamCoopTransport.ShutdownInternal` to call `SteamMatchmaking.LeaveLobby` on the preserved lobby id even while inactive. Steam's local cache briefly reported the host as owner before the async leave destroyed the lobby, so returning clients hit `JoinLobby failed response=2` (`DoesntExist`) on every chapter transition. `StartHostSteam` now passes `keepSteamLobby: reuseLobbyId != 0`.
- **Prevented clients from overwriting their own character backup with the host's character after entering a shared world or chapter:** after offline-loading the host's `sav.dat`, `Player.Instance` holds the host's level, skills, and inventory until the client's own backup is restored. Previously `ClientPlacementPending` was only armed after handshake, so a failed phase-3 reconnect (such as the dead Steam lobby above) or a throwaway locally generated Chapter 2 let `SaveNetHandlers.PersistOnLinkLoss` overwrite `client_backup_self` with the host's character at a newer timestamp — which then outscored/outdated the host's real backup for that client on the next rejoin. Added `ClientBackupSavePolicy` and `ClientStateBackup.LoadedBodyOwnedByLocalPlayer` (cleared in `ClientOfflineEnterCoroutine` after the prior chapter saves, restored on `RestoreFromBackup`, `PersonalPrologue` arrival, or return to title) so neither link-loss snapshots nor coordinated saves can persist an unowned host body or a throwaway local chapter, and deferred `BeginClientBackupRestoreWait` while `ClientChapterWorld.GeneratedLocally` awaits the host's generated world. Also parsed backup timestamps with `CultureInfo.InvariantCulture` first.
- **Added tiered character backup history and an in-game backup picker:** previously each save overwrote the single `client_backup_*.json` file in place, so continuing to play after any character glitch permanently erased earlier snapshots on both host and client. `ClientStateBackup.ArchiveBeforeOverwrite` now archives the previous snapshot under `profN/character_history/` before every overwrite (keeping per-chapter anchors, frozen pre-chapter copies, the last 7 in-game days, and up to 8 rolling snapshots captured on first session overwrite, every 5 minutes, or on any chapter/level/skill/5+ item jump). **Multiplayer > Restore my character** now opens a paged picker listing the current and archived backups for the campaign; restoring promotes the chosen character as the active backup (archiving the previous state first) and syncs it back to the host immediately.
- **MelonLoader 0.7.4 Wine/Proton launch option & build ref update:** updated `README.md` and `scripts/release/INSTALL-MelonLoader.txt` to `WINEDLLOVERRIDES="winhttp,version=n,b" %command%` (covering MelonLoader 0.7.4's new default `winhttp.dll` proxy alongside 0.7.0–0.7.3's `version.dll`) and updated `scripts/fetch-melonloader-refs.sh` to `v0.7.4`.

## 0.9.41-RO — Prevent corpses from hijacking live enemies or landing late swings

- **Fixed corpses briefly standing up or attacking clients:** when a living host enemy without a matched save twin (such as a night spawn or pack creature) passed near a same-type corpse, client fallback position/name matchers (`FindByPositionAndName`, `FindClosestByName`, `FindInactiveCharacter`, `FindSoleUnmapped`) could bind the live enemy to the dead corpse and revive it via `PresentHostRevive` until the real twin matched. Fallback matchers now refuse dead, dying, or finalized `_corpse` bodies when matching a live host enemy (`SaveId` twin lookups still allow real revives). Also guarded host `EnemyAttackSender.Eligible`, client `EnemyAttackNetHandlers.HandleEnemyAttack`, and `ClientEnemySensorPatch.TryHitLocalPlayer` so dead or dying enemies cannot emit, spawn, or land late melee/projectile hits from beyond the grave.

## 0.9.40-RO — Frozen enemy pathfinding fix after dream/location static saves

- **Fixed all enemies freezing in place (only attacking in melee reach) after reloading a co-op save:** vanilla `AstarData.RemoveGraph` (called when leaving the prologue, a dream, or an outside location) leaves a `null` slot in `astarData.graphs[]`. When a later static save (`SaveManager.saveStatic`, including host world-share resends) serialized that array, `AstarSerializer` wrote `null` entries into `meta.json`; on the next load, A*'s `TinyJsonDeserializer` failed to consume the comma after `null` in `List<string>`, shifting every later graph's GUID/type and throwing a mismatch that silently wiped all pathfinding graphs to empty (`NavGraph[0]`), and the next static save overwrote `savs.dat` without pathfinding data. Added `AstarGraphSavePatches` / `AstarGraphSavePolicy` to strip `null` holes before serializing graphs, repair comma-shifted `meta.json` lists on load, refuse to overwrite an existing generated world's `savs.dat` with an empty pathfinding graph, and automatically rebuild all overworld and outside-location pathfinding graphs from the loaded world geometry when loading a save whose `savs.dat` was already stripped to zero graphs (persisting the repaired `savs.dat` on the next save).

## 0.9.39-RO — Black Chomper chase music, oven death cleanup, Supernature scenery tint & layering, shared morning thaw, trader reputation label

- **Fixed Nightmare Black Chomper drum music ("Trumpet") playing constantly on clients:** `NightmareChomperChaseMusicPatch` previously scanned for any live `ChomperBlack*` within 900 units on the client, so the drum track started at spawn instead of only while chased. The host now tracks per-peer active chasers in `CombatMusicSync.Tick` (exact `ChomperBlack` name, `chasingTarget`, targeting that peer's proxy, alive, outside personal pads) and sends edge-triggered `PlayerSpecial` updates (`NightmareChomperChase=1/0`), matching vanilla rain precedence and clearing on death, despawn, or disconnect.
- **Hardened post-death dialogue/oven cleanup and added oven refusal diagnostics:** `CombatDeathStateNetHandlers.HandlePlayerDied` previously did not release `NpcDialogueLock` leases held by a dying player, and vanilla `Player.die` / `resetState` cleared `Player.inDialogue` and `Player.inLevelingMenu` without closing `DialogueWindow` or tearing down `LevelingMenu` (leaving leases renewing every 30 s and menu state dirty). Death now closes open dialogue/leveling menus and releases the dead player's NPC locks on both host and client, morning night-death release clears stuck interaction flags (`performingAction`, `jumping`, `weaponIsStuck`, `inBearTrap`, `immobilised`, `UiInputLock`), and refused oven interactions (`tryToCook`, `tryToTalk`, `LevelingMenu.show`, `onTweenedBlackScreenTop`, and locked oven dialogue) log `[Oven]` diagnostics with full state.
- **Fixed Supernature scenery tint and layering on clients (protocol 94):** `NightmareLocationMutationMessage` now carries uniform sprite tint (such as Reoccurring Nightmare's blue `expObj_mushrooms_area_01` patches) and applies it across child `tk2dSprite` components on clients. Replicated location spawns now destroy `PositionOverride` components immediately after `Core.AddPrefab` and re-assert the host's exact position and rotation so client-side `PositionOverride.init` cannot overwrite the host's layering Y one frame later. Added a `supernature` TestPilot dump command for host/client diffing.
- **Cleared morning time-freeze visuals for everyone when any player leaves the hideout (protocol 94):** `TimeSyncMessage` now carries `MorningClockReleased`, set and broadcast immediately when `MorningHideoutHold` releases the clock. Both the host and all clients still inside the hideout clear the grey LUT and `timeFreeze` icon at once while keeping the morning trader hold untouched until the hideout empties, and returning players or late joiners do not re-freeze.
- **Clarified Shared trader reputation label and docs:** renamed Host settings > **Shared reputation** to **Shared trader reputation** (with matching Russian localization and `docs/CONFIG.md` entry), and updated `README.md` and `docs/HOW_COOP_WORKS.md` to reflect that trader reputation is shared by default with a Host settings toggle for per-player morning standing.

## 0.9.38-RO — Settings Voice tab bar, VoiceHud solo-host cycling, menu layout & slider fixes

- **Fixed VoiceHud level indicator when hosting solo & Multiplayer menu status overlap:** `VoiceChatService` previously gated `VoiceLevelKey` / `VoiceMuteKey` behind `net.IsConnected` (`PeerCount > 0`), so a host waiting for players could not cycle Whisper / Normal / Shout or see the center-bottom `VoiceHud` fade text; local level cycling and self-mute now work in any active session (`Role != Offline`). Moved the **Multiplayer** and **Steam friends** status lines cleanly under their headings (and tightened spacing for 7+ entries) so **Disconnect** and **Back** no longer overlap status text, suppressed redundant persistent session banners on **Settings > Text chat**, **Voice controls**, and **Party** (keeping temporary flash notices), and fixed **Party** 6-row paging overlap.
- **Fixed Settings tab bar, 3-button row alignment, slider click-through, and Host settings loot label:** `Vm.TabSource` previously cloned vanilla's sprite-based `VideoBtn` instead of a `tk2dTextMesh`, causing **General / Voice / Text chat** to skip rendering; it now clones a real text button (`ReturnBtn`, falling back to `ItemSource` / `AnyMenuTextSource`). `VmBuilder.CentreRow` now pins the middle button of 3-item rows (**Return / Apply / Revert to default** and **General / Voice / Text chat**) to screen center to match vanilla Options instead of pushing **Apply** left. `VmSlider` now requires a fresh mouse-down after the screen opens so clicking **Settings** in the Multiplayer menu no longer bleeds through and drags **Other players' steps** to zero. Renamed **Extra loot: Grows with the party** in Host settings to **Oven essence: Scales with party** to accurately describe essence-item pickup scaling.

## 0.9.37-RO — VOIP 2.0 overhaul, chat identity hardening, separate host/join keys, LAN address & copy QoL, Steam Join Game fixes

- **Replaced loudness-driven voice range with 3 explicit voice levels (Whisper / Normal / Shout):** removed microphone-RMS distance scaling (`RangeShareFor` / `LevelEnv` pumping) so hardware gain no longer decides how far your voice carries or when monsters hear you. Players now cycle **Whisper** (`110` full / `420` max, `-3.5 dB`, unheard by creatures), **Normal** (`380` full / `1550` max, `170` creature alert), and **Shout** (`700` full / `3500` max, `520` creature alert, slow outdoor falloff with subtle distant tail, strictly capped at `+1.5 dB` up close through the look-ahead peak limiter so close-range shouts never clip or blast ears). Added silent, icon-free snappy center-bottom fade text (`VoiceHud`) on switch and mute toggle, plus incoming radio caller text.
- **Rebindable keyboard & live Rewired controller binds + reorganized Voice menus:** added `VoiceLevelKey` (default `Z`), `VoicePadLevelButton` (default `D-pad Right`), `VoiceMuteKey` / `VoicePadMuteButton` (optional self-mute), and a live press-to-bind Rewired controller widget (`VmPadField`, supporting single buttons and `LB`/`RB` chords across Xbox/PlayStation/Switch) for all controller voice binds. Replaced the disguised `Voice chat: Push to talk ...` and `Text chat: Yes ...` rows in **Multiplayer > Settings** with a vanilla Options-style top tab bar (**General** / **Voice** / **Text chat**, with apply-on-switch confirmation), and split **Settings > Voice** cleanly into **Voice** (with live processed **Test microphone** loopback), **Voice controls**, **Audio & HUD**, and **Players**.
- **Low-latency 24 kHz / 20 ms VOIP pipeline & slightly louder calibrated default:** upgraded managed Concentus Opus to 24 kHz super-wideband in 20 ms frames (protocol 93) for crisper whispers and lower latency, added an 85 Hz TX high-pass + speech-gated `VoiceVocalLeveler` (lifting quiet mics smoothly without pumping room noise) and modestly bumped default perceived loudness, replaced fixed 150 ms priming and hard underruns with an 8-slot reorder + adaptive jitter buffer (`60..180 ms`), lock-free SPSC `VoiceRingBuffer`, ±1.5% clock-drift regulation, explicit `FlagEndOfSpurt` flush/squelch, aligned walkie release linger, RNNoise neural-VAD open-mic gate (default strength tuned from `1.5` to `1.0`), warm mic retention across loading screens, and 3-ray multi-wall doorway-friendly occlusion.

- **Prevented chat sender-name spoofing:** the host previously stamped `SenderId` on relayed chat packets without overwriting `SenderName`, and receivers displayed the wire name directly. The host now stamps `SenderName` from the authoritative roster (`PlayerNames.ForRoster`) and receivers resolve display names from `PlayerNames.Shown(SenderId)`.
- **Separated host and join ports and passwords:** joining a passworded or custom-port game previously overwrote `HostPassword` and `ConnectPort` used for hosting. Added `[Network] HostPort` and `[Network] JoinPassword` (preserving the active session connection key across host migration) so Host / Host settings and Join keep independent values.
- **Accept `ip:port` and hostnames in Join Address with specific errors:** added `LanAddressParser` so pasting `ip:port`, `[ipv6]:port`, or a hostname into Join > Address works directly instead of timing out with a generic error, and invalid ports, bad addresses, or unresolvable hostnames report the specific reason immediately.
- **Show all network adapters by name plus Copy address / Copy lobby id buttons:** "Your address" now lists every active non-loopback IPv4 adapter with its interface name instead of capping at 2 adapters. Added **Copy address** on the Host screen and LAN host Multiplayer menu (working on both Steam and GOG/LAN) and **Copy lobby id** on the Steam host Multiplayer menu.
- **Hardened Steam friends "Join Game" / invite flow:** registered the Steam invite callback from `LanNetworkManager.Update` (including offline Nightmare callback pumping), waited for Steam initialization before consuming `+connect_lobby` launch args, published Steam `"connect"` rich presence for friends/public lobbies (cleared on leave), blocked in-world single-player invites from accidentally starting a soft reconnect, and surfaced visible join/error feedback when an invite starts or is refused.
- **Updated docs:** corrected the walkie-talkie workbench level (3) in `README.md`, added map controls to the `README.md` Controls table, and documented `HostPort`, `JoinPassword`, and the new chat settings in `docs/CONFIG.md`.
- **Shared caret text editor & chat QoL:** replaced the three bare text editors (`ChatHud`, `MapPinOverlay`, `VmTextField`) with a shared `TextEditBuffer` supporting Left/Right, Ctrl+Left/Right, Home/End, Delete/Ctrl+Delete, Ctrl+Backspace, and Ctrl+A. Added chat Up/Down sent-message history, mouse-wheel and PageUp/PageDown scrollback across all 40 history lines, a character counter near the 160-character limit, a visible "Slow down" notice that keeps your draft instead of silently dropping rapid sends, spectator text-chat support while dead at night, a rebindable `ChatKey`, and a **Settings > Text chat** screen (`ChatLineLifetime`, `ChatFadeSeconds`, `ChatMaxLines`, `ChatTextScale`, `ChatOpacity`).
- **Spectator HUD & controls polish:** added a persistent `Watching: <Name> (2/3)` HUD label while spectating (`SpectatorModeController.Prompt`) and **Shift+F4** to cycle to the previous player.
- **Party panel, latency, Host settings page 2, Steam friends paging, duplicate-name handling & keybind checks:** added a **Party** screen in the Multiplayer menu showing connected players, live host/peer ping (also shown in the client status line), one-click **Mute/Unmute**, and host **Kick**; added **Host settings > More host rules** exposing `AllowJoinDuringDream`, `SoloHomeDream`, `SharedDrag`, `MaxPeerDamage`, `HostMigrationEnabled`, `ReconnectSeconds`, and `NamedNpc*`; disambiguated same-name players with `(2)` suffixes in the roster and keyed saved voice volumes by stable SteamID tag (with name fallback); added paging, 5-second auto-refresh, member count, and version tags to **Join > Steam friends**; added key-rebind conflict warnings and **Reset all keys**; and cleaned up unused `Nameplates.Styles` entries and formatting.
- **16-player networking optimization & leak fixes (zero visual cuts):** expanded Host settings `Players` selector to `2..16` (matching the Steam lobby ceiling), paginated `Voice > Players` past 7 remote peers so all 15 teammates can be volume-adjusted in the UI, updated the docs to reflect 16-player support, and fixed scaling leaks across the networking, voice, physics, and peer-cleanup layers:
  - **No world freeze on mid-session joins:** single-peer late-join `WorldSaveShare` transfers (`IsWorldStreamPaused`) no longer pause host `EntityState`, `PhysicsState`, and `PlayerState` streaming for already-playing peers, and ephemeral client relays (`DragSync`, `CoHold`, `DoorSwing`, `PlayerAudio`, `PlayerAnimation`, `PlayerEffectSync`, combat FX, and client `PhysicsState`) skip `LoadingWorld` joiners.
  - **Zero-copy inbound dispatch & pooled hot relays:** LAN receive now reads directly from LiteNetLib's packet slice via a recycled `NetReader` instead of allocating `GetRemainingBytes()` + `new NetReader` + `new NetDataReader` + `new NetworkApplyGuard()` per packet; `RelayStamped`, `PlayerState` relay, `PeerPush`, `RemotePlayerForward`, client `PhysicsState` timing, `LearnedSkillNames`, `ClientEntityInterpolationService.Contacts`, and `SpectatorModeController.TryRetargetLivingProxy` now avoid per-packet/per-frame allocations; `MinUnreliablePacketBytes` fast-paths Steam.
  - **Audible-peer voice routing & O(N) speaker ticks:** host voice sends/relays (`VoiceData`) now skip `LoadingWorld` peers and out-of-earshot non-walkie peers while keeping full proximity, walkie, nearby-radio, and spectator audibility; `VoiceChatService` precomputes the top-2 nearest live walkies once per frame (`O(N²)` → `O(N)`) and skips 3-ray wall occlusion checks beyond max hear range.
  - **Eliminated redundant reliable broadcasts & O(N²) CPU spikes:** `PlayerEffectSync` is now cached in `StickyPlayerPayloads` and sent on change/join instead of a 2 s global `ReliableOrdered` keepalive; late-join host light/anim/effect sync targets the joining peer; `PeerPush` (`CoHold` `ModePlayerPush`) routes unicast to `TargetId`; `WorldPhysicsSyncService` merges huddled proxy scan centers with exact radius slack and rotates proxy order past the 256-object cap; `ClientStateBackup.CollectStoredPartyCharacters` caches stored party backups briefly between writes; `TickHeavyLateJoinBulk` no longer stalls other joiners behind one peer's retrying phase; `Nameplates` checks cursor distance before sight raycasts in `Pointed` mode.
  - **Closed memory, handle, and scene-object leaks:** unified departed-peer teardown (`CleanupDepartedClientPeer`) across roster prunes (scanning `_remoteProxies`, `_remotePlayers`, and `RemoteOutsideLocation`), `LocationExit` disconnects, `SoftTearForReconnect`, and host-migration promotion; destroyed departed `Nameplates` meshes; pruned `_knobStates`, `_peerHearOpen`, `WorldSoundPickup._seen`, `ClientEntityInterpolationService._drivenInterpolation`, expired drag-stop maps, dead `Sniffer` and `Banshee` tracking entries; and added a 192 MB global Steam reliable outbox ceiling, per-poll drain batch cap, immediate `_sendRates` cleanup on untrack, and parked-connect handle caps/dedup in `SteamCoopTransport`.

## 0.9.36-RO — Reoccurring Nightmare wandering red glow sync

- **Synced Reoccurring Nightmare's wandering deadly red light (`test/light_deadly_01_spawn`) to clients:** `NightmareDailySpawnPatch` suppressed client-side rolls in `WhereAmI.checkWhereAmI`, and `CoreAddPrefabPhysicsSyncPatch` did not forward `test/` paths, so the roaming red glow anomaly only existed on the host and clients standing right beside it saw nothing (while its `GameEventsSync` messages timed out with `none of that name here`). Added `NightmareDeadlyLightSync` to replicate the spawn to clients, stream its host-driven chase position at 10 Hz with smooth client interpolation, and clean up on despawn.

## 0.9.35-RO — Generator switch click SFX sync

- **Synced generator switch click sound (`light_switch`) to remote peers:** `ItemSounds.playSwitch()` is replay-owned so it is not forwarded by the generic audio stream, and `LightStateMessage` already carried a `Switched` flag for lamps, but `GeneratorState` did not — so remote players only heard the generator motor start/stop and missed the hand-toggle click. Added `Switched` to `GeneratorState` (protocol 92), stamped from `ItemSwitchMeScopePatch.Active` on manual `Generator.turnOn`/`turnOff` (not on fuel-empty `powerDown`, late-join bulk, or pending flushes), and replayed `ItemSounds.playSwitch()` in `ApplyGeneratorState` when the generator's state actually changes.

## 0.9.34-RO — Oven UI scaling & concurrent level-ups, Red Chomper corpse UI & faster silent-link reconnect

- **Fixed oven (`LevelingMenu`) UI placement & concurrent level-up breakage:** removed the `InventoryBackground.localScale` override in `LevelingMenuLayoutStabilizer` that ran after `ScaleToResolution.Start()` and undid resolution scaling on non-1080p screens; kept the one-frame `PositionMe.init()` settle pass. When two players use the oven at the same time and one triggers a level-up dream, `DreamSyncManager.CloseOpenUiForDreamEntry` now immediately closes `SkillsMenu` (rolling back the unconfirmed `currentLevel`/`SkillPoints` increment so the interrupted player keeps their pending upgrade after the dream) and tears down `LevelingMenu` (`CamMain`, `Hotbar`, `Player.Inventory`, `PauseSuppression`), while `LevelingMenu.show` and `onTweenedBlackScreenTop` refuse to open or pop up mid-dream.
- **Fixed stuck corpse inventory UI on Red Chompers (and other long-named containers):** vanilla `Inventory.show()` pads `deathDrop`/`itemInv` slot counts up to `labelName.Length / 4` (e.g. Red Chomper grows from 2 to 4 slots on open). `HandleContainerStateSync` now only grows capacity while an inventory is open and never shrinks label-padding slots mid-open (avoiding a needless hide/rebuild cycle and duplicate `onOpenContainer` trigger), and `InventoryShowSlotsSafe` destroys any stale `thisUI` before `Inventory.show()` creates a new one so an orphaned panel can never leak on screen.
- **Faster silent-link auto-reconnect:** lowered `HostSilentReconnectSec` from 15 s to 12 s in `LinkLossReconnect` so a stalled Steam SDR route soft-reconnects in-world 4 s after the 8 s host-silent warning.

## 0.9.33-RO — Auto-reconnect on silent Steam links, stuck container UI & phantom proxy damage

- **Auto-reconnect in-world when a Steam link goes silent:** `SteamRelay` previously configured SteamNetworkingSockets with a 90 s connected timeout, so a dead/blackholed SDR route froze the client on `"Host silent for 8s"` indefinitely until the player manually exited to the title screen and rejoined from scratch. Lowered `TimeoutConnected` to 25 s, added real-time SNS link diagnostics (`state/ping/qLoc/qRem/pendRel/pendUnrel`) to the 8 s stall log, and made `LinkLossReconnect.TickHostStallNotice` proactively start an in-world soft reconnect after 15 s of total silence so the client re-establishes the link without leaving the world.
- **Fixed stuck container inventory panel in the middle of the screen:** when `HandleContainerStateSync` rebuilt an already-open container whose slot capacity grew, vanilla `Inventory.hide()` cleared `Player.openedItemInventory`/`openedItemInventory2` (and could schedule `Destroy` on an empty `removeWhenEmpty` bag) before `Inventory.show()` recreated the detached UI panel, leaving the panel orphaned in the middle of the screen so `Tab`/`Esc` could never close it. `HandleContainerStateSync` now preserves and restores the player's open-inventory references (and workbench/saw flags) around the rebuild and skips rebuilding empty removable bags; `ClientDespawn` also closes any open corpse `Inventory` before destroying the corpse `GameObject`.
- **Blocked phantom damage to absent or cross-pad proxies:** `HostDamageAroundMePatch`, `HostShooterShootPatch`, `HostMeleeSensorPatch`, and `ProxyDamagePatch` now skip proxies that are absent (`!SpectatorModeController.IsPresent`) or on a different world/location pad (`NightmareWorldPad.ScopeOf`) before applying XZ-only distance checks or forwarding `DamagePlayer`, and `HostDamageAroundMePatch` skips dead/inactive/night-hidden creatures. `ProxyDamagePatch` now also logs attacker/flame source in `[ProxyDmg]`.
- **Hardened "I'm stuck" recovery:** `StuckRecovery.GoHome` now also clears `immobilised`, `performingAction`, `jumping`, `weaponIsStuck`, `inBearTrap`, `Rigidbody.constraints`, and `UiInputLock` in addition to teleporting home, so a player frozen in place can always unstick themselves from the pause menu.
- **Fixed workbench missing newly added items on first open for clients:** when a client sprinted up to the workbench and pressed interact before its remote proxy caught up on the host, `PrepareRemoteStorage`'s reach check returned `false` and `HandleContainerStateRequest` silently dropped the entire `ContainerStateSync` reply, leaving items missing until the client closed and re-entered the workbench. `HandleContainerStateRequest` now always replies with the read-only storage snapshot, `NightmareWorkbenchStorageOpenPatch` now requests storage sync in vanilla Darkwood as well as RN, and newly created synced items call `refresh()` immediately.
- **Further stabilized oven (`LevelingMenu`) UI placement:** `LevelingMenuLayoutStabilizer` now captures `InventoryBackground`'s default scale in a `LevelingMenu.show` Prefix (before `OnEnable` / `PositionMe` mutates it), closes any already-open player inventory before opening the oven, and restores the captured scale before re-applying `PositionMe.init()` on the settle frame.

## 0.9.32-RO — Shared reputation & lives options, MelonLoader Manual Saves fix, VOIP & stability

- **Shared trader reputation across all traders (ON by default, Host settings toggle):** added `SharedTraderReputation` (`Host settings > Shared reputation`, default `true`, synced in `SessionSettings`). When enabled, all traders share one party reputation pool across all players, surviving the night guarantees each surviving player's morning reputation batch (stacked per survivor, regardless of which hideout they are in or whether a trader visited that hideout), and night-death reputation decreases apply to the shared pool too. Turning it off restores the previous per-player morning trader reputation behavior.
- **Optional shared lives + fixed lives multiplying bug (ON by default, Host settings toggle):** added `SharedLivesEnabled` (`Host settings > Shared lives`, default `true`, synced in `SessionSettings`) so Hard/Nightmare parties can turn off the shared pool for per-player lives. Fixed the lives-multiplying bug on reloads, copied saves, and host migrations by capping inferred 1-player base lives to the difficulty's starting lives in `SharedLives.LoadScaleState()` and syncing `BaseLives` + `ScaledPartyCount` inside `SharedLivesStateMessage` (protocol 91).
- **Fixed Manual Saves (`F3`) not working on MelonLoader:** Darkwood's startup scene load destroyed the `YokWare_ManualSaves` `DontDestroyOnLoad` object 1 second after `OnInitializeMelon`. `DarkwoodMP.ManualSaves` now recreates its host object on scene load / update on MelonLoader and aligns its `MelonInfo` version with `1.1.1`.
- **Fixed thrown knife duplication and knives not breaking at 0 durability:** non-repairable thrown weapons whose durability drains to `<= 0` on throw are no longer marked recoverable or recreated as pickable on the host/clients, and knives that rebound or stick into an inventory now despawn their ground/flight copy and are excluded from `LandedRecoverables`.
- **Fixed stuck multiplayer UI screens when loading into a world:** `ClientOfflineEnterCoroutine` previously started `UI.initLoadGame()` without closing open mod `VmScreen` panels, leaving the Join/Voice/Settings menu rendered over loading and into gameplay, and `VmMenuClosePatch` re-enabled vanilla `Menu0` even during scene-load teardown. Mod screens now close cleanly before world load (`Vm.CloseAll(restoreMenu: false)`), never re-show `Menu0` during loads, and will not yank the profile picker over an active confirmation dialog.
- **Fixed duplicate/ghost death bags across reloads and host migration:** `DeathBagNetworkId` now assigns a deterministic position-based id when tagging an untagged bag instead of minting a fresh random GUID after reload/migration, `HandleDeathBagSpawn` deduplicates against any existing `DeathDrop` within 15 units, and `HandleDeathBagLooted` falls back to position matching if a stale id is not found.
- **Morning trader leaves once every player leaves the hideout:** `HostSharedClockPatch` now ends `isAfterNight` on the host as soon as `MorningHideoutHold.ClockReleased` is true and no living player remains inside a hideout, instead of waiting until dusk if the last player outside never fired `AfterNightEndRequest`.
- **More reliable Steam reconnects & host migration:** widened `HostLobbyGrace` from 4 s to 12 s, fast-admitted peers already seen in the current session's lobby (`_knownLobbyPeers`), and stopped `TickHostMigrationRetry` from burning retry attempts while the local Steam client is momentarily offline (`!IsSteamReady`).
- **Farther proximity VOIP with a gentler loudness curve:** `VoiceFullVolumeDistance` default increased from `300` to `450` and `VoiceMaxDistance` from `1300` to `2000` (with a one-time `VoiceRangeExtended` migration for configs still at old defaults). `VoiceCodec.RangeShareFor` now scales more gently across whisper (`0.28..0.45`), normal (`0.45..0.85`), and shout (`0.85..1.0`) tiers, `VoiceChatService` uses a slower loudness envelope release (`0.9 s`), keeps a wider full-volume floor for quieter speech, and applies a softer distance rolloff (`t^0.75`).
- **Spectator audio returns promptly after night death:** vanilla `Player.die` fades all game audio out until morning respawn; entering spectator mode now clears any death low-pass filter and fades game audio back in over `0.6 s` so the spectated teammate's world is immediately audible.
- **Dragged objects now smoothly push other objects they collide with:** `WorldPhysicsSyncService` now scans around the locally dragged object's collider bounds first (releasing settled sync-locks and claiming local push authority), tracks `RecentMovers` on both host and clients, streams free-body physics at 20 Hz while actively dragging (`DragPhysicsSendInterval = 0.05 s`), and ignores observer-side kinematic bump echoes near active `RemoteDragTimeline` tracks. Wire protocol bumped to 91 for the new `SessionSettingsMessage` and `SharedLivesStateMessage` fields.

## 0.9.31-RO — Trader black screen, doubled furniture, red death explosions & dead-proxy cleanup

- **Fixed host black screen when exiting the trader:** when the host listened in on a peer's trader conversation (`DialogMirror`) and opened its own trade while a deferred `DialogOutcome` was queued, `DialogOutcomeApplyNetHandlers.ApplyBusyFor` did not check `DialogueWindow.tweening` or `Player.inShop`. As the host exited trade, the deferred apply fired mid-fade and deactivated `DialogueWindow`, killing vanilla's `onTweenClose` callback and stranding the host on an uncloseable black screen. `ApplyBusyFor` and `DialogHostPresentation.LocalOwnsBlackScreen` now wait out active dialogue/trade close tweens, shops, and the oven leveling menu.
- **Fixed doubled chairs and armchairs on clients:** `NightmareLocationMutations.SendTo` previously sent each spawned furniture piece's original spawn position instead of its live pose, and `FindObject` rejected a `SaveId` match whenever physics nudged the piece more than 2 units away, causing clients to spawn a phantom duplicate on top of the real furniture from the world save. `SendTo` now refreshes live position, rotation, active state, and `SaveId` from the live object, and `FindObject` trusts `SaveId` + name matches without rejecting moved furniture.
- **Enemy death explosion VFX now tint dark red on clients (Reoccurring Nightmare):** RN's lethal hit explosion spawns `FX/splats/explosion_mushroom_bottom_01`, scales it by `0.4x`, and tints all child `tk2dSprite` components dark red (`Color(0.4, 0, 0, 1)`). Previously `CoreAddPrefabPhysicsSyncPatch` forwarded `FX/splats/` raw on `EntitySpawn` (white and unscaled) because `HitscanBloodPatch` and `ImpactFxPolicy` only handled `FX/Bloodsplats/` and only tinted the root sprite. `FX/splats/` now routes through the tinted splat path with child-sprite tint capture/apply and a `0.25x..2x` scale clamp.
- **No more dead-player slot-swap audio or floating torch flames:** `CombatDeathStateNetHandlers` now extinguishes held torch emitters/particles, flare/item lights, flashlight cone, lantern ambient, and active burns on remote proxies on death (and `PlayerLightFxApplyNetHandlers` ignores late light-on packets for dead proxies). Both sender (`PlayerSoundSyncPatches`) and receiver (`WorldFxNetHandlers`) now suppress equip, slot-swap, tool, and step audio for dead or spectating players.
- **Stabilized oven (LevelingMenu) inventory layout on repeat opens:** captures `InventoryBackground`'s initial scale before RN's `positionInventory()` mutates it, restores it before each open and on `disableGO`, and re-applies `PositionMe.init()` one frame after `Start()`/`ScaleToResolution` settle so 2nd/3rd+ oven entries match the first.
- **No more workbench storage flicker/empty re-opens:** `HandleContainerStateSync` now excludes `isWorkbench` recipe inventories from the open-container hot path, skips tearing down and rebuilding live UI icons for slots that already match host state, and cleanly rebuilds the open UI if slot capacity changes while open. Nothing on the wire changed.

## 0.9.30-RO — Co-op balance, sync smoothness, spectator loading & VOIP tiers

- **Hideout well is personal again:** drinking from a hideout healing well (`Feeder.activate`) previously broadcast `Active=false` to every peer and drained everyone's well at once, and late-join / pad resyncs pushed `Active=false` to drain joiners. Drinking is now per-player (repairs via `Constructible` and morning refills stay shared; Reoccurring Nightmare well ambushes still roll on the host without draining other players' wells).
- **Limited lives scale with party size:** Hard / Nightmare / RN limited-lives campaigns now scale their shared lives pool with party size (2 players = 2x, 3 players = 3x, 4 players = 4x, and so on), granting each new player's share once per campaign (`SharedLivesBase` / `SharedLivesPartyCount` in `CoopWorldCopyMeta`) so reconnects and reloads never re-grant lives.
- **Gentler night-monster party scaling + Host settings layout:** `NightMonstersPerPlayer` now keeps 1-2 players at 1x and adds +0.5x per extra player beyond 2 (3p = 1.5x, 4p = 2x), and `ScaledNightAmount` floors instead of ceiling so 1.5x keeps single spawns at 1 and turns a spawn of 2 into 3. Host settings rows were tightened and the toggle renamed to "Scale night by party" so all 12 rows fit cleanly above the Return bar.
- **No more player-sync burst throttling:** when Steam SNS delivered 2-3 `PlayerState` packets in the same poll frame, `RemotePoseTimeline` crushed their beat timestamps 0.1 ms apart, causing a lurch followed by a coast/hold stall. Burst arrivals now keep sender cadence spacing and gentle symmetric drift tracking.
- **Fixed wacky enemy turning on clients:** top-down characters sit at `euler.x = 90`, so reading and rewriting `transform.eulerAngles` hit Euler gimbal lock and injected non-zero roll (`euler.z`), causing sudden flips and double turns. Host yaw reads now use `Atan2(up.x, up.z)` and client pose writes construct `Quaternion.Euler(90f, rotY, 0f)` directly, with angular blend smoothing across late-packet holds.
- **Spectating far players loads their location:** spectating across the map or across grids (overworld ↔ outside location) now refreshes more responsively, spawns/activates the target's outside-location pad if needed, refreshes the target's actual `WorldGrid.Grid` instead of only `currentGrid`, and cleans up cleanly on exit.
- **VOIP whisper / normal / shout tiers:** input loudness now drives distinct whisper (tight carry, unheard by creatures), normal (hideout/clearing carry, moderate creature hearing), and shout (full carry, wide creature alert) curves with a faster envelope release (0.65 s), and the Voice settings meter shows the live tier (`whisper` / `normal` / `shout`).
- **Chair / furniture break-drop pickup claims stay in sync:** `Item.die()` now seeds `UnityEngine.Random` deterministically from quantized world position while connected so host and client roll the same break drops (such as `table_leg`), and pickup destruction adds a 32-unit same-name fallback pass when physics nudges a dropped item past 2 units.
- **Clients can craft torches at the workbench + cleaner workbench pile sync:** in Reoccurring Nightmare, `torch` is eligible for the workbench bonus perk (`bench0`), so client torch crafts went through `NightmareWorkbenchCraftPatch`, where the host only searched `bench.levels` (which does not list personal/basic recipes like `torch`) and silently rejected the craft. The host now falls back to `def.GetComponent<CraftingRecipes>()`, pending crafts time out after 5 s so a lost reply cannot wedge crafting, and `WorkbenchSharedPileSync` skips re-diffing the pile during receipt replay (the host already drained and broadcast the pile).
- **No ghost blood splatters from host's meat-marker trail:** Reoccurring Nightmare spawns `FX/Bloodsplats/Shotsplat_meatmarker` as an invisible host-only scent marker, which `ScriptedSpawnSync` previously mirrored onto clients as visible blood splatters on the ground. Both host scripted-spawn sending and client entity-spawn receiving now skip `meatmarker` prefabs.
- **Bloodsplat explosion-spawn fallback:** added `FX/Bloodsplats/` to `ExplosionSpawnRecv` lookup prefixes and skipped missing prefabs instead of calling `Core.AddPrefab` with a null object. Nothing on the wire changed.

## 0.9.29-RO — Underground scripted sounds stay in their location

- **Underground / location scripted 2D sounds stay inside their location:** untargeted `GameEvent.Type.sound` and `playSound_NIEUZYWAJ` steps (such as the bunker door roar and gravel/earthquake rumble `FX_underground_roar_01` and `earthquake_underground_ch1` in `reachedDoor_outside_bunker_underground_02`) play as 2D audio with no world position, so distance culling let them bleed from a remote player inside an underground/interior location to players above ground (in both host and client directions). `GameEventPersonalActorPatch.IsScenePresentation` now gates untargeted `sound`/`playSound_NIEUZYWAJ` plays and global sound stops to players in the same location, while targeted 3D event sounds keep using spatial distance culling and open-world events still play for everyone. Nothing on the wire changed.

## 0.9.28-RO — Village black-screen soft-lock fix + post-sprint review

- **Village / outside-location black-screen & hollowed-out save recovery:** when a saved outside location (such as the village `outside_village_ch1_01`) lost its static scene hierarchy or `PlayerSpawn` child (leaving an empty void or throwing a null reference inside `transportToLocation` while the screen was faded black and inputs were locked), entering via the main entrance soft-locked or dropped into an empty void and the shortcut entrance black-screened. `OutsideLocationHollowRepairPatch` now detects hollowed-out outside locations before `prepareLocation` (and on host pad-slot requests), purges the broken shell so vanilla reloads the full scene fresh (all buildings, villagers, triggers, `PlayerSpawn`, and shortcut teleport points) and saves a clean copy, while `OutsideLocationSpawnRepairPatch` remains as a fallback to reconstruct a missing `PlayerSpawn` at exact vanilla-authored local coordinates.
- **Host day respawns respect a guarded hideout:** a client dying during the day already stood down the hideout clear while another living player held it, but the host's own day respawn still ran vanilla's clear and wiped a living client's fight and traps. Host day respawns now stand down the same way when a living peer holds the hideout; morning releases still clear as before.
- **Client life hearts stay locked to the shared pool:** the per-frame pool reconcile only ran on the host, so a client's local life counter could drift below the pool after vanilla's death coroutine or a late-join restore. Clients now reconcile their local lives to the shared pool every frame too.
- **No spectator flash on a client's last-life wipe:** the 45-frame fast spectator callback only checked the host's wipe flag, so a client dying on the party's final shared life could briefly enter spectator mode and clear the black screen right before the permadeath video started. Fast spectator now stands down while the party-wipe outcome is running.
- **Join-slot and new-game holds clean up on exit or failure:** the committed join slot is now cleared after the handshake consumes it so a later offline solo load and soft reconnect cannot re-pin to the old slot, a failed ENTER WORLD now resets the pending resume, and resetting the new-game slot hold stops its running coroutine instead of leaving it spinning.
- **3-player workbench redirects keep every observer in sync:** when the host redirected a contested container place into a free slot, it only sent the snapshot to the placer and let the stale original-slot place relay to other players. The host now suppresses the stale relay and broadcasts the container snapshot so every peer sees the item in its real slot.
- **Client melee hits on shifted furniture stay on the right piece:** melee world hits now verify the furniture name before hitting by position, so a shifted piece no longer redirects a blow onto a neighboring chair instead of falling through to its save-id or name lookup.
- **SaveId-less furniture re-asserts stay distinct and forget repairs at rest pose:** remembering a SaveId-less break now matches position as well as name so two same-named pieces do not overwrite each other, and repairing a slid piece at its rest pose now clears the re-assert reminder.
- **Nightmare blood tint read stops cloning materials on the sender:** reading a splat's material color now reads `sharedMaterial` instead of instantiating a material copy on every untinted splat.
- **FPS Unlock turn-rate fix honors its toggle:** turning `FrameRateIndependentLogic` off now restores vanilla's 5 deg/frame fallback turn step instead of staying scaled to delta time. Nothing on the wire changed.

## 0.9.27-RO — Kill blood keeps its red on every peer

- **White bursts on kills:** the tinted blood relay only covered splats the spawn hook saw. Pooled splats, the getHit fallback and the firearm pre-send all went out prefab-default white, and the white send won the forward dedupe over the tinted one. Every blood send now reads the tint off the actual instance, the fallback finds the fresh pooled splat first, and the pre-send leaves blood to the tinted paths. White stays only as a last resort when no instance exists to read. Nothing on the wire changed.

## 0.9.26-RO — Epic LAN, clickable menus, the join-slot saga, honest durability, quiet vsync

- **Epic installs play LAN with no extra files:** the Steam backend used to load its Steamworks types together with the LAN manager, so an Epic install without that library failed the whole network stack and Host and Connect died silently behind built but dead menus. Steam code now lives behind a lazy boundary that is only entered when the library is present: the game boots, logs that Steam is disabled, and LAN carries on with the Steam rows off, exactly like GOG. Nothing on the wire changed.
- **Menus stay clickable on renamed vanilla pieces:** the multiplayer screens were cloned only from the exact vanilla menu rows, so when an overhaul renames those rows the screens built with no clickable rows and no log line, leaving Host empty and Join with no Connect. The menu now falls back to any vanilla text piece it can find, logs which screen came up empty with a one line menu dump, and dead Host and Join presses flash a short line instead of doing nothing. Nothing on the wire changed, so old saves carry over but every install in a session needs this build.
- **Joins land in the downloaded world:** the offline load kept moving the current profile off the committed slot, so clients entered the wrong world, announced a stale campaign and ate WRONG SAVE, or had the host skip flag clobbered by the local menu toggle. ENTER WORLD now re-asserts the committed slot for the whole load, pins it at the last moment before any file is read, refuses to load when its save files are missing, never mints a new campaign while a join is pending, and carries the host skip flag through the load. Share and slot logs name both campaign ids so the next log names the culprit.
- **Fresh worlds stay in their slot:** starting a new game on one slot could hop to another mid-load, so the world generated into that slot's save with its old skip flag. The picked slot is now held through the whole scene load until worldgen reads it, the same way joins hold theirs, and fresh worldgen still stamps the slot that gets it so Yes on screen stays Yes in the file.
- **Deleted profiles stop haunting the slot picker:** wiping a save removed the world files but kept the co-op tag and checkpoint, so the empty slot still read as another campaign and hid the empty state. A delete now takes those sidecars with it, and startup sweeps any fileless slot clean. Character snapshots stay: a later download of the same world still adopts them for a returning player.
- **Stored items show their real wear:** container and workbench sync put the right durability on the wire but built the icon first and changed the number after, so the bar kept showing full until the stack was grabbed back. The wire value now refreshes the item right away, so the open container shows the real wear.
- **Vsync toggle stops spamming Apply:** the FPS unlock toggled the row, saved the choice, and also lit Apply, so moving menus kept asking to apply an already-live choice. The toggle now applies immediately and leaves Apply alone.
- **Furniture breaks land on the right piece:** a break resolved to whatever stood nearest the sender's spot, so a wardrobe break could kill the chair next to it on every peer while the wardrobe itself stayed whole, and the receiver teleported its copy to the sender's spot so wrecks popped up where nothing stood. Only the named piece breaks now, it breaks where it stands with the same blow the sender's copy took, the wreck pose still settles it onto the sender's rest spot, and the host finds SaveId-less furniture by name when the striker's spot is empty.
- **Quieter bulks, fewer mid-fight hitches:** location and join bulks logged every skipped puddle, splat and already-fired event, hundreds of file writes in one window. Those per-entry skips log on verbose only now.
- **Thrown knives wear when thrown:** the throw is supposed to cost the weapon once, but the synced copy could come out unworn and stay full forever no matter how many dogs it killed. The throw now wears the copy exactly the way vanilla would when the throw skipped its drain, so the picked-up knife carries the hit cost.
- **Breaking sounds respect walls:** furniture hits and breaks played with no parent object, and the game only runs its wall check for sounds with one, so a peer smashing a chair behind two walls sounded raw and next to you. They go through the wall raycast now, same as explosions, dull and quieter behind walls.

## 0.9.25-RO — One morning visitor for a split party

- **The trader visits the fuller hideout alone:** when the party greeted the dawn split and the host's hideout held the minority, vanilla's visitor stayed home while the fuller hideout raised a second copy, so two traders traded, two Wolfmen raided, and both paid out. The visitor now walks over to the majority hideout instead of doubling, matching the hideout the rewards already named. Solo nights and majority-at-host mornings behave exactly as before. Nothing on the wire changed, so old saves and sessions carry over.

## 0.9.24-RO — Gore keeps its tint across the wire

- **Blood splats carry their color:** a runtime recolor of gore (RN's red) lives on the spawned instance, which the receiving machine never runs, so remote machines showed the prefab default (white) while the owner's screen showed red. Blood messages now carry the sprite and material tint and the receiving machine paints its copy to match. Untinted sessions are untouched (white means prefab default). Needs the same DLL on every install, hence the protocol bump.

## 0.9.23-RO — Shared party lives

- **One life pool for the whole party:** on permadeath difficulties every death dips a single host-owned counter for both players instead of burning each player's own lives, and a life-granting item refills it for both at once. When a dip empties the pool, that death ends the run for everyone on the spot instead of spectating until morning. Joiners adopt the host's pool, and give the pool a few seconds: local hearts mirror it. Does not apply to difficulties without lives, where everything behaves exactly as before. New wire messages, so old saves carry over but every install in a session needs this build.

## 0.9.22-RO — Spectator ghost legs

- **No more ghost legs under the camera:** vanilla keeps running on the hidden spectated body and re-enables its legs renderer whenever the frozen walking flag is set, so the dead watched their own legs at the camera focus although vanilla only shows them while fully standing. The legs renderer is now pinned off while the body rides under the follow target, on every path that moves it, and exits restore it as before. Nothing on the wire changed, so old saves and sessions carry over.
- **Home respawn no longer wipes a guarded hideout:** every day death respawned home and the host cleared the whole hideout (enemies back to spawn, traps and infection in 100 units gone), so a survivor fighting there watched the pack evaporate. When another living player holds the home, the clear now stands down; the full vanilla clear still runs when nobody is there to guard the respawner. Morning release is untouched (dawn resets the world anyway). Nothing on the wire changed, so old saves and sessions carry over.

## 0.9.21-RO — Fast night-death spectator handoff

- **Dying at night cuts the black screen short:** vanilla's death coroutine stares at black for seconds (fade, waits, bag step, revive) before skipDay hands a partial night death to the spectator, so the dead watched nothing for most of the night wait. When others are alive, the dead now enter the spectator about 45 frames after dying and the fade clears at once, while the coroutine keeps running its surgery underneath and skipDay stays as the backstop. Shared-rewrite deaths cut over too: the wipe is only known at the morning edge. All-dead nights keep the slow path into the shared morning. Nothing on the wire changed, so old saves and sessions carry over.

## 0.9.20-RO — Shared healthbars, wire walkies, and spectator ears

- **Shared fights read at once:** a client's enemy health bar now pops on any nearby fresh damage, not just its own hits, so trading blows on one dog with a friend moves the same bar for both. Nothing on the wire changed, so old saves and sessions carry over.
- **Walkies cost wire:** the workbench radio now wants 2 scrap and 1 wire in both vanilla and Reoccurring Nightmare, past the hotbar upgrades at bench level 3. A box without wire still falls back to a nail so the recipe never vanishes.
- **Spectators hear the room they watch:** the dead keep their mics shut, but their ears follow the spectated player for proximity voice, radios, and world sound, and the WorldGrid around a fast moving target is forced awake on a throttled pass. Outside locations still need a real transport and are left alone on purpose.

## 0.9.19-RO — Workbench races, merge wear, and phantom furniture

- **Two cooks at one workbench no longer bounce:** when a client puts an item into a slot the host just filled, the host now lands it in a free slot of the same container instead of sending it back to the bag. Only a genuinely full container still says no.
- **Stacking stops eating durability:** merging a stack into a container sent the merged whole-stack wear as if it were the added stack's, and the host blended it a second time, so every merge drifted. The added stack's own wear is now recovered before sending, and the host lands exactly where vanilla does. Nothing on the wire changed, so old saves and sessions carry over.
- **Smashed furniture stops haunting the client:** a break the client missed (chunk unloaded, bad resolve) used to survive forever as a whole phantom. The breaker now re-asserts remembered breaks once a minute, and a repair stops the reminders.
- **Edits for unloaded containers are held, not lost:** takes and places arriving before their container spawned here were dropped, so the workbench lost edits and essence removes made during loads, seeding denies and drift. They now wait up to thirty seconds for the container and apply on arrival, and a snapshot that lands first supersedes them. Nothing on the wire changed, so old saves and sessions carry over.

## 0.9.18-RO — Host-log hunt: quieter light sync, honest tick metric, calmer desyncs

- **Burn light sync went verbose-only:** aiming a molotov in and out logged a light ON/OFF pair on both machines at Dev preset, dozens of lines per fight. Those transitions are now behind `VerboseLightSync`, exactly like the flashlight ones already were.
- **The entity tick metric no longer cries wolf:** a pause or title stretch with no broadcast used to fold its whole stall into the next `hostEntTick` report (one window read avg=2307ms max=24883ms while everything around it was live). The baseline now resyncs across pauses and disconnects, so the number again means tick health.
- **Chronic desync flaps log every few minutes, not every cycle:** a pickup disagreeing across checks (there, gone, there) re-reported on every flap. It still reports on the normal two-check rule, still resolves the moment it agrees, but a reappearance inside the cooldown stays quiet, so one restless pile stops burying fresh desyncs. Nothing on the wire changed, so old saves and sessions carry over.

## 0.9.17-RO — Death-bag take behind looted notice

- **Looting a death bag no longer eats the item:** when a client took the last item out of a death bag, its emptied-bag notice could reach the host ahead of the take itself. The host destroyed the bag on the notice, denied the take as a missing bag, and the client's refund found nowhere to put the item, so it vanished. The host now remembers what a died bag held when it removed it and grants that exact take instead of denying it.

## 0.9.16-RO — Workbench live refresh and dream single-death cleanup

- **Workbench shows new parts right away:** two players with the same bench open no longer need to close and reopen it when the other one drops in the missing piece. Pile takes and places arriving on the wire now refresh the upgrade state and the recipe list in place, on the host and the client.
- **One dream death no longer strands the fight:** the extra black chomper trim and the spectator retarget now only count the players still playing the dream. A dead dreamer is ignored when picking which extra goes, the watcher follows a living dreamer instead of a corpse or someone who already left, and the host no longer counts a fallen body as near cover.

## 0.9.15-RO — Stutter pass, frame garbage and repeated scans

- **Smoother frames under load:** nameplates no longer build throwaway vectors and missing names are cached, voice distance math avoids temp objects, and the radio world pickup sweep runs every ten seconds instead of every three. The host recomputes Nightmare player flags twice a second instead of thirty times, and held light lookups reuse the last found light instead of walking the held item each send.
- **Cheaper host entity and physics ticks:** the host caches NPC and cull lookups per body instead of asking Unity twice per creature per tick, and moving creature scan centers refresh twice a second instead of every physics tick. Nothing on the wire changed, so old saves and sessions carry over.
- **Deaths skip the scene scan:** the death bag path used to walk every DeathDrop in the scene on each death, which froze the game for tens of milliseconds right as the bag dropped. It now uses the live bag registry plus the scene registry, with the full scan kept only as a last resort for bags outside the container. Spectator camera caching, proxy emitter caching, and the map hint cache remove a few more per frame lookups.
- **Hover and backup dedupe:** the peer health bar hover reuses its camera instead of asking Unity every frame, and the character backup dedupes recipes with a set instead of rescanning the list.
- **Dead mobs lose their shadows on the client:** the blob shadow under a kill is faded by vanilla die, which never runs on a client copy, so it sat on the ground where the body fell. Client deaths now fade it the same way, old corpses get none, and a body the host brings back gets its shadow restored.

## 0.9.14-RO — Walkie difficulty, walkie noise, and earned map pings

- **Walkies move to workbench level 3:** the radio is now crafted at level 3 by default, past the hotbar upgrades, instead of at level 1 for 2 junk and 1 nail. Set `WalkieWorkbenchLevel` back to 1 for the old easy recipe. Each player uses their own value.
- **Walkies can go quiet to creatures:** a radio playing talk is still heard where its carrier stands when the host keeps `WalkieAlertsEnemies` on (needs `VoiceAlertsEnemies` too). Turn it off and only direct speech alerts creatures; switching a walkie off still silences it either way.
- **Map pings are earned by distance:** a ping now reaches nearby players outright (within shouting distance, `MapPingNearDistance`, tunable in Host settings) and only reaches farther players carrying a navigation device (a vanilla map item, or the Reoccurring Nightmare Military Navigation Device / GPS). Standing close, marks show for everyone with no device needed. Set `MapPingRequiresNav` off for the old free ping from anywhere. The host's value decides.
- **Where they live:** the two creature and ping rules are host rules in Multiplayer > Host settings, so a mid-game change applies to everyone at once. The bench level is personal crafting difficulty in Multiplayer > Settings.
- **The dead hear morning coming:** dying at night cut the pre-dawn sting on the spot, so a player spectating the rest of the night never heard it while the living waited out the last minutes. The stop is now skipped while the night is still on, and clients play the cue even without a live body to anchor it, so it rings for everyone still in the session.
- **Put-away bodies go quiet:** a stale body the client hides (a host mob that vanished without a despawn, a duplicate tucked under a fresh phantom) and villagers sent away for the night kept their voice loops playing, since deactivating a body never stops its audio. Their loops are now stopped as they are put away, and the next snapshot restarts them if the body is driven again, so a night growl no longer drones into morning.

## 0.9.13-RO — Client repairs land, shadows kill the same lamps

- **Repairs you finish now show up for you:** A repair or build the client finishes (pig shed cables, well planks, rubble) now runs its own swap and flag right away instead of waiting on a host replay that never came, so the builder sees the fixed state the same moment as everyone else.
- **The host now shares client builds with the whole room:** When the host applies a client's construction, its event and flag fan out to every peer live, so a third player standing nearby sees the repair instead of only catching up on re-enter.
- **One survivor lamp per wave on every screen:** The Shadows night scene picked its surviving lamp at random on each machine, so the host and client watched different lamps die and their delayed shutoffs fought each other lamp by lamp. The host now makes the single pick and streams it, clients no longer roll their own, and back-to-back runs for one hideout share the pick instead of piling a second one on top.

## 0.9.12-RO — Playtest hitches, durability jumps, well visuals, oven faces

- **Huge-hitch pass:** Location heartbeat is now every few seconds instead of twice a second and only changes get log lines, desync listings are truncated and no longer unfilterable warns, perf spike lines are rate-limited per segment so a sustained stall stops deepening itself with log I/O, and the IP redact regex is compiled.
- **Items no longer jump on deny:** The refund wear match now allows a little burn since the take, and a fallback removal says so in the log instead of silently eating the wrong stack.
- **Places open the same moment:** A construct now flushes queued feeder and switch states right away instead of up to a second later, and a duplicate build still refreshes those visuals.
- **Oven keeps its own face:** Portrait updates for the shared oven and doctor names now match by position, so a distant oven can no longer repaint the client's hideout oven screen.
- **Talks no longer strand you with no way forward:** If synced story flags arrive while your open dialogue shows an empty option list (the pig shed lever positions, oven choices), the board now shows itself again with the fresh flags instead of leaving you stuck.

## 0.9.11-RO — Container swaps, phantom animals, and host-only drops

- **Container management no longer swaps and bounces:** Host place validation now rejects a different-type occupation before the Nightmare stack-capacity gate so a full slot reports occupied instead of a misleading capacity deny, and clients track optimistic places so an older host snapshot arriving before the host processes the place no longer wipes the just-placed stack. Place denies still refund to the bag with a snapshot, but concurrent workbench edits stay put instead of flickering.
- **Phantom rabbits and doubled dogs cleaned up:** Stale host-driven bodies near the client are now put away instead of lingering as second copies, and spawning a phantom for a pack enemy hides the nearest unmapped same-name body so one host dog shows once. Client rabbit and dog duplicates from the playtest no longer stand next to the real pack.
- **Client nightlife messages reach the host:** `PlayerSpecial` is no longer host-only, so Navigator clock holds, cripple hand-ins, and death-drop seals sent by clients are handled instead of dropped with a host warning.
- **Join noise and timeouts quieted:** Door opens arriving while the client still loads no longer warn since the late-join door bulk carries the final state, map discoveries wait longer before giving up on far roads, and the voice mic thread abort on quit no longer logs.

## 0.9.10-RO — Reoccurring Nightmare perk, vault, oven, and knife throw fixes

- **Vault playback, concurrent oven cooking UI, and phantom knife throw fixes:**
  - **Window vault smooth playback (no post-anim teleport):** Remote proxies now keep vault colliders disabled until `RemotePoseTimeline` finishes playing back the vault-end position and the body arrives on the far side of the window (with a bounded safety deadline), instead of re-enabling colliders the instant `JumpWindow` ends on the wire while the delayed timeline is still on the near side (`RemotePlayerProxy`, `RemotePoseTimeline`).
  - **Concurrent oven cooking UI brightness:** Host world-only dialogue teardown (`DialogHostPresentation.ClearBlackScreens` and `DialogHostSilentClosePatch`) no longer clears `UI.blackScreen` / `UI.blackScreenTop` or `Core.forbidInputs` while the host owns the screen in `LevelingMenu` (oven), `SkillsMenu`, or its own open dialogue.
  - **Phantom knife throws on melee stab / interrupted throw:** `ThrowableSyncPatch` now ignores `Player.throwItem` calls where `heldItem` is null or `ThrownItem.thrown` did not flip (vanilla `Player.attack` calls `throwItem()` on every melee knife stab because knives are both melee and throwable, and hit-interrupted throws destroy `heldItem`), preventing duplicate phantom knives (and unstripped RN glow prefabs) from flying out of the attacker on peers (`PlayerActionSyncPatches.Combat`).
- **Reoccurring Nightmare perk & oven co-op fixes (Navigator, Haunted, Flat Foot, oven pause guard):**
  - **Navigator night-event hold:** `NightmareNightEventAnchorPatch` now checks `NightmareClockHold.HasActiveHold()` in `NightScenario.checkFrequencies` so a client activating Navigator (or another RN timed freeze) pauses RN night encounters and event rolls just like the host, not only the shared clock and night roster spawns.
  - **Haunted & Hard/Nightmare dynamic shadows:** Suppressed client-local RN `WhereAmI` haunt/dynamic-shadow rolls (`0.037f` / `0.07f`, which previously left `spawnedShadows` stuck on clients with zero shadows), added a host-authoritative per-peer pass for Haunted (doppelganger, poltergeist vortex, daytime shadows, and door slams around any peer who took Haunted in a dark non-hideout interior) and Hard/Nightmare dynamic night shadows + generator-light clear, and allowed RN daytime shadows outside morning on both `ProxyShadowController` and client `SpawnClientShadow` so host and peer Haunted shadows actually render and behave identically for everyone (`NightmareDailySpawnPatch`, `NightNetHandlers`, `ProxyShadowPatches`, `ShadowSyncPatches`).
  - **Flat Foot remote footstep sync:** Fixed `WorldProxyEffectNetHandlers` to check RN's real skill name (`flatfoot`) and restored RN's native running volume (`1.6x` with Flat Foot, `1.4x` without) and alert radius (`450` vs `350`).
  - **Oven fade-in pause guard:** `LevelingMenuHideNoUnpausePatch` now releases `PauseSuppression.LevelingHold` only when `LevelingMenu.hide` will actually close, preventing an early Esc press during the oven fade-in or skill selection from letting `ShowCoroutine`'s delayed `Core.pause()` freeze the game locally (`NoWorldPausePatch`).

## 0.9.9-RO — Complete Reoccurring Nightmare v1.1g code parity
- **Follow-up hardening of 0.9.8-RO co-op fixes:** Audited all 0.9.8-RO changes
  against vanilla and Reoccurring Nightmare decompiled code and fixed seven
  regressions and edge cases:
  - **Host-authoritative porter package cleanup:** Clients no longer decide
    locally whether an existing `porterPackage` on the delivery pad is empty
    (which could delete an unopened full package on a second delivery or keep a
    stale cached package the host had already emptied). The host now removes
    spent packages authoritatively and sends `RemovedSpentCount` in
    `PorterTransport` so clients remove the exact same count
    (`PorterSpawnerSyncPatches`, `SyncMessages`).
  - **Hideout well sync before repair and on poison-well days:** `SendFeederStatesTo`
    now skips unrepaired wells, `TryApplyFeederState` holds both active and
    inactive updates until construction enables the well (preventing a queued
    repair from refilling an already-drunk well on late join), and morning
    refills push the incremented host day ahead of `FeederState` on the
    poison-well mutator so the well color matches (`StationNetHandlers`,
    `StationSyncPatches`).
  - **All-dead night morning single save and split-hideout respawn cleanup:**
    When the host died last at night, `TryResolveNightMorning` now clears
    `Player.skippedDay` cleanly after `startDay` and holds the trailing
    `Player.onDeath` save so the morning writes the world once (without a 4 s
    torso pause), and calls `HostClearHomesOfMorningDead` so clients waking in
    other hideouts have enemies and traps cleared around their spawn
    (`DeathStateTracker`, `NightDeathPatches`).
  - **Nightmare skill backup restore & edition probe reflection:** Fixed
    `ClientStateBackup.Restore` looking up `PlayerSkills.EnemyOfTheForest` as a
    property instead of a field (which prevented clearing or restoring the
    skill on client reconnect), and added `BindingFlags.Static` to the
    `SteamManager.UseSteam` edition probe (`ClientStateBackup.Restore`,
    `InstalledGame`).
  - **Relocated vanilla thrown knives, death-bag scan, and zero-delta barter
    rep:** Settling a vanilla stuck knife on a client now unparents it from any
    door or prop it hit locally before moving it to the host's resting spot;
    `DeathBagDropSyncPatch` snapshots all scene `DeathDrop` objects symmetrically
    in `Prefix` and fallback lookup; and `TradeCommit` broadcasts authoritative
    shared trader reputation even on an equal-value barter when the client's
    local estimate differed (`NightmareThrowableLandingPatch`,
    `DeathBagDropSyncPatch`, `TradeCommit`).
- **Clients can now open unsearched crates (Reoccurring Nightmare):** Wooden and
  metal crates (and waterlogged crates in Reoccurring Nightmare) use a pry progress
  bar (`disarmTime > 0`). In Reoccurring Nightmare, finishing the pry bar clears
  `disarmTime` locally without setting `searched` so first-open hooks still run;
  when the client then sent its first-open request, the host's copy still had
  `disarmTime > 0`, so the host rejected every unsearched crate as blocked. The
  host first-open commit now accepts pried crates, clears `disarmTime` during its
  authoritative open (restoring it if opening aborts), and broadcasts the searched
  flag to all peers. Finishing a crate's pry bar also no longer hits the trap
  disarm harvest sync (which could remove a waterlogged crate whose gas timer
  sets `disabled = true`) (`NightmareContainerOpenPatch`, `TrapDisarmHarvestSync`,
  `ContainerDeathDropNetHandlers`, `ContainerPendingNetHandlers`).
- **Clients no longer see the host's inventory UI when the host loots (Reoccurring
  Nightmare):** Opening an unsearched container on the host wrapped `Item.openInventory`
  in `NightmareLocationMutations` to record world mutations, and its prefab capture
  filter only excluded `Characters/`. Every `UI/InvSlot`, `UI/InvItem`, stack
  counter, and `tk2dTextMesh` spawned by the host's backpack and container windows
  was captured and broadcast as a location spawn, rendering the host's inventory
  slots directly onto the client's UI camera. `NightmareLocationMutations` now
  filters out `UI/`, `tk2dTextMesh`, `Audio/`, UI-layer objects, and anything
  parented under `UI` on both capture and receive (`NightmareLocationMutationPatch`,
  `NightmareCampaignPolicy`).
- **Host-authoritative Generator hidden loot (Reoccurring Nightmare):** Examining a
  generator in Reoccurring Nightmare grants one hidden reward (`playerUpgradeIngredient`,
  `ring2`, or `chitin`) and removes the generator's `Examinable` component. Previously,
  a client examining a generator rolled an item locally and then triggered the host to
  roll a second item for the host, while other peers kept the `Examinable` component and
  could loot the same generator again. Clients now defer generator examination to the host,
  which validates reach and Tank chase state, rolls once, sends the localized message and
  item to the examining player only, and removes the `Examinable` component across all live
  and late-joining peers (`NightmareGeneratorExaminePatch`, `ExaminableSyncPatches`,
  `ExaminableNetHandlers`, `ActorStoryFunctionPatches`, `LanNetworkManager.SessionHandlers.LateJoin`).
- **Enemy barks now reach clients (Reoccurring Nightmare):** `NightmareEnemyBarkPatch`
  checked `maxAmmo == 451` in a `Postfix` after `Character.doAttack` had already reset
  `maxAmmo` to `20`, so special enemy barks (Torch Villagers, Dream Black Chomper, and
  Sow Villagers) never broadcast to clients. The patch now captures the `451` sentinel in
  `Prefix` before `doAttack` clears it (`NightmareCombatUtilityPatches`).
- **Client startup RNG suppression for `Item.init` and `Character.Start` (Reoccurring Nightmare):**
  Clients could still run overhaul startup rolls in `Item.init` (Chapter 2 container
  `ShadowArmor`, locked/ambush `Wardrobe` loot, and `_Tree_medium_body_03` hollow-tree/hole
  rolls) and `Character.Start` (`sub_burned_01` `HumanSpider` bonus `ChomperRed` spawns,
  `ShadowArmor`, and random creature loot). Clients now suppress those rolls on shared world
  pads so host saves, `ShadowArmorState`, `BarricadeBulk`, and `ContainerStateSync` stay
  authoritative (`NightmareWorldStartupRngPatch`, `NightmareCombatUtilityPatches`).
- **Scaled blood splatters and impact FX parity (Reoccurring Nightmare):** Blood splatters
  spawned through `Core.AddPrefab` were forwarded in `Prefix` before callers multiplied
  `transform.localScale` (continuous damage `0.85-1.1x`, death/beartrap `0.85-1.1x`,
  creature hits `1.6x`, player hits `1.5x`, acid blood `1.1-1.2x`), and `Bullet.onCollide`
  read raw pooled `localScale.x` instead of the `1.3x` multiplier. Blood spawns now capture
  their post-spawn scale ratio on the same frame in `LateUpdate` before broadcasting,
  projectile impacts send the exact `1.3x` multiplier, hitscan/shooter fallback sends set
  explicit `1x` scale, and receivers clamp scale safely to `0.5-2.0x` (`BulletFXSyncPatch`,
  `CoreAddPrefabPatches`, `LanNetworkManager.Tick.Drag`, `PlayerFXNetHandlers`).
- **Shadow Armor 2D distance parity and proxy sync cleanup (Reoccurring Nightmare):**
  `ShadowArmor.checkIfInLight`'s nearest-player distance check now uses 2D `Core.trueDistance`
  to match native overhaul range math, and player-worn `ShadowArmor` proxy health sync uses
  a cached field reference instead of per-packet reflection (`NightmareCombatUtilityPatches`,
  `ShadowArmorSyncPatches`).
- **Protocol 87:** Bumped wire protocol to `87` so clients and hosts agree on host-deferred
  Reoccurring Nightmare generator examination.

## 0.9.8-RO — Co-op bug fixes & Reoccurring Nightmare parity

- **Full-codebase stability and exception-safety hardening:** Fixed verified crash,
  leak, and stuck-state bugs found across a full-mod audit without altering vanilla
  visuals or gameplay rules:
  - **Walkie-talkie self-echo now uses the radio filter:** Talking on a keyed walkie
    near another player's active radio never marked the self-echo speaker as walkie-active,
    so the voice bypassed the radio bandpass filter, static, and squelch tail.
  - **Pooled sound muffle cutoff restored cleanly:** Peer wall-muffle overrides now
    save and restore the original `AudioLowPassFilter.cutoffFrequency` before returning
    pooled audio sources to the game, and a microphone worker startup failure no longer
    leaves a half-started capture handle throwing each frame.
  - **Dream entry watchdog and dialogue edge cases:** The remote dream-entry watchdog
    now uses unscaled realtime so a paused game cannot stall recovery; promoted dialogue
    listeners release the NPC lock cleanly if their dialogue window is gone; portrait
    transitions, dawn fades, and host dialogue-outcome applies guard torn-down UI safely;
    and dialogue choice deduplication handles 24.9-day `TickCount` wraparound.
  - **Combat, night, and shadow cleanup:** Dead banshees now release remote agitation
    so clients are not left with a stuck scream/overlay; Dark Day shadow waves release
    their slot count when a remote owner dies or leaves before delayed spawns fire;
    remote day-death save coalescing resets on session stop and cannot wedge if the
    controller reloads; and night/world event patches guard null scene/singleton lookups.
  - **Inventory, containers, journal, and drops:** Container take/place/state handlers
    reject negative slot indices, clamp wire capacity, and stop falling through to a
    nearby container when a resolved entity has no inventory; failed dropped-item
    spawns destroy their empty shell instead of leaking it; oxygen-tank party coverage
    records a joiner only after the spare drop succeeds; and deferred journal bulk syncs
    re-queue when the UI is not ready yet.
  - **Config, UI, and wire hardening:** Startup config migrations defer saving so a
    read-only config file cannot abort mod boot; Russian title-art fallback now loads
    the English texture set; menu text commits bail safely if their callback rebuilt
    the screen; Steam unauthenticated-peer timeouts clear session link state; and
    `WorldSaveBegin`, `TradeCommit`, and `DesyncDigest` reject out-of-range counts
    instead of misparsing or over-allocating.
- **The porter's package could not be looted by clients:** The host could lose
  track of the package while it was inactive, and the general object-spawn sync
  could create a second, empty package on the client. The delivery now registers
  its package immediately and creates one copy per machine. A later delivery
  removes the emptied package the player already looted before placing the new
  one, and an emptied package that only one side still lists is no longer
  reported as a container desync.
- **Generator fuel drifted at a distance:** The host kept draining generators
  outside the physics sync radius while clients held on to an old fuel reading.
  Changes to tracked generators now reach peers regardless of distance.
- **A thrown knife could linger on a client after a hit:** The host removed the
  knife at its impact position, but the client copy could land farther away
  (or bounce off a wall the host's copy stuck into) and stay behind as a ghost
  pickup. The host now removes that throw by its ID, even when the two positions
  differ, and settles a copy that stuck elsewhere at the host's resting place so
  both machines show the same pickable item. A knife saved while stuck to a
  wall or the ground no longer writes a parentless save record (`pID 0`), which
  logged a `uniqueIdDict` error on the next load.
- **Client day-death bag never reached the host:** A client that died in an
  outside location could keep its death bag locally while the host had no copy,
  so looting the bag was denied. A loaded client can create its bag at the scene
  root because its `ItemContainer` is missing. The drop sync now identifies
  the new bag by instance ID, including bags created at the scene root.
- **The hideout well stayed dry for clients:** Clients skip the host's morning
  refill when they sync their clock. The host now sends the refill, and clients
  apply it once their well is repaired. Joining players receive the shared
  repair before the current water level, so a repair replay can't refill a well
  the party already drank from.
- **Shared trader sale reputation sync (Reoccurring Nightmare):** When a client
  sold items to a shared world trader (such as Wolfman or Piotrek), the host's
  authoritative trade-value calculation called `InvItemClass.getSellValue()` on
  a scratch slot whose `inventory` was null, throwing a `NullReferenceException`
  before updating shared reputation, stock, or broadcasting `ReputationSync`
  (leaving the client's screen updated while the host still saw the old
  reputation). The host now binds a player-side inventory to the scratch slot
  during pricing, temporarily sets dialogue context for trader overrides, and
  creates the `Flags.NPCState` entry if missing.
- **Client lootcrate & container first-open reach (Reoccurring Nightmare):**
  Clients could fail to open unsearched lootcrates and large containers because
  the host reach check only inspected a single root collider in 3D without
  remote-proxy lag slack, the client finish check measured 2D distance to the
  container's center pivot instead of its collider bounds, and stacked/adjacent
  containers could match a neighbor on `ContainerStateSync`. Reach checks now
  measure 2D XZ distance to the nearest enabled collider bounds (including
  child colliders) with proxy-lag margin on the host, and `ContainerStateSync`
  prefers the pending first-open container directly.
- **Night all-dead death bags & morning resolve:** When both the host and
  another player died during the night, the host resolved morning (`skipDay`,
  `Save`, and `DeathStateTracker.Reset`) immediately on frame 0 of the last
  player's death instead of waiting for `Player.onDeath` to finish its 3.5 s
  bag step and `DeathBagSpawn` sync, so the last dying player's bag was
  dropped after the morning save (and without the full-kit night-body rule),
  and a spectating host woke where they died instead of at home. The host now
  waits for pending local and remote night death bags to land before advancing
  morning, sends a spectating host home, and saves once after all bags are in
  the world. The day-start save vanilla schedules a frame later is now held
  until the day edge has read the skip flag, so the morning does not write the
  world a second time.
- **Protocol 86, flares:** Overlapping flares could freeze eligible
  creatures' animations or end the slowdown early. The host now combines
  flare coverage and sends the animation slowdown to clients. The creature
  returns to its underlying movement and animation rates when the last
  flare stops affecting it. A client's copy also drops the cached slowdown
  when the creature leaves its sync range.
- **Startup and quit log noise:** The edition probe and the missing overhaul
  skill properties no longer use `AccessTools` for members the stock game does
  not have, the Steam transport skips native cleanup after Steam has shut down,
  and the torch's stand-up clip uses the idle flame position without logging a
  missing emitter clip.

## 0.9.7-RO — Reoccurring Nightmare v1.1g co-op parity
- **Tank chases:** A nearby Tank could block the wrong player's item menu
  or examination. Clients now use the host's chase target, and the host
  checks the requesting player when applying a shared examination or
  first-open container request.
- **Wardrobe ambushes:** The host uses the original flat-distance trigger
  for every living player in the same area and remembers who set off the
  trapped wardrobe. The Chomper starts by pursuing that player even if
  someone else moves closer while the wardrobe is breaking.
- **Protocol 85:** Trader rolls use the acting player's position, gear and
  vital upgrades. Shared tool use validates the target and consumes one
  source item before publishing storage state. Strong stack capacity follows
  the actor without changing item prefabs.
- **Combat:** The host computes gunshot alert radius from the fired weapon
  and its silencer. Clients use the host's landing result for shared
  Nightmare throws, including water, explosion and recovery outcomes. New
  player proxies discard copied timed effects so an active host burn cannot
  leave an ownerless effect on reconnect.
- **World and workbench:** Chomper Bride door damage uses the attacked door's
  location when the host is away. First-open container changes preserve the
  host's fixtures and gas spawns. The host seeds shared bench storage and
  validates perk crafts before rolling bonuses or allowing refunds.
- **Client inventory crafting:** Restoring a client backup with an empty recipe
  list (for example captured during the prologue or before the hideout starting
  recipes) no longer wipes basic inventory recipes like bandages and lockpicks,
  and recipe restore now resets recipe initialization flags and rebuilds the
  personal crafting menu slots cleanly.
- **Verification:** All 637 regression tests passed. The hidden, muted
  two-player pilot entered the shared world with 731 Harmony patches per
  instance, zero patch failures and zero exception entries.

- **World and story:** Radio Tower entry and examination use the acting player's
  breather. Padlock 8684 shares its church and safe changes. The host owns shared
  expiry and overworld rolls so clients do not spawn their own meat lures or
  darkness vortexes.
- **Night warnings:** Clients see the Dread Night and Weak Oven cues against the
  host's clock and track when the oven warning has already been shown.
- **Traders and inventory:** Cripple's wheel hand-in shares stock and reputation.
  Remote trades use host stock and prices. The host validates and consumes a
  shared container item before a guest receives dismantling rewards. Workbench
  updates carry level-dependent effects and rejected upgrades restore more of
  the original item's state.
- **Combat and presentation:** Player state now carries worn Shadow Armor health
  and RN combat gear flags. Bullet impacts carry their size so observers see
  the same effect. The Cook duration hook uses the RN method signature, and
  replicated flames keep their native fade timer. Session joins require Protocol
  84 for these wire changes.

- **Chapter 2 handoff and world identity:** Clients transitioning to Chapter 2
  now hold their reserved slots and wait for the host's generated Chapter 2
  world package before resuming gameplay instead of generating divergent local
  maps offline (`ChapterProgressionPatches`, `ChapterCommitHandshake`,
  `ChapterSessionResume`, `WorldSaveShareService.SlotCommit`).
- **Authoritative doors, windows, locks, and location mutations:** Host bulk
  door snapshots now send pristine and modified RN health, door type, barrier,
  and lock state (`BarricadeNetHandlers.Bulk`, `BarricadeNetHandlers`). Added
  host-authoritative `NightmareLocationMutation` (183) replication for
  `Location.initializeLocation`, `Location.enter`, and `Padlock.Start` spawns,
  removals, activation toggles, and fixture refreshes
  (`NightmareLocationMutationPatch`, `NightmareWorldStartupRngPatch`).
- **Remote trade capacity and key follow-ups:** Host trade commit now
  preflights actual trader stock capacity (including Mutator 10 limits) before
  mutating stock, and defers RN key-conversion consequences until the host
  commit receipt (`TradeCommit`, `TradeSyncPatches`).
- **Combat, melee, and lingering fires:** Remote melee hits now report true
  flaming-sensor and multi-contact state, with host-authoritative pitchfork pin
  (`NightmareMeleePin`, 181) and shovel follow-ups (`ClientCombatPatches`,
  `CombatAttackNetHandlers`). Homemade Flamethrower impacts now resolve
  lingering campfires on the host and replicate them via `NightmareFloorFire`
  (182) (`NightmareFloorFire`, `FlameOriginPatches`,
  `NightmareCombatUtilityPatches`).
- **EMP lights, Kamikaze spores, and generators:** `LightStateMessage` now
  carries temporary EMP blackout duration separately from manual switch state so
  Moth and shadow outages recover cleanly (`DoorSyncPatches`,
  `WorldPhysicsSyncService.Lights`). Kamikaze poison spores follow the native
  animation frame with scene-scoped delivery (`NightmareCombatUtilityPatches`).
  In Reoccurring Nightmare co-op, Electrician fuel savings scope to living players
  at the generator's hideout (`GeneratorSkillPatch`).
- **Split-hideout night events, ambushes, and dawn rewards:** Night event
  anchoring scopes rolls across occupied hideouts (`NightmareNightEventAnchorPatch`),
  Hunter's Cottage ambient world mutations run authoritatively for remote
  visitors, and the Talking Tree burning midnight ambush routes both the
  immediate Tanks and the delayed backer Swamper to an eligible overworld peer
  when the host is unavailable (`NightmareAmbientAndAmbushPatches`). Dawn
  rewards now apply a fallen Vigilant player's reputation and signed Survival
  Pittance independently once per day and deliver Wolfman morning reputation to
  living clients (`MorningRepPatch`, `CombatDeathStateNetHandlers`).

## 0.9.6-RO — Reoccurring Nightmare v1.1g native co-op parity

### Three-player Reoccurring Nightmare pilot verification fixes

- Fixed eight Harmony target/transpiler mismatches surfaced on live Reoccurring
  Nightmare v1.1g startup (`Flame.onCollideWith`, `Door.init`,
  `WorldGrid.occupyGNodes` 5-parameter overload, `Character.getHit` 9-parameter
  overload, `Player.isInSight` 3-parameter overload, `CharBase.displayMessage`
  virtual call in `Item.openInventory`, and property/base-type lookups for
  `WhereAmI.bigLocation`, `Core.forbidInputs`, and `CharBase.isInside`),
  bringing live RN v1.1g startup to 699/699 patch classes applied with 0
  critical and 0 optional failures.
- Fixed a night-event state desync (`DESYNC Night e3`) where clients receiving
  `ScenarioSync` after a `TimeSync` nightfall edge did not call
  `NightScenario.setMe()` to clear prefab-baked `started`/`startedToday` flags
  (`NightNetHandlers.Scenario`).

### Campaign, saves, and slots

- Reoccurring Nightmare campaign rules (difficulty, modes, daily mutator,
  workbench variants, Mutator 3 skill-tree shuffle seed, and campaign one-shots)
  now live in a dedicated scoped checkpoint (`dwmp_nightmare.json`) separated
  from each player's personal Dark Substance / Syringe B progress (`int2`) and
  personal shadow hint state (`NightmareCampaign`, `NightmareCheckpoint`,
  `NightmareCampaignPolicy`).
- ManualSaves slots save and restore each slot's scoped Reoccurring Nightmare
  checkpoint atomically before profile rewrite and scene load (`SaveSlots`,
  `AddOnApi`).
- Fresh joiners initialize Reoccurring Nightmare starting lives using the
  overhaul's mode precedence (Hardcore, Nightmare, Supernature, Expanded World,
  Gung-ho, Ironman, True Ironman, and Mutator 9), while returning characters
  preserve zero lives and restored skills outside `progressionSkills`
  (`enemyOfTheForest`, `electrician`, `cook`) (`ClientStateBackup.Restore`).
- Reoccurring Nightmare's level-4 dream chance now honors the shared party
  level-5 dream slot so a level-4 player cannot trigger a second level-5 dream
  after the party has already played it (`SkillsMenuLevelDreamPatch`).

### World, locations, containers, and traders

- First-enter location mutations, actor-scoped `Location.enter` branches (such
  as table-leg durability drain), 8684 padlock story spawns, Wolfman dropped-item
  theft, Metal Cabinet lock removal tombstones, distance culling across split
  players, and outside-pad/Doctor's House return clock jumps (+51 / 800 / 880)
  are now host-authoritative (`NightmareLocationEnterPatch`,
  `NightmareLocationCullPatch`, `NightmarePadlockStoryPatch`,
  `NightmareReturnClockPatch`, `NightmareWolfmanTheftPatch`,
  `NightmareCabinetUnlock`).
- Nav Markers and Border Markers (`Items/Meat_marker`) route through map sync
  instead of generic world-item pickup replication (`NightmareMapMarkers`).
- Container first-open rolls, capacity changes, trader lazy stock initialization
  (Cripple and Chapter 2 Doctor), and extra item state (recipe tags, quality,
  uses, modifiers, and mounted flashlight charge) now travel across container,
  trade, drop, death-bag, and character-backup paths (`NightmareContainerOpenPatch`,
  `NightmareTradeOpenPatch`, `NightmareItemExtras`, `InvItemTransferApply`).
- Door and window hit actor attribution and deduplicated reinforcement options
  preserve overhaul melee/sprint rules and menu layout
  (`NightmareWorldHitActorPatch`, `NightmareConstructionOptionsPatch`).

### Combat, night events, clock, and weather

- Intentional Reoccurring Nightmare clock holds (Navigator skill, qualifying
  mushrooms, and Mutator 8 streak `timeFreeze`) now hold the host shared clock
  and pause hard-night spawns for the party without affecting personal holds
  such as the Wolf's trap (`NightmareClockHold`, `HostSharedClockPatch`,
  `NightSpawnFlagPatch`).
- Talking Tree burning-villager spawns (`waitToSpawnCharacter`), Sow kill
  villager ambushes (`Flags.setFlag`), Weak Oven Nights (`HardNightPartySpawn`),
  `WormsSpawner` night mushrooms and gas, Dark Day encounters when host and
  clients are both outdoors, and Wolfman night departure visibility now run
  authoritatively on the host across all eligible players and hideouts
  (`NightmareWaitToSpawnCharacterPatch`, `NightmareSowKillPatch`,
  `NightmareWormsSpawnerPatch`, `NightmareDarkDayAuthorityPatch`,
  `NightmareWolfmanDeparturePatch`).
- Fixed reversed `attackPlayer` / `canSpawnInside` parameter positions in
  `NightmareNightPopulation` and `NightmareDailySpawnPatch`, and synchronized
  profile day, step interval, baseline clock snapshots, Supernature seventh-day
  hunger, and dawn healing thresholds (`WorldWeatherTimeNetHandlers`).
- Synchronized poisoned enemy health-bar tint, Swamper non-jumping 1.5x melee
  damage, Nightmare/Mutator 12 smell ranges, Supernature Rabbit contact bites
  and client loot suppression, Feeder Swamper ambushes, Lure difficulty/size
  drain, explosion 0.70x scaling and Mutator 14 speed/durability drain,
  Third-Eye 451f light exclusion and Hardened Torch 1.6x radius, shotgun
  per-pellet cut rolls, RN footstep / silenced-firearm AI alert ranges,
  flaming torch ignition and pitchfork pinning on client melee hits, RN throw
  distance/velocity/upgraded-knife bonuses, partial door reinforcement
  (101–105), Dark Day Forest Spirit flee/expiry, peer shadow far-swipe/day-end/
  dream cleanup, EMP blackout durations, Kamikaze death spores, enemy barks,
  client Hunter's Cottage / WhereAmI / Door / Window / Padlock / Dream-wake /
  Ch2 bunker / WorldGrid / Character.init / Flare / ShadowArmor / Flame client
  RNG guards, Sap Staff Loot Share exclusion, Piotrek/key trade consequences,
  Chapter 2 Tank chase interaction gates, and Nightmare ChomperBlack chase music.

## 0.9.5-RO — Reoccurring Nightmare co-op playtest

### Overhaul setup and compatibility

- The `-RO` suffix marks the first YokWare build with Reoccurring Nightmare
  support. Later releases list the supported overhaul version in their notes.
- YokWare recognizes the Reoccurring Nightmare v1.1g code and resource files.
  Multiplayer opens a setup screen when Nightmare co-op is off. Choose
  **Enable on next launch** and restart to host or join. A Steam invite also
  opens setup, with a reminder to accept it again after restart. Settings
  lets you opt out or undo a pending change. Solo play keeps the separate
  Nightmare save folder and can read earlier shared campaigns.
- Hosting checks both players' game editions before sending world data. A mixed
  vanilla and overhaul lobby is refused with a reason.
- Steam overlay invites, launch links and reconnects now check for a compatible
  install and healthy patches before joining, just like the multiplayer menu.
- On Steam launches, YokWare can initialize Steamworks if the overhaul's
  `SteamManager` skips it. GOG still uses Local network (`NightmareSteamRuntime`).
- `NightmareChapterSavePatch` binds `SaveManager.Decrypt` only after `Prepare()`
  confirms Reoccurring Nightmare, preventing Harmony initialization errors on
  vanilla Darkwood installs.
- LAN character backups use the local install key when Steam has no user
  handle, without throwing an exception for each identity lookup.

### World, saves, and chapters

- World transfers keep the host's modes, mutators, and workbench variants.
  The old co-op save marker used the same profile field as Gung-ho.
  The received campaign uses the host's values, including unlock and mutator
  preferences checked for key existence (even when set to zero) (`NightmareCampaign`).
- Entering a co-op epilogue awards the overhaul's unlocks on each machine.
  The title screen reads the player's own unlocks, and the running campaign
  keeps the preferences it was shared with.
- Reoccurring Nightmare reads both formats its chapter writer produces. A plain
  JSON `savch.dat` received after a chapter move no longer goes through the
  encrypted-save decoder (`NightmareChapterSavePatch`).
- A save could stall while loading an NPC that had no authored waypoint near
  its spawn. The overhaul's position search kept retrying beneath the same
  roof until the stack overflowed. A blocked sample now uses the game's
  bounded waypoint retry and keeps its outdoor placement checks (`NightmareWaypointSearchPatch`).
- Saving a newly spawned creature could reuse an ID that was already in the
  loaded save registry. New save IDs now skip occupied entries.
- A player with an empty bag and no levels keeps their own lives, vitals and
  character state when rejoining or changing chapters. Character backups used
  to discard that player as empty, so loading the shared chapter could give
  them the host's life count. A party chapter restart still discards pre-wipe
  characters (`ClientStateBackup`, `ChapterTransitionHelpers`).
- Closing Darkwood from a co-op world keeps the client's current backpack
  for their next join, including items acquired since the host last saved.
  The client writes its character backup during shutdown (`WorldSaveGuards`).
- A connected client's blocked autosave used to rewrite co-op metadata and
  queue a fingerprint of files it had never changed. The client now does that
  work after the host-coordinated save.
- If the game skips a host save, clients no longer receive a checkpoint
  notification for a world the host never wrote.
- Joining from a dawn save no longer starts the morning event on the client's
  offline loading copy before the hideout is ready. The host owns that event.
- The host clock now waits for a local player and profile before changing the
  client's lighting. Applying it on the title screen could throw while the
  client waited for the world download (`WorldWeatherTimeNetHandlers`).
- The joiner's prologue waits for its tutorial scene while the additive load
  is in progress. Timing out during that load could skip the intro and place
  the player on a tutorial map after reconnecting (`PersonalPrologue`).
- Vine rotation sync supports both builds of the game. Reoccurring Nightmare
  removed the vanilla field that tracks whether a spawner has run. YokWare
  skips that lookup on the overhaul (`CosmeticRolls`).
- When another player upgrades the shared workbench, an open bench rebuilds its
  recipe list for the new level. Newly unlocked recipes show up without
  closing the bench (`JournalNetHandlers`).

### Nights, storms, and dawn

- Reoccurring Nightmare now rolls night populations through v1.1g's own
  spawner at each occupied hideout. Co-op scales the roster and spawn rate
  per hideout while keeping the overhaul's species, mode, armor, and targeting
  rules. When a Human Spider dies, its field-of-view controller is removed
  before its sight sensor, so Unity can clean up both.
- Only the host rolls the overhaul's night encounters, including for an
  occupied world location when the host is away. A client can end a running
  event using the shared clock without rolling another encounter
  (`ClientNightEventStartBlockPatch`).
- Dark Day keeps its local lighting on clients while the host rolls the
  encounters. If the host is underground or on a separate map, Dark Day can
  send its encounters after a living player in the overworld. Its daytime
  shadows are visible to clients, and only the selected player gets the curse
  and the one- or two-shadow count.
- Supernature storms keep their own schedule while the host is on a separate
  map, and their wind can end while rain continues. Scripted rain starts also
  reach outdoor players when the host is inside an underground location
  (`RainStartPatch`). The overhaul's delayed cloud effect no longer brings back
  wind and smoke after the storm wind has ended.
- The daily reinforcement mutator gives the host one encounter to roll around
  an eligible player. Its pending spawn travels with the shared world. Extra
  mushrooms and torch villagers come from the host.
- Dawn uses the overhaul's trader reward table. A fallen player settles their
  own signed Survival Pittance at their respawn hideout, while survivors get
  their regular reward. The host uses the respawn location from the death report.
- A fatal night hit could request a checkpoint before the death animation
  registered the player as down. That saved their zero-health character on
  both machines. The save guard now covers the start of the death as well
  as quitting or disconnecting while down. The last living checkpoint stays
  on disk until morning recovery.
- Reoccurring Nightmare's empty skill-menu callback could bypass the night
  loot bag and the character snapshot used for a same-night rejoin. Both now
  run from the death coroutine itself.
- Reoccurring Nightmare's limited-life modes use the lives left after the death
  for shared permadeath. Standard Nightmare follows its five-life starting rule.
  The shared respawn keeps the overhaul's real difficulty throughout.
  A last-life death that the party survives keeps that player's save slot active.
  The overhaul's delayed single-player death marker had caused it to delete the
  slot the next time the player opened the profile list.

### Combat, items, and dreams

- Clients receive shadow armor that was added after a creature spawned, and
  armor acquired after spawn protects the creature immediately. Only the host
  counts periodic light and fire damage to shared armor, so the same light
  source no longer damages it again on each client. Direct hits on the overhaul
  update shared armor immediately, and a break sends one final state. Player
  armor and armor on personal maps take damage and break locally
  (`ShadowArmorSyncPatches`).
- Client hits carry the attacker's weapon, upgrades, rush, stance, combat,
  skill, and gear state so the overhaul's damage and bleeding rules use the
  weapon that hit the target. The personal hit mutator rewards the attacker
  (`NightmareHitMutator`, message 180).
- The combat mutator keeps v1.1g's kill sequence for clients. The first
  qualifying kill primes the buff and later kills roll it until the player
  takes a normal hit. The host sends the empty notification packet without
  interrupting the kill.
- The overhaul's enemy retargeting uses the chased player's skill. Reinforced
  doors keep their type and health for connected and late-joining players.
- Mounted flashlight beams reach other players, and their battery charge
  survives shared-container updates, ground drops (live and late-join), and
  reconnects.
- Thrown Nail Bombs keep the fuse they had at release. A bomb cooked in someone's
  hand goes off at that player, with the host resolving damage and scattering shrapnel.
  Clients load the scorch mark from the game's ground prefabs.
- A completed shared dream clears the client's entry-transition flag, so the
  client returns to overworld rules after it wakes.

### Pilot checks

- A two-instance Windows GOG smoke test reached Chapter 1 over LAN in both host
  assignments. Each peer downloaded the world, loaded its local copy, rejoined,
  and saw the other player on the shared clock. The run skipped the prologue.
- Follow-up pilots covered both personal prologues, a three-player LAN session
  across both loaders, a client last-life night death and dawn recovery, the
  bunker dream dialogue door, and matching Chapter 2 world layouts after the
  host's world transfer. The [co-op coverage checklist](DarkwoodMP.Mod/docs/COOP_COVERAGE.md#reoccurring-nightmare-v11g)
  records the scope and remaining checks.

## 0.9.4 — night monsters scale per hideout by default

- Night monsters now scale with the living players in each hideout by default.
  At the base x1 setting, one player gets the vanilla spawn pace and per-kind
  limit, two together get double, and three together get triple. If two players
  share one hideout and a third stays elsewhere, the hideouts get x2 and x1
  respectively. The host can still turn this off in Host settings. Existing
  saved settings are retained (`ModConfig`, `CoopBalance`, `NightSpawnFlagPatch`).

## 0.9.3 — shared saves, death bags, and Chapter 2 travel

### Reconnect saves, death bags, and manual-save pins

- A client no longer writes the shared world during a gap in its connection.
  Vanilla saves and the manual-save add-on use the session role, so world writes
  still come from the host (`SaveSyncPatches`, `AddOnApi`).
- A death now syncs the exact bag it created, after the night-death path fills
  it. Repeated loot notices cannot remove a neighboring bag, and observers
  receive a client's final take before the emptied bag is removed
  (`DeathBagDropSyncPatch`, `CombatDeathBagNetHandlers`).
- Manual save slots keep the party's map pins as they were at the time of the
  save. Loading a slot moves its board to the newly minted campaign ID
  (`CampaignFiles`, `MapPinStore`).

### Tower triggers and pad loading

- Tower view and Road Home arrival triggers recover when a pad load temporarily
  blocks the local player's entry. They ignore duplicate contacts and discard
  queued entry events after departure. The tower also restores its view when the
  trigger is unloaded before the player gets an exit callback (`LocalAreaPresence`).
- A local trip and a remote arrival can overlap while loading the same pad.
  The second load now waits for and reuses the first pad. The host restores the
  previous grid if a remote-only load changed it while local travel was pending
  (`OutsidePadSlots`, `RemotePadSpawn`).
- The well uses its assigned layout through a brief reconnect, and a late join
  that receives the well's reserved slot also receives its layout (`OutsidePadSlots`).

### Radio tower visibility, Road Home exits, and village well layout

- The radio tower's darkness and reveal triggers now follow the local player. A
  teammate inside a trigger could keep the mask up after the local player left.
  The banshee scream overlay has its own cleanup (`EventTriggersProxyPatches`).
- The Road Home entrances from the tower underground and the burned tree route
  now fire for each player's own body. A remote stand-in could occupy either
  repeatable trigger first and prevent the real player from starting the trip
  (`EventTriggersProxyPatches`).
- Players entering the village well at the same time could still roll different
  layouts before the first pick reached the host. The host now picks `layout2`
  or `layout3` before sending the well's pad assignment and reads the surviving
  layout from an existing well (`OutsidePadSlots`).

These changes need a co-op playtest.

## 0.9.2 — spectate camera pin, knife throw guard, ghost rabbits

Code-only verification (build clean, focused tests pass): needs a real dual-box
playtest before it counts as verified.

- **Ghost rabbits on the client (stuck, host-invisible).** A live client body with
  no host id and no synced twin in range is nothing the host drives — client AI is
  suppressed and no snapshots carry it — so a pre-handshake, link-flap or
  runtime-pad leftover sat frozen forever while the host never had it. The
  unmatched cleanup hid twins and out-of-interest roamers but left exactly this
  case visible. It now hides those too, unless a pending host entry is about to
  claim the body; matchers still find hidden bodies and adoption reactivates
  through the next snapshot (`ClientEntityInterpolationService.Tick`).

## 0.9.2 — spectate camera pin, knife throw guard

Code-only verification (build clean, focused tests pass): needs a real dual-box
playtest before it counts as verified.

- **Camera edge-pan died after any spectate.** Three spectate exit paths
  (`ExitAndRespawn`, `ExitWithoutPositionRestore`, `ForceExit`) plus the final-dream
  cleanup left `CamMain.followTarget` pointed at the local player. Vanilla only ever
  sets that for the epilogue cinematic; while non-null, `CamMain.FixedUpdate` glues
  the camera to the target instead of panning toward the cursor, so after the first
  death-spectate the camera never moved again. All four now leave it null
  (`SpectatorModeController`, `FinalDreamsceneManager`). Proven by the vanilla
  experiment: unmodded game pans fine.
- **Knife fast attack shows as a throw on the peer (candidate hardening, not yet
  confirmed).** `Player.throwItem` now only fans out when vanilla actually threw:
  if the captured held copy's `ThrownItem.thrown` is still false in the postfix
  (a swing that never released, a cancelled windup), no `ThrowableSpawn` goes
  out, so peers cannot invent a projectile the thrower never had. No protocol
  change. If what the peer sees is the arm motion rather than a flying knife,
  this is not it — that would be animation relay, and I need to know which of
  the two it is (does a knife fly on the peer's screen, or just the arm move?).

Protocol history (newest first):

- **81**, 0.9.5-RO: `DroppedItemSpawn` gains `MountedLightCharge`; `ShadowEvent` gains optional `DarkDayCount` (Dark Day shadow wave count).
- **80**, 0.9.5-RO (pre-release): new `NightmareHitMutator` (180), host→attacker; `PlayerAttack` gains `NightmareAttackFlags`; `ContainerItem` gains `RechargeMountedLight` mode (5) and `MountedLightCharge` (also on `ContainerTakeDenied` and `ContainerStateSync`); `ThrowableSpawn` gains `BombCookoff` and `BombFuseRemaining`; `NightmareProfileOptions` gains `PreferencePresence`.
- **79**, 0.9.5-RO (pre-release): `Handshake` gains `Edition`; `WorldSaveBegin` gains `NightmareOptions` (`NightmareProfileOptions`); `BarricadeEvent` gains `Reinforced` mode (3) and `ReinforcedBaseHealth`; `PlayerAttack` gains `WeaponType` and `WeaponUpgrades`.
- **78**, 0.9.1: `LocationPadSlotEntry` gains `SetPick` (the surviving layout set), new `LocationPadSlotPickReport` (179), client→host.
- **77**, 0.8.308 to 0.9.1: `LocationTransport` gains `TargetKey`, the point inside the location to land on.
- **76**, 0.8.306 to 0.8.307: new shared `MapPieceWire` (name, outside-location anchor, X/Z): `MapElementDiscovered` (69)
  is one piece, `MapStateSync` discoveries are pieces instead of bare names; `JournalItem` gains `Popup`.
- **75**, 0.8.297 to 0.8.305: `CoHold` (170) gains mode 5, `ModePlayerPush`: a player walking into another
  player, sent to the pushed player.
- **74**, 0.8.294 to 0.8.296: `PlayerEffectSync` with `MovedHome` carries the home it left (`FromX/Y/Z`);
  new `PartyHomeMoves` (178), host to a joiner: the party's home moves kept with the world.
- **73**, 0.8.293: the entity snapshot leaves out an entity's clip name while it is unchanged
  (`Flag2ClipSame`, 64); the clip now follows the loop flag on the wire.
- **72**, 0.8.286 to 0.8.292: new `PartyCharacter` (177), host to clients: another player's stored character.
- **71**, 0.8.285: `SaveSync` (was empty) carries `ShowIndicator`, whether the Save behind it showed the
  corner "Saving" indicator.
- **70**, 0.8.282 to 0.8.283: `ScenarioEventFired` gains `AnchorActors` (the player each anchor's scene played for);
  `ShadowArmorState` gains the wearing creature's `EntityId`.
- **69**, 0.8.281: `MeleeWorldHit` gains the struck item's furniture save id and name.
- **68**, 0.8.278 to 0.8.280: new `ObjectSpawnerFired` (175) and `OxygenTankRecords` (176); `PeerRoster`
  gains the host's `NextCreatureId`.
- **67**, 0.8.276 to 0.8.277: new `OxygenTankSet` (174); `OxygenTankTier` (157) retired.
- **66**, 0.8.274 to 0.8.275: `PlayerAttack` gains `CanInterrupt` and `NormalHit`; `FriendlyFire` gains
  `CanInterrupt` and `NormalHit`.
- **65**, 0.8.272 to 0.8.273: `DreamEnded` gains `WorldOutcome` (the outcome whose world events the dream's end runs).
- **64**, 0.8.265 to 0.8.271: `SessionSettings` gains the host's `SoloHomeDream`.
- **63**, 0.8.259 to 0.8.264: `TradeCommit` gains the trade's change to the trader's standing; a
  `DialogMirror` element gains the language entry its text came from; `PlayerEffectSync` uses
  a spare bit (`MovedHome`, Flags2 64).
- **62**, 0.8.252 to 0.8.258: new `PeerNotice` (173). 0.8.257 uses a spare bit of the entity
  snapshot (`Flag2LeftRange`, 32); the layout is unchanged.
- **61**, 0.8.248 to 0.8.251: `VoiceData` (129) carries Opus; with flag 2 its data starts with the voice
  block's length (2 bytes).
- **60**, 0.8.247: new `DreamLeft` (172).
- **59**, 0.8.243 to 0.8.246: new `DoorSwing` (171); `BarricadeEvent` drops the attacker position.
- **58**, 0.8.241 to 0.8.242: `DragSync` gains the co-holder's id and where it stands; new `CoHold` (170).
- **57**, 0.8.240: `ConstructibleConstruction` gains the save id and the repaired item's pose;
  new `ItemPose` (169).
- **56**, 0.8.239: `ContainerItem`, `ContainerStateRequest`, `ContainerStateSync` and
  `ContainerTakeDenied` gain the furniture's save id; `ContainerTakeDenied` gains mode 2 (return).
- **55**, 0.8.230 to 0.8.238: `BarricadeEvent` (destructible items) gains the item's name.
- **54**, 0.8.212 to 0.8.229: `VoiceData` (129) gains flag 2: a second codec block after the voice,
  the sounds the talker's radio picked up.
- **53**, 0.8.200 to 0.8.211: the world share package gains `savplc.dat` (container slots a player
  stored items in). No message layout changed; the bump keeps every player on a build
  that reads and writes the file.
- **52**, 0.8.189 to 0.8.199: `PlayerState`'s walkie trailer becomes a state byte,
  `WalkieState`: none, off or flat, on in a pocket, on in hand, plus underground.
- **51**, 0.8.187 to 0.8.188: `VoiceData` (129) carries the mod's own voice codec
  instead of Steam Voice.
- **50**, 0.8.185 to 0.8.186: `PlayerState` gains the `CarriesWalkie` trailer.
- **49**, 0.8.184: `VoiceData` (129) gains the talker's loudness byte.
- **48**, 0.8.182 to 0.8.183: new `PlayerName` (168), `PeerRoster` entries gain the
  player's name.
- **47**, 0.8.177 to 0.8.181: `PlayerState` gains the `ClockHeld` trailer.
- **46**, 0.8.176: `NightDeathState` gains the rejoin resume and its position,
  `PlayerDied` gains the dying player's home, the entity snapshot's second flag byte
  gains the in-sight bit.
- **45**, 0.8.170 to 0.8.175: `Handshake` gains `WorldGeneratedLocally`.
- **44**, 0.8.165 to 0.8.169: `ScenarioEventFired` gains the scenario name;
  `GameEventsFired` gains the scene-piece flag in 0.8.167.
- **43**, 0.8.162 to 0.8.164: new `MapPinRequest` (166) and `MapPinEvent` (167),
  `MapMarker` (68) and `MapMarkerRemove` (72) retired, `MapStateSync` carries the
  party map board.
- **42**, 0.8.142 to 0.8.161: `WorldClock` (165) removed with the 0.8.141 rollback.
- **41**, 0.8.141: new `WorldClock` (165).
- **40**, 0.8.140: new `CosmeticState` (164), `ExamineObject` gains the drawn pool
  line, the entity descriptor gains the look key.
- **39**, 0.8.139: new `DialogHandInClaim` (161), `PauseMenuState` (162) and
  `WorldPause` (163).
- **38**, 0.8.138: new `DialogMirror` (160).
- **37**, 0.8.137: new `DialogHandInGone` (159).
- **36**, 0.8.136: new `QuestHandoff` (158).
- **35**, 0.8.135: new `OxygenTankTier` (157).
- **34**, 0.8.134: `OxygenTankStash` (70) and `CompressorTankConvert` (71) retired.
- **33**, 0.8.133: `ItemSpawn` gains `PlacerId`, `PlayerScare` gains `ScaryFace` and
  `CasterId`, `WorldSaveBegin` gains `Difficulty`, `DroppedItemSpawn` gains the drop
  velocity, `PlayerEffectSync` gains a burning byte, health, darkness, skills, the
  home oven and the in-ending flag, `PlayerBurning` the curse flag, `DeathBagSpawn`
  the location marker, `ThrowableSpawn` the recoverable weapon and the flare age
  (throw id and remaining life removed), `ShadowEvent` its end and owner, `TimeSync`
  the overworld time, `CutsceneSync` action 6 (dream entry cancelled),
  `MapElementDiscovered` the pin position, `ChapterTransition` `StartOver`,
  `DragSync` its sample time and end pose; new `PorterTransport` (150),
  `PlayerSpecial` (151), `TradeCommit` (152) and the desync check's `DesyncDigest`,
  `DesyncDetailRequest`, `DesyncDetail` and `DesyncReport` (153-156);
  `ThrowableDespawn` (125) retired.
- **32**, 0.8.132.

This file is a public ship log. Code-only status and runtime status are called
out separately. A runtime item is not considered verified until it has been
tested in the game.

---

## 0.9.1 — stuck banshee overlay, shared achievements, hardcore morning wipe

Code-only verification (build clean, focused tests pass): these need a real dual-box
playtest before they count as verified.

- **Same pad, different interiors on host and client (the village well).** Vanilla
  `Location.Awake` picks one of the location's layout sets at random and destroys the
  rest, per machine — one player got the passage, the other a wall. The first spawner
  now wins: its pick rides the pad-slot assignment (`SetPick`, protocol 78, new
  `LocationPadSlotPickReport` (179)), and every later spawn of the same location
  forces it instead of rolling again; a client that spawned first reports its pick so
  the host converges on it.

- **Stuck black screen after leaving a screaming banshee.** The victim's overlay only
  ever cleared on the host's release message, which never goes out when the banshee is
  destroyed with its location or its id cannot be resolved anymore. Two cures: any far
  teleport now fades the overlay out (`BansheeOverlayTeleportFailsafePatch` on
  `Player.teleportTo`; a still-valid scream raises it again through the normal sight
  and agitation paths), and a release whose banshee id is gone still goes out with id 0
  (`HostAIPatches.Targeting`), which only clears the victim's overlay and scream.
- **The second player could never pass the snail eye.** Object-owned sight triggers
  (`InSightOfPlayer` with no `Character` owner — the eye gaze and its open/close
  loop) had their `Update` suppressed on clients along with creature AI, while their
  `multipleFire` events are never fanned out from the host. The client's eye froze
  open forever. Scenery sight now runs locally on clients as vanilla does
  (`ClientAIConditionalHelper`, `AiSuppressionPolicy`); creature sight stays
  host-driven.
- **Achievements only landed on one machine.** Unlocks are a `GameEvent` step the sync
  never handled, and the per-machine `Flags.achievements` list never travels. Unlocks
  now ride the flag channel (`achievement:` names, no protocol change): whoever earns
  one fans it out, the host rebroadcasts, every peer grants it locally
  (`FlagSyncPatches.AchievementSync`, `FlagNetHandlers.ApplyAchievementSync`).
- **Death bags sometimes arrived empty on peers.** The bag snapshot went out in the
  same `dropBody` call that the night-body fill (`MoveRest`) runs in, so whichever
  patch ran first decided what the peer got — down to an empty bag for a small
  backpack. The send now snapshots a frame later (`DeathBagDropSyncPatch`), after
  every same-frame fill has completed.
- **Hard / Nightmare never ended the run.** Only a simultaneous night wipe with every
  death eligible ended it; a day last-life death spectated until morning and was then
  released, so out-of-lives parties played on forever. At the host morning edge, a
  party that is down and fully eligible now runs the permadeath outcome instead of
  releasing (`DeathStateTracker.ShouldWipeInsteadOfMorningRelease`,
  `PermadeathPolicy.MorningWipeApplies`).
- **Scripted personal transports could strand a peer in a black void.** If the
  UniqueObject landing point has no copy on the replaying machine (an unspawned pad),
  vanilla built an empty target list and threw after fading to black with inputs
  locked. The replay now checks first: a missing target defers the event with the
  target named (`GameEventNetHandlers.TransportTargetsResolve`,
  `GameEventPersonalPolicy.FirstMissingKey`) so the pad load can still carry the
  peer late instead of stranding them.

## 0.9.0 — restore missing outside-location spawn references

- A reported host and guest black screen on entering the doctor's underground bunker ended in
  `OutsideLocations.transportToLocation` with a null reference. One possible cause is a saved
  location losing its player spawn reference. Before multiplayer transport, the mod now restores
  that reference from the location's own direct `PlayerSpawn` child, as vanilla initialization
  does, and logs the repair. It does not replace an existing spawn or invent a position.
- The original missing object is unknown, so this is a suspected fix, not a confirmed diagnosis;
  the reported doctor-to-bunker sequence still needs a playtest. File: `OutsideLocationSpawnRepairPatch.cs`.

## 0.9.0 — version milestone

- Bumped the product version to 0.9.0; gameplay and wire protocol 77 are unchanged.
- This version bump does not establish compatibility with other mods.

---

Earlier 0.8.x and older entries are preserved in git history.
