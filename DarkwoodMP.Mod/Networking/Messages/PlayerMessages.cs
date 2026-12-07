using UnityEngine;

namespace DWMPHorde.Networking
{
    public struct HandshakeMessage
    {
        public int ProtocolVersion;
        public short PlayerId;
        /// <summary>
        /// Client→host: true after join-pipeline offline load (or any reconnect already in chapter).
        /// Host skips world share and only arms late-join bulk (phase 3 co-op connect).
        /// </summary>
        public bool AlreadyInWorld;
        /// <summary>
        /// Host→client: host's stable player id (may be ≠1 after host-grant migration).
        /// Client→host: unused (0).
        /// </summary>
        public short HostPlayerId;
        /// <summary>
        /// Client→host: install-scoped LAN StableClientKey (empty on host→client).
        /// </summary>
        public string StableClientKey;
        /// <summary>
        /// Client→host: CampaignId of the world the client currently has loaded (empty when the
        /// client has no co-op campaign identity). Host compares it to its own before trusting
        /// <see cref="AlreadyInWorld"/>.
        /// </summary>
        public string CampaignId;
        /// <summary>Client→host: chapter of the world the client currently has loaded (0 = unknown).</summary>
        public int ChapterId;
        /// <summary>
        /// Client→host over Steam: the connection key (host password). LAN joins prove it in the
        /// LiteNetLib connection request instead; Steam has no such step, so the host checks it here.
        /// Empty on LAN and host→client.
        /// </summary>
        public string ConnectionKey;
        /// <summary>
        /// Client→host: the chapter world this client has loaded was generated here, not received
        /// from the host (a chapter start shares the empty chapter save, and each machine's vanilla
        /// load then builds its own random map). The host re-shares its world.
        /// </summary>
        public bool WorldGeneratedLocally;
        /// <summary>
        /// The sender's YokWare version (<see cref="PluginInfo.Version"/>, always written), so a
        /// version mismatch can name both versions. Empty from an older build that did not send it.
        /// </summary>
        public string ModVersion;
        internal GameEdition Edition;

        public void Serialize(NetWriter writer)
        {
            writer.Put(ProtocolVersion);
            writer.Put(PlayerId);
            writer.Put(AlreadyInWorld);
            writer.Put(HostPlayerId);
            writer.Put(StableClientKey ?? string.Empty);
            writer.Put(CampaignId ?? string.Empty);
            writer.Put(ChapterId);
            writer.Put(ConnectionKey ?? string.Empty);
            writer.Put(WorldGeneratedLocally);
            writer.Put(PluginInfo.Version);
            writer.Put((byte)Edition);
        }

        public static HandshakeMessage Deserialize(NetReader reader)
        {
            var msg = new HandshakeMessage
            {
                ProtocolVersion = reader.GetInt(),
                PlayerId = reader.GetShort(),
            };
            // The handshake is how a peer on another protocol is told so: everything after
            // ProtocolVersion is read tolerantly, so any older or newer layout still parses far
            // enough for HandleHandshake to reject it with a clear mismatch instead of a malformed
            // packet drop.
            if (reader.AvailableBytes >= 1)
                msg.AlreadyInWorld = reader.GetBool();
            if (reader.AvailableBytes >= 2)
                msg.HostPlayerId = reader.GetShort();
            // Length-prefixed string needs at least 2 bytes for the ushort length.
            if (reader.AvailableBytes >= 2)
                msg.StableClientKey = reader.GetString();
            if (reader.AvailableBytes >= 2)
                msg.CampaignId = reader.GetString();
            if (reader.AvailableBytes >= 4)
                msg.ChapterId = reader.GetInt();
            if (reader.AvailableBytes >= 2)
                msg.ConnectionKey = reader.GetString();
            if (reader.AvailableBytes >= 1)
                msg.WorldGeneratedLocally = reader.GetBool();
            if (reader.AvailableBytes >= 2)
                msg.ModVersion = reader.GetString();
            if (reader.AvailableBytes >= 1)
                msg.Edition = (GameEdition)reader.GetByte();
            return msg;
        }
    }

    public struct WorldSessionMessage
    {
        public string SaveSlotName;
        public int WorldSeed;
        public int ChapterId;
        public int DayIndex;
        public string BigLocationName;

        public void Serialize(NetWriter writer)
        {
            writer.Put(SaveSlotName ?? string.Empty);
            writer.Put(WorldSeed);
            writer.Put(ChapterId);
            writer.Put(DayIndex);
            writer.Put(BigLocationName ?? string.Empty);
        }

        public static WorldSessionMessage Deserialize(NetReader reader)
        {
            return new WorldSessionMessage
            {
                SaveSlotName = reader.GetString(),
                WorldSeed = reader.GetInt(),
                ChapterId = reader.GetInt(),
                DayIndex = reader.GetInt(),
                BigLocationName = reader.GetString()
            };
        }
    }

    /// <summary>The walkie byte of <see cref="PlayerStateMessage.WalkieState"/>.</summary>
    public static class WalkieStates
    {
        public const byte None = 0;
        /// <summary>Carried but switched off, or its battery is flat.</summary>
        public const byte Off = 1;
        public const byte Pocket = 2;
        public const byte Hand = 3;
        private const byte PowerMask = 3;
        /// <summary>The carrier is underground (a radio barely gets through).</summary>
        public const byte Underground = 4;

        public static byte Make(byte power, bool underground) => (byte)(power | (underground ? Underground : 0));
        public static byte Power(byte state) => (byte)(state & PowerMask);
        /// <summary>The radio is on and has charge: it receives and can play out loud.</summary>
        public static bool Live(byte state) => Power(state) >= Pocket;
        public static bool InHand(byte state) => Power(state) == Hand;
        public static bool IsUnderground(byte state) => (state & Underground) != 0;
    }

    public struct PlayerStateMessage
    {
        public int PlayerId;
        /// <summary>Monotonic per-sender sequence for unreliable state ordering.</summary>
        public uint Sequence;
        public float PosX, PosY, PosZ;
        public float VelX, VelZ;
        public byte LocomotionState;
        public bool FlipX;
        public bool Running;
        public short LegFacingY;
        public bool ReverseLegs;
        public short TorsoFacingY;
        public string TorsoClip;
        public string LegsClip;
        public bool InBearTrap;
        public bool HasLightProtection;
        /// <summary>Optional trailer for the per-player NightShadows effect.</summary>
        public bool HasNightShadows;
        public bool AfterNightActive;
        /// <summary>
        /// Sender is in the open world, where vanilla would run its clock: not inside an
        /// outside location, not dreaming, not loading or in the opening movie. Trailer.
        /// </summary>
        public bool InOpenWorld;
        /// <summary>Sender is in the village and sees a villager (or stands close to one). Trailer.</summary>
        public bool SeesVillager;
        /// <summary>
        /// Sender is aiming (vanilla <c>Player.aiming</c>): its walking steps alert nobody and play
        /// at half volume. Trailer.
        /// </summary>
        public bool Aiming;
        /// <summary>
        /// Sender is in a freeze vanilla puts on its own player (dying, dead until morning, the
        /// Wolf's trap): it does not keep the shared clock running. Trailer.
        /// </summary>
        public bool ClockHeld;
        /// <summary>
        /// Sender's walkie-talkie (<see cref="WalkieStates"/>): none, off or flat, on in a pocket,
        /// on in hand; plus whether the sender is underground. A transmission plays from a radio
        /// that is on for players nearby. Trailer.
        /// </summary>
        public byte WalkieState;
        /// <summary>Player-worn ShadowArmor health (0 = none). Trailer.</summary>
        public float ShadowArmorHealth;
        /// <summary>Reoccurring Nightmare per-player combat/gear flags. Trailer.</summary>
        public byte NightmareFlags;
        public short CurrentFrame;

        public const byte NightmareFlagBlastSweater = 1;
        public const byte NightmareFlagFlameBetterMaterials = 2;
        public const byte NightmareFlagDoubleEdgeShovel = 4;
        public const byte NightmareFlagSilencedFirearm = 8;
        public const byte NightmareFlagBeatBoth = 16;
        public const byte NightmareFlagHealthUpgrade = 32;
        public const byte NightmareFlagStaminaUpgrade = 64;
        public const byte NightmareFlagFreeBagSlot = 128;

        // Continuous light state uses a conditional LightFlags payload.
        // bit0 Flare/Match held | bit1 Flashlight | bit2 FlareParams | bit3 FlashParams | bit4 ItemType
        // bit5 MatchKind (held is match not flare) | bit6 Remain01 present | bit7 FlashAim present
        public const byte LightFlagFlare = 1;
        public const byte LightFlagFlashlight = 2;
        public const byte LightFlagFlareParams = 4;
        public const byte LightFlagFlashParams = 8;
        public const byte LightFlagFlareItemType = 16;
        public const byte LightFlagMatch = 32;
        public const byte LightFlagRemain = 64;
        public const byte LightFlagFlashAim = 128;

        public byte LightFlags;
        public bool FlareActive;
        public bool FlashlightActive;
        public bool MatchActive;
        public bool FlareHasParams;
        public bool FlashHasParams;
        public bool FlareHasItemType;

        public float FlareLocalX, FlareLocalY, FlareLocalZ;
        public float FlareRadius;
        public float FlareIntensity;
        public float FlareColorR, FlareColorG, FlareColorB;
        public string FlareItemType;
        /// <summary>0–255 remaining life for flare/match; only valid when LightFlagRemain set.</summary>
        public byte HeldLightRemain01;

        public float FlashRadius;
        public float FlashIntensity;
        public float FlashColorR, FlashColorG, FlashColorB;
        /// <summary>Flashlight cone yaw degrees (0–360); valid when LightFlagFlashAim set.</summary>
        public short FlashAimY;

        /// <summary>Trap instance this player occupies (0 = none). Trailer after AfterNightActive.</summary>
        public int TrapNetId;

        public void Serialize(NetWriter writer)
        {
            writer.Put(PlayerId);
            writer.Put(Sequence);
            writer.Put(PosX); writer.Put(PosY); writer.Put(PosZ);
            writer.Put(VelX); writer.Put(VelZ);
            writer.Put(LocomotionState);
            writer.Put(FlipX);
            writer.Put(Running);
            writer.Put(LegFacingY);
            writer.Put(ReverseLegs);
            writer.Put(TorsoFacingY);
            writer.Put(TorsoClip);
            writer.Put(LegsClip);
            writer.Put(CurrentFrame);
            writer.Put(InBearTrap);
            writer.Put(HasLightProtection);
            writer.Put(LightFlags);
            if ((LightFlags & LightFlagFlare) != 0)
            {
                writer.Put(FlareLocalX); writer.Put(FlareLocalY); writer.Put(FlareLocalZ);
                if ((LightFlags & LightFlagFlareParams) != 0)
                {
                    writer.Put(FlareRadius);
                    writer.Put(FlareIntensity);
                    writer.Put(FlareColorR); writer.Put(FlareColorG); writer.Put(FlareColorB);
                }
                if ((LightFlags & LightFlagFlareItemType) != 0)
                    writer.Put(FlareItemType ?? string.Empty);
            }
            if ((LightFlags & LightFlagFlashlight) != 0)
            {
                if ((LightFlags & LightFlagFlashParams) != 0)
                {
                    writer.Put(FlashRadius);
                    writer.Put(FlashIntensity);
                    writer.Put(FlashColorR); writer.Put(FlashColorG); writer.Put(FlashColorB);
                }
            }
            writer.Put(AfterNightActive);
            // Optional trailing fields: trap, light lifetime, flash aim, and NightShadows.
            writer.Put(TrapNetId);
            writer.Put(HeldLightRemain01);
            writer.Put(FlashAimY);
            writer.Put(HasNightShadows);
            writer.Put(InOpenWorld);
            writer.Put(SeesVillager);
            writer.Put(Aiming);
            writer.Put(ClockHeld);
            writer.Put(WalkieState);
            writer.Put(ShadowArmorHealth);
            writer.Put(NightmareFlags);
        }

        public static PlayerStateMessage Deserialize(NetReader reader)
        {
            var msg = new PlayerStateMessage
            {
                PlayerId = reader.GetInt(),
                Sequence = reader.GetUInt(),
                PosX = reader.GetFloat(),
                PosY = reader.GetFloat(),
                PosZ = reader.GetFloat(),
                VelX = reader.GetFloat(),
                VelZ = reader.GetFloat(),
                LocomotionState = reader.GetByte(),
                FlipX = reader.GetBool(),
                Running = reader.GetBool(),
                LegFacingY = reader.GetShort(),
                ReverseLegs = reader.GetBool(),
                TorsoFacingY = reader.GetShort(),
                TorsoClip = reader.GetClipString(),
                LegsClip = reader.GetClipString(),
                CurrentFrame = reader.GetShort(),
                InBearTrap = reader.GetBool(),
                HasLightProtection = reader.GetBool(),
                LightFlags = reader.GetByte()
            };

            msg.FlareActive = (msg.LightFlags & LightFlagFlare) != 0
                && (msg.LightFlags & LightFlagMatch) == 0;
            msg.MatchActive = (msg.LightFlags & LightFlagFlare) != 0
                && (msg.LightFlags & LightFlagMatch) != 0;
            msg.FlashlightActive = (msg.LightFlags & LightFlagFlashlight) != 0;
            msg.FlareHasParams = (msg.LightFlags & LightFlagFlareParams) != 0;
            msg.FlashHasParams = (msg.LightFlags & LightFlagFlashParams) != 0;
            msg.FlareHasItemType = (msg.LightFlags & LightFlagFlareItemType) != 0;

            if ((msg.LightFlags & LightFlagFlare) != 0)
            {
                msg.FlareLocalX = reader.GetFloat();
                msg.FlareLocalY = reader.GetFloat();
                msg.FlareLocalZ = reader.GetFloat();
                if (msg.FlareHasParams)
                {
                    msg.FlareRadius = reader.GetFloat();
                    msg.FlareIntensity = reader.GetFloat();
                    msg.FlareColorR = reader.GetFloat();
                    msg.FlareColorG = reader.GetFloat();
                    msg.FlareColorB = reader.GetFloat();
                }
                if (msg.FlareHasItemType)
                    msg.FlareItemType = reader.GetClipString();
            }
            if (msg.FlashlightActive && msg.FlashHasParams)
            {
                msg.FlashRadius = reader.GetFloat();
                msg.FlashIntensity = reader.GetFloat();
                msg.FlashColorR = reader.GetFloat();
                msg.FlashColorG = reader.GetFloat();
                msg.FlashColorB = reader.GetFloat();
            }

            msg.AfterNightActive = reader.GetBool();
            msg.TrapNetId = reader.GetInt();
            msg.HeldLightRemain01 = reader.GetByte();
            msg.FlashAimY = reader.GetShort();
            msg.HasNightShadows = reader.GetBool();
            msg.InOpenWorld = reader.GetBool();
            msg.SeesVillager = reader.GetBool();
            msg.Aiming = reader.GetBool();
            msg.ClockHeld = reader.GetBool();
            msg.WalkieState = reader.GetByte();
            msg.ShadowArmorHealth = reader.GetFloat();
            msg.NightmareFlags = reader.GetByte();
            return msg;
        }
    }

    public struct PlayerAttackMessage
    {
        public short TargetNameHash;
        public int Damage;
        public float AttackerPosX, AttackerPosY, AttackerPosZ;
        public string TargetName;
        public float TargetPosX, TargetPosY, TargetPosZ;
        public bool CanCutInHalf;
        /// <summary>Melee weapon status effects (<c>MeleeSensor.effects</c>) for the host to apply to the target. Trailing count + effects; null = none.</summary>
        public SensorEffectWire[] Effects;
        /// <summary>Melee sensor hit: the host applies the short melee range (false = ranged).</summary>
        public bool IsMelee;
        /// <summary>Vanilla <c>canInterrupt</c>: the hit roll / stagger. A melee swing has it only when fully charged.</summary>
        public bool CanInterrupt;
        /// <summary>Vanilla <c>normalHit</c> (false for fire contact: no blood, no hit sound, no wake).</summary>
        public bool NormalHit;
        /// <summary>Reoccurring Nightmare uses the attacker's weapon and upgrades for hit effects.</summary>
        public string WeaponType;
        public string[] WeaponUpgrades;
        internal byte NightmareAttackFlags;
        public uint MeleeSwingId;
        public bool FlamingContact;
        public byte ContactLayer;
        public float ContactDurability;

        public void Serialize(NetWriter w)
        {
            w.Put(TargetNameHash);
            w.Put(Damage);
            w.Put(AttackerPosX); w.Put(AttackerPosY); w.Put(AttackerPosZ);
            w.Put(TargetName ?? "");
            w.Put(TargetPosX); w.Put(TargetPosY); w.Put(TargetPosZ);
            w.Put(CanCutInHalf);
            SensorEffectWire.WriteList(w, Effects);
            w.Put(IsMelee);
            w.Put(CanInterrupt);
            w.Put(NormalHit);
            w.Put(WeaponType ?? "");
            Sync.InvItemUpgradeWire.Write(w, WeaponUpgrades);
            w.Put(NightmareAttackFlags);
            w.Put(MeleeSwingId);
            w.Put(FlamingContact);
            w.Put(ContactLayer);
            w.Put(ContactDurability);
        }

        public static PlayerAttackMessage Deserialize(NetReader r)
        {
            var msg = new PlayerAttackMessage
            {
                TargetNameHash = r.GetShort(),
                Damage = r.GetInt(),
                AttackerPosX = r.GetFloat(),
                AttackerPosY = r.GetFloat(),
                AttackerPosZ = r.GetFloat(),
                TargetName = r.GetString(),
                TargetPosX = r.GetFloat(),
                TargetPosY = r.GetFloat(),
                TargetPosZ = r.GetFloat(),
                CanCutInHalf = r.GetBool()
            };
            msg.Effects = SensorEffectWire.ReadList(r);
            msg.IsMelee = r.GetBool();
            msg.CanInterrupt = r.GetBool();
            msg.NormalHit = r.GetBool();
            msg.WeaponType = r.GetString();
            msg.WeaponUpgrades = Sync.InvItemUpgradeWire.Read(r);
            msg.NightmareAttackFlags = r.GetByte();
            msg.MeleeSwingId = r.GetUInt();
            msg.FlamingContact = r.GetBool();
            msg.ContactLayer = r.GetByte();
            msg.ContactDurability = r.GetFloat();
            return msg;
        }
    }

    public struct DamagePlayerMessage
    {
        public int Damage;
        public float AttackerPosX, AttackerPosY, AttackerPosZ;
        public bool CanCutInHalf;
        public bool ShowRedScreen;
        /// <summary>Vanilla <c>normalHit</c>. False for AoE ticks (no armor). Optional wire trailer.</summary>
        public bool NormalHit;
        /// <summary>Vanilla <c>canInterrupt</c>. Optional wire trailer; default true.</summary>
        public bool CanInterrupt;
        /// <summary>A shadow sensor (<c>MeleeSensor.shadowSensor</c>): the victim takes vanilla <c>getHitByShadow</c> (flat, no armor, no interrupt).</summary>
        public bool ShadowHit;
        /// <summary>Melee weapon status effects (<c>MeleeSensor.effects</c>) the victim's own client applies. Trailing count + effects; null = none.</summary>
        public SensorEffectWire[] Effects;

        public void Serialize(NetWriter w)
        {
            w.Put(Damage);
            w.Put(AttackerPosX); w.Put(AttackerPosY); w.Put(AttackerPosZ);
            w.Put(CanCutInHalf);
            w.Put(ShowRedScreen);
            w.Put(NormalHit);
            w.Put(CanInterrupt);
            w.Put(ShadowHit);
            SensorEffectWire.WriteList(w, Effects);
        }

        public static DamagePlayerMessage Deserialize(NetReader r)
        {
            var msg = new DamagePlayerMessage
            {
                Damage = r.GetInt(),
                AttackerPosX = r.GetFloat(),
                AttackerPosY = r.GetFloat(),
                AttackerPosZ = r.GetFloat(),
                CanCutInHalf = r.GetBool(),
                ShowRedScreen = r.GetBool(),
                NormalHit = r.GetBool(),
                CanInterrupt = r.GetBool(),
                ShadowHit = r.GetBool()
            };
            msg.Effects = SensorEffectWire.ReadList(r);
            return msg;
        }
    }

    public struct PlayerDiedMessage
    {
        public float PosX, PosY, PosZ;
        public bool IsNight;
        public bool HasDropBag;
        /// <summary>
        /// Vanilla would have ended this peer's run (nightmare, or hard on the last
        /// life). The mod rewrites it to a shared death; a night party wipe made
        /// only of such deaths is a coordinated game over.
        /// </summary>
        public bool PermadeathEligible;
        /// <summary>
        /// Where the dying player gets up again (its home hideout's spawn; none: no home). The
        /// host clears that hideout for a day death, not its own. Protocol 46.
        /// </summary>
        public bool HasHome;
        public float HomeX, HomeY, HomeZ;

        public void Serialize(NetWriter w)
        {
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(IsNight);
            w.Put(HasDropBag);
            w.Put(PermadeathEligible);
            w.Put(HasHome);
            w.Put(HomeX); w.Put(HomeY); w.Put(HomeZ);
        }
        public static PlayerDiedMessage Deserialize(NetReader r) => new PlayerDiedMessage
        {
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            IsNight = r.GetBool(),
            HasDropBag = r.GetBool(),
            PermadeathEligible = r.GetBool(),
            HasHome = r.GetBool(),
            HomeX = r.GetFloat(), HomeY = r.GetFloat(), HomeZ = r.GetFloat()
        };
    }

    /// <summary>
    /// Host→clients: the shared life pool value and whether it drives deaths.
    /// Broadcast on every pool change and to each joiner with the late-join bulk.
    /// </summary>
    public struct SharedLivesStateMessage
    {
        public int Pool;
        public bool Active;
        public int BaseLives;
        public int ScaledPartyCount;

        public void Serialize(NetWriter w)
        {
            w.Put(Pool);
            w.Put(Active);
            w.Put(BaseLives);
            w.Put(ScaledPartyCount);
        }
        public static SharedLivesStateMessage Deserialize(NetReader r) => new SharedLivesStateMessage
        {
            Pool = r.GetInt(),
            Active = r.GetBool(),
            BaseLives = r.GetInt(),
            ScaledPartyCount = r.GetInt()
        };
    }

    /// <summary>Client→host: this peer consumed a life-granting item (host adds the life).</summary>
    public struct LifeItemUsedMessage
    {
        public void Serialize(NetWriter w)
        {
        }
        public static LifeItemUsedMessage Deserialize(NetReader r) => new LifeItemUsedMessage();
    }

    public struct PlayerSoundMessage
    {
        public float Range;
        public bool DangerousSound;
        public float Volume;
        public bool Gunshot;
        public string FirearmType;
        public bool Silenced;

        public void Serialize(NetWriter w)
        {
            w.Put(Range);
            w.Put(DangerousSound);
            w.Put(Volume);
            w.Put(Gunshot);
            if (Gunshot)
            {
                w.Put(FirearmType ?? "");
                w.Put(Silenced);
            }
        }

        public static PlayerSoundMessage Deserialize(NetReader r)
        {
            var msg = new PlayerSoundMessage
            {
                Range = r.GetFloat(),
                DangerousSound = r.GetBool(),
                Volume = r.GetFloat(),
                Gunshot = r.GetBool()
            };
            if (msg.Gunshot)
            {
                msg.FirearmType = r.GetString();
                msg.Silenced = r.GetBool();
            }
            return msg;
        }
    }

    public struct PlayerScareMessage
    {
        public float Range;
        /// <summary>The scary-face skill (vanilla <c>PlayerSkill.activate</c>), not an aim scare.</summary>
        public bool ScaryFace;
        /// <summary>Host relay of a scary face: who cast it (0 on a client's own send).</summary>
        public short CasterId;

        public void Serialize(NetWriter w)
        {
            w.Put(Range);
            w.Put(ScaryFace);
            w.Put(CasterId);
        }

        public static PlayerScareMessage Deserialize(NetReader r) => new PlayerScareMessage
        {
            Range = r.GetFloat(),
            ScaryFace = r.GetBool(),
            CasterId = r.GetShort()
        };
    }

    public struct PlayerEffectSyncMessage
    {
        public byte Flags;

        public bool HasShadowWard
        {
            get => (Flags & 1) != 0;
            set => Flags = (byte)((Flags & ~1) | (value ? 1 : 0));
        }
        public bool HasForestSpiritWard
        {
            get => (Flags & 2) != 0;
            set => Flags = (byte)((Flags & ~2) | (value ? 2 : 0));
        }
        public bool FriendOfTheForest
        {
            get => (Flags & 4) != 0;
            set => Flags = (byte)((Flags & ~4) | (value ? 4 : 0));
        }
        public bool EnemyOfTheForest
        {
            get => (Flags & 8) != 0;
            set => Flags = (byte)((Flags & ~8) | (value ? 8 : 0));
        }
        public bool Invisible
        {
            get => (Flags & 16) != 0;
            set => Flags = (byte)((Flags & ~16) | (value ? 16 : 0));
        }
        public bool IgnoreMe
        {
            get => (Flags & 32) != 0;
            set => Flags = (byte)((Flags & ~32) | (value ? 32 : 0));
        }
        /// <summary>Visual/AI hint: local player is poisoned (4.10).</summary>
        public bool Poisoned
        {
            get => (Flags & 64) != 0;
            set => Flags = (byte)((Flags & ~64) | (value ? 64 : 0));
        }
        /// <summary>Visual/AI hint: local player is bleeding (4.10).</summary>
        public bool Bleeding
        {
            get => (Flags & 128) != 0;
            set => Flags = (byte)((Flags & ~128) | (value ? 128 : 0));
        }

        public byte Flags2;

        /// <summary>The player is on fire (a Burn component): joiners and missed burn messages converge on it.</summary>
        public bool Burning
        {
            get => (Flags2 & 1) != 0;
            set => Flags2 = (byte)((Flags2 & ~1) | (value ? 1 : 0));
        }
        /// <summary>The burn is vanilla burnSpecial (no fire particles or sound).</summary>
        public bool BurnSpecial
        {
            get => (Flags2 & 2) != 0;
            set => Flags2 = (byte)((Flags2 & ~2) | (value ? 2 : 0));
        }

        /// <summary><see cref="Skills"/> is carried (on a change and on the keepalive).</summary>
        public bool HasSkills
        {
            get => (Flags2 & 4) != 0;
            set => Flags2 = (byte)((Flags2 & ~4) | (value ? 4 : 0));
        }

        /// <summary>The player is in the ending (epilogue crawl or outcome pages).</summary>
        public bool InEpilogue
        {
            get => (Flags2 & 16) != 0;
            set => Flags2 = (byte)((Flags2 & ~16) | (value ? 16 : 0));
        }

        /// <summary>The player is in its own prologue (PersonalPrologue). Protocol 33.</summary>
        public bool InPrologue
        {
            get => (Flags2 & 32) != 0;
            set => Flags2 = (byte)((Flags2 & ~32) | (value ? 32 : 0));
        }

        /// <summary>
        /// The home in this message is a move the player made (lit a new hideout's oven), not a
        /// home put back by a load, a join or a backup. Those living where it left follow it.
        /// </summary>
        public bool MovedHome
        {
            get => (Flags2 & 64) != 0;
            set => Flags2 = (byte)((Flags2 & ~64) | (value ? 64 : 0));
        }

        /// <summary><see cref="HomeX"/>.. carry this player's home oven (vanilla Player.experienceMachine).</summary>
        public bool HasHome
        {
            get => (Flags2 & 8) != 0;
            set => Flags2 = (byte)((Flags2 & ~8) | (value ? 8 : 0));
        }

        /// <summary>The player is spectating another player (e.g. living F4 spectator or down).</summary>
        public bool Spectating
        {
            get => (Flags2 & 128) != 0;
            set => Flags2 = (byte)((Flags2 & ~128) | (value ? 128 : 0));
        }

        public float HomeX, HomeY, HomeZ;

        /// <summary>The home a <see cref="MovedHome"/> left (sent only with it).</summary>
        public float FromX, FromY, FromZ;

        /// <summary>
        /// The parts of the player that host event requirements read (vanilla
        /// <c>EventTriggerRequirement</c> playerState health, darknessState, haveSkill): the host
        /// checks a peer's trigger against that peer, not its own body.
        /// </summary>
        public byte HealthPct;
        public byte DarknessPct;
        /// <summary>Learned skill names, '|' separated; only when <see cref="HasSkills"/>.</summary>
        public string Skills;

        public void Serialize(NetWriter w)
        {
            w.Put(Flags);
            w.Put(Flags2);
            w.Put(HealthPct);
            w.Put(DarknessPct);
            if (HasSkills)
                w.Put(Skills ?? "");
            if (HasHome)
            {
                w.Put(HomeX);
                w.Put(HomeY);
                w.Put(HomeZ);
                if (MovedHome)
                {
                    w.Put(FromX);
                    w.Put(FromY);
                    w.Put(FromZ);
                }
            }
        }

        public static PlayerEffectSyncMessage Deserialize(NetReader r)
        {
            var m = new PlayerEffectSyncMessage
            {
                Flags = r.GetByte(),
                Flags2 = r.GetByte(),
                HealthPct = r.GetByte(),
                DarknessPct = r.GetByte()
            };
            if (m.HasSkills)
                m.Skills = r.GetString();
            if (m.HasHome)
            {
                m.HomeX = r.GetFloat();
                m.HomeY = r.GetFloat();
                m.HomeZ = r.GetFloat();
                if (m.MovedHome)
                {
                    m.FromX = r.GetFloat();
                    m.FromY = r.GetFloat();
                    m.FromZ = r.GetFloat();
                }
            }
            return m;
        }
    }

    public struct PlayerBurningMessage
    {
        public bool IsBurning;
        public float BurnTime;
        /// <summary>Vanilla burnSpecial (a curse burn): no fire particles or sound, as on the owner.</summary>
        public bool Special;

        public void Serialize(NetWriter w)
        {
            w.Put(IsBurning);
            w.Put(BurnTime);
            w.Put(Special);
        }

        public static PlayerBurningMessage Deserialize(NetReader r) => new PlayerBurningMessage
        {
            IsBurning = r.GetBool(),
            BurnTime = r.GetFloat(),
            Special = r.GetBool()
        };
    }

    public struct PlayerLightStateMessage
    {
        public bool LightOn;
        public string ItemType;
        public float LightRadius;
        public float LightColorR, LightColorG, LightColorB;
        public float LightIntensity;
        public bool HasLightEmitter;
        public bool IsFlashlight;
        public bool HasItemLight;
        public bool HasAmbientLight;

        public void Serialize(NetWriter w)
        {
            w.Put(LightOn);
            w.Put(ItemType ?? "");
            w.Put(LightRadius);
            w.Put(LightColorR); w.Put(LightColorG); w.Put(LightColorB);
            w.Put(LightIntensity);
            w.Put(HasLightEmitter);
            w.Put(IsFlashlight);
            w.Put(HasItemLight);
            w.Put(HasAmbientLight);
        }

        public static PlayerLightStateMessage Deserialize(NetReader r) => new PlayerLightStateMessage
        {
            LightOn = r.GetBool(),
            ItemType = r.GetString(),
            LightRadius = r.GetFloat(),
            LightColorR = r.GetFloat(),
            LightColorG = r.GetFloat(),
            LightColorB = r.GetFloat(),
            LightIntensity = r.GetFloat(),
            HasLightEmitter = r.GetBool(),
            IsFlashlight = r.GetBool(),
            HasItemLight = r.GetBool(),
            HasAmbientLight = r.GetBool()
        };
    }

    public struct PlayerAnimationMessage
    {
        public string TorsoClip;
        public string LegsClip;

        public void Serialize(NetWriter w)
        {
            w.Put(TorsoClip ?? "");
            w.Put(LegsClip ?? "");
        }

        public static PlayerAnimationMessage Deserialize(NetReader r) => new PlayerAnimationMessage
        {
            TorsoClip = r.GetString(),
            LegsClip = r.GetString()
        };
    }

    public struct PlayerAnimLibraryMessage
    {
        public string LibraryName;

        public void Serialize(NetWriter w)
        {
            w.Put(LibraryName ?? "");
        }

        public static PlayerAnimLibraryMessage Deserialize(NetReader r) => new PlayerAnimLibraryMessage
        {
            LibraryName = r.GetString()
        };
    }

    public struct PlayerFiredWeaponMessage
    {
        public string ItemType;
        public float AimY;
        public float PosX, PosY, PosZ;
        public int ProjectileCount;

        public void Serialize(NetWriter w)
        {
            w.Put(ItemType ?? "");
            w.Put(AimY);
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(ProjectileCount);
        }

        public static PlayerFiredWeaponMessage Deserialize(NetReader r) => new PlayerFiredWeaponMessage
        {
            ItemType = r.GetString(),
            AimY = r.GetFloat(),
            PosX = r.GetFloat(),
            PosY = r.GetFloat(),
            PosZ = r.GetFloat(),
            ProjectileCount = r.GetInt()
        };
    }

    public struct PlayerAudioMessage
    {
        public string SoundId;
        public float Volume;
        public float PosX, PosY, PosZ;
        /// <summary>True for the sender's own player sounds; false for world and creature sounds the sender forwards.</summary>
        public bool StickToSender;

        public void Serialize(NetWriter w)
        {
            w.Put(SoundId ?? "");
            w.Put(Volume);
            w.Put(PosX); w.Put(PosY); w.Put(PosZ);
            w.Put(StickToSender);
        }

        public static PlayerAudioMessage Deserialize(NetReader r)
        {
            var msg = new PlayerAudioMessage
            {
                SoundId = r.GetString(),
                Volume = r.GetFloat(),
                PosX = r.GetFloat(),
                PosY = r.GetFloat(),
                PosZ = r.GetFloat(),
                StickToSender = r.GetBool()
            };
            return msg;
        }
    }
}
