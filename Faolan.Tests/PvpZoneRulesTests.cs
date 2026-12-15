using System;
using Faolan.Core.Enums;
using Faolan.Core.Rdb.Assets;
using Faolan.GameServer.Combat;
using Xunit;

namespace Faolan.Tests
{
	public class PvpZoneRulesTests
	{
		[Theory]
		[InlineData(RealmType.PvP, true)]
		[InlineData(RealmType.PvP2, true)]
		[InlineData(RealmType.PvPByFaction, true)]
		[InlineData(RealmType.PvE, false)]
		[InlineData(RealmType.PvE2, false)]
		public void OpenWorld_FollowsTheRealmType(RealmType type, bool open)
		{
			Assert.Equal(open, new PvpZoneRules(type, null!).OpenWorld);
		}

		[Theory]
		[InlineData(7u, true)] // the starting areas and towns
		[InlineData(0u, false)] // open ground: White Sands, the Underhalls, Acheronian Ruins
		[InlineData(6u, false)] // the siege playfields
		public void OnlyTheNoPvpRuleset_ForbidsPvp(uint word, bool noPvp)
		{
			Assert.Equal(noPvp, PvpZoneRules.IsNoPvpRuleset(word));
		}

		[Fact]
		public void PlayfieldTable_ParsesRows_AndMapsThemToTheWireWord()
		{
			// header [type][id][1][count][1], then [playfield][ruleset][alternate] rows: White Sands, City of Tortage,
			// Border Kingdoms Cimmerian End.
			uint[] words = [1000509, 0, 1, 3, 1, 10800, 1, 8, 4020, 7, 0xFFFFFFFF, 11040, 6, 0xFFFFFFFF];
			var bytes = new byte[words.Length * 4];
			for (var i = 0; i < words.Length; i++)
				System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), words[i]);

			var table = PlayfieldPvpTable.Parse(bytes);

			Assert.Equal(0u, PlayfieldPvpTable.WireRuleset(table[10800]));
			Assert.Equal(7u, PlayfieldPvpTable.WireRuleset(table[4020]));
			Assert.Equal(6u, PlayfieldPvpTable.WireRuleset(table[11040]));
			Assert.Equal(0u, PlayfieldPvpTable.WireRuleset(null));
		}
	}
}
