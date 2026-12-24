using System;
using System.Collections.Generic;
using Faolan.Core;
using Faolan.Core.Extensions;

namespace Faolan.Core.Network.Codecs.Combat
{
	/// <summary>
	///     The result block that closes an attack ack's tail (Combat:Melee / :Ranged / :Unarmed), a sub-record of
	///     <see cref="BehaviorControlCenterCodec" />'s opaque tail:
	///     <code>
	///     [u32 targetCount][targetCount x (u32 class, u32 handle)]   the swing's secondary victims
	///     [8 or 9 x u32]                                             the middle words; word 1 selects the count
	///     [u32 resultCount][resultCount x 41-byte result]            the selected target first, then each secondary
	///     [Combat:Ranged only: u8 0x00]
	///     </code>
	///     A result is <c>[u32 class][u32 handle][u32 lead][u8 marker][u32 resultType][u32 outcome][u32 k1][u32 damage]
	///     [u32 k2][u32 trailer0][u32 trailer1]</c>.
	/// </summary>
	/// <remarks>
	///     The layout and the middle's selector (1 gives eight words; 2 through 10 give nine) are decoded in
	///     docs/re/behaviorcontrolcenter-grammar.md; each middle word's Command slot is on <see cref="BehaviorAcks" />.
	///     The block itself does not say whether it is a ranged one: a single trailing byte after the results is read as
	///     the ranged terminator.
	/// </remarks>
	public static class AttackResultBlockCodec
	{
		/// <summary>
		///     The highest middle selector the nine-word form is seen with. Retail's melee acks carry selectors 2 to 8 and
		///     10, and every one of the 11,756 across the corpus is followed, after nine words, by a result count and a
		///     result that opens with the character class.
		/// </summary>
		public const uint MaxNineWordSelector = 10;

		public static byte[] Build(AttackResultBlock value)
		{
			ArgumentNullException.ThrowIfNull(value);

			using var s = new FaolanStream();
			s.WriteUInt32(value.Targets.Count);
			foreach (var target in value.Targets)
				s.WriteUInt32(target.Class).WriteUInt32(target.Handle);

			foreach (var word in value.Middle)
				s.WriteUInt32(word);

			s.WriteUInt32(value.Results.Count);
			foreach (var r in value.Results)
			{
				s
					.WriteUInt32(r.VictimClass)
					.WriteUInt32(r.VictimHandle)
					.WriteUInt32(r.Lead)
					.WriteByte(r.Marker)
					.WriteUInt32(r.ResultType)
					.WriteUInt32(r.Outcome)
					.WriteUInt32(r.K1)
					.WriteUInt32(r.Damage)
					.WriteUInt32(r.K2)
					.WriteUInt32(r.Trailer0)
					.WriteUInt32(r.Trailer1);
			}

			if (value.Ranged)
				s.WriteByte(0x00);

			return s.ToArray();
		}

		public static AttackResultBlock Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(AttackResultBlockCodec));

			var targetCount = r.ReadU32Be();
			if (targetCount > (uint)r.Remaining / 8)
				throw CodecParseException.Unexpected(nameof(AttackResultBlockCodec), r.Position - 4, "a target count the body can hold", targetCount.ToString());

			var targets = new List<AttackTarget>((int)targetCount);
			for (var i = 0; i < targetCount; i++)
				targets.Add(new AttackTarget(r.ReadU32Be(), r.ReadU32Be()));

			var first = r.ReadU32Be();
			var selector = r.ReadU32Be();
			var middleCount = selector switch
			{
				1 => 8,
				>= 2 and <= MaxNineWordSelector => 9,
				_ => throw CodecParseException.Unexpected(nameof(AttackResultBlockCodec), r.Position - 4, $"a middle selector of 1 to {MaxNineWordSelector}", selector.ToString())
			};

			var middle = new uint[middleCount];
			middle[0] = first;
			middle[1] = selector;
			for (var i = 2; i < middleCount; i++)
				middle[i] = r.ReadU32Be();

			var resultCount = r.ReadU32Be();
			if (resultCount > (uint)r.Remaining / 41)
				throw CodecParseException.Unexpected(nameof(AttackResultBlockCodec), r.Position - 4, "a result count the body can hold", resultCount.ToString());

			var results = new List<BehaviorAcks.HitResult>((int)resultCount);
			for (var i = 0; i < resultCount; i++)
			{
				var victimClass = r.ReadU32Be();
				var handle = r.ReadU32Be();
				var lead = r.ReadU32Be();
				var marker = r.ReadU8();
				var resultType = r.ReadU32Be();
				var outcome = r.ReadU32Be();
				var k1 = r.ReadU32Be();
				var damage = r.ReadU32Be();
				var k2 = r.ReadU32Be();
				var trailer0 = r.ReadU32Be();
				var trailer1 = r.ReadU32Be();
				results.Add(new BehaviorAcks.HitResult(handle, damage, resultType, k1, k2, lead, outcome, victimClass, marker, trailer0, trailer1));
			}

			var ranged = false;
			if (r.Remaining == 1)
			{
				r.ExpectU8(0x00, "ranged terminator");
				ranged = true;
			}

			r.EnsureAtEnd();
			return new AttackResultBlock(targets, middle, results, ranged);
		}
	}

	/// <summary>One entry of an attack's target list: a secondary victim, by class and handle.</summary>
	public readonly record struct AttackTarget(uint Class, uint Handle);

	/// <summary>An attack ack's result block; see <see cref="AttackResultBlockCodec" />.</summary>
	/// <param name="Targets">The swing's secondary victims, in the order their results follow the primary's.</param>
	/// <param name="Middle">The eight or nine middle words, selector included.</param>
	/// <param name="Results">One per entity affected: the selected target first.</param>
	/// <param name="Ranged">Whether the block closes with Combat:Ranged's trailing zero byte.</param>
	public sealed record AttackResultBlock(IReadOnlyList<AttackTarget> Targets, IReadOnlyList<uint> Middle, IReadOnlyList<BehaviorAcks.HitResult> Results, bool Ranged);
}
