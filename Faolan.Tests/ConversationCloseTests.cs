using Faolan.Core.Enums;
using Faolan.GameServer.Dialogue;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// Closing an NPC dialogue must leave it closed. The retail client signals the close with its own
	// KnubotCloseChatWindow (0xC4AF39EB, c2s - decoded from the gameplay captures, the client double-sends it);
	// our server now tears down the conversation session state on it instead of dropping it into the unknown-opcode
	// default (which left the state live and spammed a system message). With the state cleared, the next click
	// starts a fresh conversation rather than re-entering the closed one.
	public class ConversationCloseTests
	{
		[Fact]
		public void CloseOpcode_IsTheKnubotCloseChatWindowIir()
		{
			// The c2s close opcode == the same IIR type the server sends s2c to close the window.
			Assert.Equal(0xC4AF39EBu, (uint)IirTypes.KnubotCloseChatWindowIIR);
			Assert.Equal((uint)IirTypes.KnubotCloseChatWindowIIR, (uint)IirTypes.KnubotCloseChatWindowIIR);
		}

		[Fact]
		public void EndConversation_ClearsAllConversationSessionState()
		{
			var client = new RecordingNetworkClient(0x0089ABCD)
			{
				Session =
				{
					ConversationNodeId = 0x1D8A5C31,
					ConversationOptions = [7615, 0],
					ConversationNpcName = "Casilda",
					ConversationNpcHandle = 0x000818D6
				}
			};

			ConversationService.EndConversation(client);

			Assert.Null(client.Session.ConversationNodeId);
			Assert.Empty(client.Session.ConversationOptions);
			Assert.Null(client.Session.ConversationNpcName);
			Assert.Null(client.Session.ConversationNpcHandle);
			Assert.Empty(client.Sent); // a client-initiated close gets no reply (the window is already closed)
		}

		// The client can fire the greeting twice for one talk (a double click, or a click plus the interact key).
		// Answering the second re-opened the window over the first; the client closed one, which ended the conversation
		// server-side, and the answer picked on the window left standing went nowhere - a hard lock in the dialogue
		// camera. The repeat is absorbed with no reply while the screen it repeats is fresh.
		[Fact]
		public async System.Threading.Tasks.Task RepeatGreeting_ForTheOpenScreen_IsAbsorbedWithoutAReply()
		{
			var client = new RecordingNetworkClient(0x0089ABCD)
			{
				Session =
				{
					WorldEntered = true,
					ConversationNodeId = 0xB9CE6763,
					ConversationOptions = [7615, 0],
					ConversationNpcName = "Casilda",
					ConversationNpcHandle = 0x21,
					ConversationServedAt = System.DateTimeOffset.UtcNow
				}
			};
			var service = new ConversationService(null!, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, null!, null!, null!, null!, null!, null!, null!, null!, null!);

			Assert.True(await service.TryReplayConversation(client, 0, 0x21));
			Assert.Empty(client.Sent);
			Assert.Equal(0xB9CE6763u, client.Session.ConversationNodeId); // the conversation is left exactly as it was
		}

		// An answer can arrive with no conversation behind it: after a Keep with no captured refusal, the menu re-served
		// with its own window-open made the client close its window, and the answer it sent next went nowhere, leaving the
		// player locked in the dialogue. The window the answer names is closed instead of the answer being ignored.
		[Fact]
		public async System.Threading.Tasks.Task AnAnswer_WithNoConversation_ClosesItsWindow()
		{
			var client = new RecordingNetworkClient(0x0089ABCD) { Session = { WorldEntered = true } };
			var service = new ConversationService(null!, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, null!, null!, null!, null!, null!, null!, null!, null!, null!);

			await service.AdvanceConversation(client, 0, 0x10);

			Assert.Single(client.Sent);
			Assert.Null(client.Session.ConversationNodeId);
		}
	}
}
