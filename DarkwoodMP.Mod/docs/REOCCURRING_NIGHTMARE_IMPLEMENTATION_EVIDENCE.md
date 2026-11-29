# Reoccurring Nightmare implementation and evidence

This is the working ledger for the [native co-op plan](REOCCURRING_NIGHTMARE_NATIVE_SUPPORT_PLAN.md). Every open row retains its native and live verification work. The source reports and archive hashes are listed in the [previous audit](REOCCURRING_NIGHTMARE_0.9.6_PLAN.md#scope-and-evidence).

## Current runtime evidence

The archived three-player pilot left both clients offline after they installed a Chapter 2 transition save with an empty map. A fresh baseline on the archived build eventually rejoined after generating on each client and reloading from a second share. The first candidate instead kept both old slots until the generated host world arrived. LAN participants resumed as p1, p4 and p5. All three had 85 Chapter 2 locations and the same static save SHA-256 148E5E7F25F1C4A9DEE57F30D722A77AE65AF3791A4C9ACE32B832FD77B6EF99. The pilot used the direct chapter command. The normal story exit, interruption variants and full acceptance suite remain open.

Fixture logs are under the local temporary directory `DWMP-RN-A1-candidate-1`. Host log lines 643–649 show admission after generation. Client logs show matched static payloads and resumed IDs at Client2 lines 488 and 539 and Client3 lines 485 and 536. The candidate DLL SHA-256 was 2D7E558917FC3F83015347AA66A060F835F6F680233D2A8A390ED525CE1713E4. Later source edits were not in that build.

## Earlier audit IDs

| ID | Package | Native audit entry | Implementation disposition |
| --- | --- | --- | --- |
| COMBAT-01 | D2 | Client-side RN spawns, random ShadowArmor, loot rolls, and AI hooks leak on clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-02 | D1 | `ClientMeleeSensorPatch` skips RN's flaming-melee ignite, shovel cleave, and pitchfork pin | D1 the remote sensor reports real flame/contact and swing identity. Host pin and shovel follow-up paths are implemented. Native runtime proof remains open. |
| COMBAT-03 | D2 | Banshee RN glare DoT, fire breath, evasive jump, scream stamina drain, and distant scream FX broken for clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-04 | D2 | RN `Character.die()` / `die2()` death spawns, Banshee looting, dream Black Chomper, and Musician kill break in co-op | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-05 | D1 | `ExplosionFriendlyFirePatch` omits RN's 0.7x / 0.45x player blast reduction and `int4 == 14` debuff/durability drain | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-06 | D1 | Homemade Flamethrower lingering campfires, upgrades, and burn-rate check are unsynced & player-blind | D1 the host resolves persistent impact from homemade flame projectiles and sends live fire lifetime. Full projectile and extinction coverage remains open. |
| COMBAT-07 | D2 | `HostSnifferUpdatePatch` skips RN's Nightmare +160 smell radius, `int4 == 12` half-radius, and dead-sound guard | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-08 | D2 | `Flare.Update()` freezes enemy animations on clients via compounding `animator.ClipFps *= 0.75f` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-09 | D2 | Poisoned enemy green health bar (`EnemyHealthBar`) never displays on clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-10 | D2 | `HostEnemyMeleeSendPatch` omits RN's 1.5x Swamper non-jumping melee damage multiplier | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-11 | D1 | `NightmareAttackWeaponPatch` misses 3 `Player.Instance` reads inside `Character.getHit()` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-12 | D2 | `ShadowArmor.checkIfInLight()` flashlight 750f cap & creature aggro are host-only | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-13 | D2 | `PeerShadows` omits RN `ShadowCreature` far-swipe nerf, daytime wave-end roll, and dream termination | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-14 | D2 | Exploding Mushroom Man (`Kamikaze`) death poison spores only poison `Player.Instance` | D2 spore delivery follows the native animation frame with actor scene checks. Native timing proof remains open. |
| COMBAT-15 | D2 | Supernature Killer Rabbit (`Rabbit`) contact bite missing on host proxies and unsuppressed on clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-16 | D2 | Host AI `Player.Instance`-blind RN checks across `Character.cs`, `Dog.cs`, and `Pig.cs` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-17 | D1 | `Character.cutMeInHalf()` corpse `Selectable` / `Inventory` mismatch on clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-18 | D1 | `CharacterEffectType.timeFreeze` (`int4 == 8` combat mutator) fails to freeze shared clock & night spawner in co-op | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-19 | D2 | RN enemy dialogue barks in `Character.doAttack` (`maxAmmo == 451`) are host-only | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-20 | D2 | `LureRemoveHealthPatch` RNG seed check ignores RN's difficulty/enemy-size bite multiplier | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| COMBAT-21 | D2 | Minor RN combat presentation & animation-speed gaps on clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-01 | A2 | `Core.currentProfile.int2` (Supernature Dark Substance / Syringe B) is personal progression, corrupted as shared | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-02 | A2 | Fresh clients joining Day 1+ RN campaigns get wrong starting lives, miss `NightShadows`, and miss `BeatGungHo` pittance gear | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-03 | A2 | Host's own RN campaigns never persist `NightmarePreferences` (`bench0..3` + unlocks), causing cross-slot desync | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-04 | A2 | `DarkwoodMP.ManualSaves` breaks RN campaign preferences (`bench0..3`) and omits RN `GameProfile` mode fields | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-05 | E2 | `BackgroundFrameRate` overrides RN's hardcoded 60 FPS cap on high-refresh-rate monitors when unfocused | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-06 | F | Steam achievements and Steam player names (`PlayerNames`) are completely broken on RN Steam installs | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-07 | F | Graduate RN from "Experimental Playtest" opt-in + restart wall to native 0.9.6 support (plus Linux `Resources.assets` case edge case) | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-08 | A2 | Party-wipe permadeath skips `Core.currentProfile.dead = true` before the 10s death video, and Nightmare Chapter 2 `StartOver` is unguarded | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-09 | A2 | Unhandled RN `PlayerPrefs`: `heartbeat2`, `bottlePerk`, and `shadowDisable` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-10 | E2 | `Core.showHidePauseMenu()` blocks controller players from opening Pause/Multiplayer menu while `InCombat` on Nightmare Ironman | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-11 | E2 | `PooledPrefabTeardownPatch` can NullReferenceException on RN teardown (`PoolManager.Pools == null`) | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-12 | A2 | Nightmare Ironman restricted saving vs co-op save triggers (`SaveSync`, remote death save, `ManualSaves`) | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-13 | E2 | `ActiveSkillsMenuNoSlowMoPatch.OnAlone()` hardcodes vanilla `0.2f` slow-mo instead of RN Nightmare Ironman `0.4f` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-14 | E2 | `PauseMenuSync.ApplyLocal` pauses RN `XNA*` audio and `!dontPause` categories when `Core.pause` is skipped | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-15 | A2 | Mutator #3 (`Core.currentProfile.float4`) lazy skill-shuffle seed can diverge between host and clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-16 | A2 | Survival Pittances (`bool4` + meta unlocks) co-op policy and host-vs-client unlock leakage | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-17 | F | 8 Harmony Transpilers silently no-op (without throwing) on 0 IL matches | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-18 | F | Version bump to `0.9.6` & Release Consistency Checklist | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| CORE-19 | A2 | Cleanup dead RN keys (`GungHo`, `jumbledWorld`) in `NightmareCampaign.PreferenceKeys` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-01 | C2 | `Item.openInventory()` first-search RN loot mutations, slot resizes, gas vents, and enemy ambushes desync on client-first opens | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-02 | C2 | `Item.init()` client-side RNG independently adds Ch2 container `ShadowArmor`, `Locked` Wardrobes, `_Tree_medium_body_03` loot/holes, and `hat_brother` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-03 | C2 | `InvItemClass.recipeFor` (`"upgradeTool"`, `"discount"`, `"RecycleMe"`) and `MountedLightCharge` are dropped on wire & client backup paths | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-04 | C2 | Dynamic inventory slot growth (`slots.Count` mismatches) silently drops items on sync and denies valid placements | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-05 | C1 | Cripple & Chapter 2 Doctor lazy trader initialization in `DialogueWindow.open()` / `openTrade()` breaks client trading | C1 host preflights actual stock capacity and rejects a stale sale before mutating stock. Native price reconciliation remains open. |
| ITEMS-06 | C1 | Cripple `"wheelsSmall"` custom dialogue (`welcome_opening_CUSTOM`) fails on host replay, never syncs 11 reward shop items, and double-grants `+100` rep | C1 deferred the RN key consequences until the host receipt and used the actor’s bag. Disconnect and receipt replay proof remain open. |
| ITEMS-07 | A2 | `Core.currentProfile.int2` (Dark Substance / Syringe B oven EXP) is overwritten by host sync and never saved per player | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-08 | B3 | Radio Tower basement gas gate in `Examinable.examine()` can be bypassed by unequipped clients AND blocks equipped clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-09 | C1 | Dismantling/breaking down items directly inside a shared container (`InvItemClass.use()`) is not synced (infinite item dupe) | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-10 | C2 | `Workbench.refreshWorkbenchUpgrade()` Day 1 Hideout 1 starter kit duplicates into shared workbench storage; `bench3 == 1` light radius only applies on open | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-11 | C2 | `Examinable.examine()` on `Generator` grants random loot and destroys `Examinable` without syncing destruction (per-player item dupe) | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-12 | C2 | Breakable `Chair*`/`Table*` drops (`table_leg`), destruction visuals, and smashed `Locked` Wardrobes desync | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-13 | B3 | Military Navigation Device (`electronics.use()`) spawns ghost Meat Lures on remote peers instead of Nav Markers | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-14 | C2 | `Item.Update()` environmental gas clouds (`"items/gas_flamable"`) and trapped `Locked` Wardrobe (`ChomperRed`) desync & are player-blind | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-15 | C1 | `InventoryRandom.spawnItems()` trader stock rolls are player-blind (`Player.Instance.whereAmI.location`, `healthUpgrades`, `staminaUpgrades`, weapon checks) | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-16 | C1 | `DialogueWindow.acceptTrade()` RN post-trade hooks (`map_bio3` Piotrek lock, key-to-journal conversion) break on client trades | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-17 | C2 | `WorkbenchCompletionPatch` silently cancels RN shotgun `Barrel Choke` upgrades; `WorkbenchUndo` misses rifle `+2` ammo rollback | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-18 | C2 | Loot Share (`CoopBalance` / `ItemDoublePickupPatch`) duplicates RN's Sap Staff melee weapon and fails to double `expobj_mushrooms_area_01` harvests | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-19 | C2 | Vigor (`Player.Instance.skills.Strong`) mutates shared prefab `baseClass.maxAmount` locally per peer | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-20 | C2 | `"Tank"` chase interaction lock (`ItemMenu.initialize()`, `Examinable.examine()`) never triggers on clients and `Examinable` early-return still sends `ActionRequest` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-21 | E2 | Mushroom-eating random `CharacterEffectType.timeFreeze` (`InvItemClass.use()`) vs shared co-op clock | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-22 | C2 | Client melee hit FX on Metal Cabinet (`Wardrobe` `health > 999`) and `larva_egg_big` light/heartbeat sync | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-23 | C2 | `Inventory.getNextFreeSlotInPlayer()` `Knife_thrown` pickup destroys nearby `shiny_rock_obj_01` locally only | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| ITEMS-24 | C2 | `Inventory.hide()` strips `Selectable` from emptied `deathDrop` containers locally | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-01 | E1 | `WhereAmI.checkWhereAmI` spawns unsynced Shadows, Doppelgangers, Deadly Red Glares, Vortexes, and Haunted Doors on clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-02 | E1 | `Controller.updateAmbientLight` runs the Hunter's Cottage (`sub_hunter_cottage_01_done`) scripted ambush & world mutations on every peer | E1 host runs Hunter's Cottage ambient mutations for remote visitors and replicates fixture/spawn changes via `NightmareLocationMutation`. Runtime proof remains open. |
| NIGHT-03 | B3 | `WhereAmI.checkWhereAmI` Nightmare border-chunk `Items/Meat_marker` runs on clients and broadcasts visible/selectable lures via `EntitySpawn` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-04 | E1 | `Flags.setFlag("mutatedPig_killed", true)` spawns duplicate local villagers on clients and fails when a client kills the Sow while host is away | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-05 | E1 | RN `NightScenario` & `WormsSpawner` prefabs/FX/audio/overlays fail to sync (case-sensitive prefix filter, missing post-setup, host-only UI/audio) | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-06 | E1 | `CharacterSpawner.waitToSpawnChar()` runs unsuppressed on clients and spawns local `Villager1_Burning` after Talking Tree is burnt | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-07 | E1 | `NightmareNightEventAnchorPatch` breaks on split hideouts, drops delayed callbacks (`waitFramesAndRun` / `spawnKamikaze`), and ignores peer `InCombat`/`timeFreeze` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-08 | E2 | `Core.currentProfile.day` is never updated on clients during live day rollovers, breaking all client-side day-gated RN checks | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-09 | E2 | Supernature Dread Days (`CharacterEffectType.hunger`, `day % 7 == 0 && day > 3`) are completely broken for clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-10 | E1 | `ClientDisableWormSpawnPatch` / `HardNightPartySpawn.WormLoop` completely erases RN Weak Oven Nights & Daily Modifier 3 floor gore | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-11 | E1 | `NightmareDailySpawnPatch` has swapped `attackPlayer`/`canSpawnInside` parameters and never rolls daytime Torch Villager, Night Mushroom, or Supernature Earthquake for remote peers | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-12 | E2 | Navigator skill (`CharacterEffectType.timeFreeze`) fails to freeze the shared clock and fails to delay night spawns/events for clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-13 | E2 | `ApplyClientPersonalNewDay` heals fallen clients to 100% HP on Hardcore/Nightmare/Mutator-9 instead of 50%/25% | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-14 | E2 | `PlayClientNightCues` misses RN Dread Night warning, Weak Oven warning, `fedToday` reset, and Nightmare `endOfNight_pre` (+13 min, 0.75 vol) | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-15 | E2 | Morning rewards miss Vigilant skill on death, Wolfman Day 1 rep when host is away/dead, and Mutator 1 (`int4 == 1`) Wolfman revive NPCState sync | E2 fallen Vigilant reputation and signed Pittance settle independently once per campaign day, and living peers receive Wolfman morning standing. Runtime proof remains open. |
| NIGHT-16 | E1 | `NightmareDarkDayAuthorityPatch` never rolls Dark Day encounters for remote clients when the host is in the open world | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-17 | E2 | Supernature Wind Storms (`Rain.diff`) desync on clients: 20s delayed start, disappear after exiting pads, and can orphan at dawn | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-18 | B3 | Nightmare +30 min (`CurrentTime += 51`) on outside-location exit and Mutator 9 (`int4 == 9`) death is host-only/asymmetric | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-19 | E1 | Burning Talking Tree midnight Nightmare ambush (`Controller.cs:1195-1206`) only spawns around `Player.Instance` | E1 immediate Tanks and the delayed backer Swamper callback both route to an eligible overworld peer when the host is unavailable and cancel on day/chapter/session change. Runtime proof remains open. |
| NIGHT-20 | A2 | Daily Modifier 3 (`int4 == 3`) shuffled skill tree seed (`Core.currentProfile.float4`) diverges between host and clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-21 | E1 | `WormsSpawner.spawn()` only checks host's `whereAmI.bigLocation` / `Player.Instance` distance (split-hideout & host-away miss) | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-22 | D2 | `HostSnifferUpdatePatch` erases RN Nightmare Mutated Dog `+160f` smell range and Daily Modifier 12 (`int4 == 12`) `-50%` dog smell reduction | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-23 | E1 | Machine-global `PlayerPrefs("heartbeat2")` and `PlayerPrefs("shadowDisable")` leak across saves and aren't synced/persisted per campaign | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-24 | E2 | Client `Controller.timeChangeInterval` is never updated at dusk/dawn, skewing client flashlight/lantern/torch durability drain | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-25 | E1 | `NightScenario.startMe()` despawns Wolfman at nightfall based only on host sight (`Player.Instance.isInSight`) | E1 split region encounter hooks retain one authored scenario decision and scoped runtime rolls. Authored Wolfman visibility remains open. |
| NIGHT-26 | E2 | Night Black Chomper chase music (`"Trumpet"`) never plays on clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-27 | E2 | Minor `EventTrigger` night area warmup RNG, `Lightning` distance RNG, `ActiveSkillsMenuNoSlowMoPatch.OnAlone()` Ironman timescale, and controller dawn inventory close | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| NIGHT-28 | E1 | Hideout daytime infiltration (`Location.cs:4691-4900`, Nightmare + Mutator 8) is player-blind and needs verification for client suppression | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-01 | E2 | Navigator (`timeFreeze`) & Mutator 8 `timeFreeze` fail to freeze shared clock/spawns on host and clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-02 | A2 | `ClientStateBackup` & `NightmareCampaign` overwrite/lose personal Syringe B progress (`int2`), `skills/notused/*` skills, Potent Cook `maxUses`, and one-shot `recipeFor` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-03 | B2 | `Player.special_drainAllTableLegDurability()` spawns `ChomperRed` / `ChomperBlack` waves on every client and around the wrong player | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-04 | E1 | `DreamForestSpiritSpawnPatch` skips RN's Dark Day Forest Spirit 45s expiry & flee sequence | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-05 | D1 | `ThrownItem.onCollide()` RN world spawns, `bottlePerk` PlayerPref, & `BeatBoth` knife hotbar bounce-back | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-06 | D1 | `ThrowableSyncPatch` & `SpawnThrownItem` clamp RN throw distance/velocity to vanilla `370f`/`2.5x` and drop thrown-knife upgrades, damage, 1.6x scale, and glow flag | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-07 | D2 | `Feeder.onClick()` 1% `Swamper1` (+ `humanFinger_01`) ambush spawns unsynced on clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-08 | D2 | Moth EMP short-circuit & RN `shadowLightsTurnOff` permanently `turnOff()` lamps on peers instead of temporary `empDisable(duration)` with sparks | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-09 | D2 | Third Eye `modifyLightDot(451f)` projects a real shadow-warding white lantern on remote proxies; Hardened Torch 1.6x radius not synced | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-10 | D1 | `ClientMeleeSensorPatch` skips RN torch melee ignite and shovel multi-target cleave for clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-11 | D1 | `NightmareAttackWeaponPatch` does not rewrite `Player.Instance.transform.position` for True Ironman shovel knockback | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-12 | B3 | `SkillsMenu.confirmSkills` Level-4 50% dream roll (`hadDreamAtLvl5`) bypasses `DreamSession.LvlFlagForLevel(4)` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-13 | D2 | Footstep & silenced-gunshot AI alert ranges ignore RN values (walking 90f, Flat Foot 450f, silenced firearms `0.6x`) | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-14 | D1 | `ClientDamageRedirectPatch` drops shotgun `canCutInHalf` (75% RN roll in `Player.spawnBullet`) | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-15 | C2 | `DeathBagDropSyncPatch` omits RN `MountedLightCharge` (`timeDeactivated`) and non-recipe `recipeFor`; `DroppedItemSyncHelpers` omits non-recipe `recipeFor` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-16 | B3 | Mutator 9 (`int4 == 9`) day-death `+51` minute time penalty is dropped for clients and unilateral for host | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-17 | B3 | `CustomCursorAction.activate()` host fallback & `sub_radioTower` (`med_undergroundch2entrance_01_enter`) gasmask/blocker check | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-18 | A2 | Mutator 3 (`int4 == 3`) shuffled skill tree seed (`Core.currentProfile.float4`) diverges / scrambles across rejoins | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-19 | D2 | Player-worn Shadow Armor (`specialAttack` active skill) has no remote proxy visuals or cross-peer light-damage sync | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-20 | B1 | Metal door sprint-slam (`onCollideWithDoor`) & non-player barricade dismantling (`bench2 == 0 && workbenchLevel > 5`) | B1 main, barrier and reinforcement state share one host fixture baseline. Full construction lifecycle remains open. |
| PLAYER-21 | B1 | Partial door reinforcement progress (`doorScript.baseHealth` 101..105) not synced on walk-cancel hammering | B1 host restore path applies full health and equipment state. Dismantle and refund parity remain open. |
| PLAYER-22 | C2 | `WorkbenchUndo.TryUndo` does not revert firearm `timeDeactivated` (mounted flashlight charge) on host refusal | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-23 | E2 | `ActiveSkillsMenuNoSlowMoPatch.OnAlone()` restores `0.2f` instead of RN's `0.4f` on Nightmare + `backerOnlyContent` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-24 | D2 | Bloodsplat scale multipliers (`Shotsplat_acid` 1.1x, `Shotsplat_stay` 1.5x, dying blood 0.85–1.1x) not carried in `BulletImpactMessage` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| PLAYER-25 | B3 | `Player.endDreaming()` Chapter 2 night `transportToHome()` & `Player.die()` / `onEndSleep()` interactions | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-01 | B2 | `Location.initializeLocation()` 3,500-line RN first-enter mutations run independently on host and clients, causing massive world/enemy/loot/trap desync and duplicate prefab broadcasts | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-02 | B2 | `Location.enter()` RN live spawns & world mutations run on BOTH host and client and are player-blind (hideout infiltration, Tree Village ambush, Bunker ambush, Swamp flood, empty-location spawns) | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-03 | B1 | `Padlock.unlock()` (`combination == "8684"` Ch2 underground) & `Location.SpawnInWell()` run host-only spawns on clients or skip host entirely | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-04 | B1 | `Door.init()`, `Window.init()`, and `Padlock.Start()` roll un-synced RNG on non-save runtime pads (OutsideLocations & Dreams), mutating doors/windows/traps/locks differently per peer | B1 host fixture baselines and pending damage ordering implemented. Padlock startup and non-door replacement cases remain open. |
| WORLD-05 | B3 | `Dreams.startDreaming()` (Ironman `dream_home_done`), `Dreams.endDreaming()` (post-dream 5-villager ambush), `NamedNpcScalePatch` parent leak, and `DreamGetPresetPatch` backer-dream crash | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-06 | B3 | `Items/Meat_marker` (Military Navigation Device `"Nav Marker"` & Hardcore/Nightmare border automapping) broadcasts as raw meat via `CoreAddPrefabPhysicsSyncPatch` AND Border Marker renaming breaks `MultiplayerMapManager` sync | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-07 | B2 | `WorldChunk.spawnChars()` spawns `NotUsed/Tank` and `NotUsed/doppelganger` via `Object` overload without `PrefabPathComponent`, producing invisible unkillable enemies on clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-08 | B1 | `Door.getHit()` & `Window.getHit()` treat client melee hits as ENEMIES (`flag == false`), breaking Nightmare damage, `bench2==1` perk, 30% lock-busting, `Door.unlock()` Padlock sync, and `ChomperBride` trailer event | B1 host door snapshots now carry pristine and modified health, type, barrier and lock state. Runtime cases remain open. |
| WORLD-09 | B3 | `OutsideLocations.returningOnTeleportedPlayer()` (+51 min on Nightmare) and `Location.leave()` (`outside_doctor_house_01_done` -> clock 800/880) desync/ignore client exits | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-10 | B3 | `Location.wolfmanStealEvent()` destroys nearby `DroppedItem` ground bags on host without syncing removal to clients | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-11 | B2 | `ChainParent.Update()` RN detach mechanics (window vault, dodging RNG, outside-location load) & 15s timer fail on remote-tethered chains | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-12 | B1 | `Locked.unlock()` on RN's Metal Cabinet (`Wardrobe` with `health > 999`) destroys `Locked` component, breaking late-join `SyncExistingLockedsTo` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-13 | B2 | `WorldGenerator.onFinished()` Ch2 bunker `Swamper1` spawns (`temporarySpawned = true`) & `border_black_sprite_01` timing | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-14 | D2 | `Generator.turnOn()` toggles `Player.Instance.skills.Electrician` (`0.8f`) while `GeneratorSkillPatch` hardcodes vanilla `0.5f` | D2 `GeneratorSkillPatch` uses RN's `0.8f` modifier scoped to living players at that generator's hideout. Runtime proof remains open. |
| WORLD-15 | B3 | `WorldGenerator.onCreatedAllChunks()` writes `heartbeat2` and `shadowDisable` to machine-global `PlayerPrefs` (not tracked in `NightmareCampaign`) | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-16 | B1 | `ConstructionMenu.open()` allows dismantling non-player window barricades on `bench2 == 0` (verify host acceptance) and appends duplicate `"reinforced"` options on repeated opens | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-17 | B2 | `Location.activateCharacters()` & `Location.activateOverTime()` 1400f `Player.Instance` cull-keep check is host-only player-blind | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-18 | B2 | `WorldGrid.occupyGNodes()` RN `blocksCharacters = false` RNG uses `Player.Instance` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |
| WORLD-19 | B3 | Epilogue unlock toasts skipped on clients entering via `DreamSyncManager.ApplyEpilogueModeIfNeeded()` & `MapPinView` icon overlap with RN `"Nav Marker"` | Open. The preceding audit is the native trace and acceptance checklist for this ID. |

## Shipped code comparison

The exact decompiled diff contains 115 C# files and the decompiler project. All C# rows still require an implementation path and an evidence disposition.

| Source | Disposition |
| --- | --- |
| `ActiveSkill.cs` | Open. |
| `ActiveSkillsMenu.cs` | Open. |
| `Assembly-CSharp.csproj` | Decompile metadata. Runtime coverage comes from the C# and serialized assets. |
| `AstarPath.cs` | Open. |
| `Banshee.cs` | Open. |
| `Biome.cs` | Open. |
| `BodyPartMarker.cs` | Open. |
| `Bullet.cs` | Open. |
| `Button.cs` | Open. |
| `CamMain.cs` | Open. |
| `ChainParent.cs` | Open. |
| `CharBase.cs` | Open. |
| `Character.cs` | Open. |
| `CharacterEffect.cs` | Open. |
| `CharacterEffects.cs` | Open. |
| `CharacterSounds.cs` | Open. |
| `CharacterSpawnPoint.cs` | Open. |
| `CharacterSpawner.cs` | Open. |
| `Chomper.cs` | Open. |
| `Constructible.cs` | Open. |
| `ConstructionIcon.cs` | Open. |
| `ConstructionMenu.cs` | Open. |
| `ConstructionRequirement.cs` | Open. |
| `Controller.cs` | Open. |
| `ControlsMenu.cs` | Open. |
| `Core.cs` | Open. |
| `CraftingRecipes.cs` | Open. |
| `CraftingRequirement.cs` | Open. |
| `Cursor.cs` | Open. |
| `CustomCursorAction.cs` | Open. |
| `CutsceneManager.cs` | Open. |
| `DialogueButton.cs` | Open. |
| `DialogueWindow.cs` | Open. |
| `Dog.cs` | Open. |
| `Door.cs` | Open. |
| `DreamTransition.cs` | Open. |
| `Dreams.cs` | Open. |
| `EnemyHealthBar.cs` | Open. |
| `EventTrigger.cs` | Open. |
| `EventTriggerRequirement.cs` | Open. |
| `Examinable.cs` | Open. |
| `ExperienceMachine.cs` | Open. |
| `Explodes.cs` | Open. |
| `Feeder.cs` | Open. |
| `Flags.cs` | Open. |
| `Flame.cs` | Open. |
| `Flare.cs` | Open. |
| `GameEvents.cs` | Open. |
| `GameProfile.cs` | Open. |
| `Generator.cs` | Open. |
| `Globals.cs` | Open. |
| `InputScript.cs` | Open. |
| `InvItem.cs` | Open. |
| `InvItemClass.cs` | Open. |
| `InvSlot.cs` | Open. |
| `Inventory.cs` | Open. |
| `InventoryController.cs` | Open. |
| `InventoryRandom.cs` | Open. |
| `Item.cs` | Open. |
| `ItemLight.cs` | Open. |
| `ItemMenu.cs` | Open. |
| `ItemPopup.cs` | Open. |
| `ItemUpgrade.cs` | Open. |
| `ItemsDatabase.cs` | Open. |
| `Journal.cs` | Open. |
| `LevelingMenu.cs` | Open. |
| `Lightning.cs` | Open. |
| `Liquid.cs` | Open. |
| `Location.cs` | Open. |
| `LocationMarker.cs` | Open. |
| `Locked.cs` | Open. |
| `Lure.cs` | Open. |
| `MainMenu.cs` | Open. |
| `Map.cs` | Open. |
| `MapElement.cs` | Open. |
| `MeleeSensor.cs` | Open. |
| `NPC.cs` | Open. |
| `NightScenario.cs` | Open. |
| `ObjectPoolSpawner.cs` | Open. |
| `ObjectPoolSpawnerController.cs` | Open. |
| `OutsideLocations.cs` | Open. |
| `Padlock.cs` | Open. |
| `Pig.cs` | Open. |
| `Player.cs` | Open. |
| `PlayerSkill.cs` | Open. |
| `PlayerSkills.cs` | Open. |
| `ProgressBar.cs` | Open. |
| `Rabbit.cs` | Open. |
| `Rain.cs` | Open. |
| `Reflection.cs` | Open. |
| `RepairRequirements.cs` | Open. |
| `SaveManager.cs` | Open. |
| `ScaleToResolution.cs` | Open. |
| `ScrollDelayHandler.cs` | Open. |
| `ShadowArmor.cs` | Open. |
| `ShadowCreature.cs` | Open. |
| `SkillTiers.cs` | Open. |
| `SkillsMenu.cs` | Open. |
| `Sniffer.cs` | Open. |
| `SteamManager.cs` | Open. |
| `ThrownItem.cs` | Open. |
| `Trigger.cs` | Open. |
| `UI.cs` | Open. |
| `UIInvItem.cs` | Open. |
| `Underwater.cs` | Open. |
| `UpgradeItemBtn.cs` | Open. |
| `UpgradeItemMenu.cs` | Open. |
| `VineSpawner.cs` | Open. |
| `WaitAndDie.cs` | Open. |
| `WhereAmI.cs` | Open. |
| `Window.cs` | Open. |
| `Workbench.cs` | Open. |
| `WorldChunk.cs` | Open. |
| `WorldGenerator.cs` | Open. |
| `WorldGrid.cs` | Open. |
| `WormsSpawner.cs` | Open. |

## Shipped serialized objects

The paths below identify all 345 changed objects in the matching `resources.assets`. Fields and object labels are in the audit scratch file `assets-detail.txt`. Raw comparisons require schema decoding. Every group remains open for consumer mapping and runtime evidence.

| Serialized class | Path IDs | Raw comparisons |
| --- | --- | --- |
| AIPath | 102763 | 102763 |
| AreaEffect | 134898 | 134898 |
| Biome | 98239, 98557, 99039, 99657 | 98239, 98557, 99039, 99657 |
| BoxCollider | 87268, 87345, 89153, 89560, 90384 | 87268, 87345, 89153, 89560, 90384 |
| CapsuleCollider | 90955, 93600, 94192, 94397 | 90955, 93600, 94192, 94397 |
| ChainParent | 123924, 132867 | 123924, 132867 |
| Character | 104215, 104899, 104956, 104967, 104995, 105248 | 104215, 104899, 104956, 104967, 104995, 105248 |
| CharacterDialogue | 98828, 100343 | 98828, 100343 |
| CharacterSounds | 116998, 127109 | 116998, 127109 |
| Chomper | 104883, 104904, 104955, 106475, 121391, 126220, 129996 | 104883, 104904, 104955, 106475, 121391, 126220, 129996 |
| Constructible | 120470, 120938, 120987, 136634 | 120470, 120938, 120987, 136634 |
| CraftingRecipes | 100645, 100740, 100766, 100816, 100833, 100842, 100961, 100973, 101098, 101106, 101122, 101172, 101238, 101612, 101883, 101884, 101894, 102312, 102468, 102642, 102671, 122512, 122541, 123727, 124226, 124494, 126066, 126067, 126577, 128166, 129004, 129005, 129134, 129149, 130304, 130717, 138646 | 100645, 100740, 100766, 100816, 100833, 100842, 100961, 100973, 101098, 101106, 101122, 101172, 101238, 101612, 101883, 101884, 101894, 102312, 102468, 102642, 102671, 122512, 122541, 123727, 124226, 124494, 126066, 126067, 126577, 128166, 129004, 129005, 129134, 129149, 130304, 130717, 138646 |
| CustomEvent | 98681, 98705, 100341, 100562, 104767, 124766 | 98681, 98705, 100341, 100562, 104767, 124766 |
| Dog | 104502, 104512 | 104502, 104512 |
| EventTriggers | 122445, 124379, 131635, 132035, 139873 | 122445, 124379, 131635, 132035, 139873 |
| Feeder | 97786 | 97786 |
| GameEvents | 99865, 100827, 115200, 124176, 130640 | 99865, 100827, 115200, 124176, 130640 |
| GameObject | 5093, 7487, 7658, 7979, 8004, 8025, 8231, 8287, 8418, 19834, 25758, 28564, 29356 | None listed |
| GridObjectPreset | 97578, 97596, 97904, 98092, 98170, 98211, 98291, 98317, 98399, 98402, 98468, 98491, 98588, 98833, 98962, 99008, 99451, 99645, 99672, 100044, 100070, 100189, 100276, 100480, 100491, 100497, 100564 | 97578, 97596, 97904, 98092, 98170, 98211, 98291, 98317, 98399, 98402, 98468, 98491, 98588, 98833, 98962, 99008, 99451, 99645, 99672, 100044, 100070, 100189, 100276, 100480, 100491, 100497, 100564 |
| Infection | 102490 | 102490 |
| InvItem | 97569, 97628, 97669, 97691, 97693, 97701, 97713, 97714, 97716, 97725, 97732, 97733, 97757, 97805, 97826, 97833, 97845, 97908, 97933, 97945, 97968, 98013, 98025, 98031, 98040, 98062, 98066, 98113, 98116, 98141, 98151, 98185, 98188, 98259, 98263, 98264, 98295, 98332, 98338, 98340, 98379, 98389, 98484, 98486, 98551, 98596, 98610, 98611, 98720, 98726, 98734, 98736, 98737, 98752, 98813, 98853, 99006, 99061, 99073, 99142, 99152, 99189, 99190, 99253, 99283, 99297, 99306, 99310, 99339, 99396, 99400, 99472, 99510, 99546, 99569, 99579, 99606, 99611, 99616, 99638, 99644, 99660, 99664, 99700, 99725, 99757, 99800, 99855, 99859, 99877, 99882, 99884, 99906, 100075, 100076, 100116, 100141, 100179, 100187, 100190, 100195, 100203, 100237, 100242, 100354, 100363, 100373, 100383, 100391, 100397, 100424, 100463, 100495, 100503 | 97569, 97628, 97669, 97691, 97693, 97701, 97713, 97714, 97716, 97725, 97732, 97733, 97757, 97805, 97826, 97833, 97845, 97908, 97933, 97945, 97968, 98013, 98025, 98031, 98040, 98062, 98066, 98113, 98116, 98141, 98151, 98185, 98188, 98259, 98263, 98264, 98295, 98332, 98338, 98340, 98379, 98389, 98484, 98486, 98551, 98596, 98610, 98611, 98720, 98726, 98734, 98736, 98737, 98752, 98813, 98853, 99006, 99061, 99073, 99142, 99152, 99189, 99190, 99253, 99283, 99297, 99306, 99310, 99339, 99396, 99400, 99472, 99510, 99546, 99569, 99579, 99606, 99611, 99616, 99638, 99644, 99660, 99664, 99700, 99725, 99757, 99800, 99855, 99859, 99877, 99882, 99884, 99906, 100075, 100076, 100116, 100141, 100179, 100187, 100190, 100195, 100203, 100237, 100242, 100354, 100363, 100373, 100383, 100391, 100397, 100424, 100463, 100495, 100503 |
| Inventory | 99332, 104921, 105127, 105137, 119890, 125212, 127977, 128409, 128816, 129037, 129409, 131065, 131071, 131073, 132669, 134303, 134354, 139769 | 99332, 104921, 105127, 105137, 119890, 125212, 127977, 128409, 128816, 129037, 129409, 131065, 131071, 131073, 132669, 134303, 134354, 139769 |
| InventoryRandom | 103584 | 103584 |
| InventoryRandomPreset | 100633, 100639, 100689, 100950, 100991, 101044, 101150, 101223, 101282, 101597, 101702 | 100633, 100639, 100689, 100950, 100991, 101044, 101150, 101223, 101282, 101597, 101702 |
| Item | 101321, 102549, 103474, 134614 | 101321, 102549, 103474, 134614 |
| ItemSounds | 122130, 133540, 135900, 138885 | 122130, 133540, 135900, 138885 |
| ItemUpgrade | 120020, 120021, 120022, 120026 | 120020, 120021, 120022, 120026 |
| ItemsDatabase | 99835 | 99835 |
| Light2D | 98342, 100643 | 98342, 100643 |
| LocationPreset | 99282 | 99282 |
| Material | 789 | 789 |
| MeleeSensor | 98333, 98808, 100140 | 98333, 98808, 100140 |
| NPC | 103005 | 103005 |
| NightScenario | 97603, 97664, 97767, 98032, 98112, 99101, 99401, 99594, 100496 | 97603, 97664, 97767, 98032, 98112, 99101, 99401, 99594, 100496 |
| OnTimeOfDay | 102167 | 102167 |
| Pig | 104438 | 104438 |
| PlayerSkill | 97840, 97911, 98034, 99376, 99876, 100540 | 97840, 97911, 98034, 99376, 99876, 100540 |
| PlayerSkills | 105544 | 105544 |
| Rabbit | 103131 | 103131 |
| RepairRequirements | 119334, 122711, 126397, 128122, 128123 | 119334, 122711, 126397, 128122, 128123 |
| Rigidbody | 84911, 85147, 85176 | 84911, 85147, 85176 |
| Seeker | 130775 | 130775 |
| SimpleSmoothModifier | 120121 | 120121 |
| SkillTiers | 99630 | 99630 |
| SkillsMenu | 105575 | 105575 |
| Sniffer | 131144, 135585 | 131144, 135585 |
| SoundArea | 138248 | 138248 |
| ThrownItem | 101922, 102302, 102537, 103178 | 101922, 102302, 102537, 103178 |
| WaitAndDie | 98687, 119691, 125197 | 98687, 119691, 125197 |
| Workbench | 128063 | 128063 |
| tk2dSprite | 101557, 129707, 136151 | 101557, 129707, 136151 |
