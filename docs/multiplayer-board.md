# Multiplayer fishing team board

Target a 30-minute session that two friends choose to keep playing. Start from the same shared revision containing the lake scene. This board records local implementation status, not a live Steam sign-off.

## Claim work

Pick one ready card, put your name and branch beside its ID in the team tracker, and link your pull request there. Use one branch per card. Keep the board itself under the integration owner's control to avoid simultaneous edits. With two people, split A/B/F and C/D/E. With more, give each lane one owner.

| Lane | First card | Owns | Integrate through |
| --- | --- | --- | --- |
| A · Steam | A1 | scripts/Net/LakeLobby.cs and transport tests | Lobby membership and connection status |
| B · Host rules | B1 | core/Net/LakeHost.cs and LakeHostTests.cs | Versioned input and result contracts |
| C · Investigation | C1 | core/Fish, data/fish and clue tests | Existing FishingSession events |
| D · Presentation | D1 | scripts/Slice/LakeView.cs and scenes/lake/ | Angler and LakeFrame snapshots |
| E · Journal | E1 | core/Journal and journal tests | Fixtures until B2 lands |
| F · Test and release | F1 | docs/playtests and build automation | Same build on both machines |
| Integration lead | I1 | scripts/Slice/Lake.cs, scenes/slice/lake.tscn, project settings and this board | Wire reviewed components one at a time |

Only B changes message layouts. Review a sample payload with A, D and E before changing it. Keep all packets within ProtocolLimits.MaxMessageBytes. Each lane adds its own tests in a separate file. Do not edit the entry scene from a feature branch. Work against fixtures if a dependency is still pending.

## Ready now, in parallel

- [ ] **A1 · Steam lifecycle** — Extract membership, host/join, peer admission, timeouts and leave into a separate adapter. Test invalid ID, missing friend, connection failure, host departure and rejoin. Return a readable reason, clear stale peers and allow retry. Keep the diagnostic spike independent.
- [ ] **B1 · Session identity** — Bind requests to the current lobby and cast, reject stale and duplicate actions, add build and gameplay content matching and explicit rejection feedback. Replace movement's temporary X-as-direction convention with a dedicated input. Test delayed packets, mismatch, replay and guest replacement.
- [ ] **C1 · Five clue profiles** — Pick five lake species that overlap in one season. Author overlapping wait ranges and tug categories independent of maximum length. Validate defaults for every other fish and test that more than one species can share a clue. Preserve solo timings unless enabled.
- [ ] **D1 · Readable fishing** — Build a lake view against fixed idle, casting, bite, reeling and failure frames. Animate both lines, show a visible tug and offer a non-audio cue. Check both seats at 1280×720 and 1920×1080. Keep input focus out of the view.
- [ ] **E1 · Personal field notes** — Define a versioned local observation record and editable hypotheses. Test round-trip saving and duplicate catch IDs using fixtures. Record effort, misses and catches separately. No raw odds or automatic hypothesis confirmation.
- [ ] **F1 · Live Steam gate** — Run the two-PC checklist below. Record revision, Windows builds, latency symptoms, pass/fail and reproduction steps. Keep Steam IDs and private chat out of reports. Separate technical completion from voluntary play time.
- [ ] **I1 · Reproducible baseline** — Share a reviewed baseline with collaborators, verify a clean checkout, run the full suite, launch both lake modes, then check the original solo and Steam spike scenes. Leave native DLLs and build outputs untracked.

## Follow-up cards

- [ ] **B2 · Observation event** (B1 + E1) — Publish a unique completed-cast ID, outcome, bait, cast-time conditions, landing feature, elapsed wait and tug. Include species and size only on success. Verify exactly one record per cast, including cancelled lines.
- [ ] **D2 · Scout the water** (D1 + B2) — Display current weather, recent transition, time, moon, tide and spot. Compare with saved notes. Keep hidden fish preferences out of scouting.
- [ ] **E2 · View-only journal** (E1 + B2) — Offer, accept, revoke and close a temporary read-only view. Closing, leaving or blocking clears it. Verify the recipient's local journal never changes.
- [ ] **C2 · Weather transition experiment** (C1) — Add a short rain-to-clear opportunity with an environmental hint. Measure how many opportunities occur in 30 minutes. Keep ordinary catches available.
- [ ] **B3 · Shared current** (B2 + C2) — A herald catch starts a timed lake event for everyone. One trigger, one shared expiry, no minimum party size. Verify late join and simultaneous triggers. D renders the event separately.
- [ ] **A2 · Safety before public testing** (A1 + B1) — Enforce host removal and lobby bans, visible player list, Steam profile reporting, local permanent blocks and chat filtering. Verify both seats and reconnects. Keep testing friends-only until reviewed.
- [ ] **A3 · Host handoff** (A2 + B2) — Restore mirrored world, players and bans after ownership changes. Cancel active casts, preserve completed catches and reject events from the prior owner.
- [ ] **F2 · Closed playtest** (F1 + A2 + A3 + D2 + E2) — Verify no known unresolved griefing issue, one complete seasonal roster and voluntary return for a second session.

## Baseline and two-PC checklist

Build with Godot 4.8 .NET, .NET 10 and the matching Steam native library from [the Steam setup](steam-spike.md). From the project root run `dotnet build fishing-game.sln` and `dotnet test fishing-game.sln --no-build`. Open `scenes/slice/lake.tscn` and run current scene (F6). Normal project launch still opens the solo scene.

- [x] Local loopback test exercises two rods, chat, replicated frames and five confirmed catches per seat.
- [x] Local headless startup loads the roster with `-- --lake-smoke` and initializes Steam in normal mode.
- [ ] Use separate PCs and Steam accounts that are friends. Host selects **Host friends**, then **Copy ID**. Guest pastes the ID and selects **Join**.
- [ ] Verify both names, A/D movement within each bank lane, chat both ways and no casting while typing.
- [ ] Use 1/2 for bait. Hold Space to charge and release to cast. Tap Space at a tug, hold while resting and release during pulls. Esc cancels. Verify simultaneous casts and five catches each with matching species, sizes and counts.
- [ ] Verify five distinct catchable species in a controlled roster test. Five catches each does not prove species coverage.
- [ ] Leave as guest, rejoin, then leave as host. Current prototype should return the guest to lobby controls. Migration belongs to A3.
- [ ] Repeat with roles reversed. Observe whether friends voluntarily continue for 30 minutes and compare clues without prompting.

## Merge gate

Integration lead wires A1 and D1 separately. Re-run the suite and two-seat smoke after each merge. Retest live Steam after transport or protocol changes. A card closes only with test evidence or a recorded manual result. Defer stamina, multiple hookset buttons, multi-step live bait chains and competitive discovery rankings until the basic loop is evaluated.
