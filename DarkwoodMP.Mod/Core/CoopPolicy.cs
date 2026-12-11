namespace DWMPHorde
{
    /// <summary>
    /// Pure multiplayer policy helpers (no Unity). PathB tests exercise these
    /// without game assemblies; runtime patches call the same decisions.
    /// </summary>
    public static class CoopTimePolicy
    {
        /// <summary>
        /// Client must not advance Controller.CurrentTime / day-chain edges;
        /// host TimeSync is the sole clock authority.
        /// </summary>
        public static bool ShouldSuppressClientClock(bool isConnected, bool isClient)
            => isConnected && isClient;

        /// <summary>
        /// When applying host TimeSync, only update clock UI and ambient. Do not
        /// call refreshTime() which fires startDay / startAfterNight / night setMe.
        /// </summary>
        public static bool ShouldUseRefreshTimeNoLogicOnClientSync => true;

        /// <summary>
        /// Vanilla stops the clock while the player is inside an outside location (village,
        /// bunker, basement). One shared clock step: a world-wide hold (the morning, the day-1 prologue wait, a
        /// load) stops it for everyone. Otherwise it runs while any player counts: in the open
        /// world and not in a freeze vanilla puts on that one player (dying, dead until morning,
        /// the Wolf's trap). A peer counts only on its own report: one still loading or in the
        /// opening movie does not run the clock.
        /// </summary>
        public static bool SharedClockSteps(bool worldHeld, bool hostCounts, bool anyRemoteCounts)
            => !worldHeld && (hostCounts || anyRemoteCounts);

        public enum MorningFreezeVisualAction : byte
        {
            None = 0,
            Add = 1,
            Remove = 2
        }

        /// <summary>
        /// Client morning freeze visual (grey LUT + timeFreeze icon) decision from host TimeSync.
        /// Once any player leaves the hideout (<paramref name="morningClockReleased"/>), the freeze
        /// clears for everyone and is never re-added even while the trader hold keeps isAfterNight true.
        /// </summary>
        public static MorningFreezeVisualAction ResolveMorningFreezeVisual(
            bool wasAfterNight, bool isAfterNight, bool morningClockReleased,
            bool localInsideHideout, bool hasLocalTimeFreezeEffect)
        {
            if (!isAfterNight)
                return wasAfterNight ? MorningFreezeVisualAction.Remove : MorningFreezeVisualAction.None;
            if (morningClockReleased)
                return hasLocalTimeFreezeEffect ? MorningFreezeVisualAction.Remove : MorningFreezeVisualAction.None;
            return !wasAfterNight && localInsideHideout && !hasLocalTimeFreezeEffect
                ? MorningFreezeVisualAction.Add
                : MorningFreezeVisualAction.None;
        }

        public const int MinutesPerDay = 1440;

        public static int WrapMinute(int time)
        {
            int m = time % MinutesPerDay;
            if (m < 0) m += MinutesPerDay;
            return m;
        }

        /// <summary>
        /// True when a short forward clock step crosses <paramref name="targetMinute"/>.
        /// Vanilla fires on exact equality; TimeSync can skip that minute.
        /// Steps longer than <paramref name="maxStep"/> are late-join or dream jumps.
        /// </summary>
        public static bool LiveStepCrossedMinute(int prevTime, int newTime, int targetMinute, int maxStep = 8)
        {
            prevTime = WrapMinute(prevTime);
            newTime = WrapMinute(newTime);
            targetMinute = WrapMinute(targetMinute);
            if (prevTime == newTime) return false;

            int step = newTime > prevTime
                ? newTime - prevTime
                : (MinutesPerDay - prevTime) + newTime;
            if (step <= 0 || step > maxStep) return false;

            if (newTime > prevTime)
                return targetMinute > prevTime && targetMinute <= newTime;
            return targetMinute > prevTime || targetMinute <= newTime;
        }
    }

    /// <summary>
    /// Vanilla's pause menu (Esc) stops the game. In co-op one player's menu must not stop the
    /// others' world: the menu pauses nothing until every player in the session has it open, and
    /// then the whole world pauses. A peer counts as in the menu only on its own report, so a peer
    /// still connecting or loading keeps the world running.
    /// </summary>
    public static class CoopPausePolicy
    {
        public static bool WorldPaused(bool hostInMenu, int peers, int peersInMenu)
            => hostInMenu && peersInMenu >= peers;
    }

    /// <summary>
    /// Party haveItem: same polarity as vanilla EventTriggerRequirement.
    /// activeModifier false means the party must NOT be holding the item.
    /// </summary>
    public static class PartyRequirementPolicy
    {
        public static bool HaveItem(bool partyHas, bool activeModifier)
            => partyHas ? activeModifier : !activeModifier;

        /// <summary>Vanilla health / darknessState: <c>value &gt;= area ? activeModifier : !activeModifier</c>.</summary>
        public static bool AtLeast(float value, float area, bool activeModifier)
            => value >= area ? activeModifier : !activeModifier;

        /// <summary>Vanilla enemiesAttacking: <c>count &lt; amount ? activeModifier : !activeModifier</c>.</summary>
        public static bool Below(int count, int amount, bool activeModifier)
            => count < amount ? activeModifier : !activeModifier;
    }

    /// <summary>
    /// Achievements ride the flag channel with an "achievement:" name prefix: an unlock is
    /// a shared-world fact and the per-machine <c>Flags.achievements</c> list is never
    /// synced, so without this whoever never ran the step never got the Steam achievement.
    /// </summary>
    public static class AchievementSyncPolicy
    {
        public const string FlagPrefix = "achievement:";

        public static bool TryParseAchievementFlag(string name, out string achievementId)
        {
            achievementId = null;
            if (string.IsNullOrEmpty(name) || !name.StartsWith(FlagPrefix, System.StringComparison.Ordinal))
                return false;
            achievementId = name.Substring(FlagPrefix.Length);
            return achievementId.Length > 0;
        }
    }

    /// <summary>
    /// Personal permadeath is a single-player profile end. A connected client
    /// dies on the shared night/day path instead of a local game-over the host
    /// never sees. Lives are the value before vanilla decrements them.
    /// </summary>
    public static class PermadeathPolicy
    {
        public const int Normal = 0;
        public const int Hard = 10;
        public const int Nightmare = 20;

        /// <summary>
        /// Connected host and clients share one death model: a death that vanilla
        /// would turn into permadeath is rewritten to the normal night/day death.
        /// </summary>
        public static bool UsesSharedDeath(bool connected, int difficulty, int livesBeforeDeath)
            => connected && IsPermadeathDeath(difficulty, livesBeforeDeath);

        /// <summary>Vanilla <c>Player.onDeath</c> permadeath branch (lives before the decrement).</summary>
        public static bool IsPermadeathDeath(int difficulty, int livesBeforeDeath)
        {
            if (difficulty == Nightmare) return true;
            if (difficulty == Hard && livesBeforeDeath <= 1) return true;
            return false;
        }

        /// <summary>Reoccurring Nightmare decrements lives in Player.die, before Player.onDeath.</summary>
        internal static bool IsOverhaulPermadeathDeath(int difficulty, int remainingLives)
            => difficulty > Nightmare || (difficulty >= Hard && remainingLives <= 0);

        /// <summary>
        /// A night party wipe ends the run for everyone only when every dead peer's
        /// death was permadeath-eligible. Anyone with a life left makes it a normal
        /// all-dead morning.
        /// </summary>
        public static bool PartyWipeEndsRun(bool localDeathEligible, int remoteDeaths, int remoteEligibleDeaths)
            => localDeathEligible && remoteEligibleDeaths >= remoteDeaths;

        /// <summary>
        /// The morning edge version of the wipe check: the host is down and eligible and
        /// every connected remote is recorded dead and eligible (a day one-life death
        /// spectates until morning, so the wipe can land here, not only at night).
        /// </summary>
        public static bool MorningWipeApplies(bool localDownEligible, int remoteDead, int remoteEligibleDead, int totalRemotes)
            => localDownEligible && totalRemotes >= 0 && remoteDead == totalRemotes && remoteEligibleDead >= remoteDead;
    }

    /// <summary>
    /// Clients must not write DynamicSave / Flags to disk except during
    /// host-coordinated SaveSync. Personal bag/skills go through ClientStateBackup;
    /// the host owns the shared world save.
    /// </summary>
    public static class ClientWorldSavePolicy
    {
        public static bool ShouldBlockConnectedClientWorldSave(
            bool connectedClient, bool hostCoordinatedSaveInProgress)
            => ShouldBlockClientWorldSave(connectedClient, hostCoordinatedSaveInProgress);

        internal static bool ShouldBlockClientWorldSave(bool clientRole, bool hostCoordinatedSaveInProgress)
            => clientRole && !hostCoordinatedSaveInProgress;
    }

    /// <summary>
    /// Dream end / cleanup classification. Failure paths must not MarkCompleted
    /// or fall through to the preset default reward.
    /// </summary>
    public static class DreamOutcomePolicy
    {
        public static bool IsRejectedOutcome(string outcomeName)
        {
            if (string.IsNullOrEmpty(outcomeName)) return false;
            return outcomeName.StartsWith("rejected", System.StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsFailureCleanup(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return false;
            if (IsRejectedOutcome(reason)) return true;
            return reason == "storyEndTimeout"
                || reason == "disconnected"
                || reason == "hostLostMidDream"
                || reason == "prepareLocationFailed"
                || reason == "prepare_failed";
        }

        public static bool IsNonRewardOutcome(string outcomeName)
        {
            if (string.IsNullOrEmpty(outcomeName)) return true;
            if (IsFailureCleanup(outcomeName)) return true;
            return outcomeName == "playerDeath"
                || outcomeName == "allDead"
                || outcomeName.StartsWith("scene:", System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Party-once latch only on real clears, not rejects / disconnect.</summary>
        public static bool ShouldMarkCompletedOnEnd(string outcomeName)
            => !IsFailureCleanup(outcomeName);
    }

    /// <summary>Dialog outcome rules: whose bag, whose standing, who applies.</summary>
    public static class DialogApplyPolicy
    {
        /// <summary>
        /// <c>NPC.name</c> of the hideout's morning traders: the Trader ("nightTrader") and, in
        /// chapter 2, the Three. Each player earns a standing with them by living through the
        /// night, so it is that player's own. Every other NPC's standing is the party's, the ones
        /// who trade included (the Wolf, Piotrek, the Doctor, the underground soldier): one stock,
        /// one standing to spend on it.
        /// </summary>
        private static readonly string[] MorningTraderNpcNames = { "nightTrader", "theThree" };

        /// <summary>The morning traders: their standing is each player's own.</summary>
        public static bool IsPerPlayerReputationNpcName(string npcName)
        {
            if (string.IsNullOrEmpty(npcName)) return false;
            for (int i = 0; i < MorningTraderNpcNames.Length; i++)
            {
                if (string.Equals(npcName, MorningTraderNpcNames[i], System.StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Host: a client's trade moves the party's standing with a trader by
        /// <paramref name="delta"/>. Refused when the party no longer has that much to spend
        /// (another player spent it first); earning is always fine.
        /// </summary>
        public static bool SharedStandingCovers(int standing, int delta)
            => delta >= 0 || standing + delta >= 0;

        /// <summary>Shared NPC reputation defers on client; night traders apply locally.</summary>
        public static bool ShouldDeferSharedReputation(bool isNightTrader)
            => !isNightTrader;

        public static bool ShouldSuppressPersonalInventoryMutation(bool hostApplyingRemoteOutcome)
            => hostApplyingRemoteOutcome;

        /// <summary>
        /// Client co-op board apply: skip world mutations; host will re-run via DialogOutcomeSync.
        /// </summary>
        public static bool ShouldDeferWorldOnClient(bool isConnected, bool isClient, bool applyingRemote)
            => isConnected && isClient && !applyingRemote;

        /// <summary>Host remote apply must not open cook / leveling UI.</summary>
        public static bool ShouldSuppressCookOnHostRemoteApply(bool hostApplyingRemoteOutcome)
            => hostApplyingRemoteOutcome;
    }

    /// <summary>
    /// GameEvent types that mutate vanilla <c>Player.Instance</c> (bag, recipes,
    /// teleport). World props / journal / flags stay shared. Actor id 0 = late-join
    /// bulk or unknown → skip personal on apply so peers are not party-granted.
    /// </summary>
    public static class GameEventPersonalPolicy
    {
        /// <summary>
        /// Live GameEventsFired: only the stamped actor re-runs personal Player.Instance
        /// effects. ActorPlayerId &lt;= 0 (bulk / unset) never grants personal on apply.
        /// </summary>
        public static bool ShouldRunPersonalEffectsOnApply(int actorPlayerId, int localPlayerId)
            => actorPlayerId > 0 && localPlayerId > 0 && actorPlayerId == localPlayerId;

        /// <summary>
        /// First key a resolver cannot see (null), for a scripted personal transport whose
        /// UniqueObject target may not exist on this machine yet (unspawned pad). Pure so
        /// PathB tests pin it; the resolver wraps the Unity registry with a null guard.
        /// </summary>
        public static string FirstMissingKey(System.Collections.Generic.IEnumerable<string> keys, System.Func<string, bool> resolves)
        {
            if (keys == null || resolves == null)
                return null;
            foreach (string key in keys)
            {
                if (string.IsNullOrEmpty(key))
                    continue;
                bool ok;
                try
                {
                    ok = resolves(key);
                }
                catch
                {
                    ok = false;
                }
                if (!ok)
                    return key;
            }
            return null;
        }
    }

    /// <summary>
    /// Vanilla Player functions a scripted step calls on the player body (runFunction with
    /// targetUniqueObjects "player") that act on the world rather than that body. Every other
    /// Player function such a step calls moves, animates, dresses or equips the body (diveIn,
    /// diveOut, fakeDeathAni, lieDown, pause/resumeAnimation, special_petDog, ...).
    /// </summary>
    public static class CoopStoryPolicy
    {
        public static bool IsWorldPlayerFunction(string fn)
        {
            switch (fn)
            {
                // Night shadow event: CharacterSpawner flags and the generator lights of the
                // location. Its wave (tryToSpawnShadow) is the player's own: it comes around the
                // player the scene plays for (a client's replay asks the host for it), so the host
                // running a peer's scene does not get one around its own body.
                case "pauseShadows":
                case "unpauseShadows":
                case "removeShadows":
                case "shadowLightsTurnOff":
                // Events.refreshWorldEvents.
                case "special_refreshWorldEvents":
                // Story placements measured from the player: redirected to the body of the
                // player the scene belongs to (actor story function patches).
                case "special_hideDoctorsAct2":
                case "special_teleportMaciek":
                case "special_spawnDreamForestSpirit":
                case "wolf_stealSister":
                case "spawnWolfInCurrentHideout":
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>
    /// World flags (WorldFlagsDatabase) that describe one player, not the shared world. They stay
    /// local on every peer: no live FlagSync, no join bulk, no host replay of a peer's dialogue or
    /// GameEvent writing them on the host, no desync compare.
    /// </summary>
    public static class PerPlayerFlagPolicy
    {
        /// <summary>
        /// The player's own experience, from the vanilla setters and readers: the one-time help
        /// popups (map open, first active skill, secondary attack, first drained reloadable), the
        /// first talk to its own home oven, and its night (<c>player_survivedNight</c> set at its
        /// dawn, <c>player_diedDuringNight</c> on its night death; the trader greets by them and
        /// clears both on close). The other <c>player_*</c> flags are world story: the night gift
        /// chest, the radio night, the cellar dream, the hideout unlocks (porter), the epilogue,
        /// and <c>player_transportingFromCh1</c> (carries everyone into chapter 2).
        /// </summary>
        private static readonly string[] ExperienceFlags =
        {
            "player_shownMapPopup",
            "player_shownActiveSkillPopup",
            "player_firstActiveSkillObtained",
            "player_shownSecondaryAttackPopup",
            "player_firstDrainReloadableItem",
            "player_firstOvenInteraction",
            "player_survivedNight",
            "player_diedDuringNight",
            "player_diedAtLeastOneTime"
        };

        /// <summary>Set by vanilla <c>Flags.setCh2flags</c> for every player entering chapter 2.</summary>
        private static readonly string[] Chapter2TrueFlags =
        {
            "player_shownMapPopup",
            "player_shownActiveSkillPopup"
        };

        /// <summary>Per-player flags kept in the client's own character snapshot.</summary>
        public static string[] PersistedFlags => (string[])ExperienceFlags.Clone();

        /// <summary>Per-player flags vanilla turns on when the chapter-2 world is entered.</summary>
        public static string[] Chapter2Flags => (string[])Chapter2TrueFlags.Clone();

        /// <summary>
        /// Where this one player is or is arriving: hideout bookkeeping (<c>player_in*</c>), "at the
        /// doctor's house" (hides talk options there), "entering the road from the radio tower"
        /// (picks the entry spawn). Recomputed from position, so never persisted.
        /// </summary>
        public static bool IsSpatial(string flagName)
        {
            if (string.IsNullOrEmpty(flagName))
                return false;
            return flagName.StartsWith("player_in", System.StringComparison.OrdinalIgnoreCase)
                || flagName.StartsWith("player_at", System.StringComparison.OrdinalIgnoreCase)
                || flagName.StartsWith("player_entering", System.StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsExperience(string flagName)
        {
            if (string.IsNullOrEmpty(flagName))
                return false;
            for (int i = 0; i < ExperienceFlags.Length; i++)
            {
                if (string.Equals(flagName, ExperienceFlags[i], System.StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static bool IsPerPlayer(string flagName) => IsSpatial(flagName) || IsExperience(flagName);

        /// <summary>
        /// Vanilla sets <c>player_survivedNight</c> in <c>startBeforeDay</c>, which a player who died
        /// that night never reaches (<c>skipDay</c> jumps past it). The shared clock reaches it for
        /// everyone; only a player alive at dawn counts as having survived.
        /// </summary>
        public static bool SurvivedNight(int nightDay, int localNightDeathDay)
            => localNightDeathDay != nightDay;
    }

    /// <summary>
    /// A walk-in trigger that shuts the way behind the party (LockBehindPartyGate) counts a player
    /// who walked into it. One who then goes back the way it came (the wedding's groom room back
    /// into the yard) would be shut in there, so it counts again only once it walks in again.
    /// </summary>
    public static class LockGatePolicy
    {
        /// <summary>How far past where it walked in a player has to be to count as gone back.</summary>
        public const float BackMargin = 100f;

        /// <summary>Walked in this close to the centre (put there, not walked): no side to go back to.</summary>
        public const float NoSide = 20f;

        /// <summary>
        /// <paramref name="cameX"/>/<paramref name="cameZ"/>: where the player stood as it walked in,
        /// from the trigger's centre; <paramref name="nowX"/>/<paramref name="nowZ"/>: where it is now.
        /// True when it is out again on the side it came from, further out than where it walked in.
        /// </summary>
        public static bool WentBack(float cameX, float cameZ, float nowX, float nowZ)
        {
            float came = (float)System.Math.Sqrt(cameX * cameX + cameZ * cameZ);
            if (came < NoSide)
                return false;
            float along = (nowX * cameX + nowZ * cameZ) / came;
            return along > came + BackMargin;
        }
    }

    /// <summary>
    /// Personal inventory crafting recipe restore rules for joining/reconnecting clients.
    /// An empty backup recipe list (e.g. captured during the prologue or before the hideout
    /// starting-recipe trigger) must not wipe the basic recipes already loaded onto the body,
    /// and the crafting UI slots should only be force-repopulated once they exist so prefab
    /// initialized flags are not latched while getNextFreeSlot() would still return null.
    /// </summary>
    public static class ClientRecipeRestorePolicy
    {
        public static bool ShouldKeepExistingRecipes(int backupRecipeCount, int existingRecipeCount)
            => backupRecipeCount <= 0 && existingRecipeCount > 0;

        public static bool ShouldRepopulateCraftingSlots(int craftingSlotCount)
            => craftingSlotCount > 0;
    }
}
