using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Replaces Sniffer.Update entirely on the host.
    /// Checks BOTH the host player (Player.Instance) and ALL proxies for smell range,
    /// and sniffs the one <see cref="PlayerTargetArbiter.PickSmelled"/> picks (the player it is
    /// already after, else the nearest). When the sniff completes, attacks whichever player
    /// triggered the sniff.
    /// </summary>
    [HarmonyPatch(typeof(Sniffer), "Update")]
    public static class HostSnifferUpdatePatch
    {
        /// <summary>Maps Sniffer → playerId of the target that triggered the current/next sniff.</summary>
        private static readonly Dictionary<Sniffer, int> _sniffTargetPlayerId = new Dictionary<Sniffer, int>();

        /// <summary>Maps Sniffer → adjusted smell radius captured at sniff start.</summary>
        private static readonly Dictionary<Sniffer, float> _sniffTargetRadius = new Dictionary<Sniffer, float>();

        /// <summary>Sniffer instance id → owning Character (Update runs every frame).</summary>
        private static readonly Dictionary<int, Character> _characterBySniffer = new Dictionary<int, Character>();

        private static readonly AccessTools.FieldRef<Sniffer, float> TimeStartedSniffing =
            AccessTools.FieldRefAccess<Sniffer, float>("timeStartedSniffing");

        private static readonly List<Sniffer> _deadSniffersScratch = new List<Sniffer>(16); // process-scoped: scratch for dead sniffer pruning

        private static void PruneDeadSniffers()
        {
            _deadSniffersScratch.Clear();
            foreach (Sniffer s in _sniffTargetPlayerId.Keys)
            {
                if (s == null)
                    _deadSniffersScratch.Add(s);
            }
            for (int i = 0; i < _deadSniffersScratch.Count; i++)
            {
                Sniffer dead = _deadSniffersScratch[i];
                _sniffTargetPlayerId.Remove(dead);
                _sniffTargetRadius.Remove(dead);
            }
            _deadSniffersScratch.Clear();
        }

        public static void Reset()
        {
            _sniffTargetPlayerId.Clear();
            _sniffTargetRadius.Clear();
            _characterBySniffer.Clear();
        }

        private static Character CharacterOf(Sniffer sniffer)
        {
            int id = sniffer.GetInstanceID();
            if (!_characterBySniffer.TryGetValue(id, out Character c) || c == null)
            {
                if (_characterBySniffer.Count >= 4096)
                    _characterBySniffer.Clear();
                c = sniffer.GetComponent<Character>();
                _characterBySniffer[id] = c;
            }
            return c;
        }

        [HarmonyPriority(Priority.Last)]
        private static bool Prefix(Sniffer __instance)
        {
            if (ModRuntime.Network == null || ModRuntime.Network.Role != NetworkRole.Host)
                return true;
            if (!PlayerPositionManager.HasRemotePlayer)
                return true;
            if (__instance.disabled)
                return false;

            Character charComponent = CharacterOf(__instance);
            if (charComponent == null)
                return false;

            // Let the original Sniffer.Update run when ALL proxies are outside
            // the entity's effective detection range (visual + smell).
            bool nightmare = InstalledGame.IsNightmare && Core.currentProfile != null;
            if (!_sniffTargetPlayerId.ContainsKey(__instance) && !nightmare && ProxyDistanceHelper.ProxyIsFar(charComponent))
                return true;

            var net = ModRuntime.Network;
            if (net == null) return false;

            // --- Sniff lifecycle ---
            float timeStarted = TimeStartedSniffing(__instance);

            if (__instance.sniffing)
            {
                if (Time.time - timeStarted > __instance.sniffTime)
                    StopSniffAndAttack(__instance, charComponent, net);
                return false;
            }

            if (__instance.canSniff)
            {
                // Vanilla startSniffing gates: not while the entity already sees an enemy or is
                // chasing / defending / escaping. (Vanilla only gates the START, so the sniff
                // timer and cooldown above/below keep running while the entity is busy.)
                if (charComponent.enemyInSight
                    || charComponent.behaviour == Character.Behaviour.chasingTarget
                    || charComponent.behaviour == Character.Behaviour.defensive
                    || charComponent.behaviour == Character.Behaviour.escaping)
                    return false;

                // Every player body inside the smell radius counts alike: the one the creature is
                // already after, else the nearest (PlayerTargetArbiter).
                float radius = __instance.radius;
                if (nightmare)
                {
                    if (Core.currentProfile.difficulty == GameProfile.Difficulty.nightmare && charComponent.maxHealth > 30f)
                        radius += 160f;
                    if (Core.currentProfile.int4 == 12)
                        radius *= 0.5f;
                }
                if (!PlayerTargetArbiter.PickSmelled(charComponent, radius, out int sniffedId))
                    return false;

                if (_sniffTargetPlayerId.Count >= 32)
                    PruneDeadSniffers();
                _sniffTargetPlayerId[__instance] = sniffedId; // -1 = host
                _sniffTargetRadius[__instance] = radius;

                __instance.sniffing = true;
                TimeStartedSniffing(__instance) = Time.time;
                if (!nightmare || charComponent.Health > 0f)
                    AudioController.Play(__instance.sniffSound, __instance.transform);
                return false;
            }

            // Use the original cooldownTime from sniff start.
            if (Time.time - timeStarted > __instance.cooldownTime)
                __instance.canSniff = true;
            return false;
        }

        private static void StopSniffAndAttack(Sniffer __instance, Character charComponent, LanNetworkManager net)
        {
            __instance.sniffing = false;
            __instance.canSniff = false;
            bool hadTarget = _sniffTargetPlayerId.TryGetValue(__instance, out int targetPlayerId);
            float effectiveRadius = _sniffTargetRadius.TryGetValue(__instance, out float storedRadius)
                ? storedRadius
                : __instance.radius;
            _sniffTargetPlayerId.Remove(__instance);
            _sniffTargetRadius.Remove(__instance);

            if (charComponent == null || !charComponent.alive || !hadTarget)
                return;

            if (charComponent.behaviour == Character.Behaviour.escaping)
                return;

            if (charComponent.sleeping && !charComponent.wakeUpOnlyManually)
            {
                charComponent.wakeup();
                charComponent.sleeping = false;
            }

            if (targetPlayerId >= 0)
            {
                // Attack a specific proxy
                RemotePlayerProxy proxy = net.GetProxy(targetPlayerId);
                if (proxy == null) return;

                CharBase proxyCB = proxy.CachedCharBase;
                if (proxyCB == null || proxyCB.invisible || proxyCB.ignoreMe)
                    return;
                // It died (or went down for the night) during the sniff: the pick refused such a
                // body, and committing to it sent the creature to camp on a corpse.
                if (!proxyCB.alive || DeathStateTracker.IsRemoteDown(targetPlayerId))
                    return;

                // Vanilla stopSniffing: the sniffed body must still be within smell range.
                if (Core.trueDistance(__instance.transform.position, proxy.transform.position) >= effectiveRadius)
                    return;

                PlayerTargetArbiter.Commit(charComponent, proxy.transform, "sniff");
            }
            else
            {
                // Attack the host
                Player host = Player.Instance;
                if (host == null || host.invisible || host.ignoreMe)
                    return;
                if (!host.alive || DeathStateTracker.LocalDown)
                    return;

                // Vanilla stopSniffing: the sniffed body must still be within smell range.
                if (Core.trueDistance(__instance.transform.position, host._transform.position) >= effectiveRadius)
                    return;

                // Attack the sniffed body. attackPlayer() retargets to the nearest
                // peer and would drop the host the sniffer just finished on.
                PlayerTargetArbiter.Commit(charComponent, host.transform, "sniff");
            }
        }
    }

    /// <summary>
    /// Friend / Enemy of the Forest for every player body. Vanilla checks
    /// <c>target == Player.Instance._transform &amp;&amp; faction == animalAggressive &amp;&amp;
    /// Player.Instance.skills.FriendOfTheForest</c> (or EnemyOfTheForest) in two places: the far
    /// sighting in processAnims (a defensive animal turns defensive at a slower count for a Friend,
    /// chases an Enemy) and onSeeEnemyNear (a Friend is chased even when the path cannot search).
    /// A client's stand-in failed the identity test, so its skills never counted. Both
    /// conditions read "the target is a player" and "that player's skill" instead; the rest of
    /// vanilla's logic is untouched.
    /// </summary>
    [HarmonyPatch]
    public static class HostForestSkillTargetPatch
    {
        // The overhaul moved these checks into checkForNewEnemyCloserThanTarget.
        private static bool Prepare() => !InstalledGame.IsNightmare;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Character), "processAnims");
            yield return AccessTools.Method(typeof(Character), "onSeeEnemyNear");
        }

        /// <summary>Vanilla's <c>target == Player.Instance._transform</c>, for any player body.</summary>
        public static bool TargetIsPlayer(Transform target)
        {
            Player host = Player.Instance;
            if (host != null && target == host.transform)
                return true;
            return target != null && target.GetComponent<RemotePlayerProxy>() != null;
        }

        /// <summary>The Friend of the Forest skill of the player <paramref name="c"/> targets.</summary>
        public static bool TargetFriendOfTheForest(Character c) => TargetSkill(c, friend: true);

        /// <summary>The Enemy of the Forest skill of the player <paramref name="c"/> targets.</summary>
        public static bool TargetEnemyOfTheForest(Character c) => TargetSkill(c, friend: false);

        private static bool TargetSkill(Character c, bool friend)
        {
            Transform t = c != null ? c.target : null;
            Player host = Player.Instance;
            if (t == null || host != null && t == host.transform)
                return host != null && host.skills != null
                    && (friend ? host.skills.FriendOfTheForest : host.skills.EnemyOfTheForest);
            RemotePlayerProxy proxy = t.GetComponent<RemotePlayerProxy>();
            return proxy != null && (friend ? proxy.RemoteHasFriendOfTheForest : proxy.RemoteHasEnemyOfTheForest);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            MethodInfo getInstance = AccessTools.PropertyGetter(typeof(Player), nameof(Player.Instance));
            FieldInfo transformField = AccessTools.Field(typeof(Player), "_transform");
            FieldInfo targetField = AccessTools.Field(typeof(Character), nameof(Character.target));
            FieldInfo skillsField = AccessTools.Field(typeof(Player), nameof(Player.skills));
            FieldInfo friendField = AccessTools.Field(typeof(PlayerSkills), nameof(PlayerSkills.FriendOfTheForest));
            FieldInfo enemyField = AccessTools.Field(typeof(PlayerSkills), nameof(PlayerSkills.EnemyOfTheForest));
            MethodInfo opEquality = AccessTools.Method(typeof(UnityEngine.Object), "op_Equality");
            MethodInfo isPlayer = AccessTools.Method(typeof(HostForestSkillTargetPatch), nameof(TargetIsPlayer));
            MethodInfo friendOf = AccessTools.Method(typeof(HostForestSkillTargetPatch), nameof(TargetFriendOfTheForest));
            MethodInfo enemyOf = AccessTools.Method(typeof(HostForestSkillTargetPatch), nameof(TargetEnemyOfTheForest));

            var list = new List<CodeInstruction>(instructions);
            if (getInstance == null || transformField == null || targetField == null || skillsField == null
                || friendField == null || enemyField == null || opEquality == null)
            {
                Logging.ModLog.Error(Logging.LogCat.AI, "[ForestSkill] " + original.Name + " hook not applied (missing member)");
                return list;
            }

            int patched = 0;
            for (int i = 2; i < list.Count; i++)
            {
                bool friend = list[i].LoadsField(friendField);
                if (!friend && !list[i].LoadsField(enemyField))
                    continue;
                if (!list[i - 1].LoadsField(skillsField) || !list[i - 2].Calls(getInstance))
                    continue;
                // Player.Instance.skills.X → this.target's player's X (stack: one bool either way).
                // Rewritten in place so branch labels on these instructions stay put.
                list[i - 2].opcode = OpCodes.Ldarg_0;
                list[i - 2].operand = null;
                list[i - 1].opcode = OpCodes.Call;
                list[i - 1].operand = friend ? friendOf : enemyOf;
                list[i].opcode = OpCodes.Nop;
                list[i].operand = null;

                // The same condition's earlier `target == Player.Instance._transform`.
                for (int k = i - 3; k >= 3 && k > i - 24; k--)
                {
                    if (!list[k].Calls(opEquality) || !list[k - 1].LoadsField(transformField)
                        || !list[k - 2].Calls(getInstance) || !list[k - 3].LoadsField(targetField))
                        continue;
                    list[k - 2].opcode = OpCodes.Nop;
                    list[k - 2].operand = null;
                    list[k - 1].opcode = OpCodes.Nop;
                    list[k - 1].operand = null;
                    list[k].operand = isPlayer;
                    patched++;
                    break;
                }
            }

            int expected = original.Name == "processAnims" ? 2 : 1;
            if (patched != expected)
                Logging.ModLog.Error(Logging.LogCat.AI,
                    "[ForestSkill] " + original.Name + " expected " + expected + " forest checks, patched " + patched);
            return list;
        }
    }

    /// <summary>
    /// Ensures growl audio + alertCharactersInArea fire even when the
    /// target is a remote proxy. Vanilla growl is skipped for non-Player targets.
    /// </summary>
    [HarmonyPatch(typeof(Character), "growl")]
    public static class HostGrowlPatch
    {
        private static bool Prefix(Character __instance)
        {
            if (ModRuntime.Network == null || ModRuntime.Network.Role != NetworkRole.Host)
                return true;
            if (!PlayerPositionManager.HasRemotePlayer)
                return true;
            if (__instance.target == null)
                return true;
            if (__instance.target.GetComponent<RemotePlayerProxy>() == null)
                return true;

            // Proxy target; vanilla growl only accepts a Player or Character target. Same body for
            // the stand-in, including vanilla's throttle and its repeat while the chase lasts
            // (dropped before: no re-growl, and every re-acquire growled and alerted at once).
            if (__instance.isRoutineActive("waitToGrowl"))
                return false;
            if (__instance.sounds != null && !__instance.sleeping)
                __instance.sounds.playGrowl();

            AlertInArea?.Invoke(__instance, new object[] { 500f, false });
            __instance.startRoutine(AccessTools.MethodDelegate<System.Action>(WaitToGrowl, __instance), 6f, 30f);
            return false;
        }

        private static readonly System.Reflection.MethodInfo AlertInArea =
            AccessTools.Method(typeof(Character), "alertCharactersInArea", new[] { typeof(float), typeof(bool) });
        private static readonly System.Reflection.MethodInfo WaitToGrowl =
            AccessTools.Method(typeof(Character), "waitToGrowl");
    }

    /// <summary>
    /// Vanilla's closer-enemy check (every 2.5-3.5 s while chasing) attacks the first character in
    /// its sight list that it is hostile to. With several player bodies that first entry is just
    /// whichever the physics overlap listed first. The player bodies count as one entry here:
    /// when vanilla's pick is a player, <see cref="PlayerTargetArbiter"/> says which one (the held
    /// one, or one clearly nearer: this check is the only switch window). Non-player picks stay
    /// vanilla's (it was changed to "the closest of everything" before, also for non-players).
    /// </summary>
    [HarmonyPatch(typeof(Character), "checkForNewEnemyCloserThanTarget")]
    public static class HostCheckForCloserEnemyPatch
    {
        private static bool Prefix(Character __instance)
        {
            if (InstalledGame.IsNightmare || __instance == null || !HostPlayerIdentity.HostWithRemotes())
                return true;

            List<CharBase> list = __instance.charactersInSight;
            for (int i = 0; i < list.Count; i++)
            {
                CharBase cb = list[i];
                if (cb == null || !__instance.attacksFaction(cb.faction))
                    continue;
                CommitSightedEnemy(__instance, cb.transform);
                return false;
            }
            return false;
        }

        internal static void CommitSightedEnemy(Character character, Transform pick)
        {
            const string source = "checkForNewEnemyCloserThanTarget";
            PlayerTargetReason reason = PlayerTargetReason.None;
            if (PlayerTargetArbiter.IsPlayerBody(pick))
            {
                Transform chosen = PlayerTargetArbiter.Choose(character, character.target,
                    switchWindow: true, out reason, out bool chosenSensed);
                if (chosen != null)
                {
                    if (chosen != pick)
                        PlayerTargetArbiter.TraceHold(character, chosen, pick, source, reason);
                    // A held target out of sight must not reveal its position to the creature.
                    if (!chosenSensed && chosen == character.target)
                        return;
                    pick = chosen;
                }
            }
            PlayerTargetArbiter.Commit(character, pick, source, reason);
        }
    }

    /// <summary>Keep the overhaul's retargeting rolls and resolve its player checks for co-op bodies.</summary>
    [HarmonyPatch(typeof(Character), "checkForNewEnemyCloserThanTarget")]
    public static class NightmareCloserEnemyPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void AttackSighted(Character character, Transform pick)
        {
            if (HostPlayerIdentity.HostWithRemotes())
                HostCheckForCloserEnemyPatch.CommitSightedEnemy(character, pick);
            else
                character.attackCharacter(pick);
        }

        private static bool ReadEnemySkill(PlayerSkills original, Character character)
        {
            if (!HostPlayerIdentity.HostWithRemotes() || !PlayerTargetArbiter.IsPlayerBody(character.target))
                return original.EnemyOfTheForest;
            return HostForestSkillTargetPatch.TargetEnemyOfTheForest(character);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var getPlayer = AccessTools.PropertyGetter(typeof(Player), nameof(Player.Instance));
            var playerTransform = AccessTools.Field(typeof(Player), "_transform");
            var equals = AccessTools.Method(typeof(UnityEngine.Object), "op_Equality");
            var enemySkill = AccessTools.Field(typeof(PlayerSkills), nameof(PlayerSkills.EnemyOfTheForest));
            var attack = AccessTools.Method(typeof(Character), nameof(Character.attackCharacter), new[] { typeof(Transform) });
            var isPlayer = AccessTools.Method(typeof(HostForestSkillTargetPatch), nameof(HostForestSkillTargetPatch.TargetIsPlayer));
            var readSkill = AccessTools.Method(typeof(NightmareCloserEnemyPatch), nameof(ReadEnemySkill));
            var attackSighted = AccessTools.Method(typeof(NightmareCloserEnemyPatch), nameof(AttackSighted));

            int identities = 0;
            int skills = 0;
            int attacks = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (i >= 2 && code[i].Calls(equals) && code[i - 1].LoadsField(playerTransform)
                    && code[i - 2].Calls(getPlayer))
                {
                    code[i - 2].opcode = OpCodes.Nop;
                    code[i - 2].operand = null;
                    code[i - 1].opcode = OpCodes.Nop;
                    code[i - 1].operand = null;
                    code[i].operand = isPlayer;
                    identities++;
                }
                else if (code[i].LoadsField(enemySkill))
                {
                    code[i].opcode = OpCodes.Ldarg_0;
                    code[i].operand = null;
                    code.Insert(++i, new CodeInstruction(OpCodes.Call, readSkill));
                    skills++;
                }
                else if (code[i].Calls(attack))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = attackSighted;
                    attacks++;
                }
            }
            if (identities != 1 || skills != 2 || attacks != 1)
                throw new System.InvalidOperationException("Reoccurring Nightmare enemy retargeting hooks did not match v1.1g.");
            return code;
        }
    }

    /// <summary>
    /// InSightOfPlayer (PorterSpawner, banshee agitation, sight events) only
    /// tested host FOV. Host+remotes: AnyInSight (Player + proxies).
    /// </summary>
    [HarmonyPatch(typeof(InSightOfPlayer), "checkSight")]
    public static class HostInSightOfPlayerCheckSightPatch
    {
        private static bool Prefix(InSightOfPlayer __instance, bool force)
        {
            if (!HostPlayerIdentity.HostWithRemotes())
                return true;
            if (__instance == null)
                return true;

            bool seen = HostPlayerIdentity.AnyInSight(__instance.transform, __instance.playerCanBeFarAway);
            if (seen)
            {
                if (!__instance.inSightOfPlayer || force)
                {
                    __instance.inSightOfPlayer = true;
                    CreatureSightState.TimeIn(__instance) = Time.time;
                }
                if (!__instance.firedInSight)
                    CreatureSightState.DoInSight(__instance);
            }
            else
            {
                if (__instance.inSightOfPlayer || force)
                {
                    __instance.inSightOfPlayer = false;
                    CreatureSightState.TimeOut(__instance) = Time.time;
                }
                if (!__instance.firedOutOfSight)
                    CreatureSightState.DoOutOfSight(__instance);
            }
            return false;
        }
    }

    /// <summary>
    /// Shooter.Start binds playerIsTarget to the host; shoot() damages Player.Instance
    /// even when the ray is aimed at someone else.
    /// </summary>
    [HarmonyPatch(typeof(Shooter), "Start")]
    public static class HostShooterStartPatch
    {
        private static void Postfix(Shooter __instance)
        {
            if (__instance == null || !__instance.playerIsTarget)
                return;
            if (!HostPlayerIdentity.HostWithRemotes())
                return;
            GameObject go = HostPlayerIdentity.NearestLivingGo(__instance.transform.position);
            if (go != null)
                __instance.target = go;
        }
    }

    [HarmonyPatch(typeof(Shooter), "shoot")]
    public static class HostShooterShootPatch
    {
        private static readonly AccessTools.FieldRef<Shooter, float> LastTimeShot =
            AccessTools.FieldRefAccess<Shooter, float>("lastTimeShot");

        private static void HitIfSeen(Shooter shooter, Transform body)
        {
            if (body == null || shooter == null)
                return;
            RemotePlayerProxy proxy = body.GetComponent<RemotePlayerProxy>();
            if (proxy != null && !Spectator.SpectatorModeController.IsPresent(proxy))
                return;
            if (NightmareWorldPad.ScopeOf(shooter.transform) != NightmareWorldPad.ScopeOf(body))
                return;
            CharBase cb = body.GetComponent<CharBase>();
            if (cb == null || !cb.alive || !Core.canSee(shooter.transform, body))
                return;
            cb.getHit(
                shooter.damage / Core.trueDistance(shooter.transform, body),
                null,
                CanCutInHalf: false,
                byPlayer: false,
                canInterrupt: false,
                normalHit: false,
                showRedScreen: true);
        }

        private static bool Prefix(Shooter __instance)
        {
            var net = ModRuntime.Network;
            if (net != null && net.IsConnected && net.Role == NetworkRole.Client)
                return false;
            if (!HostPlayerIdentity.HostWithRemotes())
                return true;
            if (__instance == null || __instance.target == null)
                return true;

            GameObject nearest = HostPlayerIdentity.NearestLivingGo(__instance.transform.position);
            if (nearest != null)
                __instance.target = nearest;

            Transform targetT = __instance.target.transform;
            Vector3 vector = new Vector3(__instance.transform.position.x, 0f, __instance.transform.position.z);
            Vector3 vector2 = new Vector3(targetT.position.x, 0f, targetT.position.z);
            LastTimeShot(__instance) = Time.time;
            if (!string.IsNullOrEmpty(__instance.shootSound))
                AudioController.Play(__instance.shootSound, __instance.transform);

            float num = UnityEngine.Random.Range(0f - __instance.accuracy, __instance.accuracy);
            if (!Core.canSee(__instance.transform, targetT))
                num *= 1.5f;
            Vector3 vector3 = Quaternion.Euler(0f, num, 0f) * (vector2 - vector).normalized;
            float num2 = Core.trueDistance(vector, vector2)
                + UnityEngine.Random.Range(0f - __instance.radius, __instance.radius);

            // Vanilla hurts "the player" whenever the shooter can see them, whatever it aims at:
            // every player it can see, as each would be alone.
            HitIfSeen(__instance, Player.Instance != null ? Player.Instance.transform : null);
            foreach (var proxy in net.GetAllProxies())
            {
                if (proxy != null && !DeathStateTracker.IsRemoteDown(proxy.PlayerId))
                    HitIfSeen(__instance, proxy.transform);
            }

            // Where the shot lands goes to the clients too (their own shoot() does not run): they
            // were hit by a rifle that left no mark anywhere. The wall hit is the game's pooled
            // bullet_hit_1, which is also what its wallHitPrefab is.
            Vector3 landed;
            Quaternion landedRot;
            if (Physics.Raycast(vector, vector3, out var hitInfo, num2, 16809985))
            {
                landed = hitInfo.point;
                landedRot = Quaternion.Euler(90f, Helpers.angleBetween(vector, hitInfo.point, __instance.transform.forward), 0f);
                Core.AddPrefab(__instance.wallHitPrefab, landed, landedRot, null);
            }
            else
            {
                landed = vector + vector3 * num2;
                landedRot = Quaternion.Euler(90f, 0f, 0f);
                Core.AddPrefab(__instance.hitPrefab, landed, landedRot, null);
            }
            net.SendBulletImpact(new BulletImpactMessage
            {
                PrefabName = "bullet_hit_1",
                PoolName = "FX",
                PosX = landed.x,
                PosY = landed.y,
                PosZ = landed.z,
                RotX = landedRot.eulerAngles.x,
                RotY = landedRot.eulerAngles.y,
                RotZ = landedRot.eulerAngles.z,
                Scale = 1f,
                TintSpriteR = 255,
                TintSpriteG = 255,
                TintSpriteB = 255,
                TintSpriteA = 255,
                TintMaterialR = 255,
                TintMaterialG = 255,
                TintMaterialB = 255,
                TintMaterialA = 255
            });
            return false;
        }
    }

    /// <summary>
    /// The Three mercy attacks keyed off host HP only.
    /// </summary>
    [HarmonyPatch(typeof(Character), "checkBrotherWeakAttack")]
    public static class HostBrotherWeakAttackPatch
    {
        private static bool Prefix(Character __instance)
        {
            if (!HostPlayerIdentity.HostWithRemotes())
                return true;
            if (__instance == null || __instance.attacks == null || __instance.attacks.Count < 3)
                return true;

            // A body that is already down keeps the health of its lethal hit and must not count.
            Player host = Player.Instance;
            float minHp = host != null && host.alive && !DeathStateTracker.LocalDown
                ? host.health : float.MaxValue;
            var net = ModRuntime.Network;
            if (net != null)
            {
                foreach (var proxy in net.GetAllProxies())
                {
                    if (proxy == null)
                        continue;
                    CharBase cb = proxy.CachedCharBase;
                    if (cb == null || !cb.alive || DeathStateTracker.IsRemoteDown(proxy.PlayerId))
                        continue;
                    // The stand-in's own Health is the host's value from when it was built; the
                    // peer reports its real share.
                    float hp = proxy.RemoteHealthPct / 100f * cb.maxHealth;
                    if (hp < minHp)
                        minHp = hp;
                }
            }

            if (minHp >= 20f)
                return true;

            __instance.attacks[0].disabled = true;
            __instance.attacks[1].disabled = true;
            __instance.attacks[2].disabled = false;
            return false;
        }
    }
}
