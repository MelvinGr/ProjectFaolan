using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Constants;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Constants;
using Faolan.Core.Network.Protocol;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Faolan.Importer.Captures
{
	/// <summary>
	///     Harvests spell ids the character actually cast, from ApplySpell packets (0x2000 / 0x6B87E316; spell id at
	///     inner[12..16]) and catalogs any not already in the Spell table (id-only; names/params are client-side / from
	///     the archive <c>spelldata</c>). This is the thin capture-side spell signal - the full spellbook is
	///     class/level derived and not in the pcaps (see docs/tooling/importer.md). Takes raw on-wire packet bytes.
	/// </summary>
	public static class CaptureSpellImporter
	{
		// How many packets after its ding a grant may still be attributed to that level. Real ones land in the same
		// packet or a few later; the window keeps an unrelated later grant (a quest/claim reward) off the last ding.
		private const int GrantWindow = 40;

		// How many packets after a cast may still carry its effect buff. The answer lands within a handful of packets
		// (Frozen Hatred: cast fr5393 -> ApplySpell fr5400); the window only has to outlast the acks between.
		private const int CastEffectWindow = 40;
		private const uint ApplySpellSubOpcode = MagicBuffCodec.Opcode;
		private const uint BehaviorSubOpcode = BehaviorControlCenterCodec.Opcode;
		private const uint MaxLevel = 80;

		// A `Spells.DurationMs` this low is the RDB record carrying no duration, not a 10 ms buff: property field 8
		// is centiseconds, so the population here is a field-8 of 0 or 1 (see ImportBuffDurationsAsync).
		internal const uint EmptyDurationMs = 10;

		// How many distinct captures must state the same duration before it is taken as a spell's base rather than
		// one restore's remaining time.
		private const int MinCapturesForADuration = 2;

		// MoveItemToBar / AddShortcut. The client's first one ends the create starting-kit phase (its bar drags
		// follow the grants); any DispatchLearnSpell after it is in-session leveling, not a starter.
		private const uint AddShortcut = (uint)GameCharAgentMethods.AddShortcut;

		// The DispatchLearnSpell grant: sender = GameCharAgent, receiver = GameCharInterface (the character),
		// body = [u32 spellId]. A method is a per-interface index, so the class pair is what disambiguates it
		// from the methods that share index 0x0A on other conversations (CharacterSearch etc.); the
		// receiver-instance == character-id is the s2c-direction filter.
		private const uint LearnSpell = (uint)GameCharInterfaceMethods.DispatchLearnSpell;

		public static async Task<(int Seen, int Inserted)> ImportAsync(IDatabaseContext db, IEnumerable<byte[]> rawPackets, ILogger? logger = null)
		{
			var ids = new HashSet<uint>();
			foreach (var packet in rawPackets)
				TryReadSpellId(packet, ids);

			if (ids.Count == 0)
				return (0, 0);

			var idList = ids.ToList();
			var existing = (await db.Spells.Where(s => idList.Contains(s.Id)).Select(s => s.Id).ToListAsync()).ToHashSet();

			var inserted = 0;
			foreach (var id in ids)
			{
				if (existing.Contains(id))
					continue;

				db.Spells.Add(new Spell
				{
					Id = id,
					Name = string.Empty
				});
				inserted++;
			}

			if (inserted > 0)
				await db.SaveChangesAsync();

			logger?.LogInformation("CaptureSpellImporter: {Seen} cast spell ids seen, {Inserted} new cataloged.", ids.Count, inserted);
			return (ids.Count, inserted);
		}

		/// <summary>
		///     Links a cast whose effect lives on a different spell record. Some castables carry nothing themselves
		///     (the necromancer's Frozen Hatred, 4377207, has no duration, damage or stat effects); retail answers the
		///     cast with an ApplySpell for a record of the same name that carries the duration and effect resource
		///     (4377209; xxx_mage-necromancer beach->city, cast fr5393 -> ApplySpell fr5400).
		/// </summary>
		/// <remarks>
		///     The pairing needs both halves of the evidence, because either alone is noise:
		///     <list type="bullet">
		///         <item>
		///             Adjacency - the first self-ApplySpell after the cast, within the same capture. On its own this
		///             pairs a cast with whatever happened next (a fatality, a knockback, a stance change).
		///         </item>
		///         <item>
		///             The applied spell carrying the same name as the cast. On its own this is worse: the RDB groups
		///             spells in coarse buckets (field 0x4F), and one bucket can hold several durationed records with
		///             the exact same name, so a name match inside a bucket picks one at random.
		///         </item>
		///     </list>
		///     Together they are specific: the cast is answered, on the wire, by a buff that names itself the same
		///     spell.
		/// </remarks>
		public static async Task<(int Pairs, int Linked)> ImportCastEffectsAsync(IDatabaseContext db, IEnumerable<IReadOnlyList<byte[]>> captures, ILogger? logger = null)
		{
			var pairs = new Dictionary<uint, uint>();
			foreach (var capture in captures)
			{
				for (var i = 0; i < capture.Count; i++)
				{
					if (!TryReadCastSpellId(capture[i], out var castId))
						continue;

					for (var j = i + 1; j < Math.Min(i + CastEffectWindow, capture.Count); j++)
					{
						if (!TryReadSelfBuffSpellId(capture[j], out var appliedId))
							continue;

						if (appliedId != castId)
							pairs[castId] = appliedId; // first self-buff after the cast; the name check gates it below
						break;
					}
				}
			}

			if (pairs.Count == 0)
				return (0, 0);

			var ids = pairs.Keys.Concat(pairs.Values).Distinct().ToList();
			var rows = (await db.Spells.Where(s => ids.Contains(s.Id)).ToListAsync()).ToDictionary(s => s.Id);

			var linked = 0;
			foreach (var (castId, effectId) in pairs)
			{
				if (!rows.TryGetValue(castId, out var cast) || !rows.TryGetValue(effectId, out var effect))
					continue;

				// Same name, and the cast really has no effect of its own - otherwise this is just the next thing that
				// happened to be applied (a fatality, a knockback, a stance).
				if (string.IsNullOrEmpty(cast.Name) || !string.Equals(cast.Name, effect.Name, StringComparison.Ordinal) || cast.DurationMs != 0 || cast.EffectSpell == effectId)
					continue;

				cast.EffectSpell = effectId;
				linked++;
				logger?.LogInformation("CaptureSpellImporter: cast {Cast} '{Name}' carries no effect; linked to {Effect} (duration {Duration} ms).", cast.Id, cast.Name, effect.Id, effect.DurationMs);
			}

			if (linked > 0)
				await db.SaveChangesAsync();

			return (pairs.Count, linked);
		}

		/// <summary>
		///     Adopts the buff duration retail states on the wire, for the rows whose RDB record does not carry one.
		/// </summary>
		/// <remarks>
		///     <see cref="Rdb.RdbSpellImporter" /> sources <c>Spells.DurationMs</c> from property field 8, and a family
		///     of records leaves that field at 0 or 1 centisecond (the 0x003B3C88..0x003B3CAA crowd-control immunity
		///     family; <c>Stagger Immunity</c>, 0x00485DE6, carries no field 8 at all) while retail's <c>MagicBuffIIR</c>
		///     apply states a real duration for them. A row of 0 or 1 ms is not cosmetic - such a buff expires on the
		///     world tick that applied it.
		///     <para>
		///         The wire value is not unconditionally the base duration: retail re-sends a long buff carrying its
		///         remaining time (<c>Contract of Protection</c>), and a single restore looks exactly like a fresh
		///         apply. Two gates keep those out: the row must be empty (a row the RDB filled always wins, because
		///         the RDB states the base and the wire may state a remainder), and the adopted value must be the most
		///         frequent one and seen in at least <see cref="MinCapturesForADuration" /> distinct captures. A
		///         remainder is a different number every time, so it never repeats across captures; a base duration
		///         always does.
		///     </para>
		///     <para>
		///         <c>--report buff-durations</c> prints the input: every captured apply per spell, with its capture
		///         and offset.
		///     </para>
		/// </remarks>
		public static async Task<(int Seen, int Adopted)> ImportBuffDurationsAsync(IDatabaseContext db, IReadOnlyList<IReadOnlyList<CapturedPacket>> captures, ILogger? logger = null)
		{
			// spell -> duration in centiseconds -> the distinct captures that stated it.
			var stated = new Dictionary<uint, Dictionary<uint, HashSet<int>>>();
			for (var c = 0; c < captures.Count; c++)
			{
				foreach (var p in captures[c])
				{
					if (p is not { IsIirCarrier: true, SubOpcode: ApplySpellSubOpcode })
						continue;

					MagicBuffIIR buff;
					try
					{
						buff = MagicBuffCodec.Parse(p.Record);
					}
					catch (CodecParseException)
					{
						continue;
					}

					if (buff.Form != MagicBuffIds.FormApply || buff.Data.Length != MagicBuffDataCodec.Length)
						continue;

					var duration = MagicBuffDataCodec.Parse(buff.Data).Duration;
					if (duration == 0)
						continue;

					stated.TryAdd(buff.SpellBaseId, []);
					stated[buff.SpellBaseId].TryAdd(duration, []);
					stated[buff.SpellBaseId][duration].Add(c);
				}
			}

			if (stated.Count == 0)
				return (0, 0);

			var ids = stated.Keys.ToList();
			var rows = await db.Spells.Where(s => ids.Contains(s.Id) && s.DurationMs <= EmptyDurationMs).ToListAsync();

			var adopted = 0;
			foreach (var row in rows)
			{
				// Most frequent first (by how many captures stated it), longest as the tie-break so a truncated
				// re-send never wins a tie against the base it is a remainder of.
				var best = stated[row.Id].OrderByDescending(kv => kv.Value.Count).ThenByDescending(kv => kv.Key).First();
				if (best.Value.Count < MinCapturesForADuration || best.Key * 10 <= row.DurationMs)
					continue;

				logger?.LogInformation("CaptureSpellImporter: spell {Spell} '{Name}' has no RDB duration ({Row} ms); retail states {Wire} cs in {Captures} captures - adopted.",
					row.Id, row.Name, row.DurationMs, best.Key, best.Value.Count);
				row.DurationMs = best.Key * 10;
				adopted++;
			}

			if (adopted > 0)
				await db.SaveChangesAsync();

			return (rows.Count, adopted);
		}

		/// <summary>
		///     Harvests each class's spell access from the create-flow captures into <see cref="ClassSpell" /> - the
		///     spell analogue of <see cref="CaptureAbilityImporter" />'s class-aware ability extraction. A
		///     freshly-created caster receives its level-1 spells via DispatchLearnSpell (0x200A) on the beach
		///     (Necromancer 0x125D9B/0x42CA77, Herald of Xotli 0x3006FF; physical classes get none).
		/// </summary>
		/// <remarks>
		///     Each create capture is attributed to its class via the same ChangeClass editor command
		///     <see cref="CaptureAbilityImporter.DetectClass" /> uses (value/2). Every class a grant was captured under
		///     gets its own row, as <see cref="ClassAbility" /> does: a capture is a statement that a character of that
		///     class was granted the spell, and there is no "every class" row (<c>CK_ClassSpell_Class</c> admits only
		///     the twelve classes). Upserts on (Class, SpellId), so it is safe to re-run. This is pure membership (the
		///     spell's unlock level lives on <c>Spells.Level</c>); coverage is only the classes present in the
		///     captures - the class-encoded GuiStackingLine fills the full per-class membership
		///     (<see cref="Rdb.RdbSpellImporter" />).
		///     <para>
		///         Two kinds of grant are held out and counted. A race dance is the race's, never the class's: the
		///         create captures that run on to level 5 grant it after the ding (Dance: Cimmerian under a Barbarian
		///         and a Ranger, Dance: Stygian under a Necromancer and a Ranger), and a class row would teach it to
		///         every member of the class whatever the race; it rides <see cref="StartingData.RaceDance" />, as in
		///         <see cref="MarkLevelGrantsAsync" />. A grant in a capture with no ChangeClass names no class, so it
		///         states no membership.
		///     </para>
		/// </remarks>
		public static Task<ClassSpellHarvest> ImportClassSpellsAsync(IDatabaseContext db, IEnumerable<IReadOnlyList<byte[]>> createCaptures, ILogger? logger = null)
		{
			// One class per capture is assumed: retail sends a clicked class's book so the editor can display it, so a
			// player browsing the class list would put several books in one capture and this would merge them onto
			// the first. `--report create-classes` counts the create captures that select more than one class; re-run
			// it before trusting this on a new corpus.
			var grants = createCaptures.Select(capture =>
			{
				var ids = new HashSet<uint>();
				foreach (var packet in capture)
					TryReadLearnSpellId(packet, ids);

				return (CaptureAbilityImporter.DetectClass(capture), (IReadOnlyCollection<uint>)ids);
			});

			return ImportClassSpellsAsync(db, grants, logger);
		}

		/// <summary>
		///     The storing half of <see cref="ImportClassSpellsAsync(IDatabaseContext, IEnumerable{IReadOnlyList{byte[]}}, ILogger?)" />:
		///     each capture's attributed class (null when it selected none) and the spell ids it was granted.
		/// </summary>
		internal static async Task<ClassSpellHarvest> ImportClassSpellsAsync(IDatabaseContext db, IEnumerable<(uint? Class, IReadOnlyCollection<uint> SpellIds)> grants, ILogger? logger = null)
		{
			// spellId -> the distinct classes whose create capture granted it.
			var idToClasses = new Dictionary<uint, HashSet<ConanClass>>();
			var raceDances = new HashSet<uint>();
			var unattributed = new HashSet<uint>();
			foreach (var (cls, ids) in grants)
			{
				foreach (var id in ids)
				{
					if (StartingData.RaceDance.ContainsValue(id))
					{
						raceDances.Add(id);
						continue;
					}

					if (cls is not { } c || !Enum.IsDefined((ConanClass)c))
					{
						unattributed.Add(id);
						continue;
					}

					(idToClasses.TryGetValue(id, out var set)
						? set
						: idToClasses[id] = []).Add((ConanClass)c);
				}
			}

			// A spell some other capture did attribute is not unattributed.
			unattributed.ExceptWith(idToClasses.Keys);

			if (idToClasses.Count == 0)
				return new ClassSpellHarvest(0, 0, raceDances.Count, unattributed.Count);

			// Ensure the Spell catalog has a row for every starting spell id (the 0x200A learn grants are not cataloged
			// by ImportAsync, which only sees ApplySpell casts) - ClassSpell.SpellId is a FK into Spells. Save the
			// catalog rows first so the FK target exists before the ClassSpell inserts (the dependent only
			// carries the scalar SpellId, so EF won't order the principal ahead of it on its own).
			var cataloged = (await db.Spells.Select(s => s.Id).ToListAsync()).ToHashSet();
			var newCatalog = false;
			foreach (var id in idToClasses.Keys)
			{
				if (cataloged.Add(id))
				{
					db.Spells.Add(new Spell
					{
						Id = id,
						Name = string.Empty
					});
					newCatalog = true;
				}
			}

			if (newCatalog)
				await db.SaveChangesAsync();

			var existing = (await db.ClassSpells.Select(s => new { s.Class, s.SpellId }).ToListAsync()).Select(s => (s.Class, s.SpellId)).ToHashSet();
			var inserted = 0;
			foreach (var (id, classes) in idToClasses)
			{
				foreach (var cls in classes)
				{
					if (!existing.Add((cls, id)))
						continue;

					db.ClassSpells.Add(new ClassSpell
					{
						Class = cls,
						SpellId = id
					});
					inserted++;
				}
			}

			await db.SaveChangesAsync();

			logger?.LogInformation("CaptureSpellImporter: {Spells} class spells harvested ({Inserted} new ClassSpell rows); {Dances} race dance(s) and {Unattributed} grant(s) from captures naming no class held out.",
				idToClasses.Count, inserted, raceDances.Count, unattributed.Count);
			return new ClassSpellHarvest(idToClasses.Count, inserted, raceDances.Count, unattributed.Count);
		}

		/// <summary>What <see cref="ImportClassSpellsAsync(IDatabaseContext, IEnumerable{IReadOnlyList{byte[]}}, ILogger?)" /> harvested and held out.</summary>
		/// <param name="Spells">Distinct spells stored as some class's grant.</param>
		/// <param name="Inserted">New (Class, SpellId) rows.</param>
		/// <param name="RaceDances">Distinct race dances seen, which belong to <see cref="StartingData.RaceDance" />.</param>
		/// <param name="Unattributed">Distinct spells seen only in captures that select no class.</param>
		public sealed record ClassSpellHarvest(int Spells, int Inserted, int RaceDances, int Unattributed);

		/// <summary>
		///     Class-to-spell membership derived from what captured characters demonstrably know: every
		///     <c>CharacterSpell</c> row is a statement that a character of that class held that spell, which is a
		///     membership fact the client catalog cannot always reach.
		/// </summary>
		/// <remarks>
		///     The catalog source is <c>Spell.GuiStackingLine</c> encoded as <c>ConanClass * 1000 + lineIndex</c>, and
		///     it is structurally blind to a record that carries no line at all - which is most of the catalog,
		///     including the feat-taught pet ladders that belong on the level path.
		///     <para>
		///         It cannot invent a false positive: the row says a character of this class had this spell, and one
		///         did. What it may add that is not class content - a mount summon, a companion, a <c>Dance:</c>
		///         emote - carries <c>Level 0</c> and is therefore never level-granted; those are owned or earned, and
		///         the level gate already declines them.
		///     </para>
		///     <para>
		///         Additive, like every other writer of this table. An existing row keeps its
		///         <see cref="ClassSpell.IsStarter" /> and <see cref="ClassSpell.GrantLevel" />, which are facts only
		///         a create/ding capture can state.
		///     </para>
		///     <para>
		///         Sound only while a captured character is one class, which every imported character is. A
		///         character that had changed class would attribute its whole book to whichever class the row records.
		///     </para>
		/// </remarks>
		public static async Task<(int Pairs, int Inserted)> ImportClassSpellsFromKnownAsync(IDatabaseContext db, ILogger? logger = null)
		{
			// Leveled spells only. A character's book also holds what it owns or earned - mounts, pets and
			// companions, `Dance:` / `Social Ability:` emotes, `Path:` travel unlocks, veteran rewards - and those
			// carry `Level 0`, are never level-granted, and come back on login from the character's own rows
			// (`GrantCharacterSpells`) rather than from the class. Adding them would claim class membership for
			// something whose gate is ownership, and it contradicts the catalog where the two speak: a mount belongs
			// to no class, so its stacking line is not a class statement at all
			// (`NoClassSpellRow_ContradictsItsSpellsStackingLine` is the gate).
			var proven = await (from known in db.CharacterSpells
				join character in db.Characters on known.CharacterId equals character.Id
				join spell in db.Spells on known.SpellId equals spell.Id
				where spell.Level > 0
				select new
				{
					character.Class,
					known.SpellId
				}).Distinct().ToListAsync();

			if (proven.Count == 0)
			{
				logger?.LogInformation("CaptureSpellImporter: no captured character spellbooks - no class membership to derive.");
				return (0, 0);
			}

			var existing = (await db.ClassSpells.Select(cs => new
			{
				cs.Class,
				cs.SpellId
			}).ToListAsync()).Select(x => ((uint)x.Class, x.SpellId)).ToHashSet();

			var inserted = 0;
			foreach (var pair in proven)
			{
				if (!existing.Add(((uint)pair.Class, pair.SpellId)))
					continue;

				db.ClassSpells.Add(new ClassSpell
				{
					Class = (ConanClass)pair.Class,
					SpellId = pair.SpellId
				});
				inserted++;
			}

			if (inserted > 0)
				await db.SaveChangesAsync();

			logger?.LogInformation("CaptureSpellImporter: {Pairs} capture-proven (class, spell) pairs, {Inserted} new ClassSpell rows.", proven.Count, inserted);
			return (proven.Count, inserted);
		}

		/// <summary>
		///     Seeds each captured character's learned spell set (<see cref="CharacterSpell" /> rows) from the
		///     DispatchLearnSpell grants in the captures, so GrantCharacterSpells re-grants them on login. Retail
		///     re-sends a caster's whole learned set on every world entry, so a capture's grants are that character's
		///     spellbook.
		/// </summary>
		/// <remarks>
		///     Attributed to the character via the grant's RpcHeader receiver instance (= character id). Only
		///     characters already in the DB are touched (<see cref="CaptureCharacterImporter" /> materializes them
		///     first); idempotent (skips spells already recorded).
		/// </remarks>
		public static async Task<(int Characters, int Inserted)> ImportLearnedSpellsAsync(IDatabaseContext db, IEnumerable<byte[]> rawPackets, ILogger? logger = null)
		{
			var byCharacter = new Dictionary<uint, HashSet<uint>>();
			foreach (var packet in rawPackets)
				TryReadLearnSpell(packet, byCharacter);

			if (byCharacter.Count == 0)
				return (0, 0);

			// CharacterSpell.SpellId is a FK into Spells. A learned spell is real and resolves in-client by RDB id
			// whether or not our (incomplete) Spell catalog has a row for it - so a learned id with no catalog row is a
			// gap in Spells, not a fake spell (cf. CaptureCharacterImporter.ImportKnownSpells, the spellbook path).
			// Skip it (logged) rather than fabricate an empty-name stub or FK-fault; the gap is closed by completing the
			// Spell catalog, not here.
			var learnedIds = byCharacter.Values.SelectMany(s => s).ToHashSet();
			var cataloged = (await db.Spells.Where(s => learnedIds.Contains(s.Id)).Select(s => s.Id).ToListAsync()).ToHashSet();
			var uncataloged = learnedIds.Where(id => !cataloged.Contains(id)).ToList();
			if (uncataloged.Count > 0)
			{
				logger?.LogWarning("CaptureSpellImporter: {Count} learned spell ids not in the Spell catalog, skipped: {Ids}. (complete the Spell catalog to seed them)", uncataloged.Count,
					string.Join(", ", uncataloged));
			}

			var charactersSeeded = 0;
			var inserted = 0;
			foreach (var (characterId, spellIds) in byCharacter)
			{
				if (!await db.Characters.AnyAsync(c => c.Id == characterId))
					continue;

				var existing = (await db.CharacterSpells.Where(s => s.CharacterId == characterId).Select(s => s.SpellId).ToListAsync()).ToHashSet();

				var added = false;
				foreach (var spellId in spellIds)
				{
					if (!cataloged.Contains(spellId))
						continue; // uncataloged (warned above) - skip so the FK holds

					if (!existing.Add(spellId))
						continue;

					db.CharacterSpells.Add(new CharacterSpell
					{
						CharacterId = characterId,
						SpellId = spellId
					});
					inserted++;
					added = true;
				}

				if (added)
					charactersSeeded++;
			}

			if (inserted > 0)
				await db.SaveChangesAsync();

			logger?.LogInformation("CaptureSpellImporter: learned-spell sets for {Characters} characters, {Inserted} new CharacterSpell rows.", charactersSeeded, inserted);
			return (charactersSeeded, inserted);
		}

		/// <summary>
		///     The (class, spell, level) map, from capture truth. A NewLevelIIR (0x6D314743) carries the level just
		///     reached; every DispatchLearnSpell (0x200A) grant that follows it in the same capture is a grant at that
		///     level - a direct observation of what retail hands out and when, which no catalog field can substitute
		///     for.
		/// </summary>
		/// <remarks>
		///     The class comes from the player's own spawn: body[136] on the pre-IIR frame is the class byte, and a
		///     player's spawn handle equals its character id, so the spawn whose handle matches the ding's receiver
		///     instance is the dinging character. Matching on the handle matters: NPC spawns carry a class byte too,
		///     and it is usually a valid class enum, so "any spawn with a plausible class" would attribute a player's
		///     grants to whatever NPC was streamed first. This also works on login captures, where
		///     <see cref="CaptureAbilityImporter.DetectClass" /> cannot help (there is no create-editor callback) and
		///     where the character is usually absent from the Characters table.
		///     <para>
		///         Only grants after a ding are attributed, which excludes the login re-grant burst (retail re-grants
		///         the whole spellbook on every login). <see cref="GrantWindow" /> additionally bounds how far a grant
		///         may sit from its ding, so an unrelated later grant (a quest/claim reward) is not blamed on the last
		///         ding. Replace-all is deliberately not used - a capture that never dings must not retract what
		///         another capture proved.
		///     </para>
		/// </remarks>
		public static async Task<(int Access, int Levels)> MarkLevelGrantsAsync(IDatabaseContext db, IReadOnlyList<NamedCapture> captures, ILogger? logger = null)
		{
			var proven = new Dictionary<(uint Class, uint SpellId), byte>();
			foreach (var capture in captures)
				CollectLevelGrants(capture.Packets, proven);

			if (proven.Count == 0)
				return (0, 0);

			var known = (await db.Spells.Select(s => s.Id).ToListAsync()).ToHashSet();
			var existing = (await db.ClassSpells.ToListAsync()).ToDictionary(c => ((uint)c.Class, c.SpellId));
			var access = 0;
			var levels = 0;

			foreach (var ((cls, spellId), level) in proven)
			{
				if (!Enum.IsDefined((ConanClass)cls) || !known.Contains(spellId))
					continue; // an uncataloged grant id is a catalog gap (learned_spells_not_subset_of_catalog), not a fake spell - skip rather than FK-fault

				// A race dance is the race's, never the class's: the barbarian 1-10 capture's level-5 ding teaches its
				// Cimmerian Dance: Cimmerian, and a class row would teach it to every barbarian whatever the race. It rides
				// StartingData.RaceDance instead.
				if (StartingData.RaceDance.ContainsValue(spellId))
					continue;

				if (!existing.TryGetValue((cls, spellId), out var row))
				{
					row = new ClassSpell
					{
						Class = (ConanClass)cls,
						SpellId = spellId
					};
					db.ClassSpells.Add(row);
					existing[(cls, spellId)] = row;
					access++;
				}

				// Lowest wins: a spell seen granted at 3 and again at 5 unlocks at 3 (the later sighting is a re-grant
				// or a higher rank's row), mirroring CaptureAbilityImporter's min-level rule.
				if (row.GrantLevel is { } have && have <= level)
					continue;

				row.GrantLevel = level;
				levels++;
			}

			await db.SaveChangesAsync();
			logger?.LogInformation("CaptureSpellImporter: {Levels} capture-proven grant levels across {Pairs} (class, spell) pairs, {Access} new access rows.", levels, proven.Count, access);
			return (access, levels);
		}

		/// <summary>
		///     Marks each captured class's create-granted spells as its starter kit (<see cref="ClassSpell.IsStarter" />),
		///     from the 0x200A grants a create capture actually shows, so a level-1 create yields exactly the capture's
		///     grant (necromancer = Ice Strike R1 + Frozen Hatred).
		/// </summary>
		/// <remarks>
		///     The starter kit is a fixed list, not a level query: retail grants the necromancer Ice Strike (Rank 1) at
		///     create even though its level requirement is 7, so the flag is stated outright and <c>Spells.Level</c>
		///     is left to the RDB, which leads on level data. Idempotent; only classes whose create capture actually
		///     reached a grant are touched, and it does not depend on the level modules having run.
		/// </remarks>
		public static async Task<(int Starters, int Cleared)> MarkStarterSpellsAsync(IDatabaseContext db, IEnumerable<IReadOnlyList<byte[]>> createCaptures, ILogger? logger = null)
		{
			var startersByClass = new Dictionary<uint, HashSet<uint>>();
			foreach (var capture in createCaptures)
			{
				if (CaptureAbilityImporter.DetectClass(capture) is not { } cls)
					continue;

				var ids = new HashSet<uint>();
				foreach (var packet in capture)
				{
					if (IsBarDrag(packet))
						break; // create starters are granted before the client's first bar drag; later 0x200A = leveling

					TryReadLearnSpellId(packet, ids);
				}

				if (ids.Count == 0)
					continue; // no grant reached in this capture - leave the class's levels untouched

				if (!startersByClass.TryGetValue(cls, out var set))
					startersByClass[cls] = set = [];
				set.UnionWith(ids);
			}

			if (startersByClass.Count == 0)
				return (0, 0);

			// Replace-all per captured class: a spell this class's create capture granted is a starter, anything else
			// on that class is not (so a re-import after a better capture can retract a stale flag).
			var starters = 0;
			var cleared = 0;
			foreach (var (cls, ids) in startersByClass)
			{
				var rows = await db.ClassSpells.Where(cs => (uint)cs.Class == cls).ToListAsync();
				foreach (var row in rows)
				{
					var isStarter = ids.Contains(row.SpellId);
					if (row.IsStarter == isStarter)
						continue;

					row.IsStarter = isStarter;
					if (isStarter)
						starters++;
					else
						cleared++;
				}
			}

			await db.SaveChangesAsync();
			logger?.LogInformation("CaptureSpellImporter: marked {Starters} create-granted starter spells ({Cleared} stale flags cleared) across {Classes} captured classes.", starters, cleared,
				startersByClass.Count);
			return (starters, cleared);
		}

		// Walks one capture in packet order, tracking each character's level from its NewLevelIIR dings and
		// attributing the grants that follow. See MarkLevelGrantsAsync for why the handle match is required.
		private static void CollectLevelGrants(IReadOnlyList<CapturedPacket> packets, IDictionary<(uint, uint), byte> proven)
		{
			var classByHandle = new Dictionary<uint, byte>();
			foreach (var p in packets)
			{
				if (!p.IsIirCarrier)
					continue;

				// Only player spawns parse with the scaffold codec - an NPC's FA015807 body has a different shape - so
				// this filters the NPCs out for free. That matters: an NPC spawn's body[136] is usually a valid class
				// enum too, so a looser filter would hand a player's grants to whichever NPC streamed first.
				var body = PacketBody(p.Bytes);
				if (body.Length < 138 || !SpawnBodyReader.TryParse(body, out var scaffold) || !SpawnBodyReader.IsPlayer(scaffold) || scaffold.PreIir.Sublist.Count == 0)
					continue;

				if (!SpawnBodyReader.TryReadCharacterMessage(body, out var read) || string.IsNullOrEmpty(read.Message.Name))
					continue;

				classByHandle[scaffold.Handle] = body[136];
			}

			// instance -> the level its last ding announced, and which packet that ding was
			var levelByInstance = new Dictionary<uint, (byte Level, int At)>();
			for (var i = 0; i < packets.Count; i++)
			{
				var p = packets[i];
				if (TryReadNewLevel(p.Bytes, out var dingInstance, out var newLevel))
				{
					levelByInstance[dingInstance] = (newLevel, i);
					continue;
				}

				if (p.WireOpcode != CapturedPacket.Wire(GameCharInterfaceMethods.DispatchLearnSpell))
					continue;

				var ids = new HashSet<uint>();
				TryReadLearnSpellId(p.Bytes, ids);
				if (ids.Count == 0 || !TryReadReceiverInstance(p.Bytes, out var instance))
					continue;

				if (!levelByInstance.TryGetValue(instance, out var ding) || i - ding.At > GrantWindow)
					continue; // no ding yet (a create kit or the login re-grant burst), or too far from one to blame on it

				if (!classByHandle.TryGetValue(instance, out var cls) || !Enum.IsDefined((ConanClass)cls))
					continue; // never saw this character's own spawn, so its class is unknown

				foreach (var spellId in ids)
				{
					if (!proven.TryGetValue((cls, spellId), out var have) || ding.Level < have)
						proven[(cls, spellId)] = ding.Level;
				}
			}
		}

		// True if the packet is the client's MoveItemToBar (GameCharAgent.AddShortcut) - the create starting-kit boundary.
		private static bool IsBarDrag(byte[] packetBytes)
		{
			try
			{
				return Rpc.Parse(packetBytes).Method == AddShortcut;
			}
			catch
			{
				return false;
			}
		}

		private static byte[] PacketBody(byte[] packet)
		{
			if (packet.Length < 16)
				return [];

			var headerLen = packet.ReadU32Be(8);
			var bodyStart = 12 + (int)headerLen;
			return bodyStart >= packet.Length
				? []
				: packet[bodyStart..];
		}

		// A DispatchLearnSpell grant: GameCharAgent -> GameCharInterface, 4-byte [u32 spellId] body.
		// The c2s direction has the classes swapped, so the sender/receiver class pair selects only the s2c grant.
		private static void TryReadLearnSpell(byte[] packetBytes, IDictionary<uint, HashSet<uint>> byCharacter)
		{
			try
			{
				var packet = Rpc.Parse(packetBytes);
				if (packet.Method != LearnSpell || packet.Sender.Type != RpcInterfaces.GameCharAgentType || packet.Receiver.Type != RpcInterfaces.GameCharInterfaceType)
					return;

				var body = packet.BodyReader().ReadRemainingArray();
				if (body.Length != 4)
					return;

				var spellId = body.ReadU32Be(0);
				if (spellId == 0)
					return;

				var characterId = packet.Receiver.Instance;
				(byCharacter.TryGetValue(characterId, out var set)
					? set
					: byCharacter[characterId] = []).Add(spellId);
			}
			catch
			{
				// not a parseable DispatchLearnSpell grant
			}
		}

		// How many learn grants one packet carries - the `create-classes` report's counter, reading the same reader
		// the import does.
		internal static int CountLearnGrants(byte[] packet)
		{
			var ids = new HashSet<uint>();
			TryReadLearnSpellId(packet, ids);
			return ids.Count;
		}

		private static void TryReadLearnSpellId(byte[] packetBytes, ISet<uint> ids)
		{
			try
			{
				var packet = Rpc.Parse(packetBytes);
				if (packet.Method != LearnSpell || packet.Sender.Type != RpcInterfaces.GameCharAgentType || packet.Receiver.Type != RpcInterfaces.GameCharInterfaceType)
					return;

				var body = packet.BodyReader().ReadRemainingArray();
				if (body.Length != 4)
					return;

				var spellId = body.ReadU32Be(0);
				if (spellId != 0)
					ids.Add(spellId);
			}
			catch
			{
				// not a parseable DispatchLearnSpell grant
			}
		}

		// NewLevelIIR_t on the world conversation: [u32 len][u32 6D314743][u32 0000C350][u32 instance][u8 flag]
		// [u32 newLevel][u32 x6] - see NewLevelCodec.
		private static bool TryReadNewLevel(byte[] packetBytes, out uint instance, out byte newLevel)
		{
			instance = 0;
			newLevel = 0;
			var body = PacketBody(packetBytes);
			for (var i = 0; i + 25 <= body.Length; i++)
			{
				if (body.ReadU32Be(i) != NewLevelCodec.Opcode)
					continue;

				instance = body.ReadU32Be(i + 8);
				var level = body.ReadU32Be(i + 13);
				if (level is 0 or > MaxLevel)
					return false;

				newLevel = (byte)level;
				return true;
			}

			return false;
		}

		private static bool TryReadReceiverInstance(byte[] packetBytes, out uint instance)
		{
			instance = 0;
			try
			{
				var packet = Rpc.Parse(packetBytes);
				instance = packet.Receiver.Instance;
				return instance != 0;
			}
			catch
			{
				return false;
			}
		}

		// The c2s cast: a BehaviorControlCenter (0x642CD3D6) with actionType 4, whose real spell id rides the trailer
		// after the protobuf args as [u32 from][u32 spellId] - not the args message (docs/subsystems/combat.md).
		// inner: [subop 4][c350 4][instance 4][u16 seq][u32 actionType][u32 argsLen][args][trailer].
		private static bool TryReadCastSpellId(byte[] packetBytes, out uint spellId)
		{
			spellId = 0;
			try
			{
				var packet = Rpc.Parse(packetBytes);
				if (packet.Method != (uint)GameAgentMethods.PassBlob)
					return false;

				var inner = packet.BodyReader().ReadArrayUInt32Length();
				if (inner.Length < 22 || inner.ReadU32Be(0) != BehaviorSubOpcode)
					return false;

				if (inner.ReadU32Be(14) != (uint)BehaviorId.MagicAttack)
					return false;

				var argsLen = (int)inner.ReadU32Be(18);
				var trailer = 22 + argsLen;
				if (trailer + 8 > inner.Length)
					return false;

				spellId = inner.ReadU32Be(trailer + 4); // [from][spellId]
				return spellId != 0;
			}
			catch
			{
				return false; // not a parseable behaviour packet
			}
		}

		// The s2c answer: an ApplySpell applied to the caster by the caster (a self buff). Returns the base spell id.
		// inner: [subop 4][c350 4][applyTo 4][u16 0][spellId 4][c350 4][applyFrom 4][payload].
		private static bool TryReadSelfBuffSpellId(byte[] packetBytes, out uint spellBaseId)
		{
			spellBaseId = 0;
			try
			{
				var packet = Rpc.Parse(packetBytes);
				if (packet.Method != (uint)GameAgentMethods.PassBlob)
					return false;

				var inner = packet.BodyReader().ReadArrayUInt32Length();
				if (inner.Length < 26 || inner.ReadU32Be(0) != ApplySpellSubOpcode)
					return false;

				if (inner.ReadU32Be(8) != inner.ReadU32Be(22))
					return false; // applyTo != applyFrom: a cast ON something, not a self buff

				// Reading at 13 lands on the id's high zero byte + its three significant bytes, i.e. the base id
				// ((base<<8)|rank >> 8) - the same trick TryReadSpellId uses.
				spellBaseId = inner.ReadU32Be(13);
				return spellBaseId != 0;
			}
			catch
			{
				return false; // not a parseable ApplySpell packet
			}
		}

		private static void TryReadSpellId(byte[] packetBytes, ISet<uint> ids)
		{
			try
			{
				var packet = Rpc.Parse(packetBytes);
				if (packet.Method != (uint)GameAgentMethods.PassBlob)
					return;

				var inner = packet.BodyReader().ReadArrayUInt32Length();
				// inner: [subop4][c350 4][casterHandle4][flag byte][spellId4] -> spell id at offset 13.
				if (inner.Length < 17 || inner.ReadU32Be(0) != ApplySpellSubOpcode)
					return;

				var spellId = inner.ReadU32Be(13);
				if (spellId != 0)
					ids.Add(spellId);
			}
			catch
			{
				// not a parseable ApplySpell packet
			}
		}
	}
}
