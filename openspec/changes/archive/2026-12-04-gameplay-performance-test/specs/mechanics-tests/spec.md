# Spec Delta

## ADDED Requirements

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

- **GIVEN** the game scene sets its own frame-rate limits on load (vsync on)
- **WHEN** the test starts the measurement
- **THEN** the frame-rate unlock (vsync off, no target frame rate) is applied after the session starts, so the scene's limits do not overwrite it, and the previous settings are restored after the test

#### Scenario: Unlocked frame rate during measurement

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
