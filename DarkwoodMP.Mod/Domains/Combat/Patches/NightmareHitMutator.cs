using DWMPHorde.Networking;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>Applies v1.1g's personal hit-triggered effects on the attacking peer.</summary>
    internal static class NightmareHitMutator
    {
        internal static void Apply()
        {
            if (!InstalledGame.IsNightmare || ModRuntime.Network?.Role != NetworkRole.Client
                || Core.currentProfile?.int4 != 8)
                return;
            var player = Player.Instance;
            if (player == null || player.effects == null)
                return;

            // v1.1g arms the buff on the first qualifying kill. Later kills roll it
            // until a normal hit on the player clears the preference.
            if (PlayerPrefs.GetInt("randomBuff") != 1)
            {
                PlayerPrefs.SetInt("randomBuff", 1);
                return;
            }

            var ui = Singleton<UI>.Instance;
            if (ui != null)
            {
                GameObject overlay = Core.AddPrefab("UI/MushroomOverlay", new Vector3(0f, -1f, 0f),
                    Quaternion.Euler(90f, 0f, 0f), ui.gameObject, false);
                tk2dSprite sprite = overlay != null ? overlay.GetComponentInChildren<tk2dSprite>(true) : null;
                if (sprite != null)
                    sprite.color = Color.red;
            }

            float roll = Random.value;
            InvItemEffect effect;
            if (roll < 0.25f && !player.effects.hasEffectType(CharacterEffectType.heal))
                effect = new InvItemEffect { type = CharacterEffectType.heal, duration = 5f, modifier = 0.2f, interval = 0.1f };
            else if (roll < 0.375f)
                effect = new InvItemEffect { type = CharacterEffectType.strength, duration = 30f, modifier = 1.25f };
            else if (roll < 0.5f)
                effect = new InvItemEffect { type = CharacterEffectType.FOV, duration = 40f, modifier = 1.25f };
            else if (roll < 0.625f)
                effect = new InvItemEffect { type = CharacterEffectType.speed, duration = 25f, modifier = 1.2f };
            else if (roll < 0.75f)
                effect = new InvItemEffect { type = CharacterEffectType.endurance, duration = 30f, modifier = 1.2f };
            else if (roll < 0.875f)
                effect = new InvItemEffect { type = CharacterEffectType.armor, duration = 40f, modifier = 0.8f };
            else if (player.skills != null && player.skills.canActivateSkill)
                effect = new InvItemEffect { type = CharacterEffectType.timeFreeze, duration = 20f };
            else
                effect = new InvItemEffect { type = CharacterEffectType.strength, duration = 30f, modifier = 1.25f };

            NightmareClockHold.BeginIntentionalScope();
            try
            {
                player.effects.activate(effect);
            }
            finally
            {
                NightmareClockHold.EndIntentionalScope();
            }
            if (effect.type == CharacterEffectType.timeFreeze)
            {
                CamMain camera = Singleton<CamMain>.Instance;
                Camera postFx = camera != null ? camera.PostFXCam : null;
                AmplifyColorEffect color = postFx != null ? postFx.GetComponent<AmplifyColorEffect>() : null;
                if (color != null)
                {
                    color.LutBlendTexture = camera.endNightLut;
                    color.BlendAmount = 1f;
                }
            }
            if (ModRuntime.VerboseLogging)
                ModRuntime.LegacyInfo($"[Nightmare] Personal combat mutator applied {effect.type}");
        }
    }
}
