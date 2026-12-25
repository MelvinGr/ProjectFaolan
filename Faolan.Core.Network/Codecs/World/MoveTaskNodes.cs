using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Constants;

namespace Faolan.Core.Network.Codecs.World
{
	// The semantic MoveTask forms, as values. Not a codec: nothing here writes a byte - each factory returns the
	// MoveTaskNode that MoveTaskCodec.Build then encodes. They live beside the codec rather than as Build overloads on
	// it because several share a parameter list (a waypoint list plus a float is a path in one form and a patrol in
	// another), which a signature could not tell apart.
	//
	// The "mode" byte selects the form, as decoded from the captures: 0x00 = a bare position, 0x01 = a multi-waypoint
	// path, 0x02 = the stationary from/to/facing form, 0x04 = a list of tasks, 0x05 = a forced move (knockback),
	// 0x06 = an animated (stationary) task, 0x07 = formation-follow another entity, 0x08 = approach/face a target.
	public static class MoveTaskNodes
	{
		public const byte ModeApproachTarget = 0x08;
		public const byte ModeAttach = 0x09;
		public const byte ModeGroundAlign = 0x0B;
		public const byte ModeBarePosition = 0x00;
		public const byte ModeForcedMove = 0x05;
		public const byte ModeFormation = 0x07;
		public const byte ModeList = 0x04;
		public const byte ModePath = 0x01;
		public const byte ModeRotate = 0x02;
		public const byte ModeStationary = 0x06;
		public const byte ModeWait = 0x00;

		// The at-position-facing (mode 2) body length - the dominant form.
		public const int RotateBodyLength = 57;

		/// <summary>
		///     The task that pins a fatality's victim to its executioner for the length of the execution - retail sends
		///     it to the victim in the finisher's ack frame (1-10 barbarian fr6544, 13-15 barbarian fr14388), and without
		///     it the two halves of the paired animation play wherever each model happens to stand:
		///     <code>
		///     List(hdrFlags 1, listMin 0)
		///       [0] mode 9  - header flags 0, duration = remaining = the execution's length, [class][killer handle]
		///       [1] mode 6  - animated (nothing)
		///       [2] mode 11 - ground align, flag 0
		///     </code>
		///     All 41 captured executions have this exact shape; only the length and the killer vary.
		/// </summary>
		public static MoveTaskNode ExecutionAttach(uint killerHandle, float seconds)
		{
			return new MoveTaskNode
			{
				Mode = ModeList,
				HeaderFlags = 0x01,
				Children =
				[
					new MoveTaskNode
					{
						Mode = ModeAttach,
						HeaderDuration = Bits(seconds),
						HeaderRemaining = Bits(seconds),
						ApproachType = EntityClass.Character,
						ApproachTarget = killerHandle
					},
					new MoveTaskNode { Mode = ModeStationary },
					new MoveTaskNode { Mode = ModeGroundAlign }
				]
			};
		}

		/// <summary>mode-08: approach/face a target entity - the NPC "turn to / move toward" a dynel. Validated 825/825.</summary>
		public static MoveTaskNode ApproachTarget(uint targetHandle)
		{
			var tail = new byte[10];
			tail[0] = 0x01;
			return new MoveTaskNode
			{
				Mode = ModeApproachTarget,
				ApproachType = EntityClass.Character,
				ApproachTarget = targetHandle,
				ApproachTail = tail
			};
		}

		/// <summary>
		///     mode-08 with the tail retail's own facing binds carry, <c>[01][pi/4][pi/4][00]</c>: the entity keeps facing
		///     <paramref name="targetHandle" />, which may be itself.
		/// </summary>
		public static MoveTaskNode FaceTarget(uint targetHandle)
		{
			var task = ApproachTarget(targetHandle);
			var quarterPi = BitConverter.GetBytes(Bits(MathF.PI / 4f));
			if (BitConverter.IsLittleEndian)
				Array.Reverse(quarterPi);
			task.ApproachTail = [0x01, .. quarterPi, .. quarterPi, 0x00];
			return task;
		}

		// The companion-follow task retail sends for an escortee walking behind a player - a mode-04 list of two
		// children:
		//
		//   List(hdrFlags 1, listMin 0)
		//     [0] Path   - this segment's two waypoints, trailer scalar = the 3D segment distance, anchored at from
		//     [1] mode-8 - ApproachTarget bound to the leader's handle, tail [01][pi/4][pi/4][00]
		//
		// The second child is the point. A bare path is a line the client interpolates and then sits at the end of, so
		// the server has to keep re-anchoring it and the NPC snaps between segments. Binding the task to the leader
		// hands the follow to the client, which owns the position and the animation together, exactly as it does for a
		// patrol.
		//
		// Byte-exact against Casilda's follow in Hoxxling_mage-heraldofxotli_login_gameplay (her handle 0x00017ED0,
		// leader 0x01316E71) - see CasildaFollowMoveTask_MatchesCapture. The trailer scalar there is 7.0657, which is
		// the segment's own 3D length to six figures, so it is computed rather than carried as a constant.
		//
		// The path child anchors at `from` here where `Walk` anchors at `to`, and that difference is load-bearing:
		// `Walk` is a standalone segment whose anchor is its destination, while inside this list the mode-8 child owns
		// where the follower ends up and retail anchors the path at `from`.
		//
		// `seconds` > 0 states how long the path child takes (header bit0 clear), the server's own pace for the segment.
		// Untimed, the client walks it at the follower's run attribute, gets to the end early and hands her to the mode-8
		// child, which carries her on toward the leader on its own; the next segment then starts from where the server
		// had her, behind that, and she snaps back. Timed, she reaches the end just as the next segment arrives. 0 keeps
		// retail's captured untimed form.
		public static MoveTaskNode FollowLeader(Vector3 from, Vector3 to, uint leaderHandle, float seconds = 0f)
		{
			var approach = FaceTarget(leaderHandle);
			var path = Path([from, to], Vector3.Distance(from, to), from);
			if (seconds > 0f)
			{
				path.HeaderFlags = 0x00; // bit0 CLEAR -> the [duration][remaining] pair follows, as PatrolTimed sets it
				path.HeaderDuration = Bits(seconds);
				path.HeaderRemaining = Bits(seconds);
			}

			return new MoveTaskNode
			{
				Mode = ModeList,
				HeaderFlags = 0x01, // bit0 SET -> no [duration][remaining], as retail sends
				ListMin = 0,
				Children = [path, approach]
			};
		}

		// mode-07: formation-follow another entity - one NPC's movement target is another NPC, held at a fixed offset
		// and re-sent as the leader's own path is re-sent. An ambient NPC-vs-NPC chase is this, not a scripted
		// behaviour, and it is not mutual: one NPC walks a path and the other is bound to it. In
		// NecroL80_..._annotated_1, `Ginger` 0x31C7A gets a 690-byte mode-04 path and 0x31CFD (`Scruffy`) gets a 51-byte
		// mode-07 naming 0x31C7A as its target, re-issued together, with Scruffy's own from-position within 1.3-3.1
		// units of Ginger's every time.
		// [V2: NecroL80_mage-necromancer_login_gameplay_annotated_1.tshark.json frames 1349 / 1521 / 2500 / 2836]
		//
		// The six words are `[u32 class][u32 leaderHandle][f32 offsetX][f32 offsetY][f32 offsetZ][u32 slot]`, and a
		// formation is what proves that split: the four `Black Dragon Guard Patroller`s that follow their
		// `Black Dragon Guard Captain Patroller` carry offsets on a 3x3 grid - x in {-1, 0, +1}, z in {0, -1, -3} - each
		// with its own slot index in the last word, running 0..7. Scruffy's is `(0, 0, -4.5)` slot 0, i.e. 4.5 units
		// directly behind. offsetY is 0 in all 170 captured records.
		public static MoveTaskNode Formation(uint targetHandle, Vector3 offset, uint slot = 0)
		{
			return new MoveTaskNode
			{
				Mode = ModeFormation,
				Formation6 =
				[
					EntityClass.Character, targetHandle, Bits(offset.X), Bits(offset.Y), Bits(offset.Z), slot
				]
			};
		}

		// mode-00: a bare position update - the simplest move, and the dominant shape for the player's own position
		// ticks. Validated 74/74. HeaderFlags bit0 set means no [duration][remaining] pair.
		public static MoveTaskNode BarePosition()
		{
			return new MoveTaskNode
			{
				Mode = ModeBarePosition,
				HeaderFlags = 0x01
			};
		}

		// mode-05: a forced move - the server displacing an entity along a segment it did not ask for. This is how
		// knockback reaches the wire; there is no dedicated knockback message. The stagger animation and the rest of the
		// sequence around it are KnockbackService's (docs/subsystems/environmental-damage.md).
		//
		// All 918 captured forced moves carry the same header pair (1.0, 1.0) and leading word (0.0), and `anchor` equals
		// `from` in every one. The 1.0 is the slide's duration: a knocked-back NPC sends nothing of its own for at least
		// that long. `anchor` stays a separate parameter because nothing shows what it would mean for it to differ.
		public static MoveTaskNode ForcedMove(Vector3 to, Vector3 anchor)
		{
			return new MoveTaskNode
			{
				Mode = ModeForcedMove,
				HeaderFlags = 0x00, // bit0 clear -> the [duration][remaining] pair follows
				HeaderDuration = Bits(1f),
				HeaderRemaining = Bits(1f),
				Ballistic7 = [Bits(0f), Bits(anchor.X), Bits(anchor.Y), Bits(anchor.Z), Bits(to.X), Bits(to.Y), Bits(to.Z)],
				Flag = 0x00
			};
		}

		// mode-01 PathMoveTask: the multi-waypoint path - decoded from the captures and the client reader FUN_00a483b0
		// (docs/re/movetask-grammar.md). Canonical shape (92/92 captured else-branch records): the WaitMoveTask base
		// header with flags=0x01 (bit0 set, so no duration/remaining floats) plus the PathMoveTask F-flags=0x00 (no
		// optional floats), then [u32 count][count x position] and a fixed 29-byte trailer
		//   [0x00][f32 pathLength][12x 00][anchor x/y/z].
		// `trailerScalar` is the path length for a one-way path and the patrol speed inside a patrol list - the same
		// slot, per form. It is a parameter because the retail value differs from a recomputed float by ~1 ULP.
		public static MoveTaskNode Path(IReadOnlyList<Vector3> waypoints, float trailerScalar, Vector3 anchor)
		{
			ArgumentNullException.ThrowIfNull(waypoints);
			var node = new MoveTaskNode
			{
				Mode = ModePath,
				HeaderFlags = 0x01, // bit0 SET -> no [duration][remaining]
				PathFlags = 0x00, // no optional floats; the waypoint-LIST branch
				TrailerByte = 0x00,
				TrailerWords = [Bits(trailerScalar), 0, 0, 0, Bits(anchor.X), Bits(anchor.Y), Bits(anchor.Z)],
				Waypoints = [with(waypoints.Count * 3)]
			};
			foreach (var w in waypoints)
			{
				node.Waypoints.Add(Bits(w.X));
				node.Waypoints.Add(Bits(w.Y));
				node.Waypoints.Add(Bits(w.Z));
			}

			return node;
		}

		// A patrol the client walks in a stated time - retail's majority form, and the one that takes the pacing out of
		// the client's hands.
		//
		// With bit0 of the header set (the `Patrol` overload below) there is no [duration][remaining] pair, and the
		// client paces the walk off the entity's own movement-speed attribute - which for an NPC is its run speed, so
		// the beat is sprinted. Clearing bit0 and stating the seconds makes the walk take exactly that long whatever the
		// entity's attribute says.
		//
		// This is what retail does: of the 759 captured multi-point patrol path nodes, 535 carry the pair (header flags
		// 0) and only 224 do not. `remaining` is the part of `seconds` still to run - equal to `seconds` for a beat
		// starting at its beginning, and less for one handed to a client that arrives mid-lap (313 of the 1,373 captured
		// pairs have remaining < duration).
		public static MoveTaskNode PatrolTimed(IReadOnlyList<Vector3> waypoints, float speed, Vector3 anchor, float seconds, float remaining)
		{
			var list = Patrol(waypoints, speed, anchor);
			var path = list.Children[0];
			path.HeaderFlags = 0x00; // bit0 CLEAR -> the [duration][remaining] pair follows
			path.HeaderDuration = Bits(seconds);
			path.HeaderRemaining = Bits(remaining);
			return list;
		}

		// The canonical single-segment patrol: a ListMoveTask holding the walked path plus a trailing wait.
		// Reproduces the captured patrol body byte-for-byte (MoveTaskBuilderTests).
		public static MoveTaskNode Patrol(IReadOnlyList<Vector3> waypoints, float speed, Vector3 anchor)
		{
			if (waypoints == null || waypoints.Count == 0)
				throw new ArgumentException("a patrol needs at least one waypoint", nameof(waypoints));
			if (waypoints.Count > byte.MaxValue)
				throw new ArgumentOutOfRangeException(nameof(waypoints), "waypoint count exceeds one byte");

			var list = new MoveTaskNode
			{
				Mode = ModeList,
				HeaderFlags = 0x01,
				ListMin = 0x00
			};
			list.Children.Add(Path(waypoints, speed, anchor));
			list.Children.Add(new MoveTaskNode
			{
				Mode = ModeWait,
				HeaderFlags = 0x01
			});
			return list;
		}

		// The stored patrol tree, rebuilt from its columnarized PatrolNode rows - any of the captured forms, single- or
		// multi-segment, re-emitted byte-exact.
		public static MoveTaskNode Patrol(ICollection<PatrolNode> nodes)
		{
			ArgumentNullException.ThrowIfNull(nodes);
			var root = nodes.FirstOrDefault(n => n.ParentPath == null) ?? throw new InvalidOperationException($"patrol for spawn {nodes.FirstOrDefault()?.NpcSpawnId} has no root node");
			return PatrolNodeMapper.ToTask(root);
		}

		// A scripted walk: a ListMoveTask of steps run in order, with no trailing wait - legs (ScriptedLeg), and a turn at
		// the end where the walk finishes facing something. It is what retail moves a cutscene's actors with: Arias and his
		// escort in a level 1-10 barbarian capture (frames 68480, 68499, 68534, 68588), byte-exact in
		// QuestCutsceneTests. A patrol is the same list closed by a wait, which is what makes it repeat.
		public static MoveTaskNode Sequence(IReadOnlyList<MoveTaskNode> steps)
		{
			ArgumentNullException.ThrowIfNull(steps);
			if (steps.Count is 0 or > byte.MaxValue)
				throw new ArgumentOutOfRangeException(nameof(steps), "a sequence holds 1-255 steps");

			var list = new MoveTaskNode
			{
				Mode = ModeList,
				HeaderFlags = 0x01,
				ListMin = 0x00
			};
			list.Children.AddRange(steps);
			return list;
		}

		// One leg of a scripted walk: a path whose trailer is anchored at the leg's first point, the opposite of the lone
		// two-point Walk, and whose scalar is the one retail wrote (close to, but not, the first segment's length).
		public static MoveTaskNode ScriptedLeg(IReadOnlyList<Vector3> points, float scalar)
		{
			ArgumentNullException.ThrowIfNull(points);
			if (points.Count < 2)
				throw new ArgumentException("a leg needs at least two points (the client asserts a spline of two)", nameof(points));
			return Path(points, scalar, points[0]);
		}

		// The turn that closes a scripted walk. Inside a list the rotate's trailing u16 is 1 where a lone rotate's is 0
		// (frame 68534 against 68507).
		public static MoveTaskNode ScriptedTurn(Vector3 to, Quaternion facing)
		{
			var node = Rotate(to, facing);
			node.RotateTail = 1;
			return node;
		}

		// mode-02 (RotateMoveTask): move to `to` facing `facing`. from == to is a stationary orientation/position update
		// (the capture's shape); from != to is a step the client snaps to.
		public static MoveTaskNode Rotate(Vector3 to, Quaternion facing)
		{
			return new MoveTaskNode
			{
				Mode = ModeRotate,
				Vec7 = [Bits(to.X), Bits(to.Y), Bits(to.Z), Bits(facing.X), Bits(facing.Y), Bits(facing.Z), Bits(facing.W)]
			};
		}

		// mode-06 AnimatedMoveTask: the minimal stationary record - the position in the record header and nothing else.
		public static MoveTaskNode Stationary()
		{
			return new MoveTaskNode
			{
				Mode = ModeStationary
			};
		}

		// One-way walk from `from` to `to`: a mode-1 PathMoveTask the client interpolates over time (a real walk),
		// unlike the mode-2 RotateMoveTask, which is a rotate/set-position the client snaps to. This matches retail's
		// 2-point movement-segment form exactly (capture-verified over 5763 records): header flags 0x01 (bit0 set, so no
		// [duration][remaining] - retail does not pace a short 2-point segment by duration, it uses the entity's
		// movement-speed attribute), F-flags 0x00 (waypoint-list branch), a 2-point spline [from, to] (the client
		// asserts points->size() >= 2, splinepath.cpp:37 - a single point crashes it), and the 29-byte finalizer with
		// pathLength == the segment distance (capture ratio 1.000 for 2-point records) and its anchor at the
		// destination. Anchoring at `from` instead makes the NPC walk to the waypoint and back.
		//
		// A chase that still snaps is not this packet form but a speed mismatch: the model's emit cadence (NpcMoveSpeed)
		// must equal the speed the client renders the NPC at, or segments mis-chain.
		public static MoveTaskNode Walk(Vector3 from, Vector3 to)
		{
			return Path([from, to], Vector3.Distance(from, to), to);
		}

		// The same one-way walk with the [duration][remaining] pair stated (header bit0 clear), so the client covers the
		// segment in `seconds` rather than at the entity's own run attribute - the pacing PatrolTimed takes for a beat.
		// A streamed chase is sent this way because the server walks it at a fixed speed and the next segment follows
		// when this one is due to end: an untimed segment the client walks slower than the server is cut short by the
		// next one and the NPC jumps, and one it walks faster leaves it standing between segments.
		public static MoveTaskNode WalkTimed(Vector3 from, Vector3 to, float seconds)
		{
			var node = Walk(from, to);
			node.HeaderFlags = 0x00; // bit0 CLEAR -> the [duration][remaining] pair follows
			node.HeaderDuration = Bits(seconds);
			node.HeaderRemaining = Bits(seconds);
			return node;
		}

		// The last leg of a mob's walk back to its spawn: the path to the spawn point, then the turn to the way the spawn
		// faces - `[mode 1, mode 2]`, the path anchored at its start and the rotate's tail 1. Every walk home after a fight
		// in six captures closes this way (`--report home-facing`: 68 of 68, the turn on the spawn's own rotation in 67), so
		// a mob home again stands as it did before it was pulled rather than facing the way it walked. `seconds` > 0 states
		// how long the path takes, the server's pace for a streamed segment; retail's own is untimed.
		public static MoveTaskNode WalkHome(Vector3 from, Vector3 home, Quaternion facing, float seconds = 0f)
		{
			var path = ScriptedLeg([from, home], Vector3.Distance(from, home));
			if (seconds > 0f)
			{
				path.HeaderFlags = 0x00; // bit0 CLEAR -> the [duration][remaining] pair follows
				path.HeaderDuration = Bits(seconds);
				path.HeaderRemaining = Bits(seconds);
			}

			return Sequence([path, ScriptedTurn(home, facing)]);
		}

		private static uint Bits(float value)
		{
			return BitConverter.SingleToUInt32Bits(value);
		}
	}
}
