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
    [HarmonyPatch(typeof(WhereAmI), nameof(WhereAmI.checkWhereAmI))]
    internal static class NightmareDailySpawnPatch
    {
        internal const string MushroomPath = "biomes/objects/exp_obj/expobj_nightMushroom_01";
        internal const string DeadlyLightPath = "test/light_deadly_01_spawn";
        internal const string SpawnTicketFlag = "yokware_rn_daily_spawn";
        internal const string NativeSpawnTicket = "xtraSpawn";

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        internal static void RegisterSpawnTicket(Flags flags, string name)
        {
            if (InstalledGame.IsNightmare && name == SpawnTicketFlag && !flags.flagsDict.ContainsKey(name))
                flags.flagsDict.Add(name, new Flags.Flag { name = name });
        }

        internal static int PendingTicket(string key)
        {
            Flags flags = Singleton<Flags>.Instance;
            if (flags != null && flags.flagsDict.TryGetValue(SpawnTicketFlag, out Flags.Flag ticket))
                return ticket.amount;
            return PlayerPrefs.GetInt(key);
        }

        internal static void WriteSpawnTicket(string key, int value)
        {
            if (ClientWorldHelper.IsClient)
                return;
            Flags flags = Singleton<Flags>.Instance;
            if (flags != null && (NetGuard.Host(out _) || flags.flagsDict.ContainsKey(SpawnTicketFlag)))
            {
                RegisterSpawnTicket(flags, SpawnTicketFlag);
                flags.setFlag(SpawnTicketFlag, value);
            }
            else
                PlayerPrefs.SetInt(key, value);
        }

        private static int ReadSpawnTicket(string key, out GameObject body)
        {
            body = null;
            if (ClientWorldHelper.IsClient)
                return 0;
            int ticket = PendingTicket(key);
            if (ticket != 1 || !NetGuard.ConnectedHost(out LanNetworkManager net))
                return ticket;

            // There is one ticket per world. Choose among living players in the overworld
            // without giving a bigger group more chances to roll the encounter.
            int count = 0;
            Player host = Player.Instance;
            if (host != null && host.alive && !DeathStateTracker.LocalDown
                && Singleton<Dreams>.Instance?.dreaming != true
                && Singleton<OutsideLocations>.Instance?.playerInOutsideLocation != true)
            {
                count++;
                body = host.gameObject;
            }
            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
            {
                if (proxy == null || !net.IsPeerReadyForGameplay(proxy.PlayerId)
                    || DeathStateTracker.IsRemoteNightDead(proxy.PlayerId)
                    || proxy.CachedCharBase == null || !proxy.CachedCharBase.alive
                    || !net.RemotePlayers.TryGetValue(proxy.PlayerId, out RemotePlayerState state) || !state.InOpenWorld)
                    continue;
                if (Random.Range(0, ++count) == 0)
                    body = proxy.gameObject;
            }
            return body != null ? ticket : 0;
        }

        private static GameObject SpawnBody(Player player, GameObject body) => body != null ? body : player.gameObject;
        private static Transform SpawnTransform(Player player, GameObject body) => body != null ? body.transform : player.transform;

        private static Character SpawnMutator(CharacterSpawner spawner, GameObject body, Vector3 position,
            float radius, string type, bool nocturnal, bool attackPlayer, bool relentless, bool canSpawnInside)
        {
            bool remoteTarget = attackPlayer && body != null && body.TryGetComponent(out RemotePlayerProxy _);
            var character = spawner.spawnCharacterAround(body, position, radius, type, nocturnal,
                attackPlayer && !remoteTarget, relentless, canSpawnInside);
            if (character != null && NetGuard.ConnectedHost(out _))
            {
                if (remoteTarget)
                    PlayerTargetArbiter.Commit(character, body.transform, "nightmare daily mutator");
                ModRuntime.LegacyInfo($"[Nightmare] Daily mutator spawned {type} around {body.name} at {body.transform.position}");
            }
            return character;
        }

        private static GameObject SpawnMushroom(string path, Vector3 position, Quaternion rotation, GameObject parent, bool register)
            => ClientWorldHelper.IsClient ? null : Core.AddPrefab(path, position, rotation, parent, register);

        private static GameObject SpawnDeadlyLight(string path, Vector3 position, Quaternion rotation, GameObject parent, bool register)
        {
            if (ClientWorldHelper.IsClient)
                return null;
            GameObject go = Core.AddPrefab(path, position, rotation, parent, register);
            NightmareDeadlyLightSync.AttachHost(go, position, rotation);
            return go;
        }

        private static Character SpawnTorchVillager(CharacterSpawner spawner, GameObject body, Vector3 position,
            float radius, string type, bool nocturnal, bool attackPlayer, bool relentless, bool canSpawnInside)
            => ClientWorldHelper.IsClient ? null : spawner.spawnCharacterAround(body, position, radius, type, nocturnal,
                attackPlayer, relentless, canSpawnInside);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            var code = new List<CodeInstruction>(instructions);
            var getInt = AccessTools.Method(typeof(PlayerPrefs), nameof(PlayerPrefs.GetInt), new[] { typeof(string) });
            var getBody = AccessTools.PropertyGetter(typeof(Component), nameof(Component.gameObject));
            var getTransform = AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform));
            var getPlayer = AccessTools.PropertyGetter(typeof(Player), nameof(Player.Instance));
            var spawn = AccessTools.Method(typeof(CharacterSpawner), nameof(CharacterSpawner.spawnCharacterAround));
            var addPrefab = AccessTools.Method(typeof(Core), nameof(Core.AddPrefab),
                new[] { typeof(string), typeof(Vector3), typeof(Quaternion), typeof(GameObject), typeof(bool) });
            int start = code.FindIndex(IsSpawnTicket);
            int end = code.FindLastIndex(IsSpawnTicket);
            int mushroom = code.FindIndex(op => op.opcode == OpCodes.Ldstr && Equals(op.operand, MushroomPath));
            if (start < 0 || end <= start || mushroom <= end || !code[start + 1].Calls(getInt))
                throw new InvalidOperationException("Reoccurring Nightmare daily mutator branches changed.");

#if PILOT
            var randomRange = AccessTools.Method(typeof(Random), nameof(Random.Range), new[] { typeof(float), typeof(float) });
            int chance = code.FindLastIndex(start - 1,
                op => op.opcode == OpCodes.Ldc_R4 && op.operand is float value && value == 0.0008f);
            if (chance < 1 || !code[chance - 1].Calls(randomRange))
                throw new InvalidOperationException("Reoccurring Nightmare daily pilot roll changed.");
            ReplaceCall(code[chance - 1], nameof(PilotEncounterRoll));
#endif

            LocalBuilder body = il.DeclareLocal(typeof(GameObject));
            ReplaceTicketWrite(code, end);
            int bodies = 0, transforms = 0, spawns = 0;
            for (int i = end - 1; i > start + 1; i--)
            {
                CodeInstruction op = code[i];
                if (op.Calls(spawn))
                {
                    ReplaceCall(op, nameof(SpawnMutator));
                    spawns++;
                }
                else if (code[i - 1].Calls(getPlayer) && (op.Calls(getBody) || op.Calls(getTransform)))
                {
                    bool isBody = op.Calls(getBody);
                    if (isBody) bodies++;
                    else transforms++;
                    ReplaceCall(op, isBody ? nameof(SpawnBody) : nameof(SpawnTransform));
                    code.Insert(i, new CodeInstruction(OpCodes.Ldloc, body).MoveLabelsFrom(op));
                }
            }
            if (bodies != 1 || transforms != 3 || spawns != 1)
                throw new InvalidOperationException("Reoccurring Nightmare daily mutator spawn hooks changed.");

            ReplaceCall(code[start + 1], nameof(ReadSpawnTicket));
            code.Insert(start + 1, new CodeInstruction(OpCodes.Ldloca, body));
            ReplaceSpawnAfterPath(code, MushroomPath, addPrefab, nameof(SpawnMushroom));
            ReplaceSpawnAfterPath(code, "villagertorch", spawn, nameof(SpawnTorchVillager));
            ReplaceAllSpawnsAfterPath(code, DeadlyLightPath, addPrefab, nameof(SpawnDeadlyLight));
            SuppressRandomBeforeFloat(code, 0.037f,
                AccessTools.Method(typeof(Random), nameof(Random.Range), new[] { typeof(float), typeof(float) }),
                nameof(ClientSuppressRandomRange));
            SuppressRandomBeforeFloat(code, 0.07f,
                AccessTools.Method(typeof(Random), nameof(Random.Range), new[] { typeof(float), typeof(float) }),
                nameof(ClientSuppressRandomRange));
            ReplaceAllSpawnsAfterPath(code, "notused/doppelganger", spawn, nameof(SpawnTorchVillager));
            SuppressRandomBeforeString(code, "PlayerVortex",
                AccessTools.Method(typeof(Random), nameof(Random.Range), new[] { typeof(float), typeof(float) }),
                nameof(ClientSuppressRandomRange), 30);
            SuppressRandomBeforeString(code, "Items/Meat_marker",
                AccessTools.PropertyGetter(typeof(Random), nameof(Random.value)),
                nameof(ClientSuppressRandomValue), 60);
            ReplaceAllSpawnsAfterPath(code, "characters/fakechars/shadow", addPrefab, nameof(SpawnMushroom));
            return code;
        }

        private static void Postfix(WhereAmI __instance)
        {
            if (__instance == null || Player.Instance == null || __instance != Player.Instance.whereAmI)
                return;
            if (!Core.randomGeneration || Core.loadingGame || !Core.worldGenFinished())
                return;
            GameProfile profile = Core.currentProfile;
            if (profile == null || profile.difficulty < GameProfile.Difficulty.hard)
                return;
            if (!NetGuard.ConnectedHost(out LanNetworkManager net))
                return;
            Controller ctrl = Singleton<Controller>.Instance;
            CharacterSpawner spawner = Singleton<CharacterSpawner>.Instance;
            if (ctrl == null || spawner == null)
                return;

            bool isDay = Core.isDay();
            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
            {
                if (!NightmareDarkDayAuthorityPatch.IsOverworldPeer(net, proxy))
                    continue;
                int peerId = proxy.PlayerId;
                Vector3 pos = proxy.transform.position;
                Location loc = Location.getAtPos(pos, canBeSubLocation: true);

                if (isDay)
                {
                    if (ctrl.isAfterNight || proxy.RemoteInEpilogue || DreamSyncManager.IsRemoteInDream(peerId))
                        continue;
                    if (!proxy.RemoteSkills.Contains("nightShadows") || PeerShadows.HasWave(peerId))
                        continue;
                    if (loc != null && loc.hideoutId > 0)
                        continue;
                    bool isInside = Ground.getGround(pos)?.isInside == true;
                    if (!isInside)
                        continue;
                    if (Core.isInLight(pos, mustBeWalkable: false) || net.IsRemotePlayerHasLightProtection(peerId))
                        continue;
                    if (Random.Range(0f, 1f) >= 0.037f || Random.Range(0f, 1f) >= 0.4f)
                        continue;

                    float num5 = (loc != null && loc.isUnderground) ? -0.1f : 0f;
                    if (Random.Range(0f, 1f) < 0.15f && profile.day > 4)
                    {
                        Character doppel = spawner.spawnCharacterAround(proxy.gameObject, Vector3.zero, 500f,
                            "notused/doppelganger", nocturnal: false, attackPlayer: false, relentlessPursuit: true, canSpawnInside: true);
                        if (doppel != null)
                        {
                            PlayerTargetArbiter.Commit(doppel, proxy.transform, "Nightmare Haunted doppelganger");
                            ModRuntime.LegacyInfo($"[Haunted] Doppelganger targeting p{peerId} at {pos}");
                        }
                    }
                    else if (Random.Range(0f, 1f) < 0.15f)
                    {
                        GameObject vortexObj = new GameObject("PlayerVortex");
                        vortexObj.transform.position = pos;
                        Vortex vortex = vortexObj.AddComponent<Vortex>();
                        vortex.type = Vortex.Type.moveTowards;
                        vortex.radius = 512f;
                        vortex.speed = 15f;
                        vortex.ignoreMass = false;
                        UnityEngine.Object.Destroy(vortexObj, 5f);
                        ModRuntime.LegacyInfo($"[Haunted] PlayerVortex around p{peerId} at {pos}");
                    }
                    else if (Random.Range(0f, 1f) < 0.4f - num5)
                    {
                        int count = Random.Range(0f, 1f) < 0.35f ? 2 : 1;
                        net.NightHandlers.SpawnHauntedShadows(proxy, count);
                    }
                    else if (loc != null && loc.doorsList != null && Random.Range(0f, 1f) < 0.3f - num5 * 0.5f)
                    {
                        for (int i = 0; i < loc.doorsList.Count; i++)
                        {
                            Door door = loc.doorsList[i];
                            if (door == null || Vector3.Distance(pos, door.transform.position) > 600f)
                                continue;
                            Locked locked = door.GetComponent<Locked>();
                            if (!door.barricaded && (locked == null || !locked.locked) && !door.destroyed)
                            {
                                if (door.opened)
                                    door.close(proxy.transform);
                                else
                                    door.openThump(proxy.transform);
                                ModRuntime.LegacyInfo($"[Haunted] Door slam near p{peerId} at {door.transform.position}");
                                break;
                            }
                        }
                    }
                }
                else
                {
                    if (DreamSyncManager.IsRemoteInDream(peerId))
                        continue;
                    if (!PeerShadows.HasWave(peerId))
                    {
                        if (Random.Range(0f, 1f) >= 0.037f)
                            continue;
                        bool inLight = Core.isInLight(pos, mustBeWalkable: false) || net.IsRemotePlayerHasLightProtection(peerId);
                        if (inLight && Random.Range(0f, 1f) < 0.8f)
                            continue;
                        float num4 = profile.difficulty == GameProfile.Difficulty.hard ? 0.2f : 0f;
                        if (loc != null && loc.generator != null && loc.generator.isOn && Random.Range(0f, 1f) < 0.1f + num4)
                            continue;

                        int num6 = Random.Range(1, 3);
                        bool isInside = Ground.getGround(pos)?.isInside == true;
                        if (!isInside || (loc != null && loc.generator != null && !loc.generator.isOn))
                            num6++;
                        if (Random.Range(0f, 1f) < 0.01f + num6 * 0.01f && profile.difficulty == GameProfile.Difficulty.nightmare)
                        {
                            GeFireActorContext.Push(peerId);
                            try { Player.Instance.shadowLightsTurnOff(); }
                            finally { GeFireActorContext.Pop(); }
                            num6 = 6;
                        }
                        net.NightHandlers.SpawnNightmareDynamicShadows(proxy, num6);
                    }
                    else if (Random.Range(0f, 1f) < 0.07f && PeerShadows.RemainingCount(peerId) < 7
                        && loc != null && loc.generator != null && loc.generator.powerItems != null
                        && loc.generator.powerItems.Count > 1 && loc.generator.powerItems[1] != null
                        && !loc.generator.powerItems[1].disabled && Core.isInLight(pos, mustBeWalkable: true))
                    {
                        PeerShadows.EndWave(peerId);
                    }
                }
            }
        }

        private static void SuppressRandomBeforeFloat(List<CodeInstruction> code, float threshold,
            System.Reflection.MethodInfo randomMethod, string replacement)
        {
            int matches = 0;
            for (int i = 1; i < code.Count; i++)
            {
                if (code[i].opcode == OpCodes.Ldc_R4 && code[i].operand is float value && value == threshold
                    && code[i - 1].Calls(randomMethod))
                {
                    ReplaceCall(code[i - 1], replacement);
                    matches++;
                }
            }
            if (matches != 1)
                throw new InvalidOperationException($"Reoccurring Nightmare WhereAmI threshold {threshold} matched {matches}, expected 1.");
        }

        private static void SuppressRandomBeforeString(List<CodeInstruction> code, string marker,
            System.Reflection.MethodInfo randomMethod, string replacement, int maxBack)
        {
            int markerIndex = code.FindIndex(op => op.opcode == OpCodes.Ldstr && Equals(op.operand, marker));
            if (markerIndex < 1)
                throw new InvalidOperationException($"Reoccurring Nightmare WhereAmI marker '{marker}' not found.");
            int start = Mathf.Max(0, markerIndex - maxBack);
            int call = code.FindLastIndex(markerIndex - 1, markerIndex - start, op => op.Calls(randomMethod));
            if (call < 0)
                throw new InvalidOperationException($"Reoccurring Nightmare WhereAmI random gate before '{marker}' not found.");
            ReplaceCall(code[call], replacement);
        }

        private static float ClientSuppressRandomRange(float min, float max)
            => ClientWorldHelper.IsClient ? max : Random.Range(min, max);

        private static float ClientSuppressRandomValue()
            => ClientWorldHelper.IsClient ? 1f : Random.value;

        private static void ReplaceAllSpawnsAfterPath(List<CodeInstruction> code, string path,
            System.Reflection.MethodInfo original, string replacement)
        {
            int pos = 0;
            while (pos < code.Count)
            {
                int pathIndex = code.FindIndex(pos, op => op.opcode == OpCodes.Ldstr && Equals(op.operand, path));
                if (pathIndex < 0)
                    break;
                int call = code.FindIndex(pathIndex + 1, op => op.Calls(original));
                if (call >= 0 && call <= pathIndex + 20)
                    ReplaceCall(code[call], replacement);
                pos = pathIndex + 1;
            }
        }

        private static void ReplaceSpawnAfterPath(List<CodeInstruction> code, string path,
            System.Reflection.MethodInfo original, string replacement)
        {
            int pathIndex = code.FindIndex(op => op.opcode == OpCodes.Ldstr && Equals(op.operand, path));
            int call = pathIndex >= 0 ? code.FindIndex(pathIndex + 1, op => op.Calls(original)) : -1;
            if (call < 0 || call > pathIndex + 15)
                throw new InvalidOperationException($"Reoccurring Nightmare spawn hook changed for {path}.");
            ReplaceCall(code[call], replacement);
        }

        private static bool IsSpawnTicket(CodeInstruction instruction)
            => instruction.opcode == OpCodes.Ldstr && Equals(instruction.operand, NativeSpawnTicket);

        private static void ReplaceTicketWrite(List<CodeInstruction> code, int index)
        {
            var setInt = AccessTools.Method(typeof(PlayerPrefs), nameof(PlayerPrefs.SetInt));
            if (index < 0 || !code[index + 2].Calls(setInt))
                throw new InvalidOperationException("Reoccurring Nightmare daily mutator ticket write changed.");
            ReplaceCall(code[index + 2], nameof(WriteSpawnTicket));
        }

        private static void ReplaceCall(CodeInstruction instruction, string name)
        {
            instruction.opcode = OpCodes.Call;
            instruction.operand = AccessTools.Method(typeof(NightmareDailySpawnPatch), name);
        }

#if PILOT
        private static float PilotEncounterRoll(float min, float max)
            => TestPilot.ForceNightmareDailyRoll ? 0f : Random.Range(min, max);
#endif

        [HarmonyPatch(typeof(Controller), "startDay")]
        private static class QueueAtDawn
        {
            private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var code = new List<CodeInstruction>(instructions);
                ReplaceTicketWrite(code, code.FindIndex(IsSpawnTicket));
                return code;
            }
        }
    }
}
