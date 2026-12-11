# Proposal

## Why

The project has a hard memory rule — no GC allocations during play more often than every 0.5 s — and smooth framing is a core arcade requirement, but neither is verified automatically today. The existing Play Mode bot test checks correctness (survival, score, no errors) yet measures nothing about performance, so allocation or frame-time regressions are only caught by manual profiling. The Performance Testing API (`com.unity.test-framework.performance` 6.7.0) is already in the project as a built-in transitive dependency, so a per-frame measurement test can be added without new packages.

## What Changes

- Add a Play Mode performance test that runs a seeded bot session through the real menu flow, warms up (~2 s), then measures ~10 s of live gameplay collecting per-frame samples: FrameTime (ms), Fps, and GC.Alloc (bytes per frame, via `ProfilerRecorder`).
- Enforce thresholds: at most 20 allocating frames (`GC.Alloc > 0`) per 10 s measurement window (the 0.5 s rule) and median frame time at most 33 ms (catch-all ceiling, not a precise benchmark).
- Unlock frame rate during measurement (`QualitySettings.vSyncCount = 0`, `Application.targetFrameRate = -1`) and restore previous settings afterwards, so batchmode runs measure real performance instead of the vsync limit.
- Fail immediately if the session leaves Playing, or if an error/exception is logged, during the measurement window.
- Reference the already-present `Unity.PerformanceTesting` assembly from the Play Mode test asmdef (the only change to existing files; no package installation).
- Results land in the standard performance-test JSON (viewable in Window → General → Performance Test Report; CLI runs capture it via `-perfTestResults`), enabling regression comparison across commits.

## Capabilities

### New Capabilities

(none)

### Modified Capabilities

- `mechanics-tests`: Add a "Performance measurement bot run" requirement alongside the existing end-to-end bot run — the same seeded session, menu entry, and official-input bot seams are reused to verify per-frame frame time and GC allocation budgets with configurable thresholds.

## Impact

- `Assets/Tests/AmazingTrack.Tests.PlayMode.asmdef` — add `Unity.PerformanceTesting` reference.
- New file `Assets/Tests/PlayMode/GameplayPerformanceTests.cs` (plus, if extraction proves clean during implementation, a small shared helper for the menu→Play session start reused with `GameplayBotEndToEndTests`; the existing test's behavior must not change).
- `openspec/specs/mechanics-tests/spec.md` — new requirement, no changes to existing requirements.
- No runtime code, scenes, prefabs, or packages are modified. Editor-only verification surface; nothing ships in builds (test assembly, `UNITY_INCLUDE_TESTS`).
