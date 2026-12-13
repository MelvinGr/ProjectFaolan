using System;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.Text;
using Faolan.GameServer.Dialogue;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// The create-cutscene speech: the s2c ReceivedStockPhraseText (0x205D) reply to the client's
	// PlayStockphraseAsSubtitle request. Golden-gated against the retail create capture
	// (Blablabla_soldier-guardian_create_*): each stock phrase lives in the shipped game data (StockPhrases,
	// harvested by the importer's stock-phrases module), and building its 0x205D body with the captured threadCtx
	// must be byte-identical to the captured response. Proves the DB-sourced phrase + the build reproduce retail.
	public class StockPhraseResponderTests
	{
		// The request parse recovers the {stock_N} key + the per-session threadCtx from a captured 0x205E body.
		[Fact]
		public void ParseRequest_RecoversStockKeyAndThreadContext()
		{
			// captured c2s 0x205E: npcId {0xC350,0x2C1C} + "{stock_48}" + threadCtx 0x000077AA
			var req = Convert.FromHexString("0000c35000002c1c000a7b73746f636b5f34387d000077aa");
			var parsed = PlayStockphraseAsSubtitleCodec.Parse(req);

			Assert.Equal("{stock_48}", parsed.StockKey);
			Assert.Equal(0x000077aau, parsed.ThreadContext);
			Assert.Equal(req, PlayStockphraseAsSubtitleCodec.Build(parsed));
		}

		// (stockKey, capturedThreadCtx, capturedFullResponseBody) triples from the guardian create capture.
		[Theory,
		 InlineData("{stock_48}", 0x000077aau,
			 "000077aa00623c72656d6f7465666f726d61742069643d2236313935222063617465676f72793d22353030303022206b65793d22676456765a2b5844616979714f415f4f512b5f2e22206b6e75626f743d223338382220203e3c2f72656d6f7465666f726d61743e"),
		 InlineData("{stock_49}", 0x000086a7u,
			 "000086a700663c72656d6f7465666f726d61742069643d2236313936222063617465676f72793d22353030303022206b65793d22556a317626616d703b6677456f714e5f6c4138626e574f7022206b6e75626f743d223338382220203e3c2f72656d6f7465666f726d61743e"),
		 InlineData("{stock_50}", 0x0000ab40u,
			 "0000ab4000623c72656d6f7465666f726d61742069643d2236313937222063617465676f72793d22353030303022206b65793d224f2c41794f542949376b542b4543724b28562e3f22206b6e75626f743d223338382220203e3c2f72656d6f7465666f726d61743e"),
		 InlineData("{stock_51}", 0x0000ab40u,
			 "0000ab40006a3c72656d6f7465666f726d61742069643d2236313938222063617465676f72793d22353030303022206b65793d224b262333393b422a4c4b535a2a2925262339323b6d725e5e7766305e22206b6e75626f743d223338382220203e3c2f72656d6f7465666f726d61743e"),
		 InlineData("{stock_52}", 0x0000cfbbu,
			 "0000cfbb00623c72656d6f7465666f726d61742069643d2236313939222063617465676f72793d22353030303022206b65793d22212d7536322e2b4e45602860656e6671612d4d4822206b6e75626f743d223338382220203e3c2f72656d6f7465666f726d61743e"),
		 InlineData("{stock_56}", 0x0000e243u,
			 "0000e24300623c72656d6f7465666f726d61742069643d2236323030222063617465676f72793d22353030303022206b65793d226c3059454128335845626c6f7934486b7548464322206b6e75626f743d223338382220203e3c2f72656d6f7465666f726d61743e")]
		public async Task ReceivedStockPhraseBody_MatchesCapture(string stockKey, uint threadCtx, string expectedHex)
		{
			await AssertReply(KalanthesType, "Kalanthes", stockKey, threadCtx, expectedHex);
		}

		// A token is numbered within its speaker: on the Tortage docks Arias's {stock_50} and {stock_51} and the Red
		// Hand leader's {stock_48} are their own lines, not Kalanthes's (a level 1-10 barbarian capture, frames 68509,
		// 68545 and 68574, knubot 245 and 665 where Kalanthes is 388).
		[Theory,
		 InlineData(AriasType, "Arias", "{stock_50}", 0x000d2517u,
			 "000d2517006a3c72656d6f7465666f726d61742069643d2235303831222063617465676f72793d22353030303022206b65793d226f34795e5e262333393b28312c636f262333363b3f404d452541485722206b6e75626f743d223234352220203e3c2f72656d6f7465666f726d61743e"),
		 InlineData(RedHandSentryType, "Red Hand Sentry", "{stock_48}", 0x000d2517u,
			 "000d251700623c72656d6f7465666f726d61742069643d2235303832222063617465676f72793d22353030303022206b65793d22282a63612f76372e444b31704d6d44564a574e3522206b6e75626f743d223636352220203e3c2f72656d6f7465666f726d61743e"),
		 InlineData(AriasType, "Arias", "{stock_51}", 0x000d4156u,
			 "000d415600623c72656d6f7465666f726d61742069643d2235323833222063617465676f72793d22353030303022206b65793d227a704975236d39314e6e37596465514445314e4422206b6e75626f743d223234352220203e3c2f72656d6f7465666f726d61743e")]
		public async Task TheSameToken_IsEachSpeakersOwnLine(uint speakerType, string speakerName, string stockKey, uint threadCtx, string expectedHex)
		{
			await AssertReply(speakerType, speakerName, stockKey, threadCtx, expectedHex);
		}

		// The create intro's Kalanthes may be a different type of the same character than the captured one: his lines
		// are found by name, and a speaker who never said a token gets nothing rather than someone else's line.
		[Fact]
		public async Task ASpeakerOfAnotherType_FindsItsCharactersLines_AndNobodyElses()
		{
			var book = new StockPhraseBook(await Repo().GetStockPhrases());

			Assert.Equal(KalanthesType, book.Resolve(OtherKalanthesType, "Kalanthes", "{stock_50}")?.NpcTemplateId);
			Assert.Equal(AriasType, book.Resolve(AriasType, "Arias", "{stock_50}")?.NpcTemplateId);
			Assert.Null(book.Resolve(0, "Nobody Captured", "{stock_50}"));
		}

		private const uint KalanthesType = 2704;
		private const uint OtherKalanthesType = 2703;
		private const uint AriasType = 8289;
		private const uint RedHandSentryType = 9548;

		private static async Task AssertReply(uint speakerType, string speakerName, string stockKey, uint threadCtx, string expectedHex)
		{
			var phrase = new StockPhraseBook(await Repo().GetStockPhrases()).Resolve(speakerType, speakerName, stockKey);
			Assert.True(phrase != null, $"no StockPhrases row for {speakerName}'s {stockKey}");
			// The payload is rebuilt from the row's columns (the raw blob column is gone), so this gate now
			// also proves the columnization is lossless - the bytes must still equal the captured reply exactly.
			var body = ReceivedStockPhraseTextCodec.Build(new ReceivedStockPhraseText(threadCtx, RemoteFormatScreenCodec.Build(RemoteFormatScreens.ForStockPhrase(phrase))));
			Assert.Equal(expectedHex, Convert.ToHexStringLower(body));
		}

		private static DatabaseRepository Repo()
		{
			var options = TestDb.ReadOnly(TestPaths.FaolanDb);
			return new DatabaseRepository(new Factory(options));
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext()
			{
				return new DatabaseContext(options);
			}

			public Task<DatabaseContext> CreateDbContextAsync(CancellationToken ct = default)
			{
				return Task.FromResult(new DatabaseContext(options));
			}
		}
	}
}
