# Faolan.Importer: harvesting captures and the RDB into faolan.db

**An import prints the count it managed, never the count available**, so a parser bug arrives looking like a fact
about the captures. A gap is a parser bug until the source proves otherwise: check a module's count against what the
source holds (`rdb.EntriesOfType(t).Count()`, the distinct ids in the dumps). Each of these reports success while
losing data:
- A `continue` in an import loop is unlogged data loss. Suspect the "obviously optional" variant: a self-closing
  element, an absent attribute, the first item in a sequence (nothing precedes it). Carve RDB XML with
  `RdbXml.Carve(text, rootTag)`, never `IndexOf('<')`: an RDB body opens with a binary header that can contain `<`.
- The capture importers upsert through an explicit refresh list, so a new column harvested by the extractor still
  lands only on rows being inserted. Add it to the importer's refresh block, guarded so a harvest without the value
  cannot blank it; do not replace the list with a whole-entity copy, which would clobber server-only fields.
- A field written only on insert (`if (exists) continue; Add(...)`) is frozen: a later capture cannot correct it,
  and `--dry-run` shows 0 rows changed. Fill a missing value, never overwrite a present one with 0.
- A key chosen over a parsed element list (`map[naturalKey] = value`) deletes mechanics, not duplicates: a life
  steal states two health elements, a level-banded effect one per band. Key on the record's own element order,
  `(parent, Sequence)`, and resolve at the point of use (`SpellEffectBands`).
- A bootstrap-only rule (`QuestGoalWiring` skips a goal `IsWired` already set) is a no-op on a populated database,
  and `--only quests` also runs the seed under test, which restores its own values. To see what a rule produces,
  reset the columns it writes in a copy and run without the seed's own step; 0 divergent rows is the target.
- The importer does not create its target database: work on a copy of a seeded `faolan.db` (starting the server
  once builds one from `faolan.sql`), and confirm the run by a line it always
  prints, not only by the value you are measuring. `sqlite3 <db> "SQL" < file` ignores the file.

**The dialogue harvest drops a conversation's tail on purpose when the walk falls out of step.** A lossy capture
can carry the player's picks ahead of the screens they answer, or lose them, and every reply after that point would be
glued into one screen and filed under the wrong pick (a glued screen can re-open the chat window halfway and leave the
player stuck in the dialogue camera). `ConversationExtractor` keeps the screens collected before a pick with no answer
list in front of it, or a line arriving after an answer list, and drops the rest of that conversation. A clean capture
never trips either rule, so a drop shows up only on lossy captures; the `conversation-states` report's `continued=`
column counts the run-on screens a harvest still produces, and the target is 0. Only the click itself (phase
`0x0003`) opens a conversation, and a repeat click on the NPC whose window is up opens nothing: retail refuses both a
double click and its phase-`0x0002` follow-up.

**A dialogue root's quest gate is whatever the capturing player held, related or not.** A root records the quest
state the player was in when the screen was walked, so a screen walked while also holding an unrelated quest gets a
second root gated on that quest, and the server then serves it to anyone holding it: Junia's turn-in was served to
players holding Bartholomo's Stones and Bones (10792). A gate on a quest whose line neither grants from the NPC's
dialogue nor targets the NPC with a goal is suspect. Where the same screen also has a root on a related quest, the stray
one is safe to drop. Measure any removal with `--report quest-conformance` before and after: gates that look unrelated
still pick between an NPC's greetings, and dropping one beside an ungated root, or the only root of a screen, loses
greetings retail recorded.

**Rows missing from a re-harvest are not stale.** `faolan.sql` holds content harvested from captures that are no
longer in the corpus, so it is a superset of what the current dumps rebuild. Never delete a row because the current
harvest does not produce it: check whether it is referenced, and whether another module wrote its columns.
`--mode overwrite` on `world-objects` deletes what the harvest missed, so it is safe only over a corpus that is a
superset of the one that built the table.

**An import keeps existing content** (`KeepExistingGuard`, [importer.md](../docs/tooling/importer.md#existing-data-is-kept)):
a run adds rows and fills empty fields, and puts back every content value or row a module changed or deleted. So a
module's own "replace" logic is inert without `--allow-overwrite`, and a fix to an extractor does not reach stored
rows until it is re-run with it. A new column whose importer defines empty or order itself (a sentinel below which
the value means "absent", a minimum over evidence) needs an entry in `KeepExistingGuard.Rules`, or the guard treats
the first stored value as a fact and puts it back over every correction. Likewise a module that moves a stored row
to a new derived key (filling a column the key is derived from) needs a `KeepExistingGuard.RowRules` entry, or the
guard reads the move as a deletion, puts the old row back, and the table keeps both: the conversations root fold is
the case, where a map-less root beside its mapped twin keeps the greeting live on every map the NPC stands on.

**A second run over the same corpus changes nothing.** A module that reads rows another default-run module writes
runs after it: `DependsOn`, or `RunsAfter` when `--only` must not pull the writer in. Ordered before it, the module
reads the previous run's rows, and the next run adds what this one should have. A step that tidies rows after a
module writes them (`PlaceMaplessRoots`) is applied before the insert as well, or every run inserts and drops the same
rows. Check an ordering change with two guarded runs on a seeded copy: the second must print no row-count change.

**An overwrite of `npcs` wipes the stamps later modules write.** `NpcSpawn` has a derived id, so
`--only npcs --mode overwrite --allow-overwrite` re-creates every spawn and leaves the `npc-placements` and
`npc-disposition` columns null, with unchanged row counts. Under the guard `npcs` appends instead and the stamps
survive. After changing the spawn harvest run the full import with `--allow-overwrite` (`--skip characters`), then
regenerate `faolan.sql` before testing (the suite reads the seed; see `Faolan.Tests/AGENTS.md`).

**A literal seed table of game content is a smell.** Before writing one, find the packet or RDB record that states
it: a hand transcription loses rows and gets digits wrong, and a seed that runs after a harvest silently beats the
wire. Where a seed is legitimate (a value no capture carries), say so in its comment.

**A captured row is its placement plus the state of that second.** A chest's contents, a door's open state and a
resource node's current health were captured mid-play. Keep the row as captured and have the send path stamp the
live value into `Build`; a round-trip gate cannot see this, a census of the value's shape across rows can.

**Check a refactor with a dry-run diff.** A change to what a comparison compares (an opcode, an enum, a codec id)
fails silently in an extractor, and the suite does not run the extractors over the corpus. Run the whole importer
with `--dry-run` against a copy of `faolan.db` before and after, and diff the per-module log lines; on a populated
copy the row-delta table says "no row-count changes", so the module counts are the signal. Run the unchanged code
into a second copy as well before attributing a difference to your change.

**`CapturedPacket.Record` versus `.Body`.** `.Body` still opens with the carrier's u32 length; `.Record` is the IIR
record a codec's `Parse` takes, bounded by the declared length. Dispatch on `p.SubOpcode` (always `body[4:8]`), hand
`p.Record` to a codec, and read a `SpawnPacketBuilder.*Offset` constant off `p.Body`: off `.Record` every field is
four bytes early and still looks plausible. `CapturedRecords.TryParse` is the mixed-stream shape, and it swallows
only a `CodecParseException` from a capture truncated mid-record.
