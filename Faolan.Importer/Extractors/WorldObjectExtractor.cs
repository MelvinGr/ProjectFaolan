using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Database.Tables;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Extractors
{
	public sealed record WorldObjectEntry(uint MapId, uint SubOpcode, uint Handle, float X, float Y, float Z, byte[] Data)
	{
		public uint ObjectId { get; init; }
		public float RotW { get; init; }
		public float RotX { get; init; }
		public float RotY { get; init; }
		public float RotZ { get; init; }

		// The display_name identity (localized id) that disambiguates two props sharing an exact position.
		public string DisplayName { get; init; } = string.Empty;
		public string Name { get; init; } = string.Empty;

		// proto field 12, as this capture saw it - null when absent. The one identity field observed to change
		// during play, so it is the one Merge cannot resolve by taking whichever capture sorted first. Carried
		// here rather than re-read from `Data` at merge time so there is a single place the field is parsed.
		public bool? IsClosed { get; init; }

		// The geometry record's base animation ("object_closed", "object_open", ...) as this capture saw it - null when
		// the spawn states none. Read once here, like IsClosed, so Merge can rank on it.
		public string? BaseAnim { get; init; }
	}

	// Extracts the static world objects per map from a capture: tracks the current map (MapChange 5D85BFC7), then
	// for each world-object packet reads the handle + transform (same offsets as the entity spawns) and the object
	// message's id (f1) + name (f2). The object classes are the FullUpdate families that share the object transform
	// grammar (0x2C group, no pre-IIR block): 66AEDD50 decor/props, F096251E interactive containers, 33A56FB0 zone
	// labels, 6BD56736 destructibles, 1FD6412B climbing dynels. Sibling of NpcSpawnExtractor; dedup key is (map, pos).
	public static class WorldObjectExtractor
	{
		public static List<WorldObjectEntry> Extract(IReadOnlyList<CapturedPacket> packets)
		{
			var entries = new List<WorldObjectEntry>();
			uint currentMap = 0;

			foreach (var p in packets)
			{
				if (!p.IsIirCarrier)
					continue;

				if (p.SubOpcode == PlayfieldFCodec.Opcode)
				{
					if (p.TryParse(PlayfieldFCodec.Parse, out var change))
						currentMap = change.MapId;
					continue;
				}

				if (!WorldObjectClasses.Placed.Contains(p.SubOpcode) || currentMap == 0)
					continue;

				if (!p.TryParse(WorldObjectCodec.Parse, out var obj))
					continue; // a capture truncated mid-record

				// Every class in the family carries the same identity message in the same place - kdtree in field 1,
				// name in field 2 - so one codec read supplies both the kdtree id and the display name.
				if (!WorldObjectColumns.TryReadIdentity(p.Record, out var identity))
					continue;

				var handle = obj.Handle;
				var objectId = identity.Kdtree;
				var name = identity.Name ?? string.Empty;
				var displayName = identity.DisplayName ?? string.Empty;
				var transform = obj.Transform.FromProtobuf<ProtoGameCodeDynelIIR>();
				var position = transform.Position;
				var rotation = transform.Rotation;

				// LootBagFullUpdateIIR (F096251E) is shared by two things: transient loot-container drops and static
				// world-builder-placed containers. A drop - a plain "Bag of loot" or a boss/raid chest ("Large Chest",
				// "Chest") - spawns dynamically on a kill and fades after 300s (WorldBroadcaster.LootBagExpirySeconds),
				// so baking it as a permanent WorldObject leaves a stray chest standing in the world. Placed
				// containers are constructed the same way (a bigger container is just a bigger LootBagTemplate.
				// Variant), so the name cannot tell a drop from a placement; the signal is the world-builder
				// [script-tag] in the name ([N7FU]/[QRON]/...), which only a placed object carries.
				if (p.SubOpcode == LootContainerTemplate.ContainerClass && IsTransientLootContainer(name))
					continue;

				// The base animation lives in the geometry record after the identity message; lift it through the same
				// column mapping the import uses, so Merge ranks on exactly what the row will store.
				var look = new WorldObject();
				var baseAnim = WorldObjectColumns.TryLiftColumns(look, WorldObjectColumns.RecordOf(WorldObjectColumns.ExtractBody(p.Bytes)))
					? look.GeometryName
					: null;

				entries.Add(new WorldObjectEntry(currentMap, p.SubOpcode, handle, position.X, position.Y, position.Z, p.Bytes)
				{
					RotX = rotation.X,
					RotY = rotation.Y,
					RotZ = rotation.Z,
					RotW = rotation.W,
					ObjectId = objectId,
					Name = name,
					DisplayName = displayName,
					IsClosed = identity.ShouldSerializeIsClosed()
						? identity.IsClosed
						: null,
					BaseAnim = baseAnim
				});
			}

			return entries;
		}

		// Dedup by (map, spawn point, identity). Identity (the display_name) is part of the key because two distinct
		// props can occupy the exact same coordinates - position alone would drop one.
		//
		// The structural fields agree across captures, so for those any candidate would do. `IsClosed` does not: the
		// map 4020 "Wharf Door" is captured closed in one session and open in another, so a first-seen rule would let
		// capture file-name order decide a door's state, and no test would catch it - both are legitimate wire
		// shapes, so the whole-corpus lift gate passes either way.
		//
		// `IsClosed` is session state, not a placement fact: a door captured open was opened by the capturing player,
		// so no capture is evidence of anything but that moment. The row does not store it - the live world owns it
		// (LiveWorldObject.IsClosed) and the lift feeds the captured reading into its byte comparison.
		//
		// The ranking still matters: it is what keeps the dedup a function of what the entries say rather than of the
		// order the capture files happened to sort in. Candidates are ranked closed-present > present > absent, a
		// property of the entry. Falling back to first-seen would put file-name order in charge of which capture's
		// bytes every other field is lifted from.
		//
		// Within one state, a spawn that states the object's collision (a non-zero kd-tree, identity field 1) beats one
		// that does not, and then one whose resting animation (the geometry record's name) agrees with the state beats one
		// whose animation contradicts it, which beats one with none. A door's spawn does not always carry
		// them: the night City of Tortage (4022) West Gate and Wharf Door are spawned closed with kd 0 and no base
		// animation in the world-entry burst of several login captures, and closed with kd 192182 / 196786 and
		// `object_closed` in every other sighting. The bare spawn leaves the door with no collision at all, since a
		// kd-0 door is opened and closed by animation alone.
		//
		// The identity name (field 2) is not ranked: one object carries different strings in different sessions, often
		// an item or NPC gear name, so the row keeps whatever the winning sighting carried. Open work tracked in #89.
		public static List<WorldObjectEntry> Merge(IEnumerable<WorldObjectEntry> all)
		{
			return Merge(all, out _);
		}

		/// <summary>
		///     As <see cref="Merge(IEnumerable{WorldObjectEntry})" />, reporting how many objects were captured in
		///     DISAGREEING states - so an import can say it resolved them rather than resolving them silently. A
		///     count above zero is not a fault; it is the corpus having seen a door both ways.
		/// </summary>
		public static List<WorldObjectEntry> Merge(IEnumerable<WorldObjectEntry> all, out int stateConflicts)
		{
			stateConflicts = 0;
			var seen = new Dictionary<(uint, float, float, float, string), WorldObjectEntry>();
			foreach (var e in all)
			{
				var key = (e.MapId, e.X, e.Y, e.Z, e.DisplayName);
				if (!seen.TryGetValue(key, out var kept))
				{
					seen[key] = e;
					continue;
				}

				if (kept.IsClosed != e.IsClosed)
					stateConflicts++;

				if (Beats(e, kept))
					seen[key] = e;
			}

			return seen.Values.ToList();
		}

		// A total order over sightings: the higher Rank wins, and sightings that rank equal are settled on their record
		// bytes (ordinal, the smaller wins). Two sightings with identical bytes are interchangeable, so no pair of distinct
		// candidates is ever left to "whichever was read first" - the capture directory is enumerated unsorted, so
		// first-seen would let the filesystem pick the row.
		private static bool Beats(WorldObjectEntry candidate, WorldObjectEntry kept)
		{
			var byRank = Rank(candidate).CompareTo(Rank(kept));
			return byRank != 0
				? byRank > 0
				: candidate.Data.AsSpan().SequenceCompareTo(kept.Data) < 0;
		}

		// The open/closed state first - closed-and-explicit beats explicit beats absent - then, within a state, a stated
		// kd-tree, then the base animation (AnimRank). Sightings this leaves tied are settled in Beats.
		private static int Rank(WorldObjectEntry e)
		{
			var state = e.IsClosed switch
			{
				true => 2,
				false => 1,
				null => 0
			};

			return state * 8 + (e.ObjectId != 0 ? 4 : 0) + AnimRank(e);
		}

		// A base animation that agrees with the stated state (or says nothing about open/closed, as a harvest node's does)
		// beats one that contradicts it, which beats none. A door is spawned mid-cycle in some sightings: the day City of
		// Tortage (4020) West Gate carries field 12 set with `object_open` in 8 sightings and `object_closed` in about 95,
		// and only "has an animation" would let the byte tie-break pick an open one for a closed spawn.
		private static int AnimRank(WorldObjectEntry e)
		{
			if (string.IsNullOrEmpty(e.BaseAnim))
				return 0;

			var opens = e.BaseAnim.StartsWith("object_open", StringComparison.Ordinal);
			var closes = e.BaseAnim == "object_closed";
			var contradicts = e.IsClosed switch
			{
				true => opens,
				false => closes,
				null => false
			};

			return contradicts ? 1 : 2;
		}

		// A LootBagFullUpdateIIR object is a TRANSIENT loot-container drop (skip it) unless it was PLACED by the world
		// builder, which every placed/scripted container in the corpus signals with a bracketed [script-tag] in its
		// name ([N7FU], [QRON],...). The container name alone is not the signal: a boss-drop chest is named exactly
		// like a placed one ("Chest", "Large Chest"), so keying on "chest" wrongly baked the Large Chest drops;
		// only the [script-tag] distinguishes a placement from a drop.
		internal static bool IsTransientLootContainer(string name)
		{
			return !(name ?? "").Contains('[');
		}




	}
}
