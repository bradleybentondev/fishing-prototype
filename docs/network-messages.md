# Client → host messages (v1)

The host is the only authority and trusts nothing a client sends until it has checked it.
This is the complete list of messages a client may send. Any other message type is dropped.
Clients send **intents**, never results: no message sets another player's state, the ban list or lobby settings.

## Checks on every message

| Check | Rule | On failure |
|---|---|---|
| Sender | Steam ID is on the host's lobby member list and not banned | Drop |
| Type | Known message type for this protocol version | Drop, +1 strike |
| Size | ≤ 1 KB, except `JournalShareChunk` | Drop, +1 strike |
| Parse | Payload decodes cleanly into the expected fields | Drop, +1 strike; never throw |
| Rate | Under the per-type limit below (token bucket per sender) | Drop |
| Strikes | 10 strikes in 60 s | Host auto-kicks the sender |

## Messages

| Message | Payload | Rate limit | Host checks |
|---|---|---|---|
| `Hello` | protocol version, game build, content-pack list hash | once per join | Version and build match; pack hash matches the lobby's; otherwise reply `Rejected` and remove |
| `MoveState` | position, facing, animation id | 20/s | Distance since last state ≤ max speed × elapsed + slack; inside world bounds; known animation id. Otherwise snap the player back |
| `Emote` | emote id | 2/s | Known emote id |
| `ChatMessage` | text | 1/s, burst 5 | ≤ 200 chars, valid UTF-8, control chars stripped, host filter applied. Receivers apply their own blocks and filter |
| `CosmeticLoadout` | list of cosmetic ids | 1 per 2 s | Every id known; count ≤ slot count. Ownership can't be verified (saves are local), which is accepted: rewards are cosmetic only |
| `CastRequest` | aim direction, power, bait id | 1/s | Not already casting; power in 0–1; landing point is water within max range of the host's copy of the player position; bait id known. The host then rolls the catch with `FishOdds.Roll` |
| `HookSet` | none | 4/s | A bite is active for this player; arrival time inside the bite window plus latency slack (host clock) |
| `ReelInput` | reel strength 0–1 | 20/s | A catch minigame is active for this player; value clamped. The host decides success |
| `CancelCast` | none | 2/s | Player is casting; otherwise ignore |
| `ChumThrow` | chum tier | 1 per 30 s | Player is idle; the point a half-power cast would land is water within max range of the host's copy of the player position; tier is common, uncommon or rare. Ownership can't be verified (saves are local), which is accepted: chum only raises odds, for everyone fishing the slick. The host creates the slick and sends it to all players |
| `ScoutRequest` | spot id | 1 per 5 s | Spot exists and is within reach of the player. Reply lists which factors are active there now |
| `JournalShareOffer` | target Steam ID | 1 per 10 s | Target is in the lobby. Host relays the offer only |
| `JournalShareChunk` | share id, chunk index, bytes | 20/s | Belongs to an accepted offer; total ≤ 64 KB; relayed only to that target. Receiver renders view-only and never merges it |
| `NotePlay` | instrument id, note, velocity | 20/s | Player is holding that instrument; note and velocity in range |
| `PropInteract` | prop id, impulse | 5/s | Prop exists; within reach; impulse clamped to max. Host simulates the result |

## Not client messages

- **Kick and ban** are host-local actions against Steam IDs. The ban list is stored in lobby metadata so it survives a host handoff.
- **Personal blocks** never leave the blocking player's machine.
- **Reports** open the player's Steam profile in the overlay; nothing goes to the host.
- **Lobby settings and tags** are written only by the lobby owner through Steam lobby metadata.
- **Catches, money and journal entries** come from the host's results and are saved by each client locally.
- **Chalk** (post-launch) will add `ChalkStroke` and `ChalkWipeOwnLayer`; not in v1.

## Host handoff

When the host quits, Steam makes another member the lobby owner, and that client becomes host.
It rebuilds state from what every client already mirrors (positions, loadouts, props) and reads the ban list from lobby metadata.
Casts and minigames in flight are cancelled.
