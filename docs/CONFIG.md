# YokWare Branch configuration

One INI file, same section/key shape on both loaders. It is created on first launch
with every key and its description; edit it with the game closed.

| Loader | File |
|--------|------|
| BepInEx | `BepInEx/config/com.yokware.branch.cfg` |
| MelonLoader | `UserData/YokWare/com.yokware.branch.cfg` |

A value edited in the file is read at startup (restart after changing it); one changed
in the game's menus applies at once. Bool values are
`true` / `false`; numbers use `.` as the decimal separator. Defaults below are the
values written into a fresh file; an existing file keeps what it already has.

The table is checked against `Config/ModConfig.cs` by the `ConfigDocTests` unit
test, so every bound key must be listed here.

In game:

- **Multiplayer > Settings** edits `PlayerName`, `ShowPlayerNames`, `ShowPlayerHealth`, `ChatEnabled`,
  `PeerMovementVolume`, `StuckRecoveryButton` ("Stuck button"), `WalkieWorkbenchLevel` ("Walkie bench level"), and on verified Reoccurring Nightmare installs
  `EnableNightmarePlaytest` ("Nightmare co-op").
- **Settings > Voice** edits `VoiceEnabled` / `VoiceMode`, `VoicePttKey`, `VoicePadTalkButton`,
  `VoiceRadioTalkKey`, `VoiceRadioPowerKey`, `VoiceRadioWorldSounds`, `VoiceMicDevice`,
  `VoiceMicVolume`, `VoiceNoiseSuppression`, `VoiceNoiseSuppressionStrength`, `VoiceVolume` and `VoiceRadioVolume`; **Voice > Players** edits `VoicePlayerVolumes`.
- **Multiplayer > Host settings** edits `FriendlyFireEnabled`, `LootShareMode` (with
  `DoubleItemsEnabled`), `NightMonsterMultiplier`, `VoiceAlertsEnemies`, `WalkieAlertsEnemies`,
  `MapPingRequiresNav` and `MapPingNearDistance`, and before hosting `MaxPlayers`, `SteamLobbyType`, `HostPort` and `HostPassword`.
- **Multiplayer > Host** edits `HostAddress` and `HostPort`.
- **Multiplayer > Join** edits `ConnectAddress`, `ConnectPort`, `JoinPassword` and
  `SteamLobbyId`.

A change applies at once and is written to the file. Each settings screen has **Apply**
and **Revert to default** (the screen's own keys back to the defaults below). Leaving a
screen with a change to `PlayerName`, `VoiceEnabled` / `VoiceMode` or, while hosting, a
rule not applied asks "Do you wish to apply these changes?"; No puts those back. Other
changes are kept without asking.

## Network

| Key | Default | Meaning |
|-----|---------|---------|
| `ConnectAddress` | `127.0.0.1` | Host IP address or hostname of Multiplayer > Join (Address), used by Connect. Accepts optional `:port` (overrides `ConnectPort`). |
| `HostAddress` | empty | LAN host: the IPv4 address the other players reach this computer at (a VPN adapter, a forwarded public address), typed in Multiplayer > Host (Address). Shown as "Your address" and handed to the players for reconnects. Empty means it is found from the network cards. The host listens on every address either way. |
| `ConnectPort` | `7788` | Default UDP port for joining LAN games (1-65535; out-of-range values are clamped with a warning). |
| `HostPort` | `7788` | Default UDP port this computer listens on when hosting a LAN game (1-65535; out-of-range values are clamped with a warning). |
| `HostPassword` | empty | Host: optional password required from joining players. Empty means open LAN. Also gates Steam lobby joins. |
| `JoinPassword` | empty | Client: optional password sent when joining a passworded host (separate from `HostPassword` so joining a friend does not overwrite your own host password). |
| `SteamLobbyId` | empty | Steam lobby id (ulong) for Multiplayer > Join > Steam friends > Join the lobby. The host fills it in when creating a Steam lobby. Friends can also join through the Steam invite overlay. |
| `SteamLobbyType` | `friends` | Steam host lobby visibility: `friends`, `public` or `private`. |
| `PlayerName` | `Player` | Name the other players see: over your character, in chat and on map pins. Left at `Player`, a Steam player goes by their Steam name. |
| `ChatEnabled` | `true` | Co-op text chat. Opens with `ChatKey` (default Ctrl+C), Enter sends, Esc closes. Gameplay input (movement, hotbar, walkie) is held while typing. |
| `ChatKey` | `Ctrl+C` | Key to open co-op text chat (default `Ctrl+C`, or any Unity KeyCode name such as `T` or `Y`). Also in Multiplayer > Settings > Text chat. |
| `ChatLineLifetime` | `14` | Seconds each chat line stays visible before fading out (`3..30`). Also in Multiplayer > Settings > Text chat. |
| `ChatFadeSeconds` | `2.5` | Seconds each chat line takes to fade out (`0.2..5`). Also in Multiplayer > Settings > Text chat. |
| `ChatMaxLines` | `8` | Maximum chat lines visible on screen at once (`4..16`). Also in Multiplayer > Settings > Text chat. |
| `ChatTextScale` | `1` | Chat HUD text size multiplier (`0.75..1.5`). Also in Multiplayer > Settings > Text chat. |
| `ChatOpacity` | `1` | Chat HUD text opacity (`0.3..1`). Also in Multiplayer > Settings > Text chat. |
| `StuckRecoveryButton` | `false` | Shows "Back to my hideout" in the pause menu's Multiplayer screen, which puts the player at its hideout's bed when stuck where it cannot walk out (an empty location copy). Off by default so it is not a free trip home; turn on in Multiplayer > Settings ("Stuck button") when needed. |
| `ShowPlayerNames` | `pointed` | When other players' names show over them: `pointed` (when the cursor is on them), `always` (while you can see them) or `off`. |
| `ShowPlayerHealth` | `true` | Pointing the cursor at another player shows their health in the vanilla hover health bar (the one creatures, doors and barricades get), within reach and in sight. Multiplayer > Settings, "Players' health". |
| `MaxPlayers` | `8` | Maximum players including the host (2-16 in Host settings). |
| `AllowJoinDuringDream` | `true` | A player joining (or rejoining after a drop) while a dream runs is pulled onto its pad. When false, joins are rejected until the dream ends. Joins during a dream's entry (movie, prepare) are always rejected. |
| `AllowJoinDuringDreamDefaultApplied` | `false` | Internal. Set once when `AllowJoinDuringDream` is switched to its new default (true) in a cfg written while the default was false; after that the player's own value is kept. |
| `HostMigrationEnabled` | `true` | When the host crashes or times out, the survivors elect the lowest remaining player id as the new host (LAN and Steam) and reconnect to it. |
| `ReconnectSeconds` | `20` | Client: when the link to the host is lost (timeout, network gone; not when the host closes it), the client keeps dialing the same host for this many seconds (0..900), keeping its world, and is told on the HUD and in the chat. Only after that does host migration (or leaving) run. A Steam host that left its lobby is gone at once. 0 = no reconnect, straight to migration as before. |

## Compatibility

| Key | Default | Meaning |
|-----|---------|---------|
| `EnableNightmarePlaytest` | `false` | Enables the co-op hooks, hosting and joining with verified Reoccurring Nightmare v1.1g files. Set it from the Multiplayer setup screen or Multiplayer → Settings → Nightmare co-op, then restart. Nightmare keeps its own save folder with either value. |

## Saves

| Key | Default | Meaning |
|-----|---------|---------|
| `SaveRootOverride` | empty | Absolute path for save data (`1_4Save/profs`). Empty means the Unity default; SecondDarkwood and ThirdDarkwood use `Darkwood_Second` and `Darkwood_Third`. Reoccurring Nightmare v1.1g adds `ReoccurringNightmare-1.1g` under the effective root, including a custom root. |
| `PreferredCoopCopySlot` | `0` | Last local profile slot (1-5) used for a permanent co-op world copy; 0 means none. The join profile picker marks it "last used"; empty slots are still preferred when free. |

## Gameplay

| Key | Default | Meaning |
|-----|---------|---------|
| `FriendlyFireEnabled` | `true` | Players can damage each other. |
| `DoubleItemsEnabled` | `true` | Master switch for loot sharing (hideout furnace fuels and `isExpItem` items). |
| `LootShareMode` | `ScaleWithPlayers` | `Off` or `ScaleWithPlayers` (1 + remote peers). Scales hideout fuels (mushrooms, odd meat, eggs and similar); not wood, nails or regular dog meat. Only on items taken from world containers and creature bodies, never on a player's own items (stored stacks, drops, death bags, the trader's Sell tray). |
| `NamedNpcScaleEnabled` | `true` | Host: multiply allowlisted dream NPC presence by the party multiplier. |
| `NamedNpcAllowlist` | `ChomperBlack` | Comma-separated character short names scaled in dreams only (not night hideout trash). |
| `SoloHomeDream` | `true` | Host. The home dream (the flat, `dream_home`) is played alone: everyone goes in together and wakes by their own way out, but each player has their own copy of the flat and does not see the others there. Off: the party plays it together like the other dreams. Clients follow the host's value. |
| `SharedTraderReputation` | `true` | Host settings > Shared trader reputation. Trader reputation is shared across all traders and all players: surviving the night adds each surviving player's morning batch (regardless of hideout or visiting trader) and night deaths deduct from the shared pool. Off restores per-player morning trader reputation. |
| `SharedLivesEnabled` | `true` | Host settings > Shared lives. Hard and Nightmare runs share one party life pool scaled by party size. Off gives each player their own personal batch of lives. |
| `MaxPeerDamage` | `200` | The host clamps peer-reported attack / friendly-fire damage to this maximum per hit (anti-grief). Separately, each peer has a fixed hit budget (250 hits/s with a burst of 500, 4500 damage/s with a burst of 9000): a flamethrower on a pack or shotgun pellets apply in full, sustained spam is rejected. |
| `NightMonsterMultiplier` | `1` | Host: how many night monsters come to each hideout compared with vanilla (1 = vanilla, up to 10; Host settings offers x1, x1.5, x2, x3, x4, x5, x7 and x10). Raises how many of each kind may be out at once and how fast they come. Applies at once, also mid-night; works in a solo game too. Worms, shadows and night events are not changed. |
| `NightMonstersPerPlayer` | `true` | Host settings > Scale night by party. Gently scales night monsters past two living players home in a hideout: 1-2 players stay at 1x, 3 players get 1.5x (rounded down, so a spawn of 2 gives 3), 4 get 2x (+0.5x per extra player), multiplied by `NightMonsterMultiplier` and capped at x10. Off gives one share per occupied hideout. Changes apply mid-night, and upgrades retain the host's saved setting. |
| `SharedDrag` | `true` | Experimental: other players can take hold of a body another player is dragging (E on it), up to four in all, and move it together: walking the same way, 1.75 times a lone player's speed for two, about 2.33 for three, 2.8 for four; held still pulling apart. When the dragger lets go, the first co-holder drags on and the others let go. Everyone holding needs it on; with it off here, this machine neither joins nor accepts co-holders. |
| `MapPingRequiresNav` | `true` | Host: a map ping only reaches far players carrying a navigation device (a vanilla map item, or the Reoccurring Nightmare Military Navigation Device / GPS). Players within `MapPingNearDistance` of the pinger see it outright. Applies in vanilla and Nightmare alike. Off: every ping reaches everyone as before. The host's value decides; keep the same on all machines. Host settings > Map pings need nav. |
| `MapPingNearDistance` | `1300` | Host: players within this many game units of the pinger see the ping outright (1300 is about a shout's carry); farther players need a navigation device. The host's value decides. Host settings > Ping near distance. |
| `WalkieWorkbenchLevel` | `3` | Workbench level that crafts the walkie-talkie (1-5, uses the highest bench level when higher than any bench). 1 keeps the old easy recipe, 3 moves it past the hotbar upgrades. Each player uses their own value. Multiplayer > Settings > Walkie bench level. |
| `PeerMovementVolume` | `0.85` | Volume of other players' movement on this machine: footsteps, clothes rustle, dodge and landing steps (0..1). Their other sounds (shots, hits, tools) are not affected. |

## Voice

Voice is recorded with the game's own microphone input and sent as super-wideband Opus (24 kHz,
20 ms packets, about 36 kbit/s, managed code inside the mod: no extra file), so it needs no Steam
client and works in LAN and Steam sessions alike. Packets pass through an 8-slot reorder and
adaptive jitter buffer with in-band FEC and lock-free playout. Most of these are set in
Multiplayer > Settings > Voice (plus Voice controls, Audio & HUD, and Players).

| Key | Default | Meaning |
|-----|---------|---------|
| `VoiceEnabled` | `true` | Proximity and walkie voice chat. |
| `VoiceMode` | `ptt` | `ptt` is push-to-talk (`VoicePttKey`); `open` sends whenever the RNNoise VAD / floor gate detects speech. |
| `VoiceDefaultLevel` | `Normal` | Starting voice projection level: `Whisper`, `Normal`, or `Shout`. |
| `VoicePttKey` | `V` | Unity `KeyCode` name for push-to-talk (`None` disables). |
| `VoicePadTalkButton` | `DpadLeft` | Controller button or chord for push-to-talk, press-to-bind in Settings > Voice > Voice controls (`Off` disables). |
| `VoiceLevelKey` | `Z` | Unity `KeyCode` name to cycle voice projection (`Whisper -> Normal -> Shout -> Whisper`; `None` disables). |
| `VoicePadLevelButton` | `DpadRight` | Controller button or chord to cycle voice projection (`Off` disables). Press-to-bind in Settings > Voice > Voice controls. |
| `VoiceMuteKey` | `None` | Optional Unity `KeyCode` name to toggle microphone self-mute (`None` disables). |
| `VoicePadMuteButton` | `None` | Optional controller button or chord to toggle microphone self-mute (`Off`/`None` disables). |
| `VoiceOpenMicSensitivity` | `0.5` | Open-mic voice gate sensitivity (`0` strict .. `1` sensitive for quiet speech). Settings > Voice > Audio & HUD. |
| `VoiceHudMode` | `auto` | Subtle center-bottom fade text when switching voice level or mute (and radio caller): `auto` or `off`. |
| `VoiceVolume` | `1` | How loud other players' voices are heard, as a multiplier: 0 muted, 1 calibrated default, up to about 16 (+24 dB). The Voice screen's slider is in dB: left end muted, middle 0 dB, right end +24 dB, 1 dB steps. Above 1 the voice is raised ahead of its limiter, so peaks stay under full scale. |
| `VoiceRadioVolume` | `1` | How loud walkies are, on top of `VoiceVolume`: talk heard on a radio, its static, beeps, squelch and knob clicks. Same scale and slider as `VoiceVolume`. |
| `VoiceGain` | `1.4` | Gain applied to received voice, on top of the calibrated speech-leveled baseline (loud peaks and close shouts are look-ahead limited, not clipped). |
| `VoiceRadioTalkKey` | `Mouse1` | Unity `KeyCode` name for talking on the walkie, held with it in hand. `Mouse1` is right mouse, `Mouse3` and `Mouse4` the side buttons. Settings > Voice > Voice controls. On a controller the game's Aim talks. |
| `VoiceRadioPowerKey` | `B` | Unity `KeyCode` name for the walkie's on/off knob; it turns only with the walkie in hand. On a controller the game's Attack turns it. |
| `VoiceMicDevice` | empty | Microphone to talk into, by the name the game lists it under; empty for the system default. A device that is not plugged in falls back to the default. |
| `VoiceMicVolume` | `1` | Microphone volume, as a multiplier: 0 muted, 1 as recorded, up to about 16 (+24 dB); the Voice screen's slider is in dB like `VoiceVolume`. No longer alters how far your voice carries or creature alert radii. |
| `VoiceNoiseSuppression` | `true` | Clean your microphone before it is sent, with RNNoise 0.2 (48 kHz managed code): suppresses fans, hum, hiss, keys and clicks while supplying neural speech probability to the open-mic gate and vocal leveler. Settings > Voice > Audio & HUD. |
| `VoiceNoiseSuppressionStrength` | `1.0` | How hard the noise suppression cuts, 0.25 to 3 (Audio & HUD > "Suppression strength", in steps of 0.25). 1.0 is the model as trained (keeps whispers intact); higher cuts more aggressively, lower is gentler. |
| `VoiceNoiseStrengthTuned` | `false` | Internal: lowers an untouched old default suppression strength (`1.5`) to the trained default (`1.0`) once so whispers stay clear. Leave as is. |
| `VoiceRadioWorldSounds` | `true` | Your keyed walkie also sends the sounds around you, each as loud as it reaches you; music, menu sounds and voice chat are left out. Off: your voice only. What other players' radios send is always played. |
| `VoicePlayerVolumes` | empty | How loud each other player is heard, by the name they go by: `name=volume` entries (0 muted, 1 as recorded, up to about 16 = +24 dB) separated by `|`. Set in Settings > Voice > Players, a dB slider like `VoiceVolume`. |
| `VoiceFullVolumeDistance` | `450` | Scale reference for full-volume voice distance (default `450` = 1x of Whisper 110 / Normal 380 / Shout 700). |
| `VoiceMaxDistance` | `2000` | Scale reference for max voice carry distance (default `2000` = 1x of Whisper 420 / Normal 1550 / Shout 3500). |
| `VoiceRangeDoubled` | `false` | Set by the mod once a file holding the old voice range defaults (150 / 650) was moved to the wider ones. Leave as is. |
| `VoiceRangeExtended` | `false` | Set by the mod once a file holding the old voice range defaults (300 / 1300) was moved to 450 / 2000. Leave as is. |
| `WalkieItemName` | `walkie_talkie` | Inventory item type for the walkie radio. Hold it and hold `VoiceRadioTalkKey` (right mouse by default) to transmit (not while a menu, container, dialogue, map, journal or chat box is open); switched on and charged, it receives anywhere it is carried, and other live walkies play the talk out loud for players near their carriers. |
| `VoiceAlertsEnemies` | `true` | Host: creatures hear players talk when actively speaking, using their chosen voice level (`Whisper` = unheard, `Normal` = 170 units, `Shout` = 520 units). Silent push-to-talk holds do not alert creatures. Also in Host settings. |
| `WalkieAlertsEnemies` | `true` | Host: a walkie playing radio talk is a sound where its carrier stands (about 160 units in hand, 100 in a pocket). Needs `VoiceAlertsEnemies` too. Off: walkies are silent to creatures. Also in Host settings. |

## Logging

See [`LOGGING.md`](LOGGING.md) for what each preset prints.

| Key | Default | Meaning |
|-----|---------|---------|
| `LogPreset` | `Dev` | `Dev` logs every category plus `LegacyInfo` dumps and `[Perf]`, and is the minimum: `Public` and `Support` are read as `Dev`. `Trace` is maximum capture. Restart after changing it. |
| `LogMinLevel` | `Event` | `Error`, `Warn`, `Event`, `Info` or `Trace`. `LegacyInfo` runs on `LogPreset` Dev or Trace. |
| `LogExtraCategories` | empty | Extra Event categories on top of the preset, comma separated: Core, Network, Session, Combat, Entity, Physics, Container, World, AI, Dream, Death, Audio, UI, Save. |
| `LogTraceCategories` | `none` | Categories allowed to emit Trace when the preset is not full Trace, or `none`. |
| `LogRateLimitSeconds` | `1` | Minimum seconds between identical `TraceRate` keys (spam guard). |
| `LogRedactPaths` | `false` | Strip absolute paths to file names in log lines (safer for pastebins). |
| `LogRedactIPs` | `true` | Mask IPv4 addresses in log lines. Set false to see full IPs on your own LAN. |
| `LogIncludeStacks` | `true` | Include full exception stacks on Error (always on for Dev and Trace). |

## Debug

| Key | Default | Meaning |
|-----|---------|---------|
| `VerboseLogging` | `false` | Legacy switch: with `LogPreset=Public` it forces Trace. |
| `VerboseLightSync` | `false` | Transition-only light sync logs (flare/flash on/off, join bulk). |
| `VerboseEntitySync` | `false` | Deep entity sync logs (anim, interpolation, hit reaction, damage, spawn/despawn), rate-limited. Also enables Entity/Combat/AI Trace below the Trace preset. Turn on for dual-box diagnosis. |
| `FreeCursorForDualBox` | `false` | Force `Cursor.lockState = None` (skip vanilla Confined). Linux dual-box testers on Hyprland/Wayland with a Wine/Proton SecondDarkwood set this to `true`: Confined ClipCursor traps the mouse and the blur-release can freeze the Wine window. The game's own cursor (camera look, aim, throws) is still held inside the window as the confine would, so the camera cannot run past vanilla's look distance. Leave false for normal single-window play. |
| `PerfProbe` | `false` | Co-op frame-cost probe: per-frame timing plus a `[Perf]` line every 2 s while connected. Always on (every install logs at Dev or Trace). |
| `DesyncCheck` | `true` | Desync checker: the host sends each client a fingerprint of the world state they should share (clock, flags, doors, containers, nearby creatures and items, players...). The client compares it with its own and logs a difference that lasts two checks in a row as a `DESYNC` line, and `resolved` when it goes away; the host log gets the same lines tagged with the client. Needs the host's setting on; a client with it off ignores the digests. |
| `DesyncCheckIntervalSec` | `15` | Seconds between desync checks (clamped 5..300). |
