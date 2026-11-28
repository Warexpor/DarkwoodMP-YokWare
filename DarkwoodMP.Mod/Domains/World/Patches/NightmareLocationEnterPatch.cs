using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    [HarmonyPatch(typeof(Location), nameof(Location.enter))]
    internal static class NightmareLocationEnterPatch
    {
        internal const string DrainTableLegs = "special_drainAllTableLegDurability";

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            var name = AccessTools.PropertyGetter(typeof(UnityEngine.Object), nameof(UnityEngine.Object.name));
            var active = AccessTools.PropertyGetter(typeof(GameObject), nameof(GameObject.activeInHierarchy));
            var objectTransform = AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform));
            var player = AccessTools.PropertyGetter(typeof(Player), nameof(Player.Instance));
            var inside = AccessTools.Field(typeof(CharBase), nameof(CharBase.isInside));
            var dying = AccessTools.Field(typeof(Player), nameof(Player.dying));
            var sleeping = AccessTools.Field(typeof(Player), nameof(Player.endingSleep));
            var forbid = AccessTools.PropertyGetter(typeof(Core), nameof(Core.forbidInputs));
            var personal = AccessTools.Method(typeof(Player), DrainTableLegs);

            int worldStart = code.FindIndex(instruction => instruction.Calls(name)) - 1;
            int localStart = code.FindLastIndex(instruction => instruction.Calls(active)) - 2;
            if (worldStart < 0 || localStart <= worldStart || code[worldStart].opcode != OpCodes.Ldarg_0
                || code[localStart].opcode != OpCodes.Ldarg_0)
                throw new InvalidOperationException("Nightmare Location.enter world and activation blocks changed");

            var counts = new int[6];
            for (int i = worldStart + 1; i < localStart; i++)
            {
                CodeInstruction instruction = code[i];
                if (instruction.Calls(objectTransform) && code[i - 1].Calls(player))
                    Replace(instruction, nameof(ActorTransform), ref counts[0]);
                else if (instruction.LoadsField(inside))
                    Replace(instruction, nameof(ActorIndoors), ref counts[1]);
                else if (instruction.LoadsField(dying))
                    Replace(instruction, nameof(ActorDying), ref counts[2]);
                else if (instruction.LoadsField(sleeping))
                    Replace(instruction, nameof(ActorResting), ref counts[3]);
                else if (instruction.Calls(forbid))
                    Replace(instruction, nameof(ActorInputBlocked), ref counts[4]);
                else if (instruction.Calls(personal))
                    Replace(instruction, nameof(ApplyDrainTableLegs), ref counts[5]);
            }
            if (counts[0] != 8 || counts[1] != 1 || counts[2] != 1 || counts[3] != 2 || counts[4] != 1 || counts[5] != 1)
                throw new InvalidOperationException("Nightmare Location.enter actor scope changed (" + string.Join(",", counts) + ")");

            Label localOnly = generator.DefineLabel();
            code[localStart].labels.Add(localOnly);
            code.InsertRange(worldStart, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[worldStart]),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NightmareLocationEnterPatch), nameof(MirrorActivationOnly))),
                new CodeInstruction(OpCodes.Brtrue, localOnly)
            });
            return code;
        }

        private static void Replace(CodeInstruction instruction, string name, ref int count)
        {
            instruction.opcode = OpCodes.Call;
            instruction.operand = AccessTools.Method(typeof(NightmareLocationEnterPatch), name);
            count++;
        }

        private static bool MirrorActivationOnly(Location location)
        {
            bool loadingMirror = ChapterSessionResume.IsPending && !ChapterSessionResume.WasHost;
            return (ClientWorldHelper.IsClient || loadingMirror) && !location.isPrologueLocation
                && !PersonalPads.Contains(location.transform);
        }

        private static RemotePlayerProxy RemoteActor()
        {
            int id = GeFireActorContext.PeekOr(0);
            return id > 0 && NetGuard.ConnectedHost(out LanNetworkManager net) && id != net.LocalPlayerId
                ? net.GetProxy(id) : null;
        }

        private static Transform ActorTransform(Player local) => RemoteActor()?.transform ?? local.transform;

        private static bool ActorIndoors(Player local)
        {
            RemotePlayerProxy actor = RemoteActor();
            return actor != null ? NightVillage.Indoors(actor.transform.position, out _) : local.isInside;
        }

        private static bool ActorDying(Player local)
        {
            RemotePlayerProxy actor = RemoteActor();
            return actor != null ? actor.CachedCharBase?.alive != true || DeathStateTracker.IsRemoteNightDead(actor.PlayerId) : local.dying;
        }

        private static bool ActorResting(Player local)
        {
            RemotePlayerProxy actor = RemoteActor();
            return actor != null
                ? !ModRuntime.Network.RemotePlayers.TryGetValue(actor.PlayerId, out RemotePlayerState state) || state.ClockHeld
                : local.endingSleep;
        }

        private static bool ActorInputBlocked() => RemoteActor() == null && Core.forbidInputs;

        private static void ApplyDrainTableLegs(Player local)
        {
            RemotePlayerProxy actor = RemoteActor();
            if (actor == null)
                local.special_drainAllTableLegDurability();
            else
                ModRuntime.Network.SendToPlayer(actor.PlayerId, NetMessageType.PlayerSpecial,
                    w => new PlayerSpecialMessage { Method = DrainTableLegs }.Serialize(w), DeliveryMethod.ReliableOrdered);
        }
    }
}
