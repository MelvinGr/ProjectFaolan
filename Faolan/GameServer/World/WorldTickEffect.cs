namespace Faolan.GameServer.World
{
	/// <summary>
	///     A wire-visible result of a world tick, returned by the tick for the caller to broadcast.
	/// </summary>
	/// <remarks>
	///     It keeps the model network-free: the tick mutates state and reports what happened, and the caller turns each
	///     effect into the right packets.
	/// </remarks>
	public enum WorldTickEffectType
	{
		NpcRespawned, // a dead NPC's respawn timer elapsed; it is alive again at its spawn point (re-render it)
		NpcCorpseLootDropped, // an NPC just died; drop its loot bag as a separate dynel beside the body, which is what retail does in the death's own burst
		NpcCorpseFaded, // the body has lain there for CorpseFadeSeconds; fade it out for viewers (n3ToClientFade)
		NpcCorpseQuit, // ...and CorpseQuitDelaySeconds later, drop the corpse handle for viewers (n3ToClientQuit)
		NpcCorpseRemoved, // a NoRespawn corpse finished the sequence above; take the entity out of the zone entirely
		LootExpired, // a loot bag's lifetime elapsed (despawn it for nearby players, then remove it from the zone)
		NpcAttack, // an aggroed NPC (Entity) swings at a player (Target); the listener applies damage + pushes vitals
		NpcMove, // an aggroed NPC (Entity) stepped toward its target player (Target); broadcast its MoveTask transform
		NpcEnterCombat, // an NPC (Entity) just engaged a Target; broadcast the combat-mode stat (draw weapon) and the aggro (HateList/ThreatLevel)
		NpcExitCombat, // an NPC (Entity) disengaged (leashed / lost its target); broadcast the combat-mode stat so it sheathes, and release its aggro on the player it engaged (Target)
		NpcAggroReleased, // an NPC (Entity) is done with a player (Target) it had engaged, by its own death or theirs, or as one of several at the end of a fight: release its aggro on that player - no sheathe
		NpcHatesPlayer, // a player (Target) came onto an engaged NPC's (Entity) threat list: tell that player's client
		NpcFaceTarget, // an engaged NPC (Entity) arrived in attack range of its Target: bind its facing to the Target (mode-8 MoveTask) so it turns as the Target moves
		NpcStopped, // an NPC (Entity) ended its move; broadcast its StopIIR (final position and facing)
		NpcCast, // a caster NPC (Entity) casts a spell at a player (Target); the caller sends ApplySpell and applies damage
		NpcCastAttackBegin, // a creature (Entity) starts its kit's cast attack at a player (Target): the Magic:Attack begin
		NpcCastAttackComplete, // ...and the cast lands: the Magic:Attack complete and the damage, naming the ability
		NpcInstantCast, // one of the casts a creature (Entity) makes at every player at once (Entity.InstantCasts), at this player (Target): its begin, complete and hit together
		NpcChannelPulse, // a cast still being channelled lands its pulse (CreatureCastAttack.ChannelPulse) on the players round it
		NpcBuffPulse, // the buff a cast put on its caster lands its pulse (CreatureCastAttack.BuffPulse) on the players round it
		NpcAuraPulse, // a creature's aura (CreatureKit.Aura) lands on the players round it: the health records alone, no cast
		NpcExecutionStrike, // a creature (Entity) reached the target its mark landed on (Target): the finisher's hit, and the kill it makes
		NpcExecutionLapsed, // ...or the mark ran out, or its target died or left, before the finisher struck: the mark's end, no hit
		NpcCastAttackAbort, // ...or it is called off before it lands (the caster disengaged or died): the Magic:Attack abort to the player it was aimed at (Target)
		NpcSummonMinions, // a creature (Entity) engaged a player (Target) for the first time this life: spawn its kit's minions on that player
		NpcIdleSteps, // a creature (Entity) has steps of its idle routine waiting (Entity.IdleSteps): its cast on itself, its turns, or the pull that ends them
		BossScriptSteps, // a raid boss (Entity) has script steps waiting (Entity.BossSteps): its lines, its waves, the reset or death that ends the fight
		NpcPatrol, // a patrolling NPC (Entity) should re-issue its patrol route so it keeps walking its loop
		NpcFollow, // a companion NPC (Entity) stepped toward the player it follows (Target); broadcast its MoveTask, ungated because this is not combat
		NpcAmbientAnimation, // the NPC (Entity) performs one of its creature's ambient idle animations (Entity.Presentation.AmbientAnimationPicked): a BehaviorId.Emote record
		NpcSatDown, // the NPC (Entity) sat down on the ground to idle: its seated animations follow
		NpcStoodUp, // a seated NPC (Entity) got up, to walk or to fight: the stand-up transition and an idle assert, ahead of whatever moves it
		NpcAnimationCut, // a move or a fight ended the NPC's (Entity) ambient animation before its length was up: an idle assert
		TimedDespawn, // a summon with a lifetime (Entity) ran out of time; fade it for nearby players and remove it (the Frozen Hatred fatality pet)
		PetAttack, // a pet's swing at the mob it is assisting its owner against (Target); the hit is credited to the owner
		EncounterBark, // a scripted-encounter lure (Entity) noticed an approaching player (Target) at its bark radius - cry for help once
		EncounterTrigger, // a player (Target) closed to the lure's (Entity) trigger radius - swap the lure for its boss
		EncounterReset, // a scripted-encounter boss (Entity) is gone; put its lure back where it stood
		NpcShieldRose, // the NPC's (Entity) directional-combat shield rose changed - it engaged, or the shift timer moved a guard to another arc; broadcast the CombatShieldIIR
		NpcChatter, // an ambient bystander bark: the NPC (Entity) local-says a random RenownBystanderLovers line to nearby players (chat server), purely cosmetic
		NpcGreeting // a detection bark: the NPC (Entity) noticed a player (Target) arrive and greets them by name - a `sendtell`, so it goes to that player alone
	}

	/// <summary>
	///     One tick effect. <c>Target</c> is the attacked, chased or aggroed player for NpcAttack, NpcMove and
	///     NpcEnterCombat, and null otherwise.
	/// </summary>
	public readonly record struct WorldTickEffect(WorldEntity Entity, WorldTickEffectType Type, WorldEntity? Target = null);
}
