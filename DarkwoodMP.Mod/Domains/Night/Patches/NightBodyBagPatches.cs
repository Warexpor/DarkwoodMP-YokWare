using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// A player who dies at night lies where they fell until morning, and that body is what the
    /// others loot (<see cref="Players.PlayerCorpses"/> hides the bag under it). Vanilla's bag is
    /// a day-death rule: it drops only when the backpack holds more than one item, takes a random
    /// half of the backpack and never the hotbar, because the player gets up at home with the
    /// rest. A night-dead player gets up nowhere, so a body often had no bag at all (few items,
    /// or all of them on the hotbar) and could not be looted. For such a death the bag always
    /// drops and holds everything the player carried, backpack and hotbar.
    /// </summary>
    internal static class NightBodyBag
    {
        internal static bool Dropped; // process-scoped: cleared at the death coroutine's bag step

        /// <summary>This machine's player is down for the night with a body on the ground.</summary>
        internal static bool Applies()
            => NetGuard.Connected(out _)
               && DeathStateTracker.LocalNightDeath && DeathStateTracker.LocalDiedInNightWindow
               && !FinalDreamsceneManager.IsActive;

        internal static int Carried(Player p)
            => (p.Inventory != null ? p.Inventory.getAllItems().Count : 0)
               + (p.Hotbar != null ? p.Hotbar.getAllItems().Count : 0);

        /// <summary>Everything vanilla left on the player goes into the bag it just dropped.</summary>
        internal static void MoveRest(Player p, DeathDrop drop)
        {
            Inventory bag = drop != null ? drop.GetComponent<Inventory>() : null;
            if (bag == null || !p.dropInventoryOnDeath)
                return;
            int moved = Move(p.Inventory, bag) + Move(p.Hotbar, bag);
            if (moved == 0)
                return;
            // The hand is empty now, as vanilla's own death sequence leaves it a moment later.
            p.Hotbar.selectSlot(0, noiseless: true, force: true);
            bag.checkForActiveSwitches(force: true);
            ModRuntime.LegacyInfo($"[Death] night body: {moved} more item(s) into the bag (the whole kit)");
        }

        private static int Move(Inventory from, Inventory bag)
        {
            if (from == null)
                return 0;
            from.deactivateSwitches("", all: true);
            List<InvItemClass> items = from.getAllItems();
            for (int i = 0; i < items.Count; i++)
            {
                InvItemClass it = items[i];
                bag.addSlot();
                bag.getNextFreeSlot().createItem(it, ContainerSyncHelpers.EffectiveItemAmount(it));
                it.slot.removeItem();
            }
            return items.Count;
        }
    }

    /// <summary>
    /// Runs at the bag and character-state steps of the native death coroutine. Reoccurring
    /// Nightmare's skill-menu callback is empty and Mono can inline it.
    /// </summary>
    [HarmonyPatch]
    public static class NightBodyAlwaysDropsPatch
    {
        private static MethodBase TargetMethod()
            => AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(Player), "onDeath"));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo menuDeath = AccessTools.Method(typeof(SkillsMenu), "onPlayerDeath");
            MethodInfo gainSaturation = AccessTools.Method(typeof(Player), nameof(Player.gainSaturation), new[] { typeof(float) });
            int afterBag = code.FindIndex(op => op.Calls(menuDeath));
            int saturation = code.FindIndex(op => op.Calls(gainSaturation));
            if (afterBag < 0 || saturation <= afterBag
                || code.FindLastIndex(op => op.Calls(menuDeath)) != afterBag
                || code.FindLastIndex(op => op.Calls(gainSaturation)) != saturation)
                throw new InvalidOperationException("Death bag and character steps did not match the game's death coroutine.");

            code.Insert(saturation + 1, new CodeInstruction(OpCodes.Call,
                AccessTools.Method(typeof(NightBodyAlwaysDropsPatch), nameof(SendNightDeathCharacter))));
            code.Insert(afterBag, new CodeInstruction(OpCodes.Call,
                AccessTools.Method(typeof(NightBodyAlwaysDropsPatch), nameof(DropMissingBag))).MoveLabelsFrom(code[afterBag]));
            return code;
        }

        private static void DropMissingBag()
        {
            bool dropped = NightBodyBag.Dropped;
            NightBodyBag.Dropped = false;
            Player p = Player.Instance;
            if (!dropped && p != null && NightBodyBag.Applies() && NightBodyBag.Carried(p) > 0)
            {
                p.dropBody(DeathStateTracker.LocalDeathPosition);
                NightBodyBag.Dropped = false;
            }
            DeathStateTracker.OnLocalNightDeathBagStepDone();
        }

        /// <summary>
        /// A rejoin before morning gets the character after the bag, life and saturation updates.
        /// </summary>
        private static void SendNightDeathCharacter()
        {
            if (!(ModRuntime.Network is LanNetworkManager net) || net.Role != NetworkRole.Client || !net.IsConnected
                || !DeathStateTracker.LocalNightDeath || FinalDreamsceneManager.IsActive)
                return;
            net.SaveHandlers.SendNightDeathCharacter();
        }
    }
}
