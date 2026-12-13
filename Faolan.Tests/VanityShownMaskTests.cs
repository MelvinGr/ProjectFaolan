using System;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Xunit;

namespace Faolan.Tests
{
	// The vanity ("costume") hide filter is a bitmask, and the bit index is the toggle's wire `slot` arg = the base
	// equip slot id. It is emitted verbatim in the spawn's PreFrame, so a drift in the bit mapping shows up in-client as
	// the wrong piece of armour hidden.
	//
	// Capture-confirmed by the vanity login dumps: showing Head (slot 2) sets bit 2, Chest (slot 5) sets bit 5. The
	// three hide switches above them (29 helmet, 30 cloak, 31 the "toggle vanity global" master) are stored inverted:
	// retail sets their bit on toggleState 0, and a fresh character's toggle(29, 0) respawns with mask 0x20000000.
	//
	// A worn item is an item instance whose Slot column is the wire slot id, so there is no slot-to-column mapping
	// between the two to get wrong. The mask is not a property of any item either: it lives on Character.
	public class VanityShownMaskTests
	{
		[Fact]
		public void SetVanityFilter_SetsCapturedMaskBits()
		{
			var c = new Character();

			Assert.True(c.SetVanityFilter((uint)CharacterEquipmentSlot.Head, true)); // slot 2 -> bit 2
			Assert.Equal(1u << 2, c.VanityShownMask);

			Assert.True(c.SetVanityFilter((uint)CharacterEquipmentSlot.Chest, true)); // slot 5 -> bit 5 (additive)
			Assert.Equal((1u << 2) | (1u << 5), c.VanityShownMask);

			Assert.True(c.SetVanityFilter((uint)CharacterEquipmentSlot.Head, false)); // clearing one leaves the other
			Assert.Equal(1u << 5, c.VanityShownMask);

			Assert.True(c.SetVanityFilter(Character.VanityFilterMainSlot, false)); // global master off -> bit 31 set
			Assert.Equal((1u << 5) | (1u << 31), c.VanityShownMask);

			Assert.Equal(29, Character.VanityFilterHideHelmetSlot);
			Assert.Equal(30, Character.VanityFilterHideCloakSlot);
			Assert.Equal(31, Character.VanityFilterMainSlot);
			Assert.False(c.SetVanityFilter(32, true)); // out of range -> no-op
		}

		// Captchabarb_rogue-barbarian_create_level1-10: a fresh character spawns with mask 0, ticks "hide helmet" (the client sends
		// toggle(29, 0)), and every later self-spawn carries 0x20000000. Unticking it (toggle(29, 1)) clears the bit.
		[Fact]
		public void HideSwitches_StoreTheToggleInverted()
		{
			var c = new Character();

			Assert.True(c.SetVanityFilter(Character.VanityFilterHideHelmetSlot, false));
			Assert.Equal(0x20000000u, c.VanityShownMask);

			Assert.True(c.SetVanityFilter(Character.VanityFilterHideCloakSlot, false));
			Assert.Equal(0x60000000u, c.VanityShownMask);

			Assert.True(c.SetVanityFilter(Character.VanityFilterHideHelmetSlot, true));
			Assert.True(c.SetVanityFilter(Character.VanityFilterHideCloakSlot, true));
			Assert.Equal(0u, c.VanityShownMask);
		}

		// What onlookers receive when a player toggles: Captchabarb_rogue-barbarian_login_level10-13 frame 47697, another
		// player clearing the cloak hide bit (0x40004004 -> 0x00004004), env byte 0.
		[Fact]
		public void TheOnlookerRelay_IsRetailsVanityArmorFilterStatIir()
		{
			var bytes = StatCodec.Build(StatIirs.VanityArmorFilter(0x0131B5BF, 0x00004004));

			Assert.Equal("f98e10b30000c3500131b5bf00000f425700004004", Convert.ToHexStringLower(bytes));
		}
	}
}
