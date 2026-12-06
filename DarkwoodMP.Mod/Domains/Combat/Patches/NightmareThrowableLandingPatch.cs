using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using DWMPHorde.Audio;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    internal sealed class NightmareThrowableFlight : MonoBehaviour
    {
        internal uint Id;
        internal int Owner;
        internal bool ClientCopy;
        internal bool ReboundEligible;
        internal bool Landed;
        internal bool DestroyQueued;
        internal bool Rebound;
        internal bool Water;
        internal bool SwamperGas;
        internal int ImpactVictim;
        internal int GrantRecipient;
        internal string ImpactItem;
        internal readonly List<GameObject> Gasoline = new List<GameObject>(3);

        private void OnDestroy() => NightmareThrowableLandingPatch.Forget(this);
    }

    [HarmonyPatch(typeof(ThrownItem), nameof(ThrownItem.onCollide), typeof(Collider), typeof(Vector3))]
    internal static class NightmareThrowableLandingPatch
    {
        private static readonly Dictionary<(int, uint), NightmareThrowableFlight> Copies = new();
        private static readonly Dictionary<int, uint> Cookoffs = new();
        private static readonly HashSet<ThrownItem> LandedRecoverables = new();
        private static readonly AccessTools.FieldRef<Explodes, bool> Activated =
            AccessTools.FieldRefAccess<Explodes, bool>("activated");
        private static uint _nextId; // process-scoped: avoids reusing projectile ids after reconnect
        private static NightmareThrowableFlight _landing; // process-scoped: restored by Finalizer

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        internal static void Reset()
        {
            Copies.Clear();
            Cookoffs.Clear();
            LandedRecoverables.Clear();
        }

        internal static bool AcceptCookoff(int owner, uint id)
        {
            if (id == 0 || (Cookoffs.TryGetValue(owner, out uint last) && last >= id)
                || !PeerItemPresence.TryDebit(owner, "noiseLure"))
                return false;
            Cookoffs[owner] = id;
            return true;
        }

        internal static void ClearPeer(int owner) => Cookoffs.Remove(owner);

        internal static bool IsTracked(ThrownItem item) => InstalledGame.IsNightmare && item != null
            && item.TryGetComponent(out NightmareThrowableFlight flight) && flight.Id != 0;

        internal static bool HasLanded(GameObject go)
            => go.TryGetComponent(out NightmareThrowableFlight flight) && flight.Landed;

        internal static uint TrackNew(GameObject go, int owner, bool clientCopy, bool recoverable = false)
        {
            if ((!InstalledGame.IsNightmare && !recoverable) || go == null || !go.TryGetComponent(out ThrownItem _)
                || PersonalPads.Contains(go.transform))
                return 0;
            uint id = ++_nextId;
            Track(go, owner, id, clientCopy);
            return id;
        }

        internal static void Track(GameObject go, int owner, uint id, bool clientCopy, bool reboundEligible = false)
        {
            if (id == 0 || go == null || !go.TryGetComponent(out ThrownItem _))
                return;
            if (!go.TryGetComponent(out NightmareThrowableFlight flight))
                flight = go.AddComponent<NightmareThrowableFlight>();
            else
                Forget(flight);
            flight.Id = id;
            flight.Owner = owner;
            flight.ClientCopy = clientCopy;
            flight.ReboundEligible = reboundEligible;
            flight.Landed = flight.DestroyQueued = flight.Rebound = flight.Water = flight.SwamperGas = false;
            flight.ImpactVictim = flight.GrantRecipient = 0;
            flight.ImpactItem = null;
            flight.Gasoline.Clear();
            if (clientCopy)
                Copies[(owner, id)] = flight;
        }

        internal static void Forget(NightmareThrowableFlight flight)
        {
            var key = (flight.Owner, flight.Id);
            if (Copies.TryGetValue(key, out var registered) && registered == flight)
                Copies.Remove(key);
            LandedRecoverables.Remove(flight.GetComponent<ThrownItem>());
            flight.Id = 0;
        }

        private sealed class LandingState
        {
            internal NightmareThrowableFlight Flight;
            internal NightmareThrowableFlight Previous;
            internal bool WasActivated;
        }

        [HarmonyPriority(Priority.First)]
        private static bool Prefix(ThrownItem __instance, Collider __0, out LandingState __state)
        {
            __state = null;
            if (!IsTracked(__instance) || !NetGuard.Connected(out _))
                return true;
            var flight = __instance.GetComponent<NightmareThrowableFlight>();
            if (flight.ClientCopy)
                return false;
            if (!__instance.thrown || flight.Landed)
                return true;
            __state = new LandingState
            {
                Flight = flight,
                Previous = _landing,
                WasActivated = __instance.TryGetComponent(out Explodes explosion) && Activated(explosion)
            };
            _landing = flight;
            flight.ImpactVictim = __0 != null && __0.TryGetComponent(out RemotePlayerProxy victim) ? victim.PlayerId : 0;
            return true;
        }

        private static void Finalizer(ThrownItem __instance, LandingState __state, Exception __exception)
        {
            if (__state == null)
                return;
            var flight = __state.Flight;
            _landing = __state.Previous;
            if (__exception != null || !NetGuard.ConnectedHost(out var net))
                return;
            flight.Landed = true;
            var at = __instance.transform.position;
            Explodes explosion = __instance.GetComponent<Explodes>();
            bool exploded = explosion != null && !__state.WasActivated && Activated(explosion);
            Rigidbody body = __instance.GetComponent<Rigidbody>();
            bool knifeConsumed = flight.Rebound || (flight.GrantRecipient > 0 && string.IsNullOrEmpty(flight.ImpactItem));
            bool destroyed = flight.DestroyQueued || __instance.destroyOnLand || knifeConsumed
                || (exploded && explosion.destroyOnExplode);
            Location location = flight.Gasoline.Count > 0 ? Location.getSubAtPos(at) ?? Location.getAtPos(at) : null;
            int transientGasoline = 0;
            float transientScale = 0f;
            foreach (GameObject gas in flight.Gasoline)
            {
                if (gas != null && !NightmareLocationMutations.RecordThrownGasoline(net, location, gas))
                {
                    transientGasoline++;
                    transientScale = gas.transform.localScale.x;
                }
            }
            var result = new ThrowableLandMessage
            {
                ThrowId = flight.Id, OwnerId = flight.Owner, X = at.x, Y = at.y, Z = at.z,
                Yaw = __instance.transform.eulerAngles.y, BurnRadius = __instance.burnRadius,
                Water = flight.Water, Destroyed = destroyed, Rebound = flight.Rebound,
                GrantRecipient = flight.GrantRecipient, ImpactItem = flight.ImpactItem,
                Stick = __instance.stickOnCollide && body != null && body.isKinematic,
                SwamperGas = flight.SwamperGas,
                GasolineCount = (byte)transientGasoline,
                GasolineScale = transientScale,
                CollideSound = NightmareCampaignPolicy.ThrowableSinks(flight.Water, __instance.damage) ? null : __instance.collideSound,
                ExplosionPrefab = exploded ? explosion.explosionPrefab?.name : null,
                ExplosionSound = exploded ? explosion.explodeSound : null
            };
            if (destroyed)
                WorldPhysicsSyncService.HostNoteRemovedSinceSave(new WorldObjectRemovedMessage
                {
                    PosX = at.x, PosY = at.y, PosZ = at.z, ObjectName = __instance.gameObject.name,
                    Mode = WorldObjectRemovedMessage.ModeRemove
                });
            else if (!InvItemClass.isNull(RecoverableItem(__instance)))
                LandedRecoverables.Add(__instance);
            net.SendToPeersInWorld(NetMessageType.ThrowableLand, result.Serialize, DeliveryMethod.ReliableOrdered);
            if (ModRuntime.VerboseLogging)
                ModRuntime.LegacyInfo($"[ThrowableLand] host owner={result.OwnerId} id={result.ThrowId} water={result.Water} destroyed={result.Destroyed}");
            flight.Gasoline.Clear();
        }

        internal static void SendLandedTo(LanNetworkManager net, int playerId)
        {
            LandedRecoverables.RemoveWhere(item => item == null);
            foreach (ThrownItem thrown in LandedRecoverables)
            {
                InvItemClass item = RecoverableItem(thrown);
                if (InvItemClass.isNull(item))
                    continue;
                Vector3 at = thrown.transform.position;
                var msg = new ThrowableSpawnMessage
                {
                    ItemType = item.type, PosX = at.x, PosY = at.y, PosZ = at.z, AimY = thrown.transform.eulerAngles.y,
                    FlareAge = -1f, Recoverable = true, Durability = item.durability,
                    Upgrades = InvItemUpgradeWire.CollectNames(item), RecoverableExtras = InvItemTransferApply.CaptureExtras(item)
                };
                net.SendToPlayer(playerId, NetMessageType.ThrowableSpawn, msg.Serialize, DeliveryMethod.ReliableOrdered);
            }
        }

        private static InvItemClass RecoverableItem(ThrownItem thrown)
        {
            var slots = thrown.GetComponent<Inventory>()?.slots;
            InvItemClass stored = slots?.Count > 0 ? slots[0].invItem : null;
            return stored?.baseClass?.recoverableAfterThrown == true ? stored : null;
        }

        internal static bool CaptureLandingSpawn(GameObject go, string path)
        {
            if (_landing == null || go == null)
                return false;
            if (path == "FX/WaterRipple_itemThrownIn")
                _landing.Water = true;
            else if (path == "Items/Gasoline")
                _landing.Gasoline.Add(go);
            else if (string.Equals(path, "items/gas_flamable", StringComparison.OrdinalIgnoreCase))
                _landing.SwamperGas = true;
            else
                return false;
            return true;
        }

        internal static void NoteDestroy(GameObject go)
        {
            if (_landing != null && _landing.gameObject == go)
                _landing.DestroyQueued = true;
        }

        internal static void PublishFuse(Explodes bomb, LanNetworkManager net)
        {
            if (!bomb.TryGetComponent(out NightmareThrowableFlight flight) || flight.Id == 0 || !Activated(bomb))
                return;
            Vector3 pos = bomb.transform.position;
            var msg = new ThrowableLandMessage
            {
                ThrowId = flight.Id, OwnerId = flight.Owner,
                X = pos.x, Y = pos.y, Z = pos.z, Yaw = bomb.transform.eulerAngles.y,
                Destroyed = bomb.destroyOnExplode, ExplosionPrefab = bomb.explosionPrefab?.name,
                ExplosionSound = bomb.explodeSound,
            };
            net.SendToPeersInWorld(NetMessageType.ThrowableLand, msg.Serialize, DeliveryMethod.ReliableOrdered);
            if (ModRuntime.VerboseLogging)
                ModRuntime.LegacyInfo($"[ThrowableLand] fuse owner={msg.OwnerId} id={msg.ThrowId} destroyed={msg.Destroyed}");
        }

        internal static void Receive(ThrowableLandMessage msg)
        {
            if (!NetGuard.Connected(out var net) || net.Role != NetworkRole.Client
                || msg.ThrowId == 0 || !CombatAuthorityPolicy.IsFinitePosition(msg.X, msg.Y, msg.Z))
                return;
            Copies.TryGetValue((msg.OwnerId, msg.ThrowId), out var copy);
            ThrownItem item = copy != null ? copy.GetComponent<ThrownItem>() : null;
            var at = new Vector3(msg.X, msg.Y, msg.Z);
            if (ModRuntime.VerboseLogging)
                ModRuntime.LegacyInfo($"[ThrowableLand] applied owner={msg.OwnerId} id={msg.ThrowId} water={msg.Water} destroyed={msg.Destroyed}");
            if (!InstalledGame.IsNightmare)
            {
                if (item == null)
                    return;
                if (msg.Destroyed)
                {
                    EnemyAttackSender.Despawn(item.transform);
                    return;
                }
                // The host's copy stuck into different geometry; unparent from whatever door or
                // prop this copy hit locally and settle it at the host's resting place.
                if (!msg.Stick)
                    return;
                if (item.transform.parent != null)
                    item.transform.SetParent(null, worldPositionStays: true);
                item.transform.SetPositionAndRotation(at, Quaternion.Euler(90f, msg.Yaw, 0f));
                copy.Landed = true;
                ApplyGrounded(item, msg);
                if (ModRuntime.VerboseLogging)
                    ModRuntime.LegacyInfo($"[ThrowableLand] vanilla copy settled owner={msg.OwnerId} id={msg.ThrowId} at {at}");
                return;
            }
            var rot = Quaternion.Euler(90f, msg.Yaw, 0f);
            if (msg.Water)
            {
                Core.AddPrefab("FX/WaterRipple_itemThrownIn", at, Quaternion.Euler(90f, 0f, 0f), null);
                AudioController.Play("itemThrownInWater", at);
            }
            if (msg.SwamperGas)
            {
                GameObject cloud = Core.AddPrefab("items/gas_flamable", at, rot, null);
                if (cloud != null && cloud.TryGetComponent(out WaitAndDie timer))
                {
                    timer.longevity = 3f;
                    timer.fadeTime = 2.5f;
                }
            }
            for (int i = 0; i < msg.GasolineCount && i < 3; i++)
            {
                GameObject gas = Core.AddPrefab("Items/Gasoline", at, Quaternion.Euler(90f, 0f, 0f), null);
                if (gas != null && msg.GasolineScale > 0f)
                {
                    Vector3 size = gas.transform.localScale;
                    gas.transform.localScale *= msg.GasolineScale / size.x;
                    if (gas.TryGetComponent(out tk2dSprite sprite))
                        sprite.color = Color.black;
                }
            }
            if (!string.IsNullOrEmpty(msg.CollideSound))
                AudioController.Play(msg.CollideSound, at);
            if (item != null)
            {
                if (copy.Landed && !msg.Destroyed && string.IsNullOrEmpty(msg.ExplosionPrefab)
                    && string.IsNullOrEmpty(msg.ExplosionSound))
                    return;
                copy.Landed = true;
                item.transform.SetPositionAndRotation(at, rot);
                if (msg.Rebound && msg.OwnerId == net.LocalPlayerId)
                    GrantKnife(item, preferHotbar: true);
                else if (msg.GrantRecipient == net.LocalPlayerId && string.IsNullOrEmpty(msg.ImpactItem))
                    GrantKnife(item, preferHotbar: false);
            }
            if (msg.GrantRecipient == net.LocalPlayerId && !string.IsNullOrEmpty(msg.ImpactItem))
                Player.Instance?.Inventory?.addItemTypeToPlayer(msg.ImpactItem, 1, dropIfNoRoom: true);
            if (!string.IsNullOrEmpty(msg.ExplosionSound))
                ExplosionSound.Play(msg.ExplosionSound, at);
            if (!string.IsNullOrEmpty(msg.ExplosionPrefab))
            {
                Explodes explosion = item != null ? item.GetComponent<Explodes>() : null;
                if (explosion?.explosionPrefab != null)
                    Core.AddPrefab(explosion.explosionPrefab, at, Quaternion.Euler(90f, 0f, 0f), null);
                else
                    WorldPhysicsSyncService.SpawnExplosionVisual(at, "", msg.ExplosionPrefab, "");
            }
            if (item == null)
                return;
            bool knifeConsumed = msg.Rebound || (msg.GrantRecipient > 0 && string.IsNullOrEmpty(msg.ImpactItem));
            if (msg.Destroyed || knifeConsumed)
            {
                EnemyAttackSender.Despawn(item.transform);
                return;
            }
            ApplyGrounded(item, msg);
        }

        private static void ApplyGrounded(ThrownItem item, ThrowableLandMessage msg)
        {
            item.thrown = false;
            item.onGround = true;
            item.burnRadius = msg.BurnRadius;
            Rigidbody body = item.GetComponent<Rigidbody>();
            if (body != null)
            {
                body.drag = body.angularDrag = 15f;
                body.velocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.isKinematic = msg.Stick;
            }
            tk2dSpriteAnimator animator = item.GetComponent<tk2dSpriteAnimator>();
            if (animator != null)
            {
                if (!string.IsNullOrEmpty(item.animToPlayOnLand))
                    animator.Play(item.animToPlayOnLand);
                animator.Stop();
            }
            if (item.removeColliderOnLand && item.TryGetComponent(out Collider collider))
            {
                collider.isTrigger = true;
                var pos = item.transform.position;
                item.transform.position = new Vector3(pos.x, Core.getYpos(PosType.items1), pos.z);
            }
            Singleton<WorldGrid>.Instance?.registerToNode(item.gameObject);
        }

        private static void GrantKnife(ThrownItem source, bool preferHotbar)
        {
            Player player = Player.Instance;
            var slots = source.GetComponent<Inventory>()?.slots;
            var knife = slots?.Count > 0 ? slots[0].invItem : null;
            if (player?.Inventory == null || InvItemClass.isNull(knife))
                return;
            InvSlot slot = (preferHotbar ? player.Hotbar?.getNextFreeSlot() : null) ?? player.Inventory.getNextFreeSlot();
            if (slot != null)
                slot.createItem(knife, 1);
            else
            {
                // A free slot was available when the throw was accepted. If it has since filled,
                // send the recovered item through the normal dropped-inventory path.
                player.spawnDroppedInvItem(knife);
            }
            if (ModRuntime.VerboseLogging)
                ModRuntime.LegacyInfo($"[ThrowableLand] granted {knife.type} dur={knife.durability:F0} back to thrower");
        }

        private static RemotePlayerProxy RemoteOwner()
        {
            ThrownItem thrown = ThrownItemLandScope.Current;
            return thrown?.objectThatSpawnedMe?.GetComponentInParent<RemotePlayerProxy>();
        }

        private static int ActorBeatBoth(string key)
        {
            if (RemoteOwner() != null)
                return _landing?.ReboundEligible == true ? 1 : 0;
            return _landing?.Owner == 0 ? 0 : PlayerPrefs.GetInt(key);
        }

        private static bool ReboundRoom(Inventory hotbar)
            => RemoteOwner() != null ? _landing?.ReboundEligible == true : hotbar.hasFreeSlots();

        private static InvItemClass ReboundKnife(Inventory hotbar, InvItemClass item, bool addSlot)
        {
            if (_landing != null && RemoteOwner() != null)
            {
                _landing.Rebound = true;
                return item;
            }
            return hotbar.addItem(item, addSlot);
        }

        private static InvItemClass StickKnife(Inventory inventory, InvItemClass item, bool addSlot)
        {
            if (_landing != null && _landing.ImpactVictim > 0)
            {
                if (!InvItemClass.isNull(item))
                    _landing.GrantRecipient = _landing.ImpactVictim;
                return item;
            }
            return inventory?.addItem(item, addSlot);
        }

        private static void HitFromCollision(CharBase target, float damage, Transform source,
            bool cut, bool byPlayer, bool interrupt, bool normal, bool red, bool sound, bool blood)
        {
            if (target != null && _landing != null && target.TryGetComponent(out RemotePlayerProxy proxy)
                && NetGuard.ConnectedHost(out var net))
            {
                bool sweater = (net.GetOrCreateState(proxy.PlayerId).NightmareFlags & PlayerStateMessage.NightmareFlagBlastSweater) != 0;
                ThrownItem thrown = _landing.GetComponent<ThrownItem>();
                if ((net.GetOrCreateState(proxy.PlayerId).NightmareFlags & PlayerStateMessage.NightmareFlagFreeBagSlot) != 0)
                {
                    if (thrown.stickOnCollide && thrown.damage == 6 && thrown.name == "Knife_thrown"
                        && UnityEngine.Random.value < 0.5f)
                        _landing.ImpactItem = "nail";
                    else if (!thrown.stickOnCollide && thrown.name == "Bottle_thrown" && UnityEngine.Random.value < 0.65f)
                        _landing.ImpactItem = "brokenGlass";
                    if (_landing.ImpactItem != null)
                        _landing.GrantRecipient = proxy.PlayerId;
                }
                damage = NightmareCampaignPolicy.ThrowableImpactDamage(damage, thrown.damage, sweater);
                if (damage <= 0f)
                    return;
            }
            target.getHit(damage, source, cut, byPlayer, interrupt, normal, red, sound, blood);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var prefs = AccessTools.Method(typeof(PlayerPrefs), nameof(PlayerPrefs.GetInt), new[] { typeof(string) });
            var slots = AccessTools.Method(typeof(Inventory), nameof(Inventory.hasFreeSlots), Type.EmptyTypes);
            var add = AccessTools.Method(typeof(Inventory), nameof(Inventory.addItem), new[] { typeof(InvItemClass), typeof(bool) });
            var hit = AccessTools.Method(typeof(CharBase), nameof(CharBase.getHit), new[]
            {
                typeof(float), typeof(Transform), typeof(bool), typeof(bool), typeof(bool),
                typeof(bool), typeof(bool), typeof(bool), typeof(bool)
            });
            int beat = code.FindIndex(op => op.opcode == OpCodes.Ldstr && Equals(op.operand, "BeatBoth"));
            int directHit = code.FindLastIndex(op => op.Calls(hit));
            if (beat < 0 || directHit < 0 || !code[beat + 1].Calls(prefs))
                throw new InvalidOperationException("Nightmare projectile landing changed.");
            int room = code.FindIndex(beat + 1, op => op.Calls(slots));
            int rebound = code.FindIndex(beat + 1, op => op.Calls(add));
            int stick = code.FindIndex(op => op.Calls(add));
            if (room < 0 || rebound <= room || stick < 0 || stick >= directHit)
                throw new InvalidOperationException("Nightmare knife rebound changed.");
            Replace(code[stick], nameof(StickKnife));
            Replace(code[directHit], nameof(HitFromCollision));
            Replace(code[beat + 1], nameof(ActorBeatBoth));
            Replace(code[room], nameof(ReboundRoom));
            Replace(code[rebound], nameof(ReboundKnife));
            return code;
        }

        private static void Replace(CodeInstruction op, string method)
        {
            op.opcode = OpCodes.Call;
            op.operand = AccessTools.Method(typeof(NightmareThrowableLandingPatch), method);
        }
    }
}
