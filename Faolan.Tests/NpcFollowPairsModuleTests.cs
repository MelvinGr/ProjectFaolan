using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Importer.Extractors;
using Faolan.Importer.Modules;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     How a captured follow pair becomes template bindings: it binds the two types its spawns carried, and only a
	///     pair whose types are unknown falls back to binding by name.
	/// </summary>
	public class NpcFollowPairsModuleTests
	{
		private const uint Captain = 12741;
		private const uint HalenA = 12795;
		private const uint HalenB = 12797;
		private const uint NobleA = 12796;

		private static readonly IReadOnlyDictionary<string, IReadOnlyList<uint>> ByName =
			new Dictionary<string, IReadOnlyList<uint>>(StringComparer.OrdinalIgnoreCase)
			{
				["Halen van Dummy"] = [HalenA, HalenB, 20001, 20002, 20003],
				["Nobleman"] = [NobleA, 20011, 20012],
				["Black Dragon Guard Captain Patroller"] = [Captain],
				["Nemedian Archer"] = [30001, 30002],
				["Nemedian Captain"] = [30010]
			};

		private static NpcFollowPair Pair(string follower, string leader, uint followerId, uint leaderId) =>
			new(follower, leader, 0, 0, 0, 0) { FollowerTemplateId = followerId, LeaderTemplateId = leaderId };

		[Fact]
		public void Shared_name_binds_only_the_captured_templates()
		{
			var (wanted, unresolved) = NpcFollowPairsModule.Resolve(
			[
				Pair("Halen van Dummy", "Black Dragon Guard Captain Patroller", HalenA, Captain),
				Pair("Nobleman", "Black Dragon Guard Captain Patroller", NobleA, Captain),
				Pair("Halen van Dummy", "Halen van Dummy", HalenA, HalenB)
			], ByName, new HashSet<uint>());

			Assert.Equal(new HashSet<(uint, uint)> { (HalenA, Captain), (NobleA, Captain), (HalenA, HalenB) }, wanted);
			Assert.Equal(0, unresolved);
		}

		[Fact]
		public void Unknown_templates_fall_back_to_the_name()
		{
			var (wanted, unresolved) = NpcFollowPairsModule.Resolve(
			[
				Pair("Nemedian Archer", "Nemedian Captain", 0, 0),
				Pair("Halen van Dummy", "Halen van Dummy", 0, 99999)
			], ByName, new HashSet<uint>());

			Assert.Equal(new HashSet<(uint, uint)> { (30001, 30010), (30002, 30010) }, wanted);
			Assert.Equal(1, unresolved);
		}

		[Fact]
		public void A_pair_cast_in_a_scene_binds_nothing()
		{
			var (wanted, _) = NpcFollowPairsModule.Resolve(
				[Pair("Nobleman", "Black Dragon Guard Captain Patroller", NobleA, Captain)],
				ByName, new HashSet<uint> { NobleA, Captain });

			Assert.Empty(wanted);
		}
	}
}
