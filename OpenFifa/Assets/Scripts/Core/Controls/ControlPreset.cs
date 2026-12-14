namespace OpenFifa.Core
{
    /// <summary>
    /// A gamepad button map. Face buttons get an attack <see cref="FaceRole"/>; defence follows the role
    /// (Shoot button = tackle, Lob button = slide, Pass button held = contain), as in the Classic layout.
    /// Shot modifier results are data so both presets below can be expressed.
    /// </summary>
    public sealed class ControlPreset
    {
        public string Name;
        public GamepadButton PassButton;
        public GamepadButton LobButton;
        public GamepadButton ThroughButton;
        public GamepadButton ShootButton;

        /// <summary>Shot with left shoulder held.</summary>
        public ControlAction ShotWithLeft;
        /// <summary>Shot with right shoulder held.</summary>
        public ControlAction ShotWithRight;
        /// <summary>Shot with both shoulders held.</summary>
        public ControlAction ShotWithBoth;
        /// <summary>Shot with the left trigger pressed during the charge (overrides the shoulders). Knuckleball when straight, Trivela when angled.</summary>
        public ControlAction ShotWithLeftTrigger = ControlAction.KnuckleShot;
        /// <summary>Shot with the left trigger pressed during the charge while aiming at a curl/finesse angle.</summary>
        public ControlAction ShotWithLeftTriggerAngled = ControlAction.TrivelaShot;

        /// <summary>
        /// Default. Follows the FC 26/27 Classic table:
        /// South pass, West lob/cross, North through, East shoot; LB+shoot chip, RB+shoot finesse,
        /// LB+RB+shoot power shot; shoot twice = low shot. shoot then LT (pressed during the charge) = knuckleball
        /// (straight) or trivela (angled).
        /// </summary>
        public static ControlPreset Classic() => new ControlPreset
        {
            Name = "Classic",
            PassButton = GamepadButton.South,
            LobButton = GamepadButton.West,
            ThroughButton = GamepadButton.North,
            ShootButton = GamepadButton.East,
            ShotWithLeft = ControlAction.ChipShot,
            ShotWithRight = ControlAction.FinesseShot,
            ShotWithBoth = ControlAction.PowerShot,
        };

        /// <summary>
        /// Alternate: shoot on West and lob/cross on East (the other common console football layout),
        /// with LB+shoot finesse, RB+shoot power shot, LB+RB+shoot chip; LT+shoot knuckleball / trivela as in Classic.
        /// </summary>
        public static ControlPreset Alternate() => new ControlPreset
        {
            Name = "Alternate",
            PassButton = GamepadButton.South,
            LobButton = GamepadButton.East,
            ThroughButton = GamepadButton.North,
            ShootButton = GamepadButton.West,
            ShotWithLeft = ControlAction.FinesseShot,
            ShotWithRight = ControlAction.PowerShot,
            ShotWithBoth = ControlAction.ChipShot,
        };

        public FaceRole RoleOf(GamepadButton button)
        {
            if (button == PassButton) return FaceRole.Pass;
            if (button == LobButton) return FaceRole.Lob;
            if (button == ThroughButton) return FaceRole.Through;
            if (button == ShootButton) return FaceRole.Shoot;
            return FaceRole.None;
        }

        public GamepadButton ButtonOf(FaceRole role)
        {
            switch (role)
            {
                case FaceRole.Pass: return PassButton;
                case FaceRole.Lob: return LobButton;
                case FaceRole.Through: return ThroughButton;
                case FaceRole.Shoot: return ShootButton;
                default: return GamepadButton.None;
            }
        }

        /// <summary>
        /// Resolves an attacking face-button press plus shoulder (and, for shots, left-trigger) modifiers into an action.
        /// </summary>
        public ControlAction ResolveAttack(FaceRole role, bool leftShoulder, bool rightShoulder, bool inCrossingZone,
            bool leftTrigger = false, bool angledLeftTrigger = false)
        {
            bool both = leftShoulder && rightShoulder;
            switch (role)
            {
                case FaceRole.Pass:
                    // RB + pass = driven pass. LB + pass is pass-and-go (flagged separately on ControlIntent).
                    return rightShoulder && !leftShoulder ? ControlAction.DrivenPass : ControlAction.Pass;
                case FaceRole.Through:
                    if (both) return ControlAction.DrivenThrough;
                    if (leftShoulder) return ControlAction.LobbedThrough;
                    return ControlAction.ThroughBall;
                case FaceRole.Lob:
                    if (both) return ControlAction.DrivenLob;
                    return inCrossingZone ? ControlAction.Cross : ControlAction.Lob;
                case FaceRole.Shoot:
                    if (leftTrigger)
                    {
                        if (angledLeftTrigger && ShotWithLeftTriggerAngled != ControlAction.None) return ShotWithLeftTriggerAngled;
                        if (ShotWithLeftTrigger != ControlAction.None) return ShotWithLeftTrigger;
                    }
                    if (both) return ShotWithBoth;
                    if (leftShoulder) return ShotWithLeft;
                    if (rightShoulder) return ShotWithRight;
                    return ControlAction.Shoot;
                default:
                    return ControlAction.None;
            }
        }

        /// <summary>One-shot defensive action for a face-button press (held contain is handled separately).</summary>
        public static ControlAction ResolveDefencePress(FaceRole role)
        {
            switch (role)
            {
                case FaceRole.Shoot: return ControlAction.Tackle;
                case FaceRole.Lob: return ControlAction.SlideTackle;
                default: return ControlAction.None;
            }
        }
    }
}
