# Mechanics Tests Specification

## Purpose

Automated Play Mode verification of real gameplay: a seeded autopilot bot session that plays the actual GameScene through the real menu flow, survives a fixed duration with a minimum score and no errors, backed by test seams that make the run deterministic.

## Requirements

### Requirement: Seeded track generation test seam

The track generator SHALL accept an optional seed that makes its random decisions reproducible; without a seed the behavior SHALL be unchanged. A test hook SHALL force a seed before the game scene loads, applying it from the very start of the session scene (the menu preview track included, since Play reuses it). The hook SHALL be consumed on use.

#### Scenario: Seeded run builds the same track twice

- **WHEN** two sessions start with the same forced seed and the bot drives them identically
- **THEN** the generated track block sequence is the same in both sessions

#### Scenario: No seed keeps normal behavior

- **WHEN** a session starts without a forced seed (normal play or a test that did not set the hook)
- **THEN** track generation behaves exactly as before this change

#### Scenario: Forced seed applies before the menu preview

- **WHEN** a test forces a seed, then loads the game scene
- **THEN** the menu preview track is already generated with that seed, so pressing Play runs on the seeded track without regeneration

#### Scenario: Hook does not leak between sessions

- **WHEN** a test forces a seed and the scene starts, then a later scene load happens without forcing a seed
- **THEN** the later load does not use the earlier test's seed

### Requirement: World access seam for tests

The scene entry point SHALL expose the live ECS world and shared data to code outside the scene (tests) via a static scene-entry reference established at scene start and cleared at teardown, plus read-only accessors for the world and shared data. Gameplay systems SHALL NOT be modified for this seam.

#### Scenario: Test reaches the live world

- **WHEN** the game scene has loaded and initialized
- **THEN** a test can obtain the live ECS world and shared data through the static scene-entry reference

#### Scenario: Reference cleared at teardown

- **WHEN** the scene unloads or the entry object is destroyed
- **THEN** the static scene-entry reference is cleared (null), and a stale access is detectable

### Requirement: End-to-end gameplay bot run

A Play Mode test SHALL load the game scene asynchronously, start a session through the real menu flow, let an autopilot bot play for 60 seconds at normal time scale, and pass only if the session is still playing at the end and the score reached a configured minimum. The bot SHALL steer exclusively through the game's official input events added into the ECS world, deciding per frame from the track and crystal state ahead of the ball. Any error or exception during the run SHALL fail the test.

#### Scenario: Full run survives 60 seconds

- **WHEN** the bot plays a seeded session for 60 seconds at normal time scale
- **THEN** the session is still in the Playing state at the end of the run

#### Scenario: Minimum score reached

- **WHEN** the 60-second run completes with the session still playing
- **THEN** the session score is greater than or equal to the configured minimum score constant

#### Scenario: Entry through the real menu flow

- **WHEN** the test starts a session
- **THEN** it happens through the actual menu: the menu screen is shown with the test's game mode selected through the real mode buttons, the HUD is hidden, and clicking the Play button starts the session

#### Scenario: Bot steers via official input events only

- **WHEN** the bot decides to turn or jump
- **THEN** it does so by adding the game's tap/jump one-frame event entities into the ECS world, not by simulating raw mouse/keyboard input or calling gameplay systems directly

#### Scenario: Bot decisions from track state

- **WHEN** the bot evaluates the cells ahead of the ball each frame
- **THEN** it turns when the cells ahead are empty, jumps over holes and to collect golden crystals, and collects regular crystals by driving through them

#### Scenario: Ball fall fails the test

- **WHEN** at any moment of the run the session state leaves Playing (the ball fell)
- **THEN** the test fails immediately and reports the reached score and the ball's position

#### Scenario: Errors during the run fail the test

- **WHEN** any exception or error log occurs during the run
- **THEN** the test fails (Unity Test Framework fails it automatically; the run also counts logged errors and includes them in the failure message)

### Requirement: Performance measurement bot run

A Play Mode performance test SHALL run a seeded bot session started through the real menu flow (as the end-to-end bot run) and measure a fixed window of live gameplay at normal time scale with the frame rate unlocked. The test SHALL record per-frame samples of wall-clock frame time, frames per second, GC allocation bytes, and draw calls.

#### Scenario: Per-frame metrics captured

- **WHEN** the measurement window completes with the session still playing
- **THEN** the test has recorded per-frame samples for wall-clock frame time (milliseconds), FPS, GC allocation (bytes per frame), and draw calls (count per frame), with aggregate statistics (median, min, max, average) available in the performance test results

#### Scenario: PlayerLoop sample group removed

- **GIVEN** a player run, where the PlayerLoop profiler duration equals the wall-clock frame time (no EditorLoop exists)
- **WHEN** the test records frame-time samples
- **THEN** only the wall-clock FrameTime and Fps sample groups are recorded, with no separate PlayerLoop group duplicating them

### Requirement: Performance thresholds on player runs

The performance test SHALL enforce its thresholds only on player runs (outside the editor) and SHALL fail when a threshold is exceeded or the session breaks during measurement.

#### Scenario: Frame-time ceiling fails the test (player runs)

- **GIVEN** a run outside the editor, where the wall-clock frame time reflects real performance (no editor pacing)
- **WHEN** the median wall-clock frame time over the measurement window exceeds the configured ceiling
- **THEN** the test fails and reports the measured median

#### Scenario: Draw-calls budget fails the test (player runs)

- **GIVEN** a run outside the editor, where the render-stats draw-call count reflects the game's own render path (no editor views or overlays)
- **WHEN** the median per-frame draw-call count over the measurement window exceeds the configured budget
- **THEN** the test fails and reports the measured median; one-off spikes stay visible in the JSON min/max without failing the run

#### Scenario: Draw-call counter records the render-stats aggregate

- **WHEN** the test records draw calls for a frame
- **THEN** it reads the render profiler category's draw-call counter (the same value the rendering statistics overlay shows)

#### Scenario: Warmup before measurement

- **WHEN** the test session starts and the bot begins playing
- **THEN** an initial warmup period runs without recording samples, so JIT, pool, and shader warm-up do not pollute the measurements

#### Scenario: Allocating-frames threshold fails the test (player runs)

- **GIVEN** a run outside the editor (a development player)
- **WHEN** the number of frames whose GC allocation exceeds this run's harness baseline plus a small tolerance, within the measurement window, exceeds the configured limit
- **THEN** the test fails and reports the count of allocating frames

#### Scenario: GC allocation recorded without a counting threshold (editor runs)

- **GIVEN** an editor run, where the GC allocation counter includes harness noise (test runner, console capture) on essentially every frame
- **WHEN** the measurement window completes
- **THEN** the GC allocation samples are still recorded into the results JSON for regression comparison, and the counting threshold is not enforced in this run

#### Scenario: Per-frame GC total, not last-allocation size

- **GIVEN** per-allocation counters report individual allocation events, so a per-frame reading of one depends on buffer capacity and allocation order (a mid-frame game allocation is masked by the harness's end-of-frame allocations)
- **WHEN** the test records GC allocation bytes for a frame
- **THEN** it reads the frame-aggregate counter (`GC Allocated In Frame`), whose per-frame value is the total of the frame's managed allocations regardless of how many individual allocations happened

#### Scenario: Harness GC baseline sampled in the menu

- **GIVEN** the test framework harness allocates a small constant amount on every frame in a player (runner IMGUI overlay, coroutine wrapper), while the idle menu allocates nothing per frame
- **WHEN** the test loads the menu, before starting the session
- **THEN** it settles through initial menu frames, samples the per-frame harness GC allocation, and uses the largest sample as this run's baseline floor for the allocating-frames criterion

#### Scenario: Unlock applied after the scene sets its own limits

- **GIVEN** a player run, where the game scene sets its own frame-rate limits on load (vsync on)
- **WHEN** the test starts the measurement
- **THEN** the frame-rate unlock (vsync off, no target frame rate) is applied after the session starts, so the scene's limits do not overwrite it, and the previous settings are restored after the test

#### Scenario: Unlocked frame rate during measurement

- **GIVEN** a player run, where the unlock is required to measure real frame pacing
- **WHEN** the measurement window runs
- **THEN** time scale is normal (1) and vsync/frame-rate limiting is disabled so samples reflect real performance

#### Scenario: Deterministic session via real menu flow

- **WHEN** the performance test starts a session
- **THEN** it uses the forced seed, selects the game mode and starts play through the real menu buttons, and the bot steers only through the game's official input events

#### Scenario: Broken session fails the test immediately

- **WHEN** during warmup or measurement the session state leaves Playing, or an error/exception is logged
- **THEN** the test fails immediately with the session state and the first error message

#### Scenario: Allocating-frames limit matches the memory rule

- **GIVEN** the project rule that GC allocations during play occur no more often than every 0.5 s
- **WHEN** the allocating-frames limit for the measurement window is configured
- **THEN** it equals the window duration in seconds divided by 0.5 (20 frames per 10 s window)

#### Scenario: Game allocations rise above the harness floor

- **GIVEN** the harness baseline was sampled in the idle menu and the game starts allocating per frame during gameplay
- **WHEN** a measurement frame's GC allocation exceeds the baseline floor
- **THEN** the frame counts toward the allocating-frames budget, so a game regression is not masked by the harness noise

### Requirement: Editor runs leave project settings untouched

The performance test SHALL NOT modify any project-wide player settings during editor runs (frame-rate, vsync, run-in-background or otherwise), so that an editor run interrupted mid-test leaves no dirty changes in the project settings.

#### Scenario: Interrupted editor run leaves settings clean

- **GIVEN** an editor run of the performance test
- **WHEN** the run is interrupted at any point (settings restore in TearDown is skipped)
- **THEN** no project settings file shows a modification caused by the run

### Requirement: Menu and mode selection Play Mode tests

Play Mode tests SHALL verify the menu and mode selection flow through the real menu buttons: the menu-at-start state, mode switching (preview track regeneration with the mode's part count and the preview ball re-placed on the new track), the selected mode's visual highlight, no regeneration when the already-selected mode is re-selected, and Play starting a session on the already-built preview track without regenerating it. All input SHALL go through the real UI buttons only.

#### Scenario: Menu state at start

- **WHEN** the game scene loads without starting a session
- **THEN** the menu screen is shown with the Normal mode selected by default, the HUD is hidden, a preview track exists and a ball stands on the track's first block (waiting, not rolling)

#### Scenario: Mode switch regenerates the preview track

- **WHEN** a mode button of a different mode is pressed through the real button
- **THEN** the preview track is regenerated with that mode's part count (Easy 3, Normal 2, Hard 1), the preview ball is re-placed on the new track's first block, and the session state stays Menu

#### Scenario: Re-selecting the same mode keeps the track

- **WHEN** the button of the already-selected mode is pressed again
- **THEN** the preview track block sequence is unchanged and the preview ball stays on its current block

#### Scenario: Selected mode highlight

- **WHEN** a mode is selected in the menu
- **THEN** the selected mode's button image is tinted differently from the other modes' buttons, and the highlight follows each mode selection

#### Scenario: Play starts on the built preview track

- **WHEN** a mode is selected and Play is pressed through the real button
- **THEN** the session starts on the same block sequence the preview track had, the ball rolls immediately without waiting for a tap, and the track continues generating from where the preview ended

### Requirement: Pause Play Mode tests

Play Mode tests SHALL verify the pause flow through the HUD pause button and the pause screen: pause freezes the simulation entirely, taps are ignored while paused, Continue resumes the session in place, Exit to Menu from pause resets to the menu, and pause toggles outside the Playing state do not change the session state.

#### Scenario: Pause button pauses

- **WHEN** the HUD pause button is pressed during a Playing session
- **THEN** the session state becomes Paused, the pause screen is shown and the HUD is hidden

#### Scenario: Simulation freezes while paused

- **WHEN** a snapshot of the ball position and direction, score, level, combo, maximum combo and block fall state is taken at pause and compared after many frames while paused
- **THEN** every snapshot value is unchanged (the ball does not move, the score does not grow, no block progresses toward falling)

#### Scenario: Taps while paused are ignored

- **WHEN** tap events are emitted while the session is Paused
- **THEN** the session state does not change and the ball does not turn

#### Scenario: Continue resumes in place

- **WHEN** the Continue button is pressed while paused
- **THEN** the session returns to Playing from the same frozen state, the pause screen hides and the HUD is shown again

#### Scenario: Exit to menu from pause

- **WHEN** the Exit to Menu button on the pause screen is pressed
- **THEN** the session resets fully to the Menu state, the menu screen is shown and the next session starts from zero progress

#### Scenario: Pause toggle outside Playing is inert

- **WHEN** a pause toggle event is emitted while the session is in Menu, Falling or GameOver state
- **THEN** the session state does not change

### Requirement: Death and results Play Mode tests

Play Mode tests SHALL verify the death and results flow end to end: a session where the bot stops steering leads to a fall, the results screen appears after the game-over delay with the session's final texts, the new-record marker follows the stored high score in PlayerPrefs, taps made while falling do not skip or restart the results screen, Play Again restarts the same mode, and the results Menu button returns to the mode selection screen.

#### Scenario: Fall leads to the results screen

- **WHEN** the bot stops steering and the ball falls off the track
- **THEN** the session transitions Playing → Falling → (after the configured game-over delay) GameOver, the results screen is shown with the final score, the record and the max combo, and the HUD is hidden

#### Scenario: New record marker and persistence

- **WHEN** a session ends with a score greater than the mode's stored high score (the records are cleared before the run)
- **THEN** the results screen shows the new-record marker, the results record text shows the session score, and the mode's high score in PlayerPrefs equals the session score

#### Scenario: Not beaten keeps the stored record

- **WHEN** a session ends with a score lower than a pre-seeded large high score in PlayerPrefs
- **THEN** the new-record marker is hidden, the results record text shows the stored record, and the stored value is unchanged

#### Scenario: Taps while falling are ignored

- **WHEN** tap events are emitted while the session is Falling
- **THEN** the results screen appears after the delay and stays open; no restart happens and the taps are not accumulated

#### Scenario: Play Again restarts the same mode

- **WHEN** the Play Again button is pressed on the results screen
- **THEN** a new session of the same mode starts in the Playing state with reset progress (score from zero), the results screen hides and the HUD is shown

#### Scenario: Results Menu button returns to the menu

- **WHEN** the Menu button on the results screen is pressed
- **THEN** the session resets fully, the mode selection screen is shown and the next Play starts a fresh session

### Requirement: View pooling Play Mode tests

Play Mode tests SHALL verify the pooled view lifecycle during live play and across a full session reset: while the session plays and after a fall → results → Play Again cycle, the block, crystal and golden-crystal pools never instantiate new views beyond their warm-up growth, and every session reset releases the live views back to the pools instead of destroying them.

#### Scenario: Live play reuses pooled views

- **WHEN** a seeded bot session plays for several seconds after pool warm-up
- **THEN** the total instance count of each view pool (blocks, regular crystals, golden crystals) does not grow: every newly generated block and spawned crystal reuses a pooled view and no GameObject is instantiated during play

#### Scenario: Session reset releases views instead of destroying

- **WHEN** the ball falls, the results screen appears and the player restarts via Play Again
- **THEN** the pool instance counts are the same before the fall and after the restart: no view was destroyed on reset and the new session reuses the released views

#### Scenario: Settings mutations are player-only

- **GIVEN** the frame-rate unlock (vsync off, no target frame rate) and the run-in-background toggle are needed only where thresholds are enforced
- **WHEN** the test runs in the editor
- **THEN** it does not read-modify-write those settings at all; it mutates and restores them only in a player
