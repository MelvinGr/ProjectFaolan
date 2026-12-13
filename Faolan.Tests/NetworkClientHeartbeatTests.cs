using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Faolan.Core.Crypt;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Logging;
using Faolan.Core.Network.Packets.Conan;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// The transport heartbeat (Server:HeartbeatSeconds): retail's servers send the flag-01 control frame on a fixed
	// period and the client answers with flag 02; the client also sends its own flag 01, which retail never answers.
	public class NetworkClientHeartbeatTests
	{
		[Fact]
		public void HeartbeatFrames_CarryTheirFlagsCrc32InTheCrcField()
		{
			// The bytes are the retail ones; the crc field is crc32 of the one-byte body, as on every frame.
			foreach (var frame in new[] { ConanMessageFramer.HeartbeatRequest.ToArray(), ConanMessageFramer.HeartbeatReply.ToArray() })
			{
				Assert.Equal(0x80000005u, frame.ReadU32Be(0));
				Assert.Equal(Crc32.Calculate(frame.AsSpan(8, 1)), frame.ReadU32Be(4));
			}

			Assert.Equal(1, ConanMessageFramer.HeartbeatRequest[8]);
			Assert.Equal(2, ConanMessageFramer.HeartbeatReply[8]);
		}

		[Fact]
		public void Framer_StepsOverHeartbeatFrames_AndKeepsTheirNeighbours()
		{
			byte[] first = [0x00, 0x00, 0x00, 0x02, 0xAA, 0xBB];
			byte[] second = [0x00, 0x00, 0x00, 0x01, 0xCC];
			var bytes = ConanMessageFramer.HeartbeatReply.ToArray().Concat(first)
				.Concat(ConanMessageFramer.HeartbeatRequest.ToArray()).Concat(second).ToArray();

			// Pushed one byte at a time too, since a control frame can straddle recv boundaries.
			foreach (var chunk in new[] { bytes.Length, 1 })
			{
				var framer = new ConanMessageFramer();
				var frames = bytes.Chunk(chunk).SelectMany(c => framer.PushBytes(c)).ToList();
				Assert.Equal([first, second], frames);
			}
		}

		[Fact]
		public async Task Heartbeat_SendsTheRetailRequestFrameOnItsPeriod()
		{
			var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			using var peer = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
			await peer.ConnectAsync((IPEndPoint)listener.LocalEndpoint, TestContext.Current.CancellationToken);
			var accepted = await listener.AcceptSocketAsync(TestContext.Current.CancellationToken);
			listener.Stop();

			var client = new RpcNetworkClient(accepted, NullLogger.Instance, new ConanPacketTracer(NullLogger.Instance, "Test", typeof(UniverseInterfaceMethods)))
			{
				HeartbeatInterval = TimeSpan.FromMilliseconds(50)
			};
			client.Start();

			await using var stream = new NetworkStream(peer, false);
			var received = new byte[18];
			await stream.ReadExactlyAsync(received, TestContext.Current.CancellationToken);
			client.Stop();

			var request = ConanMessageFramer.HeartbeatRequest.ToArray();
			Assert.Equal(request.Concat(request).ToArray(), received);
		}
	}
}
