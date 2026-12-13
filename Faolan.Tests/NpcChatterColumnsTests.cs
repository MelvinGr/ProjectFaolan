using System;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Crypt;
using Faolan.Core.Database;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Text;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// Ambient NPC barks are stored columnized, like their StockPhrase sibling: the captured
	//   <remoteformat token="sayinchat(16)|conversation1(3)|RenownBystanderLovers" category="50015" key="..." knubot="0"  >
	// is lifted into typed columns and rebuilt at send time (WorldBroadcaster -> NpcChatterCodec.Build), so
	// there is no verbatim blob left to replay. These tests are what makes that safe: the constructed string must be
	// byte-identical to what retail sent, because the client is fed these bytes as-is - the `key` is a
	// client-validated content hash and the token addresses a specific line in a specific conversation.
	public class NpcChatterColumnsTests
	{
		// A real captured bark (template 11852, the RenownBystanderLovers group). Note the XML entity in the key and
		// the double space before '>' - the empty antitag slot. Both must survive the round trip untouched.
		private const string CapturedBark =
			"<remoteformat token=\"sayinchat(16)|conversation1(3)|RenownBystanderLovers\" category=\"50015\" key=\"]&#39;siB8WQ*b25XY8J7Gd*\" knubot=\"0\"  ></remoteformat>";

		[Fact]
		public void ParseChatter_ThenBuild_ReproducesTheCapturedBark_ByteForByte()
		{
			var row = NpcChatterColumns.ToRow(NpcChatterCodec.Parse(CapturedBark));

			Assert.NotNull(row);
			Assert.Equal(16u, row.SayInChat);
			Assert.Equal("conversation1", row.Channel);
			Assert.Equal(3u, row.ChannelCount);
			Assert.Equal("RenownBystanderLovers", row.Group);
			Assert.Equal(50015u, row.Category);
			Assert.Equal(0u, row.Knubot);
			Assert.Empty(row.Parameters);

			// The key is stored decoded (the 128-bit TEA key) and renders back to the captured attribute exactly,
			// XML entity included - that round-trip is the claim, not the storage form.
			Assert.Equal("]&#39;siB8WQ*b25XY8J7Gd*", LdbKey.ToWire(row.FormatKey));
			Assert.Equal(CapturedBark, NpcChatterCodec.Build(row));
		}

		// The `sendtell` crier bark, the only captured one with a parameter - and its value is the capturing player's
		// character name. Two things have to hold at once: the columns must reproduce the captured string exactly
		// when handed that value back (so the import gate can prove nothing was lost), and the row itself must carry
		// only the slot name, so the real name never reaches faolan.sql. Its channel is also why Channel is a
		// string rather than a parsed conversation index - "sendtell" has no number.
		[Fact]
		public void ParseChatter_KeepsTheDetectedCharSlotButNotItsCapturedValue()
		{
			const string captured =
				"<remoteformat token=\"sayinchat(57)|sendtell(3)|RenownCrier\" category=\"50015\" key=\".&#39;eMV&#92;79&quot;!GSlWOqs*sl\" knubot=\"0\"  ><parameter value=\"7;Sonja\" name=\"DetectedChar.name\" /></remoteformat>";

			var bark = NpcChatterCodec.Parse(captured);
			var parameterValue = NpcChatterColumns.SessionValueOf(bark);
			var row = NpcChatterColumns.ToRow(bark);

			Assert.NotNull(row);
			Assert.Equal("sendtell", row.Channel);
			Assert.Equal(57u, row.SayInChat);
			Assert.Equal("RenownCrier", row.Group);
			Assert.Equal("DetectedChar.name", Assert.Single(row.Parameters).Name);
			Assert.Null(Assert.Single(row.Parameters).Value); // session slot - the captured name is not stored
			Assert.Equal("Sonja", parameterValue);

			// Byte-exact when the captured value is handed back - what the importer gates on.
			Assert.Equal(captured, NpcChatterCodec.Build(row, parameterValue));

			// ...but the row alone renders the slot empty, carrying no captured name.
			Assert.DoesNotContain("Sonja", NpcChatterCodec.Build(row), StringComparison.Ordinal);
			Assert.Contains("name=\"DetectedChar.name\"", NpcChatterCodec.Build(row), StringComparison.Ordinal);

			// And a live player's name renders into the slot at send time.
			Assert.Contains("7;Valeria", NpcChatterCodec.Build(row, "Valeria"), StringComparison.Ordinal);
		}

		// The Iron Tower barks (xxx_rogue-assassin_login_level80_20260808-1610 and -1612_b): their channels carry a space
		// or an underscore and their groups carry spaces, and each must still lift into columns and rebuild byte-exact.
		[Theory]
		[InlineData("<remoteformat token=\"sayinchat(12)|ironmaiden torture(13)|Iron Tower - ExecutionerCombat\" category=\"50015\" key=\"zJOSRy2tN7+OyvI`LO@)\" knubot=\"0\"  ></remoteformat>",
			12u, "ironmaiden torture", 13u, "Iron Tower - ExecutionerCombat")]
		[InlineData("<remoteformat token=\"sayinchat(125)|msgandeventhandler(3)|Iron Tower - DesumoController\" category=\"50015\" key=\",&amp;X%uwx.3/!-nQ&quot;%e!Dz\" knubot=\"0\"  ></remoteformat>",
			125u, "msgandeventhandler", 3u, "Iron Tower - DesumoController")]
		[InlineData("<remoteformat token=\"sayinchat(142)|ddr_controller(13)|Iron Tower - DesumoController\" category=\"50015\" key=\"MaIfi&#92;oTuGPeVKNJ3i98\" knubot=\"0\"  ></remoteformat>",
			142u, "ddr_controller", 13u, "Iron Tower - DesumoController")]
		public void ParseChatter_LiftsABarkWhoseChannelAndGroupCarrySpaces_ByteExact(string captured, uint sayInChat, string channel, uint channelCount, string group)
		{
			var row = NpcChatterColumns.ToRow(NpcChatterCodec.Parse(captured));

			Assert.Equal(sayInChat, row.SayInChat);
			Assert.Equal(channel, row.Channel);
			Assert.Equal(channelCount, row.ChannelCount);
			Assert.Equal(group, row.Group);
			Assert.Empty(row.Parameters);
			Assert.Equal(captured, NpcChatterCodec.Build(row));
		}

		// Anything that is not a bark must fail to parse rather than be half-read into columns - the importer turns a
		// null into a rejected import, which is the only way an undecodable line surfaces at all now that there is no
		// blob to fall back on.
		[Theory]
		[InlineData("")]
		[InlineData("not xml at all")]
		[InlineData("<remoteformat id=\"5\" category=\"50015\" key=\"k\" knubot=\"0\"  ></remoteformat>")] // a screen, not a bark
		[InlineData("<remoteformat token=\"conversation1(3)|RenownBystanderLovers\" category=\"50015\" key=\"k\" knubot=\"0\"  ></remoteformat>")] // no sayinchat
		[InlineData("<remoteformat token=\"sayinchat(1)|conversation1(3)|Grp\" category=\"50015\" key=\"k\" knubot=\"0\" >")] // truncated: no closing tag
		public void ParseChatter_RejectsAnythingThatIsNotABark(string xml)
		{
			Assert.Throws<CodecParseException>(() => NpcChatterCodec.Parse(xml));
		}

		// The Damsel in Distress bark carries two slots, one of them content. Before this the grammar allowed
		// one and the importer aborted the entire run on it. The two must round-trip together and be treated
		// differently: `Target.Name` is the addressed player (regenerated, never stored), while `helptext` is a
		// `<localized>` element that is the line's content and must survive into the DB.
		[Fact]
		public void ParseChatter_KeepsBothSlotsOfATwoParameterBark_ContentStoredSessionBlanked()
		{
			const string captured =
				"<remoteformat token=\"sayinchat(9)|event(2)|RnBLadyInDistressBrainScript\" category=\"50015\" key=\"!i*X_QMyCa&#39;5_jz!CSRU\" knubot=\"0\"  >"
				+ "<parameter value=\"7;Sonja\" name=\"Target.Name\" />"
				+ "<parameter value=\"7;&lt;localized token=&quot;helptext(8)|RnBLadyInDistressBrainScript|initialvalue&quot; category=&quot;50025&quot; flags=&quot;&quot; key=&quot;Q(0WTe92/HbY`P?vHEv@&quot; &gt;\" name=\"helptext\" />"
				+ "</remoteformat>";

			var bark = NpcChatterCodec.Parse(captured);
			var parameterValue = NpcChatterColumns.SessionValueOf(bark);
			var row = NpcChatterColumns.ToRow(bark);

			Assert.NotNull(row);
			Assert.Equal("event", row.Channel);
			Assert.Equal(9u, row.SayInChat);
			Assert.Equal("RnBLadyInDistressBrainScript", row.Group);
			Assert.Equal(2, row.Parameters.Count);

			var slots = row.Parameters.OrderBy(x => x.Ordinal).ToList();
			Assert.Equal("Target.Name", slots[0].Name);
			Assert.Null(slots[0].Value); // session state - the capturing player's name is not stored
			Assert.Equal("helptext", slots[1].Name);
			Assert.Contains("localized", slots[1].Value!, StringComparison.Ordinal); // content - kept verbatim
			Assert.Equal("Sonja", parameterValue);

			// Byte-exact when the captured session value is handed back - what the import gate requires.
			Assert.Equal(captured, NpcChatterCodec.Build(row, parameterValue));

			// The row alone renders the session slot empty but keeps the content slot intact, and order is preserved.
			var alone = NpcChatterCodec.Build(row);
			Assert.DoesNotContain("Sonja", alone, StringComparison.Ordinal);
			Assert.Contains("name=\"helptext\"", alone, StringComparison.Ordinal);
			Assert.True(alone.IndexOf("Target.Name", StringComparison.Ordinal) < alone.IndexOf("helptext", StringComparison.Ordinal));
		}

		// Whole-table consistency, not fidelity - the same distinction as InnerElementXmlTests. The value it builds
		// from is our own output, so it proves the columns express a legal bark, not that they match retail. Fidelity
		// is the two [Fact] cases above, whose strings are real captured barks.
		[Fact]
		public async Task EveryShippedBark_IsExpressibleAndSelfConsistent()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var rows = await db.NpcChatter.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
			Assert.NotEmpty(rows);

			foreach (var row in rows)
			{
				var built = NpcChatterCodec.Build(row);
				var reparsed = NpcChatterColumns.ToRow(NpcChatterCodec.Parse(built));
				Assert.NotNull(reparsed);
				Assert.Equal(built, NpcChatterCodec.Build(reparsed));
				Assert.Equal(50015u, row.Category); // the ambient-chatter category, uniform across the corpus
			}
		}

		// The send-time fill. Everything above already proved the codec renders a name into the session slot
		// when it is given one - what was missing is that nothing ever gave it one. The world layer caches each NPC
		// type's barks once, at spawn, where no recipient exists, and the chat tier broadcast that one body to
		// everybody - so the client rendered the macro literally and the player read
		// "You should consider joining a guild, {DetectedChar.name}!".
		[Fact]
		public void AddressedBark_RendersEachRecipientsOwnName()
		{
			var row = NpcChatterColumns.ToRow(NpcChatterCodec.Parse(
				"<remoteformat token=\"sayinchat(57)|sendtell(3)|RenownCrier\" category=\"50015\" key=\".&#39;eMV&#92;79&quot;!GSlWOqs*sl\" knubot=\"0\"  ><parameter value=\"7;Sonja\" name=\"DetectedChar.name\" /></remoteformat>"));

			// What the world layer caches: the slot is present and empty (no captured name rides along).
			var cached = NpcChatterColumns.ToBark(row);
			Assert.DoesNotContain("Sonja", NpcChatterCodec.Build(cached), StringComparison.Ordinal);

			var toNecroL80 = NpcChatterCodec.Build(NpcChatterBarks.Addressed(cached, "NecroL80"));
			var toValeria = NpcChatterCodec.Build(NpcChatterBarks.Addressed(cached, "Valeria"));

			Assert.Contains("7;NecroL80", toNecroL80, StringComparison.Ordinal);
			Assert.Contains("7;Valeria", toValeria, StringComparison.Ordinal);
			Assert.NotEqual(toNecroL80, toValeria); // two listeners, two bodies - it cannot be one broadcast
			Assert.DoesNotContain("{", toNecroL80, StringComparison.Ordinal); // no macro left for the client to render raw
		}

		// A bark with no session slot is the same body for everyone - the fill must not disturb it (and returns the
		// identical instance, so the common case costs nothing).
		[Fact]
		public void ABarkWithNoSessionSlot_IsUntouchedByTheFill()
		{
			var cached = NpcChatterColumns.ToBark(NpcChatterColumns.ToRow(NpcChatterCodec.Parse(CapturedBark)));

			Assert.Same(cached, NpcChatterBarks.Addressed(cached, "NecroL80"));
			Assert.Equal(NpcChatterCodec.Build(cached), NpcChatterCodec.Build(NpcChatterBarks.Addressed(cached, "Valeria")));
		}
	}
}
