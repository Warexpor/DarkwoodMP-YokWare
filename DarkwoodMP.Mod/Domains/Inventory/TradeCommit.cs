using System.Collections.Generic;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using LiteNetLib;
using UnityEngine;
using DWMPHorde.Logging;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// A client's finished trade. The client used to send its whole local copy of the trader's
    /// stock and the host took it as the truth: a stale or empty copy (a trader whose stock had
    /// not reached the client yet) wiped the real stock for everyone, and a refused copy left the
    /// client holding what it bought while the stock reverted (a duplicate).
    /// Now the client sends what it bought and sold; the host checks the purchases against its own
    /// stock, applies the trade and sends the stock to the others, or refuses and the client
    /// gives the purchases back and gets its goods back.
    /// <para>
    /// The standing goes the same way. With every trader but the morning ones it is the party's
    /// (<see cref="ReputationSyncUtil"/>): the client sends what its trade did to it, the host adds
    /// that to its own number and sends the result to every player, the trading one too. A trade
    /// that spends more than the party has left (two players spending the same standing at once)
    /// is refused like a purchase the stock lacks.
    /// </para>
    /// </summary>
    internal static class TradeCommit
    {
        private const string PassageKey = "key_act1_biom3";
        private const string BrotherKey = "key_village_brother_key_01";
        private const byte PassageJournalKey = 1;
        private const byte BrotherJournalKey = 2;
        private static readonly Dictionary<string, TradeCommitMessage> PendingNightmareTrades = new(); // reset-in: Reset
        private static readonly Dictionary<(int, string), TradeCommitMessage> NightmareTradeReceipts = new(); // reset-in: Reset

        internal static void Reset()
        {
            PendingNightmareTrades.Clear();
            NightmareTradeReceipts.Clear();
        }

        private sealed class SalePlacement
        {
            public int Slot;
            public int Amount;
            public InvItemClass Item;
            public bool Stack;
        }

        internal static TradeEntry[] Capture(Inventory tray)
        {
            if (tray == null)
                return System.Array.Empty<TradeEntry>();
            var list = new List<TradeEntry>(8);
            foreach (InvItemClass it in tray.getAllItems())
            {
                if (InvItemClass.isNull(it))
                    continue;
                bool isRecipe = it.isRecipe;
                string type = isRecipe ? it.recipeFor : it.type;
                if (string.IsNullOrEmpty(type))
                    continue;
                list.Add(new TradeEntry
                {
                    Type = type,
                    IsRecipe = isRecipe,
                    Count = it.amount > 0 ? it.amount : 1,
                    Durability = it.durability,
                    Ammo = it.ammo,
                    Active = it.shouldBeActive,
                    Upgrades = InvItemUpgradeWire.CollectNames(it),
                    MountedLightCharge = InvItemTransferApply.MountedLightCharge(it),
                    NightmareExtras = InvItemTransferApply.CaptureExtras(it)
                });
            }
            return list.ToArray();
        }

        internal static void SendFromClient(LanNetworkManager net, NPC npc, TradeEntry[] bought, TradeEntry[] sold, int repDelta)
        {
            Vector3 p = npc.transform.position;
            Transform pad = DreamSyncManager.GetDreamLocationTransform();
            var msg = new TradeCommitMessage
            {
                NpcName = npc.name,
                PosX = p.x,
                PosY = p.y,
                PosZ = p.z,
                InDream = pad != null && npc.transform.IsChildOf(pad),
                RepDelta = repDelta,
                Bought = bought,
                Sold = sold
            };
            if (InstalledGame.IsNightmare)
            {
                msg.RequestId = System.Guid.NewGuid().ToString("N");
                PendingNightmareTrades.Add(msg.RequestId, msg);
                PeerItemPresence.SendFullLocalInventory();
            }
            net.Send(NetMessageType.TradeCommit, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            ModRuntime.LegacyInfo($"[TradeSync] trade → host '{npc.name}' bought={bought.Length} sold={sold.Length} standing {repDelta:+0;-0;0}");
        }

        internal static void Handle(LanNetworkManager net, TradeCommitMessage msg)
        {
            if (net.Role == NetworkRole.Host)
                HostApply(net, msg);
            else if (InstalledGame.IsNightmare)
                ApplyNightmareTradeReceipt(msg);
            else if (msg.Denied)
                ClientUndo(msg);
        }

        private static void HostApply(LanNetworkManager net, TradeCommitMessage msg)
        {
            int sender = net.CurrentReceivePlayerId;
            if (sender <= 0 || string.IsNullOrEmpty(msg.NpcName))
                return;
            bool nightmare = InstalledGame.IsNightmare;
            if (nightmare)
            {
                if (msg.Denied || !System.Guid.TryParseExact(msg.RequestId, "N", out _) || msg.JournalKeys != 0)
                    return;
                if (NightmareTradeReceipts.TryGetValue((sender, msg.RequestId), out var receipt))
                {
                    net.SendToPlayer(sender, NetMessageType.TradeCommit, w => receipt.Serialize(w), DeliveryMethod.ReliableOrdered);
                    return;
                }
            }
            // Each hideout's morning trader is "nightTrader": the one at the sender's spot.
            var trader = new NpcRef
            {
                Name = msg.NpcName,
                HasPos = true,
                Pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ),
                Dream = msg.InDream
            };
            NpcDialogueLock.HostRenewLeaseForSender(trader, sender);
            NPC npc = DialogOutcomeCloseNetHandlers.FindNpcByNameNear(
                msg.NpcName, msg.InDream, trader.Pos, TradeInventorySync.SameTraderRadius, wake: false);
            Inventory stock = npc != null ? npc.inventory : null;
            string why = null;
            int[] reserved = null;
            List<SalePlacement> salePlan = null;
            if (stock == null)
                why = "trader not found";
            else if (!DialogMirror.HostInTalk(NpcRef.Of(npc), sender))
                why = "not in a talk with it";
            else if (!StockHas(stock, msg.Bought, out reserved))
                why = "stock lacks the purchase";
            else if (nightmare && net.GetOrCreateState(sender).LastLight is PlayerLightStateMessage light
                && light.LightOn && light.HasLightEmitter && System.Array.Exists(msg.Sold, item => item.Type == "torch"))
                why = "the trader refuses a lit torch";
            else if (nightmare && !TryPlanNightmareSales(stock, npc.name, reserved, msg.Sold,
                NightmareStrongStackPatch.ActorIsStrong(net, sender), out salePlan))
                why = "no room in the trader's stock";

            bool sharedRep = !ReputationSyncUtil.IsPerPlayerReputationNpcName(msg.NpcName);
            Flags flags = Singleton<Flags>.Instance;
            Flags.NPCState standing = sharedRep && flags != null ? flags.getNPCState(msg.NpcName) : null;
            if (sharedRep && flags != null && standing == null && !string.IsNullOrEmpty(msg.NpcName))
            {
                standing = new Flags.NPCState { name = msg.NpcName, reputation = 0, wantsToTalk = true };
                flags.npcStates.Add(standing);
            }
            int authoritativeRepDelta = msg.RepDelta;
            if (why == null && nightmare && standing != null && stock != null && reserved != null && salePlan != null)
            {
                authoritativeRepDelta = ComputeAuthoritativeNightmareRepDelta(npc, stock, reserved, salePlan);
            }
            if (why == null && standing != null && !DialogApplyPolicy.SharedStandingCovers(standing.reputation, authoritativeRepDelta))
                why = "standing " + standing.reputation + " does not cover " + authoritativeRepDelta;

            if (why != null)
            {
                ModRuntime.LegacyInfo($"[TradeSync] refused p{sender}'s trade with '{msg.NpcName}': {why}");
                msg.Denied = true;
                SendTradeReceipt(net, sender, msg);
                if (npc != null)
                {
                    var truth = TradeInventorySync.BuildMessage(npc);
                    net.SendToPlayer(sender, NetMessageType.TradeInventorySync, w => truth.Serialize(w), DeliveryMethod.ReliableOrdered);
                }
                // After the undo (the client takes its own change back first): the party's number.
                if (standing != null)
                {
                    var rep = new ReputationSyncMessage { NpcName = msg.NpcName, Reputation = standing.reputation };
                    net.SendToPlayer(sender, NetMessageType.ReputationSync, w => rep.Serialize(w), DeliveryMethod.ReliableOrdered);
                }
                return;
            }

            if (nightmare)
            {
                ApplyNightmareStockChange(stock, reserved, salePlan);
                var bag = PeerItemPresence.CopyOf(sender);
                if (bag != null)
                {
                    if (bag.ContainsKey("map_bio3") && npc.name == "piotrek")
                    {
                        Character ch = npc.GetComponent<Character>();
                        if (ch != null)
                        {
                            ch.Health = 2f;
                            ch.maxHealth = 2f;
                        }
                    }
                    if (bag.ContainsKey(PassageKey))
                        msg.JournalKeys |= PassageJournalKey;
                    if (bag.ContainsKey(BrotherKey))
                        msg.JournalKeys |= BrotherJournalKey;
                }
                SendTradeReceipt(net, sender, msg);
                ApplyNightmareJournalKeys(msg.JournalKeys, consume: false);
            }
            else
            {
                for (int i = 0; i < msg.Bought.Length; i++)
                    RemoveFrom(stock, msg.Bought[i]);
            }
            for (int i = 0; !nightmare && i < msg.Sold.Length; i++)
            {
                InvSlot slot = stock.getNextFreeSlot();
                // The seller's copy of the stock had room; the host's is full (bought-back goods,
                // another player's sale). The item is the trader's now either way: it gets a slot.
                // Dropping it here lost it from the world while the seller kept the pay.
                if (slot == null)
                {
                    stock.addSlot();
                    slot = stock.getNextFreeSlot();
                }
                if (slot == null)
                {
                    ModRuntime.Log?.LogWarning("[TradeSync] no slot for a sold item in '" + msg.NpcName + "' stock");
                    continue;
                }
                Create(slot, msg.Sold[i]);
            }
            if (standing != null && (authoritativeRepDelta != 0 || authoritativeRepDelta != msg.RepDelta))
            {
                standing.reputation += authoritativeRepDelta;
                ReputationSyncUtil.MirrorSharedTraderReputation(msg.NpcName, standing.reputation);
                // Everyone, the trading client too: its own number was a guess from its copy.
                NpcAttackedIdSync.BroadcastFromHost(msg.NpcName, standing.reputation, standing.attackedID,
                    hasDead: true, dead: standing.dead, deadId: standing.deadID);
                ModRuntime.LegacyInfo($"[RepSync] p{sender}'s trade: shared rep '{msg.NpcName}' {authoritativeRepDelta:+0;-0;0} → {standing.reputation}");
            }
            // The host's own trade screen on this trader (another trader's, or none: vanilla
            // refreshReputation reads the talked-to NPC).
            if (TradeInventorySync.TradeOpenOn(npc))
            {
                stock.refreshReputation();
                stock.refreshIcons();
            }

            var after = TradeInventorySync.BuildMessage(npc);
            // An RN sale can be split across a different set of stacks on the host. The stock
            // handler subtracts any new buy tray before refreshing the trading peer's copy.
            if (nightmare)
                net.SendToPeersInWorld(NetMessageType.TradeInventorySync, after.Serialize, DeliveryMethod.ReliableOrdered);
            else
                net.SendToAllExcept(sender, NetMessageType.TradeInventorySync, after.Serialize, DeliveryMethod.ReliableOrdered);
            ModRuntime.LegacyInfo($"[TradeSync] applied p{sender}'s trade with '{msg.NpcName}'");
        }

        private static void SendTradeReceipt(LanNetworkManager net, int sender, TradeCommitMessage receipt)
        {
            if (InstalledGame.IsNightmare)
            {
                receipt.Bought = null;
                receipt.Sold = null;
                NightmareTradeReceipts[(sender, receipt.RequestId)] = receipt;
            }
            net.SendToPlayer(sender, NetMessageType.TradeCommit, w => receipt.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        private static void ApplyNightmareTradeReceipt(TradeCommitMessage receipt)
        {
            if (string.IsNullOrEmpty(receipt.RequestId)
                || !PendingNightmareTrades.TryGetValue(receipt.RequestId, out var pending))
                return;
            PendingNightmareTrades.Remove(receipt.RequestId);
            if (receipt.Denied)
                ClientUndo(pending);
            else
                ApplyNightmareJournalKeys(receipt.JournalKeys, consume: true);
        }

        private static void ApplyNightmareJournalKeys(byte keys, bool consume)
        {
            if ((keys & PassageJournalKey) != 0)
                ApplyNightmareJournalKey(PassageKey, consume);
            if ((keys & BrotherJournalKey) != 0)
                ApplyNightmareJournalKey(BrotherKey, consume);
        }

        private static void ApplyNightmareJournalKey(string key, bool consume)
        {
            Inventory bag = Player.Instance?.Inventory;
            Journal journal = Singleton<UI>.Instance?.journal;
            if (bag == null || journal == null || (consume && bag.getItemInPlayer(key) == null))
                return;
            if (journal.keysDict == null || !journal.keysDict.ContainsKey(key))
                bag.addJournalItem(key, showImmediately: consume);
            if (consume)
                bag.removeItemAmountFromPlayer(key, 1);
        }

        private static bool StockHas(Inventory stock, TradeEntry[] wanted, out int[] reserved)
        {
            reserved = new int[stock.slots.Count];
            for (int i = 0; i < wanted.Length; i++)
            {
                TradeEntry entry = wanted[i];
                if (entry.Count <= 0)
                    return false;
                int left = entry.Count;
                for (int pass = 0; pass < 2 && left > 0; pass++)
                {
                    for (int s = stock.slots.Count - 1; s >= 0 && left > 0; s--)
                    {
                        InvItemClass item = stock.slots[s].invItem;
                        if (!Matches(item, entry, pass))
                            continue;
                        int take = Mathf.Min(Mathf.Max(1, item.amount) - reserved[s], left);
                        reserved[s] += take;
                        left -= take;
                    }
                }
                if (left != 0)
                    return false;
            }
            return true;
        }

        private static int ComputeAuthoritativeNightmareRepDelta(NPC npc, Inventory stock, int[] bought, List<SalePlacement> sales)
        {
            int boughtVal = 0;
            int soldVal = 0;
            DialogueWindow dw = Singleton<UI>.Instance?.dialogueWindow;
            Player localPlayer = Player.Instance;
            Inventory sellInventory = dw?.exchangePlayer ?? localPlayer?.Inventory;
            NPC prevNpc = dw != null ? dw.npc : null;
            bool prevInDialogue = localPlayer != null && localPlayer.inDialogue;
            if (dw != null) dw.npc = npc;
            if (localPlayer != null) localPlayer.inDialogue = true;
            try
            {
                for (int i = 0; i < bought.Length; i++)
                {
                    if (bought[i] <= 0) continue;
                    InvItemClass item = stock.slots[i]?.invItem;
                    if (InvItemClass.isNull(item)) continue;
                    boughtVal += item.getSellValue() * bought[i];
                }
                for (int i = 0; i < sales.Count; i++)
                {
                    SalePlacement sale = sales[i];
                    if (sale == null || InvItemClass.isNull(sale.Item) || sale.Amount <= 0) continue;
                    InvSlot slot = sale.Item.slot;
                    Inventory prevInv = slot != null ? slot.inventory : null;
                    if (slot != null && prevInv == null)
                        slot.inventory = sellInventory;
                    try
                    {
                        soldVal += sale.Item.getSellValue() * sale.Amount;
                    }
                    finally
                    {
                        if (slot != null && prevInv == null)
                            slot.inventory = null;
                    }
                }
            }
            finally
            {
                if (dw != null) dw.npc = prevNpc;
                if (localPlayer != null) localPlayer.inDialogue = prevInDialogue;
            }
            return soldVal - boughtVal;
        }

        private static bool TryPlanNightmareSales(Inventory stock, string npcName, int[] bought, TradeEntry[] sold,
            bool strong, out List<SalePlacement> placements)
        {
            placements = new List<SalePlacement>(sold.Length);
            bool mutator10Cap = Core.currentProfile != null && Core.currentProfile.int4 == 10
                && npcName != "piotrek" && npcName != "cripple" && npcName != "doctor";
            int maxSlots = mutator10Cap ? Mathf.Min(bought.Length, 30) : bought.Length;
            var counts = new int[maxSlots];
            var definitions = new InvItem[maxSlots];
            var identities = new InvItemClass[maxSlots];
            for (int i = 0; i < counts.Length; i++)
            {
                InvItemClass current = stock.slots[i].invItem;
                if (InvItemClass.isNull(current))
                    continue;
                counts[i] = Mathf.Max(1, current.amount) - bought[i];
                definitions[i] = current.baseClass;
                identities[i] = current;
            }

            foreach (TradeEntry entry in sold)
            {
                InvItem definition = Singleton<ItemsDatabase>.Instance?.getItem(entry.IsRecipe ? "recipe" : entry.Type,
                    instantiate: false);
                if (definition == null || entry.Count <= 0 || (!definition.stackable && entry.Count != 1))
                    return false;
                InvItemClass item = Create(new InvSlot(), entry);
                if (InvItemClass.isNull(item))
                    return false;

                int remaining = entry.Count;
                for (int i = 0; definition.stackable && i < counts.Length && remaining > 0; i++)
                {
                    InvItem target = definitions[i];
                    if (counts[i] <= 0 || target == null || !target.stackable || target.type != definition.type
                        || !InvItemTransferApply.IdentityMatches(identities[i], entry.NightmareExtras, entry.Upgrades))
                        continue;
                    int cap = NightmareStrongStackPatch.EffectiveMaxAmount(target, strong);
                    int amount = Mathf.Min(remaining, cap - counts[i]);
                    if (amount <= 0)
                        continue;
                    placements.Add(new SalePlacement { Slot = i, Item = item, Amount = amount, Stack = true });
                    counts[i] += amount;
                    remaining -= amount;
                }
                while (remaining > 0)
                {
                    int free = System.Array.IndexOf(counts, 0);
                    if (free < 0)
                        return false;
                    int amount = Mathf.Min(remaining, NightmareStrongStackPatch.EffectiveMaxAmount(definition, strong));
                    placements.Add(new SalePlacement { Slot = free, Item = item, Amount = amount });
                    counts[free] = amount;
                    definitions[free] = definition;
                    identities[free] = item;
                    remaining -= amount;
                }
            }
            return true;
        }

        private static void ApplyNightmareStockChange(Inventory stock, int[] bought, List<SalePlacement> sales)
        {
            for (int i = 0; i < bought.Length; i++)
            {
                if (bought[i] == 0)
                    continue;
                InvSlot slot = stock.slots[i];
                if (bought[i] >= slot.invItem.amount)
                    slot.removeItem();
                else
                    slot.invItem.amount -= bought[i];
            }
            foreach (SalePlacement sale in sales)
            {
                InvSlot slot = stock.slots[sale.Slot];
                if (sale.Stack)
                {
                    slot.invItem.durability = InvItemClass.getStackedDurability(slot.invItem, sale.Item, sale.Amount);
                    slot.invItem.amount += sale.Amount;
                }
                else
                {
                    slot.invItem = new InvItemClass(sale.Item) { amount = sale.Amount };
                    slot.invItem.initialize(slot);
                }
            }
        }

        private static bool Matches(InvItemClass item, TradeEntry entry, int pass)
        {
            if (!ContainerSyncHelpers.ItemTypeMatchesWire(item, entry.Type, entry.IsRecipe))
                return false;
            bool sameWear = Mathf.Abs(item.durability - entry.Durability) < 0.001f && item.ammo == entry.Ammo;
            if (!InstalledGame.IsNightmare)
                return pass == 1 || sameWear;
            return pass == 0 && sameWear && InvItemTransferApply.IdentityMatches(item, entry.NightmareExtras, entry.Upgrades);
        }

        internal static void RemoveFrom(Inventory inv, TradeEntry e)
        {
            int left = e.Count;
            // First the stack that matches exactly (same wear and magazine), then any.
            for (int pass = 0; pass < 2 && left > 0; pass++)
            {
                for (int s = inv.slots.Count - 1; s >= 0 && left > 0; s--)
                {
                    InvItemClass it = inv.slots[s].invItem;
                    if (!Matches(it, e, pass))
                        continue;
                    int take = Mathf.Min(it.amount > 0 ? it.amount : 1, left);
                    left -= take;
                    if (take >= it.amount)
                        inv.slots[s].removeItem();
                    else
                        it.removeAmount(take);
                }
            }
        }

        private static InvItemClass Create(InvSlot slot, TradeEntry e)
        {
            InvItem def = Singleton<ItemsDatabase>.Instance != null
                ? Singleton<ItemsDatabase>.Instance.getItem(e.Type, instantiate: false)
                : null;
            bool hasAmmo = def != null && def.hasAmmo;
            InvItemClass created = slot.createItem(e.Type, hasAmmo ? e.Ammo : e.Count, 1f, InvItem.ModifierQuality.none, e.IsRecipe);
            if (InvItemClass.isNull(created))
                return null;
            InvItemTransferApply.ApplyMeta(created, e.Durability, e.Ammo, e.Active);
            InvItemUpgradeWire.Apply(created, e.Upgrades);
            InvItemTransferApply.ApplyExtras(created, e.NightmareExtras);
            InvItemTransferApply.ApplyMountedLightCharge(created, e.MountedLightCharge);
            return created;
        }

        /// <summary>Goods that do not fit the bag, dropped at the player (with their wear and upgrades).</summary>
        private static void DropAtPlayer(List<TradeEntry> goods)
        {
            Player p = Player.Instance;
            DialogueWindow dw = Singleton<UI>.Instance != null ? Singleton<UI>.Instance.dialogueWindow : null;
            Inventory scratch = dw != null ? dw.exchangePlayer : null;
            for (int i = 0; i < goods.Count; i++)
            {
                InvSlot slot = scratch != null ? scratch.getNextFreeSlot() : null;
                InvItemClass item = p != null && slot != null ? Create(slot, goods[i]) : null;
                if (item == null)
                {
                    ModRuntime.Log?.LogWarning("[TradeSync] refused trade: could not give back " + goods[i].Type);
                    continue;
                }
                p.spawnDroppedInvItem(item);
                slot.removeItem();
                ModRuntime.LegacyInfo("[TradeSync] refused trade: no room, dropped " + goods[i].Type + " at the player");
            }
        }

        /// <summary>The host refused: give the purchases back and take the traded goods back.</summary>
        private static void ClientUndo(TradeCommitMessage msg)
        {
            Player p = Player.Instance;
            if (p == null)
                return;
            for (int i = 0; i < msg.Bought.Length; i++)
            {
                TradeEntry e = msg.Bought[i];
                ContainerSyncHelpers.RemoveGrantedFromPlayer(e.Type, e.IsRecipe, e.Count, e.Durability, e.Ammo,
                    e.NightmareExtras, e.Upgrades);
            }
            var noRoom = new List<TradeEntry>();
            for (int i = 0; i < msg.Sold.Length; i++)
            {
                InvSlot slot = p.Inventory.getNextFreeSlotInPlayer();
                if (slot == null)
                {
                    noRoom.Add(msg.Sold[i]);
                    continue;
                }
                Create(slot, msg.Sold[i]);
            }
            // The bag filled up meanwhile (the purchases are gone again, but the player may have
            // picked things up): the goods land at the player's feet. Dropped here they were lost.
            // Next frame: the drop is not sent while this message is being applied.
            if (noRoom.Count > 0)
                Singleton<Controller>.Instance.waitFramesAndRun(() => DropAtPlayer(noRoom), 1);
            p.Inventory.refreshIcons();
            p.Hotbar.refreshIcons();
            // The standing the trade moved here goes back with the goods. A shared one is then
            // set to the party's by the host's next message.
            Flags flags = Singleton<Flags>.Instance;
            Flags.NPCState standing = flags != null ? flags.getNPCState(msg.NpcName) : null;
            if (standing != null && msg.RepDelta != 0)
            {
                standing.reputation -= msg.RepDelta;
                ReputationSyncUtil.RefreshOpenTrade(msg.NpcName);
            }
            ModRuntime.LegacyInfo($"[TradeSync] host refused the trade with '{msg.NpcName}' — undone");
        }
    }
}
