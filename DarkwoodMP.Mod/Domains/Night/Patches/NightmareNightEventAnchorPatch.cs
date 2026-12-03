using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>Keep the overhaul's night rolls when a peer is home and the host is away.</summary>
    [HarmonyPatch(typeof(NightScenario), "checkFrequencies")]
    internal static class NightmareNightEventAnchorPatch
    {
        private struct Anchor
        {
            internal bool Active;
            internal Location Location;
            internal RemotePlayerProxy Proxy;
            internal ExperienceMachine Oven;
            internal RegionRoll RegionalRoll;
        }

        private sealed class RegionRoll
        {
            internal int Day;
            internal bool Eligible = true;
        }

        private static Anchor _anchor; // process-scoped: restored by the finalizer
        private static readonly List<KeyValuePair<Location, int>> Anchors = new List<KeyValuePair<Location, int>>(4); // process-scoped: cleared in Prefix
        private static readonly Dictionary<Location, RegionRoll> RegionRolls = new(); // reset-in: Reset

        internal static bool IsRegionalPass => _anchor.RegionalRoll != null;
        internal static void Reset() => RegionRolls.Clear();
        internal const string CueText = "NightmareEncounterText:";
        internal const string BrightenCue = "NightmareEncounterFlash";
        internal const string ClearCue = "NightmareEncounterClear";

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(out Anchor __state)
        {
            __state = _anchor;
            if (IsRegionalPass)
                return true;
            if (NightmareClockHold.HasActiveHold())
                return false;
            _anchor = default;
            if (!NetGuard.ConnectedHost(out var net) || LanNetworkManager.IsApplyingRemoteState || Core.isDay())
                return true;
            var host = Player.Instance;
            if (host == null || (host.alive && !DeathStateTracker.LocalNightDeath && NightEventAnchor.HostUsesVanilla()))
                return true;

            // With no occupied area, the original location gate should return, including when
            // the host is inside an outside-location pad.
            _anchor.Active = true;
            try
            {
                NightEventAnchor.Collect(Anchors);
                foreach (var entry in Anchors)
                {
                    RemotePlayerProxy proxy = net.GetProxy(entry.Value);
                    if (proxy == null || !net.IsPeerReadyForGameplay(entry.Value) || DeathStateTracker.IsRemoteDown(entry.Value))
                        continue;
                    _anchor.Location = entry.Key;
                    _anchor.Proxy = proxy;
                    if (proxy.RemoteHomeOven.HasValue)
                        _anchor.Oven = WorldQueryHelper.FindNearest<ExperienceMachine>(proxy.RemoteHomeOven.Value, 2f);
                    break;
                }
            }
            finally { Anchors.Clear(); }
            return true;
        }

        private static void Finalizer(Anchor __state) => _anchor = __state;

        private static void Postfix(NightScenario __instance)
        {
            if (IsRegionalPass || NightmareClockHold.HasActiveHold()
                || !NetGuard.ConnectedHost(out var net) || LanNetworkManager.IsApplyingRemoteState || Core.isDay())
                return;

            // Authored CustomEvents keep their one campaign-wide decision. The inline encounter
            // rolls use each occupied region's own cadence and target.
            var regions = new List<KeyValuePair<Location, int>>(4);
            NightEventAnchor.Collect(regions);
            int day = Core.currentProfile?.day ?? 0;
            Anchor parent = _anchor;
            try
            {
                foreach (var region in regions)
                {
                    int playerId = region.Value;
                    if (playerId == net.LocalPlayerId || playerId == parent.Proxy?.PlayerId
                        || !net.IsPeerReadyForGameplay(playerId) || DeathStateTracker.IsRemoteDown(playerId))
                        continue;
                    RemotePlayerProxy proxy = net.GetProxy(playerId);
                    if (proxy == null)
                        continue;
                    Location location = region.Key;
                    if (!RegionRolls.TryGetValue(location, out RegionRoll roll) || roll.Day != day)
                        RegionRolls[location] = roll = new RegionRoll { Day = day };
                    _anchor = new Anchor { Active = true, Location = location, Proxy = proxy, RegionalRoll = roll };
                    if (proxy.RemoteHomeOven.HasValue)
                        _anchor.Oven = WorldQueryHelper.FindNearest<ExperienceMachine>(proxy.RemoteHomeOven.Value, 2f);
                    __instance.checkFrequencies();
                }
            }
            finally { _anchor = parent; }
        }

        private static bool IsEncounterEligible(Controller controller)
            => _anchor.RegionalRoll?.Eligible ?? controller.skipTutorial;

        private static void SetEncounterEligible(Controller controller, bool value)
        {
            if (_anchor.RegionalRoll != null)
                _anchor.RegionalRoll.Eligible = value;
            else
                controller.skipTutorial = value;
        }

        private static int WorldMutator(GameProfile profile) => IsRegionalPass ? 0 : profile.int4;

        private static int EncounterPreference(string key)
            => IsRegionalPass && key == "heartbeat2" ? 0 : PlayerPrefs.GetInt(key);

        private static void ScheduleAnchored(Controller controller, Action action, int frames)
        {
            Anchor captured = _anchor;
            if (captured.Proxy == null)
            {
                controller.waitFramesAndRun(action, frames);
                return;
            }
            int day = Core.currentProfile?.day ?? 0;
            controller.waitFramesAndRun(() =>
            {
                if (controller != Singleton<Controller>.Instance || captured.Proxy == null
                    || Core.currentProfile?.day != day || Core.isDay())
                    return;
                if (frames == 600 && captured.RegionalRoll != null)
                {
                    captured.RegionalRoll.Eligible = true;
                    return;
                }
                Anchor previous = _anchor;
                _anchor = captured;
                try { action(); }
                finally { _anchor = previous; }
            }, frames);
        }

        internal static Character SpawnForActor(CharacterSpawner spawner, GameObject target, Vector3 offset,
            float distance, string type, bool nocturnal, bool attackPlayer, bool relentlessPursuit, bool canSpawnInside)
        {
            RemotePlayerProxy proxy = _anchor.Proxy;
            bool remoteTarget = proxy != null && attackPlayer;
            Character spawned = spawner.spawnCharacterAround(target, offset, distance, type, nocturnal,
                attackPlayer && !remoteTarget, relentlessPursuit, canSpawnInside);
            if (spawned != null && remoteTarget)
                PlayerTargetArbiter.Commit(spawned, proxy.transform, "Nightmare night encounter");
            return spawned;
        }

        private static Location LocationForEvent(WhereAmI area)
            => _anchor.Active ? _anchor.Location : area.location;

        internal static Transform TransformForEvent(Player player)
            => _anchor.Proxy != null ? _anchor.Proxy.transform : player.transform;

        private static Transform CachedTransformForEvent(Player player)
            => _anchor.Proxy != null ? _anchor.Proxy.transform : player._transform;

        internal static GameObject BodyForEvent(Player player)
            => _anchor.Proxy != null ? _anchor.Proxy.gameObject : player.gameObject;

        private static ExperienceMachine OvenForEvent(Player player)
            => _anchor.Active ? _anchor.Oven : player.experienceMachine;

        private static bool IsInsideForEvent(CharBase player)
            => _anchor.Proxy != null
                ? Ground.getGround(_anchor.Proxy.transform.position)?.isInside == true
                : player.isInside;

        internal static CharacterMessage DisplayForActor(CharBase player, string message, bool centered, bool epilogue)
        {
            if (_anchor.Proxy == null)
                return player.displayMessage(message, centered, epilogue);
            SendActorCue(CueText + message);
            return null;
        }

        internal static void FlashForActor(UI ui, Color color, float duration)
        {
            if (_anchor.Proxy == null)
                ui.tweenBlackScreenTop(color, duration);
            else
                SendActorCue(color.a > 0f ? BrightenCue : ClearCue);
        }

        private static void SendActorCue(string method)
        {
            if (NetGuard.ConnectedHost(out var net))
                net.SendToPlayer(_anchor.Proxy.PlayerId, NetMessageType.PlayerSpecial,
                    w => new PlayerSpecialMessage { Method = method }.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal static void InvokeForActor(MonoBehaviour owner, string method, float delay)
        {
            Anchor captured = _anchor;
            if (captured.Proxy == null || method != "spawnKamikaze" || owner is not NightScenario scenario)
            {
                owner.Invoke(method, delay);
                return;
            }
            Controller controller = Singleton<Controller>.Instance;
            int day = Core.currentProfile?.day ?? 0;
            controller.Invoke(() =>
            {
                if (controller != Singleton<Controller>.Instance || captured.Proxy == null || scenario == null
                    || Core.currentProfile?.day != day || Core.isDay())
                    return;
                Anchor previous = _anchor;
                _anchor = captured;
                try { Traverse.Create(scenario).Method("spawnKamikaze").GetValue(); }
                finally { _anchor = previous; }
            }, delay, timeScaleDependent: true);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            var code = new List<CodeInstruction>(instructions);
            Replace(code, AccessTools.Field(typeof(WhereAmI), nameof(WhereAmI.location)), nameof(LocationForEvent), 21);
            Replace(code, AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform)), nameof(TransformForEvent), 9, true);
            Replace(code, AccessTools.PropertyGetter(typeof(Component), nameof(Component.gameObject)), nameof(BodyForEvent), 33, true);
            Replace(code, AccessTools.Field(typeof(Player), nameof(Player._transform)), nameof(CachedTransformForEvent), 7, true);
            Replace(code, AccessTools.Field(typeof(Player), nameof(Player.experienceMachine)), nameof(OvenForEvent), 4, true);
            Replace(code, AccessTools.Field(typeof(CharBase), nameof(CharBase.isInside)), nameof(IsInsideForEvent), 1, true);

            var eligible = AccessTools.Field(typeof(Controller), nameof(Controller.skipTutorial));
            var currentEvent = AccessTools.Field(typeof(NightScenario), nameof(NightScenario.currentEvent));
            var mutator = AccessTools.Field(typeof(GameProfile), nameof(GameProfile.int4));
            var readPreference = AccessTools.Method(typeof(PlayerPrefs), nameof(PlayerPrefs.GetInt), new[] { typeof(string) });
            var wait = AccessTools.Method(typeof(Controller), nameof(Controller.waitFramesAndRun), new[] { typeof(Action), typeof(int) });
            var spawn = AccessTools.Method(typeof(CharacterSpawner), nameof(CharacterSpawner.spawnCharacterAround));
            var display = AccessTools.Method(typeof(CharBase), nameof(CharBase.displayMessage));
            var flash = AccessTools.Method(typeof(UI), nameof(UI.tweenBlackScreenTop));
            if (eligible == null || currentEvent == null || mutator == null || readPreference == null
                || wait == null || spawn == null || display == null || flash == null)
                throw new InvalidOperationException("Nightmare night encounter dependencies did not bind.");
            for (int i = 0; i < code.Count; i++)
            {
                var op = code[i];
                string replacement = null;
                if (Equals(op.operand, eligible))
                    replacement = op.opcode == OpCodes.Stfld ? nameof(SetEncounterEligible) : nameof(IsEncounterEligible);
                else if (Equals(op.operand, mutator))
                    replacement = nameof(WorldMutator);
                else if (op.Calls(readPreference))
                    replacement = nameof(EncounterPreference);
                else if (op.Calls(wait))
                    replacement = nameof(ScheduleAnchored);
                else if (op.Calls(spawn))
                    replacement = nameof(SpawnForActor);
                else if (op.Calls(display))
                    replacement = nameof(DisplayForActor);
                else if (op.Calls(flash))
                    replacement = nameof(FlashForActor);
                if (replacement != null)
                {
                    op.opcode = OpCodes.Call;
                    op.operand = AccessTools.Method(typeof(NightmareNightEventAnchorPatch), replacement);
                }
            }

            int eventLoad = code.FindIndex(op => op.opcode == OpCodes.Ldfld && Equals(op.operand, currentEvent));
            if (eventLoad < 1 || code[eventLoad - 1].opcode != OpCodes.Ldarg_0)
                throw new InvalidOperationException("Nightmare night encounter boundary did not match v1.1g.");
            int entry = eventLoad - 1;
            var runAuthored = new CodeInstruction(OpCodes.Call,
                AccessTools.PropertyGetter(typeof(NightmareNightEventAnchorPatch), nameof(IsRegionalPass)))
                .MoveLabelsFrom(code[entry]);
            var continueAt = il.DefineLabel();
            code[entry].labels.Add(continueAt);
            code.InsertRange(entry, new[] { runAuthored, new CodeInstruction(OpCodes.Brfalse, continueAt), new CodeInstruction(OpCodes.Ret) });
            return code;
        }

        private static void Replace(List<CodeInstruction> code, MemberInfo original, string replacement, int expected,
            bool directlyFromPlayer = false)
        {
            var localPlayer = AccessTools.PropertyGetter(typeof(Player), nameof(Player.Instance));
            var hook = AccessTools.Method(typeof(NightmareNightEventAnchorPatch), replacement);
            int count = 0;
            for (int i = 1; i < code.Count; i++)
            {
                if (!Equals(code[i].operand, original) || (directlyFromPlayer && !code[i - 1].Calls(localPlayer)))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = hook;
                count++;
            }
            if (count != expected)
                throw new InvalidOperationException($"Reoccurring Nightmare night event hook {replacement} matched {count}, expected {expected}.");
        }
    }

    [HarmonyPatch]
    internal static class NightmareNightEventCallbacksPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            const BindingFlags methods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
                | BindingFlags.Static | BindingFlags.DeclaredOnly;
            Type scenario = typeof(NightScenario);
            yield return AccessTools.Method(scenario, "spawnKamikaze");
            foreach (MethodInfo method in scenario.GetMethods(methods))
                if (method.Name.StartsWith("<checkFrequencies>", StringComparison.Ordinal))
                    yield return method;
            foreach (Type closure in scenario.GetNestedTypes(BindingFlags.NonPublic))
                foreach (MethodInfo method in closure.GetMethods(methods))
                    if (method.Name.StartsWith("<checkFrequencies>", StringComparison.Ordinal))
                        yield return method;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var player = AccessTools.PropertyGetter(typeof(Player), nameof(Player.Instance));
            var transform = AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform));
            var body = AccessTools.PropertyGetter(typeof(Component), nameof(Component.gameObject));
            var display = AccessTools.Method(typeof(CharBase), nameof(CharBase.displayMessage));
            var flash = AccessTools.Method(typeof(UI), nameof(UI.tweenBlackScreenTop));
            var invoke = AccessTools.Method(typeof(MonoBehaviour), nameof(MonoBehaviour.Invoke), new[] { typeof(string), typeof(float) });
            var spawn = AccessTools.Method(typeof(CharacterSpawner), nameof(CharacterSpawner.spawnCharacterAround));
            for (int i = 0; i < code.Count; i++)
            {
                CodeInstruction op = code[i];
                string replacement = null;
                if (i > 0 && code[i - 1].Calls(player) && op.Calls(transform))
                    replacement = nameof(NightmareNightEventAnchorPatch.TransformForEvent);
                else if (i > 0 && code[i - 1].Calls(player) && op.Calls(body))
                    replacement = nameof(NightmareNightEventAnchorPatch.BodyForEvent);
                else if (op.Calls(display))
                    replacement = nameof(NightmareNightEventAnchorPatch.DisplayForActor);
                else if (op.Calls(flash))
                    replacement = nameof(NightmareNightEventAnchorPatch.FlashForActor);
                else if (op.Calls(invoke))
                    replacement = nameof(NightmareNightEventAnchorPatch.InvokeForActor);
                else if (op.Calls(spawn))
                    replacement = nameof(NightmareNightEventAnchorPatch.SpawnForActor);
                if (replacement != null)
                {
                    op.opcode = OpCodes.Call;
                    op.operand = AccessTools.Method(typeof(NightmareNightEventAnchorPatch), replacement);
                }
            }
            return code;
        }
    }

    /// <summary>
    /// NIGHT-25: Wolfman night departure checks whether any living player in the hideout
    /// has line of sight to him, not only the host.
    /// </summary>
    [HarmonyPatch(typeof(NightScenario), nameof(NightScenario.fireEvent))]
    internal static class NightmareWolfmanDeparturePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool AnyPlayerSeesWolf(Player host, Transform wolf, bool canBeFarAway, int radius)
        {
            if (host != null && host.isInSight(wolf, canBeFarAway, radius))
                return true;
            if (wolf == null || !NetGuard.ConnectedHost(out LanNetworkManager net))
                return false;
            float maxDist = radius > 0 ? radius : (canBeFarAway ? 1200f : 600f);
            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
            {
                if (proxy == null || !net.IsPeerReadyForGameplay(proxy.PlayerId)
                    || proxy.CachedCharBase?.alive != true || DeathStateTracker.IsRemoteNightDead(proxy.PlayerId))
                    continue;
                if (Core.trueDistance(proxy.transform.position, wolf.position) <= maxDist)
                    return true;
            }
            return false;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo isInSight = AccessTools.Method(typeof(Player), nameof(Player.isInSight),
                new[] { typeof(Transform), typeof(bool), typeof(int) });
            MethodInfo replacement = AccessTools.Method(typeof(NightmareWolfmanDeparturePatch), nameof(AnyPlayerSeesWolf));
            int matches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(isInSight))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = replacement;
                matches++;
            }
            if (matches != 1)
                throw new InvalidOperationException("Nightmare NightScenario.fireEvent expected 1 isInSight, found " + matches);
            return code;
        }
    }
}
