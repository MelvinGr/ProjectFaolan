# Quests — goals, triggers and progression

How the server runs a quest: what a goal is, which server event advances it, and how a stage hands over to the
next. The wire format of the journal/objective packets is elsewhere — [`../protocol/`](../protocol/README.md)
and `QuestObjectiveRegion` / `QuestProgress` — and the per-chain content notes live in
[`tortage-intro-quest-ids.md`](tortage-intro-quest-ids.md).

## The model

| table | holds |
|---|---|
| `QuestLine` | one chain of quests: its name, `FirstQuestId` / `LastQuestId`, `PrevQuestLineId` |
| `QuestDefinition` | one quest: journal/snapshot fields, `NextQuestId` (the chain successor), its `Goals` |
| `QuestGoalDefinition` | one objective: its type, its target, `RequiredCount`, the map marker |
| `CharacterQuest` / `CharacterQuestGoal` | per-player state: which quests are active/completed, and per-goal progress |

### Three levels, and "quest" means the middle one

The single most common way to misread this data is to assume our `QuestDefinition` is what a player calls a
quest. It is not — it is one step of one. The three levels line up like this:

| ours | the client calls it | a player / the wiki calls it | example |
|---|---|---|---|
| `QuestLine` | `MainQuest_c` | the quest | `[Destiny 1-5 Sidequest] Casilda` |
| `QuestDefinition` | `Quest_c`, `QuestIIR_c` | a numbered step | `The Scavenger` |
| `QuestGoalDefinition` | `TalkToCharacterQuestGoal`, `GetItemQuestGoal`, … | an objective | `Kill the Scavenger` |

**Our names for the bottom two are the client's own**, which is why they stay: `QuestDefinition` is its
`Quest_c` and `QuestGoalDefinition` is its `*QuestGoal` family, so the DB tables and the wire types
(`QuestIIR_c`, `QuestGoalIIR_c`) read as one vocabulary. Renaming a "quest" to a "step" or an "objective" to
chase the wiki's wording would break that correspondence — don't.

The one name that is ours rather than the client's is `QuestLine`; retail calls that concept a MainQuest.
Both names are in the tree on purpose: the wire type keeps the client's name (`MainQuestUpdateIIR`,
`MainQuestUpdateCodec`) and the table keeps the descriptive one, because "MainQuest" reads in English as *the
main storyline* while the table also holds every zone side-chain. The two are the same thing, and the proof is
in what we already ship — `MainQuestUpdateCodec.Build` is handed `QuestLineId` as the field the client reads as
the MainQuest id, byte-exact against captures.

**This matters when joining against outside data.** A community source keyed on the player-facing name matches
our `QuestLine.Name`, not `QuestDefinition.Name`; joining on the latter compares a chain name against a step name
and finds almost nothing — see [`../rdb/quest-steps-wiki.md`](../rdb/quest-steps-wiki.md).

A quest completes when every goal reaches its `RequiredCount`; completing a stage supersedes it with
`NextQuestId`. `QuestProgressionService` owns all of that, and every trigger funnels through its one `Advance`.

### Two tiers, and the second one is a last resort

A quest is data — `QuestGoalDefinition` rows the generic engine walks. That is the default and covers
kill/collect/talk/escort chains outright, which is what keeps the quest count (5,048) from becoming a code count.
The only other tier is bespoke C# for an emulation-gap set piece: `TortageIntroService` — the Kalanthes
create-cutscene walk-up, and Casilda's invisible chain-wall and captive/freed poses. Do not grow it per quest;
a new quest that needs code is a signal that a goal type or a column is missing from the data engine.

**There is no script tier, and there cannot be one from the shipped client.** The client ships RDB `LuaArchive`
(1010223) scripts — `player:HasTag(n)` conditions, `AddTag` / `SolveGoal` effects — but a VM for them cannot know
which one retail ran, because of properties of the data:

* the scripts are shipped, but nothing says which script belongs to which node. All 195 RDB types were
  inventoried and there is no conversation/quest/knubot definition type — the tree was server-authoritative and
  never shipped ([`../rdb/rdb-extraction.md`](../rdb/rdb-extraction.md)).
* the quest catalog's own script pointers are empty: `MainQuest.condition_script_id` and
  `Quest.start_scry_script_id` are the only two catalog fields never emitted on any row
  ([`../rdb/quest-catalog-1000104.md`](../rdb/quest-catalog-1000104.md)).
* ~59% of the 1,992 scripts are a one-line `player:AddTag(n)`; the rest are shop upsells, PvP-saga and event cruft.

Branching is structured columns instead — `ConversationNode.ConditionQuestId` + `ConditionQuestState`, which express the three gates the Casilda scripts
actually used — plus the capture-derived conversation graph. The `CharacterTag` store exists because the tag
mechanism itself is real.

## Goal types and what fires them

`QuestGoalType` selects which server event matches a goal; the wire output is identical for all of them.

| type | fired by | matched on |
|---|---|---|
| `Kill` | `CombatService` on an NPC death | the target template or creature category, `TargetName` as fallback |
| `LootFromNpc` | `LootService` when an item leaves a corpse bag | the bag's source NPC (template, name as fallback) and the item id |
| `TalkToNpc` | `ConversationService` on the NPC greeting | the target template, `TargetName` as fallback. Solves the goal (jumps to required) rather than +1, so a "deliver N to X" hand-in completes in one talk |
| `Escort` | the `UseObject` handler, on the object that plays the escortee's farewell | `TrailingRefId` — the escortee's template, resolved from `ConversationNode.TriggerWorldObjectId`, see below |
| `ReachArea` | the move handler, per accepted move; the pinned NPC's dialogue for a pin an NPC stands on | the goal's region if it has one, else a 40-unit radius around its map marker |
| `CollectItem` | any item reaching the inventory | `TrailingRefId == item template id` |
| `UseItem` | `UseInventoryItem`, on the right-click that applies the item's own effect | `TrailingRefId == item template id` |
| `UseWorldObject` | the `UseDynel` handler, on any phase of a world-object use (only the begin phase says "It is locked") | `TargetWorldObjectId == the used object`, plus `QuestItemId` held if it names one |
| `SelectNpc` | the `LookAtIIR` handler, when the player targets an NPC (no greeting or range involved) | the target template, `TargetName` as fallback. Typed from the client's find kind (`QuestGoalKind.FindNpc`, tag 8): "The Doomed Prisoners" (12943) ticks each prisoner on its select |
| `DestroyObject` | `DestructibleService`, when a swing takes a destructible world object's health to zero | `TrailingRefId == the broken object's WorldObject.DisplayId` — the kind, not one placement. Typed from the client's destroy kind (`QuestGoalKind.DestroyObject`, tag 25) by `QuestGoalWiring.TypeDestroyGoalsFromKind` |

**`UseItem` is not `CollectItem` with a different name.** A collect is satisfied by holding the item; a use, by
consuming it. The one shipped `Use` goal — *"Use the Vial to Capture
Gas"* (11252, item 4349109 `Po-Sha Potency Vial`) — is an item the quest giver hands over, so counting its
arrival would complete the objective before the player did anything. `UntypedByArrival` in the importer excludes
the kind from the arrival rule for exactly that reason; this is the trigger on the other side of that exclusion.

### The goal carries its own kind tag

`QuestGoalDefinition.Separator` is the goal's verb. It is the client's own statement of what the objective asks
for, as opposed to `GoalType`, which is our server-trigger wiring. It is decoded against the goals whose semantics
were independently established from captures, and each value is confirmed against a second, independent source —
the goal's own objective text. `--report ldb-quest-text` prints the two side by side for all 168 goals; the "verbs" column below is
that text's leading verb, counted:

| `Separator` | kind | goals | verbs in the text | evidence |
|---:|---|---:|---|---|
| `5` | `Craft` | 9 | make (9/9) | *"Make Visionwine"*, *"Make Ale of Auspice"* (quests 13141/13143/13145) |
| `9` | `RegionScoped` | 3 | enter, overcome, locate | goal 1448 → `Trappers Haven`; only 1 of the 3 is a reach |
| `10` | `Use` | 1 | use | *"Use the Vial to Capture Gas"* (11252) |
| `12` | `Kill` | 102 | kill, beat, cleanse, destroy, slaughter | Saddur, Scavenger Tuut (targets are `npc_template` / monster-category refs) |
| `20` | `Deliver` | 13 | deliver, give, bring | goal 3497 — *"Deliver 3 stone bricks to Turach"* |
| `22` | `Generic` | 60 | ~19 different verbs | the catch-all; carries a map pin but no single semantics |
| `23` | `Collect` | 44 | get, collect, gather, recover, remove, search, steal | goal 3495, and every large count (*Poisonous Gland* ×20, *Shadeleaf* ×10, a ×50) |
| `24` | `Investigate` | 1 | investigate | *"Investigate the Ancient Gateway"* (8278) |
| `25` | `DestroyObject` | 9 | destroy | *"Destroy Bowl of Set"* (×7 in quest 13473), *"Destroy the Wolves' Saddles"* (count 2) |

**There is no kind `0`.** The wire sends `0` in neither source — across all 158 snapshot goals and all 111
full-update goals the tag takes only the values above — so a `0` on a row is an un-harvested default (a full-update
path that does not lift the tag), not a kind.

The clincher that it describes the verb and not the target: quest 12371's two goals reference the *same*
item id with the *same* count and still differ — `23` for "collect 3 quarry bricks", `20` for "deliver 3 to
Turach". Values seen in the corpus only; the gaps are unmapped rather than absent. The enum is `QuestGoalKind`.

Reading a kind off the target reference instead of the verb gets three of them wrong:

- `5` is not *"acquire one named item"* (the item names *Visionwine*, *Musewater* suggest it); the verb is Make, so
  these are crafting objectives.
- `9` is not *"reach a named region"*. Two of its three goals are not reaches (*"Overcome the Emperor's Manifested
  Nightmares"*, *"Locate the Red-Hand Leader"*), so the region scopes the objective as often as it is one.
- `22` is not *"reach a point"*. Its 52 goals span ~19 verbs including vanquish, talk, escort and kill — the marker
  is real, the "reach" is not. It is the generic kind.

### A goal's target is a TYPED LDB reference

`TrailingCategory` says what kind of thing `TrailingRefId` points at — the client's own category table names them
(see [`../rdb/ldb-string-index.md`](../rdb/ldb-string-index.md)):

| category | `TrailingRefId` is | goals |
|---|---|---:|
| `50200` `item.name` | an item template id | 353 |
| `51000` `npc_template.name` | an NPC template id | 85 |
| `51100` `categorytree.description` | a creature category (`KillCategoryMembers`) | 21 |
| `51200` `bounded_areas.bounded_area` | a region name id | 36 |

All 495 resolve in the LDB. That reference is the target, so `TargetName` is mostly a label: kill goals match on the template
id or on the creature category, and only fall back to the name.

### Every goal type matches on a template first

`QuestGoalDefinition.TargetTemplateId` is the id half of the target, resolved at import
(`QuestGoalWiring.ResolveGoalTargetTemplates`) so that the talk and loot paths match the way the kill path does.
A display name is ambiguous in the world — `Saddur` is two templates and `Halen van Dummy` is 38. A quest-gate map
keyed on the string would stamp `GateQuestIds` + `NoRespawn` from the Tortage Island Saddur (9500) onto the Stygian
Galley Saddur (2993) too, hiding an NPC on the intro playfield from every player not carrying a Tortage Island quest
they cannot have yet.

Three sources, strongest first:

| # | source | goals |
|---|---|---:|
| 1 | the goal's own `51000` reference — the client states the template | 6 |
| 2 | `TargetName` matching exactly one `NpcTemplates` row | 271 |
| 3 | `TargetName` + the goal's own `MapId`, when several rows carry the name | 1 |

Rule 3 is the interesting one. `MapId` cannot be a general match key — it is a marker pin and is NULL on 809
of the 864 goals that name a target — but where it *is* set it separates same-named templates cleanly, because
they stand on different maps. Goal 7134 *"Find the gate key"* names `Saddur`, carries no reference, and both
Saddurs are candidates until its `MapId` 4010 picks the Tortage Island one. Its sibling goal 3490 resolves to the
same template by rule 1, which is the cross-check that the map reading is right.

Nothing is guessed: an ambiguity the three rules cannot settle is left NULL and reported, because a wrong template
matches the wrong creature silently while a missing one just falls back to the name. One goal is in that state —
4771 *"Talk to Alyssa"*, two Alyssas and no map on the goal to separate them.

**`TargetName` stays a key.** 586 goals keep it as their only key, because they name NPCs on maps that are not
imported and an FK cannot hold an id with no row — that
includes 18 whose own `51000` reference we can read perfectly well. It is also the only key a *"kill N of
&lt;group&gt;"* goal can use, since a group has no single template. The rule only assigns an id when the name
resolves unambiguously, so it can never narrow a group match.

The asymmetry in `QuestProgress.TargetsNpc` is the point: a goal that has a template is matched on the id alone
and never gets a second chance on the string — a name fallthrough is exactly what catches the galley Saddur.

**The `51000` half fills `TargetName` mechanically** (`RdbQuestGoalTargetImporter`), and which source it takes
from is load-bearing. `LDB[51000]` is keyed by template id, so the goal names its target twice — as an id and as a
plaintext string — and the two id spaces line up: all 1,018 `NpcTemplates` have an `LDB[51000]` entry and 991
agree exactly with the name our captures recorded. The 27 that differ are all rows captured under the shared
placeholder `Halen van Dummy`, where the LDB carries the real name.

`TargetName` is a *match key*, compared against the live entity's name — which is the captured one. So the
catalog wins wherever it exists, and the LDB fills only the templates we do not hold (18 of the 24 goals,
inert until their map is imported). Writing `Beggar` where the wire says `Halen van Dummy` would look resolved
and silently never match.

The other three categories are deliberately not written into it: an item name in a column the kill matcher reads
as an NPC name makes it hunt a mob called *Stolen Goods*; `51100` resolves to editor group names (`Watch`,
`Undeads`, `Posha's men`) matching no NPC; and `51200` is a region, whose geometry is already `RegionId`.

`--report quest-goal-targets` is the evidence path — every goal's trailing reference resolved, with the
per-category agreement rate against the catalogs the runtime actually matches against.

**The goal's own objective text is readable.** Every goal's `ObjectiveCategory` is `50304`
(`quest_goal_templates.goal_name`) with `ObjectiveRefId == GoalId`. That category is one of eleven encrypted
LDB categories, and the key is the `key=` attribute the server sends alongside the reference — stored on the goal
as `ObjectiveKey`. See [`../rdb/ldb-string-index.md`](../rdb/ldb-string-index.md) for the cipher.

So the client's own words are a source for goal wiring, alongside the kind tag and the captures. They agree:
goal 1448 is *"Enter the jungle"* (`RegionScoped`), 3490 *"Kill slavemaster Saddur"* (`Kill`), 3495 *"Get 3 stone
bricks"* (`Collect`), 3497 *"Deliver 3 stone bricks to Turach"* (`Deliver`).

### The same sentence is in plaintext, for 43× more goals

That encrypted category is the expensive copy. The client's quest catalog (RDB 1000104) carries the same
sentence as `QuestGoal.name`, in plaintext, and it is already a column on every row — `QuestGoalDefinition.Name`:

| source | goals | cost |
|---|---:|---|
| LDB `50304`, encrypted | 170 | a per-string TEA key only a capture yields, plus an `Content:RdbDir` |
| `QuestGoal.name`, plaintext → `Name` | 7,299 | none |

`RdbQuestTextImporter` reads `Name`, which types 753 goals `TalkToNpc` — 201 naming an NPC we hold, 53
of those with captured dialogue, so playable. The patterns and the reading live on `QuestObjectiveText` and
both importers share them, so the two cannot drift.

**A delivery is only typed when the sentence resolves both ends**, and the deliveries are the larger set —
*Give* 656, *Hand* 504, *Return* 385, *Deliver* 309, against *Talk* 473 / *Speak* 242 / *Report* 225. A delivery
hands an item over, so it must be gated on the player holding it; typing one `TalkToNpc` with nothing to gate
on completes the quest on a bare greeting with the goods still in the shop.

So `QuestProgress.IsDelivery` reads two shapes, because the evidence arrives two ways:

| | how the item is named |
|---|---|
| captured | `Separator` = `Deliver` + a `50200` trailing reference — the 170 goals a capture has shown |
| resolved | `TalkToNpc` + `QuestItemId` — the item read out of the goal's own sentence and written to the server-side column |

The resolved shape is why the catalog goals are reachable at all: they carry no kind tag and no reference, only
words. *"Give the Crate of Steel to Turach"* → `Items` 31055, and the goal is then gated exactly as tightly as a
captured `Deliver`. Nine qualify; five of their recipients have captured dialogue, so those are playable.
The 1,846 whose recipient or item does not resolve stay `None`.

It must be `TalkToNpc` + `QuestItemId`, never the column alone — a `LootFromNpc` goal names its item in the
same column, and gating a loot goal on already carrying the item makes it uncompletable.

The hand-over phrase must be the whole noun phrase between the verb and the closing *"to &lt;recipient&gt;"*,
matched exactly. Accepting any catalog name that merely appears in the sentence resolves 15 goals instead of 9
and about 40% are junk: *"Give the Veteran's Sword to Daorgan"*, *"…Bow to Adha"* and *"…Shield to Sian"* all
collapse onto one item named *Veteran*, and *"Give Ingots of Blue Silver to Jocund"* resolves to *Silver*.

**The two sources agree wherever both exist**, which is what makes the sentence trustworthy: across the 12
captured `Deliver` goals the phrase resolves 6 and matches the wire's item id on all 6, with zero
disagreements. The other 6 name something the catalog does not hold under that spelling (*"3 stone bricks"*,
*"the Remedy"*, *"the Letter"*), and the two *Cimmerian Furs* goals resolve to a name two items share — which
the wire separates and the rule refuses, as it refuses every ambiguous name. A goal whose wire record already
names the item is left alone: the reference is direct evidence where the sentence is inferred.

`SeedContentTests.DeliveryObjectives_AreOnlyTypedWhenTheHandInCanBeGated` holds the line.

### Kill goals name their creature; collect goals cannot name their item

A catalog-only kill goal has `TrailingRefId` 0 and no `TargetName`, so `MatchingKillGoal` can match it by
neither id nor name. Its sentence names the creature, and that name is exactly what the matcher's fallback branch
wants — it is compared against the live entity's name, which is what a *"kill N of &lt;group&gt;"* goal needs
anyway, since a group has no single template id. 45 goals qualify and 43 have live spawns.

The name must resolve to exactly one `NpcTemplates` row. That is the safety property, not politeness about
coverage: an unresolvable name would be stored and never match anything — inert dressed up as wired — and a name
several templates share does not say which creature the quest meant (three distinct *Scavenger Lackey* templates
is the known case). Measured against the 24 goals whose target the wire established, the extraction reproduces 17
strings exactly and, of those that also resolve to a template, is right 4 times and wrong none. The seven it
cannot reproduce all yield nothing rather than a guess: a **role** (*"Kill the Chief"* → Tribal Chief Rak'tunab),
a **title** the prose adds or drops (*"Kill slavemaster Saddur"* → Saddur, *"Kill Zhu-la"* → Heiromonk Zhu-La),
and one editorial rename (*"Destroy Po-Sha's Source of Corruption"* → Ravenous Fiend).

**A team shares kill goals.** `CombatService.KillCreditedTo` credits a kill to the killer and to every team member
within the range that shares its loot. In a level 80 raid capture goal 14367 (quest 19558) is met as a boss dies to a
team member's hit. No capture measures the range, or shows whether a raid's other teams are credited.

**`GatesTargetVisibility` is never set by the rule.** These are population mobs, and gating one hides every
same-named NPC from every player not on the quest and forces `NoRespawn`.

**The collect half is deliberately not wired.** The same extraction resolves 33 un-typed collect goals, and
against the 42 the wire already answers it agrees 9 times and disagrees once —
goal 5795 *"Get Wolf Pelts"*. The wire wants item 347507, which our catalog does not hold; the only item named
*Wolf Pelt* is 3206185, a different template. An item NAME belongs to several template ids across the real
game and we hold an arbitrary subset, so resolving a collect goal's item from prose points at the wrong id with
no way to tell — and a collect goal gated on an item the player can never obtain is silently uncompletable. The
wire reference is the only reliable id for an item.

### The catalog is the only source for an uncaptured goal's required amount

`RequiredCount` otherwise comes only from the wire goal record, so a goal no capture has shown sits at 0 — and the
runtime reads 0 as one (`Math.Max(RequiredCount, 1)`). 58 shipped goals are in that state, 28 of them asking for more
than one: *"Hand in 20 Yew"* would complete on the first log, with the journal showing 1/1. The sentence states it, in numerals or the words *one*..*ten*, and `QuestObjectiveText.StatedCount` reads it.

Scoped to catalog-only goals (`Separator` null) plus `RequiredCount == 0`, and that guard is what makes
writing a wire field safe: `RequiredCount` is written straight back out in the byte-exact @609 objective region.
Measured — none of the 58 rides the login snapshot, and none belongs to a quest with *any* wire goal, so no region
we build can contain one. The two goals the wire *does* carry (3495 *"Get 3 stone bricks"*, 3497 *"Deliver 3 stone
bricks to Turach"*) both say 3 and were both captured as 3, which is what makes the reading credible; the guard is
what makes it safe. `SeedContentTests.GoalsThatStateAnAmount_CarryIt` checks both halves.

### Wiring rules run in order of evidence strength

Every wiring step is bootstrap-only, so whoever types a goal first wins and the rest skip it. That makes the order in
`QuestGoalWiring.WireQuests` load-bearing rather than cosmetic:

1. **a human decided** — the `Seed*` steps: editorial calls (`GatesTargetVisibility`, the Nadini stand-in) and
   everything no source states (`QuestItemId`, chain successors)
2. **the goal's own verb** — its plaintext objective sentence, then the wire kind tag
3. **its typed reference** — *"the trailing ref is an item, so this is a gather"*
4. **its map marker** — the weakest: a pin sits on whatever the objective is *about*, which is as readily the NPC
   to talk to as the place to walk to

Getting the order wrong produces wrong triggers: a marker rule ahead of the sentence turns seven talk goals into
walk-ups and closes Casilda's escort the instant it begins; a sentence rule ahead of the Nadini override breaks her
goal, whose whole point is that she has no imported dialogue, so a greeting can never fire and only a reach can
complete it.

#### A marker can be a placeholder, which is weaker still

A reach goal's whole target is its pin, so an unset pin makes it solvable by standing in the corner of the map.
Two coordinates in the shipped data are not places: `(50, 50)` appears on nine different playfields (6110, 6120,
6121, 6122, 6130, 6212, 6310, 6311, 6312) and `(1, 1)` on three (2095, 5201, 6400). Every other repeated marker
is confined to one map — `(781, 348)` ×6 all on 3044, `(913, 718)` ×2 both on 4020 — which is what a genuinely shared
location looks like. A place cannot be on nine playfields at once.

Two goals carry one: 11446 *"Win the Battle of Blood Ravine"* (5201 @ 1/1) and 11951 *"Extinguish the Pods"* (6212
@ 50/50). Neither is a reach — both are kind `22` `Generic`, the catch-all whose 52 goals span nineteen verbs — so
the placeholder is the only thing that could type them, and both are `None`.

`QuestProgress.HasReachablePin` is the rule, and it is asked in two places: the importer's typing passes, so a
placeholder never types a reach, and `QuestProgressionService.LoadReachGoals`, so a row that gets there anyway
is not tracked. A goal carrying the client's real trigger region is exempt — the volume is the target then,
and the marker is only a map pin.

## A quest can start from a world object

Six captured quests start from the use of an object, with no dialogue: the Bloodied Spear (12409), the Intriguing
Note (19439), the List of Names (13787), the Smuggler Note (14635), the Gargoyle Torso (13748) and the Bottle on White
Sands Isle (14888). Retail acks the UseDynel and sends the
QuestLogList and the QuestFullUpdate 0.6 to 4.1 s after the use, with the full update's trailing announce byte set; an
NPC's grant leaves it 0. `QuestStartObjectCatalog` pairs each object with its quest and
`QuestProgressionService.TryStartFromObject` grants it, straight after the ack.

**Items used on an NPC.** A talk goal that names a `SpentItemId` is met by using the NPC while holding that item; where
the NPC has no dialogue no window opens (`QuestProgressionService.TryUseItemOnNpc`). An answer that grants such a quest
hands the item over right after the grant (`ConversationOptionItem`, `GiveAnswerItems`). "Experimental Cures" (17844,
17845, 17847) is the case: the Alchemical Tools give the cure and a Diseased Sailor takes it. The cure leaves the quest
bag first; the quest then closes with `QuestIIR` 3 and 4 and no `QuestGoal` (frames 22289, 23630 and 24642 of a level
19-20 necromancer capture).

**A hand-in greeting belongs to the quest it is worded for.** A captured menu was filed under whichever quest the
capturing player held, so a hand-over line can sit behind an unrelated gate and never be served. Its entry is gated on
the delivering quest and, with one delivery goal, on that goal (`ConditionGoalId`), which is when retail shows it.

## A quest pays what its own record advertised — and nothing where the record is silent

Completing a quest pays the experience and money the quest's own record states: `QuestDefinition.XpReward`
(`Quest_c` @+0x28) and `MoneyReward` (@+0x20), through `QuestRewardService.GrantCompletionRewards` - or, for a
quest with a reward window, with the answer to it (see the reward window below). Both the
objective path (`QuestProgressionService.CompleteObjective`) and the turn-in path
(`ConversationService.TryTurnInQuests`) pay at their own state flip, so a quest is paid exactly once whichever
way it completes.

**Those two fields are not a modelled payout — they are the numbers the client's journal showed the player.**
They are the `XP:` and `Money:` lines of the quest's detail pane, established in-client by driving quest 13227's
column to 5553, 0 and 7777 in turn and reading the panel back. So paying anything else would be a divergence the
player can see on the panel they took the quest from. `MoneyReward` is stored raw as the wire carries it, which
is already tin — the wallet column's own unit — so there is no conversion on this path.

The second decoded reward pair (`FieldF0`/`FieldF8`) is deliberately not paid at this quest's completion. The
journal renderer (`FUN_01617260`) reads exactly that pair as the XP/money it shows on every step that is not the
line's last, and `+0x28`/`+0x20` on the last step. The pair is the line's reward, previewed down the line and folded into the last step's own
record — which is why the two pairs sit on disjoint rows. Paying it on a mid step would pay the storyline's
reward once per stage. See [questc-region-decode.md](../re/questc-region-decode.md) § "What the FOUR lists mean".

28 quests of 5,049 carry an `XpReward` (44 carry the line pair), one of them (`13479 The Scavenger`) inside the
live Tortage chain, and `10830 Rescue Arias` at 715, whose completion ding the corpus bounds at ≥ 532. The importer's
merge refreshes all of `MoneyReward` / `XpReward` / `FieldF0` / `FieldF8` on an existing row; refreshing only some of
them leaves an older harvest's zeros in place for good. The other ~5,000 pay nothing, which is knowingly short of
retail rather than complete — the rest of this section is why no number can be put there.

### Items: what a quest grants, offers and previews

The journal record's four reward lists are decoded and built (`QuestRewardLists`, gated element-exact over the
corpus by `QuestRewardListsCorpusTests`):

| list | is | source | we |
|---|---|---|---|
| `obj1` | this quest's granted items | harvested (`QuestRewardOptions`, `Optional = false`) from the record or the offer | listed in the reward window, granted with its answer |
| `obj2` | this quest's choose-one | harvested (`Optional = true`) from the record or the offer | listed in the reward window, the picked one granted |
| `obj3` | the line's granted items | the client catalog (`QuestLineRewards`) | preview in the journal on every non-last step |
| `obj4` | the line's choose-one | the client catalog | preview likewise |

On a line's last step the line reward folds into the quest's own set — 574 captured last-step records carry their
line's catalog lists as `obj1`/`obj2` — so a final quest with nothing harvested grants and offers the line's lists
(`GetQuestGuaranteedRewards` / `GetQuestRewardOptions`), as the corpus observes.

**The reward window carries both of the quest's own lists.** `QuestRewardNotifyIIR`'s offer is
`[quest][granted count][granted…][option count][options…][5 trailing words]`: `obj1` then `obj2`, each element ending
in its quantity. Every quest that rewards an item opens it, including one with nothing to choose: in the 1-10
barbarian capture quests 14030, 14023 and 10360 send granted items and an empty option list, and the client answers
each with index 0. The items arrive only after that answer, granted items first and then the pick, in the burst
that ends with the confirm. So `QuestRewardService.OfferOnCompletion` sends both lists (on the turn-in path too), and
`TryGrant` grants both. The confirm's trailing block is `(0,0,0,2,0)` after every captured pick (0, 1 and 2 alike),
so it is not an echo of the index. [V1: Faolan.Tests/QuestRewardCodecTests.cs]

**A quest with a reward window pays its experience and money with the answer, not at completion.** Quest 12875's
+140 and 12261's +52 arrive with their picks (a level 10-13 barbarian capture, frames 36774 and 98739), so
`GrantCompletionRewards` pays only a quest with no item reward, and `TryGrant` pays the rest after the items: the
wallet, then the experience, then the confirm, the order 13012's claim arrives in (frames 38464-38475).

**A full backpack holds the reward until the player claims it.** The same capture fills the backpack before
quests 13012 and 12944 complete:

| step | wire | `QuestRewardService` |
|---|---|---|
| completion | the offer with trailing `(1,0,0,3,1)` instead of `(1,0,0,1,1)` | `OfferOnCompletion` asks `IEconomyOutbound.HasRoomFor` |
| each pick while full | the confirm with trailing `(1,0,0,0,1)`, no item, no money, no experience; the client warns the inventory is full and keeps the window up | `TryGrant` sends the held confirm and records nothing |
| cancel, log out or disconnect | nothing: the client parks the claim on its minimap | the reward stays owed (completed, `RewardChosenPos` null) |
| the minimap claim | c2s `RequestNextQuestPendingReward([ID32 self])` | `OfferNextPending`: the earliest completed quest with an unanswered window |
| the re-offer | the same offer, trailing `(1,0,0,1,1)` | then the exchange runs as usual |

The player retried 13012's window four times (frames 38028-38111), cancelled it, then deleted an item and clicked the
claim (38418, 38445); between the last held pick and the claim the client sends nothing about the reward, for 12944
too (64450-64686). No server message carries the "inventory full" warning either: the held confirm is the only
answer to a pick. `HasRoomFor` uses the grant's own placement rule (a stack held first, then one
free cell per item), and the reward is all or nothing: it is held whole rather than paid in part.
[V1: Faolan.Tests/QuestRewardCodecTests.cs]

**Retail never sends the player's experience in a stat update.** Measured over the whole corpus with
`--report quest-xp`: 10,016 `StatUpdateIIR` stat blocks parse cleanly, carrying 20,213 records across
33 distinct stat ids, and `CharacterStatId.Exp` is in none of them. Its only live carrier is the
level-up ding (`NewLevelIIR`, whose `[Exp, ExpCurrentLevelBase, MaxExp, …]` summary is decoded), which fires
about twenty times in 134 captures.

So no experience delta in the corpus isolates one quest. `xxx_…_play4` holds exactly one live Exp reading —
the ding at the completion of *Rescue Arias* — so any delta ending there spans the whole 334-second session
before it, kills and other quests included. The tightest completion-spanning interval anywhere in the corpus is
128 s.

**What the corpus can state is a lower bound**, and only for a quest whose completion levels the character.
The ding carries the running total *and* the threshold just crossed, so the overshoot is how far the award that
fired it carried the player past the threshold — and they were below it immediately before:

| quest | at level | award |
|---|---|---|
| 10830 *Rescue Arias* | 7 | ≥ 532 |
| 10915 *Nadini* | 6 | ≥ 13 |

More captures cannot close this — the limit is the wire, not the sample. More talk-completed quests would
add nothing, because the payout is never stated. `[V0: what a quest pays in XP and cash]`

**Which is why the silent quests stay silent.** The captured Tortage chain carries 0 in every reward slot and
retail still paid experience across it, so a rule that pays only the stated value is short of retail — but the
alternative is fitting a formula to two lower bounds and shipping it into five thousand quests. Paying nothing
is the answer that can be corrected by evidence; a guessed curve is the answer that hides the absence of it.
`QuestRewardServiceTests.CompletingAQuestThatStatesNoReward_PaysNothing` holds that line.

## Conarch Village by night

Map 1011 is the 2013 Halloween event, quests 19275 to 19298: a solo copy of Conarch Village, new each time a player comes.
`ConarchNightCatalog` holds what comes where, and `ConarchNight` runs it off the player's own quests, which it reads twice a
second. Everything is one level 41 player's single run through it. [V3: ConarchNightTests.EveryCast_GoesOutAsRetailSentIt]

- **The way in.** Bisclavret's last line in the day village fires `PlayerKnockout`. A client script plays 2.1 s after her
  window closes, and the player wakes on map 1011 at 3.6 s. 16.4 s later they carry an effect with no caster (4995351) and are
  on the first quest.
- **A stand** is a goal met by holding out rather than by arriving: 13895, 13896, 13898 and 13899. Packs of werewolves come one
  after another, each once the last of the one before is dead, and the goal is solved a moment after the last death.
  `QuestProgressionService.LoadReachGoals` leaves these goals out.
- **What opens.** The outpost's door opens with 13896 and the palisade breaks with 13898, with more werewolves behind each. The
  square's barrier opens with 19286 and is shut only while Ulfheoinn fights, so a player he kills can return.
- **An ambush** is a marker on the road that howls or screams as the player comes near and brings its werewolves once.
- **Ulfheoinn** (`ConarchNightKits`) casts Rending Strike, Slaughter and By the Light of the Moon. That last one leaves a pool
  of moonlight where the player stands. Each half second it takes 83 health from a player in it, heals Ulfheoinn by a hundredth
  if he is within 2 units, and loses a tenth of itself while a player stands in it.
- **The way home.** Quest 19289 follows his death by 1 s. Ryarm appears and casts his poison, and the player is back in the day
  village 34.7 s after the death.

The records are held to retail's bytes, and the stands, the fight's start, the moonlight and the way home are played in
`ConarchNightTests`.

Stand-ins and gaps:

- **The reach** of an ambush is 27 units [V0: the reaches in Conarch Village by night].
- **Bisclavret's wine.** Only refusing it twice was captured; every other answer leads to the same blow here.
- **Coming back.** A player who left before the end is knocked out again by talking to her
  [V0: the way back into Conarch Village by night].
- **The second scene** plays without its Play or Skip question, since the player is moved home either way.
- **Brutus** (19294) is in no capture, so that quest cannot be finished; neither can 19290, whose Jocund was never met.
- **The ground.** The client ships no heightmap or collision for 1011, so its bake is the day village's (1000).

## The voyage to the Uncharted Island

First Mate Jabari sails from Khemi to map 6823, where pirates board the ship on arrival. `UnchartedIslandCatalog` holds the
crossing and the pirates, and `PirateAmbush` runs them off the player's own quests. Everything is one level 40 player's single
voyage, frames 110079 to 116101.

- **The crossing.** "Man the sails!" ends the talk. A second later the server announces the script it ran (4620460) with a
  `ServerScriptActionCodec` action, and the player is moved. Unlike a wagoner's trip it brings no Racer buff.
  [V3: PirateAmbushTests.TheDeparture_GoesOutAsRetailSentIt]
- **The arrival** meets 12099, which puts the player on Dangerous Waters (17891). Its goal, 12100, is met by holding the ship.
- **Three waves of eight pirates** (19313) stand up on the ships to either side, 3.3 s after the player can be attacked and then
  15.4 and 15.6 s apart, whether or not the ones before are dead. Each turns on the player 3 s after it appears. They only
  swing, at a quarter of what a creature of their level hits for (`CreatureKit.SwingPercent`).
- **The ship is held** 0.5 s after the last of the 24 dies, and Dead Sea Dogs (17915) follows at once.
  [V3: PirateAmbushTests.TheShipIsHeld_OnlyOnceEveryPirateIsDead]
- **The decks.** The pirate ships and their gangplanks are placed objects, which the map's own collision leaves out.
  `--report terrain-export` adds their collision (`PropCollision`) to this one map's file, so the pirates cross on the planks.

Stand-ins and gaps:

- **One shore of nine.** The crossing's script names nine and the capture went to one, so every voyage leads there
  [V0: the other shores of the uncharted voyage].
- **The map is solo** here, which no capture confirms: a player who comes back before the ship is held is boarded again.
- **Dying.** The clock stands still while the player lies dead, and the pirates left turn on them again once they are up. The
  place they rise is the ship [V0: dying to the pirates].
- **Coming back.** Jabari offers the crossing again, on the screen he first offered it on, to anyone who has taken 17890.
- **Tahira's price.** Only her refusal of a player with too little money was captured, so 17907 cannot be finished.

## Collect goals do not care how the item arrives

A gather objective is satisfied by holding the item. The client's data says which item and how many, and
says nothing about the source — the same objective can be a mob drop, a world pickup, a vendor purchase or a
reward.

So the trigger is the grant, not the source: `GrantItemToBackpack` is the single choke point every item
passes through on its way into a player's inventory, and it calls
`QuestProgressionService.AdvanceCollectGoals`. A granted stack advances by its whole count.

Per-source wiring would have to type each goal `LootFromNpc` vs `CollectItem` by guessing from the item's name — the set mixes mob drops (*Mangy Yeti Pelt*, *Hyena Testicles*),
world pickups (*Quarry Stonebrick*) and consumables (*Pink Salt*, *Visionwine*) — and a wrong guess makes the
quest silently un-completable, which reads in-game as an engine bug.

The quest-pickup node path (a `QuestItemEffect` dynel) therefore only resolves which item to hand over
(`ResolveCollectPickupItem`) and lets the grant do the counting; advancing in both places double-counts.

A pickup hands over its own item (`WorldObject.PickupItemId`) and nothing else, and only while a collect goal wants
it. The object's message names no item, so the pairing comes from the captures: the player's UseDynel on the object
and the DispatchAddItem about three seconds later (`QuestPickupExtractor`, the `quest-pickups` module). The Tortage
market stalls give a Rolling Pin, a Roll of Leather and a Meat Cleaver (a level 1-10 barbarian capture, frames
42480-44140); handing over the first open collect goal's item instead credited *Sparkling Blue Stones* for them. A
pickup no capture used and no identical object explains gives the one item an open goal wants when exactly one is
wanted, and nothing when several are (`QuestProgressionService.PickupItemFor`).

## Which creatures drop a quest item, and how often

A `CollectItem` goal's item comes out of the bags of particular creature types: the *Sparkling Blue Stones* of
13029 (goal 4815, collect 7) from the White Sands Panther Pict Hunters, Maulers, Scouts and Shamans; the Crocodile
Skins of 14789 from the Young Saltwater Crocodiles. `NpcQuestDrops` holds each (NPC template, quest item) pair the
captures show, with its evidence, harvested by the `npc-quest-drops` importer module (`NpcKillLootExtractor` pairs each
captured LimboDeath with the bag spawned in the same burst, 0.8 units along +Z from the corpse). `--report quest-drops`
prints the table and, with `--report-arg <template>`, one template's kills in order.

Retail drops a quest item only while the looter needs it, and then on nearly every kill: over the kills between each
capture's first and last drop of an item off a creature type, 177 of 187 left a bag holding it. The one low pair is the
crocodiles' second item (3534758, 8 of 16); a bag can hold more than one copy, a slot each (two Crocodile Skins in
9 of 20 crocodile bags). Measured with `--report quest-drops` over nine retail captures covering levels 1-18.

`LootBroadcaster.DropCorpseLoot` adds them on top of the random roll: for each of the dead NPC type's pairs the killer
still needs (`QuestProgressionService.NeedsQuestItem`), the item drops with chance `Drops / Kills` as one to
`MaxPerBag` copies (`LootResolver.RollQuestDrops`, gated by `QuestDropRuleTests`). The roll's coins ride only with its
random items. A `LootFromNpc` target is the separate forced drop above it (`QuestMarkerResolver.ActiveLootGoalItemFor`),
whose bag holds the goal's item alone.

## A loot bag shows a quest item only to a looter who needs it

A bag can drop while a goal still wants its quest item and be opened after the goal is met elsewhere. Retail then
takes the item out of the window just before it opens: `LootRemoveItems` naming its slot rides in the frame of the
UseDynel ack, ahead of `NewCurrentLooter` and `DispatchOpenLootBag`. A bag that held nothing else opens empty, and
the client's loot-all on it is answered with an empty `LootRemoveItems` and the usual close and fade. Seen on a
15-17 barbarian capture: bag 0x2800 was opened (frame 33925) after *Sparkling Blue Stones* (13029, collect 7) was
satisfied out of another bag (frame 33793); bag 0x283b (frame 63532) is the same shape.

`LootService.OpenLootBag` does the same: every quest-typed item in the bag that `QuestProgressionService.NeedsQuestItem`
says the looter no longer needs (no open `LootFromNpc` goal naming it as its `QuestItemId`, no open `CollectItem` goal
naming it in its `TrailingRefId`) is discarded and removed from the window before it opens.

The three seconds are a gather. Retail answers the use with an `ObjectInteraction` record: the player kneels into
`social_item_accept_2` for 3.2 s under the `GenericSimpleDynelPickup` progress bar, and the item, the goal update and
the prop's fade follow when it ends. All 59 captured pickups send the same record, slot 24 with the same localized keys
(`BehaviorAnimations.PlayerGatherPickup`, byte-exact against frame 42486). `BehaviorService.StartPickupGather` sends it,
then grants on a timer. A second use of the object while the gather runs is ignored, a use of another object replaces
it, and the item is asked for again when the timer fires, since another pickup may have filled the goal meanwhile.

Moving cancels the gather, and the client decides that, not the server: the moment the player moves it sends the gather
back as `ObjectInteraction` phase 0x0002 beside its move. Retail answers with the abort that drops the progress bar,
which is that cancel at seq 0x0007 without its `anim_random` (`BehaviorAcks.ObjectActionCancelAbort`, byte-exact
against a 5-10 bear shaman capture, 6345 -> 6352 and 97338 -> 97343), and pays nothing. Retail also aborts a gather
itself when combat starts (a level 1-10 barbarian capture, frame 25158); that path is not built.

An item the `Items` catalog does not hold cannot be granted at all (`GrantItemToBackpack` needs the row), so
those objectives cannot complete — 51 of the 74 referenced items are uncatalogued. They ship in the RDB
but their templates are `RDBH`-encrypted with a per-item key only a capture yields, so this is a catalog-coverage
gap, not a quest bug.

**The gap is entirely capture-blocked** (`--report world-object-items`). Of the 227
distinct item templates that world objects point at and `Items` does not hold — 1,616 objects between them — all 227
are shipped by the client in RDB 1000020/1000620. So every one is the same story: the template is right there and we
hold no key, which is a dead end by construction (the key is server-assigned, random per item, and only ever arrives
on the wire).
`--report item-template <id>` says which of the two cases an id is in rather than leaving "not in DB" to be
interpreted.

**A pickup that cannot pay out does not pretend to.** A node path that ignores the grant's answer plays the entire
harvest animation for a `Spool of Thread` (quest 14014, item 778593) — fade out, *"it grows back in 14s"*, regrow —
and puts nothing in the bag. The node is marked harvested only if something actually arrived, and `GrantItemToBackpack`'s three refusals each say which they are:
a template not in `Items` (a data gap, warned), no free slot (a player condition, informational), and a delivery
that failed with a slot in hand (which should never happen). The player is told *"You cannot carry that."* rather
than watching a node dissolve for nothing.

## A goal update has three shapes, and the quest picks which one

What a goal move puts on the wire is decided by the state of the quest, not by the goal or by what triggered
it. There are five shapes across the corpus:

| the goal | what retail sends |
|---|---|
| moved, still short of its count | `QuestGoal(Progress)` |
| met, and a goal of the same phase is still open | `QuestGoal(Satisfied)` |
| met, its phase is done, and the quest still has an unfinished goal | `QuestGoal(Satisfied)`, `QuestGoal(Advanced)` |
| met, and that was the last one | `QuestGoal(Satisfied)`, `QuestIIR` 2 (active), `QuestIIR` 4 (completed) |
| met by using an item on an NPC, and that was the last one | `QuestIIR` 3, `QuestIIR` 4 (completed) |

Two things follow that are easy to get wrong in either direction.

**`Advanced` closes the goal being left behind — it does not open the next one.** It rides in the *same frame*
as that goal's own `Satisfied`; the successor's `Satisfied` lands whenever the successor is actually solved,
which in the corpus is 34 s to 8 minutes later. All ten sightings are that pair, on four quests:
12371 g3495→g3497, 10238 g1448→g3490, 12369 g7134→g3492 and 10287 g400→g7363.

**Goals that share a phase are open together, and none of them is left behind until all are met.** The three
Tortage stall props of 14020 (goals 6515, 6514 and 6499, all phase 1) each answer with a lone `Satisfied`, and the
third completes the quest and grants 14030, the walk back to the Blacksmith, in the same burst. An `Advanced` on the first one tells the client the step is over, and it switches the
other two props off. `QuestProgress.PhaseComplete` is the gate.

**One talk hands over everything the phase owes the NPC.** 14030 has three phase 1 talk goals on the Blacksmith
(6509, 6516 and 6517), one per stall item. Retail satisfies all three in one burst, each goal's `Satisfied` right
after the `DispatchRemoveItem` of its item, and then completes the quest. This is in a level 1-10 barbarian
capture, frames 46679-46830. So a talk advances every open goal of the first open goal's phase. A later phase
still waits for a talk of its own: *The Barmaid*'s second goal on Tina (7363) is phase 2. The hand-in greeting
is gated on 14030 itself. When a screen's variants could be gated on more than one active quest, the importer
prefers the quest whose goals are aimed at that NPC (`ConversationVariants.SplitConflicts`).

**A quest the NPC's own dialogue finishes is finished on the answer, not the greeting.** When one of the NPC's
dialogue branches grants a quest's successor, that quest's spoken goals on the NPC wait for the answer that grants
it (`QuestProgressionService.AdvanceTalkGoals`, `grantedHere` and `finishing`); hand-ins stay with the trade window.
A successor the player already holds or has done holds nothing back, and `CompleteAndSupersede` leaves it as it is
rather than granting it again: *The Screaming Horror* (10204) can hand out *Pieces of a Puzzle* (10205) before its
tiger is dead.
The answer then sends the goal's `Satisfied`, the completion and the successor's detail after the NPC's line and
before the answer list, where a grant goes. Five such quests in the shipped data are captured this way, in a
1-10 barbarian capture: *The Guard* (10286 g399) on Laranga's "[ACCEPT]I'll bring her your note." (frame 31385),
*The Blacksmith* (10320 g436) on Turach's "This river won't dam itself" (22562), *The Barmaid* (10287 g7363) on Tina's
"Then I'll see you tonight. (Night)" (32587), *Trainer of Rogues* (11317 g1947, 34222) and *The Red Hand Guard*
(13041 g4833, 40839). Met on the greeting, *The Barmaid* completed before the player had asked Tina about Nadini.
*The Trainer of Mages* (10928) is chained by hand to *Rescue Arias* (10830) as its rogue twin is (`QuestGoalWiring`):
xxx_mage-necromancer_login_play3 shows the same shape (10928 satisfied with its reward window at frame 2864 on the
answer at 2861, 10830's QuestFullUpdate at 2866), but in two frames, so `quest-chains` does not link it. Cramaleico
finishes it and offers its reward window on the answer that grants 10830 rather than on the greeting.
His "Do we have a deal?" screen offers "Yes." beside "You ask much from a complete
stranger."; the captures only walked the second, whose "I'll do it." reaches "The only sensible choice! ...Take this
with you" (`{resolvegoal}`, the 10830 grant). "Yes." is wired by hand to that same screen.

**A delivery goes through the NPC trade window, never through the greeting.** Every retail hand-in has the same
shape. The player picks the hand-in answer, and the NPC says its "hand it over" line ("My thanks. May I see?"
for the Blacksmith). Then the server sends `KnubotStartTrade`, and the rest of the screen waits. When the client
answers `KnubotFinishTrade`, the server takes each item with its goal's `Satisfied`, completes the quest, and
says the closing line ("This is a fine haul, my friend."). The captures hold 20 windows across 16 lines and 13
NPCs, including Turach's bricks and Tina's note. A level 1-10 barbarian capture shows the Blacksmith's whole
exchange, frames 46679-46830.

The window is built, not replayed (`KnubotStartTradeCodec`). It has one entry per open delivery goal aimed at the
NPC: the goal's ACGHash name for the item (`QuestProgress.TargetAcgHash`), the goal's count, and the quest-bag
slot that holds the item. After the entries comes the line's own parameter block under the window's fixed root
(`KnubotTradeWindows.Title`). Which line a window follows is in the captures only, so the opt-in
`conversation-trades` import module stamps it on the screen (`ConversationNode.TradeLineId`). An NPC with such a
screen keeps its delivery goals out of the greeting's talk advance, and `ConversationService.FinishTrade`
satisfies them. Retail also sends a `DispatchUpdateCash` (+0) first on FinishTrade; this server does not.

A quest the hand-in answer grants waits for the goods. The Red Hand Sergeant grants 13031 "Report back to Alyssa"
and its Jack of Ale only after `KnubotFinishTrade` takes the Sparkling Blue Stones, and so does every grant
around a captured hand-in (14 of 14). So `ConversationService` holds the answer's grant while the window is open
(`ConversationTradeGrantQuestId`) and serves it with the rest of the screen.

**A hand-in the player cannot pay is not offered.** Every capture reaches a hand-in holding the goods: Turach's
"[HAS WAGON]I've got your stonebricks." appears only after The Quarry's (12371) three stonebricks are collected,
and his "Hand them over." opens the trade window that takes them (a level 1-10 barbarian capture, frames
30809-30858). `QuestProgressionService.OwesUnpayableDelivery` says whether an open delivery goal aimed at the NPC
still waits on an earlier goal or on goods the player does not hold in full. While it does, the option leading to
the hand-in screen is left off the menu (`ConversationService.LeadsToHandIn`), and an answer that reaches the
screen anyway closes the window instead of playing the line on and granting the next quest.

**Keep hands nothing over.** `KnubotFinishTrade`'s flag word is 1 when the player pressed Keep
(`KnubotFinishTradeIIR.Kept`). Retail answers all 11 captured Keeps the same way: `DispatchAbortTrade`, the
`TradeWasAborted` feedback line, then the NPC's own refusal ("You didn't give me anything.") and the menu the
hand-in was picked from. The quest stays open and nothing is granted (a 17-18 barbarian capture, frames
19281-19284). One of the 11 sends a `DispatchSetQuestMarker` ahead of the abort. The refusal is that NPC's own line:
the captured Keeps carry a different text id for each NPC, so no generic line can stand in for it. The importer
stores a captured Keep as a node that opens with the same hand-in line as the trade node, and
`ConversationService.RefusalNodeFor` finds it. An NPC with no captured Keep re-serves the screen the hand-in was picked
from instead, inside the window that is still open: the line and the answers only, as retail sends after every Keep.
That screen's own window-open would make the client close its window, and the answer it sent next would land in no
conversation. An answer that does arrive with no conversation behind it closes the window it names, so the player is
never left locked in a dialogue.

**A `QuestIIR` means the quest changed state, so it appears only when the last goal is met.** The fourteen captured
`Progress`/`Advanced` frames carry none — an active-refresh after every objective tick is a packet retail does
not send.

The completing packet names the goal that just completed. On a single-goal quest that is also the quest's head
goal (`QuestDefinition.GoalId`); on a multi-goal quest it is not (12371 closes on 3497 while its head goal is 3495).

### The verb decides the trigger — obtaining an item is not always doing the objective

A goal's `Separator` is its verb (`QuestGoalKind`), and its trailing reference is often an item. Typing every
item-referencing goal `CollectItem` is wrong for five of those verbs, because the objective is not satisfied by
the item arriving in the backpack:

| kind | goals | why a collect is wrong |
|---|---:|---|
| `20` `Deliver` | 13 | the item is handed over — obtaining it starts the objective |
| `5` `Craft` | 9 | *"Make Visionwine"* — a bought Visionwine is not a made one |
| `25` `DestroyObject` | 9 | destroying an object does not put it in your bag, so it can only ever be wrong |
| `10` `Use` | 1 | *"Use the Vial to Capture Gas"* |
| `24` `Investigate` | 1 | typed `ReachArea` instead, below |

Each of these carries a real `TrailingRefId`, so a `CollectItem` typing would advance it the moment its item reached
the backpack — `Use the Vial to Capture Gas` most visibly, since its vial (4349109) is in the catalog.
`TypeItemGoalsFromTrailingCategory` refuses those verbs and resets a mistyped row, so they read as un-wired (visibly
stuck) rather than silently completing.

**`Investigate` is the one of the four that could be typed.** Goal 8278 *"Investigate the Ancient Gateway"*
(quest 15051) carries a real map marker (2090 @ 928/1011), so it is a reach. Retail may want an interaction
with the gateway rather than proximity; we hold no world object at that marker to interact with — map 2090's
`WorldObject` rows are all worn NPC gear — so a reach is the only trigger the data supports, and it errs toward
completing on something a player cannot do without going there. `Craft` and `Use` still have no trigger.
`DestroyObject` has one (above), and the seed's nine destroy goals are all typed - the seven "Destroy Bowl of Set"
goals of 13473 and the two wolf goals of 16183. A goal completes only where we hold a breakable object of its kind,
and these sit on maps 3034/3044/3045/6130, for which we hold no world objects at all.

### "No trigger" is a value — `QuestGoalType.None`, and `Kill` is not the default

The default (enum value `0`) is `None` — no server trigger; the goal is stored, rendered and counted and nothing
advances it. `0` means "nobody has typed this" (7,148 catalog goals have no verb, no target and no trigger), so a
default that means `Kill` makes every un-wired goal a kill goal. `Kill` is `6`. `QuestProgress.MatchingKillGoal`
also treats a template id of `0` as unknown — its caller passes `WorldEntity.NpcTemplateId`, a non-nullable `uint`
that is `0` for anything with no template — and skips `Partial` goals.

A goal is a kill goal because the client's verb says so (`Separator` = `QuestGoalKind.Kill`), which
`QuestGoalWiring.TypeKillGoalsFromKind` is what applies. All 102 are typed, and they split two ways — the verb decides,
not whether the target resolves:

| target reference | goals | matched by |
|---|---:|---|
| `51000` `npc_template.name` | 81 | `TrailingRefId` against the killed entity's template id |
| `51100` `categorytree.description` | 21 | `KillCategoryMembers`: the killed type is a member of the goal's category (*"Kill Picts in the Acheronian Ruins"*) |

A category's members are harvested, not looked up: no spawn record, stat core or quest record of the member
creatures states the category, and the names mislead. Retail sends a goal's tick just before the death record of the
creature it counts, in the same burst (`QuestKillCreditExtractor`), so each captured kill either names a member or,
between two ticks of the goal, a creature that is none: a Demonic Pict does not count for *"Picts"* (177870), nor a
Vanir Tamer for *"Vanir Guards"* (121264). `--report quest-kill-credit` prints both sides, and the opt-in
`quest-kill-categories` module stores the members. A category no capture shows a kill for has no members and its goal
cannot advance. A goal can carry a category beside a resolved target: *"Kill Black Ones"* (7668) counts the Black One
(10585) it resolves to and the Lesser Black One (10587).

The categories are also why `MatchingKillGoal` matches by id only when the goal's own typed reference is an NPC
template (category `51000`, or `0` for a hand-authored goal with no typed reference). A category id runs
246,944 .. 10,367,287 — a different id space — and comparing one to a template id is safe only until an id
collides, which is a matter of NPC coverage rather than design. `SeedContentTests
.KillGoals_AreTypedFromTheClientsOwnVerb` gates both halves.

`None` is also the honest type for a verb we cannot trigger. `Craft` (9) and `Use` (1) land there rather than
being bent into the nearest trigger that would fire early.

### Goal order is `Phase`, not `Sequence`

A goal row carries two numbers that both look like an index, and only one of them orders anything.

- **`Sequence` is a wire value** — the goal's ordinal `N`, written straight back out by `QuestObjectiveRegions`
  and byte-exact verified against captures. Five shipped quests carry `N` = 1 on every goal (14020, 16004,
  16183, 16888, 17350) because their objectives are parallel — *"collect all seven faction documents"*,
  *"kill all three"*, *"use all five stones on the standing stone"* — and retail has no order to state.
  Renumbering them 1..n to make them sortable rewrites bytes retail sent;
  `CompletedQuestJournalGenerationTests` fails on it immediately, and
  `SeedContentTests.ParallelGoalQuests_KeepTheirCapturedOrdinal` pins the five.
- **`Phase` is the play order** — `QuestGoal.phase` from the client's own quest catalog (RDB 1000104). It is also
  the only order available for the 7,147 of 7,317 goals that came from that catalog and were never on the
  wire, so carry no `Sequence` at all.

The corpus settles which is which: retail's `Advanced` hand-off is sent only on a goal that has a successor,
and in every captured multi-goal quest the goal that takes it is the lower phase. They disagree on exactly
one shipped quest — 12369 "The Acheronian Gate", where g7134 is phase 1 but `Sequence` 2 — and it is g7134 that
takes the `Advanced`. `QuestProgress.InPlayOrder` is how the runtime asks; nothing else may sort goals.

### Goals recovered from a second full-update record, and what makes one partial

`QuestGoalDefinition.Partial` marks a goal recovered from the second 50304 record of its `QuestFullUpdate` -
identity and objective text only, with no verb, target, count or marker block. It is what
`AllGoalsComplete`, `MatchingKillGoal` and `QuestObjectiveRegion.Build` skip on, so a partial goal is invisible
in-client: its quest presents as if it had one fewer objective.

No shipped goal is partial (`SeedContentTests.NoQuestGoal_IsStillPartial`). The two that were recovered this way —
both on quests granted and completed between snapshots, so no login ever held them — are typed from their own text
and the capture:

- **10287 g7363 "Ask Tina about Nadini"** — `TalkToNpc` on Tina (NpcTemplate 2805, who has captured dialogue),
  count 1. The "Talk/Speak/Report to X" rule does not cover `Ask X about Y`, because the name follows the verb
  instead of a to/with; over all 7,317 catalog goals exactly three objectives begin with "Ask", so the shape is
  unambiguous.
- **12369 g7134 "Find the gate key"** and **g3492 "Unlock the Acheronian gate"** — the key is `Acheronian Gate Key`
  (item 193186), looted by g7134 and used by g3492:
  - **g7134** = `LootFromNpc` Saddur → 193186, count 1 — the objective the capture records (Saddur dies fr11942 →
    corpse bag fr11947 → key added fr12023). Its marker `(574, 944)` lands on "Acheronian Chest" `(573.6, 946.7)`.
  - **g3492** = `UseWorldObject` on the Acheronian Gate (975369919), with the key (193186) required in hand.
    Retail's order (`Hoxxling_mage-heraldofxotli_login_gameplay`): fr12193 the player selects the gate dynel,
    fr12196 sends the use, fr12204 g3492 ticks 1/1, fr12205 the quest completes.
  - **Without the key the gate stays shut.** While an active, unfinished `UseWorldObject` goal names the object and
    the player is not holding its `QuestItemId`, the use answers "It is locked. You need the key." and skips the
    open on both phases of the click (`QuestProgressionService.IsLockedByQuest`). Opening it anyway reads as the
    objective solved while the credit never comes and the key is still in Saddur's bag. Retail opens the gate only
    in the frame that credits g3492 [V2: 1-10 barbarian capture fr17036 `object_open` + g3492 Satisfied, key
    looted fr16850].

  Markers alone cannot type these: g3492's `(524, 755)` sits ~3 u from both Saddur's spawn `(521, 757)` and the
  "Acheronian Gate" object `(523.4, 754.7)`, so the goal's own name is what settles it. And a `ReachArea` at that
  marker completes the moment the player walks up — before the key is looted, and without the gate being touched
  (seen in-client as "auto-completes on proximity").

  **"The marker is where the target is" makes a reach look right for any objective whose target is a thing you must
  interact with.** A reach is the correct type only when arriving is the objective — stage III's g3498 "Enter the
  City of Tortage" genuinely is one. Where the target is a door, a gate or a lever, the trigger is the use.

  The key is required but not consumed by the use itself: `QuestProgress.RequiredHeldItemId` is deliberately separate
  from `DeliveryItemId`, because a hand-in gives its item away and an unlock does not. The key's removal is the next
  section.

*Sources:* `xxx_mage-necromancer_login_play2_tortage_city_first-quests` fr4247/4815/4872/5488,
`Hoxxling_mage-heraldofxotli_login_gameplay2` fr4310/4367/4447/5102 and `…_login_gameplay` fr3633/3634/11942,
`xxx_mage-{demo,necromancer}_login_play*`, `loot-drag-1538` fr2843. Gated by `QuestGoalHandoffTests`.

## What takes an item out of the quest container: the goal that spends it

A quest item lands in the quest container (`0x71`) and something later removes it. In
`Hoxxling_mage-heraldofxotli_login_gameplay` the Acheronian Gate Key is removed one packet after quest 12369
completes (fr12206, slot 0), which reads two ways — the gate spent it, or the quest cleared its container as a
general rule. One capture cannot separate them; the corpus can, because the two predict different things about every
other completion (`--report quest-container`).

**"A completed quest clears its container" is refuted.** Of the 17 completions that happened while the `0x71`
container held something, 7 kept their items. The decisive pair sits in one chain in
`xxx_mage-necromancer_login_play1`:

| packet | event | container |
|---|---|---|
| 1427 | Scavenger's Key added | slot 0 |
| 1431 | **13563 *"Get the Scavenger's Key"* completes** — an acquire goal (`LootFromNpc`) | key stays |
| 1899 | **13480 *"Free Casilda"* completes** — the step that uses it | |
| 1902 | key removed | slot 0 emptied |

So the rule is: the goal that spends it takes it. An acquire goal completing changes nothing; a use, an unlock or a
hand-in does. The delivery removal is in the corpus too: in `..._play2` the slot empties at packet 5765 and quest
12371 — completing goal *"Deliver 3 stone bricks to Turach"* — completes at 5769 (`ConsumeDeliveryItems`).

The two orderings are retail's: the unlock's removal lands after its completion packets and the delivery's before.
`ConsumeRequiredItem` is called after `CompleteObjective` for exactly that reason.

Two goals name what they spend. A `UseWorldObject` goal names its key in `QuestItemId` (12369's gate goal names
193186). Any other goal that uses up an earlier goal's item names it in `QuestGoalDefinition.SpentItemId`, which the
opt-in `quest-spent-items` module harvests from the captures (`QuestSpentItemExtractor`): a quest-bag removal that
follows a goal's Satisfied within one burst and is no goal's own hand-over. *"Free Casilda"* (5745) spends the
Scavenger's Key (319224) this way: in a level 1-10 barbarian capture the goal is satisfied and 13480 completes in
packet 5746, the chain's visual changes and the key leaves the bag in 5756. A hand-in runs the other way round, each
item leaving before its own goal's Satisfied, which is how the module tells the two apart. `ConsumeRequiredItem`
takes either item when its goal reaches its count; a spent item nothing demanded is simply not taken if it is gone.

**The giver turn-in completes only a quest whose every goal is done** (`QuestProgressionService.EveryGoalComplete`),
never one whose primary goal alone is full. *"Shipwrecked V"* (12371) is full at 3 collected bricks while *"Deliver 3
stone bricks to Turach"* is still open, and completing it on the greeting would skip the hand-in that takes the bricks.

## Turn-in: the text goes out first, the state follows it

There is no separate turn-in or reward node to look for. Retail's turn-in screen *is* the in-progress
variant, and what makes it a turn-in is an inline `{resolvegoal <4CC>}` directive in its own text. So the
completion is a consequence of the line the player was just shown, and it is sent in that order:

```
KnubotOpenChatWindow
KnubotAppendText   "{camera size=5 type=1 tilt=5}…{resolvegoal BJGY}{delay 1}"
QuestGoal  5745 -> Satisfied
QuestIIR   13480 state 2 (active)
QuestJournal
QuestIIR   13480 state 4 (completed)
QuestFullUpdate    "Casilda"        ← the next stage, granted in the same burst
KnubotAnswerList                    ← ~1.2 s later, the {delay 1}
```

Two captures record this independently, on different characters and different playfields —
`Stihetfv_…_compeltefirstquest` at t=57.3 and `Blablabla_…_questcomplete` at t=373.3 — with the same record
order both times. The grant side has the same shape (`…questcomplete` t=334.5: `AppendText` →
`MainQuestUpdate` → `QuestFullUpdate`), so *text precedes state* is the rule for the whole dialogue rather
than a completion quirk.

That ordering is load-bearing, not cosmetic. `ConversationService` picks the screen variant by evaluating the
player's live quest state, so completing before serving flips the quest to `Completed` and the pick then
matches the `HasCompletedQuest` variant — handing the player the post-quest *"already done"* line instead of
the turn-in line. `TryTurnInQuests` and `AdvanceTalkGoals` therefore both run after `ServeScreen`.

**Not every quest ends at a giver.** In the same captures, 13479 (*The Scavenger*) and 13563 (*The
Scavenger's Key*) complete on the kill and the loot with no dialogue at all — goal satisfied, `QuestIIR`
2 → 4, and the next stage granted in the same burst. A quest with no successor ends the same way: over every dump, each
quest whose last goal was a kill closed within the kill's own burst, the `QuestIIR` pair three to seven packets after
the Satisfied (11607 *"Bring Down Strom"*, 14888 *"A Lonely Message"*, 12057 *"Destroying the Defilers"*). A quest that
ends at a giver has a talk goal for it. A chain stage supersedes where its goal is met; only the
talk-goal stage (13480) completes in a conversation. *Dead Men's Tools* (14020) supersedes to 14030 the same way, on its third
pickup. No wire field states a chain, so each one is seeded in `QuestGoalWiring`, and a missing seed ends the
line silently at the stage before it.

## The marker over a giver's head: silver is "not yet", never "in progress"

`DispatchSetQuestMarker` carries one state byte, and `QuestMarkerResolver` decides it.

**The enum is the client's, and it has five values.** `n3VisualDynel::SetQuestMarker` switches the byte
straight onto a particle effect, and `GamecodeClient_t::SetQuestMarker` hands it over untouched, so the wire
value *is* the effect selector:

| value | client effect | what it draws |
|---|---|---|
| `0x00` | *(none — clears the effect)* | nothing |
| `0x01` | `quest_new_inactive` | silver `!` |
| `0x02` | `quest_new_active` | gold `!` |
| `0x03` | `quest_progress_inactive` | silver `?` — exists in the client, never sent by retail |
| `0x04` | `quest_progress_active` | gold `?` |

So the axes are the client's own: `new` (`!`) vs `progress` (`?`), each `active` (bright) or `inactive` (the
greyed form the community documents as the grey `!`). `0x03` is real and unused — zero of the 34,837
resolved marker packets in the corpus carry it (`--report quest-markers`), so retail's server collapses
whatever it was meant for onto another value.
[V1: tools/ghidra/DecompileFns.java FNS=005affb0]

**The client applies no level logic of its own** — it plays the effect it is told to play. The community's
"grey means come back at a higher level", and the far-below-you quest that draws nothing, are therefore both
server choices of which byte to send, and neither is recoverable by more RE of the client.

`Blablatest_mage-necromancer-create_casilda_quest_first_stage` walks Casilda's whole chain on a fresh
character and pins four of the five states on one NPC (handle `0x315cc`):

| t | what just happened | marker |
|---|---|---|
| — | 13479 *The Scavenger* unclaimed | `0x02` gold `!` |
| 191.7 → 191.9 | `QuestFullUpdate` grants 13479 | `0x00` none |
| 213.8 | Scavenger Tuut killed; 13479 completes, 13563 granted | `0x00` |
| 223.3 | key looted; 13480 makes *talk to Casilda* the goal | `0x04` gold `?` |
| 230.1 | 13480 handed in, 12407 granted | `0x00` |

That walk reproduces on six other characters (`Blablabla_soldier-guardian_…`, `Hoxxling_…_login_gameplay`,
`Strie_rogue-assassin_login_randomActions`, `xxx_mage-demo_login_play_beach…`, `xxx_…_play1_beach…`,
`Ranochar_…_get-casilda-quest`), and across all 275 captures Casilda is `0x00` ×178 / `0x02` ×170 / `0x04` ×21
and never `0x01`.

**The marker describes the next quest this NPC can grant you — and a giver is not one quest.** Turach hands
out two, Laranga two, Cramaleico two. So the state is a fold over all of a giver's grants:

- one of theirs is held with its objective done → `0x04`, turn it in here;
- some grant is still outstanding (neither held nor completed) → `0x02` if its line has reached it, `0x01` if not;
- nothing outstanding at all → no marker. The giver is spent.

That last clause is what a carried quest hits, and it is the whole difference between Casilda and Alyssa.
Casilda grants exactly one quest, so accepting it leaves her with nothing to offer and she goes blank.
Alyssa sits on a four-step line ending in *"Report back to Alyssa"* and goes silver eight frames after
granting hers (`Hoxxling_…_login_gameplay2`: grant at frame 9603, `0x01` at frame 9611). Both are "carrying
the giver's quest"; the marker differs because what is *left to grant* differs.

Another archetype's Destiny step is never outstanding. Nadini grants all four *Awakening I* trainer quests (10928
mage, 10998 warrior, 11317 rogue, 11369 priest) and her dialogue branches on the race and then the archetype (the
player gates on `ConversationEdge`, [knubot-conversation-packets.md](knubot-conversation-packets.md)), so each
character can reach only one of them. Retail clears her marker the instant a rogue takes 11317, with the other three untaken (a level
1-10 barbarian capture: `0x04` at frame 33048, 11317 granted at 33502, `0x00` from 33517 on). The quest rows carry no
class, so `QuestMarkerResolver` reads the archetype off the line's catalog name (*[Destiny Rogue 5-9] The Awakening
I*; the catalog says *Warrior* for the Soldier archetype) and skips a step whose archetype is not the player's.

**Silver is therefore not simply "your level is too low"**, which is how the community documents the grey
`!`, nor simply "the chain has not reached them". Alyssa goes gold → silver within 58 seconds, and a
level cannot drop.

**Measured over the whole corpus, silver is mostly not about what the NPC grants at all**
(`--report quest-markers`, 34,837 resolved marker packets, each scored against the player's journal *as of
that packet* rather than at the end of the capture):

| of the packets carrying… | grants a quest at all | grants one untouched | a goal of an untouched quest targets it | no quest relation |
|---|---|---|---|---|
| `0x01` silver `!` (456) | 31% | 26% | 85% | 15% |
| `0x02` gold `!` (582) | 68% | 68% | 55% | 20% |
| `0x04` gold `?` (189) | 97% | 85% | 96% | 1% |

Gold `!` is the giver fold — 68% of it sits on a grant the player has neither taken nor finished, and zero of it on
a grant they already hold. Silver's defining relation is the other one: *a goal of a quest the player has not
touched will send them here*. 38 of the 62 NPC templates retail ever lit grant nothing at all — Ninus (silver ×134),
Skeggi (×48), Junia (×48) and Donus (×17) all grant nothing and are each targeted by untouched quests — so a
giver-only model sends `0x00` for every one of them.

**The condition that separates them is the quest line, not the quest.** Casilda looks like a counterexample — 13480
targets her and is untouched while she is dark 178 times — until the relation is taken one level up: 13480 sits in
line 1054, the line the player is already on. Measured over every marker packet:

> **Silver requires an untouched line.** Of the 257 packets about an NPC whose every quest line the player had
> already started, 0 carried silver — 229 dark, 27 gold `?` (the actionable ones), 1 gold `!`. And 85% of
> all silver sits on an NPC in a line the player has *not* begun.

So the grey `!` means *"a chain you have not begun runs through here"*, and once you are on that chain the
NPC goes dark until it is actually your turn to act on them (`0x04`). That reconciles the two NPCs: Turach stays silver because lines 222 (*[NPE] The Legendary Turach*) and 1305 (*Cimmerian Blue
Steel*) pass through him and the player never started either — not because of an unharvested grant — while
Casilda's only line is one the player is on.

**The other gate is level, and it is two-sided.** With the completed-quest archive folded in (the login
snapshot's own region — the live `QuestIIR` traffic is *one packet* in the level-80 captures, so without it
every quest they ever finished reads as "never taken"), every marker packet whose viewer level is known and
whose NPC has an untouched quest of known level falls in a narrow band:

| delta (player − quest) | lit / total | captures |
|---|---|---|
| −76 / −75 / −57 | 0 / 243 | 40 / 4 / 1 |
| −7 | 0 / 10 | 2 |
| −2 … +1 | 299 / 382 | 40 / 3 / 18 / 3 |
| +56 | 0 / 127 | 8 |
| +57 / +75 | 0 / 37 | 8 / 1 |

So retail lights a marker only for a quest at or near the player's own level, and draws nothing both for
one far above them and one far below. Both cutoffs are bracketed, not pinned — the corpus is sparse in
delta and the gaps either side of the band hold no observation at all:

* quest above the player: lit at −2, dark at −7 → `−7 < T ≤ −2`
* quest below the player: lit at +1, dark at +56 → `1 < T ≤ 56`

A giver's own grants take the upper cutoff too (`QuestMarkerResolver.AboveLitBand`): a quest more than two
levels above the player is not on offer, so it lights neither gold nor silver from the giver fold and the NPC falls
through to the chain rule. Sassan is the case: he grants *Sassan's Hut* (level 5) and *Under Your Skin* (level 10),
and retail takes him dark the instant the first is accepted, gold again only later on (a level 1-10 barbarian
capture, frames 32204 and 106208). The lower cutoff is not applied to grants: its gap is fifty levels wide.

**A grant the dialogue cannot reach yet is silver, not gold.** Retail lights Idogbe gold for "Gutting the Beasts"
(14795), then silver from the moment it is taken while "Evil Deeds of Evil Men" (14792) is still untaken, and gold again
just before granting it (a 5-10 bear shaman capture, frames 73686, 74305, 107542). His 14792 hangs off a branch gated
on holding "Traces of the Past" (10607). `QuestMarkerResolver.DialogueGatedGrants` walks the NPC's talk graph with the
runtime's own picks (the map's roots, the latest-quest gate, the unconditional fallback, and the borrowed branch for an
option a screen displays but no capture clicked there - Sancha's Tortage greeting reaches "Bloodlust" (14012) only that
way) and any grant it cannot reach
counts as outstanding but not offerable. Laranga is the same case: once "Stalkers in the Wild" (12938) is held, his
Tortage greeting offers nothing, so "Brutal Pirates" (14013) keeps him silver. A grant no root reaches under any quest
state is a harvest gap and is not counted. For a player past every state captured for the NPC, the dialogue serves a
greeting of offers alone (`ConversationService.AnyStateGreeting`, see `docs/subsystems/knubot-conversation-packets.md`),
and the walk takes that greeting as an opening too, so a giver greeting with an offer the player can take wears gold.

**Necessary, not sufficient.** Being in an untouched line only lights an NPC 20% of the time, so level is
the second gate rather than a replacement — and neither cutoff can be narrowed further here, since picking a
number inside an unobserved gap would be inventing data. The
journal is capture-derived, so "started" is a lower bound; that biases toward calling a line *unstarted*,
which shrinks the zero-exception population rather than weakening it. And 15% of silver and 20% of gold `!`
land on NPCs with no quest relation in the shipped data at all — a harvest gap, not a rule.

### What the server sends

`QuestMarkerResolver.ChainRunsThrough` is the silver rule, consulted last — after the talk-goal `0x04` and
after the giver fold, so an NPC with a quest still on offer is answered gold as before. It applies the two
conditions above plus one exclusion:

**A kill or loot target is not a marker relation.** A marker says "there is something here for you", and a
mob the quest sends you to kill is not that. Retail agrees without exception: Saddur is `0x00` in all 76 of
his marker packets and Scavenger Tuut in all 13, both while being goal targets of the live Tortage chain.
Excluding them is a pure precision gain — over-lighting drops from 20 packets to 6 with recall unchanged.

**What ships is the observed band edge, −2…+1, and deliberately not one unit wider.** The real cutoffs are
only bracketed; choosing a number inside an unobserved gap would be inventing data, while sitting on the edge
cannot be, because it *is* the data. The cost is going dark inside the gaps rather than sending a marker retail would not.

**Its error is measured.** `--report quest-markers` scores the shipping rule
against retail (calling `LightsSilver` directly, so there is no second copy to drift):

| | retail silver | retail dark |
|---|---|---|
| full rule, viewer level known | 0 of 50 recovered | 6 lit of 22,670 (0.03%) |
| line clause alone, all packets | 278 of 347 = 80% recovered | 1,885 lit |

The full rule cannot demonstrate a positive hit, and the reason is sampling rather than the rule: every one of
the 50 silver packets whose viewer level the corpus captured sits on an NPC the quest harvest holds no
relation for. The line clause needs no viewer level, has nine times the evidence, and recovers 80%. The 6
over-lights are Battlemaster Bronwith (×4) and Cavan (×2) — both never lit by retail, and both the third gate's
business.

**The quest's `MapId` does not gate the marker.** It is the objective's marker *pin* — where the quest sends
you — not where its giver stands, and the two differ for 15 of the 28 giver quests in the shipped data:
Turach and Laranga stand on 4020 while their quests pin 4010, Alyssa on 4020 against 10800, and likewise Caor,
Oracle Vateesa, Hadrathus, Kaen, Cadarn, Borcha, Tanner Chael, Serving Wench, Arias and Valkyrie Hylda. The
captures show retail marking those NPCs, so gating on it suppresses markers that should be sent. Stopping a
same-named NPC world-wide from wearing the marker (`Halen van Dummy` is the internal name of 27 unrelated templates)
is the template-keyed lookup's job.

Gated by `QuestMarkerStateTests`; the line-not-reached half by `QuestMarkerLineTests`.

## The Completed tab's body text is LDB slot 50303, and retail left half of it unwritten

The Completed tab renders a *Region → Area → quest* tree, and each completed quest carries exactly two
strings — the pair the completed-quest journal region ships (`CompletedQuestJournalRegionCodec`):

| record | category | slot | what it is |
|---|---|---|---|
| `rec[0]` | 50301 | `Title` | the quest name — *"The Scavenger"* |
| `rec[1]` | 50303 | `ListSubLine` | the past-tense retrospective shown under it |

The 50303 text is written specifically as completed-tab prose and reads nothing like the active-quest
description: 50302 `Summary` is present tense (*"I must take the key from the scavenger I fought…"*) while 50303
is past tense (*"As my journey started on the beach of Tortage, I met the enslaved woman Casilda. I freed her
from her chains and captor, and escorted her to the city of Tortage."*).

**A completed quest showing only its title is very often correct, not a bug.** Of the 1,974 quests
carrying a 50303 slot, 1,064 (54%) are unfilled developer placeholders in the client's own LDB:

| value | quests |
|---|---|
| `<write the task solved text here>` | 1,021 |
| `<write the mission solved text here>` | 35 |
| `<write the task description here>` | 5 |
| real prose | 910 |

The Casilda destiny chain is a clean illustration, and the reason this reads as a server bug when it is not:
its three intermediate steps — 13479 *The Scavenger*, 13563 *The Scavenger's Key*, 13480 *Freeing the Captured*
— are all placeholders, while the stage that concludes the chain, 12407 *Casilda*, has the real paragraph
quoted above. So the tab looks empty for exactly as long as the player is inside the chain.

**Our bytes are retail's.** Dumped from `Hakotep_hox_login_gameplay0` frame 76 and rebuilt from the database,
both records match key-for-key on all three quests, and `CompletedQuestJournalGenerationTests
.CapturedRegions_RebuildFromTheDatabase_ByteExact` holds that over the whole corpus. The remoteformat `key` is
not a request token either: it appears only in the four s2c snapshot packets of that session and is never
sent back, so the client resolves 50301/50303 locally out of its own LDB. There is no reply for the server to
owe.

`--report ldb-quest-text <questId>` prints every slot for a quest, which is how to settle "should there be text
here" before treating a blank as a defect.

## Dropping a quest sends three packets, and the third is not a second grammar

Retail answers a `QuestIIR` (DeleteQuest) with the record echoed back byte for byte, and then a
`MainQuestUpdateIIR` (0x504B7924) refreshing the J-panel. That third packet is much shorter than a full list, and the
word after the marker reads 2 where every full list reads 1, which looks like a kind discriminator.

**It is the ordinary record with `Operation = Remove` and nothing in it.** Two independent lines settle that:

- **The client's reader has no branch on that word.** `FUN_00918560` reads three scalars (`operation`, `areaId`,
  `trackedQuestId`), a `count`, that many `[ordinal][questId]` pairs, the title string and the trailers —
  unconditionally. There is no second path for it to take, so there cannot be a second grammar; the leading word is the operation,
  2 on every captured empty list.
- **There are six samples.** `--report iir-bodies --report-arg MainQuestUpdate` groups every captured
  body of an IIR type by shape; the Remove form appears 6 times across 5 captures, byte-identical but for the
  handle and the line id:

  ```
  504b7924 0000c350 <handle> 01 00000002 <lineId> + 24 zero bytes      (45 bytes)
  ```

  which is exactly what the codec writes for `Remove`: operation(4) + line(4) + tracked `0`(4) + count `0`(4) +
  empty title string(2) + three zero trailers(12) + `leavingMissionArea`(2). Byte-exact in `QuestTests`.

**Sent only when the dropped quest was the last active one in its line.** All six captured Removes name a line
whose section is going away — two are the deletes, the rest a zone change out of the area — so "the line still has
quests" is a case the corpus does not cover. Guessing there risks hiding entries that should still show, which is
worse than a stale panel; the journal is correct on the next login either way.

## ReachArea: the marker is a pin, the region is the trigger

A `ReachArea` goal carries a map marker, and the marker is what the client draws — not what retail triggers on.
Where the goal has a `51200` reference the real volume is recoverable and imported as a `MapRegion`
(see [`../rdb/bounded-areas-1000053.md`](../rdb/bounded-areas-1000053.md)); the runtime then tests that polygon
prism. Goals without one keep the 40-unit marker radius.

Worked example — the beach starter, quest 10238 goal 1448: `TrailingRefId 180` → `LDB[51200][180]` =
`"Trappers Haven"` → a 7-vertex region on Tortage Island containing the goal's own marker.

A `51200` reference does not by itself make a goal a reach objective. Goal 11712 carries one with
`RequiredCount 3`, so its region *scopes* the objective rather than being it — confirmed by its
text, *"Overcome the Emperor's Manifested Nightmares"*, which is a defeat objective inside that room.

**A pin with an NPC standing on it is that NPC, not a place.** "The City of Tortage" (12373, goal 3498) is pinned
0.5 u from Laranga, and retail never completes it by walking up: in a level 1-10 barbarian capture and a 5-10 bear
shaman capture the player stood 1-3 u from him for seconds without it firing, and it completed on the dialogue pick
that grants "The Blacksmith" (10320), its Satisfied and completion riding the grant's frame (22062-22082 and 3369).
So a goal with no region whose pin has a placed NPC within 2 u (Laranga, Varinia 0.3 u, Zefat 1.0 u; the next
nearest NPC to any pin is 4.5 u off) is not a proximity target: `QuestProgressionService.SolveMarkerGoalsOf` solves
it when that NPC's dialogue hands over a quest. While it is open the NPC wears the gold '?', as for a talk goal
(Laranga is 0x04 until the pick, 0x01 after it, in both captures). Solving it by proximity first leaves the player past the greeting
retail serves at that moment, gated on the quest still being active, so the NPC has nothing to say.

### A spot the client does not ship

Some goals are reached at a spot no client trigger volume covers, and their catalog row is not even typed
`ReachArea`, so nothing would ever solve them. The spot is retail's server-side region script, and it is measured from
the captures into `QuestReachSpots`, a short upright cylinder per goal: the height bound keeps a goal on a roof from
firing from the street or a ladder under it. `LoadReachGoals` tracks a goal with a spot whatever its type. The Awakening
I's "Climb to the Rooftops" (11179, goal 1766) is one: retail credited it as the player stepped off the ladder onto the
roof at (964.8, 178.1, 636.3), and none of the ladder's positions below it (`QuestReachSpotTests`).

### A reach goal can play a cutscene first

Some reach goals are a scene, not just a place. Reaching Paranoia's "Sneak after Arias" (11176, goal 1763) on night
Tortage does not complete the goal on the spot. Retail first asks Play or Skip, and on Play the Red Hand escort
confronts Arias on the docks and leads him away. The goal completes on the answer, Play or Skip, and Paranoia chains
to Spirited Away (11177) in the same burst. A level 1-10 barbarian capture, frames 68324-68773; the token names the
mechanism, `playorskip(44)|cutscenetrigger(2)|RogueAriasRegionScript`.

`QuestCutsceneCatalog` holds the measured scenes: the question's remoteformat and the id pair the answer echoes, the
client scry script, the actors (found live by type and the nearest placement), and the server's timeline.
`QuestCutsceneService` runs them:

- **The ask replaces the solve.** `QuestProgressionService.CheckReachGoals` hands a goal with a scene to `TryAsk`.
  The listener routes the client's `PlayOrSkipResult*` to the service, solves the goal, then starts the scene.
  A question left unanswered is asked again the next time the goal is reached, and the newest question is the one
  whose answer counts. A goal with a scene that is reached while another scene plays is solved without its scene.
- **The actors are held before the goal completes.** That completion's visibility refresh quits every NPC staged for
  Paranoia, and retail does quit the other dock guards at the answer, but keeps Arias and his escort until the scene
  is over. A held actor (`WorldEntity.InScene`) stays with a viewer who already has it, and the tick leaves it alone:
  no idle animation, aggro or walk home.
- **The timeline is retail's.** At the answer +0.25 s the camera script starts with
  `StartClientSideScryScriptWithParams` (`ScryScriptWithParamsCodec`), naming the leader and Arias by live handle.
  Then the actors' walks (MoveTask lists of path legs), turns, Arias's emote and the `ScriptMessage`s "Stop" and
  "ApproachArias" follow at the captured offsets. The client answers "Walk" when its camera has played the lines.
  That cues the formation walk away, and 18 s later the scene ends: the actors leave the player's view and go home.
  A scene whose client never sends its closing cue ends 120 s after it started.
- **The lines are the client's.** It asks for each subtitle with `PlayStockphraseAsSubtitle`, answered from
  `StockPhrases` as for the create-world intro. The request names its speaker, and the token is numbered within that
  speaker: Arias's `{stock_50}` is "Stay back", Kalanthes's is the beach speech (knubot 245 and 388, frames 68509 and
  3293). So a line is keyed by the speaker's NPC type and the token (`StockPhraseBook`), and the importer reads the
  type off the capture's spawn of the requesting handle.

The escort walking in formation behind its leader is the scene's own binding, which is why it is not a
`NpcFollowPairs` row. Stored per type, it walked every Red Hand Sentry on the docks after its neighbour and onto the
roofs. Likewise the leader's captured walk is the scene's, not a patrol: retail's leader stands on his spot until the
answer. Every record the scene sends is byte-exact against the capture (`QuestCutsceneTests`).

The Traitor's "Eavesdrop on Quesado" (11179, goal 1767) is the second scene, from the same capture, frames
73966-74413; its token is `playorskip(36)|setup(2)|UlricAndQuesado`. It differs from Arias in three ways:

- **It asks on one spot.** No client trigger volume covers it, so the spot is the server's region script, and the
  goal's 40-unit marker circle would ask from the alley below or the roof above. Retail asked 36 ms after the first
  position the player sent standing on the thatch at the ladder's foot, (970.9, 163.4, 667.5); it never asked on the
  roof 4.6 units above, from the ladder on the way down (its foot is 2.1 units across from the spot), or from the step
  off it 0.8 units up. The catalog row carries that spot as a cylinder 1.5 units across and 0.5 units up or down
  (`SceneTrigger`), which `LoadReachGoals` uses in place of the marker. A sphere would ask from the ladder, which
  passes within 3 units of the spot.
- **It has a setup.** 18 s before the question, as the player crossed from 13.1 to 12.4 units of the balcony on the
  roof, retail sent a `PreloadAssets` with its own token and id pair and started client script group 3737422; the
  client played a 7.5 s cinematic of its own. `SceneSetup` sends both once per session (`TrySetup`, on every move
  for each open reach goal).
- **The server moves nobody.** Ulric and Quesado stand on their placements; the camera script and the six subtitle
  lines (`{stock_49}`-`{stock_51}` Ulric's, `{stock_113}`-`{stock_115}` Quesado's) are the scene. As the script
  starts the server stops the player and turns them toward the alley, and 3.24 s after the client's "Leave" the
  two leave the player's view (`UlricAndQuesadoCutsceneTests`).

Visions (11186, goal 1774 "Talk to Nadini") is the third, from a level 20-21 barbarian capture, frames 86042-86308;
its token is `playorskip(30)|nadinivision(5)|NadiniFix`. A dialogue answer asks it, and the dialogue goes on around
it:

- **A dialogue answer asks it.** Picking "What do the gods whisper, prophetess?" (LDB 50001:5654) on Nadini's screen
  3331887555 does not serve the next screen. Retail starts client script group 3272998 instead, 76 ms after the pick;
  the client answers with the `ScriptMessage` "NadiniVisionsStarted", and the question goes out 76 ms after that.
  The catalog row's `SceneDialogueTrigger` names the screen, the option, the script group and that cue. The listener
  offers every `KnubotAnswer` to `QuestCutsceneService.TryStartFromDialogue` first, which takes it only while the
  quest is active; otherwise the conversation serves the answer as usual. The same option on another of her screens
  (734490884) asks nothing.
- **The answer solves nothing.** Goal 1774 is solved by the dialogue, on a later Nadini screen's `{resolvegoal}`,
  86 s after the answer, so the row sets `SolvesGoalOnAnswer` off and the scene starts straight from the answer.
- **The dialogue waits in its open window.** Retail sends no line for the pick and never closes the window. 0.091 s
  after the client's "NadiniVisionsCamDone" it sends the next screen's answers ("Strom found the medallion." /
  "Goodbye!", node 3816096916) as an AnswerList alone. `SceneResumeDialogue` serves that node through
  `ConversationService.ResumeInOpenWindow`, with no window-open and no camera shot; the service gets that one
  operation as a bound seam where `ConversationService` is registered.
- **An actor comes from its type.** Nadini is a placed actor: she is turned, handed to the client script as the
  entity parameter of the `ScriptMessage` "StartVisionsAction" (`50000:<handle>` in the message's id pair), and left
  where the scene turned her (`ReturnsActorsHome` off). Strom has no placement. `SceneSpawn` builds him from his type
  (14163) at the captured spot 5.095 s after the answer (`NpcBroadcaster.SpawnSceneActor`), sends him to the scene's
  player alone, and numbers his behaviour records from 1 as retail does for a new dynel. His BccAction 41413 and the
  `ScriptMessage` "StromInfo" naming him follow. On "NadiniVisionsStromWalk" he plays emote 167861 7.088 s later;
  `SceneQuit` quits him 0.080 s after "NadiniVisionsKillStrom".
- **The player is dismounted** (`ScenePlayerDismount`, a `StatUpdate` of Mount 0) 0.085 s after the answer, and 10.089 s
  after "NadiniVisionsCamDone" the `ScriptMessage` "StopNadinisVisionsBGM" ends the scene's music and the scene.
- **No capture holds a Skip.** A Skip, or a Play whose actor is not free, runs the row's `SkipSteps` at once: the
  dialogue's next answers and the music's stop, the two things the client is otherwise left waiting on. Both are
  inferred.

Every record but one is byte-exact against the capture (`VisionsCutsceneTests`). Strom's spawn is retail's except for
its pre-IIR block, which every NPC spawn built from columns carries as the generic scaffold; the resumed AnswerList
is the conversation's own construction.

For the King's "Replace virgin blood with Casilda's" (12564, goal 3758) is the fourth scene, on Tortage Volcano (4015):
a level 20-21 barbarian capture, frames 101208-102454, token `playorskip(28)|artifactused(3)|TheVolcanoControllScript`.
It differs from the first two in four ways:

- **It asks on a use, not a reach.** Retail asked 16 ms after echoing the use of the blood supply (world object
  2249715934), with nothing of the object's own action in between. The catalog row names the object
  (`QuestCutscene.TriggerWorldObjectId`). `BehaviorService`'s use path hands the use to
  `QuestProgressionService.TryAskUseObjectCutscene` while the goal is open, and the use then does nothing else, neither
  sending the player through the object (its row is a zone line) nor opening it. The goal's row is typed ReachArea with
  its pin on the supply, so `LoadReachGoals` skips a goal whose scene is asked on a use.
- **No script is started and no actor is named to one.** The volcano's client script group runs from zone entry. The
  server answers its eight cues (GoHide, MoveBack, AltarDance, FirstEruption, LateralRivers, UpRiver, SecondEruption,
  DownOnPlayer) and hands it Mithrelle in a `ScriptMessage` that carries her handle as an entity param ("PlayerHide",
  `SceneActorMessage`).
- **The player is an actor.** On the answer the server puts the player through a stance `Transition` (48898) and leaves
  its substate 0.53 s later, sends `StatUpdate` Mount 0 (`SceneDismount`), then `SetPos`es them on the scene's spot as
  the script switches to them ("PlayerSwitch"). From the cues on, the player is walked (MoveTask on their own handle),
  set down again and given behaviours 41413/41414, numbered from the session's command counter.
- **The volcano erupts in particles.** Fourteen `GameActionList` StartParticleEffect actions (0xCFF6,
  `StartParticleEffectActionCodec`), each a constructed action with a live instance id, carry an effect name and a
  world point in hundredths of a unit. They are replayed at retail's points, which differ between the two volleys of
  the same effects, so the region script draws them. Mithrelle leaves the player's view on SecondEruption
  (`SceneQuit`). She stays held and out of view (`WorldEntity.SceneQuit`) until the scene ends 7 s after
  DownOnPlayer, when the client's camera hands back (`VolcanoCutsceneTests`).

The volcano erupts once the scene has played to its end (`QuestCutscene.Erupts`), and keeps erupting until the player
leaves map 4015. `VolcanoEruptionService` runs it per player from the same capture, frames 102537-105701; the timings
and records are `VolcanoEruption`'s:

- **Meteors.** 1.12 s after the camera hands back, the server starts client script 0x37E444
  (`StartClientSideScryScriptWithParams`) in three phases, stopping the first two at retail's times. The third runs
  until the player leaves, and is stopped before a teleport out. The client draws the meteors and reports no hits.
- **Scorched Skin (193459) on the player.** It lands 4.287 s in and again every 14.5 s, wherever the player stands, and
  ticks four times a second apart for 5% of max health (`StatDamage`, magnitude the player's level). The tick is the
  whole update: retail sends no health `StatUpdate` during a burn (frames 102687-102804), and the client takes the
  health from the `StatDamage`. Godmode skips the damage; a death is an ordinary environmental one.
- **Burning victims.** Retail does not damage NPCs a meteor lands near. It spawns nine scripted victims in four groups
  as the player comes down the escape path, each group when the player comes within 15 units of where retail's player
  stood as it appeared. Each victim appears burning (Volcanic Burn 3800370, no caster), flees two legs, plays emote
  42026 3.25 s before its death, and dies by script with no loot or credit. Its body goes through the world tick's
  ordinary corpse sequence, faded out `WorldEntity.CorpseFadeSeconds` after the death and quit
  `WorldEntity.CorpseQuitDelaySeconds` after that, with `WorldEntity.DropsNoLoot` skipping the bag. Their
  appearance points are scripted spawn points (`NpcsModule.ScriptedSpawnPoints`): the `npcs` import takes no placement
  within 0.05 units of one for that type, so a capture of the eruption does not leave its victims standing in the world.

Every record is byte-exact against the capture (`VolcanoEruptionTests`). The 15-unit trigger radius is inferred. A
Skip, or a login on the volcano after the scene, starts no eruption, because no capture shows either.

Retail switches the meteor phases where the player stands, not by a clock. The two switches (a Stop, then the next
phase's Start 0.3-0.6 s later) come at (571.5, 302.4, 482.3) and (683.3, 287.8, 453.6), frames 103804-103814 and
104712-104729, and the last Stop at (788.7, 239.1, 441.5), frame 105701. Before the scene the same script's Stop
arrives alone, with no Start, as a player climbs past the same places: (682.8, 287.9, 455.2), (574.7, 302.2, 479.4)
and (537.8, 356.1, 417.4) in the eruption capture (frames 94675, 98523, 101179), and four times along the foot of the
path, from (683.7, 227.2, 502.5) to (736.0, 231.2, 488.4), in another capture that never ran the eruption. So the
volcano has trigger volumes that stop the script on entry and, while it erupts, start the volume's phase. The server
does not model them. It runs the phases on retail's clock from the scene's end and stops the last before the player
teleports out, which matches retail for a player who walks down at that capture's pace. The climb's lone Stops, of a
script that is not running, are not sent either. The volumes' extent is not in any
capture, only the points where one player crossed them.

"[Halloween 2013] By the Light of the Moon" (19287, goal 13908) is another, frames 102248-102553 of a level 41
barbarian capture; its token is `playorskip(27)|bossevent(13)|HalloweenConarchVillageEventController`. It starts a client
script group instead of a scry script, names Ulfheoinn to it in the `ScriptMessage`s "StartCutscene" and "EndCutscene", and
has him cast on the player as they take the wolf's shape. What follows is in
[Conarch Village by night](#conarch-village-by-night).

### A dialogue answer can play a scene

Kira's Crypt (10223) has a scene with no question. Goal 317, "Investigate the crypt", is typed ReachArea, but retail
does not solve it at the crypt. It solves it when the player answers Raboz (type 5102) "I will." on screen 15532. In
the same burst retail sends the scry event "CutHand" to Raboz, the goal's completion, the knubot close, and client
script group 1109669 (one capture on map 4565, frames f63750-f63860). The catalog row carries this as
`SceneDialogueTrigger` (NPC type, screen id, event string):

- **Reaching the crypt only arms the scene.** `TryAsk` stores the run on the session and asks nothing. The player can
  still reach the goal by the answer from any distance.
- **The answer plays it.** `ConversationService` asks `QuestProgressionService.DialogueSceneFor` whether the screen it
  serves is a scene trigger with the goal still open. If it is, the screen's close-window record is held back, and
  `PlayDialogueScene` sends the scry event (`ScryEventActionCodec`), solves the goal and starts the timeline. If the
  cast cannot be held, the close goes out and nothing plays.
- **The client's cinematic paces it.** The client answers the script group with `CinematicTransition` 1 and later 0.
  `QuestCutsceneService.OnCinematic` turns these into the cues `<cinematic enter>` and `<cinematic leave>`, ahead of the
  listener's login-time handling of the same message. That handling stays login-only. Each cue fires once and has a
  fallback (6 s after the answer, 25.6 s after the enter).
- **The demon shows from the goal, not the quest.** Glath-Gorleg (5101) and Raboz are both staged for quest 10223,
  but retail spawns the demon only after the answer. The actor's `ShowsFromGoal` flag sets
  `WorldEntity.ShowFromGoalId`, and the viewer must have the goal solved (`PlayerKnowledge.SolvedSceneGoalIds`,
  loaded by `QuestMarkerResolver` with the active quests). The gate hides the demon from aggro as well as from view.
- **The scene's steps:**
  - the crypt opens (`object_open` and the kd-tree, to the scene's player only);
  - "RabozCamera1", "RabozCamera2" and "CryptDone" are sent as `ScriptMessage`s;
  - Raboz drops to raw health 1, with no damage;
  - the demon runs out, transitions, looks at Raboz, closes on him and swings (an unarmed swing whose result block
    carries no damage);
  - on the leave cue Raboz dies by script, with no loot and no kill credit. The emote abort, the death pose and the
    death behaviour go out together, and the demon is released hostile toward the player.

Every record is byte-exact against the capture (`KirasCryptCutsceneTests`). A walk with no closing turn ends in a
bare-position step only where the row says so (`SceneWalk.EndsAtRest`). The demon's one-leg run has one, and the dock
escort's two-leg walks do not.

### Quest camera paths

The ship Naglfar's "Tug the winch on the crane" (10293, goal 406) is not a Play/Skip scene. Using the crane plays a
camera path, and the goal follows once the path has run. Two own uses and one bystander's (a level 10-13 capture,
frames 90419-90457, and a level 5-10 capture, frames 76447-76517) agree:

- **The use triggers it, not the marker.** The goal row is typed ReachArea, but in both captures the player stood
  about 14 units from its marker for 4-8 s after the grant and nothing fired until the use.
  `QuestCameraPathCatalog` owns the goal, so `LoadReachGoals` does not track it.
- **In the use's own frame**, the crane plays `PlayActionAnim "action"` and a `GameActionListIIR` starts client
  script 28395 (`questmodulelibraryclientside`) with `CameraPathName=NaglfarDropCrate;CameraPathDuration=8;`
  `MessageName=PlayCameraPath;InstantTrigger=1`, framed on the player. Everyone who sees the crane gets both.
- **The goal is a timer.** It is satisfied 8.05-8.10 s after the script starts, the path's duration. Nothing waits
  on the client: its `CinematicTransition` pair brackets the camera on its side, and the leave comes about 0.9 s
  after the goal. `BehaviorService` starts it on the use's begin phase (`TryStartCameraPath`), and
  `WorldObjectService.PlayCameraPath` sends it (`QuestCameraPathTests`).

The same script with the same path also turned up next to Captain Redrik's note (10163, goal 214). That was another
player's crane use in view: retail sends the script to bystanders, framed on the user. Redrik's hand-in is dialogue
and a trade, with no camera.

### A goal's solve can carry a scene behind it

Some goals end in a scene that neither asks Play or Skip nor holds the goal back. The goal is solved by its own
trigger (a dialogue's `{resolvegoal}`, an object's use), and in that same frame, behind the completion burst, retail
starts the scene. `QuestGoalSceneCatalog` holds the measured ones, keyed by goal, and `QuestGoalSceneService` plays
them: `QuestProgressionService` queues every satisfied goal, and the scene runs once the solving work is done, so it
follows the successor's grant and the spent item as retail's does. The steps, in retail's order:

| step | record | shipped on |
|---|---|---|
| a scry event raised on an NPC, addressed to the player | `GameActionListIIR` `SendScryEvent`, framed on the NPC (`ScryEventActionCodec`) | Thut-Shotan `Knockout` (19439/14166), the Victim of the Night `death` (19440/14168) |
| a client script on the player | `GameActionListIIR` `StartClientSideScryScript`, template-loaded | 5027510 `copy_of_halloween2014knockout` |
| a script group on the player | `ScryScriptIIR` `StartScriptGroupOnClient` | 3804489 `blessedcavecampath` ("Blood Corruption", 13666/5997) |
| the player stopped, the NPC's emote | `StopIIR`, a BCC slot-5 registration | the knockout |
| the move on, after the client's cue | `ScriptMessage "End"` from the client, then a teleport 7.4 s later | the knockout, into the Black Pyramid (Upper Floors) |

- **The event is keyed by the goal, not by the NPC.** `NpcScriptEvents` holds every event an NPC fires, and
  `ConversationService` fires those on any close of its window: Thut-Shotan's goodbye must not knock the player out.
- **Thut-Shotan's goal waits for his answer.** 14166 is a talk goal whose successor (19440) his own dialogue grants, so it
  is met on "I will not submit to this!" and not on the greeting. Its map marker points at the tavern's door in Khemi, not
  at him.
- **The key-39 word is per event, not a counter.** Every captured `Knockout` and `combat` carries 0x961, the one
  `death` 0x962.
- **A scene with an exit does not wait forever.** The cue routes to `QuestGoalSceneService.OnScript` while the
  session holds the scene; without it the player is still moved on 45 s after the start.
- **The altar goal is a use, not a reach.** "Use the Lotus on the Altar" (13666/5997) stands on its own marker, so
  the location rule typed it ReachArea and it completed on approach. `SeedBlessedCavesAltar` makes it a use of the
  "Murder Weapon" object holding the Lotus (731190), which is what retail completes it on.

A scene can also be tied to a spot rather than a solve. Walking down the Black Pyramid's first corridor while
"[Halloween 2014] Thirst of the Serpent God" (19443) is active, the player is stopped and client script
5027935 (`halloweencamerafordecap`) starts. The slave in the corridor runs for the far end, and the "XX Coin" trap
under the floor kills him with his own Decapitation (3976932). The player is then put down facing the trap, and the
server ends the script 16 s in. The scene's `Spot` and its timed `Beats` carry this:

| at | beat | record |
|---|---|---|
| 0 s | the player stopped, the script started | `StopIIR`, `GameActionListIIR` `StartClientSideScryScript` |
| 2.0 s | the slave's run, two legs as retail wrote them | `MoveTaskIIR` |
| 4.8 s | his death: the hit, the cast on him, the pose, the death behaviour; the trap's particle effect | `StatDamageIIR`, `GameActionListIIR` `CastNano`, `MoveTaskIIR`, BCC `LimboDeath`, `SimpleDynelVisualChangeIIR` |
| 5.1 s | the player put down facing the trap, where the client resumes | `StopIIR` |
| 6.8 s | the trap's effect stopped | `SimpleDynelVisualChangeIIR` |
| 16.0 s | the script stopped | `GameActionListIIR` `StopScryScript` |

- **The spot is checked on every move**, beside the reach goals (`QuestGoalSceneService.CheckSpots`). It is the
  cylinder between the player's last two positions before retail's stop. The gate is the quest being active: its
  first goal, 14171, opens with the grant and is solved long after the scene.
- **It plays once per character, and only while the slave lives.** Retail's player crossed the spot again with the
  slave dead and nothing played. We hold the "seen" set in memory, so a server restart plays it again.
- **The self-kill's hit is five times the victim's pool**, death reason 10, magnitude 33. The player's own death on
  the same trap carries the same rule: the trap is `WorldTrapService`, which kills anyone who sprints into it, and
  both deaths build their hit there ([`environmental-damage.md`](environmental-damage.md)). The slave's death has no
  killer: no experience, no kill goal. His corpse runs the ordinary fade and respawn but drops no bag, as retail's
  left none (`WorldEntity.DropsNoLoot`, the volcano victims' mark). His respawn clears it, so a later ordinary kill of
  him drops as usual.
- **A spot scene is never played on its goal's solve** (`QuestGoalSceneCatalog.For` skips it), since 14171 is solved
  much later.

An NPC's use can play a scene too: using Nephtammon on Old Tarantia's square opens no window, and retail answers
with script group 987809 (`tarantiarespondingcrowd_client`) and the message `PreacherCrowdInit` every time.
`NpcUseSceneCatalog` holds it, and `BehaviorService` plays it ahead of the talk click's begin and abort: retail answers the use
with the begin alone. All of it is gated by
`QuestGoalSceneTests` against the captured bodies.

## Wiring is bootstrap-only

The harvested goal carries the wire fields; the *server trigger* fields (`GoalType`, `TargetName`,
`TargetTemplateId`, `QuestItemId`, `NextQuestId`) are applied afterwards by the `quest-wiring` importer module, and every step there
skips a goal that is already wired. So a hand edit — or the `/admin/quests` editor in Faolan.Web — survives a
re-import, while a freshly harvested quest still bootstraps.

That editor shows a quest and all its goals on one screen, with the wiring fields editable and three things
alongside them that are *not* ours to set: the goal's kind tag (the client's own verb for the objective —
the evidence `GoalType` should follow, so a disagreement between the two is visible rather than hidden), the
name of its trigger region, and the conversations that grant the quest or gate a screen on holding it.
That last one is why it is worth showing: a quest that nothing grants is unreachable in game, and nothing about
the goal rows says so.

`TypeItemGoalsFromTrailingCategory` is the general rule rather than a per-quest seed: an unwired goal whose
trailing reference is an item, and whose kind tag is not one of the non-collect verbs above, becomes `CollectItem` (62 goals).
NPC template ids run 38–22,982 and these item refs 110,891–4,675,657, so the two id spaces do not collide.

`TypeDeliverGoalsFromRecipient` is the same shape for the 12 `Deliver` goals (kind `20`). Their recipient is
not on the row, but it *is* in the objective text — *"Deliver a Supply Crate to Croiss at the refugee camp"*,
*"Give the Letter to Sien on the Lacheish Plains"* — so they type as `TalkToNpc` at that NPC. The talk trigger
solves a goal in one interaction, so "deliver N" completes without the count being involved. (Typing them
`CollectItem` instead would be wrong: the quest would complete the moment the player picks the item up, skipping
the delivery — a silent chain bug, where inert is at least visibly stuck.)

What gates the rest is the world, and specifically per-map spawn coverage: only 2 of 12 recipients are NPCs we hold —
Turach (City of Tortage) and Croiss (Conarch Village). The other 10 stand on maps that have a `Maps` row and zero
`NpcSpawns`: Khopshef Province (3020), Kheshatta (3030), Lacheish Plains (1040), Wild
Lands of Zelata (2080), Chosain Province (6300), Gateway to Khitai (6001). So the wiring step gates on the
recipient being in `NpcTemplate` — a goal wired to an NPC that does not exist can never complete, which is no
better than inert and worse in that it looks wired. They light up on their own when those maps are imported.

Do not match those names loosely. `Amun` (quest 12766's recipient, in Khopshef) substring-matches the
unrelated `Amunarton` — a Conall's Valley quest giver, and the giver of 14615 whose own recipient is
Shabaka. A `LIKE` match reads as a hit and wires the goal to the wrong NPC on the wrong continent.

Two goals are deliberately excluded from the rule: 11880 and 11881 carry a rank precondition in their
text (*"Give Note of Recommendation to Itsing When You Have Become an Acolyte (Rank 1)"*), so a bare talk trigger
would complete them early. They need the rank gate first.

### A gated kill target is an editorial call, never a rule — and it is two calls

Some kill targets are one-time story NPCs: they are streamed only to a player holding the quest active, and they
do not respawn once killed. Saddur and Scavenger Tuut are the two, and retail solo-instances both.

**Those are two independent properties and they are two columns.** Visibility is
`GatesTargetVisibility` → `WorldEntity.GateQuestIds`, fed by `DatabaseRepository.GetQuestGatedNpcMap`; staying
dead is `TargetStaysDead` → `NpcRoute.NoRespawn`, fed by `DatabaseRepository.GetStoryKillTargets`. Both of
today's targets want both, but a quest-only target on a repeatable or retryable quest is gated and has to come
back, which one column cannot express.

They are also read differently. The visibility map deliberately reveals a gated NPC to every quest that targets it
(killing Tuut completes the only quest that reveals him, so without the widening his looted-for key would become
unobtainable); `GetStoryKillTargets` is a property of the
target and does no such widening.

A placement that no goal names is staged by the spawn row itself: `NpcSpawn.ShowWhileQuestId` streams that one spawn
only to a player holding the quest active (`ZonePopulationLoader` stamps it as the spawn's sole `GateQuestIds`
entry). Ulric and Quesado in the Noble District alley are staged for *The Traitor* (11179): a level 1-10 barbarian
capture streams them at frame 73780 while it is active, and never on the earlier night visits a few dozen units
away. Editorial, like the goal flag.

A placement with both columns set stands for a stretch of a quest line: from the start of `ShowFromQuestId` until
`ShowWhileQuestId` is completed (`WorldEntity.StageForQuests`). Casilda (11860) waits in the night Thirsty Dog from
*Blood of a Whore* (12795) through *For the King* (12564): a level 20-21 barbarian capture streams her there during both
steps (frames 88400 and 90434), and neither on the visit before the first nor on those after the second. Her own dialogue
completes the first step, so a gate on that quest alone would remove her under her open window.

An NPC a quest brings who then stays is staged by `NpcSpawn.ShowFromQuestId` instead (`WorldEntity.ShowFromQuestId`):
streamed once the player holds the quest, active or completed. Si-Khu stands in the Thirsty Dog, on the inn door's
arrival point, from *Letter to the King I* (12562) on: in the same capture Tina's `SiKhuSpawn` event spawns him as she
grants it (frame 75048), the earlier visits to the inn never stream him, and the later ones always do (77996, 86742).

Membership is set by hand, not derived from "a `Kill` goal that has a `TargetName`": `NoRespawn` caps a goal at
however many spawns exist, so a derived rule turns quest 12057 (*kill 9 Vanir Polluters*, 8 spawns in the world)
into a permanently uncompletable quest, stuck at 8/9 with nothing left alive.

The map is keyed by template, so the flag on the Tortage Island Saddur does not gate the Stygian Galley one. `SeedContentTests.EveryGatedGoal_ResolvesToATemplate` holds the line,
because an unresolved flagged goal is not a narrower gate but no gate at all — the NPC silently stops being
hidden and starts respawning, and nothing in-client distinguishes that from "gated, and you qualify".

Whether a target is a unique story NPC or a population mob is not stated anywhere in the client data we can read,
so it is a column and not a rule. `SeedContentTests.GatedKillTargets_HaveEnoughSpawnsToFinishTheGoal` asserts the
property that makes setting one safe, rather than the current membership — and it reads `TargetStaysDead`, since
that is the flag that makes the kill count a hard cap: a gated target that respawns can always be killed again.

### A goal can spring an ambush

`NpcAmbush` is the third trigger shape, after quest-gated visibility above (the NPC is there, only some players
see it) and the proximity lure (`NpcEncounter` — the NPC is there and turns into something else). An ambusher
is not in the world at all: it appears when a goal advances, beside the player, and attacks.

Decoded from `xxx_mage-necromancer_login_play2_tortage_city_first-quests`: picking up the first Quarry Stonebrick
for quest 12371 (*Get 3 stone bricks*) grants the item at t=315.6, and a Bat Demon arrives at t=318.6 — 3.6 u
from the brick, with the player already on its hate list. The trigger effects are immediate and the body
follows ~3 s later, which is why `DelaySeconds` is a column and not a detail. It is the only genuine mid-session
NPC spawn in that capture; everything else arrives in the world-entry stream.

- **Fires on the goal's first advance only.** That session picks up all three bricks and gets exactly one Bat
  Demon. Because the gate reads persisted progress, a relog does not re-arm it.
- **An ambusher gets no placement row at all.** A harvested placement of the sprung ambush (10.2 u from where retail
  spawned it) would leave a Bat Demon standing in the quarry permanently, for every player, regardless of quest
  state. See the rule below.
- **Anchored on the player**, not the interacted object: retail measures from the brick, we measure from the
  player standing at it, which is the same spot to within the interaction range and needs no object identity to
  reach the progression engine.
- **Sprung on the player.** The capture shows the Bat Demon arriving with `HateListUpdateIIR` already naming the
  player; ours spawns hostile with the player as its grudge (`LastAttackerHandle`), so the simulation's aggro pass
  engages them on its next tick whatever its sight range.

An object's opening can spring one too (`NpcAmbush.TriggerWorldObjectId`, with no goal): using the Acheronian
Ruins (4025) Strong Gate springs the demon Tapah. In the level 21-22 barbarian capture his spawn rides the gate's
use frame (41010) at (349.8, 44.6, 151.2), 18 u from the gate, with the user on his hate list a frame later (41027);
the level 20-21 capture springs him on the same spot (38257). So the row carries that fixed spot (`SpotX/Y/Z`)
instead of a distance from the player, and it fires only on a use that opens the gate from closed. The gate itself
is a transition door that stands open a long time (`WorldObject.OpeningSeconds` / `OpenSeconds`; see
teleport-changemap.md). A row has exactly one trigger (`SeedContentTests.EveryAmbush_HasExactlyOneTrigger`).

Like `NpcEncounter`, the rows are hand-authored — nothing on the wire states a trigger or a delay — and gated
by `QuestAmbushTests` and `SeedContentTests.TheStrongGate_SpawnsClosed_AndSpringsTapah`.

### A trigger-spawned type is never a world placement

Two kinds of creature are put in play by a *script* rather than by a placement, and they share one rule:

| kind | trigger | table |
|---|---|---|
| ambusher | a quest goal advances, or an object opens | `NpcAmbush` |
| encounter boss | a proximity lure swaps into it | `NpcEncounter.BossNpcTemplateId` |

A capture that caught either one caught the trigger firing, so harvesting it as a placement is the summoned-pet
failure one level over. `NpcImportOps.BuildBurstTruthSpawns` excludes both from the burst-truth set exactly as it
excludes summoned pets, and for the reason already written beside that exclusion: *a trigger spawn is not a world
placement, and a type with no `NpcSpawn` row is an established shape.* The type still survives via
`observedTypes` — that is what the trigger spawns from. `ZonePopulationLoader.EnsureZoneNpcs` skips them too, as the
second net for a database built before the rule. An ambush on a fixed spot claims only the placements on that spot
(`NpcAmbush.Covers`, within `NpcAmbush.SpotRadius`), because its type can stand elsewhere in its own right: a second
Tapah stands 70 u further into the Ruins and streams before the gate is ever used.

A position dedup is not a substitute: the encounter boss spawns on the exact spot her lure vacated, so a dedup drops
her only until a capture catches the swap a few units off. `SeedContentTests.NoTriggerSpawnedType_HasAWorldPlacement`
is the gate.

### A delivery checks that the player is carrying the goods

A hand-in advances on the talk, so without a precondition it completes by walking up to the recipient
empty-handed — wired, but never actually played. `QuestProgress.CanHandIn` gates it, and
`QuestProgressionService` supplies the count from the inventory.

The gate keys on the goal's captured data, not on our wiring: kind tag `Deliver` and a trailing reference
into `50200` `item.name` (so `TrailingRefId` is the item template id). It cannot key on `GoalType`, because a
hand-in *is* typed `TalkToNpc` — that is what triggers it — so `GoalType` cannot tell a delivery from an ordinary
talk goal. An ordinary talk (freeing Casilda) and a collect goal carrying the *same* item reference are both
correctly left ungated; only the kind tag separates the last pair.

The full count is required — "deliver 3 stone bricks" is not satisfied by carrying one — summed across slots,
since a stack can be split. A failed hand-in says so on-screen rather than silently doing nothing: the player is
on the right quest talking to the right NPC, so silence reads as a broken quest.

**And it consumes.** A completed hand-in takes the goods: `ConsumeDeliveryItems` → `TakeItemsFromInventory`,
which is the inverse of `GrantItemToBackpack` and runs off the same port. Two things it gets right that a
single full stack would hide — a stack larger than the goal asks for is decremented rather than cleared (hand
in 3 of 5 bricks and 2 stay yours), and a stack split across cells or containers is spanned, stopping the
moment the count is met. The arithmetic is the pure `InventoryTake.Plan`, gated by
`QuestTests.InventoryTake_TakesExactlyWhatIsAskedFor_AcrossSplitStacksAndContainers`.

It runs after the re-fire guard (`current >= required`), so talking to the recipient a second time cannot take
a second set. It is deliberately not backpack-only: a quest item lives in the Quest container (`0x71`), which
`RemoveItemFromBackpack` cannot reach — the same span the delivery check sums over.

The removal is in the corpus: the delivered item's slot empties just before the delivery completes (see the quest
container section above).

**What the giver hands over arrives with the quest.** A delivery whose item no other goal of the same quest has
the player fetch is carried in from the giver, so `QuestProgress.HandedOverItems` lists it and
`QuestProgressionService` grants it as the quest starts, on an accepted grant and on a supersession alike, before
the quest's `QuestFullUpdate`. That is retail's order: Laranga's *"The Barmaid"* (10287) adds 222055 *Personal
Letter* to the quest container in the same burst as the quest's full update (a level 1-10
barbarian capture, frame 31396). A delivery of something the quest itself fetches (the Quarry's bricks,
a looted head) is earned and left out, and a count the player already holds is not granted again.

An unnamed collect goal the catalog omits (Phase 0) is met the same way: its item is the giver's gift. *"Capturing the
Elements"* (15136) has one, 13855, for the Essence Trap (3849050) Ziyad hands over, and retail answers the added item
with the goal's `Satisfied` and `Advanced` (a level 36-37 barbarian capture, packets 94619-94624 and 94934).

**A quest can send the player to the same NPC twice.** *"The Barmaid"* hands Tina the letter (400), then asks her
about Nadini (7363). The talk trigger takes the first goal on that NPC that is still open
(`QuestProgress.MatchingGoals`), so the second visit reaches the second goal rather than re-matching the finished
first one.

### The escort starts after the freeing dialogue closes

The talk stage that frees the escortee completes while her window is still open, because retail completes it as
soon as the turn-in text is sent. The release waits until the window closes. That close is
`KnubotCloseChatWindow`. Retail then sends CombatMode 1 after 1.0 s, the slot-5 struggle abort and the slot-9
locomotion after 1.2 s, and the slot-5 142007 emote after 3.2 s. Her first follow MoveTask comes 5.8–6.2 s after the
close. This timing is the same in three captures: 1-5 ranger frames 2972-3083, 1-5 priest of mitra frames
3811-3919 and 1-10 barbarian frames 5859-5958. The server holds
the release on `ConversationEndAction` until the dialogue ends. Then `TortageIntroService.PlayEscorteeFreed` replays
it on that clock. An escort stage completed with no window open (a GM solve) plays it out at once.

### The escort ends at the city door, and the farewell follows the completion

Decoded from `xxx_mage-necromancer_login_play1_beach-to-enter-tortage_city` (and identical in the `mage-demo`
twin). The Tortage escort (12407, goal 3544, Casilda) does not end on a conversation or a zone change — it
ends when the player opens the city door:

| frame | dir | packet | what |
|---|---|---|---|
| 11355 | c2s | `LookAtIIR` (SelectDeselect) | the player selects the door |
| 11357 | c2s | `BehaviorControlCenterIIR` | the player acts on it — "opens" it |
| 11363 | s2c | `BehaviorControlCenterIIR` | server acks the action |
| **11365** | s2c | `QuestGoalIIR` quest `0x3077`=12407, goal `0x0DD8`=3544, 1/1 | **the escort goal completes** |
| 11365 | s2c | `QuestIIR` state `2` then `4` | Active → Completed |
| 11366 | s2c | `MainQuestUpdateIIR` | journal refresh |
| 11370 | s2c | `SetPosIIR` | Casilda is repositioned |
| **11395** | s2c | `KnubotOpenChatWindowIIR` + `DispatchSetDialogueCamera` + `KnubotAppendTextIIR` + `KnubotAnswerListIIR` | **the farewell conversation opens** |
| 11401/11413/11418 | c2s | `KnubotAnswerIIR` | the player's three picks |
| 11419 | s2c | `KnubotCloseChatWindowIIR` | she is done |

**Order matters: the quest completes before the conversation, not because of it.** The door is the trigger; the
farewell is a separate, server-initiated beat that follows.

**That is how the escort is wired.** `BehaviorService`'s `BehaviorId.UseDynel` case asks which NPCs
this object opens a server-initiated conversation for, completes their `Escort` goals, and then opens the farewell
(`ConversationService.TryOpenTriggeredConversation`) — in the capture's order.

**The use that plays the farewell does not teleport; the player uses the door again to go through.** Retail
behaves the same way: in both beach-to-city captures the door-use begin phase is followed by the escort completing
and the window opening, and then 1,200+ further packets with no playfield handoff at all. The farewell also
opens with `{hidegoodbye}`, which pins the player until it is done — teleporting mid-dialogue would strand the
window on a map the NPC is not on. It is gated on the escort being *in progress*, so it plays once and the zone
line behaves normally on every later use. Which door is data-driven, not hard-coded: the object that plays the escortee's
farewell is by definition where the escort was leading, so `ConversationNode.TriggerWorldObjectId` supplies it and
the goal needs no new column. Gated by `SeedContentTests.EscortGoal_HasAWorldObjectThatCanCompleteIt`, which
checks the escort → escortee → trigger → `WorldObject` chain still holds in the shipped data.

The conversation (Casilda, `npcname` = `<localized id="9411" category="51000">`, her template id and goal 3544's
`TrailingRefId`) reads:

```
NPC     {camera player size=5 emphasis=1}{hidegoodbye}Friend?
player  Another gate...
NPC     {camera size=3 emphasis=1}{social scout}At least this one seems to be unlocked. On the other side, the
        city awaits us. We're close enough for me to make my own way from here. … but speak with me inside the
        city, and I'm sure we can come to...some kind of arrangement. {resolvegoal NKBO}
player  I'll see you inside the city walls.
NPC     Just remember to say nothing about escaping your captors or killing any slavers. … {resolvegoal NKBO}
        {gameactiononnpc SendScryEvent EventString RunToTortage}{showgoodbye}
player  Goodbye!
NPC     We'll meet again.
```

`{hidegoodbye}` opens it (the player cannot walk away) and `{showgoodbye}` releases them;
`{gameactiononnpc SendScryEvent EventString RunToTortage}` is what sends her off. `{resolvegoal <TOKEN>}` is the
same inline directive that resolves her earlier stage (`BJGY` for 13480).

### Scry events: the string is retail's, the action is ours

`SendScryEvent` (GameAction 53241) carries a bare length-prefixed string that the playfield's script listens
for — `000E "SpawnScavenger"`, addressed to the NPC firing it, not to the player. We harvest the string into
`NpcScriptEvents(NpcTemplateId, Event)` and hang a server-side `Action` on it, exactly the way a quest goal's
`GoalType` sits beside its harvested row:

| action | what it does | shipped on |
|---|---|---|
| `None` | harvested, stored, logged when it fires — nothing happens | `AriasMageLeave`, `ProtectiveSpell`, `knubotconarchdrunk` |
| `TurnHostile` | the NPC turns on the player | Saddur `Fight`, the Werewolf's and Bisclavret's `GoToCombat` |
| `LeaveWorld` | walks to the object that opened the window; on arrival the object opens, the NPC leaves the world, and the player goes through the object after it | Casilda `RunToTortage` |
| `RevealQuestTargets` | the creatures this player's quests are waiting on enter the world | Casilda `SpawnScavenger` |
| `BringSheep` | five sheep come to follow the player | Ulfheoinn `SpawnSheep` |
| `KnockOut` | the player is knocked out and wakes in Conarch Village by night | Bisclavret `PlayerKnockout` |

**The runtime dispatches on the action, never on the string** — which is what makes a future quest's script a
seed line rather than a code change. `RunToTortage` names one quest's fiction and fits nobody else; a
`RunToKhemi` gets the same behaviour by stamping the same action. `None` is load-bearing for the same reason
`QuestGoalType.None` is: an unmapped event is visibly unmapped instead of being bent into the nearest
behaviour. `SpawnSheep` is the case that proves it — it looks like `SpawnScavenger` and is not, because
no goal gates a Sheep, so a reveal there would reveal nothing and read as wired: it has an action of its own. Gated by
`NpcScriptEventTests`.

### `SpawnScavenger` — and why the quest gate stays

`RevealQuestTargets` says when; the quest says who. That is not a simplification, it is what retail does,
measured over 13 captures:

- **7 captures fire the event**, and Scavenger Tuut's spawn follows within the same instant — usually the same
  TCP segment, and in `Strie_rogue-assassin_login_randomActions` the *same frame* (3263). Order is always quest
  full-update → `SpawnScavenger` → spawn.
- **6 captures have no event at all** and spawn him in the world-entry burst (frames 22–126). In
  `Stihetfv_…_compeltefirstquest` he arrives at frame 105 while the quest full-update is at 684 — he predates it.
  All six players held quest 13479 in their login snapshot (frames 68/61/23…).

So retail has two paths: the scry event for the live "he appears now", and the ordinary gated world-entry
stream for every session after. The second is our `GatesTargetVisibility` → `WorldEntity.GateQuestIds`, and it is
why the gate stays: deleting it in favour of a live spawn would strand the quest for any player who logs out.

**The trigger is `BehaviorId.UseDynel` (0x12) on the city door**, and it reproduces across both beach-to-city
captures — necro `fr11357 → fr11395`, demo `fr10180 → fr10213`, same action, same 60-byte body, ~35 frames ahead
of the window opening. The door is a `WorldObject`, so the trigger is stable rather than session-volatile:

| capture | door handle | spawn IIR | geometry | destination |
|---|---|---|---|---|
| necro | `0x0000106D` | `0x33A56FB0` | `object_closed` → `object_open` | "City of Tortage" |
| demo | `0x00001027` | `0x33A56FB0` | `object_closed` → `object_open` | "City of Tortage" |

Exactly one row matches: **`WorldObjects.Id 1044692756`** — map 4010, `GeometryName` `object_closed`,
`DestinationMapId` 4020. So the escort's completion trigger is *use that object*, which is also the zone line into
the city.

There are two trigger kinds, and they are complementary. Seven server-opened conversations exist across the
corpus (4 captures): the two door ones are interaction-triggered, and the other five are preceded by movement
alone.

The five are proximity to the NPC, not entry into a bounded area. Saddur's is
*"{hidegoodbye}Who stands before Saddur?"* — the beach confrontation you get by walking up to him. Only
volume-entry lives in RDB `1000053`, and [`bounded-areas-1000053.md`](../rdb/bounded-areas-1000053.md)'s own
research already established that proximity-on-NPC and volume-entry are different mechanisms. So this needs no
region geometry at all — the NPC is the target, and the only unknown was the radius.

The radius is measured, not chosen: across three independent captures Saddur's window opens at 12.9, 13.8
and 10.9 units from his spawn, so `ConversationService`'s approach radius is 15 — covering all three with slack while
staying far short of the next NPC (Casilda at 153+). `ConversationService.CheckApproach` runs beside the
`ReachArea` check on each accepted move, and latches per NPC per session
(`ApproachedConversationNpcs`): Saddur's nodes carry no quest gate, so without it the window would re-open on
every step taken near him.

The extractor imports these screens: `KnubotOpenChatWindow`/`CloseChatWindow` are exactly paired on the wire, so
the close is the instance boundary (a server-opened window cannot start on a player-initiated greeting key, and
without the boundary its packets land on whatever screen was last open), and a `ConversationEntry` whose `Trigger` is
not `Talk` marks the result.

Casilda has two server-opened conversations (`13228` is the `{hidegoodbye}Friend?` opener). Their identity is the
trigger, a column of the root `ConversationEntry`, so the two are simply two rows.

### The importer types goals from their own objective text

`--only rdb-quest-text` (RDB-backed, opt-in) decrypts each goal's objective line and types it from the client's own
words. It is a rule, not a seed:

- a `Deliver` goal (kind 20) names its recipient — *"Deliver a Supply Crate to **Croiss** at the refugee camp"*
- a talk objective in any kind names its target — *"Speak with **Kern Wolfeye**"*, *"Report to **Mei-zhu**"*

Both become `TalkToNpc` at that NPC. The name is the last `to`/`with <Name>` in the line, because the item can
contain one (*"Deliver the Head of Athyr-Bast to Hashima"*) and the person always closes the phrase.

One pass takes the wired talk goals from 6 to 21, and every one of the 168 goals is accounted for by reason:
15 typed, 83 already wired, 5 rank/level-gated, 63 not a deliver/talk shape, 2 with no name in the text.

#### Preconditions are recorded, and enforced at the trigger

Five goals state a precondition in their own text, and both shapes are captured rather than discarded:

| text | columns |
|---|---|
| *"Talk to Sharak (level 30)"* | `RequiredLevel` 30 |
| *"…to Itsing When You Have Become an Acolyte (Rank 1)"* | `RequiredRankTitle` `Acolyte`, `RequiredRank` 1 |

The goal is wired normally and the gate is enforced at the trigger, by
`QuestProgress.PreconditionMet`. That split is deliberate: refusing to wire would throw the information away and
need a re-harvest the day the gate can be evaluated.

- **Level** is checked against the character's level.
- **Faction rank cannot be evaluated** (no faction system), so it resolves to `null`
  and unknown is not met. The three rank-gated goals stay inert until `QuestProgressionService.ResolveFactionRank` can
  answer — no goal re-wired, no capture re-harvested. That method is the single seam.

Unknown must never read as met: a bare talk trigger would otherwise complete those quests EARLY, which is
silent and looks like an engine bug.

The name is extracted from the text with the precondition clause removed. *"…to Itsing When You Have Become an
Acolyte"* otherwise yields the recipient "Itsing When" — the name pattern takes up to two Capitalised words and
`When` is one, so the clause silently becomes part of the name and no NPC ever matches it.

**A name is wired even when we do not hold that NPC** (12 of the 15). It is the client's own statement of who
the goal is about, the goal is inert either way, and recording it means it works the moment its map is imported —
no second pass. The run says how many, so "wired" is never mistaken for "playable": a wired goal whose NPC is
missing, or who has no captured dialogue (1 of the 15), still cannot complete.

Names are matched exactly. `Amun` substring-matches the unrelated `Amunarton` — a different NPC on a different
continent — which reads as a hit and wires the goal to the wrong target.

### What is left is the data, not the rule

85 goals are still at the fresh-harvest default. With the objective text readable, typing them is a rule rather
than per-quest sourcing: `Talk to X` / `Speak to X` / `Speak with X` / `Report to X` → `TalkToNpc` at `X`.

Applying it wires nothing, for these reasons:

| goal | text | why not |
|---|---|---|
| 10038, 10056, 11455, 12175, 14075 | *"Report to Mei-zhu"*, *"Talk to King Conan of Aquilonia"*, … | no `NpcTemplate` — uncaptured maps (mostly Khitai) |
| 11882, 5374, 6642 | *"…When You Have Become a Thug (Rank 1)"*, *"Talk to Sharak (level 30)"* | a rank/level precondition a bare talk would skip |
| 2977 | *"Speak with Kern Wolfeye"* | the NPC exists and the maps agree, but he has no conversation nodes |
| 6351 | *"Speak to Chulainn"* | the goal's marker is Atzel's Fortress (1085); our only Chulainn is in the Castle of King Conan (2040) |

**A talk goal needs conversation data, not just an NPC.** `AdvanceTalkGoals` runs only after a greeting is
served (`TryReplayConversation` returns early when no screen matches), so an NPC with no `ConversationNode` rows
can never complete one. Any auto-typing rule must gate on both — exactly as the delivery rule gates on the recipient being in the catalog.

## Auditing a quest after import

`--report quest-audit` (`QuestAudit`, DB-only) checks every quest step for what a playable quest needs, so an import
is measured rather than played through:

| guarantee | codes | how |
|---|---|---|
| the offer can be taken | `no-grant`, `offer-unreachable`, `giver-unspawned` | a quest is reachable when a dialogue edge grants it or a reachable quest chains to it; the giver's graph is walked from the greeting a player would get |
| the offer goes once taken | `offer-shown-while-active`; `offer-shown-after-complete` (information) | the same walk with the quest held active, then completed; a grant still reachable is reported with its click path. Retail often offers a completed quest's path again (the grant never repeats), so the completed case is information: the server drops it only where a capture shows retail dropping it (`SpentOffers`) |
| the turn-in cannot come first | `turnin-same-phase`, `partly-wired` | a closing talk goal sharing a phase with a kill or collect; a quest with an untyped goal next to typed ones, which can never complete |
| every objective can fire | `unwired`, `*-target-unknown`, `*-target-unspawned`, `talk-target-no-dialogue`, `collect-no-source`, `reach-no-spot`, `use-no-object`, `map-not-imported`, `rank-gated`, `no-live-goals` | the trigger's target exists in the world the server loads |
| scenes | `has-scene` | the goal has a `QuestCutsceneCatalog` scene |

The dialogue walk is the server's own rules, called rather than copied: the greeting is chosen by
`ConversationService.EligibleRoots`, `AtCurrentGoal`, `AimedAt`, `PickByLatestQuest` and `FullestMenu`, each screen's
options are trimmed by `SpentOffers` and `BlockedOptions`, and an answer takes its branch as `PickConversationEdge`
does (a lone branch is taken whatever its gate; an option never walked out of a screen borrows its one branch from
another). The states tried before an offer are: nothing held; each quest the giver's dialogue gates on, active, active
past its first goal, or completed; and, for each route from a greeting to the grant, the state its own gates ask for.
The player's map, level, archetype, race and sex are not evaluated, which can only make the walk reach more.

`QuestAuditTests` holds a ceiling per Fail code over the shipped seed, so an import or hand edit that breaks a quest
fails the suite. Lower a ceiling when a fix lands.

### Against the captures

Whether a quest's dialogue and scenes match what retail showed needs the captures. `--report quest-conformance`
(`--captures <data-repo>/Captures`) measures that.

**Dialogue.** It replays every player-opened conversation retail served (`ConversationExtractor`) and compares each
screen with the one the server would serve at the same moment, using the same `QuestAudit.NpcGraph` walk. A greeting
is matched against the root `Opening` picks. A later screen is matched against the branch `Pick` takes for the
clicked option, starting from retail's previous screen, so one wrong screen does not spread to the rest of the
conversation.

The player's quest state at each screen is built in this order:

1. the login snapshot's active and completed journals (`SnapshotJournalReader`), oldest;
2. then every quest flip and full update the capture shows, in order;
3. the goals it saw satisfied up to that screen, so a hand-in earlier in the same conversation counts;
4. the grants earlier in the same conversation.

A held quest's `NextQuestId` predecessors count as completed. A quest held at login whose goals the capture never saw
move counts as having all its goals met, because the snapshot does not say which objectives were met before it. That
is the most permissive state, so it can only hide a finding, never invent one.

| code | meaning |
|---|---|
| `extra-offer` | we show an option that leads to a quest grant where retail did not: an accept path that should be hidden at that state |
| `missing-offer` | retail showed an option leading to a grant that we hide or lack |
| `extra-option`, `missing-option` | the same, for an option that grants nothing |
| `different-screen` | our greeting or branch says a different line |
| `greeting-not-rotating` | retail drew another of the NPC's greeting lines over the same menu, but the NPC has no `RotatingGreetings` row |
| `greeting-line-not-imported` | a rotating NPC said a line none of its greetings carries |
| `no-greeting`, `no-branch`, `parent-not-imported`, `npc-has-no-dialogue` | the screen or the NPC's dialogue is missing |

The player is read off the capture as well. The class comes from `CaptureCharacterImporter.DetectPlayedClass`; race,
sex and level come from the player's own spawn, and level-ups move the level on. The class, race and sex pick
branches the way `ConversationService.ForPlayer` does, and the level applies the offer band
(`ConversationService.OffersAboveLevel`).

Every offer difference is given a cause, from where retail's exact screen sits in our graph:

| cause | meaning |
|---|---|
| `same-screen` | we serve retail's very screen; the offer rules took the option away or left it |
| `other-greeting` | retail's screen is another of the NPC's greetings, and our greeting choice took a different one |
| `other-branch` | a branch leads to retail's screen, and our pick took a different one |
| `screen-unreachable` | retail's screen is stored, but no greeting or branch leads to it: the importer kept one branch for the option and dropped this one, because no quest gate tells them apart (the conversation import's graph check lists these as "unreachable in game") |
| `screen-not-stored` | no screen of the NPC carries retail's menu |

A `same-screen` offer difference also names the rule that hid our option (`same-screen:spent`, `:blocked`, `:level`).
`accept shown, quest completed` counts the screens where retail put a quest's own accept on screen for a player who
had completed it.

For each difference, the TSV also records the first sighting's context: where in the conversation it was, the map, the
size of the login journal, the player, both menus, and the goals met.

Retail offers a quest's successor while the quest before it still has objectives open, so the offer rules do not
hold a successor back. For example, Laranga offers The Blacksmith (10320) before City of Tortage's (12373) "Enter the
City of Tortage" is met; the Buccaneer offers The ship Naglfar (10293) with The Buccaneers (10289) open; and Arias
offers Without Mercy (12700) with 12699 open. Hiding such an offer until the earlier quest was ready to hand in fixed
none of the `extra-offer` rows and added five `missing-offer` rows.

**Scenes.** It lists every scene step retail sent:

- each `ScryScriptIIR` Play/Skip question, preload, script-group start and script message;
- each `StartClientSideScryScript` game action;
- each `StartClientSideScryScriptWithParams` game action, except the achievement vista's camera.

Each step is listed with the first quest goal retail satisfied within 600 packets after it. A step counts as ours
when one of these sends it:

- a `QuestCutsceneCatalog` scene or its setup;
- a dialogue screen's `ClientScriptId`;
- a token or constant in the server's assemblies.

A step seen before goals of three or more quests is generic (the interior `GoingInside`/`GoingOutside` transition),
so it is listed apart from the quest scenes.

Both sections write every row to `quest-conformance.tsv` in the temp dir, or to the `.tsv` path given.

### Playing every quest headless

`--report quest-playthrough` (`QuestPlaythrough`) plays every quest through the server's own `QuestProgressionService`
on a scratch copy of the database, as a level 80 character holding nothing:

1. It grants the quest, which must leave it active.
2. It fires each objective of a later phase before the phases ahead of it are done. That objective must not land and
   the quest must not complete. An objective aimed at the same target as an earlier one is left out, because its trigger
   rightly settles the earlier one first: The Barmaid's letter for Tina and the Nadini question for her are one
   conversation.
3. It fires every objective's trigger in play order, as the world would, and checks that each one lands. The
   triggers are a kill of the target type, a greeting of the talk target (and the answer that grants the successor
   where the NPC's own dialogue grants it), the item arriving in the bag for a loot, collect or use, standing inside a
   reach goal's loaded target (a scene asked there is answered with Play), the use of the world object, a select, an
   escort and a destroy.
4. With every objective done the quest must be completed: its last objective closes it, whatever its kind.
5. A completed quest with a successor must have handed it over.

| outcome | meaning |
|---|---|
| `completes` | it played to the end |
| `early-advance`, `early-complete` | a later objective landed, or the quest completed, before the earlier phases were done |
| `goal-stuck` | an objective's trigger fired and it did not land |
| `not-completed` | every objective landed and the quest is still active |
| `successor-not-granted`, `grant-failed`, `crash` | as named |
| `blocked` | an objective cannot fire for want of imported data (an item, a reach target, the target NPC type), a server feature (faction ranks) |
| `untyped` | a goal has no trigger type, so the quest is not played (`quest-audit` reports these as `unwired`) |

Whether a player can reach the quest at all, the dialogue that offers it and whether its targets are spawned, is the
audit's part, not this one. `QuestPlaythroughTests` holds each logic-failure outcome to its count on the shipped data,
as `QuestAuditTests` does for the audit.
