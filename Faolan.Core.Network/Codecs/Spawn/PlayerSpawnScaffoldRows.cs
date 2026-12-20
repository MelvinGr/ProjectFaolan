using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;

namespace Faolan.Core.Network.Codecs.Spawn
{
	/// <summary>
	///     Maps the spawn scaffold between its wire form (PlayerSpawnScaffold) and the character's database rows
	///     (CharacterSkill, CharacterScaffoldPair, CharacterFeat, plus the appearance model CharacterBody and
	///     CharacterBodyResources), so a player spawn is generated from the database rather than spliced into captured
	///     template bytes. See docs/re/player-spawn-generation.md.
	/// </summary>
	/// <remarks>
	///     Buff and timer records are transient session state and are deliberately not stored: a buffed captured spawn
	///     extracts to the same rows as its unbuffed form. Fresh characters get the fresh-character defaults below,
	///     extracted from a create capture of a just-created character at world entry.
	///     <para>
	///         The appearance table is derived and never stored, <see cref="BuildAppearanceEntries" /> being its single
	///         generator: weighted entries from CharacterBodyResources through the MorphTarget registry, morph entries from
	///         CharacterBody. Persisting it as well would be two copies of one fact, and a missed refresh freezes the
	///         avatar's face. The slot's skill list likewise opens with the archetype ability (archetype times 100), derived
	///         from the class like the class-progression entry and never stored.
	///     </para>
	/// </remarks>
	public static class PlayerSpawnScaffoldRows
	{
		// The pre-IIR frame's grammar lives in SpawnPreIir / SpawnPreIirCodec: it is the client's
		// SimpleCharFullUpdateIIR scaffold rather than a blob with islands, and the character's unlocked feat list is
		// the nested count-framed list inside its sublist (see docs/subsystems/feats.md and
		// tools/capture/decode_unlocked_feats.py). Nothing here addresses the frame by offset.

		private static readonly Dictionary<ConanClass, uint[]> FreshSkillIdsByClass = new Dictionary<ConanClass, uint[]>
		{
			[ConanClass.Barbarian] = [1800, 6000, 6100, 6200, 6300, 6600, 6800, 6900, 7100, 8100, 8305, 8400, 13600, 14600, 124400, 318400, 318800, 328700, 328900, 331300],
			[ConanClass.Conqueror] = [2200, 6000, 6100, 6200, 6300, 6700, 6800, 6900, 7100, 8100, 8305, 8400, 13600, 14600, 54900, 318400, 318800, 328700, 328900, 331300],
			[ConanClass.Guardian] = [2000, 6000, 6200, 6500, 6700, 6800, 6900, 7100, 7500, 8100, 8305, 8400, 13600, 14600, 24700, 328700, 328900, 331300],
			[ConanClass.DarkTemplar] = [3100, 6000, 6200, 6700, 6800, 6900, 7100, 7500, 7800, 8100, 8305, 8400, 13600, 14600, 74600, 328700, 328900, 331300],
			[ConanClass.BearShaman] = [2900, 6300, 6600, 6700, 6800, 6900, 7100, 8100, 8305, 8400, 13600, 14600, 244300, 328700, 328900, 331300],
			[ConanClass.PriestOfMitra] = [2400, 6000, 6200, 6400, 6700, 6800, 6900, 7100, 7500, 7800, 8100, 8305, 8400, 8900, 13600, 14600, 198000, 328900, 331300],
			[ConanClass.TempestOfSet] = [2800, 6000, 6200, 6400, 6500, 6600, 6700, 6800, 6900, 7100, 7500, 7800, 8100, 8305, 8400, 8900, 13600, 14600, 234600, 328900, 331300],
			[ConanClass.Assassin] = [3400, 6400, 6700, 6900, 8100, 8305, 8400, 13600, 14600, 160000, 318000, 328700, 328900, 331300],
			[ConanClass.Ranger] = [3900, 6000, 6200, 6400, 6600, 6700, 6900, 7100, 7500, 8100, 8305, 8400, 13600, 14600, 175000, 318000, 328700, 328900, 331300],
			[ConanClass.Necromancer] = [4100, 6400, 6700, 6800, 6900, 7800, 8100, 8305, 8400, 8900, 13600, 14600, 85200, 328900, 331300],
			[ConanClass.Demonologist] = [4400, 6400, 6700, 6800, 6900, 7800, 8100, 8305, 8400, 8900, 13600, 14600, 104500, 328900, 331300],
			[ConanClass.HeraldOfXotli] = [4300, 6100, 6400, 6700, 6800, 6900, 7800, 8100, 8305, 8400, 13600, 14600, 114800, 328700, 328900, 331300]
		};

		/// <summary>
		///     The class-progression track: the rank-0 wire feat id of the 80-long run whose entries are the class's levels.
		///     FeatIdMaps holds exactly twelve runs with MaxRank at least 79, one per class, and each run's rank-0 id is the
		///     anchor listed in <see cref="FreshSkillIdsByClass" />, so this table is that query written down. Stormcaller is
		///     the RDB's name for the Tempest of Set.
		/// </summary>
		/// <remarks>
		///     A character carries exactly one entry from its own run, and it is <c>base + (level - 1)</c>. Measured rather
		///     than assumed: all four captured characters agree, at four different levels - a level-80 Necromancer at
		///     85279 = 85200 + 79, a level-80 Demonologist at 104579 = 104500 + 79, a level-24 Herald at
		///     114823 = 114800 + 23 and a level-23 Assassin at 160022 = 160000 + 22.
		///     <para>
		///         The entry resolves through FeatIdMaps to that level's "Class Feat NNN" template, the class and level
		///         attribute base, which is where the client gets the five attributes and the MaxHealth it draws. So it is the
		///         character's level restated on the wire, and shipping somebody else's ships their attributes: a level-2
		///         Necromancer holding 85279 renders as a level-80 one.
		///     </para>
		///     <para>
		///         These are wire ids only. The RDB template ids are not contiguous and <c>template = base + (level - 1)</c>
		///         is wrong for 5 of the 12 classes; the arithmetic holds on this side of FeatIdMaps.
		///     </para>
		/// </remarks>
		private static readonly Dictionary<ConanClass, uint> ClassProgressionBaseByClass = new Dictionary<ConanClass, uint>
		{
			[ConanClass.Guardian] = 24700,
			[ConanClass.Conqueror] = 54900,
			[ConanClass.DarkTemplar] = 74600,
			[ConanClass.Necromancer] = 85200,
			[ConanClass.Demonologist] = 104500,
			[ConanClass.HeraldOfXotli] = 114800,
			[ConanClass.Barbarian] = 124400,
			[ConanClass.Assassin] = 160000,
			[ConanClass.Ranger] = 175000,
			[ConanClass.PriestOfMitra] = 198000,
			[ConanClass.TempestOfSet] = 234600,
			[ConanClass.BearShaman] = 244300
		};

		/// <summary>
		///     How long each of those runs is - one entry per level, and the reason a level is clamped into it rather than
		///     walking off the end of the class's band into the next one's.
		/// </summary>
		private const uint ClassProgressionLevels = 80;

		/// <summary>
		///     The full ability and skill scaffold a high-level character of the class carries, harvested from the captured
		///     retail characters (a level-80 Necromancer and Demonologist, a level-23 Assassin and a level-24 Herald). Ids
		///     are ascending, which the wire and the codec require.
		/// </summary>
		/// <remarks>
		///     A spell's in-client usability is gated on the character carrying the matching ability or skill scaffold entry,
		///     and that spell-to-ability mapping is server-side, so a working character's whole scaffold is replicated, which
		///     makes every class spell the character has learned castable. This is the ability and skill list, not the feat
		///     tree: feats ride a separate record (FeatIIR, its own id space). It has no per-level breakdown of its own: the
		///     level-up grant cuts the schedule's later feats out with <see cref="ScheduledAbove" />. It covers only the
		///     classes with a high-level capture.
		///     <para>
		///         Two bands a capture does carry are deliberately absent, because they are facts about the character that was
		///         captured rather than content of its class: the class-progression entry, which is that character's level and
		///         is derived per character in <see cref="TryApplyFrom" />; and the tradeskill profession rungs, which are
		///         what that player had trained. A profession is bought by training it, so a level-2 character has none, and
		///         granting a captured player's makes every character that dings a grandmaster smith on its next relog.
		///         The same holds for what the player bought or unlocked: the alternate-advancement perks (14xxxxx), the
		///         Destiny Quest entries, Basic Riding and Mammoth Abilities are not on the class's auto-train schedule and
		///         are absent too, so every id left is a schedule feat the level-up grant can cut to the level reached.
		///     </para>
		///     <para>
		///         A captured character legitimately keeps both in its own extracted rows (<see cref="ExtractTo" />), which is
		///         where TradeskillService reads the imported characters' professions from. What is wrong is replaying them as
		///         the class's.
		///     </para>
		/// </remarks>
		private static readonly Dictionary<ConanClass, uint[]> FullSkillIdsByClass = new Dictionary<ConanClass, uint[]>
		{
			[ConanClass.Necromancer] =
			[
				4100, 7002, 8909, 13603, 18502, 86200, 86507, 301403, 302303, 302603, 303103, 304503, 304803, 304903, 305102, 305403, 305702, 306902, 307802, 308102, 308402, 313104,
				328908, 329400, 330400, 331300, 1445000
			],
			[ConanClass.Demonologist] =
			[
				4400, 7002, 8909, 13603, 18502, 104600, 301403, 302303, 302603, 303103, 304503, 304803, 304903, 305102, 305403, 305702, 306902, 307802, 308102, 308402, 313704,
				328908, 329400, 330400, 331300, 1445000
			],
			[ConanClass.Assassin] =
			[
				3400, 13603, 14101, 14801, 15000, 16707, 160300, 165600, 301200, 302100, 302900, 304600, 305101, 305200, 305500, 307600, 307900, 308200, 309100, 318100, 328703,
				328902, 329302, 330400, 331300
			],
			[ConanClass.HeraldOfXotli] =
			[
				4300, 7700, 13603, 14101, 18502, 114900, 117801, 119000, 300300, 301200, 302100, 302400, 302900, 304300, 304600, 305101, 305200, 305500, 307600, 307900, 308200, 328703,
				328902, 330400, 331300
			]
		};

		/// <summary>
		///     The base feats common to every captured fresh list, used for a class with no captured fresh list of its own.
		/// </summary>
		/// <remarks>
		///     A fresh feat and ability id list is all rank 0, and its first id is the profession feat, which equals the
		///     class enum times 100 (1800 Barbarian, 2000 Guardian, 2900 Bear Shaman, 3400 Assassin, 4100 Necromancer, 2200
		///     Conqueror, 4300 Herald of Xotli, 4400 Demonologist and so on), matching the retail self-spawns, always first
		///     and ascending. The four archetypes captured at level 1 use their exact retail fresh list; the rest fall back
		///     to the profession feat prepended to these.
		///     <para>
		///         The in-world displayed class is not derived from this feat tree - it reads player stat 0x43 - so a spawn
		///         carrying a class's profession feat still shows whatever that stat says. The list matters for the feat and
		///         alternate-advancement content, not for the class label.
		///     </para>
		/// </remarks>
		private static readonly uint[] CommonFreshSkillIds = [6900, 8100, 8305, 8400, 13600, 14600, 328900, 331300];

		/// <summary>
		///     Builds the weighted (1.0) appearance entries from the character's chosen editor resources, resolved against
		///     the imported client registry, where MorphTarget.Id is the wire tag. The wire order is the editor's send order.
		/// </summary>
		/// <remarks>
		///     A character wears the resources it chose or the build fails: there is no substitute face, and falling back to
		///     a captured character's entries presents somebody else's hair and face markings as the player's own choices -
		///     a wrong appearance that renders as if it worked. The two failure cases are different problems and both are
		///     loud: a missing registry is seed corruption, MorphTargets being static seed content every spawn resolves
		///     through, and a ref the registry does not know is content the importer never took in.
		/// </remarks>
		public static List<AppearanceEntry> BuildWeightedEntries(IEnumerable<CharacterBodyResource>? resources, IReadOnlyDictionary<string, MorphTarget> registry)
		{
			ArgumentNullException.ThrowIfNull(registry);

			var entries = new List<AppearanceEntry>();
			if (resources == null)
				return entries;

			var ordered = resources.OrderBy(r => r.Sequence).ToList();

			var unresolved = ordered.Where(r => !registry.ContainsKey(r.Ref)).Select(r => r.Ref).ToArray();
			if (unresolved.Length > 0)
			{
				throw new InvalidOperationException(
					$"Character {ordered[0].CharacterId:X8} chose appearance resource(s) {string.Join(", ", unresolved)}, which are not in MorphTargets - its own looks cannot be built. Import them (Faolan.Importer --only rdb-morph-targets).");
			}

			// Category 2, the always-sent face-paint texscript, is the first element of every captured created
			// character and goes first regardless of the editor's send position - the editor sends it mid-stream while
			// the spawn opens with it. Retail's Word2 slots corroborate: slot 1 is the face-paint slot, and a character
			// who removed his runs slots 2..15 with slot 1 vacated and opens with his beard instead. The sort is
			// stable, so everything else keeps its send order.
			foreach (var resource in ordered.OrderBy(r => registry[r.Ref].Category == 2 ? 0 : 1))
			{
				var target = registry[resource.Ref];
				entries.Add(new AppearanceEntry
				{
					MorphId = (uint)target.Id,
					Value = target.Weight
				});
			}

			return entries;
		}

		/// <summary>
		///     The scaffold's appearance table, built whole from the character's appearance model - the one generator, used
		///     by every spawn. In wire order: the weighted appearance entries (<see cref="BuildWeightedEntries" />, empty
		///     when the character chose none and never somebody else's face), then the character's own editor morphs
		///     (<see cref="CharacterMorphs" />, absent sliders yielding no entry, which is the captured shape of an
		///     unmorphed character). Word2 slot ordinals run 1..n in that order.
		/// </summary>
		/// <remarks>
		///     Retail's captured ordinals are not always 1..n: they are per-character slot ids that survive appearance
		///     edits, so a re-barbered character carries gaps and appends its new hair or beard after its morphs. Nothing
		///     derives them, and nothing needs to - every character created here spawns with 1..n and renders correctly.
		/// </remarks>
		public static List<AppearanceEntry> BuildAppearanceEntries(Character character, IReadOnlyList<AppearanceEntry> weightedAppearance)
		{
			ArgumentNullException.ThrowIfNull(weightedAppearance);

			var entries = new List<AppearanceEntry>(weightedAppearance);
			entries.AddRange(CharacterMorphs.BuildEntries(character.Body));
			for (var i = 0; i < entries.Count; i++)
				entries[i].Word2 = (uint)i + 1;

			return entries;
		}

		/// <summary>
		///     Seeds the fresh-character scaffold defaults onto a character that has none, in place, and says whether it did:
		///     false means it already had rows and nothing was touched, so the caller can skip the save. It is Try-named
		///     because that "no" is an ordinary outcome - every login after the first - rather than a failure.
		/// </summary>
		/// <remarks>
		///     The appearance is not seeded: it is derived from CharacterBody and CharacterBodyResources at spawn time by
		///     <see cref="BuildAppearanceEntries" />. What is left is the progression the character starts with, so the
		///     already-seeded marker is the skill rows, seeded here and nowhere else.
		/// </remarks>
		public static bool TrySeedFreshRows(Character character)
		{
			if (character.Skills is { Count: > 0 })
				return false;

			character.Skills = FreshSkillIdsFor(character.Class)
				.Select(id => new CharacterSkill
				{
					CharacterId = character.Id,
					SkillId = id
				})
				.ToList();
			character.ScaffoldPairs = [];

			// A fresh character has trained no feats, but it does have the one unnamed spec every character carries,
			// which is what the frame's sublist entry is. Seeding it is required rather than cosmetic: SpecsOf throws
			// on a character with no spec rows, since it cannot tell "never trained" from "loaded without
			// Include(FeatSpecs)", so a character that reaches a spawn without one cannot be built at all. It must
			// also be persisted - see the ensure-specs block in DatabaseRepository.SaveCharacterScaffold.
			character.Feats = [];
			character.FeatSpecs =
			[
				new CharacterFeatSpec
				{
					CharacterId = character.Id,
					Index = 0,
					Name = ""
				}
			];
			return true;
		}

		/// <summary>
		///     The unlocked-feat id list the frame carries, flattened across its specs - the inverse of FreshPreFrame's feat
		///     splice. Empty when the frame has no sublist, which is the create-editor variant. Order is preserved: the wire
		///     order is train order, not sorted.
		/// </summary>
		public static List<uint> ExtractPreFrameFeats(SpawnPreIir frame)
		{
			return frame.Sublist.SelectMany(spec => spec.FeatIds).ToList();
		}

		/// <summary>
		///     Replaces the character's scaffold rows with the scaffold's content - extraction, from a captured spawn to rows
		///     - and says how much of the entry table landed in the appearance model.
		/// </summary>
		/// <remarks>
		///     <paramref name="refsByTag" /> is the MorphTarget registry keyed by wire tag (MorphTarget.Id), the inverse of
		///     the map <see cref="BuildWeightedEntries" /> generates through: tag 133 comes back as "*beardmesh_210844", 226
		///     as "*texscript_202392". It is required rather than optional because the entry table is the only place a
		///     captured character's looks exist, so extracting without it silently imports a faceless character.
		/// </remarks>
		public static (int Morphs, int Resources) ExtractTo(Character character, SimpleCharFullUpdateIIR scaffold, IReadOnlyDictionary<ushort, string> refsByTag)
		{
			ArgumentNullException.ThrowIfNull(refsByTag);

			character.Skills = scaffold
				.Post.Slot.Skills.Select(s => new CharacterSkill
				{
					CharacterId = character.Id,
					SkillId = s.Id,
					Rank = s.Rank
				})
				.ToList();

			character.ScaffoldPairs = scaffold.Post.EndPairs.Select(p => Pair(character.Id, 0, p)).Concat(scaffold.Post.EndPairs2.Select(p => Pair(character.Id, 1, p))).ToList();

			// The unlocked feat list lives in the pre-IIR frame rather than the post-IIR skill list. It is character
			// data, so it is extracted to CharacterFeat rows in wire (train) order; the rest of the frame is constants
			// reconstructed from the character's class by TryApplyFrom. Specs are preserved rather than flattened: a
			// character with four saved specs round-trips as four CharacterFeatSpec rows, and the same feat id may
			// legitimately appear in several of them.
			character.FeatSpecs = scaffold.PreIir.Sublist
				.Select((spec, index) => new CharacterFeatSpec
				{
					CharacterId = character.Id,
					Index = index,
					Name = spec.Name
				})
				.ToList();
			character.Feats = scaffold.PreIir.Sublist
				.SelectMany((spec, index) => spec.FeatIds.Select((id, sequence) => new CharacterFeat
				{
					CharacterId = character.Id,
					SpecIndex = index,
					FeatId = id,
					Sequence = sequence
				}))
				.ToList();

			return ExtractAppearance(character, scaffold, refsByTag);
		}

		/// <summary>
		///     The appearance table read back into the appearance model - the inverse of
		///     <see cref="BuildAppearanceEntries" />, and the reason a captured character's looks survive without a stored
		///     copy of the table. Morph elements become CharacterBody columns (CharacterMorphs.ApplyEntries, pure
		///     arithmetic); weighted elements become CharacterBodyResources, by looking the wire key back up as a resource
		///     ref.
		/// </summary>
		/// <remarks>
		///     A morph slider must never be mistaken for a resource: the two share a key space - the registry carries entries
		///     literally named "arm", "chest" and "bosom" at ids 256 to 258, which are also the type-1 slider keys - so the
		///     discriminator is CharacterMorphs.IsMorphKey, the whole (type, id) pair, and it is checked first.
		/// </remarks>
		private static (int Morphs, int Resources) ExtractAppearance(Character character, SimpleCharFullUpdateIIR scaffold, IReadOnlyDictionary<ushort, string> refsByTag)
		{
			character.Body ??= new CharacterBody
			{
				CharacterId = character.Id
			};

			var entries = scaffold.Post.Slot.Appearance;
			var morphs = CharacterMorphs.ApplyEntries(character.Body, entries);

			character.BodyResources.Clear();
			foreach (var entry in entries)
			{
				if (CharacterMorphs.IsMorphKey(entry.MorphId) || entry.MorphId > ushort.MaxValue || !refsByTag.TryGetValue((ushort)entry.MorphId, out var resourceRef))
					continue;

				character.BodyResources.Add(new CharacterBodyResource
				{
					CharacterId = character.Id,
					Sequence = character.BodyResources.Count,
					Ref = resourceRef
				});
			}

			return (morphs, character.BodyResources.Count);
		}

		/// <summary>
		///     The character's specs as the wire wants them: each spec's feats in Sequence order, the specs in Index order.
		/// </summary>
		/// <remarks>
		///     Throws when the character has none. Every character has at least the one unnamed spec - the wire's sublist
		///     always carries it and <see cref="TrySeedFreshRows" /> writes it - so an empty set is a broken character rather
		///     than a shape to paper over. Synthesizing one here would let a character whose spec rows failed to load spawn
		///     with an empty feat list, which renders as "you have trained nothing" and is indistinguishable from the real
		///     thing.
		/// </remarks>
		/// <param name="treeFeats">
		///     The talent-tree feats; when given, only these go in the list. Retail's list carries nothing else, and the
		///     client checks the whole list's prerequisites on every feat save, so a riding rank in it (whose lower ranks
		///     are not stored) makes every save fail.
		/// </param>
		public static IReadOnlyList<SpawnPreFrameSublistEntry> SpecsOf(Character character, IReadOnlySet<uint>? treeFeats = null)
		{
			if (character?.FeatSpecs is not { Count: > 0 })
				throw new InvalidOperationException($"character {character?.Id} has no CharacterFeatSpec rows - every character carries at least the one unnamed spec, so this row set is incomplete (was it loaded without Include(c => c.FeatSpecs)?).");

			// The Feats collection is initialised on the entity, so a null one means the graph is broken; coalescing it
			// away would spawn the character carrying no feats at all.
			var specs = character.FeatSpecs.OrderBy(s => s.Index).Select(s => (s.Index, s.Name)).ToList();

			return specs
				.Select(spec =>
				{
					var entry = new SpawnPreFrameSublistEntry
					{
						Key = (uint)spec.Index,
						Flag = (byte)spec.Index,
						Name = spec.Name
					};
					entry.FeatIds.AddRange(character.Feats.Where(f => f.SpecIndex == spec.Index && (treeFeats == null || treeFeats.Contains(f.FeatId)))
						.OrderBy(f => f.Sequence).Select(f => f.FeatId));
					return entry;
				})
				.ToList();
		}

		/// <summary>The single-spec overload: the shape every fresh and every shipped character has.</summary>
		public static SpawnPreIir FreshPreFrame(ConanClass @class, uint vanityShownMask = 0, IReadOnlyList<uint>? feats = null)
		{
			var entry = new SpawnPreFrameSublistEntry();
			if (feats != null)
				entry.FeatIds.AddRange(feats);

			return FreshPreFrame(@class, vanityShownMask, [entry]);
		}

		public static SpawnPreIir FreshPreFrame(ConanClass @class, uint vanityShownMask, IReadOnlyList<SpawnPreFrameSublistEntry> specs)
		{
			var frame = new SpawnPreIir();
			frame.Flags[SpawnPreIir.ArchetypeFlagIndex] = FrameArchetype(@class);
			frame.Flags[SpawnPreIir.ClassFlagIndex] = (byte)@class;
			frame.Words[SpawnPreIir.VanityShownMaskWordIndex] = vanityShownMask;
			frame.Words[SpawnPreIir.CategoryWordIndex] = SpawnPreIir.DefaultCategory;
			frame.Words[SpawnPreIir.ConstantWordIndex] = SpawnPreIir.ConstantWordValue;
			frame.Words[SpawnPreIir.SessionWordIndex] = SpawnPreIir.FreshSessionWordValue;

			// One sublist entry per saved feat spec, each carrying its name and its own trained-feat list in train
			// order. A fresh character has one unnamed spec with no feats, which frames as the bare empty-list word.
			frame.Sublist.AddRange(specs);
			return frame;
		}

		/// <summary>
		///     The fresh feat list for a class: the captured retail list where there is one, otherwise the profession feat
		///     (the class enum times 100) prepended to the common base feats. Always ascending, which the wire and the codec
		///     require.
		/// </summary>
		public static uint[] FreshSkillIdsFor(ConanClass @class)
		{
			if (FreshSkillIdsByClass.TryGetValue(@class, out var ids))
				return ids;

			return new[] { (uint)@class * 100 }.Concat(CommonFreshSkillIds).OrderBy(id => id).ToArray();
		}

		/// <summary>
		///     The full high-level feat scaffold for a class, harvested from a captured retail character, or null when there
		///     is no high-level capture for that class. Used on level-up to make the class's learned spells castable through
		///     the feat-presence gate; see <see cref="FullSkillIdsByClass" />. Ids are ascending.
		/// </summary>
		public static uint[]? FullSkillIdsFor(ConanClass @class)
		{
			return FullSkillIdsByClass.TryGetValue(@class, out var ids)
				? ids
				: null;
		}

		/// <summary>
		///     The class-progression scaffold entry for a character at <paramref name="level" />: the wire feat that is its
		///     level, and through FeatIdMaps its class and level attribute base. Null for a class with no run in the table,
		///     which is no class today; it stays nullable so an unknown ConanClass drops the entry rather than fabricating an
		///     id in some other class's band.
		/// </summary>
		/// <remarks>
		///     The level is 1-based and clamped into the run: level 0, an unset row, reads as level 1 rather than as the
		///     previous class's last level, and anything past 80 stops at 80 instead of walking into the next band.
		/// </remarks>
		public static uint? ClassProgressionIdFor(ConanClass @class, ushort level)
		{
			if (!ClassProgressionBaseByClass.TryGetValue(@class, out var progressionBase))
				return null;

			var rank = (uint)Math.Clamp(level, 1, ClassProgressionLevels) - 1;
			return progressionBase + rank;
		}

		/// <summary>
		///     Whether the id is any class's progression entry, at any level. Used to drop a stored or captured one before
		///     the derived entry goes back in: the character's own class's run is not enough, because a character can be
		///     carrying another class's from a captured scaffold it was extracted from.
		/// </summary>
		public static bool IsClassProgressionId(uint id)
		{
			foreach (var progressionBase in ClassProgressionBaseByClass.Values)
			{
				if (id >= progressionBase && id < progressionBase + ClassProgressionLevels)
					return true;
			}

			return false;
		}

		/// <summary>
		///     The level a scaffold's id list states, read off its class-progression entry: the exact inverse of
		///     <see cref="ClassProgressionIdFor" />, and what lets that derivation be checked. Null when the list carries no
		///     progression entry at all, which no captured player spawn does.
		/// </summary>
		/// <remarks>
		///     The runs do not overlap, so the class is not needed to read one: an id identifies both which class's run it is
		///     in and how far along. Ranks are 0-based and levels 1-based, hence the +1.
		/// </remarks>
		public static ushort? ClassProgressionLevelOf(IEnumerable<uint> scaffoldIds)
		{
			ArgumentNullException.ThrowIfNull(scaffoldIds);

			foreach (var id in scaffoldIds)
			{
				foreach (var progressionBase in ClassProgressionBaseByClass.Values)
				{
					if (id >= progressionBase && id < progressionBase + ClassProgressionLevels)
						return (ushort)(id - progressionBase + 1);
				}
			}

			return null;
		}

		/// <summary>
		///     The vanity shown-mask carried by a captured spawn's frame. The write side is <see cref="FreshPreFrame" />;
		///     this is the read side, so the importer recovers a captured character's setting instead of defaulting it to 0.
		/// </summary>
		public static uint ReadVanityShownMask(SimpleCharFullUpdateIIR scaffold)
		{
			return scaffold.PreIir.Words[SpawnPreIir.VanityShownMaskWordIndex];
		}

		/// <summary>
		///     Fills the scaffold's per-character parts from the character - generation, model to wire. Returns false when
		///     the character was never seeded, i.e. has no scaffold rows to describe it with.
		/// </summary>
		/// <remarks>
		///     The never-seeded test is the skill rows, because <see cref="TrySeedFreshRows" /> writes them and nothing else
		///     does, and every captured character extracts a full id list. The appearance deliberately gates nothing: a
		///     character with no editor choices legitimately wears the default face.
		///     <para>
		///         <paramref name="registry" /> is the MorphTarget catalog by ref name, which resolves the character's editor
		///         choices into the weighted entries. A ref it does not know throws rather than being dropped or swapped for a
		///         default face (<see cref="BuildWeightedEntries" />); the create flow reports the same thing once, at
		///         creation, where it is still actionable.
		///     </para>
		/// </remarks>
		public static bool TryApplyFrom(Character character, SimpleCharFullUpdateIIR scaffold, IReadOnlyDictionary<string, MorphTarget> registry,
			IReadOnlyList<ClassAutotrainFeat>? autotrain = null, IReadOnlySet<uint>? treeFeats = null)
		{
			if (character?.Skills is not { Count: > 0 })
				return false;

			// The frame is constructed rather than stored: FreshPreFrame is the constant skeleton with the archetype
			// and class island written from the character's class, the vanity hidden-slots mask from the character's
			// equipment - the self-spawn carries it so a hidden piece survives relog - and the unlocked feat list
			// spliced in from CharacterFeat rows in train order. Transient session islands are correctly absent.
			scaffold.PreIir = FreshPreFrame(character.Class, character.VanityShownMask, SpecsOf(character, treeFeats));
			var slot = scaffold.Post.Slot;
			scaffold.Post.BuffRecords.Clear();

			slot.Appearance.Clear();
			slot.Appearance.AddRange(BuildAppearanceEntries(character, BuildWeightedEntries(character.BodyResources, registry)));

			// The skill list is the character's stored rows with three substitutions, all derived here rather than read
			// back, the rule the appearance table also follows:
			//
			//   - the archetype ability that opens every captured player's list (100/200/300/400, the archetype times
			//     100, rank 0 on all 296 captured spawns) - a restatement of the class, so deriving cannot drift;
			//   - the class-progression entry - a restatement of the character's level. Stale is not cosmetic here:
			//     the client reads that entry's "Class Feat NNN" template for the five attributes and the MaxHealth it
			//     draws, so an entry left at the level the row was written renders those at that level for ever.
			//   - the class's auto-trained feats up to the character's level (WithClassAutotrain) - also a restatement of
			//     class and level. They carry the skill caps the client's skill page lists a skill by, so a character
			//     whose level was reached without dinging on this server would otherwise lose Hide in Shadows and the
			//     rest.
			//
			// Every other row is passed through untouched, ranks included: a captured character's professions and
			// abilities are its own. The skill count feeds the list's ListFrame word, which is a u32 - truncating it
			// to a u16 crashes the client on the first generated character with more than 65 skills.
			slot.Skills.Clear();
			slot.Skills.Add(new ScaffoldSkill(ArchetypeSkillId(character.Class), 0));
			var storedSkills = character.Skills?.Where(s => !IsClassProgressionId(s.SkillId) && !IsArchetypeSkillId(s.SkillId)).Select(s => new ScaffoldSkill(s.SkillId, s.Rank)) ?? [];
			if (autotrain != null)
				storedSkills = WithClassAutotrain(storedSkills, autotrain, character.Level);
			if (ClassProgressionIdFor(character.Class, character.Level) is { } progressionId)
				storedSkills = storedSkills.Append(new ScaffoldSkill(progressionId, 0));

			slot.Skills.AddRange(storedSkills.OrderBy(s => s.Id));

			scaffold.Post.EndPairs.Clear();
			scaffold.Post.EndPairs2.Clear();
			if (character.ScaffoldPairs != null)
			{
				scaffold.Post.EndPairs.AddRange(character.ScaffoldPairs.Where(p => p.ListIndex == 0).OrderBy(p => p.PairId).Select(p => new ScaffoldPair(p.PairId, p.Value)));
				scaffold.Post.EndPairs2.AddRange(character.ScaffoldPairs.Where(p => p.ListIndex == 1).OrderBy(p => p.PairId).Select(p => new ScaffoldPair(p.PairId, p.Value)));
			}

			return true;
		}

		/// <summary>
		///     A skill list with the class's auto-trained feats up to <paramref name="level" /> added, and each feat line
		///     cut to its highest rank: of the ids sharing a <see cref="ClassAutotrainFeat.BaseIndex" />, the highest wire
		///     id stays. Ids outside the schedule (professions, bought skills) pass through untouched, and so does a
		///     stored rank.
		/// </summary>
		/// <remarks>
		///     This is what retail's own spawn carries: on 1017 of the 1024 distinct player skill-list states in the
		///     captures (741 characters, every class, levels 1 to 80; all 88 of the capturing characters' own) the class's
		///     auto-train ids are exactly this set, at rank 0. The other seven are bystanders one rank ahead on Hide in
		///     Shadows, which is why a stored rank above the schedule's is kept rather than cut back
		///     (<c>--report autotrain-skill-check</c>, docs/protocol/gaps.md). The line is the base index, not the id's hundreds:
		///     Casting Concentration (83xx) and the 3050xx and 3051xx feats share base index 83, which is why a
		///     barbarian's 8305 gives way to 305101 at level 5. The class-progression entry and the archetype ability
		///     ride the schedule too and are left out here, because <see cref="TryApplyFrom" /> derives both on its own.
		///     <para>
		///         A stored schedule feat the class only reaches above <paramref name="level" /> is dropped. The client acts
		///         on a feat in this list whatever the character's level (it fills the combo book from it), so a stored
		///         level-20 feat on a level-5 character hands it level-20 combos.
		///     </para>
		/// </remarks>
		public static IEnumerable<ScaffoldSkill> WithClassAutotrain(IEnumerable<ScaffoldSkill> stored, IEnumerable<ClassAutotrainFeat> autotrain, ushort level)
		{
			var schedule = autotrain.Where(f => !IsClassProgressionId(f.FeatId) && !IsArchetypeSkillId(f.FeatId)).ToList();
			var lineOf = schedule.Where(f => f.BaseIndex != null).GroupBy(f => f.FeatId).ToDictionary(g => g.Key, g => g.First().BaseIndex!.Value);

			var notYet = ScheduledAbove(schedule, level);
			var skills = stored.Where(s => !notYet.Contains(s.Id)).ToList();
			foreach (var feat in schedule.Where(f => f.Level <= level))
			{
				if (skills.All(s => s.Id != feat.FeatId))
					skills.Add(new ScaffoldSkill(feat.FeatId, 0));
			}

			var highestOnLine = skills.Where(s => lineOf.ContainsKey(s.Id)).GroupBy(s => lineOf[s.Id]).ToDictionary(g => g.Key, g => g.Max(s => s.Id));
			return skills.Where(s => !lineOf.TryGetValue(s.Id, out var line) || highestOnLine[line] == s.Id);
		}

		/// <summary>
		///     The feat ids the class's auto-train schedule first grants above <paramref name="level" />: the ones a
		///     character at that level must not carry yet. An id the schedule does not list is never in the set.
		/// </summary>
		public static HashSet<uint> ScheduledAbove(IEnumerable<ClassAutotrainFeat> autotrain, ushort level)
		{
			return autotrain.GroupBy(f => f.FeatId).Where(g => g.Min(f => f.Level) > level).Select(g => g.Key).ToHashSet();
		}

		/// <summary>
		///     The frame's archetype code, scaffold flag 1: Soldier 1, Priest 2, Rogue 3, Mage 4. This is a different
		///     numbering from the ArchType enum, recovered from the captured player spawns, where each class maps to exactly
		///     one value across all its sessions. It is the only genuine per-character field in the whole pre-IIR frame;
		///     everything else that varies is the RDB script-engine character buffer, transient and zero for a player. See
		///     docs/re/fa015807-spawn-reader.md (FUN_01121c00) and docs/re/player-spawn-generation.md.
		/// </summary>
		private static byte FrameArchetype(ConanClass @class)
		{
			return @class switch
			{
				ConanClass.Conqueror or ConanClass.DarkTemplar or ConanClass.Guardian => 1, // Soldier
				ConanClass.PriestOfMitra or ConanClass.TempestOfSet or ConanClass.BearShaman => 2, // Priest
				ConanClass.Barbarian or ConanClass.Ranger or ConanClass.Assassin => 3, // Rogue
				ConanClass.HeraldOfXotli or ConanClass.Demonologist or ConanClass.Necromancer => 4, // Mage
				_ => 3
			};
		}

		/// <summary>
		///     The archetype ability that opens every captured player's skill list: <see cref="FrameArchetype" /> times 100
		///     - Soldier 100, Priest 200, Rogue 300, Mage 400 - at rank 0 on all 296 captured spawns.
		/// </summary>
		public static uint ArchetypeSkillId(ConanClass @class)
		{
			return FrameArchetype(@class) * 100u;
		}

		/// <summary>
		///     Whether the id is any archetype's ability - the same drop-before-derive rule
		///     <see cref="IsClassProgressionId" /> serves: a stored or captured copy is dropped and the entry re-derived from
		///     the character's own class.
		/// </summary>
		public static bool IsArchetypeSkillId(uint id)
		{
			return id is 100 or 200 or 300 or 400;
		}

		private static CharacterScaffoldPair Pair(uint characterId, byte listIndex, ScaffoldPair p)
		{
			return new CharacterScaffoldPair
			{
				CharacterId = characterId,
				ListIndex = listIndex,
				PairId = p.Id,
				Value = p.Value
			};
		}
	}
}
