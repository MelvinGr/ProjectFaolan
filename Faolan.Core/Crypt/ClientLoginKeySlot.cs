using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Faolan.Core.Crypt
{
	/// <summary>
	///     The login server's DH public key as the client exe embeds it, and the edit that replaces it, so a server that
	///     holds the matching private key can decrypt the client's login block and check its password
	///     (docs/protocol/01-crypto.md).
	/// </summary>
	/// <remarks>
	///     <para>
	///         The slot is found by shape, never by the value retail ships: searching for retail's key would let an exe be
	///         patched once only, while rotating the server key needs a second patch.
	///     </para>
	///     <para>
	///         The shape is exact and read off the file: a NUL-delimited run of exactly
	///         <see cref="ClientLoginEncryption.PublicHexLength" /> ASCII hex characters. AgeOfConan.exe and
	///         AgeOfConanDX10.exe each hold precisely two such runs, the public key at <c>0x01bf6c18</c> and the DH prime
	///         <c>0x108</c> bytes after it, so "the 256-hex string that is not the prime" names the key slot whatever
	///         value is in it. The prime has the same width and alphabet, and overwriting it would break the handshake for
	///         every client, so it is excluded.
	///     </para>
	/// </remarks>
	public static class ClientLoginKeySlot
	{
		public enum WriteResult
		{
			/// <summary>The slot held some other key and was rewritten.</summary>
			Written,

			/// <summary>The key was already in place.</summary>
			AlreadyThere,

			/// <summary>The bytes hold no key slot: not a client exe, or an incompatible one.</summary>
			NoSlot
		}

		/// <summary>Writes <paramref name="publicKeyHex" /> into every key slot of the exe image <paramref name="exe" />.</summary>
		public static WriteResult Write(byte[] exe, ReadOnlySpan<byte> publicKeyHex)
		{
			var slots = Slots(exe);
			if (slots.Count == 0)
				return WriteResult.NoSlot;

			var key = publicKeyHex.ToArray();
			if (slots.All(at => exe.AsSpan(at, key.Length).SequenceEqual(key)))
				return WriteResult.AlreadyThere;

			foreach (var at in slots)
				key.CopyTo(exe, at);

			return WriteResult.Written;
		}

		/// <summary>
		///     Every offset holding a DH public key: a maximal run of exactly
		///     <see cref="ClientLoginEncryption.PublicHexLength" /> ASCII hex characters, NUL on both sides, that is not the
		///     prime.
		/// </summary>
		public static List<int> Slots(byte[] exe)
		{
			var slots = new List<int>();
			var prime = Encoding.ASCII.GetBytes(ClientLoginEncryption.PrimeHex);
			for (var i = 0; i < exe.Length; i++)
			{
				if (!IsHex(exe[i]))
					continue;

				var start = i;
				while (i < exe.Length && IsHex(exe[i]))
					i++;

				if (i - start != ClientLoginEncryption.PublicHexLength || start == 0 || exe[start - 1] != 0 || i >= exe.Length || exe[i] != 0)
					continue;

				if (!exe.AsSpan(start, prime.Length).SequenceEqual(prime))
					slots.Add(start);
			}

			return slots;
		}

		private static bool IsHex(byte b)
		{
			return b is >= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F';
		}
	}
}
