using System;
using System.Collections.Generic;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Text;
using Faolan.Core.Network.Constants;

namespace Faolan.Core.Network.Codecs.Dialogue
{
	/// <summary>
	///     <c>KnubotStartTradeIIR</c> - opens the NPC trade window a quest hand-in goes through.
	/// </summary>
	/// <remarks>
	///     <para>
	///         <c>ReadSubClass</c> (FUN_009a63a0) runs the Knubot base prefix (a u16 streaming version and the NPC's entity
	///         ref, as in <see cref="KnubotFinishTradeCodec" />), then <c>[u64][u32 count]</c>, one
	///         <see cref="KnubotTradeItem" /> per hand-over and a closing u16-length string: the window's
	///         <c>remoteformat</c> text.
	///     </para>
	///     <para>
	///         Every retail delivery hand-in sends one, right after the NPC's "hand it over" line: Turach's stone bricks,
	///         Tina's note, the Blacksmith's stall items. The three captures that carry them hold 20 windows, all
	///         parsed to the end of the body by this grammar: a level 1-10 barbarian capture (frames 30830, 32534, 40349,
	///         46689, 51634, 76176 and 89005) and two bear shaman captures (frames 7797 to 159761, and frame 4602).
	///     </para>
	/// </remarks>
	public static class KnubotStartTradeCodec
	{
		public const uint Opcode = (uint)IirTypes.KnubotStartTradeIIR;

		// Canonical: the only method here that writes bytes.
		public static byte[] Build(KnubotStartTradeIIR value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static KnubotStartTradeIIR Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(KnubotStartTradeCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static KnubotStartTradeIIR Read(ref SpanReader r)
		{
			r.ExpectU32Be(Opcode, "KnubotStartTradeIIR subop");
			r.ExpectU32Be(EntityClass.Character, "entity class");
			var handle = r.ReadU32Be();
			var env = r.ReadU8();
			var version = r.ReadU16Be();
			var targetClass = r.ReadU32Be();
			var targetInstance = r.ReadU32Be();
			var trailer64 = r.ReadU64Be();
			var count = r.ReadU32Be();
			var items = new List<KnubotTradeItem>((int)Math.Min(count, 64));
			for (var i = 0u; i < count; i++)
				items.Add(new KnubotTradeItem(r.ReadStringU16Length(), r.ReadU8(), r.ReadU32Be(), r.ReadU32Be(), r.ReadU32Be(), r.ReadU32Be()));

			return new KnubotStartTradeIIR(handle, env, version, targetClass, targetInstance, trailer64, items, r.ReadBytesU16Length().ToArray());
		}

		internal static void Write(FaolanStream s, KnubotStartTradeIIR v)
		{
			s
				.WriteUInt32(Opcode)
				.WriteUInt32(EntityClass.Character)
				.WriteUInt32(v.Handle)
				.WriteByte(v.Env)
				.WriteUInt16(v.Version)
				.WriteUInt32(v.TargetClass)
				.WriteUInt32(v.TargetInstance)
				.WriteUInt64(v.Trailer64)
				.WriteUInt32((uint)v.Items.Count);
			foreach (var item in v.Items)
				s
					.WriteString(item.Name)
					.WriteByte(item.Flag)
					.WriteUInt32(item.Count)
					.WriteUInt32(item.Container)
					.WriteUInt32(item.Owner)
					.WriteUInt32(item.Slot);
			s.WriteArrayUInt16Length(v.Text);
		}
	}

	/// <summary>The KnubotStartTradeIIR body.</summary>
	/// <param name="Handle">The player the window opens for.</param>
	/// <param name="Version">The Knubot base prefix's streaming version, 1 on every capture.</param>
	/// <param name="TargetClass">The NPC's entity class.</param>
	/// <param name="TargetInstance">The NPC's live handle.</param>
	/// <param name="Trailer64">
	///     0 on every captured window that lists items, which is every hand-in. The windows that list none carry a
	///     non-zero value here (7500, 50000, 70000 and 120000 in the shared corpus); not decoded.
	/// </param>
	/// <param name="Text">The window's <c>remoteformat</c> text, Latin1.</param>
	public sealed record KnubotStartTradeIIR(uint Handle, byte Env, ushort Version, uint TargetClass, uint TargetInstance, ulong Trailer64,
		IReadOnlyList<KnubotTradeItem> Items, byte[] Text);

	/// <summary>One thing the NPC asks for in the trade window.</summary>
	/// <param name="Name">
	///     The goal's 4-character ACGHash name for the item (<c>QuestGoalDefinition.Extra2</c> under the 70099 marker): XE7W
	///     for Turach's stone bricks, 3VWC for Tina's note.
	/// </param>
	/// <param name="Flag">0 on every capture.</param>
	/// <param name="Count">How many the goal wants: 3 bricks for Turach.</param>
	/// <param name="Container">The container that holds the item: the quest bag, 0x71, on every capture.</param>
	/// <param name="Owner">The player's character id.</param>
	/// <param name="Slot">The item's slot in <paramref name="Container" />.</param>
	public sealed record KnubotTradeItem(string Name, byte Flag, uint Count, uint Container, uint Owner, uint Slot);

	/// <summary>The trade window's text, as a value factory for <see cref="KnubotStartTradeIIR.Text" />.</summary>
	public static class KnubotTradeWindows
	{
		/// <summary>
		///     The window's text for a hand-in that follows <paramref name="line" />: the line's own parameter block under
		///     the trade window's fixed root (id -1 in category 50003, <c>nc_trade.tradename</c>, with knubot 0 and no
		///     antitag). The same root on all 20 captured windows.
		/// </summary>
		public static RemoteFormatScreen Title(RemoteFormatScreen line)
		{
			ArgumentNullException.ThrowIfNull(line);
			return line with
			{
				Id = "-1",
				Category = "50003",
				Key = "inrR.^^m&#39;N0PCFbR)DYZ",
				Knubot = "0",
				Antitag = null
			};
		}
	}
}
