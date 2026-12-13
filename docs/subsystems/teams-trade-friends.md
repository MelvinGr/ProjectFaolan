# Teams, player trade and the friend list

All three decoded from one capture: `login_2-clients_group-trade-friend`, two retail clients on the same host, so
both sides of every exchange are on tape in one file — the dump's `Stream` field separates the ten connections
(five per client). The players narrate each step in chat, which is what labels the phases: *"leave goup now"*,
*"kick"*, *"trade"*, *";both friends added, friends are one sided, no accept needed"*, *"%set lootoptions, pass on
loot to rare"*.

`TeamTradeFriendCodecTests` gates every message we build against retail's bytes, with the captured hex pinned inline —
so the whole subsystem is re-proven on every test run rather than by a tool someone has to remember to point at the
corpus. [V3: TeamTradeFriendCodecTests.MemberRecord_RoundTripsCapturedBytes]

Each subsystem's three tiers matter, because they are not the same tier:

| subsystem | tier | why it matters |
| --- | --- | --- |
| team roster | CsPlayerAgent | invite/accept/join/leave/kick/loot options |
| group membership | GameServer (world) | two IIRs mirroring the roster onto the world connection |
| player trade | GameServer | the whole flow, one connection each side |
| friend list | ChatServer | not a game-server subsystem at all |

## The team member descriptor

One repeating record carries almost every team message, which is why the whole subsystem is a small amount of code
once it exists (`TeamMemberRecord`):

```
[ProtoID32 character][u16 len][name LATIN1]
[u32 class][u32 level][u32 mapId][u32 perCharacterWord][u32 0][u32 6][u32 0]
[u8 flagA][u8 flagB][u8 hasPlayfield]   [PlayfieldProxy, only when hasPlayfield]
[u32 opaqueA][u32 opaqueB][u32 0][u32 0][u8 0]
```

102 bytes for a 10-character name. The first trailing u32 is the class: the two captured members carry `0x29`
and `0x2C`, which are exactly `Class.Necromancer` and `Class.Demonologist`, and the chat server's friend-add reply
ends with the same byte for the same character — that is how the two corroborate each other. Then the level, the
map id, and one more per-character word (2 and 3 in the capture — not identifiable from two characters; sex
and race are the remaining candidates).

`0x29`/`0x2C` are also plausible levels, and the friend reply looks like a second sighting of the same field; the
enum match settles it, and so does the client: fed a level in the class slot, it accepts the invite record, answers it
with `RequestTeamInvite`, and refuses to raise the invite window, because it cannot build one for a class that does
not exist. The level slot reads a constant `5` in this capture because both members are level 5;
`DispatchCharacterSearchResult` carries the same record for several characters at once and reads 5 / 7 / 8 / 10
across its five captured bodies.

The third bool gates the playfield proxy — the client reads a proxy only when it is set, so a member with no
playfield is a shorter record rather than one carrying a zeroed proxy. The two bools before it are zero in every
captured record and name nothing on their own.

The four opaque words after the proxy appear nowhere else in the capture — not in login, not in the
snapshot — so they are CS-tier state that cannot be derived from anything we send, and computing them would be
invention. The first two differ per character (`0x00000301 0x59EA5C54` / `0x00018181 0x3BC035EC`) and the last two
and the trailing flag are zero in both. We carry them so a captured member round-trips byte-exact and send zero for
our own members. [V0: the team member record's four per-character opaque words]

## Team

```
c2s 0x2091 RequestTeamInvite            [member][u16 0]
c2s 0x2003 TeamInvite                   [ProtoID32 target][0][0][1]
s2c 0x2001 DispatchTeamInvite           [member][u16 0]
s2c 0x200A DispatchYouInvitedToTeam     [member]
s2c 0x200B DispatchInviteWithInviterFactionPoints  [member inviter][str message][FactionsList]   <- see below
s2c 0x209F DispatchReplyTeamInvite      [member][u16 0][u8 0]
c2s 0x2093 RequestTeamInviteWithInviterFactionPoints [inviter][str message][FactionsList]
c2s 0x2008 AcceptTeamInvite             [ProtoID32 inviter]        (CS tier)
s2c 0x200E DispatchYouJoinedTeam        [ProtoID32 team][ProtoID32 leader][ListFrame(n)][member × n][loot 18 B]
s2c 0x2013 DispatchTeamJoin             [ProtoID32 team][member]
s2c 0x2012 DispatchTeamLeave            [ProtoID32 team][member]
s2c 0x2016 DispatchSetNewTeamLeader     [ProtoID32 team][member]
s2c 0x2022 DispatchYouGotKickedFromTeam [member]
c2s 0x2006 TeamSetLootOption            [u32 0][u8 1][u32 option]
c2s 0x2008 LeaveTeam                    (empty)                    (GAME tier)
c2s 0x2009 KickFromTeam                 [ProtoID32 target]         (GAME tier)
c2s 0x204D SetPassOnLootLevel           [u32 level]                (GAME tier; 0xFFFFFFFF = no threshold)
```

`DispatchTeamJoin` / `TeamLeave` / `SetNewTeamLeader` share one layout — the method carries the verb.

The roster's member list is count-framed: retail's `0x00000BD3` is `3 × 0x3F1`, i.e. two members, not a constant
(the `ListFrame` rule). The leader's own record comes first in all six captured rosters.

The trailing 18 bytes are the team's settings block, and the client's reader (`FUN_00557960`, shared with the raid
records) splits them into five fields:

```
[u32 lootMode][u8 useNeedGreed][u8 flag][ProtoID32 masterLooter][u32 lootThreshold]
 00000000      01               00       00000000 00000000       00000002
```

Three of the five are corroborated from the other end: `TeamSetLootOption(int i_eLootMode, bool i_bUseNeedGreed,
int i_nNewLootThreshold)`'s captured c2s body is `00000000 01 00000002`, the same 0 / true / 2. The master-looter
slot is read with the ID32 idiom and has `TeamSetMasterLooter(const ID32&)` / `DispatchTeamMasterLooterChanged`
for company, but is `(0, 0)` in every captured roster, so that reading is structural.
`[V0: the team settings block's master-looter slot and second flag]`

The same reader splits the member record's trailing region: `00 00 01` before the playfield proxy is three bools
(the third gating the proxy), and the two words and nine zero bytes after it are four words and a flag. Every
captured record round-trips byte-for-byte.

Team ids are minted sequentially by the CS tier under class `0x0000DEA9`: the capture's three groupings are
`0x0051DD9A`, `0x0051DD9B`, `0x0051DD9C`.

Two method numbers are reused across tiers: `0x2008` is `AcceptTeamInvite` on the CS tier and `LeaveTeam` on the
game tier; `0x2009` is `KickFromTeam` on the game tier. Method indices are per interface, so they must not be unified.

### Looking for group, and the team search

```
c2s 0x2012 SetLookingForTeamStatus      [u8 looking][str message]      the CHARACTER's own flag
c2s 0x2014 GetLookingForTeamStatus      (empty)
c2s 0x2013 SetLookingForMemberStatus    [u8 looking][str message]      the TEAM's advert (leader only)
c2s 0x2015 GetLookingForMemberStatus    (empty)
s2c 0x2026 DispatchCharacterLookingForTeamStatus  [u8 looking][str message]
s2c 0x2027 DispatchTeamLookingForMemberStatus     [u8 looking][str message]
c2s 0x200B SearchForTeam                [ListFrame playfields][u32 min][u32 max][u32 memberMin][u32 memberMax][u32 skip]
s2c 0x200F DispatchTeamSearchResult     [ListFrame(n)][row × n][u8 moreHits]
                                        row = [ cTeam ][ str message ]
c2s 0x2005 TeamApply                    [ProtoID32 team]
s2c 0x2004 DispatchTeamCharacterApplied [member]
```

A row is a whole `cTeam` — the same record `DispatchYouJoinedTeam` carries, leader first — followed by the
advert its leader set. The trailing byte is `i_bMoreHits`, the paging flag that answers the request's
`i_nSkipResults`, not a list trailer.

**Every captured `DispatchTeamSearchResult` is the empty body `000003f1 00`** — six of them, across six
sessions — because no traced session ever had a team flagged as looking for members. The row grammar above is
therefore the client's own reader, not a decode: `CSPlayerInterfaceDispatch_t::DispatchTeamSearchResult()`
(`FUN_0133de00`, found by its "stream bad after `i_cResult` / `i_bMoreHits`" asserts) reads the vector through
`FUN_0134e9c0` and then one byte; `FUN_0134e9c0` is the ordinary count-framed list reader and calls, per element,
`FUN_00557960` (the `cTeam` reader) then `FUN_0048f840` (the string read — the same call the member record makes
for a NAME). The client's own name for the element is `TeamSearchResultRow_c`, taken from the RTTI of the GUI
slot that consumes the vector, `Slot2<…, const vector<TeamSearchResultRow_c>&, bool>` bound to
`TeamAndGuildSearchView_c` — the window that hosts both the team and the guild search tab.
`[V0: the team-search row's trailing string is the looking-for-members message]`

The two status messages share one body and so share one codec (`LookingForGroupStatusCodec`, `HandledMethods`):
which side is advertising is the method's job to say, not the body's. The team one is uncaptured too, and its
reader `FUN_01340110` reads the same bool-then-string pair in the same order.

`DispatchTeamCharacterApplied` carries a bare member record — its dispatcher `FUN_0133ccf0` calls the member
reader `FUN_005574d0` — so applying to a team from a search row tells the leader who applied, and the leader
invites them through the ordinary invite flow. Applying does not join.

### Group membership on the world connection

A join *also* pushes an IIR to every member's world connection, and a leave pushes its complement
(`GroupMembershipCodec`).

```
AddToGroupIIR      0x0DF44B73   [ProtoID32 member][u8 0][ProtoID32 team][ProtoID32 leader]   29-byte body
RemoveFromGroupIIR 0xE4FF0C85   [ProtoID32 member][u8 0][ProtoID32 team]                     21-byte body
```

One record per member — the joiner *and* the members already in the team — to every world connection in the team.

The chat server independently gains a `~Team` channel on both clients the moment the group forms, and drops it on
leave, which makes a cheap end-to-end check.

### `FactionsList` — the invite that carries the inviter's standing

The faction variant of the invite pair exists in this build and carries a whole standing set. Its reader
(`FUN_0133d5b0`) names its three fields in its own bail-out strings — *"stream bad after `'inviter'`"*, then
`'message'`, then `'factionPoints'` — so the read order is fixed, and the third field's reader
(`FUN_004d59a0`) gives the container:

```
FactionsList = [u32 (count + 1) * 0x3F1]  then count × { [u32 factionId][u32 points] }
```

It is an ordinary `ListFrame` — the reader divides by `0x3F1` and rejects a remainder — over `[key][value]`
pairs, and the caller builds a 0x18-byte red-black-tree sentinel, so it is a `std::map<u32,u32>` the same way
the Massive-PvP board is (a u32 key before each element). Nothing new to model: `ListFrame` plus a pair.

The two standing pushes (`DispatchApplyFactionRank` 0x4F,
`DispatchApplyFactionPoints` 0x50) are plain two-scalar bodies.

**Zero occurrences in the corpus**, and this client ships none of the twelve Khitai faction identities, so there is
nothing to fill a `FactionsList` with. The shape is recovered; the content is not in this build.

## Player trade

All on the game server. One message, one codec: the three ProtoID32-bodied messages are
`EntityIdCodec`, the cash pair `TradeCashCodec`, the added-item pair `TradeAddedItemCodec`, and the client's add
`AddTradeItemCodec`.

```
s2c 0x2068 DispatchRequestTrade          [ProtoID32 requester]     "X wants to trade"
c2s 0x2065 StartTrade                    [ProtoID32 partner]       the target opens the window
s2c 0x2069 DispatchStartTrade            [ProtoID32 partner]       to BOTH - each carrying the OTHER party
c2s 0x2067 SetTradeCash                  [u64 tin]
s2c 0x206E DispatchPartnerUpdatedCash    [u64 tin]                 to the partner
c2s 0x2068 AddTradeItem                  [u32 container][u32 owner][u32 itemPos][u32 destPos]
s2c 0x2070 DispatchTradeAddedItem        [u32 len][item snapshot][u32 destPos]   to the adder
s2c 0x206F DispatchTradePartnerAddedItem  (same body)                            to the partner
s2c 0x2071 DispatchClientNoLongerAcceptedTrade (empty)             a change cleared YOUR accept
c2s 0x206B AcceptTrade                   (empty)
s2c 0x206B DispatchClientAcceptedTrade   (empty)                   acks YOUR accept (first accept only)
s2c 0x206C DispatchPartnerAcceptedTrade  [ProtoID32 partner]       to the OTHER side (first accept only)
s2c 0x206D DispatchCompleteTrade         (empty)                   to BOTH on the second accept: the trade COMMITS
s2c 0x206A DispatchAbortTrade            (empty)                   the partner cancelled: close the window
```

then the `TradeCompletedSuccessfully` feedback overlay (`0x8D5A8B6B`) to both clients. Besides the two-client
capture, five single-client captures carry trades with a partner who was not recorded, and they supply the cancel and
the accept reset.

**The added-item body ends in the window slot, not a count.** The stack count is stat 26 inside the item; the trailing
word repeats the `destPos` of the add it answers: a destPos-0 add of a 5-stack is answered with a trailing 0
[V2: Bshamcap_priest-bearshaman_login_level5-10_a.tshark.json fr69628 → fr69631]. The two-client capture's one add has
destPos 1 and a stack of 1, so either reading fits it. The client draws the item at that slot, so writing the count
puts every single item in slot 1, as well as in the slot the client already drew it in.

**The accept that completes the pair is not acked.** The first accepter gets `0x206B` and the partner `0x206C`; the
second accept goes straight to `0x206D` on both connections
[V2: login_2-clients_group-trade-friend.tshark.json fr1332 → fr1335/fr1337].

**An offer change after an accept clears it, and says so.** Retail sends `0x2071` to the side whose accept was
cleared, right after the change (here the partner's added item)
[V2: Bshamcap_priest-bearshaman_login_level5-10_a.tshark.json fr69994 → fr69995]. Without it the client keeps
showing the accept as given while the server waits for a new one.

The server also sends `0x2072` `DispatchPartnerNoLongerAcceptedTrade` to the partner of that side, which retail is
never seen doing: a single-client capture cannot show the partner's window, and none of the captures catches an
accepter changing their own offer. It is sent on purpose, so that a partner is not left reading an accept the server
has discarded and trading on it. In-client it is enough on its own: with two clients, an accepter changing their own
offer clears the accept on the partner's window, although the handler is only known to fire the trade-window refresh.

**A cancel closes the other window with `0x6A`.** In three captures `DispatchAbortTrade` reaches the recording client
mid-trade with no cancel of its own, so the partner cancelled
[V2: xxx_rogue-ranger_login_level1_20260808-1650_b.tshark.json fr205913]. The server sends it to both sides on
`AbortTrade` or `DeclineTrade` (the canceller's window also stays open until the server answers), and to the remaining
side when a trader disconnects.

**c2s `0x2068` is `AddTradeItem` while s2c `0x2068` is `DispatchRequestTrade`** — the same method index on the
two interfaces. The captured container kind is 104 (the backpack) and the owner field is the sender's own character
id. [V0: the two unnamed trade replies 0x206B and 0x206D]

The client's recovered method table completes the c2s set, and its indices line up exactly with the captured ones
(`0x2065`/`0x2067`/`0x2068`/`0x206B`, and `0x2064` in two captures, all match), so it can be trusted here:

```
c2s 0x2064 RequestTrade(ID32 target)              a dedicated request, alongside the BCC path
c2s 0x2066 DeclineTrade(ID32 target)              refuse before the window opens
c2s 0x2069 RemoveTradeItem(int destPos)           take an item back off the table
c2s 0x206A MoveTradeItemInternal(pos1, pos2)      drag an offered item within the window
c2s 0x206C AbortTrade()                           CANCEL
```

`AddTradeItem`'s signature is `(ID32 inventory, int itemPos, int destPos)` — **the last field is the trade-window
slot, not a quantity.** There is no count in the message at all: the whole stack moves. (The capture's one add carries
destPos 1 for a stack of 1, so a count reading happens to fit it.)

The matching s2c remove halves are buildable because a `*Methods` member is the wire field, recovered from the
per-class dispatcher switch rather than the string catalog (which would put `DispatchRequestTrade` at `0x205F` where
retail sends `0x2068`):

```
s2c 0x2073 DispatchTradePartnerRemovedItem(i_nItemPos)   the OTHER side took an item off
s2c 0x2074 DispatchTradeRemovedItem(i_nItemPos)          my own removal, echoed back
```

One scalar each, written bare and big-endian with no header — the same rule as the guild-bank bodies — and the exact
mirror of the captured ADD pair: one body, two opcodes, partner-facing one slot below
own-facing. Built by `TradeRemovedItemCodec`, gated by `TradeRemovedItemCodecTests`.
[V1: docs/re/aoc-client-rpc-methods.json]

### The no-arg slots around the trade run

The client's dispatch table names none of them, and it cannot: its method catalog records a method's ARGUMENT
signature, and these have none. But a no-arg method's dispatch branch is a bare stub calling one interface
vtable slot, and on this family `slot = (method + 1) * 4` — measured on all eight, with the four that already
have names as the controls. `GamecodeClient_t` is the implementing class (`GameCharInterface_t`'s overrides are
all empty), so its override IS the semantics:

| method | vtable | what the client does |
|---|---|---|
| `0x6A` `DispatchAbortTrade` | `+0x1AC` | `CoreTradeHolder::TradeAbort()` — the client's own assert string |
| `0x6B` `DispatchClientAcceptedTrade` | `+0x1B0` | sets the local holder's `accepted` byte and refreshes the window — byte for byte `0x6C`'s body, on your own holder instead of the one its ID32 names |
| `0x6D` `DispatchCompleteTrade` | `+0x1B8` | the holder's own reset: in-trade flag cleared, `accepted` and both cash slots zeroed, both item lists freed, then the trade-ended signal with 1 where `TradeAbort` sends 0 |
| `0x71` `DispatchClientNoLongerAcceptedTrade` | `+0x1C8` | the exact inverse of `0x6B` — `accepted` back to 0. Sent when an offer change clears the recipient's accept |
| `0x72` `DispatchPartnerNoLongerAcceptedTrade` | `+0x1CC` | fires the trade-window refresh signal and nothing else. Never sent by retail in the corpus; the server sends it when a partner's accept is cleared |
| `0x75` `DispatchDeleteCachedLDBData` | `+0x1D8` | not trade at all — logs *"DeleteCachedLDBData remote method was called."* Never sent |

Two of those agree with the captures independently: `0x6B` lands on the accepter's own
connection right after their `AcceptTrade`, and `0x6D` on both connections as the trade commits — which is
exactly what the two handlers do.

### `0x6A` closes a shop as well as a trade

The handler said *what* it does; the corpus says *when* retail sends it. Apart from the player-trade cancels above,
it is almost always the immediate reply to `CloseShop`: of the 153 frames across the 132 captures first measured, 152
are, and the odd one out follows an `UpdateQuestMarkerNPC`, i.e. a shop closed by walking away rather than by
clicking. A vendor session is a trade to the client, which
is why one message serves both, and it is why the handler's assert string reads *"is closing all trades"*
(plural) rather than naming a partner.

The server answers `CloseShop` with it (`GameWire.SendTradeAbort`).
[V2: Hakotep_hox_login_gameplay0.tshark.json fr695 → fr697, and 151 more like it across the corpus]

It aborts every open trade, not just the shop, so it is never sent to answer `CloseShop` while a player-to-player
trade is running (a shop and a trade cannot both be open).

Uncaptured: whether an internal move notifies the partner at all, what retail sends the canceller itself, and whether
a partner going offline mid-trade produces anything beyond the abort. Retail also sends a `DispatchSetItemStat` on the
offered bag slot after some adds, which is not decoded or built.

## Friend list

On the ChatServer (`FriendStateCodec`, `ChatSenderInfoCodec`, `FriendPresenceCodec`, `FriendRefCodec`). Sweeping the whole capture for a game-tier friend opcode finds only
`c2s 0x2092 RequestNewJoinHasHostileInFriends`, a team-invite safety check — the list itself is chat-tier:

```
c2s 0x0028  [u32 characterId]                                        add
s2c 0x0028  [u32 characterId][u8 online][u8 5][u32 stamp][u8 class]   the added friend's state
c2s 0x0029  [u32 characterId]                                        remove
s2c 0x0029  [u32 characterId]                                        echoed back
s2c 0x0025  [u64 0][u32 stamp][u16][u8][u16 len][name]               presence push, BY NAME
```

**One-sided, with no accept handshake** — stated outright in the capture's chat — so there is no invite state
machine: an add is a write plus a presence subscription. Note the presence push is addressed by NAME while
everything else uses the character id.

The chat framing is `[u16 opcode][u16 bodyLen][body]`, read from the raw pcap (`0025 001b …`, `0028 000b …`).

An add is four packets, and the third is the one that matters:

```
c2s 0x0028  [u32 characterId]                                          add
s2c 0x0025  [u64 0][u32 stamp][u16 len][u8 0x53][u16 len][name]         presence, BY NAME
s2c 0x0014  [u32 characterId][u32 0][u16 len][name]                     the id -> NAME binding
s2c 0x0028  [u32 characterId][u8 online][u8 level][u32 stamp][u8 class]  the friend's state
```

At login the stored list arrives as `0x0014` + `0x0028` pairs, one per friend, in the same burst as the channel
subscriptions and the welcome message — and with no presence push. Both message SHAPES are byte-gated
[V3: TeamTradeFriendCodecTests.Friend_NameBinding_IsByteExact]; the burst placement is not, and cannot be read out of
the two-client capture — that account had no friends before it added them, so the restore-on-login timing comes from a
later login-with-friends session (see the note on it in `ChatServerListener`).

**Omitting the `0x0014` renders nothing at all** — no entry, no error. The client is left holding an id and a state
with no name attached, so the list stays empty while the other two messages are byte-perfect.

**Level and class are both in the state**, which is what the client's hover tooltip shows. Six friends of six different
levels and classes settled a reading that one capture of two characters could not: every trailing byte is a valid
`Class` id (`HeraldOfXotli`, `BearShaman`, `Demonologist`, `TempestOfSet`, `Demonologist`, `Barbarian`) while the level
byte reads 7/10/5/8/10/5. (A two-character capture alone leaves the class byte ambiguous against levels 41/44.)

**The presence push's u16 is a length**, not a constant: it is `nameLen + 3` (the tag byte plus the length-prefixed
name), verified across five names — 6→9, 10→13, 7→10, 6→9, 8→11. Read off a single 10-character name it looked like a
fixed `0x000D`, which left every push for any other name malformed.

**Presence must be pushed on login and logout.** After restoring its own list, a character's entry is re-sent to every
online character who has it on theirs (`0x0014` + `0x0028`), and again with `online = 0` when it disconnects. Without
this a friend's status is frozen at whatever it was when the watcher logged in - whoever connects first sees the other
as offline forever, because the restore can only report who is already connected - and the client hides offline friends
(confirmed in-client), so the panel looks empty even though the entry exists - while the right-click menu still offers
"remove from friends list" for the friend it will not display. That gap between "the client knows the entry" and "the
client shows it" is the tell. The reverse lookup this needs is a genuinely different query from the forward one,
because the list is one-sided. The message is the captured one; the trigger is inferred - no capture covers a friend
logging in or out while someone watches. Verified in-client.

**The state's stamp is a union on the online flag**, and both halves are observed.

*Offline* is a unix **last-seen**: the captured offline friend's `0x6A64AD51` is 2h06 before that capture was taken,
and `NecroL80_..._annotated_9` adds four more decoding to 2011/2016/2021 — dormant friends. We send
`Character.LastConnection`, the same column and union `GuildService`'s member record already uses.

*Online* is that friend's **playfield-instance token**. Each of `addfriends`' five online friends carries a stamp that
appears again inside **that same friend's own record** in the who-result, ~72 bytes in, which is where
`TeamMemberRecord`'s embedded `PlayfieldProxy` keeps its token — four of them `0x01EDA8B2` and `Llewyl`
`0x01EDAF93`, reproduced friend-for-friend rather than as one shared constant. The player's own `LoginConnectReady`
ends in a `PlayfieldProxy` carrying that same `0x01EDA8B2` (same instance), and in `xxx_2clients_jumping` two online
friends carry values found nowhere else in the capture — friends in another instance. A timestamp reading cannot
produce any of that (`0x01EDA8B2` is 1971). We source it live from the game tier through `IGameServerDispatcher`.

### Claude is a virtual friend

Because the list is one-sided and server-pushed, an entry needs no character behind it: there is no accept step and
no roster the client validates against, so an entry simply *is* the `0x0014` + `0x0028` pair. `ChatServerListener`
sends one for the synthetic Claude identity (`0xC1A0DE05`) right after the stored list, gated on `McpEnabled` — the
same gate as the Claude channel, since an entry nobody can answer would be a lie. It reports online, which puts
the stamp on the playfield-token branch, and Claude is in no playfield, so it sends `FriendStateCodec.OnlineStamp` —
exactly the case that fallback exists for. Level and class have no "none" encoding on this message and are a choice
rather than a decode.

Nothing is written to `Friends`: `0xC1A0DE05` is not a character id and the FK would refuse it, and the entry is
regenerated every login. So a removal lasts until the next login (`RemoveFriend` echoes the id and the delete
no-ops), and a re-add is answered by re-sending the entry rather than by the "No such character" a row lookup would
produce. The payoff is presence plus one-click access: a tell to that id already lands in the MCP bridge log.

## How ours is wired

`TeamService` is a composed collaborator of the **CsPlayerAgent listener**, like `GuildService`: the CS tier owns the
roster and every roster dispatch, and takes the cross-connection client lookup as a delegate seam. A team is
ephemeral — nothing is persisted, deliberately, because a retail team does not survive a logout, so a table would
be state with no owner (and there is no migration to carry).

`LeaveTeam` / `KickFromTeam` arrive on the player's world connection, so the world listener reaches the roster
through `ICsPlayerAgentDispatcher` — the same seam shape as `IGameServerDispatcher` and `IChatServerDispatcher`, and
for the same reason: the relationship is mutual (the roster pushes group-membership IIRs back onto world
connections via `IGameServerDispatcher.SendGroupMembership`), and a listener only exists once the host starts it.

A logout leaves the team too, or the roster keeps a member nobody can reach and the next broadcast pushes at a dead
connection.

The LFG registry lives on the same service: a per-character "looking for team" flag and, on each live team, its
leader's "looking for members" advert. Both are live state and neither is persisted, for the roster's own reason - a
team does not outlive the session, and an advert for a connection that has ended is worse than no advert, so a
disconnect drops the character's flag alongside its matchmaking and group-finder signups. `SearchForTeam` is answered
from that registry: only advertised teams, narrowed by every criterion the client sent (playfields, level range,
member-count range) and paged by `i_nSkipResults`, with `i_bMoreHits` set when the page did not exhaust the matches.
`TeamSearchServiceTests` gates which teams come back and which criteria bite; `TeamSearchResultCodecTests` gates the
bytes, including that an empty result is still retail's exact five.

`TeamServiceTests` gates the roster transitions (accept/leave/kick/promote/dissolve, and that an accept with no
pending invite does nothing — the inviter is taken from the server's pending-invite table, not the client's body).

Two requests the client sends around a join get no reply from retail — `SetPassOnLootLevel` (`0x204D`) and
`RequestNewJoinHasHostileInFriends` (`0x2092`) on the game tier: nothing follows them on the same stream, so leaving
them unanswered is retail-faithful. `TeamSetLootOption` (`0x2006`, CS tier) is held on the live team and echoed to
every member as `DispatchTeamLootOptionChanged` (the same three fields; the echo is not capture-confirmed); nothing
reads the setting, because the server does not arbitrate loot rolls.

### Addressing and the header, which is what actually made the invite work

Verified in-client: invite, accept, leave and kick all work.

**The reply's method needs two varint bytes.** `DispatchReplyTeamInvite` is method 159 (`0x209F` in a dump), which is
≥ 128, so `method_instance` needs a second varint group — the trailing `0x01` a dump shows after the method, the same
byte `KeepAliveService`'s `DispatchPong` carries on this interface ([`../protocol/02-rpc.md`](../protocol/02-rpc.md)).
`Rpc` writes the method as a varint, so nothing passes that byte by hand. Retail carries it on both the request and the
reply (`f682`, `f683`), and it is why the `0x01` tail appears on exactly `0x2082`, `0x2092`, `0x209F`, `0x20AC`,
`0x20AD`, `0x20C5` and `0x20D0` in this capture — all ≥ `0x2080`, none below. A reply missing it is discarded, and since
the reply is what raises the window, the symptom is: the client takes the invite, echoes it back in
`RequestTeamInvite`, and nothing happens — even with a byte-exact body.


Every CsPlayerAgent s2c packet is addressed to the recipient's own `CSPlayerInterface` instance — its character
id — and sent from the server object (`CSPlayerAgent`, instance `0x04`). Retail does this on every one: `f678` carries
the inviter's id, `f680` the target's. A push addressed to instance `0` arrives and is dropped, and the failure is
quiet in exactly the way that costs time: the invited client received `DispatchTeamInvite`, answered it with
`RequestTeamInvite`, and simply never showed a window.

The game tier's `DispatchReplyTeamInvite` likewise replies from the `GameCharAgent` object (instance `0x10`), not from
the world sender endpoint the rest of that listener uses — a reply belongs to the interface pair its request arrived
on.
