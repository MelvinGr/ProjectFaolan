using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Importer.Rdb;
using Xunit;

namespace Faolan.Tests
{
	// Locks the weighted-appearance pipeline: the create editor's resource refs (SetMorphValue "*..." values),
	// resolved through the client registry (RDB 1000076 -> MorphTarget; the record's leading id is the wire key), must
	// reproduce the weighted (1.0) appearance elements of the captured spawn. faolanx is the reference case: his 7
	// weighted entries resolve 7/7 bit-exact against this client's registry (the other captured characters
	// have 1-2 entries of live-server data-version drift). The always-sent face paint is the eighth; a carve that
	// reads it as an "EntryTableX" scalar skips it.
	public class WeightedAppearanceTests
	{
		private static readonly (string Ref, ushort Tag, byte Category)[] Registry =
		[
			("*beardmesh_3181870", 0x02BB, 4), ("*hairmesh_566206", 0x012C, 3), ("*texscript_1136960", 0x0193, 10), ("*texscript_183875", 0x00B7, 2), // face paint - the first element of every created spawn; 0xB7 is its real wire key
			("*texscript_202393", 0x00E3, 8), ("*texscript_213934", 0x0112, 7), ("*texscript_3113027", 0x01CF, 6), ("*texscript_3770894", 0x0323, 9)
		];

		// faolanx's editor resource-ref stream (Faolanx_mage-necromancer_create.json, in send order) and his spawn's
		// weighted entry tags (Faolanx_mage-necromancer_login, idx 1-7, all weight 1.0).
		private static readonly string[] FaolanxRefs =
		[
			"*beardmesh_3181870", "*hairmesh_566206", "*texscript_1136960", "*texscript_183875", "*texscript_202393", "*texscript_213934", "*texscript_3113027", "*texscript_3770894"
		];

		// The face paint first (retail's slot 1), then his other choices in editor send order.
		private static readonly ushort[] FaolanxWire = [0x00B7, 0x02BB, 0x012C, 0x0193, 0x00E3, 0x0112, 0x01CF, 0x0323];

		// There is no substitute face. A null here invites a caller to splice in some captured character's 6 weighted
		// attributes - a hair the player never chose plus two face-marking texscripts - and render it as this
		// character's own appearance. A character wears what it chose, nothing, or the build fails loudly; it never
		// wears somebody else's.
		[Fact]
		public void BuildWeightedEntries_ChoosingNothingBuildsNothing()
		{
			Assert.Empty(PlayerSpawnScaffoldRows.BuildWeightedEntries(null, RegistryDict()));

			// The face paint alone yields exactly the face paint - a carve that is 8 bytes off hides the element inside
			// the "EntryTableX" scalar and skips category 2 as "never emitted".
			var paintOnly = Assert.Single(PlayerSpawnScaffoldRows.BuildWeightedEntries(Resources(["*texscript_183875"]), RegistryDict()));
			Assert.Equal(0xB7u, paintOnly.MorphId);
		}

		// The registry is 1072 rows of static seed content that every spawn resolves through, so its absence is seed
		// corruption - not a cue to dress the character in the capture's face.
		[Fact]
		public void BuildWeightedEntries_WithoutTheRegistry_Throws()
		{
			Assert.Throws<ArgumentNullException>(() => PlayerSpawnScaffoldRows.BuildWeightedEntries(Resources(FaolanxRefs), null!));
		}

		// A ref the registry does not know is content the importer never took in. Dropping it silently costs the
		// character a chosen resource - and, when it is the only one, its whole face.
		[Fact]
		public void BuildWeightedEntries_WithAnUnimportedRef_ThrowsNamingIt()
		{
			var ex = Assert.Throws<InvalidOperationException>(() => PlayerSpawnScaffoldRows.BuildWeightedEntries(Resources(["*texscript_999999"]), RegistryDict()));
			Assert.Contains("*texscript_999999", ex.Message);
		}

		[Fact]
		public void BuildAppearanceEntries_UsesTheResolvedWeightedEntries()
		{
			var character = new Character
			{
				Id = 0x02000007,
				Class = ConanClass.Necromancer,
				BodyResources = Resources(FaolanxRefs)
			}; // Faolanx is a mage-necromancer

			var entries = PlayerSpawnScaffoldRows.BuildAppearanceEntries(character, PlayerSpawnScaffoldRows.BuildWeightedEntries(character.BodyResources, RegistryDict()));

			// 8 weighted (face paint first) + no morphs; Word2 slot ordinals 1..8. No closer - the record the old
			// carve appended here was the skill list's frame word + first skill, which the writer now derives.
			Assert.Equal(8, entries.Count);
			Assert.Equal(FaolanxWire.Select(t => (uint)t), entries.Select(e => e.MorphId));
			Assert.Equal(Enumerable.Range(1, 8).Select(i => (uint)i), entries.Select(e => e.Word2));
		}

		// Slot 2 is the beard's, so a character with none - every woman - leaves it vacant and her hair takes slot 3,
		// where a bearded man's hair sits. Numbered 1..n instead, her hair landed in the beard slot: it still rendered in
		// the world, but the client's select-screen preview dropped it and she showed bald on character select.
		[Fact]
		public void ABeardlessCharacter_LeavesTheBeardSlotVacant_SoTheHairKeepsSlot3()
		{
			var character = new Character
			{
				Id = 0x02000008,
				Sex = Sex.Female,
				BodyResources = Resources(["*hairmesh_566206", "*texscript_183875", "*texscript_202393"])
			};

			var entries = PlayerSpawnScaffoldRows.BuildAppearanceEntries(character, PlayerSpawnScaffoldRows.BuildWeightedEntries(character.BodyResources, RegistryDict()));

			Assert.Equal([0x00B7u, 0x012Cu, 0x00E3u], entries.Select(e => e.MorphId)); // face paint, hair, texscript
			Assert.Equal([1u, 3u, 4u], entries.Select(e => e.Word2));
		}

		// Without face paint, slot 1 stays vacant and the beard keeps slot 2 - what retail does for a character who
		// removed his.
		[Fact]
		public void WithoutFacePaint_TheBeardStillTakesSlot2()
		{
			var entries = PlayerSpawnScaffoldRows.BuildWeightedEntries(Resources(["*beardmesh_3181870", "*hairmesh_566206"]), RegistryDict());

			Assert.Equal([2u, 3u], entries.Select(e => e.Word2));
		}

		[Fact]
		public void FaolanxRefs_ResolveToHisCapturedWeightedEntries()
		{
			var entries = PlayerSpawnScaffoldRows.BuildWeightedEntries(Resources(FaolanxRefs), RegistryDict());

			Assert.Equal(FaolanxWire.Length, entries!.Count);
			for (var i = 0; i < entries.Count; i++)
			{
				Assert.Equal(FaolanxWire[i], (ushort)entries[i].MorphId);
				Assert.Equal(1f, entries[i].Value); // weight 1.0
			}
		}

		// The id leads its record and is the wire tag. The ids here deliberately jump (3 -> 0x148): a parser that
		// starts 4 bytes late reads the id off the end of each record - the id of the record after it - and subtracts
		// one, which is right only while ids ascend by exactly one. A gap is the case that tells the two apart, and is
		// what mis-tags `*texscript_4747783` as a beard.
		[Fact]
		public void ParseRegistry_ReadsRecordsAndAssignsWireTags()
		{
			// Synthetic registry payload: [12 bytes][u32 count][u32 version=2] then records.
			var payload = new List<byte>();
			payload.AddRange(new byte[12]);
			payload.AddRange(BitConverter.GetBytes(2u)); // count
			payload.AddRange(BitConverter.GetBytes(2u)); // version

			Record(3, "02_BrowLow", 0, 1f);
			Record(0x148, "*texscript_1108153", 6, 1f);

			var targets = RdbMorphTargetImporter.ParseRegistry(payload.ToArray());

			Assert.Equal(2, targets.Count);
			Assert.Equal(3u, targets[0].Id); // verbatim, not id - 1
			Assert.Equal("02_BrowLow", targets[0].Name);
			Assert.Equal(0x148u, targets[1].Id);
			Assert.Equal(6, targets[1].Category);
			Assert.Equal(1f, targets[1].Weight);
			return;

			void Record(uint id, string name, uint category, float weight)
			{
				payload.AddRange(BitConverter.GetBytes(id));
				payload.AddRange(BitConverter.GetBytes((uint)name.Length));
				payload.AddRange(Encoding.ASCII.GetBytes(name));
				payload.AddRange(BitConverter.GetBytes(category));
				payload.AddRange(BitConverter.GetBytes(0u)); // default
				payload.AddRange(BitConverter.GetBytes(weight));
			}
		}

		// A repeated id would silently overwrite another entry, so the parser refuses.
		[Fact]
		public void ParseRegistry_WithADuplicateId_Throws()
		{
			var payload = new List<byte>();
			payload.AddRange(new byte[12]);
			payload.AddRange(BitConverter.GetBytes(2u));
			payload.AddRange(BitConverter.GetBytes(2u));

			Record(7, "*hairmesh_1", 3);
			Record(7, "*hairmesh_2", 3);

			var ex = Assert.Throws<InvalidOperationException>(() => RdbMorphTargetImporter.ParseRegistry(payload.ToArray()));
			Assert.Contains("duplicate morph-target id 7", ex.Message);
			return;

			void Record(uint id, string name, uint category)
			{
				payload.AddRange(BitConverter.GetBytes(id));
				payload.AddRange(BitConverter.GetBytes((uint)name.Length));
				payload.AddRange(Encoding.ASCII.GetBytes(name));
				payload.AddRange(BitConverter.GetBytes(category));
				payload.AddRange(BitConverter.GetBytes(0u));
				payload.AddRange(BitConverter.GetBytes(1f));
			}
		}

		private static Dictionary<string, MorphTarget> RegistryDict()
		{
			return Registry.ToDictionary(r => r.Ref, r => new MorphTarget
			{
				Id = r.Tag,
				Name = r.Ref,
				Category = r.Category,
				Weight = 1f
			});
		}

		private static List<CharacterBodyResource> Resources(IEnumerable<string> refs)
		{
			return refs
				.Select((r, i) => new CharacterBodyResource
				{
					Ref = r,
					Sequence = i
				})
				.ToList();
		}
	}
}
