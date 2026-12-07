namespace DWMPHorde.Networking
{
    /// <summary>Opus voice packet over the Horde wire (sent only when voice is enabled).</summary>
    public struct VoiceDataMessage
    {
        public const byte FlagWalkie = 1 << 0;
        /// <summary>
        /// <see cref="Data"/> holds two codec blocks: the voice (one full packet of samples), then
        /// the sounds the talker's radio picked up around them (the rest). Only radios play the second.
        /// </summary>
        public const byte FlagWorld = 1 << 1;
        /// <summary>Bits 2..3 encode explicit voice projection (0 = Normal, 1 = Whisper, 2 = Shout).</summary>
        public const byte FlagProjectionShift = 2;
        public const byte FlagProjectionMask = 0x0C;
        /// <summary>Final packet of a talk spurt: flushes short words and closes radio squelch immediately.</summary>
        public const byte FlagEndOfSpurt = 1 << 4;

        public int PlayerId;
        public ushort Seq;
        public byte Flags;
        /// <summary>Speech activity (0 silence .. 255 active speech), used for creature-hearing speech gating and HUD.</summary>
        public byte Level;
        public byte[] Data;

        public static byte PackProjection(byte projection)
            => (byte)((projection & 0x03) << FlagProjectionShift);

        public static byte UnpackProjection(byte flags)
            => (byte)((flags & FlagProjectionMask) >> FlagProjectionShift);

        public void Serialize(NetWriter w)
        {
            w.Put(PlayerId);
            w.Put((short)Seq);
            w.Put(Flags);
            w.Put(Level);
            w.Put(Data ?? new byte[0]);
        }

        /// <summary>The same layout written from a recycled capture buffer (the hot send path, no copy).</summary>
        public static void WriteSlice(NetWriter w, int playerId, ushort seq, byte flags, byte level, byte[] data, int length)
        {
            w.Put(playerId);
            w.Put((short)seq);
            w.Put(flags);
            w.Put(level);
            w.Put(data, 0, length);
        }

        public static VoiceDataMessage Deserialize(NetReader r)
        {
            return new VoiceDataMessage
            {
                PlayerId = r.GetInt(),
                Seq = (ushort)r.GetShort(),
                Flags = r.GetByte(),
                Level = r.GetByte(),
                Data = r.GetBytes()
            };
        }
    }
}
