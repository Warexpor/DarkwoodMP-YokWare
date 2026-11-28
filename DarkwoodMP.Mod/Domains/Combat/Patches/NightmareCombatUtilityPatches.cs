using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// PLAYER-07: Suppresses client-side Swamper1 ambush spawns inside Feeder.onClick and runs
    /// the authoritative 1% ambush roll on the host when a remote peer activates the feeder.
    /// </summary>
    [HarmonyPatch(typeof(Feeder), nameof(Feeder.onClick))]
    internal static class NightmareFeederClickPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static GameObject SpawnFeederAmbush(string path, Vector3 position, Quaternion rotation,
            GameObject parent, bool worldSpace)
            => ClientWorldHelper.IsClient ? null : Core.AddPrefab(path, position, rotation, parent, worldSpace);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo addPrefab = AccessTools.Method(typeof(Core), nameof(Core.AddPrefab),
                new[] { typeof(string), typeof(Vector3), typeof(Quaternion), typeof(GameObject), typeof(bool) });
            MethodInfo replacement = AccessTools.Method(typeof(NightmareFeederClickPatch), nameof(SpawnFeederAmbush));
            int matches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(addPrefab))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = replacement;
                matches++;
            }
            if (matches != 1)
                throw new InvalidOperationException("Nightmare Feeder.onClick expected 1 Core.AddPrefab, found " + matches);
            return code;
        }

        internal static void TryHostAmbush(LanNetworkManager net, int actorId, Feeder feeder)
        {
            GameProfile profile = Core.currentProfile;
            if (feeder == null || profile == null || actorId <= 0 || !net.IsPeerReadyForGameplay(actorId))
                return;
            if (!(profile.bool1 || profile.bool2 || profile.bool3 || profile.int3 == 1))
                return;
            if (UnityEngine.Random.Range(0f, 1f) >= 0.01f)
                return;
            RemotePlayerProxy proxy = net.GetProxy(actorId);
            if (proxy == null || proxy.CachedCharBase?.alive != true)
                return;

            Vector3 position = feeder.transform.position + Vector3.up * 2f;
            GameObject go = Core.AddPrefab("Characters/Swamper1", position, Quaternion.Euler(90f, 0f, 0f), null);
            Character swamper = go != null ? go.GetComponent<Character>() : null;
            if (swamper == null)
                return;
            swamper.transform.localScale *= 0.8f;
            swamper.jumping = true;
            swamper.speedModifier = 1.1f;
            swamper.canAttackDoor = true;
            swamper.canOpenDoor = true;
            swamper.wantToJumpThroughWindow = true;
            swamper.isActive = true;
            PlayerTargetArbiter.Commit(swamper, proxy.transform, "Nightmare feeder ambush");
            Singleton<Controller>.Instance?.waitFramesAndRun(delegate
            {
                if (swamper != null && swamper.gameObject != null && swamper.inventory != null)
                    swamper.inventory.addItemType("humanFinger_01", 1);
            }, 2);
        }
    }

    /// <summary>
    /// COMBAT-01 / COMBAT-15: Prevents client Rabbit replicas from running RN's local
    /// inventory.clear() / meat loot roll in Rabbit.Start; host owns corpse inventories.
    /// </summary>
    [HarmonyPatch(typeof(Rabbit), nameof(Rabbit.Start))]
    internal static class NightmareRabbitLootPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static float RollForLoot(float min, float max)
            => ClientWorldHelper.IsClient ? 1f : UnityEngine.Random.Range(min, max);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo range = AccessTools.Method(typeof(UnityEngine.Random), nameof(UnityEngine.Random.Range),
                new[] { typeof(float), typeof(float) });
            MethodInfo replacement = AccessTools.Method(typeof(NightmareRabbitLootPatch), nameof(RollForLoot));
            int matches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(range))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = replacement;
                matches++;
                break;
            }
            if (matches != 1)
                throw new InvalidOperationException("Nightmare Rabbit.Start expected Random.Range gate");
            return code;
        }
    }

    /// <summary>
    /// COMBAT-15: Suppresses client-side Supernature rabbit contact bites; the host
    /// resolves contact bites against remote proxies in HostOnCollideWithProxyPatch.
    /// </summary>
    [HarmonyPatch(typeof(Character), "onCollideWith", new[] { typeof(Collider) })]
    internal static class NightmareClientRabbitBiteSuppressPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(Character __instance)
            => !(ClientWorldHelper.IsClient && __instance is Rabbit);
    }

    /// <summary>
    /// COMBAT-01: Suppresses client-side RN spawnCharacterAround rolls inside Character.init
    /// and Character.Start so clients do not spawn phantom Centipedes/Chompers locally.
    /// </summary>
    [HarmonyPatch]
    internal static class NightmareCharacterInitSpawnGuardPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Character), nameof(Character.init));
            yield return AccessTools.Method(typeof(Character), nameof(Character.Start));
        }

        private static Character SpawnOnlyOnHost(CharacterSpawner spawner, GameObject destGO, Vector3 offset,
            float distance, string type, bool nocturnal, bool attackPlayer, bool relentlessPursuit, bool canSpawnInside)
            => ClientWorldHelper.IsClient
                ? null
                : spawner.spawnCharacterAround(destGO, offset, distance, type, nocturnal, attackPlayer, relentlessPursuit, canSpawnInside);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo spawn = AccessTools.Method(typeof(CharacterSpawner), nameof(CharacterSpawner.spawnCharacterAround));
            MethodInfo hook = AccessTools.Method(typeof(NightmareCharacterInitSpawnGuardPatch), nameof(SpawnOnlyOnHost));
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(spawn))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = hook;
            }
            return code;
        }
    }

    /// <summary>
    /// COMBAT-12: Prevents clients from running local ShadowArmor.checkIfInLight ticks on
    /// shared world armor (non-player); host owns armor health, aggro, and damage particles.
    /// </summary>
    [HarmonyPatch(typeof(ShadowArmor), "checkIfInLight")]
    internal static class NightmareClientShadowArmorCheckGuardPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(ShadowArmor __instance)
            => !(ClientWorldHelper.IsClient && __instance != null && __instance.GetComponentInParent<Player>() == null);
    }

    /// <summary>
    /// COMBAT-08: Prevents clients from running RN's per-frame Flare.Update speedModifier
    /// and ClipFps slowdown on host-synced enemies; host drives enemy movement and animation.
    /// </summary>
    [HarmonyPatch(typeof(Flare), "Update")]
    internal static class NightmareClientFlareSlowdownGuardPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix() => !ClientWorldHelper.IsClient;
    }

    /// <summary>
    /// COMBAT-06: Suppresses client-side lingering campfire spawns from homemade flamethrower
    /// flames so only the host rolls and commits them.
    /// </summary>
    [HarmonyPatch(typeof(Flame), "onCollideWith")]
    internal static class NightmareClientFlameCampfireGuardPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static GameObject SpawnCampfireHostOnly(string path, Vector3 pos, Quaternion rot, GameObject parent, bool worldSpace)
            => ClientWorldHelper.IsClient ? null : Core.AddPrefab(path, pos, rot, parent, worldSpace);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo addPrefab = AccessTools.Method(typeof(Core), nameof(Core.AddPrefab),
                new[] { typeof(string), typeof(Vector3), typeof(Quaternion), typeof(GameObject), typeof(bool) });
            MethodInfo hook = AccessTools.Method(typeof(NightmareClientFlameCampfireGuardPatch), nameof(SpawnCampfireHostOnly));
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(addPrefab))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = hook;
            }
            return code;
        }
    }

    /// <summary>
    /// COMBAT-14: Fans out Kamikaze death spore poison (20s/15s, 0.1f) to eligible living
    /// remote peers within 200 units when a Kamikaze dies on the host.
    /// </summary>
    [HarmonyPatch(typeof(Character), "die")]
    internal static class NightmareKamikazeSporeFanPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Postfix(Character __instance)
        {
            if (__instance == null || !__instance.dieOnContactWithTarget || __instance.dieAfterWakingUpTime <= 0f)
                return;
            if (!NetGuard.ConnectedHost(out LanNetworkManager net))
                return;
            Vector3 at = __instance.transform.position;
            float duration = Core.currentProfile != null && Core.currentProfile.difficulty >= GameProfile.Difficulty.hard ? 20f : 15f;
            var poison = new[]
            {
                new SensorEffectWire
                {
                    Type = (int)CharacterEffectType.poison,
                    Duration = duration,
                    Modifier = 0.1f,
                    Interval = 0.15f,
                    HasPoisonOverlay = true
                }
            };
            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
            {
                if (proxy == null || !net.IsPeerReadyForGameplay(proxy.PlayerId)
                    || proxy.CachedCharBase?.alive != true || DeathStateTracker.IsRemoteDown(proxy.PlayerId))
                    continue;
                if (Core.trueDistance(at, proxy.transform.position) <= 200f)
                {
                    net.SendDamagePlayer(proxy.PlayerId, new DamagePlayerMessage
                    {
                        Damage = 0,
                        AttackerPosX = at.x,
                        AttackerPosY = at.y,
                        AttackerPosZ = at.z,
                        ShowRedScreen = false,
                        NormalHit = false,
                        CanInterrupt = false,
                        Effects = poison
                    });
                }
            }
        }
    }

    /// <summary>
    /// COMBAT-19: Forwards RN enemy barks (maxAmmo == 451 in Character.doAttack) to nearby
    /// observers as transient world-anchored messages.
    /// </summary>
    [HarmonyPatch(typeof(Character), "doAttack")]
    internal static class NightmareEnemyBarkPatch
    {
        internal const string PrefixTag = "NightmareBark:";

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Postfix(Character __instance)
        {
            if (__instance == null || __instance.maxAmmo != 451 || !NetGuard.ConnectedHost(out LanNetworkManager net))
                return;
            Vector3 at = __instance.transform.position;
            int kind = 3;
            string n = __instance.gameObject.name;
            if (n.IndexOf("VillagerTorch", StringComparison.OrdinalIgnoreCase) >= 0)
                kind = Location.getAtPos(at)?.hideoutId == 1 ? 0 : 1;
            else if (n.IndexOf("ChomperBlack", StringComparison.OrdinalIgnoreCase) >= 0)
                kind = 2;

            string payload = PrefixTag
                + at.x.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + ":"
                + at.z.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + ":"
                + kind;
            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
            {
                if (proxy != null && net.IsPeerReadyForGameplay(proxy.PlayerId)
                    && Core.trueDistance(at, proxy.transform.position) <= 1500f)
                {
                    net.SendToPlayer(proxy.PlayerId, NetMessageType.PlayerSpecial,
                        w => new PlayerSpecialMessage { Method = payload }.Serialize(w),
                        LiteNetLib.DeliveryMethod.Unreliable);
                }
            }
        }

        internal static void ApplyClientBark(string method)
        {
            string[] parts = method.Substring(PrefixTag.Length).Split(':');
            if (parts.Length != 3
                || !float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x)
                || !float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float z)
                || !int.TryParse(parts[2], out int kind))
                return;
            Player p = Player.Instance;
            if (p == null)
                return;
            Vector3 at = new Vector3(x, p.transform.position.y, z);
            if (Core.trueDistance(p.transform.position, at) > 1500f)
                return;
            string text = kind == 0 ? "Burn!"
                : kind == 1 ? "You will burn!"
                : kind == 2 ? "..."
                : "You killed her!";
            Core.displayMessage(text, at, 4f);
        }
    }
}
