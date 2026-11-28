using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using HarmonyLib;
using UnityEngine;
using Random = UnityEngine.Random;
using Slot = NightScenario.CharacterToSpawn;

namespace DWMPHorde.Patches
{
    /// <summary>Run v1.1g's native night spawner against an occupied hideout's roster and body.</summary>
    [HarmonyPatch(typeof(CharacterSpawner), "spawnNightChar")]
    internal static class NightmareNightPopulation
    {
        private static readonly MethodInfo SpawnNightChar = AccessTools.Method(typeof(CharacterSpawner), "spawnNightChar");
        private static readonly Dictionary<Location, List<GameObject>> Homes = new Dictionary<Location, List<GameObject>>();
        private static readonly Dictionary<(Location, NightScenario), List<Slot>> Rosters = new Dictionary<(Location, NightScenario), List<Slot>>();
        private static readonly Dictionary<int, Slot> Creatures = new Dictionary<int, Slot>();

        // Set while the native method runs for one hideout. Unity calls the spawner on the main thread.
        private static Location _home; // process-scoped: restored after SpawnAt
        private static GameObject _body; // process-scoped: restored after SpawnAt
        private static Location _localArea; // process-scoped: restored after SpawnAt
        private static Biome _biome; // process-scoped: restored after SpawnAt
        private static float _multiplier; // process-scoped: assigned on every SpawnAt
        private static bool _spawned; // process-scoped: assigned on every SpawnAt
        private static bool _insideSpawnAround; // process-scoped: restored after SpawnAround

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        internal static void Reset()
        {
            if (_body == null)
                Homes.Clear();
            Rosters.Clear();
            Creatures.Clear();
        }

        internal static bool UseOriginalOrSpawn(CharacterSpawner spawner)
        {
            if (_body != null)
                return true;
            if (ClientWorldHelper.IsClient)
                return false;

            LanNetworkManager net = ModRuntime.Network;
            bool hosting = net != null && net.Role == NetworkRole.Host;
            if (!hosting && CoopBalance.NightMonsterMultiplier <= 1f)
                return true;
            if (!spawner.spawnNocturnalCharacters)
                return false;

            NightBaseBodies.FillByHideout(hosting ? net : null, Homes);
            foreach (var entry in Homes)
            {
                List<GameObject> bodies = entry.Value;
                if (bodies.Count == 0)
                    continue;
                float multiplier = CoopBalance.NightMonsterMultiplierFor(bodies.Count);
                int attempts = NightHideoutQuota.TakeSpawnsThisTick(entry.Key, multiplier);
                for (int i = 0; i < attempts; i++)
                {
                    GameObject body = bodies.Count == 1 ? bodies[0] : bodies[Random.Range(0, bodies.Count)];
                    if (!SpawnAt(spawner, entry.Key, body, multiplier))
                        break;
                }
            }
            return false;
        }

        private static bool SpawnAt(CharacterSpawner spawner, Location home, GameObject body, float multiplier)
        {
            _home = home;
            _body = body;
            _multiplier = multiplier;
            _spawned = false;
            bool previousNightSpawn = NightSpawnGetFreeSpotPatch.InsideNightSpawn;
            NightSpawnGetFreeSpotPatch.InsideNightSpawn = true;
            try
            {
                bool local = Player.Instance != null && body == Player.Instance.gameObject;
                WhereAmI area = local ? Player.Instance.whereAmI : null;
                _localArea = local ? area.location : Location.getAtPos(body.transform.position, canBeSubLocation: true);
                _biome = local ? area.currentBiome : Biome.getBiomeAtPos(body.transform.position);
                // Invoke through Harmony again. The active body lets this call enter the native method.
                SpawnNightChar.Invoke(spawner, null);
                return _spawned;
            }
            finally
            {
                NightSpawnGetFreeSpotPatch.InsideNightSpawn = previousNightSpawn;
                _body = null;
                _home = null;
                _localArea = null;
                _biome = null;
            }
        }

        private static List<Slot> GetRoster(NightScenario scenario)
        {
            if (_body == null)
                return scenario.characters;
            var key = (_home, scenario);
            if (!Rosters.TryGetValue(key, out var roster))
            {
                roster = new List<Slot>(scenario.characters.Count);
                foreach (Slot slot in scenario.characters)
                    roster.Add(slot == null ? null : new Slot { characterName = slot.characterName, amount = slot.amount });
                Rosters.Add(key, roster);
            }
            return roster;
        }

        private static bool InOutsideLocation(OutsideLocations locations) => _body == null && locations.playerInOutsideLocation;
        private static bool Dreaming(Dreams dreams) => _body == null && dreams.dreaming;
        private static Location BigLocation(WhereAmI area) => _body != null ? _home : area.bigLocation;
        private static Location LocalArea(WhereAmI area) => _body != null ? _localArea : area.location;
        private static Biome CurrentBiome(WhereAmI area) => _body != null ? _biome : area.currentBiome;
        private static GameObject Body(Player player) => _body != null ? _body : player.gameObject;

        private static int Capacity(Slot entry)
            => _body != null ? CoopBalance.ScaledNightAmount(entry.amount, _multiplier) : entry.amount;

        private static void AttackPlayer(Character character)
        {
            if (_body == null)
                character.attackPlayer();
            else
                PlayerTargetArbiter.Commit(character, _body.transform, "nightmare night spawn");
        }

        private static Character SpawnAround(CharacterSpawner spawner, GameObject body, Vector3 position,
            float radius, string type, bool nocturnal, bool attackPlayer, bool relentless, bool canSpawnInside, Slot entry)
        {
            bool previous = _insideSpawnAround;
            _insideSpawnAround = _body != null;
            try
            {
                Character character = spawner.spawnCharacterAround(body, position, radius, type,
                    nocturnal, attackPlayer && !_insideSpawnAround, relentless, canSpawnInside);
                if (_insideSpawnAround && character != null)
                {
                    if (attackPlayer)
                        PlayerTargetArbiter.Commit(character, body.transform, "nightmare night roster spawn");
                    Creatures[character.GetInstanceID()] = entry;
                    _spawned = true;
                    ModRuntime.LegacyInfo($"[NightSpawn] RN {type} at {_home.name}");
                }
                return character;
            }
            finally { _insideSpawnAround = previous; }
        }

        internal static bool Release(Character character)
        {
            if (character == null || !Creatures.TryGetValue(character.GetInstanceID(), out Slot slot))
                return false;
            Creatures.Remove(character.GetInstanceID());
            if (!Core.isDay())
                slot.spawned = Mathf.Clamp(slot.spawned - 1, 0, 100);
            return true;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            Replace(code, AccessTools.Field(typeof(OutsideLocations), nameof(OutsideLocations.playerInOutsideLocation)), nameof(InOutsideLocation), 1);
            Replace(code, AccessTools.Field(typeof(Dreams), nameof(Dreams.dreaming)), nameof(Dreaming), 1);
            Replace(code, AccessTools.PropertyGetter(typeof(WhereAmI), nameof(WhereAmI.bigLocation)), nameof(BigLocation), 2);
            Replace(code, AccessTools.Field(typeof(WhereAmI), nameof(WhereAmI.location)), nameof(LocalArea), 6);
            Replace(code, AccessTools.Field(typeof(WhereAmI), nameof(WhereAmI.currentBiome)), nameof(CurrentBiome), 1);
            Replace(code, AccessTools.Field(typeof(NightScenario), nameof(NightScenario.characters)), nameof(GetRoster), 2);
            Replace(code, AccessTools.Method(typeof(Character), "attackPlayer"), nameof(AttackPlayer), 1);
            Replace(code, AccessTools.PropertyGetter(typeof(Component), nameof(Component.gameObject)), nameof(Body), 1,
                AccessTools.PropertyGetter(typeof(Player), nameof(Player.Instance)));

            // Scale the two capacity comparisons. RN's other reads compare the unscaled rule
            // values, such as amount == 1 for the Ironman free-spawn roll.
            FieldInfo amount = AccessTools.Field(typeof(Slot), nameof(Slot.amount));
            FieldInfo spawned = AccessTools.Field(typeof(Slot), nameof(Slot.spawned));
            int comparisons = 0;
            for (int i = 3; i < code.Count; i++)
            {
                if (!code[i].LoadsField(amount) || !code[i - 2].LoadsField(spawned))
                    continue;
                Redirect(code[i], nameof(Capacity));
                comparisons++;
            }
            if (comparisons != 2)
                throw new InvalidOperationException("Reoccurring Nightmare spawn capacity comparisons changed.");

            MethodInfo spawn = AccessTools.Method(typeof(CharacterSpawner), nameof(CharacterSpawner.spawnCharacterAround));
            int call = code.FindIndex(op => op.Calls(spawn));
            FieldInfo name = AccessTools.Field(typeof(Slot), nameof(Slot.characterName));
            if (call < 6 || !code[call - 5].LoadsField(name) || !code[call - 6].IsLdloc())
                throw new InvalidOperationException("Reoccurring Nightmare spawn roster entry changed.");
            var loadEntry = new CodeInstruction(code[call - 6].opcode, code[call - 6].operand);
            Redirect(code[call], nameof(SpawnAround));
            code.Insert(call, loadEntry);
            return code;
        }

        private static void Replace(List<CodeInstruction> code, MemberInfo original, string method, int expected, MethodInfo after = null)
        {
            int count = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!Equals(code[i].operand, original) || (after != null && (i == 0 || !code[i - 1].Calls(after))))
                    continue;
                Redirect(code[i], method);
                count++;
            }
            if (count != expected)
                throw new InvalidOperationException($"Reoccurring Nightmare night spawn hook {method} matched {count}, expected {expected}.");
        }

        private static void Redirect(CodeInstruction operation, string method)
        {
            operation.opcode = OpCodes.Call;
            operation.operand = AccessTools.Method(typeof(NightmareNightPopulation), method);
        }

        [HarmonyPatch(typeof(NightScenarios), "setCurrentScenario")]
        private static class SelectScenario
        {
            private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var code = new List<CodeInstruction>(instructions);
                Replace(code, AccessTools.PropertyGetter(typeof(WhereAmI), nameof(WhereAmI.bigLocation)), nameof(BigLocation), 2);
                Replace(code, AccessTools.Field(typeof(WhereAmI), nameof(WhereAmI.currentBiome)), nameof(CurrentBiome), 6);
                return code;
            }
        }

        // The nested placement method also reads the host's local area, waypoints, and dream flag.
        [HarmonyPatch(typeof(CharacterSpawner), nameof(CharacterSpawner.spawnCharacterAround))]
        private static class Placement
        {
            private static bool Prepare() => InstalledGame.NightmareCoopEnabled;
            private static Location PlacementHome(WhereAmI area, GameObject anchor)
            {
                if (_insideSpawnAround)
                    return _home;
                if (!IsRemote(anchor))
                    return area.bigLocation;
                Location location = Location.getAtPos(anchor.transform.position);
                return location != null && location.bigLocation != null ? location.bigLocation : location;
            }

            private static Location PlacementArea(WhereAmI area, GameObject anchor)
            {
                if (_insideSpawnAround)
                    return _localArea;
                return IsRemote(anchor) ? Location.getAtPos(anchor.transform.position, canBeSubLocation: true) : area.location;
            }

            private static bool PlacementDream(Dreams dreams, GameObject anchor)
                => !_insideSpawnAround && !IsRemote(anchor) && dreams.dreaming;

            private static bool IsRemote(GameObject anchor)
                => anchor != null && anchor.TryGetComponent(out RemotePlayerProxy _);

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var code = new List<CodeInstruction>(instructions);
                int homes = 0, areas = 0, dream = 0;
                var homeGetter = AccessTools.PropertyGetter(typeof(WhereAmI), nameof(WhereAmI.bigLocation));
                var area = AccessTools.Field(typeof(WhereAmI), nameof(WhereAmI.location));
                var dreaming = AccessTools.Field(typeof(Dreams), nameof(Dreams.dreaming));
                for (int i = code.Count - 1; i >= 0; i--)
                {
                    CodeInstruction op = code[i];
                    string method;
                    if (op.Calls(homeGetter)) { method = nameof(PlacementHome); homes++; }
                    else if (op.LoadsField(area)) { method = nameof(PlacementArea); areas++; }
                    else if (op.LoadsField(dreaming)) { method = nameof(PlacementDream); dream++; }
                    else continue;
                    op.opcode = OpCodes.Call;
                    op.operand = AccessTools.Method(typeof(Placement), method);
                    code.Insert(i, new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(op));
                }
                if (homes != 4 || areas != 2 || dream != 1)
                    throw new InvalidOperationException("Reoccurring Nightmare native night placement hooks changed.");
                return code;
            }
        }
    }

    [HarmonyPatch(typeof(CharacterSpawner), nameof(CharacterSpawner.removeFromNightChars))]
    internal static class NightmareNightPopulationReleasePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;
        private static bool Prefix(Character _character) => !NightmareNightPopulation.Release(_character);
    }
}
