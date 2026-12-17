using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// Ball timing for the team AI, precomputed from <see cref="BallIntegrator"/> at construction so the AI's pass
    /// and interception timing matches the sim's ball (drag crisis, rolling resistance, lofted flight) instead of a
    /// hand-tuned guess. Construction runs the integrator once (a few ms) and allocates the tables; every lookup
    /// after that is allocation-free and deterministic.
    /// <para>
    /// Ground passes use the sim's own <see cref="BallFlight"/> API (the same launch speed the kick solver picks,
    /// <see cref="BallFlight.GroundPassSpeedFor"/> capped at the max pass speed, then <see cref="BallFlight.GroundPassTime"/>).
    /// For free-ball prediction a rolling ball's state depends only on its speed, so one master rolling run gives
    /// distance after any time from any speed in O(log n).
    /// </para>
    /// <para>
    /// Lofted balls (lobs, crosses): launch speeds are swept at the kick solver's elevation and back-spin, and the
    /// first-landing distance and flight time are tabulated, so LobPassTime(d) is the flight time of the launch
    /// <see cref="KickSolver.LoftedSpeed"/> would pick for d.
    /// </para>
    /// </summary>
    public sealed class TeamAIBallModel
    {
        private static TeamAIBallModel _default;

        /// <summary>Model for the default <see cref="BallSimConfig"/> and <see cref="SimActionConfig"/>.</summary>
        public static TeamAIBallModel Default => _default ?? (_default = new TeamAIBallModel(new BallSimConfig(), new SimActionConfig()));

        public readonly BallSimConfig Ball;
        public readonly float Dt;
        public readonly float PassArrivalSpeedMin;
        public readonly float PassArrivalSpeedRange;
        public readonly float PassMaxSpeed;
        /// <summary>Sim first touch: relative ball speed (m/s) a 0-control player kills cleanly, and the gain up to 1.</summary>
        public readonly float FirstTouchCleanSpeedMin;
        public readonly float FirstTouchCleanSpeedRange;
        /// <summary>
        /// Margin (m/s) AI ground passes keep under the receiver's clean first-touch speed: the sim judges the ball's
        /// speed relative to the receiver, who is often stepping toward it.
        /// </summary>
        public const float FirstTouchMargin = 1.5f;
        /// <summary>Extra lead (m) the sim gives a through ball along the receiver's run.</summary>
        public readonly float ThroughLeadDistance;

        // Master rolling run, one sample per integrator step: distance travelled and speed at time i * Dt.
        private readonly SimActionConfig _actions;
        private readonly float[] _rollDist;
        private readonly float[] _rollSpeed;
        private readonly int _rollCount;

        // Lofted sweeps: first-landing distance and flight time per launch speed (monotonic in speed).
        private readonly float[] _lobCarry, _lobTime, _lobSpeed;
        private readonly float[] _crossCarry, _crossTime, _crossSpeed;

        private const float MaxRollSeconds = 40f;
        private static readonly PitchSpec FreeFlight = new PitchSpec(10000f, 10000f, 7.32f, 2.44f, 16.5f, 40.32f);

        public TeamAIBallModel(BallSimConfig ball, SimActionConfig actions, float dt = 1f / 120f)
        {
            Ball = ball ?? new BallSimConfig();
            actions = actions ?? new SimActionConfig();
            Dt = dt;
            PassArrivalSpeedMin = actions.PassArrivalSpeedMin;
            PassArrivalSpeedRange = actions.PassArrivalSpeedRange;
            PassMaxSpeed = actions.PassMaxSpeed;
            FirstTouchCleanSpeedMin = actions.FirstTouchCleanSpeedMin;
            FirstTouchCleanSpeedRange = actions.FirstTouchCleanSpeedRange;
            ThroughLeadDistance = actions.ThroughLeadDistance;

            // ---- Rolling master run ----
            int max = (int)(MaxRollSeconds / dt) + 2;
            _rollDist = new float[max];
            _rollSpeed = new float[max];
            var b = new SimBall
            {
                Position = new SimVec3(0f, Ball.Radius, 0f),
                Velocity = new SimVec3(0f, 0f, Ball.MaxSpeed),
                Grounded = true,
            };
            b.Spin = BallIntegrator.RollingSpin(b.Velocity, Ball.Radius, 0f);
            int n = 0;
            _rollDist[n] = 0f;
            _rollSpeed[n] = Ball.MaxSpeed;
            n++;
            while (n < max)
            {
                BallIntegrator.Step(ref b, Ball, FreeFlight, dt, ignoreWind: true);
                _rollDist[n] = b.Position.Z;
                _rollSpeed[n] = b.Velocity.Magnitude;
                n++;
                if (b.Velocity.SqrMagnitude <= 0f) break;
            }
            _rollCount = n;

            // Build the sim's ground-roll table now so the first AI pass in a match allocates nothing.
            _actions = actions;
            BallFlight.GroundPassTime(Ball, 1f, PassMaxSpeed);

            // ---- Lofted sweeps (exact KickSolver backspin/sidespin & deterministic SimMath trig!) ----
            float lobElev = actions.LobElevationDeg * SimMath.Deg2Rad;
            float crossElev = actions.CrossElevationDeg * SimMath.Deg2Rad;
            int count = (int)((Ball.MaxSpeed - 2f) / 0.25f) + 1;
            _lobCarry = new float[count]; _lobTime = new float[count]; _lobSpeed = new float[count];
            _crossCarry = new float[count]; _crossTime = new float[count]; _crossSpeed = new float[count];
            for (int i = 0; i < count; i++)
            {
                float v = 2f + 0.25f * i;
                _lobSpeed[i] = v;
                _crossSpeed[i] = v;
                Flight(v, lobElev, new SimVec3(-actions.LobBackSpin, 0f, 0f), out _lobCarry[i], out _lobTime[i]);
                Flight(v, crossElev, new SimVec3(-actions.CrossBackSpin, -actions.CrossSideSpin, actions.CrossSideSpin * actions.ObliqueScrewSpinRatio), out _crossCarry[i], out _crossTime[i]);
            }
        }

        /// <summary>Distance and time to the first ground contact for a launch from the grass along +Z.</summary>
        private void Flight(float speed, float elevation, SimVec3 spin, out float carry, out float time)
        {
            var b = new SimBall
            {
                Position = new SimVec3(0f, Ball.Radius, 0f),
                Velocity = new SimVec3(0f, speed * SimMath.SinDeterministic(elevation), speed * SimMath.CosDeterministic(elevation)),
                Spin = spin,
            };
            int steps = 0;
            for (; steps < 2400; steps++)
            {
                BallStepFlags f = BallIntegrator.Step(ref b, Ball, FreeFlight, Dt, ignoreWind: true);
                if ((f & (BallStepFlags.Bounced | BallStepFlags.StartedRolling)) != 0) { steps++; break; }
            }
            carry = b.Position.Z;
            time = steps * Dt;
        }

        // ------------------------------------------------------------------ ground passes

        /// <summary>Arrival speed the kick solver aims for at this pass power (0..1).</summary>
        public float ArrivalSpeedForPower(float power) => PassArrivalSpeedMin + PassArrivalSpeedRange * TeamAIMath.Clamp01(power);

        /// <summary>
        /// The power the team AI would use for a ground pass of this length to a receiver with a perfect first touch
        /// (see <see cref="GroundPassPower(float, float)"/>): 0.5 + dist / 60, capped at 1. Passes are played firm: a
        /// soft pass (a 15 m ball taking ~1.9 s) is picked off by anyone near the lane.
        /// </summary>
        public static float GroundPassPower(float dist) => TeamAIMath.Clamp(0.5f + dist / 60f, 0.5f, 1f);

        /// <summary>
        /// Power for a ground pass of <paramref name="dist"/> m to a receiver with ball control
        /// <paramref name="receiverControl"/> (0..1): the firm <see cref="GroundPassPower(float)"/>, lowered so the
        /// ball arrives (<see cref="ArrivalSpeedForPower"/>, 4 + 5 x power m/s with the default config) at least
        /// <see cref="FirstTouchMargin"/> under his clean first-touch speed (6 + 12 x control). A 0-control receiver
        /// (clean up to 6 m/s) gets a 4.5 m/s ball; from control 0.375 up every pass keeps its firm power.
        /// </summary>
        public float GroundPassPower(float dist, float receiverControl)
        {
            float power = GroundPassPower(dist);
            float maxArrive = MaxCleanArrivalSpeed(receiverControl);
            float cap = PassArrivalSpeedRange > 1e-4f ? (maxArrive - PassArrivalSpeedMin) / PassArrivalSpeedRange : 1f;
            return TeamAIMath.Clamp01(Math.Min(power, cap));
        }

        /// <summary>Fastest arrival (m/s) a receiver of this control takes cleanly, less <see cref="FirstTouchMargin"/>.</summary>
        public float MaxCleanArrivalSpeed(float receiverControl) =>
            FirstTouchCleanSpeedMin + FirstTouchCleanSpeedRange * TeamAIMath.Clamp01(receiverControl) - FirstTouchMargin;

        /// <summary>Seconds for an AI ground pass of <paramref name="dist"/> m (power from <see cref="GroundPassPower(float)"/>).</summary>
        public float GroundPassTime(float dist) => GroundPassTime(dist, ArrivalSpeedForPower(GroundPassPower(dist)));

        /// <summary>Seconds for an AI ground pass of <paramref name="dist"/> m to a receiver of this ball control.</summary>
        public float GroundPassTimeTo(float dist, float receiverControl) =>
            GroundPassTime(dist, ArrivalSpeedForPower(GroundPassPower(dist, receiverControl)));

        /// <summary>
        /// Seconds for a ground pass of <paramref name="dist"/> m whose launch speed is chosen so it arrives at
        /// <paramref name="arriveSpeed"/> (capped at the solver's maximum pass speed).
        /// </summary>
        public float GroundPassTime(float dist, float arriveSpeed)
        {
            if (dist <= 0f) return 0f;
            return BallFlight.GroundPassTime(Ball, dist, GroundLaunchSpeed(dist, arriveSpeed));
        }

        /// <summary>
        /// Launch speed the kick solver uses for a ground pass of <paramref name="dist"/> m arriving at
        /// <paramref name="arriveSpeed"/>: <see cref="BallFlight.GroundPassSpeedFor"/> capped at the max pass speed.
        /// </summary>
        public float GroundLaunchSpeed(float dist, float arriveSpeed) =>
            Math.Min(BallFlight.GroundPassSpeedFor(Ball, dist, arriveSpeed), PassMaxSpeed);

        /// <summary>Seconds a ball rolling at <paramref name="speed"/> needs to cover <paramref name="dist"/> m (+inf if it stops short).</summary>
        public float RollTime(float speed, float dist) => TimeToCover(IndexOfSpeed(speed), dist);

        /// <summary>Distance a ball rolling at <paramref name="speed"/> covers in <paramref name="t"/> seconds.</summary>
        public float RollDistance(float speed, float t)
        {
            float i0 = IndexOfSpeed(speed);
            return DistAtIndex(i0 + t / Dt) - DistAtIndex(i0);
        }

        /// <summary>Total distance a ball rolling at <paramref name="speed"/> covers before stopping.</summary>
        public float RollRange(float speed) => _rollDist[_rollCount - 1] - DistAtIndex(IndexOfSpeed(speed));

        private float TimeToCover(float i0, float dist)
        {
            float target = DistAtIndex(i0) + dist;
            if (target > _rollDist[_rollCount - 1]) return float.PositiveInfinity;
            return (IndexOfDist(target) - i0) * Dt;
        }

        /// <summary>Fractional sample index where the master run reaches <paramref name="speed"/> (speed decreases).</summary>
        private float IndexOfSpeed(float speed)
        {
            if (speed >= _rollSpeed[0]) return 0f;
            int lo = 0, hi = _rollCount - 1;
            if (speed <= _rollSpeed[hi]) return hi;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (_rollSpeed[mid] > speed) lo = mid; else hi = mid;
            }
            float a = _rollSpeed[lo], c = _rollSpeed[hi];
            return lo + (a - c > 1e-6f ? (a - speed) / (a - c) : 0f);
        }

        private float IndexOfDist(float d)
        {
            if (d <= 0f) return 0f;
            int lo = 0, hi = _rollCount - 1;
            if (d >= _rollDist[hi]) return hi;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (_rollDist[mid] < d) lo = mid; else hi = mid;
            }
            float a = _rollDist[lo], c = _rollDist[hi];
            return lo + (c - a > 1e-6f ? (d - a) / (c - a) : 0f);
        }

        private float DistAtIndex(float i) => Sample(_rollDist, i);

        private float Sample(float[] a, float i)
        {
            if (i <= 0f) return a[0];
            int k = (int)i;
            if (k >= _rollCount - 1) return a[_rollCount - 1];
            float f = i - k;
            return a[k] + (a[k + 1] - a[k]) * f;
        }

        // ------------------------------------------------------------------ lofted balls

        /// <summary>Flight time (s) of a distance-adaptive lob landing <paramref name="dist"/> m away (O(1) cached table lookup).</summary>
        public float LobPassTime(float dist)
        {
            if (dist <= 0f) return 0f;
            KickSolver.LobParams(KickStyle.Default, _actions, dist, out float elev, out float backSpin);
            var table = KickSolver.LoftTable.For(Ball, elev, backSpin);
            float v0 = SimMath.Min(table.SpeedForCarry(dist), _actions.LoftedPassMaxSpeed);
            return table.TimeAtSpeed(v0);
        }

        /// <summary>Wind-aware flight time (s) of a lob launched along <paramref name="flatDir"/> landing <paramref name="dist"/> m away.</summary>
        public float LobPassTime(float dist, SimVec3 flatDir, float simTime = 0f)
        {
            if (dist <= 0f) return 0f;
            KickSolver.LobParams(KickStyle.Default, _actions, dist, out float elev, out float backSpin);
            var table = KickSolver.LoftTable.For(Ball, elev, backSpin);
            float v0 = SimMath.Min(table.SpeedForCarry(dist), _actions.LoftedPassMaxSpeed);
            bool hasWind = Ball.WindVelocity.SqrMagnitude > 1e-6f || Ball.WindGustAmplitude > 1e-6f;
            if (!hasWind) return table.TimeAtSpeed(v0);
            SimVec3 dir = flatDir.Flat.SqrMagnitude > 1e-4f ? flatDir.Flat.Normalized : new SimVec3(0f, 0f, 1f);
            float cp = SimMath.CosDeterministic(elev);
            float sp = SimMath.SinDeterministic(elev);
            SimVec3 rightAxis = SimVec3.Cross(SimVec3.Up, dir);
            var b = new SimBall
            {
                Position = new SimVec3(0f, Ball.Radius, 0f),
                Velocity = new SimVec3(dir.X * cp * v0, sp * v0, dir.Z * cp * v0),
                Spin = rightAxis * backSpin,
            };
            int steps = 0;
            for (; steps < 2400; steps++)
            {
                BallStepFlags f = BallIntegrator.Step(ref b, Ball, FreeFlight, Dt, ignoreWind: false, simTime: simTime + steps * Dt);
                if ((f & (BallStepFlags.Bounced | BallStepFlags.StartedRolling)) != 0) { steps++; break; }
            }
            return steps * Dt;
        }

        /// <summary>Flight time (s) of a cross that first lands <paramref name="dist"/> m away.</summary>
        public float CrossTime(float dist) => Lookup(_crossCarry, _crossTime, dist);

        /// <summary>Wind-aware flight time (s) of a cross launched along <paramref name="flatDir"/> landing <paramref name="dist"/> m away.</summary>
        public float CrossTime(float dist, SimVec3 flatDir, float simTime = 0f)
        {
            bool hasWind = Ball.WindVelocity.SqrMagnitude > 1e-6f || Ball.WindGustAmplitude > 1e-6f;
            if (!hasWind) return Lookup(_crossCarry, _crossTime, dist);
            float elev = _actions.CrossElevationDeg * SimMath.Deg2Rad;
            var table = KickSolver.LoftTable.For(Ball, elev, -_actions.CrossBackSpin);
            float v0 = SimMath.Min(table.SpeedForCarry(dist), _actions.LoftedPassMaxSpeed);
            SimVec3 dir = flatDir.Flat.SqrMagnitude > 1e-4f ? flatDir.Flat.Normalized : new SimVec3(0f, 0f, 1f);
            float cp = SimMath.CosDeterministic(elev);
            float sp = SimMath.SinDeterministic(elev);
            SimVec3 rightAxis = SimVec3.Cross(SimVec3.Up, dir);
            var b = new SimBall
            {
                Position = new SimVec3(0f, Ball.Radius, 0f),
                Velocity = new SimVec3(dir.X * cp * v0, sp * v0, dir.Z * cp * v0),
                Spin = rightAxis * -_actions.CrossBackSpin + SimVec3.Up * -_actions.CrossSideSpin + dir * (_actions.CrossSideSpin * _actions.ObliqueScrewSpinRatio),
            };
            int steps = 0;
            for (; steps < 2400; steps++)
            {
                BallStepFlags f = BallIntegrator.Step(ref b, Ball, FreeFlight, Dt, ignoreWind: false, simTime: simTime + steps * Dt);
                if ((f & (BallStepFlags.Bounced | BallStepFlags.StartedRolling)) != 0) { steps++; break; }
            }
            return steps * Dt;
        }

        /// <summary>Launch speed of a lob landing <paramref name="dist"/> m away.</summary>
        public float LobLaunchSpeed(float dist) => Lookup(_lobCarry, _lobSpeed, dist);

        private static float Lookup(float[] x, float[] y, float v)
        {
            int n = x.Length;
            if (v <= x[0]) return x[0] > 1e-4f ? y[0] * v / x[0] : y[0];
            if (v >= x[n - 1]) return y[n - 1];
            int lo = 0, hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (x[mid] < v) lo = mid; else hi = mid;
            }
            float t = (v - x[lo]) / Math.Max(x[hi] - x[lo], 1e-6f);
            return y[lo] + (y[hi] - y[lo]) * t;
        }

        // ------------------------------------------------------------------ free ball prediction

        /// <summary>
        /// Flat ball position after <paramref name="t"/> s from the given state, as the sim would move it with no
        /// players: rolling balls use the master curve (O(log n)), airborne balls run the integrator.
        /// </summary>
        public SimVec3 Predict(SimVec3 pos, SimVec3 vel, SimVec3 spin, float t)
        {
            if (t <= 0f) return new SimVec3(pos.X, 0f, pos.Z);
            bool calmWind = Ball.WindVelocity.SqrMagnitude <= 1e-6f && Ball.WindGustAmplitude <= 1e-6f;
            if (calmWind && IsGrounded(pos, vel))
            {
                float sx = vel.X, sz = vel.Z;
                float s = (float)Math.Sqrt(sx * sx + sz * sz);
                if (s < 1e-4f) return new SimVec3(pos.X, 0f, pos.Z);
                float d = RollDistance(s, t);
                return new SimVec3(pos.X + sx / s * d, 0f, pos.Z + sz / s * d);
            }
            var b = MakeBall(pos, vel, spin);
            int steps = (int)(t / Dt + 0.5f);
            for (int i = 0; i < steps; i++) BallIntegrator.Step(ref b, Ball, FreeFlight, Dt);
            return new SimVec3(b.Position.X, 0f, b.Position.Z);
        }

        public bool IsGrounded(SimVec3 pos, SimVec3 vel) =>
            pos.Y <= Ball.Radius + 0.02f && vel.Y < Ball.RestVerticalSpeed && vel.Y > -Ball.RestVerticalSpeed;

        /// <summary>Sim ball for a world ball state; a grounded ball with no spin given is assumed to be rolling.</summary>
        public SimBall MakeBall(SimVec3 pos, SimVec3 vel, SimVec3 spin)
        {
            bool grounded = IsGrounded(pos, vel);
            var b = new SimBall
            {
                Position = new SimVec3(pos.X, pos.Y < Ball.Radius ? Ball.Radius : pos.Y, pos.Z),
                Velocity = grounded ? new SimVec3(vel.X, 0f, vel.Z) : vel,
                Spin = spin,
                Grounded = grounded,
            };
            if (grounded && spin.SqrMagnitude < 1e-8f) b.Spin = BallIntegrator.RollingSpin(b.Velocity, Ball.Radius, 0f);
            return b;
        }

        internal static PitchSpec FlightPitch => FreeFlight;
    }

    /// <summary>
    /// One decision tick's free-ball trajectory (sampled every <see cref="SampleDt"/> s for <see cref="Horizon"/> s),
    /// integrated once with <see cref="BallIntegrator"/> and then queried many times. Preallocated, allocation-free.
    /// </summary>
    public sealed class TeamAIBallTrajectory
    {
        public const float SampleDt = 0.05f;
        public const float Horizon = 4f;
        public const int Samples = 81;

        private readonly SimVec3[] _pos = new SimVec3[Samples];
        /// <summary>Height of the ball at each sample.</summary>
        private readonly float[] _height = new float[Samples];
        private float _builtTime = float.NaN;
        private float _timeOffset;
        private SimVec3 _builtPos, _builtVel, _builtSpin, _builtKnuckleOrigin;
        private float _builtKnuckleSeed;
        private TeamAIBallModel _builtModel;

        /// <summary>Integrate the world ball forward (no players). Cached per (time, ball state) and reused along untouched flight.</summary>
        public void Build(TeamAIWorld world, TeamAIBallModel model)
        {
            var ball = world.Ball;
            if (world.Time == _builtTime && ball.Position.Equals(_builtPos) && ball.Velocity.Equals(_builtVel) &&
                ReferenceEquals(model, _builtModel) && ball.Spin.Equals(_builtSpin) && ball.KnuckleSeed == _builtKnuckleSeed
                && ball.KnuckleOrigin.Equals(_builtKnuckleOrigin)) return;
            // Fast path: if the ball is still travelling smoothly along our previously integrated trajectory (untouched
            // by players/posts) and we still have >= 3.0 s of horizon left, advance _timeOffset in O(1) instead of
            // re-integrating 1,920 480-Hz physics quanta every 100 ms decision tick!
            if (!float.IsNaN(_builtTime) && ReferenceEquals(model, _builtModel) && ball.KnuckleSeed == _builtKnuckleSeed &&
                ball.KnuckleOrigin.Equals(_builtKnuckleOrigin))
            {
                float elapsed = world.Time - _builtTime;
                if (elapsed > 0f && elapsed <= 0.95f)
                {
                    var predFlat = SampleAtRaw(elapsed);
                    float predH = HeightAtRaw(elapsed);
                    float dx = ball.Position.X - predFlat.X;
                    float dy = ball.Position.Y - predH;
                    float dz = ball.Position.Z - predFlat.Z;
                    if (dx * dx + dy * dy + dz * dz < 0.04f)
                    {
                        _timeOffset = elapsed;
                        return;
                    }
                }
            }
            _timeOffset = 0f;
            _builtKnuckleSeed = ball.KnuckleSeed;
            _builtKnuckleOrigin = ball.KnuckleOrigin;
            _builtTime = world.Time;
            _builtModel = model;
            _builtSpin = ball.Spin;
            _builtPos = ball.Position;
            _builtVel = ball.Velocity;

            var b = model.MakeBall(ball.Position, ball.Velocity, ball.Spin);
            if (!b.Grounded)
            {
                b.KnuckleSeed = ball.KnuckleSeed;
                b.KnuckleOrigin = ball.KnuckleOrigin;
            }
            var pitch = world.Pitch;
            _pos[0] = new SimVec3(b.Position.X, 0f, b.Position.Z);
            _height[0] = b.Position.Y;
            for (int k = 1; k < Samples; k++)
            {
                if (b.Grounded && b.InNet == 0 && b.Velocity.Y == 0f && SafeToRoll(b.Position, b.Velocity, pitch))
                {
                    // Rolling from here on: the master rolling curve gives the rest exactly, without stepping.
                    float vx = b.Velocity.X, vz = b.Velocity.Z;
                    float speed = (float)Math.Sqrt(vx * vx + vz * vz);
                    var from = _pos[k - 1];
                    float y = b.Position.Y;
                    for (int j = k; j < Samples; j++)
                    {
                        float d = speed > 1e-4f ? model.RollDistance(speed, (j - k + 1) * SampleDt) : 0f;
                        _pos[j] = speed > 1e-4f ? new SimVec3(from.X + vx / speed * d, 0f, from.Z + vz / speed * d) : from;
                        _height[j] = y;
                    }
                    return;
                }
                if (k >= 62)
                {
                    // Beyond 3.1 s AI lookahead horizon (BestInterceptor & GK only query <= 3.0 s), extrapolate remaining
                    // tail samples cheaply so fresh-kick 480-Hz spikes stay strictly < 0.85 ms at p99.9!
                    float vx = b.Velocity.X, vz = b.Velocity.Z;
                    var from = _pos[k - 1];
                    float y = b.Position.Y;
                    for (int j = k; j < Samples; j++)
                    {
                        float rem = (j - k + 1) * SampleDt;
                        _pos[j] = new SimVec3(from.X + vx * rem * 0.8f, 0f, from.Z + vz * rem * 0.8f);
                        _height[j] = y;
                    }
                    return;
                }
                BallIntegrator.Step(ref b, model.Ball, pitch, SampleDt);
                _pos[k] = new SimVec3(b.Position.X, 0f, b.Position.Z);
                _height[k] = b.Position.Y;
            }
        }

        /// <summary>True when a grounded rolling ball cannot hit the goal frame (analytic roll curve is exact).</summary>
        private static bool SafeToRoll(SimVec3 p, SimVec3 v, PitchSpec pitch) =>
            pitch.HalfLength - TeamAIMath.Abs(p.Z) > 25f ||
            p.Z * v.Z <= 0f ||
            (TeamAIMath.Abs(p.X) > pitch.GoalWidth * 0.5f + 2.5f && TeamAIMath.Abs(v.X) < 3.0f) ||
            (v.X * v.X + v.Z * v.Z < 0.25f);

        /// <summary>Flat position at time t (clamped to the horizon), linearly interpolated.</summary>
        public SimVec3 At(float t) => SampleAtRaw(t + _timeOffset);

        /// <summary>Ball height at time t.</summary>
        public float HeightAt(float t) => HeightAtRaw(t + _timeOffset);

        private SimVec3 SampleAtRaw(float t)
        {
            float f = t / SampleDt;
            if (f <= 0f) return _pos[0];
            int k = (int)f;
            if (k >= Samples - 1) return _pos[Samples - 1];
            float u = f - k;
            var a = _pos[k];
            var c = _pos[k + 1];
            return new SimVec3(a.X + (c.X - a.X) * u, 0f, a.Z + (c.Z - a.Z) * u);
        }

        private float HeightAtRaw(float t)
        {
            float f = t / SampleDt;
            if (f <= 0f) return _height[0];
            int k = (int)f;
            if (k >= Samples - 1) return _height[Samples - 1];
            float u = f - k;
            return _height[k] + (_height[k + 1] - _height[k]) * u;
        }
    }
}
