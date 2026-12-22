using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Rdb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Faolan.Importer.Rdb
{
	// Builds the feat catalog from the client's RDB, with no key crack and no capture.
	//
	// RDB type 1000020 holds items and feats. An item template is TEA-encrypted and opens with `RDBH`; a plaintext
	// record opens with its own type word, so ~20.8% of the 98,048 read without a key - and that share is essentially
	// the feats, because the items are the encrypted part. `--report feat-catalog` prints the split.
	//
	// There is no "TB magic", despite how this reads in a hex dump: 0x000F4254 is 1000020, which happens to render
	// as `TB\x0f\x00`. Feats, spells (1040005) and items share one layout -
	//   [u32 type][u32 id][u32 1000000][...u32 fields...][text][stat-modifier region]
	// - which is why the modifier region has one shared parser (ItemTemplateStatModifiers) rather than a reader per
	// subsystem. See docs/subsystems/feats.md.
	public static class RdbFeatImporter
	{
		// Word [44] on a feat record. The item templates that survive in plaintext carry 0x200; every other value in
		// the catalog is a sub-650-row rump of test/debug entries.
		public const uint FeatFlags = 0x10000005;

		private const uint ListUnit = 0x3F1;

		private const uint TemplateType = 1000020;

		// The LDB category that names feats (`docs/rdb/ldb-string-index.md` measures it over every row: 50220 names
		// 19,163 of the feats and none of the items).
		private const uint FeatDisplayNameCategory = 50220;

		// The client's own feat table: FeatTable_t::LoadStaticData reads this resource and its entries carry the
		// wire-id -> template-id pair.
		private const uint FeatTableId = 1;
		private const uint FeatTableType = 1000042;
		private const int MapEntryLength = 48;

		// Columns 2/3/4 of an entry: up to three prerequisite wire feat ids.
		private const int PrereqSlots = 3;
		private const int MapHeaderLength = 20;

		// The client's FEATCLASS table: `FeatClassTable_c` loads this resource and reports
		// "Could not load featclass info" when it cannot. Same 20-byte header as the id map, then `count` 40-byte
		// entries of ten words - see ParseClassEntries for the columns.
		private const uint FeatClassType = 1000043;
		private const uint FeatClassTableId = 1;
		private const int ClassEntryLength = 40;
		private const int ClassEntryWords = 10;

		// The client's feat point COST table: the same `FeatClassTable_c` cluster, loaded beside the one
		// above and reported as "Could not load feat point cost info." when it fails. Twelve-byte records, and the
		// count is the FIFTH word - see ParsePerkCosts.
		private const uint PerkCostType = 1000099;
		private const uint PerkCostTableId = 1;
		private const int PerkCostEntryLength = 12;

		public static async Task<Result> ImportAsync(DatabaseContext db, string rdbDir, string? proxyBase = null, ILogger? logger = null)
		{
			using var rdb = new RdbReader(rdbDir, proxyBase);

			// the template's inline name is an AUTHORING name; the client draws the feat from LDB category
			// 50220, keyed by the same template id. They agree on most feats and diverge on 983 rows - see
			// `--report feat-name-check`, which is the measurement this rule is derived from and the check on it.
			var displayNames = new Dictionary<uint, string>();
			foreach (var ((category, id), text) in LdbStringIndex.EnglishPlaintext(rdb))
				if (category == FeatDisplayNameCategory)
					displayNames[id] = text;
			var labelIds = LabelCounts(displayNames);

			// Read the client's feat table first: it gates the sweep below. A template the table POINTS at is a feat by
			// definition, which is a far better test than the Flags heuristic - Hakotep's Hellfire (3187268) carries
			// Flags 0x5, not 0x10000005, and was silently excluded until the id map was used as the authority.
			var (map, prereqs) = ReadIdMapAndPrereqs(rdb);
			var mappedTemplates = map.Select(m => m.Template).ToHashSet();
			var classEntries = ReadClassEntries(rdb);
			var perkCosts = ReadPerkCosts(rdb);

			var found = new List<Feat>();
			var featEffects = new Dictionary<uint, IReadOnlyList<ItemTemplateStatModifiers.Modifier>>();
			var featSpellMods = new Dictionary<uint, IReadOnlyList<SpellHitPercentModifier>>();
			var featSpellStatMods = new Dictionary<uint, IReadOnlyList<ItemTemplateStatModifiers.SpellStatModifier>>();
			var featSpellGrants = new Dictionary<uint, IReadOnlyList<uint>>();
			var featAbilityGrants = new Dictionary<uint, IReadOnlyList<SpecialAbilityGrant>>();
			var featComboMods = new Dictionary<uint, IReadOnlyList<ComboModifier>>();
			var featComboAttackMods = new Dictionary<uint, IReadOnlyList<ComboAttackModifier>>();
			var featProcs = new Dictionary<uint, IReadOnlyList<Proc>>();
			var skippedUnnamed = 0;
			var misSlicedElements = 0;

			foreach (var e in rdb.EntriesOfType(TemplateType))
			{
				if (e.Size == 0)
					continue;

				byte[] body;
				try
				{
					body = rdb.ReadDecompressed(e);
				}
				catch
				{
					continue; // a record we cannot read is not a feat we can silently drop a column of - it is skipped whole
				}

				// Either the client's feat table points at it, or it carries the feat Flags value. The union matters:
				// the table covers 6,593 templates (every feat the wire can name) while Flags reaches a wider catalog
				// the table does not enumerate.
				if (body.Length < 48 || Word(body, 0) != TemplateType || (Word(body, 44) != FeatFlags && !mappedTemplates.Contains(e.Id)))
					continue;

				var (name, description) = ReadNameAndDescription(body);
				if (name.Length == 0)
				{
					skippedUnnamed++;
					continue;
				}

				// ParseName stays on the AUTHORING name: Tree/Group/BaseName/Rank are derived from its `:` and
				// rank-suffix structure, which the displayed name does not always carry. Only `Name` is corrected.
				var parsed = ParseName(name);
				var displayed = PreferDisplayName(name, displayNames.GetValueOrDefault(e.Id), labelIds);
				var effects = ParseEffects(body);
				featEffects[e.Id] = effects;
				featSpellMods[e.Id] = ParseSpellModifiers(body);
				featSpellStatMods[e.Id] = ItemTemplateStatModifiers.ParseSpellStatModifiers(body, out var misSliced);
				misSlicedElements += misSliced;
				featSpellGrants[e.Id] = ParseSpellGrants(body);
				featAbilityGrants[e.Id] = ParseSpecialAbilityGrantList(body);
				featComboMods[e.Id] = ParseComboModifiers(body);
				featComboAttackMods[e.Id] = ParseComboAttackModifiers(body);
				featProcs[e.Id] = ParseProcs(body);
				found.Add(new Feat
				{
					Id = e.Id,
					Name = displayed,
					Flags = Word(body, 44),
					TemplateCategory = Word(body, 28),
					Tree = parsed.Tree,
					Group = parsed.Group,
					BaseName = parsed.BaseName,
					Rank = parsed.Rank,
					Description = description
				});
			}

			// The wire-id -> template-id map. Delete+reinsert: it is wholly derived from one RDB resource.
			var mapRows = 0;
			var prereqRows = 0;
			if (map.Count > 0)
			{
				// Two saves, deliberately. FeatPrereq cascades off FeatIdMap, so deleting the stale map rows and
				// adding the new ones in one change-tracker run makes EF cascade the delete onto the prereq rows just
				// added - they vanish on save, silently, and the table ends up empty.
				db.FeatPrereqs.RemoveRange(await db.FeatPrereqs.ToListAsync());
				db.FeatIdMaps.RemoveRange(await db.FeatIdMaps.ToListAsync());
				await db.SaveChangesAsync();
				foreach (var (wire, template, baseIndex, rootFlag) in map)
				{
					db.FeatIdMaps.Add(new FeatIdMap
					{
						WireFeatId = wire,
						TemplateId = template,
						BaseIndex = baseIndex,
						Rank = wire % 100, // 0-based; the other half of the split BaseIndex tops
						RootFlag = rootFlag
					});
					mapRows++;
				}

				// Only edges whose owner is a mapped feat: the FK points at FeatIdMap, and an orphan edge would fail
				// the insert rather than being quietly useful.
				var mapped = map.Select(m => m.Wire).ToHashSet();
				foreach (var (wire, sequence, requires) in prereqs)
				{
					if (!mapped.Contains(wire))
						continue;

					db.FeatPrereqs.Add(new FeatPrereq
					{
						WireFeatId = wire,
						Sequence = sequence,
						RequiresWireFeatId = requires
					});
					prereqRows++;
				}
			}

			// The client's featclass table. Delete+reinsert like the id map: it too is wholly derived from one
			// RDB resource, and it is keyed by the client's own row id so a re-import renumbers nothing. No FK to
			// FeatIdMap, so it needs no ordering against the block above.
			var classRows = 0;
			var perkCostRows = 0;
			if (classEntries.Count > 0)
			{
				// The cost rows go first and EXPLICITLY: they hang off the featclass row ids, and EF issues the
				// parent deletes without knowing about children it has not loaded (the cascade is the database's,
				// not the tracker's) - so leaving them to it deletes the parents out from under a live FK.
				db.FeatPerkCosts.RemoveRange(await db.FeatPerkCosts.ToListAsync());
				db.FeatClassEntries.RemoveRange(await db.FeatClassEntries.ToListAsync());
				await db.SaveChangesAsync();
				foreach (var entry in classEntries)
				{
					db.FeatClassEntries.Add(entry);
					classRows++;
				}

				// the AA perk prices, keyed by the row ids just inserted. A cost naming a row the featclass
				// table does not carry is dropped rather than imported without its placement - on the shipped data
				// there are none, and a silent orphan would be a worse answer than a smaller count.
				var known = classEntries.Select(e => e.Id).ToHashSet();
				foreach (var cost in perkCosts.Where(c => known.Contains(c.FeatClassEntryId)))
				{
					db.FeatPerkCosts.Add(cost);
					perkCostRows++;
				}

				if (perkCostRows < perkCosts.Count)
					logger?.LogWarning("RdbFeatImporter: {Dropped} of {Total} feat point-cost rows name a featclass row the table does not carry - dropped.",
						perkCosts.Count - perkCostRows, perkCosts.Count);
			}

			var existing = await db.Feats.ToDictionaryAsync(f => f.Id);
			var added = 0;
			var updated = 0;
			foreach (var feat in found)
			{
				if (!existing.TryGetValue(feat.Id, out var row))
				{
					db.Feats.Add(feat);
					added++;
					continue;
				}

				if (row.Name == feat.Name && row.Description == feat.Description && row.Tree == feat.Tree && row.Group == feat.Group && row.BaseName == feat.BaseName
					&& row.Rank == feat.Rank && row.Flags == feat.Flags && row.TemplateCategory == feat.TemplateCategory)
					continue;

				row.Name = feat.Name;
				row.Description = feat.Description;
				row.Tree = feat.Tree;
				row.Group = feat.Group;
				row.BaseName = feat.BaseName;
				row.Rank = feat.Rank;
				row.Flags = feat.Flags;
				row.TemplateCategory = feat.TemplateCategory;
				updated++;
			}

			// The spell modifiers, the same delete+reinsert and for the same reason. Written before the stat
			// effects only because both scope their delete to every feat parsed, and doing them together keeps that
			// one rule visible in one place.
			var spellModRows = 0;
			var spellTouched = featSpellMods.Keys.ToHashSet();
			db.FeatSpellModifiers.RemoveRange(await db.FeatSpellModifiers.Where(m => spellTouched.Contains(m.FeatId)).ToListAsync());
			foreach (var (featId, list) in featSpellMods.Where(kv => kv.Value.Count > 0))
			{
				for (var i = 0; i < list.Count; i++)
				{
					// The kind picks the target column - a line under 53075, a single spell under 53030 - exactly as it
					// does on FeatSpellStatModifier. Never both.
					var isLine = list[i].Kind == LineHitPercentKind;
					db.FeatSpellModifiers.Add(new FeatSpellModifier
					{
						FeatId = featId,
						Sequence = i,
						SpellLineId = isLine ? list[i].TargetId : null,
						SpellId = isLine ? null : list[i].TargetId,
						PercentHundredths = list[i].PercentHundredths,
						EffectKind = list[i].Kind
					});
					spellModRows++;
				}
			}

			// The spell-scoped stat modifiers and the spell grants, on the same delete+reinsert rule and scoped
			// the same way - to every feat parsed, not just those that still yield rows.
			var spellStatModRows = 0;
			db.FeatSpellStatModifiers.RemoveRange(await db.FeatSpellStatModifiers.Where(m => spellTouched.Contains(m.FeatId)).ToListAsync());
			foreach (var (featId, list) in featSpellStatMods.Where(kv => kv.Value.Count > 0))
			{
				for (var i = 0; i < list.Count; i++)
				{
					var isLine = list[i].Kind == ItemTemplateStatModifiers.SpellLineStatModifierKind;
					db.FeatSpellStatModifiers.Add(new FeatSpellStatModifier
					{
						FeatId = featId,
						Sequence = i,
						SpellId = isLine ? null : list[i].TargetId,
						SpellLineId = isLine ? list[i].TargetId : null,
						StatId = list[i].Stat,
						Value = list[i].Value,
						PercentHundredths = list[i].PercentHundredths,
						EffectKind = list[i].Kind
					});
					spellStatModRows++;
				}
			}

			var spellGrantRows = 0;
			db.FeatSpellGrants.RemoveRange(await db.FeatSpellGrants.Where(g => spellTouched.Contains(g.FeatId)).ToListAsync());
			foreach (var (featId, list) in featSpellGrants.Where(kv => kv.Value.Count > 0))
			{
				for (var i = 0; i < list.Count; i++)
				{
					db.FeatSpellGrants.Add(new FeatSpellGrant { FeatId = featId, Sequence = i, SpellId = list[i] });
					spellGrantRows++;
				}
			}

			// The abilities a feat grants, on the same delete+reinsert rule - see FeatAbilityGrant.
			var abilityGrantRows = 0;
			db.FeatAbilityGrants.RemoveRange(await db.FeatAbilityGrants.Where(g => spellTouched.Contains(g.FeatId)).ToListAsync());
			foreach (var (featId, list) in featAbilityGrants.Where(kv => kv.Value.Count > 0))
			{
				for (var i = 0; i < list.Count; i++)
				{
					db.FeatAbilityGrants.Add(new FeatAbilityGrant
					{
						FeatId = featId,
						Sequence = i,
						AbilityTag = list[i].Tag,
						CriterionStat = list[i].Criterion?.Id,
						CriterionValue = list[i].Criterion?.Value,
						CriterionOperator = list[i].Criterion?.Operator
					});
					abilityGrantRows++;
				}
			}

			// Effects are delete+reinsert per feat: the list is wholly derived from the record, so reconciling element
			// by element would only risk leaving a stale tail behind.
			// The combo upgrades, on the same delete+reinsert rule and the same parsed scope as the three above.
			var comboModRows = 0;
			db.FeatComboModifiers.RemoveRange(await db.FeatComboModifiers.Where(m => spellTouched.Contains(m.FeatId)).ToListAsync());
			foreach (var (featId, list) in featComboMods.Where(kv => kv.Value.Count > 0))
			{
				for (var i = 0; i < list.Count; i++)
				{
					db.FeatComboModifiers.Add(new FeatComboModifier
					{
						FeatId = featId,
						Sequence = i,
						ComboId = list[i].ComboId,
						DamagePercentHundredths = list[i].DamagePercentHundredths,
						CooldownPercentHundredths = list[i].CooldownPercentHundredths,
						EffectKind = list[i].Kind
					});
					comboModRows++;
				}
			}

			// The per-attack combo modifiers, same rule and same scope again.
			var comboAttackModRows = 0;
			db.FeatComboAttackModifiers.RemoveRange(await db.FeatComboAttackModifiers.Where(m => spellTouched.Contains(m.FeatId)).ToListAsync());
			foreach (var (featId, list) in featComboAttackMods.Where(kv => kv.Value.Count > 0))
			{
				for (var i = 0; i < list.Count; i++)
				{
					db.FeatComboAttackModifiers.Add(new FeatComboAttackModifier
					{
						FeatId = featId,
						Sequence = i,
						ComboId = list[i].ComboId,
						AttackSlot = list[i].Slot,
						DpsPercent = list[i].DpsPercent,
						CriticalChanceRating = list[i].CriticalChanceRating,
						HatePercent = list[i].HatePercent,
						DamageTypeId = list[i].DamageTypeId,
						EffectKind = list[i].Kind
					});
					comboAttackModRows++;
				}
			}

			// The PROCS, same rule and same scope again.
			var procRows = 0;
			db.FeatProcs.RemoveRange(await db.FeatProcs.Where(m => spellTouched.Contains(m.FeatId)).ToListAsync());
			foreach (var (featId, list) in featProcs.Where(kv => kv.Value.Count > 0))
			{
				for (var i = 0; i < list.Count; i++)
				{
					db.FeatProcs.Add(new FeatProc
					{
						FeatId = featId,
						Sequence = i,
						ComboId = list[i].ComboId,
						SpellLineId = list[i].SpellLineId,
						SelfSpellId = list[i].SelfSpellId,
						TargetSpellId = list[i].TargetSpellId,
						Trigger = list[i].Trigger,
						Amount = list[i].Amount,
						EffectKind = list[i].Kind
					});
					procRows++;
				}
			}

			var effectRows = 0;
			var wanted = featEffects.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key, kv => kv.Value);

			// Scoped to every feat parsed, not just those that still yield effects. Keying the delete off the results
			// means a feat whose list becomes empty - because the parse got stricter - keeps its old rows for ever, so
			// a change that REMOVES bad data would leave the bad data sitting there.
			var touched = featEffects.Keys.ToHashSet();
			var stale = await db.FeatEffects.Where(fe => touched.Contains(fe.FeatId)).ToListAsync();
			db.FeatEffects.RemoveRange(stale);
			foreach (var (featId, list) in wanted)
			{
				for (var i = 0; i < list.Count; i++)
				{
					// The ramp is null on every kind but the interpolated family, so these three columns are null on
					// all but ~340 of the 23k rows.
					var ramp = list[i].Ramp;
					db.FeatEffects.Add(new FeatEffect
					{
						FeatId = featId,
						Sequence = i,
						StatId = (CharacterStatId)list[i].StatId,
						EffectKind = list[i].Kind,
						// REINTERPRETED, not converted. `WireAmount` is the record's word carried unsigned and the
						// word is signed - `Pet Mastery`'s Pet Damage Coefficient is -550 per rank, not 4294966746
						// . An `unchecked` cast is what puts the sign back; a range check would throw on data
						// that is perfectly well-formed.
						Value = unchecked((int)list[i].WireAmount),
						HighValue = ramp?.HighValue,
						LowLevel = ramp?.LowLevel,
						HighLevel = ramp?.HighLevel
					});
					effectRows++;
				}
			}

			if (added > 0 || updated > 0 || effectRows > 0 || stale.Count > 0 || mapRows > 0 || prereqRows > 0 || spellStatModRows > 0 || spellGrantRows > 0 || abilityGrantRows > 0 || comboModRows > 0 || comboAttackModRows > 0 || procRows > 0 || classRows > 0)
				await db.SaveChangesAsync();

			var grantLevels = await DeriveClassSpellGrantLevels(db, logger);
			var abilityLevels = await DeriveClassAbilityLevels(db, await ClassAbilityLevels(db, rdb), logger);
			abilityLevels += await DeriveClassComboLevels(db, logger);

			// Never silent: a mis-sliced element is data we chose not to import, and the count is the only place that
			// says so - see the type-id guard in ParseSpellStatModifiers.
			if (misSlicedElements > 0)
				logger?.LogWarning("RdbFeatImporter: {MisSliced} spell stat-modifier elements rejected as mis-sliced (a slot held a GameAction type id).", misSlicedElements);

			logger?.LogInformation(
				"RdbFeatImporter: {Found} feat templates ({Unnamed} unnamed, skipped); {Added} added, {Updated} updated, {Effects} effects, {Map} id-map rows, {Prereq} prereq edges, {SpellMods} spell modifiers, {SpellStats} spell stat modifiers, {Grants} spell grants, {AbilityGrants} ability grants, {ComboMods} combo upgrades, {ComboAttackMods} combo-attack modifiers, {Procs} procs, {ClassRows} featclass rows, {PerkCostRows} AA perk costs, {GrantLevels} class-spell grant levels, {AbilityLevels} class-ability and class-combo levels.",
				found.Count, skippedUnnamed, added, updated, effectRows, mapRows, prereqRows, spellModRows, spellStatModRows, spellGrantRows, abilityGrantRows, comboModRows, comboAttackModRows, procRows, classRows, perkCostRows, grantLevels, abilityLevels);

			return new Result(found.Count, added, updated, skippedUnnamed, effectRows, mapRows, prereqRows, spellModRows, spellStatModRows, spellGrantRows, abilityGrantRows, comboModRows, comboAttackModRows, procRows, classRows, perkCostRows, grantLevels, abilityLevels);
		}

		// Splits a catalog name into its tree / group / base / rank. The client encodes all four in the string:
		//   "Soldier: Optional Training: Thrown Weapons 5" -> (Soldier, Optional Training, Thrown Weapons, 5)
		//   "Core Training: Poison Magic Rating 6"         -> (Core Training, null, Poison Magic Rating, 6)
		//   "Guardian: Optional Training: 2HE (3)"         -> (Guardian, Optional Training, 2HE, 3)
		//   "Light Blade Training 1"                       -> (null, null, Light Blade Training, 1)
		// A name that fits none of it keeps BaseName = the whole name and Rank = 0, so nothing is lost to a parse that
		// did not apply.
		// adopt the client's displayed name where it is provably the same name, better spelled - and where it
		// is a label the LDB gives to this feat alone.
		//
		// Deliberately not a blanket "prefer the LDB string". Measured over the 983 rows where the two differ:
		//   * 88 pairs - the LDB entry is TRUNCATED. Feat 780269 is `Spell - Dark Hand`; its other ranks are
		//     `Spell - Dark Han`. Ours is the correct string there and adopting theirs would break it.
		//   * 778 rows - the LDB label is shared by several feat ids (`Advanced Riding` covers eighteen, `HP`
		//     thirty). A generic feat's authoring name encodes class, subject, band and rank; the label does not, so
		//     adopting it would collapse distinct feats onto one string. Ours is the more informative name there.
		//   * 15 rows - a unique label that genuinely disagrees (`Gemcutter Novice` where the client names each
		//     crafting tier, `Tactical Mastery` where the client says `Hemorrhage`). The client draws the label, so
		//     it is what a player ever saw; a label no other id carries cannot collapse anything, so it is adopted.
		// So the rule is a containment test plus a uniqueness test, not a preference: take theirs when ours is a
		// strict STEM of it, when the two differ only by the kind prefix, or when theirs names this feat alone and
		// is not a truncation of ours. `labelIds` is the LDB-wide census (LabelCounts) the uniqueness test reads.
		internal static string PreferDisplayName(string authoring, string? displayed, IReadOnlyDictionary<string, int>? labelIds = null)
		{
			if (string.IsNullOrEmpty(displayed) || displayed == authoring)
				return authoring;

			// The rank number rides on OUR name and not on the displayed one (`HP 20-40 1` vs `HP 20-40`); it is
			// what ParseName reads Rank from, so it is stripped for the comparison and put back on the result.
			var stem = StripRankSuffix(authoring, out var rankSuffix);
			var ours = StripKindPrefix(stem);
			var theirs = StripKindPrefix(displayed);

			var sameName = string.Equals(ours, theirs, StringComparison.Ordinal)
				|| (theirs.StartsWith(ours, StringComparison.Ordinal) && theirs.Length > ours.Length);
			var truncated = ours.StartsWith(theirs, StringComparison.Ordinal) && ours.Length > theirs.Length;
			var unique = labelIds != null && labelIds.GetValueOrDefault(displayed) == 1;

			return sameName || (unique && !truncated) ? displayed + rankSuffix : authoring;
		}

		// How many feat template ids the LDB gives each display label to. A label carried by one id is that feat's
		// own name; a label carried by many (`Advanced Riding` x18) is a category the client reuses, and adopting it
		// would merge the feats it covers.
		internal static Dictionary<string, int> LabelCounts(IReadOnlyDictionary<uint, string> displayNames)
		{
			var counts = new Dictionary<string, int>(StringComparer.Ordinal);
			foreach (var label in displayNames.Values)
				counts[label] = counts.GetValueOrDefault(label) + 1;

			return counts;
		}

		private static string StripKindPrefix(string name)
		{
			foreach (var kind in KindPrefixes)
				if (name.StartsWith(kind, StringComparison.Ordinal))
					return name[kind.Length..];

			return name;
		}

		private static readonly string[] KindPrefixes = ["Spell - ", "Ability - ", "Combo - ", "Spell- "];

		private static string StripRankSuffix(string name, out string suffix)
		{
			suffix = "";
			var i = name.LastIndexOf(' ');
			if (i <= 0 || i == name.Length - 1)
				return name;

			for (var k = i + 1; k < name.Length; k++)
				if (!char.IsAsciiDigit(name[k]))
					return name;

			suffix = name[i..];
			return name[..i];
		}

		public static Parsed ParseName(string name)
		{
			var parts = name.Split(':', StringSplitOptions.TrimEntries).Where(p => p.Length > 0).ToArray();
			var tail = parts.Length > 0 ? parts[^1] : name.Trim();

			string? tree = null;
			string? group = null;
			if (parts.Length >= 2)
				tree = parts[0];
			if (parts.Length >= 3)
				group = parts[1];

			// The rank is a trailing integer, bare ("... 5") or parenthesised ("... (3)").
			var rank = 0;
			var m = RankSuffix.Match(tail);
			if (m.Success)
			{
				rank = int.Parse(m.Groups["n"].Value);
				tail = tail[..m.Index].TrimEnd();
			}

			return new Parsed(tree, group, tail.Length > 0 ? tail : name.Trim(), rank);
		}

		private static readonly Regex RankSuffix = new Regex(@"\s+(\((?<n>\d{1,3})\)|(?<n>\d{1,3}))$", RegexOptions.Compiled);

		// The record's name and DESCRIPTION. two shapes exist, and knowing only the first is what left 3,633 plaintext
		// records looking nameless - including every feat the three captured characters hold:
		//
		//   u32 form:  [u32 len][name]                                - a name alone
		//   u16 form:  [u16 nameLen][u16 descLen][name][description]
		//
		// Template 3187268 (the Hellfire hakotep unlocks on tape) is the u16 form: `08 00 4B 00 "Hellfire" "Reduces
		// the casting time of Hellfire Breath, but increases the re-use time."`. Both are scanned and whichever
		// VALIDATES wins; the u16 form is tried first because a length pair landing two printable runs back to back is
		// a far stronger signature than one u32 that merely looks plausible.
		//
		// Returns ("", "") when neither fits, so an unreadable record is skipped rather than guessed at.
		public static (string Name, string Description) ReadNameAndDescription(byte[] body)
		{
			for (var i = 8; i + 4 < body.Length; i++)
			{
				var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(i));
				var descLen = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(i + 2));
				if (nameLen is < 2 or > 96 || descLen is < 1 or > 1024 || i + 4 + nameLen + descLen > body.Length)
					continue;

				if (!IsPrintable(body, i + 4, nameLen) || !IsPrintable(body, i + 4 + nameLen, descLen))
					continue;

				return (DecodeText(body, i + 4, nameLen), DecodeText(body, i + 4 + nameLen, descLen));
			}

			for (var i = 8; i + 4 < body.Length; i += 4)
			{
				var len = Word(body, i);
				if (len is < 2 or > 96 || i + 4 + len > body.Length || !IsPrintable(body, i + 4, (int)len))
					continue;

				return (DecodeText(body, i + 4, (int)len), "");
			}

			return ("", "");
		}

		// LATIN-1 printable, not ASCII. The descriptions carry CP1252 typography - template 3186541 ("Demonic Leech")
		// has a 0x92 curly apostrophe in "The herald's Body and Spirit Wrack combo..." - and capping at 0x7E rejected
		// the whole record, which is how six of the captured characters' feats stayed missing after the u16 shape was
		// understood. Wire strings in this client are Latin-1 everywhere else too.
		// The strings are CP1252, not Latin-1: the descriptions use typographic punctuation, and 0x91-0x94 / 0x96-0x97 /
		// 0x85 land in Latin-1's C1 control block rather than on the quotes and dashes they mean. Decoding as Latin-1
		// silently drops them - "the necromancer's Pestilential Blast" comes out as "the necromancers Pestilential
		// Blast". Only that 0x80-0x9F window differs between the two encodings, so it is mapped explicitly rather than
		// by pulling in the CodePages provider for one range.
		private static string DecodeText(byte[] body, int start, int length)
		{
			var chars = new char[length];
			for (var i = 0; i < length; i++)
			{
				var b = body[start + i];
				chars[i] = b switch
				{
					0x82 => '\u201A', 0x84 => '\u201E', 0x85 => '\u2026', 0x8B => '\u2039',
					0x91 => '\u2018', 0x92 => '\u2019', 0x93 => '\u201C', 0x94 => '\u201D',
					0x95 => '\u2022', 0x96 => '\u2013', 0x97 => '\u2014', 0x9B => '\u203A',
					_ => (char)b
				};
			}

			return new string(chars);
		}

		private static bool IsPrintable(byte[] body, int start, int length)
		{
			for (var i = start; i < start + length; i++)
			{
				if (body[i] is < 0x20 or 0x7F)
					return false;
			}

			return true;
		}

		// Reads the wire-id -> template-id map out of RDB 1000042 id 1 - the resource FeatTable_t::LoadStaticData
		// loads. Header [u32 type][u32 id][u32 1][u32 count][u32 version], then `count` 48-byte entries whose first
		// two words are (wireId, templateId) and whose 11th is the base index.
		public static (List<(uint Wire, uint Template, uint BaseIndex, uint RootFlag)> Map, List<(uint Wire, int Sequence, uint Requires)> Prereqs)
			ReadIdMapAndPrereqs(RdbReader rdb)
		{
			var map = new List<(uint, uint, uint, uint)>();
			var prereqs = new List<(uint, int, uint)>();
			var matches = rdb.EntriesOfType(FeatTableType).Where(e => e.Id == FeatTableId).ToList();
			if (matches.Count == 0)
				return (map, prereqs);

			var entry = matches[0];
			byte[] body;
			try
			{
				body = rdb.ReadDecompressed(entry);
			}
			catch
			{
				return (map, prereqs);
			}

			return (ParseIdMap(body), ParsePrereqs(body));
		}

		// Split out from the RDB read so it can be tested against bytes without the client install.
		public static List<(uint Wire, uint Template, uint BaseIndex, uint RootFlag)> ParseIdMap(byte[] body)
		{
			var map = new List<(uint, uint, uint, uint)>();
			if (body.Length < MapHeaderLength || Word(body, 0) != FeatTableType)
				return map;

			var count = (int)Word(body, 12);
			if (count <= 0 || MapHeaderLength + ((long)count * MapEntryLength) > body.Length)
				return map;

			for (var i = 0; i < count; i++)
			{
				var at = MapHeaderLength + (i * MapEntryLength);
				var wire = Word(body, at);
				var template = Word(body, at + 4);
				if (wire == 0 || template == 0)
					continue; // a blank slot, not a mapping - carrying it would put a 0 -> 0 row in the table

				map.Add((wire, template, Word(body, at + 40), Word(body, at + 32)));
			}

			return map;
		}

		// The client's FEATCLASS table (RDB 1000043 id 1) - what a class may train, and what the client trains for
		// itself. Read here rather than in its own importer because it shares this one's RdbReader and is the
		// same subsystem's data.
		private static List<FeatClassEntry> ReadClassEntries(RdbReader rdb)
		{
			var matches = rdb.EntriesOfType(FeatClassType).Where(e => e.Id == FeatClassTableId).ToList();
			if (matches.Count == 0)
				return [];

			try
			{
				return ParseClassEntries(rdb.ReadDecompressed(matches[0]));
			}
			catch
			{
				return [];
			}
		}

		/// <summary>
		///     Parses the featclass table's body. Split out from the RDB read so it can be tested against bytes
		///     without the client install, exactly like <see cref="ParseIdMap" />.
		/// </summary>
		/// <remarks>
		///     `[u32 type][u32 id][u32 1][u32 count][u32 version]` then `count` 40-byte entries of ten words:
		///     <c>[rowId][class][level][wireFeatId][autotrain][treeId][column][flag][tier][pointsRequired]</c>. The
		///     class word carries the <see cref="ConanClass" /> value directly - all twelve appear - and 0 for the
		///     188 rows that name no class.
		///     <para>
		///         The client's own parser (<c>FUN_0078e2b0</c>) accepts version 2 or 3 and checks the 40-byte stride
		///         on version 2; the shipped table is version 3. Word 4 is the one that matters - it is what
		///         <c>FUN_0078cdc0</c> tests before calling the autotrain walk.
		///     </para>
		/// </remarks>
		public static List<FeatClassEntry> ParseClassEntries(byte[] body)
		{
			var entries = new List<FeatClassEntry>();
			if (body.Length < MapHeaderLength || Word(body, 0) != FeatClassType)
				return entries;

			var count = (int)Word(body, 12);
			if (count <= 0 || MapHeaderLength + ((long)count * ClassEntryLength) > body.Length)
				return entries;

			for (var i = 0; i < count; i++)
			{
				var at = MapHeaderLength + (i * ClassEntryLength);
				var w = new uint[ClassEntryWords];
				for (var c = 0; c < ClassEntryWords; c++)
					w[c] = Word(body, at + (c * 4));

				if (w[0] == 0 || w[3] == 0)
					continue; // a blank slot, not an entry - carrying it would put a row naming no feat in the table

				entries.Add(new FeatClassEntry
				{
					Id = w[0],
					Class = w[1] == 0 ? null : (ConanClass)w[1],
					Level = w[2],
					FeatId = w[3],
					Autotrain = w[4] != 0,
					TreeId = w[5],
					TreeColumn = w[6],
					Flag = w[7],
					Tier = w[8],
					TreePointsRequired = w[9]
				});
			}

			return entries;
		}

		// The client's feat point COST table (RDB 1000099 id 1) - the price of one AA perk rank. Read here
		// beside the featclass table because it is keyed by that table's row ids and comes off the same RdbReader.
		private static List<FeatPerkCost> ReadPerkCosts(RdbReader rdb)
		{
			var matches = rdb.EntriesOfType(PerkCostType).Where(e => e.Id == PerkCostTableId).ToList();
			if (matches.Count == 0)
				return [];

			try
			{
				return ParsePerkCosts(rdb.ReadDecompressed(matches[0]));
			}
			catch
			{
				return [];
			}
		}

		/// <summary>
		///     Parses the feat point-cost table's body. Split out from the RDB read for the same reason as
		///     <see cref="ParseClassEntries" /> - so it can be tested against bytes without the client install.
		/// </summary>
		/// <remarks>
		///     `[u32 type][u32 id][u32 version][u32 ?][u32 count]` - the count is the FIFTH word here, unlike the two
		///     20-byte-header tables above - then `count` twelve-byte records of
		///     <c>[featclassRowId][pointType][cost]</c>.
		///     <para>
		///         The client's own parse callback (<c>FUN_0078e560</c>) rejects any version but 1 and requires
		///         `length &gt;= count * 0xC`; its per-record tail is a plain <c>vector&lt;12-byte&gt;::push_back</c>,
		///         so nothing is dropped or scaled. <c>GetPointCost</c> (<c>FUN_01506700</c>) then reads word 1 at
		///         <c>+4</c> and word 2 at <c>+8</c> - see <see cref="FeatPerkCost" /> for what word 1 means.
		///     </para>
		///     <para>
		///         A row whose point type is not one the client switches on is dropped rather than stored: the
		///         column is an enum the client enumerates exhaustively (2 / 3 / 4), so an unknown value is a
		///         mis-read of the table rather than a pool we have yet to name. The shipped table has none.
		///     </para>
		/// </remarks>
		public static List<FeatPerkCost> ParsePerkCosts(byte[] body)
		{
			var costs = new List<FeatPerkCost>();
			if (body.Length < MapHeaderLength || Word(body, 0) != PerkCostType)
				return costs;

			var count = (int)Word(body, 16);
			if (count <= 0 || MapHeaderLength + ((long)count * PerkCostEntryLength) > body.Length)
				return costs;

			for (var i = 0; i < count; i++)
			{
				var at = MapHeaderLength + (i * PerkCostEntryLength);
				var pool = Word(body, at + 4);
				if (pool is not ((uint)TokenPool.AltAdvancementPvPToken or (uint)TokenPool.AltAdvancementPvEToken or (uint)TokenPool.AltAdvancementGeneralToken))
					continue;

				costs.Add(new FeatPerkCost
				{
					FeatClassEntryId = Word(body, at),
					PointType = (TokenPool)pool,
					Cost = Word(body, at + 8)
				});
			}

			return costs;
		}

		/// <summary>
		///     Fills <see cref="ClassSpell.GrantLevel" /> from the featclass table: the level of the AUTO-TRAINED feat
		///     that teaches the spell is the level retail grants it at.
		/// </summary>
		/// <remarks>
		///     <b>14 of 14.</b> Every capture-proven grant level in the database is reproduced exactly by this
		///     derivation, across three classes - including all ten where <c>Spells.Level</c> disagrees with the
		///     capture (<c>Frenzy</c> 5 vs 25, <c>Ice Shackle</c> 5 vs 20, <c>Contract of Protection</c> 5 vs 10,
		///     <c>Desecrating Essence</c> 3 vs 5,...). <c>Spells.Level</c> matches only 4 of the 14. So this is the
		///     same fact the captures record, available offline for the whole catalog instead of the 14 rows a
		///     capture happened to catch.
		///     <para>
		///         Two further controls, because agreeing with 14 rows is a small sample:
		///         <list type="bullet">
		///             <item><description>
		///                 <b>Ladders.</b> Over the 86 families whose every rank resolves, this level is monotonic on
		///                 <b>all</b> of them; <c>Spells.Level</c> breaks one - <c>Quell the Ether</c>
		///                 (45/30/45/60/75). It reads 15/30/45/60/75 here.
		///             </description></item>
		///             <item><description>
		///                 <b>The captured spellbooks.</b> A level-24 Herald of Xotli holds
		///                 <c>Hellfire Breath (Rank 1)</c> and <c>Arcane Abatement (Rank 1)</c>, which
		///                 <c>Spells.Level</c> rates 25 and 30 - two spells retail demonstrably gave him that the
		///                 stated level says he cannot have. This level violates no captured character's book
		///                 anywhere: 0 violations over 196 resolved spells against 2.
		///             </description></item>
		///         </list>
		///     </para>
		///     <para>
		///         A capture still wins. It never has to - they agree on all 14 - but the rule that retail leads
		///         should not be quietly inverted by a derivation that merely happens to match it.
		///     </para>
		///     <para>
		///         MIN over the teaching feats, and per class. A spell taught by two auto-trained feats arrives at
		///         the earlier one; and the same spell genuinely unlocks at different levels for different classes,
		///         which is why this writes <see cref="ClassSpell" /> rather than <c>Spells.Level</c> - a per-class
		///         fact cannot live on a per-spell column. That is also what the 36 spells with several feat levels
		///         are: not ambiguity, just more than one class.
		///     </para>
		///     <para>
		///         Only the AUTO-TRAINED feats. A tree feat's level is when the feat may be BOUGHT, not when its
		///         spell is handed over - the player may never buy it - so folding those in would state a grant that
		///         does not happen.
		///     </para>
		/// </remarks>
		private static async Task<int> DeriveClassSpellGrantLevels(DatabaseContext db, ILogger? logger)
		{
			var levels = await (from entry in db.FeatClassEntries.Where(e => e.Autotrain && e.Class != null)
				join map in db.FeatIdMaps on entry.FeatId equals map.WireFeatId
				join grant in db.FeatSpellGrants on map.TemplateId equals grant.FeatId
				group entry.Level by new { Class = entry.Class!.Value, grant.SpellId }
				into g
				select new { g.Key.Class, g.Key.SpellId, Level = g.Min() }).ToListAsync();

			if (levels.Count == 0)
				return 0;

			var rows = (await db.ClassSpells.ToListAsync()).ToDictionary(c => (c.Class, c.SpellId));
			var levelOf = await db.Spells.Select(sp => new { sp.Id, sp.Level }).ToDictionaryAsync(x => x.Id, x => x.Level);
			var written = 0;
			var access = 0;
			foreach (var derived in levels)
			{
				if (derived.Level is 0 or > byte.MaxValue)
					continue;

				if (!rows.TryGetValue((derived.Class, derived.SpellId), out var row))
				{
					// The schedule is also a membership statement: a feat the client auto-trains FOR this class
					// teaches this spell, so the class has access to it. That is the client's own word, and it reaches
					// what `ClassSpells`' usual source cannot - membership is derived from `Spell.GuiStackingLine`'s
					// `ConanClass * 1000 + index` encoding, and every spell this adds carries a line that is not in
					// that form (71, 76, 232), so the class map was blind to them by construction.
					//
					// level > 0 only, and the exclusion is the whole safety of this. Every class auto-trains the
					// four `Dance:` emotes at level 5, and a Level-0 record belongs to no class - mounts, pets,
					// emotes and travel unlocks are restored from the character's own rows on login
					// (`GrantCharacterSpells`), never from a class query. Writing them here would claim that a
					// Barbarian's class catalog contains `Dance: Stygian`, which is what the Level-0 rule exists to
					// prevent. It is the difference between 12 rows and 57.
					if (!levelOf.TryGetValue(derived.SpellId, out var spellLevel) || spellLevel == 0)
						continue;

					row = new ClassSpell
					{
						Class = derived.Class,
						SpellId = derived.SpellId
					};
					db.ClassSpells.Add(row);
					rows[(derived.Class, derived.SpellId)] = row;
					access++;
				}

				if (row.GrantLevel != null)
					continue;

				row.GrantLevel = (byte)derived.Level;
				written++;
			}

			if (written > 0 || access > 0)
				await db.SaveChangesAsync();

			logger?.LogInformation(
				"RdbFeatImporter: derived {Written} ClassSpell.GrantLevel(s) and {Access} class-access row(s) from the featclass table ({Pairs} (class, spell) pairs offered).",
				written, access, levels.Count);

			return written;
		}

		/// <summary>
		///     The level each class is granted each special ability at, by the client's own schedule: the lowest level at
		///     which the featclass table auto-trains, for that class, a feat whose template grants the ability (kind
		///     53182 <c>SpecialAbility</c>, see <see cref="ParseSpecialAbilityGrantList" />). Keyed by the ability's tag,
		///     which is <see cref="Ability.Data0" /> on the ability side.
		/// </summary>
		/// <remarks>
		///     Read from <c>FeatClassEntries</c> and <c>FeatIdMaps</c> as this module stored them, plus the feat
		///     template bodies, so it answers for the report the same as for the import.
		///     <para>
		///         A grant's own condition is evaluated per class (<see cref="FeatAbilityGrant.Applies" />). Fury of the
		///         Slave is auto-trained for every class at levels 1 to 4, but grants Furious Inspiration only where
		///         SpecializedClass == 22: read without the condition it hands the Conqueror's ability to all twelve,
		///         and the captured level-80 Barbarian and Tempest of Set hold no such thing.
		///     </para>
		/// </remarks>
		public static async Task<Dictionary<(ConanClass Class, uint Tag), byte>> ClassAbilityLevels(DatabaseContext db, RdbReader rdb)
		{
			var autotrained = await (from entry in db.FeatClassEntries.Where(e => e.Autotrain && e.Class != null && e.Level > 0)
				join map in db.FeatIdMaps on entry.FeatId equals map.WireFeatId
				select new { Class = entry.Class!.Value, entry.Level, map.TemplateId }).ToListAsync();

			var templates = autotrained.Select(a => a.TemplateId).ToHashSet();
			var tags = new Dictionary<uint, IReadOnlyList<SpecialAbilityGrant>>();
			foreach (var e in rdb.EntriesOfType(TemplateType))
			{
				if (e.Size == 0 || !templates.Contains(e.Id))
					continue;

				try
				{
					tags[e.Id] = ParseSpecialAbilityGrantList(rdb.ReadDecompressed(e));
				}
				catch
				{
					// an unreadable template grants nothing we can see; the import of the template itself skips it too
				}
			}

			var levels = new Dictionary<(ConanClass, uint), byte>();
			foreach (var a in autotrained)
			{
				if (a.Level > byte.MaxValue || !tags.TryGetValue(a.TemplateId, out var list))
					continue;

				foreach (var grant in list)
				{
					if (!FeatAbilityGrant.Applies(grant.Criterion?.Id, grant.Criterion?.Value, grant.Criterion?.Operator, a.Class))
						continue;

					if (!levels.TryGetValue((a.Class, grant.Tag), out var have) || a.Level < have)
						levels[(a.Class, grant.Tag)] = (byte)a.Level;
				}
			}

			return levels;
		}

		/// <summary>
		///     Re-applies the client's schedule to <see cref="ClassAbility" /> and <see cref="ClassCombo" /> - see
		///     <see cref="DeriveClassAbilityLevels" /> and <see cref="DeriveClassComboLevels" />. For the capture-side
		///     derivations, which run after this module and lower a level to the lowest any class held it at: Hide held
		///     at 5 by a Barbarian would otherwise reach the Necromancer, who is granted it at 10.
		/// </summary>
		public static async Task<int> ApplyClassSchedulesAsync(DatabaseContext db, string rdbDir, string? proxyBase = null, ILogger? logger = null)
		{
			using var rdb = new RdbReader(rdbDir, proxyBase);
			return await DeriveClassAbilityLevels(db, await ClassAbilityLevels(db, rdb), logger) + await DeriveClassComboLevels(db, logger);
		}

		/// <summary>
		///     Writes <see cref="ClassCombo" /> from the featclass schedule: a combo whose <c>Combo.FeatId</c> is a
		///     feat the table auto-trains for a class is that class's, at the lowest such level.
		/// </summary>
		/// <remarks>
		///     It agrees with every shipped row it shares a class with, and with every ding a capture shows: the
		///     Tortage starter combos (<c>Oar_Special</c> and the three <c>Slave_1</c> sweeps at 2, the
		///     <c>Slave_2</c> slams and <c>1h_Blunt/Oar_Special_Fancymove</c> at 4) are scheduled for the eight
		///     classes that are not Priest of Mitra, Tempest of Set, Demonologist or Necromancer, and the Guardian,
		///     Conqueror, Dark Templar, Assassin and Herald dings in the corpus carry them at exactly those levels -
		///     while the class-name-prefix derivation had them for the Barbarian and Ranger only. The Priest's and
		///     Necromancer's dings carry no combo book, as the schedule says.
		///     <para>
		///         A level-0 row is the captured create kit and is left alone: the schedule states 1 for the race
		///         dances and the Ranger's sneak attacks, which grants the same thing at the same moment.
		///     </para>
		/// </remarks>
		private static async Task<int> DeriveClassComboLevels(DatabaseContext db, ILogger? logger)
		{
			var scheduled = await (from entry in db.FeatClassEntries.Where(e => e.Autotrain && e.Class != null && e.Level > 0 && e.Level <= byte.MaxValue)
				join map in db.FeatIdMaps on entry.FeatId equals map.WireFeatId into maps
				from map in maps.DefaultIfEmpty()
				join combo in db.Combos on true equals true
				where combo.FeatId == entry.FeatId || (map != null && combo.FeatId == map.TemplateId)
				group entry.Level by new { Class = entry.Class!.Value, ComboId = combo.Id }
				into g
				select new { g.Key.Class, g.Key.ComboId, Level = g.Min() }).ToListAsync();

			var rows = (await db.ClassCombos.ToListAsync()).ToDictionary(c => (c.Class, c.ComboId));
			var written = 0;
			foreach (var s in scheduled)
			{
				if (!rows.TryGetValue((s.Class, s.ComboId), out var row))
				{
					row = new ClassCombo { Class = s.Class, ComboId = s.ComboId, Level = (byte)s.Level };
					db.ClassCombos.Add(row);
					rows[(s.Class, s.ComboId)] = row;
					written++;
					continue;
				}

				if (row.Level == 0 || row.Level == s.Level)
					continue;

				row.Level = (byte)s.Level;
				written++;
			}

			if (written > 0)
				await db.SaveChangesAsync();

			logger?.LogInformation("RdbFeatImporter: {Written} ClassCombo row(s) set from the featclass schedule ({Pairs} (class, combo) pairs offered).", written, scheduled.Count);
			return written;
		}

		/// <summary>
		///     Writes <see cref="ClassAbility" /> from <see cref="ClassAbilityLevels" />: a row for every (class,
		///     ability) the schedule grants, at the schedule's level.
		/// </summary>
		/// <remarks>
		///     This replaces the capture-derived level wherever the schedule speaks. A login capture does not observe a
		///     grant: it shows that a character of level N holds an ability, which bounds the unlock from above and
		///     nothing more. Recording that N as the unlock is what put Hide and Search at 23 for ten classes (the
		///     first holder was a level-23 Assassin) and the pet commands at 80. The schedule agrees with every grant a
		///     capture does observe at a ding - Hide at 5 for Barbarian and Ranger, Search at 10 for Barbarian and Bear
		///     Shaman, the pet commands at 5 for the Necromancer, Blood Rage and Reaver Stance at 10 - and with every
		///     login bound.
		///     <para>
		///         Only abilities a grant has been captured for are written (<see cref="Ability.Data0" /> is known
		///         only from a 0x2052, like the key), and mount abilities never, since they come with the mount.
		///         A row the schedule does not speak for keeps its captured level.
		///     </para>
		/// </remarks>
		private static async Task<int> DeriveClassAbilityLevels(DatabaseContext db, Dictionary<(ConanClass Class, uint Tag), byte> levels, ILogger? logger)
		{
			if (levels.Count == 0)
				return 0;

			var abilities = (await db.Abilities.ToListAsync())
				.Where(a => a.Data0 != 0 && !a.IsMountAbility)
				.GroupBy(a => a.Data0)
				.ToDictionary(g => g.Key, g => g.Select(a => a.Id).ToList());
			var rows = (await db.ClassAbilities.ToListAsync()).ToDictionary(c => (c.Class, c.AbilityId));
			var written = 0;
			foreach (var ((cls, tag), level) in levels)
			{
				if (!abilities.TryGetValue(tag, out var ids))
					continue;

				foreach (var id in ids)
				{
					if (!rows.TryGetValue((cls, id), out var row))
					{
						row = new ClassAbility { Class = cls, AbilityId = id, Level = level };
						db.ClassAbilities.Add(row);
						rows[(cls, id)] = row;
						written++;
						continue;
					}

					if (row.Level == level)
						continue;

					row.Level = level;
					written++;
				}
			}

			if (written > 0)
				await db.SaveChangesAsync();

			logger?.LogInformation("RdbFeatImporter: {Written} ClassAbility row(s) set from the featclass schedule ({Pairs} (class, ability tag) pairs offered).", written, levels.Count);
			return written;
		}

		// The PREREQUISITE edges of the same entries: columns 2/3/4 (offsets +8/+12/+16) are wire feat ids a feat
		// depends on, zero where unused. Returned in column order so the rows keep the client's ordering.
		public static List<(uint Wire, int Sequence, uint Requires)> ParsePrereqs(byte[] body)
		{
			var edges = new List<(uint, int, uint)>();
			if (body.Length < MapHeaderLength || Word(body, 0) != FeatTableType)
				return edges;

			var count = (int)Word(body, 12);
			if (count <= 0 || MapHeaderLength + ((long)count * MapEntryLength) > body.Length)
				return edges;

			for (var i = 0; i < count; i++)
			{
				var at = MapHeaderLength + (i * MapEntryLength);
				var wire = Word(body, at);
				if (wire == 0)
					continue;

				for (var slot = 0; slot < PrereqSlots; slot++)
				{
					var requires = Word(body, at + 8 + (slot * 4));
					if (requires != 0)
						edges.Add((wire, slot, requires));
				}
			}

			return edges;
		}

		// The record's tail, after the name: [u32 2][u32 14][u32 ListFrame(n)] then n x 40-byte effect elements whose
		// last two words are (StatId, Value). The eight leading words of an element are a fixed descriptor.
		// Returns an empty list when the tail is not this shape - some records carry no effect block at all.
		// The feat's stat modifiers, via the shared template-region parser.
		//
		// Feats, spells and items are the same record layout - `[u32 type][u32 id][u32 1000000][...]` - so they share
		// this region and its parser, which the spell importer also uses. Hand-rolling a second reader here does not
		// work: a fixed stride, a kind-range delimiter and a measured per-kind width table all mis-walk the list,
		// because the records are not uniformly strided. Parse anchors on the 6-word signature `4,0,1,0,2,9` inside
		// the 10-word record instead, which is stride-independent.
		//
		// It also carries the kind, which a positional reader cannot: a 53067 record is a percent modifier, so
		// reading it as flat turns "+2% Critical Rating" into "+200".
		//
		// `ParseStatModifiers`, not `Parse`. `Parse` is the POSITIONAL pair view - payload words 0 and
		// 1, whatever they mean - and (stat, value) is only where those words sit on `Modify`. Of the 29 kinds the
		// feat catalog carries, five put a stat in word 0 and a magnitude in word 1; the rest were imported as
		// nonsense, the worst of them `DisplayLearnAbility` (Line, 187), whose 110 rows read as `Health += 4232751`
		// because word 0 happened to be 1. `--report feat-effect-kinds` prints the census the gate is built on.
		// The excluded ones are not lost: the spell- and line-scoped kinds have their own tables, and
		// what remains is undecoded rather than dropped.
		public static IReadOnlyList<ItemTemplateStatModifiers.Modifier> ParseEffects(byte[] body)
		{
			return body.Length <= 12
				? []
				: [.. ItemTemplateStatModifiers.ParseStatModifiers(body.AsSpan(12)).Where(m => m.Kind != SpecialAbilityKind)];
		}

		// The feat's spell modifiers: the records the stat parser REJECTS, because their payload's first word
		// is a spell-line id rather than a stat id and so fails its `statId < 0x1000` bound. `Decomposition` rank 5
		// carries (41000, 3500) - Necromancer line 0 (Flesh to Worms), +35.00% - which is exactly what the client's
		// own tooltip draws.
		//
		// Kind 53075 only. The catalog has ~9 more kinds in this same shape (53209 alone is 3,235 records, and has its
		// own parser below), and for those what the element points at is decoded while what its payload means is not.
		// That distinction is the whole reason they stay out: a reference space is checkable (resolve the ref and see
		// whether it hits), a
		// magnitude is not, and importing a value as a percent because it sits where 53075's percent sits is exactly
		// the invention this gate exists to prevent - on a third of the feat catalog.
		//
		// The ref spaces, each resolved against the shipped catalogs and corroborated by the feat's own LDB tooltip:
		//
		//   53209  x3235  a combo id (Combos.Id). `Dread Lord` - "Reduces the reuse time of all combos" - carries six,
		//                 every one a DarkTemplar_NN_lifetapbuff combo. Its payload is decoded and imported now, as
		//                 FeatComboModifier - see ParseComboModifiers. The "value 0 throughout" that made it look like
		//                 a pure reference was key 66 on a cooldown-only feat; the magnitude was in key 67, which the
		//                 pair view cannot reach.
		//   53062   x475  a spell line id (Spell.GuiStackingLine), the same space 53075 uses. `Brutal Maiming` - "Increases the
		//                 chance of the Disable combo inflicting critical damage" - points at 20410, which is the
		//                 Guardian's `Disable` line, by name. Its value (147) is not a percent and is undecoded.
		//   53019  x1010  a spell template id (Spell.Id), and a grant rather than a modifier: `Spell Unlocking 60-80`
		//                 points at Drain Essence ranks 1-4, Blood Pact and Covenant of Vengeance. Its `value` repeats
		//                 its own kind (53019), i.e. a sentinel, not a magnitude.
		//   53212   x421  a PROC: the pair view read its `Spell` slot (key 88) and called it a grant because the feat
		//                 is named for that spell (`Touch of Death` -> the spell `Touch of Death`). It also carries a
		//                 combo (key 187) to hang the proc off, a second proc spell for the target, a trigger and a
		//                 magnitude - decoded and imported now, with 53070, as FeatProc. See ParseProcs.
		//   53054   x593  a spell template id (`Fiendish Hand` -> `Dark Hand`, `Combo - Skewer` -> `Skewered`), but
		//                 with a varying value and several records per (feat, spell) - three on Fiendish Hand carrying
		//                 347/348/349. Undecoded.
		//   53030   x962  the per-spell twin of 53075: key 187 is a `Spell.Id` (238 of 240 distinct refs resolve)
		//                 where 53075 carries a line, and `Value` the same signed percent x100. IMPORTED as a
		//                 FeatSpellModifier with SpellId set - see ParseSpellModifiers below.
		//                 Not "the `Dimach Item` crafting entries, all pointing at one constant ref (43464) with
		//                 value 100": those rows merely sort first by feat id, and behind them are 239 other targets
		//                 and 55 distinct values including a -20/-40/-60% ladder.
		//
		// So three of the six are grants, not modifiers, which is a second reason the shape is not enough: importing
		// them here would file a spell the feat gives you as a boost to a spell you already have. Survey them with
		// `--report feat-spell-modifiers`, which prints each kind with its feat name and the LDB description.
		public static IReadOnlyList<SpellHitPercentModifier> ParseSpellModifiers(byte[] body)
		{
			if (body.Length <= 12)
				return [];

			var mods = new List<SpellHitPercentModifier>();
			foreach (var e in ItemTemplateStatModifiers.ParseElements(body.AsSpan(12)))
			{
				if (e.Kind != LineHitPercentKind && e.Kind != SpellHitPercentKind)
					continue;

				// Read by key, and by the key the kind says: 53075 carries its target in the line slot (1) and 53030
				// in the spell slot (187). The pair view lands on both by luck of position - the target is payload
				// word 0 either way - which is exactly the coincidence that makes it unsafe to rely on.
				var target = e.Value(e.Kind == LineHitPercentKind ? GameActionTypes.KeyLine : GameActionTypes.KeySpellHitPercentTarget);
				var percent = e.Value(GameActionTypes.KeyValue);
				if (target is null or 0 || percent is null)
					continue;

				mods.Add(new SpellHitPercentModifier(e.Kind, target.Value, (int)percent.Value));
			}

			return mods;
		}

		/// <summary>
		///     One parsed kind-53075/53030 element: the target - a <c>Spell.GuiStackingLine</c> under 53075 and a
		///     <c>Spell.Id</c> under 53030 - and the signed percent ×100 both carry in <c>Value</c>.
		/// </summary>
		public readonly record struct SpellHitPercentModifier(uint Kind, uint TargetId, int PercentHundredths);

		// The (reference, magnitude) pair whose payload is decoded, in its two target spaces: a spell line (53075) and
		// a single spell (53030). Same three slots, same signed percent x100.
		private const uint LineHitPercentKind = 53075;
		private const uint SpellHitPercentKind = 53030;

		// The spells the feat grants: kind 53019 `Spell`, a one-slot element carrying a spell template id.
		// A grant, not a modifier - see FeatSpellGrant.
		public static IReadOnlyList<uint> ParseSpellGrants(byte[] body)
		{
			return body.Length <= 12
				? []
				: [.. ItemTemplateStatModifiers.ParseElements(body.AsSpan(12))
					.Where(e => e.Kind == SpellGrantKind)
					.Select(e => e.Value(GameActionTypes.KeyValue) ?? 0)
					.Where(id => id != 0)];
		}

		/// <summary>
		///     The special abilities the feat grants: kind 53182 <c>SpecialAbility</c>, whose key-77 <c>Hash</c> slot is
		///     the ability's four-character tag - the word a 0x2052 grant carries as <see cref="Ability.Data0" />
		///     (<c>V3SM</c> on every Hide In Shadows feat and on the captured Hide grant, <c>DPCN</c> on every
		///     Perception feat and on Search, <c>EOHT</c> on the crafting ranks and on the recipe book).
		/// </summary>
		public static IReadOnlyList<uint> ParseSpecialAbilityGrants(byte[] body)
		{
			return [.. ParseSpecialAbilityGrantList(body).Select(g => g.Tag).Distinct()];
		}

		/// <summary>
		///     <see cref="ParseSpecialAbilityGrants" /> with each grant's condition: the single comparison the element's
		///     criteria run makes, past the subject selector (<c>[0, 0, 26]</c>) that pushes nothing.
		/// </summary>
		/// <remarks>
		///     18 of the catalog's 1,723 elements carry one, all of the same shape - Archetype or SpecializedClass,
		///     Equal or Unequal (see <see cref="FeatAbilityGrant.CriterionStat" />). An element whose run is anything
		///     else is left out rather than granted unconditionally, because what it gates is then unknown.
		/// </remarks>
		public static IReadOnlyList<SpecialAbilityGrant> ParseSpecialAbilityGrantList(byte[] body)
		{
			if (body.Length <= 12)
				return [];

			var grants = new List<SpecialAbilityGrant>();
			foreach (var e in ItemTemplateStatModifiers.ParseElements(body.AsSpan(12)).Where(e => e.Kind == SpecialAbilityKind))
			{
				if ((e.Value(SpecialAbilityHashKey) ?? 0) is not (var tag and not 0))
					continue;

				var comparisons = e.Criteria.Where(c => !(c.Id == 0 && c.Value == 0 && c.Operator == SubjectSelectorOperator)).ToList();
				if (comparisons.Count > 1 || comparisons.Any(c => !IsGrantCondition(c)))
					continue;

				var grant = new SpecialAbilityGrant(tag, comparisons.Count == 1 ? comparisons[0] : null);
				if (!grants.Contains(grant))
					grants.Add(grant);
			}

			return grants;
		}

		private static bool IsGrantCondition(ItemTemplateStatModifiers.Criterion c)
		{
			return c.Id is FeatAbilityGrant.ArchetypeStat or FeatAbilityGrant.SpecializedClassStat
				&& (CriteriaOperator)c.Operator is CriteriaOperator.Equal or CriteriaOperator.Unequal;
		}

		/// <summary>One ability grant on a feat: the ability's tag, and the condition it applies under, if any.</summary>
		public readonly record struct SpecialAbilityGrant(uint Tag, ItemTemplateStatModifiers.Criterion? Criterion);

		// The no-operand criterion that opens a SpecialAbility element's condition run: a subject selector, which
		// pushes nothing for the comparison after it to read (docs/re/criteria-grammar.md).
		private const uint SubjectSelectorOperator = 26;

		// `SpecialAbility`'s keys are [39 Value, 77 Hash, 84 Level, 174 Substate] (docs/re/gameaction-keylists.tsv).
		private const int SpecialAbilityHashKey = 77;

		// The combos a feat upgrades: kind 53209 `UpgradeCombo`, `[187 combo, 66, 67]` - 3,235 records, the largest
		// single block in the feat catalog.
		//
		// Keys 66 and 67 are named out of the client, not inferred from the feat descriptions: the item-tooltip
		// builder `FUN_0149e450` reads `GameActionStat_e` 0x315 and 0x316 - which the key-index table maps to key 66
		// and key 67 - and branches on each one's SIGN to pick between the localised `UpgradeCombo_IncreaseDamage` /
		// `_DecreaseDamage` and `UpgradeCombo_IncreaseCooldown` / `_DecreaseCooldown` strings. So 66 is the combo's
		// damage delta and 67 its REUSE-time delta, both signed, both rendered as `value × 0.01` with a `%` suffix -
		// hundredths of a percent, the same scale kind 53075 uses. See docs/re/gameactionlist-grammar.md.
		//
		// Read both slots, and do not fall back to the pair view: it returns (combo, 66) and so reports every
		// cooldown feat as a no-op with `value = 0`, which is exactly what the catalog looked like before this.
		public static IReadOnlyList<ComboModifier> ParseComboModifiers(byte[] body)
		{
			if (body.Length <= 12)
				return [];

			var mods = new List<ComboModifier>();
			foreach (var e in ItemTemplateStatModifiers.ParseElements(body.AsSpan(12)))
			{
				if (e.Kind != UpgradeComboKind)
					continue;

				// Every slot must be present - a mis-sliced element carrying half a payload is worse than none - and
				// a record that moves NEITHER axis is a reference with no magnitude, which nothing can consume.
				var combo = e.Value(GameActionTypes.KeyUpgradeComboTarget);
				var damage = e.Value(GameActionTypes.KeyUpgradeComboDamage);
				var cooldown = e.Value(GameActionTypes.KeyUpgradeComboCooldown);
				if (combo is null or 0 || damage is null || cooldown is null || (damage == 0 && cooldown == 0))
					continue;

				mods.Add(new ComboModifier(e.Kind, combo.Value, (int)damage.Value, (int)cooldown.Value));
			}

			return mods;
		}

		/// <summary>One parsed kind-53209 element: the combo, and its two signed hundredths-of-a-percent deltas.</summary>
		public readonly record struct ComboModifier(uint Kind, uint ComboId, int DamagePercentHundredths, int CooldownPercentHundredths);

		// One weapon attack of a combo: kind 53250 `ChangeInheritedWeaponAttack`,
		// `[187 combo, 84 attack, 66 dps, 67 crit, 68 hate, 69 damageType]` - 315 records over 12 feats.
		//
		// The sibling of ParseComboModifiers, not a variant of it: 53209 moves the combo as a whole and this moves
		// one of its two ATTACKS, along three axes 53209 has no slot for. Every slot is named out of the client's own
		// tooltip branch at `014a1dc5` - see GameActionTypes and docs/re/gameactionlist-grammar.md.
		//
		// The SCALES differ from 53209's even though keys 66/67 are the same two GameActionStat slots: 53250's key
		// 66 is a whole percent (raw int + `%`) and its key 67 a crit-chance RATING (`× 0.025`), where 53209 renders
		// both `× 0.01`. Carrying 53209's units across would report `Fierce Opening`'s +30% as +0.30%.
		public static IReadOnlyList<ComboAttackModifier> ParseComboAttackModifiers(byte[] body)
		{
			if (body.Length <= 12)
				return [];

			var mods = new List<ComboAttackModifier>();
			foreach (var e in ItemTemplateStatModifiers.ParseElements(body.AsSpan(12)))
			{
				if (e.Kind != ComboAttackKind)
					continue;

				var combo = e.Value(GameActionTypes.KeyComboAttackTarget);
				var slot = e.Value(GameActionTypes.KeyComboAttackSlot);
				var dps = e.Value(GameActionTypes.KeyComboAttackDps);
				var crit = e.Value(GameActionTypes.KeyComboAttackCriticalChance);
				var hate = e.Value(GameActionTypes.KeyComboAttackHate);
				var damageType = e.Value(GameActionTypes.KeyComboAttackDamageType);

				// A mis-sliced element carrying half a payload is worse than none, and a record that moves no axis at
				// all is a reference with no magnitude, which nothing can consume.
				if (combo is null or 0 || slot is null || dps is null || crit is null || hate is null || damageType is null)
					continue;

				if (dps == 0 && crit == 0 && hate == 0 && damageType == 0)
					continue;

				// The client REFUSES to render any other selector - its branch returns rather than falling through -
				// so a third value is a mis-slice, not a third attack we do not model yet.
				if (slot is not (0 or 1))
					continue;

				mods.Add(new ComboAttackModifier(e.Kind, combo.Value, (ComboAttackSlot)slot.Value, (int)dps.Value, (int)crit.Value, (int)hate.Value, damageType.Value));
			}

			return mods;
		}

		/// <summary>One parsed kind-53250 element - see <see cref="FeatComboAttackModifier" /> for each field's unit.</summary>
		public readonly record struct ComboAttackModifier(uint Kind, uint ComboId, ComboAttackSlot Slot, int DpsPercent, int CriticalChanceRating, int HatePercent, uint DamageTypeId);

		// The PROCS a feat attaches: 53212 `AddComboProc` `[88, 236, 187 combo, 117, 237]` and 53070
		// `AddSpellLineProc` `[88, 236, 1 line, 117, 237, 73]` - one shape with the target space swapped, the same
		// pairing 53075/53030 and 53054/53062 have, so they share a table.
		//
		// The pair view is what hid these: it returns payload words 0 and 1, i.e. (key 88, key 236), so 53212 read as
		// "a spell template id, also a grant - the feat is named for the spell, value 0 throughout". The zero was the
		// second proc spell, empty on all but one record, and the combo it hangs off was three slots further along.
		//
		// The two spell slots are named by the client's own tooltip: it tests key 88 and key 236 for a valid spell
		// independently and renders `AddComboProcSelf` / `AddComboProcOther` / `AddComboProcBoth` accordingly, so 88
		// is the CARRIER's proc spell and 236 the target's. See docs/re/gameactionlist-grammar.md.
		public static IReadOnlyList<Proc> ParseProcs(byte[] body)
		{
			if (body.Length <= 12)
				return [];

			var procs = new List<Proc>();
			foreach (var e in ItemTemplateStatModifiers.ParseElements(body.AsSpan(12)))
			{
				if (e.Kind != ComboProcKind && e.Kind != SpellLineProcKind)
					continue;

				var isCombo = e.Kind == ComboProcKind;
				var target = e.Value(isCombo ? GameActionTypes.KeyProcComboTarget : GameActionTypes.KeyLine);
				var selfSpell = e.Value(GameActionTypes.KeyProcSelfSpell);
				var targetSpell = e.Value(GameActionTypes.KeyProcTargetSpell);
				var trigger = e.Value(GameActionTypes.KeyProcTrigger);
				var amount = e.Value(GameActionTypes.KeyProcAmount);

				// A proc with nothing to cast is not a proc, and one with nothing to hang off cannot be attached -
				// either way the element was mis-sliced rather than meaningful.
				if (target is null or 0 || trigger is null || amount is null || ((selfSpell ?? 0) == 0 && (targetSpell ?? 0) == 0))
					continue;

				procs.Add(new Proc(e.Kind, isCombo ? target.Value : null, isCombo ? null : target.Value, Nullable(selfSpell), Nullable(targetSpell), trigger.Value,
					(int)amount.Value));
			}

			return procs;

			static uint? Nullable(uint? slot)
			{
				return slot is null or 0
					? null
					: slot;
			}
		}

		/// <summary>
		///     One parsed kind-53212/53070 element. Exactly one of <paramref name="ComboId" /> /
		///     <paramref name="SpellLineId" /> is set - the kind says which - and at least one of the two proc spells.
		/// </summary>
		public readonly record struct Proc(uint Kind, uint? ComboId, uint? SpellLineId, uint? SelfSpellId, uint? TargetSpellId, uint Trigger, int Amount);

		private const uint SpellGrantKind = 53019;
		private const uint UpgradeComboKind = 53209;
		private const uint ComboProcKind = 53212;
		private const uint SpellLineProcKind = 53070;
		private const uint ComboAttackKind = 53250;


		// Kind 53182 is the client's `SpecialAbility` game action - a grant of a special ability, keyed
		// [39 Value, 77 Hash, 84 Level, 174 Substate] - and must not be imported as a stat modifier. Its element has the same
		// signature, so the shared parser returns it, and read as a (stat, amount) pair its Hash decodes to four ASCII
		// characters, identical across a whole feat family: 0x4450434E "DPCN" on every Perception feat, 0x5633534D "V3SM"
		// on every Hide In Shadows, 0x454F4854 "EOHT" on the crafting ranks. That hash is the ability's own tag
		// (`Ability.Data0`); `ParseSpecialAbilityGrants` reads it as one.
		//
		// As stats it was 1625 of 24946 rows and 480 of the 561 that landed on stats the client cannot name. The other
		// 1145 looked fine only because a small Value happens to be a valid stat id, which is why the whole kind is kept
		// out of the stat effects rather than the rows that failed a stat lookup.
		private const uint SpecialAbilityKind = 53182;

		// The effect block's start (past the [2][14][frame] header) and its element count, or (0, 0) when the record
		// carries no effect list. Exposed so `--report feat-effect-widths` measures exactly the bytes the importer
		// walks, rather than a second opinion about where the list begins.
		public static (int Start, int Count) EffectTail(byte[] body)
		{
			var tail = TailStart(body);
			if (tail + 12 > body.Length)
				return (0, 0);

			var frame = Word(body, tail + 8);
			if (frame == 0 || frame % ListUnit != 0)
				return (0, 0);

			var count = (int)(frame / ListUnit) - 1;
			return count <= 0 ? (0, 0) : (tail + 12, count);
		}

		// Where the tail begins: just past the u32-length-prefixed name.
		private static int TailStart(byte[] body)
		{
			for (var i = 8; i + 4 < body.Length; i += 4)
			{
				var len = Word(body, i);
				if (len is < 2 or > 96 || i + 4 + len > body.Length)
					continue;

				var printable = true;
				foreach (var b in body.AsSpan(i + 4, (int)len))
				{
					if (b is < 0x20 or > 0x7E)
					{
						printable = false;
						break;
					}
				}

				if (printable)
					return i + 4 + (int)len;
			}

			return body.Length;
		}

		private static uint Word(byte[] body, int offset)
		{
			return offset + 4 <= body.Length ? BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset)) : 0;
		}

		public readonly record struct Parsed(string? Tree, string? Group, string BaseName, int Rank);

		public readonly record struct Result(int Found, int Added, int Updated, int Unnamed, int Effects, int MapRows, int PrereqEdges, int SpellModifiers, int SpellStatModifiers,
			int SpellGrants, int AbilityGrants, int ComboModifiers, int ComboAttackModifiers, int Procs, int ClassRows, int PerkCostRows, int GrantLevels, int AbilityLevels);
	}
}
