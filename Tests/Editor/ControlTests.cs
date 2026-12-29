using System.Linq;
using nadena.dev.modular_avatar.core;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.Contact.Components;
using VRC.SDK3.Dynamics.Constraint.Components;
using VRC.SDKBase;
using static Solris.Nenkorori.SleepParameters;
using Tracking = VRC.SDKBase.VRC_AnimatorTrackingControl.TrackingType;

namespace Solris.Nenkorori.Tests
{
    // Run the generated state machines with Unity's clock and transitions.
    // The client normally supplies sensor values and responds to SDK driver callbacks.
    public sealed class ControlTests
    {
        NenkororiSettings settings;
        SleepSensors sensors;
        Animator animator;
        AnimatorController controller, fx;
        ContactManager contacts, previousContacts;

        [SetUp]
        public void Create()
        {
            var avatar = new GameObject("Avatar");
            Transform Bone(string name)
            {
                var bone = new GameObject(name).transform;
                bone.SetParent(avatar.transform, false);
                return bone;
            }
            settings = avatar.AddComponent<NenkororiSettings>();
            settings.autoCorrection = true;
            settings.correctionDelay = .4f;
            settings.correctionHold = .6f;
            settings.recoveryDelay = .2f;
            settings.blendTime = settings.rollGrace = .1f;
            var preset = ScriptableObject.CreateInstance<SleepPreset>();
            preset.poses[0].clip = new AnimationClip { name = "SitSleepUp_Straight" };
            settings.presets.Add(preset);
            settings.presets.Add(ScriptableObject.CreateInstance<SleepPreset>());
            preset.poses[0].position.y = .02f;
            var samples = new PoseSample[2, 4];
            for (int p = 0; p < 2; p++)
            for (int d = 0; d < 4; d++)
                samples[p, d] = new PoseSample
                {
                    head = new Vector3(0, .3f, 0), hips = new Vector3(0, .2f, .4f),
                    feet = new Vector3(0, .1f, .8f + .1f * d - .2f * p), headRotation = Quaternion.identity
                };
            var offset = settings.presets[1].poses[2].position = new Vector3(.1f, 0, .04f);
            samples[1, 2].head += offset;
            samples[1, 2].hips += offset;
            samples[1, 2].feet += offset;
            sensors = new SleepSensors(avatar.transform, Bone("Head"), Bone("Hip"), Bone("Chest"), settings,
                Quaternion.identity);
            controller = new AnimatorController();
            SleepControls.Build(controller, sensors, settings, samples);
            fx = (AnimatorController)sensors.root.GetComponent<ModularAvatarMergeAnimator>().animator;
            animator = sensors.root.gameObject.AddComponent<Animator>();
            VRC_AvatarParameterDriver.OnApplySettings += Apply;
            animator.runtimeAnimatorController = fx;
            animator.Rebind();
            animator.SetBool("IsLocal", true);
            animator.SetBool(Enabled, true);
            foreach (var receiver in sensors.root.GetComponentsInChildren<VRCContactReceiver>(true))
                animator.SetFloat(receiver.parameter, .5f);
            SetYaw(0);
            Tick(.5f);
        }

        [TearDown]
        public void Dispose()
        {
            VRC_AvatarParameterDriver.OnApplySettings -= Apply;
            if (contacts)
            {
                contacts.Dispose();
                ContactManager.Inst = previousContacts;
            }
            Object.DestroyImmediate(settings.presets[0].poses[0].clip);
            foreach (var preset in settings.presets) Object.DestroyImmediate(preset);
            Object.DestroyImmediate(settings.gameObject);
            Object.DestroyImmediate(controller);
            Object.DestroyImmediate(fx);
        }

        void Apply(VRC_AvatarParameterDriver driver, Animator target)
        {
            if (target != animator || driver.localOnly && !target.GetBool("IsLocal")) return;
            foreach (var p in driver.parameters)
            {
                float value = p.value;
                if (p.type == VRC_AvatarParameterDriver.ChangeType.Copy)
                    value = fx.parameters.Single(parameter => parameter.name == p.source).type == AnimatorControllerParameterType.Int
                        ? target.GetInteger(p.source) : target.GetFloat(p.source);
                if (p.convertRange)
                    value = Mathf.Lerp(p.destMin, p.destMax, Mathf.InverseLerp(p.sourceMin, p.sourceMax, value));
                switch (fx.parameters.Single(parameter => parameter.name == p.name).type)
                {
                    case AnimatorControllerParameterType.Bool: target.SetBool(p.name, value > 0); break;
                    case AnimatorControllerParameterType.Int: target.SetInteger(p.name, (int)value); break;
                    default: target.SetFloat(p.name, value); break;
                }
            }
        }

        void Tick(float seconds)
        {
            for (int i = 0; i < Mathf.RoundToInt(seconds * 60); i++) animator.Update(1f / 60);
        }

        void SetYaw(float degrees)
        {
            var forward = Quaternion.AngleAxis(degrees, Vector3.up) * Vector3.forward;
            animator.SetFloat(SleepSensors.RootX, .5f + forward.x / SleepSensors.DirectionSpan);
            animator.SetFloat(SleepSensors.RootZ, .5f + forward.z / SleepSensors.DirectionSpan);
        }

        VRCRotationConstraint Heading => sensors.root.GetComponentsInChildren<VRCRotationConstraint>()
            .Single(c => c.name == "Heading reference");

        // Use the SDK's projection of each sphere against its generated box.
        void SampleHead(Vector3 offset, Vector3 angles, float yaw = 0)
        {
            sensors.root.GetComponentsInChildren<VRCPositionConstraint>().Single(c =>
                c.name == "Head position").transform.localPosition = new Vector3(0, .1f, -.4f) + offset;
            sensors.root.GetComponentsInChildren<VRCRotationConstraint>().Single(c =>
                c.name == "Head rotation").transform.localRotation = Quaternion.Euler(angles);
            Heading.transform.localRotation = Quaternion.AngleAxis(-yaw, Vector3.up);
            ReadContacts();
        }

        void ReadContacts()
        {
            // A contact registers once. Reuse its collision world across frames.
            if (!contacts)
            {
                previousContacts = ContactManager.Inst;
                contacts = settings.gameObject.AddComponent<ContactManager>();
                ContactManager.Inst = contacts;
                contacts.Init();
                foreach (var contact in sensors.root.GetComponentsInChildren<ContactBase>())
                {
                    contact.allowInit = true;
                    contact.Start();
                    contact.UpdateShape(false);
                }
                // The first SDK update can still be missing newly registered pairs.
                // Prime it before using a single sample for an entire dwell.
                contacts.collision.SyncShapesNow();
                contacts.collision.UpdateAndSchedule(.016f, true, default);
            }
            contacts.collision.SyncShapesNow();
            contacts.collision.UpdateAndSchedule(.016f, true, default);
            var senders = sensors.root.GetComponentsInChildren<VRCContactSender>();
            foreach (var receiver in sensors.root.GetComponentsInChildren<VRCContactReceiver>())
            {
                var sender = senders.Single(s => s.collisionTags[0] == receiver.collisionTags[0]);
                // A valid distance alone does not mean the SDK found this pair.
                animator.SetFloat(receiver.parameter, receiver.IsColliding() ? receiver.CalculateProximity(sender) : 0);
            }
        }

        void Supine(bool vr, float hips = 8, float chest = -5, float head = 0)
        {
            animator.SetBool(AutoRoll, false);
            animator.SetBool("Grounded", true);
            animator.SetInteger("VRMode", vr ? 1 : 0);
            animator.SetInteger("TrackingType", vr ? 3 : 0);
            animator.SetFloat("Upright", vr ? .35f : 1);
            var axes = Heading.transform.parent;
            axes.Find("Hip rotation").localRotation = Quaternion.Euler(0, hips, 0);
            axes.Find("Chest rotation").localRotation = Quaternion.Euler(0, chest, 0);
            SampleHead(Vector3.zero, new Vector3(-90, head, 0));
        }

        // Count the actual Tracking requests, including consecutive evaluations
        // of the same state. A timed clip would pulse longer at higher rates.
        int HipFrames(int frames, int fps = 60)
        {
            int layer = animator.GetLayerIndex("Nenkorori Legs");
            var states = fx.layers[layer].stateMachine.states.Select(s => s.state).ToDictionary(s => s.nameHash);
            int count = 0;
            for (int i = 0; i < frames; i++)
            {
                animator.Update(1f / fps);
                var state = states[animator.GetCurrentAnimatorStateInfo(layer).shortNameHash];
                var control = state.behaviours.OfType<VRC_AnimatorTrackingControl>().SingleOrDefault();
                if (!control || control.trackingHip != Tracking.Tracking) continue;
                Assert.AreEqual(Tracking.NoChange, control.trackingLeftFoot);
                Assert.AreEqual(Tracking.NoChange, control.trackingRightFoot);
                Assert.AreEqual(Tracking.NoChange, control.trackingHead);
                Assert.AreEqual(Tracking.NoChange, control.trackingLeftHand);
                Assert.AreEqual(Tracking.NoChange, control.trackingRightHand);
                count++;
            }
            return count;
        }

        [TestCase(false, 20)]
        [TestCase(false, 60)]
        [TestCase(true, 60)]
        [TestCase(true, 90)]
        public void OnlyHipsTrackForOneFramePerStop(bool vr, int fps)
        {
            Supine(vr);
            Assert.AreEqual(vr ? 1 : 0, HipFrames(fps, fps), "already twisted on entry");
            animator.Update(46); // No arming window.
            foreach (int sign in new[] { 1, -1 })
            {
                Supine(vr, sign * 8, -sign * 5);
                animator.SetBool(HandLock, sign < 0);
                animator.SetFloat("AngularY", sign * .01f);
                Assert.Zero(HipFrames(fps, fps), "turning");
                animator.SetFloat("AngularY", 0);
                Assert.Zero(HipFrames(fps / 3, fps), "still settling");
                Assert.AreEqual(1, HipFrames(fps / 3, fps));
                Assert.Zero(HipFrames(fps * 2, fps), "no repeat at rest");
            }
        }

        [TestCase(1, -5, 0)]
        [TestCase(8, -.5f, 0)]
        [TestCase(8, 5, 0)]
        [TestCase(8, -5, -25)]
        [TestCase(-8, 5, 25)]
        [TestCase(8, -5, 0, SleepSensors.ChestTurn)]
        [TestCase(-8, 5, 0, SleepSensors.HipTurn)]
        [TestCase(8, -5, 0, SleepSensors.HeadTurn)]
        public void VrRequiresOpposingAnglesAndValidSignals(float hips, float chest, float head, string missing = null)
        {
            Supine(true, hips, chest, head);
            if (missing != null) animator.SetFloat(missing, 0);
            Assert.Zero(HipFrames(60));
        }

        [TestCase("TrackingType", 6)]
        [TestCase("Upright", 0)]
        [TestCase("Grounded", 0)]
        [TestCase("IsLocal", 0)]
        [TestCase("AFK", 1)]
        [TestCase(FootLock, 1)]
        [TestCase(Direction, 1)]
        [TestCase(Preset, 1)]
        [TestCase("VelocityMagnitude", 1)]
        public void LosingEligibilityDuringTheDelayCancelsRealignment(string input, int value)
        {
            Supine(input != "Upright");
            Tick(.1f);
            animator.SetFloat("AngularY", -.1f);
            Tick(.1f);
            animator.SetFloat("AngularY", 0);
            Tick(.25f);
            switch (fx.parameters.Single(p => p.name == input).type)
            {
                case AnimatorControllerParameterType.Bool: animator.SetBool(input, value != 0); break;
                case AnimatorControllerParameterType.Int: animator.SetInteger(input, value); break;
                default: animator.SetFloat(input, value); break;
            }
            Assert.Zero(HipFrames(60));
        }

        [TestCase(.94f, -90, 1)]
        [TestCase(.06f, 90, 3)]
        [TestCase(.5f, 180, 2)]
        public void OnlyMatchingRootAndHeadCanCompleteAFreeRoll(float ear, float yaw, int direction)
        {
            animator.SetFloat(SleepSensors.Ear, ear);
            if (direction == 2) animator.SetFloat(SleepSensors.Face, .34f);
            Tick(.6f);
            Assert.AreEqual(0, animator.GetInteger(Direction), "head alone");
            SetYaw(direction == 2 ? 90 : -yaw);
            Tick(.12f);
            Assert.AreEqual(0, animator.GetInteger(Direction), "wrong heading");
            SetYaw(yaw);
            Tick(.033f);
            SetYaw(0);
            Tick(.3f);
            Assert.AreEqual(0, animator.GetInteger(Direction), "brief coincidence");
            SetYaw(yaw);
            Tick(.15f);
            Assert.AreEqual(direction, animator.GetInteger(Direction));
        }

        [TestCase(60, 40, 24)]
        [TestCase(48, 40, 19.2f)]
        [TestCase(15, 25, 5)]
        [TestCase(60, 100, 60)]
        public void ConfirmationScalesTheConfiguredAngleWithAFiveDegreeFloor(float angle, int percent, float expected)
        {
            Assert.That(SleepControls.ConfirmationAngle(angle, percent), Is.EqualTo(expected).Within(.001f));
        }

        [TestCase(1)]
        [TestCase(-1)]
        public void FreeRollAcceptsPartialHeadTiltAndAnImperfectQuarterTurn(int sign)
        {
            void Hold(float tilt, float yaw, int expected)
            {
                var world = Quaternion.AngleAxis(sign * tilt, Vector3.forward) * Quaternion.Euler(-90, 0, 0);
                var local = Quaternion.AngleAxis(sign * yaw, Vector3.up) * world;
                SampleHead(Vector3.zero, local.eulerAngles, -sign * yaw);
                Tick(.2f);
                for (int i = 0; i < 36; i++)
                {
                    Assert.AreEqual(expected, animator.GetInteger(Direction), $"tilt={tilt}, yaw={yaw}, frame={i}");
                    Tick(1f / 60);
                }
            }
            int side = sign == 1 ? 1 : 3;
            Hold(38, 0, 0);
            Hold(38, 45, 0);
            Hold(38, 55, side);
            Hold(60, 35, 0);
            Hold(32, 90, side);
            Hold(63, 0, 0);
        }

        [TestCase(10, 145)]
        [TestCase(8, -150)]
        [TestCase(7.5f, 180)]
        public void FreeProneNeedsOnlyASmallDownwardGazeAfterAHalfTurn(float down, float yaw)
        {
            SampleHead(Vector3.zero, new Vector3(down, 0, 0), yaw);
            Tick(.2f);
            for (int i = 0; i < 50; i++)
            {
                Assert.AreEqual(2, animator.GetInteger(Direction), "frame " + i);
                Tick(1f / 60);
            }
            SampleHead(Vector3.zero, Vector3.zero, yaw);
            Tick(.2f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
        }

        [TestCase(60, 38)]
        [TestCase(-60, 38)]
        [TestCase(90, 45)]
        [TestCase(-90, 45)]
        public void TurningWithARaisedHeadOrSnappingWithATiltedHeadKeepsTheBack(float yaw, float tilt)
        {
            var tilted = Quaternion.AngleAxis(-Mathf.Sign(yaw) * tilt, Vector3.forward);
            SampleHead(Vector3.zero, tilted.eulerAngles, yaw);
            Tick(.12f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            SampleHead(Vector3.zero, (tilted * Quaternion.Euler(-90, 0, 0)).eulerAngles, yaw);
            for (int frame = 0; frame < 30; frame++)
            {
                Tick(1f / 60);
                Assert.AreEqual(0, animator.GetInteger(Direction));
            }
        }

        [TestCase(1)]
        [TestCase(-1)]
        public void RecoveringAgainstAStaleHeadingRequiresMatchingCrownAndFullTilt(int sign)
        {
            void Hold(float ear, float crown)
            {
                var head = Quaternion.Euler(0, crown, 0) * Quaternion.AngleAxis(ear, Vector3.forward)
                    * Quaternion.Euler(-90, 0, 0);
                SampleHead(Vector3.zero, head.eulerAngles);
                Tick(.25f);
            }
            Hold(sign * 75, 0);
            Assert.Zero(animator.GetInteger(Direction), "head alone");
            Hold(sign * 75, -sign * 90);
            Assert.Zero(animator.GetInteger(Direction), "wrong side");
            Hold(sign * 55, sign * 90);
            Assert.Zero(animator.GetInteger(Direction), "shallow tilt");
            Hold(sign * 65, sign * 90);
            Assert.AreEqual(sign == 1 ? 1 : 3, animator.GetInteger(Direction));
        }

        [TestCase(1)]
        [TestCase(-1)]
        public void ThreePointRollKeepsTheTurnWhileTheHeadIsStillTilting(int sign)
        {
            animator.SetInteger("VRMode", 1);
            animator.SetInteger("TrackingType", 3);
            void Tilt(float degrees, float yaw, float seconds)
            {
                var face = Quaternion.AngleAxis(sign * degrees, Vector3.forward) * Quaternion.Euler(-90, 0, 0);
                var relative = Quaternion.AngleAxis(sign * yaw, Vector3.up) * face;
                SampleHead(Vector3.zero, relative.eulerAngles, -sign * yaw);
                Assert.That(animator.GetFloat(SleepSensors.CrownAlongBed), Is.GreaterThan(.95f));
                Assert.That(animator.GetFloat(SleepSensors.Ear),
                    Is.EqualTo(.5f + sign * Mathf.Sin(degrees * Mathf.Deg2Rad) / SleepSensors.DirectionSpan).Within(.001f));
                for (int i = 0; i < Mathf.RoundToInt(seconds * 60); i++)
                {
                    Tick(1f / 60);
                    Assert.IsTrue(Heading.FreezeToWorld, $"lost the reference at tilt {degrees}, yaw {yaw}");
                }
            }
            Tilt(0, 0, .3f);
            Tilt(10, 90, .6f);
            Tilt(25, 90, .6f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            Tilt(68, 90, .2f);
            Assert.AreEqual(sign == 1 ? 1 : 3, animator.GetInteger(Direction));
            Tilt(50, 0, .6f);
            Tilt(10, 0, .2f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
        }

        [TestCase(1)]
        [TestCase(-1)]
        public void SlowRollCanPassThroughDiagonalWithoutRebasing(int sign)
        {
            for (int frame = 0; frame <= 120; frame++)
            {
                float angle = sign * 90f * frame / 120;
                animator.SetFloat(SleepSensors.Face, .5f + Mathf.Cos(angle * Mathf.Deg2Rad) / SleepSensors.DirectionSpan);
                animator.SetFloat(SleepSensors.Ear, .5f + Mathf.Sin(angle * Mathf.Deg2Rad) / SleepSensors.DirectionSpan);
                SetYaw(-angle);
                Tick(1f / 60);
                Assert.IsTrue(Heading.FreezeToWorld, "reference changed at " + angle);
                if (Mathf.Abs(angle) < 50) Assert.AreEqual(0, animator.GetInteger(Direction));
            }
            Assert.AreEqual(sign == 1 ? 1 : 3, animator.GetInteger(Direction));
        }

        [TestCase(0, 45)]
        [TestCase(0, 90)]
        [TestCase(0, 180)]
        [TestCase(1, -90)]
        [TestCase(2, 90)]
        [TestCase(3, 90)]
        public void UnrelatedTurnRebasesAtTheCurrentPose(int direction, float change)
        {
            animator.SetInteger(Direction, direction);
            SetYaw(-90 * direction);
            Tick(.1f);
            Assert.IsTrue(Heading.FreezeToWorld);
            SetYaw(-90 * direction + change);
            if (direction == 0)
            {
                // A snap rotates the head and avatar together, preserving local head rotation.
                SampleHead(Vector3.zero, new Vector3(-90, 0, 0), change);
                Assert.That(animator.GetFloat(SleepSensors.CrownAlongBed), Is.LessThan(.84f));
            }
            Tick(change == 45 ? 1.25f : .4f);
            Assert.IsFalse(Heading.FreezeToWorld);
            Assert.AreEqual(direction, animator.GetInteger(Direction));
            Assert.That(Quaternion.Angle(Heading.Sources[0].SourceTransform.localRotation, SleepBody.Yaw(direction)),
                Is.LessThan(.1f));
            SetYaw(-90 * direction);
            animator.SetFloat(SleepSensors.Face, .5f);
            Tick(.3f);
            Assert.IsTrue(Heading.FreezeToWorld);
            animator.SetFloat(SleepSensors.Ear, direction == 3 ? .94f : .06f);
            Tick(.4f);
            Assert.AreEqual(direction, animator.GetInteger(Direction), "discard old snap");
            SetYaw(direction == 3 ? -90 : 90);
            Tick(.2f);
            Assert.AreEqual(direction == 3 ? 1 : 3, animator.GetInteger(Direction), "next real turn");
        }

        [Test]
        public void LockChangeCancelsTheLastFrameOfATurn([Values(30, 60, 90, 120)] int fps, [Values] bool locked)
        {
            void Frames(int count)
            {
                for (int i = 0; i < count; i++) animator.Update(1f / fps);
            }

            void StartTurn()
            {
                animator.SetBool(AutoRoll, false);
                animator.SetBool(AutoCorrect, false);
                animator.SetBool(FootLock, locked);
                animator.SetInteger(Direction, 0);
                animator.SetFloat(SleepSensors.Ear, .5f);
                animator.SetFloat(SleepSensors.Face, .95f);
                animator.SetFloat(SleepSensors.CrownAlongBed, .95f);
                SetYaw(0);
                Frames(fps / 5);
                animator.SetBool(AutoRoll, true);
                Frames(fps / 2);

                // Each tilt is valid only under the original lock setting.
                var angle = (locked ? 80 : 38) * Mathf.Deg2Rad;
                animator.SetFloat(SleepSensors.Ear, .5f + Mathf.Sin(angle) / SleepSensors.DirectionSpan);
                animator.SetFloat(SleepSensors.Face, .5f + Mathf.Cos(angle) / SleepSensors.DirectionSpan);
                SetYaw(locked ? 0 : -90);
            }

            StartTurn();
            int frame = 0;
            while (animator.GetInteger(Direction) == 0 && frame < fps / 2)
            {
                Frames(1);
                frame++;
            }
            Assert.AreEqual(1, animator.GetInteger(Direction), "control turn");
            StartTurn();
            Frames(frame - 1);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            animator.SetBool(FootLock, !locked);
            Frames(1);
            Assert.AreEqual(0, animator.GetInteger(Direction), "stale commit");
            Frames(fps / 3);
            Assert.AreEqual(0, animator.GetInteger(Direction), "after realignment");
        }

        [TestCase("AFK", 2)]
        [TestCase("AFK", 3)]
        [TestCase("TrackingType", 2)]
        [TestCase("TrackingType", 3)]
        public void TrackingLossCancelsDwellAndDoesNotReselectPose(string signal, int frames)
        {
            animator.SetInteger("VRMode", 1);
            animator.SetInteger("TrackingType", 3);
            SetYaw(-90);
            animator.SetFloat(SleepSensors.Ear, .94f);
            Tick(frames / 60f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            if (signal == "AFK") animator.SetBool("AFK", true);
            else animator.SetInteger("TrackingType", 1);
            Tick(.5f);
            Assert.IsFalse(Heading.FreezeToWorld);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            animator.SetInteger("TrackingType", 3);
            animator.SetBool("AFK", false);
            animator.SetFloat(SleepSensors.Face, .5f);
            animator.SetFloat(SleepSensors.CrownAlongBed, .95f);
            SetYaw(0);
            Tick(.4f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            Assert.IsTrue(Heading.FreezeToWorld);
        }

        [Test]
        public void ContactGapCancelsDwellButKeepsTheOriginalHeading(
            [Values(SleepSensors.RootX, SleepSensors.RootZ, SleepSensors.CrownAlongBed,
                SleepSensors.CrownX, SleepSensors.CrownBack,
                SleepSensors.Face, SleepSensors.Ear, SleepSensors.Crown)] string signal,
            [Values(2, 3)] int frames)
        {
            SetYaw(-90);
            animator.SetFloat(SleepSensors.Ear, .94f);
            animator.SetFloat(SleepSensors.CrownAlongBed, .95f);
            Tick(frames / 60f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            float sample = animator.GetFloat(signal);
            animator.SetFloat(signal, 0);
            Tick(.6f);
            Assert.IsTrue(Heading.FreezeToWorld);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            animator.SetFloat(signal, sample);
            Tick(.033f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            Tick(.15f);
            Assert.AreEqual(1, animator.GetInteger(Direction));
        }

        [Test]
        public void LockedRollNeedsOnlyHeadContacts()
        {
            animator.SetBool(FootLock, true);
            animator.SetFloat(SleepSensors.RootX, 0);
            animator.SetFloat(SleepSensors.RootZ, 0);
            animator.SetFloat(SleepSensors.CrownAlongBed, 0);
            Tick(.1f);
            animator.SetFloat(SleepSensors.Ear, .95f);
            Tick(3f / 60);
            animator.SetFloat(SleepSensors.Crown, 0);
            Tick(.2f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            animator.SetFloat(SleepSensors.Crown, .5f);
            Tick(.2f);
            Assert.AreEqual(1, animator.GetInteger(Direction));
        }

        [TestCase(SleepSensors.RootZ)]
        [TestCase(SleepSensors.Crown)]
        public void InitialPoseRestartsAfterOneMissingSample(string signal)
        {
            animator.SetBool(AutoRoll, false);
            Tick(.1f);
            animator.SetFloat(SleepSensors.Ear, .95f);
            animator.SetBool(AutoRoll, true);
            Tick(3f / 60);
            float value = animator.GetFloat(signal);
            animator.SetFloat(signal, 0);
            Tick(1f / 60);
            animator.SetFloat(signal, value);
            Tick(2f / 60);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            Tick(.4f);
            Assert.AreEqual(1, animator.GetInteger(Direction));
            Assert.IsTrue(Heading.FreezeToWorld);
        }

        static void SolveConstraints()
        {
            VRCDynamicsScheduler.UpdateConstraints(true);
            VRCDynamicsScheduler.CompleteDynamicsFrame();
        }

        [TestCase(0, 0, 0, 2, false)]
        [TestCase(0, 0, 0, 60, true)]
        [TestCase(30, -15, 0, 60, false)]
        [TestCase(30, 0, 30, 60, false)]
        public void RepeatedRollsRecoverFromAnEarlyOrObliqueHeading(float initialYaw, float pillowYaw,
            float elevation, int startFrames, bool interrupt)
        {
            animator.SetBool(AutoRoll, false);
            animator.SetInteger("VRMode", 1);
            animator.SetInteger("TrackingType", 3);
            Tick(.1f);
            var head = settings.transform.Find("Head");
            foreach (var constraint in sensors.root.GetComponentsInChildren<VRCConstraintBase>())
                constraint.SendMessage("Start");
            void Frame(float tilt, float yaw)
            {
                settings.transform.rotation = Quaternion.Euler(0, yaw, 0);
                head.rotation = Quaternion.Euler(elevation, pillowYaw, 0) *
                    Quaternion.AngleAxis(tilt, Vector3.forward) * Quaternion.Euler(-90, 0, 0);
                SolveConstraints();
                ReadContacts();
                Tick(1f / 60);
            }
            Frame(0, initialYaw);
            animator.SetBool(AutoRoll, true);
            for (int i = 0; i < startFrames; i++) Frame(0, initialYaw);

            // The root turns before the ear. A bad capture used to make each
            // successive side the new zero, even at full tilt.
            float from = 0;
            for (int turn = 0; turn < 6; turn++)
            {
                int sign = turn % 2 == 0 ? 1 : -1;
                int frames = initialYaw != 0 ? 108 : from == 0 ? 60 : 120;
                for (int i = 1; i <= frames; i++)
                {
                    if (interrupt && turn == 2 && (i == 14 || i == 18))
                        animator.SetInteger("TrackingType", i == 14 ? 1 : 3);
                    float tilt = Mathf.Lerp(from, sign * 75, (float)i / frames);
                    float yaw = initialYaw != 0 ? Mathf.Lerp(initialYaw, -sign * 90, i / 27f)
                        : Mathf.Clamp(-6 * tilt, -90, 90);
                    Frame(tilt, yaw);
                }
                for (int i = 0; i < 45; i++) Frame(sign * 75, -sign * 90);
                Assert.AreEqual(sign == 1 ? 1 : 3, animator.GetInteger(Direction), "turn " + turn);
                Assert.That(Quaternion.Angle(Heading.transform.rotation, Quaternion.Euler(0, initialYaw, 0)),
                    Is.LessThan(.2f), "bed axis after turn " + turn);
                from = sign * 75;
                if (initialYaw == 0 && !(interrupt && turn == 1)) continue;
                for (int i = 1; i <= 108; i++)
                    Frame(Mathf.Lerp(from, 0, i / 108f), Mathf.Lerp(-sign * 90, initialYaw, i / 27f));
                Assert.Zero(animator.GetInteger(Direction), "return " + turn);
                from = 0;
            }
        }

        [TestCase(1f, 0f)]
        [TestCase(.2f, 3f)]
        [TestCase(2f, -2f)]
        public void CloseAvatarDoesNotInterruptRolls(float scale, float floor)
        {
            animator.SetBool(AutoRoll, false);
            settings.transform.localScale = Vector3.one * scale;
            animator.SetFloat("ScaleFactorInverse", 1 / scale);
            settings.transform.position = Vector3.up * floor;
            Tick(.1f);
            var head = settings.transform.Find("Head");
            head.localPosition = Vector3.up * .2f;
            foreach (var constraint in sensors.root.GetComponentsInChildren<VRCConstraintBase>())
                constraint.SendMessage("Start");
            SolveConstraints();
            ReadContacts();

            // Unrelated tags still compete for space in the SDK collision grid.
            var nearby = new GameObject("Nearby avatar").transform;
            nearby.SetParent(settings.transform, true);
            nearby.position = head.position;
            for (int i = 0; i < 64; ++i)
            {
                var host = new GameObject("Contacts").transform;
                host.SetParent(nearby, false);
                host.localPosition = new Vector3(.001f * (i % 10), .0001f * i, .08f);
                var receiver = host.gameObject.AddComponent<VRCContactReceiver>();
                receiver.radius = .21f;
                receiver.parameter = "Nearby" + i;
                var sender = host.gameObject.AddComponent<VRCContactSender>();
                sender.radius = .055f;
                foreach (var contact in new ContactBase[] { receiver, sender })
                {
                    contact.collisionTags.Add(contact.GetType().Name + i);
                    contact.allowInit = true;
                    contact.Start();
                    contact.playerId = 2;
                    contact.UpdateShape(false);
                }
            }

            void Hold(int direction, int frames)
            {
                float roll = direction == 3 ? -90 : direction * 90;
                var position = nearby.position;
                settings.transform.rotation = Quaternion.Euler(0, -roll, 0);
                nearby.SetPositionAndRotation(position, Quaternion.identity);
                head.rotation = Quaternion.AngleAxis(roll, Vector3.forward) * Quaternion.Euler(-90, 0, 0);
                for (int i = 0; i < frames; i++)
                {
                    SolveConstraints();
                    ReadContacts();
                    Tick(1f / 60);
                }
                Assert.That(animator.GetFloat(SleepSensors.RootX), Is.Positive);
                Assert.That(animator.GetFloat(SleepSensors.RootZ), Is.Positive);
                Assert.That(animator.GetFloat(SleepControls.LiveHeight), Is.EqualTo(.35f).Within(.001f));
                Assert.AreEqual(direction, animator.GetInteger(Direction));
            }
            animator.SetBool(AutoRoll, true);
            Hold(0, 30);
            foreach (var direction in new[] { 1, 0, 3, 0, 1, 3, 0 }) Hold(direction, 10);
            animator.SetBool(FootLock, true);
            foreach (var direction in new[] { 3, 1, 0 }) Hold(direction, 10);
        }

        [Test]
        public void SnapWhileLyingOnTheSideMovesOnlyTheReference()
        {
            Heading.SendMessage("Start");
            animator.SetBool(Enabled, false);
            Tick(.1f);
            animator.SetFloat(SleepSensors.Ear, .94f);
            animator.SetBool(Enabled, true);
            Tick(.22f);
            SolveConstraints();
            Tick(.2f);
            SolveConstraints();
            Assert.AreEqual(1, animator.GetInteger(Direction));
            Assert.That(Quaternion.Angle(Heading.transform.rotation, SleepBody.Yaw(1)), Is.LessThan(.1f));
            settings.transform.rotation = SleepBody.Yaw(1);
            SolveConstraints();
            var head = sensors.root.GetComponentsInChildren<VRCRotationConstraint>().Single(c => c.name == "Head rotation");
            head.transform.localRotation = Quaternion.Euler(0, 0, 90);
            ReadContacts();
            Assert.That(animator.GetFloat(SleepSensors.RootZ), Is.GreaterThan(.9f));
            bool realigned = false;
            for (int frame = 0; frame < 36; frame++)
            {
                Tick(1f / 60);
                SolveConstraints();
                Assert.AreEqual(1, animator.GetInteger(Direction));
                if (!Heading.FreezeToWorld) realigned = true;
            }
            Assert.IsTrue(realigned, "Snap should release the reference");
            Assert.IsTrue(Heading.FreezeToWorld, "Reacquire the new reference");
            Assert.That(Quaternion.Angle(Heading.Sources[0].SourceTransform.rotation, SleepBody.Yaw(2)), Is.LessThan(.1f));
            Assert.That(Quaternion.Angle(Heading.transform.rotation, SleepBody.Yaw(2)), Is.LessThan(.1f),
                $"World axis {Heading.transform.eulerAngles}, offset {Heading.RotationOffset}");
        }

        [TestCase(0, 1)]
        [TestCase(1, 2)]
        [TestCase(2, 3)]
        [TestCase(3, 0)]
        public void WorldReferenceAfterUnlockMeasuresTheNextTurn(int start, int next)
        {
            Heading.SendMessage("Start");
            animator.SetInteger(Direction, start);
            animator.SetBool(FootLock, true);
            Tick(.2f);
            settings.transform.rotation = Quaternion.Euler(0, 37, 0);
            SolveConstraints();
            animator.SetBool(FootLock, false);
            Tick(.06f);
            SolveConstraints();
            Tick(.2f);
            SolveConstraints();
            Assert.IsTrue(Heading.FreezeToWorld);
            var baseline = settings.transform.rotation * SleepBody.Yaw(start);
            settings.transform.SetPositionAndRotation(new Vector3(5, 1, 3), baseline * Quaternion.Inverse(SleepBody.Yaw(next)));
            SolveConstraints();
            Assert.That(Quaternion.Angle(Heading.transform.rotation, baseline), Is.LessThan(.1f));
            Assert.That(Vector3.Distance(Heading.transform.position, settings.transform.position + Vector3.down * 8),
                Is.LessThan(.001f));
            var head = sensors.root.GetComponentsInChildren<VRCRotationConstraint>().Single(c => c.name == "Head rotation");
            head.transform.localRotation = next switch
            {
                0 => Quaternion.Euler(-90, 0, 0),
                1 => Quaternion.Euler(0, 0, 90),
                2 => Quaternion.Euler(20, 0, 0),
                _ => Quaternion.Euler(0, 0, -90)
            };
            ReadContacts();
            Tick(.25f);
            Assert.AreEqual(next, animator.GetInteger(Direction));
        }

        [TestCase(29, 39, 29, false)]
        [TestCase(31, 0, 0, true)]
        [TestCase(0, -41, 0, true)]
        [TestCase(0, 0, 31, true)]
        public void RelativeRotationRespectsEachConfiguredAxis(float x, float y, float z, bool correct)
        {
            animator.SetBool(FootLock, true);
            animator.SetBool(AutoRoll, false);
            SampleHead(Vector3.zero, new Vector3(x, y, z));
            Tick(.7f);
            Assert.AreEqual(correct, animator.GetBool(Correcting));
        }

        [TestCase(-.11f, .09f, .11f, false)]
        [TestCase(-.13f, 0, 0, true)]
        [TestCase(0, .11f, 0, true)]
        [TestCase(0, 0, -.13f, true)]
        public void RelativePositionRespectsEachConfiguredAxis(float x, float y, float z, bool correct)
        {
            animator.SetBool(FootLock, true);
            SampleHead(new Vector3(x, y, z), Vector3.zero);
            Tick(.7f);
            Assert.AreEqual(correct, animator.GetBool(Correcting));
        }

        [TestCase(0, 90, 1)]
        [TestCase(90, 0, 2)]
        [TestCase(0, -90, 3)]
        public void ScaledContactsMeasureHeightAndDirection(float pitch, float roll, int expected)
        {
            settings.transform.localScale = Vector3.one * 1.1f;
            SampleHead(.2f * Vector3.up, new Vector3(pitch, 0, roll), -90 * expected);
            Tick(.5f);
            Assert.AreEqual(expected, animator.GetInteger(Direction));
            Assert.That(animator.GetFloat(FreeHeight), Is.EqualTo(.4f).Within(.0001f));
            Assert.AreEqual(expected, animator.GetInteger(AnchorDirection));
        }

        [TestCase(1, false)]
        [TestCase(3, true)]
        [TestCase(2, false)]
        public void RaisedHeadSelectsBackInAutomaticMode(int direction, bool locked)
        {
            animator.SetBool(FootLock, locked);
            animator.SetInteger(Direction, direction);
            SampleHead(Vector3.zero, Vector3.zero);
            Tick(.15f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            Assert.AreEqual(locked ? direction : 0, animator.GetInteger(AnchorDirection));
        }

        [TestCase(54, 0)]
        [TestCase(-54, 0)]
        [TestCase(60, 1)]
        [TestCase(-60, 3)]
        [TestCase(61, 1)]
        [TestCase(-61, 3)]
        public void LockedSideEntryWaitsForTheEarToPassSixtyDegrees(float tilt, int expected)
        {
            animator.SetBool(FootLock, true);
            var rotation = Quaternion.AngleAxis(tilt, Vector3.forward) * Quaternion.Euler(-90, 0, 0);
            SampleHead(Vector3.zero, rotation.eulerAngles, -Mathf.Sign(tilt) * 90);
            Tick(.3f);
            Assert.AreEqual(expected, animator.GetInteger(Direction));
        }

        [TestCase(14, 0, 0)]
        [TestCase(15, 0, 2)]
        [TestCase(16, 0, 2)]
        [TestCase(20, 0, 2)]
        [TestCase(20, 90, 1)]
        [TestCase(20, -90, 3)]
        public void ShallowDownwardGazeSelectsProneUnlessOnEitherSide(float pitch, float roll, int expected)
        {
            animator.SetBool(FootLock, true);
            SampleHead(Vector3.zero, new Vector3(pitch, 0, roll), roll == 0 ? 180 : -roll);
            Tick(.2f);
            for (int i = 0; i < 20; i++)
            {
                Assert.AreEqual(expected, animator.GetInteger(Direction), "sample " + i);
                Tick(.05f);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ProneAndUprightHaveSeparateEntryAndReleaseAngles(bool locked)
        {
            void LookDown(float pitch)
            {
                animator.SetFloat(SleepSensors.Face, .5f - Mathf.Sin(pitch * Mathf.Deg2Rad) / SleepSensors.DirectionSpan);
                animator.SetFloat(SleepSensors.Crown, .5f + Mathf.Cos(pitch * Mathf.Deg2Rad) / SleepSensors.DirectionSpan);
                Tick(.2f);
            }
            animator.SetBool(FootLock, locked);
            LookDown(12);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            if (!locked) SetYaw(180);
            LookDown(20);
            Assert.AreEqual(2, animator.GetInteger(Direction));
            LookDown(12);
            Assert.AreEqual(2, animator.GetInteger(Direction));
            LookDown(locked ? 8 : 5);
            if (!locked)
            {
                Assert.AreEqual(2, animator.GetInteger(Direction));
                LookDown(2);
            }
            Assert.AreEqual(0, animator.GetInteger(Direction));
        }

        [Test]
        public void LostOrOverlappingSignalsCancelPendingProne()
        {
            SetYaw(180);
            animator.SetFloat(SleepSensors.Face, .34f);
            Tick(.033f);
            SetYaw(-90);
            animator.SetFloat(SleepSensors.Ear, .93f);
            for (int i = 0; i < 15; i++)
            {
                Tick(1f / 60);
                Assert.AreNotEqual(2, animator.GetInteger(Direction));
            }
            Assert.AreEqual(1, animator.GetInteger(Direction));
            animator.SetFloat(SleepSensors.Ear, 0);
            Tick(.3f);
            Assert.AreEqual(1, animator.GetInteger(Direction));
            animator.SetFloat(SleepSensors.Face, 0);
            animator.SetFloat(SleepSensors.Ear, .5f);
            animator.SetFloat(SleepSensors.Crown, .94f);
            Tick(.3f);
            Assert.AreEqual(1, animator.GetInteger(Direction));
        }

        [TestCase(90, 1)]
        [TestCase(-90, 3)]
        public void RollRespondsOnBothSidesAndReturnsToCenter(float roll, int direction)
        {
            SampleHead(Vector3.zero, Vector3.forward * roll, -roll);
            Tick(.15f);
            Assert.AreEqual(direction, animator.GetInteger(Direction));
            animator.SetFloat(SleepSensors.Ear, .5f);
            animator.SetFloat(SleepSensors.Face, .95f);
            SetYaw(0);
            Tick(.15f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            Assert.AreEqual(0, animator.GetInteger(AnchorDirection));
        }

        [Test]
        public void CorrectedDefaultsDoNotTriggerAnotherDirection()
        {
            animator.SetBool(FootLock, true);
            const string robot = "Packages/com.vrchat.avatars/Samples/Dynamics/Robot Avatar/Tutorial_Robot_Avatar_Dynamics_Demo_v1.fbx";
            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(robot));
            var presets = NenkororiSetup.Defaults(NenkororiSetup.Catalog(null)).ToList();
            try
            {
                var rig = root.GetComponent<Animator>();
                rig.runtimeAnimatorController = null;
                var head = rig.GetBoneTransform(HumanBodyBones.Head);
                var face = Quaternion.Inverse(head.rotation) * root.transform.rotation;
                foreach (var preset in presets)
                for (int direction = 0; direction < 4; direction++)
                {
                    var clip = SleepMotion.Bake(rig, preset.poses[direction]);
                    try
                    {
                        var q = SleepMotion.Measure(rig, clip).headRotation * face;
                        void Project(string key, Vector3 axis) =>
                            animator.SetFloat(key, .5f + (q * axis).y / SleepSensors.DirectionSpan);
                        animator.SetInteger(Direction, direction);
                        Project(SleepSensors.Face, Vector3.forward);
                        Project(SleepSensors.Ear, Vector3.right);
                        Project(SleepSensors.Crown, Vector3.up);
                        Tick(.25f);
                        Assert.AreEqual(direction, animator.GetInteger(Direction), $"{preset.displayName} {clip.name}");
                    }
                    finally { Object.DestroyImmediate(clip); }
                }
            }
            finally
            {
                foreach (var preset in presets) Object.DestroyImmediate(preset);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void PresetChangeKeepsTheAdjustmentInAvatarSpaceAfterALockedRoll()
        {
            animator.SetBool(AutoRoll, false);
            animator.SetInteger(Direction, 1);
            animator.SetBool(FootLock, true);
            Tick(.2f);
            animator.SetInteger(Direction, 2);
            Tick(.2f);
            animator.SetInteger(Preset, 1);
            Tick(.2f);
            var anchor = new Vector3(animator.GetFloat(AnchorX), 0, animator.GetFloat(AnchorZ)) * 2;
            var expected = Vector3.right * .8f + settings.presets[1].poses[2].position;
            Assert.That(Vector3.Distance(SleepBody.Yaw(1) * anchor, expected), Is.LessThan(.001f));
        }

        [Test]
        public void NewPresetChangesReachWithoutRecapturingHeightOrHeading()
        {
            SampleHead(Vector3.zero, Vector3.forward * 90, -90);
            Tick(.25f);
            animator.SetBool(FootLock, true);
            Tick(.2f);
            var height = animator.GetFloat(Height);
            Assert.That(animator.GetFloat(AnchorZ), Is.EqualTo(.45f).Within(.001f));
            animator.SetFloat(SleepControls.LiveHeight, .8f);
            animator.SetInteger(SelectPreset, 2);
            Tick(.2f);
            animator.SetInteger(SelectPreset, 0);
            animator.SetFloat(SleepSensors.Ear, .5f);
            animator.SetFloat(SleepSensors.Face, .95f);
            Tick(.2f);
            Assert.AreEqual(1, animator.GetInteger(Preset));
            Assert.AreEqual(0, animator.GetInteger(Direction));
            Assert.That(animator.GetFloat(AnchorZ), Is.EqualTo(.35f).Within(.001f));
            Assert.AreEqual(height, animator.GetFloat(Height));
            Assert.AreEqual(1, animator.GetInteger(AnchorDirection));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void LockedDirectionRotatesCorrectionReferenceAndRecapturesOnRelock(int start)
        {
            animator.SetInteger(Direction, start);
            Tick(.1f);
            Assert.AreEqual(start, animator.GetInteger(AnchorDirection));
            animator.SetBool(FootLock, true);
            Tick(.1f);
            var next = (start + 1) % 4;
            animator.SetInteger(Direction, next);
            Tick(.2f);
            Assert.AreEqual(start, animator.GetInteger(AnchorDirection));
            var targets = sensors.root.GetComponentsInChildren<Transform>();
            var offset = targets.Single(t => t.name == "Expected offset");
            var rotation = targets.Single(t => t.name == "Expected rotation");
            var yaw = Quaternion.Euler(0, start * 90, 0);
            Assert.That(Quaternion.Angle(rotation.localRotation, yaw), Is.LessThan(.1f));
            Assert.That(Vector3.Distance(offset.localPosition, yaw * new Vector3(0, .1f, -.4f)), Is.LessThan(.001f));
            animator.SetBool(FootLock, false);
            Tick(.1f);
            animator.SetBool(FootLock, true);
            Tick(.1f);
            animator.SetInteger(Direction, start);
            Tick(.1f);
            Assert.AreEqual(next, animator.GetInteger(AnchorDirection));
        }

        [Test]
        public void StartingLockedCapturesDirectionEvenWhenHeadHeightIsMissing()
        {
            animator.SetBool(Enabled, false);
            Tick(.1f);
            animator.SetBool(FootLock, true);
            animator.SetFloat(SleepControls.LiveHeight, 0);
            animator.SetInteger(Direction, 3);
            animator.SetBool(Enabled, true);
            Tick(.1f);
            animator.SetInteger(Direction, 1);
            animator.SetFloat(SleepControls.LiveHeight, .6f);
            Tick(.2f);
            Assert.AreEqual(3, animator.GetInteger(AnchorDirection));
            Assert.That(animator.GetFloat(Height), Is.EqualTo(.5f).Within(.001f));
        }

        [Test]
        public void AutoCorrectionDisabledOrMissingContactsDoNotLockTheHead()
        {
            animator.SetBool(FootLock, true);
            animator.SetBool(AutoCorrect, false);
            animator.SetFloat(SleepSensors.Position[0], .56f);
            Tick(.8f);
            Assert.IsFalse(animator.GetBool(Correcting));
            animator.SetBool(AutoCorrect, true);
            animator.SetFloat(SleepSensors.Pitch, 0);
            Tick(.8f);
            Assert.IsFalse(animator.GetBool(Correcting));
        }

        [TestCase(0)]
        [TestCase(.1f)]
        public void LockDuringHeightLossUsesTheDisplayedPoseUntilRelease(float gap)
        {
            foreach (float height in new[] { .65f, .35f })
            {
                animator.SetBool(FootLock, false);
                animator.SetFloat(SleepControls.LiveHeight, height);
                Tick(.2f);
                animator.SetFloat(SleepControls.LiveHeight, 0);
                Tick(gap);
                animator.SetBool(FootLock, true);
                Tick(.1f);
                // The ankles are 20 cm below the head, with a +2 cm slot adjustment.
                Assert.That(animator.GetFloat(Height), Is.EqualTo(height - .09f).Within(.001f));
                animator.SetFloat(SleepControls.LiveHeight, .8f);
                Tick(.2f);
                Assert.That(animator.GetFloat(Height), Is.EqualTo(height - .09f).Within(.001f));
            }
        }

        [Test]
        public void HeightFollowsUntilLockedAndRecapturesOnNextLock()
        {
            animator.SetFloat(SleepControls.LiveHeight, .6f);
            Tick(.2f);
            Assert.That(animator.GetFloat(FreeHeight), Is.EqualTo(.6f).Within(.001f));
            animator.SetBool(FootLock, true);
            Tick(.1f);
            animator.SetFloat(SleepControls.LiveHeight, .7f);
            animator.SetInteger(Direction, 1);
            Tick(.3f);
            Assert.That(animator.GetFloat(FreeHeight), Is.EqualTo(.6f).Within(.001f));
            Assert.That(animator.GetFloat(Height), Is.EqualTo(.51f).Within(.001f));
            Assert.That(animator.GetFloat(AnchorZ), Is.EqualTo(.4f).Within(.001f));
            animator.SetBool(FootLock, false);
            Tick(.2f);
            Assert.That(animator.GetFloat(FreeHeight), Is.EqualTo(.7f).Within(.001f));
            animator.SetBool(FootLock, true);
            Tick(.2f);
            Assert.That(animator.GetFloat(Height), Is.EqualTo(.6f).Within(.001f));
            Assert.That(animator.GetFloat(AnchorZ), Is.EqualTo(.45f).Within(.001f));
        }

        [Test]
        public void DeviationOnlyCorrectsWhileLockedAndRechecksAfterRelease()
        {
            var key = SleepSensors.Position[0];
            animator.SetFloat(key, .56f); // 18 cm
            Tick(.8f);
            Assert.IsFalse(animator.GetBool(Correcting));
            animator.SetBool(FootLock, true);
            Tick(.35f);
            Assert.IsFalse(animator.GetBool(Correcting));
            animator.SetFloat(key, .5f);
            Tick(.3f);
            Assert.IsFalse(animator.GetBool(Correcting));
            animator.SetFloat(SleepSensors.Pitch, .85f);
            Tick(.5f);
            Assert.IsTrue(animator.GetBool(Correcting));
            Tick(.65f);
            Assert.IsFalse(animator.GetBool(Correcting));
            Tick(.65f);
            Assert.IsTrue(animator.GetBool(Correcting));
            animator.SetBool(FootLock, false);
            Tick(.08f);
            Assert.IsFalse(animator.GetBool(Correcting));
        }

        [TestCase(2)]
        [TestCase(3)]
        public void ManualButtonsPersistAfterReleaseAndCancelPendingTurns(int frames)
        {
            SetYaw(-90);
            animator.SetFloat(SleepSensors.Ear, .93f);
            Tick(frames / 60f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            animator.SetInteger(SelectDirection, 4);
            Tick(.1f);
            animator.SetInteger(SelectDirection, 0);
            Tick(.5f);
            Assert.IsFalse(animator.GetBool(AutoRoll));
            Assert.AreEqual(3, animator.GetInteger(Direction));

            animator.SetInteger(SelectDirection, 1);
            Tick(.1f);
            animator.SetInteger(SelectDirection, 0);
            Tick(.5f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            animator.SetBool(AutoRoll, true);
            Tick(.4f);
            Assert.AreEqual(1, animator.GetInteger(Direction));
        }

        [Test]
        public void RollRejectsShortTiltsAndMissingSignals()
        {
            SetYaw(-90);
            animator.SetFloat(SleepSensors.Ear, .93f);
            Tick(.033f);
            animator.SetFloat(SleepSensors.Ear, .5f);
            Tick(.5f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            animator.SetFloat(SleepSensors.Ear, 0);
            Tick(.5f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            animator.SetBool(FootLock, true);
            animator.SetFloat(SleepSensors.Ear, .93f);
            Tick(.4f);
            Assert.AreEqual(1, animator.GetInteger(Direction));
            animator.SetFloat(SleepSensors.Face, .04f);
            animator.SetFloat(SleepSensors.Ear, .5f);
            Tick(.4f);
            Assert.AreEqual(2, animator.GetInteger(Direction));
        }
    }
}
