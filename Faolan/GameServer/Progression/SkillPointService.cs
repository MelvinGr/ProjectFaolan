using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Progression;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Progression
{
	// Skill points: how experience earns them (CreditExperience, SkillPointAward) and how a spend moves them. A character
	// earns a pool of points (`SkillPoints` 0x0F3, the "skill points to distribute") and moves them into the four
	// trainable skills. The client sends the whole transfer as one
	// `SkillIIR` (0xD558FF16): a (statId, delta) list debiting the pool and crediting the skill, so the deltas sum to
	// zero. See SkillCodec for the grammar.
	//
	// The answer retail gives is a pair of ordinary `StatIIR` records per skill credited - the skill at its new total,
	// then the pool less that skill's points - which is why nothing here builds a bespoke reply message:
	//
	//   f98e10b3 0000c350 <handle> 01 0000043d 00000001   <- Runspeed = 1
	//   f98e10b3 0000c350 <handle> 01 000000f3 00000763   <- SkillPoints = 1891
	//
	// The client then mirrors both records straight back (c2s StatIIR, frames 958/959), which the inbound StatIIR case
	// drops on the floor - it is an echo, not a request.
	// [V2: NecroL80_mage-necromancer_login_gameplay_annotated_3 frames 953-959 / 1040-1044 / 1121-1124 / 1179-1183]
	//
	// Sellback is deliberately not implemented. The client has a `DoSkillSellback(int i_eStat)` in its method table and
	// the transfer grammar would express a refund perfectly well (pool credit, skill debit), but there is no sellback
	// traffic in the corpus and the signature carries no amount, so how much a sellback returns is unrecoverable.
	// Accepting the reverse direction on trust would let a client cash out the base value every character starts with
	// (Perception 560 on the captured necromancer) as 560 free points, so it is refused rather than guessed.
	public sealed class SkillPointService
	{
		// The pool every spend draws from.
		private const CharacterStatId Pool = CharacterStatId.SkillPoints;

		// Stats whose value also lives on the n3 dynel layer, and which retail therefore restates with the base byte
		// clear (`env` 0x00) before the ordinary gamecode record. Sweeping every captured character `StatIIR` shows
		// env=0 is a property of the stat rather than of the moment: it is confined to 22 ids out of 53, `Runspeed`
		// (3 records) among them, while `Climbing`, `Hiding` and `Perception` never carry one. So the extra record on
		// the Runspeed spend is not "the first point in a skill" - it is Runspeed being a movement stat.
		// [V2: NecroL80_mage-necromancer_login_gameplay_annotated_3.tshark.json frame 956 carries env=0 + env=1 for 0x43D; frames 1041/1122/1180 carry env=1 only]
		private static readonly HashSet<CharacterStatId> DynelMirrored = [CharacterStatId.RunSpeed];

		private readonly ICharacterStatRepository _database;
		private readonly ILogger _logger;

		public SkillPointService(ICharacterStatRepository database, ILogger logger)
		{
			_database = database;
			_logger = logger;
		}

		/// <summary>
		///     Credits the skill points experience earned in moving from <paramref name="fromLevel" />,
		///     <paramref name="fromProgress" /> experience into it, to <paramref name="toLevel" />, <paramref name="toProgress" />
		///     into that (<see cref="SkillPointAward.Earned" />), and on a ding restates the pool as retail does.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Retail tells the client about the points in two ways, and this keeps both. The progress points (2 per
		///         tenth of a level) are never restated: the next world-entry snapshot is the first record to carry them. The
		///         ding restates the pool within a few frames of its <c>NewLevelIIR</c> at <see cref="SkillPointAward.PerLevel" />
		///         per level over what the client was last told, so the progress points earned since the last snapshot are
		///         still left out of it (<see cref="INetworkClientSession.SkillPointsUnannounced" />). The stored pool holds
		///         everything, which is what the next snapshot carries.
		///     </para>
		///     <para>
		///         A character with no stored sheet (one created here, whose logins use the baseline skeleton) has its pool
		///         only on that skeleton, at 0. The skeleton is stored for it first, so the credit - and every later spend,
		///         which refuses a pool with no row - survives a relog, and the login snapshot is unchanged but for the pool.
		///     </para>
		/// </remarks>
		public async Task CreditExperience(INetworkClient client, uint fromLevel, uint fromProgress, uint toLevel, uint toProgress)
		{
			var character = client.Session.Character;
			if (character == null || toLevel < fromLevel)
				return;

			var before = SkillPointAward.Earned(fromLevel, fromProgress, LevelingResolver.XpForNextLevel(fromLevel));
			var after = SkillPointAward.Earned(toLevel, toProgress, LevelingResolver.XpForNextLevel(toLevel));
			if (after <= before)
				return;

			var credit = after - before;
			var dings = toLevel - fromLevel;
			var silent = credit - dings * SkillPointAward.PerLevel;

			var sheet = (await _database.GetCharacterStats(character.Id)).Where(s => SubClassStatBlock.SheetStatIds.Contains((uint)s.StatId)).ToArray();
			uint pool;
			if (sheet.Length == 0)
			{
				var fresh = SubClassStatBlock.FreshSheet();
				pool = fresh.First(s => s.Id == (uint)Pool).Value + credit;
				await _database.AppendCharacterStats(character.Id, [.. fresh.Select(s => ((CharacterStatId)s.Id, s.Id == (uint)Pool ? pool : s.Value))]);
			}
			else
			{
				pool = (sheet.FirstOrDefault(s => s.StatId == Pool)?.Value ?? 0) + credit;
				await _database.SaveCharacterStats(character.Id, new Dictionary<CharacterStatId, uint> { [Pool] = pool });
			}

			client.Session.SkillPointsUnannounced += silent;
			if (dings == 0)
				return;

			var told = Told(client, pool);
			await WorldIir.Send(client, BuildPool(character.Id, told));
			_logger.LogInformation("Character {CharacterId} reached level {Level}: +{Credit} skillpoint(s), {Pool} to distribute ({Told} restated).", character.Id, toLevel,
				credit, pool, told);
		}

		/// <summary>The pool restated at <paramref name="value" />: an ordinary character <c>StatIIR</c> for stat 0x0F3.</summary>
		internal static byte[] BuildPool(uint characterId, uint value)
		{
			return StatCodec.Build(StatIirs.ForCharacter(characterId, (uint)Pool, value));
		}

		// The pool as retail restates it: the stored pool less the progress points no snapshot has carried yet.
		private static uint Told(INetworkClient client, uint pool)
		{
			var unannounced = client.Session.SkillPointsUnannounced;
			return pool > unannounced ? pool - unannounced : 0;
		}

		// c2s SkillIIR: move points out of the pool and into one or more skills, then restate both on the wire.
		// Refusals are silent by design: retail's client gates the spend itself, because it knows the pool, so a
		// request that fails here is a client that already disagrees with the server, and inventing a rejection message
		// would put bytes on the wire retail never sends.
		public async Task HandleAdjustSkill(INetworkClient client, SkillIIR request)
		{
			var character = client.Session.Character;
			if (character == null)
				return;

			if (request.Handle != character.Id)
			{
				_logger.LogWarning("SkillIIR addressed to handle 0x{Handle:X8} from character {CharacterId} - ignored.", request.Handle, character.Id);
				return;
			}

			var spent = -request.Adjustments.Where(a => a.StatId == (uint)Pool).Sum(a => a.Delta);
			var credits = request.Adjustments.Where(a => a.StatId != (uint)Pool).ToArray();

			// A spend conserves points: the pool loses exactly what the skills gain. Anything else - a credit-only
			// list, a negative skill delta (that is a sellback, see the class comment), a mismatched total - is not
			// a shape the retail client produces.
			if (spent <= 0 || credits.Length == 0 || credits.Any(a => a.Delta <= 0) || credits.Sum(a => a.Delta) != spent)
			{
				_logger.LogWarning("Character {CharacterId} sent a SkillIIR that is not a conserving spend ({Adjustments}) - ignored.",
					character.Id, string.Join(", ", request.Adjustments.Select(a => $"0x{a.StatId:X3}{a.Delta:+#;-#;0}")));

				return;
			}

			// The stat sheet is the authority: it is what the login snapshot is authored from, so a spend that is not
			// written there does not survive a relog.
			var sheet = await _database.GetCharacterStats(character.Id);
			var current = sheet.GroupBy(s => s.StatId).ToDictionary(g => g.Key, g => g.First().Value);

			if (!current.TryGetValue(Pool, out var available) || available < spent)
			{
				_logger.LogWarning("Character {CharacterId} tried to spend {Spent} skillpoint(s) with {Available} available - ignored.",
					character.Id, spent, current.TryGetValue(Pool, out var have) ? have : 0);

				return;
			}

			// Every credited skill must already have a sheet slot. Minting one would put the stat on the wire at an
			// ordinal no capture has, so an unknown skill is refused rather than invented.
			var unknown = credits.Where(a => !current.ContainsKey((CharacterStatId)a.StatId)).ToArray();
			if (unknown.Length != 0)
			{
				_logger.LogWarning("Character {CharacterId} tried to spend into stat(s) {Stats} that have no stat-sheet slot - ignored.",
					character.Id, string.Join(", ", unknown.Select(a => $"0x{a.StatId:X3}")));

				return;
			}

			var updated = new Dictionary<CharacterStatId, uint> { [Pool] = (uint)(available - spent) };
			foreach (var credit in credits)
				updated[(CharacterStatId)credit.StatId] = (uint)(current[(CharacterStatId)credit.StatId] + credit.Delta);

			await _database.SaveCharacterStats(character.Id, updated);

			// Retail's order: each skill, then the pool less that skill's points, one pair per credit - a three-skill spend
			// is skill, pool, skill, pool, skill, pool. The pool is the one the client knows: retail restates the spend
			// against its own last restatement, which leaves out the progress points no snapshot has carried yet.
			// [V2: Captchabarb_rogue-barbarian_create_level1-10 frame 59886, 190 -> 130 -> 70 -> 10 over Climbing, Hiding, Runspeed]
			var told = Told(client, available);
			foreach (var credit in credits)
			{
				var stat = (CharacterStatId)credit.StatId;
				if (DynelMirrored.Contains(stat))
					await WorldIir.Send(client, StatCodec.Build(StatIirs.ForCharacter(character.Id, credit.StatId, updated[stat], StatIirs.WorldObjectEnv)));

				await WorldIir.Send(client, StatCodec.Build(StatIirs.ForCharacter(character.Id, credit.StatId, updated[stat])));
				told = told > (uint)credit.Delta ? told - (uint)credit.Delta : 0;
				await WorldIir.Send(client, BuildPool(character.Id, told));
			}

			_logger.LogInformation("Character {CharacterId} spent {Spent} skillpoint(s) on {Skills}; {Remaining} left.",
				character.Id, spent, string.Join(", ", credits.Select(a => $"{(CharacterStatId)a.StatId} +{a.Delta}")), updated[Pool]);
		}
	}
}
