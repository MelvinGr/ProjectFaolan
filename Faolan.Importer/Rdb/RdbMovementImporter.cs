using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Rdb;
using Faolan.Core.Rdb.Assets;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Rdb
{
	/// <summary>
	///     The client's movement sets (RDB 1010205) and which of them each MonsterData model (RDB 1010201) moves by.
	///     The client advances an NPC along a MoveTask path at <c>movementset[mode]</c>; the server reads these rows to
	///     step its own position model at the same speed. See <c>docs/re/movetask-grammar.md</c>.
	/// </summary>
	public static class RdbMovementImporter
	{
		public const uint MovementSetType = 1010205;

		public sealed record Result(int Sets, int Models, int Unresolved);

		public static async Task<Result> ImportAsync(DatabaseContext db, string rdbDir, string? proxyBase)
		{
			using var rdb = new RdbReader(rdbDir, proxyBase);

			var sets = new Dictionary<uint, MovementSet>();
			foreach (var e in rdb.EntriesOfType(MovementSetType).Where(rdb.CanRead))
			{
				var root = ParseRoot(rdb.ReadDecompressed(e), "movementset")
				           ?? throw new InvalidOperationException($"RDB {MovementSetType}/{e.Id} is not a <movementset> document.");
				sets[e.Id] = new MovementSet
				{
					Id = e.Id,
					Name = root.Attribute("name")?.Value ?? "",
					WalkSpeed = Speed(root, "basewalkspeed", e.Id),
					RunSpeed = Speed(root, "baserunspeed", e.Id),
					SprintSpeed = Speed(root, "basesprintspeed", e.Id)
				};
			}

			var models = new List<MonsterMovement>();
			var unresolved = 0;
			foreach (var e in rdb.EntriesOfType(MonsterDataFile.Type).Where(rdb.CanRead))
			{
				// Props and buildings name no movement set, and a few 1010201 records are <animsys> documents.
				var root = ParseRoot(rdb.ReadDecompressed(e), "monsterdata");
				if (root == null)
					continue;

				var idle = Id(root, "movementsetidle") ?? Id(root, "movementset");
				if (idle == null)
					continue;

				var combat = Id(root, "movementsetcombat") ?? idle;
				if (!sets.ContainsKey(idle.Value) || !sets.ContainsKey(combat.Value))
				{
					unresolved++;
					continue;
				}

				models.Add(new MonsterMovement { MonsterDataId = e.Id, IdleMovementSetId = idle.Value, CombatMovementSetId = combat.Value });
			}

			// The client's files are authoritative for both tables: delete and reinsert, children first.
			db.MonsterMovements.RemoveRange(await db.MonsterMovements.ToListAsync());
			db.MovementSets.RemoveRange(await db.MovementSets.ToListAsync());
			await db.SaveChangesAsync();

			db.MovementSets.AddRange(sets.Values);
			await db.SaveChangesAsync();
			db.MonsterMovements.AddRange(models);
			await db.SaveChangesAsync();

			return new Result(sets.Count, models.Count, unresolved);
		}

		private static XElement? ParseRoot(byte[] body, string rootTag)
		{
			var xml = RdbXml.Carve(Encoding.Latin1.GetString(body), rootTag);
			if (xml == null)
				return null;

			try
			{
				return XElement.Parse(xml);
			}
			catch (System.Xml.XmlException)
			{
				return null;
			}
		}

		private static float Speed(XElement root, string attribute, uint id) =>
			float.TryParse(root.Attribute(attribute)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
				? v
				: throw new InvalidOperationException($"RDB {MovementSetType}/{id} has no readable {attribute}.");

		private static uint? Id(XElement root, string attribute) =>
			uint.TryParse(root.Attribute(attribute)?.Value, out var v) && v != 0 ? v : null;
	}
}
