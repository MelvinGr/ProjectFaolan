using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Extensions;
using Faolan.Core.Progression;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;
using Faolan.Importer.Modules;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// Locks the NPC spawn extraction: MapChange sets the current map; a following FA015807 with a small (NPC) handle
	// yields a spawn with name/position/map, while a spawn whose handle is in the instance range (the player's own)
	// is skipped.
	public class NpcSpawnExtractorTests
	{
		[Fact]
		public void Extract_IgnoresSpawnsBeforeAnyMapChange()
		{
			var entries = NpcSpawnExtractor.Extract([Spawn(0x0004DE8A, 1f, 2f, 3f, "Orphan")]);

			Assert.Empty(entries); // no current map yet
		}

		// Against a real captured body, the extractor lifts the dissected identity from the CharacterIIR: a humanoid
		// (Casilda) with worn equipment and an animal (Crocodile, no equipment), each with its NpcStats.template_id.
		[Theory, InlineData("SpawnNpcCasilda", "Casilda", 9411u, 83u, 3u, true), InlineData("SpawnNpcCrocodile", "Crocodile", 14049u, 64u, 0u, false)]
		public void Extract_LiftsIdentityFromCapturedIir(string golden, string name, uint templateId, uint race, uint sex, bool hasEquipment)
		{
			var packets = new List<CapturedPacket>
			{
				MapChange(4010),
				RawSpawn(Golden.Bytes(golden))
			};

			var entry = Assert.Single(NpcSpawnExtractor.Extract(packets));

			Assert.Equal(name, entry.Name);
			Assert.Equal(templateId, entry.TemplateId);
			Assert.Equal(race, entry.Race);
			Assert.Equal(sex, entry.Sex);
			Assert.Equal(hasEquipment, entry.HasEquipment);
		}

		[Fact]
		public void Extract_TracksMap_SkipsPlayer_ReadsNpc()
		{
			var packets = new List<CapturedPacket>
			{
				MapChange(2040),
				Spawn(0x0004DE8A, 333.2f, 146.3f, 706.0f, "Kalanthes"),
				Spawn(0x0802E5D4, 10f, 20f, 30f, "NecroL80") // player (handle >= 0x02000000) -> skipped
			};

			var entries = NpcSpawnExtractor.Extract(packets);

			Assert.Single(entries);
			var npc = entries[0];
			Assert.Equal(2040u, npc.MapId);
			Assert.Equal("Kalanthes", npc.Name);
			Assert.Equal(0x0004DE8Au, npc.Handle);
			Assert.Equal(333.2f, npc.X, 0.1f);
		}

		// An epic-mode window is not evidence for the normal stat columns. Epic re-tunes the same templates -
		// measured on chat-annotated-3's back-to-back Spider Caverns entries, Cavecrawler/Cavehunter carry ~8x the
		// health at the same name, template and level - so everything under an epic PlayfieldF is skipped until a
		// normal MapChange arrives.
		[Fact]
		public void Extract_SkipsSpawnsInsideAnEpicWindow()
		{
			var packets = new List<CapturedPacket>
			{
				EpicMapChange(1004),
				Spawn(0x0004DE8A, 1f, 2f, 3f, "Cavecrawler"),
				MapChange(1004),
				Spawn(0x0004DE8B, 4f, 5f, 6f, "Cavecrawler")
			};

			var entry = Assert.Single(NpcSpawnExtractor.Extract(packets));

			Assert.Equal(0x0004DE8Bu, entry.Handle); // only the normal window's spawn survives
		}

		// Another player's pet carries its owner in the spawn (CoreCharacter f8) for every viewer, while the PetIIR
		// binding reaches only the owner: the Ravager of Jhil outside the Thirsty Dog was a necromancer capture's
		// passer-by's pet, owner 0x013189AE, and nothing else in that capture said so.
		[Fact]
		public void Extract_ReadsThePetOwner()
		{
			var entries = NpcSpawnExtractor.Extract([MapChange(4020), Spawn(0x000041A8, 1f, 2f, 3f, "Ravager of Jhil", 18463, 0x013189AE), Spawn(0x000041A9, 4f, 5f, 6f, "Skeggi", 9000)]);

			Assert.Equal(0x013189AEu, entries[0].PetOwner);
			Assert.Equal(0u, entries[1].PetOwner);
		}

		[Fact]
		public void BurstTruthSpawns_DropsAnOwnedCreature()
		{
			var capture = new NamedCapture("pet", [MapChange(4020), Spawn(0x000041A8, 933.9f, 158.9f, 717.6f, "Ravager of Jhil", 18463, 0x013189AE), Spawn(0x000041A9, 940f, 158.9f, 717.6f, "Skeggi", 9000)]);

			var (spawns, _, types) = NpcImportOps.BuildBurstTruthSpawns([capture], new HashSet<string>(), new HashSet<uint>(), (_, _, _, _) => false);

			Assert.Equal("Skeggi", Assert.Single(spawns).Name);
			Assert.DoesNotContain(types, t => t.TemplateId == 18463);
		}

		// A creature a script spawns at a fixed point is not a placement there, though its type stands elsewhere. The
		// volcano's Mercenary victim of the second group appears on its point, while the camp's own Mercenary of Acheron
		// stands 0.67 units off it (631.054, 288.044, 476.555) and is a real placement, as is any other creature there.
		[Fact]
		public void BurstTruthSpawns_DropsAScriptedSpawnPoint_AndKeepsTheType()
		{
			var point = NpcsModule.ScriptedSpawnPoints.Single(p => p.Position.X == 630.771f);
			var capture = new NamedCapture("eruption", [MapChange(point.MapId),
				Spawn(0x000041A8, point.Position.X, point.Position.Y + 0.0001f, point.Position.Z, "Mercenary of Acheron", point.TemplateId),
				Spawn(0x000041A9, 631.054f, 288.044f, 476.555f, "Mercenary of Acheron", point.TemplateId),
				Spawn(0x000041AA, point.Position.X, point.Position.Y, point.Position.Z + 0.01f, "Skeggi", 9000)]);

			var (spawns, _, types) = NpcImportOps.BuildBurstTruthSpawns([capture], new HashSet<string>(), new HashSet<uint>(), (_, _, _, _) => false, NpcsModule.ScriptedSpawnPoints);

			Assert.Equal([0x000041A9u, 0x000041AAu], spawns.Select(s => s.Handle).Order());
			Assert.Contains(types, t => t.Handle == 0x000041A8);
		}

		// Every victim of the eruption is a scripted spawn point, so the import leaves none of them standing.
		[Fact]
		public void ScriptedSpawnPoints_CoverEveryEruptionVictim()
		{
			var victims = VolcanoEruption.Victims.SelectMany(g => g.Victims).ToList();

			Assert.Equal(victims.Count, NpcsModule.ScriptedSpawnPoints.Count);
			Assert.All(victims, v => Assert.Contains(new ScriptedSpawnPoint(VolcanoEruption.MapId, v.NpcTemplateId, v.Position), NpcsModule.ScriptedSpawnPoints));
		}

		// A creature that streams in fighting a player stands where the chase took it, not on its placement: three
		// Tortage Violent Pirates a necromancer capture's passer-by dragged to a Red Hand City Guard arrived on the
		// road beside him with offensive_target and locked_to naming that player (0x01318AA9). The sighting still
		// counts for the type; it just is not a spot while the type is seen at peace elsewhere.
		[Fact]
		public void BurstTruthSpawns_GivesAChasingCreatureNoPlacement()
		{
			var capture = new NamedCapture("chase", [MapChange(4020), Spawn(0x000041B2, 991.9f, 153.2f, 687.7f, "Violent Pirate", 12228, target: 0x01318AA9), Spawn(0x000041B3, 973.6f, 164.7f, 641.6f, "Violent Pirate", 12228)]);

			var (spawns, _, types) = NpcImportOps.BuildBurstTruthSpawns([capture], new HashSet<string>(), new HashSet<uint>(), (_, _, _, _) => false);

			Assert.Equal(973.6f, Assert.Single(spawns).X, 0.01f);
			Assert.Equal(2, types.Count(t => t.TemplateId == 12228));
		}

		// The same creature re-streamed at home later in the capture keeps that home sighting: the chase split runs
		// before the per-handle dedup, which would otherwise keep the first (chasing) sighting and drop the second.
		[Fact]
		public void BurstTruthSpawns_KeepsTheHomeSightingOfAFormerChaser()
		{
			var capture = new NamedCapture("chase", [MapChange(4020), Spawn(0x000041B2, 991.9f, 153.2f, 687.7f, "Violent Pirate", 12228, target: 0x01318AA9), Spawn(0x000041B2, 973.6f, 164.7f, 641.6f, "Violent Pirate", 12228)]);

			var (spawns, _, _) = NpcImportOps.BuildBurstTruthSpawns([capture], new HashSet<string>(), new HashSet<uint>(), (_, _, _, _) => false);

			Assert.Equal(973.6f, Assert.Single(spawns).X, 0.01f);
		}

		// A chase rarely ends on one bit-exact position twice, so a type engaged there with two different targets, here
		// in two captures, is standing on its own spot and keeps it.
		[Fact]
		public void BurstTruthSpawns_KeepsASpotHeldAgainstTwoTargets()
		{
			var home = Spawn(0x000044DF, 640f, 72f, 790f, "Wharf Rat Guttersnipe", 15619);
			var first = new NamedCapture("first", [MapChange(2020), home, Spawn(0x000044DE, 610.753f, 72.88891f, 804.55615f, "Wharf Rat Guttersnipe", 15619, target: 0x01301265)]);
			var second = new NamedCapture("second", [MapChange(2020), home, Spawn(0x000044DE, 610.753f, 72.88891f, 804.55615f, "Wharf Rat Guttersnipe", 15619, target: 0x0112E7A1)]);

			Assert.Contains(Harvest(first, second), s => s.X == 610.753f);
			Assert.DoesNotContain(Harvest(first), s => s.X == 610.753f);
		}

		// The same creature on the same spot against the same target counts only when it is still there minutes later: a
		// re-stream within seconds is one fight.
		[Theory]
		[InlineData(20, false)]
		[InlineData(180, true)]
		public void BurstTruthSpawns_KeepsASpotOneCreatureHoldsForMinutes(int seconds, bool kept)
		{
			var engaged = Spawn(0x0006337F, 1373.3f, 87.5f, 876.6f, "Corrupted Warrior", 18721, target: 0x01301265);
			var capture = new NamedCapture("held", [MapChange(6200), Spawn(0x00063380, 1340f, 76f, 811f, "Corrupted Warrior", 18721), engaged, engaged with { Ticks = TimeSpan.FromSeconds(seconds).Ticks }]);

			Assert.Equal(kept, Harvest(capture).Any(s => s.X == 1373.3f));
		}

		private static List<NpcSpawnEntry> Harvest(params NamedCapture[] captures)
		{
			return NpcImportOps.BuildBurstTruthSpawns(captures, new HashSet<string>(), new HashSet<uint>(), (_, _, _, _) => false).Spawns;
		}

		// A type no capture saw at peace keeps its chase sighting as its placement rather than losing the NPC.
		[Fact]
		public void BurstTruthSpawns_PlacesATypeOnlyEverSeenChasing()
		{
			var capture = new NamedCapture("stocks", [MapChange(2029), Spawn(0x00006000, 5f, 0f, 5f, "Stocks", 17517, target: 0x01318AA9)]);

			var (spawns, _, _) = NpcImportOps.BuildBurstTruthSpawns([capture], new HashSet<string>(), new HashSet<uint>(), (_, _, _, _) => false);

			Assert.Equal("Stocks", Assert.Single(spawns).Name);
		}

		// A fight between two NPCs is a scripted scene on the spot (an event dummy and its attacker, sparring
		// guards), so a creature whose target is an NPC of the same capture keeps its placement.
		[Fact]
		public void BurstTruthSpawns_KeepsACreatureFightingAnNpc()
		{
			var capture = new NamedCapture("spar", [MapChange(4020), Spawn(0x00005000, 10f, 0f, 10f, "XX Event Melee", 9001, target: 0x00005001), Spawn(0x00005001, 12f, 0f, 10f, "XX Event Melee Dummy", 9002, target: 0x00005000)]);

			var (spawns, _, _) = NpcImportOps.BuildBurstTruthSpawns([capture], new HashSet<string>(), new HashSet<uint>(), (_, _, _, _) => false);

			Assert.Equal(2, spawns.Count);
		}

		// A real PlayfieldFIIR, built by the codec: PlayfieldFCodec.Parse reads the record to its last byte, so a
		// synthetic body with the map id at the right offset is not a MapChange.
		private static CapturedPacket MapChange(uint mapId)
		{
			return Packet(PlayfieldFCodec.Build(Vector3.Zero, mapId, 0, 1, 0x01EA7B9C, 15f, 13.86f, 0));
		}

		// The same record with the epic class word in its proxy - what retail sent on the 19:57:15 Spider Caverns
		// epic entry (0xCABC against the normal 0xC79C).
		private static CapturedPacket EpicMapChange(uint mapId)
		{
			return Packet(PlayfieldFCodec.Build(new PlayfieldFIIR(Vector3.Zero,
				new PlayfieldProxy(mapId, PlayfieldProxy.EpicPlayfieldClass, 0, 1, PlayfieldProxy.PinnedInstanceWord, 0x01EA7B9C),
				0u, 15f, 13.86f, 0u, 7u, 0u)));
		}

		// Frames content as [bodyLen4][content] then a full packet [len4][crc4][headerLen4=0][body].
		private static CapturedPacket Packet(byte[] content)
		{
			var body = new byte[4 + content.Length];
			body.WriteU32Be(0, (uint)content.Length);
			content.CopyTo(body, 4);
			return Wrap(body);
		}

		// Wraps a raw FA015807 body (golden = the post-header body) as a 0x2000 packet (12-byte zero header).
		private static CapturedPacket RawSpawn(byte[] body)
		{
			return Wrap(body);
		}

		// The sub-opcode is body[4:8], exactly as TsharkCaptureReader derives it from a real dump.
		private static CapturedPacket Wrap(byte[] body)
		{
			var full = new byte[12 + body.Length]; // headerLen (full[8..12]) stays 0
			body.CopyTo(full, 12);
			return new CapturedPacket(0, true, 0x2000, body.Length >= 8 ? body.ReadU32Be(4) : 0, full);
		}

		// The name rides a real length-prefixed CoreCharacter message, serialized by the generated type.
		// `SpawnBodyReader.TryReadCharacterMessage` verifies the u32 length ahead of field 1 and re-decodes the message,
		// so a bare `0x0A <len> <name>` at a fixed offset is not a spawn and the fixture has to carry the real thing.
		private static CapturedPacket Spawn(uint handle, float x, float y, float z, string name, uint templateId = 0, uint petOwner = 0, uint target = 0)
		{
			var character = new ProtoCoreCharacterIIR
			{
				Name = name
			};
			if (templateId != 0)
				character.npc_stats = new ProtoCoreCharacterIIR.NpcStats { TemplateId = templateId };
			if (petOwner != 0)
				character.PetOwnerInstance = petOwner;
			if (target != 0)
				character.OffensiveTarget = new ProtoID32 { Type = 50000, Instance = target };
			var message = character.ToProtobuf();

			var content = new byte[Math.Max(56, 40 + message.Length)]; // >= the transform end (body offset 60)
			content.WriteU32Be(0, 0xFA015807);
			content.WriteU32Be(8, handle); // body@12
			content.WriteF32Le(20, x); // body@24
			content.WriteF32Le(25, y); // body@29
			content.WriteF32Le(30, z); // body@34
			content.WriteU32Be(36, (uint)message.Length); // body@40: the message's own length prefix
			message.CopyTo(content, 40); // body@44
			return Packet(content);
		}
	}
}
