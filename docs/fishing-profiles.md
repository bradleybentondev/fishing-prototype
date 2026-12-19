# Fishing profiles

Species may add a top-level `profile` object in their JSON definition. All existing definitions can omit it. A timed hook with a manual fight remains the default.

| Behavior | Example profile | Bite input | After hooking |
| --- | --- | --- | --- |
| Simple | `{"tension":false}` | Space | Automatic reel |
| Choice only | `{"tug":"light","hookset":"gentle","tension":false}` | Space for Gentle | Automatic reel |
| Fight only | `{}` | Space | Manage tension |
| Both | `{"tug":"strong","hookset":"firm","tension":true}` | Shift+Space for Firm | Manage tension |

Every profile needs a hook during the bite window. For choice fish, press Space for Gentle or hold Shift when pressing Space for Firm. Light accepts Gentle, Strong accepts Firm, and Heavy can be authored with either answer. The cue shows the tug and controls without revealing the answer. A wrong choice or expired bite ends the attempt. Timed hooks ignore the Shift modifier in the UI.

## Hookset clues (#24)

Light and Strong are the introductory clues: their answer is a public rule, and a wrong set says so ("Light tugs want a Gentle set"). The heaviest tug is shown to players as **Ferocious**. The wire value and the JSON spelling stay `Heavy`/`heavy`, so older data and the BiteSignal decoder are unchanged. Each ferocious species keeps its own answer, and players discover it by catching one: the journal then shows "Ferocious tug: set the hook Firm." under that fish. A wrong set on a ferocious fish points at the journal and never names the answer.

| Outcome | Host | What the player reads |
| --- | --- | --- |
| Correct set | `Hooked`, then a fight or the automatic reel | "Hooked!..." |
| Wrong set | `WrongHookset` news, no fish id | "Wrong hookset..." plus the Light/Strong rule or the journal hint |
| Bite expired | `Missed` news, no fish id | "Too slow. It let go before you set the hook." |
| Hook arrives after the bite expired | `ActionRejected(HookSet, TooLate)` once | "Too late. The bite was over before your hook reached the host." |
| Repeat hook after the line ended | `ActionRejected(HookSet, Stale)` | Nothing, so the first message stays up |
| Repeat hook while hooked | Ignored | Nothing |
| Cancel | `Cancelled` | "Reeled in." |

No news names the species before `Caught` in the Steam lake, and an expired bite, wrong set or spooked wait never names it in any mode. Ferocious fish with opposite answers send byte-identical bite clues.

Shipped ferocious examples: muskellunge (autumn lake, Firm, fight, waits 5–8.5 s) and lake sturgeon (spring river, Gentle, fight, waits 5.5–9 s). Both share the same cue flags, so only the species decides the answer.

`dotnet test tests/FishingGame.Core.Tests --filter FullyQualifiedName~HooksetTests` runs every profile combination for the host's seat and a guest at 0 and 200 ms RTT, with duplicate hook and cancel input.

An automatic reel takes 0.65 seconds. It ignores reel input, can be cancelled and awards one catch at completion. During a manual fight hold Space while the fish rests, release before it thrashes, and resume when it settles. Too much tension snaps the line and losing all progress lets the fish escape.

An explicit tug overrides the size fallback. Choice requires an explicit tug. The JSON spelling for the heaviest tug is `heavy`.

When bite clues are on (the Steam lake), the wait before a bite is also a clue. `waitSeconds` sets it, for example `{"tug":"strong","waitSeconds":{"min":4,"max":7.5}}`. Without it the wait comes from a band of the tuning window picked by the tug. An authored range must span at least 1 second and stay within 60, and it should overlap another fish with the same cue so the delay narrows the guess without naming the species. Solo fishing ignores it.

## Shipped examples

Five lake fish that all bite in spring carry authored profiles, one per combination (#5). The host can press F3 in the lake to switch to spring.

| Fish | Profile | Tug | Wait (s) |
| --- | --- | --- | ---: |
| Yellow perch | Simple | light | 2.5–5.5 |
| Walleye | Choice only (Gentle) | light | 4–8 |
| Largemouth bass | Both (Firm) | strong | 2.5–6 |
| Northern pike | Fight only | strong | 4–7.5 |
| Lake trout | Fight only | strong | 5.5–9 |

The bite cue shows the tug and whether a choice and a fight follow, so a true lookalike shares all three. Pike and lake trout do, with overlapping waits. Perch and walleye share a light tug and overlapping waits, but walleye's choice prompt sets it apart. More overlap needs more fish per combination.

## Adjusting bite windows

Edit [data/bite-windows.json](../data/bite-windows.json) on the host and restart the scene. All values are in seconds. No rebuild is needed when launching the source project. The host decides the deadline for everyone.

| Key | Default | Applies to |
| --- | ---: | --- |
| timedSeconds | 0.9 | Simple and fight-only fish |
| choiceSeconds | 1.5 | Gentle or Firm choice, with or without tension |
| guestExtraSeconds | 0.25 | Added once to either window for remote players |

For example, changing only choiceSeconds to 1.8 gives the host 1.8 seconds and guests 2.05 seconds. These are reaction windows after a bite. They do not change the wait for a bite or the duration of the fight. Both base times must be positive. The guest bonus can be zero. Missing keys use defaults. An invalid file logs a warning and uses defaults for all three values.

## Integration and ownership

- Dev B owns profile validation, FishingSession transitions, the response controls and fixtures in #19. Coordinate species data and timing with #5, hookset feedback with #24 and tension tuning with #25.
- Dev A owns session identity and wire coordination in #4. Use the shared binary codecs. Protocol 3 preserves the session and cast IDs and appends one choice byte to HookSet (0 timed, 1 Gentle, 2 Firm) and one flags byte to BiteSignal (bit 0 choice required, bit 1 tension enabled). AutoReeling is appended to FishingState. Protocol 4 (#24) appends `WrongHookset` (11) to FishingEventKind and `TooLate` (8) to RejectCode; no payloads change. The host verifies the choice against its pending fish. The accepted answer stays out of BiteSignal. Both PCs need matching builds and profiles.
- Use `dotnet test tests/FishingGame.Core.Tests --filter FullyQualifiedName~FishingProfileTests` for the four in-memory fixtures. They do not change the live roster. For a manual trial, use the shipped examples above in a spring lake.

## Local catch rolls (#26)

GameHost runs each line, including solo play. FishingSession asks ICatchRoller for a fish and delay each time a wait starts. LocalCatchRoller shares the host random stream with the fight and draws size only after the correct hookset. The session owns spook penalties, empty waits and the #19 profile transitions.

The roll stays on the host. Keep weights, eligibility rules, pending species and the correct hook choice out of public bite messages. Players can still inspect local files and code, so these rules are not secret from someone with the game installed.
