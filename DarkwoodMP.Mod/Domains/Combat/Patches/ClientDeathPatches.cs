using System.Collections;
using System.Collections.Generic;
using DWMPHorde.Harmony;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Intercepts Player.onDeath on the client: notifies host, tracks
    /// night/day death state, redirects Final Dreamscene deaths to
    /// the dream manager instead of vanilla death handling, and rewrites a
    /// permadeath-eligible death to the shared death (<see cref="SharedPermadeathDeath"/>).
    /// </summary>
    [HarmonyPatch(typeof(Player), "onDeath")]
    public static class ClientDeathPatch
    {
        [HarmonyPriority(Priority.Last)]
        private static bool Prefix(Player __instance, ref IEnumerator __result)
        {
            if (SharedPermadeathDeath.Bypass)
                return true;
            if (ModRuntime.Network == null || ModRuntime.Network.Role != NetworkRole.Client)
                return true;
            if (!ModRuntime.Network.IsConnected)
                return true;

            // Epilogue crawl / camera pan: vanilla only. Do not Send PlayerDied or
            // DeathStateTracker — living peers outside the ending must not get day/night death.
            if (__instance != null && __instance.inEpilogue)
            {
                ModRuntime.LegacyInfo(
                    "[Death] Client epilogue death — vanilla crawl/cam (no PlayerDied fan-out)");
                return true;
            }

            // A solo dream is this player's own copy: dying there ends it for this player alone,
            // as in single player (its end is this player's own exit, DreamExit.LocalSoloEnd).
            if (SeparateDream.LocalActive)
            {
                ModRuntime.LegacyInfo("[Death] Client died in its own copy of a solo dream — vanilla dream death");
                return true;
            }

            // Shared dream death: skip bag/respawn — but never steal epilogue crawl/cam path.
            // onDeath is IEnumerator; StartCoroutine(null) if Prefix returns false without __result.
            if (FinalDreamsceneManager.IsActive)
            {
                // onDeath re-fires while spectating; manager is one-shot — stay silent.
                if (FinalDreamsceneManager.IsLocalDead)
                {
                    __result = HarmonyCoroutineUtil.Empty();
                    return false;
                }
                ModRuntime.LegacyInfo("[Death] Client died during dream session — handling dream death");
                FinalDreamsceneManager.OnLocalDeathInDream();
                __result = HarmonyCoroutineUtil.Empty();
                return false;
            }

            var net = ModRuntime.Network;
            if (net == null) return true;

            Vector3 pos = __instance._transform.position;
            // Shared lives: one pool for the party. This death dips it for everyone;
            // hitting zero ends the run for both on the spot instead of spectating out.
            bool permadeathEligible = SharedLives.Active
                ? SharedLives.Pool <= 1
                : SharedPermadeathDeath.IsPermadeathEligible(__instance);
            // A one-life death keeps the player down until morning at any hour.
            bool isNight = DeathStateTracker.IsDownUntilMorning(permadeathEligible, sharedDeath: true);

            ModRuntime.LegacyInfo($"[Death] Client died at {pos}, isNight={isNight}");

            // A night body's bag holds the whole kit and drops for a single item too (NightBodyBag).
            bool hasItems = DeathStateTracker.IsNightDeathWindow()
                ? NightBodyBag.Carried(__instance) > 0
                : __instance.Inventory != null && __instance.Inventory.getAllItems().Count > 1;
            Location home = DeathStateTracker.HomeLocation(__instance);
            Vector3 homeSpawn = home != null ? home.playerSpawn.transform.position : Vector3.zero;

            net.Send(NetMessageType.PlayerDied,
                w => new PlayerDiedMessage
                {
                    PosX = pos.x,
                    PosY = pos.y,
                    PosZ = pos.z,
                    IsNight = isNight,
                    HasDropBag = hasItems,
                    PermadeathEligible = permadeathEligible,
                    HasHome = home != null,
                    HomeX = homeSpawn.x, HomeY = homeSpawn.y, HomeZ = homeSpawn.z
                }.Serialize(w),
                DeliveryMethod.ReliableOrdered);

            // Turn off light on remote proxy — player died, torch/flashlight goes out
            net.Send(NetMessageType.PlayerLightState,
                w => new PlayerLightStateMessage { LightOn = false }.Serialize(w),
                DeliveryMethod.ReliableOrdered);

            NightmareChomperChaseMusic.ClearLocal();
            LevelingMenuLayoutStabilizer.CleanupOnLocalDeath(net);

            if (isNight)
            {
                DeathStateTracker.OnLocalNightDeath(pos, permadeathEligible);
            }
            else
            {
                DeathStateTracker.OnLocalDayDeath();
            }

            // Fast spectator even when the shared rewrite owns the death: the wipe is only
            // known at the morning edge, and a living mate means black screen until then.
            // Fire-time guards still abort (all dead, no living target, already watching).
            NightDeathSkipDayPatch.TryScheduleFastSpectator();
            IEnumerator shared = SharedPermadeathDeath.TryRewrite(__instance, connected: true, eligible: permadeathEligible);
            if (shared != null)
            {
                __result = shared;
                return false;
            }

            return true;
        }
    }

    /// <summary>Puts the real difficulty back before a death Save writes the profile.</summary>
    internal static class ClientPermadeathSaveGuard
    {
        private static bool _armed;
        private static GameProfile.Difficulty _saved;

        internal static void Arm(GameProfile.Difficulty saved)
        {
            _saved = saved;
            _armed = true;
        }

        /// <summary>Session end: put the real difficulty back and disarm.</summary>
        internal static void Reset()
        {
            if (!_armed) return;
            _armed = false;
            if (Core.currentProfile != null)
                Core.currentProfile.difficulty = _saved;
        }

        internal static void RestoreIfArmed()
        {
            if (!_armed) return;
            _armed = false;
            if (Core.currentProfile != null)
                Core.currentProfile.difficulty = _saved;
        }

        [HarmonyPatch(typeof(SaveManager), "Save")]
        public static class RestoreDifficultyBeforeSave
        {
            [HarmonyPriority(Priority.First)]
            private static void Prefix(out bool __state)
            {
                // A Save that lands inside the shared death's body (the host's coordinated Save
                // during its 2.5 s fade): the profile is written with the real difficulty, and
                // the body gets its normal one back after. Left on hard, vanilla's last-life
                // check ran for this player alone and ended its run.
                __state = _armed && SharedPermadeathDeath.BodyRunning;
                RestoreIfArmed();
            }

            [HarmonyPriority(Priority.Last)]
            private static void Postfix(bool __state)
            {
                if (!__state || !SharedPermadeathDeath.BodyRunning || Core.currentProfile == null)
                    return;
                Arm(Core.currentProfile.difficulty);
                Core.currentProfile.difficulty = GameProfile.Difficulty.normal;
            }
        }
    }
}
