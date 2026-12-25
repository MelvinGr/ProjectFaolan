using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Database.Repositories;
using Faolan.GameServer.Quest;
using Faolan.Core.Progression;
using Faolan.Core.Protobuf;
using Faolan.Core.Extensions;
using Faolan.Importer.Audit;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Cli
{
	/// <summary>
	///     <c>--report quest-conformance</c>: does our quest dialogue show what retail showed, and do we play the scenes retail
	///     played? Measured against every capture, with the database as it stands.
	/// </summary>
	/// <remarks>
	///     <para>
	///         <b>Dialogue.</b> Every screen retail put up in a player-opened conversation (<see cref="ConversationExtractor" />)
	///         is set beside the screen our server would serve at the same point: for a greeting, the root
	///         <see cref="QuestAudit.NpcGraph.Opening" /> picks for the player's quest state at that moment; for a later
	///         screen, the branch <see cref="QuestAudit.NpcGraph.Pick" /> takes out of retail's previous screen for the option
	///         the player clicked. Each step is compared on its own, so one wrong screen does not cascade into the rest of the
	///         conversation. The options are trimmed the way the server trims them (<see cref="QuestAudit.NpcGraph.Displayed" />).
	///         An option we offer that retail did not, and that leads to a quest grant, is an <c>extra-offer</c>: an accept
	///         path showing where retail had hidden it.
	///     </para>
	///     <para>
	///         The player's quest state is what the capture told: every quest it saw a state for, ordered by when, and every
	///         goal it saw satisfied. A capture that starts mid-game has not seen the quests completed before it, so the
	///         predecessors of every quest it holds (by <c>NextQuestId</c>) are counted completed. A quest completed earlier
	///         outside any chain is still unknown, and shows up as a difference that is about the capture, not the server.
	///         The player's level is not known here, so the server's level gate on offers is not applied.
	///     </para>
	///     <para>
	///         <b>Scenes.</b> Every scene retail started is listed with the quest goal it resolved: a <c>ScryScriptIIR</c> step
	///         (the Play/Skip question and scene setups), a <c>StartClientSideScryScript</c> game action and a
	///         <c>StartClientSideScryScriptWithParams</c> one. Each is matched against what we send: the
	///         <see cref="QuestCutsceneCatalog" /> scenes and the scripts our dialogue starts (<c>ConversationNode.ClientScriptId</c>).
	///     </para>
	/// </remarks>
	public static partial class ReportCli
	{
		// A scene "resolves" the first goal retail satisfies within this many packets after it.
		private const int SceneGoalWindow = 600;

		// A scene signal seen before goals of this many different quests is generic rather than any one quest's.
		private const int GenericSceneQuests = 3;

		// A script start this close behind a dialogue screen is that screen's (a {gameaction...} directive in its line).
		private const int SceneDialogueWindow = 12;

		private static async Task<int> QuestConformance(IReadOnlyList<NamedCapture> captures, string? arg)
		{
			await using var db = OpenDb();
			var audit = await QuestAudit.Load(db);
			var dialogueScripts = (await db.ConversationNodes.AsNoTracking().Where(n => n.ClientScriptId != null).Select(n => n.ClientScriptId!.Value).Distinct().ToListAsync())
				.ToHashSet();

			var lineNames = await db.QuestLines.AsNoTracking().ToDictionaryAsync(l => l.QuestLineId, l => l.Name);
			var judged = QuestOfferBand.JudgedLevels(audit.Quests.Values, audit.Quests.Values.ToDictionary(q => q.QuestId,
				q => (QuestLineMembership?)new QuestLineMembership(q.QuestId, q.QuestLineId, q.Level, q.JournalSequence, lineNames.GetValueOrDefault(q.QuestLineId))));
			var rotating = (await db.RotatingGreetings.AsNoTracking().Select(r => r.NpcTemplateId).ToListAsync()).ToHashSet();
			var dialogue = new Dictionary<(uint Npc, string Code, string Detail), DialogueDiff>();
			var counts = new Dictionary<string, int>();
			var scenes = new Dictionary<(string Kind, string Id, uint Quest, uint Goal), SceneSighting>();
			var draws = new Dictionary<uint, GreetingDraws>();
			var literals = new ServerLiterals(typeof(Faolan.GameServer.Dialogue.ConversationService).Assembly, typeof(QuestCutsceneCatalog).Assembly,
				typeof(ScryScriptCodec).Assembly);

			foreach (var c in captures)
			{
				CompareDialogue(c, audit, judged, dialogue, counts);
				CensusGreetingDraws(c, draws);
				CensusScenes(c, dialogueScripts, literals, scenes);
			}

			var tsv = arg ?? Path.Combine(Path.GetTempPath(), "quest-conformance.tsv");
			var sb = new StringBuilder("section\tnpc\tcode\tdetail\tseen\tcaptures\texample\tcontext\tcause\n");

			Console.WriteLine($"quest-conformance: {captures.Count} capture(s)");
			Console.WriteLine();
			Console.WriteLine("Dialogue: retail's screens against ours");
			foreach (var (code, n) in counts.OrderByDescending(kv => kv.Value))
				Console.WriteLine($"  {code,-26} {n,7:N0}");

			Console.WriteLine();
			Console.WriteLine("  offer differences by cause (screens):");
			foreach (var g in dialogue.Values.Where(d => d.Code is "extra-offer" or "missing-offer").GroupBy(d => (d.Code, d.Cause)).OrderBy(g => g.Key.Code).ThenByDescending(g => g.Sum(d => d.Seen)))
				Console.WriteLine($"    {g.Key.Code,-14} {g.Key.Cause,-20} {g.Sum(d => d.Seen),5}");

			Console.WriteLine();
			Console.WriteLine("  differences, worst first (distinct NPC + difference; 'seen' counts the screens):");
			foreach (var d in dialogue.Values.OrderBy(d => DialogueRank(d.Code)).ThenByDescending(d => d.Seen).Take(80))
				Console.WriteLine($"    {d.Code,-17} {d.Cause,-18} {audit.NameOf(d.Npc),-24} x{d.Seen,-4} {d.Detail}  [{d.Example}]");
			if (dialogue.Count > 80)
				Console.WriteLine($"    ... {dialogue.Count - 80} more in the table");
			foreach (var d in dialogue.Values.OrderBy(d => DialogueRank(d.Code)).ThenByDescending(d => d.Seen))
				sb.Append($"dialogue\t{audit.NameOf(d.Npc)} ({d.Npc})\t{d.Code}\t{d.Detail}\t{d.Seen}\t{d.Captures.Count}\t{d.Example}\t{d.Context}\t{d.Cause}\n");

			Console.WriteLine();
			Console.WriteLine("  greeting draws: a re-opened greeting whose line changed over the same menu, map and quest state, by NPC");
			Console.WriteLine($"  {"npc",-34} {"marked",-7} {"draws",5} {"reverts",7} {"lines",5}");
			foreach (var (npc, d) in draws.Where(kv => kv.Value.Changes > 0).OrderByDescending(kv => kv.Value.Reverts).ThenByDescending(kv => kv.Value.Changes))
			{
				Console.WriteLine($"  {$"{audit.NameOf(npc)} ({npc})",-34} {(rotating.Contains(npc) ? "yes" : "no"),-7} {d.Changes,5} {d.Reverts,7} {d.Lines.Count,5}");
				sb.Append($"greeting-draw\t{audit.NameOf(npc)} ({npc})\t{(rotating.Contains(npc) ? "marked" : "unmarked")}\tchanges {d.Changes} reverts {d.Reverts} lines {string.Join(" ", d.Lines)}\t{d.Changes}\t{d.Captures.Count}\t{d.Captures.First()}\t\t\n");
			}

			Console.WriteLine();
			Console.WriteLine("Scenes: what retail started, by the quest goal it resolved");
			Console.WriteLine($"  {"ours",-20} {"kind",-15} {"script / token",-46} {"quest",6} {"goal",6} {"seen",5}");
			// A signal that precedes goals of many quests is generic (an interior transition), not any one quest's scene.
			var generic = scenes.Values.Where(s => s.Key.Quest != 0).GroupBy(s => (s.Key.Kind, s.Key.Id)).Where(g => g.Select(s => s.Key.Quest).Distinct().Count() >= GenericSceneQuests)
				.Select(g => g.Key).ToHashSet();
			bool QuestScene(SceneSighting s) => s.Key.Quest != 0 && !generic.Contains((s.Key.Kind, s.Key.Id));

			foreach (var s in scenes.Values.Where(QuestScene).OrderBy(s => s.Covered.StartsWith("yes")).ThenBy(s => s.Key.Quest).ThenBy(s => s.Key.Kind))
			{
				var name = audit.Quests.TryGetValue(s.Key.Quest, out var q) ? q.Name : "";
				Console.WriteLine($"  {s.Covered,-20} {s.Key.Kind,-15} {ClipTo(s.Key.Id, 46),-46} {s.Key.Quest,6} {s.Key.Goal,6} {s.Seen,5}  {name}");
			}

			Console.WriteLine();
			Console.WriteLine($"  resolving no quest goal, or before goals of {GenericSceneQuests}+ quests (tutorial, interiors, travel, system steps), by script:");
			foreach (var g in scenes.Values.Where(s => !QuestScene(s)).GroupBy(s => (s.Key.Kind, s.Key.Id, s.Covered)).OrderBy(g => g.Key.Covered.StartsWith("yes"))
				         .ThenByDescending(g => g.Sum(s => s.Seen)))
				Console.WriteLine($"  {g.Key.Covered,-20} {g.Key.Kind,-15} {ClipTo(g.Key.Id, 46),-46} {"",6} {"",6} {g.Sum(s => s.Seen),5}");

			foreach (var s in scenes.Values)
			{
				var name = s.Key.Quest != 0 && audit.Quests.TryGetValue(s.Key.Quest, out var q) ? q.Name : "";
				sb.Append($"scene\t\t{s.Key.Kind}\t{s.Key.Id} quest {s.Key.Quest} {name} goal {s.Key.Goal}\t{s.Seen}\t{s.Captures.Count}\t{s.Covered}\n");
			}

			await File.WriteAllTextAsync(tsv, sb.ToString());
			Console.WriteLine();
			Console.WriteLine($"  every row: {tsv}");
			return 0;
		}

		private static int DialogueRank(string code)
		{
			return code switch
			{
				"extra-offer" => 0,
				"missing-offer" => 1,
				"no-branch" or "no-greeting" => 2,
				"different-screen" => 3,
				_ => 4
			};
		}

		private static string ClipTo(string s, int n)
		{
			return s.Length <= n ? s : s[..(n - 1)] + "~";
		}

		private sealed class DialogueDiff(uint npc, string code, string detail, string example)
		{
			/// <summary>The first sighting's screen, for triage: where in the talk, both menus, the goals met.</summary>
			public string Context { get; init; } = "";

			/// <summary>For an option difference, why the menus differ (<see cref="OfferCause" />).</summary>
			public string Cause { get; init; } = "";

			public uint Npc { get; } = npc;
			public string Code { get; } = code;
			public string Detail { get; } = detail;
			public string Example { get; } = example;
			public int Seen { get; set; }
			public HashSet<string> Captures { get; } = [];
		}

		private sealed class SceneSighting((string Kind, string Id, uint Quest, uint Goal) key, string covered)
		{
			public (string Kind, string Id, uint Quest, uint Goal) Key { get; } = key;
			public string Covered { get; } = covered;
			public int Seen { get; set; }
			public HashSet<string> Captures { get; } = [];
		}

		// ---- dialogue ----------------------------------------------------------------------------------------------------

		/// <summary>The evidence that an NPC draws its greeting line: see <see cref="CensusGreetingDraws" />.</summary>
		private sealed class GreetingDraws
		{
			public int Changes;
			public int Reverts;
			public readonly SortedSet<string> Lines = [with(StringComparer.Ordinal)];
			public readonly SortedSet<string> Captures = [with(StringComparer.Ordinal)];
		}

		/// <summary>
		///     Each player-opened greeting of a capture against the previous one of the same NPC: a change of line over the
		///     same menu, on the same map and at the same captured quest state, on a re-opened window, is a line the NPC
		///     draws rather than one a state picks; a line that comes back after another (A, B, A) is the plainest case.
		/// </summary>
		private static void CensusGreetingDraws(NamedCapture capture, Dictionary<uint, GreetingDraws> draws)
		{
			var seen = new Dictionary<uint, List<(string Line, string Menu, uint? Map, string State)>>();
			foreach (var walk in ConversationExtractor.Extract(capture.Packets))
			{
				if (walk.AnswerPath.Length != 0 || walk.ServerInitiated || walk.NpcTemplateId is not { } npc)
					continue;

				var key = ConversationGraph.ContentKeyOf(ConversationGraph.Columnize(walk.Packets));
				var line = Lines(key);
				if (line.Length == 0)
					continue;

				var state = string.Join(",", (walk.QuestStates ?? new Dictionary<uint, QuestState>()).OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value}"));
				var history = seen.TryGetValue(npc, out var h) ? h : seen[npc] = [];
				if (walk.RepeatGreeting && history.Count > 0 && history[^1] is var last && last.Menu == Menu(key) && last.Map == walk.MapId && last.State == state && last.Line != line)
				{
					var d = draws.TryGetValue(npc, out var existing) ? existing : draws[npc] = new GreetingDraws();
					d.Changes++;
					if (history.Count > 1 && history[^2] is var before && before.Line == line && before.Menu == last.Menu && before.Map == last.Map && before.State == state)
						d.Reverts++;
					d.Lines.Add(last.Line);
					d.Lines.Add(line);
					d.Captures.Add(capture.Name);
				}

				history.Add((line, Menu(key), walk.MapId, state));
			}
		}

		private static void CompareDialogue(NamedCapture capture, QuestAudit audit, IReadOnlyDictionary<uint, uint> judged, Dictionary<(uint, string, string), DialogueDiff> diffs, Dictionary<string, int> counts)
		{
			void Count(string code) => counts[code] = counts.GetValueOrDefault(code) + 1;

			// Quests the server would have granted earlier in the same conversation: a later screen sees them held.
			var grantedThisTalk = new List<uint>();
			var snapshots = LoginJournals(capture.Packets);
			var player = PlayerTimeline(capture.Packets);
			foreach (var walk in ConversationExtractor.Extract(capture.Packets))
			{
				var context = "";
				if (walk.AnswerPath.Length == 0)
					grantedThisTalk.Clear();

				var screen = ConversationGraph.Columnize(walk.Packets);
				var retailKey = ConversationGraph.ContentKeyOf(screen);
				var retailOptions = ConversationGraph.OptionIdsOf(screen);
				var granted = walk.GrantQuestId;

				if (walk.ServerInitiated)
				{
					Count("skipped: server-opened");
					continue;
				}

				if (walk.NpcTemplateId is not { } npc || audit.GraphOf(npc) is not { } graph)
				{
					Count("npc-has-no-dialogue");
					AddDiff(walk.NpcTemplateId ?? 0, "npc-has-no-dialogue", walk.NpcName);
					continue;
				}

				if (retailOptions.Count == 0 && !retailKey.Contains("50002:", StringComparison.Ordinal))
				{
					Count("skipped: no line, no options");
					continue;
				}

				var journal = snapshots.LastOrDefault(j => j.Index < walk.PacketIndex);
				var facts = player(walk.PacketIndex);
				var (quests, goals) = StateAt(walk, journal, grantedThisTalk, audit);
				if (granted != 0)
					grantedThisTalk.Add(granted);

				// Our screen at the same point.
				uint? ours;
				if (walk.AnswerPath.Length == 0)
				{
					ours = graph.Opening(ConversationTrigger.Talk, null, walk.RepeatGreeting, walk.MapId, quests, goals, audit.Quests, audit.FollowUps, facts.Level ?? 80, judged)?.NodeId;
					if (ours == null)
					{
						Count("no-greeting");
						AddDiff(npc, "no-greeting", $"we serve no greeting at {Held(quests)}; retail said {Line(retailKey)}");
						continue;
					}
				}
				else
				{
					var parents = graph.ContentKeys.Where(kv => kv.Value == walk.ParentContentKey).Select(kv => kv.Key).ToArray();
					if (parents.Length == 0)
					{
						Count("parent-not-imported");
						continue;
					}

					var candidates = parents.Select(p => graph.Pick(p, walk.OptionId, quests, facts)?.ToNodeId).OfType<uint>()
						.SelectMany(n => graph.Refusals.TryGetValue(n, out var refusal) ? new[] { n, refusal } : [n])
						.Concat(walk.OptionId == 0 ? parents.SelectMany(graph.FarewellsFrom) : []).Distinct().ToArray();
					if (candidates.Length == 0)
					{
						Count("no-branch");
						AddDiff(npc, "no-branch", $"option {walk.OptionId} out of {Line(walk.ParentContentKey)} leads nowhere; retail said {Line(retailKey)}");
						continue;
					}

					ours = candidates.FirstOrDefault(n => graph.ContentKeys[n] == retailKey, candidates[0]);
				}

				var ourKey = graph.ContentKeys[ours.Value];
				if (Lines(ourKey) != Lines(retailKey))
				{
					var drawn = walk.AnswerPath.Length == 0 ? GreetingLineDrawn(graph, ourKey, retailKey) : null;
					if (drawn == null)
					{
						Count("different-screen");
						AddDiff(npc, "different-screen",
							$"{(walk.AnswerPath.Length == 0 ? "greeting" : $"option {walk.OptionId}")} at {Held(quests)}: retail {Line(retailKey)}, ours {Line(ourKey)}");
						continue;
					}

					if (drawn.Value.Code != null)
					{
						Count(drawn.Value.Code);
						AddDiff(npc, drawn.Value.Code, drawn.Value.Detail);
					}
				}

				var shown = graph.Displayed(ours.Value, quests, facts, judged).Where(o => o != 0).ToHashSet();

				// An accept retail put on screen for a quest the player already holds: the option's own branch grants it.
				if (walk.AnswerPath.Length > 0 || true)
				{
					foreach (var o in retailOptions.Where(o => o != 0))
					foreach (var e in graph.Edges.GetValueOrDefault(ours.Value) ?? [])
					{
						if (e.OptionId != o || e.GrantQuestId is not { } q || quests.FirstOrDefault(h => h.QuestId == q) is not { } h)
							continue;

						Count(h.State == QuestState.Completed ? "accept shown, quest completed" : "accept shown, quest active");
						AddDiff(npc, "accept-shown-held", $"{Line(retailKey)} option {o} grants {q} {(audit.Quests.TryGetValue(q, out var d) ? d.Name : "")} while {h.State}");
					}
				}
				context = $"{(walk.AnswerPath.Length == 0 ? "greeting" : $"after {walk.AnswerPath}")}; map {walk.MapId?.ToString() ?? "unknown"}; " +
				          $"login journal {(journal == null ? "none" : $"{journal.Active.Count} active {journal.Completed.Count} completed")}; {facts}; retail [{string.Join(" ", retailOptions)}] ours [{string.Join(" ", shown)}]; " +
				          $"goals met [{string.Join(" ", goals.Select(g => g.GoalId))}]; ours 0x{ours.Value:X8}";
				var cause = OfferCause(graph, ours.Value, retailKey);
				var retail = retailOptions.Where(o => o != 0).ToHashSet();
				var extra = shown.Except(retail).ToArray();
				var missing = retail.Except(shown).ToArray();
				if (extra.Length == 0 && missing.Length == 0)
				{
					Count("match");
					continue;
				}

				foreach (var o in extra)
				{
					var grants = graph.GrantsBelow(ours.Value, o);
					var code = grants.Count > 0 ? "extra-offer" : "extra-option";
					Count(code);
					AddDiff(npc, code, $"{Line(ourKey)} option {o}{Grants(grants, audit)} at {Held(quests)}", cause);
				}

				foreach (var o in missing)
				{
					var grants = graph.GrantsBelow(ours.Value, o);
					var code = grants.Count > 0 || granted != 0 ? "missing-offer" : "missing-option";
					Count(code);
					AddDiff(npc, code, $"{Line(ourKey)} option {o}{Grants(grants, audit)} at {Held(quests)}",
						cause == "same-screen" ? $"same-screen:{graph.HiddenBy(ours.Value, o, quests, facts, judged)}" : cause);
				}

				continue;

				void AddDiff(uint who, string code, string detail, string cause = "")
				{
					var key = (who, code, detail);
					if (!diffs.TryGetValue(key, out var d))
						diffs[key] = d = new DialogueDiff(who, code, detail, capture.Name) { Context = context, Cause = cause };
					d.Seen++;
					d.Captures.Add(capture.Name);
				}
			}
		}

		// The player's quest state when they opened the conversation, as the server's rules read it.
		/// <summary>
		///     The player the capture was played on, at each packet: the class of <c>DetectPlayedClass</c>, and the race, sex
		///     and level of their own spawn (the instance a login snapshot names), moved on by every level-up.
		/// </summary>
		private static Func<int, QuestAudit.PlayerFacts> PlayerTimeline(IReadOnlyList<CapturedPacket> packets)
		{
			var played = CaptureCharacterImporter.DetectPlayedClass(packets);
			var archetype = played is { } c ? ConanArchetypes.ArchetypeOf(c) : (ConanArchetype?)null;
			var own = new HashSet<uint>();
			for (var i = 0; i < packets.Count; i++)
				if (packets[i].IsIirCarrier && packets[i].Direction != "c2s" && SnapshotJournalReader.TryRead(packets[i].Bytes, out var id, out _) && id != 0)
					own.Add(id);

			Race? race = null;
			Sex? sex = null;
			var levels = new List<(int Index, uint Level)>();
			for (var i = 0; i < packets.Count; i++)
			{
				var p = packets[i];
				if (!p.IsIirCarrier || p.Direction == "c2s")
					continue;

				if (p.SubOpcode == SimpleCharFullUpdateCodec.Opcode && p.TryParse(SimpleCharFullUpdateCodec.Parse, out var spawn) && own.Contains(spawn.Handle) &&
				    spawn.Character?.Stats is { } stats)
				{
					race ??= (Race)stats.Race;
					sex ??= (Sex)stats.Sex;
					if (stats.Level > 0)
						levels.Add((i, stats.Level));
				}
				else if (p.SubOpcode == NewLevelCodec.Opcode && p.TryParse(NewLevelCodec.Parse, out var up) && own.Contains(up.Instance))
					levels.Add((i, up.NewLevel));
			}

			return index => new QuestAudit.PlayerFacts(archetype, race, sex, levels.LastOrDefault(l => l.Index < index) is { Level: > 0 } l ? l.Level : null);
		}

		/// <summary>The quests a login snapshot (<c>FullPlayerCharacter</c>) shows the player holding and having completed.</summary>
		private sealed record LoginJournal(int Index, IReadOnlyList<uint> Active, IReadOnlyList<uint> Completed);

		private static List<LoginJournal> LoginJournals(IReadOnlyList<CapturedPacket> packets)
		{
			var journals = new List<LoginJournal>();
			for (var i = 0; i < packets.Count; i++)
			{
				var p = packets[i];
				if (!p.IsIirCarrier || p.Direction == "c2s")
					continue;

				var active = SnapshotJournalReader.TryRead(p.Bytes, out _, out var records) ? records.Select(r => r.QuestId).ToList() : [];
				var completed = SnapshotJournalReader.TryReadCompleted(p.Bytes, out var region) ? region!.Areas.SelectMany(a => a.Quests).Select(q => q.QuestId).ToList() : [];
				if (active.Count > 0 || completed.Count > 0)
					journals.Add(new LoginJournal(i, active, completed));
			}

			return journals;
		}

		/// <summary>
		///     Whether a greeting whose line differs from ours is a line drawn at random, so its menu is still compared: null
		///     when it is not (a different screen). An NPC marked as drawing (<c>RotatingGreetings</c>) serves any line of its
		///     greetings over the chosen menu (<c>ConversationService.RotateGreetingLine</c>), so its line only has to be one
		///     we have; an NPC not marked always says one line, so a line of another of its greetings over the same menu
		///     is a draw we do not make.
		/// </summary>
		private static (string? Code, string Detail)? GreetingLineDrawn(QuestAudit.NpcGraph graph, string ourKey, string retailKey)
		{
			var lines = graph.GreetingScreens.Select(n => Lines(graph.ContentKeys.GetValueOrDefault(n, ""))).ToHashSet();
			if (graph.Draws)
				return lines.Contains(Lines(retailKey)) ? (null, "") : ("greeting-line-not-imported", $"retail drew {Line(retailKey)}, which none of our greeting screens carries");

			return lines.Contains(Lines(retailKey)) && Menu(ourKey) == Menu(retailKey)
				? ("greeting-not-rotating", $"retail said {Line(retailKey)} where we always say {Line(ourKey)}, over the same menu")
				: null;
		}

		private static (List<CharacterQuest> Quests, List<CharacterQuestGoal> Goals) StateAt(ConversationWalk walk, LoginJournal? journal, IReadOnlyList<uint> grantedThisTalk,
			QuestAudit audit)
		{
			var states = new Dictionary<uint, QuestState>(walk.QuestStates ?? new Dictionary<uint, QuestState>());
			var recency = walk.QuestRecency ?? new Dictionary<uint, int>();
			var order = states.Keys.OrderBy(q => recency.GetValueOrDefault(q, int.MinValue)).ToList();

			// The login snapshot's journals are the state before anything the capture saw change: older than every flip.
			var progressUnknown = new HashSet<uint>();
			if (journal != null)
			{
				var before = journal.Completed.Where(q => !states.ContainsKey(q)).Select(q => (q, QuestState.Completed))
					.Concat(journal.Active.Where(q => !states.ContainsKey(q)).Select(q => (q, QuestState.Active))).ToList();
				foreach (var (q, state) in before)
				{
					states[q] = state;
					if (state == QuestState.Active)
						progressUnknown.Add(q);
				}
				order.InsertRange(0, before.Select(b => b.q));
			}
			foreach (var g in grantedThisTalk.Where(g => !states.ContainsKey(g)))
			{
				states[g] = QuestState.Active;
				order.Add(g);
			}

			// A quest held means its chain's earlier steps are done, whether or not the capture saw them.
			var predecessors = audit.Quests.Values.Where(q => q.NextQuestId is > 0).ToLookup(q => q.NextQuestId!.Value, q => q.QuestId);
			var earlier = new List<uint>();
			var queue = new Queue<uint>(states.Keys);
			while (queue.Count > 0)
			{
				foreach (var p in predecessors[queue.Dequeue()])
				{
					if (states.ContainsKey(p))
						continue;

					states[p] = QuestState.Completed;
					earlier.Add(p);
					queue.Enqueue(p);
				}
			}

			var done = new HashSet<uint>(walk.GoalsDone ?? new HashSet<uint>());

			// A quest held at login whose goals the capture never saw move: the snapshot does not say which objectives were
			// met before it, so every goal counts as met. That keeps an offer the quest's progress would hide - the state
			// the server rules see is the most permissive one, which can only cost a finding, never invent one.
			foreach (var q in progressUnknown)
				if (audit.Quests.TryGetValue(q, out var def) && !def.Goals.Any(g => done.Contains(g.GoalId)))
					done.UnionWith(def.Goals.Select(g => g.GoalId));
			var quests = new List<CharacterQuest>();
			var goals = new List<CharacterQuestGoal>();
			uint id = 0;
			foreach (var q in earlier.Concat(order))
			{
				var state = states[q];
				var def = audit.Quests.GetValueOrDefault(q);
				var primary = def == null ? null : QuestProgress.InPlayOrder(def.Goals).FirstOrDefault();
				var primaryDone = state == QuestState.Completed || (primary != null && done.Contains(primary.GoalId));
				quests.Add(new CharacterQuest { Id = ++id, QuestId = q, State = state, GoalRequired = 1, GoalProgress = primaryDone ? 1u : 0u });
				if (def != null)
					goals.AddRange(def.Goals.Where(g => done.Contains(g.GoalId))
						.Select(g => new CharacterQuestGoal { QuestId = q, GoalId = g.GoalId, Progress = Math.Max(g.RequiredCount, 1) }));
			}

			return (quests, goals);
		}

		/// <summary>
		///     Why our menu differs from retail's on a screen with the same line, judged from where retail's exact screen
		///     (its ContentKey) sits in our graph.
		/// </summary>
		/// <remarks>
		///     <list type="bullet">
		///         <item><c>same-screen</c>: we serve retail's very screen, so the difference is in the options the offer rules
		///         take away (a quest held, withdrawn, above the player's level) or leave.</item>
		///         <item><c>other-greeting</c>: retail's screen is one of the NPC's greetings, and our greeting choice took
		///         another.</item>
		///         <item><c>other-branch</c>: a branch leads to retail's screen, and our pick took another one.</item>
		///         <item><c>screen-unreachable</c>: retail's screen is stored with no greeting or branch leading to it. The
		///         importer kept one branch for the option and dropped this one, because no quest gate tells the two apart
		///         (its graph check lists these as "unreachable in game").</item>
		///         <item><c>screen-not-stored</c>: no screen of the NPC carries retail's menu.</item>
		///     </list>
		/// </remarks>
		private static string OfferCause(QuestAudit.NpcGraph graph, uint ours, string retailKey)
		{
			if (graph.ContentKeys.GetValueOrDefault(ours) == retailKey)
				return "same-screen";

			var nodes = graph.ContentKeys.Where(kv => kv.Value == retailKey).Select(kv => kv.Key).ToHashSet();
			if (nodes.Count == 0)
				return "screen-not-stored";
			if (graph.Entries.Any(e => nodes.Contains(e.NodeId)))
				return "other-greeting";

			return graph.Edges.Values.SelectMany(es => es).Any(e => nodes.Contains(e.ToNodeId)) ? "other-branch" : "screen-unreachable";
		}

		private static string Held(IEnumerable<CharacterQuest> quests)
		{
			var shown = quests.Select(q => $"{q.QuestId}{(q.State == QuestState.Completed ? "+" : "")}").TakeLast(6).ToArray();
			return shown.Length == 0 ? "no quests" : $"[{string.Join(" ", shown)}]";
		}

		// The spoken lines of a screen, which name it; its options are compared apart.
		private static string Lines(string contentKey)
		{
			return string.Join(",", contentKey.Split(',').Where(p => p.StartsWith("50002:", StringComparison.Ordinal)));
		}

		private static string Menu(string contentKey)
		{
			return string.Join(",", contentKey.Split(',').Where(p => !p.StartsWith("50002:", StringComparison.Ordinal)));
		}

		private static string Line(string contentKey)
		{
			var lines = Lines(contentKey);
			return lines.Length == 0 ? "(no line)" : $"line {lines.Replace("50002:", "")}";
		}

		private static string Grants(IReadOnlySet<uint> grants, QuestAudit audit)
		{
			return grants.Count == 0
				? ""
				: " -> " + string.Join(", ", grants.Select(q => $"{q} {(audit.Quests.TryGetValue(q, out var d) ? d.Name : "")}"));
		}

		// ---- scenes ------------------------------------------------------------------------------------------------------

		/// <summary>The characters the capture was recorded by: every handle the client's own moves name.</summary>
		private static HashSet<uint> Recorders(IReadOnlyList<CapturedPacket> packets)
		{
			var handles = new HashSet<uint>();
			foreach (var p in packets)
			{
				if (p.IsIirCarrier && p.Direction == "c2s" && p.SubOpcode == CharDCMoveCodec.Opcode && p.TryParse(CharDCMoveCodec.Parse, out var move))
					handles.Add(move.Handle);
			}

			return handles;
		}

		// A list framed on a character, as a scene's script start is; an NPC-framed list is the NPC's own. The same
		// floor the timeline names characters by (ReportCli.Timeline's CharacterIdFloor).
		private static bool IsCharacterFramed(GameActionListIIR list)
		{
			return list.FrameHandle >= CharacterIdFloor;
		}

		private static void CensusScenes(NamedCapture capture, IReadOnlySet<uint> dialogueScripts, ServerLiterals ours,
			Dictionary<(string, string, uint, uint), SceneSighting> scenes)
		{
			var packets = capture.Packets;
			var recorders = Recorders(packets);
			var lastScreen = int.MinValue;
			for (var i = 0; i < packets.Count; i++)
			{
				var p = packets[i];
				if (!p.IsIirCarrier || p.Direction == "c2s")
					continue;

				if (p.SubOpcode is ConversationScreenDecoder.AnswerList or ConversationScreenDecoder.OpenChatWindow)
				{
					lastScreen = i;
					continue;
				}

				string kind, id, covered;
				if (p.SubOpcode == ScryScriptCodec.Opcode)
				{
					if (!p.TryParse(ScryScriptCodec.Parse, out var scry))
						continue;

					var script = scry.Script;
					var token = TokenOf(script.StringParameterOne ?? "");
					switch (script.type)
					{
						case ProtoScryScriptIIR.Type.PlayOrSkipQuestion:
							kind = "play-or-skip";
							id = token;
							covered = QuestCutsceneCatalog.Scenes.Values.Any(x => TokenOf(x.PlayOrSkipToken) == token) ? "yes: scene"
								: ours.HasText(token) ? "yes: server literal" : "NO";
							break;
						case ProtoScryScriptIIR.Type.PreloadAssets:
							kind = "preload";
							id = token;
							covered = QuestCutsceneCatalog.Scenes.Values.Any(x => x.Setup != null && TokenOf(x.Setup.PreloadToken) == token) ? "yes: scene setup"
								: ours.HasText(token) ? "yes: server literal" : "NO";
							break;
						case ProtoScryScriptIIR.Type.StartScriptGroupOnClient or ProtoScryScriptIIR.Type.StartScriptGroupOnClientWait:
							kind = "script-group";
							id = script.IntParameter.ToString();
							covered = QuestCutsceneCatalog.Scenes.Values.Any(x => x.Setup?.ScriptGroupId == (uint)script.IntParameter) ? "yes: scene setup"
								: ours.HasNumber((uint)script.IntParameter) || ours.HasNumber((uint)script.IntParameter * 2) ? "yes: server literal" : "NO";
							break;
						case ProtoScryScriptIIR.Type.ScriptMessage:
							kind = "script-message";
							id = token;
							covered = ours.HasText(token) ? "yes: server literal" : "NO";
							break;
						default:
							continue;
					}
				}
				else if (p.SubOpcode == GameActionListCodec.Opcode && p.TryParse(GameActionListCodec.Parse, out var list))
				{
					// Retail sends a player's scene to everyone in view, framed on that player: a bystander's copy is
					// someone else's scene, and pairing it with the recorder's next goal credits the wrong quest.
					if (recorders.Count > 0 && list.FrameHandle != 0 && !recorders.Contains(list.FrameHandle) && IsCharacterFramed(list))
						continue;

					if (ScriptOf(list) is { } script)
					{
						var inDialogue = i - lastScreen <= SceneDialogueWindow;
						kind = inDialogue ? "dialogue-script" : "client-script";
						id = script.ToString();
						covered = dialogueScripts.Contains(script) ? "yes: dialogue"
							: QuestCutsceneCatalog.Scenes.Values.Any(x => x.ScryScriptId == script) ? "yes: scene"
							: ours.HasNumber(script) ? "yes: server literal" : "NO";
					}
					else if (list.DynelHandle == ScryScriptWithParamsCodec.StartTypeId)
					{
						ScryScriptWithParams withParams;
						try
						{
							withParams = ScryScriptWithParamsCodec.Parse(list.ActionTail);
						}
						catch (CodecParseException)
						{
							continue;
						}

						if (withParams.Params.Any(x => x.Key == VistaScryActionCodec.PathNameKey))
							continue; // an achievement vista's camera, not a quest scene

						kind = "script+params";
						id = $"{withParams.ScriptId} {string.Join(",", withParams.Params.Select(x => x.Key))}";
						covered = QuestCutsceneCatalog.Scenes.Values.Any(x => x.ScryScriptId == withParams.ScriptId) ? "yes: scene"
							: ours.HasNumber(withParams.ScriptId) ? "yes: server literal" : "NO";
					}
					else
						continue;
				}
				else
					continue;

				var (quest, goal) = NextGoalResolved(packets, i);
				var key = (kind, id, quest, goal);
				if (!scenes.TryGetValue(key, out var s))
					scenes[key] = s = new SceneSighting(key, covered);
				s.Seen++;
				s.Captures.Add(capture.Name);
			}
		}

		// A start action whose tail does not read is counted with the actions that start no script.
		private static uint? ScriptOf(GameActionListIIR list)
		{
			try
			{
				return list.ClientScriptId;
			}
			catch (CodecParseException)
			{
				return null;
			}
		}

		// The token of a remoteformat (`<remoteformat token="playorskip(44)|..."`), or the text itself when it is a bare token.
		internal static string TokenOf(string text)
		{
			const string marker = "token=\"";
			var at = text.IndexOf(marker, StringComparison.Ordinal);
			if (at < 0)
				return text;

			var from = at + marker.Length;
			var to = text.IndexOf('"', from);
			return to < 0 ? text[from..] : text[from..to];
		}

		/// <summary>
		///     The string and integer literals the server's assemblies carry: a scene token or script id that appears there is
		///     one some service sends (the Tortage intro steps, the interior transitions), even outside the cutscene catalog.
		/// </summary>
		private sealed class ServerLiterals
		{
			private readonly HashSet<string> _texts = [with(StringComparer.Ordinal)];
			private readonly HashSet<uint> _numbers = [];

			public ServerLiterals(params System.Reflection.Assembly[] assemblies)
			{
				foreach (var assembly in assemblies)
				{
					using var stream = File.OpenRead(assembly.Location);
					using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
					var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
					var handle = System.Reflection.Metadata.Ecma335.MetadataTokens.UserStringHandle(1);
					while (!handle.IsNil)
					{
						// A literal, and the token of a remoteformat literal: matched exactly, since a short token ("Level",
						// "Done") is a substring of unrelated text.
						var text = md.GetUserString(handle);
						_texts.Add(text);
						_texts.Add(TokenOf(text));
						handle = System.Reflection.Metadata.Ecma335.MetadataReaderExtensions.GetNextHandle(md, handle);
					}

					foreach (var type in assembly.GetTypes())
					foreach (var field in type.GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
					{
						if (field.IsLiteral && field.GetRawConstantValue() is var v && v is uint or int or ushort)
							_numbers.Add(Convert.ToUInt32(v is int n && n < 0 ? 0 : v));
					}
				}
			}

			public bool HasText(string token)
			{
				return token.Length > 0 && _texts.Contains(token);
			}

			public bool HasNumber(uint n)
			{
				return _numbers.Contains(n);
			}
		}

		// The first goal retail satisfies after a scene starts, within the window: the beat the scene belongs to.
		private static (uint Quest, uint Goal) NextGoalResolved(IReadOnlyList<CapturedPacket> packets, int from)
		{
			for (var i = from + 1; i < packets.Count && i <= from + SceneGoalWindow; i++)
			{
				var p = packets[i];
				if (p.IsIirCarrier && p.Direction != "c2s" && p.SubOpcode == QuestGoalCodec.Opcode && p.TryParse(QuestGoalCodec.Parse, out var goal) &&
				    goal.Update is QuestGoalUpdate.Satisfied or QuestGoalUpdate.Advanced)
					return (goal.QuestId, goal.GoalId);
			}

			return (0, 0);
		}
	}
}
