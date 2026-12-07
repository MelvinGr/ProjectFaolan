using System;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// Breaking a destructible world object: the swing's ack naming the object, the harvested visual steps that draw
	// the hit, the break and the restore, and the quest goal a break counts toward.
	public class DestructibleTests
	{
		// The result block opens after the target count (4), the eight middle words (32) and the result count (4).
		private const int Result = 40;

		// Every melee result on a destructible in the corpus (12, on huts and the Mausoleum wall) names class c879 and
		// carries 0 and 1 around the damage, where an NPC's carries 1 and 2.
		[Fact]
		public void DestructibleResult_NamesTheObjectClass_WithItsOwnWords()
		{
			var block = BehaviorAcks.HitResultBlock([], [BehaviorAcks.DestructibleResult(0x3B6, 6721, SwingDirection.Overhead)]);

			Assert.Equal(EntityClass.Destructible, block.ReadU32Be(Result));
			Assert.Equal(0x3B6u, block.ReadU32Be(Result + 4));
			Assert.Equal(0u, block.ReadU32Be(Result + 21)); // K1
			Assert.Equal(6721u, block.ReadU32Be(Result + 25));
			Assert.Equal(1u, block.ReadU32Be(Result + 29)); // K2
		}

		[Fact]
		public void HitResultBlock_AnNpcResult_StillNamesACharacter()
		{
			var block = BehaviorAcks.HitResultBlock(0x2001, 77);

			Assert.Equal(EntityClass.Character, block.ReadU32Be(Result));
			Assert.Equal(1u, block.ReadU32Be(Result + 21));
			Assert.Equal(2u, block.ReadU32Be(Result + 29));
		}

		// A stored step keeps six words whatever its kind; the record carries only as many as the kind reads.
		[Theory]
		[InlineData(4u, 2)] // ChangeMesh(mesh, asset type)
		[InlineData(2u, 6)] // StartParticleEffect(effect, attractor, rotation, x, y, z)
		[InlineData(3u, 1)] // StopParticleEffect
		[InlineData(5u, 1)] // SetKdTree
		public void FromStored_TrimsTheWordsToTheKind(uint kind, int words)
		{
			var change = SimpleDynelVisualChanges.FromStored(EntityClass.Destructible, 0x3B6, kind, null, [221161, 1010030, 3, 4, 5, 6]);
			var body = SimpleDynelVisualChangeCodec.Build(change);

			var parsed = SimpleDynelVisualChangeCodec.Parse(body);
			Assert.Equal(kind, parsed.Kind);
			Assert.Equal(words, SimpleDynelVisualChangeCodec.WordCount(kind));
			Assert.Equal(new uint[] { 221161, 1010030, 3, 4, 5, 6 }.Take(words), parsed.Words);
		}

		[Fact]
		public void FromStored_ANamedKind_CarriesItsName()
		{
			var change = SimpleDynelVisualChanges.FromStored(EntityClass.Destructible, 0x3B6, 0, "object_breakingdown", [0, 0, 0, 0, 0, 0]);

			Assert.Equal(0u, change.Kind);
			Assert.Equal("object_breakingdown", change.Name);
			Assert.Equal(SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetBaseAnim(EntityClass.Destructible, 0x3B6, "object_breakingdown")),
				SimpleDynelVisualChangeCodec.Build(change));
		}

		// A destroy goal names the kind of object, by DisplayId, and nothing else answers it.
		[Fact]
		public void MatchingDestroyGoal_ByDisplayId_DestroyTypeOnly()
		{
			var goals = new[]
			{
				new QuestGoalDefinition { Sequence = 1, GoalId = 4507, GoalType = QuestGoalType.DestroyObject, TrailingRefId = 3487993 },
				new QuestGoalDefinition { Sequence = 2, GoalId = 4508, GoalType = QuestGoalType.Kill, TrailingRefId = 3487995 }
			};

			Assert.Equal(4507u, QuestProgress.MatchingDestroyGoal(goals, 3487993)?.GoalId);
			Assert.Null(QuestProgress.MatchingDestroyGoal(goals, 3487995));
			Assert.Null(QuestProgress.MatchingDestroyGoal(goals, 0));
		}

		// The merge keeps each phase's most frequent sequence and the median respawn.
		[Fact]
		public void Merge_TakesTheModalSequence_AndTheMedianRespawn()
		{
			DestructibleExtractor.Step Mesh(uint id) => new(4, null, [id, 1010030]);
			DestructibleExtractor.Step Kd(uint id) => new(5, null, [id]);

			DestructibleExtractor.Observation Break(double? seconds, uint broken) =>
				new(221312, [Mesh(221161)], [Mesh(broken)], seconds == null ? null : [Mesh(221312), Kd(221319)], seconds);

			var merged = DestructibleExtractor.Merge([Break(60.4, 221164), Break(60.1, 221164), Break(null, 999), Break(60.2, 221164)]);

			var hut = Assert.Single(merged);
			Assert.Equal(221312u, hut.GeometryAssetId);
			Assert.Equal(4, hut.Breaks);
			Assert.Equal(221164u, hut.Break.Single().Words[0]);
			Assert.Equal(2, hut.Restore.Count);
			Assert.Equal(60.2f, hut.RespawnSeconds);
		}

		// The shipped rows: the Pict Hut breaks, stands again, and counts toward "Getting a Shaman's Attention".
		[Fact]
		public async Task ShippedPictHut_BreaksAndRestores_AndItsGoalIsTyped()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var hut = await db.DestructibleTypes.Include(t => t.Steps).FirstOrDefaultAsync(t => t.GeometryAssetId == 221312, ct);
			Assert.NotNull(hut);
			Assert.NotNull(hut!.RespawnSeconds);
			Assert.Contains(hut.Steps, s => s.Phase == DestructiblePhase.Break);
			Assert.Contains(hut.Steps, s => s.Phase == DestructiblePhase.Restore);

			var goal = await db.QuestGoalDefinitions.FirstOrDefaultAsync(g => g.QuestDefinitionId == 12879 && g.GoalId == 4507, ct);
			Assert.NotNull(goal);
			Assert.Equal(QuestGoalType.DestroyObject, goal!.GoalType);
			Assert.True(await db.WorldObjects.AnyAsync(o => o.DisplayId == goal.TrailingRefId && o.GeometryAssetId == hut.GeometryAssetId, ct),
				"no hut in the world counts toward the destroy goal - the objective is uncompletable");
		}
	}
}
