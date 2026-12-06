using System;
using System.Collections.Generic;
using DWMPHorde.Config;
using UnityEngine;

namespace DWMPHorde.Players
{
    /// <summary>
    /// Network-driven proxy that mimics a remote player's position, animation, and collision.
    /// </summary>
    public sealed partial class RemotePlayerProxy : MonoBehaviour
    {

        /// <summary>
        /// Applies a network state snapshot to the proxy (position, animation, vault state).
        /// </summary>
        public void ApplyNetworkState(PlayerStateNet state)
        {
            // In a solo dream each player is in its own copy: a body in this player's copy is
            // not there. It waits below the world, as before its first state, out of sight,
            // out of every trigger and every creature's reach, until it is somewhere else.
            // So does a player that woke up by its own exit while its wake-up still reports the pad.
            if (Sync.SeparateDream.HidesBody(state.Position)
                || Sync.DreamExit.HidesLeaverBody(PlayerId, state.Position))
                state.Position = AbsentPosition;
            _targetRotationY = state.TorsoFacingY;
            _hasState = true;

            if (!_freezePosition && !_coHeld)
            {
                _targetPosition = state.Position;

                // Snap on first state or large teleports (outside location load: world → bunker/village).
                // Pure lerp left proxies kilometers off-map for seconds after loading screens.
                if (_rb != null)
                {
                    if (_firstState)
                    {
                        _firstState = false;
                        PlaceAt(state.Position);
                    }
                    else
                    {
                        Vector3 flat = _rb.position - state.Position;
                        flat.y = 0f;
                        bool farXz = flat.sqrMagnitude > 150f * 150f;
                        bool farY = Mathf.Abs(_rb.position.y - state.Position.y) > 40f;
                        if (farXz || farY)
                            PlaceAt(state.Position);
                    }
                }
                else if (_firstState)
                {
                    _firstState = false;
                }
                _timeline.Add(state.Sequence, Time.unscaledTime, state.Position.x, state.Position.y, state.Position.z,
                    state.Velocity.x, state.Velocity.z);
            }

            _anim?.ApplyNetworkSnapshot(
                state.Locomotion, state.FlipX, state.LegFacingY,
                state.ReverseLegs, state.TorsoFacingY, state.TorsoClip, state.LegsClip, state.CurrentFrame);

            bool nowVaulting = state.TorsoClip == "JumpWindow";
            if (nowVaulting)
            {
                _vaultFinishing = false;
                if (!_isVaulting)
                    BeginVaulting();
            }
            else if (_isVaulting && !_vaultFinishing)
            {
                // The pose timeline plays back Delay behind the newest packet. Wait until the
                // played-back body finishes crossing the window before re-enabling colliders,
                // otherwise the window collider catches the proxy on the near side and blocks it
                // until BlockedSnapSeconds teleports it across.
                if (_timeline.Count > 0 && _timeline.LastRenderTime < _timeline.NewestTime)
                {
                    _vaultFinishing = true;
                    _vaultEndPoseTime = _timeline.NewestTime;
                    _vaultFinishDeadline = Time.unscaledTime + RemotePoseTimeline.DelayMax + 0.15f;
                }
                else
                {
                    EndVaulting();
                }
            }
        }

        private void BeginVaulting()
        {
            _isVaulting = true;
            if (_cachedColliders != null)
            {
                for (int i = 0; i < _cachedColliders.Length; i++)
                {
                    if (_cachedColliders[i] != null)
                        _cachedColliders[i].enabled = false;
                }
            }
            _ignoreDirty = true;
        }

        private void EndVaulting()
        {
            _isVaulting = false;
            _vaultFinishing = false;
            bool allowEnable = _cachedCharBase == null || _cachedCharBase.alive;
            if (_cachedColliders != null && allowEnable)
            {
                for (int i = 0; i < _cachedColliders.Length; i++)
                {
                    if (_cachedColliders[i] != null)
                        _cachedColliders[i].enabled = true;
                }
            }
            // Unity dropped the pushables' ignores with the colliders: set again next step.
            _ignoreDirty = true;
            if (allowEnable)
                IgnoreBodiesInside(Vector3.zero);
        }

        /// <summary>Where a body that is not in this world waits (as a new proxy before its first state).</summary>
        internal static readonly Vector3 AbsentPosition = new Vector3(0f, -2000f, 0f);

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            _cachedColliders = GetComponentsInChildren<Collider>(true);
            _cachedCharBase = GetComponent<CharBase>();
        }

        private void Start()
        {
            foreach (tk2dSpriteAnimator anim in GetComponentsInChildren<tk2dSpriteAnimator>(true))
            {
                if (anim.name.IndexOf("leg", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    anim.AnimationEventTriggered += OnLegAnimationEvent;
                    break;
                }
            }
        }

        private void OnLegAnimationEvent(tk2dSpriteAnimator animator, tk2dSpriteAnimationClip clip, int frameNum)
        {
            if (clip == null || clip.frames == null || frameNum < 0 || frameNum >= clip.frames.Length)
                return;
            string eventInfo = clip.GetFrame(frameNum).eventInfo;
            if (eventInfo == "FootHitGround")
                OnFootstep?.Invoke(PlayerId, false);
            else if (eventInfo == "FootHitGroundRun")
                OnFootstep?.Invoke(PlayerId, true);
        }

        private void OnDestroy()
        {
            DWMPHorde.Patches.EventTriggersProxyOccupancy.ForgetPlayer(PlayerId);
            foreach (tk2dSpriteAnimator anim in GetComponentsInChildren<tk2dSpriteAnimator>(true))
            {
                if (anim.name.IndexOf("leg", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    anim.AnimationEventTriggered -= OnLegAnimationEvent;
                    break;
                }
            }
        }

        // Safety-net: detect Bullet component collisions in case FastProjectile
        // raycast misses the proxy (short-distance edge cases).
        private void OnCollisionEnter(Collision collision)
        {
            if (collision.rigidbody == null) return;

            var bullet = collision.gameObject.GetComponent<Bullet>();
            if (bullet == null) return;

            var net = ModRuntime.Network as Networking.LanNetworkManager;
            if (net == null || net.Role == Networking.NetworkRole.Offline) return;
            if (bullet.objectThatSpawnedMe != null) return; // Skip enemy bullets
            if (!SessionSettings.FriendlyFireEnabled) return; // FF disabled

            // Prefer live weapon modded damage when local player owns the shot;
            // bullet.damage is set at spawn and may omit upgrade modifiers.
            int dmg = Mathf.Max(1, bullet.damage);
            Player local = Player.Instance;
            if (local != null && !InvItemClass.isNull(local.currentItem) && local.currentItem.baseClass != null
                && local.currentItem.baseClass.isFirearm)
            {
                dmg = Mathf.Max(1, local.currentItem.getModdedDamage(local.currentItem.baseClass.damage));
            }
            if (!ProxyCombatRelay.TryConsumeSafetyNet(net.LocalPlayerId, PlayerId))
                return;
            Vector3 pos = transform.position;

            if (net.Role == Networking.NetworkRole.Host)
            {
                // Host: send damage to the client that owns this proxy (never broadcast).
                net.SendToPlayer(PlayerId, Networking.NetMessageType.DamagePlayer, w =>
                {
                    new Networking.DamagePlayerMessage
                    {
                        Damage = dmg,
                        AttackerPosX = pos.x,
                        AttackerPosY = pos.y,
                        AttackerPosZ = pos.z,
                        ShowRedScreen = true,
                        NormalHit = true,
                        CanInterrupt = true
                    }.Serialize(w);
                }, LiteNetLib.DeliveryMethod.ReliableOrdered);
            }
            else
            {
                // Client: send friendly fire to host (who will relay to the correct player)
                net.Send(Networking.NetMessageType.FriendlyFire, w =>
                {
                    new Networking.FriendlyFireMessage
                    {
                        Damage = dmg,
                        AttackerPosX = pos.x,
                        AttackerPosY = pos.y,
                        AttackerPosZ = pos.z,
                        AttackerPlayerId = net.LocalPlayerId,
                        VictimPlayerId = PlayerId,
                        CanInterrupt = true,
                        NormalHit = true
                    }.Serialize(w);
                }, LiteNetLib.DeliveryMethod.ReliableOrdered);
            }

            ModRuntime.LegacyInfo($"[ProxyCollisionEnter] bullet hit proxy, relayed {dmg} damage");

            // Physically destroy the bullet so it doesn't persist
            if (collision.gameObject != null)
                UnityEngine.Object.Destroy(collision.gameObject);
        }

        /// <summary>Where the body is (physics position).</summary>
        internal Vector3 BodyPosition => _rb != null ? _rb.position : transform.position;

        /// <summary>How far ahead the local player's push puts the body (<c>Sync.PeerPush.LeadOffset</c>).</summary>
        internal Vector3 PushLead => _pushOffset;

        /// <summary>
        /// The local player can push this body now (<c>Sync.PeerPush</c>): it is in this world,
        /// its colliders are on, and it is not hinged to a shared drag here.
        /// </summary>
        internal bool CanBePushed => _hasState && _rb != null && !_isVaulting && !_coHeld && !_freezePosition
            && _rb.position.y > AbsentPosition.y * 0.5f;

        private readonly List<KeyValuePair<Collider, Collider>> _placedInside =
            new List<KeyValuePair<Collider, Collider>>();
        private static readonly Collider[] _placeBuf = new Collider[32]; // process-scoped: scratch

        /// <summary>
        /// Puts the stand-in where the player's own game has it (first state, teleport, end of a
        /// vault, catching up after being held back). The player walked there on its own screen,
        /// where nobody stood; here this viewer's player or a creature can stand on that spot. A
        /// body set down inside another made physics push them apart in one step, and the push
        /// moved this viewer's player too: shoved through the shut bunker door into the trigger
        /// behind it (sent to the swamp tunnel, Discord report), stuck "until he moved". Bodies the
        /// stand-in lands inside do not collide with it until the two are apart; from then on they
        /// meet as before.
        /// </summary>
        internal void PlaceAt(Vector3 pos)
        {
            if (_rb == null)
                return;
            Vector3 shift = pos - _rb.position;
            _rb.position = pos;
            _rb.velocity = Vector3.zero;
            _pushOffset = Vector3.zero;
            // A jump: the path before it is not played back (the next positions start anew).
            _timeline.Clear();
            _ignoreDirty = true;
            IgnoreBodiesInside(shift);
        }

        /// <summary>
        /// Bodies the stand-in's colliders are inside of (moved by <paramref name="shift"/>, not
        /// yet stepped) do not collide with it until apart (<see cref="ReleaseSeparatedBodies"/>).
        /// </summary>
        private void IgnoreBodiesInside(Vector3 shift)
        {
            if (_cachedColliders == null)
                return;
            Rigidbody localBody = Player.Instance != null ? Player.Instance.Rigidbody : null;
            for (int c = 0; c < _cachedColliders.Length; c++)
            {
                Collider mine = _cachedColliders[c];
                if (mine == null || !mine.enabled || mine.isTrigger || !mine.gameObject.activeInHierarchy)
                    continue;
                Vector3 minePos = mine.transform.position + shift;
                Bounds b = mine.bounds;
                int n = Physics.OverlapBoxNonAlloc(b.center + shift, b.extents, _placeBuf);
                for (int i = 0; i < n; i++)
                {
                    Collider other = _placeBuf[i];
                    if (other == null || other.isTrigger || !other.enabled)
                        continue;
                    Rigidbody body = other.attachedRigidbody;
                    if (body == null || body == _rb)
                        continue;
                    if (body != localBody && body.GetComponent<CharBase>() == null)
                        continue;
                    if (Physics.GetIgnoreCollision(mine, other))
                        continue;
                    if (!Physics.ComputePenetration(mine, minePos, mine.transform.rotation,
                            other, other.transform.position, other.transform.rotation, out _, out _))
                        continue;
                    Physics.IgnoreCollision(mine, other, true);
                    _placedInside.Add(new KeyValuePair<Collider, Collider>(mine, other));
                }
            }
        }

        /// <summary>Bodies the stand-in was set down inside collide with it again once apart.</summary>
        private void ReleaseSeparatedBodies()
        {
            for (int i = _placedInside.Count - 1; i >= 0; i--)
            {
                Collider mine = _placedInside[i].Key, other = _placedInside[i].Value;
                // A disabled collider (the vault) drops its ignores in Unity: nothing to restore.
                if (mine == null || other == null || !mine.enabled || !other.enabled)
                {
                    _placedInside.RemoveAt(i);
                    continue;
                }
                if (Physics.ComputePenetration(mine, mine.transform.position, mine.transform.rotation,
                        other, other.transform.position, other.transform.rotation, out _, out _))
                    continue;
                Physics.IgnoreCollision(mine, other, false);
                _placedInside.RemoveAt(i);
            }
        }

        private static Collider[] _nearBuf = new Collider[64]; // process-scoped: scratch (grows while a scan fills it)
        private float _ignoreRadius = -1f;
        /// <summary>The pushables' ignores need setting again now (a collider of the stand-in was switched).</summary>
        private bool _ignoreDirty = true;
        private int _ignoreStep;
        private long _ignoreEnabledMask = -1;
        /// <summary>Physics steps between scans: 0.1 s, well inside what the 60 m margin covers.</summary>
        private const int IgnoreScanSteps = 5;

        /// <summary>
        /// The stand-in passes through pushable things (an Item on its own rigidbody: furniture,
        /// lamps, crates, loose items). Only the pusher's own game moves them; the result comes in
        /// as the object's state. A stand-in that still collided pushed them a second time here
        /// and sank into them while they followed the pusher; when the push ended and they went
        /// back to physics, they were shoved out of it (the snap), and the old guard that stopped
        /// the scrape on every touch also stopped the remote scrape loop (silent, or its start
        /// looping). Done ahead of contact: an ignore set on the first touch comes after that
        /// step's push. Set again every step, as Unity drops it when a collider is disabled
        /// (the stand-in's vault, culled chunks).
        /// </summary>
        private void IgnorePushablesNearby()
        {
            if (_cachedColliders == null || _cachedColliders.Length == 0)
                return;
            // Every few steps, and at once after the stand-in's colliders were switched (Unity
            // drops a disabled collider's ignores: the vault, a death, a revive, from wherever it
            // was switched). A body parked out of the world meets nothing.
            long enabledMask = 0;
            for (int i = 0; i < _cachedColliders.Length && i < 64; i++)
                if (_cachedColliders[i] != null && _cachedColliders[i].enabled)
                    enabledMask |= 1L << i;
            if (enabledMask != _ignoreEnabledMask)
            {
                _ignoreEnabledMask = enabledMask;
                _ignoreDirty = true;
            }
            if (!_ignoreDirty && ++_ignoreStep < IgnoreScanSteps)
                return;
            _ignoreStep = 0;
            _ignoreDirty = false;
            if (_rb.position.y < AbsentPosition.y * 0.5f)
                return;
            if (_ignoreRadius < 0f)
            {
                float r = 0f;
                for (int i = 0; i < _cachedColliders.Length; i++)
                    if (_cachedColliders[i] != null)
                        r = Mathf.Max(r, _cachedColliders[i].bounds.extents.magnitude);
                // Body size plus more than a step's travel at a run.
                _ignoreRadius = r + 60f;
            }
            // A full buffer may have left bodies out (in a village the walls alone filled 32,
            // and the pushables past them were shoved): look again with a bigger one.
            int n = Physics.OverlapSphereNonAlloc(_rb.position, _ignoreRadius, _nearBuf);
            while (n == _nearBuf.Length && _nearBuf.Length < 4096)
            {
                _nearBuf = new Collider[_nearBuf.Length * 2];
                n = Physics.OverlapSphereNonAlloc(_rb.position, _ignoreRadius, _nearBuf);
            }
            for (int i = 0; i < n; i++)
            {
                Collider other = _nearBuf[i];
                if (other == null || other.isTrigger)
                    continue;
                Rigidbody body = other.attachedRigidbody;
                if (body == null || body == _rb || body.GetComponent<Item>() == null)
                    continue;
                if (body.GetComponent<Character>() != null || body.GetComponentInParent<Door>() != null)
                    continue;
                // A throw in flight still meets bodies, as in vanilla.
                if (DWMPHorde.Sync.WorldPhysicsSyncService.IsInFlightThrownItem(body.gameObject))
                    continue;
                for (int c = 0; c < _cachedColliders.Length; c++)
                {
                    Collider mine = _cachedColliders[c];
                    if (mine != null && mine.enabled)
                        Physics.IgnoreCollision(mine, other, true);
                }
            }
        }

        private void FixedUpdate()
        {
            if (!_hasState || _rb == null)
                return;

            IgnorePushablesNearby();
            ReleaseSeparatedBodies();

            // Shared drag: physics moves it (the hinge, the remote player's walk force).
            if (_coHeld)
                return;

            // The played-back position at the end of this step (smooth: the timeline interpolates
            // between the player's states) is where the body is sent, all of the way, as a
            // velocity so physics still meets what is in between. The old exponential chase of
            // the newest state ran about 60 ms behind and stalled then lurched on a late packet.
            Vector3 shown = _targetPosition;
            if (_timeline.Sample(Time.fixedUnscaledTime + Time.fixedUnscaledDeltaTime,
                    out float sx, out float sy, out float sz, out _, out _))
                shown = new Vector3(sx, sy, sz);

            if (_isVaulting)
            {
                if (_vaultFinishing)
                {
                    bool timelineReached = _timeline.Count == 0 || _timeline.LastRenderTime >= _vaultEndPoseTime;
                    Vector3 flatGap = _rb.position - shown;
                    flatGap.y = 0f;
                    bool bodyArrived = flatGap.sqrMagnitude <= 4f;
                    if ((timelineReached && bodyArrived) || Time.unscaledTime >= _vaultFinishDeadline)
                        EndVaulting();
                }

                if (_isVaulting)
                {
                    // Colliders are off for the window: the path through it, nothing pushes.
                    _pushOffset = Vector3.zero;
                    _rb.velocity = (shown - _rb.position) / Time.fixedDeltaTime;
                    return;
                }
            }

            // The local player pushing it: ahead by what the push does before its positions show it.
            _pushOffset = Sync.PeerPush.LeadOffset(PlayerId, _pushOffset, _timeline.Delay);
            Vector3 target = shown + _pushOffset;

            // Clamp horizontal drift so proxy can't be launched away by chain-reaction pushes.
            // Keep network Y — old code locked target.y to rb.y while FreezePositionY was set,
            // so a bad first place (Y=-12k under bunker) made the host permanently invisible.
            Vector3 drift = target - shown;
            drift.y = 0f;
            float maxDrift = 50f;
            if (drift.magnitude > maxDrift)
                target = new Vector3(
                    shown.x + drift.normalized.x * maxDrift,
                    shown.y,
                    shown.z + drift.normalized.z * maxDrift);

            Vector3 delta = target - _rb.position;
            // Snap Y when network height diverges (teleport / dream pad / bunker floor).
            if (Mathf.Abs(delta.y) > 40f)
            {
                Vector3 p = _rb.position;
                p.y = target.y;
                _rb.position = p;
                delta.y = 0f;
            }

            // Velocity (Y too: only rotation is frozen), so Unity physics handles pushing.
            _rb.velocity = delta / Time.fixedDeltaTime;

            // The player's own game already walked this position. A stand-in held back by
            // something between (a wall or a corpse it slides through on the player's side, a
            // short teleport, a respawn under the snap distance) stayed behind for as long as the
            // player stood still: creatures fought the wrong spot and the player's blows were
            // refused as out of range.
            Vector3 behind = _rb.position - target;
            behind.y = 0f;
            if (behind.sqrMagnitude > BlockedLagDistance * BlockedLagDistance)
            {
                _blockedTime += Time.fixedDeltaTime;
                if (_blockedTime >= BlockedSnapSeconds)
                {
                    PlaceAt(_targetPosition);
                    _blockedTime = 0f;
                }
            }
            else
                _blockedTime = 0f;
        }

        /// <summary>The body's turn towards the player's facing, per second (the pace of the old 0.36 a physics step).</summary>
        private const float BodyTurnRate = 22.3f;

        /// <summary>
        /// The body turns on every rendered frame. On the physics step it turned 50 times a
        /// second, which showed as a stepping turn on a faster screen. Not while shared drag or
        /// a vault holds the body (the position code above stands down for the same two).
        /// </summary>
        private void Update()
        {
            if (!_hasState || _rb == null || _coHeld || (_isVaulting && !_vaultFinishing))
                return;
            float curY = Networking.EntityStateBroadcastService.ReadYaw2D(transform);
            float nextY = Mathf.LerpAngle(curY, _targetRotationY, 1f - Mathf.Exp(-BodyTurnRate * Time.deltaTime));
            transform.rotation = Quaternion.Euler(90f, nextY, 0f);
        }

        // Forces shadow to always point straight down for correct 2.5D appearance
        private void LateUpdate()
        {
            if (_shadow != null)
                _shadow.eulerAngles = new Vector3(90f, 0f, 0f);
        }
    }

    /// <summary>
    /// Snapshot of a remote player's position and animation state sent over the network.
    /// </summary>
    public struct PlayerStateNet
    {
        /// <summary>World position.</summary>
        public Vector3 Position;
        /// <summary>The sender's ground velocity (x, z) at the send, for the short coast past the newest state.</summary>
        public Vector3 Velocity;
        /// <summary>The sender's PlayerState sequence (0: none, e.g. a teleport), places the state on its beat.</summary>
        public uint Sequence;
        /// <summary>Locomotion state (Idle/Walk/Run).</summary>
        public SecondPlayerAnimController.LocomotionState Locomotion;
        /// <summary>Whether the sprite is flipped horizontally.</summary>
        public bool FlipX;
        /// <summary>Legs object Y rotation (quantised to short).</summary>
        public short LegFacingY;
        /// <summary>Whether legs are reversed (walking backwards).</summary>
        public bool ReverseLegs;
        /// <summary>Torso object Y rotation (quantised to short).</summary>
        public short TorsoFacingY;
        /// <summary>Name of the currently playing torso clip, or null/empty for idle.</summary>
        public string TorsoClip;
        /// <summary>Name of the currently playing legs clip, or null/empty for idle.</summary>
        public string LegsClip;
        /// <summary>Current frame index of the torso animation, or -1 if unknown.</summary>
        public short CurrentFrame;
    }
}
