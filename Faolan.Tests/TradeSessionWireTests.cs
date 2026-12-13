using System.Threading.Tasks;
using Faolan.Core.Network;
using Faolan.GameServer.Economy;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// What a player trade tells each client, in the order retail tells it. A message the server owes and does not send
	// leaves a window on screen that the client cannot reconcile: a cancel with no DispatchAbortTrade cannot be closed, and
	// an accept cleared without DispatchClientNoLongerAcceptedTrade still shows as given.
	public class TradeSessionWireTests
	{
		private const uint Requester = 0x01000001;
		private const uint Target = 0x01000002;

		[Fact]
		public async Task Cancel_ClosesBothWindows()
		{
			var (trade, outbound) = OpenTrade();

			await trade.Abandon(Target, stillConnected: true);

			Assert.Equal([(nameof(ITradeOutbound.SendTradeAborted), Requester), (nameof(ITradeOutbound.SendTradeAborted), Target)], outbound.Sent);
			Assert.False(trade.IsTrading(Requester));
			Assert.False(trade.IsTrading(Target));
		}

		[Fact]
		public async Task Disconnect_ClosesOnlyThePartnersWindow()
		{
			var (trade, outbound) = OpenTrade();

			await trade.Abandon(Requester, stillConnected: false);

			Assert.Equal([(nameof(ITradeOutbound.SendTradeAborted), Target)], outbound.Sent);
		}

		[Fact]
		public async Task Disconnect_WithdrawsAnUnansweredRequest()
		{
			var (trade, _) = NewTrade();
			await trade.Request(Requester, Target);

			await trade.Abandon(Requester, stillConnected: false);
			await trade.Start(Target, Requester);

			Assert.False(trade.IsTrading(Target));
		}

		[Fact]
		public async Task ARepeatedRequest_IsShownOnce()
		{
			var (trade, outbound) = NewTrade();

			await trade.Request(Requester, Target);
			await trade.Request(Requester, Target);

			Assert.Equal([(nameof(ITradeOutbound.SendTradeRequest), Target)], outbound.Sent);
		}

		[Fact]
		public async Task AnOfferChange_WithdrawsTheAcceptOnBothWindowsAfterTheChange()
		{
			var (trade, outbound) = OpenTrade();
			await trade.Accept(Requester);
			outbound.Sent.Clear();

			await trade.SetCash(Target, 0);

			Assert.Equal(
			[
				(nameof(ITradeOutbound.SendPartnerCash), Requester), (nameof(ITradeOutbound.SendAcceptWithdrawn), Requester),
				(nameof(ITradeOutbound.SendPartnerAcceptWithdrawn), Target)
			], outbound.Sent);
		}

		// The case a player can be misled by: the one who accepted then changes their own offer. Their partner was shown
		// the accept, and must be shown it gone, or they are agreeing against an offer the other side has replaced.
		[Fact]
		public async Task TheAcceptersOwnChange_ClearsTheAcceptOnThePartnersWindow()
		{
			var (trade, outbound) = OpenTrade();
			await trade.Accept(Requester);
			outbound.Sent.Clear();

			await trade.SetCash(Requester, 0);

			Assert.Equal(
			[
				(nameof(ITradeOutbound.SendPartnerCash), Target), (nameof(ITradeOutbound.SendAcceptWithdrawn), Requester),
				(nameof(ITradeOutbound.SendPartnerAcceptWithdrawn), Target)
			], outbound.Sent);
		}

		[Fact]
		public async Task AnOfferChange_AfterBothAccepts_IsTooLate()
		{
			var (trade, outbound) = OpenTrade();
			await trade.Accept(Requester);
			await trade.Accept(Target);
			outbound.Sent.Clear();

			await trade.SetCash(Requester, 0);

			Assert.Empty(outbound.Sent); // the trade committed on the second accept; there is no table left to change
		}

		[Fact]
		public async Task AnOfferChange_WithNoAcceptGiven_WithdrawsNothing()
		{
			var (trade, outbound) = OpenTrade();

			await trade.SetCash(Target, 0);

			Assert.Equal([(nameof(ITradeOutbound.SendPartnerCash), Requester)], outbound.Sent);
		}

		[Fact]
		public async Task TheFirstAccept_IsAckedAndAnnounced_TheSecondCompletes()
		{
			var (trade, outbound) = OpenTrade();

			await trade.Accept(Requester);
			Assert.Equal([(nameof(ITradeOutbound.SendAcceptAck), Requester), (nameof(ITradeOutbound.SendPartnerAccepted), Target)], outbound.Sent);
			outbound.Sent.Clear();

			await trade.Accept(Target);
			Assert.Equal([(nameof(ITradeOutbound.SendTradeCompleted), Requester), (nameof(ITradeOutbound.SendTradeCompleted), Target)], outbound.Sent);
			Assert.False(trade.IsTrading(Requester));
		}

		private static (TradeService Trade, RecordingTradeOutbound Outbound) OpenTrade()
		{
			var (trade, outbound) = NewTrade();
			trade.Request(Requester, Target).GetAwaiter().GetResult();
			trade.Start(Target, Requester).GetAwaiter().GetResult();
			outbound.Sent.Clear();
			return (trade, outbound);
		}

		private static (TradeService Trade, RecordingTradeOutbound Outbound) NewTrade()
		{
			var connections = new ConnectionRegistry();
			connections.Add(new RecordingNetworkClient(Requester));
			connections.Add(new RecordingNetworkClient(Target));
			var outbound = new RecordingTradeOutbound();
			// No repository: none of these paths offers an item, and a trade with nothing on the table commits no rows.
			return (new TradeService(null!, connections, NullLogger.Instance, outbound), outbound);
		}
	}
}
