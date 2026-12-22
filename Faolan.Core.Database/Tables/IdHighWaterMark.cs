using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     The highest id ever issued from one code-allocated id space, so an id freed by a delete is never handed out
	///     again.
	/// </summary>
	/// <remarks>
	///     A character id is more than a database key: the client keys its own local state on it (the per-character UI
	///     folder <c>Prefs/&lt;account&gt;/Char&lt;id&gt;</c>, its cached settings checksum). Allocating "highest live id
	///     + 1" re-issues the id of a deleted newest character, and the new character then inherits that folder: the
	///     old character's window layout, which the client re-uploads under the new id at every logout. A layout from a
	///     different character broke the character-select list on returning from the world. Retail never re-issues a
	///     character id. Deployment state, so it is excluded from the seed (<c>SqlSeedWriter</c>).
	/// </remarks>
	[PrimaryKey(nameof(Name))]
	public class IdHighWaterMark
	{
		/// <summary>The id space, such as <see cref="Characters" />.</summary>
		public string Name { get; set; } = "";

		/// <summary>The highest id ever issued in the space.</summary>
		public uint LastIssued { get; set; }

		/// <summary>The character id space (<c>Characters.Id</c>).</summary>
		public const string Characters = "Characters";
	}
}
