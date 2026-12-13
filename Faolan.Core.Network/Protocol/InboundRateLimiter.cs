using System;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using static Faolan.Core.Constants.RpcInterfaces;

namespace Faolan.Core.Network.Protocol
{
	/// <summary>The traffic classes a client's inbound frames are rate-limited by; one token bucket each.</summary>
	public enum InboundRateClass
	{
		/// <summary>Not limited: the frame passes whatever its rate.</summary>
		None,
		Movement,
		Combat,
		Chat,
		Economy
	}

	/// <summary>What the gate does with one inbound frame.</summary>
	public enum InboundVerdict
	{
		Admit,
		Drop,
		Disconnect
	}

	/// <summary>
	///     One connection's inbound token buckets: a frame in a limited class spends a token from its class's bucket and
	///     is dropped unanswered when the bucket is empty; a run of consecutive drops disconnects the client.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The classes and rates follow gonan's limiter, re-keyed from wire opcodes to the receiver interface plus
	///         method (and the PassBlob's IIR type), and tuned against retail: every client-to-server frame of every dump
	///         in the corpus was replayed through these buckets per connection, and none drops. Retail's busiest seconds
	///         are 81 movement frames and 76 <c>LookAtIIR</c>s, so combat needs a burst of at least 90 at 30/s; gonan's
	///         60 would have dropped ten retail frames in a row. Movement has the least headroom: at half these rates a
	///         retail client drops seven.
	///     </para>
	///     <para>
	///         Everything unclassified passes. That includes methods the client sends far faster than any bucket here:
	///         <c>GameCharAgentProject.RequestAggroStatus</c> peaks at about 2,000 a second and
	///         <c>UpdateQuestMarkerNPC</c> at 350 when a crowd comes into view.
	///     </para>
	///     <para>Not thread-safe: one connection's receive loop is its only caller.</para>
	/// </remarks>
	public sealed class InboundRateLimiter
	{
		/// <summary>Consecutive dropped frames that disconnect the client; any admitted frame resets the count.</summary>
		public const int DisconnectAfterDrops = 5;

		private static readonly (double PerSecond, double Burst)[] Rates =
		[
			(0, 0), // None
			(60, 120), // Movement
			(30, 120), // Combat
			(5, 10), // Chat
			(10, 20) // Economy
		];

		private readonly TimeProvider _time;
		private readonly double[] _tokens = new double[Rates.Length];
		private readonly long[] _refilledAt = new long[Rates.Length];
		private int _consecutiveDrops;

		public InboundRateLimiter(TimeProvider? time = null)
		{
			_time = time ?? TimeProvider.System;
			var now = _time.GetTimestamp();
			for (var i = 0; i < Rates.Length; i++)
			{
				_tokens[i] = Rates[i].Burst;
				_refilledAt[i] = now;
			}
		}

		/// <summary>The class a client-to-server frame is limited by.</summary>
		public static InboundRateClass Classify(in Rpc rpc)
		{
			switch (rpc.Receiver.Type)
			{
				case GameAgentType:
					switch ((GameAgentMethods)rpc.Method)
					{
						case GameAgentMethods.ChatVicinity:
							return InboundRateClass.Chat;

						case GameAgentMethods.PassBlob when rpc.Body.Length >= 8:
							// [u32 iirLength][u32 iirType]...: the IIR type picks the class.
							return (IirTypes)rpc.Body.Span.ReadU32Be(4) switch
							{
								IirTypes.CharDCMoveIIR or IirTypes.SetPosIIR => InboundRateClass.Movement,
								IirTypes.LookAtIIR or IirTypes.BehaviorControlCenterIIR or IirTypes.CharacterActionIIR => InboundRateClass.Combat,
								IirTypes.MoveInventoryItemIIR or IirTypes.DeleteItemIIR => InboundRateClass.Economy,
								_ => InboundRateClass.None
							};

						default:
							return InboundRateClass.None;
					}

				case GameCharAgentType:
					return (GameCharAgentMethods)rpc.Method switch
					{
						GameCharAgentMethods.BuyItem or GameCharAgentMethods.SellItem or GameCharAgentMethods.UndoLastSoldItem
							or GameCharAgentMethods.TryLootAll or GameCharAgentMethods.TryLootCash or GameCharAgentMethods.TryLootItem
							or GameCharAgentMethods.RequestTrade or GameCharAgentMethods.StartTrade or GameCharAgentMethods.DeclineTrade
							or GameCharAgentMethods.SetTradeCash or GameCharAgentMethods.AddTradeItem or GameCharAgentMethods.RemoveTradeItem
							or GameCharAgentMethods.MoveTradeItemInternal or GameCharAgentMethods.AcceptTrade or GameCharAgentMethods.AbortTrade
							or GameCharAgentMethods.SplitInventoryItem or GameCharAgentMethods.StackInventoryItemIfPossible
							or GameCharAgentMethods.GuildTransferMoney or GameCharAgentMethods.GuildWithdrawMoney => InboundRateClass.Economy,
						_ => InboundRateClass.None
					};

				case TradepostAgentType:
					return (TradepostAgentMethods)rpc.Method switch
					{
						TradepostAgentMethods.SendMail or TradepostAgentMethods.GetMailItems or TradepostAgentMethods.GetMailItem
							or TradepostAgentMethods.DeleteMail or TradepostAgentMethods.CancelMail or TradepostAgentMethods.TradepostSellItem
							or TradepostAgentMethods.TradepostChangeItemPrice or TradepostAgentMethods.TradepostCancelSellItem
							or TradepostAgentMethods.BuyItem => InboundRateClass.Economy,
						_ => InboundRateClass.None
					};

				default:
					return InboundRateClass.None;
			}
		}

		/// <summary>Spends a token for the frame's class, if it has one, and says whether to dispatch it.</summary>
		public InboundVerdict Admit(in Rpc rpc)
		{
			return Admit(Classify(in rpc));
		}

		/// <inheritdoc cref="Admit(in Rpc)" />
		public InboundVerdict Admit(InboundRateClass rateClass)
		{
			if (rateClass == InboundRateClass.None || TryTake((int)rateClass))
			{
				_consecutiveDrops = 0;
				return InboundVerdict.Admit;
			}

			return ++_consecutiveDrops >= DisconnectAfterDrops ? InboundVerdict.Disconnect : InboundVerdict.Drop;
		}

		private bool TryTake(int index)
		{
			var (perSecond, burst) = Rates[index];
			var now = _time.GetTimestamp();
			var elapsed = _time.GetElapsedTime(_refilledAt[index], now).TotalSeconds;
			_refilledAt[index] = now;
			_tokens[index] = Math.Min(burst, _tokens[index] + elapsed * perSecond);
			if (_tokens[index] < 1)
				return false;

			_tokens[index] -= 1;
			return true;
		}
	}
}
