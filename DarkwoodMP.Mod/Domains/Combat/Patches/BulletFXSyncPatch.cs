using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

/// <summary>
/// Forwards hitscan and projectile weapon impact FX (bullet_hit_1, Shotsplat, blood splatters)
/// from the shooting player to the other peer so both see the same visual feedback.
/// </summary>
namespace DWMPHorde.Patches
{
    [HarmonyPatch(typeof(Core), "AddPooledPrefab", typeof(string), typeof(string), typeof(Vector3), typeof(Quaternion))]
    public static class HitscanImpactForwardPatch
    {
        private static void Prefix(string pool, string prefab, Vector3 position, Quaternion quaternion)
        {
            var net = ModRuntime.Network;
            if (net == null || net.Role == NetworkRole.Offline) return;
            if (TraverseHack.ApplyingFromNetwork) return;
            if (pool != "FX") return;
            if (prefab != "bullet_hit_1" && prefab != "Shotsplat1") return;

            // Skip if inside Bullet.onCollide — BulletFXSyncPatch handles projectile weapons
            if (TraverseHack.IsInsidePlayerBulletCollision) return;
            // Enemy bullet (host original or client copy): every peer shows its own impact.
            if (DefenderAttackContext.InsideProjectileCollide > 0) return;

            Player player = Player.Instance;
            if (player == null) return;
            if (InvItemClass.isNull(player.currentItem) || player.currentItem.baseClass == null) return;
            if (!player.currentItem.baseClass.isFirearm) return;

            net.SendBulletImpact(new BulletImpactMessage
            {
                PrefabName = prefab,
                PoolName = pool,
                PosX = position.x,
                PosY = position.y,
                PosZ = position.z,
                RotX = quaternion.eulerAngles.x,
                RotY = quaternion.eulerAngles.y,
                RotZ = quaternion.eulerAngles.z,
                Scale = InstalledGame.IsNightmare && prefab == "bullet_hit_1" ? 1.2f : 1f
            });
        }
    }

    /// <remarks>Applied from <see cref="CoreAddPrefabStringPatch"/> (one detour for all features).</remarks>
    public static class HitscanBloodPatch
    {
        private static float _lastBloodForwardTime = -1f;
        private static Vector3 _lastBloodForwardPos;
        private static string _lastBloodForwardPrefab;
        private static string _shortPrefab; // process-scoped: last short blood prefab name
        private static string _shortPrefabFull; // process-scoped: its FX/Bloodsplats/ path

        /// <summary>
        /// Inside a player's own getHit run for damage that came over the network (DamagePlayer,
        /// a friendly-fire hit on the host): that hit's blood is still this game's to show the
        /// others, though it is applied inside a network message.
        /// </summary>
        internal static int OwnHitDepth; // process-scoped: call-scoped, set and restored around one getHit

        /// <summary>Session end: forget the last forwarded splat (dedupe window).</summary>
        internal static void Reset()
        {
            _lastBloodForwardTime = -1f;
            _lastBloodForwardPos = Vector3.zero;
            _lastBloodForwardPrefab = null;
        }

        /// <summary>
        /// Shared by Core.AddPrefab prefix and Character.getHit postfix so melee/hitscan
        /// entity blood (Shotsplat_stay) always reaches peers even if one path is skipped.
        /// </summary>
        internal static void TryForwardBlood(string prefab, Vector3 position, Quaternion quaternion, float scale = 1f)
        {
            var net = ModRuntime.Network;
            if (net == null || net.Role == NetworkRole.Offline) return;
            if (TraverseHack.ApplyingFromNetwork && OwnHitDepth == 0) return;
            if (string.IsNullOrEmpty(prefab)) return;
            if (!prefab.StartsWith("FX/Bloodsplats/", System.StringComparison.OrdinalIgnoreCase)
                && !prefab.Equals("Shotsplat1", System.StringComparison.OrdinalIgnoreCase))
                return;

            // Full path for Character.getHit; short pool name for projectile Shotsplat1.
            string fullPrefab;
            if (prefab.StartsWith("FX/", System.StringComparison.OrdinalIgnoreCase))
                fullPrefab = prefab;
            else
            {
                // Made once per short name (it is the same pool name every shot).
                if (!string.Equals(prefab, _shortPrefab, System.StringComparison.Ordinal))
                {
                    _shortPrefab = prefab;
                    _shortPrefabFull = "FX/Bloodsplats/" + prefab;
                }
                fullPrefab = _shortPrefabFull;
            }

            // Dedupe AddPrefab prefix + getHit postfix for the same splat.
            float now = Time.unscaledTime;
            if (fullPrefab == _lastBloodForwardPrefab
                && now - _lastBloodForwardTime < 0.05f
                && Vector3.SqrMagnitude(position - _lastBloodForwardPos) < 4f)
                return;

            // Blood nobody can see is not sent (host creatures fighting far from everyone). The
            // range is the one creatures are shown at: 120 units, a few steps, dropped the blood
            // of anything shot from further than that.
            const float MAX_BLOOD_DISTANCE = GameplayConstants.EntityActivationRange;
            bool nearPlayer = false;
            if (Player.Instance != null
                && (position - Player.Instance.transform.position).sqrMagnitude <= MAX_BLOOD_DISTANCE * MAX_BLOOD_DISTANCE)
                nearPlayer = true;
            if (!nearPlayer)
            {
                foreach (var proxy in net.GetAllProxies())
                {
                    if (proxy == null) continue;
                    if ((position - proxy.transform.position).sqrMagnitude <= MAX_BLOOD_DISTANCE * MAX_BLOOD_DISTANCE)
                    {
                        nearPlayer = true;
                        break;
                    }
                }
            }
            if (!nearPlayer)
            {
                if (ModRuntime.VerboseLogging)
                    ModRuntime.LegacyInfo($"[BloodFX] SKIPPED forward (far from players): {prefab} pos={position}");
                return;
            }

            _lastBloodForwardTime = now;
            _lastBloodForwardPos = position;
            _lastBloodForwardPrefab = fullPrefab;

            net.SendBulletImpact(new BulletImpactMessage
            {
                PrefabName = fullPrefab,
                PoolName = "",
                PosX = position.x,
                PosY = position.y,
                PosZ = position.z,
                RotX = quaternion.eulerAngles.x,
                RotY = quaternion.eulerAngles.y,
                RotZ = quaternion.eulerAngles.z,
                Scale = Mathf.Clamp(scale, 0.5f, 2f)
            });
        }
    }

    /// <summary>
    /// Explicit blood relay on entity getHit (melee + firearm). Host dog kills spawn
    /// FX/Bloodsplats/* here; relying only on Core.AddPrefab prefix missed some paths.
    /// </summary>
    [HarmonyPatch(typeof(Character), "getHit", new[] {
        typeof(float), typeof(Transform), typeof(bool), typeof(bool), typeof(bool),
        typeof(bool), typeof(bool), typeof(bool), typeof(bool) })]
    public static class CharacterGetHitBloodForwardPatch
    {
        private static void Postfix(Character __instance, Transform attackerTransform, bool byPlayer, bool normalHit)
        {
            if (__instance == null || !normalHit) return;
            if (__instance.isNightTrader) return;
            if (!byPlayer && attackerTransform == null) return;

            if (!NetGuard.Connected(out var net)) return;
            if (TraverseHack.ApplyingFromNetwork) return;

            // Mirror vanilla Character.getHit blood spawn for the wire (local already spawned).
            float y = __instance.transform.eulerAngles.y + Random.Range(-40f, 40f);
            if (attackerTransform != null)
                y = (attackerTransform.rotation * Quaternion.Euler(90f, 180f, 0f)).eulerAngles.y;

            string prefab = __instance.inWater
                ? "FX/Bloodsplats/Shotsplat"
                : "FX/Bloodsplats/Shotsplat_stay";
            HitscanBloodPatch.TryForwardBlood(
                prefab,
                __instance.transform.position,
                Quaternion.Euler(90f, y, 0f));
        }
    }

    /// <summary>
    /// Forwards projectile weapon impact FX. These bullets have a Bullet component
    /// and a FastProjectile component; on collision, Bullet.onCollide is called.
    /// </summary>
    [HarmonyPatch(typeof(Bullet), "onCollide", typeof(Collider), typeof(Vector3))]
    public static class BulletFXSyncPatch
    {
        // __state: a player's bullet met a character (enemy or a player's stand-in).
        private static void Prefix(Bullet __instance, Collider collider, Vector3 hitPoint, out bool __state)
        {
            __state = false;
            var net = ModRuntime.Network;
            if (net == null || net.Role == NetworkRole.Offline) return;

            if (__instance.objectThatSpawnedMe != null) return;
            if (collider == null) return;

            int layer = collider.gameObject.layer;
            if (layer == 11 || layer == 21)
            {
                __state = true;
                return;
            }
            if (layer != 0 && layer != 15) return;

            Quaternion fxRot = Quaternion.Euler(90f, __instance.transform.eulerAngles.y, 0f);
            net.SendBulletImpact(new BulletImpactMessage
            {
                PrefabName = "bullet_hit_1",
                PoolName = "FX",
                PosX = hitPoint.x,
                PosY = hitPoint.y,
                PosZ = hitPoint.z,
                RotX = fxRot.eulerAngles.x,
                RotY = fxRot.eulerAngles.y,
                RotZ = fxRot.eulerAngles.z,
                Scale = InstalledGame.IsNightmare ? 1.2f : 1f
            });
        }

        /// <summary>
        /// Vanilla rolls the splat's turn inside onCollide: send the splat it really spawned, so
        /// every player sees it turned the same way (and none when vanilla spawned none).
        /// </summary>
        private static void Postfix(Vector3 hitPoint, bool __state)
        {
            if (!__state) return;
            var net = ModRuntime.Network;
            if (net == null || net.Role == NetworkRole.Offline) return;

            var pool = PathologicalGames.PoolManager.Pools["FX"];
            if (pool == null) return;
            // The splat is the newest spawn; the bullet itself was despawned after it.
            for (int i = pool.Count - 1, seen = 0; i >= 0 && seen < 4; i--, seen++)
            {
                Transform t = pool[i];
                if (t == null || !t.name.StartsWith("Shotsplat1", System.StringComparison.Ordinal)) continue;
                if ((t.position - hitPoint).sqrMagnitude > 1f) continue;
                Vector3 e = t.rotation.eulerAngles;
                net.SendBulletImpact(new BulletImpactMessage
                {
                    PrefabName = "Shotsplat1",
                    PoolName = "FX",
                    PosX = hitPoint.x,
                    PosY = hitPoint.y,
                    PosZ = hitPoint.z,
                    RotX = e.x,
                    RotY = e.y,
                    RotZ = e.z,
                    Scale = InstalledGame.IsNightmare ? Mathf.Clamp(t.localScale.x > 0.5f ? t.localScale.x : 1.3f, 0.5f, 2f) : 1f
                });
                return;
            }
        }
    }
}
