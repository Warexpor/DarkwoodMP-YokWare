using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    [HarmonyPatch(typeof(CraftingRecipes), nameof(CraftingRecipes.doCraft))]
    internal static class NightmareWorkbenchCraftPatch
    {
        private sealed class Craft
        {
            internal CraftingRecipes Recipes;
            internal CraftingRecipes.Recipe Recipe;
            internal WorkbenchCraftMessage Request;
            internal WorkbenchCraftMessage Reply;
        }

        private static Craft _pending; // reset-in: Reset
        private static float _pendingSince; // reset-in: Reset
        private static Craft _replaying; // process-scoped: restored after receipt replay
        private static int _nextId; // process-scoped: monotonic across reconnect
        private static readonly Dictionary<int, WorkbenchCraftMessage> Receipts = new();

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;
        internal static bool WaitingForReceipt => _pending != null;
        internal static bool IsReplaying => _replaying != null;

        internal static void Reset()
        {
            _pending = null;
            _pendingSince = 0f;
            Receipts.Clear();
        }

        internal static void ClearPeer(int id) => Receipts.Remove(id);

        private static bool BonusEligible(InvItem def, int level)
            => def != null && NightmareCampaignPolicy.BenchBonusEligible(level, PlayerPrefs.GetInt("bench0"),
                def.isFirearm, def.value, def.type);

        private static bool RefundEligible(InvItem def, int level)
            => def != null && NightmareCampaignPolicy.BenchRefundAmount(level, PlayerPrefs.GetInt("bench2"), def.type) > 0;

        [HarmonyPriority(Priority.First)]
        private static bool Prefix(CraftingRecipes __instance, CraftingRecipes.Recipe recipe)
        {
            if (_replaying != null || recipe == null || !NetGuard.Connected(out var net) || net.Role != NetworkRole.Client)
                return true;
            Inventory pile = Player.Instance?.openedItemInventory2;
            Workbench bench = pile?.GetComponentInParent<Workbench>();
            if (bench == null || pile != bench.normalInventory || PersonalPads.Contains(bench.transform))
                return true;
            InvItem def = __instance.GetComponent<InvItem>();
            int level = Singleton<Controller>.Instance.workbenchLevel;
            if (!BonusEligible(def, level) && !RefundEligible(def, level))
                return true;
            if (_pending != null)
            {
                if (Time.unscaledTime - _pendingSince < 5f)
                    return false;
                _pending = null;
            }

            int recipeIndex = __instance.recipes.IndexOf(recipe);
            if (recipeIndex < 0 || recipe.requirements.Count > byte.MaxValue)
                return false;
            if (!InvItemClass.isNull(Singleton<Controller>.Instance.pickedUpItem))
                Singleton<Controller>.Instance.pickedUpItem.slot.placeItem();
            Vector3 pos = pile.transform.position;
            var request = new WorkbenchCraftMessage
            {
                Id = ++_nextId, BenchLevel = level, SaveId = WorldQueryHelper.ContainerSaveId(pile),
                RecipeIndex = recipeIndex, Product = def.type, X = pos.x, Y = pos.y, Z = pos.z,
                PersonalContributions = new float[recipe.requirements.Count]
            };
            var remainingPersonal = new Dictionary<(string, bool), float>();
            for (int i = 0; i < recipe.requirements.Count; i++)
            {
                CraftingRequirement requirement = recipe.requirements[i];
                if (requirement?.item == null)
                    return false;
                bool wear = requirement.durabilityAmount > 0;
                var key = (requirement.item.type, wear);
                if (!remainingPersonal.TryGetValue(key, out float available))
                    available = PersonalAmount(key.Item1, wear);
                float debit = Math.Min(available, Required(requirement));
                request.PersonalContributions[i] = debit;
                remainingPersonal[key] = available - debit;
            }
            _pending = new Craft { Recipe = recipe, Recipes = __instance, Request = request };
            _pendingSince = Time.unscaledTime;
            PeerItemPresence.SendFullLocalInventory();
            net.Send(NetMessageType.WorkbenchCraft, request.Serialize, DeliveryMethod.ReliableOrdered);
            return false;
        }

        internal static void Receive(LanNetworkManager net, WorkbenchCraftMessage msg)
        {
            if (!InstalledGame.IsNightmare || msg.Id <= 0)
                return;
            if (net.Role == NetworkRole.Client)
            {
                if (msg.Reply && _pending?.Request.Id == msg.Id)
                    Finish(net, msg);
                return;
            }
            int actor = net.CurrentReceivePlayerId;
            if (net.Role != NetworkRole.Host || msg.Reply || !net.IsPeerReadyForGameplay(actor))
                return;
            if (Receipts.TryGetValue(actor, out var previous) && previous.Id >= msg.Id)
            {
                if (previous.Id == msg.Id)
                    net.SendToPlayer(actor, NetMessageType.WorkbenchCraft, previous.Serialize, DeliveryMethod.ReliableOrdered);
                return;
            }
            WorkbenchCraftMessage reply = Commit(net, actor, msg);
            Receipts[actor] = reply;
            net.SendToPlayer(actor, NetMessageType.WorkbenchCraft, reply.Serialize, DeliveryMethod.ReliableOrdered);
        }

        private static WorkbenchCraftMessage Commit(LanNetworkManager net, int actor, WorkbenchCraftMessage msg)
        {
            var reply = new WorkbenchCraftMessage { Id = msg.Id, Reply = true };
            if (msg.BenchLevel != Singleton<Controller>.Instance?.workbenchLevel
                || !CombatAuthorityPolicy.IsFinitePosition(msg.X, msg.Y, msg.Z))
                return reply;
            Vector3 pos = new Vector3(msg.X, msg.Y, msg.Z);
            Inventory pile = WorldQueryHelper.FindInventory(pos, msg.SaveId);
            if (!NightmareSharedToolPatch.WithinReach(net.GetProxy(actor), pile))
                return reply;
            Workbench bench = pile.GetComponentInParent<Workbench>();
            InvItem def = Singleton<ItemsDatabase>.Instance?.getItem(msg.Product, instantiate: false);
            if (bench == null || bench.normalInventory != pile || (!BonusEligible(def, msg.BenchLevel) && !RefundEligible(def, msg.BenchLevel)))
                return reply;
            CraftingRecipes recipes = null;
            foreach (var tier in bench.levels)
            {
                if (tier.level > msg.BenchLevel)
                    continue;
                recipes = tier.recipes.Find(asset => asset != null && asset.GetComponent<InvItem>()?.type == msg.Product);
                if (recipes != null)
                    break;
            }
            // Personal/basic recipes (e.g. torch) are not listed inside bench.levels, even though
            // RN's bench0 perk makes them bonus-eligible when crafted with the workbench open.
            if (recipes == null && def != null)
                recipes = def.GetComponent<CraftingRecipes>();
            if (recipes == null || msg.RecipeIndex < 0 || msg.RecipeIndex >= recipes.recipes.Count)
                return reply;
            var recipe = recipes.recipes[msg.RecipeIndex];
            recipe.refresh();
            if (recipe.requirements.Count != msg.PersonalContributions.Length)
                return reply;

            var shared = new Dictionary<(string Type, bool Wear), float>();
            var personalCounts = PeerItemPresence.CopyOf(actor);
            for (int i = 0; i < recipe.requirements.Count; i++)
            {
                var requirement = recipe.requirements[i];
                var key = (requirement.item.type, requirement.durabilityAmount > 0);
                float personal = msg.PersonalContributions[i];
                float amount = Required(requirement);
                if (float.IsNaN(personal) || personal < 0 || personal > amount)
                    return reply;
                if (!key.Item2 && personal > 0)
                {
                    if (personal != Math.Floor(personal) || personalCounts == null
                        || !personalCounts.TryGetValue(key.Item1, out int held) || held < personal)
                        return reply;
                    personalCounts[key.Item1] = held - (int)personal;
                }
                shared.TryGetValue(key, out float owed);
                shared[key] = owed + amount - personal;
            }
            foreach (var part in shared)
                if (part.Value - Available(pile, part.Key.Type, part.Key.Wear) > 0.001f)
                    return reply;

            foreach (var part in shared)
            {
                if (part.Value <= 0f)
                    continue;
                if (part.Key.Wear)
                    Drain(pile, part.Key.Type, part.Value);
                else
                    pile.removeItemAmount(part.Key.Type, (int)part.Value);
            }
            ContainerStateFanout.Broadcast(net, pile, evenIfEmpty: true);
            reply.Accepted = true;
            reply.Bonus = BonusEligible(def, msg.BenchLevel) ? (byte)(UnityEngine.Random.value < 0.5f ? 1 : 2) : (byte)0;
            reply.Refund = RefundEligible(def, msg.BenchLevel);
            return reply;
        }

        private static float Required(CraftingRequirement requirement)
            => requirement.durabilityAmount > 0 ? requirement.durabilityAmount : requirement.amount;

        private static float Available(Inventory inventory, string type, bool wear)
        {
            if (!wear)
                return inventory.getItemAmount(type);
            float sum = 0f;
            foreach (InvItemClass item in inventory.getAllItems(type))
                if (!InvItemClass.isNull(item) && item.baseClass.maxDurability > 0)
                    sum += item.durability / item.baseClass.maxDurability;
            return sum;
        }

        private static float PersonalAmount(string type, bool wear)
            => Available(Player.Instance.Inventory, type, wear) + Available(Player.Instance.Hotbar, type, wear);

        private static void Drain(Inventory inventory, string type, float amount)
        {
            foreach (InvItemClass item in inventory.getAllItems(type))
            {
                if (amount <= 0)
                    break;
                if (InvItemClass.isNull(item) || item.durability <= 0 || item.baseClass.maxDurability <= 0)
                    continue;
                float existing = item.durability / item.baseClass.maxDurability;
                item.drainDurability(Math.Min(existing, amount) * item.baseClass.maxDurability);
                amount -= existing;
            }
        }

        private static void Finish(LanNetworkManager net, WorkbenchCraftMessage reply)
        {
            if (!reply.Accepted)
            {
                _pending = null;
                return;
            }
            Craft craft = _pending;
            craft.Reply = reply;
            Singleton<Controller>.Instance.waitFramesAndRun(() =>
            {
                if (_pending != craft || net != ModRuntime.Network || !net.IsConnected || Player.Instance == null)
                    return;
                _pending = null;
                _replaying = craft;
                try { craft.Recipes.doCraft(craft.Recipe); }
                finally { _replaying = null; }
            }, 1);
        }

        private static void RemoveIngredients(CraftingRecipes.Recipe recipe)
        {
            if (_replaying == null)
            {
                recipe.removeIngredients();
                return;
            }
            Inventory inventory = Player.Instance.Inventory;
            for (int i = 0; i < recipe.requirements.Count; i++)
            {
                CraftingRequirement requirement = recipe.requirements[i];
                float amount = _replaying.Request.PersonalContributions[i];
                if (amount <= 0f)
                    continue;
                if (requirement.durabilityAmount > 0)
                    inventory.removeItemDurabilityFromPlayer(requirement.item.type, amount, includeAdditionalInventory: false);
                else
                    inventory.removeItemAmountFromPlayer(requirement.item.type, (int)amount, includeAdditionalInventory: false);
            }
            recipe.refresh();
        }

        private static int BenchPreference(string key)
        {
            if (_replaying == null)
                return PlayerPrefs.GetInt(key);
            return key == "bench0" ? (_replaying.Reply.Bonus > 0 ? 1 : 0) : (_replaying.Reply.Refund ? 2 : -1);
        }

        private static float BonusRoll(float from, float to)
            => _replaying == null ? UnityEngine.Random.Range(from, to) : _replaying.Reply.Bonus == 1 ? 0f : 1f;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var nativeIngredients = AccessTools.Method(typeof(CraftingRecipes.Recipe), nameof(CraftingRecipes.Recipe.removeIngredients));
            var prefs = AccessTools.Method(typeof(PlayerPrefs), nameof(PlayerPrefs.GetInt), new[] { typeof(string) });
            var range = AccessTools.Method(typeof(UnityEngine.Random), nameof(UnityEngine.Random.Range), new[] { typeof(float), typeof(float) });
            int ingredients = code.FindIndex(op => op.Calls(nativeIngredients));
            int bench0 = code.FindIndex(op => Equals(op.operand, "bench0"));
            int bench2 = code.FindIndex(op => Equals(op.operand, "bench2"));
            int roll = bench0 >= 0 ? code.FindIndex(bench0 + 1, op => op.Calls(range)) : -1;
            if (ingredients < 0 || bench0 < 0 || bench2 < 0 || !code[bench0 + 1].Calls(prefs)
                || !code[bench2 + 1].Calls(prefs) || roll < 0 || roll >= bench2)
                throw new InvalidOperationException("Nightmare workbench perk craft changed.");
            Replace(code[ingredients], nameof(RemoveIngredients));
            Replace(code[bench0 + 1], nameof(BenchPreference));
            Replace(code[bench2 + 1], nameof(BenchPreference));
            Replace(code[roll], nameof(BonusRoll));
            return code;
        }

        private static void Replace(CodeInstruction op, string name)
        {
            op.opcode = OpCodes.Call;
            op.operand = AccessTools.Method(typeof(NightmareWorkbenchCraftPatch), name);
        }
    }
}
