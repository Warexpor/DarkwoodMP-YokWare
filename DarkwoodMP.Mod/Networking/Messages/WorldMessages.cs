using System.IO;
using UnityEngine;

namespace DWMPHorde.Networking
{
    public struct LightStateMessage
    {
        public float PosX, PosY, PosZ;
        public bool IsOn;
        public string ItemName;
        public string ItemType;
        /// <summary>Toggled by hand (Item.switchMe): vanilla played the switch click first.</summary>
        public bool Switched;
        /// <summary>Positive is a temporary EMP, negative clears it, zero is a switch update.</summary>
        public float EmpSeconds;
        internal float PendingEmpExpiry { get; set; }

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(IsOn);
            w.Put(ItemName ?? string.Empty);
            w.Put(ItemType ?? string.Empty);
            w.Put(Switched);
            w.Put(EmpSeconds);
        }

        public static LightStateMessage Deserialize(NetReader r) => new LightStateMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            IsOn = r.GetBool(),
            ItemName = r.GetString(),
            ItemType = r.GetString(),
            Switched = r.GetBool(),
            EmpSeconds = r.GetFloat()
        };
    }

    public struct ItemSpawnMessage
    {
        public string ItemType;
        public float PosX, PosY, PosZ;
        public float RotX, RotY, RotZ;
        /// <summary>Player who placed it (host stamps client sends); 0 = not a player placement.</summary>
        public short PlacerId;

        public void Serialize(NetWriter writer)
        {
            writer.Put(ItemType ?? string.Empty);
            writer.Put(PosX); writer.Put(PosY); writer.Put(PosZ);
            writer.Put(RotX); writer.Put(RotY); writer.Put(RotZ);
            writer.Put(PlacerId);
        }

        public static ItemSpawnMessage Deserialize(NetReader reader) => new ItemSpawnMessage
        {
            ItemType = reader.GetString(),
            PosX = reader.GetFloat(),
            PosY = reader.GetFloat(),
            PosZ = reader.GetFloat(),
            RotX = reader.GetFloat(),
            RotY = reader.GetFloat(),
            RotZ = reader.GetFloat(),
            PlacerId = reader.GetShort()
        };
    }

    /// <summary>Host→clients: Character.removeMe (flee-despawn wildlife, temp spawns).</summary>
    public struct EntityDespawnMessage
    {
        public short EntityId;

        public void Serialize(NetWriter w) => w.Put(EntityId);

        public static EntityDespawnMessage Deserialize(NetReader r) => new EntityDespawnMessage
        {
            EntityId = r.GetShort()
        };
    }

    public struct EntitySnapshotNet
    {
        public short Index;
        public float PosX, PosY, PosZ;
        public float RotY;
        public string Clip;
        /// <summary>
        /// Frame of <see cref="Clip"/> at the batch time (-1: the clip is chosen but not started
        /// yet). The client only uses it when it starts the clip; a frame change alone is not a
        /// reason to send the body.
        /// </summary>
        public short ClipFrame;
        public bool Alive;
        public byte HealthPct;
        /// <summary>
        /// Name, prefab path and save id never change for one host id, so they travel only when
        /// <see cref="HasDescriptor"/> is set (first sends of an id and the 1 s full resync).
        /// The client caches them per id.
        /// </summary>
        public bool HasDescriptor;
        public string EntityName;
        public string PrefabPath;
        /// <summary>
        /// The body's SaveableObject.uniqueId (0: none). A creature from the shared save has the
        /// same id on every peer, so the client finds its own copy by it, even asleep on an
        /// inactive grid node.
        /// </summary>
        public int SaveId;
        /// <summary>
        /// The key the body's cosmetic randomizers rolled with on the host (where it was born;
        /// 0: none). A client's copy rolled where it first saw the body, or where the save left
        /// it, and rolls again on this key (<c>Sync.CosmeticRolls</c>). Protocol 40.
        /// </summary>
        public int LookKey;
        /// <summary>bit0=sleeping, bit1=eating, bit2=downed, bit3=fleeing, bits4-6=behaviour, bit7=flare-slowed animation.</summary>
        public byte Flags;
        /// <summary>
        /// bit0=animating (the host keeps the clip moving), bit1=flier in flight, bit2=flier
        /// diving, bit3=<see cref="PrevClip"/> follows, bit4=in sight (InSightOfPlayer).
        /// </summary>
        public byte Flags2;
        /// <summary>
        /// The creature's current CharacterSounds loop as a slot of its own loop fields
        /// (0 = none); see <c>EntityLoopSync</c>. State, not an event: a late joiner or a client
        /// walking up hears the loop the host is playing.
        /// </summary>
        public byte Loop;
        /// <summary>
        /// A clip the host started and left again since this id's last send (a turn's loop
        /// between its start and end), with how long before the batch time it started.
        /// </summary>
        public string PrevClip;
        public ushort PrevClipAgeMs;

        public const byte FlagSleeping = 1;
        public const byte FlagEating = 2;
        public const byte FlagDowned = 4;
        public const byte FlagFleeing = 8;
        public const byte FlagFlareSlowed = 128;

        public const byte Flag2Animating = 1;
        public const byte Flag2InFlight = 2;
        public const byte Flag2Diving = 4;
        public const byte Flag2PrevClip = 8;
        /// <summary>The host's InSightOfPlayer in-sight step has run (Sync.CreatureSightState).</summary>
        public const byte Flag2InSight = 16;
        /// <summary>
        /// The id's last snapshot for now: it left every player's range on the host and is not
        /// sent again until it is back in one. The client puts its copy away instead of leaving it
        /// standing where it was last seen while the real one walks on.
        /// </summary>
        public const byte Flag2LeftRange = 32;
        /// <summary>
        /// Wire only: <see cref="Clip"/> is the one this id last sent and is left out (protocol 73).
        /// The host writes the clip on every change, for a few sends after it, and with every
        /// descriptor (first sends and the 1 s resync); the client keeps each id's last clip.
        /// </summary>
        public const byte Flag2ClipSame = 64;
        public const byte Flag2PoisonTint = 128;
        public bool ClipSame => (Flags2 & Flag2ClipSame) != 0;

        public bool Sleeping => (Flags & FlagSleeping) != 0;
        public bool Eating => (Flags & FlagEating) != 0;
        public bool Downed => (Flags & FlagDowned) != 0;
        public bool Fleeing => (Flags & FlagFleeing) != 0;
        public bool FlareSlowed => (Flags & FlagFlareSlowed) != 0;
        public bool Animating => (Flags2 & Flag2Animating) != 0;
        public bool InFlight => (Flags2 & Flag2InFlight) != 0;
        public bool Diving => (Flags2 & Flag2Diving) != 0;
        public bool HasPrevClip => (Flags2 & Flag2PrevClip) != 0;
        public bool InSight => (Flags2 & Flag2InSight) != 0;
        public bool LeftRange => (Flags2 & Flag2LeftRange) != 0;
        public bool PoisonTint => (Flags2 & Flag2PoisonTint) != 0;

        public Character.Behaviour PackedBehaviour
        {
            get
            {
                switch ((Flags >> 4) & 7)
                {
                    case 1: return Character.Behaviour.walking;
                    case 2: return Character.Behaviour.running;
                    case 3: return Character.Behaviour.defensive;
                    case 4: return Character.Behaviour.chasingTarget;
                    case 5: return Character.Behaviour.escaping;
                    case 6: return Character.Behaviour.listening;
                    case 7: return Character.Behaviour.following;
                    default: return Character.Behaviour.idle;
                }
            }
        }

        public static byte PackBehaviour(Character.Behaviour behaviour)
        {
            int n = 0;
            if (behaviour == Character.Behaviour.walking) n = 1;
            else if (behaviour == Character.Behaviour.running) n = 2;
            else if (behaviour == Character.Behaviour.defensive) n = 3;
            else if (behaviour == Character.Behaviour.chasingTarget) n = 4;
            else if (behaviour == Character.Behaviour.escaping) n = 5;
            else if (behaviour == Character.Behaviour.listening) n = 6;
            else if (behaviour == Character.Behaviour.following) n = 7;
            return (byte)(n << 4);
        }

        public void Serialize(NetWriter w)
        {
            w.Put(Index);
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(RotY);
            w.Put(ClipFrame);
            w.Put(Alive);
            w.Put(HealthPct);
            w.Put(Flags);
            w.Put(Flags2);
            w.Put(Loop);
            if (!ClipSame)
                w.Put(Clip ?? "");
            if (HasPrevClip)
            {
                w.Put(PrevClip ?? "");
                w.Put((short)PrevClipAgeMs);
            }
            w.Put(HasDescriptor);
            if (HasDescriptor)
            {
                w.Put(EntityName ?? "");
                w.Put(PrefabPath ?? "");
                w.Put(SaveId);
                w.Put(LookKey);
            }
        }

        public static EntitySnapshotNet Deserialize(NetReader r)
        {
            var e = new EntitySnapshotNet
            {
                Index = r.GetShort(),
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                RotY = r.GetFloat(),
                ClipFrame = r.GetShort(),
                Alive = r.GetBool(),
                HealthPct = r.GetByte(),
                Flags = r.GetByte(),
                Flags2 = r.GetByte(),
                Loop = r.GetByte()
            };
            // Left out: the client fills in this id's last clip (ClientEntityInterpolationService).
            if (!e.ClipSame)
                e.Clip = r.GetClipString();
            if (e.HasPrevClip)
            {
                e.PrevClip = r.GetString();
                e.PrevClipAgeMs = (ushort)r.GetShort();
            }
            e.HasDescriptor = r.GetBool();
            if (e.HasDescriptor)
            {
                e.EntityName = r.GetString();
                e.PrefabPath = r.GetString();
                e.SaveId = r.GetInt();
                e.LookKey = r.GetInt();
            }
            return e;
        }
    }

    public struct EntityStateMessage
    {
        /// <summary>Monotonic per-sender sequence for the unreliable batch.</summary>
        public uint Sequence;
        /// <summary>
        /// Host session clock (unscaled seconds since the host's broadcast started) when the batch
        /// was sampled. Clients interpolate on this timeline.
        /// </summary>
        public float HostTime;
        public EntitySnapshotNet[] Entities;

        public void Serialize(NetWriter w)
        {
            w.Put(Sequence);
            w.Put(HostTime);
            int count = Entities != null ? Entities.Length : 0;
            w.Put(count);
            for (int i = 0; i < count; i++)
                Entities[i].Serialize(w);
        }

        public static EntityStateMessage Deserialize(NetReader r)
        {
            uint sequence = r.GetUInt();
            float hostTime = r.GetFloat();
            int count = r.GetInt();
            if (count < 0 || count > 4096)
                throw new InvalidDataException("Entity snapshot count is out of range: " + count);
            var arr = new EntitySnapshotNet[count];
            for (int i = 0; i < count; i++)
                arr[i] = EntitySnapshotNet.Deserialize(r);
            return new EntityStateMessage { Sequence = sequence, HostTime = hostTime, Entities = arr };
        }
    }

    public struct DragSyncMessage
    {
        public float PosX, PosY, PosZ;
        public float RotX, RotY, RotZ;
        public bool IsDragging;
        public string ObjectName;
        public string ItemType;
        public int ClaimedByPlayerId;
        /// <summary>
        /// Local player-intent scrape gate, matching body-push player movement.
        /// A false value stops peer scrape without waiting for a quiet
        /// position delta on an unreliable packet.
        /// </summary>
        public bool ScrapeActive;
        /// <summary>
        /// The dragger's clock at the moment of this pose (seconds, its own epoch). Observers
        /// play the drag back on a timeline a short delay behind it, like creatures.
        /// </summary>
        public float SendTime;
        /// <summary>
        /// The pose fields hold the body's pose. Always set on a grab sample; a STOP carries the
        /// pose the drag ended on (absent when the host releases a disconnected dragger's claim).
        /// </summary>
        public bool HasPose;
        /// <summary>Most players holding a body with its dragger (shared drag: four in all).</summary>
        public const int MaxCoHolders = 3;
        /// <summary>
        /// The players holding the body with the dragger (shared drag, <c>SharedDrag</c>), and
        /// where each stands on the dragger's machine, which runs all their bodies. Protocol 70
        /// (one co-holder before).
        /// </summary>
        public int CoCount;
        public int[] CoIds;
        public float[] CoX, CoY, CoZ;

        /// <summary>Whether <paramref name="id"/> holds the body with the dragger, and where it stands.</summary>
        public bool TryGetCo(int id, out Vector3 pos)
        {
            pos = default;
            if (id <= 0 || CoIds == null)
                return false;
            for (int i = 0; i < CoCount && i < CoIds.Length; i++)
            {
                if (CoIds[i] != id)
                    continue;
                pos = new Vector3(CoX[i], CoY[i], CoZ[i]);
                return true;
            }
            return false;
        }

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(RotX); w.Put(RotY); w.Put(RotZ);
            w.Put(IsDragging);
            w.Put(ObjectName ?? "");
            w.Put(ItemType ?? "");
            w.Put(ClaimedByPlayerId);
            w.Put(ScrapeActive);
            w.Put(SendTime);
            w.Put(HasPose);
            int n = CoIds == null ? 0 : System.Math.Min(System.Math.Min(CoCount, CoIds.Length), MaxCoHolders);
            w.Put((byte)n);
            for (int i = 0; i < n; i++)
            {
                w.Put(CoIds[i]);
                w.Put(CoX[i]); w.Put(CoY[i]); w.Put(CoZ[i]);
            }
        }

        public static DragSyncMessage Deserialize(NetReader r)
        {
            var m = new DragSyncMessage
            {
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                RotX = r.GetFloat(),
                RotY = r.GetFloat(),
                RotZ = r.GetFloat(),
                IsDragging = r.GetBool(),
                ObjectName = r.GetString(),
                ItemType = r.GetString(),
                ClaimedByPlayerId = r.GetInt(),
                ScrapeActive = r.GetBool(),
                SendTime = r.GetFloat(),
                HasPose = r.GetBool()
            };
            int n = r.GetByte();
            if (n > MaxCoHolders)
                n = MaxCoHolders;
            if (n > 0)
            {
                m.CoCount = n;
                m.CoIds = new int[n];
                m.CoX = new float[n];
                m.CoY = new float[n];
                m.CoZ = new float[n];
                for (int i = 0; i < n; i++)
                {
                    m.CoIds[i] = r.GetInt();
                    m.CoX[i] = r.GetFloat();
                    m.CoY[i] = r.GetFloat();
                    m.CoZ[i] = r.GetFloat();
                }
            }
            return m;
        }
    }

    /// <summary>
    /// Shared drag, two-player push and players pushing each other (<c>SharedDrag</c>, <c>CoPush</c>,
    /// <c>PeerPush</c>). Protocol 58.
    /// </summary>
    public struct CoHoldMessage
    {
        /// <summary>Second player takes hold of a body another player drags (to the dragger).</summary>
        public const byte ModeJoin = 0;
        /// <summary>The co-holder's walk input, about 30 a second (to the dragger).</summary>
        public const byte ModeInput = 1;
        /// <summary>The co-holder let go (to the dragger).</summary>
        public const byte ModeLeave = 2;
        /// <summary>The dragger turned the hold down or ended it (to the co-holder).</summary>
        public const byte ModeRefuse = 3;
        /// <summary>A player walking into a body another machine moves (to whichever machine runs it).</summary>
        public const byte ModePush = 4;
        /// <summary>A player walking into another player (to the pushed player; <c>Sync.PeerPush</c>). Protocol 75.</summary>
        public const byte ModePlayerPush = 5;

        public byte Mode;
        /// <summary>Who sent it (the host stamps it from the transport).</summary>
        public int SenderId;
        /// <summary>Who it is for: the dragger, the co-holder for a refusal, the pushed player; 0 for a push on a body.</summary>
        public int TargetId;
        public string ObjectName;
        /// <summary>The body's position on the sender (which copy is meant).</summary>
        public float PosX, PosY, PosZ;
        /// <summary>Walk input: direction times the player's move speed (vanilla's force is this times 33000).</summary>
        public float ForceX, ForceZ;
        /// <summary>Join: where the co-holder stands, in the body's local space. Push: the contact point, likewise.</summary>
        public float LocalX, LocalY, LocalZ;

        public void Serialize(NetWriter w)
        {
            w.Put(Mode);
            w.Put(SenderId);
            w.Put(TargetId);
            w.Put(ObjectName ?? "");
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(ForceX); w.Put(ForceZ);
            w.Put(LocalX); w.Put(LocalY); w.Put(LocalZ);
        }

        public static CoHoldMessage Deserialize(NetReader r) => new CoHoldMessage
        {
            Mode = r.GetByte(),
            SenderId = r.GetInt(),
            TargetId = r.GetInt(),
            ObjectName = r.GetString(),
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            ForceX = r.GetFloat(),
            ForceZ = r.GetFloat(),
            LocalX = r.GetFloat(),
            LocalY = r.GetFloat(),
            LocalZ = r.GetFloat()
        };
    }

    /// <summary>
    /// A door's swing from the one machine that runs it, and other players' pushes and blows
    /// sent to that machine (<c>Sync.DoorSwing</c>). Protocol 59.
    /// </summary>
    public struct DoorSwingMessage
    {
        /// <summary>The door's angle now, about 20 a second while it swings (from the machine running it).</summary>
        public const byte ModeSample = 0;
        /// <summary>The door came to rest at this angle; that machine no longer runs it.</summary>
        public const byte ModeRest = 1;
        /// <summary>A player walking into a door another machine runs (to that machine).</summary>
        public const byte ModePush = 2;
        /// <summary>A blow on a door another machine runs, as a force (to that machine).</summary>
        public const byte ModeImpulse = 3;

        public byte Mode;
        /// <summary>Who sent it (the host stamps it from the transport).</summary>
        public int SenderId;
        /// <summary>Push and blow: the machine running the door. 0 for samples and rests.</summary>
        public int TargetId;
        /// <summary>The door's position, rounded to 0.1 (as door states are keyed).</summary>
        public float PosX, PosY, PosZ;
        /// <summary>Sample and rest: the sender's clock (unscaled seconds).</summary>
        public float Time;
        /// <summary>Sample and rest: the door's angle about the vertical (degrees).</summary>
        public float Yaw;
        /// <summary>Sample: how fast it turns (degrees a second).</summary>
        public float Speed;
        /// <summary>Push: walk input (direction times move speed). Blow: the force itself.</summary>
        public float ForceX, ForceZ;
        /// <summary>Push: the contact point in the door body's local space.</summary>
        public float LocalX, LocalY, LocalZ;

        public void Serialize(NetWriter w)
        {
            w.Put(Mode);
            w.Put(SenderId);
            w.Put(TargetId);
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(Time);
            w.Put(Yaw);
            w.Put(Speed);
            w.Put(ForceX); w.Put(ForceZ);
            w.Put(LocalX); w.Put(LocalY); w.Put(LocalZ);
        }

        public static DoorSwingMessage Deserialize(NetReader r) => new DoorSwingMessage
        {
            Mode = r.GetByte(),
            SenderId = r.GetInt(),
            TargetId = r.GetInt(),
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            Time = r.GetFloat(),
            Yaw = r.GetFloat(),
            Speed = r.GetFloat(),
            ForceX = r.GetFloat(),
            ForceZ = r.GetFloat(),
            LocalX = r.GetFloat(),
            LocalY = r.GetFloat(),
            LocalZ = r.GetFloat()
        };
    }

    public struct WorldObjectRemovedMessage
    {
        public const byte ModeRemove = 0;
        /// <summary>Client→host: optimistic world pickup claim (non-GUID, non-trap).</summary>
        public const byte ModeClaimRequest = 1;
        /// <summary>Host→client: claim lost — refund optimistic grant.</summary>
        public const byte ModeClaimDeny = 2;

        public float PosX, PosY, PosZ;
        public string ObjectName;
        /// <summary>0 = remove (default), 1 = claim request, 2 = claim deny.</summary>
        public byte Mode;
        /// <summary>ModeRemove: player id that won the pickup (0 = unknown).</summary>
        public int ClaimedByPlayerId;
        public string ItemType;
        public int Amount;
        public float Durability;
        public int Ammo;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(ObjectName ?? "");
            w.Put(Mode);
            w.Put(ClaimedByPlayerId);
            w.Put(ItemType ?? "");
            w.Put(Amount);
            w.Put(Durability);
            w.Put(Ammo);
        }

        public static WorldObjectRemovedMessage Deserialize(NetReader r)
        {
            var msg = new WorldObjectRemovedMessage
            {
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                ObjectName = r.GetString(),
                Mode = r.GetByte(),
                ClaimedByPlayerId = r.GetInt(),
                ItemType = r.GetString(),
                Amount = r.GetInt(),
                Durability = r.GetFloat(),
                Ammo = r.GetInt()
            };
            return msg;
        }
    }

    /// <summary>Saw message kind: host absolute snapshot, or a client stock-change request.</summary>
    public enum SawStateKind : byte
    {
        /// <summary>Host-authoritative absolute fuel / log / wood stock.</summary>
        Absolute = 0,
        /// <summary>Client request: apply these deltas (addFuel / convert) to the host's stock.</summary>
        Delta = 1
    }

    public struct SawStateMessage
    {
        public float PosX, PosY, PosZ;
        public float Fuel;
        public int WoodLogAmount;
        public int WoodAmount;
        /// <summary>
        /// Client addFuel / convert fuel change for host-auth accumulation (Delta kind only).
        /// Always on the wire (same-DLL dual deploy).
        /// </summary>
        public float FuelDelta;
        public SawStateKind Kind;
        /// <summary>Delta kind: wood logs consumed by a client convert (&lt;= 0).</summary>
        public int WoodLogDelta;
        /// <summary>Delta kind: planks produced by a client convert (&gt;= 0).</summary>
        public int WoodDelta;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(Fuel);
            w.Put(WoodLogAmount);
            w.Put(WoodAmount);
            w.Put(FuelDelta);
            w.Put((byte)Kind);
            w.Put(WoodLogDelta);
            w.Put(WoodDelta);
        }

        public static SawStateMessage Deserialize(NetReader r) => new SawStateMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            Fuel = r.GetFloat(),
            WoodLogAmount = r.GetInt(),
            WoodAmount = r.GetInt(),
            FuelDelta = r.GetFloat(),
            Kind = (SawStateKind)r.GetByte(),
            WoodLogDelta = r.GetInt(),
            WoodDelta = r.GetInt()
        };
    }

    /// <summary>Hideout feeder: absolute Active flag (use → inactive, host new day → active). Pos-keyed like Saw.</summary>
    public struct FeederStateMessage
    {
        public float PosX, PosY, PosZ;
        public bool Active;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(Active);
        }

        public static FeederStateMessage Deserialize(NetReader r) => new FeederStateMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            Active = r.GetBool()
        };
    }

    /// <summary>Lure bait absolute health. Coalesced on send side.</summary>
    public struct LureStateMessage
    {
        public float PosX, PosY, PosZ;
        public int Health;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(Health);
        }

        public static LureStateMessage Deserialize(NetReader r) => new LureStateMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            Health = r.GetInt()
        };
    }

    public struct VaultStateMessage
    {
        public bool IsVaulting;
        /// <summary>Network PlayerId of the vaulting player (required for 3+).</summary>
        public int PlayerId;

        public void Serialize(NetWriter w)
        {
            w.Put(IsVaulting);
            w.Put(PlayerId);
        }

        public static VaultStateMessage Deserialize(NetReader r) => new VaultStateMessage
        {
            IsVaulting = r.GetBool(),
            PlayerId = r.GetInt()
        };
    }

    public struct EntitySpawnMessage
    {
        public string PrefabPath;
        public float PosX, PosY, PosZ;
        public float RotX, RotY, RotZ;

        public void Serialize(NetWriter w)
        {
            w.Put(PrefabPath ?? "");
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(RotX); w.Put(RotY); w.Put(RotZ);
        }

        public static EntitySpawnMessage Deserialize(NetReader r) => new EntitySpawnMessage
        {
            PrefabPath = r.GetString(),
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            RotX = r.GetFloat(),
            RotY = r.GetFloat(),
            RotZ = r.GetFloat()
        };
    }

    public struct TrapTriggeredMessage
    {
        public float PosX, PosY, PosZ;
        /// <summary>Stable trap id (0 = resolve by position only).</summary>
        public int TrapNetId;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(TrapNetId);
        }
        public static TrapTriggeredMessage Deserialize(NetReader r)
        {
            var msg = new TrapTriggeredMessage
            {
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                TrapNetId = r.GetInt()
            };
            return msg;
        }
    }

    /// <summary>Host→peer late-join: full trap table (id + pos + triggered + occupant).</summary>
    public struct TrapBulkMessage
    {
        /// <summary>Most entries one message may carry; senders chunk above this, the reader rejects above it.</summary>
        public const int MaxEntries = 512;

        public TrapBulkEntry[] Entries;

        public void Serialize(NetWriter w)
        {
            int n = Entries != null ? Entries.Length : 0;
            w.Put(n);
            for (int i = 0; i < n; i++)
                Entries[i].Serialize(w);
        }

        public static TrapBulkMessage Deserialize(NetReader r)
        {
            int n = r.GetInt();
            // Zeroing an oversize count used to drop the whole trap table without a trace.
            if (n < 0 || n > MaxEntries)
                throw new System.IO.InvalidDataException("Trap bulk entry count is out of range: " + n);
            var entries = new TrapBulkEntry[n];
            for (int i = 0; i < n; i++)
                entries[i] = TrapBulkEntry.Deserialize(r);
            return new TrapBulkMessage { Entries = entries };
        }
    }

    public struct TrapBulkEntry
    {
        public int TrapNetId;
        public float PosX, PosY, PosZ;
        public bool Triggered;
        public short OccupantPlayerId;

        public void Serialize(NetWriter w)
        {
            w.Put(TrapNetId);
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(Triggered);
            w.Put(OccupantPlayerId);
        }

        public static TrapBulkEntry Deserialize(NetReader r) => new TrapBulkEntry
        {
            TrapNetId = r.GetInt(),
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            Triggered = r.GetBool(),
            OccupantPlayerId = r.GetShort()
        };
    }

    public struct GasTrailSpawnMessage
    {
        public float PosX, PosY, PosZ;

        public void Serialize(NetWriter w) { w.Put(PosX); w.Put(PosY); w.Put(PosZ); }
        public static GasTrailSpawnMessage Deserialize(NetReader r) => new GasTrailSpawnMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat()
        };
    }

    public struct GasIgniteMessage
    {
        public float PosX, PosY, PosZ;

        public void Serialize(NetWriter w) { w.Put(PosX); w.Put(PosY); w.Put(PosZ); }
        public static GasIgniteMessage Deserialize(NetReader r) => new GasIgniteMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat()
        };
    }

    public struct DoorOpenMessage
    {
        public float PosX, PosY, PosZ;
        public string DoorName;
        /// <summary>Real Door.open OpenForce (thump=45000 → door_hit_run).</summary>
        public float OpenForce;
        /// <summary>Opener world pos for hinge force direction.</summary>
        public float OpenerPosX, OpenerPosY, OpenerPosZ;
        /// <summary>True when OpenForce/Opener trailer was present on the wire.</summary>
        /// <summary>client tried a padlocked door. Host fires the story trigger and does not open.</summary>
        public bool AttemptOnly;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(DoorName ?? "");
            w.Put(OpenForce);
            w.Put(OpenerPosX); w.Put(OpenerPosY); w.Put(OpenerPosZ);
            // True = rattle a locked door, do not open it.
            w.Put(AttemptOnly);
        }

        public static DoorOpenMessage Deserialize(NetReader r)
        {
            var msg = new DoorOpenMessage
            {
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                DoorName = r.GetString(),
                OpenForce = r.GetFloat(),
                OpenerPosX = r.GetFloat(),
                OpenerPosY = r.GetFloat(),
                OpenerPosZ = r.GetFloat(),
                AttemptOnly = r.GetBool()
            };
            return msg;
        }
    }

    public struct ConstructibleMessage
    {
        public float PosX, PosY, PosZ;
        public bool UseIngredients;
        public int OptionIndex;
        /// <summary>
        /// The site's vanilla save id when it is furniture (0: none). A broken wardrobe lies where
        /// each machine's slide left it; the receiver finds it by id when the sender's spot is empty.
        /// </summary>
        public int SaveId;
        /// <summary>A repaired item: where it stands and how it is turned on the sender after the repair.</summary>
        public bool HasPose;
        public float PoseX, PoseY, PoseZ;
        public float RotX, RotY, RotZ;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(UseIngredients);
            w.Put(OptionIndex);
            w.Put(SaveId);
            w.Put(HasPose);
            if (HasPose)
            {
                w.Put(PoseX); w.Put(PoseY); w.Put(PoseZ);
                w.Put(RotX); w.Put(RotY); w.Put(RotZ);
            }
        }

        public static ConstructibleMessage Deserialize(NetReader r)
        {
            var msg = new ConstructibleMessage
            {
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                UseIngredients = r.GetBool(),
                OptionIndex = r.GetInt(),
                SaveId = r.GetInt(),
                HasPose = r.GetBool()
            };
            if (msg.HasPose)
            {
                msg.PoseX = r.GetFloat(); msg.PoseY = r.GetFloat(); msg.PoseZ = r.GetFloat();
                msg.RotX = r.GetFloat(); msg.RotY = r.GetFloat(); msg.RotZ = r.GetFloat();
            }
            return msg;
        }
    }

    /// <summary>
    /// Where a broken destructible came to rest on the machine that broke it (its wreck is pushed
    /// by the blow that broke it, on that machine only). Found by save id, else by name near the
    /// spot where it broke.
    /// </summary>
    public struct ItemPoseMessage
    {
        public int SaveId;
        public string Name;
        public float BreakX, BreakY, BreakZ;
        public float PosX, PosY, PosZ;
        public float RotX, RotY, RotZ;

        public void Serialize(NetWriter w)
        {
            w.Put(SaveId);
            w.Put(Name ?? "");
            w.Put(BreakX); w.Put(BreakY); w.Put(BreakZ);
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(RotX); w.Put(RotY); w.Put(RotZ);
        }

        public static ItemPoseMessage Deserialize(NetReader r) => new ItemPoseMessage
        {
            SaveId = r.GetInt(),
            Name = r.GetString(),
            BreakX = r.GetFloat(), BreakY = r.GetFloat(), BreakZ = r.GetFloat(),
            PosX = r.GetFloat(), PosY = r.GetFloat(), PosZ = r.GetFloat(),
            RotX = r.GetFloat(), RotY = r.GetFloat(), RotZ = r.GetFloat()
        };
    }

    public struct InteractiveItemSwitchMessage
    {
        public float PosX, PosY, PosZ;
        public bool IsOn;

        public void Serialize(NetWriter w) { w.Put(PosX); w.Put(PosY); w.Put(PosZ); w.Put(IsOn); }
        public static InteractiveItemSwitchMessage Deserialize(NetReader r) => new InteractiveItemSwitchMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            IsOn = r.GetBool()
        };
    }

    public struct PadlockUnlockMessage
    {
        public float PosX, PosY, PosZ;

        public void Serialize(NetWriter w) { w.Put(PosX); w.Put(PosY); w.Put(PosZ); }
        public static PadlockUnlockMessage Deserialize(NetReader r) => new PadlockUnlockMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat()
        };
    }

    public struct LockedUnlockMessage
    {
        public float PosX, PosY, PosZ;
        public bool RemovedCabinetLock;
        public int SaveId;
        public string CabinetName;
        public string Pad;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(RemovedCabinetLock);
            if (RemovedCabinetLock)
            {
                w.Put(SaveId); w.Put(CabinetName ?? ""); w.Put(Pad ?? "");
            }
        }

        public static LockedUnlockMessage Deserialize(NetReader r)
        {
            var msg = new LockedUnlockMessage
            {
                PosX = r.GetFloat(), PosY = r.GetFloat(), PosZ = r.GetFloat(),
                RemovedCabinetLock = r.GetBool()
            };
            if (msg.RemovedCabinetLock)
            {
                msg.SaveId = r.GetInt();
                msg.CabinetName = r.GetString();
                msg.Pad = r.GetString();
            }
            return msg;
        }
    }

    public struct GameEventsFiredMessage
    {
        public float PosX, PosY, PosZ;
        /// <summary>GameObject name for reliable lookup when several events sit nearby.</summary>
        public string EventName;
        /// <summary>
        /// Player who triggered the one-shot. Personal Player.Instance effects
        /// (addOrRemoveInvItem, addRecipes, transport*) apply only for this id.
        /// 0 = late-join bulk / unknown → world effects only.
        /// </summary>
        public int ActorPlayerId;
        /// <summary>
        /// Part of a night scene copy (NightEventAnchor): each machine placed its own copy (a scene
        /// moves to its player, the host by that player's synced stand-in), so the receiver's copy
        /// can stand a few dozen units off the host's.
        /// </summary>
        public bool ScenePiece;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(EventName ?? "");
            w.Put(ActorPlayerId);
            w.Put(ScenePiece);
        }
        public static GameEventsFiredMessage Deserialize(NetReader r) => new GameEventsFiredMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            EventName = r.GetString(),
            ActorPlayerId = r.GetInt(),
            ScenePiece = r.GetBool()
        };
    }

    /// <summary>
    /// Host→late-joiner: already-fired one-shot GameEvents (conservative subset:
    /// <c>fired &amp;&amp; !multipleFire</c> on host components). Each entry reuses
    /// the live GameEventsFired identity (rounded pos + name).
    /// </summary>
    public struct GameEventsBulkMessage
    {
        public int EventCount;
        public float[] PosX;
        public float[] PosY;
        public float[] PosZ;
        public string[] EventNames;

        public const int MaxEvents = 2048;

        public void Serialize(NetWriter w)
        {
            w.Put(EventCount);
            for (int i = 0; i < EventCount; i++)
            {
                w.Put(PosX != null && i < PosX.Length ? PosX[i] : 0f);
                w.Put(PosY != null && i < PosY.Length ? PosY[i] : 0f);
                w.Put(PosZ != null && i < PosZ.Length ? PosZ[i] : 0f);
                w.Put(EventNames != null && i < EventNames.Length ? (EventNames[i] ?? "") : "");
            }
        }

        public static GameEventsBulkMessage Deserialize(NetReader r)
        {
            var msg = new GameEventsBulkMessage { EventCount = r.GetInt() };
            if (msg.EventCount < 0 || msg.EventCount > MaxEvents)
                msg.EventCount = 0;
            msg.PosX = new float[msg.EventCount];
            msg.PosY = new float[msg.EventCount];
            msg.PosZ = new float[msg.EventCount];
            msg.EventNames = new string[msg.EventCount];
            for (int i = 0; i < msg.EventCount; i++)
            {
                msg.PosX[i] = r.GetFloat();
                msg.PosY[i] = r.GetFloat();
                msg.PosZ[i] = r.GetFloat();
                msg.EventNames[i] = r.GetString();
            }
            return msg;
        }
    }

    public struct HideoutUpgradeMessage
    {
        public float PosX, PosY, PosZ;
        public bool IsOn;
        /// <summary>
        /// The player whose oven this is. The host relays the message as it came, so on another
        /// client the connection it arrives on is the host's, not the mover's.
        /// </summary>
        public int PlayerId;

        public void Serialize(NetWriter w) { w.Put(PosX); w.Put(PosY); w.Put(PosZ); w.Put(IsOn); w.Put(PlayerId); }
        public static HideoutUpgradeMessage Deserialize(NetReader r) => new HideoutUpgradeMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            IsOn = r.GetBool(),
            PlayerId = r.GetInt()
        };
    }

    public struct ObjectSpawnerFiredMessage
    {
        /// <summary>The spawner's GameObject name and spot: several share a name.</summary>
        public string SpawnerName;
        public float SpawnerX, SpawnerY, SpawnerZ;
        /// <summary>Which of its objects (ObjectSpawner.objectsToSpawn).</summary>
        public int Index;
        public float PosX, PosY, PosZ;

        public void Serialize(NetWriter w)
        {
            w.Put(SpawnerName ?? "");
            w.Put(SpawnerX); w.Put(SpawnerY); w.Put(SpawnerZ);
            w.Put(Index);
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
        }

        public static ObjectSpawnerFiredMessage Deserialize(NetReader r) => new ObjectSpawnerFiredMessage
        {
            SpawnerName = r.GetString(),
            SpawnerX = r.GetFloat(),
            SpawnerY = r.GetFloat(),
            SpawnerZ = r.GetFloat(),
            Index = r.GetInt(),
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat()
        };
    }

    public struct DroppedItemSpawnMessage
    {
        public string Guid;
        public string PrefabPath;
        public float PosX, PosY, PosZ;
        public float RotX, RotY, RotZ;
        public string ItemType;
        public int Amount;
        public float Durability;
        public int Ammo;
        /// <summary>ItemType is recipeFor when true.</summary>
        public bool IsRecipe;
        /// <summary>Workbench ItemUpgrade names.</summary>
        public string[] Upgrades;
        /// <summary>Flashlight / toggle on.</summary>
        public bool ShouldBeActive;
        /// <summary>The throw vanilla gives a dropped item (Rigidbody velocity); zero for a resting one.</summary>
        public float VelX, VelY, VelZ;
        /// <summary>Reoccurring Nightmare mounted flashlight charge, or -1 for other items.</summary>
        public float MountedLightCharge;
        public NightmareItemExtras NightmareExtras;

        public void Serialize(NetWriter w)
        {
            w.Put(Guid ?? string.Empty);
            w.Put(PrefabPath ?? string.Empty);
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(RotX); w.Put(RotY); w.Put(RotZ);
            w.Put(ItemType ?? string.Empty);
            w.Put(Amount);
            w.Put(Durability);
            w.Put(Ammo);
            w.Put(IsRecipe);
            DWMPHorde.Sync.InvItemUpgradeWire.Write(w, Upgrades);
            w.Put(ShouldBeActive);
            w.Put(VelX); w.Put(VelY); w.Put(VelZ);
            w.Put(MountedLightCharge);
            NightmareExtras.Write(w);
        }

        public static DroppedItemSpawnMessage Deserialize(NetReader r)
        {
            var msg = new DroppedItemSpawnMessage
            {
                Guid = r.GetString(),
                PrefabPath = r.GetString(),
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                RotX = r.GetFloat(),
                RotY = r.GetFloat(),
                RotZ = r.GetFloat(),
                ItemType = r.GetString(),
                Amount = r.GetInt(),
                Durability = r.GetFloat(),
                Ammo = r.GetInt(),
                IsRecipe = r.GetBool()
            };
            msg.Upgrades = DWMPHorde.Sync.InvItemUpgradeWire.Read(r);
            msg.ShouldBeActive = r.GetBool();
            msg.VelX = r.GetFloat();
            msg.VelY = r.GetFloat();
            msg.VelZ = r.GetFloat();
            msg.MountedLightCharge = r.GetFloat();
            msg.NightmareExtras = NightmareItemExtras.Read(r);
            return msg;
        }
    }

    public struct DroppedItemPickupMessage
    {
        public const byte ModeRemove = 0;
        /// <summary>Client→host: optimistic GUID drop claim (mirror WorldObjectRemoved claim).</summary>
        public const byte ModeClaimRequest = 1;
        /// <summary>Host→client: claim lost — refund optimistic grant.</summary>
        public const byte ModeClaimDeny = 2;

        public string Guid;
        public byte Mode;
        public int ClaimedByPlayerId;
        public string ItemType;
        public int Amount;
        public float Durability;
        public int Ammo;

        public void Serialize(NetWriter w)
        {
            w.Put(Guid ?? string.Empty);
            w.Put(Mode);
            w.Put(ClaimedByPlayerId);
            w.Put(ItemType ?? "");
            w.Put(Amount);
            w.Put(Durability);
            w.Put(Ammo);
        }

        public static DroppedItemPickupMessage Deserialize(NetReader r)
        {
            var msg = new DroppedItemPickupMessage
            {
                Guid = r.GetString(),
                Mode = r.GetByte(),
                ClaimedByPlayerId = r.GetInt(),
                ItemType = r.GetString(),
                Amount = r.GetInt(),
                Durability = r.GetFloat(),
                Ammo = r.GetInt()
            };
            return msg;
        }
    }

    public struct DeathBagSpawnMessage
    {
        public float PosX, PosY, PosZ;
        public bool InWater;
        public int ExpAmount;
        public int ItemCount;
        public string[] ItemTypes;
        public int[] ItemAmounts;
        public float[] ItemDurabilities;
        public int[] ItemAmmos;
        /// <summary>Stable ID. Empty only if the sender is broken.</summary>
        public string BagId;
        /// <summary>Per-entry recipe flag. ItemTypes stores recipeFor when true.</summary>
        public bool[] IsRecipe;
        /// <summary>Per-entry workbench ItemUpgrade names.</summary>
        public string[][] ItemUpgrades;
        /// <summary>Per-entry shouldBeActive (flashlight on).</summary>
        public bool[] ShouldBeActive;
        public float[] MountedLightCharges;
        public NightmareItemExtras[] NightmareExtras;
        /// <summary>Died inside a location: vanilla's map marker at the location's entrance (deathDrop_marker).</summary>
        public bool HasMarker;
        public float MarkerX, MarkerY, MarkerZ;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(InWater);
            w.Put(ExpAmount);
            int count = ItemTypes != null ? ItemTypes.Length : 0;
            w.Put(count);
            for (int i = 0; i < count; i++)
            {
                w.Put(ItemTypes[i] ?? "");
                w.Put(ItemAmounts != null && i < ItemAmounts.Length ? ItemAmounts[i] : 1);
                w.Put(ItemDurabilities != null && i < ItemDurabilities.Length ? ItemDurabilities[i] : 0f);
                w.Put(ItemAmmos != null && i < ItemAmmos.Length ? ItemAmmos[i] : 0);
            }
            w.Put(BagId ?? "");
            for (int i = 0; i < count; i++)
                w.Put(IsRecipe != null && i < IsRecipe.Length && IsRecipe[i]);
            DWMPHorde.Sync.InvItemUpgradeWire.WriteMany(w, ItemUpgrades, count);
            for (int i = 0; i < count; i++)
                w.Put(ShouldBeActive != null && i < ShouldBeActive.Length && ShouldBeActive[i]);
            w.Put(HasMarker);
            w.Put(MarkerX); w.Put(MarkerY); w.Put(MarkerZ);
            for (int i = 0; i < count; i++)
            {
                w.Put(MountedLightCharges != null && i < MountedLightCharges.Length ? MountedLightCharges[i] : -1f);
                (NightmareExtras != null && i < NightmareExtras.Length ? NightmareExtras[i] : default).Write(w);
            }
        }

        public static DeathBagSpawnMessage Deserialize(NetReader r)
        {
            var msg = new DeathBagSpawnMessage
            {
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                InWater = r.GetBool(),
                ExpAmount = r.GetInt()
            };
            int count = r.GetInt();
            if (count < 0 || count > 4096)
                throw new System.IO.InvalidDataException("DeathBagSpawn item count " + count);
            msg.ItemCount = count;
            msg.ItemTypes = new string[count];
            msg.ItemAmounts = new int[count];
            msg.ItemDurabilities = new float[count];
            msg.ItemAmmos = new int[count];
            for (int i = 0; i < count; i++)
            {
                msg.ItemTypes[i] = r.GetString();
                msg.ItemAmounts[i] = r.GetInt();
                msg.ItemDurabilities[i] = r.GetFloat();
                msg.ItemAmmos[i] = r.GetInt();
            }
            msg.BagId = r.GetString();
            msg.IsRecipe = new bool[count];
            for (int i = 0; i < count; i++)
                msg.IsRecipe[i] = r.GetBool();
            msg.ItemUpgrades = DWMPHorde.Sync.InvItemUpgradeWire.ReadMany(r, count);
            msg.ShouldBeActive = new bool[count];
            for (int i = 0; i < count; i++)
                msg.ShouldBeActive[i] = r.GetBool();
            msg.HasMarker = r.GetBool();
            msg.MarkerX = r.GetFloat();
            msg.MarkerY = r.GetFloat();
            msg.MarkerZ = r.GetFloat();
            msg.MountedLightCharges = new float[count];
            msg.NightmareExtras = new NightmareItemExtras[count];
            for (int i = 0; i < count; i++)
            {
                msg.MountedLightCharges[i] = r.GetFloat();
                msg.NightmareExtras[i] = NightmareItemExtras.Read(r);
            }
            return msg;
        }
    }

    public struct DeathBagLootedMessage
    {
        public float PosX, PosY, PosZ;
        /// <summary>Stable ID. Prefer it over position for destroy matching.</summary>
        public string BagId;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(BagId ?? "");
        }

        public static DeathBagLootedMessage Deserialize(NetReader r) => new DeathBagLootedMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            BagId = r.GetString()
        };
    }

    public struct LocationEnterMessage
    {
        public string LocationName;
        /// <summary>Network PlayerId of the player who entered (required for 3+ forward).</summary>
        public int PlayerId;

        public void Serialize(NetWriter w)
        {
            w.Put(LocationName ?? "");
            w.Put(PlayerId);
        }

        public static LocationEnterMessage Deserialize(NetReader r) => new LocationEnterMessage
        {
            LocationName = r.GetString(),
            PlayerId = r.GetInt()
        };
    }

    public struct LocationExitMessage
    {
        /// <summary>World position after leaving the outside location.</summary>
        public float PosX, PosY, PosZ;
        public int PlayerId;
        public bool NightmareReturn;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX);
            w.Put(PosY);
            w.Put(PosZ);
            w.Put(PlayerId);
            w.Put(NightmareReturn);
        }

        public static LocationExitMessage Deserialize(NetReader r) => new LocationExitMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            PlayerId = r.GetInt(),
            NightmareReturn = r.GetBool()
        };
    }

    /// <summary>
    /// Examinable.examine co-op (4.11).
    /// Action 0 = client→host request (run host examine + story triggers).
    /// Action 1 = host→all state (examined / description pool flags, and the pool line drawn).
    /// Action 2 = host→all, a pool line drawn by an examine the host could not re-run (deck only).
    /// </summary>
    public struct ExamineObjectMessage
    {
        public const byte ActionRequest = 0;
        public const byte ActionState = 1;
        public const byte ActionDraw = 2;

        public byte Action;
        public float PosX, PosY, PosZ;
        public string ObjectName;
        public bool Examined;
        public bool DisplayedDescriptionPool;
        /// <summary>
        /// The examine drew a line from a description pool (<c>Sync.DescriptionDeck</c>): the pool,
        /// the line, whether the draw refilled the empty pool first, and who drew it (the drawer
        /// skips the host's echo). Protocol 40.
        /// </summary>
        public bool HasDraw;
        public string DrawPool;
        public string DrawLine;
        public bool DrawRefreshed;
        public int DrawnBy;

        public void Serialize(NetWriter w)
        {
            w.Put(Action);
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(ObjectName ?? "");
            w.Put(Examined);
            w.Put(DisplayedDescriptionPool);
            w.Put(HasDraw);
            if (HasDraw)
            {
                w.Put(DrawPool ?? "");
                w.Put(DrawLine ?? "");
                w.Put(DrawRefreshed);
                w.Put(DrawnBy);
            }
        }

        public static ExamineObjectMessage Deserialize(NetReader r)
        {
            var msg = new ExamineObjectMessage
            {
                Action = r.GetByte(),
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                ObjectName = r.GetString(),
                Examined = r.GetBool(),
                DisplayedDescriptionPool = r.GetBool(),
                HasDraw = r.GetBool()
            };
            if (msg.HasDraw)
            {
                msg.DrawPool = r.GetString();
                msg.DrawLine = r.GetString();
                msg.DrawRefreshed = r.GetBool();
                msg.DrawnBy = r.GetInt();
            }
            return msg;
        }
    }

    /// <summary>
    /// Client→host: CustomCursorAction onActivate (dream bed Lie down → endDream GE).
    /// </summary>
    public struct ActivateCursorActionMessage
    {
        public float PosX, PosY, PosZ;
        public string ObjectName;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(ObjectName ?? "");
        }

        public static ActivateCursorActionMessage Deserialize(NetReader r) =>
            new ActivateCursorActionMessage
            {
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                ObjectName = r.GetString()
            };
    }

    /// <summary>
    /// Host→requesting client: run OutsideLocations.prepareLocation (spawn if needed + transport).
    /// </summary>
    public struct LocationTransportMessage
    {
        public string LocationName;
        public bool FromWorld;
        /// <summary>UniqueObjects key of the point inside the location to land on (a shortcut's exit); empty = the entrance.</summary>
        public string TargetKey;

        public void Serialize(NetWriter w)
        {
            w.Put(LocationName ?? "");
            w.Put(FromWorld);
            w.Put(TargetKey ?? "");
        }

        public static LocationTransportMessage Deserialize(NetReader r) =>
            new LocationTransportMessage
            {
                LocationName = r.GetString(),
                FromWorld = r.GetBool(),
                TargetKey = r.GetString()
            };
    }

    /// <summary>
    /// ChainParent absolute health/attached. Pos-keyed (rounded like traps).
    /// Optional MaxHealth trailer for late-join.
    /// </summary>
    public struct ChainStateMessage
    {
        public float PosX, PosY, PosZ;
        public float Health;
        /// <summary>1 = attached, 0 = detached.</summary>
        public byte Attached;
        public bool HasMaxHealth;
        public float MaxHealth;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(Health);
            w.Put(Attached);
            w.Put(HasMaxHealth);
            if (HasMaxHealth)
                w.Put(MaxHealth);
        }

        public static ChainStateMessage Deserialize(NetReader r)
        {
            var msg = new ChainStateMessage
            {
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                Health = r.GetFloat(),
                Attached = r.GetByte(),
                HasMaxHealth = r.GetBool()
            };
            if (msg.HasMaxHealth)
                msg.MaxHealth = r.GetFloat();
            return msg;
        }
    }

    /// <summary>
    /// ShadowArmor absolute health / destroyed. Pos-keyed (rounded like chains).
    /// </summary>
    public struct ShadowArmorStateMessage
    {
        public float PosX, PosY, PosZ;
        public float Health;
        public float MaxHealth;
        /// <summary>1 = destroyed (call die), 0 = alive with Health/MaxHealth.</summary>
        public byte Destroyed;
        /// <summary>
        /// The creature wearing the armor (its stable entity id), 0 for armor on a world object.
        /// A creature's armor moves with it: by position it was missed on every peer whose copy
        /// stood a little behind.
        /// </summary>
        public short EntityId;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(Health);
            w.Put(MaxHealth);
            w.Put(Destroyed);
            w.Put(EntityId);
        }

        public static ShadowArmorStateMessage Deserialize(NetReader r) =>
            new ShadowArmorStateMessage
            {
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                Health = r.GetFloat(),
                MaxHealth = r.GetFloat(),
                Destroyed = r.GetByte(),
                EntityId = r.GetShort()
            };
    }

    /// <summary>
    /// World Door / Window / Item Burn state. Pos-keyed (rounded like chains).
    /// Optional RemainingTime trailer when Burning != 0.
    /// </summary>
    public struct WorldBurnStateMessage
    {
        public const byte TargetDoor = 0;
        public const byte TargetWindow = 1;
        public const byte TargetItem = 2;

        public float PosX, PosY, PosZ;
        /// <summary>0 = Door, 1 = Window, 2 = Item.</summary>
        public byte TargetType;
        /// <summary>1 = burning (AddComponent Burn), 0 = stop / destroy Burn.</summary>
        public byte Burning;
        public bool HasRemainingTime;
        public float RemainingTime;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(TargetType);
            w.Put(Burning);
            w.Put(HasRemainingTime);
            if (HasRemainingTime)
                w.Put(RemainingTime);
        }

        public static WorldBurnStateMessage Deserialize(NetReader r)
        {
            var msg = new WorldBurnStateMessage
            {
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                TargetType = r.GetByte(),
                Burning = r.GetByte(),
                HasRemainingTime = r.GetBool()
            };
            if (msg.HasRemainingTime)
                msg.RemainingTime = r.GetFloat();
            return msg;
        }
    }
}
