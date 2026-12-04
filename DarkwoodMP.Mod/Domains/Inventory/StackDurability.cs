namespace DWMPHorde.Sync
{
    /// <summary>
    /// Pure container-merge durability math (no game types, unit-testable): the wire merge
    /// blends the added stack's durability over the host slot (vanilla weighted average,
    /// <c>InvItemClass.getStackedDurability</c>). A client that already merged locally
    /// holds the post-merge whole-stack value; sending it as the added stack's own
    /// durability blends twice on the host and the value drifts every merge.
    /// </summary>
    internal static class StackDurability
    {
        /// <summary>
        /// The added stack's own durability behind a merged stack, inverting vanilla's
        /// weighted average: <paramref name="afterDurability"/> is the post-merge
        /// whole-stack value over <paramref name="beforeAmount"/> + added. Sending this
        /// recovers the merged value exactly when the host slot still holds the before state.
        /// </summary>
        internal static float AddedStackDurability(int beforeAmount, float beforeDurability, int afterAmount, float afterDurability)
        {
            int added = afterAmount - beforeAmount;
            if (added <= 0 || beforeAmount < 0)
                return afterDurability;
            return (afterDurability * afterAmount - beforeDurability * beforeAmount) / added;
        }
    }
}
