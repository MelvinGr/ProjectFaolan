using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;

namespace Faolan.Core.Network.Codecs.World
{
	// The bounds/geometry record that follows a world object's identity message - the client's shared reader
	// FUN_0080c620, decoded in docs/re/iir-readers-combat-world.md and verified against all 1052 captured rows.
	// The record is built from typed columns:
	//
	//   [u32 assetId][u32 assetType]     an RDB resource reference - 1010030 MESHINDEXFILE / 1010001 RenderMesh /
	//                                    1010201 MONSTERDATA, nothing else in the corpus
	//   [u32 nameLen][name]              length-prefixed ASCII; empty in 1029/1052 rows ("object_closed" otherwise)
	//   [u32 nodeCount][node x 6 u32]    24 bytes per node; empty in 1028/1052 rows, exactly one node in the rest
	//   [f32 min xyz][f32 max xyz]       the AABB (the client derives centre/extent as (max-min)*0.5)
	//   [u32][u32][u8 flag]
	//
	// followed by the per-class trailer, which is what makes the record's length vary by object class: none for
	// SimpleDynel, 5 u32 for Destructible, 1 for Door and Climbing. Those are WorldObjectWord rows.
	//
	// The Destructible trailer's first two words are the object's health pair - `[0] = current`, `[1] = max`, and
	// `[2..4]` are 0 on all 976 captured destructibles. Measured over the shipped rows, the populations name
	// themselves:
	//
	//   max        rows  what they are
	//   1,000,000   524  Poitain's `Location Object - Keep / Walls / Towers / Tavern / ...` - the unbuilt guild-city
	//                    plot markers ("at the site, there is a marker stone", LDB 50020/689), uniform and undamaged
	//   1,000       193  harvest nodes - the one band where current varies, 142 of them mid-harvest
	//   100M..300M  221  Border Kingdoms' built battlekeep, tiered in the name and in the health:
	//                      wall 100M (II) / 150M (III) · tower 125M / 175M · building 150M / 200M · `Keep III` 300M
	//
	// So the health pair is also the category discriminator `HarvestCatalog` relies on, and the tier ladder is +50M
	// per tier with a +25M step per class. See docs/subsystems/guilds.md.
	//
	// LootBag (chests) is the exception and is not handled here: its trailer is the container's loot contents
	// ([u32 len][ProtoLootBagIIR]), which is session state rather than placement truth - the captured contents are
	// deliberately not persisted and WorldObjectCodec appends a clean empty scaffold instead (LootContainerTemplate).
	//
	// Not a codec: this is the WorldObject columns mapped to and from that region, and the region's length depends on
	// the row's object class (the per-class trailer below), so it is not a standalone message with a self-describing
	// body.
	public static class WorldObjectGeometryColumns
	{
		// The two named slots of the Destructible trailer (see the class comment). Trailer ordinals, not byte offsets.
		public const int HealthCurrentWord = 0;
		public const int HealthMaxWord = 1;

		/// <summary>Writes the geometry record for a row.</summary>
		/// <param name="currentHealth">
		///     The object's live health, stamped over the captured <see cref="HealthCurrentWord" /> - the health twin of
		///     the door's live `isClosed`. Null (the import and round-trip path) writes the row verbatim. It is
		///     load-bearing: 142 of the 193 shipped harvest nodes were captured mid-harvest, one of them at 1/1000, so
		///     without it a fresh zone renders most of its nodes empty while the server holds them full.
		/// </param>
		/// <param name="look">The live mesh pair and base animation (<see cref="WorldObjectLook" />); null writes the row's.</param>
		/// <remarks>
		///     An object with no bounds writes an inverted box rather than zeros: min = +FLT_MAX, max = -FLT_MAX. The
		///     columns keep the actual float values, with no sentinel translation, so the record round-trips bit-for-bit.
		/// </remarks>
		public static byte[] ToWire(WorldObject row, uint? currentHealth = null, WorldObjectLook? look = null)
		{
			var name = (look == null ? row.GeometryName : look.BaseAnim) ?? "";
			var nodes = row.Words.Where(w => w.Kind == WorldObjectWordKind.GeometryNode).OrderBy(w => w.Ordinal).Select(w => w.Value).ToArray();
			if (nodes.Length % 6 != 0)
				throw new InvalidOperationException($"WorldObject {row.Id} has {nodes.Length} geometry-node word(s), which is not a whole number of 6-word nodes.");

			if (look?.Effect is { } effect)
				nodes = effect == 0 ? [] : [effect, 0, 0, 0, 0, look.EffectAttractor];

			using var stream = new FaolanStream();
			stream.WriteUInt32(look?.GeometryAssetId ?? row.GeometryAssetId)
				.WriteUInt32(look?.GeometryAssetType ?? row.GeometryAssetType)
				.WriteUInt32((uint)name.Length)
				.WriteArray(Encoding.Latin1.GetBytes(name))
				.WriteUInt32((uint)(nodes.Length / 6));

			foreach (var word in nodes)
				stream.WriteUInt32(word);

			stream
				.WriteFloat(row.BoundsMinX)
				.WriteFloat(row.BoundsMinY)
				.WriteFloat(row.BoundsMinZ)
				.WriteFloat(row.BoundsMaxX)
				.WriteFloat(row.BoundsMaxY)
				.WriteFloat(row.BoundsMaxZ)
				.WriteUInt32(row.GeometryWord0)
				.WriteUInt32(row.GeometryWord1)
				.WriteByte(row.GeometryFlag
					? (byte)1
					: (byte)0);

			foreach (var word in row.Words.Where(w => w.Kind == WorldObjectWordKind.Trailer).OrderBy(w => w.Ordinal))
				stream.WriteUInt32(currentHealth is { } live && word.Ordinal == HealthCurrentWord
					? live
					: word.Value);

			return stream.ToArray();
		}

		/// <summary>Fills the row's geometry columns and word rows from the captured record.</summary>
		/// <param name="consumed">
		///     How many bytes were read. Short of <paramref name="tail" />'s length exactly for LootBag, whose remaining
		///     bytes are the captured loot contents - dropped on purpose, see the class comment.
		/// </param>
		/// <remarks>
		///     The caller re-builds and compares, so a shape this grammar does not cover cannot be half-imported.
		/// </remarks>
		public static bool TryParse(WorldObject row, ReadOnlySpan<byte> tail, out int consumed)
		{
			consumed = 0;
			if (tail.Length < 8)
				return false;

			row.GeometryAssetId = tail.ReadU32Be(0);
			row.GeometryAssetType = tail.ReadU32Be(4);

			var offset = 8;
			if (!TryReadUInt32(tail, ref offset, out var nameLength) || nameLength > 256 || offset + (int)nameLength > tail.Length)
				return false;

			row.GeometryName = nameLength == 0
				? null
				: Encoding.Latin1.GetString(tail.Slice(offset, (int)nameLength));
			offset += (int)nameLength;

			if (!TryReadUInt32(tail, ref offset, out var nodeCount) || nodeCount > 4096)
				return false;

			var words = new List<WorldObjectWord>();
			for (var i = 0; i < nodeCount * 6; i++)
			{
				if (!TryReadUInt32(tail, ref offset, out var value))
					return false;

				words.Add(new WorldObjectWord
				{
					Kind = WorldObjectWordKind.GeometryNode,
					Ordinal = i,
					Value = value
				});
			}

			if (offset + 33 > tail.Length)
				return false;

			row.BoundsMinX = ReadFloat(tail, ref offset);
			row.BoundsMinY = ReadFloat(tail, ref offset);
			row.BoundsMinZ = ReadFloat(tail, ref offset);
			row.BoundsMaxX = ReadFloat(tail, ref offset);
			row.BoundsMaxY = ReadFloat(tail, ref offset);
			row.BoundsMaxZ = ReadFloat(tail, ref offset);
			TryReadUInt32(tail, ref offset, out var word0);
			TryReadUInt32(tail, ref offset, out var word1);
			row.GeometryWord0 = word0;
			row.GeometryWord1 = word1;
			row.GeometryFlag = tail[offset++] != 0;

			// The per-class trailer. LootBag's is the loot contents and is not ours to keep.
			var trailerWords = TrailerWordCount(row.SubOpcode);
			for (var i = 0; i < trailerWords; i++)
			{
				if (!TryReadUInt32(tail, ref offset, out var value))
					return false;

				words.Add(new WorldObjectWord
				{
					Kind = WorldObjectWordKind.Trailer,
					Ordinal = i,
					Value = value
				});
			}

			row.Words.Clear();
			foreach (var word in words)
				row.Words.Add(word);

			consumed = offset;
			return true;
		}

		// How many fixed u32 the class appends after the geometry record, per docs/re/iir-readers-combat-world.md
		// (measured: 678 SimpleDynel rows with none, 251 Destructible with 5, 59 Door and 49 Climbing with 1).
		// LootBag appends its loot contents instead, which is why it is 0 here and short-parses by design.
		private static int TrailerWordCount(uint subOpcode)
		{
			return (IirTypes)subOpcode switch
			{
				IirTypes.DestructibleFullUpdateIIR => 5,
				IirTypes.DoorFullUpdateIIR => 1,
				IirTypes.ClimbingDynelFullUpdateIIR => 1,
				_ => 0 // SimpleDynelFullUpdateIIR has none; LootBagFullUpdateIIR carries contents, not words
			};
		}

		private static bool TryReadUInt32(ReadOnlySpan<byte> data, ref int offset, out uint value)
		{
			if (offset + 4 > data.Length)
			{
				value = 0;
				return false;
			}

			value = data.ReadU32Be(offset);
			offset += 4;
			return true;
		}

		private static float ReadFloat(ReadOnlySpan<byte> data, ref int offset)
		{
			var value = BitConverter.Int32BitsToSingle(data.ReadI32Be(offset));
			offset += 4;
			return value;
		}
	}
}
