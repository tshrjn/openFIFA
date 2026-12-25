using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor.AnimationSync
{
    [TestFixture]
    [Category("Animation")]
    public class AnimationVariantCatalogTests
    {
        [Test]
        public void EveryCategory_HasAtLeastFiveUniqueVariants_WithValidMetadata()
        {
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (AnimCategory cat in Enum.GetValues(typeof(AnimCategory)))
            {
                var variants = AnimationVariantCatalog.GetVariants(cat);
                Assert.GreaterOrEqual(variants.Length, AnimationVariantCatalog.MinVariantsPerCategory,
                    $"Category {cat} must have >= {AnimationVariantCatalog.MinVariantsPerCategory} variants");

                for (int i = 0; i < variants.Length; i++)
                {
                    var v = variants[i];
                    Assert.IsFalse(string.IsNullOrEmpty(v.ClipId), $"{cat}[{i}] missing ClipId");
                    Assert.IsFalse(string.IsNullOrEmpty(v.FallbackState), $"{cat}[{i}] missing FallbackState");
                    Assert.Greater(v.DurationSec, 0.2f, $"{v.ClipId} duration");
                    Assert.That(v.ContactFraction, Is.InRange(0f, 1f), $"{v.ClipId} contact fraction");
                    Assert.IsTrue(seenIds.Add(v.ClipId), $"Duplicate ClipId {v.ClipId}");
                }
            }

            Assert.GreaterOrEqual(AnimationVariantCatalog.TotalVariantCount, 230);
        }

        [Test]
        public void SprintVariants_DifferentiateByPlayerArchetype()
        {
            var ctx = new AnimScenarioContext(speedRatio: 0.95f);
            var explosive = new PlayerAnimProfile(stride: StrideArchetype.Explosive, heightCm: 178, seed: 7);
            var lengthy = new PlayerAnimProfile(stride: StrideArchetype.Lengthy, heightCm: 195, seed: 9);
            var agile = new PlayerAnimProfile(stride: StrideArchetype.TechnicalAgile, heightCm: 178, composure01: 0.9f, seed: 8);

            var rExp = AnimationVariantCatalog.SelectVariant(AnimCategory.OffBall_Sprint, explosive, ctx);
            var rLen = AnimationVariantCatalog.SelectVariant(AnimCategory.OffBall_Sprint, lengthy, ctx);
            var rAgi = AnimationVariantCatalog.SelectVariant(AnimCategory.OffBall_Sprint, agile, ctx);

            Assert.AreEqual("Off_Sprint_ExplosiveLowDrive", rExp.Spec.ClipId);
            Assert.AreEqual("Off_Sprint_LengthyPower", rLen.Spec.ClipId);
            Assert.AreEqual("Off_Sprint_TechnicalGlide", rAgi.Spec.ClipId);
            Assert.Greater(rExp.SpeedScale, rLen.SpeedScale, "Shorter explosive player has brisker stride cadence");
        }

        [Test]
        public void SlideTackle_WetTurf_SelectsHydroplaneVariant()
        {
            var defender = new PlayerAnimProfile(stride: StrideArchetype.Controlled, aggression01: 0.5f);
            var wet = new AnimScenarioContext(speedRatio: 0.9f, wetTurf: true);
            var res = AnimationVariantCatalog.SelectVariant(AnimCategory.OffBall_SlideTackle, defender, wet);
            Assert.AreEqual("Off_TackleSlide_WetHydroplane", res.Spec.ClipId);
        }

        [Test]
        public void OnBall_Skill2StarBodyFeintAndStepover_RespondToSpeedAndArchetype()
        {
            var explosiveWinger = new PlayerAnimProfile(stride: StrideArchetype.Explosive, skillStars: 3, composure01: 0.6f);
            var standingCtx = new AnimScenarioContext(speedRatio: 0.05f, pressureDistM: 1.2f);
            var sprintCtx = new AnimScenarioContext(speedRatio: 0.90f, urgency01: 0.85f);

            var standFeint = AnimationVariantCatalog.SelectVariant(AnimCategory.OnBall_Skill2StarBodyFeint, explosiveWinger, standingCtx);
            var sprintFeint = AnimationVariantCatalog.SelectVariant(AnimCategory.OnBall_Skill2StarBodyFeint, explosiveWinger, sprintCtx);
            Assert.AreNotEqual(standFeint.Spec.ClipId, sprintFeint.Spec.ClipId);

            var standStep = AnimationVariantCatalog.SelectVariant(AnimCategory.OnBall_Skill2StarStepover, explosiveWinger, standingCtx);
            var sprintStep = AnimationVariantCatalog.SelectVariant(AnimCategory.OnBall_Skill2StarStepover, explosiveWinger, sprintCtx);
            Assert.AreEqual("On_Stepover_ExplosiveBurst", sprintStep.Spec.ClipId);
            Assert.AreNotEqual(standStep.Spec.ClipId, sprintStep.Spec.ClipId);
        }

        [Test]
        public void Goalkeeper_CrossClaimVsPunchVsGroundedParry_SelectContextualVariants()
        {
            var keeper = new PlayerAnimProfile(isGoalkeeper: true, composure01: 0.85f, aggression01: 0.8f);

            var highClaim = AnimationVariantCatalog.SelectVariant(
                AnimCategory.Gk_CatchCrossAerial, keeper,
                new AnimScenarioContext(ballHeightM: 2.3f, pressureDistM: 3.5f));
            Assert.AreEqual("Gk_Catch_HighKneeDominantClaim", highClaim.Spec.ClipId);

            var contestedPunch = AnimationVariantCatalog.SelectVariant(
                AnimCategory.Gk_PunchClear, keeper,
                new AnimScenarioContext(ballHeightM: 2.2f, pressureDistM: 1.0f, contactSide: ContactSide.Front));
            Assert.AreEqual("Gk_Punch_ContestedBodyShield", contestedPunch.Spec.ClipId);

            var wetGroundedParry = AnimationVariantCatalog.SelectVariant(
                AnimCategory.Gk_ParryGrounded, keeper,
                new AnimScenarioContext(ballHeightM: 0.15f, wetTurf: true, ballSpeedMps: 14f));
            Assert.AreEqual("Gk_Parry_BouncingSkidderDeflect", wetGroundedParry.Spec.ClipId);
        }

        [Test]
        public void Selection_IsDeterministic_AndRespectsMirror()
        {
            var p = new PlayerAnimProfile(preferredFoot: ActionSide.Right, skillStars: 3, seed: 42);
            var ctx = new AnimScenarioContext(requestedSide: ActionSide.Left, ballHeightM: 0.1f, targetDistM: 26f, ballSpeedMps: 22f);
            var a = AnimationVariantCatalog.SelectVariant(AnimCategory.OnBall_LowPass, p, ctx);
            var b = AnimationVariantCatalog.SelectVariant(AnimCategory.OnBall_LowPass, p, ctx);
            Assert.AreEqual(a.Spec.ClipId, b.Spec.ClipId);
            Assert.IsTrue(a.Mirror);
        }

        [Test]
        public void SelectVariant_SkillStarsBelowEveryVariant_ReturnsInvalid()
        {
            var oneStar = new PlayerAnimProfile(skillStars: 1);
            var threeStar = new PlayerAnimProfile(skillStars: 3);
            var ctx = new AnimScenarioContext(speedRatio: 0.9f);

            var denied3 = AnimationVariantCatalog.SelectVariant(AnimCategory.OnBall_Skill3Star, oneStar, ctx);
            var denied2 = AnimationVariantCatalog.SelectVariant(AnimCategory.OnBall_Skill2StarStepover, oneStar, ctx);
            Assert.IsFalse(denied3.IsValid, $"1-star player must not get 3-star skill, got {denied3.Spec.ClipId}");
            Assert.IsFalse(denied2.IsValid, $"1-star player must not get 2-star skill, got {denied2.Spec.ClipId}");

            var allowed = AnimationVariantCatalog.SelectVariant(AnimCategory.OnBall_Skill3Star, threeStar, ctx);
            Assert.IsTrue(allowed.IsValid);
            Assert.LessOrEqual(allowed.Spec.MinSkillStars, 3);
        }

        [Test]
        public void SelectVariant_SeedTieBreaker_NeverOverridesBetterContextScore()
        {
            // Base tag scores lie on a 0.05 grid; the seed tie-breaker must stay below that step so it
            // only reorders genuinely tied variants.
            var rng = new Random(1234);
            foreach (AnimCategory cat in Enum.GetValues(typeof(AnimCategory)))
            {
                for (int n = 0; n < 40; n++)
                {
                    var ctx = new AnimScenarioContext(
                        speedRatio: (float)rng.NextDouble(),
                        turnAngleDeg: rng.Next(0, 120),
                        ballHeightM: (float)rng.NextDouble() * 2.5f,
                        ballSpeedMps: rng.Next(0, 30),
                        pressureDistM: (float)rng.NextDouble() * 5f,
                        wetTurf: rng.Next(4) == 0,
                        urgency01: (float)rng.NextDouble(),
                        targetDistM: rng.Next(0, 40));

                    int baseline = int.MinValue;
                    for (int seed = 0; seed < 16; seed++)
                    {
                        var r = AnimationVariantCatalog.SelectVariant(cat, new PlayerAnimProfile(seed: seed), ctx);
                        int bucket = (int)Math.Floor(r.Score / 0.05f + 1e-3f);
                        if (seed == 0) baseline = bucket;
                        Assert.AreEqual(baseline, bucket,
                            $"{cat}: seed {seed} picked {r.Spec.ClipId} (score {r.Score}) from a lower context-score tier");
                    }
                }
            }
        }
    }
}
