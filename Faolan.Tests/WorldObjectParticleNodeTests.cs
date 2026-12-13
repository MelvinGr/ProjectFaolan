using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// The world-object geometry record's six-word "node" is a standing particle effect and the bone it hangs on
	//, not kd-tree geometry:
	//
	//     [effect] [0] [0] [0] [0] [attractor]
	//
	// These gates pin the two words that are named, and - just as importantly - that the other four are still
	// zero. The moment a capture lands one that is not, the middle of this record becomes decidable and the
	// `[V0:]` on it can go; until then, naming those four would be inventing their order.
	public class WorldObjectParticleNodeTests
	{
		// The client's attachment-point values, shared with SimpleDynelVisualChangeCodec.StartParticleEffect's
		// `attractor` slot. 0 there means "free-standing at the given position"; a node always attaches.
		private static readonly uint[] Attractors = [34, 35];

		// The one shipped node that breaks the `[effect] [0] [0] [0] [0] [attractor]` shape: the map 3020 "Bounty Hunter
		// Contract" carries three floats in ordinals 1-3 and attractor 0. It is exempt from the middle-four and attractor
		// gates until its layout is decoded. Open work tracked in #81.
		private const uint UndecodedNodeObjectId = 1105654763;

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

		// The middle four are zero throughout, which is exactly why the rotation/offset order cannot be settled.
		[Theory]
		[InlineData(1)]
		[InlineData(2)]
		[InlineData(3)]
		[InlineData(4)]
		public async Task TheMiddleFour_AreStillAllZero(int ordinal)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var values = await Slot(db, ordinal, UndecodedNodeObjectId).Distinct().ToListAsync(TestContext.Current.CancellationToken);

			Assert.Equal([0u], values);
		}

		// Ordinal 5 is the attractor, and this is the evidence for it: it takes exactly the client's two non-zero
		// attachment-point values and nothing else. A coordinate would not be confined to two integers.
		[Fact]
		public async Task TheAttractorSlot_TakesOnlyTheClientsAttachmentPoints()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var values = await Slot(db, 5, UndecodedNodeObjectId).Distinct().ToListAsync(TestContext.Current.CancellationToken);

			Assert.NotEmpty(values);
			Assert.All(values, v => Assert.Contains(v, Attractors));
		}

		// ...and it is constant per effect on one mesh, which a coordinate could not be either. The attachment point
		// belongs to the mesh the effect hangs on, not to the effect: 3139195 hangs on 34 on the Intriguing Note mesh
		// (1010030:3761257) and on 35 on Kheshatta's Skeleton Key Piece mesh (1010030:238270). This is the second,
		// independent reason the slot is what it is called.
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

		private static IQueryable<uint> Slot(DatabaseContext db, int ordinal, uint? exceptObjectId = null)
		{
			return db.WorldObjectWords.AsNoTracking()
				.Where(w => w.Kind == WorldObjectWordKind.GeometryNode && w.Ordinal % 6 == ordinal && w.WorldObjectId != exceptObjectId)
				.Select(w => w.Value);
		}
	}
}
