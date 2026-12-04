using System.Collections.Generic;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using Xunit;

namespace DarkwoodMP.PathB.Tests;

/// <summary>
/// Held container edits must apply oldest-first with nothing dropped: dedup by slot loses
/// deltas (two takes from one slot under-remove) and newest-first inverts place/take pairs
/// (take hits an empty slot, then the place lands a ghost the host already removed).
/// </summary>
public class PendingActionQueueTests
{
    private static ContainerItemMessage Msg(ContainerAction action, int slot, float x = 1f, int saveId = 7)
        => new ContainerItemMessage { Action = action, SlotIndex = (byte)slot, PosX = x, PosZ = 2f, SaveId = saveId };

    [Fact]
    public void Enqueue_KeepsEveryEditOldestFirst()
    {
        var q = new List<PendingActionQueue.Entry>();
        PendingActionQueue.Enqueue(q, Msg(ContainerAction.PlaceItem, 3), 1f, 128);
        PendingActionQueue.Enqueue(q, Msg(ContainerAction.TakeItem, 3), 2f, 128);
        PendingActionQueue.Enqueue(q, Msg(ContainerAction.TakeItem, 3), 3f, 128);
        Assert.Equal(3, q.Count);
        Assert.Equal(ContainerAction.PlaceItem, q[0].Msg.Action);
        Assert.Equal(ContainerAction.TakeItem, q[1].Msg.Action);
        Assert.Equal(ContainerAction.TakeItem, q[2].Msg.Action);
    }

    [Fact]
    public void Enqueue_CapDropsOldest()
    {
        var q = new List<PendingActionQueue.Entry>();
        PendingActionQueue.Enqueue(q, Msg(ContainerAction.PlaceItem, 1), 1f, 2);
        PendingActionQueue.Enqueue(q, Msg(ContainerAction.PlaceItem, 2), 2f, 2);
        PendingActionQueue.Enqueue(q, Msg(ContainerAction.PlaceItem, 3), 3f, 2);
        Assert.Equal(2, q.Count);
        Assert.Equal(2, q[0].Msg.SlotIndex);
        Assert.Equal(3, q[1].Msg.SlotIndex);
    }

    [Fact]
    public void DropForContainer_RemovesOnlyMatchingContainer()
    {
        var q = new List<PendingActionQueue.Entry>();
        PendingActionQueue.Enqueue(q, Msg(ContainerAction.PlaceItem, 24, saveId: 7), 1f, 128);
        PendingActionQueue.Enqueue(q, Msg(ContainerAction.RemoveItem, 30, saveId: 7), 1f, 128);
        PendingActionQueue.Enqueue(q, Msg(ContainerAction.PlaceItem, 30, x: 9f, saveId: 9), 1f, 128);
        PendingActionQueue.DropForContainer(q, 7, 1f, 0f, 2f);
        Assert.Single(q);
        Assert.Equal(9, q[0].Msg.SaveId);
    }

    [Fact]
    public void DropForContainer_MatchesByPositionWithoutSaveId()
    {
        var q = new List<PendingActionQueue.Entry>();
        PendingActionQueue.Enqueue(q, Msg(ContainerAction.RemoveItem, 0, saveId: 0), 1f, 128);
        PendingActionQueue.Enqueue(q, Msg(ContainerAction.RemoveItem, 0, x: 5f, saveId: 0), 1f, 128);
        PendingActionQueue.DropForContainer(q, 0, 1f, 0f, 2f);
        Assert.Single(q);
        Assert.Equal(5f, q[0].Msg.PosX);
    }

    [Fact]
    public void IsExpired_RespectsMaxAge()
    {
        var q = new List<PendingActionQueue.Entry>();
        PendingActionQueue.Enqueue(q, Msg(ContainerAction.TakeItem, 0), 10f, 128);
        Assert.False(PendingActionQueue.IsExpired(q[0], 39f, 30f));
        Assert.True(PendingActionQueue.IsExpired(q[0], 41f, 30f));
    }
}
