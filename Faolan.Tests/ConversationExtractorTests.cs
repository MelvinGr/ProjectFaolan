using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;
using Xunit;

namespace Faolan.Tests
{
	// Locks the answer-index-tree conversation extraction: a conversation instance = TalkToNpc(f3=0) [greeting] then
	// server responses + the player's KnubotAnswer(idx) picks. The greeting's responses are the "" screen; the
	// responses after picking idx are the "idx" screen; the next pick extends the path ("idx>idx2"). A new greeting
	// (TalkToNpc f3=0) starts a fresh instance. Merge unions screens across instances by (NpcName, TypeId, AnswerPath).
	public class ConversationExtractorTests
	{
		[Fact]
		public void Extract_BuildsAnswerIndexPathTree()
		{
			var packets = new List<CapturedPacket>
			{
				Talk(42008, 1, 0, 0x9D42, 0x02000005), // greeting
				Response(0x2000, 0x045B0B0F), // OpenWindow
				Response(0x2000, 0xF164A4A5), // AnswerList -> "" screen
				Answer(0), // pick option 0
				Response(0x2000, 0x4A3D899A), // AppendText -> "0" screen
				Response(0x2000, 0xF164A4A5),
				Answer(1), // pick option 1
				Response(0x2000, 0xC4AF39EB) // CloseWindow -> "0>1" screen
			};

			var entries = ConversationExtractor.Extract(packets);

			var byPath = entries.ToDictionary(e => e.AnswerPath);
			Assert.Equal(3, byPath.Count);
			Assert.Equal(2, byPath[""].Packets.Count);
			Assert.Equal(2, byPath["0"].Packets.Count);
			Assert.Single(byPath["0>1"].Packets);
			Assert.Equal(42008u, byPath[""].TypeId);
			Assert.Equal(0x9D42u, byPath[""].CapturedNpcHandle);
		}

		// A quest is granted at the dialogue node where its full-update first appears after the player picked an option
		// (path != ""). A full-update at the greeting (path "") or a re-send of an already-seen quest is not a grant
		// (those are login restores / re-displays). This is how "talk to NPC -> accept -> quest in journal" is harvested.
		[Fact]
		public void Extract_HarvestsQuestGrantAtAcceptNode()
		{
			var packets = new List<CapturedPacket>
			{
				Spawn(0x9D42, "Casilda"),
				Talk(42008, 1, 0, 0x9D42, 0x02000005), // greeting
				Response(0x2000, 0xF164A4A5), // "" screen
				QuestFullUpdate(13479), // at the greeting -> not a grant (and remembered)
				Answer(0),
				Response(0x2000, 0x4A3D899A), // "0" screen
				Response(0x2000, 0xF164A4A5),
				QuestFullUpdate(13479), // already seen -> not a grant
				Answer(0),
				Response(0x2000, 0x4A3D899A), // "0>0" screen
				QuestFullUpdate(13480) // first appearance, after a pick -> grant on "0>0"
			};

			var byPath = ConversationExtractor.Extract(packets).ToDictionary(e => e.AnswerPath);

			Assert.Equal(0u, byPath[""].GrantQuestId);
			Assert.Equal(0u, byPath["0"].GrantQuestId);
			Assert.Equal(13480u, byPath["0>0"].GrantQuestId);
		}

		[Fact]
		public void Extract_NewGreetingStartsFreshInstance()
		{
			var packets = new List<CapturedPacket>
			{
				Talk(42008, 1, 0, 0x9D42, 0x02000005), // walk 1 greeting
				Response(0x2000, 0xF164A4A5),
				Answer(0),
				Response(0x2000, 0x4A3D899A), // walk 1: "0"
				Talk(42008, 2, 0, 0x9D42, 0x02000005), // walk 2 greeting (new instance, path resets)
				Response(0x2000, 0xF164A4A5),
				Answer(1),
				Response(0x2000, 0x4A3D899A) // walk 2: "1"
			};

			var entries = ConversationExtractor.Extract(packets);
			var paths = entries.Select(e => e.AnswerPath).OrderBy(p => p).ToList();

			Assert.Equal(["", "", "0", "1"], paths); // "" twice (one per greeting), "0" from walk 1, "1" from walk 2
		}

		[Fact]
		public void Extract_NonGreetingTalkDoesNotResetPath()
		{
			var packets = new List<CapturedPacket>
			{
				Talk(42008, 1, 0, 0x9D42, 0x02000005), // greeting
				Response(0x2000, 0xF164A4A5),
				Talk(42008, 1, 2, 0x9D42, 0x02000005), // f3!=0 re-request (retail answers it with nothing) - not a boundary
				Answer(0),
				Response(0x2000, 0x4A3D899A)
			};

			var entries = ConversationExtractor.Extract(packets);

			// Two screens ("" and "0"), not three - the f3=2 talk neither started a new instance nor split a screen.
			Assert.Equal(2, entries.Count);
			Assert.Contains(entries, e => e.AnswerPath == "");
			Assert.Contains(entries, e => e.AnswerPath == "0");
		}

		// A lossy capture can carry the player's picks ahead of the screens they answer. A pick with no answer list in
		// front of it is that signature, and every reply after it would be filed under the wrong pick, so the screens
		// already collected are kept and the rest of the instance is dropped.
		[Fact]
		public void Extract_APickAheadOfItsScreen_DropsTheRestOfTheInstance()
		{
			var packets = new List<CapturedPacket>
			{
				Talk(42008, 1, 0, 0x9D42, 0x02000005),
				Response(0x2000, AppendText),
				Response(0x2000, AnswerList), // "" screen
				Answer(0),
				Answer(0), // ahead of the "0" screen it answers
				Response(0x2000, AppendText),
				Response(0x2000, AnswerList),
				Response(0x2000, AppendText),
				Response(0x2000, AnswerList)
			};

			var entries = ConversationExtractor.Extract(packets);

			Assert.Equal([""], entries.Select(e => e.AnswerPath));
			Assert.Equal(2, entries[0].Packets.Count);
		}

		// A screen ends in its answer list. A line after it with no pick between them belongs to a pick the capture lost:
		// the screen is kept up to its answer list and the rest of the instance is dropped.
		[Fact]
		public void Extract_ALineAfterTheAnswerList_KeepsTheScreenAndDropsTheRest()
		{
			var packets = new List<CapturedPacket>
			{
				Talk(42008, 1, 0, 0x9D42, 0x02000005),
				Response(0x2000, OpenWindow),
				Response(0x2000, AppendText),
				Response(0x2000, AnswerList),
				Response(0x2000, OpenWindow), // a reply to a lost pick, re-opening the window
				Response(0x2000, AppendText),
				Response(0x2000, AnswerList),
				Answer(0),
				Response(0x2000, AppendText),
				Response(0x2000, AnswerList)
			};

			var entries = ConversationExtractor.Extract(packets);

			Assert.Equal([""], entries.Select(e => e.AnswerPath));
			Assert.Equal(3, entries[0].Packets.Count);
		}

		// Only the click (phase 3) opens a conversation. A double click's refused second click sends a phase-2 follow-up
		// with no server id, which is not a greeting and must not reset the instance after its screen arrived.
		[Fact]
		public void Extract_ARefusedClicksFollowUp_DoesNotResetTheGreeting()
		{
			var packets = new List<CapturedPacket>
			{
				Talk(42008, 1, 0, 0x9D42, 0x02000005),
				Talk(42008, 1, 0, 0x9D42, 0x02000005), // the double click
				Response(0x2000, OpenWindow),
				Response(0x2000, AppendText),
				Response(0x2000, AnswerList),
				Talk(42008, 1, 0, 0x9D42, 0x02000005, 0x0002), // the refused click's follow-up
				Answer(0),
				Response(0x2000, AppendText),
				Response(0x2000, AnswerList)
			};

			var byPath = ConversationExtractor.Extract(packets).ToDictionary(e => e.AnswerPath);

			Assert.Equal(["", "0"], byPath.Keys.Order());
			Assert.Equal(3, byPath[""].Packets.Count);
		}

		// A repeat click on the NPC whose window is up is refused and opens nothing; once the player closes the window,
		// a click on the same NPC is a new greeting again.
		[Fact]
		public void Extract_ARepeatClickOnAnOpenWindow_IsIgnoredUntilTheWindowCloses()
		{
			var packets = new List<CapturedPacket>
			{
				Talk(42008, 1, 0, 0x9D42, 0x02000005),
				Response(0x2000, OpenWindow),
				Response(0x2000, AnswerList),
				Talk(42008, 1, 0, 0x9D42, 0x02000005), // the window is up: refused
				Answer(0),
				Response(0x2000, AppendText),
				Response(0x2000, AnswerList),
				new(0, false, 0x2000, CloseWindow, Frame(new byte[8])), // the player closes it
				Talk(42008, 1, 0, 0x9D42, 0x02000005), // a new greeting
				Response(0x2000, OpenWindow),
				Response(0x2000, AnswerList)
			};

			var paths = ConversationExtractor.Extract(packets).Select(e => e.AnswerPath).Order();

			Assert.Equal(["", "", "0"], paths);
		}

		[Fact]
		public void Extract_ResolvesNpcNameFromSpawn()
		{
			var packets = new List<CapturedPacket>
			{
				Spawn(0x9D42, "Casilda"),
				Talk(42008, 5, 0, 0x9D42, 0x02000005),
				Response(0x2000, 0x4A3D899A)
			};

			var entries = ConversationExtractor.Extract(packets);

			Assert.Single(entries);
			Assert.Equal("Casilda", entries[0].NpcName);
		}

		// Branches captured across re-walks union by answer-path: walk 1 contributes "0>0", walk 2 contributes
		// "0>1". Merge keeps both (distinct paths) and dedupes same-path screens by the richer capture - the one with
		// more response packets, which is the whole of the merge rule now that the varint term is gone.
		[Fact]
		public void Merge_UnionsBranchesAndDedupesByPath()
		{
			var greetingA = new ConversationWalk(42008, "", 0x4DEE9, [[1]], "Kalanthes");
			var greetingB = new ConversationWalk(42008, "", 0x81906, [[1], [2]], "Kalanthes"); // richer
			var branch0 = new ConversationWalk(42008, "0>0", 0x4DEE9, [[1]], "Kalanthes");
			var branch1 = new ConversationWalk(42008, "0>1", 0x81906, [[1]], "Kalanthes");

			var merged = ConversationExtractor.Merge([greetingA, greetingB, branch0, branch1]);

			var byPath = merged.ToDictionary(e => e.AnswerPath);
			Assert.Equal(3, byPath.Count); // "", "0>0", "0>1"
			Assert.Equal(2, byPath[""].Packets.Count); // the richer greeting capture wins
			Assert.True(byPath.ContainsKey("0>0") && byPath.ContainsKey("0>1"));
		}

		// A client KnubotAnswer (0x4D7D9123) carrying the picked option index - the branch key. Built through the
		// codec: the pick is a full Knubot record (KnubotBase header then the index), and the extractor reads it as
		// one - hand-laid bytes whose only real content is a trailing u32 are not that record.
		private const uint OpenWindow = 0x045B0B0F, AppendText = 0x4A3D899A, AnswerList = 0xF164A4A5, CloseWindow = 0xC4AF39EB;

		private static CapturedPacket Answer(uint index)
		{
			var record = KnubotCodec.Build(new KnubotAnswerIIR(0x02000005, 0x9D42, 0, index));
			var body = new byte[4 + record.Length];
			body.WriteU32Be(0, (uint)record.Length);
			record.CopyTo(body, 4);
			return new CapturedPacket(0, false, 0x2000, 0x4D7D9123, Frame(body));
		}

		private static byte[] BuildInteractArgs(uint typeId, uint mode, uint field3, uint npc)
		{
			var b = new List<byte>();
			WriteField(b, 1, typeId);
			WriteField(b, 2, mode);
			WriteField(b, 3, field3);

			var sub = new List<byte>();
			WriteField(sub, 2, npc);
			b.Add((10 << 3) | 2);
			WriteVarint(b, (ulong)sub.Count);
			b.AddRange(sub);

			return b.ToArray();
		}

		private static byte[] Frame(byte[] body)
		{
			var full = new byte[12 + body.Length]; // [len4][crc4][headerLen4=0][body]
			body.CopyTo(full, 12);
			return full;
		}

		// A KnubotCloseChatWindow is the 0xC4AF39EB sub-op; a quest full-update is 0x63268258 with the quest id at
		// body offset 21 ([len4][subop4][ack4][player4][00000000][01][u32 questId]).
		private static CapturedPacket QuestFullUpdate(uint questId)
		{
			var body = new byte[25];
			body.WriteU32Be(0, (uint)body.Length);
			body.WriteU32Be(4, 0x63268258);
			body[20] = 0x01;
			body.WriteU32Be(21, questId);
			return new CapturedPacket(0, true, 0x2000, 0x63268258, Frame(body));
		}

		private static CapturedPacket Response(uint opcode, uint subOpcode)
		{
			return new CapturedPacket(0, true, opcode, subOpcode, Frame(new byte[8]));
		}

		// The name rides a real length-prefixed CoreCharacter message, serialized by the generated type.
		// `SpawnBodyReader.TryReadCharacterMessage` verifies the u32 length ahead of field 1 and re-decodes the message,
		// so a bare `0x0A <len> <name>` is not a spawn and the fixture has to carry the real thing.
		private static CapturedPacket Spawn(uint handle, string name)
		{
			var message = new ProtoCoreCharacterIIR
			{
				Name = name
			}.ToProtobuf();

			var body = new byte[20 + 4 + message.Length];
			body.WriteU32Be(0, (uint)body.Length);
			body.WriteU32Be(4, 0xFA015807);
			body.WriteU32Be(8, 0x0000C350);
			body.WriteU32Be(12, handle);
			body.WriteU32Be(20, (uint)message.Length); // the message's own length prefix
			message.CopyTo(body, 24);
			return new CapturedPacket(0, true, 0x2000, 0xFA015807, Frame(body));
		}

		private static CapturedPacket Talk(uint typeId, uint mode, uint field3, uint npc, uint instance, ushort phase = 0x0003)
		{
			var args = BuildInteractArgs(typeId, mode, field3, npc);

			var body = new byte[26 + args.Length];
			body.WriteU32Be(0, (uint)body.Length);
			body.WriteU32Be(4, 0x642CD3D6);
			body.WriteU32Be(8, 0x0000C350);
			body.WriteU32Be(12, instance);
			// The BCC phase. Retail never sends 0 - the corpus carries 2/3/4/5/7/0xA/0xB/0xC/0xE/0xF/0x10 and nothing
			// else, and the client's reader ends the record at the phase word for anything it does not list, so a zero
			// is a record with no command at all. A talk click is 3; its follow-up is 2.
			body.WriteU16Be(16, phase);
			body.WriteU32Be(18, 0x16);
			body.WriteU32Be(22, (uint)args.Length);
			args.CopyTo(body, 26);

			return new CapturedPacket(0, false, 0x2000, 0x642CD3D6, Frame(body));
		}

		private static void WriteField(List<byte> b, int field, uint value)
		{
			b.Add((byte)((field << 3) | 0));
			WriteVarint(b, value);
		}

		private static void WriteVarint(List<byte> b, ulong v)
		{
			do
			{
				var x = (byte)(v & 0x7f);
				v >>= 7;
				if (v != 0)
					x |= 0x80;
				b.Add(x);
			}
			while (v != 0);
		}
	}
}
