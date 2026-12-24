using DWMPHorde;
using Xunit;

namespace DarkwoodMP.PathB.Tests;

/// <summary>
/// Unit tests drive shipped pure policy helpers (no Unity).
/// Other tests pin message contracts and handler wiring.
/// </summary>
public class CoopPolicyTests
{
    [Fact]
    public void PausePolicy_WorldPausesOnlyWhenEveryPlayerIsInTheMenu()
    {
        Assert.True(CoopPausePolicy.WorldPaused(hostInMenu: true, peers: 0, peersInMenu: 0));
        Assert.True(CoopPausePolicy.WorldPaused(hostInMenu: true, peers: 2, peersInMenu: 2));
        Assert.False(CoopPausePolicy.WorldPaused(hostInMenu: true, peers: 2, peersInMenu: 1));
        Assert.False(CoopPausePolicy.WorldPaused(hostInMenu: false, peers: 2, peersInMenu: 2));
        Assert.False(CoopPausePolicy.WorldPaused(hostInMenu: false, peers: 0, peersInMenu: 0));
    }

    [Theory]
    [InlineData(true, false, true, false, false, true)]
    [InlineData(false, false, true, false, false, false)]
    [InlineData(true, true, true, false, false, false)]
    [InlineData(true, false, false, false, false, false)]
    [InlineData(true, false, true, true, false, false)]
    [InlineData(true, false, true, false, true, false)]
    public void ClientBackupSavePolicy_RefusesUnownedBodyOrThrowawayLocalChapter(
        bool isClient, bool placementPending, bool loadedBodyOwned, bool chapterGeneratedLocally, bool inPrologue, bool expected)
    {
        Assert.Equal(expected, ClientBackupSavePolicy.CanPersistClientCharacter(
            isClient, placementPending, loadedBodyOwned, chapterGeneratedLocally, inPrologue));
    }

    [Theory]
    // First overwrite in a session always archives the prior on-disk state.
    [InlineData(true, false, false, false, 0, 0.1, true)]
    // Chapter / level / skill / major item jump always archives immediately.
    [InlineData(false, true, false, false, 0, 0.1, true)]
    [InlineData(false, false, true, false, 0, 0.1, true)]
    [InlineData(false, false, false, true, 0, 0.1, true)]
    [InlineData(false, false, false, false, 5, 0.1, true)]
    [InlineData(false, false, false, false, -7, 0.1, true)]
    // Routine save within 5 minutes without major jump is throttled.
    [InlineData(false, false, false, false, 2, 1.5, false)]
    // Routine save at or past 5 minutes archives a new rolling snapshot.
    [InlineData(false, false, false, false, 0, 5.0, true)]
    public void ClientBackupHistoryPolicy_CapturesMilestonesAndMajorJumps(
        bool firstInSession, bool chapterChanged, bool levelChanged, bool skillsChanged,
        int itemDelta, double minutesSinceLast, bool expected)
    {
        Assert.Equal(expected, ClientBackupHistoryPolicy.ShouldWriteRollingSnapshot(
            firstInSession, chapterChanged, levelChanged, skillsChanged, itemDelta, minutesSinceLast));
    }

    [Fact]
    public void ClientBackupHistoryPolicy_PrunesOldestPastCap()
    {
        var files = new[] { "f5", "f4", "f3", "f2", "f1" };
        var prune = ClientBackupHistoryPolicy.SelectFilesToPrune(files, 3);
        Assert.Equal(new[] { "f2", "f1" }, prune);
        Assert.Empty(ClientBackupHistoryPolicy.SelectFilesToPrune(files, 5));
        Assert.Empty(ClientBackupHistoryPolicy.SelectFilesToPrune(files, 10));
    }

    [Fact]
    public void MorningVisitor_GoesToTheFullestHideout_TieToTheHost()
    {
        // Most players wins, even over the host's hideout.
        Assert.Equal(1, MorningVisitorPolicy.Pick(new[] { 1, 2 }, new[] { 1, 2 }, hostIndex: 0));
        // A tie goes to the host's hideout.
        Assert.Equal(1, MorningVisitorPolicy.Pick(new[] { 1, 1 }, new[] { 2, 1 }, hostIndex: 1));
        Assert.Equal(0, MorningVisitorPolicy.Pick(new[] { 1, 1, 1 }, new[] { 1, 2, 3 }, hostIndex: 0));
        // Host not home: the tie goes to the lowest player id.
        Assert.Equal(1, MorningVisitorPolicy.Pick(new[] { 1, 1 }, new[] { 4, 3 }, hostIndex: -1));
        // A tie the host is not part of: lowest id among the fullest.
        Assert.Equal(2, MorningVisitorPolicy.Pick(new[] { 1, 2, 2 }, new[] { 1, 5, 3 }, hostIndex: 0));
        Assert.Equal(-1, MorningVisitorPolicy.Pick(new int[0], new int[0], hostIndex: -1));
    }

    [Fact]
    public void TimePolicy_ClientConnected_SuppressesClock()
    {
        // Also gates Controller.useTimeSkip on connected clients (beds / wait-until-evening).
        Assert.True(CoopTimePolicy.ShouldSuppressClientClock(isConnected: true, isClient: true));
        Assert.False(CoopTimePolicy.ShouldSuppressClientClock(isConnected: true, isClient: false));
        Assert.False(CoopTimePolicy.ShouldSuppressClientClock(isConnected: false, isClient: true));
        Assert.True(CoopTimePolicy.ShouldUseRefreshTimeNoLogicOnClientSync);
        // Shared clock: stops only when the host and every peer are inside.
        // A host dying or in the Wolf's trap does not stop a peer's clock; a world hold does.
        Assert.True(CoopTimePolicy.SharedClockSteps(worldHeld: false, hostCounts: false, anyRemoteCounts: true));
        Assert.False(CoopTimePolicy.SharedClockSteps(worldHeld: false, hostCounts: false, anyRemoteCounts: false));
        Assert.False(CoopTimePolicy.SharedClockSteps(worldHeld: true, hostCounts: true, anyRemoteCounts: true));
        Assert.True(CoopTimePolicy.SharedClockSteps(worldHeld: false, hostCounts: true, anyRemoteCounts: false));
        // Village at night: away from the night warning until morning; flips unseen only.
        Assert.True(VillageNightPolicy.IsNearNight(970, 1100, 360));
        Assert.True(VillageNightPolicy.IsNearNight(100, 1100, 360));
        Assert.False(VillageNightPolicy.IsNearNight(969, 1100, 360));
        Assert.False(VillageNightPolicy.IsNearNight(360, 1100, 360));
        Assert.True(VillageNightPolicy.ShouldFlip(false, true, occupied: false, anyoneSees: true));
        Assert.False(VillageNightPolicy.ShouldFlip(false, true, occupied: true, anyoneSees: true));
        Assert.True(VillageNightPolicy.ShouldFlip(false, true, occupied: true, anyoneSees: false));
        Assert.False(VillageNightPolicy.ShouldFlip(true, true, occupied: false, anyoneSees: false));
        // The return at daybreak is at once, seen or not; leaving is never in front of someone.
        Assert.True(VillageNightPolicy.ShouldFlip(true, false, occupied: true, anyoneSees: true));
        Assert.True(CoopTimePolicy.LiveStepCrossedMinute(1068, 1071, 1070));
        Assert.False(CoopTimePolicy.LiveStepCrossedMinute(100, 500, 1070));
        Assert.True(CoopTimePolicy.LiveStepCrossedMinute(1438, 2, 0));
        Assert.False(PartyRequirementPolicy.HaveItem(partyHas: true, activeModifier: false));
        Assert.True(PartyRequirementPolicy.HaveItem(partyHas: false, activeModifier: false));
        Assert.True(PartyRequirementPolicy.HaveItem(partyHas: true, activeModifier: true));
        Assert.True(PermadeathPolicy.UsesSharedDeath(true, PermadeathPolicy.Hard, 1));
        Assert.False(PermadeathPolicy.UsesSharedDeath(true, PermadeathPolicy.Hard, 2));
        Assert.False(PermadeathPolicy.UsesSharedDeath(false, PermadeathPolicy.Nightmare, 0));
        Assert.False(PermadeathPolicy.UsesSharedDeath(true, PermadeathPolicy.Normal, 0));
        Assert.True(PermadeathPolicy.UsesSharedDeath(true, PermadeathPolicy.Nightmare, 3));
        Assert.False(PermadeathPolicy.UsesSharedDeath(false, PermadeathPolicy.Nightmare, 3));
        Assert.True(PermadeathPolicy.PartyWipeEndsRun(true, 2, 2));
        Assert.False(PermadeathPolicy.PartyWipeEndsRun(true, 2, 1));
        Assert.False(PermadeathPolicy.PartyWipeEndsRun(false, 1, 1));
        Assert.True(PermadeathPolicy.PartyWipeEndsRun(true, 0, 0));
        Assert.True(ClientWorldSavePolicy.ShouldBlockConnectedClientWorldSave(true, false));
        Assert.False(ClientWorldSavePolicy.ShouldBlockConnectedClientWorldSave(true, true));
        Assert.False(ClientWorldSavePolicy.ShouldBlockConnectedClientWorldSave(false, false));
        Assert.True(DreamOutcomePolicy.IsFailureCleanup("rejected:prepare_failed"));
        Assert.True(DreamOutcomePolicy.IsFailureCleanup("disconnected"));
        Assert.False(DreamOutcomePolicy.ShouldMarkCompletedOnEnd("rejected:no_session"));
        Assert.True(DreamOutcomePolicy.ShouldMarkCompletedOnEnd("allDead"));
        Assert.True(DreamOutcomePolicy.IsNonRewardOutcome("allDead"));
        Assert.False(DreamOutcomePolicy.IsFailureCleanup("allDead"));
    }

    [Theory]
    // Entering morning inside hideout before release -> Add freeze visual.
    [InlineData(false, true, false, true, false, CoopTimePolicy.MorningFreezeVisualAction.Add)]
    // Entering morning outside hideout -> None.
    [InlineData(false, true, false, false, false, CoopTimePolicy.MorningFreezeVisualAction.None)]
    // Already in morning, not released -> None (no re-add).
    [InlineData(true, true, false, true, true, CoopTimePolicy.MorningFreezeVisualAction.None)]
    // Clock released while still inside with local effect -> Remove!
    [InlineData(true, true, true, true, true, CoopTimePolicy.MorningFreezeVisualAction.Remove)]
    // Clock released, effect already gone (or leaver walks back in) -> None (never re-add).
    [InlineData(true, true, true, true, false, CoopTimePolicy.MorningFreezeVisualAction.None)]
    // Late join mid-morning after clock released -> None (never add).
    [InlineData(false, true, true, true, false, CoopTimePolicy.MorningFreezeVisualAction.None)]
    // Morning ends after being in morning -> Remove.
    [InlineData(true, false, true, true, true, CoopTimePolicy.MorningFreezeVisualAction.Remove)]
    [InlineData(true, false, false, true, false, CoopTimePolicy.MorningFreezeVisualAction.Remove)]
    // Outside morning (e.g. Wolf's trap personal timeFreeze) -> None (do not clobber).
    [InlineData(false, false, false, false, true, CoopTimePolicy.MorningFreezeVisualAction.None)]
    public void MorningFreezeVisual_ClearsForEveryoneOnReleaseAndNeverReAdds(
        bool wasAfterNight, bool isAfterNight, bool morningClockReleased,
        bool localInsideHideout, bool hasLocalTimeFreezeEffect,
        CoopTimePolicy.MorningFreezeVisualAction expected)
    {
        Assert.Equal(expected, CoopTimePolicy.ResolveMorningFreezeVisual(
            wasAfterNight, isAfterNight, morningClockReleased,
            localInsideHideout, hasLocalTimeFreezeEffect));
    }

    [Fact]
    public void PermadeathPolicy_MorningWipeApplies_PartyDownAndEligible()
    {
        // Host down and eligible, every remote recorded dead and eligible: run ends.
        Assert.True(PermadeathPolicy.MorningWipeApplies(true, 2, 2, 2));
        // Solo connected host down and eligible: run ends.
        Assert.True(PermadeathPolicy.MorningWipeApplies(true, 0, 0, 0));
        // One remote death not eligible (a life left): normal morning.
        Assert.False(PermadeathPolicy.MorningWipeApplies(true, 2, 1, 2));
        // One remote still up: normal morning.
        Assert.False(PermadeathPolicy.MorningWipeApplies(true, 1, 1, 2));
        // Local not down or not eligible: normal morning.
        Assert.False(PermadeathPolicy.MorningWipeApplies(false, 2, 2, 2));
        Assert.False(PermadeathPolicy.MorningWipeApplies(false, 0, 0, 0));
    }

    [Theory]
    [InlineData(PermadeathPolicy.Normal, 0, false)]
    [InlineData(PermadeathPolicy.Hard, 1, false)]
    [InlineData(PermadeathPolicy.Hard, 0, true)]
    [InlineData(PermadeathPolicy.Nightmare, 4, false)]
    [InlineData(PermadeathPolicy.Nightmare, 1, false)]
    [InlineData(PermadeathPolicy.Nightmare, 0, true)]
    [InlineData(PermadeathPolicy.Nightmare, -1, true)]
    public void OverhaulPermadeath_UsesLivesRemainingAfterTheDeath(int difficulty, int lives, bool endsRun)
    {
        Assert.Equal(endsRun, PermadeathPolicy.IsOverhaulPermadeathDeath(difficulty, lives));
    }

    [Fact]
    public void AchievementSync_PrefixOnly()
    {
        Assert.True(AchievementSyncPolicy.TryParseAchievementFlag("achievement:tree_burned", out string id));
        Assert.Equal("tree_burned", id);
        Assert.False(AchievementSyncPolicy.TryParseAchievementFlag("wolf_givenKey", out _));
        Assert.False(AchievementSyncPolicy.TryParseAchievementFlag("achievement:", out _));
        Assert.False(AchievementSyncPolicy.TryParseAchievementFlag(null, out _));
        Assert.False(AchievementSyncPolicy.TryParseAchievementFlag("", out _));
    }

    [Fact]
    public void AiSuppression_ScenerySightRunsLocallyOnClients()
    {
        // Creature and player-owned components stay suppressed on clients.
        Assert.True(AiSuppressionPolicy.ShouldSuppressClientComponent(true, false, false));
        Assert.True(AiSuppressionPolicy.ShouldSuppressClientComponent(true, false, false, false));
        // Not a client, or a proxy / own body: untouched.
        Assert.False(AiSuppressionPolicy.ShouldSuppressClientComponent(false, false, false));
        Assert.False(AiSuppressionPolicy.ShouldSuppressClientComponent(true, true, false));
        Assert.False(AiSuppressionPolicy.ShouldSuppressClientComponent(true, false, true));
        // Scenery sight (no Character owner, e.g. the snail eye): runs locally.
        Assert.False(AiSuppressionPolicy.ShouldSuppressClientComponent(true, false, false, true));
    }

    [Fact]
    public void PersonalTransport_FirstMissingKey()
    {
        // All resolve: nothing missing.
        Assert.Null(GameEventPersonalPolicy.FirstMissingKey(
            new[] { "a", "b" }, _ => true));
        // First unresolvable key is named.
        Assert.Equal("b", GameEventPersonalPolicy.FirstMissingKey(
            new[] { "a", "b", "c" }, k => k != "b"));
        // Blank keys are not targets; a throwing resolver counts as missing.
        Assert.Equal("x", GameEventPersonalPolicy.FirstMissingKey(
            new[] { "", "x" }, _ => throw new System.Exception("registry gone")));
        // No keys, no resolver: nothing missing.
        Assert.Null(GameEventPersonalPolicy.FirstMissingKey(null, _ => true));
        Assert.Null(GameEventPersonalPolicy.FirstMissingKey(new string[0], _ => false));
        Assert.Null(GameEventPersonalPolicy.FirstMissingKey(new[] { "a" }, null));
    }

    [Fact]
    public void DialogPolicy_HostRemoteApply_SuppressesBagAndDefersWorld()
    {
        Assert.True(DialogApplyPolicy.ShouldSuppressPersonalInventoryMutation(true));
        Assert.False(DialogApplyPolicy.ShouldSuppressPersonalInventoryMutation(false));
        Assert.True(DialogApplyPolicy.ShouldDeferWorldOnClient(true, true, false));
        Assert.False(DialogApplyPolicy.ShouldDeferWorldOnClient(true, true, true)); // applying remote
        Assert.False(DialogApplyPolicy.ShouldDeferWorldOnClient(true, false, false)); // host
    }

    [Fact]
    public void DialogPolicy_TraderReputation_IsPerPlayer()
    {
        // The morning traders (NPC.name from the vanilla data): each player's own standing.
        Assert.True(DialogApplyPolicy.IsPerPlayerReputationNpcName("nightTrader"));
        Assert.True(DialogApplyPolicy.IsPerPlayerReputationNpcName("theThree"));
        Assert.True(DialogApplyPolicy.IsPerPlayerReputationNpcName("NightTrader"));
        // Every other trader shares stock and standing with the party.
        Assert.False(DialogApplyPolicy.IsPerPlayerReputationNpcName("wolfman"));
        Assert.False(DialogApplyPolicy.IsPerPlayerReputationNpcName("piotrek"));
        Assert.False(DialogApplyPolicy.IsPerPlayerReputationNpcName("soldier_underground"));
        Assert.False(DialogApplyPolicy.IsPerPlayerReputationNpcName("doctor"));
        // Two players spending the same standing: the second trade is not covered.
        Assert.True(DialogApplyPolicy.SharedStandingCovers(standing: 100, delta: -100));
        Assert.False(DialogApplyPolicy.SharedStandingCovers(standing: 0, delta: -100));
        Assert.True(DialogApplyPolicy.SharedStandingCovers(standing: -50, delta: 30));
        Assert.False(DialogApplyPolicy.IsPerPlayerReputationNpcName("soldier"));
        Assert.False(DialogApplyPolicy.IsPerPlayerReputationNpcName(null));
        Assert.True(DialogApplyPolicy.ShouldDeferSharedReputation(isNightTrader: false));
        Assert.False(DialogApplyPolicy.ShouldDeferSharedReputation(isNightTrader: true));
        Assert.True(DialogApplyPolicy.ShouldSuppressCookOnHostRemoteApply(true));
        Assert.False(DialogApplyPolicy.ShouldSuppressCookOnHostRemoteApply(false));
    }

    [Theory]
    [InlineData(2, 2, true)]
    [InlineData(2, 3, false)]
    [InlineData(0, 2, false)]
    [InlineData(-1, 2, false)]
    public void GameEventPersonalPolicy_ActorOnlyOnApply(int actorId, int localId, bool run)
    {
        Assert.Equal(run, GameEventPersonalPolicy.ShouldRunPersonalEffectsOnApply(actorId, localId));
    }

    // Every Player function vanilla scenes call with targetUniqueObjects "player" (AssetRipper
    // export scan): world ones run on every peer, the rest only on the scene's own player.
    [Theory]
    [InlineData("tryToSpawnShadow", false)]
    [InlineData("pauseShadows", true)]
    [InlineData("unpauseShadows", true)]
    [InlineData("removeShadows", true)]
    [InlineData("shadowLightsTurnOff", true)]
    [InlineData("special_refreshWorldEvents", true)]
    [InlineData("special_hideDoctorsAct2", true)]
    [InlineData("special_teleportMaciek", true)]
    [InlineData("special_spawnDreamForestSpirit", true)]
    [InlineData("wolf_stealSister", true)]
    [InlineData("spawnWolfInCurrentHideout", true)]
    [InlineData("diveIn", false)]
    [InlineData("diveOut", false)]
    [InlineData("fakeDeathAni", false)]
    [InlineData("lieDown", false)]
    [InlineData("pauseAnimation", false)]
    [InlineData("resumeAnimation", false)]
    [InlineData("special_petDog", false)]
    [InlineData("special_drainAllTableLegDurability", false)]
    [InlineData("special_getUpFromBed", false)]
    [InlineData("special_changeClothes", false)]
    [InlineData("special_removeClothes", false)]
    [InlineData("special_addFlamethrower", false)]
    [InlineData(null, false)]
    public void StoryPolicy_WorldPlayerFunctions(string fn, bool world)
    {
        Assert.Equal(world, CoopStoryPolicy.IsWorldPlayerFunction(fn));
    }

    [Fact]
    public void LootPolicy_DisarmDouble_IsTypeScoped()
    {
        // Regression: the disarm double must only fire for the exact item disarmed.
        // A global "in progress" bool wrongly doubled any pickup arriving in-flight.
        Assert.True(LootPolicy.ShouldDoubleDisarm("gasoline", "gasoline"));
        // Different item arriving while a disarm is pending must NOT be doubled.
        Assert.False(LootPolicy.ShouldDoubleDisarm("gasoline", "nails"));
        // No item armed -> nothing doubles.
        Assert.False(LootPolicy.ShouldDoubleDisarm(null, "gasoline"));
        Assert.False(LootPolicy.ShouldDoubleDisarm("", "gasoline"));
    }

    [Fact]
    public void NpcLock_SameNpc_DifferentOwner_DeniedWhileHeld()
    {
        float now = 100f;
        float expire = 190f;
        // Per-slot API
        Assert.True(NpcDialogueLockPolicy.CanAcquireNpcSlot(-1, 0, 1, now));
        Assert.True(NpcDialogueLockPolicy.CanAcquireNpcSlot(1, expire, 1, now)); // renew
        Assert.False(NpcDialogueLockPolicy.CanAcquireNpcSlot(1, expire, 2, now)); // other owner
        Assert.True(NpcDialogueLockPolicy.CanAcquireNpcSlot(1, now - 1f, 2, now)); // expired

        Assert.True(NpcDialogueLockPolicy.IsNpcSlotHeldBy(1, expire, 1, now));
        Assert.False(NpcDialogueLockPolicy.IsNpcSlotHeldBy(1, expire, 2, now));
        Assert.False(NpcDialogueLockPolicy.IsNpcSlotHeldBy(1, now - 1f, 1, now)); // expired
    }

    [Fact]
    public void NpcLock_SameName_DifferentPlaces_AreDifferentNpcs()
    {
        // Two hideouts' ovens (chapter 1 data: big_hideout_03 vs med_cottage_tree_01 placed apart).
        Assert.False(NpcDialogueLockPolicy.IsSameNpc("oven", true, -208f, 176f, "oven", true, 2800f, -1500f));
        // Same oven, two peers' views (sync jitter).
        Assert.True(NpcDialogueLockPolicy.IsSameNpc("oven", true, -208f, 176f, "Oven", true, -205f, 180f));
        // A walking wolfman, still the same one.
        Assert.True(NpcDialogueLockPolicy.IsSameNpc("wolfman", true, 0f, 0f, "wolfman", true, 120f, 90f));
        // The dream-pad twin sits ~70000 away from the overworld one.
        Assert.False(NpcDialogueLockPolicy.IsSameNpc("door_underground", true, -75000f, 300f, "door_underground", true, -6342f, 300f));
        // No spot (older peer): the name decides.
        Assert.True(NpcDialogueLockPolicy.IsSameNpc("doctor", false, 0f, 0f, "doctor", true, 5000f, 5000f));
        Assert.False(NpcDialogueLockPolicy.IsSameNpc("doctor", false, 0f, 0f, "musician", false, 0f, 0f));
        Assert.False(NpcDialogueLockPolicy.IsSameNpc(null, true, 0f, 0f, "oven", true, 0f, 0f));
    }

    [Theory]
    [InlineData("player_inFirstHideout", true)]
    [InlineData("player_atDoctorHouse", true)]
    [InlineData("player_enteringRoadToHomeFromRadioTower", true)]
    [InlineData("player_shownMapPopup", true)]
    [InlineData("player_shownActiveSkillPopup", true)]
    [InlineData("player_firstActiveSkillObtained", true)]
    [InlineData("player_shownSecondaryAttackPopup", true)]
    [InlineData("player_firstDrainReloadableItem", true)]
    [InlineData("player_firstOvenInteraction", true)]
    [InlineData("player_survivedNight", true)]
    [InlineData("player_diedDuringNight", true)]
    [InlineData("player_diedAtLeastOneTime", true)]
    [InlineData("player_transportingFromCh1", false)]
    [InlineData("player_hadNightGift", false)]
    [InlineData("player_hadRadioNight", false)]
    [InlineData("player_hadVillageCellarDream", false)]
    [InlineData("player_unlockedHideout_2", false)]
    [InlineData("player_enoughWeirdEventsSeen", false)]
    [InlineData("player_returnedToRoomFromCrater", false)]
    [InlineData("doctor_killed", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void PerPlayerFlags_FromVanillaSettersAndReaders(string flag, bool perPlayer)
    {
        Assert.Equal(perPlayer, PerPlayerFlagPolicy.IsPerPlayer(flag));
    }

    [Fact]
    public void PerPlayerFlags_PersistedAreNotSpatial_AndChapter2SetIsPersisted()
    {
        foreach (string f in PerPlayerFlagPolicy.PersistedFlags)
        {
            Assert.True(PerPlayerFlagPolicy.IsPerPlayer(f));
            Assert.False(PerPlayerFlagPolicy.IsSpatial(f));
        }
        foreach (string f in PerPlayerFlagPolicy.Chapter2Flags)
            Assert.Contains(f, PerPlayerFlagPolicy.PersistedFlags);
        // Callers get copies; the policy lists cannot be edited from outside.
        PerPlayerFlagPolicy.PersistedFlags[0] = "x";
        Assert.NotEqual("x", PerPlayerFlagPolicy.PersistedFlags[0]);
    }

    [Fact]
    public void SurvivedNight_OnlyWhenNotDownThatNight()
    {
        Assert.True(PerPlayerFlagPolicy.SurvivedNight(nightDay: 4, localNightDeathDay: -1));
        Assert.True(PerPlayerFlagPolicy.SurvivedNight(nightDay: 4, localNightDeathDay: 3)); // an older night
        Assert.False(PerPlayerFlagPolicy.SurvivedNight(nightDay: 4, localNightDeathDay: 4));
    }

    [Fact]
    public void HostMigration_ElectsLowestSurvivorId()
    {
        Assert.Equal(2, HostMigrationPolicy.ElectNewHost(new[] { 5, 2, 9 }));
        Assert.Equal(3, HostMigrationPolicy.ElectNewHost(new[] { 3 }));
        Assert.Equal(-1, HostMigrationPolicy.ElectNewHost(Array.Empty<int>()));
        Assert.Equal(-1, HostMigrationPolicy.ElectNewHost(new[] { 0, -1 }));
        Assert.True(HostMigrationPolicy.IsLocalElected(2, 2));
        Assert.False(HostMigrationPolicy.IsLocalElected(3, 2));
        Assert.True(HostMigrationPolicy.ShouldAttemptMigration(
            featureEnabled: true, isClient: true, mainMenu: false, hasPlayableWorld: true, migrationAlreadyRunning: false));
        Assert.False(HostMigrationPolicy.ShouldAttemptMigration(
            featureEnabled: true, isClient: true, mainMenu: true, hasPlayableWorld: true, migrationAlreadyRunning: false));
        Assert.False(HostMigrationPolicy.ShouldAttemptMigration(
            featureEnabled: false, isClient: true, mainMenu: false, hasPlayableWorld: true, migrationAlreadyRunning: false));
    }

    [Fact]
    public void NightDeath_Partial_SuppressesWorldMutations()
    {
        Assert.True(NightDeathPolicy.ShouldSuppressWorldDeathMutations(true, true, false));
        Assert.False(NightDeathPolicy.ShouldSuppressWorldDeathMutations(true, true, true)); // all dead
        Assert.False(NightDeathPolicy.ShouldSuppressWorldDeathMutations(true, false, false));
        Assert.False(NightDeathPolicy.ShouldSuppressWorldDeathMutations(false, true, false));
    }

    [Fact]
    public void NightDeath_DisconnectPolicy_AliveLeaverNoRemotes_Resolves()
    {
        // Host night-dead, last living peer leaves: the host is a lone dead player and
        // must resolve the morning like vanilla solo death instead of spectating nobody.
        Assert.True(NightDeathPolicy.ShouldResolveMorningOnDisconnect(
            localNightDead: true,
            leaverWasNightDead: false,
            remainingRemoteCount: 0,
            remainingRemoteDeadCount: 0));
    }

    [Fact]
    public void NightDeath_DisconnectPolicy_AliveLeaverRemainingAllDead_Resolves()
    {
        Assert.True(NightDeathPolicy.ShouldResolveMorningOnDisconnect(
            localNightDead: true,
            leaverWasNightDead: false,
            remainingRemoteCount: 2,
            remainingRemoteDeadCount: 2));
    }

    [Fact]
    public void NightDeath_DisconnectPolicy_DeadLeaverNoRemotes_Resolves()
    {
        Assert.True(NightDeathPolicy.ShouldResolveMorningOnDisconnect(
            localNightDead: true,
            leaverWasNightDead: true,
            remainingRemoteCount: 0,
            remainingRemoteDeadCount: 0));
    }

    [Fact]
    public void NightDeath_DisconnectPolicy_RemainingNotAllDead_DoesNotResolve()
    {
        Assert.False(NightDeathPolicy.ShouldResolveMorningOnDisconnect(
            localNightDead: true,
            leaverWasNightDead: false,
            remainingRemoteCount: 2,
            remainingRemoteDeadCount: 1));
    }

    [Fact]
    public void NightDeath_DisconnectPolicy_LocalNotNightDead_DoesNotResolve()
    {
        Assert.False(NightDeathPolicy.ShouldResolveMorningOnDisconnect(
            localNightDead: false,
            leaverWasNightDead: true,
            remainingRemoteCount: 0,
            remainingRemoteDeadCount: 0));
        Assert.False(NightDeathPolicy.ShouldResolveMorningOnDisconnect(
            localNightDead: false,
            leaverWasNightDead: false,
            remainingRemoteCount: 1,
            remainingRemoteDeadCount: 1));
    }

    [Fact]
    public void ChapterSession_ChapterResumes()
    {
        Assert.True(ChapterSessionPolicy.ShouldAutoResumeNetworkAfterChapter);
    }

    [Fact]
    public void WorldShare_FailureText_IsLoud()
    {
        string msg = WorldSharePolicy.FormatShareFailure("no files");
        Assert.Contains("WORLD SHARE FAILED", msg);
        Assert.Contains("no files", msg);
        Assert.Contains("different forests", msg);
        Assert.True(WorldSharePolicy.IsShareFailureTerminal);
        Assert.True(WorldSharePolicy.IsShareFailureMessage(msg));
        Assert.False(WorldSharePolicy.IsShareFailureMessage("Receiving host world 50%"));
    }

    [Fact]
    public void WorldShare_WrongSaveText_IsDistinctFromShareFailure()
    {
        string msg = WorldSharePolicy.FormatWrongSave("campaign mismatch");
        Assert.StartsWith("WRONG SAVE:", msg);
        Assert.Contains("campaign mismatch", msg);
        Assert.True(WorldSharePolicy.IsWrongSaveMessage(msg));
        Assert.True(WorldSharePolicy.IsWrongSaveMessage("prefix WRONG SAVE: slot"));
        Assert.False(WorldSharePolicy.IsWrongSaveMessage("Receiving host world 50%"));
        Assert.False(WorldSharePolicy.IsShareFailureMessage(msg));
        Assert.False(WorldSharePolicy.IsWrongSaveMessage(
            WorldSharePolicy.FormatShareFailure("no files")));
    }

    [Fact]
    public void WorldPresence_KeepsRemoteBubbleEvenOnForceLeave()
    {
        Assert.True(CoopWorldPresencePolicy.ShouldKeepNodeForRemote(true, true));
        Assert.False(CoopWorldPresencePolicy.ShouldKeepNodeForRemote(true, false));
        Assert.False(CoopWorldPresencePolicy.ShouldKeepNodeForRemote(false, true));
        Assert.True(CoopWorldPresencePolicy.LocationNamesMatch(
            "outside_doctor_house_01", "outside_doctor_house_01_done"));
        Assert.False(CoopWorldPresencePolicy.LocationNamesMatch(
            "outside_doctor_house_01", "outside_bunker_ch1_01"));
        Assert.False(CoopWorldPresencePolicy.ShouldSnapRemoteProxyOnLocalWorldReturn(true));
        Assert.True(CoopWorldPresencePolicy.ShouldSnapRemoteProxyOnLocalWorldReturn(false));
    }

    [Fact]
    public void WorldPresence_UndergroundPadFallback_OnlyWhenLocalInsideActiveUndergroundPadSlot()
    {
        Assert.True(CoopWorldPresencePolicy.ShouldFallbackToUndergroundPad(
            hasResolvedBigLocation: false,
            isLocalPlayerWhereAmI: true,
            isDreaming: false,
            playerInOutsideLocation: true,
            outsideLoading: false,
            outsideReturningToWorld: false,
            hasActiveUndergroundPad: true,
            withinPadSlot: true));

        // Each guard independently blocks the fallback.
        Assert.False(CoopWorldPresencePolicy.ShouldFallbackToUndergroundPad(true, true, false, true, false, false, true, true));
        Assert.False(CoopWorldPresencePolicy.ShouldFallbackToUndergroundPad(false, false, false, true, false, false, true, true));
        Assert.False(CoopWorldPresencePolicy.ShouldFallbackToUndergroundPad(false, true, true, true, false, false, true, true));
        Assert.False(CoopWorldPresencePolicy.ShouldFallbackToUndergroundPad(false, true, false, false, false, false, true, true));
        Assert.False(CoopWorldPresencePolicy.ShouldFallbackToUndergroundPad(false, true, false, true, true, false, true, true));
        Assert.False(CoopWorldPresencePolicy.ShouldFallbackToUndergroundPad(false, true, false, true, false, true, true, true));
        Assert.False(CoopWorldPresencePolicy.ShouldFallbackToUndergroundPad(false, true, false, true, false, false, false, true));
        Assert.False(CoopWorldPresencePolicy.ShouldFallbackToUndergroundPad(false, true, false, true, false, false, true, false));
    }

    [Fact]
    public void NightDeath_SessionRemoteCount_UsesMaxOfProxyAndHandshake()
    {
        Assert.Equal(2, NightDeathPolicy.SessionRemoteCount(proxyCount: 1, handshakedRemoteCount: 2));
        Assert.Equal(2, NightDeathPolicy.SessionRemoteCount(proxyCount: 2, handshakedRemoteCount: 1));
        Assert.Equal(0, NightDeathPolicy.SessionRemoteCount(proxyCount: 0, handshakedRemoteCount: 0));
    }

    [Fact]
    public void NightDeath_SkipsLocalCharacterBackupPersist()
    {
        // A night-dead client's empty-bag, spent-life character stays in host memory only until
        // morning; quitting or losing the link must not overwrite the local backup file on disk.
        Assert.False(NightDeathPolicy.ShouldPersistCharacterBackup(localNightDeath: true, nightDeathStarting: false));
        Assert.False(NightDeathPolicy.ShouldPersistCharacterBackup(localNightDeath: false, nightDeathStarting: true));
        Assert.True(NightDeathPolicy.ShouldPersistCharacterBackup(localNightDeath: false, nightDeathStarting: false));

        string src = TestPaths.Read("DarkwoodMP.Mod", "Networking", "Session", "SaveNetHandlers.cs");
        int linkLossIdx = src.IndexOf("internal void PersistOnLinkLoss(", System.StringComparison.Ordinal);
        int sendBackupIdx = src.IndexOf("internal void SendClientStateBackup(", System.StringComparison.Ordinal);
        int persistIdx = src.IndexOf("private string PersistClientBackupSnapshot(", System.StringComparison.Ordinal);
        int saveLocalIdx = src.IndexOf("ClientStateBackup.SaveLocalSelfBackupFile(", persistIdx, System.StringComparison.Ordinal);
        Assert.True(linkLossIdx > 0 && sendBackupIdx > linkLossIdx && persistIdx > sendBackupIdx && saveLocalIdx > persistIdx);

        string linkLossBody = src.Substring(linkLossIdx, sendBackupIdx - linkLossIdx);
        string persistPrefix = src.Substring(persistIdx, saveLocalIdx - persistIdx);
        Assert.Contains("PersistClientBackupSnapshot(sendToHost: false)", linkLossBody);
        Assert.Contains("NightDeathPolicy.ShouldPersistCharacterBackup(DeathStateTracker.LocalNightDeath,", persistPrefix);
        Assert.Contains("NightDeathSavePatch.IsLocalNightDeathStarting()", persistPrefix);
    }

    [Fact]
    public void NightDeath_DefersAllDeadMorningWhileDeathBagsPending()
    {
        Assert.True(NightDeathPolicy.ShouldDeferMorningResolveForBags(localBagPending: true, remoteBagPending: false));
        Assert.True(NightDeathPolicy.ShouldDeferMorningResolveForBags(localBagPending: false, remoteBagPending: true));
        Assert.True(NightDeathPolicy.ShouldDeferMorningResolveForBags(localBagPending: true, remoteBagPending: true));
        Assert.False(NightDeathPolicy.ShouldDeferMorningResolveForBags(localBagPending: false, remoteBagPending: false));
    }

    [Fact]
    public void SnapshotSequence_RejectsDuplicatesAndOlderPackets()
    {
        Assert.True(SnapshotSequencePolicy.IsNewer(10, 0, hasLast: false));
        Assert.True(SnapshotSequencePolicy.IsNewer(11, 10, hasLast: true));
        Assert.False(SnapshotSequencePolicy.IsNewer(10, 10, hasLast: true));
        Assert.False(SnapshotSequencePolicy.IsNewer(9, 10, hasLast: true));
    }

    [Fact]
    public void SnapshotSequence_HandlesUnsignedWraparound()
    {
        Assert.True(SnapshotSequencePolicy.IsNewer(1, uint.MaxValue, hasLast: true));
        Assert.False(SnapshotSequencePolicy.IsNewer(uint.MaxValue, 1, hasLast: true));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public void CombatAuthority_ValidatesPlayerIdentity(int playerId, bool valid)
    {
        Assert.Equal(valid, CombatAuthorityPolicy.IsValidPlayerId(playerId));
    }

    [Fact]
    public void CombatAuthority_RejectsMalformedPositionsAndUnknownActions()
    {
        Assert.False(CombatAuthorityPolicy.IsFinitePosition(float.NaN, 0f, 0f));
        Assert.False(CombatAuthorityPolicy.IsFinitePosition(0f, float.PositiveInfinity, 0f));
        Assert.True(CombatAuthorityPolicy.IsValidMeleeTargetType(2));
        Assert.False(CombatAuthorityPolicy.IsValidMeleeTargetType(3));
        Assert.True(CombatAuthorityPolicy.IsWithinRange(0f, 0f, 0f, 3f, 0f, 4f, 5f));
        Assert.False(CombatAuthorityPolicy.IsWithinRange(0f, 0f, 0f, 6f, 0f, 0f, 5f));
    }

    [Fact]
    public void ComponentGuards_DoNotRequireCharacterLookup()
    {
        Assert.True(AiSuppressionPolicy.ShouldSuppressClientComponent(
            isClient: true, isRemotePlayer: false, isLocalPlayer: false));
        Assert.False(AiSuppressionPolicy.ShouldSuppressClientComponent(
            isClient: true, isRemotePlayer: true, isLocalPlayer: false));
        Assert.False(AiSuppressionPolicy.ShouldSuppressClientComponent(
            isClient: false, isRemotePlayer: false, isLocalPlayer: false));
    }

    [Fact]
    public void AttackBudget_AllowsBurst_CapsSustainedRate()
    {
        float atk = 4f, dmg = 400f;
        // Burst within the bucket.
        for (int i = 0; i < 4; i++)
            Assert.True(CombatAuthorityPolicy.TryConsumeAttackBudget(
                ref atk, ref dmg, 0f, 100, 2f, 4f, 200f, 400f));
        // Empty: no time passed.
        Assert.False(CombatAuthorityPolicy.TryConsumeAttackBudget(
            ref atk, ref dmg, 0f, 1, 2f, 4f, 200f, 400f));
        // Half a second refills one attack and 100 damage.
        Assert.True(CombatAuthorityPolicy.TryConsumeAttackBudget(
            ref atk, ref dmg, 0.5f, 100, 2f, 4f, 200f, 400f));
        Assert.False(CombatAuthorityPolicy.TryConsumeAttackBudget(
            ref atk, ref dmg, 0f, 1, 2f, 4f, 200f, 400f));
        // Damage short: rejected without taking an attack token.
        float a2 = 4f, d2 = 50f;
        Assert.False(CombatAuthorityPolicy.TryConsumeAttackBudget(
            ref a2, ref d2, 0f, 100, 2f, 4f, 200f, 400f));
        Assert.Equal(4f, a2);
        // Refill never exceeds the burst size.
        float a3 = 0f, d3 = 0f;
        Assert.True(CombatAuthorityPolicy.TryConsumeAttackBudget(
            ref a3, ref d3, 1000f, 400, 2f, 4f, 200f, 400f));
        Assert.Equal(3f, a3);
        Assert.Equal(0f, d3);
    }

    [Fact]
    public void ImpactFx_AllowsOnlySenderPrefabs()
    {
        Assert.True(ImpactFxPolicy.IsAllowedBulletImpact("FX", "bullet_hit_1"));
        Assert.True(ImpactFxPolicy.IsAllowedBulletImpact("FX", "Shotsplat1"));
        Assert.True(ImpactFxPolicy.IsAllowedBulletImpact("", "FX/Bloodsplats/Shotsplat_stay"));
        Assert.True(ImpactFxPolicy.IsAllowedBulletImpact(null, "FX/Bloodsplats/Shotsplat"));
        Assert.False(ImpactFxPolicy.IsAllowedBulletImpact("FX", "Explosion"));
        Assert.False(ImpactFxPolicy.IsAllowedBulletImpact("Characters", "bullet_hit_1"));
        Assert.False(ImpactFxPolicy.IsAllowedBulletImpact("", "Characters/Wolfman"));
        Assert.False(ImpactFxPolicy.IsAllowedBulletImpact("", "FX/Bloodsplats/../../Characters/Dog"));
        Assert.False(ImpactFxPolicy.IsAllowedBulletImpact("", "FX/Bloodsplats/"));
        Assert.False(ImpactFxPolicy.IsAllowedBulletImpact("", ""));
    }

    [Fact]
    public void LockGate_PlayerBackOnTheSideItCameFromCountsAgainOnlyAfterWalkingIn()
    {
        // Walked into the wedding's switch from the yard side (+z), 140 from its centre.
        Assert.False(LockGatePolicy.WentBack(0f, 140f, 0f, 0f));      // standing in it
        Assert.False(LockGatePolicy.WentBack(0f, 140f, 30f, -400f));  // on, deeper in the groom room
        Assert.False(LockGatePolicy.WentBack(0f, 140f, 300f, 100f));  // off to the side, in the room
        Assert.False(LockGatePolicy.WentBack(0f, 140f, 0f, 230f));    // just outside where it came in
        Assert.True(LockGatePolicy.WentBack(0f, 140f, 0f, 300f));     // back through the doorway, in the yard
        Assert.True(LockGatePolicy.WentBack(0f, 140f, 80f, 400f));
        // Put in the middle (teleported): no side to go back to.
        Assert.False(LockGatePolicy.WentBack(5f, 5f, 0f, 2000f));
    }

    [Fact]
    public void PartyCharacter_StoredOnlyWhenItBelongsWithThisCopy()
    {
        var t0 = new System.DateTime(2026, 10, 14, 12, 0, 0);
        var t1 = t0.AddMinutes(10);
        // Save round, this copy saved a moment ago, nothing stored yet / an older copy stored.
        Assert.True(PartyCharacterPolicy.ShouldStore(0, true, false, true, t1, default, false, 3f));
        Assert.True(PartyCharacterPolicy.ShouldStore(0, true, false, true, t1, t0, true, 3f));
        Assert.True(PartyCharacterPolicy.ShouldStore(0, true, false, true, t1, t1, true, 3f));
        // This copy skipped that save (never saved, or long ago): its world is older than the bag.
        Assert.False(PartyCharacterPolicy.ShouldStore(0, true, false, true, t1, default, false, -1f));
        Assert.False(PartyCharacterPolicy.ShouldStore(0, true, false, true, t1, default, false, PartyCharacterPolicy.SaveRoundWindowSec + 1f));
        // A join's roster matches the world just downloaded: no save needed.
        Assert.True(PartyCharacterPolicy.ShouldStore(1, true, false, true, t1, default, false, -1f));
        // Never an older one over a newer, another campaign's, this player's own, an empty one.
        Assert.False(PartyCharacterPolicy.ShouldStore(1, true, false, true, t0, t1, true, -1f));
        Assert.False(PartyCharacterPolicy.ShouldStore(1, false, false, true, t1, default, false, -1f));
        Assert.False(PartyCharacterPolicy.ShouldStore(1, true, true, true, t1, default, false, -1f));
        Assert.False(PartyCharacterPolicy.ShouldStore(1, true, false, false, t1, default, false, -1f));
        // Own is held for the load, never stored as another player's.
        Assert.False(PartyCharacterPolicy.ShouldStore(2, true, false, true, t1, default, false, 3f));
    }

    [Fact]
    public void PartyCharacter_HeldOwnReplacesOnlyAMissingOrOlderLocalFile()
    {
        var t0 = new System.DateTime(2026, 10, 14, 12, 0, 0);
        var t1 = t0.AddMinutes(10);
        Assert.True(PartyCharacterPolicy.ShouldAdoptHeldOwn(true, true, t1, default, false));
        Assert.True(PartyCharacterPolicy.ShouldAdoptHeldOwn(true, true, t1, t0, true));
        Assert.False(PartyCharacterPolicy.ShouldAdoptHeldOwn(true, true, t1, t1, true));
        Assert.False(PartyCharacterPolicy.ShouldAdoptHeldOwn(true, true, t0, t1, true));
        Assert.False(PartyCharacterPolicy.ShouldAdoptHeldOwn(false, true, t1, default, false));
        Assert.False(PartyCharacterPolicy.ShouldAdoptHeldOwn(true, false, t1, default, false));
    }

    [Fact]
    public void ClientRecipeRestore_PreservesExistingRecipesWhenBackupEmpty_AndOnlyRepopulatesInitializedSlots()
    {
        // Empty backup list (prologue / pre-hideout capture) must not wipe host-loaded recipes.
        Assert.True(ClientRecipeRestorePolicy.ShouldKeepExistingRecipes(backupRecipeCount: 0, existingRecipeCount: 5));
        // Non-empty backup restores the client's own learned recipes.
        Assert.False(ClientRecipeRestorePolicy.ShouldKeepExistingRecipes(backupRecipeCount: 3, existingRecipeCount: 5));
        // Nothing existing to preserve.
        Assert.False(ClientRecipeRestorePolicy.ShouldKeepExistingRecipes(backupRecipeCount: 0, existingRecipeCount: 0));
        // Only force-repopulate once crafting slots exist, otherwise leave initialized=false for Crafting.show().
        Assert.False(ClientRecipeRestorePolicy.ShouldRepopulateCraftingSlots(0));
        Assert.True(ClientRecipeRestorePolicy.ShouldRepopulateCraftingSlots(12));
    }

    [Fact]
    public void MorningVisitorAndAttackBudget_HandleMissingArraysAndNonFiniteTokens()
    {
        Assert.Equal(-1, MorningVisitorPolicy.Pick(null, null, -1));
        Assert.Equal(0, MorningVisitorPolicy.Pick(new[] { 1, 1 }, new[] { 2 }, -1));
        Assert.Equal(1, MorningVisitorPolicy.Pick(new[] { 1, 1 }, null, 1));

        float atk = float.NaN, dmg = 100f;
        Assert.False(CombatAuthorityPolicy.TryConsumeAttackBudget(ref atk, ref dmg, 0.1f, 10, 10f, 10f, 100f, 100f));
        atk = 5f; dmg = float.NaN;
        Assert.False(CombatAuthorityPolicy.TryConsumeAttackBudget(ref atk, ref dmg, 0.1f, 10, 10f, 10f, 100f, 100f));
    }
}

