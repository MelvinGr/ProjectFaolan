using System;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     A creature that sits does so through the spawn's action slot, which otherwise holds a passing emote. These
	///     cover telling the two apart at import, and that the shipped slaves keep their pose on the wire.
	/// </summary>
	public class HeldPoseTests
	{
		private const uint GenericIdle = 42024;
		private const uint SeatedPose = 60375;
		private const uint Slave = 8399;

		[Theory]
		[InlineData(20, 0, true)]
		[InlineData(15, 5, true)]
		[InlineData(10, 10, false)] // no majority: an emote seen often
		[InlineData(19, 0, false)] // too few sightings to call it a pose
		public void AnActionMostSightingsCarry_IsTheTypesPose(int seated, int standing, bool held)
		{
			var modes = new PerSpawnEventModes();
			for (var i = 0; i < seated; i++)
				modes.Observe(Slave, Sighting(SeatedPose));
			for (var i = 0; i < standing; i++)
				modes.Observe(Slave, Sighting(null));

			var core = new NpcStatCore { AnimIdleId = GenericIdle, AnimActionId = 0, AnimActionTimer = 0, AnimActionBlend = false };
			modes.Apply(Slave, core);

			Assert.Equal(held ? SeatedPose : 0u, core.AnimActionId);
			Assert.Equal(held ? 1f : 0f, core.AnimActionTimer);
			Assert.Equal(held, core.AnimActionBlend);
			Assert.Equal(GenericIdle, core.AnimIdleId);
		}

		// Retail's CharacterBcc for all seven, as every settled sighting carries it: idle 42024, action 60375, each
		// with timer 1 and blend on, flags 4.
		private const string CapturedPose = "3A1808A8C802150000803F180120D7D7032D0000803F30015004";

		[Fact]
		public async Task TheSlavesAroundClaudiu_SpawnSeated()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var camp = await db
				.NpcSpawns.Include(s => s.NpcTemplate).ThenInclude(t => t.StatCore)
				.Include(s => s.Equipment).ThenInclude(e => e.Item)
				.Include(s => s.Morphs)
				.Where(s => s.MapId == 4020 && (s.NpcTemplateId == Slave || s.NpcTemplateId == 9697 || s.NpcTemplateId == 5107))
				.ToListAsync(TestContext.Current.CancellationToken);

			Assert.Equal(7, camp.Count);
			Assert.All(camp, s => Assert.Contains(CapturedPose, Convert.ToHexString(NpcSpawnBuilder.BuildLive(s, 0x1F0C0, 1))));
		}

		private static ProtoCoreCharacterIIR Sighting(uint? action)
		{
			var bcc = new ProtoCoreCharacterIIR.CharacterBcc { AnimIdleId = GenericIdle };
			if (action is { } id)
				bcc.AnimActionId = id;
			return new ProtoCoreCharacterIIR { Bcc = bcc };
		}
	}
}
