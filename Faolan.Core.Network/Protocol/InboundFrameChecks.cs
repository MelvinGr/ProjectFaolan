using static Faolan.Core.Constants.RpcInterfaces;

namespace Faolan.Core.Network.Protocol
{
	/// <summary>The checksum gate on a client-to-server frame.</summary>
	public static class InboundFrameChecks
	{
		/// <summary>
		///     Whether the frame's crc32 field is one to act on: it matches the frame (<see cref="Rpc.IsCrcValid" />),
		///     or the frame is to the UniverseAgent, which takes it unchecked.
		/// </summary>
		/// <remarks>
		///     Every client-to-server Conan frame across the retail corpus carries a valid crc32, about 1.4 million of
		///     them, except two: the first two UniverseAgent frames of one login, whose crc32 fields match no checksum
		///     of any part of the frame. Retail's UniverseAgent answered both, so it does not check, and neither does
		///     ours. The other mismatches the census turned up were not Conan frames (SMB traffic on a client port, and
		///     a stream misframed after a lost segment).
		/// </remarks>
		public static bool IsCrcAccepted(byte[] frame, in Rpc rpc)
		{
			return rpc.Receiver.Type == UniverseAgentType || Rpc.IsCrcValid(frame);
		}
	}
}
