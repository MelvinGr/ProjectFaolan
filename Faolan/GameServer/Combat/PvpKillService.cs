using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Server.CsPlayerAgent;
using Faolan.Core.Progression;
using Faolan.GameServer.Progression;
using Faolan.GameServer.Wire;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     What a player's death pays the player who killed them: the career and seasonal kill and death totals, and the
	///     day's kill counter (<see cref="DailyChallengeService.RecordPvpKill" />) for the killer and the killer's group.
	/// </summary>
	/// <remarks>
	///     <list type="bullet">
	///         <item>
	///             <b>Totals.</b> The killing blow sends the killer <c>PvPTotalKills</c> and its seasonal twin, and the
	///             victim <c>PvPTotalDeaths</c> and its twin, a <c>StatIIR</c> each (level 5-10 Bear Shaman frames 28143 and
	///             28930-28931; level 80 conqueror frame 305825, the sixth death).
	///         </item>
	///         <item>
	///             <b>The last blow is not needed for the counter.</b> A creature landed it in four deaths 0.5-0.8 s after the
	///             credited player's hit, and in three level 80 raid deaths 6.4, 13.5 and 25.2 s after another player's.
	///         </item>
	///         <item>
	///             <b>The group.</b> Six captured deaths tick a whole team or raid, damage dealt or not, and never the
	///             victim. In all six the victim was in that same group, so that a group is also credited for killing an
	///             outsider is inferred. [V0: whether a group is credited for an enemy's death, and from how far away]
	///         </item>
	///         <item>
	///             <b>The record.</b> Each credited member's new count goes out as a <c>StatUpdateIIR</c> naming that member, to
	///             all of them and to the victim.
	///         </item>
	///     </list>
	/// </remarks>
	public sealed class PvpKillService(PlayerRegistry players, ICharacterRepository characters, ICharacterStatRepository stats, DailyChallengeService dailies,
		ICsPlayerAgentDispatcher csPlayerAgent, ILogger logger)
	{
		/// <summary>
		///     How long after a player's hit the death still counts as theirs when something else lands the last blow. The
		///     longest captured gap is 25.2 s and nothing bounds it from above, so the round figure is ours.
		///     [V0: how long a hit keeps its claim]
		/// </summary>
		public const double ClaimSeconds = 30;

		/// <summary>
		///     A victim this many levels below the killer pays nothing. Retail's one captured example is a level 80 killing
		///     a player of about level 37, who got murder points and neither the counter nor the totals; the cutoff itself
		///     is ours, the one a creature turns grey at. [V0: the level gap at which a PvP kill stops counting]
		/// </summary>
		public const uint UncreditedLevelGap = KillExperienceRules.GreyLevelGap;

		/// <summary>Remembers that a player hurt <paramref name="victim" />, which is what <see cref="Credit" /> reads.</summary>
		public static void NoteHit(WorldEntity victim, uint attackerId)
		{
			victim.LastPlayerHit = new WorldEntity.PlayerHit(attackerId, DateTimeOffset.UtcNow);
		}

		/// <summary>
		///     Credits a player's death to the last player who hurt them, if that is recent enough. Safe to call from both the
		///     hit that killed and the death tick: the first call takes the claim and the second finds none.
		/// </summary>
		/// <param name="killingBlow">whether that player landed the last blow, which alone moves the kill and death totals.</param>
		public async Task Credit(INetworkClient victimClient, WorldEntity victim, bool killingBlow)
		{
			var now = DateTimeOffset.UtcNow;
			if (Interlocked.Exchange(ref victim.LastPlayerHit, null) is not { } hit || (now - hit.At).TotalSeconds > ClaimSeconds)
				return;

			var here = players.Where(p => p.Value.MapId == victim.MapId && p.Value.InstanceId == victim.InstanceId).Select(p => p.Key).ToArray();
			var victimId = victimClient.Session.Character.Id;
			var killer = here.FirstOrDefault(c => c.Session.Character.Id == hit.AttackerId);
			if (killer == null || hit.AttackerId == victimId)
				return;

			var counts = CountsAsKill(killer.Session.Character.Level, victimClient.Session.Character.Level) || csPlayerAgent.ArePvpMatchOpponents(hit.AttackerId, victimId);
			if (killingBlow)
				await MoveTotals(killer, victimClient, counts);

			if (!counts)
			{
				logger.LogInformation("PvP: {Killer}'s kill of {Victim} counts for nothing, the victim is too far below them.", killer.Session.Character.Name, victimClient.Session.Character.Name);
				return;
			}

			var group = csPlayerAgent.LootRulesOf(hit.AttackerId)?.Members ?? [];
			var credited = here.Where(c => c.Session.Character.Id != victimId && (c == killer || group.Contains(c.Session.Character.Id))).ToArray();

			var updates = new List<byte[]>();
			foreach (var member in credited)
			{
				var id = member.Session.Character.Id;
				var changed = await dailies.RecordPvpKill(member, id, now);
				updates.Add(StatUpdateCodec.Build(id, new CharacterStatBlock().SetRaw(CharacterStatId.DailyPvPKills, changed[CharacterStatId.DailyPvPKills])));
			}

			foreach (var viewer in credited.Append(victimClient))
			foreach (var update in updates)
				await WorldIir.Send(viewer, update);
		}

		/// <summary>Whether a kill between these levels counts - see <see cref="UncreditedLevelGap" />.</summary>
		public static bool CountsAsKill(uint killerLevel, uint victimLevel)
		{
			return victimLevel + UncreditedLevelGap > killerLevel;
		}

		private async Task MoveTotals(INetworkClient killerClient, INetworkClient victimClient, bool counts)
		{
			var killer = killerClient.Session.Character;
			if (counts)
			{
				killer.PvpKills++;
				await characters.SetCharacterPvpKillCounts(killer.Id, killer.PvpKills, killer.PvpDeaths);
				await SendTotals(killerClient, CharacterStatId.PvPTotalKills, killer.PvpKills, CharacterStatId.PvPTotalKillsSeasonal);
			}

			var victim = victimClient.Session.Character;
			victim.PvpDeaths++;
			await characters.SetCharacterPvpKillCounts(victim.Id, victim.PvpKills, victim.PvpDeaths);
			await SendTotals(victimClient, CharacterStatId.PvPTotalDeaths, victim.PvpDeaths, CharacterStatId.PvPTotalDeathsSeasonal);
		}

		private async Task SendTotals(INetworkClient client, CharacterStatId total, uint value, CharacterStatId seasonal)
		{
			var id = client.Session.Character.Id;
			var season = ((await stats.GetCharacterStats(id)).FirstOrDefault(s => s.StatId == seasonal)?.Value ?? 0) + 1;
			await stats.UpsertCharacterStats(id, new Dictionary<CharacterStatId, uint> { [seasonal] = season });

			await WorldIir.Send(client, StatCodec.Build(StatIirs.ForCharacter(id, (uint)total, value)));
			await WorldIir.Send(client, StatCodec.Build(StatIirs.ForCharacter(id, (uint)seasonal, season)));
		}
	}
}
