using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Rdb;
using Faolan.GameServer.Combat;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// What a barbarian stance's procs put on the player, read off the seed: the buffs a stance takes with it when it ends
	// (StanceService.PlanPress, BuffService.EndProcProducts).
	public class StanceProcProductsTests
	{
		private const uint BloodRage = 1093373;
		private const uint Reaver = 1093353;

		private static async Task<HashSet<uint>> ProductsOf(uint stance)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			var procs = await db.SpellProcs.AsNoTracking().Where(p => p.SpellId == stance).ToListAsync(ct);
			var carriers = procs.Select(p => p.SelfSpellId).OfType<uint>().Distinct().ToList();
			var edges = await db.SpellAreaEffects.AsNoTracking().Where(a => carriers.Contains(a.SpellId)).ToListAsync(ct);
			var chains = carriers.ToDictionary(c => c, IReadOnlyList<uint> (c) => edges
				.Where(a => a.SpellId == c && !GameActionTypes.AreaTargetKinds.Contains(a.Kind))
				.Select(a => a.EffectSpellId).ToList());

			return BuffService.ProcProducts(stance, procs, chains);
		}

		// The buffs retail ended on a switch are among the left stance's products.
		// [V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr7540 Reaver 1093356, fr11557 Blood Rage 1093380]
		[Fact]
		public async Task TheBuffsRetailEndedOnASwitch_AreTheLeftStancesProducts()
		{
			var bloodRage = await ProductsOf(BloodRage);
			var reaver = await ProductsOf(Reaver);

			Assert.Contains(1093380u, bloodRage);
			Assert.Contains(1093356u, reaver);
			Assert.Superset(new HashSet<uint> { 1093375, 1093379, 1093380, 1093382 }, bloodRage);
			Assert.Superset(new HashSet<uint> { 1093355, 1093356, 1093357, 1093358 }, reaver);
		}

		// A switch ends the left stance's products after entering the other, so the two sets must not meet, and neither
		// holds a stance buff itself.
		[Fact]
		public async Task TheTwoStancesProducts_AreDisjoint_AndHoldNoStance()
		{
			var bloodRage = await ProductsOf(BloodRage);
			var reaver = await ProductsOf(Reaver);

			Assert.Empty(bloodRage.Intersect(reaver));
			Assert.DoesNotContain(BloodRage, bloodRage.Concat(reaver));
			Assert.DoesNotContain(Reaver, bloodRage.Concat(reaver));
		}
	}
}
