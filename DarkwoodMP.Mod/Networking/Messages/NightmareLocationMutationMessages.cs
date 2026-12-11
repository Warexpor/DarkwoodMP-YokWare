namespace DWMPHorde.Networking
{
    public enum NightmareLocationMutationKind : byte
    {
        Spawn,
        Remove,
        SetActive,
        Initialized,
        RefreshItem
    }

    public struct NightmareLocationMutationMessage
    {
        public NightmareLocationMutationKind Kind;
        public uint Id;
        public string LocationName, ObjectName, PrefabPath;
        public float RootX, RootY, RootZ;
        public float X, Y, Z, Rx, Ry, Rz, Sx, Sy, Sz;
        public int SaveId, ItemHealth, ItemMaxHealth;
        public bool Active;
        public NightmareFixtureState Fixture;
        public uint ThrownGasId;
        public string PreviousObjectName;
        public bool HasSpriteTint;
        public float TintR, TintG, TintB, TintA;

        public void Serialize(NetWriter w)
        {
            w.Put((byte)Kind);
            w.Put(Id);
            w.Put(LocationName ?? "");
            w.Put(RootX); w.Put(RootY); w.Put(RootZ);
            w.Put(ObjectName ?? "");
            w.Put(SaveId);
            w.Put(X); w.Put(Y); w.Put(Z);
            if (Kind == NightmareLocationMutationKind.Spawn)
            {
                w.Put(PrefabPath ?? "");
                w.Put(Rx); w.Put(Ry); w.Put(Rz);
                w.Put(Sx); w.Put(Sy); w.Put(Sz);
                w.Put(HasSpriteTint);
                if (HasSpriteTint)
                {
                    w.Put(TintR); w.Put(TintG); w.Put(TintB); w.Put(TintA);
                }
            }
            if (Kind == NightmareLocationMutationKind.Spawn || Kind == NightmareLocationMutationKind.RefreshItem)
            {
                w.Put(ItemHealth);
                w.Put(ItemMaxHealth);
                Fixture.Write(w);
                if (Kind == NightmareLocationMutationKind.RefreshItem)
                    w.Put(PreviousObjectName ?? "");
            }
            w.Put(Active);
            w.Put(ThrownGasId);
        }

        public static NightmareLocationMutationMessage Deserialize(NetReader r)
        {
            var state = new NightmareLocationMutationMessage
            {
                Kind = (NightmareLocationMutationKind)r.GetByte(),
                Id = r.GetUInt(),
                LocationName = r.GetString(),
                RootX = r.GetFloat(), RootY = r.GetFloat(), RootZ = r.GetFloat(),
                ObjectName = r.GetString(),
                SaveId = r.GetInt(),
                X = r.GetFloat(), Y = r.GetFloat(), Z = r.GetFloat()
            };
            if (state.Kind == NightmareLocationMutationKind.Spawn)
            {
                state.PrefabPath = r.GetString();
                state.Rx = r.GetFloat(); state.Ry = r.GetFloat(); state.Rz = r.GetFloat();
                state.Sx = r.GetFloat(); state.Sy = r.GetFloat(); state.Sz = r.GetFloat();
                state.HasSpriteTint = r.GetBool();
                if (state.HasSpriteTint)
                {
                    state.TintR = r.GetFloat();
                    state.TintG = r.GetFloat();
                    state.TintB = r.GetFloat();
                    state.TintA = r.GetFloat();
                }
            }
            if (state.Kind == NightmareLocationMutationKind.Spawn || state.Kind == NightmareLocationMutationKind.RefreshItem)
            {
                state.ItemHealth = r.GetInt();
                state.ItemMaxHealth = r.GetInt();
                state.Fixture = NightmareFixtureState.Read(r);
                if (state.Kind == NightmareLocationMutationKind.RefreshItem)
                    state.PreviousObjectName = r.GetString();
            }
            state.Active = r.GetBool();
            state.ThrownGasId = r.GetUInt();
            return state;
        }
    }
}
