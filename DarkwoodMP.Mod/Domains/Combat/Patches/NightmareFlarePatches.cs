using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    internal static class NightmareFlareEffects
    {
        internal const float AnimationRate = 0.75f;

        private sealed class Exposure
        {
            internal readonly Dictionary<Character, float> Speeds = new Dictionary<Character, float>();
            internal readonly Dictionary<tk2dSpriteAnimator, Character> Animators = new Dictionary<tk2dSpriteAnimator, Character>();

            internal void Clear()
            {
                Speeds.Clear();
                Animators.Clear();
            }
        }

        private static Exposure _active = new Exposure(); // reset-in: Reset
        private static Exposure _pending = new Exposure(); // reset-in: Reset
        private static Collider[] _hits = new Collider[64]; // process-scoped: scratch, cleared after a query
        private static ConditionalWeakTable<tk2dSpriteAnimator, object> _replicaAnimators = new(); // reset-in: Reset

        private static readonly MethodInfo NativeOverlapMethod = AccessTools.Method(typeof(Physics),
            nameof(Physics.OverlapSphere), new[] { typeof(Vector3), typeof(float) });
        private static readonly Func<Vector3, float, Collider[]> NativeOverlap =
            AccessTools.MethodDelegate<Func<Vector3, float, Collider[]>>(NativeOverlapMethod);

        internal static void Reset()
        {
            _active.Clear();
            _pending.Clear();
            _replicaAnimators = new ConditionalWeakTable<tk2dSpriteAnimator, object>();
        }

        // Flare.Update runs once per flare. Publish their combined coverage for the next movement tick.
        internal static void CommitFrame()
        {
            if (_active.Speeds.Count == 0 && _pending.Speeds.Count == 0)
                return;
            Exposure previous = _active;
            _active = _pending;
            _pending = previous;
            _pending.Clear();
        }

        private static bool IsShared(Vector3 position)
            => !PersonalPads.Contains(position) && (ClientWorldHelper.IsClient || NetGuard.Host(out _));

        private static Collider[] CollectNearby(Vector3 position, float radius)
        {
            if (!IsShared(position))
                return NativeOverlap(position, radius);
            if (ClientWorldHelper.IsClient)
                return Array.Empty<Collider>();

            int count = Physics.OverlapSphereNonAlloc(position, radius, _hits);
            while (count == _hits.Length)
            {
                _hits = new Collider[_hits.Length * 2];
                count = Physics.OverlapSphereNonAlloc(position, radius, _hits);
            }
            bool harderThanNormal = Core.currentProfile?.difficulty > GameProfile.Difficulty.normal;
            for (int i = 0; i < count; i++)
            {
                Collider hit = _hits[i];
                if (hit == null || !hit.TryGetComponent(out Character character)
                    || character.Health <= 0f || PersonalPads.Contains(character.transform)
                    || (character.faction != Faction.mutant && character.faction != Faction.villagerPsycho))
                    continue;
                _pending.Speeds[character] = character.dieOnContactWithTarget && harderThanNormal ? 0.9f : 0.7f;
                if (character.animator != null)
                    _pending.Animators[character.animator] = character;
            }
            Array.Clear(_hits, 0, count);
            return Array.Empty<Collider>();
        }

        // Shared slowdowns end when the last light stops reaching the creature.
        private static Collider[] NativeRecoveryOnly(Vector3 position, float radius)
            => IsShared(position) ? Array.Empty<Collider>() : NativeOverlap(position, radius);

        internal static float MovementModifier(Character character)
            => _active.Speeds.TryGetValue(character, out float cap) && character.Health > 0f
                ? Mathf.Min(character.speedModifier, cap) : character.speedModifier;

        internal static bool AnimationSlowed(Character creature, tk2dSpriteAnimator animator)
            => animator != null && _active.Animators.ContainsKey(animator)
                && creature.Health > 0f && creature.currentAttack == null;

        internal static void SetReplicaAnimation(tk2dSpriteAnimator animator, bool slowed)
        {
            if (!InstalledGame.NightmareCoopEnabled || animator == null)
                return;
            if (slowed)
                _replicaAnimators.GetOrCreateValue(animator);
            else
                _replicaAnimators.Remove(animator);
        }

        [HarmonyPatch]
        private static class FlareQueries
        {
            private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Flare), nameof(Flare.Update));
                yield return AccessTools.Method(typeof(Flare), "waitToDie");
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            {
                var code = new List<CodeInstruction>(instructions);
                bool updating = original.Name == nameof(Flare.Update);
                int matches = 0;
                foreach (CodeInstruction op in code)
                {
                    if (!op.Calls(NativeOverlapMethod))
                        continue;
                    bool collect = updating && matches == 0;
                    op.operand = AccessTools.Method(typeof(NightmareFlareEffects),
                        collect ? nameof(CollectNearby) : nameof(NativeRecoveryOnly));
                    matches++;
                }
                if (matches != (updating ? 2 : 1))
                    throw new InvalidOperationException("Reoccurring Nightmare flare overlap queries changed.");
                return code;
            }
        }

        [HarmonyPatch]
        private static class CreatureMovement
        {
            private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Character), nameof(Character.Update));
                yield return AccessTools.Method(typeof(Character), nameof(Character.getMoveSpeed));
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var code = new List<CodeInstruction>(instructions);
                var speed = AccessTools.Field(typeof(CharBase), nameof(CharBase.speedModifier));
                var modifier = AccessTools.Method(typeof(NightmareFlareEffects), nameof(MovementModifier));
                int matches = 0;
                foreach (CodeInstruction op in code)
                {
                    if (!op.LoadsField(speed))
                        continue;
                    op.opcode = OpCodes.Call;
                    op.operand = modifier;
                    matches++;
                }
                if (matches != 1)
                    throw new InvalidOperationException("Reoccurring Nightmare creature movement speed read changed.");
                return code;
            }
        }

        [HarmonyPatch(typeof(tk2dSpriteAnimator), nameof(tk2dSpriteAnimator.UpdateAnimation), typeof(float))]
        private static class CreatureAnimation
        {
            private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

            private static void Prefix(tk2dSpriteAnimator __instance, ref float __0)
            {
                if (ClientWorldHelper.IsClient)
                {
                    if (_replicaAnimators.TryGetValue(__instance, out _))
                        __0 *= AnimationRate;
                }
                else if (_active.Animators.TryGetValue(__instance, out Character creature)
                    && creature != null && creature.Health > 0f && creature.currentAttack == null)
                    __0 *= AnimationRate;
            }
        }
    }
}
