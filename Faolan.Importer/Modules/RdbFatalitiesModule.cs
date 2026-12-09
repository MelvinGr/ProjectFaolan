using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;
using Faolan.Core.Database.Tables;
using Faolan.Core.Rdb;
using Faolan.Core.Rdb.Assets;
using Faolan.Importer.Cli;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     Fills <see cref="FatalityGroup" /> and <see cref="FatalityFinisher" /> from the client's fatality groups
	///     (RDB 1010219, plain XML) and the execution lengths from its animation catalog (RDB 1010511:1).
	/// </summary>
	/// <remarks>
	///     <para>
	///         Each finisher's length is its <c>selftargetanimation</c> played on the male and on the female human
	///         skeleton (<see cref="AnimationCatalog.PlayingSeconds" />). A <see cref="FatalityGroupKind.Generic" />
	///         finisher with no length on either body fails the import: the server would have no length to put in
	///         the victim's attach task, and a stand-in value is one retail never sends.
	///     </para>
	///     <para>
	///         The group's <see cref="FatalityGroupKind" /> comes from its name. A name that fits none of the known
	///         shapes also fails the import, so a group of a new kind cannot slip into the weapon-based choice.
	///     </para>
	/// </remarks>
	public sealed class RdbFatalitiesModule : IImportModule
	{
		/// <summary>The client's <c>&lt;fatalitygroup&gt;</c> records.</summary>
		public const uint FatalityGroupType = 1010219;

		/// <summary>
		///     The human skeletons a player character plays its animations on. Their <c>tree</c>s resolve every
		///     generic finisher to a <c>male_fighting_fatality_*</c> / <c>female_fighting_fatality_*</c> clip; the
		///     female lengths match all 65 attach records of the three female-barbarian captures exactly.
		/// </summary>
		public const uint MaleSkeleton = 9612, FemaleSkeleton = 30677;

		/// <summary>
		///     A generic group's name: one weapon class, or a main-hand and off-hand pair. 4188947 is named
		///     <c>1H-Blunt_and_1H-Dagger</c> while its criteria say 1H-Sword; the criteria are what the client matches.
		/// </summary>
		private static readonly Regex GenericName = new Regex(@"^Fatalitygroup_(1H|2H|Ranged)-[A-Za-z]+(_and_1H-[A-Za-z]+)?$", RegexOptions.CultureInvariant);

		/// <summary>The criteria value the encounter-scripted groups carry instead of a weapon class.</summary>
		private const uint ScriptedCriteria = 53;

		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode> { WriteMode.Insert, WriteMode.Upsert, WriteMode.Overwrite };

		public ImportSource Source => ImportSource.Rdb;

		public string Description => "Fatality groups and finishers (RDB 1010219) with each finisher's execution length (RDB 1010511:1).";
		public string Name => "rdb-fatalities";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			using var rdb = new RdbReader(ctx.RdbDir!, ctx.RdbProxyBase);
			var groups = new List<FatalityGroup>();
			foreach (var entry in rdb.EntriesOfType(FatalityGroupType).Where(rdb.CanRead))
			{
				var xml = RdbXml.Carve(Encoding.UTF8.GetString(rdb.ReadDecompressed(entry)), "fatalitygroup")
				          ?? throw new InvalidOperationException($"RDB {FatalityGroupType}:{entry.Id} has no <fatalitygroup> element.");
				groups.Add(Parse(entry.Id, XElement.Parse(xml)));
			}

			if (groups.Count == 0)
				throw new InvalidOperationException($"RDB {FatalityGroupType}: no readable fatality groups.");

			foreach (var finisher in groups.SelectMany(g => g.Finishers))
			{
				finisher.MaleSeconds = Length(rdb, MaleSkeleton, "male_", finisher.SelfTargetAnimation);
				finisher.FemaleSeconds = Length(rdb, FemaleSkeleton, "female_", finisher.SelfTargetAnimation);
			}

			var unplayable = groups.Where(g => g.Kind == FatalityGroupKind.Generic)
				.SelectMany(g => g.Finishers.Where(f => f.MaleSeconds == null || f.FemaleSeconds == null).Select(f => $"{g.Id}#{f.Position} {f.SelfTargetAnimation}"))
				.ToList();
			if (unplayable.Count > 0)
				throw new InvalidOperationException($"RDB {FatalityGroupType}: {unplayable.Count} generic finisher(s) have no attacker clip on a player skeleton: " +
				                                    string.Join(", ", unplayable));

			// Delete + reinsert: the client's own ids make this a clean rebuild, and the finishers cascade with their group.
			await ctx.Db.FatalityGroups.ExecuteDeleteAsync();
			ctx.Db.FatalityGroups.AddRange(groups);
			await ctx.Db.SaveChangesAsync();

			foreach (var kind in groups.GroupBy(g => g.Kind).OrderBy(k => k.Key))
				ctx.Out.WriteLine($"  {kind.Key,-15} {kind.Count(),3} groups, {kind.Sum(g => g.Finishers.Count),3} finishers");

			return new ImportResult($"{groups.Count} fatality groups, {groups.Sum(g => g.Finishers.Count)} finishers; " +
			                        $"{groups.Where(g => g.Kind == FatalityGroupKind.Generic).Sum(g => g.Finishers.Count)} generic, each with a male and a female length");
		}

		/// <summary>
		///     One <c>&lt;fatalitygroup&gt;</c> element as a group and its finishers, positions counted from 1 in record
		///     order. Public so a test can hold the parse to a record without an RDB present.
		/// </summary>
		public static FatalityGroup Parse(uint id, XElement element)
		{
			var name = (string?)element.Attribute("name") ?? throw new InvalidOperationException($"RDB {FatalityGroupType}:{id} has no name.");
			var group = new FatalityGroup
			{
				Id = id,
				Name = name,
				Criteria = OptionalUInt(element, "criteria"),
				OffhandCriteria = OptionalUInt(element, "offhandcriteria")
			};
			group.Kind = Classify(group);

			var position = 0u;
			foreach (var fatality in element.Elements("fatality"))
			{
				position++;
				group.Finishers.Add(new FatalityFinisher
				{
					GroupId = id,
					Position = position,
					Name = (string?)fatality.Attribute("name") ?? "",
					MinLevel = OptionalUInt(fatality, "minlevel") ?? throw new InvalidOperationException($"RDB {FatalityGroupType}:{id} finisher {position} has no minlevel."),
					SelfTargetAnimation = (string?)fatality.Attribute("selftargetanimation") ?? "",
					TargetAnimation = (string?)fatality.Attribute("targetanimation") ?? ""
				});
			}

			// The weapon-based choice treats the eligible finishers as a prefix of the group.
			if (!group.Finishers.Select(f => f.MinLevel).SequenceEqual(group.Finishers.Select(f => f.MinLevel).Order()))
				throw new InvalidOperationException($"RDB {FatalityGroupType}:{id} ({name}): finishers are not in ascending minlevel.");

			return group;
		}

		/// <summary>What a group is for, from its name and criteria; see <see cref="FatalityGroupKind" />.</summary>
		public static FatalityGroupKind Classify(FatalityGroup group)
		{
			if (group.Criteria == ScriptedCriteria)
				return FatalityGroupKind.Scripted;
			if (group.Name.StartsWith("Fatalitygroup_stealth_", StringComparison.Ordinal))
				return FatalityGroupKind.Stealth;
			if (group.Name.Contains("-Exclusive", StringComparison.Ordinal))
				return FatalityGroupKind.ClassExclusive;
			if (group.Name.EndsWith("_Khitai", StringComparison.Ordinal))
				return FatalityGroupKind.Khitai;
			if (group.Criteria != null && GenericName.IsMatch(group.Name))
				return FatalityGroupKind.Generic;

			throw new InvalidOperationException($"RDB {FatalityGroupType}:{group.Id}: '{group.Name}' fits no known fatality-group kind.");
		}

		private static float? Length(RdbReader rdb, uint skeleton, string bodyPrefix, string animation)
		{
			if (AnimationCatalog.PlayingSeconds(rdb, skeleton, animation) is not { } playing)
				return null;

			// The skeleton constants are only right if they resolve to that body's clips.
			if (!playing.Resource.StartsWith(bodyPrefix, StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException($"Skeleton {skeleton} maps '{animation}' to '{playing.Resource}', not a {bodyPrefix.TrimEnd('_')} clip.");

			return playing.Seconds;
		}

		private static uint? OptionalUInt(XElement element, string attribute)
		{
			return (string?)element.Attribute(attribute) is { } text ? uint.Parse(text, CultureInfo.InvariantCulture) : null;
		}
	}
}
