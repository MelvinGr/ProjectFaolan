# Player actions & stances (`PerformSpecialAction` 0x205A)

`GameCharAgent.PerformSpecialAction` (`0x205A`) is the client's generic player-action channel. The body is a
single `u32` selector and nothing else — every stance, toggle, combo key, weapon swap and recall the player
triggers from the action bar arrives on this one opcode, distinguished only by that word. It is therefore not
a spellweave opcode: routing every `0x205A` to the trance makes opening the crafting recipe book start a weave on
a necromancer.

## The server must answer

Every selector observed in the corpus is answered by a player-addressed `BehaviorControlCenterIIR`
(`0x642CD3D6`). None of these actions is client-side animation only — the client sends the selector and waits
for the server to assert the behaviour before the stance visibly takes. That is the single most useful fact on
this page: implementing a stance means emitting the player's BCC, not just recording state.

The BCC body is the ordinary behaviour record (`BehaviorAnimations.Registration`):

```
[u32 type=Character][u32 handle][u16 form][u32 slot][u32 protobufLen][protobuf][trailer]
protobuf: f1 = behaviourId, [f2], f3 = phase, [f4], f5, f6
```

`f3` is a per-session monotonic phase counter, so it differs on every send and is never part of a selector's
identity. `form`, `slot` and `f1` are.

## The selector IS the ability's own ID

A selector names itself. `Ability.Slot` — the leading `u32` of that ability's `0x2052` `AddSpecialAbility`
grant — is the word the client sends back in `PerformSpecialAction`. Every selector in the catalog below
resolves against the `Abilities` table by that column, with no exception and no near-miss:

**"Slot" is our name for it and it is a mild misnomer.** The client calls that leading word
`i_nAbilityID` ([`../re/aoc-client-rpc-methods.json`](../re/aoc-client-rpc-methods.md):
`DispatchAddSpecialAbility(i_nAbilityID, i_cItem, i_nType, i_nResourceID, i_bDoFeedback)`), so it is retail's
own compact id per ability record rather than a position. That is why the two `Spellweaving` abilities carry
different ones — necromancer 252 (`0xFC`, record 3663271), demonologist 268 (`0x10C`, record 3364576): they are
two different records, not one ability with a per-class slot.

The c2s parameter is named `i_nActionPos`, which on its name alone would read as a position on the
action bar — per-session and unpredictable. The corpus says otherwise: `0xFC` and `0x10C` are stable across
every capture of their class and equal the `i_nAbilityID` those characters were granted. That equality is not
merely observed — it is structural in the client: the `AddSpecialAbility` grant handler
(`FUN_0075d0c0`, log `"Adding special action %d"`) stores the ability in a registry keyed by `i_nAbilityID`, and
the `PerformSpecialAction` handler (`FUN_0075d7b0` / `FUN_0145d7e0`) looks the incoming `i_nActionPos` up in the
same registry (`FUN_0075e360`) before asserting the behaviour. So a granted id *is* the selector by
construction; `i_nActionPos` is a registry key, not a bar position, which is exactly why it is neither
per-session nor a layout offset.

The number is assigned by retail's server and the client only ever learns it from the grant — there is no
static table to dump and nothing derives it from the ability record id. That is what keeps an unwitnessed
class's selector out of reach.

```
0x064 = 100  Search           0x103 = 259  Switch Weapons     0x4E1 = 1249  Path of Asura
0x068 = 104  Hide             0x105 = 261  Pet Attack         0x4E2 = 1250  Toggle Combat
0x06A = 106  Rest             0x109 = 265  Pet Dismiss        0x4E4 = 1252  Crouch
0x06C = 108  Upper Left Atk   0x10C = 268  Spellweaving       0x4E6 = 1254  Dash
0x0FC = 252  Spellweaving     0x10D = 269  Mammoth Charge
0x0FF = 255  Recipes book     0x11C = 284  Quick Dismount
```

The combat capture confirms it from the other end: `Ability.Slot` is
`769094 → 108` and `769099 → 112`, which are `Upper Left Attack` and `Overhead Attack` — the same two numbers
the melee combo inputs send here.

**This is why an ungranted action is one the client never sends.** The client only has the number if a grant
gave it the number, so a stance button whose ability was never granted is inert *client-side* and no packet
reaches the server at all. That is the difference between "the server ignores it" and "nothing arrives", and it
is the first thing to check when an action does nothing.

Re-derive the whole table with:

```zsh
dotnet run --project Faolan.Importer -- --report player-actions --captures <data-repo>/Captures
dotnet run --project Faolan.Importer -- --report player-actions --report-arg 068 --captures <data-repo>/Captures
```

The second form narrows to one selector and prints the answering records in full — actor, form, slot, the
parsed `CommandMessage` and the tail — which is the spec a server-side implementation has to reproduce.

## Selector catalog

Measured by slicing the chat-annotated gameplay captures at each annotation and reading the client's own
`PerformSpecialAction` bodies, cross-checked against the whole capture corpus, and named mechanically by the slot
rule above.

| selector | action | evidence |
|---|---|---|
| `0x01A` | Blood Rage Stance — barbarian | `Abilities.Slot` 26 of ability 1093383; enters, leaves or switches to the stance, then locks both stance buttons for 5 s — see *The barbarian stances* |
| `0x019` | Reaver Stance — barbarian | `Abilities.Slot` 25 of ability 1093359; answered as Blood Rage is, with the Reaver Stance buff (1093353) — see *The barbarian stances* |
| `0x064` | search | answered by `BehaviorId.Search` (32), `flags 8`, `activation 159`, 5-byte zero tail |
| `0x068` | hide (stealth) | answered by `BehaviorId.SneakHide` (30), `flags 10`, tail `00 00 00 64`; emits `SetShadowCoverageIIR` — see below |
| `0x06A` | rest | annotation `rest`; answered by `StatUpdateIIR` ×4 + `DispatchUpdateSprintbar` ×3 (regen) |
| `0x06C` `0x06D` `0x070` `0x0F0` | melee combo inputs | [docs/subsystems/combos.md](combos.md) |
| `0x0FC` | spellweave toggle — necromancer | see *per-class selectors* |
| `0x0FF` | open Crafting → Recipes book | `…shops_open-crrafting-receipies` |
| `0x103` | Switch Weapons — the weapon-set swap | answered by `BehaviorId.SwapAlternateEquipmentCommand` (46) and a `DispatchSetItemStat` per re-stamped weapon cell — see [Switch Weapons](#switch-weapons-0x103) |
| `0x105` – `0x109` | pet commands — attack / defend / follow / assist / dismiss | `Abilities.Slot` 261–265; the behaviour-46 records around them are the neighbouring weapon swap, not their answer |
| `0x10C` | spellweave toggle — demonologist | see *per-class selectors* |
| `0x10D` | Mount Ability: Mammoth Charge | `Abilities.Slot` 269; sits either side of the `blue snow mamoth mount` annotation |
| `0x11C` | Mount Ability: Quick Dismount | `Abilities.Slot` 284; answered by `CharDCMoveIIR` + `SimpleCharFullUpdateIIR`, which is a dismount, not a stance |
| `0x4E1` | Path of Asura (recall to the bound location) | behaviour 177216, slot 4 |
| `0x4E2` | combat toggle (sheathe / draw) | behaviour id varies per class & weapon |
| `0x4E4` | crouch — a toggle, same selector both ways | pressed to crouch and again to stand |
| `0x4E6` | dash | answered by the sprint bar, two `StatDamageIIR` and a 30 s lock - see [Dash](#dash-0x4e6) |

`0x4E1` recalls to the bound location. The Totem of Origins is a different destination — the racial home
city — and is an item use, not a `0x205A` selector. See `StartingData.RacialHomeMap`.

### Calibrating the annotations

The chat annotations are retrospective — typed *after* the action — so a selector always precedes its label.
`0x4E1` calibrates the lag independently of any guess: it is Path of Asura, it fires at 20:28:42, and the annotation `casting path of asura` lands at 20:28:47. Five seconds. Every
other pairing on this page was read with that offset and then confirmed against a second capture.

The second capture is the load-bearing part. `NecroL80_mage-necromancer_login_cast-general-abilities` carries no
chat annotations at all, yet walks the same selectors in the same shape — including `0x068` twice, each time
with a `SetShadowCoverageIIR`. Nothing there depends on reading the annotator's typing.
[V2: NecroL80_mage-necromancer_login_cast-general-abilities.tshark.json]
[V2: NecroL80_mage-necromancer_login_gameplay_chat-annotated-4.tshark.json]

### Per-class selectors — the spellweave toggle

The spellweave activate/deactivate selector is per class, not one shared id:

| class | selector |
|---|---|
| Necromancer | `0xFC` |
| Demonologist | `0x10C` |

Each class sends only its own. Across the corpus the three necromancer spellweave captures carry `0xFC` and
never `0x10C`; both demonologist captures carry `0x10C` and never `0xFC`. What proves they are the same
mechanic rather than two unrelated actions is the server's answer — both produce the identical player BCC pair,
behaviour 42041 to open the trance then 41302 to close it, at the same slot 1 and form 4.

Priest of Mitra and Tempest of Set also weave, but no capture shows either doing it, so
`StartingData.SpellweaveToggleAction` deliberately leaves them unmapped rather than guessing: an unmapped class
does nothing and says so, where a wrong id would silently open a trance on the wrong keypress.
[V2: DemoL80_mage-demonologist_login_randomActions.tshark.json]
[V2: NecroL80_mage-necromancer_login_spellweaving.tshark.json]

### The combat toggle (`0x4E2`) is per weapon — not per class

13 presses over 6 captures, answered by 15 player `Transition` records (`--report player-actions
--report-arg 4E2`) — far better evidenced than crouch (2 answers from 10 presses).

**The record's 20-byte tail is a `(from, to)` stance pair, and the two action ids of a pair are its two
directions.** Every sighting:

| action | tail (first two words) | seen in |
|---|---|---|
| `48898` | `1 → 4` | Strie (assassin) f248, Hoxxling (HoX) f12362, NecroL80 f2177 |
| `48899` | `4 → 1` | Hoxxling f12346 |
| `41954` | `1 → 4` | Hakotep (HoX) f4054 |
| `130458` | `31 → 27` | NecroL80 f15416 — mounted |
| `130581` | `27 → 31` | NecroL80 f15442 — mounted |

So sheathe and draw are two ids of one pair, the tail states which stance is being left and entered, and being
mounted is a different pair entirely (the mammoth annotation is 18 s earlier in the same capture). The rest of
the record is stable: form `0x0004`, slot 1 `Transition`, `flags 8`, `status 0`.

**The action id is not per class but per weapon.** `Hakotep_hox_login_gameplay0` and
`Hoxxling_mage-heraldofxotli_login_gameplay` are both Heralds of Xotli and answer with different ids (41954 vs
48898), while 48898 is shared by an assassin, a Herald of Xotli and a necromancer. None of the ids is an RDB record
id (`--report rdb-id` returns 0 entries for each) or a row in `Spells` / `Abilities` / `Items`; they are internal
animation-system ids. `--report weapon-stance` joins every retail draw and sheathe on the player's own handle to the
weapon templates held at that moment, following every equip and unequip of the session (the `Equip` behaviour's
42010/42011 and 41842/41843 moves, `DispatchRemoveItem` and the new record id `DispatchSetItemStat` hands a moved
item). Two things decide the record:

- **The action id is the loadout's**: the main and off hand's `Items.SearchCategory`. It holds across every template
  that plays it (three 2H blunts and two staves play `48899` / `48898`, two 1H blunts `42048` / `41953`).
- **The timing words are the character's sex** (`recharge_time`, `activation_time`). They hold per action and sex
  across all 19 characters in the corpus, whatever the race or template: Saddur's Scimitar plays (51, 43) / (21, 67)
  on a female character and (38, 42) / (45, 44) on a male one, and one female character plays the same pair with
  the Broken Oar and the Alley Crusher. A per-template table fits only while each weapon happens to be carried by
  one sex.

| main hand | off hand | draw / sheathe | male | female |
|---|---|---|---|---|
| 2H blunt (30014), staff (30044) | any | `48899` / `48898` | (56, 40) / (33, 53) | (47, 38) / (35, 53) |
| 2H edge (30012) | any | `42040` / `41954` | - / (35, 52) | (41, 51) / (27, 64) |
| 1H edge (30011) | 1H edge / 1H blunt | `42028` / `41942` | - | (58, 34) / (38, 52) |
| 1H edge (30011) | empty | `42027` / `41941` | (38, 42) / (45, 44) | (51, 43) / (21, 67) |
| 1H edge (30011) | focus (30009) | `42027` / `41941` | - | (51, 43) / (21, 67) |
| dagger (30015) | empty / focus | `42038` / `41949` | (54, 36) / (35, 50) | (46, 44) / (39, 45) |
| 1H blunt (30013) | empty | `42048` / `41953` | - | (47, 42) / (24, 69) |
| empty | empty | `42047` / `41952` | (3, 42) / (19, 58) | - |
| 1H blunt (30013) | shield (30005) | `134509` / `134510` | - | (39, 52) / (43, 46) |
| dagger (30015) | dagger | `49738` / `49737` | (45, 46) / (43, 45) | - |

About 4% of every action's records carry (100, 100) instead, on both sexes; no trigger for it has been found and the
server does not send it.

`CombatStances` holds the table. A loadout or sex no capture shows (the dashes above, a polearm, a bow, a 1H edge with a
shield, of which only the sheathe `134510` is captured) has no pair and sends nothing, because a borrowed pair would
play another weapon's or another body's animation and read as working. A focus is an off-hand tome, totem or seal.

**The server draws and sheathes, not only the toggle.** In the corpus the player's draw lands on the tick a mob
engages them (beside its hate-list record), and the sheathe ~0.1 s after the threat level drops to 0 once the last
mob is dead or gone; the client sends nothing first. The client never sheathes on its own, so without the server's
record a weapon drawn in a fight stays drawn. `StanceService.DrawWeapon` runs from the engage and
`StanceService.SheatheWeapon` from the release that takes the player out of combat; `StanceService.ToggleWeapon`
answers the toggle with the same record. The player entity's `WeaponDrawn` tracks the state, including the client's
own `Transition` requests, so neither is sent twice.

**A death is not sheathed.** Every player death in the corpus is the `LimboDeath` record and the threat drop to 0 with
no stance `Transition` after it, and the first fight after the respawn gets a fresh server draw
[V2: Captchabarb_rogue-barbarian_create_level1-10.tshark.json frame 36877]. The death puts the weapon away: `StanceService.SheatheWeapon`
sends nothing for a dead player, and `StanceService.WeaponLostToDeath` clears `WeaponDrawn` on the death tick.

**What is class-independent and buildable, and what the server answers: retail re-pushes the rating quad.**
Every press is followed by four `StatIIR` records on the player's own handle, in this order:

```
0x0398 Attack Rating   0x039A Defense Rating   0x039B Magic Rating   0x039D Magical Resist
```

all carrying `0x7BD4` = 31700 for the level-80 necromancer (NecroL80) — exactly `400 × 80 − 300`, the level-derived rating formula. Which is
mechanically what a sheathe/draw IS: the active weapon changes, so the ratings are restated. That half needs no
invented id, because the formula is already ours.

**And it is causal, not adjacency.** All 13 of 13 captured 0x4E2 presses draw a burst 0.31–1.61 s later,
against a corpus-wide median gap of 10.4 s between bursts (278 bursts over 132 dumps) — a 2 s window would catch
~19 % of presses by chance, so 13 for 13 is not one. The same sweep settles a second occasion: 15 of the 18 captured
`NewLevelIIR` events are followed by a burst, 11 within 0.1 s, i.e. inside the ding burst itself.
[V2: NecroL80_mage-necromancer_login_gameplay_chat-annotated-4.tshark.json f15416/f15442]

`GameWire.SendCombatRatings` sends it on both, so a sheathe, an XP ding and `.level` all restate the quad. The
level-up half is correctness, not only fidelity: the value is level-derived, and without the re-push a character who
dings reads the level they logged in at until the next relog.

Two occasions, not the rule — most bursts follow neither, so `[V0: what else makes retail re-send the quad]` stands.

## The implemented stances

Search, hide, rest and dash are answered; crouch is not, because the corpus does not pin it. Dash is answered by RPCs
and stat records rather than a player BCC (see [Dash](#dash-0x4e6)), so the BCC tally below does not describe its
answer. (`--report player-actions --report-arg 4E4 / 4E6`):

| selector | presses | captures | answering player BCCs attributed |
|---|---:|---:|---|
| `0x4E4` crouch | 10 | 5 | 2, and they disagree — `Transition` action 192670 (form 4, no recharge/activation) in one capture, 192671 (form 0x10, recharge 100 / activation 100) in another. Both are followed by the same `BccAction` 192650. Three of the five captures answer with nothing. |
| `0x4E6` dash | 7 | 6 | 1 — `Transition` action 48898 (recharge 33 / activation 53). Six of the seven presses draw no player BCC at all. |

The adjacency of 192670/192671 is *suggestive* of the toggle's two directions — crouch is one selector pressed
both ways — but one sighting each, in different captures, on different classes, with different shapes is not a
pairing. Building either from this would be inventing a record, which is the thing that made search/hide/rest
worth having: each of those has multiple sightings and a second, unannotated capture walking the same
selectors.

It also qualifies the rule stated above, that every observed selector is answered by a player BCC. That holds
for the selectors it was drawn from; it does not hold for these two, where most presses draw none. Whether the
remainder is client-side or an answer this report does not count (it tallies IIR records, so the
`DispatchUpdateSprintbar` RPC the dash row above credits would not appear) is itself unresolved.

| | search (`0x064`) | hide enter (`0x068`) | hide leave (`0x068` again) |
|---|---|---|---|
| slot | `BehaviorId.Search` (32) | `BehaviorId.SneakHide` (30) | `BehaviorId.SneakHide` (30) |
| form | `0x0004` | `0x0004` | `0x0004` |
| `f5` flags | 8 | 10 | 8 |
| `f2` client cmd id | — | echoed | — |
| `f12` activation | 159 | — | — |
| tail | 5 bytes, zero | 4 bytes = the shadow coverage | 8 bytes, zero |
| action id | per class | per class | 43818, shared |

The action id is the *character's*, not the stance's — 42013/42014 on the necromancer, 53091/187137 on the
Herald of Xotli — while everything else is identical between them. Leaving hide is the exception and is the
useful asymmetry: both captured characters exit with the same id, so the enter animation is the character's own
sneak pose and the exit is the shared stand-up.

Only those two classes are mapped, deliberately, exactly as the spellweave toggle stops at two: an unmapped
class logs and does nothing, where a borrowed id would play another class's animation and read as working.

The hide-leave shape is the two necromancer sightings (flags 8, no command id). The single Herald exit in
the corpus carries flags 10 and a command id on an otherwise identical 8-byte-tailed record. Three sightings
disagreeing two-to-one is not enough to model the difference, so the majority form is sent for both.
[V3: PlayerStanceCodecTests.SneakHideExit_MatchesTheCapturedRecord_AndIsNotClassSpecific]
[V3: PlayerStanceCodecTests.SearchStance_MatchesTheCapturedRecord]
[V3: PlayerStanceCodecTests.SneakHideEnter_MatchesTheCapturedRecord]

Hide is a toggle on one selector, so the server holds the state (`WorldEntity.IsHidden`), and the coverage
in the enter tail is whatever the client last reported in its own `SetShadowCoverageIIR` — two separate
arrivals, so it is remembered on the entity rather than read out of the press.

### Rest is a cast, not a stance

`0x06A` draws no stance record at all. Retail answers with a self-cast on slot 4 `MagicAttack` of the spell the
client calls `Resting` (3164147, *"Recovering health, mana, energy, and stamina"*) — the player regains
vitals over the channel, which is what a 20-second cast bar with nothing at the end of it is.

Three things make this the best-evidenced action on the page rather than the weakest:

- the action id 177216 is the generic cast animation, shared with the Path of Asura recall — so it says
  "this character is casting", not which spell, and it is neither class- nor spell-specific. Six sightings
  across five captures and four characters, necromancer and Herald of Xotli alike, all carry it.
- `activation` 2050 is not a magic number: it is the `Resting` spell row's own 20,500 ms cast time in
  centiseconds.
- the 22-byte tail is byte-identical in every sighting and carries the wire spell id (`base << 8 | rank`).

[V3: PlayerStanceCodecTests.RestCast_MatchesTheCapturedRecord]

In the same frame as the cast, retail locks the Rest ability (template 269272) for 10 s with
`DispatchLockTemplate`. `WorldEntity.RestingUntil` holds the channel, and its length comes from the spell row.
While it runs, the zone tick heals the player every 0.5 s by 5% of max health, stamina and mana and 10% of max
energy, each capped at what is missing. Each tick is one `Resting` `StatDamageIIR` per pool that rose, in retail's
order: health, stamina, mana, then the sprint bar at the new energy followed by energy's own record (stat id, the
new value and the rise, ×100 for the vitals and as-is for energy, which the session already holds ×100; caster
the player, idx 1, spell 3164147, magnitude 6), followed by the changed currents. Once every pool is full, nothing
is sent. When the player moves, the client cancels the cast; the server answers with the abort and the heal stops.
Measured on the 1-10 barbarian capture: frame 55349 cast and lock, frames 55354..55381 ticks (+1987/39740 health,
+1950/39000 stamina, +1400/14000 energy), frame 55392 cancel, frame 55396 abort. Mana's 5% is from a 5-10 bear
shaman capture (+2010 a tick beside +1860 health and +1770 stamina). The tick records are pinned by `RestTests`.

A rest run to its full length ends with a complete, 20.5 s after the begin: the begin record again with seq
`0x000A` and the tail's last byte 1 (13-15 barbarian capture frames 6211 and 6369; four full rests alike).
`StanceService.PerformRestCast` sends it when the channel elapses, unless the rest was cancelled or started again.
Watchers get the begin and the abort when the player stands up, as the resting player does: the 5-10 group capture
shows the groupmate's rest begin (frame 3985) and its abort (frame 3990) reaching the capturing client. Without the
abort a watcher's rest bar runs on over the player's head and hides every later cast. Watchers get
the complete as well: a level 80 conqueror capture holds another player's full rest, begin frame 345924 and complete
frame 346744, 20.5 s apart.
[V3: PlayerStanceCodecTests.RestComplete_MatchesTheCapturedRecord]

### The barbarian stances are a buff with procs

The barbarian has two stances, Blood Rage (selector `0x01A`, the `Abilities.Slot` of ability 1093383, buff 1093373)
and Reaver Stance (selector `0x019`, ability 1093359, buff 1093353). Retail answers a press in one frame, and
`StanceService.PlanPress` lays the answer out:
- **No stance on:** three `StatIIR`s on base byte 0 (`CombatStance` 0xF4242 cleared to 0, then set to the stance
  spell, and `CombatFlags` 0x40E set to 8), then the stance's 24 h `MagicBuffIIR`.
  [V2: Captchabarb_rogue-barbarian_login_level13-15.tshark.json fr16732-16733]
  [V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr4638-4639] [V3: SpellProcRulesTests.AFreshPress_EntersTheStance]
- **The pressed stance on:** it is left. `CombatStance` is cleared, the buff ended and `CombatFlags` cleared, and
  nothing is entered. [V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr4421-4422, fr5062-5063]
  [V3: SpellProcRulesTests.PressingTheRunningStance_LeavesIt]
- **The other stance on:** it is left as above, then the pressed one entered.
  [V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr4937-4938, fr11555-11557]
  [V3: SpellProcRulesTests.PressingTheOtherStance_SwitchesToIt]

Every answer then locks both stance buttons for 5.0 s (`DispatchLockTemplate`), the pressed one first. A press
inside that lock gets no answer at all: a Reaver press 4.6 s after the lock went unanswered, and the next, 5.7 s
after, was answered. [V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr4329, fr4405, fr4421-4422]

After the locks, the stance left ends what its procs put on the player: switching from Reaver ended the running
Reaver buff 1093356, and switching from Blood Rage ended rank 1093380.
`BuffService.EndProcProducts` takes them from the stance's `SpellProc` carriers and the spells those carriers chain.
[V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr7540, fr11557]
[V3: StanceProcProductsTests.TheBuffsRetailEndedOnASwitch_AreTheLeftStancesProducts]

`CombatFlags` is a separate word from the buff. When the stance buff ends without a press, retail leaves it at 8, and
the next press opens with one more record, `CombatFlags` cleared to 0. `WorldEntity.StanceCombatFlags` holds the
value the client was last sent.
[V2: Captchabarb_rogue-barbarian_login_level20-21.tshark.json fr13429, fr13952-13955]
[V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr4309, fr4324-4329]
[V3: SpellProcRulesTests.APressAfterAStanceEndedOnItsOwn_FirstClearsCombatFlags]
On an in-combat switch retail also wraps the buff change in two short `BehaviorControlCenterIIR` records (phase
`0xc`, then `0xb`). They appear throughout a session, not only with stances, and this server does not send them.
[V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr11557, fr11696]

The buff is persisted like any self-buff. At world entry, and at each later entry, retail re-applies it with
`CombatFlags` 0x40E = 8 just ahead of it, and `BuffService.RestoreBuffs` sends that pair for a restored stance buff.
Retail puts Shield of the Risen before the pair, while here the shield follows the restored buffs.
[V2: Captchabarb_rogue-barbarian_login_level15-17.tshark.json fr775] [V3: SpellProcRulesTests.OnlyAStanceBuff_CarriesCombatFlags]

What the stance does in a fight is in the buff's own spell record: six `AddProc` elements, one per rank of feat
122400-122404, each proccing 1093382 on a damaging hit at 15 to 20 procs a minute. 1093382 is a 0.5 s carrier
whose `CastNano` ladder climbs one Blood Rage rank per proc (1093375, 1093379, 1093380, then 4087095 up to
4087170), each 15 s of health regeneration, maximum health and a heal. Retail ends the rank below in the same frame,
just ahead of the new one (Captchabarb_rogue-barbarian_login_level15-17 fr3930, fr3974). Ranks 11-15 are also gated
on the Insanity feats (122900-122902), so without Insanity the stack stops at 10. The carrier
goes out on 288 of the barbarian's 1,388 hits in that capture and 211 of 1,043 at level 13-15, about 21%.
`SpellProc` holds the `AddProc` elements of every buff (1,114 rows over 644 spells), and
`ProcService.OnWeaponHit` rolls the attack ones on each landed melee hit, as a one-second event at the stated
rate (25% at 15 a minute). The feat gates read `WorldEntity.TrainedFeats`, which `TrainedFeatState` fills at world entry
and refreshes on every feat train or reset, so a feat trained mid-session changes the proc rate and the Insanity cap
at once.

`RankLadders` reads which chain edges are such a ladder: the edges whose `MustHavePassiveAbilityRunning` gates name
each other's targets in one line, each rung naming at most one rung below it and named by at most one above. The
walk lands one rung of a ladder, which ends the rung below it, and every other edge of the carrier lands as usual
(Overwhelming Darkness 813138 lands a rank and `Impending Doom`). Over the corpus timelines the rule holds beyond Blood
Rage: in 85 ladders a rung landing with the rank below running ends that rank in the same frame 18,807 times and
leaves it 71 times. Gate groups of another shape (cumulative stacks, two rungs sharing the top, tracker tables) are
left as lists that all land. [V3: RankTableLadderTests.AMixedCarrier_LandsOneRung_AndItsOtherEdges]

Reaver Stance's buff carries the same six `AddProc` elements, proccing 1093358, whose `CastNano` ladder climbs the
Reaver damage buffs 1093355-1093357 and 4086380-4086391 the same way.

### A race dance is a cast that ends in a stance

`Dance: Cimmerian` and its three siblings (*"Enter Cimmerian dance mode."*) carry no effect and land no buff.
The client casts one like any spell (slot 4 `MagicAttack`, the generic 177216 cast action); retail answers with
the begin and complete, then a `Transition` at seq `0x0010` (the dance's action, timing words 100/100, a 20-byte
zero tail), the 2 s `DispatchLockTemplate`, and the `Transition` begin into the dance stance, whose tail is
`(stance, 1)` — the shape of the weapon draw's. Both `Transition` records share one command number. A watcher
gets the cast's begin and complete and then the stance begin, never the prepare: nine foreign dancers over three
captures show it, e.g. `xxx_rogue-assassin_login_level80_20260811-1657_o` frames 989434-989436. The order matters:
`CastService.HandleCast` relays the cast's begin before it resolves, because a dance is an instant cast that
completes inside that call, and a begin that reaches the watcher after its own complete leaves a cast open on the
dancer that nothing closes, so the watcher never plays the exit. Once in the stance, the direction keys send `Dance` (BCC `0x0B`) records that play the race's
`*_Dance_combo1..3`; those, and the client's own `Transition` out of the stance (tail `(1, stance)`), are
answered by the generic echo-ack and relayed.

The enter record's timing words are the dance and the dancer's sex, whatever their race. All 43 captured enter records
agree, with the sex read from each dancer's own spawn:

| Dance | spell | action | stance | male | female |
|---|---:|---:|---:|---:|---:|
| Cimmerian | 4307375 | 234786 | `0x5E` | 131 | 79 |
| Aquilonian | 4307373 | 185063 | `0x5F` | 98, recharge 1 | 67 |
| Stygian | 4307374 | 234788 | `0x60` | 139 | 159 |
| Khitan | 4307372 | 234787 | `0x61` | 171 | 159 |

The male Aquilonian words come from two NPCs (Aquilonian Folk Dancer); no male player was captured dancing it. In the five
other cells that hold both, NPCs and players carry the same words.

`CastService` routes a dance's completed cast to `StanceService.EnterDance` instead of the buff path.
[V3: PlayerStanceCodecTests.DanceStance_MatchesTheCapturedRecords]
[V3: PlayerStanceCodecTests.DanceStanceEnter_TimesTheDanceBySex]

## `SetShadowCoverageIIR` (0xD6C1F0CC)

The stealth channel, and the reason `0x068` = hide is the most certain row in the table. Entering hide, the
client reports its shadow coverage and the server echoes it straight back:

```
[u32 len=17][u32 opcode][u32 class=50000][u32 handle][u8 dir][u32 coverage]
                                                       ^ 1 = c2s, 0 = the s2c echo
```

Uniform across three captures and two characters. `coverage` is 100 in every observation — that is what
was measured, not a scale that has been established. Do not read it as a percent, and do not treat 100 as a
constant either: the client computes it from local lighting, which is the whole point of the client being the
one to send it, so a value other than 100 is expected somewhere the corpus simply has not walked.
[V2: Hakotep_hox_login_gameplay_untrain-feats-(causes_loading_screen)_train-feats_delete-quests.tshark.json]

## Who gets them: the client's schedule, then the corpus

An action only appears on the bar if the character was granted the ability (`ClassAbilities`). The level each
class is granted it at comes from the client itself: the featclass table (RDB 1000043) auto-trains a feat for a
class at a level, and a feat that grants an ability carries a kind-53182 `SpecialAbility` element whose Hash slot
is the ability's four-character tag - the same word a `0x2052` grant carries as `Ability.Data0` (`V3SM` on every
Hide In Shadows feat and on the Hide grant, `DPCN` on every Perception feat and on Search).
`RdbFeatImporter.ClassAbilityLevels` reads that chain and writes the lowest such level per class; `--report
feat-ability-grants` prints it beside the shipped rows.

It states per-class levels no capture could: Hide at 5 for Barbarian, Ranger and Assassin, 10 for the three
mages, 15 for the priests and 18 for the soldiers; Search at 10, or 11 for the soldiers; the pet commands at 5
for the Necromancer and 9 for the Demonologist; the two lower attacks at 40 for the melee classes and the Herald.
Over the corpus it agrees with every ding burst that carries an ability and with every login holding one, 2,855
observations and no contradiction. [V2: Character20035170_rogue-ranger_create_level1-5.tshark.json]

A login capture cannot state an unlock level: a character of level N holding an ability bounds it from above
and nothing more. Taking N as the level is what put Hide and Search at 23 for ten classes (the first holder was a
level-23 Assassin) and the pet commands at 80. So the capture-side passes below supply only what the schedule
does not speak for - the level-1 create kit and the abilities no auto-trained feat grants - and the schedule is
applied again after them (`RdbFeatImporter.ApplyClassSchedulesAsync`).

`CaptureAbilityImporter.DeriveUniversalLevelledAbilitiesAsync` covers the classes the corpus has no levelled
character for, with a derived rule rather than a hand list - an ability is universal when every class that could
have shown it to us did:

- take the lowest level any holder had the ability at,
- the classes eligible to witness it are those with a character at or above that level,
- it is universal when the holders are exactly the eligible classes, and there are at least three of them.

Then it is materialised on all twelve at that lowest observed level. The eligibility test is what keeps a
low-level character from counting as evidence of absence. The three-class threshold is what stops the pair of
level-80 casters standing in for the whole roster: at two, Spellweaving and the pet bar would both qualify, and
neither is universal. Its levels are pooled across classes, which is why the schedule is applied after it.

### Mount abilities are not class kit at all

The 14 `Mount Ability: …` rows are excluded from both derivations, because they hang off a riding feat, not
off a class or a level: a class derivation over the captured holders would read their riding as class.

`CharacterLoadout.ResolveAbilities` unions them in with every other feat-granted ability, from
`GetAbilitiesGrantedByFeats`: Basic Riding grants Quick Dismount (the rogue one to rogues), then Cavalry Charge,
Trample and Hind Leg Kick; Mammoth Abilities, Rhino Abilities and Spider Mount Training each grant their mount's
own. A skill book trains the feat (`Item.TrainsFeatId`, see [mounts.md](mounts.md)). `SeedContentTests` asserts
zero mount-ability rows in `ClassAbility`, not "fewer than twelve": one row means a derivation is reading riding as
class.

The universal pass yields exactly Search, Hide and Path of Asura, at level 23. The level is an upper bound, not the
unlock level — the assassin was 23 when captured, so all the data says is "by 23", and granting at 23 is the
conservative direction. Gated by `SeedContentTests.AbilitiesEveryLevelledClassEarns_ReachAllTwelveClasses`,
which asserts both halves: the three reach twelve classes, and the class kit does not.

A capture of the dings themselves states the unlock level exactly, and three classes have one. A fresh barbarian is
granted Rest at 2, Path of Asura at 4, Hide at 5, and Search with its Reaver Stance and Blood Rage Stance at 10;
a fresh priest of Mitra is granted Rest at 2 and Path of Asura at 4, and holds neither Hide nor Search at 5;
a bear shaman holds Rest, Path of Asura and Renewal at 5 and is granted Search at 10, with no Hide by then. Neither
create burst carries Rest. Rest at 2 and Path of Asura at 4 hold for every class with a captured ding, so all twelve
carry them (`DingGrantLevelTests`). Hide and Search keep the upper bound outside the barbarian and the bear shaman
until a capture of another class's dings lands.

## Dash (`0x4E6`)

Retail answers 58 of the 63 captured presses in one frame, all addressed to the player
[V2: Captchabarb_rogue-barbarian_create_level1-10.tshark.json frames 34726-34736]:

1. `DispatchUpdateSprintbar` at the new energy.
2. `StatDamageIIR` on `Energy` (0xF425C): the new energy and the change applied, `min(max/3, max - current)`; spell
   Melee Dash 4934961 or Caster Dash 4934960 (whichever was cast), idx 1, magnitude the caster's level. **No record goes out when the
   change is 0**: the 7 presses made at full energy carry only the other three messages
   [V2: NecroL80_mage-necromancer_login_cast-general-abilities.tshark.json frame 698]. The 49 full gains (4620 of a
   14000 pool, 4785 of 14500) never end at the max, and the two short ones (+2989, +1443) both land exactly on it.
3. `DispatchLockTemplate` 4931272 (the Dash ability), 30 s.
4. `StatDamageIIR` on `StaminaCurrent` under Melee Dash, or on `ManaCurrent` under Caster Dash: delta `-max/3`,
   x100, whether or not the pool was full.

**The spell follows the stamina pool, not the archetype.** Melee Dash's cost is gated on `PercentRemainingStamina`
(stat 1356) more than 33 and Caster Dash's on `PercentRemainingMana` (1357) more than 33 (`SpellStatEffectCriteria`
seq 0, operator 2 = `CriteriaOperator.Larger`), so a character with no stamina pool can only take Caster Dash. In the corpus those are the necromancers,
demonologists and Priests of Mitra, whose stat lists carry `MaxStamina` 0 at every captured level from 1 to 80
[V2: NecroL80_mage-necromancer_login_cast-general-abilities.tshark.json frame 272]. A Herald of Xotli is a mage with a
stamina pool, and its press gets Melee Dash and a 4620 stamina cost, a third of 14000
[V2: Hoxxling_mage-heraldofxotli_login_gameplay.tshark.json frame 5977]. `EnergyService.Dash` picks Caster Dash when
the character's `MaxStamina` is 0.

**A press whose pool is not above 33 % is ignored**: nothing is sent, no energy is granted and no lock starts. Every
captured cost record starts from 72 % of the pool or more (57 of the 58 at 100 %), so what retail sends below the gate
is not captured; it is captured ignoring presses, so `EnergyService.Dash` answers below the gate with silence,
`[V0: whether the 33 % gate is how retail refuses a Dash press]`.

The sprint bar is not re-sent while the client regenerates, so the last bar before a press understates the energy it
starts from; read the start energy off the energy record, not off that bar. The client then usually asks to sprint by
itself (`SetSprintInputState 01 01` within ~0.3 s), which the ordinary sprint path grants; that is the speed half of
Dash. The spell records state both thirds (`--report spell-tooltip --report-arg 4934961,4934960`). Under Caster Dash
the energy record is the same record naming 4934960 (+2970 of a 9000 pool, magnitude the caster's level), followed by
the `ManaCurrent` cost [V2: Captchabarb_rogue-barbarian_login_level15-17.tshark.json frame 28468].

Four presses outside any visible lock get no answer at all, so retail refuses a press on some condition besides the
30 s lock: `[V0: what else makes retail ignore a Dash press]`.

## Switch Weapons (`0x103`)

Every captured press draws, in one frame, the player's own `SwapAlternateEquipmentCommand` record and then one
`DispatchSetItemStat` per weapon cell that holds an item once the sets have traded places
[V2: Character20035170_rogue-ranger_create_level1-5.tshark.json frames 24704-24705]:

1. `BehaviorControlCenterIIR`, slot 46, form 4: the args prefix `{action, server command number, flags 8, status 0}`
   and no tail. The action is the weapon's state, not the class's: 75108 with the weapon drawn (a press right after
   attacking), 75123 with it sheathed (after a sheathe `Transition`), on the same barbarian in one session
   [V2: Captchabarb_rogue-barbarian_login_level30-33.tshark.json frames 88693 and 97155]. It is relayed unchanged to
   everyone who can see the player.
2. `DispatchSetItemStat` `StaticInstance` (0x17) on the equipped container, in the order 6, 20, 1006, 1020, 8, 21,
   for the cells holding an item after the swap: the two sets trade cells, so the stamps follow the items (6, 20, 21
   then 6, 20, 8 for a ranger with a sword and off hand in 6/8 and a bow in 20). Retail's values come from a
   server-wide counter; ours are the cell's address-derived record id.

The client can also send the swap itself as a c2s `SwapAlternateEquipmentCommand` (form 3); retail echo-acks that
and sends the same stamps [V2: xxx_mage-necromancer_login_level14-19_20260806-1749_d.tshark.json frames 589091-589105].

## Code

- `GameServerListener.Inbound.cs` — the `PerformSpecialAction` routing. It answers the spellweave toggle, Path of
  Asura, search, hide, rest, Switch Weapons, Blood Rage Stance and the combat toggle (the rating quad half of it); dash
  (`EnergyService.Dash`); crouch is logged and dropped, because the corpus does not pin it.
- `StanceService` — `PerformSearchStance` / `ToggleSneakHide` / `EnterBloodRage` / `SwitchWeapons`; `GameWire.SendCombatRatings` — the
  rating quad.
- `SpellProc` and `ProcService.OnWeaponHit` — a running buff's attack procs.
- `BehaviorAnimations.SearchStance` / `SneakHideEnter` / `SneakHideExit` / `WeaponSwap` — the records, byte-exact
  (`PlayerStanceCodecTests`, `WeaponSetSwapTests`).
- `StartingData.SearchStanceAction` / `SneakHideEnterAction` / `SneakHideExitAction` — the per-class animation.
- `DanceStances` and `BehaviorAnimations.DanceStancePrepare` / `DanceStanceEnter` — the race dances' stance.
- `Ability.Slot` — the selector, from the ability's own grant.
- `--report player-actions` — the census + per-selector spec this page is measured from.
- `StartingData.SpellweaveToggleAction` — the per-class spellweave selector.
- `SpellweaveService` — the trance state machine ([docs/subsystems/combos.md](combos.md)).
- `BehaviorAnimations.Registration` — the BCC record every action is answered with.
