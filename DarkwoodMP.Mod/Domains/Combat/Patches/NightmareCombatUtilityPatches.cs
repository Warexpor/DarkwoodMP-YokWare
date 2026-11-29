using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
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
    /// shared world armor (non-player); on host, measures the 750f flashlight/aggro gate
    /// against the nearest living player instead of host-only Player.Instance.
    /// </summary>
    [HarmonyPatch(typeof(ShadowArmor), "checkIfInLight")]
    internal static class NightmareClientShadowArmorCheckGuardPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(ShadowArmor __instance)
            => !(ClientWorldHelper.IsClient && __instance != null && __instance.GetComponentInParent<Player>() == null);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var trueDist = AccessTools.Method(typeof(Core), nameof(Core.trueDistance), new[] { typeof(Transform), typeof(Transform) });
            var nearestDist = AccessTools.Method(typeof(NightmareClientShadowArmorCheckGuardPatch), nameof(NearestPlayerDistance));
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].Calls(trueDist))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = nearestDist;
                    break;
                }
            }
            return code;
        }

        private static float NearestPlayerDistance(Transform a, Transform localPlayer)
        {
            float best = localPlayer != null ? Core.trueDistance(a, localPlayer) : float.MaxValue;
            if (!NetGuard.ConnectedHost(out LanNetworkManager net) || a == null)
                return best;
            Vector3 pos = a.position;
            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
            {
                if (proxy == null || proxy.CachedCharBase == null || !proxy.CachedCharBase.alive)
                    continue;
                if (NightmareWorldPad.ScopeOf(proxy.transform) != NightmareWorldPad.ScopeOf(a))
                    continue;
                float d = Vector3.Distance(pos, proxy.transform.position);
                if (d < best)
                    best = d;
            }
            return best;
        }
    }

    /// <summary>
    /// COMBAT-07: Prevents clients from running RN's per-frame Flare.Update speedModifier
    /// and ClipFps slowdown on host-synced enemies; on host, tracks each character's base
    /// ClipFps so flare slow is non-compounding (0.75x) and restores cleanly on exit/death.
    /// </summary>
    [HarmonyPatch(typeof(Flare), "Update")]
    internal static class NightmareClientFlareSlowdownGuardPatch
    {
        private sealed class BaseFpsBox { public float BaseFps; }
        private static readonly ConditionalWeakTable<Character, BaseFpsBox> BaseFpsByChar = new(); // process-scoped: weak character keys

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix() => !ClientWorldHelper.IsClient;

        private static void Postfix(Flare __instance)
        {
            if (__instance == null || !NetGuard.ConnectedHost(out _))
                return;
            Vector3 pos = __instance.transform.position;
            Character[] all;
            int count = Sync.CharacterTracker.CopyAll(out all);
            for (int i = 0; i < count; i++)
            {
                Character c = all[i];
                if (c == null || c.animator == null || c.animator.CurrentClip == null)
                    continue;
                float dist = Core.trueDistance(pos, c.transform.position);
                if (dist <= 360f && c.alive)
                {
                    if (!BaseFpsByChar.TryGetValue(c, out BaseFpsBox box))
                    {
                        box = new BaseFpsBox { BaseFps = c.animator.ClipFps > 0f ? c.animator.ClipFps : c.animator.CurrentClip.fps };
                        BaseFpsByChar.Add(c, box);
                    }
                    c.animator.ClipFps = box.BaseFps * 0.75f;
                }
                else if (BaseFpsByChar.TryGetValue(c, out BaseFpsBox box))
                {
                    c.animator.ClipFps = box.BaseFps;
                    BaseFpsByChar.Remove(c);
                }
            }
        }
    }

    /// <summary>
    /// The host resolves the homemade flamethrower's persistent impact, including remote shots
    /// that hit the ground before encountering a creature.
    /// </summary>
    [HarmonyPatch(typeof(Flame), "onCollideWith")]
    internal static class NightmareFlameCampfirePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool UseNativeCampfire(Flame flame)
            => !NetGuard.Connected(out _) || Sync.PersonalPads.Contains(flame.transform);

        private static bool Prefix(Flame __instance, Transform __0)
        {
            if (__instance == null || !__instance.isActive || UseNativeCampfire(__instance)
                || !NetGuard.ConnectedHost(out var net))
                return true;

            FlameOrigin origin = __instance.GetComponent<FlameOrigin>();
            if (origin == null || origin.WeaponType != "weapon_flamethrower_homeMade")
                return true;

            var collided = Traverse.Create(__instance).Field("transformsAlreadyCollidedWith").GetValue<List<Transform>>();
            if (collided.Contains(__0))
                return false;
            Transform actor = origin.LocalShot ? Player.Instance?.transform : net.GetProxy(origin.PlayerId)?.transform;
            Vector3 at = __instance.transform.position;
            if (actor != null && Core.trueDistance(at, actor.position) > 160f && UnityEngine.Random.value < 0.08f)
            {
                Collider[] nearby = Sync.WorldQueryHelper.SharedOverlapBuf;
                int count = Physics.OverlapSphereNonAlloc(at, 80f, nearby);
                for (int i = 0; i < count; i++)
                {
                    Collider collider = nearby[i];
                    Explodes explosive = collider != null ? collider.GetComponent<Explodes>() : null;
                    if (explosive != null)
                    {
                        collided.Add(__0);
                        explosive.onActivate();
                        return false;
                    }
                    Liquid liquid = collider != null ? collider.GetComponent<Liquid>() : null;
                    if (liquid != null && liquid.flammable && collider.GetComponent<Burn>() == null)
                    {
                        collided.Add(__0);
                        liquid.startBurning();
                        return false;
                    }
                }
                NightmareFloorFire.SpawnFromImpact(net, at, origin.PlayerId);
            }

            if (!origin.HostImpactOnly)
                return true;
            // The shooter's original flame reports direct damage through the normal combat path.
            collided.Add(__0);
            return false;
        }

        private static float NativeCampfireRoll(Flame flame, float min, float max)
            => UseNativeCampfire(flame) ? UnityEngine.Random.Range(min, max) : max;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo range = AccessTools.Method(typeof(UnityEngine.Random), nameof(UnityEngine.Random.Range),
                new[] { typeof(float), typeof(float) });
            int roll = code.FindIndex(op => op.Calls(range));
            if (roll < 2 || code[roll - 2].opcode != OpCodes.Ldc_R4 || !Equals(code[roll - 2].operand, 0f)
                || code[roll - 1].opcode != OpCodes.Ldc_R4 || !Equals(code[roll - 1].operand, 1f))
                throw new InvalidOperationException("Nightmare Flame impact roll did not match v1.1g.");
            code[roll].operand = AccessTools.Method(typeof(NightmareFlameCampfirePatch), nameof(NativeCampfireRoll));
            code.Insert(roll - 2, new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[roll - 2]));
            return code;
        }
    }

    /// <summary>
    /// Mirrors the Kamikaze's lethal spore animation frame to every eligible defender.
    /// </summary>
    [HarmonyPatch(typeof(Character), "processAnims")]
    internal static class NightmareKamikazeSporeFanPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static readonly ConditionalWeakTable<Character, object> Emitted = new(); // process-scoped: weak character keys

        private static void Postfix(Character __instance, string ___deathAnim)
        {
            if (__instance == null || !__instance.dieOnContactWithTarget || __instance.dieAfterWakingUpTime <= 0f)
                return;
            if (__instance.alive)
            {
                Emitted.Remove(__instance);
                return;
            }
            var animator = __instance.animator;
            if (__instance.clipToPlay != ___deathAnim || animator?.CurrentClip == null
                || animator.CurrentFrame != (___deathAnim == "Boom" ? 1 : 32)
                || Emitted.TryGetValue(__instance, out _) || Sync.PersonalPads.Contains(__instance.transform))
                return;
            if (!NetGuard.ConnectedHost(out LanNetworkManager net))
                return;
            Emitted.Add(__instance, new object());
            Vector3 at = __instance.transform.position;
            Location location = __instance.transform.GetLocation();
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
                if (location != null && location.isOutsideLocation
                    && !proxy.transform.IsChildOf(location.transform)
                    && (!net.RemoteOutsideLocation.TryGetValue(proxy.PlayerId, out string pad) || pad != location.name))
                    continue;
                if (Core.trueDistance(at, proxy.transform.position) < 200f)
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
            LanguageCode lang = Language.CurrentLanguage();
            string text;
            if (kind == 0)
            {
                text = lang == LanguageCode.ES ? "¡Este es mi refugio. Muere!"
                    : lang == LanguageCode.RU ? "Это моё убежище. Сдохни!"
                    : lang == LanguageCode.PL ? "To moja kryjówka. Zdychaj!"
                    : lang == LanguageCode.DE ? "Das ist mein Versteck. Stirb!"
                    : lang == LanguageCode.ZH ? "这是我的藏身处。去死吧！"
                    : "This is my hideout. Die!";
            }
            else if (kind == 1)
            {
                text = lang == LanguageCode.ES ? "¡Maldito feo de mierda!"
                    : lang == LanguageCode.RU ? "Ёбаный урод!"
                    : lang == LanguageCode.PL ? "Ty brzydki skurwysynu!"
                    : lang == LanguageCode.DE ? "Du hässlicher Scheißkerl!"
                    : lang == LanguageCode.ZH ? "你这个丑陋的混蛋！"
                    : "You ugly fuck!";
            }
            else if (kind == 2)
            {
                text = lang == LanguageCode.ES ? "¡VUELVE A LA CAMA, AHORA MISMO!"
                    : lang == LanguageCode.RU ? "ВЕРНИСЬ В КРОВАТЬ, ЖИВО!"
                    : lang == LanguageCode.PL ? "WRACAJ DO ŁÓŻKA, NATYCHMIAST!"
                    : lang == LanguageCode.DE ? "KOMM SOFORT ZURÜCK INS BETT!"
                    : lang == LanguageCode.ZH ? "立刻回床上来！"
                    : "COME BACK TO BED, NOW!";
            }
            else
            {
                text = lang == LanguageCode.ES ? "¡MATASTE A NUESTRA CERDA!"
                    : lang == LanguageCode.RU ? "ТЫ УБИЛ НАШУ СВИНЬЮ!"
                    : lang == LanguageCode.PL ? "ZABIŁEŚ NASZĄ LOCHĘ!"
                    : lang == LanguageCode.DE ? "DU HAST UNSERE SAU GETÖTET!"
                    : lang == LanguageCode.ZH ? "你杀了我们的母猪！"
                    : "YOU KILLED OUR SOW!";
            }
            Core.displayMessage(text, at, 4f);
        }
    }

    /// <summary>
    /// COMBAT-11: Suppresses client-local RN Character.init random loot and unrequested
    /// ShadowArmor attachments on host-synced enemies so host snapshots own the outcome.
    /// </summary>
    [HarmonyPatch(typeof(Character), "init")]
    internal static class NightmareClientCharacterInitGuardPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(Character __instance, out bool __state)
        {
            __state = __instance != null && __instance.GetComponent<ShadowArmor>() != null;
        }

        private static void Postfix(Character __instance, bool __state)
        {
            if (__instance == null || !ClientWorldHelper.IsClient || Sync.PersonalPads.Contains(__instance.transform))
                return;
            if (__instance.GetComponent<NPC>() != null)
                return;
            if (!__state)
            {
                ShadowArmor added = __instance.GetComponent<ShadowArmor>();
                if (added != null)
                {
                    if (__instance.shadowArmor == added)
                        __instance.shadowArmor = null;
                    UnityEngine.Object.Destroy(added);
                }
            }
            if (__instance.inventory != null)
                __instance.inventory.clear();
        }
    }

    /// <summary>
    /// COMBAT-03: Preserves RN Cook 1.25x effect duration for remote actors on host.
    /// </summary>
    [HarmonyPatch(typeof(CharacterEffects), nameof(CharacterEffects.activate),
        new[] { typeof(CharacterEffectType), typeof(float), typeof(float) })]
    internal static class NightmareCookEffectPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var cook = AccessTools.PropertyGetter(typeof(PlayerSkills), nameof(PlayerSkills.Cook));
            int call = code.FindIndex(op => op.Calls(cook));
            if (call < 0)
                throw new InvalidOperationException("Reoccurring Nightmare Cook duration gate changed.");
            code[call].opcode = OpCodes.Call;
            code[call].operand = AccessTools.Method(typeof(NightmareCookEffectPatch), nameof(ActorHasCook));
            return code;
        }

        private static bool ActorHasCook(PlayerSkills local)
        {
            int actorId = Sync.GeFireActorContext.PeekOr(0);
            if (actorId > 0 && NetGuard.ConnectedHost(out LanNetworkManager net) && actorId != net.LocalPlayerId)
                return net.GetProxy(actorId)?.RemoteSkills.Contains("cook") == true;
            return local != null && local.Cook;
        }
    }

    /// <summary>
    /// COMBAT-06: Prevents remote Flame copies from reading local Player.Instance.currentItem
    /// in Flame.Start (contactDamage++ / betterMaterials applied authoritatively in PlayerFXNetHandlers).
    /// </summary>
    [HarmonyPatch(typeof(Flame), "Start")]
    internal static class NightmareRemoteFlameStartPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            var player = AccessTools.PropertyGetter(typeof(Player), nameof(Player.Instance));
            int firstPlayerRead = code.FindIndex(op => op.Calls(player));
            if (firstPlayerRead < 0 || code[code.Count - 1].opcode != OpCodes.Ret)
                throw new InvalidOperationException("Reoccurring Nightmare flame weapon check changed.");

            Label exit = generator.DefineLabel();
            code[code.Count - 1].labels.Add(exit);
            code.InsertRange(firstPlayerRead, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[firstPlayerRead]),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NightmareRemoteFlameStartPatch), nameof(UsesLocalWeapon))),
                new CodeInstruction(OpCodes.Brfalse, exit)
            });
            return code;
        }

        private static bool UsesLocalWeapon(Flame flame)
        {
            FlameOrigin origin = flame.GetComponent<FlameOrigin>();
            return origin == null || origin.LocalShot;
        }
    }
}
