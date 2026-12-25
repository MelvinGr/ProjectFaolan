using System.Linq;
using System.Numerics;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;
using Xunit;

namespace Faolan.Tests
{
	// A quest tick is sent just before the death record of the creature it counts (QuestKillCreditExtractor), so the
	// pairing names the NPC types a category goal counts, and a death between two ticks that brought none is one it
	// does not: the Demonic Pict among the Picts of 12938 "Dead Ends".
	public class QuestKillCreditExtractorTests
	{
		private const uint Quest = 12938, Goal = 4600;
		private const uint Fighter = 9631, Demonic = 9628;
		private const long Second = 10_000_000;

		[Fact]
		public void EachTick_CountsTheDeathAfterIt_AndADeathWithoutOneIsUncounted()
		{
			var credits = QuestKillCreditExtractor.Extract([
				Packet(0, PlayfieldFCodec.Build(Vector3.Zero, 4010, 0, 1, 0x01EA7B9C, 15f, 13.86f, 0)),
				Spawn(1, "Pict Fighter", Fighter), Spawn(2, "Demonic Pict", Demonic), Spawn(3, "Pict Fighter", Fighter),
				Tick(1 * Second), Death(1 * Second, 1),
				Death(2 * Second, 2),
				Tick(3 * Second), Death(3 * Second, 3)
			]);

			Assert.Equal([(Demonic, 0, 1), (Fighter, 2, 0)], credits.OrderBy(c => c.TemplateId).Select(c => (c.TemplateId, c.Kills, c.Uncounted)));
			Assert.All(credits, c => Assert.Equal((Quest, Goal), (c.QuestId, c.GoalId)));
		}

		[Fact]
		public void ADeathLongAfterTheTick_IsNotItsKill()
		{
			Assert.Empty(QuestKillCreditExtractor.Extract([
				Packet(0, PlayfieldFCodec.Build(Vector3.Zero, 4010, 0, 1, 0x01EA7B9C, 15f, 13.86f, 0)),
				Spawn(1, "Pict Fighter", Fighter), Tick(1 * Second), Death(3 * Second, 1)
			]));
		}

		[Fact]
		public void Merge_SumsPerGoalAndNpcType()
		{
			var merged = Assert.Single(QuestKillCreditExtractor.Merge([
				new QuestKillCredit(Quest, Goal, Fighter, "Pict Fighter", 2, 1), new QuestKillCredit(Quest, Goal, Fighter, "Pict Fighter", 3, 0)
			]));

			Assert.Equal((5, 1), (merged.Kills, merged.Uncounted));
		}

		private static CapturedPacket Tick(long ticks) => Packet(ticks, QuestGoalCodec.Build(0x05000001, Quest, Goal, QuestGoalUpdate.Progress));

		private static CapturedPacket Death(long ticks, uint handle) => Packet(ticks, BehaviorControlCenterCodec.Build(new BehaviorControlCenterIIR(handle, 4, 0x1F, [], [])));

		private static CapturedPacket Spawn(uint handle, string name, uint templateId)
		{
			var message = new ProtoCoreCharacterIIR { Name = name, npc_stats = new ProtoCoreCharacterIIR.NpcStats { TemplateId = templateId } }.ToProtobuf();
			var content = new byte[40 + message.Length];
			content.WriteU32Be(0, 0xFA015807);
			content.WriteU32Be(8, handle);
			content.WriteU32Be(36, (uint)message.Length);
			message.CopyTo(content, 40);
			return Packet(0, content);
		}

		// [12-byte prologue, header length 0][u32 record length][record]
		private static CapturedPacket Packet(long ticks, byte[] record)
		{
			var full = new byte[16 + record.Length];
			full.WriteU32Be(12, (uint)record.Length);
			record.CopyTo(full, 16);
			return new CapturedPacket(ticks, true, 0x2000, record.ReadU32Be(0), full);
		}
	}
}
