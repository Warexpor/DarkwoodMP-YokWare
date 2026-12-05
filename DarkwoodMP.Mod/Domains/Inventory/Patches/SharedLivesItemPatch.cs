using DWMPHorde.Logging;
using DWMPHorde.Networking;
using HarmonyLib;
using LiteNetLib;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Shared lives: a life-granting item used by anyone refills the party pool.
    /// Vanilla applies <c>lifes++</c> locally; the host folds it into the shared pool
    /// once (a client reports its use, the host applies it) and the pool broadcast
    /// converges everyone. Without the pool the vanilla effect is untouched.
    /// </summary>
    [HarmonyPatch(typeof(InvItemClass), nameof(InvItemClass.use))]
    internal static class SharedLifeUsePatch
    {
        private struct State
        {
            public int LifesBefore;
            public bool GivesLife;
        }

        private static void Prefix(InvItemClass __instance, out State __state)
        {
            __state = default;
            Player player = Player.Instance;
            __state.LifesBefore = player != null ? player.lifes : int.MinValue;
            try
            {
                __state.GivesLife = __instance != null && __instance.baseClass != null
                    && __instance.baseClass.givesLife;
            }
            catch (System.Exception ex)
            {
                ModLog.Swallowed(ex);
            }
        }

        private static void Postfix(InvItemClass __instance, State __state)
        {
            if (!SharedLives.Active || !__state.GivesLife)
                return;
            Player player = Player.Instance;
            if (player == null || player.lifes != __state.LifesBefore + 1)
                return;
            var net = ModRuntime.Network;
            if (net == null || !net.IsConnected)
                return;
            if (net.Role == NetworkRole.Host)
            {
                SharedLives.AddLife();
                return;
            }
            net.Send(NetMessageType.LifeItemUsed, w => new LifeItemUsedMessage().Serialize(w),
                DeliveryMethod.ReliableOrdered);
        }
    }
}
