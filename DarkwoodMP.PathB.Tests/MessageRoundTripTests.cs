using DWMPHorde.Networking;
using Xunit;

namespace DarkwoodMP.PathB.Tests;

/// <summary>
/// Wire edge cases that reflection-based <see cref="WireSymmetryTests"/> cannot cover:
/// truncated/hostile payloads, count caps, null normalization, conditional omitted fields,
/// >64 KB long strings, bit-packed trailers, and slice writers.
/// </summary>
public class MessageRoundTripTests
{
    private static byte[] Bytes(Action<NetWriter> write)
    {
        var w = new NetWriter();
        write(w);
        return w.CopyData();
    }

    [Fact]
    public void ChapterShareAck_TruncatedPayloadIsRejected()
    {
        // Every peer runs the same protocol (the handshake refuses others), so a short packet is
        // malformed, never an older layout.
        var w = new NetWriter();
        w.Put(3);
        w.Put(ChapterShareAckMessage.StatusCommitted);
        w.Put("");
        Assert.Throws<InvalidDataException>(
            () => ChapterShareAckMessage.Deserialize(new NetReader(w.CopyData())));
    }

    [Fact]
    public void ChapterShareAck_NullReasonBecomesEmpty()
    {
        var back = ChapterShareAckMessage.Deserialize(
            new NetReader(Bytes(new ChapterShareAckMessage { ChapterId = 1, Reason = null }.Serialize)));
        Assert.Equal(string.Empty, back.Reason);
    }

    [Fact]
    public void PlayerEffectSync_MovedHomeCarriesTheHomeItLeft()
    {
        var msg = new PlayerEffectSyncMessage
        {
            HasHome = true, MovedHome = true,
            HomeX = 10f, HomeY = 2f, HomeZ = -30f,
            FromX = -500f, FromY = 2f, FromZ = 700f
        };
        var r = new NetReader(Bytes(msg.Serialize));
        var back = PlayerEffectSyncMessage.Deserialize(r);
        Assert.True(back.MovedHome);
        Assert.Equal(10f, back.HomeX);
        Assert.Equal(-500f, back.FromX);
        Assert.Equal(700f, back.FromZ);
        Assert.Equal(0, r.AvailableBytes);

        // No move: no From on the wire.
        var still = new PlayerEffectSyncMessage { HasHome = true, HomeX = 1f, FromX = 99f };
        r = new NetReader(Bytes(still.Serialize));
        back = PlayerEffectSyncMessage.Deserialize(r);
        Assert.False(back.MovedHome);
        Assert.Equal(0f, back.FromX);
        Assert.Equal(0, r.AvailableBytes);
    }

    [Fact]
    public void LocationPadSlotSync_NullEntriesIsEmpty_AndHostileCountIsRejected()
    {
        var empty = LocationPadSlotSyncMessage.Deserialize(
            new NetReader(Bytes(new LocationPadSlotSyncMessage { NextSlot = 1, Entries = null }.Serialize)));
        Assert.Equal(1, empty.NextSlot);
        Assert.Empty(empty.Entries);

        byte[] hostile = Bytes(w => { w.Put(0); w.Put(100000); });
        Assert.Throws<InvalidDataException>(() => LocationPadSlotSyncMessage.Deserialize(new NetReader(hostile)));
    }

    [Fact]
    public void SessionSettings_TruncatedPayloadThrowsInvalidData()
    {
        byte[] full = Bytes(new SessionSettingsMessage { PartyMultiplier = 3 }.Serialize);
        Assert.Throws<InvalidDataException>(
            () => SessionSettingsMessage.Deserialize(new NetReader(full.Take(full.Length - 2).ToArray())));
    }

    [Fact]
    public void TruncatedPayloads_ThrowInvalidData_NotGarbage()
    {
        byte[] full = Bytes(new MorningRewardMessage { Day = 1, TraderName = "t", Reputation = 1 }.Serialize);
        byte[] cut = full.Take(full.Length - 3).ToArray();
        Assert.Throws<InvalidDataException>(() => MorningRewardMessage.Deserialize(new NetReader(cut)));
        Assert.Throws<InvalidDataException>(() => NightDeathReleaseMessage.Deserialize(new NetReader(Array.Empty<byte>())));
    }

    [Fact]
    public void TimeSyncMessage_RoundTripsMorningClockReleased()
    {
        var msg = new TimeSyncMessage
        {
            CurrentTime = 420, Day = 3, IsAfterNight = true, VillagersAway = false,
            OverworldTime = 420, PrologueHold = 0, ProfileDay = 3, StepInterval = 1.5f,
            Baseline = false, MorningClockReleased = true
        };
        var r = new NetReader(Bytes(msg.Serialize));
        var back = TimeSyncMessage.Deserialize(r);
        Assert.Equal(0, r.AvailableBytes);
        Assert.True(back.IsAfterNight);
        Assert.True(back.MorningClockReleased);
        Assert.Equal(420, back.CurrentTime);
    }

    [Fact]
    public void NightmareLocationMutationMessage_RoundTripsSpriteTint()
    {
        var tinted = new NightmareLocationMutationMessage
        {
            Kind = NightmareLocationMutationKind.Spawn, Id = 42,
            LocationName = "loc_a", ObjectName = "expObj_mushrooms_area_01",
            PrefabPath = "biomes/objects/exp_obj/expObj_mushrooms_area_01",
            X = 10f, Y = -4.5f, Z = 20f, Rx = 90f, Ry = 45f, Rz = 0f,
            Sx = 1.15f, Sy = 1.15f, Sz = 1.15f,
            HasSpriteTint = true, TintR = 0.55f, TintG = 0.75f, TintB = 1f, TintA = 1f,
            Active = true
        };
        var r = new NetReader(Bytes(tinted.Serialize));
        var back = NightmareLocationMutationMessage.Deserialize(r);
        Assert.Equal(0, r.AvailableBytes);
        Assert.True(back.HasSpriteTint);
        Assert.Equal(0.55f, back.TintR);
        Assert.Equal(0.75f, back.TintG);
        Assert.Equal(1f, back.TintB);
        Assert.Equal(1f, back.TintA);
        Assert.Equal(-4.5f, back.Y);

        var untinted = tinted;
        untinted.HasSpriteTint = false;
        untinted.TintR = 0.1f;
        var r2 = new NetReader(Bytes(untinted.Serialize));
        var back2 = NightmareLocationMutationMessage.Deserialize(r2);
        Assert.Equal(0, r2.AvailableBytes);
        Assert.False(back2.HasSpriteTint);
        Assert.Equal(0f, back2.TintR);
    }

    [Fact]
    public void EnemyAttack_MeleeOmitsFlightFields_ThrownCarriesThem()
    {
        var melee = new EnemyAttackMessage
        {
            EntityId = 12, Kind = EnemyAttackMessage.KindMelee, Name = "MeleeSensor_dog", HostTime = 33.5f,
            PosX = 1f, PosY = 2f, PosZ = 3f, RotY = 90f, Damage = 22.5f, Clip = "Attack1", ClipFrame = 4
        };
        byte[] meleeBytes = Bytes(melee.Serialize);
        var r = new NetReader(meleeBytes);
        var backMelee = EnemyAttackMessage.Deserialize(r);
        Assert.Equal(0, r.AvailableBytes);
        Assert.Equal("MeleeSensor_dog", backMelee.Name);
        Assert.Equal(22.5f, backMelee.Damage);
        Assert.Equal((short)4, backMelee.ClipFrame);
        Assert.False(backMelee.Thrown);

        var thrown = melee;
        thrown.Kind = EnemyAttackMessage.KindRangedSensor;
        thrown.Thrown = true;
        thrown.VelX = 5f; thrown.LandZ = 9f; thrown.FlyTime = 0.7f; thrown.Drag = 2f;
        byte[] thrownBytes = Bytes(thrown.Serialize);
        Assert.Equal(meleeBytes.Length + 9 * 4, thrownBytes.Length);
        var backThrown = EnemyAttackMessage.Deserialize(new NetReader(thrownBytes));
        Assert.True(backThrown.Thrown);
        Assert.Equal(5f, backThrown.VelX);
        Assert.Equal(9f, backThrown.LandZ);
        Assert.Equal(0.7f, backThrown.FlyTime);
        Assert.Equal(2f, backThrown.Drag);
    }

    [Fact]
    public void EntitySnapshot_DescriptorTravelsOnlyWhenFlagged()
    {
        var bare = new EntitySnapshotNet
        {
            Index = 3, Clip = "Walk", Loop = 2, EntityName = "dog_01", PrefabPath = "Characters/dog_01", SaveId = 4711
        };
        var withDesc = bare;
        withDesc.HasDescriptor = true;
        byte[] a = Bytes(bare.Serialize);
        byte[] b = Bytes(withDesc.Serialize);
        Assert.True(b.Length > a.Length);
        var backBare = EntitySnapshotNet.Deserialize(new NetReader(a));
        Assert.Null(backBare.EntityName);
        Assert.Equal(0, backBare.SaveId);
        Assert.Equal(2, backBare.Loop);
        var backDesc = EntitySnapshotNet.Deserialize(new NetReader(b));
        Assert.Equal("dog_01", backDesc.EntityName);
        Assert.Equal("Characters/dog_01", backDesc.PrefabPath);
        Assert.Equal(4711, backDesc.SaveId);
    }

    [Fact]
    public void EntitySnapshot_AnimationAndFlightFlags_AndPassThroughClip_RoundTrip()
    {
        var snap = new EntitySnapshotNet
        {
            Index = 12, Clip = "RotateLeft_End", ClipFrame = 3, Alive = true, HealthPct = 80,
            Flags = (byte)(EntitySnapshotNet.FlagFlareSlowed | EntitySnapshotNet.PackBehaviour(Character.Behaviour.walking)),
            Flags2 = EntitySnapshotNet.Flag2Animating | EntitySnapshotNet.Flag2InFlight
                | EntitySnapshotNet.Flag2Diving | EntitySnapshotNet.Flag2PrevClip,
            PrevClip = "RotateLeft_Loop", PrevClipAgeMs = 40000
        };
        var r = new NetReader(Bytes(snap.Serialize));
        var back = EntitySnapshotNet.Deserialize(r);
        Assert.Equal(0, r.AvailableBytes);
        Assert.True(back.Animating);
        Assert.True(back.FlareSlowed);
        Assert.Equal(Character.Behaviour.walking, back.PackedBehaviour);
        Assert.True(back.InFlight);
        Assert.True(back.Diving);
        Assert.True(back.HasPrevClip);
        Assert.Equal("RotateLeft_Loop", back.PrevClip);
        Assert.Equal((ushort)40000, back.PrevClipAgeMs);
        Assert.Equal((short)3, back.ClipFrame);

        // Without the pass-through bit nothing of it travels.
        snap.Flags2 = EntitySnapshotNet.Flag2Animating;
        snap.Flags = 0;
        var r2 = new NetReader(Bytes(snap.Serialize));
        var plain = EntitySnapshotNet.Deserialize(r2);
        Assert.Equal(0, r2.AvailableBytes);
        Assert.False(plain.HasPrevClip);
        Assert.False(plain.FlareSlowed);
        Assert.Null(plain.PrevClip);
    }

    [Fact]
    public void DialogMirror_RejectsTooManyElements()
    {
        var w = new NetWriter();
        new DialogMirrorMessage { Kind = DialogMirrorMessage.KindOptions }.Serialize(w);
        byte[] bytes = w.CopyData();
        bytes[bytes.Length - 1] = DialogMirrorMessage.MaxElements + 1;
        Assert.Throws<InvalidDataException>(() => DialogMirrorMessage.Deserialize(new NetReader(bytes)));
    }

    [Fact]
    public void CosmeticState_RejectsTooManyMovers()
    {
        var w = new NetWriter();
        w.Put(CosmeticStateMessage.KindMovers);
        w.Put(CosmeticStateMessage.MaxEntries + 1);
        Assert.Throws<InvalidDataException>(() => CosmeticStateMessage.Deserialize(new NetReader(w.CopyData())));
    }

    [Fact]
    public void SensorEffects_ListIsCappedAndTruncatedPayloadThrows()
    {
        var many = new SensorEffectWire[SensorEffectWire.MaxEffects + 4];
        for (int i = 0; i < many.Length; i++) many[i] = new SensorEffectWire { Type = (byte)i, Duration = 1f };
        var back = SensorEffectWire.ReadList(new NetReader(Bytes(w => SensorEffectWire.WriteList(w, many))));
        Assert.Equal(SensorEffectWire.MaxEffects, back.Length);

        var sample = new[] { new SensorEffectWire { Type = 1, Duration = 2f } };
        byte[] full = Bytes(w => SensorEffectWire.WriteList(w, sample));
        byte[] cut = full.Take(full.Length - 2).ToArray();
        Assert.Throws<InvalidDataException>(() => SensorEffectWire.ReadList(new NetReader(cut)));
    }

    [Fact]
    public void VoiceData_SliceAndSerializeShareOneLayout()
    {
        byte[] capture = { 9, 8, 7, 6, 5, 4 };
        var r = new NetReader(Bytes(w => VoiceDataMessage.WriteSlice(w, 3, 65535, VoiceDataMessage.FlagWalkie, 200, capture, 4)));
        var back = VoiceDataMessage.Deserialize(r);

        Assert.Equal(3, back.PlayerId);
        Assert.Equal((ushort)65535, back.Seq);
        Assert.Equal(VoiceDataMessage.FlagWalkie, back.Flags);
        Assert.Equal((byte)200, back.Level);
        Assert.Equal(new byte[] { 9, 8, 7, 6 }, back.Data);
        Assert.Equal(0, r.AvailableBytes);

        var again = new NetReader(Bytes(back.Serialize));
        Assert.Equal((byte)200, VoiceDataMessage.Deserialize(again).Level);
        Assert.Equal(0, again.AvailableBytes);
    }

    [Theory]
    [InlineData(WalkieStates.None, false)]
    [InlineData(WalkieStates.Off, true)]
    [InlineData(WalkieStates.Pocket, false)]
    [InlineData(WalkieStates.Hand, true)]
    public void PlayerState_TrailerKeepsWalkieAndAiming(byte power, bool underground)
    {
        byte state = WalkieStates.Make(power, underground);
        var msg = new PlayerStateMessage { PlayerId = 2, TorsoClip = "t", LegsClip = "l", Aiming = underground, ClockHeld = true, WalkieState = state };
        var r = new NetReader(Bytes(msg.Serialize));
        var back = PlayerStateMessage.Deserialize(r);

        Assert.Equal(power, WalkieStates.Power(back.WalkieState));
        Assert.Equal(underground, WalkieStates.IsUnderground(back.WalkieState));
        Assert.Equal(power >= WalkieStates.Pocket, WalkieStates.Live(back.WalkieState));
        Assert.Equal(underground, back.Aiming);
        Assert.True(back.ClockHeld);
        Assert.Equal(0, r.AvailableBytes);
    }

    [Theory]
    [InlineData(PartyCharacterKind.SaveRound)]
    [InlineData(PartyCharacterKind.Roster)]
    [InlineData(PartyCharacterKind.Own)]
    public void PartyCharacter_LargePayloadRoundTrips(PartyCharacterKind kind)
    {
        string json = "{\"StableClientKey\":\"" + new string('a', 32) + "\",\"Pad\":\"" + new string('x', 70000) + "\"}";
        var r = new NetReader(Bytes(new PartyCharacterMessage { Kind = kind, JsonData = json }.Serialize));
        var back = PartyCharacterMessage.Deserialize(r);
        Assert.Equal(kind, back.Kind);
        Assert.Equal(json, back.JsonData);
        Assert.Equal(0, r.AvailableBytes);
    }

    [Fact]
    public void PartyCharacter_RejectsUnknownKind()
    {
        var w = new NetWriter();
        w.Put((byte)9);
        w.PutLongString("{}");
        Assert.Throws<InvalidDataException>(() => PartyCharacterMessage.Deserialize(new NetReader(w.CopyData())));
    }

    [Fact]
    public void Deserializers_RejectOutOfRangeCounts()
    {
        var saveW = new NetWriter();
        saveW.Put(1); saveW.Put(1); saveW.Put(1); saveW.Put(99);
        Assert.Throws<InvalidDataException>(() => WorldSaveBeginMessage.Deserialize(new NetReader(saveW.CopyData())));

        var tradeW = new NetWriter();
        tradeW.Put("trader"); tradeW.Put(0f); tradeW.Put(0f); tradeW.Put(0f);
        tradeW.Put(false); tradeW.Put(false); tradeW.Put(0);
        tradeW.Put((short)500);
        Assert.Throws<InvalidDataException>(() => TradeCommitMessage.Deserialize(new NetReader(tradeW.CopyData())));

        var digestW = new NetWriter();
        digestW.Put(1); digestW.Put(100); digestW.Put(1); digestW.Put((byte)64);
        Assert.Throws<InvalidDataException>(() => DesyncDigestMessage.Deserialize(new NetReader(digestW.CopyData())));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 33)]
    [InlineData(false, 0)]
    public void SharedTool_CarriesOneSourceAndCorrelatesReceipt(bool fromSharedSlot, int grabId)
    {
        byte[] reqData = Bytes(new ContainerItemMessage
        {
            Action = ContainerAction.UseSharedTool, ToolRequestId = 9, ToolType = "acid",
            ToolInSharedSlot = fromSharedSlot, ToolSourceSlot = 4, ToolSourceSaveId = 99, ToolGrabId = grabId
        }.Serialize);
        var reader = new NetReader(reqData);
        var msg = ContainerItemMessage.Deserialize(reader);
        Assert.Equal(9, msg.ToolRequestId);
        Assert.Equal(grabId, msg.ToolGrabId);
        Assert.Equal(fromSharedSlot ? 99 : 0, msg.ToolSourceSaveId);
        Assert.Equal(fromSharedSlot ? 4 : 0, msg.ToolSourceSlot);
        Assert.Equal(0, reader.AvailableBytes);

        byte[] rcptData = Bytes(new ContainerItemMessage
        {
            Action = ContainerAction.SharedToolReceipt, ToolRequestId = msg.ToolRequestId, ToolAccepted = true
        }.Serialize);
        reader = new NetReader(rcptData);
        var receipt = ContainerItemMessage.Deserialize(reader);
        Assert.Equal(msg.ToolRequestId, receipt.ToolRequestId);
        Assert.True(receipt.ToolAccepted);
        Assert.Equal(0, reader.AvailableBytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ShadowEvent_CarriesOptionalDarkDayCount(byte count)
    {
        byte[] data = Bytes(new ShadowEventMessage { OwnerId = 5, DarkDayCount = count }.Serialize);
        Assert.Equal(count == 0 ? 3 : 4, data.Length);
        var reader = new NetReader(data);
        ShadowEventMessage message = ShadowEventMessage.Deserialize(reader);
        Assert.False(message.End);
        Assert.Equal(5, message.OwnerId);
        Assert.Equal(count, message.DarkDayCount);
        Assert.Equal(0, reader.AvailableBytes);
    }
}
