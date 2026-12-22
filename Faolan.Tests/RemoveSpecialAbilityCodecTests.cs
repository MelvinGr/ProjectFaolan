using System;
using Faolan.Core.Database.Tables;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Protobuf;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The 0x2053 ability removal and the 0x2052 grant's per-ability trailer, against captured bodies.
	/// </summary>
	public class RemoveSpecialAbilityCodecTests
	{
		// Blitz as the seed stores it.
		private static Ability Blitz => new()
		{
			Id = 3952999,
			Slot = 286,
			Data0 = 1129142357,
			Key = new ProtoDecryptionKey { Key1 = 48613935, Key2 = 215754161, Key3 = 1078095308, Key4 = 1761636790 },
			TrailerKind = 1
		};

		// The removal ahead of Blitz's re-grant (Captchabarb_rogue-barbarian_login_level15-17 frame 37899); the untrain's
		// removal at level22-23 frame 88475 is the same 72 bytes.
		private const string BlitzRemoval =
			"0000011e003c5167003c51670000000000000001434d585502e5ca2f0cdc25b140426dcc690071b602e5ca2f0cdc25b140426dcc690071b6b290805c29e627cab290805c29e627ca";

		[Fact]
		public void Build_MatchesTheCapturedRemoval()
		{
			Assert.Equal(BlitzRemoval, Convert.ToHexStringLower(RemoveSpecialAbilityCodec.Build(Blitz)));
		}

		/// <summary>The removal is the grant's body without its trailer pair and announce byte.</summary>
		[Fact]
		public void TheRemoval_IsTheGrantWithoutItsTail()
		{
			var grant = Convert.ToHexStringLower(AddSpecialAbilityCodec.Build(Blitz));

			Assert.Equal(BlitzRemoval + "000000010000000001", grant);
		}

		[Fact]
		public void Parse_RoundTripsAndRejectsMalformed()
		{
			var body = Convert.FromHexString(BlitzRemoval);
			var parsed = RemoveSpecialAbilityCodec.Parse(body);

			Assert.Equal(3952999u, parsed.Id);
			Assert.Equal(286u, parsed.Slot);
			Assert.Equal(body, RemoveSpecialAbilityCodec.Build(parsed));
			Assert.Throws<CodecParseException>(() => RemoveSpecialAbilityCodec.Parse(AddSpecialAbilityCodec.Build(Blitz)));
			var corrupt = (byte[])body.Clone();
			corrupt[8] ^= 0xFF;
			Assert.Throws<CodecParseException>(() => RemoveSpecialAbilityCodec.Parse(corrupt));
		}

		/// <summary>
		///     A grant writes the ability's own trailer: Overpower's is (2, 4106834), the id of the Overpower spell, in
		///     every captured grant (Caseysconq_soldier-conqueror_login_level80_j frame 455945, a silent login grant).
		/// </summary>
		[Fact]
		public void AGrant_CarriesTheAbilitysTrailer()
		{
			var overpower = new Ability
			{
				Id = 4106483,
				Slot = 290,
				Data0 = 1364089141,
				Key = new ProtoDecryptionKey { Key1 = 1569671126, Key2 = 1547650826, Key3 = 9454112, Key4 = 783602233 },
				TrailerKind = 2,
				TrailerValue = 4106834
			};

			Assert.Equal(
				"00000122003ea8f3003ea8f30000000000000001514e59355d8f47d65c3f470a009042202eb4d2395d8f47d65c3f470a009042202eb4d239b290805c29e627cab290805c29e627ca00000002003eaa5200",
				Convert.ToHexStringLower(AddSpecialAbilityCodec.Build(overpower, false)));
		}

		/// <summary>An ability no capture granted has no trailer stored, and goes out with the common (1, 0).</summary>
		[Fact]
		public void AnUnharvestedTrailer_GoesOutAsTheCommonOne()
		{
			var ability = Blitz;
			ability.TrailerKind = 0;

			Assert.EndsWith("000000010000000001", Convert.ToHexStringLower(AddSpecialAbilityCodec.Build(ability)));
		}
	}
}
