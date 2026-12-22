using System.Collections.Generic;
using DWMPHorde;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Postfix on Player.dropBody().
    /// Captures the bag created by vanilla and adds the night body's remaining gear before syncing it.
    /// </summary>
    [HarmonyPatch(typeof(Player), "dropBody", new[] { typeof(Vector3) })]
    public static class DeathBagDropSyncPatch
    {
        private static void Prefix(out HashSet<int> __state)
        {
            __state = null;
            if (!NetGuard.Connected(out _))
                return;

            // Remember every DeathDrop currently in the scene (whether under Core.ItemContainer,
            // at scene root on a save-loaded client with no ItemContainer, or inactive) so
            // FindNewBag's scene fallback cannot confuse a pre-existing root bag with the new one.
            // Uses the live registries, never a scene scan: a full FindObjectsOfType here cost
            // 35-50 ms on every death.
            __state = new HashSet<int>();
            if (Core.ItemContainer != null)
            {
                Transform root = Core.ItemContainer.transform;
                for (int i = 0; i < root.childCount; i++)
                {
                    DeathDrop bag = root.GetChild(i).GetComponent<DeathDrop>();
                    if (bag != null)
                        __state.Add(bag.GetInstanceID());
                }
            }
            foreach (DeathDrop live in Players.DeathBagRegistry.Live)
            {
                if (live != null)
                    __state.Add(live.GetInstanceID());
            }
            foreach (DeathDrop known in WorldQueryHelper.GetCachedSceneComponents<DeathDrop>())
            {
                if (known != null)
                    __state.Add(known.GetInstanceID());
            }
        }

        private static void Postfix(Player __instance, HashSet<int> __state, bool __runOriginal)
        {
            if (!__runOriginal || __state == null || !NetGuard.Connected(out var net))
                return;

            // Vanilla fills the new bag and creates its map marker before dropBody returns.
            DeathDrop deathDrop = FindNewBag(__state);
            if (deathDrop == null)
            {
                ModRuntime.LegacyInfo("[Death] dropBody: no new death bag found");
                return;
            }

            if (NightBodyBag.Applies())
            {
                NightBodyBag.Dropped = true;
                Players.PlayerCorpses.ClaimNewBag(deathDrop);
                NightBodyBag.MoveRest(__instance, deathDrop);
            }

            if (LanNetworkManager.IsApplyingRemoteState)
            {
                ModRuntime.LegacyInfo("[Death] death bag sync skipped under remote apply");
                return;
            }
            if (Sync.FinalDreamsceneManager.IsActive)
                return;
            bool inWater = __instance.inWater;
            string bagId = DeathBagNetworkId.GetOrAssignBagId(deathDrop.gameObject, inWater);
            net.RegisterDeathBag(bagId, deathDrop);
            net.StartCoroutine(SendNextFrame(net, deathDrop, bagId, inWater));
        }

        private static DeathDrop FindNewBag(HashSet<int> before)
        {
            if (Core.ItemContainer != null)
            {
                Transform root = Core.ItemContainer.transform;
                for (int i = 0; i < root.childCount; i++)
                {
                    DeathDrop bag = root.GetChild(i).GetComponent<DeathDrop>();
                    if (bag != null && !before.Contains(bag.GetInstanceID()))
                        return bag;
                }
            }
            // The live registry may not have the bag yet (its Start runs next frame).
            foreach (DeathDrop live in Players.DeathBagRegistry.Live)
            {
                if (live != null && !before.Contains(live.GetInstanceID()))
                    return live;
            }
            // Last resort, once per death: a bag parented outside ItemContainer (a client with
            // no ItemContainer) is found by registry first, then a scene scan.
            foreach (DeathDrop known in WorldQueryHelper.GetCachedSceneComponents<DeathDrop>())
            {
                if (known != null && !before.Contains(known.GetInstanceID()))
                    return known;
            }
            DeathDrop[] all = UnityEngine.Object.FindObjectsOfType<DeathDrop>(includeInactive: true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && !before.Contains(all[i].GetInstanceID()))
                    return all[i];
            }
            return null;
        }

        private static System.Collections.IEnumerator SendNextFrame(
            LanNetworkManager net, DeathDrop deathDrop, string bagId, bool inWater)
        {
            yield return null;
            if (net == null || !net.IsConnected || deathDrop == null)
            {
                ModRuntime.LegacyInfo(
                    $"[Death] death bag sync lost id={bagId} net={net != null} " +
                    $"connected={net != null && net.IsConnected} bag={deathDrop != null}");
                yield break;
            }
            if (net.IsDeathBagLooted(bagId))
                yield break;

            Inventory bagInv = deathDrop.GetComponent<Inventory>();
            if (bagInv == null) yield break;

            bagInv.removeWhenEmpty = true;

            var types = new List<string>();
            var amounts = new List<int>();
            var durabilities = new List<float>();
            var ammos = new List<int>();
            var recipes = new List<bool>();
            var upgrades = new List<string[]>();
            var actives = new List<bool>();
            var lightCharges = new List<float>();
            var nightmareExtras = new List<NightmareItemExtras>();

            foreach (InvSlot slot in bagInv.slots)
            {
                if (!InvItemClass.isNull(slot.invItem))
                {
                    // recipes share type "recipe" — wire craftable + IsRecipe.
                    bool isRecipe = slot.invItem.isRecipe;
                    types.Add(isRecipe ? slot.invItem.recipeFor : slot.invItem.type);
                    amounts.Add(ContainerSyncHelpers.EffectiveItemAmount(slot.invItem));
                    durabilities.Add(slot.invItem.durability);
                    ammos.Add(slot.invItem.ammo);
                    recipes.Add(isRecipe);
                    upgrades.Add(Sync.InvItemUpgradeWire.CollectNames(slot.invItem));
                    actives.Add(slot.invItem.shouldBeActive);
                    lightCharges.Add(Sync.InvItemTransferApply.MountedLightCharge(slot.invItem));
                    nightmareExtras.Add(Sync.InvItemTransferApply.CaptureExtras(slot.invItem));
                }
            }

            // Prefer ground-snapped transform pos so remote Y matches after getYPos.
            Vector3 bagPos = deathDrop.transform.position;

            ModRuntime.LegacyInfo($"[Death] Syncing death bag id={bagId} at {bagPos} with {types.Count} items");

            var msg = new DeathBagSpawnMessage
            {
                PosX = bagPos.x,
                PosY = bagPos.y,
                PosZ = bagPos.z,
                InWater = inWater,
                ExpAmount = deathDrop.expAmount,
                ItemCount = types.Count,
                ItemTypes = types.ToArray(),
                ItemAmounts = amounts.ToArray(),
                ItemDurabilities = durabilities.ToArray(),
                ItemAmmos = ammos.ToArray(),
                BagId = bagId,
                IsRecipe = recipes.ToArray(),
                ItemUpgrades = upgrades.ToArray(),
                ShouldBeActive = actives.ToArray(),
                MountedLightCharges = lightCharges.ToArray(),
                NightmareExtras = nightmareExtras.ToArray(),
                HasMarker = deathDrop.additionalMapMarker != null,
                MarkerX = deathDrop.additionalMapMarker != null ? deathDrop.additionalMapMarker.transform.position.x : 0f,
                MarkerY = deathDrop.additionalMapMarker != null ? deathDrop.additionalMapMarker.transform.position.y : 0f,
                MarkerZ = deathDrop.additionalMapMarker != null ? deathDrop.additionalMapMarker.transform.position.z : 0f
            };

            net.Broadcast(NetMessageType.DeathBagSpawn, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

    }
}
