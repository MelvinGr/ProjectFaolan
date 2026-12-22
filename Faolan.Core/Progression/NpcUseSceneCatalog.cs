using System.Collections.Immutable;
using System.Linq;

namespace Faolan.Core.Progression
{
	/// <summary>
	///     The NPCs whose use plays a client scene instead of opening a dialogue: retail answers the use with a client
	///     script group on the player and a <c>ScriptMessage</c> that cues it, every time.
	/// </summary>
	public static class NpcUseSceneCatalog
	{
		/// <summary>Every NPC we hold measured data for.</summary>
		public static readonly ImmutableArray<NpcUseScene> Scenes =
		[
			// Nephtammon, the preacher on Old Tarantia's square (2000): each use answers with script group 987809
			// (tarantiarespondingcrowd_client) and "PreacherCrowdInit", in the use's own frame, and opens no dialogue - his
			// crowd answers him. A level 30 capture, eight uses at frames 19068-19217.
			new("Nephtammon's crowd", 12449, 987809, "PreacherCrowdInit")
		];

		/// <summary>The scene using an NPC of <paramref name="npcTemplateId" /> plays, or null.</summary>
		public static NpcUseScene? For(uint npcTemplateId) => Scenes.FirstOrDefault(s => s.NpcTemplateId == npcTemplateId);
	}

	/// <summary>One NPC's use scene.</summary>
	/// <param name="Name">For logs.</param>
	/// <param name="NpcTemplateId">The NPC whose use plays it.</param>
	/// <param name="ScriptGroupId">The client script group started on the player.</param>
	/// <param name="Message">The <c>ScriptMessage</c> that cues it.</param>
	public sealed record NpcUseScene(string Name, uint NpcTemplateId, uint ScriptGroupId, string Message);
}
