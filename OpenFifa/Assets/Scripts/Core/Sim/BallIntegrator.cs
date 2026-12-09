namespace OpenFifa.Core
{
    /// <summary>
    /// Deterministic semi-implicit Euler ball integrator, meant to run at 120 Hz or faster.
    /// Models gravity, quadratic drag with a drag crisis, Magnus lift, spin decay, sliding and rolling friction,
    /// bounces with restitution and spin/velocity coupling, goal-frame collisions and net capture.
    /// Out-of-play is a rules decision and lives in <see cref="MatchSim"/>; this class only moves the ball.
    /// Goal-frame contacts are swept (segment vs capsule), so a 45 m/s ball cannot tunnel through a post.
    /// For AI ball prediction use <see cref="PredictBall"/> or the helpers in <see cref="BallFlight"/>.
    /// </summary>
    public static class BallIntegrator
    {
        private const float Epsilon = 1e-4f;

        /// <summary>Advances <paramref name="ball"/> by one substep of <paramref name="dt"/> seconds.</summary>
        public static BallStepFlags Step(ref SimBall ball, BallSimConfig cfg, PitchSpec pitch, float dt)
        {
            if (ball.InNet != 0)
            {
                StepInNet(ref ball, cfg, pitch, dt);
                return BallStepFlags.None;
            }

            BallStepFlags flags = BallStepFlags.None;
            SimVec3 p0 = ball.Position;
            float m = cfg.Mass;
            float r = cfg.Radius;
            SimVec3 v = ball.Velocity;
            SimVec3 w = ball.Spin;

            // Aerodynamic forces: drag opposes velocity (more of it with spin in the air), Magnus lift along w x v,
            // and the knuckle wobble of a fast ball with almost no spin.
            float speed = v.Magnitude;
            float cd = DragCoefficient(cfg, speed);
            if (!ball.Grounded && speed > Epsilon) cd += cfg.DragSpinFactor * SimMath.Min(1f, cfg.Radius * w.Magnitude / speed);
            SimVec3 drag = v * (-0.5f * cfg.AirDensity * cd * cfg.CrossSectionArea * speed);
            SimVec3 force = drag;

            if (ball.Grounded)
            {
                // Ground contact: the normal force cancels gravity. Apply gentle ground swerve only when side spin
                // and ground speed exceed the threshold so zero-spin ground rolls stay strictly straight.
                force = new SimVec3(force.X, 0f, force.Z);
                v = new SimVec3(v.X, 0f, v.Z);
                if (cfg.GroundSwerveCoefficient > 0f && SimMath.Abs(w.Y) > 3f && v.Magnitude > 2f)
                    force += SimVec3.Cross(new SimVec3(0f, w.Y, 0f), v) * cfg.GroundSwerveCoefficient;
                v += force * (dt / m);
                ApplyGroundFriction(ref v, ref w, cfg, dt);
            }
            else
            {
                force += MagnusForce(cfg, v, w, speed) + KnuckleForce(cfg, ball, v, w, speed);
                v += force * (dt / m) + new SimVec3(0f, -cfg.Gravity * dt, 0f);
                float spinDecay = SimMath.Decay(dt, cfg.AirSpinDecayTime);
                w *= spinDecay;
            }

            SimVec3 p = ball.Position + v * dt;

            // Ground contact / bounce.
            if (p.Y < r)
            {
                p = new SimVec3(p.X, r, p.Z);
                if (!ball.Grounded && v.Y < -cfg.RestVerticalSpeed)
                {
                    Bounce(ref v, ref w, cfg);
                    flags |= BallStepFlags.Bounced;
                }
                else
                {
                    if (!ball.Grounded) flags |= BallStepFlags.StartedRolling;
                    v = new SimVec3(v.X, 0f, v.Z);
                    ball.Grounded = true;
                }
            }
            else if (ball.Grounded && p.Y > r + Epsilon)
            {
                ball.Grounded = false;
            }

            flags |= CollideGoalFrames(p0, ref p, ref v, ref w, cfg, pitch);
            // A knuckle shot stops wobbling once it hits the ground or the frame.
            if (ball.Knuckling && (ball.Grounded || flags != BallStepFlags.None)) ball.ClearKnuckle();

            // Net capture: the ball has wholly crossed the goal line inside the mouth.
            float halfGoal = pitch.GoalWidth * 0.5f;
            if (SimMath.Abs(p.Z) > pitch.HalfLength + r && SimMath.Abs(p.X) < halfGoal && p.Y < pitch.GoalHeight)
            {
                ball.InNet = p.Z > 0f ? 1 : -1;
                flags |= BallStepFlags.EnteredNet;
            }

            v = SimVec3.ClampMagnitude(v, cfg.MaxSpeed);
            w = SimVec3.ClampMagnitude(w, cfg.MaxSpin);
            if (ball.Grounded && v.SqrMagnitude < cfg.StopSpeed * cfg.StopSpeed)
            {
                v = SimVec3.Zero;
                w = new SimVec3(0f, w.Y * 0.9f, 0f);
            }

            ball.Position = p;
            ball.Velocity = v;
            ball.Spin = w;
            return flags;
        }

        /// <summary>
        /// Ball state after <paramref name="seconds"/> of free flight (no players), stepped with the real integrator
        /// at <paramref name="dt"/> (default 120 Hz, the match sim's ball rate). Works on a copy: allocation-free.
        /// </summary>
        public static SimBall PredictBall(SimBall ball, BallSimConfig cfg, PitchSpec pitch, float seconds, float dt = 1f / 120f)
        {
            int steps = (int)(seconds / dt + 0.5f);
            for (int i = 0; i < steps; i++) Step(ref ball, cfg, pitch, dt);
            return ball;
        }

        /// <summary>Runs <paramref name="steps"/> substeps on a copy of the ball (AI prediction, tests).</summary>
        public static SimBall Predict(SimBall ball, BallSimConfig cfg, PitchSpec pitch, float dt, int steps)
        {
            for (int i = 0; i < steps; i++) Step(ref ball, cfg, pitch, dt);
            return ball;
        }

        /// <summary>
        /// Lift coefficient C_L for a spin parameter Sp = r|w|/|v| (0 for no spin). See
        /// <see cref="BallSimConfig.UseSpinParameterLift"/>.
        /// </summary>
        public static float LiftCoefficient(BallSimConfig cfg, float spinParameter)
        {
            if (spinParameter <= 0f) return 0f;
            return cfg.LiftScale * spinParameter / (cfg.LiftSaturation * spinParameter + cfg.LiftLinear);
        }

        /// <summary>
        /// Magnus force on a ball moving at <paramref name="v"/> with spin <paramref name="w"/> (in the air).
        /// <paramref name="speed"/> is |v|.
        /// </summary>
        public static SimVec3 MagnusForce(BallSimConfig cfg, SimVec3 v, SimVec3 w, float speed)
        {
            SimVec3 wxv = SimVec3.Cross(w, v);
            if (!cfg.UseSpinParameterLift) return wxv * cfg.MagnusCoefficient;
            float spin = w.Magnitude;
            if (spin < Epsilon || speed < Epsilon) return SimVec3.Zero;
            // |w x v| = spin * speed * sin(angle); the lift acts on the spin component across the flight path.
            return wxv * EffectiveMagnusCoefficient(cfg, spin, speed);
        }

        /// <summary>
        /// The factor S with F = S (w x v) at this spin and speed: the linear coefficient, or
        /// 0.5 rho A C_L(Sp) |v| / |w| for the spin-parameter model. Used by aim helpers (curl pre-aim).
        /// </summary>
        public static float EffectiveMagnusCoefficient(BallSimConfig cfg, float spin, float speed)
        {
            if (!cfg.UseSpinParameterLift) return cfg.MagnusCoefficient;
            if (spin < Epsilon || speed < Epsilon) return 0f;
            float sp = cfg.Radius * spin / speed;
            return 0.5f * cfg.AirDensity * cfg.CrossSectionArea * LiftCoefficient(cfg, sp) * speed / spin;
        }

        /// <summary>
        /// Knuckleball force for a <see cref="KickStyle.Knuckle"/> strike (<see cref="SimBall.Knuckling"/>): side and
        /// vertical wobble for a fast ball with (almost) no spin. It is a smooth function of the flat distance flown
        /// from <see cref="SimBall.KnuckleOrigin"/> and of the per-strike <see cref="SimBall.KnuckleSeed"/>, so it is
        /// continuous in any direction of play, every strike wobbles its own way, and replays and AI prediction from
        /// the same state agree. Uses <see cref="SimMath.SinDeterministic"/> so platforms agree bit for bit. Zero below
        /// <see cref="BallSimConfig.KnuckleMinSpeed"/> or with a spin parameter above
        /// <see cref="BallSimConfig.KnuckleMaxSpinParameter"/>.
        /// </summary>
        public static SimVec3 KnuckleForce(BallSimConfig cfg, in SimBall ball, SimVec3 v, SimVec3 w, float speed)
        {
            if (!ball.Knuckling || cfg.KnuckleForceCoefficient <= 0f || speed <= cfg.KnuckleMinSpeed) return SimVec3.Zero;
            float sp = cfg.Radius * w.Magnitude / speed;
            if (sp >= cfg.KnuckleMaxSpinParameter) return SimVec3.Zero;
            float weight = (1f - sp / cfg.KnuckleMaxSpinParameter)
                           * SimMath.Clamp01((speed - cfg.KnuckleMinSpeed) / SimMath.Max(Epsilon, cfg.KnuckleFullSpeed - cfg.KnuckleMinSpeed));

            float flat = SimMath.Sqrt(v.X * v.X + v.Z * v.Z);
            if (flat < Epsilon) return SimVec3.Zero;
            // Side axis (horizontal, right of travel) and an "up" axis across the path.
            SimVec3 side = new SimVec3(v.Z / flat, 0f, -v.X / flat);
            SimVec3 up = SimVec3.Cross(v / speed, side);
            SimVec3 d = (ball.Position - ball.KnuckleOrigin).Flat;
            float s = d.Magnitude;
            float k = SimMath.TwoPi / SimMath.Max(1f, cfg.KnuckleWavelength);
            float seed = ball.KnuckleSeed * SimMath.TwoPi;
            float s1 = SimMath.SinDeterministic(k * s + seed);
            float s2 = SimMath.SinDeterministic(0.77f * k * s + 2.7f * seed + 1.9f);
            float q = 0.5f * cfg.AirDensity * cfg.CrossSectionArea * speed * speed * cfg.KnuckleForceCoefficient * weight;
            return side * (q * s1) + up * (q * 0.6f * s2);
        }

        public static float DragCoefficient(BallSimConfig cfg, float speed)
        {
            if (speed <= cfg.DragCrisisStartSpeed) return cfg.DragCoefficientLowSpeed;
            if (speed >= cfg.DragCrisisEndSpeed) return cfg.DragCoefficientHighSpeed;
            float t = (speed - cfg.DragCrisisStartSpeed) / (cfg.DragCrisisEndSpeed - cfg.DragCrisisStartSpeed);
            return SimMath.Lerp(cfg.DragCoefficientLowSpeed, cfg.DragCoefficientHighSpeed, t);
        }

        /// <summary>Velocity of the contact point (bottom of the ball) relative to the ground.</summary>
        public static SimVec3 ContactSlip(SimVec3 v, SimVec3 w, float r) =>
            new SimVec3(v.X + r * w.Z, 0f, v.Z - r * w.X);

        /// <summary>Spin for pure rolling at velocity v (topspin axis = Up x direction).</summary>
        public static SimVec3 RollingSpin(SimVec3 v, float r, float keepSideSpin) =>
            new SimVec3(v.Z / r, keepSideSpin, -v.X / r);

        private static void ApplyGroundFriction(ref SimVec3 v, ref SimVec3 w, BallSimConfig cfg, float dt)
        {
            float m = cfg.Mass;
            float r = cfg.Radius;
            SimVec3 slip = ContactSlip(v, w, r);
            float slipSpeed = slip.Magnitude;
            float sideSpin = w.Y * SimMath.Decay(dt, 0.6f);

            if (slipSpeed > 0.05f)
            {
                // Kinetic friction at the contact point, capped at the impulse that would reach pure rolling.
                float jToRoll = slipSpeed * m / (1f + m * r * r / cfg.MomentOfInertia);
                float j = SimMath.Min(cfg.SlidingFriction * m * cfg.Gravity * dt, jToRoll);
                ApplyContactImpulse(ref v, ref w, slip / slipSpeed * -j, cfg);
                w = new SimVec3(w.X, sideSpin, w.Z);
                return;
            }

            // Pure rolling: rolling resistance slows the ball, spin follows velocity.
            float flatSpeed = SimMath.Sqrt(v.X * v.X + v.Z * v.Z);
            if (flatSpeed > 0f)
            {
                float decel = cfg.RollingResistance * cfg.Gravity + cfg.RollingDragPerSpeed * flatSpeed;
                float newSpeed = SimMath.Max(0f, flatSpeed - decel * dt);
                v = new SimVec3(v.X, 0f, v.Z) * (newSpeed / flatSpeed);
            }

            w = RollingSpin(v, r, sideSpin);
        }

        /// <summary>Applies an impulse J at the contact point (0, -r, 0): changes v and spin together.</summary>
        private static void ApplyContactImpulse(ref SimVec3 v, ref SimVec3 w, SimVec3 impulse, BallSimConfig cfg)
        {
            v += impulse / cfg.Mass;
            SimVec3 contactArm = new SimVec3(0f, -cfg.Radius, 0f);
            w += SimVec3.Cross(contactArm, impulse) / cfg.MomentOfInertia;
        }

        private static void Bounce(ref SimVec3 v, ref SimVec3 w, BallSimConfig cfg)
        {
            float m = cfg.Mass;
            float impactSpeed = -v.Y;
            float e = SimMath.Clamp(cfg.GroundRestitution - cfg.GroundRestitutionSpeedLoss * (impactSpeed / 20f), 0.2f, 0.95f);
            float jn = m * (1f + e) * impactSpeed;
            v = new SimVec3(v.X, e * impactSpeed, v.Z);

            // Tangential friction impulse (Cross's bouncing-ball model): topspin kicks on, backspin checks up.
            SimVec3 slip = ContactSlip(v, w, cfg.Radius);
            float slipSpeed = slip.Magnitude;
            if (slipSpeed > 1e-4f)
            {
                float jToRoll = slipSpeed * m / (1f + m * cfg.Radius * cfg.Radius / cfg.MomentOfInertia);
                float jt = SimMath.Min(cfg.BounceFriction * jn, jToRoll);
                ApplyContactImpulse(ref v, ref w, slip / slipSpeed * -jt, cfg);
            }
        }

        private static BallStepFlags CollideGoalFrames(SimVec3 p0, ref SimVec3 p, ref SimVec3 v, ref SimVec3 w,
            BallSimConfig cfg, PitchSpec pitch)
        {
            // Only bother near either goal line (at either end of this substep's motion).
            float d0 = pitch.HalfLength - SimMath.Abs(p0.Z);
            float d1 = pitch.HalfLength - SimMath.Abs(p.Z);
            if (SimMath.Abs(d0) > 1.5f && SimMath.Abs(d1) > 1.5f) return BallStepFlags.None;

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

            // Swept test against all three members; respond to the earliest contact only.
            float best = 2f;
            int which = -1;
            if (SimGeometry.SweepSphereCapsule(p0, p, leftBottom, leftTop, minDist, out float h) && h < best) { best = h; which = 0; }
            if (SimGeometry.SweepSphereCapsule(p0, p, rightBottom, rightTop, minDist, out h) && h < best) { best = h; which = 1; }
            if (SimGeometry.SweepSphereCapsule(p0, p, leftTop, rightTop, minDist, out h) && h < best) { best = h; which = 2; }
            if (which < 0) return BallStepFlags.None;

            SimVec3 a = which == 0 ? leftBottom : (which == 1 ? rightBottom : leftTop);
            SimVec3 b = which == 0 ? leftTop : rightTop;
            // Overlapping from the start: resolve at the end position (as a static contact).
            SimVec3 pc = best > 0f ? p0 + (p - p0) * best : p;
            if (!Reflect(ref pc, ref v, ref w, a, b, minDist, cfg.PostRestitution)) return BallStepFlags.None;
            p = pc;
            return which == 2 ? BallStepFlags.HitCrossbar : BallStepFlags.HitPost;
        }

        /// <summary>Pushes the ball out of the capsule [a, b] and reflects an approaching velocity. False if separating.</summary>
        private static bool Reflect(ref SimVec3 p, ref SimVec3 v, ref SimVec3 w, SimVec3 a, SimVec3 b, float minDist,
            float restitution)
        {
            SimVec3 q = SimGeometry.ClosestOnSegment(p, a, b);
            SimVec3 d = p - q;
            float dist = d.Magnitude;
            SimVec3 n = dist > 1e-6f ? d / dist : -v.Normalized;
            float vn = SimVec3.Dot(v, n);
            if (vn >= 0f) return false;
            p = q + n * minDist;
            v -= n * ((1f + restitution) * vn);
            w *= 0.6f;
            return true;
        }

        private static void StepInNet(ref SimBall ball, BallSimConfig cfg, PitchSpec pitch, float dt)
        {
            float r = cfg.Radius;
            SimVec3 v = ball.Velocity * SimMath.Decay(dt, cfg.NetDampingTime);
            v += new SimVec3(0f, -cfg.Gravity * dt, 0f);
            SimVec3 p = ball.Position + v * dt;

            float side = ball.InNet;
            float maxX = pitch.GoalWidth * 0.5f - r;
            float maxY = pitch.GoalHeight - r;
            float nearZ = pitch.HalfLength + r;
            float farZ = pitch.HalfLength + cfg.NetDepth - r;
            float e = cfg.NetRestitution;

            float x = p.X, y = p.Y, z = p.Z * side;
            float vx = v.X, vy = v.Y, vz = v.Z * side;
            if (x > maxX) { x = maxX; vx = -vx * e; }
            if (x < -maxX) { x = -maxX; vx = -vx * e; }
            if (y > maxY) { y = maxY; vy = -vy * e; }
            if (y < r) { y = r; vy = vy < 0f ? -vy * e : vy; }
            if (z > farZ) { z = farZ; vz = -vz * e; }
            if (z < nearZ) { z = nearZ; vz = vz < 0f ? -vz * e : vz; }

            ball.Position = new SimVec3(x, y, z * side);
            ball.Velocity = new SimVec3(vx, vy, vz * side);
            ball.Spin *= SimMath.Decay(dt, 0.3f);
            ball.Grounded = y <= r + Epsilon;
        }
    }
}
