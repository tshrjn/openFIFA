using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor
{
    [TestFixture]
    [Category("FID_CONTROLS")]
    public class GamepadControlTests
    {
        private const float Dt = 1f / 60f;

        /// <summary>Presses <paramref name="face"/> with <paramref name="mods"/> held, holds it, releases, and returns the fired intent.</summary>
        private float _clock;

        private ControlIntent PressAndRelease(GamepadControlResolver r, GamepadButton face, GamepadButton mods,
            float holdSeconds, bool crossingZone = false)
        {
            float t = _clock + 1f;
            r.Tick(new GamepadFrame(mods), ControlContext.Attack(t, true, crossingZone));
            t += Dt;
            r.Tick(new GamepadFrame(mods | face), ControlContext.Attack(t, true, crossingZone));
            t += holdSeconds;
            r.Tick(new GamepadFrame(mods | face), ControlContext.Attack(t, true, crossingZone));
            t += Dt;
            var fired = r.Tick(new GamepadFrame(mods), ControlContext.Attack(t, true, crossingZone));
            _clock = t;
            return fired;
        }

        [Test]
        public void Classic_FaceButtons_ResolveToClassicRoles()
        {
            var r = new GamepadControlResolver(ControlPreset.Classic());
            Assert.AreEqual(ControlAction.Pass, PressAndRelease(r, GamepadButton.South, GamepadButton.None, 0.1f).Action);
            Assert.AreEqual(ControlAction.Shoot, PressAndRelease(r, GamepadButton.East, GamepadButton.None, 0.1f).Action);
            Assert.AreEqual(ControlAction.Lob, PressAndRelease(r, GamepadButton.West, GamepadButton.None, 0.1f).Action);
            Assert.AreEqual(ControlAction.ThroughBall, PressAndRelease(r, GamepadButton.North, GamepadButton.None, 0.1f).Action);
        }

        [Test]
        public void Classic_ShotModifiers_ResolveChipFinesseAndPowerShot()
        {
            var r = new GamepadControlResolver(ControlPreset.Classic());
            Assert.AreEqual(ControlAction.ChipShot,
                PressAndRelease(r, GamepadButton.East, GamepadButton.LeftShoulder, 0.1f).Action);
            Assert.AreEqual(ControlAction.FinesseShot,
                PressAndRelease(r, GamepadButton.East, GamepadButton.RightShoulder, 0.1f).Action);
            Assert.AreEqual(ControlAction.PowerShot,
                PressAndRelease(r, GamepadButton.East, GamepadButton.LeftShoulder | GamepadButton.RightShoulder, 0.1f).Action);
        }

        /// <summary>Presses <paramref name="face"/> (with <paramref name="mods"/>), then presses LT during the charge, then releases.</summary>
        private ControlIntent KickThenTrigger(GamepadControlResolver r, GamepadButton face, GamepadButton mods)
        {
            float t = _clock + 1f;
            r.Tick(new GamepadFrame(mods), ControlContext.Attack(t, true));
            t += Dt;
            r.Tick(new GamepadFrame(mods | face), ControlContext.Attack(t, true));
            t += 0.1f;
            r.Tick(new GamepadFrame(mods | face | GamepadButton.LeftTrigger), ControlContext.Attack(t, true));
            t += Dt;
            var fired = r.Tick(new GamepadFrame(mods | GamepadButton.LeftTrigger), ControlContext.Attack(t, true));
            _clock = t;
            return fired;
        }

        [Test]
        public void ShootThenLeftTrigger_IsKnuckleShot_InBothPresets()
        {
            var classic = new GamepadControlResolver(ControlPreset.Classic());
            Assert.AreEqual(ControlAction.KnuckleShot, KickThenTrigger(classic, GamepadButton.East, GamepadButton.None).Action);
            var alt = new GamepadControlResolver(ControlPreset.Alternate());
            Assert.AreEqual(ControlAction.KnuckleShot, KickThenTrigger(alt, GamepadButton.West, GamepadButton.None).Action);
        }

        [Test]
        public void LeftTriggerHeldThenShoot_IsNormalShot_ShieldIsNotKnuckle()
        {
            var r = new GamepadControlResolver(ControlPreset.Classic());
            Assert.AreEqual(ControlAction.Shoot,
                PressAndRelease(r, GamepadButton.East, GamepadButton.LeftTrigger, 0.1f).Action);
            var alt = new GamepadControlResolver(ControlPreset.Alternate());
            Assert.AreEqual(ControlAction.Shoot,
                PressAndRelease(alt, GamepadButton.West, GamepadButton.LeftTrigger, 0.1f).Action);
        }

        [Test]
        public void LeftTriggerHeldThenShoot_KeepsShieldingWhileCharging()
        {
            var r = new GamepadControlResolver(ControlPreset.Classic());
            float t = 1f;
            r.Tick(new GamepadFrame(GamepadButton.LeftTrigger), ControlContext.Attack(t, true));
            t += Dt;
            var charging = r.Tick(new GamepadFrame(GamepadButton.LeftTrigger | GamepadButton.East), ControlContext.Attack(t, true));
            Assert.IsTrue((charging.Held & ControlHeld.Shield) != 0);
            Assert.IsTrue(r.IsCharging);
        }

        [Test]
        public void LeftTriggerAndShoot_SameTick_IsNormalShot()
        {
            var r = new GamepadControlResolver(ControlPreset.Classic());
            float t = 1f;
            r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(t, true));
            t += Dt;
            r.Tick(new GamepadFrame(GamepadButton.East | GamepadButton.LeftTrigger), ControlContext.Attack(t, true));
            t += 0.1f;
            r.Tick(new GamepadFrame(GamepadButton.East | GamepadButton.LeftTrigger), ControlContext.Attack(t, true));
            t += Dt;
            var fired = r.Tick(new GamepadFrame(GamepadButton.LeftTrigger), ControlContext.Attack(t, true));
            Assert.AreEqual(ControlAction.Shoot, fired.Action);
        }

        [Test]
        public void LeftTriggerHeld_ReleasedAndPressedAgainDuringCharge_IsKnuckle()
        {
            var r = new GamepadControlResolver(ControlPreset.Classic());
            float t = 1f;
            r.Tick(new GamepadFrame(GamepadButton.LeftTrigger), ControlContext.Attack(t, true));
            t += Dt;
            r.Tick(new GamepadFrame(GamepadButton.LeftTrigger | GamepadButton.East), ControlContext.Attack(t, true));
            t += 0.05f;
            r.Tick(new GamepadFrame(GamepadButton.East), ControlContext.Attack(t, true));
            t += 0.05f;
            r.Tick(new GamepadFrame(GamepadButton.East | GamepadButton.LeftTrigger), ControlContext.Attack(t, true));
            t += Dt;
            var fired = r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(t, true));
            Assert.AreEqual(ControlAction.KnuckleShot, fired.Action);
        }

        [Test]
        public void ShootThenLeftTrigger_OverridesShoulderModifiers()
        {
            var r = new GamepadControlResolver(ControlPreset.Classic());
            Assert.AreEqual(ControlAction.KnuckleShot,
                KickThenTrigger(r, GamepadButton.East, GamepadButton.RightShoulder).Action);
            Assert.AreEqual(ControlAction.KnuckleShot,
                KickThenTrigger(r, GamepadButton.East, GamepadButton.LeftShoulder | GamepadButton.RightShoulder).Action);
        }

        [Test]
        public void LeftTrigger_PressedDuringShotCharge_IsKnuckle()
        {
            var r = new GamepadControlResolver(ControlPreset.Classic());
            float t = 1f;
            r.Tick(new GamepadFrame(GamepadButton.East), ControlContext.Attack(t, true));
            t += 0.1f;
            r.Tick(new GamepadFrame(GamepadButton.East | GamepadButton.LeftTrigger), ControlContext.Attack(t, true));
            t += Dt;
            var fired = r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(t, true));
            Assert.AreEqual(ControlAction.KnuckleShot, fired.Action);
        }

        [Test]
        public void LeftTrigger_DoesNotChangeOtherKicks()
        {
            var r = new GamepadControlResolver(ControlPreset.Classic());
            Assert.AreEqual(ControlAction.Pass, PressAndRelease(r, GamepadButton.South, GamepadButton.LeftTrigger, 0.1f).Action);
            Assert.AreEqual(ControlAction.ThroughBall, PressAndRelease(r, GamepadButton.North, GamepadButton.LeftTrigger, 0.1f).Action);
            Assert.AreEqual(ControlAction.Lob, PressAndRelease(r, GamepadButton.West, GamepadButton.LeftTrigger, 0.1f).Action);
            Assert.AreEqual(ControlAction.Pass, KickThenTrigger(r, GamepadButton.South, GamepadButton.None).Action);
            Assert.AreEqual(ControlAction.Lob, KickThenTrigger(r, GamepadButton.West, GamepadButton.None).Action);
            Assert.AreEqual(ControlAction.Shoot, PressAndRelease(r, GamepadButton.East, GamepadButton.None, 0.1f).Action);
        }

        [Test]
        public void KnuckleShot_IsAShotKick()
        {
            Assert.IsTrue(ControlIntent.IsShotAction(ControlAction.KnuckleShot));
            Assert.IsTrue(ControlIntent.IsKickAction(ControlAction.KnuckleShot));
            Assert.IsFalse(ControlIntent.IsShotAction(ControlAction.SkillMove));
        }

        [Test]
        public void Alternate_ShotModifiers_ResolveFinessePowerShotAndChip()
        {
            var r = new GamepadControlResolver(ControlPreset.Alternate());
            Assert.AreEqual(ControlAction.Shoot, PressAndRelease(r, GamepadButton.West, GamepadButton.None, 0.1f).Action);
            Assert.AreEqual(ControlAction.FinesseShot,
                PressAndRelease(r, GamepadButton.West, GamepadButton.LeftShoulder, 0.1f).Action);
            Assert.AreEqual(ControlAction.PowerShot,
                PressAndRelease(r, GamepadButton.West, GamepadButton.RightShoulder, 0.1f).Action);
            Assert.AreEqual(ControlAction.ChipShot,
                PressAndRelease(r, GamepadButton.West, GamepadButton.LeftShoulder | GamepadButton.RightShoulder, 0.1f).Action);
            Assert.AreEqual(ControlAction.Lob, PressAndRelease(r, GamepadButton.East, GamepadButton.None, 0.1f).Action);
        }

        [Test]
        public void PassModifiers_RightShoulder_DrivenPass_LeftShoulderThrough_LobbedThrough()
        {
            var r = new GamepadControlResolver(ControlPreset.Classic());
            Assert.AreEqual(ControlAction.DrivenPass,
                PressAndRelease(r, GamepadButton.South, GamepadButton.RightShoulder, 0.1f).Action);
            Assert.AreEqual(ControlAction.LobbedThrough,
                PressAndRelease(r, GamepadButton.North, GamepadButton.LeftShoulder, 0.1f).Action);
            Assert.AreEqual(ControlAction.DrivenThrough,
                PressAndRelease(r, GamepadButton.North, GamepadButton.LeftShoulder | GamepadButton.RightShoulder, 0.1f).Action);
            Assert.AreEqual(ControlAction.DrivenLob,
                PressAndRelease(r, GamepadButton.West, GamepadButton.LeftShoulder | GamepadButton.RightShoulder, 0.1f).Action);
        }

        [Test]
        public void Lob_InCrossingZone_BecomesCross()
        {
            var r = new GamepadControlResolver();
            Assert.AreEqual(ControlAction.Cross,
                PressAndRelease(r, GamepadButton.West, GamepadButton.None, 0.1f, crossingZone: true).Action);
        }

        [Test]
        public void Modifier_PressedDuringHold_StillApplies()
        {
            var r = new GamepadControlResolver();
            r.Tick(new GamepadFrame(GamepadButton.East), ControlContext.Attack(0f));
            r.Tick(new GamepadFrame(GamepadButton.East | GamepadButton.RightShoulder), ControlContext.Attack(0.05f));
            var fired = r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(0.1f));
            Assert.AreEqual(ControlAction.FinesseShot, fired.Action);
        }

        [Test]
        public void HoldTime_LongerHold_GivesMorePower()
        {
            var r = new GamepadControlResolver();
            float tap = PressAndRelease(r, GamepadButton.East, GamepadButton.None, 0.05f).Power;
            float full = PressAndRelease(r, GamepadButton.East, GamepadButton.None, 1.5f).Power;
            Assert.Greater(full, tap);
            Assert.AreEqual(1f, full, 1e-5f);
        }

        [Test]
        public void ChargingKick_ReportsChargeForPowerBar()
        {
            var r = new GamepadControlResolver();
            r.Tick(new GamepadFrame(GamepadButton.East), ControlContext.Attack(0f));
            var mid = r.Tick(new GamepadFrame(GamepadButton.East), ControlContext.Attack(0.5f));
            Assert.AreEqual(ControlAction.None, mid.Action);
            Assert.Greater(mid.Charge, 0.1f);
            Assert.Less(mid.Charge, 1f);
        }

        [Test]
        public void ReleaseDuringWindUp_FiresOnContactFrame()
        {
            var r = new GamepadControlResolver();
            r.Tick(new GamepadFrame(GamepadButton.East), ControlContext.Attack(0f, canStrike: false));
            var released = r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(0.2f, canStrike: false));
            Assert.AreEqual(ControlAction.None, released.Action);
            Assert.IsTrue(released.KickBuffered);

            var waiting = r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(0.3f, canStrike: false));
            Assert.AreEqual(ControlAction.None, waiting.Action);

            var contact = r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(0.4f, canStrike: true));
            Assert.AreEqual(ControlAction.Shoot, contact.Action);
            Assert.Greater(contact.Power, 0f);
            Assert.IsFalse(contact.KickBuffered);
        }

        [Test]
        public void BufferedKick_AfterWindowExpires_IsDropped()
        {
            var r = new GamepadControlResolver();
            r.Tick(new GamepadFrame(GamepadButton.South), ControlContext.Attack(0f, canStrike: false));
            r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(0.1f, canStrike: false));
            var late = r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(0.1f + r.Settings.BufferWindowSeconds + 0.05f, canStrike: true));
            Assert.AreEqual(ControlAction.None, late.Action);
        }

        [Test]
        public void ShootTwice_BeforeContact_BecomesLowShot()
        {
            var r = new GamepadControlResolver();
            r.Tick(new GamepadFrame(GamepadButton.East), ControlContext.Attack(0f, canStrike: false));
            r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(0.05f, canStrike: false));
            r.Tick(new GamepadFrame(GamepadButton.East), ControlContext.Attack(0.1f, canStrike: false));
            r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(0.15f, canStrike: false));
            var contact = r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(0.2f, canStrike: true));
            Assert.AreEqual(ControlAction.LowShot, contact.Action);
        }

        [Test]
        public void Defence_FaceButtons_TackleSlideAndContain()
        {
            var r = new GamepadControlResolver();
            Assert.AreEqual(ControlAction.Tackle, r.Tick(new GamepadFrame(GamepadButton.East), ControlContext.Defence(0f)).Action);
            r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Defence(0.1f));
            Assert.AreEqual(ControlAction.SlideTackle, r.Tick(new GamepadFrame(GamepadButton.West), ControlContext.Defence(0.2f)).Action);
            r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Defence(0.3f));
            var contain = r.Tick(new GamepadFrame(GamepadButton.South), ControlContext.Defence(0.4f));
            Assert.AreEqual(ControlAction.Contain, contain.Action);
            Assert.IsTrue((contain.Held & ControlHeld.Contain) != 0);
        }

        [Test]
        public void Defence_TriggersAndShoulders_JockeyTeammatePressSwitch()
        {
            var r = new GamepadControlResolver();
            var jockey = r.Tick(new GamepadFrame(GamepadButton.LeftTrigger), ControlContext.Defence(0f));
            Assert.AreEqual(ControlAction.Jockey, jockey.Action);
            var press = r.Tick(new GamepadFrame(GamepadButton.RightShoulder), ControlContext.Defence(0.1f));
            Assert.AreEqual(ControlAction.TeammatePress, press.Action);
            var sw = r.Tick(new GamepadFrame(GamepadButton.LeftShoulder), ControlContext.Defence(0.2f));
            Assert.AreEqual(ControlAction.SwitchPlayer, sw.Action);
            Assert.IsFalse(sw.DirectionalSwitch);
        }

        [Test]
        public void RightStickFlick_AttackSkillMove_DefenceDirectionalSwitch()
        {
            var r = new GamepadControlResolver();
            var skill = r.Tick(new GamepadFrame(GamepadButton.None, default, new ControlVec2(1f, 0f)), ControlContext.Attack(0f));
            Assert.AreEqual(ControlAction.SkillMove, skill.Action);
            Assert.AreEqual(Direction8.Right, skill.SkillDirection);

            // Holding the stick does not repeat the flick.
            var hold = r.Tick(new GamepadFrame(GamepadButton.None, default, new ControlVec2(1f, 0f)), ControlContext.Attack(0.1f));
            Assert.AreEqual(ControlAction.None, hold.Action);

            r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Defence(0.2f));
            var sw = r.Tick(new GamepadFrame(GamepadButton.None, default, new ControlVec2(0f, -1f)), ControlContext.Defence(0.3f));
            Assert.AreEqual(ControlAction.SwitchPlayer, sw.Action);
            Assert.IsTrue(sw.DirectionalSwitch);
            Assert.AreEqual(-1f, sw.Aim.Y, 1e-5f);
        }

        [Test]
        public void Sprint_RightTrigger_SetsSprintInAttackAndDefence()
        {
            var r = new GamepadControlResolver();
            Assert.IsTrue(r.Tick(new GamepadFrame(GamepadButton.RightTrigger), ControlContext.Attack(0f)).Sprint);
            Assert.IsTrue(r.Tick(new GamepadFrame(GamepadButton.RightTrigger), ControlContext.Defence(0.1f)).Sprint);
        }

        [Test]
        public void LosingPossession_WhileCharging_CancelsKick()
        {
            var r = new GamepadControlResolver();
            r.Tick(new GamepadFrame(GamepadButton.East), ControlContext.Attack(0f));
            r.Tick(new GamepadFrame(GamepadButton.East), ControlContext.Defence(0.1f));
            var after = r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(0.2f));
            Assert.AreEqual(ControlAction.None, after.Action);
        }

        [Test]
        public void Dpad_UpThenLeft_IssuesTeamPress()
        {
            var r = new GamepadControlResolver();
            Assert.AreEqual(TacticCommand.None, r.Tick(new GamepadFrame(GamepadButton.DpadUp), ControlContext.Attack(0f)).Tactic);
            r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(0.1f));
            Assert.AreEqual(TacticCommand.TeamPress, r.Tick(new GamepadFrame(GamepadButton.DpadLeft), ControlContext.Attack(0.2f)).Tactic);
        }

        [Test]
        public void Dpad_SecondPressTooLate_StartsNewSequence()
        {
            var r = new GamepadControlResolver();
            r.Tick(new GamepadFrame(GamepadButton.DpadUp), ControlContext.Attack(0f));
            r.Tick(new GamepadFrame(GamepadButton.None), ControlContext.Attack(0.1f));
            Assert.AreEqual(TacticCommand.None, r.Tick(new GamepadFrame(GamepadButton.DpadUp), ControlContext.Attack(2f)).Tactic);
        }

        [Test]
        public void LeftStick_InsideDeadZone_IsZero()
        {
            var r = new GamepadControlResolver();
            var i = r.Tick(new GamepadFrame(GamepadButton.None, new ControlVec2(0.1f, 0.05f)), ControlContext.Attack(0f));
            Assert.AreEqual(0f, i.Move.Magnitude, 1e-6f);
            var full = r.Tick(new GamepadFrame(GamepadButton.None, new ControlVec2(0f, 1f)), ControlContext.Attack(0.1f));
            Assert.AreEqual(1f, full.Move.Magnitude, 1e-5f);
        }
    
        [Test]
        public void TriggerHeld_PressAt055_ReleaseBelow035()
        {
            Assert.IsFalse(GamepadControlResolver.TriggerHeld(0.5f, false));
            Assert.IsTrue(GamepadControlResolver.TriggerHeld(0.56f, false));
            Assert.IsTrue(GamepadControlResolver.TriggerHeld(0.4f, true), "held trigger stays held above the release threshold");
            Assert.IsFalse(GamepadControlResolver.TriggerHeld(0.34f, true));
        }

        [Test]
        public void Tick_LeftTriggerHoveringNearHalf_ShieldDoesNotChatter()
        {
            var r = new GamepadControlResolver();
            float t = 0f;
            Assert.AreEqual(0, (int)(r.Tick(new GamepadFrame(GamepadButton.None) { LeftTrigger = 0.5f }, ControlContext.Attack(t)).Held & ControlHeld.Shield),
                "0.5 is below the press threshold");
            t += Dt;
            Assert.AreNotEqual(0, (int)(r.Tick(new GamepadFrame(GamepadButton.None) { LeftTrigger = 0.6f }, ControlContext.Attack(t)).Held & ControlHeld.Shield));
            // A resting finger wobbling 0.4..0.55 (the old 0.5 threshold flipped every frame) keeps shielding.
            foreach (float v in new[] { 0.45f, 0.52f, 0.4f, 0.55f, 0.38f, 0.49f })
            {
                t += Dt;
                var held = r.Tick(new GamepadFrame(GamepadButton.None) { LeftTrigger = v }, ControlContext.Attack(t)).Held;
                Assert.AreNotEqual(0, (int)(held & ControlHeld.Shield), "LT " + v);
            }
            t += Dt;
            Assert.AreEqual(0, (int)(r.Tick(new GamepadFrame(GamepadButton.None) { LeftTrigger = 0.3f }, ControlContext.Attack(t)).Held & ControlHeld.Shield));
            t += Dt;
            Assert.AreEqual(0, (int)(r.Tick(new GamepadFrame(GamepadButton.None) { LeftTrigger = 0.5f }, ControlContext.Attack(t)).Held & ControlHeld.Shield),
                "released: needs 0.55 again");
        }

        [Test]
        public void Tick_RightTriggerHysteresis_SprintHeldUntilBelow035()
        {
            var r = new GamepadControlResolver();
            Assert.IsFalse(r.Tick(new GamepadFrame(GamepadButton.None) { RightTrigger = 0.54f }, ControlContext.Attack(0f)).Sprint);
            Assert.IsTrue(r.Tick(new GamepadFrame(GamepadButton.None) { RightTrigger = 0.7f }, ControlContext.Attack(Dt)).Sprint);
            Assert.IsTrue(r.Tick(new GamepadFrame(GamepadButton.None) { RightTrigger = 0.36f }, ControlContext.Attack(2 * Dt)).Sprint);
            Assert.IsFalse(r.Tick(new GamepadFrame(GamepadButton.None) { RightTrigger = 0.2f }, ControlContext.Attack(3 * Dt)).Sprint);
        }

        [Test]
        public void SuperCancel_LtPlusRtInAttack_CancelsChargeAndSetsFlag()
        {
            var r = new GamepadControlResolver();
            r.Tick(new GamepadFrame(GamepadButton.East), ControlContext.Attack(0f, canStrike: false));
            Assert.IsTrue(r.IsCharging);
            var cancelled = r.Tick(new GamepadFrame(GamepadButton.LeftTrigger | GamepadButton.RightTrigger), ControlContext.Attack(Dt, canStrike: false));
            Assert.IsTrue(cancelled.SuperCancel);
            Assert.IsFalse(r.IsCharging);
            Assert.IsFalse(cancelled.KickBuffered);
            Assert.AreEqual(0, (int)(cancelled.Held & ControlHeld.Shield));
        }

        [Test]
        public void TimedFinishPressed_DuringShotWindup_FiresWithoutChargingNewShot()
        {
            var r = new GamepadControlResolver();
            var tap = r.Tick(new GamepadFrame(GamepadButton.East), ControlContext.Attack(0.2f, canStrike: false, crossingZone: false, inShotWindup: true));
            Assert.IsTrue(tap.TimedFinishPressed);
            Assert.IsFalse(r.IsCharging);
        }

        [Test]
        public void ShootThenLeftTrigger_WithFinesseAngle_IsTrivelaShot()
        {
            var r = new GamepadControlResolver(ControlPreset.Classic());
            var straight = new ControlVec2(0f, 1f);
            var angled = new ControlVec2(0.8f, 0.6f);
            r.Tick(new GamepadFrame(GamepadButton.None, straight), ControlContext.Attack(0f));
            r.Tick(new GamepadFrame(GamepadButton.East, straight), ControlContext.Attack(Dt));
            r.Tick(new GamepadFrame(GamepadButton.East | GamepadButton.LeftTrigger, angled), ControlContext.Attack(0.1f));
            var fired = r.Tick(new GamepadFrame(GamepadButton.LeftTrigger, angled), ControlContext.Attack(0.12f));
            Assert.AreEqual(ControlAction.TrivelaShot, fired.Action);
        }

        [Test]
        public void Defence_KeeperRushAndSprintJockey_SetFlags()
        {
            var r = new GamepadControlResolver();
            var rush = r.Tick(new GamepadFrame(GamepadButton.North), ControlContext.Defence(0f));
            Assert.IsTrue(rush.KeeperRush);
            Assert.IsTrue((rush.Held & ControlHeld.KeeperRush) != 0);

            var sj = r.Tick(new GamepadFrame(GamepadButton.LeftTrigger | GamepadButton.RightTrigger), ControlContext.Defence(Dt));
            Assert.IsTrue(sj.SprintJockey);
            Assert.IsTrue((sj.Held & ControlHeld.SprintJockey) != 0);
            Assert.AreEqual(ControlAction.Jockey, sj.Action);
        }

        [Test]
        public void Attack_ControlledSprint_AgileStrafe_TriggerRun_CallShort_PassAndGo()
        {
            var r = new GamepadControlResolver(ControlPreset.Classic());
            var cs = r.Tick(new GamepadFrame(GamepadButton.RightShoulder), ControlContext.Attack(0f));
            Assert.IsTrue(cs.ControlledSprint);
            Assert.IsTrue(cs.CallShort);
            Assert.IsTrue((cs.Held & ControlHeld.ControlledSprint) != 0);

            var agile = r.Tick(new GamepadFrame(GamepadButton.LeftShoulder), ControlContext.Attack(Dt));
            Assert.IsTrue(agile.AgileStrafe);
            Assert.IsTrue(agile.TriggerRun);
            Assert.IsTrue((agile.Held & ControlHeld.AgileStrafe) != 0);

            // LB + Pass -> Pass with PassAndGo flag
            var png = PressAndRelease(r, GamepadButton.South, GamepadButton.LeftShoulder, 0.1f);
            Assert.AreEqual(ControlAction.Pass, png.Action);
            Assert.IsTrue(png.PassAndGo);
        }
}
}
