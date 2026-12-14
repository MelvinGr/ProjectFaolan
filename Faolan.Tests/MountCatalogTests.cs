using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.GameServer.World;
using Microsoft.EntityFrameworkCore;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Constants;
using Faolan.Tests.Support;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Faolan.Tests
{
	// The summonable-mount protocol and the shipped mount catalog. The catalog is the `Mounts` table, lifted whole
	// from the client's own data (RDB spell field 186), so the identity half of this gate reads the committed
	// faolan.db.
	public class MountCatalogTests
	{
		[Fact]
		public void FadingBlackHorse_IsInTheShippedCatalog_WithItsCapturedCreatureId()
		{
			var mounts = ShippedMounts();

			// The two mount ids the NecroL80 mount/dismount captures show the client sending as the SummonMount
			// action's `from` word. 0x3E34F1's creature id is the one retail pushed in the frame-520 StatUpd
			// (stat 0x0BA = 0x00313C9B) - the capture and the client's own RDB catalog agreeing on the same number
			// from two directions is what makes the import a mirror of retail rather than a guess.
			Assert.Equal(("Fading Black Horse", 0x00313C9Bu), mounts[0x3E34F1u]);
			Assert.Equal(("Swift Fading Black Horse", 0x00313C9Fu), mounts[0x3E34F2u]);
		}

		[Fact]
		public void TheCatalog_IsTheWholeClientList_KeyedByTheSummonSpell()
		{
			var mounts = ShippedMounts();

			// 155 records of RDB type 1040005 carry field 186. All of them are here: a mount id is its summon
			// spell's record id, so nothing is dropped for want of a key.
			Assert.Equal(155, mounts.Count);

			// The creature id is not unique and must never be used as the key - two "Killer Rhino" summons name one
			// creature, and three "Ridden Death" summons name three different ones.
			Assert.True(mounts.Count > new HashSet<uint>(mounts.Values.Select(m => m.CreatureId)).Count);
		}

		// Every mount seats its rider with its own "Mounted" buff, which its summon spell names as the 24-hour one of
		// its two CastNano links (the other is the 1-second "Dismount" every mount shares). The client reads the steed
		// off that buff: Fading Black Horse's is the 0x31EB15 retail applied in the mount capture's frame 520, and a
		// Dapple Gray Horse given that same buff sticks at "Mounting".
		[Fact]
		public async Task EveryMount_ResolvesItsOwnRideBuff()
		{
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));

			Assert.Equal(MountCatalog.RideSpell >> 8, await repo.GetMountRideBuff(0x3E34F1u)); // Fading Black Horse
			Assert.Equal(3272182u, await repo.GetMountRideBuff(4076769u)); // Dapple Gray Horse -> "Mounted on dapple gray horse"

			var buffs = new List<uint>();
			foreach (var id in ShippedMounts().Keys)
				buffs.Add(await repo.GetMountRideBuff(id) ?? 0);
			Assert.DoesNotContain(0u, buffs);
			Assert.DoesNotContain(1335428u, buffs); // the shared "Dismount" link is never the ride buff
		}

		// The creature a mount seats its rider on is its ride buff's SummonMount element, not field 186: the eight Zath
		// mounts' field 186 is the spider's mesh file (5063383), on which the client sticks at "Mounting", and their
		// buffs name the spider monsterdata records. Every mount has at least one row.
		[Fact]
		public async Task EveryMount_SeatsTheCreatureItsRideBuffNames()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			var rows = await db.MountCreatures.AsNoTracking().OrderBy(c => c.MountId).ThenBy(c => c.Sequence).ToListAsync(ct);
			var byMount = rows.GroupBy(c => c.MountId).ToDictionary(g => g.Key, g => g.ToList());

			Assert.Equal(ShippedMounts().Keys.Order(), byMount.Keys.Order());
			Assert.Equal(3226779u, Assert.Single(byMount[0x3E34F1u]).CreatureId); // Fading Black Horse: the captured Mount stat
			Assert.Equal(5063455u, Assert.Single(byMount[5063599u]).CreatureId); // Shadow of Zath -> Spider_Mount

			// The size the client draws the creature at: 100 on the captured horse (frame 520's MountMonsterScale),
			// larger on the big beasts.
			Assert.Equal(100u, Assert.Single(byMount[0x3E34F1u]).Scale);
			Assert.Equal(200u, Assert.Single(byMount[5063599u]).Scale);
			Assert.DoesNotContain(rows, r => r.Scale == 0);
			Assert.Equal(5065540u, Assert.Single(byMount[5065538u]).CreatureId); // Light of Zath -> Spider_Mount_White

			// Blood of Zath picks by Basic Riding rank, one creature per tier.
			Assert.Equal(
				[(5069280u, null, 299900u), (5069281u, 299900u, 299901u), (5069282u, 299901u, 299902u), (5069221u, 299902u, null)],
				byMount[5069286u].Select(c => (c.CreatureId, c.RequiredFeatId, c.ExcludedFeatId)).ToArray<(uint, uint?, uint?)>());
		}

		[Theory]
		[InlineData(new uint[0], 5069280u)] // untrained -> basic speed
		[InlineData(new uint[] { 299900 }, 5069281u)] // Basic Riding 1 -> level-40 speed
		[InlineData(new uint[] { 299900, 299901 }, 5069282u)] // Basic Riding 2 -> level-80 speed
		[InlineData(new uint[] { 299900, 299901, 299902, 299903 }, 5069221u)] // past 299902 -> exotic speed
		public void PickCreature_FollowsTheRidingTiers(uint[] held, uint expected)
		{
			MountCreature[] bloodOfZath =
			[
				new() { Sequence = 0, CreatureId = 5069280, ExcludedFeatId = 299900 },
				new() { Sequence = 1, CreatureId = 5069281, RequiredFeatId = 299900, ExcludedFeatId = 299901 },
				new() { Sequence = 2, CreatureId = 5069282, RequiredFeatId = 299901, ExcludedFeatId = 299902 },
				new() { Sequence = 3, CreatureId = 5069221, RequiredFeatId = 299902 }
			];

			Assert.Equal(expected, MountService.PickCreature(bloodOfZath, held.ToHashSet()).CreatureId);
		}

		// A rider no row admits is a gap in the imported tiers: refused, not seated on another tier's creature.
		[Fact]
		public void PickCreature_RefusesARiderNoTierAdmits()
		{
			MountCreature[] trainedOnly =
			[
				new() { MountId = 5069286, Sequence = 0, CreatureId = 5069281, RequiredFeatId = 299900, ExcludedFeatId = 299901 },
				new() { MountId = 5069286, Sequence = 1, CreatureId = 5069221, RequiredFeatId = 299901 }
			];

			Assert.Throws<InvalidOperationException>(() => MountService.PickCreature(trainedOnly, new HashSet<uint>()));
		}

		[Fact]
		public void Quality_IsTheOnlyVariantDiscriminator_AndIsARarityLadder()
		{
			// No speed field distinguishes "Swift <horse>" from "<horse>": field 499 is the only field that differs,
			// and it is the same 0-indexed ItemQuality ladder an item template
			// carries. A Swift horse is Enchanted; its plain and Azure-barded twins carry no tier at all.
			var quality = ShippedQuality();
			Assert.Null(quality[0x3E34F1u]); // Fading Black Horse
			Assert.Equal(ItemQuality.Enchanted, quality[0x3E34F2u]); // Swift Fading Black Horse
			Assert.Null(quality[4076787u]); // Azure-barded Fading Black Horse

			// The ladder is sparse in exactly the way rarity is and a speed would not be: nothing is Superior, and
			// the top of it is the Legendary end of the mount store (Blood of Zath, Abomination of Selkhet).
			Assert.DoesNotContain(ItemQuality.Superior, quality.Values);
			Assert.Equal(ItemQuality.Legendary, quality[5069286u]); // Blood of Zath
		}

		[Fact]
		public void RideBuffPayload_ReproducesTheCapturedFrame520Blob()
		{
			// The verbatim 54-byte ride-buff payload from the mount capture (frame 520): duration@8 = 8_640_000 cs
			// (24 h), spell base 0x31EB15 @22, casting level 80, and the @46 u64 expiry stamp 0x1560F9BB. Now
			// constructed via MagicBuffDatas.Apply instead of a verbatim blob.
			//
			// That stamp is session state, not a catalog constant: 0x1560F9BB ms = 4.15 days of that retail server's
			// uptime, which is when the 24 h buff would have ended. It is passed in here because this test
			// reproduces one captured send; the live sender takes it from ServerUptimeClock.
			byte[] captured =
			[
				0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x83, 0xD6, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x31, 0xEB, 0x15, 0x00, 0x00, 0x00, 0x50,
				0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x50, 0x00, 0x00, 0x00, 0x00, 0x15, 0x60, 0xF9, 0xBB
			];

			Assert.Equal(captured, MagicBuffDataCodec.Build(MountCatalog.RideBuffPayload(MountCatalog.RideSpell >> 8, 80, 0x1560F9BB))); // the mount capture is a level-80 character
		}

		// (mount id -> name + creature id) straight out of the shipped game data.
		private static Dictionary<uint, (string Name, uint CreatureId)> ShippedMounts()
		{
			var rows = new Dictionary<uint, (string, uint)>();
			foreach (var (id, name, creature, _) in ReadCatalog())
				rows[id] = (name, creature);
			return rows;
		}

		private static Dictionary<uint, ItemQuality?> ShippedQuality()
		{
			var rows = new Dictionary<uint, ItemQuality?>();
			foreach (var (id, _, _, quality) in ReadCatalog())
				rows[id] = quality;
			return rows;
		}

		private static List<(uint Id, string Name, uint CreatureId, ItemQuality? Quality)> ReadCatalog()
		{
			using var con = new SqliteConnection($"Data Source={TestPaths.FaolanDb};Mode=ReadOnly");
			con.Open();
			using var cmd = con.CreateCommand();
			cmd.CommandText = "SELECT m.Id, s.Name, m.CreatureId, m.Quality FROM Mounts m JOIN Spells s ON s.Id = m.Id";
			using var r = cmd.ExecuteReader();
			var rows = new List<(uint, string, uint, ItemQuality?)>();
			while (r.Read())
				rows.Add(((uint)r.GetInt64(0), r.GetString(1), (uint)r.GetInt64(2), r.IsDBNull(3)
					? null
					: (ItemQuality)r.GetInt64(3)));

			return rows;
		}
	}
}
