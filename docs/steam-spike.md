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
