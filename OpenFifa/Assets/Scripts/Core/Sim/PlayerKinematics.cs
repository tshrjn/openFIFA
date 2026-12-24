namespace OpenFifa.Core
{
    /// <summary>
    /// Attribute-driven player movement: acceleration curves per <see cref="SimAccelerationType"/>,
    /// braking, speed-dependent turn rate, plant-and-turn slowdown and stamina. Pure and deterministic.
    /// </summary>
    public static class PlayerKinematics
    {
        public static float SprintSpeed(SimPlayerAttributes a, PlayerKinematicsConfig c, float stamina) =>
            (c.SprintSpeedMin + c.SprintSpeedRange * SimPlayerAttributes.N(a.Pace)) * StaminaFactor(c, stamina);

        /// <summary>
        /// Progressive fatigue multiplier on speed and burst: fresh players (&gt;55% stamina) hold &gt;93.5% pace;
        /// glycogen depletion below 55% progressively softens sprint burst and top speed down to ExhaustedFactor.
        /// Uses a fast zero-transcendental sqrt/linear blend (~s^0.72, max deviation &lt; 0.015).
        /// </summary>
        public static readonly PlayerKinematicsConfig DefaultConfig = new PlayerKinematicsConfig();

        public static float StaminaFactor(PlayerKinematicsConfig c, float stamina)
        {
            float s = SimMath.Clamp01(stamina);
            float w = c.StaminaSqrtWeight;
            float shaped = w * SimMath.Sqrt(s) + (1f - w) * s;
            return SimMath.Lerp(c.ExhaustedFactor, 1f, shaped);
        }

        /// <summary>
        /// Progressive fatigue error penalty (0 when fresh >= knee stamina, rising smoothly to 1.0 at 0 stamina)
        /// used to soften late-game touch precision and kick accuracy across the final 30 minutes.
        /// </summary>
        public static float FatigueErrorFactor(float stamina, PlayerKinematicsConfig c = null)
        {
            var cfg = c ?? DefaultConfig;
            float s = SimMath.Clamp01(stamina);
            float knee = cfg.FatigueErrorKnee;
            if (s >= knee) return 0f;
            float u = (knee - s) / knee;
            float lw = cfg.FatigueErrorLinearWeight;
            return lw * u + (1f - lw) * u * u;
        }

        public static float PeakAcceleration(SimPlayerAttributes a, PlayerKinematicsConfig c) =>
            c.AccelMin + c.AccelRange * SimPlayerAttributes.N(a.Acceleration);

        /// <summary>Fatigue multiplier on acceleration burst (stronger than peak top-speed loss).</summary>
        public static float StaminaAccelFactor(PlayerKinematicsConfig c, float stamina)
        {
            float s = SimMath.Clamp01(stamina);
            float w = c.StaminaSqrtWeight;
            float shaped = w * SimMath.Sqrt(s) + (1f - w) * s;
            return SimMath.Lerp(c.StaminaAccelFloor, 1f, shaped);
        }

        public static float Deceleration(SimPlayerAttributes a, PlayerKinematicsConfig c) =>
            c.DecelMin + c.DecelRange * SimPlayerAttributes.N(a.Agility);

        /// <summary>Speed-dependent lateral (centripetal) acceleration capacity (m/s^2).</summary>
        public static float LateralAccel(SimPlayerAttributes a, PlayerKinematicsConfig c, float speed)
        {
            float aw = c.AgilityLateralWeight;
            float agile = aw * SimPlayerAttributes.N(a.Agility) + (1f - aw) * SimPlayerAttributes.N(a.Balance);
            float lowLat = c.LateralAccelMin + c.LateralAccelRange * agile;
            float speedFrac = SimMath.Clamp01(speed / SimMath.Max(1f, c.LateralAccelDecaySpeed));
            return lowLat * SimMath.Lerp(1f, c.LateralAccelHighSpeedScale, speedFrac);
        }

        /// <summary>Max yaw rate (rad/s) at a given speed.</summary>
        public static float TurnRate(SimPlayerAttributes a, PlayerKinematicsConfig c, float speed)
        {
            float aw = c.AgilityLateralWeight;
            float agile = aw * SimPlayerAttributes.N(a.Agility) + (1f - aw) * SimPlayerAttributes.N(a.Balance);
            float rate = (c.TurnRateMin + c.TurnRateRange * agile) / (1f + speed / c.TurnRateHalfSpeed);
            float lateral = LateralAccel(a, c, speed);
            return speed > 0.1f ? SimMath.Min(rate, lateral / speed) : rate;
        }

        /// <summary>
        /// Smooth A-S acceleration multiplier at speed fraction <paramref name="f"/> (0 = standing, 1 = top speed)
        /// across all 7 AcceleRATE tiers. Explosive front-loads burst; Lengthy retains pull near top speed.
        /// </summary>
        public static float AccelerationCurve(SimAccelerationType type, float f, PlayerKinematicsConfig c = null)
        {
            var cfg = c ?? DefaultConfig;
            f = SimMath.Clamp01(f);
            float u = f * f * (3f - 2f * f); // smooth C1 S-curve transition
            float a0, a1;
            switch (type)
            {
                case SimAccelerationType.Explosive:
                    a0 = cfg.AccelExplosiveStart; a1 = cfg.AccelExplosiveEnd; break;
                case SimAccelerationType.MostlyExplosive:
                    a0 = cfg.AccelMostlyExplosiveStart; a1 = cfg.AccelMostlyExplosiveEnd; break;
                case SimAccelerationType.ControlledExplosive:
                    a0 = cfg.AccelControlledExplosiveStart; a1 = cfg.AccelControlledExplosiveEnd; break;
                case SimAccelerationType.ControlledLengthy:
                    a0 = cfg.AccelControlledLengthyStart; a1 = cfg.AccelControlledLengthyEnd; break;
                case SimAccelerationType.MostlyLengthy:
                    a0 = cfg.AccelMostlyLengthyStart; a1 = cfg.AccelMostlyLengthyEnd; break;
                case SimAccelerationType.Lengthy:
                    a0 = cfg.AccelLengthyStart; a1 = cfg.AccelLengthyEnd; break;
                default:
                    a0 = cfg.AccelControlledStart; a1 = cfg.AccelControlledEnd; break;
            }
            return SimMath.Lerp(a0, a1, u);
        }

        /// <summary>
        /// Advances one player by <paramref name="dt"/>.
        /// </summary>
        /// <param name="move">Desired flat direction, magnitude 0..1 is throttle.</param>
        /// <param name="speedCap">Hard cap on speed (dribbling, jockey, shield); use float.MaxValue for none.</param>
        /// <param name="faceDir">If non-zero, the body turns to face this direction (jockey/strafe) instead of the run.</param>
        /// <param name="responsiveness">
        /// Multiplier on turn rate, acceleration and braking (1 = normal). Below 1 for a player who is wrong-footed by a
        /// fake or knocked off balance: his body is committed and slow to re-orient.
        /// </param>
        public static void Step(ref SimPlayer p, SimPlayerAttributes a, PlayerKinematicsConfig c,
            SimVec3 move, bool sprint, float speedCap, SimVec3 faceDir, float dt, float responsiveness = 1f,
            float staminaClockScale = 1f, float broadcastPaceScale = 1f)
        {
            SimVec3 flatMove = move.Flat;
            float throttle = SimMath.Clamp01(flatMove.Magnitude);
            float sprintSpeed = SprintSpeed(a, c, p.Stamina) * broadcastPaceScale;
            float top = sprint ? sprintSpeed : sprintSpeed * c.JogFraction;
            float target = SimMath.Min(top * throttle, speedCap);

            SimVec3 vel = p.Velocity.Flat;
            float speed = vel.Magnitude;
            bool strafing = faceDir.SqrMagnitude > 1e-6f;
            // From rest, a strafing (jockeying) player steps straight off in the move direction: his run is free of the
            // body. Starting from the facing instead deadlocked any move more than 90 deg off it (a backward step):
            // plant-and-turn zeroed the speed every tick, so the heading reset to the facing and he never moved.
            float heading = speed > 0.05f ? SimMath.Yaw(vel)
                : (strafing && throttle > 1e-3f ? SimMath.Yaw(flatMove) : p.Facing);
            float turnRate = TurnRate(a, c, speed) * responsiveness;
            float brakeBlend = 0f;
            float agileBal = c.AgilityCodWeight * SimPlayerAttributes.N(a.Agility) + (1f - c.AgilityCodWeight) * SimPlayerAttributes.N(a.Balance);

            if (throttle > 1e-3f)
            {
                float desired = SimMath.Yaw(flatMove);
                float delta = SimMath.DeltaAngle(heading, desired);
                float absDelta = SimMath.Abs(delta);
                // Smooth standstill agility bonus (no discontinuous jump); strafing stays agile.
                float lowSpeedBoost = 1f + c.CodLowSpeedTurnBoost * (1f - SimMath.Clamp01(speed / c.CodLowSpeedTurnBoostRange));
                float maxTurn = (strafing ? turnRate * c.StrafeTurnRateMultiplier : turnRate * lowSpeedBoost) * dt;

                // Strictly C1 continuous analog 360-deg COD & reversal plant law (zero boolean branch jumps across speed or angle):
                // - cutOnset ramps smoothly across [CodCutOnsetStartRad, CodCutOnsetEndRad].
                // - codSpeedWeight ramps smoothly across [CodLowSpeedBlendStart, CodLowSpeedBlendEnd] blending align vs COD cap.
                // - plantBlend ramps smoothly across [CodPlantStartRad, CodPlantEndRad].
                float cutOnset = SmoothStep(c.CodCutOnsetStartRad, c.CodCutOnsetEndRad, absDelta);
                float plantBlend = SmoothStep(c.CodPlantStartRad, c.CodPlantEndRad, absDelta);
                float plantFactor = strafing ? 0f : SmoothStep(c.CodPlantBrakeStart, c.CodPlantBrakeEnd, plantBlend);
                float nearRest = SmoothStep(c.CodNearRestHigh, c.CodNearRestLow, speed);

                // Smooth heading evolution: full turn rate on normal cuts, gentle plant-foot arc while braking hard,
                // and rate-limited rapid standstill pivot once speed settles near zero.
                float activeTurnCap = SimMath.Lerp(maxTurn, c.CodPlantArcRadPerSec * dt, plantFactor * (1f - nearRest));
                activeTurnCap = SimMath.Lerp(activeTurnCap, maxTurn * c.CodStandstillPivotBoost, nearRest);
                heading += SimMath.Clamp(delta, -activeTurnCap, activeTurnCap);

                float remaining = SimMath.DeltaAngle(heading, desired);
                float absRem = SimMath.Abs(remaining);

                // Always evaluate both align target and COD-cap target, then blend smoothly with C1 codWeight (no speed>=1.2 jump).
                float align = SimMath.CosDeterministic(remaining);
                float alignBlend = SmoothStep(c.CodAlignStartRad, c.CodAlignEndRad, absRem);
                float alignTarget = target * SimMath.Lerp(1f, align > 0f ? align : 0f, alignBlend);

                float codSpeedWeight = strafing ? 0f : SmoothStep(c.CodLowSpeedBlendStart, c.CodLowSpeedBlendEnd, speed);
                float codWeight = strafing ? 0f : SimMath.Max(codSpeedWeight * cutOnset, p.CodFloorSpeed > 1e-4f ? cutOnset : 0f);
                if (codWeight > 1e-4f)
                {
                    if (p.CodEntrySpeed <= 1e-4f) p.CodEntrySpeed = speed;
                    float sinHalf = SimMath.SinDeterministic(SimMath.Min(absDelta, SimMath.Pi) * 0.5f);
                    float angleCurve = (float)System.Math.Pow(sinHalf, c.CodDropExponent);
                    float vNorm = SimMath.Clamp01((p.CodEntrySpeed - c.CodDropSpeedMin) / c.CodDropSpeedRange);
                    float drop = cutOnset * angleCurve * (c.CodDropBase + c.CodDropSpeedScale * vNorm) * (c.CodDropAgilityBase - c.CodDropAgilityScale * agileBal);
                    float codKeep = SimMath.Clamp(1f - drop, c.CodKeepMin, c.CodKeepMax);
                    float plantKeep = c.CodPlantExitKeepMin + c.CodPlantExitKeepRange * agileBal;
                    codKeep = SimMath.Lerp(codKeep, plantKeep, plantBlend);
                    float curFloor = p.CodEntrySpeed * codKeep;
                    // Continuously tighten CodFloorSpeed from entry speed if stick widens mid-cut (never ratchets on constant angle).
                    p.CodFloorSpeed = p.CodFloorSpeed > 1e-4f ? SimMath.Min(p.CodFloorSpeed, curFloor) : curFloor;
                    float plantApexSpeed = p.CodEntrySpeed * c.PlantExitSpeedFraction * (c.PlantAgilityScaleBase + c.PlantAgilityScaleRange * agileBal);
                    float codCap = SimMath.Lerp(p.CodFloorSpeed, plantApexSpeed, plantFactor * (1f - nearRest));
                    codCap = SimMath.Lerp(codCap, target, nearRest * SmoothStep(c.CodReleaseHighRad, c.CodReleaseLowRad, absRem));
                    float codTarget = SimMath.Min(target, codCap);
                    target = SimMath.Lerp(alignTarget, codTarget, codWeight);
                    brakeBlend = SimMath.Max(SmoothStep(c.SharpCutMinAngleRad * c.CodBrakeRampLowFactor, c.SharpCutMinAngleRad * c.CodBrakeRampHighFactor, absDelta) * codWeight, plantFactor);
                    // Smooth decay of CodFloorSpeed as player settles onto new heading (no boolean reset cliff).
                    float release = nearRest * SmoothStep(c.CodFloorDecayHighRad, c.CodFloorDecayLowRad, absRem);
                    p.CodFloorSpeed *= (1f - release);
                    if (p.CodFloorSpeed < 1e-4f) { p.CodFloorSpeed = 0f; p.CodEntrySpeed = 0f; }
                }
                else
                {
                    p.CodFloorSpeed = 0f;
                    p.CodEntrySpeed = 0f;
                    target = alignTarget;
                }
                float plantFloorFrac = c.PlantExitSpeedFraction * (c.PlantAgilityScaleBase + c.PlantAgilityScaleRange * agileBal);
                target *= (1f - plantFactor * (1f - nearRest) * (1f - plantFloorFrac));
            }
            else
            {
                p.CodFloorSpeed = 0f;
                p.CodEntrySpeed = 0f;
            }

            if (target > speed)
            {
                float f = sprintSpeed > 0f ? speed / sprintSpeed : 1f;
                float acc = PeakAcceleration(a, c) * AccelerationCurve(a.AccelerationType, f, c) * StaminaAccelFactor(c, p.Stamina) * responsiveness;
                speed = SimMath.Min(target, speed + acc * dt);
            }
            else
            {
                float brakeMul = SimMath.Lerp(1f, c.SharpCutBrakeMultiplier, brakeBlend);
                float rawDecel = Deceleration(a, c) * brakeMul;
                float maxBioDecel = c.CodMaxBrakeAccel * (c.CodBioDecelBase + c.CodBioDecelAgilityScale * agileBal);
                float decel = SimMath.Min(rawDecel, maxBioDecel) * responsiveness;
                speed = SimMath.Max(target, speed - decel * dt);
            }

            SimVec3 newVel = SimMath.FromYaw(heading) * speed;
            p.Velocity = newVel;
            p.Position = new SimVec3(p.Position.X + newVel.X * dt, 0f, p.Position.Z + newVel.Z * dt);

            // Facing.
            float faceTarget = strafing ? SimMath.Yaw(faceDir) : (speed > 0.3f ? heading : (throttle > 1e-3f ? SimMath.Yaw(flatMove) : p.Facing));
            float faceDelta = SimMath.DeltaAngle(p.Facing, faceTarget);
            float maxFace = turnRate * c.FacingTurnRateMultiplier * dt;
            p.Facing = SimMath.WrapAngle(p.Facing + SimMath.Clamp(faceDelta, -maxFace, maxFace));

            // Stamina: clock-normalized 90-min intermittent metabolic load with convex late-game glycogen depletion
            // so heavy box-to-box midfield workloads organically drain below defenders & GK without slot-index hacks.
            // Normalize speed by broadcastPaceScale so effort bands (jog/high-run/recovery) stay invariant across half lengths.
            float normSpeed = broadcastPaceScale > 1e-3f ? (speed / broadcastPaceScale) : speed;
            float stamDt = dt * staminaClockScale;
            p.Sprinting = sprint && speed > sprintSpeed * c.JogFraction;
            float staminaResist = c.StaminaResistBase - c.StaminaResistRange * SimPlayerAttributes.N(a.Stamina);
            float glycogenLoad = 1f + c.GlycogenLoadScale * SimMath.Clamp01((c.GlycogenKnee - p.Stamina) / c.GlycogenKnee);
            if (p.Sprinting)
            {
                float drain = c.SprintDrainPerSecond * staminaResist * glycogenLoad;
                p.Stamina = SimMath.Clamp01(p.Stamina - drain * stamDt);
            }
            else if (normSpeed > c.HighRunSpeedThreshold)
            {
                float drain = c.HighRunDrainPerSecond * staminaResist * glycogenLoad;
                p.Stamina = SimMath.Clamp01(p.Stamina - drain * stamDt);
            }
            else if (normSpeed > c.AerobicSpeedThreshold)
            {
                float drain = c.AerobicDrainPerSecond * staminaResist;
                p.Stamina = SimMath.Clamp01(p.Stamina - drain * stamDt);
            }
            else if (a.IsGoalkeeper && normSpeed > c.GkShuffleSpeedThreshold)
            {
                // Goalkeeper positional shuffling & set-position footwork produces mild authentic 90' workload (~0.94-0.97).
                p.Stamina = SimMath.Clamp01(p.Stamina - c.GkShuffleDrainPerSecond * stamDt);
            }
            else if (normSpeed <= c.RecoverySpeedThreshold)
            {
                float recScale = normSpeed < c.StandRecoverySpeedThreshold ? c.StandRecoveryMultiplier : 1.0f;
                p.Stamina = SimMath.Clamp01(p.Stamina + c.RecoveryPerSecond * recScale * stamDt);
            }
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = SimMath.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }
    }
}
