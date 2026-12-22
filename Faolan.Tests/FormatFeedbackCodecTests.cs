using System;
using System.Text;
using Faolan.Core.Network.Codecs.Text;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// Byte-exact construct + round-trip for the FormatFeedbackIIR (0x8D5A8B6B) body - AoC's on-screen feedback /
	// FIFO-message overlay (not chat). Oracles: the GenericDisplayAreaName zone-name banner (NecroL80 Has-inventory
	// frame 1753) and the LostGraceEffect feedback line (NecroL80 changemap frame 1262). Proves the codec reconstructs the
	// captured bytes from the parsed fields (construct-don't-replay) and that Parse is its faithful inverse.
	//
	// Every captured oracle below is the whole carrier payload, which begins with the [u32 len]. That word is the
	// sender's, so the assertions are against `CapturedRecord.Bytes(...)` - the capture minus its first four bytes.
	// GameWire.SendFeedback writes that length back on via WorldIir.Send.
	public class FormatFeedbackCodecTests
	{
		private const string AreaNameBody = "000001508d5a8b6b0000c3500802e5d40100000000000000000000000001313c72656d6f7465666f726d617420746f6b656e3d" +
		                                    "2273686f776669666f6d65737361676566726f6d7365727665722838297c6d61696e2831297c47656e65726963446973706c61" +
		                                    "79417265614e616d65222063617465676f72793d22353030313822206b65793d22706341644957596853586654464465354931" +
		                                    "673722206b6e75626f743d22302220203e3c706172616d657465722076616c75653d22373b266c743b6c6f63616c697a656420" +
		                                    "63617465676f72793d262333393b3530303235262333393b20746f6b656e3d262333393b446973706c61796564546578742833" +
		                                    "297c47656e65726963446973706c6179417265614e616d657c33343734353836262333393b2667743b22206e616d653d224469" +
		                                    "73706c617965645465787422202f3e3c2f72656d6f7465666f726d61743e00000001";

		// showfifomessagefromserver(8)|main(1)|GenericDisplayAreaName - the top-of-screen zone-name banner.
		// Hoxxling_mage-heraldofxotli_login_gameplay f=7862 - discovery of point 784237, in the same frame as the
		// 2-spot DispatchValidResurrectionSpots re-send (DispatchValidResurrectionSpotsTests pins that side).
		private const string DiscoveredPoint784237Body =
			"0000012c8d5a8b6b0000c35001316e7101000000000000000000000000010d3c72656d6f7465666f726d61742069643d22323138333237323336222063617465676f72793d2231303022206b65793d224b734154474f4b604825396c40407a5b316d6f2c22206b6e75626f743d22302220203e3c706172616d657465722076616c75653d22373b266c743b6c6f63616c697a65642069643d2671756f743b3738343233372671756f743b2063617465676f72793d2671756f743b3237302671756f743b20666c6167733d2671756f743b2671756f743b206b65793d2671756f743b5674215d3026616d703b616d703b5323336354337626616d703b71756f743b2926616d703b2333393b484a65552671756f743b202667743b22202f3e3c2f72656d6f7465666f726d61743e00000001";

		// ..._guild_invite_accepted-random-gameplay-other_playersvisible f=1109 - the same message for point 784238.
		private const string DiscoveredPoint784238Body =
			"0000012c8d5a8b6b0000c35001316e7101000000000000000000000000010d3c72656d6f7465666f726d61742069643d22323138333237323336222063617465676f72793d2231303022206b65793d224b734154474f4b604825396c40407a5b316d6f2c22206b6e75626f743d22302220203e3c706172616d657465722076616c75653d22373b266c743b6c6f63616c697a65642069643d2671756f743b3738343233382671756f743b2063617465676f72793d2671756f743b3237302671756f743b20666c6167733d2671756f743b2671756f743b206b65793d2671756f743b533526616d703b71756f743b2926616d703b2333393b563f68566c4626616d703b2333393b5f6f52345d4c752e2671756f743b202667743b22202f3e3c2f72656d6f7465666f726d61743e00000001";

		// A plain-token feedback line (no parameters): the buff "LostGraceEffect" notice.
		private const string LostGraceBody = "0000008f8d5a8b6b0000c35008006f310100000000000000004200002000703c72656d6f7465666f726d617420746f6b656e3d" +
		                                     "224c6f73744772616365456666656374222063617465676f72793d2231303022206b65793d22524f3553516c5a6e2e682f4476" +
		                                     "766148262333363b57477522206b6e75626f743d22302220203e3c2f72656d6f7465666f726d61743e00000001";

		// The line an attack ends Shield of the Risen with (chat-annotated gameplay capture f13966, in the frame of the
		// end twin, 18 s into the grace): its own token and key, and flags 0 where LostGraceEffect carries 0x42000020.
		private const string HostileLostGraceBody = "000000a58d5a8b6b0000c3500802e5d40100000000000000000000000000863c72656d6f7465666f726d617420746f6b656e3d22506572666f726d6564486f7374696c65416374696f6e4c6f73744772616365456666656374222063617465676f72793d2231303022206b65793d222e3567463057434479475b714026616d703b3f714c31253022206b6e75626f743d22302220203e3c2f72656d6f7465666f726d61743e00000001";

		[Fact]
		public void HostileActionLostGrace_MatchesCapture()
		{
			var captured = CapturedRecord.Bytes(HostileLostGraceBody);
			var p = FormatFeedbackCodec.Parse(captured);

			var rebuilt = FormatFeedbackCodec.Build(p.Instance, new FeedbackLiteral(FeedbackXml.PerformedHostileActionLostGraceEffect));

			Assert.Equal(CapturedRecord.Hex(HostileLostGraceBody), Convert.ToHexStringLower(rebuilt));
		}

		// The banner refusing a quest-instance door to a player with no quest inside (the level 20-21 barbarian capture, frame
		// 74042, Ulric's Mansion): flags 0, footer 1, and no subject.
		private const string AcgDoorClosedBody = "0000019a8d5a8b6b0000c3500131b54f01000000000000000000000000017b3c72656d6f7465666f726d617420746f6b656e3d2273686f776669666f6d65737361676566726f6d736572766572283131297c6f6e7573652832297c47656e65726963414347446f6f72222063617465676f72793d22353030313822206b65793d22635f646331262339323b483834632548615f2d5b6933213f22206b6e75626f743d22302220203e3c706172616d657465722076616c75653d22373b266c743b6c6f63616c697a656420746f6b656e3d2671756f743b446f6f72436c6f7365644d657373616765283332297c47656e65726963414347446f6f727c696e697469616c76616c75652671756f743b2063617465676f72793d2671756f743b35303032352671756f743b20666c6167733d2671756f743b2671756f743b206b65793d2671756f743b4d3f25484e522f396e3933315526616d703b71756f743b5261735b38772671756f743b202667743b22206e616d653d22446f6f72436c6f7365644d65737361676522202f3e3c2f72656d6f7465666f726d61743e00000001";

		[Fact]
		public void GenericAcgDoorClosed_MatchesCapture()
		{
			var captured = CapturedRecord.Bytes(AcgDoorClosedBody);
			var p = FormatFeedbackCodec.Parse(captured);

			var rebuilt = FormatFeedbackCodec.Build(p.Instance, new FeedbackLiteral(FeedbackXml.GenericAcgDoorClosed));

			Assert.Equal(CapturedRecord.Hex(AcgDoorClosedBody), Convert.ToHexStringLower(rebuilt));
		}

		[Fact]
		public void BuildAreaNameXml_MatchesCapturedBanner()
		{
			// The area-name banner is fully reconstructable from just its localized-text id: rebuild the whole
			// captured AreaNameBody from BuildAreaNameXml(3474586) + the captured instance/typeFlags/footer.
			var captured = CapturedRecord.Bytes(AreaNameBody);
			var p = FormatFeedbackCodec.Parse(captured);

			var xml = AreaNameBannerCodec.Build(3474586);
			var rebuilt = FormatFeedbackCodec.Build(p.Instance, p.TypeFlags, p.Footer, xml);

			Assert.Equal(CapturedRecord.Hex(AreaNameBody), Convert.ToHexStringLower(rebuilt));
		}

		[Fact]
		public void BuildLostGraceEffectXml_MatchesCapturedLine()
		{
			// The "lost the grace" line (shown when the Shield of the Risen is lost to an aggressive action) is a fixed
			// token+key string - rebuild the whole captured LostGraceBody from BuildLostGraceEffectXml() + the captured
			// instance/typeFlags/footer. Proves the key is a constant, not a per-send nonce (same bytes in two captures).
			var captured = CapturedRecord.Bytes(LostGraceBody);
			var p = FormatFeedbackCodec.Parse(captured);

			var xml = FeedbackXml.LostGraceEffect;
			var rebuilt = FormatFeedbackCodec.Build(p.Instance, p.TypeFlags, p.Footer, xml);

			Assert.Equal(CapturedRecord.Hex(LostGraceBody), Convert.ToHexStringLower(rebuilt));
			Assert.Equal(FormatFeedbackCodec.EffectLineTypeFlags, p.TypeFlags);
		}

		// The "resurrection point discovered" banner - the toast that actually fires when a player walks near an
		// undiscovered point, sent in the same frame as the spots re-send that adds it to their list. Two captured
		// occurrences, different points: the outer key is identical in both (fixed per message id) while the inner
		// per-point name key differs, which is what identifies the latter as a property of the point's category-270
		// string rather than of the message. Rebuilt whole from the captured instance/typeFlags/footer.
		[Theory, InlineData(784237u, "Vt!]0&amp;amp;S#3cT3v&amp;quot;)&amp;#39;HJeU", DiscoveredPoint784237Body),
		 InlineData(784238u, "S5&amp;quot;)&amp;#39;V?hVlF&amp;#39;_oR4]Lu.", DiscoveredPoint784238Body)]
		public void BuildRespawnPointDiscoveredXml_MatchesCapture(uint pointId, string nameKey, string capturedBody)
		{
			var p = FormatFeedbackCodec.Parse(CapturedRecord.Bytes(capturedBody));

			var xml = RespawnPointDiscoveredCodec.Build(pointId, nameKey);
			var rebuilt = FormatFeedbackCodec.Build(p.Instance, p.TypeFlags, p.Footer, xml);

			Assert.Equal(CapturedRecord.Hex(capturedBody), Convert.ToHexStringLower(rebuilt));
			Assert.Equal(FormatFeedbackCodec.FifoBannerTypeFlags, p.TypeFlags); // a FIFO banner, like the area name
		}

		[Theory, InlineData(AreaNameBody), InlineData(LostGraceBody)]
		public void Build_FromParsedFields_MatchesCapture(string capturedHex)
		{
			var captured = CapturedRecord.Bytes(capturedHex);
			var p = FormatFeedbackCodec.Parse(captured);

			var rebuilt = FormatFeedbackCodec.Build(p.Instance, p.TypeFlags, p.Footer, p.Xml);

			Assert.Equal(CapturedRecord.Hex(capturedHex), Convert.ToHexStringLower(rebuilt));
		}

		[Fact]
		public void Build_FromScratch_ProducesParsableBanner()
		{
			var xml = Encoding.ASCII.GetBytes("<remoteformat token=\"showfifomessagefromserver(8)|main(1)|GenericDisplayAreaName\" category=\"50018\" key=\"x\" knubot=\"0\"  ></remoteformat>");

			var body = FormatFeedbackCodec.Build(0x12345678, 0, 1, xml);
			var p = FormatFeedbackCodec.Parse(body);

			Assert.Equal(0x12345678u, p.Instance);
			Assert.Equal(xml, p.Xml);
		}

		[Fact]
		public void Parse_DecodesTheFifoBanner()
		{
			var p = FormatFeedbackCodec.Parse(CapturedRecord.Bytes(AreaNameBody));

			Assert.Equal(0x0802e5d4u, p.Instance); // the player's GameInterface object
			Assert.Equal(FormatFeedbackCodec.FifoBannerTypeFlags, p.TypeFlags);
			var xml = Encoding.ASCII.GetString(p.Xml);
			Assert.Contains("showfifomessagefromserver", xml);
			Assert.Contains("GenericDisplayAreaName", xml);
		}
	}
}
