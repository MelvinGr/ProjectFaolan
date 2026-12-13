using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Faolan.Core.Network;
using Faolan.Core.Network.Logging;
using Faolan.Core.Network.Packets.Conan;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// The GameServer's compressed download stream (Server:CompressGameStream): retail opens the server-to-client
	// direction with the 9-byte marker and then sends one continuous zlib stream, header 78 01. The client inflates it
	// as one stream, so what it reads must inflate to exactly the frames queued, in order, with nothing held back
	// once the queue runs empty.
	public class NetworkClientCompressionTests
	{
		[Fact]
		public async Task CompressedStream_OpensWithTheRetailMarkerAndZlibHeader_AndInflatesToTheFramesInOrder()
		{
			var (client, peer, listener) = await ConnectAsync();
			using var _ = listener;
			using var __ = peer;

			var expected = new List<byte>();
			for (byte i = 0; i < 200; i++)
			{
				byte[] frame = [0x00, i, 0x00, 0x02, i, (byte)(i ^ 0xFF)];
				await client.SendAsync(frame, TestContext.Current.CancellationToken);
				expected.AddRange(frame);
			}

			client.Start();
			await using var stream = new NetworkStream(peer, false);

			var head = new byte[11];
			await stream.ReadExactlyAsync(head, TestContext.Current.CancellationToken);
			Assert.Equal(ConanMessageFramer.OpenZlibStreamMarker.ToArray(), head[..9]);
			Assert.Equal(new byte[] { 0x78, 0x01 }, head[9..]);

			// The deflate body follows the zlib header; inflate it raw, as the client's decompressor does once armed.
			await using var inflater = new DeflateStream(stream, CompressionMode.Decompress);
			var inflated = new byte[expected.Count];
			await inflater.ReadExactlyAsync(inflated, TestContext.Current.CancellationToken);
			Assert.Equal(expected.ToArray(), inflated);

			// A frame sent once the queue has drained is flushed by itself, not held for the next burst.
			byte[] late = [0x00, 0x7F, 0x00, 0x01, 0x42];
			await client.SendAsync(late, TestContext.Current.CancellationToken);
			var lateInflated = new byte[late.Length];
			await inflater.ReadExactlyAsync(lateInflated, TestContext.Current.CancellationToken);
			Assert.Equal(late, lateInflated);

			client.Stop();
		}

		[Fact]
		public async Task CompressedStream_ShrinksARepetitiveBurst()
		{
			var (client, peer, listener) = await ConnectAsync();
			using var _ = listener;
			using var __ = peer;

			// A world-entry-like burst: many similar frames.
			var total = 0;
			for (var i = 0; i < 500; i++)
			{
				var frame = new byte[4 + 64];
				frame[1] = 0x10;
				frame[3] = 64;
				frame[4] = (byte)i;
				await client.SendAsync(frame, TestContext.Current.CancellationToken);
				total += frame.Length;
			}

			client.Start();
			await using var stream = new NetworkStream(peer, false);
			await stream.ReadExactlyAsync(new byte[9], TestContext.Current.CancellationToken);
			await using var counting = new CountingStream(stream);
			await using var inflater = new ZLibStream(counting, CompressionMode.Decompress);
			await inflater.ReadExactlyAsync(new byte[total], TestContext.Current.CancellationToken);

			Assert.True(counting.BytesRead < total / 4, $"{counting.BytesRead} compressed bytes for {total} raw");
			client.Stop();
		}

		private static async Task<(ChatNetworkClient client, Socket peer, TcpListener listener)> ConnectAsync()
		{
			var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			var peer = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
			await peer.ConnectAsync((IPEndPoint)listener.LocalEndpoint, TestContext.Current.CancellationToken);
			var accepted = await listener.AcceptSocketAsync(TestContext.Current.CancellationToken);

			// The compression lives in the shared NetworkClient send loop, so the simple chat client exercises it.
			var client = new ChatNetworkClient(accepted, NullLogger.Instance, new ChatPacketTracer(NullLogger.Instance))
			{
				CompressOutbound = true
			};
			return (client, peer, listener);
		}

		private sealed class CountingStream(System.IO.Stream inner) : System.IO.Stream
		{
			public long BytesRead { get; private set; }

			public override bool CanRead => true;
			public override bool CanSeek => false;
			public override bool CanWrite => false;
			public override long Length => throw new NotSupportedException();

			public override long Position
			{
				get => throw new NotSupportedException();
				set => throw new NotSupportedException();
			}

			public override int Read(byte[] buffer, int offset, int count)
			{
				var n = inner.Read(buffer, offset, count);
				BytesRead += n;
				return n;
			}

			public override async ValueTask<int> ReadAsync(Memory<byte> buffer, System.Threading.CancellationToken cancellationToken = default)
			{
				var n = await inner.ReadAsync(buffer, cancellationToken);
				BytesRead += n;
				return n;
			}

			public override void Flush()
			{
			}

			public override long Seek(long offset, System.IO.SeekOrigin origin) => throw new NotSupportedException();
			public override void SetLength(long value) => throw new NotSupportedException();
			public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
		}
	}
}
