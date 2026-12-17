namespace OpenFifa.Core
{
    /// <summary>
    /// Shape of one skill move: timing, the fake, the body path and the ball release. Fractions are of
    /// <see cref="Duration"/>. Values are game-feel APPROXIMATIONS, tuned so a move takes roughly the time the real one
    /// takes at match speed (0.4-0.8 s) and exits at the angle it is known for.
    /// </summary>
    public readonly struct SkillMoveProfile
    {
        public readonly int RequiredStars;
        public readonly float Duration;
        /// <summary>When the fake is sold (defenders may bite), or negative for a move without a fake.</summary>
        public readonly float FakeAt;
        /// <summary>Exit heading relative to the entry heading, toward the chosen side (degrees).</summary>
        public readonly float ExitAngleDeg;
        /// <summary>Fraction at which the body swings from the entry heading onto the exit heading.</summary>
        public readonly float TurnStart;
        /// <summary>Speed kept through the set-up, as a fraction of the entry speed.</summary>
        public readonly float SetupSpeedFactor;
        /// <summary>Speed at the end of the move as a fraction of the player's sprint speed (the burst).</summary>
        public readonly float ExitSpeedFraction;
        /// <summary>Extra full body turns on top of the heading change (a roulette spins once).</summary>
        public readonly float SpinTurns;
        /// <summary>The body keeps facing the entry heading and side-steps (ball roll).</summary>
        public readonly bool KeepFacing;
        /// <summary>Ball distance from the feet along the exit at the end of the move (m).</summary>
        public readonly float BallLead;
        /// <summary>Release touch: ball speed over the player's speed (m/s).</summary>
        public readonly float ReleasePush;
        /// <summary>Tackle win-logit shift for a defender challenging during the move (positive: harder to tackle).</summary>
        public readonly float TackleEvasion;
        /// <summary>How convincing the fake is (scales the defender's bite chance logit).</summary>
        public readonly float FakeStrength;
        /// <summary>Vertical velocity (m/s) on release for aerial flicks (e.g. Rainbow Flick).</summary>
        public readonly float ReleaseLift;

        public SkillMoveProfile(int stars, float duration, float fakeAt, float exitDeg, float turnStart, float setupSpeed,
            float exitSpeed, float spin, bool keepFacing, float ballLead, float push, float evasion, float fake,
            float releaseLift = 0f)
        {
            RequiredStars = stars;
            Duration = duration;
            FakeAt = fakeAt;
            ExitAngleDeg = exitDeg;
            TurnStart = turnStart;
            SetupSpeedFactor = setupSpeed;
            ExitSpeedFraction = exitSpeed;
            SpinTurns = spin;
            KeepFacing = keepFacing;
            BallLead = ballLead;
            ReleasePush = push;
            TackleEvasion = evasion;
            FakeStrength = fake;
            ReleaseLift = releaseLift;
        }

        public bool HasFake => FakeAt >= 0f;
    }

    /// <summary>
    /// The skill-move table, the right-stick mapping and the star gating. Pure data and lookups.
    /// </summary>
    public static class SkillMoveCatalog
    {
        public const int MinStars = 1;
        public const int MaxStars = 5;

        private static readonly SkillMoveProfile None = default;

        //                                                stars dur   fake  exit  turn  setup exit  spin  keep   lead  push  evade fake
        // Strict monotonic star-tier progression (1★ < 2★ < 3★ < 4★ < 5★) in BOTH defender-bite & exit separation,
        // with BodyFeint dispossession <= 2★ mean, FakeShot sharp exit >= 0.55m, DragBack >= 148 deg turn, and genuine counterplay risk on 4★-5★.
        private static readonly SkillMoveProfile BodyFeintP = new SkillMoveProfile(1, 0.44f, 0.15f, 56f, 0.24f, 0.50f, 0.62f, 0f, false, 0.44f, 0.85f, 3.80f, 0.90f);
        private static readonly SkillMoveProfile BallRollP = new SkillMoveProfile(2, 0.44f, 0.14f, 84f, 0.14f, 0.52f, 0.78f, 0f, true, 0.48f, 1.32f, 2.35f, 1.14f);
        private static readonly SkillMoveProfile DragBackP = new SkillMoveProfile(2, 0.46f, 0.16f, 148f, 0.30f, 0.28f, 0.38f, 0f, false, 0.44f, 0.52f, 2.35f, 1.15f);
        private static readonly SkillMoveProfile StepoverP = new SkillMoveProfile(2, 0.46f, 0.15f, 60f, 0.28f, 0.50f, 0.70f, 0f, false, 0.46f, 1.05f, 2.40f, 1.24f);
        private static readonly SkillMoveProfile FakeShotP = new SkillMoveProfile(2, 0.46f, 0.14f, 78f, 0.25f, 0.52f, 0.82f, 0f, false, 0.50f, 1.24f, 1.55f, 1.20f);
        private static readonly SkillMoveProfile HeelChopP = new SkillMoveProfile(3, 0.50f, 0.14f, 80f, 0.28f, 0.46f, 0.74f, 0f, false, 0.48f, 1.08f, 1.12f, 1.28f);
        private static readonly SkillMoveProfile HeelToHeelP = new SkillMoveProfile(3, 0.50f, 0.14f, 56f, 0.22f, 0.58f, 1.06f, 0f, false, 0.68f, 2.25f, 1.55f, 1.32f);
        private static readonly SkillMoveProfile RouletteP = new SkillMoveProfile(4, 0.56f, 0.13f, 78f, 0.20f, 0.52f, 0.86f, 1f, false, 0.56f, 1.42f, 1.02f, 1.56f);
        private static readonly SkillMoveProfile LaCroquetaP = new SkillMoveProfile(4, 0.54f, 0.14f, 58f, 0.18f, 0.62f, 1.14f, 0f, true, 0.70f, 2.85f, 1.18f, 1.50f);
        private static readonly SkillMoveProfile BerbaSpinP = new SkillMoveProfile(4, 0.56f, 0.13f, 84f, 0.22f, 0.52f, 0.88f, 1f, false, 0.58f, 1.65f, 1.36f, 1.46f);
        private static readonly SkillMoveProfile ElasticoP = new SkillMoveProfile(5, 0.60f, 0.12f, 74f, 0.17f, 0.68f, 1.26f, 0f, false, 0.82f, 3.55f, 0.82f, 1.66f);
        private static readonly SkillMoveProfile RainbowFlickP = new SkillMoveProfile(5, 0.60f, 0.12f, 62f, 0.15f, 0.72f, 1.42f, 0f, false, 0.92f, 5.60f, 1.05f, 1.72f, 4.2f);

        public static SkillMoveProfile Get(SkillMoveKind kind)
        {
            switch (kind)
            {
                case SkillMoveKind.BodyFeint: return BodyFeintP;
                case SkillMoveKind.Stepover: return StepoverP;
                case SkillMoveKind.BallRoll: return BallRollP;
                case SkillMoveKind.DragBack: return DragBackP;
                case SkillMoveKind.HeelChop: return HeelChopP;
                case SkillMoveKind.Roulette: return RouletteP;
                case SkillMoveKind.FakeShot: return FakeShotP;
                case SkillMoveKind.LaCroqueta: return LaCroquetaP;
                case SkillMoveKind.Elastico: return ElasticoP;
                case SkillMoveKind.BerbaSpin: return BerbaSpinP;
                case SkillMoveKind.HeelToHeel: return HeelToHeelP;
                case SkillMoveKind.RainbowFlick: return RainbowFlickP;
                default: return None;
            }
        }

        public static int RequiredStars(SkillMoveKind kind) => kind == SkillMoveKind.None ? 0 : Get(kind).RequiredStars;

        /// <summary>
        /// The move a player with <paramref name="stars"/> skill stars actually performs when he asks for
        /// <paramref name="kind"/>: the move itself if he has the stars, else the nearest simpler move of the same
        /// family (roulette/la croqueta -> ball roll, heel chop/berba spin -> drag back, elastico -> la croqueta -> stepover,
        /// rainbow flick -> heel chop, everything -> body feint).
        /// </summary>
        public static SkillMoveKind Gate(SkillMoveKind kind, int stars)
        {
            if (kind == SkillMoveKind.None) return kind;
            stars = SimMath.Clamp(stars, MinStars, MaxStars);
            while (kind != SkillMoveKind.BodyFeint && RequiredStars(kind) > stars)
            {
                switch (kind)
                {
                    case SkillMoveKind.Roulette:
                    case SkillMoveKind.LaCroqueta:
                        kind = SkillMoveKind.BallRoll; break;
                    case SkillMoveKind.BerbaSpin:
                    case SkillMoveKind.RainbowFlick:
                        kind = SkillMoveKind.HeelChop; break;
                    case SkillMoveKind.Elastico:
                        kind = SkillMoveKind.LaCroqueta; break;
                    case SkillMoveKind.HeelToHeel:
                        kind = SkillMoveKind.Stepover; break;
                    case SkillMoveKind.HeelChop:
                        kind = SkillMoveKind.DragBack; break;
                    default: kind = SkillMoveKind.BodyFeint; break;
                }
            }

            return kind;
        }

        /// <summary>
        /// Right-stick flick to move, relative to the carrier's facing. <paramref name="relativeDeg"/> is the flick
        /// direction minus the facing (positive = to his right):
        /// forward = stepover (heel-to-heel while sprinting), forward diagonal = body feint (elastico while sprinting),
        /// side = ball roll (roulette while sprinting, la croqueta while agile-strafing),
        /// back diagonal = heel chop (berba spin while sprinting), straight back = drag back (rainbow flick while sprinting).
        /// The result is not gated yet (see <see cref="Gate"/>).
        /// </summary>
        public static SkillMoveKind FromFlick(float relativeDeg, bool sprint) =>
            FromFlick(relativeDeg, sprint, false);

        public static SkillMoveKind FromFlick(float relativeDeg, bool sprint, bool agileStrafe)
        {
            float a = SimMath.Abs(relativeDeg);
            if (a <= 22.5f) return sprint ? SkillMoveKind.HeelToHeel : SkillMoveKind.Stepover;
            if (a <= 67.5f) return sprint ? SkillMoveKind.Elastico : SkillMoveKind.BodyFeint;
            if (a <= 112.5f)
            {
                if (agileStrafe) return SkillMoveKind.LaCroqueta;
                return sprint ? SkillMoveKind.Roulette : SkillMoveKind.BallRoll;
            }
            if (a <= 157.5f) return sprint ? SkillMoveKind.BerbaSpin : SkillMoveKind.HeelChop;
            return sprint ? SkillMoveKind.RainbowFlick : SkillMoveKind.DragBack;
        }
    }
}
