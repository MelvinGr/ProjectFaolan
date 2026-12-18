using System;
using System.Collections.Generic;
using System.IO;
using Faolan.Core.Extensions;

namespace Faolan.Core.Rdb.Assets
{
	/// <summary>
	///     What a head item does to the hair under it: the client's two static hair-replacement tables, keyed by the
	///     item's hair type (item stat 47, <c>hairtype</c>).
	/// </summary>
	/// <remarks>
	///     Both tables are record 0 of their RDB type, a 12-byte RDB-Id header then <c>[u32 rows]</c> and the rows
	///     (FUN_0100d330 and FUN_0100d6c0, loaded by FUN_0100d220):
	///     <list type="bullet">
	///         <item>
	///             1000080 (0xf4290), the defaults: rows of <c>(hair type, hair)</c>, one per type. 0 removes the
	///             hair; 0xFFFFFFFF keeps it.
	///         </item>
	///         <item>
	///             1000081 (0xf4291), the replacements: rows of <c>(hair type, worn hair, replacement)</c>, where the
	///             hairs are the hair render-mesh ids a character's <c>*hairmesh_</c> resource names. A replacement
	///             is usually a cropped style that fits under the item; 0 removes the hair.
	///         </item>
	///     </list>
	///     A worn hair with no replacement row takes its type's default. Type 1 (bandanas, the Violet Headgear 873929)
	///     and type 3 (most caps and helms) default to removing it; types 0 and 4 (the Mask of Acheron 4844878) keep it.
	/// </remarks>
	public sealed class HairReplacementTable
	{
		/// <summary>The default table's value that keeps the worn hair.</summary>
		private const uint Keep = 0xFFFFFFFF;

		private const uint DefaultsType = 1000080;
		private const uint ReplacementsType = 1000081;

		private readonly uint[] _defaults;
		private readonly Dictionary<(uint Type, uint Hair), uint> _replacements;

		private HairReplacementTable(uint[] defaults, Dictionary<(uint Type, uint Hair), uint> replacements)
		{
			_defaults = defaults;
			_replacements = replacements;
		}

		/// <summary>Reads both tables, which every client install ships.</summary>
		/// <exception cref="InvalidDataException">Either table is missing or unreadable.</exception>
		public static HairReplacementTable Load(RdbReader rdb)
		{
			if (!rdb.TryGet(DefaultsType, 0, out var de) || !rdb.CanRead(de))
				throw new InvalidDataException($"the hair-type defaults table {DefaultsType}:0 is missing or unreadable");

			if (!rdb.TryGet(ReplacementsType, 0, out var re) || !rdb.CanRead(re))
				throw new InvalidDataException($"the hair replacement table {ReplacementsType}:0 is missing or unreadable");

			return Parse(rdb.ReadDecompressed(de), rdb.ReadDecompressed(re));
		}

		/// <summary>Parses the two decompressed records, each with its 12-byte RDB-Id header.</summary>
		public static HairReplacementTable Parse(byte[] defaultsRecord, byte[]? replacementsRecord)
		{
			var defaults = Array.Empty<uint>();
			var d = defaultsRecord;
			if (d.Length >= 16)
			{
				var rows = (int)Math.Min(d.ReadU32Le(12), (uint)((d.Length - 16) / 8));
				defaults = new uint[rows];
				Array.Fill(defaults, Keep);
				for (var r = 0; r < rows; r++)
				{
					var type = d.ReadU32Le(16 + r * 8);
					if (type < rows)
						defaults[type] = d.ReadU32Le(20 + r * 8);
				}
			}

			var replacements = new Dictionary<(uint, uint), uint>();
			if (replacementsRecord is { Length: >= 16 } r2)
			{
				var rows = (int)Math.Min(r2.ReadU32Le(12), (uint)((r2.Length - 16) / 12));
				for (var i = 0; i < rows; i++)
				{
					var at = 16 + i * 12;
					replacements[(r2.ReadU32Le(at), r2.ReadU32Le(at + 4))] = r2.ReadU32Le(at + 8);
				}
			}

			return new HairReplacementTable(defaults, replacements);
		}

		/// <summary>
		///     The hair a character shows under a head item of <paramref name="hairType" />: the worn hair itself, a
		///     replacement hair render-mesh id, or null when the item hides the hair.
		/// </summary>
		public uint? Resolve(uint hairType, uint wornHair)
		{
			// The client drops replacement rows whose type is outside the defaults table, so such a type changes nothing.
			if (hairType >= _defaults.Length)
				return wornHair;

			var value = _replacements.TryGetValue((hairType, wornHair), out var replacement)
				? replacement
				: _defaults[hairType];
			return value switch
			{
				Keep => wornHair,
				0 => null,
				_ => value
			};
		}
	}
}
