using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Database.Tables;

namespace Faolan.GameServer.Dialogue
{
	/// <summary>
	///     The captured stock-phrase lines, looked up by the speaker who asks for one.
	/// </summary>
	/// <remarks>
	///     A <c>{stock_N}</c> token is numbered within its speaker: the same token is a different line from Kalanthes on
	///     the beach and from Arias on the docks. A line is found by the speaker's NPC type first. Failing that, by a type
	///     of the same name: the create intro's Kalanthes and the one in the captures can be different types of one
	///     character (2703 and 2704), and a character's lines are its own whichever type carries it. A token no speaker of
	///     that name has captured resolves to nothing rather than to another character's line.
	/// </remarks>
	public sealed class StockPhraseBook
	{
		private readonly Dictionary<(uint Template, string Key), StockPhrase> _byType = [];
		private readonly Dictionary<(string Name, string Key), StockPhrase> _byName = [];

		public StockPhraseBook(IEnumerable<StockPhrase> phrases)
		{
			ArgumentNullException.ThrowIfNull(phrases);
			foreach (var phrase in phrases.OrderBy(p => p.NpcTemplateId))
			{
				_byType[(phrase.NpcTemplateId, phrase.Key)] = phrase;
				if (phrase.NpcTemplate?.Name is { } name)
					_byName.TryAdd((name, phrase.Key), phrase);
			}
		}

		/// <summary>The line <paramref name="key" /> as the speaker of type <paramref name="template" />, named
		///     <paramref name="name" />, says it, or null when no speaker of that type or name was captured saying it.</summary>
		public StockPhrase? Resolve(uint template, string? name, string key)
		{
			if (_byType.TryGetValue((template, key), out var phrase))
				return phrase;

			return name != null && _byName.TryGetValue((name, key), out phrase) ? phrase : null;
		}
	}
}
