using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Progression;
using Faolan.Core.Rdb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Faolan.Importer.Rdb
{
	// Backfills spell stats from the client RDB spell-data records (RDB type 1040005, keyed by spell id; plain
	// IOz1/zlib - not RDBH-encrypted, so no per-spell key needed, unlike item templates). Each record is a typed
	// container: a 12-byte RDB-Id header ([type][id][..]) followed by a run of [fieldId u32][value u32] LE pairs
	// in STRICTLY-INCREASING fieldId order (the inverse of the item-template table, which is strictly decreasing -
	// see RdbItemImporter.TryReadPropertyField). Validated against the in-client Ice Strike tooltip + 6 spells:
	//   field 0x126 (294) = cast time in centiseconds (value*10 = ms): Ice 200->2.0s, ShockStrike 250->2.5s,
	//     Fire of Gehenna 200->2.0s, Hellfire Stream 100->1.0s, Shocblast 300->3.0s, Inferno of Amher 250->2.5s.
	//   field 0x11F (287) = target range * 100 (Ice 2500 -> 25); fields 347/348/349 = the splash triple
	//     (radius / damage percent * 100 / max targets), on 215 records - not a damage rating.
	// Catalogs the full spell list from the RDB: every type-1040005 record that carries a display name is upserted
	// into the Spell table with its Name (the 0x21 string, same framing as item templates - see
	// RdbItemImporter.ExtractName), CastTime, Range, the splash triple, DurationMs, ManaCost and (additively) Level.
	// EffectSpell/min-max damage stay untouched - those really are rank/level-COMPUTED and absent from this
	// record. Idempotent: re-running only rewrites changed values.
	//
	// Mana IS backfillable, level-scaling notwithstanding: the scaling is what the client does with the field, not a
	// reason the field is absent. Field 132 is usually the cost as a percent of the caster's mana pool, which is
	// level-scaled by construction - see Spell.ManaCost.
	//
	// A record with no embedded name is not automatically junk. A handful of real player-facing spells (e.g.
	// the "Set's Ruin" necro family 222682-222685, "Warlord's March",...) carry no 0x21 string in their 1040005
	// body - their name lives only in the LDB (RDB 1030002, cat 50210). This is not about the display name (the
	// client resolves spell names from its own RDB by id; we never send them - the recovered Name is for our
	// tooling). It is about catalog membership: CharacterSpell.SpellId FKs Spells, and ImportKnownSpells skips any
	// learned id not in the catalog (CaptureCharacterImporter), so an uncataloged spell was dropped from the
	// character's KnownSpellList entirely - missing from the spellbook, not merely unnamed. So a nameless record is
	// still catalogued when the LDB knows it as a real spell name - EXCEPT the LDB's own dev/PvP-internal markers
	// ("XX"/"CTF"-tagged names,
	// see IsDevMarker), which are test/flag buffs, not player spells. The row is inserted with an empty name; the
	// rdb-ldb-names module (RdbLdbNameImporter, run after) cribs the English LDB name onto it. Of 681 nameless
	// records: 189 have no LDB name at all and 467 are dev markers - both stay dropped (asset/aura junk); the
	// remaining 25 are real player spells absent from every other source (the "Set's Ruin"/"Set's Cold Hatred"
	// families, "War Lord's March", "Mass Ignition",...).
	//
	// Field map (dumped over all 21,502 records): 8=duration, 123=GUI Stacking Order, 125=level, 287=range,
	// 294=cast, 347/348/349=the splash triple (radius/damage/max-targets), 447=channel tick interval,
	// 551=Stacking Order, 79=icon (an id
	// into type 1010008 PNG), 321=effect-set (an id into type 1010214, animation/VFX XML only), 128=GUI Stacking Line
	// (see Spell.GuiStackingLine).
	//
	// The field run does carry stat ids: field 847 names an attribute - 716 records carrying exactly 808
	// (Intelligence, x482), 810
	// (Wisdom, x224) and 804 (Strength, x10), which is the stat-id space, and it splits along sensible lines (the
	// Demonologist's nukes on Intelligence, the curses and DoTs on Wisdom). It is now read, into
	// Spell.ScalingAttribute, as a per-spell override of the client's per-class default
	// (docs/rdb/spell-scaling.md).
	//
	// 551 is not a rank-scaling magnitude: the client's own stat-name table calls it `Stacking Order`. A buff's
	// magnitudes are not in this run at all, same as damage and recast (docs/subsystems/stat-engine.md).
	//
	// The run is 111 distinct fields wide and the importer reads 13 of them (`--report rdb-field-coverage`). Several
	// unread ones are on more records than the read ones - 54 is on 20,186 of 21,502 - so "we parse this table" is
	// not the same as "we have this table".
	//
	// The `[2][9]` region of the same record is the exception, and is imported below: explicit (kind, statId, amount)
	// records, the same shape item templates carry (docs/rdb/spell-stat-effects.md). It covers potions/elixirs and a
	// slice of the class buffs - 866 of 20,847 spells - not the buffs seen in retail captures, which carry no region
	// at all.
	public static class RdbSpellImporter
	{
		private const uint CastTimeField = 0x126; // 294 - cast time in centiseconds (value * 10 = milliseconds)
		// 347/348/349 - the SPLASH triple, named by the client's own stat-name table (LDB cat 615): Splash Radius /
		// Splash Damage / Splash damage max targets. All three sit on the same 215 records, so they are read together;
		// see Spell.SplashRadius for the units and for why 348 is not the "damage rating" it was imported as.
		private const uint SplashRadiusField = 0x15B;
		private const uint SplashDamageField = 0x15C;
		private const uint SplashMaxTargetsField = 0x15D;

		// 447 - how often a CHANNELED spell ticks, in centiseconds (value * 10 = milliseconds), same unit as the cast
		// time and duration fields. The client names it `ChannelingInterval`; 521 records carry it, one of which is
		// the developers' "Oysteins Channeltest".
		private const uint ChannelingIntervalField = 0x1BF;

		// 129 / 147 - the spell's own critical chance and critical-damage bonus. Both are stats the client's
		// tooltip renderer divides by 100 (`StatDisplayScale.Percent1`), so both are hundredths of a percent: 250 =
		// 2.50% chance, 5000 = +50.00% damage. 1,228 and 1,224 records carry them.
		private const uint SpellCriticalDamageField = 0x081;
		private const uint SpellCriticalChanceField = 0x093;
		private const uint DurationField = 0x008; // 8 - buff/effect duration in CENTISECONDS (×10ms); stored ×10 as ms. Rend 700=7s, Exhausted 10000=100s; 0 = none

		// How far into a leading number the shared ARCHETYPE block runs. The archetype combo lines are
		// 20000-20008 - `Soldier_` 20002-20005, `Rogue_` 20006-20007, `Priest_` 20008 - so three archetypes sit under
		// the one leading `20`, which is a block there rather than the Guardian class. Every class's own lines are far
		// above it: Guardian 20401-20406, Halberdier 20407-20410, Barbarian 18401-18409, Ranger 39401-39412.
		private const uint ArchetypeBlockWidth = 8;

		// Key 170 on the area-targeting kinds is the target CAP, named by the client's own tooltip format string:
		// LDB 1093636[18] is `%s %.2fm%s radius up to %d%s targets`, one string pairing the radius (key 11) with this
		// count. `Life Leech` carries 11=5 170=12 against an in-client "5.00m radius up to 12 targets".
		// Scoped to the area kinds. 170 also appears on `Disarm` and `InterpolatedHit`, where it means something
		// else entirely - a GameActionStat_e key's meaning is per-type.
		private const int KeyMaxTargets = 170;

		private const uint LdbType = 1030002; // the localized-string DB, cat 50210 = spell names

		// 132 - the mana cost, carried raw because the client reads it in two modes: a PERCENTAGE of the caster's
		// mana pool, or (when the flags word below says so) an absolute cost in wire hundredths. Recovered from the
		// client's own tooltip path; see Spell.ManaCost for the decompiled function.
		private const uint ManaCostField = 0x084;

		// The FLAGS word's mana bit: set = a percent of the caster's pool, clear = an absolute cost in wire hundredths
		// (see Spell.ManaCostIsPercent). It is not a property-table field - it sits in the head ahead of the ascending
		// run, so a sweep over that run cannot find it. The word is located by `ReadFlagsWord` relative to the run,
		// never at a fixed record offset: the head is variable-length, and a fixed offset reads 0 on hundreds of
		// records.
		private const int ManaCostIsPercentBit = 2;

		// 186 - the client's `Mount` stat id (0x0BA): on a spell record it names the mount creature the summon
		// spawns, so a record carrying it is a mount summon. 155 records, 122 distinct creatures - the whole
		// mount catalog, lifted into Mounts. See Mount.CreatureId.
		private const uint MountField = 0x0BA;

		// 53261 StartServerSideScryScriptWithParams - the GameAction a spell performs when its effect is not a stat
		// change but a server-side script. On a pet summon its ScriptParams string is the whole summon (see
		// Spell.SummonSpawnHash). Other spells use the same action for other scripts, which is why the params decide
		// whether a record is a summon, not the action id.
		private const uint StartServerSideScryScriptWithParamsKind = 53261;

		// 53051 `CastNano` - "nano" being Funcom's Anarchy Online word for a spell. Its single key 39 is the spell to
		// run, and on a spell record that makes it an effect-chain edge; on an item template the same element is
		// the on-use spell (`ItemTemplateStatModifiers.ParseRejected`'s remarks).
		private const uint CastNanoKind = 53051;

		// 53213 `AddProc` [88 self, 236 target, 117 trigger, 73 flags, 237 procs per minute, 66 getting] - a proc the
		// buff hangs off its carrier's attacks while it runs (SpellProc). Its criteria are imported only when they are
		// the feat gates a rate ladder uses: the subject selector 100, HasFeat 93, HasNotFeat 103 and And 4.
		private const uint AddProcKind = 53213;

		// `53244 SummonMount` - the element a mount's "Mounted" buff carries to name the creature the rider is
		// seated on (key 76, its first slot). See MountCreature.
		private const uint SummonMountKind = 53244;
		private const int SummonMountCreatureKey = 76;
		private const int SummonMountSizeScaleKey = 201;

		// the effect that ARMS a self-resurrection - `53183 AddSelfResurrectionSpell`, whose two useful slots are
		// the spell to cast on resurrect and the restore percentage.
		private const uint AddSelfResurrectionSpellKind = 53183;

		// 499 - the QUALITY/rarity tier, the same field (and the same 0-indexed ItemQuality ladder) an item template
		// carries; on a mount record it is the only field separating "Swift <horse>" from "<horse>". Read into
		// Mount.Quality - not as a speed, see Mount.Quality's remarks.
		private const uint QualityField = 0x1F3;

		// 125 - the level requirement. Verified against the independent wiki scrape: identical for every rank >= 2
		// (Runed Flesh 25/40/55/70, Pestilential Blast 20/35/50/65/80) and more complete than it - the wiki has
		// Pestilential Blast R7 at Level 0, the RDB says 80. 19,239 of 20,822 rows had no level at all, so this is
		// nearly all upside (coverage 1,583 -> 8,202).
		//
		// PRECEDENCE: the RDB LEADS on level data - over the ellatha/wiki scrapes and over captures (decided
		// 2026-07-16: rdb is leading, so if a wiki import says something else, take rdb; rdb is also leading over
		// captures). So this OVERWRITES whatever is there. The RDB and the scrapes agree on 7,135 of the 7,645 spells
		// it knows (93%), so the 185 rows it changes are a small correction to a cross-validated field.
		//
		// Nothing needs protecting from the overwrite. The create-granted kit is not encoded by pinning those spells
		// to Level 1: retail grants the necro Ice Strike (Rank 1) at create even though its requirement really is
		// level 7, and the RDB and the community scrapes agree on 7, so a pin would overwrite a correct level with a
		// sentinel. The starter kit is a capture-proven list on ClassSpell.IsStarter, independent of level, and
		// Spells.Level means only "the level requirement".
		//
		// not field 54, which the client's stat-name table also calls `Level` and which is on 20,186 records to
		// this one's 7,645 - a coverage gap that reads like a bug. It is not one. Field 54 takes 23 values
		// over the whole catalog and 19,957 of them are 1 or 80, where 125 takes 43 values that track the real
		// unlock ladder: Gate of Hell 70, every rank-6 spell 80, `Ice Strike` 7/20/35/50/65/80 across its ranks.
		// Field 54 is a content BAND (pre- vs post-cap), not a requirement, and 45 named fields is exactly how many
		// chances there are to import the wrong one - see the field-name warning in docs/rdb/spell-record-fields.md.
		private const uint LevelField = 0x07D;

		// The rank suffix the client puts on a ranked spell's name, and the level cap a re-read ladder has to stay
		// inside (`Radiance`'s bands run to 91, which is what disqualifies them - see RankLadderFromEffectBands).
		private const string RankSuffix = " (Rank ";
		private const uint MaxCharacterLevel = LevelingResolver.MaxLevel;

		// 123 - `GUI Stacking Order`, the spell's precedence within its stacking line. It only correlates with the
		// rank; the real rank is the "(Rank N)" suffix in the name.
		private const uint StackingOrderField = 0x07B;
		// 128 - `GUI Stacking Line`, class-encoded (ConanClass x 1000 + index) in the common case; see
		// Spell.GuiStackingLine for why it is carried raw.
		private const uint StackingLineField = 0x080;
		private const uint RangeField = 0x11F; // 287 - target range * 100 (Ice Strike 2500 -> 25 metres)

		// 847 - the spell's scaling attribute as a wire stat id (808 Intelligence / 810 Wisdom / 804 Strength); see
		// Spell.ScalingAttribute. A per-spell override of the client's per-class default, so most records carry none.
		private const uint ScalingAttributeField = 0x34F;
		private const uint SpellDataType = 1040005;

		// The client's ability/effect catalog (docs/rdb/rdb-type-catalog.md), 146 records. It carries the consumable
		// potion effects, which have no 1040005 record at all - see FillDurationsFromEffectCatalog.
		private const uint EffectCatalogType = 1000621;

		// the two GameAction element types that set a base recast (docs/re/gameaction-keylists.tsv). Their
		// `Change...` twins (53031 / 53069) are modifiers, not a base, and are deliberately not read here.
		private const uint SetSpellRecastTimeKind = 53226;
		private const uint SetSpellLineRecastTimeKind = 53077;

		public static async Task<(int Seen, int Inserted, int NamesSet, int CastTimesSet, int LevelsSet, int Mounts, int EffectDurations, int EffectLinks, int UnparsedElements, string UnparsedSamples)> ImportAsync(IDatabaseContext db, string rdbDir, string? cdnBase = null,
			ILogger? logger = null)
		{
			using var rdb = new RdbReader(rdbDir, cdnBase);

			// the LDB (cat 50210) roster of spell-name ids, used to recover real player spells whose 1040005
			// record embeds no name. The id set is language-independent (every localized page shares it). We collect
			// all of an id's localized names, because the dev/PvP-internal "XX"/"CTF" marker is reliable only in
			// certain languages - e.g. id 3977071 is "Bloqué" in French but "XX_Blocked" in English, so a first-page
			// (French) check would miss it. A real spell carries the marker in no language; a dev buff carries it in
			// at least one. The localized (English) display name is cribbed on later by RdbLdbNameImporter.
			var ldbSpellNames = new Dictionary<uint, List<string>>();
			foreach (var e in rdb.EntriesOfType(LdbType).Where(rdb.CanRead))
			{
				byte[] page;
				try
				{
					page = rdb.ReadDecompressed(e);
				}
				catch
				{
					continue;
				}

				if (LdbStringIndex.CategoryOf(page) != LdbStringIndex.SpellNameCategory)
					continue;

				foreach (var entry in LdbStringIndex.Parse(page))
					(ldbSpellNames.TryGetValue(entry.Id, out var names)
						? names
						: ldbSpellNames[entry.Id] = []).Add(entry.Value);
			}

			var byId = (await db.Spells.ToListAsync()).ToDictionary(s => s.Id);
			var toAdd = new List<Spell>();
			// (spellId -> stat effects) from the [2][9] region, synced into SpellStatEffects after the spells save.
			// A list, not a map keyed on (stat, period). That key was introduced (correctly) so a spell doing a thing
			// instantly and over time keeps both, but a spell routinely states several elements on the same stat and
			// period - one per level band, or plain repeats - and keying on it discarded every one but the last.
			var statEffects = new Dictionary<uint, List<ItemTemplateStatModifiers.Modifier>>();
			var spellStatModifiers = new Dictionary<uint, IReadOnlyList<ItemTemplateStatModifiers.SpellStatModifier>>();

			// Every spell record this run parsed - the scope the stat-effect delete runs over, which is deliberately
			// wider than the set that still HAS effects.
			var statEffectScope = new HashSet<uint>();
			// (summon spell id -> mount creature id + tier) from field 186, synced into Mounts after the save.
			var mounts = new Dictionary<uint, (uint CreatureId, ItemQuality? Quality)>();
			// (spell id -> pet summon params) off the 53261 element's ScriptParams string. Written onto the Spell
			// row below; this is what makes "which spells summon a pet" a catalog read instead of a hand-typed list.
			var summons = new Dictionary<uint, SummonParams>();
			// (spell id -> its SummonMount elements, in order) - carried by a mount's ride buff, joined to the mount
			// through the summon's CastNano link once every record is read.
			var summonMounts = new Dictionary<uint, List<(uint CreatureId, uint Scale, IReadOnlyList<ItemTemplateStatModifiers.Criterion> Criteria)>>();
			// the base recast, off the record's GameAction element region. Resolved only after the loop, because
			// deciding which element applies to a spell needs its GuiStackingLine, which this same loop sets.
			// `recastOwn` is what a record says when it is cast; the two `assigned` maps are what every record says
			// about a target, so a rank carrying no element of its own still inherits its family's timer.
			var recastOwn = new Dictionary<uint, List<(uint Kind, uint Target, uint Value)>>();
			var assignedBySpell = new Dictionary<uint, uint>();
			var assignedByLine = new Dictionary<uint, uint>();
			var recastDisagreements = 0;

			var seen = 0;
			var inserted = 0;
			var namesSet = 0;
			var effectLinksSet = 0;
			var unparsedElements = 0;
			var recordsWithUnparsed = 0;
			var unparsedSamples = new List<string>();
			var hateEffects = new Dictionary<uint, List<(SpellHateEffect Row, ItemTemplateStatModifiers.Criterion[] Criteria)>>();
			var areaEffects = new Dictionary<uint, List<SpellAreaEffect>>();
			var spellProcs = new Dictionary<uint, List<SpellProc>>();
			var procsSkipped = 0;

			// an area/chain link's own CONDITION run, keyed by the row it belongs to. Collected alongside the
			// rows rather than on them because `SpellAreaEffect` is the DB entity and its criteria are a child table -
			// and because the rows are delete-then-inserted, so the children have to be written in a second pass.
			var areaCriteria = new Dictionary<(uint SpellId, uint Sequence), IReadOnlyList<ItemTemplateStatModifiers.Criterion>>();
			long totalBodyBytes = 0;
			long elementBytes = 0;
			var kindsSeen = new SortedSet<uint>();
			var kindsUnregistered = new SortedSet<uint>();
			var castTimesSet = 0;
			var levelsSet = 0;
			foreach (var entry in rdb.EntriesOfType(SpellDataType))
			{
				if (entry.Size == 0 || !rdb.CanRead(entry))
					continue; // empty sentinel, or CDN-only with no reachable mirror / a negative-cached miss

				byte[] body;
				try
				{
					body = rdb.ReadDecompressed(entry);
				}
				catch
				{
					continue; // not an IOz1/zlib record we can read
				}

				if (body.Length < 12)
					continue; // too short, or a CDN miss (empty)

				var name = RdbItemImporter.ExtractName(body);
				if (string.IsNullOrEmpty(name))
				{
					// no embedded name. Recover it only if the LDB knows it as a real (non-dev) spell name;
					// insert with an empty name and let RdbLdbNameImporter crib the English name on. Otherwise it is
					// asset/aura junk and stays dropped.
					if (!ldbSpellNames.TryGetValue(entry.Id, out var ldbNames) || ldbNames.Any(IsDevMarker))
						continue;

					name = ""; // provisional: rdb-ldb-names fills the localized name (a raw name here would block that)
				}

				seen++;

				var fields = ReadIncreasingFields(body.AsSpan(12), out var runStart, out _);
				var castTime = fields.TryGetValue(CastTimeField, out var cs)
					? (ushort)Math.Min(cs * 10, ushort.MaxValue)
					: (ushort)0;
				var range = fields.TryGetValue(RangeField, out var r)
					? r / 100f
					: 0f;
				var splashRadius = fields.TryGetValue(SplashRadiusField, out var sr)
					? sr / 100f
					: 0f;
				var splashDamage = fields.TryGetValue(SplashDamageField, out var sd)
					? sd / 100f
					: 0f;
				var splashMaxTargets = fields.GetValueOrDefault(SplashMaxTargetsField);
				var channelingIntervalMs = fields.TryGetValue(ChannelingIntervalField, out var ci)
					? ci * 10
					: 0u; // centiseconds -> ms
				// hundredths of a percent, carried raw. not clamped or defaulted - the modal chance is 250
				// (2.5%) and the modal damage bonus 5000 (+50%), and the ~half of the records carrying a bare `1` are
				// spells that essentially never crit, which is a fact about them rather than a missing value.
				var criticalChanceHundredths = fields.GetValueOrDefault(SpellCriticalChanceField);
				var criticalDamageHundredths = fields.GetValueOrDefault(SpellCriticalDamageField);
				var areaRadius = 0u; // metres, filled from the area-targeting elements below
				var selfResurrectionSpell = 0u; // filled from the AddSelfResurrectionSpell element below
				var selfResurrectionPercent = 0u;
				var areaEffectSpell = 0u; // the spell that area applies - the element's KeySpell, see the loop below
				var durationMs = fields.TryGetValue(DurationField, out var du)
					? du * 10
					: 0u; // centiseconds -> ms
				var level = fields.TryGetValue(LevelField, out var lv) && lv <= byte.MaxValue
					? (byte)lv
					: (byte)0;
				var stackingLine = fields.GetValueOrDefault(StackingLineField);
				// Only the three attribute stat ids the field is ever observed to take are accepted. It is an
				// override read straight into a combat formula, so an unexpected value must land as "no override"
				// rather than as a stat id nothing scales off.
				var scalingAttribute = fields.TryGetValue(ScalingAttributeField, out var sa) && IsAttributeStat(sa)
					? sa
					: 0u;
				var stackingOrder = fields.TryGetValue(StackingOrderField, out var rk) && rk <= byte.MaxValue
					? (byte)rk
					: (byte)0;
				// carried raw, both modes in the one column - clamping the flat rows into a percent range would
				// silently invent a cost, and picking the mode is the reader's job (CombatResolver.ResolveSpellManaCost).
				var manaCost = fields.TryGetValue(ManaCostField, out var mc) && mc <= ushort.MaxValue
					? (ushort)mc
					: (ushort)0;
				var manaCostIsPercent = (ReadFlagsWord(body.AsSpan(12), runStart) >> ManaCostIsPercentBit & 1) == 1;

				// a record carrying field 186 is a mount summon, and the value is the creature it seats the
				// player on. Collected here rather than in a pass of its own precisely because it is a column lift
				// off a record this loop already decompressed and parsed.
				if (fields.TryGetValue(MountField, out var mountCreature) && mountCreature != 0)
					mounts[entry.Id] = (mountCreature, fields.TryGetValue(QualityField, out var q) && q <= (uint)ItemQuality.Legendary
						? (ItemQuality)q
						: null);

				// buff/debuff stat deltas live in the same [2][9] region as item templates. The record's kind is
				// carried through, not dropped: a spell mixes flat and percent records in one region, and reading a
				// percent one as flat turns "+2% Critical Rating" into "+200" (ItemTemplateStatModifiers).
				// the base recast. It is an ACTION the spell performs when cast - "set the recast of X" - so it
				// is filed under its target, not under the record that carries it: `Mesmeric Gaze (Rank 4)` sets the
				// recast of ranks 1-4, and `Pestilential Blast` carries no element at all, which is exactly the 0 its
				// retail tooltip shows. Only the two SETTERS are read; ChangeRecastTime / ChangeLineRecastTime are
				// modifiers on a base the client already holds (docs/re/spell-recast-source.md).
				// the ACCOUNTING check. An element the scan cannot see is a spell mechanic silently missing -
				// the whole of Gangrenous Stench's AoE was invisible this way, and no test could notice because every
				// test asserted on the elements we did parse. Counted per record and reported below, so the number is
				// something a future change has to move deliberately rather than something it can quietly grow.
				totalBodyBytes += body.Length - 12;
				foreach (var el in ItemTemplateStatModifiers.ParseElements(body.AsSpan(12)))
				{
					elementBytes += el.WidthBytes;
					kindsSeen.Add(el.Kind);
					if (GameActionTypes.Get(el.Kind) == null)
						kindsUnregistered.Add(el.Kind);
				}

				var orphans = ItemTemplateStatModifiers.UnparsedElementHeads(body.AsSpan(12));
				if (orphans.Count > 0)
				{
					unparsedElements += orphans.Count;
					recordsWithUnparsed++;
					// The count alone goes stale the moment someone has to act on it, so carry a few whole
					// coordinates - spell, byte offset, type id and the words around it are what a decode starts from.
					if (unparsedSamples.Count < 24)
						foreach (var o in orphans)
						{
							if (unparsedSamples.Count >= 24)
								break;

							var tail = string.Join(",", Enumerable.Range(0, 6).Where(i => 12 + o + 16 + i * 4 + 4 <= body.Length).Select(i => body.ReadU32Le(12 + o + 16 + i * 4)));
							unparsedSamples.Add($"spell {entry.Id} @{o} kind={body.ReadU32Le(12 + o)} sub={body.ReadU32Le(12 + o + 12)} then=[{tail}]");
						}
				}

				foreach (var element in ItemTemplateStatModifiers.ParseElements(body.AsSpan(12)))
				{
					// a pet SUMMON spells itself out in the ScriptParams of its server-side-script element -
					// `spawnHash=YU86;pointCost=2;petBuff=1366140;spellID=385781`. Lifted here for the same reason as
					// the mount above: a column read off a record this loop already has open.
					if (element.Kind == StartServerSideScryScriptWithParamsKind && SummonParams.TryParse(element.Text(GameActionTypes.KeyEventString), out var petSummon))
						summons[entry.Id] = petSummon;

					if (element.Kind == SummonMountKind && element.Value(SummonMountCreatureKey) is { } seatedOn && seatedOn != 0)
					{
						if (!summonMounts.TryGetValue(entry.Id, out var seats))
							summonMounts[entry.Id] = seats = [];
						seats.Add((seatedOn, element.Value(SummonMountSizeScaleKey) ?? 0, [.. element.Criteria]));
					}

					// a SELF-RESURRECTION offer. `53183 AddSelfResurrectionSpell` names the spell to cast on
					// resurrect (the shared KeySpell slot) and the percentage of the character it restores, and the
					// four spells that carry it are the family the potion and the three Elixirs of Resurgence apply.
					// Lifted here for the same reason as the summon above: two columns off a record already open.
					if (element.Kind == AddSelfResurrectionSpellKind)
					{
						selfResurrectionSpell = element.Value(GameActionTypes.KeySpell) ?? 0;
						selfResurrectionPercent = element.Value(GameActionTypes.KeySelfResurrectionPercent) ?? 0;
					}

					// what the spell does to its target's threat list: the taunts and detaunts.
					if (GameActionTypes.HateKinds.Contains(element.Kind))
					{
						if (!hateEffects.TryGetValue(entry.Id, out var hates))
							hateEffects[entry.Id] = hates = [];
						hates.Add((new SpellHateEffect
						{
							SpellId = entry.Id,
							Sequence = (uint)hates.Count,
							Kind = element.Kind,
							Amount = (int)(element.Value(GameActionTypes.KeyHateAdd) ?? element.Value(GameActionTypes.KeyHateModify) ?? element.Value(GameActionTypes.KeyComboHateAmount) ?? 0),
							HateType = (int)(element.Value(GameActionTypes.KeyHateType) ?? uint.MaxValue)
						}, [.. element.Criteria]));
					}

					// the AoE blast radius. It is an area-TARGETING element's Radius key, not a property field -
					// which is why the field run has none. Largest wins on a record carrying several (a cone plus a
					// ring): the radius the spell can reach is the outer one.
					if (GameActionTypes.AreaTargetKinds.Contains(element.Kind))
					{
						if (element.Value(GameActionTypes.KeyRadius) is { } radius)
							areaRadius = Math.Max(areaRadius, radius);

						// the area application whole, one row per element, rather than the single radius the
						// parent column can hold. A spell states several - `Gangrenous Stench` two (one instant, one
						// every 4 s), `Flesh to Worms` five - and the one a collapse would drop is the aura.
						// `Fixed2d6` is the PERIOD in centiseconds; 0 means the area is applied once, at cast.
						if (element.Value(GameActionTypes.KeySpell) is { } appliedSpell && appliedSpell != 0 && appliedSpell != entry.Id)
						{
							var list = areaEffects.TryGetValue(entry.Id, out var existingAreas)
								? existingAreas
								: areaEffects[entry.Id] = [];

							areaCriteria[(entry.Id, (uint)list.Count)] = [.. element.Criteria];
							list.Add(new SpellAreaEffect
							{
								SpellId = entry.Id,
								Sequence = (uint)list.Count,
								Kind = element.Kind,
								EffectSpellId = appliedSpell,
								RadiusMetres = element.Value(GameActionTypes.KeyRadius) ?? 0,
								MaxTargets = element.Value(KeyMaxTargets) ?? 0,
								PeriodCentiseconds = element.Fixed2d6,
								Repeats = (int)element.Fixed2d5
							});
						}

						// The same element also names what to apply inside that radius, and dropping it is why a
						// castable with no duration of its own was sent to the client as its own buff. `Life Leech`
						// (220979) carries `FilteredAreaFormula(88=220980, 11=5)`: the castable states cast time, mana
						// and recast, and 220980 is the record that actually lands - 6.5 s, ticking every 3 s. Applying
						// the CASTABLE means a zero-duration buff, which the client REJECTS outright:
						// `ERROR: GameCode.Magic - CoreMagicHolder::ActivateBuff 220979 remaining time 0` (in-client,
						// 2026-08-09). Both halves of the tooltip come off this pair - the top block is the castable,
						// the "Duration 6.5 seconds" block is the spell named here.
						//
						// First non-zero wins rather than largest: unlike a radius these are not comparable magnitudes,
						// and a record carrying two area elements applies two different spells - which needs its own
						// model, not a silent pick. Self-references are skipped (a spell is not its own effect).
						if (areaEffectSpell == 0 && element.Value(GameActionTypes.KeySpell) is { } applied && applied != 0 && applied != entry.Id)
							areaEffectSpell = applied;
					}

					// `CastNano` - "also run spell X" - is the third kind of effect link, and until now it was read
					// only for item templates (`Item.OnUseSpell`) and ignored on spells. 11,077 elements across the
					// catalog, and dropping them left effect records imported and unreachable: `Gangrenous Stench`'s
					// 221069 chains to 3963058 `Physical Wrack`, whose four -1000 rows are the "-10% Slashing / Piercing
					// / Crushing / Poison" its in-client tooltip shows, and nothing in the DB could get from one to the
					// other. 26 spells reference 3963058; 6 reached it, and the 20 that did not all reach it this way.
					//
					// Filed as a LINK rather than folded into `Spell.EffectSpell`: an area element says "apply X to
					// everyone in a radius" and a `CastNano` says "also run X", and one column cannot hold which. The
					// row's own `Kind` is what keeps them apart, with the area columns 0 because this link states none.
					if (element.Kind == AddProcKind)
					{
						if (TryReadProc(entry.Id, element) is { } proc)
						{
							var procs = spellProcs.TryGetValue(entry.Id, out var existingProcs) ? existingProcs : spellProcs[entry.Id] = [];
							proc.Sequence = procs.Count;
							procs.Add(proc);
						}
						else
							procsSkipped++;
					}

					if (element.Kind == CastNanoKind && element.Value(GameActionTypes.KeyValue) is { } chained && chained != 0 && chained != entry.Id)
					{
						var links = areaEffects.TryGetValue(entry.Id, out var existingLinks)
							? existingLinks
							: areaEffects[entry.Id] = [];

						areaCriteria[(entry.Id, (uint)links.Count)] = [.. element.Criteria];
						links.Add(new SpellAreaEffect
						{
							SpellId = entry.Id,
							Sequence = (uint)links.Count,
							Kind = element.Kind,
							EffectSpellId = chained,
							// The element's own 0x2d6, carried faithfully like every other link's - but a consumer
							// must not read a periodic CHAIN as an aura: an aura re-applies an area, and this row has
							// no area to re-apply. `SpellAreaCatalog` splits on the kind before it splits on the period.
							PeriodCentiseconds = element.Fixed2d6,
							// And the other half of the pair: an interval alone cannot say whether it is a
							// cadence or a delay, and `Repeats` can - -1 re-runs, 1 runs once after it.
							Repeats = (int)element.Fixed2d5
						});
					}

					var value = element.Value(GameActionTypes.KeyValue) ?? 0;
					uint target;
					if (element.Kind == SetSpellRecastTimeKind)
						target = element.Value(GameActionTypes.KeySpell) ?? 0;
					else if (element.Kind == SetSpellLineRecastTimeKind)
						target = element.Value(GameActionTypes.KeyLine) ?? 0;
					else
						continue;

					if (value == 0 || target == 0)
						continue;

					(recastOwn.TryGetValue(entry.Id, out var mine)
						? mine
						: recastOwn[entry.Id] = []).Add((element.Kind, target, value));

					// Records disagree about a target - 338 spells and 12 lines are named with two different
					// values, because a rank arms its whole family and the ranks do not share a number (Embodiment
					// of Terror: rank 1's own record says 90 s, rank 2's says 80 s for that same rank 1). The
					// resolution below prefers what the spell's own record says, so this map only ever decides for
					// a spell that carries no element at all, and there the longest wins: under-gating a cast is
					// the failure that matters.
					var map = element.Kind == SetSpellRecastTimeKind
						? assignedBySpell
						: assignedByLine;
					if (map.TryGetValue(target, out var existing))
					{
						if (existing != value)
							recastDisagreements++;
						if (existing >= value)
							continue;
					}

					map[target] = value;
				}

				// Every record parsed is scoped for the stat-effect sync below, not just those that still yield
				// effects. Keying the delete off the RESULTS means a spell whose list becomes empty - because
				// the parse got stricter - keeps its old rows for ever, so a change that REMOVES bad data would leave
				// the bad data sitting there. Same lesson, same shape, as RdbFeatImporter's effect sync.
				statEffectScope.Add(entry.Id);

				// the spell-scoped stat modifiers - kinds 53054/53062, "make spell X (or every rank of line L)
				// crit harder / cost less mana / cast faster". These do not target the carrier, so `SpellStatEffects`
				// - which is keyed by the carrier with the carrier as the SUBJECT - had nowhere to put the target and
				// dropped it, leaving a stat and a magnitude that named nothing. Same parser and same shape as the
				// feat half; see SpellSpellStatModifier for why it is one mechanism with two sources.
				var spellMods = ItemTemplateStatModifiers.ParseSpellStatModifiers(body);
				if (spellMods.Count > 0)
					spellStatModifiers[entry.Id] = spellMods;

				var mods = ItemTemplateStatModifiers.ParseSpellStatEffects(body.AsSpan(12));
				if (mods.Count > 0)
					// Every element, in record order, one row each - see SpellStatEffect for why a (stat, period) key
					// loses data and how a consumer resolves the set this gives it.
					statEffects[entry.Id] = [.. mods];

				summons.TryGetValue(entry.Id, out var summon);

				if (!byId.TryGetValue(entry.Id, out var spell))
				{
					spell = new Spell
					{
						Id = entry.Id,
						Name = name,
						CastTime = castTime,
						Range = range,
						SplashRadius = splashRadius,
						SplashDamage = splashDamage,
						SplashMaxTargets = splashMaxTargets,
						ChannelingIntervalMs = channelingIntervalMs,
						CriticalChanceHundredths = criticalChanceHundredths,
						CriticalDamageHundredths = criticalDamageHundredths,
						AreaRadius = areaRadius,
						EffectSpell = areaEffectSpell,
						DurationMs = durationMs,
						Level = level,
						GuiStackingOrder = stackingOrder,
						GuiStackingLine = stackingLine,
						ScalingAttribute = scalingAttribute,
						ManaCost = manaCost,
						ManaCostIsPercent = manaCostIsPercent,
						SummonSpawnHash = summon?.Token,
						SummonIsCompanion = summon?.Companion ?? false,
						SummonPetBuff = summon?.PetBuff,
						SummonPointCost = summon?.PointCost
					};
					byId[entry.Id] = spell;
					toAdd.Add(spell);
					inserted++;
					if (!string.IsNullOrEmpty(name)) // an LDB-recovered row is inserted nameless (filled later)
						namesSet++;
					if (level != 0)
						levelsSet++;
					if (castTime != 0)
						castTimesSet++;
					continue;
				}

				// never clobber an existing (possibly LDB-cribbed) name with the empty provisional name a
				// nameless-record recovery carries.
				if (!string.IsNullOrEmpty(name) && spell.Name != name)
				{
					spell.Name = name;
					namesSet++;
				}

				if (spell.CastTime != castTime)
				{
					spell.CastTime = castTime;
					castTimesSet++;
				}

				spell.Range = range;
				spell.SplashRadius = splashRadius;
				spell.SplashDamage = splashDamage;
				spell.SplashMaxTargets = splashMaxTargets;
				spell.ChannelingIntervalMs = channelingIntervalMs;
				spell.CriticalChanceHundredths = criticalChanceHundredths;
				spell.CriticalDamageHundredths = criticalDamageHundredths;
				spell.AreaRadius = areaRadius;
				spell.DurationMs = durationMs;

				// A captured effect link wins - it is what retail actually sent for that cast, and `CaptureSpellImporter`
				// pairs cast to effect by identical name, which only covers same-name pairs. The RDB states the link on
				// the area element for every AoE spell, so this fills the gap rather than replacing the capture. (The
				// class comment above says EffectSpell "stays untouched"; that was true while the only source was
				// captures, and the ordering - SpellsModule before RdbSpellsModule - would otherwise let this clobber it.)
				if (spell.EffectSpell == 0 && areaEffectSpell != 0)
				{
					spell.EffectSpell = areaEffectSpell;
					effectLinksSet++;
				}

				// The RDB leads on level, over both the scrapes and the captures (see LevelField).
				if (level != 0 && spell.Level != level)
				{
					spell.Level = level;
					levelsSet++;
				}

				// Both stacking fields are set unconditionally, unlike level: the RDB is their only source, so there is
				// no other value to defer to and a 0 here means the record genuinely carries none.
				spell.GuiStackingOrder = stackingOrder;
				spell.GuiStackingLine = stackingLine;
				spell.ScalingAttribute = scalingAttribute;
				spell.ManaCost = manaCost;
				spell.ManaCostIsPercent = manaCostIsPercent;

				// set unconditionally, like the stacking fields - the RDB is the only source, and a record with
				// no summon element genuinely is not a summon.
				spell.SummonSpawnHash = summon?.Token;
				spell.SummonIsCompanion = summon?.Companion ?? false;
				spell.SummonPetBuff = summon?.PetBuff;
				spell.SummonPointCost = summon?.PointCost;

				// set unconditionally for the same reason as the summon fields - the RDB is the only source, and
				// a spell with no AddSelfResurrectionSpell element genuinely arms no resurrection. null rather than 0
				// so "arms one" is a question the column answers by itself.
				spell.SelfResurrectionSpell = selfResurrectionSpell == 0 ? null : selfResurrectionSpell;
				spell.SelfResurrectionPercent = selfResurrectionSpell == 0 ? null : selfResurrectionPercent;
			}

			var ladderLevelsSet = RankLadderFromEffectBands(byId, statEffects, logger);

			// apply the recast now that every row's GuiStackingLine is set. The spell's own record leads - it
			// is that spell's own statement about itself, and it is what the retail tooltip shows - and a record
			// naming the spell (or its line) from outside only fills in for a rank that carries no element, which is
			// how `Unimaginable Terror` rank 1 inherits the 45 s its rank-2 sibling arms on their shared line.
			// Never CLEARED, only set: a combo's recast comes from the ellatha list instead (no combo record carries
			// either element), so zeroing the column here would wipe it.
			var recastsSet = 0;
			foreach (var spell in byId.Values)
			{
				var recast = 0u;
				if (recastOwn.TryGetValue(spell.Id, out var own))
					foreach (var (kind, target, value) in own)
						if ((kind == SetSpellRecastTimeKind && target == spell.Id) ||
						    (kind == SetSpellLineRecastTimeKind && target == spell.GuiStackingLine))
							recast = value;

				if (recast == 0)
					recast = assignedBySpell.GetValueOrDefault(spell.Id);
				if (recast == 0 && spell.GuiStackingLine != 0)
					recast = assignedByLine.GetValueOrDefault(spell.GuiStackingLine);

				if (recast == 0 || spell.RecastCentiseconds == recast)
					continue;

				spell.RecastCentiseconds = recast;
				recastsSet++;
			}

			var effectDurations = FillDurationsFromEffectCatalog(rdb, byId, logger);

			if (toAdd.Count > 0)
				db.Spells.AddRange(toAdd);
			await db.SaveChangesAsync();

			var classSpellsAdded = await SyncClassMembership(db, byId.Values, logger);

			// sync the SpellStatEffect rows now that every affected spell exists (FK). Delete-then-insert per
			// spell is idempotent and matches the region being authoritative for a spell's stat deltas.
			var affected = statEffectScope.ToList();
			var stale = await db.SpellStatEffects.Where(e => affected.Contains(e.SpellId)).ToListAsync();
			if (stale.Count > 0)
				db.SpellStatEffects.RemoveRange(stale);

			// The effect CRITERIA are deleted EXPLICITLY, and must be - the `on DELETE CASCADE` on their FK never
			// fires here. The effect rows above are removed and re-added with the same (SpellId, Sequence) key in one
			// unit of work, and EF collapses a delete-then-add of one key into an UPDATE: no DELETE statement ever
			// reaches SQLite, so no cascade runs.
			//
			// Relying on that cascade makes this importer non-idempotent: the criteria insert below would work only on
			// the run that first populates the table, and every later run would die on
			// `unique constraint failed: SpellStatEffectCriteria.SpellId, Sequence, Pos`. A cascade you cannot observe
			// is not a cascade, so the delete is explicit here, like its siblings below.
			var staleCriteria = await db.SpellStatEffectCriteria.Where(c => affected.Contains(c.SpellId)).ToListAsync();
			if (staleCriteria.Count > 0)
				db.SpellStatEffectCriteria.RemoveRange(staleCriteria);

			// same delete-then-insert scoped to every record parsed, for the same reason as the stat effects -
			// keying the delete off the RESULTS would let a spell whose area list becomes empty keep its old rows for
			// ever, so a change that REMOVES bad data would leave the bad data sitting there.
			var staleAreaCriteria = await db.SpellAreaEffectCriteria.Where(c => affected.Contains(c.SpellId)).ToListAsync();
			if (staleAreaCriteria.Count > 0)
				db.SpellAreaEffectCriteria.RemoveRange(staleAreaCriteria);

			var staleAreas = await db.SpellAreaEffects.Where(a => affected.Contains(a.SpellId)).ToListAsync();
			if (staleAreas.Count > 0)
				db.SpellAreaEffects.RemoveRange(staleAreas);

			// The threat changes, on the same delete-then-insert, their conditions explicitly first.
			db.SpellHateEffectCriteria.RemoveRange(await db.SpellHateEffectCriteria.Where(c => affected.Contains(c.SpellId)).ToListAsync());
			db.SpellHateEffects.RemoveRange(await db.SpellHateEffects.Where(h => affected.Contains(h.SpellId)).ToListAsync());
			var affectedHates = hateEffects.Where(h => statEffectScope.Contains(h.Key)).SelectMany(h => h.Value).ToList();
			db.SpellHateEffects.AddRange(affectedHates.Select(h => h.Row));
			logger?.LogInformation("RdbSpellImporter: {Rows} threat changes over {Spells} spells.", affectedHates.Count, affectedHates.Select(h => h.Row.SpellId).Distinct().Count());

			// The buff-carried procs, on the same delete-then-insert scoped to every record parsed.
			var staleProcs = await db.SpellProcs.Where(p => affected.Contains(p.SpellId)).ToListAsync();
			if (staleProcs.Count > 0)
				db.SpellProcs.RemoveRange(staleProcs);
			var affectedSet = affected.ToHashSet();
			var procRows = 0;
			foreach (var (carrierId, list) in spellProcs)
			{
				if (!affectedSet.Contains(carrierId))
					continue;

				db.SpellProcs.AddRange(list);
				procRows += list.Count;
			}

			logger?.LogInformation("RdbSpellImporter: {Rows} buff-carried proc rows; {Skipped} AddProc element(s) skipped for criteria other than feat gates.", procRows, procsSkipped);

			// the spell-scoped stat modifiers, on the same delete-then-insert scoped to every record parsed and
			// for the same reason - keying the delete off the RESULTS would let a spell whose modifier list becomes
			// empty keep its old rows for ever.
			// Their criteria go explicitly, for the reason the effect criteria above do: a delete-then-add of one key
			// collapses to an UPDATE, and the FK cascade never fires.
			var staleModCriteria = await db.SpellSpellStatModifierCriteria.Where(c => affected.Contains(c.SpellId)).ToListAsync();
			if (staleModCriteria.Count > 0)
				db.SpellSpellStatModifierCriteria.RemoveRange(staleModCriteria);
			var staleMods = await db.SpellSpellStatModifiers.Where(m => affected.Contains(m.SpellId)).ToListAsync();
			if (staleMods.Count > 0)
				db.SpellSpellStatModifiers.RemoveRange(staleMods);
			var spellModRows = 0;
			var pendingModCriteria = new List<SpellSpellStatModifierCriterion>();
			foreach (var (carrierId, list) in spellStatModifiers)
				for (var i = 0; i < list.Count; i++)
				{
					// The kind picks the target column - a line under 53062, a single spell under 53054 - exactly as it
					// does on FeatSpellStatModifier. Never both.
					var isLine = list[i].Kind == ItemTemplateStatModifiers.SpellLineStatModifierKind;
					db.SpellSpellStatModifiers.Add(new SpellSpellStatModifier
					{
						SpellId = carrierId,
						Sequence = i,
						TargetSpellId = isLine ? null : list[i].TargetId,
						TargetSpellLineId = isLine ? list[i].TargetId : null,
						StatId = list[i].Stat,
						Value = list[i].Value,
						PercentHundredths = list[i].PercentHundredths,
						EffectKind = list[i].Kind
					});
					spellModRows++;

					// A passive's per-rank rows are told apart only by these (`Ring of Fire`: HasFeat rank n, HasNotFeat
					// rank n+1). Collected and written after the modifiers, like the effect criteria.
					var run = list[i].Criteria ?? [];
					for (var c = 0; c < run.Count; c++)
					{
						pendingModCriteria.Add(new SpellSpellStatModifierCriterion
						{
							SpellId = carrierId,
							Sequence = i,
							Pos = (uint)c,
							CriterionId = run[c].Id,
							Value = run[c].Value,
							Operator = run[c].Operator
						});
					}
				}
			var areaRows = 0;
			var chainRows = 0;
			var pendingAreaCriteria = new List<SpellAreaEffectCriterion>();
			foreach (var (_, rows) in areaEffects)
				foreach (var row in rows)
				{
					db.SpellAreaEffects.Add(row);
					if (row.Kind == CastNanoKind)
						chainRows++;
					else
						areaRows++;

					// the link's condition run. On a rank table this is the whole mechanic - each edge is
					// gated on `MustHavePassiveAbilityRunning <the rank below>`, which is what turns ten alternatives
					// into a one-rank-per-proc upgrade ladder. Same second-pass rule as the stat-effect criteria: the
					// parent rows are delete-then-inserted and the FK cascades, so a child added now is lost silently.
					if (!areaCriteria.TryGetValue((row.SpellId, row.Sequence), out var conditions))
						continue;

					for (var c = 0; c < conditions.Count; c++)
					{
						pendingAreaCriteria.Add(new SpellAreaEffectCriterion
						{
							SpellId = row.SpellId,
							Sequence = row.Sequence,
							Pos = (uint)c,
							CriterionId = conditions[c].Id,
							Value = conditions[c].Value,
							Operator = conditions[c].Operator
						});
					}
				}
			var effectRows = 0;
			var pendingCriteria = new List<SpellStatEffectCriterion>();
			foreach (var (spellId, mods) in statEffects)
				for (var i = 0; i < mods.Count; i++)
				{
					var effect = mods[i];
					db.SpellStatEffects.Add(new SpellStatEffect
					{
						SpellId = spellId,
						Sequence = (uint)i,
						StatId = (CharacterStatId)effect.StatId,
						PeriodCentiseconds = effect.PeriodCentiseconds,
						EffectKind = effect.Kind,
						Amount = (int)effect.WireAmount,
						// Null on every kind that states one number rather than a range.
						MaxAmount = effect.MaxAmount,
						// Non-null only on 53189, where Amount is a percentage of this stat rather than a quantity
						// in StatId's units.
						SourceStatId = (CharacterStatId?)effect.SourceStatId,
						// Null on every kind but the interpolated families.
						HighAmount = effect.Ramp?.HighValue,
						MaxHighAmount = effect.MaxRamp?.HighValue,
						LowLevel = effect.Ramp?.LowLevel,
						HighLevel = effect.Ramp?.HighLevel
					});
					effectRows++;

					// the element's CONDITIONS, verbatim and in order. The run is a postfix expression, so
					// `Pos` is load-bearing rather than cosmetic. Stored including operators nothing can evaluate yet -
					// dropping those would make the table look complete while deciding the condition is absent.
					//
					// COLLECTED here and written in a second SaveChanges below, not added now: the effect rows are
					// delete-then-inserted and the criterion FK cascades, so inserting a child in the same unit of
					// work as its parent's delete loses every row silently - the importer reported 32,189 written and
					// the table held 0.
					for (var c = 0; c < (effect.Criteria?.Count ?? 0); c++)
					{
						var criterion = effect.Criteria![c];
						pendingCriteria.Add(new SpellStatEffectCriterion
						{
							SpellId = spellId,
							Sequence = (uint)i,
							Pos = (uint)c,
							CriterionId = criterion.Id,
							Value = criterion.Value,
							Operator = criterion.Operator
						});
					}
				}

			// the mount catalog is wholly DERIVED from field 186, so the RDB is authoritative for the table as a
			// whole - a row whose record no longer carries the field is gone, not stale. Rows whose summon spell did
			// not make it into the catalog (a nameless dev record) are dropped rather than inserted as an FK orphan.
			var stillThere = await db.Mounts.ToListAsync();
			foreach (var row in stillThere.Where(m => !mounts.ContainsKey(m.Id)))
				db.Mounts.Remove(row);
			var mountRows = stillThere.ToDictionary(m => m.Id);
			var mountsWritten = 0;
			foreach (var (spellId, (creatureId, quality)) in mounts)
			{
				if (!byId.ContainsKey(spellId))
					continue; // the summon spell is not catalogued (nameless dev record) - Mount.Id FKs Spells

				if (!mountRows.TryGetValue(spellId, out var row))
					db.Mounts.Add(new Mount
					{
						Id = spellId,
						CreatureId = creatureId,
						Quality = quality
					});
				else
				{
					row.CreatureId = creatureId;
					row.Quality = quality;
				}

				mountsWritten++;
			}

			await db.SaveChangesAsync();

			// Each mount's creatures, off its ride buff: the summon's CastNano link whose target carries SummonMount
			// elements. Rebuilt whole, after the Mounts rows they hang off are saved - a Remove + Add of one key is an
			// UPDATE to EF, so the old rows go first and in their own save.
			db.MountCreatures.RemoveRange(await db.MountCreatures.ToListAsync());
			await db.SaveChangesAsync();
			var mountCreatureRows = 0;
			foreach (var spellId in mounts.Keys.Where(byId.ContainsKey))
			{
				var rideBuffs = (areaEffects.GetValueOrDefault(spellId) ?? [])
					.Where(l => l.Kind == CastNanoKind && summonMounts.ContainsKey(l.EffectSpellId))
					.Select(l => l.EffectSpellId)
					.Distinct()
					.ToList();
				if (rideBuffs.Count != 1)
					throw new InvalidDataException(
						$"Mount {spellId}: expected one ride buff carrying SummonMount among its CastNano links, found {rideBuffs.Count}.");

				var sequence = 0u;
				foreach (var (creatureId, scale, criteria) in summonMounts[rideBuffs[0]])
				{
					var (required, excluded) = RidingGate(spellId, criteria);
					db.MountCreatures.Add(new MountCreature
					{
						MountId = spellId,
						Sequence = sequence++,
						CreatureId = creatureId,
						Scale = scale,
						RequiredFeatId = required,
						ExcludedFeatId = excluded
					});
					mountCreatureRows++;
				}
			}

			await db.SaveChangesAsync();
			logger?.LogInformation("RdbSpellImporter: {Rows} mount creature rows from the ride buffs' SummonMount elements.", mountCreatureRows);

			// The effects now exist, so their conditions can reference them.
			db.SpellStatEffectCriteria.AddRange(pendingCriteria);
			db.SpellAreaEffectCriteria.AddRange(pendingAreaCriteria);
			db.SpellSpellStatModifierCriteria.AddRange(pendingModCriteria);
			db.SpellHateEffectCriteria.AddRange(affectedHates.SelectMany(h => h.Criteria.Select((c, pos) => new SpellHateEffectCriterion
			{
				SpellId = h.Row.SpellId,
				Sequence = h.Row.Sequence,
				Pos = (uint)pos,
				CriterionId = c.Id,
				Value = c.Value,
				Operator = c.Operator
			})));
			await db.SaveChangesAsync();
			logger?.LogInformation("RdbSpellImporter: {Rows} spell stat-modifier CRITERIA.", pendingModCriteria.Count);
			var criterionRows = pendingCriteria.Count;
			var areaCriterionRows = pendingAreaCriteria.Count;

			logger?.LogInformation(
				"RdbSpellImporter: {Seen} named spell records, {Inserted} new, {NamesSet} names set, {CastTimesSet} cast times set, {StatSpells} spells with {StatRows} stat effects, {Mounts} mounts, {Recasts} recasts set ({Disagreements} cross-record disagreements), {ClassSpells} class<->spell rows, {EffectDurations} durations from the effect catalog, {EffectLinks} effect links from the area elements, {LadderLevels} rank levels re-read from the effect bands; {UnparsedElements} UNPARSED element head(s) across {RecordsWithUnparsed} record(s){UnparsedSamples}; element bytes {ElementBytes}/{TotalBytes}, {Kinds} distinct kinds ({Unreg} unregistered), {AreaRows} area-effect rows, {ChainRows} CastNano chain rows, {CriterionRows} effect CRITERIA, {AreaCriterionRows} area/chain CRITERIA.",
				seen, inserted, namesSet, castTimesSet, statEffects.Count, effectRows, mountsWritten, recastsSet, recastDisagreements, classSpellsAdded, effectDurations, effectLinksSet, ladderLevelsSet, unparsedElements, recordsWithUnparsed,
				unparsedSamples.Count == 0 ? "" : " - " + string.Join(" | ", unparsedSamples), elementBytes, totalBodyBytes, kindsSeen.Count, kindsUnregistered.Count, areaRows, chainRows, criterionRows, areaCriterionRows);
			return (seen, inserted, namesSet, castTimesSet, levelsSet + ladderLevelsSet, mountsWritten, effectDurations, effectLinksSet, unparsedElements,
				$"bytes {elementBytes}/{totalBodyBytes} ({100.0 * elementBytes / Math.Max(totalBodyBytes, 1):F1}% in elements), {kindsSeen.Count} kinds, {kindsUnregistered.Count} unregistered, {areaRows} area-effect rows, {chainRows} CastNano chain rows, {spellModRows} spell-scoped stat modifier rows, {criterionRows} effect criteria, {areaCriterionRows} area/chain criteria");
		}

		/// <summary>
		///     The per-rank level LADDER, re-read from the effect ramp bands for the families where
		///     <see cref="LevelField" /> provably is not one.
		/// </summary>
		/// <remarks>
		///     A spell family's ranks unlock at SPACED levels - <c>Ice Strike</c> 7/20/35/50/65/80 - and field 125
		///     states that ladder for 97 of the catalog's 124 class-spell rank families. For three of them it states
		///     no ladder at all: every rank of <c>Chill</c> reads 7, every rank of <c>Infestation</c> reads 2, and
		///     <c>Lifestrike</c>'s five ranks read 2/3/4/4/4. A character dinging to that one level was then taught
		///     the whole family in a single ding - ranks whose own numbers are written for level 75-80 included, which
		///     <c>SpellEffectBands</c> then clamps onto a level-4 caster.
		///     <para>
		///         The record states the ladder a second time, and correctly: an <c>InterpolatedHit</c> ramp is banded
		///         by level (keys 172/173), and the band a rank's numbers open at is that rank's unlock level.
		///         Measured over the families whose field-125 ladder is intact the two agree exactly - <c>Ice
		///         Strike</c> 7/20/35/50/65/80, <c>Pestilential Blast</c> 1/20/35/50/65/80, <c>Flesh to Worms</c>
		///         2/25/40/55/70, <c>Frost Blast</c> 16/30/45/60/75, <c>Blasphemous Ruin</c> 14/35/50/65/80. Where
		///         they disagree an independent scrape backs the BAND: ellatha rates <c>Lifestrike</c> rank 1 and
		///         <c>Chill</c> rank 1 at level 15, exactly where their rank-1 bands open and 8 levels above where
		///         field 125 puts the whole of Chill.
		///     </para>
		///     <para>
		///         The band is not a general level source and is deliberately not used as one - it agrees with
		///         field 125 on only 46% of the rank spells carrying both, because a ramp may legitimately open at 1
		///         (a buff that scales from the first level it is castable). It is consulted only where field 125 has
		///         DISQUALIFIED itself by collapsing ranks, and only where the bands then answer completely,
		///         monotonically, inside the level cap and with more distinct levels than the field managed. Over the
		///         whole catalog that is those three families and nothing else; the other 20 collapsed families have
		///         no second source and keep the field's answer - <c>--report spell-level-ladder</c> lists them.
		///     </para>
		/// </remarks>
		/// <summary>
		///     A SummonMount element's condition as the feat it requires and the feat it excludes. The shipped buffs
		///     gate on nothing but <c>HasFeat</c> and <c>HasNotFeat</c>, alone or ANDed; anything else would be a
		///     condition MountCreature cannot hold, so it stops the import rather than seating every rider on it.
		/// </summary>
		private static (uint? Required, uint? Excluded) RidingGate(uint mountId, IReadOnlyList<ItemTemplateStatModifiers.Criterion> criteria)
		{
			uint? required = null, excluded = null;
			foreach (var c in criteria)
			{
				switch ((CriteriaOperator)c.Operator)
				{
					case CriteriaOperator.HasFeat when required == null:
						required = c.Value;
						break;
					case CriteriaOperator.HasNotFeat when excluded == null:
						excluded = c.Value;
						break;
					case CriteriaOperator.And:
						break;
					default:
						throw new InvalidDataException(
							$"Mount {mountId}: a SummonMount condition this model cannot hold ({c.Id}/{c.Value}/{c.Operator}).");
				}
			}

			return (required, excluded);
		}

		private static int RankLadderFromEffectBands(Dictionary<uint, Spell> byId, Dictionary<uint, List<ItemTemplateStatModifiers.Modifier>> statEffects, ILogger? logger)
		{
			var families = new Dictionary<string, List<(Spell Spell, int Rank)>>(StringComparer.Ordinal);
			foreach (var spell in byId.Values)
			{
				if (RankOf(spell.Name) is not { } ranked)
					continue;

				(families.TryGetValue(ranked.Family, out var members)
					? members
					: families[ranked.Family] = []).Add((spell, ranked.Rank));
			}

			var changed = 0;
			foreach (var (family, members) in families)
			{
				// Field 125 has to have spoken for the whole family before its silence on one rank can be read as a
				// collapse, and it has to name FEWER levels than there are ranks - that is what disqualifies it.
				if (members.Any(m => m.Spell.Level == 0))
					continue;

				var byRank = members.GroupBy(m => m.Rank).OrderBy(g => g.Key).ToList();
				var fieldLevels = members.Select(m => (int)m.Spell.Level).Distinct().Count();
				if (fieldLevels >= byRank.Count)
					continue;

				// ...and the bands have to answer for every rank, with one answer per rank, inside the level cap. A
				// record carrying no banded effect is silent rather than dissenting - several of these families ship
				// two ids per rank where only one holds the ramp - so it is the ids that do answer that have to agree.
				var ladder = new List<uint>(byRank.Count);
				foreach (var rank in byRank)
				{
					var lows = rank.Select(m => BandOpensAt(statEffects, m.Spell.Id)).Where(l => l is > 0).Distinct().ToList();
					if (lows is [{ } low] && low <= MaxCharacterLevel)
						ladder.Add(low);
					else
						break;
				}

				if (ladder.Count != byRank.Count)
					continue;

				// A ladder never steps down with rank, and it is only worth taking if it separates more ranks than the
				// field did - otherwise the two are the same statement and the field is the established one.
				if (ladder.Zip(ladder.Skip(1)).Any(p => p.Second < p.First) || ladder.Distinct().Count() <= fieldLevels)
					continue;

				var before = string.Join("/", byRank.Select(r => r.First().Spell.Level));
				foreach (var (rank, low) in byRank.Zip(ladder))
					foreach (var (spell, _) in rank)
					{
						if (spell.Level == low)
							continue;

						spell.Level = (byte)low;
						changed++;
					}

				logger?.LogInformation("RdbSpellImporter: '{Family}' ranks re-leveled {Before} -> {After} from the effect ramp bands (field {Field} states no ladder for it).",
					family, before, string.Join("/", ladder), LevelField);
			}

			return changed;
		}

		/// <summary>
		///     The level a spell's numbers OPEN at: the lowest ramp low-level over its effects that is above 1,
		///     falling back to the lowest of all when every one of them is 1.
		/// </summary>
		/// <remarks>
		///     Lowest, not highest, and the difference is the whole rule. A record carries one of two shapes, and
		///     reading the highest is right for one and reads the CEILING on the other:
		///     <list type="bullet">
		///         <item>
		///             one band - <c>Ice Strike (Rank 1)</c> states <c>{7}</c> and is rated 7. Highest and lowest
		///             agree.
		///         </item>
		///         <item>
		///             a STEPPED ramp of four or five - <c>Radiance (Rank 2)</c> states
		///             <c>{1, 30, 35, 40, 45}</c> and is rated <b>30</b>. The <c>1</c> is a floor entry and the 45 is
		///             where the rank is superseded, so the rank's own level is the second step.
		///         </item>
		///     </list>
		///     Measured over the 406 rank spells that carry a band at all, this reproduces <c>Spells.Level</c> on
		///     <b>263</b> against the highest reading's 202 - and the split is entirely by shape: on the 92 records
		///     with four or five bands it is right 71 times and the highest reading twice.
		///     <para>
		///         Which is what turns eleven collapsed families into a repair rather than a residue. Each of them
		///         states ranks 2..N at exactly <c>Spells.Level</c> - four or five control points per family, 40-odd
		///         in all - and then supplies the one rung field 125 lacks: <c>Radiance</c> reads 15/30/45/60/75
		///         where the field reads 30/30/45/60/75, <c>Gelid Bones</c> 10/25/40/55/70 against 25/25/40/55/70.
		///         Rank 1 lands below rank 2 every time.
		///     </para>
		/// </remarks>
		private static uint? BandOpensAt(Dictionary<uint, List<ItemTemplateStatModifiers.Modifier>> statEffects, uint spellId)
		{
			if (!statEffects.TryGetValue(spellId, out var mods))
				return null;

			uint? lowest = null;
			uint? aboveFloor = null;
			foreach (var mod in mods)
			{
				if (mod.Ramp is not { } ramp)
					continue;

				if (lowest is null || ramp.LowLevel < lowest)
					lowest = ramp.LowLevel;
				if (ramp.LowLevel > 1 && (aboveFloor is null || ramp.LowLevel < aboveFloor))
					aboveFloor = ramp.LowLevel;
			}

			return aboveFloor ?? lowest;
		}

		// The "(Rank N)" suffix the client puts on a ranked spell, split off its family name. Trailing spaces are
		// trimmed because a few catalog names carry a double space before it ("Freeze  (Rank 2)").
		private static (string Family, int Rank)? RankOf(string? name)
		{
			if (string.IsNullOrEmpty(name))
				return null;

			var at = name.IndexOf(RankSuffix, StringComparison.Ordinal);
			if (at < 0 || !name.EndsWith(')'))
				return null;

			return int.TryParse(name.AsSpan((at + RankSuffix.Length)..^1), out var rank)
				? (name[..at].TrimEnd(), rank)
				: null;
		}

		/// <summary>
		///     Fill the class↔spell ACCESS map from the spell's own <c>GuiStackingLine</c>. A stacking line
		///     encoded as <c>ConanClass × 1000 + lineIndex</c> names the class the line belongs to, so the client's
		///     own catalog answers "which class may cast this" for all twelve classes at once.
		/// </summary>
		/// <remarks>
		///     This replaces an AoC-fandom-wiki scrape, whose importer asserted the opposite - "the client RDB spell
		///     record has no class field (class progression is server-side), so the community wiki is the source".
		///     It has one, and the two AGREE on 342 of the 343 rows where both spoke, which is what says the field
		///     really is class membership rather than something that correlates with it.
		///     <para>
		///         ADDITIVE, never destructive. The capture-sourced rows carry two facts this cannot see -
		///         <see cref="ClassSpell.IsStarter" /> (the create kit is a list, not a level query) and
		///         <see cref="ClassSpell.GrantLevel" /> (the level a capture SHOWS the grant at) - so an existing row
		///         is left exactly as it is. A spell already attributed to a different class is counted and logged
		///         rather than silently doubled up: one class-encoded line means one class, so a second attribution
		///         is a disagreement to look at, not a spell two classes share.
		///     </para>
		/// </remarks>
		private static async Task<int> SyncClassMembership(IDatabaseContext db, IEnumerable<Spell> spells, ILogger? logger)
		{
			var known = (await db.ClassSpells.ToListAsync())
				.GroupBy(c => c.SpellId)
				.ToDictionary(g => g.Key, g => g.Select(c => c.Class).ToList());

			// which stacking line belongs to which archetype, from the combos that drive its spells. Per line
			// rather than per spell, because a line's spells are the weapon variants of one combo family and only some
			// of them have a catalogued combo - reading it per spell left the un-named variants of line 20008 (three
			// `Censuring Strike` rows) attributed to Guardian while their siblings went to the Priest classes.
			var lineOf = await db.Spells.Where(s => s.GuiStackingLine > 0).Select(s => new
			{
				s.Id,
				s.GuiStackingLine
			}).ToDictionaryAsync(s => s.Id, s => s.GuiStackingLine);

			var archetypeOfLine = (await db.Combos.Where(c => c.Name != null).Select(c => new
				{
					c.Name,
					c.GameActionId
				}).ToListAsync())
				.Select(c => (Line: lineOf.GetValueOrDefault(c.GameActionId), Archetype: ConanArchetypes.FromNamePrefix(c.Name!)))
				.Where(x => x is { Line: > 0, Archetype: not null })
				.GroupBy(x => x.Line)
				.Where(g => g.Select(x => x.Archetype).Distinct().Count() == 1) // a line naming two archetypes is not evidence
				.ToDictionary(g => g.Key, g => g.First().Archetype!.Value);

			// The leading numbers that hold at least one archetype line. Every other line under such a number is in the
			// same shared block, so it is not that number's class either - we simply cannot say whose it is.
			var sharedBlocks = archetypeOfLine.Keys.Select(l => l / 1000).ToHashSet();

			var added = 0;
			var conflicts = 0;
			var shared = 0;
			var skipped = 0;
			foreach (var spell in spells)
			{
				if (spell.GuiStackingLine == 0 || !Enum.IsDefined((ConanClass)(spell.GuiStackingLine / 1000)))
					continue; // no line, or a line whose high part is not a class (50000 and 440061 - see Spell.GuiStackingLine)

				// `line / 1000` is not always a class. The archetype-shared combos sit in the `20000`-`20008` block -
				// `Soldier_` 20002-20005, `Rogue_` 20006-20007, `Priest_` 20008 - so three different archetypes share
				// the leading `20`, which is a block there and not Guardian. Reading it as a class gives Guardian all
				// 22 of the Rogue and Priest archetype spells (Cunning Strike I-VI, Vicious Strike I-II, Censuring
				// Strike I-III), while no other class holds a single archetype spell.
				//
				// Recognised from the data rather than by hardcoding the range: a line whose combos are named for an
				// archetype is that archetype's, and its spells go to all three of the archetype's classes. Another
				// line under the same leading number is in the same shared block, so it is left UNATTRIBUTED rather
				// than handed to the class that number would name - "grant too little rather than guess wrong", as the
				// combo prefixes put it. That is lines 20000 and 20001 (one spell each, `Redoubt` among them): the
				// block is shared, and nothing says which archetype they are for.
				var archetypeLine = archetypeOfLine.TryGetValue(spell.GuiStackingLine, out var archetype);
				if (!archetypeLine && sharedBlocks.Contains(spell.GuiStackingLine / 1000) && spell.GuiStackingLine % 1000 <= ArchetypeBlockWidth)
				{
					skipped++;
					continue;
				}

				var classes = archetypeLine
					? ConanArchetypes.ClassesOf(archetype)
					: [(ConanClass)(spell.GuiStackingLine / 1000)];

				if (archetypeLine)
					shared++;

				foreach (var @class in classes)
				{
					if (known.TryGetValue(spell.Id, out var already))
					{
						if (already.Contains(@class))
							continue;

						// Only a line-derived reading can disagree - an archetype fan-out is three classes by design.
						if (!archetypeLine)
						{
							conflicts++;
							logger?.LogWarning("RdbSpellImporter: spell {Spell} '{Name}' is on line {Line} ({Class}) but is already mapped to {Other} - adding the RDB's reading alongside it.",
								spell.Id, spell.Name, spell.GuiStackingLine, @class, string.Join('/', already));
						}
					}

					db.ClassSpells.Add(new ClassSpell
					{
						SpellId = spell.Id,
						Class = @class
					});
					added++;
				}
			}

			await db.SaveChangesAsync();
			logger?.LogInformation(
				"RdbSpellImporter: {Added} class<->spell rows from the class-encoded stacking line ({Shared} archetype-shared spells fanned out to three classes each, {Skipped} left unattributed in a shared block, {Conflicts} disagreed with an existing mapping).",
				added, shared, skipped, conflicts);
			return added;
		}

		// the game's dev/PvP-internal naming conventions for the buffs that live in cat 50210 but are not
		// player-facing spells - flag/test/spawner/wrapper buffs. Their name begins with an "XX" or "CTF" tag
		// (as a whole token: "XX", "XX_", "XX ", "XX-", "CTF_",... - not the start of a real word), case-insensitive,
		// or the row is unnamed. A record nameless in its own 1040005 body is recovered only if none of its localized
		// names is such a marker.
		private static bool IsDevMarker(string ldbName)
		{
			var t = ldbName.Trim();
			if (t.Length == 0)
				return true;

			return HasTagPrefix(t, "XX") || HasTagPrefix(t, "CTF");

			// The tag is a standalone leading token: <tag> optionally followed by a non-letter (separator), so it
			// matches "XX_Foo"/"XX Foo"/"XX-Foo"/"XX" but never a real name that merely starts with those letters.
			static bool HasTagPrefix(string s, string tag)
			{
				return s.StartsWith(tag, StringComparison.OrdinalIgnoreCase) && (s.Length == tag.Length || !char.IsLetter(s[tag.Length]));
			}
		}

		// The five wire stat ids that are character ATTRIBUTES. Field 847 is only ever one of Strength / Intelligence
		// / Wisdom in the shipped data; the other two are accepted because the field's meaning is "an attribute", and
		// a Constitution- or Dexterity-scaled spell would be a datum, not a parse failure.
		private static bool IsAttributeStat(uint statId) =>
			(CharacterStatId)statId is CharacterStatId.Strength or CharacterStatId.Constitution
				or CharacterStatId.Intelligence or CharacterStatId.Wisdom or CharacterStatId.Dexterity;

		// Reads the spell-data field table from a record body (the span after the 12-byte RDB-Id header): the longest
		// run of [fieldId u32][value u32] LE pairs with strictly-INCREASING fieldId in (0, 2000], starting at any
		// offset - the spell-data grammar (the inverse of the item-template's strictly-decreasing table). Returns the
		// fieldId -> value map of that best run.
		// `internal` because --report spell-line-ids needs the same parse - a second copy of a grammar this fiddly
		// (a longest strictly-increasing run, not a fixed offset) is how a report quietly stops agreeing with the
		// importer, exactly as RdbItemImporter.TryReadPropertyField already learned.
		/// <summary>
		///     Fills <see cref="Spell.DurationMs" /> from the client's ABILITY/effect catalog (RDB type 1000621) for
		///     rows the spell catalog (1040005) does not carry a duration for.
		/// </summary>
		/// <remarks>
		///     A buff can be catalogued as a `Spells` row without having a 1040005 record at all: the captures
		///     catalogue whatever retail applies (<c>CaptureSpellImporter</c>), and the consumable-potion effects live
		///     in the 146-record ability/effect catalog instead. `XP Boost (4h)` (5058659) is the worked case - no
		///     spell record, so nothing ever set its duration, while its own effect record states 1,440,000 cs and its
		///     description says "for 4 hours".
		///     <para>
		///         It only ever FILLS an empty row, never overwrites one: where both catalogs hold a record, the
		///         spell record is the spell's own statement about itself.
		///     </para>
		/// </remarks>
		private static int FillDurationsFromEffectCatalog(RdbReader rdb, Dictionary<uint, Spell> byId, ILogger? logger)
		{
			var filled = 0;
			foreach (var entry in rdb.EntriesOfType(EffectCatalogType))
			{
				if (entry.Size == 0 || !rdb.CanRead(entry) || !byId.TryGetValue(entry.Id, out var spell) || spell.DurationMs > 0)
					continue;

				byte[] body;
				try
				{
					body = rdb.ReadDecompressed(entry);
				}
				catch
				{
					continue;
				}

				if (body.Length < 12 || !ReadTaggedFields(body.AsSpan(12)).TryGetValue(DurationField, out var centiseconds) || centiseconds == 0)
					continue;

				logger?.LogInformation("RdbSpellImporter: spell {Spell} '{Name}' has no {SpellType} record; its {EffectType} effect record states {Centiseconds} cs.",
					spell.Id, spell.Name, SpellDataType, EffectCatalogType, centiseconds);
				spell.DurationMs = centiseconds * 10;
				filled++;
			}

			return filled;
		}

		/// <summary>
		///     The ABILITY/effect catalog's field table: the same strictly-increasing field run as
		///     <see cref="ReadIncreasingFields" />, but its records interleave a tag byte between each field id and its
		///     value - <c>[fieldId u32][tag u8][value u32]</c>, a 9-byte stride - and the run does not start on a word
		///     boundary, so the spell reader cannot see it at all.
		/// </summary>
		/// <remarks>
		///     Pinned on `XP Boost (4h)` (5058659) by three independent readings of the same run: field 8 = 1,440,000 cs
		///     against a description that says "for 4 hours"; field 54 = 1, as every one of its `(4h)` siblings carries;
		///     and field 79 = 5,061,875, which lands inside the icon block its four siblings occupy (5,061,874/82/83/84).
		///     A stride or alignment that were off would break all three, not one.
		/// </remarks>
		internal static Dictionary<uint, uint> ReadTaggedFields(ReadOnlySpan<byte> body)
		{
			const int stride = 9;
			var best = new Dictionary<uint, uint>();
			for (var start = 0; start + stride <= body.Length; start++)
			{
				uint last = 0;
				var haveLast = false;
				var cur = new Dictionary<uint, uint>();
				for (var at = start; at + stride <= body.Length; at += stride)
				{
					var fid = body.ReadU32Le(at);
					if (fid == 0 || fid > 2000 || (haveLast && fid <= last))
						break;

					cur[fid] = body.ReadU32Le(at + 5);
					last = fid;
					haveLast = true;
				}

				if (cur.Count > best.Count)
					best = cur;
			}

			return best;
		}

		internal static Dictionary<uint, uint> ReadIncreasingFields(ReadOnlySpan<byte> body)
		{
			return ReadIncreasingFields(body, out _);
		}

		/// <summary>
		///     The property run, ANCHORED on the string block that terminates it, plus the byte offset just
		///     past it - which is where that block starts (see <see cref="ReadStringBlock" />).
		/// </summary>
		/// <remarks>
		///     <para>
		///         The run ends where the record's `[u32 21][u32 33]` name/description block begins - every one of
		///         the 21,502 shipped records has that pair, and only one has it twice - so the run is found by
		///         locating the block and walking backwards while the field ids strictly descend, which is exact.
		///     </para>
		///     <para>
		///         "The longest strictly-ascending run anywhere in the record wins" is not exact: it is wrong on
		///         2,010 of the 21,502 records (9.4%). The record's fixed 15-word head opens with three
		///         pairs whose ids happen to ascend - `(3|7, 15) (23, …) (76, 0)` at byte 4 - and that phantom run
		///         BEATS the real one whenever a spell carries three property fields or fewer. Those records were
		///         importing head words as properties: 1,207 reported a field `3` "Attack Speed", 1,203 a field `23`
		///         "Static Instance", 1,167 a field `76` "Item Class", none of which the record states.
		///     </para>
		///     <para>
		///         And it silently dropped real ones - 116 records lost field `294` Casting Time, 49 lost field `8`
		///         Duration, 143 lost the icon. A cast time that is missing reads as an instant spell, which is why
		///         this is a data bug and not a tidiness one.
		///     </para>
		///     <para>
		///         The two agree on the other 19,492 records, so nothing that was right changes.
		///     </para>
		/// </remarks>
		internal static Dictionary<uint, uint> ReadIncreasingFields(ReadOnlySpan<byte> body, out int endOffset)
		{
			return ReadIncreasingFields(body, out _, out endOffset);
		}

		/// <inheritdoc cref="ReadIncreasingFields(System.ReadOnlySpan{byte}, out int)" />
		internal static Dictionary<uint, uint> ReadIncreasingFields(ReadOnlySpan<byte> body, out int startOffset, out int endOffset)
		{
			endOffset = 0;
			startOffset = 0;
			var fields = new Dictionary<uint, uint>();

			// The record states where its pair region ends. Word 4 is a `0x3F1` list frame - `(pairs + 1) * 0x3F1`
			// - over every `[fieldId][value]` pair the record carries: the head's own, then the ascending property
			// run, then any trailing resource reference. So the string block sits at exactly `20 + 8 * pairs`, which
			// holds on 21,502 of 21,502 records.
			var anchor = -1;
			if (body.Length >= PairRegionStart && body.ReadU32Le(PairFrameOffset) is var frame and > 0 && frame % ListFrameUnit == 0)
			{
				var derived = PairRegionStart + 8 * (int)(frame / ListFrameUnit - 1);
				if (derived >= 0 && derived + 12 <= body.Length
				    && body.ReadU32Le(derived) == StringBlockNameField && body.ReadU32Le(derived + 4) == StringBlockDescriptionField)
					anchor = derived;
			}

			// The fallback SEARCHES for the block, and is deliberately second: one record carries the `[21][33]`
			// pair twice, so a search that wins can anchor on a description's bytes rather than on the block.
			for (var o = 0; anchor < 0 && o + 12 <= body.Length; o += 4)
			{
				if (body.ReadU32Le(o) == StringBlockNameField && body.ReadU32Le(o + 4) == StringBlockDescriptionField)
					anchor = o;
			}

			if (anchor < 0)
				return fields;

			endOffset = anchor;

			var p = anchor - 8;

			// A RESOURCE reference can sit between the last property and the string block: 664 records end the run
			// with `[1000000][n]` and 117 with `[1000014][n]`, both RDB type ids rather than field ids. Skipping them
			// is not optional - stopping there instead returned an empty run for all 781, which silently emptied the
			// whole `Mounts` catalog on the first attempt at this (field 186 sits before one of them).
			while (p >= 0 && body.ReadU32Le(p) >= FirstRdbTypeId)
				p -= 8;

			// Backwards from there: a pair is [fieldId][value], and the run is ascending, so walking back the ids must
			// strictly DESCEND. The first that does not is the head, which is where the run began.
			var lowest = uint.MaxValue;
			for (; p >= 0; p -= 8)
			{
				var fid = body.ReadU32Le(p);
				if (fid == 0 || fid > MaxPropertyFieldId || fid >= lowest)
					break;

				fields[fid] = body.ReadU32Le(p + 4);
				lowest = fid;
				startOffset = p;
			}

			return fields;
		}

		/// <summary>
		///     The record's FLAGS word - bit 2 is the mana-cost mode and bit 24 the hide-from-tooltip
		///     bit. It sits five words before the property run, not at a fixed offset.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The head's tail is `[flags][298][0][88][0]` immediately in front of the run, and `298`/`88` are
		///         constant over the whole catalog - which is what pins the position relative to the run rather than
		///         to the record start.
		///     </para>
		///     <para>
		///         The head is VARIABLE-length - 60 bytes on 20,538 records, 52 on 959 and 44 on 5 - so the old
		///         fixed `record byte 52` lands on the wrong word for the short ones. It returned 0 for 936
		///         records, which forced their mana cost to read as absolute and their hide bit to read as clear,
		///         whatever the record said.
		///     </para>
		/// </remarks>
		internal static uint ReadFlagsWord(ReadOnlySpan<byte> body, int runStart)
		{
			return runStart >= FlagsWordBeforeRun ? body.ReadU32Le(runStart - FlagsWordBeforeRun) : 0;
		}

		// Five words: [flags][298][0][88][0], then the run.
		private const int FlagsWordBeforeRun = 20;

		// The field-id ceiling the run is bounded by. Not a grammar claim - the real ids top out around 900 - but a
		// word that large is the head rather than a property, and it is what stops the backward walk.
		private const uint MaxPropertyFieldId = 2000;

		// RDB type ids start at 1,000,000 and property field ids never reach it, so this separates the two spaces
		// without listing the two types the catalog actually uses.
		private const uint FirstRdbTypeId = 1_000_000;

		// The record opens `[magic 51051][a][15][23][frame]`, and the pairs start right after it.
		private const int PairFrameOffset = 16;
		private const int PairRegionStart = 20;

		// The client's list count word, `(n + 1) * 0x3F1` - the same one the element lists use.
		private const uint ListFrameUnit = 0x3F1;

		/// <summary>
		///     The record's own name and DESCRIPTION, which sit immediately after the property run.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The block is <c>[u32 21][u32 33][u16 nameLength][u16 descriptionLength][name][description]</c> —
		///         two field ids, then two lengths, then the two payloads back to back, LATIN1 and unterminated. A
		///         description of length 0 is normal; a name of length 0 is not.
		///     </para>
		///     <para>
		///         It is a large slice of the record - 190 of `Hellfire Stream`'s 1,338 body bytes - and it is the
		///         record's own text rather than the LDB's, which matters for the
		///         1,594 spells LDB category 50210 has no name for. `Hellfire Stream` (8600) is one of them: the LDB
		///         renders it as "spell 8600" and the record says `Hellfire Stream`.
		///     </para>
		///     <para>
		///         Returns <c>Bytes = 0</c> rather than guessing when the shape does not hold (33 of 400 sampled
		///         records), which is a property-run detection that landed somewhere else, not a second grammar.
		///     </para>
		/// </remarks>
		internal static (string Name, string Description, int Bytes) ReadStringBlock(ReadOnlySpan<byte> body, int afterRun)
		{
			if (afterRun <= 0 || afterRun + 12 > body.Length)
				return ("", "", 0);

			if (body.ReadU32Le(afterRun) != StringBlockNameField || body.ReadU32Le(afterRun + 4) != StringBlockDescriptionField)
				return ("", "", 0);

			int nameLength = body.ReadU16Le(afterRun + 8);
			int descriptionLength = body.ReadU16Le(afterRun + 10);
			if (nameLength == 0 || afterRun + 12 + nameLength + descriptionLength > body.Length)
				return ("", "", 0);

			var name = Encoding.Latin1.GetString(body.Slice(afterRun + 12, nameLength));
			var description = Encoding.Latin1.GetString(body.Slice(afterRun + 12 + nameLength, descriptionLength));
			return (name, description, 12 + nameLength + descriptionLength);
		}

		/// <summary>
		///     The record's two list-valued fields, `22` and `36`, and how many bytes they occupy. 0 when the
		///     record has none - 1,871 of the 21,502 carry them.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Same shape as the string block, one step further: `[u32 22][u32 36]` and then each field's value,
		///         which is a `0x3F1`-framed list rather than a scalar or a string. Field 22's items are one word;
		///         field 36's are three, and they are CRITERIA - `[id][value][operator]`, the same triple the elements
		///         carry. Their operators are the same vocabulary: 35 distinct, max 166, against the
		///         client's own `0..0x401` bound in `FUN_006e9f20`.
		///     </para>
		///     <para>
		///         VARIABLE length - 32 bytes on 1,338 records but 24, 44, 56 and 80 on the rest, because both
		///         counts vary. Reading it as a fixed 32 finds only a third of them.
		///     </para>
		/// </remarks>
		internal static int ReadListFieldsLength(ReadOnlySpan<byte> body, int offset)
		{
			if (offset < 0 || offset + 8 > body.Length
			    || body.ReadU32Le(offset) != ListFieldOne || body.ReadU32Le(offset + 4) != ListFieldTwo)
				return 0;

			var at = offset + 8;
			at = SkipFramedList(body, at, 4);
			at = SkipFramedList(body, at, 12);
			return at > body.Length ? 0 : at - offset;
		}

		// One `(count + 1) * 0x3F1` frame followed by `count` items of `itemBytes` each.
		private static int SkipFramedList(ReadOnlySpan<byte> body, int at, int itemBytes)
		{
			if (at + 4 > body.Length)
				return at;

			var frame = body.ReadU32Le(at);
			at += 4;
			return frame == 0 || frame % ListFrameUnit != 0 ? at : at + itemBytes * (int)(frame / ListFrameUnit - 1);
		}

		// The two list-valued field ids, the way 21/33 are the two text-valued ones.
		private const uint ListFieldOne = 22;
		private const uint ListFieldTwo = 36;

		// The two field ids the string block opens with. 21 is the name slot and 33 the DESCRIPTION one, in the same
		// id space as the property run - they are simply the fields whose values are text rather than a u32, which is
		// why the ascending-run reader stops in front of them.
		private const uint StringBlockNameField = 21;
		private const uint StringBlockDescriptionField = 33;

		/// <summary>
		///     One <c>AddProc</c> element as a <see cref="SpellProc" />, or null when its criteria test something other
		///     than the feat gates of a rate ladder (at most one <c>HasFeat</c> and one <c>HasNotFeat</c>, joined by
		///     <c>And</c>, under the subject selector 100) - a condition the server cannot evaluate is left out rather
		///     than fired unconditionally.
		/// </summary>
		private static SpellProc? TryReadProc(uint spellId, ItemTemplateStatModifiers.Element element)
		{
			uint? required = null, excluded = null;
			foreach (var c in element.Criteria)
			{
				switch ((CriteriaOperator)c.Operator)
				{
					case CriteriaOperator.And when c.Value == 0:
						continue;
					case CriteriaOperator.HasFeat when required == null && c.Value != 0:
						required = c.Value;
						continue;
					case CriteriaOperator.HasNotFeat when excluded == null && c.Value != 0:
						excluded = c.Value;
						continue;
					default:
						if (c.Operator == ProcSubjectSelector && c.Value == 0)
							continue;

						return null;
				}
			}

			var self = element.Value(88) ?? 0;
			var target = element.Value(236) ?? 0;
			if (self == 0 && target == 0)
				return null;

			return new SpellProc
			{
				SpellId = spellId,
				SelfSpellId = self == 0 ? null : self,
				TargetSpellId = target == 0 ? null : target,
				Trigger = element.Value(117) ?? 0,
				Flags = element.Value(73) ?? 0,
				ProcsPerMinute = (int)(element.Value(237) ?? 0),
				Getting = element.Value(66) == 1,
				RequiredFeatId = required,
				ExcludedFeatId = excluded
			};
		}

		// The no-operand subject selector every feat-gated AddProc opens with (docs/re/criteria-grammar.md); it pushes
		// nothing, so it does not change what the gates test.
		private const uint ProcSubjectSelector = 100;
	}
}
