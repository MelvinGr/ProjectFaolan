using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Combat;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     The skeleton an NPC animates with, which decides the animations the client can play on it: its unarmed swing
	///     family (<see cref="NpcSwing" />) and its death.
	/// </summary>
	/// <remarks>
	///     The client plays an action id only from a family the creature's skeleton has, and anything else leaves it
	///     standing still: a crocodile sent the ape's swing, or a panther sent the humanoid death, does not animate.
	/// </remarks>
	public enum NpcBody
	{
		/// <summary>A biped: Picts, pirates, the humanoid undead. Stat core Bcc 12488.</summary>
		Humanoid,

		/// <summary>
		///     The generic creature rig: crocodiles, snakes, scorpions, Flesheaters, the necromancer's Mutilators and
		///     Reapers, boars, demons. Stat core Bcc 10237.
		/// </summary>
		Creature,

		/// <summary>Apes and great cats. Stat core Bcc 3986836.</summary>
		Quadruped
	}

	/// <summary>Reads an NPC type's <see cref="NpcBody" /> and the animations that follow from it.</summary>
	public static class NpcBodies
	{
		/// <summary>
		///     The stat core's <c>Bcc</c> word for each body. Over every template with a harvested death it partitions the
		///     death animation exactly: 10237 -> 17036 (38 types), 12488 -> 41877 (85), 3986836 -> 215333 (8), with no
		///     template on two. <c>--report npc-swing-actions</c> pairs the same bodies with their unarmed swing families.
		/// </summary>
		public const uint HumanoidBcc = 12488;

		/// <inheritdoc cref="HumanoidBcc" />
		public const uint CreatureBcc = 10237;

		/// <inheritdoc cref="HumanoidBcc" />
		public const uint QuadrupedBcc = 3986836;

		/// <summary>The creature-rig death: 17036 on every captured death of a Bcc 10237 type.</summary>
		public const uint CreatureDeathBehaviorId = 17036;

		/// <summary>The quadruped death: 215333 on every captured death of a Bcc 3986836 type.</summary>
		public const uint QuadrupedDeathBehaviorId = 215333;

		/// <summary>
		///     The body of an NPC type. A type with no stat core, or a Bcc outside the three, falls back on its morph
		///     table: a type with morphs is a humanoid, anything else the generic creature rig, which carries far more
		///     types (154 stat cores) than the quadruped one (44).
		/// </summary>
		public static NpcBody Of(NpcStatCore? core, bool hasMorphs)
		{
			return core?.Bcc switch
			{
				QuadrupedBcc => NpcBody.Quadruped,
				CreatureBcc  => NpcBody.Creature,
				HumanoidBcc  => NpcBody.Humanoid,
				_            => hasMorphs ? NpcBody.Humanoid : NpcBody.Creature
			};
		}

		/// <summary>The body of a template, from its stat core and its own morph table.</summary>
		public static NpcBody Of(NpcTemplate template)
		{
			return Of(template.StatCore, template.Morphs.Count > 0);
		}

		/// <summary>
		///     The death animation for a type: its harvested one where a capture saw it die, else its body's. Without the
		///     body fallback an un-harvested panther or crocodile is sent the humanoid death and does not animate.
		/// </summary>
		public static uint DeathBehaviorId(uint? harvested, NpcBody body)
		{
			return harvested ?? body switch
			{
				NpcBody.Quadruped => QuadrupedDeathBehaviorId,
				NpcBody.Creature  => CreatureDeathBehaviorId,
				_                 => DeathSequence.HumanoidDeathBehaviorId
			};
		}
	}
}
