using DWMPHorde;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Sync;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>Weather / clock / after-night time sync composed for 0.8.</summary>
    internal sealed class WorldWeatherTimeNetHandlers
    {
        private readonly LanNetworkManager _net;
        private Controller _clockController;
        private int _nightmareDeathBeforeMorning = -1;
        private int _nightmareLastMorning = -1;

        internal WorldWeatherTimeNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new System.ArgumentNullException(nameof(net));
        }

        internal void SendWeatherSync() => SendWeatherSyncTo(-1);

        internal void SendWeatherSyncWithStrike(byte strike) => SendWeatherSyncTo(-1, strike);

        /// <summary>Send weather to one client (targetPlayerId &gt; 0) or all (targetPlayerId &lt;= 0).</summary>
        internal void SendWeatherSyncTo(int targetPlayerId) => SendWeatherSyncTo(targetPlayerId, 0);

        internal void SendWeatherSyncTo(int targetPlayerId, byte strike)
        {
            if (_net.Role != NetworkRole.Host) return;
            var rain = Singleton<Rain>.Instance;
            if (rain == null) return;

            var msg = new WeatherSyncMessage
            {
                Raining = rain.Raining,
                RainToday = rain.rainToday,
                TimeToStart = rain.timeToStart,
                LightningTime = rain.lightningTime,
                PreRainLightning = rain.preRainLightning,
                PreRainLightningTime = rain.preRainLightningTime,
                Duration = rain.duration,
                FogFadedOutToday = rain.fogFadedOutToday,
                FogIsActive = rain.fogIsActive,
                Strike = strike,
            };
            if (rain.timeToFadeInFog != null)
            {
                msg.TimeToFadeInFog_Hours = rain.timeToFadeInFog.time;
                msg.TimeToFadeInFog_Day = rain.timeToFadeInFog.day;
            }
            if (rain.timeToFadeOutFog != null)
            {
                msg.TimeToFadeOutFog_Hours = rain.timeToFadeOutFog.time;
                msg.TimeToFadeOutFog_Day = rain.timeToFadeOutFog.day;
            }

            _net.SendBulkOrAll(NetMessageType.WeatherSync, w => msg.Serialize(w), targetPlayerId);
        }

        internal void HandleWeatherSync(WeatherSyncMessage msg)
        {
            // Host is authoritative; only clients apply weather packets.
            if (_net.Role != NetworkRole.Client)
                return;

            var rain = Singleton<Rain>.Instance;
            if (rain == null) return;
            // The host sends weather at handshake, while a joining client still sits on the title
            // screen: vanilla startRain reads Player.Instance.whereAmI and would throw. The
            // late-join bulk (phase 0) sends weather again once this client is in the world.
            if (Player.Instance == null || Player.Instance.whereAmI == null) return;

            bool wasRaining = rain.Raining;
            bool wasFogActive = rain.fogIsActive;
            bool windEnded = InstalledGame.IsNightmare && Core.currentProfile?.int3 == 1
                && wasRaining && msg.Raining && rain.preRainLightning && !msg.PreRainLightning;

            // Apply timers and flags first. Do not pre-set private raining or fogIsActive.
            // startRain() early-outs when raining is already true, which skipped visuals
            // when we wrote the field before calling the Raining setter.
            rain.rainToday = msg.RainToday;
            rain.timeToStart = msg.TimeToStart;
            rain.lightningTime = msg.LightningTime;
            rain.preRainLightning = msg.PreRainLightning;

            if (windEnded)
                Patches.NightmareStormWeatherPatch.EndClientWind(rain);
            rain.preRainLightningTime = msg.PreRainLightningTime;
            rain.duration = msg.Duration;
            rain.fogFadedOutToday = msg.FogFadedOutToday;

            if (rain.timeToFadeInFog == null)
                rain.timeToFadeInFog = new TimeAndDay((int)msg.TimeToFadeInFog_Hours, msg.TimeToFadeInFog_Day);
            else
            {
                rain.timeToFadeInFog.time = (int)msg.TimeToFadeInFog_Hours;
                rain.timeToFadeInFog.day = msg.TimeToFadeInFog_Day;
            }
            if (rain.timeToFadeOutFog == null)
                rain.timeToFadeOutFog = new TimeAndDay((int)msg.TimeToFadeOutFog_Hours, msg.TimeToFadeOutFog_Day);
            else
            {
                rain.timeToFadeOutFog.time = (int)msg.TimeToFadeOutFog_Hours;
                rain.timeToFadeOutFog.day = msg.TimeToFadeOutFog_Day;
            }

            // Visual transitions via public API (startRain / stopRain / fog)
            if (msg.Raining != wasRaining)
            {
                // Inside a location pad the rain stays out of sight until return (and inside
                // an underground one vanilla startRain would not start it at all).
                if (msg.Raining && Patches.PadWeather.LocalInPad())
                    Patches.PadWeather.StartHidden(rain);
                else if (msg.Raining)
                    // ignoreDay: the host already passed vanilla's first-day / first-night gate.
                    // The client's own NightScenarios.scenarioId is only set by the night pick the
                    // host runs, so it can sit on 1 and refuse rain that is falling for the host.
                    rain.startRain(false, true);
                else
                    rain.Raining = false;
            }

            // startRain may randomize lightningTime or timeToStart; re-assert host values
            rain.timeToStart = msg.TimeToStart;
            rain.lightningTime = msg.LightningTime;
            rain.duration = msg.Duration;
            rain.preRainLightning = msg.PreRainLightning;
            rain.preRainLightningTime = msg.PreRainLightningTime;

            if (msg.FogIsActive != wasFogActive)
            {
                if (msg.FogIsActive)
                    rain.startFog();
                else
                    rain.stopFog();
            }
            else
            {
                rain.fogIsActive = msg.FogIsActive;
            }

            if (msg.Strike != 0
                && Player.Instance != null
                && Player.Instance.whereAmI != null
                && !Player.Instance.whereAmI.inUndergroundLocation
                && !Patches.PadWeather.LocalInPad()
                && Singleton<CamMain>.Instance != null
                && Singleton<CamMain>.Instance.lightning != null)
            {
                if (msg.Strike == 2)
                    Singleton<CamMain>.Instance.lightning.strikeVeryFar();
                else
                    Singleton<CamMain>.Instance.lightning.strike();
            }

            if (ModRuntime.VerboseLogging)
                ModRuntime.LegacyInfo($"[WeatherSync] rain={msg.Raining} fog={msg.FogIsActive} today={msg.RainToday}");
        }

        /// <summary>
        /// Host→one peer (targetPlayerId &gt; 0) or all (≤ 0).
        /// Join path uses this so a new client does not wait up to TimeSyncInterval.
        /// </summary>
        internal void SendTimeSyncTo(int targetPlayerId)
        {
            if (_net.Role != NetworkRole.Host || !_net.IsConnected)
                return;
            // Out of the chapter (the title screen after "exit to menu", a load in progress) the
            // Controller is the title scene's: its day 0, 06:40 clock is not the world's, and the
            // peers still in the world took it for theirs and saved it.
            if (!LanNetworkManager.HostInChapter())
                return;

            var ctrl = Singleton<Controller>.Instance;
            var msg = new TimeSyncMessage
            {
                CurrentTime = ctrl != null ? ctrl.CurrentTime : 0,
                Day = ctrl != null ? ctrl.day : 1,
                IsAfterNight = ctrl != null && ctrl.isAfterNight,
                VillagersAway = Sync.NightVillage.Away,
                ProfileDay = Core.currentProfile?.day ?? 1,
                StepInterval = ctrl != null ? ctrl.timeChangeInterval : 1f,
                Baseline = targetPlayerId > 0,
                MorningClockReleased = ctrl != null && ctrl.isAfterNight && Patches.MorningHideoutHold.ClockReleased
            };
            Dreams dreams = Dreams.Instance;
            msg.OverworldTime = Sync.PersonalPrologue.HostWorldTime(
                dreams != null && dreams.dreaming
                    ? (Sync.DreamExit.ClockRan ? Sync.DreamExit.HostWorldTime : (int)dreams.timeCopy)
                    : msg.CurrentTime);
            msg.PrologueHold = (byte)Mathf.Clamp(Sync.PersonalPrologue.HoldCount, 0, 255);
            // Reliable: after-night transitions must not be dropped (client wrongly
            // reporting AfterNightActive=false can clear host morning freeze).
            if (targetPlayerId > 0)
            {
                _net.SendToPlayer(targetPlayerId, NetMessageType.TimeSync, w => msg.Serialize(w),
                    DeliveryMethod.ReliableOrdered);
            }
            else
            {
                _net.Broadcast(NetMessageType.TimeSync, w => msg.Serialize(w),
                    DeliveryMethod.ReliableOrdered);
            }
        }

        internal void HandleTimeSync(TimeSyncMessage msg)
        {
            if (_net.Role != NetworkRole.Client)
                return;

            Sync.PersonalPrologue.ClientNoteHold(msg.PrologueHold);

            // A peer can receive the host clock while still on the title screen.
            // Reoccurring Nightmare's ambient light calculation reads the player's location.
            if (GameScreen.AtTitle || Core.currentProfile == null || Player.Instance == null
                || Player.Instance.whereAmI == null)
                return;
            Controller ctrl = Singleton<Controller>.Instance;
            if (ctrl == null) return;

            int prevDay = ctrl.day;
            float prevTime = ctrl.CurrentTime;
            bool wasAfterNight = ctrl.isAfterNight;
            bool nightmare = InstalledGame.IsNightmare;
            bool newController = _clockController != ctrl;
            bool live = !nightmare || (!msg.Baseline && !newController);
            if (newController)
            {
                _clockController = ctrl;
                _nightmareDeathBeforeMorning = -1;
                _nightmareLastMorning = -1;
            }

            // Apply full isAfterNight from host (true and false).
            // Do not call startAfterNight or endAfterNight; those spawn traders,
            // grant rep, and destroy NPCs; host owns that. Client only mirrors
            // freeze flag + timeFreeze VFX so PlayerState.AfterNightActive matches.
            ctrl.isAfterNight = msg.IsAfterNight;
            bool hasLocalTimeFreeze = Player.Instance != null && Player.Instance.effects != null
                && Player.Instance.effects.hasEffectType(CharacterEffectType.timeFreeze);
            // Only treat timeFreeze as a removable morning freeze if the morning path added it;
            // otherwise a Wolf trap or GameEvent.setTimeFreeze during a held morning would be cleared.
            bool hasLocalMorningFreeze = Patches.MorningHideoutHold.LocalMorningFreezeActive && hasLocalTimeFreeze;
            bool localInsideHideout = Player.Instance != null && Player.Instance.effects != null
                && Patches.MorningHideoutHold.LocalPositionInside();
            CoopTimePolicy.MorningFreezeVisualAction visual = CoopTimePolicy.ResolveMorningFreezeVisual(
                wasAfterNight, msg.IsAfterNight, msg.MorningClockReleased,
                localInsideHideout, hasLocalMorningFreeze);
            if (visual == CoopTimePolicy.MorningFreezeVisualAction.Add)
            {
                try
                {
                    ctrl.addAfterNightEffect();
                    Patches.MorningHideoutHold.MarkLocalMorningFreezeAdded();
                }
                catch (System.Exception ex)
                {
                    if (ModRuntime.VerboseLogging)
                        ModRuntime.Log?.LogWarning("[TimeSync] addAfterNightEffect: " + ex.Message);
                }
            }
            else if (visual == CoopTimePolicy.MorningFreezeVisualAction.Remove)
            {
                Patches.MorningHideoutHold.ClearLocalMorningFreeze(ctrl);
            }
            // Host endAfterNight destroyed the trader; mirror the despawn without advancing time.
            if (!msg.IsAfterNight && wasAfterNight)
                CleanupClientMorningTrader();

            bool dreamClock = Core.EnteringDream
                || (Dreams.Instance != null && (Dreams.Instance.dreaming || Dreams.Instance.dreamPrepared || Dreams.Instance.switchingDream))
                || Sync.DreamSyncManager.IsDreamActive;

            int appliedTime = dreamClock ? msg.CurrentTime : msg.OverworldTime;
            // This player's own copy of a solo dream keeps its own hour (its scene changes it,
            // the morning of the home dream); the host's is the host's copy.
            if (Sync.SeparateDream.LocalActive)
                appliedTime = (int)prevTime;
            ctrl.CurrentTime = appliedTime;
            ctrl.day = msg.Day;
            if (nightmare)
            {
                if (msg.ProfileDay >= 0 && (msg.ProfileDay >= Core.currentProfile.day || newController))
                    Core.currentProfile.day = msg.ProfileDay;
                if (!dreamClock && msg.StepInterval > 0f && msg.StepInterval <= 60f)
                    ctrl.timeChangeInterval = msg.StepInterval;
            }
            Sync.NightVillage.SetAway(msg.VillagersAway);

            // Host startDay full-heals + skill recharge is world-authority-side only.
            // Client must still get personal morning benefits when day rolls.

            if (live && msg.Day > prevDay)
            {
                if (nightmare)
                    _nightmareDeathBeforeMorning = DeathStateTracker.LocalNightDeathDay;
                ApplyClientPersonalNewDay(prevDay, msg.Day);
            }
            // One night passed (not a join catching up several days).
            if (live && msg.Day == prevDay + 1)
                ApplyClientSurvivedNight(ctrl, prevDay);

            if (live && !dreamClock)
            {
                PlayClientNightCues(ctrl, (int)prevTime, appliedTime);
                ClientNightCycle(ctrl, (int)prevTime, appliedTime, prevDay, msg.Day);
            }

            // Clear soft invuln from suppressed startBeforeDay if still set (not while this
            // client's own dawn sequence still runs: it clears it on vanilla's schedule).
            if (Player.Instance != null && Player.Instance.invulnerable && !ClientDawnActive
                && !msg.IsAfterNight && Core.isDay())
            {
                // Leave invuln if something else set it; only clear after morning settle.
                // Clear it only after the host reports a new day.
                if (live && msg.Day > prevDay)
                    Player.Instance.invulnerable = false;
            }

            // Do not call refreshTime() here. It would run day, trader, and
            // night-scenario logic on the client. Update clock UI and ambient only.
            if (CoopTimePolicy.ShouldUseRefreshTimeNoLogicOnClientSync)
            {
                try { ctrl.refreshTimeNoLogic(); }
                catch (System.Exception ex)
                {
                    if (ModRuntime.VerboseLogging)
                        ModRuntime.Log?.LogWarning("[TimeSync] refreshTimeNoLogic: " + ex.Message);
                }
            }

            float delta = appliedTime - prevTime;
            bool dayChange = msg.Day != prevDay;
            bool afterNightFlip = msg.IsAfterNight != wasAfterNight;
            // Dream start sets Controller.CurrentTime = preset.time (often +hundreds).
            // Use ASCII "->" so log files never glue "1→1" into "11" / "417→800" into "417800".
            if (dayChange || afterNightFlip || Mathf.Abs(delta) >= 2f)
            {
                string tag = dreamClock ? "[TimeSync/dream] " : "[TimeSync] ";
                ModLog.Event(LogCat.Session,
                    tag + "client clock day " + prevDay + "->" + msg.Day
                    + " time " + prevTime.ToString("F0") + "->" + appliedTime.ToString("F0")
                    + " (d=" + delta.ToString("F1") + ")"
                    + " afterNight " + wasAfterNight + "->" + msg.IsAfterNight);
            }
            else if (ModRuntime.VerboseLogging)
            {
                ModRuntime.LegacyInfo($"[TimeSync] synced day={msg.Day} time={appliedTime} isAfterNight={msg.IsAfterNight} (no day-chain)");
            }

            // TimeSync can stomp day-ambient after startDreaming set preset.ambientColor.
            if (dreamClock && Dreams.Instance != null && Dreams.Instance.dreaming)
            {
                try { ctrl.updateAmbientLight(); }
                catch (System.Exception ex) { ModLog.Swallowed(ex); /* non-fatal */ }
            }
        }

        /// <summary>
        /// The personal cues of vanilla <c>refreshTime</c>, which never runs on a client: "night is
        /// coming" for a player not at home, "light the oven" for one at home with the ward out,
        /// and the end-of-night sound. Vanilla fires on the exact minute; TimeSync can step over it.
        /// </summary>
        private static void PlayClientNightCues(Controller ctrl, int prevTime, int newTime)
        {
            bool nightmare = InstalledGame.IsNightmare;
            // Global cue, no player state needed: hoisted above the guard so the
            // night-dead in spectator hear morning coming too.
            int preDawn = nightmare && Core.currentProfile.difficulty == GameProfile.Difficulty.nightmare ? 1373 : 1360;
            if (CoopTimePolicy.LiveStepCrossedMinute(prevTime, newTime, preDawn))
            {
                if (nightmare)
                    AudioController.Play("endOfNight_pre", 0.75f);
                else
                    AudioController.Play("endOfNight_pre");
            }
            Player p = Player.Instance;
            if (p == null || p.whereAmI == null)
                return;
            Location big = p.whereAmI.bigLocation;
            if (CoopTimePolicy.LiveStepCrossedMinute(prevTime, newTime, (int)ctrl.nightTime - 130))
            {
                if (ctrl.isHardNight)
                {
                    if (big == null || !big.playerBase)
                        p.displayMessage(Language.Get("Playermsg_nightComing", "UI"));
                    if (nightmare && Core.currentProfile != null
                        && Core.currentProfile.int3 == 1 && Core.currentProfile.backerOnlyContent
                        && Core.currentProfile.day % 7 == 0)
                    {
                        p.displayMessage(GetNightmareDreadNightCue(Core.currentProfile.day));
                    }
                }
                if (nightmare)
                {
                    ctrl.skipTutorial = true;
                    p.fedToday = false;
                }
            }
            if (ctrl.isHardNight
                && CoopTimePolicy.LiveStepCrossedMinute(prevTime, newTime, (int)ctrl.nightTime - 20)
                && big != null && big.playerBase)
            {
                if (big.shadowWard != null && !big.shadowWard.activeInHierarchy)
                {
                    p.displayMessage(Language.Get("Playermsg_nightMustLightOven", "UI"));
                }
                else if (nightmare && Core.currentProfile != null
                    && NightmareCampaignPolicy.IsWeakOvenNight(
                        Core.currentProfile.day,
                        p.whereAmI.location != null ? p.whereAmI.location.hideoutId : big.hideoutId,
                        (int)Core.currentProfile.difficulty,
                        System.DateTime.Today.Month))
                {
                    p.displayMessage(GetNightmareWeakOvenCue());
                    p.fedToday = true;
                }
            }
        }

        private static string GetNightmareDreadNightCue(int day)
        {
            LanguageCode lang = Language.CurrentLanguage();
            if (day == 14)
            {
                return lang == LanguageCode.ES ? "Temo a la oscuridad que desciende sobre mí esta noche. Debo hacer lo que sea necesario para sobrevivir."
                    : lang == LanguageCode.RU ? "Меня пугает тьма, что окутывает эту ночь. Мне нужно использовать любые средства, чтобы выжить."
                    : lang == LanguageCode.PL ? "Przeraża mnie ciemność, która tej nocy ma mnie ogarnąć. Muszę zrobić wszystko, co konieczne, by przetrwać."
                    : lang == LanguageCode.DE ? "Die Dunkelheit scheint diese Nacht noch schrecklicher. Ich muss alles geben um zu überleben."
                    : lang == LanguageCode.ZH ? "我害怕今晚黑暗的降临。我必须采取一切必要手段才能活下去。"
                    : "I am dreading the darkness descending upon me this night. I must take any means necessary to survive.";
            }
            return lang == LanguageCode.ES ? "La noche viene por mí más oscura que nunca. Puedo sentirlo."
                : lang == LanguageCode.RU ? "Ночь темна как никогда. Я чувствую это."
                : lang == LanguageCode.PL ? "Noc nadciąga, mroczniejsza niż kiedykolwiek. Czuję to."
                : lang == LanguageCode.DE ? "Die Nacht wird dunkler als zuvor. Ich kann es fühlen."
                : lang == LanguageCode.ZH ? "夜幕降临，比以往任何时候都更加黑暗。我能感觉到。"
                : "The night comes for me darker than ever. I can feel it.";
        }

        private static string GetNightmareWeakOvenCue()
        {
            LanguageCode lang = Language.CurrentLanguage();
            return lang == LanguageCode.ES ? "La potencia del horno es débil esta noche. Debo quedarme dentro del refugio."
                : lang == LanguageCode.RU ? "Влияние печи сегодня слабее. Мне стоит оставаться внутри убежища."
                : lang == LanguageCode.PL ? "Piec słabo dziś grzeje. Powinienem zostać w kryjówce."
                : lang == LanguageCode.DE ? "Der Ofen scheint diese Nacht sehr schwach zu sein. Ich sollte nicht nach draußen gehen."
                : lang == LanguageCode.ZH ? "今晚气炉的输出似乎变弱了。我应该待在避难所内部。"
                : "The oven's output seems weak tonight. I should remain inside the hideout.";
        }

        private static float _dawnUntil; // process-scoped: one dawn sequence's end, realtime

        /// <summary>This client's dawn sequence (white fade, inputs held, invulnerable) is running.</summary>
        internal static bool ClientDawnActive => Time.realtimeSinceStartup < _dawnUntil;

        private static readonly System.Action<Controller> ShowDayNotifier =
            HarmonyLib.AccessTools.MethodDelegate<System.Action<Controller>>(
                HarmonyLib.AccessTools.Method(typeof(Controller), "showDayNotifier"));

        /// <summary>
        /// The night edges of vanilla <c>refreshTime</c>, which never runs on a client (the host's
        /// clock is the only one): tonight's scenario starts fresh at nightfall (vanilla
        /// <c>setMe</c>), a night event ends on the shared clock (vanilla <c>checkFrequencies</c>,
        /// fed by refreshTime's onUpdateTime), dawn plays this player's white fade and the
        /// "Day N" screen, and the night's scenario is cleared at the new day. Without them a
        /// client kept last night's events started, never ended its current one, and woke up with
        /// no transition at all while the host had the flash and the day screen.
        /// </summary>
        private void ClientNightCycle(Controller ctrl, int prevTime, int newTime, int prevDay, int newDay)
        {
            NightScenarios ns = Singleton<NightScenarios>.Instance;
            NightScenario sc = ns != null ? ns.currentScenario : null;
            int night = (int)ctrl.nightTime;
            int dawn = (int)ctrl.dayTime;
            bool nightmare = InstalledGame.IsNightmare;
            try
            {
                if (sc != null && newDay == prevDay && CoopTimePolicy.LiveStepCrossedMinute(prevTime, newTime, night))
                {
                    sc.setMe();
                    ModRuntime.LegacyInfo($"[DayNight] client night start: '{sc.name}' events reset");
                }
                if (sc != null && sc.currentEvent != null && !Core.isDay() && sc.currentEvent.shouldEnd())
                {
                    sc.currentEvent = null;
                    sc.setLastTimeCheckedForEvents();
                }
                bool oneNight = newDay == prevDay || newDay == prevDay + 1;
                if (nightmare)
                    ApplyNightmarePersonalTime(prevTime, newTime, prevDay, newDay, night, dawn);
                if (oneNight && ctrl.isHardNight && CoopTimePolicy.LiveStepCrossedMinute(prevTime, newTime, dawn - 1))
                    ClientBeforeDay(ctrl);
                if (newDay == prevDay + 1 && ns != null)
                {
                    // Vanilla startDay: the night's scenario is spent; onDayStart resets them all.
                    if (ns.currentScenario != null)
                        ns.currentScenario.alreadyChosen = true;
                    ns.resetScenarios();
                }
                if (oneNight && newDay > 1 && CoopTimePolicy.LiveStepCrossedMinute(prevTime, newTime, dawn + 1))
                {
                    if (Player.Instance != null)
                        Player.Instance.fedToday = false;
                    if (ShowDayNotifier != null && ctrl.dayNotifier != null)
                        ShowDayNotifier(ctrl);
                }
            }
            catch (System.Exception ex)
            {
                ModLog.WarnRate(LogCat.Session, "client-night-cycle", "[DayNight] client night cycle: " + ex.Message, 30f);
            }
        }

        private void ApplyNightmarePersonalTime(int prevTime, int newTime, int prevDay, int newDay, int night, int dawn)
        {
            Player player = Player.Instance;
            if (player == null)
                return;
            GameProfile profile = Core.currentProfile;
            if (newDay == prevDay && CoopTimePolicy.LiveStepCrossedMinute(prevTime, newTime, night))
            {
                if (player.effects?.hasEffectType(CharacterEffectType.hunger) == true)
                    player.effects.deleteThisTypeOfEffect(CharacterEffectType.hunger);
            }
            if (newDay == prevDay && CoopTimePolicy.LiveStepCrossedMinute(prevTime, newTime, dawn - 1))
            {
                CloseControllerInventory(player);
                if (player.alive && profile.int3 == 1 && profile.day > 3 && profile.day % 7 == 0
                    && player.effects != null)
                {
                    player.effects.activate(new InvItemEffect
                    {
                        type = CharacterEffectType.hunger, modifier = 0.5f, duration = 20000000f
                    });
                }
            }
            if (_nightmareLastMorning == newDay || newDay < prevDay || newDay > prevDay + 1
                || !CoopTimePolicy.LiveStepCrossedMinute(prevTime, newTime, dawn + 1))
                return;
            _nightmareLastMorning = newDay;
            CloseControllerInventory(player);
            bool fallen = _nightmareDeathBeforeMorning == newDay - 1 || DeathStateTracker.LocalNightDeathDay == newDay - 1;
            if (!fallen || profile.difficulty == GameProfile.Difficulty.normal)
                player.setHealth(player.maxHealth);
            else if (player.Health < 50f)
                player.setHealth(profile.int4 == 9 ? 25f : 50f);
        }

        private static void CloseControllerInventory(Player player)
        {
            Globals globals = Singleton<Globals>.Instance;
            if (globals != null && globals.controllerMode && player != null && player.Inventory != null && player.Inventory.open)
                player.getIntoInventory();
        }

        /// <summary>
        /// Vanilla <c>startBeforeDay</c>'s presentation for this player: the white fade with the
        /// sound faded out, inputs held and the player invulnerable for its five seconds, menus
        /// closed. Its world half (karma, the next scenario, survived-night) is the host's; the
        /// karma the host adds is mirrored so this copy of the flags matches. A player dead at
        /// dawn gets none of it, as in vanilla (its skipDay passes the minute).
        /// </summary>
        private static void ClientBeforeDay(Controller ctrl)
        {
            Player p = Player.Instance;
            UI ui = Singleton<UI>.Instance;
            if (p == null || !p.alive || ui == null || ClientDawnActive)
                return;
            // Ends in its last step (paused time stretches it); the cap only covers a session ending mid-way.
            _dawnUntil = Time.realtimeSinceStartup + 30f;
            Core.forbidInputs = true;
            if (p.dragging)
            {
                if (p.itemBeingDragged != null)
                    p.itemBeingDragged.stopDragging(force: true);
                p.stopDragging();
            }
            InventoryController invCtrl = Singleton<InventoryController>.Instance;
            if (invCtrl != null && invCtrl.itemPopup != null)
                invCtrl.itemPopup.hide();
            p.deselectObject(force: true);
            tk2dBaseSprite blackSprite = ui.blackScreen != null ? ui.blackScreen.GetComponent<tk2dBaseSprite>() : null;
            if (blackSprite != null)
                blackSprite.color = new Color(1f, 1f, 1f, 0f);
            ui.tweenBlackScreen(new Color(1f, 1f, 1f, 1f), 0.8f);
            ctrl.fadeAudio(fadeOut: true, 4f, musicToo: false);
            ctrl.Invoke(delegate
            {
                ui.activeSkillsMenu.hide();
                ui.controllerMenu.close();
                p.cursor.doAction("Close", force: true);
                p.onReleaseAim();
            }, 0.8f, timeScaleDependent: true);
            ctrl.Invoke(delegate
            {
                ui.tweenBlackScreen(new Color(1f, 1f, 1f, 0f), 1.5f);
                ctrl.fadeAudio(fadeOut: false, 2.5f, musicToo: false);
                Core.forbidInputs = false;
                ctrl.Invoke(delegate
                {
                    ui.tweenBlackScreen(new Color(0f, 0f, 0f, 0f), 0.1f);
                    p.invulnerable = false;
                    _dawnUntil = 0f;
                }, 1.6f, timeScaleDependent: true);
            }, 5f, timeScaleDependent: true);
            Flags flags = Singleton<Flags>.Instance;
            if (flags != null)
                flags.karmaPoints += 20;
            p.invulnerable = true;
            ModRuntime.LegacyInfo("[DayNight] client dawn (white fade, invulnerable 6.6s)");
        }

        /// <summary>
        /// Personal half of host startDay: heal and skill recharge, with no world despawn or save.
        /// </summary>
        internal static void ApplyClientPersonalNewDay(int prevDay, int newDay)
        {
            Player p = Player.Instance;
            if (p == null) return;

            try
            {
                if (InstalledGame.IsNightmare)
                    p.lastTimeAte = 1;
                else
                    p.setHealth(p.maxHealth);
                if (p.skills != null)
                {
                    p.skills.rechargeUses();
                    p.skills.activateSkillsOnNewDay();
                }
                ModRuntime.LegacyInfo(
                    $"[DayNight] client personal new day {prevDay}→{newDay} (heal+skills)");
            }
            catch (System.Exception ex)
            {
                ModRuntime.Log?.LogWarning("[DayNight] client personal new day failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Vanilla <c>startBeforeDay</c> (suppressed on a client) sets <c>player_survivedNight</c> on a
        /// hard night for the player who lived to dawn; one that died skipped past it. The flag is
        /// this player's own (the trader greets by it), so the client sets it here for itself.
        /// </summary>
        internal static void ApplyClientSurvivedNight(Controller ctrl, int nightDay)
        {
            if (ctrl == null || !ctrl.isHardNight)
                return;
            if (!PerPlayerFlagPolicy.SurvivedNight(nightDay, DeathStateTracker.LocalNightDeathDay))
                return;
            Flags flags = Singleton<Flags>.Instance;
            if (flags == null)
                return;
            flags.setFlag("player_survivedNight", activeModifier: true);
            ModRuntime.LegacyInfo($"[DayNight] client survived night {nightDay} (player_survivedNight)");
        }

        /// <summary>
        /// Mirror host endAfterNight trader despawn on client (no CurrentTime++ / refreshTime).
        /// </summary>
        internal static void CleanupClientMorningTrader()
        {
            try
            {
                Player p = Player.Instance;
                if (p != null && p.whereAmI != null)
                {
                    p.whereAmI.checkWhereAmI();
                    if (p.whereAmI.bigLocation != null && p.whereAmI.bigLocation.trader != null)
                    {
                        UnityEngine.Object.Destroy(p.whereAmI.bigLocation.trader);
                        ModRuntime.LegacyInfo("[DayNight] client despawned morning trader (TimeSync clear)");
                        return;
                    }
                }

                var wg = Singleton<WorldGenerator>.Instance;
                if (wg == null || wg.locations == null) return;
                for (int i = 0; i < wg.locations.Count; i++)
                {
                    Location loc = wg.locations[i];
                    if (loc != null && loc.playerBase && loc.trader != null)
                    {
                        UnityEngine.Object.Destroy(loc.trader);
                        ModRuntime.LegacyInfo("[DayNight] client despawned morning trader via location scan");
                    }
                }
            }
            catch (System.Exception ex)
            {
                if (ModRuntime.VerboseLogging)
                    ModRuntime.Log?.LogWarning("[DayNight] client trader cleanup: " + ex.Message);
            }
        }
    }
}
