using DWMPHorde.Logging;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Spectator;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde
{
    /// <summary>Morning release of night-dead peers (host edge, client apply, local transport home).</summary>
    public static partial class DeathStateTracker
    {
        /// <summary>
        /// This peer itself is in (or entering/leaving) a dream. Deliberately local-only:
        /// another peer dreaming says nothing about whether this one may be sent home, and
        /// dream-death spectating is resolved by the dream end, not by the morning release.
        /// </summary>
        private static bool LocalDreamRunning()
        {
            Dreams dreams = Singleton<Dreams>.Instance;
            return DreamSyncManager.IsLocalDreamActive
                || (dreams != null && (dreams.dreaming || dreams.switchingDream));
        }

        /// <summary>Controller.day at the host's last morning edge (startDay); -1 when none.</summary>
        private static int _hostMorningEdgeDay = -1; // reset-in: ResetSession
        private static readonly System.Collections.Generic.Dictionary<int, Vector3> RemoteRespawnSpawns = // reset-in: ClearMorningDeadMarks
            new System.Collections.Generic.Dictionary<int, Vector3>(); // cleared after dawn fan-out and on disconnect

        internal static void SetRemoteRespawnSpawn(int playerId, Vector3? spawn)
        {
            if (spawn.HasValue)
                RemoteRespawnSpawns[playerId] = spawn.Value;
            else
                RemoteRespawnSpawns.Remove(playerId);
        }

        internal static Location RemoteRespawnHome(RemotePlayerProxy proxy)
        {
            if (RemoteRespawnSpawns.TryGetValue(proxy.PlayerId, out Vector3 spawn))
            {
                Location home = HideoutAt(spawn);
                if (home != null)
                    return home;
            }
            if (!proxy.RemoteHomeOven.HasValue)
                return null;
            ExperienceMachine oven = WorldQueryHelper.FindNearest<ExperienceMachine>(proxy.RemoteHomeOven.Value, 2f);
            return oven != null ? oven.transform.GetLocation() : null;
        }

        /// <summary>
        /// Host: this day's morning edge already ran and the host's own clock is outside the
        /// night-death window. A client "night" death now comes from a lagging client clock
        /// and must not be recorded as a night death after the release.
        /// </summary>
        public static bool HostMorningAlreadyReleased()
        {
            if (_hostMorningEdgeDay < 0) return false;
            Controller ctrl = Singleton<Controller>.Instance;
            return ctrl != null && ctrl.day == _hostMorningEdgeDay && !IsNightDeathWindow();
        }

        /// <summary>
        /// Host, from <c>Controller.startDay</c>: somebody survived to dawn, so every
        /// night-dead peer (host included) is released now, the way vanilla's death-time
        /// skipDay puts a lone player back at home. Idempotent; when the whole party is
        /// dead <see cref="TryResolveNightMorning"/> owns the release instead.
        /// </summary>
        public static void HostReleaseNightDeadAtMorning(string reason)
        {
            // Recorded before the guards: an all-dead resolve (skipDay inside
            // TryResolveNightMorning) is a morning edge too.
            Controller edgeCtrl = Singleton<Controller>.Instance;
            if (edgeCtrl != null)
                _hostMorningEdgeDay = edgeCtrl.day;

            if (_resolvingMorning || PartyWipeDeclared) return;
            var net = ModRuntime.Network;
            // Role alone: the host's own release must still run after its last peer left.
            if (net == null || net.Role != NetworkRole.Host)
                return;

            // Hard with lives spent, or nightmare: everybody down and eligible at the
            // morning edge ends the run instead of releasing into another day.
            if (ShouldWipeInsteadOfMorningRelease())
            {
                DeclarePartyWipe(net, "morning edge: party down and eligible");
                return;
            }

            // Night-dead remotes are released regardless of who is dreaming: each peer
            // decides for itself (ClientReleaseNightDeadAtMorning). Only the host's own
            // local release is skipped while the host itself is in a dream.
            bool localInDream = LocalDreamRunning();
            bool localDead = LocalNightDeath && !localInDream;
            // No early return when nothing looks dead here: a night-dead client that soft-reconnected
            // during the night lost its mark on the host (the blip cleared it) but is still spectating
            // locally. The client handler is idempotent, so the broadcast is always sent.

            Controller ctrl = Singleton<Controller>.Instance;
            int day = ctrl != null ? ctrl.day : 0;

            _morningDeadIds.Clear();
            foreach (int id in _remoteDeathPositions.Keys)
                _morningDeadIds.Add(id);
            _morningDeadDay = day;

            ModLog.Event(LogCat.Death,
                $"Morning release ({reason}): local={localDead} remotes={_remoteDeathPositions.Count} day={day}");

            HostClearHomesOfMorningDead(net);

            net.Broadcast(NetMessageType.NightDeathRelease,
                w => new NightDeathReleaseMessage { Day = day }.Serialize(w),
                LiteNetLib.DeliveryMethod.ReliableOrdered);

            // Host proxies come back alive on the peer's next real PlayerState once
            // IsRemoteNightDead is false (PlayerStateNetHandlers).
            ClearRemoteNightState();
            if (!localInDream)
                ReleaseLocalNightDeath(worldAuthority: true);
        }

        /// <summary>
        /// Host: each night-dead client wakes at its own home, and a client only moves itself
        /// there. The world half of vanilla's way home (creatures around the hideout back to
        /// their spawn points, infection and armed traps near the spawn cleared) is the host's,
        /// as for a day death; without it a released player woke among whatever the night left
        /// in a hideout the host does not live in.
        /// </summary>
        private static void HostClearHomesOfMorningDead(LanNetworkManager net)
        {
            if (_morningDeadIds.Count == 0)
                return;
            var done = new System.Collections.Generic.List<Location>(2);
            Location hostHome = HomeLocation(Player.Instance);
            foreach (int id in _morningDeadIds)
            {
                RemotePlayerProxy proxy = net.GetProxy(id);
                if (proxy == null)
                    continue;
                Location home = RemoteRespawnHome(proxy);
                // The host's own home is cleared by its own way home when it was dead too.
                if (home == null || home.playerSpawn == null || done.Contains(home)
                    || (home == hostHome && LocalNightDeath))
                    continue;
                done.Add(home);
                try { HostClearHomeForRespawn(home.playerSpawn.transform.position); }
                catch (System.Exception ex) { ModRuntime.Log?.LogWarning("[Death] clearing a released player's home: " + ex.Message); }
            }
        }

        /// <summary>Host clock at the last <see cref="HostCheckClockLeftNight"/> (-1 = none yet).</summary>
        private static int _lastHostClockTime = -1; // reset-in: ResetSession

        /// <summary>
        /// Host, every clock step: a GameEvent that sets the time (the doctor's house sets it to
        /// 100 on entry) took the clock out of the night without passing midnight, so vanilla's
        /// startDay never ran and the night-dead stayed down (spectating) for a whole day more.
        /// Such a jump is a morning for them. Dream clocks (a dream sets its own time and gives
        /// the old one back) are not a jump out of the night.
        /// </summary>
        public static void HostCheckClockLeftNight(Controller ctrl)
        {
            if (ctrl == null)
                return;
            int now = ctrl.CurrentTime;
            int last = _lastHostClockTime;
            _lastHostClockTime = now;
            if (last < 0 || now >= last || !(LocalNightDeath || RemoteNightDeathCount > 0))
                return;
            float nightEdge = ctrl.nightTime - 50f;
            if (last < nightEdge || now >= nightEdge || now == (int)ctrl.dayTime)
                return; // not out of the night, or midnight itself (startDay releases there)
            Dreams dreams = Singleton<Dreams>.Instance;
            if (Core.EnteringDream || DreamSyncManager.IsDreamActive
                || (dreams != null && (dreams.dreaming || dreams.dreamPrepared || dreams.switchingDream)))
                return;
            HostReleaseNightDeadAtMorning("clock set from " + last + " to " + now);
        }

        /// <summary>Client: host says it is morning. Release locally and drop peers' night-death marks.</summary>
        public static void ClientReleaseNightDeadAtMorning()
        {
            ClearRemoteNightState();
            if (!LocalDreamRunning())
                ReleaseLocalNightDeath(worldAuthority: false);
        }

        private static void ClearRemoteNightState()
        {
            _remoteDeathPositions.Clear();
            _remoteDiedInNightWindow.Clear();
            _remoteDeathBagPendingUntil.Clear();
            _remotePermadeathEligible.Clear();
            RemoteNightDeathCount = 0;
            _nightParticipantIds.Clear();
            _nightParticipantsCaptured = false;
            // The night is over: a player who died in it and rejoins later is not down any more
            // (a stale mark put a next-night rejoiner straight into spectate).
            _nightDeadByIdentity.Clear();
            _nightDeathCharacterByIdentity.Clear();
        }

        /// <summary>
        /// Leave night-death spectate and stand the local player at home. The host runs
        /// vanilla <c>transportToHome</c> (it owns the world); a client only moves itself.
        /// No-op when the local peer is not night-dead.
        /// </summary>
        private static void ReleaseLocalNightDeath(bool worldAuthority)
        {
            var spec = SpectatorModeController.Instance;
            // A dead player's watch only: a living player watching at morning stays where it is.
            bool spectating = spec != null && spec.BodyMovedToTarget;
            if (!LocalNightDeath && !spectating)
                return;

            if (spectating)
                spec.ExitAndRespawn(restorePosition: false);
            // Clear before transporting: the transportToHome suppress patch keys off LocalNightDeath.
            // Remote bookkeeping was already dropped by ClearRemoteNightState.
            ResetLocal();

            Player player = Player.Instance;
            if (player == null)
                return;

            player.invulnerable = false;
            player.noClipMode = false;
            if (player.immobilised)
                player.stopImmobilise();
            player.performingAction = false;
            player.jumping = false;
            player.weaponIsStuck = false;
            player.inBearTrap = false;
            player.startingInBearTrap = false;
            player.inDialogue = false;
            player.inLevelingMenu = false;
            player.inShop = false;
            if (player.Rigidbody != null)
                player.Rigidbody.constraints = player.normalConstraints;
            UiInputLock.ReleaseAll();
            try
            {
                if (worldAuthority)
                {
                    var method = AccessTools.Method(typeof(Player), "transportToHome");
                    if (method != null)
                    {
                        HostMorningReleaseTransport = true;
                        try { method.Invoke(player, null); }
                        finally { HostMorningReleaseTransport = false; }
                    }
                }
                else
                {
                    TeleportClientHome(player);
                }
            }
            catch (System.Exception ex)
            {
                ModRuntime.Log?.LogWarning("[Death] morning release transport home failed: " + ex.Message);
            }

            ModLog.Event(LogCat.Death, "Night-dead peer released at morning — sent home");
        }

        /// <summary>
        /// Vanilla transportToHome without its world mutations (return characters to
        /// spawn, clear traps): those belong to the host on a connected client.
        /// </summary>
        internal static void TeleportClientHome(Player player)
        {
            Location home = HomeLocation(player);
            if (home == null)
            {
                ModRuntime.Log?.LogWarning("[Death] transport home: no home location — left in place");
                return;
            }
            player.teleportTo(home.playerSpawn.transform.position, Quaternion.Euler(90f, 0f, 0f));
        }

        /// <summary>The hideout whose player spawn is at this point (a peer's reported home).</summary>
        private static Location HideoutAt(Vector3 spawn)
        {
            var wg = Singleton<WorldGenerator>.Instance;
            if (wg == null || wg.locations == null)
                return null;
            Location best = null;
            float bestD = 50f * 50f;
            for (int i = 0; i < wg.locations.Count; i++)
            {
                Location loc = wg.locations[i];
                if (loc == null || loc.playerSpawn == null)
                    continue;
                Vector3 d = loc.playerSpawn.transform.position - spawn;
                d.y = 0f;
                if (d.sqrMagnitude < bestD)
                {
                    bestD = d.sqrMagnitude;
                    best = loc;
                }
            }
            return best;
        }

        /// <summary>The hideout a player respawns in (vanilla: its oven's location), else any hideout.</summary>
        internal static Location HomeLocation(Player player)
        {
            Location home = null;
            if (player != null && player.experienceMachine != null)
                home = player.experienceMachine.transform.GetLocation();
            if (home == null || home.playerSpawn == null)
            {
                home = null;
                var wg = Singleton<WorldGenerator>.Instance;
                if (wg != null && wg.locations != null)
                {
                    for (int i = 0; i < wg.locations.Count; i++)
                    {
                        Location loc = wg.locations[i];
                        if (loc != null && loc.playerBase && loc.playerSpawn != null)
                        {
                            home = loc;
                            break;
                        }
                    }
                }
            }
            return home;
        }

        /// <summary>True while the host's own morning release is invoking transportToHome.</summary>
        internal static bool HostMorningReleaseTransport; // reset-in: ResetLocal

        /// <summary>
        /// Another living player stands in <paramref name="home"/>: they guard whoever wakes
        /// there, so the vanilla respawn clear would only wipe their fight and eat their
        /// traps. The respawning peer never counts, wherever its body lies.
        /// </summary>
        internal static bool HomeGuardedByOther(Location home, int exceptPlayerId, bool excludeHost = false)
        {
            if (home == null)
                return false;
            Player host = Player.Instance;
            if (!excludeHost && host != null && host.alive && !LocalDown && Location.getAtPos(host._transform.position) == home)
                return true;
            var net = ModRuntime.Network as LanNetworkManager;
            if (net == null || !net.IsConnected)
                return false;
            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
            {
                if (proxy == null || proxy.PlayerId <= 0 || proxy.PlayerId == exceptPlayerId)
                    continue;
                if (IsRemoteDown(proxy.PlayerId))
                    continue;
                CharBase cb = proxy.CachedCharBase;
                if (cb == null || !cb.alive)
                    continue;
                if (Location.getAtPos(proxy.transform.position) == home)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Host, for a peer that respawns at home after a day death: vanilla transportToHome's
        /// world half (characters around home back to their spawn points, infection and armed
        /// traps within 100 of the spawn cleared), run on the world everyone shares. Vanilla
        /// destroys infection without its own sync, so peers are told here.
        /// When the respawn is a live death (not the morning release) and another living
        /// player holds the home, the clear stands down: that player guards the respawner,
        /// and the vanilla reset would only wipe their fight and eat their traps.
        /// </summary>
        /// <param name="peerSpawn">The dying peer's own home spawn (each player has its own
        /// hideout); null: an old report without one, the host's home as before.</param>
        /// <param name="exceptPlayerId">The respawning peer: never counts as guarding its own home.</param>
        /// <param name="skipWhenGuarded">Live respawn: stand down while another living player
        /// holds the home. Morning release passes false (dawn resets the world anyway).</param>
        internal static void HostClearHomeForRespawn(Vector3? peerSpawn, int exceptPlayerId = 0, bool skipWhenGuarded = false)
        {
            if (!Core.worldGenFinished() || !Core.randomGeneration)
                return;
            Player host = Player.Instance;
            if (host == null)
                return;
            Location home = peerSpawn.HasValue ? HideoutAt(peerSpawn.Value) : HomeLocation(host);
            if (home == null)
                return;
            if (skipWhenGuarded && HomeGuardedByOther(home, exceptPlayerId))
            {
                ModLog.Event(LogCat.Death, "Peer respawned home — " + home.name + " held by a living player, clear stood down");
                return;
            }
            Vector3 spawn = home.playerSpawn.transform.position;
            home.returnCharactersAroundMeToSpawnPoint();
            var net = ModRuntime.Network;
            Collider[] buf = WorldQueryHelper.SharedOverlapBuf;
            int n = Physics.OverlapSphereNonAlloc(Core.getYPos(spawn, PosType.low1), 100f, buf, 2);
            for (int i = 0; i < n; i++)
            {
                Infection inf = buf[i] != null ? buf[i].GetComponent<Infection>() : null;
                if (inf == null || net == null)
                    continue;
                Vector3 p = inf.transform.position;
                net.SendWorldObjectRemoved(new WorldObjectRemovedMessage { PosX = p.x, PosY = p.y, PosZ = p.z, ObjectName = "infection_splat" });
            }
            host.removeDangerousStuffToPlayerAround(spawn, 100f);
            ModLog.Event(LogCat.Death, "Peer respawned home — " + home.name + " cleared on the host");
        }
    }
}
