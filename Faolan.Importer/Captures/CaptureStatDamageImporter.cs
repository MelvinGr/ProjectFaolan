using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Protocol;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Faolan.Importer.Captures
{
	/// <summary>
	///     Harvests damage-over-time (DoT) effects from captured StatDamageIIR records and writes them onto the Spell
	///     table as Spell.DotDelta / Spell.DotType and Spell.DotIntervalMs.
	/// </summary>
	/// <remarks>
	///     StatDamageIIR is the health-effect carrier: it carries the signed per-tick delta, the damage-school flag and
	///     the base spell id (wire id >> 8, which is Spell.Id). A bleed debuff fires it once per tick, so the same
	///     (spell -> delta) recurs; the most common delta per spell wins. Only spells already in the Spell table are
	///     updated (the base ids are RDB-cataloged). Idempotent.
	///     The record carries no period, so the interval is measured rather than read: consecutive ticks of one spell on
	///     one target are one tick train, and the gap between them is that spell's interval. The judgement about which
	///     gaps establish an interval lives in <see cref="DotIntervalEstimator" />; this class only builds the trains.
	///     A train is scoped to one capture. The key includes the target and caster entity handles, and handles are
	///     session-volatile and recycled - the same handle in two captures is two different creatures, so pooling ticks
	///     across captures would splice unrelated trains and invent gaps that were never observed. Pooling the resulting
	///     gaps across captures is safe: a gap is a duration.
	///     <para>
	///         An NPC's tick scales with its level, so the ticks an NPC landed on a player are also reduced to a rate per
	///         caster level (Spell.DotDeltaPerLevel): the caster's level comes from its spawn in the same capture, and the
	///         victim is a player when it received a FullPlayerCharacter snapshot. See <see cref="RateMinCasterLevel" />.
	///     </para>
	/// </remarks>
	public static class CaptureStatDamageImporter
	{
		private const uint StatDamageSubOpcode = StatDamageCodec.Opcode;

		private const long TicksPerSecond = 10_000_000;

		/// <summary>
		///     The lowest caster level whose ticks enter the per-level rate. The level 1-4 beach mobs tick far under the
		///     line the rest of the corpus follows (Ripper Volley: 8 wire at level 3 where the line gives ~75), and a
		///     tick of 1 is a floor, not a measurement, so both are left out.
		/// </summary>
		internal const uint RateMinCasterLevel = 5;

		public static async Task<(int Spells, int Updated, int Intervals)> ImportAsync(IDatabaseContext db, IReadOnlyList<IReadOnlyList<CapturedPacket>> captures,
			ILogger? logger = null)
		{
			// spellId -> (delta -> count), (type -> count), so the dominant reading can be picked.
			var deltas = new Dictionary<uint, Dictionary<int, int>>();
			var types = new Dictionary<uint, Dictionary<uint, int>>();

			// spellId -> every observed inter-tick gap, in seconds, pooled across captures.
			var gaps = new Dictionary<uint, List<double>>();

			// spellId -> every NPC-on-player tick divided by its caster's level, wire per level.
			var rates = new Dictionary<uint, List<double>>();

			var seen = 0;
			foreach (var capture in captures)
			{
				// (spell, target, caster) -> the tick times of that one train, within this capture only.
				var trains = new Dictionary<(uint Spell, uint Target, uint Caster), List<long>>();
				var npcLevels = NpcLevels(capture);
				var players = new HashSet<uint>();
				foreach (var packet in capture)
				{
					if (packet is { IsIirCarrier: true, SubOpcode: FullPlayerCharacterCodec.Opcode } && packet.Record.Length >= 12)
						players.Add(packet.Record.ReadU32Be(8));

					if (TryRead(packet, deltas, types, trains, ref seen) is { } tick && players.Contains(tick.Handle)
					    && npcLevels.TryGetValue(tick.Caster, out var level) && level >= RateMinCasterLevel && tick.Delta < -1)
						(rates.TryGetValue(tick.SpellBaseId, out var r) ? r : rates[tick.SpellBaseId] = []).Add((double)tick.Delta / level);
				}

				foreach (var (key, times) in trains)
				{
					if (times.Count < 2)
						continue;

					times.Sort();
					gaps.TryAdd(key.Spell, []);
					for (var i = 1; i < times.Count; i++)
						gaps[key.Spell].Add((times[i] - times[i - 1]) / (double)TicksPerSecond);
				}
			}

			if (deltas.Count == 0)
				return (0, 0, 0);

			var ids = deltas.Keys.ToList();
			var byId = (await db.Spells.Where(s => ids.Contains(s.Id)).ToListAsync()).ToDictionary(s => s.Id);

			var updated = 0;
			var intervals = 0;
			foreach (var (spellId, deltaCounts) in deltas)
			{
				if (!byId.TryGetValue(spellId, out var spell))
					continue; // base id not cataloged (no RDB record) - skip

				var delta = deltaCounts.OrderByDescending(kv => kv.Value).First().Key;
				var type = types[spellId].OrderByDescending(kv => kv.Value).First().Key;
				var changed = false;
				if (spell.DotDelta != delta || spell.DotType != type)
				{
					spell.DotDelta = delta;
					spell.DotType = type;
					changed = true;
				}

				// Only write an interval the gaps actually establish. A spell whose train was too short or too ragged
				// keeps whatever it already had - a weak measurement must never overwrite a good one, and must never
				// clear one back to the fallback.
				if (gaps.TryGetValue(spellId, out var g) && DotIntervalEstimator.Estimate(g) is { } ms && spell.DotIntervalMs != ms)
				{
					spell.DotIntervalMs = ms;
					intervals++;
					changed = true;
				}

				if (rates.TryGetValue(spellId, out var perLevel) && Median(perLevel) is var rate && rate != 0 && spell.DotDeltaPerLevel != rate)
				{
					spell.DotDeltaPerLevel = rate;
					changed = true;
				}

				if (changed)
					updated++;
			}

			if (updated > 0)
				await db.SaveChangesAsync();

			logger?.LogInformation("CaptureStatDamageImporter: {Spells} DoT spells seen, {Updated} written, {Intervals} intervals measured.", deltas.Count, updated, intervals);
			return (deltas.Count, updated, intervals);
		}

		/// <summary>The median of the per-level rates, rounded to a whole wire unit.</summary>
		internal static int Median(List<double> values)
		{
			values.Sort();
			var mid = values.Count / 2;
			var median = values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
			return (int)Math.Round(median, MidpointRounding.AwayFromZero);
		}

		// handle -> level, for every NPC the capture spawned.
		private static Dictionary<uint, uint> NpcLevels(IReadOnlyList<CapturedPacket> capture)
		{
			var levels = new Dictionary<uint, uint>();
			foreach (var e in NpcSpawnExtractor.Extract(capture))
			{
				if (e.Data is not { Length: >= 12 })
					continue;

				var spawnBody = e.Data[(12 + (int)e.Data.ReadU32Be(8))..];
				if (SpawnBodyReader.TryReadCharacterMessage(spawnBody, out var read) && read.Message.Stats is { Level: > 0 } st)
					levels[e.Handle] = st.Level;
			}

			return levels;
		}

		// The parsed tick, or null when the packet is not a StatDamageIIR naming a spell.
		private static StatDamageIIR? TryRead(CapturedPacket packet, Dictionary<uint, Dictionary<int, int>> deltas, Dictionary<uint, Dictionary<uint, int>> types,
			Dictionary<(uint Spell, uint Target, uint Caster), List<long>> trains, ref int seen)
		{
			try
			{
				var parsed = Rpc.Parse(packet.Bytes);
				if (parsed.Method != (uint)GameAgentMethods.PassBlob)
					return null;

				var inner = parsed.BodyReader().ReadArrayUInt32Length();
				if (inner.Length < 65 || inner.ReadU32Be(0) != StatDamageSubOpcode)
					return null;

				seen++;

				var dmg = StatDamageCodec.Parse(inner);
				if (dmg.SpellBaseId == 0 || dmg.Delta == 0)
					return null;

				deltas.TryAdd(dmg.SpellBaseId, []);
				deltas[dmg.SpellBaseId][dmg.Delta] = deltas[dmg.SpellBaseId].GetValueOrDefault(dmg.Delta) + 1;
				types.TryAdd(dmg.SpellBaseId, []);
				types[dmg.SpellBaseId][(uint)dmg.School] = types[dmg.SpellBaseId].GetValueOrDefault((uint)dmg.School) + 1;

				var key = (dmg.SpellBaseId, dmg.Handle, dmg.Caster);
				trains.TryAdd(key, []);
				trains[key].Add(packet.Ticks);
				return dmg;
			}
			catch
			{
				return null; // not a parseable StatDamageIIR packet
			}
		}
	}
}
