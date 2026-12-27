# The PvP criminal system

Attacking another player makes you a **criminal**: a timed debuff during which normal vendors and the wagoneer /
ship-captain travel NPCs refuse to deal with you. City guards who see it attack at once. A worse tier, **Murderer**,
has them attack on sight.

## Evidence

The chat-annotated gameplay capture walks the entire mechanic in five annotations:

```
20:15:47  killed player, became criminal 36 murder points
20:19:29  just noticed the criminal debuff i got after killing player (2m remaining)
20:20:20  npc refued to deal with me because of ciminal
20:20:37  now it works (debuf gone)
```

Two independent sources land on the same spell.

**On the wire.** The debuff starts at the first hit (see *The hit is the crime*) and is asserted again on the hits
after it. At the kill, stat `0x449` moves — the stat the client's own LDB string table names **"Murder
Points"** — and a `MagicBuffIIR` applies spell `0x3A6657` at the same moment. That buff is removed at 20:20:32,
a **307-second** life, five seconds before the `now it works (debuf gone)` annotation. Five seconds is exactly
the retrospective annotation lag calibrated independently in
[player-actions.md](player-actions.md).

**In the shipped data.** Spell 3827287 is named **"Criminal"** with `DurationMs = 300000` — 300 s, which is that
307 s measured across the buff's re-asserts. Nothing had to be inferred to connect them.

[V2: NecroL80_mage-necromancer_login_gameplay_chat-annotated-4.tshark.json]

## The hit is the crime

Two incidents, and in both the attacker's first hit starts it:

| | Kheshatta (3030) | Field of the Dead (1020) |
|---|---|---|
| first hit | 2464.39 s | 690.42 s |
| Criminal debuff | 300 s (3827287), +0.04 s | 20 s (3842479), same frame |
| `CrimeIIR` state 2 | +0.10 s | same frame |
| city guard turns on the attacker | same frame as the hit | 694.58 s |
| debuff then | runs its 300.0 s | 3842479 ends, 3827287 starts, in the guard's frame |
| the attacker's own death, to a guard | 2468.90 s, debuff stays | 700.42 s, debuff stays |
| `CrimeIIR` state 0 | with the debuff's end | with the debuff's end |

The Kheshatta victim survived, so no kill is needed. The victim hit back and was sent no crime.

**A guard who sees it makes 20 s into 300 s.** In the Field of the Dead the guard stood 15.3 units from the victim at
the first hit and 12.6 at the later one; the attacker had not moved (19.7 units both times). A city guard's
`SightSkill` is 15, so what counts is the victim inside the guard's sight.

The debuff and `CrimeIIR` 2 are sent again on each playfield entry while it lasts.

**`CrimeIIR` states the standing**, and the client has a message for each: 0 innocent, 1 Free Prey, 2 criminal,
3 murderer. State 1 comes with spell 3863798 **"Free Prey"**: *"You are too low level for this playfield. Other players
who attack you will not earn murder points."* The corpus has 0, 1 and 2.

**White Sands has no crime.** Its two captured player kills cost nothing, though its PvP ruleset (1, RDB 1000509) is that
of both playfields above. It differs in having no city guard: no NPC there is of the guards' community, 408. That the
guards decide it is an inference from three playfields.

[V2: Fangol_mage-heraldofxotli_login_level80.tshark.json]
[V2: NecroL80_mage-necromancer_login_gameplay_chat-annotated-4.tshark.json]
[V2: Bshamcap_priest-bearshaman_login_level5-10_a.tshark.json]

## The rules are the client's own words

Both tiers carry their behaviour in their spell **description**, so these are retail's rules verbatim rather
than our model of them:

| spell | name | duration | description |
|---|---|---|---|
| 3827287 | Criminal | 300 s | "Wagoneers & ship captains will not transport you and normal vendors will not trade with you. You can seek out smugglers at outlaw camps instead." |
| 3827285 | Murderer | 24 h | "Murderers are attacked by city guards. Wagoneers & ship captains will not transport you and normal vendors will not trade with you. You must seek out smugglers at outlaw camps instead." |

That sentence is the annotated NPC refusal, and it also ties this subsystem to the travel NPCs
([local-travel.md](local-travel.md)) — a criminal cannot use them.

The wider shipped set shows the shape of a ladder: `Criminal` also exists at 20 s (3842479) and twice at 1 h
(3827286, 3827288), alongside `Murderer Protection` / `Criminal Protection` (60 s each) and the
`Increase Murderpoints` (4038603) / `Reduce Murderpoints` (4038602) spells that are presumably the pool's
mechanism.

## What the server models

- `CrimeService` - a hit on a player who is not a criminal, on a playfield with city guards, outside a minigame match:
  the 20 s debuff, or the 300 s one when a guard sees the victim hit (`WorldState.CityGuardsSeeing`), the `CrimeIIR`, and
  the guards who saw it engaging the attacker. Each further offence restarts the debuff; an unseen one never shortens the
  300 s.
- A kill that was an offence adds 3500 murder points; the killer's own death clears them. The debuff outlasts a death
  (`PlayerDeathService`) and is told again on world entry.
- `Character.MurderPoints` — the pool, in **wire** units, carried on stat `0x449` in the login snapshot.
- `Character.CriminalUntil` / `Character.IsCriminal` — a persisted expiry, not a bool and not session state:
  in the capture the debuff outlived a zone change into another instance, so it has to survive both.
- **Where a criminal revives.** The client's resurrection-point export carries a `shady` attribute
  (`RespawnPoint.Shady`) — 49 outlaw points, one per major playfield, all always-known. `RespawnResolver.Resolve`
  splits the map's points on it: a criminal takes the closest shady one and a law-abiding character never gets
  one, so a release never drops an ordinary player into an outlaw camp. Only 49 of 248 mapped playfields carry a
  shady point, so a criminal who dies anywhere else falls back to the normal selection. This is the death
  destination only — whether retail also uses the shady point as a criminal's bind/recall target is not
  decidable from the RDB, which says WHERE and not WHEN.
- `ShopService` refuses a criminal at vendor trade-open, and re-checks on buy and sell (the open shop is
  remembered per session, so a player who goes criminal with the window already open would otherwise still
  trade). `CriminalStatus.TradesWithCriminals` carries the smuggler exception.
- `.criminal [seconds]` is the GM bootstrap for testing the refusals without an attack.

## Team-mates are exempt, and the exemption is a spell resistance

Joining a team grants a `Criminal Protection` buff (spell **3880938**), and it never travels alone. In the same
frame, retail sends `DispatchAddSpellResistance(metaType = 2005, percentage = 100)` — and when the buff ends, the
matching `DispatchRemoveSpellResistance` goes with it. Measured across 5 captures: 10 adds and 7 removes, 1:1 with
the buff, every one of them 100%.

`metaType 2005` resolves in **LDB category 55200** — the client's spell-effect / metatype catalog — to **"Criminal
Team"**. So the team-mate exemption is not a special case inside the criminal rules: it is a 100% resistance to a
metatype whose name is literally the thing being resisted, on a registry of its own.

The measured sequence (`login_2-clients_group-trade-friend`):

| t | | |
|---|---|---|
| 53.9 | c2s | `TeamInvite` |
| 56.5 | c2s | `AcceptTeamInvite` |
| 56.9 | s2c | `DispatchYouJoinedTeam` / `DispatchTeamJoin` |
| 56.9 | s2c | **`DispatchAddSpellResistance(2005, 100)`** — once per client |
| 116.8 | s2c | `MagicBuffIIR` `Criminal Protection` **(end)** + **`DispatchRemoveSpellResistance(2005, 100)`** |

**The remove repeats the percentage the add carried — it does not send 0.** A removal names the resistance being
taken away, not a new value of zero.

**A resistance is a third registry**, beside the stat sheet and the buff list. It is added and removed by its own
message, so a character's resistances are not visible in either of the places the rest of their state lives. The
only other metatype the corpus carries is **427 = "Knockback"**, also at 100% — knockback immunity, which is a
different quantity from the `KnockbackResistance` stat.

`SpellResistanceCodec` and `SpellMetaTypes` are shipped, with `.resist` as the GM bootstrap. Nothing grants
`Criminal Protection` on team join.

## Not decoded

- **The ladder.** How many murder points promote Criminal to Murderer, and which of the four `Criminal` spells
  a given score selects. One captured kill scored any points, so there is one point on that curve.
- **What resets the pool.** Stat `0x449` goes to 3500 at the kill and back to **0** two seconds later, 1.2 s after a
  guard killed the killer. The server takes the death as the cause, on that one observation.
- **Free Prey.** Which level is too low for which playfield is not known, so the server never applies it.
- **The refusal message.** Retail evidently tells the player something; the captured refusal was on a travel
  NPC and the packet is not identified, so the server refuses silently (and logs why).
- **Decay.** The pool presumably decays over time. Nothing measured.
