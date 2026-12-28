using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>The trapped hall of the Black Castle: six jets of fire, out while both pressure plates of one end are held.</summary>
	public sealed class FireTrapsTests
	{
		private const uint Castle = 3001, Tag = 0xC878;

		private static readonly Vector3 SouthWest = new(464.7f, 32.7f, 195.3f), SouthEast = new(483.4f, 32.7f, 195.3f), NorthWest = new(464.7f, 32.7f, 266.6f),
			NorthEast = new(483.2f, 32.7f, 266.6f), Middle = new(474f, 32.7f, 230f), Away = new(474f, 32.7f, 185f);

		private readonly FireTraps _traps = new(NullLogger.Instance);

		[Fact]
		public void TheRecords_GoOutAsRetailSentThem()
		{
			Assert.Equal("e7f4f8f80000c878000080c50000000000001870726573737572655f706c6174655f69646c655f646f776e", Hex(FireTraps.PlateRecord(Tag, 0x80C5, true)));
			Assert.Equal("e7f4f8f80000c878000080c40000000000001370726573737572655f706c6174655f69646c65", Hex(FireTraps.PlateRecord(Tag, 0x80C4, false)));
			Assert.Equal("e7f4f8f80000c878000080bd000000000300000000", Hex(FireTraps.JetRecord(Tag, 0x80BD, false)));
			Assert.Equal("e7f4f8f80000c878000080bd0000000002003a13350000002300000000000000000000000000000000", Hex(FireTraps.JetRecord(Tag, 0x80BD, true)));
		}

		// The one node of a burning jet's captured spawn, between its asset and its bounds.
		[Fact]
		public void ABurningJet_SpawnsBurning()
		{
			var row = new WorldObject { GeometryAssetId = 149416, GeometryAssetType = 1010030 };
			var look = WorldObjectLook.Of(row) with { Effect = FireTraps.JetEffect, EffectAttractor = FireTraps.JetAttractor };
			Assert.StartsWith("000247a8000f696e0000000000000001003a13350000000000000000000000000000000000000023", Hex(WorldObjectGeometryColumns.ToWire(row, null, look)));
			Assert.StartsWith("000247a8000f696e0000000000000000", Hex(WorldObjectGeometryColumns.ToWire(row, null, look with { Effect = 0 })));
		}

		[Fact]
		public async Task OnePlate_LeavesTheFire_AndBothOfAnEndPutItOut()
		{
			var (zone, one, two) = Hall();
			await Step(zone);
			Assert.True(zone.Fire!.Burning);
			Assert.All(zone.WorldObjects.Where(o => FireTraps.Jets.Contains(o.Row.DisplayId ?? 0)), j => Assert.Equal(FireTraps.JetEffect, j.Look!.Effect));

			one.Position = SouthWest;
			await Step(zone);
			Assert.True(zone.Fire.Burning);
			Assert.Equal(FireTraps.PlateDown, zone.WorldObjects.Single(o => o.Row.DisplayId == 3812292).Look!.BaseAnim);

			two.Position = NorthEast; // a plate of each end is not an end
			await Step(zone);
			Assert.True(zone.Fire.Burning);

			two.Position = SouthEast;
			await Step(zone);
			Assert.False(zone.Fire.Burning);
			Assert.All(zone.WorldObjects.Where(o => FireTraps.Jets.Contains(o.Row.DisplayId ?? 0)), j => Assert.Equal(0u, j.Look!.Effect));

			two.Position = Away;
			await Step(zone);
			Assert.True(zone.Fire.Burning);
			Assert.Equal(FireTraps.PlateUp, zone.WorldObjects.Single(o => o.Row.DisplayId == 3812293).Look!.BaseAnim);
		}

		[Fact]
		public async Task TheFireStaysOut_WhileTheOtherEndIsHeld_OrTheHallFights()
		{
			var (zone, one, two) = Hall();
			var others = new[] { Player(zone, 4, SouthWest), Player(zone, 5, SouthEast) };
			one.Position = NorthWest;
			two.Position = NorthEast;
			await Step(zone);
			Assert.False(zone.Fire!.Burning);

			foreach (var other in others)
				other.Position = Middle;
			await Step(zone);
			Assert.False(zone.Fire.Burning);

			var mantis = WorldEntity.ForNpc(9, Castle, new Vector3(480f, 32.7f, 270f), Quaternion.Identity, "Enslaved Mantis", EntityVitals.FromMax(1000, 0, 0));
			mantis.Hostile = true;
			mantis.InCombat = true;
			zone.Add(mantis);
			one.Position = Away;
			await Step(zone);
			Assert.False(zone.Fire.Burning);

			mantis.InCombat = false;
			two.Position = Away;
			await Step(zone);
			Assert.True(zone.Fire.Burning);
		}

		[Fact]
		public async Task TheFire_BurnsWhoeverIsBetweenThePlates()
		{
			var (zone, one, two) = Hall();
			one.Position = Middle;
			two.Position = SouthWest;
			await Step(zone);
			await _traps.Tick(zone, FireTraps.BurnSeconds);
			Assert.Equal(950u, one.Vitals!.Health);
			Assert.Equal(1000u, two.Vitals!.Health);

			Player(zone, 4, SouthEast);
			await _traps.Tick(zone, FireTraps.BurnSeconds);
			Assert.Equal(950u, one.Vitals.Health);
		}

		private Task Step(Zone zone)
		{
			return _traps.Tick(zone, 0.1);
		}

		private static string Hex(byte[] record)
		{
			return Convert.ToHexStringLower(record);
		}

		private static (Zone Zone, WorldEntity One, WorldEntity Two) Hall()
		{
			var zone = new Zone(Castle);
			var plates = new[] { (3812290u, NorthWest), (3812291u, NorthEast), (3812292u, SouthWest), (3812293u, SouthEast) };
			zone.WorldObjects =
			[
				.. plates.Concat(FireTraps.Jets.Select(j => (j, Middle))).Select((o, i) => new LiveWorldObject((uint)(0x80C3 + i), new WorldObject
				{
					MapId = Castle, DisplayId = o.Item1, PositionX = o.Item2.X, PositionY = o.Item2.Y, PositionZ = o.Item2.Z, SubOpcode = (uint)IirTypes.SimpleDynelFullUpdateIIR
				}))
			];
			return (zone, Player(zone, 2, Away), Player(zone, 3, Away));
		}

		private static WorldEntity Player(Zone zone, uint id, Vector3 at)
		{
			var player = new WorldEntity(id, Castle, true, $"P{id}", new RecordingNetworkClient(id)) { Vitals = EntityVitals.FromMax(1000, 0, 1000), Position = at };
			zone.Add(player);
			return player;
		}
	}
}
