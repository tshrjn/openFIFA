namespace OpenFifa.Core
{
    /// <summary>Laws of the game: restarts, out of play, goals, fouls and cards, offside, halves.</summary>
    public sealed partial class MatchSim
    {
        private void BeginKickOff(SimTeam team)
        {
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                ref SimPlayer p = ref _s.Players[i];
                if (p.SentOff) continue;
                SimTeam t = TeamOf(i);
                int slot = i - FirstId(t);
                SimVec3 f = (t == SimTeam.Home ? _setup.HomeFormation : _setup.AwayFormation)[slot];
                int sign = AttackSign(t);
                p.Position = new SimVec3(f.X * sign, 0f, f.Z * sign);
                p.Velocity = SimVec3.Zero;
                p.Facing = sign > 0 ? 0f : SimMath.Pi;
                p.ActionState = SimPlayerActionState.Free;
                p.PendingAction = IntentAction.None;
            }

            _s.PendingRestart = RestartType.KickOff;
            _s.RestartTeam = team;
            _s.RestartSpot = SimVec3.Zero;
            SetupRestart();
        }

        /// <summary>Awards a restart: handles Law 12 dead-ball advantage recall, flushes any deferred cautions, and starts the dead-ball pause.</summary>
        private void AwardRestart(RestartType type, SimTeam team, SimVec3 spot, float delay)
        {
            // Law 12: if the ball goes dead during active advantage without benefiting the fouled side (e.g., throw-in
            // or goal kick for the offending side), recall play back to the original foul spot with any pending card!
            if (_s.AdvantageActive && type != RestartType.KickOff && team != _s.AdvantageTeam)
            {
                int offender = _s.AdvantageOffender;
                int victim = _s.AdvantageVictim;
                int card = _s.AdvantageCard;
                bool slide = _s.AdvantageSlide;
                SimVec3 foulSpot = _s.AdvantageSpot;
                SimTeam fouled = _s.AdvantageTeam;
                SimTeam offTeam = Opponent(fouled);
                ClearAdvantage();
                Emit(MatchEventType.Advantage, offender, victim, fouled, foulSpot, detail: 2);
                StopPlayForFoul(offender, victim, offTeam, fouled, foulSpot, card, slide, false, emitFoul: false);
                return;
            }

            // If advantage was active and the fouled team won a favourable stoppage (goal/corner/penalty), flush its card now.
            if (_s.AdvantageActive)
            {
                if (_s.AdvantageCard == 1 && _s.AdvantageOffender >= 0)
                {
                    _s.DeferredCardOffender = _s.AdvantageOffender;
                    _s.DeferredCardVictim = _s.AdvantageVictim;
                    _s.DeferredCardSeverity = 1;
                }
                ClearAdvantage();
            }

            // Flush any deferred caution cleanly at the stoppage (never mid-play).
            FlushDeferredCard();

            float mx = _cfg.Pitch.HalfWidth;
            float mz = _cfg.Pitch.HalfLength;
            spot = new SimVec3(SimMath.Clamp(spot.X, -mx, mx), 0f, SimMath.Clamp(spot.Z, -mz, mz));
            _s.Phase = SimMatchPhase.Stoppage;
            _s.PhaseEndTick = _s.Tick + _cfg.SecondsToTicks(_cfg.EffectiveRestartDelay(type, delay));
            _s.PendingRestart = type;
            _s.RestartTeam = team;
            _s.RestartSpot = spot;
            _s.HalfStoppages++;
            UpdateAddedTime();
            _s.Owner = -1;
            _s.KeeperHolding = false;
            _s.PassLive = false;
            _s.ShotLive = false;
            _s.PossessionTeam = SimTeam.None;
            _s.PenaltyKicker = -1;
            _s.IndirectRestartLive = false;
            ClearOffside();

            MatchEventType ev;
            switch (type)
            {
                case RestartType.ThrowIn: ev = MatchEventType.ThrowIn; break;
                case RestartType.GoalKick: ev = MatchEventType.GoalKick; break;
                case RestartType.Corner: ev = MatchEventType.Corner; break;
                case RestartType.Penalty: ev = MatchEventType.Penalty; break;
                case RestartType.DirectFreeKick:
                case RestartType.IndirectFreeKick: ev = MatchEventType.FreeKick; break;
                default: return;
            }

            Emit(ev, -1, -1, team, spot, detail: (int)type);
        }

        /// <summary>Places the ball and the taker; the restart is taken when the taker's kick reaches contact.</summary>
        private void SetupRestart()
        {
            RestartType type = _s.PendingRestart;
            SimTeam team = _s.RestartTeam;
            if (type == RestartType.KickOff && _s.Phase == SimMatchPhase.Stoppage)
            {
                // After a goal: everyone back to shape (BeginKickOff calls back into here).
                _s.Phase = SimMatchPhase.AwaitingRestart;
                BeginKickOff(team);
                return;
            }

            _s.Phase = SimMatchPhase.AwaitingRestart;
            _s.PhaseEndTick = _s.Tick + _cfg.SecondsToTicks(_cfg.RestartAutoTakeSeconds);
            SimVec3 spot = _s.RestartSpot;
            _s.Ball = SimBall.AtRest(spot, _cfg.Ball.Radius);

            int sign = AttackSign(team);
            int taker = ChooseTaker(type, team, spot);
            _s.RestartTakerId = taker;
            ref SimPlayer tp = ref _s.Players[taker];
            SimVec3 forward = new SimVec3(0f, 0f, sign);
            SimVec3 facing = forward;
            if (type == RestartType.ThrowIn) facing = new SimVec3(-SimMath.Sign(spot.X), 0f, 0f);
            else if (type == RestartType.Corner) facing = (new SimVec3(0f, 0f, sign * (_cfg.Pitch.HalfLength - 11f)) - spot).Flat.Normalized;
            else if (type == RestartType.DirectFreeKick)
            {
                SimVec3 toG = (new SimVec3(0f, 0f, sign * _cfg.Pitch.HalfLength) - spot).Flat;
                if (toG.SqrMagnitude > 1f) facing = toG.Normalized;
            }
            float runUpBack = type == RestartType.Penalty ? _cfg.PenaltyRunUpMetres
                : (type == RestartType.DirectFreeKick ? _cfg.FreeKickRunUpMetres
                : (type == RestartType.Corner ? _cfg.CornerRunUpMetres : _cfg.DefaultRestartRunUpMetres));
            tp.Position = (spot - facing * runUpBack).Flat;
            if (type == RestartType.Corner)
            {
                // Offset taker cleanly behind & outside the corner quadrant so the corner-flag pole never intersects the taker's torso.
                float cSignX = spot.X >= 0f ? 1f : -1f;
                float cSignZ = spot.Z >= 0f ? 1f : -1f;
                tp.Position = new SimVec3(
                    spot.X + cSignX * _cfg.CornerFlagClearanceMetres,
                    0f,
                    spot.Z + cSignZ * _cfg.CornerRunUpMetres);
                facing = (spot - tp.Position).Flat.Normalized;
            }
            if (type == RestartType.ThrowIn) tp.Position = new SimVec3(spot.X + SimMath.Sign(spot.X) * _cfg.ThrowInLineOffsetMetres, 0f, spot.Z);
            if (type == RestartType.KickOff)
            {
                // Place kick-off taker right at the centre spot and a support teammate beside him inside the centre circle.
                tp.Position = new SimVec3(0f, 0f, -sign * _cfg.KickOffTakerOffsetMetres);
                int support = NearestTeammate(taker);
                if (support >= 0 && support != KeeperId(team) && !_s.Players[support].SentOff)
                {
                    _s.Players[support].Position = new SimVec3(_cfg.KickOffSupportOffsetXMetres, 0f, -sign * _cfg.KickOffSupportOffsetZMetres);
                    _s.Players[support].Velocity = SimVec3.Zero;
                    _s.Players[support].Facing = SimMath.Yaw(forward);
                }
            }
            tp.Velocity = SimVec3.Zero;
            tp.Facing = SimMath.Yaw(facing);
            tp.ActionState = SimPlayerActionState.Free;
            tp.PendingAction = IntentAction.None;
            _s.Owner = taker;
            _s.KeeperHolding = false;
            _s.PossessionTeam = team;
            _s.LastTouchPlayer = taker;
            _s.LastTouchTeam = team;

            if (type == RestartType.Penalty)
            {
                SimTeam def = Opponent(team);
                int gk = KeeperId(def);
                if (!_s.Players[gk].SentOff)
                {
                    _s.Players[gk].Position = new SimVec3(0f, 0f, sign * (_cfg.Pitch.HalfLength - 0.3f));
                    _s.Players[gk].Velocity = SimVec3.Zero;
                }
            }
            else if (type == RestartType.DirectFreeKick)
            {
                // Form an authentic 9.15m defensive wall (2-5 players by distance & angle) choosing nearest active outfielders.
                SimVec3 goalCenter = new SimVec3(0f, 0f, sign * _cfg.Pitch.HalfLength);
                SimVec3 toGoal = (goalCenter - spot).Flat;
                float distToGoal = toGoal.Magnitude;
                if (distToGoal > _cfg.FreeKickWallMinGoalDistMetres && distToGoal < _cfg.FreeKickWallMaxGoalDistMetres)
                {
                    SimVec3 dir = toGoal / distToGoal;
                    SimVec3 perp = new SimVec3(-dir.Z, 0f, dir.X);
                    // Slight near-post bias so the wall shields the near post while the keeper has a clear sightline on the open side.
                    float nearPostSign = spot.X >= 0f ? 1f : -1f;
                    SimVec3 wallCenter = spot + dir * (_cfg.RestartDistance + _cfg.FreeKickWallExtraClearanceMetres)
                        + new SimVec3(nearPostSign * _cfg.FreeKickWallNearPostBiasMetres, 0f, 0f);
                    int wallCount = (distToGoal < _cfg.FreeKickWallFivePlayerDistMetres && SimMath.Abs(spot.X) < _cfg.FreeKickWallFivePlayerMaxXMetres) ? 5
                        : distToGoal < _cfg.FreeKickWallFourPlayerDistMetres ? 4
                        : distToGoal < _cfg.FreeKickWallThreePlayerDistMetres ? 3 : 2;
                    SimTeam def = Opponent(team);
                    int dFirst = FirstId(def);
                    int usedMask = 0;
                    for (int placed = 0; placed < wallCount; placed++)
                    {
                        int bestId = -1;
                        float bestCost = float.MaxValue;
                        for (int j = dFirst + 1; j < dFirst + MatchSetup.PlayersPerTeam; j++)
                        {
                            if ((usedMask & (1 << (j - dFirst))) != 0 || _s.Players[j].SentOff) continue;
                            float d = SimMath.FlatDistance(_s.Players[j].Position, wallCenter);
                            // Slight preference for taller players in the wall while remaining proximity-driven.
                            float heightBonus = (AttributesOf(j).Height - 1.75f) * 8f;
                            float cost = d - heightBonus;
                            if (cost < bestCost) { bestCost = cost; bestId = j; }
                        }
                        if (bestId < 0) break;
                        usedMask |= 1 << (bestId - dFirst);
                        ref SimPlayer wp = ref _s.Players[bestId];
                        float offset = (placed - (wallCount - 1) * 0.5f) * _cfg.FreeKickWallSpacingMetres;
                        SimVec3 wPos = wallCenter + perp * offset;
                        wp.Position = new SimVec3(
                            SimMath.Clamp(wPos.X, -_cfg.Pitch.HalfWidth + 1f, _cfg.Pitch.HalfWidth - 1f),
                            0f,
                            SimMath.Clamp(wPos.Z, -_cfg.Pitch.HalfLength + 1f, _cfg.Pitch.HalfLength - 1f));
                        wp.Velocity = SimVec3.Zero;
                        wp.Facing = SimMath.Yaw(-dir);
                    }
                    // IFAB Law 13 (2019+): when 3+ defenders form a wall, ALL attacking players must remain at least 1.0 m
                    // away from every defender in the wall until the ball is in play (config-driven clearance).
                    if (wallCount >= 3)
                    {
                        int aFirst = FirstId(team);
                        float minWallClear = _cfg.FreeKickWallAttackerClearanceMetres;
                        float pushExtra = _cfg.FreeKickWallAttackerPushExtraMetres;
                        for (int j = aFirst + 1; j < aFirst + MatchSetup.PlayersPerTeam; j++)
                        {
                            if (j == taker || _s.Players[j].SentOff) continue;
                            for (int wIdx = dFirst + 1; wIdx < dFirst + MatchSetup.PlayersPerTeam; wIdx++)
                            {
                                if ((usedMask & (1 << (wIdx - dFirst))) == 0) continue;
                                SimVec3 delta = (_s.Players[j].Position - _s.Players[wIdx].Position).Flat;
                                float dd = delta.Magnitude;
                                if (dd < minWallClear)
                                {
                                    SimVec3 pushDir = dd > 1e-3f ? delta / dd : (-dir + perp * (j % 2 == 0 ? 1f : -1f)).Normalized;
                                    SimVec3 pushed = _s.Players[wIdx].Position + pushDir * (minWallClear + pushExtra);
                                    _s.Players[j].Position = new SimVec3(
                                        SimMath.Clamp(pushed.X, -_cfg.Pitch.HalfWidth + 1.5f, _cfg.Pitch.HalfWidth - 1.5f),
                                        0f,
                                        SimMath.Clamp(pushed.Z, -_cfg.Pitch.HalfLength + 1.5f, _cfg.Pitch.HalfLength - 1.5f));
                                    _s.Players[j].Velocity = SimVec3.Zero;
                                }
                            }
                        }
                    }
                    // Position the defending goalkeeper on the open side not covered by the wall (authentic FK set-up).
                    int defGk = KeeperId(def);
                    if (!_s.Players[defGk].SentOff)
                    {
                        float openSideSign = spot.X >= 0f ? -1f : 1f;
                        _s.Players[defGk].Position = new SimVec3(
                            openSideSign * _cfg.FreeKickKeeperOpenSideOffsetMetres,
                            0f,
                            sign * (_cfg.Pitch.HalfLength - 0.65f));
                        _s.Players[defGk].Velocity = SimVec3.Zero;
                        _s.Players[defGk].Facing = SimMath.Yaw(-dir);
                    }
                }
            }
            else if (type == RestartType.Corner)
            {
                // Populate attacking aerial targets (selected by Heading + Height) and defending markers inside the box.
                float boxZ = sign * (_cfg.Pitch.HalfLength - _cfg.CornerBoxDepthInsetMetres);
                float cornerSignX = spot.X >= 0f ? 1f : -1f;
                int aFirst = FirstId(team);
                int aUsed = 0;
                for (int aPlaced = 0; aPlaced < 4; aPlaced++)
                {
                    int bestId = -1;
                    float bestAerial = float.MinValue;
                    for (int j = aFirst + 1; j < aFirst + MatchSetup.PlayersPerTeam; j++)
                    {
                        if (j == taker || (aUsed & (1 << (j - aFirst))) != 0 || _s.Players[j].SentOff) continue;
                        var attr = AttributesOf(j);
                        float aerial = attr.Heading + attr.Height * 45f + attr.Strength * 0.25f;
                        if (aerial > bestAerial) { bestAerial = aerial; bestId = j; }
                    }
                    if (bestId < 0) break;
                    aUsed |= 1 << (bestId - aFirst);
                    float xOff = aPlaced == 0 ? cornerSignX * _cfg.CornerAttackNearX
                        : aPlaced == 1 ? 0f
                        : aPlaced == 2 ? -cornerSignX * _cfg.CornerAttackFarX
                        : cornerSignX * _cfg.CornerAttackEdgeX;
                    float zOff = aPlaced == 1 ? sign * 1.6f : (aPlaced == 3 ? -sign * 4.5f : 0f);
                    _s.Players[bestId].Position = new SimVec3(xOff, 0f, boxZ + zOff);
                    _s.Players[bestId].Velocity = SimVec3.Zero;
                }
                int dFirst = FirstId(Opponent(team));
                int dUsed = 0;
                for (int dPlaced = 0; dPlaced < 4; dPlaced++)
                {
                    int bestId = -1;
                    float bestAerial = float.MinValue;
                    for (int j = dFirst + 1; j < dFirst + MatchSetup.PlayersPerTeam; j++)
                    {
                        if ((dUsed & (1 << (j - dFirst))) != 0 || _s.Players[j].SentOff) continue;
                        var attr = AttributesOf(j);
                        float aerial = attr.Heading + attr.Height * 45f + attr.StandingTackle * 0.30f;
                        if (aerial > bestAerial) { bestAerial = aerial; bestId = j; }
                    }
                    if (bestId < 0) break;
                    dUsed |= 1 << (bestId - dFirst);
                    float xOff = dPlaced == 0 ? cornerSignX * _cfg.CornerDefendNearX
                        : dPlaced == 1 ? 0f
                        : dPlaced == 2 ? -cornerSignX * _cfg.CornerDefendFarX
                        : cornerSignX * _cfg.CornerDefendEdgeX;
                    float zOff = dPlaced == 3 ? -sign * 3.2f : sign * 1.1f;
                    _s.Players[bestId].Position = new SimVec3(xOff, 0f, boxZ + zOff);
                    _s.Players[bestId].Velocity = SimVec3.Zero;
                }
            }

            EnforceRestartPositions();
        }

        private int ChooseTaker(RestartType type, SimTeam team, SimVec3 spot)
        {
            int first = FirstId(team);
            if (type == RestartType.GoalKick && !_s.Players[first].SentOff) return first;
            if (type == RestartType.KickOff)
            {
                int slot = first + SimMath.Clamp(_setup.KickOffTakerSlot, 1, MatchSetup.PlayersPerTeam - 1);
                if (!_s.Players[slot].SentOff) return slot;
            }

            int best = -1;
            float bestD = float.MaxValue;
            for (int j = first; j < first + MatchSetup.PlayersPerTeam; j++)
            {
                if (_s.Players[j].SentOff) continue;
                if (j == first && type != RestartType.DirectFreeKick && type != RestartType.IndirectFreeKick) continue;
                float d = SimMath.FlatDistance(_s.Players[j].Position, spot);
                if (d < bestD) { bestD = d; best = j; }
            }

            return best >= 0 ? best : first;
        }

        /// <summary>Holds opponents 9.15 m off the ball (2 m at throw-ins), and keeps kick-off / penalty shapes.</summary>
        private void EnforceRestartPositions()
        {
            RestartType type = _s.PendingRestart;
            SimTeam team = _s.RestartTeam;
            SimVec3 ball = _s.Ball.Position.Flat;
            float radius = type == RestartType.ThrowIn ? _cfg.ThrowInClearance : _cfg.RestartDistance;
            int sign = AttackSign(team);

            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                ref SimPlayer p = ref _s.Players[i];
                if (p.SentOff || i == _s.RestartTakerId) continue;
                SimVec3 pos = p.Position;

                if (type == RestartType.KickOff)
                {
                    // Own half only.
                    int s = AttackSign(p.Team);
                    if (pos.Z * s > -0.5f) pos = new SimVec3(pos.X, 0f, -0.5f * s);
                }

                if (type == RestartType.Penalty && i != KeeperId(Opponent(team)))
                {
                    float boxLine = _cfg.Pitch.HalfLength - _cfg.Pitch.PenaltyAreaDepth - 1f;
                    if (pos.Z * sign > boxLine) pos = new SimVec3(pos.X, 0f, boxLine * sign);
                }

                // IFAB Law 16: opponents must stay outside the penalty area on goal kicks until the ball is in play.
                if (type == RestartType.GoalKick && p.Team != team)
                {
                    float ownSign = -sign;
                    float boxLine = _cfg.Pitch.HalfLength - _cfg.Pitch.PenaltyAreaDepth - _cfg.GoalKickExclusionMarginMetres;
                    float boxHalfW = _cfg.Pitch.PenaltyAreaWidth * 0.5f + _cfg.GoalKickExclusionMarginMetres;
                    if (pos.Z * ownSign > boxLine && SimMath.Abs(pos.X) < boxHalfW)
                        pos = new SimVec3(pos.X, 0f, boxLine * ownSign);
                }

                bool opponent = p.Team != team;
                if (opponent || type == RestartType.Penalty)
                {
                    SimVec3 rel = (pos - ball).Flat;
                    float d = rel.Magnitude;
                    // Inside the distance, or nudged off the pitch next to it (e.g. by player separation): put back
                    // on the pitch at least the distance away.
                    if (d < radius || (d < radius + 1f && !OnPitch(pos)))
                    {
                        SimVec3 dir = d > 1e-3f ? rel / d : new SimVec3(0f, 0f, -sign);
                        pos = PlaceAtDistance(ball, dir, SimMath.Max(d, radius));
                    }
                }

                if (!pos.Equals(p.Position))
                {
                    p.Position = pos;
                    p.Velocity = SimVec3.Zero;
                }
            }

            // IFAB Law 13 (2019+): continuously maintain >= 1.0 m attacker clearance from any 3+ defender wall until kick.
            if (type == RestartType.DirectFreeKick || type == RestartType.IndirectFreeKick)
            {
                SimVec3 goalCenter = new SimVec3(0f, 0f, sign * _cfg.Pitch.HalfLength);
                SimVec3 toGoal = goalCenter - ball;
                float distToGoal = toGoal.Magnitude;
                if (distToGoal >= _cfg.FreeKickWallMinGoalDistMetres && distToGoal <= _cfg.FreeKickWallMaxGoalDistMetres)
                {
                    SimVec3 dir = toGoal / distToGoal;
                    int dFirst = FirstId(Opponent(team));
                    int wallMask = 0;
                    int wallDefCount = 0;
                    for (int j = dFirst + 1; j < dFirst + MatchSetup.PlayersPerTeam; j++)
                    {
                        if (_s.Players[j].SentOff) continue;
                        float dBall = SimMath.FlatDistance(_s.Players[j].Position, ball);
                        if (dBall >= _cfg.RestartDistance - 0.5f && dBall <= _cfg.RestartDistance + 2.8f)
                        {
                            wallMask |= 1 << (j - dFirst);
                            wallDefCount++;
                        }
                    }
                    if (wallDefCount >= 3)
                    {
                        int aFirst = FirstId(team);
                        float minClear = _cfg.FreeKickWallAttackerClearanceMetres;
                        for (int j = aFirst + 1; j < aFirst + MatchSetup.PlayersPerTeam; j++)
                        {
                            if (j == _s.RestartTakerId || _s.Players[j].SentOff) continue;
                            for (int wIdx = dFirst + 1; wIdx < dFirst + MatchSetup.PlayersPerTeam; wIdx++)
                            {
                                if ((wallMask & (1 << (wIdx - dFirst))) == 0) continue;
                                SimVec3 delta = (_s.Players[j].Position - _s.Players[wIdx].Position).Flat;
                                float dd = delta.Magnitude;
                                if (dd < minClear)
                                {
                                    SimVec3 pushDir = dd > 1e-3f ? delta / dd : -dir;
                                    SimVec3 pushed = _s.Players[wIdx].Position + pushDir * (minClear + _cfg.FreeKickWallAttackerPushExtraMetres);
                                    _s.Players[j].Position = new SimVec3(
                                        SimMath.Clamp(pushed.X, -_cfg.Pitch.HalfWidth + 1.5f, _cfg.Pitch.HalfWidth - 1.5f),
                                        0f,
                                        SimMath.Clamp(pushed.Z, -_cfg.Pitch.HalfLength + 1.5f, _cfg.Pitch.HalfLength - 1.5f));
                                    _s.Players[j].Velocity = SimVec3.Zero;
                                }
                            }
                        }
                    }
                }
            }

            // Auto-take a stalled restart with a short pass so headless bot matches never deadlock.
            int taker = _s.RestartTakerId;
            if (taker >= 0 && _s.Tick >= _s.PhaseEndTick && _s.Players[taker].IsFree)
            {
                _s.RestartAutoTakeFires++;
                int mate = NearestTeammate(taker);
                SimVec3 aim = mate >= 0 ? (_s.Players[mate].Position - _s.Ball.Position).Flat.Normalized
                    : new SimVec3(0f, 0f, sign);
                BeginWindUp(ref _s.Players[taker], IntentAction.Pass, 0.4f, aim, mate, _cfg.Actions.PassWindup);
            }
        }

        /// <summary>
        /// A point <paramref name="radius"/> from the ball, as close in direction to <paramref name="dir"/> as the pitch
        /// allows: near a goal line or touchline the direction is rotated in 15 degree steps until the point is on the
        /// pitch (so a wall is never placed off the field), else clamped onto it.
        /// </summary>
        private SimVec3 PlaceAtDistance(SimVec3 ball, SimVec3 dir, float radius)
        {
            SimVec3 cand = ball + dir * radius;
            if (OnPitch(cand)) return cand;
            for (int k = 1; k <= 12; k++)
            {
                float a = k * 15f * SimMath.Deg2Rad;
                cand = ball + SimMath.RotateY(dir, a) * radius;
                if (OnPitch(cand)) return cand;
                cand = ball + SimMath.RotateY(dir, -a) * radius;
                if (OnPitch(cand)) return cand;
            }

            cand = ball + dir * radius;
            return new SimVec3(SimMath.Clamp(cand.X, -_cfg.Pitch.HalfWidth, _cfg.Pitch.HalfWidth), 0f,
                SimMath.Clamp(cand.Z, -_cfg.Pitch.HalfLength, _cfg.Pitch.HalfLength));
        }

        private bool OnPitch(SimVec3 p) =>
            SimMath.Abs(p.X) <= _cfg.Pitch.HalfWidth && SimMath.Abs(p.Z) <= _cfg.Pitch.HalfLength;

        private int NearestTeammate(int id)
        {
            SimTeam team = TeamOf(id);
            int first = FirstId(team);
            int best = -1;
            float bestD = float.MaxValue;
            for (int j = first; j < first + MatchSetup.PlayersPerTeam; j++)
            {
                if (j == id || _s.Players[j].SentOff) continue;
                float d = SimMath.FlatDistance(_s.Players[j].Position, _s.Players[id].Position);
                if (d < bestD) { bestD = d; best = j; }
            }

            return best;
        }

        private void CheckBallOutOfPlay()
        {
            SimBall b = _s.Ball;
            float r = _cfg.Ball.Radius;
            var pitch = _cfg.Pitch;

            SimTeam last = _s.LastTouchTeam == SimTeam.None ? SimTeam.Home : _s.LastTouchTeam;
            if (b.InNet != 0)
            {
                // Law 13 / 15: an indirect free kick or a throw-in cannot score directly.
                if (_s.IndirectRestartLive)
                {
                    Emit(MatchEventType.OutOfPlay, _s.LastTouchPlayer, -1, last,
                        new SimVec3(b.Position.X, 0f, b.InNet * pitch.HalfLength), b.Velocity.Magnitude);
                    AwardGoalLineRestart(b.InNet, b.Position.X, last);
                    return;
                }

                ScoreGoal(b.InNet);
                return;
            }

            if (SimMath.Abs(b.Position.X) > pitch.HalfWidth + r)
            {
                float sx = SimMath.Sign(b.Position.X);
                SimVec3 exit = new SimVec3(sx * pitch.HalfWidth, 0f, b.Position.Z);
                Emit(MatchEventType.OutOfPlay, _s.LastTouchPlayer, -1, last, exit, b.Velocity.Magnitude);
                AwardRestart(RestartType.ThrowIn, Opponent(last), exit, _cfg.OutOfPlayDelay);
                return;
            }

            if (SimMath.Abs(b.Position.Z) > pitch.HalfLength + r)
            {
                int end = b.Position.Z > 0f ? 1 : -1;
                SimVec3 exit = new SimVec3(SimMath.Clamp(b.Position.X, -pitch.HalfWidth, pitch.HalfWidth), 0f, end * pitch.HalfLength);
                Emit(MatchEventType.OutOfPlay, _s.LastTouchPlayer, -1, last, exit, b.Velocity.Magnitude);
                AwardGoalLineRestart(end, b.Position.X, last);
            }
        }

        /// <summary>Ball over the goal line at end <paramref name="end"/> (+1/-1): corner if the defenders put it there, else goal kick.</summary>
        private void AwardGoalLineRestart(int end, float x, SimTeam last)
        {
            var pitch = _cfg.Pitch;
            SimTeam defending = AttackSign(SimTeam.Home) == end ? SimTeam.Away : SimTeam.Home;
            float sx = x >= 0f ? 1f : -1f;
            if (last == defending)
            {
                SimVec3 corner = new SimVec3(sx * (pitch.HalfWidth - 0.5f), 0f, end * (pitch.HalfLength - 0.5f));
                AwardRestart(RestartType.Corner, Opponent(defending), corner, _cfg.OutOfPlayDelay);
            }
            else
            {
                SimVec3 gk = new SimVec3(sx * 5f, 0f, end * (pitch.HalfLength - _cfg.GoalAreaDepth));
                AwardRestart(RestartType.GoalKick, defending, gk, _cfg.OutOfPlayDelay);
            }
        }

        private void ScoreGoal(int netSign)
        {
            SimTeam scoring = AttackSign(SimTeam.Home) == netSign ? SimTeam.Home : SimTeam.Away;
            if (scoring == SimTeam.Home) _s.HomeScore++; else _s.AwayScore++;
            int scorer = _s.LastTouchPlayer;
            bool ownGoal = _s.LastTouchTeam != scoring;
            // A shot that goes in off the keeper (parry) or off a defender (deflection / rebound within 2.5 s) is the shooter's goal, not an own goal.
            if (ownGoal && _s.Shooter >= 0 && TeamOf(_s.Shooter) == scoring
                && (_s.ShotLive || (_s.Tick - _s.Players[_s.Shooter].LastTouchTick) <= _cfg.SecondsToTicks(2.5f)))
            {
                scorer = _s.Shooter;
                ownGoal = false;
            }
            // Similarly, a dangerous attacking cross/pass into the 6-yard box deflected directly in off a defender counts for the attacking kicker when recent.
            if (ownGoal && _s.PassLive && _s.PassTeam == scoring && _s.PassFrom >= 0 && TeamOf(_s.PassFrom) == scoring)
            {
                scorer = _s.PassFrom;
                ownGoal = false;
            }

            int assist = !ownGoal && _s.AssistCandidate >= 0 && _s.AssistCandidate != scorer
                         && TeamOf(_s.AssistCandidate) == scoring ? _s.AssistCandidate : -1;
            // Ensure every non-own goal (including close-range tap-ins / carry-ins) emits a formal Shot event in the sim.
            if (!ownGoal && (!_s.ShotLive || _s.Shooter < 0 || TeamOf(_s.Shooter) != scoring))
            {
                float tapPressure = scorer >= 0 && scorer < MatchSimState.PlayerCount ? PressureOn(scorer) : 0f;
                float tapXg = ShotQuality.Estimate(_s.Ball.Position, netSign, _cfg.Pitch, tapPressure, false);
                Emit(MatchEventType.Shot, scorer, -1, scoring, _s.Ball.Position, _s.Ball.Velocity.Magnitude, tapXg, 0, IntentAction.Shoot, KickStyle.Default);
            }
            _s.HalfGoalsAndCards++;
            UpdateAddedTime();
            Emit(MatchEventType.Goal, scorer, assist, scoring, _s.Ball.Position, _s.Ball.Velocity.Magnitude, 0f, ownGoal ? 1 : 0);
            AwardRestart(RestartType.KickOff, Opponent(scoring), SimVec3.Zero, _cfg.GoalDelay);
        }

        /// <summary>Foul by <paramref name="offender"/> on <paramref name="victim"/>: Law 12 advantage check, card decision and restart.</summary>
        private void CommitFoul(int offender, int victim, bool slide, bool fromBehind)
        {
            var ac = _cfg.Actions;
            SimTeam offTeam = TeamOf(offender);
            SimTeam awarded = Opponent(offTeam);
            SimVec3 spot = _s.Players[victim].Position;
            bool inBox = InOwnPenaltyArea(offTeam, spot);

            int card = 0;
            bool dogso = DeniesGoalScoringChance(offender, victim);
            float impactSpeed = (_s.Players[offender].Velocity - _s.Players[victim].Velocity).Flat.Magnitude;
            float severityScale = SimMath.Clamp(impactSpeed / ac.CardSeverityImpactRef, ac.CardSeverityMin, ac.CardSeverityMax);
            if (dogso)
            {
                // IFAB 2016 Law 12 double-jeopardy rule: genuine attempt to play the ball in the box downgrades DOGSO red to yellow.
                card = (inBox && !(slide && fromBehind)) ? 1 : 2;
            }
            else if (slide && fromBehind && impactSpeed > ac.RedRecklessImpactSpeed && _s.Rng.NextFloat() < ac.RedRecklessChance)
            {
                // Serious foul play: high-speed late sliding challenge from behind.
                card = 2;
            }
            else if (fromBehind && _s.Rng.NextFloat() < (slide ? ac.YellowFromBehindSlide : ac.YellowFromBehindStanding) * severityScale)
            {
                card = 1;
            }
            else if (slide && _s.Rng.NextFloat() < ac.YellowRecklessSlide * severityScale)
            {
                card = 1;
            }
            else if (AttackCoord(awarded, spot) > ac.YellowSpaMinAttackCoord && _s.Players[victim].Speed > ac.YellowSpaMinVictimSpeed && _s.Rng.NextFloat() < ac.YellowSpaChance)
            {
                // Law 12 SPA: Tactical foul stopping a genuine promising attack.
                card = 1;
            }
            // Authentic Premier League refereeing bar for a second yellow card: marginal standing fouls by an already-booked
            // player only draw a dismissal when clearly reckless/from behind.
            if (card == 1 && _s.Players[offender].YellowCards >= 1 && !slide && !(fromBehind && impactSpeed > ac.SecondYellowFromBehindSpeed) && _s.Rng.NextFloat() < ac.SecondYellowMarginalSpareChance)
                card = 0;

            // Law 12 Advantage Rule: outside the penalty area, on non-red-card fouls (and not reckless behind slides),
            // if the fouled team retains genuine attacking advantage, play on for AdvantageWindowSeconds.
            if (!inBox && card < 2 && !(slide && fromBehind) && !_s.AdvantageActive && ac.AdvantageWindowSeconds > 0f
                && CanPlayAdvantage(awarded, victim, spot))
            {
                _s.AdvantageActive = true;
                _s.AdvantageTeam = awarded;
                _s.AdvantageUntilTick = _s.Tick + _cfg.SecondsToTicks(ac.AdvantageWindowSeconds);
                _s.AdvantageSpot = spot;
                _s.AdvantageOffender = offender;
                _s.AdvantageVictim = victim;
                _s.AdvantageCard = card;
                _s.AdvantageSlide = slide;
                _s.AdvantageFromBehind = fromBehind;
                // Record the foul immediately with Value = 1f (advantage played) so stats/refereeing stay accurate.
                Emit(MatchEventType.Foul, offender, victim, offTeam, spot, value: 1f, detail: card,
                    action: slide ? IntentAction.SlideTackle : IntentAction.Tackle);
                Emit(MatchEventType.Advantage, offender, victim, awarded, spot, detail: 0,
                    action: slide ? IntentAction.SlideTackle : IntentAction.Tackle);
                return;
            }

            StopPlayForFoul(offender, victim, offTeam, awarded, spot, card, slide, inBox, emitFoul: true);
        }

        private bool CanPlayAdvantage(SimTeam fouledTeam, int victim, SimVec3 spot)
        {
            var ac = _cfg.Actions;
            // Genuine Law 12 attacking advantage: ball is in the opponent's half (or advancing forward cleanly) and
            // either the victim kept his feet & possession OR a teammate has immediate unchallenged control of the ball.
            bool attackingHalf = AttackCoord(fouledTeam, spot) > ac.AdvantageMinAttackCoord;
            if (!attackingHalf) return false;
            if (_s.Owner >= 0 && TeamOf(_s.Owner) == fouledTeam)
            {
                ref readonly var owner = ref _s.Players[_s.Owner];
                if (owner.ActionState == SimPlayerActionState.Grounded) return false;
                return _s.Owner != victim || owner.Speed > 1.8f || AttackCoord(fouledTeam, spot) > ac.AdvantageMaxBallDist;
            }
            if (_s.Owner >= 0 && TeamOf(_s.Owner) != fouledTeam) return false;
            float bestFriendly = float.MaxValue, bestOpp = float.MaxValue;
            SimVec3 bp = _s.Ball.Position;
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                if (_s.Players[i].SentOff || _s.Players[i].ActionState == SimPlayerActionState.Grounded) continue;
                float d = SimMath.FlatDistance(_s.Players[i].Position, bp);
                if (TeamOf(i) == fouledTeam)
                {
                    if (i != victim && d < bestFriendly) bestFriendly = d;
                }
                else
                {
                    if (d < bestOpp) bestOpp = d;
                }
            }
            return bestFriendly < ac.AdvantageRealizedGainMetres && bestFriendly + ac.AdvantageExpiryGainMetres < bestOpp;
        }

        private void FlushDeferredCard()
        {
            if (_s.DeferredCardSeverity <= 0 || _s.DeferredCardOffender < 0) return;
            int offender = _s.DeferredCardOffender;
            int victim = _s.DeferredCardVictim;
            _s.DeferredCardOffender = -1;
            _s.DeferredCardVictim = -1;
            _s.DeferredCardSeverity = 0;
            if (offender >= MatchSimState.PlayerCount || _s.Players[offender].SentOff) return;
            ref SimPlayer o = ref _s.Players[offender];
            o.YellowCards++;
            Emit(MatchEventType.YellowCard, offender, victim, TeamOf(offender), o.Position, detail: o.YellowCards);
            _s.HalfGoalsAndCards++;
            UpdateAddedTime();
            if (o.YellowCards >= 2)
            {
                Emit(MatchEventType.RedCard, offender, victim, TeamOf(offender), o.Position);
                o.SentOff = true;
                o.Velocity = SimVec3.Zero;
                o.Position = new SimVec3(SimMath.Sign(o.Position.X) * (_cfg.Pitch.HalfWidth + 3f), 0f, o.Position.Z);
                o.ActionState = SimPlayerActionState.Free;
            }
        }

        /// <summary>Monitors an active Law 12 advantage window: confirms advantage or pulls play back for the free kick.</summary>
        private void UpdateAdvantage()
        {
            if (!_s.AdvantageActive) return;
            SimTeam fouled = _s.AdvantageTeam;

            // Advantage realized if the fouled team shoots or retains possession cleanly past the window.
            bool shotTaken = _s.ShotLive && _s.Shooter >= 0 && TeamOf(_s.Shooter) == fouled;
            bool windowExpiredWithControl = _s.Tick >= _s.AdvantageUntilTick && _s.Owner >= 0 && TeamOf(_s.Owner) == fouled;
            if (shotTaken || windowExpiredWithControl)
            {
                int offender = _s.AdvantageOffender;
                int victim = _s.AdvantageVictim;
                int card = _s.AdvantageCard;
                Emit(MatchEventType.Advantage, offender, victim, fouled, _s.AdvantageSpot, detail: 1);
                if (card == 1 && offender >= 0 && !_s.Players[offender].SentOff)
                {
                    // Queue deferred caution to be issued cleanly at the next stoppage (Law 12).
                    _s.DeferredCardOffender = offender;
                    _s.DeferredCardVictim = victim;
                    _s.DeferredCardSeverity = 1;
                }
                ClearAdvantage();
                return;
            }

            // Recall for free kick if the offending team wins possession OR nobody controls the ball by window expiry.
            bool lostControl = (_s.Owner >= 0 && TeamOf(_s.Owner) != fouled) || _s.Tick >= _s.AdvantageUntilTick;
            if (lostControl)
            {
                int offender = _s.AdvantageOffender;
                int victim = _s.AdvantageVictim;
                int card = _s.AdvantageCard;
                bool slide = _s.AdvantageSlide;
                SimVec3 spot = _s.AdvantageSpot;
                SimTeam offTeam = Opponent(fouled);
                ClearAdvantage();
                Emit(MatchEventType.Advantage, offender, victim, fouled, spot, detail: 2);
                StopPlayForFoul(offender, victim, offTeam, fouled, spot, card, slide, false, emitFoul: false);
            }
        }

        private void ClearAdvantage()
        {
            _s.AdvantageActive = false;
            _s.AdvantageTeam = SimTeam.None;
            _s.AdvantageUntilTick = 0;
            _s.AdvantageOffender = -1;
            _s.AdvantageVictim = -1;
            _s.AdvantageCard = 0;
            _s.AdvantageSlide = false;
            _s.AdvantageFromBehind = false;
        }

        private void StopPlayForFoul(int offender, int victim, SimTeam offTeam, SimTeam awarded, SimVec3 spot,
            int card, bool slide, bool inBox, bool emitFoul = true)
        {
            if (emitFoul)
                Emit(MatchEventType.Foul, offender, victim, offTeam, spot, value: 0f, detail: card,
                    action: slide ? IntentAction.SlideTackle : IntentAction.Tackle);

            ref SimPlayer o = ref _s.Players[offender];
            if (card == 1)
            {
                o.YellowCards++;
                Emit(MatchEventType.YellowCard, offender, victim, offTeam, o.Position, detail: o.YellowCards);
                if (o.YellowCards >= 2) card = 2;
            }

            if (card == 2)
            {
                Emit(MatchEventType.RedCard, offender, victim, offTeam, o.Position);
                o.SentOff = true;
                o.Velocity = SimVec3.Zero;
                o.Position = new SimVec3(SimMath.Sign(o.Position.X) * (_cfg.Pitch.HalfWidth + 3f), 0f, o.Position.Z);
                o.ActionState = SimPlayerActionState.Free;
            }
            if (card > 0)
            {
                _s.HalfGoalsAndCards++;
                UpdateAddedTime();
            }

            if (inBox)
            {
                int sign = AttackSign(awarded);
                AwardRestart(RestartType.Penalty, awarded,
                    new SimVec3(0f, 0f, sign * (_cfg.Pitch.HalfLength - _cfg.PenaltySpotDistance)), _cfg.FoulDelay);
            }
            else
            {
                AwardRestart(RestartType.DirectFreeKick, awarded, spot, _cfg.FoulDelay);
            }
        }

        /// <summary>
        /// Law 12 DOGSO: victim is within 28 m of goal, central, moving toward goal (or holding clear path),
        /// and no defender other than the offender (keeper included) is nearer the goal line.
        /// </summary>
        private bool DeniesGoalScoringChance(int offender, int victim)
        {
            SimTeam att = TeamOf(victim);
            ref readonly var vpPlayer = ref _s.Players[victim];
            SimVec3 vp = vpPlayer.Position;
            int sign = AttackSign(att);
            float coord = AttackCoord(att, vp);
            if (coord < _cfg.Pitch.HalfLength - 24f || SimMath.Abs(vp.X) > 13f) return false;
            if (_s.Owner != victim && SimMath.FlatDistance(vp, _s.Ball.Position) > 2.6f) return false;
            bool movingOrFacingGoal = vpPlayer.Velocity.Z * sign >= 1.0f
                || (vpPlayer.Speed < 1.0f && vpPlayer.FacingDir.Z * sign > 0.5f);
            if (!movingOrFacingGoal) return false;
            SimTeam def = Opponent(att);
            int first = FirstId(def);
            int gk = KeeperId(def);
            for (int j = first; j < first + MatchSetup.PlayersPerTeam; j++)
            {
                if (j == offender || j == gk || _s.Players[j].SentOff) continue;
                if (AttackCoord(att, _s.Players[j].Position) > coord - 1.0f) return false;
            }

            return true;
        }

        /// <summary>Records which teammates of the kicker are in an offside position at this contact frame.</summary>
        private void EvaluateOffside(int kicker, RestartType restart)
        {
            ClearOffside();
            if (!OffsideRule.AppliesToRestart(restart)) return;
            SimTeam team = TeamOf(kicker);
            SimTeam def = Opponent(team);
            int n = 0;
            int dFirst = FirstId(def);
            for (int j = dFirst; j < dFirst + MatchSetup.PlayersPerTeam; j++)
            {
                if (_s.Players[j].SentOff) continue;
                _scratchCoords[n++] = AttackCoord(team, _s.Players[j].Position);
            }

            float line = OffsideRule.SecondLastDefender(_scratchCoords, n);
            float ballCoord = AttackCoord(team, _s.Ball.Position);
            int first = FirstId(team);
            for (int j = first; j < first + MatchSetup.PlayersPerTeam; j++)
            {
                if (j == kicker || _s.Players[j].SentOff) continue;
                float c = AttackCoord(team, _s.Players[j].Position);
                if (!OffsideRule.IsOffsidePosition(c, ballCoord, line)) continue;
                _s.OffsideMask |= 1 << j;
                _s.OffsidePositions[j] = _s.Players[j].Position;
                _s.OffsideMargins[j] = c - SimMath.Max(line, ballCoord);
            }

            _s.OffsidePasser = _s.OffsideMask != 0 ? kicker : -1;
            int sign = AttackSign(team);
            _s.OffsideDefenderLineZ = line * sign;
            _s.OffsideBallLineZ = ballCoord * sign;
        }

        private void ClearOffside()
        {
            _s.OffsideMask = 0;
            _s.OffsidePasser = -1;
        }

        private void CallOffside(int id)
        {
            SimVec3 at = _s.OffsidePositions[id];
            Emit(MatchEventType.Offside, id, _s.OffsidePasser, TeamOf(id), at, value: _s.OffsideMargins[id],
                defenderLineZ: _s.OffsideDefenderLineZ, ballLineZ: _s.OffsideBallLineZ);
            AwardRestart(RestartType.IndirectFreeKick, Opponent(TeamOf(id)), at, _cfg.FoulDelay);
        }

        private void CheckClock()
        {
            // A penalty is over once the ball stops (or, as a guard, a few seconds after the kick).
            if (_s.PenaltyKicker >= 0 && _s.Phase == SimMatchPhase.InPlay
                && (_s.Ball.Velocity.SqrMagnitude == 0f || _s.Tick > _s.PenaltyKickTick + _cfg.SecondsToTicks(6f)))
                _s.PenaltyKicker = -1;

            float endClock = _cfg.HalfDurationSeconds + AddedTimeSeconds;
            if (_s.Clock < endClock) return;
            if (_s.Phase == SimMatchPhase.HalfTime || _s.Phase == SimMatchPhase.FullTime) return;
            // A penalty awarded before the whistle must still be taken, and played out until its outcome.
            if (_s.PendingRestart == RestartType.Penalty || _s.PenaltyKicker >= 0) return;

            _s.Owner = -1;
            _s.KeeperHolding = false;
            _s.PassLive = false;
            _s.ShotLive = false;
            ClearAdvantage();
            FlushDeferredCard();
            ClearOffside();
            if (_s.Half == 1)
            {
                _s.Phase = SimMatchPhase.HalfTime;
                _s.PhaseEndTick = _s.Tick + _cfg.SecondsToTicks(_cfg.HalfTimeBreakSeconds);
                Emit(MatchEventType.HalfTime, -1, -1, SimTeam.None, _s.Ball.Position, detail: _s.HomeScore * 100 + _s.AwayScore);
            }
            else
            {
                _s.Phase = SimMatchPhase.FullTime;
                Emit(MatchEventType.FullTime, -1, -1, SimTeam.None, _s.Ball.Position, detail: _s.HomeScore * 100 + _s.AwayScore);
            }
        }

        private void UpdateAddedTime()
        {
            // Derive added stoppage time from accumulated dead-ball duration scaled to displayed football minutes, plus goals/cards.
            float deadRealSec = _s.HalfDeadBallTicks * _cfg.Dt;
            float deadDisplayedMin = deadRealSec * MatchClock.DisplayedMinutesPerRealSecond(_cfg.HalfDurationSeconds) * 0.18f;
            int mins = (int)(deadDisplayedMin + 0.5f) + (_s.HalfGoalsAndCards / 3);
            _s.AddedTimeMinutes = SimMath.Clamp(mins, 1, 5);
        }

        /// <summary>Leaves <see cref="SimMatchPhase.HalfTime"/> and kicks off the second half (used when <see cref="MatchSimConfig.HoldAtHalfTime"/> is true).</summary>
        public bool ResumeSecondHalf()
        {
            if (_s.Phase != SimMatchPhase.HalfTime) return false;
            StartSecondHalf();
            return true;
        }

        /// <summary>Substitutes an active player on <paramref name="team"/> (0 = Home, 1 = Away) with a bench player.</summary>
        public bool TrySubstitute(SimTeam team, int onPitchSlot, int benchIndex) =>
            TrySubstitute(team == SimTeam.Home ? 0 : (team == SimTeam.Away ? 1 : -1), onPitchSlot, benchIndex);

        /// <summary>Substitutes an active player on <paramref name="team"/> (0 = Home, 1 = Away) with a bench player.</summary>
        public bool TrySubstitute(int team, int onPitchSlot, int benchIndex)
        {
            if (team != 0 && team != 1) return false;
            if (_s.Phase == SimMatchPhase.FullTime) return false;
            if (onPitchSlot < 0 || onPitchSlot >= MatchSetup.PlayersPerTeam) return false;
            var bench = team == 0 ? _homeBench : _awayBench;
            if (bench == null || benchIndex < 0 || benchIndex >= bench.Length) return false;
            if (bench[benchIndex] == null) return false;
            int used = team == 0 ? _s.HomeSubsUsed : _s.AwaySubsUsed;
            if (used >= MatchSetup.MaxSubstitutions) return false;
            int mask = team == 0 ? _s.HomeBenchUsedMask : _s.AwayBenchUsedMask;
            if ((mask & (1 << benchIndex)) != 0) return false;

            SimTeam simTeam = team == 0 ? SimTeam.Home : SimTeam.Away;
            int id = team * MatchSetup.PlayersPerTeam + onPitchSlot;
            ref SimPlayer p = ref _s.Players[id];
            if (p.SentOff) return false;

            var incoming = team == 0 ? _homeSubScratch[onPitchSlot] : _awaySubScratch[onPitchSlot];
            incoming.CopyFrom(bench[benchIndex]);
            incoming.IsGoalkeeper = onPitchSlot == 0;
            if (team == 0) _setup.Home[onPitchSlot] = incoming;
            else _setup.Away[onPitchSlot] = incoming;

            if (team == 0)
            {
                _s.HomeSubsUsed++;
                _s.HomeBenchUsedMask |= 1 << benchIndex;
            }
            else
            {
                _s.AwaySubsUsed++;
                _s.AwayBenchUsedMask |= 1 << benchIndex;
            }
            _s.SlotBenchIndex[id] = benchIndex;

            if (_s.Owner == id && _s.Phase == SimMatchPhase.InPlay)
            {
                _s.Owner = -1;
                _s.KeeperHolding = false;
                _s.PassLive = false;
                _s.ShotLive = false;
            }

            float outgoingStamina = p.Stamina;
            p.Stamina = 1.0f;
            p.FatigueCeiling = 1.0f;
            p.ActionState = SimPlayerActionState.Free;
            p.PendingAction = IntentAction.None;
            p.PendingPower = 0f;
            p.PendingAim = SimVec3.Zero;
            p.PendingTarget = -1;
            p.PendingStyle = KickStyle.Default;
            p.ContactTick = 0;
            p.StateEndTick = 0;
            p.ControlBlockedUntilTick = 0;
            p.NextTouchTick = 0;
            p.Skill = SkillMoveKind.None;
            p.WrongFootedUntilTick = 0;
            p.OffBalanceUntilTick = 0;
            p.KnockImmuneUntilTick = 0;
            p.NextSkillTick = 0;
            p.Jockeying = false;
            p.Shielding = false;
            p.Sprinting = false;
            p.YellowCards = 0;
            p.Velocity = SimVec3.Zero;

            _s.HalfStoppages++;
            UpdateAddedTime();
            Emit(MatchEventType.Substitution, id, benchIndex, simTeam, p.Position, value: outgoingStamina, detail: onPitchSlot);
            return true;
        }

        private void StartSecondHalf()
        {
            _s.Half = 2;
            _s.Clock = 0f;
            _s.HalfStoppages = 0;
            _s.HalfGoalsAndCards = 0;
            _s.HalfDeadBallTicks = 0;
            _s.AddedTimeMinutes = 1;
            _s.PossessionTeam = SimTeam.None;
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
                _s.Players[i].Stamina = SimMath.Clamp01(_s.Players[i].Stamina + 0.30f * (1f - _s.Players[i].Stamina));
            _s.Phase = SimMatchPhase.AwaitingRestart;
            BeginKickOff(Opponent(_setup.FirstKickOff));
        }
    }
}
