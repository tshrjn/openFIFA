using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// Forward rigid-body boot-ball impulse &amp; assisted kick solver (Asai &amp; Nunome 2012): turns an intent (action,
    /// power, aim, optional target) into a physically coupled launch velocity, elevation, and 3D spin derived from
    /// foot-head speed, effective foot mass, boot COR, 3D contact-point offset, and Coulomb friction, then perturbs
    /// it inside a skill-based error cone sampled from the sim's seeded RNG.
    /// </summary>
    public static class KickSolver
    {
        public static SimKickResult Solve(SimKickRequest req, SimPlayerAttributes a, SimActionConfig cfg,
            BallSimConfig ball, SimRng rng) =>
            Solve(req, a, cfg, ball, rng, TimedFinishGrade.None);

        /// <summary>
        /// Smooth C1 tanh soft-saturation curve above <paramref name="softStart"/> approaching <paramref name="hardCap"/>
        /// so elite shots produce a realistic Premier League tail without a flat-topped hard-clip pileup.
        /// </summary>
        public static float SoftCapSpeed(float speed, float softStart, float hardCap)
        {
            if (speed <= softStart || hardCap <= softStart) return SimMath.Min(speed, hardCap);
            float span = hardCap - softStart;
            return softStart + span * SimMath.TanhDeterministic((speed - softStart) / span);
        }

        public static SimKickResult Solve(SimKickRequest req, SimPlayerAttributes a, SimActionConfig cfg,
            BallSimConfig ball, SimRng rng, TimedFinishGrade timedFinish)
        {
            var result = new SimKickResult();
            SimVec3 aim = req.Aim.Flat.Normalized;
            if (aim.SqrMagnitude < 0.5f) aim = SimMath.FromYaw(req.KickerFacing);
            if (req.HasTarget)
            {
                SimVec3 toTarget = (req.TargetPoint - req.BallPosition).Flat;
                if (toTarget.SqrMagnitude > 0.01f) aim = toTarget.Normalized;
            }

            float power = SimMath.Clamp01(req.Power);
            float distance = req.HasTarget ? SimMath.FlatDistance(req.TargetPoint, req.BallPosition) : 0f;

            // Foot: the side of the body the ball is on decides; a centred ball uses the preferred foot.
            SimVec3 right = SimMath.FromYaw(req.KickerFacing + SimMath.HalfPi);
            float side = SimVec3.Dot((req.BallPosition - req.KickerPosition).Flat, right);
            SimFoot foot = side > 0.15f ? SimFoot.Right : (side < -0.15f ? SimFoot.Left : a.PreferredFoot);
            result.Foot = foot;
            result.UsedWeakFoot = !req.IsHeader && foot != a.PreferredFoot;

            float speed = 0f;
            float elevation = 0f;
            SimVec3 spinLocal = SimVec3.Zero; // x = topspin (+) / backspin (-), y = sidespin (+ curls toward +right), z = rifle/screw tilt
            float curlPreAim = 0f;
            BootStrikeZone strikeZone = BootStrikeZone.GroundPass;
            bool forwardFootSolved = false;
            bool hasHeaderVel = false;
            SimVec3 headerVel = SimVec3.Zero;
            float screwRatio = cfg.ObliqueScrewSpinRatio;

            // Error cone sampled up front so skill & weak-foot contact-offset scatter feeds directly into boot torque.
            float sigma = ErrorSigma(req, a, cfg, power, result.UsedWeakFoot, distance) * TimedFinishing.ErrorScale(timedFinish);
            if (req.IsPenalty) sigma *= 0.42f;
            result.ErrorSigma = sigma;
            float hErr = rng.NextGaussian() * sigma;
            float vErr = rng.NextGaussian() * sigma * 0.5f;
            float sErr = 1f + rng.NextGaussian() * sigma * 0.4f;
            float contactJitterX = rng.NextGaussian();
            float contactJitterY = rng.NextGaussian();
            result.HorizontalError = hErr;

            float runUpBonus = (!req.IsThrowIn && !req.IsHeader)
                ? cfg.RunUpVelocityTransfer * SimMath.Max(0f, SimVec3.Dot(req.KickerVelocity.Flat, aim))
                : 0f;

            switch (req.Action)
            {
                case IntentAction.Lob:
                {
                    // Distance-adaptive loft elevation (24 deg for long >30 m switches, 28 deg for short/mid lobs —
                    // discrete buckets preserve O(1) cached LoftTable hits!) with backspin derived via SolveBootContactForward.
                    strikeZone = BootStrikeZone.LoftedPass;
                    float d = req.HasTarget ? distance : 10f + 40f * power;
                    LobParams(req.Style, cfg, d, out elevation, out float refBack);
                    float estSpeed = SimMath.Min(LoftedSpeedCached(d, elevation, refBack, ball), cfg.LoftedPassMaxSpeed);
                    float transfer = (1f + cfg.BootRestitution) * cfg.BootEffectiveMass / (cfg.BootEffectiveMass + ball.Mass);
                    float vFoot = SimMath.Max(6f, estSpeed / SimMath.Max(0.5f, transfer));
                    float scoopScale = req.Style == KickStyle.Driven ? 0.58f : 1.0f;
                    SolveBootContactForward(strikeZone, vFoot, 0f, cfg.LobContactOffsetY * scoopScale, 0f,
                        cfg.LobScoopSweepDeg * scoopScale * SimMath.Deg2Rad,
                        result.UsedWeakFoot, a.WeakFoot, hErr, vErr, cfg, ball, out _, out _, out spinLocal);
                    speed = estSpeed;
                    forwardFootSolved = true;
                    break;
                }
                case IntentAction.Cross:
                {
                    // Whipped cross derives coupled sidespin + screw + backspin through forward SolveBootContactForward.
                    strikeZone = req.Style == KickStyle.Trivela ? BootStrikeZone.OutsideTrivela : BootStrikeZone.InsideFinesse;
                    float d = req.HasTarget ? distance : 15f + 35f * power;
                    elevation = cfg.CrossElevationDeg * SimMath.Deg2Rad;
                    float estSpeed = SimMath.Min(LoftedSpeedCached(d, elevation, -cfg.CrossBackSpin, ball), cfg.LoftedPassMaxSpeed);
                    float transfer = (1f + cfg.BootRestitution) * cfg.BootEffectiveMass / (cfg.BootEffectiveMass + ball.Mass);
                    float vFoot = SimMath.Max(8f, estSpeed / SimMath.Max(0.5f, transfer));
                    float crN = SimPlayerAttributes.N(a.Crossing);
                    float offSign = req.Style == KickStyle.Trivela
                        ? (foot == SimFoot.Right ? -1f : 1f)
                        : (foot == SimFoot.Right ? 1f : -1f);
                    float offX = offSign * (cfg.CrossContactOffsetXBase + cfg.CrossContactOffsetXSpan * crN);
                    float sweepX = offSign * (cfg.CrossAttackAngleBaseDeg + cfg.CrossAttackAngleSpanDeg * crN) * SimMath.Deg2Rad;
                    SolveBootContactForward(strikeZone, vFoot, offX, cfg.CrossContactOffsetY, sweepX, cfg.CrossBrushYDeg * SimMath.Deg2Rad,
                        result.UsedWeakFoot, a.WeakFoot, hErr, vErr, cfg, ball, out _, out _, out spinLocal);
                    speed = estSpeed;
                    curlPreAim = CurlPreAim(spinLocal.Y, d, speed, ball, spinLocal.Magnitude) * 0.55f;
                    forwardFootSolved = true;
                    break;
                }
                case IntentAction.Shoot when req.Style == KickStyle.Chip:
                {
                    // Deep under-ball scoop contact derives chip elevation & 45-62 rad/s backspin directly from forward r_c x J_t / I.
                    strikeZone = BootStrikeZone.ChipUnderneath;
                    float d = req.HasTarget ? distance : 10f + 20f * power;
                    float estSpeed = SimMath.Min(LoftedSpeedCached(d, cfg.ChipElevationDeg * SimMath.Deg2Rad, -cfg.ChipBackSpin, ball), cfg.ChipMaxSpeed);
                    float transfer = (1f + cfg.BootRestitution) * cfg.BootEffectiveMass / (cfg.BootEffectiveMass + ball.Mass);
                    float ny = SimMath.Clamp(-cfg.ChipContactOffsetY / ball.Radius, 0f, 0.72f);
                    float nz = SimMath.Sqrt(SimMath.Max(0.25f, 1f - ny * ny));
                    float syRad = cfg.ChipScoopSweepDeg * SimMath.Deg2Rad;
                    float cosContact = SimMath.Max(0.35f, ny * SimMath.SinDeterministic(syRad) + nz * SimMath.CosDeterministic(syRad));
                    float vFoot = SimMath.Max(8f, estSpeed / SimMath.Max(0.30f, transfer * cosContact));
                    SolveBootContactForward(strikeZone, vFoot, 0f, cfg.ChipContactOffsetY, 0f, syRad,
                        result.UsedWeakFoot, a.WeakFoot, hErr, vErr, cfg, ball, out _, out float naturalElev, out spinLocal);
                    elevation = SimMath.Clamp(naturalElev, cfg.ChipElevationDeg * SimMath.Deg2Rad, 44f * SimMath.Deg2Rad);
                    speed = SimMath.Min(LoftedSpeedCached(d, elevation, -cfg.ChipBackSpin, ball), cfg.ChipMaxSpeed);
                    if (cfg.ShotErrorDeg > 0f && rng != null)
                    {
                        float skillNoise = 1.15f - SimPlayerAttributes.N(a.Finishing);
                        float weightJitter = 1f + rng.NextGaussian() * (0.085f + 0.075f * skillNoise);
                        speed = SimMath.Clamp(speed * weightJitter, 7f, cfg.ChipMaxSpeed);
                        elevation = SimMath.Clamp(elevation + rng.NextGaussian() * 3.6f * SimMath.Deg2Rad * skillNoise, 24f * SimMath.Deg2Rad, 44f * SimMath.Deg2Rad);
                    }
                    forwardFootSolved = true;
                    break;
                }
                case IntentAction.Shoot when req.Style == KickStyle.DippingFreeKick:
                case IntentAction.FinesseShot when req.Style == KickStyle.DippingFreeKick:
                {
                    strikeZone = BootStrikeZone.InsideFinesse;
                    float spN = SimPlayerAttributes.N(a.ShotPower);
                    float cvN = SimPlayerAttributes.N(a.Curve);
                    float vFoot = cfg.DippingFreeKickFootSpeedMin + cfg.DippingFreeKickFootSpeedRange * power * (0.65f + 0.35f * spN);
                    float offSign = foot == SimFoot.Right ? 1f : -1f;
                    float scatter = cfg.BootContactScatterMax * (1f - cvN) * 0.4f;
                    float offX = offSign * (cfg.DippingFreeKickContactOffsetXBase + cfg.DippingFreeKickContactOffsetXCurve * cvN) + contactJitterX * scatter;
                    float offY = cfg.DippingFreeKickContactOffsetY + contactJitterY * scatter;
                    float sweepX = offSign * (cfg.DippingFreeKickSweepXBaseDeg + cfg.DippingFreeKickSweepXCurveDeg * cvN) * SimMath.Deg2Rad;
                    float sweepY = (cfg.DippingFreeKickSweepYBaseDeg + cfg.DippingFreeKickSweepYCurveDeg * cvN) * SimMath.Deg2Rad;
                    SolveBootContactForward(strikeZone, vFoot, offX, offY, sweepX, sweepY,
                        result.UsedWeakFoot, a.WeakFoot, hErr, vErr, cfg, ball, out speed, out elevation, out spinLocal);
                    // Unclamped forward rigid-body topspin/sidespin; solve launch elevation to clear wall & dip into top corner.
                    float d = req.HasTarget && distance > 12f ? distance : 23f;
                    elevation = SolveDippingFreeKickElevation(speed, spinLocal.X, spinLocal.Y, spinLocal.Z, d, cfg, ball);
                    curlPreAim = CurlPreAim(spinLocal.Y, d, speed, ball, spinLocal.Magnitude);
                    forwardFootSolved = true;
                    break;
                }
                case IntentAction.Shoot when req.Style == KickStyle.Trivela:
                case IntentAction.FinesseShot when req.Style == KickStyle.Trivela:
                {
                    strikeZone = BootStrikeZone.OutsideTrivela;
                    float spN = SimPlayerAttributes.N(a.ShotPower);
                    float cvN = SimPlayerAttributes.N(a.Curve);
                    float vFoot = cfg.TrivelaFootSpeedMin + cfg.TrivelaFootSpeedRange * power * (0.65f + 0.35f * spN) + runUpBonus;
                    // Outside-of-foot strike offsets opposite side of ball center -> reversed Magnus curl + emergent oblique screw spin.
                    float offSign = foot == SimFoot.Right ? -1f : 1f;
                    float scatter = cfg.BootContactScatterMax * (1f - cvN) * 0.45f;
                    float offX = offSign * (cfg.TrivelaContactOffsetXMin + cfg.TrivelaContactOffsetXCurve * cvN) + contactJitterX * scatter;
                    float offY = cfg.TrivelaContactOffsetY + contactJitterY * scatter * 0.5f;
                    float sweepX = offSign * (cfg.TrivelaAttackAngleBaseDeg + cfg.TrivelaAttackAngleCurveDeg * cvN) * SimMath.Deg2Rad;
                    float sweepY = (cfg.TrivelaBrushYBaseDeg + cfg.TrivelaBrushYCurveDeg * cvN) * SimMath.Deg2Rad;
                    SolveBootContactForward(strikeZone, vFoot, offX, offY, sweepX, sweepY,
                        result.UsedWeakFoot, a.WeakFoot, hErr, vErr, cfg, ball, out speed, out elevation, out spinLocal);
                    speed = SimMath.Min(speed, cfg.TrivelaSpeedMax);
                    float d = req.HasTarget ? distance : 22f;
                    curlPreAim = CurlPreAim(spinLocal.Y, d, speed, ball, spinLocal.Magnitude);
                    forwardFootSolved = true;
                    break;
                }
                case IntentAction.Shoot when req.Style == KickStyle.PowerShot:
                case IntentAction.DrivenShot when req.Style == KickStyle.PowerShot:
                {
                    // Full-laces instep drive (Asai & Nunome 2012): slightly below-center contact yields a flat laser
                    // with low backspin (8-22 rad/s, holding its line); high-skill full-power valve strikes enter knuckle regime
                    // regardless of Curve attribute so elite dead-ball specialists can strike knuckleballs too.
                    strikeZone = BootStrikeZone.Laces;
                    float spN = SimPlayerAttributes.N(a.ShotPower);
                    float techN = 0.5f * (spN + SimPlayerAttributes.N(a.LongShots));
                    float playerMaxFoot = cfg.PowerShotFootSpeedBaseMax + cfg.PowerShotFootSpeedAttrSpan * SimMath.PowDeterministic(spN, 1.15f);
                    float powerCurve = SimMath.PowDeterministic(SimMath.Clamp01(power), cfg.PowerShotPowerExponent);
                    float vFoot = SimMath.Lerp(cfg.PowerShotFootSpeedMin, playerMaxFoot, powerCurve) + runUpBonus;
                    bool deliberateKnuckleWindow = power >= cfg.PowerShotKnuckleMinPower
                        && techN >= cfg.PowerShotKnuckleMinSkill && !result.UsedWeakFoot;
                    float scatter = cfg.BootContactScatterMax * (1f - techN);
                    float offX = deliberateKnuckleWindow ? 0f : contactJitterX * scatter;
                    float offY = deliberateKnuckleWindow
                        ? -0.0045f
                        : (cfg.PowerShotContactOffsetY + contactJitterY * scatter);
                    float normalElev = SimMath.Atan2Deterministic(-offY, SimMath.Sqrt(SimMath.Max(0.25f * ball.Radius * ball.Radius, ball.Radius * ball.Radius - offX * offX - offY * offY)));
                    float sweepX = deliberateKnuckleWindow ? 0f : contactJitterX * (1f - techN) * 8f * SimMath.Deg2Rad;
                    float sweepY = deliberateKnuckleWindow
                        ? (normalElev + cfg.KnuckleBrushOffsetDeg * SimMath.Deg2Rad)
                        : (normalElev + (cfg.PowerShotBrushBaseDeg + cfg.PowerShotBrushLowTechDeg * (1f - techN)) * SimMath.Deg2Rad);
                    SolveBootContactForward(strikeZone, vFoot, offX, offY, sweepX, sweepY,
                        result.UsedWeakFoot, a.WeakFoot, hErr, vErr, cfg, ball, out speed, out elevation, out spinLocal);
                    forwardFootSolved = true;
                    break;
                }
                case IntentAction.Shoot:
                {
                    float spN = SimPlayerAttributes.N(a.ShotPower);
                    float cvN = SimPlayerAttributes.N(a.Curve);
                    float finN = SimPlayerAttributes.N(a.Finishing);
                    float baseFoot = cfg.ShotFootSpeedMin + cfg.ShotFootSpeedRange * power * (0.6f + 0.4f * spN) + runUpBonus;
                    if (req.Style == KickStyle.Knuckle)
                    {
                        strikeZone = BootStrikeZone.ValveKnuckle;
                        float vFoot = baseFoot * cfg.KnuckleShotSpeedFactor;
                        float offY = cfg.PowerShotContactOffsetY;
                        float normalElev = SimMath.Atan2Deterministic(-offY, SimMath.Sqrt(SimMath.Max(0.25f * ball.Radius * ball.Radius, ball.Radius * ball.Radius - offY * offY)));
                        // Residual spin emerges purely from forward r_c x J_t with tiny valve-alignment brush offset.
                        float sweepY = normalElev + cfg.KnuckleBrushOffsetDeg * SimMath.Deg2Rad;
                        SolveBootContactForward(strikeZone, vFoot, 0f, offY, 0f, sweepY,
                            result.UsedWeakFoot, a.WeakFoot, hErr, vErr, cfg, ball, out speed, out elevation, out spinLocal);
                        result.Knuckle = true;
                        forwardFootSolved = true;
                    }
                    else
                    {
                        strikeZone = BootStrikeZone.Laces;
                        float vFoot = req.Style == KickStyle.Low ? baseFoot * cfg.LowShotSpeedFactor : baseFoot;
                        float scatter = cfg.BootContactScatterMax * (1f - finN) * 0.5f;
                        float offX = contactJitterX * scatter;
                        float offY = req.Style == KickStyle.Low
                            ? cfg.LowShotContactOffsetY
                            : (cfg.ShotContactOffsetYBase + cfg.ShotContactOffsetYPower * power * power + contactJitterY * scatter * 0.5f);
                        float normalElev = SimMath.Atan2Deterministic(-offY, SimMath.Sqrt(SimMath.Max(0.25f * ball.Radius * ball.Radius, ball.Radius * ball.Radius - offX * offX - offY * offY)));
                        float sweepY = req.Style == KickStyle.Low
                            ? (normalElev + cfg.LowShotBrushDeg * SimMath.Deg2Rad)
                            : (normalElev + (cfg.ShotBrushBaseDeg + cfg.ShotBrushCurveDeg * cvN) * SimMath.Deg2Rad);
                        SolveBootContactForward(strikeZone, vFoot, offX, offY, 0f, sweepY,
                            result.UsedWeakFoot, a.WeakFoot, hErr, vErr, cfg, ball, out speed, out elevation, out spinLocal);
                        forwardFootSolved = true;
                    }
                    break;
                }
                case IntentAction.FinesseShot:
                {
                    strikeZone = BootStrikeZone.InsideFinesse;
                    float spN = SimPlayerAttributes.N(a.ShotPower);
                    float cvN = SimPlayerAttributes.N(a.Curve);
                    float vFoot = cfg.FinesseFootSpeedMin + cfg.FinesseFootSpeedRange * power * (0.75f + 0.25f * spN) + runUpBonus;
                    // Inside-foot whip: horizontal contact offset + inward sweep generates coupled sidespin + emergent screw tilt.
                    float offSign = foot == SimFoot.Right ? 1f : -1f;
                    float scatter = cfg.BootContactScatterMax * (1f - cvN) * 0.45f;
                    float offX = offSign * (cfg.FinesseContactOffsetXMin + cfg.FinesseContactOffsetXCurve * cvN) + contactJitterX * scatter;
                    float offY = cfg.FinesseContactOffsetY + contactJitterY * scatter * 0.5f;
                    float sweepX = offSign * (cfg.FinesseAttackAngleBaseDeg + cfg.FinesseAttackAngleCurveDeg * cvN) * SimMath.Deg2Rad;
                    float sweepY = (cfg.FinesseBrushYBaseDeg + cfg.FinesseBrushYCurveDeg * cvN) * SimMath.Deg2Rad;
                    SolveBootContactForward(strikeZone, vFoot, offX, offY, sweepX, sweepY,
                        result.UsedWeakFoot, a.WeakFoot, hErr, vErr, cfg, ball, out speed, out elevation, out spinLocal);
                    float d = req.HasTarget ? distance : 20f;
                    curlPreAim = CurlPreAim(spinLocal.Y, d, speed, ball, spinLocal.Magnitude);
                    forwardFootSolved = true;
                    break;
                }
                case IntentAction.DrivenShot:
                {
                    strikeZone = BootStrikeZone.Laces;
                    float spN = SimPlayerAttributes.N(a.ShotPower);
                    float cvN = SimPlayerAttributes.N(a.Curve);
                    float vFoot = cfg.DrivenFootSpeedMin + cfg.DrivenFootSpeedRange * power * (0.6f + 0.4f * spN) + runUpBonus;
                    float offY = cfg.DrivenContactOffsetY;
                    float normalElev = SimMath.Atan2Deterministic(-offY, SimMath.Sqrt(SimMath.Max(0.25f * ball.Radius * ball.Radius, ball.Radius * ball.Radius - offY * offY)));
                    float sweepY = normalElev + (cfg.DrivenBrushBaseDeg + cfg.DrivenBrushCurveDeg * cvN) * SimMath.Deg2Rad;
                    SolveBootContactForward(strikeZone, vFoot, 0f, offY, 0f, sweepY,
                        result.UsedWeakFoot, a.WeakFoot, hErr, vErr, cfg, ball, out speed, out elevation, out spinLocal);
                    forwardFootSolved = true;
                    break;
                }
                default: // Pass, ThroughPass, throw-in
                {
                    float d = req.HasTarget ? distance : cfg.UnassistedPassMinDistance + cfg.UnassistedPassDistanceRange * power;
                    if (req.IsThrowIn)
                    {
                        strikeZone = BootStrikeZone.ThrowIn;
                        elevation = cfg.ThrowInElevationDeg * SimMath.Deg2Rad;
                        speed = SimMath.Min(LoftedSpeedCached(SimMath.Max(d, 5f), elevation, 0f, ball), cfg.ThrowInMaxSpeed);
                    }
                    else
                    {
                        strikeZone = req.Style == KickStyle.Trivela ? BootStrikeZone.OutsideTrivela : BootStrikeZone.GroundPass;
                        speed = GroundPassSpeed(req.Action, req.Style, power, d, cfg, ball);
                        elevation = 0f;
                        if (req.HasTarget && req.Action == IntentAction.ThroughPass && req.Style != KickStyle.Low)
                        {
                            float curveSpin = cfg.GroundPassCurveSpinBase + cfg.GroundPassCurveSpinSpan * SimPlayerAttributes.N(a.Curve);
                            float sideSpin = foot == SimFoot.Right ? -curveSpin : curveSpin;
                            if (req.Style == KickStyle.Trivela) sideSpin = -sideSpin;
                            // Ground passes bend far less than airborne flights due to turf friction damping lateral slip.
                            curlPreAim = CurlPreAim(sideSpin, d, speed, ball, SimMath.Abs(sideSpin)) * 0.15f;
                        }
                    }
                    break;
                }
            }

            if (req.IsHeader)
            {
                strikeZone = BootStrikeZone.Header;
                SolveHeaderImpulse(req, a, cfg, ball, aim, distance, hErr, vErr, out headerVel, out spinLocal);
                speed = headerVel.Magnitude;
                curlPreAim = 0f;
                result.Knuckle = false;
                forwardFootSolved = true;
                hasHeaderVel = true;
            }
            result.StrikeZone = strikeZone;

            // For assisted/target-solved foot kicks (lobs, crosses, chips, ground passes), still apply weak-foot contact
            // impulse torque & Coulomb friction limits via SolveBootContactImpulse.
            if (!forwardFootSolved && !req.IsHeader && !req.IsThrowIn)
            {
                SolveBootContactImpulse(strikeZone, foot, result.UsedWeakFoot, a.WeakFoot, hErr, vErr, cfg, ball,
                    ref speed, ref spinLocal);
            }

            SimVec3 flatDir;
            if (hasHeaderVel)
            {
                SimVec3 scaledH = headerVel * sErr;
                float hSpd = scaledH.Magnitude;
                if (hSpd > cfg.HeaderMaxSpeed && hSpd > 1e-4f) scaledH *= (cfg.HeaderMaxSpeed / hSpd);
                result.Velocity = scaledH;
                flatDir = scaledH.Flat.SqrMagnitude > 1e-4f ? scaledH.Flat.Normalized : aim;
            }
            else
            {
                float yaw = SimMath.Yaw(aim) + curlPreAim + hErr;
                float pitch = elevation + vErr;
                speed = SimMath.Max(1f, speed * sErr);
                if (req.Style == KickStyle.Trivela)
                    speed = SimMath.Min(speed, cfg.TrivelaSpeedMax);
                else if (PlayerIntent.IsShotAction(req.Action))
                    speed = SoftCapSpeed(speed, cfg.ShotSoftCapStart, cfg.ShotSpeedHardCap);
                else if (req.Action == IntentAction.Lob || req.Action == IntentAction.Cross)
                    speed = SimMath.Min(speed, cfg.LoftedPassMaxSpeed);

                flatDir = SimMath.FromYaw(yaw);
                float cp = SimMath.CosDeterministic(pitch);
                float sp = SimMath.SinDeterministic(pitch);
                result.Velocity = new SimVec3(flatDir.X * cp * speed, sp * speed, flatDir.Z * cp * speed);
            }

            SimVec3 rightAxis = SimVec3.Cross(SimVec3.Up, flatDir);
            SimVec3 spin = rightAxis * spinLocal.X + SimVec3.Up * spinLocal.Y + flatDir * spinLocal.Z;
            if (elevation == 0f && !req.IsHeader)
            {
                // Ground passes leave the boot with realistic low launch spin (GroundPassLaunchSpinFraction=0.18,
                // DrivenPassLaunchSpinFraction=0.26 -> ~18-50 rad/s) strictly below the Coulomb boot-friction cap so
                // turf sliding friction spins the ball up naturally to pure rolling during the skid phase.
                bool isDriven = req.Style == KickStyle.Driven;
                bool isTrivela = req.Style == KickStyle.Trivela;
                bool isThrough = req.Action == IntentAction.ThroughPass && req.Style != KickStyle.Low;
                float sideSpin = 0f;
                if (isDriven || isTrivela || isThrough)
                {
                    float curveSpin = cfg.GroundPassCurveSpinBase + cfg.GroundPassCurveSpinSpan * SimPlayerAttributes.N(a.Curve);
                    sideSpin = foot == SimFoot.Right ? -curveSpin : curveSpin;
                    if (isTrivela) sideSpin = -sideSpin;
                }

                float spinFrac = isDriven ? cfg.DrivenPassLaunchSpinFraction : cfg.GroundPassLaunchSpinFraction;
                SimVec3 rollSpin = BallIntegrator.RollingSpin(result.Velocity, ball.Radius, sideSpin);
                spin = new SimVec3(rollSpin.X * spinFrac, rollSpin.Y, rollSpin.Z * spinFrac);
                // Enforce physical Coulomb boot-friction spin ceiling |w| <= r * mu_boot * m * v / I after ground-pass assignment.
                float jNormalPass = SimMath.Max(1e-4f, ball.Mass) * result.Velocity.Magnitude;
                float wCoulombPass = (ball.Radius * SimMath.Clamp(cfg.BootFriction, 0.2f, 1.0f) * jNormalPass)
                    / SimMath.Max(1e-6f, ball.MomentOfInertia);
                spin = SimVec3.ClampMagnitude(spin, wCoulombPass);
            }
            result.Spin = SimVec3.ClampMagnitude(spin, ball.MaxSpin);
            return result;
        }

        /// <summary>
        /// Forward rigid-body 3D sphere-impact boot-ball solver (Asai &amp; Nunome 2012): computes ball launch speed,
        /// natural launch elevation, and coupled 3D spin directly from foot-head speed <paramref name="vFoot"/>,
        /// 3D contact point <c>r_c = (offX, offY, cz)</c>, and foot swing vector <c>(sweepXRad, sweepYRad)</c> via
        /// exact hollow-shell torque <c>w = eta * (r_c x J_t) / I</c>, bounded by Coulomb friction <c>|J_t| &lt;= mu_boot |J_n|</c>.
        /// </summary>
        public static void SolveBootContactForward(BootStrikeZone zone, float vFoot, float offX, float offY,
            float sweepXRad, float sweepYRad, bool weakFoot, int weakFootStars, float hErr, float vErr,
            SimActionConfig cfg, BallSimConfig ball, out float speed, out float elevationRad, out SimVec3 spinLocal)
        {
            float mBall = SimMath.Max(1e-4f, ball.Mass);
            float mBoot = SimMath.Max(0.2f, cfg.BootEffectiveMass);
            float eBoot = SimMath.Clamp(cfg.BootRestitution, 0.2f, 0.85f);
            // Zone-specific biomechanical grip/deformation multiplier (chip under-ball wedge & textured inside-foot grip higher than dead laces).
            float zoneFrictionScale = zone switch
            {
                BootStrikeZone.ChipUnderneath => 1.18f,
                BootStrikeZone.LoftedPass => 1.12f,
                BootStrikeZone.InsideFinesse => 1.05f,
                BootStrikeZone.OutsideTrivela => 1.04f,
                BootStrikeZone.ValveKnuckle => 0.90f,
                _ => 1.0f,
            };
            float muBoot = SimMath.Clamp(cfg.BootFriction * zoneFrictionScale, 0.2f, 1.0f);
            float r = ball.Radius;
            float inertia = SimMath.Max(1e-6f, ball.MomentOfInertia);

            // Weak-foot strikes lose foot-head swing speed (up to 12% at 1*) and scatter impact point off-center.
            float wfSpeedScale = 1f;
            float wfOffX = 0f;
            float wfOffY = 0f;
            if (weakFoot)
            {
                int wf = SimMath.Clamp(weakFootStars, 1, 5);
                wfSpeedScale = SimMath.Min(1f, 0.85f + 0.03f * wf);
                float mishit = (5 - wf) * 0.25f;
                wfOffX = hErr * r * cfg.WeakFootContactScatterScale * (0.4f + 0.6f * mishit);
                wfOffY = vErr * r * cfg.WeakFootContactScatterScale * 0.72f * (0.4f + 0.6f * mishit);
            }

            float vFootEff = SimMath.Max(1f, vFoot * wfSpeedScale);
            float cx = SimMath.Clamp(offX + wfOffX, -0.68f * r, 0.68f * r);
            float cy = SimMath.Clamp(offY + wfOffY, -0.68f * r, 0.68f * r);
            float rOff2 = cx * cx + cy * cy;
            float cz = -SimMath.Sqrt(SimMath.Max(0.25f * r * r, r * r - rOff2));
            SimVec3 rc = new SimVec3(cx, cy, cz);
            // Inward sphere normal at contact point: n = -r_c / r (radial normal passes through CoM -> r_c x J_n = 0).
            SimVec3 n = new SimVec3(-cx / r, -cy / r, -cz / r);

            // Foot swing unit vector from horizontal/vertical brush angles (clamped to biomechanical range <= 55 deg).
            float sx = SimMath.Clamp(sweepXRad, -55f * SimMath.Deg2Rad, 55f * SimMath.Deg2Rad);
            float sy = SimMath.Clamp(sweepYRad, -35f * SimMath.Deg2Rad, 55f * SimMath.Deg2Rad);
            float csx = SimMath.CosDeterministic(sx);
            float ssx = SimMath.SinDeterministic(sx);
            float csy = SimMath.CosDeterministic(sy);
            float ssy = SimMath.SinDeterministic(sy);
            SimVec3 fHat = new SimVec3(ssx * csy, ssy, csx * csy);

            float transfer = (1f + eBoot) * mBoot / (mBoot + mBall); // ~1.172x (Asai & Nunome: 1.1-1.3x)
            float vn = SimMath.Max(0.2f * vFootEff, vFootEff * SimVec3.Dot(fHat, n));
            float jNormalMag = mBall * transfer * vn;

            // Tangential relative foot velocity on sphere surface -> Coulomb-bounded tangential impulse J_t.
            SimVec3 vFootVec = fHat * vFootEff;
            SimVec3 vTang = vFootVec - n * SimVec3.Dot(vFootVec, n);
            float vtMag = vTang.Magnitude;
            float jTangMag = SimMath.Min(mBall * transfer * vtMag, muBoot * jNormalMag);
            SimVec3 jTang = vtMag > 1e-5f ? (vTang * (jTangMag / vtMag)) : SimVec3.Zero;

            // Total linear impulse: normal impulse along n + tangential friction coupling.
            SimVec3 jTotal = n * jNormalMag + jTang * cfg.BootTangentialSpeedCoupling;
            SimVec3 vLaunch = jTotal / mBall;
            speed = vLaunch.Magnitude;
            float flatLaunch = SimMath.Sqrt(vLaunch.X * vLaunch.X + vLaunch.Z * vLaunch.Z);
            elevationRad = SimMath.Atan2Deterministic(SimMath.Max(0f, vLaunch.Y * cfg.BootContactElevationScale), SimMath.Max(1e-4f, flatLaunch));

            // Exact 3D hollow-shell torque impulse w = eta * (r_c x J_t) / I for ALL strike zones (including ValveKnuckle & Chip!).
            float eta = SimMath.Clamp(cfg.BootSpinTransferEfficiency, 0.05f, 1.0f);
            SimVec3 wVec = SimVec3.Cross(rc, jTang) * (eta / inertia);
            // Enforce physical Coulomb spin ceiling |w| <= r * mu_boot * J_n / I.
            float wCoulombMax = (r * muBoot * jNormalMag) / inertia;
            wVec = SimVec3.ClampMagnitude(wVec, wCoulombMax);
            if (weakFoot)
            {
                int wf = SimMath.Clamp(weakFootStars, 1, 5);
                float purity = 0.72f + 0.07f * (wf - 1);
                wVec *= purity;
            }
            spinLocal = wVec;
        }

        /// <summary>
        /// Weak-foot &amp; Coulomb friction-cap coupling helper for target-solved kicks (lobs, crosses, chips, ground passes).
        /// </summary>
        public static void SolveBootContactImpulse(BootStrikeZone zone, SimFoot foot, bool weakFoot, int weakFootStars,
            float hErr, float vErr, SimActionConfig cfg, BallSimConfig ball, ref float speed, ref SimVec3 spinLocal)
        {
            float mBall = SimMath.Max(1e-4f, ball.Mass);
            float muBoot = SimMath.Clamp(cfg.BootFriction, 0.2f, 1.0f);
            float r = ball.Radius;
            float inertia = SimMath.Max(1e-6f, ball.MomentOfInertia);

            float wfLoss = 1f;
            float offCenterX = 0f;
            float offCenterY = 0f;
            if (weakFoot)
            {
                int wf = SimMath.Clamp(weakFootStars, 1, 5);
                wfLoss = SimMath.Min(1f, 0.85f + 0.03f * wf);
                float mishit = (5 - wf) * 0.25f;
                offCenterX = hErr * r * 0.85f * (0.4f + 0.6f * mishit);
                offCenterY = vErr * r * 0.65f * (0.4f + 0.6f * mishit);
            }

            speed *= wfLoss;
            float jNormal = mBall * speed;
            float wFrictionCap = r * muBoot * jNormal / inertia;
            float spinMag = spinLocal.Magnitude;
            if (spinMag > wFrictionCap && wFrictionCap > 1e-3f)
                spinLocal = spinLocal * (wFrictionCap / spinMag);

            if (weakFoot)
            {
                int wf = SimMath.Clamp(weakFootStars, 1, 5);
                if (wf < 5)
                {
                    float purity = 0.72f + 0.07f * (wf - 1);
                    float dwTop = SimMath.Clamp((offCenterY * jNormal) / inertia, -14f, 14f);
                    float dwSide = SimMath.Clamp((-offCenterX * jNormal) / inertia, -18f, 18f);
                    float dwScrew = SimMath.Clamp((offCenterX * jNormal * 0.25f) / inertia, -8f, 8f);
                    spinLocal = new SimVec3(
                        spinLocal.X * purity + dwTop,
                        spinLocal.Y * purity + dwSide,
                        spinLocal.Z * purity + dwScrew);
                }
            }
        }

        /// <summary>
        /// Pure 3D oblique rigid-body head-ball impact solver: reflects incoming velocity about the 3D forehead plane
        /// normal with forehead COR and Coulomb tangential friction, deriving 3D exit velocity and 3D spin directly
        /// from <c>w = eta * (r_c x J_t) / I</c> (zero artificial floors or ad-hoc glance spin formulas).
        /// </summary>
        private static void SolveHeaderImpulse(SimKickRequest req, SimPlayerAttributes a, SimActionConfig cfg,
            BallSimConfig ball, SimVec3 aim, float distance, float hErr, float vErr,
            out SimVec3 outVelocity, out SimVec3 spinLocal)
        {
            float mBall = SimMath.Max(1e-4f, ball.Mass);
            float mHead = SimMath.Max(2f, cfg.HeaderHeadMass);
            float eHead = SimMath.Clamp(cfg.HeaderRestitution, 0.25f, 0.70f);
            float muHead = SimMath.Clamp(cfg.HeaderTangentialFriction, 0.05f, 0.85f);
            float r = ball.Radius;
            float inertia = SimMath.Max(1e-6f, ball.MomentOfInertia);
            float headingN = SimPlayerAttributes.N(a.Heading);
            float power = SimMath.Clamp01(req.Power);

            float normalPitch;
            if (PlayerIntent.IsShotAction(req.Action))
            {
                float d = req.HasTarget && distance > 1f ? distance : cfg.HeaderDefaultTargetDistance;
                float hDrop = SimMath.Max(0.4f, req.BallPosition.Y - cfg.HeaderTargetHeightOffset);
                float downRad = -SimMath.Atan2Deterministic(hDrop, SimMath.Max(4f, d));
                normalPitch = SimMath.Clamp(downRad + vErr, cfg.HeaderShotPitchMinDeg * SimMath.Deg2Rad, cfg.HeaderShotPitchMaxDeg * SimMath.Deg2Rad);
            }
            else
            {
                float tiltDeg = cfg.HeaderPassNormalTiltBaseDeg + cfg.HeaderPassNormalTiltPowerDeg * power;
                normalPitch = SimMath.Clamp(tiltDeg * SimMath.Deg2Rad + vErr, cfg.HeaderPassPitchMinDeg * SimMath.Deg2Rad, cfg.HeaderPassPitchMaxDeg * SimMath.Deg2Rad);
            }

            // Skill-perturbed 3D forehead normal oriented toward aim direction.
            SimVec3 aimErr = SimMath.RotateY(aim, hErr);
            float ce = SimMath.CosDeterministic(normalPitch);
            float se = SimMath.SinDeterministic(normalPitch);
            SimVec3 headNormal = new SimVec3(aimErr.X * ce, se, aimErr.Z * ce).Normalized;

            // Active 3D forehead velocity = player run-in + neck-snap impulse (2.6-6.0 m/s biomechanics range).
            float runIn = SimMath.Max(0f, SimVec3.Dot(req.KickerVelocity.Flat, aimErr));
            float neckSnap = (cfg.HeaderNeckSnapSpeedMin + cfg.HeaderNeckSnapSpeedRange * headingN) * (0.45f + 0.55f * power);
            SimVec3 vHead3D = headNormal * (runIn * cfg.HeaderRunInTransfer + neckSnap);

            // Pure 3D oblique rigid-body impact on forehead plane (normal restitution + Coulomb tangential friction).
            SimVec3 vRel = req.BallVelocity - vHead3D;
            float vnRel = SimVec3.Dot(vRel, headNormal);
            float massRatio = mHead / (mHead + mBall);
            float jNormal = vnRel < 0f ? -(1f + eHead) * massRatio * mBall * vnRel : 0f;
            SimVec3 vOut3D = req.BallVelocity + headNormal * (jNormal / mBall);

            SimVec3 contactArm = headNormal * -r;
            SimVec3 vRelTang = vRel - headNormal * vnRel;
            float vtMag = vRelTang.Magnitude;
            SimVec3 wWorld = SimVec3.Zero;
            if (vtMag > 1e-4f && jNormal > 1e-5f)
            {
                float jToZero = vtMag * mBall / (1f + mBall * r * r / inertia);
                float jTangMag = SimMath.Min(muHead * jNormal, jToZero);
                SimVec3 jTang = (vRelTang / vtMag) * -jTangMag;
                vOut3D += jTang / mBall;
                // Exact hollow-shell contact torque w = eta * (r_c x J_t) / I (zero ad-hoc glance spin clamps).
                wWorld = SimVec3.Cross(contactArm, jTang) * (cfg.HeaderSpinTransferEfficiency / inertia);
            }

            float spd = vOut3D.Magnitude;
            if (spd > cfg.HeaderMaxSpeed && spd > 1e-4f) vOut3D *= (cfg.HeaderMaxSpeed / spd);
            outVelocity = vOut3D;

            // Express world spin in the header's local (right, up, forward) frame expected by Solve().
            SimVec3 flatDir = vOut3D.Flat.SqrMagnitude > 1e-4f ? vOut3D.Flat.Normalized : aimErr;
            SimVec3 rightAxis = SimVec3.Cross(SimVec3.Up, flatDir);
            spinLocal = new SimVec3(
                SimVec3.Dot(wWorld, rightAxis),
                SimVec3.Dot(wWorld, SimVec3.Up),
                SimVec3.Dot(wWorld, flatDir));
        }

        /// <summary>
        /// Zero-allocation elevation solver for <see cref="KickStyle.DippingFreeKick"/>: brackets launch pitch so the
        /// ball clears a jumping wall at <see cref="SimActionConfig.DippingFreeKickWallDistance"/> right inside
        /// 2.45-2.65 m and dips with heavy topspin under the 2.44 m crossbar at <paramref name="distance"/>.
        /// </summary>
        public static float SolveDippingFreeKickElevation(float speed, float topSpin, float sideSpin, float distance,
            SimActionConfig cfg, BallSimConfig ball) =>
            SolveDippingFreeKickElevation(speed, topSpin, sideSpin, -sideSpin * cfg.ObliqueScrewSpinRatio, distance, cfg, ball);

        public static float SolveDippingFreeKickElevation(float speed, float topSpin, float sideSpin, float screwSpin, float distance,
            SimActionConfig cfg, BallSimConfig ball)
        {
            float wallZ = cfg.DippingFreeKickWallDistance;
            float targetWallY = cfg.DippingFreeKickWallClearance;
            float maxWallY = cfg.DippingFreeKickWallMaxY;
            float targetMaxY = cfg.DippingFreeKickTargetMaxY;
            float targetGoalY = 0.5f * (cfg.DippingFreeKickTargetMinY + cfg.DippingFreeKickTargetMaxY);
            float lo = 11f * SimMath.Deg2Rad;
            float hi = 24f * SimMath.Deg2Rad;
            for (int iter = 0; iter < 11; iter++)
            {
                float mid = 0.5f * (lo + hi);
                float cp = SimMath.CosDeterministic(mid);
                float sp = SimMath.SinDeterministic(mid);
                var b = new SimBall
                {
                    Position = new SimVec3(0f, ball.Radius, 0f),
                    Velocity = new SimVec3(0f, speed * sp, speed * cp),
                    Spin = new SimVec3(topSpin, sideSpin, screwSpin),
                };
                float yAtWall = 0f;
                float yAtGoal = 0f;
                bool passedWall = false;
                for (int step = 0; step < 360; step++)
                {
                    SimVec3 prev = b.Position;
                    BallIntegrator.Step(ref b, ball, FreeFlight, 1f / 120f, ignoreWind: true);
                    if (!passedWall && b.Position.Z >= wallZ)
                    {
                        float f = (wallZ - prev.Z) / SimMath.Max(1e-5f, b.Position.Z - prev.Z);
                        yAtWall = SimMath.Lerp(prev.Y, b.Position.Y, SimMath.Clamp01(f));
                        passedWall = true;
                    }
                    if (b.Position.Z >= distance)
                    {
                        float f = (distance - prev.Z) / SimMath.Max(1e-5f, b.Position.Z - prev.Z);
                        yAtGoal = SimMath.Lerp(prev.Y, b.Position.Y, SimMath.Clamp01(f));
                        break;
                    }
                }
                if (yAtWall > maxWallY || yAtGoal > targetMaxY) hi = mid;
                else if (yAtWall < targetWallY || yAtGoal < targetGoalY) lo = mid;
                else hi = mid;
            }
            return 0.5f * (lo + hi);
        }

        /// <summary>Elevation (radians) and reference backspin for a lob variant, adapting launch angle to pass distance (22 deg for long 38+ m switches, 40 deg for short clipped lobs).</summary>
        public static void LobParams(KickStyle style, SimActionConfig cfg, out float elevation, out float topSpin) =>
            LobParams(style, cfg, 30f, out elevation, out topSpin);

        public static void LobParams(KickStyle style, SimActionConfig cfg, float distance, out float elevation, out float topSpin)
        {
            switch (style)
            {
                case KickStyle.Driven:
                    elevation = cfg.DrivenLobElevationDeg * SimMath.Deg2Rad;
                    topSpin = -cfg.DrivenLobBackSpin;
                    break;
                case KickStyle.LobbedThrough:
                    elevation = cfg.LobbedThroughElevationDeg * SimMath.Deg2Rad;
                    topSpin = -cfg.LobbedThroughBackSpin;
                    break;
                default:
                    // Discrete short/mid vs long-switch elevation buckets preserve O(1) LoftTable cache hits (zero mid-match rebuilds!)
                    float elevDeg = distance > 33.5f ? cfg.LobLongDiagElevationDeg : cfg.LobShortClipElevationDeg;
                    elevation = elevDeg * SimMath.Deg2Rad;
                    topSpin = -cfg.LobBackSpin;
                    break;
            }
        }

        /// <summary>
        /// Exact hollow-shell skid-to-roll speed ratio alpha = v_grip / v0 = (1 + k * f) / (1 + k), derived directly
        /// from <see cref="BallSimConfig.InertiaFactor"/> k = 2/3 (3/5 = 0.60 at zero initial spin).
        /// </summary>
        public static float SkidToRollSpeedRatio(BallSimConfig ball, float launchSpinFraction)
        {
            float k = ball.InertiaFactor;
            return (1f + k * SimMath.Clamp01(launchSpinFraction)) / (1f + k);
        }

        /// <summary>
        /// Exact zero-alloc skid-phase integrator (including aerodynamic drag during sliding) returning distance,
        /// duration, and grip-transition speed for a ground ball launched at <paramref name="v0"/> with initial spin
        /// fraction <paramref name="spinFrac"/>. Matches <see cref="BallIntegrator"/> to sub-centimetre accuracy.
        /// </summary>
        private static void IntegrateSkidPhase(BallSimConfig ball, float v0, float spinFrac,
            out float dSkid, out float tSkid, out float vGrip)
        {
            var b = new SimBall
            {
                Position = new SimVec3(0f, ball.Radius, 0f),
                Velocity = new SimVec3(0f, 0f, v0),
                Spin = new SimVec3((v0 / ball.Radius) * spinFrac, 0f, 0f),
                Grounded = true,
            };
            const float stepDt = 1f / 120f;
            float t = 0f;
            for (int i = 0; i < 480; i++)
            {
                if (BallIntegrator.ContactSlip(b.Velocity, b.Spin, ball.Radius).Magnitude <= 0.06f
                    || b.Velocity.Z <= ball.StopSpeed)
                    break;
                BallIntegrator.Step(ref b, ball, FreeFlight, stepDt, ignoreWind: true);
                t += stepDt;
            }
            dSkid = b.Position.Z;
            tSkid = t;
            vGrip = b.Velocity.Z;
        }

        /// <summary>
        /// Launch speed of an assisted ground pass of <paramref name="distance"/> m (driven passes arrive faster),
        /// matching <see cref="BallIntegrator"/> through the exact hollow-shell skid-then-roll transition via O(1)
        /// cached <see cref="SkidTable"/> lookup (&lt;0.005 ms per query).
        /// </summary>
        public static float GroundPassSpeed(KickStyle style, float power, float distance, SimActionConfig cfg, BallSimConfig ball) =>
            GroundPassSpeed(IntentAction.Pass, style, power, distance, cfg, ball);

        /// <summary>
        /// Launch speed of an assisted ground pass or through ball of <paramref name="distance"/> m.
        /// Through balls arrive slightly slower so the ball checks up into the sprinting receiver's stride.
        /// </summary>
        public static float GroundPassSpeed(IntentAction act, KickStyle style, float power, float distance, SimActionConfig cfg, BallSimConfig ball)
        {
            bool isDriven = style == KickStyle.Driven;
            float arrive = cfg.PassArrivalSpeedMin + cfg.PassArrivalSpeedRange * power;
            if (act == IntentAction.ThroughPass && style != KickStyle.Driven)
                arrive *= cfg.ThroughArrivalSpeedFactor;
            float floorV = isDriven ? cfg.DrivenPassMinLaunchSpeed : cfg.PassMinLaunchSpeed;
            float cap = isDriven
                ? cfg.DrivenPassMaxSpeed
                : (act == IntentAction.Pass && distance <= cfg.ShortPassDistanceCap ? cfg.ShortPassMaxLaunchSpeed : cfg.PassMaxSpeed);
            if (isDriven) arrive += cfg.DrivenPassArrivalBonus;

            float spinFrac = isDriven ? cfg.DrivenPassLaunchSpinFraction : cfg.GroundPassLaunchSpinFraction;
            if (spinFrac >= 0.99f || distance <= 0.5f)
                return SimMath.Clamp(BallFlight.GroundPassSpeedFor(ball, distance, arrive), floorV, cap);

            var skid = SkidTable.For(ball, spinFrac);
            // Fast binary search on cached O(1) skid+roll arrival speed (9 iterations, 0 integrator steps!).
            float lo = floorV;
            float hi = cap;
            for (int iter = 0; iter < 9; iter++)
            {
                float mid = 0.5f * (lo + hi);
                skid.Sample(mid, out float dSkid, out _, out float vGrip);
                float vAtTarget;
                if (dSkid >= distance)
                {
                    float frac = distance / SimMath.Max(1e-4f, dSkid);
                    vAtTarget = SimMath.Sqrt(SimMath.Max(0f, mid * mid * (1f - frac) + vGrip * vGrip * frac));
                }
                else
                {
                    vAtTarget = BallFlight.GroundSpeedAfter(ball, vGrip, distance - dSkid);
                }
                if (vAtTarget < arrive) lo = mid; else hi = mid;
            }
            return SimMath.Clamp(0.5f * (lo + hi), floorV, cap);
        }

        /// <summary>
        /// Target ground-pass distance (m) implied by a given <paramref name="power"/> (0..1), derived from
        /// the ball rolling deceleration so <see cref="AimAssist"/> target selection agrees with <see cref="GroundPassSpeed"/>.
        /// </summary>
        public static float GroundPassRangeForPower(float power, SimActionConfig cfg, BallSimConfig ball)
        {
            float p = SimMath.Clamp01(power);
            float maxD = cfg.UnassistedPassMinDistance + cfg.UnassistedPassDistanceRange;
            // Invert GroundPassSpeedFor across [UnassistedPassMinDistance, maxD] using a calibrated speed curve
            // (surface-aware via BallFlight.GroundRollDistance ratio vs normal grass).
            float arrive = cfg.PassArrivalSpeedMin + cfg.PassArrivalSpeedRange * p;
            float targetLaunch = arrive + (cfg.PassMaxSpeed - arrive) * (0.14f + 0.78f * p);
            float maxRollAtMax = BallFlight.GroundRollDistance(ball, cfg.PassMaxSpeed) - BallFlight.GroundRollDistance(ball, cfg.PassArrivalSpeedMin + cfg.PassArrivalSpeedRange);
            float curRoll = BallFlight.GroundRollDistance(ball, targetLaunch) - BallFlight.GroundRollDistance(ball, arrive);
            float frac = maxRollAtMax > 1f ? SimMath.Clamp01(curRoll / maxRollAtMax) : p;
            return SimMath.Clamp(cfg.UnassistedPassMinDistance + cfg.UnassistedPassDistanceRange * frac,
                cfg.UnassistedPassMinDistance, maxD);
        }

        /// <summary>Error-cone standard deviation (radians) for a kick.</summary>
        public static float ErrorSigma(SimKickRequest req, SimPlayerAttributes a, SimActionConfig cfg, float power,
            bool weakFoot, float distance)
        {
            float baseDeg;
            float skill;
            switch (req.Action)
            {
                case IntentAction.ThroughPass:
                    baseDeg = cfg.ThroughErrorDeg; skill = 0.5f * (a.ShortPassing + a.Vision); break;
                case IntentAction.Lob:
                    baseDeg = cfg.LobErrorDeg; skill = a.LongPassing; break;
                case IntentAction.Cross:
                    baseDeg = cfg.CrossErrorDeg; skill = a.Crossing; break;
                case IntentAction.Shoot:
                    baseDeg = cfg.ShotErrorDeg;
                    if (req.Style == KickStyle.PowerShot) baseDeg *= 1.52f;
                    else if (req.Style == KickStyle.Trivela) baseDeg *= cfg.TrivelaErrorScale;
                    skill = req.Style == KickStyle.Trivela
                        ? 0.5f * (a.Finishing + a.Curve)
                        : (distance > 0f && distance < 18f ? a.Finishing : 0.5f * (a.Finishing + a.LongShots));
                    break;
                case IntentAction.FinesseShot:
                    baseDeg = cfg.FinesseErrorDeg; skill = 0.5f * (a.Finishing + a.Curve); break;
                case IntentAction.DrivenShot:
                    baseDeg = cfg.DrivenErrorDeg * cfg.LowDrivenErrorScale; skill = 0.5f * (a.Finishing + a.ShotPower); break;
                default:
                    baseDeg = cfg.PassErrorDeg; skill = distance > 25f ? a.LongPassing : a.ShortPassing; break;
            }

            if (req.IsHeader) skill = a.Heading;
            float skillFactor = 1.15f - SimMath.Clamp01(skill / 99f);
            float composure = SimPlayerAttributes.N(a.Composure);
            float pressureFactor = 1f + cfg.PressureErrorFactor * SimMath.Clamp01(req.Pressure) * (1f - 0.5f * composure);
            float wf = weakFoot ? 1f + cfg.WeakFootErrorPerStar * (5 - SimMath.Clamp(a.WeakFoot, 1, 5)) : 1f;
            float powerFactor = 1f + cfg.PowerErrorFactor * power * power;
            float header = req.IsHeader ? cfg.HeaderErrorFactor : 1f;
            float volley = (!req.IsHeader && req.BallPosition.Y > 0.45f && PlayerIntent.IsShotAction(req.Action))
                ? cfg.VolleyErrorFactor * (0.85f + 0.25f * SimMath.Clamp01((req.BallPosition.Y - 0.45f) / 0.8f))
                : 1f;
            float distFactor = PlayerIntent.IsPassAction(req.Action) && distance > 35f
                ? 1f + 1.15f * SimMath.Clamp01((distance - 35f) / 18f)
                : 1f;
            return baseDeg * SimMath.Deg2Rad * skillFactor * pressureFactor * wf * powerFactor * header * volley * distFactor;
        }

        /// <summary>
        /// Launch speed for a lofted ball (launched from the ground) to first land <paramref name="distance"/> away.
        /// Solved by bisection against the real integrator, so drag and spin are accounted for. Deterministic.
        /// </summary>
        public static float LoftedSpeed(float distance, float elevation, float topSpin, BallSimConfig ball)
        {
            float lo = 2f;
            float hi = ball.MaxSpeed;
            if (Carry(hi, elevation, topSpin, ball) < distance) return hi;
            for (int i = 0; i < 14; i++)
            {
                float mid = 0.5f * (lo + hi);
                if (Carry(mid, elevation, topSpin, ball) < distance) lo = mid; else hi = mid;
            }

            return 0.5f * (lo + hi);
        }

        public static float LoftedSpeedCached(float distance, float elevation, float topSpin, BallSimConfig ball) =>
            LoftTable.For(ball, elevation, topSpin).SpeedForCarry(distance);

        public static float LoftedTimeCached(float speed, float elevation, float topSpin, BallSimConfig ball) =>
            LoftTable.For(ball, elevation, topSpin).TimeAtSpeed(speed);

        /// <summary>Pre-warms the standard loft tables on <paramref name="ball"/> so live match ticks allocate zero bytes.</summary>
        public static void PrewarmLoftTables(BallSimConfig ball, SimActionConfig cfg)
        {
            if (ball == null || cfg == null) return;
            LobParams(KickStyle.Default, cfg, out float eDef, out float sDef);
            LoftTable.For(ball, eDef, sDef);
            LobParams(KickStyle.Driven, cfg, out float eDrv, out float sDrv);
            LoftTable.For(ball, eDrv, sDrv);
            LobParams(KickStyle.LobbedThrough, cfg, out float eLt, out float sLt);
            LoftTable.For(ball, eLt, sLt);
            LoftTable.For(ball, cfg.CrossElevationDeg * SimMath.Deg2Rad, -5f);
            LoftTable.For(ball, cfg.ChipElevationDeg * SimMath.Deg2Rad, -cfg.ChipBackSpin);
            LoftTable.For(ball, 25f * SimMath.Deg2Rad, 0f);
        }

        private static readonly PitchSpec FreeFlight = new PitchSpec(10000f, 10000f, 7.32f, 2.44f, 16.5f, 40.32f);

        public static float PassFlightTime(IntentAction action, float power, float distance, bool throwIn,
            SimActionConfig cfg, BallSimConfig ball) =>
            PassFlightTime(action, KickStyle.Default, power, distance, throwIn, cfg, ball);

        /// <summary>
        /// Travel time (s) for an assisted pass to cover <paramref name="distance"/> m, matching <see cref="Solve"/>
        /// including the exact hollow-shell skid-then-roll duration for ground passes and cached loft tables for aerial balls.
        /// </summary>
        public static float PassFlightTime(IntentAction action, KickStyle style, float power, float distance, bool throwIn,
            SimActionConfig cfg, BallSimConfig ball)
        {
            if (distance <= 0f) return 0f;
            power = SimMath.Clamp01(power);
            switch (action)
            {
                case IntentAction.Lob:
                {
                    LobParams(style, cfg, out float e, out float back);
                    var lt = LoftTable.For(ball, e, back);
                    return lt.TimeAtSpeed(SimMath.Min(lt.SpeedForCarry(distance), cfg.LoftedPassMaxSpeed));
                }
                case IntentAction.Cross:
                {
                    var lt = LoftTable.For(ball, cfg.CrossElevationDeg * SimMath.Deg2Rad, -cfg.CrossBackSpin);
                    return lt.TimeAtSpeed(SimMath.Min(lt.SpeedForCarry(distance), cfg.LoftedPassMaxSpeed));
                }
            }

            if (throwIn)
            {
                var lt = LoftTable.For(ball, 25f * SimMath.Deg2Rad, 0f);
                return lt.TimeAtSpeed(SimMath.Min(lt.SpeedForCarry(SimMath.Max(distance, 5f)), 15f));
            }

            float v0 = GroundPassSpeed(action, style, power, distance, cfg, ball);
            float spinFrac = style == KickStyle.Driven ? cfg.DrivenPassLaunchSpinFraction : cfg.GroundPassLaunchSpinFraction;
            if (spinFrac < 0.99f)
            {
                SkidTable.For(ball, spinFrac).Sample(v0, out float dSkid, out float tSkid, out float vGrip);
                if (distance <= dSkid)
                {
                    float frac = distance / SimMath.Max(1e-4f, dSkid);
                    return tSkid * frac;
                }
                float rollDist = distance - dSkid;
                float tRoll = BallFlight.GroundPassTime(ball, rollDist, vGrip);
                if (float.IsPositiveInfinity(tRoll))
                    tRoll = BallFlight.GroundPassTime(ball, BallFlight.GroundRollDistance(ball, vGrip) * 0.999f, vGrip);
                return tSkid + tRoll;
            }

            float t = BallFlight.GroundPassTime(ball, distance, v0);
            if (float.IsPositiveInfinity(t))
                t = BallFlight.GroundPassTime(ball, BallFlight.GroundRollDistance(ball, v0) * 0.999f, v0);
            return t;
        }

        public static float LoftedTime(float speed, float elevation, float topSpin, BallSimConfig ball)
        {
            Carry(speed, elevation, topSpin, ball, out float time);
            return time;
        }

        public static float Carry(float speed, float elevation, float topSpin, BallSimConfig ball) =>
            Carry(speed, elevation, topSpin, ball, out _);

        [ThreadStatic] public static int CarrySimulations;

        private static float Carry(float speed, float elevation, float topSpin, BallSimConfig ball, out float time)
        {
            CarrySimulations++;
            float cp = SimMath.CosDeterministic(elevation);
            var b = new SimBall
            {
                Position = new SimVec3(0f, ball.Radius, 0f),
                Velocity = new SimVec3(0f, speed * SimMath.SinDeterministic(elevation), speed * cp),
                Spin = new SimVec3(topSpin, 0f, 0f),
            };
            int steps = 0;
            for (int i = 0; i < 1200; i++)
            {
                steps++;
                BallStepFlags f = BallIntegrator.Step(ref b, ball, FreeFlight, 1f / 120f, ignoreWind: true);
                if ((f & (BallStepFlags.Bounced | BallStepFlags.StartedRolling)) != 0) break;
            }

            time = steps / 120f;
            return b.Position.Z;
        }

        public static float CurlPreAim(float sideSpin, float distance, float speed, BallSimConfig ball, float totalSpin = -1f)
        {
            if (speed < 1f) return 0f;
            float magnus = BallIntegrator.EffectiveMagnusCoefficient(ball, totalSpin >= 0f ? totalSpin : SimMath.Abs(sideSpin), speed);
            float theta = 0.5f * magnus * sideSpin * distance / (ball.Mass * speed);
            return -theta * 0.85f;
        }

        public sealed class LoftTable
        {
            public const float MinSpeed = 2f;
            public const float SpeedStep = 0.125f;

            private float _elevation, _spin;
            private float _mass, _radius, _gravity, _rho, _muAir, _cdLow, _cdHigh, _cdSuperStart, _cdSuperSpan, _cdSuperSlope,
                _crisisStart, _crisisEnd, _spinDragShift, _magnus, _spinDecay, _restV, _max, _maxSpin,
                _liftSat, _liftLin, _liftScale, _dragSpin, _knuckle, _knSlow,
                _knMin, _knFull, _knMaxRps, _knSt, _knOnset, _knMaxN;
            private bool _liftModel;
            private float[] _carry;
            private float[] _time;
            private int _n;

            private static volatile LoftTable[] s_sharedCache;
            private static readonly object s_sharedLock = new object();

            public static LoftTable For(BallSimConfig cfg, float elevation, float topSpin)
            {
                // Quantize keys finely to avoid cache misses from tiny float noise without shifting carry time.
                float qEl = (int)(elevation * 100000f + (elevation >= 0f ? 0.5f : -0.5f)) * 1e-5f;
                float qSp = (int)(topSpin * 100f + (topSpin >= 0f ? 0.5f : -0.5f)) * 0.01f;
                LoftTable[] cache = cfg.CachedLoftTables;
                if (cache != null)
                {
                    for (int i = 0; i < cache.Length; i++)
                    {
                        LoftTable c = cache[i];
                        if (c != null && c._elevation == qEl && c._spin == qSp && c.Matches(cfg)) return c;
                    }
                }

                // Check immutable process-wide structural cache first (zero-alloc & zero rebuild across identical BallSimConfigs).
                LoftTable[] shared = s_sharedCache;
                if (shared != null)
                {
                    for (int i = 0; i < shared.Length; i++)
                    {
                        LoftTable c = shared[i];
                        if (c != null && c._elevation == qEl && c._spin == qSp && c.Matches(cfg))
                        {
                            return c;
                        }
                    }
                }

                LoftTable t = Build(cfg, qEl, qSp);
                lock (s_sharedLock)
                {
                    LoftTable[] cur = s_sharedCache;
                    int sn = cur?.Length ?? 0;
                    for (int i = 0; i < sn; i++)
                        if (cur[i] != null && cur[i]._elevation == qEl && cur[i]._spin == qSp && cur[i].Matches(cfg))
                            return cur[i];
                    int keepS = Math.Min(sn, 63);
                    var nextS = new LoftTable[keepS + 1];
                    if (keepS > 0) Array.Copy(cur, sn - keepS, nextS, 0, keepS);
                    nextS[keepS] = t;
                    s_sharedCache = nextS;
                }
                // Copy-on-write per-config cache as well.
                int n = cache?.Length ?? 0;
                int keep = 0;
                for (int i = 0; i < n; i++)
                    if (cache[i] != null && !(cache[i]._elevation == qEl && cache[i]._spin == qSp)) keep++;
                int skip = Math.Max(0, keep - 7);
                var next = new LoftTable[keep - skip + 1];
                int k = 0;
                for (int i = 0; i < n; i++)
                {
                    LoftTable c = cache[i];
                    if (c == null || (c._elevation == qEl && c._spin == qSp)) continue;
                    if (skip > 0) { skip--; continue; }
                    next[k++] = c;
                }

                next[k] = t;
                cfg.CachedLoftTables = next;
                return t;
            }

            private bool Matches(BallSimConfig c) =>
                _mass == c.Mass && _radius == c.Radius && _gravity == c.Gravity && _rho == c.AirDensity
                && _muAir == c.AirDynamicViscosity
                && _cdLow == c.DragCoefficientLowSpeed && _cdHigh == c.DragCoefficientHighSpeed
                && _cdSuperStart == c.DragSupercriticalStartSpeed && _cdSuperSpan == c.DragSupercriticalRiseSpan
                && _cdSuperSlope == c.DragSupercriticalSlope
                && _crisisStart == c.DragCrisisStartSpeed && _crisisEnd == c.DragCrisisEndSpeed
                && _spinDragShift == c.SpinDragCrisisShift
                && _magnus == c.MagnusCoefficient && _spinDecay == c.AirSpinDecayTime
                && _restV == c.RestVerticalSpeed && _max == c.MaxSpeed && _maxSpin == c.MaxSpin
                && _liftModel == c.UseSpinParameterLift && _liftSat == c.LiftSaturation && _liftLin == c.LiftLinear
                && _liftScale == c.LiftScale && _dragSpin == c.DragSpinFactor
                && _knuckle == c.KnuckleForceCoefficient && _knSlow == c.KnuckleSlowWakeCoefficient
                && _knMin == c.KnuckleMinSpeed && _knFull == c.KnuckleFullSpeed && _knMaxRps == c.KnuckleMaxSpinRevPerSec
                && _knSt == c.KnuckleWakeOscillationNumber && _knOnset == c.KnuckleOnsetDistance && _knMaxN == c.KnuckleMaxForceN;

            private static LoftTable Build(BallSimConfig c, float elevation, float topSpin)
            {
                var t = new LoftTable
                {
                    _elevation = elevation, _spin = topSpin,
                    _mass = c.Mass, _radius = c.Radius, _gravity = c.Gravity, _rho = c.AirDensity,
                    _muAir = c.AirDynamicViscosity,
                    _cdLow = c.DragCoefficientLowSpeed, _cdHigh = c.DragCoefficientHighSpeed,
                    _cdSuperStart = c.DragSupercriticalStartSpeed, _cdSuperSpan = c.DragSupercriticalRiseSpan,
                    _cdSuperSlope = c.DragSupercriticalSlope,
                    _crisisStart = c.DragCrisisStartSpeed, _crisisEnd = c.DragCrisisEndSpeed,
                    _spinDragShift = c.SpinDragCrisisShift,
                    _magnus = c.MagnusCoefficient, _spinDecay = c.AirSpinDecayTime,
                    _restV = c.RestVerticalSpeed, _max = c.MaxSpeed, _maxSpin = c.MaxSpin,
                    _liftModel = c.UseSpinParameterLift, _liftSat = c.LiftSaturation, _liftLin = c.LiftLinear,
                    _liftScale = c.LiftScale, _dragSpin = c.DragSpinFactor,
                    _knuckle = c.KnuckleForceCoefficient, _knSlow = c.KnuckleSlowWakeCoefficient,
                    _knMin = c.KnuckleMinSpeed, _knFull = c.KnuckleFullSpeed, _knMaxRps = c.KnuckleMaxSpinRevPerSec,
                    _knSt = c.KnuckleWakeOscillationNumber, _knOnset = c.KnuckleOnsetDistance, _knMaxN = c.KnuckleMaxForceN,
                };
                int n = Math.Max(2, (int)((c.MaxSpeed - MinSpeed) / SpeedStep) + 2);
                t._carry = new float[n];
                t._time = new float[n];
                t._n = n;
                for (int i = 0; i < n; i++)
                {
                    float s = Math.Min(c.MaxSpeed, MinSpeed + i * SpeedStep);
                    t._carry[i] = Carry(s, elevation, topSpin, c, out float time);
                    t._time[i] = time;
                }

                return t;
            }

            public float SpeedForCarry(float distance)
            {
                if (distance <= _carry[0]) return MinSpeed;
                if (distance >= _carry[_n - 1]) return _max;
                int lo = 0, hi = _n - 1;
                while (hi - lo > 1)
                {
                    int mid = (lo + hi) >> 1;
                    if (_carry[mid] <= distance) lo = mid; else hi = mid;
                }

                float span = _carry[hi] - _carry[lo];
                float f = span > 0f ? (distance - _carry[lo]) / span : 0f;
                return Math.Min(_max, MinSpeed + (lo + f) * SpeedStep);
            }

            public float TimeAtSpeed(float speed)
            {
                if (speed <= MinSpeed) return _time[0];
                if (speed >= _max) return _time[_n - 1];
                float x = (speed - MinSpeed) / SpeedStep;
                int i = (int)x;
                if (i >= _n - 1) return _time[_n - 1];
                return SimMath.Lerp(_time[i], _time[i + 1], x - i);
            }
        }

        /// <summary>
        /// Cached skid-phase lookup table keyed by quantized launch-spin fraction &amp; BallSimConfig fingerprint,
        /// giving O(1) sub-microsecond <see cref="GroundPassSpeed"/> and <see cref="PassFlightTime"/> queries.
        /// </summary>
        public sealed class SkidTable
        {
            public const float MinSpeed = 2f;
            public const float SpeedStep = 0.5f;

            private float _spinFrac;
            private float _mass, _radius, _gravity, _rho, _muAir, _cdLow, _cdHigh, _cdSuperStart, _cdSuperSpan, _cdSuperSlope,
                _crisisStart, _crisisEnd, _slide, _stop, _max;
            private float[] _dSkid;
            private float[] _tSkid;
            private float[] _vGrip;
            private int _n;

            public static SkidTable For(BallSimConfig cfg, float spinFrac)
            {
                float qSp = (int)(SimMath.Clamp01(spinFrac) * 100f + 0.5f) * 0.01f;
                SkidTable[] cache = cfg.CachedSkidTables;
                if (cache != null)
                {
                    for (int i = 0; i < cache.Length; i++)
                    {
                        SkidTable c = cache[i];
                        if (c != null && c._spinFrac == qSp && c.Matches(cfg)) return c;
                    }
                }

                SkidTable t = Build(cfg, qSp);
                int n = cache?.Length ?? 0;
                int keep = 0;
                for (int i = 0; i < n; i++)
                    if (cache[i] != null && cache[i]._spinFrac != qSp) keep++;
                int skip = Math.Max(0, keep - 5);
                var next = new SkidTable[keep - skip + 1];
                int k = 0;
                for (int i = 0; i < n; i++)
                {
                    SkidTable c = cache[i];
                    if (c == null || c._spinFrac == qSp) continue;
                    if (skip > 0) { skip--; continue; }
                    next[k++] = c;
                }
                next[k] = t;
                cfg.CachedSkidTables = next;
                return t;
            }

            private bool Matches(BallSimConfig c) =>
                _mass == c.Mass && _radius == c.Radius && _gravity == c.Gravity && _rho == c.AirDensity
                && _muAir == c.AirDynamicViscosity
                && _cdLow == c.DragCoefficientLowSpeed && _cdHigh == c.DragCoefficientHighSpeed
                && _cdSuperStart == c.DragSupercriticalStartSpeed && _cdSuperSpan == c.DragSupercriticalRiseSpan
                && _cdSuperSlope == c.DragSupercriticalSlope
                && _crisisStart == c.DragCrisisStartSpeed && _crisisEnd == c.DragCrisisEndSpeed
                && _slide == c.SlidingFriction && _stop == c.StopSpeed && _max == c.MaxSpeed;

            private static SkidTable Build(BallSimConfig c, float spinFrac)
            {
                var t = new SkidTable
                {
                    _spinFrac = spinFrac,
                    _mass = c.Mass, _radius = c.Radius, _gravity = c.Gravity, _rho = c.AirDensity,
                    _muAir = c.AirDynamicViscosity,
                    _cdLow = c.DragCoefficientLowSpeed, _cdHigh = c.DragCoefficientHighSpeed,
                    _cdSuperStart = c.DragSupercriticalStartSpeed, _cdSuperSpan = c.DragSupercriticalRiseSpan,
                    _cdSuperSlope = c.DragSupercriticalSlope,
                    _crisisStart = c.DragCrisisStartSpeed, _crisisEnd = c.DragCrisisEndSpeed,
                    _slide = c.SlidingFriction, _stop = c.StopSpeed, _max = c.MaxSpeed,
                };
                int n = Math.Max(2, (int)((c.MaxSpeed - MinSpeed) / SpeedStep) + 2);
                t._dSkid = new float[n];
                t._tSkid = new float[n];
                t._vGrip = new float[n];
                t._n = n;
                for (int i = 0; i < n; i++)
                {
                    float s = Math.Min(c.MaxSpeed, MinSpeed + i * SpeedStep);
                    IntegrateSkidPhase(c, s, spinFrac, out t._dSkid[i], out t._tSkid[i], out t._vGrip[i]);
                }
                return t;
            }

            public void Sample(float speed, out float dSkid, out float tSkid, out float vGrip)
            {
                if (speed <= MinSpeed)
                {
                    dSkid = _dSkid[0]; tSkid = _tSkid[0]; vGrip = _vGrip[0];
                    return;
                }
                if (speed >= _max)
                {
                    int last = _n - 1;
                    dSkid = _dSkid[last]; tSkid = _tSkid[last]; vGrip = _vGrip[last];
                    return;
                }
                float x = (speed - MinSpeed) / SpeedStep;
                int i = (int)x;
                if (i >= _n - 1)
                {
                    int last = _n - 1;
                    dSkid = _dSkid[last]; tSkid = _tSkid[last]; vGrip = _vGrip[last];
                    return;
                }
                float f = x - i;
                dSkid = SimMath.Lerp(_dSkid[i], _dSkid[i + 1], f);
                tSkid = SimMath.Lerp(_tSkid[i], _tSkid[i + 1], f);
                vGrip = SimMath.Lerp(_vGrip[i], _vGrip[i + 1], f);
            }
        }
    }
}
