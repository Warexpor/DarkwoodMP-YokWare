using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;

namespace DWMPHorde.Patches
{
    [HarmonyPatch(typeof(Player), nameof(Player.checkFrameTrigger))]
    internal static class NightmareDoorReinforcementPatch
    {
        // The overhaul uses a serialized value outside the vanilla Door.Type enum.
        internal const Door.Type ReinforcedDoor = (Door.Type)200;
        internal const int ReinforcedHealth = 100;
        internal const int ReinforcedBaseHealth = 102;

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(string eventInfo, out Door __state)
        {
            __state = null;
            if (eventInfo != "HammerWork" || !NetGuard.Connected(out _))
                return;
            var menu = Singleton<ConstructionMenu>.Instance;
            if (menu == null || menu.selectedObject == null
                || (menu.currentConstruction?.requirements?.Count ?? 0) <= 2)
                return;
            Door door = Door.getDoorScript(menu.selectedObject);
            if (door != null && door.type != ReinforcedDoor && !PersonalPads.Contains(door.transform))
                __state = door;
        }

        private static void Postfix(Door __state)
        {
            if (__state == null)
                return;
            if (__state.type == ReinforcedDoor)
            {
                BarricadeSyncHelpers.SendBarricadeEvent(__state.transform.position, 0, BarricadeAction.Reinforced,
                    __state.barricadeHealth, __state.playerBarricade, __state.health, reinforcedBaseHealth: __state.baseHealth);
            }
            else if (__state.baseHealth >= 101 && __state.baseHealth <= 105)
            {
                BarricadeSyncHelpers.SendBarricadeEvent(__state.transform.position, 0, BarricadeAction.Damaged,
                    __state.barricadeHealth, __state.playerBarricade, __state.health, reinforcedBaseHealth: __state.baseHealth);
            }
        }

        internal static int BaseHealthForWire(Door door)
            => InstalledGame.IsNightmare && (door.type == ReinforcedDoor || (door.baseHealth >= 101 && door.baseHealth <= 105))
                ? door.baseHealth : 0;
    }
}
