namespace OpenFifa.Core
{
    /// <summary>
    /// Skill moves: a carrier commits to a scripted body-and-ball sequence (<see cref="SkillMoveCatalog"/>). The body
    /// follows the move's path, the ball is carried on the foot (it is steered every tick, never teleported), the fake
    /// may wrong-foot defenders, and the move ends with a release touch onto the exit heading.
    /// </summary>
    public sealed partial class MatchSim
    {
        /// <summary>Starts a skill move for the carrier, gated by his star rating. False if he cannot do one now.</summary>
        private bool TryStartSkill(ref SimPlayer p, PlayerIntent intent)
        {
            var ac = _cfg.Actions;
            if (!ac.SkillMovesEnabled || _s.Tick < p.NextSkillTick) return false;
            if (_s.Phase != SimMatchPhase.InPlay || _s.Owner != p.Id || _s.KeeperHolding) return false;
            SimPlayerAttributes a = AttributesOf(p.Id);
            if (a.IsGoalkeeper) return false;
            SimVec3 toBall = (_s.Ball.Position - p.Position).Flat;
            if (toBall.Magnitude > ac.SkillStartReach || _s.Ball.Position.Y > 0.5f) return false;

            SkillMoveKind kind = SkillMoveCatalog.Gate(intent.Skill, a.SkillMoves);
            if (kind == SkillMoveKind.None) return false;
            SkillMoveProfile prof = SkillMoveCatalog.Get(kind);

            float entryYaw = p.Speed > 0.5f ? SimMath.Yaw(p.Velocity.Flat) : p.Facing;
            SimVec3 aim = intent.Aim.Flat;
            float side;
            if (aim.SqrMagnitude > 1e-4f)
            {
                float rel = SimMath.DeltaAngle(p.Facing, SimMath.Yaw(aim));
                side = SimMath.Abs(rel) < 1e-3f ? DefaultSkillSide(a) : SimMath.Sign(rel);
            }
            else
            {
                side = DefaultSkillSide(a);
            }

            float pressure = PressureOn(p.Id);
            float q = 0.50f * SimPlayerAttributes.N(a.Dribbling) + 0.25f * SimPlayerAttributes.N(a.Agility)
                      + 0.25f * SimPlayerAttributes.N(a.BallControl)
                      + 0.04f * (SimMath.Clamp(a.SkillMoves, 1, 5) - prof.RequiredStars)
                      - 0.20f * pressure * (1f - SimPlayerAttributes.N(a.Composure))
                      + 0.06f * _s.Rng.NextGaussian();

            p.ActionState = SimPlayerActionState.Skill;
            p.Skill = kind;
            p.SkillStartTick = _s.Tick;
            p.StateEndTick = _s.Tick + SimMath.Clamp(_cfg.SecondsToTicks(prof.Duration), 2, 1000);
            p.SkillEntryYaw = entryYaw;
            p.SkillExitYaw = entryYaw + side * prof.ExitAngleDeg * SimMath.Deg2Rad;
            p.SkillEntryFacing = p.Facing;
            p.SkillEntrySpeed = p.Speed;
            p.SkillBallFrom = toBall;
            p.SkillQuality = SimMath.Clamp01(q);
            p.Jockeying = false;
            p.Shielding = false;
            Emit(MatchEventType.SkillMove, p.Id, -1, p.Team, p.Position, prof.Duration, p.SkillQuality, (int)kind,
                IntentAction.SkillMove);
            return true;
        }

        /// <summary>No side given: go toward the stronger foot's outside (a right-footer drops the left shoulder, goes right).</summary>
        private static float DefaultSkillSide(SimPlayerAttributes a) => a.PreferredFoot == SimFoot.Left ? -1f : 1f;

        /// <summary>Exit side of the move in progress: +1 right of the entry heading, -1 left.</summary>
        private static float SkillSide(in SimPlayer p) => SimMath.Sign(p.SkillExitYaw - p.SkillEntryYaw);

        private static float Smooth(float u)
        {
            u = SimMath.Clamp01(u);
            return u * u * (3f - 2f * u);
        }

        /// <summary>Advances one tick of the move: body path, facing, the fake and the carried ball.</summary>
        private void StepSkill(int id, float dt)
        {
            ref SimPlayer p = ref _s.Players[id];
            var ac = _cfg.Actions;
            if (_s.Owner != id || _s.Phase != SimMatchPhase.InPlay)
            {
                // Lost the ball (poked away, out of play): abandon the move.
                p.ActionState = SimPlayerActionState.Recovery;
                p.StateEndTick = _s.Tick + _cfg.SecondsToTicks(0.15f);
                p.Skill = SkillMoveKind.None;
                p.NextSkillTick = _s.Tick + _cfg.SecondsToTicks(ac.SkillCooldown);
                return;
            }

            SkillMoveProfile prof = SkillMoveCatalog.Get(p.Skill);
            SimPlayerAttributes a = AttributesOf(id);
            int total = SimMath.Clamp(p.StateEndTick - p.SkillStartTick, 1, 100000);
            int k = _s.Tick - p.SkillStartTick;
            float u = SimMath.Clamp01(k / (float)total);
            float side = SkillSide(p);

            // Body path: hold the entry heading while setting the move up, then swing onto the exit and burst.
            float turnU = Smooth((u - prof.TurnStart) / SimMath.Max(1e-3f, 1f - prof.TurnStart));
            float heading = p.SkillEntryYaw + (p.SkillExitYaw - p.SkillEntryYaw) * turnU;
            float setup = p.SkillEntrySpeed * prof.SetupSpeedFactor;
            float exit = PlayerKinematics.SprintSpeed(a, _cfg.Kinematics, p.Stamina) * prof.ExitSpeedFraction
                         * (0.85f + 0.15f * SimPlayerAttributes.N(a.Acceleration));
            float speed = u < prof.TurnStart
                ? SimMath.Lerp(p.SkillEntrySpeed, setup, u / SimMath.Max(1e-3f, prof.TurnStart))
                : SimMath.Lerp(setup, exit, turnU);
            SimVec3 vel = SimMath.FromYaw(heading) * speed;

            float sway = 0f;
            if (prof.HasFake && u < prof.FakeAt)
            {
                // Selling the fake: the hips and shoulders dip toward the other side.
                sway = SimMath.SinDeterministic(SimMath.Pi * u / prof.FakeAt);
                vel += SimMath.FromYaw(p.SkillEntryYaw - side * 1.5707964f) * (0.9f * sway);
            }

            p.Velocity = vel;
            p.Position = new SimVec3(p.Position.X + vel.X * dt, 0f, p.Position.Z + vel.Z * dt);
            DrainSkillStamina(ref p, a, speed, dt);
            ClampToArea(ref p);

            if (prof.KeepFacing)
            {
                p.Facing = p.SkillEntryFacing;
            }
            else
            {
                float spin = side * prof.SpinTurns * 6.2831853f * turnU;
                float swing = (p.SkillExitYaw - p.SkillEntryYaw) * turnU;
                p.Facing = SimMath.WrapAngle(p.SkillEntryFacing + swing + spin - side * 0.35f * sway);
            }

            if (prof.HasFake && k == SimMath.Clamp((int)(prof.FakeAt * total + 0.5f), 1, total - 1)) SellFake(id);

            // The ball rides the foot from where it was to the exit lead, steered by velocity so the integrator and the
            // ball-vs-body collisions see a continuous path.
            if (_s.Tick >= p.StateEndTick)
            {
                ReleaseSkill(id);
                return;
            }

            float bu = Smooth((k + 1) / (float)total);
            SimVec3 off = p.SkillBallFrom * (1f - bu) + SimMath.FromYaw(p.SkillExitYaw) * (prof.BallLead * bu);
            SimVec3 target = p.Position + vel * dt + off;
            float r = _cfg.Ball.Radius;
            SimVec3 bv = ((target - _s.Ball.Position) / dt).Flat;
            bv = SimVec3.ClampMagnitude(bv, speed + 6f);
            _s.Ball.Position = new SimVec3(_s.Ball.Position.X, r, _s.Ball.Position.Z);
            _s.Ball.Velocity = bv;
            _s.Ball.Spin = BallIntegrator.RollingSpin(bv, r, 0f);
            _s.Ball.Grounded = true;
            _s.Ball.ClearKnuckle();
            _s.LastTouchPlayer = id;
            _s.LastTouchTeam = p.Team;
        }

        /// <summary>End of the move: a release touch onto the exit heading. A poor move is a heavy, wayward touch.</summary>
        private void ReleaseSkill(int id)
        {
            ref SimPlayer p = ref _s.Players[id];
            var ac = _cfg.Actions;
            SkillMoveProfile prof = SkillMoveCatalog.Get(p.Skill);
            float miss = 1f - p.SkillQuality;
            float err = _s.Rng.NextGaussian() * miss * ac.SkillReleaseErrorDeg * SimMath.Deg2Rad;
            float exitYaw = SimMath.WrapAngle(p.SkillExitYaw);
            SimVec3 dir = SimMath.FromYaw(exitYaw + err);
            float botch = miss * miss * ac.SkillBotchLead;
            float speed = SimMath.Min(p.Speed + prof.ReleasePush + 2f * botch, p.Speed + ac.MaxTouchSpeedOverPlayer + 2f * botch);
            SimVec3 v = dir * speed;
            float r = _cfg.Ball.Radius;
            if (prof.ReleaseLift > 0f)
            {
                _s.Ball.Position = new SimVec3(_s.Ball.Position.X, r + 0.05f, _s.Ball.Position.Z);
                _s.Ball.Velocity = new SimVec3(v.X, prof.ReleaseLift, v.Z);
                SimVec3 rightAxis = SimVec3.Cross(SimVec3.Up, dir);
                _s.Ball.Spin = rightAxis * -8f;
                _s.Ball.Grounded = false;
            }
            else
            {
                _s.Ball.Position = new SimVec3(_s.Ball.Position.X, r, _s.Ball.Position.Z);
                _s.Ball.Velocity = v;
                _s.Ball.Spin = BallIntegrator.RollingSpin(v, r, 0f);
                _s.Ball.Grounded = true;
            }
            _s.Ball.ClearKnuckle();
            _s.LastTouchPlayer = id;
            _s.LastTouchTeam = p.Team;

            p.ActionState = SimPlayerActionState.Free;
            p.Skill = SkillMoveKind.None;
            p.SkillExitYaw = exitYaw;
            p.NextSkillTick = _s.Tick + _cfg.SecondsToTicks(ac.SkillCooldown);
            p.NextTouchTick = _s.Tick + SimMath.Clamp(_cfg.SecondsToTicks(ac.SkillReleaseTouchGap), 1, 1000);
            p.LastTouchTick = _s.Tick;
            p.LastTouchYaw = exitYaw;
            Emit(MatchEventType.DribbleTouch, id, -1, p.Team, _s.Ball.Position, speed, p.SkillQuality);
        }

        /// <summary>
        /// The fake frame: each nearby defender in front of or beside the carrier reads it or bites. A biter is
        /// wrong-footed: he lunges toward the fake and turns and accelerates sluggishly for a moment. Defenders are
        /// tested in id order with the seeded RNG, so replays match.
        /// </summary>
        private void SellFake(int id)
        {
            ref SimPlayer c = ref _s.Players[id];
            var ac = _cfg.Actions;
            SkillMoveProfile prof = SkillMoveCatalog.Get(c.Skill);
            SimPlayerAttributes ca = AttributesOf(id);
            float side = SkillSide(c);
            SimVec3 entry = SimMath.FromYaw(c.SkillEntryYaw);
            float sell = 0.5f * ca.Dribbling + 0.3f * ca.Agility + 0.2f * ca.Balance + 6f * (SimMath.Clamp(ca.SkillMoves, 1, 5) - 2);
            SimTeam opp = Opponent(c.Team);
            int first = FirstId(opp);
            for (int j = first; j < first + MatchSetup.PlayersPerTeam; j++)
            {
                ref SimPlayer d = ref _s.Players[j];
                if (d.SentOff) continue;
                bool lungingTackle = d.ActionState == SimPlayerActionState.WindUp &&
                                     (d.PendingAction == IntentAction.Tackle || d.PendingAction == IntentAction.SlideTackle);
                if (d.ActionState != SimPlayerActionState.Free && d.ActionState != SimPlayerActionState.Recovery && !lungingTackle) continue;
                SimVec3 to = (d.Position - c.Position).Flat;
                float dist = to.Magnitude;
                if (dist > ac.SkillBiteRadius || dist < 1e-3f) continue;
                if (SimVec3.Dot(to / dist, entry) < -0.3f) continue; // behind the carrier: he cannot see the fake

                SimPlayerAttributes da = AttributesOf(j);
                float read = 0.50f * da.Reactions + 0.25f * da.Agility + 0.25f * da.StandingTackle;
                // Config-driven star-, commitment- & defender-awareness-scaled bite logit:
                // defender's actual closing velocity toward the carrier drives commitment; RNG adds perceptual variance.
                SimVec3 towardCarrier = -to / dist;
                float closingSpeed = SimMath.Max(0f, SimVec3.Dot(d.Velocity.Flat, towardCarrier));
                float commitmentBonus = ac.SkillBiteCommitmentScale * SimMath.Clamp01(closingSpeed / 5.5f);
                float starBonus = ac.SkillBiteStarBonus * (prof.RequiredStars - 1);
                float timingBonus = (c.SkillQuality - 0.58f) * ac.SkillBiteTimingScale;
                // Smooth C1 distance falloff (zero piecewise kink at 2.8 m).
                float distFarU = SimMath.Clamp01((dist - 2.3f) / 1.4f);
                float distSmooth = distFarU * distFarU * (3f - 2f * distFarU);
                float distBonus = 0.35f - 0.50f * dist - 1.35f * distSmooth;
                float lungeBonus = lungingTackle ? ac.SkillBiteLungeBonus : 0f;
                float z = ac.SkillBiteBase + ac.SkillBiteFakeScale * prof.FakeStrength + starBonus
                          + (sell - read) / ac.SkillBiteSkillScale + timingBonus + distBonus + commitmentBonus + lungeBonus;
                if (d.Jockeying) z -= ac.SkillBiteJockeyMalus + 1.05f * distSmooth;
                if (_s.Rng.NextFloat() >= SimMath.Logistic(z)) continue;

                float wfMul = c.Skill == SkillMoveKind.FakeShot ? 1.25f : 1.0f;
                d.WrongFootedUntilTick = _s.Tick + _cfg.SecondsToTicks(ac.WrongFootSeconds * wfMul);
                if (lungingTackle)
                {
                    // Lunging blindly into a well-timed feint whiffs cleanly into recovery!
                    d.ActionState = SimPlayerActionState.Recovery;
                    d.PendingAction = IntentAction.None;
                    d.StateEndTick = _s.Tick + _cfg.SecondsToTicks(ac.WrongFootSeconds * 0.75f);
                }
                SimVec3 lunge;
                if (c.Skill == SkillMoveKind.FakeShot || c.Skill == SkillMoveKind.DragBack)
                    lunge = -to / dist; // defender commits forward toward the shot / entry line
                else if (c.Skill == SkillMoveKind.BallRoll)
                    lunge = SimMath.FromYaw(c.SkillEntryYaw - side * 1.15f); // lateral momentum shift opposite roll
                else
                    lunge = SimMath.FromYaw(c.SkillEntryYaw - side * 1.5707964f);
                d.Velocity = d.Velocity.Flat + lunge * ac.WrongFootLunge;
                d.Facing = SimMath.WrapAngle(d.Facing + SimMath.Clamp(SimMath.DeltaAngle(d.Facing, SimMath.Yaw(lunge)), -0.45f, 0.45f));
                Emit(MatchEventType.WrongFooted, j, id, d.Team, d.Position, value: c.SkillQuality, detail: (int)c.Skill);
            }
        }

        /// <summary>A move bursts at sprint pace: uses the exact same live-BiP metabolic stamina law as PlayerKinematics.</summary>
        private void DrainSkillStamina(ref SimPlayer p, SimPlayerAttributes a, float speed, float dt)
        {
            var kc = _cfg.Kinematics;
            float sprint = PlayerKinematics.SprintSpeed(a, kc, p.Stamina);
            p.Sprinting = speed > sprint * kc.JogFraction;
            if (!p.Sprinting) return;
            float measuredBiP = _s.TotalMatchTicks >= 600
                ? (_s.InPlayMatchTicks / (float)_s.TotalMatchTicks)
                : _cfg.ReferenceActivePlayShare;
            float inPlayScale = MatchClock.EffectiveInPlayStaminaScale(_cfg.HalfDurationSeconds, measuredBiP, _cfg.ReferenceActivePlayShare, _cfg.Kinematics);
            float staminaResist = 1.45f - 0.65f * SimPlayerAttributes.N(a.Stamina);
            float glycogenLoad = 1f + 0.68f * SimMath.Clamp01((0.75f - p.Stamina) / 0.75f);
            float drain = kc.SprintDrainPerSecond * staminaResist * glycogenLoad * inPlayScale;
            p.Stamina = SimMath.Clamp01(p.Stamina - drain * dt);
        }

        /// <summary>Turn/acceleration multiplier with smooth C1 recovery ramp over the final 0.15 s of wrong-footing.</summary>
        private float Responsiveness(in SimPlayer p)
        {
            int until = p.WrongFootedUntilTick > p.OffBalanceUntilTick ? p.WrongFootedUntilTick : p.OffBalanceUntilTick;
            int rem = until - _s.Tick;
            if (rem <= 0) return 1f;
            float remSec = rem * _cfg.Dt;
            float u = SimMath.Clamp01(remSec / 0.15f);
            float smooth = u * u * (3f - 2f * u);
            return SimMath.Lerp(1f, _cfg.Actions.WrongFootResponsiveness, smooth);
        }
    }
}
