namespace OpenFifa.Core
{
    /// <summary>Config-driven parameters for IFAB diagonal-system referee &amp; assistant-referee positioning.</summary>
    public sealed class RefereePositioningConfig
    {
        public float LateralOffsetMetres = 7.5f;
        public float LongitudinalOffsetMetres = 8.5f;
        public float TouchlineInsetMetres = 4.0f;
        /// <summary>Minimum distance from each goal line (m) keeping the referee strictly outside both 6-yard goal areas.</summary>
        public float GoalLineClearanceMetres = 11.5f;
        public float MinBallClearanceMetres = 6.0f;
        public float AssistantTouchlineOffsetMetres = 1.35f;
        public float AssistantGoalLineInsetMetres = 1.0f;
        public float AssistantOffsideSearchMarginMetres = 12.0f;
        /// <summary>Minimum longitudinal clearance (m) the touchline assistant gives a throw-in taker on the same side.</summary>
        public float ThrowInAssistantClearanceMetres = 5.5f;
        /// <summary>Minimum diagonal clearance (m) the center referee keeps from a throw-in, corner, or free-kick taker.</summary>
        public float RestartRefereeClearanceMetres = 9.0f;
        /// <summary>Minimum distance (m) outside both penalty areas kept by the center referee during goal kicks.</summary>
        public float GoalKickBoxClearanceMetres = 2.0f;
        public float RefereeMaxSpeedMetresPerSecond = 5.8f;
        public float AssistantMaxSpeedMetresPerSecond = 6.2f;
    }
}
