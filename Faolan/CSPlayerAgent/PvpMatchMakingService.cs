using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Pvp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Faolan.CSPlayerAgent
{
	// The PvP minigame queue, built message-for-message from the capture that walks it end to end
	// (`NecroL80_mage-necromancer_login_gameplay_annotated_group-finder_pvp-matchmaking`, t=1057..1150 - seven signups
	// and four removals, each one annotated by the player as they made it):
	//
	//   c PvPMatchMakingPutIntoMatchMaking(map, type, bringTeam, queueType)
	//                                     -> s DispatchPvPMatchMakingYouAreInMatchMaking(the request + two flags)
	//   c PvPMatchMakingRemoveFromMatchMaking()   -> s the empty 0x2081 ack
	//   c PvPMatchMakingRequestInfo(queueType)    -> s DispatchPvPMatchMakingInfoRequestReturn(the live board)
	//   c PvPMatchMakingIsInMatchMaking()         -> queued: s DispatchPvPMatchMakingYouAreInMatchMaking, ShowFifo 0;
	//                                                not queued: no packet at all
	//
	// A character holds exactly one signup, which the capture shows rather than assumes: every `PutIntoMatchMaking`
	// raises its own map's count by one and drops the previously chosen map's count by one in the same board, and
	// `PvPMatchMakingRemoveFromMatchMaking` takes no argument, so there is only ever one thing to remove.
	//
	// Matchmaking proper is deliberately not modelled here. Forming a match out of the queue would mean sending
	// `DispatchPvPMatchMakingWantsToStart` / `...YouJoinedMatch` / `...StartClicked` and running a minigame instance,
	// and `PvPMatchRules_c`, the element three of those carry, has zero captured instances and an unpinned column
	// layout (docs/re/minigame-massivepvp-messages.md, `[V0: the PvPMatchRules_c element layout]`). What is built here
	// is the whole of what the corpus shows: the queue, its board and the acks. PvpMatchService runs the formation on
	// top of it.
	public sealed class PvpMatchMakingService(ILogger<CsPlayerAgentListener> logger, TeamService teams, [FromKeyedServices(CsPlayerAgentServices.ConnectionsKey)] ConnectionRegistry connections)
	{
		// characterId -> the one signup it holds. Removed by RemoveFromMatchMaking and by the disconnect hook, so a
		// logged-off queuer stops being counted (retail's board is live state, and a stale row is a visible lie).
		// The sequence makes Queued() FIFO: a ConcurrentDictionary enumerates in arbitrary order, and the match
		// formation's anchor (and so the formed match's leader) is meant to be the longest-queued signup.
		private readonly ConcurrentDictionary<uint, (long Seq, PvpMatchMakingSignup Signup, bool AsTeamMember)> _signups = [];

		private long _nextSeq;

		// Every (type, map, queueType) anyone has signed up for since this process started. Retail keeps listing a
		// queue at 0 once it has appeared - the capture's board still carries `The Call of Jhebbal Sag` at zero long
		// after the player dequeued it - so the registry is separate from the counts and only ever grows.
		private readonly ConcurrentDictionary<(uint MinigameType, uint MapId, uint QueueType), byte> _knownQueues = [];

		/// <summary>c2s 0x2052: sign up. Replaces whatever signup this character held.</summary>
		public async Task HandlePutIntoMatchMaking(INetworkClient client, PvpMatchMakingSignup signup)
		{
			var characterId = client.Session.Character.Id;

			Record(characterId, signup, false);
			await Send(client, PvpMatchMakingStatusCodec.Method, PvpMatchMakingStatusCodec.Build(signup, false));

			if (signup.IsAnyAvailable)
				logger.LogInformation("PvP matchmaking: {CharacterId:X8} signed up for the first available minigame.", characterId);
			else
				logger.LogInformation("PvP matchmaking: {CharacterId:X8} signed up for map {MapId} (type {Type}, queue {Queue}).", characterId, signup.MapId, signup.MinigameType,
					signup.QueueType);

			if (!signup.BringTeam)
				return;

			// `i_bBringTeam` is 0 in every captured signup, so the corpus shows only the solo side of this. It is a
			// real field the client sets from its own checkbox, though, and ignoring it would silently queue one
			// character where the player asked for six. Each member is queued for the same minigame and gets the same
			// acknowledgement message with `i_AsTeamMember` set, which is the one field on that message whose purpose
			// is exactly this. No uncaptured message shape goes out.
			var members = teams.TeamOf(characterId) is { } teamId
				? teams.MembersOf(teamId).Where(m => m != characterId).ToList()
				: [];

			if (members.Count == 0)
			{
				logger.LogInformation("PvP matchmaking: {CharacterId:X8} asked to bring its team, but it is not in one; the signup stands alone.", characterId);
				return;
			}

			foreach (var member in members)
			{
				Record(member, signup, true);
				if (connections.ForCharacter(member) is { } memberClient)
					await Send(memberClient, PvpMatchMakingStatusCodec.Method, PvpMatchMakingStatusCodec.Build(signup, true));
			}

			logger.LogInformation("PvP matchmaking: {CharacterId:X8} brought {Count} team member(s) into the queue.", characterId, members.Count);
		}

		/// <summary>c2s 0x2053: withdraw. Answered by the empty 0x2081, ~0.3 s later in all four captured removals.</summary>
		public async Task HandleRemoveFromMatchMaking(INetworkClient client)
		{
			var characterId = client.Session.Character.Id;
			if (_signups.TryRemove(characterId, out _))
				logger.LogInformation("PvP matchmaking: {CharacterId:X8} left the queue.", characterId);
			else
				logger.LogDebug("PvP matchmaking: {CharacterId:X8} left the queue while holding no signup.", characterId);

			// The ack's name comes from the client: 0x81's own override raises the feedback token
			// `YouAreNoLongerInPvPMatchMaking`, which is what this is - the answer to a withdrawal. says the same thing from the client's side, which is the corroboration that
			// reading never had.
			await Send(client, (uint)CSPlayerInterfaceMethods.DispatchPvPMatchMakingRemovedFromMatchMaking, []);
		}

		/// <summary>
		///     c2s 0x2055: "am I queued?", which the client asks when its minigame window opens. A queued character gets
		///     its signup back; one that is not queued gets no packet at all.
		/// </summary>
		/// <remarks>
		///     The reply is the signup's own acknowledgement with <c>i_ShowFifo</c> 0, so the client restores its window
		///     without repeating the "you are now queued" line. All 27 captured questions follow the rule: the 3 asked
		///     while queued are answered, the 24 asked while not queued are not.
		/// </remarks>
		public async Task HandleIsInMatchMaking(INetworkClient client)
		{
			if (!_signups.TryGetValue(client.Session.Character.Id, out var held))
				return;

			var signup = held.Signup;
			await Send(client, PvpMatchMakingStatusCodec.Method,
				PvpMatchMakingStatusCodec.Build(new PvpMatchMakingStatus(signup.MapId, signup.MinigameType, false, held.AsTeamMember, signup.QueueType)));
		}

		/// <summary>c2s 0x2054: the board poll. The reply is the same for every queueType the client asks about.</summary>
		public async Task HandleRequestInfo(INetworkClient client, uint queueType)
		{
			// 297 of the 298 captured requests carry queueType 0 and one carries 1; the reply's board is the whole
			// board either way, so the argument is logged rather than applied.
			if (queueType != 0)
				logger.LogDebug("PvPMatchMakingRequestInfo asked about queue type {QueueType}; retail's reply is the whole board regardless.", queueType);

			await Send(client, PvpMatchMakingInfoCodec.Method, PvpMatchMakingInfoCodec.Build(Board()));
		}

		/// <summary>The live board: the sticky queue registry, counted against the signups held right now.</summary>
		public PvpMatchMakingInfo Board()
		{
			var held = _signups.Values.Select(v => v.Signup).ToList();

			return PvpMatchMakingBoard.From(
				_knownQueues.Keys,
				held.Where(s => !s.IsAnyAvailable).Select(s => (s.MinigameType, s.MapId, s.QueueType)),
				(uint)held.Count(s => s.IsAnyAvailable));
		}

		/// <summary>
		///     The live signups, for the match-formation pass: PvpMatchService pairs compatible ones after each new
		///     signup. Snapshot semantics - formation dequeues through <see cref="Forget" />.
		/// </summary>
		public IReadOnlyList<(uint CharacterId, PvpMatchMakingSignup Signup)> Queued()
		{
			return _signups.OrderBy(kv => kv.Value.Seq).Select(kv => (kv.Key, kv.Value.Signup)).ToList();
		}

		/// <summary>
		///     Drop a character's signup: the disconnect hook, and the dequeue when a formed match consumes it - the
		///     board stops counting someone who is gone either way.
		/// </summary>
		public void Forget(uint characterId)
		{
			if (_signups.TryRemove(characterId, out _))
				logger.LogDebug("PvP matchmaking: dropped {CharacterId:X8}'s signup (disconnect or match formation).", characterId);
		}

		private void Record(uint characterId, PvpMatchMakingSignup signup, bool asTeamMember)
		{
			_signups[characterId] = (System.Threading.Interlocked.Increment(ref _nextSeq), signup, asTeamMember);

			// A "join first available" signup is counted in the board's NumberOfAnyApplies, not listed as a queue -
			// the capture never grows a type-0 group when the player checks that box.
			if (!signup.IsAnyAvailable)
				_knownQueues.TryAdd((signup.MinigameType, signup.MapId, signup.QueueType), 0);
		}

		private static Task Send(INetworkClient client, uint method, byte[] body)
		{
			return TeamService.SendToClient(client, (CSPlayerInterfaceMethods)method, body);
		}
	}
}
