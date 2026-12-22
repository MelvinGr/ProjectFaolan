using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Constants;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// The volcano's eruption after For the King, against the only capture of it (a level 20-21 barbarian capture).
	public class VolcanoEruptionTests
	{
		private const uint Player = 0x0131B54F;
		private const uint FirstVictim = 0x0001324F, MercenaryVictim = 0x00013252;

		// f102537 - the first meteor phase's start.
		private const string FirstPhase =
				"f508f4c10000c3500131b54f00000007e20000d00c000000000000000400000000000000010000000000000001000000090037e44400f75061727469" +
				"636c6573506572547269676765723d38303b54696d654265747765656e5061727469636c65733d302e31303030303030303134393b5061727469636c" +
				"654c6973743d656e7669726f6e5f766f6c63616e6f5f6572757074696f6e317c656e7669726f6e5f766f6c63616e6f5f6572757074696f6e327c656e" +
				"7669726f6e5f766f6c63616e6f5f6572757074696f6e337c7370656369616c5f766f6c63616e6f5f6d6574656f723b546f74616c4149506f696e7443" +
				"6f756e743d35373b52616e646f6d54696d654265747765656e5061727469636c65733d302e32303030303030303239383b507265436f6d7075746564" +
				"3d310000000000";

		// f104729 - the third phase, which runs until the player leaves.
		private const string ThirdPhase =
				"f508f4c10000c3500131b54f00000007e20000d00c000000000000000400000000000000010000000000000001000000090037e44400ed5061727469" +
				"636c6573506572547269676765723d39303b54696d654265747765656e5061727469636c65733d302e32303030303030303239383b5061727469636c" +
				"654c6973743d656e7669726f6e5f766f6c63616e6f5f6572757074696f6e317c656e7669726f6e5f766f6c63616e6f5f6572757074696f6e327c656e" +
				"7669726f6e5f766f6c63616e6f5f6572757074696f6e337c7370656369616c5f766f6c63616e6f5f6d6574656f723b546f74616c4149506f696e7443" +
				"6f756e743d35393b52616e646f6d54696d654265747765656e5061727469636c65733d302e353b507265436f6d70757465643d330000000000";

		// f103804 - a phase's stop.
		private const string Stop =
				"f508f4c10000c3500131b54f00000007e20000cfef000000000000000400000000000000010000000000000001000000090037e4440000000000";

		// f102700 - the first Scorched Skin tick: 1314.20 health left, -69.16, level 21.
		private const string BurnTick =
				"e9f241840000c3500131b54f000002015c0000000000000000000000000000001b00000002ffffe4fc000000000000c3500131b54f00000001000000" +
				"000002f3b300000015000000000000000000000000";

		// f103343 - Volcanic Burn on the first victim, and its burning run.
		private const string VictimBurn =
				"6b87e3160000c3500001324f000039fd3200000000000000000000000000000000000000ea60000000000001000000000039fd320000000000000000" +
				"000000000000000000000005000000000361cf92";
		private const string Burning =
				"642cd3d60000c3500001324f0004000000070000000a08c6c302180128183000";

		// f104027 - a later group's victim startles as it appears.
		private const string Startle =
				"642cd3d60000c350000132520004000000070000000a08c5c302180128183000";

		// f103344 - the first victim's flee.
		private const string Flee =
				"96c467400000c3500001324f00004401ad2f43972f0043f4a62504010002010100000000024401ad2f43972f0043f4a6254401e5d343972f0043f4c0" +
				"a4003f68ad670000000000000000000000004401ad2f43972f0043f4a625010100000000064401e5d343972efa43f4c0a44403579e4397841943f6b6" +
				"04440408624397841943f7474c4404b9db4397841943f690c54405324e4397841943f50e354405d0f64397841943f466460040e06d73000000000000" +
				"0000000000004401e5d343972efa43f4c0a4";

		// f103627 - its emote, 3.26 s before it dies.
		private const string Emote =
				"642cd3d60000c3500001324f0004000000050000000d08aac80218022818300060c402";

		// f103676 - its death: the pose, the burn's end, the death animation.
		private const string DeathPose =
				"96c467400000c3500001324f00004405d0f643972f0043f4664606";
		private const string BurnEnd =
				"6b87e3160000c3500001324f000039fd32010000000000000000";
		private const string DeathAnimation =
				"642cd3d60000c3500001324f00040000001f0000000d0895c70218032808300060f001";

		// f104863, f104905 - the Mercenary victim's body fading out 30.4 s after its death, and its quit 2.5 s later.
		private const string BodyFade = "66180b200000c350000132520040000000";
		private const string BodyQuit = "04b82b2d0000c350000132520101f6cb2b";

		private static string Hex(byte[] record) => System.Convert.ToHexString(record).ToLowerInvariant();

		[Fact]
		public void ThePhases_MatchTheCapture()
		{
			Assert.Equal(FirstPhase, Hex(VolcanoEruptionService.BuildPhaseStart(Player, VolcanoEruption.Phases[0])));
			Assert.Equal(ThirdPhase, Hex(VolcanoEruptionService.BuildPhaseStart(Player, VolcanoEruption.Phases[2])));
			Assert.Equal(Stop, Hex(VolcanoEruptionService.BuildPhaseStop(Player)));
			Assert.Null(VolcanoEruption.Phases[^1].StopSeconds);
		}

		[Fact]
		public void ABurnTick_MatchesTheCapture()
		{
			// The captured player's health is not whole, so the tick's layout is pinned with its wire values.
			Assert.Equal(BurnTick, Hex(StatDamageCodec.Build(StatDamages.Combat(Player, 131420, -6916, 0, Player, 1, VolcanoEruption.Burn.SpellId, 21))));
			Assert.Equal(Hex(StatDamageCodec.Build(StatDamages.Combat(Player, 131400, -6900, 0, Player, 1, VolcanoEruption.Burn.SpellId, 21))),
				Hex(VolcanoEruptionService.BuildBurnTick(Player, 1314, 69, 21)));
		}

		[Fact]
		public void AVictimsLife_MatchesTheCapture()
		{
			var victim = VolcanoEruption.Victims[0].Victims[0];

			Assert.Equal(VictimBurn, Hex(VolcanoEruptionService.BuildVictimBurn(FirstVictim, 0x0361CF92)));
			Assert.Equal(Burning, Hex(QuestCutsceneService.BuildBehavior(FirstVictim, VolcanoEruption.BurningBehaviorId, 1)));
			Assert.Equal(Startle, Hex(QuestCutsceneService.BuildBehavior(MercenaryVictim, VolcanoEruption.StartleBehaviorId, 1)));
			Assert.Equal(Flee, Hex(QuestCutsceneService.BuildWalk(FirstVictim, new SceneWalk("victim", victim.Flee, null))));
			Assert.Equal(Emote, Hex(BehaviorControlCenterCodec.Build(BehaviorAnimations.AmbientEmote(FirstVictim, VolcanoEruption.DeathThroesEmoteId, 2,
				VolcanoEruption.DeathThroesCentiseconds))));
			Assert.Equal([DeathPose, BurnEnd, DeathAnimation], VolcanoEruptionService.BuildVictimDeath(FirstVictim, victim.DiesAt, 3).Select(Hex));
		}

		// A burn tick is one StatDamage and nothing else: retail sends no health StatUpdate during a burn.
		[Fact]
		public async Task ABurnTick_SendsOnlyTheStatDamage()
		{
			var client = new RecordingNetworkClient(Player);
			var player = new WorldEntity(Player, VolcanoEruption.MapId, true, "Player", client) { Level = 21 };
			player.Vitals = EntityVitals.FromCharacter(new Character { Class = ConanClass.Barbarian, Level = 21 });
			var before = player.Vitals.Health;

			await VolcanoEruptionService.BurnTick(client, player);

			var amount = (int)(player.Vitals.MaxHealth * 5 / 100);
			Assert.Equal(before - (uint)amount, player.Vitals.Health);
			var sent = Assert.Single(client.Sent);
			Assert.EndsWith(Hex(VolcanoEruptionService.BuildBurnTick(Player, player.Vitals.Health, amount, 21)), Hex(sent));
		}

		// A victim's body goes as any corpse's: the Character-class fade the corpse sequence sends, then the quit.
		[Fact]
		public void AVictimsBody_FadesAndQuitsAsACorpse()
		{
			Assert.Equal(BodyFade, Hex(N3ToClientFadeCodec.Build(EntityClass.Character, MercenaryVictim, WorldEntity.CorpseFadeAnimationSeconds)));
			Assert.Equal(BodyQuit, Hex(N3ToClientQuitCodec.Build(MercenaryVictim, 0x01F6CB2B)));
		}

		// A victim dies by script and leaves no bag: its corpse skips the drop and keeps the fade and the quit, on the
		// ordinary corpse clock.
		[Fact]
		public void AVictimsCorpse_DropsNoLoot()
		{
			var victim = WorldEntity.ForNpc(MercenaryVictim, VolcanoEruption.MapId, Vector3.Zero, Quaternion.Identity, "Mercenary of Acheron", EntityVitals.FromMax(80, 0, 80));
			victim.Route.NoRespawn = true;
			victim.DropsNoLoot = true;
			victim.Vitals!.Health = 0;
			victim.MarkDead();

			Assert.Null(victim.TickCorpse(0.1));
			Assert.Null(victim.TickCorpse(WorldEntity.CorpseFadeSeconds - 1.0));
			Assert.Equal(CorpseStage.Fade, victim.TickCorpse(1.0));
			Assert.Equal(CorpseStage.Quit, victim.TickCorpse(WorldEntity.CorpseQuitDelaySeconds));
		}

		// The emote lands 3.25 s before the death on every captured victim.
		[Fact]
		public void EachVictimsEmote_PrecedesItsDeath()
		{
			foreach (var victim in VolcanoEruption.Victims.SelectMany(g => g.Victims))
				Assert.InRange(victim.DeathSeconds - victim.EmoteSeconds, 3.24f, 3.26f);
		}
	}
}
