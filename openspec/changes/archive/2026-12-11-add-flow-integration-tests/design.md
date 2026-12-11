# Design

## Context

The Play Mode test assembly (`Assets/Tests/PlayMode/`, asmdef `AmazingTrack.Tests.PlayMode`) already contains the seeded session infrastructure: `GameSessionDriver` (loads GameScene, forces a seed, drives the real menu flow, captures error logs, exposes the live ECS world and `SharedData`) and `GameplayBot` (per-frame autopilot deciding from track/crystal state, input only via `TapEventComponent`/`JumpEventComponent`). The existing tests cover a survival run and performance metrics; the game-flow areas (menu/modes, pause, death/results) and the pooled-view lifecycle are untested. See proposal.md for motivation and specs/mechanics-tests/spec.md (delta) for the behavioral contracts.

Production systems involved (read-only for the tests):
- `GameFlowSystem` — session state machine; consumes `SelectModeEventComponent`, `PlayEventComponent`, `PauseToggleEventComponent`, `GoMenuEventComponent`, `PlayAgainEventComponent`; taps are deleted while Paused/Menu/Falling/GameOver; `BeginFall` saves the per-mode high score to PlayerPrefs.
- `UiSyncSystem` — switches screens by state, fills results texts, tints mode buttons.
- `SharedData` — hosts `ObjectPool<BlockView>` / `ObjectPool<GameObject>` (regular and golden crystals); `ObjectPool.CountAll` grows only on real `Instantiate`.

## Goals / Non-Goals

**Goals:**
- Cover the four specified areas with Play Mode tests that exercise the real flow (real buttons → ECS events → systems), matching the existing tests' philosophy: official input channels only, seeded determinism, no production code changes.
- Keep the shared driver the single place for flow mechanics; tests stay declarative (arrange → act through buttons/events → assert state).
- Make assertions robust on a seeded run: no dependence on exact crystal spawn positions, only on structural invariants (part counts, monotonic order, pool counters, state transitions).

**Non-Goals:**
- Edit Mode unit tests, production code changes, or new test seams in game systems (the existing world/shared-data seam suffices).
- Real keyboard ESC simulation (InputTestFixture): pause is exercised through the HUD button, which emits the same `PauseToggleEventComponent`; ESC path is platform-dependent and adds Input System package wiring to the test asmdef for little gain.
- Android-back-gesture behavior (`#if UNITY_ANDROID` paths) and camera framing assertions (visual, already specified elsewhere).
- New capability specs — this change extends `mechanics-tests` only.

## Decisions

### D1. One composite test file, one shared driver extension
A single file `GameFlowTests.cs` in `Assets/Tests/PlayMode/`, namespace `AmazingTrack.Tests.PlayMode`: six composite tests, two per flow area — `Menu_ModeSelectionFlow` / `Menu_PlayStartsOnPreviewTrack`, `Pause_FreezeAndContinue` / `Pause_ExitToMenuAndInertToggles`, `Results_FallNewRecordAndPlayAgain` / `Results_NotBeatenTapsAndMenuButton` — chaining the area's scenarios arrange → act → assert inside one test. `GameSessionDriver` gains flow helpers instead of each test reaching into `Shared.Ui` directly:
- `PressPause()` / `PressContinue()` / `PressPauseMenu()` — invoke `UiRoot.PauseButton` / `ContinueButton` / `MenuButton` (pause screen), assert the state/screens after a yield.
- `PressPlayAgain()` / `PressResultsMenu()` — GameOverScreen buttons (`PlayAgainButton`, `MenuButton` found by `UiRoot.Bind`'s convention).
- `GetBlocksSnapshot()` — ordered list of (Order, Parts, Pos) for all live block entities, for regeneration/no-regeneration comparisons and the "Play continues the track" check (preview snapshot is a prefix of the post-Play snapshot, generation continues).
- Pool counters property exposing `CountAll`/`CountActive`/`CountInactive` per pool.

Alternative considered: splitting each flow area into its own test class with one test per scenario — rejected per review: the suite grows to 18 Play Mode tests with shared setup per test; composite tests keep the scenario coverage with one test per area pair. Alternative to driver helpers: raw UI access in tests — rejected: keeps button names/lookup in one place and matches the existing driver style. (The pooling area stays in its own `ViewPoolingTests` class — its warm-up timeouts and tolerance constants are unrelated to the flow areas.)

### D2. Pause is driven through the HUD button event, not InputTestFixture
The HUD `PauseButton` is bound to `UiButtonBridge.Action.Pause` → emits `PauseToggleEventComponent`, the same event ESC produces. The tests press the real button (also covering the button-to-event wiring) and additionally emit `PauseToggleEventComponent` directly for the "toggle outside Playing is inert" scenario (Menu/Falling/GameOver have no visible button to press). ESC simulation would require `Unity.InputSystem` in the test asmdef references and `InputTestFixture` device setup, while validating nothing extra.

### D3. Death is induced deterministically by stopping the bot, not by teleporting the ball
The bot plays a few seconds (score > 0, some blocks passed); then `Bot.Update()` is no longer called and tap events are not emitted — the ball eventually reaches a turn/edge and falls. This exercises the real `FallCheckSystem` → `GameFlowSystem.BeginFall` → `Falling` → `gameOverDelay` → `GameOver` path. Fails the test with diagnostics if not fallen within a timeout (30 s game time). Teleporting the ball (`ball.Pos = far away`) would be faster but bypasses FallCheckSystem and is not an official channel.

### D4. PlayerPrefs seeding for record scenarios
- New-record case: `ResetHighScoreRecords()` (existing) clears all modes → the fall always sets a record (score > 0 guaranteed by playing a few seconds first).
- Not-beaten case: before the session, `PlayerPrefs.SetInt(PrefsHelper.HighScoreKey(mode), 100000); PlayerPrefs.Save()`, cleared in TearDown. `GameSessionDriver` gets a `SeedHighScore(mode, value)` helper so both scenarios and cleanup stay consistent.

### D5. Pool verification via `ObjectPool` counters, not GameObject scans
`UnityEngine.Pool.ObjectPool<T>.CountAll` increments exactly on `CreateFunc` (real Instantiate) and `CountInactive`/`CountActive` reflect releases/acquires. The tests:
1. warm up ~3 s of bot play (at least one block behind the ball starts falling → at least one release happened, `CountInactive > 0`),
2. snapshot counters, play ~8 s more,
3. assert counters unchanged (no Instantiate during play; acquisitions are balanced by releases).
The session-reset scenario compares counters before the fall and after Play Again. Alternative considered: counting active `BlockView` GameObjects under `ViewRoot`/`PoolRoot` — rejected: couples the test to hierarchy conventions and misses FX pool mixing; counters are the direct contract ("no Instantiate during play").

### D6. Menu assertions from the ECS world + UI state, not pixel checks
Mode part counts are asserted from block entities (`BlockComponent.Parts` all equal 3/2/1 — the spec's observable rule), track regeneration by comparing ordered snapshots, the highlight by `button.image.color` difference from the other buttons' colors (UiRoot's documented tint contract), preview ball presence by a ball entity holding `BallWaitingTag`.

## Risks / Trade-offs

- [Bot stops steering → the fall may take a while on a lucky straight stretch] → Timeout of 30 s game time with diagnostics (score, ball position, nearby block dump via the existing `Bot.DumpBlocksNear`); seeded track makes the actual duration reproducible, so the timeout is tuned once.
- [`CountAll`-based pooling assert could fail on a legitimately missing warm-up release] → Warm-up asserts `CountInactive > 0` for each pool before measuring, so the "no growth" phase starts from a pool that has already recycled at least one view.
- [Pause-screen button names (`ContinueButton`, `MenuButton`) are serialized refs; a scene change could null them] → Driver helpers null-check and fail with a clear message pointing at the scene binding, matching `PressPlay`'s style.
- [Test suite runtime grows (~2–3 min more)] → Each test uses the shortest seeded session that satisfies its scenario (2–10 s of play); no 60 s survival runs are added.
- [Falling-state tap test needs taps emitted during a narrow window] → The Falling state lasts `gameOverDelay` (about 1 s); the test emits taps every frame during that window after asserting the state, which is deterministic on a seeded run.
