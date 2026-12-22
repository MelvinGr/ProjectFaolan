using System.ComponentModel.DataAnnotations;
using Faolan.Core.Protobuf;

namespace Faolan.Core.Database.Tables
{
	// An ability/skill catalog entry (keyed by its RDB id). Key is the 128-bit TEA key (4 words) for its RDB 1000020
	// template (the source of Name, via RdbAbilityImporter); Data0 is a separate leading identity word from the 0x2052
	// grant, not part of the key. Which classes have the ability, and at what level, live in ClassAbility (the
	// class<->ability access map) - a true multi-class membership derived from the per-character grants - not here
	// (the ability template carries no class/level requirement).
	public class Ability : BaseEntity
	{
		// The ability template's 128-bit TEA DecryptionKey (owned -> flat columns Key1..Key4). virtual for the
		// lazy-loading-proxy test context (owned types are eager; virtual only satisfies the all-navigations-virtual rule).
		public virtual ProtoDecryptionKey Key { get; set; } = new ProtoDecryptionKey();

		[MaxLength(128)]
		public string Name { get; set; } = null!;

		// The ability's four-character tag, written before the key in the 0x2052 grant (`V3SM` Hide, `DPCN` Search,
		// `EOHT` the recipe book). It is the Hash slot of the client's `SpecialAbility` game action (kind 53182), so a
		// feat granting an ability names it by this word - which is how RdbFeatImporter ties the featclass schedule to
		// ClassAbility. Distinct from Key.
		public uint Data0 { get; set; }

		// The ability's action number: the leading u32 of its 0x2052 grant, and the word the client sends back in
		// `PerformSpecialAction` (0x205A) when the player triggers it. Not a hotbar position, despite the name.
		//
		// The two halves were established from opposite directions and meet exactly: this column was verified
		// against the strickenbla combat capture as 769094->108 and 769099->112, and 0x06C/0x070 are the two
		// `PerformSpecialAction` selectors the melee combo inputs send - which are `Upper Left Attack` and
		// `Overhead Attack`. Every selector the corpus contains resolves against this column, with no near-miss:
		// 0x064 Search, 0x068 Hide, 0x06A Rest, 0x0FF the recipe book, 0x103 Switch Weapons, 0x105-0x109 the pet
		// commands, 0x4E2 Toggle Combat, 0x4E4 Crouch, 0x4E6 Dash (docs/subsystems/player-actions.md).
		//
		// The consequence is worth stating where it will be read: **the client only has the number if a grant gave it
		// the number**, so an ability that was never granted is a button that emits nothing - not a packet the server
		// ignores. That is the first thing to check when a stance does nothing in-client.
		public uint Slot { get; set; }

		/// <summary>
		///     The pair after the null identities in the 0x2052 grant, harvested with the key. Most abilities carry
		///     (1, 0); a few carry their own, the same in every capture: Hide (1, 11), Defensive Stance (1, 33), Frenzy
		///     Stance (1, 60), and kind 2 whose value is the id of the spell of the same name (Lumbering Hulk
		///     (2, 974246), Overpower (2, 4106834), the Spellweavings).
		/// </summary>
		/// <remarks>Kind 0 means no capture granted the ability; the grant then writes (1, 0).</remarks>
		public uint TrailerKind { get; set; }

		/// <inheritdoc cref="TrailerKind" />
		public uint TrailerValue { get; set; }

		// True when this row carries everything a 0x2052 grant needs. False for the identity-only rows the client's own
		// data yields (RdbLdbAbilityImporter): the LDB names all 265 abilities, but the 128-bit TEA key rides the
		// grant, and the keys are random - so an ability no capture ever granted is a name and an id, nothing more.
		// Granting one would put a null key on the wire, so the grant path skips it instead.
		public bool IsGrantable => Key.Key1 != 0 || Key.Key2 != 0 || Key.Key3 != 0 || Key.Key4 != 0;

		// True for the abilities that come with a mount rather than with a class or a level. All 14 of them are
		// named `Mount Ability: <verb>` - Mammoth Charge, Cavalry Charge, Trample, Quick Dismount, ...
		//
		// This is a name test, and that is normally the wrong shape (Feats.Tree is a prefix we invented and is
		// unreliable for exactly that reason). It is sound here because the prefix is not ours: `Name` is the client's
		// own LDB category-50210 string, verbatim, so this reads the client's taxonomy rather than imposing one. The
		// captured half corroborates it - the six with a grant key occupy their own contiguous `Slot` band (269-284),
		// after the pet commands and before the travel/stance block - but `Slot` only exists for an ability some
		// capture granted, so it cannot be the catalog-wide test.
		//
		// Why it needs to be a test at all: mount abilities were landing in `ClassAbility` as Necromancer/Demonologist
		// kit at level 80, because the only two characters in the corpus that hold them are a level-80 Necro and a
		// level-80 Demo - who are also the only two that own a mount summon spell. That is mount ownership showing
		// through as if it were class.
		public bool IsMountAbility => Name.StartsWith(MountAbilityNamePrefix, System.StringComparison.Ordinal);

		public const string MountAbilityNamePrefix = "Mount Ability: ";
	}
}
