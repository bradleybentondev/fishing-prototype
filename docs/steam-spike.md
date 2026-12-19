# Steam SDK spike

**Goal:** decide the Steam layer before any other netcode. This spike tests **Steamworks.NET 2024.8.0** from C#.
If every check passes with the glue in `scripts/Net/`, keep it. Try GodotSteam's C# route only if something here fails.

## What it checks

| Check | Pass means |
|---|---|
| Steam init | C# starts the Steam API on app 480 (Spacewar) |
| Create lobby | A public lobby exists, tagged `fg_game=fishgame_v1`, with a test ban in `fg_bans` |
| Find lobby | The lobby search filtered on our game key finds it, and nothing without the key gets through |
| Join lobby | The second account enters the lobby |
| P2P to host | The host's `HostMessageGate` accepts a real `Hello` sent over Steam P2P |
| P2P from host | The client receives the host's echo of its chat message |
| Host handoff | When the host leaves, Steam makes the other player the owner and the ban list is still in metadata |

**Send garbage** also checks the anti-grief path: the host should log 9 drops, then "Would kick".

## You need

- **Two PCs, each signed in to Steam with a different account.** Steam allows one signed-in account per machine.
  A second PC, a laptop or a VM all work. Neither account needs to own anything: app 480 is free for testing.
- The .NET 10 SDK and Godot 4.8 (.NET build) on both.
- `steam_api64.dll` in the project folder on both. It is gitignored, so download it once per PC (PowerShell, from the project folder):

```powershell
Invoke-WebRequest -Uri "https://raw.githubusercontent.com/rlabrecque/Steamworks.NET/2024.8.0/com.rlabrecque.steamworks.net/Plugins/steam_api64.dll" -OutFile steam_api64.dll
```

  This copy matches Steamworks.NET 2024.8.0. The same file is also in the Steamworks SDK under `redistributable_bin/win64/`.

## Run it

1. On both PCs: pull the branch, open the project in Godot, and press **Build** once.
2. Open `scenes/spike/steam_spike.tscn` and press **Run Current Scene** (F6). The first line should be `PASS Steam init`.
3. PC A: **Host lobby**.
4. PC B: **Find lobbies**. A new lobby can take a few seconds to show up, so press it again if nothing is listed. Then press **Join first**.
5. PC B: **Send ping** a couple of times, then **Send garbage** once.
6. PC A: **Leave lobby**. PC B should log `HANDOFF` and `PASS Host handoff`.
7. **Summary** on each PC. Paste both logs back into the chat.

## If it fails

| Symptom | Likely cause |
|---|---|
| `Steam native library not found` | `steam_api64.dll` isn't in the project folder |
| `k_ESteamAPIInitResult_NoSteamClient` | Steam isn't running, or isn't signed in |
| `VersionMismatch` | The DLL doesn't match Steamworks.NET 2024.8.0; use the link above |
| Find shows nothing | Wait 5 to 10 s and search again; check both PCs run the same build |
| Join works but no P2P | Both PCs show the session request; a firewall can block it, but Steam falls back to its relay |

## Notes

- `steam_appid.txt` (480) is for development only. Never ship it in a release build.
- Every lobby carries `fg_game=fishgame_v1`, so other developers' Spacewar lobbies never show up in our browser.

## 12-player live Steam checklist

The automated tests simulate 12 clients on a loopback network with 50 and 100 ms one-way delay (`TwelvePlayerTests`). They cannot say how Steam relays behave, so run these by hand and record each result **separately**: pass or fail, the revision, Windows builds, and the numbers where asked. Keep Steam IDs and private chat out of reports.

Setup: one host and up to 11 guests (friends, or several PCs with different Steam accounts). Everyone runs the same revision. Host picks **Friends only**; guests find the lake with **Refresh** in the friends' list, or paste the ID. Host uses **Private (ID only)** once to check it never appears in anyone's list. **Public** must stay greyed out.

| Check | How | Record |
|---|---|---|
| Seats and lanes | Everyone joins; each person finds their lane with A/D | Seat numbers distinct, host in lane 1, nobody can walk into a neighbour's lane |
| Browser | Guests press Refresh | Row shows name, region, `n/12`, and `no spoilers` when the host ticked it; the count changes after joins and leaves (refresh again) |
| Late joins | A new guest joins while 5 or more lines are out | Newcomer sees every angler, line and float straight away; no one else flickers |
| Disconnects | Close the game of one guest mid-cast, then another; a third guest joins | Bodies and lines vanish within a few seconds, the freed lane is reused, nobody else is disturbed |
| Room full | With 12 in, a 13th tries to join | Steam refuses, or the host replies `Lake is full`; the 13th gets a readable message |
| Throughput | Everyone casts at once for 5 minutes | Host upload and download in the Windows Resource Monitor (KB/s); the test model predicts about 60 KB/s from the host at 12 players |
| Responsiveness | Everyone hooks the moment a tug shows | Missed hooks per player over 5 minutes (a few are normal); any player who always misses; their ping if known |
| Chat | Everyone sends one line | All 12 lines arrive in the same order for everyone |
| Host leaves | Host quits with 12 in | Guests return to the lobby controls with `Host left` (migration is a separate card) |

Spot checks at the lake: all 12 anglers fit on screen at 1280x720 and 1920x1080, names are readable, the player list shows each name and catch count.
