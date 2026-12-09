using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Constants;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Extractors
{
	/// <summary>One captured NPC death and the item templates in the loot bag it dropped (empty when it left none).</summary>
	/// <param name="TemplateId">The dead NPC's template, from its most recent spawn before the death.</param>
	/// <param name="Name">The dead NPC's spawned name, for reports.</param>
	/// <param name="Items">The bag's item templates, in slot order; empty for a kill that left no bag.</param>
	/// <param name="HasBag">Whether a bag was matched to the kill at all.</param>
	public sealed record NpcKillLoot(uint TemplateId, string Name, IReadOnlyList<uint> Items, bool HasBag);

	/// <summary>The drop evidence for one (NPC template, quest item) pair, summed over the captures.</summary>
	/// <param name="Kills">Kills of the template inside each capture's first-to-last drop of the item.</param>
	/// <param name="Drops">How many of those kills left a bag holding the item.</param>
	/// <param name="Outside">Kills of the template outside that stretch (the goal not yet taken, or already full).</param>
	/// <param name="MaxPerBag">The most copies of the item one bag held.</param>
	public sealed record NpcQuestDropEvidence(uint TemplateId, uint ItemTemplateId, string NpcName, int Kills, int Drops, int Outside, int MaxPerBag);

	/// <summary>
	///     Pairs each captured NPC death with the loot bag it dropped, so a bag's contents can be attributed to the NPC
	///     template that dropped them rather than only to the map (<see cref="MapLootExtractor" />).
	/// </summary>
	/// <remarks>
	///     A death is the BehaviorControlCenterIIR LimboDeath begin (behaviour 0x1F at phase 0x0004). Retail spawns the
	///     bag (LootBagFullUpdateIIR) in the death's own packet burst, 0.8 units along +Z from the corpse
	///     (<c>--report corpse-timing</c>), so a bag is matched to the untaken death inside a short window whose last
	///     known position is nearest the bag minus that offset. The contents come from the bag's ProtoLootBagIIR
	///     (<see cref="WorldObjectColumns.TryLocateContents" />). Player deaths are skipped: their handles sit at or
	///     above <see cref="EntityHandles.CharacterInstanceBase" /> in this corpus's spawn extraction, which is where
	///     <see cref="NpcSpawnExtractor" /> stops naming them too.
	/// </remarks>
	public static class NpcKillLootExtractor
	{
		/// <summary>The death record: behaviour id and phase of the BehaviorControlCenterIIR LimboDeath begin.</summary>
		private const uint DeathBehaviorId = 0x0000001F;

		private const ushort DeathSeq = 0x0004;

		/// <summary>A bag belongs to a death that came at most this long before it (retail's delay is 0.00 s).</summary>
		private const double BagWindowSeconds = 6.0;

		/// <summary>
		///     ...and at most this long after it: in the death's own burst the bag record precedes the LimboDeath one, in
		///     the same frame.
		/// </summary>
		private const double BagLeadSeconds = 1.0;

		/// <summary>The bag sits this far along +Z from the corpse (60 of 65 measured kills).</summary>
		private const float BagOffsetZ = 0.8f;

		/// <summary>A bag further than this from every candidate corpse is not attributed to any of them.</summary>
		private const float MaxBagDistance = 6.0f;

		public static List<NpcKillLoot> Extract(IReadOnlyList<CapturedPacket> packets)
		{
			var spawns = NpcSpawnExtractor.Extract(packets).Where(s => s.TemplateId != 0).OrderBy(s => s.SourceIndex).ToList();
			var spawnCursor = 0;
			var current = new Dictionary<uint, NpcSpawnEntry>();
			var position = new Dictionary<uint, Vector3>();
			var deaths = new List<Death>();
			var bags = new List<CapturedPacket>();

			for (var i = 0; i < packets.Count; i++)
			{
				while (spawnCursor < spawns.Count && spawns[spawnCursor].SourceIndex <= i)
				{
					var s = spawns[spawnCursor++];
					current[s.Handle] = s;
					position[s.Handle] = new Vector3(s.X, s.Y, s.Z);
				}

				var p = packets[i];
				if (!p.IsIirCarrier || !p.IsDownload)
					continue;

				switch (p.SubOpcode)
				{
					case StopCodec.Opcode when p.TryParse(StopCodec.Parse, out var stop):
						position[stop.Handle] = stop.Position;
						break;

					case BehaviorControlCenterCodec.Opcode when p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc):
						if (bcc.Seq == DeathSeq && bcc.BehaviorId == DeathBehaviorId && bcc.Actor < EntityHandles.CharacterInstanceBase
						    && current.TryGetValue(bcc.Actor, out var npc))
							deaths.Add(new Death(p.Ticks, npc, position.GetValueOrDefault(bcc.Actor, new Vector3(npc.X, npc.Y, npc.Z))));
						break;

					case WorldObjectClasses.LootBag:
						bags.Add(p);
						break;
				}
			}

			// Matched after the walk: within the death's burst the bag record comes BEFORE the LimboDeath one.
			foreach (var bag in bags)
				AttributeBag(bag, deaths);

			return deaths.Select(d => new NpcKillLoot(d.Npc.TemplateId, d.Npc.Name, d.Items ?? [], d.Items != null)).ToList();
		}

		/// <summary>
		///     Sums, per (NPC template, quest item), the kills and drops of each capture's stretch from its first drop of
		///     the item off that template to its last.
		/// </summary>
		/// <remarks>
		///     A quest item only drops while the looter still needs it, so only that stretch - when the goal was
		///     certainly open - measures the rate. Kills before it (the quest not yet taken) and after it (the goal
		///     full) are counted apart in <see cref="NpcQuestDropEvidence.Outside" />.
		/// </remarks>
		/// <param name="perCapture">Each capture's kills in order, as <see cref="Extract" /> returns them.</param>
		/// <param name="questItems">The quest-typed item templates; every other item in a bag is ignored.</param>
		public static List<NpcQuestDropEvidence> QuestDrops(IEnumerable<IReadOnlyList<NpcKillLoot>> perCapture, IReadOnlySet<uint> questItems)
		{
			var rows = new Dictionary<(uint Template, uint Item), NpcQuestDropEvidence>();
			foreach (var loot in perCapture)
			{
				var pairs = loot.SelectMany(k => k.Items.Where(questItems.Contains).Select(i => (k.TemplateId, Item: i))).Distinct();
				foreach (var (template, item) in pairs)
				{
					var kills = loot.Where(k => k.TemplateId == template).ToList();
					var first = kills.FindIndex(k => k.Items.Contains(item));
					var last = kills.FindLastIndex(k => k.Items.Contains(item));
					var window = kills.GetRange(first, last - first + 1);
					var drops = window.Count(k => k.Items.Contains(item));
					var most = window.Max(k => k.Items.Count(i => i == item));

					var prev = rows.GetValueOrDefault((template, item), new NpcQuestDropEvidence(template, item, kills[0].Name, 0, 0, 0, 0));
					rows[(template, item)] = prev with
					{
						Kills = prev.Kills + window.Count,
						Drops = prev.Drops + drops,
						Outside = prev.Outside + kills.Count - window.Count,
						MaxPerBag = Math.Max(prev.MaxPerBag, most)
					};
				}
			}

			return rows.Values.OrderBy(r => r.TemplateId).ThenBy(r => r.ItemTemplateId).ToList();
		}

		private static void AttributeBag(CapturedPacket p, List<Death> deaths)
		{
			// `Body` for the spawn-builder offsets: they count the leading length word that `Record` has already eaten.
			var body = p.Body;
			if (body.Length < SpawnPacketBuilder.PosZOffset + 4)
				return;

			var bagPos = new Vector3(body.ReadF32Le(SpawnPacketBuilder.PosXOffset), body.ReadF32Le(SpawnPacketBuilder.PosYOffset), body.ReadF32Le(SpawnPacketBuilder.PosZOffset));
			var corpseSpot = bagPos with { Z = bagPos.Z - BagOffsetZ };
			var windowStart = p.Ticks - (long)(BagWindowSeconds * TimeSpan.TicksPerSecond);
			var windowEnd = p.Ticks + (long)(BagLeadSeconds * TimeSpan.TicksPerSecond);

			Death? best = null;
			var bestDistance = MaxBagDistance;
			foreach (var d in deaths)
			{
				if (d.Items != null || d.Ticks < windowStart || d.Ticks > windowEnd)
					continue;

				var delta = d.Position - corpseSpot;
				var ground = MathF.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
				if (ground <= bestDistance)
				{
					best = d;
					bestDistance = ground;
				}
			}

			if (best == null)
				return; // a static map bag, or one whose death the capture missed

			var items = new List<uint>();
			if (WorldObjectColumns.TryLocateContents(p.Record, out var contents, out _) && contents.Inventory?.Items != null)
			{
				foreach (var entry in contents.Inventory.Items)
				{
					if (entry.Item?.ItemData is { Template1: not 0 } acg)
						items.Add(acg.Template1);
				}
			}

			best.Items = items;
		}

		private sealed class Death(long ticks, NpcSpawnEntry npc, Vector3 position)
		{
			public long Ticks { get; } = ticks;
			public NpcSpawnEntry Npc { get; } = npc;
			public Vector3 Position { get; } = position;
			public List<uint>? Items { get; set; }
		}
	}
}
