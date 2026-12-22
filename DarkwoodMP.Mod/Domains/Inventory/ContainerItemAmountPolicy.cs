using System;

namespace DWMPHorde.Sync
{
    /// <summary>
    /// Pure rules for container item amounts and horizontal container matching.
    /// Vanilla <c>InvItemClass.SaveState.loadValues</c> writes <c>ammo</c> on firearms
    /// (<c>baseClass.hasAmmo</c>) and leaves <c>amount == 0</c>, whereas live
    /// <c>InvSlot.createItem</c> clamps non-stackables to <c>1</c>. Normalizing non-stackable
    /// items to <c>1</c> keeps host validation, diffs, snapshots, and removals aligned.
    /// </summary>
    internal static class ContainerItemAmountPolicy
    {
        /// <summary>
        /// Effective slot count for a non-null item. Non-stackable items always count as 1 even
        /// when loaded from a save with <c>amount == 0</c>.
        /// </summary>
        internal static int NormalizeAmount(int rawAmount, bool stackable)
        {
            if (!stackable)
                return 1;
            return rawAmount > 0 ? rawAmount : 1;
        }

        /// <summary>
        /// Whether a container remove/take clears the whole slot instead of partially decrementing it.
        /// Non-stackable items are always removed whole.
        /// </summary>
        internal static bool ShouldClearWholeSlot(int removeAmount, int slotRawAmount, bool stackable)
        {
            if (!stackable)
                return true;
            return removeAmount >= NormalizeAmount(slotRawAmount, stackable: true);
        }

        /// <summary>
        /// Host validation for a client container take/remove amount against the host's slot.
        /// </summary>
        internal static bool IsTakeAmountValid(int requestedAmount, int slotRawAmount, bool stackable, out string reason)
        {
            if (requestedAmount <= 0)
            {
                reason = "bad amount";
                return false;
            }
            int effectiveSlot = NormalizeAmount(slotRawAmount, stackable);
            if (requestedAmount > effectiveSlot)
            {
                reason = $"amount {requestedAmount} > slot {effectiveSlot}";
                return false;
            }
            reason = null;
            return true;
        }

        /// <summary>
        /// Horizontal (XZ) candidate tie-breaking for container lookup. Darkwood separates rooms,
        /// outside locations, and dream pads on XZ, while Y is top-down draw-layer height (broken
        /// furniture shifts ~56 units in Y from standing furniture at the same XZ spot).
        /// </summary>
        internal static bool IsBetterHorizontalCandidate(
            float dx, float dz, float dy, float maxHorizontalDist,
            ref float bestHorizontalSq, ref float bestAbsDy)
        {
            float xzSq = dx * dx + dz * dz;
            if (xzSq > maxHorizontalDist * maxHorizontalDist)
                return false;
            float absDy = Math.Abs(dy);
            const float TieEpsilonSq = 0.05f * 0.05f;
            if (xzSq + TieEpsilonSq < bestHorizontalSq
                || (Math.Abs(xzSq - bestHorizontalSq) <= TieEpsilonSq && absDy < bestAbsDy))
            {
                bestHorizontalSq = xzSq;
                bestAbsDy = absDy;
                return true;
            }
            return false;
        }
    }
}
