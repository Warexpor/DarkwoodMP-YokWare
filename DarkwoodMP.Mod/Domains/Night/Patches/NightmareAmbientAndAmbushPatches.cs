using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// NIGHT-02: Suppresses client-side Hunter's Cottage world mutations inside
    /// Controller.updateAmbientLight so clients do not locally reinforce doors, weaken
    /// windows, or spawn lakes/barbed wire/Redneck02.
    /// </summary>
    [HarmonyPatch(typeof(Controller), nameof(Controller.updateAmbientLight))]
    internal static class NightmareHunterCottageAmbientPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool MatchHunterCottage(string actual, string expected)
            => !ClientWorldHelper.IsClient && string.Equals(actual, expected, StringComparison.Ordinal);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo strEq = AccessTools.Method(typeof(string), "op_Equality", new[] { typeof(string), typeof(string) });
            MethodInfo hook = AccessTools.Method(typeof(NightmareHunterCottageAmbientPatch), nameof(MatchHunterCottage));
            int matches = 0;
            for (int i = 1; i < code.Count; i++)
            {
                if (code[i].Calls(strEq) && code[i - 1].opcode == OpCodes.Ldstr
                    && Equals(code[i - 1].operand, "sub_hunter_cottage_01_done"))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = hook;
                    matches++;
                }
            }
            if (matches != 1)
                throw new InvalidOperationException("Nightmare Hunter's Cottage ambient check expected 1 match, found " + matches);
            return code;
        }
    }

    /// <summary>
    /// NIGHT-19: Routes the Talking Tree burning midnight Tank ambush in Controller.refreshTime
    /// to an eligible living overworld peer when the host is away/down.
    /// </summary>
    [HarmonyPatch(typeof(Controller), nameof(Controller.refreshTime), typeof(bool))]
    internal static class NightmareTalkingTreeMidnightAmbushPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static Character SpawnMidnightTank(CharacterSpawner spawner, GameObject destGO, Vector3 offset,
            float distance, string type, bool nocturnal, bool attackPlayer, bool relentlessPursuit, bool canSpawnInside)
        {
            if (ClientWorldHelper.IsClient)
                return null;
            GameObject target = destGO;
            bool remote = false;
            if (NetGuard.ConnectedHost(out LanNetworkManager net) && !HostSharedClockPatch.LocalInOpenWorld())
            {
                RemotePlayerProxy chosen = null;
                int count = 0;
                foreach (RemotePlayerProxy proxy in net.GetAllProxies())
                {
                    if (NightmareDarkDayAuthorityPatch.IsOverworldPeer(net, proxy)
                        && !proxy.RemoteInEpilogue
                        && UnityEngine.Random.Range(0, ++count) == 0)
                        chosen = proxy;
                }
                if (chosen == null)
                    return null;
                target = chosen.gameObject;
                remote = true;
            }
            Character spawned = spawner.spawnCharacterAround(target, offset, distance, type, nocturnal,
                attackPlayer && !remote, relentlessPursuit, canSpawnInside);
            if (spawned != null && remote && attackPlayer)
                PlayerTargetArbiter.Commit(spawned, target.transform, "Nightmare Talking Tree ambush");
            return spawned;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo spawn = AccessTools.Method(typeof(CharacterSpawner), nameof(CharacterSpawner.spawnCharacterAround));
            MethodInfo hook = AccessTools.Method(typeof(NightmareTalkingTreeMidnightAmbushPatch), nameof(SpawnMidnightTank));
            int matches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].opcode == OpCodes.Ldstr && Equals(code[i].operand, "notused/tank"))
                {
                    int call = code.FindIndex(i + 1, op => op.Calls(spawn));
                    if (call >= 0 && call <= i + 12)
                    {
                        code[call].opcode = OpCodes.Call;
                        code[call].operand = hook;
                        matches++;
                    }
                }
            }
            if (matches != 2)
                throw new InvalidOperationException("Nightmare Talking Tree ambush expected 2 Tank spawns, found " + matches);
            return code;
        }
    }

    /// <summary>
    /// NIGHT-26: Derives Nightmare Black Chomper chase music ("Trumpet") on clients from
    /// nearby live host-synced ChomperBlack entities, since AI targeting runs on the host.
    /// </summary>
    [HarmonyPatch(typeof(WhereAmI), nameof(WhereAmI.checkWhereAmI))]
    internal static class NightmareChomperChaseMusicPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Postfix()
        {
            if (!ClientWorldHelper.IsClient || Core.isDay() || Core.currentProfile == null
                || Core.currentProfile.difficulty != GameProfile.Difficulty.nightmare)
                return;
            if (Singleton<Rain>.Instance != null && Singleton<Rain>.Instance.Raining)
                return;
            Player p = Player.Instance;
            Controller ctrl = Singleton<Controller>.Instance;
            if (p == null || ctrl == null || p.Health <= 0f)
                return;

            bool chased = false;
            Character[] all;
            int count = CharacterTracker.CopyAll(out all);
            Vector3 myPos = p.transform.position;
            for (int i = 0; i < count; i++)
            {
                Character c = all[i];
                if (c != null && c.alive && c.gameObject.activeInHierarchy
                    && c.gameObject.name.StartsWith("ChomperBlack", StringComparison.Ordinal)
                    && Core.trueDistance(myPos, c.transform.position) <= 900f)
                {
                    chased = true;
                    break;
                }
            }

            if (chased && (ctrl.musicTrack != "Trumpet" || !ctrl.isPlayingMusic()))
            {
                ctrl.stopMusic();
                ctrl.musicTrack = "Trumpet";
                ctrl.startMusic(0.8f);
            }
            else if (!chased && ctrl.musicTrack == "Trumpet")
            {
                ctrl.stopMusic();
                ctrl.musicTrack = "nightMusic";
                ctrl.startMusic(1f);
            }
        }
    }
}
