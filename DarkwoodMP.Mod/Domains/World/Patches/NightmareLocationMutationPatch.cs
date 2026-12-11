using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    [HarmonyPatch]
    internal static class NightmareLocationMutationPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Location), nameof(Location.initializeLocation));
            yield return AccessTools.Method(typeof(Location), nameof(Location.enter));
        }

        private static bool Prefix(Location __instance, MethodBase __originalMethod, object[] __args,
            out NightmareLocationMutations.Run __state)
        {
            __state = null;
            if (__instance == null || __instance.isPrologueLocation || PersonalPads.Contains(__instance.transform))
                return true;

            bool initializing = __originalMethod.Name == nameof(Location.initializeLocation);
            if (initializing && __instance.initializedLocation)
                return true;
            if (!initializing && __args.Length == 1 && __args[0] is false
                && (__instance.isSubLocation || __instance.entered))
                return true;
            if (initializing && (ClientWorldHelper.IsClient
                || (ChapterSessionResume.IsPending && !ChapterSessionResume.WasHost)))
            {
                // The native tail registers positions of existing figures. Their spawns and the
                // initialized marker come from the same host that edits the location.
                if (__instance.charactersList != null)
                    foreach (Character character in __instance.charactersList)
                        if (character != null)
                            character.spawnPoint = character.transform.position;
                return false;
            }
            if (NetGuard.ConnectedHost(out var net) && !Core.loadingGame && Core.worldGenFinished())
                __state = NightmareLocationMutations.Begin(net, __instance, mirrorActivation: initializing);
            return true;
        }

        private static void Postfix(Location __instance, MethodBase __originalMethod, NightmareLocationMutations.Run __state)
        {
            if (__state != null)
                __state.SchedulePublish(__originalMethod.Name == nameof(Location.initializeLocation)
                    && __instance.initializedLocation);
        }

        private static void Finalizer(NightmareLocationMutations.Run __state)
        {
            if (__state != null)
                NightmareLocationMutations.Current = __state.Previous;
        }

        private static bool ReplicaEntry(Location location, bool force)
            => (force || (!location.isSubLocation && !location.entered))
                && !location.isPrologueLocation && !PersonalPads.Contains(location.transform)
                && (ClientWorldHelper.IsClient || (ChapterSessionResume.IsPending && !ChapterSessionResume.WasHost));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions,
            ILGenerator generator, MethodBase original)
        {
            var code = new List<CodeInstruction>(instructions);
            if (original.Name == nameof(Location.enter))
            {
                var activate = AccessTools.Method(typeof(Location), "activateChildren", new[] { typeof(bool) });
                var hideoutId = AccessTools.Field(typeof(Location), nameof(Location.hideoutId));
                var difficulty = AccessTools.Field(typeof(Location), nameof(Location.difficulty));
                int activation = code.FindLastIndex(op => op.Calls(activate));
                int tail = activation > 0 ? code.FindLastIndex(activation - 1, op => op.LoadsField(hideoutId)) : -1;
                int finalDifficulty = tail > 0 ? code.FindIndex(tail + 1, op => op.StoresField(difficulty)) : -1;
                if (tail < 1 || code[tail - 1].opcode != OpCodes.Ldarg_0 || finalDifficulty < 0
                    || finalDifficulty >= activation || finalDifficulty - tail > 6)
                    throw new InvalidOperationException("Nightmare Location.enter activation tail did not match v1.1g.");
                Label activateOnly = generator.DefineLabel();
                code[tail - 1].labels.Add(activateOnly);
                code.InsertRange(0, new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NightmareLocationMutationPatch), nameof(ReplicaEntry))),
                    new CodeInstruction(OpCodes.Brtrue, activateOnly)
                });
            }
            var wait = AccessTools.Method(typeof(Controller), nameof(Controller.waitFramesAndRun), new[] { typeof(Action), typeof(int) });
            var scoped = AccessTools.Method(typeof(NightmareLocationMutations), nameof(NightmareLocationMutations.Schedule));
            foreach (var instruction in code)
            {
                if (instruction.Calls(wait))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = scoped;
                }
                yield return instruction;
            }
        }
    }

    internal static class NightmareLocationMutations
    {
        private const int NoItemHealth = int.MinValue;
        private static uint _nextId; // process-scoped: monotonic mutation ids
        private static float _nextPendingFlush; // reset-in: Reset
        private static readonly SortedDictionary<uint, (NightmareLocationMutationMessage State, GameObject Object)> History = new(); // reset-in: Reset
        private static readonly Dictionary<uint, (NightmareLocationMutationMessage State, GameObject Object)> LiveSpawns = new(); // reset-in: Reset
        private static readonly HashSet<uint> Applied = new(); // reset-in: Reset
        private static readonly List<NightmareLocationMutationMessage> Pending = new(); // reset-in: Reset
        private static readonly Dictionary<uint, GameObject> ThrownGas = new(); // reset-in: Reset
        internal static Run Current; // process-scoped: scoped to native call and restored in finally

        internal static void Reset()
        {
            History.Clear();
            LiveSpawns.Clear();
            Applied.Clear();
            Pending.Clear();
            ThrownGas.Clear();
            _nextPendingFlush = 0f;
        }

        internal sealed class Run
        {
            internal readonly Run Previous;
            private readonly LanNetworkManager _net;
            internal readonly Location Location;
            private readonly List<(GameObject Object, NightmareLocationMutationMessage Before)> _before = new();
            internal readonly Dictionary<GameObject, string> Spawns = new();
            internal GameObject RefreshItem;
            internal string RefreshPreviousName;
            private bool _publishedReady;
            private readonly bool _mirrorActivation;

            internal Run(LanNetworkManager net, Location location, bool mirrorActivation, bool captureObjects)
            {
                Previous = Current;
                _net = net;
                Location = location;
                _mirrorActivation = mirrorActivation;
                if (!captureObjects || location.objects == null)
                    return;
                foreach (GameObject item in location.objects)
                    if (item != null && item.GetComponent<Character>() == null)
                        _before.Add((item, Describe(location, item)));
            }

            internal bool CanPublish => Location != null && _net == ModRuntime.Network
                && _net.Role == NetworkRole.Host && !Core.loadingGame;

            internal void SchedulePublish(bool initialized)
            {
                Controller controller = Singleton<Controller>.Instance;
                if (controller != null)
                    controller.waitFramesAndRun(() => Publish(initialized), 1);
            }

            private void Publish(bool initialized)
            {
                if (!CanPublish)
                    return;
                foreach (var entry in Spawns)
                {
                    GameObject obj = entry.Key;
                    if (obj == null)
                        continue;
                    var state = Describe(Location, obj);
                    state.Kind = NightmareLocationMutationKind.Spawn;
                    state.PrefabPath = entry.Value;
                    CaptureItem(ref state, obj);
                    Record(_net, state, obj);
                    ShadowArmor armor = obj.GetComponent<ShadowArmor>();
                    if (armor != null)
                        ShadowArmorSyncHelpers.SendState(armor, destroyed: false, "location mutation");
                }
                Spawns.Clear();
                if (RefreshItem != null)
                {
                    var state = Describe(Location, RefreshItem);
                    state.Kind = NightmareLocationMutationKind.RefreshItem;
                    state.PreviousObjectName = RefreshPreviousName;
                    CaptureItem(ref state, RefreshItem);
                    Record(_net, state, RefreshItem);
                    RefreshItem = null;
                }
                for (int i = _before.Count - 1; i >= 0; i--)
                {
                    var entry = _before[i];
                    var state = entry.Before;
                    if (entry.Object == null)
                    {
                        state.Kind = NightmareLocationMutationKind.Remove;
                        Record(_net, state, null);
                        _before.RemoveAt(i);
                    }
                    else if (_mirrorActivation && entry.Object.activeSelf != state.Active)
                    {
                        state.Kind = NightmareLocationMutationKind.SetActive;
                        state.Active = entry.Object.activeSelf;
                        Record(_net, state, entry.Object);
                        _before[i] = (entry.Object, state);
                    }
                }
                _net.BarricadeHandlers.SendNightmareLocationFixtures(Location);
                if (initialized && !_publishedReady)
                {
                    var ready = Describe(Location, Location.gameObject);
                    ready.Kind = NightmareLocationMutationKind.Initialized;
                    Record(_net, ready, Location.gameObject);
                    _publishedReady = true;
                }
            }
        }

        internal static Run Begin(LanNetworkManager net, Location location, bool mirrorActivation = true, bool captureObjects = true)
        {
            var run = new Run(net, location, mirrorActivation, captureObjects);
            Current = run;
            return run;
        }

        internal static void Schedule(Controller controller, Action action, int frames)
        {
            Run run = Current;
            if (run == null)
            {
                controller.waitFramesAndRun(action, frames);
                return;
            }
            controller.waitFramesAndRun(() =>
            {
                if (!run.CanPublish || controller != Singleton<Controller>.Instance)
                    return;
                Run previous = Current;
                Current = run;
                try { action(); }
                finally { Current = previous; }
                run.SchedulePublish(false);
            }, frames);
        }

        internal static bool CapturePrefab(GameObject result, string path)
        {
            if (Current == null || result == null || !NightmareCampaignPolicy.IsCapturableLocationMutationPrefabPath(path)
                || result.GetComponent<Character>() != null || IsUiObject(result))
                return false;
            Current.Spawns[result] = path;
            return true;
        }

        private static bool IsUiObject(GameObject obj)
        {
            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer >= 0 && obj.layer == uiLayer)
                return true;
            UI ui = Singleton<UI>.Instance;
            if (ui != null && obj.transform.IsChildOf(ui.transform))
                return true;
            return obj.GetComponent<UIInvSlot>() != null
                || obj.GetComponent<UIInvItem>() != null
                || obj.GetComponent<CharacterMessage>() != null;
        }

        private static NightmareLocationMutationMessage Describe(Location location, GameObject item)
        {
            Vector3 root = location.transform.position;
            Transform t = item.transform;
            Vector3 p = t.position;
            Vector3 r = t.eulerAngles;
            Vector3 s = t.localScale;
            return new NightmareLocationMutationMessage
            {
                LocationName = location.gameObject.name, ObjectName = item.name,
                RootX = root.x, RootY = root.y, RootZ = root.z,
                SaveId = item.GetComponent<SaveableObject>()?.uniqueId ?? 0,
                X = p.x, Y = p.y, Z = p.z, Rx = r.x, Ry = r.y, Rz = r.z,
                Sx = s.x, Sy = s.y, Sz = s.z, Active = item.activeSelf
            };
        }

        private static void CaptureItem(ref NightmareLocationMutationMessage state, GameObject obj)
        {
            Item item = obj.GetComponent<Item>();
            state.ItemHealth = item != null ? item.health : NoItemHealth;
            state.ItemMaxHealth = item != null ? item.maxHealth : NoItemHealth;
            state.Fixture = BarricadeNetHandlers.CaptureFixture(obj);
            CaptureSpriteTint(ref state, obj);
        }

        private static void CaptureSpriteTint(ref NightmareLocationMutationMessage state, GameObject obj)
        {
            state.HasSpriteTint = false;
            if (obj == null)
                return;
            tk2dSprite[] sprites = obj.GetComponentsInChildren<tk2dSprite>(includeInactive: true);
            if (sprites == null || sprites.Length == 0)
                return;
            var rgba = new float[sprites.Length * 4];
            int filled = 0;
            for (int i = 0; i < sprites.Length; i++)
            {
                if (sprites[i] == null)
                    continue;
                Color c = sprites[i].color;
                rgba[filled++] = c.r;
                rgba[filled++] = c.g;
                rgba[filled++] = c.b;
                rgba[filled++] = c.a;
            }
            if (filled != rgba.Length)
                Array.Resize(ref rgba, filled);
            if (NightmareCampaignPolicy.TryExtractUniformSpriteTint(rgba,
                out float r, out float g, out float b, out float a))
            {
                state.HasSpriteTint = true;
                state.TintR = r;
                state.TintG = g;
                state.TintB = b;
                state.TintA = a;
            }
        }

        private static void Record(LanNetworkManager net, NightmareLocationMutationMessage state, GameObject obj)
        {
            state.Id = ++_nextId;
            if (state.ThrownGasId != 0 && state.Kind == NightmareLocationMutationKind.Spawn)
                state.ThrownGasId = state.Id;
            History.Add(state.Id, (state, obj));
            if (state.Kind == NightmareLocationMutationKind.Spawn)
                LiveSpawns.Add(state.Id, (state, obj));
            net.Broadcast(NetMessageType.NightmareLocationMutation, state.Serialize, LiteNetLib.DeliveryMethod.ReliableOrdered);
            SendContainer(net, state, obj, -1);
        }

        internal static bool RecordThrownGasoline(LanNetworkManager net, Location location, GameObject obj)
        {
            if (location == null || obj == null)
                return false;
            var state = Describe(location, obj);
            state.Kind = NightmareLocationMutationKind.Spawn;
            state.PrefabPath = "Items/Gasoline";
            state.ThrownGasId = uint.MaxValue;
            CaptureItem(ref state, obj);
            Record(net, state, obj);
            return true;
        }

        private static void SendContainer(LanNetworkManager net, NightmareLocationMutationMessage state, GameObject obj, int playerId)
        {
            if ((state.Kind != NightmareLocationMutationKind.Spawn && state.Kind != NightmareLocationMutationKind.RefreshItem)
                || obj == null)
                return;
            Inventory inv = obj.GetComponent<Inventory>();
            if (ContainerStateFanout.TryCapture(inv, obj.transform.position, out var items))
                net.SendBulkOrAll(NetMessageType.ContainerStateSync, items.Serialize, playerId);
        }

        internal static void SendTo(LanNetworkManager net, int playerId, Location only = null)
        {
            RecordMissingSpawns(net);
            foreach (var row in History.Values)
            {
                NightmareLocationMutationMessage state = row.State;
                if (only != null && (state.LocationName != only.gameObject.name
                    || (only.transform.position - new Vector3(state.RootX, state.RootY, state.RootZ)).sqrMagnitude > 4f))
                    continue;
                if (state.Kind == NightmareLocationMutationKind.RefreshItem && row.Object == null)
                    continue;
                if ((state.Kind == NightmareLocationMutationKind.Spawn || state.Kind == NightmareLocationMutationKind.RefreshItem)
                    && row.Object != null)
                {
                    // Refresh live pose and SaveId so pushed/dragged furniture is matched instead of double-spawned.
                    Transform t = row.Object.transform;
                    Vector3 p = t.position;
                    Vector3 r = t.eulerAngles;
                    state.X = p.x; state.Y = p.y; state.Z = p.z;
                    state.Rx = r.x; state.Ry = r.y; state.Rz = r.z;
                    state.Active = row.Object.activeSelf;
                    int liveSaveId = row.Object.GetComponent<SaveableObject>()?.uniqueId ?? 0;
                    if (liveSaveId > 0)
                        state.SaveId = liveSaveId;
                    CaptureItem(ref state, row.Object);
                }
                net.SendBulkOrAll(NetMessageType.NightmareLocationMutation, state.Serialize, playerId);
                SendContainer(net, state, row.Object, playerId);
            }
        }

        private static void RecordMissingSpawns(LanNetworkManager net)
        {
            List<uint> expired = null;
            foreach (var row in LiveSpawns)
            {
                if (row.Value.Object != null)
                    continue;
                var removal = row.Value.State;
                removal.Kind = NightmareLocationMutationKind.Remove;
                Record(net, removal, null);
                History.Remove(row.Key);
                (expired ??= new List<uint>()).Add(row.Key);
            }
            if (expired != null)
                foreach (uint id in expired)
                    LiveSpawns.Remove(id);
        }

        internal static void Receive(NightmareLocationMutationMessage msg)
        {
            if (msg.Id == 0 || string.IsNullOrEmpty(msg.LocationName) || !InstalledGame.IsNightmare
                || (byte)msg.Kind > (byte)NightmareLocationMutationKind.RefreshItem
                || (msg.Kind == NightmareLocationMutationKind.Spawn
                    && !NightmareCampaignPolicy.IsCapturableLocationMutationPrefabPath(msg.PrefabPath))
                || !CombatAuthorityPolicy.IsFinitePosition(msg.RootX, msg.RootY, msg.RootZ)
                || !CombatAuthorityPolicy.IsFinitePosition(msg.X, msg.Y, msg.Z))
                return;
            if (!TryApply(msg) && !Pending.Exists(row => row.Id == msg.Id))
                Pending.Add(msg);
        }

        internal static void FlushPending(LanNetworkManager net)
        {
            if (Time.unscaledTime < _nextPendingFlush)
                return;
            if (net.Role == NetworkRole.Host && LiveSpawns.Count != 0 && !Core.loadingGame)
            {
                _nextPendingFlush = Time.unscaledTime + 0.5f;
                RecordMissingSpawns(net);
                return;
            }
            if (Pending.Count == 0 || !LanNetworkManager.ClientCanApplyWorldBulk())
                return;
            _nextPendingFlush = Time.unscaledTime + 0.5f;
            for (int i = 0; i < Pending.Count;)
            {
                if (TryApply(Pending[i]))
                    Pending.RemoveAt(i);
                else
                    i++;
            }
        }

        private static bool TryApply(NightmareLocationMutationMessage msg)
        {
            if (Applied.Contains(msg.Id))
                return true;
            if (!LanNetworkManager.ClientCanApplyWorldBulk())
                return false;

            Location area = null;
            Vector3 root = new Vector3(msg.RootX, msg.RootY, msg.RootZ);
            foreach (Location candidate in WorldQueryHelper.GetCachedSceneComponents<Location>())
            {
                if (candidate != null && candidate.gameObject.name == msg.LocationName
                    && (candidate.transform.position - root).sqrMagnitude <= 4f)
                {
                    area = candidate;
                    break;
                }
            }
            if (area == null)
                return false;
            if (PersonalPads.Contains(area.transform))
                return true;
            if (msg.Kind == NightmareLocationMutationKind.Initialized)
            {
                area.initializedLocation = true;
                Applied.Add(msg.Id);
                return true;
            }

            Vector3 at = new Vector3(msg.X, msg.Y, msg.Z);
            GameObject target;
            if (msg.ThrownGasId != 0)
            {
                ThrownGas.TryGetValue(msg.ThrownGasId, out target);
                SaveManager save = Singleton<SaveManager>.Instance;
                if (target == null && msg.SaveId > 0 && save?.uniqueIdDict != null
                    && save.uniqueIdDict.TryGetValue(msg.SaveId, out Transform found)
                    && found != null && IsTarget(found.gameObject, at, msg.ObjectName))
                    target = found.gameObject;
            }
            else
                target = FindObject(area, at, msg);
            if (target == null && msg.Kind == NightmareLocationMutationKind.RefreshItem
                && !string.IsNullOrEmpty(msg.PreviousObjectName))
            {
                var original = msg;
                original.ObjectName = msg.PreviousObjectName;
                target = FindObject(area, at, original);
            }
            if (msg.Kind == NightmareLocationMutationKind.RefreshItem && target == null)
                return false;
            if (msg.Kind == NightmareLocationMutationKind.Spawn && target == null)
            {
                bool applying = TraverseHack.GetExplicitFlag();
                TraverseHack.SetExplicitFlag(true);
                try
                {
                    target = Core.AddPrefab(msg.PrefabPath, at, Quaternion.Euler(msg.Rx, msg.Ry, msg.Rz),
                        area.gameObject, worldSpace: true);
                }
                finally { TraverseHack.SetExplicitFlag(applying); }
                if (target == null)
                {
                    ModLog.Warn(LogCat.World, "Nightmare location prefab missing: " + msg.PrefabPath);
                    Applied.Add(msg.Id);
                    return true;
                }
                // Prevent PositionOverride.init (scheduled 1 frame after Awake) from overwriting
                // the host's authoritative Y with a randomized default PosType on the client.
                PositionOverride[] overrides = target.GetComponentsInChildren<PositionOverride>(includeInactive: true);
                for (int i = 0; i < overrides.Length; i++)
                {
                    if (overrides[i] != null)
                        UnityEngine.Object.Destroy(overrides[i]);
                }
                target.transform.position = at;
                target.transform.eulerAngles = new Vector3(msg.Rx, msg.Ry, msg.Rz);
                target.name = msg.ObjectName;
                area.addToObjects(target);
            }
            if (target != null)
            {
                if (msg.Kind == NightmareLocationMutationKind.Remove)
                {
                    if (msg.ThrownGasId != 0)
                        ThrownGas.Remove(msg.ThrownGasId);
                    UnityEngine.Object.Destroy(target);
                }
                else
                {
                    if (msg.Kind == NightmareLocationMutationKind.Spawn)
                    {
                        target.transform.localScale = new Vector3(msg.Sx, msg.Sy, msg.Sz);
                        ApplySpriteTint(target, msg);
                        ApplyStorySpawnPresentation(target, msg);
                        if (msg.ThrownGasId != 0)
                        {
                            ThrownGas[msg.ThrownGasId] = target;
                            if (target.TryGetComponent(out tk2dSprite sprite))
                                sprite.color = Color.black;
                        }
                    }
                    if (msg.Kind == NightmareLocationMutationKind.Spawn || msg.Kind == NightmareLocationMutationKind.RefreshItem)
                    {
                        if (msg.Kind == NightmareLocationMutationKind.RefreshItem && !string.IsNullOrEmpty(msg.PreviousObjectName))
                            target.name = msg.ObjectName;
                        if (msg.ItemHealth != NoItemHealth && target.GetComponent<Item>() is Item item)
                        {
                            item.health = msg.ItemHealth;
                            item.maxHealth = msg.ItemMaxHealth;
                        }
                        if (msg.Fixture.Present)
                            BarricadeNetHandlers.ApplyFixtureLocks(target, msg.Fixture);
                    }
                    if (msg.Kind != NightmareLocationMutationKind.RefreshItem)
                        target.SetActive(msg.Active);
                }
            }
            Applied.Add(msg.Id);
            return true;
        }

        private static GameObject FindObject(Location area, Vector3 at, NightmareLocationMutationMessage msg)
        {
            if (msg.SaveId > 0)
            {
                SaveManager save = Singleton<SaveManager>.Instance;
                if (save?.uniqueIdDict != null && save.uniqueIdDict.TryGetValue(msg.SaveId, out Transform found)
                    && found != null && found.gameObject.name == msg.ObjectName)
                    return found.gameObject;
            }
            if (area.objects != null)
                foreach (GameObject candidate in area.objects)
                    if (IsTarget(candidate, at, msg.ObjectName))
                        return candidate;
            foreach (Transform child in area.GetComponentsInChildren<Transform>(true))
                if (IsTarget(child.gameObject, at, msg.ObjectName))
                    return child.gameObject;
            return null;
        }

        private static void ApplySpriteTint(GameObject target, NightmareLocationMutationMessage msg)
        {
            if (target == null || !msg.HasSpriteTint)
                return;
            var tint = new Color(msg.TintR, msg.TintG, msg.TintB, msg.TintA);
            tk2dSprite[] sprites = target.GetComponentsInChildren<tk2dSprite>(includeInactive: true);
            for (int i = 0; i < sprites.Length; i++)
            {
                if (sprites[i] != null)
                    sprites[i].color = tint;
            }
        }

        private static void ApplyStorySpawnPresentation(GameObject target, NightmareLocationMutationMessage msg)
        {
            if (target == null)
                return;
            if (string.Equals(msg.ObjectName, "spot_sub_church_ruins_01", StringComparison.OrdinalIgnoreCase))
            {
                Selectable sel = target.GetComponent<Selectable>();
                if (sel != null)
                    UnityEngine.Object.Destroy(sel);
                Transform[] children = target.GetComponentsInChildren<Transform>(includeInactive: true);
                for (int i = 0; i < children.Length; i++)
                {
                    if (children[i] == null) continue;
                    children[i].gameObject.SetActive(true);
                    MeshRenderer mr = children[i].GetComponent<MeshRenderer>();
                    if (mr != null) mr.enabled = true;
                    tk2dSprite sp = children[i].GetComponent<tk2dSprite>();
                    if (sp != null) sp.enabled = true;
                    tk2dSpriteAnimator anim = children[i].GetComponent<tk2dSpriteAnimator>();
                    if (anim != null) anim.enabled = true;
                }
            }
            else if (string.Equals(msg.ObjectName, "safeFloor_01", StringComparison.OrdinalIgnoreCase)
                && string.Equals(msg.LocationName, "sub_radioTower", StringComparison.OrdinalIgnoreCase))
            {
                Renderer[] renderers = target.GetComponentsInChildren<Renderer>(includeInactive: true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    if (renderers[i] != null)
                        renderers[i].enabled = false;
                }
                if (target.GetComponent<ShadowArmor>() == null)
                {
                    bool prev = TraverseHack.GetExplicitFlag();
                    TraverseHack.SetExplicitFlag(true);
                    try { target.AddComponent<ShadowArmor>(); }
                    finally { TraverseHack.SetExplicitFlag(prev); }
                }
            }
        }

        private static bool IsTarget(GameObject obj, Vector3 at, string name)
            => obj != null && obj.name == name && (obj.transform.position - at).sqrMagnitude <= 4f;
    }
}
