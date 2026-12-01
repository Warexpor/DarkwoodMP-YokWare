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
    /// WORLD-04: Suppresses client-side RN startup RNG on Door.Start, Window.init, and Padlock.Start
    /// so clients do not independently add/remove barricades, locks, traps, or metal crate loot.
    /// Host owns the authoritative roll and replicates via door/lock/container state sync.
    /// </summary>
    [HarmonyPatch(typeof(Door), nameof(Door.init))]
    internal static class NightmareDoorStartupRngPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static float ClientRngGate(Door door, float min, float max)
            => ClientWorldHelper.IsClient && (door == null || !PersonalPads.Contains(door.transform))
                ? 1f : UnityEngine.Random.Range(min, max);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo rangeFloat = AccessTools.Method(typeof(UnityEngine.Random), nameof(UnityEngine.Random.Range),
                new[] { typeof(float), typeof(float) });
            MethodInfo gate = AccessTools.Method(typeof(NightmareDoorStartupRngPatch), nameof(ClientRngGate));
            // First float Random.Range in Door.Start is the top-level RN mutation gate (0.06f + num).
            int idx = code.FindIndex(op => op.Calls(rangeFloat));
            if (idx < 2 || code[idx - 2].opcode != OpCodes.Ldc_R4 || code[idx - 1].opcode != OpCodes.Ldc_R4)
                throw new InvalidOperationException("Nightmare Door.Start expected top-level Random.Range(float,float) gate");
            // Insert Ldarg_0 before the two float arguments (0f, 1f) to pass Door instance.
            code.Insert(idx - 2, new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[idx - 2]));
            code[idx + 1].opcode = OpCodes.Call;
            code[idx + 1].operand = gate;
            return code;
        }
    }

    [HarmonyPatch(typeof(Window), nameof(Window.init))]
    internal static class NightmareWindowStartupRngPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static float ClientRngGate(Window window, float min, float max)
            => ClientWorldHelper.IsClient && (window == null || !PersonalPads.Contains(window.transform))
                ? 1f : UnityEngine.Random.Range(min, max);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo rangeFloat = AccessTools.Method(typeof(UnityEngine.Random), nameof(UnityEngine.Random.Range),
                new[] { typeof(float), typeof(float) });
            MethodInfo gate = AccessTools.Method(typeof(NightmareWindowStartupRngPatch), nameof(ClientRngGate));
            int idx = code.FindIndex(op => op.Calls(rangeFloat));
            if (idx < 2 || code[idx - 2].opcode != OpCodes.Ldc_R4 || code[idx - 1].opcode != OpCodes.Ldc_R4)
                throw new InvalidOperationException("Nightmare Window.init expected top-level Random.Range(float,float) gate");
            code.Insert(idx - 2, new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[idx - 2]));
            code[idx + 1].opcode = OpCodes.Call;
            code[idx + 1].operand = gate;
            return code;
        }
    }

    [HarmonyPatch(typeof(Padlock), "Start")]
    internal static class NightmarePadlockStartupPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(Padlock __instance, out NightmareLocationMutations.Run __state)
        {
            __state = null;
            if (__instance == null || PersonalPads.Contains(__instance.transform))
                return true;
            if (ClientWorldHelper.IsClient || (ChapterSessionResume.IsPending && !ChapterSessionResume.WasHost))
                return false;
            if (!Core.loadingGame && NetGuard.ConnectedHost(out var net))
            {
                Location location = __instance.transform.GetLocation() ?? Location.getAtPos(__instance.transform.position);
                if (location != null && !location.isPrologueLocation)
                {
                    __state = NightmareLocationMutations.Begin(net, location, captureObjects: __instance.combination == "2919");
                    if (__instance.GetComponent<Door>() == null && __instance.GetComponent<Window>() == null)
                        __state.RefreshItem = __instance.gameObject;
                }
            }
            return true;
        }

        private static void Postfix(NightmareLocationMutations.Run __state) => __state?.SchedulePublish(false);

        private static void Finalizer(NightmareLocationMutations.Run __state)
        {
            if (__state != null)
                NightmareLocationMutations.Current = __state.Previous;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var wait = AccessTools.Method(typeof(Controller), nameof(Controller.waitFramesAndRun), new[] { typeof(Action), typeof(int) });
            var scoped = AccessTools.Method(typeof(NightmareLocationMutations), nameof(NightmareLocationMutations.Schedule));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(wait))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = scoped;
                }
                yield return instruction;
            }
        }
    }

    /// <summary>
    /// WORLD-05: Suppresses client-side 5-villager wake ambush in Dreams.endDreaming;
    /// the host spawns them once and replicates them via EntitySpawn.
    /// </summary>
    [HarmonyPatch(typeof(Dreams), nameof(Dreams.endDreaming))]
    internal static class NightmareDreamWakeAmbushPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static Character SpawnWakeVillager(CharacterSpawner spawner, GameObject destGO, Vector3 offset,
            float distance, string type, bool nocturnal, bool attackPlayer, bool relentlessPursuit, bool canSpawnInside)
            => ClientWorldHelper.IsClient
                ? null
                : spawner.spawnCharacterAround(destGO, offset, distance, type, nocturnal, attackPlayer, relentlessPursuit, canSpawnInside);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo spawn = AccessTools.Method(typeof(CharacterSpawner), nameof(CharacterSpawner.spawnCharacterAround));
            MethodInfo hook = AccessTools.Method(typeof(NightmareDreamWakeAmbushPatch), nameof(SpawnWakeVillager));
            int matches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(spawn))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = hook;
                matches++;
            }
            if (matches != 5)
                throw new InvalidOperationException("Nightmare Dreams.endDreaming expected 5 spawnCharacterAround, found " + matches);
            return code;
        }
    }

    /// <summary>
    /// WORLD-13: Suppresses client-side Chapter 2 bunker Swamper spawns during Ch1->Ch2 transfer.
    /// </summary>
    [HarmonyPatch(typeof(CharacterSpawner), nameof(CharacterSpawner.spawnCharacterAround))]
    internal static class NightmareCh2BunkerSwamperGuardPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(string __3, ref Character __result)
        {
            if (ClientWorldHelper.IsClient && __3 == "Swamper1"
                && Singleton<Flags>.Instance?.isFlagTrue("player_transportingFromCh1") == true)
            {
                __result = null;
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// WORLD-18: Suppresses client-side RN random blocksCharacters clearing in WorldGrid.occupyGNodes.
    /// </summary>
    [HarmonyPatch(typeof(WorldGrid), nameof(WorldGrid.occupyGNodes),
        new[] { typeof(Bounds), typeof(GridObjectPreset), typeof(bool), typeof(bool), typeof(bool) })]
    internal static class NightmareWorldGridBlocksPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static float ClientRngGate(float min, float max)
            => ClientWorldHelper.IsClient ? 1f : UnityEngine.Random.Range(min, max);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo rangeFloat = AccessTools.Method(typeof(UnityEngine.Random), nameof(UnityEngine.Random.Range),
                new[] { typeof(float), typeof(float) });
            MethodInfo gate = AccessTools.Method(typeof(NightmareWorldGridBlocksPatch), nameof(ClientRngGate));
            int matches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(rangeFloat))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = gate;
                matches++;
            }
            if (matches != 1)
                throw new InvalidOperationException("Nightmare WorldGrid.occupyGNodes expected 1 Random.Range, found " + matches);
            return code;
        }
    }

    /// <summary>
    /// Suppresses client-side RN startup RNG on Item.init (Chapter 2 ShadowArmor 3.5%,
    /// Wardrobe lock/ambush/loot rolls, and _Tree_medium_body_03 hollow-tree/hole rolls)
    /// so the host owns world fixtures, locks, armor, and container contents.
    /// </summary>
    [HarmonyPatch(typeof(Item), nameof(Item.init))]
    internal static class NightmareItemStartupRngPatch
    {
        private static bool _suppressClientRng; // process-scoped: call-scoped, restored in Finalizer

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(Item __instance, out bool __state)
        {
            __state = _suppressClientRng;
            if (ClientWorldHelper.IsClient && (__instance == null || !PersonalPads.Contains(__instance.transform)))
                _suppressClientRng = true;
        }

        private static void Finalizer(bool __state)
        {
            _suppressClientRng = __state;
        }

        private static float ClientRngValue()
            => _suppressClientRng ? 1f : UnityEngine.Random.value;

        private static float ClientRngRange(float min, float max)
            => _suppressClientRng ? max : UnityEngine.Random.Range(min, max);

        private static void ScheduleHoleSpawn(Controller controller, Action action, int frames)
        {
            if (_suppressClientRng)
                return;
            NightmareLocationMutations.Schedule(controller, action, frames);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo randomValue = AccessTools.PropertyGetter(typeof(UnityEngine.Random), nameof(UnityEngine.Random.value));
            MethodInfo rangeFloat = AccessTools.Method(typeof(UnityEngine.Random), nameof(UnityEngine.Random.Range),
                new[] { typeof(float), typeof(float) });
            MethodInfo wait = AccessTools.Method(typeof(Controller), nameof(Controller.waitFramesAndRun),
                new[] { typeof(Action), typeof(int) });

            MethodInfo hookValue = AccessTools.Method(typeof(NightmareItemStartupRngPatch), nameof(ClientRngValue));
            MethodInfo hookRange = AccessTools.Method(typeof(NightmareItemStartupRngPatch), nameof(ClientRngRange));
            MethodInfo hookWait = AccessTools.Method(typeof(NightmareItemStartupRngPatch), nameof(ScheduleHoleSpawn));

            int valueMatches = 0;
            int rangeMatches = 0;
            int waitMatches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].Calls(randomValue))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = hookValue;
                    valueMatches++;
                }
                else if (code[i].Calls(rangeFloat))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = hookRange;
                    rangeMatches++;
                }
                else if (code[i].Calls(wait))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = hookWait;
                    waitMatches++;
                }
            }

            if (valueMatches != 1 || rangeMatches != 21 || waitMatches != 1)
                throw new InvalidOperationException(
                    $"Nightmare Item.init hooks changed (value={valueMatches}, range={rangeMatches}, wait={waitMatches})");
            return code;
        }
    }
}
