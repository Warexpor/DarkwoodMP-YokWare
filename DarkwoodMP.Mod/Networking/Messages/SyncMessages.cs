using UnityEngine;

namespace DWMPHorde.Networking
{
    public struct FlagSyncMessage
    {
        public string Name;
        public bool IsInt;
        public bool BoolValue;
        public int IntValue;

        public void Serialize(NetWriter w) { w.Put(Name ?? ""); w.Put(IsInt); w.Put(BoolValue); w.Put(IntValue); }
        public static FlagSyncMessage Deserialize(NetReader r) => new FlagSyncMessage { Name = r.GetString(), IsInt = r.GetBool(), BoolValue = r.GetBool(), IntValue = r.GetInt() };
    }

    public struct TradeSyncMessage
    {
        public string NpcName;
        public int ItemCount;
        public string[] ItemTypes;
        public int[] Amounts;

        public void Serialize(NetWriter w)
        {
            w.Put(NpcName ?? ""); w.Put(ItemCount);
            for (int i = 0; i < ItemCount; i++)
            { w.Put(ItemTypes?[i] ?? ""); w.Put(Amounts != null && i < Amounts.Length ? Amounts[i] : 1); }
        }

        public static TradeSyncMessage Deserialize(NetReader r)
        {
            var msg = new TradeSyncMessage { NpcName = r.GetString(), ItemCount = r.GetInt() };
            if (msg.ItemCount < 0 || msg.ItemCount > 4096) msg.ItemCount = 0;
            msg.ItemTypes = new string[msg.ItemCount]; msg.Amounts = new int[msg.ItemCount];
            for (int i = 0; i < msg.ItemCount; i++) { msg.ItemTypes[i] = r.GetString(); msg.Amounts[i] = r.GetInt(); }
            return msg;
        }
    }

    /// <summary>
    /// Absolute trader shop stock (type → total amount). Used for join bulk,
    /// post-trade, and host morning restock so all peers share one assortment.
    /// </summary>
    public struct TradeInventorySyncMessage
    {
        public string NpcName;
        public int ItemCount;
        public string[] ItemTypes;
        public int[] Amounts;
        /// <summary>True when this stock belongs to the dream-pad copy, not the overworld twin.</summary>
        public bool InDream;
        /// <summary>Which body, when two traders share a name (valid when HasPos).</summary>
        public bool HasPos;
        public float PosX, PosY, PosZ;
        /// <summary>
        /// Per-entry recipe flag. ItemTypes stores recipeFor when true
        /// (vanilla InvItemClass ctor flips type to "recipe").
        /// </summary>
        public bool[] IsRecipe;
        /// <summary>Absolute durability per entry.</summary>
        public float[] Durabilities;
        /// <summary>Per-entry workbench upgrade names.</summary>
        public string[][] Upgrades;
        /// <summary>Per-entry shouldBeActive (flashlight on).</summary>
        public bool[] ShouldBeActive;
        public bool HasCapacity;
        public int Capacity;
        public int[] SlotIndices;
        public float[] MountedLightCharges;
        public NightmareItemExtras[] NightmareExtras;
        public int OpenRequestId;
        public byte ActorVitalUpgrades;

        public void Serialize(NetWriter w)
        {
            w.Put(NpcName ?? "");
            w.Put(ItemCount);
            for (int i = 0; i < ItemCount; i++)
            {
                w.Put(ItemTypes?[i] ?? "");
                w.Put(Amounts != null && i < Amounts.Length ? Amounts[i] : 0);
            }
            w.Put(InDream);
            w.Put(HasPos);
            w.Put(PosX);
            w.Put(PosY);
            w.Put(PosZ);
            for (int i = 0; i < ItemCount; i++)
                w.Put(IsRecipe != null && i < IsRecipe.Length && IsRecipe[i]);
            for (int i = 0; i < ItemCount; i++)
                w.Put(Durabilities != null && i < Durabilities.Length ? Durabilities[i] : 0f);
            for (int i = 0; i < ItemCount; i++)
                DWMPHorde.Sync.InvItemUpgradeWire.Write(w, Upgrades != null && i < Upgrades.Length ? Upgrades[i] : null);
            for (int i = 0; i < ItemCount; i++)
                w.Put(ShouldBeActive != null && i < ShouldBeActive.Length && ShouldBeActive[i]);
            w.Put(HasCapacity);
            if (HasCapacity)
                w.Put(Capacity);
            w.Put(OpenRequestId);
            w.Put(ActorVitalUpgrades);
            for (int i = 0; i < ItemCount; i++)
            {
                w.Put(SlotIndices != null && i < SlotIndices.Length ? SlotIndices[i] : i);
                w.Put(MountedLightCharges != null && i < MountedLightCharges.Length ? MountedLightCharges[i] : -1f);
                (NightmareExtras != null && i < NightmareExtras.Length ? NightmareExtras[i] : default).Write(w);
            }
        }

        public static TradeInventorySyncMessage Deserialize(NetReader r)
        {
            var msg = new TradeInventorySyncMessage { NpcName = r.GetString(), ItemCount = r.GetInt() };
            if (msg.ItemCount < 0 || msg.ItemCount > 4096)
                throw new System.IO.InvalidDataException("TradeInventorySync item count " + msg.ItemCount);
            int n = msg.ItemCount;
            msg.ItemTypes = new string[n];
            msg.Amounts = new int[n];
            for (int i = 0; i < n; i++)
            {
                msg.ItemTypes[i] = r.GetString();
                msg.Amounts[i] = r.GetInt();
            }
            msg.InDream = r.GetBool();
            msg.HasPos = r.GetBool();
            msg.PosX = r.GetFloat();
            msg.PosY = r.GetFloat();
            msg.PosZ = r.GetFloat();
            msg.IsRecipe = new bool[n];
            msg.Durabilities = new float[n];
            for (int i = 0; i < n; i++)
                msg.IsRecipe[i] = r.GetBool();
            for (int i = 0; i < n; i++)
                msg.Durabilities[i] = r.GetFloat();
            msg.Upgrades = new string[n][];
            for (int i = 0; i < n; i++)
                msg.Upgrades[i] = DWMPHorde.Sync.InvItemUpgradeWire.Read(r);
            msg.ShouldBeActive = new bool[n];
            for (int i = 0; i < n; i++)
                msg.ShouldBeActive[i] = r.GetBool();
            msg.HasCapacity = r.GetBool();
            msg.Capacity = msg.HasCapacity ? r.GetInt() : 0;
            msg.OpenRequestId = r.GetInt();
            msg.ActorVitalUpgrades = r.GetByte();
            if (msg.HasCapacity && (msg.Capacity < n || msg.Capacity > ContainerStateSyncMessage.MaxCapacity))
                throw new System.IO.InvalidDataException("Invalid trader capacity " + msg.Capacity);
            msg.SlotIndices = new int[n];
            msg.MountedLightCharges = new float[n];
            msg.NightmareExtras = new NightmareItemExtras[n];
            for (int i = 0; i < n; i++)
            {
                msg.SlotIndices[i] = r.GetInt();
                msg.MountedLightCharges[i] = r.GetFloat();
                msg.NightmareExtras[i] = NightmareItemExtras.Read(r);
            }
            return msg;
        }
    }

    public struct DialogOutcomeSyncMessage
    {
        public string NpcName;
        public int DecisionIndex;
        public string DialogueName;
        public int BoardIndex;
        /// <summary>DialogueButton.destDialogueName. The host applies this node without matching UI.</summary>
        public string TargetDialogueName;
        /// <summary>
        /// Where the speaker's NPC stands and its world (dream-pad twin or overworld). NPC.name is
        /// not unique (every hideout's oven is "oven"); the host binds the one at this spot.
        /// </summary>
        public bool HasPos;
        public float PosX, PosY, PosZ;
        public bool Dream;

        public void Serialize(NetWriter w)
        {
            w.Put(NpcName ?? "");
            w.Put(DecisionIndex);
            w.Put(DialogueName ?? "");
            w.Put(BoardIndex);
            w.Put(TargetDialogueName ?? "");
            w.Put(HasPos);
            w.Put(PosX);
            w.Put(PosY);
            w.Put(PosZ);
            w.Put(Dream);
        }
        public static DialogOutcomeSyncMessage Deserialize(NetReader r) => new DialogOutcomeSyncMessage
        {
            NpcName = r.GetString(),
            DecisionIndex = r.GetInt(),
            DialogueName = r.GetString(),
            BoardIndex = r.GetInt(),
            TargetDialogueName = r.GetString(),
            HasPos = r.GetBool(),
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            Dream = r.GetBool()
        };
    }

    /// <summary>Compact per-peer bag presence for EventTrigger haveItem (protocol 25).</summary>
    public struct PeerHasItemMessage
    {
        public int PlayerId;
        public string ItemType;
        public int Amount;

        public void Serialize(NetWriter w)
        {
            w.Put(PlayerId);
            w.Put(ItemType ?? "");
            w.Put(Amount);
        }

        public static PeerHasItemMessage Deserialize(NetReader r) => new PeerHasItemMessage
        {
            PlayerId = r.GetInt(),
            ItemType = r.GetString(),
            Amount = r.GetInt()
        };
    }

    /// <summary>
    /// NPC dialogue lock: client request or host grant, deny, or release
    /// fan-out. IsRequest is true only on client→host acquire attempts.
    /// </summary>
    public struct DialogNpcLockMessage
    {
        public string NpcName;
        public int OwnerPlayerId;
        public bool Granted;
        public bool Release;
        public bool IsRequest;
        /// <summary>
        /// The lock's world: the NPC is the dream-pad twin (true) or the overworld one. The
        /// requester's view on a request; the host's decision on grant / deny / release.
        /// </summary>
        public bool Dream;
        /// <summary>Client lease renewal of a talk already open: never a fresh grant on the host.</summary>
        public bool Renewal;
        /// <summary>
        /// Where the NPC stands. NPC.name is not unique (ovens, doctors, musicians): the lock is
        /// on the NPC of that name at this spot, so two players at two hideouts' ovens do not
        /// block each other.
        /// </summary>
        public bool HasPos;
        public float PosX, PosY, PosZ;

        public void Serialize(NetWriter w)
        {
            w.Put(NpcName ?? "");
            w.Put(OwnerPlayerId);
            w.Put(Granted);
            w.Put(Release);
            w.Put(IsRequest);
            w.Put(Dream);
            w.Put(Renewal);
            w.Put(HasPos);
            w.Put(PosX);
            w.Put(PosY);
            w.Put(PosZ);
        }

        public static DialogNpcLockMessage Deserialize(NetReader r)
        {
            var msg = new DialogNpcLockMessage
            {
                NpcName = r.GetString(),
                OwnerPlayerId = r.GetInt(),
                Granted = r.GetBool(),
                Release = r.GetBool(),
                IsRequest = r.GetBool()
            };
            msg.Dream = r.GetBool();
            msg.Renewal = r.GetBool();
            msg.HasPos = r.GetBool();
            msg.PosX = r.GetFloat();
            msg.PosY = r.GetFloat();
            msg.PosZ = r.GetFloat();
            return msg;
        }
    }

    /// <summary>
    /// Yokyy DialogueSync v2 body: base64 tree snapshot (alreadyShown/disabled/specials/portrait + NPC wants/rep).
    /// </summary>
    public struct DialogTreeStateMessage
    {
        public string Payload;

        public void Serialize(NetWriter w) => w.PutLongString(Payload);
        public static DialogTreeStateMessage Deserialize(NetReader r) => new DialogTreeStateMessage
        {
            Payload = r.GetLongString()
        };
    }

    public struct RemotePlayerForwardMessage
    {
        public int OriginalPlayerId;
        public byte InnerType;
        public byte[] InnerPayload;

        public void Serialize(NetWriter w) { w.Put(OriginalPlayerId); w.Put(InnerType); w.Put(InnerPayload); }
        public static void WriteSlice(NetWriter w, int originalPlayerId, byte innerType, byte[] data, int offset, int length)
        {
            w.Put(originalPlayerId);
            w.Put(innerType);
            w.Put(data, offset, length);
        }
        public static RemotePlayerForwardMessage Deserialize(NetReader r) => new RemotePlayerForwardMessage { OriginalPlayerId = r.GetInt(), InnerType = r.GetByte(), InnerPayload = r.GetBytes() };
    }

    /// <summary>How a creature one-shot is played, matching the vanilla call that played it on the host.</summary>
    public enum EntitySoundKind : byte
    {
        /// <summary><c>CharacterSounds.play</c>: overlaps the creature's other sounds.</summary>
        Play = 0,
        /// <summary><c>CharacterSounds.playSingleInstance</c> / <c>playGrowl</c>: cuts the creature's previous voice line.</summary>
        Single = 1,
        /// <summary><c>AudioController.Play</c> parented to the creature: footsteps, shots, sniffs, howls.</summary>
        Attached = 2,
        /// <summary><c>CharacterSounds.playGetHitByAxe1</c>.</summary>
        GetHit = 3,
        /// <summary>The creature's death line.</summary>
        Death = 4,
    }

    /// <summary>
    /// Host→clients: a one-shot a host creature played. Loops are not sent here; the creature's
    /// current loop travels in its <see cref="EntitySnapshotNet.Loop"/>.
    /// </summary>
    public struct EntitySoundMessage
    {
        public short HostId;
        public EntitySoundKind Kind;
        public string SoundId;
        public float Volume;
        /// <summary>GetHit: the player whose attack the host was applying (-1: host or AI).</summary>
        public int AttackerId;

        public void Serialize(NetWriter w)
        {
            w.Put(HostId); w.Put((byte)Kind); w.Put(SoundId ?? string.Empty); w.Put(Volume); w.Put(AttackerId);
        }

        public static EntitySoundMessage Deserialize(NetReader r) => new EntitySoundMessage
        {
            HostId = r.GetShort(),
            Kind = (EntitySoundKind)r.GetByte(),
            SoundId = r.GetString(),
            Volume = r.GetFloat(),
            AttackerId = r.GetInt()
        };
    }

    /// <summary>
    /// Host→clients: a banshee started or stopped screaming at a player. Every peer turns the
    /// banshee's sight light on or off; only <see cref="VictimId"/> hears the scream, feels the
    /// shake and sees the overlay (vanilla plays them for the one player it sees).
    /// </summary>
    public struct TradeEntry
    {
        public string Type;
        public bool IsRecipe;
        /// <summary>Stack amount.</summary>
        public int Count;
        public float Durability;
        public int Ammo;
        public bool Active;
        public string[] Upgrades;
        public float MountedLightCharge;
        public NightmareItemExtras NightmareExtras;

        public void Serialize(NetWriter w)
        {
            w.Put(Type ?? "");
            w.Put(IsRecipe);
            w.Put(Count);
            w.Put(Durability);
            w.Put(Ammo);
            w.Put(Active);
            int n = Upgrades != null ? Upgrades.Length : 0;
            w.Put((byte)n);
            for (int i = 0; i < n; i++)
                w.Put(Upgrades[i] ?? "");
            w.Put(MountedLightCharge);
            NightmareExtras.Write(w);
        }

        public static TradeEntry Deserialize(NetReader r)
        {
            var e = new TradeEntry
            {
                Type = r.GetString(),
                IsRecipe = r.GetBool(),
                Count = r.GetInt(),
                Durability = r.GetFloat(),
                Ammo = r.GetInt(),
                Active = r.GetBool()
            };
            int n = r.GetByte();
            e.Upgrades = n > 0 ? new string[n] : null;
            for (int i = 0; i < n; i++)
                e.Upgrades[i] = r.GetString();
            e.MountedLightCharge = r.GetFloat();
            e.NightmareExtras = NightmareItemExtras.Read(r);
            return e;
        }
    }

    public struct TradeCommitMessage
    {
        public string NpcName;
        public float PosX, PosY, PosZ;
        public bool InDream;
        /// <summary>Host→client: the host's stock did not have what was bought; undo it.</summary>
        public bool Denied;
        /// <summary>What the trade did to the trader's standing on the trading client (sold minus bought).</summary>
        public int RepDelta;
        public TradeEntry[] Bought;
        public TradeEntry[] Sold;
        public string RequestId;
        public byte JournalKeys;

        public void Serialize(NetWriter w)
        {
            w.Put(NpcName ?? "");
            w.Put(PosX);
            w.Put(PosY);
            w.Put(PosZ);
            w.Put(InDream);
            w.Put(Denied);
            w.Put(RepDelta);
            PutEntries(w, Bought);
            PutEntries(w, Sold);
            w.Put(RequestId ?? "");
            w.Put(JournalKeys);
        }

        private static void PutEntries(NetWriter w, TradeEntry[] entries)
        {
            int n = entries != null ? entries.Length : 0;
            w.Put((short)n);
            for (int i = 0; i < n; i++)
                entries[i].Serialize(w);
        }

        private static TradeEntry[] GetEntries(NetReader r)
        {
            int n = r.GetShort();
            if (n < 0 || n > 64)
                throw new System.IO.InvalidDataException("TradeCommit entry count " + n);
            var a = new TradeEntry[n];
            for (int i = 0; i < a.Length; i++)
                a[i] = TradeEntry.Deserialize(r);
            return a;
        }

        public static TradeCommitMessage Deserialize(NetReader r) => new TradeCommitMessage
        {
            NpcName = r.GetString(),
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            InDream = r.GetBool(),
            Denied = r.GetBool(),
            RepDelta = r.GetInt(),
            Bought = GetEntries(r),
            Sold = GetEntries(r),
            RequestId = r.GetString(),
            JournalKeys = r.GetByte()
        };
    }

    /// <summary>Host→clients: every oxygen-tank source record (source, drop spot, covered player keys).</summary>
    public struct OxygenTankRecordsMessage
    {
        public const int MaxRecords = 16;
        public const int MaxCovered = 32;

        public byte[] Sources;
        public float[] X, Y, Z;
        public string[][] Covered;

        public void Serialize(NetWriter w)
        {
            int n = Sources != null ? System.Math.Min(Sources.Length, MaxRecords) : 0;
            w.Put((byte)n);
            for (int i = 0; i < n; i++)
            {
                w.Put(Sources[i]);
                w.Put(X[i]);
                w.Put(Y[i]);
                w.Put(Z[i]);
                string[] keys = Covered[i] ?? new string[0];
                int k = System.Math.Min(keys.Length, MaxCovered);
                w.Put((byte)k);
                for (int j = 0; j < k; j++)
                    w.Put(keys[j]);
            }
        }

        public static OxygenTankRecordsMessage Deserialize(NetReader r)
        {
            int n = r.GetByte();
            if (n > MaxRecords)
                throw new System.IO.InvalidDataException("OxygenTankRecords count " + n);
            var m = new OxygenTankRecordsMessage
            {
                Sources = new byte[n], X = new float[n], Y = new float[n], Z = new float[n],
                Covered = new string[n][]
            };
            for (int i = 0; i < n; i++)
            {
                m.Sources[i] = r.GetByte();
                m.X[i] = r.GetFloat();
                m.Y[i] = r.GetFloat();
                m.Z[i] = r.GetFloat();
                int k = r.GetByte();
                if (k > MaxCovered)
                    throw new System.IO.InvalidDataException("OxygenTankRecords covered " + k);
                m.Covered[i] = new string[k];
                for (int j = 0; j < k; j++)
                    m.Covered[i][j] = r.GetString();
            }
            return m;
        }
    }

    /// <summary>Host→joiner: the party's home moves (chapter, old oven, new oven).</summary>
    public struct PartyHomeMovesMessage
    {
        public const int MaxMoves = 16;

        public int[] Chapter;
        public float[] FX, FY, FZ;
        public float[] TX, TY, TZ;

        public void Serialize(NetWriter w)
        {
            int n = Chapter != null ? System.Math.Min(Chapter.Length, MaxMoves) : 0;
            w.Put((byte)n);
            for (int i = 0; i < n; i++)
            {
                w.Put((byte)Chapter[i]);
                w.Put(FX[i]); w.Put(FY[i]); w.Put(FZ[i]);
                w.Put(TX[i]); w.Put(TY[i]); w.Put(TZ[i]);
            }
        }

        public static PartyHomeMovesMessage Deserialize(NetReader r)
        {
            int n = r.GetByte();
            if (n > MaxMoves)
                throw new System.IO.InvalidDataException("PartyHomeMoves count " + n);
            var m = new PartyHomeMovesMessage
            {
                Chapter = new int[n],
                FX = new float[n], FY = new float[n], FZ = new float[n],
                TX = new float[n], TY = new float[n], TZ = new float[n]
            };
            for (int i = 0; i < n; i++)
            {
                m.Chapter[i] = r.GetByte();
                m.FX[i] = r.GetFloat(); m.FY[i] = r.GetFloat(); m.FZ[i] = r.GetFloat();
                m.TX[i] = r.GetFloat(); m.TY[i] = r.GetFloat(); m.TZ[i] = r.GetFloat();
            }
            return m;
        }
    }

    public struct OxygenTankSetMessage
    {
        /// <summary>Which tank source (<c>Sync.OxygenTankParty</c> Source*).</summary>
        public byte Source;
        /// <summary>Host→client: tanks to add. Client→host: 0.</summary>
        public byte Count;
        /// <summary>Client→host: where the talk handed the tank over.</summary>
        public float X, Y, Z;

        public void Serialize(NetWriter w)
        {
            w.Put(Source);
            w.Put(Count);
            w.Put(X);
            w.Put(Y);
            w.Put(Z);
        }

        public static OxygenTankSetMessage Deserialize(NetReader r) => new OxygenTankSetMessage
        {
            Source = r.GetByte(),
            Count = r.GetByte(),
            X = r.GetFloat(),
            Y = r.GetFloat(),
            Z = r.GetFloat()
        };
    }

    public struct QuestHandoffMessage
    {
        public string[] Types;
        public int[] Amounts;

        public void Serialize(NetWriter w)
        {
            int n = Types != null && Amounts != null ? System.Math.Min(Types.Length, Amounts.Length) : 0;
            w.Put(n);
            for (int i = 0; i < n; i++)
            {
                w.Put(Types[i] ?? "");
                w.Put(Amounts[i]);
            }
        }

        public static QuestHandoffMessage Deserialize(NetReader r)
        {
            int n = r.GetInt();
            if (n < 0 || n > 256)
                throw new System.IO.InvalidDataException("QuestHandoff item count " + n);
            var msg = new QuestHandoffMessage { Types = new string[n], Amounts = new int[n] };
            for (int i = 0; i < n; i++)
            {
                msg.Types[i] = r.GetString();
                msg.Amounts[i] = r.GetInt();
            }
            return msg;
        }
    }

    /// <summary>One element of a mirrored dialogue screen: an option line, an item icon, a board text.</summary>
    public struct DialogMirrorElement
    {
        public const byte KindDialogueOption = 0;
        public const byte KindExclamationMark = 1;
        public const byte KindItemIcon = 2;
        public const byte KindShowItemBtn = 3;
        public const byte KindDecisionBtn = 4;
        public const byte KindText = 5;
        public const byte KindDescText = 6;

        public byte Kind;
        /// <summary>The shown text (a board line: the full formatted line its typewriter writes out).</summary>
        public string Text;
        public float X, Y, Z;
        public float R, G, B, A;
        public string Sprite;
        public float WriteSpeed;
        public float Interval;
        /// <summary>A decision's target dialogue.</summary>
        public string Target;
        /// <summary>Its place in the window's menu options (-1: not an option).</summary>
        public short Menu;
        /// <summary>
        /// The language entry <see cref="Text"/> came from (empty: not known), for a listener to
        /// read it in its own language (<c>Sync.DialogTextKeys</c>): key, sheet, what vanilla
        /// put into the entry and with what (a location's name).
        /// </summary>
        public string LangKey;
        public string LangSheet;
        public byte LangMode;
        public string LangArg;

        public void Serialize(NetWriter w)
        {
            w.Put(Kind);
            w.Put(Text ?? "");
            w.Put(X); w.Put(Y); w.Put(Z);
            w.Put(R); w.Put(G); w.Put(B); w.Put(A);
            w.Put(Sprite ?? "");
            w.Put(WriteSpeed);
            w.Put(Interval);
            w.Put(Target ?? "");
            w.Put(Menu);
            w.Put(LangKey ?? "");
            w.Put(LangSheet ?? "");
            w.Put(LangMode);
            w.Put(LangArg ?? "");
        }

        public static DialogMirrorElement Deserialize(NetReader r)
        {
            return new DialogMirrorElement
            {
                Kind = r.GetByte(),
                Text = r.GetString(),
                X = r.GetFloat(), Y = r.GetFloat(), Z = r.GetFloat(),
                R = r.GetFloat(), G = r.GetFloat(), B = r.GetFloat(), A = r.GetFloat(),
                Sprite = r.GetString(),
                WriteSpeed = r.GetFloat(),
                Interval = r.GetFloat(),
                Target = r.GetString(),
                Menu = r.GetShort(),
                LangKey = r.GetString(),
                LangSheet = r.GetString(),
                LangMode = r.GetByte(),
                LangArg = r.GetString()
            };
        }
    }

    /// <summary>
    /// A dialogue another player watches (<c>Sync.DialogMirror</c>). The talking player reports each
    /// screen and action to the host; the host keeps the latest and passes it to the players
    /// listening in. A listener asks to join (Join) and to leave (Leave).
    /// </summary>
    public struct DialogMirrorMessage
    {
        public const byte KindOpen = 1;
        public const byte KindBoard = 2;
        public const byte KindOptions = 3;
        public const byte KindItems = 4;
        public const byte KindTrade = 5;
        public const byte KindTextStart = 6;
        public const byte KindSpeedup = 7;
        public const byte KindSelect = 8;
        public const byte KindPortrait = 9;
        public const byte KindClose = 10;
        public const byte KindBoardDone = 11;
        /// <summary>Host→listeners: the talking player left; <see cref="OwnerId"/> talks now (that player takes the talk over).</summary>
        public const byte KindPromote = 12;
        public const byte KindJoin = 20;
        public const byte KindLeave = 21;
        public const byte KindRefused = 22;

        public const int MaxElements = 64;

        public byte Kind;
        /// <summary>The talking player (the host stamps it).</summary>
        public int OwnerId;
        public string NpcName;
        public bool HasPos;
        public float PosX, PosY, PosZ;
        public bool Dream;
        /// <summary>Board index, selected option, or portrait type (by kind).</summary>
        public int Index;
        /// <summary>Board: its text started writing. Portrait: the white overlay variant.</summary>
        public bool Flag;
        public float OffsetX, OffsetY;
        public string DialogueName;
        public DialogMirrorElement[] Elements;

        public void Serialize(NetWriter w)
        {
            w.Put(Kind);
            w.Put(OwnerId);
            w.Put(NpcName ?? "");
            w.Put(HasPos);
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(Dream);
            w.Put(Index);
            w.Put(Flag);
            w.Put(OffsetX); w.Put(OffsetY);
            w.Put(DialogueName ?? "");
            int n = Elements != null ? System.Math.Min(Elements.Length, MaxElements) : 0;
            w.Put((byte)n);
            for (int i = 0; i < n; i++)
                Elements[i].Serialize(w);
        }

        public static DialogMirrorMessage Deserialize(NetReader r)
        {
            var msg = new DialogMirrorMessage
            {
                Kind = r.GetByte(),
                OwnerId = r.GetInt(),
                NpcName = r.GetString(),
                HasPos = r.GetBool(),
                PosX = r.GetFloat(), PosY = r.GetFloat(), PosZ = r.GetFloat(),
                Dream = r.GetBool(),
                Index = r.GetInt(),
                Flag = r.GetBool(),
                OffsetX = r.GetFloat(), OffsetY = r.GetFloat(),
                DialogueName = r.GetString()
            };
            int n = r.GetByte();
            if (n > MaxElements)
                throw new System.IO.InvalidDataException("DialogMirror element count " + n);
            if (n > 0)
            {
                msg.Elements = new DialogMirrorElement[n];
                for (int i = 0; i < n; i++)
                    msg.Elements[i] = DialogMirrorElement.Deserialize(r);
            }
            return msg;
        }
    }

    public struct DialogHandInGoneMessage
    {
        /// <summary>The NPC the refused hand-in was for (NPC.name).</summary>
        public string NpcName;
        /// <summary>The journal item someone else already handed over.</summary>
        public string ItemType;

        public void Serialize(NetWriter w)
        {
            w.Put(NpcName ?? "");
            w.Put(ItemType ?? "");
        }

        public static DialogHandInGoneMessage Deserialize(NetReader r)
            => new DialogHandInGoneMessage { NpcName = r.GetString(), ItemType = r.GetString() };
    }

    public struct PlayerSpecialMessage
    {
        /// <summary>The Player method to run (whitelisted on receipt).</summary>
        public string Method;

        public void Serialize(NetWriter w) => w.Put(Method ?? "");

        public static PlayerSpecialMessage Deserialize(NetReader r) => new PlayerSpecialMessage { Method = r.GetString() };
    }

    public struct PorterTransportMessage
    {
        /// <summary>The hideout whose containers were emptied.</summary>
        public string Source;
        /// <summary>The hideout the package goes to.</summary>
        public string Dest;
        /// <summary>Number of spent packages the host removed at the delivery pad before placing the new one.</summary>
        public int RemovedSpentCount;

        public void Serialize(NetWriter w)
        {
            w.Put(Source ?? "");
            w.Put(Dest ?? "");
            w.Put(RemovedSpentCount);
        }

        public static PorterTransportMessage Deserialize(NetReader r) => new PorterTransportMessage
        {
            Source = r.GetString(),
            Dest = r.GetString(),
            RemovedSpentCount = r.GetInt()
        };
    }

    public struct BansheeAgitationMessage
    {
        public short HostId;
        public int VictimId;
        public bool Agitated;
        /// <summary>Agitated from a sighting (vanilla fades the banshee overlay in); false from a defensive start.</summary>
        public bool Overlay;

        public void Serialize(NetWriter w) { w.Put(HostId); w.Put(VictimId); w.Put(Agitated); w.Put(Overlay); }

        public static BansheeAgitationMessage Deserialize(NetReader r) => new BansheeAgitationMessage
        {
            HostId = r.GetShort(),
            VictimId = r.GetInt(),
            Agitated = r.GetBool(),
            Overlay = r.GetBool()
        };
    }

    public struct EntityBurningMessage
    {
        public short EntityId;
        public bool IsBurning;
        public float BurnTime, Modifier, Interval;

        public void Serialize(NetWriter w) { w.Put(EntityId); w.Put(IsBurning); w.Put(BurnTime); w.Put(Modifier); w.Put(Interval); }
        public static EntityBurningMessage Deserialize(NetReader r) => new EntityBurningMessage { EntityId = r.GetShort(), IsBurning = r.GetBool(), BurnTime = r.GetFloat(), Modifier = r.GetFloat(), Interval = r.GetFloat() };
    }

    public struct LiquidStopBurningMessage
    {
        public float PosX, PosY, PosZ;
        public void Serialize(NetWriter w) { w.Put(PosX); w.Put(PosY); w.Put(PosZ); }
        public static LiquidStopBurningMessage Deserialize(NetReader r) => new LiquidStopBurningMessage { PosX = r.GetFloat(), PosY = r.GetFloat(), PosZ = r.GetFloat() };
    }

    public struct ExplosionSpawnObjectMessage
    {
        public string PrefabName;
        public float PosX, PosY, PosZ;
        public float RotX, RotY, RotZ;

        public void Serialize(NetWriter w) { w.Put(PrefabName ?? ""); w.Put(PosX); w.Put(PosY); w.Put(PosZ); w.Put(RotX); w.Put(RotY); w.Put(RotZ); }
        public static ExplosionSpawnObjectMessage Deserialize(NetReader r) => new ExplosionSpawnObjectMessage { PrefabName = r.GetString(), PosX = r.GetFloat(), PosY = r.GetFloat(), PosZ = r.GetFloat(), RotX = r.GetFloat(), RotY = r.GetFloat(), RotZ = r.GetFloat() };
    }

    public struct NightmareFloorFireMessage
    {
        public uint Id;
        public int ActorId;
        public float X, Y, Z, Scale, Remaining, Fade;

        public void Serialize(NetWriter w)
        {
            w.Put(Id);
            w.Put(ActorId);
            w.Put(X);
            w.Put(Y);
            w.Put(Z);
            w.Put(Scale);
            w.Put(Remaining);
            w.Put(Fade);
        }

        public static NightmareFloorFireMessage Deserialize(NetReader r) => new NightmareFloorFireMessage
        {
            Id = r.GetUInt(),
            ActorId = r.GetInt(),
            X = r.GetFloat(),
            Y = r.GetFloat(),
            Z = r.GetFloat(),
            Scale = r.GetFloat(),
            Remaining = r.GetFloat(),
            Fade = r.GetFloat()
        };
    }

    public struct WorkbenchLevelMessage
    {
        public int Level;
        public void Serialize(NetWriter w) => w.Put(Level);
        public static WorkbenchLevelMessage Deserialize(NetReader r) => new WorkbenchLevelMessage { Level = r.GetInt() };
    }

    public enum JournalItemKind : byte { Note = 0, Key = 1, QuestItem = 2, JournalEntry = 3, Remove = 4, Location = 5 }

    public struct JournalItemMessage
    {
        public JournalItemKind Kind;
        public string Type;
        /// <summary>The sender's page belongs to a dream (vanilla <c>inDream</c>): it goes when that dream ends.</summary>
        public bool InDream;
        /// <summary>A <see cref="JournalItemKind.Location"/>: the sender's discovery showed vanilla's "discovered" popup, so the others show it too. Protocol 76.</summary>
        public bool Popup;
        public void Serialize(NetWriter w) { w.Put((byte)Kind); w.Put(Type ?? ""); w.Put(InDream); w.Put(Popup); }
        public static JournalItemMessage Deserialize(NetReader r) => new JournalItemMessage { Kind = (JournalItemKind)r.GetByte(), Type = r.GetString(), InDream = r.GetBool(), Popup = r.GetBool() };
    }

    public struct SaveSyncMessage
    {
        /// <summary>The Save that raised this fan-out showed the corner "Saving" indicator (vanilla's showSavingIndicator): peers show it too, or not.</summary>
        public bool ShowIndicator;
        public void Serialize(NetWriter w) { w.Put(ShowIndicator); }
        public static SaveSyncMessage Deserialize(NetReader r) => new SaveSyncMessage { ShowIndicator = r.GetBool() };
    }

    public struct TimeSyncMessage
    {
        public int CurrentTime, Day;
        public bool IsAfterNight;
        /// <summary>The village's friendly villagers are away for the night (NightVillage).</summary>
        public bool VillagersAway;
        /// <summary>
        /// The overworld clock. Equals <see cref="CurrentTime"/> except while the host is in a dream,
        /// where CurrentTime is the dream's own time and this is the time the dream will wake to
        /// (vanilla <c>Dreams.timeCopy</c>). A peer outside the dream (dead, or its pad failed to
        /// load) shows this one.
        /// </summary>
        public int OverworldTime;
        /// <summary>Players still in the prologue while day 1 waits for them (0 = the clock runs). Protocol 33.</summary>
        public byte PrologueHold;
        public int ProfileDay;
        public float StepInterval;
        public bool Baseline;
        /// <summary>Someone left the hideout during the morning hold: the clock runs and the freeze visual clears for everyone.</summary>
        public bool MorningClockReleased;

        public void Serialize(NetWriter w)
        {
            w.Put(CurrentTime); w.Put(Day); w.Put(IsAfterNight); w.Put(VillagersAway);
            w.Put(OverworldTime); w.Put(PrologueHold); w.Put(ProfileDay); w.Put(StepInterval); w.Put(Baseline);
            w.Put(MorningClockReleased);
        }

        public static TimeSyncMessage Deserialize(NetReader r) => new TimeSyncMessage
        {
            CurrentTime = r.GetInt(), Day = r.GetInt(), IsAfterNight = r.GetBool(), VillagersAway = r.GetBool(),
            OverworldTime = r.GetInt(), PrologueHold = r.GetByte(), ProfileDay = r.GetInt(),
            StepInterval = r.GetFloat(), Baseline = r.GetBool(), MorningClockReleased = r.GetBool()
        };
    }

    /// <summary>Client→host: post-sleep clock for host-authority forward adopt.</summary>
    public struct SleepEndRequestMessage
    {
        public int CurrentTime, Day;
        public bool IsAfterNight;

        public void Serialize(NetWriter w)
        {
            w.Put(CurrentTime);
            w.Put(Day);
            w.Put(IsAfterNight);
        }

        public static SleepEndRequestMessage Deserialize(NetReader r) => new SleepEndRequestMessage
        {
            CurrentTime = r.GetInt(),
            Day = r.GetInt(),
            IsAfterNight = r.GetBool()
        };
    }

    /// <summary>Client→host: leave-hideout / clear morning freeze (host endAfterNight).</summary>
    public struct AfterNightEndRequestMessage
    {
        public void Serialize(NetWriter w) { }
        public static AfterNightEndRequestMessage Deserialize(NetReader r) => new AfterNightEndRequestMessage();
    }

    /// <summary>
    /// Host→all: peer LAN endpoints for host-crash migration.
    /// Port is the session listen port (not ephemeral outbound). Address is IPv4 as seen by host.
    /// </summary>
    public struct PeerRosterMessage
    {
        public int HostPlayerId;
        public int SessionPort;
        public PeerRosterEntry[] Entries;
        /// <summary>
        /// The host's next creature id. A promoted host continues from it, so it never mints an
        /// id the survivors still hold for another body. Protocol 68.
        /// </summary>
        public short NextCreatureId;

        public void Serialize(NetWriter w)
        {
            w.Put(HostPlayerId);
            w.Put(SessionPort);
            int n = Entries != null ? Entries.Length : 0;
            if (n > 32) n = 32;
            w.Put((byte)n);
            for (int i = 0; i < n; i++)
                Entries[i].Serialize(w);
            w.Put(NextCreatureId);
        }

        public static PeerRosterMessage Deserialize(NetReader r)
        {
            var msg = new PeerRosterMessage
            {
                HostPlayerId = r.GetInt(),
                SessionPort = r.GetInt()
            };
            int n = r.GetByte();
            if (n > 32)
                throw new System.IO.InvalidDataException("PeerRoster entry count " + n);
            msg.Entries = new PeerRosterEntry[n];
            for (int i = 0; i < n; i++)
                msg.Entries[i] = PeerRosterEntry.Deserialize(r);
            msg.NextCreatureId = r.GetShort();
            return msg;
        }
    }

    public struct PeerRosterEntry
    {
        public int PlayerId;
        public string Address;
        /// <summary>Session listen port for promote/reconnect (same for all peers).</summary>
        public int Port;
        /// <summary>The name this player goes by (empty until the host has heard it). Protocol 48.</summary>
        public string Name;

        public void Serialize(NetWriter w)
        {
            w.Put(PlayerId);
            w.Put(Address ?? "");
            w.Put(Port);
            w.Put(Name ?? "");
        }

        public static PeerRosterEntry Deserialize(NetReader r) => new PeerRosterEntry
        {
            PlayerId = r.GetInt(),
            Address = r.GetString(),
            Port = r.GetInt(),
            Name = r.GetString()
        };
    }

    /// <summary>Host→all: graceful leave; elect takes host grant.</summary>
    public struct HostHandoffMessage
    {
        public int ElectPlayerId;
        public int SessionPort;

        public void Serialize(NetWriter w)
        {
            w.Put(ElectPlayerId);
            w.Put(SessionPort);
        }

        public static HostHandoffMessage Deserialize(NetReader r) => new HostHandoffMessage
        {
            ElectPlayerId = r.GetInt(),
            SessionPort = r.GetInt()
        };
    }

    /// <summary>
    /// Workbench open lock: client request or host grant/deny/release fan-out.
    /// IsRequest=true only on client→host acquire attempts. Key = pos-stable workbench id.
    /// </summary>
    public struct WorkbenchLockMessage
    {
        public string WorkbenchKey;
        public int OwnerPlayerId;
        public bool Granted;
        public bool Release;
        public bool IsRequest;

        public void Serialize(NetWriter w)
        {
            w.Put(WorkbenchKey ?? "");
            w.Put(OwnerPlayerId);
            w.Put(Granted);
            w.Put(Release);
            w.Put(IsRequest);
        }

        public static WorkbenchLockMessage Deserialize(NetReader r) => new WorkbenchLockMessage
        {
            WorkbenchKey = r.GetString(),
            OwnerPlayerId = r.GetInt(),
            Granted = r.GetBool(),
            Release = r.GetBool(),
            IsRequest = r.GetBool()
        };
    }

    public struct ClientStateBackupMessage
    {
        public string JsonData;
        /// <summary>
        /// The character as a night death left it (kit in the bag at the body, a life spent). No
        /// world save holds that death, so the host keeps it in memory for this night only and
        /// hands it back when the same player rejoins before morning.
        /// </summary>
        public bool NightDeath;
        // Long-string framing: a full inventory/skills/journal backup can pass the 65535-byte limit of
        // Put(string), which wrapped the length and corrupted the packet.
        public void Serialize(NetWriter w) { w.PutLongString(JsonData); w.Put(NightDeath); }
        public static ClientStateBackupMessage Deserialize(NetReader r) => new ClientStateBackupMessage { JsonData = r.GetLongString(), NightDeath = r.GetBool() };
    }

    /// <summary>Why the host sends a <see cref="PartyCharacterMessage"/>.</summary>
    public enum PartyCharacterKind : byte
    {
        /// <summary>Taken at the world save that just ran (relayed client snapshot or the host's own).</summary>
        SaveRound = 0,
        /// <summary>To a joiner, after its load: the characters stored with the world it downloaded.</summary>
        Roster = 1,
        /// <summary>To a joiner, before the download: its own character as this world stores it.</summary>
        Own = 2,
    }

    public struct PartyCharacterMessage
    {
        public PartyCharacterKind Kind;
        /// <summary>A <c>ClientStateBackupData</c> JSON, identity fields stamped by the host.</summary>
        public string JsonData;
        public void Serialize(NetWriter w) { w.Put((byte)Kind); w.PutLongString(JsonData); }
        public static PartyCharacterMessage Deserialize(NetReader r)
        {
            byte k = r.GetByte();
            if (k > (byte)PartyCharacterKind.Own)
                throw new System.IO.InvalidDataException("PartyCharacter kind " + k);
            return new PartyCharacterMessage { Kind = (PartyCharacterKind)k, JsonData = r.GetLongString() };
        }
    }

    public struct ReputationSyncMessage
    {
        public string NpcName;
        public int Reputation;
        /// <summary>Host Flags.NPCState.attackedID (valid when HasAttackedId).</summary>
        public bool HasAttackedId;
        public int AttackedId;
        /// <summary>Host Flags.NPCState.dead + deadID (valid when HasDead; otherwise death fields are left alone).</summary>
        public bool HasDead;
        public bool Dead;
        public int DeadId;
        /// <summary>NPC.portraitType after GameEvent CharacterModify (valid when HasPortrait).</summary>
        public bool HasPortrait;
        public int PortraitType;
        /// <summary>Vanilla activeModifier: also write characterDialogue.portraitType.</summary>
        public bool ApplyDialoguePortrait;
        public float PosX, PosY, PosZ;
        /// <summary>
        /// Character.animationLibraryOverride after GameEvent CharacterModify.
        /// Valid when HasAnimLibrary. String is the Resources path vanilla's setter loads.
        /// </summary>
        public bool HasAnimLibrary;
        public string AnimLibraryName;

        public void Serialize(NetWriter w)
        {
            w.Put(NpcName ?? "");
            w.Put(Reputation);
            w.Put(HasAttackedId);
            if (HasAttackedId)
                w.Put(AttackedId);
            w.Put(HasDead);
            if (HasDead)
            {
                w.Put(Dead);
                w.Put(DeadId);
            }
            w.Put(HasPortrait);
            if (HasPortrait)
            {
                w.Put(PortraitType);
                w.Put(ApplyDialoguePortrait);
                w.Put(PosX);
                w.Put(PosY);
                w.Put(PosZ);
            }
            w.Put(HasAnimLibrary);
            if (HasAnimLibrary)
            {
                w.Put(AnimLibraryName ?? "");
                w.Put(PosX);
                w.Put(PosY);
                w.Put(PosZ);
            }
        }

        public static ReputationSyncMessage Deserialize(NetReader r)
        {
            var msg = new ReputationSyncMessage
            {
                NpcName = r.GetString(),
                Reputation = r.GetInt()
            };
            msg.HasAttackedId = r.GetBool();
            if (msg.HasAttackedId)
                msg.AttackedId = r.GetInt();
            msg.HasDead = r.GetBool();
            if (msg.HasDead)
            {
                msg.Dead = r.GetBool();
                msg.DeadId = r.GetInt();
            }
            msg.HasPortrait = r.GetBool();
            if (msg.HasPortrait)
            {
                msg.PortraitType = r.GetInt();
                msg.ApplyDialoguePortrait = r.GetBool();
                msg.PosX = r.GetFloat();
                msg.PosY = r.GetFloat();
                msg.PosZ = r.GetFloat();
            }
            msg.HasAnimLibrary = r.GetBool();
            if (msg.HasAnimLibrary)
            {
                msg.AnimLibraryName = r.GetString();
                msg.PosX = r.GetFloat();
                msg.PosY = r.GetFloat();
                msg.PosZ = r.GetFloat();
            }
            return msg;
        }
    }

    public struct ScenarioSyncMessage
    {
        public string ScenarioName;
        public void Serialize(NetWriter w) { w.Put(ScenarioName ?? string.Empty); }
        public static ScenarioSyncMessage Deserialize(NetReader r) => new ScenarioSyncMessage { ScenarioName = r.GetString() };
    }

    public struct ScenarioEventFiredMessage
    {
        public int NightId, EventIndex;
        /// <summary>
        /// Location event: '|'-joined names of the locations the host played it in (each living
        /// player's own world location). A client replays it only when it stands in one of them.
        /// </summary>
        public string Anchors;
        /// <summary>
        /// The night's scenario by name: nightId is not unique (Night_h1_1 and Night_h1_2 both carry
        /// 0), and the first scenario with the id was taken, another night's event list.
        /// </summary>
        public string ScenarioName;
        /// <summary>
        /// '|'-joined, one per anchor: the player id the scene played for there (its actor). A client
        /// replays its location's scene for that player, as the host did: "closest to the player"
        /// and spawns at "the player" go by that player's body, so the scene's pieces land where
        /// the host's did.
        /// </summary>
        public string AnchorActors;
        public void Serialize(NetWriter w) { w.Put(NightId); w.Put(EventIndex); w.Put(Anchors ?? string.Empty); w.Put(ScenarioName ?? string.Empty); w.Put(AnchorActors ?? string.Empty); }
        public static ScenarioEventFiredMessage Deserialize(NetReader r) => new ScenarioEventFiredMessage { NightId = r.GetInt(), EventIndex = r.GetInt(), Anchors = r.GetString(), ScenarioName = r.GetString(), AnchorActors = r.GetString() };
    }

    /// <summary>
    /// Host→late-joiner: night scenario latch without replaying fire.
    /// Per decompile <c>CustomEvent</c> / <c>RandomEvent</c>: set
    /// <c>started</c>, <c>startedToday</c>, <c>disabled</c>, and
    /// <c>NightScenario.currentEvent</c> only — never call
    /// <c>CustomEvent.fire</c> / <c>RandomEvent.fire</c>.
    /// </summary>
    public struct ScenarioStateBulkMessage
    {
        public string ScenarioName;
        /// <summary>Index into <c>customEventAndInts</c>, or -1 when none.</summary>
        public int CurrentEventIndex;
        public int CurrentEventTimeDay;
        public int CurrentEventTimeTime;
        public int FiredCount;
        public int[] EventIndices;
        public bool[] Started;
        public bool[] StartedToday;
        public bool[] Disabled;

        public const int MaxEvents = 256;

        public void Serialize(NetWriter w)
        {
            w.Put(ScenarioName ?? string.Empty);
            w.Put(CurrentEventIndex);
            w.Put(CurrentEventTimeDay);
            w.Put(CurrentEventTimeTime);
            w.Put(FiredCount);
            for (int i = 0; i < FiredCount; i++)
            {
                w.Put(EventIndices != null && i < EventIndices.Length ? EventIndices[i] : -1);
                w.Put(Started != null && i < Started.Length && Started[i]);
                w.Put(StartedToday != null && i < StartedToday.Length && StartedToday[i]);
                w.Put(Disabled != null && i < Disabled.Length && Disabled[i]);
            }
        }

        public static ScenarioStateBulkMessage Deserialize(NetReader r)
        {
            var msg = new ScenarioStateBulkMessage
            {
                ScenarioName = r.GetString(),
                CurrentEventIndex = r.GetInt(),
                CurrentEventTimeDay = r.GetInt(),
                CurrentEventTimeTime = r.GetInt(),
                FiredCount = r.GetInt()
            };
            if (msg.FiredCount < 0 || msg.FiredCount > MaxEvents)
                msg.FiredCount = 0;
            msg.EventIndices = new int[msg.FiredCount];
            msg.Started = new bool[msg.FiredCount];
            msg.StartedToday = new bool[msg.FiredCount];
            msg.Disabled = new bool[msg.FiredCount];
            for (int i = 0; i < msg.FiredCount; i++)
            {
                msg.EventIndices[i] = r.GetInt();
                msg.Started[i] = r.GetBool();
                msg.StartedToday[i] = r.GetBool();
                msg.Disabled[i] = r.GetBool();
            }
            return msg;
        }
    }

    /// <summary>What a party map pin request or event does. <c>Sync.MapPinBoard</c>.</summary>
    public enum MapPinOp : byte
    {
        /// <summary>Request: place a pin. Event: a pin was placed or changed (full pin).</summary>
        Put = 1,
        Remove = 2,
        SetKind = 3,
        SetLabel = 4,
        /// <summary>A short-lived ping on the map (not kept on the board).</summary>
        Ping = 5,
    }

    /// <summary>One party map pin as the host numbered it.</summary>
    public struct MapPinWire
    {
        public int Id;
        public byte Kind;
        /// <summary>Palette slot the host gave the owner (one per owner on the board).</summary>
        public byte Color;
        public int Chapter;
        public float X, Z;
        /// <summary>In-game day the pin was placed.</summary>
        public int Day;
        public int OwnerId;
        /// <summary>Hash of the owner's install key: same owner across sessions and new player ids.</summary>
        public string OwnerTag;
        public string OwnerName;
        public string Label;

        public void Serialize(NetWriter w)
        {
            w.Put(Id); w.Put(Kind); w.Put(Color); w.Put(Chapter);
            w.Put(X); w.Put(Z); w.Put(Day); w.Put(OwnerId);
            w.Put(OwnerTag ?? ""); w.Put(OwnerName ?? ""); w.Put(Label ?? "");
        }

        public static MapPinWire Deserialize(NetReader r) => new MapPinWire
        {
            Id = r.GetInt(), Kind = r.GetByte(), Color = r.GetByte(), Chapter = r.GetInt(),
            X = r.GetFloat(), Z = r.GetFloat(), Day = r.GetInt(), OwnerId = r.GetInt(),
            OwnerTag = r.GetString(), OwnerName = r.GetString(), Label = r.GetString()
        };
    }

    /// <summary>
    /// Client→host: a player wants to change the party map board. The host numbers, checks and
    /// applies it, then sends the result to everyone as <see cref="MapPinEventMessage"/>.
    /// </summary>
    public struct MapPinRequestMessage
    {
        public byte Op;
        public int PinId;
        public byte Kind;
        public int Chapter;
        public float X, Z;
        public string Label;
        public string OwnerName;

        public void Serialize(NetWriter w)
        {
            w.Put(Op); w.Put(PinId); w.Put(Kind); w.Put(Chapter);
            w.Put(X); w.Put(Z); w.Put(Label ?? ""); w.Put(OwnerName ?? "");
        }

        public static MapPinRequestMessage Deserialize(NetReader r) => new MapPinRequestMessage
        {
            Op = r.GetByte(), PinId = r.GetInt(), Kind = r.GetByte(), Chapter = r.GetInt(),
            X = r.GetFloat(), Z = r.GetFloat(), Label = r.GetString(), OwnerName = r.GetString()
        };
    }

    /// <summary>Host→all: a change to the party map board (Put / Remove / Ping), the full pin attached.</summary>
    public struct MapPinEventMessage
    {
        public byte Op;
        public MapPinWire Pin;

        public void Serialize(NetWriter w)
        {
            w.Put(Op);
            Pin.Serialize(w);
        }

        public static MapPinEventMessage Deserialize(NetReader r) => new MapPinEventMessage
        {
            Op = r.GetByte(),
            Pin = MapPinWire.Deserialize(r)
        };
    }

    /// <summary>
    /// Which map piece, among the many sharing its name (a road piece is named after its sprite).
    /// <see cref="Anchor"/> empty: <see cref="X"/>/<see cref="Z"/> are a world position. Otherwise
    /// they are the offset from that spawned outside location (OutsideLocations.spawnedLocations),
    /// whose pad slot is reused for other locations. Protocol 76.
    /// </summary>
    public struct MapPieceWire
    {
        public string Name;
        public string Anchor;
        public float X, Z;

        public void Serialize(NetWriter w) { w.Put(Name ?? ""); w.Put(Anchor ?? ""); w.Put(X); w.Put(Z); }
        public static MapPieceWire Deserialize(NetReader r) => new MapPieceWire { Name = r.GetString(), Anchor = r.GetString(), X = r.GetFloat(), Z = r.GetFloat() };
    }

    public struct MapElementDiscoveredMessage
    {
        public MapPieceWire Piece;

        public void Serialize(NetWriter w) => Piece.Serialize(w);
        public static MapElementDiscoveredMessage Deserialize(NetReader r) => new MapElementDiscoveredMessage { Piece = MapPieceWire.Deserialize(r) };
    }

    public struct JournalBulkSyncMessage
    {
        public string[] NoteTypes, KeyTypes, QuestItemTypes, JournalEntryTypes;
        /// <summary>Journal locationsDict keys.</summary>
        public string[] LocationTypes;

        public void Serialize(NetWriter w)
        {
            WriteArray(w, NoteTypes); WriteArray(w, KeyTypes);
            WriteArray(w, QuestItemTypes); WriteArray(w, JournalEntryTypes);
            WriteArray(w, LocationTypes);
        }

        public static JournalBulkSyncMessage Deserialize(NetReader r)
        {
            var msg = new JournalBulkSyncMessage
            {
                NoteTypes = ReadArray(r),
                KeyTypes = ReadArray(r),
                QuestItemTypes = ReadArray(r),
                JournalEntryTypes = ReadArray(r),
                LocationTypes = ReadArray(r)
            };
            return msg;
        }

        static void WriteArray(NetWriter w, string[] arr)
        {
            int count = arr?.Length ?? 0; w.Put(count);
            for (int i = 0; i < count; i++) w.Put(arr?[i] ?? "");
        }
        static string[] ReadArray(NetReader r)
        {
            int count = r.GetInt();
            if (count < 0 || count > 4096) count = 0;
            var arr = new string[count];
            for (int i = 0; i < count; i++) arr[i] = r.GetString();
            return arr;
        }
    }

    public struct ShadowEventMessage
    {
        /// <summary>The wave ended on the host (vanilla Player.endShadows); else it started.</summary>
        public bool End;
        /// <summary>Whose curse the starting wave is (vanilla spawnedShadows blocks only that player's natural lights).</summary>
        public short OwnerId;
        /// <summary>Optional Dark Day wave size. Zero keeps the original eight-shadow night wave.</summary>
        public byte DarkDayCount;

        public void Serialize(NetWriter w)
        {
            w.Put(End);
            w.Put(OwnerId);
            if (DarkDayCount > 0)
                w.Put(DarkDayCount);
        }

        public static ShadowEventMessage Deserialize(NetReader r)
        {
            var message = new ShadowEventMessage { End = r.GetBool(), OwnerId = r.GetShort() };
            if (r.AvailableBytes > 0)
                message.DarkDayCount = r.GetByte();
            return message;
        }
    }

    /// <summary>Client→host: request a NightShadows perk wave around the requester's proxy.</summary>
    public struct NightShadowSpawnRequestMessage
    {
        public void Serialize(NetWriter w) { }
        public static NightShadowSpawnRequestMessage Deserialize(NetReader r) => new NightShadowSpawnRequestMessage();
    }

    public struct ShadowSpawnMessage
    {
        public short ShadowId;
        public byte ShadowType;
        public float PosX, PosY, PosZ, RotY, DistanceToPlayer;
        public byte Flags;

        public void Serialize(NetWriter w) { w.Put(ShadowId); w.Put(ShadowType); w.Put(PosX); w.Put(PosY); w.Put(PosZ); w.Put(RotY); w.Put(DistanceToPlayer); w.Put(Flags); }
        public static ShadowSpawnMessage Deserialize(NetReader r) => new ShadowSpawnMessage { ShadowId = r.GetShort(), ShadowType = r.GetByte(), PosX = r.GetFloat(), PosY = r.GetFloat(), PosZ = r.GetFloat(), RotY = r.GetFloat(), DistanceToPlayer = r.GetFloat(), Flags = r.GetByte() };
    }

    public struct ShadowStateUpdateMessage
    {
        public short ShadowId;
        public float PosX, PosY, PosZ, RotY, DistanceToPlayer;
        public byte Flags;

        public void Serialize(NetWriter w) { w.Put(ShadowId); w.Put(PosX); w.Put(PosY); w.Put(PosZ); w.Put(RotY); w.Put(DistanceToPlayer); w.Put(Flags); }
        public static ShadowStateUpdateMessage Deserialize(NetReader r) => new ShadowStateUpdateMessage { ShadowId = r.GetShort(), PosX = r.GetFloat(), PosY = r.GetFloat(), PosZ = r.GetFloat(), RotY = r.GetFloat(), DistanceToPlayer = r.GetFloat(), Flags = r.GetByte() };
    }

    public struct FlagBulkSyncMessage
    {
        public int FlagCount;
        public string[] FlagNames;
        public bool[] FlagIsTrue;
        public int[] FlagAmounts;

        public void Serialize(NetWriter w)
        {
            w.Put(FlagCount);
            for (int i = 0; i < FlagCount; i++)
            {
                w.Put(FlagNames?[i] ?? "");
                w.Put(FlagIsTrue != null && i < FlagIsTrue.Length && FlagIsTrue[i]);
                w.Put(FlagAmounts != null && i < FlagAmounts.Length ? FlagAmounts[i] : 0);
            }
        }

        public static FlagBulkSyncMessage Deserialize(NetReader r)
        {
            var msg = new FlagBulkSyncMessage { FlagCount = r.GetInt() };
            if (msg.FlagCount < 0 || msg.FlagCount > 4096) msg.FlagCount = 0;
            msg.FlagNames = new string[msg.FlagCount];
            msg.FlagIsTrue = new bool[msg.FlagCount];
            msg.FlagAmounts = new int[msg.FlagCount];
            for (int i = 0; i < msg.FlagCount; i++)
            {
                msg.FlagNames[i] = r.GetString();
                msg.FlagIsTrue[i] = r.GetBool();
                msg.FlagAmounts[i] = r.GetInt();
            }
            return msg;
        }
    }

    public struct ReputationBulkSyncMessage
    {
        public int NpcCount;
        public string[] NpcNames;
        public int[] Reputations;
        public bool[] Dead;
        /// <summary>Host Flags.NPCState.wantsToTalk.</summary>
        public bool[] WantsToTalk;
        /// <summary>Host Flags.NPCState.attackedID.</summary>
        public int[] AttackedIds;
        /// <summary>Host Flags.NPCState.deadID.</summary>
        public int[] DeadIds;
        /// <summary>Sparse NPC.portraitType after GameEvent CharacterModify (per-slot HasPortrait + payload).</summary>
        public bool[] HasPortrait;
        public int[] PortraitTypes;
        public bool[] ApplyDialoguePortrait;
        public float[] PortraitPosX, PortraitPosY, PortraitPosZ;
        /// <summary>Sparse Character.animationLibraryOverride (per-slot HasAnimLibrary + payload).</summary>
        public bool[] HasAnimLibrary;
        public string[] AnimLibraryNames;
        public float[] AnimPosX, AnimPosY, AnimPosZ;

        public void Serialize(NetWriter w)
        {
            w.Put(NpcCount);
            for (int i = 0; i < NpcCount; i++)
            {
                w.Put(NpcNames?[i] ?? "");
                w.Put(Reputations != null && i < Reputations.Length ? Reputations[i] : 0);
                w.Put(Dead != null && i < Dead.Length && Dead[i]);
                w.Put(WantsToTalk == null || i >= WantsToTalk.Length || WantsToTalk[i]);
                w.Put(AttackedIds != null && i < AttackedIds.Length ? AttackedIds[i] : 0);
                w.Put(DeadIds != null && i < DeadIds.Length ? DeadIds[i] : 0);

                bool portrait = HasPortrait != null && i < HasPortrait.Length && HasPortrait[i];
                w.Put(portrait);
                if (portrait)
                {
                    w.Put(PortraitTypes != null && i < PortraitTypes.Length ? PortraitTypes[i] : 0);
                    w.Put(ApplyDialoguePortrait != null && i < ApplyDialoguePortrait.Length
                        && ApplyDialoguePortrait[i]);
                    w.Put(PortraitPosX != null && i < PortraitPosX.Length ? PortraitPosX[i] : 0f);
                    w.Put(PortraitPosY != null && i < PortraitPosY.Length ? PortraitPosY[i] : 0f);
                    w.Put(PortraitPosZ != null && i < PortraitPosZ.Length ? PortraitPosZ[i] : 0f);
                }

                bool anim = HasAnimLibrary != null && i < HasAnimLibrary.Length && HasAnimLibrary[i];
                w.Put(anim);
                if (anim)
                {
                    w.Put(AnimLibraryNames != null && i < AnimLibraryNames.Length
                        ? (AnimLibraryNames[i] ?? "") : "");
                    w.Put(AnimPosX != null && i < AnimPosX.Length ? AnimPosX[i] : 0f);
                    w.Put(AnimPosY != null && i < AnimPosY.Length ? AnimPosY[i] : 0f);
                    w.Put(AnimPosZ != null && i < AnimPosZ.Length ? AnimPosZ[i] : 0f);
                }
            }
        }

        public static ReputationBulkSyncMessage Deserialize(NetReader r)
        {
            var msg = new ReputationBulkSyncMessage { NpcCount = r.GetInt() };
            if (msg.NpcCount < 0 || msg.NpcCount > 4096)
                throw new System.IO.InvalidDataException("ReputationBulkSync NPC count " + msg.NpcCount);
            int n = msg.NpcCount;
            msg.NpcNames = new string[n];
            msg.Reputations = new int[n];
            msg.Dead = new bool[n];
            msg.WantsToTalk = new bool[n];
            msg.AttackedIds = new int[n];
            msg.DeadIds = new int[n];
            msg.HasPortrait = new bool[n];
            msg.PortraitTypes = new int[n];
            msg.ApplyDialoguePortrait = new bool[n];
            msg.PortraitPosX = new float[n];
            msg.PortraitPosY = new float[n];
            msg.PortraitPosZ = new float[n];
            msg.HasAnimLibrary = new bool[n];
            msg.AnimLibraryNames = new string[n];
            msg.AnimPosX = new float[n];
            msg.AnimPosY = new float[n];
            msg.AnimPosZ = new float[n];
            for (int i = 0; i < n; i++)
            {
                msg.NpcNames[i] = r.GetString();
                msg.Reputations[i] = r.GetInt();
                msg.Dead[i] = r.GetBool();
                msg.WantsToTalk[i] = r.GetBool();
                msg.AttackedIds[i] = r.GetInt();
                msg.DeadIds[i] = r.GetInt();
                msg.HasPortrait[i] = r.GetBool();
                if (msg.HasPortrait[i])
                {
                    msg.PortraitTypes[i] = r.GetInt();
                    msg.ApplyDialoguePortrait[i] = r.GetBool();
                    msg.PortraitPosX[i] = r.GetFloat();
                    msg.PortraitPosY[i] = r.GetFloat();
                    msg.PortraitPosZ[i] = r.GetFloat();
                }
                msg.HasAnimLibrary[i] = r.GetBool();
                if (msg.HasAnimLibrary[i])
                {
                    msg.AnimLibraryNames[i] = r.GetString();
                    msg.AnimPosX[i] = r.GetFloat();
                    msg.AnimPosY[i] = r.GetFloat();
                    msg.AnimPosZ[i] = r.GetFloat();
                }
            }
            return msg;
        }
    }

    public struct HideoutStateSyncMessage
    {
        public int OvenCount;
        public float[] PosX, PosY, PosZ;
        public bool[] IsOn;

        public void Serialize(NetWriter w)
        {
            w.Put(OvenCount);
            for (int i = 0; i < OvenCount; i++)
            {
                w.Put(PosX != null && i < PosX.Length ? PosX[i] : 0f);
                w.Put(PosY != null && i < PosY.Length ? PosY[i] : 0f);
                w.Put(PosZ != null && i < PosZ.Length ? PosZ[i] : 0f);
                w.Put(IsOn != null && i < IsOn.Length && IsOn[i]);
            }
        }

        public static HideoutStateSyncMessage Deserialize(NetReader r)
        {
            var msg = new HideoutStateSyncMessage { OvenCount = r.GetInt() };
            if (msg.OvenCount < 0 || msg.OvenCount > 4096) msg.OvenCount = 0;
            msg.PosX = new float[msg.OvenCount];
            msg.PosY = new float[msg.OvenCount];
            msg.PosZ = new float[msg.OvenCount];
            msg.IsOn = new bool[msg.OvenCount];
            for (int i = 0; i < msg.OvenCount; i++)
            {
                msg.PosX[i] = r.GetFloat();
                msg.PosY[i] = r.GetFloat();
                msg.PosZ[i] = r.GetFloat();
                msg.IsOn[i] = r.GetBool();
            }
            return msg;
        }
    }

    public struct MapStateSyncMessage
    {
        /// <summary>The whole party map board (replaces the joiner's).</summary>
        public int PinCount, DiscoveryCount;
        public MapPinWire[] Pins;
        /// <summary>Every piece the host's map shows, with where it stands (names repeat). Protocol 76.</summary>
        public MapPieceWire[] Discoveries;

        public void Serialize(NetWriter w)
        {
            w.Put(PinCount);
            for (int i = 0; i < PinCount; i++)
                (Pins != null && i < Pins.Length ? Pins[i] : default(MapPinWire)).Serialize(w);
            w.Put(DiscoveryCount);
            for (int i = 0; i < DiscoveryCount; i++)
                (Discoveries != null && i < Discoveries.Length ? Discoveries[i] : default(MapPieceWire)).Serialize(w);
        }

        public static MapStateSyncMessage Deserialize(NetReader r)
        {
            var msg = new MapStateSyncMessage { PinCount = r.GetInt() };
            if (msg.PinCount < 0 || msg.PinCount > 4096) msg.PinCount = 0;
            msg.Pins = new MapPinWire[msg.PinCount];
            for (int i = 0; i < msg.PinCount; i++)
                msg.Pins[i] = MapPinWire.Deserialize(r);
            msg.DiscoveryCount = r.GetInt();
            if (msg.DiscoveryCount < 0 || msg.DiscoveryCount > 4096) msg.DiscoveryCount = 0;
            msg.Discoveries = new MapPieceWire[msg.DiscoveryCount];
            for (int i = 0; i < msg.DiscoveryCount; i++)
                msg.Discoveries[i] = MapPieceWire.Deserialize(r);
            return msg;
        }
    }

    public struct PlayerSkillsSyncMessage
    {
        public int Experience;
        public int CurrentLevel;
        public int SkillCount;
        public string[] SkillTypes;
        public bool[] SkillChosen;

        public void Serialize(NetWriter w)
        {
            w.Put(Experience); w.Put(CurrentLevel);
            w.Put(SkillCount);
            for (int i = 0; i < SkillCount; i++)
            {
                w.Put(SkillTypes?[i] ?? "");
                w.Put(SkillChosen != null && i < SkillChosen.Length && SkillChosen[i]);
            }
        }

        public static PlayerSkillsSyncMessage Deserialize(NetReader r)
        {
            var msg = new PlayerSkillsSyncMessage
            {
                Experience = r.GetInt(),
                CurrentLevel = r.GetInt(),
                SkillCount = r.GetInt()
            };
            if (msg.SkillCount < 0 || msg.SkillCount > 4096) msg.SkillCount = 0;
            msg.SkillTypes = new string[msg.SkillCount];
            msg.SkillChosen = new bool[msg.SkillCount];
            for (int i = 0; i < msg.SkillCount; i++)
            {
                msg.SkillTypes[i] = r.GetString();
                msg.SkillChosen[i] = r.GetBool();
            }
            return msg;
        }
    }

    public struct WeatherSyncMessage
    {
        public bool Raining, RainToday, PreRainLightning, FogFadedOutToday, FogIsActive;
        public float TimeToStart, LightningTime, PreRainLightningTime, Duration;
        public float TimeToFadeInFog_Hours, TimeToFadeOutFog_Hours;
        public int TimeToFadeInFog_Day, TimeToFadeOutFog_Day;
        /// <summary>0 none, 1 strike, 2 distant pre-rain flash. Missing on old packets means none.</summary>
        public byte Strike;

        public void Serialize(NetWriter w)
        {
            w.Put(Raining); w.Put(RainToday); w.Put(TimeToStart); w.Put(LightningTime);
            w.Put(PreRainLightning); w.Put(PreRainLightningTime); w.Put(Duration);
            w.Put(TimeToFadeInFog_Hours); w.Put(TimeToFadeInFog_Day);
            w.Put(TimeToFadeOutFog_Hours); w.Put(TimeToFadeOutFog_Day);
            w.Put(FogFadedOutToday); w.Put(FogIsActive);
            w.Put(Strike);
        }

        public static WeatherSyncMessage Deserialize(NetReader r)
        {
            var msg = new WeatherSyncMessage
            {
                Raining = r.GetBool(),
                RainToday = r.GetBool(),
                TimeToStart = r.GetFloat(),
                LightningTime = r.GetFloat(),
                PreRainLightning = r.GetBool(),
                PreRainLightningTime = r.GetFloat(),
                Duration = r.GetFloat(),
                TimeToFadeInFog_Hours = r.GetFloat(),
                TimeToFadeInFog_Day = r.GetInt(),
                TimeToFadeOutFog_Hours = r.GetFloat(),
                TimeToFadeOutFog_Day = r.GetInt(),
                FogFadedOutToday = r.GetBool(),
                FogIsActive = r.GetBool(),
                Strike = r.GetByte()
            };
            return msg;
        }
    }
    /// <summary>
    /// Asking the host before handing a shared journal item to an NPC (<c>Sync.DialogHandInArbiter</c>).
    /// Client→host: Claim (the items the talk is about to hand over) or Release (the talk ended without
    /// handing them over). Host→client: Grant or Deny for that claim.
    /// </summary>
    public struct DialogHandInClaimMessage
    {
        public const byte KindClaim = 0;
        public const byte KindGrant = 1;
        public const byte KindDeny = 2;
        public const byte KindRelease = 3;

        public byte Kind;
        public int ClaimId;
        /// <summary>The NPC the hand-in is for (NPC.name).</summary>
        public string NpcName;
        /// <summary>The journal items the board takes (several variants: any one held is enough).</summary>
        public string[] Types;

        public void Serialize(NetWriter w)
        {
            w.Put(Kind);
            w.Put(ClaimId);
            w.Put(NpcName ?? "");
            int n = Types != null ? Types.Length : 0;
            w.Put(n);
            for (int i = 0; i < n; i++)
                w.Put(Types[i] ?? "");
        }

        public static DialogHandInClaimMessage Deserialize(NetReader r)
        {
            var msg = new DialogHandInClaimMessage { Kind = r.GetByte(), ClaimId = r.GetInt(), NpcName = r.GetString() };
            int n = r.GetInt();
            if (n < 0 || n > 64)
                throw new System.IO.InvalidDataException("DialogHandInClaim item count " + n);
            msg.Types = new string[n];
            for (int i = 0; i < n; i++)
                msg.Types[i] = r.GetString();
            return msg;
        }
    }

    /// <summary>Client→host: this player's in-game pause menu (Esc) is open or closed (<c>Sync.PauseMenuSync</c>).</summary>
    public struct PauseMenuStateMessage
    {
        public bool Open;

        public void Serialize(NetWriter w) => w.Put(Open);

        public static PauseMenuStateMessage Deserialize(NetReader r) => new PauseMenuStateMessage { Open = r.GetBool() };
    }

    /// <summary>Client→host: the name this player goes by.</summary>
    public struct PlayerNameMessage
    {
        public string Name;

        public void Serialize(NetWriter w) => w.Put(Name ?? "");

        public static PlayerNameMessage Deserialize(NetReader r) => new PlayerNameMessage { Name = r.GetString() };
    }

    /// <summary>Host→clients: a player is joining, is in the game, or is gone (<c>Sync.PeerNotices</c> kinds).</summary>
    public struct PeerNoticeMessage
    {
        public int PlayerId;
        public byte Kind;
        /// <summary>The name the player goes by (a player that is gone is no longer in the roster).</summary>
        public string Name;

        public void Serialize(NetWriter w)
        {
            w.Put(PlayerId);
            w.Put(Kind);
            w.Put(Name ?? "");
        }

        public static PeerNoticeMessage Deserialize(NetReader r) => new PeerNoticeMessage
        {
            PlayerId = r.GetInt(),
            Kind = r.GetByte(),
            Name = r.GetString()
        };
    }

    /// <summary>Host→clients: every player is in the pause menu, so the whole world is paused (or no longer is).</summary>
    public struct WorldPauseMessage
    {
        public bool Paused;

        public void Serialize(NetWriter w) => w.Put(Paused);

        public static WorldPauseMessage Deserialize(NetReader r) => new WorldPauseMessage { Paused = r.GetBool() };
    }

    /// <summary>
    /// Host→joiner, late-join bulk: the cosmetic state a save does not carry.
    /// <see cref="KindMovers"/>: props that moved since their randomizers rolled (name, where they
    /// stand, the key they rolled with); <see cref="KindDecks"/>: every examine description pool's
    /// remaining lines. <c>Sync.CosmeticRolls</c>, <c>Sync.DescriptionDeck</c>. Protocol 40.
    /// </summary>
    public struct CosmeticStateMessage
    {
        public const byte KindMovers = 1;
        public const byte KindDecks = 2;
        public const int MaxEntries = 1024;
        public const int MaxLines = 512;

        public byte Kind;
        public string[] MoverNames;
        public float[] MoverX;
        public float[] MoverZ;
        public int[] MoverKeys;
        public string[] DeckNames;
        public string[][] DeckLines;

        public void Serialize(NetWriter w)
        {
            w.Put(Kind);
            if (Kind == KindMovers)
            {
                int n = MoverNames != null && MoverX != null && MoverZ != null && MoverKeys != null
                    ? System.Math.Min(System.Math.Min(MoverNames.Length, MoverX.Length), System.Math.Min(MoverZ.Length, MoverKeys.Length))
                    : 0;
                w.Put(n);
                for (int i = 0; i < n; i++)
                {
                    w.Put(MoverNames[i] ?? "");
                    w.Put(MoverX[i]);
                    w.Put(MoverZ[i]);
                    w.Put(MoverKeys[i]);
                }
            }
            else if (Kind == KindDecks)
            {
                int n = DeckNames != null && DeckLines != null ? System.Math.Min(DeckNames.Length, DeckLines.Length) : 0;
                w.Put(n);
                for (int i = 0; i < n; i++)
                {
                    w.Put(DeckNames[i] ?? "");
                    string[] lines = DeckLines[i];
                    int m = lines != null ? lines.Length : 0;
                    w.Put(m);
                    for (int j = 0; j < m; j++)
                        w.Put(lines[j] ?? "");
                }
            }
        }

        public static CosmeticStateMessage Deserialize(NetReader r)
        {
            var msg = new CosmeticStateMessage { Kind = r.GetByte() };
            if (msg.Kind == KindMovers)
            {
                int n = r.GetInt();
                if (n < 0 || n > MaxEntries)
                    throw new System.IO.InvalidDataException("CosmeticState mover count " + n);
                msg.MoverNames = new string[n];
                msg.MoverX = new float[n];
                msg.MoverZ = new float[n];
                msg.MoverKeys = new int[n];
                for (int i = 0; i < n; i++)
                {
                    msg.MoverNames[i] = r.GetString();
                    msg.MoverX[i] = r.GetFloat();
                    msg.MoverZ[i] = r.GetFloat();
                    msg.MoverKeys[i] = r.GetInt();
                }
            }
            else if (msg.Kind == KindDecks)
            {
                int n = r.GetInt();
                if (n < 0 || n > MaxEntries)
                    throw new System.IO.InvalidDataException("CosmeticState deck count " + n);
                msg.DeckNames = new string[n];
                msg.DeckLines = new string[n][];
                for (int i = 0; i < n; i++)
                {
                    msg.DeckNames[i] = r.GetString();
                    int m = r.GetInt();
                    if (m < 0 || m > MaxLines)
                        throw new System.IO.InvalidDataException("CosmeticState deck line count " + m);
                    var lines = new string[m];
                    for (int j = 0; j < m; j++)
                        lines[j] = r.GetString();
                    msg.DeckLines[i] = lines;
                }
            }
            return msg;
        }
    }
}
