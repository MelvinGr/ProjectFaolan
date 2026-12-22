using System;

namespace Faolan.Play
{
	/// <summary>A failure whose message is written for the player and shown to them as it is.</summary>
	internal sealed class PlayException(string message) : Exception(message);
}
