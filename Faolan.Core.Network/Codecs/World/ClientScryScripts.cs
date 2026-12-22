using System;
using Faolan.Core.Extensions;

namespace Faolan.Core.Network.Codecs.World
{
	/// <summary>
	///     The GameAction that starts a client-side scry script: <c>e_Type_GC_GameAction_StartClientSideScryScript</c>,
	///     whose key list is <c>ScriptID</c> (key 39) alone. A value factory for <see cref="GameActionListCodec" />.
	/// </summary>
	/// <remarks>
	///     A dialogue line starts one with a <c>{gameactiononplayer StartClientSideScryScript ScriptID N}</c> directive,
	///     and retail sends it right after that line's AnswerList, as a one-element GameActionListIIR. The list's frame
	///     handle is the player for <c>gameactiononplayer</c> and the NPC for <c>gameactiononnpc</c>. The element is
	///     server-constructed: it carries a live instance counter and the constructor's 0x2f5 seed of 0.
	///     A level 1-10 barbarian capture: frame 30866 (Turach, ScriptID 18263 on the player) and frame 37542 (Tina, on the NPC).
	/// </remarks>
	public static class ClientScryScripts
	{
		/// <summary>e_Type_GC_GameAction_StartClientSideScryScript (53229).</summary>
		public const uint StartTypeId = 0xCFED;

		/// <summary>The action that starts <paramref name="scriptId" />, under the instance id <paramref name="instance" />.</summary>
		public static GameActionData Start(uint scriptId, uint instance)
		{
			return new GameActionData(StartTypeId, instance, 0, [scriptId]);
		}

		/// <summary>
		///     The <c>ScriptID</c> of a captured start action, read from its <see cref="GameActionListIIR.ActionTail" />: the
		///     0x2d6 and 0x2f2 words, the 0x2f5 seed, then the key list, whose only key is <c>ScriptID</c>. Retail's tail runs
		///     on past it (five zero bytes in both captured starts), which the key list does not account for, so the read stops
		///     at the key.
		/// </summary>
		public static uint ReadScriptId(in ReadOnlySpan<byte> actionTail)
		{
			var r = new SpanReader(actionTail, nameof(ClientScryScripts));
			r.ExpectU32Be(0, "fixed int 0x2d6");
			r.ExpectU32Be(1, "fixed int 0x2f2");
			r.ReadU32Be(); // the 0x2f5 seed
			return r.ReadU32Be();
		}
	}
}
