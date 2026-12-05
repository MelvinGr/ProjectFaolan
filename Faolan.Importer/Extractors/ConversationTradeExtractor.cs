using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.Text;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Extractors
{
	/// <summary>
	///     The dialogue lines a quest hand-in's trade window follows: the LDB id of the NPC line spoken right before each
	///     captured <c>KnubotStartTrade</c>, such as the Blacksmith's "My thanks. May I see?" (50002:23867).
	/// </summary>
	/// <remarks>
	///     The conversation graph does not keep the window (the extractor stores the five dialogue records only), and a
	///     line is the stable key for where it opens: the same line on the same NPC is the same point in the script.
	///     Each window is parsed whole by <see cref="KnubotStartTradeCodec" />, so a grammar change fails the import
	///     rather than counting a window that was misread.
	/// </remarks>
	public static class ConversationTradeExtractor
	{
		/// <summary>The category of an NPC's spoken lines.</summary>
		public const string LineCategory = "50002";

		public static List<uint> Extract(IEnumerable<CapturedPacket> packets)
		{
			var lines = new List<uint>();
			uint? lastLine = null;
			foreach (var p in packets)
			{
				if (!p.IsDownload || !p.IsIirCarrier)
					continue;

				if (p.SubOpcode == ConversationScreenDecoder.OpenChatWindow)
				{
					lastLine = null; // a new conversation: nothing has been said in it yet
				}
				else if (p.SubOpcode == ConversationScreenDecoder.AppendText)
				{
					if (KnubotCodec.Parse(p.Body.AsSpan(sizeof(uint))) is KnubotAppendTextIIR text)
					{
						var screen = RemoteFormatScreenCodec.Parse(Encoding.Latin1.GetString(text.Xml));
						lastLine = screen.Category == LineCategory && uint.TryParse(screen.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
							? id
							: null;
					}
				}
				else if (p.SubOpcode == KnubotStartTradeCodec.Opcode)
				{
					KnubotStartTradeCodec.Parse(p.Body.AsSpan(sizeof(uint)));
					if (lastLine is { } line)
						lines.Add(line);
				}
			}

			return lines;
		}
	}
}
