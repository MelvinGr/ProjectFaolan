using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Quest;
using Faolan.Importer.Captures;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Cli
{
	/// <summary>
	///     <c>--report quest-offer-levels</c>: every quest offer retail put on screen, by the player's level minus the
	///     quest's - the evidence for holding back an offer by level.
	/// </summary>
	/// <remarks>
	///     An offer is an option of a captured <c>KnubotAnswerList</c> (the menu on screen) that leads to a quest grant
	///     in the shipped dialogue graph of that NPC: every grant below the option's branches, followed through any option
	///     but "Goodbye" (the server's <c>OptionGrants</c>). The menu names the talking player's instance, and the level is
	///     that player's own, off their spawn and their level-ups. The quest's level is <c>QuestDefinition.Level</c>.
	///     <para>
	///         The gate hides an option when every quest it leads to is one <see cref="QuestOfferBand.JudgedLevels" />
	///         judges and sits above <see cref="QuestOfferBand.Above" />. An observation is counted once per (player, NPC, option,
	///         player level). The report prints the delta table, then every option retail showed that the gate would hide.
	///     </para>
	/// </remarks>
	public static partial class ReportCli
	{
		private static async Task QuestOfferLevels(IReadOnlyList<NamedCapture> captures)
		{
			await using var db = OpenDb();
			var nodeNpc = await db.ConversationNodes.AsNoTracking().ToDictionaryAsync(n => n.Id, n => n.NpcTemplateId);
			var graphs = (await db.ConversationEdges.AsNoTracking().ToListAsync())
				.GroupBy(e => nodeNpc.GetValueOrDefault(e.FromNodeId))
				.ToDictionary(g => g.Key, g => g.ToList());
			var quests = await db.QuestDefinitions.AsNoTracking().ToDictionaryAsync(q => q.QuestId);
			var lineNames = await db.QuestLines.AsNoTracking().ToDictionaryAsync(l => l.QuestLineId, l => l.Name);
			var lines = quests.Values.ToDictionary(q => q.QuestId,
				q => (QuestLineMembership?)new QuestLineMembership(q.QuestId, q.QuestLineId, q.Level, q.JournalSequence, lineNames.GetValueOrDefault(q.QuestLineId)));
			var judged = QuestOfferBand.JudgedLevels(quests.Values, lines);

			var seen = new HashSet<(string, uint, uint, uint, int)>();
			var offers = new List<(string Capture, uint Npc, uint Option, int Player, uint[] Grants)>();
			var granted = new List<(string Capture, uint Quest, int Player)>();
			int menus = 0, noLevel = 0, noTemplate = 0;
			foreach (var c in captures)
			{
				var level = new Dictionary<uint, int>();
				var template = new Dictionary<uint, uint>();
				var questsSeen = new HashSet<uint>();
				(uint Player, int At) talker = (0, int.MinValue);
				for (var index = 0; index < c.Packets.Count; index++)
				{
					var p = c.Packets[index];
					if (!p.IsIirCarrier || !p.IsDownload)
						continue;

					switch (p.SubOpcode)
					{
						case SimpleCharFullUpdateCodec.Opcode:
							if (p.TryParse(SimpleCharFullUpdateCodec.Parse, out var spawn) && spawn.Character != null)
							{
								if (spawn.Character.Stats?.Level is > 0 and var lvl)
									level[spawn.Handle] = (int)lvl;
								if (spawn.Character.npc_stats is { TemplateId: > 0 } npc)
									template[spawn.Handle] = npc.TemplateId;
							}

							continue;

						case NewLevelCodec.Opcode:
							if (p.TryParse(NewLevelCodec.Parse, out var up))
								level[up.Instance] = (int)up.NewLevel;
							continue;

						case QuestFullUpdateCodec.Opcode:
							// A quest's first full-update in the capture, shortly after a menu, is the grant that menu led to
							// (the rule ConversationExtractor applies); its player is the one the menu was shown to.
							if (QuestFullUpdates.TryReadQuestId(p.Record, out var questId) && questsSeen.Add(questId) &&
							    index - talker.At <= OfferGrantWindowPackets && level.TryGetValue(talker.Player, out var grantLevel))
								granted.Add((c.Name, questId, grantLevel));
							continue;

						case ConversationScreenDecoder.AnswerList:
							if (!p.TryParse(KnubotCodec.Parse, out var record) || record is not KnubotAnswerListIIR list)
								continue;

							menus++;
							talker = (list.PlayerInstance, index);
							if (!level.TryGetValue(list.PlayerInstance, out var playerLevel))
							{
								noLevel++;
								continue;
							}

							if (!template.TryGetValue(list.NpcHandle, out var npcTemplate) || !graphs.TryGetValue(npcTemplate, out var graph))
							{
								noTemplate++;
								continue;
							}

							foreach (var option in list.Strings.Select(OptionIdOf).Where(o => o != 0))
							{
								if (!seen.Add((c.Name, list.PlayerInstance, npcTemplate, option, playerLevel)))
									continue;

								var grants = NpcOptionGrants(graph, option);
								if (grants.Count > 0)
									offers.Add((c.Name, npcTemplate, option, playerLevel, [.. grants]));
							}

							continue;
					}
				}
			}

			Console.WriteLine($"quest-offer-levels: {captures.Count} capture(s), {menus:N0} menu(s) on screen; {noLevel:N0} without the player's level, "
			                  + $"{noTemplate:N0} from an NPC with no shipped graph. {offers.Count:N0} distinct offer(s) that lead to a quest.\n");

			// The lowest-level chain-start quest an offer leads to decides whether the gate keeps it.
			var scored = offers.Select(o =>
			{
				var heads = o.Grants.Where(q => judged.GetValueOrDefault(q) > 0).ToArray();
				var onlyHeads = heads.Length == o.Grants.Length;
				var minLevel = heads.Length > 0 ? heads.Min(q => (int)judged[q]) : 0;
				var hidden = onlyHeads && o.Grants.All(q => QuestOfferBand.Above((uint)o.Player, judged[q]));
				return (Offer: o, OnlyHeads: onlyHeads, Delta: heads.Length > 0 ? o.Player - minLevel : (int?)null, Hidden: hidden);
			}).ToList();

			Console.WriteLine("Offers whose quests the gate all judges (QuestOfferBand.JudgedLevels) and state a level,");
			Console.WriteLine("by player level - lowest quest level:");
			Console.WriteLine($"  {"delta",6} {"offers",7}");
			foreach (var g in scored.Where(s => s.OnlyHeads && s.Delta != null).GroupBy(s => s.Delta!.Value).OrderBy(g => g.Key))
				Console.WriteLine($"  {g.Key,6} {g.Count(),7}{(-g.Key > QuestOfferBand.AbovePlayer ? "   <- above the band" : "")}");

			var mixed = scored.Count(s => !s.OnlyHeads);
			Console.WriteLine($"\n{mixed:N0} offer(s) lead to a quest the gate does not judge, which it never hides.");

			Console.WriteLine("\nQuests granted in a conversation that the gate judges and that state a level, by player level - quest level:");
			Console.WriteLine($"  {"delta",6} {"grants",7}");
			var heads = granted.Where(g => judged.GetValueOrDefault(g.Quest) > 0)
				.Select(g => (g.Capture, g.Quest, g.Player, Delta: g.Player - (int)judged[g.Quest])).ToList();
			foreach (var g in heads.GroupBy(g => g.Delta).OrderBy(g => g.Key))
				Console.WriteLine($"  {g.Key,6} {g.Count(),7}{(-g.Key > QuestOfferBand.AbovePlayer ? "   <- above the band" : "")}");
			Console.WriteLine($"  ({granted.Count - heads.Count} grant(s) of a quest the gate does not judge.)");
			foreach (var g in heads.Where(g => -g.Delta > QuestOfferBand.AbovePlayer).OrderBy(g => g.Delta))
				Console.WriteLine($"  granted above the band: {g.Quest} {quests[g.Quest].Name} (L{quests[g.Quest].Level}) at player L{g.Player} - {g.Capture}");

			var hiddenOffers = scored.Where(s => s.Hidden).ToList();
			Console.WriteLine($"\n--- offers retail showed that the gate would hide: {hiddenOffers.Count} ---");
			foreach (var s in hiddenOffers.OrderBy(s => s.Delta))
			{
				var names = string.Join(", ", s.Offer.Grants.Select(q => $"{q} {quests[q].Name} (L{quests[q].Level})"));
				Console.WriteLine($"  player L{s.Offer.Player} npc {s.Offer.Npc} option {s.Offer.Option}: {names} - {s.Offer.Capture}");
			}
		}

		// How far after a menu a quest's first full-update may come and still be the grant it led to.
		private const int OfferGrantWindowPackets = 300;

		// The option id of one answer-list button: the remoteformat screen id the button carries. 0 when it does not parse.
		private static uint OptionIdOf(byte[] button)
		{
			try
			{
				return ConversationScreenCodec.Parse(Encoding.Latin1.GetString(button)).ScreenId;
			}
			catch (Exception)
			{
				return 0;
			}
		}

		// Every quest an option leads to anywhere in one NPC's graph, following the screens it opens through any option
		// but "Goodbye" - the same walk as the server's ConversationService.OptionGrants.
		private static HashSet<uint> NpcOptionGrants(List<Faolan.Core.Database.Tables.ConversationEdge> graph, uint option)
		{
			var byNode = graph.GroupBy(e => e.FromNodeId).ToDictionary(g => g.Key, g => g.ToArray());
			var grants = new HashSet<uint>();
			var seen = new HashSet<uint>();
			var queue = new Queue<Faolan.Core.Database.Tables.ConversationEdge>(graph.Where(e => e.OptionId == option));
			while (queue.Count > 0)
			{
				var e = queue.Dequeue();
				if (e.GrantQuestId is { } grant)
					grants.Add(grant);
				if (!seen.Add(e.ToNodeId) || !byNode.TryGetValue(e.ToNodeId, out var below))
					continue;

				foreach (var next in below.Where(n => n.OptionId != 0))
					queue.Enqueue(next);
			}

			return grants;
		}
	}
}
