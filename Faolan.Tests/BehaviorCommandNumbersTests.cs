using System;
using System.Linq;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Protobuf;
using Faolan.Core.Extensions;
using Faolan.GameServer.Combat;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// The player's commandqueue_server_id (field 3) is one server-owned counter per actor: each new client request's ack
	// takes the next number, so does each record the server starts on the player, and a record that closes a command
	// repeats that command's number. Echoing the client's own id there instead let a server-started record collide with
	// an open client command.
	public class BehaviorCommandNumbersTests
	{
		// Retail's landed unarmed swing request (1-5 ranger fr6947; commandqueue_client_id 0x68) and the completion
		// report that follows its ack (fr6966), which hands back the number retail gave it, 0x87.
		private const string UnarmedSwingRequest =
			"0000004a642cd3d60000c3500131b6620003000000110000001808c0c7021068280a3000520808d0860310a19b0b58406040" +
			"000000000000000000000001000000000000000000000000000bbc4b";

		private const string UnarmedCompletionReport =
			"0000004d642cd3d60000c3500131b6620002000000110000001b08c0c7021068188701280a3000520808d0860310a19b0b58406040" +
			"000000000000000000000001000000000000000000000000000bbc4b";

		[Fact]
		public void AClientCommandKeepsItsNumber_AndServerRecordsShareTheCounter()
		{
			var numbers = new BehaviorCommandNumbers();

			var swing = numbers.ForClientCommand(0x68);
			var stance = numbers.Next();
			var nextSwing = numbers.ForClientCommand(0x69);

			Assert.Equal(swing, numbers.ForClientCommand(0x68)); // its relay and its closer find the same number
			Assert.Equal([swing + 1, swing + 2], new[] { stance, nextSwing }); // one counter, never a collision
		}

		[Fact]
		public void TheFirstNumberIsOne_AsRetailsIs()
		{
			Assert.Equal(1u, new BehaviorCommandNumbers().ForClientCommand(0x68));
			Assert.Equal(1u, new BehaviorCommandNumbers().Next());
		}

		[Fact]
		public void ACommandPastTheRememberedOnes_IsNoLongerRemembered()
		{
			var numbers = new BehaviorCommandNumbers();
			numbers.ForClientCommand(1);
			Assert.True(numbers.Remembers(1));

			for (var id = 2u; id <= 65; id++)
				numbers.ForClientCommand(id);

			Assert.False(numbers.Remembers(1));
			Assert.True(numbers.Remembers(2));
		}

		[Fact]
		public void ARequestWithNoClientId_TakesAFreshNumberEachTime()
		{
			var numbers = new BehaviorCommandNumbers();

			Assert.NotEqual(numbers.ForClientCommand(0), numbers.ForClientCommand(0));
		}

		[Fact]
		public void TheAckDoesNotEchoTheClientsId_AndItsRelayAgrees()
		{
			var client = new RecordingNetworkClient(0x0131B662);
			var request = Convert.FromHexString(UnarmedSwingRequest);

			var number = CombatService.CommandNumber(client, request);
			var relay = BehaviorAcks.Relay(0x0131B662, request, CombatService.CommandNumber(client, request))!;

			Assert.NotEqual(0x68u, number);
			Assert.Equal(number, relay.Args.FromProtobuf<CommandMessage>().CommandqueueServerId);
		}

		[Fact]
		public void AFollowUpReport_IsAnsweredUnderTheNumberItHandsBack()
		{
			var client = new RecordingNetworkClient(0x0131B662);

			Assert.Equal(0x87u, CombatService.CommandNumber(client, Convert.FromHexString(UnarmedCompletionReport)));
		}

		[Fact]
		public void AFollowUpReportWithoutANumber_FallsBackToItsCommands()
		{
			var client = new RecordingNetworkClient(0x0131B662);
			var request = Convert.FromHexString(UnarmedSwingRequest);
			var opened = CombatService.CommandNumber(client, request);

			// The same command's seq-0x0002 record, carrying only the client's id.
			var report = request.ToArray();
			report.WriteU16Be(4 + 12, 0x0002);

			Assert.Equal(opened, CombatService.CommandNumber(client, report));
		}
	}
}
