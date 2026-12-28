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

## Dungeon bosses: the Sepulcher of the Wyrm and the Caravan Raider's Hideout

Two level 80 dungeons are scripted the same way: the Sepulcher of the Wyrm (map 3077), from two runs that pulled each
boss (Jarl-Kosh four times, the kill among them), and the Caravan Raider's Hideout (map 3033), from two runs. Every value
is in the kits' doc comments. Each cast's begin and complete is rebuilt from its kit and held to the bytes retail sent,
byte for byte, in `DungeonBossTests`. The Hideout's bosses cast on 52738, the Custodians on 66765, the Osseous
Abomination and the Children of Yig on 230513, and Jarl-Kosh on 52738. Every cast leads with 45 except the
Abomination's Ground Slam and Pulverize V, which lead with 0. None of these bosses speaks a line.

| boss | casts kept |
| --- | --- |
| Jarl-Kosh the Lotus-Haunted (21086) | Poisonous Barrage at the pull and from 36.8 s, Corruptive Blitz, Consume Lotus Powder, Poisonous Helicoid back to back (he never swings) |
| Osseous Abomination (21087) | Ground Slam, Cave-in, Violent Swipe; from 66.5 s Seeing Red and Pulverize V in their place |
| Custodian of Yoth (21088) | Censure Outsider |
| Supernal Custodian of Yoth (21167) | Censure Outsider, Conjure Yoth-Gate, Assemble Support, Reunion |
| Forsaken and Forlorn Children of Yig (21090, 21091) | Chide |
| Medjian the Unholy (12127) | Abyssal Frost Bolt back to back, Frost Void (on its target), Forgotten Soul, Soul Binder, his rite |
| Vral the Wrathful (12126) | Ritualist's Shield, Bleeding Wounds, Invocation, Reign in Blood, Bloody Tongue |
| Jathred the Life-Drinker (12128) | Drain the Blood, Essence of the Life-Drinker, Mark of the Life-Drinker, his rite |
| Sethik Bloodblade (10230) | Incapacitate Foe, Capture, Blood Ward, his rite |

**A channelled summon.** Jarl-Kosh's 15.5 s Corruptive Blitz raises a lotus copy of him (21284) where each of six
players stands every 2.5 s of its channel, six sets in all, and none when it lands. `CastSummon.EverySeconds` carries
this: a cast whose summon has it leaves a set at each multiple of it from the begin, and nothing on landing. Each copy
stands 8.4 s and pulses Paralytic Toxin within 4 each second. The Abomination's Cave-in leaves rubble (21180) where its
target stood, which hurts whoever stands in it for the rest of the fight. The Supernal Custodian's Children of Yig come
on its fight's clock: a pair at the room's two side doors every 20.2 s from 3 s, and one at the Yoth-Gate every 20 s
from 12.9 s.

Not scripted:
- Jarl-Kosh's Catalyze, whose 20.5 s channel Consume Lotus Powder cuts off after 4.5 to 6 s.
- The Yoth-Gates the Supernal Custodian conjures.
- The Forlorn Child that replaces a Forsaken one in two of six pairs.
- The Serpent Pillars.
- Medjian's Forgotten Soul creature.
- Vral's Blood pools and Ritual Flames, which name no health record.
- Jathred's Sanguinary Revival, which came at different times in the two fights captured, and a rite for Vral, whom no
  normal-mode capture shows beginning one.
- The Powder Kegs the Hell Walker Saboteurs set.

**The rite.** Each Hideout boss begins his own Blood for the Blood God (4826764, 4928082, 4832563, 4932903) at a tenth
of his health: a 20 s channel that pulses 4826767 on everyone within 30 every 3 s. The five captured in normal mode
were cut short by the kill; the four in the epic Hideout ran whole, and landing kills the caster with 4928943, whose
health record names him as his own killer with death reason 10. [V3: EpicDungeonTests.TheRitesDeath_GoesOutAsRetailSentIt]

## Dungeon bosses: the epic Hideout, the epic Scorpion Cave and the Halls of Eternal Frost

`EpicDungeonKits` scripts the epic Caravan Raider's Hideout (3043), the epic Scorpion Cave (3055) and the Halls of
Eternal Frost (1081) the same way, and `NamedBossKits` the named bosses of open zones and small dungeons. Each cast's
begin and complete is held to retail's bytes. [V3: RaidEncounterCaptureTests.EveryCast_GoesOutAsRetailSentIt]

| boss | casts kept |
| --- | --- |
| Sethik Bloodblade (21285) | Incapacitate Foe, Capture, Blood Ward, 4994522, his rite |
| Medjian the Unholy (21286) | Frost Void, Forgotten Soul, two Soul Binders (each brings a Forgotten Soul, 21298), Abyssal Frost Bolt back to back, his rite |
| Jathred the Life-Drinker (21287) | Drain the Blood; from 33.9% health the Essence, Mark and Purge in its place, Hell Walkers four times, his rite |
| Vral the Wrathful (21288) | Ritualist's Shield, Bleeding Wounds, Invocation, Reign in Blood at 74.5, 49.6 and 24.8%, his rite |
| the Demigod of Acheron (20524) | Withering, Rain, both Wails, Tail Lash, Hell Barbs back to back; from 50% another Tail Lash, Seasons of the Abyss and three waves of six Bloodletters (21539) |
| the Scorpion Archer Prince (21532) | Flailing Slash, Rancid Volley, Berserker Toxin, Bow Shot back to back |
| the Scorpion Zealot (21533) | Abominable Evolution, Brood Call, Sting of Set back to back; at 49.2% the Evolution whose landing makes him the Abomination |
| the Scorpion Abomination (21534) | Brood Call, Scorpion's Sting, Dread Claw |
| Constantius (21535) | Deathly Resilience, Touch of the Grave twice, 4843972, 566504, 566500, 4843998 |
| The Shah (21523), the Tyrant (21526) | Relentless Venom, Giant Claw Crush, Fend, Fade back to back; Giant Claw Crush |
| the Soul and Spirits of Un Nefer (21152 to 21154) | Raiseth the Dead, Soul Bind; Awakening, Raiseth the Dead, Unholy Lightning back to back |
| the Acheronian Warlord (21157) | Gift of Acheron once, Shatterfield and its channel, 4819661, 4819646 |

**What these needed of the engine.** A channel can pulse (`ChannelPulse`; a pulse due as the cast lands is not sent),
break off part way (`BreaksAfterSeconds`), kill its caster (`EndsWith`) or bring its creatures in from its begin
(`CastSummon.FromBegin`). A form can change as a named cast lands (`BossNextForm.AfterSpellBaseId`). A caster with a
filler keeps its rounds to the clock (`CreatureKit.KeepsClock`): the captures show one whole filler before each timed
cast and no slip from round to round.

**Named bosses** (`NamedBossKits`): Nadjen the Defiler, Sofie Many Encounters, Gvael the Trespasser, the Vanir Shaman
(587), Audun Nightstalker, 9660, 9658, 12336, Saddur (9500), the Bat Demon, the Red Hand High Priest, the Prime
Apostle of Set and Hong Gildong.

Not scripted, because the captures do not settle it:

- **casts always broken off**: Jathred's Sanguinary Revival, the Archer Prince's Will of Selket, Constantius's
  Constantine Renewal, the Demigod's Abyssal Revival;
- **casts at no steady time**: Vral's Bloody Tongue and Mark of Pain, the High Priest's Righteousness, the Vessels'
  Evolve, and the health Vral wins back during Reign in Blood;
- **casts seen once or twice**: Sethik's 4994523, the Tyrant's Fend;
- **damage** of area casts that hit in too few of their captures: Seasons of the Abyss, 566500 and 4819661 deal none
  here, and nor do the copies Nadjen's Skeletal Shards bring (22371), of which 4 in 80 were seen to hurt anyone. The
  Vanir Shaman's bolts and 9660's Shockblast were all absorbed, so they deal what their level gives;
- **what breaks a Shatterfield channel** [V0: what breaks a Shatterfield channel]: the 23 captured ran 3 to 12.5 s, and each
  breaks here after one of those lengths, drawn at random.

## Raid bosses: the remaining raids

The bosses below are scripted from every captured fight of theirs in the shared corpus, one kit file per raid. A cast is
kept only when its captured fights agree on when it comes: on a clock from the pull, at a share of the boss's health
(`BelowHealthPercent`, `HealthSteps`, a `CreatureKitPhase`), or a set time after another cast of the same boss (`After`).
Every row's spell, timing and evidence count is in its kit's doc comment. `RaidEncounterCaptureTests` rebuilds each kept
cast's begin and complete, its abort where one was captured in the form the server sends, each hit's health record, each
line and each line's text, and holds them to retail's bytes. [V3: RaidEncounterCaptureTests.EveryCast_GoesOutAsRetailSentIt]

**Kyllikki's Crypt (1022), Yakhmar's Cave (1052) and The Dragon's Lair (1084)** (`CryptAndLairKits`)

| boss | casts kept |
| --- | --- |
| Champion of the Honorguard (14121) | Sadism (1) at 39.2% health, once; Sadism (2) at 29.9% health, once; Sadism (3) at 19.9% health, once; Sadism (4) at 9.6% health, once |
| Kyllikki (224) | Frost Javelin 2.5 s in, then every 2.3 s; Spray of Snowballs 20.0 s in, then every 20.0 s; Kyllikki 62.2 s in, once |
| Yakhmar (574) | Blizzard 0.5 s in, then every 41.1 s; Piercing Gaze 26.3 s in, then every 25.7 s; Yakhmar Shake 96.1 s in, once |
| Vistrix (9741) | Vistrix Profanity 12.9 s in, then every 17.6 s; Talon Sweep 26.2 s in, then every 27.7 s |

**The Black Ring Citadel (3034, 3044, 3045)** (`BlackRingCitadelKits`)

| boss | casts kept |
| --- | --- |
| Sabazios the Insane (11190) | Toxic Frailty 12.0 s in, then every 13.9 s |
| Yaremka the Soul Eater (8220) | Eat Soul 19.1 s in, then every 17.4 s; Power Smash 22.6 s in, then every 20.4 s; Pacify 38.9 s in, then every 38.4 s |
| Blood-fused Black Ring Gargoyle (11181) | Bleeding Wound Proc as the fight opens, once; Forgotten 23.1 s in, then every 21.9 s; PBAOE Fear 31.9 s in, then every 32.3 s |
| Excorant the Gargoyle Master (8221) | Excorant Immunity Shield 0.5 s in, once |
| Chatha the Demon Lord (11182) | Inferno 13.7 s in, then every 20.5 s; Power Smash 19.8 s in, then every 20.8 s; Savage Toss 35.6 s in, then every 35.8 s |
| Chatha Commander of Demons (8218) | Lasting Burn 10.6 s in, then every 12.7 s |
| Seruah (12023) | Astral Force 25.7 s in, then every 16.6 s |
| Succubus (11188) | Frostwind 4.8 s in, then every 18.4 s; Charmed 10.6 s in, then every 27.9 s |
| Shadow Imp Lord (11194) | Overwhelming Darkness as the fight opens, once; Consume Shadows as the fight opens, once |
| Leviathus (11191) | Punch Drunk 8.8 s in, then every 21.6 s; Ignited 15.3 s in, then every 20.1 s; Shield of the Void 17.0 s in, then every 38.8 s; Demonic Current at every living player, 8.3 s after each Shield of the Void; Drained Soul at 49.6%, 24.7% and 9.5% health; Flame Torrent right after each Drained Soul |
| Athyr-Bast the Shadow Master (8219) | Touch of Fifty Winters 13.2 s in, then every 16.9 s; Frozen at 94.9% health, then every 15.7 s |

**Thoth-Amon's Stronghold (3032, 3042)** (`StrongholdKits`)

| boss | casts kept |
| --- | --- |
| Arbanus (17206) | Blood Draw 16.0 s in, then every 39.5 s; Unholy Word 33.8 s in, then every 56.4 s; Grim Bane 6.9 s after 49.6% health, once |
| Hathor-Ka (8234) | Consume as the fight opens, then every 69.9 s; Pestilent Bolt as the fight opens, then every 2.5 s; Miasma 7.6 s in, 4 at a time 2.0 s apart, every 70.3 s; Virulent Spark 33.5 s in, then every 69.3 s |
| Daimone (10167) | Generic Raid Boss Immunity as the fight opens, once; Fury as the fight opens, once; Stagger 2.9 s in, then every 26.2 s |
| Ixion (10169) | Brilliance as the fight opens, then every 15.5 s; Generic Raid Boss Immunity 3.0 s in, once; Fury 3.0 s in, once |
| Kharon (10168) | Generic Raid Boss Immunity as the fight opens, once; Incinerate 2.6 s in, then every 11.2 s; Living Firestorm 29.2 s in, then every 29.4 s |
| Master Gyas (18114) | Impel 17.9 s in, then every 21.3 s; Generic Raid Boss Immunity as the fight opens, once |
| Master Gyas (10165) | Impel at 48.4% health, then every 21.9 s; Generic Raid Boss Immunity 0.2 s in, once; Snare Protection 0.2 s in, once; Whirlwind 8.5 s in, then every 14.2 s; Heedless 38.2 s in, then every 44.2 s; Execute 40.8 s in, then every 43.6 s |
| The Keeper of Artifacts (8237) | Glacier 1.5 s in, then every 27.9 s; Glacier 1.5 s in, then every 27.9 s; Animate Artifact 40.7 s in, then every 47.1 s |
| Favored of Louhi (8235) | Spiritual Attunement as the fight opens, once; Halo 0.1 s in, then every 27.2 s; Holy Arc 3.1 s in, then every 23.6 s; Smite 5.6 s in, then every 1.8 s |
| Hollow Knight (17784) | Singing Sword as the fight opens, once; Target 3.0 s in, then 1.5 s after each Demolish and 4.0 s after each Shatter; Demolish after each Target, once he is within 5 of his target; Shatter 1.5 s after every fifth Demolish |
| Slave of the Ring (17675) | Demonic Sweep as the fight opens, then every 34.4 s; Rage 28.4 s in, then every 23.6 s |
| Phylactery (10244) | Unholy Retribution as the fight opens, once; Soul Flay as the fight opens, then every 1.5 s |
| Thoth-Amon (8181) | Generic Raid Boss Immunity plus Taunt as the fight opens, once; Set 0.1 s in, then every 47.2 s; Ethereal Lash 5.0 s after each Set, then every 14.1 s; Sacrilege 7.1 s in, then every 2.0 s. From 74.9% health, in place of those: Begone and Aegis, once; Mark of Acheron 0.1 s later, then every 67.7 s. From 61.0% health, in place of those: Precognition of Doom 11.0 s later, then every 49.2 s; Shadow Surge 3.0 s and 8.0 s after each Precognition; Set from 19.1 s and Sacrilege from 26.1 s, as before, and Ethereal Lash after each Set |
| Havoc (18135) | Blast Wave as the fight opens, then every 12.0 s |

**The Jade Citadel courtyard (6420)** (`JadeCitadelKits`)

| boss | casts kept |
| --- | --- |
| General Sheng (18423) | General Sheng Cooldown as the fight opens, once; Command Aura as the fight opens, once; Aflame as the fight opens, once; Generic Raid Boss Immunity as the fight opens, once; Speedup 30 0.1 s in, once; General Sheng Gain Archer 5.0 s in, then every 1.3 s; Cyclone 22.7 s in, then every 39.1 s; Sky Pierce 30.7 s in, then every 60.8 s; Trailing Strikes 45.9 s in, then every 48.6 s |
| Bannerman (18431) | Rally 0.1 s in, then every 31.2 s |
| Yi Qin (18429) | Generic Raid Boss Immunity as the fight opens, once; General Sheng Cooldown Archer as the fight opens, once; Speedup 30 as the fight opens, once; Poison Arrow 13.4 s in, then every 13.4 s; Volley 16.5 s in, then every 21.7 s |
| Zhu Meng (18427) | Crest 3.0 s in, then every 26.7 s |
| Dai Gang (18425) | General Sheng Cooldown Pikeman as the fight opens, once; General Sheng Cooldown Monk as the fight opens, once; General Sheng Cooldown Archer 0.1 s in, once; Generic Raid Boss Immunity 0.1 s in, once; Speedup 30 0.1 s in, once |
| Sergeant (18434) | Generic Raid Boss Immunity as the fight opens, once; Speedup 30 as the fight opens, once |
| Archer (18430) | Generic Raid Boss Immunity as the fight opens, once; General Sheng Cooldown Archer as the fight opens, once; Speedup 30 as the fight opens, once |
| Warfist (18428) | Generic Raid Boss Immunity as the fight opens, once; Speedup 30 as the fight opens, once |
| Pikeman (18426) | Generic Raid Boss Immunity as the fight opens, once; Speedup 30 as the fight opens, once; Dazing Strike 0.1 s in, then every 12.3 s |

**The Palace of Cetriss's stone guardians (3082) and The First Seal (33082)** (`FirstSealKits`)

| boss | casts kept |
| --- | --- |
| Brittle Back (22215) | Sand Storm 18.1 s in, then every 27.4 s |
| Stone Coat (22214) | Stone Spear 30.1 s in, then every 27.2 s |
| Emerald Leviathan (22693) | The Light Fantastic 25.0 s in, then every 44.1 s; The Color of Magic 17.0 s in, then every 43.8 s; Bioengineering 31.6 s in, then every 22.4 s; Alchemy 70.2 s in, then every 44.8 s |
| Acid-Hide Yothian (22687) | XX Yothians as the fight opens, then every 60.8 s; Shed Skin 10.8 s in, then every 21.5 s; Acid Breath 32.3 s in, then every 13.3 s |
| Char-Hide Yothian (22686) | Shed Skin 11.6 s in, then every 22.0 s |
| The Whisperer (22685) | XX Yothians 2.4 s in, then every 63.4 s; Charge Orbs 12.4 s in, then every 59.0 s; Acid Laced Orb 15.5 s in, then every 63.3 s; Veil of Whispers 25.5 s in, then every 62.0 s; Chaos Laced Orb 33.5 s in, then every 7.6 s |
| Serpent Man Mind Flayer (22689) | Serpent's Fury as the fight opens, then every 2.6 s; Mind Flay 6.6 s in, once |

**The Iron Tower (2029), the Blessed Caves (3026) and Khemi (3011)** (`IronTowerAndOutdoorKits`)

| boss | casts kept |
| --- | --- |
| Vulferam (17486) | Anti-static Bubble 7.3 s in, then every 10.5 s |
| Roswalda (15799) | Area Attack 1.4 s in, then every 2.5 s |
| Disciple of Desumo (15791) | Holy Repulse 6.1 s in, once; Holy Vulnerability 3.4 s in, once |
| Blood Defiler Guardian (20439) | Hatred Unleashed 18.1 s in, then every 51.6 s; Myth of the Defiler 23.4 s in, then every 52.3 s |
| Black Ring Arch Mage (20430) | Sting of Set as the fight opens, then every 3.0 s |
| High Priest Thut-Shotan (21902) | Thut-Shotan as the fight opens, once; Aid 3.7 s in, then every 21.0 s; Lightning Storm 13.7 s in, then every 35.3 s |

**A creature's cast hit** carries the caster's level as its magnitude (`StatDamages.CreatureSpell`), and death reason 5
when it leaves the target at 0 health. Retail's killing hits carry 5 on about 77%, 10 on about 22%, and 3 on three.
[V0: death reason 10] Its first word is the target's own protection, which the server does not
model and sends as 0, so that word matches retail only for a target without any. A cast on action 86514 carries flags 8
where the others carry 24.

**Second forms.** Master Gyas (18114) gives way to 10165 at 49.2% health and Chatha (8218) to 11182 at 59.8%, each on the
share of health the first left off at (`BossScript.NextForm`). Chatha's comes from one fight. A wipe on the second form
takes it away and stands the first back on its own spot at full health. That is this server's choice, after what a wipe
does to the other bosses: no capture shows one on a second form. [V0: second form on a wipe]

**Adds.** Sabazios's serpents come at five spots: Blood Vipers every 2.1 s, Constrictors every 7.1 s, Elapids every
12.1 s. The Shadow Imp Lord's Shadow Imps come every 3.1 s at one of six spots, Kyllikki's four Spellguards from 62.2 s.
The Specter of Leviathus appears 4.9 s after Leviathus dies.

**Arrivals at a boss's health** (`BossScript.HealthSpawns`). Each comes once a fight, on the disposition its type states,
and a wipe takes it away; none is loaded as a placement.

| boss | health | who | captured |
| --- | --- | --- | --- |
| Kharon (10168) | 50.1% | Ixion (10169), greeted by Daimone if she is alive in the room | 6 of the 6 fights that got there |
| Thoth-Amon (8181) | 61.0% | King Conan (17679), no enemy of the players; the Slave of the Ring (17675) 7.0 s later | 8 of the 8 fights that got there |

**Thoth-Amon's floor (3042).** He stands at (162.8, 290.4, 413.4), where every capture of the floor has him, facing the
way retail stands him up again after a wipe (12 of 12). The lower floor's way up (3032) leads to this map. His fight and
three others move the floor's doors (`BossScript.Doors`, `WorldObjectService.MoveDoor`). Each move is two records,
`object_opened` or `object_closed` and then that state's collision mesh, and a door stays as the fight leaves it.
[V3: ThothAmonRoomTests.ADoorMoves_WithRetailsRecords]

`faolan.sql` has neither his placement, the floor's doors nor that destination yet; `ThothAmonRoomTests` states what the
rows have to be, and runs once his creature type is in the seed.

| boss | shuts on the pull | opens on a wipe | opens on its death |
| --- | --- | --- | --- |
| Favored of Louhi (8235) | `white_hand_door_1` | `white_hand_door_1` | `white_hand_door_1`, `white_hand_door_2` |
| The Keeper of Artifacts (8237) | `keeper_door_1` | `keeper_door_1` | none |
| Hollow Knight (17784) | none | `keeper_door_1` | `keeper_door_1`, `keeper_door_2` |
| Thoth-Amon (8181) | `thoth_door_1` | `thoth_door_1` | `thoth_door_1` |

Both captured Hollow Knight wipes reset the Keeper with him; no capture has him wipe a raid after the Keeper has died.
`ThothAmonRoomTests` holds his placement, his character record and the doors' records to the captured bytes.

**While he waits** (`CreatureKit.Idle`, `IdleRoutine`), Thoth-Amon casts out of combat. He opens with Generic Raid Boss
Immunity plus Taunt and a turn to 180 degrees as he appears, with the effect
`thoth_thothamon_spellweaving_base_idleversion` on him from then until the pull. From 1.0 s later he repeats one 8.0 s
cycle: Soul Channel (4267507) on himself for 6.0 s, a stop and a turn on the spot 1.0 s after it, and 1.0 s more. The
turns go 90, 270 and 0 degrees, over and over. The captures hold 2,901 whole channels; in one sighting of 27 he turned to
180 every time instead. A pull ends the effect and aborts the channel in flight (16 of 17 pulls; the other fell between
two channels) before his fight begins, and a wipe starts him over from the opener. [V3: ThothAmonIdleTests.ACycle_GoesOutAsRetailSentIt]

The immunity leaves its 4-hour buff on him (`CreatureCastAttack.BuffCentiseconds`, `SelfBuff`), and the pull's ends that
one and starts a fresh one. [V3: ThothAmonIdleTests.ThePullsImmunity_RenewsHisBuff] Someone arriving part way is sent
nothing of a channel in flight, only its complete when that comes: his spawn record states himself as his target, the task
he is on (bound to himself from a begin to the turn after it, then that turn) and the buff with the time it has left.
[V3: ThothAmonIdleTests.ALateArrival_IsSentHimAsHeStands]

As a life of his begins, before the opener, the record states run and an idle animation at its start, on all 12 captured
respawns; the 18 later records of him all state walk, and nothing announces the change.
[V3: ThothAmonRoomTests.HisRespawn_IsRetailsRecord]

Two records follow it: the action he plays (`BccAction` 41413, `CreatureKit.SpawnAction`), the first behaviour of that
life, then his current health, stamina and mana, on all 12 respawns. The second goes out after any creature's respawn,
with the values its spawn record gives. [V3: ThothAmonRoomTests.HisRespawn_IsFollowedByRetailsRecords]

**Lines.** Nine of these bosses speak. Their script record has no `Use3DVoice` parameter, on all 15,499 captured lines of
these raids, where the Chamber's has it (`BossVoice.StockphraseBare`).

| boss | line | when |
| --- | --- | --- |
| Arbanus (17206) | 1, 2 | on the pull; by 49.6% health (41.5 to 49.6 in five fights) |
| Hathor-Ka (8234) | 1, 2 | on the pull; as she dies |
| Kharon (10168) | 3 | 2.5 s in |
| Daimone (10167) | 1 | as Ixion arrives |
| Ixion (10169) | 3 | 4.2 s in |
| The Keeper of Artifacts (8237) | 2 | on the pull |
| Hollow Knight (17784) | 1, 3 | on the pull; at 10.1% health |
| Thoth-Amon (8181) | 15 | on the pull |
| General Sheng (18423) | 9, 11 | on the pull (13 of 14 fights); as Sky Pierce completes (44 of 46) |

Not scripted, because the captures do not settle it:
- **Hits**, where a cast hit fewer players than its radius holds. The cast goes out and does no damage: Gyas's Impel and
  Execute, the Favored of Louhi's Holy Arc, the Hollow Knight's Shatter and Demolish (86 hits for 201 casts), the Phylactery's Soul Flay, Havoc's Blast Wave,
  General Sheng's Sky Pierce, Zhu Meng's Crest, Roswalda's area attack, the Disciple's Holy Repulse, and Thoth-Amon's
  Shadow Surge 4285905.
- **Casts** that neither a clock, the boss's health nor another of its casts places, among them Final Blow, Soul Collect,
  Bore, Tempest, Frozen Spike, Targetted Strikes, Unnatural Atrophy, and Leviathus's Flame Wave and Test of Faith;
  Arbanus's later Grim Banes; Thoth-Amon's Raise Corpse (13 to 31 s after Begone) and his second Generic Raid Boss
  Immunity (191 to 227 s after it); and the Hollow Knight's Human Prey, which comes 1.0 s after Shatter as one of two
  spells.
- **Unleash the Ring** (4256386), 2.0 s after King Conan arrives: its record names no target, and no complete was captured.
- **Uneven rounds.** Six of the Hollow Knight's 42 Shatters came after fewer than five Demolishes, and 44 of his 205
  Targets switched player; ours shatters after every fifth and keeps its target.
- **Lines** whose moment varies: Hathor-Ka's 3 (on 8 of 16 Virulent Sparks), Thoth-Amon's 14 and
  17, General Sheng's 2, 3, 4, 5 and 8, the Whisperer's (22685) 1 and 2, and the Favored of Louhi's, who opens on 2 in
  four fights and on 1 in the fifth.
- **Adds** with no fixed spot or start: Kyllikki's Minions, Yakhmar's Wyrmlings, the Living Firestorms, the Singing Swords,
  the Cambions, the Harbingers, Excorant's Gargoyles, General Sheng's Pikemen and Warfists, and Thoth-Amon's Obliterator,
  Overlord, Havoc and Acheronian Souls.
- **King Conan's door** (`thoth_conan_door`), which opens about 1 s after he arrives and shuts 5.8 s later, stays shut.
- **Aborts** that carry a reason code. [V0: cast abort reasons] The Incinerate, Mark of Acheron and Holy
  Vulnerability aborts were captured in that form only, so theirs are not held to a record.
- **Whole bosses** with no complete fight captured from the pull: Nadjen (22368) and Kothar-Wa (9672).

Nothing spawns Havoc (18135), the Mind Flayer (22689), Excorant's Gargoyle (11181) or General Sheng's Pikeman, Warfist
and Archer (18426, 18428, 18430) yet: they have a kit but no placement in the game data. 41 of the 51 types
above have no row in `faolan.sql`, and a kit does nothing until its creature stands somewhere; `RaidSeed` skips the checks
that need such a row until it is there.

## Kun Whu and the houses of Khopshef

`KunWhuKits` scripts Kun Whu (16305, the Abyss of Kun Whu, map 6312) from the six captured pulls, and `KhopshefKits` the
bosses of the Pyramid of the Ancients (3024), the Treasury of the Ancients (3022) and Bubshur House (3025) with the
champions of Khopshef Province (3020). Each cast's begin and complete, and each measured hit, is held to retail's bytes.
[V3: KhopshefAndKunWhuTests.EveryCast_GoesOutAsRetailSentIt]

| boss | casts kept |
| --- | --- |
| Kun Whu | Unholy Empowerment (five stages of Underworld Ruin), Enslaving Torment, Pit of the Underworld, Death of Qian; at 70, 50 and 25% a Shield, behind it Call Forth The Underworld |
| his Tortured Souls (16306, 16417), from 53.5% | Commune Life; Commune with Kun Whu gives him 5% of his health; Spirit Shield |
| his fiends (16302, 16405 to 16407) and Guard (16303) | the aura each appears with and its one attack; Banish, Flame Jet |
| Lord Atum-Keket (12512) | Frost, Fire, Piety and Corruption back to back; two Regurgitated Souls every 48.6 s |
| the Oracle of Derketo (14680) and her Manifestations (14676 to 14679) | Flamestrike, Flameburst; Damage Spike, a burst, a curse and one Essence back to back |
| the Archaic Queen Statue (14704) and Statues (14703, 14698) | Vital Shock, Lightning Strike, Continous Life Force, Ghostly Rain, two Splinters of Hatred; the Statues' own two bolts |

**The Shield.** One of four colours each time, none twice in a fight. Behind it he neither swings nor casts but to
call, and no hit costs him health: the captures hold no damage record on him while one is up. A player ends it by the
Sacrificial Dagger (`KunWhuSacrifice`): 3.5 s after the use a blade takes half their health and sends them under the room
with an aura that kills after 120 s; one of three portals there is open; back above, their aura breaks the Shield within
2 s of reaching him.

**What these needed of the engine.** A cast can leave an effect on its target that ticks and stacks (`CastDebuff`), pick
a random player (`AtRandomPlayer`), aim at the boss its caster came in for (`AtBoss`), draw its spell (`Variants`) or its
creature (`CastSummon.OneOf`), and be kept for behind a shield (`WhileShielded`).

**The Manifestations** (`OracleManifestations`) stand nowhere: each comes half a second after a player nears its spot, once
the one before is dead. [V0: what holds the third Manifestation back] keeps the capture's third from coming sooner.

Not scripted, because the captures do not settle it:

- **Enslaving Torment's charm**: the debuff lands, but the player keeps control;
- **the reach of the returned player's aura** [V0: the reach of the returned player's aura]: 10 here;
- **a trip when the fight ends** [V0: a trip when the fight ends]: the player is brought back up, and the fight waits for
  its last living player while they are below;
- **the green Shield's own aura**, whose id was not captured, and the room's announcements;
- **casts only seen broken off**: the Mantis Champion's Life Force, the Desert Bandit Chief's Repenting, a priest's 209418;
- **damage** in Bubshur House and of the province's champions, which the captured player far outlevelled: their hits deal
  what their level gives, and their Knockbacks, Roots and Snares move or hold nobody.

## The Obsidian Basilisk and the inner Jade Citadel

`JadeCitadelInnerKits` scripts the Obsidian Basilisk (18641, map 6420) and the bosses of The Jade Citadel (map 6421) from
one captured kill of each, so every clock is that kill's. Each cast's begin and complete, and each measured hit, is held to
retail's bytes. [V3: JadeCitadelInnerTests.EveryCast_GoesOutAsRetailSentIt]

| boss | casts kept |
| --- | --- |
| Obsidian Basilisk (18641) | Final Blow, Petrifying Gaze, Tail Swipe on whoever is behind it; at 74, 50 and 24% Shimmering Armor Shield, with Stomp behind it; from 8% Acid Spit and Acid Bite; a pool of Tainted Blood every 25 s |
| Imp (19565) | Seeding every 48.9 s, Botanic Growth after the third, fifth and seventh, Final Blow after each growth |
| Harvest, Swelter, Arctic, Thaw (19638, 19635, 19637, 19636) | a meteor channel and a storm each; Yah Chieng (19633) channels twice a season from the dais |
| Yah Chieng (19682) | a Hex back to back, and five auras in turn: Metal, Bone (with Blade Dance), Jade (Mortal Affliction), Blood (Devouring Pact), Fire; Vanish at 79, 64, 48 and 34%; two Bone Golems every 80 s |
| Yah Chieng's Personal Guard (21028) | Darkened Soul, Rupture Armor, Glory of the God-Emperor |

**The ballistas** (`BasiliskBallistas`). A used ballista strikes one spot 1.8 s later, and the Basilisk's shield ends 1.5 s
after that if it stands there. The boss follows its target while shielded, so the raid leads it.

**The garden** (`ImpGarden`). Nothing hurts the Imp while it seeds. It takes two Seedings in each half; three Flesheaters
grow in the half it seeds and twenty Lotuses in the other. A dead Lotus leaves a White Lotus across. A pod carries a player
to the other half during a Seeding.

**The seasons** (`ZodiacSeasons`). Each boss's storm breaks off when it stands by the opposite season's Symbol. A season's
death cuts the watcher's channel 1.5 s later; the fourth leaves the Cache of the Astrologer and opens the exit. The
watcher's channels name a spot on the floor, not a target (`BehaviorAnimations.NpcGroundCast`).

**The mirages** (`YahChiengMirages`). After each Vanish the raid breaks a round of mirages, then one fewer, down to a pair,
and the last pair brings him back. The first Vanish has one round of two, the fourth four rounds from five. A round ends when
one mirage's shield is used up. Each hit on a mirage is stated with what the shield took of it,
a swing's in its result. [V3: JadeCitadelInnerTests.ASwingAMirageAbsorbs_StatesWhatItsShieldTook]

What one kill does not settle:

- **the exact size of a mirage's shield** [V0: the size of a mirage's shield]: 183,000 here, the average of ten rounds;
- **the ballistas** [V0: which ballista strikes where]: each strikes the spot on its own side;
- **a storm that runs its course** [V0: a Zodiac storm that is not broken]: it does nothing here;
- **the reach** of the pools, blades and pact circles, of a Symbol, and of the Zodiac's pull [V0: the reaches in the Jade Citadel];
- **the Zodiac's enrage** after 720 s, and the drain of mana and stamina, which are shown and take nothing.

## The Black Castle

`BlackCastleKits` scripts five bosses of the Black Castle (map 3001) from two captures of a level 41 group. Each cast's begin
and complete, and each measured hit, is held to retail's bytes. [V3: BlackCastleTests.EveryCast_GoesOutAsRetailSentIt]

| boss | casts kept |
| --- | --- |
| Ravenous Defiler (14674) | Cursed, Ghostly Rain |
| Malefic Mutation (14673) | Malefic Leech, which takes a tenth of the mana and stamina of everyone round it each second; an aura that stuns |
| Creature of Havoc (14746) | Blasphemous Ruin and Pestilential Blast in turn, Unimaginable Terror, Flesh to Worms, waves of five |
| Grimask (14668) | Shockblast and Shockstrike in turn, Shock, Knockback, then a Lightning Strike 3.4 s behind it |
| Remuses (9967) | Flamestrike, Inferno |

**The mantises** (`RemusesMantises`). Eight Enthralled Mantises stand caged round Remuses' room. He fights for 33 s (12.2 s on
the pull), then nothing hurts him for 34.3 s while two of them come for the group. A cage is filled again 10 s after it opens,
and a wipe fills all eight.

**The Eyes of Set** (`EyesOfSet`). Two Eyes hang 21.5 units over the floor and throw beams down on it. Whoever walks into a
beam while its Eye stands calls the Protector of the Eye (14757), who comes after them. Under a broken Eye nothing comes.
[V3: EyesOfSetTests.ABeam_CallsHim_AndBreakingTheEyeKillsHim]

- He is not fought down: a hit takes 1 of his 15,982 health. Breaking his Eye kills him in the same instant, with no
  experience and no loot.
- He swings for about 356, whoever he hits. The first swing on a player leaves Snared for 18 s and Snare Immunity for 40 s.
- Whoever strikes him loses a tenth of their stamina and mana, then a twentieth every 2 s for 8 s; each strike starts it
  again. [V3: EyesOfSetTests.HisRecords_GoOutAsRetailSentThem]
- An Eye is out of reach of a swing. One shot or one spell breaks it, and it stands again 15 minutes later.

**The fire traps** (`FireTraps`). Six jets burn across a hall with a pair of pressure plates at each end. Both plates of one end
held down put the fire out; one alone does nothing. It lights again as someone steps off and leaves neither end held, though not
during a fight in the hall. A group crosses in halves. [V3: FireTrapsTests.OnePlate_LeavesTheFire_AndBothOfAnEndPutItOut]

What the captures do not settle:

- **the beams' edges** [V0: the edges of the Eyes of Set's beams], and when the Protector leaves once no one is left to fight:
  here after 30 s;

- **Remuses' death** [V0: what follows Remuses' death]: he was never killed; the caged mantises stay caged here;
- **what the fire takes** [V0: what the Black Castle's fire traps do]: 5% of the maximum health a second here;
- **the reach** of the areas [V0: the reaches in the Black Castle];
- **the damage** is what players seven to nine levels above the creatures took.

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
`RaidEncounterCaptureTests` holds the remaining raids, the epic dungeons and the named bosses to their captured records,
and `EpicDungeonTests` what their channels, summons and changes of form do.
`RaidCodecTests` pins each raid body against the captured team bytes it is made of, plus round-trips for `cMatch`
and the three c2s shapes with no team twin. `RaidServiceTests` pins the state machine — including that a real
raid's `cMatch` round-trips through its own codec, which is what would catch a list frame or a field width going
wrong.
