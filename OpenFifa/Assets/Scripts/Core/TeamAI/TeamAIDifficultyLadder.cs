namespace OpenFifa.Core
{
    /// <summary>
    /// Single-player difficulty levels, a seven-step ladder like modern football games.
    /// </summary>
    public enum TeamAIDifficultyLevel
    {
        Beginner = 0,
        Amateur = 1,
        SemiPro = 2,
        Professional = 3,
        WorldClass = 4,
        Legendary = 5,
        Ultimate = 6
    }

    /// <summary>
    /// What a difficulty level means for a single-player match against the AI.
    /// OpponentTheta drives the opposing team AI; TeammateTheta drives the human's AI teammates, which stay at a
    /// constant competent 0.70 across all 7 tiers so higher difficulties never sabotage the user's own teammates.
    /// OpponentReactionBonus is extra sharpness for the top levels (subtracted from reaction delay).
    /// Every value moves one way with the level (see SinglePlayerSessionTests for the measured 7-level ordering).
    /// </summary>
    public readonly struct TeamAIDifficultyProfile
    {
        public readonly TeamAIDifficultyLevel Level;
        public readonly float OpponentTheta;
        public readonly float TeammateTheta;
        public readonly float OpponentReactionBonus;

        public TeamAIDifficultyProfile(TeamAIDifficultyLevel level, float opponentTheta, float teammateTheta,
            float opponentReactionBonus)
        {
            Level = level;
            OpponentTheta = opponentTheta;
            TeammateTheta = teammateTheta;
            OpponentReactionBonus = opponentReactionBonus;
        }

        /// <summary>Opponent AI difficulty, with <see cref="OpponentReactionBonus"/> applied to the reaction delay.</summary>
        public TeamAIDifficulty OpponentDifficulty => new TeamAIDifficulty(OpponentTheta, OpponentReactionBonus);
        public TeamAIDifficulty TeammateDifficulty => new TeamAIDifficulty(TeammateTheta);
    }

    /// <summary>
    /// Maps each difficulty level to team AI parameters. Values are starting points for playtest tuning.
    /// </summary>
    public static class TeamAIDifficultyLadder
    {
        public const int LevelCount = 7;

        // Pure tactical separation across all 7 tiers: human teammates ALWAYS remain at a constant competent 0.66f
        // across every tier (zero hidden teammate nerf, strictly >= 0.64), while opposing team AI scales smoothly
        // from Beginner (0.03) through Professional (0.62) to Ultimate (1.00) in tactical reading, reaction latency,
        // press coordination, and passing-lane coverage so AI possession & GD separate cleanly across all 7 tiers.
        private static readonly float[] OpponentThetas = { 0.00f, 0.20f, 0.49f, 0.67f, 0.80f, 0.880f, 1.00f };
        private static readonly float[] TeammateThetas = { 0.66f, 0.66f, 0.66f, 0.66f, 0.66f, 0.66f, 0.66f };
        private static readonly float[] ReactionBonuses = { 0f, 0f, 0f, 0f, 0.006f, 0.022f, 0.095f };

        public static TeamAIDifficultyProfile For(TeamAIDifficultyLevel level)
        {
            int i = (int)level;
            if (i < 0) i = 0;
            if (i >= LevelCount) i = LevelCount - 1;
            return new TeamAIDifficultyProfile((TeamAIDifficultyLevel)i, OpponentThetas[i], TeammateThetas[i],
                ReactionBonuses[i]);
        }

        public static string DisplayName(TeamAIDifficultyLevel level)
        {
            switch (level)
            {
                case TeamAIDifficultyLevel.Beginner: return "Beginner";
                case TeamAIDifficultyLevel.Amateur: return "Amateur";
                case TeamAIDifficultyLevel.SemiPro: return "Semi-Pro";
                case TeamAIDifficultyLevel.Professional: return "Professional";
                case TeamAIDifficultyLevel.WorldClass: return "World Class";
                case TeamAIDifficultyLevel.Legendary: return "Legendary";
                default: return "Ultimate";
            }
        }
    }
}
