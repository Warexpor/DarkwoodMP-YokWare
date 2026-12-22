# How YokWare co-op works

Darkwood is a single-player game. Almost every system in it assumes one player:
`Player.Instance`, one clock, one save, one bag, one camera, one set of story
choices. YokWare Branch turns it into a co-op game for two or more players (up to
8 by default). This document explains how: the design philosophy, the rules every
system follows, what each player can and cannot do, what is shared, what is
personal, what is duplicated or scaled for the party, and what is still open.

It describes the current build. The version, the wire protocol and the install
steps are in the [README](../README.md). What changed and when is in the
[CHANGELOG](../CHANGELOG.md). Related documents:

| Document | What it covers |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | Source layout, wire format, dispatch, patch and test rules (for contributors) |
| [CONFIG.md](CONFIG.md) | Every config key and its default |
| [LOGGING.md](LOGGING.md) | Log presets and what to send for support |

**Status note.** "Code covered" and "works" are not the same thing here. A rule in
this document is how the code is meant to behave. It counts as verified only after
a dual-box (or three-player) playtest. The CHANGELOG marks each release as
playtested or not.

---

## Contents

1. [Philosophy](#1-philosophy)
2. [The single-player problem and the toolbox](#2-the-single-player-problem-and-the-toolbox)
3. [Who owns what](#3-who-owns-what)
4. [Sessions: hosting, joining, saving, leaving](#4-sessions-hosting-joining-saving-leaving)
5. [Time, pause and the clock](#5-time-pause-and-the-clock)
6. [Night, morning and hideouts](#6-night-morning-and-hideouts)
7. [Death, spectating and difficulty](#7-death-spectating-and-difficulty)
8. [Enemies and AI](#8-enemies-and-ai)
9. [Player combat and friendly fire](#9-player-combat-and-friendly-fire)
10. [Items, containers, trade and crafting](#10-items-containers-trade-and-crafting)
11. [Story: flags, events, examinables, chapters](#11-story-flags-events-examinables-chapters)
12. [Dialogue](#12-dialogue)
13. [Dreams](#13-dreams)
14. [Prologue, tutorial and ending](#14-prologue-tutorial-and-ending)
15. [Locations and travel](#15-locations-and-travel)
16. [World objects: doors, lights, fire, traps](#16-world-objects-doors-lights-fire-traps)
17. [Seeing and hearing other players](#17-seeing-and-hearing-other-players)
18. [Balancing for the party](#18-balancing-for-the-party)
19. [What players cannot do](#19-what-players-cannot-do)
20. [Known gaps and parked items](#20-known-gaps-and-parked-items)
21. [Rules for contributors](#21-rules-for-contributors)

---

## 1. Philosophy

These are the principles every decision in the mod is measured against. When two
of them pull in different directions, the order below is roughly the priority.

### One world, one host

The host's game **is** the world. The host runs the simulation: enemy AI,
spawners, combat damage, story events, the clock, weather, night scenarios and the
world save. Clients do not run a second copy of any of that. They send requests
("I opened this door", "I hit this dog", "I took this item"), the host checks them
against its own world, applies them, and tells everyone the result.

This is the only model that stays consistent with 3 or more players. Anything a
client decided on its own in earlier builds drifted or duplicated: two copies of a
spawned enemy, two copies of a looted item, two different night events.

### The client must feel like the host

A client should barely notice it is not the host. Enemies, deaths, corpses, doors,
lights and sounds should look and behave the way they do for the host. The client
presents the host's result smoothly; it does not run a thinner, laggier version of
the game. When latency makes that impossible (dodging an enemy swing, for example),
the mod moves the decision to the player who would feel it (see "defender decides"
in [section 8](#8-enemies-and-ai)) instead of accepting a worse experience for
clients.

### The world is shared, the hero is personal

- **Shared:** everything in the world. Items are unique: there is one sister's key,
  one shotgun in that crate, one door. What one player opens is open for everyone;
  what one player takes is gone for everyone. Story flags, NPC states, the journal,
  the workbench level and the clock are shared.
- **Personal:** the player character. Each player has their own bag and hotbar,
  health, skills, level, recipes, home oven and respawn point, and standing with
  the morning traders. A player's progress is not overwritten by the host's.

When a rule is unclear, the first question is: "is this a fact about the world, or a
fact about one player?"

### Three or more players must really work

Nothing is designed for "host plus one client". State is keyed by player id, host
fan-out reaches every peer, and every rule is checked with a third player joining
late, standing somewhere else, or racing the other two for the same thing.

### Vanilla parity first

The decompiled game is the reference. Before adding co-op handling for a mechanic,
we read how vanilla does it and keep that behaviour wherever one player is
involved. The mod only changes a mechanic where vanilla's single-player assumption
breaks with several players, and then changes as little as possible.

Corollary: the decompile contains dead mechanics the shipped game never uses (there
is no hunger, and there is no sleeping or time skip). Before building around a
mechanic, confirm the game actually calls it and that its text exists in the
language files. Dead mechanics are left alone.

### Never crutch

No magic tighter ranges, forced 2D audio, swallowed exceptions, "retry and hope",
or patches that hide a symptom. Every fix finds the real cause (a wrong setting, a
double code path, a lifecycle kill, a gate that disagrees with the game's own
range) and fixes that. A symptom patch ships as a bug.

### Trust-limited co-op, not anti-cheat

The host validates what clients send: positions must be finite, attackers must be in
range and alive, damage is clamped, item takes are checked against the host's own
container, trades against the host's own stock. That stops bugs and casual griefing
from breaking the shared world. It is not a defence against a determined cheater;
the mod is meant for friends.

### Cosmetic divergence is a last resort

"The client must feel like the host" wins over this rule. By default a client sees
exactly what the host sees, cosmetics included: sprite tints, idle animation
phases, the order of examine descriptions and any other visual rolled from a local
random number generator. Usually that only takes a shared seed or the rolled value
on the wire.

A peer may differ only when there is really no way to make it match, for example
when the value is rolled inside engine code the mod cannot reach, or when matching
it would break something a player can act on. Being cheaper to skip is not a
reason. Each accepted divergence is written down with why it cannot be matched, and
it must never touch gameplay, collisions or the story.

---

## 2. The single-player problem and the toolbox

Most co-op work in this mod is one of a handful of techniques. Knowing them makes
the rest of this document easier to read.

| Technique | When it is used | Examples |
|---|---|---|
| **Host-only, client suppressed** | The thing is world state and must happen exactly once. Clients skip the vanilla method (Harmony prefix) and receive the result. | Spawners, enemy AI, random events, world generation, loot rolls, the clock, one-shot story events |
| **Request, validate, broadcast** | A client acts on the world. | Doors, container takes, pickups, attacks, trades, generator switches, gasoline |
| **Host replays the client's action** | The action runs complex vanilla code that only the host may run for the world. The client does it locally for itself, the host re-runs it silently for the world. | Dialogue outcomes, examining objects |
| **Per-player instance** | Vanilla does it for "the player", and every player should get their own. | Prologue, morning reward, home oven, hints and one-shot "lessons" |
| **One for every player** | A unique item would block everyone except its holder. | Chapter 2 oxygen tanks (a set per source, carried like any item) |
| **Party check** | Vanilla asks "does the player have X?" for a unique item. With one shared world, any player holding it counts. | Event "has item" requirements |
| **Arbitration (first come, first served)** | Two players race for one thing. The host picks the winner and the loser is refused cleanly (and refunded). | Container slots, ground pickups, hand-ins of shared story items, one speaker per NPC |
| **Defender decides** | Latency makes the host's judgement wrong for the player being affected. | Enemy attacks on clients |
| **Stand-ins fed into vanilla checks** | Vanilla only knows `Player.Instance`. Remote players exist on the host as stand-in bodies (`RemotePlayerProxy`) and are run through the same vanilla checks. | Enemy sight and targeting, "in sight of player" triggers, birds, the porter, the banshee |
| **Scoping** | The same object name exists in two worlds (overworld and a dream, two hideouts). Lookups are scoped to the right pad or location instead of by name. | Dream pads, location pads |
| **Rewrite** | A vanilla outcome makes no sense with a party. | A permadeath death becomes the shared death model; the enemy reset on death runs only when nobody is alive |
| **Shared seed** | Cosmetic randomness every machine rolls itself: the roll runs on a seed from the object's identity, stored with the save. | Sprite tints and flips, animation picks, vine rotations, parallax drift |
| **Leave it alone** | Dead code, or cosmetic randomness that really cannot be matched (see "Cosmetic divergence is a last resort"). | Hunger, time skip |

---

## 3. Who owns what

### Shared (one copy, the host is authoritative)

- The world itself: terrain, locations, objects, everything generated by the host.
- Items in the world: containers, ground items, death bags, traps, placed objects.
- Story flags and GameEvents (except the per-player flags listed below).
- NPC state: alive or dead, attacked, portraits, story reputation.
- The journal: notes, keys and journal items (sister's key, church box, eggs).
- The workbench level and the materials pile on it.
- Trader stock.
- Doors, barricades, windows, generators and their fuel, lamps, fires.
- The clock and weather. Scheduled and scripted rain reach players who are
  outside even when the host is inside an underground location.
- The map: every piece any player reveals (trails, places, locations marked by a map
  bought or found) shows on everyone's map.
- The party map board: every pin and ping any player puts on the world map (see
  "Party map board" below).
- Game settings that affect balance: difficulty, friendly fire, loot sharing.

### Personal (each player has their own)

- Bag, hotbar and everything in them.
- Health, darkness, status effects, burning.
- Skills, level, level-up dream slots, recipes, craft-limit counters.
- Home oven and respawn point.
- Standing with the hideout's morning traders (the Trader, the Three). Standing with
  every other NPC is shared, the ones who trade included.
- Per-player flags: anything named `player_in*`, `player_at*` or
  `player_entering*`, help popups, the first oven talk, "survived the night".
- Hints, thought lines and one-shot "lessons" (recipes or journal pages taught by
  a hideout event): each player gets them once.
- The prologue.
- Camera, field of view and audio listener.

### Party map board

The world map carries one board of pins for the whole party, kept by the host and
saved with the host's world (`dwmp_map_pins.json` next to the save; every player
keeps a copy, so a player promoted by host migration still has it). A pin has a
stamp (Mark, Danger, Loot, Shelter, Camp, Grave, drawn in the map's own ink), a
glow in its owner's colour, the day it was placed and an optional label.

- Right click places the chosen stamp, or erases the pin under the cursor (any
  player may erase any pin: it is one shared map).
- The mouse wheel picks the stamp, or restyles the pin under the cursor. The chosen
  stamp is not drawn under the cursor all the time: the first wheel notch brings it
  up for a moment (with its name at the bottom of the map), the next ones change it.
- A double click on a pin writes a label on it.
- The texts are the game's own: a hovered pin is described by the map's location
  popup (stamp, label, who placed it and on which day), labels and the one line of
  controls at the bottom are in the hover-label font.
- Middle click (or Shift + right click) pings a spot: it pulses on the map of every player it reaches
  for 25 seconds, and players with the map closed see "<name> pinged the map".
  By default only nearby players see it outright (within shouting distance,
  `MapPingNearDistance`); farther players need a navigation device carried (a
  vanilla map item, or the Reoccurring Nightmare Military Navigation Device / GPS).
  This gate applies in vanilla and Nightmare alike.
  Set `MapPingRequiresNav` off for the old free ping. The host's values decide.
- A ping from another player shows as a `[Map]` line in the chat (not over the player). A new pin shows no chat line.
- Only the world map of the current chapter has pins (not the prologue map).
  Clients ask the host, the host numbers each pin and tells everyone, so two pins
  on one spot are never mixed up. An owner is a hash of their install key: the
  same player keeps their pins and colour across sessions.

Each client's personal state is saved as a character snapshot on its own disk and
on the host, so a returning player gets their own character back, not the host's.

### Duplicated or scaled for the party

- **Oxygen tank:** each tank source gives a set, one per player (see [section 10](#10-items-containers-trade-and-crafting)).
- **Hideout fuels:** taking one gives the taker a stack multiplied by party size
  ([section 18](#18-balancing-for-the-party)).
- **Black chompers in dreams:** one extra per extra player
  ([section 18](#18-balancing-for-the-party)).
- **Items in a dream's scene and its containers** (the grave meadow's shovel, the
  church ruins wardrobe's axe): each dreamer takes their own ([section 13](#13-dreams)).
- **Morning:** every hideout a living player greets the dawn in gets its own
  morning ([section 6](#6-night-morning-and-hideouts)).

Nothing else is duplicated. Story rewards, unique items and journal items are one
shared copy.

---

## 4. Sessions: hosting, joining, saving, leaving

### Transport

- **LAN:** LiteNetLib over UDP, default port 7788.
- **Steam:** a Steam lobby over SteamNetworkingSockets (friends, public or private;
  join from Join > Steam friends, from the invite overlay or by lobby id). Hosting opens
  Steam's invite window. A LAN host's Host and Multiplayer screens show the address the
  others type in; the host can type its own (VPN, forwarded port).
- Both carry the same messages. All peers must run the same mod build: the
  handshake carries the protocol number and refuses a mismatch. The handshake and the
  Steam lobby also carry the mod version, so the joiner reads which version the host has
  and which they have, and the host gets a chat line that someone was turned away.
- A GOG copy has no Steam, so a Steam host and a GOG client must use LAN.
- An optional `HostPassword` gates both transports (clients enter it in Join > Password,
  stored separately as `JoinPassword`). On Steam it is checked in the
  handshake (lobby data is public to anyone who can see the lobby), and a lobby
  member that never proves it is dropped after 20 seconds.
- Up to 16 players including the host (`MaxPlayers`, default 8).

### Hosting

The host starts or loads a campaign and enters a chapter. A client that connects
before the host is in the world waits ("WAIT HOST") and is served once the host is
ready.

### Joining

1. **Download:** the host zips its world save and sends it in chunks.
2. **Slot pick:** the client chooses one of its 5 profile slots for its copy of the
   host's world. Empty slots are safe; an occupied slot asks for an overwrite
   confirm. A slot that holds a different campaign is marked
   `[DIFFERENT CAMPAIGN]`; one identical to the host's is marked `[SAME AS HOST]`
   and the copy is skipped. The commit is staged and rolled back on failure.
3. **Enter world:** the client loads its copy offline, then reconnects as "already
   in world". The host checks that claim (campaign id and chapter id): a different
   campaign is refused as **WRONG SAVE**, the same campaign in another chapter gets a
   fresh share. A host still on the title screen holds the claim and checks it once it
   is in its world.
4. **Late-join catch-up:** the host sends everything a save file cannot carry: the
   night-death state, the journal, flags, reputation, the hideout, the workbench,
   map discoveries, the clock, traps, lights and generators, location pads,
   dropped items, the night scenario, weather, trader stock, barricades and doors,
   padlocks, death bags, fired story events, the dream session, other players'
   states, and the joiner's own stored character.
5. A player new to this world then plays their own prologue
   ([section 14](#14-prologue-tutorial-and-ending)). A Connect or Steam invite taken by
   hand during one's own prologue is refused: the prologue joins by itself at the wake.

A player on another protocol version is refused with the host's version shown, not a
bare lost connection.

A player joining (or rejoining after a drop) while a dream runs gets the save taken going into
it and is pulled onto its pad; a dream the host's game reloaded into (it quit or dropped
mid-dream) becomes the party's with the first joiner. `AllowJoinDuringDream = false` makes
joins wait until the dream ends. Joins during a dream's entry (movie, prepare, pad spawn) are
always refused. No co-op save is
ever written inside a dream: such a save strands the player on the pad at the next load.

### Saving

- **Only the host saves the world.** Any host save (the game's own, or a slot of the
  optional manual-saves add-on) makes every client save its copy at the same moment
  and send its character snapshot to the host. Every player's character belongs to the
  save it was taken with: an add-on slot keeps its own copy of everyone's character (and
  the co-op records and party map pins of that save), and loading the slot brings
  them back as they were.
  The add-on's Save is greyed out on a
  client. Every machine shows the corner "Saving" notice only when the save that
  started it does (none at the new day's save, as in vanilla).
- A client only writes the world to disk for a host-coordinated save. This
  also applies during reconnect, when the client still owns its character and
  the host still owns the world.
- Loading a save is refused while in a session.
- No saves happen during a prologue, a dream, a held night death or a chapter
  change.
- A host that was promoted by host migration never auto-saves (its world is a
  client copy); it is told the world is saved again at the game's next save.
- Each save of a co-op world also writes `savcos.dat` next to it: the seed of every cosmetic roll on
  a saved object ([section 16](#16-world-objects-doors-lights-fire-traps)). It is part
  of the world download.
- It also writes `savplc.dat`: the container slots a player has put items into. Taking a stored
  stack back never earns the party loot bonus, also after a reload and for a player who joins
  later. A player's drop on the ground is marked the same way; one made since the last save
  gets its mark when the save gives it an id. It is part of the world download too.
- A client's own single-player saves are untouched except the slot it chose for the
  co-op copy. The second install on a dual-box setup uses its own save root.
- Each campaign carries an id. Character snapshots are tied to it, so a snapshot
  from another campaign is never applied (WRONG SAVE).

### Leaving and rejoining

- When a client leaves, the host removes its stand-in, releases anything it held
  (a dragged body, an NPC it was talking to, its night-death mark) and tells the
  others.
- A brief drop retries in the background (soft reconnect) and keeps the same
  player id.
- **Story items do not leave with a player.** If a client is not back within 60
  seconds, the host drops that player's quest items (car parts, violin, hat,
  musician's card) where they stood, or next to the host if they were inside a
  location or dream. When the player returns, a drop that is still lying there is
  taken back, and a drop someone else picked up is removed from the returner's bag.
  Oxygen tanks are dropped too; journal items are not (everyone has them already).
- A player's character (position, bag, health, skills) is stored at real world saves
  (the "saving" indicator). A client also keeps it in its own file when it leaves or
  loses the link, or closes the game while connected. The host's world keeps going
  from the moment the client leaves. A returning player loads their latest
  character at their own spawn. A player without a backup starts fresh. The
  world remains on its normal save schedule.
- Before overwriting a character backup, the previous snapshot is archived under
  `character_history/` in the profile folder (per-chapter anchors, frozen pre-chapter
  snapshots, the last 7 in-game days, and up to 8 rolling snapshots captured on first
  session overwrite, every 5 minutes, or on a chapter/level/skill/item jump). Clients
  can pick any archived backup from **Multiplayer > Restore my character** in the
  pause menu; restoring promotes it to the active backup and syncs it to the host.
- A client loading the host's checkpoint takes its morning state from the host
  after reconnecting. Loading a dawn save does not rerun the morning event on
  the joining copy.
- **Stuck?** "Back to my hideout" in the pause menu's Multiplayer screen puts the
  player at its hideout's bed, out of any location (an empty location copy, a pad
  with nothing on it). It is hidden until the player turns on "Stuck button" in
  Multiplayer > Settings, so it is a way out, not a free trip home.
- A player who stands up (after a load, a join, a respawn) stays lying until the others
  can see it: until a few of their position packets have gone out and, for a joiner,
  until they have been put where they left. The others then see the whole stand-up,
  in step. With nobody to watch nothing waits; a wait that cannot end lets go after
  6 seconds.
- A new character that joins without playing the prologue gets the chapter title over
  black first, as a new game does. They lie through it, for the others too, and stand
  up on the title's beat.

### Chapter change

The host runs the chapter transition. Clients go black, locked and unhurt, receive
the new chapter's world, confirm it, and load together. The new chapter's map does
not exist yet at that point (vanilla makes it at random on the first load), so a
client's first load builds a map of its own; on reconnect it says so and the host
sends its real map, which the client loads. A client that never gets the
world shows an error and leaves cleanly (it rejoins by hand; see
[section 20](#20-known-gaps-and-parked-items)).

Reoccurring Nightmare can write its chapter handoff as plain JSON or encrypted
text. Both formats load through the same chapter transition and save sharing.
An initialized character is backed up even with empty pockets and no levels,
so their personal lives and vitals survive the chapter load. A party restart
after permadeath discards the old characters before loading the chapter save.
When a character without authored waypoints initializes during a load, a roof
rejects that candidate and consumes one of the game's normal waypoint retries.

### Doors that lock behind the party

Some walk-in triggers lock a door behind the player (the wedding's corridor, the wolf's
room, a dream's exit). They are built for one player. In co-op such a trigger waits until
every living player in that location has walked into it, then fires once: nobody is locked
out, or in a dead-end room. A player who dies or leaves the location does not hold it.
This also covers triggers that drop an invisible wall into a doorway (the acid dream's
studio, the maw in the Doctor's dream) or arm a lock through a story flag (the wedding's
groom room). In a dream it waits for everyone still playing the dream. A player who walks
back out the way they came counts as not through yet.

### Reconnect after a lost link

A client whose link to the host is lost (a timeout, the network gone; not the host
closing it) first dials the same host again, for `ReconnectSeconds` (20 by default),
keeping its world: the same soft reconnect a joiner makes after loading the world.
The player is told on the HUD and in the chat when the link is lost, when it is back,
and when the reconnect gives up. A host that goes quiet for 8 seconds is told before
that (the transport only calls the link lost after 30). The host's chat says the player
"lost connection", then "reconnected" when they are back in the game. Only when the
window runs out does host migration (below) run, or the session ends. On Steam a host
that left its lobby is gone: no waiting.

### Host migration

If the host crashes or times out (`HostMigrationEnabled`, on by default) and the
reconnect above gets nowhere, the survivors elect a new host and reconnect to it: the lowest player id among the
players who are in the world (one still joining does not stand). Every survivor
computes the same answer from the player roster the host shared while it was
alive. If the elected player never takes the host, every survivor skips it and
elects the next; the migration gives up after 30 tries. Over LAN the survivors also
try the next few ports, in case the new host had to open on another one. A migration during a dream carries the dream over (done in
code, not yet playtested).

A host that leaves on purpose hands the world over the same way, without the wait:
Disconnect in the multiplayer menu, or "exit to menu" while other players are in
the world. The host's own character is kept as a snapshot at every save, so the
same player joining that world later comes back as that character, in whichever
profile slot the world lands.

### Anyone can host the world next

Every copy of a co-op world keeps every player's character, the host's included, not
only the host's copy. At each world save the host sends each player's fresh character
to the others (a copy that skipped that save, in a dream, does not take them), and a
joiner gets all of them with the world it downloads. So when the host cannot play any
more, any other player loads their own copy, hosts it, and everyone, the old host too,
joins as they were at the last world save they were in. A joiner's own character from
the host's copy is also used when the joiner's machine has none (another machine, a
reinstall), so a returning player is not taken for a new one.

---

## 5. Time, pause and the clock

- **The host is the only clock.** Clients never advance time or fire day and night
  edges; they show the host's time.
- **The clock runs while anyone is in the open world.** Vanilla stops the clock
  while the player is inside a location (a village, a bunker), while the player is
  dying, and in the Wolf's trap. With a party, these only take that one player out of
  the count: the clock stops only when nobody is in the open world and free. A player
  still loading, in their prologue, or dead until morning does not count. The
  world-wide freezes (a dream, the day-1 wait) stop it for everyone. The morning stops
  it only until the first player walks out into the open world. In Reoccurring
  Nightmare, an intentional clock freeze (Navigator, qualifying mushrooms, or
  Mutator 8) holds the shared clock, night spawns, and night event rolls for the
  party until the hold expires or the caster goes down.
- **Day 1 waits for prologues.** On a fresh world the clock holds at 05:00 while
  anyone is still in their prologue, for at most 45 minutes.
- **Menus do not pause the world.** In single player the map, journal, padlocks,
  dialogue, skill menus, the level-up menu and interactive items pause the game. In
  co-op the world keeps running for everyone. To make up for it, a player in the
  level-up menu, a dialogue (or trading) or the pause menu is invulnerable and
  ignored by creatures until they close it.
- **The active-skills wheel (Q) does not slow time.** In single player it slows the
  game to a fifth while open. That slowdown is one machine's clock: on the host it
  slowed the world for everyone, on a client only that player. In co-op the wheel
  opens at full speed; alone, it slows time as in single player (also when the first
  player connects or the last one leaves while it is open).
- **The pause menu (Esc) pauses only when everyone is in it.** Opening it does not
  stop the world for the others; the player in it is protected the same way as in a
  dialogue. When every player in the session has it open, the whole world pauses on
  every machine. The first player to close it resumes. A player still joining or
  loading keeps the world running.
- **A player with nobody connected is in single player for pausing.** A host waiting
  for the others gets the vanilla pause from every menu. When the first player
  connects, a pause taken that way is lifted and the rules above apply. When the last
  one leaves with the pause menu open, the game pauses again until the menu closes.
- **There is no sleeping or time skip.** The game has no such mechanic (the code for
  it is dead), so there is nothing to vote on.

---

## 6. Night, morning and hideouts

- **Homes are personal, buildings are shared.** Each player has their own home oven
  and respawn point. The hideout's walls, doors, barricades, generator and
  furniture are one shared world. An oven goes out only when nobody calls it home.
- **The party moves home together, unless it splits.** When a player lights a new hideout's
  oven, every player who lived in the hideout it left moves with it (their home and respawn
  point follow). A player standing in that old hideout at that moment stays: it keeps that
  home for good, and later moves of the party leave it there, until it lights another oven
  itself. A player who lives in another hideout keeps their own. So four players can live in
  four hideouts: each lights its own oven while the others are at home in theirs.
  The moves are kept with the world, so a player who was not there for one (joined or came
  back later, or a new character, whose home is the world's first hideout) follows it too.
- **Walking into a lit hideout makes it your home.** During the day, entering a hideout whose
  oven is lit moves your home and respawn point there, for you alone (nobody follows). The
  oven you left stays lit, so your old hideout is still there to walk back into. From dusk
  to morning, and while you are down, entering changes nothing. An unlit oven still needs
  its talk to be lit.
- **Whoever pushes or drags a thing moves it.** The pusher's own game moves it and
  everyone else sees the result. Other players' bodies pass through pushable things
  on your screen, so nothing gets pushed twice. Furniture the night shoves around (the
  poltergeist) is moved by the host's game only, and every player sees that one motion.
- **More players move a thing faster, each one adding less.** Another player walking into a
  thing someone else pushes sends that push to the pusher's game, which adds it. Other players
  can also take hold of a thing someone drags (E on it, experimental, `SharedDrag`): the
  dragger's game runs the thing and every player on it. Pushing or dragging, a crew walking
  the same way moves it at 1.75 times one player's speed for two, about 2.33 for three and 2.8
  for four (N·7/(6+N): the crew also moves its own bodies, so each helper adds less, as in
  life). Pulling apart holds it still; when the dragger lets go, the first co-holder drags on
  alone and the others let go. Four hold a thing at most.
- **Players push each other.** Walking into another player sends your push to their game,
  which moves them by a share of it (at most 0.15 of a walk, less when they drag something),
  and walking against it holds them in place. On your screen they give way at once, ahead of their next positions.
- **Odd noises are shared, where they could happen.** The game's random stingers (a noise
  in the house, something in the forest, the far musician, the big pig) are rolled by one
  player's game and shared with the players nearby. A player hears one only if their own game
  could have played it right then: indoors for house noises, outdoors for forest noises, not
  underground, not in a dream. It plays with the game's own falloff and follows the listener,
  as in vanilla. Players together get about vanilla's pace of them, not one each.
- **Night monsters scale with the players in each hideout.** At the default host settings,
  one living player gets the vanilla spawn pace and monster limit at their hideout,
  two together get double, and three together get triple. Each occupied hideout is counted
  separately, and monsters spawn around players there. The host can adjust this in
  [Host settings](#18-balancing-for-the-party). Each living, unwarded player gets its own worm, as in vanilla; a player in a
  dream gets none (the host's dream does not spare the players still out in the night). Wards count
  for the player a monster is after. Night events play in every hideout a living
  player stands in; an event that asks about "the player" (the Shadows perk, being
  attacked) plays only where its player qualifies, and a shadow wave is the curse
  of that one player: its shadows hunt only that player, as vanilla's do (blinking in
  closer, never onto light, dying in it), anyone's light protects that player, every
  player sees them, and only the cursed player's torch and lantern go out. A scripted spawn "around the player" comes around the player
  the scene is for.
  In Reoccurring Nightmare v1.1g the host uses the overhaul's night roster, species
  rolls and armor for each hideout. Its daily reinforcement mutator rolls once for
  the world and can select any eligible overworld player. The host measures
  periodic light and fire damage to shared shadow armor, including light from
  a peer's flashlight. A player's own armor and armor on a personal map use
  that player's local light.
  Dark Day affects lighting on each player's map. When the host is on a separate
  map, an encounter can target a living player in the overworld. The other
  players see the shadows, and the selected player gets the curse. The Haunted
  perk and Hard/Nightmare dynamic night shadows run host-authoritatively per
  player: Haunted rolls independently around each player who took it whenever
  they stand in a dark non-hideout interior during the day (it does not double
  haunted houses on the map), and every player sees the resulting doppelganger,
  poltergeist vortex, slammed doors, and daytime shadows.
- **The host does not have to be home.** If the host is away, the night type is
  picked at a peer's hideout, and night events never land inside location pads.
- **Morning is per hideout and per player.** Every hideout a living player greets
  the dawn in gets its own morning: the screen effect, cleared night creatures.
  The trader (or the Wolfman) is one man and comes to one hideout: the one with
  the most players, a tie going to the host's. Morning trader reputation is shared
  by default (`Shared trader reputation` in Host settings): each surviving player
  standing in a hideout at dawn adds their survival reward to the shared pool,
  trader there or not (turning the setting off restores per-player morning trader
  standing while keeping stock and story NPC reputation shared). A player away
  from a hideout or fallen during the night gets no survival reward.
  In Reoccurring Nightmare, the trader applies a fallen player's signed
  Survival Pittance at the hideout where the player respawns, and a fallen
  player with Vigilant still receives their trader reputation reward.
  When the Wolfman visits at dawn, living players receive his morning standing.
- **The morning holds until the hideout is empty, the clock and freeze visual do not.** One player
  walking out does not despawn the trader for the others, but the clock runs again
  and the grey morning time-freeze look and icon clear for everyone (including
  players still inside the hideout) from the moment the first player (host or client)
  walks out into the open world. Walking back in or joining mid-morning after release
  does not re-freeze. A player who spent the night in a village (or any other location that
  stops the clock) does not start it: while the party stays in hideouts and villages
  the morning stays frozen. A morning still held at dusk ends then. The trader restocks only when nobody is trading with it.
- **Generators:** fuel is host-owned. A client's switch or refuel is a request. The
  Electrician skill applies at the best rate any player has (in Reoccurring
  Nightmare co-op, scoped to living players at that generator's hideout). The
  host sends fuel changes for tracked generators regardless of player distance.
- **Village nights (co-op only).** Vanilla never needed this: friendly villagers go
  home between the "night is coming" warning and morning. They leave only while
  nobody sees them, and all come back at once at daybreak, seen or not (the daybreak
  fade covers it). The ones already indoors (the sick) stay. Village houses give the
  shadow ward to a player standing inside; outdoors the worm comes as anywhere else.
  The village is a location, so night only comes there while someone is out in the
  open world (the clock rule in section 5).

---

## 7. Death, spectating and difficulty

### Dying by day

The player drops their bag where they died (a shared death bag anyone can loot, with
a map marker if it is inside a location), loses a life on Hard, and respawns at
their own home oven after vanilla's death sequence. The dying player's machine
sends the bag to the host, which spawns the same bag for everyone, so a client's
bag is not a local-only object. The host clears enemies, traps
and infection from that player's home first (the dying player tells it where that is), unless another living player holds the home, in which case the clear stands down and the world is left alone. Vanilla's "respawn every enemy" step runs only
when nobody is left alive, so one player's death does not reset the others' fights.

### Dying at night

Vanilla answers a night death by skipping to the next day. That would end the
night for players who are still alive, so in co-op:

- The dead player becomes a spectator until morning: invulnerable, invisible,
  passing through walls, following a living player's camera and hearing what they
  hear. The handoff is fast when others are alive (about a second after dying);
  with nobody left to follow the black screen holds into the shared morning.
  F4 cycles between living players. A dead player cannot release themselves
  early. They cannot talk either: no voice chat and no radio until the morning.
- Enemies, worms and shadows ignore night-dead players, and attacks from a dead
  player are rejected.
- The first death does not skip the day or save the game.
- **The body stays where the player fell**, on every machine, lying dead, with no
  collider (anyone walks over it). It is also the death bag, and it holds everything
  the player carried, backpack and hotbar (by day vanilla's bag takes a random half
  of the backpack, and nothing when the backpack holds one item or none). The bag is
  hidden under the body and pointing at the body loots it. The dead player wakes in
  the morning with what the others gave back or left: at the morning release the body
  goes and whatever is left shows as a bag again. A
  one-life death by day is held until morning too, but it drops a plain bag with no body.
- **At dawn**, or when the clock jumps out of the night (entering the Doctor's house
  sets the time), every night-dead player is released and sent home, to their own
  home oven. The host first clears that hideout of creatures, infection and armed
  traps, as vanilla does on the way home. A death that arrives after the host's dawn
  counts as a day death.
- A held night death shows no biome banner and no saving notice (nothing was saved
  and the player wakes nowhere until morning).
- In Reoccurring Nightmare, a shared last-life death keeps the player's save
  slot active. The party-wipe outcome records defeat when the run ends.
- **If everyone dies,** the host resolves one shared morning (day skip and save),
  with no morning reward. If the last living player disconnects, the same happens
  instead of everyone spectating forever. The day-start save vanilla would schedule
  a frame later is held until the day edge has read the skip, so the shared morning
  writes the world once.
- **Leaving does not undo a night death.** A player who died, quit and joins again the
  same night is down again until morning (the host knows them by their Steam id or
  install key), spectating, seen dead by the others and counted for the all-dead
  morning. The host holds their night-death character in memory. Quitting or
  disconnecting leaves the client's last saved character on disk until morning
  recovery. The mark ends with that night and joining on a later night starts alive.

### Difficulty and permadeath

- The host's difficulty travels with the world. Clients play on it too.
- **Lives are shared.** On permadeath difficulties there is one life pool for the
  whole party instead of a count per player: every death dips it for everyone, and
  a life-granting item refills it for everyone. The pool starts from the host's
  lives when the session forms, and a joiner adopts it. Difficulties without lives
  behave exactly as before.
- Nobody sees a solo game over in co-op. Deaths that do not empty the pool follow
  the normal model instead (respawn by day, spectating until morning by night);
  only the death that spends the last shared life ends the run, at once, for all.
- Reoccurring Nightmare uses its own life count for that decision. Hardcore and
  standard Nightmare start with seven and five lives respectively before modifiers.
  The overhaul subtracts a life before the co-op check, so the game-over rule
  applies once the player is out of lives.
- **Emptying the pool ends the run on the spot:** a death that spends the last
  shared life wipes the party at once instead of spectating until morning, and
  "start over" resets every player's character on every machine.
- **The run also ends on a party wipe:** everyone down at the same time and every one
  of those deaths permadeath-eligible. Then everyone sees the permadeath ending, and
  "start over" resets every player's character on every machine. If anyone who died
  still had a life left, it is a normal all-dead morning. The wipe is also evaluated at
  the morning edge, so a party that went down eligible across day and night still ends
  the run instead of being released into another day.

### Spectator mode (F4)

Any living player can press F4 to spectate the others and cycle between them;
wrapping around the list returns to their own body. F4 is blocked in menus, chat,
dialogue, dream entries, cutscenes and the title screen. It skips players in a dream
or in another place's copy, and a dead player follows a living player out in the
night first. The spectator sees the followed player's circle of light and hears them
as that player hears themselves. A living spectator's body stays standing where it was,
for the others and on its own screen too. It cannot walk, but it can be hurt: creatures
see and attack it as usual, and a hit sends the camera straight back to it.

When spectating begins, one line at the bottom of the screen says what F4 does from
there (next player, and for a living player back to the body). It fades in, stays
about five seconds and fades away. A dead player with only one other player to
watch gets no line.

### Dying in a dream

No bag is dropped; the player keeps their kit and spectates until the dream ends.
Their body lies where they fell until then (not lootable, nothing was dropped).
See [section 13](#13-dreams).

---

## 8. Enemies and AI

### The host runs every creature

Clients never run enemy AI, spawners, teleports, despawn timers or summons. They
receive snapshots of every creature near them and draw it smoothly:

- Creatures within 800 units of a remote player are sent 20 times a second; others
  10 times. A client sees creatures within about 1400 units (with a little hysteresis
  so edge creatures do not flicker).
- The client draws each creature slightly behind the host's clock (by that
  creature's measured send interval plus measured network lateness) and
  interpolates between snapshots. Animations ride the same timeline, so a swing
  plays when the drawn body reaches it.
- Corpses: a creature first seen dead lies on its last frame; only a creature seen
  alive plays its death. Loot comes from the host when opened. A body the host
  destroys disappears for everyone.

### Who enemies chase

One arbiter picks the target of every creature, and every player body counts the
same; the host gets no preference.

- A creature takes the nearest player it senses (by vanilla's sight and range,
  applied to remote stand-ins too; smell does not count as sight for stand-ins).
- It keeps that target while the target is alive, visible and sensed within the last
  2 seconds. It switches only when the target is lost, or when another player is
  much closer (under 75% of the distance), and at most once every 2.5 seconds.
- Dead, invisible, ignored and menu-shielded players are not targets.
- A client hitting a creature draws it to that client.
- A creature that freezes while watched (the human spider) is watched when any player
  sees it, and every player sees and hears the same state (its glow, its "out of sight"
  sound).

### Defender decides

Enemy attacks on clients are judged on the client being attacked. The host sends
each attack (melee, ranged, thrown) to clients, and each client replays it on its
own copy of the enemy, where only that client's player can be hit. The client then
reports the hit so blood and sound play for everyone.

Why: when the host judged swings against a stand-in that trails the real client by a
round trip, dodges did not work for clients. Now a dodge on screen is a dodge.

Still decided by the host: area damage around a creature, diving fliers, turrets,
explosions, night shadows, traps and fire.

### Spawners

Every spawner runs on the host only: character spawn points, random objects, world
generation, bird areas, the porter, night monsters, trader stock rolls. A
replayed story event on a client skips its spawn steps, so a client never creates a
second copy of anything. A porter delivery is one package per machine: the host
moves the source hideout's stash into it, clients mirror the package and read its
contents from the host when they open it, and the next delivery removes the
emptied package left at the pad.

### Random encounters for every player

Vanilla events aimed at "the player" can come for any player who meets the
condition: the daytime redneck ambush picks a random living player out on the road,
the banshee screams at the nearest player who sees it, birds dive at whoever walks
in, the porter appears when any player is out of sight of his spot.

---

## 9. Player combat and friendly fire

### Client attacks

A client predicts its own hits (sound and blood play at once) and sends each hit to
the host, which checks it before applying damage:

- positions are finite and close to where the host sees the attacker;
- the target is within reach (200 units for melee, 1400 for ranged);
- the attacker is alive, not night-dead and not in a dream the host is not in;
- the target type is known;
- damage per hit is clamped to `MaxPeerDamage` (default 200);
- each player has a generous hit budget (250 hits and 4500 damage per second, with
  two seconds' worth as a burst), sized so a flamethrower on a pack or a shotgun's
  pellets all land, while sustained spam does not.

A hit staggers a creature exactly as vanilla's would: the knife and sickle never
do, and fire contact never does. The same holds for friendly fire.

A rejected hit is not passed on to anyone. Weapon status effects (bleeding,
poison, stun) travel with the hit and are applied the vanilla way.

In Reoccurring Nightmare's combat mutator, a qualifying kill primes that
player's buff and later kills roll it until the player takes a normal hit.
The host confirms the kill and the attacker applies its personal effect.

### Friendly fire

`FriendlyFireEnabled` (host setting, on by default).

- **On:** players can hurt each other with any weapon, explosion, fire or trap.
- **Off:** other players' bullets, melee, explosions, fires and traps spare you.
  Your own fire and traps still hurt you, as in vanilla. Fires and traps remember
  who placed them; traps loaded from an old save have no owner and catch everyone.
  Enemies are caught by everyone's traps either way.

### Projectiles, explosions and fire

- Every machine flies its own copy of a thrown item. Only the host's copy deals
  damage and leaves gasoline. A thrown axe or spear keeps its wear and upgrades.
- A client's explosion is look and sound only; the host's deals damage to everyone,
  and burning or stun reach other players.
- Fire damage on doors, crates and creatures ticks on the host. Pouring gasoline and
  setting it alight are requests the host checks.

---

## 10. Items, containers, trade and crafting

### First come, first served

Items are unique. When two players race for the same thing, the host decides:

- **Containers:** both players can have the same container open. Each take is
  checked against the host's copy of the slot. The loser's take is refused and the
  item is returned exactly (durability, ammo, recipe and all). Containers are filled
  by the host and sent to a client when it opens them.
- **Ground items:** a pickup is a claim the host grants or refuses. Dropped items
  carry their throw velocity so they land in the same place everywhere.
- **Death bags** are ordinary shared loot and vanish for everyone once emptied.
  Each new bag has its own ID so an emptied bag can be removed even if another
  player died at the same spot.

### Journal and story items

- **Journal items are shared** (keys, notes, the church box, Piotrek's eggs): they go
  into everyone's journal and "show item" list. A peer that already has one does
  not pick up a second copy. A joiner gets the pages quietly, without popups, until
  the host's journal has arrived.
- **"Has item" requirements are a party check.** Vanilla asks whether "the player"
  holds an item. In co-op any player holding it counts, so a unique key cannot lock
  a three-player party out.
- **A shared story item can be handed over only once.** Chapter 1's big choices
  are who gets an item: the sister's key to the Wolf or the Musician, the egg to the
  Wolf or Piotrek. A client's talk asks the host before it goes on to the hand-in,
  and the host holds the item for the first player who asks. A second player at the
  other NPC hears "Someone already handed that over." and is sent back to the main
  options, so only one player gets the story outcome and the personal reward (the
  Wolf's pistol for the egg).
- **Quest items in a bag** (car parts, violin, hat, musician's card) belong to
  whoever carries them and are handed in by them. They stay in the world if their
  carrier leaves ([section 4](#4-sessions-hosting-joining-saving-leaving)).

### Oxygen tank

Chapter 2's water passages need a full oxygen tank in the diver's own bag. Diving
does not empty it, and the hideout 5 compressor fills every empty tank its user
carries, as often as wanted. The first take from each tank source (the Elephants'
talk, their body, the mask family's shed body) gives the taker one tank per player
in the game, so one player can carry the party's tanks, fill them in one go and hand
them out. A player who joins later gets a spare dropped where that source handed
out its set, unless they already carry a tank. A leaver's tanks are dropped like
their other story items.

### Trading

Trader stock is shared and owned by the host. A client's trade is sent as "what I
bought and what I sold"; if the host's stock no longer has the goods, the trade is
refused and reversed on the client. A trader restocks only when nobody is trading
with it. Several players can trade with the same trader at once, each from their own
screen; goods sitting in one player's buy tray are held back from that player's view
of the stock, and the first accepted trade wins. Standing is shared like the stock
with the story traders (the Wolf, Piotrek, the Doctor, the underground soldier): what
one player earns, any player can spend, and a trade that spends standing another
player just spent is refused and undone. The exceptions are the hideout's morning
traders, the Trader and the Three: each player has their own standing with them,
earned by living through the night.

Closing the dialogue with a trade open closes the trade first. If the trader is gone,
goods laid out to sell go back to the player and the talk ends.

### Crafting, upgrades and the workbench

- The **workbench level** is shared and only goes up. Two players upgrading at once
  both count. A teammate's upgrade refreshes the recipes shown at an open bench.
- The **materials pile** on the workbench is shared. Crafting, repairing,
  upgrading, building and barricading take materials from it through the host, and a
  craft that finishes after a teammate took the ingredients is undone.
- The **product** of a craft or upgrade is personal: it goes to the crafter.
- Craft limits per item (`timesCraftedLimit`) are personal, so one player's crafts
  never lock another out.
- There is **no workbench lock**: several players can use the same bench at once.
  This is a product decision.

### Recipes and skills

Recipes, skills and levels are personal. A hideout "lesson" (a recipe or journal page
a scripted event teaches) is given to each player once.

---

## 11. Story: flags, events, examinables, chapters

### Flags

Story flags are shared and set by the host. Per-player flags (listed in
[section 3](#3-who-owns-what)) stay on each machine: syncing them made popups,
location-dependent dialogue options and entry spawns flip back and forth between
players.

### GameEvents

Darkwood's scripted world is built from GameEvents: chains of steps that open
doors, spawn creatures, move the camera, give items, teleport the player.

- **One-shot events run on the host only.** A client's local copy is blocked, and
  the host sends "this event fired" to everyone. A player joining later receives
  every event that already fired.
- **Steps aimed at "the player" apply to the player who set the event off,** not to
  the host and not to everyone: a teleport, a fall, a scripted hit, a thought line,
  a hint. Only a decompile-checked list of world steps is shared.
- **Steps that would double up are done once by the host:** counters, reputation,
  spawning creatures or items, moving the clock, scripted damage. Clients replaying
  the event skip them and receive the result.
- **Requirements check the triggering player** (their health, darkness, skill,
  attackers), except "has item", which is a party check.
- **Camera, black screens, input locks and slow motion** play for the player who
  triggered them and for players in the same location. An open-world scene plays
  for everyone.

### Examinables

A client examining something sees its text at once. The host re-runs the examine
silently to fire its story triggers and marks it examined for everyone. A pool of
random examine lines is one deck for the party: the line one player read is gone for
everyone until the pool refills, and a late joiner gets the decks as they stand. Two
players drawing from one pool in the same instant can both read the same line (see
[section 20](#20-known-gaps-and-parked-items)).

### Chapters

The chapter transition is a world event that only the host runs. See
[section 4](#4-sessions-hosting-joining-saving-leaving).

---

## 12. Dialogue

- **One speaker per NPC.** Only one player at a time can talk to an NPC (keyed by
  the NPC's place and world, since names repeat). The lock is released if the
  speaker disconnects. Dialogue options check the speaker's own bag.
- **Listening in.** Talking to an NPC someone else is already talking to opens a
  read-only copy of their dialogue window: the same portrait, the same lines typing
  out at the same speed, the same options and the option they are pointing at. Only
  the speaker chooses; a listener leaves with Esc or the Exit option without touching
  the talk. While the speaker trades, each listener gets its own trading screen on
  the same trader (and can open it from Trade). The cooking menu after a talk and
  journal pages opened by a talk are not shown to listeners.
- **Leaving a shared talk.** When the speaker leaves (Exit or Esc) while others
  listen in, the talk is handed to the next of them (its own options from there); the
  NPC's close events wait until the last player in the talk leaves. A talk that ends
  itself (its last board closes it) is over for everyone in it: the listeners'
  windows close with the speaker's.
- **Who gets what.** Items a dialogue gives are personal to the speaker. Story
  flags, world events and NPC reputation the dialogue changes are world outcomes:
  the host replays the client's finished conversation in order and applies them
  once for everyone. Items a dialogue takes (keys, quest items) are removed for
  everyone when they are shared journal items.
- **Two NPCs, one item:** see "handed over only once" in
  [section 10](#10-items-containers-trade-and-crafting).
- **Dialogue trips** (the Wolf's lift to the Doctor's house, and back) move the
  player who said yes, not the host.

---

## 13. Dreams

Dreams are separate scenes the game loads far outside the map. In co-op they are
party events.

- **Everyone alive goes.** A dream started for one player brings every connected,
  living player along. Dead players sit it out.
- **The host's world waits.** From the start of the entry movie until the first
  player wakes, the host freezes its world (creatures included). Joins during the dream's
  entry (movie, prepare, pad spawn) are always refused. After that a joiner is pulled into
  the running dream, unless the host turned `AllowJoinDuringDream` off; the ending always
  takes joiners onto its pad (a finished game reloads into the ending).
- **Leaving is each player's own.** An exit a player takes with its own body (the
  bed in the bunker dream, an exit area, the grave) wakes that player alone; the
  others stay in the dream until each of them leaves, and the host keeps it running
  after its own exit. From the first wake-up the world runs again for whoever is
  awake (creatures, clock). Everyone gets their own outcome's items. What the dream
  changes in the real world is decided when it is over for everyone: the furthest
  ending anyone reached wins (an ending that is everyone's, such as a creature killed,
  over a player's own way out, over a death). A player who stayed and went further
  sets the world for the whole party; until the dream ends, a player who left early
  has only their own part of their outcome. Endings nobody else
  could trigger again (a creature killed, a scripted scene, a dialogue), a dream that
  hands over to its next part and the ending still finish it for everyone. A player
  who has left is gone from the dream for those still in it, also while their
  wake-up plays: nothing there sees, triggers on or hurts them. After the final
  wake-up, the client clears the entry transition and uses overworld rules again.
- **Anyone can drive the story.** A client's talk, lamp, area step or blow on a story
  object moves the dream on for everyone; a dream that hands over to the next one
  (doctor 1 to 2) takes everyone along. Creatures the story sends (the forest spirit,
  chompers) go after the player who set them off, and run from that player's ward
  (the bunker dream's escape path) as they do from the host's.
- **Level-up dreams.** The first player to reach level 2, 3, 5, 6 or 7 brings that
  level's dream to everyone present, and that level's dream is then played for the
  whole party, however it ended: a player who reaches the level later just levels
  up, whether they were in that dream or not (late, dead, or another player levelled
  first). Two players levelling at once get one dream. Story dreams are not level
  dreams and keep their own rules. A played dream is never repeated for the party. The bunker dream (level 2) is played once per world (a
  new world started in a save slot does not inherit the old world's played dreams);
  in chapter 1 a world that has not played it gets it with its next level-up dream.
- **Dying in a dream:** you spectate until it ends. When every dreamer is dead, the
  dream ends as a death outcome, also when the host is not one of the dreamers, and
  every dreamer wakes through the dream's death transition at the same time.
- **Items in the scene:** an item the dream's scene has lying around or in its
  containers (a weapon against its creature, the church ruins wardrobe's axe) is there
  for each dreamer: taking it does not take it from the others. A container keeps one
  copy for each living dreamer who has not taken theirs; a player gets one copy from a
  slot. Journal items, what a player put in, and what bodies carry stay single. What a
  player drops in a dream is one shared item. The dream bag is gone on waking.
- **A dream's look is seen by all.** A dream that changes how a player looks (the
  Doctor in his dream, the home dream's clothes) shows it to every other player, and
  each player wakes in their own clothes.
- **Rewards:** dream outcome items are given to each dreamer. The world outcome's
  events (above) reach every player, including one who died in the dream or left it early. A failed or
  abandoned dream gives nothing and is not marked done.
- **One scene, in one place.** Every player loads the dream's scene at the spot
  the host's game put it, a dream's next part too, so everything in it lines up.
  The scene's own characters (its corpses, birds, talking door, chickens) and its
  music are there on every game.
- **What is each player's own in a dream:** a sound area or a repeatable trigger
  plays for the player standing in it, and a cue tied to seeing something plays
  for whoever sees it, as in vanilla. Story steps are shared.
- **Same names, two worlds.** Dream scenes reuse object names from the overworld
  (the bunker door, for one). Every dream lookup is scoped to the dream's own map
  slot (the whole scene, not only near its centre), so a player in the overworld is
  never affected.
- **The home dream is played alone (`SoloHomeDream`, on by default, the host's
  choice).** Everyone still goes in together and the session is shared (who is in it,
  who left, what the dream changed in the world), but each player plays their own copy
  of the flat, as in single player: its events, doors, cupboards, items and lights are
  their own, nothing of it is sent, and the others are not there (their bodies wait
  out of the scene). Every ending of a player's own copy, its death included, is that
  player's own way out. Voice and chat still work. Off: the party plays it together
  like the other dreams.
- **Host migration during a dream** carries the dream over to the new host (done in
  code, not yet playtested).

---

## 14. Prologue, tutorial and ending

- **Everyone plays their own prologue.** The opening movie and the prologue are
  personal, as in single player. The host's prologue runs vanilla and stays
  connected. A player new to the world plays it after the world download, offline,
  then reconnects. A player who joins after the host skipped the prologue (or in a
  later chapter) starts fresh in the hideout with that chapter's starting pack, after
  the chapter's title over a black screen, as a new game shows it, and stands up only
  once the title has faded (vanilla's timing). A returning player never replays it.
- **Nothing in a prologue reaches the others,** apart from journal pages it wrote,
  which go to the shared journal afterwards. No saves happen during a prologue.
- **Day 1 waits** for everyone's prologue (at most 45 minutes).
- **The ending.** It is a party dream: everyone alive goes, and the first player to
  make the final choice (the bed or the crater) makes it for all. The credits start
  when every player in the ending has finished reading, or after 2 minutes. Players
  outside it (dead at night when it began) stay in the world, and one of them takes
  the host when the others leave for the credits. An ending asked for while the host
  is dead starts when the host is back, in the morning. Party dream openings and endings run their
  player-body steps (clothes, positions) for every dreamer.

---

## 15. Locations and travel

- Players can be anywhere on the map at once. Locations (villages, bunkers,
  basements) are loaded as pads at fixed spots that the host assigns, so every
  machine has the same pad in the same place, including late joiners.
- Each location runs for the players inside it. The host keeps every occupied pad
  running and frees a pad when the last player leaves.
- Cutscenes, slow motion and camera steps follow the scene's location, so a player
  elsewhere is not frozen by someone else's scene.
- One-shot moves and entry events are delivered to each player once.
- The routes from the radio tower underground and the burned tree to the Road
  Home start when each player enters the trigger. The tower's darkness and
  reveal volumes also follow each player's own movement.
- The host chooses the village well layout before sending its pad assignment.
  An existing well supplies its saved layout. A brief reconnect keeps a layout
  the current load has already received.
- The player who walks into a new location gets its popup, sound and journal page;
  the others get the journal page, the map piece and the same "discovered" popup
  (only when the finder got one). The hideout flags and the biome name follow each
  player's own position.
- The map is shared: a piece one player reveals (a road, a location) shows on every
  map. A piece is matched by its name and where it stands (inside a location, where
  it stands in that location), never by name alone, since many road pieces share one.
- Rain keeps its schedule while a player is indoors.

---

## 16. World objects: doors, lights, fire, traps

- **Doors** open and close through the host. A barricaded or broken door cannot be
  opened. Door health travels with the door. Kicking a door alerts creatures the
  same way for every player.
- **A swinging door** is run by one machine: the one whose player (or, on the host, a
  creature or a blast) set it moving. That machine sends its angle while it swings and
  the angle it comes to rest at; the others follow 0.1 s behind, along a curve through
  those angles, and land on the same angle. A player walking into a door another machine runs pushes it there, and a blow
  on it knocks it back there. If two machines start the same swing, the lower player
  id keeps it.
- **Barricades and constructions** are shared world objects.
- **Lights:** lamps, generators, flares and held lights are synced; every machine
  runs a flare's own burn clock from its age, so flares go out together. A player's
  lantern, flashlight and torch light are visible on their stand-in.
- **Physics props** are sent 10 times a second from the host. Dragging a body is
  owned by the dragger's machine and replayed smoothly for everyone else.
- **Recoverable throws** carry an ID. If a thrown knife leaves the world on the
  host, peers remove that same throw even if their copy landed elsewhere. A copy
  that stuck into other geometry is settled at the host's resting place, so the
  item is pickable at the same spot on every machine. A knife that sticks to a wall
  or the ground is saved as a root item rather than under a parent with no saved
  identity, so loading the world does not log a missing `uniqueIdDict` entry.
- **Traps** are registered and saved by the host. Only the host springs traps on
  enemies.
- **Chains, shadow armor and burning world objects** each have their own host
  state that late joiners receive.
- **The hideout well** is shared. Either player can repair it, and one drink
  empties it for the whole party. The host sends each morning's refill. Players
  joining mid-day receive the repair and then the current water level.
- **Cosmetic randomness looks the same everywhere.** Sprite tints, flips, rotations
  and heights (`SpriteRandomizer`), random animation clips, start frames and replay
  delays (`AnimationPlay`), parallax drift and vine rotations are rolled by every
  machine on a seed made from the object's identity, so the same object gets the
  same look on every machine. The seeds of saved objects are written next to the
  save (`savcos.dat`) and travel with the world download, so a loaded world looks
  exactly like the host's live one, and a reload looks like the session before it. A
  creature or prop that moved since it rolled carries the host's key to a machine
  that got it later (a creature with its sync data, a prop in the late-join catch-up).
  Each object still gets a random-looking roll; it is just the same one everywhere.
  This runs in co-op worlds only: a world started in a session, and from then on its
  slot (the `savcos.dat` file marks it), offline too. A single-player world rolls as
  vanilla. A world loaded before hosting rolled vanilla's way, which clients cannot copy,
  so clients get it only after the host loads the save again (HOST opens the load menu
  for that; the host is told if it skips it).

---

## 17. Seeing and hearing other players

- **Stand-ins.** Each remote player appears as a stand-in body that copies their
  position (about 30 updates a second), aim, torso animation, held light and
  status (burning, invisibility at 30% opacity). A stand-in held back by something in
  its way (a short teleport through a wall) catches up with its player after half a
  second.
- **Blood.** A hit player's own game places its blood splat (none on a block) and every
  other player gets that one splat, in the same spot.
- **Own camera.** Each player has their own camera and field of view, set up from
  their own skills.
- **Sounds.** Every sound has one owner, so nothing plays twice. A peer's sounds play
  in 3D on their stand-in (with indoor reverb and wall muffling) within the sound's
  own range, never less than 650 units. World sounds play as in vanilla: a 3D one
  within its own range, a flat (2D) one from anything awake around you, at full
  volume. Creature sounds come from the host within their range of a player.
- **Text chat** (Ctrl+C): relayed by the host, which stamps the sender, so a
  name cannot be faked. What is said stays in the chat; nothing shows over the players.
  The chat also says when a player is joining, is in the game, left, or lost connection.
  A join says so once: the joiner's short drop to load the world is not a leave.
- **Player names**: each player tells the host their name and the host hands every
  name out with the player roster. A name shows over a player only while you can
  see them (vanilla's enemy sight test), so it never reveals someone behind a wall.
- **Players' health**: pointing the cursor at another player shows their health in the
  vanilla hover health bar, under vanilla's rules (within reach, in sight, nothing else
  selected), from the health that player's own game reports. A downed or dead player shows
  none. Per player, Multiplayer > Settings "Players' health".
- **Voice chat** (any install, LAN or Steam; the game's own microphone input, carried as
  24 kHz / 20 ms super-wideband Opus by code inside the mod, no Steam client needed; adaptive
  jitter buffering, in-band FEC, speech-gated vocal leveling, and lock-free playout). Mic,
  live loopback test ("Test microphone"), voice/radio/mic volumes, controls, audio/HUD, and
  per-player volumes live in Settings > Voice:
  - Proximity voice comes from where the talker stands (panned toward them) and travels by
    their chosen voice projection level (cycled with `Z` on keyboard or `D-pad right` on
    controller, rebindable in Settings > Voice > Voice controls; shows subtle snappy fade text
    at the center bottom with no icons or switch sound):
    - **Whisper:** carries up to 420 units (full to 110), intimate level (`-3.5 dB`), unheard
      by creatures.
    - **Normal:** carries up to 1550 units (full to 380), balanced default level.
    - **Shout:** carries up to 3500 units (full to 700) with a long outdoor tail so it can be
      heard from far away, while close-range gain is strictly capped (`+1.5 dB` through the
      look-ahead limiter) so shouting next to a friend never clips or hurts ears.
    - Multi-wall doorway-friendly muffling: 1 wall softens gently while staying intelligible;
      2+ walls muffle deeply.
  - Creatures hear it too (host rules, on by default): when actively speaking (silent PTT
    holds do not trigger alerts), `Whisper` is silent to creatures, `Normal` alerts out to 170
    units (around a walking step), and `Shout` alerts out to 520 units. A walkie playing radio
    talk is heard where its carrier stands (`WalkieAlertsEnemies`, needs `VoiceAlertsEnemies`);
    switching the walkie off keeps it silent.
  - Walkie-talkie: hold a `walkie_talkie` and hold the radio talk key (right mouse by default, rebindable in Settings > Voice) to transmit. Carrying one
    lets you hear the radio from anywhere: a narrow, slightly distorted band, the caller's
    beep at the start and a squelch tail at the end (played by the listener's radio the
    moment the talker lets go, with the static fading out under it), both a few semitones
    under the talker's own key sounds. The signal has no
    cut-off distance: past the clear range static rises under the voice and the voice
    sinks into it, until only static is left, and from there on it stays static however
    far apart the two are. Every sound a radio makes is a recording; none is generated.
    A keyed radio also sends the sounds around its holder (steps, doors, creatures, the
    weather), each as loud and as dull as it reaches the holder and well under the voice;
    not music, menu sounds or voice chat itself (nor the game's long ambience loops, which
    play on two sources and cannot be tapped). Only radios play that part: the voice heard
    from the talker themself is their voice alone, in a world the listener hears for themselves (`VoiceRadioWorldSounds`).
    A transmission is heard both ways at once where both reach: the talker's voice from
    where they stand, as far as it carries, and the radio playing it (your own, or another
    player's nearby), with its beep, band, static and squelch tail. Close together the two
    share the level one voice has, so the pair is no louder than the voice alone.
    Every other walkie plays the talk out loud too: standing near someone who carries
    one, you hear it from them (a short way, muffled through walls), and creatures near
    a playing radio hear it.
    Radios work one way at a time: your own radio is silent while you transmit, and a
    channel carries whoever keyed first until they let go; someone keying over them is
    heard garbled under static. Players near a talker hear their walkie's call beep
    and squelch tail, and the knob of a radio switched on or off near them. A talker hears their own
    transmission from another player's live radio near them, as that radio plays it.
  - A walkie is crafted at the workbench (level 3 by default, past the hotbar
    upgrades; `WalkieWorkbenchLevel` moves it, 1 keeps the old easy recipe, also in
    Multiplayer > Settings) from 2 junk and 1 nail; each player makes their own.
  - On a controller the talk button is the game's Aim and the knob the game's Attack,
    with the radio in hand (it cannot be aimed and is no weapon, so neither does anything
    else). The radio's item description is its manual and names the buttons as they are
    set right now (keys, or Aim and Attack while a controller is in use).
  - Push to talk without a radio has a controller button too (D-pad left by default,
    Settings > Voice). The game leaves no controller button free, so the one picked also
    does its vanilla action.
  - A walkie is a device: an on/off knob (`B`, in hand), a 9V battery that drains while
    it is on (about an hour on standby, faster while talking; `R` swaps in a fresh `battery9v`, as for the
    flashlight), quieter and duller in a pocket than in hand. Off or flat, it neither
    receives, transmits nor makes a sound for creatures: switching it off is how you
    sneak with one.
  - The signal fades with distance (clear to 6000 units, more and more static past that,
    static alone from 18000 on), carries less out of buildings and barely in or out of
    underground places. Distance never silences it. A dream does: nothing passes between
    a player in a dream and one who is not, either way.
  - The microphone is cleaned before it is sent (`VoiceNoiseSuppression`, on unless the
    player turns it off in Settings > Voice): a trained model (RNNoise) tells speech from
    noise, so fans, hum, hiss, keys and clicks go down and the voice stays. Another
    voice in the room is speech to it and passes. How hard it cuts is the player's
    choice ("Suppression strength", `VoiceNoiseSuppressionStrength`, 1.5 by default).
  - Indoors a voice gets the same reverb vanilla puts on sounds made inside; walls muffle
    it as vanilla muffles any sound behind a wall.
  - Push-to-talk (`V`) or open mic.
  - While spectating, you hear from the player you follow.

---

## 18. Balancing for the party

Darkwood is balanced for one player. The mod changes the balance in only these
places. All of them are host settings, sent to clients, so every machine applies the
same numbers. The ones in Host settings can be changed mid-game; leaving the screen
with such a change not applied asks first, since it changes the game for everyone.

| Setting | Default | What it does |
|---|---|---|
| `LootShareMode` / `DoubleItemsEnabled` | `ScaleWithPlayers` / on | Taking a hideout furnace fuel (odd mushrooms, odd meat, red eggs, embryos, dead rats, fish, insects, the large odd mushrooms, and any item vanilla flags as an experience item) gives the taker the stack multiplied by party size (the extra goes straight into the taker's bag; the container loses only the real stack, first come first served, so the first taker carries the whole party's share). Only world containers and creature bodies count. Not scaled: wood, nails, regular dog meat, unique items, items players put in containers, players' drops (also after a reload), a player's death bag, and the trade, crafting and oven panes (an item taken back out of the Sell tray is the player's own). |
| `NamedNpcScaleEnabled` / `NamedNpcAllowlist` | on / `ChomperBlack` | In dreams only, one extra black chomper per extra player, spawned around the original when it first appears and fighting with it. |
| `FriendlyFireEnabled` | on | See [section 9](#9-player-combat-and-friendly-fire). |
| `MaxPeerDamage` | 200 | Upper bound on one client-reported hit (anti-grief). |
| `NightMonsterMultiplier` | x1 | Host settings > Night monsters (x1 to x10). Each hideout's night monsters: how many of each kind may be out at once and the pace they come at, times this. Read live by the host (the only one who spawns them), so it can be changed before hosting or mid-night. Worms, shadows and night events stay vanilla. |
| `NightMonstersPerPlayer` | on | Host settings > Night monsters per player. Each living player in a hideout adds a share there, on top of the base multiplier above. The combined multiplier is capped at x10. Turning it off gives one share per occupied hideout. Upgrades retain the host's saved setting. |

Other party-relevant rules that are not settings:

- Creature health and damage are independent of party size. The host can scale
  the number of allowlisted dream creatures with the party and night monsters
  with the number of living players in each hideout.
- Players in the level-up menu, a dialogue or the pause menu are protected because
  the world no longer pauses for them (it pauses only when everyone is in the pause
  menu).
- Permadeath-eligible deaths end the run only on a full party wipe
  ([section 7](#7-death-spectating-and-difficulty)).
- Each oxygen tank source gives one tank per player ([section 10](#10-items-containers-trade-and-crafting)).

---

## 19. What players cannot do

By design:

- **A client cannot save or load.** Only the host saves the shared world.
- **One player cannot pause the world.** The in-game menus, the pause menu included,
  pause it only when every player is in the pause menu
  ([section 5](#5-time-pause-and-the-clock)).
- **Nobody can sleep or skip time** (the game has no such mechanic).
- **A client cannot change balance settings.** Friendly fire, oven essence scaling, the night
  monster count and whether creatures hear voices come from the host.
- **Two players cannot talk to the same NPC at once.** The second one listens in.
- **A shared story item cannot be handed over twice.**
- **A night-dead player cannot respawn before morning,** and F4 cannot release them.
- **Peers cannot mix mod versions.** The protocol must match.
- **Joining during a dream's entry** (movie, prepare) is refused; once the dream runs, a joiner is pulled into it.
- **A Steam host cannot be joined from a GOG copy** over Steam; use LAN.
- **A client cannot join a host that is still on the title screen.**
- **Nobody stays in a session from the title screen.** Going back to the main menu after
  playing disconnects; a host first hands the world to a player still in it.

---

## 20. Known gaps and parked items

### Reoccurring Nightmare v1.1g

The host evaluates Radio Tower gates against the player attempting entry and
publishes shared location changes from padlock 8684, including Supernature
scenery sprite tints and exact host layering (disabling client-side
`PositionOverride` re-randomization on replicated spawns). Clients use the host's
clock for Dread Night and Weak Oven warnings and defer shared expiry and
overworld spawns to the host. Nightmare Black Chomper chase music (`Trumpet`)
is driven by the host's live chaser check per player rather than client
proximity, respecting vanilla rain precedence and clearing on death or chase end.

Trader stock and reputation are shared. The host runs stock rolls with the
interacting player's location, inventory and vital upgrades, and prices
remote trades against the committed stock. The host checks the shared slot
before consuming a dismantle input or a repair, acid or battery tool. Strong
stack limits follow the player moving the items. Shared workbench storage is
seeded by the host and perk crafts use the host's ingredient and upgrade
decision. Workbench levels also drive the light and fists state on peers.

The host computes a remote gunshot's alert radius from the fired weapon and
its silencer. Nightmare projectiles fly on each peer and use the host's
landing result for water effects, explosions, impact rewards and recovery.
The host publishes persistent landing objects and grounded recoverables to
late joiners. Player state carries worn Shadow Armor health and gear flags.
Bullet impacts carry their effect scale.

The host combines overlapping flares using the overhaul's creature and
range checks. Eligible creatures keep their slowdown while any flare still
reaches them. Clients play the host's slowdown at the matching point in
the creature's animation. The flare leaves the creature's underlying speed
and animation settings intact, so those rates resume when coverage ends.
Clients discard the cached rate when the creature leaves sync range and
use the host's current rate when the creature returns.

The host shares which players a Tank is chasing. The item menu and Chapter 2
examination warnings follow that player's chase. The host checks the
requesting player again before applying a shared examination or first-open
container request.

Trapped wardrobe timers run on the host. A living player within the
overhaul's 400-unit flat radius can trigger the ambush in their area. The
Chomper starts by pursuing that player if they are still in the area when
it breaks out. Clients receive the creature and furniture damage from the host.

Reoccurring Nightmare co-op still requires the playtest opt-in. The coverage
plan tracks campaign, third-player and platform verification.

Explicitly parked or left as is:

- A client whose chapter load failed has to rejoin by hand.
- Two players drawing a line from the same examine pool in the same instant can both
  read it (the decks agree again right after). Ruling it out would make every
  client's examine text wait for a round trip to the host, which breaks "the client
  must feel like the host".
- A dream waiting to start (a level-up or dialogue dream the host could not take at
  once) waits while the host has the pause menu open.
- World sounds keep playing behind the pause menu until the whole world pauses, the
  same as behind the map or the journal.
- A host that leaves is not covered by the quest-item drop (the session ends with it,
  or the host role moves).
- The listen-in dialogue view does not show trading, the cooking menu or journal
  pages.
- No exclusive lock on containers or the workbench: two players may have the same
  one open, and the host settles races.
- Presentation-only edge cases in spectator mode, dialogue overlays and lost
  dream-chain packets (not world-state gaps).

Runtime verification still pending:

- A full dual-box and three-player campaign playthrough by hand across all chapters and Reoccurring Nightmare modifiers.

---

## 21. Rules for contributors

The full rules are in [ARCHITECTURE.md](ARCHITECTURE.md). The
short version:

- **Read the decompile first.** Copy vanilla behaviour wherever one player is
  involved; confirm a mechanic is alive before handling it.
- **Host decides, client shows.** A new world mechanic gets a host-side
  authority path, a client-side suppression of the vanilla code, and an apply path
  for the result.
- **Reverse-check both arrows.** A fix is not done until it has been traced with the
  host and the client swapped, with a third player, and with a late joiner.
- **Late joiners.** Any state a save file does not carry needs a late-join step.
- **Wire changes bump the protocol.** A new message id goes after the highest one;
  every message reads exactly what it writes; each type has exactly one handler;
  host-only and forwardable types are marked as such.
- **Session state resets.** Every static either registers a reset or is marked
  process-scoped; per-peer state lives in the session objects.
- **Harmony patches** no-op outside a session unless they are pure vanilla parity,
  and follow the Prefix/Postfix/Finalizer rules the tests check.
- **No crutches** ([section 1](#never-crutch)).
- **Fix bugs when found,** and write the CHANGELOG entry in the same change.
- **"Works" means a dual-box playtest** with both logs read, not a green build.
- **Keep this document current** when a rule in it changes.
