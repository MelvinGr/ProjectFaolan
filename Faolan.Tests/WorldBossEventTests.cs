using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The Black Dragon world boss of the Tarantia Noble District (map 2010): the Dragon Cultists' summoning, the
	///     dragon's casts, and its flames killing the cultists, against what the Tarantia world boss capture shows.
	/// </summary>
	public sealed class WorldBossEventTests
	{
		private const uint Cultist = 0x0006baf2;
		private const uint Dragon = 0x0006bb1b;

		[Fact]
		public void TheSummoning_PlaysTheCapturedClock_ThenWaitsForTheBossToLeave()
		{
			var run = new WorldBossRun(WorldBossEvents.BlackDragon, 10);
			var at = new List<(double At, WorldBossStep Step)>();
			for (var i = 1; i <= 3300; i++)
			{
				run.Advance(0.1, bossGone: false);
				while (run.Steps.TryDequeue(out var step))
					at.Add((Math.Round(i * 0.1, 1), step));
			}

			(double At, WorldBossStep Step)[] expected =
			[
				(10.0, new WorldBossStep.SpawnHeralds()), (10.3, new WorldBossStep.HeraldsIntro()), (70.3, new WorldBossStep.Ritual(0)),
				(130.8, new WorldBossStep.Ritual(1)), (191.3, new WorldBossStep.Ritual(2)), (251.8, new WorldBossStep.Ritual(3)),
				(312.3, new WorldBossStep.Ritual(4)), (314.2, new WorldBossStep.SpawnBoss()), (314.4, new WorldBossStep.BossIntro())
			];
			// Each step on the tick that crosses its time: a 0.1 s tick lands it within one tick of it.
			Assert.Equal(expected.Select(e => e.Step), at.Select(a => a.Step));
			Assert.All(expected.Zip(at), p => Assert.InRange(p.Second.At - p.First.At, -0.001, 0.101));
			Assert.Null(run.SecondsToSummoning);

			// The boss is out: only its defender pulse until it has left the world, its fall rewarded as it goes, and
			// then the run goes idle.
			Assert.True(run.UnderWay);
			run.Advance(1000, bossGone: false);
			Assert.Equal([new WorldBossStep.DefenderPulse()], run.Steps);
			run.Steps.Clear();
			run.Advance(0.1, bossGone: true);
			Assert.Equal([new WorldBossStep.Slain()], run.Steps);
			run.Steps.Clear();
			Assert.False(run.UnderWay);
			Assert.Null(run.SecondsToSummoning);
			run.Advance(100_000, bossGone: true);
			Assert.Empty(run.Steps);
		}

		[Fact]
		public void ANewRun_StaysIdle_UntilStarted()
		{
			var run = new WorldBossRun(WorldBossEvents.BlackDragon);

			run.Advance(100_000, bossGone: true);
			Assert.Empty(run.Steps);
			Assert.Null(run.SecondsToSummoning);
			Assert.False(run.UnderWay);
		}

		[Fact]
		public void StartNow_BeginsASummoning_ButNotOneUnderWay()
		{
			var run = new WorldBossRun(WorldBossEvents.BlackDragon);

			Assert.True(run.StartNow());
			run.Advance(0.1, bossGone: true);
			Assert.Equal(new WorldBossStep.SpawnHeralds(), Assert.Single(run.Steps));
			Assert.False(run.StartNow());
		}

		[Fact]
		public void TheEventTypes_AreTheCultistsAndTheDragon()
		{
			Assert.Equal([21565u, 21549u, 21520u, 21508u], WorldBossEvents.TemplateIds);
			Assert.Same(WorldBossEvents.BlackDragon, WorldBossEvents.ForMap(2010));
		}

		// The cultist's ritual stance, its first ritual emote and the dragon's arrival [V2: the Tarantia world boss
		// capture, frames 43858, 44763 and 46648].
		[Theory]
		[InlineData(Cultist, BehaviorId.BccAction, 41413u, 1u, "642cd3d60000c3500006baf20004000000070000000a08c5c302180128183000")]
		[InlineData(Cultist, BehaviorId.Emote, 220047u, 2u, "642cd3d60000c3500006baf20004000000050000000a088fb70d180228183000")]
		[InlineData(Dragon, BehaviorId.BccAction, 16984u, 1u, "642cd3d60000c3500006bb1b0004000000070000000a08d88401180128183000")]
		public void AScriptedBehavior_IsTheCapturedRecord(uint actor, BehaviorId behavior, uint action, uint tick, string captured)
		{
			Assert.Equal(captured, Hex(BehaviorControlCenterCodec.Build(BehaviorAnimations.ScriptedBehavior(actor, behavior, action, tick))));
		}

		// A cultist the dragon's flames kill: the target drop, the death pose and its LimboDeath, as frame 50021 carries them.
		[Fact]
		public void ACultistsDeath_IsTheCapturedRecords()
		{
			Assert.Equal("0d1556950000c3500006baf20000000000000000000000000200000002", Hex(LookAtCodec.Build(LookAts.DropTarget(Cultist))));
			Assert.Equal("96c467400000c3500006baf20000445cee524332173b44368fd206",
				Hex(MoveTaskCodec.Build(DeathSequence.Pose(Cultist, new Vector3(883.7237548828125f, 178.0907440185547f, 730.2471923828125f)))));
			Assert.Equal("642cd3d60000c3500006baf200040000001f0000000d0895c702180d2808300060f001",
				Hex(BehaviorControlCenterCodec.Build(DeathSequence.Bcc(Cultist, 41877, 13, 240))));
		}

		[Fact]
		public void TheDragonsFlames_StrikePlayersAndItsOwnCultists_AndNoOtherCreature()
		{
			var dragon = Npc(Dragon, 21508, Vector3.Zero);
			var player = Player(2, 10f);
			var cultist = Npc(Cultist, 21520, new Vector3(5f, 0, 0));
			cultist.RitualFor = Dragon;
			var guard = Npc(0x0006bb04, 1273, new Vector3(6f, 0, 0));
			var farCultist = Npc(0x0006baf3, 21520, new Vector3(30f, 0, 0));
			farCultist.RitualFor = Dragon;

			var hit = NpcCombatService.Victims(dragon, player, [player, cultist, guard, farCultist], CreatureKits.DarkFlames).ToList();

			Assert.Equal([player, cultist], hit);
		}

		[Fact]
		public async Task TheDragonsFlames_KillACultist_WhoDropsNoBag()
		{
			var parts = TestWorld.Build();
			var combat = new NpcCombatService(parts.BuffTicks, NullLogger.Instance);
			var output = new RecordingWorldOutbound();
			combat.BindOutbound(output);
			var dragon = Npc(Dragon, 21508, Vector3.Zero);
			var player = Player(2, 10f);
			var cultist = Npc(Cultist, 21520, new Vector3(5f, 0, 0));
			cultist.RitualFor = Dragon;
			cultist.Vitals = EntityVitals.FromMax(9210, 0, 9210);

			// Funeral Flames (1,911), Dark Flames (3,175), Funeral Flames, Dark Flames: the fourth empties the 9,210.
			foreach (var cast in new[] { CreatureKits.FuneralFlames, CreatureKits.DarkFlames, CreatureKits.FuneralFlames, CreatureKits.DarkFlames })
			{
				dragon.CastResolved = new PendingCast(player.Handle, 1, cast);
				await combat.CompleteCastAttack(dragon, player, [player, cultist]);
			}

			Assert.True(cultist.IsDead);
			Assert.True(cultist.DropsNoLoot);
			Assert.Equal([Cultist], output.NpcDeaths);
		}

		[Fact]
		public void TheDragon_OpensWithFuneralFlames_ThenAFireballPair_ThenItsCadence()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(2010);
			var dragon = Npc(Dragon, 21508, Vector3.Zero);
			dragon.Hostile = true;
			dragon.SightRange = 40f;
			zone.Add(dragon);
			zone.Add(Player(2, 3f));

			var begins = Enumerable.Range(1, 260)
				.SelectMany(i => world.Tick(0.5).Where(e => e.Type == WorldTickEffectType.NpcCastAttackBegin)
					.Select(e => (At: i * 0.5, Cast: e.Entity.CastInFlight!.Cast)))
				.ToList();

			Assert.Equal(CreatureKits.FuneralFlamesOpener, begins[0].Cast);
			Assert.Equal(2.0, begins[0].At, 1.0);
			// The opener takes 7 s, so the Fireballs wait for it; there are two, and never a third.
			Assert.Equal(2, begins.Count(b => b.Cast == CreatureKits.Fireball));
			Assert.Single(begins, b => b.Cast == CreatureKits.FuneralFlamesOpener);
			Assert.Equal(36.2, begins.First(b => b.Cast == CreatureKits.DarkFlames).At, 1.0);
			Assert.Equal(56.2, begins.First(b => b.Cast == CreatureKits.FuneralFlames).At, 4.0);
			Assert.True(CreatureKits.For(21508)!.Rooted);
		}

		private static WorldEntity Npc(uint handle, uint template, Vector3 position)
		{
			var npc = WorldEntity.ForNpc(handle, 2010, position, Quaternion.Identity, $"N{handle:x}", EntityVitals.FromMax(500, 0, 500), template);
			return npc;
		}

		private static WorldEntity Player(uint handle, float x)
		{
			return new WorldEntity(handle, 2010, true, $"P{handle}", new RecordingNetworkClient(handle))
			{
				Position = new Vector3(x, 0, 0),
				Vitals = EntityVitals.FromMax(100000, 0, 100000)
			};
		}

		private static string Hex(byte[] bytes)
		{
			return Convert.ToHexString(bytes).ToLowerInvariant();
		}
	}
}
