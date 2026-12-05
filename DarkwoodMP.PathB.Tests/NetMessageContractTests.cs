using DWMPHorde.Networking;
using Xunit;

namespace DarkwoodMP.PathB.Tests;

/// <summary>
/// Wire ID contract for the current protocol, checked against the compiled enum.
/// </summary>
public class NetMessageContractTests
{
    [Fact]
    public void StableMessageIds()
    {
        Assert.Equal(111, (byte)NetMessageType.ChatMessage);
        Assert.Equal(112, (byte)NetMessageType.DialogNpcLock);
        Assert.Equal(113, (byte)NetMessageType.DialogTreeState);
        Assert.Equal(114, (byte)NetMessageType.WorldRequest);
        Assert.Equal(115, (byte)NetMessageType.ContainerTakeDenied);
        Assert.Equal(116, (byte)NetMessageType.FeederState);
        Assert.Equal(117, (byte)NetMessageType.LureState);
        Assert.Equal(118, (byte)NetMessageType.SleepEndRequest);
        Assert.Equal(119, (byte)NetMessageType.WorkbenchLock);
        Assert.Equal(120, (byte)NetMessageType.DreamSessionBulk);
        Assert.Equal(121, (byte)NetMessageType.DreamChainStart);
        Assert.Equal(122, (byte)NetMessageType.AfterNightEndRequest);
        Assert.Equal(123, (byte)NetMessageType.PeerRoster);
        Assert.Equal(124, (byte)NetMessageType.HostHandoff);
        Assert.Equal(126, (byte)NetMessageType.TrapBulk);
        Assert.Equal(127, (byte)NetMessageType.NightShadowSpawnRequest);
        Assert.Equal(128, (byte)NetMessageType.DreamPropCollider);
        Assert.Equal(129, (byte)NetMessageType.VoiceData);
        Assert.Equal(130, (byte)NetMessageType.ActivateCursorAction);
        Assert.Equal(131, (byte)NetMessageType.LocationTransport);
        Assert.Equal(132, (byte)NetMessageType.EntityDespawn);
        Assert.Equal(133, (byte)NetMessageType.PeerHasItem);
        Assert.Equal(134, (byte)NetMessageType.ChainState);
        Assert.Equal(135, (byte)NetMessageType.ShadowArmorState);
        Assert.Equal(136, (byte)NetMessageType.GameEventsBulk);
        Assert.Equal(137, (byte)NetMessageType.WorldBurnState);
        Assert.Equal(138, (byte)NetMessageType.ScenarioStateBulk);
        Assert.Equal(139, (byte)NetMessageType.HostWorldReady);
        Assert.Equal(140, (byte)NetMessageType.ChapterShareAck);
        Assert.Equal(141, (byte)NetMessageType.ChapterLoadGo);
        Assert.Equal(142, (byte)NetMessageType.LocationPadSlotRequest);
        Assert.Equal(143, (byte)NetMessageType.LocationPadSlotSync);
        Assert.Equal(144, (byte)NetMessageType.NightDeathRelease);
        Assert.Equal(145, (byte)NetMessageType.MorningReward);
        Assert.Equal(146, (byte)NetMessageType.SessionSettings);
        Assert.Equal(147, (byte)NetMessageType.EnemyAttack);
        Assert.True(Enum.TryParse("EnemyHitConfirm", out NetMessageType enemyHitConfirm),
            "NetMessageType.EnemyHitConfirm (148) is missing");
        Assert.Equal(148, (byte)enemyHitConfirm);
        // 149 (BansheeAgitation); resolved by name so a rename fails with a clear message.
        Assert.True(Enum.TryParse("BansheeAgitation", out NetMessageType bansheeAgitation),
            "NetMessageType.BansheeAgitation (149) is missing");
        Assert.Equal(149, (byte)bansheeAgitation);
        Assert.True(Enum.TryParse("PorterTransport", out NetMessageType porterTransport),
            "NetMessageType.PorterTransport (150) is missing");
        Assert.Equal(150, (byte)porterTransport);
        Assert.True(Enum.TryParse("PlayerSpecial", out NetMessageType playerSpecial),
            "NetMessageType.PlayerSpecial (151) is missing");
        Assert.Equal(151, (byte)playerSpecial);
        Assert.True(Enum.TryParse("TradeCommit", out NetMessageType tradeCommit),
            "NetMessageType.TradeCommit (152) is missing");
        Assert.Equal(152, (byte)tradeCommit);
        Assert.Equal(161, (byte)NetMessageType.DialogHandInClaim);
        Assert.Equal(162, (byte)NetMessageType.PauseMenuState);
        Assert.Equal(163, (byte)NetMessageType.WorldPause);
        Assert.Equal(164, (byte)NetMessageType.CosmeticState);
        Assert.Equal(166, (byte)NetMessageType.MapPinRequest);
        Assert.Equal(167, (byte)NetMessageType.MapPinEvent);
        Assert.Equal(168, (byte)NetMessageType.PlayerName);
        Assert.Equal(169, (byte)NetMessageType.ItemPose);
        Assert.Equal(170, (byte)NetMessageType.CoHold);
        Assert.Equal(171, (byte)NetMessageType.DoorSwing);
        Assert.Equal(172, (byte)NetMessageType.DreamLeft);
        Assert.Equal(173, (byte)NetMessageType.PeerNotice);
        Assert.Equal(174, (byte)NetMessageType.OxygenTankSet);
        Assert.Equal(175, (byte)NetMessageType.ObjectSpawnerFired);
        Assert.Equal(176, (byte)NetMessageType.OxygenTankRecords);
        Assert.Equal(177, (byte)NetMessageType.PartyCharacter);
        Assert.Equal(178, (byte)NetMessageType.PartyHomeMoves);
        Assert.Equal(179, (byte)NetMessageType.LocationPadSlotPickReport);
        Assert.Equal(180, (byte)NetMessageType.NightmareHitMutator);
        Assert.Equal(181, (byte)NetMessageType.NightmareMeleePin);
        Assert.Equal(182, (byte)NetMessageType.NightmareFloorFire);
        Assert.Equal(183, (byte)NetMessageType.NightmareLocationMutation);
        Assert.Equal(184, (byte)NetMessageType.ThrowableLand);
        Assert.Equal(185, (byte)NetMessageType.WorkbenchCraft);
        Assert.Equal(186, (byte)NetMessageType.SharedLivesState);
        Assert.Equal(187, (byte)NetMessageType.LifeItemUsed);
        Assert.Equal(187, (byte)NetMessageType._Highest);
        // 157 (OxygenTankTier) is retired.
        Assert.False(Enum.IsDefined(typeof(NetMessageType), (byte)157));
        // 68 / 72 (MapMarker / MapMarkerRemove) and 165 (WorldClock) are retired.
        Assert.False(Enum.IsDefined(typeof(NetMessageType), (byte)68));
        Assert.False(Enum.IsDefined(typeof(NetMessageType), (byte)72));
        Assert.False(Enum.IsDefined(typeof(NetMessageType), (byte)165));
    }

    [Fact]
    public void CoreCombatAndWorldIds_Unchanged()
    {
        Assert.Equal(1, (byte)NetMessageType.Handshake);
        Assert.Equal(8, (byte)NetMessageType.PlayerAttack);
        Assert.Equal(9, (byte)NetMessageType.DamagePlayer);
        Assert.Equal(21, (byte)NetMessageType.TimeSync);
        Assert.Equal(48, (byte)NetMessageType.FlagSync);
        Assert.Equal(90, (byte)NetMessageType.DialogOutcomeSync);
        Assert.Equal(103, (byte)NetMessageType.WorldSaveBegin);
    }

    [Fact]
    public void Protocol84_PlayerStateCarriesWornArmorAndGearFlags()
    {
        var writer = new NetWriter();
        const byte flags = PlayerStateMessage.NightmareFlagBlastSweater | PlayerStateMessage.NightmareFlagDoubleEdgeShovel;
        new PlayerStateMessage { WalkieState = 2, ShadowArmorHealth = 27.5f, NightmareFlags = flags }.Serialize(writer);
        byte[] data = writer.CopyData();
        Assert.Equal(new byte[] { 2, 0, 0, 220, 65, flags }, data[^6..]);

        var reader = new NetReader(data);
        PlayerStateMessage message = PlayerStateMessage.Deserialize(reader);
        Assert.Equal(27.5f, message.ShadowArmorHealth);
        Assert.Equal(flags, message.NightmareFlags);
        Assert.Equal(0, reader.AvailableBytes);
    }

    [Fact]
    public void Protocol84_BulletImpactCarriesScale()
    {
        var writer = new NetWriter();
        new BulletImpactMessage { PrefabName = "BloodSplat", Scale = 1.3f }.Serialize(writer);
        var reader = new NetReader(writer.CopyData());
        BulletImpactMessage message = BulletImpactMessage.Deserialize(reader);
        Assert.Equal("BloodSplat", message.PrefabName);
        Assert.Equal(1.3f, message.Scale);
        Assert.Equal(0, reader.AvailableBytes);
    }

    [Fact]
    public void Protocol84_SharedDismantleKeepsExistingContainerActionIds()
    {
        Assert.Equal(2, (byte)ContainerAction.RemoveItem);
        Assert.Equal(5, (byte)ContainerAction.RechargeMountedLight);
        Assert.Equal(6, (byte)ContainerAction.DismantleItem);
        Assert.Equal(7, (byte)ContainerAction.UseSharedTool);
        Assert.Equal(8, (byte)ContainerAction.SharedToolReceipt);
    }

    [Fact]
    public void Protocol85_GunAlertCarriesTheFiredWeaponAndSilencer()
    {
        var writer = new NetWriter();
        new PlayerSoundMessage
        {
            Gunshot = true, FirearmType = "weapon_shotgun_05_oneShot", Silenced = true, Range = 420f
        }.Serialize(writer);
        var reader = new NetReader(writer.CopyData());
        var shot = PlayerSoundMessage.Deserialize(reader);
        Assert.True(shot.Gunshot);
        Assert.True(shot.Silenced);
        Assert.Equal("weapon_shotgun_05_oneShot", shot.FirearmType);
        Assert.Equal(0, reader.AvailableBytes);
    }

    [Fact]
    public void Protocol85_LazyTradeOpenCarriesTheRequestersVitalUpgrades()
    {
        var writer = new NetWriter();
        new TradeInventorySyncMessage
        {
            NpcName = "doctor", OpenRequestId = 7,
            ActorVitalUpgrades = PlayerStateMessage.NightmareFlagStaminaUpgrade
        }.Serialize(writer);
        var reader = new NetReader(writer.CopyData());
        var msg = TradeInventorySyncMessage.Deserialize(reader);
        Assert.Equal(7, msg.OpenRequestId);
        Assert.Equal(PlayerStateMessage.NightmareFlagStaminaUpgrade, msg.ActorVitalUpgrades);
        Assert.Equal(0, reader.AvailableBytes);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 33)]
    [InlineData(false, 0)]
    public void Protocol85_SharedToolCarriesOneSourceAndCorrelatesItsReceipt(bool fromSharedSlot, int grabId)
    {
        var writer = new NetWriter();
        new ContainerItemMessage
        {
            Action = ContainerAction.UseSharedTool, ToolRequestId = 9, ToolType = "acid",
            ToolInSharedSlot = fromSharedSlot, ToolSourceSlot = 4, ToolSourceSaveId = 99, ToolGrabId = grabId
        }.Serialize(writer);
        var reader = new NetReader(writer.CopyData());
        var msg = ContainerItemMessage.Deserialize(reader);
        Assert.Equal(9, msg.ToolRequestId);
        Assert.Equal(grabId, msg.ToolGrabId);
        Assert.Equal(fromSharedSlot ? 99 : 0, msg.ToolSourceSaveId);
        Assert.Equal(fromSharedSlot ? 4 : 0, msg.ToolSourceSlot);
        Assert.Equal(0, reader.AvailableBytes);

        writer = new NetWriter();
        new ContainerItemMessage
        {
            Action = ContainerAction.SharedToolReceipt, ToolRequestId = msg.ToolRequestId, ToolAccepted = true
        }.Serialize(writer);
        reader = new NetReader(writer.CopyData());
        var receipt = ContainerItemMessage.Deserialize(reader);
        Assert.Equal(msg.ToolRequestId, receipt.ToolRequestId);
        Assert.True(receipt.ToolAccepted);
        Assert.Equal(0, reader.AvailableBytes);
    }

    [Fact]
    public void Protocol85_ThrowFlightAndLandingCarryTheSameOwnerScopedId()
    {
        var writer = new NetWriter();
        new ThrowableSpawnMessage
        {
            ItemType = "knife", ThrowId = 71, Recoverable = true, ReboundEligible = true, KnifeInCombat = true,
            RecoverableExtras = new NightmareItemExtras { Present = true, RecipeTag = "RecycleMe" }
        }.Serialize(writer);
        var reader = new NetReader(writer.CopyData());
        var flight = ThrowableSpawnMessage.Deserialize(reader);
        Assert.True(flight.Recoverable && flight.ReboundEligible && flight.KnifeInCombat);
        Assert.Equal("RecycleMe", flight.RecoverableExtras.RecipeTag);
        Assert.Equal(0, reader.AvailableBytes);

        writer = new NetWriter();
        new ThrowableLandMessage
        {
            ThrowId = flight.ThrowId, OwnerId = 3, Water = true, Stick = false, BurnRadius = 360,
            Destroyed = true, ExplosionPrefab = "flames", ExplosionSound = "blast", GasolineCount = 3, GasolineScale = 1.2f
        }.Serialize(writer);
        reader = new NetReader(writer.CopyData());
        var result = ThrowableLandMessage.Deserialize(reader);
        Assert.Equal(71u, result.ThrowId);
        Assert.Equal(3, result.OwnerId);
        Assert.True(result.Water && result.Destroyed);
        Assert.Equal("flames", result.ExplosionPrefab);
        Assert.Equal(3, result.GasolineCount);
        Assert.Equal(1.2f, result.GasolineScale);
        Assert.Equal(0, reader.AvailableBytes);
    }

    [Fact]
    public void Protocol85_WorkbenchCraftNamesTheRecipeAndReturnsTheHostDecision()
    {
        var request = new WorkbenchCraftMessage
        {
            Id = 3, BenchLevel = 6, SaveId = 57, RecipeIndex = 2,
            Product = "gasBottle", PersonalContributions = new[] { 2f, 0.25f }
        };
        var writer = new NetWriter();
        request.Serialize(writer);
        var reader = new NetReader(writer.CopyData());
        var requestCopy = WorkbenchCraftMessage.Deserialize(reader);
        Assert.Equal(3, requestCopy.Id);
        Assert.False(requestCopy.Reply);
        Assert.Equal(57, requestCopy.SaveId);
        Assert.Equal(2, requestCopy.RecipeIndex);
        Assert.Equal(new[] { 2f, 0.25f }, requestCopy.PersonalContributions);
        Assert.Equal(0, reader.AvailableBytes);

        writer = new NetWriter();
        new WorkbenchCraftMessage { Id = 3, Reply = true, Accepted = true, Bonus = 2, Refund = true }.Serialize(writer);
        reader = new NetReader(writer.CopyData());
        var reply = WorkbenchCraftMessage.Deserialize(reader);
        Assert.True(reply.Reply && reply.Accepted && reply.Refund);
        Assert.Equal(2, reply.Bonus);
        Assert.Equal(0, reader.AvailableBytes);
    }

    [Fact]
    public void Protocol85_RegionalMutationsIdentifyRenamedContainersAndCoincidentGasPuddles()
    {
        var writer = new NetWriter();
        new NightmareLocationMutationMessage
        {
            Kind = NightmareLocationMutationKind.RefreshItem, ObjectName = "Gas Vent",
            PreviousObjectName = "hole_inv_dynamic", SaveId = 91
        }.Serialize(writer);
        new NightmareLocationMutationMessage
        {
            Kind = NightmareLocationMutationKind.Remove, ThrownGasId = 18, ObjectName = "Gasoline", X = 15
        }.Serialize(writer);
        var reader = new NetReader(writer.CopyData());
        var refresh = NightmareLocationMutationMessage.Deserialize(reader);
        Assert.Equal("hole_inv_dynamic", refresh.PreviousObjectName);
        Assert.Equal("Gas Vent", refresh.ObjectName);
        Assert.Equal(91, refresh.SaveId);
        var removal = NightmareLocationMutationMessage.Deserialize(reader);
        Assert.Equal(18u, removal.ThrownGasId);
        Assert.Equal(15f, removal.X);
        Assert.Equal(0, reader.AvailableBytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ShadowEventCarriesAnOptionalDarkDayCount(byte count)
    {
        var writer = new NetWriter();
        new ShadowEventMessage { OwnerId = 5, DarkDayCount = count }.Serialize(writer);
        byte[] data = writer.CopyData();

        Assert.Equal(count == 0 ? 3 : 4, data.Length);
        var reader = new NetReader(data);
        ShadowEventMessage message = ShadowEventMessage.Deserialize(reader);
        Assert.False(message.End);
        Assert.Equal(5, message.OwnerId);
        Assert.Equal(count, message.DarkDayCount);
        Assert.Equal(0, reader.AvailableBytes);
    }
}
