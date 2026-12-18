# Network messages (v1)

Client → host messages are below, then host → client messages. The code is `core/Net/Messages.cs`,
`core/Net/ServerMessages.cs`, `core/Game/GameHost.cs` and `core/Game/GameClient.cs`.

# Client → host messages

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
| `ChumThrow` | facing, chum tier | 1 per 30 s | Player is idle; the point a half-power cast would land is water within max range of the host's copy of the player position; tier is common, uncommon or rare. Ownership can't be verified (saves are local), which is accepted: chum only raises odds, for everyone fishing the slick. The host creates the slick and sends it to all players |
| `ScoutRequest` | spot id | 1 per 5 s | Spot exists and is within reach of the player. Reply lists which factors are active there now |
| `JournalShareOffer` | target Steam ID | 1 per 10 s | Target is in the lobby. Host relays the offer only |
| `JournalShareChunk` | share id, chunk index, bytes | 20/s | Belongs to an accepted offer; total ≤ 64 KB; relayed only to that target. Receiver renders view-only and never merges it |
| `NotePlay` | instrument id, note, velocity | 20/s | Player is holding that instrument; note and velocity in range |
| `PropInteract` | prop id, impulse | 5/s | Prop exists; within reach; impulse clamped to max. Host simulates the result |

# Host → client messages

The host runs the rules; clients draw what it sends. Clients accept these only from the current host's Steam ID
and decode them without ever throwing, so a modded host can't crash its players.

| Message | Payload | Sent | Delivery |
|---|---|---|---|
| `Welcome` | protocol version | Once, when `Hello` matches | Reliable |
| `Rejected` | reason text | When `Hello` doesn't match (protocol, build or fish data); the host then removes the member | Reliable |
| `WorldSync` | total hours, time of day, weather, after-rain flag, season/tide/moon debug overrides | On join, when the weather changes, after a debug change, and every 5 s | Reliable |
| `SpotEventStarted` | kind, chum tier, water, x, z, radius, end hour, thrower id | When birds, a school or a chum slick starts; to a late joiner for every live event | Reliable |
| `PlayerMoved` | player id, position, facing, animation id | Up to 10/s per moving player, never back to the mover; on join for everyone already there | Unreliable (reliable on join) |
| `PlayerLeft` | player id | When a member leaves or is kicked | Reliable |
| `LineUpdate` | player id, state, landing x/z, tension, progress, thrashing, winding up | To everyone: at once when the line's state changes, otherwise 15/s while a line is out | Reliable on change, unreliable otherwise |
| `FishingNews` | player id, event, fish id, size | To everyone, for each event on a line (cast, landed, bite, hooked, caught, snapped...) | Reliable |
| `ActionRejected` | message type, code (busy, unknown bait, lands on land, hello first) | To the sender of a refused intent | Reliable |
| `PlayerCorrection` | position | To a player whose move was refused; the client snaps back | Reliable |

Rules the host keeps:

- **A bite never names the fish.** `FishingNews` for a bite carries no fish id, so a modified client can't see what's on the line before hooking it. The id arrives with `Hooked`.
- **The fight is the host's.** Clients send only whether the reel is held (`ReelInput`, repeated 12/s while fighting). A reel input older than 0.5 s counts as released, so a client that stops sending doesn't keep reeling.
- **Bite window slack.** The host adds 0.25 s to the bite window for remote players (they see the bite late and their hook arrives late). With 150 ms and 300 ms round trips a bot reacting in 0.2 s still landed 40 of 40 fish in tests. A purely local game uses no slack.
- **Casts are measured from the host's copy of the player.** The client sends any queued position, reliably, just before a cast or chum throw.
- **Progression stays on the client.** The host doesn't know coins, bait stock or the bucket. A client spends bait when the host says `Hooked`, records the catch on `Caught`, and spends chum when the host's `SpotEventStarted` names it as the thrower.

Not wired yet: chat, emotes, cosmetics, scouting, journal sharing, instruments and props (their client messages are decoded and rate-limited, and the host ignores them); the Steam transport for the host's own player; host handoff.

# Not client messages

- **Kick and ban** are host-local actions against Steam IDs. The ban list is stored in lobby metadata so it survives a host handoff.
- **Personal blocks** never leave the blocking player's machine.
- **Reports** open the player's Steam profile in the overlay; nothing goes to the host.
- **Lobby settings and tags** are written only by the lobby owner through Steam lobby metadata.
- **Catches, money and journal entries** come from the host's results and are saved by each client locally.
- **Chalk** (post-launch) will add `ChalkStroke` and `ChalkWipeOwnLayer`; not in v1.

# Host handoff

When the host quits, Steam makes another member the lobby owner, and that client becomes host.
It rebuilds state from what every client already mirrors (positions, loadouts, props) and reads the ban list from lobby metadata.
Casts and minigames in flight are cancelled.
