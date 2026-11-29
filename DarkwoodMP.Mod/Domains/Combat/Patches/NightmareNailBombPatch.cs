using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>The overhaul turns the vanilla NoiseLure prefab into a timed Nail Bomb.</summary>
    [HarmonyPatch(typeof(WaitAndDie), "Update")]
    internal static class NightmareNailBombPatch
    {
        private const string ItemType = "noiseLure";
        private const string ProjectileName = "NoiseLure";
        internal const string FragmentPath = "items/knife_thrown";

        private static GameObject _heldBomb; // process-scoped: only set during WaitAndDie.Update
        private static readonly AccessTools.FieldRef<WaitAndDie, float> StartedAt =
            AccessTools.FieldRefAccess<WaitAndDie, float>("timeStarted");

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        internal static bool IsBomb(string itemType) => InstalledGame.IsNightmare && itemType == ItemType;

        internal static float? RemainingFuse(string itemType, GameObject projectile)
        {
            if (!IsBomb(itemType) || projectile == null)
                return null;
            WaitAndDie timer = projectile.GetComponent<WaitAndDie>();
            if (timer == null || !timer.waitingForDeath)
                return null;
            float now = timer.timeScaleIndependent ? Time.unscaledTime : Time.time;
            return Mathf.Clamp(timer.longevity - (now - StartedAt(timer)), 0f, timer.longevity);
        }

        internal static void ApplyFuse(GameObject projectile, float? remaining)
        {
            projectile.name = ProjectileName;
            WaitAndDie timer = projectile.GetComponent<WaitAndDie>();
            if (timer != null && remaining.HasValue && !float.IsNaN(remaining.Value) && !float.IsInfinity(remaining.Value))
                timer.longevity = Mathf.Clamp(remaining.Value, 0f, timer.longevity);
        }

        private static void Prefix(WaitAndDie __instance, out GameObject __state)
        {
            __state = _heldBomb;
            GameObject go = __instance.gameObject;
            _heldBomb = Player.Instance != null && Player.Instance.heldItem == go && go.name == ProjectileName
                ? go : null;
        }

        private static void Finalizer(GameObject __state) => _heldBomb = __state;

        private static int TakeHeldBomb(Inventory hotbar, string type, int amount)
        {
            if (_heldBomb != null && NetGuard.Connected(out var net) && net.Role == NetworkRole.Client
                && !PersonalPads.Contains(_heldBomb.transform))
            {
                PeerItemPresence.SendLocalChange(ItemType, 0);
                SendCookoff(net, _heldBomb);
            }
            return hotbar.removeItemAmount(type, amount);
        }

        private static void SendCookoff(LanNetworkManager net, GameObject go)
        {
            if (!go.TryGetComponent(out ThrownItem thrown))
                return;
            thrown.objectThatSpawnedMe = Player.Instance.transform;
            Vector3 pos = go.transform.position;
            uint id = NightmareThrowableLandingPatch.TrackNew(go, net.LocalPlayerId, net.Role == NetworkRole.Client);
            net.SendThrowableSpawn(new ThrowableSpawnMessage
            {
                ItemType = ItemType, PosX = pos.x, PosY = pos.y, PosZ = pos.z,
                BombCookoff = true, ThrowId = id, FlareAge = -1f
            });
        }

        private static void Detonate(Explodes bomb)
        {
            var net = ModRuntime.Network;
            if (net != null && net.IsConnected && !PersonalPads.Contains(bomb.transform.position))
            {
                if (_heldBomb == bomb.gameObject)
                {
                    var player = Player.Instance;
                    var thrown = bomb.GetComponent<ThrownItem>();
                    if (player != null && thrown != null)
                    {
                        // The ordinary explosion message requires a target Explodes. The bomb
                        // only creates one at detonation, so peers need a copy of the projectile.
                        thrown.objectThatSpawnedMe = player.transform;
                        bomb.objectThatSpawnedMe = player.transform;
                        if (net.Role == NetworkRole.Client)
                            return;
                        SendCookoff(net, bomb.gameObject);
                    }
                }
                else if (WorldPhysicsSyncService.IsMutedThrownFx(bomb.gameObject))
                {
                    // The initial mute ran before WaitAndDie created this Explodes component.
                    WorldPhysicsSyncService.MuteThrownCombat(bomb.gameObject);
                }
            }
            bomb.onActivate();
            if (net != null && net.Role == NetworkRole.Host && net.IsConnected)
                NightmareThrowableLandingPatch.PublishFuse(bomb, net);
        }

        internal static bool IsFragment(Explodes bomb, UnityEngine.Object prefab)
            => InstalledGame.IsNightmare && bomb != null && bomb.name == ProjectileName
                && prefab != null && prefab.name == "Knife_thrown";

        internal static void SpawnFragmentVisual(Vector3 pos, Quaternion rot)
        {
            // Called from the receive path. This copy mirrors the host's shrapnel look and
            // lifetime while the host's projectile deals damage.
            GameObject go = Core.AddPrefab(FragmentPath, pos, rot, null, false);
            if (go == null)
                return;
            ThrownItem thrown = go.GetComponent<ThrownItem>();
            if (thrown == null)
                return;
            thrown.initialVelocity = 1200f;
            thrown.fireOnCollideOnAnyCollision = true;
            thrown.thrown = true;
            thrown.flyTime = 3f;
            thrown.ignorePlayerCollisions = false;
            thrown.destroyOnLand = true;
            var sprite = go.GetComponent<tk2dSprite>();
            if (sprite != null)
                sprite.color = new Color(1f, 0.5f, 0.5f, 1f);
            go.transform.localScale *= 0.7f;
            UnityEngine.Object.Destroy(go.GetComponent<Selectable>());
            WorldPhysicsSyncService.MuteThrownCombat(go);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var activate = AccessTools.Method(typeof(Explodes), nameof(Explodes.onActivate), Type.EmptyTypes);
            int call = code.FindIndex(op => op.Calls(activate));
            if (call < 0 || code.FindLastIndex(op => op.Calls(activate)) != call)
                throw new InvalidOperationException("Reoccurring Nightmare Nail Bomb detonation hook did not match v1.1g.");
            code[call].opcode = OpCodes.Call;
            code[call].operand = AccessTools.Method(typeof(NightmareNailBombPatch), nameof(Detonate));
            var debit = AccessTools.Method(typeof(Inventory), nameof(Inventory.removeItemAmount),
                new[] { typeof(string), typeof(int) });
            int firstDebit = code.FindIndex(op => op.Calls(debit));
            if (firstDebit < 0 || firstDebit >= call)
                throw new InvalidOperationException("Reoccurring Nightmare held bomb debit changed.");
            code[firstDebit].opcode = OpCodes.Call;
            code[firstDebit].operand = AccessTools.Method(typeof(NightmareNailBombPatch), nameof(TakeHeldBomb));
            return code;
        }
    }
}
