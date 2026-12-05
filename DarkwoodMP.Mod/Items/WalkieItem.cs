using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DWMPHorde.Logging;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Items
{
    /// <summary>
    /// Injects craftable walkie_talkie (2 scrap + 1 wire, workbench level from config) for radio voice; it
    /// runs on a 9V battery (reloaded like the flashlight) and comes off the bench charged.
    /// Ported from friend Melon WalkieItem onto BepInEx Harmony / PatchAll.
    /// </summary>
    public static class WalkieItem
    {
        public const string ItemType = "walkie_talkie";
        private const string DonorType = "junk";
        private const string EmbeddedResourceName = "DWMPHorde.Resources.walkie_talkie.png";

        private static GameObject _templateGo; // process-scoped: injected item template
        private static InvItem _template; // process-scoped: injected item template
        private static CraftingRecipes _recipes; // process-scoped: injected item template
        private static string _donorIconName; // process-scoped: injected item template
        private static Texture2D _iconTexture; // process-scoped: loaded asset
        private static bool _iconTextureFailed; // process-scoped: loaded asset
        private static bool _langDone; // process-scoped: one-time injection state
        private static float _nextAttempt; // process-scoped: one-time injection state
        private static bool _warnedNoDb; // process-scoped: one-time injection state
        /// <summary>True after icon sprite is in a collection (or texture load failed permanently).</summary>
        private static bool _iconSettled; // process-scoped: one-time injection state
        /// <summary>Wait before the next sprite-collection scan: doubles per miss up to <see cref="IconRetryMaxSec"/>.</summary>
        private static float _iconRetrySec = 1f; // process-scoped: one-time injection state
        private static float _nextIconScan; // process-scoped: one-time injection state
        private static bool _sceneHooked; // process-scoped: one-time sceneLoaded hook
        private const float IconRetryMaxSec = 30f;

        public static void Tick()
        {
            // Settled: never call InjectIcon again — FindObjectsOfTypeAll was the ~50ms/5s hitch.
            if (_iconSettled)
                return;
            if (Time.unscaledTime < _nextAttempt)
                return;
            _nextAttempt = Time.unscaledTime + 1f;
            // Boot-time injection; later language switches are re-injected by LanguageSwitchPatch.
            try { InjectLocalization(); } catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
            if (_template == null)
            {
                try { EnsureTemplate(Singleton<ItemsDatabase>.Instance); }
                catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
            }
            if (_iconTextureFailed)
            {
                _iconSettled = true;
                return;
            }
            if (Player.Instance == null || _template == null)
                return;
            // FindObjectsOfTypeAll costs ~50 ms: a miss backs off (1, 2, 4 ... 30 s), and a new
            // scene, which is what brings new sprite collections in, scans again at once.
            if (!_sceneHooked)
            {
                _sceneHooked = true;
                UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, mode) =>
                {
                    _iconRetrySec = 1f;
                    _nextIconScan = 0f;
                };
            }
            if (Time.unscaledTime < _nextIconScan)
                return;
            try { InjectIcon(); }
            catch (Exception ex)
            {
                ModLog.Warn(LogCat.Audio, "Walkie icon: " + ex.Message);
            }
            if (_template != null && _template.iconType == ItemType)
                _iconSettled = true;
            if (!_iconSettled)
            {
                _nextIconScan = Time.unscaledTime + _iconRetrySec;
                _iconRetrySec = Mathf.Min(IconRetryMaxSec, _iconRetrySec * 2f);
            }
        }

        /// <summary>
        /// <c>Language.DoSwitch</c> rebuilds every sheet from the language files, dropping the
        /// injected walkie keys. Re-inject right after each switch (the settled <see cref="Tick"/>
        /// path no longer runs).
        /// </summary>
        [HarmonyPatch(typeof(Language), "DoSwitch")]
        private static class LanguageSwitchPatch
        {
            private static void Postfix()
            {
                try { InjectLocalization(); }
                catch (Exception ex)
                {
                    ModLog.Warn(LogCat.Audio, "Walkie localization re-inject: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// The walkie in the database's name list (<c>itemsDict</c>: type to resource path), so
        /// item lists built from it, the vanilla debug Items window and item-giver mods, show it
        /// and can give it. Nothing loads the path: <c>getItem</c> is answered above it
        /// (<see cref="GetItemPatch"/>). Loot comes from loot tables, not this list.
        /// </summary>
        private static void Register(ItemsDatabase db)
        {
            if (db != null && db.itemsDict != null && !db.itemsDict.ContainsKey(ItemType))
                db.itemsDict.Add(ItemType, "YokWare/" + ItemType);
        }

        /// <summary><c>populateDict</c> clears the list and refills it from the asset: add the walkie back.</summary>
        [HarmonyPatch(typeof(ItemsDatabase), nameof(ItemsDatabase.populateDict))]
        private static class PopulateDictPatch
        {
            private static void Postfix(ItemsDatabase __instance)
            {
                if (_template != null)
                    Register(__instance);
            }
        }

        [HarmonyPatch(typeof(ItemsDatabase), nameof(ItemsDatabase.hasItem))]
        private static class HasItemPatch
        {
            private static bool Prefix(ItemsDatabase __instance, string type, ref bool __result)
            {
                if (type != ItemType)
                    return true;
                // Claim the item only when getItem can actually serve it; otherwise fall through
                // to vanilla so a database without the donor items behaves exactly as before.
                try
                {
                    if (!EnsureTemplate(__instance))
                        return true;
                }
                catch (Exception ex)
                {
                    ModLog.Swallowed(ex);
                    return true;
                }
                __result = true;
                return false;
            }
        }

        [HarmonyPatch(typeof(ItemsDatabase), nameof(ItemsDatabase.getItem))]
        private static class GetItemPatch
        {
            private static bool Prefix(ItemsDatabase __instance, string type, bool instantiate, ref InvItem __result)
            {
                if (type != ItemType)
                    return true;
                try
                {
                    if (!EnsureTemplate(__instance))
                        return true;
                    __result = instantiate
                        ? UnityEngine.Object.Instantiate(_templateGo).GetComponent<InvItem>()
                        : _template;
                    return false;
                }
                catch (Exception ex)
                {
                    ModLog.Error(LogCat.Audio, "Walkie getItem: " + ex.Message);
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(Workbench), nameof(Workbench.open))]
        private static class WorkbenchOpenPatch
        {
            private static void Prefix(Workbench __instance)
            {
                try
                {
                    if (_recipes == null && !EnsureTemplate(Singleton<ItemsDatabase>.Instance))
                        return;
                    if (__instance.levels == null)
                        return;
                    int want = DWMPHorde.Config.ModConfig.WalkieWorkbenchLevel != null
                        ? DWMPHorde.Config.ModConfig.WalkieWorkbenchLevel.Value
                        : 1;
                    if (want < 1)
                        want = 1;
                    int top = 1;
                    foreach (Workbench.Level level in __instance.levels)
                    {
                        if (level != null && level.level > top)
                            top = level.level;
                    }
                    if (want > top)
                        want = top;
                    foreach (Workbench.Level level in __instance.levels)
                    {
                        if (level == null || level.recipes == null)
                            continue;
                        if (level.level == want)
                        {
                            if (!level.recipes.Contains(_recipes))
                                level.recipes.Add(_recipes);
                        }
                        else
                        {
                            level.recipes.Remove(_recipes);
                        }
                    }
                }
                catch (Exception ex)
                {
                    ModLog.Error(LogCat.Audio, "Walkie workbench recipe: " + ex.Message);
                }
            }
        }

        private static bool EnsureTemplate(ItemsDatabase db)
        {
            if (_template != null)
                return true;
            if (db == null)
            {
                if (!_warnedNoDb)
                {
                    _warnedNoDb = true;
                    // Expected once at boot before ItemsDatabase Awake — not a failure.
                    ModLog.Event(LogCat.Audio, "Walkie: ItemsDatabase not ready yet (will retry)");
                }
                return false;
            }

            InvItem donor = db.getItem(DonorType, false);
            InvItem wire = db.getItem("wire", false);
            InvItem nail = db.getItem("nail", false);
            InvItem cost = wire != null ? wire : nail;
            if (donor == null || cost == null)
            {
                ModLog.Error(LogCat.Audio, "Walkie: donor items missing (junk/wire)");
                return false;
            }

            _donorIconName = donor.iconType;
            _templateGo = new GameObject("YokWare_WalkieTalkie");
            _templateGo.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(_templateGo);
            InvItem item = _templateGo.AddComponent<InvItem>();
            foreach (FieldInfo field in typeof(InvItem).GetFields(BindingFlags.Instance | BindingFlags.Public))
                field.SetValue(item, field.GetValue(donor));

            item.type = ItemType;
            item.iconType = _donorIconName;
            item.categories = new List<InvItem.Category> { (InvItem.Category)700 };
            item.upgrades = new List<ItemUpgrade>();
            item.effects = new List<InvItemEffect>();
            item.itemsAfterUsing = new List<CraftingRequirement>();
            item.useRequirements = new List<EventTriggerRequirement>();
            item.locations = new List<string>();
            item.dupa = new Dictionary<string, int>();
            item.sex = (InvItem.Sex)0;
            item.modifierQuality = (InvItem.ModifierQuality)0;
            item.stackable = false;
            item.stacksDurability = false;
            item.maxAmount = 1;
            item.value = 150;
            item.isExpItem = false;
            item.expValue = 0;
            item.examinable = false;
            item.useable = false;
            item.placeOnUse = false;
            item.canBePlaced = false;
            item.givesSkillSlot = false;
            item.addsHotbarSlot = false;
            item.addsInventorySlot = false;
            item.isAmmo = false;
            item.isArmor = false;
            item.addsPoisonImmunity = false;
            item.isImportantItem = false;
            item.isWorkbenchUpgrade = false;
            item.isMap = false;
            item.showPopup = true;
            item.rottenItem = null;
            item.rotten = false;
            // Runs on a 9V battery like the vanilla flashlight: the durability bar is the charge
            // (drained by VoiceChatService while switched on), and the vanilla Reload key swaps in
            // a battery9v (InvItemClass.reload: no ammo, so durability back to full).
            item.hasDurability = true;
            item.maxDurability = 100f;
            item.durabilityDrain = 0f;
            item.durabilityRegeneration = 0f;
            item.regeneratesWhenInactive = false;
            item.hasAmmo = false;
            item.canBeReloaded = true;
            item.ammoType = "battery9v";
            item.reloadSound = "pistol_reload";
            item.isFirearm = false;
            item.isMelee = false;
            item.canBeAimed = false;
            item.isRepairKit = false;
            item.protectsFromShadows = false;
            item.isFlashlight = false;
            item.nightVision = false;
            item.isNaturalLight = false;
            item.lightEmitter = null;
            item._particleEmitter = null;
            item.emitterPositions = null;
            item.isThrowable = false;
            item.recoverableAfterThrown = false;
            item.item = null;

            _recipes = _templateGo.AddComponent<CraftingRecipes>();
            _recipes.craftTime = 2f;
            _recipes.removeOnCraft = false;
            _recipes.useOnCraft = false;
            _recipes.timesCraftedLimit = 0;
            _recipes.initialized = false;
            _recipes.recipes = new List<CraftingRecipes.Recipe>
            {
                new CraftingRecipes.Recipe
                {
                    produceAmount = 1,
                    requirements = new List<CraftingRequirement>
                    {
                        new CraftingRequirement { item = donor, amount = 2 },
                        new CraftingRequirement { item = cost, amount = 1 }
                    },
                    additionalItemsProduced = new List<CraftingRecipes.Recipe.AdditionalItemProduced>()
                }
            };
            _template = item;
            Register(db);
            ModLog.Event(LogCat.Audio, "Walkie-Talkie item built (2 scrap + 1 " + cost.type + ")");
            return true;
        }

        private static string _descShown; // process-scoped: the description last written to the sheet

        /// <summary>
        /// The radio's description is its manual, and names the buttons as they are set right
        /// now: the two radio keys from the settings, or the game's Aim and Attack while a
        /// controller is in use. Called now and then; rewrites the sheet only on a change.
        /// </summary>
        internal static void RefreshDescription()
        {
            if (_descShown == null)
                return;
            string now = Description();
            if (now == _descShown)
                return;
            Dictionary<string, string> sheet = Language.GetAllKeysForSheet("Items");
            if (sheet == null)
                return;
            sheet["walkie_talkie_desc"] = now;
            _descShown = now;
        }

        private static string Description()
        {
            bool pad = Audio.VoiceChatService.PadMode;
            string talk = pad ? Loc.T("Aim") : KeyLabel(Audio.VoiceChatService.TalkKeyText);
            string knob = pad ? Loc.T("Attack") : KeyLabel(Audio.VoiceChatService.PowerKeyText);
            return string.Format(
                Loc.T("A crude two-way radio; every player needs their own. With it in hand: hold {0} to talk, {1} switches it on and off. It also receives from a pocket, only quieter. The farther apart you are, the more static. Runs on a 9V battery: Reload puts in a new one."),
                talk, knob);
        }

        private static string KeyLabel(string key)
        {
            if (string.Equals(key, "Mouse0", StringComparison.OrdinalIgnoreCase))
                return Loc.T("left mouse button");
            if (string.Equals(key, "Mouse1", StringComparison.OrdinalIgnoreCase))
                return Loc.T("right mouse button");
            if (string.Equals(key, "Mouse2", StringComparison.OrdinalIgnoreCase))
                return Loc.T("middle mouse button");
            return key;
        }

        private static void InjectLocalization()
        {
            Dictionary<string, string> sheet = Language.GetAllKeysForSheet("Items");
            if (sheet == null || sheet.ContainsKey("walkie_talkie_name"))
                return;
            // DoSwitch runs before the menu's per-frame language refresh: read the setting now.
            Loc.SetLanguage(GameSettings.GetString("LanguageCode"));
            sheet.Add("walkie_talkie_name", Loc.T("Walkie-Talkie"));
            _descShown = Description();
            sheet["walkie_talkie_desc"] = _descShown;
            if (!_langDone)
            {
                _langDone = true;
                ModLog.Event(LogCat.Audio, "Walkie localization injected");
            }
        }

        private static void InjectIcon()
        {
            if (string.IsNullOrEmpty(_donorIconName))
                return;
            Texture2D tex = LoadIconTexture();
            if (tex == null)
                return;

            bool injected = false;
            tk2dSpriteCollectionData[] cols = Resources.FindObjectsOfTypeAll<tk2dSpriteCollectionData>();
            foreach (tk2dSpriteCollectionData col in cols)
            {
                tk2dSpriteCollectionData inst = col.inst != null ? col.inst : col;
                if (inst.GetSpriteIdByName(_donorIconName, -1) < 0)
                    continue;
                if (inst.GetSpriteIdByName(ItemType, -1) >= 0)
                {
                    injected = true;
                    continue;
                }
                AppendDefinition(inst, tex);
                injected = true;
                ModLog.Event(LogCat.Audio, "Walkie sprite injected into '" + inst.name + "'");
            }
            if (injected)
            {
                if (_template.iconType != ItemType)
                    _template.iconType = ItemType;
                _iconSettled = true;
            }
        }

        private static void AppendDefinition(tk2dSpriteCollectionData col, Texture2D tex)
        {
            tk2dSpriteDefinition donor = col.spriteDefinitions[col.GetSpriteIdByName(_donorIconName)];
            Material mat = new Material(donor.material.shader)
            {
                mainTexture = tex,
                name = "YokWare_WalkieIcon"
            };
            Vector3[] positions = (Vector3[])donor.positions.Clone();
            var def = new tk2dSpriteDefinition
            {
                name = ItemType,
                material = mat,
                materialInst = mat,
                materialId = col.materials != null ? col.materials.Length : 0,
                positions = positions,
                uvs = BuildUvsFromPositions(positions),
                normals = donor.normals != null ? (Vector3[])donor.normals.Clone() : new Vector3[0],
                tangents = donor.tangents != null ? (Vector4[])donor.tangents.Clone() : new Vector4[0],
                indices = (int[])donor.indices.Clone(),
                boundsData = (Vector3[])donor.boundsData.Clone(),
                untrimmedBoundsData = (Vector3[])donor.untrimmedBoundsData.Clone(),
                texelSize = donor.texelSize,
                flipped = tk2dSpriteDefinition.FlipMode.None,
                complexGeometry = false
            };

            tk2dSpriteDefinition[] defs = col.spriteDefinitions;
            Array.Resize(ref defs, defs.Length + 1);
            defs[defs.Length - 1] = def;
            col.spriteDefinitions = defs;

            Material[] mats = col.materials ?? new Material[0];
            Array.Resize(ref mats, mats.Length + 1);
            mats[mats.Length - 1] = mat;
            col.materials = mats;
            if (col.materialInsts != null)
            {
                Material[] insts = col.materialInsts;
                Array.Resize(ref insts, insts.Length + 1);
                insts[insts.Length - 1] = mat;
                col.materialInsts = insts;
            }
            col.materialIdsValid = false;
            typeof(tk2dSpriteCollectionData)
                .GetField("spriteNameLookupDict", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.SetValue(col, null);
        }

        private static Vector2[] BuildUvsFromPositions(Vector3[] positions)
        {
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            foreach (Vector3 p in positions)
            {
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.y < minY) minY = p.y;
                if (p.y > maxY) maxY = p.y;
            }
            float midX = (minX + maxX) * 0.5f;
            float midY = (minY + maxY) * 0.5f;
            var uvs = new Vector2[positions.Length];
            for (int i = 0; i < positions.Length; i++)
                uvs[i] = new Vector2(positions[i].x > midX ? 1f : 0f, positions[i].y > midY ? 1f : 0f);
            return uvs;
        }

        /// <summary>
        /// Vanilla inventory icons are about 30 px across, point filtered, and fill their frame.
        /// The radio's art ships at that size and is used as is: a handheld with a fine slat
        /// grille, lying with its aerial to the upper left, 30 degrees from upright.
        /// </summary>
        private const int IconPixels = 30;

        /// <summary>Area average of a square-ish image down to size x size, weighted by alpha.</summary>
        private static Color32[] Downsample(Color32[] src, int w, int h, int size)
        {
            var dst = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                int y0 = y * h / size, y1 = Math.Max(y0 + 1, (y + 1) * h / size);
                for (int x = 0; x < size; x++)
                {
                    int x0 = x * w / size, x1 = Math.Max(x0 + 1, (x + 1) * w / size);
                    float r = 0f, g = 0f, b = 0f, a = 0f;
                    for (int sy = y0; sy < y1; sy++)
                    {
                        for (int sx = x0; sx < x1; sx++)
                        {
                            Color32 c = src[sy * w + sx];
                            r += c.r * c.a;
                            g += c.g * c.a;
                            b += c.b * c.a;
                            a += c.a;
                        }
                    }
                    int n = (y1 - y0) * (x1 - x0);
                    dst[y * size + x] = a <= 0f
                        ? new Color32(0, 0, 0, 0)
                        : new Color32((byte)(r / a), (byte)(g / a), (byte)(b / a), (byte)(a / n));
                }
            }
            return dst;
        }

        private static Texture2D LoadIconTexture()
        {
            if (_iconTexture != null)
                return _iconTexture;
            if (_iconTextureFailed)
                return null;
            try
            {
                byte[] bytes;
                using (Stream stream = typeof(WalkieItem).Assembly.GetManifestResourceStream(EmbeddedResourceName))
                {
                    if (stream == null)
                    {
                        _iconTextureFailed = true;
                        ModLog.Warn(LogCat.Audio, "Walkie sprite missing — keeping scrap icon");
                        return null;
                    }
                    bytes = new byte[stream.Length];
                    int read = 0;
                    while (read < bytes.Length)
                    {
                        int n = stream.Read(bytes, read, bytes.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                }

                var png = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(png, bytes))
                {
                    _iconTextureFailed = true;
                    ModLog.Warn(LogCat.Audio, "Walkie sprite decode failed");
                    return null;
                }
                var tex = new Texture2D(IconPixels, IconPixels, TextureFormat.RGBA32, false)
                {
                    name = "YokWare_WalkieIconTex",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Point
                };
                tex.SetPixels32(Downsample(png.GetPixels32(), png.width, png.height, IconPixels));
                tex.Apply(false, true);
                UnityEngine.Object.Destroy(png);
                _iconTexture = tex;
                return tex;
            }
            catch (Exception ex)
            {
                _iconTextureFailed = true;
                ModLog.Warn(LogCat.Audio, "Walkie icon load: " + ex.Message);
                return null;
            }
        }
    }
}
