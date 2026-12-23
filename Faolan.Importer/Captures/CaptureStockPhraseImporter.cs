using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Faolan.Core.Crypt;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.Text;
using Faolan.Core.Protobuf;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Captures
{
	/// <summary>
	///     Harvests cutscene stock-phrase subtitles (Kalanthes's beach lines, Arias on the docks, ...) from captures.
	/// </summary>
	/// <remarks>
	///     Pairs each client PlayStockphraseAsSubtitle ([ProtoID npc][u16 len]{stock_N}[u32 threadCtx]) with the retail
	///     ReceivedStockPhraseText reply ([u32 threadCtx][u16 len][remoteformat]) by thread-context. Yields (speaker type,
	///     {stock_N}) -> the category-50000 remoteformat payload, which StockConversationService rebuilds from the row's
	///     columns. The token is numbered within its speaker, so the speaker's type is part of the line's identity: it is
	///     read off the same capture's spawn of the handle the request names, and a line whose speaker never spawned in
	///     the capture is not harvested. Every
	///     captured phrase is a parameter-less root tag, so the four root attributes are the whole payload; a phrase that
	///     arrives with parameters would not round-trip through these columns, so it is rejected loudly rather than
	///     truncated.
	/// </remarks>
	public static class CaptureStockPhraseImporter
	{
		private static readonly uint PlayStockphraseAsSubtitle = CapturedPacket.Wire(GameCharAgentMethods.PlayStockphraseAsSubtitle); // c2s request
		private static readonly uint ReceivedStockPhraseText = CapturedPacket.Wire(GameCharInterfaceMethods.DispatchReceivedStockPhraseText); // s2c reply

		public static IEnumerable<(uint NpcTemplateId, string Key, byte[] RemoteFormat)> Extract(IReadOnlyList<CapturedPacket> packets)
		{
			// The speaker's type comes off its spawn directly rather than from NpcSpawnExtractor: that one skips the
			// epic copies of a map, whose stats must not reach the catalog, and a raid's lines are spoken in one.
			var templateOf = new Dictionary<uint, uint>(); // handle -> NPC type, from the spawns seen so far
			var pending = new Dictionary<uint, (uint Template, string Key)>(); // threadCtx -> the line awaiting its reply
			var found = new Dictionary<(uint Template, string Key), byte[]>();
			foreach (var p in packets)
			{
				if (p is { IsIirCarrier: true, SubOpcode: SimpleCharFullUpdateCodec.Opcode })
				{
					if (p.Body.Length >= 16 && SpawnBodyReader.TryReadCharacterMessage(p.Body, out var spawn) && spawn.Message.npc_stats is { TemplateId: > 0 } npc)
						templateOf[p.Body.ReadU32Be(12)] = npc.TemplateId;
					continue;
				}

				if (p.Bytes.Length < 12)
					continue;

				var headerLen = (int)p.Bytes.ReadU32Be(8);
				var bodyStart = 12 + headerLen;
				if (headerLen <= 0 || bodyStart > p.Bytes.Length)
					continue;

				var body = p.Bytes.AsSpan(bodyStart);

				if (p.WireOpcode == PlayStockphraseAsSubtitle)
				{
					// [8-byte ProtoID][u16 strLen][{stock_N}][u32 threadCtx]
					if (body.Length < 8 + 2 + 4)
						continue;

					if (!templateOf.TryGetValue(body.ReadU32Be(4), out var template))
						continue;

					int strLen = body.ReadU16Be(8);
					if (10 + strLen + 4 > body.Length)
						continue;

					var key = Encoding.Latin1.GetString(body.Slice(10, strLen));
					var tc = body.ReadU32Be(10 + strLen);
					pending[tc] = (template, key);
				}
				else if (p.WireOpcode == ReceivedStockPhraseText)
				{
					// [u32 threadCtx][u16 textLen][remoteformat]
					if (body.Length < 6)
						continue;

					var tc = body.ReadU32Be(0);
					int textLen = body.ReadU16Be(4);
					if (6 + textLen <= body.Length && pending.TryGetValue(tc, out var line))
						found[line] = body.Slice(6, textLen).ToArray();
				}
			}

			return found.Select(kv => (kv.Key.Template, kv.Key.Key, kv.Value)).ToList();
		}

		public static async Task<(int Seen, int Added, int Updated)> ImportAsync(DatabaseContext db, IEnumerable<(uint NpcTemplateId, string Key, byte[] RemoteFormat)> phrases)
		{
			var types = (await db.NpcTemplates.Select(t => t.TemplateId).ToListAsync()).ToHashSet();
			int seen = 0, added = 0, updated = 0;
			foreach (var (template, key, rf) in phrases)
			{
				seen++;
				if (!types.Contains(template))
					continue; // a speaker type not in the catalog: its lines would have nobody to say them

				var screen = RemoteFormatScreenCodec.Parse(Encoding.Latin1.GetString(rf));
				if (screen.Parameters.Count > 0 || screen.Antitag != null)
					throw new InvalidOperationException(
						$"Stock phrase {key} has {screen.Parameters.Count} parameter(s)/antitag - the StockPhrases columns only model a bare root tag, so this would not round-trip. Extend the table before importing it.");

				var existing = await db.StockPhrases.FindAsync(template, key);
				var row = existing ?? new StockPhrase { NpcTemplateId = template, Key = key };
				var before = (row.RemoteFormatId, row.Category, row.Knubot, row.FormatKey);

				row.RemoteFormatId = uint.Parse(screen.Id);
				row.Category = uint.Parse(screen.Category);
				row.Knubot = uint.Parse(screen.Knubot);
				row.FormatKey = LdbKey.Decode(screen.Key) ?? new ProtoDecryptionKey();

				if (existing == null)
				{
					db.StockPhrases.Add(row);
					added++;
				}
				else if (before != (row.RemoteFormatId, row.Category, row.Knubot, row.FormatKey))
				{
					updated++;
				}
			}

			await db.SaveChangesAsync();
			return (seen, added, updated);
		}
	}
}
