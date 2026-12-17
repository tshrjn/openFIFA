namespace OpenFifa.Core
{
    /// <summary>Ball stepping, dribble touches, gaining possession, first touch and goalkeeper saves.</summary>
    public sealed partial class MatchSim
    {
        private void StepBall()
        {
            if (_s.Phase == SimMatchPhase.AwaitingRestart && _s.Owner >= 0 && _s.Ball.Velocity.SqrMagnitude == 0f) return;

            if (_s.KeeperHolding && _s.Owner >= 0)
            {
                StepHeldBall();
                return;
            }

            float bdt = _cfg.BallDt;
            for (int sub = 0; sub < _cfg.BallSubsteps; sub++)
            {
                bool wasInNet = _s.Ball.InNet != 0;
                SimVec3 p0 = _s.Ball.Position;
                SimVec3 v0 = _s.Ball.Velocity;
                float simTime = (_s.Tick * _cfg.BallSubsteps + sub) * bdt;
                BallStepFlags f = BallIntegrator.Step(ref _s.Ball, _cfg.Ball, _cfg.Pitch, bdt, simTime);
                if ((f & BallStepFlags.HitPost) != 0)
                    Emit(MatchEventType.PostHit, _s.LastTouchPlayer, -1, _s.LastTouchTeam, _s.Ball.Position, _s.Ball.Velocity.Magnitude);
                if ((f & BallStepFlags.HitCrossbar) != 0)
                    Emit(MatchEventType.CrossbarHit, _s.LastTouchPlayer, -1, _s.LastTouchTeam, _s.Ball.Position, _s.Ball.Velocity.Magnitude);
                if (!wasInNet && _s.Phase == SimMatchPhase.InPlay)
                {
                    // Swept body & goalkeeper checks ALWAYS run over [p0, p1] even if the ball crossed the
                    // goal line inside this substep (prevents 38 m/s tunneling past a keeper or goal-line defender).
                    bool crossedIntoNet = _s.Ball.InNet != 0;
                    SimVec3 sweepP1 = crossedIntoNet ? p0 + v0 * bdt : _s.Ball.Position;
                    SimVec3 sweepVel = crossedIntoNet ? v0 : _s.Ball.Velocity;
                    int prevTouch = _s.LastTouchPlayer;
                    CollideBallWithBodies(p0, sweepP1, sweepVel);
                    bool bodyBlocked = _s.LastTouchPlayer != prevTouch;
                    if (_s.Owner < 0 && !bodyBlocked) TrySaves(p0, sweepP1, sweepVel);
                    bool intercepted = _s.KeeperHolding || _s.LastTouchPlayer != prevTouch;
                    if (crossedIntoNet && intercepted && SimMath.Abs(_s.Ball.Position.Z) < _cfg.Pitch.HalfLength + _cfg.Ball.Radius)
                        _s.Ball.InNet = 0;
                }
                else if (_s.Phase != SimMatchPhase.InPlay && _s.Ball.InNet == 0)
                {
                    // Stadium perimeter hoarding containment during dead-ball stoppages.
                    float bxLim = _cfg.Pitch.HalfWidth + 6f;
                    float bzLim = _cfg.Pitch.HalfLength + 6f;
                    if (SimMath.Abs(_s.Ball.Position.X) > bxLim)
                    {
                        _s.Ball.Position = new SimVec3(SimMath.Sign(_s.Ball.Position.X) * bxLim, _s.Ball.Position.Y, _s.Ball.Position.Z);
                        _s.Ball.Velocity = new SimVec3(-_s.Ball.Velocity.X * 0.25f, _s.Ball.Velocity.Y * 0.5f, _s.Ball.Velocity.Z * 0.5f);
                    }
                    if (SimMath.Abs(_s.Ball.Position.Z) > bzLim)
                    {
                        _s.Ball.Position = new SimVec3(_s.Ball.Position.X, _s.Ball.Position.Y, SimMath.Sign(_s.Ball.Position.Z) * bzLim);
                        _s.Ball.Velocity = new SimVec3(_s.Ball.Velocity.X * 0.5f, _s.Ball.Velocity.Y * 0.5f, -_s.Ball.Velocity.Z * 0.25f);
                    }
                }
                if (_s.Ball.InNet != 0 || _s.KeeperHolding) break;
            }
        }

        /// <summary>
        /// The keeper has the ball in his hands. A ball caught at full stretch is gathered from the catch point to the
        /// hold point at <see cref="SimActionConfig.GkGatherSpeed"/> (plus the keeper's own speed), never teleported.
        /// </summary>
        private void StepHeldBall()
        {
            SimPlayer k = _s.Players[_s.Owner];
            float dt = _cfg.Dt;
            SimVec3 hold = new SimVec3(k.Position.X, 1.0f, k.Position.Z) + k.FacingDir * 0.3f;
            SimVec3 from = _s.Ball.Position;
            SimVec3 to = hold - from;
            float dist = to.Magnitude;
            float maxStep = (_cfg.Actions.GkGatherSpeed + k.Speed) * dt;
            SimVec3 pos = dist <= maxStep ? hold : from + to * (maxStep / dist);
            _s.Ball.Position = pos;
            _s.Ball.Velocity = dist <= maxStep ? k.Velocity : (pos - from) / dt;
            _s.Ball.ClearKnuckle();
            _s.Ball.Spin = SimVec3.Zero;
            _s.Ball.Grounded = false;
            if (!InOwnPenaltyArea(k.Team, k.Position))
            {
                // Carried out of the box: the keeper must drop the ball to his feet.
                _s.KeeperHolding = false;
                _s.Ball.Position = new SimVec3(_s.Ball.Position.X, _cfg.Ball.Radius, _s.Ball.Position.Z);
                _s.Ball.Velocity = k.Velocity.Flat;
                _s.Ball.Grounded = true;
                return;
            }

            // Law 12 anti-deadlock guard: if the keeper holds the ball past GkMaxHoldSeconds, force a clean punt/pass out.
            int maxHoldTicks = _cfg.SecondsToTicks(_cfg.Actions.GkMaxHoldSeconds);
            if (_s.Tick - _s.KeeperHoldStartTick >= maxHoldTicks && _s.Players[_s.Owner].IsFree)
            {
                int gkId = _s.Owner;
                int sign = AttackSign(k.Team);
                SimVec3 aim = new SimVec3(_s.Rng.Range(-0.25f, 0.25f), 0f, sign).Normalized;
                BeginWindUp(ref _s.Players[gkId], IntentAction.Lob, 0.65f, aim, -1, _cfg.Actions.LobWindup);
            }
        }

        private bool InOwnPenaltyArea(SimTeam team, SimVec3 pos)
        {
            float depthCoord = -AttackCoord(team, pos); // distance toward own goal from halfway
            return SimMath.Abs(pos.X) <= _cfg.Pitch.PenaltyAreaWidth * 0.5f
                   && depthCoord >= _cfg.Pitch.HalfLength - _cfg.Pitch.PenaltyAreaDepth
                   && depthCoord <= _cfg.Pitch.HalfLength + 0.5f;
        }

        /// <summary>
        /// Keepers get one save attempt per kick, resolved via continuous swept segment-vs-keeper-plane intersection
        /// over [p0, p1] so even a 38 m/s thunderbolt can never tunnel past a goal-line keeper. Enforces
        /// biomechanical reaction latency + time-gated dive reach and differentiates three physical glove outcomes:
        /// Clean Catch (1), Outward Glove-Plane Strong Parry (0), and Bar/Post-Clearing Fingertip Tip (2).
        /// </summary>
        private void TrySaves(SimVec3 p0, SimVec3 p1, SimVec3 vRef)
        {
            float bdt = _cfg.BallDt;
            var ac = _cfg.Actions;
            for (int t = 0; t < 2; t++)
            {
                SimTeam team = t == 0 ? SimTeam.Home : SimTeam.Away;
                int serial = t == 0 ? _s.HomeSaveSerial : _s.AwaySaveSerial;
                if (serial == _s.KickSerial || _s.LastTouchTeam == team) continue;
                int gk = KeeperId(team);
                ref SimPlayer k = ref _s.Players[gk];
                if (k.SentOff || k.ActionState == SimPlayerActionState.Grounded) continue;
                SimPlayerAttributes ka = AttributesOf(gk);
                if (!ka.IsGoalkeeper || !InOwnPenaltyArea(team, k.Position)) continue;

                // Evaluate heading-at-goal using the pre-net start point p0 & vRef so a 38 m/s ball crossing
                // the goal line inside the substep is still intercepted at the keeper's plane!
                var probe = new SimBall { Position = p0, Velocity = vRef };
                if (!HeadingAtGoal(team, probe)) continue;

                // Continuous swept intersection across the keeper's plane along [p0, p1] (zero 38 m/s tunneling).
                SimVec3 flatV = vRef.Flat;
                float flatSpeed = flatV.Magnitude;
                if (flatSpeed < 1e-3f) continue;
                SimVec3 dir = flatV / flatSpeed;
                SimVec3 rel0 = (k.Position - p0).Flat;
                SimVec3 rel1 = (k.Position - p1).Flat;
                float along0 = SimVec3.Dot(rel0, dir);
                float along1 = SimVec3.Dot(rel1, dir);
                float lookAhead = 0.35f * flatSpeed * bdt;
                bool crossedDuringStep = along0 >= -0.05f && along1 <= lookAhead;
                bool closeNow = along1 <= lookAhead && along1 >= -0.5f;
                if (!crossedDuringStep && !closeNow) continue;

                SimVec3 ca;
                if (crossedDuringStep && along0 > along1 + 1e-5f)
                {
                    float frac = SimMath.Clamp01(along0 / (along0 - along1));
                    ca = p0 + (p1 - p0) * frac;
                }
                else
                {
                    float tCa = SimMath.Max(0f, along1) / flatSpeed;
                    ca = p1 + vRef * tCa + new SimVec3(0f, -0.5f * _cfg.Ball.Gravity * tCa * tCa, 0f);
                }

                // This is the keeper's one chance at this kick, whether or not it is in reach.
                if (t == 0) _s.HomeSaveSerial = _s.KickSerial; else _s.AwaySaveSerial = _s.KickSerial;
                float divingN = SimPlayerAttributes.N(ka.GkDiving);
                float reflexesN = SimPlayerAttributes.N(ka.GkReflexes);
                float handlingN = SimPlayerAttributes.N(ka.GkHandling);
                float maxReach = ac.GkStandingReach + ac.GkDiveReachRange * divingN;
                float diveSpeed = ac.GkDiveSpeedBase + ac.GkDiveSpeedSkillRange * divingN;
                float diveAccel = ac.GkDiveAccelerationBase + ac.GkDiveAccelerationSkillRange * divingN;
                float reach = maxReach;
                float lowBallDepth = SimMath.Max(0f, ac.GkLowDiveThresholdHeight - ca.Y);
                if (_s.LastKickTick >= 0)
                {
                    // True elapsed flight time from kick tick (fallback to kinematic time only on same-tick contact).
                    float tFlight = _s.Tick > _s.LastKickTick
                        ? (_s.Tick - _s.LastKickTick) * _cfg.Dt
                        : SimMath.FlatDistance(_s.LastKickPosition, ca) / SimMath.Max(1f, vRef.Magnitude);
                    // Getting down to low corner shots costs extra drop/dive time just like stretching to top corners.
                    float tLowPenalty = lowBallDepth > 0f
                        ? ac.GkLowDiveTimePenalty * (lowBallDepth / SimMath.Max(0.1f, ac.GkLowDiveThresholdHeight))
                        : 0f;
                    float tReact = ac.GkReactionTimeBase - ac.GkReactionTimeSkillReduction * reflexesN + tLowPenalty;
                    float tMove = SimMath.Max(0f, tFlight - tReact);
                    // Two-phase goalkeeper kinematics: explosive leg push-off dive (finite accel up to diveSpeed)
                    // plus pre-dive lateral shuffle steps when tMove exceeds dive duration (eliminates flat reach plateau on slow shots!).
                    float tAccel = diveSpeed / SimMath.Max(1f, diveAccel);
                    float tDiveEff = SimMath.Min(tMove, ac.GkDivePhaseDuration);
                    float diveTravel = tDiveEff <= tAccel
                        ? (0.5f * diveAccel * tDiveEff * tDiveEff)
                        : (0.5f * diveAccel * tAccel * tAccel + diveSpeed * (tDiveEff - tAccel));
                    float shuffleSpeed = ac.GkPreDiveShuffleSpeedBase + ac.GkPreDiveShuffleSpeedSkillRange * divingN;
                    float tShuffle = SimMath.Max(0f, tMove - ac.GkDivePhaseDuration);
                    float shuffleTravel = SimMath.Min(ac.GkMaxPreDiveShuffleDist, shuffleSpeed * tShuffle);
                    reach = SimMath.Min(maxReach + shuffleTravel, ac.GkStandingReach + diveTravel + shuffleTravel);
                }

                // 2D Euclidean shoulder-to-ball dive-arc reach with symmetric low-ball dive-down vertical penalty.
                SimVec3 relCa = (k.Position - ca).Flat;
                float latDist = SimMath.Abs(dir.X * relCa.Z - dir.Z * relCa.X);
                float vertOver = SimMath.Max(0f, ca.Y - ac.GkShoulderHeight);
                float vertUnder = lowBallDepth * ac.GkLowDiveVerticalPenalty;
                float vertEff = vertOver + vertUnder;
                float arcDist = SimMath.Sqrt(latDist * latDist + vertEff * vertEff);
                if (ca.Y > ac.GkMaxReachHeight || arcDist > reach) continue;

                float speed = vRef.Magnitude;
                float stretchRatio = SimMath.Clamp01(arcDist / SimMath.Max(0.1f, reach));
                // Monotonic kinematic reach-timing margin with small stochastic skill noise (+/- GkSaveSkillNoise).
                float noise = (_s.Rng.NextFloat() - 0.5f) * 2f * ac.GkSaveSkillNoise;
                float reachMargin = (1f - stretchRatio)
                    + ac.GkReachReflexBonus * reflexesN
                    - SimMath.Max(0f, speed - ac.GkReachSpeedPenaltyStart) * ac.GkReachSpeedPenaltySlope
                    + noise;
                if (arcDist <= ac.GkStandingReach) reachMargin += ac.GkReachStandingBonus;
                if (reachMargin < ac.GkReachMinMargin)
                {
                    // Beaten: keeper's glove arrives after the ball passes his plane.
                    k.ControlBlockedUntilTick = _s.Tick + _cfg.SecondsToTicks(ac.GkBeatenCooldownSeconds);
                    continue;
                }

                // Mild stamina drain on genuine horizontal full-stretch dives so keepers show authentic 90' workload.
                if (latDist > ac.GkStandingReach)
                    k.Stamina = SimMath.Clamp01(k.Stamina - _cfg.Kinematics.GkDiveStaminaCost);

                int shooter = _s.ShotLive ? _s.Shooter : _s.LastTouchPlayer;
                // Continuous smooth probability curve for Catch vs Strong Parry vs Fingertip Tip (zero hard step).
                // Central chest-height shots backed by the keeper's torso permit clean catches up to ~30 m/s for elite Handling!
                float mBallKg = SimMath.Max(1e-4f, _cfg.Ball.Mass);
                bool bodyBackedCentral = latDist <= ac.GkCentralCatchHalfWidth
                    && ca.Y >= ac.GkCentralCatchMinHeight && ca.Y <= ac.GkCentralCatchMaxHeight;
                float catchSpeedCap = ac.GkHandlingCatchSpeedMax + (bodyBackedCentral ? ac.GkCentralCatchSpeedBonus * handlingN : 0f);
                float gripImpulseCap = mBallKg * catchSpeedCap
                    * (ac.GkGripHandlingBase + ac.GkGripHandlingSkill * handlingN)
                    * (1f - ac.GkGripStretchDrop * stretchRatio);
                float ballMomentum = mBallKg * speed;
                float pMomentum = SimMath.Clamp01(0.5f + (gripImpulseCap - ballMomentum) / SimMath.Max(1e-3f, ac.GkCatchProbTransitionBand * gripImpulseCap));
                float pStretch = SimMath.Clamp01((ac.GkCatchMaxStretch - stretchRatio) / SimMath.Max(0.05f, ac.GkCatchStretchFadeWidth));
                float catchProb = pMomentum * pStretch;
                bool caught = catchProb > 0f && (catchProb >= 1f || _s.Rng.NextFloat() < catchProb);
                bool fingertipTip = !caught && stretchRatio >= ac.GkFingertipStretchThreshold;
                GkSaveKind saveKind = caught ? GkSaveKind.Catch : (fingertipTip ? GkSaveKind.FingertipTip : GkSaveKind.StrongParry);

                Emit(MatchEventType.Save, gk, shooter, team, ca, speed, stretchRatio, (int)saveKind);
                _s.PassLive = false;
                _s.LastTouchPlayer = gk;
                _s.LastTouchTeam = team;
                _s.Ball.Position = new SimVec3(ca.X, SimMath.Max(ca.Y, _cfg.Ball.Radius), ca.Z);
                _s.Ball.ClearKnuckle();
                int goalSign = -AttackSign(team);
                float side = ca.X >= k.Position.X ? 1f : -1f;
                if (SimMath.Abs(ca.X - k.Position.X) < 0.05f) side = ca.X >= 0f ? 1f : -1f;

                if (saveKind == GkSaveKind.Catch)
                {
                    _s.ShotLive = false;
                    _s.PenaltyKicker = -1;
                    _s.IndirectRestartLive = false;
                    _s.Ball.Velocity = SimVec3.Zero;
                    _s.Ball.Spin = SimVec3.Zero;
                    SetOwner(gk);
                    _s.KeeperHolding = true;
                    _s.KeeperHoldStartTick = _s.Tick;
                    _s.Ball.Grounded = false;
                }
                else
                {
                    // Pure data-driven rigid-body latex-glove plane contact impulse (zero inline constants!):
                    // Hand velocity vHand + dive-angled palmNormal + GkGloveRestitution + GkGloveFriction derive vOut & spin.
                    NoteTouch(gk);
                    bool isTip = saveKind == GkSaveKind.FingertipTip;
                    bool overBar = ca.Y >= _cfg.Pitch.GoalHeight * ac.GkHighShotBarFraction;
                    SimVec3 vHand = new SimVec3(
                        side * diveSpeed * stretchRatio * ac.GkHandLateralSpeedFactor,
                        isTip && overBar
                            ? ac.GkHandTipOverBarVy
                            : (ca.Y > ac.GkShoulderHeight ? ac.GkHandHighDiveVy * stretchRatio : ac.GkHandLowDiveVy),
                        -goalSign * (isTip ? ac.GkHandTipForwardVz : ac.GkHandParryForwardVz));

                    SimVec3 shoulderPos = new SimVec3(k.Position.X, ac.GkShoulderHeight, k.Position.Z);
                    SimVec3 handReachDir = (ca - shoulderPos);
                    SimVec3 geoDir = handReachDir.SqrMagnitude > 1e-4f ? handReachDir.Normalized : new SimVec3(side, 0.2f, -goalSign).Normalized;
                    SimVec3 palmNormal;
                    if (isTip)
                    {
                        SimVec3 baseTip = overBar
                            ? new SimVec3(side * ac.GkTipOverBarNormalX, ac.GkTipOverBarNormalY, -goalSign * ac.GkTipOverBarNormalZ)
                            : new SimVec3(side * ac.GkTipWideNormalX, ac.GkTipWideNormalY, -goalSign * ac.GkTipWideNormalZ);
                        palmNormal = (baseTip + geoDir * 0.35f).Normalized;
                    }
                    else
                    {
                        float outRad = (ac.GkParryOutwardAngleDeg * ac.GkParryOutwardNormalScale) * SimMath.Deg2Rad;
                        float sinOut = SimMath.SinDeterministic(outRad);
                        float cosOut = SimMath.CosDeterministic(outRad);
                        float highFloor = _cfg.Pitch.GoalHeight * ac.GkHighShotBarFraction;
                        float highBias = SimMath.Clamp01((ca.Y - highFloor) / SimMath.Max(0.1f, _cfg.Pitch.GoalHeight - highFloor));
                        SimVec3 baseParry = new SimVec3(side * sinOut, ac.GkParryNormalLiftBase + ac.GkParryNormalLiftHigh * highBias, -goalSign * cosOut);
                        palmNormal = (baseParry + geoDir * 0.25f).Normalized;
                    }

                    SimVec3 vRel = vRef - vHand;
                    float vn = SimVec3.Dot(vRel, palmNormal);
                    SimVec3 vOut = vRef;
                    SimVec3 spinOut = _s.Ball.Spin;
                    if (vn < 0f)
                    {
                        float mBall = _cfg.Ball.Mass;
                        float rBall = _cfg.Ball.Radius;
                        float eGlove = isTip ? ac.GkGloveRestitution * ac.GkTipRestitutionScale : ac.GkGloveRestitution;
                        float jn = mBall * (1f + eGlove) * (-vn);
                        vOut = vRef + palmNormal * (jn / mBall);
                        SimVec3 contactArm = palmNormal * -rBall;
                        SimVec3 surfV = vRel + SimVec3.Cross(spinOut, contactArm);
                        SimVec3 tang = surfV - palmNormal * SimVec3.Dot(surfV, palmNormal);
                        float tangSpd = tang.Magnitude;
                        if (tangSpd > 1e-4f)
                        {
                            float jToZero = tangSpd * mBall / (1f + mBall * rBall * rBall / _cfg.Ball.MomentOfInertia);
                            float jt = SimMath.Min(ac.GkGloveFriction * jn, jToZero);
                            BallIntegrator.ApplyContactImpulse(ref vOut, ref spinOut, (tang / tangSpd) * -jt, contactArm, _cfg.Ball);
                        }
                    }

                    _s.Ball.Velocity = SimVec3.ClampMagnitude(vOut, _cfg.Ball.MaxSpeed);
                    _s.Ball.Spin = SimVec3.ClampMagnitude(spinOut, _cfg.Ball.MaxSpin);
                    _s.Ball.Grounded = false;
                    k.ControlBlockedUntilTick = _s.Tick + _cfg.SecondsToTicks(ac.GkParryCooldownSeconds);
                    _s.KickSerial++;
                    if (t == 0) _s.HomeSaveSerial = _s.KickSerial; else _s.AwaySaveSerial = _s.KickSerial;
                }

                return;
            }
        }

        // ---- Read-only queries for presentation-side prediction (animation timing). They mirror the save and pickup
        // rules above exactly, so a predicted contact lands on the tick the sim resolves it. ----

        /// <summary>The keeper still has a save attempt to come for the current kick (resolved at closest approach).</summary>
        public bool IsSavePending(int keeperId) => keeperId >= 0 && keeperId < MatchSimState.PlayerCount && SavePending(keeperId);

        /// <summary>Whether <paramref name="b"/> is moving toward <paramref name="team"/>'s goal at 3 m/s or more, roughly on target.</summary>
        public bool IsBallHeadingAtGoal(SimTeam team, SimBall b) => HeadingAtGoal(team, b);

        /// <summary>Whether <paramref name="pos"/> is inside <paramref name="team"/>'s own penalty area (keeper hands allowed).</summary>
        public bool IsInOwnPenaltyArea(SimTeam team, SimVec3 pos) => InOwnPenaltyArea(team, pos);

        /// <summary>The ball is moving toward <paramref name="team"/>'s goal at 3 m/s or more, roughly on target (including Magnus lateral curl).</summary>
        private bool HeadingAtGoal(SimTeam team, SimBall b)
        {
            var ac = _cfg.Actions;
            int goalSign = -AttackSign(team);
            if (b.Velocity.Z * goalSign < ac.HeadingAtGoalMinSpeedZ) return false;
            float tLine = (goalSign * _cfg.Pitch.HalfLength - b.Position.Z) / b.Velocity.Z;
            if (tLine < 0f) return false;
            // Include 2nd-order Magnus lateral bend so finesse curlers starting outside the post and bending in are caught!
            SimVec3 magnus = SimVec3.Cross(b.Spin, b.Velocity) * (_cfg.Ball.MagnusCoefficient / SimMath.Max(ac.HeadingAtGoalMinMass, _cfg.Ball.Mass));
            float tClamped = SimMath.Min(tLine, ac.HeadingAtGoalMaxMagnusTime);
            float xAtLine = b.Position.X + b.Velocity.X * tLine + 0.5f * magnus.X * tClamped * tClamped;
            return SimMath.Abs(xAtLine) <= _cfg.Pitch.GoalWidth * 0.5f + _cfg.Ball.Radius + ac.HeadingAtGoalPostMargin;
        }

        /// <summary>The keeper still has a save attempt to come for the current kick (resolved at closest approach).</summary>
        private bool SavePending(int id)
        {
            SimTeam team = TeamOf(id);
            if (id != KeeperId(team) || _s.LastTouchTeam == team) return false;
            int serial = team == SimTeam.Home ? _s.HomeSaveSerial : _s.AwaySaveSerial;
            return serial != _s.KickSerial && HeadingAtGoal(team, _s.Ball);
        }

        /// <summary>
        /// Ball vs body capsules for players who cannot control the ball right now (blocked after a kick or a beaten
        /// save, on the ground, sliding) or when it is above their control height (head up to
        /// <see cref="SimActionConfig.PlayerHeadHeight"/>). Players who can control it are left to
        /// <see cref="UpdatePossession"/> (first touch). Keepers' hands are the save and pickup logic, which reach
        /// higher (<see cref="SimActionConfig.GkMaxReachHeight"/>). Swept over the substep, earliest contact wins.
        /// </summary>
        private void CollideBallWithBodies(SimVec3 p0, SimVec3 p1, SimVec3 vRef)
        {
            var ac = _cfg.Actions;
            float r = _cfg.Ball.Radius;
            float br = ac.PlayerBodyRadius;
            float best = 2f;
            int hitId = -1;
            SimVec3 hitA = SimVec3.Zero, hitB = SimVec3.Zero;
            float hitRadius = 0f;
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                ref SimPlayer pl = ref _s.Players[i];
                if (pl.SentOff || i == _s.Owner) continue;
                bool blocked = _s.Tick < pl.ControlBlockedUntilTick;
                // The ball leaving the kicker's foot does not hit the kicker.
                if (blocked && i == _s.LastTouchPlayer) continue;
                // Coarse reject: the capsule's flat reach.
                float fx = pl.Position.X - p1.X, fz = pl.Position.Z - p1.Z;
                if (fx * fx + fz * fz > 9f) continue;

                bool down = pl.ActionState == SimPlayerActionState.Grounded || pl.ActionState == SimPlayerActionState.Sliding;
                SimVec3 a, b;
                float rad;
                if (down)
                {
                    // Lying or sliding: a low capsule along the facing.
                    SimVec3 fwd = pl.FacingDir * 0.7f;
                    a = new SimVec3(pl.Position.X, 0.18f, pl.Position.Z) - fwd;
                    b = new SimVec3(pl.Position.X, 0.18f, pl.Position.Z) + fwd;
                    rad = 0.18f + r;
                }
                else
                {
                    bool keeperHands = AttributesOf(i).IsGoalkeeper && InOwnPenaltyArea(pl.Team, pl.Position);
                    // A goalkeeper with a pending save attempt handles the shot via TrySaves (hands/gloves), never as a passive outfield body block.
                    if (keeperHands && SavePending(i)) continue;
                    float controlTop = keeperHands ? ac.GkMaxReachHeight : ac.ControlMaxHeight;
                    // High-speed airborne shots (>= HighSpeedBodyBlockMinSpeed) hitting a defender's body cannot be calmly trapped;
                    // resolve them as swept body blocks so 38 m/s shots never tunnel through a goal-line defender!
                    bool canControl = !blocked && p1.Y <= controlTop && !(p1.Y > r + 0.15f && vRef.Magnitude >= ac.HighSpeedBodyBlockMinSpeed);
                    if (canControl) continue;
                    a = new SimVec3(pl.Position.X, br, pl.Position.Z);
                    b = new SimVec3(pl.Position.X, SimMath.Max(br, ac.PlayerHeadHeight - br), pl.Position.Z);
                    rad = br + r;
                }

                if (!SimGeometry.SweepSphereCapsule(p0, p1, a, b, rad, out float h) || h >= best) continue;
                // Only an approaching ball bounces (relative to the player's motion).
                SimVec3 pc = p0 + (p1 - p0) * h;
                SimVec3 n = pc - SimGeometry.ClosestOnSegment(pc, a, b);
                if (SimVec3.Dot(vRef - pl.Velocity, n) >= 0f) continue;
                best = h;
                hitId = i;
                hitA = a;
                hitB = b;
                hitRadius = rad;
            }

            if (hitId < 0) return;
            ref SimPlayer hp = ref _s.Players[hitId];
            SimVec3 contact = best > 0f ? p0 + (p1 - p0) * best : p1;
            SimVec3 q = SimGeometry.ClosestOnSegment(contact, hitA, hitB);
            SimVec3 d = contact - q;
            float dist = d.Magnitude;
            SimVec3 nrm = dist > 1e-6f ? d / dist : -vRef.Normalized;
            if (nrm.SqrMagnitude < 0.5f) nrm = SimVec3.Up;
            SimVec3 vRel = vRef - hp.Velocity;
            float vn = SimVec3.Dot(vRel, nrm);
            SimVec3 vOut = vRef - nrm * ((1f + ac.BodyRestitution) * vn);
            // Glancing shot block near the defending goal deflects wide past the post/byline (creating authentic corners).
            if (_s.ShotLive && hp.Team != _s.LastTouchTeam && InOwnPenaltyArea(hp.Team, hp.Position))
            {
                int defGoalSign = -AttackSign(hp.Team);
                if (vRef.Z * defGoalSign > 22f && SimMath.Abs(nrm.X) > 0.55f)
                {
                    float glanceSide = contact.X >= hp.Position.X ? 1f : -1f;
                    vOut = new SimVec3(
                        vRef.X * 0.45f + glanceSide * (3.5f + 2.5f * _s.Rng.NextFloat()),
                        SimMath.Max(1.4f, vRef.Y + 1.4f),
                        vRef.Z * 0.28f);
                }
            }
            SimVec3 spinOut = _s.Ball.Spin;
            SimVec3 contactArm = nrm * -r;
            SimVec3 contactSurfV = vRel + SimVec3.Cross(spinOut, contactArm);
            SimVec3 tang = contactSurfV - nrm * SimVec3.Dot(contactSurfV, nrm);
            float tangSpeed = tang.Magnitude;
            if (tangSpeed > 1e-4f)
            {
                float m = SimMath.Max(1e-4f, _cfg.Ball.Mass);
                float jn = SimMath.Max(0f, m * (1f + ac.BodyRestitution) * (-vn));
                float jToZero = tangSpeed * m / (1f + m * r * r / SimMath.Max(1e-6f, _cfg.Ball.MomentOfInertia));
                float mu = SimMath.Clamp(ac.BodyDeflectionSpinTransfer, 0.2f, 0.9f);
                float jt = SimMath.Min(mu * jn, jToZero);
                SimVec3 jTangential = (tang / tangSpeed) * -jt;
                BallIntegrator.ApplyContactImpulse(ref vOut, ref spinOut, jTangential, contactArm, _cfg.Ball);
            }

            SimVec3 pos = q + nrm * hitRadius;
            _s.Ball.Position = new SimVec3(pos.X, SimMath.Max(pos.Y, r), pos.Z);
            _s.Ball.Velocity = SimVec3.ClampMagnitude(vOut, _cfg.Ball.MaxSpeed);
            _s.Ball.ClearKnuckle();
            _s.Ball.Spin = SimVec3.ClampMagnitude(spinOut, _cfg.Ball.MaxSpin);
            _s.Ball.Grounded = _s.Ball.Position.Y <= r + 1e-3f && _s.Ball.Velocity.Y <= 0.01f;

            int previous = _s.LastTouchPlayer;
            SimTeam previousTeam = _s.LastTouchTeam;
            SimTeam team = hp.Team;
            if (_s.ShotLive && _s.Shooter >= 0 && TeamOf(_s.Shooter) == team) _s.Shooter = hitId;
            if (_s.PassLive && _s.PassTeam != team)
            {
                // Deflected by an opponent: whoever gets it next did not receive a pass (no completion, no assist).
                _s.PassLive = false;
                _s.AssistCandidate = -1;
            }

            _s.LastTouchPlayer = hitId;
            _s.LastTouchTeam = team;
            NoteTouch(hitId);
            Emit(MatchEventType.Deflection, hitId, previous, team, _s.Ball.Position, vOut.Magnitude);

            if (team == previousTeam && _s.Phase == SimMatchPhase.InPlay)
            {
                // Touched by a team-mate (Law 11): a player in an offside position who touches it is penalised;
                // otherwise offside is judged afresh from this touch, as if he had played a new pass.
                if ((_s.OffsideMask & (1 << hitId)) != 0) CallOffside(hitId);
                else EvaluateOffside(hitId, RestartType.None);
            }
        }

        private void UpdateDribble()
        {
            int id = _s.Owner;
            if (id < 0 || _s.KeeperHolding) return;
            ref SimPlayer p = ref _s.Players[id];
            var ac = _cfg.Actions;
            float d = SimMath.FlatDistance(p.Position, _s.Ball.Position);
            if (d > ac.LooseRadius || p.SentOff)
            {
                _s.Owner = -1;
                return;
            }

            if (!p.IsFree && p.ActionState != SimPlayerActionState.Recovery) return;
            // Wait for a dropping or bobbling ball to come (nearly) down: the touch puts it on the turf, so meeting it
            // higher would snap it down visibly.
            if (!DribbleBallLowEnough(_s.Ball.Position.Y)) return;

            SimVec3 dir = p.Speed > 0.5f ? p.Velocity.Flat.Normalized : p.FacingDir;
            if (p.AgileStrafing && p.MoveIntent.Flat.SqrMagnitude > 0.04f)
                dir = p.MoveIntent.Flat.Normalized;
            float dirYaw = SimMath.Yaw(dir);
            bool due = _s.Tick >= p.NextTouchTick;
            bool sharpTurn = SimMath.Abs(SimMath.DeltaAngle(p.LastTouchYaw, dirYaw)) > ac.RetouchTurnDeg * SimMath.Deg2Rad
                             && _s.Tick >= p.LastTouchTick + _cfg.SecondsToTicks(ac.MinTouchInterval);
            if (!due && !sharpTurn) return;
            if (d > ac.ControlRadius * DribbleCatchUpFactor) return; // must catch up with the ball first

            SimPlayerAttributes a = AttributesOf(id);
            float drib = SimPlayerAttributes.N(a.Dribbling);
            bool sprint = p.Sprinting && !p.ControlledSprinting && !p.AgileStrafing;
            float interval;
            float lead;
            if (p.ControlledSprinting)
            {
                interval = ac.ControlledSprintTouchInterval;
                lead = ac.ControlledSprintTouchLead;
            }
            else if (p.AgileStrafing)
            {
                interval = ac.AgileStrafeTouchInterval;
                lead = ac.AgileStrafeTouchLead;
            }
            else
            {
                interval = SimMath.Lerp(ac.TouchIntervalSlow, ac.TouchIntervalFast, drib) * (sprint ? ac.SprintTouchIntervalFactor : 1f);
                float baseLead = ac.CloseTouchLead + 0.22f * (1f - SimPlayerAttributes.N(a.BallControl));
                if (sprint)
                {
                    // Smooth speed-proportional touch lead across jog -> controlled sprint -> full sprint (no sudden teleport step).
                    float speedFrac = SimMath.Clamp01((p.Speed - 3.2f) / 4.8f);
                    float fullSprintLead = ac.SprintTouchLead + ac.SprintTouchLeadLowSkill * (1f - drib);
                    lead = SimMath.Lerp(baseLead + 0.12f, fullSprintLead, speedFrac);
                }
                else
                {
                    lead = baseLead;
                }
            }

            if (p.Shielding)
            {
                int opp = NearestOpponent(id);
                if (opp >= 0)
                {
                    SimVec3 away = (p.Position - _s.Players[opp].Position).Flat.Normalized;
                    if (away.SqrMagnitude > 0.5f) dir = away;
                }

                lead = 0.4f;
            }

            SimVec3 target = p.Position + p.Velocity.Flat * interval + dir * lead;
            // Touchline spatial awareness: a carrier dribbling along the flank keeps routine touches inside the white line.
            float touchLimit = _cfg.Pitch.HalfWidth - 2.75f;
            if (SimMath.Abs(target.X) > touchLimit && SimMath.Abs(p.Position.X) <= _cfg.Pitch.HalfWidth - 0.15f)
                target = new SimVec3(SimMath.Clamp(target.X, -touchLimit, touchLimit), 0f, target.Z);
            SimVec3 disp = (target - _s.Ball.Position).Flat;
            // Average roll speed over the interval sets the speed-proportional (wet/heavy turf) part of the decel.
            float decel = _cfg.Ball.RollingResistance * _cfg.Ball.Gravity
                          + _cfg.Ball.RollingDragPerSpeed * (disp.Magnitude / interval);
            SimVec3 v = disp / interval + disp.Normalized * (0.5f * decel * interval);
            // Attachment cap: the ball can never be pushed faster than the player can follow (no magnet dribbling).
            v = SimVec3.ClampMagnitude(v, p.Speed + ac.MaxTouchSpeedOverPlayer);

            float errSigma = (1f - drib) * 0.08f * (sprint ? 2f : (p.ControlledSprinting || p.AgileStrafing ? 0.6f : 1f));
            float err = _s.Rng.NextGaussian() * errSigma;
            v = SimMath.RotateY(v, err);

            _s.Ball.Position = new SimVec3(_s.Ball.Position.X, _cfg.Ball.Radius, _s.Ball.Position.Z);
            _s.Ball.Velocity = v;
            _s.Ball.Spin = BallIntegrator.RollingSpin(v, _cfg.Ball.Radius, 0f);
            _s.Ball.Grounded = true;
            _s.Ball.ClearKnuckle();
            _s.LastTouchPlayer = id;
            _s.LastTouchTeam = p.Team;
            p.NextTouchTick = _s.Tick + SimMath.Clamp(_cfg.SecondsToTicks(interval), 1, 10000);
            p.LastTouchYaw = dirYaw;
            p.LastTouchTick = _s.Tick;
            float quality = SimMath.Clamp01(1f - SimMath.Abs(err) * 6f - (sprint ? 0.25f * (1f - drib) : 0f));
            Emit(MatchEventType.DribbleTouch, id, -1, p.Team, _s.Ball.Position, v.Magnitude, quality);
        }

        /// <summary>
        /// Resolves a soft-body first-touch trap as a normal + tangential impulse on an anatomical body-part plane
        /// (chest normal tilted back at <see cref="SimActionConfig.ChestTrapPlaneTiltDeg"/> with
        /// <see cref="SimActionConfig.ChestTrapRestitution"/>, thigh normal at
        /// <see cref="SimActionConfig.ThighTrapPlaneTiltDeg"/>, foot cushion at
        /// <see cref="SimActionConfig.FootTrapPlaneTiltDeg"/>), conserving incoming directional momentum and applying
        /// composure-scaled soft-body give relative to the receiving player's velocity.
        /// </summary>
        private void ApplyFirstTouchHeight(SimVec3 flatV, SimVec3 playerVel, float err, float trapSkill = 0.7f, SimVec3 bodyFacing = default)
        {
            var ac = _cfg.Actions;
            float r = _cfg.Ball.Radius;
            SimVec3 pos = _s.Ball.Position;
            _s.Ball.ClearKnuckle();
            bool aerial = pos.Y > r + 0.05f;
            float pop = aerial
                ? err * ac.FirstTouchPopPerError
                : SimMath.Max(0f, err - ac.FirstTouchGroundPopThreshold) * ac.FirstTouchPopPerError;
            if (!aerial && pop <= 0f)
            {
                _s.Ball.Position = new SimVec3(pos.X, r, pos.Z);
                _s.Ball.Velocity = flatV;
                _s.Ball.Spin = BallIntegrator.RollingSpin(flatV, r, 0f);
                _s.Ball.Grounded = true;
                return;
            }

            // Anatomical body-part plane normal + composure-scaled soft-body give (eEff = eTrap * (1 - give * skill)).
            bool isChest = pos.Y >= ac.ChestTrapHeightMin;
            bool isThigh = !isChest && pos.Y >= ac.ThighTrapHeightMin;
            float eTrap = isChest ? ac.ChestTrapRestitution : (isThigh ? ac.ThighTrapRestitution : ac.FootTrapRestitution);
            float tiltDeg = isChest ? ac.ChestTrapPlaneTiltDeg : (isThigh ? ac.ThighTrapPlaneTiltDeg : ac.FootTrapPlaneTiltDeg);
            float give = 1f - ac.TrapComposureGiveFactor * SimMath.Clamp01(trapSkill);
            float eEff = eTrap * give;

            SimVec3 face = bodyFacing.Flat.SqrMagnitude > 0.25f ? bodyFacing.Flat.Normalized
                : (flatV.Flat.SqrMagnitude > 0.04f ? flatV.Flat.Normalized : new SimVec3(0f, 0f, 1f));
            float tiltRad = tiltDeg * SimMath.Deg2Rad;
            // Body-part plane normal points upward-and-forward (chest tilts back gently to drop ball down; thigh tilts steeper up-forward).
            SimVec3 planeNormal = new SimVec3(
                face.X * SimMath.CosDeterministic(tiltRad),
                SimMath.SinDeterministic(tiltRad),
                face.Z * SimMath.CosDeterministic(tiltRad)).Normalized;

            SimVec3 vIn = _s.Ball.Velocity;
            float vn = SimVec3.Dot(vIn, planeNormal);
            SimVec3 vOutNormal = vn < 0f ? planeNormal * (-eEff * vn) : SimVec3.Zero;
            SimVec3 vInTang = vIn - planeNormal * vn;
            float tangRetain = ac.TrapTangentialRetentionBase * give;
            SimVec3 vImpulse = vOutNormal + vInTang * tangRetain;

            // Combine vertical component from body-plane impulse + cushion drop + heavy-touch pop.
            float vy = isChest
                ? (vImpulse.Y - ac.FirstTouchCushionDropSpeed + pop * (1f - eTrap))
                : (isThigh
                    ? (vImpulse.Y + pop)
                    : (aerial ? (vImpulse.Y - ac.FirstTouchCushionDropSpeed * 0.5f + pop) : pop));

            SimVec3 finalFlat = new SimVec3(flatV.X, 0f, flatV.Z);
            SimVec3 finalVel = new SimVec3(finalFlat.X, vy, finalFlat.Z);
            // Elite composure & control kill aerial traps cleanly relative to the player's own velocity.
            if (aerial && trapSkill >= 0.78f && err < 0.30f)
            {
                float maxRelAllowed = SimMath.Lerp(ac.TrapEliteMaxExitSpeed * 1.30f, ac.TrapEliteMaxExitSpeed, SimMath.Clamp01((trapSkill - 0.78f) / 0.14f));
                SimVec3 relOut = finalVel - playerVel;
                float relMag = relOut.Magnitude;
                if (relMag > maxRelAllowed && relMag > 1e-4f)
                    finalVel = playerVel + relOut * (maxRelAllowed / relMag);
            }

            float backSpin = isChest ? ac.FirstTouchCushionBackSpin * ac.TrapChestBackSpinScale : ac.FirstTouchCushionBackSpin;
            _s.Ball.Position = new SimVec3(pos.X, SimMath.Max(pos.Y, r), pos.Z);
            _s.Ball.Velocity = finalVel;
            float flat = finalVel.Flat.Magnitude;
            SimVec3 right = flat > 1e-4f ? SimVec3.Cross(SimVec3.Up, finalVel.Flat / flat) : SimVec3.Zero;
            _s.Ball.Spin = right * -backSpin;
            _s.Ball.Grounded = false;
        }

        private int NearestOpponent(int id)
        {
            SimTeam opp = Opponent(TeamOf(id));
            int best = -1;
            float bestD = float.MaxValue;
            int first = FirstId(opp);
            for (int j = first; j < first + MatchSetup.PlayersPerTeam; j++)
            {
                if (_s.Players[j].SentOff) continue;
                float d = SimMath.FlatDistance(_s.Players[j].Position, _s.Players[id].Position);
                if (d < bestD) { bestD = d; best = j; }
            }

            return best;
        }

        private const float TieEpsilon = 1e-4f;

        /// <summary>Highest the ball's underside may be (m) for a dribble touch to play it along the ground.</summary>
        public const float DribbleMaxHeightAboveTurf = 0.1f;

        /// <summary>Shared by <see cref="UpdateDribble"/> and <see cref="TryPredictDribbleTouch"/> so prediction matches.</summary>
        private bool DribbleBallLowEnough(float ballY) => ballY <= _cfg.Ball.Radius + DribbleMaxHeightAboveTurf;

        /// <summary>Loose-ball pickup. The owner keeps priority while the ball is within his control radius.</summary>
        private void UpdatePossession()
        {
            var ac = _cfg.Actions;
            if (_s.KeeperHolding) return;
            float ownerDist = float.MaxValue;
            if (_s.Owner >= 0)
            {
                ownerDist = SimMath.FlatDistance(_s.Players[_s.Owner].Position, _s.Ball.Position);
                if (ownerDist <= ac.ControlRadius) return;
            }

            float h = _s.Ball.Position.Y;
            int best = -1;
            int ties = 0;
            float bestD = float.MaxValue;
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                ref SimPlayer p = ref _s.Players[i];
                if (p.SentOff || i == _s.Owner || _s.Tick < p.ControlBlockedUntilTick || _s.Tick < p.WrongFootedUntilTick) continue;
                if (p.ActionState == SimPlayerActionState.Grounded || p.ActionState == SimPlayerActionState.Sliding) continue;
                float d = SimMath.FlatDistance(p.Position, _s.Ball.Position);
                bool keeperHands = AttributesOf(i).IsGoalkeeper && InOwnPenaltyArea(p.Team, p.Position);
                // A shot on its way to the keeper is resolved by the save at closest approach, not by a pickup.
                if (keeperHands && SavePending(i)) continue;
                // Outfield players cannot calmly auto-trap a blistering >= HighSpeedBodyBlockMinSpeed airborne shot in flight.
                if (!keeperHands && h > _cfg.Ball.Radius + 0.15f && _s.Ball.Velocity.Magnitude >= ac.HighSpeedBodyBlockMinSpeed) continue;
                float radius = keeperHands ? ac.ControlRadius * 1.5f : ac.ControlRadius;
                float maxH = keeperHands ? ac.GkMaxReachHeight : ac.ControlMaxHeight;
                if (d > radius || h > maxH || d >= ownerDist) continue;
                if (d < bestD - TieEpsilon)
                {
                    bestD = d;
                    best = i;
                    ties = 1;
                }
                else if (d <= bestD + TieEpsilon)
                {
                    // Equidistant: a seeded draw, so ties do not always go to the lower id (Home).
                    ties++;
                    if (_s.Rng.Range(0, ties) == 0) best = i;
                }
            }

            if (best >= 0) GainPossession(best, true);
        }

        private void SetOwner(int id)
        {
            SimTeam team = TeamOf(id);
            if (_s.PossessionTeam != team)
            {
                _s.AssistCandidate = -1;
                Emit(MatchEventType.PossessionChange, id, _s.Owner, team, _s.Players[id].Position);
            }

            _s.Owner = id;
            _s.PossessionTeam = team;
            _s.LastTouchPlayer = id;
            _s.LastTouchTeam = team;
        }

        private void GainPossession(int id, bool firstTouch)
        {
            if ((_s.OffsideMask & (1 << id)) != 0 && _s.Phase == SimMatchPhase.InPlay)
            {
                CallOffside(id);
                return;
            }

            ClearOffside();
            // Any controlled touch ends a penalty in progress (held or played) and an untouched indirect restart.
            _s.PenaltyKicker = -1;
            _s.IndirectRestartLive = false;
            ref SimPlayer p = ref _s.Players[id];
            SimTeam team = p.Team;
            SimPlayerAttributes a = AttributesOf(id);
            var ac = _cfg.Actions;

            if (_s.PassLive)
            {
                if (_s.PassTeam == team && _s.PassFrom != id)
                {
                    Emit(MatchEventType.PassCompleted, id, _s.PassFrom, team, p.Position);
                    _s.AssistCandidate = _s.PassFrom;
                }
                else if (_s.PassTeam != team)
                {
                    // Opta pass interception: outfield player actively cutting a live mid-flight ground/low pass lane
                    // (slow loose-ball recoveries, close <8m deflections, aerial crosses, and GK claims are recoveries, not interceptions).
                    float passDist = (_s.PassFrom >= 0 && _s.PassFrom < MatchSimState.PlayerCount)
                        ? SimMath.FlatDistance(_s.Players[_s.PassFrom].Position, p.Position) : 10f;
                    bool livePassLane = !a.IsGoalkeeper && _s.Ball.Velocity.Flat.Magnitude >= 13.5f && _s.Ball.Position.Y <= 1.2f && passDist >= 9.5f;
                    if (livePassLane)
                        Emit(MatchEventType.Interception, id, _s.PassFrom, team, p.Position);
                }
            }

            bool backPass = _s.PassLive && _s.PassTeam == team && _s.PassFrom != id;
            _s.PassLive = false;
            _s.ShotLive = false;
            SetOwner(id);

            bool keeperHands = a.IsGoalkeeper && InOwnPenaltyArea(team, p.Position) && !backPass;
            if (keeperHands)
            {
                _s.KeeperHolding = true;
                _s.KeeperHoldStartTick = _s.Tick;
                _s.Ball.Velocity = SimVec3.Zero;
                _s.Ball.Spin = SimVec3.Zero;
                _s.Ball.ClearKnuckle();
                Emit(MatchEventType.FirstTouch, id, -1, team, _s.Ball.Position, 0f, 1f);
                return;
            }

            if (!firstTouch) return;

            // Contextual + anatomical inelastic soft-body first touch: combines smooth C1 speed ramp, aerial height +
            // descent + spin, sprint penalty, body/incoming-ball orientation, composure-weighted pressure & chest/thigh
            // soft-body zone restitution, and progressive fatigue.
            SimVec3 rel = _s.Ball.Velocity - p.Velocity;
            float relSpeed = rel.Magnitude;
            float incomingSpeed = _s.Ball.Velocity.Magnitude;
            float effectiveSpeed = p.Sprinting ? SimMath.Max(relSpeed, incomingSpeed) : relSpeed;
            float ballY = _s.Ball.Position.Y;
            bool isChest = ballY >= ac.ChestTrapHeightMin;
            bool isThigh = !isChest && ballY >= ac.ThighTrapHeightMin;
            float zoneErrScale = isChest ? ac.ChestTrapErrorScale : (isThigh ? ac.ThighTrapErrorScale : 1.0f);
            float control = SimPlayerAttributes.N(a.BallControl);
            float composure = SimPlayerAttributes.N(a.Composure);
            float agility = SimPlayerAttributes.N(a.Agility);
            float trapSkill = ac.TrapControlSkillWeight * control + ac.TrapComposureSkillWeight * composure;
            float clean = ac.FirstTouchCleanSpeedMin + ac.FirstTouchCleanSpeedRange * trapSkill;
            float pressure = PressureOn(id);

            // Smooth C1 softplus speed-to-error ramp (zero slope kink across all football pass speeds 6..30 m/s).
            float mildSpeed = SimMath.Max(0f, effectiveSpeed - ac.FirstTouchBaselineSpeed);
            float diffClean = effectiveSpeed - clean;
            const float softK = 3.2f;
            float smoothExcess = softK * (float)System.Math.Log(1.0 + System.Math.Exp(SimMath.Clamp(diffClean / softK, -20f, 20f)));
            float speedErr = mildSpeed * ac.FirstTouchGentleSpeedSlope * (1.25f - 0.55f * trapSkill)
                             + smoothExcess * ac.FirstTouchErrorPerSpeed;
            float aerialHeight = SimMath.Max(0f, ballY - (_cfg.Ball.Radius + 0.15f));
            float descentSpeed = SimMath.Max(0f, -_s.Ball.Velocity.Y);
            float excessSpin = SimMath.Max(0f, _s.Ball.Spin.Magnitude - 10f);
            float aerialErr = (aerialHeight * ac.FirstTouchAerialErrorPerMetre
                               + descentSpeed * ac.FirstTouchDescentErrorPerMs
                               + excessSpin * ac.FirstTouchSpinErrorPerRad) * (1.25f - 0.55f * trapSkill);
            float sprintErr = 0f;
            if (p.Sprinting)
            {
                float spU = SimMath.Clamp01(p.Speed / 8.5f);
                float sprintPaceFrac = spU * spU * (3f - 2f * spU);
                float ballPaceFrac = incomingSpeed / SimMath.Max(6f, clean);
                float oncoming = 0f;
                if (p.Speed > 0.5f && incomingSpeed > 1f)
                    oncoming = SimMath.Max(0f, SimVec3.Dot(p.Velocity.Flat / p.Speed, -_s.Ball.Velocity.Flat / incomingSpeed));
                sprintErr = ac.FirstTouchSprintError * (1.25f - 0.50f * control)
                            * (0.55f + 0.45f * sprintPaceFrac + 0.55f * ballPaceFrac + 0.35f * oncoming);
            }

            SimVec3 stick = p.MoveIntent.Flat;
            bool hasStick = stick.SqrMagnitude > 0.04f;
            SimVec3 ahead = hasStick
                ? stick.Normalized
                : (p.Speed > 0.5f ? p.Velocity.Flat.Normalized : p.FacingDir);

            // Body orientation + blind-side incoming penalty: turning sharply away from current body facing (e.g. 180 deg)
            // ALWAYS degrades control compared to a front-facing cushion, plus extra cost when receiving blind-side from behind.
            float turnErr = 0f;
            float facingAlign = SimMath.Clamp(SimVec3.Dot(p.FacingDir, ahead), -1f, 1f);
            float turnFrac = (1f - facingAlign) * 0.5f; // 0 = straight ahead, 0.5 = 90 deg, 1 = 180 deg back turn
            float blindSide = 0f;
            SimVec3 ballFlat = _s.Ball.Velocity.Flat;
            if (ballFlat.SqrMagnitude > 1f)
            {
                float faceBall = SimMath.Clamp(SimVec3.Dot(p.FacingDir, -ballFlat.Normalized), -1f, 1f);
                if (faceBall < 0f) blindSide = -faceBall * ac.FirstTouchIncomingAngleWeight;
            }
            if (turnFrac > 0.12f || blindSide > 0f)
                turnErr = (SimMath.Max(0f, turnFrac - 0.12f) / 0.88f + blindSide) * ac.FirstTouchTurnErrorMax * (1.20f - 0.55f * agility);

            // Continuous fatigue scaling across full stamina range [0..1] + weak-foot receiving term + composure pressure.
            float fatigueErr = (0.35f * (1f - SimMath.Clamp01(p.Stamina)) + 0.65f * PlayerKinematics.FatigueErrorFactor(p.Stamina)) * ac.FirstTouchFatigueError;
            SimVec3 recvRight = SimMath.FromYaw(p.Facing + SimMath.Pi * 0.5f);
            float ballSide = SimVec3.Dot((_s.Ball.Position - p.Position).Flat, recvRight);
            SimFoot recvFoot = ballSide > 0.12f ? SimFoot.Right : (ballSide < -0.12f ? SimFoot.Left : a.PreferredFoot);
            float weakFootErr = recvFoot != a.PreferredFoot ? ac.FirstTouchWeakFootError * (5 - SimMath.Clamp(a.WeakFoot, 1, 5)) / 4f : 0f;
            float composureResist = 1.85f - 1.62f * composure;
            float pressureErr = pressure * ac.FirstTouchPressureError * composureResist;
            float baseNoise = (1f - trapSkill) * 0.22f * _s.Rng.NextFloat();
            float err = (speedErr + sprintErr + turnErr + fatigueErr + weakFootErr + pressureErr + baseNoise) * zoneErrScale + aerialErr;
            // Continuous heavy-touch distribution (smooth asymptotic decay, never a hard 0.0 cliff at high speed).
            float quality = SimMath.Clamp01(1f / (1f + 0.42f * err + 0.14f * err * err));

            // Smooth C1 heavy-touch knock-on increasing strictly monotonically with incoming speed & (1 - quality).
            float scU = SimMath.Clamp01((incomingSpeed - 7f) / 13f);
            float sprintClosingMul = p.Sprinting ? (1f + ac.FirstTouchSprintClosingScale * (scU * scU * (3f - 2f * scU))) : 1f;
            float speedTerm = ac.FirstTouchSpeedTermMax * (1f - (float)System.Math.Exp(-SimMath.Max(0f, incomingSpeed - 4f) / 14f));
            float heavyKnock = (1f - quality) * (ac.FirstTouchHeavyBase + speedTerm) * sprintClosingMul;
            SimVec3 reboundDir = ballFlat.SqrMagnitude > 1f ? ballFlat.Normalized : ahead;
            SimVec3 v;
            if (hasStick)
            {
                SimVec3 carry = SimVec3.Lerp(p.Velocity.Flat, ahead * p.Speed, 0.45f + 0.35f * control);
                float sprintKnock = p.Sprinting ? ac.FirstTouchSprintStickKnock + 0.55f * (1f - control) : 0f;
                float nudge = 0.22f + 0.18f * SimMath.Clamp01(stick.Magnitude) + sprintKnock;
                float coneSigma = 0.42f - 0.24f * control + (p.Sprinting ? 0.15f : 0f);
                SimVec3 scatterDir = SimMath.RotateY(ahead, _s.Rng.NextGaussian() * coneSigma);
                v = carry + ahead * nudge + scatterDir * (err * 0.52f + heavyKnock);
            }
            else
            {
                float coneSigma = 0.75f * (1f - 0.45f * control);
                SimVec3 bounceDir = SimMath.RotateY(reboundDir, _s.Rng.NextGaussian() * coneSigma);
                float sprintKnock = p.Sprinting ? ac.FirstTouchSprintIdleKnock : 0f;
                v = p.Velocity.Flat + bounceDir * (0.28f + sprintKnock + err * 0.55f + heavyKnock);
            }
            // Smooth quality- & composure-scaled touchline & byline cushion ramp (0..3.6 m).
            float cushionSkill = SimMath.Clamp01(quality * (0.65f + 0.35f * composure));
            float distSide = _cfg.Pitch.HalfWidth - SimMath.Abs(_s.Ball.Position.X);
            if (distSide < 5.0f && v.X * _s.Ball.Position.X > 0f)
            {
                float prox = SimMath.Clamp01((5.0f - distSide) / 5.0f);
                float keepX = SimMath.Lerp(1f, 0.03f, prox * SimMath.Clamp01(cushionSkill * 1.75f));
                float inward = (_s.Ball.Position.X >= 0f ? -1f : 1f) * prox * cushionSkill * 1.25f;
                v = new SimVec3(v.X * keepX + inward, 0f, v.Z);
            }
            float distEnd = _cfg.Pitch.HalfLength - SimMath.Abs(_s.Ball.Position.Z);
            if (distEnd < 3.8f && v.Z * _s.Ball.Position.Z > 0f)
            {
                float prox = SimMath.Clamp01((3.8f - distEnd) / 3.8f);
                float keepZ = SimMath.Lerp(1f, 0.08f, prox * SimMath.Clamp01(cushionSkill * 1.35f));
                v = new SimVec3(v.X, 0f, v.Z * keepZ);
            }
            int ownGoalSign = -AttackSign(team);
            float distOwnEnd = _cfg.Pitch.HalfLength - _s.Ball.Position.Z * ownGoalSign;
            if (distOwnEnd < 7.5f && v.Z * ownGoalSign > 0f)
            {
                float proxOwn = SimMath.Clamp01((7.5f - distOwnEnd) / 7.5f);
                float sideOut = _s.Ball.Position.X >= 0f ? 1f : -1f;
                float inwardX = (SimMath.Abs(_s.Ball.Position.X) > _cfg.Pitch.HalfWidth - 6f) ? -sideOut : sideOut;
                float redirect = SimMath.Clamp01(proxOwn * (0.55f + 0.75f * cushionSkill));
                v = new SimVec3(
                    v.X + inwardX * SimMath.Abs(v.Z) * 0.35f * redirect,
                    0f,
                    SimMath.Lerp(v.Z, -ownGoalSign * SimMath.Min(1.2f, SimMath.Abs(v.Z) * 0.25f), redirect));
            }
            if (_s.Ball.Position.Z * ownGoalSign > _cfg.Pitch.HalfLength - 14.0f
                && SimMath.Abs(_s.Ball.Position.X) < _cfg.Pitch.GoalWidth * 1.15f
                && v.Z * ownGoalSign > 0f)
            {
                float sideOut = _s.Ball.Position.X >= 0f ? 1f : -1f;
                v = new SimVec3(v.X + sideOut * SimMath.Abs(v.Z) * 0.45f, 0f, -ownGoalSign * SimMath.Min(1.2f, SimMath.Abs(v.Z) * 0.25f));
            }
            ApplyFirstTouchHeight(v, p.Velocity, err, trapSkill, p.FacingDir);
            p.NextTouchTick = _s.Tick + _cfg.SecondsToTicks(0.25f + (1f - quality) * 0.3f);
            p.LastTouchYaw = SimMath.Yaw(ahead);
            p.LastTouchTick = _s.Tick;
            Emit(MatchEventType.FirstTouch, id, -1, team, _s.Ball.Position, relSpeed, quality);
        }
    }
}
