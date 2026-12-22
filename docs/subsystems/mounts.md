# Mounts

Riding is two halves that come from two different sources, and keeping them apart is the whole design:

- **Which mounts exist** is the client's own data. RDB type 1040005 (the spell catalog) field **186** is
  `Mount` — the client's name for stat `0x0BA`, the same id the ride buff pushes as the mounted-state stat.
  It occurs on **155** spell records, and every one of them is a mount summon. Those 155 rows are the
  `Mounts` table. [V1: Faolan.Core.Database/Tables/Mount.cs]
- **What riding looks like on the wire** is capture-only. Nothing in the RDB states the summon channel, the
  ride buff, its payload or the dismount; those come from the NecroL80 mount captures and live in
  `MountCatalog`. [V2: NecroL80_mage-necromancer_login_mount_move_dismount.tshark.json]

## The catalog

A mount's identity is its **summon spell**: the `from` word of the client's `SummonMount` behavior action IS
the spell record's id. `0x3E34F1` is spell **4076785**, which the RDB independently names *Fading Black Horse*
and whose field 186 is **3226779** — exactly the `0x00313C9B` retail put in the mounted-state `StatUpd`. The
capture and the client's data arrive at the same number from two directions, which is what makes the import a
mirror of retail rather than a guess. [V3: MountCatalogTests.FadingBlackHorse_IsInTheShippedCatalog_WithItsCapturedCreatureId]

So `Mount.Id` is an FK to `Spells` (the name comes from the spell row) and `Mount.CreatureId` is field 186.

### The creature comes from the ride buff

What goes in the `Mount` stat is not field 186 but the `SummonMount` element (GameAction 53244, key 76) of the
mount's own ride buff: a `monsterdata` record (RDB 1010201), every time. The two agree on 127 of the 155 mounts;
on the other 28 field 186 names a sibling creature or not a creature at all. The eight Zath mounts' field 186 is
`5063383`, the spider's mesh file (`spider_mount_rigged.max`): seated on that, the client never finishes
"Mounting". Their buffs name spider creatures instead (Shadow of Zath: `Spider_Mount`, 5063455). Many of these
`monsterdata` records are not in the client's local RDB; it fetches them from the content server the first time a
mount is summoned, so a client with no reachable content server also sticks. These rows are `MountCreatures`,
imported by `RdbSpellImporter` beside `Mounts`.
[V3: MountCatalogTests.EveryMount_SeatsTheCreatureItsRideBuffNames]

Five mounts pick their creature by riding rank: the buff carries four `SummonMount` elements gated on the Basic
Riding feats with `HasFeat` (93) and `HasNotFeat` (103), and the first whose condition holds is the creature:

| rider holds | Blood of Zath seats |
|---|---|
| no Basic Riding (299900) | 5069280 |
| 299900, not 299901 | 5069281 |
| 299901, not 299902 | 5069282 |
| 299902 | 5069221 (`Spider_Mount_Red_exoticspeed`) |

The other four are Golden Lion of Aquilonia, Dark-barded Fading Black Horse and the Savage and Fierce Keshian
Panthers. `CharacterFeats` keeps only the top rank per base, so the rider's lower ranks are found by walking the
feat prerequisite chain down from it (`MountService`). [V3: MountCatalogTests.PickCreature_FollowsTheRidingTiers]

The element's third slot (key 201, `GameAction_SizeScale`) is the creature's size in percent: 100 on horses, 160
on bears, 170 on wolves and 200 on spiders and scorpions. It is `MountCreature.Scale`, sent as the
`MountMonsterScale` stat (`0x0BB`, the client's own name) beside `Mount`; seated at 100, a bear renders the size
of a pony. [V3: MountCatalogTests.EveryMount_SeatsTheCreatureItsRideBuffNames]
The creature id is **not** unique and must never be the key: two *Killer Rhino* summons name one creature, and
three *Ridden Death* summons name three different ones.
[V3: MountCatalogTests.TheCatalog_IsTheWholeClientList_KeyedByTheSummonSpell]

Four rows are the game's own dev markers (`XX Test Bear Mount 3`, `XX Putharjath Red`, …). They are kept
rather than filtered: their records are named and well-formed, so dropping them would be our rule, not the
client's, and no client ever sends their id.

## Variants differ in rarity, not speed

Stat `0x0BB` is the creature's size (above), and the client's mount record has no speed field at all. Comparing
the three variants of one horse shows it — every field of *Fading Black Horse*, *Swift Fading Black Horse* and
*Azure-barded Fading Black Horse* is identical bar the icon, the creature id and one field:

| field | Fading Black | Swift Fading Black | Azure-barded Fading Black |
|---|---|---|---|
| 54 `Level` | 1 | 1 | 1 |
| 79 `Icon` | 1136630 | 4062994 | 4062993 |
| 128 (line) | 44224 | 44224 | 44224 |
| **186 `Mount`** | **3226779** | **3226783** | **1313207** |
| 188 | 4 | 4 | 4 |
| 203 / 204 | 1 / 1 | 1 / 1 | 1 / 1 |
| 294 `CastingTimeSeconds` | 700 | 700 | 700 |
| **499** | — | **2** | — |

Field 499 is the **quality/rarity tier** — the same field, on the same 0-indexed `ItemQuality` ladder, that
an item template carries and `RdbItemImporter` already reads. Across the whole set it reads as rarity and not
as speed: nothing at all for the level-40 starter horses, `2 Enchanted` for the Swift horses / Killer Rhino /
War Mammoth / Ice Bear, `3 Rare` for the war wolves and Hyrkanian mounts, `4 Epic` for the Yothian War-Mares
and Vaaghasan Slaughter Steeds, `5 Legendary` for Blood of Zath and Abomination of Selkhet. `1 Superior`
never occurs — the same sparse use of the ladder gear shows.
[V3: MountCatalogTests.Quality_IsTheOnlyVariantDiscriminator_AndIsARarityLadder]

Deriving a speed from a rarity tier would be an invention.

Reproduce the comparison with:

```zsh
dotnet run --project Faolan.Importer -- --report spell-fields --report-arg 4076785 --Content:RdbDir <rdb-dir>
dotnet run --project Faolan.Importer -- --report rdb-field-coverage --report-arg 1040005:186x499 --Content:RdbDir <rdb-dir>
```

## The wire sequence

Both directions are server-timed channels and both start with the same `SummonMount` press — it toggles. Each
press gets exactly **one** reply: the behavior echo-ack (seq `0x0004`, the server's next command number in field
3). A second reply leaves the command open in the client, which then reports on it (seq `0x0002`, field 3 = the
server's number); such a report is not a press and is ignored.
[V3: BehaviorAcksTests.MountToggleReply_MatchesCapture]

| | mount | dismount |
|---|---|---|
| reply | after **545 ms**, between the buff and the stats (frame 520) | at once (frame 1253) |
| buff | the mount's own ride buff, 24 h | its end twin (`…01`), empty payload, **4,791 ms** after the reply |
| recast | one `DispatchLockTemplate` {spell, 5.0} per mount spell the rider knows, between the buff and the reply | — |
| stats | `Mount` = the creature id, `MountMonsterScale` = its size | `Mount` = 0 |

The ride buff is per mount: every summon spell states two `CastNano` links, the 1-second *Dismount* all mounts
share and its own 24-hour *Mounted* buff (`0x31EB15` = 3271445 *Mounted on fading black horse* is the one frame
520 carries; *Dapple Gray Horse* has 3272182). A mount seated with another mount's buff sticks at "Mounting".
[V3: MountCatalogTests.EveryMount_ResolvesItsOwnRideBuff]

The frame-520 recast is two locks, `0x3E3590` and `0x3E34F1`: the two mount spells that character knows, not
every spell on the mount line (GuiStackingLine 44224). [V2: NecroL80_mage-necromancer_login_mount_move_dismount.tshark.json]

The dismount duration is measured from the server's own ack, not from the press, so it carries no client RTT:
press frame 1231 (t+19.609) → ack frame 1253 (t+19.968) → end twin frame 1449 (t+24.759). Every
player-initiated dismount in the corpus lands 5.0–5.7 s after the press, so it is one duration and not
per-mount. Frame 1449 is the response to frame 1231, 5.15 s earlier; clearing `Mount` at once instead drops the
rider to run speed for the whole animation.

Retail sends no summon `ApplySpell` and spawns no horse entity — the client animates the whole run-up and
mount from the ride buff plus the `Mount` stat. So the server needs no mount creature data: a summon is served
for any of the 155 catalog rows from the RDB alone, and nothing about a mount is imported from captures. The
545 ms is measured (summon frame 498 → ride buff frame 520); applying the buff instantly mounts with no visible
run-up.
[V2: NecroL80_mage-necromancer_login_mount_move_dismount.tshark.json]

The ride buff's payload is the 54-byte `MagicBuffIIR` apply form, constructed rather than replayed; its `@46`
expiry stamp is session state (server uptime ms), not a catalog constant.
[V3: MountCatalogTests.RideBuffPayload_ReproducesTheCapturedFrame520Blob]

The mount is persisted on the character and re-seated on world entry into a mount-allowed playfield, as a
fresh buff apply — retail's entry-restore record is byte-identical to a player-initiated one bar the effect
id and nonce, so there is no "silent" variant to reconstruct inside the snapshot.
[V2: NecroL80_mage-necromancer_login_leave_king_conan_castle-Dismount.tshark.json]

## What takes a mount off

`SummonMount` is not the only way a mount ends. Sweeping every capture carrying the ride buff — **27 mounted
windows, ~55 minutes mounted** — and classifying each dismount by whether a c2s `SummonMount` precedes it
separates the player's toggle from the three the server owns:
[V2: NecroL80_mage-necromancer_login_gameplay_chat-annotated.tshark.json]

| cause | count | what retail sends |
|---|---|---|
| the player's press | 23 | end twin + `StatUpd(Mount=0)`, `DismountChannelMs` after the ack |
| death | 2 | the same two records, within two frames of the player's own `RespawnMe` |
| thrown off by damage | 1 | the same two records, in the same frame as a hit, with no press |
| a playfield the map does not allow mounts in | 1 | the same two records (frame 10036; no damage near it) |

So a dismount is always those same two records and the only question is what triggered them — which is why
`MountService.Dismount` is one method every path reaches.

Death unseats you on the respawn, not at the moment of death: in both captured cases the end twin follows
the player's own `RespawnMe` (frames 9103→9108, and 15045→15047 after a lava death).

The damage throw-off is real but unmeasured. The rider takes 58 hits across those 27 windows and is
thrown exactly once, and that single sample defeats every threshold: the throwing hit is 10,944 while hits of
24,744 and 200,496 elsewhere leave the rider seated, and the throw lands at 157,669 accumulated damage while
742,185 accumulates in a window with no throw at all. Neither the client's tweak table (RDB 1000516) nor the
`Mounted` spell record (3271445) carries a mount entry, and the throw-off is server-side, so there is nothing to
reverse out of the client. It ships as a damage meter with a placeholder ceiling
(`MountCatalog.ThrowOffDamage`).

## Mounted combat

The client's data says a surprising amount about this: the saddle gate is a lance charge and nothing else, and
the charge magnitudes are ordinary spell-stat effects.

**The gate.** Exactly two of the client's 260 GameAction types ask whether they may be used from the saddle —
`Charge` (type 53009) and `ChargeSpecialAbility` (53253), both carrying key index 245 →
`0x4FD GameAction_CanUseIfMounted`. There is no general "usable while mounted" property on any other action, so
the client never asks the question of an ordinary cast. [V1: docs/re/gameaction-keylists.tsv]

**What carries it.** `ChargeSpecialAbility` occurs **zero** times in the shipped catalog. `Charge` occurs on
**16** of the 21,502 spell records — and exactly **one** of them sets the flag:

```
4707261 Tiger Charge   187=0        248=0 245=1 243=1802 254=1801
4267183 Charge         187=4267326  248=0 245=0 243=1725 254=1726
5035719 Charge         187=5035720  248=0 245=0 243=203  254=119
… 13 more, all 245=0
```

`Tiger Charge` is also the only one whose `GameAction_TemplateID` is 0. Its ability twin is
`Mount Ability: Tiger Charge` (4707293), an adjacent id.

**The abilities exist and are granted.** The catalog holds 14 `Mount Ability: …` rows, and ten of them
carry real captured grant keys and bar slots — so retail's own `AddSpecialAbility` grant for them was observed.
Each comes with a riding feat, by the feat's own `SpecialAbility` elements ([feats.md](feats.md)):

| slot | ability | feat (wire) |
|---|---|---|
| 249 | Mount Ability: Quick Dismount (3499211) | Basic Riding 299900+, rogues |
| 284 | Mount Ability: Quick Dismount (3907149) | Basic Riding 299900+, everyone else |
| 273 | Mount Ability: Cavalry Charge | Basic Riding 299901+ |
| 274 | Mount Ability: Trample | Basic Riding 299901+ |
| 275 | Mount Ability: Hind Leg Kick | Basic Riding 299901+ |
| 269 | Mount Ability: Mammoth Charge | Mammoth Abilities 330500 |
| 270 | Mount Ability: Mammoth Sweep | Mammoth Abilities 330500 |
| 271 | Mount Ability: Rhino Charge | Rhino Abilities 330600 |
| 272 | Mount Ability: Rhino Sweep | Rhino Abilities 330600 |
| 1257 | Mount Ability: Venomous Spit | Spider Mount Training 331500 |

The other four (Tiger Charge, Equestrian Bow/Dance, Maul) are LDB-identity only — no capture ever granted them,
and a grant needs the per-ability TEA key, which is random. Their feats are imported all the same (Equestrian
Bow 330900, Equestrian Dance 330800, Tiger Charge 331100), so a capture of one fills the gap.

Retail grants the mount abilities like every other ability, at world entry, and the client itself decides
whether the button is usable — which is what `GameAction_CanUseIfMounted` is for. Our server sends
them on the same path as every other ability; nothing mounted-specific is needed to put them on the bar.

They are not in `ClassAbilities`: they come with the riding feats, which a skill book trains — `Basic Riding
Training` carries `FeatID=299900`, `Mammoth Riding Training` `FeatID=330500` (`Item.TrainsFeatId`). Using the book
trains the feat (`FeatService.TrainFromBook`), and `CharacterLoadout` grants the feat's abilities at every login
([player-actions.md](player-actions.md)). Owning a mount grants none of them.

### Charge magnitudes are in the client

Six of the `Mount Ability: …` spell rows carry a full level-interpolated damage curve on stat **27 (Health)**,
`EffectKind` **53219**, which is `InterpolatedHit`, the kind `SpellPoolEffects` applies for every other damaging
ability:

| ability | @L40 | @L100 | max @L40 | max @L100 |
|---|---:|---:|---:|---:|
| Mammoth Sweep | −291.75 | −713.42 | −486.25 | −1189.04 |
| Rhino Sweep | −230.25 | −563.25 | −383.75 | −938.75 |
| Rhino Charge | −194.38 | −475.37 | −323.96 | −792.28 |
| Cavalry Charge | −186.00 | −456.00 | −310.00 | −760.00 |
| Trample | −144.18 | −352.70 | −240.30 | −587.83 |
| Hind Leg Kick | −144.18 | −352.70 | −240.30 | −587.83 |

(`LowLevel` 40 → `HighLevel` 100; the stored numbers are ×100, the ordinary wire scale.) Each charge has two spell
rows — an "ability twin" pair — and only one of the two carries the effect, so a lookup on the wrong id of the pair
finds nothing. The `Charge` GameAction element itself carries only `TemplateID`, `TemplateID2`, `CanUseIfMounted`,
`BccEvent` and `PoseEvent` — a presentation action with no damage, knockback or radius — so the magnitude is found
only through the spell-stat-effect import. A negative measured against a partial import is not a fact about the
client.

What is missing is the packets, not the numbers: the corpus has zero records of a mounted player as an attacker.
A charge's damage needs no invention (same numbers, same effect kind, same wire records as any other damaging
ability), while its knockback and its mounted BCC/animation sequence do.

**The rider never attacks.** The corpus is not silent about mounted characters in combat — those 27 mounted
windows carry 168 `DamageResultIIR` and 147 `StatDamageIIR` records, and the mounted player is the target of
58 of them. They are the attacker in zero. That is the client's `GameAction_CanUseIfMounted` gate doing its
job: the only action it ever asks the question of is `Charge`, and the captured character (a necromancer) has
none. So there is no "attack from the saddle" packet the server is failing to answer — attacking while mounted
is refused before anything reaches the wire.

## Where the pieces live

| | |
|---|---|
| the catalog rows | `Mount` (`Mounts`), imported by `RdbSpellImporter` in the `rdb-spells` module |
| the seated creature | `MountCreature` (`MountCreatures`), off the ride buff; `IDatabaseRepository.GetMountCreatures` |
| lookups | `IDatabaseRepository.GetMount` / `GetMounts` |
| the protocol constants | `MountCatalog` — channel, the captured ride buff, the buff payload |
| a mount's ride buff | `IDatabaseRepository.GetMountRideBuff` (the summon's longer `CastNano` link) |
| the summon/dismount handler | `BehaviorService`, `BehaviorId.Mount`, into `MountService` |
| the one unseat path | `MountService.Dismount` (press, throw-off, death and no-mount volumes all reach it) |
| the throw-off meter | `NpcCombatService.ThrowFromMountIfBattered` / `WorldEntity.MountDamageTaken` |
| the entry re-seat | `WorldEntryService.cs`, `RestoreMount` |

A known cosmetic during dismount: the character briefly dips into the floor and re-grounds at animation
end. Confirmed not server-side — retail sends nothing during the dismount window beyond the end twin and the
`StatUpd`, and both immediate and timer-deferred dismount show it.
