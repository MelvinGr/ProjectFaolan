# Raids

A raid is the team system one level up: a set of teams rather than a set of characters. Everything follows from
that — its leader is a team, its roster messages carry whole teams, and the two messages that have no team
counterpart (move a member between teams, swap two members) exist precisely because a team has no sub-teams.

**The roster messages were not observed against these layouts.** One raid capture (a level 80 raid in the
Chamber of Lost Dreams) carries `RaidAcceptInvite`, `DispatchRaidInvite` and `DispatchYouJoinedRaid`, and no other
roster message; the codecs below have not been checked against those bytes. Every method, parameter list and
body layout here comes from the client: `docs/re/aoc-client-rpc-methods.json` for the signatures and the
`CSPlayerInterfaceDispatch_t` readers for the bodies. That is why the page keeps saying which reader; a raid message
is only as good as the function that reads it. The gaps are registered in
[`../protocol/gaps.md`](../protocol/gaps.md), not smoothed over.

## Why the bodies are not guesses

Every raid body is built out of records retail did send, byte-exactly, in
[`teams-trade-friends.md`](teams-trade-friends.md):

| client type | what it is | pinned by |
| --- | --- | --- |
| `cTeam` | a whole team — id, leader, members, settings | `DispatchYouJoinedTeam` f693, byte-exact |
| `cCharacter` | one member record | `DispatchYouInvitedToTeam` f678 / `DispatchTeamInvite` f680, byte-exact |
| `ID32` | `[u32 class][u32 instance]` | every captured team and guild message |
| string | `[u16 len][latin1]` | the same |
| list frame | `(count + 1) × 0x3F1` | the same |

The load-bearing check is that the client reads a raid's team through the **same function** as a team's:
`FUN_00557960` serves `DispatchYouJoinedTeam`, `DispatchRaidTeamJoined` and `DispatchRaidTeamUpdate` alike, and
`FUN_005574d0` serves the member vector and every raid `i_cWho`. So `TeamRosterCodec` and `TeamMemberRecordCodec`
declare the raid methods rather than being copied; `RaidCodecTests` asserts the raid announcement equals the
captured team bytes.

## Messages

### c2s — `CSPlayerAgent`

```
0x68 RaidCreate()                                            (empty)
0x69 RaidLeave()                                             (empty)
0x6A RaidInviteTeam(ID32 teamID)
0x6B RaidInviteTeamAccept(ID32 teamID)
0x6C RaidInviteTeamDecline(ID32 teamID)
0x6D RaidKickTeam(ID32 teamID)
0x6E RaidKickCharacter(ID32 characterID)
0x6F RaidMoveTeamMember(ID32 characterID, ID32 destinationTeamID)
0x70 RaidSwapCharacters(ID32 characterID, ID32 characterID2)
0x71 RaidInviteCharacter(ID32 charID, string message)
0x72 RaidInviteCharacterByName(string charName, string message)
0x73 RaidAcceptInvite(ID32 charID)
0x74 RaidDeclineInvite(ID32 charID)
0x75 RaidSetLootOption(int lootMode, bool useNeedGreed, int lootThreshold)
0x76 RaidSetMasterLooter(ID32 characterID)
```

`RaidSetLootOption` is `TeamSetLootOption` field for field, and that one IS captured — the same
`[u32 mode][u8 needGreed][u32 threshold]`, so `TeamLootOptionCodec` serves both.

### s2c — `CSPlayerInterface`

```
0x93 DispatchYouJoinedRaid(cMatch)                       RaidMatchCodec
0x94 DispatchRaidTeamJoined(cTeam)                       TeamRosterCodec
0x95 DispatchRaidTeamLeft(ID32 teamID)                   EntityIdCodec
0x96 DispatchRaidTeamUpdate(cTeam)                       TeamRosterCodec
0x97 DispatchRaidCharacterUpdate(cCharacter)             TeamMemberRecordCodec
0x98 DispatchRaidNewRaidLeader(ID32 teamID)              EntityIdCodec
0x99 DispatchRaidLootOptionChanged(mode, needGreed, threshold)   TeamLootOptionCodec
0x9A DispatchRaidNewMasterLooter(cCharacter)             TeamMemberRecordCodec
0x9B DispatchRaidInvite(cCharacter who, string message)  TeamInviteCodec
0x9C DispatchRaidTargetIsBusy(cCharacter)                TeamMemberRecordCodec
0x9D DispatchRaidIsAlreadyInRaid(cCharacter)             TeamMemberRecordCodec
0x9E DispatchRaidInvitationTimedOut(cCharacter)          TeamMemberRecordCodec
0x9F DispatchRaidTargetDeclinedRaidInvite(cCharacter)    TeamMemberRecordCodec
0xA0 DispatchRaidYouAreNoLongerInvited(cCharacter)       TeamMemberRecordCodec
0xA2 DispatchRaidCantInviteInvalidSubscriptionFlags(cCharacter)
0xA4 DispatchRaidCantCreateInvalidMemberSubscriptionFlags(cCharacter)
```

**`i_cWho` is the whole member record, not an id.** Nine of the sixteen carry a `cCharacter`, which reads like an
ID32 from the name and is not — the client calls `FUN_005574d0` on every one of them. A raid message answered with
eight bytes would desync the stream on the tenth field.

`0xA2` / `0xA4` are the subscription-flag refusals — a live-service entitlement check we model nothing of, so they
are never sent.

## `cMatch`

`DispatchYouJoinedRaid`'s parameter is called `i_cMatch` and read by `FUN_005584c0`, which is that reader's only
caller in the exe. Despite the name it is the raid record and nothing else.

```
[ cTeam ]                                     the raid: id, leader, member list, settings
[ u32 (count+1)*0x3F1 ][ cTeam × count ]      the member TEAMS
[ u32 (count+1)*0x3F1 ][ ID32, bool, bool ]   one entry per character, stored in a map keyed by the ID32
[ ID32 ][ u32 ][ bool ][ ID32 ][ u32 ][ u32 ][ u32 ]     33-byte tail
```

We send the header `cTeam` with the raid's id, the raid leader and an **empty member list** — the people are in the
sub-teams — plus the raid's settings block. The flag map goes out empty and the tail zero.
`[V0: the cMatch header team]` `[V0: the cMatch tail]`

## What the server does

`RaidService` (`Faolan/CSPlayerAgent/RaidService.cs`) holds the raid as an ordered list of team ids and asks
`TeamService` for each team's `cTeam` when it needs one on the wire. There is no raid roster of its own, so raid
membership cannot drift out of step with team membership: a raider is someone in one of the raid's teams.

| action | what happens |
| --- | --- |
| `RaidCreate` | the caller's team becomes a one-team raid; a solo player gets a team first |
| `RaidInviteCharacter` / `…ByName` / `RaidInviteTeam` | a pending invite, and `DispatchRaidInvite` to the target — a team invite is shown to that team's LEADER |
| `RaidAcceptInvite` | the accepter's **whole team** joins; they get the raid, the raid gets the team |
| `RaidLeave` / `RaidKickCharacter` | the raider leaves their team too — a raid slot is a seat in one of its teams. Their team leaves the raid only when it is gone |
| `RaidKickTeam` | the team leaves the raid and survives as a team |
| `RaidMoveTeamMember` / `RaidSwapCharacters` | re-seat raiders between the raid's own teams; both teams are re-announced |

Two rules mirror the team tier deliberately: the inviter is taken from **our** pending-invite table rather than the
echoed body (a forged accept must not pull anyone into a raid), and a raid down to **one team** dissolves, exactly
as a team down to one member does.

Two rules are the raid's own:

- **The leader is a TEAM.** `DispatchRaidNewRaidLeader` carries an `i_cTeamID`, so when the leading team leaves,
  the next team takes the lead — not the next character.
- **A one-member team inside a raid is legitimate.** `TeamService.Remove` dissolves at one member, which is right
  for a standalone group and wrong for a raid slot, so the move/swap path goes through `TeamService.MoveMember`,
  which does not dissolve.

There is no `~Raid` chat channel. Only `~Guild` and `~Team` appear anywhere in the corpus, so adding one
would be inventing a channel retail does not have.

## Raid bosses: Chamber of Lost Dreams

The Chamber of Lost Dreams (map 6427) is a 24-player raid on Saddur, Strom, Mithrelle, Lu Zhi and The Entity, captured
once. Each boss is a creature kit (`CreatureKits`) with a `BossScript`, and every value
in them is read off that capture; the kits' doc comments give the sample each one rests on.

**Casts.** A boss's casts are `CreatureCastAttack`s like any creature's, with what a boss needs on top:

- a cast **on itself** (`OnSelf`): the `Magic:Attack` begin and complete name the boss. Strom's three tactics, Lu
  Zhi's buffs, Mithrelle's Summon Worms;
- an **area** (`Area`): every living player within the radius takes the hit. Centred on the boss for a burst
  (Hopeless Reality, Knockout Cleave, Silence of the Void), on the target for a splash (Wrath of the Entity), or on a
  fixed spot of the room (`AreaCenter`);
- an effect that **lands on the target** (`LandsOnTarget`) from a cast on itself: the begin names the boss, and what
  it sends lands on the player it is fighting;
- a creature the cast **leaves behind** (`Summon`, a `CastSummon`): a pool, a void, a beam, at the caster, its
  target, a number of players near it, or fixed spots in turn, standing for a lifetime and then fading. It counts among
  the caster's adds, so a wipe takes it away. A summon can carry a kit of its own (`CastSummon.Kit`) when the type
  is sent out as more than one thing: The Whisperer's acid and flame orbs are both type 22232. An orb goes after its
  player, bursts once within 6 (its own begin, complete and health records, all naming the orb), and goes half a
  second later (`CreatureKit.SpentAfterCasts`);
- a cast that **opens on another animation** (`FreshActionId`): Neesa's Shadow Visage carries 177217 on its first
  begin of a fight and after a gap past 35 s, and 52738 otherwise;
- casts that come in **bursts** (`BurstCount`, `BurstEverySeconds`): a few close together, then a long wait;
- the **health record's spell** (`HitSpellId`) where the hit is the cast's effect spell, and its **school**;
- the **damage** (`Damage`), the median health record the capture shows on a level 80 player, in place of the
  melee-scaled interim the other creature casts deal; 0 for a cast that deals none;
- the **cadence**: `IntervalSeconds` is the median between one boss's begins of the spell (retail's bosses cast on
  their own timers, longer than cast time plus recast), and `FirstSeconds` the first begin after the pull.

A kit can also carry an **aura** (`CreatureKit.Aura`): with no cast record, its health record lands every
`IntervalSeconds` on each living player within its `Area` (the nearest `MaxTargets`, when set), from `FirstSeconds`
after the pull, or after it appears for a creature a cast or the fight's clock left. This is how a pool, a void or a
breath lane hurts: the helper stands where it was put, never swings, and pulses.

Every player near a caster is sent each phase of every creature cast, not only the player it is aimed at: the raid
capture's client was sent every boss cast, whoever it targeted.

**Lines.** A boss's line is the client-side scry script `0x4143BB` started with
`SourceChar=50000:<boss handle>;StockphraseNr=<n>;Use3DVoice=0`. Retail sends every client in the room the start once
per player in the room, each framed to that player; the client then asks for `{stock_1nn}`
(`PlayStockphraseAsSubtitle`), which `StockConversationService` answers. The record is byte-exact against the
capture (`RaidBossTests`).

| boss | pull | later lines | adds |
| --- | --- | --- | --- |
| Saddur | `{stock_121}` | | |
| Strom | `{stock_120}` | `{stock_124}` 98 s in | |
| Mithrelle | `{stock_118}` | | four Summoned Chill Crawlers 3 s in and every 51.5 s, one at each of four spots |
| Lu Zhi | `{stock_122}` | | |
| The Entity | `{stock_123}` | `{stock_127}` with each wave; `{stock_129}` when the raid is beaten | an Apotheosis, a Xenomaster and a Vivifier of Yag 1 s in and every 124.5 s, each wave at the next of three spots |

**The fight's life.** The pull (the boss's first engagement) starts a `BossFight` on the boss and speaks the pull
line; the zone tick advances its clock and queues the lines and waves due, which `EncounterService.RunBossStep`
carries out. Wave adds are engaged on the boss's target the moment they appear. A fight that ends with the boss alive
speaks the wipe line, takes the boss's living adds away and puts its casts back on their openers. Lu Zhi is not in the
room until Mithrelle dies: retail spawns him in the frame after her death, and so does `BossScript.DeathSpawn`. The
adds and Lu Zhi are in `CreatureKits.SummonedTemplateIds`, so a stored placement of one is skipped at zone load.

Not scripted: The Entity's second phase (two Mental Projections, a pair of Photon Beam casters at its feet, its
`{stock_125}` line), the line it sends one or two players on the pull (`{stock_128}`), Lu Zhi's line to an approaching
player (`{stock_116}`), the bosses' buffs on themselves (the casts go out; the buff records do not), and a boss
coming back with a new handle after a wipe, as retail's do.

## Raid bosses: the Slithering Chaos and the Palace of Cetriss

The two level 80 T6 raids are scripted the same way, from one full clear of each: the Slithering Chaos (map 3078) in
one capture, the Palace of Cetriss (map 3082) in three. Every value is in the kits' doc comments. The raids' bosses
cast on the animation 230513 (`CreatureKits.RaidCreatureCastAction`), the Palace's humanoids on 52738. Each cast's
lead, animation, cast time and target are its captured begin's: the Avatar of Yig's casts lead with 270 at a target
and 0 on itself, and the rest with 45. An instant cast's records carry no activation (field 12).
`CreatureKitCaptureTests` holds every kit cast to one captured begin record, byte for byte.

**Lines.** The Slithering Chaos's bosses speak none. The Palace's speak by name rather than by number
(`BossVoice.NpcSpecific`): the scry script `0x30E428` started with
`SoundSourceNPC=50000:<boss handle>;Stockphrase1=npc_specific_stock_<nn>`, sent the same way, once per player in the
room to every client; byte-exact in `T6RaidBossTests`.

**The chain.** Each raid's next boss, and the creature that carries a fight's loot, comes in on a death
(`BossScript.DeathSpawns`), and none of them stands in the room before:

| dies | comes | where |
| --- | --- | --- |
| the Zealot of Yig at (297.2, 177.9, 304.6) | the Avatar of Yig's first form (21306) | (287.3, 177.9, 305.6) |
| the Avatar's first form | the Avatar's Treasures (22782) | where it fell |
| the Avatar of Yig at (364.9, 173.8, 201.0) (21311) | the Avatar's Treasures (22783); its last form (21319) | (360.2, 174.5, 198.1); (405.8, 173.9, 261.2) |
| the Avatar's last form | the Avatar's Treasures (22784) | where it fell |
| The Whisperer | Desert Raider Sagaris (22235) | (309.1, 87.9, 179.9) |
| The Emerald Lotus at (251.6, 52.4, 399.6) (22270) | Cetriss (22216) | (334.4, 95.4, 206.5) |
| Cetriss | Ethram-Fal (22217) | (252.1, 81.8, 303.9) |

The Avatar's first form comes in 6 s after the Zealot's death, its last form 11 s after the waiting Avatar's, and
Cetriss 97 s after the Lotus's, once the Aquilonian Envoy has spoken (`BossDeathSpawn.DelaySeconds`); the rest come in
the frame of the death. A delayed spawn waits on the zone (`PendingDeathSpawns`), since 97 s outlasts the corpse. Lady Zelandra, Heng Shih and Neesa do not die in retail: their fight ends
short of it, and the raid then kills The Emerald Lotus.

**The Whisperer's lines.** Before the pull The Whisperer says `npc_specific_stock_02` to each player who comes near
(`BossScript.Approach`): in the capture 21 players heard it 5.5 to 8.4 s, a median 7.2 s, after first coming within 50
units of it, wherever they stood, and two heard it again after leaving and coming back. The record names that player
and goes to the room; only the named player's client plays it. Here a player who has stood within 50 units for 7.2 s
hears it, once, until they go beyond 60. 279.4 s into its fight it says `npc_specific_stock_01` to the room.

**A change of spells.** 54.1 s into its fight the second Avatar of Yig (21311) swings, and casts Undertow, Primacy
and Spines of Set, as a second set of spells (5064640, 5065082, 5065077, 5065078) with the same reach and timing, and
casts no more Smites; its voids and Resplendent Beam go on as before. A kit's `Phases` carry this: each is a cast set
that takes over a set time after the pull, a cast it shares with the set before keeping its clock and a new one opening
on its own `FirstSeconds`, counted from the switch. The Avatar's health reaches no client, so the capture can place the
switch only in time (62 % of the way through an 86.6 s fight), and the switch here is on the fight's clock.

**Loot.** These raids' loot is in a bag left by a creature the raid kills after the fight, or by the boss itself: the
Avatar's Treasures (a chest that takes the raid's blows and never strikes back), Desert Raider Sagaris for the Yothians
and The Whisperer, The Emerald Lotus for the courtyard's three, and the Emerald Leviathan, Igneous, Cetriss and
Ethram-Fal themselves. Each leaves the bag the capture shows it leaving (`BossLoot`), whole, in place of the map's random
pool, with coins rolled as for any bag of items; each was captured once, so the bag does not vary. The Avatar's first
Treasures left no bag in reach of the capture and drop nothing.

| boss | casts kept |
| --- | --- |
| Avatar of Yig, first form | its swing as a cast, Smite, Abject Darkness, Eradicate |
| Avatar of Yig at (364.9, 173.8, 201.0) | its swing, Abject Darkness, Primacy, Undertow, Spines of Set, Smite, Resplendent Beam |
| Avatar of Yig, last form | its swing, Abject Darkness twice, Primacy, Smite, Spines of Set, Rapture, Baptism by Fire, The Horror of Yig |
| Zealots, Apostles, Disciples of Yig | Tempest, Castigate, Censure |
| the Yothians | Shed Skin, Acid and Fire Breath |
| The Whisperer | Charge Orbs, the Acid, Flame and Chaos Laced Orbs, Whispers from Yuggoth, Bad Omens from 596 s |
| Emerald Leviathan | The Light Fantastic, The Color of Magic, Bioengineering, Alchemy |
| Igneous | Burning Sands |
| Lady Zelandra, Heng Shih, Neesa | Total Domination, Grip and Flames of Bel, Derketo's Ruin, Phase, Rupture; Hammer and Anvil; Shadow Visage, Shuriken Blades |
| Cetriss | Call of the Infinite, Dark Spear, Lost Souls, Manifestation of Infinity |
| Ethram-Fal | Viscous Seed, his swing as a cast, Affliction, Living Lotus, Lotus Regression, Syphon |

**Helpers.** Much of these fights' damage comes from creatures the boss's casts or the room's clock bring in, each with
its own aura or cast (`CreatureKits`, with the measured values on each kit):

| fight | what a cast leaves (`Summon`) | what the fight's clock brings (`BossScript.Hazards`) | auras on the boss |
| --- | --- | --- | --- |
| the Avatar of Yig | voids at the target (Abject Darkness; the last form's stronger ones), Bombardments at the target (Baptism by Fire) | | |
| The Whisperer | an orb that goes after a player and bursts (the three Laced Orbs) | | |
| the Yothians | a pool where the Yothian stands (Shed Skin); breath lanes at two spots of the hall in turn, three a burst (Acid and Fire Breath) | | Acidic Meltdown, Charred |
| Emerald Leviathan | an emitter (The Light Fantastic), beams on three players (The Color of Magic), spores at four beds (Bioengineering), an Emerald Leviathan (Alchemy) | | |
| Igneous | | rocks rising at the walls, Stone Spears, Brittle Back sand storms, Visceratus | |
| Neesa | blades at her target (Shuriken Blades), a shadow that strikes once (Shadow Visage) | | |
| Cetriss | | Faceless God wails in bursts of five, the two Faceless Forms whose 13 s cast kills unless they die first | |
| Ethram-Fal | Lotus Spores at two beds (Living Lotus), a mortar at the target (Lotus Regression) | Corroding Spore Clouds at six beds | |

Retail casts some of this from creatures that stand outside any fight, and those casts are left out, because a boss
casting them would send records retail never does (the cast's caster, animation and target, and the health records'
source):

- the Leviathan room's corner emitters (type 22255), whose Amplified Light (5052003, effect 5052004) names the emitter;
- the hidden Faceless God casters stacked at (334.4, 101.7, 205.0) in Cetriss's hall: 24 cast Writhing Chaos (5052585,
  effect 5052586) at players and one casts the Surges of Chaos (5052648) and Madness (5052657). None of them has a
  placement in our data;
- Mithrelle's Ice Storm (4887784), aimed at a marker she puts down half a second before each cast, an untyped creature
  this server cannot spawn.

Open work tracked in #223.

The Wail of Madness is folded into its Chaos twin.

Not scripted: the Avatar's tracers, Luminescent Foci and Light Beam Casters, and its Eradicate helper, whose effects
name no health record or whose trigger the capture does not show; the Memories of the Dark Pharaoh; Ethram-Fal's Seeds
of Life, Augmented Lotus Fiends and the lotus copies that cast his Viscous Seed and Syphon; the Yothians' Devour and
Berserk; the three lines that close the Zelandra fight and the Envoy's four.

## World boss: the Black Dragon

The Black Dragon (type 21508, level 80, 20,125,000 health) is the world boss of the Tarantia Noble District (map 2010),
captured once with 165 players on it. It is open-world, not an instance: `WorldBossEvents.BlackDragon` holds the
summoning, and `CreatureKits` the dragon's casts. Every value is read off that capture.

**The summoning** (`WorldBossRun`, one per copy of the map, advanced by the zone tick and carried out by
`EncounterService.RunWorldBossStep`):

| at | what | record |
| --- | --- | --- |
| 0 s | four Dragon Cultists (type 21520, neutral, 9,210 health) appear on fixed spots in a ring north of the dragon's spot | spawn |
| 0.3 s | each takes up the ritual | `BccAction` 41413 |
| 60.3 s, then every 60.5 s, five times | each performs the ritual | `Emote` 220047 |
| 304.2 s | the Black Dragon lands, hostile, at (876.2, 177.9, 707.8) | spawn |
| 304.4 s | its arrival | `BccAction` 16984 |

**The calendar** (`WorldBossCalendar`). Each world boss has a month (`WorldBossEvent.Month`; the Black Dragon's is
December), and its window opens on the first Wednesday of that month, the third in December, for a week. That is the
community's record of retail ([World Bosses: collated data 2.0](https://forums.funcom.com/t/world-bosses-collated-data-2-0/295241));
the August boss's captures fall inside its week but cannot tell a week from the month, and retail's start hour is
unknown, so both are settings: `WorldBosses:WindowDays` (7) and `WorldBosses:StartHourUtc` (0), with
`WorldBosses:Enabled` (on) to turn the calendar off.

While the window is open, each copy of the map runs its own summonings:
- a run that finds the window open with nothing under way (the window opening, or a server start mid-window) arms a
  summoning a random 0 to 60 minutes off;
- the boss stays until it is killed;
- once its corpse has faded, the next summoning comes 1800 s plus up to 1800 s later, the client's tweak table's
  `WorldBoss_SpawnTimer` and `WorldBoss_SpawnTimerRandom` (RDB 1000516,
  [client-tweak-table.md](../rdb/client-tweak-table.md)).

When the window closes a pending summoning is dropped, and a boss still out stays until it is killed. Nothing is kept
across a restart. The GM command `.worldboss start` summons the caller's map's boss at any time, `.worldboss` shows
the run, and `.worldboss calendar` lists each boss's window. What the respawn timer runs from on retail was not
captured. Open work tracked in #222.

**The fight.** The dragon is rooted (283 of its 289 stops are at one spot). Its casts, timed from its arrival:

| spell | first | then | hit |
| --- | --- | --- | --- |
| Funeral Flames (action 66779, the opener) | 2.0 s | once | 1,911 fire to every target within 25 m |
| Fireball | 17.1 s | once more, 5.1 s later | 5,771 fire to its target |
| Dark Flames | 36.2 s | every 42.8 s | 3,175 fire within 25 m |
| Shockwave | 46.5 s | every 63.9 s | 1,251 crushing within 40 m |
| Funeral Flames | 56.2 s | every 42.8 s | 1,911 fire within 25 m |

Its area casts strike players and its own cultists (`WorldEntity.RitualFor`) and no other creature, pets and guards
beside them included. A cultist they kill dies as a player's kill does (target drop, death pose, `LimboDeath`), with
no bag and no experience; in the capture all four are dead 63 s after the dragon lands.

`Mini-Pet: Black Dragon` (type 21562) shares the boss's name, so a summon spell resolving its creature by name skips
the world boss types (`PetService`), and the importer keeps a creature named like a vanity summon when it has no
owner (`SpellEffectsModule`).

Not modelled: the dragon's melee (Crushing, every 2-3 s), the instant spell 4990162 it casts twice early on,
Shockwave's 4 s follow-up effect (spell 5028450), and the cultists' corpses fading 31 s after death rather than on the
usual timer. `WorldBossEventTests` pins the clock, the records and the cultists' deaths.

## World boss: the Black One Executioner

The Black One Executioner (type 21549, level 80, 10,350,000 health) is August's world boss, in White Sands (map 10800).
It is captured in fourteen sessions from 6 to 11 August 2026, inside its week, and dies seven times in one of them.
`WorldBossEvents.BlackOneExecutioner` holds the summoning and `CreatureKits` its casts.

**The summoning** is the Black Dragon's, with Prisoners as the heralds:

| at | what | record |
| --- | --- | --- |
| 0 s | two Prisoners (type 21565, 4,605 health) appear at (720.8, 87.5, 604.1) and (718.3, 88.0, 607.9) | spawn |
| 0.2 s | each takes up the ritual | `BccAction` 41413 |
| 61.2 s, then about every 60.5 s, five times | each plays its emote | `Emote` 60375 |
| 304.1 s | the Executioner arrives, hostile, at (776.3, 69.3, 598.5), 61 m east of them | spawn |
| 304.3 s | its arrival | `BccAction` 41413 |

**The execution.** It walks to the nearer Prisoner, marks it (Executioner's Mark, on its opening animation 177217) and
kills it, then does the same to the other, 9.8 s later in the capture, and only then turns on the players, whoever is
next to it (`WorldBossEvent.ExecutesHeralds`). The Prisoners die as the cultists do (`LimboDeath` 41877). It is seen
350 m from its spot mid-fight, so it has no leash (`WorldBossEvent.Roams`).

**The execution** is two parts, as on retail (`CreatureKits.ExecutionersFinisher`). The mark deals nothing: it lands a
10 s debuff from the boss on its target, and the boss's melee swing with `combo_npc_blackone_execute` (4991771) begins
at once. The boss walks to its target and strikes once it is in reach, 1.0 to 10.7 s after the mark in the captures
(median 3.7 s); a mark that runs out first ends with no strike. The strike is a melee hit (`DamageResultIIR`,
slashing), with no health record naming a spell: a median 33,124 over the 59 captured strikes on players (15,638 to
105,233). Retail decides at the swing whether it kills. A killing swing is a fatality naming one of the nine finishers
of the 2H-Sword group (3964232), each at its own recharge and activation; as it lands the mark ends, the target dies and
the boss takes Fatality (5070797) for 10 cs. A swing on a target that will survive is the combo's plain step, and if the
target weakens enough to die to that strike anyway, the boss takes no Fatality. The
mark's apply carries 1 in `Descriptor[4]` on all 113 captured marks, which no other buff here does; what that word
states is not decoded. `ExecutionFinisherCaptureTests` holds each of these records to its captured bytes.

**The fight**, timed from its arrival (it takes on the first Prisoner as it lands; the 40.4 s to its first mark is
its walk over):

| spell | first | then | effect |
| --- | --- | --- | --- |
| Executioner's Mark (4991790) | 40.4 s | bursts of three, 12.4 s apart, every 93 s | a 10 s debuff on its target, which the finisher then strikes |
| Lightning Storm (4991791) | 72.2 s | a median 23.5 s | leaves a storm (type 21558) where its target stands |
| Executioner's Mask (4991773) | 131.3 s | every 93 s, 2.2 s before each later burst of marks | on itself |

A storm casts Indestructible (4051896) and Lightning Storm (4991792) on itself as it appears, then strikes every
player within 3 m every 2 s from 2.2 s in, a median 990 electrical (4991793). The 3 m and the 90.5 s it lasts are the
spell's own; each captured storm dies 91 to 107 s after it appears.

Not modelled: the instant spell 4991795 it casts as it first strikes a player, its one 4,728 electrical hit (4991794),
the 31 s the Prisoners' bodies lie before they go, the other swing animation (96406) some of retail's finishers open on,
and the tenth of a second retail leaves between the Fatality and its end (here the end follows at once). `ExecutionerWorldBossTests` pins the clock, the order of its
victims and the storm; `CreatureKitCaptureTests` holds each cast to its captured record.

The White Sands imports kept nine of this fight's creatures as permanent placements, standing level 80 in a level 10
to 20 zone: a world boss's heralds and boss, and what a creature's kit calls up, are never loaded as placements, and
the NPC import no longer harvests them.

## World bosses: what the defenders get

Every world boss hands out the same two buffs, neither with a caster (`WorldBossRun`, carried out by `WorldOutbound`).
The captures hold eight deaths: seven of the Executioner, in the level 80 Assassin's White Sands capture, and one of the
Black Dragon, in the level 80 Demonologist's Tarantia capture.

- **Defender of Hyboria** (4999750, 90 s): every 60.6 s from the boss's arrival, all at once, to each player who has
  hit it since the last pulse, a pet's hits counting for its owner. The first comes 60.1 s after the Black Dragon
  lands, the pulses then run 60.5 to 61.1 s apart, and in the Executioner's fight the first reaches no one, since it is
  still killing its Prisoners. Both caster words are zero, on the apply and on the end twin, in the Tarantia and
  White Sands world boss captures. When the boss dies a last round goes out with the Slayer buffs, off the pulse clock,
  to every defender still there: 5.4 s after a pulse in one kill, to all 52 players that pulse reached and 8 more.
- **Slayer of the ...** (`WorldBossEvent.SlayerSpellId`, 32 days): 1.03 to 1.15 s after the boss's `LimboDeath`, to each
  defender who does not carry it yet, right after its Defender of Hyboria. The 45 captured grants are all the full
  276,480,000 cs, with both caster words zero, and none is to a player seen carrying the buff. Their expiry stamp runs
  past 2^31 ms, so its high word is `FFFFFFFF` (`ServerUptimeClock.ExpiryAt`). A defender who carries it keeps it as it
  is. It is kept across logins (`BuffService.ShouldPersistBuff`) and sent again at world entry, now attributed to the
  null character (the class word, then a zero instance); every captured one has a zero high word. Its time left is
  retail's 32-bit arithmetic (`WorldBossEvents.SlayerResendCentiseconds`): the time left times 100, wrapped to 32 bits,
  divided by 100. The full 32 days come back as 18,781,962 cs (52.17 h), and that shortened time is what the buff then
  has; a time up to 42,949,672 cs comes back unchanged, so it wraps once. The time is shortened when the buff is saved
  (`PlayerPersistenceService.BuffRows`), so time offline comes off the shortened time and never off the 32 days. None of the 366 captured re-sends is above
  18,781,962, and the three that follow a grant in the same session are within 6 s of the rule.

Not given yet. In the captures Hunter's Troves follow all eight deaths and Slayer's Caches five of them; no Protector of
Hyboria follows any:

- a Hunter's Trove (the Executioner's 4993302, the Black Dragon's 4993293);
- a Slayer's Cache (4993314 and 4993305);
- Portent Relics (5028431), which the Keeper of Portent Relics in Old Tarantia trades for items;
- Protector of Hyboria (4999752, 1 h), whose text says the player "will not be rewarded again while this effect is
  in place".

In the captures, players carry 13 troves to one cache, and one is seen receiving a relic and a trove together. The
item rows are stubs with no name or quality, and the relic has none, so the boxes could not be opened yet.
`WorldBossRewardTests` holds the four captured buff records byte for byte.

## Gates

`RaidBossTests` pins the bosses' line record, waves, openers, wipe, death spawn and area targeting.
`RaidCodecTests` pins each raid body against the captured team bytes it is made of, plus round-trips for `cMatch`
and the three c2s shapes with no team twin. `RaidServiceTests` pins the state machine — including that a real
raid's `cMatch` round-trips through its own codec, which is what would catch a list frame or a field width going
wrong.
