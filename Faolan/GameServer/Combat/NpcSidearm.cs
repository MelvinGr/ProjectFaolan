using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Crypt;
using Faolan.Core.Database.Interfaces;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.World;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     What an archer fights with on a target within melee reach, and the records that change it over from its bow and
	///     back.
	/// </summary>
	/// <param name="Bow">The ranged weapon it wears in its main hand.</param>
	/// <param name="Quiver">What it wears in its off hand beside the bow, usually a quiver, or null.</param>
	/// <param name="Main">The weapon it draws, or null when it puts the bow away and punches.</param>
	/// <param name="Off">The shield or second weapon it draws with <paramref name="Main" />, or null.</param>
	/// <param name="Swing">The swing family of its blows with it.</param>
	/// <param name="ComboId">The generic weapon combo some of those blows carry, or 0.</param>
	/// <param name="Weight">How often the captures show this one among the type's sidearms.</param>
	public sealed record NpcSidearm(INpcEquipment Bow, INpcEquipment? Quiver, Item? Main, Item? Off, NpcSwing Swing, uint ComboId, int Weight = 1)
	{
		// The level word of every captured sidearm, whatever the creature's own level.
		private const uint SidearmLevel = 5;

		// The bag cell the main hand's two weapons change places through; the off hand uses cells 1 and 2.
		private const uint MainHandBagCell = 0;

		/// <summary>One of a type's sidearms, by how often each was captured. A creature keeps it for life.</summary>
		public static NpcSidearm? PickOne(NpcSidearm[] sidearms)
		{
			var roll = Random.Shared.Next(Math.Max(1, sidearms.Sum(s => s.Weight)));
			return sidearms.FirstOrDefault(sidearm => (roll -= sidearm.Weight) < 0);
		}

		/// <summary>The sidearm as equipment rows, for the rules that read a weapon off what an NPC wears.</summary>
		public static INpcEquipment[] InHand(Item main, Item? off)
		{
			var hand = new NpcEquipment { Pos = NpcWeapon.MainHandPos, Template = main.Id, Item = main, Level = SidearmLevel };
			return off == null
				? [hand]
				: [hand, new NpcEquipment { Pos = NpcWeapon.OffHandPos, Template = off.Id, Item = off, Level = SidearmLevel }];
		}

		/// <summary>The swing family of a drawn sidearm, one-handers alone or with a shield included.</summary>
		public static NpcSwing SwingOf(Item main, Item? off)
		{
			var second = off?.SearchCategory is NpcWeapon.OneHandEdge or NpcWeapon.OneHandBlunt or NpcWeapon.Dagger;
			return main.SearchCategory switch
			{
				NpcWeapon.OneHandEdge when !second  => NpcSwing.OneHandEdge,
				NpcWeapon.OneHandBlunt when !second => NpcSwing.OneHandBlunt,
				NpcWeapon.Dagger when !second       => NpcSwing.SingleDagger,
				_                                   => NpcWeapon.Swing(InHand(main, off), NpcBody.Humanoid)
			};
		}

		/// <summary>
		///     Has <paramref name="npc" /> take its sidearm or its bow, and returns the records that say so: none when it
		///     already holds what is asked for, or never changes weapon.
		/// </summary>
		public static IReadOnlyList<byte[]> Change(WorldEntity npc, bool toSidearm)
		{
			if (npc.Sidearm is not { } sidearm || npc.SidearmDrawn == toSidearm)
				return [];

			npc.SidearmDrawn = toSidearm;
			return toSidearm ? sidearm.Draw(npc) : sidearm.TakeBow(npc);
		}

		/// <summary>
		///     What a creature with its sidearm out holds, for its spawn record: nothing when it punches. Drawing a weapon
		///     with no second one leaves the quiver where it was.
		/// </summary>
		public IReadOnlyList<INpcEquipment> Drawn()
		{
			if (Main == null)
				return [];

			var hands = InHand(Main, Off);
			return Off == null && Quiver != null ? [.. hands, Quiver] : hands;
		}

		private List<byte[]> Draw(WorldEntity npc)
		{
			var records = new List<byte[]>();
			if (Main == null)
			{
				records.Add(PutAway(npc, NpcWeapon.MainHandPos, MainHandBagCell));
				if (Quiver != null)
					records.Add(PutAway(npc, NpcWeapon.OffHandPos, npc.OffHandBagCell));
				return records;
			}

			records.Add(Take(npc, MainHandBagCell, NpcWeapon.MainHandPos, Main, SidearmLevel));
			if (Off != null)
				records.Add(Take(npc, npc.OffHandBagCell, NpcWeapon.OffHandPos, Off, SidearmLevel));
			return records;
		}

		private List<byte[]> TakeBow(WorldEntity npc)
		{
			var records = new List<byte[]>();
			var quiverCell = npc.OffHandBagCell;
			if (Off != null)
			{
				// The quiver is in the cell the off hand came out of, so the off hand goes into the other one.
				if (Quiver != null)
					npc.OffHandBagCell = 3 - quiverCell;
				records.Add(PutAway(npc, NpcWeapon.OffHandPos, npc.OffHandBagCell));
			}

			records.Add(Take(npc, MainHandBagCell, NpcWeapon.MainHandPos, Bow.Item, Bow.Level));
			if (Quiver != null)
				records.Add(Take(npc, quiverCell, NpcWeapon.OffHandPos, Quiver.Item, Quiver.Level));
			return records;
		}

		private static byte[] PutAway(WorldEntity npc, uint slot, uint bagCell)
		{
			return BehaviorControlCenterCodec.Build(BehaviorAnimations.NpcPutAway(npc.Handle, ++npc.AttackSwingCounter, slot, bagCell));
		}

		private static byte[] Take(WorldEntity npc, uint bagCell, uint slot, Item item, uint level)
		{
			return BehaviorControlCenterCodec.Build(BehaviorAnimations.NpcDraw(npc.Handle, ++npc.AttackSwingCounter, bagCell, slot, item.Id, level,
				AcgHash.ForWire(item.Id, item.Hash), item.Key));
		}
	}
}
