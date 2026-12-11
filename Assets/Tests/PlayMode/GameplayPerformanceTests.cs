using System.Collections;
using NUnit.Framework;
using Unity.PerformanceTesting;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.TestTools;

namespace AmazingTrack.Tests.PlayMode
{
    /// <summary>
    /// Performance measurement bot run: plays a seeded session through the
    /// real menu flow (via the shared <see cref="GameSessionDriver"/>), then
    /// measures a fixed window of live gameplay per frame - frame time
    /// (wall clock), FPS, GC allocation bytes and draw calls - and fails on
    /// player runs when its thresholds are exceeded (median wall-clock
    /// frame time over a catastrophic-regression ceiling; frames allocating
    /// above this run's harness GC floor over the
    /// no-allocs-more-often-than-0.5-s budget; median draw calls over a
    /// render-path budget) or the session breaks mid-run. Editor runs
    /// enforce nothing and mutate no project-wide settings (editor
    /// wall-clock is pacing-dominated, the editor GC counter is harness
    /// noise, and an interrupted editor run would otherwise serialize the
    /// mutated settings into ProjectSettings.asset); they record samples
    /// to JSON only.
    ///
    /// The GC counter covers the whole main thread (plus render-thread and
    /// job allocations - the "GC Allocated In Frame" frame aggregate): in
    /// the editor it includes harness noise every frame (test runner,
    /// console capture), and in a player the UTF harness still allocates
    /// every frame (runner IMGUI overlay, coroutine wrapper), so the
    /// counting threshold compares each frame against a floor sampled from
    /// the idle menu (pure harness there). The wall-clock frame time is the
    /// only frame-time metric: in a player it equals the PlayerLoop
    /// duration (no EditorLoop), so a separate PlayerLoop group would
    /// duplicate it.
    /// </summary>
    [Timeout(120000)]
    public class GameplayPerformanceTests
    {
        /// <summary>Track generator seed: the measured run is reproducible.</summary>
        private const int Seed = 12345;

        /// <summary>
        /// Game mode the bot plays: switch here to measure other modes.
        /// Thresholds and bot decision tuning are mode-specific (part
        /// counts, hole chances and typical scores differ).
        /// </summary>
        private const GameMode TestMode = GameMode.Normal;

        /// <summary>
        /// Warmup duration, seconds of game time: JIT, pool, shader and
        /// menu-transition warm-up happen here, samples are not recorded.
        /// </summary>
        private const float WarmupSeconds = 2f;

        /// <summary>Measurement window, seconds of game time.</summary>
        private const float MeasurementSeconds = 10f;

        /// <summary>
        /// Maximum frames with a GC allocation above this run's harness
        /// floor within the measurement window: the project memory rule
        /// allows allocations no more often than every 0.5 s (10 / 0.5 = 20).
        /// The floor (sampled from the idle menu, see below) excludes the
        /// test harness's constant per-frame allocations in a player.
        /// </summary>
        private const int MaxAllocatingFrames = 20;

        /// <summary>
        /// Menu frames skipped before sampling the harness GC floor: the
        /// menu scene's first frames build UI strings and warm up, which
        /// must not enter the floor sample.
        /// </summary>
        private const int MenuSettleFrames = 30;

        /// <summary>
        /// Menu frames sampled for the harness GC floor: the floor is the
        /// largest per-frame GC allocation seen in the idle menu (the menu
        /// allocates nothing per frame, so menu GC is pure harness).
        /// </summary>
        private const int MenuFloorFrames = 60;

        /// <summary>
        /// Tolerance above the harness floor, bytes: a frame counts as
        /// allocating when its GC allocation exceeds floor + this. Small
        /// enough to catch a single small game allocation, large enough
        /// for recorder jitter around the floor.
        /// </summary>
        private const long AllocatingFrameToleranceBytes = 64;

        /// <summary>
        /// Median wall-clock frame-time ceiling, milliseconds, enforced on
        /// player runs only (editor wall-clock is pacing-dominated): a
        /// catch-all for catastrophic regressions (well below vsync-paced
        /// 33 ms on a healthy run), not a benchmark target. In a player the
        /// wall-clock frame time equals the PlayerLoop duration, so no
        /// separate PlayerLoop metric is recorded.
        /// </summary>
        private const float MaxMedianFrameTimeMs = 33f;

        /// <summary>
        /// Median per-frame draw-calls budget, enforced on player runs only
        /// (editor rendering includes Scene views and editor overlays, so
        /// editor draw-call counts are environment noise): a catch-all for
        /// render-path regressions, not a benchmark target. One-off spikes
        /// stay visible in the JSON (min/max/avg) but only the median gates.
        /// </summary>
        private const float MaxMedianDrawCalls = 500f;

        /// <summary>
        /// Upper bound on the sample rate for buffer sizing: the frame-rate
        /// unlock can push FPS far above the display refresh, so the
        /// buffers are sized generously (player runs have peaked above
        /// 1000 FPS). A measurement window longer than the buffer capacity
        /// silently trims the tail in the median (samples still recorded).
        /// </summary>
        private const int MaxSamplesPerSecond = 2000;

        private GameSessionDriver _driver;

        // Frame-rate settings saved in SetUp and restored in TearDown -
        // player-only: all of this is enforced/measured only in a player,
        // and editor runs must not modify project settings at all (an
        // interrupted editor run would otherwise serialize the mutated
        // values into ProjectSettings.asset; TearDown is skipped on
        // interrupt, so the only safe fix is not mutating in the editor).
        // The unlock itself happens AFTER Play (Bootstrap.Start sets
        // vSyncCount = 1 on every scene load, so an unlock made before the
        // scene load is overwritten and the run measures the vsync limit);
        // measurement needs vsync off and no target frame rate.
        private int _savedVSyncCount;
        private int _savedTargetFrameRate;
        private bool _savedRunInBackground;

        private ProfilerRecorder _gcAllocRecorder;
        private ProfilerRecorder _drawCallsRecorder;

        [SetUp]
        public void SetUp()
        {
            GameSessionDriver.ResetHighScoreRecords();
            _driver = new GameSessionDriver(Seed, TestMode);

            _savedVSyncCount = QualitySettings.vSyncCount;
            _savedTargetFrameRate = Application.targetFrameRate;
            // Player-only: keep the player simulating when it loses focus
            // (project setting is false), otherwise the session pauses
            // mid-window and the measurement collects garbage. Editor runs
            // do not touch project settings (spec: editor runs leave
            // project settings untouched - the editor never pauses on
            // focus loss anyway).
            if (!Application.isEditor)
            {
                _savedRunInBackground = Application.runInBackground;
                Application.runInBackground = true;
            }
        }

        [TearDown]
        public void TearDown()
        {
            // Restore first: the only TearDown statement whose skip has
            // cross-session consequences (an interrupt skips TearDown, but
            // then nothing was mutated in the editor either - player-only,
            // see the SetUp comment). Player-only so editor runs never
            // modify project settings.
            if (!Application.isEditor)
            {
                QualitySettings.vSyncCount = _savedVSyncCount;
                Application.targetFrameRate = _savedTargetFrameRate;
                Application.runInBackground = _savedRunInBackground;
            }

            GameSessionDriver.ClearForcedSeed();

            if (_gcAllocRecorder.Valid)
                _gcAllocRecorder.Dispose();
            if (_drawCallsRecorder.Valid)
                _drawCallsRecorder.Dispose();

            _driver.StopErrorCapture();
        }

        [UnityTest, Performance, Version("1")]
        public IEnumerator GameplayBot_Performance_10SecondWindow()
        {
            // ---- Phase 0: menu entry through the real UI flow. ----
            yield return _driver.LoadToMenu();

            try
            {
                // ---- Phase 0.2: sample the harness GC floor in the idle
                // menu. The GC counter covers all managed allocations of
                // the frame; in a player the UTF harness allocates a small
                // constant amount every frame (runner IMGUI overlay +
                // coroutine wrapper), while the idle menu allocates nothing
                // per frame - so the menu sample is pure harness and serves
                // as this run's per-frame floor for the allocating-frames
                // criterion.
                _gcAllocRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 1);
                _drawCallsRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 1);

                for (int i = 0; i < MenuSettleFrames; i++)
                    yield return null;

                long harnessFloorBytes = 0;
                for (int i = 0; i < MenuFloorFrames; i++)
                {
                    yield return null;
                    if (_gcAllocRecorder.LastValue > harnessFloorBytes)
                        harnessFloorBytes = _gcAllocRecorder.LastValue;
                }

                // ---- Phase 0.5: unlock the frame rate AFTER Play
                // (player-only; see the SetUp comment - editor runs must
                // not modify project settings, and editor pacing ignores
                // vsync/targetFrameRate anyway: ~16.67 ms median with and
                // without the unlock). ----
                // Bootstrap.Start sets vSyncCount = 1 on every scene load;
                // unlocking before the scene load is overwritten and the
                // run would measure the vsync limit instead of performance.
                if (!Application.isEditor)
                {
                    QualitySettings.vSyncCount = 0;
                    Application.targetFrameRate = -1;
                }

                // ---- Phase 0.7: start the session through the real Play
                // button (the mode must be selected before Play). ----
                yield return _driver.PressPlay();

                // ---- Phase 1: warmup (bot plays, nothing recorded). ----
                float elapsed = 0f;
                while (elapsed < WarmupSeconds)
                {
                    yield return null;
                    elapsed += Time.deltaTime;

                    // No string formatting on the happy path: interpolated
                    // strings allocate, and the measurement window would
                    // count its own allocations against the GC budget.
                    if (_driver.GetSessionState().State != GameState.Playing)
                        _driver.AssertSessionPlaying("warmup", elapsed, WarmupSeconds);

                    _driver.Bot.Update();
                }

                // ---- Phase 2: measurement window. ----
                var frameTimeGroup = new SampleGroup("FrameTime", SampleUnit.Millisecond);
                var fpsGroup = new SampleGroup("Fps", SampleUnit.Undefined);
                var gcAllocGroup = new SampleGroup("GCAlloc", SampleUnit.Byte);
                var drawCallsGroup = new SampleGroup("DrawCalls", SampleUnit.Undefined);

                // Pre-size the package's sample lists: the recorder below
                // counts GC allocations, and a List<double> growing during
                // the window would make this test count its own measurement
                // allocations against the budget (at high FPS the list
                // re-allocation alone can exceed the 0.5-s budget).
                frameTimeGroup.Samples.Capacity = (int)(MeasurementSeconds * MaxSamplesPerSecond);
                fpsGroup.Samples.Capacity = (int)(MeasurementSeconds * MaxSamplesPerSecond);
                gcAllocGroup.Samples.Capacity = (int)(MeasurementSeconds * MaxSamplesPerSecond);
                drawCallsGroup.Samples.Capacity = (int)(MeasurementSeconds * MaxSamplesPerSecond);

                // GC Allocated In Frame: the frame aggregate of managed
                // allocation bytes across all threads, refreshed once per
                // frame - LastValue is the honest per-frame total. The
                // per-allocation "GC.Alloc" counter was rejected: with
                // SumAllSamplesInFrame a capacity-1 recorder's LastValue is
                // the size of the LAST single allocation of the frame (the
                // harness's end-of-frame block), which masks mid-frame game
                // allocations - a live probe proved it (a deliberate
                // BallMoveSystem allocation stayed invisible both to the
                // counter and to the non-deep-profiler window).
                // Started in the menu to sample the harness floor first.

                // Median needs the raw per-frame values; the package
                // computes Median only at test end (after the method
                // returns), so the loop fills these pre-allocated buffers.
                double[] frameTimes = new double[(int)(MeasurementSeconds * MaxSamplesPerSecond)];
                double[] drawCalls = new double[(int)(MeasurementSeconds * MaxSamplesPerSecond)];

                int allocatingFrames = 0;
                int frameCount = 0;

                elapsed = 0f;
                while (elapsed < MeasurementSeconds)
                {
                    _driver.Bot.Update();
                    yield return null;

                    float frameTimeMs = Time.unscaledDeltaTime * 1000f;
                    long gcAllocBytes = _gcAllocRecorder.LastValue;
                    long drawCallsThisFrame = _drawCallsRecorder.LastValue;

                    Measure.Custom(frameTimeGroup, frameTimeMs);
                    Measure.Custom(fpsGroup, 1000f / frameTimeMs);
                    Measure.Custom(gcAllocGroup, gcAllocBytes);
                    Measure.Custom(drawCallsGroup, drawCallsThisFrame);
                    if (gcAllocBytes > harnessFloorBytes + AllocatingFrameToleranceBytes)
                        allocatingFrames++;

                    frameTimes[frameCount] = frameTimeMs;
                    drawCalls[frameCount] = drawCallsThisFrame;
                    frameCount++;
                    elapsed += Time.deltaTime;

                    // No string formatting on the happy path: interpolated
                    // strings allocate, and the measurement window would
                    // count its own allocations against the GC budget.
                    if (_driver.GetSessionState().State != GameState.Playing)
                        _driver.AssertSessionPlaying("measurement", elapsed, MeasurementSeconds);
                }

                // ---- Phase 3: threshold asserts. ----
                Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.Playing),
                    "Session must still be playing at the end.");

                // The frame-time ceiling is enforced on player runs only:
                // the editor wall-clock frame time is pacing-dominated
                // (~60 Hz regardless of the unlock), so an editor median
                // says nothing about performance.
                double medianFrameTimeMs = MedianOf(frameTimes, frameCount);
                if (!Application.isEditor)
                {
                    Assert.That(medianFrameTimeMs, Is.LessThanOrEqualTo(MaxMedianFrameTimeMs),
                        $"Median frame time {medianFrameTimeMs:F2} ms exceeds the {MaxMedianFrameTimeMs:F0} ms ceiling.");
                }

                // Same for draw calls: the editor renders Scene views and
                // editor overlays on top of the game, so its draw-call
                // counts are environment noise; the budget gates player
                // runs only.
                double medianDrawCalls = MedianOf(drawCalls, frameCount);
                if (!Application.isEditor)
                {
                    Assert.That(medianDrawCalls, Is.LessThanOrEqualTo(MaxMedianDrawCalls),
                        $"Median draw calls {medianDrawCalls:F0} exceeds the {MaxMedianDrawCalls:F0} budget.");
                }

                // The allocating-frames budget (no allocs more often than
                // every 0.5 s) is enforced on player runs only: the editor
                // GC counter includes harness noise on essentially every
                // frame, which would make the threshold unfailable there.
                // Player runs compare against the harness floor sampled in
                // the menu (criterion above). Editor runs still record
                // GCAlloc samples into the results JSON for regression
                // comparison.
                if (!Application.isEditor)
                {
                    Assert.That(allocatingFrames, Is.LessThanOrEqualTo(MaxAllocatingFrames),
                        $"GC allocations on {allocatingFrames} frames within {MeasurementSeconds:F0}s " +
                        $"(budget: {MaxAllocatingFrames}, the no-allocs-more-often-than-0.5-s rule).");
                }

                _driver.AssertNoErrors();

                Debug.Log(
                    $"[GameplayPerf] window={MeasurementSeconds:F0}s frames={frameCount} " +
                    $"medianFrameTime={medianFrameTimeMs:F2}ms avgFps={1000f / medianFrameTimeMs:F0} " +
                    $"medianDrawCalls={medianDrawCalls:F0} " +
                    $"allocatingFrames={allocatingFrames}/{MaxAllocatingFrames} " +
                    $"(criterion=>{harnessFloorBytes + AllocatingFrameToleranceBytes}B " +
                    $"(enforced={(Application.isEditor ? "player-only" : "yes")}) " +
                    $"profilerEnabled={Profiler.enabled} loggedErrors={_driver.ErrorCount}.");
            }
            finally
            {
                _driver.StopErrorCapture();
            }
        }

        /// <summary>
        /// Median of the first <paramref name="count"/> values, sorting a
        /// scratch copy: the raw buffer stays in frame order for debugging.
        /// Even-sized sets average the two middle values.
        /// </summary>
        private static double MedianOf(double[] values, int count)
        {
            double[] sorted = new double[count];
            System.Array.Copy(values, sorted, count);
            System.Array.Sort(sorted);
            return count % 2 == 1
                ? sorted[count / 2]
                : (sorted[count / 2 - 1] + sorted[count / 2]) / 2.0;
        }
    }
}
