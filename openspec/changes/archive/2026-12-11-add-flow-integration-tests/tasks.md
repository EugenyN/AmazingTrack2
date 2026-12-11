# Tasks

## 1. Driver flow helpers

- [x] 1.1 Extend `GameSessionDriver` with pause/results button presses (`PressPause`, `PressContinue`, `PressPauseMenu`, `PressPlayAgain`, `PressResultsMenu`): invoke the real `UiRoot` buttons, yield frames, assert the expected state and screen visibility after each press; null-check missing button refs with a clear failure message. Verify: existing `GameplayBotEndToEndTests` and `GameplayPerformanceTests` still compile and pass.
- [x] 1.2 Add snapshot/count helpers to `GameSessionDriver`: `GetBlocksSnapshot()` (ordered Order/Parts/Pos of live block entities), `SeedHighScore(mode, value)` (PlayerPrefs set + save, for TearDown cleanup), and pool counter accessors for block/regular-crystal/golden-crystal pools (`CountAll`/`CountActive`/`CountInactive`). Verify: compiles in Unity Editor; helpers used in groups 2–5 behave as the tasks there describe.

## 2. Menu and mode selection tests

- [x] 2.1 Create `GameFlowMenuTests.cs`: menu-at-start test — menu shown, Normal selected by default, HUD hidden, preview track present, ball standing on the first block with `BallWaitingTag`. Verify: test passes in Play Mode Test Runner.
- [x] 2.2 Mode switch tests: select Easy/Normal/Hard through the real buttons → all live blocks' `Parts` equal the mode's count (3/2/1), preview ball re-placed on the new track's first block, state stays Menu; re-selecting the same mode keeps the block snapshot unchanged; selected button's `image.color` differs from the others' and follows the selection. Verify: tests pass.
- [x] 2.3 Play-on-preview test: snapshot the preview blocks, press Play through the real button, assert the session plays on the same block sequence (snapshot is a prefix of the live track after a few seconds) and the ball rolls immediately (`BallWaitingTag` absent). Verify: test passes.

## 3. Pause tests

- [x] 3.1 Create `GameFlowPauseTests.cs`: press the HUD pause button during a Playing session → state Paused, PauseScreen shown, HUD hidden; simulation-freeze test — snapshot ball position/direction, score, level, combo, max combo and block fall state, wait 30 frames while paused, assert nothing changed; taps while paused are ignored (state and ball unchanged); Continue resumes to Playing with the pause screen hidden and HUD shown. Verify: tests pass in Play Mode Test Runner.
- [x] 3.2 Exit-to-menu-from-pause and inert-toggle tests: press the pause screen's Menu button → full reset to Menu (menu shown, next Play starts a fresh session); emit `PauseToggleEventComponent` directly in Menu/Falling/GameOver states → state unchanged. Verify: tests pass.

## 4. Death and results tests

- [x] 4.1 Create `GameFlowResultsTests.cs` with the fall-flow test: bot plays ~3 s, then stops steering; assert the state reaches Falling within a 30 s game-time timeout (fail with score, ball position, nearby block dump), then GameOver after the configured delay, with the results screen shown, HUD hidden and the final score/record/max-combo texts non-empty. Verify: test passes in Play Mode Test Runner.
- [x] 4.2 Record tests: with cleared records — new-record marker visible on the results screen, PlayerPrefs high score equals the session score; with a pre-seeded large record (`SeedHighScore`) — marker hidden, record text shows the stored value, stored value unchanged. Verify: tests pass and PlayerPrefs keys are cleaned in TearDown.
- [x] 4.3 Falling-taps and button tests: emit taps every frame during the Falling window → results screen appears and stays open, no restart; Play Again → new Playing session of the same mode with score reset and HUD shown; results Menu button → Menu state with menu screen shown. Verify: tests pass.

## 5. View pooling tests

- [x] 5.1 Create `ViewPoolingTests.cs` live-play test: bot plays ~3 s warm-up, assert each pool has recycled (`CountInactive > 0`), snapshot `CountAll` per pool, play ~8 s more, assert `CountAll` unchanged for block, crystal and golden-crystal pools (no Instantiate during play). Verify: test passes in Play Mode Test Runner.
- [x] 5.2 Session-reset test: play ~3 s, snapshot pool counters, let the ball fall to the results screen, press Play Again, play ~2 s, assert counters identical to the snapshot (reset releases views instead of destroying them). Verify: test passes.

## 6. Suite integration

- [x] 6.1 Run the whole Play Mode suite (old + new tests) in the Unity Test Runner and confirm all green and no error logs; confirm the added runtime stays within ~3 minutes. Verify: full suite pass.
