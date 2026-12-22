using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network;
using Faolan.Core.Progression;
using Faolan.GameServer.World;

namespace Faolan.GameServer.Feats
{
	/// <summary>
	///     What a character's trained feats resolve to in combat: the feat set itself and the three lookups derived from
	///     it. Read once from the database so a swing or a cast is a dictionary lookup, never a query.
	/// </summary>
	/// <param name="TrainedFeats">The trained feats (wire ids), for the feat gates on a buff's procs (<c>SpellProc</c>).</param>
	/// <param name="Procs">The procs the feats hang off combos and spell lines (<c>FeatProc</c>).</param>
	/// <param name="SpellBoosts">The per-spell boosts, <c>spellId -> percent x 100</c>.</param>
	/// <param name="ComboBonuses">What the feats do to the character's combos.</param>
	public sealed record FeatLoadout(IReadOnlySet<uint> TrainedFeats, IReadOnlyList<FeatProc> Procs, IReadOnlyDictionary<uint, int> SpellBoosts,
		IReadOnlyDictionary<uint, ComboFeatBonus> ComboBonuses)
	{
		/// <summary>Puts this loadout on a live player entity, replacing whatever it carried.</summary>
		public void ApplyTo(WorldEntity entity)
		{
			entity.TrainedFeats = TrainedFeats;
			entity.Procs = Procs;
			entity.SpellBoosts = SpellBoosts;
			entity.ComboBonuses = ComboBonuses;
		}
	}

	/// <summary>
	///     Loads a character's <see cref="FeatLoadout" /> and keeps the live entity's copy current. World entry loads it
	///     onto the fresh entity; a feat train or reset calls <see cref="Refresh" />, so the proc rate, the Insanity cap
	///     and the feat boosts change when the feat set does rather than at the next entry.
	/// </summary>
	public sealed class TrainedFeatState
	{
		private readonly ICharacterProgressionRepository _progression;
		private readonly ICharacterStatRepository _stats;
		private readonly PlayerRegistry _players;

		public TrainedFeatState(ICharacterProgressionRepository progression, ICharacterStatRepository stats, PlayerRegistry players)
		{
			_progression = progression;
			_stats = stats;
			_players = players;
		}

		/// <summary>The character's loadout as the database holds it now.</summary>
		public async Task<FeatLoadout> Load(uint characterId)
		{
			var trained = (await _progression.GetCharacterFeats(characterId)).ToHashSet();
			var procs = await _stats.GetCharacterFeatProcs(characterId);
			var spellBoosts = await _stats.GetCharacterSpellBoosts(characterId);
			var comboBonuses = await _stats.GetCharacterComboBonuses(characterId);
			return new FeatLoadout(trained, procs, spellBoosts, comboBonuses);
		}

		/// <summary>
		///     Reloads the loadout of <paramref name="client" />'s character onto its live entity. Does nothing when the
		///     player is not in the world: the next entry loads it anyway.
		/// </summary>
		public async Task Refresh(INetworkClient client)
		{
			if (!_players.TryGetValue(client, out var entity))
				return;

			(await Load(client.Session.Character.Id)).ApplyTo(entity);
		}
	}
}
