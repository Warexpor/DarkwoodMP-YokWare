using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using DG.Tweening;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// NIGHT-02: Suppresses client-side Hunter's Cottage world mutations inside
    /// Controller.updateAmbientLight so clients do not locally reinforce doors, weaken
    /// windows, or spawn lakes/barbed wire/Redneck02.
    /// </summary>
    [HarmonyPatch(typeof(Controller), nameof(Controller.updateAmbientLight))]
    internal static class NightmareHunterCottageAmbientPatch
    {
        private const string Cottage = "sub_hunter_cottage_01_done";
        private static RemotePlayerProxy _remote; // process-scoped: restored around the remote ambient pass
        private static Location _remoteLocation; // process-scoped: restored around the remote ambient pass

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool MatchHunterCottage(string actual, string expected)
            => !ClientWorldHelper.IsClient && string.Equals(actual, expected, StringComparison.Ordinal);

        private static Location CottageLocation(WhereAmI actual) => _remoteLocation ?? actual?.location;
        private static Transform CottageActor(Player local) => _remote != null ? _remote.transform : local.transform;
        private static Transform CottageActorCached(Player local) => _remote != null ? _remote.transform : local._transform;
        private static bool CottageActorInside(CharBase player) => _remote != null
            ? Ground.getGround(_remote.transform.position)?.isInside == true : player.isInside;

        private static bool NeedsWorldPass(Location location, Transform actor, bool inside)
        {
            if (location == null || location.gameObject.name != Cottage || location.doorsList == null
                || location.doorsList.Count <= 4 || location.doorsList[4] == null)
                return false;
            Door entrance = location.doorsList[4];
            float distance = Core.trueDistance(entrance.transform, actor);
            return entrance.type != NightmareDoorReinforcementPatch.ReinforcedDoor
                || (inside && !entrance.destroyed && entrance.GetComponent<Locked>() == null && Mathf.Abs(distance - 180f) < 40f)
                || (entrance.maxBarricadeHealth == 191 && !entrance.destroyed && !entrance.opened && distance > 850f);
        }

        private static void Prefix(out NightmareLocationMutations.Run __state)
        {
            __state = null;
            if (!Core.randomGeneration || !NetGuard.ConnectedHost(out var net) || Core.loadingGame || !Core.worldGenFinished())
                return;
            Player player = Player.Instance;
            if (player == null)
                return;
            Location location = CottageLocation(player.whereAmI);
            if (NeedsWorldPass(location, CottageActor(player), CottageActorInside(player)))
                __state = NightmareLocationMutations.Begin(net, location);
        }

        private static void Postfix(Controller __instance, NightmareLocationMutations.Run __state)
        {
            if (__state != null)
            {
                __state.SchedulePublish(false);
                NightmareLocationMutations.Current = __state.Previous;
            }
            if (_remote != null || !Core.randomGeneration || Core.loadingGame || !Core.worldGenFinished())
                return;
            Player local = Player.Instance;
            if (local == null)
                return;
            CamMain camera = Singleton<CamMain>.Instance;
            if (ClientWorldHelper.IsClient)
            {
                Location location = local.whereAmI?.location;
                Door door = location != null && location.gameObject.name == Cottage && location.doorsList?.Count > 4
                    ? location.doorsList[4] : null;
                if (door != null && door.maxBarricadeHealth == 191 && !door.destroyed && !door.opened && camera != null)
                {
                    DOTween.Kill(camera);
                    camera.currentAmbientColor = new Color(0.1f, 0.1f, 0.1f, 0.1f)
                        * (1f + Core.trueDistance(door.transform, local.transform) * 0.001f);
                    Shader.SetGlobalColor("_AmbientColor", camera.currentAmbientColor);
                }
                return;
            }
            if (camera == null || !NetGuard.ConnectedHost(out var net))
                return;

            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
            {
                if (proxy?.CachedCharBase?.alive != true || !net.IsPeerReadyForGameplay(proxy.PlayerId)
                    || DeathStateTracker.IsRemoteDown(proxy.PlayerId))
                    continue;
                Location cottage = Location.getAtPos(proxy.transform.position);
                if (!NeedsWorldPass(cottage, proxy.transform, Ground.getGround(proxy.transform.position)?.isInside == true))
                    continue;
                Color previous = camera.currentAmbientColor;
                Color shader = Shader.GetGlobalColor("_AmbientColor");
                _remote = proxy;
                _remoteLocation = cottage;
                try { __instance.updateAmbientLight(); }
                finally
                {
                    _remoteLocation = null;
                    _remote = null;
                    camera.currentAmbientColor = previous;
                    Shader.SetGlobalColor("_AmbientColor", shader);
                }
            }
        }

        private static void Finalizer(NightmareLocationMutations.Run __state)
        {
            if (__state != null)
                NightmareLocationMutations.Current = __state.Previous;
        }

        private static int KillCottageTween(object target, bool complete)
            => _remote == null ? DOTween.Kill(target, complete) : 0;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo strEq = AccessTools.Method(typeof(string), "op_Equality", new[] { typeof(string), typeof(string) });
            int name = code.FindIndex(op => op.opcode == OpCodes.Ldstr && Equals(op.operand, Cottage));
            int end = name < 0 ? -1 : code.FindIndex(name + 1, op => op.opcode == OpCodes.Ret);
            var location = AccessTools.Field(typeof(WhereAmI), nameof(WhereAmI.location));
            var player = AccessTools.PropertyGetter(typeof(Player), nameof(Player.Instance));
            var transform = AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform));
            var cached = AccessTools.Field(typeof(Player), nameof(Player._transform));
            var inside = AccessTools.Field(typeof(CharBase), nameof(CharBase.isInside));
            var kill = AccessTools.Method(typeof(DOTween), nameof(DOTween.Kill), new[] { typeof(object), typeof(bool) });
            if (name < 1 || end <= name || !code[name + 1].Calls(strEq) || !Equals(code[name - 1].operand,
                AccessTools.PropertyGetter(typeof(UnityEngine.Object), nameof(UnityEngine.Object.name))))
                throw new InvalidOperationException("Nightmare Hunter's Cottage ambient block did not match v1.1g.");
            int start = code.FindLastIndex(name - 3, op => op.LoadsField(location));
            if (start < 0 || location == null || player == null || transform == null || inside == null || kill == null)
                throw new InvalidOperationException("Nightmare Hunter's Cottage ambient dependencies did not bind.");
            for (int i = start; i < end; i++)
            {
                CodeInstruction op = code[i];
                string replacement = op.LoadsField(location) ? nameof(CottageLocation)
                    : i == name + 1 ? nameof(MatchHunterCottage)
                    : op.LoadsField(cached) ? nameof(CottageActorCached)
                    : op.LoadsField(inside) ? nameof(CottageActorInside)
                    : op.Calls(transform) && i > 0 && code[i - 1].Calls(player) ? nameof(CottageActor)
                    : op.Calls(kill) ? nameof(KillCottageTween) : null;
                if (replacement == null)
                    continue;
                op.opcode = OpCodes.Call;
                op.operand = AccessTools.Method(typeof(NightmareHunterCottageAmbientPatch), replacement);
            }
            return code;
        }
    }

    /// <summary>
    /// NIGHT-19: Routes the Talking Tree burning midnight Tank ambush in Controller.refreshTime
    /// to an eligible living overworld peer when the host is away/down.
    /// </summary>
    [HarmonyPatch(typeof(Controller), nameof(Controller.refreshTime), typeof(bool))]
    internal static class NightmareTalkingTreeMidnightAmbushPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static Character SpawnMidnightTank(CharacterSpawner spawner, GameObject destGO, Vector3 offset,
            float distance, string type, bool nocturnal, bool attackPlayer, bool relentlessPursuit, bool canSpawnInside)
        {
            if (ClientWorldHelper.IsClient)
                return null;
            GameObject target = destGO;
            bool remote = false;
            if (NetGuard.ConnectedHost(out LanNetworkManager net) && !HostSharedClockPatch.LocalInOpenWorld())
            {
                RemotePlayerProxy chosen = null;
                int count = 0;
                foreach (RemotePlayerProxy proxy in net.GetAllProxies())
                {
                    if (NightmareDarkDayAuthorityPatch.IsOverworldPeer(net, proxy)
                        && !proxy.RemoteInEpilogue
                        && UnityEngine.Random.Range(0, ++count) == 0)
                        chosen = proxy;
                }
                if (chosen == null)
                    return null;
                target = chosen.gameObject;
                remote = true;
            }
            Character spawned = spawner.spawnCharacterAround(target, offset, distance, type, nocturnal,
                attackPlayer && !remote, relentlessPursuit, canSpawnInside);
            if (spawned != null && remote && attackPlayer)
                PlayerTargetArbiter.Commit(spawned, target.transform, "Nightmare Talking Tree ambush");
            return spawned;
        }

        private static void ScheduleMidnightSwamper(Controller controller, Action original, int frames)
        {
            if (ClientWorldHelper.IsClient || controller == null)
                return;
            LanNetworkManager session = ModRuntime.Network;
            int day = controller.day;
            int chapter = Core.currentProfile?.chapter ?? 0;
            controller.waitFramesAndRun(() =>
            {
                if (ClientWorldHelper.IsClient || controller != Singleton<Controller>.Instance
                    || ModRuntime.Network != session || Core.loadingGame || !Core.worldGenFinished()
                    || Core.isDay() || controller.day != day || (Core.currentProfile?.chapter ?? 0) != chapter
                    || Singleton<Flags>.Instance?.isFlagTrue("talkingTree_isBurning") != true)
                    return;
                CharacterSpawner spawner = Singleton<CharacterSpawner>.Instance;
                Player local = Player.Instance;
                if (spawner != null && local != null)
                    SpawnMidnightTank(spawner, local.gameObject, Vector3.zero, 1000f, "Swamper1", true, true, true, false);
            }, frames);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo spawn = AccessTools.Method(typeof(CharacterSpawner), nameof(CharacterSpawner.spawnCharacterAround));
            MethodInfo hook = AccessTools.Method(typeof(NightmareTalkingTreeMidnightAmbushPatch), nameof(SpawnMidnightTank));
            MethodInfo wait = AccessTools.Method(typeof(Controller), nameof(Controller.waitFramesAndRun), new[] { typeof(Action), typeof(int) });
            MethodInfo swamperHook = AccessTools.Method(typeof(NightmareTalkingTreeMidnightAmbushPatch), nameof(ScheduleMidnightSwamper));
            int matches = 0;
            int lastCall = -1;
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].opcode == OpCodes.Ldstr && Equals(code[i].operand, "notused/tank"))
                {
                    int call = code.FindIndex(i + 1, op => op.Calls(spawn));
                    if (call >= 0 && call <= i + 12)
                    {
                        code[call].opcode = OpCodes.Call;
                        code[call].operand = hook;
                        matches++;
                        lastCall = call;
                    }
                }
            }
            if (matches != 2)
                throw new InvalidOperationException("Nightmare Talking Tree ambush expected 2 Tank spawns, found " + matches);
            bool swamperMatched = false;
            int searchEnd = Math.Min(code.Count, lastCall + 40);
            for (int j = lastCall + 1; j < searchEnd; j++)
            {
                if (code[j].Calls(wait) && j > 0 && code[j - 1].opcode == OpCodes.Ldc_I4 && Equals(code[j - 1].operand, 1000))
                {
                    code[j].opcode = OpCodes.Call;
                    code[j].operand = swamperHook;
                    swamperMatched = true;
                    break;
                }
            }
            if (!swamperMatched)
                throw new InvalidOperationException("Nightmare Talking Tree ambush expected delayed Swamper waitFramesAndRun(1000)");
            return code;
        }
    }

    /// <summary>
    /// Host tracks which client a live ChomperBlack is actively chasing and sends edge-triggered
    /// PlayerSpecial messages so clients only hear the Nightmare "Trumpet" track while chased.
    /// </summary>
    internal static class NightmareChomperChaseMusic
    {
        internal const string ChaseStarted = "NightmareChomperChase=1";
        internal const string ChaseEnded = "NightmareChomperChase=0";

        private static readonly HashSet<int> _chasedPeers = new HashSet<int>(); // reset-in: Reset
        private static bool _localChased; // reset-in: Reset

        internal static bool LocalChased => _localChased;

        internal static void Reset()
        {
            _chasedPeers.Clear();
            _localChased = false;
        }

        internal static void ClearPeer(int playerId) => _chasedPeers.Remove(playerId);

        internal static void ClearLocal()
        {
            _localChased = false;
            NightmareChomperChaseMusicPatch.ApplyToLocal();
        }

        internal static bool IsChasingBlackChomper(Character c)
            => c != null && NightmareCampaignPolicy.IsChasingBlackChomper(
                c.gameObject.name,
                c.alive,
                c.gameObject.activeInHierarchy,
                c.behaviour == Character.Behaviour.chasingTarget,
                c.target != null,
                PersonalPads.Contains(c.transform));

        internal static void SyncPeer(LanNetworkManager net, int playerId, bool chased)
        {
            if (!net.IsPeerReadyForGameplay(playerId))
                return;
            bool changed = chased ? _chasedPeers.Add(playerId) : _chasedPeers.Remove(playerId);
            if (!changed)
                return;
            var msg = new PlayerSpecialMessage { Method = chased ? ChaseStarted : ChaseEnded };
            net.SendToPlayer(playerId, NetMessageType.PlayerSpecial, msg.Serialize, DeliveryMethod.ReliableOrdered);
        }

        internal static void ApplyChase(bool chased)
        {
            _localChased = chased;
            NightmareChomperChaseMusicPatch.ApplyToLocal();
        }
    }

    /// <summary>
    /// Applies host-authoritative Nightmare Black Chomper chase music ("Trumpet") on clients,
    /// matching vanilla rain precedence and health/difficulty checks.
    /// </summary>
    [HarmonyPatch(typeof(WhereAmI), nameof(WhereAmI.checkWhereAmI))]
    internal static class NightmareChomperChaseMusicPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Postfix() => ApplyToLocal();

        internal static void ApplyToLocal()
        {
            if (!ClientWorldHelper.IsClient || Core.currentProfile == null)
                return;
            Player p = Player.Instance;
            Controller ctrl = Singleton<Controller>.Instance;
            if (p == null || ctrl == null)
                return;
            bool raining = Singleton<Rain>.Instance != null && Singleton<Rain>.Instance.Raining;
            bool nightmareDifficulty = Core.currentProfile.difficulty == GameProfile.Difficulty.nightmare;
            string desired = NightmareCampaignPolicy.ResolveClientNightChomperTrack(
                Core.isDay(), nightmareDifficulty, raining, p.Health,
                NightmareChomperChaseMusic.LocalChased, ctrl.musicTrack);
            if (desired == null)
                return;
            if (desired == "Trumpet" && (ctrl.musicTrack != "Trumpet" || !ctrl.isPlayingMusic()))
            {
                ctrl.stopMusic();
                ctrl.musicTrack = "Trumpet";
                ctrl.startMusic(0.8f);
            }
            else if ((desired == "nightMusic" || desired == "glos") && ctrl.musicTrack == "Trumpet")
            {
                ctrl.stopMusic();
                ctrl.musicTrack = desired;
                ctrl.startMusic(1f);
            }
        }
    }
}
