using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Faolan.Core.Crypt;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Rdb;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Rdb
{
	/// <summary>
	///     Reads the <c>{gameactiononplayer|gameactiononnpc StartClientSideScryScript ScriptID N}</c> directives out of the
	///     dialogue text and stamps each one on the conversation node whose screen carries it
	///     (<see cref="ConversationNode.ClientScriptId" />).
	/// </summary>
	/// <remarks>
	///     The directive never reaches the server at runtime, for the same reason as <c>{teleportplayer}</c>
	///     (<see cref="RdbDialogueTeleportImporter" />): a screen carries only an LDB reference, and the text is in the
	///     client install. Turach's brick hand-in is the case that matters. Its line starts script 18263, which takes the
	///     beach slave's manacles off by raising <c>ShacklesOff</c>, and nothing else does.
	///     <para>
	///         Updates the nodes in place and deletes nothing. A node whose directive is gone from its text is cleared, so
	///         a re-run reflects the text as it stands.
	///     </para>
	/// </remarks>
	public static class RdbDialogueScriptImporter
	{
		private static readonly Regex Directive = new Regex(@"\{gameactionon(?<on>player|npc)\s+StartClientSideScryScript\s+ScriptID\s+(?<id>\d+)\s*\}",
			RegexOptions.IgnoreCase | RegexOptions.Compiled);

		public static async Task<Result> ImportAsync(DatabaseContext db, string rdbDir, string? cdnBase)
		{
			ArgumentNullException.ThrowIfNull(db);

			Dictionary<(uint Category, uint Id), byte[]> ciphertext;
			using (var rdb = new RdbReader(rdbDir, cdnBase))
			{
				ciphertext = LdbStringIndex.EnglishCiphertext(rdb);
			}

			var screens = await db
				.Set<ConversationScreen>().AsNoTracking()
				.Select(s => new { s.ConversationNodeId, s.Category, s.ScreenId, s.Key })
				.ToListAsync();

			var result = new Result { Screens = screens.Count };
			var found = new Dictionary<uint, (uint ScriptId, bool OnNpc)>();
			foreach (var screen in screens)
			{
				if (screen.Key.IsEmpty || !ciphertext.TryGetValue((screen.Category, screen.ScreenId), out var blob))
					continue;

				var text = LdbKey.Decrypt(blob, screen.Key);
				if (text == null)
				{
					result.Unreadable++;
					continue;
				}

				var match = Directive.Match(text);
				if (!match.Success)
					continue;

				result.Directives++;
				var directive = (uint.Parse(match.Groups["id"].Value, CultureInfo.InvariantCulture),
					string.Equals(match.Groups["on"].Value, "npc", StringComparison.OrdinalIgnoreCase));
				if (found.TryGetValue(screen.ConversationNodeId, out var already) && already != directive)
					result.Conflicting++; // two lines of one screen starting different scripts: kept the first, reported
				else
					found[screen.ConversationNodeId] = directive;
			}

			foreach (var node in await db.Set<ConversationNode>().ToListAsync())
			{
				(uint ScriptId, bool OnNpc)? want = found.TryGetValue(node.Id, out var d) ? d : null;
				if (node.ClientScriptId == want?.ScriptId && node.ClientScriptOnNpc == (want?.OnNpc ?? false))
					continue;

				node.ClientScriptId = want?.ScriptId;
				node.ClientScriptOnNpc = want?.OnNpc ?? false;
				if (want == null)
					result.Cleared++;
				else
					result.Stamped++;
			}

			await db.SaveChangesAsync();
			result.Nodes = found.Count;
			return result;
		}

		public sealed class Result
		{
			public int Screens { get; set; }
			public int Directives { get; set; }
			public int Nodes { get; set; }
			public int Stamped { get; set; }
			public int Cleared { get; set; }
			public int Conflicting { get; set; }
			public int Unreadable { get; set; }
		}
	}
}
