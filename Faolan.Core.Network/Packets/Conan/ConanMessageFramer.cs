using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Interfaces;

namespace Faolan.Core.Network.Packets.Conan
{
	public sealed class ConanMessageFramer : IMessageFramer
	{
		private const int CompressionMarkerLength = 9;

		// The u32 big-endian length prefix every frame opens with - not the Conan header, which is 12 bytes
		// ([u32 length][u32 crc32][u32 headerLen]) and is none of this class's business. The prefix counts everything
		// after itself, so a whole frame is this plus that count.
		private const int LengthPrefixSize = sizeof(uint);
		private const int MaxPacketSize = 16 * 1024 * 1024;

		// The control frame: a 9-byte ordinary [u32 length][u32 crc32][body] packet - length 0x80000005 (high bit marks
		// a control frame, low bits 5 = crc(4) + body(1)), then crc32(body), then a 1-byte flag body. The four bytes
		// before the flag are the standard CRC32 field, not a parameter (tools/capture/decode_compression_frame.py).
		// The flag says what the frame is:
		//   0 - opens a zlib stream in that direction (OpenZlibStreamMarker);
		//   1 - heartbeat request (HeartbeatRequest);
		//   2 - heartbeat reply (HeartbeatReply).
		//
		// Inbound, every control frame is skipped and parsing continues: the client never compresses, the client's
		// flag-2 frame answers our own heartbeat, and retail never answers the client's flag-1 frame (no
		// server-to-client flag 2 in the corpus). Dropping the rest of the recv buffer on this tag instead would
		// silently eat any packets TCP coalesced behind it.
		private const uint CompressionMarkerTag = 0x80000005u;

		/// <summary>
		///     The marker that opens a server-to-client zlib stream: <c>[80 00 00 05][crc32(00) = d2 02 ef 8d][00]</c>.
		/// </summary>
		/// <remarks>
		///     Retail's GameServer sends exactly these bytes as the first server-to-client bytes of the connection, then
		///     the zlib header <c>78 01</c> (<c>Bshamcap_priest-bearshaman_login_level10.pcapng</c>, TCP stream 7; 479 of
		///     the corpus's 484 stream openers carry <c>78 01</c>, and the other 5 <c>78 da</c>). Everything after it in
		///     that direction is one continuous zlib stream.
		/// </remarks>
		public static ReadOnlySpan<byte> OpenZlibStreamMarker => [0x80, 0x00, 0x00, 0x05, 0xD2, 0x02, 0xEF, 0x8D, 0x00];

		/// <summary>The heartbeat request control frame: <c>[80 00 00 05][crc32(01) = a5 05 df 1b][01]</c>.</summary>
		/// <remarks>
		///     Retail's servers send one every 66 s on every Conan connection, on a fixed timer that runs whether or not
		///     the connection is busy, and the client answers each at once with <see cref="HeartbeatReply" />. On the
		///     GameServer it travels inside the zlib stream. The client also sends this frame every 60 s on its own, and
		///     retail never answers that one.
		/// </remarks>
		public static ReadOnlySpan<byte> HeartbeatRequest => [0x80, 0x00, 0x00, 0x05, 0xA5, 0x05, 0xDF, 0x1B, 0x01];

		/// <summary>The heartbeat reply control frame: <c>[80 00 00 05][crc32(02) = 3c 0c 8e a1][02]</c>.</summary>
		/// <remarks>Only the client sends it, answering a <see cref="HeartbeatRequest" /> from the server.</remarks>
		public static ReadOnlySpan<byte> HeartbeatReply => [0x80, 0x00, 0x00, 0x05, 0x3C, 0x0C, 0x8E, 0xA1, 0x02];

		private readonly byte[] _lengthBuffer = new byte[LengthPrefixSize];

		// The frame currently being filled: [u32 length prefix][payload], allocated once when the length is known so a
		// completed packet is emitted with no extra copy. Null while the length prefix itself is being read.
		private byte[]? _frame;
		private int _lengthBytesRead;
		private int _markerSkipRemaining;
		private int _payloadBytesRead;

		public IReadOnlyList<byte[]> PushBytes(ReadOnlySpan<byte> bytes)
		{
			// Allocated only if this recv actually completes a frame - a big packet spans many recvs that complete none.
			List<byte[]>? packets = null;
			var offset = 0;

			while (offset < bytes.Length)
			{
				var bytesAvailable = bytes.Length - offset;

				// Consume any outstanding control-frame bytes first (the 9-byte frame can straddle recv
				// boundaries, so the remaining count is carried across pushes).
				if (_markerSkipRemaining > 0)
				{
					var skip = Math.Min(_markerSkipRemaining, bytesAvailable);
					offset += skip;
					_markerSkipRemaining -= skip;
					continue;
				}

				if (_frame != null)
				{
					// Read the payload straight into the frame, after its 4-byte length header.
					var payloadLength = _frame.Length - LengthPrefixSize;
					var bytesTransferred = Math.Min(payloadLength - _payloadBytesRead, bytesAvailable);

					bytes.Slice(offset, bytesTransferred).CopyTo(_frame.AsSpan(LengthPrefixSize + _payloadBytesRead));
					offset += bytesTransferred;
					_payloadBytesRead += bytesTransferred;

					if (_payloadBytesRead == payloadLength)
					{
						(packets ??= []).Add(_frame);
						_frame = null;
						_payloadBytesRead = 0;
					}

					continue;
				}

				// Accumulate the 4-byte big-endian length prefix (may straddle recv boundaries).
				var prefixTransferred = Math.Min(LengthPrefixSize - _lengthBytesRead, bytesAvailable);
				bytes.Slice(offset, prefixTransferred).CopyTo(_lengthBuffer.AsSpan(_lengthBytesRead));
				offset += prefixTransferred;
				_lengthBytesRead += prefixTransferred;

				if (_lengthBytesRead < LengthPrefixSize)
					continue;

				_lengthBytesRead = 0;
				var raw = BinaryPrimitives.ReadUInt32BigEndian(_lengthBuffer);

				// A control frame (compression marker or heartbeat): skip its remaining 5 bytes and keep parsing (see CompressionMarkerTag).
				// Handled BEFORE the length-range guard so it is never mistaken for a hostile length, and so any
				// packets coalesced behind it in the same recv still get framed.
				if (raw == CompressionMarkerTag)
				{
					_markerSkipRemaining = CompressionMarkerLength - LengthPrefixSize;
					continue;
				}

				// A length no legitimate frame can have. The stream is desynced at this point - whatever follows is
				// being read at the wrong offset - so the connection is finished, not just this recv: dropping the rest
				// of the buffer and carrying on would keep framing garbage off a cursor that is already lost. The
				// receive loop turns this into a logged disconnect.
				if (raw > MaxPacketSize)
					throw new InvalidDataException($"Frame length {raw} exceeds the {MaxPacketSize}-byte maximum; the stream is desynced.");

				if (raw == 0)
					continue;

				// Allocate the whole frame ([length][payload]) once and stamp the header, so the completed packet is
				// emitted directly with no per-packet copy.
				_frame = new byte[LengthPrefixSize + (int)raw];
				_frame.WriteU32Be(0, raw);
				_payloadBytesRead = 0;
			}

			return packets ?? [];
		}
	}
}
