# Combat: the BehaviorControlCenter ack protocol (armed + unarmed)

Armed and unarmed swings work in-client; equip-state decides which protocol the client speaks. Golden tests:
`BehaviorAcksTests` (byte-exact against `Captures/Stihetfv_soldier-conqueror_login_combat_armed-and-unarmed.pcapng`).
See also `docs/re/quests-and-combat.md`.

## The Interact request (0x642CD3D6 upload)

`[bodyLen u32][subop][0000C350][instance][seq u16 = 0003][behaviorId u32][argsLen u32][args][tail]`

- `behaviorId` names a command in the client's own classmap — `BehaviorId` carries all 34 under the client's
  names, and the full grammar (including the one phase that carries an extra word here) is
  [behaviorcontrolcenter-grammar.md](../re/behaviorcontrolcenter-grammar.md). The ones this page is about:
  **0x0F Combat:Melee** (armed swing), **0x10 Combat:Ranged** (bow or crossbow shot),
  **0x11 Combat:Unarmed** (empty main hand; behavior TypeIds 1089xx),
  0x09 Equip (see `docs/subsystems/inventory.md`), 0x2E SwapAlternateEquipment, 0x16 UseCharacter (talk),
  0x12 UseDynel. `CombatService.SendNormalAttackResponse` is our name for the armed-swing reply; the client
  calls the command Combat:Melee.
- args protobuf `{TypeId, Mode, Category, Field6, ...}` - **Mode is a monotonic per-session action
  counter** across all BCC interactions.
- Attack tails end with the **direction-ability id** (769094/769095/769099 = Normal Attack Left/Right/
  Front - the 0x2052-granted abilities); the swing target rides `args.SpellTarget.TargetHandle`.

## The ack rules (capture-proven)

1. **Every behavior request gets an echo-ack**: the request echoed with `seq+1` and **field 3
   (`commandqueue_server_id`) spliced into the args**, tail echoed + 12 zero bytes appended (`BehaviorAcks.EchoAck`).
   Field 3 is the **player's command number**, one server-owned counter per actor (`BehaviorCommandNumbers`), not
   the client's own id (field 2), which it matches on only 228 of 6,708 captured acks. Each new request's ack takes
   the next number (+1 on the actor's previous record on 8,730 of 9,214 acks), and so does a record the server starts
   on the player (a stance, the rest cast, a pickup gather, a vista; retail's seq `0x0010`/`0x0005`). A record that
   closes a command repeats that command's number: the abort (`0x0007`), the completion (`0x000F`) and the channel
   end (`0x000A`) carry the same number as the actor's previous record on 597, 396 and 258 of retail's, and a
   follow-up report (seq `0x0002`) hands the number back (1,024 of 1,069). `CombatService.CommandNumber` applies
   this: a report is answered under the number it carries, any other request under its command's number, assigned
   once so the ack, its relay to viewers and its closer agree. One counter for both kinds keeps a server-started
   record from taking the number of a client command still open.
   [V3: BehaviorCommandNumbersTests.AClientCommandKeepsItsNumber_AndServerRecordsShareTheCounter]
2. **Air swings (no target) get exactly that and nothing else** - armed and unarmed alike.
3. **Targeted armed hits** additionally get the result-block ack variant (the 81-byte block with the
   damage slot - on the wire scale, display x100, like `DamageResultIIR`'s - and the `0x06 000000CB` constant -
   `SendNormalAttackResponse`), then, **when the swing connects**, the target's vitals application and the
   `DamageResultIIR (0xFEC4158A)`. The ack goes out at once; the hit follows by the request's own `activation_time`
   (CommandMessage field 12, centiseconds), as a bow shot's does: over 6,939 armed and unarmed hits in four captures
   the median delay is 1.0 times it (52 -> 0.52 s, 64 -> 0.64 s, 112 -> 1.12 s). A cleave's secondaries, a combo
   finisher's spell and a hit on a breakable object land at the same moment (`CombatService.LandAtImpact`); a finisher's
   stamina is spent at the ack. A finisher the client's early report aborts does not land
   [V3: MeleeImpactTests.AnEarlyReport_AbortsTheSwing_WhichDealsNothing]. The client applies the ack's damage itself and skips a `DamageResultIIR` whose attacker
   it can see, so a death sent with the ack overtakes the killing hit.
   [V3: MeleeImpactTests.AHit_LandsWhenTheSwingConnects_NotWithItsAck] No `EnergyIIR (0x40749B8A)` follows: it carries the sprint
   pool, not stamina, and loading a stamina value into the client's pool empties the sprint bar (`EnergyCodec`).
4. **Targeted unarmed hits** get the same result-block ack under their own behaviour id, `0x11`, in place of the
   echo-ack, with the request's direction ability echoed in middle word 5 (`SendUnarmedAttackResponse`; 1-5 ranger
   fr6947 -> fr6949: Overhead 769099, result type `0xCB`), then the hit when the swing connects, as an armed one.
   The result's K2 word (after the damage) is 3, not the melee 2: all 5,678 results in the corpus's `0x11` acks
   carry 3, player and NPC alike. Every captured unarmed request (744) names a direction ability; one that names
   none gets the air-swing echo-ack and a logged warning rather than an invented hit.
   A completion report (seq `0x0002`) that follows is answered with the seq-`0x000F` completion, re-sending the
   ack's tail, as for a combo finisher (fr6966 -> fr6971; `BehaviorAcks.ComboCompletionAck`).
   [V3: BehaviorAcksTests.UnarmedHitAck_MatchesRetail]
   A punch's damage is a per-level table of measured anchors, interpolated between
   them (`CombatResolver.ResolveUnarmedDamage`), and then meets the defender's shield rose like an armed swing.
   Retail's punches at one level are one number times a rose step - x1.2 unguarded (outcome `0x16`), x1.0, x0.67,
   x0.34 - so each anchor is the rose-neutral one-shield value: 1.98 at level 1, 6.53 at 2, 8.46 at 3, 10.31 at 5,
   49.15 at 52 and 85.09 at 80. Outcome `0x8` (x0.25 on top of the rose step) and `0x1` (+3) are separate effects,
   not modelled. Levels 1-5 are melee classes and 52/80 casters; the 1-5 ranger's level-3 punch is 6.38
   rose-neutral (an unguarded 7.65), 25% under the barbarian's. A punch does not cleave: none of the 703 landed
   retail punches lists a second victim, where the corpus's armed swings list one on 31% of swings.
   [V2: multiclass_login_unarmed-punches_level1-80.tshark.json frame 161801]
   [V2: Character20035170_rogue-ranger_create_level1-5.tshark.json frame 6939]
5. **Bow and crossbow shots** (`0x10` Combat:Ranged) are answered with a pair, not one ack: a begin (seq `0x0004`)
   at once and a complete (seq `0x000A`) when the request's own `activation_time` has run, then the
   `DamageResultIIR` (school 2, Piercing) and the vitals application (`CombatService.SendRangedAttackResponse`). The
   client holds the draw until the complete arrives, so a shot answered with the begin alone leaves the ranger frozen
   mid-draw. The two records are one body under two seqs (`BehaviorAcks.RangedHitAck`): the result block echoes the
   request's middle words (the charge, word 0, and the direction ability, word 5), closes with the extra ranged byte,
   and states `K1` by direction (`0xC9` -> 2, `0xCA` -> 1, `0xCB` -> 3 on all 40 captured ranged results). A shot that
   reaches nobody is still a pair, with no result and the request's target dropped from the args; a combo shot sets
   bit 5 of word 2, states outcome 7, and its complete carries `anim_random`. Retail's complete lands 0.79 s after a
   plain shot (activation 81) and 1.32 s after a combo shot (activation 135). Every viewer gets both records too, not
   the generic relay's lone echo: retail sends a bystander the shooter's own begin and complete (5,254 and 5,125 such
   records in the dumps), and a viewer given the begin alone sees the shooter frozen mid-draw.
   The client can end a shot with a report (seq `0x0002`, the begin's args and the request's tail handed back) and takes
   no other attack or ability until it is answered (`CombatService.SendComboReportAnswer`). Retail answers by the melee
   finisher's rule: before the shot's `activation_time` has run since the request, the abort (seq `0x0007`, 57 of 57
   captured reports); after it, the shot's complete and then the completion (seq `0x000F`, `flags` 10 -> 14, 8 of 8).
   Both re-send the begin's result block, and state the begin's command number even when the client reported before it
   had one. An aborted shot does not land: no complete and no damage follow (0 of 49 aborted shots dealt the begin's
   damage, 511 of 512 completed ones did). Viewers get the abort but never the completion. A bow combo follows the same
   rule (17 reports in the 1-12 ranger capture, on Bleeding Puncture I, Piercing Shot I and Pin Down I): 6 early ones got
   the abort and 9 later ones the completion. Its abort is the begin with a fresh `anim_random` and nothing else changed
   (bystanders got 615 more). The other 2 came once `recharge_time` had run after `activation_time` (2.03 s for
   Piercing Shot I): the command has expired, and the answer is seq `0x000F` with the report's args unchanged and an
   empty result.
   [V3: RangedShotAckTests.AComboShotsLateReport_IsAnsweredWithTheCompletion]
   [V3: RangedShotAckTests.AComboShotsReportPastItsRecharge_IsEchoed]
   [V3: RangedShotReportTests.AReportPastTheRecharge_IsEchoedAfterTheComplete]
   [V3: RangedShotAckTests.ReportAfterTheActivationTime_IsAnsweredWithTheCompletion]
   [V3: RangedShotAckTests.ReportBeforeTheActivationTime_IsAnsweredWithTheAbort]
   [V3: RangedShotAckTests.AComboShotsAbort_IsItsBeginWithAFreshAnimRandom]
   [V3: RangedShotReportTests.AnEarlyReport_AbortsTheShot_ForTheShooterAndTheViewers]
   [V3: RangedShotAckTests.PlainShot_MatchesCapture]
   [V3: RangedShotAckTests.ShotThatReachesNobody_IsStillAPair_WithNoResultAndNoTarget]
   [V3: RangedShotAckTests.ComboShot_MatchesCapture_AndItsCompleteCarriesAnimRandom]
6. Equip moves (0x09) ack with the identity-block variant + a 0x201C record - `docs/subsystems/inventory.md`.

The `B2 90 80 5C 29 E6 27 CA` 8-byte sequence is the standard null-identity filler wherever an item
identity quad would go (behavior acks, the 0xF result block, 0x2052 grants).

## NPC death lifecycle (loot bag -> corpse fade -> respawn)

A killed NPC does not instant-pop. A weapon's killing hit sends no health update for the victim: its records are the
target drop, the death pose, the death BCC and then the hit's own `DamageResultIIR`, in one frame and in that order on
388 of 398 captured kills [V3: MeleeImpactTests.AKillingHit_SendsTheDeathThenTheNumber_AndNoHealthUpdate]. Any other
killing blow (a spell, a pet) pushes the `health=0` vitals first (`ApplyNpcDamage`). Either way
`CombatService.OnNpcKilled` `MarkDead`s the world entity (+ XP + kill quests) and plays the death anim via the
retail NPC-death pair — a **death-pose `MoveTaskIIR`** (0x96C46740, movement-type 0x06, freezes the corpse in
place) + a **death-behavior `BehaviorControlCenterIIR`** (0x642CD3D6, behaviorId 41877) on the dying handle
(`DeathSequence.Pose`/`DeathSequence.Bcc`, see below). The
world tick (`WorldState.Tick`) then drives the corpse sequence (`WorldEntity.TickCorpse` → `CorpseStage`) and,
independently, the respawn timer.

**A kill ends the dying mob's buffs.** Between the mob's target drop (`LookAtIIR`) and its death pair, every buff
on it gets its end twin (`BuffTickService.EndBuffsOnDeath`), sent to its caster and the viewers who see them. Retail
does the same in the killing frame: in the `1-5 priest of mitra` capture each Rebuke debuff (Spiritual Wrack) on a
mob that dies ends right after the deselect and before `LimboDeath`, instead of running out its 15 s. The client
does not drop a buff's visual when its holder dies, so without the twin the effect stays on the corpse.

**The bag is not the corpse, and the body does not pop.** Measured over 275 NPC deaths in 134 captures
(`--report corpse-timing`): the loot bag is a **separate dynel spawned in the same packet burst as the death**,
and the body lies **beside** it for another half-minute.
[V1: Faolan.Importer/Cli/ReportCli.CorpseTiming.cs]

| stage | when | what goes out |
|---|---|---|
| `CorpseStage.Drop` | **0.00 s** median (n=100 matched kills) | `LootBagFullUpdateIIR` for a **new** handle, at the corpse **+0.8 u on Z** (91 of 100 exactly `(dx,dz)=(0.0,+0.8)`) |
| `CorpseStage.Fade` | **30.72 s** median (n=229) | `n3ToClientFade` on the corpse handle, `fadeSeconds` **2.0** — invariant for `EntityClass.Character` across all 229; a loot bag's is 3.0 |
| `CorpseStage.Quit` | **33.18 s** median (n=228) | `n3ToClientQuit` on the corpse handle |
| bag expiry | **300 s** unlooted (4 bags, 299.8–300.2) | the bag's own `n3ToClientFade` + consumed-visual (`BroadcastEntityFade`) |

The quit is measured **from the fade**, not as "the first quit after the death". A dead entity is still
interest-managed — walk away from a body and it quits, walk back and it re-spawns — so the first quit is often
that one. Reading it that way leaves the median at 33.18 s but drops the minimum to 6.96 s, which is the tell.

1. **loot drop** (`NpcCorpseLootDropped` → `LootBroadcaster.DropCorpseLoot`) rolls the drop and spawns a
   separate loot bag (its own handle, via `SpawnLootBagAt`). The bag lives/loots/expires independently (a
   `ForLoot` entity, tick-expired) and survives the NPC's respawn; reusing the NPC handle for the bag would pin
   the respawn to the death spot. A kill with nothing to give leaves no bag at all.
2. **corpse teardown** (`NpcCorpseFaded` → `BroadcastCorpseFade`, then `NpcCorpseQuit` →
   `BroadcastEntityDespawn`) fades and then drops the body, long after the bag landed.
3. **respawn** (`RespawnDelaySeconds`, `NpcRoute.DefaultRespawnDelaySeconds`): revives the NPC at its spawn
   point and re-renders it (`NpcRespawned`, which re-adds the handle to the viewers' Known set).
   **Except** `NpcRoute.NoRespawn` creatures (summons, ambient pool members): they leave the world
   (`NpcCorpseRemoved`) when the corpse sequence ends instead of waiting out a timer they never use.

**A take that a full backpack refuses keeps the loot window open.** Retail answers a refused Take All with a
`FeedbackIIR` naming the client's own string LDB 100/113319468, "Your inventory is full!" (flag 2,
`Feedbacks.InventoryFull`), then an empty `LootRemoveItems`, and sends no close: the window keeps showing the loot,
and every further click gets the same two messages. That is 34 of 34 refusals in the level 18-20 barbarian capture
(one bag refused 28 times, 27 of them in a row at frames 100458-100576). A take that fits part of the bag gets the
same feedback between the granted item and a removal that lists only the granted slot (the level 10-13 barbarian
capture, frames 48090-48094). `LootService` returns each item that does not fit to its bag slot and answers the same
way; a refused drag gets the same answer, which is not captured.

**A respawn comes back on a new entity handle**, which is why it takes a moment to see. A handle is stable for
as long as an entity *lives* — the same one re-spawns at identical coords across interest churn — so the natural
test, `death(H)` then `spawn(H)`, looks right and finds nothing at all. The revived creature is a new entity with a
new id. The signal is the same creature reappearing at the dead one's spawn point:

| creature | playfield | observed intervals | |
|---|---|---|---|
| Brutal Pirate | City of Tortage (4020) | 149.9, 149.9, 149.9, 150.0, 150.2, 150.2, 150.2 (+ one at 157.3) | 7 agreeing kills across **2 unrelated captures** → **150 s** |
| Wild Cow | Poitain (2070) | 119.5, 120.0 | 2 kills, 2 captures → **120 s** |
| Wild Pig | Poitain (2070) | 119.9 (and one at 192.9 the client was out of range for) | one clean reading, agrees with Wild Cow |

**These are timers, and the proof needs no assumption about streaming range** (`--report respawn-interval`).
A spawn body arrives when the client is told, so a constant interval *could* in principle be one moment of the
player returning — except that the kills behind the 150 s cluster are **62 s apart inside one capture**. No single
delivery event can land at a fixed offset from each of several deaths spread over a minute, and the same cluster
also spans two sessions, which share nothing. (A player-position "was the client watching" gate does not work:
judged against a fixed 100 u radius it rejects every clean 150.0 s pirate and accepts a wandering Panther.)
[V1: Faolan.Importer/Cli/ReportCli.RespawnInterval.cs]

**What selects 120 vs 150 is not decidable from the corpus, and not for want of harvesting.** The two measured
creatures are a beast in Poitain and a humanoid in Tortage, so creature identity and playfield are perfectly
confounded; nine attributes survive the cross-tab (map, level, health, community, superfamily, npc_type, normalset,
race, monster_data) and only `faction_id`/`profession_type` are eliminated, by being unset on both. Of the 251
kills that matched nothing, 151 never see that creature again in the dump and 89 more only see a re-streamed
handle. One capture would decide it: kill a Panther in City of Tortage and stand there three minutes — a beast
on the humanoid's map. `NpcTemplate` has no respawn column, and `NpcRoute.DefaultRespawnDelaySeconds` takes the
best-attested cluster (**150 s**) for everything.

**Do not re-derive this from "the client watched for N seconds and nothing came back."** That bound cannot tell
*no respawn* from *the client was out of range when it happened*, and it is wrong by a factor of five here: the
same capture that shows `Brutal Pirate 0xaa88` respawning at 150.0 s also contains a 334 s window in which it
"never returned". Only observed intervals count.
`[V0: what governs a creature's respawn interval — creature vs playfield are confounded in the corpus]`

`.delete [<handle>]` (GM, `DeleteCommand`): the durable removal — despawns the selected entity live and deletes its
`NpcSpawns` row(s) (`IDatabaseRepository.DeleteNpcSpawns`) so it never re-renders, unlike a plain live despawn
(`DespawnEntityForPlayer`, which comes back on relog). The tool for scrubbing captured import artifacts (phantom
players baked into the pcap). A
neutral named entity deletes every same-name row on the map; a faction mob only the rows at its spot.

Death trigger. A `health=0` StatUpdate alone does not drive the client's death state (verified in-client: NPCs
despawn with no anim and the player release screen never shows). **NPC death and player death use different
triggers** — decoded from
`NecroL80_..._casting-combat` (NPC) vs `AssassinL23_..._resurect`/`Stihetfv_..._beach` (player):

- **NPC death** = a **death-pose `MoveTaskIIR`** (0x96C46740, movement-type 0x06 — freezes the
  corpse where it fell) followed by a **death-behavior `BehaviorControlCenterIIR`** (0x642CD3D6) on the dying
  handle. In `NecroL80_..._casting-combat` every NPC kill carries exactly this pair and no
  `SimpleCharKilledBy` (validated by `DeathSequenceTests`). The death is identified by the
  BccIIR **envelope** — form **0x0004**, slot **0x0000001F**, a protobuf `08 <behaviorId> 18 <counter>
  28 08 30 00 60 <f12>`; the **behaviorId is creature-specific** (that creature's own death animation, harvested
  per `NpcTemplate.DeathBehaviorId`). Built by `DeathSequence.Pose` + `DeathSequence.Bcc` (byte-exact goldens),
  sent by `CombatService.OnNpcKilled` after the killing-blow vitals.

  The 272 captured death records settle the args fields: only `field5 = 8` and `field6 = 0` are constants —
  272 of 272.

  - **field3 is not a "death variant"**, it is the dying entity's own **behaviour counter**, which is what the
    protobuf schema calls it (`CommandqueueServerId`). It takes **40 distinct values from 2 to
    373**, and against the same actor's previous BCC record of *any* kind it is **+1 on 265 of 267**. The
    progression is visible inside one kill: an NPC's two swings carry 5 and 6, the abort of the second carries 6
    again, and its death carries 7. A constant (5 for an NPC, 3 for a player) is only the value the two golden
    captures happen to be at. `CombatService` passes the NPC's real counter —
    `WorldEntity.AttackSwingCounter`, the same one its swing acks already number themselves with.
  - **field12 is the death animation's length in centiseconds, and it is the creature's.** A single 240 for
    everything would give a beast's 1.0 s death animation 2.4× its own timing. Three of the
    four animations are invariant across every captured record of them — humanoid **240** (166/166),
    quadruped/beast **100** (32/32), the environmental one **300** (2/2) — so for those the animation and the
    creature say the same thing.

    **The demon/large-caster animation `17036` is where they come apart, and it settles the field.** It takes
    eight values over 52 records; resolving every actor against its own capture's spawns
    (`--report death-timing`) gives **22 creatures, 22 of which carry one value and none of which carries two**:

    | 120 | 160 | 176 | 220 | 240 | 280 | 360 | 592 | 816 |
    |---|---|---|---|---|---|---|---|---|
    | Moose | Wild Cow, Wild Pig | Striped Boar, Wild Boar | Necrotic Bomb | Harvester | ten casters/crawlers | Bat Demon, Corruptor | Enslaved Demon | Valley Yeti |

    Two families landing on one number each — both boars 176, cow and pig 160 — is not what noise looks like.
    Harvested per creature into `NpcTemplate.DeathActivationTime` (75 templates), with
    `DeathSequence.ActivationTimeFor` as the fallback for an un-harvested one.

    A zero field12 is dropped rather than harvested: 20 of the 186 humanoid records carry one, on five
    creatures, three of which carry nothing else — so a zero is some other state of the record, not a length.
    Those three keep NULL and fall back to the animation's 240.
  - **There is a fourth death animation, `128031`**, and it is player-only: two records, both on one
    character, both with field12 300. One of the two lands 8 s before that session's own annotation *"got
    incinerated by lava"* — inside the normal annotation lag — while the plain *"died"* annotation two minutes
    earlier maps to an ordinary 41877 death. So an environmental death appears to play its own animation. Two
    records is not enough to wire a rule on, and nothing selects it.
    [V0: what selects the 128031 death animation]
- **Player death** uses `SimpleCharKilledByUpdateIIR_t` (**0xB066AFC2**) — the "you were killed by X"
  record that drives the local release/resurrect UI, absent from NPC kills. Record:
  `[subop][0000C350][dyingHandle][00][01][0000C350][killerEndpoint]`, built by `SimpleCharKilledByUpdateCodec`
  (byte-exact golden). `PlayerDeathService.SendDeathScreen` sends it (along with the death-pose + death-Bcc) for the
  player before `DispatchValidResurrectionSpots`.
  Everyone else who has the player spawned is shown the death too (`WorldOutbound.RelayDeathToViewers`): a
  `LookAtIIR` dropping their target, a `PetIIR` remove for each pet they had out, the death-pose `MoveTaskIIR`, the `SimpleCharKilledByUpdateIIR` and the death
  `BehaviorControlCenterIIR`, without the release screen. The end records of the player's buffs reach the same
  watchers through `BuffService.SendBuffRemoval`, as the death strips them. Retail sends the capturing client exactly these about its
  groupmate, within a few milliseconds of the groupmate's own (5-10 group capture, frames 28143-28153 and
  100888-100889), and the groupmate's revive record when they respawn (frames 28391 and 100985), which `SendRevive`
  relays the same way. A character logging in dead is not shown dying again: others see the dead state from its
  spawn.

**Player death/resurrect is verified in-client.** Full flow: release window (`CharacterStats.bcc_state=29`) →
**instant** respawn (the `killerEndpoint` must be the actual mob, not the player's own handle, or the client's
ResurrectView goes into the 15s wave-respawn path — `ResolveKiller` + `WorldEntity.LastAttackerHandle`) → revive
(BccIIR 29→1 + vitals) → **relocate to the res point with no loading screen** via the revive
`IntendedTeleport`(0x10D27BC0)+`n3Teleport`(0x5A32F0D7) carrying the position + the live `Zone.PlayfieldToken`
(`RelocateToRespawnPoint` → `SendReviveTeleport`).
(The corpse object `TombStoneFullUpdateIIR_c` 0x0D80E7C9 is decoded but not used — the corpse lingers as the dying
creature, then a separate loot bag spawns.)

**Self-resurrection — the offer pair (`DispatchResurrectRequest`, s2c 0x2018).** A resurrection is not
pushed onto a player: it is offered and answered. The server sends

```
DispatchResurrectRequest [ID32 resurrector][u32 spellTemplate][u8 castSpellOnResurrect]   (ResurrectRequestCodec)
```

and the client replies on the GameCharAgent tier with `ResurrectMe(resurrectSpellID)` to accept or
`CancelResurrectionRequest(resurrectRequesterID, resurrectSpellID)` to decline. The spell id is a token that comes
back — which is why it need not resolve in any catalog for the exchange to work, and the one in the capture
(4841463) resolves in neither our tables nor this client's RDB.

The three field names are the client's own: its dispatcher (`FUN_004c0160`) reads them in order and asserts "stream
bad after `'i_cResurrectorID'` / `'i_nSpellTemplate'` / `'i_castSpellOnResurrect'`", then dispatches through vtable
slot `0x64` == `(0x18 + 1) * 4`.

**The offer is armed while the player is alive.** The corpus's single request is sent the instant a
Self-Resurrection Potion is used, by a player at full health who never died in that session — because that is what
the item does. Its tooltip is the specification: *"an option to resurrect themselves at the location of their death,
with 100% of their Health, Stamina and Mana restored. The potion must be consumed before the death occurs to have an
effect… The option to self-resurrect will persist until it is used."* So there is no prompt at use time (checked
in-client), and the death side of the exchange is not captured at all.

**The spell says how much it restores, and that is a whole content family.** `53183 AddSelfResurrectionSpell`
carries the spell to cast (field 88) and the restore percentage (field 188), lifted into
`Spells.SelfResurrectionSpell` / `SelfResurrectionPercent` by `RdbSpellImporter`. Sixteen spells carry it, and the
percentages are exactly the item tiers: the Potion 100, and Minor / Major / Exceptional 25 / 50 / 75 for both the
Elixirs of Resurgence and the Phoenix Bloods — plus the class abilities `Cheat The Reaper` (25),
`Undying Glory of Xotli` (25) and `Set's Life Spark` (100).

`PlayerDeathService` holds the armed offer keyed by character, not by connection, so it survives the zone change that
tears the world connection down — an option lost by walking through a door would contradict "persist until it is
used". It is not persisted, so it does not survive a server restart, the same narrowing the consumable cooldowns
have. Taking it revives **in place**, at the position the player fell, restoring the offer's percentage of
all three pools.

**Resurrection spots (`DispatchValidResurrectionSpots`, s2c 0x2024) — body fully decoded.** The body is a
reference position + a **list** of the points a player may revive at, built by `ValidResurrectionSpotsCodec`:

```
[refPos X,Y,Z][u32 (count+1) * 0x3F1]  then count × 41-byte records:
  [spotPos X,Y,Z][u32 spotType][u32 mapId][u32 0][u32 0][u32 0][u32 spotId][u32 restorationLevel][u8 0x00]
```

Three fields that look like constants are real, and all three are invisible when only the one spot of the death
case is sent — at count 1 a hardcoded `0x7E2` *is* the correct prefix and a single end-of-body `0x00` lands exactly
where the per-record one goes
[V3: DispatchValidResurrectionSpotsTests.ValidResurrectionSpotsBody_CountPrefixIsListFramed]:

- `0x7E2` is the **list count**, `(count+1) * 0x3F1` — the same list framing the guild lists use. The four values
  across the captures are exactly 2/3/4/8 × 0x3F1 for the 1/2/3/7-spot frames.
- the trailing `0x00` is **per-record** (stride 41), not one byte at the end of the body.
- the `0x0A` tail is **`RestorationLevel`** — the percent of max the point revives you at. Observed
  0x0A/0x32/0x64 = 10/50/100, and for all 21 spot ids in the captures the wire value equals the RDB
  `RestorationLevel` we import for that point, along with its map and position, to the byte
  [V3: DispatchValidResurrectionSpotsTests.ValidResurrectionSpotsBody_EmitsThePointsRestorationLevel].

The list is ordered **nearest-first** from the reference position (the client renders it in wire order). Proven
rather than guessed: the three 7-spot frames carry the *same seven points in three different orders*, each
ascending by distance from that frame's own reference position; ascending distance holds in 23/23 multi-spot
frames where ordering by id holds in only 16/23
[V3: DispatchValidResurrectionSpotsTests.ValidResurrectionSpotsBody_TwoSpots_MatchCapture_OrderedNearestFirstWhateverTheInputOrder]. `spotType` (0xC7A0 login / 0xC79E create-flow / 0xC79C once)
stays undecoded and is **not** a property of the point — point 790836 appears under both 0xC79C and 0xC7A0.

**Discovery = a banner, a re-send and an effect, verified in-client.** Walking near an undiscovered point sends
three things in the same frame [V2: Hoxxling_mage-heraldofxotli_login_gameplay.tshark.json frame 7862]:

1. a **`FormatFeedbackIIR` FIFO banner** — the toast the player sees (`RespawnPointDiscoveredCodec`,
   `typeFlags` = FIFO banner, footer 1, same framing as the area-name banner);
2. the **spots re-send** above, with the new point now in the list, so the release screen has it next death;
3. the **discovery effect**: a `GameActionListIIR` on the player's handle carrying a `StartParticleEffect` (0xCFF6)
   with attractor 35, angle 0 and a zero offset, so it plays on the player
   [V2: Captchabarb_rogue-barbarian_create_level1-10.tshark.json frames 12087 and 17755]. **Which effect is the
   point's own**, not a constant. Over the 49 discoveries in the corpus (19 points): 34 at 15 points name
   `special_rezzpoint_player`; 12 at the two Khemi festival points (5022445 Safe Zone, 5027440 Needle of Set) name
   the asset `special_rezzpoint_player.particleeffect`; and the 3 at the two guild-city points (3512713, 3529796)
   start no effect at all, only the banner and the spots list
   [V2: Captchabarb_rogue-barbarian_login_level27-29.tshark.json frame 88788].
   The RDB's `resurrectionpoint` element names no effect, so the choice is harvested per point
   (`RespawnPoint.DiscoveryEffect`, the `respawn-effects` module): "" where retail sends none, null where no capture
   discovers the point, and both send nothing.

The banner is sent with the **live** position to a **living** player and does not open the release screen (that is
`SimpleCharKilledByUpdateIIR`'s job). `PlayerDeathService.DiscoverNearbyRespawnPoints` drives all three.

The banner XML identifies its string by **`id=`**, not the `token=` every other feedback message uses:

```xml
<remoteformat id="218327236" category="100" key="KsATGOK`H%9l@@z[1mo," knubot="0">
  <parameter value="7;&lt;localized id=&quot;784237&quot; category=&quot;270&quot; ... &gt;" />
</remoteformat>
```

**A scan for `remoteformat token="…"` cannot find this message, and its absence is not evidence it doesn't
exist.** A token scan comes back empty, which reads as "retail sends no toast" and invites a theory (the client
toasting itself off the re-send, like `NewLevelIIR`) that only explains an artifact of the search. When enumerating
feedback, match `<remoteformat ` and read whichever of `id=`/`token=` is present —
across the captures 175 frames use `token=` and 8 use `id=` (message ids 218327236, 64771509, 23).

**No name crosses the wire**: the parameter is a nested `<localized>` naming the point by its own id under LDB
category 270 ("Water's Edge", "Secluded Cove", …), and the client resolves it — a point's name-string id IS its
point id. The nested `key` is the per-point key of that string. It is optional: a keyless banner renders
correctly in-client (verified on Conall's Valley 3711341, a point no capture covers), which matters because
captures only ever discover 784237/784238 — there is no key for the other 536 and no way to derive one. Feedback
keys are per-string constants, never per-send nonces: all 16 message ids/tokens across the captures carry exactly
one key each [V3: FormatFeedbackCodecTests.BuildRespawnPointDiscoveredXml_MatchesCapture].

Discovery radius is not capture-derivable: the two captured discoveries fire at 13.7 and 11.6 units, but that
is where the player had already got to when the server noticed — a floor, not the value. There is no radius in the
RDB either, so `RespawnDiscoveryRange` is a feel call (30). Both crossing tests (discovery + area banners) sample
on the **base tick**; on the 1 Hz regen accumulator they fire late and read in-client as a too-small radius.

## Melee cleave

A swing damages an area **in front of the attacker**, not just the selected target and not a ball around it.
Funcom's own quickstart: *"Your attacks deal damage in a small area **in front of you**. You'll always do more
damage to your primary target, but you should be mindful of other nearby enemies!"*, and the wiki's *"if you
can get two or more enemies in front of you, your attacks can hit multiple enemies"*.

`CombatService.ResolveSplash` (on the armed path; a punch does not cleave) picks the hostile, living NPCs inside that cone
— `CombatTargeting.CleaveTargets` selects them: within `DefaultCleaveReach` of the **attacker** and inside
`DefaultCleaveHalfAngleDegrees` of their facing, excluding the primary/players/non-hostile/dead, nearest first, capped
at `DefaultMaxCleaveTargets`. The armed swing lists them in its ack after the primary, as retail does (the block's target
list names the secondaries, see [`../re/behaviorcontrolcenter-grammar.md`](../re/behaviorcontrolcenter-grammar.md)),
and `CombatService.ApplySplash` then gives each its own `DamageResultIIR` and the full damage/kill lifecycle. Retail
sends a `DamageResultIIR` per secondary too, beside listing it in the ack.

**Only the secondaries the client named are cleaved.** A swing request's tail opens with the targets the client's own
swing met (`BehaviorTailScan.SwingTargets`), and the cone is intersected with that list. The client keeps a pending
entry per target it named and shows a hit number only for those (`AttackCommandBaseArmed_c::ReadStream`, 0x1151170):
a victim the server adds on its own takes the damage with no number over it. Retail's ack lists exactly the request's
targets on 1,290 of the 1,540 player swings that name or receive any, a subset on 185, and adds an unnamed one on 65
(32 of them to a request naming none) [V3: CombatTargetingTests.CleavesOnlyTheSecondariesTheRequestNames].

The cone is centred on the **attacker**, not on the target. A sphere around the selected enemy is the wrong
shape in a way a player feels: it cleaves into a mob standing behind the target and away from you, and misses
the one beside you the target happens to be far from. The facing comes from `2·atan2(qy, qw)`
([`../re/chardcmove-grammar.md`](../re/chardcmove-grammar.md)).
[V3: CombatTargetingTests.TheConeIsAroundTheATTACKER_NotAroundTheTarget]

**The secondaries take a reduced share.** Retail's ack states every victim's damage, the selected target first, so
the split reads straight off the wire. Over every multi-victim swing in the corpus and the local captures
(`--report melee-splash`):

| secondaries | swings | median per secondary (× primary) | middle half | `CombatResolver.SplashDamageFactor` |
|---|---|---|---|---|
| 1 | 1,475 | 0.52 | 0.38–0.68 | 0.50 |
| 2 | 331 | 0.37 | 0.27–0.54 | 0.35 |
| 3 | 61 | 0.29 | 0.17–0.41 | 0.29 |
| 4 | 11 | 0.17 | 0.13–0.32 | 0.25 |

[V1: Faolan.Importer/Cli/ReportCli.MeleeSplash.cs]

So each secondary takes **0.5 / √(secondaries)** of the swing (`CombatResolver.ApplySplash`), applied to the swing's
damage before the crit and the guard; each secondary then rolls its own crit and meets its own shield rose against the
swing's arc, which is why the spread around each median is wide and a secondary sometimes out-hits the primary. The
ratio does not move with the direction (0.45–0.55 across all five codes), and the primary does not take less on a
swing that also hits others (per attacker, its median against its single-victim swings scatters around 1.0).
The four-secondary row rests on 11 swings. The shipped tweak `Combat_{PvE,PvP}DamageReductionMainOnSplash` = 1 is not
this number: the client registers it and never reads it (`TweakGlobals`: reads=0 on both).
[V3: CombatResolverTests.Splash_TakesAShrinkingShareOfTheSwing]

The cone's reach and half-angle are the swing's own: `SwingReach` (4 u) and `SwingHalfAngleDegrees` (±50°), both
measured off retail's acks (see the swing's reach and arc below). No shipped number states either (the tweak table
carries no melee arc/reach entry — `TWK_Selection_Radius` 10 is targeting, not damage).

This is the flat "everyone in front takes the swing" half; the directional arc + per-direction shield
mitigation is the section below. The two are independent — the direction picks which of the *defender's*
guards you meet, the cone picks *who* you meet.

## Breaking a destructible object

A destructible (`DestructibleFullUpdateIIR`, class `0xC879`) is a world object, not an entity: the Pict Huts of the
Acheronian Ruins, the Mausoleum wall, the weak gates, the cocoons. A swing whose target handle resolves to one in
the player's zone goes to `DestructibleService` instead of the entity path. Retail's order, from ten hut swings in an
18-20 barbarian capture and two on the wall in a 15-17 one [V1: Faolan.Importer/Extractors/DestructibleExtractor.cs]:

| moment | what goes out, to everyone who sees the object |
|---|---|
| every landed swing | the swing's ack, whose result names class `0xC879` with words 0 and 1 around the damage (an NPC result carries 1 and 2; all 12 results on a destructible in the corpus) — `BehaviorAcks.DestructibleResult`; no `DamageResultIIR` goes to the attacker. Then `StatIIR` `HealthCurrent` with the object's new health |
| the first landed swing | after that stat, `LockedToChangedIIR` locking the object to the player, then the kind's Hit steps (18-20 fr75678/75683) |
| health reaches 0 | `StatIIR` `HealthCurrent` 0, `LockedToChangedIIR` to nobody, the player's `DestroyObject` goal, then the kind's Break steps (fr75712-75716) |
| `RespawnSeconds` later | the kind's Restore steps, then `StatIIR` `HealthCurrent` at full (fr77920; 10-13 fr9095) |

No `StatDamageIIR` goes to the watchers of a melee hit: the one capture of another player's swings on a hut (10-13
barbarian fr6877/6879, 7204/7208) carries the stat, the lock and the visual steps and nothing else. Every
`StatDamageIIR` on a destructible in the corpus is an ability or a spell (school 4 on the weak gate at 10-13 fr7555,
schools 7 and 10 for the necromancer).

A swing at a destructible may or may not name it in its args: the 18-20 barbarian's swings at a hut name
`0000C879 000044E2` (fr101559, fr101590), while the 15-17 barbarian's swings at the Mausoleum wall carry no target
(fr91605 select, fr91607 swing). A swing with no target lands on the selection when that is a breakable object.

Health is the spawn trailer's (current, max) pair (`WorldObjectGeometryColumns.HealthCurrentWord` /
`HealthMaxWord`) in wire units; a hut has 10000 and broke on its second swing (6721 + 5902), the Mausoleum wall 18500.
The combat model works in display units (an NPC's health is its wire `Life` / 100), so a swing's damage on an object
is scaled up by the health stat's display scale (`DestructibleService.WireDamage`) for both the ack and the health. The
visual steps are content, not code: the `destructibles` importer module harvests them per intact `GeometryAssetId`
into `DestructibleTypes` / `DestructibleVisualSteps`, taking each phase's modal sequence and the median restore time.
The Pict Hut (221312) is ChangeMesh to the damaged mesh plus a particle on the hit, the rubble mesh on the break, and
the intact mesh and its collision back on the restore, 60.2 s after the break over six rebuilds.

Eleven kinds were captured breaking (35 breaks), and four of them standing again: the hut, 229245 after 60.0 s, 14680 after
62.4 s (the median of seven, one at 39.2) and 150550 after 300.1 s. A kind with no harvested restore stays broken: the Acheronian weak gate
re-spawns broken more than 16 minutes after its break (10-13 barbarian, handle 0x76DE, fr7555 break, re-spawns
fr14073-32119), and in every 18-20 spawn of handle 0x44DF. With no zone reload modelled, it stays down until a restart.
Open work tracked in #60.

An ore vein is locked and released the same way when it is mined, and its intact mesh comes back a moment later; the
harvest skips a "break" that restores the object's own mesh. A break particle on attractor 0 stands at the object's own
position, in centimetres; the step stores no position and the server fills it in.

A broken object reaches a late viewer through its spawn alone; nothing follows it. The spawn states the object as its
Break steps left it (`LiveWorldObject.Look`, `WorldObjectLook`): `SetBaseAnim` sets the geometry record's resting
animation, `SetKdTree` the identity's collision mesh (field 1), `ChangeMesh` the mesh pair, and the health word is 0.
Built from the intact weak gate's row, that is the captured broken spawn to the byte (10-13 fr4543 intact, fr14073
broken; `DestructibleTests`). No broken spawn of a mesh-swapping kind was captured; the hut's folded `ChangeMesh` is
confirmed in-client instead: a player who leaves range and comes back while a hut is down sees it as rubble.

A Pict Hut can be hovered, selected and hit only while the player holds its quest, "Getting a Shaman's Attention"
(12879): without it the client shows no name and takes no target (confirmed in-client). The spawn carries the link
itself (identity field 8, `TemplateItemId` 3487993); retail's hut swings all come from a player holding the quest.

The first hit's lock holds until the object breaks, and nobody else can hit it meanwhile. No capture shows a lock
released any other way. Open work tracked in #61.

A standing breakable object blocks NPC sight: the baked collision is the map's static geometry and holds no dynel,
so aggro and call-for-help also test the eye-line against each intact breakable's bounding box (the row's local
`Bounds*` box at its position and rotation, `Zone.BreakableBlocksSight`), with the terrain check's three rays so a
cocoon-sized object hides nobody. A broken one no longer blocks.

**Shots and spells.** A bow or crossbow shot at an object gets its usual pair of records, the result naming class `0xC879`
with words 0 and 2 round the damage, then the hit as a swing's. A spell's hit goes out as a `StatDamageIIR` on the object in
place of the health stat, and nothing is applied to it. Then come the lock and the break. The reach is the weapon's 20 units
or the spell's own range, over the ground: the Eyes of Set hang 21.5 units up and were broken from 12.7 to 16.2 units off.
[V3: EyesOfSetTests.ABrokenEyesRecords_GoOutAsRetailSentThem] A spell's area does not reach objects.

A swing's reach is `DestructibleService.Reach`, the swing reach plus 4 u for the object's footprint, since a hut's origin is
its centre; it is provisional. Open work tracked in #59.

## The swing's own reach

The target handle a swing carries is the **client's**, so the server is the only thing that can bound a melee
swing. The division of labour is not symmetric with spells: the client range-checks a *cast* itself and simply
never sends an out-of-range one, but it always sends the swing (in-client: *"spells are checked client side, but
melee you can always do"*). The client enforces what its own data tells it; the server has to own what the client
does not.

`CombatTargeting.ResolveSwingReach(world, attacker, targetHandle, out distance)` is that bound, and it is the
one number the cleave uses (`SwingReach` **is** `DefaultCleaveReach`): two constants would let a swing land on
a primary the splash could not have touched. It returns `InReach`, `TooFar`, `NotFacing` or `TargetNotInZone`; the
caller answers every refusal as an **air swing** — the plain echo-ack a targetless swing already gets — rather than
dropping the request, because a silently refused action leaves the client waiting.

`TargetNotInZone` refuses too. You cannot hit what the attacker's zone cannot place, and passing it would only buy
a hit-react and a floating damage number for a hit `ApplyNpcDamage` then refuses anyway. The two
refusals are logged differently on purpose: too far is the player's doing, not-in-zone is a targeting/interest
bug on our side.

**Every melee path has to go through it**:

- the armed swing (`SendNormalAttackResponse`),
- the **unarmed** swing (`SendUnarmedAttackResponse`) — the only caller of `SendSwingDamage`, so without the
  check a bare-handed player could kill anything selectable at any distance,
- the **combo finisher**, which is a separate op in the inbound handler; `SendNormalAttackResponse` returns
  whether the swing landed and the finisher rides that, so a refused swing does not deliver the combo's spell.
  (The combo's *step* tracking still advances on a miss: the client counts the step it pressed either way, and
  desyncing the two ends would be worse.)

**The target must be resolved in the attacker's own zone instance.** `TryGetZone(MapId)` only finds the
**default** instance, and Tortage Island (map 4010) is `MapInstanceMode.Solo`: resolving through it misses, and an
unresolvable branch that falls open lets every swing pass. The symptom is a swing landing on a mob standing
untouched at its own spawn 21.3 u away, with its first move broadcast arriving only afterwards (the hit is what
aggroes it). `MeleeReachTests` pins the instanced case directly, including that map 4010 really is Solo.

**Reach and arc are measured.** Retail's ack says whether each player swing damaged the target the client named, so
`--report melee-facing` pairs every captured player swing (by its `commandqueue_client_id`) with its ack and reads the
player's facing off its uploaded `CharDCMove` and the distance and bearing to the target. Over the 151-dump corpus:

| distance to a target within 45° of facing | swings | damaged |
|---|---|---|
| 1.0–3.0 u | 5,608 | 96–99% |
| 3.0–3.5 u | 150 | 85% |
| 3.5–4.0 u | 71 | 82% |
| 4.0–4.5 u | 33 | 36% |
| 4.5–5.0 u | 15 | 40% |

| angle off facing, target 1–5 u away (read when the ack arrives) | swings | damaged |
|---|---|---|
| 0–45° (each 5° bin) | 5,839 | 94–98% |
| 45–50° | 33 | 88% |
| 50–55° | 31 | 29% |
| 55–90° | 103 | 20–44% |

So `SwingReach` is **4 u** and `SwingHalfAngleDegrees` is **±50°**. A target in reach but outside the arc is
`MeleeReach.NotFacing`, answered as an air swing like the other refusals. Selecting a target does not aim the swing:
when retail's swing misses an out-of-arc target, its ack lists no victim or only other mobs in front of the player,
never the target at zero damage, so this is geometry and not a miss roll. The hits that remain past 4 u and past 50°
are mostly chasing mobs, whose tracked position is the destination of their walk rather than where they stood. Retail
resolves an out-of-arc swing into the mobs in front instead; ours answers it as an air swing. Nothing shipped states a
weapon-dependent reach, and the corpus is too thin per weapon type to measure one.

**Contact.** Inside `ContactDistance` (1 u) the arc does not apply. The report's CONTACT-EDGE table takes the swings
more than 50° off facing and bins them by distance:

| distance (when sent) | swings | damaged |
|---|---|---|
| 0–1 u (four 0.25 u bins) | 51 | 44 (86%; 67–100% per bin) |
| 1.00–1.25 u | 25 | 7 (28%) |
| 1–2 u | 97 | 25 (26%) |

The drop falls inside the one 0.25 u bin at 1 u, and read at ack time it is the same (82% under 1 u, 28% at 1–2 u).
Position noise in the two tracked points would make the hit rate fade out over distance rather than step down at one
bin, so 1 u is an edge in the data, not the report's noise cutoff. By angle, targets under 1 u are hit behind the player
as well (the CONTACT table, by the angle when sent: 83–100% in every bin from 90° to 180°). The samples are small.

**Distances are on the ground plane.** Retail's reach and contact were measured in X/Z, so `ResolveSwingReach` and the
cleave measure them the same way (`CombatTargeting.IsWithinReach`): on a slope a 3-D distance would make our reach
shorter than retail's. Height is bounded on its own by the same 4 u, so a mob on a ledge above stays out of reach.
[V1: Faolan.Importer/Cli/ReportCli.MeleeFacing.cs]
[V3: MeleeReachTests.ATargetOffTheFacing_IsNotHit]
[V3: MeleeReachTests.ATargetInContact_IsHitFromAnyAngle]
[V3: MeleeReachTests.ATargetDownASlope_IsReachedAtTheFlatDistance]

## Directional combat: the shield rose

AoC's signature melee is directional — the attacker picks an arc, and the defender spreads a finite guard
across the same arcs, so the swing is worth more into whichever arc is thinnest.

**The arcs.** Three, named by the client itself: `ShieldDirection_e` / `ShieldDirection_n`, the UI strings
`Combat_Shield_{All,Left,Mid,Right}` and the LDB lines `ShieldLeft%1%` / `ShieldUp%1%` / `ShieldRight%1%` — so
"Mid" is the overhead arc. The rose is drawn by `CombatRoseView_c` (vtable `0x020a216c`), fed by
`TargetingModule_t`.

**The attack direction** is one of five zones, and the three arcs above are the guards that cover them — a lower
zone is guarded by the arc on its own side, which is the client's own fold (see "The swing's direction is on the
wire" below). A plain swing states its zone as the last word of the `BehaviorControlCenterIIR` request tail: the
`Normal Attack` ability id, LDB-named `769094` *Upper Left*, `769095` *Upper Right*, `769099` *Overhead*, plus
`769096` / `769097` (*Lower* Left/Right), which carry slot 0 in the catalog because the captured characters were
below the level that unlocks them. `CombatShieldRose.DirectionFor` maps the id to the zone and `ArcOf` the zone
to its guard [V3: CombatShieldRoseTests.DirectionFor_MapsTheFiveDirectionAbilities].

**A swing is always directed** — a *combo step* simply states its zone somewhere else. It names no ability
(word 5 is absent on 107 of the 515 captured player swings) yet every one of those results still carries a
direction code, because the player reached that step by pressing a direction key and the catalog says which:
`Combo.Actions` is the key sequence (`UL,UR,UP`), so step *n*'s zone is its *n*-th token. `ComboSwing.Direction`
carries it into both the mitigation and the ack
[V3: ComboServiceTests.EachComboStep_CarriesTheZoneItsKeyNames]. Only a combo with no directional grammar at all
(a reactive/magic marker, a `Thrust` step) has no zone to state, and that case alone falls back.

**The defender's guard** is `CombatShieldIIR` (`0xCFFD0519`, `CombatShieldCodec`) — one u32, decimal-packed
hundreds=Left, tens=Mid, units=Right, stored by the client as stat `0xA5`. All 110 captured records spread
exactly **three** shields, and the ten possible spreads all occur
[V3: CombatShieldRoseTests.EveryCapturedDistribution_SpreadsExactlyThreeShields].

**The shift is a single-shield move on a 5–12 s timer, not a reaction to where you swing.** 34 of the 39
captured transitions move exactly one shield from one arc to another (4 re-send the same value; the one
3-shield jump, `030 -> 003`, reads as a lossy capture collapsing steps)
[V3: CombatShieldRoseTests.Shift_MovesExactlyOneShieldToADifferentArc]. The intervals have a hard floor at
5.0 s with 34 of 39 inside [5, 12] (median 7.3 s) and the five above consistent with dropped packets. The
"defender AI shifts its guard toward where it is being hit" premise does not survive the corpus: over the
26 transitions with a single gaining arc and at least one swing since the previous update, the gaining arc is
the most-attacked arc 9 times — **35%, against 33% by chance**
[V2: Blablabla_soldier-guardian_create_random-actions-combat-levelup-questcomplete.tshark.json].
The opening spread is likewise flat across the ten compositions (71 engagements, chi-square 2.8 against
uniform, 9.3 against a per-shield multinomial), so it is rolled, not derived from the NPC.

**The mitigation is the client's own balance sheet, and it is ours to apply.** RDB 1000516 carries
`Combat_PvE{0..3}ShieldBonus` = **0.2 / 0 / −0.33 / −0.66** and `Combat_PvP{0..3}ShieldBonus` =
**0.2 / 0 / −0.15 / −0.30**, indexed by the shields covering the struck arc — a *positive* entry is a bonus to
the attacker, so an unguarded arc takes 20% more. Ghidra `TweakGlobals` reports **reads=0** on all eight (they
are registered and never consumed): these are server numbers shipped in the client's tuning table
[V1: docs/rdb/client-tweak-table.md]. (Recast is not an analogous case: the recast base is client data the
client reads for itself — the spell record's own GameAction element, see
[`../re/spell-recast-source.md`](../re/spell-recast-source.md).)

**A player's rose is the player's — it arrives c2s.** The two sides of the same message are owned by
opposite ends. An NPC's rose is the server's; a player's is the client's: it owns stat `0xA5`, the shield
keybinds write it locally, and it uploads each change through `n3EngineClient::SendIIRToServer`. The keybind
handler is `FUN_01117a20` (reached from the five command stubs at `0x00455cb0`..`0x004562b0`), and it has
exactly the two modes the live game documents — move one shield between two arcs, or stack all three on one arc
— plus a fourth stub that resets to `111`. It writes stat `0xA5` through `FUN_01117d60` and then builds a
`CombatShieldIIR_c` and sends it, which is the *only* place in the image that message is constructed
[V1: docs/re/shield-rose-client-upload.md]. The corpus can't see this — all 110 records are downloads, because the
captured sessions never touched a shield key — so the direction is established from the client, not the wire.

So the server does not roll or shift a rose for a player, and `WorldState.Tick` skips players.
`GameServerListener.HandlePlayerShieldRose` takes the uploaded spread, applies the
client's own overflow clamp (`CombatShieldRose.Sanitize` — over three shields resets to `111`, which is what
`FUN_0113de90` does on receipt), stores it on the player's `WorldEntity` and relays it to the viewers who can
see them. A player enters the world already guarding the retail default `111`, which is also what their own
snapshot stat sheet carries (`SubClassStatBlock`, `ShieldAllocation` `0x6F`).

### The swing's direction is on the wire, and the ack states it

A swing states its direction in each hit result's own type word, and split by actor the corpus shows a mob does
this even though it names no direction *ability*:

| | word 5 (the ability) | the result type |
|---|---|---|
| **NPC-actor** (2,691 swings) | never present | `0xCB` ×896, `0xC9` ×545, `0xCA` ×511, `0xCD` ×384, `0xCC` ×373 |
| **player-actor** (515 swings) | present on all 515 | `0xCB` ×275, `0xC9` ×167, `0xCA` ×145 |

**Five zones, three guards.** The wire alphabet is `SwingDirection` — Upper Left, Upper Right, Overhead, Lower
Left, Lower Right → `0xC9`..`0xCD` — and the rose that *guards* them is three arcs wide. That is not a modelling
compromise; it is retail's shape, and the collapse is the client's own: `FUN_005edd90` rewrites `0xCC` → `0xC9`
and `0xCD` → `0xCA`, folding each lower zone onto the upper one **on its own side**.

**The sides cross.** A zone is named from the attacker's side and an arc from the defender's, so
`CombatShieldRose.ArcOf` maps Upper/Lower Left → the defender's `Right` arc (the rose's units digit), Upper/Lower
Right → `Left` (the hundreds digit) and Overhead → `Mid`. Retail's punches measure it: at one puncher level each lands
one rose step (x1.2 / x1.0 / x0.67 / x0.34 for 0-3 shields) of a single value, so each states how many shields
covered the arc it struck. Against the victim's last `CombatShieldIIR` the crossed mapping predicts that count for
423 of 426 punches and the uncrossed one for 260. Over the whole corpus it is also the best mapping for player
swings (757 of 965, armed rolls blurring the step) and for NPC swings on a player in the three upper and overhead
zones.
[V2: multiclass_login_unarmed-punches_level1-80.tshark.json frame 161801]
[V3: CombatShieldRoseTests.ArcOf_FoldsEachLowerZoneOntoItsOwnSide]

That same fold is retail's progression rule — a character swings in three directions and unlocks the two lower
zones at level 40 (`0x28`, the threshold the fold is gated on) — which is why every captured *player* swing
carries only the three, while mobs, not being gated, use all five. The full derivation of the five-code alphabet,
and the two further client sources that pin it, is in
[`docs/re/behaviorcontrolcenter-grammar.md`](../re/behaviorcontrolcenter-grammar.md).

One drawn **zone** is spent on both the mitigation and the ack — the mitigation sees `ArcOf(direction)`, the ack
`SwingDirectionCode(direction)` — so the packet states the arc the defender actually took, never a constant
`0xCB` (*overhead*).

**The draw is measured, not a placeholder.** Collapsed onto the three guard arcs the corpus's mob swings are
Left 918 (33.9 %) / Mid 896 (33.1 %) / Right 895 (33.0 %) — χ² 0.37 on 2 df, i.e. uniform. The skew visible in
the raw five-way counts is the *height* axis the rose does not model: within the two side arcs, 1,056 upper /
757 lower = **58.2 % upper** (~7σ off even). `RollSwingDirection` is exactly that: a uniform arc, then the
height. Why retail leans upper is unexplained — and it is not a per-mob repertoire, since 55 of the 56 templates
with ≥ 8 captured swings use all five zones.

The spawn scaffold carries the shield split (word 17 → stat `0xA5`), one decimal digit per arc. All 317 captured
player frames carry the even split, 111; about half of the captured NPC spawns carry another one (300, 201, 120 or 3).
[V3: SpawnPreIirCorpusTests.EveryCapturedPreFrame_CarriesTheClientsFieldGrid] Our spawns always carry 111. Whether the
client draws an arriving viewer's rose from it is not established. [V0: the spawn shield split's effect on the rose]

**And it does not catch up afterwards, so neither do we.** A viewer that arrives after a defender's rose
was set draws nothing over it until the next change — the obvious fix is to re-send the rose when the viewer
confirms the spawn, and the corpus says retail does not. `--report shield-rose` times all **110**
`CombatShieldIIR` records against their own defender's `SimpleCharFullUpdateIIR`: of the **71** first-roses,
none arrives within 2 s of that handle's spawn, and the earliest of them is **2.4 s** — an engage, not a
catch-up. Every other record follows a previous rose at the measured 5–12 s shift cadence, including the four
that re-send an unchanged value (the closest is +6.1 s, inside the cadence). So the hole is retail's, and
inventing a send to plug it would put a packet on the wire that retail never sends.

**Mitigation reads whatever the handle resolves to**, NPC or player, and a player defender switches to the
`Combat_PvP*` column — the gentler one (−0.15/−0.30 where PvE gives −0.33/−0.66), which is why that column
exists at all.

**An arc is a direction the attacker swings, not where the attacker stands.** Funcom's own description
is *"you could instantly stack all of your shielding to your right side if you see an enemy **charging up a
right-side attack**"* — the arc is a property of the incoming swing, which is exactly what the player's three
direction abilities are on our side of it. A geometric reading (arc = the attacker's bearing against the
defender's facing) is wrong: the *"attacks from behind leave characters open to more
damage"* line in the same description is a separate positional rule, not the arc split, and the client's
294-entry balance sheet carries no back/flank number to pair with it.

**An NPC's swing is the same mechanic as a player's.** Nothing about it is visible on the mob: the shields drawn
over a defender are a **UI overlay** of the rose, not a model or animation state, so there is no
left-swing/right-swing pose to look for on either side. A mob names no direction *ability* — none of ~63k
NPC-actor BCC records carries word 5, because a player's direction rides on an ability id and a mob has no
ability to name — but it does state the direction in each hit result's type word.

`CombatShieldRose.RollSwingDirection` (called from `NpcCombatService`) draws a zone from
the measured mob distribution: uniform over the three guard arcs (χ² 0.37 on 2 df over 2,709 swings), then upper
at 58.2 % within a side arc. What is *not* modelled is any per-mob tendency — a mob that favours an arc, or aims
at the player's weakest guard the way a player aims at the mob's. The corpus gives no evidence of either: 55 of
the 56 well-sampled templates use all five zones.
[V3: CombatShieldRoseTests.RollSwingDirection_IsUniformOverTheThreeGuardArcs]

The player's guards therefore work in PvE, matching the live game's "in general, outside of a few battles,
you can leave them alone for PvE" — and the default `111` spread is the table's neutral entry, so leaving them
alone costs exactly nothing.

Applied on the melee path only (`NpcCombatService.ApplyNpcAttack`, after armour), through the same table as a
player's directed swing. An NPC **cast** takes no arc, for the same reason a player's spell does not: the rose
guards swings.

**Server side.** `CombatShieldRose` (roll / shift / cadence / arc mapping / clamp / mitigation) is the policy;
`WorldEntity.OpenShieldRose` + `TickShieldShift` hold the per-NPC state. `WorldState.Tick` rolls the rose
on the engage transition and shifts it on each entity's own timer, emitting `NpcShieldRose`, which
`WorldBroadcaster.BroadcastShieldRose` turns into the `CombatShieldIIR` for every confirmed viewer (the
heartbeat's gating — the rose is drawn on the dynel; the owner is skipped, having drawn it already).
`CombatService.SendNormalAttackResponse` reads the swing's arc and scales the damage by the table, and returns the
arc (`MeleeLanding`). A combo finisher's spell damage rides that swing and meets the rose on the same arc as part of
one number (`CombatService.LandedMeleeDamage`) - retail scales a finisher by the same steps as a plain swing
(`--report combo-rose`; see [`combos.md`](combos.md)). A spell cast on its own still takes no arc. An NPC's rose
closes on disengage and on death, so each fight opens on a fresh one; a player's is theirs for the session.

## Retail's world-object interest is a grid, not a radius

Not combat, but it is measured with the same corpus tooling.
`--report dynel-cycle` groups every `SimpleDynelFullUpdateIIR` / `n3ToClientQuitIIR` burst in the corpus and
asks two questions of it.

**A single interest radius is impossible.** A radius `R` bounds a spawn burst from above (nothing past `R` may
appear) and a despawn burst from below (nothing inside `R` may vanish), so `R` would have to satisfy
*every* `farthest-spawned ≤ R ≤ every nearest-despawned`. Over 293 spawn and 210 despawn bursts:

| | min | p25 | median | p75 | max |
|---|---:|---:|---:|---:|---:|
| farthest thing spawned | 50.2 | 145.5 | 225.4 | 747.6 | **1834.5** |
| nearest thing despawned | **3.5** | 61.1 | 79.6 | 116.0 | 501.8 |

Something despawned 3.5 u from the player while things were spawning 1,834 u away. All 293 spawn bursts reach
past the nearest despawn. No radius produces that (one set of Stone Bricks respawns 62 u *farther* away than it despawned).

**A ~32-unit cell grid does fit.** If interest is per cell, a burst fires when the player crosses a boundary,
so the player's position at a burst should sit near a multiple of the cell size on one axis. Scored against the
right null — the same statistic over *every position the player walked*, because a player does not stand
uniformly — with distinct positions on both sides:

| cell | median offset at a burst | while walking |
|---:|---:|---:|
| 16 | 1.1 | 2.4 |
| **32** | **1.3** | **5.0** |
| 50 | 6.6 | 7.4 |
| 64 | 4.6 | 9.9 |
| 100 | 14.3 | 14.9 |
| ≥128 | — | no separation |

32 is the strongest and the finest independent one; 16 and 64 fit as its harmonics (every multiple of 32 is a
multiple of 16, and every other 32-boundary is a 64-boundary). Everything at 100 and above is indistinguishable
from the walk.

This is a correlation between bursts and grid boundaries, not a read of retail's implementation: it says the
trigger is *positional and quantised at ~32 u*, not how the cells are indexed or how far the interest reaches.

**Two further measurements, one of which answers the obvious objection.**

*The world-entry burst is not what makes the radius impossible.* The natural complaint about the table above is
that a capture's `t+0` burst is a world **build** — it states the playfield the player just loaded into, so of
course it reaches 1,834 u. Excluding every capture's entry burst moves the numbers almost not at all: 243 bursts
instead of 293, median 211.8 instead of 225.4, and the max only drops from 1,834.5 to **1,757.5**. Mid-session
streaming reaches just as far. The radius is impossible on its own merits.

*38.6 % of bulk despawns are a **refresh**, not interest loss.* Of the 210 despawn bursts, **81** have most of
what they dropped re-spawned within 30 s — often within a single second, at the same distances. So the "cycle" is
the cell being **re-sent**, not the objects leaving and re-entering range: the Stone Bricks respawn 62 u farther
away because the player kept walking between the drop and the resend, and the two
distances describe the walk rather than any interest boundary.

That also settles what reproducing this would buy. Re-sending a cell's whole contents on every boundary
crossing is visible churn — objects blink — with no gameplay consequence, and our radius model is already the
gentler behaviour. The measurement is worth having; imitating it is a fidelity-versus-flicker call, not an
obvious win. `--report dynel-cycle` prints all of the above.
`InterestManager` is radius-based.

### The interest pass for a standing player

The player-driven interest passes are `BroadcastPlayerMove` (they moved), `BroadcastPlayerEntry` (they arrived) and
`RefreshQuestVisibility` (their quests changed); `BroadcastNpcMove` only sends to viewers who already hold the
handle. Without a subject-driven pass, for a player standing still an NPC that walks out of the interest range
keeps its last-rendered position for ever (no `n3ToClientQuit`), and one that walks in stays invisible until they
next move.

**It cannot hang off the NPC's own move effect.** A route walker emits no per-step effect at all: the beat is
issued to the client once and walked *there*, and the server only advances its model. The entities most in need
of this are exactly the ones with no move to hook — a single Old Tarantia beat runs up to 98 waypoints.

So the world tick re-runs each connected player's own pass on a 1 s accumulator
(`WorldSimulation.InterestSweepIntervalSeconds` → `WorldBroadcaster.ResolveInterest`). `moveBody: null` makes it
Spawn/Despawn only — the movement itself already rides `BroadcastNpcMove` or the issued patrol — and the mover
arguments are left null because they drive world-object streaming, and a static object cannot walk into range.
A subject walking at ~2.2 u/s covers two units per sweep, so the granularity is far finer than the boundary it
is testing, and the cost is one distance check per entity in the player's zone.
[V3: StandingPlayerInterestTests.AnNpcThatWalkedOutOfRange_IsDespawnedForAStandingPlayer]

**A radius has no memory, which the sweep turns into churn.** A walker whose beat runs
along the interest edge crosses it twice a lap, and each crossing is a whole `FA015807` spawn record one way and
a despawn the other — for an NPC that never actually goes anywhere. Without a band, an NPC dithering three units either side of the
line resolves 6 interest events over six laps.

`InterestManager.DespawnHysteresis` is the band that stops it — spawned at the range, despawned only 15 u past
it. It is **ours, not retail's**: the range it widens is itself unmeasured, and retail's own answer to
this family is a grid with hysteresis rather than a radius with a band. It is sized against the thing that
churns — a 2.2 u/s walker spends about seven seconds in the band before a despawn lands.

It is a **despawn-side rule only**, and that is the invariant to preserve: an entity in the band is kept if the
viewer already holds it and ignored if it does not. Spawning into the band would simply make the effective range
165 u and move the churn outward.
[V3: StandingPlayerInterestTests.AWalkerPacingTheBoundary_IsNotRespawnedEveryLap]
[V3: StandingPlayerInterestTests.AnUnknownNpcInsideTheHysteresisBand_IsNotSpawned]

## NPC counter-attack animation ack

When an NPC swings at the player, retail sends a second `BehaviorControlCenterIIR` (0x642CD3D6) whose
top-level **actor = the NPC handle** (the player's own attack ack puts the player there). It is structurally
the targeted-hit attack ack with the roles swapped: `args.SpellTarget.handle` and the result-block target
both name the **player** the NPC hit, and the args carry **no Mode field** (the player-only field-2 - the
clean NPC-vs-player tell). `seq` is the constant `0x0004` (server-initiated, not echoing a client seq).
Sending it plays the NPC's swing + the player's hit-react, and at the hit frame the client takes the ack's damage off
the player's health bar itself. So a swing sends no health `StatUpdate` or `StatDamageIIR` beside it unless it kills
(`EntityVitals.ApplySwingHit`).

Decode: `CombatDamageCodecTests` (98/98 frames of the strickenbla capture). Builder
`BehaviorAnimations.NpcAttackAck`, byte-exact against frame 6472 in
`EnergyCodecTests`. Wired into `NpcCombatService.ApplyNpcAttack` via `IWorldOutbound.SendNpcAttackAnimation`.
The animation/result params (`typeId`/`swingCounter`/`f5`/`f11`/`f12`/`resultType`/`resultK*`) are not
semantically decoded - capture-typical defaults for the live send.

Every other player who can see the NPC gets the same attack records, and every player who can see the victim gets
the hit's `DamageResultIIR`, as retail sends them: across the 13-15, 15-17 and 17-18 barbarian captures, 199 of 201
NPC hits on another player reach the capturing client as the NPC's attack record naming the victim, and all 201 as
the `DamageResultIIR` (`WorldBroadcaster.BroadcastNpcAttackToViewers`). That plays the NPC's swing for bystanders.

The bystander's health bar for the victim moves through the attack record, not the `DamageResultIIR`: the client skips
a `DamageResultIIR` whose source is a dynel it has loaded (`DamageResultIIR_c::Apply`, 0x148bf20). The attack
record's hit reaches `CoreCombatManager::dealDamage` (0x743f50), which lowers the victim's health (stat `0x1B`), and
the bar redraws from that write. `dealDamage` refuses a target that is not in play (stat `0xC2`, logging "tried to
deal damage to %s witch is not in play!"), and the client also drops a character's stat updates until it is in play,
so another player must reach a bystander in play:
- **Spawned in play:** bit 1 of the word ahead of the character message (`SimpleCharFullUpdateIIR.CoreCharIirHeader`)
  is the in-play stat. Across the retail corpus the client's own character arrives with `0x8208` (541 of 565 spawns),
  and another player with `0x820A` (4309 of 4672); `WorldBroadcaster.BuildPlayerSpawnBody` sends `0x820A` for a player
  already in play.
- **Put in play later:** a player spawned while still loading arrives with `0x8208`, and retail follows with a
  `CharInPlayIIR` for that player to the watching client (327 of 363 such spawns, 325 of them within a minute).
  `WorldBroadcaster.BroadcastCharInPlay` sends it when the player's ready burst completes.

The client's own character is not in play on its own client before its `CharInPlayIIR`, and an NPC's hit on it then
logs the same error; its own bar moves through the attack record's result block.

A bystander applies an NPC's hit only by playing the swing to its hit frame, so a swing it does not play through
(its window in the background, the NPC out of view) is lost. Retail sends a bystander another player's own pool
changes: across the corpus the capturing client receives 24,934 `RegenIIR` and 15,077 health `StatDamageIIR` records
about other players, not only groupmates (in a crowded level-80 dump 57 of the 66 spawned players are named by a
`RegenIIR`). This server relays the player's own regen ticks and health `StatDamageIIR` records, the rest channel's
included, to everyone who has them spawned (`WorldBroadcaster.RelayPlayerRecordToViewers`). A
heal that fills another player's health is followed by an absolute health `StatUpdateIIR` about them, within 0.3 s in
9,972 of 10,028 captured cases; `WorldBroadcaster.RelayFullHealthToViewers` sends it, which also corrects a watcher
whose copy had drifted. Retail sends the same update after a minority of the changes that do not fill the pool (11,136
of 164,685 smaller heals, 2,650 of 32,628 damage records); what selects those is not known, and this server sends none.

## Hostile-coloured is not hostile-behaved

The Town Crier shows why: template 14572 is `cCategory = 1`
unanimously — **62 votes** across two captures and two characters — and he **never fights**. He spawns and
despawns as the player walks past him for a whole session with no attack, no hate list, no threat. Retail
colours him red and leaves him alone, so one flag cannot mean both.

`WorldEntity.Hostile` (the colour, and the right to fight back) and `WorldEntity.Aggressive` (whether
walking past is enough) are separate.

**Neither single discriminator works**, which is why the rule is a conjunction:

* **Perception** — the crier has NULL `SightSkill`/`HearingSkill`/`SmellingSkill`, a distinctive 7% of hostiles.
  But that 7% also holds the Crow gang, the Wharf Rats and the Nemedian Scouts, which are genuinely aggressive.
* **Combat capability alone** — 102 hostile templates carry no weapon, and most of them are animals, which fight
  perfectly well without one.

**`NpcWeapon.Initiates` is armed-or-not-humanoid, validated on the exact population that defeats
perception.** Of the 18 hostile templates with no senses at all:

| | |
|---|---|
| **armed → stays aggressive** (14) | Crow Harrier / Nightblade / Roofhugger / Stalker, Nemedian Archer + 3× Scout, 5× Wharf Rat, Wulfhere |
| **unarmed** (5) | Aelfrith, Ambassador Nidas, Chancellor Publius, Dexitheus, Town Crier |

Every mob armed, every civilian not. `Frozen Hatred` and `Parasitic Soul` are unarmed too and stay aggressive,
because they are not humanoid.

Across all **352** hostile templates the rule selects **10** (`--report npc-aggression`): the four level-80 named
city NPCs, two Dockworkers, two Slaves of Acheron, the Town Crier, and one uncertain case — `Vanir Acolyte`,
level 20. Nine of ten are unmistakably civilians.

**It gates initiation only.** Retaliation stays on `Hostile`, so a passive NPC still fights back when
attacked — this can make something unprovoked, never inert. And `Aggressive` **defaults to true**, so a mint site
that never considers it stays aggressive rather than silently pacifying its NPC.

The humanoid signal is whether the spawn carries a **morph table**, which is harvest-dependent: a humanoid
whose morphs were never captured reads as an animal and stays aggressive. That errs toward leaving mobs alone
rather than pacifying them.

A trap: **three** templates share the name *"Red Hand Sentry"* (2271 and 2279
hostile, 9551 friendly). Comparing by name gives a completely wrong picture of the dispositions.

## Where an NPC's hostility comes from

`NpcStatCore.Disposition` is retail's own `cCategory` — the third word of the `DispatchUpdateAggroStatus` reply,
`0` friendly (green) / `1` hostile (red) / `2` neutral (yellow). It drives both the overhead name colour and, in
our sim, whether the NPC aggros on sight (`WorldEntity.Hostile` is `Disposition == 1`).

**It is server-authored: there is no client-side table to mine.** The client asks, per target, at runtime — a
client that could derive hostility from its own RDB would not need to. (`data/FactionRelations.xml`, RDB
1010701/1, is player reputation in a different id space — see [factions.md](factions.md); and retail's own spawns omit
`NpcStats.faction_id` entirely.) So the only way to learn a template's disposition is to capture retail
answering for it, and **targeting the NPC is enough** — no combat, no kill, no quest state.

The importer harvests it in `NpcDispositionModule`, and how it aggregates matters. `NpcDispositionTiers` owns the
order — **three observations and one inference**, strongest evidence first:

1. **A template that was polled gets its own answer.** 406 of the 414 polled templates vote **unanimously**, and
   the answers line up with the client's colour table exactly — traders/villagers/citizens green, mobs red,
   **guards yellow**.
2. **A template caught swinging at something is hostile.** Same corpus, a different record — an
   observation, not an inference — and it is ranked above the faction roll-up for the same reason its own poll is:
   its own behaviour beats an average over its faction-mates.
3. **A template still unanswered falls back to its faction's majority** (`NpcStats.community`), which is what
   gives the harvest reach beyond the NPCs actually targeted.
4. **The mob rule**: `CarsGroup == 3` **and** a real, non-civilian community → hostile. The only inference
   in the chain, and it fires only when the corpus has said nothing about the creature *or* its whole faction.
5. **Nothing → NULL**, which the sim treats as friendly, the client's own default for an NPC it was never told
   about.

### Why tier 4 exists, and why it is scoped the way it is

The captured tiers reach as far as the corpus does and no further: without tier 4, 154 types over
**645 placements** have no answer, and a NULL is served friendly — so the Tortage beach crocodiles would stand in
the world green and passive. New captures and a hand-maintained override are both ruled out, which leaves a rule.
A naive rule is dangerous here: `Hostile = Community > 0` aggroes every Citizen, vendor and Gate Guard — community
1 is the civilian/default faction.

So the rule is measured rather than argued. `--report disposition-rule` scores every candidate against the 430
templates retail was captured answering for directly — ground truth no tier of the chain contributed to:

| rule | hostile found | neutral→hostile | friendly→hostile | accuracy |
|---|---:|---:|---:|---:|
| always friendly (the default) | 0 / 102 | 0 | 0 | 76.3% |
| `Community > 0` | 86 / 102 | 84 | **159** | 39.8% |
| `Community` not in {null, 1} | 84 / 102 | 58 | 91 | 61.2% |
| `CarsGroup == 3` alone | 96 / 102 | 5 | 0 | 97.4% |
| **shipped:** both | 84 / 102 | 2 | **0** | 95.3% |

`Community > 0` lands **below the friendly default**, with 159 friendly-side errors. The collision group alone scores a point higher than what ships and is
deliberately not what ships: on the population that actually reaches the tier the two answer the **same 118
templates**, so the community half costs nothing today while halving the neutral-side error. The slice they
disagree on — the mob collision group in the civilian faction or in none — is where the passive wildlife sits, the
rabbits, hens, deer and badgers retail answers neutral for. A rule that makes a rabbit bite is a visible defect;
leaving a creature friendly is the status quo the tier improves on, so the tie breaks conservative.

`CarsGroup` (spawn proto field 5) is **not** decoded as an aggression field — it is the collision/response group —
and it is used as a correlate, consulted only where there is no observation. It separates the two populations
cleanly all the same: groups 0/1 hold the named townsfolk (Villager, Serving Wench, Armorsmith, Tanner Chael),
group 3 the mobs (Wolf, Bear, Warg, Vanir Berserker, Mercenary Archer, Pict Ripper Jaw).

Result: **645 unanswered placements over 154 types down to 102 over 61**, and the residue is Refugees, Commoners, a Target
Dummy and named story NPCs — the population the friendly default is actually right for. `ZonePopulationLoader`
warns per zone with the count and the names, because a world quietly missing its monsters looks exactly like a
world that has none.

### Turning a peaceful NPC hostile mid-session — the collision-group restate

Everything above decides what a creature is when the world loads. A creature that turns on the player *during*
play — Saddur, whose dialogue fires the `Fight` scry event — needs one record more, and it is the one that makes
the flip real to the client:

```
StatIIR (0xF98E10B3)  [class 0xC350][npc handle][env 0x00][stat 0x41A CarsGroup][3]
```

Without it the flip reaches the server model and **nothing tells the client**: the NPC swings (damage lands), the
hate list arrives addressed to the player, and the client's own `RequestAggroStatus` re-poll is answered
`cCategory 1` — and the player still sees a peaceful nameplate and cannot hit back. The reason is that Saddur
spawns in `CarsGroup` **1**, the townsfolk group; an ordinary mob is
already in group 3, which is why no other aggro path needs this.

The corpus dates it exactly. Over all 134 captures **every character `CarsGroup` record carrying 3 is one of
the three captured Saddur fights** — three captures, three handles, no fourth occurrence — and in all three the
order is identical:

```
SendScryEvent "Fight"  →  CarsGroup := 3  →  HateListUpdate  →  the client re-polls  →  CombatMode 4, MoveTask, swings
```

So the restate is the first thing retail sends on the flip, ahead of everything the ordinary aggro burst carries.
`NpcBroadcaster.BroadcastNpcTurnedHostile` sends it, byte-exact against all three fights
(`NpcTurnsHostileTests`). Two details are copied from the capture rather than reasoned out and are marked as such
in the code: it is a **character** record carrying the **world-object `env` byte** (0x00 — the same "restate the
dynel-layer copy first" shape `SkillPointTests` pins on Runspeed), and retail sends it **twice**, as two packets
in one segment, in all three captures.

**That second copy is not about the flip.** Retail sends a whole family of stats as an exact back-to-back pair
every time (`--report duplicate-records`, over 30,125 `StatIIR` records): `WaypointType` 336 pairs / 336 singles,
`SoulFragments` 56/56, `GuildID` 38/38, `MovementMultiplier` 35/35 — and `CarsGroup == 3` itself 3/3. A doubled
count *equal* to the single count is one "first" and one "repeat" per event, i.e. always a pair. So the doubling
is a property of retail's stat sender across a set of stats rather than something specific to turning an NPC
hostile, and copying it here is copying a general behaviour.
`[V0: why retail's stat sender emits a pair for this family of stats.]`

That retail treats the group as *live* state is also independent evidence for the tier-4 reading above: the value
it moves a creature to when it starts fighting is the value the rule keys on. `NpcStatCore.MobCarsGroup` is the
single constant both use.

Per-template answers rank above the faction roll-up because per-NPC `cCategory` is not noisy — apparent noise is
a name collision (38 templates share `Halen van Dummy`, spanning four factions, so votes routed *through the name*
land on the wrong faction). A faction roll-up also cannot express the guard/citizen split,
since guards share a community with the citizens they protect, and it is outright wrong where a faction holds two
populations: community 346 polls four templates unanimously neutral and two unanimously hostile.

**Handles are recycled** — 91 of them carry two different templates within one capture — so the extractor
replays `handle -> template` as it walks the packets and attributes each poll to the most recent spawn *before*
it. Collapsing that into one map first silently gives four `Crocodile Pict` templates another mob's votes.

### The broadcast rule

**A record addressed to a subject and describing world-visible state goes to every player who can see that
subject — not only to the client whose action caused it.** A record about a player's own state, or a reply to
their own request, does not.

This class of bug is invisible in single-client testing *and* in a single-client capture, which is why it needs a
standing measurement rather than a convention. The oracle is
**`login_2-clients_group-trade-friend`** — the only capture with two game connections. With one client, a
broadcast and a private reply look identical; with two, a record reaching both streams is a broadcast.
`--report broadcast-check` re-measures it:

| verdict | records |
|---|---|
| **broadcast** (every subject reached both clients) | `SimpleCharFullUpdate` 35/35, `MoveTask` 12/12, `BehaviorControlCenter` 11/11, `StatUpdate` 9/9, `LookAt` 8/8, `CharDCMove` 6/6, `DoorFullUpdate` 5/5, `MagicBuff` 5/5, `Stop` 4/4, `StatDamage` 3/3, `ClimbingDynelFullUpdate` 3/3, `AddToGroup` 2/2, `RemoveFromGroup` 2/2, `LockedToChanged` 2/2 |
| **per-client** (every subject reached one) | `FullPlayerCharacter` 0/2, `Feedback` 0/2, `FormatFeedback` 0/2, `UpdateInventory` 0/2, `CoreClaim` 0/1 |
| **mixed** | `SimpleDynelFullUpdate` 56/70, `N3ToClientQuit` 2/44, `GameActionList` 5/6, `CharInPlay` 3/5, `StatIIR` 3/4, `Regen` 1/2 |

**Do not automate off the type.** An IIR type is not one message: a `BehaviorControlCenterIIR` carries an
entity's animation (broadcast) *and* the ack of a client's own request (not), and the two players in that capture
never fought — so its 11/11 says only that these eleven were the first kind. The record's **role** decides. The
mixed rows are the proof: `N3ToClientQuit` is 2/44 because a despawn is per-viewer *by interest*, which is
correct, not a bug.

**How to apply.** Use `WorldBroadcaster.BroadcastEntityRecords` for records about an NPC/world entity, and
`BroadcastBehaviorToViewers` to relay a player's own behaviour to everyone watching. Reach for them when the
record says what an entity **did**; leave a per-client send when it answers what a client **asked**.

Two cases under this rule: the NPC death sequence (drop-target, death pose, death BCC — sent to the killer alone,
a creature someone else killed stays standing for you), and the search / hide / rest player stances (sent to the
actor only, a rogue entering the shadows stays standing upright to everyone else).

### The death pose lands where the client has the creature

The tick sends each chase segment (up to `MoveBroadcastSegment`, ~6u) the moment it starts and walks the server's
model along it at the speed the client walks it (`WorldEntity.SegmentEnd`), so at every tick the model is where
the client draws the creature. A death mid-chase therefore needs nothing sent first: the pose states the true
position and the client already has the creature there.

Retail keeps the two in agreement the same way: over the whole corpus **250 of 267 death poses sit at distance
0.00** from the end of that handle's preceding MoveTask (median 0.00).

## NPC chase / aggro movement

A hostile NPC aggros a player two ways: proximity — a player inside its `WorldEntity.SightRange` — or **being hit**,
which engages it with its attacker for `NpcIrritationForgetSeconds` regardless of distance
(`WorldState.RecentAttackerOf`, off the attacker + timestamp `CombatService.ApplyNpcDamage` stamps on the NPC).
The damage half applies none of the proximity gates (range, line of sight, the vertical band): those answer
"would this mob notice you", and a mob that has been hit already has. The leash below still bounds the chase.

Both halves matter for health, not just movement. A disengaged NPC full-heals (the anti-whittle rule below),
so if damage did not aggro, any mob attacked from outside its sight range would reset to full on the next tick and only ever
take the most recent hit — in-client "the first hit is fine, everything following is not".

**The sight range is the mob's own `SightSkill`**, the spawn's value over its type's
(`WorldState.SightRangeFor`), else `NpcDefaultSightRange` (15u, the value 345 of the 515 stat cores that state one
carry; 20 is the next most common). Retail aggro sits on it: over the 98 hate-list entries of a level 1-10 capture
on Tortage Island and the City of Tortage, whose mobs all carry `SightSkill` 15, the player stood a median 14.1u
from the mob, 59 of them inside 15u. The entries beyond 20u (20 of 98) are packs and scripted fights joining an
engagement already under way.

**A mob 8 or more levels below the player does not notice them** (`WorldState.IgnoresByLevel`,
`NpcGreyLevelGap` 8, the grey-name gap). `--report aggro-levels` walks every retail capture for close passes: a
player inside an aggressive mob's sight range and vertical band before any fight between the two. At 8 or more
levels below, 0 of 211 such passes drew aggro; at 7 below, 3 of 38 did, and closer gaps engaged 4-17% of passes.
Every first engagement at 8+ below was the player's own doing: a swing or a spell at that mob, or at a packmate it
then joined. So the gap gates sight only. A grey mob still fights back when hit (`RecentAttackerOf`) and still
answers a call for help, because the captures show mobs 7-11 below the player joining the moment the player struck
one of their pack. It is the same cut as the kill-reward grey rule (`AlternateAdvancementRules`). An unknown level
(0) on either side never gates.

**Whom it fights is its threat list's top** (`WorldEntity.Threat`, a `ThreatList`; picked by `WorldState.Tick`). The
checks above only put a player on the list. The rules are read off retail's own threat meter, `ThreatMeterDataIIR`
(`0x8753247D`), which level 80 raid and world-boss captures carry about once a second, naming every combatant's threat:

- The target holds the highest total in 2,108 of 2,129 snapshots, and the boss turns with no margin: in 57 of 118
  switches the new target was under 10% ahead.
- A player's damage is worth its own amount, both in the wire's hundredths (a median 0.96 per point over 168 player
  sessions; part of the spread is hate modifiers, below). A pet's is worth a quarter. Healing adds nothing: 91% of
  8,666 heal-only windows moved no damage threat.
- The attacker's hate modifiers (stat 170: Defensive Stance +5%, Skulk down to -12%, feats either way) add up and scale
  the hit once: a player carrying two +5% buffs gained exactly 1.100 per point on all five clean hits.
- A taunt adds temporary threat, which fades by about 20% a second (`ThreatList.TemporaryKeptPerSecond`). It takes
  the boss only when it puts the taunter on top. Some fade faster or slower than this; why is not known.
- Players left a retail list only by dying (49 of 49 removals).

The taunts and detaunts themselves are the client's own spell data: 136 elements imported by `rdb-spells` into
`SpellHateEffects` and landed by `SpellThreatService` (Goad adds 1,000,000 and steps to the top, Forced Engage holds
the target for 3.5 s, Misdirection halves). The modifiers reach the list through `WorldEntity.HateModifier`, which
`BuffStatEffects.Recompute` sums over gear, feats and running buffs. A buff whose condition cannot be read adds nothing
(operators 92, 101 and 102: The Fortifying Standard, Battlefield Commander, Will of Mettle), and
`FeatComboAttackModifier.HatePercent`, which only Improved Shield Mastery uses, is not applied. `AddComboHate` rows are stored but not applied, because their amount is not
decoded.

**Turning on somebody else sends nothing.** Around the 128 switches in the threat meter captures (from 2 s before the
last snapshot with the old target to 3 s after the first with the new one), no `LockedToChangedIIR` names the new
target, and the hate records there belong to the capturing player joining the list. That is when a client is told: a
player who comes onto the list of a creature already fighting is sent one `HateListUpdateIIR` and the `ThreatLevelIIR`
pair (`NpcBroadcaster.SendNpcHate`), to their own client only, and one release when the fight ends
(`WorldEntity.AggroSentTo`).

**A pet on top of the list is attacked** (`NpcCombatService.ApplyNpcAttackOnPet`). Retail's mobs hit pets: 1,015 captured
spell hits and 46 swings land on one. No captured hate or lock record names a pet, so turning on one sends none, and a
fight always opens on a player. Area casts hit the pets beside their owner, except a world boss's. A pet killed this
way is first unbound from its owner (`PetIIR` mode 1, in 67 of 96 captured deaths of the capturing player's own pet),
then dies as any creature does, with no experience and no bag. Social pets are never a target.

**A mob in a fight keeps the players it is fighting.** The checks above decide whether a fight starts; they are not
re-run to end one. The list outlives them, so a player who
steps down off a bridge out of the vertical band, behind a pillar, past its sight range, or (for a grey mob) goes
`NpcIrritationForgetSeconds` without hitting it stays on it. The fight ends on the leash, or once every player on the list has died, turned
invisible or left the zone. `--report aggro-drops` reads how retail fights end off the mob's
combat-mode sheathe (retail never sends a count-0 hate-list record). Of 90 releases of a living player, the player had
hit the mob in only 8, the most recent of those hits 12s before the release. Half the mobs were 45u or more from
their spawn, which is the chase radius. The short ones near their spawn are draws of under a few seconds with no hit
from the player, which reads as mobs fighting other NPCs.

**Social aggro** (`WorldState.CallForHelp`): when a mob engages a player, each idle, aggressive ally that can see it
joins against the same player. An ally is a hostile NPC of the same side (`WorldState.SameSide`: the type's
`Community`, else the same type where neither states one) within its own sight range of the engaging mob, inside the
vertical band and with line of sight to it. It joins by being handed the player as its attacker, so it engages
through `RecentAttackerOf` on its next tick and is bounded by the leash like any chase. It is one hop: a mob that
was called in (`WorldEntity.CalledToHelpAt`, within `NpcIrritationForgetSeconds`) does not call its own allies, so
pulling one mob brings its neighbours rather than chaining across a camp.

The same capture is the evidence. Every mob that joined within a second of another engaging shared its community
and stood 2–14u from it (Pillagers, Bat Picts, Pirates, Slaves of Acheron); same-community mobs 15–19u away stayed
put, and the unarmed Slaves of Acheron 3–6u from a fight never joined, the passive mobs `WorldEntity.Aggressive`
already marks. Joins later in a fight came 15–40u from the first mob after the chase had moved, which is the joiner
seeing the player itself.

Once engaged, `WorldState.Tick` steps the NPC toward
the target, round anything in the way (see below) (horizontal, at `WorldEntity.ClientSpeed` - its movement set at its current mode, which switches a walker to run once engaged (`WorldEntity.CurrentMovementMode`, sent with the combat-mode stat) - 7u/s for a humanoid in combat - keeping terrain Y). `NpcBroadcaster.BroadcastNpcMove`
sends it as a stream of walk segments of up to `MoveBroadcastSegment`, each sent as it starts and re-aimed when the
target moves off it, so nearby viewers watch it move. In melee range
(`NpcMeleeRange` 3u) it swings (the attack-animation ack above). **Leash:** past `NpcLeashRange` (45u) from
spawn it disengages *immediately*, runs home (ignoring re-aggro, `NpcRoute.Returning`), and heals on arrival. A
walker runs home too: `WorldEntity.CurrentMovementMode` is run while returning, sent with the stat update that sheathes
it, and walk again once it is home.
Losing the target out in the field also sends it home, but only after `NpcChaseDeaggroDelaySeconds` of standing
its ground (`NpcRoute.TargetLostAt`), so stepping out of aggro range and straight back in is one engagement.
Killing the last player on its list sends it home at once, without the delay and with its grudge (`WorldEntity.LastAttackerHandle`)
cleared, and a dead player draws no aggro, so a player revived nearby is not picked straight back up.
A mob already in attack range of its target holds its ground (the mode-8 face bind turns it) instead of walking to
a new ring slot as the target moves: such a shuffle reverses its last walk, and a reversal in combat starts the client's
walk-back, which a beast has no animation for (the client logs `HACK_WalkBackStart but animation is empty` and the
ape stalls until the next segment snaps it).
Verified in-client (it moves + leashes + stops on de-aggro).

**No leash timer shows in retail's mobs.** A necromancer's pets leave combat in bunches about 30.5 s after they were last
hit or began a fight, and many of their spawn records name no owner, so a census that counts them as mobs finds a timer
that is not there. With pets left out by name, no mob lets go 30.35-30.85 s after its last damage (1 expected) and 4 do
after a fight without any (3 expected). 134 of 7,371 fights in which the mob was hit go more than 32 s without damage to
it. Whether damage extends the distance limit is open: of fights that reached their type's usual radius, 7 of 15 with a
hit mob ran past it, against 20 of 178 with an unhit one.

### Chasers route round what is in their way

Retail routes its chasers, and the routes run through fixed points. Over the corpus, 14,099 short NPC paths end
within 8u of a player. 82% are straight two-point walks; the rest carry 3-10 points that bend up to 9.6u off the
straight line. 68% of those corners sit exactly on a half-unit grid (no endpoint does), and 458 of the 2,029 distinct
corners recur across separate chases: a server-side nav graph. The client does not ship it (RDB 1000069, once a
candidate, is an image set), so `NavGrid` plans its own on the same half-unit grid over the baked terrain.

`NavGrid` plans only on a map whose terrain file has a heightmap. On any other map every step is open and level, so
a chaser walks straight at its target at its own height. A playfield that ships no 1066611 heightmap but does ship a
collision mesh (53 of them, Acheronian Ruins 4025, Conall's Valley, Kheshatta and Kara Korum among them) gets its tilemap's
GHM1 ground grid (`RdbGroundGrid`, RDB 1066604) baked in its place by `--report terrain-export`. GHM1 is bare ground,
so a playfield with neither stays unplanned: on Skull Gate Pass (20010) every spawn stands 7-19u above it.
A playfield's tilemap comes from its 1070003 descriptor and is never guessed: a playfield whose descriptor is unreadable
or names no tilemap bakes collision only, and the export says so.

`--report terrain-spawns` scores a bake against the NPC spawns. On the shipped seed, 13 of the 16 GHM1 maps with spawns
stand 100% of them (rounded) at their placed height and box in none. The other three are Purple Lotus Swamp (3050: 96%
stand, 4% boxed), Border Kingdoms, Cimmerian End (11040: 93%, 7%) and Border to Kush (13050, on 3050's tilemap: 89%,
11%). Every one of their boxed spawns is placed 1.4-8.7u above the baked surface, so each step from its placed height is
a drop deeper than a step allows. The report's `grounded` column scores them again from the standing height the world
snaps an NPC to (5u): none is boxed on 11040 or 13050, and 2% on 3050, which are placed 7.5-8.7u up, past the snap.

- **The walk surface** is `TerrainService.Step`: one short step lands at the standing height (`StandingHeight`, so a
  bridge deck or a rock keeps the walker on top), is refused for a rise over `MaxStepRise` or a drop over
  `MaxStepDrop`, and is refused when the collision mesh crosses the walker's knee or chest along it. These limits are
  ours; no capture pins them.
- **The standing height takes collision floors.** The surface layer is a coarse grid with holes over props: across
  the bridge over the City of Tortage (4020) trench it reads the trench floor, 4.5u under the deck, at about one point
  in four, and chasers crossing it were put down in the trench. `StandingHeight` therefore also takes the highest
  flat-enough collision triangle (`RdbCollisionMesh.FloorAt`) from `FloorReachAbove` over the height stood at down,
  when that is nearer than the ground or the surface. A walker in the trench never reaches the deck above it.
- **A step judges the ground under it, and only a confirmed prop top.** The surface layer runs about 1u past a prop's
  real edge, and the ground snap's neighbour search (`RdbHeightmap.HeightNear`) gives a cell beside a wall the wall's
  height. Both made a ledge out over the trench at the corner of the wall top beside that bridge, and chasers cut the
  corner along it and fell in. `Step` therefore takes the cell under the step (`TerrainService.StepGround`), searching
  beside it only when that cell is far above the walker, a prop's footprint stored at the prop's height, never when
  it is far below. `StandingHeight` takes a surface-layer top only where the collision mesh has something solid
  within 1.5u of it. A collision floor over the ground and within a step's rise of the walker is stepped onto even
  when the ground is nearer its height: at the foot of a ramp the ground always is, and on nearness alone the
  raised walkway over the City of Tortage market stalls could be walked down but never up.
- **A route arrives at the target's height.** The planner's goal test and its closest-point fallback count the
  height between a node and the target beyond `NavGrid.ArriveHeight` (2.5u, a melee mob's vertical reach), so the
  ground beneath a player on a deck is not the player. A chase aims at its target's height, not its own, and a
  straight line that ends more than that above or below its goal (`NavGrid.WalkEnd`) counts as not getting there, so
  the planner is asked: aimed at the chaser's own height, the line to a player on the City of Tortage (4020) market
  walkway went to the ground beneath them, the planner was never asked, and the pirates stood under the walkway. A
  chaser close on the flat but with that height still to go aims at its target's spot itself, not a contact distance
  short of it, which would be its own spot raised into the air.
- **A melee mob reaches 2.5u up or down** (`WorldState.NpcMeleeVerticalReach`). Beyond it, it is not in reach however
  close on the flat, so it chases on instead of swinging from beneath a walkway; the same holds for a pet and a rooted
  creature. Measured (`--report npc-reach-height`): of 10,207 physical hits retail's mobs landed on players within 5u
  on the flat, 10,205 had under 2u of height between them; the other two were 4.4u and 4.7u apart on the flat, outside
  melee range, so their positions were stale. The bound sits in the empty 2-2.5u band.
- **The planner** checks the straight line first (`NavGrid.CanWalk`), and only when it is blocked runs A* over grid
  points: eight-connected, a diagonal only with both its sides open, nodes keyed by height band so a bridge and the
  trench beneath it are different places. The grid route is pulled taut, so a corner survives only where the straight
  walk from the last one is blocked.
- **The chase** (`WorldState.SteerAround`, inside `StepAndStream`, which the chase, the walk home, the escort follow and
  a pet's approach all use) aims each segment at the route's next corner instead of the goal. A route is kept while
  its goal stays within `SegmentReaimDistance` of where it was planned for. A route that cannot reach its goal is
  walked to its end, and then the NPC walks straight at the goal, which is the behaviour without a planner. It does
  not plan again for `NavShortfallReplanMs`.
- **A straight walk never goes over a drop.** The straight walk is the fallback for a goal too close to plan for
  (`NavMinDistance`), one with no route, and the rest of a route that ends short. Before it goes out,
  `NavGrid.FallsOff` walks the line over the ground as it is (`IWalkSurface.Land`, no step limits), and a drop deeper
  than `MaxStepDrop` holds the NPC where it stands until the next tick. A line refused only for a wall still walks:
  the client stops the walker at the wall, but it would follow it over an edge, while the model's ground snap,
  borrowing the deck's height, kept it on top.
- **A chaser that gets nowhere gives up.** One that moves less than `ChaseStuckDistance` (1u) in
  `NpcChaseDeaggroDelaySeconds` (retail's chase de-aggro delay, 5s) while chasing turns for home. A mob keeps its
  target until the leash, which measures how far it has come, so without this one boxed in short of its target
  stood engaged for as long as the player stayed out of reach. Giving up holds no grudge: back home with the player
  still in view, it picks them up again by sight, as retail's do. After a living release (`--report aggro-drops`)
  a retail mob drew on the same player again unprovoked 27 times, the soonest 1.6s, 1.9s and 3.3s later at 9-10u,
  one of them (Crow Roofhugger) standing on its spawn with the player where they had been. Ours re-draws on the next
  tick, so a mob boxed in at its spawn sheathes and draws again every 5s.
- **A mob on its way home with no step left walks off the drop.** The straight walk's edge hold (above) is lifted
  for a returning mob for which `NavGrid.Boxed` finds every half-unit step refused: stranded on a strip of the City of
  Tortage (4020) market ramp's collision top, a drop on every side, it found no route home and the hold kept it there
  for good. The client is sent an ordinary walk home, which carries the spawn's height down with it.
- **A patroller rejoins its beat by the planner.** Its beat goes to the client as one path from where it stands,
  which the client walks straight, so a patroller that dropped its target where the line back to its beat crosses a
  drop first walks to the waypoint streamed, as a chase is, and the beat goes out once that line is clear.
- Each segment is still a two-point path, ending at a corner rather than carrying the corners in one path as retail's
  bent records do. The client walks it the same way, and it keeps the stream and the server's model in step
  segment by segment.

`--report chase-paths` replays the retail chase segments on the 31 maps with baked terrain through the planner:

| | |
|---|---|
| straight retail segments the planner also walks straight | 39,346 of 40,821 (96.4%) |
| ...of the other 1,475: routed round and reaching the end / ending short / no route | 1,186 / 141 / 148 |
| bent retail segments whose straight line the planner also finds blocked | 3,982 of 5,659 (70.4%) |
| ...of those, routes reaching the end | 3,916 (98.3%) |
| our route length against retail's, reached routes | median 0.88, p90 0.96 |
| a retail corner's distance from our route | median 1.35u, p90 3.54u |
| straight-line check | median 0.01 ms, max 15.3 ms |
| plan | median 0.75 ms, p99 15 ms, max 100 ms |

Khemi (3000) is the weakest of them on straight segments, 94 of 176 (53%); of the maps on a GHM1 grid it is Kara Korum
(6200), 413 of 516 (80%). The "ending short" segments are why a short route ends in a straight walk rather than a stand:
our surface still blocks a few lines retail walked, and a chaser frozen there would be worse than one pressing on. The remaining gap - retail bends
round things the walk surface does not see, and walks lines it thinks blocked - is the baked surface, not the planner.
Its collision grid (`RdbCollisionMesh`) is 4u cells with per-triangle bounding boxes, which is what makes a half-unit
step cheap enough for the tick.

### Each attacker chases its own slot, and the ring is retail's

A chase that walks every attacker to `NpcContactRange` of the target's *exact* position, with no per-attacker
offset, stacks N attackers inside one sphere (in-client, five `Tortage Pirate`s on one player settle 0.03u-0.46u
apart).

The geometry is **measured, not designed** — `--report melee-crowd`, 25,638 NPC-NPC pairs across 75 captures (the data
repo's captures at commit `55aeefa`; the fan-out below is measured on a larger set). The method is worth reusing:

- It does not go through attack records. The question is about positions, and those are streamed. (A mob's `Combat:*`
  record has an empty target list in its tail, but its args name the target in field 10; `npc-weapon-swap` measures
  attack distances from that.)
- **`CharDCMove` is the player's movement and only the player's** — measured, not assumed: 30,769 records over
  the corpus, not one naming an NPC handle. An NPC moves by `MoveTask`, so a report that tracks NPC positions
  from `CharDCMove` is silently reading each mob's *spawn* position — where it stood when it streamed in, not
  where it fought. (`ranged-standoff` carries that caveat.)
- Proximity is not aggro, so the crowd is cut to mobs that have moved recently — a chase is mobs walking, a
  city square is mobs standing.

**Is it a ring, or do they just pack in?** On a circle of radius R with N evenly-spaced occupants neighbours sit
`2·R·sin(π/N)` apart, so dividing the observed closest pair by that factor recovers the radius each crowd size
implies. Packing would show the implied radius falling away with N; a ring holds it flat. It is flat:

| crowd | closest walking pair (median) | implied R |
|---:|---:|---:|
| 4 | 1.49u | 1.05 |
| 5 | 1.21u | 1.03 |
| 6 | 1.06u | 1.06 |
| 7 | 0.83u | 0.96 |
| 8 | 0.83u | 1.08 |

So attackers take a **slot on a ring around the target**. `AttackerSlotRadius` is `NpcContactRange` (1.5u),
bracketed between the corpus's two estimates that lean opposite ways — the implied R above *under*-estimates
(even spacing is assumed, real spacing is not) while the measured distance from a crowd member to the player
(median 2.95u, p10 1.57u) *over*-estimates (bystanders). What confirms the pick is that it reproduces retail's
spacing at this radius: **2.03u for three attackers against retail's 2.11, 1.33 for five against 1.21, 0.84 for
seven against 0.83**.

**The angle is a golden-angle sequence, not a hash.** Handles are allocated sequentially, so a wave of spawns
gets consecutive handles — the input an ordinary scrambling hash handles *worst* (one puts two of five consecutive
attackers 0.42u apart, inside the stack the ring exists to prevent). `handle * (2³²/φ)` read as a
fraction of a turn keeps any prefix of the sequence as evenly spread as it can be. The target's handle is added
as a **rotation of the whole ring**, so a creature does not take the same angle against everything it ever
fights while the attackers' relative spacing is untouched.

The walk aims at the slot; the **range check still measures the target**. They differ by up to the ring
radius, so reusing the slot distance would let a mob swing from out of range on one side and refuse a legitimate
swing on the other. Gated by `AttackerSlotTests`, which compares each crowd size against the retail median above.

**A mob stops where it first comes into swing range**, wherever on the ring that is, so mobs arriving from one
side still meet on that side. **The fan-out** (`WorldState.FanOutSpot`) separates them: a melee attacker in swing
range whose centre is within `NpcBodySpacing` (0.9u) of another living NPC takes one sidestep to the nearest
free spot on two rings around the target (10 spots at 1.5u, 18 at 2.7u, both inside `NpcMeleeRange`), no further
than `FanOutMaxStep` (4u) and walkable in a straight line (`NavGrid.CanWalk`), and holds its swing until the step
lands (`WorldEntity.FanningOut`). The walk check matters on a bridge or a wall top, where most of the ring hangs over
the drop: a sidestep is too short for the route planner, so an unchecked one walks straight off the edge. Another mob counts
where it is walking to, so in tick order the first of two overlapping mobs steps off and the second finds room. When
no spot in reach is free, the extras hold where they are and overlap: a crowd bigger than the rings packs in rather
than leaving the fight. Ranged attackers and stand-off casters do not fan out.

The fan-out's numbers come from the same report over the data repo's captures at commit `a7eb98f` (86 captures
with crowds, 63,408 walking pairs), a larger set than the 75 behind the slot geometry above, which
`AttackerSlotTests` still checks against. On it the closest walking pair is a median 0.98u, 1.03u and 0.87u for
seven, eight and nine mobs, and 4.0% of walking pairs are inside 1.0u. `NpcBodySpacing` sits in that band, and it
is also the most the rings allow: their spots are 0.93u apart (ten on 1.5u) and 0.94u (eighteen on 2.7u). The
outer ring is set by melee range rather than fitted: 0.3u inside `NpcMeleeRange` and 1.2u outside the inner ring.
Retail agrees with it: a walking crowd member stands a median 2.72u from its player on the larger set (p10 1.40u),
against 2.95u (p10 1.57u) on the 75-capture set; bystanders inside the 6u sample radius pull that figure up on
both.

**The sidestep and the walk-back.** A creature with no walk-back animation can log `HACK_WalkBackStart but
animation is empty` on a fan-out step. In-client, against Barrelchest and Young Jungle Apes, 83 sidesteps logged
it 11 times, after steep sideways or backward steps (at least one of the 11 had no sidestep before it); none
followed a step within 45° of the line to the target, and no ape visibly stalled or snapped.

**Three AI clocks are retail's own** (from the client's tuning sheet RDB 1000516 —
`docs/rdb/client-tweak-table.md`): `AIDefaults_MaximumChaseRadius` 45 → `NpcLeashRange`,
`AIDefaults_IrritationForgetPeriod` 4 → `NpcIrritationForgetSeconds`, `AIDefaults_ChaseDeaggroDelayTime` 5 →
`NpcChaseDeaggroDelaySeconds`. The anti-whittle gate below is the exception and is **ours** — retail's sheet
states no such rule. The three are separate constants because they are three jobs.

A **patroller's** territory is its spawn *plus its whole beat* (`NpcRoute.BeyondLeash`), measured to the
route's **polyline** rather than to its waypoints — the walk goes down the middle of each leg, and a sparsely
sampled beat (the single-leg animal wanders on map 2070 run up to 228u end to end) has its entire middle
further than a leash-radius from both ends. Measuring to the vertices alone reads 28 of the 1,073 stored beats
(at a 40u leash) as "dragged too far from home", so those NPCs would ping-pong off their own route forever and
never reach its far end.

**Anti-whittle:** a disengaged NPC with its health down restores to full, so it cannot be worn down from
outside its aggro range across separate approaches. The trigger is `NpcAntiWhittleSeconds` (10s) since the last
hit — not "no player currently in aggro range", which is a different question and would fire between every
pair of ranged hits from outside aggro range. It is deliberately longer than either AI clock: it has to cover
the gap between two casts of a slow spell (Smite is a 2s cast on a 1s recast) plus the walk into range, and at
4s or 5s a full heal would land mid-fight.

**Home again, a mob faces the way its spawn faces**, not the way it walked back. Retail sends the walk home as one
ListMoveTask, `[path to the spawn point, turn to the spawn's rotation]`, and no stop after it: over six captures all 68
walks home after a fight close with that turn, 67 of them on the rotation the mob was streamed in with, and walks as
short as half a unit are made (`--report home-facing`). `EmitSegment` marks the segment that ends on the spawn
(`WorldEntity.MoveTurn`) and `MoveTaskNodes.WalkHome` builds it, untimed: no captured `[path, turn]` states a duration.
`StepHome` makes the last step for a mob within `NpcMeleeRange` of its spawn. One that never left the spot, a rooted
creature included, is sent nothing and keeps the facing it fought with, as the Pict Healer `0x12E45` of the level 21-22
barbarian capture does (frames 45480, 48632). A wanderer or route walker takes no turn: its next walk follows.

A chase or a wanderer's return that ends closes its move stream with a **StopIIR** (`StopCodec` → `BroadcastNpcStop`,
the `NpcStopped` tick effect), and on engage the broadcaster pushes the NPC's
**aggro** — a `HateListUpdate` + `ThreatLevel` + `LockedToChanged` (`HateListUpdateCodec` / `ThreatLevelCodec` /
`LockedToChangedCodec` → `BroadcastNpcAggro`) — alongside the combat-mode weapon-draw. All are gated by
`NpcAutoAttackEnabled`.

The three go out in retail's order: `NecroL80_…_login_combat` shows `LockedToChanged` arriving right after a
`HateListUpdate`/`ThreatLevel` pair. Its body is `[npc handle] → [target ref]`, and every one of the 250 captured
instances across 18 dumps is a low NPC handle locking onto a **player**, which is what identifies it as the aggro
moment rather than part of a spell-hit bundle. The lock is ownership, not the target: over the whole corpus it names
a player in solo play and an id of class 57001 (Team) or 57016 in group fights, and it stays put while the target
changes. This server always names the player engaged first.
[V2: NecroL80_mage-necromancer_login_combat.tshark.json]

It goes to **viewers**, not just to the target, and that is measured rather than assumed: in
`login_2-clients_group-trade-friend` the same (npc, target) pair is sent on both clients' streams (frames
3146/3147 and 3394/3395) though only one of them is the target. A single-client capture cannot tell those two
routings apart — the two-client one is what settles it.
[V2: login_2-clients_group-trade-friend.tshark.json]

**Walk gait + slight snap.** The 61-byte form has no speed field, so the client uses a default
interpolation (a small teleport/snap) and a **walk** gait. Findings from the MoveTask grammar:
- The task-type byte **@30** (offset incl. the 4-byte length prefix) is the form discriminator: `0x02` orient
  (the 61-byte form we send), `0x04` patrol/segment-list, `0x08` **follow-entity**. The full recursive grammar
  + authoritative per-mode type names are in `docs/re/movetask-grammar.md` (0x04 is the
  recursive `ListMoveTask`, 0x06 = `AnimatedMoveTask`); the labels here are combat-side shorthand.
- `0x08` follow (the chasing mobs send it with id = the player handle) is **target/facing metadata, not a
  mover** - as the chase driver it makes NPCs face+attack in place without moving. The actual
  locomotion rides the position-transform packets sent alongside it.
- `MoveTaskCodec` bodies carry their **own** 4-byte length prefix,
  so they must be framed raw after the RPC header - wrapping them in a `WriteArrayUInt32Length` length prefix
  double-prefixes and the client drops the packet.
- The `0x05` "pace" form (len 69) is `[05][const 12][f32][vec3][vec3]` — a speed float + two positions (a linear
  move with speed). Full MoveTask grammar: `docs/re/spawn-dissection.md`.

### Rooted creatures, cast attacks and summoned minions

Some creature types fight in ways their stat core and equipment do not state. `CreatureKits` holds what the
captures show for them, keyed by template, and `WorldEntity.ForNpc` stamps the kit on every spawn path. A kit says
whether the creature is rooted, whether it stands off, which spells it casts and which minions it summons.

**Cast attacks.** Every NPC that retail captures landing a damage spell (a `Magic:Attack` pair from an NPC handle,
the template resolved from the handle's latest spawn) has a kit:

| Caster | Templates | Casts | Style |
|---|---|---|---|
| Flesheater | 9503, 14688, 15097 | Poison Spit | rooted, stands off |
| Darkwitch of Acheron, Slave of Acheron, Bat Pict Shaman Apprentice | 14400, 9320, 14390 | Flamestrike, Flameburst | stands off |
| Heretic of Acheron | 14399 | Lightning Strike, Vital Shock | stands off |
| Panther Pict Shaman | 8381 | Smite, Rebuke | mixed |
| Bat Pict Shaman | 14051 | Frost Spike | mixed |
| Head Poacher | 4887 | Electrocute | mixed |

- A cast's range, cast time and recast are the spell's own `Range`, `CastTime` and `RecastCentiseconds`
  (`CreatureCasterTests` holds the catalog to the seed rows); only who casts what, and with which animation, is read
  off the wire. Humanoid casters carry action 52738 and creatures 66765.
- A creature picks the ready cast that has waited longest and that its target is in range of. A spell is ready again
  once its cast time and recast have run from its begin. A Flamestrike has no recast, so the fire casters chain it
  back to back with a Flameburst between, which matches the captures (begins a median 2.5 s apart).
- A **stand-off** caster (none of them was captured swinging) walks only to its longest cast range and never swings.
- A **mixed** caster closes to melee and casts when a cast is ready and at least `MixedCastGapSeconds` (9 s) has
  passed since its last begin. It does not swing while casting. The Head Poacher begins an Electrocute a median 9.1 s
  after the last, with swings between. [V0: the shamans' cadence is not measured; they were captured casting two to
  three times each.]
- The wire: the begin, then after the cast time the complete and a `StatDamageIIR` naming the spell. No
  `DamageResultIIR` is sent. A cast called off before it lands sends the abort, which is the begin's bytes under
  sequence 0x0007. A cast is called off when the target dies, leaves the spell's range, or the caster disengages or
  dies. Without the abort, the target's client shows the cast in progress for good. The 22-byte tail has `RestCast`'s
  layout: `[u32 lead][u32 spell base id][0x01][10 x 0x00][u16 activation cs][u8 phase]`. The lead is 45 on every
  NPC cast and 1 on every player cast, and its meaning is not decoded. Byte-exact against Poison Spit frames 49249,
  49335 and 60096 (`RootedCreatureTests`).
- Damage is the level-based NPC magic formula, mitigated as magic. The spells' own damage rows scale off a stat that
  NPCs do not model.
- Left out, because they are not a hit: the self-auras of the Mercenary of Acheron, Poacher, Scavenger Lackey and
  Seasoned Trapper (a 20 s buff whose pulses name a second spell), the Bat Demon's Knockback, the Ape King's
  Repenting (a damage over time) and Saddur's Rooted (a hold).

**Rooted.** No Flesheater handle in the corpus has a move record, only the StopIIR at its spawn. A rooted creature
takes its own branch of the tick (`TickRooted` in `WorldState`): no chase, leash, wander or walk home. A target out
of its reach is held, and it is neither chased nor attacked. Once engaged, it keeps the player it hates while they
stay in reach, even outside its sight and after they stop hitting it, because it cannot chase to close that gap.
Poison Spit begins a median 7.2 s apart in the 5-10 Bearshaman capture on map 4020; its cast and recast give 6.5 s.

**Two Lesser Feeders** (template 13921) arrive in the same frame as the Flesheater's first lock on a player. They
land 14-16 units away and attack at once. All 20 captured Lesser Feeder spawns are these summons, so the zone load
skips any stored placement of a kit's summon type (`CreatureKits.SummonedTemplateIds`). The summon is once per life
and is spawned by `EncounterService.SummonMinions` from the type, like a quest ambusher.

## NPC weapon-draw / combat stance

The player's own weapon is drawn and sheathed differently: not by this stat (retail sends stat `0x14` on a player only a handful of times in the whole corpus, never per
fight) but by a `Transition` record, per weapon loadout and sex, the server sends on the engage and once the player is out of combat.
See the combat toggle in [`player-actions.md`](player-actions.md).

An NPC swing renders **empty-handed** (the swing plays but no weapon is in hand) unless the client has put the
NPC into **combat stance** - entities sheathe their weapon out of combat and draw it on entering combat. There is
**no dedicated weapon-draw IIR**: the trigger is a **stat** in the ordinary
`0x96B8DC59` vitals update - **stat `0x14` (CombatMode) = 4**. In the strickenbla capture every beach melee mob
gets `CombatMode = 4` the tick before its first swing (handle 0x2C56 frame 6424 → swings 6472; 0x2C59 7341→7424;
0x2CCE 9441→9462; 0x2C47 11118→11138; 0x2C48 12141→12187 - perfect correlation).

### The values are BCC state ids, and all of them decode

The client calls stat `0x14` **"BCC State"**, and it means it literally: the values are **state ids out of the
client's own behaviour trees** (RDB 1010203, plain-text XML —
`--report bcc-trees --report-arg <ids>`). Every value the corpus carries has a name:

| id | name | trees | id | name | trees |
|---:|---|---:|---:|---|---:|
| 1 | `Idle` | 28 | 29 | `Limbo` | 24 |
| 2 | `Movement` | 11 | 39 | `Spellweaving` | Character |
| 4 | `Fighting` | 22 | 41 | `Drunk` | Character |
| 9 | `Sitting` | 16 | 69 | `Evade` | 3 |
| | | | 72 | `Talking_idle` | Character |

Three consequences:

- **`1` is `Idle`, not "the player is in combat".** The player's captured 1 is the client sitting in its idle
  state.
- **`0` is not a state at all.** No shipped tree declares id 0, so 0 is a value retail has no meaning for. The
  sheathe is **`1` (Idle)**.
- `29` is `Limbo`, the client's own name for death; `9` is `Sitting` (`/sit`); and `39` is `Spellweaving`,
  the state [`combos.md`](combos.md) keys the `Spellweaving Remover` criterion off (`!= 39`).

State ids **collide across trees** — 11 is `LoopingEmote` in Animal/Character and `SneakHiding` in seven
others — so a value only resolves against the tree the entity actually runs. That is why the lookup names the
tree and why there is no flat published id→name dump for states (there is one for *substates*, which do not
collide).

Implemented as a world-sim state transition: `WorldEntity.InCombat` flips in `WorldState.Tick` when a hostile NPC
acquires/loses a target (emitting `NpcEnterCombat`/`NpcExitCombat` effects), and `NpcBroadcaster.BroadcastNpcCombatMode`
pushes the stat (4 `Fighting` on enter, 1 `Idle` on exit) to every viewer in range that already sees the NPC (mirrors `BroadcastNpcMove`).
Reset on death/respawn so a respawned mob re-draws cleanly. Builder `StatUpdateCodec.Build`, byte-exact
against frame 6424 (`CharacterStatBlockTests.BuildStatBlockBody_NpcCombatMode_MatchesCapturedFrame`); transition
logic covered by `WorldStateTests.Tick_NpcEngagesAndDisengages_EmitsCombatModeEffects`. Verified in-client: the
NPC swings with its weapon drawn.

**The send cannot be a one-shot.** `BroadcastNpcCombatMode` fires on the engage transition and reaches only
viewers who already `Known` the handle, so a mob that aggroes before the player can see it would never draw its
weapon *for that player*. In one measured five-pirate fight without a restate, exactly one of 1,315
`StatUpdateIIR` frames went to an NPC — the pirate the player had selected, which transitioned later via the
retaliation path when its handle was already known — and the other four, aggroed by proximity on the tick the
player arrived, rendered sheathed.

Retail restates it: over all 138 dumps (10,373 well-formed `StatUpdateIIR` frames) there are **593 stat-20
records across 43 captures**, and per (capture, handle) **25% are sent more than once — one of them 28 times**.
So an already-fighting NPC re-asserts its state to a viewer at the moment that viewer confirms it has built
the dynel (`HandleWorldEntrySpawnPoll`, the same structural gate the idle assert uses).

## Kill experience
Retail restates the running `Exp` total (0x034) in a `StatIIR` on every grant, so a kill's pay is the delta of the
push in its death burst, sent after the kill's `ChainKillIIR` and before the dying creature's LimboDeath behaviour.
`--report kill-xp` pairs every push with its death and tabulates it; `KillExperienceRules` is what it measured:
- **Base**, keyed on the creature's level: `ceil(110 x 1.05004^(level - 8))` from level 6 up (measured at levels
  6-31 and 33-35), and 20 / 20 / 30 / 40 / 50 at levels 1-5. Above 35 the curve is extrapolated.
- **Level gap** (creature minus player): x1.50 / 1.30 / 1.15 / 1.10 / 1.05 / 1 / 0.95 / 0.90 / 0.80 / 0.65 / 0.45 /
  0.30 / 0.15 from +5 down to -7; at -8 and below every kill pays 1. The +5 rate is inferred from two grouped kills.
  Gaps above +5 are unobserved and pay the +5 rate.
- **Kill chain**, only on a creature at or above the player's level: chain count 2 / 3 / 4 pays x1.15 / 1.25 / 1.35.
  Chains up to 20 are captured, but none above 4 on a kill that shows a bonus; those pay the count-4 rate.
- **Tier** (`NpcStatCore.NpcType`): 3 (named) pays x1.6; 1 (minion) pays a tenth of the player's own base whatever
  the creature's level, and 0.70 / 0.45 / 0.20 of that tenth at gaps of -5 / -6 / -7. 2 (elite) pays x1.15, on 6 of
  the 8 captured elite kills.
- **XP buffs**: the killer's `XpModifier` (stat 319) buffs add up to a percentage, applied last (`BuffStatEffects.KillXpBonus`).
  Under `+50% PvE XP` (4857628) 51 captured kills pay exactly x1.5, minions included, and no kill under it pays the
  ordinary amount. The other XP buffs state the same stat but were never captured on a kill.
  No capture spends a Fresh Kill under an XP buff either; its quarter is taken on the buffed amount.

Each step is a 32-bit float product, truncated. Over all 2,301 captured kills that are neither grey nor
minions (creature levels 1-35) this is exact on 1,516, and 234 more pay exactly twice the amount. That doubling and
the reduced pay of a grouped kill are not modelled. Open work tracked in #93 (the doubling), #94 (grouped kills),
#96 (Saddur and the Ape King) and #97 (creature levels above 35, gaps above +5, chains above 4).

## Fresh Kills
The number at the end of the XP bar is `PowerSessionRemaining` (0x06A), a daily pool of 20. `FreshKillRules` is the
rule, measured over every dump in the corpus (400 captured decrements), and `FreshKillService` runs it:
- **Which kills spend one:** the player is level 5 or higher, the creature is at the player's level or above, and it is
  not a minion (`NpcStatCore.NpcType` 1). No captured kill outside those terms spent one.
- **What it pays:** x1.25 of the kill's experience, after the chain and tier factors, truncated. Alternate-advancement
  pay is not raised, although the pool keeps draining at the level cap.
- **On the wire:** one `StatIIR` with the new count, ahead of the kill's `Exp` push. The client echoes it back.
  [V2: Captchabarb_rogue-barbarian_create_level1-10.tshark.json t=04:42:55 to 05:18:55, 20 down to 0]
- **Refill:** midnight UTC, pushed live to a connected player (captured at 00:00:16 to 00:00:20).

In a group retail spends one member's Fresh Kill and gives the bonus to every member. Here only the killer earns a
kill's experience, so the killer's own pool is the one spent.

## Level-up feedback
On a ding (XP-driven or the GM `.level` set) retail sends, in order: a burst of **`AttributeChanged`/`Increased`**
on-screen feedback lines — **one per primary attribute that rose** (the 5 category-615 ids 804/806/808/810/814) —
then a `0x96B8DC59` vitals push with the new Health/Stamina/Mana maxima. There is no "You reached level N"
banner in any capture, and the Level number is never pushed as a standalone `0x36` stat (the client tracks it from
the snapshot/quest stream). The attribute lines are `FormatFeedbackIIR` payloads — see `docs/subsystems/on-screen-feedback.md`
and `AttributeChangedCodec` (golden `AttributeChangedCodecTests`).
Both paths are the same code: `LevelUpService` owns the burst, and combat only decides how much XP a kill is worth
(`KillExperienceRules.KillXp`, see **Kill experience** above) before handing it to `LevelUpService.ApplyXp`; the GM `.level` set enters at
`LevelUpService.SetLevel`. Which attributes rise / by how much is provisional (`Progression.AttributeGrowth`, flat
+1/primary) — no per-class growth tables exist in captures.

## Live spell / ability grants
Two distinct mid-session grant packets, both on the GameCharInterface conversation (same class pair), each
byte-exact:
- **`0x2052 DispatchAddSpecialAbility`** — grants a catalog **ability** (the melee/utility kit). Body = the 81-byte
  ability struct. `SendAddSpecialAbility`/`AddSpecialAbilityCodec`, used by login
  `GrantCharacterAbilities` (post-0x2024, from `FlushPendingPost205FFollowUp`).

  **The `Abilities` catalog has two tiers, and only one of them can be granted.** An ability is an RDB
  **1000020** record — the same type as an item template, so the type alone can't identify one; the **LDB** does: an
  ability is named in cat **50210** (the ability/spell name category, description in 50211) and is *not* named in
  the item-name categories 50200/50220. That yields **265**, which `RdbLdbAbilityImporter` (module
  `rdb-ldb-abilities`) catalogues. Validated both ways: all 27 captured abilities match the classifier and none
  of them carries an item name, while the 12 candidates that do are consumables whose spell-name entry is their
  effect ("Purple Lotus Powder Spray").

  The other **238 are identity only**. The `0x2052` body is built around the ability's 128-bit **TEA key**, which
  rides the grant itself and is **random** (not derivable from the id), so an ability no capture ever
  granted has a name and nothing else. `Ability.IsGrantable` is the test; `CharacterLoadout.ResolveAbilities` logs and skips a
  key-less row rather than putting a null key on the wire. Recovering the rest needs a capture that grants them —
  the same key blocker as the item catalog. Pinned by `AbilityCatalogTests`.
- **`0x200A DispatchLearnSpell` / `0x200B DispatchForgetSpell`** — one spell entering or leaving the spellbook.
  Body = a bare big-endian `u32` spell id (`i_nSpellID`), invariant across all 68 captured grants.
  `SendLearnSpell`/`SendForgetSpell`, one `SpellBookChangeCodec` for both (decode `CaptureSpellImporterTests`,
  golden `SpellBookChangeTests`).

  **The forget half is client-recovered, not capture-derived.** No capture carries one — retail only
  sends a forget when something un-teaches a spell, which no captured session does — but the body needs no
  capture: the client's two dispatch readers are the same function twice, `FUN_004bf2b0` (learn) and
  `FUN_004bf3a0` (forget), each making a single call to `FUN_0048f900` (a 4-byte stream read byte-swapped to host
  order = one big-endian `u32`) before handing the value to adjacent vtable slots `+0x2c` / `+0x30`. Both
  "stream bad after `'i_nSpellID'`" diagnostics name the same single field. [V1: docs/re/aoc-client-rpc-methods.json]

**Spell granting / persistence.** Spells are learned per-character: the captures show a caster's whole
learned set is re-sent on every world entry (NecroL80 always relearns her 5, DemoL80 his 9), so it is modelled like
the ability re-grant. The set lives in the per-character `CharacterSpell` table (CharacterId, SpellId);
`GrantCharacterSpells` replays it on world entry (before the FullChar snapshot, via `SendLearnSpell`, so the
client absorbs them silently — see `SendWorldEntry`), and `CaptureSpellImporter.ImportLearnedSpellsAsync` seeds captured characters from the grants in
the pcaps (attributed via the grant's RpcHeader **receiver instance** = the character id; the GameCharAgent→
GameCharInterface class pair disambiguates the 0x200A opcode collisions). Before the replay, `GrantCharacterSpells`
catches the rows up with what the character's level grants: `GetStartingSpells` for its class and level, plus the
race dance (`StartingData.RaceDance`, level 5). A ding grants only the band it crosses, so a character that dinged
before a grant was known would otherwise never learn it. Spells bought in the feat tree are not in that set.

The sibling ops `DispatchForgetSpell 0x200B`, `UntrainSingleFeat 0x2011` and `PassiveAbilityEquip/Unequip` have
zero packets on this class in any capture, so no byte-exact oracle. `RemoveSpecialAbility 0x2053` is captured on a
feat's later rank and on an untrain (`RemoveSpecialAbilityCodec`, `docs/subsystems/feats.md`).

## Buffs: ApplySpell self-buffs, the mount buff, the login shield
Buffs ride **`0x6B87E316` ApplySpell (MagicBuff)**, the same op as a combat cast. A **self-buff** is
`applyTo == applyFrom == the entity's own handle`:
`[subop][0000C350][applyTo][u16 seq][spellId u32][0000C350][applyFrom][data]`. `ApplySpell`
builds it (via `SendMagicBuffIir`, which registers `applyTo == applyFrom` casts in `WorldEntity.ActiveBuffs` so
the client-initiated `CancelBuff` `0x201E` and the expiry tick can track them). The **wire spell id is `(baseId << 8) | rank`** — apply uses rank `00`,
remove uses rank `01`; the payload embeds the same `baseId` at offset **[22..26]**.

**The data tail has exactly one form: 54 bytes** (`MagicBuffDataCodec`). Across all 103
`Captures/*.tshark.json` the only s2c `MagicBuffIIR` tails are **54** bytes (×1412) and **0** (×578 — the rank-1
end twin). A 50-byte tail occurs zero times. `[V2: Captures/*.tshark.json — every s2c body whose u32 length is
followed by 6b87e316; scan reproduced by Faolan.Tests/MagicBuffDataCodecTests]` The client's
`MagicBuffIIR_c::ReadSubClass` reads 4 bytes past the end of a 50-byte tail and **rejects the whole record** —
silently, apart from the client log (`ReadSubClass for IIR 1804067606 (MagicBuffIIR_c) failed! datasize left in
stream=4, raw=76`) — so the buff simply never renders.

Two faults render nothing while the server-side lifecycle looks perfect (correct durations, clean expiry, removal
twins on the wire): passing `CastSpell`'s **bare base id** where `ApplySpell` wants the `(base<<8)|rank` **wire**
id, and emitting a tail length retail never sends. A golden test must assert against captured bytes, not against a
blob of our own making, or it cannot catch the second. **A buff bug that looks correct in the server log is almost
always one of these two.**

**Mount buff — fully captured** (`NecroL80_mage-necromancer_login_mount_move_dismount`, the only 2
ApplySpell packets in it): mount up = self ApplySpell **`0x31EB1500`** + a **54-byte** payload
(`…0031eb15…` at [22..26]); dismount = **`0x31EB1501`** (base|rank 01) with an **empty** payload. So the mount
**buff** apply/remove has a real oracle — distinct from the DemoL80 `0x3BAD7D` summon.

**The world-entry mount restore is a fresh apply, and that is what retail does.** The changemap capture
`NecroL80_mage-necromancer_login_leave_king_conan_castle-Dismount` shows the whole sequence: riding out of the
no-mount King Conan castle into a mountable zone, retail emits five adjacent records —

```
FullPlayerCharacterIIR  ->  GameTimeIIR  ->  ride buff 0x31EB1500  ->  Shield of the Risen 0x3DFA4800
                                          ->  StatUpd (Mount 0x00BA = 0x313C9B00, MountMonsterScale 0x00BB = 100)
```

That entry-restore ride buff is byte-identical to a player-initiated mount cast **except for the remaining
duration and its absolute expiry stamp** — 6 bytes of 84: retail restores with the time left, not the full
duration (`NpcSpellCastCodecTests.MountRideBuff_EntryRestoreMatchesAFreshCast_ExceptTheRemainingTimeAndItsExpiry`).
So there is no "already active" or silent variant of the record, and the FullChar snapshot carries no active-buff region for one to
live in. Reconstructing the mount silently inside the snapshot would be an invention rather than a mirror of retail.
What retail differs on is **position**: it sends the restore inside the entry stream, immediately after the snapshot
and `GameTimeIIR`, so `RestoreMount` runs at the end of `SendBurstlessWorldEntry` rather than from the
post-`0x205F` flush — the same reason `GrantCharacterSpells` runs there (so it does not re-toast).

**Buff persistence across relog.** Self-buffs survive a logout **with their remaining time**. The live
`WorldEntity.ActiveBuffs` is savegame state, so `PlayerPersistenceService.SavePlayerState` (logout + the 5-min
autosave) snapshots each self-buff to the `CharacterBuff` table — `BuffId`, the effect `Nonce`, and an absolute
`ExpiresAt` — and `RestoreBuffs` re-applies them **inside the world-entry flush** via `RestoreEntryBuffs`, alongside
`RestoreMount` and `SendShieldOfTheRisen`. None of the three may run from the post-`0x205F` flush: after the client
has left the loading screen an apply reads as a new application and fires the client's apply feedback on every login
and every playfield change (audible, for the mount). Restore rebuilds the
`ApplySpell` payload from those columns via `MagicBuffDataCodec` (not a
stored blob) with the duration recomputed to the time left, so the client counts down the **remaining** seconds and
the tick expires it on schedule. Only self-buffs persist (NPC-cast debuffs carry a volatile caster handle + a DoT
and are dropped); buffs owned by a dedicated re-applier — the login shield and the mount ride buff — are excluded
at save time so they aren't double-applied on entry (`BuffService.ShouldPersistBuff`).

**Shield of the Risen — verified in-client.** `SendShieldOfTheRisen`
(`BuffService`) applies the newbie-protection self-buff from `RestoreEntryBuffs` in the world-entry
flush, so it re-asserts on login and every playfield change, silently, in the position the changemap capture shows retail using. The one entry that does not get it is
`WorldEntryMode.CreateWorld` — a character's very first arrival is the intro cutscene, where the player has no
control, so the protection banner would paint over a cinematic and the shield would be spent by the first swing of a
fight they have not had yet. Every later login, including the first ordinary one after creation, applies it. The real
ids are bases **`4061768` (1h)** + **`3666828` (10h)**, both named "Shield of the Risen" in `Spells` with real
durations (`NecroL80_..._conans-castle-exit` rec#165/#736); `0x000B9000` is not it (that id is the "Exhausted" debuff). It
uses `MagicBuffDataCodec` — the 54-byte tail that is the only form retail sends — and retail shows exactly **one at
a time**, picked by playfield type: the 1h on an instanced
playfield, the 10h in the shared open world (we select by `Map.InstanceMode`, tracked in
`Session.ActiveShieldSpellBase`). The client renders it top-of-screen (protection banner) and auto-generates the
"You are protected …" line from the ApplySpell itself. It clears three ways: the **10h/1h timer** (the generic
`TickBuffExpiry`, like any timed buff), a manual `CancelBuff`, or — the newbie-protection rule — the **first
aggressive action**.

**Shield breaks on the first aggressive action.** `BreakShieldOnAggression` (`BuffService`) drops
the shield the instant the player commits an aggressive action — an offensive cast (target ≠ self), a ground AoE,
or a melee/unarmed swing — matching retail's "protected until you attack." For a *cast* it fires at **cast begin**
(the aggression is known upfront from the target/ground-cast), not when the cast time elapses. It sends the
**`LostGraceEffect`** on-screen feedback line (byte-exact `FeedbackXml.LostGraceEffect`, verified
against `NecroL80_..._conans-castle-exit` rec#508 where the loss happens mid-combat) **before** the rank-1 removal
twin, then drops the live buff and clears `Session.ActiveShieldSpellBase`. A self-buff cast never breaks it (the
helper no-ops when no shield is tracked). A pure **playfield swap** of the shield does not send `LostGraceEffect`
(rec#206/#1750 swap the 1h↔10h silently) — the toast means the grace was genuinely lost. The **timer-expiry**
path deliberately does not send `LostGraceEffect` (no capture oracle for the 10h duration).

## Cross-player action visibility
A player's combat/cast packets are framed to the **actor** only, so without relaying they are invisible to
other players in range. Retail relays them: the `Hoxxling …_other_playersvisible` capture shows s2c packets for
other-player handles (the `0x01316xxx` char-id range, distinct from the `0x000xxxxx` NPC range) — the **same
body** the actor's own client receives, only the frame receiver differs. Two relays run off the interest
`Known` set (so a still-loading viewer is never sent an action for a handle it hasn't built):
- **The behaviour gesture** — the `BehaviorControlCenter` animation (`BroadcastBehaviorToViewers`, from
  `BehaviorService`). **Relayed by default**, with one exclusion. An allowlist grows once per discovery, each
  time with the same symptom (an action visible only to the actor) — `/sit`, for one, arrives as
  `BehaviorId.Transition`.

  `--report bcc-relay` settles it off the corpus. Split every s2c BCC by whether its actor is the **recipient**
  (the recipient's own handle being the modal actor over that capture's c2s records) and retail relays a foreign
  actor's behaviour on **19 of the 23 ids the corpus carries** — `Transition` 1,233 relayed records across 81
  captures against 719 echo-acks, `Emote` 24,764 across 88.

  Exactly one id is excluded: **`Mount`**, 100 s2c records every one an echo-ack, over 25 captures that all
  carried foreign BCC actors — *a miss needs that control*, because a zero is otherwise just "nobody else did it
  nearby". It has a mechanism too: the viewer's mount visual is the ride buff + `StatUpd(Mount, MountMonsterScale)` that
  `MountService.SeatAndPersist` already broadcasts, so relaying the BCC would double-send it.

  `Search` (n=4), `Climbing` (4) and `Tradeskill` (2) are zero-relay as well and are deliberately not
  excluded: at that n a zero is not a rule, and the base rate among ids with a real opportunity is 19 of 19.

  The corpus is single-client, so "relayed" here means *the client is asked to render this behaviour for a
  handle that is not its own* — mostly NPCs. It does not by itself prove retail relays a **player's** instance to
  another player. What it does establish is the client-side half, which is the one that matters: nothing
  downstream of the record knows whether the foreign handle is an NPC or a player.
- **The spell effect** — the `ApplySpell` (`0x6B87E316`) itself (`BroadcastSpellToViewers`, from
  `SendMagicBuffIir`), so the buff/effect that lands renders on nearby clients, not just the gesture.
- **The buff's end** — the rank-1 end twin (`SendBuffRemoval`) relays the same way. A buff other clients were told
  to start has to be told to stop, or their copy never ends (the spellweave trance shows it most visibly: viewers
  see the caster hold the weave pose forever). The capture
  streams both other-player **self-buffs** (e.g. player `0x01316e68`) and **offensive casts** (player
  `0x01316cee` on NPC targets) to the observer, framed to the observer's endpoint. Verbatim-relay + Known-gating
  locked by `CrossPlayerSpellRelayTests` against the captured body.

## The kill chain

Retail announces a kill streak with `ChainKillIIR` (`0x0EED7068`) on the **player's own handle**. The whole
grammar is measured off the corpus by `--report chain-kill` over its **67** records:

| | |
|---|---|
| counts sent | `2` ×32, `3` ×3 — never 1 |
| every non-zero is closed by a `0` | 32 of 32 |
| that closing delay | median **8.97 s**, spread 7.90–9.22 |
| escalations (`2` → `3`) | 1.36–7.83 s, i.e. inside the window |

So it is a chain of kills with a **9-second window**: the first kill starts one silently, a second inside the
window announces `2`, further kills escalate, and the chain closes with an explicit `0` about nine seconds after
the last kill. `WorldEntity.RegisterKillInChain` / `TryLapseKillChain` hold the state,
`CombatService.AnnounceKillChain` sends the kill side and `WorldSimulation.TickKillChains` the closing `0`.
[V3: KillChainTests.AnAnnouncedChainLapsesExactlyOnce_AndAnUnannouncedOneNeverDoes]

**It is not paired with the kill counters.** Stats `0x6A` (106), `1000069` and `1000070` move on kills in a live
session, but over the whole corpus **0 of the 67 arrivals coincide with a move of any of them**. Those three are
the persisted daily kill counters the client's own stat-name table names (`DailyPvEKills` / `DailyPvPKills`); the
chain is a live announcement and nothing else. What moves the daily counters is
in [daily-challenges.md](daily-challenges.md).

**The whole feature is one content switch.** `Content:KillStreaks` (default `true`, retail's behaviour) gates
`CombatService.AnnounceKillChain`, which is where a chain is *started* — with it off nothing is tracked, so the
tick's closing `0` has nothing to close either and no `ChainKillIIR` is ever sent.

The body is `ChainKillCodec`, read byte-exact off the client's own reader (`FUN_0079c0b0`).

## Fatalities

A killing blow makes the server apply a **fatality burst** to the killer — two self-buffs, plus anything that keys
off them. A **caster's** fatality is that burst alone; a **melee** fatality is announced earlier, in the killing
combo finisher's ack, which is what makes the client play the execution (see *Melee fatalities* below).

Worked example, `xxx_mage-necromancer_login_play1_beach-to-enter-tortage_city` fr1267 — one frame, right after the
killing cast completes (`BccIIR seq=0x000A action=4`):

```
ApplySpell 5070797 "Fatality"        self, 0.1s
ApplySpell  791221 "Fatality"        self, 10s
StatDamage
ApplySpell 3666099 "Frozen Hatred"   self, 6s   - only when that buff is up
```

36 bursts across the corpus carry both `Fatality` ids; 21 also carry the Frozen Hatred proc. Every payload is the
ordinary 54-byte self-buff form (`MagicBuffDataCodec`) with magnitude **1** — a fatality needs no new
wire shape, which is why `FatalityService` is three ApplySpell sends and not a bespoke record
(`FatalityBurstTests` locks all three against the captured bytes).

### Melee fatalities

The three local barbarian captures (levels 1–15) carry **41 melee fatalities**, and every one has the same two-part
shape. Worked example, `1-10 barbarian` fr6544 → fr6561:

```
fr6544  s ApplySpell 3385319 "Fatality"      killer, self   - the execution starts
        s LookAtIIR  killer deselects
        s MoveTaskIIR victim: attach to the killer for the finisher's length (mode 9, then 6, then 11)
        s BCC Combat:Melee ack of the combo finisher        - middle words 6/7 = 3964230, 1
  ... 1.5 s: the execution plays; nothing at all is sent to the victim ...
fr6561  s LookAtIIR  victim deselects
        s MoveTaskIIR victim: death pose (mode 6) at the killer's position
        s BCC LimboDeath (41877) on the victim
        s ApplySpell 5070797 / 791221 "Fatality"   killer, self   - the ordinary burst
        s DamageResult  victim <- killer, 2512                    - the finisher's own hit, deferred
```

- **The finisher's ack names the execution.** Words 6/7 of its hit-result middle block
  (`BehaviorAcks.FatalityMark`) are the record id of a `<fatalitygroup>` in RDB 1010219 and the 1-based position of
  a `<fatality>` entry in it; the client plays that entry's `selftargetanimation` / `targetanimation`. 41 of 41
  fatal acks carry both, word 2 = `0x30` on all 41, and no other player swing has a non-zero word 6. Word 5 names
  the swing's direction ability on every fatal ack (`BehaviorAcks.DirectionAbility`, 17 of 17 eight-word acks).
- **The victim's result is marked executed.** Its lead word is `0x01000000` and its outcome word 6
  (`BehaviorAcks.ExecutedResult`) on all 17; cleave bystanders in the same ack and all 6,215 ordinary results carry
  lead 0. Without the mark the client starts the victim's half and returns it to idle alive when the attach ends.
- **The victim is pinned to the killer.** `MoveTaskNodes.ExecutionAttach` is retail's attach record byte for byte;
  its duration is the finisher's length on the killer's body (`FatalityFinisher.FemaleSeconds` /
  `FatalityFinisher.MaleSeconds`, below). Nothing else reaches the victim
  until its death (37 of 37 executions): a knockback or the finisher's spell landing on it replaces the attach, so
  `ComboFinisher.Deliver` skips a victim under execution.
- **Only a killing combo finisher qualifies.** All 41 acks carry `combo_attack_num`; no plain swing is ever one.
- **The group is the wielded weapons'.** A group is keyed by `criteria` (main hand) and optional `offhandcriteria`,
  in the numbering `Combos.Criteria` uses; one character draws the single 1H-Sword group and the dual-sword groups in
  one session, and the 2H-Sword and 2H-Axe groups (both criteria 28) in another. `FatalityGroups` makes the choice
  from the imported `FatalityGroup` rows.
- **The position counts only the finishers the level qualifies for.** Entries are listed by ascending `minlevel`,
  and every captured position is inside that prefix (`3964223`, minlevels 1, 1, 5, 30…, is drawn at 1–3 by a level
  10–15 character and never higher).
- **The kill lands mid-animation:** 0.1–4.3 s after the ack, median 0.9 s, unrelated to the finisher's length
  (`FatalityService.MeleeKillDelay`). It is posed dead first: target drop, death pose, LimboDeath, then the burst and
  the DamageResult. The pose sits at the killer's position as of the ack (33 of 37 at distance 0.00).

**The execution's length is the client's.** It is the killer's `selftargetanimation` clip on the killer's skeleton,
its `duration` divided by its `speedscale`, from the animation catalog RDB 1010511:1
(`AnimationCatalog.PlayingSeconds`). The skeleton's `tree` maps the gameplay name to a body's clip
(`fighting_fatality_weapon_1he_decap_attacker` -> `female_fighting_fatality_weapon_1he_decap_attacker`, duration 2.32,
speedscale 1.1), and its playing time is what retail sends. Every one of the 65 attach records in the three barbarian
captures carries exactly that value for the female human skeleton (30677), including 2.109091 = 2.32 / 1.1 and
4.166667 = 5.0 / 1.2. It is not the victim's clip: that one differs on 12 of the 17 captured (group, position) pairs.
The male human skeleton (9612) resolves every generic finisher by the same rule, with no male capture to check it
against yet. `FatalityExecutionTests` holds eleven captured attach durations to the seeded lengths bit for bit.

The `rdb-fatalities` import writes both lengths onto each `FatalityFinisher`, and it fails if a generic finisher has
no clip on either body. It also classifies each group (`FatalityGroupKind`): only the 23 weapon groups (164
finishers) are drawn. The stealth, class-exclusive, Khitai and scripted groups need a trigger the server does not
model. A killer with no world entity gets an ordinary kill rather than an execution, because the corpse has to be
posed at the killer's position.

`CombatService.AnnounceFatality` rolls it on a lethal finisher (`FatalityService.ChooseMelee`: the finisher chance,
then a group and entry). Lethal counts the finisher's whole damage: its swing and its combo spell, which
`ComboFinisher.RollDamage` rolls before the ack and `ComboFinisher.Deliver` then lands, since on this server the spell
carries most of a finisher's damage. It then sends the first frame and marks the victim `WorldEntity.BeingExecuted`,
which keeps the world tick and every other hit off it; `ScheduleFatalityKill` lands the blow and the burst after the delay. A melee
kill that was not announced is an ordinary death: the burst-only roll is for spell kills, and a pet's kill never rolls.

**Frozen Hatred's pet.** The necro spell `4377207` applies buff `4377209`, and its tooltip reads: *"When you
or your group perform a fatality and this buff is active, the Frozen Hatred pet appears and is under your control
for 60 seconds. If you already have a Frozen Hatred pet, the duration of the pet will increase by another 60
seconds. This timer is capped at 5 minutes."* That is implemented as `SummonTimedPetForPlayer` + the world model's
`WorldEntity.DespawnAt`, which the tick fades (`TimedDespawn`) — one field carrying both the lifetime and its
extension, clamped to the cap. The pet is NPC template **14580 "Frozen Hatred"**.

**The roll is retail's rate per kind of killing blow.** `--report fatality-rate` classifies every NPC death in the
corpus by the blow that landed it and pairs each fatality burst with its death (347 of 353 pair):

| killing blow | kills | fatal | rate | 95% CI |
|---|---|---|---|---|
| combo finisher | 1444 | 213 | 14.8% | 13.0–16.7% |
| earlier combo step | 95 | 0 | 0% | 0–3.9% |
| plain swing | 236 | 0 | 0% | 0–1.6% |
| unarmed | 40 | 0 | 0% | 0–8.8% |
| spell (cast, area effect, DoT tick) | 476 | 127 | 26.7% | 22.9–30.8% |
| someone else's blow, mostly pets | 1908 | 7 | 0.4% | 0.2–0.8% |

Both rates are flat. Finisher kills run 14.3%, 14.0%, 14.6% and 14.1% at killer levels 1–4, 5–9, 10–19 and 20–29.
By level gap (killer minus victim, all levels) they run 14.3% at ≤0, 16.1% at 1–3, 11.9% at 4–6 and 19.8% at 7+.
Spell kills run 22.1%, 29.9%, 25% and 23.8% over the same gaps. Level 80 runs 19% on finishers (26 / 137) and 22% on
spells (19 / 85), within the sample of the lower levels. The corpus has no kills between levels 30 and 79.

So `FatalityService.MeleeChancePercent` is 15 and `FatalityService.SpellChancePercent` is 27, gated by
`FatalityBurstTests`. A pet's kill does not roll.

RDB **1010219**'s `fatalitychance` is not the roll. Its 58 `<fatalitygroup criteria="…">` records carry 205 real
`<fatality fatalitychance="N" minlevel="M" …/>` entries, plus 3 dev rows at 9980%. The value is a percent, tiered by
`minlevel`:

| minlevel | 1 | 5 | 30 | 40 | 60 | 80 |
|---|---|---|---|---|---|---|
| fatalitychance | 5% | 10% | 15% | 20% | 20% | 30% |

Retail fires at 15% straight through the 5% and 10% tiers, and level 80's 26 / 137 rejects 30%. Retail never states
the chance on the wire: the client's `FatalityChance` (0x177) and `SpellFatalityChance` (0x17C) stats are in no
snapshot.

The spell rate does vary by caster. The Priest of Mitra's 3145430 runs 9 / 63 (14%), against about 30% for the
necromancer's and demonologist's main nukes. There are too few kills to model that per class.

The rates are measured, not stated by the client, so re-run `--report fatality-rate` and retune both constants as the
capture corpus grows.

**The animation is client-side — the server's only lever is order.** Three things the corpus establishes:

1. *No packet type is unique to a caster's fatality.* Comparing the s2c packet types in a window around **37 fatal** kills
   against **98 normal** ones: the only difference is the `ApplySpell` (`0x6B87E316`) carrying the Fatality buffs.
   The victim's death record is the ordinary kind — `field1` is always the creature's own death behaviour (41877
   humanoid / 215333 quadruped / 17036 demon) and `field3`/`field12` spread identically on fatal and non-fatal
   kills. So there is no separate "play the finisher" emission to reproduce.
2. **The burst comes before the victim's death records, 37/37.** The Fatality `ApplySpell`s land 7–20 packets
   ahead of the death-pose MoveTask *and* ahead of the death `BccIIR`, usually in the same frame as the killing
   blow: `xxx_mage-necromancer` fr1267 is burst → victim `StatDamage` → death pose → (fr1270) death BccIIR. Since
   the death record carries no fatality marker, this ordering is the only thing that can tell the client the kill
   *was* a fatality before it picks the corpse's animation — so `CombatService.OnNpcKilled` rolls and sends the
   burst first, then the death records.
3. *The finisher tables are weapon-keyed.* All 59 `<fatalitygroup>` records carry a `criteria` of 23 (1H-Sword
   family), 24 (1H-Axe), 25 (2H-Polearm), 26 (Ranged-Bow), 27 (1H-Blunt + stealth 1hb), 28 (2H-Sword/Axe),
   29 (2H-Blunt), 30 (1H-Dagger + stealth piercing), 32 (Ranged-Crossbow) or 53 (three scripted specials: the Iron
   Tower executioner, the Warmonk unarmed, Conan killing Thoth-Amon). Each names a paired `selftargetanimation` /
   `targetanimation` (e.g. `fighting_fatality_weapon_1he_decap_attacker` / `_victim`) with
   `poptargetonattractor="yes"` — the client snaps the corpse to an attractor and plays both halves itself.
   **[V0]** how a spell kill selects its finisher is not fully resolved, but it is not this table: 1010219 has no
   caster group, yet every captured fatality is a caster kill. The client's own `Magic/Animation` channel answers
   the "where else" half — on a spell kill it looks the finisher up as an **effectset**, by name:

   ```
   Magic.Animation - Effectset <searching> : fighting_fatality_magic_and_ranged_frost
   ```

   So the spell case is keyed `fighting_fatality_<weapon-class-family>_<damage-school>` (here the `magic_and_ranged`
   family + `frost`) through the same `Effectset <searching>` path every ordinary cast animation uses — not through
   1010219's paired `selftargetanimation`/`targetanimation`.

   **The finisher renders through the effect layer, not the animation layer** — which is why it is invisible to
   `AnimSys`, the channel that names every base/action animation the client plays. One retail caster fatality, whole
   frame (`#244580`, level-6 necromancer, spell kill; the finisher did play on screen):

   | in the frame | line |
   |---|---|
   | the trigger | `RECEIVED IIR: class BehaviorControlCenterIIR_c` |
   | the buffs | `RECEIVED IIR: class MagicBuffIIR_c` ×3 |
   | the buff's stat effect | stat `840` `0 → 20`, stat `536` `10000 → 12000` (+20%) |
   | the finisher lookup | `Magic.Animation - Effectset <searching> : fighting_fatality_magic_and_ranged_frost` |
   | **the finisher itself** | `GameCode.Effects - Starting 7 visual effect [ResourceID 1010207:3667002] on attractor 10 shutoff=1` and `[1010207:3667001] on attractor 35` |
   | the proc | `RECEIVED IIR: class PetIIR_c` + `[Frozen Hatred]::PlayBaseAnim` |
   | the victim | ordinary `combat_death` — `Die_fatality` (movementset actions 3108/2915, `Set:12509`) never ran |

   Both effect resources fire **exactly once** in the whole session, only here, and their ids sit far above the
   session's ordinary effect range — they are the fatality's own content. Meanwhile stat `840`/`536` revert at
   `18:12:10`, exactly **10 s** after the burst, which independently confirms the `791221` 10-second buff above from
   the client side.

   So the shape is: BCC action → two self-buffs (state) → an effectset named
   `fighting_fatality_<class-family>_<school>` → the effectset's resources started on attractors. `AnimSys` naming
   no `*fatality*` animation is not evidence of absence; the base-animation layer is simply not where it lives.
   Unresolved: the mapping from the effectset name to those resource ids. A melee fatality does use 1010219's
   paired animations, named in the finisher's ack (*Melee fatalities* above).

   (The client's rig also carries a bone named `rig_bone_decapitationhelp`.)

## Spell cast FSM
A player spell cast is a `BehaviorControlCenter` (`0x642CD3D6`) `Magic:Attack` action (`BehaviorId` 4), routed by
`BehaviorService` to `CastService`. The real spell id rides the action **trailer** (`[u32 from][u32 spellId]`), not
the protobuf `SpellTarget.SpellId` (that field is the constant `0xC350` type-word). The BCC **state word** (the
`u16` before `actionType`) is `3` = begin, `2` = **cancel** — capture-derived (`actions-described-in-chat`:
begin×2 / cancel×1; every cast in the ice-strike/casilda/casting captures is begin=3).

- **Timing:** begin → echo-ack (renders the cast bar) → hold the spell's `CastTime` (`Task.RunAfter`) →
  complete-ack (form-`0x0a`) → resolve the effect. `CastTime 0` resolves immediately.
- **Interrupt / move-cancel:** each begin captures a per-session `ActiveCastToken` (`NetworkClientSession`).
  The client sends its own `CastSpell` **state `2`** cancel when the player moves mid-cast (for both a locked cast
  and a ground-target AoE); the server also bumps the token from the move handler when it sees a real translation
  (`MovementService`, position delta > `CastMoveCancelEpsilonSq` so turning-in-place
  to aim doesn't self-cancel). Either way the deferred resolve sees a mismatched token and aborts (no complete-ack,
  no damage). The **client cast bar** is stopped by answering the cancel with retail's **state `0x0007` abort BCC**
  (`BehaviorAcks.CastInterruptAbort` / `CombatService.SendCastInterruptAbort`) — the begin's args (held as
  `Session.PendingCastArgs`) re-emitted at state `0x0007` with the cancel packet's tail; this drops the bar, cancels
  the animation and pops the client's "Interrupted" floating text (client-generated — no separate feedback packet).
  Byte-exact against `NecroL80_..._cast-interupt` (begin idx988 + cancel idx1006 → abort idx1013), golden-tested in
  `BehaviorAcksTests`. Echoing the cancel back instead leaves the bar running.
- **Ground-targeted AoE:** a spell aimed at a reticle position (no locked entity) carries the target Vector3 in
  the trailer (`[u8 kind=0][f32 X/Y/Z BE]…`) and has no `SpellTarget`; `CastGroundTargetScan.TryReadPosition` reads it
  (an entity cast sends `kind=1` and a garbage position). `CombatService.ResolveGroundAoe` then damages every
  attackable NPC (Disposition ≠ Friendly) within the spell's blast radius of the reticle — on empty ground it is a
  no-op like retail. A channeled one (`ChannelGroundAoe`) spreads the damage over ticks across the channel and
  re-checks the blast area each tick, so an NPC that wanders in is picked up; an interrupt stops it.

  **Both numbers are the client's own**, and neither is in the property run:
  - **Blast radius** = `Spell.AreaRadius`, the `Radius` key (11) of the spell's area-targeting GameAction element
    (`AreaFormula`, `ConeFormula`, `CoreFilteredAreaFormula`, … — `GameActionTypes.AreaTargetKinds`), one region
    over from the field run. In metres, on 1,023 of the 20,848 spells. Not the same thing as field 347
    `SplashRadius`, which is the collateral a single-target hit spills onto bystanders.
  - **Channel tick interval** = `Spell.ChannelingIntervalMs`, RDB field 447 `ChannelingInterval` (centiseconds
    ×10), on 516 spells. Corroborated independently: on every spell where a tick interval was also measured off
    the wire (`Spell.DotIntervalMs`, from captured `StatDamageIIR` gaps) the two agree exactly — Deathly Blizzard
    2,500 ms, Waves of Flame 1,000, Resting 500 — with no disagreement (`SpellAreaAndChannelTests`).

  **[V0]** fallbacks cover a spell the client states neither for. Deathly Blizzard is exactly that case
  for the radius: it states a channel interval and no area at all, so its blast is server-side and
  `GroundAoeRadiusUnits` (5 m, where the client's own radius distribution centres) stands in.
- **Channelled self-centred area:** a cast with a cast time and a channel interval whose castable carries area
  elements (`Waves of Flame`, `Thunderclap`, `Let Them Burn`, `Parasitic Soul Swarm`) applies those areas every
  `ChannelingIntervalMs` (after the caster's cast modifiers, stat 447) while the channel runs
  (`CastService.ChannelAreas`), from where the caster stands and faces at each tick; an interrupt stops it. The
  channel's end belongs to the completion alone, so it ticks once per interval strictly before it
  (`CastService.ChannelTicks`): `Waves of Flame (Rank 1)` is a 5 s channel at 1 s and retail ticks it four times,
  then completes at 5 s (the beach-to-Tortage demonologist capture, both full channels: begins fr9240 and fr9764,
  four ticks each, completes fr9283 and fr9813). Each tick lands the area's effect spell whole. The completion
  leaves those areas alone, and the single-target hit too unless the castable states one of its own: Waves of
  Flame's castable states none, while `Grip of Death` (3047249) states three health hits beside its 5 m area
  (`CombatService.StatesOwnHit`).
  [V3: ChannelledAreaTests.TheChannelEnd_IsTheCompletionsAlone]

  A cast's areas, instant and channelled, apply only when their own criteria hold (`CastService.AreasThatHold`),
  and one effect stated twice is two alternatives: `Waves of Flame (Rank 4)` states its cone at 5 m under
  operator 101 on `Ring of Fire` (4282304, not running) and at 8 m under operator 91 on it (running), and
  `Petrifying Gaze` (4379678) states the same pair. A running-gate behind selector 18 reads the cast's target and
  every other gate the caster: `Rebuke`'s second stage (4887864) is gated `18, 91 4882958, 91 4887864, Or` and
  lands once the target carries either stage, as retail's does (Priest of Mitra create-to-level-5 capture, fr7021
  then fr7216). For the caster a spell runs when it is on their buff bar or is a passive they know
  (`PassiveSpells`: no cast, a 10 ms duration and no mana, the shape of 113 feat-taught spells). The rule does
  not read the recast: 83 of the 113 state one, `Ring of Fire`'s 60 s among them.
  Knowing a castable is not having it up: `Life of Set`'s 3770009 area needs `Storm Blood` (3074161, a 10 s buff)
  not running, and the 4-hour Mitra prayers run only while their buff is.
  [V3: ChannelledAreaTests.RingOfFire_PicksTheWiderCone] [V3: AreaCriteriaTests.Rebuke_SecondStage_ReadsTheTarget]
  [V3: AreaCriteriaTests.LifeOfSet_NeedsStormBloodDown]

  The channel interval takes the caster's cast modifiers (stat 447) as the cast time takes stat 294, and a known
  passive's modifier rows reach the cast (`SpellModifierService`). `Ring of Fire` states one row per feat rank on
  each stat, row n gated `93 HasFeat <rank n>, 103 HasNotFeat <rank n+1>, 4 And` on wire feats 1100600..1100604
  (`SpellSpellStatModifierCriterion`), so only the trained rank's row applies: -0.1..-0.5 s off the interval and
  -1..-5 s off the cast. A fully trained Rank 4 is a 5 s channel at 0.5 s, nine ticks, the most any captured
  Rank 4 channel shows.
  [V3: AreaCriteriaTests.RingOfFire_TheTrainedRanksRowAlone_Holds]
- **Cones:** a `ConeFormula` area keeps only what is inside its arc in front of the source
  (`CombatTargeting.SpellConeHalfAngleDegrees`). The arc is the element's key 213 and is not imported; 45 degrees
  either side is what every `Waves of Flame` rank states (213 = 90), and a cone with another arc takes it too.
  [V3: ChannelledAreaTests.TheCone_IsNinetyDegreesInFront]

### A cast is two s2c behaviour records, and the cooldown rule has two exemptions

A count of s2c `0x642cd3d6` bodies in a window after a cast conflates other actors' behaviour with the caster's.
Measured over **all 687 captured casts**, attributing each
record to a cast by `(actor, args.1, args.2)` and each cast to its spell by the `Magic:Attack` **tail's u64 low
word** — which *is* the spell id, and is the only place a cast states one:

| phase sequence | casts |
|---|---:|
| `0x04` → `0x0A` (begin ack, complete) | 598 |
| `0x04` → `0x07` (begin ack, **abort**) | 46 |
| nothing at all | 25 |
| `0x05` alone | 7 |
| `0x04` → `0x0A` → `0x0F` (a commit after the complete) | 6 |
| `0x04` → `0x0E` → `0x0A` (a **delay** record mid-cast) | 4 |

**645 of 687 casts are exactly two records**, which is what we send: `SendBehaviorEchoAck` then the form-`0x0a`
completion, and `CastInterruptAbort` for the `0x07` variant. A window count of "7 to 14 per cast" is every entity in
a busy live playfield — an NPC's `Combat:Unarmed` swings, a `Limbo/Death`, and the ambient `BccAction` burst a dozen
unrelated NPCs share one timestamp for.

**The cooldown has the same shape.** Once each `DispatchLockTemplate` is attributed to a cast rather than a
window, retail locks **every completed cast of a spell that has a recast** — 102/102 buffs, and 100/101 nukes —
with two exemptions. `SpellCooldownPolicy` is that rule:

- **A recast of 1.0 s or less does not lock.** `Fires of Gehenna (Rank 1)` (recast 1.0 s) was cast **93** times
  and locked **zero** times; the shortest recast retail *was* seen to lock is 2.0 s, over eight distinct spells,
  and nothing in the corpus sits between the two. So `Smite (Rank 1)`, a 2.0 s cast with a 1.0 s recast,
  re-requested 2.43 s after the begin, is not evidence of a recast running from the cast begin: it is a button that
  was never greyed.
- **A pet-point summon does not lock.** The necromancer's eleven `Undead Minion:` / `Deathless Acolyte:` /
  `Dread Archmage:` spells all cost pet points and all state a 22.0 s recast, and across 28 captured casts retail
  sent no lock at all — while `Ancient Soul`, which summons too but costs no points, locks on 7 of 7. The
  discriminator is `SummonPointCost`, not "is a summon".

**The body carries the whole recast, not what is left of it.** 40 of the 43 spells the corpus locks read
exactly `RecastCentiseconds / 100`: `Flesh to Worms` is a 1.2 s cast with a 6.0 s recast and every lock reads
6.00. Subtracting the elapsed cast time is wrong in both directions at once for `Hellfire Breath` (a 2.8 s cast
with a 2.0 s recast): it would send nothing, because the recast has already elapsed by the time the cast
finishes, where retail sends a full 2.00. (The partial values `LockTemplateCodec` documents are the restore
shape — a relog re-stating time left on a running lock — not the cast shape.)

## Starting gear
A brand-new beach character is seeded its slave outfit in `CharacterCreationService.SeedStarterEquipment`, from the `StartingData` constants harvested from the `*create*` captures
(one row, only if absent — an existing equipment row is left as the player left it):
- **Wrist:** Slave Manacles (`StartingData.StartingWristItem` = 3361557, universal).
- **Clothing by sex** (`Character.Sex`): male = bare chest + Red Loincloth (legs, `StartingMaleLegsItem`); female =
  gown (chest) + matching bottom (legs), one of `StartingFemaleOutfits`. Garment colour is randomised per character
  in retail, so one representative set is picked at random per female character.
- **Weapon by class** (main-hand-**left** slot 0x06, `StartingData.StartingWeapon`), all twelve classes from their
  create captures: Barbarian, Ranger, Guardian, Conqueror, Dark Templar, Bear Shaman and Herald of Xotli → Broken Oar
  (23246); Priest of Mitra and Tempest of Set → Broken Bottle (215711); Necromancer and Demonologist → the other Broken
  Bottle (0x33D0A0); Assassin → Marlin Spike. **Per-class, not per-archetype**: the Mage archetype splits between the
  oar and a bottle, the Priest archetype likewise. Every class with two create captures shows the same item in both.
  The assassin's is the one row not read off the hand-over: its only create capture stops 5 s after `IntroDone`,
  before the grant, and the Marlin Spike comes from that character's next login. The Fleshy Club (a level-2 char) is
  not a create-flow starter and is excluded. [V3: StartingKitTests.EachClassStartsWithItsCapturedWeapon]
- **When each piece goes on.** The outfit and the manacles are worn from creation, so they show in the beach
  cutscene; retail equips them right after `CharCreationFinished`, before the beach teleport. The weapon is not:
  `StarterWeaponService` follows retail's beach sequence. On the beach cutscene's `IntroDone` the server sends
  `StartFixed3d` and the weapon's `DispatchAddItem` into bag slot 0 in the same frame. 7.0 s later, if the weapon is
  still in the bag, the server equips it to slot 6 unasked (`BehaviorAnimations.ServerEquip`, then the
  Equipped-slot `DispatchSetItemStat`), and at that same moment it starts client script group 3863579 whether or not
  it had to equip anything. A level 1-5 priest of Mitra capture shows the server equip (frames 2482-2520); in a
  level 1-10 barbarian capture the player equipped the oar at +6.4 s and the group still came at +7.0 s (frames
  3436-3473). [V3: BehaviorAnimationsTests.ServerEquip_MatchesCapture]

## Armour mitigation: the client's own pipeline

`FUN_0113ba00` (log channel `GameCode/ArmorMitigation`) is the client's mitigation computation, and it is the
authority for ours. Reading it, with stat ids as `CharacterStatId`:

```
armor        = stat 0x1C0 (Armor)            + stat 0x1C6 (PvP Armor)     when the PvP flag is set
protection   = stat 0x1C3 (Protection)       + stat 0x1CA (PvP Protection) likewise, for the magical branch
attrBonus    = (stat 0x324 (Strength) - 10) * 0.1        physical branch
             = (stat 0x328 (Intelligence) - 10) * 0.1    magical branch (0x32A Wisdom for damage types 6/7)
totalArmor   = (percentBonus * 0.01 + 1.0) * armor + attrBonus * TWK_ArmorAbilityModifier
adjusted     = (2.0 - level / stat 0x3C5) * totalArmor          level = stat 0x36
mitigationMod= (adjusted / (level * TWK_TargetPerLevelArmor)) * 100
roll         = 100.0 - mitigationMod
```

`roll` then indexes a **mitigation table** (`FUN_0145f050(table, 1, armorType, roll)`) which returns a
`(MinMitigation, MaxMitigation)` pair, and the final percentage interpolates between them:
`final = (max - min) * roll * 0.01 + min` (with a sign-flipped branch when `min < 0`). If the table has no entry
the client falls back to a closed form: `final = a / (base + a)` when `a >= base`, else `(a / base) * 0.5`, where
`base = level * TWK_TargetPerLevelArmor`.

Key consequences for our implementation:

- Mitigation is **level-normalised**: the same armour rating mitigates less as the character levels, because the
  denominator is `level * 137.225` (`TWK_TargetPerLevelArmor`, see [`../rdb/client-tweak-table.md`](../rdb/client-tweak-table.md)).
- **Strength adds armour** (Intelligence adds protection), scaled by `TWK_ArmorAbilityModifier` = 2.0 — attributes
  above the baseline 10, at 0.1 per point.
- The physical branch covers damage types 1/2/3/8; types 4/5/10 and 6/7 take the magical branch with
  `TWK_TargetPerLevelProtection` = 46.0625 and their own per-type stats (0x39E/0x39F/0x9D, 0x3A0/0x3A1).
- The `(2.0 - level/stat 0x3C5)` term is an apprentice/mentor adjustment - it is 1.0 when `stat 0x3C5 == level`.

### The mitigation table lookup (`FUN_0145f050`) — record layout

The lookup walks a `std::vector` (begin/end at table `+0x54`/`+0x58`) of **28-byte records** (stride `0x1C`), and its
own debug line names the fields:

```
[TABLE][MinMitigation: +0x0C][MaxMitigation: +0x10] [Range: +0x14 .. +0x18] [AdjustedRange: ...]
```

| offset | meaning |
|---|---|
| `+0x00` | byte selector — the call site always passes **1** |
| `+0x04` | i32 branch: **1 = physical, 2 = magical** (the caller's damage-kind, not an armour type) |
| `+0x0C` | **MinMitigation** |
| `+0x10` | **MaxMitigation** |
| `+0x14`, `+0x18` | the roll range this row covers, both offset by an adjustment passed in `XMM0` |

A row matches when `+0x00 == selector`, `+0x04 == branch`, and `range.lo + adj <= roll < range.hi + adj`; the caller
then interpolates between Min and Max. Worth noting: the "roll" the caller passes is the **constant 50.0**
(`0x42480000`, which is also what its `Roll:` log prints), so at this call site the roll is not randomised.

### Stat `0x3C5` (Apprentice Level) must be sent

Captured live from the client's own `GameCode/ArmorMitigation` channel with the character sheet open, which is what
triggers the computation — the client does not run it on incoming damage, so opening the sheet is the only way to
see it. This trace is from a session with `ApprenticeLevel` unsent:

```
[NecroL80] TotalArmorValue:2157 (Armor:2017, AttributeBonus:140, Strength:70, Penetration:0)
[NecroL80] ApprenticeLevel Adjusted ArmorValue:-168246
[NecroL80] Mitigation Modification:-1532.57
[NecroL80] Roll:50
No mitigation entry found for [Player:1][ArmorType:1][AdjustedRoll:1632.57]
[NecroL80] [Final Mitigation:0.938747]
```

Every number confirms the formula above to two decimals. `ApprenticeLevel` (stat `0x3C5`,
LDB 965) defaults to **1** when unsent, so `(2.0 − level/1)` = **−78** for a level-80 character: the adjusted armour
goes to −168246, the mitigation modification to −1532.57, the adjusted roll lands at 1632.57 — far outside any table
row — and the client falls through to its closed-form fallback, which is where the sheet's 93.9% actually comes from.
Sending `ApprenticeLevel = level` makes the term 1.0 and the numbers land at `adjusted = 2157`,
`mitigationMod = 19.65`, `adjustedRoll = 80.35`, inside the table's range. The server pushes it in the world-entry
stat block.

The trace also pins `AttributeBonus`: `((rawStrength − 10) / 10) × TWK_ArmorAbilityModifier` = `((710 − 10)/10) × 2`
= 140, using the ×10 raw attribute scale (the sheet's displayed "Strength: 70" is the rounded display value).

It also measures our gear-armour gap independently: the client's own gear armour is **2017**, where our
`ItemStatModifiers` model only **369** — because 9 of the 13 equipped pieces are template-scaled and carry no records.

### The table is empty on this build — so the closed form is the client's behaviour

With `ApprenticeLevel` sent, the adjusted roll lands at **80.35** (inside 0..100) and the lookup still reports
`No mitigation entry found`, with zero `[TABLE]` lines. Since the lookup logs a `[TABLE]` line for every row whose
selector+branch match — on both the range-hit and range-miss paths — zero lines means no row matched
`[Player:1][ArmorType:1]` at all. `ARMOR_MITIGATION` *is* loaded (the client logs `Loaded ARMOR_MITIGATION`), so the
vector the lookup walks is empty. That also explains why a content scan of 1.8 GB of the client's writable memory for
the 28-byte record pattern found nothing.

So on this build the closed-form fallback is not a degraded path — it is what the client always does:

```
target = level * TWK_TargetPerLevelArmor            (137.225)
final  = adjusted >= target ? adjusted / (target + adjusted)
                            : (adjusted / target) * 0.5
```

Verified to seven decimals at both trace points: `(2157 / 10978) * 0.5` = **0.0982419**, exactly the client's
`Final Mitigation`, and the unsent-apprentice run's 0.938747 comes out of the same expression with adjusted = −168246.
`CombatResolver.MitigationFraction` implements this, pinned by `CombatResolverTests`.

### The magical branch, from the same trace

The magical branch logs no intermediates — only the shared `Roll` / `Final Mitigation` — but the same trace carried
two magical lookups, and they solve exactly against `target = level × TWK_TargetPerLevelProtection` (80 × 46.0625 =
**3685**):

| ArmorType | AdjustedRoll | Final Mitigation | ⇒ adjusted | NecroL80's sheet |
|---|---|---|---|---|
| 1 (physical) | 80.3516 | 0.0982419 | 2157 | armour 2017 + 140 |
| 2 (magical) | 90.7191 | 0.0464043 | **342** | Protection Cold / Electrical / Fire = **342** |
| 2 (magical) | 98.5075 | 0.00746269 | **55** | Protection Holy / Unholy = **55** |

Each `adjusted` is exactly a Protection score off her character sheet, and `100 − adjusted/target × 100` reproduces
both logged rolls to the precision the client prints. So `ArmorType` is the branch (1 = physical, 2 = magical), and
the magical curve is the armour curve with a different per-level target — implemented as
`CombatResolver.ProtectionMitigationFraction`.

The attribute term (`TWK_ProtectionAbilityModifier` = 0.5 on Intelligence for damage types 4/5/10, Wisdom for 6/7)
contributed zero in both points: the client's stat store carries the baseline 10 for those attributes rather than
the sheet's computed totals, so the term is real in the client's code but nil in practice. It is
implemented anyway, because that is what the client computes.

### Confirmed on a second character

DemoL80 (Demonologist, level 80) on a fresh login with `ApprenticeLevel` sent — the adjusted value is not inverted,
and all three lookups reproduce the implemented curve exactly:

```
TotalArmorValue:2043 (Armor:1903, AttributeBonus:140, Strength:70, Penetration:0)
ApprenticeLevel Adjusted ArmorValue:2043
Mitigation Modification:18.6099
No mitigation entry found for [Player:1][ArmorType:1][AdjustedRoll:81.3901]  -> Final Mitigation 0.0930497
No mitigation entry found for [Player:1][ArmorType:2][AdjustedRoll:92.673]   -> Final Mitigation 0.036635
No mitigation entry found for [Player:1][ArmorType:2][AdjustedRoll:96.7707]  -> Final Mitigation 0.0161465
```

`(2043 / 10978) × 0.5` = 0.0930497 and `2043 / 10978 × 100` = 18.6099; solving the magical rolls back gives
Protection 270 and 119, whose fractions are 0.036635 and 0.0161465. **Six verification points across two characters**,
all exact — pinned in `CombatResolverTests`.

The level normalisation itself is confirmed at **level 23** (AssassinL23, assassin), where the protection target is
`23 × 46.0625` = 1059.4375 rather than 3685: logged roll 98.7729 / final 0.00613533 solves to protection 13, and
`(13 / 1059.4375) × 0.5` = 0.0061355. Four level-80 points could not distinguish a per-level target from a constant
one; this one can. `ApprenticeLevel` also arrives correctly at a non-80 level (`965=23`).

One modelling caveat: the client's protection is **not necessarily integral** — AssassinL23's other
group solves to exactly **19.5** (roll 98.1594 → final 0.009203). `CombatResolver`'s `uint` rating therefore rounds,
so a defender with a half point of protection mitigates a hair less than the client would say.

The table's data is not located, and on this build it does not matter. It is `ARMOR_MITIGATION`, one of the client's
25 named data tables (`docs/rdb/client-tweak-table.md`), parsed by `ArmorMitigation_c` — but unlike
`HitsManaAndStamina_c` it carries no record-size assert to identify the RDB entry by shape, it is in none of the ~55
RDB types dumped, and a content scan of the live client's 1.8 GB of writable memory for the 28-byte pattern above
finds nothing. The 28-byte struct above is the in-memory form; the parser may expand or reorder the file records, so
matching the file by this stride is not guaranteed. The routes to it are `ArmorMitigation_c`'s own read method, or
the vector reached by following the table singleton (`FUN_0113d9a0`) rather than by scanning for a pattern.

## A cast's damage is the spell's, not the level's

The per-spell power is the **health magnitude the spell's own RDB template states**, the same rows `SpellStatEffect`
carries for heals, with the sign the other way round:

| spell | stored on stat 27 | at the vitals ÷100 scale |
|---|---|---|
| `Ice Strike (Rank 2)` | `-4300 .. -5000`, ramping to `-7100 .. -8260` over levels 20-34 | 43-50 → 71-82 |
| `Ice Strike (Rank 6)` | `-16300 .. -18950`, ramping over levels 80-100 | **163-189.5** |

**The client itself renders the second row verbatim** — `--report spell-tooltip --report-arg 144315@80` prints
*"163-189.5 points of Health"* from our own decode — so the number is retail's, not a curve fitted to it. **2,149**
shipped spells carry one, which is what makes this per-spell rather than per-rank-of-one-spell.

`CombatService.StatedHit` resolves it (level band, then the ramp inside the band, then a roll across the stated
range like a weapon's min..max) and hands it to `CombatResolver.ResolveSpellDamage` as the base term. Magic Damage
adds flat on top and the spell-line feat boost scales the finished number — the stated hit replaces the level
curve, it does not bypass the rest of the pipeline.

**The level placeholder (`20 + level*5`) remains** for a spell that states nothing, and that is most casts in
practice — an unarmed swing's ability id, an NPC cast, any spell with no template row. A stated hit of 0 means "this spell says
nothing", not "this spell does nothing".

**A hit stated below one point is still a stated hit, of 1.** The rows are hundredths, so `Intense Heat` (1136581,
Incinerate's splash) at `-42 .. -275` over levels 20-100 is 0.42 at level 5 and divides to 0. Read as "states
nothing", it took the placeholder and a level-5 splash hit for 45 beside a 39-46 point `Fires of Gehenna (Rank 1)`.
`StatedHit` decides "states a hit" from the stored sign, before the division. Retail lands the fraction itself
(Incinerate (1)'s splash sends -20 and -27 hundredths); rounding up to 1 is a limit of this server's whole-point
health pools, not something the client asks for.
[V3: SpellStatedDamageTests.ASubPointStatedHit_IsOnePoint_NotThePlaceholder]

**A periodic row is the DoT engine's**, and it is excluded from the instant path: the period is what separates two
mechanics stated on one stat (`Daggamalt`'s 405 HP at once against its 67.5 HP every second), and **726** shipped
spells state both — counting the ticks as instant magnitude would apply them at the moment the spell lands. The ticking half is `Spell.DotDelta` / `DotIntervalMs`.

### The stated hits reproduce retail at Tortage levels, to within 1%

`StatDamageIIR` names the spell that caused it (`spellBaseId`, the third tail word), so the corpus can be joined
to the catalog per spell rather than per damage school. Two spells carry enough player→NPC hits to have a median,
and both land on the number the template states for the caster's own level — **unmitigated**:

| spell | ramp | our mid-roll at the caster's level | retail median | n |
|---|---|---:|---:|---:|
| `Flesh to Worms (Rank 1)` | 480→1530 over levels 2-24 | **720** (level 5-6) | **723** | 233 |
| `Ice Strike (Rank 1)` | 3330→4100 over levels 7-19 | **3780** (level 9-10) | **3752** | 201 |

Both casters' levels are independently known from the same sessions, so the level is not fitted. The stated
minimum shows up too: `Flesh to Worms`'s smallest observed hit is **489** against the 480 its level-2 endpoint
states.

**The same join says the model is incomplete at level 80.** Five spells cast by the level-80 necromancer all
land at a consistent **≈4.7×** their stated hit — `Ice Strike (Rank 6)` 4.1, `Pestilential Blast (Rank 6)` 4.7,
`Gangrenous Stench` 4.9, `Deathly Blizzard (Rank 5)` 5.0, `Flesh to Worms (Rank 5)` 5.2 — against base
magnitudes that differ by 3×. A constant *additive* term would not do that (the implied addend ranges 23k-66k);
a multiplier does, and the spread is what a roll across each spell's own stated range produces. So
there is a multiplier on top of the stated hit that we model as a flat addend (`ResolveMagicDamage`), worth ~4.7×
averaged over a level-80 necromancer's targets and ~1.0× to a Tortage character.

What is established about that multiplier:

* **The client never computes a spell's hit.** The magic-damage accessor `FUN_01118ce0` has exactly four
  callers, and all four are the character sheet's per-school "Magic Damage" rows (stats `0x36C`–`0x36F` / `0x9E`,
  rendered through `%s` with the LDB-634 labels). No tooltip branch reads it, so a tooltip on a geared character
  shows the raw stated hit — the multiplier is server-side and the client cannot state it.
* **Its inputs are not on the wire either.** Across every level-80 capture the only caster stat pushed is
  `MagicRating` (`0x39B`, 317.00); `SpellDamageMultiplier` (`0x218`), `BaseSpellDamage` (`0x411`),
  `MagicDamageModifier` (`0x35D`), the school ratings and the attributes never travel, and the snapshot sheet is a
  template (Intelligence 10 at level 80).
* **RDB field 49 `Spell Damage Coefficient` is not a multiplicative coefficient**: it runs 65 / 61 / 26 / 23 / 20
  on Ice Strike R6 / Deathly Blizzard R5 / Gangrenous Stench / Pestilential Blast R6 / Flesh to Worms R5 while the
  observed ratio runs the other way (4.1 → 5.25). Read additively — `stated + R × coeff` — it narrows the implied
  addend from a 3× spread to 849…1148 display units of `R`, which is suggestive of "a share of the caster's magic
  damage" and no more: only one caster lands direct-damage hits, so `R` cannot be separated from anything else.
* **The 4.7× medians are mixtures.** Ice Strike's 105 hits cluster at ~45k / ~68k / ~88k (2.5× / 3.9× / 5.0× the
  stated mid, with a ~2× tail at 130k–210k); Deathly Blizzard's sit in one band. Per-target populations, not one
  ratio.
* **The ~4.7x is not per-caster - it is per-target** (`--report spell-damage-ratio`). Split by the creature being
  hit instead of aggregated per spell: within one target the spread is 1.03-1.11, i.e. the spell's own stated roll
  and nothing else, while across targets in the same capture, from the same caster at the same level with the same
  spell, the mean ratio runs 2.53 to 8.02. A per-caster multiplier cannot vary between two mobs killed a minute
  apart.
  * **A crit is a clean x2 and has to come out first.** Every target's hits are a tight base cluster plus
    occasional outliers at almost exactly twice it - `Pestilential Blast` on Boros is ten hits of 15,444-16,900
    and one of 32,199; on Argus five of 15,402-16,531 and two of 33,562/33,769.
  * **With crits removed the ratio falls with the target's level**, flat for anything below 78 and stepping
    down sharply at the top:

    | target level | hits | targets | mean ratio |
    |---|---:|---:|---:|
    | under 20 | 4 | 3 | 5.96 |
    | 20-39 | 108 | 19 | 5.51 |
    | 40-59 | 38 | 7 | 5.39 |
    | 60-77 | 125 | 16 | 5.13 |
    | **78-80** | **151** | **10** | **2.64** |

    So the "4.7x" is an average over a target mixture that is mostly low-level mobs, and against the level-80
    creatures a level-80 player actually fights it is **2.64**.
  * Which end is the caster's own term is not settled: read as mitigation the caster puts out ~5.5x and a
    level-80 target absorbs half of it; read the other way the caster term is ~2.6x. Separating those needs a
    target whose armour we know. Levels 1-6 are unaffected either way - the ratio there is 1.00.
* **The corpus holds two level-80 player casters.** The necromancer and a **demonologist** (`DemoL80`) both cast
  at the cap. Every captured demonologist hit is a `HitPercentage` (53007) - `Spellweaving`, `Archfiend` - which
  states a percent of the target's pool and therefore has no stated magnitude to ratio against. The separating
  capture is a session in which that character lands a direct-damage nuke.
  Include the percent kinds by accident and the corpus produces a per-caster constant, wrongly: dividing each median by its "stated" 1 / 2 / 5 gives a clean per-caster constant - 6341 for the
  necromancer, 6126 and 5949 for the demonologist, the second moving between that character's own sessions.
  Two casters, one level, different constants, one of them gear-shaped. They are **target health pools**
  (634,100 / 612,600 / 594,900). The report excludes 53007 for this reason.
* **`DPSHit` (53013) spells are deterministic at 80** — `Curse of Blood` lands 764.80 on 46 of 79 hits and
  `Glacial Tomb` 585.72 on 38 of 56 — and read as `Value × K`: 3.00 × 254.93 (unholy) and 2.50 × 234.29 (cold), i.e.
  one constant per school that is not any pushed stat. Whichever server-side number that is, it is the same one
  the multiplier above is made of, and a second level-80 caster is what would separate it from the level.
* **The multiplier factors.** The unholy-to-cold ratio is **1.088** on the
  deterministic DPSHit pair (254.93 / 234.29) and **1.082** on the direct-damage medians (unholy mean 4.93×,
  cold mean 4.55×, across five spells whose bases differ 3×); and direct-to-DPSHit is **1.93** for unholy and
  **1.94** for cold. Two families, two schools, and the same two numbers come out of each cut — so what the
  server applies is a product of a per-school caster term (the same one in both families, ≈1.085 apart between
  unholy and cold on this character) and a per-family term (direct ≈1.94× what a DPSHit element gets, whatever
  the school). That is the shape a second caster has to reproduce: the 1.94 should hold and the 1.085 should move
  with gear. Read additively instead (`Value + coeff × R`, coefficient 100 on both DPSHit spells) the pair gives
  `R` = 464.80 unholy / 335.72 cold, which is the same 1.38 spread — the two readings are not separable on one
  caster, and neither is modelled.

## Where the combat numbers come from

The damage constants in `CombatResolver` are labelled **MEASURED** or **PROVISIONAL**, and the class header
explains the method. In short:

```zsh
dotnet run --project Faolan.Importer -- --report npc-damage --captures <data-repo>/Captures
```

joins every captured damage record to the attacker's/target's **spawn level** and prints
hits/min/median/mean/max per level per damage school, in both directions. The sample size sits beside each
number, which is the point - a row built on four hits is visibly not a curve.

**Two packets, two meanings.** `DamageResultIIR` (0xFEC4158A) is the melee hit - one per swing, 91..133 at
level 1. `StatDamageIIR` (0xE9F24184) is spell hits and DoT ticks - small and repeating for a bleed, large for
a real cast. The word after `delta` in StatDamage is the damage **school**, not a stat id; censusing it as a
stat finds nothing and reads as "retail has no caster NPCs". Filtering by school shows magical casters at levels
1-6.

**`Spell.DotDelta` is a captured `StatDamageIIR` delta, so it is stored in wire units and must be converted
before it is spent.** Everything it meets in the simulation is display: `EntityVitals.Health` is the ÷100 vitals
value, and the melee curve is converted at its point of use for the same reason. `BuffTickService.DotEffect`
does the conversion once, where a spell row becomes a live effect, so the health application and the wire cannot
disagree; the stored column stays wire so its captured provenance stays readable. Unconverted, a DoT hits 100×
too hard — worse than an unconverted melee curve, which is bounded by the mob's level, because a DoT is a flat
constant that ignores both level and pool: `Rend` at −54/1.5s would empty a level-1 player's 88-point pool in three
ticks, and the corpus reaches −258,352 (`Chill (Rank 5)`).

**An NPC's tick scales with the NPC's level.** One spell's ticks span two orders of magnitude across the corpus
(`--report dot-damage`, every NPC tick by spell, caster level and victim level): Ripper Volley ticks −8 wire from a
level-3 beach archer, −276 at level 10, −537 at 20 and −878 at 30; Rend −8 at level 1, −186 at 12, −333 at 20. The
victim's level moves it far less. `Spell.DotDelta` is the tick the corpus caught most, which for both is the beach's,
so spent flat it ticked every Ripper Volley for the floor of 1. `Spell.DotDeltaPerLevel` is the median
`delta / casterLevel` over the ticks an NPC of level 5 or more landed on a player (the level 1-4 beach mobs sit far
under the line, ~2.7 per level for Ripper Volley against ~26 above it), harvested by the `dot-effects` module, and
`BuffTickService.NpcDotEffect` spends `rate × npcLevel` for an NPC's cast. The rate only rescales a spell that is
already a DoT: it is measured from every health record naming the spell, which for a spell with an instant hit
includes that hit. A player's DoT keeps its captured tick.

**What that delta does at the other end: it is the only field that moves a health bar.** The client's apply is
`StatDamageIIR_t` vtable slot 2, `FUN_008d5960`, and its whole stat write is one line —

```
SetStat(statId, GetStat(statId) + record.delta)      // 008d5b2d..008d5b5d
```

— run unconditionally once the carrier resolves to a `CoreCharacter` (the `0xC879` branch does the same
subtraction on a `Destructible`, which is a harvest node chipping down). Three consequences:

* **`statValue` is never read.** The client recomputes from what it already holds. It is still stated because
  retail states it — and because it is the only thing that pins the delta's scale.
* **`spellBaseId` is read in exactly one place**, `if (deathReason == 10)`, and nothing downstream depends on it.
  A record naming spell 0 is not voided; the `GetMagicSpell failed to load spell with id 0` seen in a client
  log beside one comes from one of the ~80 other callers of that function. A health record still names the real
  ability, because retail does — see `StatDamageSpellIdTests` — but that is fidelity, not a client requirement.
* **The delta is on the ×100 vitals scale**, like the stat it lands in. The corpus pins the two fields to each
  other rather than to an absolute: `statValue` equals the same handle's `StatUpdateIIR` stat 27 **exactly** (diff
  0 across twelve handles, up to 92 records each) and moves by exactly `delta` across 1,015 consecutive pairs.

A display-scale delta against a wire-scale pool moves a bar by a hundredth of the damage: a 12-damage hit takes a
20,200-wire bar (202 HP) to 20,188, redrawn as 202 — damage lands, the character dies, and the bar never moves; and
since `RegenIIR` carries the ×100, the only correction the client receives is upward and the bar climbs past its
own max. The delta is scaled once in `CombatService.SendStatDamage`, beside the health it has to agree with; gated
by `StatDamageWireScaleTests`.

`StatUpdateIIR`'s own apply (`FUN_007a00e0`) is a plain `SetStat` loop over every `(statId, value)` pair, with
**no vitals filter and no own-handle special case**. A client log showing stat 27 arriving and no
`CMsg_StatChange` following it does not say otherwise. `CMsg_StatChange` is a higher layer;
the absence of a line there is not evidence that the setter was skipped.

`deathReason` — the word after the two zeros, at `+0x40` — is not padding: the client writes it straight to stat
`0x152` (`CharacterStatId.DeathReason`), and it also drives a virtual call on the target when non-zero. The corpus
carries 0 (×2,201), 5 (×127) and 10 (×52) on health records; a census that excludes health records sees only 0.

**A DoT's cadence is measured, not read.** The record carries no period, so consecutive ticks of one spell on
one target are one tick train and the gap between them *is* that spell's interval — harvested by the
`dot-effects` importer module into `Spell.DotIntervalMs`. 55 of the 84 DoT spells in the corpus have one;
values are round half-seconds from 500 ms to 11 s, peaking at 1 s (16 spells) and 2 s (14). A spell with no
measured interval ticks at the 2 s fallback, which is the median of the measured set.

The other 29 are refused by the estimator (fewer than three usable gaps, or gaps too ragged to establish a
cadence), and refusing is the right outcome: a wrong interval silently misprices every tick of that spell, while no
interval falls back to a documented default. Re-running the module widens this as the corpus grows, so **new
combat captures are what moves it, not new code**.

The round-half-second **snap** is corrective, not cosmetic, and that is measured rather than assumed: over the
measured set the raw estimate sits a mean of **−0.05%** from the value it snaps to — no bias in either direction —
and the mean absolute distance falls from 5.3% on spells with 3–4 gaps to 3.3% on spells with 20 or more. That is
the signature of an unbiased estimator of a round interval with sampling noise, so the snap is removing that noise
rather than inventing a value.

A tick train is scoped to **one capture**: its key includes the target and caster entity handles, and those
are session-volatile and recycled, so pooling ticks across captures splices unrelated trains. Pooling the
resulting *gaps* is fine — a gap is a duration. Note also that the distortion is one-sided: a dropped or
unobserved tick merges two periods into one long gap and can never produce a short one, so the gaps of a real
DoT cluster at the interval with a long upper tail. That is why `DotIntervalEstimator` accepts on how tightly
gaps *concentrate* around the median rather than on their spread — a quartile bound rejects good data precisely
because a quarter of its gaps are doubled periods.

The same one-sidedness defeats the **median itself** once a spell's gaps are stretched: the median drifts into
the tail, and the tight cluster at the bottom is then measured against a number it has nothing to do with. So the
estimator's leading rule is a **tight-cluster** one — the first tight (±5%) cluster walking upwards, provided that
cluster still **contains the shortest observed gap** — with the concentration-around-the-median test answering only
where that declines.

**The known limit is the harmonic case, and it is not fixable from gaps.** A spell whose ticks are mostly
unseen has no short gaps left to reveal its fundamental, so its gaps concentrate on a *multiple* of the true
period — indistinguishable from a genuinely slower tick. `Aura: Fire Weave` is the one train in the corpus that
looks like this: 17 gaps clustering at 0.92 / 1.23 / 1.53 / 1.84, spaced by roughly 0.3 s.

**A harmonic/GCD estimator fails against a null.** Sweeping candidate periods is degenerate on
its own — the smaller the candidate, the better it fits, because every gap is within *p*/2 of some multiple — so
the residual has to be read against chance: residuals of unrelated data are ~U(−*p*/2, *p*/2), i.e.
rms = *p*/√12. Against that null the best fit these 17 gaps admit is a ratio of **0.656** (at 155 ms), while the
identical sweep over random gaps spanning the same range gives a median best of **0.701** and reaches **0.577**
in 5% of trials. So the observed fit sits inside the noise: **the gaps contain no recoverable fundamental**, and a
harmonic estimator would be fitting the sweep's own degeneracy. The measured 1500 ms stands as the only supported
value — 500 ms is not supported by these gaps either, nothing sitting near it.

The proviso is what makes the cluster rule safe: a tight cluster with other gaps *below* it is a harmonic, not the
period, so the walk stops once its window leaves the bottom behind. Without it the rule reads 4000 ms off a ragged
`{2.1 2.2 2.4 | 4.0 4.2 4.4 | 8.5 8.8 9.1 | 12.0}` train. It also makes *declining* the common outcome — over the
50 median-accepted spells the cluster rule agrees on 21, declines on 28 and disagrees on 1 — which is correct
conservatism, because a re-application's first gap is an arbitrary fraction of the period and sits below the real
cluster.

**That does not make the shortest gap an upper bound on the interval**: 41 of the 50 accepted spells have an estimate *above* their own shortest gap, precisely because
re-application fragments are common. Only a tight cluster is evidence; a lone short gap is not.

The two Ice Strike ranks are the worked cases and they agree at 2000 ms. Rank 6 is the *rescue*: 13 of its 38
gaps inside 3.5% of each other at ~2.15 s while its median is 4.20 s, so the median rule rejects it outright.
Rank 1 is the *correction*, and the reason the cluster rule leads rather than merely fills in: 42 of its 93 gaps
sit in that same ~2.15 s cluster, but its median is 2.365 s — only 10% high, yet the wrong side of the 2.25 s
midpoint, so the half-second snap would turn a 10% bias into **2500 ms**. It is the one spell in the corpus
where the two rules disagree.

### Healing: the instant half of a spell's effect

A spell's `SpellStatEffects` rows carry two different things, told apart by the record's kind: the **lasting**
stat deltas `BuffStatEffects` owns (+62 Hit Rating for 20 minutes) and the **instant** pool moves
`SpellPoolEffects` owns (a heal) — 52 class-castable spells and every health potion in the catalog.

| kind | | unit |
| --- | --- | --- |
| `Hit` 53002 · `DPSHit` 53013 · `InterpolatedHit` 53219 · `MagicHit` 53256 | a flat pool move | the ×100 vitals scale |
| `HitPercentage` 53007 | a percent of the pool | a plain percent |

**`HitPercentage` states its own unit through a carrier's name.** The dev spell `System Spell: Fire AOE damage
25% of Life` carries **−25** — so that kind is a percent of the pool rather than a value at the stat's display
scale, which is what tells the two families apart without a fit.

The stat says which pool (27 health, 506 mana, 504 stamina — all three ×100 by the client's own divisor table),
and the sign says heal versus damage. `Lifestrike`'s five ranks run 3400 → 33700, i.e. 34 → 337 HP.

**It fires once, and that is the whole difficulty.** These rows sit beside the lasting deltas on the same
spell, and the buff paths that touch a spell repeatedly — the relog restore, the expiry sweep, a re-apply that
refreshes a duration — must not carry them. So it hangs off `ApplySpell` ("a spell just landed on someone") and
`UseConsumable`, never off `SendMagicBuffIir`, which all of those go through.

**`-100000000` is a drain sentinel, not an amount** (`Demonic Puppet` carries it); applied literally it would
kill anything it touched.

**`MagicHit` carries no stat at all.** Its key list is `[39 Value, 71]`, so it can never name a pool. Read
positionally, key 39's own value lands in the stat column as stat 1 `HealthMax`, and the `Venomstrike`/`Banestrike`
rank ladders read as a max-health drain. See the key-addressing note below.

A consumable's heal sits behind the same "already active → no-op" guard the buff does, which is capture-derived
retail behaviour and, since all four pool-moving potions carry a 60 s duration, amounts to a 60-second potion
cooldown.

### A stat effect is addressed by key

`SpellStatEffects` is `(SpellId, StatId, EffectKind, Amount)`, and it must be filled by key, not by the positional
pair view (payload words 0 and 1, *whatever keys they belong to*). The positional view is only `(stat, amount)` for
the twelve kinds whose key list opens with key `0`. For the other 41 it silently files another field's value as a
stat id:

| kind | key list | what its "StatId" really was |
| --- | --- | --- |
| `StartParticleEffect` 53238 | `[209, 86, 138, 28, 29, 30]` | the byte length of a string (key 209 is text) |
| `NanoResistance` 53162 | `[152, 39]` | key 152 — reported as `Team` / `State` / `SellModifier` |
| `SetSpellLineRecastTime` 53077 | `[1, 39]` | a spell line |
| `MagicHit` 53256 | `[39, 71]` | key 39's own value |
| `Set` 53026 | `[55, 0, 39]` | key 55 — its stat is one slot along |

**The magnitude is the first key after the stat in the type's own key list**, which is one rule that gets all
twelve right: key `39 Value` on `Modify`, key `2` on `Hit`, key `168` on `InterpolatedHit`, key `174` (the ramp's
low endpoint) on `InterpolatedModify`, key `70` on `AddAbsorb`, and key `39` again on `Set`. It is also exactly
what the positional read gives wherever the stat comes first.

Over the shipped catalog the difference is **1,191 positional rows that are wrong** and **427 rows the positional
view cannot see**, because their stat is not at slot 0 (`Set` 155, `SpellLineStatModifier` 149,
`SpellStatModifier` 123). The `Yuggoth Rising` records that read positionally as "kinds" `1000, 2000 … 9000` are an
unregistered element, and are `Modify` with the same amounts.

The importer's delete is scoped to every record **parsed**, not to the spells that still have effects: scoped the
second way, a spell whose list becomes empty keeps its old rows for ever. `RdbFeatImporter`'s effect sync follows
the same rule.
[V3: SpellPoolEffectTests.EveryStoredRowsKind_ActuallyCarriesAStat]

### A spell can crit, and the client's own catalog says which and how hard

Two RDB spell fields say which spells crit and how hard (`ResolveOffensiveCast` applies them), and both are stats the client's tooltip renderer divides by 100
(`StatDisplayScale.Percent1`), so both are **hundredths of a percent**:

| field | client's name | records | modal value |
| --- | --- | ---: | --- |
| `147` | `SpellCriticalChance` | 1,224 | **250** = 2.50% |
| `129` | `SpellCriticalDamage` | 1,228 | **5000** = +50.00% |

**That damage figure corroborates a constant set independently.** `CombatResolver.BaseCritDamagePercent` is 150 —
a crit hits for 1.5× — and is marked provisional pending an in-client combat log. The client's own spell table
states +50% on 607 of the 1,228 records that state anything at all. Two independent directions, the same number.
[V3: SpellAreaAndChannelTests.TheModalSpellCritDamage_IsTheBaseCritThisServerAlreadyAssumed]

The caster's own Critical Rating adds to both on the same curve a swing uses, and the chance takes the same
`MaxCritChancePercent` ceiling. Like a melee crit it is not a distinct wire flag — retail conveys a crit by the
larger number alone (the `type` field is the attacker's damage school), so nothing new goes out.

**A spell whose record states no chance does not crit**, rather than falling back to the melee base. That base
exists because everyone crits sometimes with a weapon; extending it to the 20,278 records that state nothing would
give every one of them a 5% crit on no evidence, when the whole value of the field is the client saying which
spells crit. `Fires of Gehenna` and `Shockstrike` do; most of the catalog does not.

Roughly half the carriers hold a bare `1` on one or both columns, and it is deliberately not special-cased.
Read literally, a 1 is a 0.01% chance of a crit worth +0.01% — a spell that does not meaningfully crit, which is
self-consistent and is what a heal or a utility spell should look like. Special-casing it would be inventing a
sentinel the client does not have.

**The school numbering appends Cold after the nine** (placing Cold at 5 shifts everything after it one too high,
and a necromancer's unholy nukes read as *Holy* and their frost as *Siege*): `Slashing 1 · Piercing 2 · Crushing 3 · Fire 4 ·
Electrical 5 · Holy 6 · Unholy 7 · Poison 8 · Siege 9 · Cold 10` — plus `12` = environmental (fall damage,
[`environmental-damage.md`](environmental-damage.md)) and `23` = a heal, the one value that never carries a
negative delta. See `DamageSchool`, which also records the trap: the client's **PvP** invulnerability block does
list Cold in fifth place, so re-deriving the order from that block gets it wrong.

**The scale is settled**, which is what allows a damage number to be compared with a health pool. Pairing a hit
with the target's next health update does not work (4 usable pairs in the whole corpus - retail does not push
one per hit). The kill does: total damage dealt to an NPC that **died** equals the health its own spawn
declared, ratio 0.73..1.10. So damage, spawn health and player health share one unit.

That comparison is what rules out a `5 + 3 * level` NPC swing: 8 damage at level 1 against health pools in the
thousands is ~15x too weak.

**The NPC swing line is confirmed at the top of the range.** A level-80 necromancer fighting in
Poitain gives two unrelated templates at level 75, both within 4% of `level * 100` against a level-80 player -
`Hired Bodyguard` 7324 and `Zingaran Operative` 7200 versus a model of 7500 - and the same fight's combat log
shows the player seeing 67-92, so the wire figures are cross-checked rather than inferred. `level * 100` is not
an extrapolation from the beach.

**Read `--report npc-damage`'s BY ATTACKER section, not its level buckets.** A level bucket mixes a
304,944-HP `Poitain Guard` with a 4,605-HP `Zingaran Alchemist`, both level 80, and it also mixes attackers
whose level sits at very different distances from the player's. Attributed per template, with the capturing
player's level alongside, two effects separate out that the buckets render as one apparent cliff:

- a **level-gap penalty** - see below.
- **beach archers (level 1-5) deal ~0.2 of same-level melee** even at gap 0; above the beach a ranged mob hits like
  a melee one - see below.

### A shot is a different record from a swing

A ranged NPC's attack is `Combat:Ranged` (`BehaviorId` 0x10), not `Combat:Melee` (0x0F), and it differs from a
swing in three ways. Sending the melee ack for it plays a sword swing for a bow, and only the opening half of the
action.

| | melee 0x0F | ranged 0x10 |
|---|---|---|
| records per attack | **one**, seq 0x0004 (1,957 of 2,117) | **two**: seq 0x0004 BEGIN then 0x000A COMPLETE (212 / 196 of 424) |
| result-block tail | 81 bytes with one result | **82** - the same block plus one trailing `0x00` |
| `bcc_action_id` | the weapon's family, one id per direction (below) | 77813-77817, one per direction |
| combo rate | 427 of 1,504 acks (28.4%) | 57 of 418 (13.6%) |

The two records of one shot carry the **same** swing counter, the same combo id and a byte-identical tail, which
is what identifies them as one attack rather than two. `Combat:Unarmed` (0x11) is the melee shape and carries no
combo at all - 0 of 769.

The complete may also carry `anim_random` (CommandMessage field 4). It is on only 26 of the 196 captured
completes, so we omit it: that is sending a subset of what retail sends, not inventing a value.

The tail grammar accounts for all 3,687 captured attack tails across all three behaviours, including the ranged
trailing byte.

[V3: BehaviorAnimationsTests.ANpcShot_MatchesCapture - rebuilds both records of one captured shot byte-exact]

### The swing animation is a family, one id per direction

`bcc_action_id` names the swing animation, and the client plays it only when the id is in a family the creature
can perform. An unarmed ape sent a humanoid's two-handed overhead stands still while the hit lands. Every family is
five ids, one for each direction the hit result states (`0xC9` upper left .. `0xCD` lower right), with no
exceptions. The family is the weapon's on an armed NPC. With no weapon it is the body's, and the behaviour becomes
`Combat:Unarmed` (0x11). Only a humanoid wields what it wears: retail dresses the Rock Adder, a snake, in an axe and a
shield, and all 65 of its captured swings are the creature body's (`NpcWeapon.WieldedBy`):

| fights with | behaviour | UL | UR | overhead | LL | LR |
|---|---|---|---|---|---|---|
| 2h edge (Tortage Pirate) | 0x0F | 41906 | 41907 | 41908 | 41909 | 41910 |
| 2h blunt (Saddur) | 0x0F | 48878 | 48877 | 48876 | 48875 | 48874 |
| two daggers (Scavenger Lackey) | 0x0F | 49732 | 49730 | 49728 | 49733 | 49731 |
| two one-handers (Poacher, Pillager) | 0x0F | 43809 | 43807 | 43805 | 43810 | 43808 |
| polearm (Bat Pict Mauler) | 0x0F | 41813 | 41815 | 41814 | 41811 | 41812 |
| nothing, humanoid body (a Pict archer at melee range) | 0x11 | 41919 | 41917 | 41920 | 41922 | 41921 |
| nothing, creature body (Crocodile, Scorpion, Spotted Snake, Flesheater, Mutilator) | 0x11 | 195858 | 195856 | 195857 | 195861 | 195860 |
| nothing, quadruped body (Jungle Ape, Panther) | 0x11 | 215362 | 215363 | 215359 | 215360 | 215358 |
| bow, shooting | 0x10 | 77815 | 77814 | 77817 | 77813 | 77816 |
| an archer's 1h edge, alone or with a shield | 0x0F | 41837 | 41836 | 41838 | 41821 | 41840 |
| an archer's 1h blunt, alone or with a shield | 0x0F | 41775 | 41774 | 41776 | 41773 | 41778 |
| an archer's single dagger | 0x0F | 41743 | 41739 | 41740 | 41735 | 41742 |

`NpcWeapon.Swing` picks the row and `NpcSwing` holds it. The last three rows are
used for a drawn sidearm only (`NpcSidearm.SwingOf`): a mob that carries a one-hander as its own weapon, with a shield or
alone, still swings the two-handed blunt family.
Measured on the 1-10 barbarian capture, every plain NPC swing's action id against its hit-result direction, and for
the unarmed rows over the whole corpus (`--report npc-swing-actions`, every id a single direction); the tables are
pinned by `NpcSwingTests`.

**The body is the stat core's `Bcc` word** (`NpcBodies.Of`): 12488 humanoid, 10237 the creature rig, 3986836
quadruped. It partitions the death animation exactly over every template with a harvested death (10237 -> 17036 on
38 types, 12488 -> 41877 on 85, 3986836 -> 215333 on 8), so it also gives an un-harvested type its death
(`NpcBodies.DeathBehaviorId`): a Pict Panther no capture saw die still plays the cat death. A type with no stat core
falls back on its morph table (morphs: humanoid, none: creature). Every spawn path stamps both - placed, ambient,
encounter, GM-summoned and the necromancer's pets.

### An archer changes weapon at melee range

An archer strikes a target within melee reach and shoots one beyond it. It changes weapon to do so, right before the
attack that needs it, and stands where it is throughout. `NpcCombatService` decides it at each attack with the melee
mobs' own reach (`WorldState.NpcMeleeRange` flat, `NpcMeleeVerticalReach` in height) in both directions.

`--report npc-weapon-swap` measures it over the corpus. Of the ordinary archers, Bat Pict Hunter lands 291 of 293 blows
within 3u and none of its 353 shots, and Panther Pict Hunter 296 of 299 and none of 326. The change takes no time of its
own: a shot then a blow are a median 1.7 s apart, as two shots are.

The change is a `Combat:Equip` record (behaviour 0x09) per hand on the creature's handle, seq 0x0004, flags 8, numbered
by the counter its swings use:

| action | tail (88 bytes) |
|---|---|
| 41843 draw | `[bag cell][equip slot][item][item][0][item level][hash][key][key][null identity x2][0,0,0]` |
| 41842 put away | `[equip slot][bag cell][20 zero bytes][null identity x6][0,0,0]` |

| fights with | to melee | back to the bow |
|---|---|---|
| fists | put away 6->0, 8->1 | draw 0->6 bow, 1->8 quiver |
| one weapon | draw 0->6 | draw 0->6 bow, 1->8 quiver |
| weapon and off hand | draw 0->6, 1->8 | put away 8->2, draw 0->6 bow, 1->8 quiver |

With an off hand, bag cells 1 and 2 swap roles after each round trip.
[V3: NpcSidearmTests.TheRecords_MatchCapture] The report rebuilds all 12,715 captured records whose item the database
holds.

An archer spawns with its bow, so which sidearm a type draws is known only from its captured draws
(`NpcSidearmCatalog`). A creature keeps one for life. Nine types were captured punching instead, as Bat Pict Archer.
Four shoot at any distance and never strike: Bannerman, two Hell Walker Raiders and Skeletal Archer. A type never captured changing weapon keeps its bow, and so does one whose every sidearm has a hand missing from
the item table. [V0: what an archer never captured at melee range fights with there]

Changing at the attack is the ordinary archers' rule. The Khitai Soldier, Pikeman, Warfist, Instructor and Sergeant often
change with no attack near: 1,321 of their 3,735 main-hand changes have none in the 3 s after. What decides theirs is not
known, and this server changes them at the attack too. [V0: when the Khitai soldiers change weapon]

A blow carries the weapon's generic combo at the melee rate, except a polearm's, which never carried one in 2,202. A blow
deals 73% of the archer's shot (`CombatResolver.SidearmDamagePercent`): the median of 30 types, from plain blows and
shots of one type on one target in one capture.

A spawn record states what is in hand when it is sent, so a player who first sees an archer mid-fight is sent it holding
its sidearm, and no weapon change (`NpcSpawnBuilder.WithWeapons`). With one weapon drawn the quiver is still listed in
the off hand. [V3: NpcSidearmTests.ItsSpawnRecord_StatesWhatItHolds] An archer whose fight ends keeps what it holds until its next attack.
[V0: what an archer holds after its fight]

### A mob swings on arrival

Retail chases with mode-4 MoveTask segments about every 0.35 s and sends the opening swing, with the mode-8 face bind
beside it, a median 0.35 s after the last segment: 246 of 439 captured openings come within 0.5 s, and 90% within
2.1 s (`--report npc-first-swing`, which also prints the first engagements as timelines). The mob does not stand in
reach and wait. `WorldEntity.WindUpAttack` gives the same: while a mob or pet is out of reach its swing timer keeps
running down without firing, so it swings as it arrives once `WorldState.NpcAttackInterval` has passed since it took
the target or last swung, and a target stepping briefly out of reach does not restart the wait.

### The level-gap penalty is a slope that ends in a floor

A mob below the player hits for less, gradually at first and then hardly at all. `--report npc-hit-levels` takes
the victim's level at the moment of each hit (a per-capture "player level" read from the end of a levelling capture
scores every early fight several levels too wide) and compares each template's hits at a gap with the same template
and level at gap 0 or below, levels 6-40:

| gap (player level − mob level) | ≤ 0 | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8+ |
|---|---|---|---|---|---|---|---|---|---|
| hit × the template's own gap-0 hit | 1 | 0.90 | 0.95 | 0.69 | 0.61 | 0.50 | 0.16 | 0.04 | 0.05 |
| hits | | 727 | 281 | 418 | 530 | 286 | 131 | 54 | 186 |

`CombatResolver.LevelGapPercent` reproduces that as `100 / 90 / 90 / 70 / 60 / 50 / 20 / 6` percent, and
`ResolveNpcAttackDamage` takes the defender's level for it.

The high end measures the same slope once the level band (below) is in. Against one level-80 necromancer,
`Hired Bodyguard` (15441) deals 729 at level 70, 732 at 71, 938 at 73, 3125 at 74 and 7402 at 75 - ten-fold
across five of its own levels with the defender, its gear and the template held fixed, which is also what rules
**armour** out. Over the 2.0× band those are 0.05-0.06 (gap 7+), 0.21 (gap 6) and 0.49 (gap 5), and the same
fight carries the client's combat log, so the wire numbers are confirmed against 7–14 and 67–92 displayed.
Gaps 20-21 (`Striped Boar`, level 59/60) land 0.11 × line, the same floor.

**Measured, not recovered.** Retail decides this server-side and the client carries nothing to read: RDB
1000516 has only `TWK_TargetPerLevelArmor` / `TWK_TargetPerLevelProtection` / `TWK_Consequence_XPGainDecayRate`,
and it is undocumented publicly.

**The mirror case is not modelled.** Mobs one to three levels *above* the player land 1.68-1.80 × line against
1.40 at gap 0, which the level band already covers; the two single hits at gap −19 (5.15, 6.99) are not enough to
amplify on.

**The full hit grows faster than the level**, and beach archers sit a fifth below it - see below.

Still thin: caster NPCs above level ~10, and any capture pinning the player's own Critical Damage Rating.

### Attributing NPC damage: two measurement faults to avoid

Attackers reading 5–27× the curve look like an elite archetype. Most of that is the report, not the game:

1. **"The player" is the hit's own victim handle, not the capture's maximum player level.** A capture is not one
   player: any level-80 stranger who walks past is spawned into it, and the max stamps `pc lvl 80` onto every mob
   in the file. Attributed by victim, `Wild Boar` L25 goes from gap 55 / 19.58× to gap 1 / 2.15×, and
   `Vanir Sentinel` L26 from gap 54 / 14.65× to gap 0 / 1.61×.
2. **The target must be a real player** (a handle that received a `FullPlayerCharacter` snapshot), not merely
   "not a known NPC" — an *uncaptured* entity satisfies that as easily as the player does. Gated this way:

   | attacker | hits (not-a-known-NPC gate) | hits (real-player gate) |
   |---|---:|---:|
   | `Wild Boar` L25, median 5385 | 9 | **0** |
   | `Vanir Sentinel` L26, median 4191 | 25 | **1** |
   | `Tortage Pirate` L5 / L6 | 4 / 19 | **0 / 0** |
   | `Brutal Pirate` L5 | 128 | 83 (`x model` 0.95 → **1.04**) |

   `Vanir Sentinel`'s one remaining hit (127) is the only one aimed at the player; the 24 at ~4191 were never in
   this direction. The same gate removes two player→NPC rows built the same way (L25 13 hits, L26 32 hits) and a
   level-11 pair reading 84,653. So neither `Wild Boar` nor `Vanir Sentinel` is evidence about NPC→player damage
   in either direction.

The `x model` column scores against `CombatResolver.NpcAttackDamageWire`, the wire-unit entry point: captured
damage is a wire number, while `ResolveNpcAttackDamage` returns display units (÷ the vitals scale). Scored against
the display value, a level-1 `Pillager` reads as "139× the model" instead of 1.39×.

`Gaud Guardsman` (23.97×) is a **city guard**: 304,944 health and `Normalset = 32`, exactly like
`Tarantia City Guard`, `Poitain Guard` and every other town guard. It is not an ordinary combat NPC.

### The top of the level range hits ~2.8× the line, and the band below it climbs

What survives the scrub is not a boss row. The client's own rank tag (`NpcStatCore.NpcType`) refutes the boss
reading:

| attacker | level | `NpcType` | `Normalset` | hits | `x model` |
|---:|---:|---:|---:|---:|---:|
| `Wharf Rat Thug` | 78 | **4** (no title) | — | 18 | 2.80 |
| `Wharf Rat Thug` | 79 | **4** (no title) | — | 13 | 3.00 |
| `Ravenous Crocodile Follower` | 80 | **4** (no title) | — | 32 | 2.72 |
| `Boros` | 80 | **4** (no title) | — | 19 | 2.74 |
| `Argus the Thief` | 79 | 2 (`MiniBoss`) | 3 | 20 | 3.53 |
| `Eerika of the Maidens` | 80 | 2 (`MiniBoss`) | 3 | 18 | 3.41 |

**Four of the six carry no nameplate rank at all**, and `Wharf Rat Thug` is plainly trash. An ordinary mob in
the band hits like the "bosses" do, so the factor is about the band. The two that really are `MiniBoss`
sit about 1.25× above the untitled ones — which is the size an elite premium would be, and is two templates.

**The whole range follows a level band, not the line.** `--report npc-hit-levels`, every hit at gap 5 or less
divided by the gap slope above:

| levels | full hit × `level × 100` | hits |
|---|---|---:|
| 1-7 | ~1.0 (0.83 – 1.43) | 1,803 |
| 9-21 | ~1.5 (1.20 – 1.81) | 8,000+ |
| 22-30 | ~2.0 (1.78 – 2.14) | 2,128 |
| 75 | 1.92 (0.96 at gap 5) | 78 |
| 78-82 | 2.81 – 3.11 | ~290 |

`CombatResolver.LevelBandPercent` interpolates `100 %` at level 7, `150 %` from 9 to 21, `200 %` from 30 to 77 and
applies `280 %` from 78. The 9-21 and 30 anchors were tuned against every (mob level, victim level) bucket at levels
6-40 with 10 or more hits, where they leave no overall bias; archetypes still spread about ±22 % around them.
Levels 31-74 carry almost no captured hits and hold the value the 30 and 75 rows agree on. The level-75 templates
sit at gap 5 against a level-80 player, so their 0.96-1.35 is the band at half, not the line:

| attacker | level | `NpcType` | hits | `x line` |
|---:|---:|---:|---:|---:|
| `Hired Bodyguard` | 74 | 4 | 11 | 1.01 |
| `Zingaran Operative` | 75 | 4 | 10 | 0.96 |
| `Hired Bodyguard` | 75 | 4 | 19 | 0.99 |
| `Zingaran Stockpiler` | 75 | 4 | 14 | 1.35 |

The top factor is the untitled median (2.72–3.00 over 82 hits) rather than the median of all six, because
under-hitting is the cheap direction to be wrong in. Level 77 has seven captured hits (2.76), too few to move the
knee off 78.

**Health does not replace level as the base.** An elite's pool is what makes it an elite, so
`damage = k × the attacker's own max health` would explain "elites hit harder" with no archetype column at all.
Over the rows with ≥ 8 hits at |gap| ≤ 2 the two predictors are near-equivalent, which is not enough to move the
base of the damage model. The exact figures move as the corpus grows (the health spread reads 0.54–5.37 % over 25
rows, median 2.06 %), so read them off a run rather than from here. `--report npc-damage` prints the head-to-head.

### A beach archer deals a fifth of a mob that swings

Only on the beach (levels 1-5); above it a mob that shoots hits like one that swings. Independent of the level
gap, and visible at gap 0-1 where the per-level curve itself is verified. Measured by
joining `--report npc-damage`'s BY ATTACKER rows to each attacker's **main-hand weapon class**
(`Items.SearchCategory`, the client's own catalog value - never a name match):

| weapon class | templates | hits | median `x model` |
|---|---:|---:|---:|
| **bow (30017)** | 7 | 127 | **0.36** |
| 1h edge (30011) | 16 | 488 | 1.01 |
| dagger (30015) | 10 | 122 | 1.02 |
| 1h blunt (30012) | 7 | 63 | 1.15 |
| 2h blunt (30014) | 3 | 75 | 1.00 |
| polearm (30016) | 3 | 289 | 1.39 |
| none (animals) | 19 | 388 | 1.15 |

The factor is taken from the three **well-sampled** bow templates rather than the median of seven rows of wildly
different weight: `Poacher Marksman` 8758 at 0.17 (31 hits), `Poacher Marksman` 13961 at 0.18 (18) and
`Bat Pict Archer` 937 at 0.21 (70) - 119 hits, three templates, two zones, all at gap 0-1.
`CombatResolver` uses **19 %**, up to level 5.

Those three templates are all level 2-4, and the factor stops at the beach. `--report npc-hit-levels`, which takes
the victim's level at the moment of each hit, puts bow-holding attackers against the same `level × 100` line:

| levels | gap | templates | hits | median `x line` | melee, same band |
|---|---|---:|---:|---:|---:|
| 1-5 | ≤ 0 | 4 | 393 | **0.18** | 0.99 |
| 6-20 | ≤ 0 | 17 | 256 | 1.96 | 1.54 |
| 6-20 | 1-5 | 15 | 421 | 1.52 | 1.26 |
| 21-40 | 1-5 | 5 | 226 | 1.88 | 1.64 |

The first jungle archers sit on the melee line (`Panther Pict Archer` and `Red Hand Sentry` at level 6: 0.98 and
0.59; `Bat Pict Hunter` 1.37-1.96 from level 11), so `CombatResolver.RangedPercentAt` returns 100 % from level 6.
Applied at every level, the beach factor made every archer a 1-point hit: a level-10 shot is 190 wire, 1.9
displayed, truncated to 1.

Every melee class sits at ~1.0, which is what makes this a *ranged* factor rather than a per-weapon damage
model. A weapon roll would not produce it: the bow's own catalog damage (819-5733) is **higher** than the 1h
edge's (505-2864) - the opposite of what is measured.

`NpcWeapon.IsRanged` decides it from the spawn's `Pos 6` item, and `WorldEntity.RangedAttacker` carries it to the
tick. All 258 captured bow placements are at `Pos 6` and none anywhere else, so the main hand alone decides.
Crossbow (30018) and thrown (30019) count too - neither appears on an NPC in the corpus, but they are the same
kind of weapon and the beach measurement is "a mob that shoots you deals a fifth", not "item class 30017 does".

Applied to the mob's swing only, not to its spell: the factor is measured on `DamageResultIIR` hits, and it is the
arrow that lands soft. And it cannot hold at the bottom of the range - a level-3 archer's fifth
is 0.57 of a display point, and the floor of 1 keeps a landed hit from reading as a miss.

## The client's own combat log - an instrument the packets cannot replace

The retail client writes a plain-text combat log on demand. It exists in our build: the exe carries
`logCombatCommand`, `CombatLog-%s.txt`, `CombatLoggingStarted`/`CombatLoggingAlreadyStarted`, and the command's
own name comes from the LDB, where all six language pages give the same word.

```
/logcombat on      # start
/logcombat off     # stop - do this before quitting, or the file can be left truncated
```

The file lands in the client's install directory as `CombatLog-<date>_<time>.txt`, one time-indexed line per
event, written as English sentences. The templates are LDB page **211711**, which is how we know exactly what it
records without having to run it first:

| template | what it gives us |
|---|---|
| `You hit %s for %u points of %s damage.` | damage + school, player -> target |
| `You were attacked by %s for %u points of %s damage.` | damage + school, incoming |
| `You hit %s with a spell for %u points of %s damage.` | spell hits are distinguished from melee |
| `%s hit %s for %d points of damage. Critical Hit!` | **crits are labelled** |
| `You absorbed %d points of damage from %s attack` | **mitigation/absorb is visible** |
| `%s absorbed %d points of damage.` | the same, third-person |

**Two of those cannot be measured from a packet capture at all**, which is what makes this worth running:

- **Crits.** `DamageResultIIR` carries no crit flag - its two trailing words are always 0 - so on the wire a crit
  is just a larger number and is uncountable. The log labels it. `BaseCritChancePercent` /
  `BaseCritDamagePercent` are marked PROVISIONAL in `CombatResolver` precisely because the corpus cannot see
  them; the log can.
- **Absorb / mitigation.** The wire carries the post-mitigation number only. The log names the absorbed amount
  separately, so the armour formula becomes checkable end to end rather than only at its output.

The log also prints what the player sees, so logging a fight while
capturing it pins the display-vs-wire scale by direct correspondence instead of by the kill-ratio argument.

**Best value:** run `/logcombat on` for the same fight that is being packet-captured. One pcap plus one log gives
both sides of every number.

### Measure damage as a fraction of the target, not as a number

`--report npc-damage` prints a PLAYER -> NPC section as a percentage of each target's own health, and that is the
row to tune against:

| level | hits | median % of target | hits to kill |
|---|---|---|---|
| 1 | 176 | 10.4 | 9.6 |
| 2 | 60 | 10.7 | 9.3 |
| 3 | 217 | 3.8 | 26.1 |
| 4 | 24 | 2.5 | 39.7 |
| 5 | 201 | 7.3 | 13.7 |

So retail kills an ordinary mob in roughly **10 hits** early on, tailing to 14-26 by level 5.

The absolute medians in the section above it (465..691 at level 1) are not that number. A level bucket mixes a
63-health critter, a ~5,000-health elite and a 300,000-health city guard - `NpcSpawn.Health` legitimately spans
9 to 1,108,500, because retail's world has both populations (see `NpcHpAnchors`). Averaging damage across them
produces a figure that matches no actual fight (and makes weapon damage look 50x too low). Per-target fractions are stable across the same data.

The rows above level 5 in that table (0.0%, "700,000 hits to kill") are exactly the unkillable population showing
itself - which is a useful check that the split is real and not an artefact.

### A player's swing is weapon × Strength × level gap

`CombatResolver.ResolveMeleeDamage`, fitted to retail:

```
hit = roll(weapon min..max) / 100  ×  (0.15 + 0.162 × √Strength)  ×  clamp(1 + 0.13 × (attacker level − target level), 0.35, 2.3)
```

before the crit and the shield rose. The evidence is `--report melee-damage`: every landed armed player swing on its
selected NPC, keyed by the swinger's class and level, the main-hand weapon held at that moment and the victim's
level, with plain swings split from combo steps. `--out <dir>` writes the rows as `melee-damage.csv` for fitting.
The weapon is read off the wire, never off a capture name: the login snapshot's Equipped container names the main
hand, and every later `DispatchSetItemStat Equipped slot 6 StaticInstance` names the item now in it by the static
instance its snapshot entry or `DispatchAddItem` stated.

- **The weapon's stored damage is not the item's power on its own.** The Broken Oar (item level 1) and the Alley
  Crusher (item level 5) store the same 1342..3130, yet retail's Alley Crusher hits ~2.5× harder: its wielders are
  higher level and stronger. No weapon in the corpus carries a second template (`template2 == template1` on every
  swing), so this is not the interpolated-item form.
- **The client cannot tell us the formula.** Its damage tooltip (`CoreCombatManager::GUIGetMinDamage` 0x743890 /
  `GUIGetMaxDamage` 0x743a60) combines the weapon's 286/285 with DamageMultiplier `0x348`, the WeaponAttribute
  `0x3CC` bonus (`GameItem::GetAttributeBonusDamage`) and GenericDamageModifier `0x36B`, but retail sends none of
  the three: the snapshot's 148-stat sheet lacks them and carries Strength at the baseline 10. The real swing is
  computed server-side only, so it is measured.
- **The strength term** is fitted on 375 plain swings into an unguarded arc (outcome 0x16 or 0x6, both
  1.2× the one-shield hit) on 12 weapons and 8 classes, levels 1-19: median |log error| 0.145. With each weapon left
  out of the fit in turn, every weapon with more than eight hits is predicted at 0.86..1.30 of retail (Broken Oar
  0.97 over 131 hits, Alley Crusher 1.13, Saddur's Scimitar 0.94, Innkeeper's Longsword 0.86, Malefic Iron Great
  Scimitar 0.92, Noxious Bronze Claymore 1.30, Pirate Cutlass 1.24).
- **It is a square root because the high levels say so.** A term linear in Strength fits levels 1-14 just as well
  but over-predicts the level 15-19 longsword and great scimitar by ~30% when they are held out (0.65..0.87):
  Strength keeps climbing and the hit does not. `√Strength` and `ln(1 + Strength)` fit every level band evenly
  (0.14..0.17 on either side of level 10).
- **Strength** is the class base (`ClassAttributeBase`, stat 804) plus the weapon's own; the server feeds
  `WorldEntity.AttributeScore`, which adds every worn piece, so a Strength-geared character lands a little above
  the fit. What is left per weapon - the two-handers above the line, the longsword below - is consistent with that
  unseen gear or with a per-weapon-type term, which the corpus cannot yet separate.
- **The weapon's damage needs the `rdb-items` module.** A capture states an item's identity and decryption key, never
  its damage; the damage is in the client RDB's encrypted template, which `rdb-items` (opt-in) decrypts with the key.
  A weapon the module has not reached has no `MinDamage`/`MaxDamage` and falls back to the unmeasured level
  placeholder, so run it after every import that brings new items.
- **The level gap** is measured within (player, level, weapon) groups, where the weapon and Strength cancel: against
  the group's own gap-0/1 hits, +3 levels lands 1.23×, +5 1.67×, +6 1.73×, +10 2.58×, and −5 0.43× (309 hits, 21
  groups). It is a slope both ways, unlike the mob-on-player penalty above, which is flat and then a cliff. Clamped
  to −5..+10 because nothing past either end is captured.
- **Combo steps carry their own damage** (an opener ~0.5-1× and a finisher 2-5× the plain swing in the same
  report), so they are not in the fit.

Melee takes no Combat Rating term: the fit needs none, and `0x36B`, the id `CharacterStatId.CombatRating` names,
is GenericDamageModifier to the client, which reads it as a percent. Open work tracked in #84.

### A player's shot is weapon + Dexterity + Combat Rating

`CombatResolver.ResolveRangedDamage`, fitted to every bow, crossbow and thrown shot in the corpus:

```
neutral = (0.55 × weapon average / 100  +  0.35 × Dexterity  +  0.05 × Combat Rating)  ×  roll(0.73..1.27)  ×  gap
hit     = neutral × (1 + shield rose bonus + crit bonus)
```

| term | value |
|---|---|
| weapon average | (min + max) / 2, property fields 286/285 |
| Dexterity | the display score, class base plus gear |
| Combat Rating | the summed item stat `0x36B`, unscaled |
| gap, target at or below the shooter | 1 + 0.13 per level, to +10 |
| gap, target above | 1.0 to five levels up, 0.2 at six, 0.05 from seven |
| rose bonus | +0.20 / 0 / −0.33 / −0.66 for 0 / 1 / 2 / 3 shields |
| crit chance | 4.4% + 0.032% per point of Critical Rating |
| crit bonus | 0.87 + 0.0003 per point of Critical Damage Rating |

The evidence is `--report ranged-damage`, which prints retail over the model per level band and gap; `--out <dir>` writes
every shot as `ranged-damage.csv`. On targets at or below the shooter's level retail reads 0.99 of the model over 84
shooters and 16,534 hits, with a median error of 11%.

- **Almost all of it is other players.** Their spawn states class, level and every worn item, so the capturing client
  need not be an archer. It does not state buffs or feats, which is part of what error is left.
- **The terms add.** Weapon × an attribute factor, melee's shape, reads about four times too high for a level-80
  non-ranger. One set of constants serves all ten captured classes, and a Strength term gains nothing.
- **The roll is on the whole hit, not the weapon's min..max.** The ratio between consecutive hits on one target spreads
  the same whether the weapon is a quarter of the hit or three quarters of it.
- **Below level 80 the evidence is thin**: a handful of shooters and few hits in each band, 22-30% out where the report
  can score them. No plain shot at a target two to four or six levels above is captured; the six is the
  mob-on-player table's. [V0: a player shot at a target six levels above is uncaptured]
- **The ack labels the hit.** On a plain shot outcome 0 is a guarded hit, `0x16` an unguarded one, 1 a critical and 8 a
  glancing one (about 0.28 of the rose step, roughly 5% of a shooter's hits with no Hit Rating and almost none past
  600). `K1` names the struck arc - 1 left, 2 right, 3 middle - and is 0 for a shot from behind, which no shield covers.
  The server models neither glancing nor shots from behind, and states outcome 0 on every plain shot.
- **Combo shots carry their own damage** and are not in the fit.
- The weapon's damage and the gear's ratings need the `rdb-items` module, as melee's do.

## The rating quad is `400 × level − 300`

`AttackRating` (0x398), `DefenseRating` (0x39A), `MagicRating` (0x39B) and `MagicalResist` (0x39D) are one
number, and it is a **formula** rather than a table: level 1 is 100 and every level adds 400, so level 80 is
31,700. `CombatRatingCurve.For(level)`.

Measured over the whole corpus by sweeping every captured `StatIIR` (`0xF98E10B3`) carrying one of the four ids:

| | |
|---|---|
| records | 2,100 (525 of each id — they always move together) |
| captures | 31 |
| characters | 13, across 6 classes |
| distinct values | 8 — 100, 500, 900, 1300, 1700, 8900, 9300, 31700 |
| levels | 1–5, 23, 24, 80 |
| records off the line | 0 |

The low end is a line rather than five coincidences because three beach captures walk a single character 1 → 5 a
level at a time, and the per-character progressions are monotonic throughout. It is class-independent — a
soldier-guardian, a rogue-assassin, a necromancer, a demonologist and a Herald of Xotli all sit on it.
[V3: CombatRatingCurveTests.MatchesEveryCapturedValue]

**This is the base**, the same way `ClassAttributeBase` is. Gear and buffs plainly move real combat ratings in
retail, but no capture isolates one — every character measured was wearing what it was wearing — so a gear or buff
contribution adds *on top* of this rather than replacing it.

**It is not a spellweave record.** The level-80 caster's 31,700 is not a weave burst constant: 20 of the 31
captures that carry the quad contain no weaving at all. See [`combos.md`](combos.md).

`SnapshotStatSheet` authors the quad from the character's level (`SnapshotStatSheetAuthoringTests`).

[V0: what makes retail RE-send the quad. It arrives in bursts of four with irregular 5–35 s gaps — 32 bursts in
one 15-minute capture — mostly alone in their own packets, so it is event-driven rather than a timer; a stat-sheet
recompute is the obvious candidate. The value is settled, the cadence is not.]


## A live buff survives a zone change, because its entity does not

`PlayerRegistry` is keyed by **connection**, and a map change tears the world connection down
(`ClientDisconnected` → `RemovePlayer`). So the re-entry builds a brand-new `WorldEntity` and everything the old
one held that is not persisted is dropped.

For a debuff that is not cosmetic. With no `ActiveBuff` entry left there is nothing for `TickBuffExpiry` to
expire, so its removal twin is never sent — and the client keeps its own icon list across a map change, so the
icon sits at **0s for ever** (one stuck `Butcher`, the one live at the instant of the teleport).

**Retail carries live effects across the change rather than ending them at the door.** In
`xxx_mage-necromancer_login_play3`, `RequestACGTeleport` (frame 4732) is followed at 4749 by five apply-form
`MagicBuffIIR` records re-stating the character's live buffs on the far side. So carrying is the retail shape;
ending them at the boundary is not.

`CarriedBuffHold` (World/, owned by `TeleportService`) holds them by **character id** — the same reason
`PlayerDeathService`'s self-resurrection offer is keyed that way: the state has to outlive the connection that
owned it. The tear-down carries only on `Session.IsTeleportingOut`, so a real logout still ends its buffs and
the client rebuilds its icon list from the next login's snapshot; the world entry restores them with `TryAdd`,
so an entry burst that re-applies a buff of its own wins over the staler carried copy. Not persisted — a server
restart drops them, the same narrowing the resurrection offer has.

Already-expired buffs are dropped rather than carried: the tick removes an expired buff and sends its twin, so
one still present at tear-down is one the tick has not reached yet, and carrying a dead one would re-arm an icon
the client has already been told about.

## An observer learns a streamed-in entity's buffs from the spawn

There is no separate fan-out. The spawn's post-IIR carries a count-framed `BuffRecords` list, decoded and
round-tripping, and it is populated on real spawns: **1,064 of 17,717** parsed spawn bodies carry at least one,
**1,471** records in all. So retail attaches an entity's active buffs to the record that introduces it.

Each record is `[spellId][kind][sourceHandle][stamp][timerTotal][timerRemaining][word6][casterLevel]
[targetClass][targetHandle][5-word trailer]`, and two of those fields answer what an observer arriving mid-buff needs:

- **`TimerRemaining`** — an observer has no apply event to count down from, and it needs neither an absolute expiry
  stamp nor `ServerTime_c` from a `DispatchPong` reply: the record states the remaining time directly. It is a real
  remainder, not the total under another name — it is `<= TimerTotal`
  in every captured record and differs from it in many.
- **`SourceHandle` / `TargetHandle`** — the attribution.

The server-side half is open: NPC-cast buffs are not tracked across the streaming boundary, so there is nothing to
put in the list. The wire side needs no decode.
[V3: SpawnBuffRecordTests.RetailAttachesBuffsToTheSPAWN_NotAFanOutAfterIt]

## An area is a chain, not a blast

A spell's `SpellAreaEffects` rows say "apply spell `EffectSpellId` to up to `MaxTargets` entities within
`RadiusMetres`", optionally on a `PeriodCentiseconds` cadence. The row names **another spell**, so the mechanic
is recursive by construction, and `Gangrenous Stench` is the whole of it in three records:

| record | duration | what it states |
| --- | --- | --- |
| `221070` the castable | 25 s | two areas, both 7 m / 12 targets, applying `221069` — one at cast (period 0) and one every 4 s |
| `221069` the effect | 9.5 s | one area, 4 m, applying `221068` every 3 s |
| `221068` | 1 s | the damage record at the end of the chain |

The client's tooltip states both levels ("Area Of Effect: … 7.00m radius up to 12 targets" and "Effect over
time: … 4.00m radius every 3 seconds"), so the tiers are the client's own reading, not ours.

### A chain edge is not always an area

`SpellAreaEffects` carries a **second kind** of link, and the row's `Kind` is what separates them:

| kind | means | area columns |
| --- | --- | --- |
| `AreaFormula` 53087 / `FilteredAreaFormula` 53088 / `ConeFormula` 53259 / … | apply the effect to everyone in a radius | radius, target cap, period |
| `CastNano` 53051 | **also run** the effect, on the same subject | all zero |

`Gangrenous Stench`'s `221069` states one of each: the 4 m / 3 s area above, **and** a `CastNano` to `3963058`
*Physical Wrack*, whose four `-1000` rows are the "-10% Slashing / Piercing / Crushing / Poison" the in-client
tooltip shows. `CastNano` is read on spells as well as on item templates (`Item.OnUseSpell`): no
`Spells.EffectSpell` and no area row points at `3963058`, so without it the spell's headline effect is unreachable.
26 spells reference it; 20 of them reach it only this way. The catalog is 10,676 chain rows.

A consumer branches on the **kind**, never on the radius: read as an area a chain edge sweeps a 0 m circle,
which is silently nobody. `SpellAreaCatalog` splits on the kind before it splits on the period.

**Applying an area is two jobs.** Dealing the effect spell's damage to everyone in range is not enough; the effect
record must also land on each of them, or there is:

- no damage-over-time on the victim (`221069` is a 9.5 s record);
- none of its stat effects (`Modify 840 = -5%` damage, the three `TempChangeSkill` invulnerabilities);
- and no chain, because nothing holds `221069` for its own 4 m / 3 s area to fire from.

So `BuffTickService.ApplyAreaEffect` owns the whole operation: `ApplySpellArea` answers which entities were
hit, and each of them then gets the effect itself — the `ApplySpell` carrier so the client draws the icon on
the mob, plus a tracked `ActiveBuff` carrying its duration and DoT.

**An area hit's number goes out ahead of the victim's vitals and death records**, through the damage funnel's
`onDamaged` as a targeted cast's does, and it names the player as the caster even when the area radiates from an
infected mob. Sent after the death records, the client was told a corpse took damage after its death pose, and the
splashed mob stood at 0 health with its hostility gone; named after the emitting mob, it reads as a mob-on-mob hit.
The same number goes to every other player who can see the victim (`WorldBroadcaster.BroadcastHitToOtherViewers`),
for every spell and damage-over-time hit, not only area ones. Retail relays it: across the multi-player dumps a
bystander receives other players' `StatDamageIIR` on NPCs (419 naming another character as caster in one demonologist
dump), and the client applies its delta to the target's bar itself, so it is the bar as well as the number there.

**A player in an area is a victim when the caster may fight them**, the same `MayFight` rule a targeted hit meets: a
PvP zone or a minigame opponent, never a groupmate, and never the caster, even when the area radiates from a mob
they infected. NPCs still need `Hostile`. This holds for the self-centred areas (`ApplySpellArea`, so a channelled
`Waves of Flame` cone) and the ground blast alike. The effect record itself still lands only on NPCs.

**The second job is worthless without a tick behind it.** `TickBuffExpiry`, `TickDots` and `TickAuras` all
walk `Players`, so a buff sitting on a mob needs its own tick to expire it, bleed it or emit its areas.
`TickNpcBuffs` is that half: it
services a small registry of the non-player entities currently carrying a buff (written where one lands,
pruned as they empty, die or despawn), and

- expires with the retail end twin, so the icon goes;
- bleeds the DoT through the same `ApplyNpcDamage` a cast uses, so a tick that finishes the mob runs the whole
  kill lifecycle and credits the player who applied the debuff;
- emits the effect's own areas, **centred on the mob** — which is what makes the plague spread from whatever it
  is sitting on rather than from the caster.

**The aura stamp is keyed by the holder as well as by (buff, area).** Two entities carrying the same effect
otherwise share one stamp and each suppresses the other's cadence — with mobs in the picture that stalls a
spread at one victim however many it had reached.

**Everything is attributed to `ActiveBuff.CasterHandle`'s player, all the way down the chain**, even where
the emitter is an infected mob: a bleed that lands the killing blow has to name a killer the XP/loot lifecycle
can pay. If that player has gone, the buff is dropped rather than left ticking for nobody.
[V3: NpcBuffTickTests.AnInfectedMob_EmitsTheEffectsOwnArea_CentredOnItself]

### Walking the chain

Both places a spell lands walk the `CastNano` edges, on the **same subject** the carrier landed on:

| landing | walker |
| --- | --- |
| a cast, a self-buff, a spell effect on the player | `BuffService.ApplyChainedSpells` (off `ApplySpell`) |
| an area's effect landing on a mob | `BuffTickService.ApplyEffectToEntity` |

**The walk needs a termination guard, and not defensively — the shipped catalog does not terminate
without one.** Over the 10,676 chain rows the graph contains **56 cycles**
(`145503 → 4940266 → 4220203 → 117806 → 145503` is one) and reaches a depth of **12**. `SpellChainWalk` is the
guard, and its two bounds answer different questions:

- the **visited set** terminates the walk, and is also the right semantics — the same buff landing twice on one
  subject is a re-apply, which `SendMagicBuffIir` treats as a replace rather than a stack;
- **`MaxApplications`** (32) bounds the fan-out. Closure sizes are a median of 2 and a p90 of 10, but the
  largest is 78 (spell `3475257`), and one landing does not get to emit 78 `ApplySpell` carriers. Truncation is
  logged naming the carrier rather than silently accepted.

Three things the walk deliberately does:

- **a zero-duration carrier still chains.** "No `ApplySpell`" is a statement about the carrier's icon,
  not about whether it landed — an instant nuke chaining a 30 s debuff is the ordinary shape.
- **a victim already carrying the effect does not re-run it.** An aura re-emits its area every period; nothing
  new landed there, so re-walking would re-assert the chained debuff every tick.
- **a carrier with a separate `EffectSpell` walks both records' edges.** They are two records with two element
  lists, and 232 carriers of that shape state edges of their own; the visited set collapses the 22 that chain
  straight to their own effect spell.

**A chain edge's period is not honoured.** 486 rows carry a non-zero `0x2d6`, which on an area element is
the aura cadence — but on a chain edge it fits "re-run every N" and "run once after N" equally well, and
nothing read so far decides. The edge runs once when the carrier lands, which is the reading that cannot
over-apply.
[V3: SpellChainWalkTests.AnEffectLandingOnAMob_AlsoLandsTheSpellItsChainEdgeNames]

## A chain walk applies at most one member of a stacking line

`SpellAreaEffects.Kind = 53051` is *"when this lands, also run X"*, and two shapes in the data are not
that. Walked naively, a fatality puts **all ten ranks** of `Furious Inspiration` on the killer's bar at once for 15
seconds, and only the walk's visit set stops it at ten rather than looping.

| shape | what it is | population |
|---|---|---|
| **rank ladder** | each rank additionally chains the rank below it, so entering anywhere applies everything under it | 116 edges / 62 carriers |
| **rank table** | a nameless, duration-less line header carrying one edge per rank (seq 0 → rank 10 … seq 9 → rank 1) | 105 carriers |
| a real chain | the target is in a different stacking line — the chain mechanic proper | 10,432 edges |

Both collapse under one rule, because **a stacking line is a mutual-exclusion group**: a walk that applies two
members of one line has produced something the client cannot represent. `SpellChainWalk.TryEnter` claims the
target's `GuiStackingLine` alongside its id.

**Keying it on the carrier's own line is not enough**, which is the trap here: the table's header (299074) is
in line **0**, so it shares no line with its targets and the ladder rule alone leaves all ten edges running.
Only claiming the *targets'* lines catches it.

### Which member wins is a decode — the criterion run selects it

Arrival order (the table's sequence 0, which for line 44235 is rank 10) is not the rule, and neither is level
scaling (97 of the 105 tables have every target at the same level, so a level has nothing to choose between). The
elements' own **criteria** — the `[id][value][operator]` run every GameAction element carries, imported as
`SpellAreaEffectCriterion` — decide it.

`Furious Inspiration` (299074), verbatim (`--report rank-tables --report-arg 299074`):

```
  seq  0 -> 299064  Furious Inspiration (10)   requires 299064 '(10)' OR 299073 '(9)'
  seq  1 -> 299073  Furious Inspiration (9)    requires 299072 '(8)'
  seq  2 -> 299072  Furious Inspiration (8)    requires 299071 '(7)'
  ...
  seq  8 -> 299066  Furious Inspiration (2)    requires 299065 '(1)'
  seq  9 -> 299065  Furious Inspiration (1)    (no gate - always permitted)
```

The operator is `MustHavePassiveAbilityRunning` (91), whose operand is a **spell**, and each edge requires the
rank below it. A debuff ladder states the same gate with operator **94** behind the target selector 18: the
Demonologist's `Incinerate` (carrier 1148652) climbs stacks 1-5 on the mob, each requiring the stack below. 94 is
unnamed in the client; all 73 of its sightings in the spell-element criteria follow selector 18 and every one of
its 38 values is a spell, so `CriteriaEvaluator.SpellRunningOperator` reads it as "the subject carries this spell".
Unevaluated, every first cast went straight to stack 5.
[V3: RankTableLadderTests.Incinerate_ClimbsOneStackPerCast]

**94 is per caster; 91 is not.** Over the corpus timelines, a 94-gated rung landing ends the same player's other
rung of its ladder on that target 1219 times and keeps it never, but ends another player's rung only 76 times and
keeps it 1841 times; a 91-gated rung ends a rung from anyone else 2278 times against 1. So 94 reads "the subject
carries this spell **from me**": a player with no Incinerate on a mob lands stack 1 beside another player's stack
(Spicytruffle_mage-demonologist_login_level80_a fr54235, the other stack 5 up until fr54388). A ladder linked by 94
(`RankLadders.IsPerCaster`) reads its gates from the caster's own rungs and ends only those. Two players on the
*same* rung still share one entry, because a mob's `ActiveBuffs` is keyed by spell id.
[V3: RankLadderCasterTests.AnotherCastersStack_StaysUp_AndMineStartsAtOne]

The gates read what the subject carried **when the landing began** (`SpellChainWalk.RunningAtStart`), not what the
walk has put there so far, and a rung that lands ends every other rung of its ladder (`RankLadders.RungsBeside`)
that was up then, on a mob as on the player, so a mob at stack 5 carries one Incinerate and one splash aura rather
than five. A rung the same walk has applied stays: `Weakened Protection` (3803427) lands 3803428 and then 3803449
of one ladder, and retail lets 3803428 run its full 1 s (4490 of 4524 landings end 0.3 to 1.5 s later).
[V3: RankLadderCasterTests.ARungThisWalkLanded_IsNotEndedByTheNext]
A castable whose chain climbs a ladder its own effect spell is a rung of leaves that rung to the ladder:
`Fires of Gehenna (Rank 1)` names `Incinerate (1)` as its effect and chains the ladder, and retail never sends a
stray stack 1 beside the climb (xxx_mage-demo_login_play_beach-to-enter-tortage_city fr4783: end (2), apply (3)).
[V3: RankLadderCasterTests.MyStack_ClimbsByOne_WithNoStrayFirstStack] Read in the order the record stores them — highest rank first — and taking the first that passes,
the table is a **one-rank-per-proc upgrade ladder**: nothing running gives rank 1, rank 5 running gives rank 6.

**The top edge ORs in itself, and nothing else in the table does.** That single asymmetry is what makes a
subject at the cap *refresh* rather than fall back to rank 1, and it is very hard to read as anything else.
42 of the 65 tables carry it.

**Two mechanisms, and the criterion is what says which** — a global rule would get one of them wrong:

| shape | the gate names | tables |
|---|---|---:|
| **upgrade ladder** | another member of the same table (the rank below) | **43** |
| **trained-rank lookup** | a spell outside the table — the passive rank the character holds | **4** |
| mixed | both | 4 |
| ungated | nothing at all — arrival order really is all there is | 14 |

The four lookups are `Rampaging Horde` and friends, whose ten edges each require a different rank of the trained
ability — "the rank you trained" is wrong for line 44235 and right for these four. The data decides per table; a
server-side rule cannot.

40 of the 43 ladders gate **every** edge on the next one in the record, so the record's own order is the ladder.
The 14 ungated tables keep arrival order, which is the honest residue rather than a claim.

`BuffService.ApplyChainedSpells` evaluates the run through `CriteriaEvaluator` before `SpellChainWalk.TryEnter`,
so the stacking-line rule still admits exactly one member — the member the ladder selects rather than
whichever edge happens to be listed first.
[V3: RankTableLadderTests.EachProc_UpgradesByExactlyOneRank]

## Terrain line-of-sight

`TerrainService.HasTerrainLineOfSight` blocks a ray when the sampled terrain exceeds the eye-line by
`OcclusionMargin` (1.5 u). It reads the same baked grid the loot drop does, and that grid must be the lower
envelope of the tilemap group: a per-playfield surface with the playfield's *trees and buildings baked in* reads
**43% of the walkable positions on map 4010 at 10–60 m above the player** — a phantom canopy standing between an
NPC and its target, suppressing aggro on open beach. On the envelope bake
(`--report terrain-los --report-arg 4010`, 104 NPC spawns × 8 directions; "vertical" is the tier-1 band, culled
before line-of-sight is asked):

| range | clear | terrain | collision | vertical |
|---|---|---|---|---|
| 6 u | 90.3% | 0.0% | 9.4% | 0.4% |
| 10 u | 78.7% | 0.1% | 17.2% | 4.0% |
| 15 u | 61.4% | 2.0% | 21.8% | 14.8% |
| **20 u** (the widest common `SightSkill`) | **48.0%** | **6.6%** | **21.0%** | **24.4%** |

The spawn-to-ground deltas run min −0.17 / median 0 / max **1.46 u**, and of the 42 spawns sitting below ground
none is more than the 1.5 u eye height below.
Terrain contributes ~1% of blocked rays out to 12 u and is not the dominant blocker at any range.

**What climbs with range is collision, not terrain**: 21.0% against 6.6% at the aggro boundary. So short aggro on
4010 is real geometry (huts, rocks) plus whatever the range and vertical gates do, not terrain. City of Tortage
(4020, all 197 spawns) is denser: collision 17.0% at 6 u and 22.3% at 20 u. The report stands each target on the
heightmap, which under a building is below its floor, so these columns read somewhat high for the city.

### Where the collision geometry sits

The collision stream is a PhysX scene, not a flat list of world triangles: every mesh is in its own local frame,
and actors and shapes place it, with one mesh instanced by many shapes (`RdbCollisionMesh` has the chunk layout).
Placing it is what puts a dungeon's walls in the dungeon. The Mausoleum (4565) is one shape at
(251.4, 4.5, 213.8); read without its pose the room sat 250 u away around the origin, so NPCs there saw through
every wall, and 14 interior maps had no collision under their spawns. Placed, all 33 maps whose spawns we hold are
covered, and all 13 Mausoleum spawns stand on its floor. Instancing also multiplies the geometry: Tortage beach
grows from 116,178 to 292,158 triangles, and the largest map (6400) parses in about 1.5 s on first touch, which
`TerrainService.Warm` pays off the game tick. Bounded-area blockers and river surfaces are left out: you can
see through both.

This is not an in-client observation. It measures the grid the gate reads, over real spawn positions; it does not
watch a mob acquire.

### What the gate does

`TerrainService.Trace` answers in the order `NearestPlayerInRange` asks: the **terrain half** first, then the
**collision half**, each failing open when its asset is missing.

- **Terrain half** — 24 ground samples along the sightline, both ends lifted by `EyeHeight` (1.5 u); a sample
  occludes when it rises more than `OcclusionMargin` (1.5 u) above the eye-line, i.e. a hump ≥ 3 u above the
  straight ground line between the two. **An endpoint whose eye is under the heightmap's surface takes the terrain
  half out of the test**: the grid does not describe a cave, a cellar or a floor beneath a roof the bake kept, and
  from such a point every sample reads as rock overhead — which occludes at *every* range including point-blank,
  leaving melee-only aggro for the 7 of 122 City of Tortage (4020) spawns that sit 1.5–60 u under their grid. The
  endpoint is read with the loot drop's neighbourhood sample (`HeightNear`, 2 u), so a creature beside a rock whose
  nearest cell is the rock's top is not mistaken for a buried one. The collision mesh, which does model the cave
  wall and the building, still gates such a ray.
- **Collision half** — three parallel rays, not one: eye to eye, plus one `ShoulderHalfWidth` (0.5 u) to either
  side in the ground plane, applied to both ends; occluded only when **all three** are. A single ray is defeated
  by anything narrower than a body — a fifth of 4020's collision actors are posts, barrels and pillars — and a
  post between a mob and a player is a thing it sees past, not cover. The centre ray decides the common (clear)
  case at the cost of one cast; the shoulder rays are only cast when it hit something.
  [V3: TerrainServiceTests.A_Post_Between_Them_Is_Seen_Past] [V3: TerrainServiceTests.A_Wall_Wider_Than_The_Shoulders_Blocks_ByCollision]
  [V3: TerrainServiceTests.An_Npc_Under_The_Surface_Is_Not_Blocked_By_The_Roof_Over_It]

**The heightmap half samples correctly.** `--report terrain-los --report-arg 4010:20:profile` dumps every
terrain-blocked ray's ground profile, and each one is a real 3–4 u dune or rock hump above *both* eye-lines (4010),
or a terrace ledge with the target 4–6 u below on the next terrace (4020) — geometrically occluded, with the 1.5 u
margin already lenient. Two things inflate a naive terrain column: rays whose target sits outside
`NpcAggroVerticalRange` (6 u), which the tier-1 vertical gate culls *before* line-of-sight is asked — 23 of 74
terrain-blocked rays at 20 u on 4010, 89 of 142 on 4020 — and the under-surface spawns. The report tabulates the
vertical gate as its own column so the terrain/collision columns only count rays the game would actually LOS-test.

The shoulder half-width was chosen at 0.5 u because at 1.0 u the outer rays start to look *around* something wider
than the target. The under-surface rule is what keeps a spawn a few units under the grid from losing every target
inside the band. On this report the vertical band is mostly sampling: a 20 u circle around a beach spawn reaches
sea-stack tops and cliff faces no player can stand on.

This is not an in-client observation either.
