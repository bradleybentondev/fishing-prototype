# Network messages (v2)

Client → host messages are below, then host → client messages. The code is `core/Net/Messages.cs`,
`core/Net/ServerMessages.cs`, `core/Game/GameHost.cs` and `core/Game/GameClient.cs`.

# Client → host messages

The host is the only authority and trusts nothing a client sends until it has checked it.
This is the complete list of messages a client may send. Any other message type is dropped.
Clients send **intents**, never results: no message sets another player's state, the ban list or lobby settings.

## Session envelope

Every client message except `Hello` is `type byte, u32 session id, payload`. The session id is the one the host
issued in `Welcome`. The Steam channel is per lobby, so it proves *who* sent a packet, not *when*; the session id
is what proves a packet belongs to this join. `Hello` has no session field, because the client has none yet.

## Checks on every message

| Check | Rule | On failure |
|---|---|---|
| Sender | Steam ID is on the host's lobby member list and not banned | Drop |
| Greeted | The sender's `Hello` was accepted (anything but `Hello` before that) | Drop, reply `ActionRejected(hello first)` |
| Session | The envelope's session id is the one issued to this sender's latest `Welcome` | Drop (`StaleSession`), no strike: a packet from before a rejoin is normal, not hostile |
| Type | Known message type for this protocol version | Drop, +1 strike |
| Size | ≤ 1 KB, except `JournalShareChunk` | Drop, +1 strike |
| Parse | Payload decodes cleanly into the expected fields | Drop, +1 strike; never throw |
| Rate | Under the per-type limit below (token bucket per sender) | Drop |
| Strikes | 10 strikes in 60 s | Host auto-kicks the sender |

## Messages

| Message | Payload | Rate limit | Host checks |
|---|---|---|---|
| `Hello` | protocol version, game build, content-pack list hash, client nonce | 0.5/s, burst 3 (retries and rejoins are normal) | Version and build match; pack hash matches the lobby's; otherwise reply `Rejected` and remove. Nonce is non-zero. See "Joining and rejoining" |
| `MoveState` | position, facing, animation id | 20/s | Distance since last state ≤ max speed × elapsed + slack; inside world bounds; known animation id. Otherwise snap the player back |
| `Emote` | emote id | 2/s | Known emote id |
| `ChatMessage` | text | 1/s, burst 5 | ≤ 200 chars, valid UTF-8, control chars stripped, then the host's word filter masks blocked words (see "Chat filter") and the host broadcasts `ChatLine` to everyone. Receivers apply their own blocks, mutes and filter |
| `CosmeticLoadout` | list of cosmetic ids | 1 per 2 s | Every id known; count ≤ slot count. Ownership can't be verified (saves are local), which is accepted: rewards are cosmetic only |
| `CastRequest` | aim direction, power, bait id, cast id | 1/s | Cast id is above every cast id this player sent this session (else `Duplicate`); not already casting; power in 0–1; landing point is water within max range of the host's copy of the player position; bait id known. The host then rolls the catch with `FishOdds.Roll` |
| `HookSet` | cast id, choice (0 timed, 1 Gentle, 2 Firm) | 4/s | Cast id is the player's current cast and its line is out (else `Stale`, or `TooLate` once when that cast's bite just expired); a bite is active; arrival time inside the bite window plus latency slack (host clock); the choice matches the pending fish (else `FishingNews(WrongHookset)` with no fish id) |
| `ReelInput` | cast id, reel strength 0–1 | 20/s | Cast id is the player's current cast (else dropped silently: it streams); a catch minigame is active for this player; value clamped. The host decides success |
| `CancelCast` | cast id | 2/s | Cast id is the player's current cast and its line is out (else `Stale`) |
| `ChumThrow` | facing, chum tier | 1 per 30 s | Player is idle; the point a half-power cast would land is water within max range of the host's copy of the player position; tier is common, uncommon or rare. Ownership can't be verified (saves are local), which is accepted: chum only raises odds, for everyone fishing the slick. The host creates the slick and sends it to all players |
| `ScoutRequest` | spot id | 1 per 5 s | Spot exists and is within reach of the player. Reply lists which factors are active there now |
| `JournalShareOffer` | target Steam ID | 1 per 10 s | Target is in the lobby. Host relays the offer only |
| `JournalShareChunk` | share id, chunk index, bytes | 20/s | Belongs to an accepted offer; total ≤ 64 KB; relayed only to that target. Receiver renders view-only and never merges it |
| `NotePlay` | instrument id, note, velocity | 20/s | Player is holding that instrument; note and velocity in range |
| `PropInteract` | prop id, impulse | 5/s | Prop exists; within reach; impulse clamped to max. Host simulates the result |
| `VoteKick` | target Steam ID | 1 per 5 s, burst 2 | Voter and target are both greeted players; target is not the voter and not the host's own seat (else `ActionRejected(NotAllowed)`). See "Vote kick" |

# Host → client messages

The host runs the rules; clients draw what it sends. Clients accept these only from the current host's Steam ID
and decode them without ever throwing, so a modded host can't crash its players.

| Message | Payload | Sent | Delivery |
|---|---|---|---|
| `Welcome` | protocol version, session id, client nonce, seat (u8, 0 to 11, last byte) | When `Hello` matches; again, unchanged, for a repeated `Hello` with the same nonce | Reliable |
| `Rejected` | reason text | When `Hello` doesn't match (protocol, build or fish data) or every seat is taken (`Lake is full`); the host then removes the member | Reliable |
| `WorldSync` | total hours, time of day, weather, after-rain end (the total hour the window ends: infinity while it rains, 0 for none), season/tide/moon debug overrides | On join, when the weather changes, after a debug change, and every 5 s | Reliable |
| `SpotEventStarted` | kind, chum tier, water, x, z, radius, end hour, thrower id | When birds, a school or a chum slick starts; to a late joiner for every live event | Reliable |
| `PlayerMoved` | player id, position, facing, animation id | Up to 10/s per moving player, never back to the mover; on join for everyone already there | Unreliable (reliable on join) |
| `PlayerLeft` | player id | When a member leaves or is kicked. From then on the client ignores that player's `PlayerMoved` and `LineUpdate` until `PlayerJoined` names them again, so a late packet cannot bring them back | Reliable |
| `PlayerJoined` | player id | To everyone else when a player is greeted (a first join, a rejoin, or greeting a new host), just before their `PlayerMoved` | Reliable |
| `LineUpdate` | player id, state, landing x/z, tension, progress, thrashing, winding up, cast id, seq | To everyone: at once when the line's state changes, otherwise 15/s while a line is out | Reliable on change, unreliable otherwise |
| `FishingNews` | player id, event, fish id, size, cast id | To everyone, for each event on a line (cast, landed, bite, hooked, caught, snapped...) | Reliable |
| `BiteSignal` | player id, tug, seconds waited, cast id | To everyone, when a bite clue is on | Reliable |
| `ActionRejected` | message type, code (busy, unknown bait, lands on land, hello first, stale, duplicate, not allowed, too late) | To the sender of a refused intent | Reliable |
| `PlayerCorrection` | position | To a player whose move was refused; the client snaps back | Reliable |
| `Kicked` | reason text (≤ 100 chars), banned flag | Only to the removed player, just before the host drops them (kick, vote, ban), and once to a banned Steam ID that says `Hello` again. The client sets `RemovedReason`, ignores the host from then on and sends nothing | Reliable |

## Moderation

- **Kick** (`GameHost.Kick(id, reason, ban)`): the host sends `Kicked` to that player, then removes them, which tells everyone else with `PlayerLeft`. The host cannot kick its own seat.
- **Ban**: a kick that also adds the Steam ID to the host's ban list. `GameHost.BansChanged` fires with the whole list; the lobby owner writes it with `LobbyMetadata.EncodeBans` to the `fg_bans` key. On startup or after a handoff, `GameHost.LoadBans` restores it from `LobbyMetadata.DecodeBans` (a banned player who is in the lobby right now is kicked). `Unban` lifts one. Bans beyond `LobbyMetadata.MaxBans` (350) do not fit in the metadata value.
- **A banned Steam ID that returns** (Steam lets it into the lobby; the host's ban list is the authority): the first packet it sends gets `Kicked(banned)` and the host removes it. After that its packets are dropped without an answer until Steam lists it as a member again. It never gets a `Welcome`.
- **Vote kick**: any greeted player may send `VoteKick(target)`. A vote counts only against another greeted player who is not the host's own seat (the host can kick directly instead); anything else is `ActionRejected(NotAllowed)`. One vote per voter per target; votes expire after 120 s and are cleared when the voter or the target leaves. When more than half of the other greeted players (everyone but the target) have a live vote, the host kicks the target with reason "Removed by vote" and **no ban**, so they can rejoin. The host sends nothing per vote.
- **Blocks and mutes are local.** `SocialFilter` keeps blocked Steam IDs in a versioned JSON file (temp file then replace; a corrupt file is copied to `.bak` and the list starts empty) and mutes in memory for the session. A client drops `ChatLine` from a blocked or muted sender before `ChatReceived`, and `GameClient.IsHidden(id)` lets the UI hide or grey the player. Nothing about blocks is ever sent to the host or other players.
- **Player list.** `GameClient.PlayerIds` is self (once welcomed) plus every player the host has told it about, with `RosterChanged` when it changes. Names are not on the wire: the UI looks them up in Steam by ID. Reporting opens that player's Steam profile in the overlay; nothing goes to the host.

## Chat filter

`core/Net/ChatFilter.cs`, with its word list in `data/chat/blocked_words.txt` (one word per line; `#` comments; a leading `*` also matches inside longer words). The host masks every `ChatMessage` before broadcasting `ChatLine`, and each client masks incoming chat again with its own filter, so a modified host cannot push words past a receiver.

- Blocked words are replaced by `*` of the same length, so chat layout and the 200-char cap are unchanged.
- Matching ignores case, accents, leetspeak (0 o, 1 i or l, 3 e, 4 a, 5 s, 7 t, @ a, $ s, and ! between letters as i), letters repeated for emphasis ("fuuuck"), and punctuation inside a word ("f.u.c.k"). Spaces are not seen through.
- Scunthorpe: a listed word matches only a whole word, or a whole word plus an ending (s, es, ed, er, ers, ing, in, y), so "class", "assassin" and "Scunthorpe" pass. Numbers alone ("455") are never leetspeak.
- The shipped list is a placeholder; the team curates it. The game loads it the way `FishDatabase` loads fish: read `res://data/chat/blocked_words.txt` and call `ChatFilter.FromText`.

## Seats (up to 12 players)

- A lobby holds up to `ProtocolLimits.MaxPlayers` (12) players. The host gives each greeted player the **lowest free seat** (0 to 11) and frees it when they leave or are removed. A restarted join keeps its seat. The host's own player always takes seat 0.
- On the lake each seat is a lane of the north bank (`LakeBank`): 28 m of shore split into 12 lanes, each with a small gap, so lanes never overlap. A client clamps its own walking to the lane named in `Welcome`; the host refuses any `MoveState` outside the sender's lane with `PlayerCorrection`. Other players' lanes are read from their `PlayerMoved` positions, so seats need no message of their own.
- When no seat is free the host sends `Rejected("Lake is full")` and removes the member. Steam's lobby limit normally stops a 13th player first.
- `Welcome` gained its seat byte at the end of the payload. A decoder refuses a seat of 12 or more, and refuses the old seatless layout.
- Server message type 14 is `PlayerJoined`; 13 (`Kicked`) belongs to the safety work.

## Lobby metadata (discovery)

The owner writes these when the lobby is created and keeps `fg_occ` current; everyone reads them. `core/Net/LobbyDiscovery.cs` encodes, decodes and filters them without Steam.

| Key | Value |
|---|---|
| `fg_game` | The build tag (`lake-3`); lobbies without it are not ours |
| `fg_name` | Display name, at most 40 characters |
| `fg_vis` | `public`, `friends` or `private`; anything else reads as private |
| `fg_region` | Region tag (Steam country code), upper case, at most 8 characters |
| `fg_occ` | `current/max`, for example `3/12` |
| `fg_proto` | Protocol version |
| `fg_packs` | Fish-data content hash, 16 hex digits |
| `fg_nospoil` | `1` when the host asked players not to share discoveries |

Public rooms are closed (`LobbyDiscovery.PublicRoomsEnabled = false`) until the safety work (#15) is signed off: a public create becomes friends-only with a note and public lobbies are neither requested nor listed. Private lobbies are never listed; they are joined by invite or lobby ID.

## Joining and rejoining

- **Hello nonce.** A client picks a fresh non-zero random nonce for each join attempt. Hello retries within one attempt reuse it.
- **Welcome.** The host issues a fresh non-zero random session id per greeting and echoes the nonce. The client accepts a `Welcome` only if the nonce matches its current attempt, and stores the session id. A `Welcome` for another attempt is ignored.
- **Same nonce again** (the first `Welcome` may have been lost): the host sends the same `Welcome` again and changes nothing, so a line in flight is untouched.
- **New nonce from a greeted player** (the client restarted its join): the host cancels that player's line (announced as `Cancelled`), forgets their cast ids, issues a new session id, and sends `Welcome` and the world snapshot again. Packets with the old session id are dropped from then on.
- **Leave and rejoin, or a seat given to someone else.** The host removes the member, which clears their session binding. Until the newcomer's `Hello` is accepted their packets are `NotHelloFirst`; after it, anything carrying an older session id is `StaleSession`.

## Freshness rules

- **Cast ids.** A client numbers its casts 1, 2, 3... within a session (the count restarts on a new `Welcome`). A `CastRequest` whose id is not above the highest the host has seen from that player this session is a replay or duplicate: the host replies `ActionRejected(Duplicate)` and changes nothing. A refused cast still uses up its id.
- **Hook, reel and cancel name a cast.** `HookSet`, `ReelInput` and `CancelCast` carry the cast id. If it is not the player's current cast, or that line is no longer out, the host ignores it: `ActionRejected(Stale)` for hook and cancel, silence for the reel stream. An old cast is never applied to a new line, even when two sessions reuse the same id.
- **LineUpdate seq.** The host numbers every `LineUpdate` it makes for a player (reliable and unreliable alike) with a counter that only rises while the host runs, including across that player's rejoin. A client drops an update whose seq is not above the last it applied for that player, so a late unreliable update can't undo a newer reliable one (a reeling update arriving after the catch left the line idle). A client clears the counters only when the host changes.
- **News and clues carry the cast id.** A client drops its own `FishingNews` or `BiteSignal` whose cast id is older than the newest cast the host has reported on its line.

Rules the host keeps:

- **A bite never names the fish.** `FishingNews` for a bite carries no fish id, so a modified client can't see what's on the line before hooking it. The id arrives with `Hooked`. Nor do `Missed`, `WrongHookset` or `TooEarly`, so a failed hook can't be used to learn the species. With bite clues on (the Steam lake) every event before `Caught` carries no id.
- **The fight is the host's.** Clients send only whether the reel is held (`ReelInput`, repeated 12/s while fighting). A reel input older than 0.5 s counts as released, so a client that stops sending doesn't keep reeling.
- **Bite window slack.** The host adds 0.25 s to the bite window for remote players (they see the bite late and their hook arrives late). With 150 ms and 300 ms round trips a bot reacting in 0.2 s still landed 40 of 40 fish in tests. A purely local game uses no slack.
- **Casts are measured from the host's copy of the player.** The client sends any queued position, reliably, just before a cast or chum throw.
- **Progression stays on the client.** The host doesn't know coins, bait stock or the bucket. A client spends bait when the host says `Hooked`, records the catch on `Caught`, and spends chum when the host's `SpotEventStarted` names it as the thrower.

Not wired yet: emotes, cosmetics, scouting, journal sharing, instruments and props (their client messages are decoded and rate-limited, and the host ignores them); the Steam transport for the host's own player.

# Not client messages

- **Kick and ban** are host-local actions against Steam IDs (`GameHost.Kick`); only the votes that lead to a kick are a client message. The ban list is stored in lobby metadata so it survives a host handoff (see "Host handoff").
- **Personal blocks and mutes** never leave the blocking player's machine.
- **Reports** open the player's Steam profile in the overlay; nothing goes to the host.
- **Lobby settings and tags** are written only by the lobby owner through Steam lobby metadata.
- **Catches, money and journal entries** come from the host's results and are saved by each client locally.
- **Chalk** (post-launch) will add `ChalkStroke` and `ChalkWipeOwnLayer`; not in v1.

# Host handoff

No new message type: a handoff is a new `Hello` to a different host. The code is `LakeSession.HandOff`, `GameClient.SetHost` and `TakeSnapshot`, `GameHost.Restore` (`core/Game/GameHost.Handoff.cs`) and `LobbyLifecycle.MigrateHost`.

## What happens

1. The lobby owner leaves. Steam makes another member the owner. `LobbyLifecycle` (with `MigrateHost` on) stays in the lobby, raises `MemberLeft` for the old owner and then `OwnerChanged(newOwner)`. The new owner has already rewritten the listing metadata (only an owner can): occupancy, and it adopts the visibility and no-spoilers flag the old owner wrote.
2. Every client calls `LakeSession.HandOff(newOwner, bans, lobbyMembers)` with the ban list read from `fg_bans` (`LobbyMetadata.DecodeBans`) and the current lobby member list.
3. **The new owner's session becomes the host.** Before anything is cleared it takes `GameClient.TakeSnapshot` of what it mirrored, builds a `GameHost` over the same Steam transport and an in-process loopback for its own seat (the same as a session that created the lobby), and calls `GameHost.Restore(snapshot, bans)`. Its `GameClient` object stays, with its events and subscribers; only its transport changes to the loopback, so `Client`, `Hosting` and every UI binding keep working.
4. **Every other session** calls `GameClient.SetHost(newOwner)` and sends `Hello` to it.

## What is restored, and what is not

| State | After the handoff |
|---|---|
| World clock, time of day, weather, after-rain end, season/tide/moon debug overrides | Restored from the new host's mirror, which is at most one network delay behind the old host. The after-rain window keeps its original end hour, so it does not start over. The next `WorldSync` is sent at once |
| Spot events (chum slicks, birds, schools) with their end hour and thrower | Restored. A client that already has an identical event ignores the replay, so nothing is doubled and the thrower is not charged chum again (`OwnChumThrown` fires only for a new event) |
| Bans | Loaded into the gate and `Bans` from the metadata value (`LoadBans`). A banned player's `Hello` gets `Kicked(banned)` and no `Welcome`, as before. A banned ID never gets a reservation |
| Players, seats, positions | Each known player gets a **reservation**: their seat (read from their `PlayerMoved` position through the bank for other players, from `Welcome` for the new host's own seat) and last position. They are not welcomed until they say `Hello`; when they do they get a new session id and the reserved seat and position (if the position is still legal). Until then their seat is held, so a newcomer cannot take it |
| Reservations nobody claims | Dropped after `GameHost.ReservationSeconds` (20 s) of host time; the seat is free again |
| Lines (cast, wait, bite, reel) | **Not restored.** Every cast in flight is cancelled. The new host starts every line `Idle` |
| Cast ids, `LineUpdate` seq | Restart: the new host's counters start at 1 and a session's cast ids start at 1 again |
| Catches, coins, bait, journal | Local to each client and unaffected. A catch recorded on `Caught` before the handoff stays recorded; the handoff never repeats or revokes it |
| Votes, rate limits, strikes | Start fresh |

Voyage legs, forecast and minigame turns (named in the issue) do not exist yet and are not part of the snapshot.

## What a client does at `SetHost`

- From this call on every packet from the old host is dropped, including one already in flight or delayed (`LineUpdate`, `FishingNews`, `Caught`, `WorldSync`, `PlayerLeft`, `Kicked`, even a `Welcome`): a client accepts packets only from its current `HostId`.
- It forgets the old host's state: the session id and `Welcomed`, the line `Seq` counters (so the new host's `Seq` 1 is accepted), cast ids, and the roster. The roster is rebuilt as the new host greets everyone (`RosterChanged` fires; `PlayerLeft` does not).
- It picks a new join nonce (`NewJoin`) and `Hello`s the new host; `Welcome` brings the new session id and the seat.
- Its own line, if one was out, is cancelled **once**: `OwnNews(Cancelled)` is raised at `SetHost` and the line becomes `Idle`. The new host's snapshot never repeats it. Other players' lines become `Idle` locally.
- `LakeSession` also restarts its join timeout, so a long-running session is not reported as "Host timed out" while it waits for the new host.
- A first `Hello` that reaches the new owner before it has become host is lost; `LakeSession` repeats `Hello` once a second until welcomed.

## What Lake must do

1. `LobbyLifecycle.MigrateHost = true`.
2. On `OwnerChanged(newOwner)`: `session.HandOff(newOwner, LobbyMetadata.DecodeBans(platform.GetData(lobbyId, LobbyMetadata.Bans)), lobby.Members)`. When the local player is the new owner, also wire the host-only code the first host wires (kick, `BansChanged` to `fg_bans`, `AddMember` and `RemoveMember` on member events).
3. Keep `HostLeft` for a lobby that is gone: it now fires only when no member owns the lobby.
