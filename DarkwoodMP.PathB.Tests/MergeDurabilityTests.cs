using DWMPHorde.Sync;
using Xunit;

namespace DarkwoodMP.PathB.Tests;

/// <summary>
/// Container merge durability: the wire merge blends the added stack's durability over
/// the host slot (vanilla weighted average), so a pre-merged whole-stack value sent as
/// the added durability blends twice. The client inverts the blend before sending.
/// </summary>
public class MergeDurabilityTests
{
    [Fact]
    public void AddedStackDurability_InvertsVanillaBlend()
    {
        // Host slot 5 @ 100, client merges 3 @ 80 -> vanilla whole-stack 92.5.
        float after = (5f * 100f + 3f * 80f) / 8f;
        float added = StackDurability.AddedStackDurability(5, 100f, 8, after);
        Assert.Equal(80f, added, 3);
        // Host re-blends: must recover the merged value exactly.
        float reblended = (5f * 100f + added * 3f) / 8f;
        Assert.Equal(after, reblended, 4);
    }

    [Fact]
    public void AddedStackDurability_PartialMoveRecoversSourceDurability()
    {
        // Source stack 10 @ 60, 4 moved onto 6 @ 100.
        float after = (6f * 100f + 4f * 60f) / 10f;
        float added = StackDurability.AddedStackDurability(6, 100f, 10, after);
        Assert.Equal(60f, added, 3);
    }

    [Fact]
    public void AddedStackDurability_DegenerateInputFallsBackToAfter()
    {
        Assert.Equal(50f, StackDurability.AddedStackDurability(5, 100f, 5, 50f));
        Assert.Equal(50f, StackDurability.AddedStackDurability(0, 100f, 0, 50f));
    }
}
