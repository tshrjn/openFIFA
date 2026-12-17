namespace OpenFifa.Core
{
    /// <summary>
    /// Everything a single-player difficulty level configures. Difficulty scales purely through tactical AI
    /// intelligence (<see cref="TeamAIDifficultyLadder"/>) with zero stat inflation, zero goalkeeper sabotage,
    /// constant competent human teammates (0.70), and user-consistent assist defaults.
    /// </summary>
    public readonly struct SinglePlayerDifficultyProfile
    {
        public readonly TeamAIDifficultyLevel Level;
        /// <summary>Ladder entry (opponent theta, teammate theta, reaction bonus).</summary>
        public readonly TeamAIDifficultyProfile Ladder;
        /// <summary>Added to the AI keeper's GkReflexes and GkDiving (1-99 scale) before kick-off.</summary>
        public readonly int OpponentKeeperReflexDelta;
        /// <summary>Added to the human team's keeper GkReflexes and GkDiving (the human never controls the keeper).</summary>
        public readonly int HumanKeeperReflexDelta;
        /// <summary>Reserved rating delta (always 0 in pure-tactical ladder; never inflates AI outfield stats).</summary>
        public readonly int OpponentOutfieldDelta;
        /// <summary>Reserved finishing delta (always 0 in pure-tactical ladder; never handicaps or inflates finishing).</summary>
        public readonly int OpponentFinishingDelta;
        /// <summary>Pass aim assist 0 (manual) .. 1 (fully assisted), fed to <see cref="ControlSettings.AssistLevel"/>.</summary>
        public readonly float PassAssist;
        /// <summary>Shot aim assist 0..1 for <see cref="AimAssist.ShotTarget"/>.</summary>
        public readonly float ShotAssist;
        /// <summary>Switch to the receiver when a pass reaches a teammate.</summary>
        public readonly bool AutoSwitchOnReception;
        /// <summary>On defence, auto-switch to the best interceptor when the controlled player is this far from the ball (m). 0 = off.</summary>
        public readonly float AutoSwitchDefenceDistance;

        public SinglePlayerDifficultyProfile(TeamAIDifficultyLevel level, TeamAIDifficultyProfile ladder,
            int opponentKeeperReflexDelta, int humanKeeperReflexDelta, float passAssist,
            float shotAssist, bool autoSwitchOnReception, float autoSwitchDefenceDistance, int opponentOutfieldDelta = 0,
            int opponentFinishingDelta = 0)
        {
            OpponentFinishingDelta = opponentFinishingDelta;
            OpponentOutfieldDelta = opponentOutfieldDelta;
            Level = level;
            Ladder = ladder;
            OpponentKeeperReflexDelta = opponentKeeperReflexDelta;
            HumanKeeperReflexDelta = humanKeeperReflexDelta;
            PassAssist = passAssist;
            ShotAssist = shotAssist;
            AutoSwitchOnReception = autoSwitchOnReception;
            AutoSwitchDefenceDistance = autoSwitchDefenceDistance;
        }

        public float OpponentTheta => Ladder.OpponentTheta;
        public float TeammateTheta => Ladder.TeammateTheta;
        public string DisplayName => TeamAIDifficultyLadder.DisplayName(Level);
    }

    /// <summary>Per-level table for <see cref="SinglePlayerDifficultyProfile"/>.</summary>
    public static class SinglePlayerDifficulty
    {
        //                                         Beg   Ama   Semi  Pro   WC    Leg   Ult
        // 100% pure tactical difficulty on ALL 7 tiers: zero human-GK sabotage, zero AI stat nerfs/buffs, constant
        // user pass/shot assists (decoupled from difficulty), and constant competent human teammates (0.70).
        private static readonly int[] OppKeeper = { 0, 0, 0, 0, 0, 0, 0 };
        private static readonly int[] HumanKeeper = { 0, 0, 0, 0, 0, 0, 0 };
        private static readonly int[] OppFinishing = { 0, 0, 0, 0, 0, 0, 0 };
        private static readonly float[] PassAssists = { 0.70f, 0.70f, 0.70f, 0.70f, 0.70f, 0.70f, 0.70f };
        private static readonly float[] ShotAssists = { 0.65f, 0.65f, 0.65f, 0.65f, 0.65f, 0.65f, 0.65f };
        private static readonly float[] DefenceSwitch = { 0f, 0f, 0f, 0f, 0f, 0f, 0f };
        private static readonly int[] OppOutfield = { 0, 0, 0, 0, 0, 0, 0 };

        public static SinglePlayerDifficultyProfile For(TeamAIDifficultyLevel level)
        {
            var ladder = TeamAIDifficultyLadder.For(level);
            int i = (int)ladder.Level;
            return new SinglePlayerDifficultyProfile(ladder.Level, ladder, OppKeeper[i], HumanKeeper[i],
                PassAssists[i], ShotAssists[i], true, DefenceSwitch[i], OppOutfield[i], OppFinishing[i]);
        }
    }
}
