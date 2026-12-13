using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Constants;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.Text;
using Faolan.Core.Network.Constants;
using Faolan.Core.Network.Protocol;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Dialogue
{
	/// <summary>
	///     The create-world cutscene's stock-phrase subtitle channel (Kalanthes's beach lines), distinct from the
	///     interactive <see cref="ConversationService" />.
	/// </summary>
	/// <remarks>
	///     The client fires <c>PlayStockphraseAsSubtitle</c> per line and blocks for up to 60 seconds waiting for a
	///     <c>ReceivedStockPhraseText</c> reply, so an unanswered line stalls the cutscene. The remoteformat payloads
	///     come from the <c>StockPhrases</c> table, harvested from captures by the importer's stock-phrases module and
	///     keyed by the <c>{stock_N}</c> token.
	/// </remarks>
	public sealed class StockConversationService
	{
		private readonly ICatalogRepository _database;
		private readonly ILogger _logger;
		private readonly WorldSimulation _simulation;

		// The captured lines by speaker. Loaded once: the table is small and does not change at runtime.
		private StockPhraseBook? _phrases;

		public StockConversationService(ILogger logger, ICatalogRepository database, WorldSimulation simulation)
		{
			_logger = logger;
			_database = database;
			_simulation = simulation;
		}

		internal async Task HandlePlayStockphraseAsSubtitle(INetworkClient client, byte[] requestBody)
		{
			PlayStockphraseAsSubtitle request;
			try
			{
				request = PlayStockphraseAsSubtitleCodec.Parse(requestBody);
			}
			catch (CodecParseException e)
			{
				_logger.LogWarning(e, "PlayStockphraseAsSubtitle: could not parse request body ({Len} bytes)", requestBody.Length);
				return;
			}

			var (stockKey, threadContext) = (request.StockKey, request.ThreadContext);

			var phrases = _phrases ??= new StockPhraseBook(await _database.GetStockPhrases());
			var speaker = Speaker(client, request.SpeakerInstance);
			var phrase = phrases.Resolve(speaker?.NpcTemplateId ?? 0, speaker?.Name, stockKey);
			if (phrase == null)
			{
				_logger.LogWarning(
					"PlayStockphraseAsSubtitle: no StockPhrases row for {Key} spoken by {Speaker} (type {Template}, tc=0x{Tc:X8}) - client will time out; re-run the importer's stock-phrases module against a capture that has it",
					stockKey, speaker?.Name ?? $"unknown 0x{request.SpeakerInstance:X}", speaker?.NpcTemplateId ?? 0, threadContext);
				return;
			}

			var id = client.Session.Character.Id;
			await client.SendAsync(new Rpc(Endpoints.Endpoint(RpcInterfaces.GameCharAgentType, 0x08), Endpoints.Endpoint(RpcInterfaces.GameCharInterfaceType, id),
				GameCharInterfaceMethods.DispatchReceivedStockPhraseText, ReceivedStockPhraseTextCodec.Build(new ReceivedStockPhraseText(threadContext, RemoteFormatScreenCodec.Build(RemoteFormatScreens.ForStockPhrase(phrase))))));

			_logger.LogInformation("PlayStockphraseAsSubtitle: answered {Speaker}'s {Key} (tc=0x{Tc:X8}) for client {Id}", phrase.NpcTemplate?.Name, stockKey, threadContext, id);
		}

		// The NPC the request names, in the asking player's zone.
		private WorldEntity? Speaker(INetworkClient client, uint handle)
		{
			var player = _simulation.PlayerWorldEntity(client);
			return player == null ? null : _simulation.World.ZoneForEntity(player).Entities.FirstOrDefault(e => !e.IsPlayer && e.Handle == handle);
		}

	}
}
