using System;
using System.Globalization;
using Faolan.Core.Extensions;

namespace Faolan.Core.Network.Codecs.Text
{
	// The "resurrection point discovered" FIFO banner text - retail's toast when a player walks near a point they had
	// not found yet. Sent alongside the DispatchValidResurrectionSpots re-send that adds the point to the player's
	// list (ResurrectionSpotsBody); the banner is what the player sees. Framed by
	// FormatFeedbackCodec.Build(instance, FifoBannerTypeFlags, 1, text) - the same framing as the area-name banner.
	//
	// This message identifies its string by `id=` rather than the `token=` the other feedback XML uses, so a scan for
	// `remoteformat token="..."` finds no discovery message and wrongly suggests none exists. The parameter is a
	// nested `<localized>` naming the point by its own id under category 270 - the LDB category holding the point
	// names ("Water's Edge", "Secluded Cove", ...). No name ever crosses the wire; the client resolves it.
	//
	// `NameKey` is the per-point key of that category-270 string: constant per point and different between points
	// (784237 and 784238 have different ones), unlike the outer key, which is fixed per message id. Pass the
	// capture-verbatim escaped form. Null omits the attribute - the area-name banner's nested `<localized>` has no key
	// at all and renders, so it is not required for every string.
	//
	// A string codec. The client never sends this; Parse reads it back out of a capture, which is how the importer
	// learns which point a discovery was (CaptureRespawnEffectImporter), and it throws on any other feedback string.
	public static class RespawnPointDiscoveredCodec
	{
		private const string Head = "<remoteformat id=\"218327236\" category=\"100\" key=\"KsATGOK`H%9l@@z[1mo,\" knubot=\"0\"  >" +
		                            "<parameter value=\"7;&lt;localized id=&quot;";
		private const string AfterId = "&quot; category=&quot;270&quot; flags=&quot;&quot; ";
		private const string KeyOpen = "key=&quot;";
		private const string KeyClose = "&quot; ";
		private const string Tail = "&gt;\" /></remoteformat>";

		public static string Build(RespawnPointDiscovered value)
		{
			var key = value.NameKey == null
				? ""
				: $"{KeyOpen}{value.NameKey}{KeyClose}";

			return $"{Head}{value.PointId}{AfterId}{key}{Tail}";
		}

		public static string Build(uint pointId, string? nameKey)
		{
			return Build(new RespawnPointDiscovered(pointId, nameKey));
		}

		public static RespawnPointDiscovered Parse(string xml)
		{
			if (!xml.StartsWith(Head, StringComparison.Ordinal))
				throw new CodecParseException("not a resurrection-point discovery banner");

			var idEnd = xml.IndexOf(AfterId, Head.Length, StringComparison.Ordinal);
			if (idEnd < 0 || !uint.TryParse(xml.AsSpan(Head.Length, idEnd - Head.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var pointId))
				throw new CodecParseException("discovery banner: no point id");

			var rest = xml[(idEnd + AfterId.Length)..];
			string? nameKey = null;
			if (rest.StartsWith(KeyOpen, StringComparison.Ordinal))
			{
				var keyEnd = rest.IndexOf(KeyClose, KeyOpen.Length, StringComparison.Ordinal);
				if (keyEnd < 0)
					throw new CodecParseException("discovery banner: unterminated name key");

				nameKey = rest[KeyOpen.Length..keyEnd];
				rest = rest[(keyEnd + KeyClose.Length)..];
			}

			if (rest != Tail)
				throw new CodecParseException("discovery banner: unexpected tail");

			return new RespawnPointDiscovered(pointId, nameKey);
		}
	}

	// A FIFO-banner payload - the same framing as the area-name banner.
	public sealed record RespawnPointDiscovered(uint PointId, string? NameKey) : FeedbackPayload
	{
		public override uint TypeFlags => FormatFeedbackCodec.FifoBannerTypeFlags;
		public override uint Footer => 1;
	}
}
