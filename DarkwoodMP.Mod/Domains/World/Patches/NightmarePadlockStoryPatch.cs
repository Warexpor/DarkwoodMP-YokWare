using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    [HarmonyPatch(typeof(Padlock), nameof(Padlock.unlock), typeof(bool))]
    internal static class NightmarePadlockStoryPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(Padlock __instance, bool manually, out NightmareLocationMutations.Run __state)
        {
            __state = null;
            if (__instance == null || !__instance.locked || __instance.combination != "8684"
                || Core.currentProfile == null || Core.currentProfile.chapter != 2)
                return;
            if (!NetGuard.ConnectedHost(out LanNetworkManager net) || Core.loadingGame || !Core.worldGenFinished())
                return;
            if (PersonalPads.Contains(__instance.transform))
                return;
            Location loc = Player.Instance?.whereAmI != null ? ActorLocation(Player.Instance.whereAmI) : null;
            if (loc == null)
                loc = Location.getSubAtPos(__instance.transform.position) ?? Location.getAtPos(__instance.transform.position);
            if (loc != null)
                __state = NightmareLocationMutations.Begin(net, loc, mirrorActivation: true, captureObjects: false);
        }

        private static void Postfix(NightmareLocationMutations.Run __state)
        {
            if (__state != null)
                __state.SchedulePublish(initialized: false);
        }

        private static void Finalizer(NightmareLocationMutations.Run __state)
        {
            if (__state != null)
                NightmareLocationMutations.Current = __state.Previous;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            int codeCheck = code.FindIndex(instruction => Equals(instruction.operand, "8684"));
            int manualBranch = code.FindIndex(instruction =>
                instruction.opcode == OpCodes.Brfalse || instruction.opcode == OpCodes.Brfalse_S);
            if (codeCheck < 2 || manualBranch != 1 || code[0].opcode != OpCodes.Ldarg_1
                || !(code[manualBranch].operand is Label finish) || code[codeCheck - 2].opcode != OpCodes.Ldarg_0)
                throw new InvalidOperationException("Nightmare 8684 padlock story branch changed");

            var actorLocation = AccessTools.Method(typeof(NightmarePadlockStoryPatch), nameof(ActorLocation));
            var actorBody = AccessTools.Method(typeof(NightmarePadlockStoryPatch), nameof(ActorBody));
            var nativeLocation = AccessTools.Field(typeof(WhereAmI), nameof(WhereAmI.location));
            var player = AccessTools.PropertyGetter(typeof(Player), nameof(Player.Instance));
            var body = AccessTools.PropertyGetter(typeof(Component), nameof(Component.gameObject));
            int locations = 0, actors = 0;
            for (int i = codeCheck + 1; i < code.Count; i++)
            {
                if (code[i].LoadsField(nativeLocation))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = actorLocation;
                    locations++;
                }
                else if (code[i].Calls(body) && code[i - 1].Calls(player))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = actorBody;
                    actors++;
                }
            }
            if (locations != 1 || actors != 1)
                throw new InvalidOperationException($"Nightmare 8684 actor hooks changed ({locations} locations, {actors} bodies)");

            int storyStart = codeCheck - 2;
            Label story = generator.DefineLabel();
            code[manualBranch].operand = story;
            code[manualBranch].opcode = OpCodes.Brfalse;
            var load = new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[storyStart]);
            load.labels.Add(story);
            code.InsertRange(storyStart, new[]
            {
                load,
                new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NightmarePadlockStoryPatch), nameof(AllowStory))),
                new CodeInstruction(OpCodes.Brfalse, finish)
            });
            return code;
        }

        private static bool AllowStory(Padlock padlock, bool manually)
        {
            if (!AddOnApi.InSession || PersonalPads.Contains(padlock.transform))
                return manually;
            if (ClientWorldHelper.IsClient || !padlock.locked)
                return false;
            if (manually)
                return true;
            if (!NetGuard.ConnectedHost(out LanNetworkManager net))
                return false;
            int actorId = GeFireActorContext.PeekOr(0);
            var actor = net.GetProxy(actorId);
            return actorId > 0 && net.IsPeerReadyForGameplay(actorId) && actor != null
                && actor.CachedCharBase?.alive == true
                && NightmareWorldPad.ScopeOf(actor.transform) == NightmareWorldPad.ScopeOf(padlock.transform);
        }

        private static Location ActorLocation(WhereAmI local)
        {
            Transform actor = GeFireActorContext.ActorBody();
            return actor != null && actor != Player.Instance?._transform
                ? Location.getSubAtPos(actor.position) ?? Location.getAtPos(actor.position)
                : local.location;
        }

        private static GameObject ActorBody(Player local)
            => GeFireActorContext.ActorBody()?.gameObject ?? local.gameObject;
    }
}
