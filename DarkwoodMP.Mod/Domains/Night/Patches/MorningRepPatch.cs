using System.Collections.Generic;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Morning survival reward is per-player. Vanilla <c>startAfterNight(!isAfterDeath)</c>
    /// gives no reward after a night death; the host's own death mark is consumed here
    /// (the morning release resets death state one tick earlier, at startDay).
    /// Live ReputationSync ignores isNightTrader, so host and client trader standing
    /// never overwrite each other.
    /// </summary>
    [HarmonyPatch(typeof(Controller), "startAfterNight")]
    public static class MorningRepPatch
    {
        private static bool Prefix(Controller __instance, ref bool withReward)
        {
            // Phase three has not reconnected yet when the shared save refreshes its clock.
            // A joining world still takes its morning state from the host.
            if (ChapterSessionResume.IsPending && !ChapterSessionResume.WasHost)
                return false;

            if (!DeathStateTracker.ConsumeMorningRewardSkip(__instance.day))
                return true;

            ModRuntime.LegacyInfo("[MorningRep] Player died at night — no morning reward");
            // Same effect as vanilla isAfterDeath: skips the trader +rep block and the
            // saturation gain, while spawn / FX / freeze still run.
            withReward = false;
            return true;
        }
    }

    /// <summary>
    /// <c>startAfterNight</c> runs on the host only. Every other surviving peer standing in
    /// the same hideout gets its own copy of the reward exactly once per morning
    /// (<see cref="MorningRewardMessage"/>). Reoccurring Nightmare also settles the
    /// signed Survival Pittance that each fallen player's death coroutine recorded locally.
    /// </summary>
    [HarmonyPatch(typeof(Controller), "startAfterNight")]
    public static class MorningRewardFanOutPatch
    {
        private static int _rewardedDay = -1;

        /// <summary>startDay always precedes startAfterNight; re-arm the once-per-morning guard.</summary>
        internal static void ArmForNewMorning() => _rewardedDay = -1;

        /// <summary>Session end: a reloaded save may replay the same morning.</summary>
        internal static void Reset() => _rewardedDay = -1;

        private static void Postfix(Controller __instance)
        {
            var net = ModRuntime.Network;
            if (net == null || net.Role != NetworkRole.Host || !net.IsConnected)
                return;
            if (LanNetworkManager.IsApplyingRemoteState)
                return;

            int day = __instance.day;
            if (_rewardedDay == day)
                return;
            _rewardedDay = day;

            try
            {
                HostAwayMorning.TryRun(net, __instance);
                FanOut(net, __instance, day);
            }
            finally
            {
                DeathStateTracker.ClearMorningDeadMarks();
            }
        }

        private static void FanOut(LanNetworkManager net, Controller ctrl, int day)
        {
            bool sharedRep = SessionSettings.SharedTraderReputation;
            // Vanilla sets isAfterNight only when the host stands in its hideout; otherwise
            // HostAwayMorning ran it on the hideouts peers are in. When shared trader reputation
            // is on, surviving the night always awards reputation regardless of hideout/visitor.
            if (!ctrl.isAfterNight && !sharedRep)
                return;
            var flags = Singleton<Flags>.Instance;
            var scenarios = Singleton<NightScenarios>.Instance;
            bool showHelp = scenarios != null && scenarios.scenarioId == 4
                && Core.currentProfile != null && !Core.currentProfile.skippedPrologue;
            bool treeBurnt = flags != null && flags.isFlagTrue("talkingTree_burnt");
            string defaultTrader = Core.currentProfile != null && Core.currentProfile.chapter == 2
                ? "theThree" : "nightTrader";
            int fallbackRate = Core.currentProfile != null && Core.currentProfile.chapter == 2 ? 250 : 100;
            int sharedDelta = 0;

            // When shared trader reputation is on and the host survived outside the vanilla
            // trader-reward path (e.g. away from a hideout or in a hideout with no visitor),
            // make sure the host's own survival batch is counted too.
            if (sharedRep && !treeBurnt)
            {
                bool hostFallen = DeathStateTracker.WasNightDeadAtMorning(net.LocalPlayerId, day)
                    || DeathStateTracker.LocalNightDeath;
                Player hostPlayer = Player.Instance;
                bool hostAlive = hostPlayer != null && hostPlayer.alive;
                bool hostGotVanillaTraderRep = ctrl.isAfterNight && HostAwayMorning.HostGotTraderReward;
                if (!hostFallen && hostAlive && !hostGotVanillaTraderRep)
                {
                    Location hostLoc = hostPlayer.whereAmI != null ? hostPlayer.whereAmI.bigLocation : null;
                    sharedDelta += hostLoc != null ? MorningRewardTable.ReputationFor(hostLoc) : fallbackRate;
                }
            }

            foreach (RemotePlayerProxy proxy in new List<RemotePlayerProxy>(net.GetAllProxies()))
            {
                if (proxy == null)
                    continue;
                int id = proxy.PlayerId;
                bool fallen = DeathStateTracker.WasNightDeadAtMorning(id, day);
                if (id <= 0 || (fallen && !InstalledGame.IsNightmare))
                    continue;
                CharBase cb = proxy.CachedCharBase;
                if (!fallen && cb != null && !cb.alive)
                    continue;
                // Standing with the morning's trader, at the rate of the hideout the player greets the
                // morning in (he came to one hideout; the others still earned it).
                Location loc = HostAwayMorning.PeerHome(proxy, fallen);
                if (!sharedRep && (loc == null || !HostAwayMorning.HadMorning(loc)))
                    continue;

                NPC trader = HostAwayMorning.MorningTrader;
                NPC wolf = HostAwayMorning.MorningWolf;
                bool traderRep = (trader != null || sharedRep) && !treeBurnt;
                bool vigilant = InstalledGame.IsNightmare && proxy.RemoteSkills.Contains("vigilant");
                int repGain = 0;
                string traderName = string.Empty;
                if (traderRep)
                {
                    if (!fallen || vigilant)
                        repGain = loc != null ? MorningRewardTable.ReputationFor(loc) : fallbackRate;
                    traderName = trader != null ? trader.name : defaultTrader;
                }
                else if (InstalledGame.IsNightmare && !fallen && wolf != null)
                {
                    repGain = Core.currentProfile != null && (int)Core.currentProfile.difficulty > 0 ? 30 : 40;
                    traderName = wolf.name;
                }
                if (sharedRep && repGain != 0)
                    sharedDelta += repGain;

                var msg = new MorningRewardMessage
                {
                    Day = day,
                    TraderName = traderName,
                    Reputation = repGain,
                    Saturation = fallen ? 0f : 10f,
                    ShowTraderHelp = !fallen && showHelp
                };
                net.SendToPlayer(id, NetMessageType.MorningReward, w => msg.Serialize(w),
                    DeliveryMethod.ReliableOrdered);
                ModRuntime.LegacyInfo($"[MorningRep] p{id} at {(loc != null ? loc.name : "world")}: {(fallen ? "settle Pittance" : $"{traderName} +{repGain}")}");
            }

            if (sharedRep && flags != null)
            {
                string canonicalTrader = HostAwayMorning.MorningTrader != null
                    ? HostAwayMorning.MorningTrader.name : defaultTrader;
                Flags.NPCState st = flags.getNPCState(canonicalTrader);
                if (st == null)
                {
                    st = new Flags.NPCState { name = canonicalTrader, wantsToTalk = true };
                    flags.npcStates.Add(st);
                }
                if (sharedDelta != 0)
                    st.reputation += sharedDelta;
                ReputationSyncUtil.MirrorSharedTraderReputation(canonicalTrader, st.reputation);
                NpcAttackedIdSync.BroadcastFromHost(canonicalTrader, st.reputation, st.attackedID,
                    hasDead: true, dead: st.dead, deadId: st.deadID);
                ModRuntime.LegacyInfo($"[MorningRep] shared party standing '{canonicalTrader}' ({sharedDelta:+0;-0;0} extra) → {st.reputation}");
            }
        }
    }

    /// <summary>
    /// Vanilla <c>startAfterNight</c> runs the morning on the hideout the local player stands in
    /// and does nothing anywhere else ("Location not found for morning event"). With the shared
    /// clock and several players, players greet the morning in different hideouts, or the host
    /// is out in the forest: only the host's hideout (or nobody's) got a morning. Every hideout a
    /// living player stands in now gets the world half of vanilla's morning: the end-of-night
    /// effect, its lights, the night's creatures cleared. The morning visitor (the night trader, or
    /// the Wolfman on his mornings) is one man and comes to one hideout only, the one with the most
    /// players (<see cref="MorningVisitorPolicy"/>): every occupied hideout spawned its own trader,
    /// two copies of one man. The players elsewhere still get their standing and walk over to trade.
    /// The host gets no reward or end-of-night screen effect where it is not home; with the host
    /// away the morning freeze is the clock alone.
    /// </summary>
    internal static class HostAwayMorning
    {
        /// <summary>Hideouts this morning ran on beside the host's own vanilla one.</summary>
        private static readonly List<Location> _extra = new List<Location>(4); // reset-in: Reset
        private static Location _hostHome; // reset-in: Reset
        private static Controller _frozeClock; // reset-in: ReleaseClock (called from Reset)
        /// <summary>The night trader who came this morning (null: the Wolfman came, or nobody).</summary>
        private static NPC _trader; // reset-in: Reset
        /// <summary>The Wolfman if he visited this morning instead of the night trader.</summary>
        private static NPC _wolf; // reset-in: Reset

        /// <summary>This hideout had a morning (the host's own, or one run here).</summary>
        internal static bool HadMorning(Location loc)
            => loc != null && (loc == _hostHome || _extra.Contains(loc));

        /// <summary>The night trader who came this morning, wherever he went.</summary>
        internal static NPC MorningTrader => _trader != null ? _trader : null;

        /// <summary>True when the host stood in a hideout and the morning trader visited it (vanilla added host's reward).</summary>
        internal static bool HostGotTraderReward => _hostHome != null && _trader != null;

        /// <summary>The Wolfman who came this morning, wherever he went.</summary>
        internal static NPC MorningWolf => _wolf != null ? _wolf : null;

        internal static void TryRun(LanNetworkManager net, Controller ctrl)
        {
            _extra.Clear();
            _trader = null;
            _wolf = null;
            Player host = Player.Instance;
            Location hostLoc = host != null && host.whereAmI != null ? host.whereAmI.bigLocation : null;
            // Vanilla ran it where the host stands when that is a hideout (isAfterNight set).
            _hostHome = ctrl.isAfterNight && hostLoc != null && hostLoc.playerBase ? hostLoc : null;
            // Read before anything moves: vanilla's choice at the host's hideout already ran.
            bool wolf = WolfComes();

            var homes = new List<Location>(4);
            var counts = new List<int>(4);
            var lowestIds = new List<int>(4);
            if (_hostHome != null)
                Count(homes, counts, lowestIds, _hostHome, net.LocalPlayerId);
            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
            {
                if (proxy == null)
                    continue;
                bool fallen = InstalledGame.IsNightmare && DeathStateTracker.WasNightDeadAtMorning(proxy.PlayerId, ctrl.day);
                CharBase cb = proxy.CachedCharBase;
                if (!fallen && cb != null && !cb.alive)
                    continue;
                Location loc = PeerHome(proxy, fallen);
                if (loc != null && loc.playerBase)
                    Count(homes, counts, lowestIds, loc, proxy.PlayerId);
            }
            int pick = MorningVisitorPolicy.Pick(counts.ToArray(), lowestIds.ToArray(),
                _hostHome != null ? homes.IndexOf(_hostHome) : -1);
            Location visited = pick >= 0 ? homes[pick] : null;

            // Vanilla already put the visitor at the host's hideout. When he belongs to a
            // fuller one he walks over instead of doubling: a second copy would trade,
            // raid and pay out twice.
            bool relocate = visited != null && _hostHome != null && visited != _hostHome
                && (wolf ? _hostHome.wolf != null : _hostHome.trader != null);
            for (int i = 0; i < homes.Count; i++)
            {
                if (homes[i] == _hostHome)
                    continue;
                RunOn(ctrl, homes[i], homes[i] == visited && !relocate, wolf);
                _extra.Add(homes[i]);
            }
            if (relocate)
                MoveVisitor(_hostHome, visited);
            if (visited != null && visited.trader != null)
                _trader = visited.trader.GetComponent<NPC>();
            if (visited != null && visited.wolf != null)
                _wolf = visited.wolf.GetComponent<NPC>();
        }

        internal static Location PeerHome(RemotePlayerProxy proxy, bool fallen)
        {
            if (fallen)
            {
                Location home = DeathStateTracker.RemoteRespawnHome(proxy);
                if (home != null)
                    return home;
            }
            return Location.getAtPos(proxy.transform.position);
        }

        private static void Count(List<Location> homes, List<int> counts, List<int> lowestIds, Location loc, int playerId)
        {
            int i = homes.IndexOf(loc);
            if (i < 0)
            {
                homes.Add(loc);
                counts.Add(1);
                lowestIds.Add(playerId);
                return;
            }
            counts[i]++;
            if (playerId < lowestIds[i])
                lowestIds[i] = playerId;
        }

        /// <summary>Same wolf / trader choice as vanilla <c>Controller.startAfterNight</c>.</summary>
        private static bool WolfComes()
        {
            var flags = Singleton<Flags>.Instance;
            if (flags == null)
                return false;
            var wg = Singleton<WorldGenerator>.Instance;
            return !flags.isFlagTrue("wolf_killed")
                && (flags.isFlagTrue("wolf_inPlayerHideout")
                    || (!flags.isFlagTrue("wolf_cameToPlayerHideout")
                        && !flags.isFlagTrue("wolf_shownOpeningDialogue")
                        && (wg == null || wg.chapterID <= 1)));
        }

        /// <summary>
        /// Vanilla put the visitor at the host's hideout; he walks over to the fuller one. Moved, not
        /// destroyed and respawned: vanilla's reputation popup reads that trader 3 s later.
        /// </summary>
        private static void MoveVisitor(Location from, Location to)
        {
            if (from.wolf != null && to.wolf == null && to.wolfPosition != null)
            {
                Transform spot = to.wolfPosition.transform;
                Place(from.wolf, to, spot.position, Quaternion.Euler(90f, spot.rotation.eulerAngles.y, 0f));
                to.wolf = from.wolf;
                from.wolf = null;
            }
            if (from.trader != null && to.trader == null && to.traderPosition != null)
            {
                Transform spot = to.traderPosition.transform;
                Vector3 euler = to.chapterId == 2 ? spot.rotation.eulerAngles : Vector3.zero;
                euler.x = 90f;
                Place(from.trader, to, spot.position, Quaternion.Euler(euler));
                to.trader = from.trader;
                from.trader = null;
            }
            ModRuntime.LegacyInfo($"[DayNight] morning visitor goes to '{to.name}', not the host's '{from.name}'");
        }

        private static void Place(GameObject go, Location to, Vector3 pos, Quaternion rot)
        {
            Transform t = go.transform;
            t.SetParent(to.characters, worldPositionStays: true);
            t.SetPositionAndRotation(pos, rot);
            // Where he returns to when he strays (set from his spawn spot once he initialises).
            Character ch = go.GetComponent<Character>();
            if (ch != null && ch.baseLocation != null)
            {
                ch.baseLocation = to;
                ch.baseCharacters = to.characters;
                ch.spawnPoint = pos;
            }
        }

        private static void RunOn(Controller ctrl, Location loc, bool visited, bool wolf)
        {
            ctrl.isAfterNight = true;
            Core.AddPrefab("FX/efekt_konca_nocy", loc.transform.position, Quaternion.identity, null);
            if (visited && wolf)
            {
                loc.spawnWolf();
            }
            else if (visited)
            {
                loc.despawnWolf();
                if (!Singleton<Flags>.Instance.isFlagTrue("talkingTree_burnt"))
                    loc.spawnTrader();
            }
            ctrl.gaveAfterNightRewards = true;
            loc.enableAllLights();
            loc.removeCharacters();
            // Vanilla freezes through the timeFreeze effect on the player at home; the host is not
            // at this one.
            if (_hostHome == null && ctrl.DoUpdateTime)
            {
                ctrl.DoUpdateTime = false;
                _frozeClock = ctrl;
            }
            ModRuntime.LegacyInfo($"[DayNight] morning at peer hideout '{loc.name}'{(visited ? " (visitor comes here)" : string.Empty)}");
        }

        /// <summary>Host endAfterNight: vanilla despawns the trader where the host stands, not at these.</summary>
        internal static void OnEnded(bool byKillingTrader)
        {
            for (int i = 0; i < _extra.Count; i++)
            {
                Location loc = _extra[i];
                if (loc != null && loc.trader != null && !byKillingTrader)
                    Object.Destroy(loc.trader);
            }
            _extra.Clear();
            _hostHome = null;
            _trader = null;
            _wolf = null;
            ReleaseClock();
        }

        /// <summary>Session end: hand back a clock this morning stopped.</summary>
        internal static void Reset()
        {
            _extra.Clear();
            _hostHome = null;
            _trader = null;
            _wolf = null;
            ReleaseClock();
        }

        private static void ReleaseClock()
        {
            Controller ctrl = _frozeClock;
            _frozeClock = null;
            if (ctrl != null)
                ctrl.DoUpdateTime = true;
        }
    }

    /// <summary>Vanilla startAfterNight trader standing table (Controller ~1173-1195).</summary>
    public static class MorningRewardTable
    {
        internal static int ReputationFor(Location hideout)
        {
            GameProfile profile = Core.currentProfile;
            if (!InstalledGame.IsNightmare || profile == null)
                return ReputationFor(hideout.hideoutId, hideout.chapterId);

            bool harder = (int)profile.difficulty > 0;
            int reputation = 0;
            if (hideout.hideoutId == 1 && hideout.chapterId == 1)
                reputation = harder ? 60 : 80;
            else if ((hideout.hideoutId == 1 && hideout.chapterId == 2) || profile.chapter == 2)
                reputation = harder ? 160 : 220;
            else if (hideout.hideoutId == 2)
                reputation = harder ? 80 : 120;
            else if (hideout.hideoutId == 3)
                reputation = harder ? 160 : 200;

            if ((int)profile.difficulty == 20 && profile.backerOnlyContent)
                reputation -= 10;
            if (profile.bool3)
                reputation += 10;
            return reputation;
        }

        public static int ReputationFor(int hideoutId, int chapterId)
        {
            if (hideoutId == 1)
            {
                if (chapterId == 1) return 100;
                if (chapterId == 2) return 250;
                return 0;
            }
            if (hideoutId == 2) return 150;
            if (hideoutId == 3) return 200;
            return 0;
        }
    }

    /// <summary>
    /// Host morning edge: release every night-dead peer. Runs on <c>startDay</c> so the
    /// host's own <c>startAfterNight</c> one minute later already finds its player at home.
    /// </summary>
    [HarmonyPatch(typeof(Controller), "startDay")]
    public static class MorningNightDeathReleasePatch
    {
        private static void Postfix()
        {
            if (LanNetworkManager.IsApplyingRemoteState || TraverseHack.ApplyingFromNetwork)
                return;
            MorningRewardFanOutPatch.ArmForNewMorning();
            DeathStateTracker.HostReleaseNightDeadAtMorning("startDay");
            if (InstalledGame.NightmareCoopEnabled && NetGuard.ConnectedHost(out _)
                && Core.currentProfile != null && Core.currentProfile.int4 == 1 && Core.currentProfile.chapter < 2)
            {
                Flags flags = Singleton<Flags>.Instance;
                if (flags != null && flags.isFlagTrue("wolf_killed"))
                    flags.setFlag("wolf_killed", false);
            }
        }
    }
}
