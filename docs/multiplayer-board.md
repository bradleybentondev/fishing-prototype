# Multiplayer fishing team board

Target a 30-minute session that two friends choose to keep playing. Use [GitHub issues](https://github.com/bradleybentondev/fishing-prototype/issues) for assignments and current status. The checklists below describe scope. Live Steam sign-off belongs to [#8](https://github.com/bradleybentondev/fishing-prototype/issues/8).

The solo slice and Steam lake both run GameHost and GameClient. LakeSession connects the local seat over loopback and the guest via Steam. Extend the shared binary MessageCodec and ServerCodec. Keep both PCs on the same revision and use the lake-2 lobby tag.

## Claim work

Pick one ready card, put your name and branch beside its ID in the team tracker, and link your pull request there. Use one branch per card. Keep the board itself under the integration owner's control to avoid simultaneous edits. With two people, split A/B/F and C/D/E. With more, give each lane one owner.

| Lane | First card | Owns | Integrate through |
| --- | --- | --- | --- |
| A · Steam | A1 | scripts/Net/LakeLobby.cs and transport tests | Lobby membership and connection status |
| B · Host rules | B1 | core/Game/GameHost.cs, GameClient.cs, LakeSession.cs and corresponding tests | Versioned input and result contracts |
| C · Investigation | C1 | core/Fish, data/fish and clue tests | Existing FishingSession events |
| D · Presentation | D1 | scripts/Slice/LakeView.cs and scenes/lake/ | LineView, RemotePlayer and BiteSignal |
| E · Journal | E1 | core/Journal and journal tests | Fixtures until B2 lands |
| F · Test and release | F1 | docs/playtests and build automation | Same build on both machines |
| Integration lead | I1 | scripts/Slice/Lake.cs, scenes/slice/lake.tscn, project settings and this board | Wire reviewed components one at a time |

Only B changes message layouts. Review a sample payload with A, D and E before changing it. Keep all packets within ProtocolLimits.MaxMessageBytes. Each lane adds its own tests in a separate file. Do not edit the entry scene from a feature branch. Work against fixtures if a dependency is still pending.

## Ready now, in parallel

- [ ] [**A1 · Steam lifecycle**](https://github.com/bradleybentondev/fishing-prototype/issues/3) — Extract membership, host/join, peer admission, timeouts and leave into a separate adapter. Test invalid ID, missing friend, connection failure, host departure and rejoin. Return a readable reason, clear stale peers and allow retry. Keep the diagnostic spike independent.
- [ ] [**B1 · Session identity**](https://github.com/bradleybentondev/fishing-prototype/issues/4) — Bind requests to the current lobby and cast, reject stale and duplicate actions, add build and gameplay content matching and explicit rejection feedback. Keep absolute MoveState positions and host bank validation. Test delayed packets, mismatch, replay and guest replacement.
- [ ] [**C1 · Five clue profiles**](https://github.com/bradleybentondev/fishing-prototype/issues/5) — Pick five lake species that overlap in one season. Author overlapping wait ranges and tug categories independent of maximum length. Validate defaults for every other fish and test that more than one species can share a clue. Preserve solo timings unless enabled.
- [ ] [**D1 · Readable fishing**](https://github.com/bradleybentondev/fishing-prototype/issues/6) — Build a lake view against fixed idle, casting, bite, reeling and failure frames. Animate both lines, show a visible tug and offer a non-audio cue. Check both seats at 1280×720 and 1920×1080. Keep input focus out of the view.
- [ ] [**E1 · Personal field notes**](https://github.com/bradleybentondev/fishing-prototype/issues/7) — Define a versioned local observation record and editable hypotheses. Test round-trip saving and duplicate catch IDs using fixtures. Record effort, misses and catches separately. No raw odds or automatic hypothesis confirmation.
- [ ] [**F1 · Live Steam gate**](https://github.com/bradleybentondev/fishing-prototype/issues/8) — Run the two-PC checklist below. Record revision, Windows builds, latency symptoms, pass/fail and reproduction steps. Keep Steam IDs and private chat out of reports. Separate technical completion from voluntary play time.
- [ ] [**I1 · Reproducible baseline**](https://github.com/bradleybentondev/fishing-prototype/issues/9) — Share a reviewed baseline with collaborators, verify a clean checkout, run the full suite, launch both lake modes, then check the original solo and Steam spike scenes. Leave native DLLs and build outputs untracked.

## Follow-up cards

- [ ] [**B2 · Observation event**](https://github.com/bradleybentondev/fishing-prototype/issues/10) (B1 + E1) — Publish a unique completed-cast ID, outcome, bait, cast-time conditions, landing feature, elapsed wait and tug. Include species and size only on success. Verify exactly one record per cast, including cancelled lines.
- [ ] [**D2 · Scout the water**](https://github.com/bradleybentondev/fishing-prototype/issues/11) (D1 + B2) — Display current weather, recent transition, time, moon, tide and spot. Compare with saved notes. Keep hidden fish preferences out of scouting.
- [ ] [**E2 · View-only journal**](https://github.com/bradleybentondev/fishing-prototype/issues/12) (E1 + B2) — Offer, accept, revoke and close a temporary read-only view. Closing, leaving or blocking clears it. Verify the recipient's local journal never changes.
- [ ] [**C2 · Weather transition experiment**](https://github.com/bradleybentondev/fishing-prototype/issues/13) (C1) — Add a short rain-to-clear opportunity with an environmental hint. Measure how many opportunities occur in 30 minutes. Keep ordinary catches available.
- [ ] [**B3 · Shared current**](https://github.com/bradleybentondev/fishing-prototype/issues/14) (B2 + C2) — A herald catch starts a timed lake event for everyone. One trigger, one shared expiry, no minimum party size. Verify late join and simultaneous triggers. D renders the event separately.
- [ ] [**A2 · Safety before public testing**](https://github.com/bradleybentondev/fishing-prototype/issues/15) (A1 + B1) — Enforce host removal and lobby bans, visible player list, Steam profile reporting, local permanent blocks and chat filtering. Verify both seats and reconnects. Keep testing friends-only until reviewed.
- [ ] [**A3 · Host handoff**](https://github.com/bradleybentondev/fishing-prototype/issues/16) (A2 + B2) — Restore mirrored world, players and bans after ownership changes. Cancel active casts, preserve completed catches and reject events from the prior owner.
- [ ] [**F2 · Closed playtest**](https://github.com/bradleybentondev/fishing-prototype/issues/17) (F1 + A2 + A3 + D2 + E2) — Verify no known unresolved griefing issue, one complete seasonal roster and voluntary return for a second session.

## Baseline and two-PC checklist

Build with Godot 4.8 .NET, .NET 10 and the matching Steam native library from [the Steam setup](steam-spike.md). From the project root run `dotnet build fishing-game.sln` and `dotnet test fishing-game.sln --no-build`. Open `scenes/slice/lake.tscn` and run current scene (F6). Normal project launch still opens the solo scene.

- [x] Local loopback test exercises two rods, chat, binary host messages and five confirmed catches per seat.
- [x] The headless lake smoke drives both seats to a catch with `godot --headless --fixed-fps 60 --path . res://scenes/slice/lake.tscn -- --lake-smoke`. Normal lake startup initializes Steam separately.
- [ ] Use separate PCs and Steam accounts that are friends. Host selects **Host friends**, then **Copy ID**. Guest pastes the ID and selects **Join**.
- [ ] Verify both names, A/D movement within each bank lane, chat both ways and no casting while typing.
- [ ] Use 1/2 for bait. Hold Space to charge and release to cast. Tap Space at a tug, hold while resting and release during pulls. Esc cancels. Verify simultaneous casts and five catches each with matching species, sizes and counts.
- [ ] Verify five distinct catchable species in a controlled roster test. Five catches each does not prove species coverage.
- [ ] Leave as guest, rejoin, then leave as host. Current prototype should return the guest to lobby controls. Migration belongs to A3.
- [ ] Repeat with roles reversed. Observe whether friends voluntarily continue for 30 minutes and compare clues without prompting.

## Merge gate

Integration lead wires A1 and D1 separately. Re-run the suite and two-seat smoke after each merge. Retest live Steam after transport or protocol changes. A card closes only with test evidence or a recorded manual result. Defer stamina, multiple hookset buttons, multi-step live bait chains and competitive discovery rankings until the basic loop is evaluated.
