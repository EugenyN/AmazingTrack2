# Design

## Context

The Play Mode test assembly already contains the pieces this test needs: `GameplayBotEndToEndTests` (menu→Play session start, error-log capture, seeded run via `Bootstrap.ForcedSeed`), and `GameplayBot` (per-frame decisions through the official `TapEventComponent`/`JumpEventComponent` events). The Performance Testing package (`com.unity.test-framework.performance` 6.7.0, runtime assembly `Unity.PerformanceTesting`) is present as a built-in transitive dependency but is not referenced by `AmazingTrack.Tests.PlayMode.asmdef`. See proposal.md for motivation.

## Goals / Non-Goals

**Goals:**

- Automated per-frame verification of the memory rule (≤ 1 allocating frame per 0.5 s, on player runs) and a frame-time safety ceiling during real gameplay (PlayerLoop-based, meaningful in the editor).
- Results persisted in the standard performance-test JSON so runs can be compared across commits (regression detection).
- Reuse the existing bot/menu/seed seams without modifying gameplay systems.

**Non-Goals:**

- Absolute FPS benchmarking or CI gate calibration (precise absolute numbers need a standalone player build).
- GPU timing (per-pass GPU milliseconds; draw-call counting IS in scope and implemented via the render-stats counter).
- Any change to runtime code, the scene, or the existing E2E test's behavior.
- Per-marker GC attribution (PlayerLoop-scoped GC.Alloc): the runtime profiler API has no GC.Alloc counter scoped to the PlayerLoop subtree; attribution exists only inside editor frame data.

## Decisions

### Measurement API: `Measure.Custom` per frame, not `Measure.Frames`
`Measure.Frames()` records frame time but has no per-frame hook for bot decisions and cannot record GC allocation alongside. A manual loop (`while (elapsed < Window) { bot.Update(); yield return null; Measure.Custom(...); }`) drives the bot every frame exactly like the E2E test, records all sample groups per frame, and still yields the same aggregated statistics in the JSON. Alternative rejected: `Measure.Frames` + separate bot coroutine — two coroutines ordering with `Measure.Frames`' warmup is fragile, and GC.Alloc recording would need a second mechanism anyway.

### GC allocation per frame: `ProfilerRecorder("GC Allocated In Frame")`, the frame aggregate
`LastValue` of the per-frame aggregate counter is the honest total of managed allocation bytes for the frame (all threads, refreshed once per frame) — exactly what the frequency rule needs. The per-allocation `GC.Alloc` counter was **rejected after a live experiment falsified it for per-frame totals**: with `SumAllSamplesInFrame`, a capacity-1 recorder's `LastValue` is the size of the **last single allocation of the frame**, not the frame sum (the sum works in the perf package's `.GC()` method measurement, which spans whole method calls, not single frames). Consequences observed across player runs: the recorded value was a constant end-of-frame harness allocation (200 B → 156.7 KB → 178.7 KB → 462.5 KB depending on harness state, stddev 0 in every run), and a deliberate mid-frame allocation in `BallMoveSystem` (5 objects + a string concat) stayed **invisible** both to that counter and to the non-deep-profiled Profiler window (which showed only ~368 B of IMGUI overlay + ~40 B coroutine wrapper). The `GC Allocated In Frame` recorder was verified live in the editor (play mode: ~21 KB/frame vs `GC.Alloc` 12.6 KB/frame; it also counts render-thread and job allocations, ~8.5 KB/frame more) and by the user in a player (it detects the deliberate probe allocation). All-threads coverage does not weaken the rule here: the floor mechanism (below) absorbs any constant environment offset, and game allocations ride on top of it.
- The allocating-frames criterion is `GCAlloc > baseline floor + tolerance`, not `> 0`: the floor is sampled from the idle menu each run (settle through the first menu frames, sample per-frame harness allocation, floor = max sample; the menu builds its UI strings once and allocates nothing per frame, so menu GC is pure harness). A game that starts allocating per frame drives its frames above the floor, so regressions still count (enforced only when `!Application.isEditor`).
- Editor runs record GCAlloc samples into the JSON for like-for-like regression comparison across commits, without enforcing the count. With the aggregate counter the editor noise band is ~8.7 KB/frame median with rare multi-MB spikes (GC heap growth, console capture); the 60-frame menu floor sample can catch a spike and set the floor high (observed 212 KB) — harmless, since the editor enforces nothing and player harness noise was deterministic (stddev 0 across two full runs).
Alternatives rejected: `Measure.Method(...).GC()` (edit-mode method measurement, not per-frame), `GC.CollectionCount` deltas (counts collections, not allocating frames; misses small allocations that don't trigger a collection), a byte-size spike guard over editor noise (fragile — the editor noise band is wide and machine-dependent), per-allocation `GC.Alloc` (see the falsification above).

### Frame-time ceiling on wall-clock `FrameTime`, enforced on player runs only
The enforced metric is the median wall-clock frame time (`Time.unscaledDeltaTime`), and the ceiling is checked **only on player runs** (`!Application.isEditor`). In a player, wall-clock frame time is the real pace (first player run: median 1.19 ms ≈ 840 FPS with the unlock applied) and equals the PlayerLoop profiler duration (no EditorLoop exists), so a separate PlayerLoop sample group would duplicate it and was removed (editor medians 13.9 ms vs 16.7 ms differ exactly by the EditorLoop, but editor wall-clock is pacing-dominated anyway — see the limitation below). Bootstrap.Start sets `vSyncCount = 1` on every scene load, so the frame-rate unlock (vsync 0, targetFrameRate -1) is applied **after** Play starts, not in SetUp — unlocking before the scene load is overwritten and the run measures the vsync limit (observed: median 16.67 ms = 60 Hz pace in the first editor run). Settings are saved in SetUp and restored in TearDown.

#### Editor frame pacing limitation (observed, confirmed experimentally)
In the editor, scripted `QualitySettings.vSyncCount = 0` does not unlock the frame rate: editor runs stay paced at ~60 Hz wall clock (median FrameTime 16.67 ms, min ~12 ms) even with the unlock applied after Play and the editor focused. Enabling vsync manually in Editor preferences is the only editor-side workaround. Consequences:
- Editor runs enforce no thresholds at all (GC counting threshold and frame-time ceiling are both player-only): editor wall-clock frame time is a pacing artifact, and the editor GC counter is harness noise. Editor runs are for JSON regression comparison only.
- Absolute FrameTime/FPS numbers and threshold enforcement are meaningful only from a **player** run, where the scripted unlock works as intended.

### Player-run workflow (the enforcement-grade run)
The counting GC threshold only enforces in a player (see the GC decision above), and honest FrameTime/FPS only come from a player (see the pacing limitation above). To run the test in a player:
- **Test Runner window**: File → Build Profiles (target must be the active platform, here StandaloneWindows64) → Window → General → Test Runner → **Player** tab → run. The editor builds the player with tests, runs it, collects results back, and the player exits on its own.
- **Command line** (the `unity` CLI wrapper's `--mode` supports only EditMode/PlayMode, so use raw `Unity.exe`): `Unity.exe -runTests -batchmode -projectPath <path> -testPlatform StandaloneWindows64 -testFilter "AmazingTrack.Tests.PlayMode.GameplayPerformanceTests" -testResults <path>.xml -logFile <path>.log` (do **not** pass `-nographics`: the frame-time measurement needs a real render). The performance JSON lands next to the `-testResults` XML (performance package 6.7.0 copies it into the results directory).
- The player window must keep simulating if it loses focus: the test sets `Application.runInBackground = true` in SetUp and restores it in TearDown (the project setting is false).

First player run (StandaloneWindows64, Test Runner Player tab): frame-rate unlock worked (median FrameTime 1.19 ms, median FPS 839), PlayerLoopTime matched FrameTime as expected (leading to its removal), and the counting GC threshold failed on pure harness noise (constant 200 B on all 7511 frames) — the harness floor mechanism in the GC decision above exists because of this run.

Second player run (with a profiler attached): the harness floor absorbed the profiler's own constant per-frame payload (156.7 KB/frame, floor sampled at the same value in the menu), the test passed, and the game's allocating-frame count stayed 0 — the floor mechanism is environment-adaptive, but absolute byte values with a profiler attached are not comparable with runs without one.

Third player run (falsified the `GC.Alloc` counter): a deliberate allocation probe in `BallMoveSystem` (5 objects + string concat per frame, ~536 B) did **not** raise the recorded value and did not trigger the threshold — the capacity-1 `SumAllSamplesInFrame` recorder reported only the constant end-of-frame harness allocation (462.5 KB that run). The counter was replaced with the `GC Allocated In Frame` aggregate (verified live: it detects the probe), and the probe was removed. This run is why the GC decision above specifies the frame-aggregate counter.

### Threshold on allocating frames, not total bytes
The project rule is frequency-based ("no more often than every 0.5 s"), so the enforced metric is the count of frames whose GC allocation exceeds this run's harness floor plus a small tolerance within the window: ≤ 20 per 10 s window. A bytes-based budget would need a per-frame byte limit that has no grounding in the project rule. Note on absolute byte values in results: with a profiler attached to the player, the counter carries the profiler's own constant per-frame payload (observed: 156.7 KB/frame with the profiler attached vs 200 B/frame without), so byte-level comparisons are only valid between runs with the same profiler attachment; the floor mechanism (sampled per run in the menu) absorbs the offset either way.

### Draw-calls budget: `ProfilerRecorder(ProfilerCategory.Render, "Draw Calls Count")`, median ceiling 500
Per-frame draw calls are recorded into a `DrawCalls` sample group (unit-less), and the **median** over the window is gated at 500 on player runs only (editor runs record-only: the editor renders Scene views and editor overlays on top of the game, so its counts are environment noise — observed editor median 263 vs the budget 500). Median (not max) keeps one-off spikes (shader warm-up, load hitches) from failing the run; spikes stay visible in the JSON min/max. The counter name is verified live on Unity 6000.7 (`Valid=True`); a wrong name reports `Valid=False` and records zeros — the JSON min/max would expose that. A wrong-name hazard is acceptable here because the render stats counter is stable across Unity 6 releases (the stats overlay has used the same set for years).

### Warmup before measurement
~2 s of driven gameplay (bot playing) without recording: JIT, shader compilation, pool warm-up, and menu→session transitions settle here. This mirrors `Measure.Frames().WarmupCount()` semantics but inside the manual loop so the bot keeps playing.

### Test structure and constants
New file `Assets/Tests/PlayMode/GameplayPerformanceTests.cs`, modeled on `GameplayBotEndToEndTests`: seed 12345, mode Normal, `[Timeout]` generous (warmup + window + scene load margins), `[Version("1")]` for result tracking. Constants: `WarmupSeconds = 2f`, `MeasurementSeconds = 10f`, `MaxAllocatingFrames = 20`, `MaxMedianFrameTimeMs = 33f`, `MaxMedianDrawCalls = 500`, `MaxSamplesPerSecond = 2000` (buffer sizing for the unlocked frame rate). The 33 ms median ceiling is a catch-all for catastrophic regressions, not a benchmark target — healthy runs are well below it. The package's `SampleGroup.Samples` lists are pre-sized before the recorder starts: a growing `List<double>` would make the test count its own measurement allocations against the GC budget at high FPS. Median is computed in the test from a pre-allocated buffer: the package computes `SampleGroup.Median` only at test end, after the method returns, so it cannot gate the test.

### Shared session-start helper: extracted as `BotSessionDriver`
Extraction was done at implementation time (clean copy-move, no behavior change): the menu→Play flow, error-log capture and session asserts now live in `Assets/Tests/PlayMode/BotSessionDriver.cs`, shared by the E2E test and the performance test. Seed and mode stay in each test (passed to the driver constructor). The E2E test's behavior is unchanged (verified by identical pass/fail result before and after the refactor).

## Risks / Trade-offs

- [Editor GC.Alloc noise on every frame] → Counting threshold enforced on player runs only; editor runs still record samples for regression comparison.
- [Counter semantics are easy to get wrong (per-allocation vs per-frame totals)] → Mitigated by the live falsification experiment recorded in the player-run findings: the test uses the frame-aggregate counter, and a deliberate game-allocation probe was shown to trip the threshold with it.
- [Editor overhead inflates wall-clock frame times] → Editor runs enforce no thresholds (frame-time ceiling and GC counting are both player-only). Wall-clock FrameTime/Fps are recorded for JSON regression comparison only; additionally, the editor paces frames at ~60 Hz regardless of the scripted vsync unlock (see the pacing limitation above), so editor FrameTime/Fps are pacing artifacts, not performance.
- [Bot may die for gameplay reasons, polluting performance results] → Session state checked every frame during warmup and measurement; failure aborts immediately with state/score/ball position, same diagnostics as the E2E test.
- [vSync/targetFrameRate restore missed on test failure] → TearDown always restores and disposes all recorders (try/finally pattern as in the E2E test's log subscription).
- [Performance test slows down routine test runs] → The test adds ~15 s to the suite; acceptable for an explicit performance check. It runs whenever Play Mode tests run; `-testFilter` excludes it when not needed.
- [Player-loop counter name is version-dependent] → Resolved differently: the PlayerLoop sample group was removed (wall-clock FrameTime duplicates it in players, where thresholds are enforced); no version-dependent counter name remains in the test.
