# DarkwoodMP — YokWare Branch

Host-authoritative co-op multiplayer mod for **Darkwood** (vanilla 1.4.2 and Reoccurring Nightmare v1.1g). One player hosts their campaign and friends join the same forest, nights, and story over LAN or Steam.

| | |
|---|---|
| Product | YokWare Branch **0.9.45-RO** |
| Wire | Horde protocol **94** |
| Players | Up to 16 (`MaxPlayers`, default 8, host included) |
| Transport | LAN (LiteNetLib) or Steam lobbies (SteamNetworkingSockets) |
| Loaders | BepInEx 5.x or MelonLoader 0.7.x |
| License | GPLv3 ([LICENSE](LICENSE)) |
| Authors | Warexpor and Yokyy |

All players in a session must run the same mod version; joining with a mismatch displays both versions.

---

## How co-op works

- **Shared world, host authority.** The host runs the simulation, AI, story, clock, and world save. Items are unique, containers and doors open for everyone, and story choices, journal entries, NPCs, and workbenches are shared.
- **Personal characters.** Each player keeps their own inventory, health, skills, level, recipes, and home hideout. Trader reputation is shared by default, with a Host settings toggle (`Shared trader reputation`) for per-player morning trader standing.
- **Adapted single-player rules.** Menus protect the player instead of pausing the world (the world pauses only when everyone opens the pause menu). Dying at night lets you spectate until morning instead of ending the night for everyone. Each player plays their own prologue; dreams pull the whole party together.
- **Built-in voice, radio, and chat.** Proximity voice chat works over both LAN and Steam without needing a Steam client, plus craftable walkie-talkies (level 3 workbench by default: 2 scrap, 1 wire) and text chat.

See [docs/HOW_COOP_WORKS.md](docs/HOW_COOP_WORKS.md) for the full co-op rulebook.

---

## Install

Use one loader per Darkwood installation. Download the matching archive (`BepInEx` or `MelonLoader`) from [GitHub Releases](https://github.com/Warexpor/DarkwoodMP-YokWare/releases) or build from source below.

### BepInEx (recommended)

1. Install BepInEx 5.x for your Darkwood build (Windows or Linux native).
2. Extract `DarkwoodMP.Mod.dll` and `LiteNetLib.dll` into `Darkwood/BepInEx/plugins/`.
3. Launch Darkwood. On Linux with Steam, set launch options to `./run_bepinex.sh %command%`.

### MelonLoader

1. Install MelonLoader 0.7.x for Darkwood.
2. Extract `Mods/DarkwoodMP.Mod.dll` and `UserLibs/LiteNetLib.dll` into your `Darkwood/` folder.
3. Launch Darkwood. Under Wine/Proton, set Steam launch options to `WINEDLLOVERRIDES="winhttp,version=n,b" %command%` (MelonLoader 0.7.4+ uses `winhttp.dll`; 0.7.0–0.7.3 used `version.dll`).

Open **MULTIPLAYER** on the title screen to verify the installed version at the bottom of the menu.

---

## Playing

Open **MULTIPLAYER** from the title screen or pause menu:

- **Host:** Choose **Host > Local network** or **Steam**, then pick a profile. You can also open an active campaign via **Host this game** in the pause menu. Only the host saves the world; every player's copy and character save with it.
- **Join over LAN:** Choose **Join**, enter the host's IP (default port `7788`) and optional password, then **Connect**. GOG and Epic copies have no Steam integration and always join over LAN.
- **Join over Steam:** Use **Join > Steam friends**, accept a Steam invite, or paste a lobby ID.
- **Profiles on join:** Joining downloads the host's world into whichever of your 5 profile slots you pick (occupied slots ask before overwriting). Your character is backed up separately and restored when you rejoin.
- **Reoccurring Nightmare v1.1g:** Install the overhaul separately, open **Multiplayer**, choose **Enable on next launch**, and restart. Everyone needs matching overhaul files and the same YokWare release.

### Controls

| Key | Action |
|---|---|
| **Esc** | Pause menu & **MULTIPLAYER** settings |
| **F4** | Spectate other players (while alive or dead at night) |
| **Ctrl+C** | Text chat (`Enter` sends, `Esc` closes) |
| **RMB / wheel / double-click** (on map) | Place/erase map pin, cycle mark, write label |
| **Middle mouse** (on map) | Ping location for the party |
| **V** | Push-to-talk voice chat |
| **Z** | Cycle voice projection Whisper / Normal / Shout (rebindable) |
| **Right mouse** (holding walkie-talkie) | Talk on radio (rebindable) |
| **B** / **R** (holding walkie-talkie) | Toggle radio power / replace 9V battery |
| **F3** | Extra save slots (with the optional `YokWare.ManualSaves` add-on) |

Settings live in `com.yokware.branch.cfg` (`BepInEx/config/` or `UserData/YokWare/`); most can be changed in-game under **Multiplayer > Settings** and **Host settings**. See [docs/CONFIG.md](docs/CONFIG.md) for every key.

### Reporting a bug

Grab `BepInEx/LogOutput.log` (or `MelonLoader/Latest.log`) from **every** player immediately after the issue, before relaunching the game, along with who hosted and what happened. See [docs/LOGGING.md](docs/LOGGING.md) for log presets and troubleshooting.

---

## Building from source

Requires the **.NET 8 SDK** (mod targets `net471`; tests target `net8.0`) and a local Darkwood installation.

1. Create a gitignored `DarkwoodMP.Mod/GamePath.local.props` pointing to your Darkwood folder (optional `SecondPlugins` / `ThirdPlugins` auto-deploy to extra local installs for multi-box testing):

```xml
<Project>
  <PropertyGroup>
    <GameDir>C:\Program Files (x86)\Steam\steamapps\common\Darkwood</GameDir>
  </PropertyGroup>
</Project>
```

2. Build the mod (add `-p:SkipDeploy=true` to skip copying DLLs into `GameDir`):

```bash
dotnet build DarkwoodMP.Mod -c Release -p:Loader=BepInEx
dotnet build DarkwoodMP.Mod -c Release -p:Loader=MelonLoader
```

3. Run the unit tests (no game install required):

```bash
dotnet test DarkwoodMP.PathB.Tests -c Release
```

Optional projects in the solution: `DarkwoodMP.ManualSaves` (F3 extra save slots add-on) and `DarkwoodMP.EntitySpawner` (F5 debug creature spawner). Release archives are built with `scripts/pack-release.ps1` or `scripts/pack-release.sh`.

---

## Documentation

| Document | Contents |
|---|---|
| [docs/HOW_COOP_WORKS.md](docs/HOW_COOP_WORKS.md) | Full co-op design and gameplay rules |
| [docs/CONFIG.md](docs/CONFIG.md) | Every config key and default value |
| [docs/LOGGING.md](docs/LOGGING.md) | Log presets, perf probes, and bug reporting |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Source layout, wire protocol, and contributor rules |
| [CHANGELOG.md](CHANGELOG.md) | Release notes for `0.9.x` |
| [CONTRIBUTORS.md](CONTRIBUTORS.md) | Co-authors, lineage, and PR guidelines |

---

## Credits & License

Co-authored by **Warexpor** and **Yokyy** ([CONTRIBUTORS.md](CONTRIBUTORS.md)). Built with BepInEx, MelonLoader, Harmony, and LiteNetLib.

- Radio sound effects: CC0 Freesound recordings ([SOURCES.md](DarkwoodMP.Mod/Resources/Radio/SOURCES.md)).
- Noise suppression: RNNoise 0.2 by Jean-Marc Valin, C# port under BSD license ([SOURCES.md](DarkwoodMP.Mod/Resources/RnNoise/SOURCES.md), [COPYING.txt](DarkwoodMP.Mod/Resources/RnNoise/COPYING.txt)).
- Voice codec: Concentus (managed Opus port by Logan Stromberg) under BSD license ([SOURCES.md](DarkwoodMP.Mod/ThirdParty/Concentus/SOURCES.md), [LICENSE.txt](DarkwoodMP.Mod/ThirdParty/Concentus/LICENSE.txt)).

Darkwood is developed by Acid Wizard Studio. This is an unofficial fan mod requiring a legal copy of the game. Licensed under **GPLv3** ([LICENSE](LICENSE), [COPYRIGHT](COPYRIGHT)).
