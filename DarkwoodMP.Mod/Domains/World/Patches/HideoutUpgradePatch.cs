using DWMPHorde.Logging;
using DWMPHorde.Networking;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// The hideout oven (vanilla <c>ExperienceMachine</c>) is lit or put out. Only a real change
    /// of <c>isOn</c> outside a load is sent: vanilla <c>Start</c> calls <c>disable()</c> on every
    /// unlit oven and <c>enable()</c> in story scenes, and sending those made a peer's world load
    /// put out the oven the party had lit (and with it the hideout's shadow ward).
    /// </summary>
    internal static class HideoutOvenSync
    {
        internal static bool ShouldSend(bool wasOn, ExperienceMachine oven)
        {
            if (oven == null || oven.isOn == wasOn)
                return false;
            if (ModRuntime.Network == null || !ModRuntime.Network.IsConnected)
                return false;
            if (LanNetworkManager.IsApplyingRemoteState || Core.loadingGame)
                return false;
            var ol = Singleton<OutsideLocations>.Instance;
            return ol == null || !ol.loading;
        }

        internal static void Send(ExperienceMachine oven)
        {
            Vector3 p = oven.transform.position;
            Vector3 key = new Vector3(
                Mathf.Round(p.x * 10f) / 10f,
                Mathf.Round(p.y * 10f) / 10f,
                Mathf.Round(p.z * 10f) / 10f);
            ModRuntime.Network.SendHideoutUpgrade(new HideoutUpgradeMessage
            {
                PosX = key.x,
                PosY = key.y,
                PosZ = key.z,
                IsOn = oven.isOn
            });
            ModRuntime.LegacyInfo($"[HideoutUpgrade] {(oven.isOn ? "enable" : "disable")} at {key}");
        }
    }

    /// <summary>
    /// Each player's home is their own lit oven (vanilla <c>Player.experienceMachine</c>, also the
    /// respawn home). Vanilla puts out your previous oven when you move home, and that took the
    /// home (and the shadow ward) away from whoever else still lived there. An oven now goes out
    /// only when nobody calls it home any more. Homes travel with each player's effect sync.
    /// </summary>
    internal static class OvenHomes
    {
        private const float SameOvenSq = 1f;

        /// <summary>
        /// The local player's lit home oven is out (the host's world save, which holds the host's
        /// home): light it again next frame, outside any apply scope, so peers hear it. Only for a
        /// home this player already lit: an oven never examined stays unlit, as in vanilla.
        /// </summary>
        internal static void RelightOwnHomeNextFrame()
        {
            var ctrl = Singleton<Controller>.Instance;
            if (ctrl == null)
                return;
            ctrl.waitFramesAndRun(() =>
            {
                Player p = Player.Instance;
                ExperienceMachine home = p != null ? p.experienceMachine : null;
                if (home != null && !home.isOn)
                    home.enable();
            }, 1);
        }

        /// <summary>
        /// A peer moved home from <paramref name="from"/> to <paramref name="to"/>. A player who
        /// lived in the oven it moved out of moves with it: the party had one home, and the one
        /// who never talked to the new oven woke up after a night death alone in the old hideout.
        /// A player living elsewhere keeps its own home, and so does one standing in this home
        /// when the party leaves it (the party split; see <see cref="FollowNow"/>). Runs next frame, outside the apply scope,
        /// so an old oven nobody lives in any more goes out on every peer.
        /// </summary>
        private static bool _movedHome; // reset-in: ConsumeMovedHome (read on the next effect send)
        private static bool _following; // process-scoped: call-scoped, a follow is not a move of its own

        /// <summary>
        /// The local player moved home itself (vanilla setExperienceMachine from a live home). Its
        /// new home follows the party like any other (a stay is kept only for the home it left).
        /// A load putting the save's home back is not a move.
        /// </summary>
        internal static void NoteLocalMove()
        {
            if (_following || Core.loadingGame)
                return;
            _movedHome = true;
            PartyHomeMoves.ChooseHome(null);
        }

        internal static bool ConsumeMovedHome()
        {
            bool moved = _movedHome;
            _movedHome = false;
            return moved;
        }

        internal static void FollowPeerMove(Vector3 from, Vector3 to, bool moverInStory)
        {
            if (moverInStory || Sync.PersonalPrologue.LocalInPrologue)
                return;
            if (!LivesAt(Player.Instance, from))
                return;
            var ctrl = Singleton<Controller>.Instance;
            if (ctrl == null)
                return;
            ctrl.waitFramesAndRun(() => FollowNow(Player.Instance, from, to, "party moved home", mayStay: true), 1);
        }

        /// <summary>
        /// The local player, living at <paramref name="from"/>, moves home to the oven at
        /// <paramref name="to"/> (not a move of its own). False when no oven stands there.
        /// With <paramref name="mayStay"/> (a move happening now), a player standing in its own
        /// home hideout at that moment stays there and keeps it from then on: the party split. A
        /// player away from home (with the mover, out in the world) goes along, as the leader of
        /// an earlier move does. A catch-up (the player was not here for the move) never stays:
        /// a new character wakes in the world's first hideout, its home, and must still follow.
        /// </summary>
        internal static bool FollowNow(Player p, Vector3 from, Vector3 to, string why, bool mayStay)
        {
            if (!LivesAt(p, from))
                return true;
            if (PartyHomeMoves.IsChosenHome(from))
            {
                ModLog.Event(LogCat.World, "[HideoutUpgrade] " + why + " — staying: this player kept its home at " + from);
                return true;
            }
            if (mayStay && StandsInHome(p))
            {
                PartyHomeMoves.ChooseHome(from);
                ModLog.Event(LogCat.World, "[HideoutUpgrade] " + why + " — staying: this player is home at " + from + " (the party split)");
                return true;
            }
            ExperienceMachine next = Sync.WorldQueryHelper.FindNearest<ExperienceMachine>(to, 2f);
            if (next == null || next == p.experienceMachine)
            {
                ModRuntime.Log?.LogWarning("[HideoutUpgrade] " + why + " but no oven found at " + to);
                return false;
            }
            _following = true;
            try { p.setExperienceMachine(next, doEnable: true); }
            finally { _following = false; }
            PartyHomeMoves.ChooseHome(null);
            ModLog.Event(LogCat.World, "[HideoutUpgrade] " + why + " — following to " + next.transform.position);
            return true;
        }

        /// <summary>
        /// Walking into a hideout whose oven is lit makes it this player's home (and respawn
        /// point). Lighting an oven, or cooking at one, used to be the only way, so a player who
        /// spent the day in a friend's hideout still woke up in its old one after a death. The
        /// oven it lived at stays lit: a player visiting must find its own home lit when it comes
        /// back. Not a party move (nobody follows, as each player attaches by walking in), not
        /// from dusk to morning (the night is set up around the homes), not while down. A hideout
        /// the party moved out of becomes this player's own choice, so the recorded move does not
        /// take it away again. An unlit oven still needs its talk, as in vanilla.
        /// </summary>
        internal static bool TryAttachOnEntry(Player p)
        {
            ExperienceMachine home = p != null ? p.experienceMachine : null;
            Location here = p != null && p.whereAmI != null ? p.whereAmI.bigLocation : null;
            if (home == null || here == null || home.transform.GetLocation() == here)
                return false;
            Controller ctrl = Singleton<Controller>.Instance;
            if (ctrl == null || !Core.isDay() || (float)ctrl.CurrentTime > ctrl.nightTime - 50f)
                return false;
            if (DeathStateTracker.LocalDown)
                return false;
            ExperienceMachine oven = null;
            foreach (ExperienceMachine em in Sync.WorldQueryHelper.GetCachedSceneComponents<ExperienceMachine>())
            {
                if (em != null && em.isOn && em.gameObject.activeInHierarchy && em.transform.GetLocation() == here)
                {
                    oven = em;
                    break;
                }
            }
            if (oven == null)
                return false;
            // enable() on a lit oven only makes it the home: nothing is sent, the old oven stays lit
            // (setExperienceMachine would put it out and count as a party move).
            oven.enable();
            Vector3 to = oven.transform.position;
            PartyHomeMoves.ChooseHome(PartyHomeMoves.TryResolve(to, out _) ? to : (Vector3?)null);
            ModLog.Event(LogCat.World, "[HideoutUpgrade] entered a lit hideout — home is now the oven at " + to);
            return true;
        }

        /// <summary>The player stands in the hideout of its own home oven.</summary>
        private static bool StandsInHome(Player p)
        {
            Location home = p.experienceMachine != null ? p.experienceMachine.transform.GetLocation() : null;
            Location here = p.whereAmI != null ? p.whereAmI.bigLocation : null;
            return home != null && here != null && here == home;
        }

        private static bool LivesAt(Player p, Vector3 oven)
            => p != null && p.experienceMachine != null
                && (p.experienceMachine.transform.position - oven).sqrMagnitude <= SameOvenSq;

        /// <summary>Another player (not <paramref name="exceptPlayerId"/>) has this oven as home.</summary>
        internal static bool IsOtherPlayersHome(ExperienceMachine oven, int exceptPlayerId)
        {
            var net = ModRuntime.Network as LanNetworkManager;
            if (oven == null || net == null || !net.IsConnected)
                return false;
            Vector3 p = oven.transform.position;
            foreach (var proxy in net.GetAllProxies())
            {
                if (proxy == null || proxy.PlayerId == exceptPlayerId || !proxy.RemoteHomeOven.HasValue)
                    continue;
                if ((proxy.RemoteHomeOven.Value - p).sqrMagnitude <= SameOvenSq)
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// The local player moved from a home it had to another oven (the oven talk). A first home
    /// (fresh character, prologue) is not a move. Tells <see cref="OvenHomes"/> so the next
    /// effect sync says so and the players who lived in the old hideout follow.
    /// </summary>
    [HarmonyPatch(typeof(Player), nameof(Player.setExperienceMachine))]
    public static class OvenMoveHomeNotePatch
    {
        // First: OvenMoveHomePatch's prefix may skip the original, and the home it held must be read before.
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Player __instance, out ExperienceMachine __state)
            => __state = __instance != null ? __instance.experienceMachine : null;

        private static void Postfix(Player __instance, ExperienceMachine __state)
        {
            if (__instance == null || __instance != Player.Instance || __state == null)
                return;
            if (__instance.experienceMachine != null && __instance.experienceMachine != __state)
                OvenHomes.NoteLocalMove();
        }
    }

    /// <summary>Moving home keeps the old oven lit while another player lives there.</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.setExperienceMachine))]
    public static class OvenMoveHomePatch
    {
        private static bool Prefix(Player __instance, ExperienceMachine machine, bool doEnable)
        {
            if (machine == null || __instance.experienceMachine == null || __instance.experienceMachine == machine)
                return true;
            if (!OvenHomes.IsOtherPlayersHome(__instance.experienceMachine, exceptPlayerId: -1))
                return true;
            ModRuntime.LegacyInfo("[HideoutUpgrade] moving home — old oven stays lit (another player's home)");
            if (doEnable)
                machine.enable();
            else
                machine.setAsDefaultExpMachine();
            return false;
        }
    }

    /// <summary>
    /// Lighting an oven unlocks its hideout for the porter (<c>player_unlockedHideout_2/3</c>, set
    /// in <c>enable()</c>). A client lights it itself when its dialogue closes, and that close runs
    /// inside the last board, where shared flags wait for the host's replay of the board. The host
    /// does not replay the lighting (it is the speaker's own move; the host lights its copy from
    /// the oven message, a remote apply that does not fan flags out), so the speaker never got the
    /// unlock: desync check "player_unlockedHideout_3: host=1 client=none". The speaker's own
    /// lighting writes it, and its flag sync carries it to the others.
    /// </summary>
    [HarmonyPatch(typeof(ExperienceMachine), "enable")]
    public static class OvenEnableWritesUnlockPatch
    {
        private static void Prefix(out int __state) => __state = Sync.DialogClientWorldDefer.Suspend();

        private static void Finalizer(int __state) => Sync.DialogClientWorldDefer.Resume(__state);
    }

    [HarmonyPatch(typeof(ExperienceMachine), "enable")]
    public static class HideoutUpgradeEnablePatch
    {
        private static void Prefix(ExperienceMachine __instance, out bool __state)
        {
            __state = __instance != null && __instance.isOn;
        }

        private static void Postfix(ExperienceMachine __instance, bool __state)
        {
            if (ModRuntime.Network == null || !ModRuntime.Network.IsConnected)
                return;

            // A peer's lit oven hums here too, as a lit oven does in vanilla.
            if (LanNetworkManager.IsApplyingRemoteState)
                return;

            if (HideoutOvenSync.ShouldSend(__state, __instance))
                HideoutOvenSync.Send(__instance);
        }
    }

    [HarmonyPatch(typeof(ExperienceMachine), "disable")]
    public static class HideoutUpgradeDisablePatch
    {
        private static void Prefix(ExperienceMachine __instance, out bool __state)
        {
            __state = __instance != null && __instance.isOn;
        }

        private static void Postfix(ExperienceMachine __instance, bool __state)
        {
            if (HideoutOvenSync.ShouldSend(__state, __instance))
                HideoutOvenSync.Send(__instance);
        }
    }

    /// <summary>
    /// Keeps the oven (LevelingMenu) inventory layout aligned across repeated opens without
    /// clobbering ScaleToResolution on non-1080p screens, blocks oven opens during dream entry,
    /// and cleanly tears down LevelingMenu + SkillsMenu when another player starts a level dream.
    /// </summary>
    internal static class LevelingMenuLayoutStabilizer
    {
        private static readonly System.Reflection.FieldInfo BgTopField =
            AccessTools.Field(typeof(LevelingMenu), "backgroundTop");
        private static readonly System.Reflection.FieldInfo BgBottomField =
            AccessTools.Field(typeof(LevelingMenu), "backgroundBottom");
        private static readonly System.Reflection.FieldInfo SyringeField =
            AccessTools.Field(typeof(LevelingMenu), "syringe");
        private static readonly System.Reflection.FieldInfo CookingAoField =
            AccessTools.Field(typeof(LevelingMenu), "cookingAO");

        internal static bool BeforeShow(LevelingMenu menu)
        {
            if (Core.EnteringDream || Sync.DreamSyncManager.IsDreamActive)
            {
                ModLog.Warn(LogCat.World, "[Oven] LevelingMenu.show refused: "
                    + FormatOvenState(null, "dream_active"));
                return false;
            }
            Player p = Player.Instance;
            if (p != null && p.Inventory != null && p.Inventory.open)
                p.closeInventory();
            return true;
        }

        internal static bool AllowTweenedOpen()
        {
            if (Core.EnteringDream || Sync.DreamSyncManager.IsDreamActive)
            {
                ModLog.Warn(LogCat.World, "[Oven] LevelingMenu.onTweenedBlackScreenTop refused: "
                    + FormatOvenState(null, "dream_active"));
                return false;
            }
            Player p = Player.Instance;
            if (p == null || !p.inLevelingMenu)
            {
                ModLog.Warn(LogCat.World, "[Oven] LevelingMenu.onTweenedBlackScreenTop refused: "
                    + FormatOvenState(null, p == null ? "no_player" : "not_in_leveling_menu"));
                return false;
            }
            return true;
        }

        internal static void AfterPositionInventory(LevelingMenu menu)
        {
            if (menu == null)
                return;
            Controller ctrl = Singleton<Controller>.Instance;
            if (ctrl == null)
                return;
            ctrl.waitFramesAndRun(() =>
            {
                if (menu == null || !menu.gameObject.activeInHierarchy)
                    return;
                Player p = Player.Instance;
                if (p == null || !p.inLevelingMenu)
                    return;
                ReapplyPositionMe(p.Hotbar?.thisUI);
                ReapplyPositionMe(p.Inventory?.thisUI);
                if (menu.InventoryBackground != null)
                    ReapplyPositionMe(menu.InventoryBackground.gameObject);
            }, 1);
        }

        /// <summary>
        /// Immediately closes an open SkillsMenu and/or LevelingMenu when a peer starts a dream.
        /// Rolls back an unconfirmed skill-tier open (currentLevel / SkillPoints) so the player
        /// keeps their pending upgrade after the dream, and restores Hotbar + CamMain immediately
        /// instead of leaving delayed disableGO/onTweenedBlackScreenTop callbacks racing the dream.
        /// </summary>
        internal static void ForceCloseForDreamEntry() => ForceClose("peer dream entry");

        /// <summary>
        /// Local death cleanup: vanilla Player.die/resetState clears Player.inDialogue and
        /// Player.inLevelingMenu without closing DialogueWindow or LevelingMenu, leaving
        /// NpcDialogueLock leases renewing every 30s and LevelingMenu state dirty.
        /// </summary>
        internal static void CleanupOnLocalDeath(LanNetworkManager net)
        {
            try
            {
                var dw = Singleton<UI>.Instance?.dialogueWindow;
                if (dw != null && (dw.opened || dw.npc != null))
                {
                    dw.tweening = false;
                    dw.close();
                }
            }
            catch (System.Exception ex) { ModLog.Swallowed(ex); }

            if (net != null && net.LocalPlayerId > 0)
            {
                if (net.Role == NetworkRole.Host)
                {
                    Sync.DialogMirror.HostPeerLeft(net, net.LocalPlayerId);
                    var deadTalks = Sync.NpcDialogueLock.HostReleaseAllForPlayer(net, net.LocalPlayerId, "death");
                    for (int i = 0; i < deadTalks.Count; i++)
                    {
                        net.DialogOutcomeApplyHandlers?.RushWorldOnlyDrainForRelease(deadTalks[i], net.LocalPlayerId);
                        net.DialogOutcomeCloseHandlers?.HostFireNpcCloseDialogue(deadTalks[i]);
                    }
                }
                else
                {
                    Sync.NpcDialogueLock.ReleaseAllForPlayer(net.LocalPlayerId);
                }
            }

            ForceClose("player death");
        }

        internal static void ForceClose(string reason)
        {
            Player p = Player.Instance;
            UI ui = Singleton<UI>.Instance;
            if (p == null || ui == null)
                return;

            SkillsMenu sm = Singleton<SkillsMenu>.Instance;
            if (sm != null && sm.opened)
            {
                sm.opened = false;
                if (p.currentLevel > 0)
                    p.currentLevel--;
                if (p.skills != null && p.skills.SkillPoints > 0)
                    p.skills.SkillPoints--;
                try { sm.skillPopup?.close(); }
                catch (System.Exception ex) { ModLog.Swallowed(ex); }
                if (sm.thisUI != null)
                    sm.thisUI.SetActive(false);
                ModLog.Event(LogCat.World, "[Leveling] closed SkillsMenu for " + reason + " (pending upgrade preserved)");
            }

            LevelingMenu lm = ui.LevelingMenu;
            if (lm != null && (lm.gameObject.activeInHierarchy || p.inLevelingMenu || lm.tweening || lm.openedAndTweened))
            {
                lm.StopAllCoroutines();
                lm.wantToLevel = false;
                lm.openedAndTweened = false;
                lm.tweening = false;
                p.inLevelingMenu = false;

                DestroyFieldGo(BgTopField, lm);
                DestroyFieldGo(BgBottomField, lm);
                DestroyFieldGo(SyringeField, lm);
                if (CookingAoField != null)
                {
                    var ao = CookingAoField.GetValue(lm) as AudioObject;
                    if (ao != null)
                    {
                        try { ao.Stop(); }
                        catch (System.Exception ex) { ModLog.Swallowed(ex); }
                        CookingAoField.SetValue(lm, null);
                    }
                }

                if (lm.InventoryBackground != null)
                    lm.InventoryBackground.gameObject.SetActive(false);
                if (Singleton<CamMain>.Instance != null)
                    Singleton<CamMain>.Instance.gameObject.SetActive(true);
                if (p.Inventory != null && p.Inventory.open)
                    p.Inventory.hide();
                if (p.Hotbar != null && p.Hotbar.thisUI != null)
                {
                    Transform ht = p.Hotbar.thisUI.transform;
                    ht.localPosition = new Vector3(ht.localPosition.x, 0f, ht.localPosition.z);
                    PositionMe pm = p.Hotbar.thisUI.GetComponent<PositionMe>();
                    if (pm != null)
                    {
                        pm.offset = new Vector2(p.Hotbar.position.x, p.Hotbar.position.z);
                        pm.init();
                    }
                    p.Hotbar.refresh();
                }
                lm.gameObject.SetActive(false);
                PauseSuppression.ReleaseLevelingHold();
                ModLog.Event(LogCat.World, "[Leveling] closed LevelingMenu for " + reason);
            }
        }

        internal static string FormatOvenState(ExperienceMachine oven, string reason)
        {
            Player p = Player.Instance;
            Controller ctrl = Singleton<Controller>.Instance;
            NPC npc = oven != null ? oven.GetComponent<NPC>() : null;
            int lockOwner = npc != null ? Sync.NpcDialogueLock.GetOwner(Sync.NpcRef.Of(npc)) : -1;
            return "reason=" + reason
                + " ovenOn=" + (oven != null && oven.isOn)
                + " isDay=" + Core.isDay()
                + " hardNight=" + (ctrl != null && ctrl.isHardNight)
                + " time=" + (ctrl != null ? ctrl.CurrentTime : -1)
                + " canCook=" + (p != null && p.canCook())
                + " alive=" + (p != null && p.alive)
                + " inDlg=" + (p != null && p.inDialogue)
                + " inLvl=" + (p != null && p.inLevelingMenu)
                + " inShop=" + (p != null && p.inShop)
                + " act=" + (p != null && p.performingAction)
                + " immob=" + (p != null && p.immobilised)
                + " forbid=" + Core.forbidInputs
                + " uiLock=" + UiInputLock.IsHeld
                + " dream=" + (Core.EnteringDream || Sync.DreamSyncManager.IsDreamActive)
                + " wantsTalk=" + (npc != null && npc.wantsToTalk)
                + " lockOwner=" + lockOwner;
        }

        private static void DestroyFieldGo(System.Reflection.FieldInfo field, LevelingMenu lm)
        {
            if (field == null)
                return;
            var go = field.GetValue(lm) as GameObject;
            if (go != null)
            {
                UnityEngine.Object.Destroy(go);
                field.SetValue(lm, null);
            }
        }

        private static void ReapplyPositionMe(GameObject go)
        {
            if (go == null)
                return;
            PositionMe pm = go.GetComponent<PositionMe>();
            if (pm != null)
                pm.init();
        }
    }

    [HarmonyPatch(typeof(LevelingMenu), "show")]
    public static class LevelingMenuShowLayoutPatch
    {
        private static bool Prefix(LevelingMenu __instance)
            => LevelingMenuLayoutStabilizer.BeforeShow(__instance);
    }

    [HarmonyPatch(typeof(LevelingMenu), "onTweenedBlackScreenTop")]
    public static class LevelingMenuTweenedOpenGuardPatch
    {
        private static bool Prefix()
            => LevelingMenuLayoutStabilizer.AllowTweenedOpen();
    }

    [HarmonyPatch(typeof(LevelingMenu), "positionInventory")]
    public static class LevelingMenuPositionInventoryPatch
    {
        private static void Postfix(LevelingMenu __instance)
            => LevelingMenuLayoutStabilizer.AfterPositionInventory(__instance);
    }

    [HarmonyPatch(typeof(ExperienceMachine), nameof(ExperienceMachine.tryToCook))]
    internal static class OvenTryToCookDiagPatch
    {
        private static void Prefix(ExperienceMachine __instance)
        {
            if (__instance == null)
                return;
            if (!__instance.isOn)
            {
                ModLog.Warn(LogCat.World, "[Oven] tryToCook refused: "
                    + LevelingMenuLayoutStabilizer.FormatOvenState(__instance, "oven_off"));
                return;
            }
            Player p = Player.Instance;
            if (p == null || !p.canCook())
            {
                ModLog.Warn(LogCat.World, "[Oven] tryToCook refused: "
                    + LevelingMenuLayoutStabilizer.FormatOvenState(__instance, p == null ? "no_player" : "cannot_cook"));
            }
        }
    }

    [HarmonyPatch(typeof(ExperienceMachine), nameof(ExperienceMachine.tryToTalk))]
    internal static class OvenTryToTalkDiagPatch
    {
        private static void Prefix(ExperienceMachine __instance)
        {
            if (__instance == null)
                return;
            NPC npc = __instance.GetComponent<NPC>();
            if (npc == null || npc.characterDialogue == null || !npc.wantsToTalk)
            {
                ModLog.Warn(LogCat.World, "[Oven] tryToTalk refused: "
                    + LevelingMenuLayoutStabilizer.FormatOvenState(__instance,
                        npc == null ? "no_npc" : npc.characterDialogue == null ? "no_dialogue" : "does_not_want_to_talk"));
            }
        }
    }
}
