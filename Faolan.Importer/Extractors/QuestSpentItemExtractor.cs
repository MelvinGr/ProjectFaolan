using System.Collections.Generic;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Extractors
{
	/// <summary>
	///     The quest items a goal uses up: each removal from the quest bag (container 0x71) paired with the goal whose
	///     Satisfied it follows, and with the goals satisfied right after it, so the module can tell a spent item from a
	///     hand-over.
	/// </summary>
	/// <remarks>
	///     <para>
	///         "Free Casilda" is the shape: QuestGoal 13480/5745 Satisfied and the quest's completion in one burst, then
	///         DispatchRemoveItem of the Scavenger's Key ten packets later (a level 1-10 barbarian capture, packets 5746
	///         and 5756). A hand-in runs the other way round: each item leaves the bag before its own goal's Satisfied
	///         (the Blacksmith's stall items, the same capture, frames 46697 to 46723), so a removal that some following
	///         goal hands over is that goal's delivery and not the previous goal's spending.
	///     </para>
	///     <para>
	///         A slot's item is known only from a DispatchAddItem this capture saw. A removal of an item that was in the
	///         bag before the capture began names no template and yields nothing.
	///     </para>
	/// </remarks>
	public static class QuestSpentItemExtractor
	{
		/// <summary>One quest-bag removal and the goals around it.</summary>
		/// <param name="ItemId">The removed item's template.</param>
		/// <param name="Before">The goal satisfied last before the removal, within the window.</param>
		/// <param name="After">The goals satisfied within the window after it.</param>
		public sealed record Removal(uint ItemId, (uint QuestId, uint GoalId) Before, List<(uint QuestId, uint GoalId)> After);

		/// <summary>
		///     Packets, as the quest-container report counts them: one completion burst. The key leaves the bag ten
		///     packets after its goal, and a hand-in's Satisfied follows its removal within four.
		/// </summary>
		public const int Window = 40;

		public static List<Removal> Extract(IReadOnlyList<CapturedPacket> packets)
		{
			var found = new List<Removal>();
			var addWire = CapturedPacket.Wire(GameCharInterfaceMethods.DispatchAddItem);
			var removeWire = CapturedPacket.Wire(GameCharInterfaceMethods.DispatchRemoveItem);

			var held = new Dictionary<uint, uint>(); // quest-bag slot -> template
			var satisfied = new List<(int At, uint QuestId, uint GoalId)>();
			var removals = new List<(int At, uint ItemId)>();

			for (var i = 0; i < packets.Count; i++)
			{
				var p = packets[i];
				if (!p.IsDownload)
					continue;

				// The wire word is lossy on the hashed classes, so the parse is what confirms the method.
				if (p.WireOpcode == addWire && Try(() => AddItemCodec.Parse(p.Body)) is { Container: ContainerKind.Quest } add)
				{
					if (add.Entry?.ItemData?.Template1 is > 0 and var template)
						held[add.ItemPos] = template;
				}
				else if (p.WireOpcode == removeWire && Try(() => RemoveItemCodec.Parse(p.Body)) is { Container: ContainerKind.Quest } rem)
				{
					if (held.Remove(rem.ItemPos, out var template))
						removals.Add((i, template));
				}
				else if (p is { IsIirCarrier: true, SubOpcode: QuestGoalCodec.Opcode } && p.TryParse(QuestGoalCodec.Parse, out var goal) &&
				         goal.Update == QuestGoalUpdate.Satisfied)
				{
					satisfied.Add((i, goal.QuestId, goal.GoalId));
				}
			}

			foreach (var (at, itemId) in removals)
			{
				var before = satisfied.FindLast(s => s.At <= at && at - s.At <= Window);
				if (before == default)
					continue;

				var after = satisfied.FindAll(s => s.At > at && s.At - at <= Window).ConvertAll(s => (s.QuestId, s.GoalId));
				found.Add(new Removal(itemId, (before.QuestId, before.GoalId), after));
			}

			return found;
		}

		private static T? Try<T>(System.Func<T> parse) where T : class
		{
			try
			{
				return parse();
			}
			catch (CodecParseException)
			{
				return null; // another method rendering to the same wire word
			}
		}
	}
}
