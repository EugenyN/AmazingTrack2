using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace AmazingTrack.Tests.PlayMode
{
    /// <summary>
    /// End-to-end gameplay test: a seeded autopilot session started through
    /// the shared <see cref="GameSessionDriver"/> (real menu flow) plays for
    /// the full run duration at normal time scale by emitting the game's
    /// official input events (TapEventComponent / JumpEventComponent) into
    /// the ECS world. The test passes when the session is still Playing at
    /// the end, the score reached the configured minimum and no errors or
    /// exceptions were logged.
    /// </summary>
    [Timeout(120000)]
    public class GameplayBotEndToEndTests
    {
        /// <summary>Track generator seed: the bot run is reproducible.</summary>
        private const int Seed = 12345;

        /// <summary>
        /// Game mode the bot plays: switch here to test other modes. The
        /// default menu mode is Normal; any other value is selected through
        /// the real mode buttons before Play. Note: MinScore and the bot's
        /// decision tuning are mode-specific (part counts, hole chances and
        /// typical scores differ).
        /// </summary>
        private const GameMode TestMode = GameMode.Normal;

        /// <summary>
        /// Minimum score the bot must reach in the full run: the lowest
        /// seeded-run score (579 across three runs on seed 12345: 579, 579,
        /// 589) minus a safety margin for decision-timing variance.
        /// </summary>
        private const int MinScore = 450;

        /// <summary>Full run duration, seconds of game time.</summary>
        private const float RunDuration = 60f;

        private GameSessionDriver _driver;

        [SetUp]
        public void SetUp()
        {
            GameSessionDriver.ResetHighScoreRecords();
            _driver = new GameSessionDriver(Seed, TestMode);
        }

        [TearDown]
        public void TearDown()
        {
            GameSessionDriver.ClearForcedSeed();
        }

        [UnityTest]
        public IEnumerator GameplayBot_Survives60Seconds_WithMinScore()
        {
            // ---- Phase 0: menu entry through the real UI flow. ----
            yield return _driver.StartSeededSession();

            try
            {
                // ---- Phase 2: the bot drives the session (the ball already
                // rolls; the bot's taps toggle the direction). ----
                float elapsed = 0f;
                while (elapsed < RunDuration)
                {
                    yield return null;
                    elapsed += Time.deltaTime;

                    // No string formatting on the happy path: interpolated
                    // strings allocate every frame for nothing.
                    if (_driver.GetSessionState().State != GameState.Playing)
                        _driver.AssertSessionPlaying("run", elapsed, RunDuration);

                    _driver.Bot.Update();
                }

                // ---- Phase 3: final asserts. ----
                Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.Playing),
                    "Bot must survive the whole run.");

                int finalScore = _driver.GetScore();
                Debug.Log($"[GameplayBotE2E] Run finished: finalScore={finalScore}, " +
                          $"minScore={MinScore}, loggedErrors={_driver.ErrorCount}.");
                Assert.That(finalScore, Is.GreaterThanOrEqualTo(MinScore),
                    $"Score {finalScore} must reach the minimum {MinScore}.");

                _driver.AssertNoErrors();
            }
            finally
            {
                _driver.StopErrorCapture();
            }
        }
    }
}
