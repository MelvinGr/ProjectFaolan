using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Extractors
{
	/// <summary>
	///     Which item each quest pickup hands over, read off the captures where one was used: the player's UseDynel on a
	///     <c>QuestItemEffect</c> object, then the DispatchAddItem that answers it.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Retail answers a pickup about three seconds after the use, the length of the gather animation: in a
	///         level 1-10 barbarian capture the three Tortage stall props give a Rolling Pin (frames 42480 -&gt; 42510),
	///         a Roll of Leather (42664 -&gt; 42731) and a Meat Cleaver (44081 -&gt; 44140). The object's message names
	///         no item, so the use is the only place the pairing is stated.
	///     </para>
	///     <para>
	///         The first add after the use is taken, within <see cref="AnswerWindowSeconds" /> and before the player
	///         uses anything else. A use that nothing answers in the window - a pickup the player had no quest for, or
	///         one interrupted - yields nothing.
	///     </para>
	/// </remarks>
	public static class QuestPickupExtractor
	{
		/// <summary>One answered pickup: where the object stood, its name, and the item that arrived.</summary>
		public sealed record Pickup(uint MapId, float X, float Y, float Z, string Name, uint ItemId);

		/// <summary>How long after the use the item may arrive: the captured answers take 3 to 4 s.</summary>
		private const int AnswerWindowSeconds = 8;

		public static List<Pickup> Extract(IReadOnlyList<CapturedPacket> packets)
		{
			ArgumentNullException.ThrowIfNull(packets);

			var found = new List<Pickup>();
			var addItem = CapturedPacket.Wire(GameCharInterfaceMethods.DispatchAddItem);
			uint currentMap = 0;
			// The quest pickups streamed on the current map, by session handle. Cleared on a map change, since handles
			// are re-issued per playfield.
			var pickups = new Dictionary<uint, (float X, float Y, float Z, string Name)>();
			(uint Map, float X, float Y, float Z, string Name, long UsedAt)? pending = null;

			foreach (var p in packets.OrderBy(p => p.Ticks))
			{
				if (pending is { } waiting && p.Ticks - waiting.UsedAt > AnswerWindowSeconds * TimeSpan.TicksPerSecond)
					pending = null;

				if (p.IsDownload && !p.IsIirCarrier && p.WireOpcode == addItem && pending is { } used)
				{
					if (TryParseAdd(p) is { } item)
					{
						found.Add(new Pickup(used.Map, used.X, used.Y, used.Z, used.Name, item));
						pending = null;
					}

					continue;
				}

				if (!p.IsIirCarrier)
					continue;

				if (p is { IsDownload: true, SubOpcode: PlayfieldFCodec.Opcode })
				{
					if (p.TryParse(PlayfieldFCodec.Parse, out var change) && change.MapId != currentMap)
					{
						currentMap = change.MapId;
						pickups.Clear();
						pending = null;
					}

					continue;
				}

				if (p.IsDownload && WorldObjectClasses.Placed.Contains(p.SubOpcode) && currentMap != 0)
				{
					if (!p.TryParse(WorldObjectCodec.Parse, out var obj) || !WorldObjectColumns.TryReadIdentity(p.Record, out var identity))
						continue;
					if (!identity.ShouldSerializeQuestItemEffect() || identity.QuestItemEffect == 0)
						continue;

					var at = obj.Transform.FromProtobuf<ProtoGameCodeDynelIIR>().Position;
					pickups[obj.Handle] = (at.X, at.Y, at.Z, identity.Name ?? string.Empty);
					continue;
				}

				if (p.IsDownload || p.SubOpcode != BehaviorControlCenterCodec.Opcode)
					continue;
				if (!p.TryParse(BehaviorControlCenterCodec.Parse, out var interact) || interact.BehaviorId != (uint)BehaviorId.UseDynel)
					continue;

				// Any use ends the wait for the one before it, so an add is never credited to an earlier object.
				pending = pickups.TryGetValue(BehaviorTailScan.InteractTargetHandle(interact.Tail), out var target)
					? (currentMap, target.X, target.Y, target.Z, target.Name, p.Ticks)
					: null;
			}

			return found;
		}

		/// <summary>
		///     One item per pickup object, by position on its map: the item most captures agree on. A pickup two
		///     captures disagree about is reported rather than silently settled.
		/// </summary>
		public static List<Pickup> Merge(IEnumerable<Pickup> pickups, ICollection<string> report)
		{
			var merged = new List<Pickup>();
			foreach (var group in pickups.GroupBy(p => (p.MapId, X: MathF.Round(p.X, 1), Y: MathF.Round(p.Y, 1), Z: MathF.Round(p.Z, 1))))
			{
				var byItem = group.GroupBy(p => p.ItemId).OrderByDescending(g => g.Count()).ToList();
				if (byItem.Count > 1)
					report.Add($"{group.First().Name} on map {group.Key.MapId} gave {string.Join(" / ", byItem.Select(g => $"{g.Key} x{g.Count()}"))} - kept {byItem[0].Key}");
				merged.Add(byItem[0].First());
			}

			return merged;
		}

		private static uint? TryParseAdd(CapturedPacket packet)
		{
			try
			{
				var add = AddItemCodec.Parse(packet.Body);
				return add.Entry?.ItemData?.Template1 is > 0 and var template ? template : null;
			}
			catch (CodecParseException)
			{
				return null; // another method rendering to the same wire word
			}
		}
	}
}
