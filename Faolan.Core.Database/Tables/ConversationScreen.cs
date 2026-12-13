using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Faolan.Core.Protobuf;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	// One `remoteformat` dialogue screen of a ConversationPacket: the structured form of the
	// captured <remoteformat (id="I" | token="T") category="C" key="K" knubot="N" {antitag="A"} > ... </remoteformat> XML, so the
	// runtime builds the wire XML from typed fields (RemoteFormatXml.Build / ConversationScreenColumns.ToScreen)
	// instead of storing it as text. A Knubot packet carries an ordered list of these (0..N; OpenChatWindow has
	// none). Byte-exact vs the captured screen (ConversationConstructTests). The live player name/guild are
	// regenerated into the "name"/"guildname" parameters at send time (RemoteFormatXml.WithLivePlayer).
	//
	// Keyed by its position in the tree - (node, packet, Sequence) - like its ConversationPacket parent, so a
	// re-import reproduces the same key (see ConversationNode). The leading two columns are the parent's key.
	[PrimaryKey(nameof(ConversationNodeId), nameof(PacketSequence), nameof(Sequence))]
	public class ConversationScreen
	{
		public uint ConversationNodeId { get; set; }

		public int PacketSequence { get; set; } // the owning ConversationPacket's Sequence

		[ForeignKey($"{nameof(ConversationNodeId)},{nameof(PacketSequence)}")]
		public virtual ConversationPacket Packet { get; set; } = null!;

		public uint ScreenId { get; set; } // remoteformat @id (0 for the close screen, and for a Token root)

		// The remoteformat @token, for a root that names its LDB string by token instead of by id; null for the @id
		// form. Only one captured screen uses it: Hortensia's close after the line that starts her server-side scry
		// script, token `KnubotConversationOver` with her localized name in its one (unnamed) parameter.
		[MaxLength(64)]
		public string? Token { get; set; }

		public virtual ICollection<ConversationScreenParameter> Parameters { get; set; } = [];

		public int Sequence { get; set; } // order within the packet's screen list

		// The per-string LDB decryption key (LdbKey), stored as the 128-bit TEA key - the same ProtoDecryptionKey an
		// item template carries - rather than as the 20-character wire string, which LdbKey.ToWire regenerates from it
		// exactly, retail's attribute escaping included.
		//
		// Long described here as a "client-validated content hash" carried as raw attribute text. It is neither: the
		// client is not validating anything, it is decrypting - eleven LDB categories are encrypted and this is the key
		//. Text that came out blank was the client failing to decrypt, not failing a checksum.
		public virtual ProtoDecryptionKey Key { get; set; } = new ProtoDecryptionKey(); // @key

		public uint Category { get; set; } // @category

		public uint Knubot { get; set; } // @knubot
		public uint? Antitag { get; set; } // @antitag (null = attribute absent -> the "knubot=\"0\"  >" double-space slot)
	}
}
