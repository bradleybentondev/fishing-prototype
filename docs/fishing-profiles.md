# Fishing profiles

Species may add a top-level `profile` object in their JSON definition. All existing definitions can omit it. A timed hook with a manual fight remains the default.

| Behavior | Example profile | Bite input | After hooking |
| --- | --- | --- | --- |
| Simple | `{"tension":false}` | Space | Automatic reel |
| Choice only | `{"tug":"light","hookset":"gentle","tension":false}` | Space for Gentle | Automatic reel |
| Fight only | `{}` | Space | Manage tension |
| Both | `{"tug":"strong","hookset":"firm","tension":true}` | Shift+Space for Firm | Manage tension |

Every profile needs a hook during the bite window. For choice fish, press Space for Gentle or hold Shift when pressing Space for Firm. Light accepts Gentle, Strong accepts Firm, and Heavy can be authored with either answer. The cue shows the tug and controls without revealing the answer. A wrong choice or expired bite ends the attempt. Timed hooks ignore the Shift modifier in the UI.

An automatic reel takes 0.65 seconds. It ignores reel input, can be cancelled and awards one catch at completion. During a manual fight hold Space while the fish rests, release before it thrashes, and resume when it settles. Too much tension snaps the line and losing all progress lets the fish escape.

An explicit tug overrides the size fallback. When bite clues are enabled it also selects the current overlapping delay range. Choice requires an explicit tug. The JSON spelling for the heaviest tug is `heavy`.

## Integration and ownership

- Dev B owns profile validation, FishingSession transitions, the response controls and fixtures in #19. Coordinate species data and timing with #5, hookset feedback with #24 and tension tuning with #25.
- Dev A owns session identity and wire coordination in #4. Use the shared binary codecs. Protocol 2 appends one choice byte to HookSet (0 timed, 1 Gentle, 2 Firm) and one flags byte to BiteSignal (bit 0 choice required, bit 1 tension enabled). AutoReeling is appended to FishingState. The host verifies the choice against its pending fish. The accepted answer stays out of BiteSignal. Both PCs need matching builds and profiles.
- Use `dotnet test tests/FishingGame.Core.Tests --filter FullyQualifiedName~FishingProfileTests` for the four in-memory fixtures. They do not change the live roster. For a manual trial, add one example profile to a test species on both PCs and restart the scene.
