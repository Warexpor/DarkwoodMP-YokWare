using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Host-authoritative GameEvents one-shots:
    /// - Host fires → Broadcast GameEventsFired (pos + name) → clients fire local copy.
    /// - Clients do not run one-shot fires locally (only the apply path does).
    /// </summary>
    [HarmonyPatch(typeof(GameEvents), "fire")]
    public static class GameEventsFiredPatch
    {
        /// <summary>
        /// Client: block one-shot world fires when multiplayer is live so only host
        /// runs them and syncs.
        /// </summary>
        private static bool Prefix(GameEvents __instance, out bool __state)
        {
            __state = __instance != null && __instance.fired;

            if (__instance == null) return true;
            if (ModRuntime.Network == null || !ModRuntime.Network.IsConnected)
                return true;
            // A leaver's own part of its dream outcome: this machine's alone.
            if (DWMPHorde.Sync.DreamExit.PersonalOnlyFire)
                return true;
            // NetworkApplyGuard.IsActive is the durable signal — explicit flag alone can
            // be cleared by nested finally blocks while a guard is still on the stack.
            if (LanNetworkManager.IsApplyingRemoteState || NetworkApplyGuard.IsActive)
                return true;

            // A personal pad (a solo dream's copy) runs its own events, as in single player.
            if (PersonalPads.Contains(__instance.transform))
                return true;

            // A build this machine just finished (or a queued build landing now): its
            // swap/flag/sound outcomes are this machine's own view of a shared repair
            // and run here, as they do on the host; the host apply fans them out.
            if (DWMPHorde.Sync.ConstructScope.Active)
                return true;

            // multipleFire can re-run (ambient loops); still prefer host for one-shots.
            if (ModRuntime.Network.Role == NetworkRole.Client && !__instance.multipleFire)
                return IsOwnPersonalLesson(__instance);

            return true;
        }

        /// <summary>
        /// Client: a lesson (recipes and its message) set off by this player's own body runs here.
        /// It is this player's alone and touches nothing shared. Left to the host, it depended on
        /// the host's copy: a joiner that woke inside the hideout's lesson volume after the
        /// reconnect had its own fire blocked, the host's copy was gone or latched, and the joiner
        /// never got the hideout's recipes. The host's replay for this player is then skipped
        /// (PerPlayerTransportOneShots.LocalServed).
        /// </summary>
        private static bool IsOwnPersonalLesson(GameEvents ges)
        {
            if (GameEventPersonalActorPatch.SuppressPersonalForLocalPlayer)
                return false;
            int local = ModRuntime.Network.LocalPlayerId;
            return GeFireActorContext.PeekOr(local) == local && PerPlayerTransportOneShots.IsPersonalLesson(ges);
        }

        /// <summary>
        /// Host-spawned spirit FX: a client rarely has a durable GameEvents at those coords, so
        /// they are never fanned out (broadcasting queued FindObjectsOfType forever, dream-end
        /// stutter) and peers do not replay them.
        /// </summary>
        internal static bool IsHostOnlyFx(string eventName)
        {
            return !string.IsNullOrEmpty(eventName)
                && (eventName.IndexOf("def_glow", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || eventName.IndexOf("def_shadow", System.StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>The night spawn (not a creature from the save) the event belongs to, or null.</summary>
        private static Character SpawnedCreatureOf(GameEvents ges)
        {
            Character c = ges.GetComponentInParent<Character>();
            if (c == null)
                return null;
            CharacterSpawner spawner = Singleton<CharacterSpawner>.Instance;
            return c.temporarySpawned || (spawner != null && spawner.spawnedCharacters != null
                && spawner.spawnedCharacters.Contains(c.gameObject)) ? c : null;
        }

        private static void Postfix(GameEvents __instance, bool __state)
        {
            if (__instance == null) return;
            if (ModRuntime.Network == null || !ModRuntime.Network.IsConnected)
                return;

            if (!NetGuard.Host(out var net))
                return;
            if (DWMPHorde.Sync.DreamExit.PersonalOnlyFire)
                return;

            // Skip echo while applying a received GameEventsFired. Exception: host
            // DialogOutcome world-only apply runs under ProcessInboundMessage's guard
            // but must still fan out door / story GEs to peers.
            if (LanNetworkManager.IsApplyingRemoteState && !HostApplyGuard.Active)
                return;

            // One-shot: skip if already fired before this call.
            if (__state && !__instance.multipleFire)
                return;

            // multipleFire ambient loops already run on clients (Prefix allows them).
            // Rebroadcasting each tick → FindNearest* on client + Dev log spam = periodic hitches.
            // A player's use or examine is the exception: clients never run those locally. So is
            // a dialogue board's world event (the bunker key's goThroughDoor).
            if (__instance.multipleFire && !PlayerUseScope.Active && !DialogueWorldEventScope.Active)
                return;
            // A night scene's copy: clients replay the scene where they are (ScenarioEventFired).
            if (NightEventAnchor.PlayingScene)
                return;
            // A personal pad (the host's prologue, a solo dream) exists on its machine only.
            if (PersonalPads.Contains(__instance.transform))
                return;

            Vector3 p = __instance.transform.position;
            Vector3 key = new Vector3(
                Mathf.Round(p.x * 10f) / 10f,
                Mathf.Round(p.y * 10f) / 10f,
                Mathf.Round(p.z * 10f) / 10f);

            string eventName = __instance.name ?? "";

            if (IsHostOnlyFx(eventName))
                return;

            // Dream scene can keep ticking one frame after session End — don't fan out. Its
            // events are the ones on the dream pad: a name with "dream_" in it is not one (the
            // church entrance and priest after the church dream, the hideout and oneChance
            // aftermaths, the cellar's dream start were all dropped for every peer).
            bool onDreamPad = DWMPHorde.Sync.DreamSyncManager.IsOnDreamPad(__instance.transform);
            if (onDreamPad
                && !DWMPHorde.Sync.DreamSyncManager.IsDreamActive
                && (Dreams.Instance == null || !Dreams.Instance.dreaming))
                return;

            var firedMsg = new GameEventsFiredMessage
            {
                PosX = key.x,
                PosY = key.y,
                PosZ = key.z,
                EventName = eventName,
                ActorPlayerId = GeFireActorContext.PeekOr(net.LocalPlayerId)
            };
            System.Collections.Generic.List<int> scenePeers = NightEventAnchor.ScenePeersOf(__instance.transform);
            if (scenePeers != null)
            {
                firedMsg.ScenePiece = true;
                foreach (int id in scenePeers)
                    net.SendToPlayer(id, NetMessageType.GameEventsFired, w => firedMsg.Serialize(w), LiteNetLib.DeliveryMethod.ReliableOrdered);
            }
            else if (SpawnedCreatureOf(__instance) is Character owner)
            {
                // A spawned creature's own events (the banshee's scream and run-away): only the
                // peers it is streamed to have a copy of it. The others searched a minute for it
                // ("no GameEvents near ... name='Banshee' after 60s, dropped").
                float rangeSq = GameplayConstants.EntityInterestLeaveRange * GameplayConstants.EntityInterestLeaveRange;
                Vector3 at = owner.transform.position;
                foreach (RemotePlayerProxy proxy in net.GetAllProxies())
                {
                    if (proxy == null || proxy.PlayerId <= 0)
                        continue;
                    Vector3 d = proxy.transform.position - at;
                    if (d.x * d.x + d.z * d.z <= rangeSq)
                        net.SendToPlayer(proxy.PlayerId, NetMessageType.GameEventsFired, w => firedMsg.Serialize(w), LiteNetLib.DeliveryMethod.ReliableOrdered);
                }
            }
            else
                net.SendGameEventsFired(firedMsg);
            // destroyOnFire schedules Destroy(gameObject) after event delays — gone
            // from late-join FindObjectsOfType scan; keep identity for GameEventsBulk.
            if (__instance.destroyOnFire && net.GameEventHandlers != null)
                net.GameEventHandlers.RecordDestroyedOnFireGameEvent(firedMsg, onDreamPad);
            ModRuntime.LegacyInfo("[GameEventsSync] fired at " + key + " name=" + eventName
                + (__instance.destroyOnFire ? " (destroyOnFire)" : ""));

            // Dialogue door opens run inside delayed GameEvent coroutines — poll & fan-out.
            DialogueDoorAftermath.OnHostGameEventsFired(eventName);

            // isColliderTrigger / setActive prop parity after host GE (lamp vs bell).
            if (DWMPHorde.Sync.DreamSyncManager.IsDreamActive)
                DWMPHorde.Sync.WorldPhysicsSyncService.HostBroadcastDreamPropColliders();
        }
    }
}

namespace DWMPHorde.Patches
{
    /// <summary>
    /// A world saved while an event's later steps were still waiting keeps those steps as a
    /// "saved delayed event" that fires on load (vanilla GameEvents init). A client loading the
    /// host's world had that fire blocked like any client one-shot, and the host had broadcast the
    /// original fire long before: the waiting steps (a door, a light, a scene step) never happened
    /// for the joiner. They run here as a replay of the host's world (no actor: personal steps,
    /// spawns and counters are left out by the replay rules).
    /// </summary>
    [HarmonyPatch(typeof(GameEvents), "fire")]
    public static class SavedDelayedEventClientPatch
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(GameEvents __instance, out NetworkApplyGuard __state)
        {
            __state = null;
            var net = ModRuntime.Network;
            if (__instance == null || !__instance.isSavedDelayedEvent || net == null || !net.IsConnected
                || net.Role != NetworkRole.Client || NetworkApplyGuard.IsActive)
                return;
            __state = new NetworkApplyGuard();
        }

        private static void Finalizer(NetworkApplyGuard __state) => __state?.Dispose();
    }
}
