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
	///         A screen is for one kind of player when it offers at least one answer tagged for a player and every tagged
	///         answer names the same one. Its untagged answers are everyone's, but the screen as a whole is the one that
	///         player is served: another player gets the screen without the tagged answer, which is a different screen.
	///         Turach's "That's piss-poor Stygian work" is the case. A Stygian is offered "[STYGIAN]You mock Stygian
	///         iron?" beside the two common answers, and four non-Stygian players are offered only the common two (a
	///         Herald of Xotli capture frame 5936 against level 1-10 barbarian 22542, level 1-5 ranger 17422, level 5-10
	///         bear shaman 3907 and a Tortage necromancer 1171). A screen that also offers untagged answers is gated only
	///         where the same option out of the same screen leads elsewhere too, to the variant other players are served:
	///         without that variant, gating it would take the common answers away from everyone else, which is worse than
	///         showing them one answer too many. Each branch into it is gated on that value and each branch into a screen that is not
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
		///     The gate a screen's tagged answers all agree on, or null when none of its answers is tagged for a player
		///     (null in <paramref name="answerTags" /> is an untagged answer) or the tagged ones name different players.
		/// </summary>
		/// <remarks>The caller vetoes a screen with an unreadable answer, whose tag is unknown rather than absent.</remarks>
		public static PlayerGate? GateOf(IReadOnlyCollection<PlayerGate?> answerTags)
		{
			ArgumentNullException.ThrowIfNull(answerTags);
			var tagged = answerTags.OfType<PlayerGate>().ToList();
			if (tagged.Count == 0)
				return null;

			var first = tagged[0];
			return tagged.All(first.SameAs)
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
			var unknownByNode = new HashSet<uint>();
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

				if (text == null)
					unknownByNode.Add(answer.ConversationNodeId);

				tags[answer.ScreenId] = TagOf(text);
			}

			var gateOf = new Dictionary<uint, PlayerGate>();
			var mixed = new HashSet<uint>();
			foreach (var (node, tags) in tagsByNode)
				if (!unknownByNode.Contains(node) && GateOf(tags.Values) is { } gate)
				{
					gateOf[node] = gate;
					if (tags.Values.Any(t => t == null))
						mixed.Add(node);
				}

			result.Screens = gateOf.Count;

			var nodes = await db.Set<ConversationNode>().AsNoTracking()
				.Select(n => new { n.Id, n.NpcTemplateId, n.ContentKey })
				.ToDictionaryAsync(n => n.Id);
			var rooted = (await db.Set<ConversationEntry>().AsNoTracking().Select(e => e.NodeId).ToListAsync()).ToHashSet();
			var edges = await db.Set<ConversationEdge>().ToListAsync();

			// A screen with untagged answers keeps its gate only beside a variant for other players: the same option out
			// of the same screen leading to a screen not gated on the same player.
			var targets = edges.ToLookup(e => (e.FromNodeId, e.OptionId), e => e.ToNodeId);
			bool Gates(uint from, uint option, uint to, PlayerGate gate)
			{
				return !mixed.Contains(to) || targets[(from, option)].Any(other => other != to && !(gateOf.TryGetValue(other, out var g) && g.SameAs(gate)));
			}

			// 1. Gate (or ungate) every branch by the screen it leads to. The gates are part of the branch's id, so a
			// change is new rows: the old one goes first, in its own save, so the two never meet in one statement.
			var replaced = new List<ConversationEdge>();
			foreach (var group in edges.GroupBy(e => (e.FromNodeId, e.OptionId, e.ConditionQuestId, e.ConditionQuestState, e.ToNodeId)))
			{
				var want = gateOf.TryGetValue(group.Key.ToNodeId, out var g) && Gates(group.Key.FromNodeId, group.Key.OptionId, group.Key.ToNodeId, g)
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
			/// <summary>Screens offering answers tagged for one kind of player.</summary>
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
