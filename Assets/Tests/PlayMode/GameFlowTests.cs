using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Utils;

namespace AmazingTrack.Tests.PlayMode
{
    /// <summary>
    /// Game flow integration tests, one composite test per flow phase pair:
    /// the menu and mode selection flow (preview regeneration, part counts,
    /// the selection highlight, no regeneration on re-selection, Play
    /// starting on the built preview track), the pause flow (freeze, taps
    /// ignored, Continue resuming in place, exit to menu, inert toggles
    /// outside Playing), and the death/results flow (fall → results screen,
    /// the new-record marker and PlayerPrefs persistence, taps while
    /// falling, Play Again, the results Menu button). All input goes
    /// through the real UI buttons or the official ECS event components,
    /// matching a player's channels.
    /// </summary>
    [Timeout(120000)]
    public class GameFlowTests
    {
        /// <summary>Track generator seed: the menu part of the flow tests is reproducible.</summary>
        private const int MenuSeed = 777;

        /// <summary>Track generator seed: the pause part of the flow tests is reproducible.</summary>
        private const int PauseSeed = 4242;

        /// <summary>Track generator seed: the results part of the flow tests is reproducible.</summary>
        private const int ResultsSeed = 999;

        /// <summary>Freeze observation window, seconds of game time.</summary>
        private const float FreezeSeconds = 1.5f;

        /// <summary>
        /// Maximum game time the unsteered ball may take to fall: a seeded
        /// run's straight stretch is finite; the timeout only guards against
        /// decision-timing variance.
        /// </summary>
        private const float FallTimeoutSeconds = 30f;

        /// <summary>A record no run on a fresh session can beat (not-beaten case).</summary>
        private const int UnbeatableRecord = 100000;

        private GameSessionDriver _driver;

        [SetUp]
        public void SetUp()
        {
            GameSessionDriver.ResetHighScoreRecords();
            _driver = new GameSessionDriver(0, GameMode.Normal);
        }

        [TearDown]
        public void TearDown()
        {
            GameSessionDriver.ClearForcedSeed();
            GameSessionDriver.ResetHighScoreRecords();
            _driver.StopErrorCapture();
        }

        // ---- Shared helpers ----

        /// <summary>
        /// Snapshot of everything the freeze must preserve: the ball (by
        /// value components), session progress and the block fall state.
        /// Compared with NUnit equality after the paused window.
        /// </summary>
        private struct FreezeSnapshot
        {
            public Vector3 BallPos;
            public Vector3 BallDir;
            public int Score;
            public int Level;
            public int ComboValue;
            public int ComboMax;
            public int FallingBlocks;
            public int MaxFallTimer;
        }

        /// <summary>Captures the current simulation state for the freeze comparison.</summary>
        private FreezeSnapshot Capture()
        {
            var snapshot = new FreezeSnapshot
            {
                Score = _driver.GetScore(),
                Level = _driver.GetLevel(),
                ComboValue = _driver.GetCombo().Value,
                ComboMax = _driver.GetCombo().Max,
                FallingBlocks = 0,
                MaxFallTimer = 0,
            };

            int ballEntity = _driver.Bot.GetSingleBall();
            Assert.That(ballEntity, Is.GreaterThanOrEqualTo(0), "The ball must exist for a freeze snapshot.");
            Vector3 ballPos = _driver.World.GetPool<BallComponent>().Get(ballEntity).Pos;
            Vector3 ballDir = _driver.World.GetPool<BallComponent>().Get(ballEntity).WorldDir;
            snapshot.BallPos = ballPos;
            snapshot.BallDir = ballDir;

            var fallingPool = _driver.World.GetPool<FallingEventComponent>();
            var fallingFilter = _driver.World.Filter<FallingEventComponent>().End();
            foreach (int entity in fallingFilter)
            {
                ref var falling = ref fallingPool.Get(entity);
                snapshot.FallingBlocks++;
                snapshot.MaxFallTimer = Mathf.Max(snapshot.MaxFallTimer, Mathf.CeilToInt(falling.Timer * 1000f));
            }
            return snapshot;
        }

        /// <summary>
        /// Re-points the driver at a fresh seed/mode (the seed is per test
        /// section; the driver instance itself is recreated so the bot and
        /// the cached pools of a previous scene load are not reused).
        /// </summary>
        private void UseSeed(int seed) => _driver = new GameSessionDriver(seed, GameMode.Normal);

        /// <summary>
        /// Drives the session to a real fall: the bot plays for
        /// <paramref name="playSeconds"/>, then stops steering and the ball
        /// falls within <see cref="FallTimeoutSeconds"/>. On success the
        /// reached score is stored in <see cref="_fallScore"/>. Error
        /// capture is already active (started by
        /// <see cref="GameSessionDriver.PressPlay"/>).
        /// </summary>
        private IEnumerator PlayThenFall(float playSeconds)
        {
            _fallScore = 0;
            yield return _driver.StartSeededSession();

            float elapsed = 0f;
            while (elapsed < playSeconds)
            {
                yield return null;
                elapsed += Time.deltaTime;
                _driver.AssertSessionPlaying("bot phase", elapsed, playSeconds);
                _driver.Bot.Update();
            }
            _fallScore = _driver.GetScore();
            Assert.That(_fallScore, Is.GreaterThanOrEqualTo(1),
                "The bot must have scored before steering stops.");

            // The bot stops: the ball eventually reaches a turn or edge.
            elapsed = 0f;
            while (elapsed < FallTimeoutSeconds
                   && _driver.GetSessionState().State == GameState.Playing)
            {
                yield return null;
                elapsed += Time.deltaTime;
            }

            if (_driver.GetSessionState().State != GameState.Falling)
            {
                Vector3 pos = _driver.Bot.GetBallPos();
                string dump = _driver.Bot.DumpBlocksNear(pos);
                Assert.Fail(
                    $"The unsteered ball must fall within {FallTimeoutSeconds:F0}s " +
                    $"(state={_driver.GetSessionState().State}, score={_driver.GetScore()}, " +
                    $"ballPos={pos}).\n{dump}");
            }
        }

        /// <summary>Score reached at the moment of the fall in the last
        /// <see cref="PlayThenFall"/> run.</summary>
        private int _fallScore;

        /// <summary>Waits until the session state becomes the expected one.</summary>
        private IEnumerator WaitState(GameState expected, float timeoutSeconds)
        {
            float elapsed = 0f;
            while (elapsed < timeoutSeconds && _driver.GetSessionState().State != expected)
            {
                yield return null;
                elapsed += Time.deltaTime;
            }
            Assert.That(_driver.GetSessionState().State, Is.EqualTo(expected),
                $"The session must reach {expected} within {timeoutSeconds:F1}s.");
        }

        private void AssertResultsTexts()
        {
            var ui = _driver.Shared.Ui;
            Assert.That(ui.GameOverScreen.activeSelf, Is.True,
                "The results screen must be shown in the GameOver state.");
            Assert.That(ui.HudScreen.activeSelf, Is.False,
                "The HUD must be hidden on the results screen.");
            Assert.That(ui.MenuScreen.activeSelf, Is.False,
                "The menu screen must be hidden on the results screen.");

            // The results texts were filled on entering GameOver.
            Assert.That(ui.FinalScoreText, Is.Not.Null, "The final score label must exist.");
            Assert.That(ui.FinalScoreText.text, Does.StartWith("Score:"),
                "The results score must use the 'Score: N' format.");
            Assert.That(ui.FinalHighScoreText, Is.Not.Null, "The results record label must exist.");
            Assert.That(ui.FinalHighScoreText.text, Does.StartWith("Record:"),
                "The results record must use the 'Record: N' format.");
            Assert.That(ui.FinalComboText, Is.Not.Null, "The results max-combo label must exist.");
            Assert.That(ui.FinalComboText.text, Does.StartWith("Max Combo:"),
                "The results combo must use the 'Max Combo: N' format.");
        }

        // ---- Menu ----

        /// <summary>
        /// The full mode selection flow: the menu-at-start defaults, mode
        /// switches through the real buttons (preview regeneration with the
        /// mode's part count, the preview ball re-placed), no regeneration
        /// when the already-selected mode is re-selected, and the selection
        /// highlight following the selection.
        /// </summary>
        [UnityTest]
        public IEnumerator Menu_ModeSelectionFlow()
        {
            UseSeed(MenuSeed);
            yield return _driver.LoadToMenu();

            var ui = _driver.Shared.Ui;

            // Menu screen with the HUD hidden (already asserted in
            // LoadToMenu; the defaults below extend it).
            Assert.That(ui.MenuScreen.activeSelf, Is.True, "The menu screen must be shown at start.");
            Assert.That(ui.HudScreen.activeSelf, Is.False, "The HUD must be hidden in the menu.");

            // Normal is the default mode.
            Assert.That(_driver.GetSessionState().Mode, Is.EqualTo(GameMode.Normal),
                "Normal must be the default mode at app start.");

            // A preview track exists and a ball stands on its first block.
            List<GameSessionDriver.BlockSnapshot> preview = _driver.GetBlocksSnapshot();
            Assert.That(preview, Is.Not.Empty, "A preview track must exist in the menu.");

            int ballEntity = _driver.Bot.GetSingleBall();
            Assert.That(ballEntity, Is.GreaterThanOrEqualTo(0),
                "A preview ball must exist in the menu.");
            Assert.That(_driver.Bot.IsWaitingForTap(), Is.True,
                "The preview ball must stand (waiting), not roll in the menu.");

            // Mode switches: each mode's part count, the ball re-placed.
            var expectedParts = new (GameMode mode, int parts)[]
            {
                (GameMode.Easy, 3),
                (GameMode.Normal, 2),
                (GameMode.Hard, 1),
            };
            foreach ((GameMode mode, int parts) in expectedParts)
            {
                ui.GetModeButton(mode).onClick.Invoke();
                yield return _driver.WaitForTrackStable();
                yield return null; // let BallSpawnSystem re-place the preview ball

                Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.Menu),
                    "Selecting a mode must not start a session.");
                Assert.That(_driver.GetSessionState().Mode, Is.EqualTo(mode),
                    $"The selected mode must become {mode}.");

                List<GameSessionDriver.BlockSnapshot> rebuilt = _driver.GetBlocksSnapshot();
                Assert.That(rebuilt, Is.Not.Empty, $"A preview track must exist in {mode}.");
                foreach (var block in rebuilt)
                    Assert.That(block.Parts, Is.EqualTo(parts),
                        $"Every {mode} block must have {parts} parts.");

                int newBallEntity = _driver.Bot.GetSingleBall();
                Assert.That(newBallEntity, Is.GreaterThanOrEqualTo(0),
                    $"A preview ball must exist after switching to {mode}.");
                Assert.That(_driver.Bot.IsWaitingForTap(), Is.True,
                    $"The preview ball must stand on the {mode} preview track.");
                Vector3 ballPos = _driver.World.GetPool<BallComponent>().Get(newBallEntity).Pos;
                Assert.That(ballPos, Is.EqualTo(rebuilt[0].Pos)
                    .Using(Vector3EqualityComparer.Instance),
                    "The preview ball must stand on the first block of the new track.");

                // The highlight follows the selection: the selected button
                // is tinted differently from the other two.
                var selected = ui.GetModeButton(mode).image;
                var other1 = ui.GetModeButton(
                    mode == GameMode.Easy ? GameMode.Normal : GameMode.Easy).image;
                var other2 = ui.GetModeButton(
                    mode == GameMode.Hard ? GameMode.Normal : GameMode.Hard).image;
                Assert.That(selected.color, Is.Not.EqualTo(other1.color),
                    $"The selected {mode} button must be tinted differently from the first other mode.");
                Assert.That(selected.color, Is.Not.EqualTo(other2.color),
                    $"The selected {mode} button must be tinted differently from the second other mode.");
            }

            // Re-selecting the same mode keeps the track unchanged. Switch
            // to Easy first (the loop above ended on Hard) so the
            // re-selection of Easy is meaningful.
            ui.GetModeButton(GameMode.Easy).onClick.Invoke();
            yield return _driver.WaitForTrackStable();
            yield return null;

            List<GameSessionDriver.BlockSnapshot> before = _driver.GetBlocksSnapshot();
            Assert.That(before, Is.Not.Empty, "The Easy preview track must exist.");

            ui.GetModeButton(GameMode.Easy).onClick.Invoke();
            yield return _driver.WaitForTrackStable();
            yield return null;

            List<GameSessionDriver.BlockSnapshot> after = _driver.GetBlocksSnapshot();
            Assert.That(after, Has.Count.EqualTo(before.Count),
                "Re-selecting the same mode must not regenerate the preview track.");
            for (int i = 0; i < before.Count; i++)
            {
                Assert.That(after[i].Order, Is.EqualTo(before[i].Order),
                    "Block order must be unchanged on a same-mode re-selection.");
                Assert.That(after[i].Pos, Is.EqualTo(before[i].Pos)
                    .Using(Vector3EqualityComparer.Instance),
                    "Block positions must be unchanged on a same-mode re-selection.");
            }
            Assert.That(_driver.Bot.IsWaitingForTap(), Is.True,
                "The preview ball must stay standing on a same-mode re-selection.");

            _driver.AssertNoErrors();
        }

        /// <summary>
        /// Play starts a session on the already-built preview track: the
        /// ball rolls immediately, the preview snapshot is a prefix of the
        /// live track (the track extends from where the preview ended, the
        /// generator cursor is not reset) and the session keeps playing.
        /// </summary>
        [UnityTest]
        public IEnumerator Menu_PlayStartsOnPreviewTrack()
        {
            UseSeed(MenuSeed);
            yield return _driver.LoadToMenu();
            yield return _driver.WaitForTrackStable();

            List<GameSessionDriver.BlockSnapshot> preview = _driver.GetBlocksSnapshot();
            Assert.That(preview, Is.Not.Empty, "A preview track must exist before Play.");

            yield return _driver.PressPlay();

            // The ball rolls immediately (asserted inside PressPlay) and the
            // session plays on the SAME block sequence: the preview snapshot
            // is a prefix of the live track (same order, parts and position
            // per block).
            yield return new WaitForSeconds(1f);

            List<GameSessionDriver.BlockSnapshot> live = _driver.GetBlocksSnapshot();
            Assert.That(live.Count, Is.GreaterThanOrEqualTo(preview.Count),
                "The track must keep extending after Play.");
            for (int i = 0; i < preview.Count; i++)
            {
                Assert.That(live[i].Order, Is.EqualTo(preview[i].Order),
                    "Play must not reset the track: block order is preserved.");
                Assert.That(live[i].Parts, Is.EqualTo(preview[i].Parts),
                    "Play must not regenerate the track: block parts are preserved.");
                Assert.That(live[i].Pos, Is.EqualTo(preview[i].Pos)
                    .Using(Vector3EqualityComparer.Instance),
                    "Play must not regenerate the track: block positions are preserved.");
            }

            // The session must still be playing (no fall on a preserved track).
            Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.Playing),
                "The session must be playing on the preserved preview track.");

            _driver.AssertNoErrors();
        }

        // ---- Pause ----

        /// <summary>
        /// The pause freeze flow: the HUD pause button pauses a Playing
        /// session, the whole simulation freezes (ball, score, level, combo,
        /// block fall timers), taps emitted while paused are ignored, and
        /// Continue resumes the session from the frozen position.
        /// </summary>
        [UnityTest]
        public IEnumerator Pause_FreezeAndContinue()
        {
            UseSeed(PauseSeed);
            yield return _driver.StartSeededSession();

            // Play until at least one block is falling behind the ball, so
            // the freeze also covers fall timers (not only the ball). The
            // bot steers throughout.
            float elapsed = 0f;
            while (elapsed < 10f && Capture().FallingBlocks == 0)
            {
                yield return null;
                elapsed += Time.deltaTime;
                _driver.Bot.Update();
                _driver.AssertSessionPlaying("pre-pause", elapsed, 10f);
            }
            Assert.That(Capture().FallingBlocks, Is.GreaterThan(0),
                "A block must be falling before the freeze check (run setup).");

            yield return _driver.PressPause();

            FreezeSnapshot before = Capture();

            // Frozen window: fall timers and ball do not move; taps do
            // nothing (state, position and direction stay).
            var tapPool = _driver.World.GetPool<TapEventComponent>();
            float frozen = 0f;
            bool tapsEmitted = false;
            while (frozen < FreezeSeconds)
            {
                yield return null;
                frozen += Time.deltaTime;
                if (!tapsEmitted && frozen >= FreezeSeconds * 0.5f)
                {
                    // Taps mid-freeze: they must not turn the ball or
                    // resume the session.
                    for (int i = 0; i < 5; i++)
                        tapPool.Add(_driver.World.NewEntity());
                    tapsEmitted = true;
                }
            }

            FreezeSnapshot after = Capture();
            Assert.That(after.BallPos, Is.EqualTo(before.BallPos)
                .Using(Vector3EqualityComparer.Instance),
                "The ball must not move while paused.");
            Assert.That(after.BallDir, Is.EqualTo(before.BallDir)
                .Using(Vector3EqualityComparer.Instance),
                "The ball direction must not change while paused (taps are ignored).");
            Assert.That(after.Score, Is.EqualTo(before.Score),
                "The score must not grow while paused.");
            Assert.That(after.Level, Is.EqualTo(before.Level),
                "The level must not change while paused.");
            Assert.That(after.ComboValue, Is.EqualTo(before.ComboValue),
                "The combo must not change while paused.");
            Assert.That(after.ComboMax, Is.EqualTo(before.ComboMax),
                "The max combo must not change while paused.");
            Assert.That(after.FallingBlocks, Is.EqualTo(before.FallingBlocks),
                "No block may start or finish falling while paused.");
            Assert.That(after.MaxFallTimer, Is.EqualTo(before.MaxFallTimer),
                "Fall timers must freeze while paused.");
            Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.Paused),
                "Taps while paused must not change the session state.");

            // Continue: the session resumes from the same place. The very
            // frame the test observes has already integrated one frame of
            // movement (coroutines resume after the frame's Update, and the
            // flow + move systems run in it), so the tolerance covers a
            // single frame of travel (~0.09 units at level-1 speed, up to
            // 0.425 on a slow frame), not a play window.
            yield return _driver.PressContinue();

            Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.Playing),
                "The session must keep playing after continue.");
            FreezeSnapshot resumed = Capture();
            Assert.That(resumed.BallPos, Is.EqualTo(before.BallPos)
                .Using(new Vector3EqualityComparer(0.5f)),
                "Continue must resume from the frozen ball position (within one frame of travel).");

            _driver.AssertNoErrors();
        }

        /// <summary>
        /// Exit to Menu from pause and the inert pause toggles: the pause
        /// screen's Menu button fully resets to the menu (the next Play
        /// starts a fresh session), and a PauseToggleEventComponent emitted
        /// outside the Playing/Paused states (Menu, Falling, GameOver) is
        /// ignored.
        /// </summary>
        [UnityTest]
        public IEnumerator Pause_ExitToMenuAndInertToggles()
        {
            UseSeed(PauseSeed);
            yield return _driver.StartSeededSession();

            // Build up some progress with the bot steering, then exit from
            // pause (without steering the ball reaches the end of the
            // straight start segment and falls before the pause).
            float elapsed = 0f;
            while (elapsed < 2f)
            {
                yield return null;
                elapsed += Time.deltaTime;
                _driver.Bot.Update();
                _driver.AssertSessionPlaying("progress phase", elapsed, 2f);
            }
            int scoreBefore = _driver.GetScore();
            Assert.That(scoreBefore, Is.GreaterThanOrEqualTo(1),
                "The ball must have scored before the exit-to-menu check.");

            yield return _driver.PressPause();
            yield return _driver.PressPauseMenu(); // asserts Menu + screens

            // Next Play starts a fresh session from zero progress.
            yield return _driver.PressPlay();
            Assert.That(_driver.GetScore(), Is.LessThanOrEqualTo(1),
                "A session started after exit-to-menu must start from zero progress.");
            Assert.That(_driver.GetCombo().Value, Is.EqualTo(0),
                "A session started after exit-to-menu must start with a zero combo.");
            Assert.That(_driver.GetLevel(), Is.EqualTo(1),
                "A session started after exit-to-menu must start at level 1.");

            // --- Inert toggles outside the session states ---

            var togglePool = _driver.World.GetPool<PauseToggleEventComponent>();

            // The fresh session just started: exit to the menu for the
            // Menu-state toggle check.
            yield return _driver.PressPause();
            yield return _driver.PressPauseMenu();

            // Menu: no session to pause.
            togglePool.Add(_driver.World.NewEntity());
            yield return null;
            Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.Menu),
                "A pause toggle in the Menu state must be ignored.");

            // Start a session and let the ball fall (stop steering).
            yield return _driver.PressPlay();
            elapsed = 0f;
            while (elapsed < FallTimeoutSeconds
                   && _driver.GetSessionState().State == GameState.Playing)
            {
                yield return null;
                elapsed += Time.deltaTime;
            }
            Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.Falling),
                "The ball must fall within the timeout (run setup).");
            var fallingState = _driver.GetSessionState().State;

            // Falling: the toggle must not pause or change anything.
            togglePool.Add(_driver.World.NewEntity());
            yield return null;
            Assert.That(_driver.GetSessionState().State, Is.EqualTo(fallingState),
                "A pause toggle while Falling must be ignored.");

            // Wait out the game-over delay into GameOver.
            elapsed = 0f;
            float delay = _driver.Shared.PresentationConfig.gameOverDelay + 0.5f;
            while (elapsed < delay && _driver.GetSessionState().State == GameState.Falling)
            {
                yield return null;
                elapsed += Time.deltaTime;
            }
            Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.GameOver),
                "The session must reach GameOver after the fall delay.");

            // GameOver: the toggle must not change anything.
            togglePool.Add(_driver.World.NewEntity());
            yield return null;
            Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.GameOver),
                "A pause toggle on the GameOver screen must be ignored.");

            _driver.AssertNoErrors();
        }

        // ---- Results ----

        /// <summary>
        /// The fall → results → Play Again flow: a session where the bot
        /// stops steering leads to a real fall, the results screen shows the
        /// session's final texts, the new-record marker is visible and the
        /// mode's high score is persisted to PlayerPrefs, and Play Again
        /// restarts the same mode with reset progress.
        /// </summary>
        [UnityTest]
        public IEnumerator Results_FallNewRecordAndPlayAgain()
        {
            UseSeed(ResultsSeed);

            // Records are cleared in SetUp: any session score becomes a record.
            yield return PlayThenFall(3f);

            float delay = _driver.Shared.PresentationConfig.gameOverDelay + 0.5f;
            yield return WaitState(GameState.GameOver, delay);
            AssertResultsTexts();

            var ui = _driver.Shared.Ui;
            Assert.That(ui.NewRecordText, Is.Not.Null, "The new-record marker must exist.");
            Assert.That(ui.NewRecordText.gameObject.activeSelf, Is.True,
                "The new-record marker must be visible on a beaten record.");
            Assert.That(ui.FinalHighScoreText.text, Is.EqualTo($"Record: {_fallScore}"),
                "The results record must show the new record (the session score).");
            Assert.That(ui.FinalScoreText.text, Is.EqualTo($"Score: {_driver.GetScore()}"),
                "The results score text must show the session score.");

            int saved = PlayerPrefs.GetInt(
                PrefsHelper.HighScoreKey(_driver.GetSessionState().Mode), -1);
            Assert.That(saved, Is.EqualTo(_fallScore),
                "The mode's high score in PlayerPrefs must equal the session score.");

            // Play Again: a new Playing session of the same mode with reset
            // progress; the results screen hides and the HUD is shown.
            yield return _driver.PressPlayAgain(); // asserts Playing, same mode, HUD shown

            Assert.That(_driver.GetCombo().Value, Is.EqualTo(0),
                "Play Again must reset the combo.");
            Assert.That(_driver.GetLevel(), Is.EqualTo(1),
                "Play Again must reset the level.");
            yield return new WaitForSeconds(1f);
            Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.Playing),
                "The restarted session must keep playing.");

            _driver.AssertNoErrors();
        }

        /// <summary>
        /// The not-beaten record and the results exit flow: with a
        /// pre-seeded unbeatable high score the new-record marker stays
        /// hidden and the stored record is kept; taps emitted while the
        /// session is Falling do not skip or restart the results screen; the
        /// results Menu button returns to the mode selection screen and the
        /// next Play starts a fresh session.
        /// </summary>
        [UnityTest]
        public IEnumerator Results_NotBeatenTapsAndMenuButton()
        {
            UseSeed(ResultsSeed);

            // Pre-seed an unbeatable record for the test mode.
            GameSessionDriver.SeedHighScore(GameMode.Normal, UnbeatableRecord);

            yield return PlayThenFall(3f);

            // Taps every frame during the whole Falling window: they must
            // not accumulate and must not restart the session the frame the
            // results screen appears.
            var tapPool = _driver.World.GetPool<TapEventComponent>();
            float elapsed = 0f;
            float delay = _driver.Shared.PresentationConfig.gameOverDelay + 0.5f;
            while (elapsed < delay && _driver.GetSessionState().State == GameState.Falling)
            {
                tapPool.Add(_driver.World.NewEntity());
                yield return null;
                elapsed += Time.deltaTime;
            }

            yield return WaitState(GameState.GameOver, delay);
            AssertResultsTexts();

            // The results screen stays open after the taps; no restart.
            yield return new WaitForSeconds(0.5f);
            Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.GameOver),
                "Taps while falling must not restart the session.");

            // Not-beaten record: the marker is hidden, the stored record is
            // kept and unchanged.
            var ui = _driver.Shared.Ui;
            Assert.That(ui.NewRecordText.gameObject.activeSelf, Is.False,
                "The new-record marker must be hidden when the record is not beaten.");
            Assert.That(ui.FinalHighScoreText.text, Is.EqualTo($"Record: {UnbeatableRecord}"),
                "The results record must show the stored record.");
            int saved = PlayerPrefs.GetInt(
                PrefsHelper.HighScoreKey(_driver.GetSessionState().Mode), -1);
            Assert.That(saved, Is.EqualTo(UnbeatableRecord),
                "The stored record must be unchanged when not beaten.");

            // The results Menu button: back to the mode selection screen.
            yield return _driver.PressResultsMenu(); // asserts Menu + screens

            // The next Play starts a fresh session.
            yield return _driver.PressPlay();
            Assert.That(_driver.GetScore(), Is.LessThanOrEqualTo(1),
                "A session started from the menu after a run must start from zero progress.");

            _driver.AssertNoErrors();
        }
    }
}
