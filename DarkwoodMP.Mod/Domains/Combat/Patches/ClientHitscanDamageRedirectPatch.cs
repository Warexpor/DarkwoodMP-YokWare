using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// On client, intercepts Character.getHit() for local player attacks: sends
    /// PlayerAttackMessage to host instead of applying damage locally. Handles
    /// hitscan, projectile, and explosion AOE damage. Host is authoritative.
    /// </summary>
    [HarmonyPatch(typeof(Character), "getHit", new[] { typeof(float), typeof(Transform), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool) })]
    public static class ClientDamageRedirectPatch
    {
        private static bool Prefix(Character __instance, object[] __args)
        {
            float Damage = (float)__args[0];
            Transform attackerTransform = (Transform)__args[1];

            try
            {
                var net = ModRuntime.Network;
                if (net == null || net.Role != NetworkRole.Client)
                    return true;

                // Incoming damage to local player body must never become a PlayerAttack.
                // (Player overrides getHit; this is a belt for odd Character refs.)
                if (Player.Instance != null && __instance != null
                    && __instance.gameObject == Player.Instance.gameObject)
                    return true;

                // Outgoing attacks only: local player melee root, player bullets. (Explosions
                // are the host's: the client's blast is visual, ExplosionDamageSkipPatch.)
                bool isPlayerDamage = attackerTransform != null && Player.Instance != null
                    && (attackerTransform == Player.Instance.transform
                        || attackerTransform.IsChildOf(Player.Instance.transform));
                bool isProjectileDamage = attackerTransform == null && TraverseHack.IsInsidePlayerBulletCollision;
                // This player's own flamethrower fire (FlameOrigin): an attack like a bullet.
                bool isOwnFlame = attackerTransform == null && FlameOriginContext.HittingLocalShot;
                isProjectileDamage |= isOwnFlame;

                if (!isPlayerDamage && !isProjectileDamage)
                    return true;

                // Always send name + hit pos so host can resolve phantoms / unsynced ids.
                // Prefer stable id when host-synced; 0 forces position+name match on host.
                short stableId = 0;
                if (ClientEntityInterpolationService.IsHostSynced(__instance))
                    CharacterTracker.TryGetStableId(__instance, out stableId);
                Vector3 pos = Player.Instance != null ? Player.Instance.transform.position : Vector3.zero;
                Vector3 targetPos = __instance.transform.position;

                bool canCut = false;
                if (Player.Instance != null && !InvItemClass.isNull(Player.Instance.currentItem)
                    && Player.Instance.currentItem.baseClass != null)
                {
                    InvItem baseClass = Player.Instance.currentItem.baseClass;
                    canCut = baseClass.canCutInHalf;
                    if (InstalledGame.IsNightmare && baseClass.projectileAmount >= 8
                        && UnityEngine.Random.Range(0f, 1f) < 0.75f)
                        canCut = true;
                }

                int dmg = Mathf.Max(1, Mathf.RoundToInt(Damage));
                string entityName = __instance.name;
                if (entityName.EndsWith("(Clone)"))
                    entityName = entityName.Substring(0, entityName.Length - 7);

                SensorEffectWire[] flameEffects = isOwnFlame && FlameOriginContext.HittingEffect != null
                    ? SensorEffectCodec.ToWire(new System.Collections.Generic.List<InvItemEffect> { FlameOriginContext.HittingEffect })
                    : null;
                var msg = new PlayerAttackMessage
                {
                    TargetNameHash = stableId,
                    Damage = dmg,
                    AttackerPosX = pos.x,
                    AttackerPosY = pos.y,
                    AttackerPosZ = pos.z,
                    TargetName = entityName,
                    TargetPosX = targetPos.x,
                    TargetPosY = targetPos.y,
                    TargetPosZ = targetPos.z,
                    CanCutInHalf = canCut,
                    // The flame's burn reaches the host's creature (vanilla activates it before the hit).
                    Effects = flameEffects,
                    // As the vanilla caller passed them: a bullet interrupts, fire contact neither
                    // interrupts nor counts as a normal hit.
                    CanInterrupt = (bool)__args[4],
                    NormalHit = (bool)__args[5]
                };
                NightmareAttackWeaponPatch.CaptureAttack(ref msg, Player.Instance);
                net.Send(NetMessageType.PlayerAttack, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
                ClientEntityInterpolationService.ShowHitHealthBar(__instance);

                ModRuntime.LegacyInfo($"[DamageRedirect] sent PlayerAttack: target={entityName} id={stableId} dmg={dmg}");

                // Host authoritative — never also apply locally (double-kill / desync).
                return false;
            }
            catch (System.Exception ex)
            {
                ModRuntime.Log?.LogError($"[DamageRedirect] EXCEPTION in Prefix: {ex}");
                // Fail closed — never fall through to vanilla local getHit for player-sourced hits.
                return false;
            }
        }
    }
}
