using DWMPHorde.Logging;
using DWMPHorde.Networking;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde
{
    /// <summary>
    /// One shared life pool for the party (host-authoritative). Every death dips it for
    /// everyone at once; a life-granting item refills it for everyone at once. When a dip
    /// empties it, that death ends the run for the whole party on the spot instead of
    /// parking one player in spectate-until-morning. Vanilla per-player lives keep working
    /// untouched wherever the pool is off (solo play, difficulties without lives).
    /// Local <c>Player.lifes</c> is a mirror of the pool, so vanilla UI hearts, save data
    /// and the RN loot/eligibility gates keep reading the same numbers; the host's pool
    /// is the truth and a per-frame reconcile heals any drift (including vanilla's own
    /// mid-coroutine decrement, which the pool replaces).
    /// </summary>
    internal static class SharedLives
    {
        private static int _pool; // reset-in: Reset
        private static bool _hasPool; // reset-in: Reset

        internal static int Pool => _pool;
        internal static bool HasPool => _hasPool;

        /// <summary>Shared pool drives deaths, refills and wipes instead of per-player lives.</summary>
        internal static bool Active
        {
            get
            {
                if (!_hasPool)
                    return false;
                var net = ModRuntime.Network;
                return net != null && net.IsConnected;
            }
        }

        /// <summary>Registered with NetworkResetRegistry.</summary>
        internal static void Reset()
        {
            _pool = 0;
            _hasPool = false;
            _lifeUseAt.Clear();
        }

        private static readonly System.Collections.Generic.Dictionary<int, float> _lifeUseAt = new System.Collections.Generic.Dictionary<int, float>(); // reset-in: Reset

        /// <summary>Pool applies on this host's game: a permadeath difficulty is selected.</summary>
        internal static bool PoolAppliesHere()
        {
            GameProfile profile = Core.currentProfile;
            if (profile == null)
                return false;
            int difficulty = (int)profile.difficulty;
            if (InstalledGame.IsNightmare)
                return difficulty >= PermadeathPolicy.Hard;
            return difficulty == PermadeathPolicy.Hard || difficulty == PermadeathPolicy.Nightmare;
        }

        /// <summary>Per frame: host seeds the pool once the world is up; both host and client reconcile local lives.</summary>
        internal static void Tick()
        {
            if (!NetGuard.Connected(out LanNetworkManager net))
                return;
            if (net.Role == NetworkRole.Client)
            {
                if (_hasPool)
                    MirrorLocal();
                return;
            }
            if (net.Role != NetworkRole.Host)
                return;
            if (!_hasPool)
            {
                Player player = Player.Instance;
                if (player == null || Core.loadingGame || !Core.worldGenFinished() || !PoolAppliesHere())
                    return;
                int baseLives = Mathf.Max(0, player.lifes);
                bool doubled = TryDoubleOnceForCampaign(ref baseLives);
                _pool = baseLives;
                _hasPool = true;
                MirrorLocal();
                ModLog.Event(LogCat.Death, "Shared lives pool starts at " + _pool + (doubled ? " (doubled for co-op)" : ""));
                Broadcast();
                return;
            }
            MirrorLocal();
        }

        /// <summary>
        /// Limited-lives campaigns double their starting pool once for co-op, persisted on the
        /// campaign's sidecar meta so reloading never doubles it a second time.
        /// </summary>
        private static bool TryDoubleOnceForCampaign(ref int lives)
        {
            GameProfile profile = Core.currentProfile;
            if (profile == null || profile.id < 1 || profile.id > 5 || lives <= 0)
                return false;
            CoopWorldCopyMeta meta = CoopWorldCopyMeta.TryLoad(profile.id);
            if (meta != null && meta.SharedLivesDoubled)
                return false;
            lives *= 2;
            if (meta == null)
                meta = new CoopWorldCopyMeta { IsCoopCopy = false, OwnCampaign = true };
            meta.SharedLivesDoubled = true;
            CoopWorldCopyMeta.Write(profile.id, meta);
            return true;
        }

        /// <summary>Host: set the pool outright (new campaign, test pilot). Broadcasts.</summary>
        internal static void SetPool(int lives)
        {
            var net = ModRuntime.Network;
            if (net == null || net.Role != NetworkRole.Host)
                return;
            _pool = Mathf.Max(0, lives);
            _hasPool = true;
            MirrorLocal();
            Broadcast();
        }

        /// <summary>Host: one death dips the pool. Returns the post-dip pool.</summary>
        internal static int CommitDeathDip()
        {
            _pool = Mathf.Max(0, _pool - 1);
            MirrorLocal();
            Broadcast();
            return _pool;
        }

        /// <summary>Host: one life-granting use refills the pool for everyone.</summary>
        internal static void AddLife()
        {
            _pool = _pool + 1;
            MirrorLocal();
            Broadcast();
            ModLog.Event(LogCat.Death, "Shared lives pool rises to " + _pool);
        }

        /// <summary>Write the pool into the local counter (UI hearts, saves, RN gates).</summary>
        internal static void MirrorLocal()
        {
            if (!_hasPool)
                return;
            Player player = Player.Instance;
            if (player == null || player.lifes == _pool)
                return;
            player.lifes = _pool;
            if (Singleton<UI>.Instance != null)
                Singleton<UI>.Instance.refreshLives();
        }

        /// <summary>Client: adopt the host's pool (join bulk and every change).</summary>
        internal static void HandlePoolState(SharedLivesStateMessage msg)
        {
            var net = ModRuntime.Network;
            if (net == null || net.Role != NetworkRole.Client)
                return;
            int hostId = net.HostPlayerId > 0 ? net.HostPlayerId : 1;
            if (net.CurrentReceivePlayerId != hostId)
                return;
            _pool = Mathf.Max(0, msg.Pool);
            _hasPool = msg.Active;
            if (_hasPool)
                MirrorLocal();
        }

        /// <summary>Host: a peer consumed a life-granting item (debounced per sender).</summary>
        internal static void HandleLifeUsed()
        {
            var net = ModRuntime.Network as LanNetworkManager;
            if (net == null || net.Role != NetworkRole.Host)
                return;
            int senderId = net.CurrentReceivePlayerId;
            if (senderId <= 0 || !HasPool)
                return;
            float now = Time.unscaledTime;
            if (_lifeUseAt.TryGetValue(senderId, out float last) && now - last < 2f)
                return;
            _lifeUseAt[senderId] = now;
            _pool = _pool + 1;
            MirrorLocal();
            Broadcast();
            ModLog.Event(LogCat.Death, "Shared lives pool rises to " + _pool + " (peer " + senderId + " used a life item)");
        }

        /// <summary>Host: send the pool to one joiner (late-join bulk).</summary>
        internal static void SendTo(int playerId)
        {
            var net = ModRuntime.Network;
            if (net == null || net.Role != NetworkRole.Host || !HasPool)
                return;
            net.SendToPlayer(playerId, NetMessageType.SharedLivesState,
                w => new SharedLivesStateMessage { Pool = _pool, Active = true }.Serialize(w),
                DeliveryMethod.ReliableOrdered);
        }

        private static void Broadcast()
        {
            var net = ModRuntime.Network;
            if (net == null || net.Role != NetworkRole.Host || !HasPool)
                return;
            net.Broadcast(NetMessageType.SharedLivesState,
                w => new SharedLivesStateMessage { Pool = _pool, Active = true }.Serialize(w),
                DeliveryMethod.ReliableOrdered);
        }
    }
}
