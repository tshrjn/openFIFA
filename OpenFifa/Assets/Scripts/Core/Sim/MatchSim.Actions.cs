namespace OpenFifa.Core
{
    /// <summary>Intent handling: movement, action requests, wind-ups and contact-frame resolution.</summary>
    public sealed partial class MatchSim
    {
        private void UpdatePlayers(PlayerIntent[] intents)
        {
            float dt = _cfg.Dt;
            var kc = _cfg.Kinematics;
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                ref SimPlayer p = ref _s.Players[i];
                if (p.SentOff) continue;
                PlayerIntent intent = intents != null && i < intents.Length ? intents[i] : PlayerIntent.Idle;
                p.MoveIntent = intent.Move.Flat;
                SimPlayerAttributes a = AttributesOf(i);

                if ((p.ActionState == SimPlayerActionState.Recovery || p.ActionState == SimPlayerActionState.Grounded)
                    && _s.Tick >= p.StateEndTick)
                {
                    p.ActionState = SimPlayerActionState.Free;
                    p.TimedFinishGrade = TimedFinishGrade.None;
                    p.TimedFinishProgress = 0f;
                }

                if (p.ActionState == SimPlayerActionState.Sliding)
                {
                    StepSlide(ref p, dt);
                    continue;
                }

                if (p.ActionState == SimPlayerActionState.Grounded)
                {
                    p.Velocity = SimVec3.Zero;
                    continue;
                }

                if (p.ActionState == SimPlayerActionState.Skill)
                {
                    if (intent.SuperCancel)
                    {
                        p.ActionState = SimPlayerActionState.Free;
                        p.Skill = SkillMoveKind.None;
                        p.NextSkillTick = _s.Tick + _cfg.SecondsToTicks(_cfg.Actions.SkillCooldown * 0.5f);
                    }
                    else
                    {
                        StepSkill(i, dt);
                        if (p.ActionState == SimPlayerActionState.Skill) continue;
                        // Abandoned (ball lost): fall through to normal movement this tick.
                    }
                }

                // Clean animation-cancel window: allow cancelling late KickRecovery tail into movement/new action
                if (p.ActionState == SimPlayerActionState.Recovery && p.StateEndTick > _s.Tick)
                {
                    int recTicks = SimMath.Clamp(_cfg.SecondsToTicks(_cfg.Actions.KickRecovery), 1, 60);
                    int remaining = p.StateEndTick - _s.Tick;
                    bool inCancelTail = remaining <= (int)(recTicks * (1f - _cfg.Actions.KickRecoveryCancelFraction) + 0.5f);
                    if (inCancelTail && (intent.SuperCancel || intent.Action != IntentAction.None || intent.Move.Flat.SqrMagnitude > 0.25f))
                    {
                        p.ActionState = SimPlayerActionState.Free;
                        p.TimedFinishGrade = TimedFinishGrade.None;
                        p.TimedFinishProgress = 0f;
                    }
                }

                if (intent.SuperCancel && p.ActionState == SimPlayerActionState.WindUp)
                {
                    p.ActionState = SimPlayerActionState.Free;
                    p.PendingAction = IntentAction.None;
                    p.PendingStyle = KickStyle.Default;
                    p.PendingPower = 0f;
                    p.PendingTarget = -1;
                    p.ContactTick = 0;
                    p.TimedFinishGrade = TimedFinishGrade.None;
                    p.TimedFinishProgress = 0f;
                }

                if (p.ActionState == SimPlayerActionState.WindUp && PlayerIntent.IsShotAction(p.PendingAction))
                {
                    p.TimedFinishProgress = TimedFinishing.WindupProgress(p.WindUpStartTick, _s.Tick, p.ContactTick);
                    if (intent.TimedFinishPressed && p.TimedFinishGrade == TimedFinishGrade.None)
                        p.TimedFinishGrade = TimedFinishing.EvaluateTicks(_s.Tick, p.ContactTick, dt);
                }

                p.Jockeying = (intent.Action == IntentAction.Jockey || intent.SprintJockey) && _s.Owner != i;
                p.SprintJockeying = p.Jockeying && intent.SprintJockey;
                p.Shielding = intent.Action == IntentAction.Shield && _s.Owner == i;
                p.ControlledSprinting = intent.ControlledSprint && _s.Owner == i && !_s.KeeperHolding && !p.Shielding;
                p.AgileStrafing = intent.AgileStrafe && _s.Owner == i && !_s.KeeperHolding && !p.Shielding && !p.ControlledSprinting;

                bool isTaker = _s.Phase == SimMatchPhase.AwaitingRestart && i == _s.RestartTakerId;
                if (isTaker)
                {
                    // The taker stands at the ball; only the facing follows the aim.
                    p.Velocity = SimVec3.Zero;
                    SimVec3 aim = intent.Aim.Flat;
                    if (aim.SqrMagnitude > 1e-4f) p.Facing = SimMath.Yaw(aim);
                }
                else
                {
                    float cap = float.MaxValue;
                    SimVec3 face = SimVec3.Zero;
                    bool sprint = intent.Sprint;
                    float resp = Responsiveness(p);
                    float sprintSpeed = PlayerKinematics.SprintSpeed(a, kc, p.Stamina);
                    if (_s.Owner == i)
                    {
                        if (p.ControlledSprinting)
                        {
                            cap = sprintSpeed * kc.DribbleControlledSprintFraction;
                            sprint = true;
                        }
                        else if (p.AgileStrafing)
                        {
                            cap = sprintSpeed * kc.AgileStrafeFraction;
                            sprint = false;
                            face = new SimVec3(0f, 0f, AttackSign(p.Team));
                            if (resp >= 1f) resp = 1.35f;
                        }
                        else
                        {
                            cap = sprintSpeed * (sprint ? kc.DribbleSprintFraction : kc.DribbleJogFraction);
                        }
                        if (_s.KeeperHolding) cap = SimMath.Min(cap, 3f);
                    }

                    if (p.Shielding) { cap = SimMath.Min(cap, kc.ShieldSpeed); sprint = false; }
                    if (p.Jockeying)
                    {
                        if (p.SprintJockeying)
                        {
                            float sjMax = sprintSpeed * kc.SprintJockeyFraction;
                            float sjCap = SimMath.Max(kc.JockeySpeed,
                                SimMath.Lerp(kc.JockeySpeed, sjMax, 0.5f + 0.5f * SimPlayerAttributes.N(a.Agility)));
                            cap = SimMath.Min(cap, sjCap);
                            sprint = true;
                        }
                        else
                        {
                            cap = SimMath.Min(cap, kc.JockeySpeed);
                            sprint = false;
                        }
                        face = (_s.Ball.Position - p.Position).Flat;
                    }

                    if (p.ActionState == SimPlayerActionState.WindUp || p.ActionState == SimPlayerActionState.Recovery)
                        cap = SimMath.Min(cap, SimMath.Max(1.5f, p.Speed * 0.97f));

                    // Pure kinematic/metabolic stamina scaling driven by the live measured in-play tick share
                    // so 360 s and 2700 s halves converge identically without hardcoded BiP or slot-index hacks.
                    float measuredBiP = _s.TotalMatchTicks >= 600
                        ? (_s.InPlayMatchTicks / (float)_s.TotalMatchTicks)
                        : _cfg.ReferenceActivePlayShare;
                    float inPlayScale = MatchClock.EffectiveInPlayStaminaScale(_cfg.HalfDurationSeconds, measuredBiP, _cfg.ReferenceActivePlayShare, _cfg.Kinematics);
                    float stopScale = MatchClock.EffectiveStoppageStaminaScale(_cfg.HalfDurationSeconds, measuredBiP, _cfg.ReferenceActivePlayShare, _cfg.Kinematics);
                    float stamScale = _s.Phase == SimMatchPhase.InPlay ? inPlayScale : stopScale;
                    float paceScale = 1.0f;
                    if (_cfg.IsBroadcastTempo && _cfg.HalfDurationSeconds < 2700f && !a.IsGoalkeeper)
                    {
                        float ch = SimMath.Clamp(_cfg.HalfDurationSeconds, 360f, 2700f);
                        float invS = SimMath.Clamp01(((1f / 360f) - (1f / ch)) / ((1f / 360f) - (1f / 2700f)));
                        float linS = SimMath.Clamp01((ch - 360f) / (2700f - 360f));
                        paceScale = SimMath.Lerp(kc.ShortHalfBroadcastPaceScale, 1.00f, 0.22f * invS + 0.78f * linS);
                    }
                    PlayerKinematics.Step(ref p, a, kc, intent.Move, sprint, cap, face, dt, resp, stamScale, paceScale);
                    ClampToArea(ref p);
                }

                if (p.IsFree && intent.Action != IntentAction.None && !intent.SuperCancel) TryStartAction(ref p, intent);
            }
        }

        private void ClampToArea(ref SimPlayer p)
        {
            float margin = _s.Phase == SimMatchPhase.InPlay ? _cfg.InPlayRunOffMargin : _cfg.StoppageRunOffMargin;
            float mx = _cfg.Pitch.HalfWidth + margin;
            float mz = _cfg.Pitch.HalfLength + margin;
            p.Position = new SimVec3(SimMath.Clamp(p.Position.X, -mx, mx), 0f, SimMath.Clamp(p.Position.Z, -mz, mz));
        }

        private void TryStartAction(ref SimPlayer p, PlayerIntent intent)
        {
            var ac = _cfg.Actions;
            IntentAction act = intent.Action;
            float power = SimMath.Clamp01(intent.Power);
            bool restartTaker = _s.Phase == SimMatchPhase.AwaitingRestart && p.Id == _s.RestartTakerId;

            if (PlayerIntent.IsKickAction(act))
            {
                if (!restartTaker)
                {
                    if (_s.Phase != SimMatchPhase.InPlay) return;
                    bool owner = _s.Owner == p.Id;
                    float d = SimMath.FlatDistance(p.Position, _s.Ball.Position);
                    // Non-owners may only strike first time / volley a ball that is close.
                    if (!owner && d > ac.KickReach * 2f) return;
                }

                float windup;
                switch (act)
                {
                    case IntentAction.Lob: windup = ac.LobWindup; break;
                    case IntentAction.Cross: windup = ac.CrossWindup; break;
                    case IntentAction.Shoot when intent.Style == KickStyle.PowerShot:
                    case IntentAction.DrivenShot when intent.Style == KickStyle.PowerShot:
                        windup = ac.PowerShotWindup + ac.PowerShotWindupPerPower * power;
                        break;
                    case IntentAction.Shoot: windup = ac.ShotWindup + ac.ShotWindupPerPower * power; break;
                    case IntentAction.FinesseShot: windup = ac.FinesseWindup; break;
                    case IntentAction.DrivenShot: windup = ac.DrivenWindup + ac.ShotWindupPerPower * power * 0.5f; break;
                    default: windup = ac.PassWindup + ac.PassWindupPerPower * power; break;
                }

                BeginWindUp(ref p, act, power, intent.Aim, intent.TargetPlayerId, windup, intent.Style);
                return;
            }

            if (act == IntentAction.SkillMove)
            {
                TryStartSkill(ref p, intent);
                return;
            }

            if (_s.Phase != SimMatchPhase.InPlay || _s.Owner == p.Id) return;

            if (act == IntentAction.Tackle)
            {
                BeginWindUp(ref p, act, 0f, intent.Aim, -1, ac.TackleWindup);
            }
            else if (act == IntentAction.SlideTackle)
            {
                SimVec3 dir = intent.Aim.Flat.SqrMagnitude > 1e-4f ? intent.Aim.Flat.Normalized
                    : (intent.Move.Flat.SqrMagnitude > 1e-4f ? intent.Move.Flat.Normalized : p.FacingDir);
                p.ActionState = SimPlayerActionState.Sliding;
                p.PendingAction = IntentAction.SlideTackle;
                p.PendingAim = dir;
                p.Facing = SimMath.Yaw(dir);
                p.ContactTick = _s.Tick + _cfg.SecondsToTicks(ac.SlideWindup);
                p.StateEndTick = _s.Tick + _cfg.SecondsToTicks(ac.SlideDuration);
                p.Velocity = dir * SimMath.Max(ac.SlideSpeed, p.Speed);
                Emit(MatchEventType.KickWindup, p.Id, -1, p.Team, p.Position, detail: p.ContactTick, action: act);
            }
        }

        private void BeginWindUp(ref SimPlayer p, IntentAction act, float power, SimVec3 aim, int target, float windup,
            KickStyle style = KickStyle.Default)
        {
            p.ActionState = SimPlayerActionState.WindUp;
            p.PendingAction = act;
            p.PendingStyle = PlayerIntent.IsKickAction(act) ? style : KickStyle.Default;
            p.PendingPower = power;
            p.PendingAim = aim.Flat;
            p.PendingTarget = target;
            p.WindUpStartTick = _s.Tick;
            p.TimedFinishGrade = TimedFinishGrade.None;
            p.TimedFinishProgress = 0f;
            p.ContactTick = _s.Tick + SimMath.Clamp(_cfg.SecondsToTicks(windup), 1, 1000);
            if (aim.Flat.SqrMagnitude > 1e-4f) p.Facing = SimMath.Yaw(aim.Flat);
            Emit(MatchEventType.KickWindup, p.Id, target, p.Team, p.Position, detail: p.ContactTick, action: act,
                style: p.PendingStyle);
        }

        /// <summary>
        /// Resolves every wind-up and slide whose contact frame has come. Contacts due on the same tick are taken in
        /// a seeded random order (drawn only when two or more coincide), so simultaneous challenges do not always
        /// favour the lower player id (Home).
        /// </summary>
        private void ResolveContacts()
        {
            int n = 0;
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
                if (ContactDue(i)) _scratchContacts[n++] = i;
            for (int k = n - 1; k > 0; k--)
            {
                int j = _s.Rng.Range(0, k + 1);
                int tmp = _scratchContacts[k];
                _scratchContacts[k] = _scratchContacts[j];
                _scratchContacts[j] = tmp;
            }

            for (int k = 0; k < n; k++)
            {
                int i = _scratchContacts[k];
                if (!ContactDue(i)) continue; // an earlier contact this tick changed his state
                ref SimPlayer p = ref _s.Players[i];
                if (p.ActionState == SimPlayerActionState.WindUp)
                {
                    IntentAction act = p.PendingAction;
                    KickStyle style = p.PendingStyle;
                    p.PendingAction = IntentAction.None;
                    p.PendingStyle = KickStyle.Default;
                    p.ActionState = SimPlayerActionState.Recovery;
                    p.StateEndTick = _s.Tick + _cfg.SecondsToTicks(_cfg.Actions.KickRecovery);
                    if (act == IntentAction.Tackle) ResolveTackle(i, false);
                    else ResolveKick(i, act, style);
                }
                else
                {
                    TrySlideContact(i);
                }

                if (_s.Phase != SimMatchPhase.InPlay && _s.Phase != SimMatchPhase.AwaitingRestart) return;
            }
        }

        private bool ContactDue(int i)
        {
            ref SimPlayer p = ref _s.Players[i];
            if (p.SentOff) return false;
            if (p.ActionState == SimPlayerActionState.WindUp) return _s.Tick >= p.ContactTick;
            return p.ActionState == SimPlayerActionState.Sliding && p.PendingAction == IntentAction.SlideTackle
                   && _s.Tick >= p.ContactTick && _s.Phase == SimMatchPhase.InPlay;
        }

        private float PressureOn(int id)
        {
            SimTeam opp = Opponent(TeamOf(id));
            float best = float.MaxValue;
            int first = FirstId(opp);
            for (int j = first; j < first + MatchSetup.PlayersPerTeam; j++)
            {
                if (_s.Players[j].SentOff) continue;
                float d = SimMath.FlatDistance(_s.Players[j].Position, _s.Players[id].Position);
                if (d < best) best = d;
            }

            float r = _cfg.Actions.PressureRadius;
            return SimMath.Clamp01((r - best) / (r - 0.5f));
        }

        private void ResolveKick(int id, IntentAction act, KickStyle style = KickStyle.Default)
        {
            ref SimPlayer p = ref _s.Players[id];
            var ac = _cfg.Actions;
            float r = _cfg.Ball.Radius;
            bool taker = _s.Phase == SimMatchPhase.AwaitingRestart && id == _s.RestartTakerId;
            if (_s.Phase == SimMatchPhase.AwaitingRestart && !taker) return;
            if (_s.Phase != SimMatchPhase.InPlay && !taker) return;

            float flat = SimMath.FlatDistance(p.Position, _s.Ball.Position);
            float h = _s.Ball.Position.Y;
            bool holding = _s.Owner == id && _s.KeeperHolding;
            bool header = false;
            bool volley = false;
            if (!taker && !holding)
            {
                // Bridge the 0.9..1.2 m dead zone with waist-high volleys up to VolleyMaxHeight (1.35 m).
                bool foot = flat <= ac.KickReach && h <= ac.VolleyMaxHeight;
                volley = foot && h > r + 0.05f;
                header = !foot && flat <= ac.KickReach * 0.8f && h >= ac.HeaderMinHeight && h <= ac.HeaderMaxHeight;
                if (!foot && !header)
                {
                    Emit(MatchEventType.Whiff, id, -1, p.Team, p.Position, action: act);
                    return;
                }

                // Deterministic aerial duel resolution when an opponent contests the high ball within reach.
                if (header && !ResolveAerialContest(id))
                {
                    Emit(MatchEventType.Whiff, id, -1, p.Team, p.Position, action: act);
                    return;
                }
            }

            RestartType restart = taker ? _s.PendingRestart : RestartType.None;
            bool throwIn = restart == RestartType.ThrowIn;
            if (throwIn && PlayerIntent.IsShotAction(act)) act = IntentAction.Pass;
            if (throwIn || header) style = KickStyle.Default;

            int sign = AttackSign(p.Team);
            SimVec3 aim = p.PendingAim.SqrMagnitude > 1e-4f ? p.PendingAim.Normalized : p.FacingDir;
            var req = new SimKickRequest
            {
                Action = act,
                Style = style,
                Power = p.PendingPower,
                Aim = aim,
                KickerPosition = p.Position,
                KickerVelocity = p.Velocity,
                KickerFacing = p.Facing,
                BallPosition = _s.Ball.Position,
                BallVelocity = _s.Ball.Velocity,
                Pressure = taker ? 0f : PressureOn(id),
                IsHeader = header,
                IsThrowIn = throwIn,
                IsPenalty = restart == RestartType.Penalty,
            };

            int receiver = -1;
            if (PlayerIntent.IsPassAction(act))
            {
                receiver = ChoosePassTarget(id, aim, p.PendingTarget, req.Power);
                if (receiver >= 0)
                {
                    SimVec3 tp = PassLeadPoint(id, receiver, act, style, req.Power, throwIn);
                    int ownGoalSign = -sign;
                    float maxOwnZ = _cfg.Pitch.HalfLength - (AttributesOf(receiver).IsGoalkeeper ? 4.8f : 3.8f);
                    if (tp.Z * ownGoalSign > maxOwnZ)
                        tp = new SimVec3(tp.X, tp.Y, ownGoalSign * maxOwnZ);
                    if (AttributesOf(receiver).IsGoalkeeper)
                    {
                        // Play backpasses slightly in front of the keeper's feet so they stay comfortably in play.
                        tp = new SimVec3(tp.X, tp.Y, tp.Z - ownGoalSign * 1.2f);
                        if (tp.Z * ownGoalSign > maxOwnZ) tp = new SimVec3(tp.X, tp.Y, ownGoalSign * maxOwnZ);
                    }
                    req.TargetPoint = tp;
                    req.HasTarget = true;
                }
            }
            else if (PlayerIntent.IsShotAction(act))
            {
                float goalZ = sign * _cfg.Pitch.HalfLength;
                float dz = goalZ - _s.Ball.Position.Z;
                if (aim.Z * dz > 1e-3f)
                {
                    float t = dz / aim.Z;
                    req.TargetPoint = new SimVec3(_s.Ball.Position.X + aim.X * t, 0f, goalZ);
                    req.HasTarget = true;
                }
                // Direct free kicks from 17-33 m automatically engage the over-the-wall DippingFreeKick solver in gameplay.
                if (restart == RestartType.DirectFreeKick && style == KickStyle.Default && req.HasTarget)
                {
                    float dGoal = SimMath.FlatDistance(req.TargetPoint, _s.Ball.Position);
                    if (dGoal >= ac.DippingFreeKickMinDist && dGoal <= ac.DippingFreeKickMaxDist)
                    {
                        style = KickStyle.DippingFreeKick;
                        req.Style = style;
                    }
                }
            }

            TimedFinishGrade grade = PlayerIntent.IsShotAction(act) && !throwIn ? p.TimedFinishGrade : TimedFinishGrade.None;
            SimKickResult k = KickSolver.Solve(req, AttributesOf(id), ac, _cfg.Ball, _s.Rng, grade);

            SimVec3 outVel = k.Velocity;
            if (volley)
            {
                SimVec3 transferred = outVel + _s.Ball.Velocity.Flat * ac.VolleyBallVelocityTransfer;
                if (SimVec3.Dot(transferred.Flat, outVel.Flat) > 0f) outVel = transferred;
                if (_s.Ball.Velocity.Y > ac.HalfVolleyMinRisingVy && h < ac.HalfVolleyMaxHeight)
                {
                    SimVec3 flatDir = outVel.Flat.Normalized;
                    if (flatDir.SqrMagnitude > 0.5f)
                        k.Spin += SimVec3.Cross(SimVec3.Up, flatDir) * ac.HalfVolleyTopSpinBonus;
                }
            }

            if (grade != TimedFinishGrade.None)
            {
                float pace = TimedFinishing.PaceScale(grade);
                // Config-driven vertical discipline: Green/Yellow keep upper-corner elevation cleanly under the crossbar
                // with topspin dip; Red mistimed strikes lose pace uniformly.
                float yScale = grade == TimedFinishGrade.Green ? ac.TimedGreenYScale
                    : (grade == TimedFinishGrade.Yellow ? ac.TimedYellowYScale : pace);
                outVel = new SimVec3(outVel.X * pace, outVel.Y * yScale, outVel.Z * pace);
                k.Spin *= TimedFinishing.SpinScale(grade);
            }
            float outSpeed = outVel.Magnitude;
            if (header)
            {
                outVel = SimVec3.ClampMagnitude(outVel, SimMath.Min(_cfg.Ball.MaxSpeed, ac.HeaderMaxSpeed));
            }
            else if (PlayerIntent.IsShotAction(act) && !throwIn)
            {
                float capped = KickSolver.SoftCapSpeed(outSpeed, ac.ShotSoftCapStart, SimMath.Min(_cfg.Ball.MaxSpeed, ac.ShotSpeedHardCap));
                if (outSpeed > 1e-4f && capped < outSpeed) outVel *= (capped / outSpeed);
            }
            else
            {
                outVel = SimVec3.ClampMagnitude(outVel, _cfg.Ball.MaxSpeed);
            }
            k.Spin = SimVec3.ClampMagnitude(k.Spin, _cfg.Ball.MaxSpin);

            SimVec3 bp = _s.Ball.Position;
            if (throwIn) bp = new SimVec3(bp.X, ac.ThrowInReleaseHeight, bp.Z);
            else if (holding) bp = new SimVec3(bp.X, ac.GkReleaseHeight, bp.Z);
            _s.Ball.Position = bp;
            _s.Ball.Velocity = outVel;
            _s.Ball.Spin = k.Spin;
            _s.Ball.InNet = 0;
            _s.Ball.ClearKnuckle();
            float launchSpeed = outVel.Magnitude;
            float maxKnuckleSpinRad = SimMath.TwoPi * _cfg.Ball.KnuckleMaxSpinRevPerSec;
            // Emergent knuckleball physics: any high-speed, near-zero-spin airborne foot strike (< KnuckleMaxSpinRevPerSec,
            // >= EmergentKnuckleMinSpeed) enters the vortex-shedding regime automatically, in addition to KickStyle.Knuckle.
            bool emergentKnuckle = !header && !throwIn && outVel.Y > ac.EmergentKnuckleMinVy
                && launchSpeed >= ac.EmergentKnuckleMinSpeed && k.Spin.Magnitude < maxKnuckleSpinRad;
            if (k.Knuckle || emergentKnuckle)
            {
                // Per-strike phase in [0, 1): each knuckle shot wobbles symmetrically left/right & up/down.
                _s.Ball.KnuckleSeed = _s.Rng.NextFloat();
                _s.Ball.KnuckleOrigin = bp;
            }
            _s.Ball.Grounded = bp.Y <= r + 1e-3f && outVel.Y <= 0.01f;

            _s.Owner = -1;
            _s.KeeperHolding = false;
            _s.LastTouchPlayer = id;
            _s.LastTouchTeam = p.Team;
            _s.KickSerial++;
            _s.LastKickTick = _s.Tick;
            _s.LastKickPosition = bp;
            p.ControlBlockedUntilTick = _s.Tick + _cfg.SecondsToTicks(ac.KickerControlCooldown);
            if (holding) ProtectKeeperRelease(p.Team, bp);

            if (taker)
            {
                _s.Phase = SimMatchPhase.InPlay;
                _s.PendingRestart = RestartType.None;
                _s.RestartTakerId = -1;
                Emit(restart == RestartType.KickOff ? MatchEventType.KickOff : MatchEventType.RestartTaken,
                    id, -1, p.Team, bp, detail: (int)restart);
            }

            _s.LastKickRestart = restart;
            _s.IndirectRestartLive = restart == RestartType.IndirectFreeKick || restart == RestartType.ThrowIn;
            _s.PenaltyKicker = restart == RestartType.Penalty ? id : -1;
            _s.PenaltyKickTick = _s.Tick;
            EvaluateOffside(id, restart);

            float speed = outVel.Magnitude;
            if (PlayerIntent.IsShotAction(act) && !throwIn)
            {
                int defGk = KeeperId(Opponent(p.Team));
                float gkAdvance = defGk >= 0 && !_s.Players[defGk].SentOff
                    ? SimMath.Max(0f, _cfg.Pitch.HalfLength - SimMath.Abs(_s.Players[defGk].Position.Z))
                    : 0f;
                float xg = ShotQuality.Estimate(bp, sign, _cfg.Pitch, req.Pressure, header, gkAdvance, isPenalty: restart == RestartType.Penalty);
                _s.ShotLive = true;
                _s.Shooter = id;
                _s.ShotOrigin = bp;
                _s.ShotTimedFinish = grade;
                _s.ShotStyle = style;
                _s.PassLive = false;
                if (p.Team == SimTeam.Home) _s.HomeShots++; else _s.AwayShots++;
                Emit(MatchEventType.Shot, id, -1, p.Team, bp, speed, xg, grade != TimedFinishGrade.None ? (int)grade : (header ? 1 : 0), act, style);
                if (grade != TimedFinishGrade.None)
                    Emit(MatchEventType.TimedFinish, id, -1, p.Team, bp, speed, xg, (int)grade, act, style);
            }
            else
            {
                _s.ShotLive = false;
                _s.ShotTimedFinish = TimedFinishGrade.None;
                _s.ShotStyle = KickStyle.Default;
                _s.PassLive = true;
                _s.PassFrom = id;
                _s.PassTarget = receiver;
                _s.PassTeam = p.Team;
                Emit(MatchEventType.Pass, id, receiver, p.Team, bp, speed, 0f, header ? 1 : 0, act, style);
            }
        }

        /// <summary>Explicit valid teammate target, else the best teammate inside the assist cone weighted by pass power, else -1.</summary>
        private int ChoosePassTarget(int id, SimVec3 aim, int requested, float power = -1f)
        {
            SimTeam team = TeamOf(id);
            if (requested >= 0 && requested < MatchSimState.PlayerCount && requested != id
                && TeamOf(requested) == team && !_s.Players[requested].SentOff)
                return requested;

            float cosCone = SimMath.CosDeterministic(_cfg.Actions.PassAssistConeDeg * SimMath.Deg2Rad);
            bool usePower = power >= 0f;
            float desiredDist = usePower ? KickSolver.GroundPassRangeForPower(power, _cfg.Actions, _cfg.Ball) : 0f;
            int best = -1;
            float bestScore = float.MinValue;
            int first = FirstId(team);
            int oppFirst = FirstId(Opponent(team));
            SimVec3 fromPos = _s.Players[id].Position;
            for (int j = first; j < first + MatchSetup.PlayersPerTeam; j++)
            {
                if (j == id || _s.Players[j].SentOff) continue;
                SimVec3 projected = _s.Players[j].Position + _s.Players[j].Velocity.Flat * 0.30f;
                SimVec3 to = (projected - fromPos).Flat;
                float d = to.Magnitude;
                if (d < 2f || d > 60f) continue;
                SimVec3 dir = to / d;
                float c = SimVec3.Dot(dir, aim);
                if (c < cosCone) continue;
                float distPenalty = usePower ? SimMath.Abs(d - desiredDist) / 40f : d / 40f;
                float occPenalty = 0f;
                for (int o = oppFirst; o < oppFirst + MatchSetup.PlayersPerTeam; o++)
                {
                    if (_s.Players[o].SentOff) continue;
                    SimVec3 op = (_s.Players[o].Position - fromPos).Flat;
                    float along = SimVec3.Dot(op, dir);
                    if (along <= 0.8f || along >= d - 0.8f) continue;
                    float perp = (op - dir * along).Magnitude;
                    if (perp < 1.35f)
                    {
                        float p = (1f - perp / 1.35f) * 1.15f;
                        if (p > occPenalty) occPenalty = p;
                    }
                }
                float score = c * 2f - distPenalty - occPenalty;
                if (score > bestScore) { bestScore = score; best = j; }
            }

            return best;
        }

        /// <summary>
        /// Where to play the pass so it meets the receiver: his position after the ball's real flight time, from
        /// <see cref="KickSolver.PassFlightTime"/> (the same launch speed the solver will use), plus the through-ball
        /// lead into his path (also for a lobbed through ball). The meeting time t solves flightTime(|lead(t) - ball|) = t, found with a bracketed
        /// secant (regula falsi, Illinois) so it also converges when the receiver runs away as fast as the ball
        /// slows down. A receiver the ball cannot catch is led by the longest search time.
        /// </summary>
        private SimVec3 PassLeadPoint(int passer, int receiver, IntentAction act, KickStyle style, float power, bool throwIn)
        {
            SimPlayer r = _s.Players[receiver];
            SimVec3 vel = r.Velocity.Flat;
            // Account for receiver's current movement intent so an accelerating runner is led smoothly onto stride.
            SimVec3 moveIntent = r.MoveIntent.Flat;
            if (moveIntent.SqrMagnitude > 0.04f)
            {
                SimPlayerAttributes ra = AttributesOf(receiver);
                float sprintSpd = PlayerKinematics.SprintSpeed(ra, _cfg.Kinematics, r.Stamina);
                float intentSpd = (r.Sprinting ? sprintSpd : sprintSpd * _cfg.Kinematics.JogFraction) * SimMath.Clamp01(moveIntent.Magnitude);
                SimVec3 targetVel = moveIntent.Normalized * intentSpd;
                vel = SimVec3.Lerp(vel, targetVel, 0.45f);
            }

            SimVec3 extra = SimVec3.Zero;
            if (act == IntentAction.ThroughPass || (act == IntentAction.Lob && style == KickStyle.LobbedThrough))
            {
                SimVec3 dir = vel.SqrMagnitude > 0.5f ? vel.Normalized : new SimVec3(0f, 0f, AttackSign(r.Team));
                extra = dir * _cfg.Actions.ThroughLeadDistance;
                // Multi-candidate lane search (5 lateral offsets) scoring interception clearance against ALL opposing
                // defenders plus receiver reachability rather than a single-defender fixed lateral shove.
                SimVec3 fromBall = _s.Ball.Position.Flat;
                SimVec3 roughTarget = r.Position.Flat + vel * 0.65f + extra;
                SimVec3 seg = roughTarget - fromBall;
                float segLen = seg.Magnitude;
                if (segLen > 4f)
                {
                    SimVec3 segDir = seg / segLen;
                    SimVec3 right = new SimVec3(segDir.Z, 0f, -segDir.X);
                    int oppFirst = FirstId(Opponent(r.Team));
                    float bestLaneScore = float.NegativeInfinity;
                    float bestOff = 0f;
                    for (int li = 0; li < 5; li++)
                    {
                        float off = li == 0 ? 0f : (li == 1 ? 1.25f : (li == 2 ? -1.25f : (li == 3 ? 2.25f : -2.25f)));
                        SimVec3 cand = roughTarget + right * off;
                        if (SimMath.Abs(cand.X) > _cfg.Pitch.HalfWidth - 1.5f) continue;
                        SimVec3 cSeg = cand - fromBall;
                        float cLen = cSeg.Magnitude;
                        if (cLen < 3f) continue;
                        SimVec3 cDir = cSeg / cLen;
                        SimVec3 cRight = new SimVec3(cDir.Z, 0f, -cDir.X);
                        float minClearance = 5f;
                        for (int o = oppFirst; o < oppFirst + MatchSetup.PlayersPerTeam; o++)
                        {
                            if (_s.Players[o].SentOff) continue;
                            SimVec3 rel = _s.Players[o].Position.Flat - fromBall;
                            float along = SimVec3.Dot(rel, cDir);
                            if (along <= 1.2f || along >= cLen - 1.5f) continue;
                            float perp = SimMath.Abs(SimVec3.Dot(rel, cRight));
                            if (perp < minClearance) minClearance = perp;
                        }
                        if (li == 0 && minClearance >= 1.9f) { bestOff = 0f; break; }
                        float reachCost = SimMath.Abs(off) * 0.28f;
                        float laneScore = SimMath.Min(minClearance, 3.2f) - reachCost;
                        if (laneScore > bestLaneScore)
                        {
                            bestLaneScore = laneScore;
                            bestOff = off;
                        }
                    }
                    if (SimMath.Abs(bestOff) > 0.05f)
                        extra += right * bestOff;
                }
            }

            const float maxT = 6f;
            float lo = 0f, glo = LeadResidual(r.Position, vel, extra, 0f, act, style, power, throwIn, out SimVec3 lead);
            if (glo <= 0f || vel.SqrMagnitude < 1e-4f) return lead; // static receiver: the first point is exact

            // Fixed-point guess, then bracket.
            float hi = SimMath.Min(maxT, glo);
            float ghi = LeadResidual(r.Position, vel, extra, hi, act, style, power, throwIn, out lead);
            while (ghi > 0f && hi < maxT)
            {
                lo = hi; glo = ghi;
                hi = SimMath.Min(maxT, hi + SimMath.Max(ghi, 0.5f));
                ghi = LeadResidual(r.Position, vel, extra, hi, act, style, power, throwIn, out lead);
            }

            if (ghi > 0f) return lead; // cannot catch him inside the search window

            int side = 0;
            for (int i = 0; i < 8 && hi - lo > 0.01f; i++)
            {
                float t = (lo * ghi - hi * glo) / (ghi - glo);
                float g = LeadResidual(r.Position, vel, extra, t, act, style, power, throwIn, out lead);
                if (SimMath.Abs(g) < 0.005f) return lead;
                if (g > 0f)
                {
                    lo = t; glo = g;
                    if (side == 1) ghi *= 0.5f;
                    side = 1;
                }
                else
                {
                    hi = t; ghi = g;
                    if (side == -1) glo *= 0.5f;
                    side = -1;
                }
            }

            LeadResidual(r.Position, vel, extra, hi, act, style, power, throwIn, out lead);
            return lead;
        }

        /// <summary>Flight time to the receiver's lead point at time t, minus t (positive: the ball is late).</summary>
        private float LeadResidual(SimVec3 pos, SimVec3 vel, SimVec3 extra, float t, IntentAction act, KickStyle style,
            float power, bool throwIn, out SimVec3 lead)
        {
            SimVec3 p = pos + vel * t + extra;
            float mx = _cfg.Pitch.HalfWidth - 5.2f;
            float mz = _cfg.Pitch.HalfLength - 1.4f;
            lead = new SimVec3(SimMath.Clamp(p.X, -mx, mx), 0f, SimMath.Clamp(p.Z, -mz, mz));
            float d = SimMath.FlatDistance(lead, _s.Ball.Position);
            return KickSolver.PassFlightTime(act, style, power, d, throwIn, _cfg.Actions, _cfg.Ball) - t;
        }

        private void StepSlide(ref SimPlayer p, float dt)
        {
            if (_s.Tick >= p.StateEndTick)
            {
                p.ActionState = SimPlayerActionState.Grounded;
                p.PendingAction = IntentAction.None;
                p.StateEndTick = _s.Tick + _cfg.SecondsToTicks(_cfg.Actions.SlideGroundTime);
                p.Velocity = SimVec3.Zero;
                return;
            }

            // Friction slows the slide linearly to about a third of its entry speed.
            float decel = _cfg.Actions.SlideSpeed / (_cfg.Actions.SlideDuration * 1.5f);
            float speed = SimMath.Max(0f, p.Speed - decel * dt);
            p.Velocity = p.PendingAim * speed;
            p.Position = new SimVec3(p.Position.X + p.Velocity.X * dt, 0f, p.Position.Z + p.Velocity.Z * dt);
            ClampToArea(ref p);
        }

        private void TrySlideContact(int id)
        {
            ref SimPlayer t = ref _s.Players[id];
            var ac = _cfg.Actions;
            float ballDist = SimMath.FlatDistance(t.Position, _s.Ball.Position);
            bool ballLow = _s.Ball.Position.Y < 0.6f;
            int carrier = _s.Owner >= 0 && TeamOf(_s.Owner) != t.Team ? _s.Owner : -1;

            if (carrier >= 0)
            {
                float carrierDist = SimMath.FlatDistance(t.Position, _s.Players[carrier].Position);
                bool behind = FromBehind(id, carrier);
                float approachDot = ApproachDot(id, carrier);
                // Law 12: sliding through the carrier's legs from behind before reaching the ball is almost always a foul,
                // except a rare clean wrap-around hook-slide (~6-8%) by a skilled tackler reaching around the ball.
                bool cleanHook = behind && ballDist <= ac.SlideTackleRange && ballLow
                                 && _s.Rng.NextFloat() < (0.025f + 0.035f * SimPlayerAttributes.N(AttributesOf(id).SlidingTackle));
                if (behind && !cleanHook && carrierDist <= ballDist + 0.12f && carrierDist < 1.15f)
                {
                    t.PendingAction = IntentAction.None;
                    Emit(MatchEventType.Tackle, id, carrier, t.Team, t.Position, detail: 0, action: IntentAction.SlideTackle);
                    CommitFoul(id, carrier, true, true);
                }
                else if (ballDist <= ac.SlideTackleRange && ballLow)
                {
                    ResolveTackle(id, true, cleanHook);
                    t.PendingAction = IntentAction.None;
                }
                else if (carrierDist < 0.85f)
                {
                    // Took the man, not the ball.
                    t.PendingAction = IntentAction.None;
                    Emit(MatchEventType.Tackle, id, carrier, t.Team, t.Position, detail: 0, action: IntentAction.SlideTackle);
                    CommitFoul(id, carrier, true, behind);
                }

                return;
            }

            if (_s.Owner < 0 && ballLow && ballDist <= ac.SlideTackleRange && _s.Tick >= t.ControlBlockedUntilTick)
            {
                // Loose ball: poke it along the slide.
                t.PendingAction = IntentAction.None;
                SimVec3 v = t.PendingAim * (6f + 4f * _s.Rng.NextFloat());
                SetBallLoose(v, id);
                Emit(MatchEventType.Tackle, id, -1, t.Team, t.Position, detail: 1, action: IntentAction.SlideTackle);
            }
        }

        private float ApproachDot(int tackler, int carrier)
        {
            SimVec3 rel = (_s.Players[tackler].Position - _s.Players[carrier].Position).Flat;
            if (rel.SqrMagnitude < 1e-6f) return 1f;
            return SimVec3.Dot(_s.Players[carrier].FacingDir, rel.Normalized);
        }

        private bool FromBehind(int tackler, int carrier) => ApproachDot(tackler, carrier) < -0.35f;

        /// <summary>
        /// Law 12: opponents standing on the keeper cannot take a ball he releases from his hands (without this, a
        /// player at his elbow picks up every throw, punt and drop-kick at the release point).
        /// </summary>
        private void ProtectKeeperRelease(SimTeam keeperTeam, SimVec3 releasePoint)
        {
            var ac = _cfg.Actions;
            int until = _s.Tick + _cfg.SecondsToTicks(ac.GkReleaseProtectSeconds);
            SimTeam opp = Opponent(keeperTeam);
            int first = FirstId(opp);
            for (int j = first; j < first + MatchSetup.PlayersPerTeam; j++)
            {
                ref SimPlayer o = ref _s.Players[j];
                if (o.SentOff || SimMath.FlatDistance(o.Position, releasePoint) > ac.GkReleaseProtectRadius) continue;
                if (o.ControlBlockedUntilTick < until) o.ControlBlockedUntilTick = until;
            }
        }

        /// <summary>Standing or sliding tackle resolution against the current carrier.</summary>
        private void ResolveTackle(int id, bool slide, bool cleanHookSlide = false)
        {
            ref SimPlayer t = ref _s.Players[id];
            var ac = _cfg.Actions;
            IntentAction act = slide ? IntentAction.SlideTackle : IntentAction.Tackle;
            int carrier = _s.Owner >= 0 && TeamOf(_s.Owner) != t.Team && !_s.KeeperHolding ? _s.Owner : -1;
            float ballDist = SimMath.FlatDistance(t.Position, _s.Ball.Position);
            float range = slide ? ac.SlideTackleRange : ac.StandingTackleRange;

            if (carrier < 0 || ballDist > range || SimMath.FlatDistance(t.Position, _s.Players[carrier].Position) > range + 0.4f)
            {
                if (!slide)
                {
                    t.ActionState = SimPlayerActionState.Recovery;
                    t.StateEndTick = _s.Tick + _cfg.SecondsToTicks(ac.TackleMissStagger);
                }

                Emit(MatchEventType.Tackle, id, carrier, t.Team, t.Position, detail: 0, action: act);
                return;
            }

            SimPlayerAttributes ta = AttributesOf(id);
            SimPlayerAttributes ca = AttributesOf(carrier);
            ref SimPlayer c = ref _s.Players[carrier];
            float approachDot = ApproachDot(id, carrier);
            bool behind = approachDot < -0.35f;
            bool sideOn = !behind && approachDot < 0.45f;
            float closeSpeed = (t.Velocity - c.Velocity).Flat.Magnitude;
            float skill = slide ? ta.SlidingTackle : ta.StandingTackle;
            float z = (skill - (0.6f * ca.Dribbling + 0.4f * ca.BallControl)) / ac.TackleSkillScale + ac.TackleStandingBaseLogit;
            if (!slide && t.Jockeying) z += ac.JockeyTackleBonus;
            if (c.Shielding)
            {
                // Leverage-based shielding: strongest when the carrier keeps his body between the tackler and the ball.
                SimVec3 carrierToBall = (_s.Ball.Position - c.Position).Flat;
                SimVec3 carrierToTackler = (t.Position - c.Position).Flat;
                float leverage = 1f;
                if (carrierToBall.SqrMagnitude > 1e-4f && carrierToTackler.SqrMagnitude > 1e-4f)
                {
                    float align = SimVec3.Dot(carrierToBall.Normalized, carrierToTackler.Normalized);
                    leverage = SimMath.Lerp(ac.ShieldLeverageMax, ac.ShieldLeverageMin, (align + 1f) * 0.5f);
                }
                float balStr = 0.65f * SimPlayerAttributes.N(ca.Strength) + 0.35f * SimPlayerAttributes.N(ca.Balance);
                float physicalPower = SimMath.Clamp01((balStr - 0.38f) / 0.54f);
                z -= ac.ShieldTackleMalus * (0.10f + 1.65f * physicalPower) * leverage;
            }
            if (c.ActionState == SimPlayerActionState.Skill) z -= SkillMoveCatalog.Get(c.Skill).TackleEvasion * 3.10f;
            if (_s.Tick < t.WrongFootedUntilTick || _s.Tick < t.OffBalanceUntilTick) z -= ac.WrongFootTackleMalus;
            // Approach-angle & closing-speed contrast: front-on standing challenges are cleanest; sliding carries
            // higher commitment risk/reward; challenges through the back are overwhelmingly fouls.
            if (behind && !cleanHookSlide) z -= 1.35f;
            else if (sideOn) z += 0.18f;
            else z += 0.22f;
            z -= 0.65f * (ballDist / range);
            if (slide) z -= 0.18f;
            float pWin = SimMath.Logistic(z);
            bool won = cleanHookSlide || (_s.Rng.NextFloat() < pWin);
            float aggression = 0.1f * SimPlayerAttributes.N(ta.Aggression);
            float angleFoulMul = (sideOn ? ac.TackleSideFoulMul : 1.0f) * (1f + 0.18f * SimMath.Clamp01((closeSpeed - 3.5f) / 4.5f));
            float baseFoul = (slide ? ac.FoulBaseSlide : ac.FoulBaseStanding) * angleFoulMul;
            // Approach-angle & leverage-dependent shielding foul scaling: tackling through the back/side arms of a
            // stronger shielding carrier draws realistic fouls (~14-16% strong vs ~5% weak), while clean ball-side
            // front challenges do not create foul-farming.
            float shieldFoulScale = 1f;
            if (c.Shielding)
            {
                float carrierStr = 0.65f * SimPlayerAttributes.N(ca.Strength) + 0.35f * SimPlayerAttributes.N(ca.Balance);
                float tacklerStr = 0.65f * SimPlayerAttributes.N(ta.Strength) + 0.35f * SimPlayerAttributes.N(ta.Balance);
                float strDiff = SimMath.Clamp01(0.5f + (carrierStr - tacklerStr) * 1.55f);
                float angleFactor = behind ? 1.55f : (sideOn ? 1.15f : 0.45f);
                shieldFoulScale = SimMath.Lerp(ac.ShieldContactFoulScale * 0.45f, ac.ShieldContactFoulScale * 1.45f, strDiff) * angleFactor;
            }

            if (won)
            {
                float behindMul = slide ? 0.92f : ac.TackleBehindStandFoulMul;
                float wonScale = (!slide && !behind && !sideOn) ? ac.TackleFrontWonFoulScale
                    : (slide && !behind && !sideOn ? ac.TackleFrontSlideWonFoulScale
                    : (!slide && sideOn ? ac.TackleSideWonFoulScale : ac.TackleWonFoulScale));
                float pFoul = cleanHookSlide ? 0f : (baseFoul * wonScale + (behind ? ac.FoulFromBehind * behindMul : 0f)) * shieldFoulScale;
                if (_s.Rng.NextFloat() < pFoul)
                {
                    Emit(MatchEventType.Tackle, id, carrier, t.Team, t.Position, detail: 1, action: act);
                    CommitFoul(id, carrier, slide, behind);
                    return;
                }

                c.ActionState = SimPlayerActionState.Recovery;
                c.StateEndTick = _s.Tick + _cfg.SecondsToTicks(ac.TackledStagger);
                c.Skill = SkillMoveKind.None;
                c.ControlBlockedUntilTick = _s.Tick + _cfg.SecondsToTicks(ac.LostTackleControlCooldown);
                Emit(MatchEventType.Tackle, id, carrier, t.Team, t.Position, detail: 1, action: act);
                TackleBodyOutcome(carrier, id, slide, ca);

                bool keep = !slide && _s.Rng.NextFloat() < 0.45f + 0.4f * SimPlayerAttributes.N(ta.StandingTackle);
                if (keep)
                {
                    _s.Ball.Position = new SimVec3(t.Position.X, _cfg.Ball.Radius, t.Position.Z) + t.FacingDir * 0.4f;
                    _s.Ball.Velocity = t.Velocity.Flat;
                    _s.Ball.ClearKnuckle();
                    _s.Ball.Spin = BallIntegrator.RollingSpin(_s.Ball.Velocity, _cfg.Ball.Radius, 0f);
                    _s.Ball.Grounded = true;
                    GainPossession(id, false);
                }
                else
                {
                    SimVec3 dir = slide ? t.PendingAim : SimMath.RotateY(t.FacingDir, _s.Rng.Range(-1.1f, 1.1f));
                    // Near the touchline, defenders poke loose balls slightly infield instead of launching them out for throw-ins.
                    if (SimMath.Abs(t.Position.X) > _cfg.Pitch.HalfWidth - 9.0f && dir.X * t.Position.X > 0f)
                        dir = new SimVec3(-dir.X * 0.55f, 0f, dir.Z).Normalized;
                    SetBallLoose(dir * (2.6f + 3.2f * _s.Rng.NextFloat()), id);
                }

                return;
            }

            float carrierDist = SimMath.FlatDistance(t.Position, c.Position);
            bool clippedMan = carrierDist <= 0.92f;
            float slideFrontMissScale = (slide && !behind && !sideOn) ? ac.TackleFrontSlideMissFoulScale : 1.0f;
            float pMissFoul = !clippedMan && !c.Shielding
                ? baseFoul * 0.25f * slideFrontMissScale
                : (baseFoul + ac.FoulOnMissedBall * 0.5f + (behind ? ac.FoulFromBehind : 0f) + aggression) * shieldFoulScale * slideFrontMissScale;
            if (_s.Rng.NextFloat() < pMissFoul)
            {
                Emit(MatchEventType.Tackle, id, carrier, t.Team, t.Position, detail: 0, action: act);
                CommitFoul(id, carrier, slide, behind);
                return;
            }

            if (!slide)
            {
                // Recovery stagger scales slightly with closing lunge speed so reckless lunges pay a heavier penalty.
                float lungeScale = 1f + 0.25f * SimMath.Clamp01((closeSpeed - 3.5f) / 5.0f);
                t.ActionState = SimPlayerActionState.Recovery;
                t.StateEndTick = _s.Tick + _cfg.SecondsToTicks(ac.TackleMissStagger * lungeScale);
            }

            Emit(MatchEventType.Tackle, id, carrier, t.Team, t.Position, detail: 0, action: act);
        }

        private void SetBallLoose(SimVec3 flatVelocity, int toucher)
        {
            _s.Ball.Position = new SimVec3(_s.Ball.Position.X, _cfg.Ball.Radius, _s.Ball.Position.Z);
            _s.Ball.Velocity = flatVelocity.Flat;
            _s.Ball.ClearKnuckle();
            _s.Ball.Spin = BallIntegrator.RollingSpin(_s.Ball.Velocity, _cfg.Ball.Radius, 0f);
            _s.Ball.Grounded = true;
            _s.Owner = -1;
            _s.KeeperHolding = false;
            _s.PassLive = false;
            _s.ShotLive = false;
            _s.LastTouchPlayer = toucher;
            _s.LastTouchTeam = TeamOf(toucher);
            _s.Players[toucher].ControlBlockedUntilTick = _s.Tick + _cfg.SecondsToTicks(0.15f);
            NoteTouch(toucher);
            ClearOffside();
        }

        /// <summary>
        /// Bookkeeping for any touch other than a kick: an indirect restart has now been touched, and a penalty in
        /// progress ends unless the toucher is the defending goalkeeper (a parry keeps it alive: it can still go in).
        /// </summary>
        private void NoteTouch(int id)
        {
            _s.IndirectRestartLive = false;
            if (_s.PenaltyKicker >= 0 && id != KeeperId(Opponent(TeamOf(_s.PenaltyKicker)))) _s.PenaltyKicker = -1;
        }

        /// <summary>
        /// Resolves a contested aerial duel ONCE per aerial window when an opponent is within
        /// <see cref="SimActionConfig.AerialDuelReach"/> of the high ball. Models peak vertical reach
        /// (Height + JumpHeight(Strength/Balance/Heading) + run-up momentum), timing, and fatigue.
        /// Losers are marked off-balance and skipped on subsequent ticks to prevent double-resolution bugs.
        /// </summary>
        private bool ResolveAerialContest(int id)
        {
            var ac = _cfg.Actions;
            ref SimPlayer me = ref _s.Players[id];
            // Single-resolution latch per aerial flight (KickSerial): never both heading, never neither heading.
            if (_s.AerialContestKickSerial == _s.KickSerial)
                return _s.AerialContestWinner == id;
            if (_s.Tick < me.OffBalanceUntilTick) return false;
            SimTeam opp = Opponent(me.Team);
            int first = FirstId(opp);
            int bestOpp = -1;
            float bestOppDist = ac.AerialDuelReach;
            for (int j = first; j < first + MatchSetup.PlayersPerTeam; j++)
            {
                ref SimPlayer o = ref _s.Players[j];
                if (o.SentOff || o.ActionState == SimPlayerActionState.Grounded || o.ActionState == SimPlayerActionState.Sliding
                    || _s.Tick < o.OffBalanceUntilTick) continue;
                float d = SimMath.FlatDistance(o.Position, _s.Ball.Position);
                if (d < bestOppDist) { bestOppDist = d; bestOpp = j; }
            }
            if (bestOpp < 0)
            {
                _s.AerialContestKickSerial = _s.KickSerial;
                _s.AerialContestWinner = id;
                return true;
            }

            float myScore = AerialScore(id, SimMath.FlatDistance(me.Position, _s.Ball.Position));
            float oppScore = AerialScore(bestOpp, bestOppDist);
            // Symmetric evaluation order for equal-attribute aerial contests (zero player-ID / side bias).
            bool flipOrder = id > bestOpp;
            float diff = flipOrder ? (oppScore - myScore) : (myScore - oppScore);
            float pFirst = SimMath.Logistic(diff * ac.AerialDuelLogisticSlope);
            bool firstWins = _s.Rng.NextFloat() < pFirst;
            bool won = flipOrder ? !firstWins : firstWins;
            int loser = won ? bestOpp : id;
            int winner = won ? id : bestOpp;
            _s.AerialContestKickSerial = _s.KickSerial;
            _s.AerialContestWinner = winner;
            _s.Players[loser].OffBalanceUntilTick = _s.Tick + _cfg.SecondsToTicks(0.45f);
            Emit(MatchEventType.BodyContact, loser, winner, TeamOf(loser), _s.Players[loser].Position, 2.5f, 1.5f, 1);
            return won;
        }

        private float AerialScore(int id, float distToBall)
        {
            var ac = _cfg.Actions;
            SimPlayerAttributes a = AttributesOf(id);
            ref SimPlayer p = ref _s.Players[id];
            float jumpSkill = 0.5f * SimPlayerAttributes.N(a.Strength) + 0.5f * SimPlayerAttributes.N(a.Balance);
            float runUp = SimMath.Min(p.Speed, 7f) * ac.AerialRunupBonusPerMs;
            float peakReachM = a.Height + ac.AerialJumpBaseMetres + ac.AerialJumpSkillRangeMetres * jumpSkill + runUp;
            float reachNorm = SimMath.Clamp01((peakReachM - 2.05f) / 0.85f);
            float fatigue = 0.85f + 0.15f * SimMath.Clamp01(p.Stamina);
            float timingProx = 1f - SimMath.Clamp01(distToBall / ac.AerialDuelReach);
            float core = ac.AerialReachWeight * reachNorm
                         + ac.AerialHeadingWeight * SimPlayerAttributes.N(a.Heading)
                         + ac.AerialStrengthWeight * SimPlayerAttributes.N(a.Strength)
                         + ac.AerialBalanceWeight * SimPlayerAttributes.N(a.Balance);
            return core * fatigue + ac.AerialTimingWeight * timingProx;
        }
    }
}
