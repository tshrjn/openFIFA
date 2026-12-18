namespace OpenFifa.Core
{
    /// <summary>Block geometry for one phase, in depth units (fraction of pitch length).</summary>
    public readonly struct TeamAIBlockParams
    {
        /// <summary>Lowest allowed back-line depth.</summary>
        public readonly float LineMin;
        /// <summary>Highest allowed back-line depth.</summary>
        public readonly float LineMax;
        /// <summary>Preferred gap from the ball back to the back line.</summary>
        public readonly float BallGap;
        /// <summary>Back line to front line distance.</summary>
        public readonly float BlockLength;
        /// <summary>Fraction of the pitch half-width the block spans.</summary>
        public readonly float Width;
        /// <summary>How strongly the block slides sideways with the ball (0..1).</summary>
        public readonly float LateralShift;

        public TeamAIBlockParams(float lineMin, float lineMax, float ballGap, float blockLength, float width, float lateralShift)
        {
            LineMin = lineMin;
            LineMax = lineMax;
            BallGap = ballGap;
            BlockLength = blockLength;
            Width = width;
            LateralShift = lateralShift;
        }

        public static TeamAIBlockParams ForPhase(TeamAIPhase phase)
        {
            switch (phase)
            {
                case TeamAIPhase.BuildUp: return new TeamAIBlockParams(0.16f, 0.36f, 0.12f, 0.46f, 0.90f, 0.20f);
                case TeamAIPhase.Progression: return new TeamAIBlockParams(0.32f, 0.54f, 0.21f, 0.40f, 0.90f, 0.22f);
                case TeamAIPhase.FinalThird: return new TeamAIBlockParams(0.45f, 0.66f, 0.27f, 0.35f, 0.92f, 0.20f);
                case TeamAIPhase.HighPress: return new TeamAIBlockParams(0.42f, 0.58f, 0.20f, 0.335f, 0.52f, 0.62f);
                case TeamAIPhase.MidBlock: return new TeamAIBlockParams(0.20f, 0.42f, 0.22f, 0.292f, 0.54f, 0.58f);
                case TeamAIPhase.LowBlock: return new TeamAIBlockParams(0.09f, 0.29f, 0.16f, 0.268f, 0.50f, 0.54f);
                case TeamAIPhase.CounterPress: return new TeamAIBlockParams(0.32f, 0.58f, 0.20f, 0.320f, 0.50f, 0.58f);
                case TeamAIPhase.Recovery: return new TeamAIBlockParams(0.12f, 0.34f, 0.22f, 0.302f, 0.53f, 0.50f);
                case TeamAIPhase.SetPieceFor: return new TeamAIBlockParams(0.20f, 0.55f, 0.28f, 0.42f, 0.90f, 0.20f);
                default: return new TeamAIBlockParams(0.07f, 0.30f, 0.20f, 0.28f, 0.54f, 0.48f); // SetPieceAgainst
            }
        }
    }

    /// <summary>
    /// Formation anchors: where each slot should stand given phase, tactics and the ball.
    /// The block slides with the ball laterally and longitudinally and compresses out of possession.
    /// </summary>
    public static class TeamAIFormationShape
    {
        /// <summary>Centre-back lateral factor when the holder drops between them in build-up (1.35 otherwise).</summary>
        public const float HolderDropSplit = 1.7f;

        public static bool InPossession(TeamAIPhase phase) =>
            phase == TeamAIPhase.BuildUp || phase == TeamAIPhase.Progression ||
            phase == TeamAIPhase.FinalThird || phase == TeamAIPhase.SetPieceFor;

        /// <summary>Back-line depth (0..1 from own goal) for this phase, tactics and ball depth.</summary>
        public static float BackLineDepth(TeamAIPhase phase, TeamAITactics tactics, float ballDepth)
        {
            var bp = TeamAIBlockParams.ForPhase(phase);
            // Both tactics.Depth and Mentality shift the target line height continuously (no threshold cliffs),
            // producing authentic PL 5-9 m late-game mentality shifts and clean high-press/low-block separation.
            int ment = (int)tactics.Mentality;
            float mentShift = ment > 0 ? ment * 0.028f : ment * 0.020f;
            float hpMidPush = phase == TeamAIPhase.MidBlock
                ? 0.14f * TeamAIMath.Clamp01((tactics.PressingIntensity - 0.55f) / 0.35f) * TeamAIMath.Clamp01((ballDepth - 0.48f) / 0.28f)
                : 0f;
            float depthShift = (tactics.Depth - 0.5f) * 0.22f + mentShift + hpMidPush;
            float lo = bp.LineMin + depthShift;
            float hi = bp.LineMax + depthShift;
            float target = ballDepth - bp.BallGap + depthShift * 0.90f;
            float line = TeamAIMath.Clamp(target, lo, hi);
            if (InPossession(phase))
            {
                // Squeeze the back line up behind the ball: high-depth Possession/HighPress CBs push to 32-42 m
                // once the first line is beaten (matching City/Liverpool average CB heights), while BuildUp stays >= 18 m.
                float depthPush = 0.11f * TeamAIMath.Clamp01((tactics.Depth - 0.30f) / 0.50f);
                float minSqueeze = phase == TeamAIPhase.FinalThird ? (0.45f + depthPush)
                    : (phase == TeamAIPhase.Progression ? (0.35f + depthPush) : (0.16f + 0.06f * tactics.Depth));
                if (phase != TeamAIPhase.BuildUp)
                {
                    float squeezeCap = TeamAIMath.Lerp(0.42f, 0.56f, tactics.Depth);
                    minSqueeze = System.Math.Max(minSqueeze, System.Math.Min(squeezeCap, ballDepth - 0.30f));
                }
                if (line < minSqueeze) line = minSqueeze;
            }
            else
            {
                // Keep the back line goal-side of the ball when defending.
                float maxBehindBall = ballDepth - 0.03f;
                if (line > maxBehindBall) line = maxBehindBall;
                // Continuous ceiling from tactics.Depth + PressingIntensity so high-press sides step up into opponent's
                // build-up (allowing P1/P2 to close within 8/11 m organically!) while low blocks stay compact & deep.
                float deepCap = TeamAIMath.Lerp(0.28f, 0.56f, tactics.Depth) + mentShift * 0.70f + hpMidPush * 0.65f;
                if (ballDepth < 0.65f && deepCap > 0.52f) deepCap = 0.52f;
                if (line > deepCap) line = deepCap;
            }
            return TeamAIMath.Clamp(line, 0.06f, ment > 0 ? 0.72f : 0.64f);
        }

        /// <summary>
        /// Fill anchors[0..10] (world positions, Y = 0) for every formation slot. Slot 0 (GK) gets a default
        /// spot in front of goal; the goalkeeper logic refines it.
        /// </summary>
        public static float ComputeAnchors(TeamAIPhase phase, TeamAITactics tactics, SimVec3 ball, int attackSign,
            PitchSpec pitch, SimVec3[] anchors)
        {
            var bp = TeamAIBlockParams.ForPhase(phase);
            bool inPossession = InPossession(phase);
            float ballDepth = TeamAIMath.Depth(ball.Z, attackSign, pitch);
            float line = BackLineDepth(phase, tactics, ballDepth);

            // Out of possession: style- and phase-driven vertical compactness (LowBlock ~24-27 m, MidBlock ~28-31 m,
            // HighPress ~33-36 m) so ParkTheBus genuinely compresses >= 6 m tighter than HighPress!
            float compact;
            if (inPossession) compact = 1f;
            else
            {
                float depthComp = 0.85f + 0.18f * tactics.Depth;
                float mentComp = (int)tactics.Mentality < 0 ? 1f + (int)tactics.Mentality * 0.025f : 1f;
                compact = TeamAIMath.Clamp(depthComp * mentComp, 0.84f, 1.05f);
            }
            float blockLen = bp.BlockLength * compact;
            float widthScale = inPossession ? (0.82f + 0.36f * tactics.Width) : (0.84f + 0.26f * tactics.Width);
            if (!inPossession && (int)tactics.Mentality < 0) widthScale *= 1f + (int)tactics.Mentality * 0.12f;
            float widthFrac = bp.Width * widthScale;
            if (!inPossession && TeamAIFormations.CentreBacks(tactics.Formation) >= 3 && widthFrac > 0.54f) widthFrac = 0.54f;
            float minDefWidth = (int)tactics.Mentality < 0 ? 0.56f : 0.58f;
            if (!inPossession && widthFrac < minDefWidth) widthFrac = minDefWidth;
            if (widthFrac > 0.97f) widthFrac = 0.97f;
            float halfW = pitch.HalfWidth;
            float shift = ball.X * bp.LateralShift;
            float margin = 1.5f;

            // Ball lateral position in team's attacking frame (-1 left .. +1 right): preserves exact home/away mirror symmetry.
            float ballLat = (ball.X * attackSign) / halfW;
            float ballSideMag = TeamAIMath.Clamp01((TeamAIMath.Abs(ballLat) - 0.12f) / 0.65f);

            bool backThree = TeamAIFormations.CentreBacks(tactics.Formation) >= 3;
            int holderSlot = SingleHolder(tactics.Formation);
            // Continuous holder-drop blend (0 at Directness >= 0.52 -> 1 at Directness <= 0.28; zero 0.40 cliff).
            float dropBlend = phase == TeamAIPhase.BuildUp && !backThree && holderSlot >= 0
                ? TeamAIMath.Clamp01((0.52f - tactics.Directness) / 0.24f)
                : 0f;
            bool doublePivot = !backThree && holderSlot < 0 && CountRole(tactics.Formation, TeamAIRole.DM) >= 2;
            float wideFactor = TeamAIMath.Clamp01((tactics.Width - 0.40f) / 0.56f);
            float flankBias = TeamAIMath.Clamp(tactics.FlankBias, -1f, 1f);
            for (int s = 0; s < TeamAIFormations.SlotCount; s++)
            {
                var slot = TeamAIFormations.GetSlot(tactics.Formation, s);
                if (slot.Role == TeamAIRole.GK)
                {
                    float gkDepth = TeamAIMath.Clamp(line - 0.14f, 0.015f, 0.25f);
                    anchors[s] = new SimVec3(ball.X * 0.08f, 0f, TeamAIMath.DepthToZ(gkDepth, attackSign, pitch));
                    continue;
                }

                float blockDepth = slot.BlockDepth;
                float lateral = slot.Lateral;
                bool isFarSide = ballSideMag > 0.01f && lateral * ballLat < -0.02f;
                bool isBallSide = ballSideMag > 0.01f && lateral * ballLat > 0.02f;

                if (inPossession)
                {
                    // Full-backs / wing-backs: ball-side pushes high, weak-side tucks inside for a 3/4-man rest defense!
                    if (slot.Role == TeamAIRole.FB)
                    {
                        if (backThree)
                        {
                            // 3-5-2 / 3-4-3 / 5-3-2 wing-backs: hold full touchline width (|lat| 0.97..0.99 -> 55-60 m apart)
                            // across BuildUp/Progression/FinalThird and push well ABOVE CMs in Progression (0.80) & FinalThird (0.92)!
                            blockDepth = phase == TeamAIPhase.BuildUp ? 0.48f
                                : (phase == TeamAIPhase.FinalThird ? 0.92f : 0.80f);
                            lateral = (lateral < 0f ? -1f : 1f) * TeamAIMath.Lerp(0.97f, 0.99f, wideFactor);
                        }
                        else if (phase == TeamAIPhase.BuildUp)
                        {
                            // Hold fullbacks wide & staggered (+10 m ahead of CBs, outside penalty area) so RCB/RB never overlap
                            // without stranding FBs 18 m ahead of CBs on BuildUp turnovers!
                            blockDepth = System.Math.Max(blockDepth + 0.26f, 0.28f);
                            lateral = (lateral < 0f ? -1f : 1f) * System.Math.Max(TeamAIMath.Abs(lateral), 0.92f);
                        }
                        else if (isFarSide && ballSideMag > 0.14f)
                        {
                            // Weak-side fullback tucks inside beside the CBs/pivot to form a 3+1 rest defense (2-3-5 / 3-2-5).
                            blockDepth = TeamAIMath.Lerp(blockDepth + 0.12f, 0.04f, ballSideMag);
                            lateral *= TeamAIMath.Lerp(1f, 0.40f, ballSideMag);
                        }
                        else if (isBallSide && tactics.ForwardRuns >= 0.45f)
                        {
                            // Ball-side fullback holds a balanced attacking platform ahead of CBs so 4-3-3/4-2-3-1
                            // overlaps & underlaps complete cleanly while keeping Back-4 recovery crisp (p90 <= 3.8 m)!
                            blockDepth = phase == TeamAIPhase.FinalThird ? 0.24f : 0.20f;
                        }
                        else
                        {
                            bool offFlankCentral = !isBallSide && lateral * flankBias < -0.02f;
                            blockDepth += offFlankCentral ? 0.0f : (phase == TeamAIPhase.FinalThird ? 0.16f : 0.10f);
                        }
                    }
                    // Single pivot (4-3-3 DM): anchor central rest defense ahead of CBs in Progression/FinalThird.
                    if (slot.Role == TeamAIRole.DM && s == holderSlot && phase != TeamAIPhase.BuildUp && blockDepth > 0.20f)
                        blockDepth = 0.20f;
                    if (slot.Role == TeamAIRole.W)
                    {
                        // Width-driven winger width (inside forward ~0.34 in Possession -> touchline ~0.95 in WingPlay);
                        // keeps 4-2-3-1 / 4-3-3 Possession operating through half-spaces (wide <=42%) while WingPlay hugs touchlines (>=58%)!
                        if (blockDepth > 0.84f) blockDepth = 0.84f;
                        float baseWide = (lateral < 0f ? -1f : 1f) * TeamAIMath.Lerp(0.28f, 0.96f, wideFactor * wideFactor);
                        if (isFarSide && phase == TeamAIPhase.FinalThird)
                            lateral = (lateral < 0f ? -1f : 1f) * TeamAIMath.Lerp(TeamAIMath.Abs(baseWide), 0.34f, ballSideMag);
                        else
                            lateral = baseWide;
                    }
                    if (slot.Role == TeamAIRole.ST && phase != TeamAIPhase.BuildUp)
                    {
                        blockDepth = 0.96f;
                    }
                    // Subtle per-team tactical flank asymmetry (bounded so 4-3-3 left/right wingers stay organically balanced).
                    if (phase != TeamAIPhase.BuildUp && TeamAIMath.Abs(flankBias) > 0.01f)
                    {
                        float fbMag = TeamAIMath.Abs(flankBias) * 0.45f;
                        float biasMatch = slot.Lateral * flankBias;
                        if (!backThree && slot.Role == TeamAIRole.FB)
                        {
                            if (biasMatch > 0.05f) blockDepth += 0.05f * fbMag;
                            else if (biasMatch < -0.05f) { blockDepth -= 0.03f * fbMag; lateral *= 1f - 0.10f * fbMag; }
                        }
                        else if (slot.Role == TeamAIRole.W)
                        {
                            if (biasMatch > 0.05f) lateral *= 1f - 0.06f * fbMag;
                            else if (biasMatch < -0.05f) blockDepth += 0.02f * fbMag;
                        }
                        else if (slot.Role == TeamAIRole.CM)
                        {
                            if (biasMatch > 0.05f) blockDepth += 0.03f * fbMag;
                            else if (biasMatch < -0.05f) blockDepth -= 0.02f * fbMag;
                        }
                    }
                    // Dual half-space occupation for CMs strictly interior inside [10.5, 16.5] m (keeping 3-5-2 CMs >= 11 m
                    // inside touchline WBs so CM and WB nodes NEVER overlap in pass networks or live play!).
                    if (slot.Role == TeamAIRole.CM)
                    {
                        float hsLat = backThree ? 0.44f : TeamAIMath.Lerp(0.45f, 0.49f, wideFactor);
                        if (phase == TeamAIPhase.BuildUp)
                        {
                            lateral = (lateral < 0f ? -1f : 1f) * hsLat;
                            if (backThree) blockDepth = 0.62f;
                        }
                        else
                        {
                            float cmMaxBall = backThree ? (phase == TeamAIPhase.FinalThird ? 0.66f : 0.62f) : 0.56f;
                            float cmMaxFar = backThree ? (phase == TeamAIPhase.FinalThird ? 0.60f : 0.56f) : 0.52f;
                            if (isBallSide)
                            {
                                blockDepth = System.Math.Min(cmMaxBall, System.Math.Max(blockDepth + 0.06f * ballSideMag, backThree ? 0.58f : blockDepth));
                                float bBlend = backThree ? 0.98f : (ballSideMag > 0.50f ? ballSideMag : 0.92f);
                                lateral = (lateral < 0f ? -1f : 1f) * TeamAIMath.Lerp(TeamAIMath.Abs(lateral), hsLat, bBlend);
                            }
                            else if (isFarSide)
                            {
                                blockDepth = System.Math.Min(cmMaxFar, System.Math.Max(blockDepth - 0.02f * ballSideMag, backThree ? 0.54f : blockDepth));
                                float fBlend = backThree ? 0.98f : (ballSideMag > 0.50f ? ballSideMag : 0.92f);
                                lateral = (lateral < 0f ? -1f : 1f) * TeamAIMath.Lerp(TeamAIMath.Abs(lateral), backThree ? 0.43f : 0.45f, fBlend);
                            }
                            else
                            {
                                blockDepth = System.Math.Min(cmMaxBall, blockDepth);
                                lateral = (lateral < 0f ? -1f : 1f) * hsLat;
                            }
                        }
                    }
                    // 4-2-3-1 AM operates cleanly between the lines ahead of the double pivot (refined live against
                    // opponent midfield/back-line depths in TeamAIBrain) in the half-space pocket.
                    if (slot.Role == TeamAIRole.AM)
                    {
                        float amSide = ballLat >= 0f ? 1f : -1f;
                        lateral = TeamAIMath.Abs(ballLat) > 0.10f ? amSide * 0.46f : (flankBias >= 0f ? 0.44f : -0.44f);
                        blockDepth = phase == TeamAIPhase.BuildUp ? 0.58f
                            : (phase == TeamAIPhase.FinalThird ? 0.72f : 0.66f);
                    }
                    // Double-pivot (4-2-3-1): staggered inside the half-spaces cleanly behind the AM.
                    if (doublePivot && slot.Role == TeamAIRole.DM)
                    {
                        float pivLat = phase == TeamAIPhase.BuildUp
                            ? TeamAIMath.Lerp(0.32f, 0.38f, wideFactor)
                            : TeamAIMath.Lerp(0.43f, 0.47f, wideFactor);
                        lateral = (lateral < 0f ? -1f : 1f) * pivLat;
                        if (phase == TeamAIPhase.BuildUp)
                        {
                            if (isBallSide) blockDepth = 0.18f;
                            else if (isFarSide) blockDepth = 0.28f;
                        }
                        else
                        {
                            if (isBallSide) blockDepth = 0.30f;
                            else if (isFarSide) blockDepth = 0.22f;
                            else blockDepth = 0.26f;
                        }
                    }
                    // 3-5-2 central CB: stay level on the back-3 platform (0.02) without breaking 5-3-2 WB push margin!
                    if (backThree && slot.Role == TeamAIRole.CB && TeamAIMath.Abs(slot.Lateral) < 0.05f)
                        blockDepth = 0.02f;
                    // 2-striker channel mobility: split twin strikers clearly into left & right channels (~8-10 m each side).
                    if (slot.Role == TeamAIRole.ST && phase != TeamAIPhase.BuildUp && TeamAIMath.Abs(slot.Lateral) > 0.05f)
                    {
                        float stChannel = isBallSide ? TeamAIMath.Lerp(0.24f, 0.32f, wideFactor * ballSideMag) : 0.23f;
                        lateral = (lateral < 0f ? -1f : 1f) * stChannel;
                    }
                    // Build-up: split CBs + smooth continuous single-holder drop (4-3-3) with zero cliff at Directness=0.4.
                    if (slot.Role == TeamAIRole.CB && phase == TeamAIPhase.BuildUp)
                        lateral *= TeamAIMath.Lerp(1.35f, HolderDropSplit, dropBlend);
                    if (dropBlend > 0.01f)
                    {
                        if (slot.Role == TeamAIRole.DM && s == holderSlot)
                        {
                            blockDepth = TeamAIMath.Lerp(blockDepth, 0.02f, dropBlend);
                            lateral *= (1f - dropBlend);
                        }
                        else if (slot.Role == TeamAIRole.FB)
                            blockDepth += 0.18f * dropBlend;
                    }
                }
                else
                {
                    blockDepth = DefensiveBlockDepth(slot, phase, tactics, backThree);
                    // Cap 4-4-2 midfield-to-back-line gap cleanly <= 11-12 m in MidBlock/LowBlock (blockDepth <= 0.31)
                    // while letting high-press wide forwards stay high when pressing opponent build-up!
                    bool hpMidWing = phase == TeamAIPhase.MidBlock && slot.Role == TeamAIRole.W && tactics.PressingIntensity > 0.65f && ballDepth > 0.55f;
                    if (!backThree && !hpMidWing && (slot.Role == TeamAIRole.CM || slot.Role == TeamAIRole.W) &&
                        (phase == TeamAIPhase.MidBlock || phase == TeamAIPhase.LowBlock) && blockDepth > 0.31f)
                        blockDepth = 0.31f;
                    // Far-side horizontal tuck out of possession: squeeze far-side W & FB cleanly into far half-space
                    // so touchline traps & blocks stay tightly within 28-38 m width (3-5-2 far WB tucks inside |x| < 16 m!).
                    if (isFarSide)
                    {
                        float tuckFactor = (backThree && slot.Role == TeamAIRole.FB) ? 0.49f
                            : ((slot.Role == TeamAIRole.W || slot.Role == TeamAIRole.FB) ? 0.38f : 0.24f);
                        lateral *= 1f - tuckFactor * ballSideMag;
                    }
                    // Keep 3-5-2 CMs cleanly inside half-spaces out of possession too (never drifting onto WBs!).
                    if (backThree && slot.Role == TeamAIRole.CM)
                        lateral = (lateral < 0f ? -1f : 1f) * System.Math.Min(TeamAIMath.Abs(lateral), 0.38f);
                    // Keep centre-backs tightly spaced (8-12 m) when defending.
                    if (slot.Role == TeamAIRole.CB && !backThree)
                        lateral *= 0.84f;
                }

                float depth = line + blockDepth * blockLen;
                if (depth > 0.97f) depth = 0.97f;
                // In 3-back systems in possession, wing-backs hold BOTH touchlines symmetrically while CMs stay interior
                // inside half-spaces (|x| 10.8-15.8 m -> >= 11 m lateral separation from WBs!).
                float slotShift = (inPossession && backThree && slot.Role == TeamAIRole.FB) ? shift * 0.08f
                    : ((inPossession && backThree && slot.Role == TeamAIRole.CM) ? shift * 0.35f : shift);
                float slotWFrac = (inPossession && backThree && slot.Role == TeamAIRole.FB) ? System.Math.Max(widthFrac, 0.96f) : widthFrac;
                float x = lateral * slotWFrac * halfW * attackSign + slotShift;
                if (inPossession && backThree && slot.Role == TeamAIRole.FB)
                {
                    float wbMinAbsX = phase == TeamAIPhase.BuildUp ? 27.0f : 28.2f;
                    if (TeamAIMath.Abs(x) < wbMinAbsX) x = (lateral * attackSign >= 0f ? 1f : -1f) * wbMinAbsX;
                }
                else if (inPossession &&
                         (slot.Role == TeamAIRole.CM || (doublePivot && slot.Role == TeamAIRole.DM) || slot.Role == TeamAIRole.AM))
                {
                    // Anchor CMs, double-pivot DMs, and AM cleanly inside the [10.4, 15.6] m half-space corridors
                    // across BuildUp, Progression & FinalThird (keeps 4-2-3-1 inside <16 m wide channel & 3-5-2 CMs >=11 m inside WBs!).
                    float hsSide = (lateral * attackSign) >= 0f ? 1f : -1f;
                    float ax = TeamAIMath.Abs(x);
                    float maxHs = (backThree || doublePivot || slot.Role == TeamAIRole.AM) ? 14.6f : 16.0f;
                    float minHs = 10.6f;
                    if (ax < minHs) x = hsSide * (minHs + 0.5f);
                    else if (ax > maxHs) x = hsSide * (maxHs - 0.3f);
                }
                var p = new SimVec3(x, 0f, TeamAIMath.DepthToZ(depth, attackSign, pitch));
                anchors[s] = TeamAIMath.ClampToPitch(p, pitch, margin);
            }
            return line;
        }

        private static int CountRole(TeamAIFormation f, TeamAIRole role)
        {
            int n = 0;
            for (int s = 1; s < TeamAIFormations.SlotCount; s++) if (TeamAIFormations.GetSlot(f, s).Role == role) n++;
            return n;
        }

        /// <summary>The only DM slot of the formation, or -1 when it has none or two.</summary>
        public static int SingleHolder(TeamAIFormation f)
        {
            int found = -1;
            for (int s = 1; s < TeamAIFormations.SlotCount; s++)
            {
                if (TeamAIFormations.GetSlot(f, s).Role != TeamAIRole.DM) continue;
                if (found >= 0) return -1;
                found = s;
            }
            return found;
        }

        /// <summary>
        /// Out-of-possession block depth of a slot. Wide forwards (4-3-3, 3-4-3) track back into the midfield line in a
        /// mid or low block, so the side defends as a 4-5-1 / 5-4-1; back-four full-backs hold flat on the CB line
        /// (0.0) for coherent offside discipline; wing-backs drop into a back five in low blocks; strikers compress
        /// toward the block in settled defense so vertical compactness stays within 28-36 m.
        /// </summary>
        public static float DefensiveBlockDepth(in TeamAISlot slot, TeamAIPhase phase, TeamAITactics tactics, bool backThree)
        {
            float d = slot.BlockDepth;
            // Flat back-4 out of possession eliminates the concave V-chevron between CBs and FBs.
            if (!backThree && slot.Role == TeamAIRole.FB && d < 0.2f) return 0f;

            float drop;
            switch (phase)
            {
                case TeamAIPhase.LowBlock:
                case TeamAIPhase.SetPieceAgainst:
                    drop = 1f;
                    break;
                case TeamAIPhase.MidBlock:
                case TeamAIPhase.Recovery:
                    drop = 0.65f * TeamAIMath.Clamp01(1.25f - 0.8f * tactics.ForwardRuns);
                    break;
                case TeamAIPhase.HighPress:
                case TeamAIPhase.CounterPress:
                    // Keep wing-backs tucked slightly closer to CBs in high press for back-line integrity.
                    if (backThree && slot.Role == TeamAIRole.FB && d > 0.2f) return d * 0.72f;
                    return d;
                default:
                    return d;
            }
            // Wide forwards (4-3-3 BlockDepth 0.88) AND 4-2-3-1 wide mids (BlockDepth 0.72) drop into a flat midfield bank
            // (except high-pressing sides in MidBlock who keep wingers higher to spring coordinated pressing traps!).
            if (slot.Role == TeamAIRole.W && d > 0.65f)
            {
                float wDrop = (phase == TeamAIPhase.MidBlock && tactics.PressingIntensity > 0.65f) ? drop * 0.25f : drop;
                return TeamAIMath.Lerp(d, phase == TeamAIPhase.LowBlock ? 0.48f : 0.54f, wDrop);
            }
            if (backThree && slot.Role == TeamAIRole.FB && d > 0.05f) return TeamAIMath.Lerp(d, 0.01f, TeamAIMath.Clamp01(0.45f + 0.55f * drop));
            // Compress defending strikers smoothly by Depth so LowBlock/ParkTheBus sits ~23-26 m vs HighPress ~33-35 m.
            float stDefTarget = TeamAIMath.Lerp(0.92f, 0.98f, tactics.Depth);
            if (slot.Role == TeamAIRole.ST) return TeamAIMath.Lerp(d, phase == TeamAIPhase.LowBlock ? stDefTarget * 0.98f : stDefTarget, drop);
            return d;
        }
    }
}
