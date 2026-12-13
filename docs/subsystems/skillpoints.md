# Skillpoints

A character earns a pool of **skill points to distribute** (`SkillPoints`, stat `0x0F3`) and moves them into the
trainable skills. This is a distinct system from feats (a separate point economy, a separate window) and from
tradeskill professions (learned from a trainer, ranked by a feat gate) — it shares only the stat-id space.

The spend is decoded from the four annotated spends in
`NecroL80_mage-necromancer_login_gameplay_annotated_3`, each of which the player narrated in `/say` as it happened;
how the points are earned, from every ding and snapshot in the corpus (`--report skill-point-awards`).

## Earning — 2 a tenth of a level, 20 a ding

Experience earns the points: **2 at every tenth of a level's experience and 20 at the ding**, so 38 a level
(`SkillPointAward`). A snapshot's pool is `SkillPointAward.Earned` at its own level and progress (the sheet's
`Exp` against its `ExpCurrentLevelBase` and `MaxExp`) less what the character has spent:

```
Earned(level, progress) = 38 x (level - 1) + 2 x floor(10 x progress / levelSpan)    (at most 9 steps; the 10th is the ding)
```

- A level-1 ranger reads 4, 6, 6, 8 and 10 at 24, 36, 37, 49 and 50 of the 100 experience level 1 takes; a
  necromancer that never spends reads 158, 162 and 170 at 30%, 50% and 91% of level 5, 190 at the ding to 6 and 232
  at 21% of level 7; two characters carry 38 on reaching level 2, and a level-52 character 1940 (38 × 51 + 2).
  [V2: xxx_rogue-ranger_login_level1_20260808-1650_a.tshark.json]
  [V2: xxx_mage-necromancer_login_play4.tshark.json]
- Over the whole corpus (217 dumps): **no snapshot of 552, of 43 characters at levels 1-80, reads above `Earned`**,
  and `Earned` − pool, the running total spent, never falls between one snapshot of a character and the next. 75
  snapshots of 14 characters that had not spent equal `Earned` exactly, and the barbarian of the 1-27 series steps
  0 → 180 → 210 → 372 → 688 → 766, exactly its five captured spends.
  [V2: Captchabarb_rogue-barbarian_create_level1-10.tshark.json]

The **ding** restates the pool in a `StatIIR` within a few frames of each `NewLevelIIR`, at exactly **20 over what
the client was last told** (a snapshot, or a ding's or a spend's restatement): **78 of 78** captured dings with a pool
on both sides, 16 characters of 11 classes, levels 2-27. The progress points are **never restated on their own**,
and the ding's restatement leaves out the ones earned since the last snapshot, so a snapshot (a login or a zone
change) is the first record to carry them. The barbarian's level-7 ding restates 46, its snapshot's 26 and 20; the
next snapshot carries the rest of level 6's steps. [V2: Captchabarb_rogue-barbarian_create_level1-10.tshark.json frame 68353]
[V3: SkillPointAwardTests.ThePoolRecord_MatchesTheCapture]

The other eight captured dings are other players' (no snapshot of the handle in the dump): the pool is private.

**What the server does.** `SkillPointService.CreditExperience`, from `LevelUpService` on every experience gain
and `.level` raise, adds `Earned(after) − Earned(before)` to the stored pool, so the next snapshot carries
everything. It counts the progress points in `INetworkClientSession.SkillPointsUnannounced`, which the world-entry
snapshot clears, and restates the pool on a ding as retail does: the stored pool less those points.
[V3: SkillPointAwardTests.ADing_RestatesWhatTheClientWasToldPlusTwenty]
A grant that crosses several levels sends every `NewLevelIIR` and then one restatement carrying 20 per level;
[V0: the ding restatement of a multi-level jump] is open (see [gaps.md](../protocol/gaps.md)).

## The spend — c2s `SkillIIR` (`0xD558FF16`)

```
[u32 0xD558FF16][u32 entityClass][u32 handle][u8 env][ListFrame(n)]( [u32 statId][i32 delta] )xn
```

The head is the same base record `StatIIR` carries (class + handle + the base byte); the tail is the `0x3F1`-framed
`(id, value)` list the client's own reader takes — `FUN_007a9a40` → `FUN_004d5900`, which asserts
`word % 0x3F1 == 0` and reads `count` pairs into a map. `env` is `0x00` on every captured spend.

The list IS the transfer: one pair debits the pool, the rest credit skills, and the deltas sum to zero.

```
00000021 d558ff16 0000c350 0802e5d4 00 00000bd3 000000f3 ffffffff 0000043d 00000001
         ^IIR     ^class   ^handle  ^env ^2 elems ^0x0F3   ^-1      ^0x43D   ^+1
```

| time | skill stat | annotation |
|---|---|---|
| 17:44:45 | `0x43D` `RunSpeed` | *"just put 1 skillpoint in run speed"* |
| 17:45:05 | `0x332` `Climbing` | *"just put 1 skilpoint in climbing"* |
| 17:45:18 | `0x33C` `Hiding` | *"just put 1 skilpoint in hiding"* |
| 17:45:30 | `0x33E` `Perception` | *"just put 1 skilpoint in perception"* |

Four for four, in order. [V3: SkillPointTests.ParseCapturedSpend_IsAConservingTransferOutOfThePool]

**The `0x3F1` trap.** These bodies read naturally as
`[u32 0x0000000B][u8 0xD3][pairs]` — two plausible constants that are really **one misaligned word**. Split
correctly, the base record's `env` byte takes the third byte of the apparent zero-run and what is left is
`0x00000BD3 = 3 × 0x3F1` = a two-element list. Both readings consume the same 37 bytes and both "work" on all four
captures; only checking the word against `ListFrame` tells them apart.

This is also the `AdjustSkill(int i_nSkill, int i_nAmount)` surface from the client's method table — but it arrives
as an IIR carrying the *whole* transfer, not as the RPC, which is why `0x202E` never appears on the wire.

## The reply — two ordinary `StatIIR` records per skill

Retail answers with the skill at its new **total**, then the pool less that skill's points, one pair per skill
credited. There is no bespoke reply message. A three-skill spend of 60 each out of 190 is
`Climbing, 130, Hiding, 70, Runspeed (env 0 and 1), 10`.
[V2: Captchabarb_rogue-barbarian_create_level1-10.tshark.json frame 59886]
[V3: SkillPointAwardTests.AMultiSkillSpend_RestatesThePoolAfterEachSkill]
The pool restated is the one the client knows, like the ding's: without the progress points no snapshot has carried
yet.

```
f98e10b3 0000c350 0802e5d4 01 00000332 0000012d   <- Climbing = 301
f98e10b3 0000c350 0802e5d4 01 000000f3 00000762   <- SkillPoints = 1890
```

The client then **mirrors both records straight back** (c2s `StatIIR`, ~15 ms later). That echo is not a request and
draws no answer.

`RunSpeed` — and only `RunSpeed` — is preceded by the same record with the base byte **clear** (`env` `0x00`).
Sweeping every captured character `StatIIR` shows `env=0` is a property of the **stat**, not of the moment: it is
confined to 22 of the 53 ids seen on a character, `RunSpeed` among them, while `Climbing` / `Hiding` / `Perception`
never carry one. So the extra record is `RunSpeed` being a movement stat with a copy on the n3 dynel layer, not "the
first point in a skill". [V3: SkillPointTests.BuildRunspeedSpendReply_LeadsWithTheDynelLayerCopy]

## The pool

`SkillPoints` (`0x0F3`) rides the FullChar snapshot's stat sheet like any other stat, so it persists in
`CharacterStats`, and both the experience credit and the spend are written there — the sheet is what the login
snapshot is authored from. The captured necromancer reads **1892** on login and counts down one per spend; that is
what is *available*, not a per-login grant.

## What the server does

`Progression/SkillPointService.cs`, reached from the inbound `SkillIIR` case:

- the request must be addressed to the sender's own handle;
- the transfer must **conserve** points — the pool loses exactly what the skills gain;
- the pool must hold enough, and every credited skill must already have a stat-sheet slot (minting one would put a
  stat on the wire at an ordinal no capture has);
- then the sheet is written and a skill/pool pair of `StatIIR` records goes out per skill credited, in retail's order.

Refusals are **silent**: retail's client gates the spend itself, so a request that fails here is a client that
already disagrees with us, and there is no captured rejection message to send.

**Sellback is deliberately not implemented.** `DoSkillSellback(int i_eStat)` exists in the client's method table
and the transfer grammar would express a refund perfectly well (pool credit, skill debit), but there is **zero**
sellback traffic in the corpus and the signature carries no amount, so the refund is unrecoverable. Accepting the
reverse direction on trust would let a client cash out the base value every character starts with (`Perception` 560
on the captured necromancer) as 560 free points.

Also unmodelled: a **cap** per skill. The client names `MaxClimbing` / `MaxHiding` / `MaxPerception` /
`MaxRunspeed` (`0x333` / `0x33D` / `0x33F` / `0x43E`), but none of them appears in any captured stat sheet, so
there is nothing to enforce against.
