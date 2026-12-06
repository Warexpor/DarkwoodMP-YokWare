using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Spectator;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// One death model for host and clients. A death that vanilla would turn into
    /// permadeath (nightmare, or hard on the last life) runs the normal night/day death
    /// instead, so one peer's death never freezes the shared world behind a game-over
    /// screen the others never see. A night party wipe made only of such deaths ends
    /// the run for everyone together (<see cref="PartyWipeOutcome"/>).
    /// </summary>
    internal static class SharedPermadeathDeath
    {
        /// <summary>True while the rewrite re-enters <c>Player.onDeath</c> by reflection.</summary>
        internal static bool Bypass { get; private set; }

        // Set only while synchronously advancing the connected overhaul death body.
        internal static bool AdvancingOverhaulDeath { get; private set; }

        private static int _bodiesRunning;

        /// <summary>
        /// Bumped by <see cref="Reset"/>. A body only decrements the counter of the world it
        /// started in, so a body that outlives a reset cannot eat a later body's count.
        /// </summary>
        private static int _generation;

        private static bool _sceneHooked; // process-scoped: one-time sceneLoaded hook

        /// <summary>A rewritten death body is still respawning this peer.</summary>
        internal static bool BodyRunning => _bodiesRunning > 0;

        /// <summary>
        /// Unity never runs a coroutine's <c>finally</c> when the scene unloads or the game quits
        /// to the menu, so the counter cannot rely on it: drop every in-flight body when a new
        /// world is loaded or the network session stops.
        /// </summary>
        internal static void Install()
        {
            if (_sceneHooked) return;
            _sceneHooked = true;
            SceneManager.sceneLoaded += (scene, mode) =>
            {
                // Additive loads (dream pads) do not kill the player's coroutines.
                if (mode == LoadSceneMode.Single)
                    Reset();
            };
        }

        /// <summary>Forget every in-flight rewritten death body and any pending party-wipe outcome.</summary>
        internal static void Reset()
        {
            ResetBodies();
            PartyWipeOutcome.Reset();
        }

        /// <summary>Forget every in-flight rewritten death body (and put the real difficulty back).</summary>
        internal static void ResetBodies()
        {
            if (_bodiesRunning > 0)
                ModRuntime.LegacyInfo($"[Death] Dropped {_bodiesRunning} in-flight shared death body(ies)");
            _generation++;
            _bodiesRunning = 0;
            Bypass = false;
            ClientPermadeathSaveGuard.Reset();
        }

        /// <summary>The installed game would end the run for this death.</summary>
        internal static bool IsPermadeathEligible(Player player)
        {
            var profile = Core.currentProfile;
            if (profile == null || player == null)
                return false;
            int difficulty = (int)profile.difficulty;
            return InstalledGame.IsNightmare
                ? PermadeathPolicy.IsOverhaulPermadeathDeath(difficulty, player.lifes)
                : PermadeathPolicy.IsPermadeathDeath(difficulty, player.lifes);
        }

        /// <summary>
        /// Returns the death coroutine to use instead of vanilla when this connected
        /// peer's death is permadeath-eligible; null leaves vanilla in place.
        /// </summary>
        internal static IEnumerator TryRewrite(Player player, bool connected)
            => TryRewrite(player, connected, IsPermadeathEligible(player));

        /// <summary>Same, with a precomputed eligibility (shared lives pool rule).</summary>
        internal static IEnumerator TryRewrite(Player player, bool connected, bool eligible)
        {
            if (!connected || !eligible)
                return null;

            ModRuntime.LegacyInfo(
                "[Death] Permadeath — shared respawn instead of local game-over");
            _bodiesRunning++;
            return Run(player, _generation);
        }

        /// <summary>
        /// Run the game's normal respawn body. The overhaul skips just its game-over
        /// branches, since its death effects and respawn also read the difficulty.
        /// </summary>
        private static IEnumerator Run(Player player, int generation)
        {
            bool overhaul = InstalledGame.IsNightmare;
            if (!overhaul)
            {
                var profile = Core.currentProfile;
                ClientPermadeathSaveGuard.Arm(profile.difficulty);
                profile.difficulty = GameProfile.Difficulty.normal;
            }
            Bypass = true;
            IEnumerator inner = null;
            try
            {
                var method = AccessTools.Method(typeof(Player), "onDeath");
                inner = method != null ? method.Invoke(player, null) as IEnumerator : null;
            }
            finally
            {
                Bypass = false;
            }

            try
            {
                if (inner != null)
                {
                    while (Advance(inner, overhaul && generation == _generation))
                        yield return inner.Current;
                }
                // A one-life death by day: vanilla's body got up at home (its death-time skipDay,
                // which puts a night-dead player into spectating, only runs at night). It stays
                // down until morning like a night death; the whole party down ends the run.
                if (generation == _generation && DeathStateTracker.LocalNightDeath
                    && !DeathStateTracker.IsNightDeathWindow() && !DeathStateTracker.PartyWipeDeclared)
                    NightDeathSkipDayPatch.EnterNightDeathSpectator();
            }
            finally
            {
                // Save Prefix also restores; this covers suppress-Save / throw paths so
                // nightmare cannot stay forced to normal across a later Save.
                ClientPermadeathSaveGuard.RestoreIfArmed();
                if (generation == _generation && _bodiesRunning > 0)
                    _bodiesRunning--;
            }
        }

        private static bool Advance(IEnumerator inner, bool overhaul)
        {
            if (!overhaul)
                return inner.MoveNext();

            bool previous = AdvancingOverhaulDeath;
            AdvancingOverhaulDeath = true;
            try
            {
                return inner.MoveNext();
            }
            finally
            {
                AdvancingOverhaulDeath = previous;
            }
        }
    }

    /// <summary>The overhaul marks a last-life profile dead two frames after Player.die.
    /// Shared deaths defer that decision to the party-wipe outcome, including in the save index.</summary>
    [HarmonyPatch(typeof(Player), "<die>b__0_3")]
    internal static class NightmareSharedDeathSavePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(Player __instance)
        {
            GameProfile profile = Core.currentProfile;
            if (__instance != Player.Instance || profile == null || __instance.lifes > 0
                || (int)profile.difficulty < 10 || __instance.inEpilogue
                || SeparateDream.LocalActive || FinalDreamsceneManager.IsActive)
                return true;

            LanNetworkManager net = ModRuntime.Network;
            bool shared = net?.Role == NetworkRole.Client
                || (net?.Role == NetworkRole.Host && net.RemotePlayerCount > 0)
                || DeathStateTracker.LocalNightDeath || DeathStateTracker.PartyWipeDeclared;
            if (shared)
                ModRuntime.LegacyInfo("[Death] Reoccurring Nightmare keeps the profile active for a shared last-life death");
            return !shared;
        }
    }

    [HarmonyPatch]
    internal static class NightmareSharedDeathPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static MethodBase TargetMethod()
            => AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(Player), "onDeath"));

        private static bool SkipGameOver() => SharedPermadeathDeath.AdvancingOverhaulDeath;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var profile = AccessTools.Field(typeof(Core), nameof(Core.currentProfile));
            var difficulty = AccessTools.Field(typeof(GameProfile), nameof(GameProfile.difficulty));
            var lives = AccessTools.Field(typeof(Player), nameof(Player.lifes));
            var gameOver = AccessTools.Method(typeof(UI), nameof(UI.PreparePermadeathVideo));
            int firstGameOver = code.FindIndex(op => op.Calls(gameOver));
            int lastGameOver = code.FindLastIndex(op => op.Calls(gameOver));
            int difficultyCheck = firstGameOver > 0
                ? code.FindLastIndex(firstGameOver - 1, op => op.LoadsField(difficulty)) : -1;
            int livesCheck = firstGameOver >= 0 && firstGameOver < lastGameOver
                ? code.FindIndex(firstGameOver + 1, lastGameOver - firstGameOver - 1, op => op.LoadsField(lives)) : -1;

            if (difficultyCheck < 1 || !code[difficultyCheck - 1].LoadsField(profile)
                || livesCheck < 0 || !code[livesCheck + 1].LoadsConstant(0)
                || (code[livesCheck + 2].opcode != OpCodes.Bgt && code[livesCheck + 2].opcode != OpCodes.Bgt_S)
                || !(code[livesCheck + 2].operand is Label ordinaryDeath))
            {
                throw new InvalidOperationException("Reoccurring Nightmare shared death branches did not match v1.1g.");
            }

            int start = difficultyCheck - 1;
            var shouldSkip = new CodeInstruction(OpCodes.Call,
                AccessTools.Method(typeof(NightmareSharedDeathPatch), nameof(SkipGameOver)));
            shouldSkip.labels.AddRange(code[start].labels);
            code[start].labels.Clear();
            code.Insert(start, shouldSkip);
            code.Insert(start + 1, new CodeInstruction(OpCodes.Brtrue, ordinaryDeath));
            return code;
        }
    }

    /// <summary>
    /// Every peer was night-dead on a permadeath difficulty: run the real vanilla
    /// permadeath screen here once the peer's own shared death has finished. The host
    /// declares it (<see cref="NightDeathStateMessage.PartyWipe"/>) and runs it too;
    /// "start over" is the existing host-coordinated chapter reload.
    /// </summary>
    internal static class PartyWipeOutcome
    {
        /// <summary>Longest wait for this peer's own shared death body before the outcome runs anyway.</summary>
        private const float BodyWaitTimeoutSec = 30f;

        private static bool _running;

        /// <summary>True while the party-wipe outcome coroutine is active on this peer.</summary>
        internal static bool IsRunning => _running;

        /// <summary>Its coroutine died with the world (scene unload / quit to menu); allow a new one.</summary>
        internal static void Reset()
        {
            _running = false;
            DeathStateTracker.ClearPartyWipeDeclared();
        }

        /// <returns>True when the outcome coroutine was started; false when one is already
        /// running or there is no local player yet. Callers that raised a declaration flag
        /// (<see cref="DeathStateTracker.PartyWipeDeclared"/>) must withdraw it on false.</returns>
        internal static bool Begin(string reason)
        {
            if (_running)
                return false;
            Player player = Player.Instance;
            if (player == null)
                return false;
            _running = true;
            MarkNightmareOutcome();
            ModRuntime.LegacyInfo($"[Death] Party wipe outcome ({reason})");
            player.StartCoroutine(Run());
            return true;
        }

        private static void MarkNightmareOutcome()
        {
            GameProfile profile = Core.currentProfile;
            if (!InstalledGame.IsNightmare || profile == null
                || profile.difficulty < GameProfile.Difficulty.hard)
                return;
            // Native RN offers a chapter checkpoint on Hardcore in Chapter 2 only.
            bool canRestartChapter = profile.chapter > 1 && profile.difficulty != GameProfile.Difficulty.nightmare;
            profile.dead = !canRestartChapter;
            try { Singleton<SaveManager>.Instance?.saveGameProfiles(); }
            catch (Exception ex)
            {
                DWMPHorde.Logging.ModLog.Error(DWMPHorde.Logging.LogCat.Save,
                    "[Nightmare] could not persist the party wipe", ex);
            }
        }

        private static IEnumerator Run()
        {
            try
            {
                // Let this peer's own shared death (respawn, save) finish first.
                // Bounded: a body whose coroutine was killed without its finally must not
                // hold the party-wipe outcome (and PartyWipeDeclared) forever.
                float waitStart = Time.unscaledTime;
                while (SharedPermadeathDeath.BodyRunning)
                {
                    if (Time.unscaledTime - waitStart > BodyWaitTimeoutSec)
                    {
                        ModRuntime.LegacyInfo(
                            $"[Death] Party wipe outcome: shared death body still flagged running after {BodyWaitTimeoutSec}s — continuing");
                        SharedPermadeathDeath.ResetBodies();
                        break;
                    }
                    yield return null;
                }

                var spec = SpectatorModeController.Instance;
                if (spec != null && spec.IsSpectating)
                    spec.ExitAndRespawn();
                DeathStateTracker.Reset();

                UI ui = Singleton<UI>.Instance;
                if (ui == null)
                    yield break;
                yield return ui.StartCoroutine(ui.PreparePermadeathVideo());
            }
            finally
            {
                _running = false;
                // DeathStateTracker.Reset() above normally clears it; an early exit must too.
                DeathStateTracker.ClearPartyWipeDeclared();
            }
        }
    }
}
