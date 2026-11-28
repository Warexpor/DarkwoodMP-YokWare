using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Patches;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Sync
{
    internal static class NightmareMapMarkers
    {
        internal const string Nav = "Nav Marker";
        internal const string Border = "Border Marker";
        private const string Prefab = "Items/Meat_marker";
        private const float MatchRange = 8f;
        private const float NativeBorderSpacing = 600f;

        internal static bool CreatingMarker { get; private set; } // process-scoped: unwound by Spawn

        internal static bool IsMarker(string name) => name == Nav || name == Border;

        internal static bool IsMarker(MapElement element)
            => InstalledGame.IsNightmare && element != null && IsMarker(element.nameOverride)
                && element.gameObject.name.StartsWith("Meat_marker", StringComparison.OrdinalIgnoreCase);

        internal static GameObject Spawn(string path, Vector3 position, Quaternion rotation, GameObject parent,
            bool worldSpace, string markerName)
        {
            if (!AddOnApi.InSession)
                return Core.AddPrefab(path, position, rotation, parent, worldSpace);
            bool previous = CreatingMarker;
            CreatingMarker = true;
            try
            {
                GameObject obj = Core.AddPrefab(path, position, rotation, parent, worldSpace);
                if (obj == null)
                    return obj;
                if (obj.TryGetComponent(out MapElement marker))
                {
                    marker.nameOverride = markerName;
                    marker.isOnMap = true;
                }
                return obj;
            }
            finally
            {
                CreatingMarker = previous;
            }
        }

        internal static bool TryCommit(LanNetworkManager net, MapPieceWire piece)
        {
            int sender = net.CurrentReceivePlayerId;
            var actor = net.GetProxy(sender);
            if (!InstalledGame.IsNightmare || Core.currentProfile == null || !IsMarker(piece.Name)
                || !string.IsNullOrEmpty(piece.Anchor)
                || !net.IsPeerReadyForGameplay(sender) || actor == null || actor.CachedCharBase?.alive != true
                || actor.RemoteInPrologue || actor.RemoteInEpilogue || net.RemoteOutsideLocation.ContainsKey(sender)
                || !CombatAuthorityPolicy.IsFinitePosition(piece.X, 0f, piece.Z))
                return false;
            var at = new Vector3(piece.X, actor.transform.position.y, piece.Z);
            if (!CombatAuthorityPolicy.IsWithinRange(actor.transform.position.x, actor.transform.position.y,
                    actor.transform.position.z, at.x, at.y, at.z, GameplayConstants.MaxPlayerAttackRange))
                return false;
            if (piece.Name == Nav)
            {
                Dictionary<string, int> bag = PeerItemPresence.CopyOf(sender);
                if (bag == null || !bag.TryGetValue("electronics", out int count) || count < 1)
                    return false;
            }
            else if (!Core.isDay() || Core.currentProfile.difficulty < GameProfile.Difficulty.hard
                || WorldChunk.getChunkAtPos(at)?.isBorderChunk != true)
                return false;

            if (!Apply(piece, at, persist: true))
                return false;
            net.SendToAll(NetMessageType.MapElementDiscovered,
                w => new MapElementDiscoveredMessage { Piece = piece }.Serialize(w), DeliveryMethod.ReliableOrdered);
            return true;
        }

        internal static bool Apply(MapPieceWire piece, Vector3 position, bool persist)
        {
            if (!InstalledGame.IsNightmare || Map.Instance == null || Core.loadingGame)
                return false;
            if (!CombatAuthorityPolicy.IsFinitePosition(position.x, position.y, position.z))
                return true;

            List<MapElement> all = MultiplayerMapManager.CollectMapElements();
            float radius = persist && piece.Name == Border ? NativeBorderSpacing : MatchRange;
            for (int i = 0; i < all.Count; i++)
            {
                MapElement marker = all[i];
                if (IsMarker(marker) && marker.nameOverride == piece.Name
                    && Core.trueDistance(marker.transform.position, position) <= radius)
                    return true;
            }

            using (new NetworkApplyGuard())
            {
                GameObject obj = Spawn(Prefab, position, Quaternion.Euler(90f, -100f, 0f), null, true, piece.Name);
                if (obj == null || !obj.TryGetComponent(out MapElement element))
                    return false;
                obj.transform.localScale = Vector3.zero;
                if (obj.TryGetComponent(out Lure lure))
                {
                    lure.health = 10;
                    lure.enabled = false;
                }
                if (obj.TryGetComponent(out Selectable selectable))
                {
                    selectable.enabled = false;
                    UnityEngine.Object.Destroy(selectable);
                }
                element.selectable = false;
                if (piece.Name == Nav)
                    element.spriteOverride = "med_bunker_enter_01";
                element.initialize();
                MultiplayerMapManager.NoteKnown(element);
                if (persist)
                {
                    Core.addToSaveable(obj, isDynamic: true, assignID: true);
                    Singleton<WorldGrid>.Instance?.registerToNode(obj);
                }
            }
            return true;
        }
    }

    [HarmonyPatch]
    internal static class NightmareMapMarkerSpawnPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(InvItemClass), nameof(InvItemClass.use), new[] { typeof(bool) });
            yield return AccessTools.Method(typeof(WhereAmI), nameof(WhereAmI.checkWhereAmI));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = new List<CodeInstruction>(instructions);
            var native = AccessTools.Method(typeof(Core), nameof(Core.AddPrefab),
                new[] { typeof(string), typeof(Vector3), typeof(Quaternion), typeof(GameObject), typeof(bool) });
            int path = code.FindIndex(instruction => Equals(instruction.operand, "Items/Meat_marker"));
            int call = path >= 0 ? code.FindIndex(path + 1, instruction => instruction.Calls(native)) : -1;
            if (call < 0 || code.FindLastIndex(instruction => Equals(instruction.operand, "Items/Meat_marker")) != path)
                throw new InvalidOperationException("Nightmare map-marker spawn changed in " + original.Name);
            var spawn = code[call];
            string marker = original.DeclaringType == typeof(InvItemClass) ? NightmareMapMarkers.Nav : NightmareMapMarkers.Border;
            code.Insert(call, new CodeInstruction(OpCodes.Ldstr, marker).MoveLabelsFrom(spawn));
            spawn.opcode = OpCodes.Call;
            spawn.operand = AccessTools.Method(typeof(NightmareMapMarkers), nameof(NightmareMapMarkers.Spawn));
            return code;
        }
    }
}
