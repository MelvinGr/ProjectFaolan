using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Text;
using Faolan.Core.Network.Codecs.World;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Captures
{
	/// <summary>
	///     Harvests the particle effect retail plays on a resurrection point's discovery into
	///     <c>RespawnPoint.DiscoveryEffect</c>.
	/// </summary>
	/// <remarks>
	///     A discovery is a FormatFeedbackIIR banner naming the point (<see cref="RespawnPointDiscoveredCodec" />), then
	///     the spots re-send, then, at most points, a GameActionListIIR on the same player whose StartParticleEffect tail
	///     names the effect. The effect is not one constant: most points play <c>special_rezzpoint_player</c>, the Khemi
	///     festival points the <c>.particleeffect</c> asset name, and the guild-city points none at all. A discovery whose
	///     banner is not followed by an effect on the same player before the next banner, or within
	///     <see cref="Window" /> packets, is recorded as "" (retail sends none); the effect has been seen 82 frames after
	///     its banner, so the window is wide. Effects on other handles are other players' discoveries, never this one's.
	///     <para>
	///         A point seen with two different answers is reported and keeps the most frequent one; a point no capture
	///         discovers stays null, which the server reads as "send nothing".
	///     </para>
	/// </remarks>
	public static class CaptureRespawnEffectImporter
	{
		/// <summary>How many packets after a banner its effect may still arrive.</summary>
		private const int Window = 400;

		/// <summary>Every captured discovery: the point and the effect retail started for it ("" for none).</summary>
		public static IEnumerable<(uint PointId, string Effect)> Extract(IReadOnlyList<CapturedPacket> packets)
		{
			for (var i = 0; i < packets.Count; i++)
			{
				if (!TryDiscovery(packets[i], out var player, out var pointId))
					continue;

				var effect = "";
				for (var j = i + 1; j < packets.Count && j <= i + Window; j++)
				{
					if (TryDiscovery(packets[j], out _, out _))
						break;

					if (TryEffect(packets[j], player, out var name))
					{
						effect = name;
						break;
					}
				}

				yield return (pointId, effect);
			}
		}

		/// <summary>Writes each captured point's effect; returns (discoveries, points, rows changed, conflicts).</summary>
		public static async Task<(int Discoveries, int Points, int Changed, IReadOnlyList<string> Notes)> ImportAsync(IDatabaseContext db,
			IEnumerable<(uint PointId, string Effect)> discoveries)
		{
			var all = discoveries.ToList();
			var notes = new List<string>();
			var byPoint = all.GroupBy(d => d.PointId).ToDictionary(g => g.Key, g => g.GroupBy(d => d.Effect).OrderByDescending(e => e.Count()).ToList());

			var points = await db.RespawnPoints.Where(p => byPoint.Keys.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
			var changed = 0;
			foreach (var (pointId, answers) in byPoint.OrderBy(p => p.Key))
			{
				if (answers.Count > 1)
					notes.Add($"point {pointId}: captures disagree ({string.Join(", ", answers.Select(a => $"'{a.Key}' x{a.Count()}"))}); kept the most frequent.");

				if (!points.TryGetValue(pointId, out var row))
				{
					notes.Add($"point {pointId}: discovered in a capture but not in RespawnPoints; skipped.");
					continue;
				}

				var effect = answers[0].Key;
				if (row.DiscoveryEffect == effect)
					continue;

				row.DiscoveryEffect = effect;
				changed++;
			}

			await db.SaveChangesAsync();
			return (all.Count, byPoint.Count, changed, notes);
		}

		private static bool TryDiscovery(CapturedPacket p, out uint player, out uint pointId)
		{
			player = pointId = 0;
			if (!p.IsDownload || p.SubOpcode != FormatFeedbackCodec.Opcode || !p.TryParse(FormatFeedbackCodec.Parse, out var feedback))
				return false;

			try
			{
				pointId = RespawnPointDiscoveredCodec.Parse(Encoding.Latin1.GetString(feedback.Xml)).PointId;
			}
			catch (CodecParseException)
			{
				return false;
			}

			player = feedback.Instance;
			return true;
		}

		private static bool TryEffect(CapturedPacket p, uint player, out string effect)
		{
			effect = "";
			if (!p.IsDownload || p.SubOpcode != GameActionListCodec.Opcode || !p.TryParse(GameActionListCodec.Parse, out var list))
				return false;

			if (!list.IsParticleEffectAction || list.FrameHandle != player)
				return false;

			StartParticleEffectAction action;
			try
			{
				action = StartParticleEffectActionCodec.Parse(list.ActionTail);
			}
			catch (CodecParseException)
			{
				return false;
			}

			if (action.AttractorId != StartParticleEffectActionCodec.RezzpointAttractor)
				return false;

			effect = action.Effect;
			return true;
		}
	}
}
