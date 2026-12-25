using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Constants;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Extractors
{
	/// <summary>How often a captured kill of one NPC type did, or did not, advance one quest goal.</summary>
	/// <param name="Kills">Kills followed on the wire by the goal's tick.</param>
	/// <param name="Uncounted">Kills between two ticks of the goal, when it was certainly open, that brought none.</param>
	public sealed record QuestKillCredit(uint QuestId, uint GoalId, uint TemplateId, string Name, int Kills, int Uncounted);

	/// <summary>
	///     Pairs each <c>QuestGoalIIR</c> tick with the NPC death it was sent for, so the creature types a kill objective
	///     counts can be read off the captures even when the goal names only a category.
	/// </summary>
	/// <remarks>
	///     Retail sends the tick in the kill's own burst, before that creature's LimboDeath record: the tick, the chain
	///     count, the corpse pose, then the death. So a tick belongs to the first death after it, inside
	///     <see cref="Window" />. Two creatures killed by one blow send tick, death, tick, death, which is why a goal's
	///     next tick ends the search for the one before it.
	/// </remarks>
	public static class QuestKillCreditExtractor
	{
		/// <summary>Ticks of <see cref="CapturedPacket.Ticks" /> (100 ns) between a goal's tick and its creature's death: 0.5 s.</summary>
		public const long Window = 5_000_000;

		private const uint DeathBehaviorId = 0x0000001F;
		private const ushort DeathSeq = 0x0004;

		public static List<QuestKillCredit> Extract(IReadOnlyList<CapturedPacket> packets)
		{
			var updates = new List<(int At, long Time, uint QuestId, uint GoalId)>();
			var dying = new List<(int At, long Time, uint Handle)>();
			for (var i = 0; i < packets.Count; i++)
			{
				var p = packets[i];
				if (p is not { IsIirCarrier: true })
					continue;

				if (p.SubOpcode == QuestGoalCodec.Opcode && p.TryParse(QuestGoalCodec.Parse, out var goal) && goal.Update != QuestGoalUpdate.Advanced)
					updates.Add((i, p.Ticks, goal.QuestId, goal.GoalId));
				else if (p is { IsDownload: true, SubOpcode: BehaviorControlCenterCodec.Opcode } && p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc)
				         && bcc is { Seq: DeathSeq, BehaviorId: DeathBehaviorId } && bcc.Actor < EntityHandles.CharacterInstanceBase)
					dying.Add((i, p.Ticks, bcc.Actor));
			}

			if (updates.Count == 0 || dying.Count == 0)
				return [];

			// Handles are recycled, so a death is the creature of the latest spawn before it.
			var spawns = NpcSpawnExtractor.Extract(packets).Where(s => s.TemplateId != 0).OrderBy(s => s.SourceIndex).ToLookup(s => s.Handle);
			var deaths = dying.Select(d => (d.At, d.Time, Npc: spawns[d.Handle].LastOrDefault(s => s.SourceIndex <= d.At))).ToList();

			var credits = new List<QuestKillCredit>();
			foreach (var goal in updates.GroupBy(u => (u.QuestId, u.GoalId)))
			{
				var ticks = goal.OrderBy(u => u.At).ToList();
				var counted = new HashSet<int>();
				for (var t = 0; t < ticks.Count; t++)
				{
					var until = t + 1 < ticks.Count ? ticks[t + 1].At : int.MaxValue;
					var at = deaths.FindIndex(d => d.At > ticks[t].At && d.At < until && d.Time - ticks[t].Time <= Window);
					if (at >= 0)
						counted.Add(at);
				}

				if (counted.Count == 0)
					continue; // not a goal kills advance

				var (first, last) = (counted.Min(), counted.Max());
				credits.AddRange(deaths
					.Select((d, i) => (d.Npc, Index: i, Counted: counted.Contains(i)))
					.Where(d => d.Npc != null && d.Index >= first && d.Index <= last)
					.GroupBy(d => d.Npc!.TemplateId)
					.Select(g => new QuestKillCredit(goal.Key.QuestId, goal.Key.GoalId, g.Key, g.First().Npc!.Name, g.Count(d => d.Counted), g.Count(d => !d.Counted))));
			}

			return credits;
		}

		/// <summary>Sums the credits of several captures per goal and NPC type.</summary>
		public static List<QuestKillCredit> Merge(IEnumerable<QuestKillCredit> credits)
		{
			return credits
				.GroupBy(c => (c.QuestId, c.GoalId, c.TemplateId))
				.Select(g => g.First() with { Kills = g.Sum(c => c.Kills), Uncounted = g.Sum(c => c.Uncounted) })
				.OrderBy(c => c.QuestId).ThenBy(c => c.GoalId).ThenBy(c => c.TemplateId)
				.ToList();
		}
	}
}
