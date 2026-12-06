using System.Collections.Generic;
using DWMPHorde.Logging;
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
            // Wall sparks only. Blood (Shotsplat1) goes out tinted through the onCollide
            // splat and the getHit fallback instead; a white send here would win the
            // forward dedupe and paint every peer's kill white.
            if (prefab != "bullet_hit_1") return;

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
                Scale = InstalledGame.IsNightmare && prefab == "bullet_hit_1" ? 1.2f : 1f,
                TintSpriteR = 255,
                TintSpriteG = 255,
                TintSpriteB = 255,
                TintSpriteA = 255,
                TintMaterialR = 255,
                TintMaterialG = 255,
                TintMaterialB = 255,
                TintMaterialA = 255
            });
        }
    }

    /// <remarks>Applied from <see cref="CoreAddPrefabStringPatch"/> (one detour for all features).</remarks>
    public static class HitscanBloodPatch
    {
        private struct PendingBlood
        {
            public GameObject Go;
            public string Prefab;
            public Vector3 Position;
            public Quaternion Rotation;
            public float BaseScaleX;
        }

        internal static readonly Color32 WhiteTint = new Color32(255, 255, 255, 255); // process-scoped: immutable value

        /// <summary>True for real gore (bloodsplat and death-explosion splat prefabs), not pooled impact sparks.</summary>
        internal static bool IsBloodsplatPrefab(string prefab)
            => !string.IsNullOrEmpty(prefab)
                && (prefab.StartsWith("FX/Bloodsplats/", System.StringComparison.OrdinalIgnoreCase)
                    || prefab.StartsWith("FX/splats/", System.StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The tint the owner's game put on this gore instance (RN recolors its gore at
        /// spawn): tk2d sprite color first, then the renderer's material color. The material
        /// read is Reoccurring Nightmare only — vanilla never tints materials, and reading
        /// .material on a shared material would instantiate one per splat for nothing.
        /// Both reads are free when the tint is already there (no new instance is made).
        /// </summary>
        internal static void ReadGoreTint(GameObject go, out Color32 spriteTint, out Color32 matTint)
        {
            spriteTint = WhiteTint;
            matTint = WhiteTint;
            if (go == null)
                return;
            try
            {
                var sprite = go.GetComponent<tk2dBaseSprite>()
                    ?? go.GetComponentInChildren<tk2dBaseSprite>(includeInactive: true);
                if (sprite != null)
                    spriteTint = sprite.color;
                if (!InstalledGame.IsNightmare)
                    return;
                var renderer = go.GetComponent<Renderer>();
                var sharedMat = renderer != null ? renderer.sharedMaterial : null;
                if (sharedMat != null && sharedMat.HasProperty("_Color"))
                    matTint = sharedMat.color;
            }
            catch (System.Exception ex)
            {
                ModLog.Swallowed(ex);
            }
        }

        private static readonly List<PendingBlood> _pendingBlood = new List<PendingBlood>(8); // reset-in: Reset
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

        /// <summary>Session end: forget the last forwarded splat (dedupe window) and pending spawns.</summary>
        internal static void Reset()
        {
            _pendingBlood.Clear();
            _lastBloodForwardTime = -1f;
            _lastBloodForwardPos = Vector3.zero;
            _lastBloodForwardPrefab = null;
        }

        /// <summary>
        /// Records a blood splat spawned via Core.AddPrefab so LateUpdate can read any
        /// post-spawn localScale multiplier applied by the caller on the same frame.
        /// </summary>
        internal static void QueueSpawnedBlood(GameObject go, string prefab, Vector3 position, Quaternion quaternion)
        {
            if (go == null || string.IsNullOrEmpty(prefab)) return;
            var net = ModRuntime.Network;
            if (net == null || net.Role == NetworkRole.Offline) return;
            if (TraverseHack.ApplyingFromNetwork && OwnHitDepth == 0) return;
            if (!IsBloodPrefab(prefab)) return;
            if (_pendingBlood.Count >= 64) return;

            _pendingBlood.Add(new PendingBlood
            {
                Go = go,
                Prefab = prefab,
                Position = position,
                Rotation = quaternion,
                BaseScaleX = go.transform.localScale.x
            });
        }

        internal static bool HasPendingNear(string prefab, Vector3 position)
        {
            if (_pendingBlood.Count == 0 || string.IsNullOrEmpty(prefab)) return false;
            string full = NormalizeBloodPrefab(prefab);
            for (int i = 0; i < _pendingBlood.Count; i++)
            {
                if (NormalizeBloodPrefab(_pendingBlood[i].Prefab) == full
                    && Vector3.SqrMagnitude(position - _pendingBlood[i].Position) < 4f)
                    return true;
            }
            return false;
        }

        /// <summary>Flushes blood splats queued this frame after callers applied any scale multipliers.</summary>
        internal static void FlushPending()
        {
            if (_pendingBlood.Count == 0) return;
            int count = _pendingBlood.Count;
            PendingBlood[] batch = new PendingBlood[count];
            _pendingBlood.CopyTo(batch, 0);
            _pendingBlood.Clear();

            for (int i = 0; i < count; i++)
            {
                PendingBlood item = batch[i];
                float scale = 1f;
                if (item.Go != null && item.BaseScaleX > 0.001f)
                    scale = ComputeScaleRatio(item.Go.transform.localScale.x, item.BaseScaleX);
                Color32 spriteTint = WhiteTint;
                Color32 matTint = WhiteTint;
                if (item.Go != null && IsBloodsplatPrefab(item.Prefab))
                    ReadGoreTint(item.Go, out spriteTint, out matTint);
                TryForwardBlood(item.Prefab, item.Position, item.Rotation, spriteTint, matTint, scale);
            }
        }

        internal static float ComputeScaleRatio(float currentScaleX, float baseScaleX)
            => NightmareCampaignPolicy.ComputeBloodScaleRatio(currentScaleX, baseScaleX);

        /// <summary>
        /// The fresh pooled splat near <paramref name="position"/> (a spawn the AddPrefab hook
        /// never sees, so the queued flush has nothing for it), or null. Bounded scan of the
        /// newest pool entries only.
        /// </summary>
        internal static GameObject FindFreshPoolSplat(Vector3 position)
        {
            try
            {
                var pool = PathologicalGames.PoolManager.Pools["FX"];
                if (pool == null) return null;
                for (int i = pool.Count - 1, seen = 0; i >= 0 && seen < 8; i--, seen++)
                {
                    Transform t = pool[i];
                    if (t == null) continue;
                    if (!t.name.StartsWith("Shotsplat", System.StringComparison.Ordinal)) continue;
                    if ((t.position - position).sqrMagnitude > 4f) continue;
                    return t.gameObject;
                }
            }
            catch (System.Exception ex) { ModLog.Swallowed(ex); /* no pool, no tint */ }
            return null;
        }

        private static bool IsBloodPrefab(string prefab)
            => prefab.StartsWith("FX/Bloodsplats/", System.StringComparison.OrdinalIgnoreCase)
                || prefab.StartsWith("FX/splats/", System.StringComparison.OrdinalIgnoreCase)
                || prefab.Equals("Shotsplat1", System.StringComparison.OrdinalIgnoreCase);

        private static string NormalizeBloodPrefab(string prefab)
        {
            if (prefab.StartsWith("FX/", System.StringComparison.OrdinalIgnoreCase))
                return prefab;
            if (!string.Equals(prefab, _shortPrefab, System.StringComparison.Ordinal))
            {
                _shortPrefab = prefab;
                _shortPrefabFull = "FX/Bloodsplats/" + prefab;
            }
            return _shortPrefabFull;
        }

        /// <summary>
        /// Shared by Core.AddPrefab postfix flush and Character.getHit postfix so melee/hitscan
        /// entity blood (Shotsplat_stay) always reaches peers with its true scale and tint.
        /// The tint rides along because a runtime recolor (RN's red gore) lives on the
        /// spawned instance, which the receiving machine never runs.
        /// </summary>
        internal static void TryForwardBlood(string prefab, Vector3 position, Quaternion quaternion, Color32 spriteTint, Color32 matTint, float scale = 1f)
        {
            var net = ModRuntime.Network;
            if (net == null || net.Role == NetworkRole.Offline) return;
            if (TraverseHack.ApplyingFromNetwork && OwnHitDepth == 0) return;
            if (string.IsNullOrEmpty(prefab)) return;
            if (!IsBloodPrefab(prefab))
                return;

            string fullPrefab = NormalizeBloodPrefab(prefab);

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
                Scale = Mathf.Clamp(scale, 0.5f, 2f),
                TintSpriteR = spriteTint.r,
                TintSpriteG = spriteTint.g,
                TintSpriteB = spriteTint.b,
                TintSpriteA = spriteTint.a,
                TintMaterialR = matTint.r,
                TintMaterialG = matTint.g,
                TintMaterialB = matTint.b,
                TintMaterialA = matTint.a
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
            if (HitscanBloodPatch.HasPendingNear(prefab, __instance.transform.position))
                return;
            // No spawned instance in hand on this path (a pooled spawn the AddPrefab hook
            // never sees): read the tint off the fresh splat instead of painting it white.
            Color32 spriteTint = HitscanBloodPatch.WhiteTint, matTint = HitscanBloodPatch.WhiteTint;
            GameObject fresh = HitscanBloodPatch.FindFreshPoolSplat(__instance.transform.position);
            if (fresh != null)
                HitscanBloodPatch.ReadGoreTint(fresh, out spriteTint, out matTint);
            HitscanBloodPatch.TryForwardBlood(
                prefab,
                __instance.transform.position,
                Quaternion.Euler(90f, y, 0f),
                spriteTint,
                matTint,
                InstalledGame.IsNightmare ? 1.6f : 1f);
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
                Scale = InstalledGame.IsNightmare ? 1.2f : 1f,
                TintSpriteR = 255,
                TintSpriteG = 255,
                TintSpriteB = 255,
                TintSpriteA = 255,
                TintMaterialR = 255,
                TintMaterialG = 255,
                TintMaterialB = 255,
                TintMaterialA = 255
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
                // The pooled instance carries the runtime tint (RN's red gore): send it,
                // not prefab-default white, or peers get a white burst for a red kill.
                Color32 spriteTint = HitscanBloodPatch.WhiteTint, matTint = HitscanBloodPatch.WhiteTint;
                try { HitscanBloodPatch.ReadGoreTint(t.gameObject, out spriteTint, out matTint); }
                catch (System.Exception ex) { ModLog.Swallowed(ex); /* fall back to white */ }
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
                    Scale = InstalledGame.IsNightmare ? 1.3f : 1f,
                    TintSpriteR = spriteTint.r,
                    TintSpriteG = spriteTint.g,
                    TintSpriteB = spriteTint.b,
                    TintSpriteA = spriteTint.a,
                    TintMaterialR = matTint.r,
                    TintMaterialG = matTint.g,
                    TintMaterialB = matTint.b,
                    TintMaterialA = matTint.a
                });
                return;
            }
        }
    }
}
