using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Progression;
using Faolan.GameServer.Progression;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// How a character earns skill points, and how retail tells it. The corpus-wide fit is `--report skill-point-awards`
	// (every captured ding and snapshot); these pin the function to captured values and the service to retail's restatements.
	public sealed class SkillPointAwardTests : IDisposable
	{
		// The barbarian of Captchabarb_rogue-barbarian_create_level1-10, whose dings these restatements are.
		private const uint Barbarian = 0x0131B54F;

		private readonly List<string> _databases = [];

		public void Dispose()
		{
			foreach (var path in _databases)
				TestDb.Delete(path);
		}

		// Snapshot pools of characters that never spent, so the pool is all they earned. Level 1 takes 100 experience and
		// level 5 2,500 (1,440 to 3,940); each snapshot states its own bounds.
		[Theory]
		[InlineData(1u, 24u, 100u, 4u)] // xxx_rogue-ranger_login_level1_20260808-1650_a, ranger 0x01318B96
		[InlineData(1u, 36u, 100u, 6u)]
		[InlineData(1u, 37u, 100u, 6u)]
		[InlineData(1u, 49u, 100u, 8u)] // xxx_rogue-ranger_login_level1_20260808-1843
		[InlineData(1u, 50u, 100u, 10u)] // xxx_multiclass_login_level1-25_20260811-2341
		[InlineData(5u, 750u, 2500u, 158u)] // xxx_mage-necromancer_login_play1_beach-to-enter-tortage_city, necromancer 0x01317CF8
		[InlineData(5u, 1250u, 2500u, 162u)] // xxx_mage-necromancer_login_play2_tortage_...
		[InlineData(5u, 2285u, 2500u, 170u)] // xxx_mage-necromancer_login_play3
		public void Earned_IsTheCapturedPoolOfACharacterThatNeverSpent(uint level, uint progress, uint levelSpan, uint pool)
		{
			Assert.Equal(pool, SkillPointAward.Earned(level, progress, levelSpan));
		}

		// 38 a level: nine steps of 2 and the ding's 20. A level starts at a multiple of it, which is what every captured
		// character that never spent carries right after a ding (38 at level 2, 190 at level 6).
		[Theory]
		[InlineData(1u, 0u)]
		[InlineData(2u, 38u)]
		[InlineData(6u, 190u)]
		[InlineData(80u, 3002u)]
		public void ALevelsStart_IsEverythingTheLevelsBeforeItEarned(uint level, uint pool)
		{
			Assert.Equal(pool, SkillPointAward.Earned(level, 0, 1000));
		}

		// The tenth step is the ding, so the steps stop at nine however close to the next level the bar is.
		[Fact]
		public void TheProgressSteps_StopShortOfTheDing()
		{
			Assert.Equal(9u, SkillPointAward.ProgressSteps(999, 1000));
			Assert.Equal(9u, SkillPointAward.ProgressSteps(1000, 1000));
			Assert.Equal(0u, SkillPointAward.ProgressSteps(5, 0));
		}

		// Retail's restatements of the barbarian's pool: 190 after the level-6 ding (frame 39582) and 46 after the level-7
		// ding (frame 68353).
		[Theory]
		[InlineData(190u, "f98e10b30000c3500131b54f01000000f3000000be")]
		[InlineData(46u, "f98e10b30000c3500131b54f01000000f30000002e")]
		public void ThePoolRecord_MatchesTheCapture(uint pool, string hex)
		{
			Assert.Equal(hex, Convert.ToHexStringLower(SkillPointService.BuildPool(Barbarian, pool)));
		}

		// The barbarian's level 6 to 7: its snapshot told it 26 (6546 experience, after spending 180), and the ding
		// restated 46 - the snapshot's 26 and the ding's 20, without the progress points the rest of level 6 earned.
		// Those are in the pool all the same, and the next snapshot carries them.
		[Fact]
		public async Task ADing_RestatesWhatTheClientWasToldPlusTwenty()
		{
			var (service, client, database) = await Harness(level: 6, pool: 26);

			await service.CreditExperience(client, 6, 6546 - 3940, 7, 0);

			var sent = Assert.Single(client.Sent);
			Assert.True(sent.AsSpan().IndexOf(SkillPointService.BuildPool(Barbarian, 46)) >= 0);
			var stored = await Pool(database);
			Assert.Equal(26u + SkillPointAward.Earned(7, 0, 1) - SkillPointAward.Earned(6, 6546 - 3940, LevelingResolver.XpForNextLevel(6)), stored);
			Assert.Equal(stored - 46, client.Session.SkillPointsUnannounced);
		}

		// Experience inside a level earns its steps silently: the pool grows and nothing is sent.
		[Fact]
		public async Task ProgressInsideALevel_IsStoredButNotRestated()
		{
			var (service, client, database) = await Harness(level: 5, pool: 158);

			await service.CreditExperience(client, 5, 750, 5, 2285);

			Assert.Empty(client.Sent);
			Assert.Equal(170u, await Pool(database));
			Assert.Equal(12u, client.Session.SkillPointsUnannounced);
		}

		// A fresh character's first ding, the whole of level 1 in one go: retail restates 20 on every captured level-2 ding
		// (fourteen characters, 0 to 20), and a level-2 snapshot reads 38 - the nine progress steps arrive with it. A
		// character with no stored sheet gets one, so the credit survives a relog.
		[Fact]
		public async Task AFreshCharactersFirstDing_Restates20AndStores38()
		{
			var (options, path) = TestDb.NewSeededDatabase(Barbarian);
			_databases.Add(path);
			var database = new DatabaseRepository(new Factory(options));
			var service = new SkillPointService(database, NullLogger.Instance);
			var client = new RecordingNetworkClient(Barbarian);

			await service.CreditExperience(client, 1, 0, 2, 0);

			Assert.Equal(38u, await Pool(database));
			Assert.Equal(SubClassStatBlock.FreshSheet().Count, (await database.GetCharacterStats(Barbarian)).Length);
			Assert.True(Assert.Single(client.Sent).AsSpan().IndexOf(SkillPointService.BuildPool(Barbarian, 20)) >= 0);
			Assert.Equal(18u, client.Session.SkillPointsUnannounced);
		}

		// A spend is restated against the pool as the client knows it too: the progress points it has not been told about
		// stay out of the restatement, and stay in the pool.
		[Fact]
		public async Task ASpend_RestatesWithoutTheUnannouncedPoints()
		{
			var (service, client, database) = await Harness(level: 5, pool: 170);
			client.Session.SkillPointsUnannounced = 12;

			await service.HandleAdjustSkill(client, new SkillIIR(0x0000C350, Barbarian, 0,
				[new SkillAdjustment((uint)CharacterStatId.SkillPoints, -10), new SkillAdjustment((uint)CharacterStatId.Climbing, 10)]));

			Assert.Equal(160u, await Pool(database));
			Assert.True(client.Sent.Last().AsSpan().IndexOf(SkillPointService.BuildPool(Barbarian, 148)) >= 0);
		}

		// The barbarian's three-skill spend at level 6 (frame 59885): 60 each into Climbing, Hiding and Runspeed out of 190.
		// Retail answers each skill with the pool less that skill's points, Runspeed with its dynel-layer copy first
		// (frame 59886, seven records).
		[Fact]
		public async Task AMultiSkillSpend_RestatesThePoolAfterEachSkill()
		{
			var (service, client, database) = await Harness(level: 6, pool: 190);
			var request = SkillCodec.Parse(Convert.FromHexString(
				"d558ff160000c3500131b54f00000013b5000000f3ffffff4c000003320000003c0000033c0000003c0000043d0000003c"));

			await service.HandleAdjustSkill(client, request);

			string[] expected =
			[
				"f98e10b30000c3500131b54f01000003320000003c",
				"f98e10b30000c3500131b54f01000000f300000082",
				"f98e10b30000c3500131b54f010000033c0000003c",
				"f98e10b30000c3500131b54f01000000f300000046",
				"f98e10b30000c3500131b54f000000043d0000003c",
				"f98e10b30000c3500131b54f010000043d0000003c",
				"f98e10b30000c3500131b54f01000000f30000000a"
			];
			Assert.Equal(expected.Length, client.Sent.Count);
			for (var i = 0; i < expected.Length; i++)
				Assert.True(client.Sent[i].AsSpan().IndexOf(Convert.FromHexString(expected[i])) >= 0, $"record {i}: {expected[i]}");
			Assert.Equal(10u, await Pool(database));
		}

		private async Task<(SkillPointService Service, RecordingNetworkClient Client, DatabaseRepository Database)> Harness(ushort level, uint pool)
		{
			var (options, path) = TestDb.NewSeededDatabase(Barbarian);
			_databases.Add(path);
			var database = new DatabaseRepository(new Factory(options));
			await database.AppendCharacterStats(Barbarian,
				[.. SubClassStatBlock.FreshSheet().Select(s => ((CharacterStatId)s.Id, s.Id == (uint)CharacterStatId.SkillPoints ? pool : s.Value))]);

			var client = new RecordingNetworkClient(Barbarian);
			client.Session.Character.Level = level;
			return (new SkillPointService(database, NullLogger.Instance), client, database);
		}

		private static async Task<uint> Pool(DatabaseRepository database)
		{
			return (await database.GetCharacterStats(Barbarian)).Where(s => s.StatId == CharacterStatId.SkillPoints).Select(s => s.Value).Distinct().Single();
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext()
			{
				return new DatabaseContext(options);
			}
		}
	}
}
