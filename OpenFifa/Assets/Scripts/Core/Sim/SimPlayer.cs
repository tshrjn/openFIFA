namespace OpenFifa.Core
{
    /// <summary>
    /// Mutable per-player sim state. A struct so snapshots copy it by value. Ids 0-10 are Home
    /// (0 = goalkeeper), 11-21 are Away (11 = goalkeeper).
    /// </summary>
    public struct SimPlayer
    {
        public int Id;
        public SimTeam Team;
        public SimVec3 Position;
        public SimVec3 Velocity;

        /// <summary>Body facing as yaw in radians (0 = +Z, positive toward +X). See <see cref="SimMath.Yaw"/>.</summary>
        public float Facing;

        /// <summary>Current stamina 0..1.</summary>
        public float Stamina;

        /// <summary>Non-recoverable cumulative match fatigue ceiling 0.25..1.0 (0 treated as 1.0).</summary>
        public float FatigueCeiling;

        public SimPlayerActionState ActionState;

        /// <summary>The action being wound up (valid while ActionState is WindUp or Sliding).</summary>
        public IntentAction PendingAction;
        public float PendingPower;
        public SimVec3 PendingAim;
        public int PendingTarget;
        public KickStyle PendingStyle;

        /// <summary>Tick on which the pending action resolves (the contact frame).</summary>
        public int ContactTick;

        /// <summary>Tick on which the current non-Free state ends.</summary>
        public int StateEndTick;

        /// <summary>The player cannot gain control of the ball before this tick.</summary>
        public int ControlBlockedUntilTick;

        /// <summary>Earliest tick for the next dribble touch.</summary>
        public int NextTouchTick;

        /// <summary>Tick of the last dribble touch.</summary>
        public int LastTouchTick;

        /// <summary>Yaw of the last dribble touch direction (for early retouch on sharp turns).</summary>
        public float LastTouchYaw;

        /// <summary>The skill move in progress (valid while ActionState is Skill).</summary>
        public SkillMoveKind Skill;
        public int SkillStartTick;
        /// <summary>Entry and exit headings of the move (yaw, radians), and the body facing at its start.</summary>
        public float SkillEntryYaw;
        public float SkillExitYaw;
        public float SkillEntryFacing;
        /// <summary>Speed when the move started (m/s).</summary>
        public float SkillEntrySpeed;
        /// <summary>Ball offset from the feet when the move started (flat, world).</summary>
        public SimVec3 SkillBallFrom;
        /// <summary>Execution quality 0..1 drawn at the start (release accuracy and fake strength).</summary>
        public float SkillQuality;

        /// <summary>Bit on a fake: until this tick the player turns and accelerates sluggishly.</summary>
        public int WrongFootedUntilTick;

        /// <summary>A heavy body contact knocked him off balance until this tick (sluggish, like wrong-footed).</summary>
        public int OffBalanceUntilTick;

        /// <summary>Just got up: contacts cannot stumble or floor him again before this tick.</summary>
        public int KnockImmuneUntilTick;

        /// <summary>Earliest tick for the next skill move (cooldown after one ends).</summary>
        public int NextSkillTick;

        public bool Jockeying;
        public bool SprintJockeying;
        public bool Shielding;
        public bool Sprinting;
        public bool ControlledSprinting;
        public bool AgileStrafing;
        public int YellowCards;
        public bool SentOff;

        /// <summary>Latest movement stick intent (used for directional first touch and agile cuts).</summary>
        public SimVec3 MoveIntent;

        /// <summary>Active change-of-direction cut floor and entry speed (0 = no active cut; tick-rate invariant).</summary>
        public float CodFloorSpeed;
        public float CodEntrySpeed;

        /// <summary>Wind-up start tick and timed-finishing evaluation state for shots.</summary>
        public int WindUpStartTick;
        public TimedFinishGrade TimedFinishGrade;
        public float TimedFinishProgress;

        public bool IsFree => ActionState == SimPlayerActionState.Free;

        public SimVec3 FacingDir => SimMath.FromYaw(Facing);

        public float Speed => Velocity.Flat.Magnitude;
    }
}
