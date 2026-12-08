using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Extensions;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Scripting
{
	// The scripted Tortage-intro narrative: the Kalanthes create-cutscene walk-up and the Casilda beach-rescue sequence
	// (dropping the invisible chain-wall, the captive and freed poses, the freed check). Bespoke story logic lives here
	// rather than in the generic broadcaster and create flow. It reads quest state (`IWorldRepository`) and resolves
	// live entities via `WorldSimulation`; the wire sends reuse the same world-conversation framing as every rendered
	// NPC move or pose.
	//
	// It depends only on the simulation and the database, both constructed before WorldBroadcaster, so the
	// broadcaster's interest stream can call into it (Casilda's captive pose on stream-in) without a construction
	// cycle. It must never depend back on the broadcaster.
	public sealed class TortageIntroService
	{
		// ---- Casilda beach rescue --------------------------------------------------------------------------------
		// Casilda's NPC template. Her captive and freed poses below are decoded byte-exact for her alone, so anything
		// that sends them is gated to this id. The follow and the beach wall are generalised (Escort goal,
		// WorldObject.EffectQuestId); the pose stays Casilda-specific until per-NPC pose data exists.
		public const uint CasildaTemplateId = 9411;

		/// <summary>The <c>Casilda Manacles</c> she wears in her wrist slot while captive; her freed body leaves them off.</summary>
		public const uint CasildaManaclesItemId = 402981;

		// The ordinary BCC (behaviour-control) state, against her captive 80 - see SendCasildaPose.
		public const uint OrdinaryBccState = 1;

		// ---- Kalanthes intro cutscene (create flow) --------------------------------------------------------------
		// The Kalanthes walk-up, constructed from typed MoveTask data rather than a replayed hex blob. Decoded from the
		// captured MoveTasks (96C46740) Blablabla_* f657 (intro) and f890 (walk): the intro is a mode-2 Rotate that
		// snaps Kalanthes to the wash-ashore spot facing the player; the walk is a ListMoveTask[ PathMoveTask(2
		// waypoints) + WaitMoveTask ] that moves him up to the player. Positions are absolute beach coordinates and are
		// byte-exact - the floats round-trip to the captured bits (KalanthesCutsceneMoveTests). Built with the live
		// Kalanthes handle.
		private const float KalanthesWalkPathLength = 8.567047119140625f; // from -> target distance (interp timing)
		private static readonly Quaternion KalanthesIntroFacing = new Quaternion(0f, -0.743186891078949f, 0f, 0.6690838932991028f);
		private static readonly Vector3 KalanthesIntroPos = new Vector3(333.20001220703125f, 146.29666137695312f, 706.0260009765625f);
		private static readonly Vector3 KalanthesWalkTarget = new Vector3(324.7233581542969f, 145.43357849121094f, 705.1339721679688f);

		/// <summary>
		///     The pace the client walks Kalanthes along the walk-up. The captured walk is an untimed patrol (header bit0
		///     set, no duration pair), so the client paces it itself, and Kalanthes has no speed stat to pace it from. Measured
		///     in-client: timed at the route walk speed (2.2 u/s, 3.9 s) the kneel landed about halfway along the path.
		/// </summary>
		private const float KalanthesClientWalkSpeed = 1.1f;

		/// <summary>
		///     How long the walk-up takes. The Kneel script step waits this long: sent with the walk MoveTask, the client
		///     plays the kneel at once and Kalanthes slides the whole path on his knees, where retail has him walk up and
		///     kneel on arrival.
		/// </summary>
		public static readonly TimeSpan KalanthesWalkDuration = TimeSpan.FromSeconds(KalanthesWalkPathLength / KalanthesClientWalkSpeed);

		/// <summary>
		///     The washed-ashore player's facing: toward Kalanthes, who walks up from the +X side. Retail's spawn facing
		///     is not captured, but Kalanthes's intro facing is, and it looks at the player, so the player's is that
		///     facing turned half a turn about Y. Without it a new character washes up with whatever rotation the creator
		///     left on the session, facing away from him.
		/// </summary>
		public static readonly Quaternion WashedAshoreFacing = Quaternion.Normalize(KalanthesIntroFacing * Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI));
		private readonly IWorldRepository _database;
		private readonly ILogger _logger;
		private readonly WorldSimulation _sim;

		public TortageIntroService(IWorldRepository database, WorldSimulation sim, ILogger logger)
		{
			_database = database;
			_sim = sim;
			_logger = logger;
		}

		/// <summary>How long after her dialogue closes the freed escortee is unchained.</summary>
		/// <remarks>
		///     Retail plays the rescue out after the window shuts, never during it, on the same clock in three captures
		///     (1-5 ranger, 1-5 priest of mitra, 1-10 barbarian): <c>KnubotCloseChatWindow</c>, then +1.0 s CombatMode 1,
		///     +1.2 s the struggle abort and her locomotion, +3.2 s the 142007 emote, and her first follow MoveTask at
		///     +5.8 to +6.2 s.
		/// </remarks>
		public static readonly TimeSpan FreedUnchainDelay = TimeSpan.FromSeconds(1.0);

		/// <summary>When the freed escortee plays her little thank-you emote (142007), counted from the dialogue close.</summary>
		public static readonly TimeSpan FreedEmoteDelay = TimeSpan.FromSeconds(3.2);

		/// <summary>When the freed escortee starts following, counted from the dialogue close: once the emote has played.</summary>
		public static readonly TimeSpan FreedFollowDelay = TimeSpan.FromSeconds(5.8);

		/// <summary>The freeing emote: slot-5 behaviour 142007, the first of the idle emotes she plays while escorted.</summary>
		private const uint FreedEmoteBehaviorId = 142007;

		/// <summary>
		///     Plays an escortee's release out on retail's clock (see <see cref="FreedUnchainDelay" />): unchained, then the
		///     emote, then <paramref name="startFollow" />. Run once the freeing dialogue has closed. The poses are
		///     Casilda's alone and no-op for any other escortee; the follow is generic and always runs.
		/// </summary>
		public void PlayEscorteeFreed(INetworkClient client, Func<Task> startFollow)
		{
			Task.RunAfter(FreedUnchainDelay, () => _sim.RunInZoneOf(client, () => ClearCasildaCaptivePose(client)), _logger);
			Task.RunAfter(FreedEmoteDelay, () => _sim.RunInZoneOf(client, () => SendCasildaFreedEmote(client)), _logger);
			Task.RunAfter(FreedFollowDelay, () => _sim.RunInZoneOf(client, startFollow), _logger);
		}

		// Clears Casilda's captive (chained) struggle pose so she stands and walks normally as she follows - the live
		// counterpart to the captive pose the interest stream sends while she is a prisoner. Deliberately not generic:
		// unlike the follow (Escort goal) and the wall (WorldObject.EffectQuestId), the pose BCC behaviour ids (159428
		// captive, 42010 freed) are Casilda's alone, so this is gated to her template and is a no-op for any other
		// escortee, which would need its own decoded poses. Called on the rescue only: a relog streams her in from her
		// freed spawn body, which needs no pose records (retail sends none).
		public async Task ClearCasildaCaptivePose(INetworkClient client)
		{
			if (await LiveCasilda(client) is { } casilda)
				await SendCasildaPose(client, casilda.Handle, false);
		}

		// The little emote she plays once unchained, before she sets off (retail's 142007 at close + 3.2 s). Only on the
		// rescue itself, never at world entry: a relogging player finds her already following.
		private async Task SendCasildaFreedEmote(INetworkClient client)
		{
			if (await LiveCasilda(client) is not { } casilda)
				return;

			await WorldIir.Send(client, BehaviorControlCenterCodec.Build(BehaviorAnimations.Registration(casilda.Handle, 5, FreedEmoteBehaviorId, 8, 24, 0, field12: 260)));
			_logger.LogInformation("Casilda (handle 0x{Handle:X8}) plays her freed emote for {Player}.", casilda.Handle, client.Session.Character.Name);
		}

		// Casilda's live entity in the player's zone, once the player is escorting her; null otherwise.
		private async Task<WorldEntity?> LiveCasilda(INetworkClient client)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null || await EscorteeTemplateId(client.Session.Character.Id) != CasildaTemplateId)
				return null;

			return _sim.World.ZoneForEntity(player).Entities.FirstOrDefault(e => e is { IsPlayer: false, NpcTemplateId: CasildaTemplateId });
		}

		// Whether the escortee has been freed - data-driven off the Escort goal, with no hard-coded id or name: the
		// player has a quest with an Escort goal that is Active or Completed. The escort stage is granted the instant
		// she is freed (the talk-to-free completes and the escort supersedes it), so "has an escort quest" means
		// "freed", and the beach gate then stays down.
		public async Task<bool> IsCasildaFreed(uint characterId)
		{
			return await EscorteeTemplateId(characterId) != 0;
		}

		// Casilda's captive (chained) versus freed pose, as a BehaviorControlCenterIIR. Both decoded byte-exact from
		// the Hoxxling beach gameplay capture's BCC (0x642CD3D6) records targeting her handle 0x00017ED0:
		//  - Captive: the prisoner struggle the destiny scene loops (slot 5, behaviorId 159428, field5 24, no tail;
		//    retail alternates 159428/159427 each phase but a single registration loops it).
		//  - Freed: her slot-9 locomotion behaviour 42010 (field5 24) with the 20-byte bound tail (boundA 0x12), the
		//    record retail sends at the rescue (capture idx 2106) so she stops struggling and walks when following.
		public async Task SendCasildaPose(INetworkClient client, uint casildaHandle, bool captive)
		{
			// The whole record comes off BehaviorControlCenterCodec, sub-opcode included: a BCC record that does not
			// start with the 0x642CD3D6 word is dropped by the client.
			if (captive)
			{
				await WorldIir.Send(client, BehaviorControlCenterCodec.Build(BehaviorAnimations.Registration(casildaHandle, 5, 159428, 1, 24, 0)));
				_logger.LogInformation("Sent Casilda CAPTIVE pose (handle 0x{Handle:X8}) to {Player}.", casildaHandle, client.Session.Character.Name);
				return;
			}

			// Freeing her takes two records: with only the locomotion she walks around still playing the chained
			// struggle. A registration is per slot, and the struggle lives in slot 5, so writing her locomotion into
			// slot 9 adds a behaviour rather than replacing the one that is looping.
			//
			// Retail's rescue, identical in the 1-5 ranger, 1-5 priest of mitra and 1-10 barbarian captures:
			//
			//   close + 1.0 s  StatUpdate CombatMode 1
			//   close + 1.2 s  form 0x0007 (abort), slot 5, 159428, field5 0x1c, field4 per-capture   ends the struggle
			//   close + 1.2 s  slot 9   42010  + long tail 0x12                                     her locomotion
			//   close + 3.2 s  slot 5  142007  field12 260                                          the freed emote
			//
			// The abort names the phase of the registration it ends, which is 1 for the captive pose we send. Its
			// field4 is the protobuf's AnimRandom, a different value in every capture; the priest capture's (frame 3819)
			// is sent. The emote is not part of this pose: it plays once, on the rescue only (SendCasildaFreedEmote).
			//
			// The BCC state comes first, because it is what lets her walk at all. `CharacterStatId.CombatMode` (0x14)
			// is "BCC State" to the client and selects the behaviour tree; her type ships 80, the captive tree, where
			// 1,186 templates carry the ordinary 1. Until this lands her locomotion never runs and the server moves her
			// while she plays a standing animation, which renders as sliding. Retail sends exactly this one-stat update
			// at the rescue, immediately before the three BCC records (capture idx 2103, 29 bytes).
			await WorldIir.Send(client, StatUpdateCodec.Build(casildaHandle, new CharacterStatBlock().SetRaw(CharacterStatId.CombatMode, OrdinaryBccState)));

			await WorldIir.Send(client, BehaviorControlCenterCodec.Build(CaptiveStruggleAbort(casildaHandle)));
			await WorldIir.Send(client, BehaviorControlCenterCodec.Build(BehaviorAnimations.CompanionLocomotion(casildaHandle, 9, 42010, 7, 24, 0)));
			_logger.LogInformation("Sent Casilda freed pose (handle 0x{Handle:X8}) to {Player} - struggle 159428 aborted (slot 5) + locomotion 42010 (slot 9).",
				casildaHandle, client.Session.Character.Name);
		}

		/// <summary>
		///     The abort that ends Casilda's captive struggle (slot 5, 159428), as retail sends it at the rescue.
		/// </summary>
		/// <param name="casildaHandle">Her live handle.</param>
		/// <param name="phase">The phase of the captive registration being ended; ours is sent at 1.</param>
		/// <param name="animRandom">Protobuf field 4, which differs in every capture; frame 3819 of the priest capture.</param>
		public static BehaviorControlCenterIIR CaptiveStruggleAbort(uint casildaHandle, uint phase = 1, uint animRandom = 1669393329)
		{
			return BehaviorAnimations.Registration(casildaHandle, 5, 159428, phase, 0x1C, 0, field4: animRandom, form: BehaviorAnimations.SeqAbort);
		}

		// The template id of the escortee the player is (or was) escorting - the Escort goal's TrailingRefId on any
		// Active/Completed escort quest, or 0 if none. Used to resolve the escortee live by ID rather than by name.
		private Task<uint> EscorteeTemplateId(uint characterId)
		{
			// One projection over the goal rows. Loading every quest the character has ever held with its full
			// definition graph, to walk the goals for one Escort, costs 4.3-4.9 s of every world entry for a level-80 -
			// paid in the post-ready block where the client's spawn polls queue behind it, so the player sees it as a
			// lag spike after the loading screen.
			return _database.GetEscorteeTemplateId(characterId);
		}

		// The intro transform: a stationary (from == to) mode-2 MoveTask placing Kalanthes at his cutscene start.
		public static byte[] BuildKalanthesIntroMove(uint handle)
		{
			return MoveTaskCodec.Build(new MoveTaskIIR(handle, KalanthesIntroPos, MoveTaskNodes.Rotate(KalanthesIntroPos, KalanthesIntroFacing)));
		}

		// The walk: ListMoveTask[ PathMoveTask(from -> target) + WaitMoveTask ], which is the canonical single-segment
		// patrol shape, so it uses `MoveTaskNodes.Patrol` with the cutscene's two waypoints rather than a second
		// hand-built copy of that tree. The captured path length is passed rather than recomputed, because it differs
		// from a recomputed float by about 1 ULP. The positions stay here because they are quest content.
		public static byte[] BuildKalanthesWalkMove(uint handle)
		{
			return MoveTaskCodec.Build(new MoveTaskIIR(handle, KalanthesIntroPos, MoveTaskNodes.Patrol([KalanthesIntroPos, KalanthesWalkTarget], KalanthesWalkPathLength, KalanthesIntroPos)));
		}

		// Sends a constructed Kalanthes MoveTask on the world conversation (WorldSenderEndpoint + IirCarrier, the same
		// framing every rendered NPC move goes out on).
		public static Task SendKalanthesMoveTask(INetworkClient client, byte[] body)
		{
			return WorldIir.Send(client, body);
		}

	}
}
