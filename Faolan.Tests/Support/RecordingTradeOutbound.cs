using System.Collections.Generic;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.GameServer.Economy;

namespace Faolan.Tests.Support
{
	/// <summary>
	///     An <see cref="ITradeOutbound" /> that records what a trade puts on the wire, as (message, recipient) pairs in
	///     send order, plus the cash and wallet values the cash tests read.
	/// </summary>
	internal sealed class RecordingTradeOutbound : ITradeOutbound
	{
		public List<(string Message, uint Recipient)> Sent { get; } = [];
		public List<(uint, ulong)> PartnerCash { get; } = [];
		public List<(uint, ulong)> Wallets { get; } = [];

		public Task SendTradeRequest(uint targetId, uint requesterId) => Record(nameof(SendTradeRequest), targetId);
		public Task SendTradeStarted(uint recipientId, uint partnerId) => Record(nameof(SendTradeStarted), recipientId);

		public Task SendPartnerCash(uint recipientId, ulong tin)
		{
			PartnerCash.Add((recipientId, tin));
			return Record(nameof(SendPartnerCash), recipientId);
		}

		public Task SendTradeItem(uint recipientId, ItemInstance offered, uint windowSlot, uint count, bool mine) => Record(nameof(SendTradeItem), recipientId);
		public Task SendTradeItemRemoved(uint recipientId, uint slot, bool mine) => Record(nameof(SendTradeItemRemoved), recipientId);
		public Task SendAcceptAck(uint recipientId) => Record(nameof(SendAcceptAck), recipientId);
		public Task SendPartnerAccepted(uint recipientId, uint partnerId) => Record(nameof(SendPartnerAccepted), recipientId);
		public Task SendAcceptWithdrawn(uint recipientId) => Record(nameof(SendAcceptWithdrawn), recipientId);
		public Task SendPartnerAcceptWithdrawn(uint recipientId) => Record(nameof(SendPartnerAcceptWithdrawn), recipientId);
		public Task SendTradeAborted(uint recipientId) => Record(nameof(SendTradeAborted), recipientId);
		public Task SendTradeCompleted(uint recipientId) => Record(nameof(SendTradeCompleted), recipientId);

		public Task SendWalletUpdate(uint characterId, ulong balanceTin)
		{
			Wallets.Add((characterId, balanceTin));
			return Record(nameof(SendWalletUpdate), characterId);
		}

		public Task SendItemRemoved(uint characterId, uint slot) => Record(nameof(SendItemRemoved), characterId);
		public Task<int?> GrantItemToCharacter(uint characterId, uint itemTemplateId, uint count) => Task.FromResult<int?>(null);
		public Task<int?> TransferItemToCharacter(uint characterId, ItemInstance instance) => Task.FromResult<int?>(null);

		private Task Record(string message, uint recipient)
		{
			Sent.Add((message, recipient));
			return Task.CompletedTask;
		}
	}
}
