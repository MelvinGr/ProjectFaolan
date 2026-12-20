using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Rdb;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Cli
{
	public static partial class ReportCli
	{
		// Per-NPC dialogue screens + mid-conversation quest grants per (capture, NPC).
		// Content coverage: of the NPCs and vendors the corpus actually interacted with, how many are imported.
		// Capture-relative by necessity - there is no authoritative game-wide vendor or dialogue list, retail dialogue
		// being TEA-encrypted in the RDB - so it measures import completeness of what has been seen and names the gaps
		// left to capture or decode. `--report-arg readme` rewrites the marked section of README.md; otherwise it
		// prints.
		private static async Task Coverage(IReadOnlyList<NamedCapture> captures, string? arg, string? rdbDir)
		{
			// Conversations: greeted NPCs (denominator) vs imported ConversationNodes (numerator).
			var greeted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var c in captures)
				foreach (var n in ConversationExtractor.GreetedNpcNames(c.Packets))
					greeted.Add(n);

			// Shops: vendors whose 0x2033 window appears in a dump (denominator) vs imported Shop rows (numerator).
			var vendorsSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var c in captures)
				foreach (var e in CaptureShopImporter.Extract(c.Packets))
					vendorsSeen.Add(e.VendorName);

			using var db = OpenDb();
			var convImported = (await db.ConversationNodes.Select(n => n.NpcName).Distinct().ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var shopImported = (await db.Shops.Select(s => s.VendorName).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

			// A greeted vendor opens its shop, not a conversation, so vendors (imported shops) are excluded from the
			// dialogue denominator and do not read as conversation gaps. A real conversation gap is an NPC that was
			// greeted but has neither a dialogue node nor a shop imported for it.
			var greetedTalkers = greeted.Where(n => !shopImported.Contains(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var convGaps = greetedTalkers.Where(n => !convImported.Contains(n)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

			// "Greeted" means the client clicked the NPC (a UseCharacter BCC), which is not the same as dialogue
			// having followed. So a name in convGaps is one of two very different things, wanting opposite work:
			// either the capture carries a conversation the importer dropped - a real gap - or the click produced no
			// dialogue at all, in which case the NPC is not a dialogue NPC and is only deflating the figure.
			// Splitting them needs the second population: which gap names the extractor finds a walk for.
			var walkedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var c in captures)
				foreach (var walk in ConversationExtractor.Extract(c.Packets))
					if (!string.IsNullOrEmpty(walk.NpcName))
						walkedNames.Add(walk.NpcName);

			var droppedByImporter = convGaps.Where(walkedNames.Contains).ToList();
			var noDialogueAtAll = convGaps.Where(n => !walkedNames.Contains(n)).ToList();
			var shopGaps = vendorsSeen.Where(v => !shopImported.Contains(v)).OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList();
			var convHave = greetedTalkers.Count - convGaps.Count;
			var shopHave = vendorsSeen.Count - shopGaps.Count;

			var block = new StringBuilder();
			block.AppendLine($"- **NPC conversations** — {convHave}/{greetedTalkers.Count} greeted dialogue NPCs imported ({Pct(convHave, greetedTalkers.Count)})");
			block.AppendLine($"- **Vendor shops** — {shopHave}/{vendorsSeen.Count} captured vendors imported ({Pct(shopHave, vendorsSeen.Count)})");
			if (convGaps.Count > 0)
				block.AppendLine($"  - of the {convGaps.Count} conversation gap(s): **{droppedByImporter.Count} carry a conversation in the corpus** (a real import gap), "
				                 + $"{noDialogueAtAll.Count} were clicked but produced no dialogue (not a dialogue NPC)");

			// RDB item, feat and ability template decryption - optional, since it needs the client RDB. The whole
			// catalog (type 1000020) is TEA-encrypted, and only an entry whose key has been harvested from a capture
			// can be decrypted (item quads through ItemHashHarvester, ability keys through the grants). There is no
			// plaintext category tag in the encrypted RDBH header, so an undecrypted entry's category is unknowable
			// and a per-category percentage of the total is impossible: the report gives the overall decrypted share
			// plus the absolute per-category decrypted counts.
			var rdb = string.IsNullOrEmpty(rdbDir)
				? RdbDir()
				: rdbDir;
			if (!string.IsNullOrEmpty(rdb) && Directory.Exists(rdb))
			{
				var itemIds = (await db.Items.Select(i => i.Id).ToListAsync()).ToHashSet();
				var abilityIds = (await db.Abilities.Select(a => a.Id).ToListAsync()).ToHashSet();
				using var reader = OpenRdb(rdb);
				var catalog = reader.EntriesOfType(1000020).ToList();
				int encrypted = 0, plaintext = 0, decrypted = 0, itemsDec = 0, abilitiesDec = 0;
				foreach (var e in catalog)
				{
					byte[] blob;
					try
					{
						blob = reader.ReadDecompressed(e);
					}
					catch
					{
						continue;
					}

					if (RdbReader.IsRdbh(blob))
					{
						encrypted++;
						if (itemIds.Contains(e.Id))
						{
							decrypted++;
							itemsDec++;
						}
						else if (abilityIds.Contains(e.Id))
						{
							decrypted++;
							abilitiesDec++;
						}
					}
					else
						plaintext++;
				}

				// Feats are not counted as a key gap: every feat id in the catalog is plaintext (`--report feat-keys`),
				// so feats hold no keys because they need none. Reporting "0 feat keys" would be a true number that
				// states the opposite of the truth.
				block.AppendLine(
					$"- **RDB template catalog** (type 1000020, partly TEA-encrypted) — {decrypted:N0}/{encrypted:N0} of the ENCRYPTED entries decrypted (**{Pct(decrypted, encrypted)}**), "
					+ $"from {itemsDec:N0} item and {abilitiesDec:N0} ability keys harvested from captures. (+{plaintext:N0} plaintext entries need no key at all - the feat catalog is entirely among them.)");
			}

			Console.WriteLine("Content coverage (capture-relative: of the NPCs/vendors seen in dumps, how many are imported)\n");
			Console.Write(block.ToString());
			if (convGaps.Count > 0)
			{
				Console.WriteLine($"\nconversation gaps ({convGaps.Count}) - greeted in a dump, no dialogue imported:");
				Console.WriteLine($"  IMPORT GAP ({droppedByImporter.Count}) - the corpus carries a conversation walk for these and nothing was imported:");
				Console.WriteLine($"    {(droppedByImporter.Count == 0 ? "(none)" : string.Join(", ", droppedByImporter))}");
				Console.WriteLine($"  NOT A DIALOGUE NPC ({noDialogueAtAll.Count}) - clicked, but no conversation followed in any capture:");
				Console.WriteLine($"    {(noDialogueAtAll.Count == 0 ? "(none)" : string.Join(", ", noDialogueAtAll))}");
			}
			if (shopGaps.Count > 0)
				Console.WriteLine($"\nshop gaps ({shopGaps.Count}) - a vendor window is in a dump, no Shop row:\n  {string.Join(", ", shopGaps)}");

			// Imported-content stats: the scale of the database, on one `·`-separated line.
			var stats = $"**Imported content** (the DB is the server's source of truth): " +
						$"{await db.Maps.CountAsync():N0} maps · {await db.NpcTemplates.CountAsync():N0} NPC types / {await db.NpcSpawns.CountAsync():N0} placements · " +
						$"{await db.Items.CountAsync():N0} items · {await db.Spells.CountAsync():N0} spells · {await db.Abilities.CountAsync():N0} abilities · " +
						$"{await db.Feats.CountAsync():N0} feats · " +
						$"{await db.ConversationNodes.CountAsync():N0} conversation nodes · {await db.Shops.CountAsync():N0} shops · {await db.QuestDefinitions.CountAsync():N0} quests · " +
						$"{await db.WorldObjects.CountAsync():N0} world objects · {await db.PatrolNodes.Where(n => n.ParentPath == null).CountAsync():N0} patrol routes · " +
						$"{await db.MapRegions.CountAsync():N0} client trigger volumes";
			Console.WriteLine("\n" + stats);

			if (string.Equals(arg, "readme", StringComparison.OrdinalIgnoreCase))
			{
				UpdateReadmeSection("coverage", block.ToString().TrimEnd());
				UpdateReadmeSection("stats", stats);
				Console.WriteLine("\nREADME.md coverage + stats sections regenerated.");
			}

			return;

			static string Pct(int have, int total)
			{
				return total == 0
					? "n/a"
					: $"{100.0 * have / total:0.0}%";
			}
		}

		private static readonly Regex ContinuedScreen = new("50001:[0-9]+,50002:", RegexOptions.Compiled);

		private static void ConversationStates(IReadOnlyList<NamedCapture> captures)
		{
			foreach (var c in captures)
				foreach (var g in ConversationExtractor.Extract(c.Packets).Where(e => !string.IsNullOrEmpty(e.NpcName)).GroupBy(e => e.NpcName).OrderBy(g => g.Key))
				{
					var grants = g.Where(e => e.GrantQuestId != 0).OrderBy(e => e.AnswerPath).Select(e => $"'{e.AnswerPath}'->{e.GrantQuestId}");
					// A screen that carries a line after its answer list: a server-paced run of lines (Casilda's escort), or
					// replies glued into one screen by a walk that fell out of step - see ConversationExtractor's desync rule.
					var continued = g.Select(e => ConversationGraph.ContentKeyOf(ConversationGraph.Columnize(e.Packets))).Where(k => ContinuedScreen.IsMatch(k)).ToList();
					Console.WriteLine($"{c.Name} | {g.Key} | screens={g.Count()} | continued={continued.Count} | grants=[{string.Join(", ", grants)}]");
					foreach (var key in continued)
						Console.WriteLine($"    continued: {key}");
				}
		}

		// The biggest 0x737A6DF9 FullChar snapshots across the captures: size, instance, and the byte offsets where
		// the 0x737A6DF9 subop recurs in the body (>1 => the "snapshot" is several records concatenated, not one).
		private static void SnapshotScan(IReadOnlyList<NamedCapture> captures)
		{
			var snaps = new List<(string Cap, byte[] Body)>();
			foreach (var c in captures)
				foreach (var p in c.Packets)
				{
					if (!p.IsDownload || p.SubOpcode != FullPlayerCharacterCodec.Opcode)
						continue;

					var body = p.Bytes.Length >= 16
						? p.Bytes[(12 + (int)p.Bytes.ReadU32Be(8))..]
						: [];
					if (body.Length >= 16)
						snaps.Add((c.Name, body));
				}

			foreach (var (cap, body) in snaps.OrderByDescending(s => s.Body.Length).Take(6))
			{
				var positions = new List<int>();
				for (var i = 0; i + 4 <= body.Length; i++)
				{
					if (body[i] == 0x73 && body[i + 1] == 0x7A && body[i + 2] == 0x6D && body[i + 3] == 0xF9)
						positions.Add(i);
				}

				var instance = body.ReadU32Be(12);
				Console.WriteLine(
					$"{cap[..Math.Min(46, cap.Length)],-46} size={body.Length,8} instance=0x{instance:X8} 0x{FullPlayerCharacterCodec.Opcode:X8}@[{string.Join(",", positions)}]");
				Console.WriteLine($"    first48: {Convert.ToHexString(body.AsSpan(0, Math.Min(48, body.Length)))}");

				try
				{
					var rootMsg = SnapshotRoot.Of(body.AsSpan(4)); // past the record's carrier length word
					Console.WriteLine($"    inventory-root: OK ({rootMsg.Inventories.Count} containers)");
				}
				catch (Exception ex)
				{
					Console.WriteLine($"    inventory-root: FAIL - {ex.GetType().Name}: {ex.Message}");
				}
			}
		}

		private static void NpcGenericStats(IReadOnlyList<NamedCapture> captures)
		{
			var lengths = new Dictionary<int, int>();
			var samples = new List<string>();
			int spawns = 0, withStats = 0;

			foreach (var c in captures)
			foreach (var e in NpcSpawnExtractor.Extract(c.Packets))
			{
				var body = e.Data is { Length: >= 12 }
					? e.Data[(12 + (int)e.Data.ReadU32Be(8))..]
					: null;
				if (body == null || !SpawnBodyReader.TryReadCharacterMessage(body, out var read))
					continue;

				spawns++;
				var stats = read.Message.GenericStats;
				if (stats is not { Length: > 0 })
					continue;

				withStats++;
				lengths[stats.Length] = lengths.GetValueOrDefault(stats.Length) + 1;
				if (samples.Count < 8)
					samples.Add($"{e.Name} (level {read.Message.Stats?.Level}): [{string.Join(", ", stats.Take(16))}]");
			}

			Console.WriteLine($"npc-generic-stats: {spawns} NPC spawns read, {withStats} carry generic_stats");
			foreach (var (length, n) in lengths.OrderByDescending(k => k.Value))
				Console.WriteLine($"  length {length}: {n}");

			foreach (var sample in samples)
				Console.WriteLine($"  {sample}");
		}
	}
}
