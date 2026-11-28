using System.IO;

namespace DWMPHorde.Networking
{
    public struct NightmareItemModifier
    {
        public int Type;
        public int StrengthType;
        public float Strength;
        public bool IsAttachment;

        internal bool IsValid => (Type == 0 || Type == 100 || Type == 300)
            && StrengthType >= 0 && StrengthType <= 500 && StrengthType % 100 == 0
            && !float.IsNaN(Strength) && !float.IsInfinity(Strength);
    }

    public struct NightmareItemExtras
    {
        internal const int MaxModifiers = 32;
        internal const int MaxTagLength = 128;

        public bool Present;
        public string RecipeTag;
        public int Quality;
        public int UsedRecipe;
        public int? Uses;
        public NightmareItemModifier[] Modifiers;

        internal void Write(NetWriter w)
        {
            w.Put(Present);
            if (!Present)
                return;
            w.Put(RecipeTag != null);
            if (RecipeTag != null)
                w.Put(RecipeTag);
            w.Put(Quality);
            w.Put(UsedRecipe);
            w.Put(Uses.HasValue);
            if (Uses.HasValue)
                w.Put(Uses.Value);
            int count = Modifiers?.Length ?? 0;
            if (count > MaxModifiers)
                throw new InvalidDataException("Too many Nightmare item modifiers");
            w.Put((byte)count);
            for (int i = 0; i < count; i++)
            {
                NightmareItemModifier modifier = Modifiers[i];
                w.Put(modifier.Type);
                w.Put(modifier.StrengthType);
                w.Put(modifier.Strength);
                w.Put(modifier.IsAttachment);
            }
        }

        internal static NightmareItemExtras Read(NetReader r)
        {
            if (!r.GetBool())
                return default;
            var extras = new NightmareItemExtras
            {
                Present = true,
                RecipeTag = r.GetBool() ? r.GetString() : null,
                Quality = r.GetInt(),
                UsedRecipe = r.GetInt(),
                Uses = r.GetBool() ? (int?)r.GetInt() : null
            };
            int count = r.GetByte();
            if (count > MaxModifiers || extras.RecipeTag?.Length > MaxTagLength)
                throw new InvalidDataException("Invalid Nightmare item state");
            extras.Modifiers = new NightmareItemModifier[count];
            for (int i = 0; i < count; i++)
            {
                extras.Modifiers[i] = new NightmareItemModifier
                {
                    Type = r.GetInt(),
                    StrengthType = r.GetInt(),
                    Strength = r.GetFloat(),
                    IsAttachment = r.GetBool()
                };
            }
            return extras;
        }
    }
}
