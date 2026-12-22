# Environmental damage — falls, hazard volumes and the death penalty

The damage the world deals, as opposed to the damage a creature deals through `CombatResolver`. Fall damage and
lava are one piece of plumbing: a non-combat damage source.

`EnvironmentService` owns the decisions and reaches the wire only through `IEnvironmentOutbound`. It is driven
from the **`CharDCMove` handler**, not the world tick, because both triggers are edges on the player's own
position stream: a fall's size is known only on the record that reports the landing, and a hazard's own
client-named trigger is `playerenter` — the crossing, not "being inside".

## The wire form: `StatDamageIIR`, environmental variant

Retail sends environmental damage as a `StatDamageIIR` (`0xE9F24184`) with a **different grammar** from the
combat one, which is why `StatDamages.Environmental` is its own value factory beside `StatDamageCodec`:

```
[subop][class][target][env=0][u32 amount][0][0][0][u32 statId][u32 0][i32 -amount][u32 school][0 ×9]
```

| difference | combat form | environmental form |
|---|---|---|
| first word | the target's resulting health | the **damage magnitude** (the delta is exactly its negation) |
| count word | `2` | `0` |
| caster / spell tail | class marker, caster handle, effect idx, spell id, trailing `1` | **all zero** — the world is not an entity |
| school | 0–10 (`DamageSchool`) | **12**, outside the combat range |

That the first word is a magnitude and not a resulting value is proven by consecutive falls: in
`chat-annotated-3` three falls seconds apart carry 50994 → 14076 → 219125, which cannot be a health track
(nothing heals 2050 health in 7 s, and the second record's own delta implies a start the first contradicts).

**No `DamageResultIIR` accompanies it** — a fall renders no floating combat number. Do not pair this with
`SendDamageNumber` the way the melee path does. [V3: CombatDamageCodecTests.EnvironmentalDamage_IsByteIdentical]

## Fall damage

Detection needs no physics: the client says whether it is off the ground in every move record. `flag1` clears
`NoAccelerationVector` while airborne, because it starts sending an acceleration vector the instant the character
leaves the ground. `EnvironmentService` is an edge detector over that bit.

The `Airborne` bit (`0x40`) is **not** the test, despite its name: measured across the fall captures it is set
only while the character is rising (`flag1` `0x42`) and clears for the descent (`0x02`), so keying on it misses
every fall that starts from a ledge rather than a jump — which is most of them.

Damage is **a fraction of max health**, not a flat number — see `FallDamage` for the full derivation over all 28
corpus events across four characters whose pools span 263 to 8241.

**What it is a fraction of is the client's own reported impact speed, squared.** The move record that
lands carries the vertical velocity; `EnvironmentService` keeps the fastest downward one seen during the airborne
run, and that is what the law is applied to:

```
damage = maxHealth × 0.00067221 × (v² − 13.96²)          v = impact speed, world units per second
```

The **fallback**, for a landing whose move carried no velocity block, is the same law in the other unit, applied
to the drop measured from the airborne run's **apex** (seeded with the last grounded height, so a step off a ledge
— which has no rising samples at all — still measures from the top):

```
damage = maxHealth × 3.8% × (fallDistance − 3.08)
```

**Two things about that switch, both easy to get backwards.**

- It is **not** a new trust assumption. The server's own drop is reconstructed from the client's position stream,
  so the velocity in the same packet is the *same source*, one field over — and without the ~200 ms sampling loss
  that costs a fraction of a unit at each end and dominates a 4-unit fall. Over the corpus's 34 paired falls, `v²`
  explains the damage at **r = 0.957** against the sampled drop's **0.625**, and the median error is 21% against
  40% (the drop refitted on this same corpus, i.e. its best case).
- The law is fitted **in v², never converted to height**. Height needs a gravity, and gravity can only be measured as `v²/2h` against the sampled drop — the
  very quantity being replaced (p10 7.6 / median 19.3 / p90 36.2 over the deep falls). `frac = a(h−h₀)` and
  `frac = A(v²−V₀)` are the same model with gravity absorbed into the slope, so fitting in `v²` never needs it.
[V3: FallDamageTests.SpeedLaw_BeatsTheHeightLaw_OnTheSameFalls]

The debuff that rides with it comes from a two-tier ladder, applied atomically with the damage:

| tier | spell | duration | stat effects |
|---|---|---|---|
| **Bruised Body** | 3744225 | 5 s | none at all — a pure marker |
| **Broken Bones** | 3745876 | 10 s | Evade Chance −5000, Casting Concentration −800 |

Both ship in `faolan.sql`, so applying them through the ordinary buff path gets their effects for free. The tier is chosen from the damage as a fraction of the pool, which separates the observations where raw
fall distance does not. [V3: FallDamageTests.DebuffTier_ReproducesEveryCorpusObservation_ExceptTheOneInversion]

## Hazard volumes

A hazard is a region that hurts or kills on entry. The **geometry is client data** — imported from the RDB
bounded-area table into `MapRegion`, exactly, with no tolerance — while the **behaviour is ours**. That split is
structural rather than a convention: `MapHazard` is a **1:1 side table on the region** carrying only
`EffectSpellId` / `Damage` / `Lethal`, so importing a volume's geometry does not imply it is a hazard and the other
hazard families can be imported as inert volumes. Full evidence, format and the survey of everything else in
that table: [`docs/rdb/bounded-areas-1000053.md`](../rdb/bounded-areas-1000053.md).

The decoded case is lava, whose whole sequence the annotated capture shows end to end:

1. apply spell **3773837 "Incineration"** (3000 ms) — the word the player's own annotation used
   (`got incinerated by lava`). Distinct from the `Incinerate (1..5)` family, which is a Herald of Xotli ability.
2. the player dies — with **no `StatDamage` at all**, which is why `Lethal` is its own column rather than
   "damage ≥ health".
3. a **death penalty** lands (below), then a respawn teleport.

Containment is a point-in-polygon walk with a Y-range and AABB pre-filter. The AABB is only a reject filter: the
volumes are concave ribbons tracing a flow, so their bounding boxes cover a lot of safe ground.

## Traps

A trap is a world object that kills a player who **sprints** past it, with its own spell and a flash of its particle
effect. Traps are listed in `WorldTrapCatalog`, and `WorldTrapService` springs them from every accepted move
(`EnvironmentService.OnPlayerMoved`). The one decoded is the Black Pyramid's decapitation trap (server script
`halloweendecaptrap`), the "XX Coin" (world object 3300321870) in the floor of the first corridor on map 3027. Its
first victim is the slave of the 19443 scene in [`quests.md`](quests.md).

One capture shows it fire on a player, 12.6 s after it killed the slave:

- **The player was sprinting.** Their move 4.68 units from the coin, with sprint on (move flag `0x3A`, speed 8.5),
  brought the hit 73 ms later. The sprinting move before it, 6.37 units out, did not. The same player later ran
  straight across the coin at ordinary speed (flag `0x1A`, 5.3; samples 4.02 and 3.95 units either side) and nothing
  fired. The trigger is a 5.5-unit cylinder, between those two bounds, and it fires only on the server's granted
  sprint state (`IsSprinting`).
- **The hit is the slave's:** a `StatDamageIIR` with the player as their own caster, for five times their health
  pool (death reason 10, magnitude 33, Decapitation 3976932), then a `GameActionListIIR` `CastNano` of the same
  spell on them. From there the death is the ordinary one (pose, release screen, death penalty), which the death
  tick sends once the health is zero.
- **The flash** is `SimpleDynelVisualChangeIIR` `StartParticleEffect` 0x4CA5AB at attractor 35 on the coin, to
  everyone near it, and its stop 2.0 s later, the same both times it fired. It fired twice 12.6 s apart, so it rearms
  within that; we rearm it as its flash ends, separately in each instance of the map.
- A `.godmode` player is not sprung.

## The death penalty

**The tiers stack — they are not one debuff that escalates.** In `chat-annotated-4` the playfield reload at
20:24:36 bulk re-applies the surviving buffs with their remaining durations, and **Death Penalty 1**
(1,261,960 ms left of 1,800,000) and **Death Penalty 2** (1,775,260 ms left) are in the same batch — two
independent countdowns from two separate deaths. The lava death then adds **Death Penalty 3** on top.

So the "tier" is just how many penalties you already carry: your Nth concurrent one is the spell named
"Death Penalty N" (2544 → 2543 → 2542, all 30 min). Nothing tracks a death counter — the live buff set *is* the
counter, which is also why the penalty fades on its own as each stack lapses. All three rows carry the same
per-stack effects: Magic Damage Modifier −100, Damage Multiplier −1, Damage Mitigation −100.

Retail applies the new penalty **atomically with stripping every other buff** (one batch at 20:24:08 carries
the `Death Penalty 2` apply and the end-twins of all four buffs the player held). So in `TickPlayerDeaths` the
apply must come after our own death-strip, or the strip removes the penalty it just granted.

A fourth death inside 30 minutes adds nothing — there is no "Death Penalty 4" anywhere in the corpus.
[V3: DeathPenaltyTests.FourthDeath_AddsNothing]

## Knockback

Not environmental strictly speaking — it is a combat effect — but it lands in the same place: the server moves the
victim without the victim asking. `KnockbackService` sends it, for NPC and player victims alike.

**There is no knockback message.** The displacement is a `MoveTaskIIR` in **mode 0x05**, a *forced move*, addressed
to the victim's own handle:

```
[u16 0][from vec3][0x05][0x00][3 floats 1.0, 1.0, 0.0][anchor vec3][to vec3][0x00]     65-byte body
```

The corpus holds 918 of them, every one with the same three floats; the first is the slide's duration, 1.0 s
[V3: KnockbackTests.ForcedMove_IsByteIdenticalToTheCapturedKnockback]. `anchor` equals `from` in all of them.

### The sequence

Retail's knockback is five records, the same across the 15-17 barbarian capture's Clobbers on pirates, snakes and
apes and the bearshaman captures' player victims:

| when | record | to whom |
|---|---|---|
| 0 | `StopIIR` at the spot it stands | NPC victims only: ends the walk in flight |
| 0 | the forced `MoveTaskIIR`, `from` → `to` | |
| 0 | `BehaviorControlCenterIIR` Transition: the **stagger** | the animation it slides in |
| +0.35 s | `BehaviorControlCenterIIR` Transition: the **recovery** | it gets back up (p10 0.31, p90 0.41 s) |
| +1.7 s | `SetPosIIR` at `to` | player victims only (1.68 and 1.77 s in the two captures) |

An NPC victim is never pinned with a `SetPosIIR`, and a pin sent with the slide makes the client snap the victim
to the destination at once: the warp. Without the stagger the client slides a standing model. Both behaviour
records ride slot 1 at seq 0x0004 with args `{f1 action, f3 counter, f5 8, f6 0, [f12 activation]}`; the counter is
the victim's next command number (an NPC's swing counter: abort 21, stagger 22, recovery 23 in frame 4020). Each is
byte-exact against a retail record [V3: KnockbackSequenceTests.HumanoidStagger_IsByteExact]
[V3: KnockbackSequenceTests.HumanoidRecover_IsByteExact]. The actions are the victim's skeleton's
(`NpcBodies.KnockbackActions`), because the client plays an action only from its own skeleton's family:

| body | stagger | tail lead | recovery | recovery activation |
|---|---|---|---|---|
| humanoid (and every player) | 41938 | 0 | 41376 | 317 |
| creature rig | 87968 | 4 | 214200 | 96 (modal; spread) |
| quadruped | 215380 (activation 59) | 0 | 215377 | 180 |

[V3: KnockbackSequenceTests.CreatureStagger_IsByteExact] [V3: KnockbackSequenceTests.QuadrupedPair_IsByteExact]

The same instant also carries buffs: **"Knockback immunity"** (4784832) on a player victim, and **"Successful
Knockback"** (`0x10B1A6`) on the attacker as a self-marker. Both are sent. Retail also aborts the victim's action in
flight (its swing record again under seq 0x0007), sends `Recently Impaired` and `DispatchAddSpellResistance
[0x1AB][0x64]` on a player victim, and a `Mount = 0` stat update on every victim; none of those are sent.

A knocked-back NPC is down until it is back on its feet (`WorldEntity.KnockbackHoldSeconds`, set from
`KnockbackActionSet.DownSeconds`): it neither moves, swings nor casts, and a cast it was winding up is called off. The
down time is the median delay from the forced move to the victim's first move or new seq-4 behaviour (attacks
included) over the captured NPC knockbacks:

| Body | Knockbacks | Median down time | Held for |
|---|---|---|---|
| Humanoid | 584 | 4.03 s (clustered 4.03-4.07) | 4.0 s |
| Creature rig | 129 | 2.07 s | 2.0 s |
| Quadruped | 77 | 2.02 s | 2.0 s |

[V3: KnockbackSequenceTests.NpcVictim_GetsStopSlideAndStagger_AndNoSetPos]

A rooted creature (`WorldEntity.Rooted`, the Flesheater) is not knocked at all: the corpus has no move record of any
kind for a Flesheater handle, so it is neither shoved nor put down and keeps fighting from its spawn
[V3: KnockbackSequenceTests.RootedVictim_IsNotKnocked]. No capture shows a knockback landing on one, so we send no stagger either.

### Distance and direction

The distance is the victim's: an NPC slides **1.80** (611 of the 636 that move; 25 slide 0.60 and 236 more stagger
in place), a player **3.00** (33 of 48, from NPC and PvP attackers alike). The push runs along the
**attacker→victim ray**: in `annotated_3`'s inbound knockback from a Wharf Rat
[V3: KnockbackTests.ForcedMove_IsByteIdenticalToTheSecondCapturedKnockback] the attacker-to-victim distance goes
3.255 → 6.255, exactly the displacement, which a push along the attacker's *facing* would not have to do.

`KnockbackResistance` (0x040D) is read but its scaling curve is **invented**: no captured victim's value is known,
so no curve is derivable.

**What triggers it.** The finisher of a `knockback`-category player combo (see [`combos.md`](combos.md)), and the
GM commands `.knockback [distance]` and `.areaknockback <distance>`. Which NPC attacks knock a player back is not
wired.

## Scope

Only the lava hazard family is imported, plus the one trap above; the other hazard families the client ships (other
traps, spikes, drowning, poison fog, …) have no wire evidence for what they do.
