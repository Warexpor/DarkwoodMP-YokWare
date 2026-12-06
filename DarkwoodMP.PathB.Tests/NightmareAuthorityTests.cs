using DWMPHorde;
using Xunit;

namespace DarkwoodMP.PathB.Tests;

public class NightmareAuthorityTests
{
    [Fact]
    public void RemoteCloneDropsTimedEffectsBeforeReplacingTheirCharacter()
    {
        string source = TestPaths.Read("DarkwoodMP.Mod", "Domains", "Players", "Runtime", "PlayerProxyBuilder.cs");
        int cleanup = source.IndexOf("clone.GetComponents<CharacterEffect>()", StringComparison.Ordinal);
        int clear = source.IndexOf("effects?.activeEffects?.Clear()", StringComparison.Ordinal);
        int replace = source.IndexOf("DestroyImmediate(player)", StringComparison.Ordinal);
        Assert.True(cleanup >= 0 && cleanup < clear && clear < replace);
    }

    [Theory]
    [InlineData(2, true, 3)]
    [InlineData(2, false, 4)]
    [InlineData(5, false, 6)]
    [InlineData(10, false, 12)]
    [InlineData(15, false, 20)]
    [InlineData(50, false, 60)]
    [InlineData(8, true, 8)]
    public void StrongStackLimitsAreEvaluatedForEachActor(int baseAmount, bool ammo, int strongAmount)
    {
        Assert.Equal(strongAmount, NightmareCampaignPolicy.StackCapacity(baseAmount, true, ammo, true));
        Assert.Equal(baseAmount, NightmareCampaignPolicy.StackCapacity(baseAmount, true, ammo, false));
        Assert.Equal(1, NightmareCampaignPolicy.StackCapacity(baseAmount, false, ammo, true));
    }

    [Theory]
    [InlineData("toolbox", "axe", true, false, false, false, 10, 0, "", 80, null, null)]
    [InlineData("toolbox", "rubberBoots", false, false, false, false, 25, 0, "", 100, null, null)]
    [InlineData("toolbox", "sweater", true, false, false, false, 70, 0, "", 100, null, null)]
    [InlineData("toolbox", "sweater", true, false, false, false, 100, 0, "", null, null, null)]
    [InlineData("acid", "pistol", false, true, false, false, 50, 0, "", null, null, "upgradeTool")]
    [InlineData("acid", "pistol", false, true, false, false, 50, 0, "upgradeTool", null, null, null)]
    [InlineData("battery9v", "pistol", false, true, false, true, 50, 96, "", null, 100, null)]
    [InlineData("battery9v", "pistol", false, true, false, true, 50, 97, "", null, null, null)]
    [InlineData("battery9v", "flashlight", false, false, true, false, 93, 0, "", 100, null, null)]
    [InlineData("battery9v", "electronics", false, false, false, false, 94, 0, "", null, null, null)]
    public void SharedToolsOnlyDebitWhenTheirNativeMutationChangesTheTarget(string tool, string target,
        bool meleeOrArmor, bool firearm, bool flashlight, bool mounted, int durability, int charge, string tag,
        int? expectedDurability, int? expectedCharge, string expectedTag)
    {
        var result = NightmareCampaignPolicy.ResolveToolMutation(tool, target, meleeOrArmor, firearm, flashlight,
            mounted, durability, 100, charge, tag);
        Assert.True(result.IsApplicable);
        Assert.Equal((float?)expectedDurability, result.Durability);
        Assert.Equal((float?)expectedCharge, result.Charge);
        Assert.Equal(expectedTag, result.RecipeTag);
        Assert.Equal(expectedDurability.HasValue || expectedCharge.HasValue || expectedTag != null, result.ChangesItem);
    }

    [Fact]
    public void AToolOnAnUnrelatedItemCanStillBeSwapped()
    {
        var result = NightmareCampaignPolicy.ResolveToolMutation("acid", "axe", true, false, false, false,
            30, 100, 0, "");
        Assert.False(result.IsApplicable);
        Assert.False(result.ChangesItem);
    }

    [Theory]
    [InlineData(true, true, 8, 5, 300)]
    [InlineData(true, true, 1, 1, 300)]
    [InlineData(true, true, 7, 5, 500)]
    [InlineData(true, false, 8, 1, 500)]
    [InlineData(false, true, 8, 1, 500)]
    public void HostUsesNightmareSilencerEligibility(bool nightmare, bool silenced, int pellets, int clip, int expected)
        => Assert.Equal((float)expected, NightmareCampaignPolicy.FirearmAlertRange(500, nightmare, silenced, pellets, clip), 3);

    [Theory]
    [InlineData(true, 29, true)]
    [InlineData(true, 30, false)]
    [InlineData(false, 29, false)]
    public void OnlyLowDamageProjectilesSinkAtAWaterLanding(bool water, int damage, bool sunk)
        => Assert.Equal(sunk, NightmareCampaignPolicy.ThrowableSinks(water, damage));

    [Fact]
    public void UpgradedSweaterReplacesBottleImpactMultiplier()
    {
        Assert.Equal(15f, NightmareCampaignPolicy.ThrowableImpactDamage(25f, 20, upgradedSweater: true));
        Assert.Equal(25f, NightmareCampaignPolicy.ThrowableImpactDamage(25f, 20, upgradedSweater: false));
    }

    [Theory]
    [InlineData(1, 1, 1, 1, true)]
    [InlineData(1, 1, 1, 2, false)]
    [InlineData(2, 1, 1, 1, false)]
    [InlineData(1, 2, 1, 1, false)]
    [InlineData(1, 1, 2, 1, false)]
    public void StarterWorkbenchStockUsesTheBenchHideout(int day, int chapter, int level, int hideout, bool seeds)
        => Assert.Equal(seeds, NightmareCampaignPolicy.ShouldSeedWorkbench(day, chapter, level, hideout));

    [Theory]
    [InlineData(4, 0, 48, 54)]
    [InlineData(6, 0, 57, 60)]
    [InlineData(8, 0, 60, 60)]
    [InlineData(8, 1, 48, 48)]
    [InlineData(5, 0, 48, 48)]
    [InlineData(7, 0, 48, 48)]
    public void WorkbenchCapacityFollowsNativePerkAndTierGates(int level, int preference, int capacity, int expected)
        => Assert.Equal(expected, NightmareCampaignPolicy.WorkbenchCapacity(level, preference, capacity));

    [Theory]
    [InlineData(2, 1, true, 199, "pistol", true)]
    [InlineData(2, 1, true, 200, "pistol", false)]
    [InlineData(2, 1, false, 200, "torch", true)]
    [InlineData(1, 1, false, 10, "torch", false)]
    [InlineData(8, 0, false, 10, "torch", false)]
    public void HostOnlyRollsForTheNativeWorkbenchPerk(int level, int preference, bool firearm, int value, string product, bool bonus)
        => Assert.Equal(bonus, NightmareCampaignPolicy.BenchBonusEligible(level, preference, firearm, value, product));

    [Theory]
    [InlineData(6, 2, "noiseLure", 5)]
    [InlineData(6, 2, "barrelExploding", 1)]
    [InlineData(6, 2, "gasBottle", 1)]
    [InlineData(6, 2, "torch", 0)]
    [InlineData(5, 2, "noiseLure", 0)]
    [InlineData(6, 1, "noiseLure", 0)]
    public void BenchRefundUsesTheHostTierAndPerk(int level, int preference, string product, int expected)
        => Assert.Equal(expected, NightmareCampaignPolicy.BenchRefundAmount(level, preference, product));

    [Theory]
    [InlineData(0.0f, 0.9f, "playerUpgradeIngredient")]
    [InlineData(0.39f, 0.9f, "playerUpgradeIngredient")]
    [InlineData(0.4f, 0.0f, "ring2")]
    [InlineData(0.4f, 0.29f, "ring2")]
    [InlineData(0.4f, 0.3f, "chitin")]
    [InlineData(0.99f, 0.99f, "chitin")]
    public void GeneratorExamineLootFollowsNativeOdds(float roll1, float roll2, string expected)
        => Assert.Equal(expected, NightmareCampaignPolicy.RollGeneratorExamineReward(roll1, roll2));

    [Theory]
    [InlineData(1.6f, 1.0f, 1.6f)]
    [InlineData(1.7f, 2.0f, 0.85f)]
    [InlineData(0.4f, 1.0f, 0.4f)]
    [InlineData(0.1f, 1.0f, 0.25f)]
    [InlineData(5.0f, 1.0f, 2.0f)]
    [InlineData(float.NaN, 1.0f, 1.0f)]
    [InlineData(1.5f, 0.0f, 1.0f)]
    public void BloodScaleRatioCapturesPostSpawnMultipliersAndClampsSafely(float currentX, float baseX, float expected)
        => Assert.Equal(expected, NightmareCampaignPolicy.ComputeBloodScaleRatio(currentX, baseX), 3);

    [Fact]
    public void EnemyBarkPatchCapturesMaxAmmoBeforeDoAttackResetsIt()
    {
        string source = TestPaths.Read("DarkwoodMP.Mod", "Domains", "Combat", "Patches", "NightmareCombatUtilityPatches.cs");
        int patchIdx = source.IndexOf("internal static class NightmareEnemyBarkPatch", StringComparison.Ordinal);
        int prefixIdx = source.IndexOf("private static void Prefix(Character __instance, out bool __state)", patchIdx, StringComparison.Ordinal);
        int checkIdx = source.IndexOf("__instance.maxAmmo == 451", prefixIdx, StringComparison.Ordinal);
        int postfixIdx = source.IndexOf("private static void Postfix(Character __instance, bool __state)", patchIdx, StringComparison.Ordinal);
        Assert.True(patchIdx >= 0 && prefixIdx > patchIdx && checkIdx > prefixIdx && postfixIdx > checkIdx);
    }

    [Fact]
    public void ClientStartupGuardsCoverItemInitAndCharacterStart()
    {
        string worldRng = TestPaths.Read("DarkwoodMP.Mod", "Domains", "World", "Patches", "NightmareWorldStartupRngPatch.cs");
        Assert.Contains("internal static class NightmareItemStartupRngPatch", worldRng);
        Assert.Contains("[HarmonyPatch(typeof(Item), nameof(Item.init))]", worldRng);

        string combatUtil = TestPaths.Read("DarkwoodMP.Mod", "Domains", "Combat", "Patches", "NightmareCombatUtilityPatches.cs");
        Assert.Contains("internal static class NightmareClientCharacterStartGuardPatch", combatUtil);
        Assert.Contains("[HarmonyPatch(typeof(Character), nameof(Character.Start))]", combatUtil);
    }

    [Theory]
    [InlineData("UI/InvSlot", false)]
    [InlineData("UI/InvItem", false)]
    [InlineData("UI/UIItemAmount", false)]
    [InlineData("UI/UIItemAmmo", false)]
    [InlineData("UI/PlayerMessage", false)]
    [InlineData("UI/Padlock", false)]
    [InlineData("ui/invslot", false)]
    [InlineData("tk2dTextMesh", false)]
    [InlineData("Characters/ChomperRed", false)]
    [InlineData("Audio/ambient", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("fx/fog/fog_big_01_masked", true)]
    [InlineData("items/gas_flamable", true)]
    [InlineData("loot_containers/_random_loot/crate_inwater_01", true)]
    [InlineData("furnitures/cottage/wardrobe_big_1", true)]
    [InlineData("objects/safeFloor_01", true)]
    public void NightmareLocationMutationNeverCapturesUiOrCharacterPrefabs(string path, bool capturable)
        => Assert.Equal(capturable, NightmareCampaignPolicy.IsCapturableLocationMutationPrefabPath(path));

    [Fact]
    public void HostFirstOpenAllowsDisarmedCratesAndClearsHostDisarmTimer()
    {
        string source = TestPaths.Read("DarkwoodMP.Mod", "Domains", "Inventory", "Patches", "NightmareContainerOpenPatch.cs");
        Assert.Contains("private static bool BlockedForHostCommit(Item item)", source);
        Assert.Contains("BlockedForHostCommit(item)", source);
        Assert.Contains("float prevDisarmTime = item.disarmTime;", source);
        Assert.Contains("item.disarmTime = 0f;", source);
    }

    [Fact]
    public void TrapDisarmHarvestSyncIgnoresContainerDisarmProgressBars()
    {
        string source = TestPaths.Read("DarkwoodMP.Mod", "Domains", "Doors", "Patches", "TrapDisarmHarvestSync.cs");
        Assert.Contains("Trigger trigger = trap.GetComponent<Trigger>();", source);
        Assert.Contains("if (trigger == null || !trigger.canDisarm) return;", source);
    }

    [Fact]
    public void ReflectionProbesMatchNightmareFieldAndStaticPropertySignatures()
    {
        string restoreSource = TestPaths.Read("DarkwoodMP.Mod", "Networking", "Services", "ClientStateBackup.Restore.cs");
        Assert.Contains("typeof(PlayerSkills).GetField(\"EnemyOfTheForest\"", restoreSource);
        Assert.DoesNotContain("GetProperty(\"EnemyOfTheForest\"", restoreSource);

        string gameSource = TestPaths.Read("DarkwoodMP.Mod", "Bootstrap", "InstalledGame.cs");
        Assert.Contains("BindingFlags.Static", gameSource);
        Assert.Contains("typeof(SteamManager).GetProperty(\"UseSteam\"", gameSource);
    }

    [Fact]
    public void FeederSyncSkipsUnrepairedWellsAndKeepsDrinksPersonal()
    {
        string source = TestPaths.Read("DarkwoodMP.Mod", "Domains", "Doors", "StationNetHandlers.cs");
        Assert.Contains("if (feeder == null || !feeder.isEnabled) return false;", source);
        Assert.Contains("if (f == null || !f.isEnabled || !f.Active || PersonalPads.Contains(f.transform)) continue;", source);
    }

    [Fact]
    public void PorterPackageRemovalIsHostAuthoritative()
    {
        string source = TestPaths.Read("DarkwoodMP.Mod", "Domains", "World", "Patches", "PorterSpawnerSyncPatches.cs");
        Assert.Contains("RemovedSpentCount = removedSpent", source);
        Assert.Contains("if (!authority && removeCount <= 0)", source);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void DaytimeShadowsStayVisibleInNightmareOutsideMorning(bool nightmare, bool isAfterNight, bool allowed)
        => Assert.Equal(allowed, NightmareCampaignPolicy.AllowNightmareDaytimeShadow(nightmare, isAfterNight));

    [Theory]
    [InlineData(true, true, 450f, 1.6f)]
    [InlineData(true, false, 350f, 1.4f)]
    [InlineData(false, true, 350f, 1.5f)]
    [InlineData(false, false, 350f, 1.5f)]
    public void FlatFootUsesNightmareRunAlertRangeAndVolume(bool nightmare, bool flatFoot, float range, float volume)
    {
        Assert.Equal(range, NightmareCampaignPolicy.RunFootstepAlertRange(nightmare, flatFoot), 3);
        Assert.Equal(volume, NightmareCampaignPolicy.RunFootstepVolumeModifier(nightmare, flatFoot), 3);
    }

    [Theory]
    [InlineData(true, true, true, false, false, true)]
    [InlineData(false, false, false, true, true, true)]
    [InlineData(false, false, false, true, false, false)]
    [InlineData(false, true, false, true, true, false)]
    [InlineData(false, false, true, true, true, false)]
    [InlineData(false, false, false, false, true, false)]
    public void LevelingMenuOnlyReleasesPauseHoldWhenHideRuns(bool forceHide, bool skillsOpen,
        bool wantToLevel, bool active, bool openedAndTweened, bool releases)
        => Assert.Equal(releases, NightmareCampaignPolicy.ShouldReleaseLevelingHold(
            forceHide, skillsOpen, wantToLevel, active, openedAndTweened));

    [Fact]
    public void NavigatorHoldAlsoPausesNightmareNightEventLoop()
    {
        string source = TestPaths.Read("DarkwoodMP.Mod", "Domains", "Night", "Patches", "NightmareNightEventAnchorPatch.cs");
        Assert.Contains("if (NightmareClockHold.HasActiveHold())", source);
        Assert.Contains("if (IsRegionalPass || NightmareClockHold.HasActiveHold()", source);
    }

    [Fact]
    public void FlatFootRemoteCheckMatchesNightmareSkillName()
    {
        string source = TestPaths.Read("DarkwoodMP.Mod", "Domains", "World", "WorldProxyEffectNetHandlers.cs");
        Assert.Contains("proxy.RemoteSkills.Contains(\"flatfoot\")", source);
    }

    [Fact]
    public void HauntedAndDynamicNightShadowsRunHostAuthoritativelyForPeers()
    {
        string daily = TestPaths.Read("DarkwoodMP.Mod", "Domains", "World", "Patches", "NightmareDailySpawnPatch.cs");
        Assert.Contains("SuppressRandomBeforeFloat(code, 0.037f", daily);
        Assert.Contains("SuppressRandomBeforeFloat(code, 0.07f", daily);
        Assert.Contains("net.NightHandlers.SpawnHauntedShadows(proxy, count)", daily);
        Assert.Contains("net.NightHandlers.SpawnNightmareDynamicShadows(proxy, num6)", daily);
        Assert.Contains("PeerShadows.EndWave(peerId)", daily);
    }

    [Fact]
    public void VaultCollidersStayDisabledUntilTimelineReachesVaultEnd()
    {
        string proxy = TestPaths.Read("DarkwoodMP.Mod", "Domains", "Players", "Runtime", "RemotePlayerProxy.Apply.cs");
        Assert.Contains("_vaultFinishing = true;", proxy);
        Assert.Contains("_vaultEndPoseTime = _timeline.NewestTime;", proxy);
        Assert.Contains("_timeline.LastRenderTime >= _vaultEndPoseTime", proxy);
    }

    [Fact]
    public void HostDialogScrubPreservesLocalLevelingMenuBlackScreenAndInputLock()
    {
        string suppress = TestPaths.Read("DarkwoodMP.Mod", "Domains", "Dialogue", "Patches", "DialogHostPresentationSuppressPatches.cs");
        Assert.Contains("if (LocalOwnsBlackScreen()) return;", suppress);
        Assert.Contains("local.inLevelingMenu", suppress);

        string silentClose = TestPaths.Read("DarkwoodMP.Mod", "Domains", "Dialogue", "Patches", "DialogHostSilentClosePatch.cs");
        Assert.Contains("Player.Instance.inLevelingMenu", silentClose);
    }

    [Fact]
    public void ThrowableSyncIgnoresNullHeldItemNoOpCalls()
    {
        string combat = TestPaths.Read("DarkwoodMP.Mod", "Domains", "Players", "Patches", "PlayerActionSyncPatches.Combat.cs");
        Assert.Contains("if (__instance == null || __instance.heldItem == null) return true;", combat);
        Assert.Contains("if (capture.HeldItem == null)", combat);
        Assert.Contains("if (thrownCheck == null || !thrownCheck.thrown)", combat);
    }
}
