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

Both PCs must show the same revision. The lake lobby tag is `lake-2`; older builds cannot join.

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
| Host leaves: guest returns to the lobby buttons | | |

## Run 2: PC B hosts

| Check | Pass / fail | Notes |
|---|---|---|
| Guest joins on the first try | | |
| Five catches each, matching on both PCs | | |
| Ping shown in the status line | | ms, relay yes/no: |
| Guest leaves and rejoins; host leaves | | |

## Species coverage

Five catches each does not prove every species can be caught. List the distinct species landed across both runs in spring (perch, walleye, largemouth bass, northern pike, lake trout):

## Problems

For each: what happened, which PC and role, the revision, and the steps to reproduce.

## Play time

Kept separate from the technical result. After the checks, did you keep fishing without being asked? For how long?
