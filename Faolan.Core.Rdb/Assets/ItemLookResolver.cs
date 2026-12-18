using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Extensions;

namespace Faolan.Core.Rdb.Assets
{
	/// <summary>
	///     Resolves an equipped item to the worn armour MESHINDEXFILEs the client skins onto the character body. See
	///     docs/rdb/gear-rendering.md.
	/// </summary>
	/// <remarks>
	///     The worn mesh is not the item's look-id (template offset 16 is a dye/appearance grouping that happens to
	///     collide with unrelated resource ids). It is carried by field-id 9 inside the item template's trailing binary
	///     sub-record: a byte-packed <c>... 09 00 00 00 &lt;meshIndexId u32&gt; ...</c> entry whose value resolves to a
	///     MESHINDEXFILE (type 1010030). An item carries a field-9 entry per sex variant (plus any gender-neutral pieces),
	///     so the caller filters by the character's sex via the mesh path.
	///     <para>
	///         The mesh's folder is not a filter. Most worn meshes are exported under <c>items\armor</c>, but outfits
	///         also come from <c>items\social_npc</c> (the Faded Blue Vest 873941 is the pirate-sailor set 740315 /
	///         295667), <c>items\social</c>, <c>items\weapon</c> (quivers), <c>items\underwear</c> and a few artists'
	///         own folders. Across all 10,566 decryptable item templates every field-9 value that resolves to a
	///         MESHINDEXFILE is such an item mesh; 453 items have only non-<c>armor</c> ones.
	///     </para>
	///     <para>
	///         The client reads the same template, so this is authoritative, and it is fully offline: no login cache,
	///         Preview.bin or live client is involved, and any character's real gear renders from faolan.db alone.
	///     </para>
	/// </remarks>
	public static class ItemLookResolver
	{
		/// <summary>
		///     The field-id that tags a worn-mesh reference in the template's trailing sub-record.
		/// </summary>
		private const uint WornMeshField = 9;

		/// <summary>
		///     Extracts every distinct worn armour meshindex tagged by field 9 in a decrypted item template, ordered by
		///     first appearance.
		/// </summary>
		/// <param name="decrypted">
		///     The raw bytes from <see cref="RdbReader.ReadDecrypted" />, including the 12-byte RDB-Id header.
		/// </param>
		public static IReadOnlyList<WornMesh> FromTemplate(RdbReader rdb, ReadOnlySpan<byte> decrypted)
		{
			var result = new List<WornMesh>();
			var seen = new HashSet<uint>();

			// The sub-record is byte-packed rather than word-aligned, so every byte offset has to be probed for a
			// field-9 tag followed by its value.
			for (var i = 4; i + 4 <= decrypted.Length; i++)
			{
				if (decrypted.ReadU32Le(i - 4) != WornMeshField)
					continue;

				var meshId = decrypted.ReadU32Le(i);
				if (meshId is < 1000 or > 20_000_000 || !seen.Add(meshId))
					continue;

				if (!rdb.TryGet(RdbAssetExtractor.MeshIndexFileType, meshId, out var entry) || entry.Size == 0)
					continue;

				MeshIndexFile mesh;
				try
				{
					mesh = MeshIndexFile.Parse(meshId, rdb.ReadDecompressed(entry));
				}
				catch
				{
					continue;
				}

				var src = mesh.SourceFile;
				if (src == null)
					continue;

				result.Add(new WornMesh(meshId, src, mesh.Skinned));
			}

			return result;
		}

		/// <summary>
		///     Picks the meshes one character wears from an item's field-9 meshes: when the item ships a mesh of the
		///     wanted gender, every mesh of the other gender is dropped; gender-neutral meshes are always kept.
		/// </summary>
		/// <param name="wantGender">"Female" or "Male"; null keeps every mesh.</param>
		/// <remarks>
		///     The gender is all that pairs two variants: their export names need not match. The Slave Manacles carry
		///     <c>0269_global_cloth_cotton_male_startup_with_handcuffs</c> (700842) and
		///     <c>0270_set_global_cotton_female</c> (700815), both wrist-only meshes (cluster <c>ItemWrist</c>) sized to
		///     each sex's bind pose, so keeping both draws a second, male-sized cuff off a female hand. When the wanted
		///     gender is absent the other gender's meshes are kept, so an item that ships only one gender still renders.
		/// </remarks>
		public static IReadOnlyList<uint> SelectForGender(IReadOnlyList<WornMesh> meshes, string? wantGender)
		{
			if (wantGender == null || meshes.All(m => m.Gender != wantGender))
				return meshes.Select(m => m.MeshIndexId).ToList();

			return meshes.Where(m => m.Gender == null || m.Gender == wantGender).Select(m => m.MeshIndexId).ToList();
		}

		/// <summary>
		///     The worn meshindex ids for one item, filtered to the wanted gender by <see cref="SelectForGender" />.
		/// </summary>
		/// <param name="wantGender">"Female" or "Male"; null keeps every mesh.</param>
		public static IReadOnlyList<uint> WornMeshIds(RdbReader rdb, ReadOnlySpan<byte> decrypted, string? wantGender)
		{
			return SelectForGender(FromTemplate(rdb, decrypted), wantGender);
		}

		public readonly record struct WornMesh(uint MeshIndexId, string SourcePath, bool Skinned)
		{
			/// <summary>
			///     The gender the mesh's export path names, or null when the asset is gender-neutral. "female" is
			///     tested first because it contains "male" as a substring.
			/// </summary>
			public string? Gender
			{
				get
				{
					var p = SourcePath.Replace('/', '\\').ToLowerInvariant();
					if (p.Contains("female"))
						return "Female";
					if (p.Contains("male"))
						return "Male";

					return null;
				}
			}
		}
	}
}
