namespace DWMPHorde.Networking
{
    public struct FriendlyFireMessage
    {
        public int Damage;
        public float AttackerPosX, AttackerPosY, AttackerPosZ;
        public bool CanCutInHalf;
        public int AttackerPlayerId;
        public int VictimPlayerId;
        /// <summary>Melee weapon status effects (<c>MeleeSensor.effects</c>) for the victim. Trailing count + effects; null = none.</summary>
        public SensorEffectWire[] Effects;
        /// <summary>Vanilla <c>canInterrupt</c> of the hit (a melee swing: only a fully charged one).</summary>
        public bool CanInterrupt;
        /// <summary>Vanilla <c>normalHit</c> of the hit (false for fire contact).</summary>
        public bool NormalHit;

        public void Serialize(NetWriter w)
        {
            w.Put(Damage);
            w.Put(AttackerPosX); w.Put(AttackerPosY); w.Put(AttackerPosZ);
            w.Put(CanCutInHalf);
            w.Put(AttackerPlayerId);
            w.Put(VictimPlayerId);
            SensorEffectWire.WriteList(w, Effects);
            w.Put(CanInterrupt);
            w.Put(NormalHit);
        }

        public static FriendlyFireMessage Deserialize(NetReader r)
        {
            var msg = new FriendlyFireMessage
            {
                Damage = r.GetInt(),
                AttackerPosX = r.GetFloat(),
                AttackerPosY = r.GetFloat(),
                AttackerPosZ = r.GetFloat(),
                CanCutInHalf = r.GetBool(),
                AttackerPlayerId = r.GetInt(),
                VictimPlayerId = r.GetInt()
            };
            msg.Effects = SensorEffectWire.ReadList(r);
            msg.CanInterrupt = r.GetBool();
            msg.NormalHit = r.GetBool();
            return msg;
        }
    }

    public struct BulletImpactMessage
    {
        public string PrefabName;
        public string PoolName;
        public float PosX, PosY, PosZ;
        public float RotX, RotY, RotZ;
        public float Scale;
        /// <summary>
        /// Gore tint (sprite color then material color, white = prefab default): a runtime
        /// recolor the sender applied (RN's red gore) is part of the effect and would
        /// otherwise stay behind on the machine that owns the vanilla spawn.
        /// Every sender sets all eight bytes explicitly.
        /// </summary>
        public byte TintSpriteR, TintSpriteG, TintSpriteB, TintSpriteA;
        public byte TintMaterialR, TintMaterialG, TintMaterialB, TintMaterialA;

        public void Serialize(NetWriter w)
        {
            w.Put(PrefabName ?? "");
            w.Put(PoolName ?? "");
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(RotX); w.Put(RotY); w.Put(RotZ);
            w.Put(Scale);
            w.Put(TintSpriteR); w.Put(TintSpriteG); w.Put(TintSpriteB); w.Put(TintSpriteA);
            w.Put(TintMaterialR); w.Put(TintMaterialG); w.Put(TintMaterialB); w.Put(TintMaterialA);
        }

        public static BulletImpactMessage Deserialize(NetReader r) => new BulletImpactMessage
        {
            PrefabName = r.GetString(),
            PoolName = r.GetString(),
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            RotX = r.GetFloat(),
            RotY = r.GetFloat(),
            RotZ = r.GetFloat(),
            Scale = r.GetFloat(),
            TintSpriteR = r.GetByte(),
            TintSpriteG = r.GetByte(),
            TintSpriteB = r.GetByte(),
            TintSpriteA = r.GetByte(),
            TintMaterialR = r.GetByte(),
            TintMaterialG = r.GetByte(),
            TintMaterialB = r.GetByte(),
            TintMaterialA = r.GetByte()
        };
    }

    public struct ThrowableSpawnMessage
    {
        public string ItemType;
        public float PosX, PosY, PosZ;
        public float AimY;
        public float Distance;
        public float VelX, VelY, VelZ;
        /// <summary>A flare: seconds since it was lit (FlareClock); -1 for anything else.</summary>
        public float FlareAge;
        /// <summary>
        /// Vanilla <see cref="ThrownItem.landTarget"/> after throwItem (valid when <see cref="HasLandTarget"/>).
        /// Peers use this so checkIfWantToLand / flyTime match the thrower's arc.
        /// </summary>
        public float LandX, LandY, LandZ;
        /// <summary>True when the Land* fields carry a real land target.</summary>
        public bool HasLandTarget;
        /// <summary>A weapon picked back up after the throw (vanilla recoverableAfterThrown): its wear and upgrades ride along.</summary>
        public bool Recoverable;
        public float Durability;
        public string[] Upgrades;
        /// <summary>Reoccurring Nightmare Nail Bomb fuse, already running before release.</summary>
        internal float? BombFuseRemaining;
        internal bool BombCookoff;
        internal uint ThrowId;
        internal bool ReboundEligible;
        internal bool KnifeInCombat;
        internal NightmareItemExtras RecoverableExtras;

        public void Serialize(NetWriter w)
        {
            w.Put(ItemType ?? "");
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(AimY);
            w.Put(Distance);
            w.Put(VelX); w.Put(VelY); w.Put(VelZ);
            w.Put(FlareAge);
            w.Put(HasLandTarget);
            w.Put(LandX); w.Put(LandY); w.Put(LandZ);
            w.Put(Recoverable);
            w.Put(Durability);
            DWMPHorde.Sync.InvItemUpgradeWire.Write(w, Upgrades);
            w.Put(BombCookoff);
            w.Put(BombFuseRemaining.HasValue);
            if (BombFuseRemaining.HasValue)
                w.Put(BombFuseRemaining.Value);
            w.Put(ThrowId);
            if (ThrowId != 0)
            {
                w.Put(ReboundEligible);
                w.Put(KnifeInCombat);
            }
            if (Recoverable)
                RecoverableExtras.Write(w);
        }

        public static ThrowableSpawnMessage Deserialize(NetReader r)
        {
            var msg = new ThrowableSpawnMessage
            {
                ItemType = r.GetString(),
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                AimY = r.GetFloat(),
                Distance = r.GetFloat(),
                VelX = r.GetFloat(),
                VelY = r.GetFloat(),
                VelZ = r.GetFloat()
            };
            msg.FlareAge = r.GetFloat();
            msg.HasLandTarget = r.GetBool();
            msg.LandX = r.GetFloat();
            msg.LandY = r.GetFloat();
            msg.LandZ = r.GetFloat();
            msg.Recoverable = r.GetBool();
            msg.Durability = r.GetFloat();
            msg.Upgrades = DWMPHorde.Sync.InvItemUpgradeWire.Read(r);
            msg.BombCookoff = r.GetBool();
            if (r.GetBool())
                msg.BombFuseRemaining = r.GetFloat();
            msg.ThrowId = r.GetUInt();
            if (msg.ThrowId != 0)
            {
                msg.ReboundEligible = r.GetBool();
                msg.KnifeInCombat = r.GetBool();
            }
            if (msg.Recoverable)
                msg.RecoverableExtras = NightmareItemExtras.Read(r);
            return msg;
        }
    }

    internal struct ThrowableLandMessage
    {
        internal uint ThrowId;
        internal int OwnerId;
        internal float X, Y, Z, Yaw, BurnRadius, GasolineScale;
        internal byte GasolineCount;
        internal bool Water, SwamperGas, Destroyed, Stick, Rebound;
        internal int GrantRecipient;
        internal string ImpactItem;
        internal string CollideSound, ExplosionPrefab, ExplosionSound;

        internal void Serialize(NetWriter w)
        {
            w.Put(ThrowId); w.Put(OwnerId);
            w.Put(X); w.Put(Y); w.Put(Z); w.Put(Yaw);
            w.Put(BurnRadius); w.Put(GasolineScale); w.Put(GasolineCount);
            w.Put(Water); w.Put(SwamperGas); w.Put(Destroyed); w.Put(Stick); w.Put(Rebound);
            w.Put(GrantRecipient);
            if (GrantRecipient > 0)
                w.Put(ImpactItem ?? "");
            w.Put(CollideSound ?? ""); w.Put(ExplosionPrefab ?? ""); w.Put(ExplosionSound ?? "");
        }

        internal static ThrowableLandMessage Deserialize(NetReader r)
        {
            var msg = new ThrowableLandMessage
            {
                ThrowId = r.GetUInt(), OwnerId = r.GetInt(),
                X = r.GetFloat(), Y = r.GetFloat(), Z = r.GetFloat(), Yaw = r.GetFloat(),
                BurnRadius = r.GetFloat(), GasolineScale = r.GetFloat(), GasolineCount = r.GetByte(),
                Water = r.GetBool(), SwamperGas = r.GetBool(), Destroyed = r.GetBool(), Stick = r.GetBool(), Rebound = r.GetBool(),
                GrantRecipient = r.GetInt()
            };
            msg.ImpactItem = msg.GrantRecipient > 0 ? r.GetString() : null;
            msg.CollideSound = r.GetString();
            msg.ExplosionPrefab = r.GetString();
            msg.ExplosionSound = r.GetString();
            return msg;
        }
    }

    public struct ExplosionTriggerMessage
    {
        public float PosX, PosY, PosZ;
        public string ObjectName;
        public bool Flaming;
        public string PrefabName;
        public string SoundId;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(ObjectName ?? "");
            w.Put(Flaming);
            w.Put(PrefabName ?? "");
            w.Put(SoundId ?? "");
        }

        public static ExplosionTriggerMessage Deserialize(NetReader r) => new ExplosionTriggerMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            ObjectName = r.GetString(),
            Flaming = r.GetBool(),
            PrefabName = r.GetString(),
            SoundId = r.GetString()
        };
    }

    public struct MeleeWorldHitMessage
    {
        public byte TargetType;
        public float PosX, PosY, PosZ;
        public float AttackerPosX, AttackerPosY, AttackerPosZ;
        public int Damage;
        /// <summary>An item struck: its furniture save id (0: none) and name, found by them when its spot is empty here.</summary>
        public int SaveId;
        public string Name;

        public void Serialize(NetWriter w)
        {
            w.Put(TargetType);
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(AttackerPosX); w.Put(AttackerPosY); w.Put(AttackerPosZ);
            w.Put(Damage);
            w.Put(SaveId);
            w.Put(Name ?? "");
        }

        public static MeleeWorldHitMessage Deserialize(NetReader r) => new MeleeWorldHitMessage
        {
            TargetType = r.GetByte(),
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            AttackerPosX = r.GetFloat(),
            AttackerPosY = r.GetFloat(),
            AttackerPosZ = r.GetFloat(),
            Damage = r.GetInt(),
            SaveId = r.GetInt(),
            Name = r.GetString()
        };
    }
    /// <summary>
    /// Host→clients: one host enemy attack frame (vanilla <c>Character.melee</c>,
    /// <c>rangedAttack</c> or <c>spawnProjectile</c>). Each client re-creates the attack on
    /// its own copy of the enemy, and only that client's own player can be hit by it
    /// ("defender decides"); the host copy no longer hits remote-player stand-ins.
    /// </summary>
    public struct EnemyAttackMessage
    {
        /// <summary>Melee sensor; <see cref="Name"/> is the prefab name in the "Sensors" pool.</summary>
        public const byte KindMelee = 0;
        /// <summary>Ranged <c>SensorType</c>; <see cref="Name"/> is the <c>SensorType.name</c>.</summary>
        public const byte KindRangedSensor = 1;
        /// <summary>Activity projectile; <see cref="Name"/> is the pooled prefab name.</summary>
        public const byte KindPooledProjectile = 2;

        public short EntityId;
        public byte Kind;
        public string Name;
        /// <summary>Host session clock when the attack fired (same clock as <see cref="EntityStateMessage.HostTime"/>).</summary>
        public float HostTime;
        /// <summary>Host position of the attacker (melee) or of the projectile spawn (ranged).</summary>
        public float PosX, PosY, PosZ;
        /// <summary>Melee: attacker yaw. Ranged: projectile yaw, accuracy roll included.</summary>
        public float RotY;
        /// <summary>Final damage, the attacker's strength modifier already applied for melee.</summary>
        public float Damage;
        /// <summary>Host attack clip and frame at the attack moment (presentation).</summary>
        public string Clip;
        public short ClipFrame;
        /// <summary>Ranged ThrownItem flight; the fields below are written only when true.</summary>
        public bool Thrown;
        public float VelX, VelY, VelZ;
        public float LandX, LandY, LandZ;
        public float FlyTime;
        public float Drag;
        public uint ThrowId;

        public void Serialize(NetWriter w)
        {
            w.Put(EntityId);
            w.Put(Kind);
            w.Put(Name ?? "");
            w.Put(HostTime);
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(RotY);
            w.Put(Damage);
            w.Put(Clip ?? "");
            w.Put(ClipFrame);
            w.Put(Thrown);
            if (Thrown)
            {
                w.Put(VelX); w.Put(VelY); w.Put(VelZ);
                w.Put(LandX); w.Put(LandY); w.Put(LandZ);
                w.Put(FlyTime);
                w.Put(Drag);
                w.Put(ThrowId);
            }
        }

        public static EnemyAttackMessage Deserialize(NetReader r)
        {
            var m = new EnemyAttackMessage
            {
                EntityId = r.GetShort(),
                Kind = r.GetByte(),
                Name = r.GetString(),
                HostTime = r.GetFloat(),
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                RotY = r.GetFloat(),
                Damage = r.GetFloat(),
                Clip = r.GetString(),
                ClipFrame = r.GetShort(),
                Thrown = r.GetBool()
            };
            if (m.Thrown)
            {
                m.VelX = r.GetFloat(); m.VelY = r.GetFloat(); m.VelZ = r.GetFloat();
                m.LandX = r.GetFloat(); m.LandY = r.GetFloat(); m.LandZ = r.GetFloat();
                m.FlyTime = r.GetFloat();
                m.Drag = r.GetFloat();
                m.ThrowId = r.GetUInt();
            }
            return m;
        }
    }

    /// <summary>
    /// Client→host: this client's own player was hit by an enemy attack it re-created from
    /// <see cref="EnemyAttackMessage"/>. The damage is already applied on the client; the
    /// host only shows the hit (sound, blood) on that player's stand-in for everyone else.
    /// </summary>
    public struct EnemyHitConfirmMessage
    {
        public short EntityId;
        public byte Kind;
        public int Damage;
        public float HitX, HitY, HitZ;

        public void Serialize(NetWriter w)
        {
            w.Put(EntityId);
            w.Put(Kind);
            w.Put(Damage);
            w.Put(HitX); w.Put(HitY); w.Put(HitZ);
        }

        public static EnemyHitConfirmMessage Deserialize(NetReader r) => new EnemyHitConfirmMessage
        {
            EntityId = r.GetShort(),
            Kind = r.GetByte(),
            Damage = r.GetInt(),
            HitX = r.GetFloat(),
            HitY = r.GetFloat(),
            HitZ = r.GetFloat()
        };
    }
}
