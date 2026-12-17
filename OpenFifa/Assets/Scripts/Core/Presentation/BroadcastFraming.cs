using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// Engine-free framing maths for the side-on broadcast camera: where the ball sits on screen, how far the framing
    /// may trail the ball (so fast play into a goalmouth is never lost) and how tall things are in pixels.
    /// </summary>
    public static class BroadcastFraming
    {
        /// <summary>Ball height on screen, as a fraction from the top (FC-style: a little below centre).</summary>
        public const float BallScreenFromTop = 0.57f;

        /// <summary>Horizontal lead (m) towards the goal the team in possession attacks.</summary>
        public const float AttackLeadMetres = 5f;

        /// <summary>
        /// Upward pitch (degrees) to add after aiming straight at a point so that the point lands
        /// <paramref name="fromTop"/> of the way down the screen (0.5 = centre), for a vertical FOV in degrees.
        /// </summary>
        public static float PitchUpDegrees(float verticalFovDegrees, float fromTop)
        {
            double half = verticalFovDegrees * 0.5 * Math.PI / 180.0;
            double ndc = (fromTop - 0.5) * 2.0; // 0 at centre, +1 at the bottom edge
            return (float)(Math.Atan(ndc * Math.Tan(half)) * 180.0 / Math.PI);
        }

        /// <summary>
        /// Screen fraction from the top at which a point lies when it is <paramref name="belowAxisDegrees"/> below the
        /// optical axis (inverse of <see cref="PitchUpDegrees"/>).
        /// </summary>
        public static float FromTopForAngle(float verticalFovDegrees, float belowAxisDegrees)
        {
            double half = verticalFovDegrees * 0.5 * Math.PI / 180.0;
            double ndc = Math.Tan(belowAxisDegrees * Math.PI / 180.0) / Math.Tan(half);
            return (float)(0.5 + ndc * 0.5);
        }

        /// <summary>
        /// Hard follow limit: the smoothed framing value never trails <paramref name="target"/> by more than
        /// <paramref name="maxOffset"/> (the edge of the dead zone), whatever the damping.
        /// </summary>
        public static float ClampFollow(float framed, float target, float maxOffset)
        {
            if (framed > target + maxOffset) return target + maxOffset;
            if (framed < target - maxOffset) return target - maxOffset;
            return framed;
        }

        /// <summary>
        /// Critically damped spring towards <paramref name="target"/> (the same integrator as Unity's Mathf.SmoothDamp,
        /// without a speed limit), engine-free so the follow logic can be tested.
        /// </summary>
        public static float SmoothDamp(float current, float target, ref float velocity, float smoothTime, float dt)
        {
            if (dt <= 0f) return current;
            smoothTime = Math.Max(1e-4f, smoothTime);
            float omega = 2f / smoothTime;
            float x = omega * dt;
            float exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
            float change = current - target;
            float temp = (velocity + omega * change) * dt;
            velocity = (velocity - omega * temp) * exp;
            float output = target + (change + temp) * exp;
            if ((target - current > 0f) == (output > target))
            {
                // No overshoot past the target.
                output = target;
                velocity = 0f;
            }
            return output;
        }

        /// <summary>Largest framing speed (m/s) carried out of the dead-zone edge (a hard-hit ball, not a teleport).</summary>
        public const float MaxFollowSpeed = 35f;

        /// <summary>
        /// One axis of the broadcast follow: smooth towards <paramref name="target"/>, then hold the hard dead-zone edge
        /// (<see cref="ClampFollow"/>) around the ball. While the edge holds the framing, the framing moves with the ball,
        /// so the spring's velocity becomes the ball's (<paramref name="ballVelocity"/> on this axis). When the edge
        /// releases (the ball slows after a long ball) the spring carries on from that speed: zeroing it (the old code)
        /// made the camera stop dead at the release and then crawl back up to speed.
        /// </summary>
        public static float FollowAxis(float framed, ref float velocity, float target, float ball, float ballVelocity,
            float maxOffset, float smoothTime, float dt)
        {
            float next = SmoothDamp(framed, target, ref velocity, smoothTime, dt);
            float held = ClampFollow(next, ball, maxOffset);
            if (held != next)
                velocity = ballVelocity > MaxFollowSpeed ? MaxFollowSpeed : (ballVelocity < -MaxFollowSpeed ? -MaxFollowSpeed : ballVelocity);
            return held;
        }

        /// <summary>Seconds the follow eases back in after a presentation cut hands the camera back.</summary>
        public const float ResumeEaseSeconds = 0.4f;
        /// <summary>Follow responsiveness right at the hand-back, as a fraction of normal (eases up to 1).</summary>
        public const float ResumeMinResponse = 0.25f;

        /// <summary>
        /// Follow smoothing time <paramref name="sinceResume"/> seconds after a hand-back (e.g. the offside camera
        /// cut ends): starts at <paramref name="baseSmoothTime"/> / <see cref="ResumeMinResponse"/> (a gentle start
        /// from rest) and eases (smoothstep) back to <paramref name="baseSmoothTime"/> over
        /// <paramref name="easeSeconds"/>. The hard dead-zone edge still applies, so the ball stays in frame.
        /// </summary>
        public static float ResumeSmoothTime(float baseSmoothTime, float sinceResume, float easeSeconds = ResumeEaseSeconds)
        {
            if (easeSeconds <= 0f || sinceResume >= easeSeconds) return baseSmoothTime;
            float t = sinceResume <= 0f ? 0f : sinceResume / easeSeconds;
            float s = t * t * (3f - 2f * t);
            float response = ResumeMinResponse + (1f - ResumeMinResponse) * s;
            return baseSmoothTime / response;
        }

        /// <summary>On-screen size in pixels of an object <paramref name="sizeMetres"/> tall at a distance (perspective).</summary>
        public static float Pixels(float sizeMetres, float distance, float verticalFovDegrees, float screenHeight)
        {
            if (distance <= 1e-3f) return float.PositiveInfinity;
            double half = verticalFovDegrees * 0.5 * Math.PI / 180.0;
            return (float)(sizeMetres * screenHeight / (2.0 * distance * Math.Tan(half)));
        }

        /// <summary>
        /// Visual ball scale so it is at least <paramref name="minPixels"/> across: 1 when it already is, else the
        /// factor needed, capped at <paramref name="maxScale"/>.
        /// </summary>
        public static float BallScale(float truePixels, float minPixels, float maxScale)
        {
            if (truePixels <= 0.01f) return 1f;
            float k = minPixels / truePixels;
            return k < 1f ? 1f : (k > maxScale ? maxScale : k);
        }

        /// <summary>Maximum broadcast camera angular pan velocity (deg/s) to prevent nauseating whip-panning on fast switches.</summary>
        public const float MaxYawDegreesPerSecond = 34f;
        /// <summary>Maximum broadcast camera angular pan acceleration (deg/s^2) for broadcast ease-in/ease-out.</summary>
        public const float MaxYawAccelDegreesPerSecond2 = 60f;
        public const float MaxPitchDegreesPerSecond = 18f;
        public const float MaxPitchAccelDegreesPerSecond2 = 45f;

        /// <summary>Clamps per-frame camera yaw change so fast cross-field switches stay broadcast-smooth.</summary>
        public static float ClampYawStep(float previousYawDeg, float targetYawDeg, float dt, float maxDegPerSec = MaxYawDegreesPerSecond)
        {
            if (dt <= 0f || maxDegPerSec <= 0f) return targetYawDeg;
            float delta = WrapDegrees(targetYawDeg - previousYawDeg);
            float limit = maxDegPerSec * dt;
            if (delta > limit) delta = limit;
            else if (delta < -limit) delta = -limit;
            return previousYawDeg + delta;
        }

        private static float WrapDegrees(float delta)
        {
            while (delta > 180f) delta -= 360f;
            while (delta < -180f) delta += 360f;
            return delta;
        }

        /// <summary>
        /// Critically damped 2nd-order step with explicit velocity and acceleration caps (ease-in / ease-out, zero whip-pan).
        /// </summary>
        public static float SmoothDampCapped(float current, float target, ref float velocity, float smoothTime,
            float maxSpeed, float maxAccel, float dt, bool isAngleDeg = false, BroadcastFramingConfig cfg = null)
        {
            if (dt <= 0f) return current;
            var c = cfg ?? BroadcastFramingConfig.Default;
            float prevVel = velocity;
            float effTarget = isAngleDeg ? current + WrapDegrees(target - current) : target;
            float dist = effTarget - current;
            float next = SmoothDamp(current, effTarget, ref velocity, smoothTime, dt);
            float desiredVel = (next - current) / dt;
            // Kinematic stopping-distance bound: cap approach speed to sqrt(2 * maxAccel * |dist|) so
            // acceleration-limited braking NEVER overshoots the target (zero wobble on 95 m cross-field switches).
            if (maxAccel > 0f)
            {
                float stopSpeed = (float)Math.Sqrt(2.0 * maxAccel * Math.Abs(dist));
                if (dist > 0f && desiredVel > stopSpeed) desiredVel = stopSpeed;
                else if (dist < 0f && desiredVel < -stopSpeed) desiredVel = -stopSpeed;
            }
            if (maxSpeed > 0f)
            {
                if (desiredVel > maxSpeed) desiredVel = maxSpeed;
                else if (desiredVel < -maxSpeed) desiredVel = -maxSpeed;
            }
            if (maxAccel > 0f)
            {
                float dv = desiredVel - prevVel;
                // Allow slightly firmer braking deceleration than launch acceleration to guarantee zero overshoot.
                bool braking = (prevVel > 0f && desiredVel < prevVel) || (prevVel < 0f && desiredVel > prevVel);
                float maxDv = (braking ? maxAccel * c.BrakingAccelMultiplier : maxAccel) * dt;
                if (dv > maxDv) dv = maxDv;
                else if (dv < -maxDv) dv = -maxDv;
                desiredVel = prevVel + dv;
            }
            velocity = desiredVel;
            float output = current + desiredVel * dt;
            float stopStep = maxAccel > 0f ? maxAccel * c.StopSettleAccelMultiplier * dt : float.MaxValue;
            if (((dist > 0f && output >= effTarget) || (dist < 0f && output <= effTarget)) && Math.Abs(desiredVel) <= stopStep)
            {
                output = effTarget;
                velocity = 0f;
            }
            return output;
        }

        /// <summary>
        /// Pure engine-free configuration shared by the runtime broadcast camera and headless telemetry probes so
        /// smoothing constants, lead-room offsets, and Tele Broadcast rig defaults have a single source of truth.
        /// </summary>
        public readonly struct BroadcastFollowConfig
        {
            public readonly float PoseSmoothTime;
            public readonly float FollowDamping;
            public readonly float LeadSeconds;
            public readonly float MaxLead;
            public readonly float MaxBallOffset;
            public readonly float AttackLeadMetres;

            public BroadcastFollowConfig(float poseSmoothTime, float followDamping, float leadSeconds,
                float maxLead, float maxBallOffset, float attackLeadMetres)
            {
                PoseSmoothTime = poseSmoothTime;
                FollowDamping = followDamping;
                LeadSeconds = leadSeconds;
                MaxLead = maxLead;
                MaxBallOffset = maxBallOffset;
                AttackLeadMetres = attackLeadMetres;
            }

            public static BroadcastFollowConfig EaTeleDefault => new BroadcastFollowConfig(
                poseSmoothTime: 0.16f,
                followDamping: 0.24f,
                leadSeconds: 0.50f,
                maxLead: 5.5f,
                maxBallOffset: 5.2f,
                attackLeadMetres: BroadcastFraming.AttackLeadMetres);
        }

        /// <summary>
        /// Computes a subtle possession passing-lane focus bias toward the nearest 2-3 open teammates ahead of the ball,
        /// improving passing-lane visibility in Tele Broadcast without pulling the ball out of the safe frame.
        /// </summary>
        public static void ComputePassingLaneBias(SimVec3 ballPos, int ownerId, SimTeam possessionTeam,
            SimPlayer[] players, int attackSign, float maxBiasZ, float maxBiasX, out float biasX, out float biasZ)
        {
            biasX = 0f;
            biasZ = 0f;
            if (players == null || possessionTeam == SimTeam.None || attackSign == 0) return;
            int first = MatchSim.FirstId(possessionTeam);
            float sumX = 0f, sumZ = 0f, sumW = 0f;
            for (int i = first + 1; i < first + MatchSetup.PlayersPerTeam; i++)
            {
                if (i == ownerId || players[i].SentOff) continue;
                float dz = (players[i].Position.Z - ballPos.Z) * attackSign;
                float dx = players[i].Position.X - ballPos.X;
                float dist = (float)Math.Sqrt(dx * dx + dz * dz);
                if (dist < 4f || dist > 30f || dz < -3f) continue;
                float w = (1f - dist / 32f) * (dz > 0f ? 1.25f : 0.6f);
                sumX += dx * w;
                sumZ += (players[i].Position.Z - ballPos.Z) * w;
                sumW += w;
            }
            if (sumW > 1e-4f)
            {
                float avgX = sumX / sumW;
                float avgZ = sumZ / sumW;
                biasX = Math.Max(-maxBiasX, Math.Min(maxBiasX, avgX * 0.42f));
                biasZ = Math.Max(-maxBiasZ, Math.Min(maxBiasZ, avgZ * 0.48f));
            }
        }

        /// <summary>
        /// Pure engine-free broadcast camera pose smoother: applies critically damped 2nd-order velocity- and
        /// acceleration-limited smoothing jointly across gantry position (X, Y, Z), yaw, and pitch, with a
        /// frame-rate-invariant (dt-invariant) safe-frame containment response keeping the ball inside [0.12..0.88]
        /// horizontal viewport width on cross-field switches without raw per-frame jumps.
        /// </summary>
        public struct BroadcastPoseSmoother
        {
            public bool Initialized;
            public float X, Y, Z, YawDeg, PitchDeg;
            public float Vx, Vy, Vz, VYaw, VPitch;
            public float DynamicFovDeg;
            public float VFov;
            private float _prevBallX, _prevBallZ, _prevTargetX, _prevTargetZ;
            private bool _hasPrevBall, _hasPrevTarget;

            private const float MaxIntegratorSubstep = 1f / 240f;

            public void Snap(float x, float y, float z, float yawDeg, float pitchDeg, float fovDeg = BroadcastRig.EaTeleWideFov)
            {
                Initialized = true;
                X = x; Y = y; Z = z; YawDeg = yawDeg; PitchDeg = pitchDeg;
                DynamicFovDeg = fovDeg;
                Vx = Vy = Vz = VYaw = VPitch = VFov = 0f;
                _hasPrevBall = false;
                _prevTargetX = x; _prevTargetZ = z; _hasPrevTarget = true;
            }

            /// <summary>Snaps pose and adjusts initial pitch/FOV cleanly if the ball is airborne (e.g. kickoff/stoppage cut).</summary>
            public void SnapContainingBall(float x, float y, float z, float yawDeg, float pitchDeg,
                float ballX, float ballY, float ballZ, float fovDeg = BroadcastRig.EaTeleWideFov,
                float aspect = 16f / 9f, BroadcastFramingConfig cfg = null)
            {
                var c = cfg ?? BroadcastFramingConfig.Default;
                Snap(x, y, z, yawDeg, pitchDeg, fovDeg);
                if (!float.IsNaN(ballX) && !float.IsNaN(ballZ))
                {
                    _prevBallX = ballX;
                    _prevBallZ = ballZ;
                    _hasPrevBall = true;
                    var view = new BroadcastView(X, Y, Z, YawDeg, PitchDeg, DynamicFovDeg, aspect);
                    bool vis = view.Project(ballX, ballY, ballZ, out float sx, out float sy);
                    if (!vis || sy < c.SafeMinY || sy > c.SafeMaxY || sx < c.SafeMinX || sx > c.SafeMaxX)
                    {
                        float dx = ballX - X, dz = ballZ - Z;
                        float flatD = (float)Math.Sqrt(dx * dx + dz * dz);
                        if (flatD > c.MinFlatDistMetres)
                        {
                            float minP = ballY > c.AerialBallHeightThreshold ? c.MinAerialPitchDeg : c.MinGroundPitchDeg;
                            float pToBall = (float)(Math.Atan2(Y - ballY, Math.Max(c.PitchMinFlatDistMetres, flatD)) * 180.0 / Math.PI);
                            PitchDeg = Math.Max(minP, pToBall);
                        }
                        view = new BroadcastView(X, Y, Z, YawDeg, PitchDeg, DynamicFovDeg, aspect);
                        if (!view.Project(ballX, ballY, ballZ, out sx, out sy) || sx < c.SafeMinX || sx > c.SafeMaxX)
                        {
                            float yawRad = YawDeg * (float)(Math.PI / 180.0);
                            float sinY = (float)Math.Sin(yawRad);
                            if (Math.Abs(sinY) >= c.MinSinYawAbs)
                                Z = ballZ - (ballX - X) * ((float)Math.Cos(yawRad) / sinY);
                        }
                    }
                }
            }

            public void Step(float targetX, float targetY, float targetZ, float targetYawDeg, float targetPitchDeg,
                float dt, float smoothTime = 0.22f, float ballX = float.NaN, float ballY = 0f, float ballZ = float.NaN,
                float fovDeg = BroadcastRig.EaTeleFov, float aspect = 16f / 9f, BroadcastFramingConfig cfg = null)
            {
                var c = cfg ?? BroadcastFramingConfig.Default;
                bool hasBall = !float.IsNaN(ballX) && !float.IsNaN(ballZ);
                bool ballTeleported = false;
                if (hasBall && _hasPrevBall)
                {
                    float jdx = ballX - _prevBallX, jdz = ballZ - _prevBallZ;
                    ballTeleported = (jdx * jdx + jdz * jdz) > c.TeleportBallDistSq;
                }
                bool targetJumped = _hasPrevTarget && (Math.Abs(targetZ - _prevTargetZ) > c.CutTargetDeltaZ || Math.Abs(targetX - _prevTargetX) > c.CutTargetDeltaX);
                // Snap cleanly ONLY on first frame or genuine broadcast camera-cut discontinuities (target/ball jump, NEVER smooth rail lag!).
                if (!Initialized || dt <= 0f || ballTeleported || targetJumped)
                {
                    SnapContainingBall(targetX, targetY, targetZ, targetYawDeg, targetPitchDeg, ballX, ballY, ballZ, fovDeg, aspect, c);
                    return;
                }
                if (DynamicFovDeg <= 1f) DynamicFovDeg = fovDeg;
                float ballVelZ = (hasBall && _hasPrevBall && dt > 1e-4f) ? (ballZ - _prevBallZ) / dt : 0f;
                float switchLeadZ = Math.Max(-c.SwitchLookAheadMaxMetres, Math.Min(c.SwitchLookAheadMaxMetres, ballVelZ * c.SwitchLookAheadSeconds));
                if (hasBall) { _prevBallX = ballX; _prevBallZ = ballZ; _hasPrevBall = true; }
                _prevTargetX = targetX; _prevTargetZ = targetZ; _hasPrevTarget = true;

                int substeps = dt > MaxIntegratorSubstep ? (int)Math.Ceiling(dt / MaxIntegratorSubstep) : 1;
                if (substeps > c.MaxSubsteps) substeps = c.MaxSubsteps;
                float subDt = dt / substeps;

                for (int s = 0; s < substeps; s++)
                {
                    float effSmoothPos = smoothTime > 0f ? smoothTime : c.DefaultSmoothTime;
                    float effSmoothYaw = effSmoothPos;
                    float effSmoothPitch = effSmoothPos;
                    float effMaxPosSpeed = c.BaseMaxPosSpeedMetresPerSecond;
                    float effMaxPosAccel = c.BaseMaxPosAccelMetresPerSecond2;
                    float effMaxYawSpeed = c.BaseMaxYawDegreesPerSecond;
                    float effMaxYawAccel = c.BaseMaxYawAccelDegreesPerSecond2;
                    float effMaxPitchSpeed = c.BaseMaxPitchDegreesPerSecond;
                    float effMaxPitchAccel = c.BaseMaxPitchAccelDegreesPerSecond2;
                    float effTargetX = targetX;
                    float effTargetZ = targetZ + switchLeadZ;
                    float effYawTarget = targetYawDeg;
                    float effPitchTarget = targetPitchDeg;
                    float effFovTarget = fovDeg;

                    if (hasBall)
                    {
                        // Proactive broadcast zoom-out & pre-yaw during high-velocity cross-field switches so the ball never crowds the edge.
                        float absVelZ = Math.Abs(ballVelZ);
                        if (absVelZ > c.SwitchPreZoomVelThreshold)
                        {
                            float swU = Math.Min(1f, (absVelZ - c.SwitchPreZoomVelThreshold) / Math.Max(1f, c.SwitchPreZoomVelSpan));
                            effFovTarget = Math.Max(effFovTarget, fovDeg + c.SwitchPreZoomExtraFovDeg * swU);
                            effTargetX = Math.Max(effTargetX, targetX + c.SwitchPreZoomExtraDollyX * swU);
                            float dxSw = ballX - X;
                            float dzSw = (ballZ + switchLeadZ * 0.55f) - Z;
                            if (dxSw * dxSw + dzSw * dzSw > c.MinFlatDistMetres * c.MinFlatDistMetres)
                            {
                                float yawSw = (float)(Math.Atan2(dxSw, dzSw) * 180.0 / Math.PI);
                                float swDiff = ((yawSw - targetYawDeg + 540f) % 360f) - 180f;
                                if (swDiff < -180f) swDiff += 360f;
                                effYawTarget = targetYawDeg + swDiff * (c.SwitchPreYawMaxWeight * swU);
                            }
                        }

                        // Account for elevated airborne ball altitude smoothly in the target pitch so high punts never clip the top edge.
                        if (ballY > c.AerialBallHeightThreshold)
                        {
                            float dxA = ballX - X, dzA = ballZ - Z;
                            float flatA = (float)Math.Sqrt(dxA * dxA + dzA * dzA);
                            if (flatA > c.MinFlatDistMetres)
                            {
                                float altBlend = Math.Min(1f, (ballY - c.AerialBallHeightThreshold) / c.AerialHeightFullTiltMetres);
                                float pitchBall = (float)(Math.Atan2(Y - ballY, Math.Max(c.PitchMinFlatDistMetres, flatA)) * 180.0 / Math.PI);
                                float clampedBallPitch = Math.Max(c.MinAerialPitchDeg, pitchBall);
                                effPitchTarget = effPitchTarget + (clampedBallPitch - effPitchTarget) * (c.BallAltitudePitchWeight * altBlend);
                            }
                        }

                        var view = new BroadcastView(X, Y, Z, YawDeg, PitchDeg, DynamicFovDeg, aspect);
                        bool vis = view.Project(ballX, ballY, ballZ, out float sx, out float sy);
                        float hx = vis ? Math.Max(0f, Math.Max(c.SafeMinX - sx, sx - c.SafeMaxX)) : 1f;
                        float hy = vis ? Math.Max(0f, Math.Max(c.SafeMinY - sy, sy - c.SafeMaxY)) : 1f;
                        float excess = Math.Max(hx, hy);
                        if (excess > 0f)
                        {
                            float u = Math.Min(1f, excess / c.ExcessRampSpan);
                            // Continuous yaw-aware predictive containment 100% INSIDE the capped 2nd-order integrator:
                            // strictly honors broadcast yaw-rate comfort cap while smoothly widening FOV, dollying X, and tracking yaw-aware Z_center.
                            effSmoothPos = smoothTime / (1f + c.PosSmoothTightenScale * u * u);
                            effSmoothYaw = smoothTime / (1f + c.YawSmoothTightenScale * u * u);
                            effMaxPosSpeed = c.BaseMaxPosSpeedMetresPerSecond * (1f + c.PosSpeedUrgencyBoost * u);
                            effMaxPosAccel = c.BaseMaxPosAccelMetresPerSecond2 * (1f + c.PosAccelUrgencyBoost * u);
                            effMaxPitchSpeed = c.BaseMaxPitchDegreesPerSecond * (1f + c.PitchSpeedUrgencyBoost * u);
                            effMaxPitchAccel = c.BaseMaxPitchAccelDegreesPerSecond2 * (1f + c.PitchAccelUrgencyBoost * u);
                            effFovTarget = fovDeg + c.DynamicFovMaxExtraDeg * u;
                            effTargetX = targetX + c.DynamicDollyMaxExtraX * u;

                            if (!vis || sx < c.RailEngageMinX || sx > c.RailEngageMaxX)
                            {
                                float railPull = Math.Min(1f, Math.Max(0f, (hx - c.RailPullThreshold) / c.RailPullSpan));
                                float yawRad = YawDeg * (float)(Math.PI / 180.0);
                                float sinY = (float)Math.Sin(yawRad);
                                float zCenter = Math.Abs(sinY) >= c.MinSinYawAbs
                                    ? ballZ - (ballX - X) * ((float)Math.Cos(yawRad) / sinY)
                                    : ballZ;
                                effTargetZ = targetZ + (zCenter - targetZ) * (c.RailPullMaxWeight * railPull);
                            }
                            if (!vis || sx < c.RailEngageMinX || sx > c.RailEngageMaxX || sy < c.AimEngageMinY || sy > c.AimEngageMaxY)
                            {
                                float dx = ballX - X, dz = ballZ - Z;
                                float flatD = (float)Math.Sqrt(dx * dx + dz * dz);
                                if (flatD > c.MinFlatDistMetres)
                                {
                                    float yawToBall = (float)(Math.Atan2(dx, dz) * 180.0 / Math.PI);
                                    float yawDiff = ((yawToBall - targetYawDeg + 540f) % 360f) - 180f;
                                    if (yawDiff < -180f) yawDiff += 360f;
                                    float pull = Math.Min(1f, Math.Max(0f, (excess - c.AimPullThreshold) / c.AimPullSpan));
                                    effYawTarget = targetYawDeg + yawDiff * (c.YawPullMaxWeight * pull);
                                    if (ballY > c.AerialBallHeightThreshold || !vis || sy < c.AimEngageMinY || sy > c.AimEngageMaxY)
                                    {
                                        float minP = ballY > c.AerialBallHeightThreshold ? c.MinAerialPitchDeg : c.MinGroundPitchDeg;
                                        float pitchToBall = (float)(Math.Atan2(Y - ballY, Math.Max(c.PitchMinFlatDistMetres, flatD)) * 180.0 / Math.PI);
                                        effPitchTarget = effPitchTarget + (Math.Max(minP, pitchToBall) - effPitchTarget) * (c.PitchPullMaxWeight * pull);
                                        effSmoothPitch = smoothTime / (1f + c.PitchSmoothTightenScale * u);
                                    }
                                }
                            }
                        }
                    }

                    float prevX = X, prevY = Y, prevZ = Z;
                    X = SmoothDampCapped(X, effTargetX, ref Vx, effSmoothPos, effMaxPosSpeed, effMaxPosAccel, subDt);
                    Y = SmoothDampCapped(Y, targetY, ref Vy, effSmoothPos, effMaxPosSpeed, effMaxPosAccel, subDt);
                    Z = SmoothDampCapped(Z, effTargetZ, ref Vz, effSmoothPos, effMaxPosSpeed, effMaxPosAccel, subDt);
                    // Enforce strict 3D Euclidean linear-speed ceiling across combined X/Y/Z axes (never exceed 27.5 m/s).
                    float stepDx = X - prevX, stepDy = Y - prevY, stepDz = Z - prevZ;
                    float stepDist = (float)Math.Sqrt(stepDx * stepDx + stepDy * stepDy + stepDz * stepDz);
                    float maxStep = c.MaxTotalLinearSpeedMetresPerSecond * subDt;
                    if (stepDist > maxStep && stepDist > 1e-6f)
                    {
                        float sc = maxStep / stepDist;
                        X = prevX + stepDx * sc;
                        Y = prevY + stepDy * sc;
                        Z = prevZ + stepDz * sc;
                        Vx *= sc; Vy *= sc; Vz *= sc;
                    }
                    YawDeg = SmoothDampCapped(YawDeg, effYawTarget, ref VYaw, effSmoothYaw, effMaxYawSpeed, effMaxYawAccel, subDt, isAngleDeg: true);
                    PitchDeg = SmoothDampCapped(PitchDeg, effPitchTarget, ref VPitch, effSmoothPitch, effMaxPitchSpeed, effMaxPitchAccel, subDt);
                    DynamicFovDeg = SmoothDampCapped(DynamicFovDeg, effFovTarget, ref VFov, c.DynamicFovSmoothTime, c.DynamicFovMaxSpeedDegPerSec, c.DynamicFovMaxAccelDegPerSec2, subDt);
                }
            }
        }

        /// <summary>Attack direction along the pitch (+1 = +Z, -1 = -Z, 0 = nobody in possession).</summary>
        public static int AttackDirection(MatchSim sim)
        {
            if (sim == null) return 0;
            int owner = sim.State.Owner;
            if (owner < 0 || owner >= MatchSimState.PlayerCount) return 0;
            return sim.AttackSign(MatchSim.TeamOf(owner));
        }
    }
}
