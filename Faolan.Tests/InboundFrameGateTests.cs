using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Faolan.Core.Constants;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Constants;
using Faolan.Core.Network.Logging;
using Faolan.Core.Network.Protocol;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static Faolan.Core.Constants.RpcInterfaces;

namespace Faolan.Tests
{
	// The inbound gates in gonan's order - checksum, body length, rate - on the Conan receive path.
	public class InboundFrameGateTests
	{
		private static readonly Dictionary<string, int> ParameterWidths = new Dictionary<string, int>(StringComparer.Ordinal)
		{
			["ID32"] = 8, ["uint64"] = 8, ["int"] = 4, ["uint"] = 4, ["uint32"] = 4, ["unsigned int"] = 4, ["float"] = 4,
			["ID32::InstanceType"] = 4, ["bool"] = 1
		};

		// The table is the client's signatures summed, not something to edit by hand: recompute it from the signature
		// file and require the same set, so a method added or renamed in Opcodes.cs cannot leave a stale bound behind.
		[Fact]
		public void ExactLengths_AreTheClientSignatureWidths()
		{
			using var json = JsonDocument.Parse(File.ReadAllText(TestPaths.Repo("docs", "re", "aoc-client-rpc-methods.json")));
			var expected = new HashSet<(uint, uint, int)>();
			foreach (var name in new[] { "GameAgent", "GameCharAgent", "GameCharAgentProject", "CSPlayerAgent", "TradepostAgent" })
			{
				var iface = All.Single(i => i.Name == name);
				foreach (var method in json.RootElement.GetProperty(name).GetProperty("client_to_server").EnumerateArray())
				{
					var width = 0;
					foreach (var param in method.GetProperty("params").EnumerateArray())
					{
						var text = param.GetString()!.Replace("const ", "").Replace("&", "").Trim();
						var type = text[..text.LastIndexOf(' ')].Trim();
						if (!ParameterWidths.TryGetValue(type, out var w))
						{
							width = -1;
							break;
						}

						width += w;
					}

					if (width >= 0 && Enum.TryParse(iface.Methods, method.GetProperty("method").GetString(), out var member))
						expected.Add((iface.Type, Convert.ToUInt32(member), width));
				}
			}

			Assert.Equal(expected.OrderBy(e => e).ToList(), InboundBodyLengths.Entries().OrderBy(e => e).ToList());
		}

		[Fact]
		public void Accepts_OnlyTheExactLength_AndLeavesVariableMethodsAlone()
		{
			Assert.True(InboundBodyLengths.Accepts(Frame(GameCharAgentType, (uint)GameCharAgentMethods.BuyItem, 12)));
			Assert.False(InboundBodyLengths.Accepts(Frame(GameCharAgentType, (uint)GameCharAgentMethods.BuyItem, 11)));
			Assert.False(InboundBodyLengths.Accepts(Frame(GameCharAgentType, (uint)GameCharAgentMethods.BuyItem, 13)));
			Assert.True(InboundBodyLengths.Accepts(Frame(GameAgentType, (uint)GameAgentMethods.UpdateGameServerStats, 0)));
			Assert.False(InboundBodyLengths.Accepts(Frame(GameAgentType, (uint)GameAgentMethods.UpdateGameServerStats, 1)));
			Assert.True(InboundBodyLengths.Accepts(Frame(GameAgentType, (uint)GameAgentMethods.ChatVicinity, 300)));
			Assert.True(InboundBodyLengths.Accepts(Frame(GameAgentType, (uint)GameAgentMethods.PassBlob, 4000)));
		}

		[Fact]
		public void Crc_IsCheckedEverywhereButTheUniverseAgent()
		{
			var good = Frame(GameCharAgentType, (uint)GameCharAgentMethods.Ping, 4).Serialize();
			Assert.True(InboundFrameChecks.IsCrcAccepted(good, Rpc.Parse(good)));

			var bad = Corrupt(good);
			Assert.False(InboundFrameChecks.IsCrcAccepted(bad, Rpc.Parse(bad)));

			var login = Corrupt(Frame(UniverseAgentType, 0, 4).Serialize());
			Assert.True(InboundFrameChecks.IsCrcAccepted(login, Rpc.Parse(login)));
		}

		[Fact]
		public void Classify_KeysOnTheInterfaceMethodAndIirType()
		{
			Assert.Equal(InboundRateClass.Movement, InboundRateLimiter.Classify(Blob(IirTypes.CharDCMoveIIR)));
			Assert.Equal(InboundRateClass.Combat, InboundRateLimiter.Classify(Blob(IirTypes.LookAtIIR)));
			Assert.Equal(InboundRateClass.Economy, InboundRateLimiter.Classify(Blob(IirTypes.MoveInventoryItemIIR)));
			Assert.Equal(InboundRateClass.None, InboundRateLimiter.Classify(Blob(IirTypes.StatIIR)));
			Assert.Equal(InboundRateClass.Chat, InboundRateLimiter.Classify(Frame(GameAgentType, (uint)GameAgentMethods.ChatVicinity, 20)));
			Assert.Equal(InboundRateClass.Economy, InboundRateLimiter.Classify(Frame(GameCharAgentType, (uint)GameCharAgentMethods.SellItem, 20)));
			Assert.Equal(InboundRateClass.Economy, InboundRateLimiter.Classify(Frame(TradepostAgentType, (uint)TradepostAgentMethods.SendMail, 40)));
			// The same method index on another interface is another method.
			Assert.Equal(InboundRateClass.None, InboundRateLimiter.Classify(Frame(GameCharAgentProjectType, (uint)GameCharAgentMethods.SellItem, 20)));
			Assert.Equal(InboundRateClass.None, InboundRateLimiter.Classify(Frame(GameCharAgentProjectType, (uint)GameCharAgentProjectMethods.RequestAggroStatus, 16)));
		}

		[Fact]
		public void Bucket_SpendsTheBurst_RefillsAtItsRate_AndDisconnectsAfterFiveDropsInARow()
		{
			var clock = new Clock();
			var limiter = new InboundRateLimiter(clock);

			// Chat: 5 a second, a burst of 10.
			for (var i = 0; i < 10; i++)
				Assert.Equal(InboundVerdict.Admit, limiter.Admit(InboundRateClass.Chat));

			Assert.Equal(InboundVerdict.Drop, limiter.Admit(InboundRateClass.Chat));

			// A fifth of a second buys one token.
			clock.Advance(TimeSpan.FromMilliseconds(200));
			Assert.Equal(InboundVerdict.Admit, limiter.Admit(InboundRateClass.Chat));

			// An unlimited frame passes, and resets the run of drops.
			Assert.Equal(InboundVerdict.Drop, limiter.Admit(InboundRateClass.Chat));
			Assert.Equal(InboundVerdict.Admit, limiter.Admit(InboundRateClass.None));
			for (var i = 0; i < InboundRateLimiter.DisconnectAfterDrops - 1; i++)
				Assert.Equal(InboundVerdict.Drop, limiter.Admit(InboundRateClass.Chat));

			Assert.Equal(InboundVerdict.Disconnect, limiter.Admit(InboundRateClass.Chat));

			// The classes are separate buckets.
			Assert.Equal(InboundVerdict.Admit, limiter.Admit(InboundRateClass.Movement));
		}

		[Fact]
		public void Bucket_NeverHoldsMoreThanItsBurst()
		{
			var clock = new Clock();
			var limiter = new InboundRateLimiter(clock);
			clock.Advance(TimeSpan.FromHours(1));

			for (var i = 0; i < 20; i++)
				Assert.Equal(InboundVerdict.Admit, limiter.Admit(InboundRateClass.Economy));

			Assert.Equal(InboundVerdict.Drop, limiter.Admit(InboundRateClass.Economy));
		}

		// Through the socket: only frames that pass every gate reach the listener, and the rate gate disconnects.
		[Fact]
		public async Task ReceivePath_DispatchesOnlyFramesThatPassTheGates()
		{
			var received = new ConcurrentQueue<Rpc>();
			var (client, peer, listener) = await ConnectAsync(received, new InboundRateLimiter());
			using var _ = listener;
			using var __ = peer;
			client.Start();

			var ping = Frame(GameCharAgentType, (uint)GameCharAgentMethods.Ping, 4).Serialize();
			byte[][] frames =
			[
				Frame(GameCharAgentType, (uint)GameCharAgentMethods.Ping, 5).Serialize(), // wrong length
				Corrupt(ping), // bad checksum
				Corrupt(Frame(UniverseAgentType, 0, 4).Serialize()), // bad checksum, but to the UniverseAgent
				ping
			];
			foreach (var frame in frames)
				await peer.SendAsync(frame, TestContext.Current.CancellationToken);

			await WaitFor(() => received.Count >= 2);
			Assert.Equal([UniverseAgentType, GameCharAgentType], received.Select(r => r.Receiver.Type).ToArray());

			// Chat floods: ten pass, then five drops in a row close the connection.
			for (var i = 0; i < 15; i++)
				await peer.SendAsync(Frame(GameAgentType, (uint)GameAgentMethods.ChatVicinity, 20).Serialize(), TestContext.Current.CancellationToken);

			var buffer = new byte[16];
			var read = await peer.ReceiveAsync(buffer, TestContext.Current.CancellationToken);
			Assert.Equal(0, read);
			Assert.Equal(12, received.Count);
		}

		private static Rpc Frame(uint receiverType, uint method, int bodyLength)
		{
			return new Rpc(Endpoints.Endpoint(GameCharInterfaceType, 1), Endpoints.Endpoint(receiverType, 1), method, new byte[bodyLength]);
		}

		private static Rpc Blob(IirTypes type)
		{
			var body = new byte[16];
			body.AsSpan().WriteU32Be(4, (uint)type);
			return new Rpc(Endpoints.Endpoint(GameCharInterfaceType, 1), Endpoints.Endpoint(GameAgentType, 1), (uint)GameAgentMethods.PassBlob, body);
		}

		private static byte[] Corrupt(byte[] frame)
		{
			var copy = (byte[])frame.Clone();
			copy[4] ^= 0xFF;
			return copy;
		}

		private static async Task WaitFor(Func<bool> condition)
		{
			for (var i = 0; i < 200 && !condition(); i++)
				await Task.Delay(10, TestContext.Current.CancellationToken);

			Assert.True(condition());
		}

		private static async Task<(RpcNetworkClient client, Socket peer, TcpListener listener)> ConnectAsync(ConcurrentQueue<Rpc> received, InboundRateLimiter limiter)
		{
			var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			var peer = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
			await peer.ConnectAsync((IPEndPoint)listener.LocalEndpoint, TestContext.Current.CancellationToken);
			var accepted = await listener.AcceptSocketAsync(TestContext.Current.CancellationToken);

			var client = new RpcNetworkClient(accepted, NullLogger.Instance, new ConanPacketTracer(NullLogger.Instance, "Test", typeof(GameCharInterfaceMethods)))
			{
				RateLimiter = limiter,
				ReceivedRpc = (_, rpc) =>
				{
					received.Enqueue(rpc);
					return Task.CompletedTask;
				}
			};
			return (client, peer, listener);
		}

		private sealed class Clock : TimeProvider
		{
			private long _ticks;

			public override long TimestampFrequency => TimeSpan.TicksPerSecond;

			public override long GetTimestamp()
			{
				return _ticks;
			}

			public void Advance(TimeSpan by)
			{
				_ticks += by.Ticks;
			}
		}
	}
}
