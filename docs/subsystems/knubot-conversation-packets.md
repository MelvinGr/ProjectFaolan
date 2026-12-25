# Knubot conversation packets — wire grammar

Decoded from `AgeOfConan.exe` (reproduce with `tools/ghidra/DumpIirReaders.java`). These are the NPC-dialogue
packets served by `ConversationService.ServeScreen`. The whole Knubot s2c set is constructed via `KnubotCodec`
(`Faolan.Core.Network/Codecs/Dialogue/KnubotCodec.cs`) — `KnubotAppendText` (the spoken line),
`KnubotOpenChatWindow`, `KnubotAnswerList` (the option buttons) and `KnubotCloseChatWindow` — entirely from the
packet's typed columns, re-addressed to the live player + clicked NPC and framed on the conversation endpoint
(`GameAgent:<stored SenderInstance>`) like `SendConversationClose`. The quest-grant packets in the flow are built by
the `Codecs/Quest` codecs. `ServeScreen` replays nothing; it is byte-identical to the codec construct
(`ConversationConstructTests`/`KnubotCodecTests`).

**Storage.** Every packet of a node is decoded into structured `ConversationPacket` columns
(`ConversationScreenDecoder` → `SubOpcode/Env/Field/Flag`, plus `SenderInstance` and `CameraParams` for the camera)
and built wholly from those columns at send time; the importer rejects, rather than stores, a packet it cannot decode
to a recognised sub-opcode. The remoteformat screen(s) are typed `ConversationScreen` rows
(`id` or `token`/`category`/`key`/`knubot`/`antitag` + ordered `ConversationScreenParameter` child rows of
`name`/`InnerRaw`).
The importer columnizes each screen via `ConversationScreenCodec.Parse`, which throws unless the typed round-trip
reproduces the captured XML byte-for-byte (652/652 screens, 6090 parameters); the runtime rebuilds the wire XML from
the rows via `ConversationScreenColumns.ToScreen` → `RemoteFormatScreenCodec.Build`, with no fallback. The screen
text `key` is the captured template; the content `key` is non-computable (same as the item TEA keys).

### The dialogue is a graph, keyed by what each screen says

Three tables, and between them they are retail's own shape:

| table | is | keyed by |
|---|---|---|
| `ConversationNode` | one screen | `(NpcTemplateId, ContentKey, Discriminator)` |
| `ConversationEdge` | one branch — clicking option *X* on screen *A* serves screen *B* | `(FromNodeId, OptionId, ConditionQuestId, ConditionQuestState)`, plus the player gates when set |
| `ConversationEntry` | one root — what opens the conversation | `(NpcTemplateId, Trigger, TriggerWorldObjectId, ConditionQuestId, ConditionQuestState)` |

`ContentKey` is the ordered `category:id` list of the screen's remoteformat screens — the NPC's spoken line
(category 50002), each option button (50001; `0` is the universal *"Goodbye"*, shared by 417 screens) and
the close screen (100:0). In the shipped data that `(id, category)` pair determines the LDB decryption key
1:1, so it is a content-derived name for the screen. A spurious trailing close is excluded, exactly as
`ConversationService.ServeScreen` excludes it: a captured screen that offers options sometimes also carries a
`CloseChatWindow` because the capturing session shut the window right after, and the runtime drops that packet so
the option list stays interactive.

`Trigger` is `Talk` / `UseWorldObject` / `Approach` — the three ways retail opens a window.

The graph is keyed by content, not by the answer-index path the player walked (`""`, `"0"`, `"0>1"`, …), because a
path key is lossy against the shipped data:

- **A path cannot represent a loop.** Three genuine cycles exist — Bhaltair of Lacheish (7 screens), Guard Captain
  Marcus (4) and Hadrathus (2). A path has to unroll them (to depth 15), only as far as some capture happened to
  walk, so going round one of these menus twice closes the window. As an edge back into the graph it just works,
  with no new capture.
- **A path stores every convergent screen once per route.** 553 harvested walks are 511 distinct screens.
- **An answer index means different things in different variants of one screen.** Casilda's greeting has six
  option lists across its quest-state variants; index `0` is `17474` / `8176` / `7615` / `8149` / `12557` / `7617`
  depending on which was served. The option's own LDB string id means one thing everywhere, so the index is
  resolved against the screen actually on the player's display and never persisted.

An option is only wired where some capture picked it, yet one option often appears on several of an NPC's screens.
When the screen on display has no edge for the picked option, `ConversationService` takes the edge the same option
takes from that NPC's other screens, provided every such edge agrees on its target and grant and none is quest-gated;
option `0` (*"Goodbye"*) is not borrowed this way: a farewell belongs to the NPC, not the screen (below). Wall-Captain Laranga's greeting
offers *"I seek to enter the city."* (1062), which no capture picked there; it follows the branch 1062 takes out of
her Nadini screen.
When those edges disagree, the ones clicked on a screen offering exactly the menu on display decide; failing that,
the screens sharing the most of its buttons do, again only if they agree. Tina's night greeting offers *[NIGHT TO
DAY]* (18427) beside a quest button, and 18427 was only ever clicked on that greeting's quest variant (the same menu
less the quest button) and on a one-button screen; the quest variant is the closer menu, so its branch, which ends in
the ride back to day Tortage (4020), is the one taken.
A quest-gated branch is lent only by a screen offering exactly the menu on display, and then with all its branches,
gates kept, the gate decided on the player as on that screen (`ConversationService.SameMenuBranches`): a greeting
variant with the same buttons is the same point in the NPC's script. Laranga's 10286 greeting on Tortage
(*"Hail, I am Wall-Captain Laranga."*) offers *"[SHACKLES REMOVED]No slave irons, Laranga. Let me in."* (1064) with no
branch of its own, while her other greetings with the same three buttons carry it, gated on *The Blacksmith* (10320)
completed, on to the letter for Tina whose acceptance grants *The Barmaid* (10287) - the walk a 1-10 barbarian and a
level 5-10 bear shaman capture both make.

An option whose branches only grant quests the player already holds is left off the list
(`ConversationService.SpentOffers`): retail drops a taken offer. Sassan's greeting offers his quest (14510), which leads
through two screens to the grant of *Sassan's Hut* (14014), and "tell me about yourself" (14517), whose screen offers
14510 again; once the quest is done a capture shows the same greeting without 14510 and the same 14517 line with only
*"Goodbye!"*. A branch that passes through another option of the same screen is a detour to that offer, not the offer,
so it stays. The same holds for an option no capture clicked on the screen, judged by its branch elsewhere
(`ConversationService.BorrowedOffersGone`): *"Tell me about yourself"* re-offers the quest and is never the offer.

While the quest is active the offer is always dropped.

Once the quest is completed, retail often offers its path again: Sancha's *Find the Missing Girl* path is back on her
greeting once 13034 is completed, Skeggi's *A Clean Beach* once 14784 is, and the corpus has retail showing the accept
itself for a completed quest on 21 screens (`--report quest-conformance`). Where retail does drop a completed offer it
serves another screen with the same lines and without the option, as Sassan's two lines are each stored with the offer
and without it. So an offer of only completed quests is dropped only when the NPC has a screen with the same lines whose
options are this screen's less that offer; a same-line screen offering something else in its place is the line at
another quest state (Sancha's 16898 carries 10373, 10382 or 10472 beside 10370). The grant refuses a held quest in any state, so a re-shown accept gives nothing.

An offer whose quests are all more than eight levels above the player is left off the same way
(`ConversationService.OffersAboveLevel`, using `QuestOfferBand.Above`). The level is the one the quest's own packets
carry (`QuestDefinition.Level`); the client keeps no requirement of its own. Only a quest `QuestOfferBand.JudgedLevels`
judges is held back: one that starts its own chain and whose line is captured and is not a Destiny line. Retail grants
each of the others far above the player: a chain step, the Destiny quest *Blood and Sweat* (13225, level 30, at level
22) and the Festival of Set quests of the Pragmatic Priest of Set (19431 and 19435, levels 80 and 75, at level 25,
whose line was never captured). A quest of unknown level never hides an offer. `--report quest-offer-levels` measures
every menu retail showed and every quest a conversation granted against the player's level at the time: over the
shared corpus the judged grants reach eight levels above the player (The Architect's *Devilish Designs*, 15012, level
37, offered on seven screens and granted at level 29; next furthest Donus's *Staying Alive*, 10346, level 21, at level
18) and no offer the gate would hide was ever shown.

An option the NPC stops offering at a quest state is left off the same way, from an authored
`ConversationOptionWithdrawal` row (`ConversationService.WithdrawnOptions`). A stored greeting is one captured menu and
keeps the options the capturing player still had: Laranga offers *"I'm looking for Nadini."* (1061) on every greeting
until *Nadini* (10915) is completed and on none after it (a level 1-10 barbarian capture), but his greetings gated on
later quests were captured from players who had not finished it. The rows are not harvested, so a conversations
re-import keeps them.

Because each capture caught one state of a quest giver's menu, a greeting chosen by default or by a quest with no goal
on the NPC is widened to the fullest captured variant that keeps every option the player can be offered on it and adds
only offers of quests that start a chain, or have no recorded one and are no quest's named successor (`ConversationService.FullestMenu`, `ConversationService.StartsAChain`: Spirited Away has no recorded chain but follows Paranoia, so night Tina's "Arias never made it to the harbor." waits for it); the rules above then trim it per player. Retail
drops only the offer the player took: a level 1-10 barbarian capture shows Laranga's *Garden of Cursed Mysteries*,
*The Pict Threat* and *The Unwritten Law* offers together, then the last two after the first is taken, then *The
Unwritten Law* alone (frames 47444, 47553, 47621). Idogbe's both-offer greeting, captured at level 10-13, was likewise
stored under an unrelated quest. Which quest a capture's gates name is an accident of what the player held, so an offer
that waits on another quest is written down instead, in an authored `ConversationOptionRequirement`: "Hurt by the
blockade, friend?" (*Evil Deeds of Evil Men*, 14792) waits on *Traces of the Past* (10607), as Idogbe's marker records
in a level 5-10 bear shaman capture. The quest marker walks the widened greeting and skips the same blocked options.
An offer a greeting displays but no capture clicked there is judged, for the widening and for the trims, by its branch
from another of the NPC's screens, the one the dialogue answers it with: Laranga's Paranoia greeting lists *The
Unwritten Law* (option 14659), which was only ever clicked on his other greetings.

The tree beneath a screen carries no surrogate ids either: each child is keyed by its parent's key plus its own
`Sequence` — `ConversationPacket` = `(node, Sequence)`, `ConversationScreen` = `(node, PacketSequence, Sequence)`,
`ConversationScreenParameter` = `(node, PacketSequence, ScreenSequence, Sequence)`. The three roots are
`DerivedKey` ids (FNV-1a over a NUL-separated rendering of the identity above), so two runs over the same corpus
produce byte-identical tables (an AUTOINCREMENT key would renumber ~17k rows per re-harvest). Two consequences:

- Because a re-import reuses the same keys, the rebuild must DELETE before it stages the inserts
  (`ExecuteDeleteAsync`), and it must drop the WIRING before the screens — an edge names two nodes and its inbound
  end deliberately does not cascade, so deleting a screen underneath a live edge is a foreign-key violation.
- `conversations` is `Overwrite`-only. The fold is a global partition over every harvested walk — which screens
  merge, and which need a `Discriminator`, is decided by comparing them against each other — so it cannot be
  applied to one new dump against a database that has forgotten the walks the rest came from. The merge rule
  (*the most complete capture of a screen wins*) runs inside the fold, across all captures at once.

#### Who says it is the NPC's template, not its name

`NpcTemplateId` is non-null and is what the runtime routes on, end to end: the click resolves the handle to a
template (`INetworkClientSession.SpawnedNpcTemplatesByHandle`), `GetConversationEntries` looks the roots up by it,
the quest-giver map and the approach-conversation set are keyed by it, and `TravelDestination` is reached through
the dialogue branch that is its primary key. `NpcName` is a label — logs, reports, the travel refusal text —
and is empty where a capture never named the NPC.

A display name is ambiguous in the world — `Halen van Dummy` is the internal name of 38 templates,
`Conarch Village Guard` and `Smuggler` of 5 each — while a template is exactly one kind of NPC; `Shop` keys the same
way. A harvested walk whose NPC resolves to no template (or to one the pruned world did not import) is dropped with a
report line rather than stored as an unreachable row — the runtime could never route a click to it.

Quest goals follow the same rule. `QuestGoalDefinition.TargetTemplateId` resolves
the goal's target to a template at import, so both the TalkToNpc goal match and `GetQuestGatedNpcMap` compare
template against template; the name survives as the fallback for the 586 goals naming NPCs on maps not yet
imported; a name-keyed gate hides the wrong same-named NPC — see
[`quests.md`](quests.md). The Escort goal never needed it: its `TrailingRefId` really is the escortee's template
(Casilda 9411 on quest 12407). A TalkToNpc goal's `TrailingRefId` is the item the player hands over, not the NPC —
quest 12371's Turach goal carries `193400`, the Shipwrecked stone brick — so it has no id of its own to match on
and needs the resolved column.

### The fold: from harvested walks to the graph

A capture is a walk — the player opened a window and clicked down one route — so `ConversationExtractor`
produces one row per (route position, quest state). `ConversationGraph.Fold` turns those into the graph:

1. **Signature** each walk by its `ContentKey`.
2. **Partition-refine** within each signature group: two same-content walks merge unless a *shared* `(option, gate)`
   slot leads to children in different classes. Shared-only is what lets a truncated loop lap merge into the fuller
   screen instead of splitting off; iterate to a fixed point (terminates, and handles cycles).
3. **Emit** one node per class, `Discriminator` assigned deterministically within the group.
4. **Emit** the edges and roots from the walks' parent links.

The parent link is harvested, not derived: `ConversationWalk.ParentContentKey` / `OptionId` name the screen the
player was looking at when they picked and the option they clicked, both read off the wire. A path only says "one
pick shallower", and where a screen has quest-gated variants that is several different screens — Casilda's `2`
sub-tree was harvested under her five-option `12373` greeting but is itself ungated, so a path-derived parent
attaches it to the three-option unconditional greeting, where index 2 names *"Goodbye"*.
`ConversationExtractor.Merge` keeps every screen a surviving pick names, even one that lost to another greeting at the
same path, and a pick whose named screen is still missing is dropped and reported: the same position on another
greeting is a different answer. The path is the fallback only where the capture could not name the option at all, and
the count is reported rather than assumed. That fallback shortlists on what each candidate actually offered — a
path names one walk per quest-gated variant of the screen, and a variant whose answer list the capture never
recorded has no button for the clicked index, so it cannot be the parent whatever its gate says.

**The acceptance gate is a walk replay.** Every harvested walk must still be reachable by starting at the root its
own capture opened on and clicking the same sequence of option ids: 553 of 553 on the shipped corpus, with any
that are not named in the import log. The fold also reports every screen nothing reaches — a defect an answer-path
key cannot even express, because there the path is the route.

**A hop is replayed under the gate that hop was harvested under, not the walk's own.** The route is
a chain of harvested (parent, child) pairs and the gate is evaluated per pair, so a route can cross an ungated
screen on its way to a gated one and back. Turach's `10320`-Active greeting offers option `2142` both
unconditionally and gated on `12407` Completed, leading to two different screens; matching the *leaf* walk's gate
at that first hop finds neither, falls through to the unconditional branch, and the rest of the route does not exist
there. Laranga is the mirror image — a `10320`-Completed leaf hanging off three ungated hops, whose gate matches a
*sibling* branch at hop 1.

Two irreducible facts the corpus states, both reported by the import:

- **`Discriminator` is not decoration.** Laranga's `19827` (options: just *"Goodbye"*) is two different screens:
  one route's *"Goodbye"* goes to `20148`, the other's to `1384`.
- **The grant rides the branch**, not the screen. Turach's `2832` was harvested twice with identical content, once
  granting quest 12371 and once granting nothing.

### Quest-state variants — derived from the captures, not from capture names

One NPC says different things at different points in a chain, and every version says it at the same point in the
dialogue. The gate that tells them apart — `ConditionQuestId` + `ConditionQuestState` — is
derived by `ConversationVariants.SplitConflicts` from the quest state each capture was in when the screen was
served (`ConversationEntry.QuestStates`: every quest that capture has seen a full-update or a state flip for, in
its latest state).

The split is conflict-driven: a group is only gated when its captures actually disagree about what the screen
says (the `remoteformat` `category:id` list — `ConversationVariants.Signature`). Greeting a vendor while an
unrelated quest happens to be active must not make that vendor conditional on it, and nearly every NPC stays
unconditional. Within a group that does disagree:

- The classes are ordered by how much of the player's quest state their captures knew. The least-informed
  class is the unconditional fallback — what a character with no chain progress gets.
- Every other class is gated on a `(quest, state)` pair *all* of its captures agree on and that no
  less-or-equally-informed class carries. Active is preferred over Completed where both would do.
- Two classes the captured state cannot tell apart share one gate, and `ConversationExtractor.Merge`'s
  packet-count tiebreak keeps the richer. That is scoped to the pair — it does not cost the group its other gates.

Gates therefore overlap by construction: a player deep in a chain still holds every earlier quest of it, so
Casilda's escort greeting (`12407` Active) and the two greetings after it all pass at once. The runtime resolves
that by serving the variant gated on the quest the player accepted most recently
(`ConversationService.PickByLatestQuest` — `CharacterQuest` is insert-ordered, so the highest row id is the beat
the player is on), falling back to the unconditional variant when no gate passes.
Before that rule, the variants gated on a quest with a goal aimed at the NPC, in the state the player holds it,
win (`ConversationService.AimedAt`): a gate is the quest state a screen was captured in, which can be a quest with
no business with the NPC. Tina's Nadini greeting is gated on *Bushwhacking* (10359, "Slay Flesh Eaters"), so a
player who took Bushwhacking from Laranga before delivering his letter was greeted without *"Are you Tina?"* and
had no way to hand the letter over; *The Barmaid* (10287), whose goals are all on Tina, now decides. A completed
quest counts the same: once *The Barmaid* is done, day Tina offers "[DAY TO NIGHT]" on every visit (a level 1-10
barbarian capture, frame 63581). The captures held that screen only while *Bushwhacking* was open, so its root on
*The Barmaid* completed is authored, and it beats the Nadini screen a capture caught under Alyssa's *Red Hand Guard*
(13041).

When no gate passes, the unconditional variant is served unless the player has finished a gating quest that
concerns the NPC (`ConversationService.PastTheGates`, the same goal-on-this-NPC test). Then the player is past every
state captured for it, and the opening of a chain they finished would be wrong. Retail's quest givers still greet:
Laranga opens with one of four lines in every capture, whatever the player's progress, followed by the offers their
state allows. So the NPC serves a greeting whose options are all quest offers, each used up or one the player can take
(`ConversationService.AnyStateGreeting`; an option is judged by every quest it leads to in that NPC's dialogue,
`ConversationService.OptionGrants`), and the offer trims above remove the used-up ones. Only when no greeting is made of
offers alone does the NPC say the gap aloud. A finished quest that merely gates is not enough: Alyssa's greetings are gated on *Paranoia* (11176) and
*The Barmaid* (10287), which have no goal on her, and a player who has done both but never taken her *Red Hand
Guard* (13041) still gets her "[DRY TIMES]" offer, as retail serves it (a level 1-10 barbarian capture, frame 37757).

A quest state cannot tell apart two visits within one quest, so a root can also name a goal of its gating quest
(`ConversationEntry.ConditionGoalId`). It applies only while that goal is current (unfinished, every goal of an
earlier phase finished), and where it applies it replaces the roots gated on the same quest state without a goal
(`ConversationService.AtCurrentGoal`, before `AimedAt`). The Barmaid asks Tina for Laranga's letter (goal 400) and then
about Nadini (goal 7363). Its quest-gated root is the letter greeting ("Always ready!" / *"Are you Tina?"*), so the
root authored on goal 7363 opens on the screen retail serves after the letter, "Always ready!" with *"I'm looking for
a sage called Nadini."*. The harvest had gated that screen on *The Red Hand Guard* (13041), a quest held when it was
captured. Harvested roots never carry a goal, because a capture's quest state lists the quests held, not the current
goal of each, and the goal joins the derived Id only when set. A re-harvest therefore cannot collide with an
authored root, but a conversations rebuild in overwrite mode drops it
(`SeedContentTests.Tina_AfterTheLetter_AsksAboutNadini` reports that).

A gate keyed on capture file names would be authoritative for every NPC it named and silently drop a screen from
any capture nobody listed; derived from the data, Casilda's gates are her in-progress greeting plus four further
chain-stage variants (`12369` / `12373` / `12407`), with the post-freeing beat stated as `12407 Active`.

### The greeting-count gate — the second condition kind

Quest state is not the only thing retail varies a screen on. Six groups it could not split were decrypted, and
four of them are the same pair: a full welcome the first time a player opens the window, and a terse line every
time after — with an *identical* option list on both.

| NPC | first meeting | repeat |
|---|---|---|
| Elethia (`9129`) | `10612` *"{social greet}Hello."* | `10614` *"What now?"* |
| Sancha (`10992`) | `16899` *"Anything for a paying customer."* | `16900` *"Hmm? Yes?"* |
| Dathos (`14477`) | `29083` *"We are all travelers."* | `29085` *"Our paths have crossed."* |
| Ulfheoinn (`21642`) | `58287` *"Well met, warrior."* | `58288` *"There is strength in your eyes, friend."* |

`ConversationEntry.RepeatGreeting` carries it: null on nearly every root (the split is conflict-driven, like the
quest one), false serves only a first meeting, true only a repeat. The runtime holds the set of greeted NPC
templates per session (`NetworkClientSession.GreetedConversationNpcs`) and narrows the candidate roots before the
quest gate runs. `ConversationVariants` only takes the split when the flag separates the group cleanly — two
classes, every capture of one on a first meeting and every capture of the other on a repeat; anything looser is a
correlation and is left to the packet-count tiebreak with the report saying so.

**Best-supported reading, not a decoded fact.** The competing explanation is that retail picks a greeting at
random. What the corpus says, over all 21 sequences where one capture opens an NPC's window more than once:

- a line never recurs once a different one has appeared — 0 of ~12 opportunities. A random draw predicts `A>B>A`.
- 8 NPCs greeted 2–4 times give the same line every time (Turach four times), so re-greeting does not by itself
  reroll anything.
- of the four NPCs above only two are informative: Sancha and Elethia, both `A>B>B`. Dathos and Ulfheoinn were
  opened twice, and with two openings and two lines the first *always* differs, so they say nothing. Two informative
  cases is 9:1 for a counter over a uniform draw — suggestive, not decisive.

The text is what tips it: `{social greet}` is on the first line and absent from the second, and *"What now?"* /
*"Hmm? Yes?"* are not first-contact lines. This model also reproduces every captured sequence exactly, which a
random pick does not. Whether retail's flag is per session or per character for life is likewise undecidable — no
capture has one character meet these NPCs across two dumps — so the runtime holds it per session.

Laranga is the exception the counter does not cover: he greets with one of five lines on any menu, and a level 1-10
barbarian capture shows *"Welcome to the city of Tortage!"*, *"Greetings, friend."*, then *"Welcome..."* again in one
session (`A>B>A`). An NPC listed in `RotatingGreeting` has its greeting's line swapped for one drawn evenly from the
lines of all its greetings (`ConversationService.RotateGreetingLine`); the menu is untouched. The draw is common: of
591 greetings re-opened in one capture with the same map, menu and quest state, 442 change line where an even draw
over each NPC's own lines predicts 425.

The line an NPC parts with is drawn the same way, from the NPC's own farewells and whatever the screen: Alyssa answers
*"Goodbye"* with one of five lines about equally often, from 21 different screens. The same `RotatingGreeting` row draws
it, and an NPC with a single farewell says it from every screen (`ConversationService.PickFarewell`).

One group this does not explain stays reported: Cavan's greeting, whose two variants differ in their option list too (`6416`
*[HELPING THE SETTLEMENT]* present on one), so its condition is quest availability rather than a greeting count.

### The map — a third condition

One NPC template can stand on several maps and greet differently on each. Tina (`2805`) tends the Thirsty Dog on day
Tortage (`4020`) and on night Tortage (`4022`), and only the night greeting, *"Welcome to the Thirsty Dog!"*,
offers the *[NIGHT TO DAY]* option. `ConversationEntry.MapId` records the map a root
was captured on: `ConversationExtractor` follows the playfield markers (`PlayfieldFCodec`) through each capture and
stamps every walk with the map it opened on, and the merge, the conflict split and the fold all key on it, so a day
and a night greeting are two roots rather than a conflict for the quest split to settle with an invented gate.

A walk that saw no playfield marker yields a map-less root. A map-less root whose twin (same NPC, trigger, gate and
screen) is stored on every map its NPC stands on is dropped, whatever the number of maps, and an append that captures a
stored map-less root on a map moves it there (`ConversationImportOps.AppendConversations`). For an NPC spawned on two
or more maps, the conversations module then places the rest (`ConversationImportOps.PlaceMaplessRoots`): onto the map
of a mapped root of the same NPC and trigger that opens the same screen (dropping the map-less copy), or onto the map
the gating quest's line names, directly or through its region (Tortage daytime / nighttime); a root nothing places
stays map-less and answers on every map.

At run time `ConversationService.EligibleRoots` keeps the roots captured on the player's map plus the map-less ones,
and a root naming the map replaces a map-less root under the same gate, before the quest and greeting-count gates
run. The map joins a root's `DerivedKey` only when it is known, so a map-less root keeps its key.

### The player — a fourth condition, on branches

Retail offers some answers to one kind of player only, and the designers tagged each at the head of its LDB text:
*"[CIMMERIAN]No, sage. My life is a ghost to me."*, *"[ROGUE]Shadows close about me, and I hold a man's death in my
hands."*, *"[FEMALE]I'll wait until the sun has set."* So the same option out of the same screen serves a different
screen per player. Nadini's destiny dialogue is the case that matters: *"I need your help, Nadini."* (`2968`) forks by
race, the race's screen forks by archetype, and each archetype's branch ends in its own *Awakening I* trainer quest (a
level 1-10 barbarian capture, a Cimmerian Rogue: *[CIMMERIAN]* offered at frame 33456, *[ROGUE]* at 33461, 11317 granted at
frame 33502). The captures cannot tell these apart: two of them reach the same `(screen, option, quest gate)` slot,
the fold or the append keeps one, and every player is walked down it.

`ConversationEdge.ConditionArchetype`, `ConditionRace` and `ConditionSex` gate a branch on the player
(`RdbDialoguePlayerGateImporter`, the opt-in `rdb-dialogue-player-gates` module). A screen is for one kind of player
when it offers at least one answer tagged for a player and every tagged answer names the same one - one of the four
archetypes, the four races (a combined *[STYGIAN/AQUILONIAN]* gates one branch per race) or the two sexes. Its untagged
answers are everyone's, but another player is served the screen without the tagged answer, which is a different screen:
Turach's *"That's piss-poor Stygian work"* (`2820`) offers *"[STYGIAN]You mock Stygian iron?"* (`17310`) beside its two
common answers to a Stygian only (a Herald of Xotli capture, frame 5936), and only the common two to a Cimmerian barbarian,
ranger and bear shaman and an Aquilonian necromancer (frames 22542, 17422, 3907 and 1171 of their captures). A screen
with an answer whose text cannot be read is never gated, since that tag is unknown. Each branch into it is gated on
that value, and a gated screen no branch reaches is wired beside its sibling, the screen with the same lines from the
same NPC gated on another value of the same kind. The tag is the evidence, never the capture's character: the designers
also tag answers by quest (*[ROGUE DESTINY QUEST I]*), level band and object held, and those stay the quest gates'
business. The text is only in the client install, which must carry the English LDB text pages.

At run time `ConversationService.ForPlayer` drops a branch gated on another archetype, race or sex before the quest
gate is weighed, and orders the gated ones first so they beat an ungated branch under the same quest gate. The quest
marker's dialogue walk does the same, so Nadini does not offer a Rogue the Mage trainer. Where the captures hold no
variant for the player, the answer leads nowhere - never down another player's branch. The player gates join a
branch's `DerivedKey` only when one is set, so an ungated branch keeps its key.

### Session slots — regenerated, never stored

A screen carries no dialogue text: `id`+`category` name a string in the CLIENT's LDB and each `<parameter>` fills
one of that template's placeholders. Three of them are session state rather than content, and all three are
regenerated per send by `RemoteFormatSession.WithLivePlayer` from the live character, their guild and the realm:

| parameter | captured value | what we send |
|---|---|---|
| `name` | the capturing player's character | the live character's name (captured `flags` kept — the gender the localized text declines against) |
| `guildname` | their guild, or empty | the live character's guild (empty when guildless), looked up by `Character.GuildId` |
| `npcguildname` | `Not in guild [<retail server>]` | `Not in guild [<our realm's name>]` (`RemoteFormatSession.NotInGuildLabel`) |

The importer therefore stores them blank (`ConversationScreenColumns.ToStoredRow`, applied after `ConversationScreenCodec.Parse`'s
byte-exact gate): the slot stays — the client parses the screen by parameter name and order, and `flags` matters —
but the string goes, so no captured character / guild / retail-server name reaches `faolan.db` or the committed
`faolan.sql` seed. `SeedSessionDataTests` gates that on the shipped seed. `npcguildname` also has a second captured
shape, the `<localized token="StrangerGuild" category="100">` reference; that one is content and is kept verbatim.
Only the guildless label is attested (no captured NPC belongs to a guild), so it is the only one we build.

`AnswerList` (0xF164A4A5) and `CloseChatWindow` (0xC4AF39EB) share one grammar (validated 163/163 +
40/40 across the structured rows): the KnubotBase header then `[u32 count][ count x ([u16 len][remoteformat string]) ]`. CloseChatWindow
is that shape with a single empty `id="0"` remoteformat (retail's "nothing (more) to say").

A screen root names its LDB string by numeric `id=` or by name `token=`, the same two spellings an inner
`<localized>` has, and a `<parameter>` need not carry a `name=`. Over the 22,188 Knubot screens the corpus captures (sightings, not distinct: 6,834
AppendText, 14,217 AnswerList, 1,137 CloseChatWindow) exactly one distinct screen uses either: the close Hortensia
sends right after the line whose `StartServerSideScryScriptWithParams` hands the scene to a server-side scry script,
`<remoteformat token="KnubotConversationOver" category="100" …  >` with one unnamed parameter holding her localized
name (`<localized id="10993" category="51000" …>`, the NPC-name category), captured twice in one session
[V2: Captchabarb_rogue-barbarian_login_level18-20.tshark.json]. No captured `name=` is empty. The row stores the token
in `ConversationScreen.Token` (`ScreenId` 0) and the absent name as a null `ConversationScreenParameter.Name`, and its
`ContentKey` entry is `100:KnubotConversationOver`
[V3: RemoteFormatScreenCodecTests.ParseAndStore_TheTokenClose_KeepsTheTokenAndTheUnnamedParameter].

**Carrier framing (confirmed against the captures):** every Knubot s2c packet is opcode `0x2000`, sender
`GameAgent` (`0xB171CE13`) : `<conversationAgentInstance>`, receiver `GameInterface` (`0x6C67C147`) :
`<playerHandle>`. Retail varies the GameAgent sender instance per conversation — `0x07, 0x08, 0x0a, 0x0b,
0x0e, 0x10, 0x11, 0x54..0x5a` observed (`0x08`/`0x0e` most common) — and the client addresses its `KnubotAnswer`
(c2s: `GameInterface:<player>` → `GameAgent:<thatInstance>`) back to whichever instance sent the screen. So the
construct path preserves the captured sender instance (the `ConversationPacket.SenderInstance` column, decoded
by `ConversationScreenDecoder`) rather than fixing one, matching retail byte-for-byte.

Read primitives (shared with the rest of the protocol): `FUN_0048f900` = read u32 (byte-swapped when the
big-endian flag is set), `FUN_0048f840` / `FUN_006200a0` = read a length-prefixed string (the
`<remoteformat>` text token), `FUN_00cba1b0(&x, n)` = read n raw bytes.

## Common base — `KnubotBaseIIR_c::ReadSubClass` (`FUN_009a7e00`)
```
u16  version (== 1)
u32  fieldA          (-> obj+0x1c)   — NPC/handle or conversation id
u32  fieldB          (-> obj+0x20)
```
Every Knubot packet begins with this base (the subclasses call it first).

## The screen packets (over the base)
| packet | sub-op | reader | body after base |
|---|---|---|---|
| **OpenChatWindow** | `0x045B0B0F` | `FUN_009a5490` | window framing (small) |
| **AppendText** | `0x4A3D899A` | `FUN_009a4ce0` | one `<remoteformat>` string = the NPC's line |
| **AnswerList** | `0xF164A4A5` | `FUN_009a3a10` | a sub-object, then `u32 answerCount` (asserted `>0`, `<=1000`), then `answerCount × <remoteformat>` strings = the player's options |
| **CloseChatWindow** | `0xC4AF39EB` | — | AnswerList with `answerCount = 0` (the captured constant in `ConversationService`) |

A dialogue SCREEN on the wire = `OpenChatWindow` (opens) → `AppendText` (NPC text) → `AnswerList` (the
option list). Each text/option slot is a `<remoteformat id=.. category=.. key=..>` token the client resolves
against its RDB — same deterministic-`key` mechanism as the quest journal
; so building a screen = emit base + the OpenChatWindow/AppendText/AnswerList
records with the right `(id, category, key)` refs.

## The non-dialogue packets in a node (`SetDialogueCamera`)

A captured conversation node also carries packets that are not Knubot dialogue text (~72 of 511 rows in
`faolan.db`). These are **`DispatchSetDialogueCamera`** — opcode **`0x2015`**, caller **GameCharAgent
(`0xA9ECB95D`)** → receiver **GameCharInterface (`0x8B87F791`)** (a different endpoint pair than the Knubot
dialogue's GameAgent→GameInterface `0x2000`). The body is the cinematic conversation camera's two focus
entities + params:

```
[u32 0xC350][u32 npcHandle][u32 0xC350][u32 playerHandle][u32 0x05010119][trailer]
```

They carry no `remoteformat` text, but they are structured: `ConversationScreenDecoder.Decode`
stores the GameCharAgent sender instance + the param bytes in the `SenderInstance`/`CameraParams`
columns, and the runtime builds the packet from those columns via
`SetDialogueCameraCodec` (framed by `ConversationService.BuildDialogueCameraPacket`) re-addressed to the live player + NPC handles (byte-exact in
`ConversationConstructTests`). The interleaved quest-grant packets are built by the `Codecs/Quest` codecs.
