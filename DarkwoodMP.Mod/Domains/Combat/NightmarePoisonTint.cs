using DWMPHorde.Networking;
using DWMPHorde.Patches;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde
{
    internal sealed class NightmarePoisonTint : MonoBehaviour
    {
        internal bool Active;

        internal static void Apply(Character creature, bool active)
        {
            if (!InstalledGame.IsNightmare)
                return;
            var tint = creature.GetComponent<NightmarePoisonTint>();
            if (tint == null && !active)
                return;
            if (tint == null)
                tint = creature.gameObject.AddComponent<NightmarePoisonTint>();
            if (tint.Active == active)
                return;
            tint.Active = active;
            HealthBarRefresh.IfShowing(creature.gameObject);
        }
    }

    [HarmonyPatch(typeof(EnemyHealthBar), nameof(EnemyHealthBar.show), typeof(Character), typeof(bool))]
    internal static class NightmarePoisonHealthBarPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Postfix(EnemyHealthBar __instance, Character __0, ref Color ___destColor)
        {
            if (__0 == null || __instance.currentObj != __0.gameObject)
                return;
            if (ClientWorldHelper.IsClient && __0.GetComponent<NightmarePoisonTint>()?.Active == true)
                ___destColor = new Color(0.2f, 1f, 0.4f, 1f);
            else if (IsElectrician(__0.gameObject))
                ___destColor = new Color(0.2f, 0.6f, 1f, 1f);
        }

        internal static bool IsElectrician(GameObject go)
            => go != null && go.name.IndexOf("Electrician", System.StringComparison.OrdinalIgnoreCase) >= 0;
    }

    [HarmonyPatch(typeof(EnemyHealthBar), nameof(EnemyHealthBar.show), typeof(GameObject), typeof(bool))]
    internal static class NightmarePoisonHealthBarObjectPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Postfix(EnemyHealthBar __instance, GameObject __0, ref Color ___destColor)
        {
            if (__0 == null || __instance.currentObj != __0)
                return;
            if (ClientWorldHelper.IsClient && __0.GetComponent<NightmarePoisonTint>()?.Active == true)
                ___destColor = new Color(0.2f, 1f, 0.4f, 1f);
            else if (NightmarePoisonHealthBarPatch.IsElectrician(__0))
                ___destColor = new Color(0.2f, 0.6f, 1f, 1f);
        }
    }
}
