# Reoccurring Nightmare v1.1g — 100% Native Co-op Coverage Plan

This document records the original code audit and later follow-ups for
Reoccurring Nightmare (RN) v1.1g on Darkwood 1.4.2. The numbered gaps and
closure ledger describe the audit baseline. See [co-op coverage](COOP_COVERAGE.md#reoccurring-nightmare-v11g)
for the current verification record.

- **Audit baseline:** `dev` at `03943d7` (Protocol 83, highest message ID 183).
- **Verified RN v1.1g fixture SHA-256:**
  - `Darkwood_Data/Managed/Assembly-CSharp.dll`: `96D50FFA00378F37CC8CDDBABA879404F9D9AB98C0B621CB44027A56F4D0B099`
  - `Darkwood_Data/resources.assets` (`Resources.assets`): `C791450C855F0D0F33FE31EB52BD40028EA59652A37EED0CB9F07F15860A112F`
- **Audit scope:** All **115 changed C# files** (`diffs/*.diff` against vanilla 1.4.2) and all **345 changed serialized objects** in `resources.assets` (`assets-detail.txt`, `assets-diff.txt`, `assets-strings-diff.txt`), cross-checked directly against the current `DarkwoodMP.Mod/` and `DarkwoodMP.ManualSaves/` code on disk.
- **Coverage status at audit:**
  - **77 / 115 C# files** are already **COVERED** in code or **LOCAL_SAFE** (deterministic local presentation/input/math on identical RN binaries).
  - **345 / 345 serialized objects** are accounted for (**SHARED_IDENTICAL_ASSET** or **COVERED** via host-authoritative worldgen, loot, scenario, and event sync; guaranteed identical on all peers by `GameEdition.NightmareResourcesSha256`).
- The baseline identified **38 gaps** across lifecycle, world, night, inventory
  and combat. Later passes landed fixes for multiple entries and still require
  scenario-specific verification.

## Protocol 84 verification

The gap descriptions below record the audit baseline. The current candidate
contains work for Waves 1–5. The full suite passed 575 tests. Both hidden, muted
GOG copies of RN v1.1g loaded 724 Harmony patches with zero failures, joined
over LAN, entered the shared world and shut down cleanly. The logs contained
Unity scene errors and no unhandled exceptions. Campaign scenarios and late
joins within individual mechanics still require Wave 6 verification.

| Wave | Status after code review |
| --- | --- |
| 1 | Code landed. Verify remote lure expiry and its inventory debit, the church safe snapshot, and host-away door destruction. |
| 2 | Code landed for both warnings and both client spawn guards. Verify the triggers during play. |
| 3 | Shared dismantling uses a host commit. Trader variant rolls still need acting-player inputs, and shared tool changes and stack limits still need authoritative handling. |
| 4 | Workbench level, refund and rollback hooks landed. Verify starter stock, first-open mutations and the bench perk combinations. |
| 5 | Worn armor, effect scale and several combat hooks landed. Remaining code includes remote silencer alert ranges and host-resolved throwable landing outcomes. |

At that stage, Waves 1–5 still had the checks and implementation gaps above.
RN co-op required the experimental opt-in.

## Protocol 85 follow-up

| Area | Implementation |
| --- | --- |
| Trader stock | Native variant rolls read the scoped player's location, inventory and vital upgrades. Host snapshots carry capacity, absolute slots and tags to the trading player, observers and later openers. |
| Shared items | Shared tool requests validate source and target before applying repair, acid or battery changes. Stack limits are calculated per actor. Trader sales use the host's placement plan and send revised stock to the buyer and observers. |
| World | The Chomper Bride door check uses the struck door's location. First-open snapshots include renamed containers and host-created gas. The church safe uses the existing host location-mutation and inventory snapshot path. |
| Workbench | Hosts prepare starter storage for remote opens. Perk craft requests validate the party's material pile and return the host's upgrade roll and refund decision. |
| Combat | The host computes silenced alerts and owns landing outcomes for tracked throws. Live peers match outcomes by owner and projectile ID. Late joins receive persistent gasoline and grounded recoverables. Noise-lure cookoffs check the actor's carried count. |

The full Path B regression suite passed 636 tests with zero failures, skips,
or build warnings. The hidden and muted LAN pilot used two GOG RN v1.1g
fixtures. Both applied 731 Harmony patch classes with zero critical or
optional failures, completed the handshake and entered the shared world.
The client received the host's Molotov and gasoline spawns. The client
equipment command did not result in a throw. Both logged the normal session
shutdown and exited with Windows status `0xC000013A`. No exception entries
appeared in the final logs. Unity logged scene errors during startup.
The pilot logs are under `artifacts/protocol-84-audit/rn85-verified/`.

The campaign scenarios, third-player observation and mid-mechanic late
joins in Wave 6 remain open. Ordinary multi-slot container moves still use
the existing optimistic send and rollback path. Full co-op coverage has yet
to be demonstrated.

## Current code recheck

All 38 audit gaps across Waves 1–5 plus newly uncovered RN v1.1g binary parity
items are now closed in code (Protocol 87):

- The Sniffer carries the adjusted start radius through the attack check.
- The host resolves tracked throwable landings and publishes the outcome.
- The shared wardrobe ambush uses the native flat trigger range for same-area
  players and carries the triggering player into the delayed spawn.
- Tank interaction restrictions follow the host's actual chase target, including
  when the host replays a client's examination.
- Overlapping flares share one host slowdown, and creature snapshots carry the
  animation slowdown to clients and late joiners.
- Generator hidden-loot examination (`Examinable.examine` on `Generator*`) is
  host-authoritative: clients defer to the host, only the examining player gets
  the single rolled reward (`playerUpgradeIngredient`, `ring2`, or `chitin`), and
  every live and late-joining peer removes the `Examinable` component.
- Enemy `maxAmmo == 451` barks now capture the sentinel in `Prefix` before
  `Character.doAttack` resets `maxAmmo` to `20`.
- Client startup RNG guards now also cover `Item.init` (Chapter 2 `ShadowArmor`,
  locked/ambush `Wardrobe` rolls, `_Tree_medium_body_03` hollow-tree/hole rolls)
  and `Character.Start` (`sub_burned_01` `HumanSpider` bonus spawns,
  `ShadowArmor`, and random enemy loot).
- Blood splatters capture post-spawn `localScale` multipliers on the same frame
  in `LateUpdate` before broadcasting (`0.85–1.6x`), projectile impacts forward
  the exact `1.3x` multiplier, and `ShadowArmor.checkIfInLight` uses 2D
  `Core.trueDistance`.

Verified in a hidden three-player RN v1.1g LAN pilot (Protocol 87): all three
instances applied 737 Harmony patch classes with zero critical or optional
failures, completed handshake and late-join heavy bulk, and exited with zero
mod errors or exceptions. See the
[coverage record](COOP_COVERAGE.md#reoccurring-nightmare-v11g) for the
scenarios exercised in Unity.

---

## Execution Contract

1. **Close every gap in wave order, not ad-hoc.** Each gap below lists the exact `rn-src` site, current `DarkwoodMP.Mod` site, multiplayer failure mode, and concrete fix. Mark a gap closed only after its code, unit/guard tests, and `CHANGELOG.md` entry land.
2. **Reverse-check both arrows on every gap:** host-initiating vs client-initiating (while host is elsewhere or down), third peer observing, and late-join/reload convergence.
3. **Never crutch:** preserve vanilla co-op parity, register all mutable statics in `NetworkResetRegistry` (or annotate `// reset-in:` / `// process-scoped`), add Finalizers to state-mutating Harmony patches, and keep Russian localization (`Loc.Ru.cs`) and `NetMessageContractTests` green.
4. **Protocol discipline:** batch wire changes cleanly; bump `PluginInfo.ProtocolVersion` and update `NetMessageContractTests` + `README.md` + `CHANGELOG.md` whenever a wire payload or message ID changes.

---

## Wave 1 — Core Lifecycle, World Gates & World Mutations (6 gaps)

### `CORE-GAP-01` — Player-worn ShadowArmor (`specialAttack`) has no remote proxy or cross-peer light-damage sync
- **RN source:** `rn-src/PlayerSkill.cs:277-287` (`activate()` on `"specialAttack"` attaches `ShadowArmor` to `Player.Instance.gameObject`).
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/ShadowArmorNetHandlers.cs:36-136` and `ShadowArmorNetHandlers.PadResync.cs:30` explicitly skip non-shared armor (`ShadowArmorSyncHelpers.IsSharedArmor`); worn proxy handling is missing.
- **Failure mode:** Any activator gains armor only locally; other peers render them unarmored and compute light damage/aggro without armor. Diverges until break; late-join/reload never reconstructs it.
- **Fix:** Add worn-armor state (active flag + HP) to player state/cosmetic sync keyed by player ID; attach a visual-only `ShadowArmor` proxy on `RemotePlayerProxy`; include wearer armor HP in host light-damage/aggro checks; clear on break/death/disconnect.

### `CORE-GAP-02` — RN `WaitAndDie` expiry branches (`NoiseLure`, `NightWorm`/`NightMushroom`, `fire_flamesV2_campFire`) run uncoordinated per machine
- **RN source:** `rn-src/WaitAndDie.cs:74-86` (`NoiseLure` with `longevity != 3.5f` converts to 80-dmg `barrelexploding` and decrements `noiseLure` inventory), `:171-173` (`expObj_nightMushroom_01`/`NightWorm` 6s `pauseBeforeDying`, destroys `Selectable`, interrupts progress bar), `:208` (`fire_flamesV2_campFire` destroyed instead of pool-despawned).
- **Mod code:** Missing (only `Domains/World/FlareClock.cs:114-127` patches `WaitAndDie`).
- **Failure mode:** Client-expired `NoiseLure` explodes and removes inventory locally only (invisible to host/3rd peer, item count desyncs); night-mushroom/worm `Selectable` removal diverges across clocks; campfire `Destroy` vs despawn desyncs pool accounting.
- **Fix:** Add host-authoritative `WaitAndDie` patch for these three prefabs: clients skip the RN branch and let host execute once, replicating explosion/combat, inventory delta, and destroy/despawn tombstones (carrying the `longevity = 3.5f` latch for idempotency).

### `WORLD-GAP-01` — Radio Tower gasmask & church-spot gate bypassed on `CustomCursorAction` location-enter
- **RN source:** `rn-src/CustomCursorAction.cs:32,40,46` (`sub_radioTower` + `med_undergroundch2entrance_01_enter` checks for `spot_sub_church_ruins_01` and `oxygenTank_full`/`gasmask`).
- **Mod code:** `DarkwoodMP.Mod/Domains/Doors/Patches/CustomCursorActionSyncPatches.cs:46` defers without checking; `Domains/Doors/CursorActionNetHandlers.cs:50,78,94` sends `LocationTransport` without evaluating the RN gate.
- **Failure mode:** Breather-less client enters Radio Tower underground illegally; host elsewhere defeats the `location.objects` spot scan.
- **Fix:** In `HandleActivateCursorAction` before `SendToPlayer(LocationTransport...)`, evaluate the RN gate against the requesting actor's inventory (`PeerItemPresence`/proxy inventory) and `sub_radioTower` objects; on failure, send the localized RN block message to the requester only and abort.

### `WORLD-GAP-02` — Radio Tower gasmask gate mis-attributed on `Examinable.examine()`
- **RN source:** `rn-src/Examinable.cs:27` (same `sub_radioTower` + `med_undergroundch2entrance_01_enter` + `oxygenTank_full`/`gasmask` early-return).
- **Mod code:** `DarkwoodMP.Mod/Domains/Inventory/Patches/ExaminableSyncPatches.cs:188,209` and `ExaminableNetHandlers.cs` re-run `examine()` on host reading `Player.Instance.Inventory` and `Player.Instance.whereAmI` instead of the actor's.
- **Failure mode:** Equipped client is blocked when host lacks breather; unequipped client passes when host has breather.
- **Fix:** Scope the `Examinable.cs:27` check to the requesting actor (`GeFireActorContext` + proxy inventory/location), matching `WORLD-GAP-01`.

### `WORLD-GAP-03` — Padlock `8684` story statics (`spot_sub_church_ruins_01`, `safeFloor_01`, `ShadowArmor`, loot) never fanned out
- **RN source:** `rn-src/Padlock.cs:415` (`combination == "8684" && chapter == 2` spawns `notused/tank`, conditional `centipede`, activates `spot_sub_church_ruins_01`, spawns `objects/safeFloor_01` with `ShadowArmor`, `ammo_clip_mediumCal`/`hat_brother`/`firecraft_weaponParts`, 2x scale, renderers off).
- **Mod code:** `DarkwoodMP.Mod/Domains/World/Patches/NightmarePadlockStoryPatch.cs:19,60,66-92` gates actor eligibility only; does not wrap in `NightmareLocationMutations.Begin/SchedulePublish`.
- **Failure mode:** Live clients and 3rd peer see spawned characters but never receive the church spot, floor safe, `ShadowArmor`, or safe loot.
- **Fix:** Wrap the `8684` block in `NightmareLocationMutations.Begin(net, location, ...)` / `SchedulePublish` (or emit explicit mutation + container snapshots right after `Core.addToSaveable`), matching `NightmarePadlockStartupPatch`.

### `WORLD-GAP-04` — `ChomperBride` metal-door destruction in `med_cottageTrailer_01` bypasses `destroyDoor()`
- **RN source:** `rn-src/Door.cs:588` (`ChomperBride` in `med_cottageTrailer_01` on Nightmare calls bare `UnityEngine.Object.Destroy` on every `Type.metal` door in `location.objects`).
- **Mod code:** Missing (`DoorSyncPatches.cs` and `BarricadeNetHandlers.cs` only intercept `destroyDoor()`).
- **Failure mode:** Host's metal doors vanish while live clients keep phantom metal doors blocking movement, sight, and combat.
- **Fix:** Host-side `Door.getHit` hook for the `ChomperBride` branch sends `BarricadeEvent(Destroyed)` + `WorldObjectRemoved` for each directly destroyed metal door so live peers and late-joiners retire them.

---

## Wave 2 — Night Cues & Overworld Trigger Suppression (4 gaps)

### `NIGHT-GAP-01` — Client never shows RN Dread Night warning at `night - 130`
- **RN source:** `rn-src/Controller.cs` (`diffs/Controller.diff:177-252`, `int3 == 1 && backerOnlyContent && day % 7 == 0` 5-language Dread Night text at `night - 130`, plus `skipTutorial = true` / `fedToday = false`).
- **Mod code:** `DarkwoodMP.Mod/Domains/World/WorldWeatherTimeNetHandlers.cs:368` (`PlayClientNightCues` only plays vanilla `Playermsg_nightComing`).
- **Failure mode:** Host sees the RN Dread Night warning while clients see only generic text or nothing.
- **Fix:** Add the RN `int3 == 1 && backerOnlyContent && day % 7 == 0` 5-language cue and `skipTutorial`/`fedToday` updates to `PlayClientNightCues` on the `night - 130` crossing.

### `NIGHT-GAP-02` — Client never shows RN Weak Oven warning at `night - 20` or sets `fedToday = true`
- **RN source:** `rn-src/Controller.cs` (`diffs/Controller.diff:253-287`, `night - 20` weak-oven predicate shows 5-language warning and sets `fedToday = true`).
- **Mod code:** `DarkwoodMP.Mod/Domains/World/WorldWeatherTimeNetHandlers.cs:378-381,443-448` shows generic `Playermsg_nightMustLightOven` and leaves `fedToday = false`.
- **Failure mode:** Clients see the wrong oven prompt and receive duplicate weak-oven warnings compared to host.
- **Fix:** In `PlayClientNightCues` at `night - 20`, check `NightmareCampaignPolicy.IsWeakOvenNight(...)`; when true, display the 5-language RN weak-oven text and set `p.fedToday = true`.

### `NIGHT-GAP-03` — Client `WhereAmI` border-chunk `Items/Meat_marker` lure spawns unsuppressed
- **RN source:** `rn-src/WhereAmI.cs` (`diffs/WhereAmI.diff:422-487`, `chunkAtPos.isBorderChunk && Random < 0.5` spawns `Items/Meat_marker` with `addToSaveable` and `registerToNode`).
- **Mod code:** `DarkwoodMP.Mod/Domains/World/Patches/NightmareDailySpawnPatch.cs:161-164` omits `"Items/Meat_marker"` from `ReplaceAllSpawnsAfterPath`.
- **Failure mode:** Clients independently spawn phantom saveable `Meat_marker` lures, causing save divergence and ghost map elements.
- **Fix:** Add `"Items/Meat_marker"` to `NightmareDailySpawnPatch.Transpiler` so clients return `null` and host owns the spawn.

### `NIGHT-GAP-04` — Client `WhereAmI` `PlayerVortex` physics trap runs unsuppressed (IL mismatch)
- **RN source:** `rn-src/WhereAmI.cs` (`diffs/WhereAmI.diff:270-286`, `Random < 0.15` creates `new GameObject("PlayerVortex")` + `AddComponent<Vortex>`).
- **Mod code:** `DarkwoodMP.Mod/Domains/World/Patches/NightmareDailySpawnPatch.cs:163` searches for `"PlayerVortex"` followed by `Core.AddPrefab`, which never matches `new GameObject`.
- **Failure mode:** Clients independently spawn local physics vortexes that yank their bodies into positions/hazards the host never simulated.
- **Fix:** Intercept the `new GameObject("PlayerVortex")` / `AddComponent<Vortex>` block (or its `Random < 0.15` gate) directly in `NightmareDailySpawnPatch` and assert the match count so it cannot silently no-op.

---

## Wave 3 — Traders, Dialogue & Shared Inventory/Item Ops (9 gaps)

### `ITEM-GAP-01` — Cripple `wheelsSmall` custom dialogue (`welcome_opening_CUSTOM`) hand-in, 11 rewards, and `+100`/`+50` rep
- **RN source:** `rn-src/DialogueWindow.cs:325,1087,1181,1196,1754,1846`; `rn-src/DialogueButton.cs:22`.
- **Mod code:** Missing in `Domains/Dialogue/DialogMirror.cs`, `DialogHandInArbiter.cs`, and `Domains/Inventory/TradeCommit.cs`.
- **Failure mode:** Client consumes wheel, spawns 11 reward items, and adds `+100` rep locally only; 3rd peer and reload lose rewards; double hand-in duplicates.
- **Fix:** Route `welcome_opening_CUSTOM` through `NpcDialogueLock` + host commit that consumes 1x `wheelsSmall` once, appends the 11 stock rewards via `TradeInventorySync`, grants `+100`/`+50` once via `ReputationSyncUtil`, and mirrors the dialogue board.

### `ITEM-GAP-02` — Lazy trader init race (Cripple & Chapter 2 Doctor categories, `invType`, and variant stock rolls)
- **RN source:** `rn-src/DialogueWindow.cs:325,484,539`; `rn-src/InventoryRandom.cs:117-389`.
- **Mod code:** `DarkwoodMP.Mod/Domains/Inventory/Patches/NightmareTradeOpenPatch.cs:28,66` preflights capacity only, not Cripple categories/`invType`, full RN variant tables, or actor-scoped `Player.Instance` checks in `InventoryRandom.spawnItems()`.
- **Failure mode:** Client-first open races host init, causing stock/capacity divergence and refused sales; host's weapon/upgrades/location bias remote trader rolls.
- **Fix:** Execute the full RN lazy-init block on host under `_initializingStock` using actor context (`PeerItemPresence` + actor location), broadcast `TradeInventorySync` with `HasCapacity` before `FinishOpen`.

### `ITEM-GAP-03` — Mutator 10/13/14 discount, price authority, and stock cap
- **RN source:** `rn-src/InvItemClass.cs:1118` (`getSellValue` wire/tooth/wood/mutator/discount `0.8x`/upgrade `+0.125`), `rn-src/InventoryRandom.cs:186,192,890` (Mutator 10 trim `>30`, Mutator 13 `discount` tag, Mutator 14 explosive discount).
- **Mod code:** `DarkwoodMP.Mod/Domains/Inventory/TradeCommit.cs:163,228,320` grows slots unconditionally, trusts client `repDelta`, and ignores `NightmareExtras`/upgrades in `StockHas`.
- **Failure mode:** Discounted SKUs and upgraded weapons trade at wrong prices across peers; Mutator 10 cap can be exceeded; late snapshots lose discount identity.
- **Fix:** Carry `recipeFor == "discount"`, price modifier, and upgrade count in `TradeEntry`/`NightmareExtras`; host recomputes authoritative price from committed stock, enforces Mutator 10's 30-slot cap, and broadcasts one `ReputationSync`.

### `ITEM-GAP-04` — Shared-container item dismantle (`InvItemClass.use()` / `ItemMenu` / `InvSlot`) unsynced
- **RN source:** `rn-src/InvSlot.cs:12`, `rn-src/ItemMenu.cs:63`, `rn-src/InvItemClass.cs:401-454,825` (5 eligible dismantle types + `RecycleMe` outputs).
- **Mod code:** Missing in `Domains/Inventory/*`.
- **Failure mode:** Client dismantling an item inside a shared container consumes and grants outputs locally, then host snapshot restores the input (infinite dupe).
- **Fix:** Add a host-authoritative dismantle commit validating `slotId + type + count + recipeFor`, consuming the input once, granting RN outputs to the actor, and rolling back cleanly on denial.

### `ITEM-GAP-05` — Toolbox / Acid / 9V Battery drag onto shared-container targets unsynced
- **RN source:** `rn-src/InventoryController.cs:282,288,331` (toolbox full/`0.7x`, acid `recipeFor = "upgradeTool"`, `battery9v` `timeDeactivated = 100` / full flashlight & `electronics` recharge).
- **Mod code:** `DarkwoodMP.Mod/Domains/Inventory/InvItemTransferApply.cs:26` handles transfer metadata only; no shared-slot drag commit.
- **Failure mode:** Dragging onto a shared-cabinet item mutates durability/charge/`recipeFor` locally and gets overwritten by host snapshots.
- **Fix:** Route shared-target drag mutations through the same host commit as `ITEM-GAP-04`, applying durability, `MountedLightCharge`, and `recipeFor` atomically with rollback on deny.

### `ITEM-GAP-06` — `Strong`/`Vigor` skill mutates shared prefab `baseClass.maxAmount`
- **RN source:** `rn-src/InvItemClass.cs:155,640` mutates `baseClass.maxAmount` (`3/4/6/12/20/60`) when `Player.Instance.skills.Strong` is active.
- **Mod code:** Missing isolation in `Domains/Inventory/*`.
- **Failure mode:** Host with `Strong` enlarges shared prefab stack limits globally; clients without `Strong` split/merge differently and overfill transfers.
- **Fix:** Resolve effective stack capacity per actor without mutating shared `baseClass.maxAmount`, enforcing native stack rules on cross-container moves.

### `ITEM-GAP-07` — `Knife_thrown` pickup destroys `shiny_rock_obj_01` locally only
- **RN source:** `rn-src/Inventory.cs:465-474` (`getNextFreeSlotInPlayer` destroys nearby `shiny_rock_obj_01`).
- **Mod code:** Missing in `Domains/Inventory/Patches/*` and `DroppedItemSyncHelpers`.
- **Failure mode:** Thrower removes marker locally while 3rd peer and late-joiners keep ghost markers.
- **Fix:** Emit a host-authoritative removal tombstone (`WorldObjectRemoved`) when a thrown knife claim removes `shiny_rock_obj_01`.

### `ITEM-GAP-08` — Empty `deathDrop` container `Selectable` strip is local-only
- **RN source:** `rn-src/Inventory.cs:415` (`deathDrop && empty` calls `Destroy(Selectable)`).
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/CombatDeathBagNetHandlers.cs:172,278` has no `Selectable`-removed flag/tombstone.
- **Failure mode:** Opener seals bag locally while other peers and late-joiners keep a selectable empty bag.
- **Fix:** Broadcast a sealed/`Selectable`-stripped state in `ContainerStateSync` / death-bag update when a `deathDrop` empties.

### `ITEM-GAP-09` — Tank chase interaction lock (`ItemMenu.cs:10`) not enforced on host commit
- **RN source:** `rn-src/ItemMenu.cs:10` (`charactersAttackingMe` with `Tank` chasing target blocks opening with `"Too dangerous"`).
- **Mod code:** Missing in `Domains/Inventory/Patches/NightmareContainerOpenPatch.cs` and `ExaminableNetHandlers.cs`.
- **Failure mode:** Local refusal still risks emitting requests or diverges from host commit when a Tank switches target mid-interaction.
- **Fix:** Check Tank chase target via `PlayerTargetArbiter` on host commit (`NightmareContainerOpenPatch.Commit`) and ensure local refusal never emits `ActionRequest`.

---

## Wave 4 — First-Open Containers, Workbench & Crafting/Upgrades (4 gaps)

### `ITEM-GAP-10` — Container first-open `ShadowArmor`, Wardrobe distance, gas cloud, and slot growth gaps
- **RN source:** `rn-src/Item.cs:103,242,263,358,873-956` (Ch2 `ShadowArmor` 3.5%, Wardrobe `Locked` + `ChomperRed` 400f ambush + `+slots`, `hole`/`crate` `gas_flamable`, `_Tree_medium` 8000/8001 2-slot + hole).
- **Mod code:** `DarkwoodMP.Mod/Domains/Inventory/Patches/NightmareContainerOpenPatch.cs:67,71` skips host replay when `shadowArmor != null`, uses host position for Wardrobe 400f distance, and does not snapshot spawned gas clouds or capacity growth beyond `MaxCapacity`.
- **Failure mode:** Client-first opens of ShadowArmor containers roll divergent loot; Wardrobe ambush checks wrong player; gas vents and extra slots desync for late-joiners.
- **Fix:** Allow host replay for `shadowArmor` with actor context, use `ActorTransform` for Wardrobe distance, and include gas tombstones and expanded capacity in `ContainerStateSync`.

### `ITEM-GAP-11` — Workbench Day-1 starter duplication, `bench3` light visibility, and `fists.durability` sync
- **RN source:** `rn-src/Workbench.cs:10,120,124-172` (`fists.durability = currentLevel`, `bench3 == 1 && level >= 8` 640 light, Day-1 Hideout-1 starter stock + Mutator 7 / `BeatGungHo` items, `bench1` +6 to 60 slots).
- **Mod code:** `JournalSyncPatches.WorkbenchUpgradePatch` syncs level only; `ClientStateBackup.Collect.cs:313` omits `fists.durability`; starter stock can re-seed per arrival; `bench3` light only runs on opener.
- **Failure mode:** Duplicate Day-1 workbench starter items; passive observers miss `bench3` light; `fists.durability` journal/workbench tier desyncs.
- **Fix:** Host-seed Hideout-1 starter stock once per campaign/day, apply `bench3` light on workbench activation and `ContainerStateSync` apply, and sync `fists.durability` with `WorkbenchLevelSync` + `ClientStateBackup`.

### `ITEM-GAP-12` — Crafting bench perks (`bench0` 50% free upgrade, `bench2` material refunds) unsynced
- **RN source:** `rn-src/CraftingRecipes.cs:178,259` (`bench0 == 1` 50% free `sharper`/`betterMaterials`; `bench2 == 2` refunds `junk`/`wood`/`nail`).
- **Mod code:** `DarkwoodMP.Mod/Domains/Inventory/Patches/WorkbenchCompletionPatches.cs:49-66` and `WorkbenchUndo.cs:158` do not commit host-rolled bonuses or refund items, nor undo them on refusal.
- **Failure mode:** Crafter and host roll different 50% bonuses; refunds bypass pile commit and leak on refusal.
- **Fix:** Roll `bench0` bonus authoritatively on host completion replay, commit `bench2` refunds atomically, and record bonus/refund IDs in `WorkbenchUndo` for exact rollback.

### `ITEM-GAP-13` — Weapon upgrade eligibility & rollback (`Barrel Choke`, rifle `+2` ammo, `timeDeactivated` charge)
- **RN source:** `rn-src/UpgradeItemBtn.cs:11,55-300`; `rn-src/InvItemClass.cs:290,956`; `rn-src/InventoryController.cs:331`.
- **Mod code:** `DarkwoodMP.Mod/Domains/Inventory/Patches/WorkbenchCompletionPatches.cs:89-102` and `WorkbenchUndo.cs:195` check generic `requirementsMet` and only remove the upgrade tag on undo.
- **Failure mode:** Shotgun `Barrel Choke` fails host eligibility; rifle `clip 5->7` `+2` ammo and mounted-light `timeDeactivated` charge are lost or mis-restored on undo.
- **Fix:** Validate RN's explicit `Barrel Choke` / upgrade slot table on host commit, and snapshot/restore `ammo`, `clipSize`, and `timeDeactivated` in `WorkbenchUndo.State`.

---

## Wave 5 — Combat, AI, Projectiles & Visual Parity (15 gaps)

### `COMBAT-GAP-01` — Bullet impact scale (`1.2x`/`1.3x`) missing from `BulletImpactMessage`
- **RN source:** `rn-src/Bullet.cs:31,44` (`bullet_hit_1` 1.2x, `Shotsplat1` 1.3x).
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/Patches/BulletFXSyncPatch.cs:211-222,244-255`; `Networking/Messages/CombatMessages.cs` (`BulletImpactMessage`).
- **Fix:** Add clamped `Scale` (`0.5–2.0`) to `BulletImpactMessage` and apply on receive.

### `COMBAT-GAP-02` — Continuous/death/beartrap bloodsplat scales (`0.85–1.1x`) not forwarded
- **RN source:** `rn-src/CharBase.cs:549-551`, `rn-src/Character.cs:1685-1687,1703-1710`, `rn-src/Player.cs:6359,7617,8871`.
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/Patches/BulletFXSyncPatch.cs:76-150,157-184`.
- **Fix:** Forward `Scale` on blood `BulletImpactMessage` alongside `COMBAT-GAP-01`.

### `COMBAT-GAP-03` — `Cook` `1.25x` effect duration lost for remote actors on host
- **RN source:** `rn-src/CharacterEffects.cs:19-22` (`Player.Instance.skills.Cook` multiplies moth/runner/ninja/thirdEye/`timeFreeze > 15s` by `1.25x`).
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/Patches/NightmareAttackWeaponPatch.cs:36-65,109-118` does not carry `Cook`.
- **Fix:** Add a `Cook` bit to `NightmareAttackFlags` (or read `proxy.RemoteSkills.Contains("cook")`) and apply `1.25x` in `CharacterEffects.activate` when scoped to a remote actor.

### `COMBAT-GAP-04` — `EnemyHealthBar.show(GameObject, bool)` poison green & `Electrician` blue tints unsynced
- **RN source:** `rn-src/EnemyHealthBar.cs:27-30,40-44,76-79,131-136`.
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/NightmarePoisonTint.cs:28-39` only patches `show(Character, bool)` for poison.
- **Fix:** Patch `show(GameObject, bool)` for poison tint and apply `Electrician` blue bar state on both overloads.

### `COMBAT-GAP-05` — Mutator 14 explosion sweater `0.45x` reduction & enemy `0.8x` blast slow
- **RN source:** `rn-src/Explodes.cs:101,131-140` (`damage * (0.7 - 0.25)` with `doubleEdge` sweater; enemy `speedModifier = 0.8` + burn when `damage > 60`).
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/Patches/ExplosionFriendlyFirePatch.cs:95-111,138-139` hardcodes `0.70` for proxies and does not replicate enemy `speedModifier = 0.8`.
- **Fix:** Resolve victim sweater upgrade for `0.45x` scaling and sync enemy blast `speedModifier` with expiry.

### `COMBAT-GAP-06` — Remote `Flame.Start` reads local `Player.Instance.currentItem` (`contactDamage++`, `betterMaterials`)
- **RN source:** `rn-src/Flame.cs:25,33-37` (homemade `contactDamage++`, `betterMaterials` drag `0.75`/mass `0.75`/longevity `+0.6`).
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/Patches/FlameOriginPatches.cs:94-112` and `Domains/Players/PlayerFXNetHandlers.cs:334-341` omit `betterMaterials` and `contactDamage`.
- **Fix:** Carry `betterMaterials` bit and shot context on `FlameOrigin` wire and apply in a `Flame.Start` patch instead of reading local `Player.Instance`.

### `COMBAT-GAP-07` — `Flare` enemy slowdown & `ClipFps` animation freeze desync/compound
- **RN source:** `rn-src/Flare.cs:54,62,76` (`speedModifier = 0.7/0.9`, per-frame `ClipFps *= 0.75`, restore in `2000`/`4000` radius).
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/Patches/NightmareCombatUtilityPatches.cs:177-187` disables `Flare.Update` on clients with no host-to-client animation-rate sync and no `ClipFps` restore on host.
- **Fix:** Host tracks base `ClipFps` per entity (non-compounding `0.75x` while in 360 radius, clean restore on exit/death) and syncs flare slow/anim rate to clients.

### `COMBAT-GAP-08` — Melee shovel `1.28x` reach, Chair/Table `0.7x` durability, Infection `30x` drain, and self-hit guard
- **RN source:** `rn-src/MeleeSensor.cs:68,118,287-290,446`.
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/Patches/ClientCombatPatches.cs:95-231` and `CombatAttackNetHandlers.cs:126-136`.
- **Fix:** Carry `SensorScale` (`1.28x`) bit for `doubleEdge` shovel range validation, apply Chair/Table `0.7x` durability drain, use RN `30 * mod` for Infection, and add `attacker == victimChar` early-out in `HandlePlayerAttack`.

### `COMBAT-GAP-09` — Player footstep & silencer AI alert radii still vanilla on proxy wire
- **RN source:** `rn-src/Player.cs:6414,6433-6437` (walk `90`, run `350`/`450` with `LessHealth1`, volume `1.6`/`1.4`, silenced firearm `0.6x`).
- **Mod code:** `DarkwoodMP.Mod/Domains/World/WorldProxyEffectNetHandlers.cs:34,258` and `Domains/Players/Patches/PlayerSoundSyncPatches.cs:279`.
- **Fix:** Forward `LessHealth1`/walk/run/aiming state on footstep messages and apply RN `90`/`350`/`450` + silenced `0.6x` alert radii on host.

### `COMBAT-GAP-10` — Enemy `maxAmmo == 451` barks drop 5-language localization & hideout/field distinction
- **RN source:** `rn-src/Character.cs:2114-2131`.
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/Patches/NightmareCombatUtilityPatches.cs:348-392` renders English-only paraphrases.
- **Fix:** Send exact RN bark variant ID and render via `Language.CurrentLanguage()` using RN's native 5-language strings on each receiver.

### `COMBAT-GAP-11` — Client `Character.init` rerolls RN loot/health/`dodgeChance`/`Selectable`/`ShadowArmor`
- **RN source:** `rn-src/Character.cs:1597-2070` (`BansheeBaby`, `Kamikaze`, `Chomper`, `Swamper`, `HumanSpider`, `villagerPsycho`, `ChomperRed 50`, `Villager1_Burning 22/26`, `ShadowArmor`, `Selectable` strip).
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/Patches/NightmareCombatUtilityPatches.cs:80-162` guards `Rabbit.Start` and `spawnCharacterAround` only.
- **Fix:** Suppress RN loot/health/`Selectable`/`ShadowArmor` random rolls inside `Character.init` on clients for host-synced characters so host snapshots own the outcome.

### `COMBAT-GAP-12` — `ShadowArmor` `750f` flashlight/aggro gate checks host `Player.Instance` only
- **RN source:** `rn-src/ShadowArmor.cs:94` (`trueDistance < 750` before `damageMe`/`attackPlayer`/`show`).
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/Patches/NightmareCombatUtilityPatches.cs:164-175` delegates to host without proxy-distance check.
- **Fix:** Use nearest living player (`PlayerPositionManager`) for the `750f` gate and `attackPlayer` target on host.

### `COMBAT-GAP-13` — `ShadowCreature` far-swipe (`>500 -> 3` dmg) and dream/day cleanup missing on peer waves
- **RN source:** `rn-src/ShadowCreature.cs:129,134,214-216,229`.
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/Patches/ProxyShadowPatches.cs:183-221`, `ShadowAttackBidirectionalPatch.cs:8-38`, `NightShadowsPatches.cs:65-68`.
- **Fix:** Apply `distanceToPlayer > 500 -> damage = 3` in proxy/host shadow melee paths, and run dream/`isDay && isAfterNight`/daytime `0.25` wave-end cleanup for owned peer shadow waves.

### `COMBAT-GAP-14` — `Sniffer` stop-check uses unadjusted radius (misses Nightmare `+160` and Mutator 12 `*0.5`)
- **RN source:** `rn-src/Sniffer.cs:51,55-65`.
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/Patches/HostDetectionGapPatches.cs:97-104` adjusts start radius, but `StopSniffAndAttack` (`:156-173`) checks bare `__instance.radius`.
- **Fix:** Store the adjusted sniff radius alongside `_sniffTargetPlayerId` at start and reuse it in both stop checks.

### `COMBAT-GAP-15` — `ThrownItem.onCollide()` RN landing effects missing on remote copies
- **RN source:** `rn-src/ThrownItem.cs:46-49,249,261-265,282-315,358,369,384,424` (Molotov Mutator 14 `1.2x` burn radius, water destroy only if `damage < 30`, `bottlePerk` gasoline trio, Swamper gas, `brokenGlass` 0.65, sweater `0.75x`, `initialVelocity == 1200` skip, `BeatBoth` hotbar knife rebound).
- **Mod code:** `DarkwoodMP.Mod/Domains/Combat/Patches/DefenderAttackPatches.cs:566-607` (`ClientLand`) only applies damage, despawn, and collide sound.
- **Fix:** Host commits landing outcomes (puddle/gas spawn, broken glass, sweater reduction, water threshold, `BeatBoth` rebound) and fans them to peers; copies apply presentation/saveable state without rerolling.

---

## Wave 6 — Live Proof, Graduation & Release

1. **Silent 3-player RN v1.1g pilot suite** (Steam host + SecondDarkwood + ThirdDarkwood/MelonLoader):
   - Full campaign sweep: intro movie, prologue, both tutorial scenes, Chapter 1 -> Chapter 2 handoff, all dreams (including bunker dialogue door, Radio Tower dream, level-4/5 choice), epilogue & credits.
   - Mode & Mutator matrix: Normal, Hardcore, Nightmare, Ironman, True Ironman, Supernature, Expanded World, Dense Woods, Gung-ho, Survival Pittances, and Mutators 0–14.
   - Split hideouts, host-away/down, late-join mid-night/mid-dream/mid-fire, reconnect, ManualSaves rollback, and host migration.
2. **Platform & transport gates:**
   - Windows BepInEx + MelonLoader mixed-loader LAN.
   - Two authenticated Steam accounts (lobby, invite, join, rejoin, persona/achievements).
   - Native Linux BepInEx case-sensitive filesystem check (`Resources.assets`, `Characters/NotUsed/Tank`, `doppelganger`).
   - Vanilla co-op regression control + solo RN v1.1g comparison.
3. **Graduate RN from experimental opt-in:** Once Waves 1–5 and live proofs pass, remove the experimental opt-in gate (`InstalledGame.NightmareCoopEnabled` / `ModConfig`), update `COOP_COVERAGE.md`, `HOW_COOP_WORKS.md`, `CONFIG.md`, `README.md`, and `CHANGELOG.md`, and run the full `DarkwoodMP.PathB.Tests` suite + `pack-release.ps1` when authorized.

---

## Complete Closure Ledger — All 115 Changed C# Files

| Status | Count | Files |
| --- | ---: | --- |
| **GAP (38 gaps across 34 files)** | 34 | `Bullet`, `CharBase`, `Character`, `CharacterEffects`, `Controller`, `CraftingRecipes`, `CustomCursorAction`, `DialogueButton`, `DialogueWindow`, `Door`, `EnemyHealthBar`, `Examinable`, `Explodes`, `Flame`, `Flare`, `InvItemClass`, `InvSlot`, `Inventory`, `InventoryController`, `InventoryRandom`, `Item`, `ItemMenu`, `MeleeSensor`, `Padlock`, `Player`, `PlayerSkill`, `ShadowArmor`, `ShadowCreature`, `Sniffer`, `ThrownItem`, `UpgradeItemBtn`, `WaitAndDie`, `WhereAmI`, `Workbench` |
| **COVERED (already synced in `0.9.7-RO`)** | 45 | `ActiveSkillsMenu`, `Banshee`, `Button`, `ChainParent`, `CharacterEffect`, `CharacterSpawnPoint`, `CharacterSpawner`, `Chomper`, `ConstructionIcon`, `ConstructionMenu`, `Core`, `Dog`, `Dreams`, `EventTrigger`, `EventTriggerRequirement`, `ExperienceMachine`, `Feeder`, `Flags`, `GameProfile`, `Generator`, `Journal`, `LevelingMenu`, `Location`, `LocationMarker`, `Locked`, `MainMenu`, `Map`, `MapElement`, `NightScenario`, `ObjectPoolSpawner`, `ObjectPoolSpawnerController`, `OutsideLocations`, `Pig`, `PlayerSkills`, `Rabbit`, `Rain`, `SaveManager`, `SkillsMenu`, `SteamManager`, `Trigger`, `UI`, `Window`, `WorldChunk`, `WorldGenerator`, `WormsSpawner` |
| **LOCAL_SAFE (local UI/tuning/guards)** | 36 | `ActiveSkill`, `AstarPath`, `Biome`, `BodyPartMarker`, `CamMain`, `CharacterSounds`, `Constructible`, `ConstructionRequirement`, `ControlsMenu`, `CraftingRequirement`, `Cursor`, `CutsceneManager`, `DreamTransition`, `GameEvents`, `Globals`, `InputScript`, `InvItem`, `ItemLight`, `ItemPopup`, `ItemUpgrade`, `ItemsDatabase`, `Lightning`, `Liquid`, `Lure`, `NPC`, `ProgressBar`, `Reflection`, `RepairRequirements`, `ScaleToResolution`, `ScrollDelayHandler`, `SkillTiers`, `UIInvItem`, `Underwater`, `UpgradeItemMenu`, `VineSpawner`, `WorldGrid` |

*(Total accounted: 34 GAP + 45 COVERED + 36 LOCAL_SAFE = **115 / 115** changed C# files.)*

---

## Complete Closure Ledger — All 345 Changed Serialized Objects (`resources.assets`)

All 345 changed objects are loaded identically on every peer (enforced by `GameEdition.NightmareResourcesSha256`):

- **Host-authoritative world/loot/scenario assets (`COVERED`, 86 objects):** `GridObjectPreset` (27), `Inventory` (18), `InventoryRandomPreset` (11), `NightScenario` (9), `CustomEvent` (6), `GameEvents` (5), `EventTriggers` (5), plus `Feeder` (1), `NPC` (1), `Rabbit` (1), `InventoryRandom` (1), `Pig` (1).
- **Identical shared gameplay/presentation assets (`SHARED_IDENTICAL_ASSET`, 259 objects):** `InvItem` (114), `CraftingRecipes` (37), `GameObject` (13), `Chomper` (7), `Character` (6), `PlayerSkill` (6), `BoxCollider` (5), `RepairRequirements` (5), `Biome` (4), `CapsuleCollider` (4), `Constructible` (4), `Item` (4), `ItemSounds` (4), `ItemUpgrade` (4), `ThrownItem` (4), `MeleeSensor` (3), `Rigidbody` (3), `WaitAndDie` (3), `tk2dSprite` (3), `ChainParent` (2), `CharacterDialogue` (2), `CharacterSounds` (2), `Dog` (2), `Light2D` (2), `Sniffer` (2), and 1 each of `AIPath`, `AreaEffect`, `Infection`, `ItemsDatabase`, `LocationPreset`, `Material`, `OnTimeOfDay`, `PlayerSkills`, `Seeker`, `SimpleSmoothModifier`, `SkillTiers`, `SkillsMenu`, `SoundArea`, `Workbench`.
- **Result:** **0 `ASSET-GAP`s** — no serialized asset class requires a new network message beyond the 38 C# gaps above.
