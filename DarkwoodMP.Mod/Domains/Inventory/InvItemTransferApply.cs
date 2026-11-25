namespace DWMPHorde.Sync
{
    /// <summary>
    /// Absolute durability + magazine ammo + shouldBeActive after peer createItem(…, 1f, …).
    /// createItem maps Amount→ammo for hasAmmo firearms; always overwrite ammo when
    /// hasAmmo so empty mags (Ammo=0 on wire) stay empty instead of Amount=1.
    /// Durability on the wire is absolute — assign even when 0 (broken item).
    /// shouldBeActive mirrors ClientStateBackup for flashlight on/off.
    /// </summary>
    internal static class InvItemTransferApply
    {
        internal static void ApplyMeta(InvItemClass item, float durability, int ammo, bool shouldBeActive)
        {
            if (InvItemClass.isNull(item))
                return;
            item.durability = durability;
            if (item.baseClass != null && item.baseClass.hasAmmo)
                item.ammo = ammo;
            item.shouldBeActive = shouldBeActive;
        }

        // v1.1g repurposes this field as a percentage for the mounted flashlight.
        internal static bool HasMountedFlashlight(InvItemClass item)
            => InstalledGame.IsNightmare && !InvItemClass.isNull(item) && item.baseClass.isFirearm
                && item.upgrades?.Exists(upgrade => upgrade != null && upgrade.name == "itemUpgrade_hardened") == true;

        internal static float MountedLightCharge(InvItemClass item)
            => HasMountedFlashlight(item) ? UnityEngine.Mathf.Clamp(item.timeDeactivated, 0f, 100f) : -1f;

        internal static void ApplyMountedLightCharge(InvItemClass item, float charge)
        {
            if (charge >= 0f && charge <= 100f && HasMountedFlashlight(item))
                item.timeDeactivated = charge;
        }
    }
}
