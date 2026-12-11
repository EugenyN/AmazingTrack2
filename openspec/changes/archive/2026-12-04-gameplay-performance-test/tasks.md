# Tasks

## 1. Test assembly setup

- [x] 1.1 Add `Unity.PerformanceTesting` to `references` in `Assets/Tests/AmazingTrack.Tests.PlayMode.asmdef`; verify the project compiles (Editor, no compile errors in Console).

## 2. Performance test implementation

- [x] 2.1 Create `Assets/Tests/PlayMode/GameplayPerformanceTests.cs` with constants (`Seed = 12345`, `TestMode = GameMode.Normal`, `WarmupSeconds = 2f`, `MeasurementSeconds = 10f`, `MaxAllocatingFrames = 20`, `MaxMedianFrameTimeMs = 33f`), attributes `[UnityTest, Performance, Version("1")]`, `[Timeout]` sized for warmup + window + scene load; verify it compiles in the Editor.
- [x] 2.2 Implement SetUp/TearDown: save and clear PlayerPrefs high scores (as the E2E test), save `QualitySettings.vSyncCount`/`Application.targetFrameRate`, set `0`/`-1`; TearDown restores originals, disposes the `ProfilerRecorder`, unsubscribes the log handler; verify via a dry run that original values are restored after the test.
- [x] 2.3 Implement session start: force the seed, load `GameScene` asynchronously, assert menu/HUD/mode-button state, select mode and press Play through the real buttons, assert session enters Playing (reuse or extract from `GameplayBotEndToEndTests` per design.md's "Shared session-start helper" decision); verify the new test reaches Playing through the real menu flow.
- [x] 2.4 Implement warmup + measurement loop: `GameplayBot.Update()` each frame, session-state check with immediate `Assert.Fail` (state/score/ball position), error-log counting via `Application.logMessageReceived` aborting the run; record per-frame `Measure.Custom` samples — FrameTime (ms, `Time.unscaledDeltaTime`), Fps, GC.Alloc (bytes, `ProfilerRecorder(ProfilerCategory.Memory, "GC.Alloc")`); verify samples appear in the test's performance summary (Test Runner → test summary or Performance Test Report window).
- [x] 2.5 Implement threshold asserts after the run: allocating-frames count (frames with `GC.Alloc > 0`) ≤ `MaxAllocatingFrames`, median frame time ≤ `MaxMedianFrameTimeMs`, plus final session-state assert; verify the asserts fire with correct messages by temporarily tightening the thresholds (revert afterwards).

## 3. Integration verification

- [x] 3.1 Run the full Play Mode suite in the Editor; verify both the new test and the existing `GameplayBotEndToEndTests` pass, and the JSON results contain FrameTime/Fps/GCAlloc sample groups with median/min/max/avg statistics (Performance Test Report window or `-perfTestResults` output when running via CLI).

## 4. Player-run GC harness floor (player-run findings revision)

- [x] 4.1 Split `BotSessionDriver.StartSeededSession` into `LoadToMenu` (forced seed + scene load + menu/menu-state asserts, exposes the mode button and play button) and `PressPlay` (mode selection + Play + playing-state asserts); keep the E2E test behavior identical by composing the two; verify compilation and that the E2E test still passes.
- [x] 4.2 In `GameplayPerformanceTests`: load to menu, start the GC recorder before Play, settle through the initial menu frames (UI strings built once) and sample per-frame harness GC allocation (floor = max sample), then select the mode and press Play; change the allocating-frames criterion to `GCAlloc > floor + 64` (tolerance covers recorder jitter); keep enforcement player-only; log the floor in the `[GameplayPerf]` summary line; verify in the editor (test stays green, floor logged) and, on the next player run, that the threshold no longer fails on harness noise.

## 5. Single frame-time metric (player-run findings revision 2)

- [x] 5.1 Remove the `PlayerLoopTime` sample group and its `ProfilerRecorder` from `GameplayPerformanceTests` (in a player it duplicates wall-clock FrameTime); move the 33 ms median ceiling onto `FrameTime` and enforce it on player runs only (`!Application.isEditor`); drop the ns→ms conversion helper and the playerLoopTimes buffer; update the `[GameplayPerf]` log line (medianFrameTime instead of medianPlayerLoop); update the class XML doc; verify compilation and a green editor run, then a green player run with the ceiling enforced.

## 6. Frame-aggregate GC counter (player-run findings revision 3)

- [x] 6.1 Replace the per-allocation `GC.Alloc` recorder (`SumAllSamplesInFrame`, capacity 1) with the frame aggregate `ProfilerRecorder(ProfilerCategory.Memory, "GC Allocated In Frame", 1)`: the capacity-1 per-allocation recorder's per-frame `LastValue` was the size of the last single allocation (the harness's end-of-frame block), which masked a deliberate mid-frame `BallMoveSystem` allocation probe (invisible in the player run and in the profiler window); remove the probe, update counter comments and the class XML doc.
- [x] 6.2 Revise change artifacts to the falsified counter semantics: design.md GC decision (frame aggregate + why the per-allocation counter was rejected), player-run findings (third run), risks; spec.md scenario for per-frame GC totals.
- [x] 6.3 Verify: green editor run of the updated test; then a player run (Test Runner Player tab) — expected green with the harness floor in the hundreds of bytes; optionally re-add the `BallMoveSystem` probe locally and confirm the threshold fails before removing it again. Editor verification done (both bot tests green; aggregate counter sees real editor allocation bursts — `allocatingFrames=24/20`, record-only). Player-run verification pending (user runs it from the Test Runner Player tab).

## 7. Draw-calls budget (user-requested extension)

- [x] 7.1 Add a per-frame `DrawCalls` sample group backed by `ProfilerRecorder(ProfilerCategory.Render, "Draw Calls Count", 1)` (counter name verified live: `Valid=True` on Unity 6000.7); record into the JSON; gate the median at 500 on player runs only (editor renders editor views/overlays — observed editor median 263, record-only); log `medianDrawCalls` in the `[GameplayPerf]` line; update the class XML doc.
- [x] 7.2 Revise artifacts: design.md (draw-calls decision, constants, non-goals adjust, recorder-disposal risk wording), spec.md (metrics list + draw-calls scenarios).
- [ ] 7.3 Player-run verification: green run with the median draw-call gate enforced (expected: well below 500; editor median 263 as reference) — together with the pending 6.3 player verification.
