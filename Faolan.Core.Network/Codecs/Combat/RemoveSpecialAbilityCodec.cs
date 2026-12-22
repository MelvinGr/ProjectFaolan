using System;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Constants;
using Faolan.Core.Protobuf;

namespace Faolan.Core.Network.Codecs.Combat
{
	/// <summary>
	///     GameCharInterface.DispatchRemoveSpecialAbility - takes an ability back out of the client's ability list. The
	///     body is the <see cref="AddSpecialAbilityCodec" /> grant's body up to and including its two null identities,
	///     without the trailer pair and the announce byte: eighteen big-endian u32 fields,
	///     [slot][id][id][0][1][data0][key1..4][key1..4][nullIdentity][nullIdentity].
	/// </summary>
	/// <remarks>
	///     Retail sends it in two places: ahead of the re-grant when a later rank of a feat that already granted the
	///     ability is trained (Blitz on 120101-120104, Finishing Blow on 123701 + 123702), and after the untrain-all
	///     answer for each ability the untrained feats had granted. Six packets, all from one Barbarian
	///     (Captchabarb_rogue-barbarian_login_level15-17 frames 37899 and 85437, level17-18 frame 24344, level18-20 frame
	///     21755, level30-33 frame 110397, level22-23 frame 88475); docs/subsystems/feats.md cites each.
	/// </remarks>
	public static class RemoveSpecialAbilityCodec
	{
		public const uint Method = (uint)GameCharInterfaceMethods.DispatchRemoveSpecialAbility;

		/// <summary>Canonical build: the only method here that writes bytes.</summary>
		public static byte[] Build(RemoveSpecialAbility value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static byte[] Build(Ability ability)
		{
			return Build(new RemoveSpecialAbility(ability.Slot, ability.Id, ability.Data0, ability.Key));
		}

		public static RemoveSpecialAbility Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(RemoveSpecialAbilityCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static RemoveSpecialAbility Read(ref SpanReader r)
		{
			var slot = r.ReadU32Be();
			var id = r.ReadU32Be();
			r.ExpectU32Be(id, "the repeated ability id");
			r.ExpectU32Be(0, "constant 0");
			r.ExpectU32Be(1, "constant 1");
			var data0 = r.ReadU32Be();

			var key = ReadKey(ref r);
			var repeated = ReadKey(ref r);
			if (repeated.Key1 != key.Key1 || repeated.Key2 != key.Key2 || repeated.Key3 != key.Key3 || repeated.Key4 != key.Key4)
				throw CodecParseException.Unexpected(nameof(RemoveSpecialAbilityCodec), r.Position - 4 * sizeof(uint), "the ability key repeated", "a different quad");

			for (var i = 0; i < 2; i++)
			{
				r.ExpectU32Be(NullIdentity.High, "null identity (high)");
				r.ExpectU32Be(NullIdentity.Low, "null identity (low)");
			}

			return new RemoveSpecialAbility(slot, id, data0, key);
		}

		internal static void Write(FaolanStream s, RemoveSpecialAbility v)
		{
			s.WriteUInt32(v.Slot).WriteUInt32(v.Id).WriteUInt32(v.Id).WriteUInt32(0).WriteUInt32(1).WriteUInt32(v.Data0);
			for (var i = 0; i < 2; i++)
				s.WriteUInt32(v.Key.Key1).WriteUInt32(v.Key.Key2).WriteUInt32(v.Key.Key3).WriteUInt32(v.Key.Key4);

			for (var i = 0; i < 2; i++)
				s.WriteUInt32(NullIdentity.High).WriteUInt32(NullIdentity.Low);
		}

		private static ProtoDecryptionKey ReadKey(ref SpanReader r)
		{
			return new ProtoDecryptionKey
			{
				Key1 = r.ReadU32Be(),
				Key2 = r.ReadU32Be(),
				Key3 = r.ReadU32Be(),
				Key4 = r.ReadU32Be()
			};
		}
	}

	/// <summary>The DispatchRemoveSpecialAbility body.</summary>
	public sealed record RemoveSpecialAbility(uint Slot, uint Id, uint Data0, ProtoDecryptionKey Key);
}
