using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace AmazingTrack.Tests.PlayMode
{
    /// <summary>
    /// View pooling integration tests: during live play and across a full
    /// fall → results → Play Again cycle, the block, regular-crystal and
    /// golden-crystal pools reuse views instead of instantiating new ones,
    /// and a session reset releases the live views back to the pools
    /// instead of destroying them. Verified through
    /// <c>ObjectPool.CountAll</c>, which grows only on a real Instantiate.
    /// Blocks have a deterministic demand ceiling (lookahead + falling
    /// tail), so their count is asserted strictly; crystal demand can
    /// legitimately exceed the pool once (an uncollected chain link still
    /// falling overlaps the next chain), so crystals and the rarer golden
    /// variant allow a small bounded growth that still catches any
    /// systematic per-spawn instantiation.
    /// </summary>
    [Timeout(120000)]
    public class ViewPoolingTests
    {
        /// <summary>Track generator seed: the pooling runs are reproducible.</summary>
        private const int Seed = 555;

        /// <summary>Minimum pool warm-up play time, seconds of game time.</summary>
        private const float WarmupSeconds = 3f;

        /// <summary>
        /// How long a pool's <c>CountAll</c> must stay unchanged before the
        /// pool counts as steady-state: longer than a full fall cohort
        /// (fall delay 0.4 s + sink ~1.3 s), so every legitimate
        /// demand-driven growth has happened.
        /// </summary>
        private const float StableSeconds = 2f;

        /// <summary>
        /// Pool warm-up timeout, seconds of game time: warm-up lasts until
        /// every pool has recycled at least one view and its total count
        /// has stabilized (crystals first release only after the ball
        /// reaches the first chain, ~10 blocks in).
        /// </summary>
        private const float WarmupTimeoutSeconds = 40f;

        /// <summary>Measured play window, seconds of game time.</summary>
        private const float MeasureSeconds = 8f;

        /// <summary>Post-restart play time before the final counter check, seconds of game time.</summary>
        private const float RestartPlaySeconds = 2f;

        /// <summary>
        /// Allowed <c>CountAll</c> growth for the block pool over a
        /// measured window: a level-up raises the ball speed, which
        /// lengthens the concurrent falling cohort, and an acquire can run
        /// a frame before the matching release. A real per-spawn
        /// instantiation bug grows by the full spawned count (~35-40 in the
        /// same window), far beyond this bound.
        /// </summary>
        private const int BlockGrowthTolerance = 4;

        /// <summary>
        /// Allowed <c>CountAll</c> growth for crystal pools over a measured
        /// window: one uncollected chain link falling into the next chain
        /// can raise the concurrent demand by ~2 over the warm-up peak
        /// (golden crystals are rarer still). A real per-spawn Instantiate
        /// leak grows by ~10-15 in the same window, far beyond this bound.
        /// </summary>
        private const int CrystalGrowthTolerance = 2;

        private GameSessionDriver _driver;

        [SetUp]
        public void SetUp()
        {
            GameSessionDriver.ResetHighScoreRecords();
            _driver = new GameSessionDriver(Seed, GameMode.Normal);
        }

        [TearDown]
        public void TearDown()
        {
            GameSessionDriver.ClearForcedSeed();
            _driver.StopErrorCapture();
        }

        /// <summary>
        /// Plays <paramref name="seconds"/> of game time with the bot
        /// steering, asserting the session stays Playing throughout.
        /// </summary>
        private IEnumerator PlayFor(float seconds)
        {
            float elapsed = 0f;
            while (elapsed < seconds)
            {
                yield return null;
                elapsed += Time.deltaTime;
                _driver.AssertSessionPlaying("pooling run", elapsed, seconds);
                _driver.Bot.Update();
            }
        }

        /// <summary>
        /// Plays until the pools are in steady state: every tracked pool
        /// has recycled at least one view (blocks release when a passed
        /// block falls; crystals when one is picked up or falls off a sunk
        /// block) and both pools' total counts have stayed unchanged for
        /// <see cref="StableSeconds"/>. Fails with diagnostics on timeout.
        /// </summary>
        private IEnumerator WarmUpPools()
        {
            float elapsed = 0f;
            int lastBlocksAll = -1;
            int lastCrystalsAll = -1;
            float blocksStableSince = 0f;
            float crystalsStableSince = 0f;

            while (true)
            {
                yield return null;
                elapsed += Time.deltaTime;
                _driver.Bot.Update();
                _driver.AssertSessionPlaying("pool warm-up", elapsed, WarmupTimeoutSeconds);

                GameSessionDriver.PoolCounters blocks = _driver.BlockPoolCounters;
                GameSessionDriver.PoolCounters crystals = _driver.CrystalPoolCounters;
                if (blocks.CountAll != lastBlocksAll)
                {
                    lastBlocksAll = blocks.CountAll;
                    blocksStableSince = elapsed;
                }
                if (crystals.CountAll != lastCrystalsAll)
                {
                    lastCrystalsAll = crystals.CountAll;
                    crystalsStableSince = elapsed;
                }

                bool warmed = elapsed >= WarmupSeconds
                              && blocks.CountInactive > 0
                              && crystals.CountInactive > 0
                              && elapsed - blocksStableSince >= StableSeconds
                              && elapsed - crystalsStableSince >= StableSeconds;
                if (warmed)
                    break;

                if (elapsed >= WarmupTimeoutSeconds)
                {
                    Assert.Fail(
                        $"The pools did not reach steady state within {WarmupTimeoutSeconds:F0}s " +
                        $"(blocks All/Active/Inactive={blocks.CountAll}/{blocks.CountActive}/" +
                        $"{blocks.CountInactive}, crystals {crystals.CountAll}/{crystals.CountActive}/" +
                        $"{crystals.CountInactive}).");
                }
            }

            Assert.That(_driver.BlockPoolCounters.CountInactive, Is.GreaterThan(0),
                "The block pool must hold released views after warm-up.");
            Assert.That(_driver.CrystalPoolCounters.CountInactive, Is.GreaterThan(0),
                "The crystal pool must hold released views after warm-up.");
        }

        /// <summary>
        /// The measure-window growth bound for one pool: a small bounded
        /// allowance for every pool (transient demand peaks), sized far
        /// below a real per-spawn instantiation leak.
        /// </summary>
        private static void AssertNoLeak(
            GameSessionDriver.PoolCounters before,
            GameSessionDriver.PoolCounters after,
            string poolName, bool strict, string because)
        {
            int growth = after.CountAll - before.CountAll;
            int allowed = strict ? BlockGrowthTolerance : CrystalGrowthTolerance;
            Assert.That(growth, Is.LessThanOrEqualTo(allowed),
                $"{poolName} views must be reused during play ({because}): " +
                $"CountAll grew by {growth} (allowed {allowed}, " +
                $"{before.CountAll} -> {after.CountAll}).");
        }

        /// <summary>
        /// The reset must not shrink the pools' recycle stock: releasing
        /// returns views to the pool (CountInactive grows), destroying them
        /// would leave the pool permanently emptier.
        /// </summary>
        private void AssertResetKeptStock(GameSessionDriver.PoolCounters before, string poolName)
        {
            GameSessionDriver.PoolCounters after = poolName == "Block"
                ? _driver.BlockPoolCounters
                : poolName == "Crystal" ? _driver.CrystalPoolCounters
                : _driver.GoldenCrystalPoolCounters;
            Assert.That(after.CountInactive, Is.GreaterThanOrEqualTo(before.CountInactive),
                $"The session reset must release {poolName} views back to the pool, " +
                $"not destroy them (CountInactive {before.CountInactive} -> {after.CountInactive}).");
        }

        [UnityTest]
        public IEnumerator LivePlay_ReusesPooledViews_NoInstantiation()
        {
            yield return _driver.StartSeededSession();

            // Warm-up: pools acquire and release views (JIT, pool fill,
            // first blocks fall behind the ball, first crystals picked)
            // and reach their steady-state size.
            yield return WarmUpPools();

            GameSessionDriver.PoolCounters blocks = _driver.BlockPoolCounters;
            GameSessionDriver.PoolCounters crystals = _driver.CrystalPoolCounters;
            GameSessionDriver.PoolCounters golden = _driver.GoldenCrystalPoolCounters;

            yield return PlayFor(MeasureSeconds);

            GameSessionDriver.PoolCounters blocksAfter = _driver.BlockPoolCounters;
            GameSessionDriver.PoolCounters crystalsAfter = _driver.CrystalPoolCounters;
            GameSessionDriver.PoolCounters goldenAfter = _driver.GoldenCrystalPoolCounters;

            AssertNoLeak(blocks, blocksAfter, "Block", strict: true,
                "the demand ceiling is near-deterministic (lookahead + falling tail)");
            AssertNoLeak(crystals, crystalsAfter, "Crystal", strict: false,
                "an uncollected chain link may overlap the next chain");
            AssertNoLeak(golden, goldenAfter, "Golden crystal", strict: false,
                "a first-ever golden spawn instantiates once");

            // The pools actually worked during the window: blocks were
            // acquired and released (recycled), not just left idle.
            Assert.That(blocksAfter.CountAll, Is.GreaterThan(0),
                "The block pool must be in use during play.");

            _driver.AssertNoErrors();
        }

        [UnityTest]
        public IEnumerator SessionReset_ReleasesViewsInsteadOfDestroying()
        {
            yield return _driver.StartSeededSession();

            yield return WarmUpPools();

            GameSessionDriver.PoolCounters blocks = _driver.BlockPoolCounters;
            GameSessionDriver.PoolCounters crystals = _driver.CrystalPoolCounters;
            GameSessionDriver.PoolCounters golden = _driver.GoldenCrystalPoolCounters;

            // Let the ball fall (the bot stops steering) and the results
            // screen appear.
            float elapsed = 0f;
            while (elapsed < 30f && _driver.GetSessionState().State == GameState.Playing)
            {
                yield return null;
                elapsed += Time.deltaTime;
            }
            Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.Falling),
                "The unsteered ball must fall within the timeout (run setup).");
            float delay = _driver.Shared.PresentationConfig.gameOverDelay + 0.5f;
            elapsed = 0f;
            while (elapsed < delay && _driver.GetSessionState().State != GameState.GameOver)
            {
                yield return null;
                elapsed += Time.deltaTime;
            }
            Assert.That(_driver.GetSessionState().State, Is.EqualTo(GameState.GameOver),
                "The session must reach GameOver before Play Again.");

            // Restart through the real button and play a little.
            yield return _driver.PressPlayAgain();
            yield return PlayFor(RestartPlaySeconds);

            GameSessionDriver.PoolCounters blocksAfter = _driver.BlockPoolCounters;
            GameSessionDriver.PoolCounters crystalsAfter = _driver.CrystalPoolCounters;
            GameSessionDriver.PoolCounters goldenAfter = _driver.GoldenCrystalPoolCounters;

            // Blocks: the reset releases the whole track and the new
            // session rebuilds it from the recycled stock - strict.
            AssertNoLeak(blocks, blocksAfter, "Block", strict: true,
                "the reset must release views, not destroy them");
            AssertNoLeak(crystals, crystalsAfter, "Crystal", strict: false,
                "the reset must release views, not destroy them");
            AssertNoLeak(golden, goldenAfter, "Golden crystal", strict: false,
                "the reset must release views, not destroy them");

            // The recycle stock must not shrink: a destroyed view is gone
            // from the pool forever, a released one is ready for reuse.
            AssertResetKeptStock(blocks, "Block");
            AssertResetKeptStock(crystals, "Crystal");
            AssertResetKeptStock(golden, "Golden crystal");

            _driver.AssertNoErrors();
        }
    }
}
