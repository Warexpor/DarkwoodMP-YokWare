using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;
using Random = UnityEngine.Random;

namespace DWMPHorde.Patches
{
    /// <summary>Local ambient lighting stays native. Dark Day encounters have one host-side roll.</summary>
    [HarmonyPatch(typeof(Controller), nameof(Controller.updateAmbientLight))]
    internal static class NightmareDarkDayAuthorityPatch
    {
        private const float EncounterChance = 0.007f;
        private static int _remoteWaveOwner; // counted and cleared by PeerShadows
        private static readonly Action<Player> SpawnForestSpirit = AccessTools.MethodDelegate<Action<Player>>(
            AccessTools.Method(typeof(Player), "special_spawnDreamForestSpirit"));

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        internal static void Reset() => _remoteWaveOwner = 0;

        internal static bool IsDarkDay(Controller controller)
            => InstalledGame.IsNightmare && controller != null && controller.day > 0 && controller.day % 6 == 0
                && (int?)Core.currentProfile?.difficulty == 20 && controller.CurrentTime < 500;

        internal static bool AllowsDaytimeShadows()
        {
            Controller controller = Singleton<Controller>.Instance;
            return IsDarkDay(controller) && !controller.isAfterNight;
        }

        internal static bool IsOverworldPeer(LanNetworkManager net, RemotePlayerProxy proxy)
            => proxy != null && net.IsPeerReadyForGameplay(proxy.PlayerId)
                && proxy.CachedCharBase != null && proxy.CachedCharBase.alive
                && !DeathStateTracker.IsRemoteDown(proxy.PlayerId)
                && net.RemotePlayers.TryGetValue(proxy.PlayerId, out RemotePlayerState state) && state.InOpenWorld;

        private static bool LocalCanDrawEncounter()
            => Player.Instance != null && Player.Instance.alive && !DeathStateTracker.LocalDown
                && HostSharedClockPatch.LocalInOpenWorld();

        private static bool SuppressNativeRoll()
        {
            var net = ModRuntime.Network;
            return net != null && net.IsConnected && (net.Role == NetworkRole.Client
                || !LocalCanDrawEncounter() || PeerShadows.HasWave(_remoteWaveOwner));
        }

        private static void Postfix(Controller __instance)
        {
            if (!NetGuard.ConnectedHost(out LanNetworkManager net) || !IsDarkDay(__instance)
                || __instance.CurrentTime <= 50 || !Core.worldGenFinished() || LocalCanDrawEncounter()
                || PeerShadows.HasWave(_remoteWaveOwner))
                return;

            CharacterSpawner spawner = Singleton<CharacterSpawner>.Instance;
            if (spawner == null || spawner.spawnedShadowsAmount > 0 || Player.Instance == null
                || Roll(0f, 1f) >= EncounterChance)
                return;

            RemotePlayerProxy target = null;
            int eligible = 0;
            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
            {
                if (IsOverworldPeer(net, proxy) && Random.Range(0, ++eligible) == 0)
                    target = proxy;
            }
            if (target == null)
                return;

            if (__instance.skipTutorial && Roll(0f, 1f) < 0.045f)
            {
                __instance.skipTutorial = false;
                SpawnBanshee(spawner, target);
                return;
            }
            if (__instance.skipTutorial && Roll(0f, 1f) < 0.05f)
            {
                __instance.skipTutorial = false;
                spawner.shadowsRemove = true;
                spawner.shadowsPaused = false;
                spawner.spawnedShadows = false;
                spawner.spawnedShadowsAmount = 0;
                GeFireActorContext.Push(target.PlayerId);
                try { SpawnForestSpirit(Player.Instance); }
                finally { GeFireActorContext.Pop(); }
                return;
            }

            _remoteWaveOwner = target.PlayerId;
            net.NightHandlers.SpawnDarkDayShadows(target, Random.Range(1, 3));
        }

        private static void SpawnBanshee(CharacterSpawner spawner, RemotePlayerProxy target)
        {
            Character banshee = spawner.spawnCharacterAround(target.gameObject, Vector3.zero, 1100f, "Banshee",
                nocturnal: false, canSpawnInside: true, relentlessPursuit: true, attackPlayer: false);
            if (banshee == null)
                return;
            banshee.temporarySpawned = false;
            banshee.nocturnal = false;
            Location location = Location.getAtPos(target.transform.position, canBeSubLocation: true);
            if (location?.charactersList != null && !location.charactersList.Contains(banshee))
            {
                banshee.baseLocation = location;
                location.charactersList.Add(banshee);
            }
            Location area = location?.bigLocation ?? location;
            if (area?.waypoints?.Count > 0)
                banshee.setWaypoints(area.waypoints);
            Singleton<WorldGrid>.Instance?.registerToNode(banshee.gameObject, (WorldGrid.Cullable.Type)200);
            PlayerTargetArbiter.Commit(banshee, target.transform, "Dark Day Banshee");
            ModRuntime.LegacyInfo($"[DarkDay] Banshee targeting p{target.PlayerId} at {target.transform.position}");
        }

        private static float Roll(float min, float max)
        {
#if PILOT
            float? forced = TestPilot.NextDarkDayRoll();
            if (forced.HasValue)
                return forced.Value;
#endif
            return Random.Range(min, max);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var random = AccessTools.Method(typeof(Random), nameof(Random.Range), new[] { typeof(float), typeof(float) });
            var shaderColor = AccessTools.Method(typeof(Shader), nameof(Shader.SetGlobalColor),
                new[] { typeof(string), typeof(Color) });
            int roll = code.FindIndex(op => op.Calls(random));
            if (roll < 3 || !code[roll - 3].Calls(shaderColor)
                || !code[roll + 1].LoadsConstant(EncounterChance)
                || !(code[roll + 2].operand is Label done)
                || !code.Exists(op => op.opcode == OpCodes.Ret && op.labels.Contains(done)))
            {
                throw new InvalidOperationException("Reoccurring Nightmare Dark Day encounter hook did not match v1.1g.");
            }

#if PILOT
            code[roll].operand = AccessTools.Method(typeof(NightmareDarkDayAuthorityPatch), nameof(Roll));
#endif
            code.Insert(roll - 2, new CodeInstruction(OpCodes.Call,
                AccessTools.Method(typeof(NightmareDarkDayAuthorityPatch), nameof(SuppressNativeRoll))));
            code.Insert(roll - 1, new CodeInstruction(OpCodes.Brtrue, done));
            return code;
        }
    }
}
