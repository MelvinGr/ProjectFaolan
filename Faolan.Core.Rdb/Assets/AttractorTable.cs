using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Faolan.Core.Rdb.Assets
{
	/// <summary>
	///     The humanoid attach points ("attractors") that held and sheathed items hang from, read from the client's
	///     ANIMSYS records (RDB type 1010200, docs/rdb/skeleton-grammar.md).
	/// </summary>
	/// <remarks>
	///     An ANIMSYS record is XML: <c>&lt;attractor name="RightHip" type="12"&gt;&lt;relative bone="rig_bone_blade_hip"&gt;
	///     &lt;translation&gt;x y z&lt;/translation&gt;&lt;rotation&gt;x y z&lt;/rotation&gt;&lt;/relative&gt;&lt;/attractor&gt;</c>,
	///     the rotation in degrees. An item names the attractor by its <c>type</c> number (see
	///     <see cref="WeaponAttachPoints" />). The humanoid records agree on the common types and differ only in which
	///     optional ones they define, so the table keeps, per type, the definition most records give.
	///     Evidence: ANIMSYS records 4916 and 5899; skeletons 9612, 14853, 30677.
	/// </remarks>
	public static class AttractorTable
	{
		/// <summary>The ANIMSYS XML resource type.</summary>
		public const uint AnimsysType = 1010200;

		/// <summary>One attach point: the bone it hangs from and its offset in that bone's space.</summary>
		public sealed record Attractor(int Type, string Name, string Bone, float[] Translation, float[] RotationDegrees);

		private static readonly Regex AttractorRx = new("<attractor\\s([^>]*)>(.*?)</attractor>", RegexOptions.Singleline | RegexOptions.Compiled);
		private static readonly Regex TypeRx = new("type=\"(\\d+)\"", RegexOptions.Compiled);
		private static readonly Regex NameRx = new("name=\"([^\"]*)\"", RegexOptions.Compiled);
		private static readonly Regex BoneRx = new("bone=\"([^\"]*)\"", RegexOptions.Compiled);
		private static readonly Regex TranslationRx = new("<translation>([^<]*)</translation>", RegexOptions.Compiled);
		private static readonly Regex RotationRx = new("<rotation>([^<]*)</rotation>", RegexOptions.Compiled);

		/// <summary>
		///     Every attractor type the humanoid ANIMSYS records define, by type number. Only records that carry the
		///     weapon-sheath bone (<c>rig_bone_blade_hip</c>) are humanoid; creature rigs are skipped.
		/// </summary>
		public static IReadOnlyDictionary<int, Attractor> LoadHumanoid(RdbReader rdb)
		{
			var votes = new Dictionary<int, Dictionary<string, (Attractor A, int Count)>>();
			foreach (var entry in rdb.EntriesOfType(AnimsysType))
			{
				if (!rdb.CanRead(entry))
					continue;

				string xml;
				try
				{
					xml = Encoding.Latin1.GetString(rdb.ReadDecompressed(entry));
				}
				catch
				{
					continue;
				}

				if (!xml.Contains("rig_bone_blade_hip", StringComparison.Ordinal))
					continue;

				foreach (var a in Parse(xml))
				{
					if (!votes.TryGetValue(a.Type, out var byShape))
						votes[a.Type] = byShape = [];

					var key = $"{a.Bone}|{string.Join(',', a.Translation)}|{string.Join(',', a.RotationDegrees)}";
					byShape[key] = byShape.TryGetValue(key, out var seen)
						? (seen.A, seen.Count + 1)
						: (a, 1);
				}
			}

			return votes.ToDictionary(kv => kv.Key, kv => kv.Value.Values.OrderByDescending(v => v.Count).First().A);
		}

		/// <summary>The attractors of one ANIMSYS XML document.</summary>
		public static IEnumerable<Attractor> Parse(string xml)
		{
			foreach (Match m in AttractorRx.Matches(xml))
			{
				var attrs = m.Groups[1].Value;
				var body = m.Groups[2].Value;
				if (!int.TryParse(TypeRx.Match(attrs).Groups[1].Value, out var type))
					continue;

				var bone = BoneRx.Match(body).Groups[1].Value;
				if (bone.Length == 0)
					continue;

				yield return new Attractor(type, NameRx.Match(attrs).Groups[1].Value, bone, Vector(TranslationRx.Match(body).Groups[1].Value),
					Vector(RotationRx.Match(body).Groups[1].Value));
			}
		}

		private static float[] Vector(string text)
		{
			var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
			var v = new float[3];
			for (var i = 0; i < 3 && i < parts.Length; i++)
				v[i] = float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var f)
					? f
					: 0f;
			return v;
		}
	}

	/// <summary>
	///     Which attractor a held item hangs from, drawn and put away, as the client decides it.
	/// </summary>
	/// <remarks>
	///     From the client's item holder (FUN_01124b60): a main-hand weapon (slot 6) uses its template stat 460 when
	///     drawn and 94 when put away, defaulting to 1 (right hand) and 11 (left hip, a cross-draw); an off-hand one
	///     (slot 8) uses 461 and 95, defaulting to 2 (left hand) and 12 (right hip); the ranged slot (20) uses stat 96
	///     and the ammo slot (21) stat 97 in both states. Template stats are the item template's property fields
	///     (<see cref="ItemTemplateProperties" />). The Marlin Spike (3735601) carries 460=1 461=2 94=11 95=12.
	/// </remarks>
	public static class WeaponAttachPoints
	{
		/// <summary>The drawn and put-away attractor types for an item in <paramref name="slot" />, or null.</summary>
		public static (int Drawn, int Sheathed)? For(int slot, IReadOnlyDictionary<uint, uint> fields)
		{
			int Stat(uint id) => fields.TryGetValue(id, out var v)
				? (int)v
				: 0;

			int Or(int value, int fallback) => value != 0
				? value
				: fallback;

			return slot switch
			{
				6 => (Or(Stat(460), 1), Or(Stat(94), 11)),
				8 => (Or(Stat(461), 2), Or(Stat(95), 12)),
				20 when Stat(96) != 0 => (Stat(96), Stat(96)),
				21 when Stat(97) != 0 => (Stat(97), Stat(97)),
				_ => null
			};
		}
	}
}
