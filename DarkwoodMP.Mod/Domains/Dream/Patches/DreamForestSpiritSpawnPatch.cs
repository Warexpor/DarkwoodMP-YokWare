using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Dream bunker forest spirit: vanilla always spawns around + attacks
    /// <see cref="Player.Instance"/>. When a peer's step set the scene off, spawn around and
    /// chase that peer instead. Aggro sticks to the spawn owner
    /// so a later peer entering the volume cannot steal the chase.
    /// </summary>
    [HarmonyPatch(typeof(Player), "special_spawnDreamForestSpirit")]
    public static class DreamForestSpiritSpawnPatch
    {
        private static bool Prefix(Player __instance)
        {
            if (ModRuntime.Network == null || !ModRuntime.Network.IsConnected)
                return true;
            // The host spawns the spirit and streams it; a client's own spawn (a replayed game
            // event's runFunction) was an unsynced second spirit chasing only that client.
            if (ModRuntime.Network.Role != NetworkRole.Host)
                return false;
            if (!PlayerPositionManager.HasRemotePlayer)
                return true;

            var net = ModRuntime.Network;
            // The player whose step into the forest set the scene off (the area trigger's actor):
            // vanilla's "the player". Else a recent peer trigger on the pad (its slot: the forest
            // lies some 8000 from the pad's origin, out of the 2000 radius once used here).
            Transform prefer = GeFireActorContext.Depth > 0 ? GeFireActorContext.ActorBody() : null;
            if (prefer == null)
            {
                Transform pad = DreamSyncManager.GetDreamLocationTransform();
                prefer = pad != null ? ThreatTriggerContext.TryGetRecentProxyOnPad(pad, 8f) : null;
            }
            if (prefer != null && prefer.GetComponentInParent<RemotePlayerProxy>() == null)
                prefer = null; // the host's own body: the host branch below
            int ownerId;
            Vector3 anchor;
            string who;
            if (prefer != null && net != null)
            {
                RemotePlayerProxy proxy = prefer.GetComponentInParent<RemotePlayerProxy>();
                ownerId = proxy != null ? proxy.PlayerId : net.LocalPlayerId;
                anchor = prefer.position;
                who = "proxy trigger p" + ownerId;
            }
            else
            {
                ownerId = net != null ? net.LocalPlayerId : 1;
                anchor = Player.Instance != null
                    ? Player.Instance._transform.position
                    : __instance._transform.position;
                who = "host";
            }

            DreamForestSpiritAggro.BindOwner(ownerId);

            Vector3 position = Core.randomPosAround(anchor, 1000f, 1500f, canBeInside: true, mustBeInsideGraph: false);
            Location location = __instance.whereAmI?.bigLocation;
            if (prefer != null && net.RemotePlayers.TryGetValue(ownerId, out RemotePlayerState state) && state.InOpenWorld)
            {
                location = Location.getAtPos(anchor);
                location = location?.bigLocation ?? location;
            }
            GameObject go = Core.AddPrefab(
                "characters/forestSpirit_bunkerDream",
                position,
                Quaternion.Euler(90f, Random.Range(0, 360), 0f),
                location != null ? location.gameObject : null,
                worldSpace: true);
            if (go == null) return false;

            Character component = go.GetComponent<Character>();
            if (component == null) return false;

            component.isActive = true;
            Transform sticky = DreamForestSpiritAggro.TryGetStickyTarget() ?? prefer;
            if (sticky != null)
                PlayerTargetArbiter.Commit(component, sticky, "dreamSpiritSpawn");
            else
                component.attackPlayer();
            if (InstalledGame.IsNightmare && Singleton<Dreams>.Instance?.dreaming != true
                && Core.randomGeneration && Singleton<Controller>.Instance != null
                && Singleton<Controller>.Instance.day % 6 == 0)
            {
                component.speedModifier = 0.6f;
                WaitAndDie wad = go.AddComponent<WaitAndDie>();
                wad.longevity = 45f;
                wad.fadeTime = 2f;
                Vector3 fleeFrom = anchor;
                Singleton<Controller>.Instance.waitFramesAndRun(() =>
                {
                    if (component == null || !component.alive)
                        return;
                    SpiritFov(component) = 0f;
                    component.aggressiveness = Aggressiveness.flee;
                    component.cowardiness = Cowardiness.always;
                    component.runAway(fleeFrom);
                    Singleton<Controller>.Instance?.waitFramesAndRun(() =>
                    {
                        if (component == null || !component.alive)
                            return;
                        component.speedModifier = 2f;
                        component.runAway(fleeFrom);
                    }, 600);
                }, 1800);
            }
            ModRuntime.LegacyInfo(
                $"[DreamSpirit] spawned forestSpirit_bunkerDream near {who} stickyOwner={ownerId} at {position}");
            return false;
        }

        private static readonly AccessTools.FieldRef<Character, float> SpiritFov =
            AccessTools.FieldRefAccess<Character, float>("FOV");
    }
}
