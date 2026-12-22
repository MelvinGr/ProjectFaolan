# Group loot (need before greed)

A mob killed by a grouped player drops a bag the whole group shares, split by need-before-greed rolls. Retail's only
captured rule set is free-for-all with need-before-greed at threshold 2, and that flow is reproduced byte-for-byte.
The server runs it whatever loot mode the group picks: round robin and the master looter are not captured, so they
are not built ([gaps.md](../protocol/gaps.md), "Group loot: every mode but free-for-all need/greed"). The threshold
the group sets is honoured.

Code: `GroupLootService` (the arbitration), `GroupLootBag` (the per-bag state on `WorldEntity.GroupLoot`),
`GroupLootRules` (the team or raid settings, asked of the CS tier through `ICsPlayerAgentDispatcher.LootRulesOf`).
Codecs: `NeedGreedRollCodec`, `NeedGreedChoiceCodec`, `PassNeedGreedCodec`, `LootCharNeedGreedUpdateCodec`,
`LootSpecialLootUpdateCodec`, `LootBagIdCodec`. Goldens: `GroupLootCodecTests`; rules: `GroupLootRulesTests`.

## Which slots are rolled

A slot is reserved (rolled) when its item's quality is at or above the threshold.
[V2: Bshamcap_priest-bearshaman_login_level5-10_b.tshark.json frames 152957-154276: 24/24 rolled slots quality 2 or better, 17/17 free
slots quality 1, under threshold 2] An item the catalog has no quality for is treated as reserved (25 of 27 such
captured slots were rolled), and the server logs each such item. Quest items are never reserved, and a bag holding
them is the group's like any other: 67 grouped bags with quest items name the team as allowed looter, none a lone
member [V2: Bshamcap_priest-bearshaman_login_level5-10_b.tshark.json frame 134755, bag 0x12e2]. The other slots are free: any member near the bag may
take them, and the bag drops with the team itself as its allowed looter
(`NewAllowedLooterIIR [bag][class 0xDEA9][teamId]`, `GroupLootCodecTests.AllowedGroup_MatchesCapture`). The bag's own record names the
team as its owner too (`ProtoLootBagIIR.owner_id`, `GroupLootCodecTests.GroupBagOwner_MatchesCapture`): without it
the client keeps every member out until the hold ends.

The members taking part are fixed at the drop: those within interest range. A group of one is a solo kill.

## The need/greed flow

```
drop     -> every viewer   NewAllowedLooterIIR (team)
1st open -> opener         NewAllowedLooterIIR (team)
         -> every member   DispatchDoNeedGreedRollForItemsInLootBag [bag][ListFrame positions][bag inventory]  (the popup)
         -> opener         NewCurrentLooterIIR, DispatchOpenLootBag
vote     <- member         DoNeedGreedRollForItem [C87A][bag][u32 pos][u8 need]  /  PassNeedGreedForItem [C87A][bag][u32 pos]
         -> every member   LootCharNeedGreedUpdateIIR  kind 2 (roll 1-100) / kind 1 (pass)
settle   -> every member   LootCharNeedGreedUpdateIIR  kind 0 (winner; character 0 = all passed)
         -> every member   LootSpecialLootUpdateIIR    (the reserved table: [pos][owner] per settled slot)
         -> winner         DispatchAddItem
         -> every member   LootRemoveItemsIIR [pos]
90 s     -> every member   NewAllowedLooterIIR (bag, 0), DispatchCancelNeedGreedRollForItemsInLootBag
```

[V2: Bshamcap_priest-bearshaman_login_level5-10_b.tshark.json frame 152957, bag 0x12dd, a two-member group]
Need beats Greed, then the higher roll; a tie goes to the first roller. A slot settles when every member taking part
has voted; one missing vote keeps it open until the 90-second hold ends, when the rolls are cancelled and whatever
is left becomes anyone's. A slot everyone passed leaves the table and becomes free. A winner out of range, or with a
full backpack (`InventoryFull` feedback), keeps the slot and takes it from the bag.

`LootCharNeedGreedUpdateIIR`'s two flags are what the client's chat line reads (FUN_00729D10): `canNeed = 0` prints
"could not roll need", `need = 0` "rolled greed", otherwise "rolled need". Retail clears `canNeed` on about a third of
its rolls on grounds the captures do not show; the server always sends `canNeed = 1`
([gaps.md](../protocol/gaps.md#group-loot-every-mode-but-free-for-all-needgreed)).

A member's take reaches the rest of the group bracketed by the looter, as retail sends it to a member who is not
looting: `NewCurrentLooterIIR` (the taker), `LootRemoveItemsIIR`, `NewCurrentLooterIIR` (none). An emptied bag fades
for everyone in range and, 3.7 s later, gets an `N3ToClientQuitIIR` to every player its record was sent to; without
that the other members keep its sparkle and name.

A raid's loot settings win over its team's.
