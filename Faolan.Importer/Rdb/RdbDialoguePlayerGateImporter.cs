using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Faolan.Core.Crypt;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Rdb;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Rdb
{
	/// <summary>
	///     Gates the dialogue branches into a screen whose answers retail offers to one kind of player only - one
	///     archetype, race or sex (<see cref="ConversationEdge.ConditionArchetype" />, <see cref="ConversationEdge.ConditionRace" />,
	///     <see cref="ConversationEdge.ConditionSex" />) - from the tag the designers put at the head of each answer's text.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Nadini's destiny dialogue is the case. "I need your help, Nadini. A man called Kalanthes sent me to you."
	///         leads to one screen line whose answer is the player's race - "[AQUILONIAN]No, sage. My life is a ghost to
	///         me." or "[CIMMERIAN]..." - and the screen after that offers the player's archetype - "[MAGE]Glyphs on old
	///         parchment..." or "[ROGUE]Shadows close about me..." - and ends in that archetype's Awakening I quest (the
	///         level 1-10 barbarian capture, a Cimmerian Rogue, is granted 11317). So the same option out of the same
	///         screen leads to a different screen per player. Captured from two players, the fold or the append keeps one
	///         of those branches and leaves the other screen unreachable, and every player is walked down the one it kept.
	///     </para>
	///     <para>
	///         A screen is for one kind of player when every answer it offers bar "Goodbye" carries a tag of the same kind
	///         naming the same value. Each branch into it is gated on that value and each branch into a screen that is not
	///         is ungated, so a re-run reflects the text as it stands. A combined tag (<c>[STYGIAN/AQUILONIAN]</c>) gates
	///         one branch per race. A gated screen that no branch reaches gets the branches of its sibling: the screen with
	///         the same lines from the same NPC, gated on another value of the same kind. That is the same answer clicked
	///         by the other player, which is how the capture reached it.
	///     </para>
	///     <para>
	///         The tag is the evidence, not the capture's character: the conversation append drops dozens of conflicting
	///         branches that differ by script state, and gating those on whoever the capture played would hide them from
	///         everyone else. Only the tags whose meaning is fixed are read - the four archetypes, the four races and
	///         the two sexes; the designers also tag answers by quest, level band and object held, and those stay the
	///         quest gates' business. RDB-backed because the answer text is only in the client install, which must hold
	///         the English text pages: without them every answer reads as untagged and nothing is gated.
	///     </para>
	/// </remarks>
	public static class RdbDialoguePlayerGateImporter
	{
		/// <summary>The LDB category of a dialogue answer (a button), as a screen row stores it.</summary>
		public const uint AnswerCategory = 50001;

		private static readonly Regex LeadingTag = new Regex(@"^\s*(?:\{[^}]*\}\s*)*\[(?<tag>[^\]]*)\]", RegexOptions.Compiled);

		private static readonly Dictionary<string, ConanArchetype> Archetypes = new Dictionary<string, ConanArchetype>(StringComparer.Ordinal)
		{
			["SOLDIER"] = ConanArchetype.Soldier,
			["PRIEST"] = ConanArchetype.Priest,
			["ROGUE"] = ConanArchetype.Rogue,
			["MAGE"] = ConanArchetype.Mage
		};

		private static readonly Dictionary<string, Race> Races = new Dictionary<string, Race>(StringComparer.Ordinal)
		{
			["CIMMERIAN"] = Race.Cimmerian,
			["AQUILONIAN"] = Race.Aquilonian,
			["STYGIAN"] = Race.Stygian,
			["KHITAN"] = Race.Khitan
		};

		private static readonly Dictionary<string, Sex> Sexes = new Dictionary<string, Sex>(StringComparer.Ordinal)
		{
			["MALE"] = Sex.Male,
			["FEMALE"] = Sex.Female
		};

		/// <summary>
		///     The player gate an answer's text is tagged with, or null when its tag (if any) names no archetype, race or
		///     sex. A combined race tag yields every race it names.
		/// </summary>
		public static PlayerGate? TagOf(string? text)
		{
			if (text == null || LeadingTag.Match(text) is not { Success: true } match)
				return null;

			var tag = match.Groups["tag"].Value.Trim();
			if (Archetypes.TryGetValue(tag, out var archetype))
				return new PlayerGate(archetype, [], null);
			if (Sexes.TryGetValue(tag, out var sex))
				return new PlayerGate(null, [], sex);

			var races = tag.Split('/', StringSplitOptions.TrimEntries);
			return races.All(Races.ContainsKey)
				? new PlayerGate(null, [.. races.Select(r => Races[r]).Order()], null)
				: null;
		}

		/// <summary>
		///     The gate a screen's answers all agree on, or null when it offers no answer bar "Goodbye", or any answer is
		///     untagged (or unreadable), or they name different players.
		/// </summary>
		public static PlayerGate? GateOf(IReadOnlyCollection<PlayerGate?> answerTags)
		{
			ArgumentNullException.ThrowIfNull(answerTags);
			if (answerTags.Count == 0 || answerTags.Any(t => t == null))
				return null;

			var first = answerTags.First()!;
			return answerTags.All(t => first.SameAs(t!))
				? first
				: null;
		}

		public static async Task<Result> ImportAsync(DatabaseContext db, string rdbDir, string? cdnBase)
		{
			ArgumentNullException.ThrowIfNull(db);

			Dictionary<(uint Category, uint Id), byte[]> ciphertext;
			using (var rdb = new RdbReader(rdbDir, cdnBase))
			{
				ciphertext = LdbStringIndex.EnglishCiphertext(rdb);
			}

			var result = new Result();
			var answers = await db
				.Set<ConversationScreen>().AsNoTracking()
				.Where(s => s.Category == AnswerCategory && s.ScreenId != 0)
				.Select(s => new { s.ConversationNodeId, s.ScreenId, s.Key })
				.ToListAsync();

			// Every row of an answer is the same button wherever the screen repeats it, so one tag per (node, answer).
			var tagsByNode = new Dictionary<uint, Dictionary<uint, PlayerGate?>>();
			foreach (var answer in answers)
			{
				var tags = tagsByNode.TryGetValue(answer.ConversationNodeId, out var t)
					? t
					: tagsByNode[answer.ConversationNodeId] = [];
				if (tags.ContainsKey(answer.ScreenId))
					continue;

				string? text = null;
				if (!answer.Key.IsEmpty && ciphertext.TryGetValue((AnswerCategory, answer.ScreenId), out var blob))
				{
					text = LdbKey.Decrypt(blob, answer.Key);
					if (text == null)
						result.Unreadable++;
				}
				else
					result.Missing++;

				tags[answer.ScreenId] = TagOf(text);
			}

			var gateOf = new Dictionary<uint, PlayerGate>();
			foreach (var (node, tags) in tagsByNode)
				if (GateOf(tags.Values) is { } gate)
					gateOf[node] = gate;

			result.Screens = gateOf.Count;

			var nodes = await db.Set<ConversationNode>().AsNoTracking()
				.Select(n => new { n.Id, n.NpcTemplateId, n.ContentKey })
				.ToDictionaryAsync(n => n.Id);
			var rooted = (await db.Set<ConversationEntry>().AsNoTracking().Select(e => e.NodeId).ToListAsync()).ToHashSet();
			var edges = await db.Set<ConversationEdge>().ToListAsync();

			// 1. Gate (or ungate) every branch by the screen it leads to. The gates are part of the branch's id, so a
			// change is new rows: the old one goes first, in its own save, so the two never meet in one statement.
			var replaced = new List<ConversationEdge>();
			foreach (var group in edges.GroupBy(e => (e.FromNodeId, e.OptionId, e.ConditionQuestId, e.ConditionQuestState, e.ToNodeId)))
			{
				var want = gateOf.TryGetValue(group.Key.ToNodeId, out var g)
					? g.Expand()
					: [(null, null, null)];
				var have = group.Select(e => (e.ConditionArchetype, e.ConditionRace, e.ConditionSex)).ToHashSet();
				if (have.SetEquals(want))
					continue;

				var template = group.First();
				foreach (var edge in group)
					db.Remove(edge);
				foreach (var (archetype, race, sex) in want)
					replaced.Add(Branch(template.FromNodeId, template.OptionId, template.ToNodeId, template.ConditionQuestId, template.ConditionQuestState, archetype, race, sex,
						template.GrantQuestId));
				if (want.All(w => w.Archetype == null && w.Race == null && w.Sex == null))
					result.Ungated++;
				else
					result.Gated++;
			}

			await db.SaveChangesAsync();
			db.AddRange(replaced);
			await db.SaveChangesAsync();

			// 2. Wire a gated screen that nothing reaches beside its sibling.
			var live = await db.Set<ConversationEdge>().AsNoTracking().ToListAsync();
			var ids = live.Select(e => e.Id).ToHashSet();
			var reached = live.Select(e => e.ToNodeId).ToHashSet();
			foreach (var (orphan, gate) in gateOf.OrderBy(kv => kv.Key))
			{
				if (reached.Contains(orphan) || rooted.Contains(orphan) || !nodes.TryGetValue(orphan, out var node))
					continue;

				var lines = LinesOf(node.ContentKey);
				var siblings = gateOf
					.Where(kv => kv.Key != orphan && kv.Value.Kind == gate.Kind && !kv.Value.SameAs(gate) && nodes.TryGetValue(kv.Key, out var s) &&
					             s.NpcTemplateId == node.NpcTemplateId && LinesOf(s.ContentKey) == lines)
					.Select(kv => kv.Key)
					.ToHashSet();
				var into = live.Where(e => siblings.Contains(e.ToNodeId))
					.Select(e => (e.FromNodeId, e.OptionId, e.ConditionQuestId, e.ConditionQuestState, e.ToNodeId))
					.Distinct()
					.ToList();
				if (into.Count == 0)
				{
					result.Unreached.Add($"0x{orphan:X8} ({node.ContentKey}, {gate}): no branch reaches it or a sibling gated on another {gate.Kind}");
					continue;
				}

				foreach (var sibling in into)
				foreach (var (archetype, race, sex) in gate.Expand())
				{
					var wired = Branch(sibling.FromNodeId, sibling.OptionId, orphan, sibling.ConditionQuestId, sibling.ConditionQuestState, archetype, race, sex, null);
					if (!ids.Add(wired.Id))
						continue;

					db.Add(wired);
					result.Wired.Add($"0x{sibling.FromNodeId:X8} -{sibling.OptionId}-> 0x{orphan:X8} ({gate}), beside 0x{sibling.ToNodeId:X8} ({gateOf[sibling.ToNodeId]})");
				}
			}

			await db.SaveChangesAsync();
			return result;
		}

		private static ConversationEdge Branch(uint from, uint option, uint to, uint? quest, QuestState? state, ConanArchetype? archetype, Race? race, Sex? sex, uint? grant)
		{
			var edge = new ConversationEdge
			{
				FromNodeId = from, OptionId = option, ToNodeId = to, ConditionQuestId = quest, ConditionQuestState = state, ConditionArchetype = archetype,
				ConditionRace = race, ConditionSex = sex, GrantQuestId = grant
			};
			edge.Id = edge.ComputeId();
			return edge;
		}

		// A screen's own lines - its content key without the answers - which a sibling shares.
		private static string LinesOf(string contentKey)
		{
			return string.Join(",", contentKey.Split(',').Where(part => !part.StartsWith($"{AnswerCategory}:", StringComparison.Ordinal)));
		}

		/// <summary>One answer tag's player gate: exactly one of an archetype, a set of races or a sex.</summary>
		public sealed record PlayerGate(ConanArchetype? Archetype, IReadOnlyList<Race> Races, Sex? Sex)
		{
			public string Kind => Archetype != null
				? "archetype"
				: Sex != null
					? "sex"
					: "race";

			public bool SameAs(PlayerGate other)
			{
				return Archetype == other.Archetype && Sex == other.Sex && Races.SequenceEqual(other.Races);
			}

			// The gate columns of the branches it takes: one per race for a combined race tag.
			public List<(ConanArchetype? Archetype, Race? Race, Sex? Sex)> Expand()
			{
				return Races.Count == 0
					? [(Archetype, null, Sex)]
					: [.. Races.Select(r => ((ConanArchetype?)null, (Race?)r, (Sex?)null))];
			}

			public override string ToString()
			{
				return Archetype?.ToString() ?? Sex?.ToString() ?? string.Join("/", Races);
			}
		}

		public sealed class Result
		{
			/// <summary>Screens whose answers are all one kind of player's.</summary>
			public int Screens { get; set; }

			/// <summary>Branches whose gates changed to a screen's gate, and branches whose gates were cleared.</summary>
			public int Gated { get; set; }

			public int Ungated { get; set; }
			public int Unreadable { get; set; }

			/// <summary>Answers with no ciphertext in the client pages, or no key: an RDB copy without the English text.</summary>
			public int Missing { get; set; }

			public List<string> Wired { get; } = [];
			public List<string> Unreached { get; } = [];
		}
	}
}
