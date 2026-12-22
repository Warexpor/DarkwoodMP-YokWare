using DWMPHorde.Sync;
using Xunit;

namespace DarkwoodMP.PathB.Tests;

public sealed class ContainerItemAmountPolicyTests
{
    [Fact]
    public void NormalizeAmount_SaveLoadedFirearmWithZeroAmount_NormalizesToOne()
    {
        Assert.Equal(1, ContainerItemAmountPolicy.NormalizeAmount(rawAmount: 0, stackable: false));
        Assert.Equal(1, ContainerItemAmountPolicy.NormalizeAmount(rawAmount: 1, stackable: false));
        Assert.Equal(1, ContainerItemAmountPolicy.NormalizeAmount(rawAmount: 3, stackable: false));
    }

    [Fact]
    public void NormalizeAmount_Stackable_PreservesPositiveAndClampsZero()
    {
        Assert.Equal(1, ContainerItemAmountPolicy.NormalizeAmount(rawAmount: 0, stackable: true));
        Assert.Equal(5, ContainerItemAmountPolicy.NormalizeAmount(rawAmount: 5, stackable: true));
    }

    [Fact]
    public void IsTakeAmountValid_SaveLoadedFirearmWithZeroSlotAmount_AcceptsOneAndRejectsZeroOrTwo()
    {
        Assert.True(ContainerItemAmountPolicy.IsTakeAmountValid(1, slotRawAmount: 0, stackable: false, out string okReason));
        Assert.Null(okReason);

        Assert.False(ContainerItemAmountPolicy.IsTakeAmountValid(0, slotRawAmount: 0, stackable: false, out string badAmt));
        Assert.Equal("bad amount", badAmt);

        Assert.False(ContainerItemAmountPolicy.IsTakeAmountValid(2, slotRawAmount: 0, stackable: false, out string overAmt));
        Assert.Equal("amount 2 > slot 1", overAmt);
    }

    [Fact]
    public void IsTakeAmountValid_Stackable_EnforcesSlotCount()
    {
        Assert.True(ContainerItemAmountPolicy.IsTakeAmountValid(3, slotRawAmount: 5, stackable: true, out string r1));
        Assert.Null(r1);
        Assert.True(ContainerItemAmountPolicy.IsTakeAmountValid(5, slotRawAmount: 5, stackable: true, out string r2));
        Assert.Null(r2);
        Assert.False(ContainerItemAmountPolicy.IsTakeAmountValid(6, slotRawAmount: 5, stackable: true, out string r3));
        Assert.Equal("amount 6 > slot 5", r3);
    }

    [Fact]
    public void ShouldClearWholeSlot_NonStackable_AlwaysClearsEvenForZeroWireAmount()
    {
        Assert.True(ContainerItemAmountPolicy.ShouldClearWholeSlot(removeAmount: 0, slotRawAmount: 1, stackable: false));
        Assert.True(ContainerItemAmountPolicy.ShouldClearWholeSlot(removeAmount: 1, slotRawAmount: 0, stackable: false));
        Assert.True(ContainerItemAmountPolicy.ShouldClearWholeSlot(removeAmount: 1, slotRawAmount: 1, stackable: false));
    }

    [Fact]
    public void ShouldClearWholeSlot_Stackable_PartialLeavesSlotWholeClearsSlot()
    {
        Assert.False(ContainerItemAmountPolicy.ShouldClearWholeSlot(removeAmount: 2, slotRawAmount: 5, stackable: true));
        Assert.True(ContainerItemAmountPolicy.ShouldClearWholeSlot(removeAmount: 5, slotRawAmount: 5, stackable: true));
        Assert.True(ContainerItemAmountPolicy.ShouldClearWholeSlot(removeAmount: 7, slotRawAmount: 5, stackable: true));
    }

    [Fact]
    public void HorizontalCandidate_MatchesBrokenWardrobeWith56UnitVerticalOffset()
    {
        float bestXzSq = float.MaxValue;
        float bestAbsDy = float.MaxValue;

        // Host standing (+6.07) vs client broken (-50.18) at 1.32 units XZ offset.
        Assert.True(ContainerItemAmountPolicy.IsBetterHorizontalCandidate(
            dx: 0.04f, dz: -1.32f, dy: 56.25f, maxHorizontalDist: 2.5f,
            ref bestXzSq, ref bestAbsDy));

        // Out-of-range XZ candidate is rejected even with 0 vertical offset.
        Assert.False(ContainerItemAmountPolicy.IsBetterHorizontalCandidate(
            dx: 2.6f, dz: 0f, dy: 0f, maxHorizontalDist: 2.5f,
            ref bestXzSq, ref bestAbsDy));
    }

    [Fact]
    public void HorizontalCandidate_PrefersCloserXzAndBreaksTiesBySmallerDy()
    {
        float bestXzSq = float.MaxValue;
        float bestAbsDy = float.MaxValue;

        Assert.True(ContainerItemAmountPolicy.IsBetterHorizontalCandidate(
            dx: 1.0f, dz: 0f, dy: 50f, maxHorizontalDist: 2.5f,
            ref bestXzSq, ref bestAbsDy));

        // Same XZ spot with matching Y wins the tie.
        Assert.True(ContainerItemAmountPolicy.IsBetterHorizontalCandidate(
            dx: 1.0f, dz: 0f, dy: 1f, maxHorizontalDist: 2.5f,
            ref bestXzSq, ref bestAbsDy));

        // Same XZ spot with worse Y loses the tie.
        Assert.False(ContainerItemAmountPolicy.IsBetterHorizontalCandidate(
            dx: 1.0f, dz: 0f, dy: 10f, maxHorizontalDist: 2.5f,
            ref bestXzSq, ref bestAbsDy));

        // Closer XZ wins over farther XZ.
        Assert.True(ContainerItemAmountPolicy.IsBetterHorizontalCandidate(
            dx: 0.2f, dz: 0.1f, dy: 56f, maxHorizontalDist: 2.5f,
            ref bestXzSq, ref bestAbsDy));
    }

    [Fact]
    public void PendingActionQueue_DropForContainer_MatchesAcrossVerticalLayerOffset()
    {
        var queue = new System.Collections.Generic.List<PendingActionQueue.Entry>();
        PendingActionQueue.Enqueue(queue, new DWMPHorde.Networking.ContainerItemMessage
        {
            SaveId = 0, PosX = -26283.96f, PosY = 6.07f, PosZ = -82490.32f,
            ItemType = "battery9v", Amount = 1
        }, now: 10f, cap: 16);
        PendingActionQueue.Enqueue(queue, new DWMPHorde.Networking.ContainerItemMessage
        {
            SaveId = 0, PosX = -26250.00f, PosY = 6.07f, PosZ = -82490.32f,
            ItemType = "rag", Amount = 1
        }, now: 11f, cap: 16);

        // Snapshot arrives at broken wardrobe Y (-50.18) with 1.32 XZ delta.
        PendingActionQueue.DropForContainer(queue, saveId: 0, posX: -26284.00f, posY: -50.18f, posZ: -82489.00f);

        Assert.Single(queue);
        Assert.Equal("rag", queue[0].Msg.ItemType);
    }
}
