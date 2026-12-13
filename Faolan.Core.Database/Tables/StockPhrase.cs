using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Faolan.Core.Protobuf;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	// A cutscene stock-phrase subtitle line (e.g. Kalanthes's beach destiny lines). The client requests one by its
	// {stock_N} token via PlayStockphraseAsSubtitle (0x205E) and blocks for a ReceivedStockPhraseText (0x205D)
	// reply; the reply carries a category-50000 remoteformat payload. Harvested from captures (0x205E req -> 0x205D
	// resp), served by GameServer StockConversationService.
	//
	// A token is numbered within its speaker, not globally: the request names the speaking NPC, and `{stock_50}` is
	// Kalanthes's "your life is ending" on the beach but Arias's "Stay back" on the Tortage docks (knubot 388 and 245,
	// a level 1-10 barbarian capture, frames 3293 and 68509). So a line is keyed by its speaker's type and the token.
	//
	// The payload is columnized rather than stored as a raw `RemoteFormat` blob - every captured
	// stock phrase is a parameter-less root tag, so these four root attributes are the whole payload and the reply
	// is rebuilt with RemoteFormatXml.Build (byte-exact against the capture for all six phrases). NB the format key
	// is the remoteformat's own `key=` attribute - unrelated to this row's {stock_N} primary key.
	[PrimaryKey(nameof(NpcTemplateId), nameof(Key))]
	public class StockPhrase
	{
		// The speaker's NPC type, read off the capture's spawn of the requesting handle.
		public uint NpcTemplateId { get; set; }

		[ForeignKey(nameof(NpcTemplateId))]
		public virtual NpcTemplate NpcTemplate { get; set; } = null!;

		// Root attributes, stored as the raw attribute text the capture carries: FormatKey keeps its XML entities
		// (`&amp;`, `&#39;`, `&#92;`) exactly as sent, since the client is fed these bytes verbatim and re-escaping
		// is not round-trip safe.
		public uint Category { get; set; } // always 50000 in the captures - the stock-phrase category
		public uint Knubot { get; set; }
		public uint RemoteFormatId { get; set; }

		// The per-string LDB decryption key (LdbKey), stored as the 128-bit TEA key - the same ProtoDecryptionKey an
		// item template carries - rather than as the 20-character wire string, which LdbKey.ToWire regenerates from it
		// exactly, retail's attribute escaping included.
		//
		// Long described here as a "client-validated content hash" carried as raw attribute text. It is neither: the
		// client is not validating anything, it is decrypting - eleven LDB categories are encrypted and this is the key
		//. Text that came out blank was the client failing to decrypt, not failing a checksum.
		public virtual ProtoDecryptionKey FormatKey { get; set; } = new ProtoDecryptionKey();

		[MaxLength(32)]
		public string Key { get; set; } = null!; // the client's "{stock_N}" token
	}
}
