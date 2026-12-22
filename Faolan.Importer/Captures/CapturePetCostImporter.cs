using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Importer.Extractors;
using Faolan.Importer.Modules;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Captures
{
	/// <summary>
	///     A summon's pet-point cost as retail states it on the wire, where it differs from the RDB's <c>pointCost</c>.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The cost goes on the wire twice (the PetIIR owner-assign's <c>f2</c> and the pet's own <c>PetPoints</c>
	///         stat), and the server holds the owner to its cap with it, so the wire is the authority. The RDB's summon
	///         params mostly agree, but not on the demonologist's demons: every captured Demon Avenger, Familiar and
	///         Warlord, and every Cacodemon, is assigned at 4 while the params say 1.
	///     </para>
	///     <para>
	///         The cost is decided per summon script (<see cref="Spell.SummonSpawnHash" />), not per spell. Spells
	///         sharing a script share their pet (<c>GGDI</c> on every Mutilator spell) or their family: all five
	///         demons, Cacodemon and Corrupt Soul run <c>8S9B</c>. So a script whose captured assigns all state one
	///         cost gives it to every spell that runs it, the uncaptured ones included (Demon Guardian, Demon Slave,
	///         Corrupt Soul). A script whose assigns disagree keeps the RDB value and is reported: Slaughter Wraith is
	///         assigned at 6 twice and at 0 twelve times.
	///     </para>
	///     <para>
	///         Only a cost the RDB states above 0 is corrected. A free summon can run a costed pet's script - the
	///         Mutilator's <c>GGDI</c> also backs the free <c>DEBUGONLY - summon max pets</c> - and an assign does not
	///         say which spell summoned its pet, so a free spell (0, or no cost at all) keeps what it states.
	///     </para>
	///     <para>
	///         A spell's pet is the creature it is named after (<see cref="SpellEffectsModule.PetNameOf" />), and an
	///         assign names its pet only by handle, so the creature comes from the same capture's spawn of that
	///         handle. Only combat assigns count: a social pet's triple carries no cost.
	///     </para>
	/// </remarks>
	public static class CapturePetCostImporter
	{
		/// <summary>One captured combat owner-assign: the creature bound, and the cost its triple states.</summary>
		public readonly record struct AssignSample(string Creature, uint Cost);

		/// <summary>A spell whose captured cost differs from the one it holds.</summary>
		public readonly record struct CostChange(uint SpellId, string SpawnHash, uint? From, uint To, int Assigns);

		/// <summary>A summon script whose captured assigns state more than one cost; its spells are left alone.</summary>
		public readonly record struct Disagreement(string SpawnHash, IReadOnlyDictionary<uint, int> AssignsByCost);

		/// <summary>Every combat owner-assign in one capture whose pet's spawn names its creature.</summary>
		public static IEnumerable<AssignSample> Extract(IReadOnlyList<CapturedPacket> packets)
		{
			var nameOf = new Dictionary<uint, string>();
			foreach (var e in NpcSpawnExtractor.Extract(packets))
			{
				if (e.Name != null)
					nameOf[e.Handle] = e.Name;
			}

			foreach (var p in packets)
			{
				if (p is not { IsIirCarrier: true, SubOpcode: PetCodec.Opcode })
					continue;

				if (!p.TryParse(PetCodec.Parse, out var pet) || pet.Mode != PetCodec.ModeAssign || pet.Kind.F1 == PetBindings.SocialKind.F1)
					continue;

				if (nameOf.TryGetValue(pet.Pet, out var creature))
					yield return new AssignSample(creature, pet.Kind.F2);
			}
		}

		/// <summary>
		///     The cost changes the captured assigns call for, over the costed summon spells: per summon script, one
		///     agreed cost goes to every spell running it.
		/// </summary>
		public static (IReadOnlyList<CostChange> Changes, IReadOnlyList<Disagreement> Disagreements) Resolve(IEnumerable<AssignSample> samples, IEnumerable<Spell> summonSpells)
		{
			var costsOf = samples.GroupBy(s => s.Creature, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(g => g.Key, g => g.Select(s => s.Cost).ToList(), StringComparer.OrdinalIgnoreCase);

			var changes = new List<CostChange>();
			var disagreements = new List<Disagreement>();
			foreach (var script in summonSpells.Where(s => s is { SummonSpawnHash: not null, SummonPointCost: > 0 }).GroupBy(s => s.SummonSpawnHash!).OrderBy(g => g.Key, StringComparer.Ordinal))
			{
				var captured = script.Select(s => SpellEffectsModule.PetNameOf(s.Name ?? ""))
					.Distinct(StringComparer.OrdinalIgnoreCase)
					.SelectMany(creature => costsOf.GetValueOrDefault(creature) ?? [])
					.ToList();
				if (captured.Count == 0)
					continue;

				var byCost = captured.GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
				if (byCost.Count > 1)
				{
					disagreements.Add(new Disagreement(script.Key, byCost));
					continue;
				}

				var cost = byCost.Keys.Single();
				foreach (var spell in script.Where(s => s.SummonPointCost != cost).OrderBy(s => s.Id))
					changes.Add(new CostChange(spell.Id, script.Key, spell.SummonPointCost, cost, captured.Count));
			}

			return (changes, disagreements);
		}

		/// <summary>Applies <see cref="Resolve" /> to the catalog's summon spells.</summary>
		public static async Task<(int Assigns, IReadOnlyList<CostChange> Changes, IReadOnlyList<Disagreement> Disagreements)> ImportAsync(IDatabaseContext db,
			IEnumerable<IReadOnlyList<CapturedPacket>> captures)
		{
			var samples = captures.SelectMany(Extract).ToList();
			var spells = await db.Spells.Where(s => s.SummonSpawnHash != null && s.SummonPointCost > 0).ToListAsync();
			var (changes, disagreements) = Resolve(samples, spells);

			var byId = spells.ToDictionary(s => s.Id);
			foreach (var change in changes)
				byId[change.SpellId].SummonPointCost = change.To;

			await db.SaveChangesAsync();
			return (samples.Count, changes, disagreements);
		}
	}
}
