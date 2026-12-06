using DWMPHorde.Spectator;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Redirects WorldGrid.refreshPosition to use the spectated target's position
    /// instead of the player's position when spectator mode is active.
    /// This keeps world objects (cullables, locations) loaded around the camera
    /// rather than around the immobilized local player. A living spectator's body stays
    /// where it stands and can be hurt there, so the nodes around it stay awake too: put
    /// to sleep, the creatures by it stopped (the host's) or never showed their blows (a
    /// client's copies), and the body could not be hit at all.
    /// </summary>
    [HarmonyPatch(typeof(WorldGrid), "refreshPosition", new[] { typeof(Vector3), typeof(bool), typeof(bool) })]
    public static class SpectatorCullingPatch
    {
        private static void Prefix(ref Vector3 pos)
        {
            var spec = SpectatorModeController.Instance;
            if (spec == null || !spec.IsSpectating)
                return;

            Vector3? targetPos = spec.FollowTargetPosition;
            if (targetPos.HasValue)
                pos = targetPos.Value;
        }

        private static void Postfix(WorldGrid __instance)
        {
            var spec = SpectatorModeController.Instance;
            if (spec == null || !spec.IsSpectating || __instance == null)
                return;

            // Cross-grid spectate (e.g. local in overworld watching peer in outside location, or vice versa):
            // vanilla refreshPosition only walks currentGrid, so also keep the target's grid active.
            Vector3? targetPos = spec.FollowTargetPosition;
            string targetGridName = spec.FollowTargetGridName;
            if (targetPos.HasValue && !string.IsNullOrEmpty(targetGridName)
                && (__instance.currentGrid == null
                    || !string.Equals(__instance.currentGrid.name, targetGridName, System.StringComparison.OrdinalIgnoreCase)))
            {
                WorldGrid.Grid targetGrid = __instance.getGrid(targetGridName);
                if (targetGrid != null)
                    SpectatorModeController.RefreshSpecificGrid(targetGrid, targetPos.Value, force: false);
            }

            Vector3? body = spec.WatcherBodyPosition;
            if (!body.HasValue)
                return;
            float range = GameplayConstants.EntityActivationRange;
            if (__instance.grids != null)
            {
                for (int g = 0; g < __instance.grids.Count; g++)
                    EnterNear(__instance.grids[g], body.Value, range);
            }
            else
                EnterNear(__instance.currentGrid, body.Value, range);
        }

        private static void EnterNear(WorldGrid.Grid grid, Vector3 pos, float range)
        {
            if (grid == null || grid.nodes == null)
                return;
            var nodes = grid.nodes;
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (node == null)
                    continue;
                Vector2 np = node.position;
                if (Mathf.Abs(pos.x - np.x) <= range && Mathf.Abs(pos.z - np.y) <= range)
                    node.enter(false);
            }
        }

        /// <summary>A node by a living spectator's body is not put to sleep (see the class summary).</summary>
        internal static bool KeepsNode(WorldGrid.Node node)
        {
            var spec = SpectatorModeController.Instance;
            Vector3? body = spec != null ? spec.WatcherBodyPosition : (Vector3?)null;
            if (!body.HasValue || node == null)
                return false;
            float range = GameplayConstants.EntityActivationRange;
            return Mathf.Abs(body.Value.x - node.position.x) <= range && Mathf.Abs(body.Value.z - node.position.y) <= range;
        }
    }
}
