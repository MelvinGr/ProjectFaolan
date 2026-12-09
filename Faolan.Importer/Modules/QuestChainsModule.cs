using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Importer.Captures;
using Faolan.Importer.Cli;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     A quest's chain successor (<see cref="QuestDefinition.NextQuestId" />), read off the captures where retail
	///     supersedes one step of a quest line with the next: the step's <c>QuestIIR</c> completed and the next step's
	///     <c>QuestFullUpdateIIR</c> in the same server frame or the one directly after it.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Treading Lightly is the shape: the third Spool of Thread satisfies 14014 "Sassan's Hut", and the frame that
	///         completes it grants 14024 "Return to Sassan" (a level 5-10 bear shaman capture). Without the link the
	///         server takes 14014 for the chain end and finishes the line on the pickup.
	///     </para>
	///     <para>
	///         Some successors arrive one frame later: the seventh Sparkling Blue Stone completes 13029 and the next
	///         frame grants 13030 "Stones for Ale" (both captures that finish it, a level 15-17 barbarian and a 5-10 bear
	///         shaman), so a completion is matched in its own frame and the one directly after.
	///     </para>
	///     <para>
	///         Both quests must belong to the same quest line, which keeps out a new quest an NPC hands over in the burst
	///         that closes an unrelated one. It fills an empty column and never overwrites one, so the hand-set chains in
	///         <c>QuestGoalWiring</c> and any editor change stand; a capture that disagrees with a present value is
	///         printed. Each link is printed so it can be checked by eye.
	///     </para>
	/// </remarks>
	public sealed class QuestChainsModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Captures;
		public bool InDefaultSet => false;

		public string Description => "A quest's chain successor (completed and the next step granted in one server frame), filled where empty, opt-in.";
		public string Name => "quest-chains";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var quests = await ctx.Db.Set<QuestDefinition>().ToDictionaryAsync(q => q.QuestId);

			var seen = new Dictionary<(uint From, uint To), int>();
			foreach (var capture in ctx.Captures)
			{
				var frame = -1;
				var completed = new List<uint>();
				var previous = new List<uint>();
				foreach (var p in capture.Packets)
				{
					if (!p.IsDownload || !p.IsIirCarrier)
						continue;

					if (p.Frame != frame)
					{
						// Only the frame directly before stays matchable: retail grants some successors one frame after
						// the completion, never later.
						previous.Clear();
						if (p.Frame == frame + 1)
							previous.AddRange(completed);
						completed.Clear();
						frame = p.Frame;
					}

					if (p.SubOpcode == QuestCodec.Opcode && p.TryParse(QuestCodec.Parse, out var state) && state.State == QuestCodec.StateCompleted)
						completed.Add(state.QuestId);
					else if (p.SubOpcode == QuestFullUpdateCodec.Opcode && QuestFullUpdates.TryReadQuestId(p.Record, out var granted) && quests.TryGetValue(granted, out var next))
						foreach (var from in completed.Concat(previous))
							if (from != granted && quests.TryGetValue(from, out var prev) && prev.QuestLineId == next.QuestLineId)
								seen[(from, granted)] = seen.GetValueOrDefault((from, granted)) + 1;
				}
			}

			int linked = 0, kept = 0;
			foreach (var group in seen.GroupBy(s => s.Key.From))
			{
				var quest = quests[group.Key];
				if (group.Count() > 1)
				{
					ctx.Out.WriteLine($"  quest {quest.QuestId} \"{quest.Name}\" is followed by {string.Join(", ", group.Select(g => g.Key.To))} in different captures; left alone.");
					continue;
				}

				var (to, count) = (group.First().Key.To, group.First().Value);
				if (quest.NextQuestId is { } present)
				{
					if (present != to)
						ctx.Out.WriteLine($"  quest {quest.QuestId} already chains to {present}; a capture shows {to}, kept.");
					kept++;
					continue;
				}

				quest.NextQuestId = to;
				linked++;
				ctx.Out.WriteLine($"  quest {quest.QuestId} \"{quest.Name}\" -> {to} \"{quests[to].Name}\" (line {quest.QuestLineId}, seen {count}x)");
			}

			await ctx.Db.SaveChangesAsync();
			return new ImportResult($"{seen.Count} supersession(s) in the captures: {linked} newly linked, {kept} already linked.");
		}
	}
}
