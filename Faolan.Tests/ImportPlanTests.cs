using System.Collections.Generic;
using System.Linq;
using Faolan.Importer.Cli;
using Faolan.Importer.Modules;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The order a run plans its modules in. A module that reads rows another one writes runs after it, or a full
	///     import adds those rows only on its next run, and a re-run of the same corpus is no longer a no-op.
	/// </summary>
	public class ImportPlanTests
	{
		// spell-effects resolves a summon's creature against the NPC templates, and npcs stores the templates its harvest
		// first sees: the Eunuch summon (4999940) resolved only on a second run while spell-effects ran first.
		[Fact]
		public void TheDefaultRun_PlansSpellEffectsAfterNpcs()
		{
			var plan = Names(ModuleRegistry.Plan(ModuleRegistry.DefaultSet));

			Assert.True(plan.IndexOf("npcs") < plan.IndexOf("spell-effects"), string.Join(" -> ", plan));
		}

		// RunsAfter orders, it does not pull in: spell-effects reads only the database and still runs without captures.
		[Fact]
		public void OnlySpellEffects_PlansNoCaptureModule()
		{
			Assert.Equal(new[] { "spell-effects" }, Names(ModuleRegistry.Plan([new SpellEffectsModule()])));
		}

		// The variant split prefers the gate of a quest whose goal targets the NPC, and quest-wiring resolves most goal
		// targets; a root keeps its trigger object only when world-objects stored it. Calleo's 13887 roots were added only
		// on a second run while conversations ran before both.
		[Fact]
		public void TheDefaultRun_PlansConversationsAfterQuestWiringAndWorldObjects()
		{
			var plan = Names(ModuleRegistry.Plan(ModuleRegistry.DefaultSet));

			Assert.True(plan.IndexOf("quest-wiring") < plan.IndexOf("conversations"), string.Join(" -> ", plan));
			Assert.True(plan.IndexOf("world-objects") < plan.IndexOf("conversations"), string.Join(" -> ", plan));
		}

		// Every module a plan orders against is a registered one, so a renamed module fails here rather than silently
		// dropping the order.
		[Fact]
		public void EveryRunsAfter_NamesARegisteredModule()
		{
			Assert.All(ModuleRegistry.All.SelectMany(m => m.RunsAfter), name => Assert.NotNull(ModuleRegistry.Find(name)));
		}

		private static List<string> Names(IEnumerable<IImportModule> plan)
		{
			return plan.Select(m => m.Name).ToList();
		}
	}
}
