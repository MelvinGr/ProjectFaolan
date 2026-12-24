using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Extractors
{
	/// <summary>
	///     How each kind of breakable object looks while it is hit, when it breaks and when it stands again, read off
	///     the records retail sends around the break.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Retail frames a break with <c>LockedToChangedIIR</c> on the object itself (entity class
	///         <see cref="EntityClass.Destructible" />): the first landed hit locks it to its attacker, and running out
	///         of health releases it. The visual changes between the lock and the release are the hit; those right
	///         after the release are the break; the ones that arrive on their own a minute later are the restore. A
	///         Pict Hut (18-20 barbarian capture, handle 0x44E3, frames 75678-77920):
	///         <code>
	///         lock to player     ChangeMesh(221161, 1010030)  StartParticleEffect(199613, attractor 35)
	///         lock to nothing    StopParticleEffect  ChangeMesh(221164, 1010030)  StartParticleEffect(199613, 35)
	///         60.0 s later       StopParticleEffect  ChangeMesh(221312, 1010030)  SetKdTree(221319)
	///         </code>
	///         A gate that one hit breaks has the lock and the release in one frame and an empty hit; a release
	///         followed by no visual change is not a break and is not counted.
	///     </para>
	///     <para>
	///         State is kept per TCP stream as well as per handle: a multi-client dump carries every record once per
	///         client, and interleaving the copies would double the steps.
	///     </para>
	/// </remarks>
	public static class DestructibleExtractor
	{
		/// <summary>How long after the release the break's own visual changes keep arriving.</summary>
		/// <remarks>The mausoleum wall's particle comes 0.4 s after its release, the widest gap captured.</remarks>
		private static readonly long BreakWindowTicks = TimeSpan.FromSeconds(3).Ticks;

		/// <summary>The restore's records all arrive in one frame; this only tolerates a split send.</summary>
		private static readonly long RestoreWindowTicks = TimeSpan.FromSeconds(1).Ticks;

		/// <summary>The widest payload a step can hold (<see cref="DestructibleVisualStep.Word5" />).</summary>
		public const int MaxWords = 6;

		public sealed record Step(uint Kind, string? Name, IReadOnlyList<uint> Words)
		{
			public string Key => $"{Kind}:{Name}:{string.Join(',', Words)}";
		}

		/// <summary>One observed break of one object, by its intact geometry.</summary>
		/// <param name="RestoreSeconds">Null when the capture never saw the object stand again.</param>
		public sealed record Observation(uint GeometryAssetId, IReadOnlyList<Step> Hit, IReadOnlyList<Step> Break, IReadOnlyList<Step>? Restore, double? RestoreSeconds);

		/// <summary>A kind's harvested sequences: the most often seen of each phase, and the median respawn time.</summary>
		public sealed record Entry(uint GeometryAssetId, IReadOnlyList<Step> Hit, IReadOnlyList<Step> Break, IReadOnlyList<Step> Restore, float? RespawnSeconds, int Breaks);

		private enum State
		{
			Idle,
			Hitting,
			Breaking,
			Broken,
			Restoring
		}

		private sealed class Tracked
		{
			public uint Geometry;
			public State State;
			public List<Step> Hit = [];
			public List<Step> Break = [];
			public List<Step> Restore = [];
			public long BreakAt;
			public long RestoreAt;
		}

		/// <summary>Every break in one capture.</summary>
		/// <param name="skipped">Visual changes too wide for a step row, counted rather than dropped silently.</param>
		public static List<Observation> Extract(IReadOnlyList<CapturedPacket> packets, out int skipped)
		{
			ArgumentNullException.ThrowIfNull(packets);

			skipped = 0;
			var observations = new List<Observation>();
			var tracked = new Dictionary<(int Stream, uint Handle), Tracked>();

			void Close((int, uint) key, Tracked t)
			{
				if (!StandsUp(t) && (t.State is State.Broken or State.Breaking or State.Restoring && t.Break.Count > 0))
				{
					var restored = t.State == State.Restoring && t.Restore.Count > 0;
					observations.Add(new Observation(t.Geometry, [.. t.Hit], [.. t.Break], restored ? [.. t.Restore] : null,
						restored ? TimeSpan.FromTicks(t.RestoreAt - t.BreakAt).TotalSeconds : null));
				}

				tracked[key] = new Tracked
				{
					Geometry = t.Geometry
				};
			}

			foreach (var p in packets)
			{
				if (p is not { IsIirCarrier: true, IsDownload: true })
					continue;

				switch (p.SubOpcode)
				{
					case var spawnClass when WorldObjectColumns.IsDestructible(spawnClass):
					{
						// The tail is [u32 length][identity message][geometry record], and the record opens with the mesh id.
						if (!p.TryParse(WorldObjectCodec.Parse, out var spawn) || spawn.Tail.Length < 4)
							break;

						var geometryAt = 4 + (long)spawn.Tail.ReadU32Be(0);
						if (geometryAt + 4 > spawn.Tail.Length)
							break;

						var key = (p.Stream, spawn.Handle);
						if (tracked.TryGetValue(key, out var previous))
							Close(key, previous);

						tracked[key] = new Tracked
						{
							Geometry = spawn.Tail.ReadU32Be((int)geometryAt)
						};
						break;
					}

					case N3ToClientQuitCodec.Opcode:
					{
						if (!p.TryParse(N3ToClientQuitCodec.Parse, out var quit) || quit.ClassWord != EntityClass.Destructible)
							break;

						var key = (p.Stream, quit.Handle);
						if (tracked.TryGetValue(key, out var t))
						{
							Close(key, t);
							tracked.Remove(key);
						}

						break;
					}

					case LockedToChangedCodec.Opcode:
					{
						if (!p.TryParse(LockedToChangedCodec.Parse, out var lockTo) || lockTo.EntityClass != EntityClass.Destructible)
							break;

						var key = (p.Stream, lockTo.Handle);
						if (!tracked.TryGetValue(key, out var t))
							break;

						if (lockTo.TargetInstance != 0)
						{
							if (t.State != State.Idle)
								Close(key, t);
							t = tracked[key];
							t.State = State.Hitting;
						}
						else if (t.State == State.Hitting)
						{
							t.State = State.Breaking;
							t.BreakAt = p.Ticks;
						}

						break;
					}

					case SimpleDynelVisualChangeCodec.Opcode:
					{
						if (!p.TryParse(SimpleDynelVisualChangeCodec.Parse, out var change) || change.TypeTag != EntityClass.Destructible)
							break;

						var key = (p.Stream, change.Handle);
						if (!tracked.TryGetValue(key, out var t))
							break;

						if (change.Words.Count > MaxWords)
						{
							skipped++;
							break;
						}

						var step = new Step(change.Kind, change.Name, WithoutPlacement(change));
						if (t.State == State.Breaking && p.Ticks - t.BreakAt > BreakWindowTicks)
							t.State = State.Broken;
						if (t.State == State.Restoring && p.Ticks - t.RestoreAt > RestoreWindowTicks)
						{
							Close(key, t);
							break;
						}

						switch (t.State)
						{
							case State.Hitting:
								t.Hit.Add(step);
								break;
							case State.Breaking:
								t.Break.Add(step);
								break;
							case State.Broken when t.Break.Count > 0:
								t.State = State.Restoring;
								t.RestoreAt = p.Ticks;
								t.Restore.Add(step);
								break;
							case State.Restoring:
								t.Restore.Add(step);
								break;
						}

						break;
					}
				}
			}

			foreach (var (key, t) in tracked.ToList())
				Close(key, t);

			return observations;
		}

		/// <summary>
		///     Whether the changes after the release put the intact mesh back: an ore vein growing back after it was mined
		///     (Gold Vein, mesh 3113940, released at health 8 of 1000), which is locked and released like a break.
		/// </summary>
		private static bool StandsUp(Tracked t)
		{
			return t.Break.Any(s => s.Kind == (uint)DynelVisualChange.ChangeMesh && s.Words[0] == t.Geometry);
		}

		/// <summary>
		///     The change's words with a free-standing particle's position zeroed: it is the broken object's own, so it
		///     belongs to the placement and the server states it when it plays the step.
		/// </summary>
		private static IReadOnlyList<uint> WithoutPlacement(SimpleDynelVisualChangeIIR change)
		{
			return change.Kind == (uint)DynelVisualChange.StartParticleEffect && change.Words[1] == 0
				? [change.Words[0], 0, change.Words[2], 0, 0, 0]
				: change.Words;
		}

		/// <summary>
		///     Folds every observed break into one entry per kind: each phase's most frequent sequence (the longer on
		///     a tie, so a split send never wins over the whole one), and the median of the measured respawn times.
		/// </summary>
		public static List<Entry> Merge(IEnumerable<Observation> observations)
		{
			ArgumentNullException.ThrowIfNull(observations);

			return observations
				.GroupBy(o => o.GeometryAssetId)
				.Select(g =>
				{
					var restores = g.Where(o => o.Restore != null).ToList();
					var seconds = restores.Select(o => o.RestoreSeconds!.Value).Order().ToList();
					float? respawn = seconds.Count == 0
						? null
						: (float)Math.Round(seconds[seconds.Count / 2], 1);

					return new Entry(g.Key, Modal(g.Select(o => o.Hit)), Modal(g.Select(o => o.Break)), Modal(restores.Select(o => o.Restore!)), respawn, g.Count());
				})
				.OrderBy(e => e.GeometryAssetId)
				.ToList();
		}

		private static IReadOnlyList<Step> Modal(IEnumerable<IReadOnlyList<Step>> sequences)
		{
			return sequences
				.GroupBy(s => string.Join('|', s.Select(x => x.Key)))
				.OrderByDescending(g => g.Count())
				.ThenByDescending(g => g.First().Count)
				.ThenBy(g => g.Key, StringComparer.Ordinal)
				.Select(g => g.First())
				.FirstOrDefault() ?? [];
		}
	}
}
