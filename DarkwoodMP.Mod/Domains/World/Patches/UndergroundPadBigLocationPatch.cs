using DWMPHorde.Sync;
using HarmonyLib;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Vanilla underground outside-location scenes (notably <c>outside_bunker_underground_02</c>,
    /// whose root BoxCollider spans only X [-2750, +2750] while the west rubble sits at -3504..-3822)
    /// let the player walk past the root trigger box, causing <c>WhereAmI.checkWhereAmI</c> to clear
    /// <c>location</c> to null. In solo play vanilla freezes the clock inside outside locations so
    /// <c>Controller.updateAmbientLight</c> never runs there; in co-op a teammate on the overworld
    /// keeps the shared clock ticking, so <c>updateAmbientLight</c> sees <c>bigLocation == null</c>
    /// and floods unmasked tunnel edges with daytime ambient light (and <c>RandomWorldSounds</c>
    /// plays overworld forest noises underground). Falling back to the active underground pad while
    /// still inside its pad slot keeps ambient, stingers, and walkie underground checks consistent
    /// across both vanilla and Reoccurring Nightmare.
    /// </summary>
    [HarmonyPatch(typeof(WhereAmI), nameof(WhereAmI.bigLocation), MethodType.Getter)]
    public static class UndergroundPadBigLocationPatch
    {
        private static void Postfix(WhereAmI __instance, ref Location __result)
        {
            if (__result != null || __instance == null)
                return;
            Player local = Player.Instance;
            if (local == null || !ReferenceEquals(__instance, local.whereAmI))
                return;
            OutsideLocations ol = Singleton<OutsideLocations>.Instance;
            if (ol == null || !ol.playerInOutsideLocation || ol.loading || ol.returningToWorld
                || string.IsNullOrEmpty(ol.currentLocationName) || ol.spawnedLocations == null)
                return;
            Dreams dreams = Singleton<Dreams>.Instance;
            bool isDreaming = dreams != null && dreams.dreaming;
            if (!ol.spawnedLocations.TryGetValue(ol.currentLocationName, out Location pad)
                || pad == null || !pad.isUnderground || !pad.gameObject.activeInHierarchy)
                return;
            bool withinSlot = DreamSyncManager.IsInPadSlot(pad.transform, __instance.transform.position);
            if (!CoopWorldPresencePolicy.ShouldFallbackToUndergroundPad(
                    hasResolvedBigLocation: false,
                    isLocalPlayerWhereAmI: true,
                    isDreaming: isDreaming,
                    playerInOutsideLocation: ol.playerInOutsideLocation,
                    outsideLoading: ol.loading,
                    outsideReturningToWorld: ol.returningToWorld,
                    hasActiveUndergroundPad: true,
                    withinPadSlot: withinSlot))
                return;
            __result = pad;
        }
    }
}
