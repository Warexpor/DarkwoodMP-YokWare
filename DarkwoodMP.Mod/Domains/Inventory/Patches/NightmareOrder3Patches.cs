using System;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// ITEMS-10: Prevents clients from locally seeding RN Day-1 workbench starter stock
    /// inside Workbench.refresh while keeping bench3 light radius (640f) and slot expansion intact.
    /// </summary>
    [HarmonyPatch(typeof(Workbench), nameof(Workbench.refreshWorkbenchUpgrade))]
    internal static class NightmareWorkbenchSeedGuardPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(Workbench __instance)
        {
            if (!ClientWorldHelper.IsClient || __instance == null)
                return;
            Item item = __instance.GetComponent<Item>();
            if (item != null && item.health < 666)
                item.health = 666;
        }
    }

    /// <summary>
    /// ITEMS-20: Mirrors RN's Chapter 2 Tank chase interaction block on clients, since
    /// AI targeting runs on the host and Player.charactersAttackingMe is empty on clients.
    /// </summary>
    internal static class NightmareTankChaseGate
    {
        internal static bool LocalChasedByTank()
        {
            if (!ClientWorldHelper.IsClient || Core.currentProfile == null || Core.currentProfile.chapter != 2)
                return false;
            Player p = Player.Instance;
            if (p == null || !p.alive)
                return false;
            Vector3 myPos = p.transform.position;
            Character[] all;
            int count = CharacterTracker.CopyAll(out all);
            for (int i = 0; i < count; i++)
            {
                Character c = all[i];
                if (c != null && c.alive && c.gameObject.activeInHierarchy
                    && c.gameObject.name.IndexOf("Tank", StringComparison.OrdinalIgnoreCase) >= 0
                    && Core.trueDistance(myPos, c.transform.position) <= 900f)
                    return true;
            }
            return false;
        }

        internal static void ShowTooDangerous()
        {
            Player p = Player.Instance;
            if (p == null)
                return;
            LanguageCode lang = Language.CurrentLanguage();
            string msg = lang == LanguageCode.ES ? "Es demasiado peligroso ahora."
                : lang == LanguageCode.RU ? "Сейчас слишком опасно."
                : lang == LanguageCode.PL ? "Teraz jest zbyt niebezpiecznie."
                : lang == LanguageCode.DE ? "Es ist jetzt zu gefährlich."
                : lang == LanguageCode.ZH ? "现在太危险了。"
                : "It's too dangerous right now.";
            p.displayMessage(msg);
        }
    }

    [HarmonyPatch(typeof(ItemMenu), nameof(ItemMenu.initialize))]
    internal static class NightmareItemMenuTankGatePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix()
        {
            if (!NightmareTankChaseGate.LocalChasedByTank())
                return true;
            NightmareTankChaseGate.ShowTooDangerous();
            return false;
        }
    }

    [HarmonyPatch(typeof(Examinable), nameof(Examinable.examine))]
    internal static class NightmareExaminableTankGatePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix()
        {
            if (!NightmareTankChaseGate.LocalChasedByTank())
                return true;
            NightmareTankChaseGate.ShowTooDangerous();
            return false;
        }
    }
}
