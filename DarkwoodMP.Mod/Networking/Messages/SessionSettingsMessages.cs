namespace DWMPHorde.Networking
{
    /// <summary>
    /// Host→client (<see cref="NetMessageType.SessionSettings"/>): the gameplay settings every peer
    /// must agree on. <see cref="LootShare"/> carries the <c>LootShareMode</c> value as a byte
    /// (0 = Off, 1 = ScaleWithPlayers) so this struct stays free of the config types.
    /// <see cref="PartyMultiplier"/> is the host's party size (host plus every other peer).
    /// </summary>
    public struct SessionSettingsMessage
    {
        public bool FriendlyFireEnabled;
        public byte LootShare;
        public bool DoubleItemsEnabled;
        public int PartyMultiplier;
        /// <summary>The home dream is played alone by every player.</summary>
        public bool SoloHomeDream;
        /// <summary>Trader reputation is shared across all traders and all players.</summary>
        public bool SharedTraderReputation;
        /// <summary>Hard/Nightmare runs share one party life pool.</summary>
        public bool SharedLivesEnabled;
        internal NightmareProfileOptions NightmareOptions;
        internal string NightmareCampaignId;
        internal int NightmareChapter;

        public void Serialize(NetWriter w)
        {
            w.Put(FriendlyFireEnabled);
            w.Put(LootShare);
            w.Put(DoubleItemsEnabled);
            w.Put(PartyMultiplier);
            w.Put(SoloHomeDream);
            w.Put(SharedTraderReputation);
            w.Put(SharedLivesEnabled);
            NightmareOptions.Write(w);
            if (NightmareOptions.Present)
            {
                w.Put(NightmareCampaignId ?? "");
                w.Put(NightmareChapter);
            }
        }

        public static SessionSettingsMessage Deserialize(NetReader r)
        {
            var msg = new SessionSettingsMessage
            {
                FriendlyFireEnabled = r.GetBool(),
                LootShare = r.GetByte(),
                DoubleItemsEnabled = r.GetBool(),
                PartyMultiplier = r.GetInt(),
                SoloHomeDream = r.GetBool(),
                SharedTraderReputation = r.GetBool(),
                SharedLivesEnabled = r.GetBool(),
                NightmareOptions = NightmareProfileOptions.Read(r)
            };
            if (msg.NightmareOptions.Present)
            {
                msg.NightmareCampaignId = r.GetString();
                msg.NightmareChapter = r.GetInt();
            }
            return msg;
        }
    }
}
