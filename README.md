# Project Faolan

Project Faolan is a server-protocol emulator for the MMORPG _Age of Conan_, written in C# (.NET 11). It
reimplements the game's network protocol — login, character creation, world entry, inventory, combat, chat,
NPCs and the auction house — by mirroring real packet captures byte-for-byte, so a game client can connect
to it and play.

It is a **protocol-research and preservation project**, not a finished game server. Packet captures are the
source of truth: where the emulator and a retail capture disagree, the emulator is wrong. Many subsystems are
decoded and working; others are partially implemented or gated on further reverse-engineering.

> **Disclaimer.** This is an independent, non-commercial research project for interoperability and game
> preservation. _Age of Conan_ is a trademark of Funcom; this project is not affiliated with or endorsed by Funcom.

## Feature status

What you can actually do, by subsystem. This is a research/preservation project, so "works" means _reproduced
byte-for-byte against a retail capture and (usually) confirmed in a real game client_ — not production-hardened.
Open work is tracked as GitHub issues.

**Legend:** ✅ working · 🟡 partial / needs work · ⬜ not started (roadmap)

<!-- stats:start -->
**Imported content** (the DB is the server's source of truth): 530 maps · 1,227 NPC types / 3,813 placements · 5,144 items · 20,848 spells · 265 abilities · 19,777 feats · 764 conversation nodes · 112 shops · 5,049 quests · 2,688 world objects · 1,109 patrol routes · 340 client trigger volumes
<!-- stats:end -->

**Content coverage** — of the NPCs/vendors we've actually interacted with in our capture dumps, how many are
imported (capture-relative: retail has no public dialogue/vendor list, so this measures completeness _of what
we've seen_, and names the gaps). Regenerate with
`dotnet run --project Faolan.Importer -- --report coverage --report-arg readme`:

<!-- coverage:start -->
- **NPC conversations** — 116/124 greeted dialogue NPCs imported (93.5%)
- **Vendor shops** — 77/77 captured vendors imported (100.0%)
  - of the 8 conversation gap(s): **0 carry a conversation in the corpus** (a real import gap), 8 were clicked but produced no dialogue (not a dialogue NPC)
- **RDB template catalog** (type 1000020, partly TEA-encrypted) — 5,355/77,631 of the ENCRYPTED entries decrypted (**6.9%**), from 5,090 item and 265 ability keys harvested from captures. (+20,417 plaintext entries need no key at all - the feat catalog is entirely among them.)
<!-- coverage:end -->

### Connection & session

- ✅ **Log in and play** — the full login handshake (any password is accepted until the client is key-patched)
- ✅ **Create a character** — hair, beard, body size, face markings and tattoos
- ✅ **The Tortage intro cutscene** — drowning, washing ashore, Kalanthes walking up and speaking his lines; the
  world it drops you into is built from the database, not replayed

### World & simulation

- ✅ **A living world, built from data** — the world, its objects and its NPCs are constructed from the database
  and streamed to you as you move, never replayed from a recording
- ✅ **Spawns are fully decoded** — player and NPC spawn streams typed end to end, no opaque regions; all 11,632
  captured spawns re-encode byte-exact
- ✅ **NPC AI** — aggro and chase, leash and heal on a break, and 177 patrol routes; friendly NPCs never attack and
  show green names, hostiles red. A pile-on spreads onto its own slot on a retail-measured ring instead of one
  point
- ✅ **Interactive objects** — doors and gates open when used; anything not yet interactive says so
- ✅ **Zone-line doors** — a doorway that changes your location teleports you, within a zone and across a loading
  screen; the costly ones ask you to confirm first. Where a door leads comes from three sources in order — a
  capture, the client's own teleport table, then the door's name — so 181 doors lead somewhere. A few rarer ones
  only play the open animation
- ✅ **Area-name banners** — crossing into a named district floats its title on screen; coverage grows with the
  captures
- ✅ **Instanced zones** — solo areas like the Tortage beach give each player their own copy, and a group map is
  one copy per TEAM: the whole party lands in the same one and a member arriving later joins it
- ✅ **Sit on benches** — sitting down, switching seats and standing up
- ✅ **Emotes & stances are relayed** — /sit and the other behaviour commands are visible to other players, and an
  NPC streaming into view shows what it is doing
- ✅ **Spend a skillpoint** — putting points into Run Speed, Climbing, Hiding and Perception out of the pool a
  level-up hands you; the pool and the skills persist. Selling one back waits for a capture
- 🟡 **Resource harvesting** — mining, chopping and picking on the 197 nodes the captures have shown us, across
  all 25 node types; one swing takes 10% of the node and gives 1 unit. Missing: regrowth in place, the harvest
  ambush, rare cross-drops, and the eleven higher-tier resources with no item in the DB
- 🟡 **Ambient wildlife & spawns** — each zone's spawn groups are decoded from the client and a live spawner keeps
  them stocked, roaming and dressed in their placements' own gear — verified in-client. The creature
  type per group is server-only, so ~21% are auto-matched and the rest are hand-confirmed
- 🟡 **Line-of-sight & terrain** — NPCs won't aggro through a hill or wall, and loot settles to the ground, off
  baked per-map terrain. Aggro gating pending an in-client confirm
- 🟡 **Damage schools** — every hit carries the element it was dealt with, numbered as the client numbers them,
  and falls and hazards carry their own marker. Physical melee is one school for everyone; retail picks it per
  weapon
- 🟡 **Knockback** — a blow can shove you along a path you did not walk, exactly 3 units straight away from the
  attacker (two independent captures agree). Resistance scaling is still invented, and no attack triggers it yet —
  GM command only
- 🟡 **Environmental damage** — falls cost health scaled to your maximum and leave a bruise or broken bone; lava
  burns and kills across the client's 105 lava volumes. Death stacks a 30-minute penalty. Pending an in-client
  confirm
- ✅ **Local travel** — wagoners move you for a fee, triggered from inside the NPC's own conversation: pick, pay,
  arrive; criminals are refused. The trip goes out on retail's own packets — the move-the-player action and the
  *Racer* buff — and three travellers who state their destination in dialogue text work too

### Combat

- ✅ **Melee & spellcasting** — the full attack/cast cycle: weapon draw, cast bar, hits, damage and vitals, with a
  threat list driving who NPCs go after
- ✅ **Floating damage numbers & combat log** — retail's distinct melee and spell number styles, each tagged with
  its damage school
- ✅ **Interrupts** — moving mid-cast cancels the spell and shows the "Interrupted" message
- ✅ **Health, mana & stamina regen** — pools refill out of combat and stop when a fight starts, at rates driven by
  your attributes
- ✅ **Max health, mana & stamina** — per-class, per-level base from the client's table plus gear, feats and buffs;
  casters have no stamina bar
- ✅ **Death & resurrection** — the release screen lists the resurrection points you've discovered, nearest first,
  each reviving you at its own strength
- ✅ **Discovering resurrection points** — walking near a new point pops retail's banner and adds it to your list,
  across all 538 imported points
- ✅ **Buffs & debuffs** — apply, tick, expire on a timer, right-click to cancel, and survive a zone change. Each
  damage-over-time spell ticks at its own measured rate; 53 of the 84 in the captures are measured, the rest use
  the median
- ✅ **Shield of the Risen** — newcomer protection, re-applied on login and each zone, dropping when you act
  aggressively
- ✅ **NPC death animations** — a proper death on the killing blow, per creature type, with more being harvested
 
- 🟡 **NPCs swing combos** — a mob's weapon picks the combo it performs, at the rate retail does it (28% of melee
  swings, 14% of shots), and archers shoot on their own record rather than playing a sword swing — holding their
  weapon's stated range instead of closing to melee, verified in-client. Dagger, polearm
  and bow mobs also swing their class family; two-handers and shields still swing generic, because which archetype
  those belong to is not in anything the client ships
- 🟡 **Outlaw resurrection points** — the client's 49 criminal destinations are imported, but revive still sends
  everyone to the normal point
- 🟡 **Recalls** — Path of Asura returns you to your bind point, the Totem of Origins to your race's home city.
  Capture-verified for Stygian, the other three by the same rule
- 🟡 **Damage scale** — NPC swing damage is measured from the captures and caster NPCs use the right school. Only
  levels 1-6 are well sampled; above that the curve is extrapolated
- 🟡 **Gear-driven combat stats** — weapon damage rolls per swing, armour and Protection mitigate on retail's own
  formula, and crit ratings produce crits. A cast's hit is the spell's own stated damage, exact against retail at
  Tortage levels; the ~4.7× a geared level-80 caster gets on top is unmodelled. The crit curve and the NPC side of
  mitigation stay provisional
- 🟡 **Weapon-set swap** — switching loadouts changes which set's stats count and is relayed to nearby players, as
  is equipping and unequipping. Pending in-client verification
- 🟡 **Ground-targeted AoE** — ticks damage with floating numbers at the blast radius the client states for the
  spell (2,459 have one), a default otherwise; the per-tick cadence is still approximate
- 🟡 **Buff stat effects** — per-stat bonuses and penalties apply and come back off on expiry, cancel or death;
  flat ones add, percentage ones scale, and a spell that states its numbers once per level band resolves to the
  band the carrier is in. 25,611 effects over 10,570 spells. Awaiting an in-client check of the values
- 🟡 **Spellweaving** (necromancer and demonologist) — built and playable. The energy-bar drain is the last piece,
  and Priest of Mitra / Tempest of Set are unmapped for want of a capture
- 🟡 **Directional combat** — an NPC opens its blue shield rose on engaging and shifts a guard between arcs on a
  timer, broadcast to everyone watching. Missing: an NPC's swing carries no arc, so a player's own rose is inert in
  PvE, and a viewer who arrives late sees no rose until the next shift
- 🟡 **Fatalities** — the roll, both fatality buffs and the necromancer's Frozen Hatred proc all work in-client;
  the finishing-move animation never plays
- 🟡 **Spell cooldowns** — a cast still on cooldown is refused, line-scoped the way retail's is, so every rank of
  a spell shares one timer; 3,899 spells carry a base recast read off their own record. Pending in-client
  verification

### Character progression

- ✅ **Learn spells, abilities & combos** — granted on login and at each level-up, every rank learned and shown,
  for all twelve classes; combos stick across relogs
- ✅ **Attributes** — Strength/Constitution/Intelligence/Wisdom/Dexterity from the per-class, per-level base plus
  gear and buffs, so regen and mitigation get real inputs. Verified in-client at all eighty levels
- 🟡 **Feats** — 19,777 feats imported with trees, ranks and tooltips, 23,033 stat effects and a 5,501-edge
  prerequisite graph. Trained feats grant their stats, training enforces prerequisites and the point budget
  (cost = rank+1; the 3,839 levelling feats are free because the CLIENT auto-trains them itself), and named specs
  each keep their own build. Tree, column, tier and cost come from the client's own featclass table.
  Trained from the client's own feat window, and untraining takes back the spell the feat taught. A feat's
  combo bonuses and its PROCS both apply — an extra spell fired when a combo lands or a spell in the line is cast,
  at the client's own procs-per-minute rate — pending an in-client run
- 🟡 **Skill points** — the pool is a function of level, so it is stated on login rather than awarded. Five levels
  are captured and there is no formula for the rest, so those keep what the character already had
- 🟡 **Spell unlock levels** — 8,460 spells carry one, read from the client's spell and combo records; 592 come
  only from the retired community scrapes. The client's per-level unlock schedule is imported beside them,
  and measured: the two disagree on 69 of 432 rows and neither bounds the other
- 🟡 **XP curve** — anchored on the retail thresholds the captures carry (levels 1-9, 23-25 and 80); the levels
  between anchors are interpolated
- 🟡 **Class spell / combo / ability catalogs** — still filling in; empty spell and item names are backfilled from
  the client's own string table. The archetype-shared combos and spells now reach all three classes of their
  archetype rather than being filed under one
- ⬜ Alternate Advancement / veteran / mastery · offline training · apprentice/mentor

### Items & economy

- ✅ **Inventory** — containers, equipping, moving items, and starting gear. An item is a row of its own, so
  moving it never loses anything attached to it
- ✅ **"Created by" on crafted items** — survives a relog, a move, a stack split and being WORN
- ✅ **The full economy** — vendors (the shop window opens on use), bank storage, the auction house (list and buy),
  and mail carrying money and item attachments
- ✅ **Item claims** — the account claim/redeem window, including infinite and multi-charge claims
- ✅ **Consumables** — right-click a potion, food or drink to use it and apply its effect
- ✅ **Creature loot** — killed enemies drop a bag or chest chosen per creature type, and a looted item lands in
  the slot you dragged it onto
- ✅ **Inventory stays in sync** — a server-side change to your bags pushes both containers whole
- ✅ **Complete tooltips** — item, spell and ability descriptions are no longer clipped mid-word
- 🟡 **Gear stat bonuses** — 4,223 stat rows over 1,705 items decoded from their templates: +HP/+Mana, weapon
  damage, armour and Protection, crit ratings, Magic Damage, Combat Rating and regen all feed the fight. The
  per-hit formulas are provisional pending in-client tuning
- 🟡 **Guild bank** — money in and out, rank-gated and balance-checked, plus the shared ITEM vault: the window
  opens with the banker and members can deposit and withdraw items, which keep their crafter and gems. Item
  moves are not rank-gated and nothing records who deposited what
- 🟡 **Crafting** — the recipe book, and making a recipe: materials consumed, product granted with its
  crafter's name. Professions and ranks are not modelled, so nothing gates who may craft what
- 🟡 **Gem socketing** — you can put a gem into an item and it does something: the socketing action is accepted,
  the gem is consumed into the first free slot, and a socketed gem's stats now count towards the wearer. Gems are
  stored per item and restored in the login snapshot. The slot COUNT is enforced, the slot COLOUR is not
 
- 🟡 **Item binding** — an item that binds when picked up says so, and one that binds when EQUIPPED binds the
  first time you wear it and stays bound across a relog. Nothing yet stops you trading or selling a bound item
 

### Social & guilds

- ✅ **Chat** — say, channels, system messages, and whispers
- ✅ **Guilds** — create, invite and accept, guild tag and renown, with the window appearing on create. A guild
  keeps the governing form you picked and the rank ladder is per form
- ✅ **Groups (teams)** — invite with a message, accept, decline, leave, kick, leader promotion, and dissolve at
  one member; the `~Team` channel comes and goes with it
- ✅ **/who and the guild browser** — character search answers from the players online, filtered on level, class,
  race, playfield and name and paged as the client asks; guild search filters the realm's guilds
- ✅ **Friends list** — add, remove, persistence across a relog, and presence pushed to everyone watching
- ✅ **Player-to-player trade** — request, the window, items and money both ways, rearranging and removing offers,
  and the exchange committing on the double accept; any change clears both accepts
- 🟡 Member kick / promote / demote · trade **cancel** ends the session but leaves the partner's window
  open, pending a capture · team loot rules are accepted but not applied

### Quests & dialogue

- ✅ **Quests** — kill / loot / talk / collect / reach objectives, and the journal. Completing one pays the XP
  and cash its record states and pops the reward-choice window when the quest offers one
- 🟡 **Quest rewards at scale** — only 21 of 5,049 quests state a payout; the rest knowingly pay nothing until
  retail's numbers can be read in-client
- ✅ **Gather quests work however you get the item** — a collect objective ticks when the item reaches your bags,
  from a corpse, a node, a vendor or a reward; 62 quests that were inert now run
- ✅ **"Go there" objectives complete on arrival** — typed from the client's own reference, so 11 more quests run;
  goals the client gives no map marker for stay inert
- ✅ **The client's quest text is readable** — eleven localized-text categories are encrypted and the key is sent
  per string; all 168 objective texts, the journal titles and summaries, and the NPC dialogue decrypt
- ✅ **NPC conversations** — branching dialogue driven by the client's dialogue engine; every branch any capture
  walked is reachable in-game, and a conversation can turn its NPC hostile — verified in-client
- ✅ **NPCs greet you differently the second time** — a full welcome first, a terser line after
- ✅ **Dropping a quest sticks** — abandoning one removes it from the journal, confirms it the way retail does and
  refreshes the J-panel with retail's own remove message
- 🟡 **Quest-line order** — the journal's chapter numerals and upcoming-step rows are right on the 771 multi-step
  lines whose order the captures carry; 968 lines have no captured order, and a held quest on one stays out of the
  login snapshot rather than showing a wrong chapter. The client does not ship the order, so captures are the only
  source

### Mounts & pets

- ✅ **Necromancer pets** — summon minions by type and have them follow; which spell summons which minion is
  imported content, so a newly decoded summon is a database row
- ✅ **Mounts** — all 155 mounts in the client's spell catalog, imported from the RDB
- ⬜ Mounted combat — the mount abilities are granted, but a lance charge needs a capture

### Group PvE content

- ✅ **Group finder** — queue for a dungeon, pick your role and confirm the ready check; the finder forms the team
  and teleports it into the instance that team then owns. Destinations come from the client's own activity table,
  and a full quest log refuses the signup the way retail refuses it
- 🟡 Finding you a group of **strangers** is not modelled — every signup runs the private-team path. Six more
  finder messages are unhandled, and each one is what a second player exercises: a declined ready check, the
  role counters, the featured-activity pushes. Pending a two-client capture
- ⬜ Dungeons & instances — solo and group encounters, epic dungeons, raids. Group instances are now owned
  by the team (above); the client is told when it is standing in one. What is still decoded-but-unbuilt is
  the difficulty an instance is entered at
- 🟡 Factions & reputation — the Khitai faction ranks, vendors and companions. The 16-faction catalog and its kill
  payout matrix are imported from the client's own files, the ladder is its tuning sheet's, standing is awarded on
  a kill and restored at world entry. Missing: the encounter TIER (only solo-normal pays), quest/script triggers,
  and standing-gated vendors

### Guild base & large-scale

- ⬜ Guild base — player-built guild cities and battlekeeps: the central keep, walls and gates, rank-gated
  structures, and hired NPC guards
- ⬜ Sieges — massed guild-vs-guild siege warfare fought over those keeps
- 🟡 **PvP minigames** — the whole match LOOP works in-client: queue up (per-map capacity-gated, the client's
  own 12/24 sizes; `.matchstart` force-forms a partial queue), sides are locked, a 10 s countdown teleports both
  sides into ONE match-owned playfield instance, players see, target and now FIGHT each other, and the match
  ends on its own time or score limit with a won/lost/tie results page before everyone is sent home
  (`.matchstop` force-ends it). What a match still lacks is capture zones and the score PUSH — the
  scoreboard is kept and decides the winner, but the message carrying it has six unnamed columns
- ⬜ PvP progression — open-world PvP scoring and the PvP-resource layer that feeds base building
- 🟡 **Criminal status** — killing a player makes you a criminal for five minutes; normal vendors and wagoners
  refuse you, smugglers still serve you. Missing the trigger (player-vs-player damage exists only inside a
  minigame match, where a kill is sanctioned and makes nobody a criminal, so this still runs off a GM command)
  and the murder-point ladder

### Tooling

- ✅ **Wireshark dissector** — full Conan-protocol decoding for capture analysis
- ✅ **Client launcher** — drives the game client unattended, straight into the world
- ✅ **Player launcher** — `PlayFaolan.exe`, one native exe a player drops into their Steam install to play on a
  Faolan server, leaving the install untouched for retail ([docs](docs/tooling/play-faolan.md))
- ✅ **Content-CDN mirror** — serves the client's streamed assets so it loads cleanly offline
- ✅ **In-process MCP server** — live database + session inspection for tooling
- ✅ **Client debug channels** — switches on the retail client's own logging, so it reports every stat it applies
  and what caused it
- ✅ **Web armory & 3D viewer** — browser character/equipment viewer plus GM tools
- ✅ **GM commands** — our own `.commands` plus every one of the retail client's 133 built-in verbs: a GameMaster
  account flips the stock client into GM mode, 47 verbs are backed (`/teleport`, `/kill`, `/summon`, `/inflict`,
  the stat family, …) and the other 86 answer with their grammar, the privilege they need and what backing them
  takes. Each is gated on the account's own privilege bits, set from the admin UI ([docs](docs/subsystems/gm-commands.md))
- 🟡 **Importer** — rebuilds the game database from captures + the client's asset files, plus read-only `--report`
  diagnostics

### Wire fidelity

- ✅ **One codec per message** — every byte the server sends is built by a single codec with a uniform
  `Build`/`Parse` surface; 18 convention gates enforce it with no exclusions
- ✅ **Every codec round-trips its captured bytes** — each parses and rebuilds real corpus packets byte-exact,
  with an empty allowlist
- ✅ **Behaviour commands fully decoded** — all 34 of the client's behaviour commands and every per-command
  trailer: 100% of the 67,299 captured records

## Getting started

These steps run the server and a game client on one machine. A first run needs only this repository and an
installed client. The private data repo (the captures and the fixture archive) is for rebuilding content and for
research, not for playing.

### 1. Prerequisites

- **The .NET 11 SDK.** To run the server alone without it, use Docker (see [Run it in Docker](#run-it-in-docker)).
- **An installed Age of Conan client.** The protocol was decoded against build v5.01.0 (revision 602248,
  `Content:ClientVersion`); another build gets a warning but is not refused. The launcher finds a Steam install
  (app 217750) on its own. For any other install, pass it `--exe <path to AgeOfConan.exe>`.
- **On Linux, Proton or Wine.** The launcher uses the Proton build Steam runs the game with, or a plain Wine runner
  with `--wine wine`. On Windows the client runs directly.

### 2. Build

```sh
dotnet build ProjectFaolan.slnx
```

### 3. Start the server

Run it from the repo root, because it reads `faolan.json` and `faolan.db` from the working directory:

```sh
dotnet run --project Faolan
```

On the first start the server creates `faolan.db`. It applies the schema, loads the game data from `faolan.sql`,
and adds the realm "Project Faolan" and an Administrator account named **`faolan`** with the password
**`faolan`**. Look for these lines in its output:

```text
[db] Empty database - loaded the game data from <repo>/faolan.sql.
[db] No account present - inserted the default account.
[login] No Server:PrivateKey - passwords are NOT checked; every client is accepted on its account name alone. ...
```

`Terrain: no baked terrain dir` is expected as well: ground-snap and line-of-sight stay off until you generate the
terrain (see [After the first run](#after-the-first-run)). Leave the server running. It listens on every interface,
on ports 7010 (login), 7011, 7014, 7012 and 7001.

### 4. Start the content mirror

In a second terminal, also from the repo root:

```sh
dotnet run --project Faolan.Web.Content
```

While it loads, the client downloads part of its content on demand. The mirror serves those downloads on port
7081. The first time it sees a file, it fetches it from Funcom's CDN and keeps a copy in `cdn-store/`. Without the
mirror, the client fetches from the CDN directly, which has been seen to stall on the loading screen.

### 5. Launch the client

```sh
dotnet run --project Faolan.ClientLauncher -- --patch-universeaddr --patch-cdn --console -u faolan -p faolan
```

- `--patch-universeaddr` points the client's login server at this server (`Server:PublicAddress`, 127.0.0.1 by
  default). `--patch-cdn` points its content downloads at the mirror. Both flags edit the client's
  `LocalConfig.xml` and keep the original as a `.bak` file. The change stays in place for later launches;
  `--restore` puts the original back.
- `-u` and `-p` log in automatically. The client's auto-login also enters the account's last-played character
  straight away, skipping character select (the server sends the normal character list; the client picks for
  itself), so leave them off whenever you want the select screen or a new character. Without them you type the
  name and password into the client instead. Until
  you turn on password checking (see [After the first run](#after-the-first-run)), any password is accepted, but
  the account must exist. The game has no sign-up of its own, so further accounts come from the web app.
- `--console` shows the client's log in this terminal. Add `--dx10` to run the DX10 client. The launcher closes a
  client that is already running before it starts a new one.

### 6. Create a character

The new account has no characters yet. Create one in the client's character screen; a new character starts in the
Tortage intro. From then on, add `-c <name>` to the launch line to go straight into the world.

GM commands are typed into chat with a leading dot, such as `.additem` or `.teleport`; the full set is in
`GmCommandService`. They need an in-game GM mask, which is separate from the account's web role, and the `faolan`
account starts without one. To give it one:
1. Sign in to the web app (see [After the first run](#after-the-first-run)) and open the account from `/admin`.
2. Apply a role preset. `all` grants every command, including the god-mode bit, which keeps your health bar from
   dropping. `.godmode` turns that bit off.
3. Log in again. The new mask takes effect at the next login.

### After the first run

- **Your own settings** go in `faolan.user.json` at the repo root, which git ignores (see
  [Configuration](#configuration)). Most setups want the client's RDB folder there. The importer, the terrain export
  and the web app's 3D viewer read it:

  ```jsonc
  { "Content": { "RdbDir": "/path/to/Age of Conan/RDB" } }
  ```

- **Terrain** turns on ground-snap and line-of-sight. Once `Content:RdbDir` is set, generate it with
  `dotnet run --project Faolan.Importer -- --report terrain-export` (see
  [World terrain files](#world-terrain-files-line-of-sight)).
- **The web app** has the armory, the 3D character viewer and the GM tools. Start it from the repo root, open
  `http://localhost:7080` and sign in as `faolan`. New game accounts are created at `/register`.

  ```sh
  dotnet run --project Faolan.Web
  ```

  Accounts can carry an email address (at `/register` or on `/account`), which `/forgot` mails a reset link to once
  `Smtp` and `Web:PublicUrl` are configured. To put the site on a public URL, see `docs/tooling/web-hosting.md`.

- **Password checking** works like this:
  1. Generate a keypair with the command below.
  2. Put the private half in `faolan.user.json` as `Server:PrivateKey`, then restart the server.
  3. Add `--patch-login` to every launch.

  From then on the server refuses any client that is not patched and checks every password. The `faolan` account's
  password is `faolan`.

  ```sh
  dotnet run --project Faolan -- --generate-login-key
  ```

- **For a client on another machine,** change the addresses the server hands out, which default to 127.0.0.1. Set
  them to the server's LAN IPv4 address in `faolan.user.json`, then restart the server and the mirror. The launcher
  on the client machine needs the same `Server:PublicAddress` and `Cdn:PublicAddress`, either from its own
  `faolan.user.json` or as `--Server:PublicAddress` and `--Cdn:PublicAddress`:

  ```jsonc
  {
    "Server": { "PublicAddress": "192.168.1.10" },
    "Realms": [ { "Id": 1, "IpAddress": "192.168.1.10" } ],
    "Cdn": { "PublicAddress": "http://192.168.1.10:7081" }
  }
  ```

## Build

```sh
dotnet build ProjectFaolan.slnx
```

Package versions are set once, in `Directory.Packages.props` (central package management); a project's
`PackageReference` carries no version.

After changing game data in `faolan.db`, regenerate `faolan.sql` (below) and commit it:

```sh
dotnet run --project Faolan.Importer -- --report sql-seed
```

## Run the server

The server loads `faolan.json` and `faolan.db` from the current working directory, and both live at the repo
root — so run it **from the repo root** (running from `bin/Debug` fails with "faolan.json not found"):

```sh
dotnet run --project Faolan
```

It starts every protocol service (UniverseAgent on the fixed port **7010**, plus the PlayerAgent,
CsPlayerAgent, ChatServer and GameServer listeners the client is handed off to in turn) and migrates the
database schema. With `Mcp:Enabled` set (off by default) it also hosts an in-process MCP endpoint on
`http://127.0.0.1:7099/mcp`: database queries, live-session inspection and GM commands.

### `faolan.db` and `faolan.sql`

The repository ships the game data as **`faolan.sql`**: plain-text SQL, so a data change is **reviewable in a
diff**. **`faolan.db`** is the local SQLite database the server and the importer work on; it is gitignored. After
a change to the game data in `faolan.db`, regenerate `faolan.sql` with `--report sql-seed` and commit it. It is
generated: never hand-edit it.

It is written from the EF model rather than by `sqlite3 .dump`, so it loads into SQLite _and_ PostgreSQL, and it
is the **seed**: a database with no game content is filled from it at startup (so a fresh clone builds its
`faolan.db` on first start, and deleting it rebuilds it), while a populated one is never touched. Characters are
excluded — per-developer play state.

SQLite itself is interim: the end state is a real database server, fed by the same migrations and seed.

For a **multi-realm** deployment, split the process by role — one login/router tier and one game host
per realm (each bound to its `Realm` row's `IpAddress`/ports), all against the shared DB:

```sh
dotnet run --project Faolan -- --role login          # the shared login/router tier (UniverseAgent + PlayerAgent)
dotnet run --project Faolan -- --role realm=2        # one realm's game host (GameServer + realm-local chat + guilds)
dotnet run --project Faolan -- --role realm=3        # another realm, on that Realm row's ports
```

`--role` is repeatable, so a single process can compose roles — e.g. `--role login --role realm=2` runs the
login tier and realm 2 together. At most one `realm` role per process (co-hosting realms would share chat/session
state across them); run one process per realm for isolation.

### Run it in Docker

`docker compose up` builds the server image and starts an all-in-one deployment — no .NET SDK, no clone layout
to get right:

```sh
docker compose up
```

Three images are defined, each with its `Dockerfile` **beside its project** but built with the repo **root** as
context (every build graph spans sibling projects):

| image | from | what it is |
| --- | --- | --- |
| `projectfaolan` | `Faolan/Dockerfile` | the game server — all-in-one by default, or `--role login` / `--role realm=<id>` |
| `projectfaolan-web` | `Faolan.Web/Dockerfile` | the armory / 3D character viewer / GM tools |
| `projectfaolan-cdn` | `Faolan.Web.Content/Dockerfile` | the store-and-forward mirror of the game's content CDN |

```sh
docker build -f Faolan/Dockerfile -t projectfaolan .
```

Only the server service is enabled in `docker-compose.yml`; the process-per-realm split, a Postgres backend, and
the web + CDN services are commented examples in the same file, each with the caveats that bite in a container.
Two are worth knowing up front:

- **`Server:PublicAddress` must be an address the client can reach** — the host's IP or a resolvable name, never
  `127.0.0.1`. The login tier advertises it (and each `Realm` row's `IpAddress`) and the client connects there
  from *outside* Docker. The same goes for any bind address: a service listening on `127.0.0.1` inside a
  container is on its own loopback, and a published port reaches nothing.
- **The image ships the seed, not a database.** `faolan.sql` is baked in and the server builds `faolan.db` from
  it into the mounted volume on first start, so a container never mutates a file from the repo and a clean deploy
  is an empty directory. Nothing is re-seeded on later boots.

## Configuration

Every server-side executable — the server, the importer, `Faolan.Web` and the `Faolan.Web.Content` CDN mirror —
shares **one** config model: **environment variables > command line >
`faolan.user.json` > `faolan.json` > built-in defaults**, with both files **optional** (a container can be
configured entirely by env vars, with no file baked into the image, and the server runs with neither). They live
at the repo root, and are found by searching up from the working directory — so a tool started from its own
project directory still uses the repo's files (`FAOLAN_CONFIG` / `FAOLAN_USER_CONFIG` override).

**Every setting is declared once**, in `FaolanSettings` (`Faolan.Core/Cli/FaolanSettings.cs`), as the
System.CommandLine option that puts it on a command line: its name (which *is* its configuration path), its
`--help` description, its **type** and its default. That one catalog is both the bottom layer above and the source
of each executable's `--help`, so a documented default cannot drift from the one the code uses, and a key nothing
declares cannot be silently read. Because the declaration is typed, a value the setting cannot hold is refused
**while parsing the command line** — `--Mcp:Port banana` and `--Database:Provider mysql` are errors that name the
option (the latter listing the engines that exist) rather than crashes at whatever startup first read them, a bool
setting is a flag (`--Mcp:Enabled` needs no value), and `--help` prints `<Postgres|Sqlite>` and `[default: 7099]`
from the same declaration. A malformed value in a *file* or the environment throws naming the key, since no parser
sees those. The committed `faolan.json` is that catalog written out — regenerate it with:

```sh
dotnet run --project Faolan -- --write-default-config   # every setting at its default; OVERWRITES
dotnet run --project Faolan -- --generate-login-key     # print a fresh login DH keypair
```

`--write-default-config` takes an optional path. `--generate-login-key` writes nothing at all: it prints both
halves of the pair — the private one to paste under `Server:PrivateKey` in `faolan.user.json` (a keypair is
per-deployment, and that file is gitignored), the derived public one because that is what every client has to be
re-patched with (`Faolan.ClientLauncher --patch-login`).

**`faolan.user.json` is gitignored, and that is its whole point.** `faolan.json` is committed and has to stay
machine-agnostic (no `/home/<user>/…` paths, no LAN addresses), so anything true only of *your* checkout goes in
the user file instead of being edited into the tracked one and accidentally committed. Same keys, same shapes; it
simply wins. Typical contents:

```jsonc
{
  // the client's RDB folder - part of the game INSTALL, so it has no committed default
  "Content": { "RdbDir": "/path/to/Age of Conan/RDB" },
  // a CDN mirror running on another box: PublicAddress is what the importer and the viewer dial.
  // A full URL - a path is appended to it, so a bare host would build a relative one
  "Cdn": { "PublicAddress": "http://192.168.1.5:7081" },
  // ...and anything else this checkout wants but a plain deployment should not pay for
  "Log": { "PacketBytes": true },
  "Mcp": { "Enabled": true }
}
```

Every key lives in a section - there are no root-level keys. The defaults below are the
catalog's — `--help` on any of the executables lists the same values for the subset it offers:

| Key | Meaning |
| --- | --- |
| `Database` `{ Provider, ConnectionString }` | `Sqlite` (default; `Data Source=faolan.db`) or `Postgres` + its connection string |
| `Server` `{ ListenAddress, PublicAddress, UniverseAgentPort, PlayerAgentPort, WelcomeString, PrivateKey, PublicKey, CompressGameStream, HeartbeatSeconds, InboundRateLimits, ValidateMovement }` | `CompressGameStream` (default off) sends the GameServer's download direction as one zlib stream, as retail does, so the world-entry burst arrives in fewer bytes; the other tiers always stay raw. `HeartbeatSeconds` (default 0, off; retail uses 66) is how often every Conan connection sends the client a heartbeat frame. `InboundRateLimits` (default off) gives each connection token buckets for movement, combat, chat and economy frames: a frame over its limit is dropped and five in a row disconnect the client (`docs/protocol/00-transport.md`). `ValidateMovement` (default off) refuses a player move faster than 30 units a second and snaps the client back, as retail does (`docs/subsystems/movement-validation.md`). Also: the interface the server binds (`0.0.0.0`); the address the login tier advertises to clients (no port, must be reachable from the client - it may be a DNS name); its two listen ports (7010 is the fixed client entry point); the login MOTD; and the login DH keypair. An unset `PrivateKey` (the default) means no password is ever checked and every client is accepted on its account name; setting it requires every client to be patched (`Faolan.ClientLauncher --patch-login`), since a client the server cannot decrypt has proved only that name. Failed logins are throttled (`LoginThrottle`): 5 per account name or 20 per address within 15 minutes, after which that name or address is refused until its oldest failure ages out; Faolan.Web's sign-in applies the same rule, and its registration allows 5 accounts per address per hour. Password hashing is bounded per process (`PasswordHashGate`): half the cores hash at once. A game-client login waits for a slot however long it takes, since retail never sends a busy reason; on Faolan.Web 32 more sign-ins may wait up to 5 s, any beyond that are refused as busy and not counted as failures |
| `Realms` | the realms this deployment serves: each one's static half (name, address, ports, type, language), reconciled into the `Realm` table at startup. A deployment that declares none gets the default realm |
| `Content` `{ TerrainDir, RdbDir, ClientVersion, KillStreaks }` | where the game data lives: the baked-terrain dir for ground-snap and line-of-sight (default `./terrain`), the client's RDB folder (optional - part of the game INSTALL, so it has no committed default), and the client build the protocol was decoded against; plus whether a player's kill streak is announced (default on) |
| `Mcp` `{ Enabled, Port }` | the in-process MCP endpoint the game server hosts: off by default, port 7099 |
| `Cdn` `{ Store, ListenAddress, ListenPort, PublicAddress }` | the `Faolan.Web.Content` mirror's store dir + the interface it binds; `PublicAddress` is the address written into the patch config it serves back — **required by the mirror**, which will not start without it, since it is not the bind address and cannot be derived — **and the address every mirror CLIENT dials** — the importer's on-demand RDB fetches and `Faolan.Web`'s viewer, so a mirror on another box is this one key |
| `Log` `{ File, PacketBytes }` | log-file path; whether packet log lines include the raw byte dump |
| `Smtp` `{ Host, Port, StartTls, UserName, Password, From }` | the mail server `Faolan.Web` sends password-reset links through (default port 587 with STARTTLS). Mail also needs `Web:PublicUrl`. Without both, no mail is sent: only staff can hand out a reset link, from the account's admin page. Keep `Password` in `faolan.user.json` or the environment |
| `Web` `{ PublicUrl, ForwardedHeaders, KeysDir }` | hosting `Faolan.Web` for the public: the URL reset links point at (required for reset mail), trusting `X-Forwarded-*` from a proxy on this machine, and where the cookie and reset-link signing keys are kept. See `docs/tooling/web-hosting.md` |
| `Account` `{ Premium, PremiumCharSlots, FreeCharSlots }` | subscription state advertised to every account in the character list (default: premium, 10 slots / 4 free) |

**One name per setting, whatever the input method.** A key is spelled the same in `faolan.json`, in the
environment and on the command line — only the separator differs:

| method | how |
| --- | --- |
| `faolan.json` / `faolan.user.json` | nested: `"Database": { "ConnectionString": … }` |
| environment | `__` between the parts: `Database__ConnectionString=…`, `Mcp__Port=7098`, `Cdn__Store=/data` |
| command line | the config path itself: `--Database:ConnectionString "…"`, `--Cdn:Store /data` |

There are **no short aliases** — `--store`, `--ip`, `--port` and `--connectionstring` were a fourth spelling to keep in step and
are gone. `Faolan.ClientLauncher` is the one exception: its flags are client-launch parameters, not server
config, so it has its own arguments (see below).

## Test

The test suite uses byte-exact "golden" round-trips against captured packets as its acceptance gates:

```sh
dotnet test --project Faolan.Tests
dotnet test --project Faolan.Tests -- --filter-class '*GuildPacketTests'  # a single class
```

The captured packets those gates compare against are retail game data, so they are not in the repository: they sit
in one archive, `Faolan.Tests/Assets/fixtures.bin` (git-ignored), or wherever `FAOLAN_FIXTURES` points. Without it
the tests that need it skip and the rest run, so a clean clone passes; the game data the server ships, `faolan.sql`,
is in the repository and its tests always run.

## Connect a game client

`Faolan.ClientLauncher` launches the game client unattended (it stands in for the patcher: computes the
launch token, auto-logs-in, and can drive straight to the world):

```sh
dotnet run --project Faolan.ClientLauncher -- --console --patch-universeaddr -u faolan -p any -c <char>
```

See `docs/tooling/client-launcher.md` for the full flag set and the loopback-capture testing workflow.

For players, `Faolan.Play` builds `PlayFaolan.exe`: a single native exe that goes into the player's Steam Age of
Conan folder and starts the game against your server without editing the install, so Steam still plays retail.
Build it with your server's address and hand it out:

```powershell
dotnet publish Faolan.Play -c Release -r win-x64 -p:PlayFaolanServer=play.example.org:7010 -o publish
```

Add `-p:PlayFaolanLoginKey=<public key>` when the server sets `Server:PrivateKey`, so players' passwords are checked.
See `docs/tooling/play-faolan.md` for how it works and what the publish needs.

## Rebuild the game database

`faolan.sql` is the game data the repository ships; the server builds `faolan.db` from it on first start. To rebuild
the content from the packet captures and client RDB, run the importer against `faolan.db`, then regenerate
`faolan.sql`:

```sh
dotnet run --project Faolan.Importer -- --skip characters    # module-based; --list to see modules, --dry-run to preview
```

## World terrain files (line-of-sight)

NPC line-of-sight + ground-snap read a baked per-map terrain file from the `Content:TerrainDir` folder
(default `./terrain`) — the game server never touches the client RDB at runtime. These files are large (~555 MB)
and **not committed** (the maintainer keeps them in the private data repo), so generate them once from the client
RDB: the export writes them into `Content:TerrainDir`, where the server reads them (`--terrain-out <dir>` writes
elsewhere). They are optional: without them the server logs that ground-snap and line-of-sight are disabled, and
carries on. Where playfields share a tilemap, a map's file holds the ground under every prop plus the map's own
grid with its props, which NPCs stand on (rocks); a file baked without that second grid still loads, but NPCs then
walk into rocks, so re-run the export after updating.

```sh
dotnet run --project Faolan.Importer -- --report terrain-export   # one <mapId>.terrain per map
```

## Project layout

| Project                  | Purpose                                                                                                                                                                                |
| ------------------------ |----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `Faolan/`                | The server host — runs every protocol listener as a hosted service.                                                                                                                    |
| `Faolan.Core/`           | Shared base types, protobuf, crypto, and enums, with the layered `Faolan.Core.Database` (plus one migrations project per provider, `.Migrations.Sqlite` / `.Migrations.Postgres`), `Faolan.Core.Network`, and `Faolan.Core.Rdb` projects on top. |
| `Faolan.Importer/`       | CLI that (re)builds `faolan.db` from packet captures + the client RDB.                                                                                                                 |
| `Faolan.Mcp/`            | The in-process MCP endpoint the server hosts when `Mcp:Enabled` is set: DB queries, live-session inspection and GM commands for tooling. A library, not an executable. |
| `Faolan.ClientLauncher/` | Launches the game client unattended (patcher stand-in).                                                                                                                                |
| `Faolan.Play/`           | `PlayFaolan.exe`, the player launcher: runs a Steam install's client against a Faolan server without editing the install.                                                              |
| `Faolan.Web.Content/`    | Store-and-forward proxy for the client's content CDN (fixes the loading hang).                                                                                                         |
| `Faolan.Wireshark/`      | A Wireshark/tshark C plugin that fully dissects the Conan protocol (the canonical capture tool).                                                                                       |
| `Faolan.Web/`            | Blazor web app: public character/equipment 3D viewer + armory, plus admin/GM tools (live map radar, GM console, ban, mail) for GameMaster accounts, and for Administrators also account types, GM masks and three content editors — a generic `faolan.db` one plus purpose-built quest and spell screens. |
| `Faolan.Tests/`          | The unit/golden test suite.                                                                                                                                                            |
| `tools/`                 | The capture/RE toolchain: Python dissectors + the tshark dump script, Ghidra scripts, Frida scripts.                                                                                   |

## Documentation

- **`AGENTS.md`** — architecture, build/run commands, the wire-protocol essentials, and working conventions
  (the orientation guide for anyone, human or AI, working in the codebase). The rules for one folder are in a
  nested `AGENTS.md` there: `Faolan/`, `Faolan.Core.Database/`, `Faolan.Core.Network/Codecs/`, `Faolan.Importer/`,
  `Faolan.Tests/`.
- **GitHub issues** — the tracker of open work.
- **[`docs/protocol/`](docs/protocol/README.md)** — the verified wire-protocol reference: framing, opcodes,
  message layouts and encodings, where every stated fact carries a verification tag a test resolves and the
  machine-derivable pages are generated from the code. Start at its `README.md`.
- **`docs/`** — the rest of the deep-dives, by kind: `subsystems/` (how the server implements each domain),
  `rdb/` (client asset formats), `tooling/` (launcher, capture workflow, importer), `re/` (reverse-engineering
  methodology + raw decode artifacts; start with `docs/re/client-re-techniques.md` and
  `docs/re/corpus-analysis-pitfalls.md`).
- **`Faolan.Wireshark/README.md`** — building and using the dissector plugin.

## Network captures (the project's fuel)

Packet captures — recordings of a client talking to the game servers — are the primary source of truth. The
emulator mirrors that traffic byte-for-byte, so almost every subsystem is decoded from a capture first and only
then rebuilt from structured data: `decode_*.py` dissector → byte-exact golden test → constructed builder. Where
a capture and the emulator disagree, the emulator is wrong.

This is also the **main bottleneck**. A large share of the 🟡/⬜ items above are blocked _not on code but on
lacking a capture_ of the specific interaction — the wire format cannot be reproduced without seeing it once.
That is especially true of **server-authored** records (the server writes them, so they can't be recovered by
reverse-engineering the client alone).

**How a capture is used:** a `.pcapng` of a client↔server session is TCP-reassembled and dumped to the canonical
`*.tshark.json` via `tools/capture/tshark_dump.sh`, which the importer and the Python dissectors read. The corpus
is retail-only and lives in a separate, private data repo (the dumps are named after the characters played); the
test suite reads only a derived fixture archive, which is kept out of the repository as well (see Test). Loopback
captures against the local server (no root needed) are a debugging aid and never join the corpus. Full workflow
in `AGENTS.md`.

**Captures that would directly unblock currently-blocked features:**

- **High-level and caster-NPC combat**, with the client's own `/logcombat on` running alongside the pcap → the
  damage curves are only sampled to level 6, and the log names what the packets cannot: crits and absorbs
 
- A **spell cast of a known-cooldown spell** → the `SetSpellRecastTime` GameAction
- **Guild** member kick/promote/demote
- A **necromancer pet summon in the open world**, and the **s2c side of a trade cancel / decline /
  remove-item** — the c2s half is handled, but cancelling currently leaves the partner's window open
- A **guild-city piece taking damage** (a siege, or any attack on a plot structure) → the destructible bodies are
  already decoded and placed, but nothing in the corpus ever shows one being damaged, so there is no destruction
  or construction grammar to reproduce
- **Level-up** captures across more classes/levels → fill the combo/spell/XP tables
- A **dungeon run** and the **faction/reputation** UI → the roadmap features

Contributing such captures is the single highest-leverage way to move the blocked items.

## License

Project Faolan is free software under the [GNU Affero General Public License v3.0 or later](LICENSE): anyone who
runs a modified version of the server for other players must offer those players the source of that version. The
Wireshark plugin in `Faolan.Wireshark/` is GPL-2.0-or-later, to match Wireshark, which it links against.

The game data in this repository (`faolan.db`, `faolan.sql` and the test fixtures, derived from the Age of Conan
client and retail traffic) belongs to Funcom and is not covered by either licence. [NOTICE](NOTICE) lists every
exception, including the CC BY-SA wiki data and the archived GPL sources of earlier versions.
