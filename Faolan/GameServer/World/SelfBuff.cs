using Faolan.Core;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Spawn;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     A timed buff a creature's own cast has put on it (<see cref="CreatureCastAttack.BuffCentiseconds" />), as every
	///     viewer is told of it: by its apply record, and by the creature's spawn record for whoever streams it in later.
	/// </summary>
	/// <param name="AppliedMs">When it went on, on the server's uptime clock (<see cref="ServerUptimeClock.Milliseconds" />).</param>
	public sealed record SelfBuff(uint SpellBaseId, uint DurationCentiseconds, ulong AppliedMs)
	{
		/// <summary>It takes every hit on its holder (<see cref="CreatureCastAttack.Shields" />).</summary>
		public bool Shields { get; init; }

		/// <summary>The apply record: the creature its own caster, at its own level.</summary>
		public byte[] ApplyRecord(uint self, uint level)
		{
			return MagicBuffCodec.Build(new MagicBuffIIR(self, 0x00, SpellBaseId, MagicBuffIds.FormApply, self, MagicBuffDataCodec.Build(
				MagicBuffDatas.Apply(SpellBaseId, DurationCentiseconds, ServerUptimeClock.ExpiryAt(AppliedMs + DurationCentiseconds * 10UL), level, casterIsPlayer: false))));
		}

		/// <summary>The buff as a spawn record sent at <paramref name="nowMs" /> states it; null once its time is up.</summary>
		public ScaffoldBuffGroup? InSpawn(uint self, uint level, ulong nowMs)
		{
			var elapsed = (nowMs - AppliedMs) / 10;
			if (elapsed >= DurationCentiseconds)
				return null;

			return new ScaffoldBuffGroup
			{
				SpellId = SpellBaseId,
				Records =
				{
					new ScaffoldBuff
					{
						Stamp = (uint)(AppliedMs / 10),
						TimerTotal = DurationCentiseconds,
						TimerRemaining = DurationCentiseconds - (uint)elapsed,
						CasterLevel = level,
						TargetHandle = self
					}
				}
			};
		}
	}
}
