namespace DWMPHorde
{

    /// <summary>
    /// Co-op loot share: the disarm double must only fire for the exact item being
    /// disarmed. A global "arm in progress" bool wrongly doubles any pickup that
    /// arrives while a disarm is in flight, so the decision is type-scoped.
    /// </summary>
    public static class LootPolicy
    {
        /// <summary>
        /// True only when an item of <paramref name="incomingType"/> is being added
        /// to the player and it matches the type currently armed for disarm-doubling.
        /// </summary>
        public static bool ShouldDoubleDisarm(string armedType, string incomingType)
            => !string.IsNullOrEmpty(armedType)
               && string.Equals(armedType, incomingType, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// Chapter load tears the scene; co-op must rebind rather than silent solo.
    /// Credits may still end the session (documented residual).
    /// </summary>
    public static class ChapterSessionPolicy
    {
        public static bool ShouldAutoResumeNetworkAfterChapter => true;
    }

    /// <summary>
    /// Path B world identity = host world-share files, not per-chunk dual gen.
    /// Fail-loud when share cannot complete; do not claim layout is fixed.
    /// </summary>
    public static class WorldSharePolicy
    {
        public const string ShareFailurePrefix = "WORLD SHARE FAILED:";
        public const string WrongSavePrefix = "WRONG SAVE:";

        public static bool IsShareFailureTerminal => true;

        public static string FormatShareFailure(string reason)
            => ShareFailurePrefix + " " + (reason ?? "unknown")
               + " — do not continue (different forests). Host: save once, then Multiplayer > Send the world again; or rejoin.";

        public static bool IsShareFailureMessage(string progressText)
            => !string.IsNullOrEmpty(progressText)
               && progressText.StartsWith(ShareFailurePrefix, System.StringComparison.Ordinal);

        public static string FormatWrongSave(string reason)
            => WrongSavePrefix + " " + (reason ?? "campaign mismatch");

        public static bool IsWrongSaveMessage(string progressText)
            => !string.IsNullOrEmpty(progressText)
               && progressText.IndexOf(WrongSavePrefix, System.StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>
    /// Host crash → elect new host among survivors (lowest player id).
        /// Pure policy with no Unity dependencies. The result is deterministic
        /// so every survivor elects the same ID.
    /// </summary>
    public static class HostMigrationPolicy
    {
        /// <summary>
        /// Lowest positive survivor id wins. Empty / all invalid → -1.
        /// </summary>
        public static int ElectNewHost(System.Collections.Generic.IEnumerable<int> survivorPlayerIds)
        {
            if (survivorPlayerIds == null) return -1;
            int best = int.MaxValue;
            foreach (int id in survivorPlayerIds)
            {
                if (id <= 0) continue;
                if (id < best) best = id;
            }
            return best == int.MaxValue ? -1 : best;
        }

        public static bool IsLocalElected(int localPlayerId, int electedId)
            => localPlayerId > 0 && electedId > 0 && localPlayerId == electedId;

        /// <summary>
        /// Join offline-load or title: do not steal the host grant because the
        /// session is not in active co-op play.
        /// </summary>
        public static bool ShouldAttemptMigration(
            bool featureEnabled,
            bool isClient,
            bool mainMenu,
            bool hasPlayableWorld,
            bool migrationAlreadyRunning)
        {
            if (!featureEnabled) return false;
            if (!isClient) return false;
            if (migrationAlreadyRunning) return false;
            if (mainMenu) return false;
            if (!hasPlayableWorld) return false;
            return true;
        }
    }

    /// <summary>
    /// Split-map presence: host simulation must keep remote bubbles even when
    /// vanilla location transport force-leaves the grid the host just left.
    /// </summary>
    public static class CoopWorldPresencePolicy
    {
        /// <summary>
        /// Keep a WorldGrid node that a remote occupies. Vanilla
        /// <c>Grid.leave()</c> uses force=true; that must not wipe client forest
        /// while the host is in a bunker / doctor house / village.
        /// </summary>
        public static bool ShouldKeepNodeForRemote(bool hostWithRemotes, bool remoteNear)
            => hostWithRemotes && remoteNear;

        /// <summary>
        /// Local return-to-world must not yank proxies still inside a pad
        /// (host exits bunker while client B remains).
        /// </summary>
        public static bool ShouldSnapRemoteProxyOnLocalWorldReturn(bool remoteStillInOutsideLocation)
            => !remoteStillInOutsideLocation;

        public static bool LocationNamesMatch(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            if (string.Equals(a, b, System.StringComparison.OrdinalIgnoreCase))
                return true;
            return string.Equals(StripDoneSuffix(a), StripDoneSuffix(b),
                System.StringComparison.OrdinalIgnoreCase);
        }

        public static string StripDoneSuffix(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length <= 5)
                return name ?? "";
            if (name.EndsWith("_done", System.StringComparison.OrdinalIgnoreCase))
                return name.Substring(0, name.Length - 5);
            return name;
        }

        /// <summary>
        /// True when <c>WhereAmI.bigLocation</c> returned null (player walked past a cramped
        /// underground pad's BoxCollider, e.g. the west rubble of <c>outside_bunker_underground_02</c>)
        /// and should fall back to the active underground outside-location pad so daytime ambient,
        /// overworld stingers, and walkie underground rules stay accurate while a co-op teammate
        /// keeps the shared clock ticking on the overworld.
        /// </summary>
        public static bool ShouldFallbackToUndergroundPad(
            bool hasResolvedBigLocation,
            bool isLocalPlayerWhereAmI,
            bool isDreaming,
            bool playerInOutsideLocation,
            bool outsideLoading,
            bool outsideReturningToWorld,
            bool hasActiveUndergroundPad,
            bool withinPadSlot)
            => !hasResolvedBigLocation
               && isLocalPlayerWhereAmI
               && !isDreaming
               && playerInOutsideLocation
               && !outsideLoading
               && !outsideReturningToWorld
               && hasActiveUndergroundPad
               && withinPadSlot;
    }

    /// <summary>
    /// Every copy of a co-op world keeps every player's character, so any player can host that
    /// world later and hand the others (the old host too) their characters back. The host sends
    /// them; this decides whether a client writes one into its copy.
    /// </summary>
    public static class PartyCharacterPolicy
    {
        /// <summary>
        /// A save round's character is written only by a machine that took part in that save (its
        /// own coordinated save ran this recently): a copy that skipped the save (in a dream) would
        /// pair an older world with a newer bag, and a host of that copy would hand out items still
        /// lying in its world.
        /// </summary>
        public const float SaveRoundWindowSec = 120f;

        /// <param name="kind">0 save round, 1 join roster, 2 own (see PartyCharacterKind).</param>
        /// <param name="secondsSinceLocalWorldSave">Since this machine's last coordinated world save; negative = never.</param>
        public static bool ShouldStore(int kind, bool campaignMatches, bool isOwnCharacter, bool hasProgress,
            System.DateTime incomingAt, System.DateTime existingAt, bool hasExisting, float secondsSinceLocalWorldSave)
        {
            if (kind == 2 || !campaignMatches || isOwnCharacter || !hasProgress)
                return false;
            if (kind == 0 && (secondsSinceLocalWorldSave < 0f || secondsSinceLocalWorldSave > SaveRoundWindowSec))
                return false;
            // Timestamps of one player's snapshots all come from that player's clock.
            return !hasExisting || incomingAt >= existingAt;
        }

        /// <summary>
        /// A joiner's own character as the host's copy stores it, held through the download: it
        /// becomes the joiner's own file when that has none or an older one.
        /// </summary>
        public static bool ShouldAdoptHeldOwn(bool campaignMatches, bool hasProgress,
            System.DateTime heldAt, System.DateTime localAt, bool hasLocal)
            => campaignMatches && hasProgress && (!hasLocal || heldAt > localAt);
    }

    /// <summary>
    /// Guards against persisting the host's character (loaded from sav.dat) as a client's own
    /// backup before the client's real character is restored or created.
    /// </summary>
    public static class ClientBackupSavePolicy
    {
        /// <summary>
        /// True only when the live Player on a client already belongs to this client (not the
        /// host's body from a freshly loaded world share, not a throwaway locally generated
        /// chapter map, not still waiting on restore, and not inside the prologue).
        /// </summary>
        public static bool CanPersistClientCharacter(
            bool isClient,
            bool placementPending,
            bool loadedBodyOwnedByClient,
            bool chapterGeneratedLocally,
            bool inPrologue)
            => isClient
               && !placementPending
               && loadedBodyOwnedByClient
               && !chapterGeneratedLocally
               && !inPrologue;
    }

    /// <summary>
    /// Tiered retention rules for archived character backups so repeated routine saves in a new
    /// session or chapter can never evict pre-session, previous-day, or previous-chapter snapshots.
    /// </summary>
    public static class ClientBackupHistoryPolicy
    {
        public const int MaxDayAnchors = 7;
        public const int MaxRollingSnapshots = 8;
        public const double RollingSpacingMinutes = 5.0;
        public const int MajorItemCountDelta = 5;

        /// <summary>
        /// True when the existing backup being overwritten should also be preserved as a
        /// timestamped rolling snapshot (in addition to chapter and day anchors).
        /// </summary>
        public static bool ShouldWriteRollingSnapshot(
            bool firstOverwriteInSession,
            bool chapterChanged,
            bool levelChanged,
            bool skillsChanged,
            int itemCountDelta,
            double minutesSinceLastRolling)
        {
            if (firstOverwriteInSession || chapterChanged || levelChanged || skillsChanged)
                return true;
            if (System.Math.Abs(itemCountDelta) >= MajorItemCountDelta)
                return true;
            return minutesSinceLastRolling >= RollingSpacingMinutes;
        }

        /// <summary>
        /// Given filenames sorted newest-first, returns the excess filenames past
        /// <paramref name="maxKeep"/> that should be pruned.
        /// </summary>
        public static System.Collections.Generic.List<string> SelectFilesToPrune(
            System.Collections.Generic.IReadOnlyList<string> newestFirst,
            int maxKeep)
        {
            var prune = new System.Collections.Generic.List<string>();
            if (newestFirst == null || maxKeep < 0 || newestFirst.Count <= maxKeep)
                return prune;
            for (int i = maxKeep; i < newestFirst.Count; i++)
                prune.Add(newestFirst[i]);
            return prune;
        }
    }
}
