using System.Collections.Generic;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     What a player's client has been told and what the player is on: the entity handles it has spawned
	///     (<see cref="Known" />, <see cref="Confirmed" />) and the world objects it has been streamed, plus the quest
	///     id sets and the pending reach goals the tick resolves against its position.
	/// </summary>
	/// <remarks>A component of <see cref="WorldEntity" />; an NPC holds an empty one.</remarks>
	public sealed class PlayerKnowledge
	{
		/// <summary>
		///     The quest ids the player currently has active, which drive quest-gated NPC visibility. Refreshed at world
		///     entry and whenever the player's quest state changes - accept, advance or complete.
		/// </summary>
		public HashSet<uint> ActiveQuestIds { get; } = [];

		/// <summary>
		///     The quest ids the player has completed, which drive "hide once done" NPC gating - Casilda is gone from
		///     the beach once her escort quest is completed. Loaded alongside <see cref="ActiveQuestIds" />.
		/// </summary>
		public HashSet<uint> CompletedQuestIds { get; } = [];

		/// <summary>
		///     The scene goals (<c>QuestCutsceneCatalog</c>, an actor that <c>ShowsFromGoal</c>) the player has solved,
		///     which reveal those actors (<see cref="WorldEntity.ShowFromGoalId" />). Loaded alongside
		///     <see cref="ActiveQuestIds" />, and only for those goals.
		/// </summary>
		public HashSet<uint> SolvedSceneGoalIds { get; } = [];

		/// <summary>
		///     Quest-gated world objects (<c>WorldObject.EffectQuestId</c>) streamed to this client whose after-quest
		///     effect has not been sent since, and when the first of them was streamed.
		/// </summary>
		/// <remarks>
		///     The effect is a visual change on the object, and the client drops one that arrives before it has built the
		///     object's visual - which a login's entry burst always is (the client is still on its loading screen) and a
		///     fresh stream-in may be. World objects are never confirmed by a spawn poll the way NPCs are, so the
		///     player's own movement stands in for "the client has it": the next move after
		///     <c>WorldBroadcaster.QuestEffectSettleTime</c> sends the effects (<c>FlushPendingQuestObjectEffects</c>).
		/// </remarks>
		public HashSet<uint> PendingQuestObjectEffects { get; } = [];

		public System.DateTimeOffset PendingQuestObjectEffectsSince { get; set; }

		/// <summary>
		///     The handles the client has confirmed constructing, by polling 0x2020 with the entity handle as the
		///     request id, which the server answers with a 0x2008 SpawnCheck that renders it.
		/// </summary>
		/// <remarks>
		///     <see cref="Known" /> means the spawn was sent; this means the client built it. A despawn
		///     (n3ToClientQuit) for a known-but-unconfirmed handle hits a null-dynel loader crash on a still-loading
		///     client, so interest only despawns confirmed handles.
		///     <para>
		///         Players are the exception to the poll: a client never sends 0x2020 for another player (a two-client
		///         session polls only NPC handles), so a player handle that waited for one would never be despawned - not
		///         on a same-map teleport, not on walking out of range - and every departed player would stay drawn where
		///         they were last seen. A player handle is confirmed instead once the viewer is past its loading screen,
		///         which is the state the gate protects: on its spawn when the viewer is already in play
		///         (<see cref="IsInPlay" />), or when the viewer's ready burst flushes for every player it already
		///         holds.
		///     </para>
		/// </remarks>
		public HashSet<uint> Confirmed { get; } = [];

		/// <summary>
		///     The NPCs whose last spawn record showed this client a seated creature. One that sits down or gets up
		///     between the record and the client's poll is told apart by it (<c>NpcBroadcaster.SendNpcPosture</c>).
		/// </summary>
		public HashSet<uint> SentSeated { get; } = [];

		/// <summary>
		///     Whether this client is past its loading screen: its world entry is delivered and its ready burst - flushed
		///     on the first 0x2020 poll after the load - has gone out.
		/// </summary>
		public static bool IsInPlay(Faolan.Core.Network.INetworkClient client)
		{
			return client.Session.WorldEntryDelivered && !client.Session.HasPendingPost205FFollowUp;
		}

		/// <summary>
		///     Records a spawn of <paramref name="subject" /> sent to <paramref name="recipient" />: a player subject is
		///     confirmed at once when the recipient is in play. One sent to a client still loading is confirmed when its
		///     ready burst flushes (<c>WorldEntryService.FlushPendingPost205FFollowUp</c>). Other subjects wait for the
		///     client's poll.
		/// </summary>
		public static void NotePlayerSpawnSent(WorldEntity recipient, WorldEntity subject)
		{
			if (subject.IsPlayer && recipient.Client is { } client && IsInPlay(client))
				recipient.Knowledge.Confirmed.Add(subject.Handle);
		}

		/// <summary>
		///     The handles this player has been sent a spawn for. Interest management diffs against this set to decide
		///     what to spawn and despawn as entities move in and out of range. Unused for NPCs.
		/// </summary>
		public HashSet<uint> Known { get; } = [];

		/// <summary>
		///     The static world objects - props, doors, vines, destructibles - this player currently has rendered: the
		///     interest known-set for <see cref="Zone.WorldObjects" />, keyed by the object's handle within this
		///     playfield.
		/// </summary>
		/// <remarks>
		///     Deliberately separate from <see cref="Known" />, because the rule is the opposite. <see cref="Known" />
		///     is sticky - an NPC sent at entry is never culled mid-load, and it means "was ever sent" - while world
		///     objects are culled: retail despawns them on range exit and re-sends the full spawn record verbatim on
		///     re-entry (measured across the login captures: 565 of 648 repeated sends are byte-identical, the rest
		///     differ only in the optional kdtree field, and 212 n3ToClientQuit records carry world-object handles with
		///     their own class). Sharing one set would force one of the two rules onto both.
		///     <para>
		///         Handles are per-playfield rather than global - the same small handle names a different object on
		///         another map - so this set is cleared on every map change along with the rest of the entity's
		///         per-zone state.
		///     </para>
		/// </remarks>
		public HashSet<uint> KnownObjects { get; } = [];

		/// <summary>
		///     The pending ReachArea quest goals: a location objective is solved when the player moves within range of
		///     its point.
		/// </summary>
		/// <remarks>
		///     Loaded once at world entry - null until then - so the per-move check is a pure in-memory distance test
		///     with no database hit. Entries are removed as they are reached, and an empty list means nothing to watch.
		/// </remarks>
		public List<ReachGoalTarget> PendingReachGoals { get; set; } = null!;
	}
}
