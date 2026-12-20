# Feats subsystem

Feats are **a live subsystem**: the catalog, the wire↔template id map, the prerequisite graph and the
per-level point budget all come off the client's own RDB, a character's trained set round-trips through the
player spawn, train/untrain runs on the wire, and a feat's effects are applied to the live character. This
documents what a feat is (vs. what the code calls a "skill"), the wire protocol, and where each piece of the
data comes from.

## TL;DR

- **`FeatIIR` (`0x28DA68A0`) is the feat train/unlock record** — a handshake carrying a `0x3F1`-framed list
  of feat ids. Decoded; in `Opcodes.cs`.
- **The full unlocked-feat set is in the captures — it rides the player spawn (`FA015807`), not the FullChar
  snapshot.** It lives in the spawn's **pre-IIR** region (the block `parse_spawn_scaffold.py` keeps raw), as a
  `0x3F1`-framed `u32` feat-id list, decoded by `tools/capture/decode_unlocked_feats.py`. Every high-level captured
  char yields a stable set (NecroL80 necro 25, DemoL80
  demo 25, Hakotep hox 6); every fresh/create char yields the empty `0x3F1` marker.
  Read in C# by `PlayerSpawnScaffoldRows.ExtractPreFrameFeats` (at a fixed offset in the parsed frame) and written
  back from `CharacterFeat` rows by `FreshPreFrame`. `SpawnFeatListTests` gates that over the whole corpus: **109 of
  the 259 captured player-scaffold spawns carry feats, 150 frame an empty list, 204 distinct feat ids**, with the
  frame length (a fixed basis + 4 bytes per feat) corroborating every count independently.
- **The spawn scaffold is not feats.** `CharacterSkill` / `PlayerSpawnScaffoldRows` / `decode_skill_scaffold.py` read the
  character's **ability/skill** presence list — the spawn's **post-IIR** id-list, a different region *and* a
  different id-space. It gates spell *usability* but is unrelated to the feat tree.
- **A feat's point cost is one per rank, and an auto-trained feat is never on the wire.** The client's
  own featclass table (RDB 1000043, imported as `FeatClassEntry`) marks 3,839 of its 9,916 rows auto-trained and
  hands them over itself at the level it names; all 56 captured feat ids are on the other side of that flag, and
  summing `rank + 1` over each captured feat list reproduces its level's point budget exactly (79/79/16). See the
  last section of this page.
- **The feat catalog**: `Feat` (**19,777** rows from the RDB 1000020 plaintext templates - id, name,
  description, tree, group, rank) + `FeatEffect` (**23,033** stat modifiers, 161 distinct stats). Built by
  `RdbFeatImporter` (the `rdb-feats` module), no TEA key and no capture needed.
- **Feats, spells and items are the same RDB record layout** - `[u32 type][u32 id][u32 1000000][...]` - so they
  share the stat-modifier region and its parser, `ItemTemplateStatModifiers.Parse(body[12..])`. (The "TB magic" that
  identifies a plaintext feat record is simply the type word 1000020: `0x000F4254` renders as `TB\x0f\x00`.)
  That parser anchors on the constant prefix `4,0,1,0,2,9` rather than on a stride (a fixed stride reads 3.1% bad,
  a kind-range delimiter 24.2%, a measured per-kind width table 7.2%), and it carries the effect kind - 53045 flat
  vs 53067 percent-stored-x100.
- **Why items score 0.00% and feats 0.35%**: `RdbItemImporter` whitelists (`ApplicableStatIds.Contains`), accepting
  only the 17 stats it can name; feats touch 173, so that curated list does not transfer.
  **Kind 53182 is excluded** - decoded, and it is not a stat modifier: its element is `(index, FOURCC)`, the "amount"
  being four ASCII characters identical across a feat family (`0x4450434E` "DPCN" on every Perception feat,
  `0x5633534D` "V3SM" on Hide In Shadows, `0x454F4854` "EOHT" on the crafting ranks). It accounts for 480 of 561
  bad rows; dropping the whole kind rather than the rows that fail a stat lookup leaves a residue of **81 rows**.
  The 1,145 of its rows that land on named stats are just as bogus - a small index is often a valid stat id.
  The FOURCC is the granted ability's tag, `Ability.Data0` on the 0x2052 side; the kind is imported as
  `FeatAbilityGrant` (see *The ability is granted with the trained feat* below).
  17 stat ids remain unnamed by LDB 615, including the `1084..1094` family (values 100..900) which looks
  deliberate - identify those before anyone adds a whitelist, which would silence exactly them.
- **Two record shapes carry the name**, and every feat the captured characters hold uses the second:
  `[u32 len][name]` and `[u16 nameLen][u16 descLen][name][description]`. The u16 shape also yields the tooltip.
- **The feat/item discriminator is the client's own feat table, not the Flags word.** A template that RDB 1000042
  points at is a feat by definition; Hellfire (3187268) carries Flags `0x5` rather than `0x10000005`, so a Flags
  heuristic silently excludes it.
- **The prerequisite graph is in the RDB** - in the 1000042 feat table, not the 1000020 template. Columns 2/3/4 of
  each entry are up to three prerequisite wire feat ids: `FeatPrereq`, **5,501 edges over 5,489 feats**, and the
  chains resolve end to end (`Equip: One Handed Edged Weapons 2` requires `... 1`). Together with `FeatIdMap` this is
  the tree's shape.
- **One row per feat base.** A feat id is composite (`base*100 + rank`) and retail stores only the current rank -
  no captured character carries two ranks of one base. So `AddCharacterFeats` replaces on rank-up (keeping the
  feat's original `Sequence`, since the wire order is train order) and ignores a request at or below the rank held.
- **Feats grant their stats.** `MaxStatAggregator.AggregateFeatBonuses` sums `FeatEffect` into the same additive
  bonus table gear feeds, applied at world entry (`WorldEntryService`) and re-read on every feat train or reset
  (`BuffService.RefreshStatBonuses`, the same refresh an equip runs).
  It **divides by `GetScale()`, exactly like the gear path** — `FeatEffect.Value` is the raw wire value, the same
  as `ItemStatModifier.Amount`. Undivided, a HealthMax feat grants a hundred times what it should and an attribute
  feat ten; a subset ("Strength carries 1..9, HealthMax 100..700") hides that, while over the whole table HealthMax
  runs to 99,000 and Strength to 2,300. See the section below for the three things that settle it.
  **2,720 of the 6,593 mapped feats have readable effects.** All 56 of the captured characters' feats name a real
  feat, but only 6 of those 56 carry stat effects.
- **The other 50 are not feats "whose record has no modifier region".** Their records carry a modifier record in
  the ordinary place, with the ordinary `4,0,1,0,2,9` prefix; `ItemTemplateStatModifiers.Parse` bounds the
  payload's first word to `< 0x1000` on the reasoning that it is a stat id, and drops these. For them it is not a
  stat id — it is a reference to whatever the feat modifies, and the second word is the magnitude:

  | | |
  |---|---|
  | feat | `Decomposition`, the Necromancer's "+35% damage or healing on Flesh to Worms" |
  | ranks (wire 80000–80004) | templates 1173623 / 24 / 26 / 27 / 28 |
  | kind | 53075 |
  | payload across the five ranks | `(41000, 1000)` `(41000, 1500)` `(41000, 2000)` `(41000, 2500)` `(41000, 3500)` |

  The magnitude decodes cleanly as **percent × 100**: 10%, 15%, 20%, 25%, **35%** — and 35% is exactly what the
  in-client tooltip shows for rank 5. The reference (`41000`) is constant across ranks, which is what a target
  should be.

  **The reference is a spell-line id**, and it decodes as:

  ```
  spellLineId = ConanClass x 1000 + lineIndex        41000 = Necromancer (41), line 0 = Flesh to Worms
  ```

  It is carried by the spell templates themselves, in **property-table field 128** — so a feat names a whole
  group of spells, and therefore all of a spell's ranks at once, which is exactly what a feat needs to do.
  That group is a stacking line, not a "spell line": the client names field 128 `GUI Stacking Line`. A feat
  boosting a stacking line boosts the same set of spells either way. Resolve one with
  `--report spell-line-ids --report-arg <lineId>`: 41000 returns the five `Flesh to Worms` ranks (144674–144677 +
  1206011) and nothing else. 3,158 of the 21,502 spell templates carry the field.

  **A spell template's property table ascends**, where an item's strictly descends
  (`RdbItemImporter.TryReadPropertyField`). Same `[fieldId][value]` grammar, opposite direction — the item reader
  finds nothing at all on a spell.

  **Cross-validated from both ends, independently.** The feat side was derived from which feats share a reference
  (`Decomposition`, `Empowered Flesh to Worms` and `Worm Swarm` all point at 41000), the spell side from the
  templates' own field 128 — and the two agree on every case checked:

  | ref | predicted from the feat names | spell templates carrying field 128 = ref |
  |---|---|---|
  | 41000 | Flesh to Worms | Flesh to Worms ranks 1–5 |
  | 41001 | Pestilential Blast | Pestilential Blast ranks 2–6 |
  | 41005 | Ice Strike | Ice Strike ranks 2–6 |
  | 28101 | Call Lightning | Call Lightning (Tempest of Set) |
  | 24017 | Smite | Smite (Priest of Mitra) |
  | 44006 | Shockstrike | Shockstrike (Demonologist) |

  337 of the 342 kind-53075 records have a `ref / 1000` that is a real `ConanClass`, and the feats grouped under
  each class are that class's own. (The 5 exceptions all use `50000`, a class 50 that does not exist — unresolved.)

  Catalog-wide **2,789 feat templates** carry an out-of-stat-range record, across 30 kinds — every one of them
  named and read by slot (see the kind table below). Survey with
  `--report feat-spell-modifiers [--report-arg <kind>]`; dump and diff a feat's ranks with
  `--report feat-record --report-arg [<rdbType>/]<id>[,<id>...]` (the word that moves across ranks is the
  magnitude, the one that stays is the target).

  **Imported and applied**, for kind 53075 only. `FeatSpellModifier` holds `(feat → spell line, percent × 100)`;
  `Spell.GuiStackingLine` holds field 128 (the client's `GUI Stacking Line`); `DatabaseRepository.GetCharacterSpellBoosts` joins the two and fans the line out
  to every rank, giving `spellId → percent × 100` in one query at world entry and on every feat train or reset
  (`WorldEntity.SpellBoosts`, kept by `TrainedFeatState`), so the
  cast path is a dictionary lookup rather than a per-cast query. `CombatResolver.ResolveSpellDamage` applies it
  last, over the finished number including Magic Damage — the client's wording is "Increase to damage or healing on
  <spell>", not a bonus to one term.

  End to end on the captured Necromancer: NecroL80's `Decomposition` (wire 80004, rank 5) gives **+35.0% on all five
  Flesh to Worms ranks**, which is what the in-client tooltip reads; 52 of her spells are boosted in total.

  **Also imported**, each into a table shaped like what it is rather than like the record it shares:

  | table | kinds | rows | holds |
  |---|---|---:|---|
  | `FeatSpellStatModifier` | 53054 + 53062 | 1,078 | a stat scoped to one spell, or to a whole line |

  The same two kinds appear on **spell** records too, and the spell-sourced half is `SpellSpellStatModifier`
  — one mechanism with two sources, sharing this parser and the `SpellModifierService` consumer. See
  [spell-stat-effects.md](../rdb/spell-stat-effects.md). The spell half keeps each element's criteria (`SpellSpellStatModifierCriterion`), because a passive states one
  row per feat rank and only its `HasFeat` / `HasNotFeat` gates say which rank's row applies (`Ring of Fire`).
  | `FeatSpellGrant` | 53019 | 1,510 | a spell the feat teaches |

  All three resolve completely against the shipped catalogs — 1,510/1,510 grants and 485/485 line targets and
  593/593 spell targets — which is the check that makes a reference space decodable at all: resolve the ref and see
  whether it hits.

  **A grant is not a boost**, which is why 53019 gets its own table rather than a row in the modifier one.
  Filing it as a modifier would record a spell the feat gives you as a boost to one you already have.

  **`Value` and `Amount` are alternatives, not a pair** — exactly one is set on all 1,078 rows, so they are two
  nullable columns rather than a magnitude plus a mode flag. What they mean comes from the client's own item-tooltip
  builder (`Misc\ItemInfoCreator.cpp`, the 53054/53062/53283 branch at `014a25a6`), which reads the three slots as
  `GetIntStat(0x2d2 / 0x2f9 / 0x4b7)` — the `GameActionStat_e` ids that key indices 0 / 39 / 175 map to through
  `DAT_0297cd48`, so the binding is the client's, not an inference from slot order:

  - **`Value` (key 39) is an absolute delta** in the stat's own units. The tooltip renders it through the generic
    stat formatter (`FUN_0149a300`), which appends the stat's own unit suffix.
  - **`Amount` (key 175) is a percentage**, in hundredths of a percent. The tooltip renders it through an inlined
    copy of the same formatter that appends a hardcoded `"%"` — the literal at `0x01fbcf18`, on all three of that
    branch's print paths. For `CastingTimeSeconds` it takes a separate path that prints `abs(amount) * 0.01` under
    a `"%.1f%%"` format, and the shipped values are a clean ladder off exactly that scale
    (-1000 / -2000 / -3300 / -5000 / -6600 / -10000 = -10%…-100%).

  The stat id is the ordinary wire stat space — the tooltip resolves it through **LDB category 615** (`0x267`, the
  literal it pushes at `014a2714`), the one stat-name table — but the ids the spell half uses name spell
  properties: `ManaCost`, `CastingTimeSeconds`, `SplashRadius`, `SpellCriticalChance`, `Duration`. Two of the
  fourteen were already in `CharacterStatId` from elsewhere (`SpellColumnRadius`, `AttackRange`), which is what
  says it is one space and not a parallel one; the other twelve were added from the client's names.

  Seven elements are rejected as mis-sliced, and counted rather than dropped silently: a `Value`/`Amount` slot
  holding a registered GameAction type id is the next element's opening word, read as ours. `Swift Pathing`
  (5031395..5031401) is the case — its 53054 elements tile the record at ten words, not the twelve its key list
  predicts.

- **`UpgradeCombo` (53209) — 3,214 rows in `FeatComboModifier`.** Its two unnamed slots are named by the
  client's own tooltip builder, which branches on each one's sign to pick between `UpgradeCombo_IncreaseDamage` /
  `_DecreaseDamage` (key `66`) and `UpgradeCombo_IncreaseCooldown` / `_DecreaseCooldown` (key `67`) — so 66 is the
  combo's damage delta and 67 its reuse-time delta, both signed hundredths of a percent
  ([gameactionlist-grammar.md](../re/gameactionlist-grammar.md)). Every reference resolves against `Combos.Id`.
  `Dread Lord` carries `-100` cooldown across the whole `Leech Life` ladder and `Hexer` `+100` damage across
  `Blood for Aid`, matching each feat's own description. Nothing consumes the cooldown half.

- **The proc family — 876 rows in `FeatProc`.** 53212 `AddComboProc` and 53070 `AddSpellLineProc` are one
  shape with the target space swapped (a combo vs a spell line), so they share a table the way 53054/53062 and
  53075/53030 do. The two spell slots are named by the client's tooltip, which tests keys 88 and 236
  independently and renders `AddComboProcSelf` / `AddComboProcOther` / `AddComboProcBoth` — so 88 is the proc cast
  on the carrier and 236 the one cast on the target. Both are real in the data: 171 of the 876 rows are
  target-only. The trigger (key 117) is `FeatProcTrigger` — 0 Hit / 1 Damage on the combo form, 2 SpellDamage /
  3 Cast on the line form — named by the client's generic proc tooltip switch (`FUN_0149e450` at 0x0149ef57 reads
  key 117 into `AddProcOnHit` / `AddProcDamage` / `AddProcSpellDamage`, key 66 picking the `Getting` twin) and, for
  the value that switch defaults on, by the feats carrying it (every one hangs off a healing line and reads "after
  casting the Wave of Life…"). The magnitude (key 237) is procs per minute — the client's own label in the composed
  `AddSpellLineProc` sentence — converted to a per-event chance over the event's length by `ProcRules.Chance`.
  **Consumed:** a character's rows are resolved into `WorldEntity.Procs` at world entry and on every feat train or
  reset (`TrainedFeatState`); `ProcService` fires
  them from `ComboFinisher` (a combo landing: both combo triggers) and `CastService` (a cast completing: Cast on
  any cast, SpellDamage on an offensive one), each firing an ordinary `ApplySpell` of the self and/or target spell.
  Two stated approximations: an offensive cast counts as "spell damage" whether or not the spell states a hit, and
  an instant cast's event length is floored at 1 s. Not verified in-client.

- **53030 `ChangeHitPercent` — 954 rows, folded into `FeatSpellModifier`.** The per-spell twin of 53075:
  the same three slots with the line slot (key 1) replaced by the spell slot (key 187), the same signed percent
  ×100. 238 of the 240 distinct references resolve against `Spells.Id`, so `FeatSpellModifier` has a nullable
  `SpellId` beside a nullable `SpellLineId` and the kind picks the column.

  The first rows by feat id are the `Dimach Item` crafting entries, all pointing at one constant ref (43464) with
  value 100 — a sample, not the census: behind them sit 239 other targets and 55 distinct values including a
  −20/−40/−60% ladder.

- **`ChangeInheritedWeaponAttack` (53250) — 315 rows in `FeatComboAttackModifier`.** The sibling of
  `UpgradeCombo`, not a variant: 53209 moves a combo as a whole, this moves one of its two weapon attacks, along
  axes 53209 has no slot for. It does have a tooltip branch (`014a1dc5`), which names every slot — key `84` picks
  `FinishingComboAttack` (0) or `OpeningComboAttack` (1) and the client refuses to render any other value; keys
  `66`/`67`/`68` are the attack's DPS, critical chance and hate adjustment, each with an Increase/Decrease string
  chosen on its sign; key `69` is a damage type the client resolves through a name table rather than printing.
  Exactly one magnitude is set on all 315 records.

  **The scales are not `UpgradeCombo`'s, even though keys 66/67 are the same two `GameActionStat_e` slots.**
  53209 renders both `× 0.01`; 53250 renders key 66 and key 68 as raw whole percents and key 67 as a crit rating
  (`× 0.025`, 40 points to the point). Carrying the neighbour's units across would report `Fierce Opening`'s +30%
  opening damage as +0.30%. A name transfers by key; an arithmetic does not transfer at all.

  The feats corroborate the reading by their own text: `Fierce Opening` and `Dual Master` ("increases the
  **opening** damage done by all combos") carry attack 1, and the only two hate rows in the catalog are the
  Guardian's `Improved Shield Mastery`.
- **The "kind" is not a private id space — it is a GameAction type id, and the record is a GameAction element**
  ([gameactionlist-grammar.md](../re/gameactionlist-grammar.md)). Read against the client's own element
  grammar, `[kind][0][4][0][1][0][2][9][…]` is `[typeId][field][version 4][subCount 0][the four always-present
  positional values 1,0,2,9][one u32 per key-list entry]`. So:

  - the "6-word signature" is a constant prefix, not a signature;
  - **a record is `8 + len(keyList)` words wide**, not a fixed 10 — and the key list comes from the client
    ([`gameaction-keylists.tsv`](../re/gameaction-keylists.tsv), all 260 types, recovered statically by
    `tools/ghidra/DumpGameActionKeyLists.java`);
  - **a payload word is addressed by key, not by position.** `ItemTemplateStatModifiers.ParseElements` returns the
    whole element and `Element.Value(key)` picks a slot; `GameActionTypes` holds the table.

  Every kind the feat catalog uses reads as named fields (`--report feat-spell-modifiers`, which prints them
  that way); a fixed-10-word read produces artifacts the notes column explains:

  | kind | name | payload | note |
  |---|---|---|---|
  | 53209 x3235 | `UpgradeCombo` | **combo, damage %, cooldown %** | `k66` is the damage delta and `k67` the reuse-time one, both signed ×100 — named off the tooltip's Increase/Decrease string pairs. An apparent "value 0 throughout" is `k66` on a cooldown-only feat. Imported |
  | 53019 x1749 | `Spell` | spell template id | a grant, and the **only** payload word. An apparent "value repeats its own kind" is the next element's type id, read past the end of a 9-word record |
  | 53030 x962 | `ChangeHitPercent` | **spell, signed % ×100, `k55`** | the per-spell twin of 53075 — same payload, `Spell.Id` where 53075 has a line. Imported |
  | 53054 x593 | `SpellStatModifier` | **spell, Stat, Value, Amount** | not "a varying value": the second word is a stat id. `Fiendish Hand` carries three records for one spell — stats 347/348/349 — hence several records per (feat, spell). Imported |
  | 53062 x475 | `SpellLineStatModifier` | **line, Stat, Value, Amount** | the same record with the spell slot replaced by a line slot. `Brutal Maiming` = line 20410 (Guardian `Disable`), stat 147, value 2750 — 147 is the stat id, not a percent. Imported |
  | 53212 x421 | `AddComboProc` | **self proc spell, target proc spell, combo, trigger, amount** | not a grant (that is the pair view): the feat is named for its key-88 spell and key 236 is empty on most records. Imported |
  | 53075 x342 | `ChangeLineHitPercent` | **line, Value, `k55`** | `k55` is 1 or 2 |
  | 53250 x315 | `ChangeInheritedWeaponAttack` | **combo, attack (finishing/opening), DPS %, crit rating, hate %, damage type** | the sibling of 53209, one level down: one attack of the combo rather than the combo. Its branch is at `014a1dc5`; note the scales are not 53209's. Imported |
  | 53070 x289 | `AddSpellLineProc` | **self proc spell, target proc spell, line, trigger, amount, `k73`** | 53212's per-line twin; `k73` `Flags` is 0 on every shipped row. Imported |
  | 53213 / 53211 | `AddProc` / `AddSpellProc` | six words | the live-Frida catalog says four; the RDB widths say six |

  **The magnitude is signed.** `Set's Chosen` carries -2000/-4000/-6000/-8000/-10000 across its five ranks on
  Demonologist lines 44100/44101 — a clean -20%…-100% ladder, and unmistakably a rank ladder rather than a
  misread. The column is `uint` and every consumer casts to `int`, which recovers it; the DB text does not.
- **Training enforces the tree.** `FeatService` rejects a train whose resulting set leaves a prerequisite unmet
  (`FeatRules.MissingPrerequisites`), alongside the point-budget check.
  A prerequisite is satisfied by the **same base at an equal-or-higher rank**, not by the exact id. The graph
  links adjacent ranks (`80004` requires `80003`) while a character's wire list carries only the highest rank per
  base - retail never stores the intermediate ones. An exact-id check would reject every captured retail character
  (NecroL80 19 unmet, DemoL80 18, Hakotep 3); the same-base rule clears all three at zero. The lower ranks are not
  missing data to backfill: rank 4 IS ranks 1-4.
- **Feat points per level: RDB type 1000044 id 1**, 71 entries of `[level 10..80][points][tsPoints]`. Levels
  20/30/40/50/60/70/75/80 grant **two** points, so the level-80 budget is **79**, not the 71 that `1 per level from
  10` implies. `FeatRules.PointBudget` reads this table.
- **The wire<->catalog id map**: the client does not derive it, it loads it.
  `FeatTable_t::LoadStaticData()` (`FUN_00788e20`) reads **RDB type 1000042, id 1** - a 20-byte header
  `[type][id][1][count][version]` then `count` 48-byte entries whose first two words are `(wireId, templateId)`.
  Imported as `FeatIdMap` (6,593 rows); it resolves **56 of 56** captured `CharacterFeat` ids.
- **`FeatIdMap.Rank` is the trustworthy rank** - `WireFeatId % 100`, the other half of the split `BaseIndex` tops,
  and **0-based** (the first rank is 0: "Corrupted Soul" is 84100..84104 = ranks 0..4). Not `Feat.Rank`, which is
  parsed from the name: the name's trailing number is a rank sometimes ("Thrown Weapons 5") and an index other times
  ("Guardian Class Feat 011" parses as 11), so the two disagree on 2394 of the 2491 feats where both have a value.
  `FeatIdMap.Rank` is only a rank below **10**, and that bound is the client's: `FUN_007850c0` computes
  `(id / 100) * 100 + 10` and requires `id <` it. 5,742 of 6,593 entries fit; the other 851 are "<Class> Class Feat
  071"-style rows whose low digits index a family (24779 reads as 79). `HasRank` gates it.
- **The id encodes the class.** Each entry's 11th word is `wireId / 100`, and for the root feats that value is the
  `ConanClass` enum value: wire 1800 = Barbarian (0x12), 2000 = Guardian (0x14), 2200 = Conqueror (0x16),
  2900 = BearShaman (0x1D), 3100 = DarkTemplar (0x1F). Below them sit the four archetype roots -
  100 `Core Soldier Knowledge`, 200 `Priest`, 300 `Rogue`, 400 `Mage`.
- **Root feats are auto-granted, never sent.** `FeatIdMap.RootFlag` (word 8 of a 1000042 entry) marks a root feat - 1 for all twelve
  archetype/class roots (100 `Core Soldier Knowledge`, 1800 `Barbarian`, 4100 `Necromancer`, ...) and for the feat
  tree roots (`Lich`, `Scion of Set`); 563 entries carry it. `ClassAutotrainLevelMap` (33,830 entries, visible on the
  client's `GameCode/Feats` debug channel) is computed by the client (`FUN_0078d6a0`) from its tables plus the
  character's class - see the autotrain section at the end of this page. No captured character carries its own
  class-root feat (NecroL80/Necromancer has no 4100, Hakotep/HeraldOfXotli no 4300), and every id they do carry is
  rank-bearing. So the server neither grants nor transmits them, and `CharacterFeat` holds only what was trained.
- **Every mapped feat resolves to a catalog row** — all 6,593 `FeatIdMap` entries name a `Feat`, and so do all 56
  ids the captured characters carry (`1173628` = `Decomposition`), through the `[u16 nameLen][u16 descLen]` record
  shape. What the catalog does not cover is effects: 2,720 of the 6,593 mapped feats carry a readable
  stat-modifier region, so a trained feat naming no bonus is the norm rather than a decode failure.

## Feats vs. skills — the key distinction

AoC has two separate systems:

| | what it is | where it lives on the wire | in our code |
|---|---|---|---|
| **Feats** (talent tree) | points spent to unlock/rank tree feats | full set in the **`FA015807` player-spawn pre-IIR** feat list; train/unlock via `FeatIIR 0x28DA68A0` | `CharacterFeat(FeatId, Sequence)` + the `Feat`/`FeatIdMap`/`FeatPrereq`/`FeatEffect` catalogs, trained through `FeatService` |
| **Skills / abilities** (spawn scaffold) | the flat id list a char carries; gates spell usability | the **`FA015807` player-spawn post-IIR** id-list | `CharacterSkill(SkillId, Rank)`, built by `SimpleCharFullUpdateCodec` |

**Proof they're distinct** (same packet, two different regions + id-spaces): unlocking the Hellfire feat
(`Captures/faolan-account-login-hakotep-hox-lvl24-unlock-feat-hellfire.tshark.json`) left the **post-IIR skill
scaffold** byte-identical (26 → 26 entries), while the **pre-IIR feat list** changed (5 → 6, gaining `112700`).
The feat id `112700` appears in `FeatIIR` and the pre-IIR feat list but never in the post-IIR scaffold; the
scaffold's ids (e.g. `302303`, `1445000`) share zero overlap with the feat ids (`80004`, `112700`, …).

## `FeatIIR` wire protocol (`0x28DA68A0`)

Name verified: `BKDR-31("FeatIIR") == 0x28DA68A0`, string present in `AgeOfConan.exe`. Body (after the standard
`[u32 len][u32 iir][u32 0x0000C350][u32 charHandle]` carrier prefix):

```
[u8 00][u8 state][u32 0][u32 (count+1)*0x3F1][count × u32 featId]
  state 0x04 = c2s train/unlock REQUEST
  state 0x05 = s2c ACK  (echoes the full id list back)
```

The `(count+1)*0x3F1` word is the standard `0x3F1`-framed list marker (`0x7E2` = 1 feat, `0xFC4` = 3 feats). Same
04→05 request/ack shape as the claims/redeem window (see the `claims_redeem_window` memory).

**Observed feat ids:** `112700` (Hellfire — in both feat captures), `109488`, `410600`. Captures that carry `FeatIIR`:

- `Captures/faolan-account-login-hakotep-hox-lvl24-unlock-feat-hellfire.tshark.json` — 1-feat train (`112700`).
- `Captures/Hakotep_hox_login_gameplay_untrain-feats-(causes_loading_screen)_train-feats_delete-quests.tshark.json` — 3-feat list.

## Full unlocked-feat set — delivered in the player spawn (`FA015807`)

The full set at login ships in the char's own **player spawn** (`FA015807`), in the spawn's **pre-IIR** region —
the block that `tools/capture/parse_spawn_scaffold.py` deliberately keeps raw ("its internal structure is analyzed
separately"); `decode_skill_scaffold.py` reads the *post-IIR* skill id-list, a different region.

Grammar (body-relative; a constant `0x07E2` landmark sits 9 zero bytes before the count marker):

```
... 07 E2  00×9  [u32 (count+1)*0x3F1]  [count × u32 featId BE]  00...
  count == 0  ->  the bare 0x3F1 marker, no ids (fresh char / all feats untrained)
```

Decoder: `tools/capture/decode_unlocked_feats.py` (`perchar` / `list` / `dump <cap> <idx>`). Per-character
sets recovered:

| char | class | feats | example ids |
|---|---|---:|---|
| NecroL80 | Necromancer L80 | 25 | `80004, 82704, 410604, 80200, …` |
| DemoL80 | Demonologist L80 | 25 | `102404, 103604, 103804, 102701, …` |
| Hakotep | HeraldOfXotli L24 | 6 | `110004, 110100, 111304, 111402, 110300, 112700` |
| every fresh/create char | — | 0 | (empty `0x3F1` marker) |

**Proof it is the feat set** (not a coincidental byte run):

- **Causal:** training the Hellfire feat (id `112700`) makes `112700` *appear* in this list. The hakotep
  pre-training login (`…-hakotep-hox-lvl24.tshark.json`) carries **5** feats (Hellfire absent); the same char's
  post-training gameplay spawn carries the same 5 **+ 112700** (= 6).
- **Same id-space as `FeatIIR`:** Hoxxling's spawn list == its `FeatIIR` list == `[110000, 112700, 410600]`.
- **Rank rides the low digits:** hakotep trained feat base `1100` to rank 4 → its spawn shows `110004`, while a
  rank-0 char (and the `FeatIIR` train *request*) shows `110000`: `featId = featBase*100 + rank` (see the id map
  above).

## What the dumps contain (and don't)

- **`FeatIIR` appears only on train actions**, never on a plain login. Swept all captures for `FeatIIR` and for the
  candidate login-delivery records `ClonedFeatsIIR` (`0xF7BF33DC`) and `SkillIIR` (`0xD558FF16`): **zero occurrences.**
  The full-set login delivery is not a separate record — it is folded into the player spawn (above).
  `SkillIIR` does occur in an annotated capture and is not a feat record at all — it is the skillpoint spend, see [`skillpoints.md`](skillpoints.md).
- Across all captures the only other feat traffic is a single untrain **confirm dialog** (`DispatchFeatUntrainMessageBox`
  → `FeatUntrainAnswer`), carrying no feat data.

The feat-window request/reply opcodes exist in `Opcodes.cs`; these are unobserved: `GMRequestFeatData`
(`0x202C`), `GMRequestFeatClassData` (`0x202D`), `AdjustSkill` (`0x202E`, train), `UntrainFeat` (`0x2041`),
`FeatUntrainAnswer` (`0x203E`), `DoSkillSellback` (`0x205C`), s2c `DispatchUntrainSingleFeat` (`0x2011`).

## Server state

- **Per-character unlocked-feat list.** `CharacterFeat` rows carry each char's trained feats; the player spawn
  regenerates the pre-IIR feat list from them (`PlayerSpawnScaffoldRows`).
- **Train + reset** (`FeatService`, routed from `GameServerListener.Inbound.cs`):
  - **Train** — c2s `FeatIIR` state `0x04` → `AddCharacterFeats` (replaces the row for that feat base,
    keeping its original `Sequence`, because retail carries exactly one id per base at the current rank) → s2c
    `FeatIIR` state `0x05` ack (echoes the list, byte-exact via `FeatCodec`).
  - **Reset** (untrain-all) — c2s `UntrainFeat` (`0x2041`) → server sends the **confirm dialog**
    `DispatchFeatUntrainMessageBox` (`0x2064`, `FeatUntrainMessageBoxCodec`, byte-exact) → client confirms with
    `FeatUntrainAnswer` (`0x203E`, echoes the dialog's 16-byte payload + a leading `0x01`) → `RemoveCharacterFeats`
    on the talent-tree feats → a `DispatchRemoveSpecialAbility` (`0x2053`) for each ability they had granted → world
    reload (`DoTeleport` to the current spot), so the fresh spawn carries the cleared list (retail's "loading
    screen"). A session token in the dialog is matched against the answer so a stray answer can't reset. Only the
    feats a point bought are untrained (retail's trainer offers it as "Untrain currently active Feat
    Specialization"): a skill book's feat (riding, a combo book's) was paid for with the book, which is used up, and
    an alternate-advancement perk with tokens the untrain does not refund, so both stay. No capture shows an untrain
    by a character holding either.
  - **Prerequisite guard** — `FeatService` rejects a train that would exceed the character's feat-point budget
    (`FeatRules.PointBudget`, off the client's own RDB 1000044 per-level table: 79 points at L80, not the 71 a
    flat 1/level from L10 gives) **or** leave a prerequisite unmet (`FeatRules.MissingPrerequisites` over
    `FeatPrereq`, satisfied by the same base at an equal-or-higher rank — see the rank note above).
  - **Only talent-tree feats cost points or go on the wire.** A feat counts toward the budget, and goes in the
    spawn's feat list, only when the client's featclass table places it in a real tree (`FeatClassEntry.TreeId`
    1000001..1000190, `GetTalentTreeFeatWireIds`). Riding (tree 900, and its higher ranks, which the table does
    not list), the Equip: rows and the Necromancer's `Pet Mastery` (the class track, 9000, the feats that raise
    `PetPoints`) stay outside both. Every id in the six captured characters' feat lists is a tree feat, and the
    client checks the whole list's prerequisites when it saves a feat change, so a riding rank in the list,
    whose lower ranks are not stored, makes every save fail.
  - GM command `.feat list | train <id>... | reset` is the test bootstrap (the retail trigger is the client's Feats
    window + its point economy, which the server can't drive).
- `AdjustSkill` (`0x202E`) and `DoSkillSellback` (`0x205C`) belong to the skillpoint pool, not to feats: the spend
  arrives as the `SkillIIR` record rather than the RPC, and is implemented — see [`skillpoints.md`](skillpoints.md).
  `DoSkillSellback` remains a debug-log stub because its refund amount is unrecoverable without a capture.
- The skills scaffold (`CharacterSkill`) is imported per captured char by `CaptureCharacterImporter` (via
  `PlayerSpawnScaffoldRows.ExtractTo`). A level-up stores nothing in it: the class's own lines are derived at spawn
  from the character's class and level (below). **This is skills, not feats** — it just happens to share the
  `0x3F1`-list shape.
- **A captured scaffold is the captured player's own state, never a class's.** A captured id list mixes class
  content with that player's facts, and replaying it onto another character states one player's facts about
  everybody else: a high-level list carries that player's level, ranks, trained professions, bought
  alternate-advancement perks and unlocks. So nothing replays one. What such a list carries, and where each part
  comes from instead:
  - **The class-progression entry**, which is the character's **level**. Every class has exactly one 80-long
    progression run in `FeatIdMaps` (`MaxRank >= 79`), and a character carries **exactly one** id from its own run, at
    `base + (level - 1)` — measured across five captured spawns at four levels: two fresh at rank 0, Hoxxling at
    `114804` (L5), and the Necro/Demo at `85279`/`104579` (L80). It resolves to that level's
    `<Class> Class Feat NNN` template, i.e. the class/level **attribute base**, which is where the client gets the
    five attributes and the MaxHealth it draws. So it is **derived per character** at spawn time
    (`PlayerSpawnScaffoldRows.ClassProgressionIdFor`) and never replayed from a row — a stored copy goes stale on
    every ding.
    A ding moves it mid-session: retail sends the new level's entry as a `CharacterActionIIR` grant right after every
    `NewLevelIIR` (barbarian 1-10: `124401` at 2 ... `124405` at 6; priest of Mitra 1-5: `198001` ... `198004`; bear
    shaman 5-10: `244305` ... `244309`), and `LevelUpService.DingFeatGrants` does the same. It is one of a set: the
    ding carries one grant per feat the class's feat-class schedule auto-trains at the new level (`FeatClassEntry`
    rows with `Autotrain`), ordered by the feat's `FeatIdMaps.BaseIndex` and then wire id - skill ranks, slot unlocks, the equip ranks at 10, Dancing at 5 -
    and the captured set equals those rows exactly at every barbarian ding from 2 to 13 and every priest of Mitra
    ding from 2 to 5 (`DingFeatGrantTests`). Without the progression entry the
    client keeps the login level's attributes and health until a relog while the server's ceiling moves on: a ranger
    dinged from 1 to 5 drew 237 health against the server's 309.
  - **The class's auto-trained feats**, which are class and level again. Retail's spawn carries them all, the ding
    grants above accumulated, at rank 0: of the ids on one `FeatIdMaps.BaseIndex` line, only the highest wire id
    stays. The line is the base index, not the id's hundreds (a barbarian's `8305` gives way to `305101`, both base
    index 83, at level 5; 298 of the 6593 map rows continue an older feat's line this way). Measured over every player
    spawn in the corpus, 5203 spawns in 1024 distinct (character, level, list) states of 741 characters, all 12
    classes, levels 1 to 80 [V1: Faolan.Importer/Cli/ReportCli.AutotrainSkillCheck.cs]:
    - the schedule at the spawn's level is exactly the list's class lines on **1017 of 1024** states, **88 of 88** of
      the capturing characters' own and 929 of 936 of bystanders';
    - not one of the 166,627 class-line entries is ranked above 0;
    - a captured list fed back through the derivation as stored rows comes out unchanged on 1024 of 1024.

    The spawn derives them from the schedule at the character's level (`PlayerSpawnScaffoldRows.WithClassAutotrain`,
    from `IDatabaseRepository.GetClassAutotrainSchedules`), because a character that reached its level without
    dinging on this server has none of the later grants stored, and those feats carry the skill caps the client lists
    a skill by: without them a level-6 barbarian's skill page shows Climbing and Run Speed and loses Hide in Shadows
    and Perception. A captured spawn whose class-line rows are stripped is rebuilt byte for byte at levels 1, 5 and
    80 [V3: ClassAutotrainSkillListTests.CapturedSpawn_WithItsClassLinesStripped_IsRebuiltFromTheSchedule], and the
    barbarian's lists at levels 1, 5, 6 and 10 are retail's
    [V3: ClassAutotrainSkillListTests.Barbarian_MatchesRetailsSpawn]. A stored rank above the schedule's is kept,
    because the 7 residuals are exactly that: bystanders carrying Hide in Shadows (base index 144) one rank ahead of
    their class, each a rank a rogue class has by that level, and one of them back on the scheduled rank at the same
    level an hour later
    [V0: why a bystander's spawn can carry Hide in Shadows a rank ahead of its class's schedule]. Open work tracked
    in #120. The level-up path adds no skill rows of its own, so the derivation is the only source of a class line.
  - **The tradeskill profession rungs**, which are what that player had **trained** (`.tradeskill` →
    `AddCharacterFeats`, [tradeskill-recipes.md](tradeskill-recipes.md)). The
    captured Necromancer's were `Weaponsmith`/`Armorsmith Grandmaster` and four Masters; the Demonologist's eight more at its own ranks; the Assassin's a lone
    `Mining Apprentice`.

  Replaying them shows in-client: a level-2 Necromancer relogging after a ding renders a level-80 attribute
  sheet (Str 71 / Int 231 / Con 61, health max 984) **and** a Grandmaster smith's crafting tab, and a level-5
  Assassin given a level-23 list shows that level's combos (Swift Strikes II, Grim Corruption II, Cunning Strike VI),
  which the client builds from the class feats in the list. Gated by
  `PlayerSpawnScaffoldRowsTests.ClassProgressionEntry_IsTheCharactersLevel`.
- **The level-up path trains no feat.** A spell learned on a ding does not bring its teaching feat with it: the
  feats that teach level-granted spells are auto-trained by the client itself (see the autotrain section at the end
  of this page), and a progression track (the bases whose low digits run past `FeatIdMap.MaxRank`, e.g. the twelve
  `<Class> Class Feat 001` tracks) never appears in a character's feat list — a level-80 Necromancer casts all 109
  of her spells carrying 25 feats, none of them her class track.
- **The spell is granted with the trained feat** — `FeatSpellGrants` (1,510 rows, 915 feats, 667 spells —
  GameAction element kind `53019 Spell` on a feat template) read forwards, `GetSpellsTaughtByFeats`, so `FeatService` hands over what a feat teaches at the moment it
  is trained. The two directions are not redundant, because `FeatSpellGrants` carries **two grant mechanisms** and
  they are separated by `Feat.AutomaticUnlockCategory` (7063):

  | category | feats | names | how the spell arrives |
  |---:|---:|---:|---|
  | **7063** | 271 | 24 — `Spell Unlocking <lo>-<hi>`, `<Class> Class Feat NNN`, `Pet Mastery` | on a level, from the ding path |
  | **8072** | 675 | 238, every one `Spell - <the spell's own name>` | on a train, from here |

  Measured over the 946 feats that grant a spell, with zero overlap. The captures settle which is which: gating
  the level path on the automatic category reproduces the captured spellbooks exactly (the level-80 Necromancer
  88 offered / 88 known, the Demonologist 95 / 95), while including the tree leaves 20 extra on the Necromancer —
  `Ritual of the Lich`, `Despoil the Soul`, `One with Death` — and the three of the same kind she does hold
  (`Cannibalism`, `No Rest For the Dead`, `Mark of the Devourer`) are 8072 too. What separates the two
  populations is a point spend, not a property of the spell. Standing measurement: `--report spell-grant-check`.

  Idempotent by construction — `AddCharacterSpell` reports whether the row was new and only a new one is
  announced — so re-training a feat re-toasts nothing.
- **The ability is granted with the trained feat** — `FeatAbilityGrants` (1,643 rows; GameAction kind
  `53182 SpecialAbility` on a feat template, its key-77 `Hash` the ability's tag, which a 0x2052 grant carries as
  `Ability.Data0`). `GetAbilitiesGrantedByFeats` resolves a feat set to its abilities for a class, following each
  feat's sole prerequisite down (riding runs past its last granting rank, 299903, into the 3097xx ranks). Two consumers:
  `FeatService` announces the abilities of the feats a train adds, and `CharacterLoadout.ResolveAbilities` unions
  the character's feat abilities into every login grant, so nothing is persisted and the class kit keeps growing
  with level. The oracle is the captured level-80 Barbarian: her 37 abilities are the class kit, the mount
  abilities and eight that only her trained "Ability - <name>" feats grant (Blitz, Haste, Dance of Death, Too Many
  to Count, Savage Fury, Impale, Armageddon Falls, Overpower). `Ability - Excellent Balance` grants none.
  **A later rank re-grants.** Every rank of an ability feat carries its own `SpecialAbility` element, and training
  one whose ability the feats already held granted sends `DispatchRemoveSpecialAbility` (`0x2053`), then the same
  grant announced again, then the `FeatIIR` ack — once per ability, however many ranks the request carries
  (Blitz, 120101-120104: [V2: Captchabarb_rogue-barbarian_login_level15-17.tshark.json frames 37899 and 85437],
  [V2: Captchabarb_rogue-barbarian_login_level17-18.tshark.json frame 24344],
  [V2: Captchabarb_rogue-barbarian_login_level18-20.tshark.json frame 21755]; Finishing Blow, 123701 + 123702 in one
  request: [V2: Captchabarb_rogue-barbarian_login_level30-33.tshark.json frame 110397]). The first rank sends the
  grant alone [V2: Captchabarb_rogue-barbarian_login_level13-15.tshark.json frame 84418, 120100]. The combos are not re-sent on a later rank.
  **An untrain takes the ability back:** the same `DispatchRemoveSpecialAbility` follows the untrain answer for
  each ability the untrained feats had granted, ahead of the reload [V2: Captchabarb_rogue-barbarian_login_level22-23.tshark.json
  frame 88475, Blitz after `FeatUntrainAnswer` at 88469]. The body is the grant's up to and including the two null
  identities, 72 bytes, without the trailer pair and the announce byte (`RemoveSpecialAbilityCodec`).
- **A grant can carry a condition.** 18 of the 1,723 `SpecialAbility` elements have a criteria run, always one
  comparison on `Archetype` (stat 31) or `SpecializedClass` (stat 67), `Equal` or `Unequal`, after a subject
  selector (`[0, 0, 26]`). `FeatAbilityGrant.Applies` evaluates it for the character's class, in the trained-feat
  path and in the class schedule alike:

  | feat | grants | where |
  |---|---|---|
  | Basic Riding | Quick Dismount 3499211 / 3907149 | Archetype == 3 (rogue) / otherwise |
  | Fury of the Slave | Furious Inspiration | SpecializedClass == 22 (Conqueror) |
  | Charge | Charge 4231696 (NXSX) / XUHV, uncaptured | Conqueror / otherwise |
  | Ability - Tome of Erlik | GTRW / AG6S | SpecializedClass == 41 (Necromancer) / otherwise |

  The captures agree: the level-80 Barbarian (a rogue) holds 3499211 and the Tempest of Set 3907149, and only the
  Conqueror holds Furious Inspiration.
- **Skill books train feats.** A book's decrypted template carries `FeatID=<wire id>` (`Basic Riding Training`
  `FeatID=299900;DeepTeleport=0`), imported as `Item.TrainsFeatId`: 19 items, the riding books (Basic 299900,
  Advanced 299901, Mammoth 330500, the Equestrian Bow and Dance tricks), the `Combo:` books and War Mammoth.
  `FeatService.TrainFromBook` trains it when the character does not already hold it, holds its prerequisites,
  and is of the class and level the feat's schedule row names (a combo book's feat is one class's, at level 80; a
  riding feat's rows name no class), then grants what it teaches, the combo of a combo book included
  ([combos.md](combos.md)); `ItemUseService` consumes the book on success.

## `FeatProcs.Amount` is a percent chance, and >100 means "always"

`FeatProcs` holds 876 rows over 159 feats, hanging a proc spell off a combo (`EffectKind` 53212) or a spell line
(53070).

It is a **percent chance**. The evidence is a controlled association against the client's own feat descriptions,
not a reading of a few rows — a feat whose proc really rolls says so (*"Improves all the dark templar's combos
with **a chance of** reducing the target"*, `Amount` 10), and one that always fires states the effect flatly
(*"Adds a fizzle debuff to the Lethargy combo"*, `Amount` 200).

| bucket | feats | say "chance" | lift vs control |
|---|---:|---|---|
| `Amount <= 100` | 41 | 31 (**75.6%**) | **×2.61** |
| `Amount > 100` | 118 | 15 (12.7%) | ×0.44 |

**The control is what makes this a finding.** Among all 159 proc-carrying feats, 28.9% use the word "chance"
at all — so "the >100 rows mostly don't say chance" is worth nothing by itself, because most feat text does not.
What counts is the lift running **both ways** from that base rate. 120 and 200 are what a >100% chance looks
like once the client clamps it.

Reproduce: `dotnet run --project Faolan.Importer -- --report feat-procs`.

### What `Trigger` constrains

`Trigger` is named by the client's proc tooltip switch (see the proc family above). The data narrows it further: **0 and 1 occur only with `EffectKind` 53212** (a proc on a combo) and **2 and
3 only with 53070** (a proc on a spell line). Within each pair, one value carries every chance-bearing row and
the other carries only always-fire amounts:

| trigger | effectKind | rows | feats | amounts |
|---:|---:|---:|---:|---|
| 1 | 53212 | 515 | 51 | 10, 60, 120, 200 |
| 2 | 53070 | 289 | 82 | 2..200 (23 distinct) |
| 0 | 53212 | 45 | 5 | 120 |
| 3 | 53070 | 27 | 21 | 120, 200 |

That says `Trigger` refines *when* within a hook `EffectKind` has already chosen — it does not say into what.

Two things the key lists cannot do:

1. **A slot name does not transfer by key.** Only **21 of the 150** keys in
   [`../re/gameaction-keylists.tsv`](../re/gameaction-keylists.tsv) are named by *any* of the 260 types, and key
   117 is named by **none** of the five that use it (`AddSpellLineProc`, `AddSpellProc`, `AddComboProc`,
   `AddProc`, `OpenDialog`); 236, 237, 88, 187, 1, 66, 67 and 55 are likewise unnamed everywhere. The premise is
   unsafe anyway: key `39` is named `Type`, `Tier`, `Value` *and* `ScriptID` by different types, and key `209` is
   both `EventString` and `ScriptParams`. A name is per-type, not per-key; the tooltip builder is what names a slot.
2. **Key 73 — the client's `Flags`** — is the one named slot in the proc family (it is on 53070's key list and the
   importer drops it). It is **0 on all 320 of its occurrences**. It carries nothing, and it is not the trigger.

In-client, a proc feat hovered with GM Level = -1 renders the feat's wire ids and the client's own text in the
tooltip, which is the check for a proc firing on the right event.

## An untrain takes back the spell the feat taught

`GrantSpellsTaughtBy` hands a spell over when a feat that teaches one is trained. The reverse runs on the
untrain-all: `ResetFeats` reads the held set **before** clearing it, and revokes what those feats taught —
`RemoveCharacterSpell` plus a `DispatchForgetSpell` (0x200B) per spell. Without it a tree-bought spell survives
the untrain for ever, because world entry re-grants the whole `CharacterSpells` set.

**A spell the character's level also grants is kept.** Retail's untrain-all refunds spent points; it does not
un-grant what levelling handed over, and the two paths can name the same spell. The guard asks
`GetClassSpellsUnlockedBetween(class, 0, level)` — the very query the ding path teaches from, so it cannot drift
from what the next ding would do.

`ClearCharacterFeats` wiping every feat row does not strip level-earned spells, for two reasons:

1. an auto-trained feat is **never written to `CharacterFeat` at all** (0 of the 56 rows in the shipped database
   are autotrained), so "every feat row" and "every purchased feat" are the same set;
2. and `GetSpellsTaughtByFeats` excludes `Feat.AutomaticUnlockCategory` grants in its own `where` — **798 of the
   1,548** grants are automatic, so a query missing the filter would be visibly wrong.

The level check is therefore not that guard restated: it covers the *other* overlap, a tree feat teaching a spell
the class ladder hands out anyway.

## Why a learned spell may still refuse to cast — the feat criterion

**This is not a reason for the server to grant a feat.** The criterion runs against the client's own
`FeatHolder`, which already carries every auto-trained feat — the client puts them there itself, off RDB 1000043.
See the section at the end of this page.

A spell in the book is not a castable spell. The client runs a generic criteria evaluator
(`FUN_006dd970`, log channel `GameCode/Criteria`) on an actual action attempt, and **case `0x5d` is the feat
criterion**: it asks the character's feat holder whether it carries feat *F*, with no level comparison of any
kind. On failure it picks one of three LDB messages by what it can say about *F*:

| token | LDB | English text |
|---|---|---|
| `YouCanNotUse` | cat 130, id 89130261 | *"You cannot use this item"* — the template did not resolve |
| `CriteriaMissingFeat` | cat 100, id 194997716 | *"You must have trained the feat: %s"* |
| `YouCanNotUseYet` | cat 130, id 5372612 | *"Your class cannot use this item until level %d"* |

**The third one reads like a level gate and is not.** The `%d` is a number the message carries about the
feat; the criterion that produced it compared nothing to the player's level. A character at level 15 told "until
level 10" is missing a feat, not stuck on some player-level field — a `.setstat` sweep of `0x00`–`0x600` finds
nothing because there is nothing to find. A real stat requirement is a *different* case (`2`) with a *different*
message, `Criteria_IsRequiredToBeAtLeast` = *"%s %s must be at least %d"*.

Stat `0x45B` is not `GameAction_MinLevel`: the client's own LDB 615 table names `0x45B`–`0x461` the **PvP
invulnerability ratings**, one per damage school.

Resolving those tokens needs no live client — an LDB string id is the 28-bit ELF hash of the token name
(`LdbStringIndex.TokenId`), so any `FUN_0061f640(<cat>, "<Token>")` in the exe resolves statically:

```zsh
dotnet run --project Faolan.Importer -- --report ldb-resolve --Content:RdbDir <rdb-dir> \
  --report-arg YouCanNotUseYet,CriteriaMissingFeat,Criteria_IsRequiredToBeAtLeast
```

## RE assets & tools

- `tools/capture/decode_unlocked_feats.py` — **the feat decoder**: reads the char's full unlocked feat set from
  the `FA015807` player-spawn **pre-IIR** region (modes `perchar` / `list` / `dump <cap> <idx>`).
- `tools/capture/decode_skill_scaffold.py` — reads the **ability/skill scaffold** (id + tag) from the spawn's *post-IIR*
  region; self-IDs class from the profession id (`featId // 100 == Class` enum value). Modes: per-class / `discover` /
  `dump` / `json`. NB it reads skills, not feats (documented in its header).
- `OpcodesSource` — sweeps captures for IIR hashes/opcodes missing from `Opcodes.cs` and
  enumerates client IIR classes not yet named/seen.
- `tools/ghidra/DumpVtableReaders.java` — recovers any IIR's `ReadSubClass` reader (vtable slot 8) → authoritative
  hash + grammar. Run headless from a project path without a `#` in it.
- RDB feat catalog: type 1000020, **19,777** readable feat templates (id + name + description + tree + rank).
  The remainder of that type is TEA-encrypted with server-only keys, but that costs the feat tree nothing:
  prerequisites and the wire↔template map come from type **1000042** and the point budget from **1000044**,
  both plaintext.

## An automatic feat costs no points — and is never in a feat list at all

The feats the client trains by itself are not the server's to grant or to charge for. `FeatService.TrainWithinBudget`
counts a character's feat set against `FeatRules.PointBudget`, exempting the auto-trained ones. Charged, the
automatic feats a level-80 accumulates would cost:

| class | automatic feats | points | budget at 80 |
|---|---|---|---|
| 41 | 77 | **153** | 79 |
| 44 | 54 | **97** | 79 |
| 24 | 47 | **89** | 79 |

— three classes would overspend the entire tree budget before the player picked anything, and every train request
would be rejected. Which feats are automatic comes from one client table.

### The client trains them itself — RDB 1000043, the featclass table

`FeatClassTable_c` loads **RDB type 1000043 id 1** at startup ("Could not load featclass info" is its own error
string). Imported as `FeatClassEntry` (**9,916** rows), it is a 20-byte header then 40-byte entries of ten words:

| word | column | what it holds |
|---:|---|---|
| 0 | `Id` | the client's own row id (106..738078) — a natural key, so a re-import renumbers nothing |
| 1 | `Class` | the `ConanClass` value, or 0 (→ `null`) on the 188 rows that name no class |
| 2 | `Level` | the character level the row applies at, 1..80 |
| 3 | `FeatId` | the **wire** feat id — 9,907 of 9,916 resolve through `FeatIdMap` |
| 4 | `Autotrain` | **the client trains this feat by itself**; true on 3,839 rows |
| 5 | `TreeId` | 1000001..1000190 for a real tree, `900` innate, `9000` the class progression track |
| 6 | `TreeColumn` | the feat's column within its tier row in the tree UI |
| 7 | `Flag` | undecoded — see the column's own comment for the census |
| 8 | `Tier` | its tier (row) in the tree, 1..9 |
| 9 | `TreePointsRequired` | points that must already be spent in that tree — `(Tier - 1) * 5` on all but 57 of 3,197 ordinary-tree rows |

**`Autotrain` is why a captured feat list is so short.** The client builds a per-class level→feat map from these
rows (`FUN_0078c990`, which logs *"Autotrain feat: `<id>` for class: `<class>` at level: `<level>`"*) and trains
them with no server involvement: the
`Spell Unlocking <lo>-<hi>` bands, the `<Class> Class Feat NNN` tracks and `Pet Mastery`. Read straight off the
table, the Necromancer's schedule is `Necromancer Class Feat 001` ranks 0..9 at levels 1..10, then
`Spell Unlocking 20-40` at 20/25/30/35, `40-60` at 40/45/50/55 and `60-80` at 60/65/70/75/80.

**The captures agree without exception**: all **56** feat ids across the four captured characters are
`Autotrain = false`. Not one automatic feat is on the wire anywhere in the corpus, and the characters that did
level up during a capture (Blablabla, Blablatest, Stihetfv) end with an empty feat list despite learning spells.

**And sending one is not merely redundant.** `FeatHolder::TrainFeat` (`FUN_01135e20`, `Feat\FeatHolder.cpp:74`)
refuses a class feat outright, asserting `pcFeat->GetCategory() != e_ClassFeat` and logging *"Character:%d called
TrainFeat on class feat : %d ( will break feats! )"*. So the level-up path trains none, and `GetAutotrainedFeatWireIds` (the client's flag — the
`Feat.AutomaticUnlockCategory` proxy disagrees with it on 204 of 9,907 rows) is what the budget exempts. The spellbook offer is unaffected — `--report spell-grant-check` is unchanged at 97/96/5 matched,
EXTRA 0, DROPPED 0.

The table also dates each one: a level-4 character carrying `Spell Unlocking 20-40`, `40-60` or `60-80` is wrong
— retail hands those over at 30, 45 and 75.

### The schedule is a membership source as well as a level one

The same derivation answers a second question. A feat the client auto-trains **for a class**, teaching a spell,
says that class has access to that spell — so `ClassSpells` gains a row where it had none. It adds **12**, and
what makes them interesting is *which*: the Herald of Xotli's `Arcane Abatement` ranks 2–5, `Burning Skull` 1–3
and `Exultation of Xotli` 1–4, plus the Tempest of Set's `Lightning Sparks`.

Every one carries a `GuiStackingLine` of **71 / 76 / 232** — not the `ConanClass * 1000 + index` form membership
is normally derived from, so the class map is blind to them by construction. `Arcane Abatement` **rank 1** has a
row from the captured-spellbook source; ranks 2–5 have no other source.

**`Level > 0` only, and that exclusion is the whole safety of it.** Every class auto-trains the four `Dance:`
emotes at level 5, and a Level-0 record belongs to no class — mounts, pets, emotes and travel unlocks are
restored from the character's own rows on login, never from a class query. A character learns only its own race's dance (a capture's Cimmerian learns
Dance: Cimmerian alone, at its level-5 ding), and the level path grants it from `StartingData.RaceDance`. It is the difference between 12 rows
and 57.

No captured character can be over-offered by this: the Herald spells all gate at 30+ and the only captured
Herald is level 24, and no captured character is a Tempest of Set. `--report spell-grant-check` is unchanged at
EXTRA 0 / DROPPED 0 on every character.

**And it refutes "retail grants at or below `Spells.Level`, never above"** (a rule three rows all pointing the
same way suggest). Over the **432** rows that carry a grant level (`ClassSpell.GrantLevel`), **363 agree, 69
differ, and 14 differ upward** — including `Pestilential Blast (Rank 1)`,
granted at **7** where the record says **1**, which is one of the *capture-proven* rows rather than a derived one.
The two fields are independent. **1,242** `ClassSpells` rows with a real (`Level > 0`) gate have no grant
level and so ride `Spells.Level`.

### The auto-trained stat effects: a ladder pick, never a sum

An auto-trained feat is in no character's feat list, so `GetCharacterFeatEffects` — which joins `CharacterFeats`
→ `FeatIdMap` → `FeatEffect` — contributes nothing for one. The client applies them all the same, off (class,
level), and so does the server: `GetClassAutoTrainedFeatEffects` is a second, derived source folded in beside
the trained one by `CharacterStatBonuses`. No wire change; these are server-side stat contributions only.

Two rules carry the whole correctness of it.

**The ladders state totals, not increments.** One stat's ladder runs across four differently named feats —
`Climbing Skill` → `Basic Climbing` → `Advanced Climbing` → `Expert Climbing`, reading 100 / 200 / 300 … 900 at
levels 1, 10, 23 … 78 — and the value at each rung is the character's whole score. A level-80 has passed every
rung, so summing them gives **4500** where the client's answer is **900**. `AutoTrainedFeatLadder.Select` takes
the single highest rung reached, per stat, and breaks a same-level tie on the client's own row id (`Pet Mastery`
hands out two ranks at each of levels 5/10/15/20, and 715380..715387 ascend with rank).

The proof is not that the numbers look cumulative — it is an independent path over the same data.
`ClassAttributeBases` is imported from the very same class-progression templates, through the RDB 1000020 item
parser rather than the feat catalog; it takes the value **at** the level rather than a sum; and it reproduces all
four captured characters' pools exactly. A sum could not.

**The class progression track is excluded, because it is already applied.** `<Class> Class Feat NNN` *is* what
`ClassAttributeBases` holds, so folding it in again would double every attribute and the health base — a level-80
Necromancer's 38,600 health base counted twice. The marker is a name (`FeatRules.ClassProgressionTrackMarker`)
and not a tree id: the client files the track under `TreeId` 9000, but so are `Spell Unlocking`, the
`Light Weapon Combos` bands and `Pet Mastery` — and Pet Mastery is the one auto-trained feat outside the track
that carries stat effects, so a tree-id filter would drop precisely the rows this exists to apply.

**Folding them in cannot move a captured stat sheet, structurally rather than numerically.** Of the 70–80 effect
rows per class, what remains after the exclusion touches
**no pool and no attribute at all** — not HealthMax, not one of the five attributes — so there is nothing for it
to move. `--report feat-autotrain-check` asserts that direction.

**And it sources three retail numbers the captures show without explaining:** the out-of-combat mana base
(stat 280) is *0 for a level-23 Assassin, 2000 for a level-24 Herald of Xotli, 2200 for both level-80 mages*. The auto-trained `Mage` feat grants 2000 to the Necromancer, Herald of
Xotli and Demonologist, its `Priest` twin grants 2000 to the three priest classes, and the class base adds 200
where the class templates carry a 280 row:

| class | class base | auto-trained feat | total | retail |
|---|---:|---:|---:|---|
| Assassin | 0 | 0 | **0** | 0 |
| Herald of Xotli | 0 | 2000 | **2000** | 2000 |
| Necromancer | 200 | 2000 | **2200** | 2200 |
| Demonologist | 200 | 2000 | **2200** | 2200 |

Four for four, against a derivation that was not fitted to them. `WorldEntity.NonCombatManaRegenBase` is the sum
and `WorldSimulation` passes it to `RegenRates.ManaPerSecond`.

### `FeatEffect.Value` is raw wire, not display

The same bytes are read twice under two conventions, and that is the proof. `ClassAttributeBase.Amount` and
`FeatEffect.Value` are **both** `ItemTemplateStatModifiers.Modifier.WireAmount`, off the same
`<Class> Class Feat NNN` templates: `Necromancer Class Feat 071` carries HealthMax **38,600** and the
`ClassAttributeBases` row for (Necromancer, 80) is **38,600**. `CharacterMaxStats.Pool` adds that one in
hundredths and divides by 100, giving the `+386` health it documents and that is verified against every captured
pool. One number, one parser, two readings — and the verified reading divides.

Two more, each sufficient alone:

* `Barbarian: HP (1) 10` carries **26,800** and `Vitality`'s top rank ramps to **80,000**, against a level-80's
  *whole* pool of ~6,300. No display reading survives that; as wire values they are +268 and +800 health.
* The unexplained flat health term is **73** — tens, not thousands.

**Spells keep their own convention and that is not an inconsistency.** `BuffStatEffects.SpellScale` holds
attributes at scale 1 because the spell record really does store those in display units. Three sources, three
conventions, and the parser a source goes through is what says which one it uses.

Accumulation happens in wire units with the scale applied **once per stat**, the way `CharacterMaxStats.Pool`
does it — dividing each row first discards every row's remainder.

**`FeatEffect.Value` is signed.** 44 shipped rows hold a word the client states as negative — `Pet Mastery`'s Pet
Damage Coefficient ladder (−550 per rank to −4400), the caster classes' Weapon Damage Ranged (−3000),
`Mind Phase`, `Subtlety`. Every one is summed by `MaxStatAggregator`, so an unsigned column would make a feat that
lowers a stat raise it by four billion instead.

### A feat costs one point per rank, and the captures pin it exactly

`FeatRules.PointCost` is `rank + 1` — the rank baked into the wire id's low two digits is 0-based, so holding
rank 4 means five points were spent walking it up. Summing that over each captured character's feat list
reproduces `PointBudget` for its level **to the point**:

| character | level | feats | points | budget |
|---|---:|---:|---:|---:|
| NecroL80 | 80 | 25 | **79** | 79 |
| DemoL80 | 80 | 25 | **79** | 79 |
| Hakotep (Herald of Xotli) | 24 | 6 | **16** | 16 |

Three characters at two different levels, each spending its budget to the last point, against a budget that comes
from the client's own `FeatPointsTable` and feat lists that come off the wire. Nothing was fitted. A `max(1, rank)` cost leaves all three with points left over (60, 61, 13) — headroom that
never binds, so a wrong cost is invisible without this check.

**There is no per-feat cost table for an ordinary feat, and that is a finding rather than a gap.** RDB
**1000099** *does* exist — the client calls it "feat point cost info" and it is a flat vector of
`(featclassRowId, pointType, cost)` triples — but all **2,880** of the placements it prices belong to the twelve
level-20/80 alternate-advancement perk trees (`TreeId` 1000177..1000190), and those are paid for in AA tokens,
not in feat points: `pointType` is the client's `AAFeatPlannerPointType` (2 = PvP, 3 = PvE, 1,548 rows each),
which is why the costs run past a level-80 feat budget of 79 without contradicting it. Not one feat any captured
character holds has a row in it. Imported as `FeatPerkCost` (see [alternate-advancement.md](alternate-advancement.md)); `--report feat-autotrain-check` is the
standing measurement for both halves of this section.

The client's other feat resources, found the same way (`FUN_0078de40` loads all four before building the
auto-train map): **1000506** id 1 "classmembership info" and **1065101** id 0 "featspecializedtrees info" — both
present in the RDB, neither read.
