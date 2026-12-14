namespace OpenFifa.Core
{
    /// <summary>Timing evaluation grade for a second shot tap during shot wind-up.</summary>
    public enum TimedFinishGrade
    {
        None = 0,
        Green = 1,
        Yellow = 2,
        Red = 3,
    }

    /// <summary>
    /// EA FC-style timed finishing evaluator (pure C#, zero-alloc). Evaluates a second press of Shoot during a
    /// shot/finesse/power/trivela/volley wind-up relative to <see cref="SimPlayer.ContactTick"/>.
    /// </summary>
    public static class TimedFinishing
    {
        /// <summary>Seconds before contact inside which a second Shoot tap scores Green.</summary>
        public const float GreenWindowSeconds = 0.045f;

        /// <summary>Seconds before contact inside which a second Shoot tap scores Yellow.</summary>
        public const float YellowWindowSeconds = 0.11f;

        /// <summary>Evaluates timing grade from remaining seconds before contact.</summary>
        public static TimedFinishGrade Evaluate(float secondsBeforeContact)
        {
            if (secondsBeforeContact < 0f) return TimedFinishGrade.None;
            if (secondsBeforeContact <= GreenWindowSeconds) return TimedFinishGrade.Green;
            if (secondsBeforeContact <= YellowWindowSeconds) return TimedFinishGrade.Yellow;
            return TimedFinishGrade.Red;
        }

        /// <summary>Evaluates timing grade from sim ticks and fixed tick step <paramref name="dt"/>.</summary>
        public static TimedFinishGrade EvaluateTicks(int currentTick, int contactTick, float dt)
        {
            int remaining = contactTick - currentTick;
            if (remaining < 0) return TimedFinishGrade.None;
            return Evaluate(remaining * dt);
        }

        /// <summary>Normalized 0..1 progress through the wind-up toward the contact frame.</summary>
        public static float WindupProgress(int startTick, int currentTick, int contactTick)
        {
            int span = contactTick - startTick;
            if (span <= 0) return 1f;
            float u = (currentTick - startTick) / (float)span;
            return u < 0f ? 0f : (u > 1f ? 1f : u);
        }

        /// <summary>Multiplier on kick error sigma: Green -40%, Yellow neutral, Red +85%.</summary>
        public static float ErrorScale(TimedFinishGrade grade)
        {
            switch (grade)
            {
                case TimedFinishGrade.Green: return 0.60f;
                case TimedFinishGrade.Red: return 1.85f;
                default: return 1.00f;
            }
        }

        /// <summary>Multiplier on shot pace: Green +10%, Yellow +2%, Red -18%.</summary>
        public static float PaceScale(TimedFinishGrade grade)
        {
            switch (grade)
            {
                case TimedFinishGrade.Green: return 1.10f;
                case TimedFinishGrade.Yellow: return 1.02f;
                case TimedFinishGrade.Red: return 0.82f;
                default: return 1.00f;
            }
        }

        /// <summary>Multiplier on shot spin: Green +15%.</summary>
        public static float SpinScale(TimedFinishGrade grade) =>
            grade == TimedFinishGrade.Green ? 1.15f : 1.00f;
    }
}
