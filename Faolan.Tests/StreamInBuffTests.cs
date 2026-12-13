using System;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	// WorldBroadcaster.BuildStreamInApply - what an observer is told about a buff already running on an entity it is
	// just streaming in.
	//
	// Retail relays another player's Shield of the Risen to an onlooker as the player's own apply - caster named, Bool2 1,
	// descriptor[3] the level (AssassinL23_..._login_buy_from_autionhouse fr1051/fr1055). World entry applies the shield
	// before any viewer has the player's handle, so the stream-in record is the only one a viewer gets; sent casterless,
	// the onlooker drew no glow.
	public class StreamInBuffTests
	{
		private const uint Player = 0x02000001;
		private const uint ShieldTenHours = 3666828u << 8;

		[Fact]
		public void APlayersSelfBuff_NamesThePlayerAsCaster()
		{
			var now = DateTimeOffset.UtcNow;
			var player = new WorldEntity(Player, 4022, true, "Onlookee", null!) { Level = 7 };
			var buff = new ActiveBuff(ShieldTenHours, Player, now, 22f);

			var record = MagicBuffCodec.Parse(WorldBroadcaster.BuildStreamInApply(player, ShieldTenHours, buff, now));
			var data = MagicBuffDataCodec.Parse(record.Data);

			Assert.Equal(Player, record.ApplyTo);
			Assert.Equal(Player, record.ApplyFrom);
			Assert.Equal(3666828u, record.SpellBaseId);
			Assert.Equal(0, record.Form);
			Assert.Equal(1, data.Bool2); // the caster is a player
			Assert.Equal(7u, data.Descriptor[3]); // the caster's level
			Assert.Equal(7u, data.CastingLevel);
			Assert.Equal(2200u, data.Duration); // the remaining time, in centiseconds
		}

		[Fact]
		public void ABuffFromSomeoneElse_StaysCasterless()
		{
			var now = DateTimeOffset.UtcNow;
			var player = new WorldEntity(Player, 4022, true, "Onlookee", null!) { Level = 7 };
			var debuff = new ActiveBuff(0x31644900, 0x0009000E, now, 10f); // an NPC-cast debuff

			var record = MagicBuffCodec.Parse(WorldBroadcaster.BuildStreamInApply(player, 0x31644900, debuff, now));
			var data = MagicBuffDataCodec.Parse(record.Data);

			Assert.Equal(0u, record.ApplyFrom); // the zero-handle caster, not the NPC the observer may not know
			Assert.Equal(0, data.Bool2);
			Assert.Equal(0u, data.Descriptor[3]);
		}

		[Fact]
		public void AnUntimedOrSpentBuff_IsNotRestated()
		{
			var now = DateTimeOffset.UtcNow;
			var player = new WorldEntity(Player, 4022, true, "Onlookee", null!);

			Assert.Null(WorldBroadcaster.BuildStreamInApply(player, ShieldTenHours, new ActiveBuff(ShieldTenHours, Player, now, null), now));
			Assert.Null(WorldBroadcaster.BuildStreamInApply(player, ShieldTenHours, new ActiveBuff(ShieldTenHours, Player, now.AddSeconds(-30), 22f), now));
		}
	}
}
