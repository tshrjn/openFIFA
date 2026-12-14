namespace OpenFifa.Core
{
    /// <summary>Commentary and stadium PA voices. Bank values: "pbp", "analyst", "pa".</summary>
    public enum CommentaryVoice
    {
        /// <summary>Lead commentator: describes the action as it happens.</summary>
        PlayByPlay = 0,
        /// <summary>Co-commentator: colour and opinion, only during stoppages.</summary>
        Analyst = 1,
        /// <summary>Stadium public-address announcer (goals, half-time, added time, cards).</summary>
        StadiumPA = 2
    }
}
