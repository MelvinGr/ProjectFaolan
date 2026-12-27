using System.Linq;
using Faolan.Core;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// Locks the typed pre-IIR scaffold codec against real NPC capture bodies. The scaffold is the "last un-lifted
	// part" of the from-DB NPC spawn: the fixed read sequence between the transform and the embedded
	// CoreCharacterIIR (u8 version + 6 u8 + 53 u32 + a count==0 sublist, docs/re/fa015807-spawn-reader.md). These
	// are the byte-exact round-trip gates - decoding a captured scaffold and re-encoding it reproduces the bytes, so
	// the from-DB path owns the grammar in code instead of slicing the blob.
	public class SpawnPreIirTests
	{
		// The scaffold's slot -> stat ID key, recovered from SimpleCharFullUpdateIIR_t::Apply. Two things a
		// hand-transcribed Ghidra table gets wrong quietly, so both are gated: it must stay parallel to the struct-
		// offset table it is read against, and it must not name the same stat twice - a duplicate means a row was
		// copied down when the offsets diverged, which is exactly the transcription slip that would otherwise sit
		// there naming the wrong slot forever.
		[Fact]
		public void TheStatKeyIsParallelToTheStructOffsetsAndNamesEachStatOnce()
		{
			Assert.Equal(SpawnPreIir.WordCount, SpawnPreIir.WordStructOffsets.Length);
			Assert.Equal(SpawnPreIir.WordCount, SpawnPreIir.WordStatIds.Length);
			Assert.Equal(SpawnPreIir.FlagCount, SpawnPreIir.FlagStatIds.Length);

			var applied = SpawnPreIir.WordStatIds.Concat(SpawnPreIir.FlagStatIds).Where(id => id != 0).ToList();
			Assert.Equal(applied.Count, applied.Distinct().Count());
		}

		// The slots the key can be checked against a second, independent source. The LDB stat-name table
		// (docs/re/ldb-stat-names.md, recovered from the client's own strings rather than from this apply function)
		// names 0x01F Archetype, 0x043 Class and 0x12E Prestige Class - and the flag whose
		// index was identified as the class byte from the in-client character sheet lands on exactly 0x043. If the
		// transcribed mapping were off by a row, these are what break first.
		[Fact]
		public void TheNamedSlotsAgreeWithTheLdbStatTable()
		{
			Assert.Equal(0x01Fu, SpawnPreIir.FlagStatIds[SpawnPreIir.ArchetypeFlagIndex]);
			Assert.Equal(0x043u, SpawnPreIir.FlagStatIds[SpawnPreIir.ClassFlagIndex]);
			Assert.Equal(0x12Eu, SpawnPreIir.FlagStatIds[SpawnPreIir.PrestigeClassFlagIndex]);
		}

		// The apply addresses the object 0x1C below the reader, so a word is matched to its stat through that shift.
		// These are the slots the captures pin without it. Words 17, 18 and 38 are the only ones retail writes on an NPC
		// spawn, and the apply sets exactly three stats outside its character guard. Word 19 is 15.0f in every captured
		// player frame, and only 0x546 and 0x545 go through the float setter. The career words equal the same
		// character's own login snapshot in every captured session that carries both.
		[Theory]
		[InlineData(17, CharacterStatId.ShieldAllocation)]
		[InlineData(18, CharacterStatId.SoulFragments)]
		[InlineData(38, CharacterStatId.DifficultyOverride)]
		[InlineData(SpawnPreIir.ConstantWordIndex, CharacterStatId.ResurrectionTimePvP)]
		[InlineData(20, CharacterStatId.ResurrectionTime)]
		[InlineData(SpawnPreIir.VanityShownMaskWordIndex, CharacterStatId.VanityArmorFilter)]
		[InlineData(7, CharacterStatId.AnnihilationWins)]
		[InlineData(8, CharacterStatId.AnnihilationLosses)]
		[InlineData(9, CharacterStatId.CaptureSkullWins)]
		[InlineData(10, CharacterStatId.CaptureSkullLosses)]
		[InlineData(16, CharacterStatId.MinigamesAbandoned)]
		[InlineData(26, CharacterStatId.Fatalities)]
		[InlineData(27, CharacterStatId.PvPFatalitiesSeasonal)]
		public void TheCapturePinnedWordsNameTheirStats(int word, CharacterStatId stat)
		{
			Assert.Equal((uint)stat, SpawnPreIir.WordStatIds[word]);
		}

		// Every word is applied as a stat; a zero would be a slot the shift failed to resolve.
		[Fact]
		public void EveryWordIsAStat()
		{
			Assert.DoesNotContain(0u, SpawnPreIir.WordStatIds);
		}

		// The from-scratch fresh-spawn scaffold, built from nothing (no captured Data, no DB columns, no session
		// re-addressing), reproduces a real captured minimal NPC byte-for-byte. SpawnNpcMinimalPanther is
		// Kier-Dheed's Panther: its pre-IIR has all 53 words 0 except the category word (0x6f) and all flags 0.
		[Fact]
		public void Minimal_MatchesCapturedMinimalNpc()
		{
			Assert.True(SpawnBodyReader.TryParse(Golden.Bytes("SpawnNpcMinimalPanther"), out var spawn));

			Assert.Equal(Rebuild(SpawnPreIirs.Minimal()), Rebuild(spawn.PreIir));
		}

		[Theory, InlineData("SpawnNpcCrocodile"), InlineData("SpawnNpcCasilda")]
		public void HasTheDecodedShape(string golden)
		{
			Assert.True(SpawnBodyReader.TryParse(Golden.Bytes(golden), out var spawn));

			Assert.Equal(SpawnPreIir.ExpectedVersion, spawn.PreIir.Version);
			Assert.Equal(SpawnPreIir.WordCount, spawn.PreIir.Words.Length);
			Assert.Equal(SpawnPreIir.FlagCount, spawn.PreIir.Flags.Length);
			// The sublist is empty on these two: the four bytes 00 00 03 F1 are ForCount(0), not a constant "count==0
			// framing word", and six captured spawns carry an entry in it (SpawnPreIirSublistTests).
			Assert.Empty(spawn.PreIir.Sublist);
			Assert.Equal(SpawnPreIir.FixedLength, spawn.PreIir.ByteCount);
		}

		// The pre-IIR scaffold can carry the NPC's RDB script-binding diagnostic string (the script-bound PvP
		// festival NPCs in the login capture do, docs/re/fa015807-spawn-reader.md), but Crocodile and Casilda - both
		// confirmed to render in-client - carry no script string: their 53 scaffold words are scalars / floats /
		// session-volatile handles, not text, so DecodeScriptText recovers nothing. This is the evidence that an
		// empty script buffer is a valid, rendering form.
		[Theory, InlineData("SpawnNpcCrocodile"), InlineData("SpawnNpcCasilda")]
		public void ScriptText_IsEmptyForBeachNpcs(string golden)
		{
			Assert.True(SpawnBodyReader.TryParse(Golden.Bytes(golden), out var spawn));

			Assert.Equal("", spawn.PreIir.DecodeScriptText());
		}

		// The scaffold composes into a spawn record rather than standing alone, so its bytes are reached through the
		// composition pair rather than a Build of its own.
		private static byte[] Rebuild(SpawnPreIir frame)
		{
			using var s = new FaolanStream();
			SpawnPreIirCodec.Write(s, frame);
			return s.ToArray();
		}
	}
}
