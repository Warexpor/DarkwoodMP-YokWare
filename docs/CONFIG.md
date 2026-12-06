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
  `MapPingRequiresNav` and `MapPingNearDistance`, and before hosting `MaxPlayers`, `SteamLobbyType`, `ConnectPort` and `HostPassword`.
- **Multiplayer > Host** edits `HostAddress` and `ConnectPort`.
- **Multiplayer > Join** edits `ConnectAddress`, `ConnectPort`, `HostPassword` and
  `SteamLobbyId`.

A change applies at once and is written to the file. Each settings screen has **Apply**
and **Revert to default** (the screen's own keys back to the defaults below). Leaving a
screen with a change to `PlayerName`, `VoiceEnabled` / `VoiceMode` or, while hosting, a
rule not applied asks "Do you wish to apply these changes?"; No puts those back. Other
changes are kept without asking.

## Network

| Key | Default | Meaning |
|-----|---------|---------|
| `ConnectAddress` | `127.0.0.1` | Host address of Multiplayer > Join (Address), used by Connect. |
| `HostAddress` | empty | LAN host: the IPv4 address the other players reach this computer at (a VPN adapter, a forwarded public address), typed in Multiplayer > Host (Address). Shown as "Your address" and handed to the players for reconnects. Empty means it is found from the network cards. The host listens on every address either way. |
| `ConnectPort` | `7788` | Default UDP port for hosting and joining on LAN (1-65535; out-of-range values are clamped with a warning). |
| `HostPassword` | empty | Optional join password. Empty means open LAN. Host and every client must match. Also used as the Steam lobby connection key. |
| `SteamLobbyId` | empty | Steam lobby id (ulong) for Multiplayer > Join > Steam friends > Join the lobby. The host fills it in when creating a Steam lobby. Friends can also join through the Steam invite overlay. |
| `SteamLobbyType` | `friends` | Steam host lobby visibility: `friends`, `public` or `private`. |
| `PlayerName` | `Player` | Name the other players see: over your character, in chat and on map pins. Left at `Player`, a Steam player goes by their Steam name. |
| `ChatEnabled` | `true` | Co-op text chat. Ctrl+C opens the input, Enter sends, Esc closes. Gameplay input (movement, hotbar, walkie) is held while typing. |
| `StuckRecoveryButton` | `false` | Shows "Back to my hideout" in the pause menu's Multiplayer screen, which puts the player at its hideout's bed when stuck where it cannot walk out (an empty location copy). Off by default so it is not a free trip home; turn on in Multiplayer > Settings ("Stuck button") when needed. |
| `ShowPlayerNames` | `pointed` | When other players' names show over them: `pointed` (when the cursor is on them), `always` (while you can see them) or `off`. |
| `ShowPlayerHealth` | `true` | Pointing the cursor at another player shows their health in the vanilla hover health bar (the one creatures, doors and barricades get), within reach and in sight. Multiplayer > Settings, "Players' health". |
| `MaxPlayers` | `8` | Maximum players including the host. |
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
| `SharedTraderReputation` | `true` | Host settings > Shared reputation. Trader reputation is shared across all traders and all players: surviving the night adds each surviving player's morning batch (regardless of hideout or visiting trader) and night deaths deduct from the shared pool. Off restores per-player morning trader reputation. |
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

Voice is recorded with the game's own microphone input and sent as Opus (16 kHz, about
30 kbit/s, managed code inside the mod: no extra file), so it needs no Steam client and
works in LAN and Steam sessions alike. A packet lost on the way is filled in from the next one. Most of these are
set in Multiplayer > Settings > Voice.

| Key | Default | Meaning |
|-----|---------|---------|
| `VoiceEnabled` | `true` | Proximity and walkie voice chat. |
| `VoiceMode` | `ptt` | `ptt` is push-to-talk (`VoicePttKey`); `open` sends whenever you speak (a gate that follows the room's own noise). |
| `VoicePttKey` | `V` | Unity `KeyCode` name for push-to-talk. |
| `VoicePadTalkButton` | `DpadLeft` | Push to talk on a controller, held: `DpadLeft`, `DpadRight`, `LeftStick`, `RightStick` or `Off`. Every controller button has a vanilla action in play, so the button also does its own (by the default layout: next thing under the cursor, next skill, reload, dodge). Settings > Voice > Controller talk button. |
| `VoiceVolume` | `1` | How loud other players' voices are heard, as a multiplier: 0 muted, 1 as recorded, up to about 16 (+24 dB). The Voice screen's slider is in dB: left end muted, middle 0 dB, right end +24 dB, 1 dB steps. Above 1 the voice is raised ahead of its limiter, so it gets louder with its peaks still under full scale. |
| `VoiceRadioVolume` | `1` | How loud walkies are, on top of `VoiceVolume`: talk heard on a radio, its static, beeps, squelch and knob clicks. Same scale and slider as `VoiceVolume`. |
| `VoiceGain` | `1.4` | Gain applied to received voice, on top of the built-in level (loud peaks are soft-limited, not clipped). |
| `VoiceRadioTalkKey` | `Mouse1` | Unity `KeyCode` name for talking on the walkie, held with it in hand. `Mouse1` is right mouse, `Mouse3` and `Mouse4` the side buttons. Settings > Voice > Radio talk key. On a controller the game's Aim talks. |
| `VoiceRadioPowerKey` | `B` | Unity `KeyCode` name for the walkie's on/off knob; it turns only with the walkie in hand. On a controller the game's Attack turns it. |
| `VoiceMicDevice` | empty | Microphone to talk into, by the name the game lists it under; empty for the system default. A device that is not plugged in falls back to the default. |
| `VoiceMicVolume` | `1` | Microphone volume, as a multiplier: 0 muted, 1 as recorded, up to about 16 (+24 dB); the Voice screen's slider is in dB like `VoiceVolume`. Turned far up, peaks are bent under full scale (soft ceiling) and sound harsher. It is also how loud you count for how far your voice carries. |
| `VoiceNoiseSuppression` | `true` | Clean your microphone before it is sent, with RNNoise 0.2: a trained model that tells speech from noise, in managed code (no extra file, the same on every install). Fans, hum, hiss and the room's tone go down by 60 dB and more within the first second; keys, clicks and clatter in pauses nearly as far, and under speech they are cut between the voice's harmonics. It works on the mic at 48 kHz before the mic volume, on a thread of its own (about a tenth of one CPU core while the mic runs), and adds about 30 ms of delay. Limit: another person's voice or a television is speech to it and passes. Off: the mic as recorded. Settings > Voice > Noise suppression. |
| `VoiceNoiseSuppressionStrength` | `1.5` | How hard the noise suppression cuts, 0.25 to 3 (Voice > "Suppression strength", in steps of 0.25). Each band's cut in dB is this many times what the model gives: 1 is the model as trained, higher takes out more (keys, clicks, noise that leaks through while you talk) and makes quiet speech thinner, lower is gentler. |
| `VoiceRadioWorldSounds` | `true` | Your keyed walkie also sends the sounds around you, each as loud as it reaches you; music, menu sounds and voice chat are left out. Off: your voice only. What other players' radios send is always played. |
| `VoicePlayerVolumes` | empty | How loud each other player is heard, by the name they go by: `name=volume` entries (0 muted, 1 as recorded, up to about 16 = +24 dB) separated by `|`. Set in Settings > Voice > Players, a dB slider like `VoiceVolume`. |
| `VoiceFullVolumeDistance` | `450` | Distance (game units; a body is about 40 across) within which a shout is at full volume; quieter speech a shorter way. |
| `VoiceMaxDistance` | `2000` | Distance (game units) a shout carries before it is silent. Normal speech carries about three quarters of it, a whisper about a third (the loudness is measured on the talker's machine). |
| `VoiceRangeDoubled` | `false` | Set by the mod once a file holding the old voice range defaults (150 / 650) was moved to the wider ones. Leave as is. |
| `VoiceRangeExtended` | `false` | Set by the mod once a file holding the old voice range defaults (300 / 1300) was moved to 450 / 2000. Leave as is. |
| `WalkieItemName` | `walkie_talkie` | Inventory item type for the walkie radio. Hold it and hold `VoiceRadioTalkKey` (right mouse by default) to transmit (not while a menu, container, dialogue, map, journal or chat box is open); switched on and charged, it receives anywhere it is carried, and other live walkies play the talk out loud for players near their carriers. |
| `VoiceAlertsEnemies` | `true` | Host: creatures hear players talk. Speech louder than a murmur is a sound at the talker's position (vanilla `Character.alertInArea`): normal speech about as far as a walking step, a shout farther than running; a whisper is not heard. A walkie playing radio talk is a small sound (160 units) where its carrier stands. Also in Host settings. |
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
