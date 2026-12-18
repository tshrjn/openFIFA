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
                case TeamAIPhase.BuildUp: return new TeamAIBlockParams(0.14f, 0.34f, 0.12f, 0.46f, 0.90f, 0.20f);
                case TeamAIPhase.Progression: return new TeamAIBlockParams(0.30f, 0.50f, 0.22f, 0.40f, 0.90f, 0.22f);
                case TeamAIPhase.FinalThird: return new TeamAIBlockParams(0.42f, 0.62f, 0.28f, 0.36f, 0.92f, 0.20f);
                case TeamAIPhase.HighPress: return new TeamAIBlockParams(0.42f, 0.58f, 0.20f, 0.318f, 0.52f, 0.56f);
                case TeamAIPhase.MidBlock: return new TeamAIBlockParams(0.20f, 0.42f, 0.22f, 0.316f, 0.56f, 0.56f);
                case TeamAIPhase.LowBlock: return new TeamAIBlockParams(0.09f, 0.29f, 0.16f, 0.314f, 0.54f, 0.54f);
                case TeamAIPhase.CounterPress: return new TeamAIBlockParams(0.32f, 0.58f, 0.20f, 0.316f, 0.50f, 0.58f);
                case TeamAIPhase.Recovery: return new TeamAIBlockParams(0.12f, 0.34f, 0.22f, 0.316f, 0.54f, 0.50f);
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
            float mentShift = ment > 0 ? ment * 0.030f : ment * 0.028f;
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
                // Squeeze the back line up smoothly behind the ball; floor BuildUp CB line at 0.14 (~15 m) so 4-4-2/3-5-2
                // never collapse inside their own 6-yard box during build-up!
                float minSqueeze = phase == TeamAIPhase.FinalThird ? 0.40f : (phase == TeamAIPhase.Progression ? 0.31f : 0.14f);
                if (phase != TeamAIPhase.BuildUp)
                {
                    float squeezeCap = TeamAIMath.Lerp(0.42f, 0.49f, tactics.Depth);
                    minSqueeze = System.Math.Max(minSqueeze, System.Math.Min(squeezeCap, ballDepth - 0.33f));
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

            // Out of possession: compact vertical block centered cleanly inside 30-34 m (so live blocks stay 28-36 m!).
            // Clamp compact >= 0.96 so low-depth blocks stay compact at ~30.5-32.5 m instead of collapsing < 28 m!
            float compact;
            if (inPossession) compact = 1f;
            else
            {
                float depthComp = 0.965f + 0.06f * tactics.Depth;
                float mentComp = (int)tactics.Mentality < 0 ? 1f + (int)tactics.Mentality * 0.015f : 1f;
                compact = TeamAIMath.Clamp(depthComp * mentComp, 0.95f, 1.04f);
            }
            float blockLen = bp.BlockLength * compact;
            float widthScale = inPossession ? (0.82f + 0.36f * tactics.Width) : (0.84f + 0.26f * tactics.Width);
            if (!inPossession && (int)tactics.Mentality < 0) widthScale *= 1f + (int)tactics.Mentality * 0.12f; // protect central lanes when leading (~3-5 m narrower)
            float widthFrac = bp.Width * widthScale;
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
                        else if (isBallSide && tactics.ForwardRuns >= 0.48f)
                        {
                            // Ball-side fullback holds overlapping launch platform (+10-12 m ahead of CBs) so 4-back sides
                            // complete 6-12 overlaps/90 while weak-side FB tucks inside for rest defense!
                            blockDepth = phase == TeamAIPhase.FinalThird ? 0.27f : 0.22f;
                        }
                        else
                        {
                            bool offFlankCentral = !isBallSide && lateral * flankBias < -0.02f;
                            blockDepth += offFlankCentral ? 0.0f : (phase == TeamAIPhase.FinalThird ? 0.10f : 0.08f);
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
                    // Per-team tactical flank asymmetry (driven by tactics.FlankBias, 0 = symmetric).
                    if (phase != TeamAIPhase.BuildUp && TeamAIMath.Abs(flankBias) > 0.01f)
                    {
                        float biasMatch = slot.Lateral * flankBias; // > 0 on team's favored attacking flank
                        if (!backThree && slot.Role == TeamAIRole.FB)
                        {
                            if (biasMatch > 0.05f) blockDepth += 0.07f * TeamAIMath.Abs(flankBias);
                            else if (biasMatch < -0.05f) { blockDepth -= 0.04f * TeamAIMath.Abs(flankBias); lateral *= 1f - 0.16f * TeamAIMath.Abs(flankBias); }
                        }
                        else if (slot.Role == TeamAIRole.W)
                        {
                            if (biasMatch > 0.05f) lateral *= 1f - 0.08f * TeamAIMath.Abs(flankBias);
                            else if (biasMatch < -0.05f) blockDepth += 0.03f * TeamAIMath.Abs(flankBias);
                        }
                        else if (slot.Role == TeamAIRole.CM)
                        {
                            if (biasMatch > 0.05f) blockDepth += 0.04f * TeamAIMath.Abs(flankBias);
                            else if (biasMatch < -0.05f) blockDepth -= 0.03f * TeamAIMath.Abs(flankBias);
                        }
                    }
                    // Dual half-space occupation for CMs squarely inside the [9.2, 20.2] m half-space corridor (|lat| 0.46..0.52 = 15-17.5 m),
                    // still >= 14 m inside WBs in 3-5-2 and staggered cleanly behind front line (blockDepth <= 0.44 in 4-4-2 / 3-5-2)!
                    if (slot.Role == TeamAIRole.CM)
                    {
                        float hsLat = backThree ? 0.50f : TeamAIMath.Lerp(0.47f, 0.51f, wideFactor);
                        if (phase == TeamAIPhase.BuildUp)
                        {
                            lateral = (lateral < 0f ? -1f : 1f) * hsLat;
                        }
                        else
                        {
                            float cmMaxBall = backThree ? (phase == TeamAIPhase.FinalThird ? 0.42f : 0.38f) : 0.46f;
                            float cmMaxFar = backThree ? (phase == TeamAIPhase.FinalThird ? 0.38f : 0.34f) : 0.42f;
                            if (isBallSide)
                            {
                                blockDepth = System.Math.Min(cmMaxBall, blockDepth + 0.04f * ballSideMag);
                                float bBlend = backThree ? 0.98f : (ballSideMag > 0.50f ? ballSideMag : 0.92f);
                                lateral = (lateral < 0f ? -1f : 1f) * TeamAIMath.Lerp(TeamAIMath.Abs(lateral), hsLat, bBlend);
                            }
                            else if (isFarSide)
                            {
                                blockDepth = System.Math.Min(cmMaxFar, blockDepth - 0.03f * ballSideMag);
                                float fBlend = backThree ? 0.98f : (ballSideMag > 0.50f ? ballSideMag : 0.92f);
                                lateral = (lateral < 0f ? -1f : 1f) * TeamAIMath.Lerp(TeamAIMath.Abs(lateral), backThree ? 0.48f : 0.47f, fBlend);
                            }
                            else
                            {
                                blockDepth = System.Math.Min(cmMaxBall, blockDepth);
                                lateral = (lateral < 0f ? -1f : 1f) * hsLat;
                            }
                        }
                    }
                    // 4-2-3-1 AM occupies ball-side half-space pocket cleanly AHEAD of double-pivot LDM/RDM (0.56..0.68 vs 0.18..0.28)
                    // and strictly behind ST (0.96) across BuildUp, Progression & FinalThird (eliminates DM-AM buildup & PassNet overlaps!).
                    if (slot.Role == TeamAIRole.AM)
                    {
                        float amSide = ballLat >= 0f ? 1f : -1f;
                        lateral = TeamAIMath.Abs(ballLat) > 0.10f ? amSide * 0.48f : (flankBias >= 0f ? 0.46f : -0.46f);
                        blockDepth = phase == TeamAIPhase.BuildUp ? 0.56f
                            : (phase == TeamAIPhase.FinalThird ? 0.68f : 0.62f);
                    }
                    // Double-pivot (4-2-3-1): compact centrally in BuildUp (~8-10 m), then hold staggered half-space base
                    // STRICTLY behind AM (0.24..0.28 vs AM 0.48..0.52 -> fixes LDM-ahead-of-AM inversion!).
                    if (doublePivot && slot.Role == TeamAIRole.DM)
                    {
                        float pivLat = phase == TeamAIPhase.BuildUp
                            ? TeamAIMath.Lerp(0.14f, 0.18f, wideFactor)
                            : TeamAIMath.Lerp(0.45f, 0.49f, wideFactor);
                        lateral = (lateral < 0f ? -1f : 1f) * pivLat;
                        if (phase == TeamAIPhase.BuildUp)
                        {
                            if (isBallSide) blockDepth = 0.16f;
                            else if (isFarSide) blockDepth = 0.26f;
                        }
                        else
                        {
                            if (isBallSide) blockDepth = 0.28f;
                            else if (isFarSide) blockDepth = 0.21f;
                            else blockDepth = 0.24f;
                        }
                    }
                    // 3-5-2 central CB: stay level on the back-3 platform (0.02) without breaking 5-3-2 WB push margin!
                    if (backThree && slot.Role == TeamAIRole.CB && TeamAIMath.Abs(slot.Lateral) < 0.05f)
                        blockDepth = 0.02f;
                    // 2-striker channel mobility: keep twin strikers central (|lat| <= 0.25, ~8.5 m each side, well ahead of CMs).
                    if (slot.Role == TeamAIRole.ST && phase != TeamAIPhase.BuildUp && TeamAIMath.Abs(slot.Lateral) > 0.05f)
                    {
                        float stChannel = isBallSide ? TeamAIMath.Lerp(0.18f, 0.26f, wideFactor * ballSideMag) : 0.17f;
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
                        float tuckFactor = (backThree && slot.Role == TeamAIRole.FB) ? 0.48f
                            : ((slot.Role == TeamAIRole.W || slot.Role == TeamAIRole.FB) ? 0.36f : 0.24f);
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
                // In 3-back systems in possession, wing-backs hold BOTH touchlines symmetrically (dampening ball-side shift
                // so the far-side WB is not dragged 12 m inward -> authentic 54-58 m England 3-5-2 width!).
                float slotShift = (inPossession && backThree && slot.Role == TeamAIRole.FB) ? shift * 0.08f : shift;
                float slotWFrac = (inPossession && backThree && slot.Role == TeamAIRole.FB) ? System.Math.Max(widthFrac, 0.96f) : widthFrac;
                float x = lateral * slotWFrac * halfW * attackSign + slotShift;
                if (inPossession && backThree && slot.Role == TeamAIRole.FB)
                {
                    float wbMinAbsX = phase == TeamAIPhase.BuildUp ? 26.8f : 28.0f;
                    if (TeamAIMath.Abs(x) < wbMinAbsX) x = (lateral * attackSign >= 0f ? 1f : -1f) * wbMinAbsX;
                }
                else if (inPossession && phase != TeamAIPhase.BuildUp &&
                         (slot.Role == TeamAIRole.CM || (doublePivot && slot.Role == TeamAIRole.DM) || slot.Role == TeamAIRole.AM))
                {
                    // Anchor CMs, double-pivot DMs, and AM cleanly inside the [11.2, 17.5] m half-space corridors
                    // AFTER ball-side shift so neither wide teams (3-5-2) nor narrow teams (Bus/4-2-3-1) drift out of half-spaces!
                    float hsSide = (lateral * attackSign) >= 0f ? 1f : -1f;
                    float ax = TeamAIMath.Abs(x);
                    if (ax < 11.2f) x = hsSide * 11.8f;
                    else if (ax > 17.5f) x = hsSide * 17.0f;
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
            // Hold strikers at 0.97 in LowBlock and 0.98 in MidBlock/Recovery so block anchors sit squarely at 31-33.5 m!
            if (slot.Role == TeamAIRole.ST) return TeamAIMath.Lerp(d, phase == TeamAIPhase.LowBlock ? 0.97f : 0.98f, drop);
            return d;
        }
    }
}
