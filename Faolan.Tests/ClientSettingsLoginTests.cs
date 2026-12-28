using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Cli;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.PlayerAgent;
using Faolan.Core.Network.Protocol;
using Faolan.Core.Protobuf;
using Faolan.PlayerAgent;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// What LoginCharacter answers with. A non-empty archive makes the client overwrite its own settings files, and the
	// stored one can be older than those (quitting the game from the world uploads nothing), so the reply stays empty.
	public class ClientSettingsLoginTests
	{
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public async Task LoginCharacter_LeavesTheClientsOwnSettingsAlone(bool stored)
		{
			var (options, path) = TestDb.NewSeededDatabase(CharacterId);
			try
			{
				var repo = new DatabaseRepository(new Factory(options));
				var archive = stored ? ClientSettingsBufferCodec.Build([new ClientFile("Prefs_2.xml", [1, 2, 3])]) : null;
				if (archive != null)
					await repo.SaveCharacterClientSettings(CharacterId, archive, null);

				var client = new RecordingNetworkClient(CharacterId);
				client.Session.Account.Id = (await repo.GetCharacter(CharacterId))!.AccountId;

				var login = new Rpc(new ProtoEndpoint(), new ProtoEndpoint(), PlayerAgentMethods.LoginCharacter, b => b
					.WriteUInt32(CharacterId).WriteUInt32(0x3F1).WriteString("en").WriteUInt16(0).WriteUInt16(0).WriteUInt16(0).WriteString("_").WriteUInt32(0).WriteUInt32(0));
				await new Listener(repo).Receive(client, login);

				var reply = Assert.Single(client.Sent);
				var empty = SendCharacterSettingsCodec.Build(new CharacterSettings(CharacterId, ClientSettingsBuffer.Empty));
				Assert.Equal(12, empty.Length);
				Assert.Equal(empty, reply.TakeLast(empty.Length));
				Assert.Equal(archive, (await repo.GetCharacterClientSettings(CharacterId))?.Settings);
			}
			finally
			{
				TestDb.Delete(path);
			}
		}

		private const uint CharacterId = 0x01000001;

		private sealed class Listener(IDatabaseRepository database) : PlayerAgentListener(NullLogger<PlayerAgentListener>.Instance, new ConfigurationBuilder().AddInMemoryCollection(FaolanSettings.Defaults).Build(), database)
		{
			public Task Receive(INetworkClient client, Rpc packet)
			{
				return ReceivedPacket(client, packet);
			}
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext()
			{
				return new DatabaseContext(options);
			}
		}
	}
}
