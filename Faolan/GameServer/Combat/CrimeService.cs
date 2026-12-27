using System;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Progression;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     What attacking another player costs under the law: the Criminal debuff from the first hit, the city guards who
	///     see it, and the murder points of a kill.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The hit is the crime, not the kill. In both captured incidents the debuff and the <c>CrimeIIR</c> follow the
	///         attacker's first hit within 0.1 s, one of them against a victim who survived. An offence no guard sees costs
	///         <see cref="CriminalStatus.BriefCriminalSpellId" /> (20 s); one a city guard sees costs
	///         <see cref="CriminalStatus.CriminalSpellId" /> (300 s), in the tick the guard turns on the attacker. The same
	///         attacker and victim show both: with the guard 15.3 units from the victim the hit cost the short one, and 4 s
	///         later, 12.6 units away, the long one. A city guard's <c>SightSkill</c> is 15.
	///         [V2: NecroL80_mage-necromancer_login_gameplay_chat-annotated-4.tshark.json]
	///         [V2: Fangol_mage-heraldofxotli_login_level80.tshark.json]
	///     </para>
	///     <para>
	///         Only a playfield that has city guards has crime. White Sands has the same PvP ruleset as the playfields of
	///         both incidents and no city guard, and its captured player kills cost nothing.
	///         [V2: Bshamcap_priest-bearshaman_login_level5-10_a.tshark.json] That the guards are what decides it is
	///         inferred from those three playfields.
	///     </para>
	///     <para>
	///         Hitting a criminal is no crime: the first incident's victim struck back and was sent nothing.
	///     </para>
	/// </remarks>
	public sealed class CrimeService(WorldSimulation sim, BuffService buffs, ICharacterRepository characters, ILogger logger)
	{
		// A burst of hits restarts the debuff once a second at most, so an area effect does not write the row per target.
		private const double RestartSeconds = 1;

		/// <summary>
		///     Judges <paramref name="attacker" />'s hit on another player. Returns whether it was an offence, which is what
		///     makes a kill by it worth murder points.
		/// </summary>
		public async Task<bool> OnPlayerHit(INetworkClient client, WorldEntity attacker, WorldEntity victim)
		{
			if (attacker.Handle == victim.Handle || victim.Client?.Session.Character is { IsCriminal: true })
				return false;

			var zone = sim.World.ZoneForEntity(attacker);
			if (!WorldState.HasCityGuards(zone))
				return false;

			var guards = sim.World.CityGuardsSeeing(zone, attacker, victim);
			foreach (var guard in guards)
				WorldState.SetUpon(guard, attacker);

			await MakeCriminal(client, attacker, witnessed: guards.Count > 0);
			return true;
		}

		/// <summary>A kill that was an offence: its murder points, on the killer's sheet and client.</summary>
		public async Task OnPlayerKilled(INetworkClient client)
		{
			var character = client.Session.Character;
			character.MurderPoints += CriminalStatus.PointsPerPlayerKill;
			await characters.SetCharacterCriminalState(character.Id, character.CriminalUntil, character.MurderPoints);
			await SendMurderPoints(client, character);
		}

		/// <summary>
		///     A criminal entering a playfield is told so again, the debuff with its time left and then the
		///     <c>CrimeIIR</c>, as retail repeats both on each playfield change. Runs after
		///     <see cref="BuffService.RestoreBuffs" />, which normally brings the debuff itself.
		/// </summary>
		public async Task RestoreOnWorldEntry(INetworkClient client)
		{
			var character = client.Session.Character;
			if (!character.IsCriminal || sim.PlayerWorldEntity(client) is not { } player)
				return;

			if (!player.ActiveBuffs.Keys.Any(id => CriminalStatus.IsCriminalSpell(id >> 8)))
			{
				var left = (character.CriminalUntil!.Value - DateTimeOffset.UtcNow).TotalSeconds;
				await Apply(client, left > CriminalStatus.BriefCriminalSeconds ? CriminalStatus.CriminalSpellId : CriminalStatus.BriefCriminalSpellId, left);
			}

			await WorldIir.Send(client, CrimeCodec.Build(character.Id, CrimeState.Criminal));
		}

		/// <summary>The murder-point stat, as retail sends it: one <c>StatIIR</c>.</summary>
		public static Task SendMurderPoints(INetworkClient client, Character character)
		{
			return WorldIir.Send(client, StatCodec.Build(StatIirs.ForCharacter(character.Id, (uint)CharacterStatId.MurderPoints, character.MurderPoints)));
		}

		private async Task MakeCriminal(INetworkClient client, WorldEntity attacker, bool witnessed)
		{
			var character = client.Session.Character;
			var now = DateTimeOffset.UtcNow;
			attacker.ActiveBuffs.TryGetValue(CriminalStatus.CriminalSpellId << 8, out var full);
			if (!witnessed && full != null)
				return; // the longer sentence stands, and only a witness restarts it

			var (spell, seconds) = witnessed
				? (CriminalStatus.CriminalSpellId, CriminalStatus.CriminalSeconds)
				: (CriminalStatus.BriefCriminalSpellId, CriminalStatus.BriefCriminalSeconds);
			if (attacker.ActiveBuffs.TryGetValue(spell << 8, out var running) && (now - running.AppliedAt).TotalSeconds < RestartSeconds)
				return;

			var wasCriminal = character.IsCriminal;
			if (witnessed && attacker.ActiveBuffs.ContainsKey(CriminalStatus.BriefCriminalSpellId << 8))
				await buffs.SendBuffRemoval(client, character.Id, character.Id, CriminalStatus.BriefCriminalSpellId << 8);

			character.CriminalUntil = now.AddSeconds(seconds);
			await Apply(client, spell, seconds);
			await characters.SetCharacterCriminalState(character.Id, character.CriminalUntil, character.MurderPoints);

			if (wasCriminal)
				return;

			await WorldIir.Send(client, CrimeCodec.Build(character.Id, CrimeState.Criminal));
			logger.LogInformation("Crime: {Player} attacked another player and is a criminal for {Seconds}s ({Witness}).", character.Name, seconds,
				witnessed ? "seen by a city guard" : "unseen");
		}

		private Task Apply(INetworkClient client, uint spell, double seconds)
		{
			var self = client.Session.Character.Id;
			return buffs.SendMagicBuffIir(client, self, self, spell << 8,
				MagicBuffDatas.ApplyNow(spell, (uint)(seconds * 100), BuffService.CasterLevel(client), casterIsPlayer: true));
		}
	}
}
