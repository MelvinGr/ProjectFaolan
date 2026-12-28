using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// The world-object geometry record's six-word "node" is a standing particle effect and where it stands, not kd-tree
	// geometry:
	//
	//     [effect] [x*100] [y*100] [z*100] [0] [attractor]
	//
	// Attractor 34/35 hangs the effect on a bone and leaves the position zero; attractor 0 stands it free at the position.
	public class WorldObjectParticleNodeTests
	{
		// The client's attachment-point values, shared with SimpleDynelVisualChangeCodec.StartParticleEffect's
		// `attractor` slot, where 0 means "free-standing at the given position".
		private static readonly uint[] Attractors = [34, 35];

		private const uint OneCentimetre = 0x3F800000; // 1.0f
		private const uint HeroPlateau = 0x42F00000; // 120.0f

		[Fact]
		public async Task ANodeIsSixWords()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var byObject = await db
				.WorldObjectWords.AsNoTracking()
				.Where(w => w.Kind == WorldObjectWordKind.GeometryNode)
				.GroupBy(w => w.WorldObjectId)
				.Select(g => new { g.Key, Count = g.Count() })
				.ToListAsync(TestContext.Current.CancellationToken);

			Assert.NotEmpty(byObject);
			Assert.All(byObject, o => Assert.Equal(0, o.Count % 6));
		}

		// Ordinal 0 is the effect. Every shipped value was checked against the client's own RDB and resolves to a
		// 1010207 (particle-effect) record - that check needs the RDB, so what is gated here is the shape: the ids
		// are large, distinct, and none of them is a small enum-looking number that would suggest something else. The
		// smallest shipped id is Kheshatta's Kaphil Bloom effect 486316, a local 1010207 record (`--report rdb-id`).
		[Fact]
		public async Task TheEffectSlot_HoldsResourceIds_NotSmallEnums()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var effects = await Slot(db, 0).ToListAsync(TestContext.Current.CancellationToken);

			Assert.NotEmpty(effects);
			Assert.All(effects, e => Assert.True(e >= 100_000, $"effect id {e} is too small to be an RDB resource id"));
		}

		// Ordinals 1-3 are a position in centimetres. With attractor 0 it is a point in the world; the shipped free-standing
		// one (the map 3020 "Bounty Hunter Contract") names a point a few metres from its object. An attached node leaves it
		// zero, except the AnimateArtifact objects on Thoth-Amon's upper floor, which carry an offset of (0, 1, 0), and map
		// 1070's "Hero Plateau", which carries (0, 0, 120).
		[Fact]
		public async Task ANode_HangsOnABone_OrStandsNearItsObject()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var nodes = (await db.WorldObjectWords.AsNoTracking()
					.Where(w => w.Kind == WorldObjectWordKind.GeometryNode)
					.ToListAsync(TestContext.Current.CancellationToken))
				.GroupBy(w => (w.WorldObjectId, Node: w.Ordinal / 6))
				.Select(g => (g.Key.WorldObjectId, Words: g.OrderBy(w => w.Ordinal).Select(w => w.Value).ToArray()))
				.ToList();
			var free = nodes.Where(n => n.Words[5] == 0).ToList();

			Assert.NotEmpty(free);
			Assert.All(nodes.Except(free), n =>
			{
				Assert.Contains(n.Words[5], Attractors);
				Assert.Contains(n.Words[1..4], new uint[][] { [0, 0, 0], [0, OneCentimetre, 0], [0, 0, HeroPlateau] });
			});

			foreach (var (id, words) in free)
			{
				var o = await db.WorldObjects.AsNoTracking().SingleAsync(x => x.Id == id, TestContext.Current.CancellationToken);
				var effect = new Vector3(Metres(words[1]), Metres(words[2]), Metres(words[3]));
				Assert.InRange(Vector3.Distance(effect, new Vector3(o.PositionX, o.PositionY, o.PositionZ)), 0f, 10f);
			}

			static float Metres(uint word) => BitConverter.UInt32BitsToSingle(word) / 100f;
		}

		// Ordinal 4 is unnamed because it is zero in every node. A capture that fills it is what would name it.
		[Fact]
		public async Task TheFourthWord_IsStillAllZero()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var values = await Slot(db, 4).Distinct().ToListAsync(TestContext.Current.CancellationToken);

			Assert.Equal([0u], values);
		}

		// The attractor is constant per effect on one mesh, which a coordinate could not be. The attachment point
		// belongs to the mesh the effect hangs on, not to the effect: 3139195 hangs on 34 on the Intriguing Note mesh
		// (1010030:3761257) and on 35 on Kheshatta's Skeleton Key Piece mesh (1010030:238270). This is a
		// reason the slot is what it is called.
		[Fact]
		public async Task EachEffect_AlwaysHangsOnTheSameAttractor_OfOneMesh()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var words = await db
				.WorldObjectWords.AsNoTracking()
				.Where(w => w.Kind == WorldObjectWordKind.GeometryNode && (w.Ordinal % 6 == 0 || w.Ordinal % 6 == 5))
				.ToListAsync(TestContext.Current.CancellationToken);
			var meshes = await db
				.WorldObjects.AsNoTracking()
				.Select(o => new { o.Id, o.GeometryAssetType, o.GeometryAssetId })
				.ToDictionaryAsync(o => o.Id, o => (o.GeometryAssetType, o.GeometryAssetId), TestContext.Current.CancellationToken);

			var pairs = words
				.GroupBy(w => (w.WorldObjectId, Node: w.Ordinal / 6))
				.Where(g => g.Count() == 2)
				.Select(g => (
					Effect: g.First(w => w.Ordinal % 6 == 0).Value,
					Mesh: meshes[g.Key.WorldObjectId],
					Attractor: g.First(w => w.Ordinal % 6 == 5).Value))
				.ToList();

			Assert.NotEmpty(pairs);
			foreach (var hung in pairs.GroupBy(p => (p.Effect, p.Mesh)))
				Assert.True(hung.Select(p => p.Attractor).Distinct().Count() == 1,
					$"effect {hung.Key.Effect} on mesh {hung.Key.Mesh} hangs on {hung.Select(p => p.Attractor).Distinct().Count()} different attractors - it is not an attachment point after all");
		}

		private static IQueryable<uint> Slot(DatabaseContext db, int ordinal)
		{
			return db.WorldObjectWords.AsNoTracking()
				.Where(w => w.Kind == WorldObjectWordKind.GeometryNode && w.Ordinal % 6 == ordinal)
				.Select(w => w.Value);
		}
	}
}
