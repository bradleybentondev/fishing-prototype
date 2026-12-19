# F1 live Steam gate: report template

Copy this file to `docs/playtests/f1-YYYY-MM-DD.md`, fill it in during the run, and link it on [#8](https://github.com/bradleybentondev/fishing-prototype/issues/8). The steps are the two-PC checklist in #8 and [the team board](../multiplayer-board.md).

**Keep out of the report:** Steam IDs, lobby IDs, account names and chat text. Write "host" and "guest", and describe chat as "sent / received".

## Setup

| | PC A | PC B |
|---|---|---|
| Revision (`git log --oneline -1`) | | |
| Windows version | | |
| Godot build (title bar) | | |
| `dotnet test fishing-game.sln` result | | |
| Network (home wifi, wired, mobile hotspot…) | | |

Both PCs must show the same revision. The lake lobby tag is `lake-3`; older builds cannot join.

## Run 1: PC A hosts

Start with **Host friends → Copy ID** on the host and **Join** on the guest. The host presses **F3** once so both status lines read `Spring (debug)`; spring is when five lake species bite.

| Check | Pass / fail | Notes |
|---|---|---|
| Guest joins on the first try | | Time from Join to both rods showing: |
| Both names show; A/D walking stays in each bank lane | | |
| Chat works both ways; typing never casts or hooks | | |
| Simultaneous casts work | | |
| Five catches each; species, sizes and counts match on both PCs | | |
| Ping shown in the status line | | ms, relay yes/no: |
| Guest hook timing and snaps feel the same as the host's | | |
| Tug and wait clues: can you narrow the fish before it shows? | | |
| Guest leaves and rejoins | | |
| Host leaves mid-cast: the guest takes over the lake, its own cast is cancelled once, and its earlier catches stay | | |

## Run 2: PC B hosts

| Check | Pass / fail | Notes |
|---|---|---|
| Guest joins on the first try | | |
| Five catches each, matching on both PCs | | |
| Ping shown in the status line | | ms, relay yes/no: |
| Guest leaves and rejoins; host leaves mid-cast and the guest takes over | | |

## Net and safety checks (#3, #4, #15, #16)

Run these once, in either role. Each row names the issue it signs off; close that issue with this report linked once its rows pass.

| Check | Issue | Pass / fail | Notes |
|---|---|---|---|
| Join with a mistyped ID: a readable "Lobby not found" or "Connection failed", then a correct Join works | #3 | | |
| Join a friends-only lake from an account that isn't the host's friend: a readable refusal | #3 | | |
| Guest quits the game outright (no Leave), restarts and rejoins: no stale rod or name left behind | #3 | | |
| Guest rejoins mid-cast after a drop: the old cast never lands on the new line | #4 | | |
| A catch made right before a leave counts once, on both PCs | #4 | | |
| Host kicks the guest: the guest sees why and can rejoin | #15 | | |
| Host bans the guest: the guest can't rejoin that lake (bans live on the lobby, so a new lake starts clean) | #15 | | |
| Mute hides the other player's chat; Report opens their Steam profile | #15 | | |
| **Block persistence:** run twice, once with the host blocking and once with a guest blocking. The target sends a chat message; block them and check their name and chat are hidden. Fully quit and relaunch the blocking client, reconnect to the same group, and have the target send a new message. Pass when the name and the new chat stay hidden in both runs without blocking again | #15 | | |
| Public is greyed out in the host options | #15 | | |
| **Vote kick:** with three players, one guest votes to kick the other guest; the target stays connected and can still act. The host then votes against the same target within 2 minutes; the target is removed. Pass when both outcomes are seen in that order. Without three players, mark Pending | #15 | | |
| After a host handoff: the player list, names and any bans carry over, and the new host can keep fishing and press F3 | #16 | | |
| **Ban persistence after handoff:** with three Steam accounts in one lobby, the original host bans the third account and its first rejoin is rejected. The original host leaves and the remaining guest becomes host. The banned account tries to rejoin the same lobby. Pass when the new host is confirmed and the rejoin is rejected. Without a third account, mark Pending | #16 | | |

## Species coverage

Five catches each does not prove every species can be caught. List the distinct species landed across both runs in spring (perch, walleye, largemouth bass, northern pike, lake trout):

## Problems

For each: what happened, which PC and role, the revision, and the steps to reproduce.

## Play time

Kept separate from the technical result. After the checks, did you keep fishing without being asked? For how long?
