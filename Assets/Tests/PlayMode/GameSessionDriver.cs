using System.Collections;
using System.Collections.Generic;
using Leopotam.EcsLite;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.SceneManagement;

namespace AmazingTrack.Tests.PlayMode
{
    /// <summary>
    /// Shared driver for the Play Mode session tests: starts a seeded
    /// session through the real menu flow (loads the game scene, selects
    /// the game mode and presses Play through the real buttons), captures
    /// error logs, exposes session/world state snapshots and drives the
    /// pause/results buttons. Each test owns its own seed, mode and
    /// thresholds; the driver owns the shared mechanics.
    /// </summary>
    public sealed class GameSessionDriver
    {
        /// <summary>The only game scene the session tests load.</summary>
        public const string SceneName = "GameScene";

        private readonly int _seed;
        private readonly GameMode _mode;

        private EcsPool<GameStateComponent> _statePool;
        private EcsPool<ScoreComponent> _scorePool;
        private EcsFilter _sessions;

        /// <summary>The live scene entry point (valid after LoadToMenu).</summary>
        public Bootstrap Bootstrap { get; private set; }

        /// <summary>The live ECS world.</summary>
        public EcsWorld World { get; private set; }

        /// <summary>Shared data of the running session.</summary>
        public SharedData Shared { get; private set; }

        /// <summary>The autopilot bot steering the session (official input events only).</summary>
        public GameplayBot Bot { get; private set; }

        // Cached pools and filters resolved in LoadToMenu: block snapshots,
        // combo/level reads for freeze checks.
        private EcsPool<BlockComponent> _blockPool;
        private EcsPool<ComboComponent> _comboPool;
        private EcsPool<LevelComponent> _levelPool;
        private EcsFilter _blocks;

        /// <summary>Error/exception logs captured since the last StartErrorCapture.</summary>
        public int ErrorCount { get; private set; }

        /// <summary>The first captured error message, or null.</summary>
        public string FirstErrorMessage { get; private set; }

        /// <param name="seed">Track seed this test runs on (each test picks its own).</param>
        /// <param name="mode">Game mode selected through the real mode button.</param>
        public GameSessionDriver(int seed, GameMode mode)
        {
            _seed = seed;
            _mode = mode;
        }

        /// <summary>
        /// Clears the per-mode high-score records so runs do not leak
        /// between tests (call from [SetUp]).
        /// </summary>
        public static void ResetHighScoreRecords()
        {
            PlayerPrefs.DeleteKey(PrefsHelper.HighScoreKey(GameMode.Easy));
            PlayerPrefs.DeleteKey(PrefsHelper.HighScoreKey(GameMode.Normal));
            PlayerPrefs.DeleteKey(PrefsHelper.HighScoreKey(GameMode.Hard));
            PlayerPrefs.Save();
        }

        /// <summary>
        /// Clears the test seed hook so it never leaks into later scene
        /// loads (call from [TearDown]).
        /// </summary>
        public static void ClearForcedSeed()
        {
            Bootstrap.ForcedSeed = null;
        }

        /// <summary>
        /// Writes a mode's high score into PlayerPrefs (record scenarios):
        /// the value is saved immediately and must be cleaned up by
        /// <see cref="ResetHighScoreRecords"/> in [TearDown].
        /// </summary>
        public static void SeedHighScore(GameMode mode, int value)
        {
            PlayerPrefs.SetInt(PrefsHelper.HighScoreKey(mode), value);
            PlayerPrefs.Save();
        }

        /// <summary>
        /// Loads the game scene to the idle menu: forces the seed, loads
        /// the scene and asserts every entry step (Bootstrap live, world
        /// and shared data exposed, menu shown, HUD hidden, Menu state,
        /// normal time scale). The session is NOT started - a test may
        /// observe the idle menu (e.g. sample a harness GC baseline)
        /// before continuing with <see cref="PressPlay"/>.
        /// </summary>
        public IEnumerator LoadToMenu()
        {
            Bootstrap.ForcedSeed = _seed;
            yield return LoadScene();

            Assert.That(Bootstrap.Instance, Is.Not.Null, "Bootstrap.Instance must be live after scene load.");
            Bootstrap = Bootstrap.Instance;
            Assert.That(Bootstrap.World, Is.Not.Null, "ECS world must be exposed for tests.");
            Assert.That(Bootstrap.Shared, Is.Not.Null, "SharedData must be exposed for tests.");

            World = Bootstrap.World;
            Shared = Bootstrap.Shared;
            _statePool = World.GetPool<GameStateComponent>();
            _scorePool = World.GetPool<ScoreComponent>();
            _blockPool = World.GetPool<BlockComponent>();
            _comboPool = World.GetPool<ComboComponent>();
            _levelPool = World.GetPool<LevelComponent>();
            _sessions = World.Filter<GameStateComponent>().End();
            _blocks = World.Filter<BlockComponent>().End();
            Bot = new GameplayBot(World);

            var ui = Shared.Ui;
            Assert.That(ui, Is.Not.Null, "UiRoot must be present in the scene.");
            Assert.That(ui.MenuScreen, Is.Not.Null, "Menu screen must exist.");
            Assert.That(ui.MenuScreen.activeSelf, Is.True, "Menu screen must be shown on start.");
            Assert.That(ui.HudScreen, Is.Not.Null, "HUD screen must exist.");
            Assert.That(ui.HudScreen.activeSelf, Is.False, "HUD must be hidden in the menu.");

            var gameState = GetSessionState();
            Assert.That(gameState.State, Is.EqualTo(GameState.Menu), "Game must start in the Menu state.");
            Assert.That(Time.timeScale, Is.EqualTo(1f), "Time scale must stay normal for the whole run.");
        }

        /// <summary>
        /// Continues the flow started by <see cref="LoadToMenu"/>: selects
        /// the game mode through the real mode button and presses Play,
        /// asserting mode selection, HUD visibility, session Playing and
        /// the rolling ball.
        ///
        /// Also starts error-log capture immediately before Play - the
        /// coverage window matches "the run" (scene-load noise excluded);
        /// stop it with <see cref="StopErrorCapture"/> in a finally block.
        /// </summary>
        public IEnumerator PressPlay()
        {
            var ui = Shared.Ui;

            // Select the test mode through the real mode button.
            Assert.That(ui.GetModeButton(_mode), Is.Not.Null,
                $"A mode button for {_mode} must exist in the menu.");
            ui.GetModeButton(_mode).onClick.Invoke();
            yield return null;

            var gameState = GetSessionState();
            Assert.That(gameState.Mode, Is.EqualTo(_mode), $"Mode {_mode} must be selected before Play.");

            StartErrorCapture();

            Assert.That(ui.PlayButton, Is.Not.Null, "Play button must exist.");
            ui.PlayButton.onClick.Invoke();

            // Let the flow system consume the Play event and spawn the ball.
            yield return null;
            yield return null;

            gameState = GetSessionState();
            Assert.That(gameState.State, Is.EqualTo(GameState.Playing), "Play button must start the session.");
            Assert.That(ui.MenuScreen.activeSelf, Is.False, "Menu screen must hide after Play.");
            Assert.That(ui.HudScreen.activeSelf, Is.True, "HUD must show during the session.");

            int ballEntity = Bot.GetSingleBall();
            Assert.That(ballEntity, Is.GreaterThanOrEqualTo(0), "Ball must be spawned at session start.");
            Assert.That(Bot.IsWaitingForTap(), Is.False,
                "Ball must roll immediately after Play (no waiting-for-tap state).");
        }

        /// <summary>
        /// The full menu-to-play flow: <see cref="LoadToMenu"/> followed by
        /// <see cref="PressPlay"/>.
        /// </summary>
        public IEnumerator StartSeededSession()
        {
            yield return LoadToMenu();
            yield return PressPlay();
        }

        /// <summary>Starts counting error/exception logs (and resets the count).</summary>
        public void StartErrorCapture()
        {
            ErrorCount = 0;
            FirstErrorMessage = null;
            Application.logMessageReceived += OnLogMessage;
        }

        /// <summary>Stops counting error/exception logs.</summary>
        public void StopErrorCapture()
        {
            Application.logMessageReceived -= OnLogMessage;
        }

        /// <summary>Asserts that no errors or exceptions were captured during the run.</summary>
        public void AssertNoErrors()
        {
            Assert.That(ErrorCount, Is.EqualTo(0),
                $"No errors expected during the run, got {ErrorCount}: {FirstErrorMessage}");
        }

        /// <summary>The session score snapshot.</summary>
        public int GetScore()
        {
            return _sessions.GetSingletonComponent(_scorePool).Value;
        }

        /// <summary>
        /// The session singleton's state snapshot (by value: safe across
        /// yields in an iterator, unlike a ref into component storage).
        /// </summary>
        public GameStateComponent GetSessionState()
        {
            return _sessions.GetSingletonComponent(_statePool);
        }

        /// <summary>
        /// Fails immediately when the session left Playing: reports the
        /// reached score and the ball's position. All formatting happens on
        /// the failure path only - a per-frame call must not allocate on
        /// the happy path.
        /// </summary>
        public void AssertSessionPlaying(string phase, float elapsed, float budget)
        {
            var gameState = GetSessionState();
            if (gameState.State == GameState.Playing)
                return;

            Vector3 pos = Bot.GetBallPos();
            int reachedScore = GetScore();
            string blockDump = Bot.DumpBlocksNear(pos);
            Assert.Fail(
                $"Session left Playing at {phase} {elapsed:F1}s/{budget:F0}s: state={gameState.State}, " +
                $"score={reachedScore}, ballPos={pos}.\n{blockDump}");
        }

        /// <summary>Session combo snapshot (value + max): by value, safe
        /// across yields.</summary>
        public ComboComponent GetCombo()
        {
            return _sessions.GetSingletonComponent(_comboPool);
        }

        /// <summary>Session level snapshot (by value, safe across yields).</summary>
        public int GetLevel()
        {
            return _sessions.GetSingletonComponent(_levelPool).Value;
        }

        /// <summary>
        /// Ordered snapshot of the live track: one entry per block entity
        /// sorted by generation order, carrying order, part count and
        /// position. Menu/regeneration comparisons compare two snapshots;
        /// the "Play continues the track" check asserts one snapshot is a
        /// prefix of a later one.
        /// </summary>
        public List<BlockSnapshot> GetBlocksSnapshot()
        {
            var snapshot = new List<BlockSnapshot>();
            foreach (int blockEntity in _blocks)
            {
                ref var block = ref _blockPool.Get(blockEntity);
                snapshot.Add(new BlockSnapshot
                {
                    Order = block.Order,
                    Parts = block.Parts,
                    Pos = block.Pos,
                });
            }
            snapshot.Sort((a, b) => a.Order.CompareTo(b.Order));
            return snapshot;
        }

        /// <summary>One ordered block entry of <see cref="GetBlocksSnapshot"/>.</summary>
        public struct BlockSnapshot
        {
            /// <summary>Monotonic generation counter.</summary>
            public int Order;
            /// <summary>Unit parts of the composite slab (mode width).</summary>
            public int Parts;
            /// <summary>Center of all parts.</summary>
            public Vector3 Pos;
        }

        /// <summary>
        /// Waits until the live block count stops changing and asserts the
        /// track is non-empty. Menu-only helper: the generator builds the
        /// menu track in per-frame batches of up to 16 blocks (up to 39
        /// total), so a fixed two-frame wait samples mid-build.
        /// </summary>
        public IEnumerator WaitForTrackStable(int timeoutFrames = 180)
        {
            int previous = -1;
            for (int frames = 0; frames < timeoutFrames; frames++)
            {
                yield return null;
                int count = _blocks.GetEntitiesCount();
                if (count > 0 && count == previous)
                    yield break;
                previous = count;
            }
            Assert.Fail(
                $"The track did not stabilize within {timeoutFrames} frames (last count {previous}).");
        }

        // ---- Flow helpers: every press goes through the real UiRoot
        // button (the same channel a player uses), waits frames for the
        // ECS systems to consume the emitted event, then asserts the
        // expected state and screen visibility. Null button references
        // fail with a message pointing at the scene binding. ----

        /// <summary>The named button, or a failed assert when unassigned.</summary>
        private static UnityEngine.UI.Button RequireButton(
            UnityEngine.UI.Button button, string name)
        {
            Assert.That(button, Is.Not.Null,
                $"The '{name}' button reference must be assigned in the scene's UiRoot.");
            return button;
        }

        /// <summary>
        /// Presses the HUD pause button during a Playing session and waits
        /// for the flow system to apply the pause: state Paused, pause
        /// screen shown, HUD hidden.
        /// </summary>
        public IEnumerator PressPause()
        {
            RequireButton(Shared.Ui.PauseButton, "PauseButton").onClick.Invoke();
            yield return null;

            Assert.That(GetSessionState().State, Is.EqualTo(GameState.Paused),
                "The HUD pause button must pause the session.");
            Assert.That(Shared.Ui.PauseScreen, Is.Not.Null, "PauseScreen must exist.");
            Assert.That(Shared.Ui.PauseScreen.activeSelf, Is.True,
                "The pause screen must be shown while paused.");
            Assert.That(Shared.Ui.HudScreen.activeSelf, Is.False,
                "The HUD must be hidden while paused.");
        }

        /// <summary>
        /// Presses the pause screen's Continue button: state Playing, pause
        /// screen hidden, HUD shown again - the session continues in place.
        /// </summary>
        public IEnumerator PressContinue()
        {
            RequireButton(Shared.Ui.ContinueButton, "ContinueButton").onClick.Invoke();
            yield return null;

            Assert.That(GetSessionState().State, Is.EqualTo(GameState.Playing),
                "Continue must resume the session.");
            Assert.That(Shared.Ui.PauseScreen.activeSelf, Is.False,
                "The pause screen must hide on continue.");
            Assert.That(Shared.Ui.HudScreen.activeSelf, Is.True,
                "The HUD must be shown again after continue.");
        }

        /// <summary>
        /// Presses the pause screen's Exit to Menu button: full reset to
        /// the Menu state with the menu screen shown.
        /// </summary>
        public IEnumerator PressPauseMenu()
        {
            RequireButton(Shared.Ui.MenuButton, "MenuButton (pause screen)").onClick.Invoke();
            yield return null;

            Assert.That(GetSessionState().State, Is.EqualTo(GameState.Menu),
                "Exit to Menu from pause must return to the menu.");
            Assert.That(Shared.Ui.MenuScreen.activeSelf, Is.True,
                "The menu screen must be shown after exit to menu.");
            Assert.That(Shared.Ui.HudScreen.activeSelf, Is.False,
                "The HUD must be hidden in the menu.");
        }

        /// <summary>
        /// Presses Play Again on the results screen: a new Playing session
        /// of the same mode starts with reset progress; the results screen
        /// hides and the HUD is shown.
        /// </summary>
        public IEnumerator PressPlayAgain()
        {
            Assert.That(GetSessionState().State, Is.EqualTo(GameState.GameOver),
                "Play Again is only available on the results screen (GameOver).");
            RequireButton(Shared.Ui.PlayAgainButton, "PlayAgainButton").onClick.Invoke();
            yield return null;
            yield return null;

            var state = GetSessionState();
            Assert.That(state.State, Is.EqualTo(GameState.Playing),
                "Play Again must start a new session.");
            Assert.That(state.Mode, Is.EqualTo(_mode),
                "Play Again must restart the same mode.");
            Assert.That(GetScore(), Is.EqualTo(0).Or.LessThanOrEqualTo(1),
                "Play Again must reset the session progress (score from zero).");
            Assert.That(Shared.Ui.GameOverScreen.activeSelf, Is.False,
                "The results screen must hide after Play Again.");
            Assert.That(Shared.Ui.HudScreen.activeSelf, Is.True,
                "The HUD must be shown after Play Again.");
        }

        /// <summary>
        /// Presses the Menu button on the results screen: full reset to the
        /// Menu state with the menu screen shown.
        /// </summary>
        public IEnumerator PressResultsMenu()
        {
            RequireButton(Shared.Ui.PlayAgainButton, "PlayAgainButton"); // scene sanity
            var menuButton = Shared.Ui.GameOverScreen != null
                ? Shared.Ui.GameOverScreen.transform.Find("MenuButton")
                    ?.GetComponent<UnityEngine.UI.Button>()
                : null;
            RequireButton(menuButton, "MenuButton (results screen)").onClick.Invoke();
            yield return null;

            Assert.That(GetSessionState().State, Is.EqualTo(GameState.Menu),
                "The results Menu button must return to the menu.");
            Assert.That(Shared.Ui.MenuScreen.activeSelf, Is.True,
                "The menu screen must be shown after returning to the menu.");
            Assert.That(Shared.Ui.HudScreen.activeSelf, Is.False,
                "The HUD must be hidden in the menu.");
        }

        /// <summary>
        /// Pool counters of one view pool (blocks, regular or golden
        /// crystals): CountAll grows only on a real Instantiate, CountActive
        /// counts acquired views, CountInactive released ones. The pooling
        /// tests snapshot this struct and assert no growth during play.
        /// </summary>
        public struct PoolCounters
        {
            public int CountAll;
            public int CountActive;
            public int CountInactive;
        }

        /// <summary>Block view pool counters.</summary>
        public PoolCounters BlockPoolCounters => CountersOf(Shared.BlockPool);

        /// <summary>Regular crystal pool counters.</summary>
        public PoolCounters CrystalPoolCounters => CountersOf(Shared.CrystalPool);

        /// <summary>Golden crystal pool counters.</summary>
        public PoolCounters GoldenCrystalPoolCounters => CountersOf(Shared.GoldenCrystalPool);

        private static PoolCounters CountersOf<T>(ObjectPool<T> pool) where T : class
        {
            return new PoolCounters
            {
                CountAll = pool.CountAll,
                CountActive = pool.CountActive,
                CountInactive = pool.CountInactive,
            };
        }

        /// <summary>Counts error/exception logs for the run report.</summary>
        private void OnLogMessage(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)
                return;
            ErrorCount++;
            if (FirstErrorMessage == null)
                FirstErrorMessage = $"{type}: {condition}";
        }

        /// <summary>Loads the test scene and waits for activation.</summary>
        private static IEnumerator LoadScene()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync(SceneName);
            Assert.That(load, Is.Not.Null, $"Scene '{SceneName}' must be in the build.");
            load.allowSceneActivation = true;
            while (!load.isDone)
                yield return null;
        }
    }
}
