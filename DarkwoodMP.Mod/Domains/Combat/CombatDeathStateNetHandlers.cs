using DWMPHorde;
using DWMPHorde.Logging;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>
    /// Remote player death / night-morning / final-dreamscene death message handlers.
    /// </summary>
    internal sealed class CombatDeathStateNetHandlers
    {
        private readonly LanNetworkManager _net;

        internal CombatDeathStateNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new System.ArgumentNullException(nameof(net));
        }

        internal void HandlePlayerDied(PlayerDiedMessage msg)
        {
            Vector3 deathPos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            bool isNight = msg.IsNight;
            int playerId = _net.CurrentReceivePlayerId;
            if (playerId <= 0)
            {
                ModLog.WarnRate(LogCat.Death, "playerdied-badid", "[Death] PlayerDied with invalid playerId — ignored");
                return;
            }

            ModRuntime.LegacyInfo($"[Death] Remote player {playerId} died at {deathPos}, isNight={isNight} bag={msg.HasDropBag}");

            RemotePlayerProxy diedProxy = _net.GetProxy(playerId);
            if (diedProxy != null)
            {
                CharBase cb = diedProxy.CachedCharBase;
                if (cb != null)
                {
                    cb.alive = false;
                    cb.Health = 0f;
                }
                var deathCols = diedProxy.CachedColliders;
                if (deathCols != null)
                {
                    for (int ci = 0; ci < deathCols.Length; ci++)
                    {
                        if (deathCols[ci] != null)
                            deathCols[ci].enabled = false;
                    }
                }

                // Apply the death pose immediately; do not wait for the next PlayerState tick.
                var anim = diedProxy.GetComponent<Players.SecondPlayerAnimController>();
                if (anim != null)
                    anim.PlayDeathClip("Death1");

                ClearProxyHeldLightsAndBurn(diedProxy, playerId);
            }

            if (_net.Role == NetworkRole.Host)
            {
                Patches.MorningHideoutHold.TryEndIfHideoutEmpty();
                Patches.NightmareChomperChaseMusic.ClearPeer(playerId);
                // Release any NPC/oven dialogue locks held by the dead peer so nobody (including
                // the peer after respawn) is blocked on a stale lease until disconnect.
                DialogMirror.HostPeerLeft(_net, playerId);
                var deadTalks = NpcDialogueLock.HostReleaseAllForPlayer(_net, playerId, "death");
                for (int i = 0; i < deadTalks.Count; i++)
                {
                    _net.DialogOutcomeApplyHandlers?.RushWorldOnlyDrainForRelease(deadTalks[i], playerId);
                    _net.DialogOutcomeCloseHandlers?.HostFireNpcCloseDialogue(deadTalks[i]);
                }
            }
            else
            {
                NpcDialogueLock.ReleaseAllForPlayer(playerId);
            }

            // Shared lives: every remote death dips the pool for the party. Hitting zero
            // ends the run for everyone on the spot instead of spectating the wipe out.
            if (_net.Role == NetworkRole.Host && SharedLives.Active)
            {
                SharedLives.CommitDeathDip();
                if (SharedLives.Pool <= 0)
                    DeathStateTracker.DeclareSharedLivesWipe("peer shared lives exhausted");
            }

            // The client decides IsNight on its own clock. After the host's morning edge a
            // lagging client would otherwise be recorded night-dead and spectate all day.
            // A one-life death is down until the next morning whatever the hour: not a stale clock.
            if (isNight && !msg.PermadeathEligible && _net.Role == NetworkRole.Host
                && DeathStateTracker.HostMorningAlreadyReleased())
                isNight = HostDowngradeStaleNightDeath(playerId, msg);

            if (isNight)
            {
                DeathStateTracker.OnRemoteNightDeath(playerId, deathPos, msg.PermadeathEligible, msg.HasDropBag);

                if (_net.Role == NetworkRole.Host)
                {
                    DeathStateTracker.SetRemoteRespawnSpawn(playerId, msg.HasHome
                        ? new Vector3(msg.HomeX, msg.HomeY, msg.HomeZ) : (Vector3?)null);
                    if (!DeathStateTracker.TryResolveNightMorning("remote PlayerDied"))
                    {
                        ModRuntime.LegacyInfo(
                            $"[Death] Remote night death — waiting " +
                            $"(localDead={DeathStateTracker.LocalNightDeath} " +
                            $"remotes={DeathStateTracker.RemoteNightDeathCount}/{DeathStateTracker.TotalRemoteCount})");
                    }
                }
                else
                {
                    // If we are spectating the player who just died, retarget.
                    var spec = Spectator.SpectatorModeController.Instance;
                    if (spec != null && spec.IsSpectating)
                        ModRuntime.LegacyInfo($"[Death] Client saw remote night death of P{playerId}");
                }
                return;
            }

            DeathStateTracker.OnRemoteDayDeath(playerId);

            if (_net.Role == NetworkRole.Host)
            {
                DeathStateTracker.HostClearHomeForRespawn(msg.HasHome
                    ? new Vector3(msg.HomeX, msg.HomeY, msg.HomeZ) : (Vector3?)null,
                    exceptPlayerId: playerId, skipWhenGuarded: true);
                RequestRemoteDeathSave();
            }
        }

        /// <summary>
        /// Host: a client reported a night death after this morning's release. Release that
        /// client now (it already entered night-death spectate locally) and relay the death to
        /// the other peers as a day death instead of the raw night flag.
        /// </summary>
        /// <returns>The corrected IsNight (always false).</returns>
        private bool HostDowngradeStaleNightDeath(int playerId, PlayerDiedMessage msg)
        {
            Controller ctrl = Singleton<Controller>.Instance;
            int day = ctrl != null ? ctrl.day : 0;
            ModLog.Event(LogCat.Death,
                $"p{playerId} night death arrived after the morning release (day {day}) — treated as day death");

            _net.SendToPlayer(playerId, NetMessageType.NightDeathRelease,
                w => new NightDeathReleaseMessage { Day = day }.Serialize(w),
                LiteNetLib.DeliveryMethod.ReliableOrdered);

            msg.IsNight = false;
            var inner = new NetWriter();
            msg.Serialize(inner);
            var fwd = new RemotePlayerForwardMessage
            {
                OriginalPlayerId = playerId,
                InnerType = (byte)NetMessageType.PlayerDied,
                InnerPayload = inner.CopyData()
            };
            _net.SuppressRelay();
            _net.SendToAllExcept(playerId, NetMessageType.RemotePlayerForward,
                w => fwd.Serialize(w), LiteNetLib.DeliveryMethod.ReliableOrdered);
            return false;
        }

        /// <summary>Minimum spacing of the host world saves a remote day death asks for.</summary>
        private const float RemoteDeathSaveCoalesceSec = 15f;
        private float _lastRemoteDeathSaveAt = -1000f;
        private bool _remoteDeathSavePending;
        private float _remoteDeathSavePendingAt = -1000f;

        internal void Reset()
        {
            _lastRemoteDeathSaveAt = -1000f;
            _remoteDeathSavePending = false;
            _remoteDeathSavePendingAt = -1000f;
        }

        /// <summary>
        /// A remote day death persists the world on the host, but a full SaveManager.Save per
        /// death hitches the host (and fans a SaveSync to every peer) when several players
        /// die close together. Deaths inside the window share one trailing save instead.
        /// </summary>
        private void RequestRemoteDeathSave()
        {
            if (_remoteDeathSavePending
                && Time.unscaledTime - _remoteDeathSavePendingAt < RemoteDeathSaveCoalesceSec + 5f)
                return;

            float wait = RemoteDeathSaveCoalesceSec - (Time.unscaledTime - _lastRemoteDeathSaveAt);
            if (wait <= 0f)
            {
                _remoteDeathSavePending = false;
                SaveAfterRemoteDeath();
                return;
            }

            Controller ctrl = Singleton<Controller>.Instance;
            if (ctrl == null)
                return;
            _remoteDeathSavePending = true;
            _remoteDeathSavePendingAt = Time.unscaledTime;
            ctrl.Invoke(delegate
            {
                _remoteDeathSavePending = false;
                SaveAfterRemoteDeath();
            }, wait, timeScaleDependent: false);
        }

        private void SaveAfterRemoteDeath()
        {
            if (_net.Role != NetworkRole.Host || !_net.IsConnected)
                return;
            SaveManager save = Singleton<SaveManager>.Instance;
            if (save == null)
                return;
            // Not inside the host's dream (it would strand the host on the pad): waking saves.
            if (DWMPHorde.Sync.DreamSyncManager.IsLocalMidDream)
                return;
            _lastRemoteDeathSaveAt = Time.unscaledTime;
            save.Save(doJson: true);
        }

        internal void HandleNightDeathState(NightDeathStateMessage msg)
        {
            int hostId = _net.HostPlayerId > 0 ? _net.HostPlayerId : 1;
            if (msg.ResumeDead)
            {
                // Host: this player died this night before it left; it is down until the morning.
                if (_net.Role != NetworkRole.Client || _net.CurrentReceivePlayerId != hostId
                    || DeathStateTracker.LocalNightDeath)
                    return;
                ModRuntime.LegacyInfo("[Death] Rejoined after dying this night — spectating until morning");
                DeathStateTracker.OnLocalNightDeath(new Vector3(msg.PosX, msg.PosY, msg.PosZ));
                Patches.NightDeathSkipDayPatch.EnterNightDeathSpectator();
                return;
            }
            if (!msg.AllDeadTrigger && !msg.PartyWipe)
                return;

            // Host is sole AllDeadTrigger emitter (DeathStateTracker.TryResolveNightMorning).
            if (_net.Role == NetworkRole.Host)
            {
                if (_net.CurrentReceivePlayerId > 0)
                    ModRuntime.LegacyInfo(
                        $"[Death] Rejected peer AllDeadTrigger from p{_net.CurrentReceivePlayerId}");
                return;
            }

            // Client: only accept morning resolve from host.
            if (_net.CurrentReceivePlayerId != hostId)
            {
                ModRuntime.LegacyInfo(
                    $"[Death] Rejected AllDeadTrigger from non-host p{_net.CurrentReceivePlayerId}");
                return;
            }

            if (msg.PartyWipe)
            {
                ModRuntime.LegacyInfo("[Death] Party wipe on permadeath difficulty — running permadeath outcome");
                Patches.PartyWipeOutcome.Begin("host PartyWipe");
                return;
            }

            ModRuntime.LegacyInfo("[Death] All dead at night — exiting spectator for morning");

            // Home, as at any other morning: leaving spectate with the saved position put the
            // players who died earlier back where they fell, while the last to die and the
            // host woke at home.
            DeathStateTracker.ClientReleaseNightDeadAtMorning();

            DeathStateTracker.Reset();
        }

        /// <summary>
        /// Host morning edge: leave night-death spectate, go home, drop night-death marks.
        /// Idempotent (a peer that is not night-dead only clears its remote bookkeeping),
        /// so a duplicate, a late join, or a reconnect around dawn is harmless.
        /// </summary>
        internal void HandleNightDeathRelease(NightDeathReleaseMessage msg)
        {
            if (_net.Role != NetworkRole.Client)
                return;
            int hostId = _net.HostPlayerId > 0 ? _net.HostPlayerId : 1;
            if (_net.CurrentReceivePlayerId != hostId)
            {
                ModRuntime.LegacyInfo(
                    $"[Death] Rejected NightDeathRelease from non-host p{_net.CurrentReceivePlayerId}");
                return;
            }

            ModRuntime.LegacyInfo($"[Death] Host morning release (day {msg.Day})");
            DeathStateTracker.ClientReleaseNightDeadAtMorning();
        }

        /// <summary>
        /// Host startAfterNight ran; apply this peer's own survival reward. Trader
        /// standing is per-player, so it is written straight into the local Flags state.
        /// </summary>
        internal void HandleMorningReward(MorningRewardMessage msg)
        {
            if (_net.Role != NetworkRole.Client)
                return;
            int hostId = _net.HostPlayerId > 0 ? _net.HostPlayerId : 1;
            if (_net.CurrentReceivePlayerId != hostId)
                return;

            Player player = Player.Instance;
            bool nightmare = InstalledGame.IsNightmare;
            bool settlePittance = nightmare && msg.Saturation == 0f;
            if (player == null || (!settlePittance && DeathStateTracker.LocalNightDeath))
                return;

            if (nightmare && !ClientStateBackup.TrySetNightmareMorningReward(player, msg.Day))
                return;

            int pittance = settlePittance ? PlayerPrefs.GetInt("Pittance") : 0;
            if (nightmare)
                PlayerPrefs.SetInt("Pittance", 0);

            if (!string.IsNullOrEmpty(msg.TraderName) && (msg.Reputation != 0 || pittance != 0))
            {
                Flags flags = Singleton<Flags>.Instance;
                if (flags != null)
                {
                    Flags.NPCState state = flags.getNPCState(msg.TraderName);
                    if (state == null)
                    {
                        state = new Flags.NPCState { name = msg.TraderName, wantsToTalk = true };
                        flags.npcStates.Add(state);
                    }
                    bool sharedRep = SessionSettings.SharedTraderReputation;
                    // When shared trader reputation is on, the host already added every surviving
                    // player's batch into the party standing and broadcast ReputationSync.
                    if (!sharedRep)
                        state.reputation += msg.Reputation;
                    if (pittance != 0)
                    {
                        state.reputation += pittance;
                        if (sharedRep)
                        {
                            Patches.ReputationSyncUtil.MirrorSharedTraderReputation(msg.TraderName, state.reputation);
                            var repMsg = new ReputationSyncMessage
                            {
                                NpcName = msg.TraderName,
                                Reputation = state.reputation
                            };
                            _net.Broadcast(NetMessageType.ReputationSync, w => repMsg.Serialize(w),
                                LiteNetLib.DeliveryMethod.ReliableOrdered);
                        }
                    }

                    string traderName = msg.TraderName;
                    Controller ctrl = Singleton<Controller>.Instance;
                    if (ctrl != null && msg.Reputation != 0)
                        ScheduleMorningReputationPopup(ctrl, traderName, msg.Reputation, nightmare);
                    if (ctrl != null && pittance != 0)
                        ScheduleMorningReputationPopup(ctrl, traderName, pittance, nightmare);
                }
            }

            if (msg.Saturation > 0f)
                player.gainSaturation(msg.Saturation);

            if (msg.ShowTraderHelp && Singleton<UI>.Instance != null)
            {
                var help = Singleton<UI>.Instance.displayHelpMessage(
                    Language.Get("Helpmsg_nightTraderReputation", "UI"));
                if (help != null)
                    help.longevity = 10f;
            }

            ModRuntime.LegacyInfo(
                $"[MorningRep] client reward: {msg.TraderName} {msg.Reputation:+0;-0;0} sat {msg.Saturation}, Pittance={pittance:+0;-0;0}");
        }

        private static void ScheduleMorningReputationPopup(Controller controller, string trader, int reputation, bool nightmare)
        {
            string repText = nightmare ? reputation.ToString("+0;-0") : reputation.ToString();
            controller.Invoke(delegate
            {
                UI ui = Singleton<UI>.Instance;
                if (ui != null && ui.journal != null)
                    ui.journal.showJournalInfoPopup("Reputation", Language.Get(trader, "Objects") + ": " + repText);
            }, 3f, timeScaleDependent: true);
        }

        internal void HandleFinalDreamsceneDeath(FinalDreamsceneDeathMessage msg)
        {
            int playerId = _net.CurrentReceivePlayerId;
            if (playerId <= 0)
            {
                ModLog.WarnRate(LogCat.Death, "final-dream-death-unknown-sender",
                    "[FinalDreamscene] ignored remote death with unknown sender id=" + playerId);
                return;
            }
            ModRuntime.LegacyInfo($"[FinalDreamscene] Received remote death notification for player {playerId}");

            RemotePlayerProxy diedProxy = _net.GetProxy(playerId);
            if (diedProxy != null)
            {
                CharBase cb = diedProxy.CachedCharBase;
                if (cb != null)
                {
                    cb.alive = false;
                    cb.Health = 0f;
                }
                var deathCols = diedProxy.CachedColliders;
                if (deathCols != null)
                {
                    for (int ci = 0; ci < deathCols.Length; ci++)
                    {
                        if (deathCols[ci] != null)
                            deathCols[ci].enabled = false;
                    }
                }
                _net.GetOrCreateState(playerId).IsDeadInDream = true;
                ClearProxyHeldLightsAndBurn(diedProxy, playerId);
            }

            Sync.FinalDreamsceneManager.OnRemoteDeathInDream(playerId);
        }

        /// <summary>
        /// Extinguish held torch emitters/particles, flare/item lights, flashlight cone, lantern
        /// ambient, and active burn on a dead remote proxy so flames never float in mid-air.
        /// </summary>
        private void ClearProxyHeldLightsAndBurn(RemotePlayerProxy proxy, int playerId)
        {
            if (proxy == null)
                return;
            try
            {
                PlayerLightFxAmbientNetHandlers.RemoveAllItemEmitters(proxy.transform);
                PlayerLightFxAmbientNetHandlers.ApplyRemoteLanternAmbient(proxy, playerId, false, default);
                _net.DestroyRemoteItemLight(playerId);
                _net.DestroyRemoteFlareLight(playerId);

                Transform flashT = proxy.transform.Find("Flashlight");
                if (flashT != null && flashT.gameObject.activeSelf)
                    flashT.gameObject.SetActive(false);

                Burn burn = proxy.GetComponent<Burn>();
                if (burn != null)
                    burn.stop();

                var state = _net.GetOrCreateState(playerId);
                state.AppliedLightOn = false;
                state.AppliedFlash = false;
                state.AppliedEmitter = false;
                state.AppliedItemLight = false;
                state.AppliedAmbient = false;
                state.AppliedLightItemType = "";
                state.AppliedLightRadius = 0f;
            }
            catch (System.Exception ex)
            {
                ModLog.Swallowed(ex);
            }
        }
    }
}
