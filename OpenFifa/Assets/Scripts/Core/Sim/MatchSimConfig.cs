namespace OpenFifa.Core
{
    /// <summary>
    /// Single-source match tempo & stoppage profile shared by Unity (<c>SinglePlayerMatchController</c>),
    /// headless soak benchmarks (<c>GameplayBench</c>), and automated rules tests so shipped rule timings
    /// and benchmarked timings never diverge.
    /// </summary>
    public readonly struct MatchTempoProfile
    {
        public readonly float OutOfPlayDelay;
        public readonly float GoalDelay;
        public readonly float FoulDelay;
        public readonly float HalfTimeBreakSeconds;

        public MatchTempoProfile(float outOfPlayDelay, float goalDelay, float foulDelay, float halfTimeBreakSeconds)
        {
            OutOfPlayDelay = outOfPlayDelay;
            GoalDelay = goalDelay;
            FoulDelay = foulDelay;
            HalfTimeBreakSeconds = halfTimeBreakSeconds;
        }

        /// <summary>Shipped broadcast match cadence (8.5 s goal celebration, 5.0 s FK wall setup, 1.5 s out-of-play).</summary>
        public static MatchTempoProfile Broadcast => new MatchTempoProfile(1.5f, 8.5f, 5.0f, 1.0f);
    }

    /// <summary>Top-level match sim configuration. Shared, read-only during a match.</summary>
    public sealed class MatchSimConfig
    {
        /// <summary>Sim ticks per second (player kinematics, rules, intents).</summary>
        public int TickRate = 60;

        /// <summary>Ball substeps per tick: 2 at 60 Hz = 120 Hz ball integration.</summary>
        public int BallSubsteps = 2;

        /// <summary>Length of each half in sim seconds (a short game half maps to 45 displayed minutes).</summary>
        public float HalfDurationSeconds = 360f;

        /// <summary>Dead-ball pause before a restart is set up (s); scaled by <see cref="EffectiveStoppageDelay"/> for full 90-min halves.</summary>
        public float OutOfPlayDelay = 1.2f;
        public float GoalDelay = 2.5f;
        public float FoulDelay = 1.5f;
        public float HalfTimeBreakSeconds = 1.0f;

        /// <summary>True when created via <see cref="CreateBroadcast"/> so broadcast restart delays scale cleanly without altering fast unit tests.</summary>
        public bool IsBroadcastTempo = false;

        /// <summary>Creates a match config initialized with the single-source <see cref="MatchTempoProfile.Broadcast"/> timings.</summary>
        public static MatchSimConfig CreateBroadcast(float halfDurationSeconds = 360f, bool holdAtHalfTime = false,
            bool enableStoppageTime = true)
        {
            var p = MatchTempoProfile.Broadcast;
            return new MatchSimConfig
            {
                HalfDurationSeconds = halfDurationSeconds,
                HoldAtHalfTime = holdAtHalfTime,
                EnableStoppageTime = enableStoppageTime,
                IsBroadcastTempo = true,
                OutOfPlayDelay = p.OutOfPlayDelay,
                GoalDelay = p.GoalDelay,
                FoulDelay = p.FoulDelay,
                HalfTimeBreakSeconds = p.HalfTimeBreakSeconds,
            };
        }

        /// <summary>When true, half-time stays in <see cref="SimMatchPhase.HalfTime"/> until <see cref="MatchSim.ResumeSecondHalf"/> is called.</summary>
        public bool HoldAtHalfTime = false;

        /// <summary>When true, each half extends past <see cref="HalfDurationSeconds"/> by <see cref="MatchSimState.AddedTimeMinutes"/> scaled to half length.</summary>
        public bool EnableStoppageTime = false;

        /// <summary>Reference active ball-in-play share used to normalize stamina drain per displayed match minute across half lengths.</summary>
        public float ReferenceActivePlayShare = 0.60f;

        /// <summary>If the restart taker does nothing for this long, the sim plays a short pass for them.</summary>
        public float RestartAutoTakeSeconds = 8f;

        /// <summary>Opponents must stand this far from the ball at set pieces (laws: 9.15 m).</summary>
        public float RestartDistance = 9.15f;
        /// <summary>Opponents must stand at least this far from a throw-in taker (Law 15: >= 2.0 m).</summary>
        public float ThrowInClearance = 2.2f;
        /// <summary>Maximum run-off excursion outside the touchline/goal-line during open play and stoppages (m).</summary>
        public float InPlayRunOffMargin = 2.35f;
        public float StoppageRunOffMargin = 2.0f;

        public float PenaltySpotDistance = 11f;
        public float GoalAreaDepth = 5.5f;
        public float CentreCircleRadius = 9.15f;

        /// <summary>Config-driven set-piece taker run-up distances (m), wall/corner offsets, and IFAB Law 16 exclusion margin.</summary>
        public float PenaltyRunUpMetres = 2.4f;
        public float FreeKickRunUpMetres = 2.4f;
        public float CornerRunUpMetres = 1.20f;
        public float CornerFlagClearanceMetres = 0.85f;
        public float DefaultRestartRunUpMetres = 0.5f;
        public float ThrowInLineOffsetMetres = 0.3f;
        public float GoalKickExclusionMarginMetres = 1.0f;
        public float FreeKickWallSpacingMetres = 0.84f;
        public float FreeKickWallExtraClearanceMetres = 0.15f;
        public float FreeKickWallNearPostBiasMetres = 0.55f;
        public float FreeKickWallAttackerClearanceMetres = 1.45f;
        public float FreeKickWallAttackerPushExtraMetres = 0.35f;
        public float FreeKickWallMinGoalDistMetres = 12.0f;
        public float FreeKickWallMaxGoalDistMetres = 35.0f;
        public float FreeKickWallFivePlayerDistMetres = 21.0f;
        public float FreeKickWallFivePlayerMaxXMetres = 12.0f;
        public float FreeKickWallFourPlayerDistMetres = 26.0f;
        public float FreeKickWallThreePlayerDistMetres = 31.0f;
        public float FreeKickKeeperOpenSideOffsetMetres = 1.20f;
        public float KickOffTakerOffsetMetres = 0.45f;
        public float KickOffSupportOffsetXMetres = 1.65f;
        public float KickOffSupportOffsetZMetres = 1.65f;
        public float CornerBoxDepthInsetMetres = 9.5f;
        public float CornerAttackNearX = 4.8f;
        public float CornerAttackFarX = 5.2f;
        public float CornerAttackEdgeX = 1.8f;
        public float CornerDefendNearX = 4.6f;
        public float CornerDefendFarX = 5.0f;
        public float CornerDefendEdgeX = 1.6f;

        public PitchSpec Pitch = PitchSpec.Standard;
        public BallSimConfig Ball = new BallSimConfig();
        public PlayerKinematicsConfig Kinematics = new PlayerKinematicsConfig();
        public SimActionConfig Actions = new SimActionConfig();
        public RefereePositioningConfig RefereePositioning = new RefereePositioningConfig();

        public float Dt => 1f / TickRate;
        public float BallDt => 1f / (TickRate * BallSubsteps);

        public int SecondsToTicks(float seconds) => (int)(seconds * TickRate + 0.5f);

        // ---- Data-driven stadium ambient wind & gust presets (m/s) and continuous WaterFilm transition rates. ----
        public SimVec3 OvercastWind = new SimVec3(1.5f, 0f, 0.8f);
        public float OvercastGust = 0.4f;
        public SimVec3 LightRainWind = new SimVec3(2.8f, 0f, -1.6f);
        public float LightRainGust = 0.9f;
        public SimVec3 HeavyRainWind = new SimVec3(4.5f, 0f, -2.5f);
        public float HeavyRainGust = 1.6f;
        public SimVec3 SnowWind = new SimVec3(3.2f, 0f, 1.8f);
        public float SnowGust = 1.1f;

        /// <summary>Continuous match-time WaterFilm wetting rate under precipitation and drying/drainage rate when clear (1/s).</summary>
        public float WaterFilmWetRatePerSec = 0.020f;
        public float WaterFilmDryRatePerSec = 0.010f;

        /// <summary>
        /// Deterministic stadium ambient wind with match-seeded azimuth &amp; speed variation (when <paramref name="matchSeed"/> &gt; 0)
        /// and gust phase for a weather preset. Uses <paramref name="source"/>'s wind presets when supplied.
        /// </summary>
        public static void ApplyWeatherWind(BallSimConfig ball, WeatherType weather, ulong matchSeed = 0UL, MatchSimConfig source = null)
        {
            if (ball == null) return;
            ulong h1 = matchSeed * 2654435761UL + 1013904223UL;
            ulong h2 = (h1 ^ (h1 >> 17)) * 2246822519UL + 3266489917UL;
            float seededPhase = (float)(h1 & 0xFFFFUL) * (SimMath.TwoPi / 65536f);
            SimVec3 basePreset;
            float baseGust;
            switch (weather)
            {
                case WeatherType.Overcast:
                    basePreset = source != null ? source.OvercastWind : new SimVec3(1.5f, 0f, 0.8f);
                    baseGust = source != null ? source.OvercastGust : 0.4f;
                    break;
                case WeatherType.LightRain:
                    basePreset = source != null ? source.LightRainWind : new SimVec3(2.8f, 0f, -1.6f);
                    baseGust = source != null ? source.LightRainGust : 0.9f;
                    break;
                case WeatherType.HeavyRain:
                    basePreset = source != null ? source.HeavyRainWind : new SimVec3(4.5f, 0f, -2.5f);
                    baseGust = source != null ? source.HeavyRainGust : 1.6f;
                    break;
                case WeatherType.Snow:
                    basePreset = source != null ? source.SnowWind : new SimVec3(3.2f, 0f, 1.8f);
                    baseGust = source != null ? source.SnowGust : 1.1f;
                    break;
                default:
                    ball.WindVelocity = SimVec3.Zero;
                    ball.WindGustAmplitude = 0f;
                    ball.WindGustPhase = 0f;
                    return;
            }
            if (matchSeed != 0UL && basePreset.Flat.SqrMagnitude > 1e-4f)
            {
                float speedScale = 0.80f + 0.40f * ((float)((h2 >> 16) & 0xFFFFUL) / 65535f);
                float azimuth = (float)(h2 & 0xFFFFUL) * (SimMath.TwoPi / 65536f);
                float speed = basePreset.Flat.Magnitude * speedScale;
                ball.WindVelocity = new SimVec3(speed * SimMath.SinDeterministic(azimuth), 0f, speed * SimMath.CosDeterministic(azimuth));
                ball.WindGustAmplitude = baseGust * speedScale;
            }
            else
            {
                ball.WindVelocity = basePreset;
                ball.WindGustAmplitude = baseGust;
            }
            ball.WindGustPhase = seededPhase;
        }

        /// <summary>Single shared continuous water-film mapping in [0, 1] for each weather preset.</summary>
        public static float WaterFilmFor(WeatherType weather) => weather switch
        {
            WeatherType.Overcast => 0.12f,
            WeatherType.LightRain => 0.42f,
            WeatherType.HeavyRain => 0.65f,
            WeatherType.Snow => 0.92f,
            _ => 0f,
        };

        /// <summary>
        /// Returns a config whose ball is parameterized continuously via <see cref="BallSimConfig.WithWaterFilm"/> and
        /// seeded weather wind for <paramref name="weather"/>. When <paramref name="preserveExplicitSurface"/> is true,
        /// the current surface/water-film is preserved and only weather wind is updated.
        /// </summary>
        public MatchSimConfig ForWeather(WeatherType weather, ulong matchSeed = 0UL, bool preserveExplicitSurface = false)
        {
            var c = (MatchSimConfig)MemberwiseClone();
            if (preserveExplicitSurface)
            {
                c.Ball = Ball.Clone();
                ApplyWeatherWind(c.Ball, weather, matchSeed, this);
                return c;
            }
            BallSimConfig normal = Ball.Surface == PitchSurface.Normal && Ball.NormalSource == null
                ? Ball
                : (Ball.NormalSource ?? Ball);
            float waterFilm = WaterFilmFor(weather);
            c.Ball = waterFilm > 0f ? normal.WithWaterFilm(waterFilm) : normal.Clone();
            ApplyWeatherWind(c.Ball, weather, matchSeed, this);
            return c;
        }

        /// <summary>
        /// Derives per-restart dead-ball durations from real Opta broadcast restart timings at full 90-min length
        /// (Throw-in ~14 s, Goal Kick ~24 s, Corner ~28 s, Free Kick ~26 s, Penalty ~30 s, Goal ~36 s) and
        /// broadcast cadence at 360 s short halves (8.2-11.0 s) so every broadcast half length stays cleanly
        /// within authentic 60-70% ball-in-play (~59-61% Opta Premier League at full 90-min).
        /// </summary>
        public float EffectiveRestartDelay(RestartType type, float baseDelay)
        {
            // Keep fast unit-test configs (IsBroadcastTempo == false) untouched; scale broadcast matches cleanly across
            // all half lengths (240 s -> 360 s -> 600 s -> 2700 s) so short broadcast games sit at ~63-69% ball-in-play
            // and full 90-min games sit at ~59-61% Opta Premier League ball-in-play.
            float short360Delay = baseDelay;
            if (IsBroadcastTempo)
            {
                switch (type)
                {
                    case RestartType.ThrowIn:        short360Delay = 8.6f; break;
                    case RestartType.GoalKick:       short360Delay = 10.0f; break;
                    case RestartType.Corner:         short360Delay = 10.6f; break;
                    case RestartType.DirectFreeKick:
                    case RestartType.IndirectFreeKick: short360Delay = 10.2f; break;
                    case RestartType.Penalty:        short360Delay = 10.8f; break;
                    case RestartType.KickOff:        short360Delay = 11.4f; break;
                }
            }
            if (HalfDurationSeconds <= 360f)
            {
                float s = 0.89f + 0.11f * SimMath.Clamp01(HalfDurationSeconds / 360f);
                return baseDelay + (short360Delay - baseDelay) * s;
            }
            float full90Delay;
            switch (type)
            {
                case RestartType.ThrowIn:
                    full90Delay = 14.0f; break;
                case RestartType.GoalKick:
                    full90Delay = 24.0f; break;
                case RestartType.Corner:
                    full90Delay = 28.0f; break;
                case RestartType.DirectFreeKick:
                case RestartType.IndirectFreeKick:
                    full90Delay = 26.0f; break;
                case RestartType.Penalty:
                    full90Delay = 30.0f; break;
                case RestartType.KickOff:
                    full90Delay = 36.0f; break;
                default:
                    full90Delay = baseDelay; break;
            }
            float t = SimMath.Clamp01((HalfDurationSeconds - 360f) / (2700f - 360f));
            return short360Delay + (full90Delay - short360Delay) * t;
        }

        /// <summary>Backwards-compatible overload for callers passing only base delay.</summary>
        public float EffectiveStoppageDelay(float baseDelay) =>
            EffectiveRestartDelay(baseDelay < 3.0f ? RestartType.ThrowIn : (baseDelay < 6.5f ? RestartType.DirectFreeKick : RestartType.KickOff), baseDelay);

        /// <summary>
        /// A config whose ball is set up for <paramref name="surface"/>; the requested surface always wins.
        /// <list type="bullet">
        /// <item>Ball already on that surface: this config, unchanged.</item>
        /// <item>Normal ball: a copy with <see cref="BallSimConfig.WithSurface"/> applied.</item>
        /// <item>Ball made for another surface by <see cref="BallSimConfig.WithSurface"/>: a copy re-surfaced from the
        /// Normal config it was made from (<see cref="BallSimConfig.NormalSource"/>), so Wet then Dry gives Dry, not
        /// Wet, and Normal gives that Normal ball back.</item>
        /// <item>Ball whose Surface was set by hand (no Normal source): throws <see cref="System.InvalidOperationException"/>
        /// rather than silently keeping the old surface.</item>
        /// </list>
        /// The other sub-configs are shared, and this config is never changed.
        /// </summary>
        public MatchSimConfig ForSurface(PitchSurface surface)
        {
            if (Ball.Surface == surface) return this;
            BallSimConfig normal = Ball.Surface == PitchSurface.Normal ? Ball : Ball.NormalSource;
            if (normal == null || normal.Surface != PitchSurface.Normal)
                throw new System.InvalidOperationException(
                    $"ForSurface({surface}): the ball config is {Ball.Surface} and has no Normal source to re-surface from; " +
                    "build it with BallSimConfig.WithSurface or pass a Normal ball.");
            var c = (MatchSimConfig)MemberwiseClone();
            c.Ball = surface == PitchSurface.Normal ? normal : normal.WithSurface(surface);
            return c;
        }

        internal MatchSimConfig CloneForMutation()
        {
            var c = (MatchSimConfig)MemberwiseClone();
            c.Ball = Ball.Clone();
            return c;
        }
    }
}
