# Movement validation

With `Server:ValidateMovement` on (off by default), the server refuses a player move it could not have made and snaps
the client back, as retail does. `MovementService.HandleMove` runs the check on every `CharDCMoveIIR` before anything
else uses the position; the rule is `MovementAllowance`, one per player `WorldEntity`.

## What retail does

Retail checks movement itself. When a client jumped 100 units in 60 ms, retail did not echo the move: it sent a
`SetPosIIR` for the mover at the last good position about 50 ms later, and the client's next move is back there. The
25.7-unit step just before it (about 100 u/s) was not echoed either. A normal move is echoed back to the mover with
its env byte cleared, which is how an accepted move is told from a refused one in a capture.

Retail also sends the mover `SetPosIIR`s that have nothing to do with speed: more than 10,000 follow moves under
5 u/s. So a SetPos on its own is a position correction, not proof of a speed refusal.

## The rule

The allowance is horizontal distance earned at 30 u/s of wall-clock time, banked up to two seconds (60 units), and
spent by each accepted move. A move that would overdraw it is refused, spends nothing, and leaves the player where the
server has them.

- **One speed for every gait.** The client's own velocity clusters at about 3 u/s (walk), 5 (run), 8 (sprint) and 11
  (mounted). Level-80 characters also run at 14, 18, 20.5 and 26 with no ride buff on the connection, so the
  server's `IsMounted` does not separate fast from slow, and a lower on-foot cap would snap them back. 30 u/s clears
  the fastest sustained retail speed by about 15%.
- **Height is not counted.** Falls are physics, not locomotion, and fall damage already reads the vertical speed.
- **The bank** absorbs moves that arrive bunched after a network stall.
- **A server relocation starts afresh.** Knockback, the execution move, death and respawn and the teleports all write
  `WorldEntity.Position`. A position that no longer matches the last accepted move is one the server set, so the
  allowance measures from it with a full bank, and none of those paths has to tell the check anything.
- **A pinned spellweaver** is not checked: the existing pin already holds them.

Replayed against the corpus, taking each client move retail echoed or snapped back as the answer, the allowance
agrees on all but 26 of about 265,000. Those 26 are relocations retail made without a SetPos (a 1,066-unit jump in a
creation capture) and some runs averaging about 35 u/s over six to ten seconds. It passes about 2,200 slow moves that
retail corrected for its own reasons.

## A refused move

The server answers as retail does: no echo and no relay, so nobody sees the jump; nothing the move would trigger
(standing up, reach goals, NPC approach, hazards, the cast cancel); and `SetPosCodec.Build(handle, position, default,
0x01)` back to the mover, the flag-1 SetPos that keeps the facing, which knockback already uses. Each refusal is
logged as a warning. Nothing disconnects the player.

## Code

- `Faolan/GameServer/World/MovementAllowance.cs` - the allowance.
- `Faolan/GameServer/World/MovementService.cs` - the check and the snap-back.
- `Faolan.Tests/MovementAllowanceTests.cs` - retail top speed never refused, a 40 u/s speed-hack refused once the
  bank runs out, relocations, height and bad coordinates.
