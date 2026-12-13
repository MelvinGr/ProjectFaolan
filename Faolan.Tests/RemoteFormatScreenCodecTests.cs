using System.Linq;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.Text;
using Xunit;

namespace Faolan.Tests
{
	// Byte-exact parse/build of a remoteformat dialogue screen: proves a Knubot screen can be generated from
	// structured fields (id/category/key/knubot/antitag + named parameters) byte-for-byte, so the captured XML
	// doesn't have to be replayed. Oracles are real screens from the captured ConversationPackets.
	public class RemoteFormatScreenCodecTests
	{
		// Real AppendText screen with all three inner parameter shapes (localized token, stringentry, localized id).
		// The `name` session slot holds a placeholder, not the captured player - the grammar under test is the
		// parameter framing, which is indifferent to the string, and no real character name belongs in the repo.
		private const string AppendXml =
			"<remoteformat id=\"33600\" category=\"50002\" key=\"djaj!xgdVQpMtKta6Csp\" knubot=\"0\" antitag=\"0\" ><parameter value=\"7;&lt;localized token=&quot;Stranger&quot; category=&quot;100&quot; flags=&quot;&quot; key=&quot;&amp;#39;TXPNx_CPtJl(C`-&amp;#36;1/z&quot; &gt;\" name=\" a\" /><parameter value=\"7;&lt;localized token=&quot;Stranger&quot; category=&quot;100&quot; flags=&quot;&quot; key=&quot;&amp;#39;TXPNx_CPtJl(C`-&amp;#36;1/z&quot; &gt;\" name=\" p\" /><parameter value=\"7;&lt;localized token=&quot;Stranger&quot; category=&quot;100&quot; flags=&quot;&quot; key=&quot;&amp;#39;TXPNx_CPtJl(C`-&amp;#36;1/z&quot; &gt;\" name=\" t\" /><parameter value=\"7;&lt;localized token=&quot;Stranger&quot; category=&quot;100&quot; flags=&quot;&quot; key=&quot;&amp;#39;TXPNx_CPtJl(C`-&amp;#36;1/z&quot; &gt;\" name=\"a\" /><parameter value=\"7;&lt;stringentry string=&quot;&quot; flags=&quot;&quot; &gt;\" name=\"guildname\" /><parameter value=\"7;&lt;stringentry string=&quot;DemoL80&quot; flags=&quot;m&quot; &gt;\" name=\"name\" /><parameter value=\"7;&lt;stringentry string=&quot;Not in guild [Legacy of Cimmeria]&quot; flags=&quot;&quot; &gt;\" name=\"npcguildname\" /><parameter value=\"7;&lt;localized id=&quot;15148&quot; category=&quot;51000&quot; flags=&quot;m&quot; key=&quot;+u#I9(w2ZeOsi!lii6qs&quot; &gt;\" name=\"npcname\" /><parameter value=\"7;&lt;localized token=&quot;Stranger&quot; category=&quot;100&quot; flags=&quot;&quot; key=&quot;&amp;#39;TXPNx_CPtJl(C`-&amp;#36;1/z&quot; &gt;\" name=\"p\" /><parameter value=\"7;&lt;localized token=&quot;Stranger&quot; category=&quot;100&quot; flags=&quot;&quot; key=&quot;&amp;#39;TXPNx_CPtJl(C`-&amp;#36;1/z&quot; &gt;\" name=\"t\" /></remoteformat>";

		// Real CloseChatWindow screen (no parameters; note knubot="0"  > = empty antitag slot).
		private const string CloseXml = "<remoteformat id=\"0\" category=\"100\" key=\".fzTuEyiu7B&#92;ZYZMoq1-\" knubot=\"0\"  ></remoteformat>";

		// The close Hortensia sends after the line that starts her server-side scry script
		// (Captchabarb_rogue-barbarian_login_level18-20, KnubotCloseChatWindow): the one captured root that names its LDB
		// string by `token=` instead of `id=`, and the one parameter in the corpus with no `name=` - its value is her
		// localized name (51000:10993).
		private const string ConversationOverXml =
			"<remoteformat token=\"KnubotConversationOver\" category=\"100\" key=\"jnoU#+hI,Fn1,##LH@r7\" knubot=\"0\"  >" +
			"<parameter value=\"7;&lt;localized id=&quot;10993&quot; category=&quot;51000&quot; flags=&quot;f&quot; key=&quot;.bt72Tb&amp;amp;gS&amp;#39;&amp;#92;(3BqBzy[&quot; &gt;\" />" +
			"</remoteformat>";

		[Fact]
		public void Build_FromScratch_WithLiveStringEntry()
		{
			// Generate a screen with a live player-name parameter built from session data (no captured value).
			var screen = new RemoteFormatScreen("33600", "50002", "djaj!xgdVQpMtKta6Csp", "0", "0",
				[RemoteFormatSession.StringEntry("name", "Conan", "m"), RemoteFormatSession.StringEntry("guildname", "Cimmerians")]);

			var xml = RemoteFormatScreenCodec.Build(screen);
			Assert.Contains("string=&quot;Conan&quot; flags=&quot;m&quot;", xml);
			Assert.Contains("string=&quot;Cimmerians&quot;", xml);
			// Round-trips.
			Assert.Equal(xml, RemoteFormatScreenCodec.Build(RemoteFormatScreenCodec.Parse(xml)));
		}

		// The DB columnization: a captured screen -> ConversationScreen row (+ parameter children) -> back to
		// the wire XML must be byte-exact, so ScreensJson can be dropped for typed columns. Covers the double-space
		// "knubot=\"0\"  >" (absent antitag) and the full 10-parameter scaffold.
		[Theory, InlineData(CloseXml), InlineData(AppendXml), InlineData(ConversationOverXml)]
		public void ColumnRow_RoundTrips_ByteExact(string xml)
		{
			var row = ConversationScreenCodec.Parse(xml);
			Assert.Equal(xml, RemoteFormatScreenCodec.Build(ConversationScreenColumns.ToScreen(row)));
		}

		[Theory, InlineData(CloseXml), InlineData(AppendXml), InlineData(ConversationOverXml)]
		public void ParseThenBuild_IsByteExact(string xml)
		{
			var screen = RemoteFormatScreenCodec.Parse(xml);
			Assert.Equal(xml, RemoteFormatScreenCodec.Build(screen));
		}

		[Fact]
		public void Parse_Append_ExtractsStructure()
		{
			var s = RemoteFormatScreenCodec.Parse(AppendXml);
			Assert.Equal("33600", s.Id);
			Assert.Equal("50002", s.Category);
			Assert.Equal("0", s.Antitag);
			Assert.Equal(10, s.Parameters.Count);

			var name = s.Parameters.Single(p => p.Name == "name");
			Assert.Contains("stringentry string=\"DemoL80\" flags=\"m\"", name.InnerRaw);
			var npc = s.Parameters.Single(p => p.Name == "npcname");
			Assert.Contains("localized id=\"15148\"", npc.InnerRaw);
		}

		// The token root and the unnamed parameter are both carried as what they are - a token, not an id; no name, not
		// an empty one - so the rebuilt close is the captured one rather than an `id="0"` close with a `name=""` slot.
		[Fact]
		public void ParseAndStore_TheTokenClose_KeepsTheTokenAndTheUnnamedParameter()
		{
			var s = RemoteFormatScreenCodec.Parse(ConversationOverXml);
			Assert.Equal("KnubotConversationOver", s.Token);
			Assert.Null(s.Antitag);
			Assert.Null(Assert.Single(s.Parameters).Name);

			var row = ConversationScreenColumns.ToStoredRow(ConversationOverXml, 0);
			Assert.Equal("KnubotConversationOver", row.Token);
			Assert.Equal(0u, row.ScreenId);
			Assert.Equal(100u, row.Category);
			var parameter = Assert.Single(row.Parameters);
			Assert.Null(parameter.Name);
			Assert.Equal(InnerElementKind.Localized, parameter.Kind);
			Assert.Equal(10993u, parameter.LocalizedId);
			Assert.Equal(51000u, parameter.Category);
			Assert.Equal(ConversationOverXml, ConversationScreenCodec.Build(row));
		}

		// Parse is anchored on the whole string: anything around or between the screen's parts fails instead of being
		// skipped.
		[Theory]
		[InlineData("")]
		[InlineData("<remoteformat id=\"0\" category=\"100\" key=\"k\" knubot=\"0\"  >")] // no close tag
		[InlineData("<remoteformat id=\"0\" category=\"100\" key=\"k\" knubot=\"0\"  ></remoteformat>x")] // trailing text
		[InlineData("<remoteformat id=\"0\" category=\"100\" key=\"k\" knubot=\"0\"  >x<parameter value=\"7;v\" name=\"n\" /></remoteformat>")]
		[InlineData("<remoteformat name=\"0\" category=\"100\" key=\"k\" knubot=\"0\"  ></remoteformat>")] // neither id nor token
		public void Parse_RejectsAnythingThatIsNotAWholeScreen(string xml)
		{
			Assert.Throws<CodecParseException>(() => RemoteFormatScreenCodec.Parse(xml));
		}

		[Fact]
		public void Parse_Close_HasNoAntitagOrParameters()
		{
			var s = RemoteFormatScreenCodec.Parse(CloseXml);
			Assert.Null(s.Antitag);
			Assert.Empty(s.Parameters);
			Assert.Equal("100", s.Category);
		}

		// The female token is "f", recovered from the client rather than guessed - every captured screen carries
		// flags="m" because every capture's player was male, so a female character was declined as male in every line
		// of dialogue naming her. FUN_011012a0 reads stat 0x3B (Sex) and pushes 0x6d ('m') for 2 and 0x66 ('f') for 3,
		// with no third branch - so a sex that is neither carries no token.
		[Theory]
		[InlineData(Sex.Male, "m")]
		[InlineData(Sex.Female, "f")]
		[InlineData(Sex.Neuter, "")]
		public void WithLivePlayer_DeclinesTheNameSlotAgainstTheLivePlayersSex(Sex sex, string expected)
		{
			var live = RemoteFormatSession.WithLivePlayer(RemoteFormatScreenCodec.Parse(AppendXml), "Conan", "Cimmerians",
				RemoteFormatSession.NotInGuildLabel("Project Faolan"), sex);

			var name = Assert.Single(live.Parameters, p => p.Name == "name");
			Assert.Equal(expected, RemoteFormatSession.FlagsOf(name.InnerRaw));
		}

		// Sex.None means "no live sex", and has to leave the captured flags alone - the construct-vs-capture gates
		// re-encode a parsed screen and expect it back byte-identical.
		[Fact]
		public void WithLivePlayer_WithNoSex_KeepsTheCapturedFlags()
		{
			var parsed = RemoteFormatScreenCodec.Parse(AppendXml);
			var captured = RemoteFormatSession.FlagsOf(Assert.Single(parsed.Parameters, p => p.Name == "name").InnerRaw);
			var live = RemoteFormatSession.WithLivePlayer(parsed, "Conan", "Cimmerians", RemoteFormatSession.NotInGuildLabel("Project Faolan"));

			Assert.Equal(captured, RemoteFormatSession.FlagsOf(Assert.Single(live.Parameters, p => p.Name == "name").InnerRaw));
		}

		[Fact]
		public void WithLivePlayer_RegeneratesTheSessionSlots_KeepingTheRest()
		{
			var s = RemoteFormatSession.WithLivePlayer(RemoteFormatScreenCodec.Parse(AppendXml), "Conan", "Cimmerians", RemoteFormatSession.NotInGuildLabel("Project Faolan"));
			var xml = RemoteFormatScreenCodec.Build(s);

			// Player name regenerated (captured flags="m" preserved), guild filled, the captured player gone.
			Assert.Contains("string=&quot;Conan&quot; flags=&quot;m&quot;", xml);
			Assert.Contains("string=&quot;Cimmerians&quot;", xml);
			Assert.DoesNotContain("DemoL80", xml);
			// The NPC guild label carries our realm, not the capture's retail server.
			Assert.Contains("string=&quot;Not in guild [Project Faolan]&quot;", xml);
			Assert.DoesNotContain("Legacy of Cimmeria", xml);
			// NPC name + localized tokens untouched.
			Assert.Contains("localized id=&quot;15148&quot;", xml);
			// Root (incl. the harvested key) unchanged.
			Assert.StartsWith("<remoteformat id=\"33600\" category=\"50002\" key=\"djaj!xgdVQpMtKta6Csp\"", xml);
		}

		// What gets persisted carries no captured character / guild / server name - the slot stays (the client
		// parses the screen by parameter name and order, and `flags` drives the localized declension), the string goes.
		[Fact]
		public void ToStoredRow_BlanksTheSessionSlots_KeepingSlotAndFlags()
		{
			var row = ConversationScreenColumns.ToStoredRow(AppendXml, 0);

			Assert.Equal(10, row.Parameters.Count);
			Assert.Equal("<stringentry string=\"\" flags=\"m\" >", ConversationScreenColumns.InnerRawOf(row.Parameters.Single(p => p.Name == "name")));
			Assert.Equal("<stringentry string=\"\" flags=\"\" >", ConversationScreenColumns.InnerRawOf(row.Parameters.Single(p => p.Name == "guildname")));
			Assert.Equal("<stringentry string=\"\" flags=\"\" >", ConversationScreenColumns.InnerRawOf(row.Parameters.Single(p => p.Name == "npcguildname")));

			// Everything else is dialogue content and is stored verbatim.
			Assert.Contains("localized id=\"15148\"", ConversationScreenColumns.InnerRawOf(row.Parameters.Single(p => p.Name == "npcname")));
			Assert.All(row.Parameters, p => Assert.DoesNotContain("DemoL80", ConversationScreenColumns.InnerRawOf(p)));
			Assert.All(row.Parameters, p => Assert.DoesNotContain("Legacy of", ConversationScreenColumns.InnerRawOf(p)));
		}

		// The other captured shape of the npcguildname slot: a localized token, which is content (no name in it) and
		// must survive both the store and the live regeneration untouched.
		[Fact]
		public void LocalizedNpcGuildToken_SurvivesStoreAndRegeneration()
		{
			const string token = "<localized token=\"StrangerGuild\" category=\"100\" flags=\"\" key=\"y1SEN#hsYh/Aqi0M&quot;79g\" >";
			var xml = AppendXml.Replace("&lt;stringentry string=&quot;Not in guild [Legacy of Cimmeria]&quot; flags=&quot;&quot; &gt;",
				token.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;"));

			var row = ConversationScreenColumns.ToStoredRow(xml, 0);
			Assert.Equal(token, ConversationScreenColumns.InnerRawOf(row.Parameters.Single(p => p.Name == "npcguildname")));

			var live = RemoteFormatSession.WithLivePlayer(ConversationScreenColumns.ToScreen(row), "Conan", "", RemoteFormatSession.NotInGuildLabel("Project Faolan"));
			Assert.Equal(token, live.Parameters.Single(p => p.Name == "npcguildname").InnerRaw);
		}
	}
}
