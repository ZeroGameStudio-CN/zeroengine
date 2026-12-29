using NUnit.Framework;
using ZeroEngine.Multiplayer.Combat;
using ZeroEngine.Multiplayer.Motion;

namespace ZeroEngine.Multiplayer.Combat.Tests
{
    public class ArenaMatchRulesetTests
    {
        private static readonly SessionTimingProfile Timing50Hz = SessionTimingProfile.Create50HzAction();

        [Test]
        public void Duel1v1_PreparationLocksEarly_PlaysBO3_AndRematchesToPreparation()
        {
            var defaultLoadout = new ArenaSeatLoadoutSelection("Primary_Glock_0", "Secondary_Revolver_L0", "Yue");
            var rules = new ArenaMatchRuleset(
                Timing50Hz,
                seatCount: 2,
                mode: ArenaMatchMode.Duel1v1,
                format: DuelMatchFormat.BestOf3,
                maxHealth: 100,
                preparationDurationSeconds: 20.0,
                roundDurationSeconds: 90.0,
                interRoundDelaySeconds: 2.0,
                countdownDurationSeconds: 3.0,
                defaultLoadout: defaultLoadout);

            rules.StartMatch(100u);
            Assert.AreEqual(ArenaMatchPhase.Preparation, rules.Phase);
            Assert.AreEqual(20.0, rules.GetRemainingPreparationSeconds(100u), 1e-4);

            // Seat 0 picks Katana + Kunai and locks.
            Assert.IsTrue(rules.TrySetSeatLoadout(0, new ArenaSeatLoadoutSelection("Katana_HS_L0", "Kunai", "Yue"), lockReady: true, authorityTick: 120u));
            Assert.AreEqual(ArenaMatchPhase.Preparation, rules.Phase);
            Assert.AreEqual(0b01, rules.GetLoadoutLockedMask());

            // Seat 1 picks Bow + ShieldBattery and locks -> immediately advances to Countdown!
            Assert.IsTrue(rules.TrySetSeatLoadout(1, new ArenaSeatLoadoutSelection("Bow_L0", "Secondary_ShieldBattery_L0", "Lin"), lockReady: true, authorityTick: 150u));
            Assert.AreEqual(ArenaMatchPhase.Countdown, rules.Phase);
            Assert.AreEqual("Katana_HS_L0", rules.GetSeatLoadout(0).PrimaryWeaponId);
            Assert.AreEqual("Bow_L0", rules.GetSeatLoadout(1).PrimaryWeaponId);

            // Countdown -> Active
            uint activeTick = 150u + rules.CountdownTicks;
            Assert.IsTrue(rules.Tick(activeTick));
            Assert.AreEqual(ArenaMatchPhase.Active, rules.Phase);

            // Round 1: Seat 0 KOs Seat 1
            Assert.IsTrue(rules.TryReportSeatHealth(1, 0, activeTick + 50u, attackerSeat: 0));
            Assert.IsTrue(rules.Tick(activeTick + 50u));
            Assert.AreEqual(ArenaMatchPhase.RoundEnded, rules.Phase);
            Assert.AreEqual(0, rules.LastRoundWinnerSeat);
            Assert.AreEqual(1, rules.GetSeatKills(0));
            Assert.AreEqual(1, rules.GetSeatDeaths(1));
            Assert.AreEqual(1, rules.GetTeamRoundWins(0));

            // Inter-round delay -> Round 2 Countdown -> Active
            uint r2Start = activeTick + 50u + rules.InterRoundDelayTicks;
            Assert.IsTrue(rules.Tick(r2Start));
            Assert.AreEqual(ArenaMatchPhase.Countdown, rules.Phase);
            Assert.AreEqual(2, rules.RoundNumber);

            uint r2Active = r2Start + rules.CountdownTicks;
            Assert.IsTrue(rules.Tick(r2Active));
            Assert.AreEqual(ArenaMatchPhase.Active, rules.Phase);

            // Round 2: Simultaneous Double KO -> draw, neither wins match
            Assert.IsTrue(rules.TryReportSeatHealth(0, 0, r2Active + 30u, attackerSeat: 1));
            Assert.IsTrue(rules.TryReportSeatHealth(1, 0, r2Active + 30u, attackerSeat: 0));
            Assert.IsTrue(rules.Tick(r2Active + 30u));
            Assert.AreEqual(ArenaMatchPhase.RoundEnded, rules.Phase);
            Assert.AreEqual(DuelRoundOutcomeReason.DoubleKnockout, rules.LastOutcomeReason);
            Assert.AreEqual(ArenaMatchRuleset.NoWinner, rules.LastRoundWinnerSeat);

            // Round 3: Seat 0 wins match (2-0)
            uint r3Start = r2Active + 30u + rules.InterRoundDelayTicks;
            Assert.IsTrue(rules.Tick(r3Start));
            uint r3Active = r3Start + rules.CountdownTicks;
            Assert.IsTrue(rules.Tick(r3Active));
            Assert.IsTrue(rules.TryReportSeatHealth(1, 0, r3Active + 20u, attackerSeat: 0));
            Assert.IsTrue(rules.Tick(r3Active + 20u));
            Assert.AreEqual(ArenaMatchPhase.MatchEnded, rules.Phase);
            Assert.AreEqual(0, rules.MatchWinnerSeat);

            // Mutual rematch returns to Preparation so players can swap weapons!
            Assert.IsTrue(rules.TrySetRematchVote(0, rules.MatchEpoch, true));
            Assert.IsFalse(rules.TryCommitRematch(r3Active + 30u));
            Assert.IsTrue(rules.TrySetRematchVote(1, rules.MatchEpoch, true));
            Assert.IsTrue(rules.TryCommitRematch(r3Active + 40u));
            Assert.AreEqual(ArenaMatchPhase.Preparation, rules.Phase);
            Assert.AreEqual(1, rules.RoundNumber);
            Assert.AreEqual(0, rules.GetLoadoutLockedMask());
        }

        [Test]
        public void TeamDeathmatch_2v2_EliminatesOnlyWhenWholeTeamFalls_AndResolvesTimeoutByTeamHpSum()
        {
            var rules = new ArenaMatchRuleset(
                Timing50Hz,
                seatCount: 4,
                mode: ArenaMatchMode.TeamDeathmatch,
                format: DuelMatchFormat.BestOf3,
                maxHealth: 100,
                preparationDurationSeconds: 10.0,
                roundDurationSeconds: 30.0,
                interRoundDelaySeconds: 1.0,
                countdownDurationSeconds: 2.0);

            // Default teams: seats 0,2 -> team 0; seats 1,3 -> team 1
            Assert.AreEqual(0, rules.GetTeamId(0));
            Assert.AreEqual(1, rules.GetTeamId(1));
            Assert.AreEqual(0, rules.GetTeamId(2));
            Assert.AreEqual(1, rules.GetTeamId(3));

            rules.StartMatch(10u);
            // Preparation timer auto-locks all seats
            uint prepEnd = 10u + rules.PreparationTicks;
            Assert.IsTrue(rules.Tick(prepEnd));
            Assert.AreEqual(ArenaMatchPhase.Countdown, rules.Phase);
            Assert.AreEqual(0b1111, rules.GetLoadoutLockedMask());

            uint activeTick = prepEnd + rules.CountdownTicks;
            Assert.IsTrue(rules.Tick(activeTick));

            // Kill Seat 1 (Team 1 still has Seat 3 alive -> round continues!)
            Assert.IsTrue(rules.TryReportSeatHealth(1, 0, activeTick + 10u, attackerSeat: 0));
            Assert.IsFalse(rules.Tick(activeTick + 10u));
            Assert.AreEqual(ArenaMatchPhase.Active, rules.Phase);

            // Kill Seat 3 -> Team 0 wins round 1!
            Assert.IsTrue(rules.TryReportSeatHealth(3, 0, activeTick + 20u, attackerSeat: 2));
            Assert.IsTrue(rules.Tick(activeTick + 20u));
            Assert.AreEqual(ArenaMatchPhase.RoundEnded, rules.Phase);
            Assert.AreEqual(0, rules.LastRoundWinnerTeam);
            Assert.AreEqual(1, rules.GetTeamRoundWins(0));

            // Round 2 timeout: Team 1 has higher HP sum (90+90=180 vs 50+50=100)
            uint r2Start = activeTick + 20u + rules.InterRoundDelayTicks;
            Assert.IsTrue(rules.Tick(r2Start));
            uint r2Active = r2Start + rules.CountdownTicks;
            Assert.IsTrue(rules.Tick(r2Active));
            rules.TryReportSeatHealth(0, 50, r2Active + 5u);
            rules.TryReportSeatHealth(2, 50, r2Active + 5u);
            rules.TryReportSeatHealth(1, 90, r2Active + 5u);
            rules.TryReportSeatHealth(3, 90, r2Active + 5u);
            Assert.IsTrue(rules.Tick(r2Active + rules.RoundDurationTicks));
            Assert.AreEqual(DuelRoundOutcomeReason.TimeoutHealthAdvantage, rules.LastOutcomeReason);
            Assert.AreEqual(1, rules.LastRoundWinnerTeam);
        }

        [Test]
        public void FreeForAll_8Players_DisconnectDoesNotFreezeArena_LastSurvivorWins()
        {
            var rules = new ArenaMatchRuleset(
                Timing50Hz,
                seatCount: 8,
                mode: ArenaMatchMode.FreeForAll,
                format: DuelMatchFormat.BestOf1,
                maxHealth: 100,
                preparationDurationSeconds: 0.0,
                roundDurationSeconds: 60.0,
                countdownDurationSeconds: 1.0);

            Assert.IsFalse(rules.PauseOnDisconnect);
            rules.StartMatch(1u);
            Assert.AreEqual(ArenaMatchPhase.Countdown, rules.Phase);
            uint activeTick = 1u + rules.CountdownTicks;
            Assert.IsTrue(rules.Tick(activeTick));
            Assert.AreEqual(ArenaMatchPhase.Active, rules.Phase);

            // Seat 7 disconnects mid-round -> arena does NOT pause!
            Assert.IsTrue(rules.TryRecordDisconnect(7, new DuelSeatReconnectSnapshot(rules.MatchEpoch, rules.RoundEpoch, 80f, 0f, 100f, false, 1f, 0f), 30.0, activeTick + 5u));
            Assert.AreEqual(ArenaMatchPhase.Active, rules.Phase);
            Assert.IsTrue(rules.IsSeatEliminated(7));

            // Eliminate seats 1..6; Seat 0 is last survivor -> wins match!
            for (byte s = 1; s <= 6; s++)
                rules.TryReportSeatHealth(s, 0, activeTick + 10u + s, attackerSeat: 0);

            Assert.IsTrue(rules.Tick(activeTick + 20u));
            Assert.AreEqual(ArenaMatchPhase.MatchEnded, rules.Phase);
            Assert.AreEqual(0, rules.MatchWinnerSeat);
            Assert.AreEqual(6, rules.GetSeatKills(0));
        }
    }
}
