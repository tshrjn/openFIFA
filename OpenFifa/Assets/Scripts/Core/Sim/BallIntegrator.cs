namespace OpenFifa.Core
{
    /// <summary>
    /// Deterministic fixed-quantum RK2/CCD ball integrator (pure OpenFifa.Core, zero allocations).
    /// Models Reynolds-number drag crisis with supercritical recovery, Goff &amp; Carré saturating Magnus lift,
    /// ~3.1 Hz wake-ramped Strouhal knuckleball vortex shedding, power-law stadium-bowl wind + gusts, Cross (2002)
    /// deformable spin-bounce coupling with grass-canopy deadening and wet hydroplaning skid, multi-contact swept
    /// cylindrical post/crossbar deflections with speed-dependent COR, continuous swept goal-mouth &amp; exterior net
    /// CCD, and smooth Hunt-Crossley hysteretic catenary net cradle physics.
    /// </summary>
    public static class BallIntegrator
    {
        private const float Epsilon = 1e-4f;

        /// <summary>
        /// Fixed internal physics quantum (1/480 s) so 30/60/120/240/480 Hz callers execute the exact same
        /// integration quanta and produce bit-identical trajectories (R18), while further subdividing if needed
        /// so travel per substep never exceeds 0.65 * Radius even at 45 m/s (R17).
        /// </summary>
        public const float FixedQuantumDt = 1f / 480f;

        /// <summary>Advances <paramref name="ball"/> by <paramref name="dt"/> seconds.</summary>
        public static BallStepFlags Step(ref SimBall ball, BallSimConfig cfg, PitchSpec pitch, float dt) =>
            Step(ref ball, cfg, pitch, dt, ignoreWind: false, simTime: 0f);

        /// <summary>Advances <paramref name="ball"/> by <paramref name="dt"/> seconds at absolute match time <paramref name="simTime"/> (for time-varying wind gusts).</summary>
        public static BallStepFlags Step(ref SimBall ball, BallSimConfig cfg, PitchSpec pitch, float dt, float simTime) =>
            Step(ref ball, cfg, pitch, dt, ignoreWind: false, simTime: simTime);

        /// <summary>
        /// Accumulator-driven fixed-quantum stepping for arbitrary render/host frame rates (e.g., 50, 90, 144, 165 Hz):
        /// consumes exact integer multiples of <see cref="FixedQuantumDt"/> from <paramref name="accumulator"/> so
        /// EVERY host frame rate drives the exact same quantum sequence bit-for-bit.
        /// </summary>
        public static BallStepFlags StepAccumulated(ref SimBall ball, ref float accumulator, ref int quantumIndex,
            BallSimConfig cfg, PitchSpec pitch, float dt, bool ignoreWind = false)
        {
            if (dt <= 0f) return BallStepFlags.None;
            accumulator += dt;
            BallStepFlags all = BallStepFlags.None;
            float r = SimMath.Max(1e-4f, cfg.Radius);
            float maxTravel = r * 0.65f;
            while (accumulator + 1e-6f >= FixedQuantumDt)
            {
                accumulator = SimMath.Max(0f, accumulator - FixedQuantumDt);
                float qTime = quantumIndex * FixedQuantumDt;
                quantumIndex++;
                all |= StepOneQuantum(ref ball, cfg, pitch, maxTravel, ignoreWind, qTime);
            }
            return all;
        }

        /// <summary>Internal overload allowing wind-free cached table builds without allocating a config clone.</summary>
        internal static BallStepFlags Step(ref SimBall ball, BallSimConfig cfg, PitchSpec pitch, float dt,
            bool ignoreWind, float simTime = 0f)
        {
            if (dt <= 0f) return BallStepFlags.None;
            float r = SimMath.Max(1e-4f, cfg.Radius);
            float maxTravel = r * 0.65f;

            int quantumSteps = (int)(dt / FixedQuantumDt + 0.5f);
            bool exactMultiple = quantumSteps >= 1 && SimMath.Abs(dt - quantumSteps * FixedQuantumDt) < 1e-5f;
            BallStepFlags all = BallStepFlags.None;
            if (exactMultiple)
            {
                int qBase = simTime > 0f ? (int)(simTime / FixedQuantumDt + 0.5f) : 0;
                for (int q = 0; q < quantumSteps; q++)
                {
                    float qTime = (qBase + q) * FixedQuantumDt;
                    all |= StepOneQuantum(ref ball, cfg, pitch, maxTravel, ignoreWind, qTime);
                }
                return all;
            }

            // Non-multiple dt: consume whole FixedQuantumDt quanta first, then integrate the sub-quantum remainder
            // with speed-adaptive splitting so travel per substep never exceeds 0.65 * Radius.
            int wholeQuanta = (int)(dt / FixedQuantumDt);
            float elapsed = 0f;
            for (int q = 0; q < wholeQuanta; q++)
            {
                all |= StepOneQuantum(ref ball, cfg, pitch, maxTravel, ignoreWind, simTime + elapsed);
                elapsed += FixedQuantumDt;
            }
            float rem = dt - elapsed;
            if (rem > 1e-7f)
            {
                float spd = ball.Velocity.Magnitude;
                int split = spd * rem > maxTravel ? (int)(spd * rem / maxTravel) + 1 : 1;
                if (split > 8) split = 8;
                float microDt = rem / split;
                for (int s = 0; s < split; s++)
                    all |= StepSingle(ref ball, cfg, pitch, microDt, ignoreWind, simTime + elapsed + s * microDt);
            }
            return all;
        }

        private static BallStepFlags StepOneQuantum(ref SimBall ball, BallSimConfig cfg, PitchSpec pitch,
            float maxTravel, bool ignoreWind, float qTime)
        {
            float spd = ball.Velocity.Magnitude;
            if (spd * FixedQuantumDt > maxTravel)
            {
                int split = (int)(spd * FixedQuantumDt / maxTravel) + 1;
                if (split > 8) split = 8;
                float microDt = FixedQuantumDt / split;
                BallStepFlags all = BallStepFlags.None;
                for (int s = 0; s < split; s++)
                    all |= StepSingle(ref ball, cfg, pitch, microDt, ignoreWind, qTime + s * microDt);
                return all;
            }
            return StepSingle(ref ball, cfg, pitch, FixedQuantumDt, ignoreWind, qTime);
        }

        private static BallStepFlags StepSingle(ref SimBall ball, BallSimConfig cfg, PitchSpec pitch, float dt,
            bool ignoreWind, float simTime)
        {
            if (ball.InNet != 0)
            {
                StepInNet(ref ball, cfg, pitch, dt);
                return BallStepFlags.None;
            }

            BallStepFlags flags = BallStepFlags.None;
            SimVec3 p0 = ball.Position;
            float m = SimMath.Max(1e-4f, cfg.Mass);
            float r = SimMath.Max(1e-4f, cfg.Radius);
            SimVec3 v = ball.Velocity;
            SimVec3 w = ball.Spin;
            SimVec3 p;

            if (ball.Grounded)
            {
                v = new SimVec3(v.X, 0f, v.Z);
                SimVec3 wind = ignoreWind ? SimVec3.Zero : EffectiveWind(cfg, r, simTime);
                SimVec3 vAir = new SimVec3(v.X - wind.X, 0f, v.Z - wind.Z);
                float airSpeed = vAir.Magnitude;
                float speed = v.Magnitude;
                float cd = DragCoefficient(cfg, airSpeed, 0f);
                float rollInertia = 1f / (1f + cfg.InertiaFactor);
                SimVec3 drag = vAir * (-0.5f * cfg.AirDensity * cd * cfg.CrossSectionArea * airSpeed * rollInertia);
                SimVec3 force = new SimVec3(drag.X, 0f, drag.Z);
                if (cfg.GroundSwerveCoefficient > 0f && SimMath.Abs(w.Y) > cfg.GroundSwerveMinSpin && speed > cfg.GroundSwerveMinSpeed)
                    force += SimVec3.Cross(new SimVec3(0f, w.Y, 0f), v) * cfg.GroundSwerveCoefficient;
                float staticRollForce = cfg.RollingResistance * m * cfg.Gravity;
                if (speed < cfg.StopSpeed && force.Magnitude <= staticRollForce)
                    force = SimVec3.Zero;
                v += force * (dt / m);
                ApplyGroundFriction(ref v, ref w, cfg, dt);
                p = p0 + v * dt;
            }
            else
            {
                float airSpinDecay = SimMath.Decay(dt, cfg.AirSpinDecayTime);
                float airSpinDecayHalf = SimMath.Decay(0.5f * dt, cfg.AirSpinDecayTime);
                SimVec3 gravityVec = new SimVec3(0f, -cfg.Gravity, 0f);
                SimVec3 a0 = AirAcceleration(cfg, in ball, p0, v, w, ignoreWind, simTime);
                SimVec3 vMid = v + (a0 + gravityVec) * (0.5f * dt);
                SimVec3 pMid = p0 + v * (0.5f * dt);
                SimVec3 wMid = w * airSpinDecayHalf;
                SimVec3 aMid = AirAcceleration(cfg, in ball, pMid, vMid, wMid, ignoreWind, simTime + 0.5f * dt);
                SimVec3 vNext = v + (aMid + gravityVec) * dt;
                w *= airSpinDecay;
                p = p0 + (v + vNext) * (0.5f * dt);
                v = vNext;
            }

            // Continuous ground-plane TOI contact / bounce (zero tunneling & exact parabolic apex).
            if (p.Y < r)
            {
                if (!ball.Grounded && v.Y < -cfg.RestVerticalSpeed)
                {
                    float tHit = (p0.Y >= r && p0.Y > p.Y + 1e-6f) ? SimMath.Clamp01((p0.Y - r) / (p0.Y - p.Y)) : 0f;
                    SimVec3 pHit = p0 + (p - p0) * tHit;
                    pHit = new SimVec3(pHit.X, r, pHit.Z);
                    Bounce(ref v, ref w, cfg);
                    float remDt = (1f - tHit) * dt;
                    if (remDt > 1e-6f)
                    {
                        p = pHit + v * remDt + new SimVec3(0f, -0.5f * cfg.Gravity * remDt * remDt, 0f);
                        v = new SimVec3(v.X, v.Y - cfg.Gravity * remDt, v.Z);
                        if (p.Y < r) p = new SimVec3(p.X, r, p.Z);
                    }
                    else
                    {
                        p = pHit;
                    }
                    flags |= BallStepFlags.Bounced;
                }
                else
                {
                    p = new SimVec3(p.X, r, p.Z);
                    if (!ball.Grounded) flags |= BallStepFlags.StartedRolling;
                    v = new SimVec3(v.X, 0f, v.Z);
                    ball.Grounded = true;
                }
            }
            else if (ball.Grounded && p.Y > r + Epsilon)
            {
                ball.Grounded = false;
            }

            flags |= CollideGoalFrames(p0, ref p, ref v, ref w, cfg, pitch, dt);
            if (ball.Knuckling && (ball.Grounded || flags != BallStepFlags.None)) ball.ClearKnuckle();

            // Swept goal-mouth plane crossing for genuine net capture (prevents ghost goals through roof/side netting).
            float halfGoal = pitch.GoalWidth * 0.5f;
            float goalPlane = pitch.HalfLength + r;
            bool enteredViaMouth = false;
            for (int sign = -1; sign <= 1; sign += 2)
            {
                float z0s = p0.Z * sign;
                float z1s = p.Z * sign;
                if (z0s <= goalPlane && z1s > goalPlane)
                {
                    float frac = z1s > z0s + 1e-6f ? SimMath.Clamp01((goalPlane - z0s) / (z1s - z0s)) : 0f;
                    SimVec3 cross = p0 + (p - p0) * frac;
                    if (SimMath.Abs(cross.X) < halfGoal - r * 0.25f && cross.Y < pitch.GoalHeight - r * 0.25f)
                    {
                        ball.InNet = sign;
                        flags |= BallStepFlags.EnteredNet;
                        enteredViaMouth = true;
                        break;
                    }
                }
            }

            // Continuous swept exterior net collision (roof, side walls, back drape) prevents ghost goals at any speed.
            if (!enteredViaMouth && ball.InNet == 0)
                CollideExteriorNet(p0, ref p, ref v, ref w, cfg, pitch);

            v = SimVec3.ClampMagnitude(v, cfg.MaxSpeed);
            float spinCap = ball.Grounded ? cfg.MaxRollingSpin : cfg.MaxSpin;
            w = SimVec3.ClampMagnitude(w, spinCap);
            if (ball.Grounded && v.SqrMagnitude < cfg.StopSpeed * cfg.StopSpeed)
            {
                v = SimVec3.Zero;
                w = new SimVec3(0f, w.Y * SimMath.Decay(dt, cfg.StoppedSideSpinDecayTime), 0f);
            }

            ball.Position = p;
            ball.Velocity = v;
            ball.Spin = w;
            return flags;
        }

        /// <summary>Ball state after <paramref name="seconds"/> of free flight (no players), allocation-free.</summary>
        public static SimBall PredictBall(SimBall ball, BallSimConfig cfg, PitchSpec pitch, float seconds, float dt = 1f / 120f, float startTime = 0f)
        {
            int steps = (int)(seconds / dt + 0.5f);
            for (int i = 0; i < steps; i++) Step(ref ball, cfg, pitch, dt, startTime + i * dt);
            return ball;
        }

        /// <summary>Runs <paramref name="steps"/> substeps on a copy of the ball (AI prediction, tests).</summary>
        public static SimBall Predict(SimBall ball, BallSimConfig cfg, PitchSpec pitch, float dt, int steps, float startTime = 0f)
        {
            for (int i = 0; i < steps; i++) Step(ref ball, cfg, pitch, dt, startTime + i * dt);
            return ball;
        }

        /// <summary>Lift coefficient C_L for a spin parameter Sp = r|w|/|v| (0 for no spin).</summary>
        public static float LiftCoefficient(BallSimConfig cfg, float spinParameter)
        {
            if (spinParameter <= 0f) return 0f;
            return cfg.LiftScale * spinParameter / (cfg.LiftSaturation * spinParameter + cfg.LiftLinear);
        }

        /// <summary>
        /// Magnus force on a ball moving at <paramref name="v"/> with spin <paramref name="w"/> (in the air).
        /// Computes <c>Sp = r * |w_perp| / |v|</c> strictly from the spin component perpendicular to airspeed
        /// so zero-lift rifle/screw spin parallel to <paramref name="v"/> does not distort lift saturation.
        /// </summary>
        public static SimVec3 MagnusForce(BallSimConfig cfg, SimVec3 v, SimVec3 w, float speed)
        {
            SimVec3 wxv = SimVec3.Cross(w, v);
            if (!cfg.UseSpinParameterLift) return wxv * cfg.MagnusCoefficient;
            float wxvMag = wxv.Magnitude;
            if (wxvMag < Epsilon || speed < Epsilon) return SimVec3.Zero;
            float wPerp = wxvMag / speed;
            float sp = cfg.Radius * wPerp / speed;
            float liftMag = 0.5f * cfg.AirDensity * cfg.CrossSectionArea * speed * speed * LiftCoefficient(cfg, sp);
            return wxv * (liftMag / wxvMag);
        }

        /// <summary>Effective Magnus factor S with F = S (w x v) at this spin and speed.</summary>
        public static float EffectiveMagnusCoefficient(BallSimConfig cfg, float spin, float speed)
        {
            if (!cfg.UseSpinParameterLift) return cfg.MagnusCoefficient;
            if (spin < Epsilon || speed < Epsilon) return 0f;
            float sp = cfg.Radius * spin / speed;
            return 0.5f * cfg.AirDensity * cfg.CrossSectionArea * LiftCoefficient(cfg, sp) * speed / spin;
        }

        /// <summary>Reynolds number Re = rho * v * (2r) / mu for the current airspeed and atmospheric density.</summary>
        public static float ReynoldsNumber(BallSimConfig cfg, float airSpeed)
        {
            float mu = SimMath.Max(1e-7f, cfg.AirDynamicViscosity);
            return cfg.AirDensity * airSpeed * (2f * cfg.Radius) / mu;
        }

        /// <summary>
        /// Atmospheric boundary-layer power-law stadium wind profile (Davenport urban/stadium terrain
        /// alpha = 0.28-0.40, referenced to WindFullHeight = 10 m) with stadium-bowl sheltering, continuous
        /// grass-level canopy shelter, and deterministic match-seeded time-varying gusts.
        /// </summary>
        public static SimVec3 EffectiveWind(BallSimConfig cfg, float altitude, float simTime = 0f)
        {
            if (cfg.WindVelocity.SqrMagnitude <= 0f && cfg.WindGustAmplitude <= 0f) return SimVec3.Zero;
            float bowl = SimMath.Clamp01(cfg.WindBowlShelterFactor);
            float shelter = SimMath.Clamp01(cfg.WindGroundShelterFactor);
            float hRef = SimMath.Max(0.5f, cfg.WindFullHeight);
            // Zero-plane displacement at grass-canopy level (altitude = Radius) so rolling grass passes stay sheltered.
            float h = SimMath.Max(0f, altitude - cfg.Radius);
            float hFrac = SimMath.Clamp01(h / hRef);
            // Smooth power-law profile U(z)/U_ref = bowl * (shelter + (1 - shelter) * (z/z_ref)^alpha).
            float alpha = SimMath.Clamp(cfg.WindBoundaryExponent, 0.10f, 0.45f);
            float powerLaw = hFrac > 1e-4f ? SimMath.PowDeterministic(hFrac, alpha) : 0f;
            float profile = bowl * (shelter + (1f - shelter) * powerLaw);
            SimVec3 baseWind = cfg.WindVelocity;
            if (cfg.WindGustAmplitude > 0f)
            {
                float wMag = baseWind.Magnitude;
                SimVec3 gustDir = wMag > Epsilon ? baseWind / wMag : new SimVec3(1f, 0f, 0f);
                float g = cfg.WindGustPrimaryWeight * SimMath.SinDeterministic(SimMath.TwoPi * cfg.WindGustFrequency * simTime + cfg.WindGustPhase)
                        + cfg.WindGustSecondaryWeight * SimMath.SinDeterministic(SimMath.TwoPi * cfg.WindGustFrequency * cfg.WindGustHarmonicRatio * simTime + cfg.WindGustPhase * cfg.WindGustPhaseRatio);
                baseWind += gustDir * (cfg.WindGustAmplitude * g);
            }
            return baseWind * profile;
        }

        private static SimVec3 AirAcceleration(BallSimConfig cfg, in SimBall ball, SimVec3 pos, SimVec3 v, SimVec3 w,
            bool ignoreWind, float simTime)
        {
            SimVec3 wind = ignoreWind ? SimVec3.Zero : EffectiveWind(cfg, pos.Y, simTime);
            SimVec3 vAir = v - wind;
            float airSpeed = vAir.Magnitude;
            float sp = airSpeed > Epsilon ? cfg.Radius * w.Magnitude / airSpeed : 0f;
            float cd = EffectiveDragCoefficient(cfg, airSpeed, sp);
            SimVec3 drag = vAir * (-0.5f * cfg.AirDensity * cd * cfg.CrossSectionArea * airSpeed);
            SimVec3 force = drag + MagnusForce(cfg, vAir, w, airSpeed) + KnuckleForceAt(cfg, in ball, pos, vAir, w, airSpeed);
            return force / SimMath.Max(1e-4f, cfg.Mass);
        }

        /// <summary>Knuckleball unsteady wake-shedding force at <see cref="SimBall.Position"/>.</summary>
        public static SimVec3 KnuckleForce(BallSimConfig cfg, in SimBall ball, SimVec3 v, SimVec3 w, float speed) =>
            KnuckleForceAt(cfg, in ball, ball.Position, v, w, speed);

        private static uint HashMix(uint x)
        {
            x += 0x9E3779B9u;
            x = (x ^ (x >> 16)) * 0x85EBCA6Bu;
            x = (x ^ (x >> 13)) * 0xC2B2AE35u;
            return x ^ (x >> 16);
        }

        private static float HashUnit(uint h) => (h & 0x00FFFFFFu) * (1f / 16777216f);

        private static SimVec3 KnuckleForceAt(BallSimConfig cfg, in SimBall ball, SimVec3 pos, SimVec3 v, SimVec3 w, float speed)
        {
            if (!ball.Knuckling || (cfg.KnuckleForceCoefficient <= 0f && cfg.KnuckleSlowWakeCoefficient <= 0f)
                || speed <= cfg.KnuckleMinSpeed || speed < Epsilon)
                return SimVec3.Zero;
            float maxSpinRad = SimMath.TwoPi * SimMath.Max(0.1f, cfg.KnuckleMaxSpinRevPerSec);
            float spinMag = w.Magnitude;
            if (spinMag >= maxSpinRad) return SimVec3.Zero;

            // Smooth C1 speed & spin-rate gates so unsteady wake shedding fades gently across 16.5-24.5 m/s.
            float uSpd = SimMath.Clamp01((speed - cfg.KnuckleMinSpeed) / SimMath.Max(Epsilon, cfg.KnuckleFullSpeed - cfg.KnuckleMinSpeed));
            float speedW = uSpd * uSpd * (3f - 2f * uSpd);
            float spFrac = SimMath.Clamp01(spinMag / maxSpinRad);
            float spinW = 1f - spFrac * spFrac;

            float flat = SimMath.Sqrt(v.X * v.X + v.Z * v.Z);
            if (flat < Epsilon) return SimVec3.Zero;
            SimVec3 side = new SimVec3(v.Z / flat, 0f, -v.X / flat);
            SimVec3 up = SimVec3.Cross(v / speed, side);
            SimVec3 d = (pos - ball.KnuckleOrigin).Flat;
            float s = d.Magnitude;

            float onsetDist = SimMath.Max(0.1f, cfg.KnuckleOnsetDistance);
            float uOn = SimMath.Clamp01(s / onsetDist);
            float onset = uOn * uOn * (3f - 2f * uOn);
            // Ground-effect wake suppression within 1 ball-diameter of the turf gives true C1 continuity through landing.
            float hGround = SimMath.Clamp01((pos.Y - cfg.Radius) / SimMath.Max(0.10f, 2f * cfg.Radius));
            float groundW = hGround * hGround * (3f - 2f * hGround);
            float envW = onset * groundW;
            if (envW <= 1e-5f) return SimVec3.Zero;

            // Hong, Chung, Nakayama & Asai (2010): unclamped band-limited stochastic multi-harmonic wake oscillation
            // around ~3.4 Hz coupled to slow residual ball-orientation rotation (|w|*s/v), with attenuated sub-Strouhal
            // flip mode (<=30% peak PSD) and independent chaotic vertical flutter. Raw force stays naturally below
            // KnuckleMaxForceN for >=95% of flight samples (RMS ~0.65-1.0 N; 2 N reached only at rare natural peaks).
            float diameter = SimMath.Max(0.05f, 2f * cfg.Radius);
            float kW = SimMath.TwoPi * SimMath.Max(0.005f, cfg.KnuckleWakeOscillationNumber) / diameter;
            uint seedKey = (uint)(SimMath.Clamp01(ball.KnuckleSeed) * 16777215f + 0.5f);
            uint h1 = HashMix(seedKey ^ 0xA511E9B3u);
            uint h2 = HashMix(h1 ^ 0x63D83595u);
            uint h3 = HashMix(h2 ^ 0x1B873593u);
            uint h4 = HashMix(h3 ^ 0xCC9E2D51u);
            uint h5 = HashMix(h4 ^ 0x85EBCA6Bu);
            uint h6 = HashMix(h5 ^ 0xC2B2AE35u);

            float polLat = (h1 & 1u) == 0u ? 1f : -1f;
            float polVert = (h3 & 1u) == 0u ? 1f : -1f;
            float phMain = HashUnit(h1 >> 1) * SimMath.TwoPi;
            float phHi = HashUnit(h5) * SimMath.TwoPi;
            float phLo = HashUnit(h6) * SimMath.TwoPi;
            float phSub = (2f * HashUnit(h2) - 1f) * cfg.KnucklePhaseJitterRad;
            float phVertMain = HashUnit(h3 >> 1) * SimMath.TwoPi;
            float phVertHi = HashUnit(HashMix(h5 ^ 0x9E3779B9u)) * SimMath.TwoPi;
            float phVertSub = (2f * HashUnit(h4) - 1f) * cfg.KnucklePhaseJitterRad;
            float fSubJit = 1f + cfg.KnuckleFreqJitterFraction * (2f * HashUnit(HashMix(h1 ^ 0x517CC1B7u)) - 1f);
            float fFastJit = 1f + cfg.KnuckleFastFreqJitterFraction * (2f * HashUnit(HashMix(h2 ^ 0x27D4EB2Du)) - 1f);
            float ampJit = 1f + cfg.KnuckleAmpJitterFraction * (2f * HashUnit(HashMix(h3 ^ 0x165667B1u)) - 1f);

            float kMain = kW * fFastJit;
            float kHi = kMain * 1.27f;
            float kLo = kMain * 0.73f;
            float kSub = kW * cfg.KnuckleSubharmonicRatio * fSubJit;
            float se = SimMath.Max(0f, s - 0.5f * onsetDist);
            // Slow residual seam/valve orientation rotation shifts wake separation phase along flight
            float phSpin = cfg.KnuckleSpinOrientationCoupling * (spinMag * se / SimMath.Max(1f, speed));

            float latWave = polLat * ampJit * (
                cfg.KnuckleForceCoefficient * SimMath.CosDeterministic(kMain * se + phMain + phSpin)
                + cfg.KnuckleSidebandHighCoefficient * SimMath.CosDeterministic(kHi * se + phHi - 0.7f * phSpin)
                + cfg.KnuckleSidebandLowCoefficient * SimMath.CosDeterministic(kLo * se + phLo + 0.5f * phSpin)
                + cfg.KnuckleSlowWakeCoefficient * SimMath.CosDeterministic(kSub * se + phSub + 0.35f * phSpin));
            float vertWave = polVert * ampJit * cfg.KnuckleVerticalScale * (
                cfg.KnuckleForceCoefficient * SimMath.CosDeterministic(1.03f * kMain * se + phVertMain - 0.8f * phSpin)
                + cfg.KnuckleSidebandHighCoefficient * SimMath.CosDeterministic(1.25f * kMain * se + phVertHi)
                + cfg.KnuckleSlowWakeCoefficient * SimMath.CosDeterministic(0.95f * kSub * se + phVertSub));

            float qDyn = 0.5f * cfg.AirDensity * cfg.CrossSectionArea * speed * speed * speedW * spinW * envW;
            float fSideRaw = qDyn * latWave;
            float fVertRaw = qDyn * vertWave;

            float cap = SimMath.Max(0.5f, cfg.KnuckleMaxForceN);
            SimVec3 rawVec = side * fSideRaw + up * fVertRaw;
            float rawMag = rawVec.Magnitude;
            if (rawMag <= 1e-5f) return SimVec3.Zero;
            // Strictly linear below 0.90*cap (zero distortion of normal samples); gentle C1 safety taper only above 0.90*cap.
            float knee = 0.90f * cap;
            if (rawMag <= knee) return rawVec;
            float cappedMag = knee + (cap - knee) * SimMath.TanhDeterministic((rawMag - knee) / SimMath.Max(0.1f, cap - knee));
            return rawVec * (cappedMag / rawMag);
        }

        public static float DragCoefficient(BallSimConfig cfg, float speed) => DragCoefficient(cfg, speed, 0f);

        private static float DragCrisisBlend(BallSimConfig cfg, float speed, float spinParameter, out float effSpeed, out float end)
        {
            const float refDensity = 1.225f;
            const float refRadius = 0.11f;
            const float refViscosity = 1.81e-5f;
            float reScale = (cfg.AirDensity / refDensity) * (cfg.Radius / refRadius) * (refViscosity / SimMath.Max(1e-7f, cfg.AirDynamicViscosity));
            effSpeed = speed * reScale;

            float shift = spinParameter > 0f ? cfg.SpinDragCrisisShift * SimMath.Min(spinParameter, 0.6f) : 0f;
            float start = SimMath.Max(1f, cfg.DragCrisisStartSpeed - shift);
            end = SimMath.Max(1f, cfg.DragCrisisEndSpeed - shift);
            if (effSpeed <= start) return 0f;
            if (effSpeed >= end || end - start <= Epsilon) return 1f;
            float u = SimMath.Clamp01((effSpeed - start) / (end - start));
            return u * u * u * (u * (u * 6f - 15f) + 10f);
        }

        private static float BaseDragFromBlend(BallSimConfig cfg, float s, float effSpeed, float end)
        {
            if (s <= 0f) return cfg.DragCoefficientLowSpeed;
            if (s >= 1f)
            {
                float riseStart = SimMath.Max(end, cfg.DragSupercriticalStartSpeed);
                float over = effSpeed - riseStart;
                if (over > 0f && cfg.DragSupercriticalSlope > 0f)
                {
                    float span = SimMath.Max(1f, cfg.DragSupercriticalRiseSpan);
                    float uOver = SimMath.Clamp01(over / span);
                    return cfg.DragCoefficientHighSpeed + cfg.DragSupercriticalSlope * span * (uOver * uOver * (3f - 2f * uOver));
                }
                return cfg.DragCoefficientHighSpeed;
            }
            return SimMath.Lerp(cfg.DragCoefficientLowSpeed, cfg.DragCoefficientHighSpeed, s);
        }

        public static float DragCoefficient(BallSimConfig cfg, float speed, float spinParameter)
        {
            float s = DragCrisisBlend(cfg, speed, spinParameter, out float effSpeed, out float end);
            return BaseDragFromBlend(cfg, s, effSpeed, end);
        }

        /// <summary>
        /// Total aerodynamic drag coefficient including spin-induced drag, sharing the exact shifted crisis blend
        /// so <c>Cd(v, Sp)</c> is strictly monotone non-increasing through the drag crisis for every spin parameter.
        /// </summary>
        public static float EffectiveDragCoefficient(BallSimConfig cfg, float speed, float spinParameter)
        {
            float s = DragCrisisBlend(cfg, speed, spinParameter, out float effSpeed, out float end);
            float cd = BaseDragFromBlend(cfg, s, effSpeed, end);
            if (speed > Epsilon && cfg.DragSpinFactor > 0f && spinParameter > 0f)
                cd += cfg.DragSpinFactor * SimMath.Min(1f, spinParameter) * (0.25f + 0.75f * s);
            return cd;
        }

        /// <summary>Velocity of the contact point (bottom of the ball) relative to the ground.</summary>
        public static SimVec3 ContactSlip(SimVec3 v, SimVec3 w, float r) =>
            new SimVec3(v.X + r * w.Z, 0f, v.Z - r * w.X);

        /// <summary>Spin for pure rolling at velocity v (topspin axis = Up x direction).</summary>
        public static SimVec3 RollingSpin(SimVec3 v, float r, float keepSideSpin) =>
            new SimVec3(v.Z / r, keepSideSpin, -v.X / r);

        private static void ApplyGroundFriction(ref SimVec3 v, ref SimVec3 w, BallSimConfig cfg, float dt)
        {
            float m = SimMath.Max(1e-4f, cfg.Mass);
            float r = SimMath.Max(1e-4f, cfg.Radius);
            SimVec3 slip = ContactSlip(v, w, r);
            float slipSpeed = slip.Magnitude;
            float sideSpin = w.Y * SimMath.Decay(dt, cfg.SideSpinGroundDecayTime);

            if (slipSpeed > 0.05f)
            {
                float jToRoll = slipSpeed * m / (1f + m * r * r / SimMath.Max(1e-6f, cfg.MomentOfInertia));
                float j = SimMath.Min(cfg.SlidingFriction * m * cfg.Gravity * dt, jToRoll);
                ApplyContactImpulse(ref v, ref w, slip / slipSpeed * -j, cfg);
                w = new SimVec3(w.X, sideSpin, w.Z);
                return;
            }

            float flatSpeed = SimMath.Sqrt(v.X * v.X + v.Z * v.Z);
            if (flatSpeed > 0f)
            {
                float decel = cfg.RollingResistance * cfg.Gravity + cfg.RollingDragPerSpeed * flatSpeed;
                float newSpeed = SimMath.Max(0f, flatSpeed - decel * dt);
                v = new SimVec3(v.X, 0f, v.Z) * (newSpeed / flatSpeed);
            }

            w = RollingSpin(v, r, sideSpin);
        }

        private static void ApplyContactImpulse(ref SimVec3 v, ref SimVec3 w, SimVec3 impulse, BallSimConfig cfg) =>
            ApplyContactImpulse(ref v, ref w, impulse, new SimVec3(0f, -cfg.Radius, 0f), cfg);

        internal static void ApplyContactImpulse(ref SimVec3 v, ref SimVec3 w, SimVec3 impulse, SimVec3 contactArm, BallSimConfig cfg)
        {
            float m = SimMath.Max(1e-4f, cfg.Mass);
            float moi = SimMath.Max(1e-6f, cfg.MomentOfInertia);
            v += impulse / m;
            w += SimVec3.Cross(contactArm, impulse) / moi;
        }

        private static void Bounce(ref SimVec3 v, ref SimVec3 w, BallSimConfig cfg)
        {
            float m = SimMath.Max(1e-4f, cfg.Mass);
            float r = cfg.Radius;
            float impactSpeed = -v.Y;
            float totalSpeed = v.Magnitude;
            float sinTheta = totalSpeed > Epsilon ? SimMath.Clamp01(impactSpeed / totalSpeed) : 1f;
            float oneMinus = 1f - sinTheta;

            float swardLoss = cfg.GrassCanopyDamping > 0f
                ? cfg.GrassCanopyDamping * SimMath.ExpDeterministic(-impactSpeed / SimMath.Max(0.2f, cfg.GrassCanopySpeedScale))
                : 0f;
            float e = cfg.GroundRestitution - cfg.GroundRestitutionSpeedLoss * (impactSpeed / 20f) - swardLoss;
            float eEff = SimMath.Clamp(e + cfg.GrazingBounceRestitutionBoost * oneMinus * oneMinus, 0.15f, 0.92f);
            float jn = m * (1f + eEff) * impactSpeed;
            v = new SimVec3(v.X, eEff * impactSpeed, v.Z);

            // Cross (2002) deformable contact-patch grip-slip impulse with signed longitudinal slip
            // (v_x - r*w_top)/v_x so backspin (>1) plows turf/pierces wet film while overspun topspin (<0)
            // remains completely smooth with zero artificial kink or plateau.
            SimVec3 slip = ContactSlip(v, w, r);
            float slipSpeed = slip.Magnitude;
            if (slipSpeed > Epsilon)
            {
                float flatSpeed = SimMath.Sqrt(v.X * v.X + v.Z * v.Z);
                float signedSlipRatio = 1f;
                if (flatSpeed > 0.5f)
                {
                    float longSlip = (slip.X * v.X + slip.Z * v.Z) / flatSpeed;
                    signedSlipRatio = longSlip / flatSpeed;
                }
                // Backspin (signedSlipRatio > 1) plows turf blades & pierces wet surface film; topspin (< 1) rolls with blades.
                float deltaU = SimMath.Clamp(signedSlipRatio - 1f, -1.25f, 0.85f);
                float plowMod = deltaU >= 0f
                    ? 1f + cfg.BounceTurfPlowFactor * deltaU
                    : SimMath.Max(0.32f, 1f + cfg.BounceTurfPlowFactor * cfg.BounceTopSpinReliefFactor * deltaU);
                // Shallow grazing hydroplaning reduces wet friction further unless backspin pierces the wet surface film.
                float hydroRelief = deltaU > cfg.WetHydroplaneBackspinThreshold ? cfg.WetHydroplaneBackspinRelief : 1.0f;
                float hydroScale = SimMath.Clamp(1f - cfg.WetSkidFrictionAngleScale * hydroRelief * oneMinus * oneMinus, 0.35f, 1f);
                float muEff = SimMath.Max(0.05f, cfg.BounceFriction * plowMod * hydroScale);

                float jToRoll = slipSpeed * m / (1f + m * r * r / SimMath.Max(1e-6f, cfg.MomentOfInertia));
                float jMax = (1f + cfg.GroundTangentialRestitution) * jToRoll;
                float jt = SimMath.Min(muEff * jn, jMax);
                ApplyContactImpulse(ref v, ref w, slip / slipSpeed * -jt, cfg);
            }

            if (SimMath.Abs(w.Y) > 1e-3f)
                w = new SimVec3(w.X, w.Y * SimMath.Clamp01(cfg.BounceSideSpinRetention), w.Z);
        }

        private static BallStepFlags CollideGoalFrames(SimVec3 p0, ref SimVec3 p, ref SimVec3 v, ref SimVec3 w,
            BallSimConfig cfg, PitchSpec pitch, float dt)
        {
            float d0 = pitch.HalfLength - SimMath.Abs(p0.Z);
            float d1 = pitch.HalfLength - SimMath.Abs(p.Z);
            if (d0 * d1 > 0f && SimMath.Abs(d0) > 1.5f && SimMath.Abs(d1) > 1.5f) return BallStepFlags.None;

            float side = p.Z >= 0f ? 1f : -1f;
            float pr = cfg.PostRadius;
            float zc = side * (pitch.HalfLength - pr);
            float px = pitch.GoalWidth * 0.5f + pr;
            float barY = pitch.GoalHeight + pr;
            float minDist = cfg.Radius + pr;
            var leftBottom = new SimVec3(-px, 0f, zc);
            var leftTop = new SimVec3(-px, barY, zc);
            var rightBottom = new SimVec3(px, 0f, zc);
            var rightTop = new SimVec3(px, barY, zc);

            BallStepFlags hitFlags = BallStepFlags.None;
            SimVec3 segStart = p0;
            SimVec3 segEnd = p;
            float remTime = dt;

            for (int iter = 0; iter < 3 && remTime > 1e-6f; iter++)
            {
                float best = 2f;
                int which = -1;
                if (SimGeometry.SweepSphereCapsule(segStart, segEnd, leftBottom, leftTop, minDist, out float h) && h < best) { best = h; which = 0; }
                if (SimGeometry.SweepSphereCapsule(segStart, segEnd, rightBottom, rightTop, minDist, out h) && h < best) { best = h; which = 1; }
                if (SimGeometry.SweepSphereCapsule(segStart, segEnd, leftTop, rightTop, minDist, out h) && h < best) { best = h; which = 2; }
                if (which < 0) break;

                SimVec3 a = which == 0 ? leftBottom : (which == 1 ? rightBottom : leftTop);
                SimVec3 b = which == 0 ? leftTop : rightTop;
                SimVec3 pc = best > 0f ? segStart + (segEnd - segStart) * best : segEnd;
                if (!ReflectPost(ref pc, ref v, ref w, a, b, minDist, cfg)) break;

                hitFlags |= which == 2 ? BallStepFlags.HitCrossbar : BallStepFlags.HitPost;
                float usedFrac = best > 0f && best < 1f ? best : 1f;
                remTime *= (1f - usedFrac);
                if (remTime > 1e-6f)
                {
                    segStart = pc;
                    segEnd = pc + v * remTime + new SimVec3(0f, -0.5f * cfg.Gravity * remTime * remTime, 0f);
                    v = new SimVec3(v.X, v.Y - cfg.Gravity * remTime, v.Z);
                    if (segEnd.Y < cfg.Radius) segEnd = new SimVec3(segEnd.X, cfg.Radius, segEnd.Z);
                }
                else
                {
                    segEnd = pc;
                }
            }

            if (hitFlags != BallStepFlags.None) p = segEnd;
            return hitFlags;
        }

        private static bool ReflectPost(ref SimVec3 p, ref SimVec3 v, ref SimVec3 w, SimVec3 a, SimVec3 b, float minDist,
            BallSimConfig cfg)
        {
            SimVec3 q = SimGeometry.ClosestOnSegment(p, a, b);
            SimVec3 d = p - q;
            float dist = d.Magnitude;
            SimVec3 n = dist > 1e-6f ? d / dist : -v.Normalized;
            if (n.SqrMagnitude < 0.5f) return false;
            float vn = SimVec3.Dot(v, n);
            if (vn >= 0f) return false;
            p = q + n * minDist;

            // Speed-dependent metallic frame restitution: 0.86 at low speed (~1.40 m FIFA 2m steel rebound) -> ~0.60 at 34 m/s.
            float impactNormal = -vn;
            float restitution = SimMath.Clamp(cfg.PostRestitution - cfg.PostRestitutionSpeedLoss * SimMath.Max(0f, impactNormal - 5f), 0.52f, 0.88f);

            float m = SimMath.Max(1e-4f, cfg.Mass);
            float r = cfg.Radius;
            float jn = m * (1f + restitution) * impactNormal;
            v -= n * ((1f + restitution) * vn);

            SimVec3 contactArm = n * -r;
            SimVec3 vContact = v + SimVec3.Cross(w, contactArm);
            SimVec3 vt = vContact - n * SimVec3.Dot(vContact, n);
            float vtSpeed = vt.Magnitude;
            if (vtSpeed > Epsilon)
            {
                float jToZero = vtSpeed * m / (1f + m * r * r / SimMath.Max(1e-6f, cfg.MomentOfInertia));
                float jMax = (1f + cfg.PostTangentialRestitution) * jToZero;
                float jt = SimMath.Min(cfg.PostBounceFriction * jn, jMax);
                ApplyContactImpulse(ref v, ref w, (vt / vtSpeed) * -jt, contactArm, cfg);
            }

            return true;
        }

        /// <summary>
        /// Continuous swept segment-vs-quad exterior netting collision (roof top, outer side walls, sloped back drape)
        /// so fast balls up to MaxSpeed (45 m/s) outside the goal mouth can never tunnel through exterior netting.
        /// </summary>
        private static void CollideExteriorNet(SimVec3 p0, ref SimVec3 p, ref SimVec3 v, ref SimVec3 w,
            BallSimConfig cfg, PitchSpec pitch)
        {
            float side = (SimMath.Abs(p.Z) >= SimMath.Abs(p0.Z) ? p.Z : p0.Z) >= 0f ? 1f : -1f;
            float z0 = p0.Z * side;
            float z1 = p.Z * side;
            float r = cfg.Radius;
            float goalLine = pitch.HalfLength;
            float maxNetZ = goalLine + cfg.NetDepth + r;
            if (z0 < goalLine - r && z1 < goalLine - r) return;
            if (z0 > maxNetZ + 1f && z1 > maxNetZ + 1f) return;

            float halfW = pitch.GoalWidth * 0.5f;
            float gh = pitch.GoalHeight;
            float e = cfg.NetRestitution;
            float tKeep = cfg.NetExteriorTangentialKeep;
            float wKeep = cfg.NetExteriorSpinKeep;
            float roofY = gh + r;
            float roofMaxZ = goalLine + cfg.NetTopDepth + r;

            // 1. Progressive sagging roof netting exterior surface: sags >=0.06 m under ball weight and rolls off
            //    toward the back/side of the goal rather than parking on a rigid horizontal shelf.
            float zAbs = p.Z * side;
            if (zAbs >= goalLine - r * 0.5f && zAbs <= roofMaxZ && SimMath.Abs(p.X) <= halfW + r)
            {
                float zFrac = SimMath.Clamp01((zAbs - goalLine) / SimMath.Max(0.2f, cfg.NetTopDepth));
                float xFrac = 1f - SimMath.Clamp01(SimMath.Abs(p.X) / SimMath.Max(0.5f, halfW));
                float roofSag = cfg.NetRoofMaxSag * (0.45f + 0.55f * xFrac) * (0.5f + 0.5f * zFrac);
                float sagRoofY = roofY - roofSag;
                if (p0.Y >= sagRoofY - 0.08f && p.Y < sagRoofY && p.Y >= gh - cfg.NetRoofMaxSag - r)
                {
                    p = new SimVec3(p.X, sagRoofY, p.Z);
                    float outZ = v.Z * side;
                    float slopePush = cfg.NetRoofSlopeAccel * 0.008f; // progressive gravity roll-off toward back drape
                    float newVz = (outZ * tKeep + slopePush) * side;
                    float newVy = v.Y < -0.5f ? -v.Y * e : 0f;
                    v = new SimVec3(v.X * tKeep, newVy, newVz);
                    w *= wKeep;
                    return;
                }
            }

            // 2. Swept side netting exterior planes x = +-(halfW + r).
            float sidePlane = halfW + r;
            for (int sx = -1; sx <= 1; sx += 2)
            {
                float x0s = p0.X * sx;
                float x1s = p.X * sx;
                if (x0s >= sidePlane - 1e-4f && x1s < sidePlane && x0s > x1s + 1e-6f)
                {
                    float f = SimMath.Clamp01((x0s - sidePlane) / (x0s - x1s));
                    SimVec3 hit = p0 + (p - p0) * f;
                    float hz = hit.Z * side;
                    if (hz >= goalLine - r * 0.5f && hz <= maxNetZ && hit.Y <= roofY)
                    {
                        p = new SimVec3(sx * sidePlane, hit.Y, hit.Z);
                        if (v.X * sx < 0f) v = new SimVec3(-v.X * e, v.Y * tKeep, v.Z * tKeep);
                        w *= wKeep;
                        return;
                    }
                }
            }

            // 3. Swept sloped back netting exterior plane z_back(y) = goalLine + Lerp(NetDepth, NetTopDepth, y/gh) + r.
            float BackPlane(float yVal) => goalLine + SimMath.Lerp(cfg.NetDepth, cfg.NetTopDepth, SimMath.Clamp01(yVal / SimMath.Max(0.1f, gh))) + r;
            float d0 = z0 - BackPlane(p0.Y);
            float d1 = z1 - BackPlane(p.Y);
            if (d0 >= -1e-4f && d1 < 0f && d0 > d1 + 1e-6f)
            {
                float f = SimMath.Clamp01(d0 / (d0 - d1));
                SimVec3 hit = p0 + (p - p0) * f;
                if (SimMath.Abs(hit.X) <= sidePlane && hit.Y <= roofY)
                {
                    float bpZ = BackPlane(hit.Y);
                    p = new SimVec3(hit.X, hit.Y, bpZ * side);
                    float vz = v.Z * side;
                    if (vz < 0f) v = new SimVec3(v.X * tKeep, v.Y * tKeep, (-vz * e) * side);
                    w *= wKeep;
                }
            }
        }

        private static void StepInNet(ref SimBall ball, BallSimConfig cfg, PitchSpec pitch, float dt)
        {
            float r = cfg.Radius;
            float side = ball.InNet;
            SimVec3 v = ball.Velocity;
            float speed = v.Magnitude;
            if (speed > Epsilon)
            {
                float cd = DragCoefficient(cfg, speed, 0f);
                v += v * (-0.5f * cfg.AirDensity * cd * cfg.CrossSectionArea * speed * dt / SimMath.Max(1e-4f, cfg.Mass));
            }
            v += new SimVec3(0f, -cfg.Gravity * dt, 0f);

            float maxX = pitch.GoalWidth * 0.5f - r;
            float maxY = pitch.GoalHeight - r;
            float nearZ = pitch.HalfLength + r;
            float e = cfg.NetRestitution;
            float sideComp = SimMath.Max(0.05f, cfg.NetSideCompliance);
            float kSpring = cfg.NetMembraneStiffness;
            float cLin = cfg.NetMembraneLinearDamping;
            float cQuad = cfg.NetMembraneQuadDamping;
            float cTang = cfg.NetTangentialDamping;
            float slackDepth = SimMath.Max(0.05f, cfg.NetSlackTakeupDepth);
            float hShift = cfg.NetHysteresisVelShift;
            float hVel = SimMath.Max(0.25f, cfg.NetHysteresisVelScale);
            float unloadMin = SimMath.Clamp01(cfg.NetUnloadStiffnessScale);
            float unloadDamp = SimMath.Max(1f, cfg.NetUnloadDampingScale);
            float cubicK = cfg.NetCubicStiffnessFactor;

            float x = ball.Position.X + v.X * dt;
            float y = ball.Position.Y + v.Y * dt;
            float z = (ball.Position.Z + v.Z * dt) * side;
            float vx = v.X, vy = v.Y, vz = v.Z * side;
            bool touchingMesh = false;

            // Smooth Hunt-Crossley progressive twine slack ramp, hyperbolic catenary barrier, & loading/unloading
            // hysteresis: smoothly arrests shots up to 45 m/s inside compliance without rigid-wall slamming (<1 m/s rebound).
            float ComputeMembraneAccel(float pen, float compliance, float vn)
            {
                float uSlack = SimMath.Clamp01(pen / slackDepth);
                float slackRamp = uSlack * uSlack * (3f - 2f * uSlack);
                float penRatio = SimMath.Clamp(pen / compliance, 0f, 0.96f);
                float pen2 = penRatio * penRatio;
                float catenaryBarrier = 1f + cubicK * pen2 / SimMath.Max(0.08f, 1f - pen2);
                float unload = 0.5f * (1f + SimMath.TanhDeterministic((vn - hShift) / hVel));
                float sScale = SimMath.Lerp(unloadMin, 1.0f, unload);
                float dScale = SimMath.Lerp(unloadDamp, 1.0f, unload);
                // Quadratic twine-drape brake applies strictly on backward unloading (vn < 0): zero effect on loading peak g
                // and zero freezing of slow spring relaxation back into the goal, while capping 15-45 m/s rebound < 1.0 m/s.
                float quadUnload = vn < 0f ? (cQuad * unloadDamp * 52.0f * (-vn)) : 0f;
                return -kSpring * sScale * pen * catenaryBarrier
                       - ((cLin + cQuad * SimMath.Abs(vn)) * dScale + quadUnload) * vn * slackRamp;
            }

            // 1. Elastic side-netting pocket (+X / -X), semi-implicit Euler.
            if (SimMath.Abs(x) > maxX)
            {
                touchingMesh = true;
                float sgn = x >= 0f ? 1f : -1f;
                float pen = SimMath.Abs(x) - maxX;
                float uSlack = SimMath.Clamp01(pen / slackDepth);
                float slackRamp = uSlack * uSlack * (3f - 2f * uSlack);
                float aNormal = ComputeMembraneAccel(pen, sideComp, vx * sgn);
                vx += sgn * aNormal * dt;
                float tDamp = 1f / (1f + cTang * slackRamp * dt);
                vy *= tDamp;
                vz *= tDamp;
                x = ball.Position.X + vx * dt;
                float hardX = maxX + sideComp;
                if (SimMath.Abs(x) > hardX) { x = sgn * hardX; if (vx * sgn > 0f) vx = -vx * e; }
            }

            // 2. Elastic roof-netting pocket (+Y), semi-implicit Euler.
            if (y > maxY)
            {
                touchingMesh = true;
                float pen = y - maxY;
                float uSlack = SimMath.Clamp01(pen / slackDepth);
                float slackRamp = uSlack * uSlack * (3f - 2f * uSlack);
                float aNormal = ComputeMembraneAccel(pen, sideComp, vy);
                vy += aNormal * dt;
                float tDamp = 1f / (1f + cTang * slackRamp * dt);
                vx *= tDamp;
                vz *= tDamp;
                y = ball.Position.Y + vy * dt;
                float hardY = maxY + sideComp;
                if (y > hardY) { y = hardY; if (vy > 0f) vy = -vy * e; }
            }

            // 3. Hunt-Crossley catenary back-net pocket: zero force at penetration=0, progressive barrier up to 45 m/s.
            float tHeight = SimMath.Clamp01(y / SimMath.Max(0.1f, pitch.GoalHeight));
            float netZ = pitch.HalfLength + SimMath.Lerp(cfg.NetDepth, cfg.NetTopDepth, tHeight);
            float maxBackZ = SimMath.Max(nearZ, netZ - r);
            float compliance = SimMath.Max(0.05f, cfg.NetPocketCompliance);
            float hardMaxZ = maxBackZ + compliance;
            if (z > maxBackZ)
            {
                touchingMesh = true;
                float pen = z - maxBackZ;
                float uSlack = SimMath.Clamp01(pen / slackDepth);
                float slackRamp = uSlack * uSlack * (3f - 2f * uSlack);
                float aBack = ComputeMembraneAccel(pen, compliance, vz);
                vz += aBack * dt;
                float tDamp = 1f / (1f + cTang * slackRamp * dt);
                vx *= tDamp;
                vy *= tDamp;
                z = ball.Position.Z * side + vz * dt;
                if (z > hardMaxZ)
                {
                    z = hardMaxZ;
                    if (vz > 0f) vz = -vz * e;
                }
            }

            // Gentle goal-mouth net-skirt settle: hysteretic back-net already stops direct shots >1.1 m behind
            // the line; any oblique side-netting trickle reaching the mouth skirt settles softly without escaping pitch.
            if (z < nearZ + cfg.NetMouthSkirtZone && vz < 0f)
                vz *= SimMath.Decay(dt, cfg.NetMouthSkirtDecayTime);
            if (z < nearZ)
            {
                z = nearZ;
                if (vz < 0f) vz = 0f;
            }

            // Turf inside the goal box: real turf spin-bounce coupling & rolling drag + net-floor corner settling
            // (eliminates low-speed vertical/back-net pig-tail loops so the ball drops and settles monotonically).
            if (y <= r)
            {
                y = r;
                if (vy < -cfg.RestVerticalSpeed)
                {
                    SimVec3 vb = new SimVec3(vx, vy, vz * side);
                    SimVec3 wb = ball.Spin;
                    Bounce(ref vb, ref wb, cfg);
                    vx = vb.X;
                    vy = vb.Y * SimMath.Clamp01(cfg.NetTurfRestitution / SimMath.Max(0.1f, cfg.GroundRestitution));
                    vz = vb.Z * side;
                    ball.Spin = wb;
                }
                else
                {
                    vy = 0f;
                }
                float groundDamp = SimMath.Decay(dt, cfg.NetGroundDampingTime);
                vx *= groundDamp;
                vz *= groundDamp;
            }

            // Net-floor corner settling: when touching back/side twine near the ground at low speed,
            // damp vertical/lateral micro-bounces monotonically while allowing stretched twine to relax to maxBackZ.
            float speedSq = vx * vx + vy * vy + vz * vz;
            if (touchingMesh && y <= r + 0.22f && speedSq < cfg.NetCornerSettleSpeed * cfg.NetCornerSettleSpeed)
            {
                float cDamp = SimMath.Decay(dt, cfg.NetCornerDampingTime);
                vx *= cDamp;
                if (vz >= 0f || z <= maxBackZ + 0.02f) vz *= cDamp;
                if (vy > 0f) vy *= cDamp;
            }

            // Re-verify sloped back-net compliance boundary at the finalized height y so zero overhang occurs.
            float finalTH = SimMath.Clamp01(y / SimMath.Max(0.1f, pitch.GoalHeight));
            float finalHardMaxZ = SimMath.Max(nearZ, pitch.HalfLength + SimMath.Lerp(cfg.NetDepth, cfg.NetTopDepth, finalTH) - r) + compliance;
            if (z > finalHardMaxZ)
            {
                z = finalHardMaxZ;
                if (vz > 0f) vz = -vz * e;
            }

            if (y <= r + Epsilon && (vx * vx + vy * vy + vz * vz) < cfg.StopSpeed * cfg.StopSpeed)
            {
                vx = 0f; vy = 0f; vz = 0f;
            }

            ball.Position = new SimVec3(x, y, z * side);
            ball.Velocity = new SimVec3(vx, vy, vz * side);
            ball.Spin *= SimMath.Decay(dt, touchingMesh ? cfg.NetMeshSpinDecayTime : cfg.NetAirSpinDecayTime);
            ball.Grounded = y <= r + Epsilon && SimMath.Abs(vy) <= Epsilon;
        }
    }
}
