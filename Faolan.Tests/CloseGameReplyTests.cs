using System.Linq;
using Faolan.Core.Constants;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Protocol;
using Faolan.GameServer.Wire;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// Exit Game: the client sends CharacterActionIIR kind 0x21 (CloseGame). A player's client counts down and leaves by
	// itself, so the server answers nothing; a GM's client waits for the server, which answers with DispatchQuitGame.
	public class CloseGameReplyTests
	{
		private const uint Instance = 0x02000000;

		// The record the client sends on Exit Game, as it reached this server in-client: the IIR head, kind 0x21, then
		// filler, a zero action id and filler (28 zero bytes). Retail's CloseGame has the same shape (a level 1-10
		// barbarian capture, frame 112935).
		private static readonly byte[] CloseGameRecord =
		[
			0x6B, 0x6F, 0xD3, 0x68, 0x00, 0x00, 0xC3, 0x50, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x21,
			.. Enumerable.Repeat((byte)0x00, 28)
		];

		[Fact]
		public void CloseGame_ParsesAsTheCloseGameKind_AndRebuildsByteExact()
		{
			var action = CharacterActionCodec.Parse(CloseGameRecord);

			Assert.Equal(Instance, action.Handle);
			Assert.Equal(0u, action.ActionId);
			Assert.Equal(CharacterActionCodec.CloseGameKind, action.Kind);
			Assert.Equal(CloseGameRecord, CharacterActionCodec.Build(action));
		}

		[Fact]
		public void Gm_CloseGame_IsAnsweredWithAnEmptyQuitGame()
		{
			var client = new RecordingNetworkClient(Instance);
			client.Session.Account.GmLevel = (uint)GmPrivileges.TeleportSelf;

			var reply = GameWire.BuildCloseGameReply(client, CharacterActionCodec.Parse(CloseGameRecord));

			Assert.NotNull(reply);
			var frame = Rpc.Parse(reply.Value.Serialize());
			Assert.Equal((uint)GameInterfaceMethods.DispatchQuitGame, frame.Method);
			Assert.Equal(RpcInterfaces.GameInterfaceType, frame.Receiver.Type);
			Assert.Equal(Instance, frame.Receiver.Instance);
			Assert.True(frame.Body.IsEmpty);
		}

		[Fact]
		public void Player_CloseGame_GetsNoReply()
		{
			var client = new RecordingNetworkClient(Instance);

			Assert.Null(GameWire.BuildCloseGameReply(client, CharacterActionCodec.Parse(CloseGameRecord)));
		}

		[Fact]
		public void Gm_OtherActionKind_GetsNoReply()
		{
			var client = new RecordingNetworkClient(Instance);
			client.Session.Account.GmLevel = GmRoles.All;

			Assert.Null(GameWire.BuildCloseGameReply(client, new CharacterActionIIR(Instance, 1, CharacterActionCodec.GrantKind)));
		}
	}
}
