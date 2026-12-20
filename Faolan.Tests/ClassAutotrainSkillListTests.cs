using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The class half of a player spawn's skill list, derived from the shipped auto-train schedule
	///     (<c>PlayerSpawnScaffoldRows.WithClassAutotrain</c>), against the lists retail's own spawns carried.
	/// </summary>
	/// <remarks>
	///     The schedule is the client's FEATCLASS table (RDB 1000043) and its feat id map (RDB 1000042), which a capture
	///     never moves, so pinning it against retail lists is a property of the derivation rather than of harvested data.
	///     The whole-corpus fit is <c>--report autotrain-skill-check</c>.
	/// </remarks>
	public class ClassAutotrainSkillListTests
	{
		// Frames 1064 (level 1), 20029 (5), 63616 (6) of the barbarian 1-10 capture and 498 (10) of the 10-13 one, without
		// the archetype ability 300 and the 1244xx progression entry, which TryApplyFrom derives on its own.
		[Theory]
		[InlineData(1, "1800,6000,6100,6200,6300,6600,6800,6900,7100,8100,8305,8400,13600,14600,318400,318800,328700,328900,331300")]
		[InlineData(5, "1800,6000,6100,6200,6300,6600,6800,6900,7100,8100,8400,13603,13700,14100,14400,14600,14900,16700,305101,318400,318800,328703,328900,330400,331300")]
		[InlineData(6, "1800,6000,6100,6200,6300,6600,6800,6900,7100,8100,8400,13603,13700,14100,14400,14600,14900,16700,305101,318400,318800,328703,328900,330400,331300")]
		[InlineData(10, "1800,6001,6101,6201,6301,6601,6801,6901,7101,8101,8401,13603,13701,14101,14401,14500,14601,14901,16702,305101,318401,318801,328703,328901,329300,330400,331300")]
		public async Task Barbarian_MatchesRetailsSpawn(ushort level, string retail)
		{
			var schedules = await Schedules();

			var derived = PlayerSpawnScaffoldRows.WithClassAutotrain([], schedules[ConanClass.Barbarian], level).Select(s => s.Id).OrderBy(id => id);

			Assert.Equal(retail.Split(',').Select(uint.Parse), derived);
		}

		// A character reset to level 6 keeps its level-1 rows; the derivation adds what levels 2-6 grant and drops the
		// ranks they replace (8305 gives way to 305101 on base index 83), and leaves an id outside the schedule alone.
		[Fact]
		public async Task StoredLevelOneRows_AreBroughtUpToTheLevel()
		{
			var schedules = await Schedules();
			ScaffoldSkill[] stored = [new(8305, 0), new(13600, 0), new(900100, 3)];

			var derived = PlayerSpawnScaffoldRows.WithClassAutotrain(stored, schedules[ConanClass.Barbarian], 6).ToList();

			Assert.DoesNotContain(derived, s => s.Id is 8305 or 13600);
			Assert.Contains(derived, s => s.Id == 305101);
			Assert.Contains(derived, s => s.Id == 13603);
			Assert.Contains(new ScaffoldSkill(900100, 3), derived);
		}

		/// <summary>
		///     The whole spawn, byte for byte: a captured player whose stored rows have lost every id on a class line - a
		///     character that reached its level without dinging on this server - is rebuilt from the schedule into exactly
		///     what its full rows build, and its skill list into exactly the captured one, ids, ranks and order.
		/// </summary>
		/// <remarks>
		///     Five self-spawns, four classes, levels 1, 5 and 80. The stripped rows are exactly the ids the derivation
		///     claims (its feat lines, by <c>FeatIdMaps.BaseIndex</c>); everything else - professions, tree feats, mounts,
		///     guild-city perks - stays stored, as it does for a real character. The full rows' own trip back to the
		///     capture is <c>PlayerSpawnScaffoldRowsTests</c>' gate (byte-identical but for the frame rebuilt from the class,
		///     the dropped buff records and, on the two edited level-80 appearances, retail's entry-table slot numbers).
		/// </remarks>
		[Theory]
		[InlineData("SpawnDikketestLogin", ConanClass.Barbarian)]
		[InlineData("SpawnAssassinTemplate", ConanClass.Assassin)]
		[InlineData("SpawnHeraldBuffed", ConanClass.HeraldOfXotli)]
		[InlineData("SpawnNecroKingsCastle", ConanClass.Necromancer)]
		[InlineData("SpawnDemoRandomActions", ConanClass.Demonologist)]
		public async Task CapturedSpawn_WithItsClassLinesStripped_IsRebuiltFromTheSchedule(string golden, ConanClass @class)
		{
			var body = Golden.Bytes(golden);
			var schedule = (await Schedules())[@class];
			var lineOf = await LineOf();
			var classLines = schedule.Where(f => f.BaseIndex != null).Select(f => f.BaseIndex!.Value).ToHashSet();

			var full = CharacterFrom(body, @class);
			var stripped = CharacterFrom(body, @class);
			stripped.Skills = stripped.Skills.Where(s => PlayerSpawnScaffoldRows.IsClassProgressionId(s.SkillId) || PlayerSpawnScaffoldRows.IsArchetypeSkillId(s.SkillId)
			                                             || !lineOf.TryGetValue(s.SkillId, out var line) || !classLines.Contains(line)).ToList();
			// The strip has to bite, or this would only be the plain round trip again.
			Assert.True(full.Skills.Count - stripped.Skills.Count >= 10, $"{golden}: only {full.Skills.Count - stripped.Skills.Count} class-line rows stripped");

			var expected = SimpleCharFullUpdateCodec.Parse(body.AsSpan(4));
			Assert.True(PlayerSpawnScaffoldRows.TryApplyFrom(full, expected, MorphRegistry.ByName));
			var rebuilt = SimpleCharFullUpdateCodec.Parse(body.AsSpan(4));
			Assert.True(PlayerSpawnScaffoldRows.TryApplyFrom(stripped, rebuilt, MorphRegistry.ByName, schedule));

			Assert.Equal(SimpleCharFullUpdateCodec.Parse(body.AsSpan(4)).Post.Slot.Skills, rebuilt.Post.Slot.Skills);
			Assert.Equal(Convert.ToHexString(SimpleCharFullUpdateCodec.Build(expected)), Convert.ToHexString(SimpleCharFullUpdateCodec.Build(rebuilt)));
		}

		// A character's rows as the importer extracts them from a captured spawn, at the level the spawn states.
		private static Character CharacterFrom(byte[] body, ConanClass @class)
		{
			var character = new Character
			{
				Id = 0x02000005,
				Class = @class
			};
			PlayerSpawnScaffoldRows.ExtractTo(character, SimpleCharFullUpdateCodec.Parse(body.AsSpan(4)), MorphRegistry.RefsByTag);
			character.Level = PlayerSpawnScaffoldRows.ClassProgressionLevelOf(character.Skills.Select(s => s.SkillId)) ?? 0;
			return character;
		}

		private static Task<IReadOnlyDictionary<ConanClass, ClassAutotrainFeat[]>> Schedules()
		{
			return new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase))).GetClassAutotrainSchedules();
		}

		private static async Task<Dictionary<uint, uint>> LineOf()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			return await db.FeatIdMaps.AsNoTracking().ToDictionaryAsync(m => m.WireFeatId, m => m.BaseIndex);
		}

		// The level-up grant's captured list may hold only the class's own auto-train feats, since that is all the level
		// cut can place. A bought or unlocked feat (an alternate-advancement perk, Destiny Quest, Basic Riding) has no
		// schedule level, so it would reach every character of the class at its first ding.
		[Theory, InlineData(ConanClass.Necromancer), InlineData(ConanClass.Demonologist), InlineData(ConanClass.Assassin), InlineData(ConanClass.HeraldOfXotli)]
		public async Task FullSkillScaffold_HoldsOnlyTheClassScheduleFeats(ConanClass @class)
		{
			var schedules = await new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase))).GetClassAutotrainSchedules();
			var onSchedule = schedules[@class].Select(f => f.FeatId).ToHashSet();

			Assert.DoesNotContain(PlayerSpawnScaffoldRows.FullSkillIdsFor(@class)!, id => !onSchedule.Contains(id));
		}

		// A level-5 assassin carrying the level-23 capture's list (what the uncut level-up grant stored) loses every
		// schedule feat above 5, the Dual Dagger combo feat at 20 among them: the client fills the combo book from it.
		// Face Stab's Assassin Stances (165600) is the schedule's own level-5 grant and stays.
		[Fact]
		public async Task StoredFeatsAboveTheLevel_AreDropped()
		{
			var schedules = await new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase))).GetClassAutotrainSchedules();
			var stored = PlayerSpawnScaffoldRows.FullSkillIdsFor(ConanClass.Assassin)!.Select(id => new ScaffoldSkill(id, 0)).Append(new ScaffoldSkill(900100, 3));

			var derived = PlayerSpawnScaffoldRows.WithClassAutotrain(stored, schedules[ConanClass.Assassin], 5).Select(s => s.Id).ToList();

			Assert.DoesNotContain(160300u, derived);
			Assert.DoesNotContain(16707u, derived);
			Assert.DoesNotContain(14101u, derived);
			Assert.Contains(165600u, derived);
			Assert.Contains(900100u, derived);
			var notYet = PlayerSpawnScaffoldRows.ScheduledAbove(schedules[ConanClass.Assassin], 5);
			Assert.DoesNotContain(derived, notYet.Contains);
		}
	}
}
