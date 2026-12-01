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
    [HarmonyPatch(typeof(Item), nameof(Item.openInventory))]
    internal static class NightmareContainerOpenPatch
    {
        internal const string MessagePrefix = "NightmareContainer:";
        private const float OpenReplyWindow = 8f;
        /// <summary>Extra XZ reach slack on host checks for remote proxy interpolation lag.</summary>
        internal const float RemoteProxyReachLagMargin = 45f;
        internal static readonly AccessTools.FieldRef<Item, Inventory> Contents =
            AccessTools.FieldRefAccess<Item, Inventory>("inventory");
        internal static readonly AccessTools.FieldRef<Player, float> SelectableDistance =
            AccessTools.FieldRefAccess<Player, float>("selectableMaxDistance");

        private static Inventory _pending; // reset-in: Reset
        private static int _requestId; // reset-in: Reset
        private static float _requestedAt; // reset-in: Reset
        private static RemotePlayerProxy _actor; // process-scoped: restored in Commit's finally

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        internal static void Reset()
        {
            _pending = null;
            _requestId = 0;
            _requestedAt = 0f;
        }

        internal static bool TryGetPending(int id, out Inventory inv)
        {
            if (id > 0 && _requestId == id && _pending != null)
            {
                inv = _pending;
                return true;
            }
            inv = null;
            return false;
        }

        /// <summary>
        /// 2D XZ distance from <paramref name="actor"/> to the nearest enabled collider bounds
        /// (including child colliders) on <paramref name="target"/>, matching Darkwood's top-down
        /// interact geometry without failing on large containers or non-convex MeshColliders.
        /// </summary>
        internal static float InteractDistanceXZ(Transform actor, Component target)
        {
            if (actor == null || target == null)
                return float.MaxValue;
            Vector3 at = actor.position;
            float best = Core.trueDistance(at, target.transform.position);
            Collider[] colliders = target.GetComponentsInChildren<Collider>(includeInactive: false);
            for (int i = 0; i < colliders.Length; i++)
            {
                Collider col = colliders[i];
                if (col == null || !col.enabled)
                    continue;
                Vector3 nearest = col.bounds.ClosestPoint(at);
                float d = Core.trueDistance(at, nearest);
                if (d < best)
                    best = d;
            }
            return best;
        }

        internal static bool IsWithinInteractReach(Transform actor, Component target, Player local, float extraMargin = 0f)
        {
            if (actor == null || target == null || local == null)
                return false;
            return InteractDistanceXZ(actor, target) <= SelectableDistance(local) + extraMargin;
        }

        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Item __instance)
        {
            LanNetworkManager net = ModRuntime.Network;
            if (net?.Role != NetworkRole.Client || PersonalPads.Contains(__instance.transform))
                return true;
            Inventory inv = Contents(__instance);
            if (inv == null || (inv.invType != Inventory.InvType.itemInv && inv.invType != Inventory.InvType.deathDrop))
                return true;
            if (Core.currentProfile?.chapter == 2 && NightmareTankChaseGate.LocalChasedByTank(__instance.transform))
            {
                NightmareTankChaseGate.ShowTooDangerous();
                return false;
            }
            if (__instance.searched || Blocked(__instance))
                return true;
            if (!net.IsConnected)
                return false;

            _pending = inv;
            _requestedAt = Time.unscaledTime;
            _requestId = _requestId == int.MaxValue ? 1 : _requestId + 1;
            Vector3 at = inv.transform.position;
            Character owner = inv.GetComponent<Character>();
            var request = new ContainerStateRequestMessage
            {
                PosX = at.x, PosY = at.y, PosZ = at.z,
                SaveId = WorldQueryHelper.ContainerSaveId(inv),
                TargetEntityHash = owner != null ? CharacterTracker.GetStableId(owner) : 0,
                FirstOpenId = _requestId
            };
            net.Send(NetMessageType.ContainerStateRequest, w => request.Serialize(w), DeliveryMethod.ReliableOrdered);
            return false;
        }

        private static bool Blocked(Item item) => BlockedForHostCommit(item) || (!item.searched && item.disarmTime > 0f);

        private static bool BlockedForHostCommit(Item item) => (item.shadowArmor != null && item.shadowArmor.health > 0f)
            || (item.destroyToAccessInventory && !item.destroyed)
            || item.GetComponent<Locked>()?.locked == true
            || item.GetComponent<Padlock>()?.locked == true;

        internal static bool Commit(LanNetworkManager net, int playerId, Inventory inv)
        {
            if (!InstalledGame.IsNightmare || inv == null || net.Role != NetworkRole.Host || Core.loadingGame)
                return false;
            Item item = inv.GetComponent<Item>();
            var actor = net.GetProxy(playerId);
            Player local = Player.Instance;
            if (item == null || actor == null || local == null || !net.IsPeerReadyForGameplay(playerId)
                || actor.CachedCharBase?.alive != true || BlockedForHostCommit(item) || PersonalPads.Contains(item.transform)
                || NightmareWorldPad.ScopeOf(actor.transform) != NightmareWorldPad.ScopeOf(item.transform))
            {
                ModRuntime.LegacyInfo($"[Container] Nightmare first-open denied for p{playerId} on '{inv.name}' (blocked/scope/state)");
                return false;
            }
            float dist = InteractDistanceXZ(actor.transform, item);
            if (dist > SelectableDistance(local) + RemoteProxyReachLagMargin)
            {
                ModRuntime.LegacyInfo($"[Container] Nightmare first-open denied for p{playerId} on '{inv.name}' (dist={dist:F1} > {SelectableDistance(local) + RemoteProxyReachLagMargin:F1})");
                return false;
            }
            if (IsTankChasingActor(actor))
            {
                NightmareRadioTowerGate.SendGateMessageToPeer(net, playerId, NightmareTankChaseGate.Reason);
                return false;
            }
            if (item.searched)
                return true;

            RemotePlayerProxy previous = _actor;
            // The client already finished the local pry progress bar (Item.disarm cleared disarmTime
            // without setting searched), so clear the host copy's disarmTime for this first-open call
            // and restore it if openInventory aborts before marking the container searched.
            float prevDisarmTime = item.disarmTime;
            if (prevDisarmTime > 0f)
                item.disarmTime = 0f;
            _actor = actor;
            try
            {
                DialogHostApplyGuard.RunHostWorldFanoutForPlayer(playerId, item.openInventory);
                return item.searched;
            }
            finally
            {
                if (!item.searched && prevDisarmTime > 0f)
                    item.disarmTime = prevDisarmTime;
                _actor = previous;
            }
        }

        internal static bool IsTankChasingActor(RemotePlayerProxy actor)
            => actor != null && Core.currentProfile?.chapter == 2 && NetGuard.Host(out var net)
                && NightmareTankChaseGate.IsPeerChased(net, actor.PlayerId);

        internal static void FinishClientOpen(int id, Inventory inv, bool allowed)
        {
            if (id <= 0 || _requestId != id || _pending == null
                || (allowed && inv != _pending))
                return;
            Inventory pending = _pending;
            _pending = null;
            if (!allowed || Core.loadingGame || Core.forbidInputs || GameScreen.InPauseMenu
                || Player.Instance == null || !Player.Instance.alive || pending.open
                || Time.unscaledTime - _requestedAt > OpenReplyWindow
                || !IsWithinInteractReach(Player.Instance.transform, pending, Player.Instance))
            {
                ModRuntime.LegacyInfo($"[Container] Nightmare FinishClientOpen skipped for '{pending.name}' allowed={allowed} open={pending.open}");
                return;
            }

            Player.Instance.initiateOpenCloseInventory(pending);
            pending.RefreshingItems = true;
            AudioController.Play("open_drawer");
            Player.Instance.deselectObject(force: true);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            var player = AccessTools.PropertyGetter(typeof(Player), nameof(Player.Instance));
            var location = AccessTools.Field(typeof(WhereAmI), nameof(WhereAmI.location));
            var transform = AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform));
            var body = AccessTools.PropertyGetter(typeof(Component), nameof(Component.gameObject));
            var epilogue = AccessTools.Field(typeof(Player), nameof(Player.inEpilogue));
            var open = AccessTools.Method(typeof(Player), nameof(Player.initiateOpenCloseInventory), new[] { typeof(Inventory) });
            var show = AccessTools.Method(typeof(CharBase), nameof(CharBase.displayMessage),
                new[] { typeof(string), typeof(bool), typeof(bool) });
            var showPlayer = AccessTools.Method(typeof(Player), nameof(Player.displayMessage),
                new[] { typeof(string), typeof(bool), typeof(bool) });
            var spawn = AccessTools.Method(typeof(CharacterSpawner), nameof(CharacterSpawner.spawnCharacterAround));
            var matches = new int[7];
            for (int i = 1; i < code.Count; i++)
            {
                var op = code[i];
                if (op.LoadsField(location))
                    Replace(op, nameof(ActorLocation), ref matches[0]);
                else if (op.Calls(body) && code[i - 1].Calls(player))
                    Replace(op, nameof(ActorBody), ref matches[1]);
                else if (op.Calls(transform) && code[i - 1].Calls(player))
                    Replace(op, nameof(ActorTransform), ref matches[2]);
                else if (op.LoadsField(epilogue))
                    Replace(op, nameof(ActorInEpilogue), ref matches[3]);
                else if (op.Calls(open))
                    Replace(op, nameof(OpenLocal), ref matches[4]);
                else if (op.Calls(show) || op.Calls(showPlayer))
                    Replace(op, nameof(ShowPersonal), ref matches[5]);
                else if (op.Calls(spawn))
                    Replace(op, nameof(SpawnForActor), ref matches[6]);
            }
            if (matches[0] != 61 || matches[1] != 5 || matches[2] != 2 || matches[3] != 1
                || matches[4] != 1 || matches[5] != 2 || matches[6] != 10)
                throw new InvalidOperationException("Nightmare first-open hooks changed (" + string.Join(",", matches) + ")");

            int audio = code.FindLastIndex(instruction => Equals(instruction.operand, "open_drawer"));
            if (audio < 0 || code[code.Count - 1].opcode != OpCodes.Ret)
                throw new InvalidOperationException("Nightmare first-open presentation tail changed");
            Label finish = generator.DefineLabel();
            code[code.Count - 1].labels.Add(finish);
            var remote = new CodeInstruction(OpCodes.Call,
                AccessTools.Method(typeof(NightmareContainerOpenPatch), nameof(IsRemoteOpen))).MoveLabelsFrom(code[audio]);
            code.InsertRange(audio, new[] { remote, new CodeInstruction(OpCodes.Brtrue, finish) });
            return code;
        }

        private static void Replace(CodeInstruction instruction, string name, ref int count)
        {
            instruction.opcode = OpCodes.Call;
            instruction.operand = AccessTools.Method(typeof(NightmareContainerOpenPatch), name);
            count++;
        }

        private static bool IsRemoteOpen() => _actor != null;
        private static Location ActorLocation(WhereAmI local) => _actor != null
            ? Location.getSubAtPos(_actor.transform.position) ?? Location.getAtPos(_actor.transform.position)
            : local.location;
        private static GameObject ActorBody(Player local) => _actor?.gameObject ?? local.gameObject;
        private static Transform ActorTransform(Player local) => _actor?.transform ?? local.transform;
        private static bool ActorInEpilogue(Player local) => _actor?.RemoteInEpilogue ?? local.inEpilogue;

        private static void OpenLocal(Player local, Inventory inv)
        {
            if (!IsRemoteOpen())
                local.initiateOpenCloseInventory(inv);
        }

        private static CharacterMessage ShowPersonal(Player local, string message, bool centered, bool epilogue)
        {
            if (_actor == null)
                return local.displayMessage(message, centered, epilogue);
            ModRuntime.Network.SendToPlayer(_actor.PlayerId, NetMessageType.PlayerSpecial,
                w => new PlayerSpecialMessage { Method = MessagePrefix + message }.Serialize(w), DeliveryMethod.ReliableOrdered);
            return null;
        }

        private static Character SpawnForActor(CharacterSpawner spawner, GameObject anchor, Vector3 pos, float radius,
            string type, bool nocturnal, bool attackPlayer, bool relentless, bool canSpawnInside)
        {
            Character creature = spawner.spawnCharacterAround(anchor, pos, radius, type, nocturnal,
                attackPlayer && _actor == null, relentless, canSpawnInside);
            if (creature != null && attackPlayer && _actor != null)
                PlayerTargetArbiter.Commit(creature, _actor.transform, "Nightmare container opened");
            return creature;
        }
    }

    [HarmonyPatch(typeof(Item), nameof(Item.openInventory))]
    internal static class NightmareFirstOpenMutationPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(Item __instance, out NightmareLocationMutations.Run __state)
        {
            __state = null;
            if (__instance.searched || !NetGuard.ConnectedHost(out var net)
                || PersonalPads.Contains(__instance.transform))
                return;
            Vector3 at = __instance.transform.position;
            Location location = Location.getSubAtPos(at) ?? Location.getAtPos(at);
            if (location != null)
            {
                __state = NightmareLocationMutations.Begin(net, location, captureObjects: false);
                __state.RefreshPreviousName = __instance.gameObject.name;
            }
        }

        private static void Finalizer(Item __instance, NightmareLocationMutations.Run __state, Exception __exception)
        {
            if (__state == null)
                return;
            NightmareLocationMutations.Current = __state.Previous;
            if (__exception == null && __instance.searched)
            {
                __state.RefreshItem = __instance.gameObject;
                __state.SchedulePublish(initialized: false);
            }
        }
    }
}
