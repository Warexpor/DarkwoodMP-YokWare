using DWMPHorde.Networking;
using UnityEngine;

namespace DWMPHorde.Sync
{
    /// <summary>
    /// Records the original prefab path on dynamically spawned objects (host entity
    /// broadcast + dream NPC scaling read it). Applied from <see cref="DWMPHorde.Patches.CoreAddPrefabStringPatch"/>.
    /// </summary>
    public static class AddPrefabRecordPathPatch
    {
        internal static string NightmareCreaturePath(string name)
        {
            if (!InstalledGame.IsNightmare)
                return null;
            if (string.Equals(name, "Tank", System.StringComparison.OrdinalIgnoreCase))
                return "Characters/NotUsed/Tank";
            if (string.Equals(name, "doppelganger", System.StringComparison.OrdinalIgnoreCase))
                return "Characters/NotUsed/doppelganger";
            return null;
        }

        internal static void OnAddPrefabObject(GameObject result, Object prefab)
        {
            if (result == null || prefab == null || result.GetComponent<Character>() == null)
                return;
            string path = NightmareCreaturePath(prefab.name);
            if (path != null && prefab == Resources.Load("Prefabs/" + path))
                OnAddPrefab(result, path);
        }

        internal static void OnAddPrefab(GameObject __result, string prefab)
        {
            if (__result == null || string.IsNullOrEmpty(prefab))
                return;
            // Single-player never reads the path. Chapter resume re-hosts after the new
            // scene spawned its characters, so keep recording while that is pending.
            var net = ModRuntime.Network;
            if ((net == null || net.Role == NetworkRole.Offline) && !ChapterSessionResume.IsPending)
                return;
            var comp = __result.GetComponent<PrefabPathComponent>();
            if (comp == null)
                comp = __result.AddComponent<PrefabPathComponent>();
            comp.Path = prefab;
        }
    }
}
