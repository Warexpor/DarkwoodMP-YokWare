using System;
using System.Linq;
using DWMPHorde;
using DWMPHorde.Networking;
using DWMPHorde.Spectator;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Suppresses skipDay during night-time first-death (only one player dead).
    /// When both players are dead at night, allows skipDay (=> morning advance).
    /// On suppression, enters spectator mode for the dead player.
    /// </summary>
    [HarmonyPatch(typeof(Controller), "skipDay")]
    public static class NightDeathSkipDayPatch
    {
        private static bool Prefix()
        {
            if (ModRuntime.Network == null || !ModRuntime.Network.IsConnected)
                return true;

            // Only the host calls skipDay — client always suppresses
            if (ModRuntime.Network.Role != NetworkRole.Host)
            {
                if (DeathStateTracker.LocalNightDeath)
                {
                    ModRuntime.LegacyInfo("[Death] Client suppressing skipDay (only host advances time)");
                    EnterNightDeathSpectator();
                }
                return false;
            }

            if (!DeathStateTracker.LocalNightDeath)
                return true;

            if (DeathStateTracker.PartyWipeDeclared)
            {
                ModRuntime.LegacyInfo("[Death] Party wipe — host suppressing skipDay (no morning)");
                return false;
            }

            if (DeathStateTracker.AllDeadAtNight)
            {
                if (DeathStateTracker.HasPendingDeathBags())
                {
                    ModRuntime.LegacyInfo("[Death] All dead at night — holding skipDay until death bags settle");
                    DeathStateTracker.TryResolveNightMorning("host skipDay deferred for bags");
                    return false;
                }
                ModRuntime.LegacyInfo("[Death] All dead at night — host allowing skipDay");
                return true;
            }

            ModRuntime.LegacyInfo("[Death] Partial night death — host suppressing skipDay, entering spectator");
            EnterNightDeathSpectator();
            return false;
        }

        internal static void EnterNightDeathSpectator()
        {
            if (DeathStateTracker.PreventSpectator)
            {
                ModRuntime.LegacyInfo("[Death] PreventSpectator flag set — skipping spectator entry");
                return;
            }
            if (DeathStateTracker.AllDeadAtNight || DeathStateTracker.PartyWipeDeclared || PartyWipeOutcome.IsRunning)
            {
                ModRuntime.LegacyInfo("[Death] All dead or party wipe — skipping spectator");
                return;
            }

            Player player = Player.Instance;
            if (player == null) return;

            var net = ModRuntime.Network;
            if (net == null) return;

            // Prefer living remotes out in the night over one inside a dream (its body is on the
            // far-off dream pad), then a stable order by PlayerId (3+ cycling via F4).
            Transform followTarget = net.GetAllProxies()
                .Where(p => p != null && p.GetComponent<CharBase>()?.alive != false)
                .OrderBy(p => DWMPHorde.Sync.DreamSyncManager.IsRemoteInDream(p.PlayerId) ? 1 : 0)
                .ThenBy(p => p.PlayerId)
                .Select(p => p.transform)
                .FirstOrDefault();

            if (followTarget == null)
            {
                // Everyone else is already dead/gone — do NOT wipe LocalNightDeath;
                // host TryResolveNightMorning (or AllDeadTrigger) will advance day.
                ModRuntime.Log?.LogWarning(
                    "[Death] No living remote for spectator — holding night-death state for morning");
                return;
            }

            SpectatorModeController.EnsureExists();
            var spec = SpectatorModeController.Instance;
            if (spec != null)
            {
                // The fast path may already follow this exact target: re-entering
                // flickers the camera for no reason, so just stay on it.
                if (spec.IsSpectating && spec.FollowTarget == followTarget)
                {
                    DeathStateTracker.LocalBagSynced = true;
                    return;
                }
                spec.ForceEnter(followTarget);
            }

            DeathStateTracker.LocalBagSynced = true;
        }

        /// <summary>
        /// Vanilla's death coroutine stares at black for seconds (fade, waits, bag step,
        /// revive) before <c>skipDay</c> hands a partial night death to the spectator.
        /// When others are alive, enter ~45 frames after the death instead and clear the
        /// fade at once: the coroutine keeps running its surgery (bag, revive, save and
        /// biome holds) underneath, and the <c>skipDay</c> handoff stays as the slow-path
        /// backstop. Scheduled for every owned death, shared-rewrite ones included: the
        /// wipe is only known at the morning edge, so an eligible death with a living mate
        /// would otherwise stare at black until then. Fire-time guards abort when the fast
        /// path makes no sense (all dead, nobody alive to follow, already watching).
        /// Called from the host and client <c>Player.onDeath</c> Prefixes after the
        /// epilogue and dream guards.
        /// </summary>
        internal static void TryScheduleFastSpectator()
        {
            var net = ModRuntime.Network;
            if (net == null || !net.IsConnected)
                return;
            if (!DeathStateTracker.LocalNightDeath || DeathStateTracker.PreventSpectator)
                return;
            if (DeathStateTracker.AllDeadAtNight || DeathStateTracker.PartyWipeDeclared || PartyWipeOutcome.IsRunning)
                return;
            Controller ctrl = Singleton<Controller>.Instance;
            if (ctrl == null)
                return;
            ModRuntime.LegacyInfo("[Death] fast spectator scheduled (45 frames)");
            ctrl.waitFramesAndRun(() =>
            {
                if (ModRuntime.Network == null || !ModRuntime.Network.IsConnected)
                    return;
                if (!DeathStateTracker.LocalNightDeath || DeathStateTracker.PreventSpectator)
                    return;
                if (DeathStateTracker.AllDeadAtNight || DeathStateTracker.PartyWipeDeclared || PartyWipeOutcome.IsRunning)
                    return;
                var spec = SpectatorModeController.Instance;
                if (spec != null && spec.IsSpectating)
                    return;
                EnterNightDeathSpectator();
                spec = SpectatorModeController.Instance;
                var ui = Singleton<UI>.Instance;
                if (spec != null && spec.IsSpectating && ui != null)
                {
                    ui.tweenBlackScreenTop(new Color(0f, 0f, 0f, 0f), 0.5f);
                    ModRuntime.LegacyInfo("[Death] fast spectator entry — black cleared");
                }
            }, 45);
        }
    }

    /// <summary>
    /// Suppresses SaveManager.Save() during night-time first-death,
    /// so the death state isn't persisted until both players die.
    /// </summary>
    [HarmonyPatch(typeof(SaveManager), "Save")]
    public static class NightDeathSavePatch
    {
        internal static bool IsLocalNightDeathStarting()
        {
            Player player = Player.Instance;
            return player != null && player.health <= 0f && (player.alive || player.dying)
                && !player.inEpilogue && !SeparateDream.LocalActive && !FinalDreamsceneManager.IsActive
                && DeathStateTracker.IsNightDeathWindow();
        }

        /// <summary>
        /// True while a connected peer's Save must not persist (first night death, party wipe,
        /// night-dead client). <see cref="SaveSyncPatch"/> reads the same answer: a Prefix
        /// returning false does not stop that Postfix, and without this it fanned a SaveSync
        /// out to every peer so they persisted the first death anyway.
        /// </summary>
        internal static bool IsHeld()
        {
            if (ModRuntime.Network == null || !ModRuntime.Network.IsConnected)
                return false;
            if (!DeathStateTracker.LocalNightDeath)
                return IsLocalNightDeathStarting()
                    || (ModRuntime.Network.Role == NetworkRole.Host
                        && DeathStateTracker.IsSuppressingTrailingAllDeadSave());
            if (ModRuntime.Network.Role != NetworkRole.Host)
                return true;
            return DeathStateTracker.PartyWipeDeclared || !DeathStateTracker.AllDeadAtNight
                || DeathStateTracker.HasPendingDeathBags();
        }

        [HarmonyPriority(Priority.Last)]
        private static bool Prefix()
        {
            if (!IsHeld())
                return true;

            ModRuntime.LegacyInfo("[Death] Save held for a local night death");
            return false;
        }
    }

    /// <summary>
    /// Vanilla's death sequence names the biome the player wakes up in (Player.onDeath, right
    /// before its Save). A player down until morning wakes up nowhere yet: the name ("DRY MEADOW")
    /// came up over the dead player's screen as they started spectating.
    /// </summary>
    [HarmonyPatch(typeof(Core), "displayBiomeMessage")]
    public static class NightDeathBiomeMessagePatch
    {
        private static bool Prefix()
        {
            if (ModRuntime.Network == null || !ModRuntime.Network.IsConnected)
                return true;
            return !DeathStateTracker.LocalNightDeath;
        }
    }

    /// <summary>
    /// Postfix on onDeath: if the local player died at night and both are now dead,
    /// notify the remote that morning should advance. If only the remote died,
    /// mark the state and trigger bag spawn.
    /// </summary>
    [HarmonyPatch(typeof(Player), "onDeath")]
    public static class NightDeathOnDeathPatch
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Player __instance)
        {
            if (ModRuntime.Network == null || !ModRuntime.Network.IsConnected)
                return;

            var net = ModRuntime.Network;
            if (net == null) return;

            // Only the host decides when to end the night — clients with wrong
            // TotalRemoteCount (only count host peer) could send a false trigger.
            if (net.Role != NetworkRole.Host) return;

            DeathStateTracker.TryResolveNightMorning("host local onDeath");
        }
    }

    /// <summary>
    /// Vanilla <c>Player.die</c> stops the pre-dawn sting (<c>endOfNight_pre</c>) the
    /// moment anyone dies. In co-op the night goes on for the living while the dead
    /// spectate until morning, so dying during the cue robbed the dead of the
    /// "morning is coming" sound. While connected on a hard night that has not
    /// reached morning, let it ring on.
    /// </summary>
    [HarmonyPatch(typeof(AudioController), nameof(AudioController.Stop), new Type[] { typeof(string), typeof(float) })]
    public static class NightDeathCueStopPatch
    {
        private static bool Prefix(string audioID, float fadeOutLength)
        {
            if (!string.Equals(audioID, "endOfNight_pre", StringComparison.Ordinal))
                return true;
            if (ModRuntime.Network == null || !ModRuntime.Network.IsConnected)
                return true;
            Controller ctrl = Singleton<Controller>.Instance;
            if (ctrl == null || !ctrl.isHardNight || ctrl.isAfterNight)
                return true;
            return false;
        }
    }
}
