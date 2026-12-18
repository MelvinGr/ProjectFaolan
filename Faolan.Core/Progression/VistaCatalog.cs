using System.Collections.Immutable;

namespace Faolan.Core.Progression
{
	/// <summary>
	///     The achievement vista: a world object the player uses to play a client-side camera fly-through and be
	///     awarded an achievement tag.
	/// </summary>
	/// <remarks>
	///     The client names the mechanism itself - the object-action feedback carries
	///     <c>startobjectaction(7)|interaction(2)|GenericAchievementVista</c> - so retail has a whole content pattern
	///     for "interact with a viewpoint, watch the fly-through, get the achievement", and the achievement catalog is
	///     full of the places it applies (711 "Conan's Tarantia", 712 "Avenue of Roses", ...).
	///     <para>
	///         Across 17 captured vistas the scry script (<c>0x4C461A</c>), the scene buff (<c>0x4C45FA</c>, 4000
	///         centiseconds) and the object-action slot (7) are identical. What differs per object is the camera path
	///         name, its duration and the achievement tag, and none of those is derivable: path names are numbered per
	///         playfield (<c>Vista_Path_N</c>, or <c>Vista_N</c> in later zones) and the durations are content. So this
	///         is a catalog of measured rows rather than a rule, in the shape <see cref="HarvestCatalog" /> carries its
	///         one proven feat gate, and a vista whose object no capture shows being used has no row.
	///         [V2: NecroL80_mage-necromancer_login_gameplay_annotated_2.tshark.json frames 4021-4299]
	///         [V2: Bshamcap_priest-bearshaman_login_level10.tshark.json Tortage Gate]
	///         [V2: Captchabarb_rogue-barbarian_login_level15-17.tshark.json White Sands]
	///         [V2: Captchabarb_rogue-barbarian_login_level35_a.tshark.json frames 9767-10090 Stygian Biremes]
	///     </para>
	///     <para>
	///         Each row's tag is the <c>DispatchAddTag</c> that followed the client's cinematic exit, and in every case
	///         it is the achievement of the same name. A vista whose use is captured but whose tag is not (one used by a
	///         character that already held it, which gets no <c>DispatchAddTag</c>) has no row: the tag is a value it
	///         would put on the wire, and the name match alone does not measure it.
	///     </para>
	///     <para>
	///         Keyed by the object's LDB <see cref="DisplayCategory" /> display id, the same content identity
	///         <see cref="HarvestCatalog" /> keys nodes by: a world object's own <c>Id</c> is derived from its map,
	///         position and display reference, so the display id is the part of it the client states.
	///     </para>
	/// </remarks>
	public static class VistaCatalog
	{
		/// <summary>The LDB category a world object's displayed name resolves through - the dynel/object name space.</summary>
		public const uint DisplayCategory = 55000;

		/// <summary>The client-side scry script every captured vista runs (RDB 4998682).</summary>
		public const uint ScryScriptId = 0x004C461A;

		/// <summary>The casterless scene buff every captured vista applies (RDB 4998650).</summary>
		public const uint SceneBuffSpellBaseId = 0x004C45FA;

		/// <summary>That buff's duration in every capture: 40 s, whatever the path's own length.</summary>
		public const uint SceneBuffDurationCentiseconds = 4000;

		/// <summary>The object-action slot every captured vista's feedback names (<c>startobjectaction(7)</c>).</summary>
		public const uint ObjectActionIndex = 7;

		/// <summary>
		///     Every vista we hold measured data for: the ones a capture shows being used. See the class remarks.
		/// </summary>
		public static readonly ImmutableDictionary<uint, AchievementVista> Vistas = new[]
		{
			// City of Tortage (4020). Tortage Gate is the one beside the beach road's arrival point.
			Vista(4998697, "Tortage Port", "Vista_Path_1", 20, 691),
			Vista(4998703, "Tortage Keep", "Vista_Path_2", 37, 692),
			Vista(4998711, "Tortage Gate", "Vista_Path_3", 18, 693),
			Vista(4998713, "Rum and Rumble", "Vista_Path_5", 26, 695),

			// White Sands Isle (10800).
			Vista(4998739, "Gorilla Island", "Vista_Path_5", 20, 701),
			Vista(4998738, "Temple of the Black Ones", "Vista_Path_4", 29, 702),
			Vista(4998737, "White Sands Peak", "Vista_Path_3", 28, 703),
			Vista(4998736, "Secluded Cove", "Vista_Path_2", 27, 704),
			Vista(4998735, "White Sands Beach", "Vista_Path_1", 32, 705),

			// Old Tarantia (2000), the object at 676.58 / 92.69 / 655.83.
			Vista(4998751, "Old Tarantia Docks", "Vista_Path_6", 36, 716),

			// The Acheronian Ruins (4025).
			Vista(5032444, "The Inlet", "Vista_Path_1", 25, 4648),
			Vista(5032445, "Trail of Fire", "Vista_Path_2", 32, 4649),

			// Conall's Valley (1010).
			Vista(5033422, "The Bloody Gate", "Vista_2", 36, 4749),
			Vista(5033423, "Overhang", "Vista_3", 41, 4750),
			Vista(5033425, "Fool's Landing", "Vista_5", 44, 4752),

			// Khemi (3000).
			Vista(5034193, "Stygian Biremes", "Vista_3", 36, 4976)
		}.ToImmutableDictionary(v => v.DisplayId);

		private static AchievementVista Vista(uint displayId, string name, string cameraPath, uint pathDurationSeconds, uint achievementTagId) =>
			new(displayId, name, ScryScriptId, cameraPath, pathDurationSeconds, SceneBuffSpellBaseId, SceneBuffDurationCentiseconds, achievementTagId, ObjectActionIndex);

		/// <summary>
		///     The vista a world object is, or null when it is not one. Both halves of the display reference are
		///     required for the same reason <see cref="HarvestCatalog.NodeFor" /> demands them: an LDB id is only
		///     unique within its category.
		/// </summary>
		public static AchievementVista? VistaFor(uint? displayCategory, uint? displayId) =>
			displayCategory == DisplayCategory && displayId is { } id && Vistas.TryGetValue(id, out var vista) ? vista : null;
	}

	/// <summary>One achievement vista, as the capture states it.</summary>
	/// <param name="DisplayId">The LDB <see cref="VistaCatalog.DisplayCategory" /> id the object displays - the key.</param>
	/// <param name="Name">That string, for logs and documentation.</param>
	/// <param name="ScryScriptId">
	///     The RDB scry script the client runs, carried as the <c>ScriptID</c> of both the start and the stop
	///     GameAction.
	/// </param>
	/// <param name="CameraPath">
	///     The camera path's name - <c>PathName</c> in the action's params. Camera paths are playfield-scoped (RDB
	///     type 1000047, keyed by playfield id), so a path name only resolves while the client is on this object's
	///     map.
	/// </param>
	/// <param name="PathDurationSeconds">
	///     <c>PathDuration</c> in the params: how long the fly-through runs. Informational to us - the end of the
	///     scene is driven by the client's own <c>CinematicTransition</c>, not by a server timer.
	/// </param>
	/// <param name="BuffSpellBaseId">The casterless buff retail applies for the duration of the scene.</param>
	/// <param name="BuffDurationCentiseconds">That buff's duration - 40 s against a 36 s path.</param>
	/// <param name="AchievementTagId">The tag <c>DispatchAddTag</c> awards when the scene ends (an <c>Achievements.Id</c>).</param>
	/// <param name="ObjectActionIndex">
	///     The object-action slot the feedback remoteformat names (<c>startobjectaction(7)</c>, echoed as the record's
	///     one string parameter). Per-object, like everything else here.
	/// </param>
	public sealed record AchievementVista(uint DisplayId, string Name, uint ScryScriptId, string CameraPath, uint PathDurationSeconds, uint BuffSpellBaseId,
		uint BuffDurationCentiseconds, uint AchievementTagId, uint ObjectActionIndex);
}
