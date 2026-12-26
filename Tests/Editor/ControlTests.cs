using System.Linq;
using nadena.dev.modular_avatar.core;
using NUnit.Framework;
using UnityEditor.Animations;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.Contact.Components;
using VRC.SDK3.Dynamics.Constraint.Components;
using VRC.SDKBase;
using static Solris.SleepPose.SleepParameters;

namespace Solris.SleepPose.Tests
{
    // Run the generated state machines with Unity's clock and transitions.
    // The client normally supplies sensor values and responds to SDK driver callbacks.
    public sealed class ControlTests
    {
        SleepPoseSettings settings;
        SleepSensors sensors;
        Animator animator;
        AnimatorController controller, fx;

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
            settings = avatar.AddComponent<SleepPoseSettings>();
            settings.autoCorrection = true;
            settings.correctionDelay = .4f;
            settings.correctionHold = .6f;
            settings.recoveryDelay = .2f;
            settings.blendTime = settings.rollGrace = .1f;
            var preset = ScriptableObject.CreateInstance<SleepPreset>();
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
            sensors = new SleepSensors(avatar.transform, Bone("Head"), Bone("Hip"), settings);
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
            Tick(.2f);
        }

        [TearDown]
        public void Dispose()
        {
            VRC_AvatarParameterDriver.OnApplySettings -= Apply;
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

        // Use the SDK's projection of each sphere against its generated box.
        void SampleHead(Vector3 offset, Vector3 angles)
        {
            sensors.root.GetComponentsInChildren<VRCPositionConstraint>().Single(c =>
                c.name == "Head position").transform.localPosition = new Vector3(0, .1f, -.4f) + offset;
            sensors.root.GetComponentInChildren<VRCRotationConstraint>().transform.localRotation = Quaternion.Euler(angles);
            var previous = ContactManager.Inst;
            var manager = settings.gameObject.AddComponent<ContactManager>();
            ContactManager.Inst = manager;
            try
            {
                manager.Init();
                foreach (var contact in sensors.root.GetComponentsInChildren<ContactBase>())
                {
                    contact.allowInit = true;
                    contact.Start();
                    contact.UpdateShape(false);
                }
                manager.collision.SyncShapesNow();
                manager.collision.UpdateAndSchedule(.016f, true, default);
                var senders = sensors.root.GetComponentsInChildren<VRCContactSender>();
                foreach (var receiver in sensors.root.GetComponentsInChildren<VRCContactReceiver>())
                {
                    var sender = senders.Single(s => s.collisionTags[0] == receiver.collisionTags[0]);
                    animator.SetFloat(receiver.parameter, receiver.CalculateProximity(sender));
                }
            }
            finally
            {
                manager.Dispose();
                ContactManager.Inst = previous;
            }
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
            SampleHead(.2f * Vector3.up, new Vector3(pitch, 0, roll));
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

        [TestCase(90, 1)]
        [TestCase(-90, 3)]
        public void RollRespondsOnBothSidesAndReturnsToCenter(float roll, int direction)
        {
            SampleHead(Vector3.zero, Vector3.forward * roll);
            Tick(.15f);
            Assert.AreEqual(direction, animator.GetInteger(Direction));
            animator.SetFloat(SleepSensors.Ear, .5f);
            animator.SetFloat(SleepSensors.Face, .95f);
            Tick(.15f);
            Assert.AreEqual(0, animator.GetInteger(Direction));
            Assert.AreEqual(0, animator.GetInteger(AnchorDirection));
        }

        [Test]
        public void NewPresetChangesReachWithoutRecapturingHeightOrHeading()
        {
            SampleHead(Vector3.zero, Vector3.forward * 90);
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

        [Test]
        public void ManualButtonsPersistAfterReleaseAndCancelPendingTurns()
        {
            animator.SetFloat(SleepSensors.Ear, .93f);
            Tick(.033f);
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
