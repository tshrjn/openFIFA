# OpenFootball Master 5x+ Variant Animation Matrix & Parametric Architecture

> **Design Goal:** Eliminate repetitive robotic single-clip football animation by giving every **Off-Ball**, **On-Ball**, and **Goalkeeper** action family **at least 5 distinct, biomechanically authentic variants** (totaling **44 categories / 237 variants** implemented in `AnimationVariantCatalog`; the 6 dead-ball strike variants in §3 row 16 are planned), selected deterministically from **player parameters** (locomotion archetype, height/build, preferred foot, composure, aggression, skill stars, fatigue, role) and **match scenario parameters** (speed, turn angle, ball height/velocity, approach angle, defender pressure distance, contact side, wet turf, urgency, set-piece state).

---

## 1. Generalizable Parametric Trigger System

Instead of picking animations randomly or hardcoding player-specific clips, every variant is tagged with soft scoring affinities across two parameter vectors (`PlayerAnimProfile` + `AnimScenarioContext`, implemented in [`AnimationVariantCatalog.cs`](../OpenFifa/Assets/Scripts/Core/AnimationSync/AnimationVariantCatalog.cs)):

### Player Parameters (`PlayerAnimProfile`)
| Parameter | Range / Enum | Drives |
|---|---|---|
| `StrideStyle` | `Explosive`, `Controlled`, `Lengthy`, `TechnicalAgile`, `StockyPower` | Sprint posture, arm carry, dribble CG, stepover cadence, shoulder-barge leverage |
| `HeightCm` | `165–204` | Stride length, header takeoff arch, GK reach vs collapse-dive preference |
| `PreferredFoot` | `Right`, `Left` | Auto-mirroring (`Mirror` param) + weak-foot hurried/compact variants |
| `SkillStars` | `1–5` | Gates EA FC 1★–3★ (and 4★–5★) skill families + flair pass/touch variants |
| `Composure01` | `0.0–1.0` | Clean velvet first touch & disguised passes vs rushed emergency pokes under pressure |
| `Aggression01` | `0.0–1.0` | Heavy shoulder-barge, assertive box jostling, GK punch vs safe catch |
| `Fatigue01` | `0.0–1.0` | Heavy-shoulder walk/jog, hands-on-hips idle, heavier dribble touch, slower recovery |
| `Role` | `GK`, `CB`, `FB`, `DM`, `CM`, `AM`, `W`, `ST` | Scanning cadence, defensive jockey stance, box-edge waiting posture, run curves |

### Scenario Parameters (`AnimScenarioContext`)
| Parameter | Range / Enum | Drives |
|---|---|---|
| `SpeedRatio` | `0.0–1.0` | Stand → Walk → Jog → Sprint + standing vs running skill/tackle/pass variants |
| `TurnAngleDeg` | `-180..+180` | Sharp 90° plant-cut, 180° drop-hip pivot, curved run-in-behind, outside-foot curl |
| `BallHeightM` | `0.0–3.2` | Ground pass/shot vs half-volley (`0.25–0.65m`) vs volley (`0.65–1.35m`) vs chest/header (`>1.35m`) |
| `BallSpeedMps` | `0–38` | Cushion trap vs bobble/reflex parry vs high-velocity power-shot dive |
| `ApproachAngleDeg` | `-180..+180` | Side-foot vs trivela vs cut-back vs back-to-goal shield/layoff |
| `PressureDistM` | `0.3–10.0` | Open technical wind-up vs tight-space quick-trigger snap / stretched emergency action |
| `ContactSide` | `None`, `Left`, `Right`, `Front`, `Back` | Shoulder-barge direction, shield arm bar, contested aerial clash, poke-from-behind |
| `WetTurf` | `bool` | Long hydroplane slide tackle, sliding GK low gather, wet-ball bobble re-secure |
| `Urgency01` | `0.0–1.0` | Quick throw/roll counter vs calm slow distribution; last-minute lunge/sprint |
| `SetPiece` | `None`, `Corner`, `FreeKick`, `Penalty`, `ThrowIn`, `GoalKick` | Wall jump, decoy run, dead-ball strike, box jostling |

---

## 2. Off-Ball Animation Matrix (16 Categories — 87 Variants)

| # | Category | Min 5x Variants (Clip IDs) | Key Player & Scenario Triggers |
|---|---|---|---|
| 1 | **Stand / Idle** (7) | `Off_Stand_BallWatch`, `Off_Stand_Scan360`, `Off_Stand_ReadyCrouch`, `Off_Stand_FatigueHips`, `Off_Stand_CallForPass`, `Off_Stand_OrganizePoint`, `Off_Stand_SetPieceBounce` | Role (CM/DM scans 360°), `Fatigue01 > 0.7` (hands on hips), ball proximity (`ReadyCrouch`), open lane (`CallForPass`), `SetPiece != None` |
| 2 | **Walk** (6) | `Off_Walk_RelaxedUpright`, `Off_Walk_TacticalScan`, `Off_Walk_FatiguedHeavy`, `Off_Walk_BackpedalDrift`, `Off_Walk_LateralDrift`, `Off_Walk_SetPieceApproach` | `SpeedRatio 0.08–0.28`, `Fatigue01`, facing vs travel angle (back/side drift), `SetPiece` |
| 3 | **Run / Jog** (6) | `Off_Run_MidfielderSmooth`, `Off_Run_PresserCompact`, `Off_Run_CurvedArcChannel`, `Off_Run_BackpedalTrack`, `Off_Run_LateralCover`, `Off_Run_FatiguedHeavy` | `SpeedRatio 0.28–0.72`, `TurnAngleDeg` (curved arc), `Aggression01` (presser), `Fatigue01`, defensive tracking |
| 4 | **Sprint** (6) | `Off_Sprint_ExplosiveLowDrive` (Mbappé/Saka), `Off_Sprint_LengthyPower` (Haaland), `Off_Sprint_TechnicalGlide` (Ødegaard), `Off_Sprint_CurvedInBehind`, `Off_Sprint_EmergencyChase`, `Off_Sprint_ShoulderLocked` | `StrideStyle` (`Explosive` / `Lengthy` / `TechnicalAgile`), `Urgency01 > 0.8`, `ContactSide != None`, `TurnAngleDeg` |
| 5 | **Starts, Stops & Cuts** (6) | `Off_Cut_ExplosiveLaunch3Step`, `Off_Cut_HardTwoFootBrake`, `Off_Cut_Sharp90OutsidePlant`, `Off_Cut_180DropHipPivot`, `Off_Cut_WrongFootRecover`, `Off_Cut_CurvedDecelDrift` | Acceleration delta, `TurnAngleDeg` (`>65°`, `>135°`), `StrideStyle`, `WetTurf` |
| 6 | **Defensive Jockey & Contain** (5) | `Off_Jockey_LowWideShuffle`, `Off_Jockey_SprintCloseDown`, `Off_Jockey_BackpedalDelay`, `Off_Jockey_HalfTurnShowWide`, `Off_Jockey_FeintBiteRecover` | Out of possession + `PressureDistM < 4.5m`, `SpeedRatio`, opponent skill-fake trigger |
| 7 | **Jumping & Aerial Duels** (6) | `Off_Jump_StandingVertical`, `Off_Jump_RunningOneFootSoar`, `Off_Jump_ContestedShoulderClash`, `Off_Jump_BackwardsArch`, `Off_Jump_HighKneeChallenge`, `Off_Jump_CushionLanding` | `BallHeightM > 1.6m`, `SpeedRatio`, `PressureDistM < 1.3m` (contested), `HeightCm`, `Aggression01` |
| 8 | **Pushing & Physical Jostling** (5) | `Off_Push_ForearmSpaceCheck`, `Off_Push_BoxSetPieceJostle`, `Off_Push_RunBlockScreen`, `Off_Push_ShirtTugGrapple`, `Off_Push_HeavyPushRecoil` | `ContactSide`, `PressureDistM < 1.1m`, `Aggression01`, `SetPiece == Corner/FreeKick` |
| 9 | **Shoulder-to-Shoulder Challenges** (5) | `Off_Shoulder_SprintBarge`, `Off_Shoulder_LowCGSealOut`, `Off_Shoulder_StepAcrossLean`, `Off_Shoulder_BumpStumble`, `Off_Shoulder_HeavyRebound` | High `SpeedRatio` + `ContactSide == Left/Right`, `StrideStyle == StockyPower/Lengthy`, physical duel outcome |
| 10 | **Standing Tackles** (5) | `Off_TackleStand_FrontBlock`, `Off_TackleStand_PokeToeLunge`, `Off_TackleStand_SideWrapHook`, `Off_TackleStand_TrailingFlick`, `Off_TackleStand_MissReachStumble` | `ApproachAngleDeg` (front/side/behind), `PressureDistM`, `Aggression01`, tackle result |
| 11 | **Slide Tackles** (5) | `Off_TackleSlide_ClassicSideHook`, `Off_TackleSlide_DesperationBlock`, `Off_TackleSlide_FrontToePoke`, `Off_TackleSlide_WetHydroplane`, `Off_TackleSlide_LateScrambleUp` | `SpeedRatio > 0.6`, `ApproachAngleDeg`, `WetTurf`, `Urgency01` |
| 12 | **Interceptions & Shot Blocks** (5) | `Off_Intercept_LowBootStretch`, `Off_Intercept_MidAirThighCut`, `Off_Intercept_SlidingLaneCut`, `Off_Block_TorsoTurnCrouch`, `Off_Block_SplitLegGoalLine` | Incoming `BallSpeedMps` & `BallHeightM`, shot vs pass trajectory, `Urgency01` |
| 13 | **Falls, Stumbles & Recoveries** (5) | `Off_Fall_AnkleClipTrip`, `Off_Fall_ShoulderSideRoll`, `Off_Stumble_StayUpRecover`, `Off_Fall_FoulTumble`, `Off_GetUp_RapidPushSprint` | Foul severity, `ContactSide`, `Composure01` / balance, `Urgency01` |
| 14 | **Off-Ball Calls & Reactions** (5) | `Off_React_ArmRaiseRunCall`, `Off_React_DoubleHandFeetDemand`, `Off_React_OffsideLineRaise`, `Off_React_MissedChanceHandsHead`, `Off_React_RefAppealFrustration` | Open space trigger, offside call, near-miss event, foul whistle |
| 15 | **Celebrations** (5) | `Off_Celeb_KneeSlide`, `Off_Celeb_JumpFistPump`, `Off_Celeb_ArmsWideCornerRun`, `Off_Celeb_CalmDownJog`, `Off_Celeb_TeammateGroupHug` | Goal scored, `Urgency01` (late winner), `StrideStyle` / player personality seed |
| 16 | **Set-Piece Off-Ball** (5) | `Off_SetPiece_WallJumpProtect`, `Off_SetPiece_ShortCornerDecoy`, `Off_SetPiece_NearPostDart`, `Off_SetPiece_BoxEdgeReady`, `Off_SetPiece_ThrowInLaunch` | `SetPiece` context (`FreeKick`, `Corner`, `Penalty`, `ThrowIn`) |

---

## 3. On-Ball Animation Matrix (16 Categories — 89 Variants implemented)

> Row 13 is two catalog categories (`OnBall_Skill2StarBodyFeint`, `OnBall_Skill2StarStepover`). Row 16 (Dead-Ball / Set-Piece Strikes) is **planned and not yet in `AnimCategory`**; set-piece context currently only biases variants via the `SetPiece` tag.

| # | Category | Min 5x Variants (Clip IDs) | Key Player & Scenario Triggers |
|---|---|---|---|
| 1 | **First Touch & Reception** (7) | `On_Touch_VelvetInsideCushion`, `On_Touch_DirectionalTurnOneTouch`, `On_Touch_OutsideFlickIntoStride`, `On_Touch_ChestTrapDrop`, `On_Touch_ThighCushion`, `On_Touch_SoleDeadStop`, `On_Touch_StretchedRescue` | `BallHeightM` (ground / thigh `0.6–1.05m` / chest `1.05–1.55m`), `BallSpeedMps`, `Composure01`, `TurnAngleDeg`, `PressureDistM` |
| 2 | **Dribbling** (6) | `On_Drib_TightAgileControl` (L1/LB), `On_Drib_ControlledMidfieldJog`, `On_Drib_KnockOnSprintPush`, `On_Drib_ExplosiveWingerWeave`, `On_Drib_OutsideBootCarry`, `On_Drib_FatiguedHeavyTouch` | `SpeedRatio`, `StrideStyle`, `PressureDistM`, `Fatigue01`, `TurnAngleDeg` |
| 3 | **Shielding & Hold-Up** (5) | `On_Shield_BackToGoalWidePin`, `On_Shield_SideRollOff`, `On_Shield_SoleTrapTurn`, `On_Shield_ForearmFendPress`, `On_Shield_FatiguedStumbleHold` | `ContactSide == Back/Left/Right`, `PressureDistM < 1.2m`, `Fatigue01`, `StrideStyle` |
| 4 | **Standard Ground Pass** (5) | `On_Pass_CrispInsideShort`, `On_Pass_FirstTimeCushionLayoff`, `On_Pass_NoLookDisguised`, `On_Pass_OpenHipReverse`, `On_Pass_OffBalanceEmergency` | `ApproachAngleDeg`, `PressureDistM`, `Composure01`, first-time vs settled |
| 5 | **Low / Driven Pass** (5) | `On_LowPass_LacesLaserFizz`, `On_LowPass_SkimmingLineBreaker`, `On_LowPass_FirmInsidePunch`, `On_LowPass_DrivenBoxCutback`, `On_LowPass_WeakFootHurried` | Pass speed `> 20 m/s`, `PreferredFoot` match, box cutback angle, `PressureDistM` |
| 6 | **Through Ball** (5) | `On_Through_OutsideFootCurl`, `On_Through_DisguisedInsideSlide`, `On_Through_LoftedChipOverTop`, `On_Through_FirstTimeRoundCorner`, `On_Through_SprintAngledWeight` | `BallHeightM` (ground vs lofted), `Composure01`, `SpeedRatio`, `ApproachAngleDeg` |
| 7 | **Chip / Lob Pass & Switch** (5) | `On_ChipPass_DiagonalSwitchPing`, `On_ChipPass_ClippedHalfVolley`, `On_ChipPass_DinkOverSlide`, `On_ChipPass_BackspinLongBall`, `On_ChipPass_PressuredScoop` | Pass distance `> 25m`, `PressureDistM` (dink over slide), `BallHeightM` |
| 8 | **Crosses** (5) | `On_Cross_EarlyWhippedInswing`, `On_Cross_BylineDrivenLow`, `On_Cross_BackPostFloated`, `On_Cross_CutBackPullback`, `On_Cross_StretchedTouchline` | Crossing zone, `SpeedRatio`, `PressureDistM`, `ApproachAngleDeg` |
| 9 | **Shooting (Standard, Finesse & Power)** (6) | `On_Shot_FullLacesPower`, `On_Shot_InsideFinesseCurl`, `On_Shot_LowDrivenAcrossGK`, `On_Shot_QuickTriggerSnap`, `On_Shot_TrivelaOutsideBend`, `On_Shot_OffBalanceFalling` | Shot type, `PressureDistM < 1.5m` (quick snap), `ApproachAngleDeg` (trivela/finesse), `Composure01` |
| 10 | **Chip Shot & Delicate Finishes** (5) | `On_ChipShot_ClassicScoopOverGK`, `On_ChipShot_TightAngleDink`, `On_ChipShot_ToePokeLob`, `On_ChipShot_InStrideDelicate`, `On_ChipShot_FirstTimeLift` | GK rushing distance, `SpeedRatio`, `ApproachAngleDeg`, `Composure01` |
| 11 | **Volleys, Half-Volleys & Headers** (6) | `On_Volley_SideWinderWaist`, `On_Volley_RisingHalfVolley`, `On_Volley_AcrobaticScissor`, `On_Header_ToweringPowerDown`, `On_Header_GlancingNearPost`, `On_Header_DivingHorizontal` | `BallHeightM` (`0.35–0.75m` half-volley, `0.75–1.35m` volley, `>1.35m` header), `ApproachAngleDeg`, `Urgency01` |
| 12 | **EA FC 1★ Skills** (5) | `On_Skill1_DirectionalNutmeg`, `On_Skill1_StandingJuggleTap`, `On_Skill1_OpenUpFakeShot`, `On_Skill1_FlickUpLift`, `On_Skill1_FirstTimeFeintTurn` | `SkillStars >= 1`, `SpeedRatio`, first-time reception vs standing |
| 13 | **EA FC 2★ — Body Feints & Stepovers** (10) | **Body Feints (5):** `On_Feint_SubtleShoulderDrop`, `On_Feint_ExplosiveDeepLean`, `On_Feint_StandingDoubleFeint`, `On_Feint_TightAgileSway`, `On_Feint_SprintDipCut`<br>**Stepovers (5):** `On_Stepover_SingleCrisp`, `On_Stepover_DoubleScissors`, `On_Stepover_ExplosiveBurst`, `On_Stepover_StandingSlowBait`, `On_Stepover_ReverseOut` | `SkillStars >= 2`, `StrideStyle`, `SpeedRatio`, `PressureDistM`, `TurnAngleDeg` |
| 14 | **EA FC 2★ — Ball Rolls, Drag Backs & Stop-Go** (6) | `On_Skill2_BallRollLateral`, `On_Skill2_QuickBallRolls`, `On_Skill2_DragBack180`, `On_Skill2_FeintForwardTurn`, `On_Skill2_BigFeintStride`, `On_Skill2_StopAndGoBurst` | `SkillStars >= 2`, `SpeedRatio`, `TurnAngleDeg`, `PressureDistM` |
| 15 | **EA FC 3★ Skills (Workhorse Turns & Chops)** (8) | `On_Skill3_HeelFlick`, `On_Skill3_Roulette360`, `On_Skill3_FakeLeftGoRight`, `On_Skill3_HeelChopCut`, `On_Skill3_LateralHeelToHeel`, `On_Skill3_RonaldoChop`, `On_Skill3_BerbaSpinTurn`, `On_Skill3_ExplosiveStepover` | `SkillStars >= 3`, `SpeedRatio`, `TurnAngleDeg`, `StrideStyle` |
| 16 | **Dead-Ball / Set-Piece Strikes** (6, *planned*) | `On_SetPiece_CurledFreeKick`, `On_SetPiece_KnucklePowerFK`, `On_SetPiece_StutterPenalty`, `On_SetPiece_PowerCornerPenalty`, `On_SetPiece_PanenkaChipPen`, `On_SetPiece_InswingCornerWhip` | `SetPiece` (`FreeKick`, `Penalty`, `Corner`), `Composure01`, power vs curl |

---

## 4. Goalkeeper Animation Matrix (12 Categories — 61 Variants)

| # | Category | Min 5x Variants (Clip IDs) | Key GK & Scenario Triggers |
|---|---|---|---|
| 1 | **Set Position & Footwork** (5) | `Gk_Move_AthleticSetStance`, `Gk_Move_RapidLateralShuffle`, `Gk_Move_CrossStepReposition`, `Gk_Move_LobBackpedalRetreat`, `Gk_Move_1v1NarrowCrouchStalk` | Ball distance/speed, lateral shift speed, lob trajectory, 1v1 attacker distance |
| 2 | **Low Diving Saves** (5) | `Gk_SaveLow_SharpCollapseDrop`, `Gk_SaveLow_FullExtBottomCorner`, `Gk_SaveLow_LateFingertipPush`, `Gk_SaveLow_SmotherHoldTuck`, `Gk_SaveLow_WetTurfSlideGather` | `BallHeightM < 0.65m`, `BallSpeedMps`, lateral reach distance, `WetTurf` |
| 3 | **Mid-Height Diving Saves** (5) | `Gk_SaveMid_TwoHandStrongCatch`, `Gk_SaveMid_SingleHandParryWide`, `Gk_SaveMid_CloseReflexPalm`, `Gk_SaveMid_WrongFootReverseDive`, `Gk_SaveMid_GatherRollCushion` | `BallHeightM 0.65–1.55m`, `BallSpeedMps`, shot distance, momentum direction |
| 4 | **High / Top-Corner Diving Saves** (5) | `Gk_SaveHigh_TopHandTipOverBar`, `Gk_SaveHigh_BackpedalLobTip`, `Gk_SaveHigh_TwoHandCornerSnatch`, `Gk_SaveHigh_CrossBodyReach`, `Gk_SaveHigh_ArcingFullStretch` | `BallHeightM > 1.55m`, lob vs rocket shot, `HeightCm`, lateral reach |
| 5 | **Close-Range Reflex, Leg & Star Saves** (5) | `Gk_Reflex_SplitLegKickSave`, `Gk_Reflex_SpreadingStarBlock`, `Gk_Reflex_PointBlankChestParry`, `Gk_Reflex_KneelingTrailLeg`, `Gk_Reflex_DoubleSaveScramble` | Shot distance `< 8m`, `BallHeightM < 0.9m`, rapid follow-up rebound |
| 6 | **Parrying Grounded Passes & Low Shots** (5) | `Gk_Parry_SafeLateralPalmCorner`, `Gk_Parry_GroundedCrossTipFar`, `Gk_Parry_CrouchDownCushion`, `Gk_Parry_StretchedBootCutback`, `Gk_Parry_BouncingSkidderDeflect` | Grounded pass/cutback/shot across 6-yard box, `BallSpeedMps`, `WetTurf` |
| 7 | **Catching Crosses & High Claims (Aerial)** (6) | `Gk_Catch_HighKneeDominantClaim`, `Gk_Catch_ContestedTrafficLeap`, `Gk_Catch_RunOutPluckSixYard`, `Gk_Catch_BackpedalUnderBar`, `Gk_Catch_ChestGatherClean`, `Gk_Catch_WetBobbleReSecure` | Cross `BallHeightM > 1.8m`, `PressureDistM` (traffic), `WetTurf`, run-out speed |
| 8 | **Punching & Clearing Crosses** (5) | `Gk_Punch_TwoFistPowerClear`, `Gk_Punch_SingleFistFlyingOver`, `Gk_Punch_BackSafetyCorner`, `Gk_Punch_ContestedBodyShield`, `Gk_Punch_LowDivingFistOffHead` | Heavy box traffic (`PressureDistM < 1.4m`), `Aggression01`, `WetTurf`, high velocity cross |
| 9 | **1v1 Smothering & Sweeper-Keeper** (5) | `Gk_1v1_SlidingFeetSmother`, `Gk_1v1_BraveSnatchThroughLegs`, `Gk_Sweeper_OutsideBoxSlideClear`, `Gk_Sweeper_RushHeaderClear`, `Gk_1v1_DelayStandSpread` | Breakaway distance, inside vs outside penalty box, `Aggression01` |
| 10 | **Throwing & Hand Distribution** (5) | `Gk_Throw_UnderarmBowlRoll`, `Gk_Throw_SideArmFullbackSling`, `Gk_Throw_JavelinOverarmCounter`, `Gk_Throw_BaseballFlatLong`, `Gk_Throw_FakePumpHold` | Target distance (`<15m` roll, `15–28m` side-arm, `>28m` javelin/baseball), `Urgency01` |
| 11 | **Foot Distribution & Kicking** (5) | `Gk_Kick_LowDrivenSideVolley`, `Gk_Kick_LoftedDropKickPunt`, `Gk_Kick_RollOutShortPass`, `Gk_Kick_PressuredFirstTimeHoof`, `Gk_Kick_GoalKickRunUpStrike` | Target distance, `PressureDistM`, `SetPiece == GoalKick`, `Composure01` |
| 12 | **GK Reactions, Recovery & Organizing** (5) | `Gk_React_RapidDiveToFeetUp`, `Gk_React_PushUpLineDoubleWave`, `Gk_React_PostConcedeGroundSlam`, `Gk_React_FreeKickWallPoint`, `Gk_React_BigSaveFistPump` | Post-dive recovery, goal conceded, free-kick wall setup, big save event |

---

## 5. Production Rollout Architecture (How We Author & Scale 240+ Clips Cleanly)

1. **Layer 1 — Deterministic Parametric Selector (`OpenFifa.Core`)**: Implemented in [`AnimationVariantCatalog.cs`](../OpenFifa/Assets/Scripts/Core/AnimationSync/AnimationVariantCatalog.cs) + [`AnimationVariantCatalogTests.cs`](../OpenFifa/Assets/Tests/Editor/AnimationSync/AnimationVariantCatalogTests.cs). Every gameplay/sim event resolves a deterministic `AnimVariantSpec` from `(AnimCategory, PlayerAnimProfile, AnimScenarioContext)` — zero allocations, zero randomness, 100% reproducible in replays and tests.
2. **Layer 2 — Pose-Warped & Mocap-Retargeted Clip Generation (Blender 5.2 + Unity `FootballAnimationBuilder`)**:
   - Base locomotion & signature styles (`Explosive`, `Lengthy`, `TechnicalAgile`, `Fatigued`) are generated via parametric muscle-curve overlays + retargeted CC0 mocap clips (Quaternius UAL + CMU/LAFAN1 CC0 sports/locomotion retargeted in Blender onto `Athlete.fbx`).
   - Action & GK variants share contact-locked timing frames (`ContactFraction`) so `AnimationSyncPlanner` + `ContactIkSolver` guarantees exact boot-to-ball and glove-to-ball contact across all 5x variants without foot sliding.
3. **Layer 3 — Procedural Upper-Body & Head-Look Additives (Runtime)**:
   - Additive head-scan (`Off_Stand_Scan360`, `Off_Walk_TacticalScan`), fatigue shoulder slump, wet-turf slip micro-correction, and upper-body physical arm-bar IK multiply clip variety multiplicatively without exploding Animator state count.
