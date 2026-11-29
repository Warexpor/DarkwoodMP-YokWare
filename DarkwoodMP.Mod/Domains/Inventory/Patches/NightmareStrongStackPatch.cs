using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;

namespace DWMPHorde.Patches
{
    [HarmonyPatch]
    internal static class NightmareStrongStackPatch
    {
        private static readonly FieldInfo MaxAmount = AccessTools.Field(typeof(InvItem), nameof(InvItem.maxAmount));

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        internal static bool ActorIsStrong(LanNetworkManager net, int actor)
            => net != null && actor > 0 && actor != net.LocalPlayerId
                ? net.GetProxy(actor)?.RemoteSkills.Contains("strong") == true
                : Player.Instance?.skills?.Strong == true;

        internal static int EffectiveMaxAmount(InvItem definition, bool strong)
            => definition == null ? 1 : NightmareCampaignPolicy.StackCapacity(definition.maxAmount,
                definition.stackable, definition.isAmmo, strong);

        internal static int EffectiveMaxAmount(InvItem definition)
        {
            var net = ModRuntime.Network;
            return EffectiveMaxAmount(definition, ActorIsStrong(net, GeFireActorContext.PeekOr(0)));
        }

        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var type in new[] { typeof(InvItemClass), typeof(Inventory), typeof(InvSlot), typeof(InventoryController),
                typeof(Player), typeof(Item), typeof(CraftingRecipes) })
            {
                foreach (MethodInfo method in AccessTools.GetDeclaredMethods(type))
                {
                    if (method.GetMethodBody() == null || method.ContainsGenericParameters || method.Name == "assignClass")
                        continue;
                    foreach (CodeInstruction op in PatchProcessor.GetOriginalInstructions(method))
                    {
                        if (op.LoadsField(MaxAmount) || op.StoresField(MaxAmount))
                        {
                            yield return method;
                            break;
                        }
                    }
                }
            }
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            bool nativeStrongWrite = original.DeclaringType == typeof(InvItemClass)
                && (original.Name == nameof(InvItemClass.initialize) || original.Name == nameof(InvItemClass.refresh));
            var effective = AccessTools.Method(typeof(NightmareStrongStackPatch), nameof(EffectiveMaxAmount), new[] { typeof(InvItem) });
            foreach (CodeInstruction op in instructions)
            {
                if (nativeStrongWrite && op.StoresField(MaxAmount))
                {
                    yield return new CodeInstruction(OpCodes.Pop).MoveLabelsFrom(op).MoveBlocksFrom(op);
                    yield return new CodeInstruction(OpCodes.Pop);
                    continue;
                }
                if (!nativeStrongWrite && op.LoadsField(MaxAmount))
                {
                    op.opcode = OpCodes.Call;
                    op.operand = effective;
                }
                yield return op;
            }
        }
    }

    [HarmonyPatch]
    internal static class NightmareOversizedTransferPatch
    {
        private static readonly MethodInfo MoveToPlayer = AccessTools.Method(typeof(InvSlot), "moveItemToFreeSlotInPlayer");
        private static readonly MethodInfo MoveToContainer = AccessTools.Method(typeof(InvSlot), "moveItemToFreeSlotIn");

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return MoveToPlayer;
            yield return MoveToContainer;
        }

        private static bool Prefix(InvSlot __instance, MethodBase __originalMethod, object[] __args, ref bool __result)
        {
            if (InvItemClass.isNull(__instance.invItem) || !__instance.invItem.baseClass.stackable)
                return true;
            int cap = NightmareStrongStackPatch.EffectiveMaxAmount(__instance.invItem.baseClass);
            int remaining = (int)__args[0];
            if (remaining <= cap)
                return true;

            // Move each piece through the native path, which retains metadata and leaves
            // any remainder on the source when the destination runs out of slots.
            var args = (object[])__args.Clone();
            __result = true;
            while (remaining > 0)
            {
                int piece = System.Math.Min(remaining, cap);
                args[0] = piece;
                if (!(bool)__originalMethod.Invoke(__instance, args))
                {
                    __result = false;
                    break;
                }
                remaining -= piece;
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.addItemTypeToPlayer))]
    internal static class NightmareOversizedPersonalGrantPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(Inventory __instance, string type, int amount, bool dropIfNoRoom, ref InvItemClass __result)
        {
            InvItem definition = Singleton<ItemsDatabase>.Instance?.getItem(type, instantiate: false);
            if (definition == null || !definition.stackable)
                return true;
            int cap = NightmareStrongStackPatch.EffectiveMaxAmount(definition);
            if (amount <= cap)
                return true;

            for (int remaining = amount; remaining > 0; remaining -= cap)
            {
                var piece = __instance.addItemTypeToPlayer(type, System.Math.Min(remaining, cap), dropIfNoRoom);
                if (InvItemClass.isNull(piece))
                    break;
                __result = piece;
            }
            return false;
        }
    }
}
