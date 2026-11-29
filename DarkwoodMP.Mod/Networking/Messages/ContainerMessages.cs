namespace DWMPHorde.Networking
{
    public enum ContainerAction : byte
    {
        TakeItem = 0,
        PlaceItem = 1,
        RemoveItem = 2,
        Searched = 3,
        /// <summary>Client closed a world container. Host replays onCloseContainer.</summary>
        CloseContainer = 4,
        /// <summary>Reoccurring Nightmare: a battery refilled the mounted light on an existing item.</summary>
        RechargeMountedLight = 5,
        DismantleItem = 6,
        UseSharedTool = 7,
        SharedToolReceipt = 8,
    }

    public struct ContainerItemMessage
    {
        public float PosX, PosY, PosZ;
        public ContainerAction Action;
        public byte SlotIndex;
        public string ItemType;
        public int Amount;
        public float Durability;
        public int Ammo;
        public bool IsPlayerPlaced;
        /// <summary>ItemType is recipeFor when true.</summary>
        public bool IsRecipe;
        /// <summary>Workbench ItemUpgrade names.</summary>
        public string[] Upgrades;
        /// <summary>Flashlight / toggle on.</summary>
        public bool ShouldBeActive;
        public float MountedLightCharge;
        public NightmareItemExtras NightmareExtras;
        /// <summary>
        /// The container's vanilla save id (0: none). Both games loaded the same save, so a
        /// container from it has the same id everywhere; the receiver finds it by that first. A
        /// broken wardrobe slides on its own on each machine, and by position alone the host found
        /// no container at the client's spot and refused every take from it.
        /// </summary>
        public int SaveId;
        public int ToolGrabId;
        public int ToolRequestId;
        public string ToolType;
        public int ToolSourceSaveId;
        public float ToolSourceX, ToolSourceY, ToolSourceZ;
        public byte ToolSourceSlot;
        public bool ToolInSharedSlot;
        public bool ToolAccepted;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put((byte)Action);
            w.Put(SlotIndex);
            w.Put(ItemType ?? "");
            w.Put(Amount);
            w.Put(Durability);
            w.Put(Ammo);
            w.Put(IsPlayerPlaced);
            w.Put(IsRecipe);
            DWMPHorde.Sync.InvItemUpgradeWire.Write(w, Upgrades);
            w.Put(ShouldBeActive);
            w.Put(MountedLightCharge);
            NightmareExtras.Write(w);
            w.Put(SaveId);
            if (Action == ContainerAction.RemoveItem)
                w.Put(ToolGrabId);
            if (Action == ContainerAction.UseSharedTool)
            {
                w.Put(ToolRequestId); w.Put(ToolType ?? ""); w.Put(ToolGrabId); w.Put(ToolInSharedSlot);
                if (ToolInSharedSlot)
                {
                    w.Put(ToolSourceSaveId); w.Put(ToolSourceSlot);
                    w.Put(ToolSourceX); w.Put(ToolSourceY); w.Put(ToolSourceZ);
                }
            }
            if (Action == ContainerAction.SharedToolReceipt)
            {
                w.Put(ToolRequestId); w.Put(ToolAccepted);
            }
        }

        public static ContainerItemMessage Deserialize(NetReader r)
        {
            var msg = new ContainerItemMessage
            {
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                Action = (ContainerAction)r.GetByte(),
                SlotIndex = r.GetByte(),
                ItemType = r.GetString(),
                Amount = r.GetInt(),
                Durability = r.GetFloat(),
                Ammo = r.GetInt(),
                IsPlayerPlaced = r.GetBool(),
                IsRecipe = r.GetBool()
            };
            msg.Upgrades = DWMPHorde.Sync.InvItemUpgradeWire.Read(r);
            msg.ShouldBeActive = r.GetBool();
            msg.MountedLightCharge = r.GetFloat();
            msg.NightmareExtras = NightmareItemExtras.Read(r);
            msg.SaveId = r.GetInt();
            if (msg.Action == ContainerAction.RemoveItem)
                msg.ToolGrabId = r.GetInt();
            if (msg.Action == ContainerAction.UseSharedTool)
            {
                msg.ToolRequestId = r.GetInt();
                msg.ToolType = r.GetString();
                msg.ToolGrabId = r.GetInt();
                msg.ToolInSharedSlot = r.GetBool();
                if (msg.ToolInSharedSlot)
                {
                    msg.ToolSourceSaveId = r.GetInt();
                    msg.ToolSourceSlot = r.GetByte();
                    msg.ToolSourceX = r.GetFloat(); msg.ToolSourceY = r.GetFloat(); msg.ToolSourceZ = r.GetFloat();
                }
            }
            if (msg.Action == ContainerAction.SharedToolReceipt)
            {
                msg.ToolRequestId = r.GetInt();
                msg.ToolAccepted = r.GetBool();
            }
            return msg;
        }
    }

    public struct ContainerStateRequestMessage
    {
        public float PosX, PosY, PosZ;
        public int TargetEntityHash;
        /// <summary>The container's vanilla save id (0: none), as in <see cref="ContainerItemMessage.SaveId"/>.</summary>
        public int SaveId;
        public int FirstOpenId;
        public bool WorkbenchStorage;

        public void Serialize(NetWriter w) { w.Put(PosX); w.Put(PosY); w.Put(PosZ); w.Put(TargetEntityHash); w.Put(SaveId); w.Put(FirstOpenId); w.Put(WorkbenchStorage); }
        public static ContainerStateRequestMessage Deserialize(NetReader r) => new ContainerStateRequestMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            TargetEntityHash = r.GetInt(),
            SaveId = r.GetInt(),
            FirstOpenId = r.GetInt(),
            WorkbenchStorage = r.GetBool()
        };
    }

    internal struct WorkbenchCraftMessage
    {
        internal int Id, BenchLevel, SaveId, RecipeIndex;
        internal float X, Y, Z;
        internal bool Reply, Accepted, Refund;
        internal byte Bonus;
        internal string Product;
        internal float[] PersonalContributions;

        internal void Serialize(NetWriter writer)
        {
            writer.Put(Id); writer.Put(Reply);
            if (Reply)
            {
                writer.Put(Accepted); writer.Put(Bonus); writer.Put(Refund);
                return;
            }
            writer.Put(BenchLevel); writer.Put(SaveId); writer.Put(RecipeIndex);
            writer.Put(X); writer.Put(Y); writer.Put(Z);
            writer.Put(Product ?? "");
            writer.Put((byte)(PersonalContributions?.Length ?? 0));
            if (PersonalContributions != null)
                foreach (float contribution in PersonalContributions)
                    writer.Put(contribution);
        }

        internal static WorkbenchCraftMessage Deserialize(NetReader reader)
        {
            var msg = new WorkbenchCraftMessage { Id = reader.GetInt(), Reply = reader.GetBool() };
            if (msg.Reply)
            {
                msg.Accepted = reader.GetBool(); msg.Bonus = reader.GetByte(); msg.Refund = reader.GetBool();
                return msg;
            }
            msg.BenchLevel = reader.GetInt(); msg.SaveId = reader.GetInt(); msg.RecipeIndex = reader.GetInt();
            msg.X = reader.GetFloat(); msg.Y = reader.GetFloat(); msg.Z = reader.GetFloat();
            msg.Product = reader.GetString();
            msg.PersonalContributions = new float[reader.GetByte()];
            for (int i = 0; i < msg.PersonalContributions.Length; i++)
                msg.PersonalContributions[i] = reader.GetFloat();
            return msg;
        }
    }

    /// <summary>
    /// Host→client deny for container take OR place races.
    /// Mode 0: take/remove lost — remove optimistic loot from player.
    /// Mode 1: place lost (slot type clash / bad amount) — add item back to player;
    /// host also pushes ContainerStateSync so the container slot is corrected.
    /// Durability/Ammo/Upgrades/ShouldBeActive describe the item for the place refund.
    /// </summary>
    public struct ContainerTakeDeniedMessage
    {
        public const byte ModeTakeRefund = 0;
        public const byte ModePlaceRefund = 1;
        /// <summary>
        /// Take refused because the host has no such container: the taker's copy holds the only
        /// trace of the item, so it goes back into that container, not out of the game.
        /// </summary>
        public const byte ModeTakeReturn = 2;

        public float PosX, PosY, PosZ;
        public byte SlotIndex;
        public string ItemType;
        public int Amount;
        /// <summary>0 = take refund (remove from player); 1 = place refund (add to player).</summary>
        public byte Mode;
        public bool IsRecipe;
        public float Durability;
        public int Ammo;
        /// <summary>Place-refund workbench upgrades.</summary>
        public string[] Upgrades;
        /// <summary>Place-refund shouldBeActive.</summary>
        public bool ShouldBeActive;
        public float MountedLightCharge;
        public NightmareItemExtras NightmareExtras;
        /// <summary>The container's vanilla save id (0: none), as in <see cref="ContainerItemMessage.SaveId"/>.</summary>
        public int SaveId;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(SlotIndex);
            w.Put(ItemType ?? "");
            w.Put(Amount);
            w.Put(Mode);
            w.Put(IsRecipe);
            w.Put(Durability);
            w.Put(Ammo);
            DWMPHorde.Sync.InvItemUpgradeWire.Write(w, Upgrades);
            w.Put(ShouldBeActive);
            w.Put(MountedLightCharge);
            NightmareExtras.Write(w);
            w.Put(SaveId);
        }

        public static ContainerTakeDeniedMessage Deserialize(NetReader r)
        {
            var msg = new ContainerTakeDeniedMessage
            {
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                SlotIndex = r.GetByte(),
                ItemType = r.GetString(),
                Amount = r.GetInt(),
                Mode = r.GetByte(),
                IsRecipe = r.GetBool(),
                Durability = r.GetFloat(),
                Ammo = r.GetInt()
            };
            msg.Upgrades = DWMPHorde.Sync.InvItemUpgradeWire.Read(r);
            msg.ShouldBeActive = r.GetBool();
            msg.MountedLightCharge = r.GetFloat();
            msg.NightmareExtras = NightmareItemExtras.Read(r);
            msg.SaveId = r.GetInt();
            return msg;
        }
    }

    public struct SlotStateEntry
    {
        public byte SlotIndex;
        public string ItemType;
        public int Amount;
        public float Durability;
        public int Ammo;
        /// <summary>Vanilla InvItemClass.isRecipe. ItemType is recipeFor when set.</summary>
        public bool IsRecipe;
        /// <summary>Workbench ItemUpgrade names.</summary>
        public string[] Upgrades;
        /// <summary>shouldBeActive (flashlight on).</summary>
        public bool ShouldBeActive;
        public float MountedLightCharge;
        public NightmareItemExtras NightmareExtras;
    }

    public struct ContainerStateSyncMessage
    {
        internal const int MaxCapacity = byte.MaxValue + 1;
        public float PosX, PosY, PosZ;
        public int EntityHash;
        public int SlotCount;
        public SlotStateEntry[] Slots;
        public bool HasCapacity;
        public int Capacity;
        public bool Searched;
        public int FirstOpenId;
        public bool FirstOpenAllowed;
        /// <summary>The container's vanilla save id (0: none), as in <see cref="ContainerItemMessage.SaveId"/>.</summary>
        public int SaveId;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(EntityHash);
            w.Put(SlotCount);
            w.Put(HasCapacity ? Capacity : -1);
            w.Put(Searched);
            w.Put(FirstOpenId);
            w.Put(FirstOpenAllowed);
            for (int i = 0; i < SlotCount; i++)
            {
                w.Put(Slots[i].SlotIndex);
                w.Put(Slots[i].ItemType ?? "");
                w.Put(Slots[i].Amount);
                w.Put(Slots[i].Durability);
                w.Put(Slots[i].Ammo);
            }
            for (int i = 0; i < SlotCount; i++)
                w.Put(Slots[i].IsRecipe);
            for (int i = 0; i < SlotCount; i++)
                DWMPHorde.Sync.InvItemUpgradeWire.Write(w, i < Slots.Length ? Slots[i].Upgrades : null);
            for (int i = 0; i < SlotCount; i++)
                w.Put(i < Slots.Length && Slots[i].ShouldBeActive);
            for (int i = 0; i < SlotCount; i++)
                w.Put(Slots[i].MountedLightCharge);
            for (int i = 0; i < SlotCount; i++)
                Slots[i].NightmareExtras.Write(w);
            w.Put(SaveId);
        }

        public static ContainerStateSyncMessage Deserialize(NetReader r)
        {
            var msg = new ContainerStateSyncMessage
            {
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                EntityHash = r.GetInt(),
                SlotCount = r.GetInt()
            };
            if (msg.SlotCount < 0 || msg.SlotCount > 4096)
                throw new System.IO.InvalidDataException("ContainerStateSync slot count " + msg.SlotCount);
            int capacity = r.GetInt();
            if (capacity < -1 || capacity > MaxCapacity || (capacity >= 0 && msg.SlotCount > capacity))
                throw new System.IO.InvalidDataException("ContainerStateSync capacity " + capacity);
            msg.HasCapacity = capacity >= 0;
            msg.Capacity = capacity >= 0 ? capacity : 0;
            msg.Searched = r.GetBool();
            msg.FirstOpenId = r.GetInt();
            msg.FirstOpenAllowed = r.GetBool();
            msg.Slots = new SlotStateEntry[msg.SlotCount];
            for (int i = 0; i < msg.SlotCount; i++)
            {
                msg.Slots[i] = new SlotStateEntry
                {
                    SlotIndex = r.GetByte(),
                    ItemType = r.GetString(),
                    Amount = r.GetInt(),
                    Durability = r.GetFloat(),
                    Ammo = r.GetInt()
                };
            }
            for (int i = 0; i < msg.SlotCount; i++)
                msg.Slots[i].IsRecipe = r.GetBool();
            for (int i = 0; i < msg.SlotCount; i++)
                msg.Slots[i].Upgrades = DWMPHorde.Sync.InvItemUpgradeWire.Read(r);
            for (int i = 0; i < msg.SlotCount; i++)
                msg.Slots[i].ShouldBeActive = r.GetBool();
            for (int i = 0; i < msg.SlotCount; i++)
                msg.Slots[i].MountedLightCharge = r.GetFloat();
            for (int i = 0; i < msg.SlotCount; i++)
                msg.Slots[i].NightmareExtras = NightmareItemExtras.Read(r);
            msg.SaveId = r.GetInt();
            return msg;
        }
    }
}
