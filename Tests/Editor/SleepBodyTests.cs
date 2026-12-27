using System.Linq;
using nadena.dev.modular_avatar.core;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.Constraint.Components;
using static Solris.Nenkorori.SleepParameters;

namespace Solris.Nenkorori.Tests
{
    public sealed class SleepBodyTests
    {
        const string Robot = "Packages/com.vrchat.avatars/Samples/Dynamics/Robot Avatar/Tutorial_Robot_Avatar_Dynamics_Demo_v1.fbx";
        GameObject root;
        Animator avatar;
        SleepPreset preset;
        NenkororiSettings settings;
        readonly AnimationClip[,] clips = new AnimationClip[1, 4];
        readonly AnimationClip[,] originalHeads = new AnimationClip[1, 4];
        readonly PoseSample[,] samples = new PoseSample[1, 4];
        Quaternion neutralFace;
        PlayableGraph graph;
        AnimatorController controller;
        AnimatorControllerPlayable player;

        [SetUp]
        public void SetUp()
        {
            root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(Robot));
            avatar = root.GetComponent<Animator>();
            avatar.runtimeAnimatorController = null;
            root.transform.SetPositionAndRotation(new Vector3(3, 1, -1), Quaternion.Euler(0, 35, 0));
            settings = root.AddComponent<NenkororiSettings>();
            preset = NenkororiSetup.Defaults(NenkororiSetup.Catalog(null)).First();
            settings.presets.Add(preset);
            neutralFace = SleepMotion.NeutralFace(avatar);
            BakePoses(Vector3.zero);
        }

        void BakePoses(Vector3 adjustment)
        {
            for (var i = 0; i < 4; i++)
            {
                preset.poses[i].position = adjustment;
                if (clips[0, i]) Object.DestroyImmediate(clips[0, i]);
                if (originalHeads[0, i]) Object.DestroyImmediate(originalHeads[0, i]);
                originalHeads[0, i] = new AnimationClip();
                clips[0, i] = SleepMotion.Bake(avatar, preset.poses[i],
                    headTarget: SleepMotion.HeadTarget(i, neutralFace), originalHead: originalHeads[0, i]);
                samples[0, i] = SleepMotion.Measure(avatar, clips[0, i]);
            }
        }

        [TearDown]
        public void Cleanup()
        {
            if (graph.IsValid()) graph.Destroy();
            foreach (var clip in clips) if (clip) Object.DestroyImmediate(clip);
            foreach (var clip in originalHeads) if (clip) Object.DestroyImmediate(clip);
            if (controller) Object.DestroyImmediate(controller);
            if (preset) Object.DestroyImmediate(preset);
            if (root) Object.DestroyImmediate(root);
        }

        [Test]
        public void NeutralCalibrationIgnoresTheSceneHeadRotation()
        {
            var expected = SleepMotion.NeutralFace(avatar);
            avatar.GetBoneTransform(HumanBodyBones.Head).Rotate(30, 15, 20);
            Assert.That(Quaternion.Angle(expected, SleepMotion.NeutralFace(avatar)), Is.LessThan(.05f));
        }

        [Test]
        public void TrackedHeadFollowsTheBedWithoutChangingBodyMuscles()
        {
            var directions = new[] { Vector3.up, Vector3.left, Vector3.down, Vector3.right };
            for (int d = 0; d < 4; d++)
            {
                var face = samples[0, d].headRotation * neutralFace;
                Assert.That(Vector3.Angle(face * Vector3.forward, directions[d]), Is.LessThan(1f), $"face {d}");
                Assert.That(Vector3.Angle(face * Vector3.up, Vector3.back), Is.LessThan(1f), $"crown {d}");
                var original = SleepMotion.Bake(avatar, preset.poses[d]);
                try
                {
                    foreach (var binding in AnimationUtility.GetCurveBindings(original))
                    {
                        var key = binding.propertyName;
                        if (key.StartsWith("Root")) continue;
                        var output = key.StartsWith("Head ") || key.StartsWith("Neck ") ? originalHeads : clips;
                        Assert.That(AnimationUtility.GetEditorCurve(output[0, d], binding).Evaluate(0),
                            Is.EqualTo(AnimationUtility.GetEditorCurve(original, binding).Evaluate(0)), key);
                    }
                }
                finally { Object.DestroyImmediate(original); }
            }
        }

        [Test]
        public void CorrectionRestoresAuthoredNeckOnlyWhileLocked()
        {
            var head = avatar.GetBoneTransform(HumanBodyBones.Head);
            var spine = avatar.GetBoneTransform(HumanBodyBones.Spine);
            var original = SleepMotion.Bake(avatar, preset.poses[2]);
            SleepMotion.Measure(avatar, original);
            var authored = Quaternion.Inverse(spine.rotation) * head.rotation;
            Object.DestroyImmediate(original);
            Play();
            player.SetBool(Enabled, true);
            player.SetBool(FootLock, true);
            player.SetInteger(AnchorDirection, 1);
            player.SetInteger(Direction, 2);
            Step();
            var tracked = head.rotation;
            var body = spine.rotation;
            var anchor = Feet;
            player.SetBool(Correcting, true);
            Step();
            Assert.That(Quaternion.Angle(head.rotation, tracked), Is.GreaterThan(20));
            Assert.That(Quaternion.Angle(Quaternion.Inverse(spine.rotation) * head.rotation, authored), Is.LessThan(.1f));
            Assert.That(Quaternion.Angle(body, spine.rotation), Is.LessThan(.1f));
            Assert.That(Vector3.Distance(anchor, Feet), Is.LessThan(.001f));
            player.SetBool(Correcting, false);
            Step();
            Assert.That(Quaternion.Angle(head.rotation, tracked), Is.LessThan(.1f));
            player.SetBool(Correcting, true);
            player.SetBool(FootLock, false);
            Step();
            Assert.That(Quaternion.Angle(head.rotation, root.transform.rotation * SleepBody.Yaw(2) *
                samples[0, 2].headRotation), Is.LessThan(.1f));
        }

        [Test]
        public void AdjustedSidesUseBothEndsOfTheGeneratedRollWithoutDoubleMirroring()
        {
            var roll = Object.Instantiate(clips[0, 0]);
            var muscle = EditorCurveBinding.FloatCurve("", typeof(Animator), "Left Arm Down-Up");
            AnimationUtility.SetEditorCurve(roll, muscle, AnimationCurve.Linear(0, -.2f, 1, .4f));
            try
            {
                foreach (int d in new[] { 1, 3 })
                {
                    var side = SleepMotion.Bake(avatar, preset.poses[d], roll, true);
                    try
                    {
                        Assert.That(AnimationUtility.GetEditorCurve(side, muscle).Evaluate(0),
                            Is.EqualTo(d == 1 ? -.2f : .4f).Within(.0001f));
                    }
                    finally { Object.DestroyImmediate(side); }
                }
            }
            finally { Object.DestroyImmediate(roll); }
        }

        [Test]
        public void FourPosesShareHeadingAndCanBeAlignedToOneFootAnchor()
        {
            for (int i = 0; i < 4; ++i)
            {
                var sample = samples[0, i];
                Assert.That(Mathf.Abs(sample.head.x) + Mathf.Abs(sample.head.z), Is.LessThan(.003f), "head " + i);
                Assert.That(Mathf.Abs(sample.feet.x), Is.LessThan(.003f), "feet " + i);
                Assert.That(sample.feet.z, Is.GreaterThan(.2f), "heading " + i);
                var anchor = new Vector3(.08f, .16f, .95f);
                SleepMotion.MatchFeet(avatar, clips[0, i], anchor);
                Assert.That(Vector3.Distance(SleepMotion.Measure(avatar, clips[0, i]).feet, anchor),
                    Is.LessThan(.003f), "match " + i);
            }
        }

        void Play()
        {
            controller = new AnimatorController { name = "Nenkorori test" };
            controller.AddLayer("Underlying");
            controller.layers[0].stateMachine.AddState("Original").motion = clips[0, 2];
            float unit = SleepMotion.Unit(avatar, clips[0, 0], samples[0, 0]);
            SleepBody.Build(controller, settings, clips, samples, unit, true);
            SleepRoll.Build(controller, avatar, clips, unit, settings.blendTime);
            SleepControls.Build(controller, avatar, settings, samples, neutralFace, originalHeads);
            SleepMenu.Install(settings, controller, true);
            graph = PlayableGraph.Create("Nenkorori movement test");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            player = AnimatorControllerPlayable.Create(graph, controller);
            AnimationPlayableOutput.Create(graph, "Body", avatar).SetSourcePlayable(player);
            graph.Play();
            Step();
        }

        void Step()
        {
            for (var i = 0; i < 20; i++) graph.Evaluate(1f / 60);
        }

        Vector3 Position(HumanBodyBones bone) => root.transform.InverseTransformPoint(avatar.GetBoneTransform(bone).position);
        Vector3 Feet => (Position(HumanBodyBones.LeftFoot) + Position(HumanBodyBones.RightFoot)) * .5f;

        [TestCase(false)]
        [TestCase(true)]
        public void RaisedTurnsKeepTheWholeTrackedPose(bool vr)
        {
            settings.autoCorrection = vr;
            var rig = avatar.avatar;
            var hips = avatar.GetBoneTransform(HumanBodyBones.Hips);
            var parent = hips.parent;
            Play();
            Assert.That(avatar.avatar, Is.SameAs(rig));
            Assert.That(hips.parent, Is.SameAs(parent));

            var merge = root.GetComponentInChildren<ModularAvatarMergeAnimator>();
            var fx = merge.gameObject.AddComponent<Animator>();
            fx.runtimeAnimatorController = merge.animator;
            fx.Rebind();
            fx.SetInteger("VRMode", vr ? 1 : 0);
            fx.SetInteger("TrackingType", vr ? 3 : 0);
            fx.SetBool("IsLocal", true);
            fx.SetBool(Enabled, true);
            fx.SetFloat(FreeHeight, .65f);
            player.SetBool(Enabled, true);
            player.SetFloat(FreeHeight, .65f);
            Step();
            for (int i = 0; i < 30; i++) fx.Update(1f / 60);

            var sensors = fx.GetComponentsInChildren<VRCConstraintBase>();
            var head = avatar.GetBoneTransform(HumanBodyBones.Head);
            var center = sensors.OfType<VRCPositionConstraint>().Single(c => c.Sources[0].SourceTransform == head);
            foreach (var host in sensors.Select(c => c.gameObject).Distinct()) host.SendMessage("Start");

            var joints = Enumerable.Range(0, (int)HumanBodyBones.LastBone)
                .Select(i => avatar.GetBoneTransform((HumanBodyBones)i)).Where(t => t).ToArray();
            var rest = joints.Select(t => root.transform.InverseTransformPoint(t.position)).ToArray();
            foreach (float turn in new[] { .5f, 2f, -1f, -4f, 3f })
            {
                root.transform.Rotate(0, turn, 0);
                graph.Evaluate(1f / 60);
                fx.Update(1f / 60);
                for (int i = 0; i < joints.Length; i++)
                    Assert.That(Vector3.Distance(rest[i], root.transform.InverseTransformPoint(joints[i].position)),
                        Is.LessThan(.0001f), "animated " + joints[i].name);

                // Simulate a tracking solution that differs from the authored pose.
                // Sensors may read that solution, but must leave every joint alone.
                hips.Rotate(Vector3.up, turn, Space.World);
                avatar.GetBoneTransform(HumanBodyBones.Spine).Rotate(11, -2 * turn, 5);
                avatar.GetBoneTransform(HumanBodyBones.LeftUpperArm).Rotate(13, -25, 28);
                avatar.GetBoneTransform(HumanBodyBones.RightUpperArm).Rotate(-15, 27, -32);
                head.Rotate(17, 4 * turn, -9);
                var pose = joints.Select(joint => (joint, joint.position, joint.rotation)).ToArray();
                VRCDynamicsScheduler.UpdateConstraints(true);
                VRCDynamicsScheduler.CompleteDynamicsFrame();
                Assert.That(Vector3.Distance(center.transform.position, head.position), Is.LessThan(.0001f));
                foreach (var p in pose)
                {
                    Assert.That(Vector3.Distance(p.position, p.joint.position), Is.LessThan(.0001f), p.joint.name);
                    Assert.That(Quaternion.Angle(p.rotation, p.joint.rotation), Is.LessThan(.05f), p.joint.name);
                }
            }
        }

        [Test]
        public void PositionAdjustmentStaysInAvatarSpaceThroughoutFreeRolls()
        {
            var adjustment = new Vector3(.1f, .03f, -.06f);
            BakePoses(adjustment);
            Play();
            player.SetBool(Enabled, true);
            player.SetFloat(FreeHeight, .35f);
            Step();
            var expected = Vector3.up * .2f + adjustment;
            foreach (int direction in new[] { 1, 2, 3, 0 })
            {
                player.SetInteger(Direction, direction);
                for (int i = 0; i < 20; i++)
                {
                    graph.Evaluate(1f / 60);
                    Assert.That(Vector3.Distance(Position(HumanBodyBones.Head), expected), Is.LessThan(.003f),
                        $"direction {direction}, frame {i}");
                }
                var beforeLock = Feet;
                var anchor = SleepBody.Anchor(samples[0, direction], direction);
                player.SetInteger(AnchorDirection, direction);
                player.SetFloat(AnchorX, anchor.x / 2);
                player.SetFloat(AnchorZ, anchor.z / 2);
                player.SetFloat(Height, (beforeLock.y - MinHeight) / (MaxHeight - MinHeight));
                player.SetBool(FootLock, true);
                Step();
                Assert.That(Vector3.Distance(Feet, beforeLock), Is.LessThan(.003f), $"lock {direction}");
                player.SetBool(FootLock, false);
                Step();
            }
        }

        [Test]
        public void BodyAxisCancelsRootYawAcrossBothSidesAndProne()
        {
            Play();
            player.SetBool(Enabled, true);
            player.SetFloat(FreeHeight, .35f);
            var rootYaw = new[] { 0, -90, 180, 90 };
            for (int d = 0; d < 4; d++)
            {
                root.transform.rotation = Quaternion.AngleAxis(rootYaw[d], Vector3.up);
                player.SetInteger(AnchorDirection, (d + 1) % 4);
                player.SetInteger(Direction, d);
                Step();
                var head = Position(HumanBodyBones.Head);
                var axis = Vector3.ProjectOnPlane(root.transform.rotation * (Feet - head), Vector3.up);
                Assert.That(Vector3.Angle(axis, Vector3.forward), Is.LessThan(.1f), "axis at " + d);
                Assert.That(Vector3.Distance(head, Vector3.up * .2f), Is.LessThan(.003f), "head at " + d);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RollKeepsPivotThroughoutBothDirections(bool locked)
        {
            Play();
            player.SetBool(Enabled, true);
            player.SetBool(FootLock, locked);
            player.SetInteger(AnchorDirection, 3);
            Step();
            Vector3 Pivot() => locked ? Feet : Position(HumanBodyBones.Head);
            var start = Pivot();
            foreach (int d in new[] { 1, 2, 3, 0, 3, 2, 1, 0, 2, 0 })
            {
                player.SetInteger(Direction, d);
                float error = 0;
                for (int i = 0; i < 20; i++)
                {
                    graph.Evaluate(1f / 60);
                    error = Mathf.Max(error, Vector3.Distance(start, Pivot()));
                }
                Assert.That(error, Is.LessThan(.003f), $"turn to {d}");
            }
        }

        [Test]
        public void HalfTurnKeepsAnklesNearTheEndpointHeights()
        {
            Play();
            player.SetBool(Enabled, true);
            Step();
            float start = Feet.y;
            player.SetInteger(Direction, 2);
            var heights = new float[20];
            for (int i = 0; i < heights.Length; i++)
            {
                graph.Evaluate(1f / 60);
                heights[i] = Feet.y;
            }
            for (int i = 0; i < heights.Length; i++)
            {
                float expected = Mathf.Lerp(start, Feet.y, i / (60 * settings.blendTime));
                Assert.That(heights[i], Is.EqualTo(expected).Within(.04f), $"frame {i}");
            }
        }

        [Test]
        public void InstantTurnsNeedNoCorrectionLayer()
        {
            settings.blendTime = 0;
            Play();
            Assert.IsFalse(controller.layers.Any(l => l.name == SleepRoll.Layer));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void LockKeepsStartingAxisAndAnklePositionAcrossTurns(int start)
        {
            Play();
            player.SetBool(Enabled, true);
            player.SetInteger(Direction, start);
            player.SetInteger(AnchorDirection, start);
            Step();
            var anchor = Feet;
            var offset = Quaternion.Euler(0, -90 * start, 0) * anchor;
            player.SetFloat(AnchorX, offset.x / 2);
            player.SetFloat(AnchorZ, offset.z / 2);
            player.SetFloat(Height, (offset.y - MinHeight) / (MaxHeight - MinHeight));
            player.SetBool(FootLock, true);
            for (int turn = 0; turn < 4; turn++)
            {
                player.SetInteger(Direction, (start + turn) % 4);
                Step();
                Assert.That(Vector3.Distance(Feet, anchor), Is.LessThan(.003f), "turn " + turn);
            }
        }

        [TestCase(1)]
        [TestCase(3)]
        public void CenterRestoresSpineAndFeetAfterCompletedAndInterruptedRolls(int direction)
        {
            Play();
            player.SetBool(Enabled, true);
            Step();
            var spine = avatar.GetBoneTransform(HumanBodyBones.Spine);
            var rotation = spine.rotation;
            var feet = Feet;
            foreach (var frames in new[] { 20, 6 })
            {
                player.SetInteger(Direction, direction);
                for (int i = 0; i < frames; ++i) graph.Evaluate(1f / 60);
                Assert.That(Quaternion.Angle(rotation, spine.rotation), Is.GreaterThan(10f));
                player.SetInteger(Direction, 0);
                Step();
                Assert.That(Quaternion.Angle(rotation, spine.rotation), Is.LessThan(.1f), "spine after " + frames);
                Assert.That(Vector3.Distance(Feet, feet), Is.LessThan(.001f), "feet after " + frames);
            }
        }

        [Test]
        public void HeightFollowLockTurnAndReleaseRunInAnimator()
        {
            Play();
            var original = Feet;
            Assert.That(Vector3.Distance(original, samples[0, 2].feet), Is.LessThan(.005f), "idle overlay");
            player.SetBool(Enabled, true);
            player.SetFloat(FreeHeight, .35f);
            Step();
            var baseline = Feet;
            Assert.That(Position(HumanBodyBones.Head).y, Is.EqualTo(.2f).Within(.005f));
            player.SetFloat(FreeHeight, .45f);
            Step();
            Assert.That(Feet.y - baseline.y, Is.EqualTo(.2f).Within(.005f), "free +20 cm");
            var anchor = Feet;
            player.SetFloat(Height, (anchor.y - MinHeight) / (MaxHeight - MinHeight));
            player.SetFloat(AnchorX, anchor.x / 2);
            player.SetFloat(AnchorZ, anchor.z / 2);
            player.SetBool(FootLock, true);
            Step();
            player.SetFloat(FreeHeight, .6f);
            for (int d = 0; d < 4; ++d)
            {
                player.SetInteger(Direction, d);
                Step();
                Assert.That(Vector3.Distance(Feet, anchor), Is.LessThan(.005f), "fixed pose " + d);
            }
            player.SetBool(FootLock, false);
            Step();
            Assert.That(Position(HumanBodyBones.Head).y, Is.EqualTo(.7f).Within(.005f), "release");
            player.SetBool(Enabled, false);
            Step();
            Assert.That(Vector3.Distance(Feet, original), Is.LessThan(.005f), "underlying pose restored");
        }
    }
}
