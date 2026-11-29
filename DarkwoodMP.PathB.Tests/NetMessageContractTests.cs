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
        Assert.Equal(183, (byte)NetMessageType._Highest);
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
