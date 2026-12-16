namespace OpenFifa.Core
{
    /// <summary>Anatomical contact zone on the boot/body that struck the ball.</summary>
    public enum BootStrikeZone
    {
        None = 0,
        GroundPass = 1,
        LoftedPass = 2,
        Laces = 3,
        InsideFinesse = 4,
        OutsideTrivela = 5,
        ChipUnderneath = 6,
        ValveKnuckle = 7,
        Header = 8,
        ThrowIn = 9,
    }

    /// <summary>Goalkeeper glove contact outcome tier.</summary>
    public enum GkSaveKind
    {
        StrongParry = 0,
        Catch = 1,
        FingertipTip = 2,
    }

    /// <summary>Output of <see cref="KickSolver.Solve"/>: the ball's new velocity and spin plus diagnostics.</summary>
    public struct SimKickResult
    {
        public SimVec3 Velocity;
        public SimVec3 Spin;
        public SimFoot Foot;
        public BootStrikeZone StrikeZone;
        public bool UsedWeakFoot;

        /// <summary>Standard deviation (radians) of the error cone that was sampled.</summary>
        public float ErrorSigma;

        /// <summary>Signed horizontal error actually applied (radians).</summary>
        public float HorizontalError;

        /// <summary>The strike is a knuckle shot (<see cref="KickStyle.Knuckle"/>): the sim seeds its wobble.</summary>
        public bool Knuckle;
    }
}
