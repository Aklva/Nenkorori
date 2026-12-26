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
using static Solris.SleepPose.SleepParameters;

namespace Solris.SleepPose.Tests
{
    public sealed class SleepBodyTests
    {
        const string Robot = "Packages/com.vrchat.avatars/Samples/Dynamics/Robot Avatar/Tutorial_Robot_Avatar_Dynamics_Demo_v1.fbx";
        GameObject root;
        Animator avatar;
        Avatar generatedRig;
        SleepPreset preset;
        SleepPoseSettings settings;
        readonly AnimationClip[,] clips = new AnimationClip[1, 4];
        readonly AnimationClip[,] originalHeads = new AnimationClip[1, 4];
        readonly PoseSample[,] samples = new PoseSample[1, 4];
        AnimationClip backReference;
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
            settings = root.AddComponent<SleepPoseSettings>();
            preset = SleepPoseSetup.Defaults(SleepPoseSetup.Catalog(null)).First();
            settings.presets.Add(preset);
            neutralFace = SleepMotion.NeutralFace(avatar);
            for (var i = 0; i < 4; i++)
            {
                originalHeads[0, i] = new AnimationClip();
                clips[0, i] = SleepMotion.Bake(avatar, preset.poses[i],
                    headTarget: SleepMotion.HeadTarget(i, neutralFace), originalHead: originalHeads[0, i]);
                samples[0, i] = SleepMotion.Measure(avatar, clips[0, i]);
                if (i == 0) backReference = SleepSensors.BackReference(avatar, 0);
            }
        }

        [TearDown]
        public void Cleanup()
        {
            if (graph.IsValid()) graph.Destroy();
            foreach (var clip in clips) if (clip) Object.DestroyImmediate(clip);
            foreach (var clip in originalHeads) if (clip) Object.DestroyImmediate(clip);
            if (backReference) Object.DestroyImmediate(backReference);
            if (controller) Object.DestroyImmediate(controller);
            if (preset) Object.DestroyImmediate(preset);
            if (root) Object.DestroyImmediate(root);
            if (generatedRig) Object.DestroyImmediate(generatedRig);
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
            controller = new AnimatorController { name = "Sleep Pose test" };
            controller.AddLayer("Underlying");
            controller.layers[0].stateMachine.AddState("Original").motion = clips[0, 2];
            float unit = SleepMotion.Unit(avatar, clips[0, 0], samples[0, 0]);
            SleepBody.Build(controller, settings, clips, samples, unit, true);
            SleepRoll.Build(controller, avatar, clips, unit, settings.blendTime);
            var targets = SleepControls.Build(controller, avatar, settings, samples, neutralFace, originalHeads, new[] { backReference });
            SleepMenu.Install(settings, controller, true);
            SleepSensors.InstallBackConstraints(avatar, targets);
            generatedRig = avatar.avatar;
            graph = PlayableGraph.Create("Sleep Pose movement test");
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

        Animator BackControls(bool vr)
        {
            var merge = root.GetComponentInChildren<ModularAvatarMergeAnimator>();
            var fx = merge.gameObject.AddComponent<Animator>();
            fx.runtimeAnimatorController = merge.animator;
            fx.Rebind();
            fx.SetInteger("VRMode", vr ? 1 : 0);
            fx.SetInteger("TrackingType", vr ? 3 : 0);
            fx.SetBool("IsLocal", true);
            fx.SetBool(AutoRoll, vr);
            fx.SetBool(Enabled, true);
            return fx;
        }

        [Test]
        public void BackSetupPreservesTheRigAndItsInstanceAdjustments()
        {
            root.transform.localScale = Vector3.one * 1.1f;
            var head = avatar.GetBoneTransform(HumanBodyBones.Head);
            head.localPosition += new Vector3(.001f, .002f, .003f);
            var bones = Enumerable.Range(0, (int)HumanBodyBones.LastBone)
                .Select(i => avatar.GetBoneTransform((HumanBodyBones)i)).ToArray();
            var transforms = bones.Where(b => b).Append(root.transform)
                .Select(t => (t, t.localPosition, t.localRotation, t.localScale)).ToArray();
            var scale = avatar.humanScale;
            var targets = new GameObject("Test constraints");
            targets.transform.SetParent(root.transform, false);
            targets.SetActive(false);
            SleepSensors.InstallBackConstraints(avatar, targets.transform);
            generatedRig = avatar.avatar;
            foreach (var pose in transforms)
            {
                Assert.That(Vector3.Distance(pose.localPosition, pose.t.localPosition), Is.LessThan(.0001f), pose.t.name);
                Assert.That(Quaternion.Angle(pose.localRotation, pose.t.localRotation), Is.LessThan(.05f), pose.t.name);
                Assert.That(pose.t.localScale, Is.EqualTo(pose.localScale), pose.t.name);
            }
            avatar.Rebind();
            Assert.That(avatar.humanScale, Is.EqualTo(scale).Within(.0001f));
            for (int i = 0; i < bones.Length; i++)
                Assert.That(avatar.GetBoneTransform((HumanBodyBones)i), Is.SameAs(bones[i]), ((HumanBodyBones)i).ToString());
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RaisedBackKeepsHipsAndShouldersWithTheFeetThroughSmallReversals(bool vr)
        {
            settings.autoCorrection = vr;
            Play();
            var fx = BackControls(vr);
            player.SetBool(Enabled, true);
            player.SetFloat(FreeHeight, .65f);
            fx.SetFloat(FreeHeight, .65f);
            Step();
            for (int i = 0; i < 20; i++) fx.Update(1f / 60);

            var hips = avatar.GetBoneTransform(HumanBodyBones.Hips);
            var thighs = new[] { HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg }
                .Select(avatar.GetBoneTransform).ToArray();
            var spine = avatar.GetBoneTransform(HumanBodyBones.Spine);
            var chest = avatar.GetBoneTransform(HumanBodyBones.Chest);
            var rest = Quaternion.Inverse(root.transform.rotation) * hips.rotation;
            var head = avatar.GetBoneTransform(HumanBodyBones.Head);
            var joints = new[] { HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
                HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot, HumanBodyBones.LeftToes, HumanBodyBones.RightToes }
                .Where(b => avatar.GetBoneTransform(b)).ToArray();
            var positions = joints.Select(Position).ToArray();
            foreach (var host in fx.GetComponentsInChildren<VRCConstraintBase>()
                         .Where(c => c.TargetTransform).Select(c => c.gameObject).Distinct())
                host.SendMessage("Start");

            var restHead = Position(HumanBodyBones.Head);
            Vector3 Eye() => head.TransformPoint(neutralFace * new Vector3(0, .09f, .07f));
            foreach (float turn in new[] { .5f, 2f, -1f, -4f, 3f })
            {
                root.transform.Rotate(0, turn, 0);
                graph.Evaluate(1f / 60);
                fx.Update(1f / 60);
                // Simulate IK advancing the hips and leaving the shoulders
                // behind while both legs already have the correct heading.
                var legAngles = thighs.Select(t => t.rotation).ToArray();
                var back = spine.rotation;
                hips.rotation = Quaternion.AngleAxis(turn, Vector3.up) * hips.rotation;
                spine.rotation = Quaternion.AngleAxis(-.5f * turn, Vector3.up) * back;
                if (chest) chest.rotation = Quaternion.AngleAxis(-.5f * turn, Vector3.up) * chest.rotation;
                for (int i = 0; i < thighs.Length; i++) thighs[i].rotation = legAngles[i];
                // Tracking has already placed the eyes, independently of the
                // animated rest pose. Preserve this frame's view, even on reversal.
                head.Rotate(17, 4 * turn, -9);
                var trackedPosition = head.position;
                var trackedRotation = head.rotation;
                var eye = Eye();
                VRCDynamicsScheduler.UpdateConstraints(true);
                VRCDynamicsScheduler.CompleteDynamicsFrame();
                Assert.That(Vector3.Distance(eye, Eye()), Is.LessThan(.0001f), "eye");
                Assert.That(Vector3.Distance(trackedPosition, head.position), Is.LessThan(.0001f), "head");
                Assert.That(Quaternion.Angle(trackedRotation, head.rotation), Is.LessThan(.05f), "head rotation");
                Assert.That(Quaternion.Angle(hips.rotation, root.transform.rotation * rest), Is.LessThan(.1f));
                for (int i = 0; i < joints.Length; i++)
                    Assert.That(Vector3.Distance(positions[i], Position(joints[i])), Is.LessThan(.002f), joints[i].ToString());
            }
            fx.SetBool(Enabled, false);
            fx.Update(1f / 60);
            graph.Evaluate(1f / 60);
            Assert.That(Vector3.Distance(restHead, Position(HumanBodyBones.Head)), Is.LessThan(.0001f), "released");
            var release = head.rotation * Quaternion.Euler(14, -23, 5);
            hips.Rotate(0, 12, 8);
            head.rotation = release;
            var freeEye = Eye();
            VRCDynamicsScheduler.UpdateConstraints(true);
            VRCDynamicsScheduler.CompleteDynamicsFrame();
            Assert.That(Vector3.Distance(freeEye, Eye()), Is.LessThan(.0001f), "unconstrained eye");
            Assert.That(Quaternion.Angle(release, head.rotation), Is.LessThan(.05f), "unconstrained head");
        }

        [Test]
        public void BackConstraintsReleaseAtFloorLevelAndBeforeRollsAndFootLock()
        {
            Play();
            var fx = BackControls(false);
            var hips = avatar.GetBoneTransform(HumanBodyBones.Hips);
            var control = fx.GetComponentsInChildren<VRCRotationConstraint>(true).Single(c => c.TargetTransform == hips);
            bool ActiveAfter(int frames)
            {
                for (int i = 0; i < frames; i++) fx.Update(1f / 60);
                return control.gameObject.activeInHierarchy;
            }
            void Lift(float metres) => fx.SetFloat(FreeHeight,
                (samples[0, 0].head.y + metres - MinHeight) / (MaxHeight - MinHeight));
            Lift(0);
            Assert.IsFalse(ActiveAfter(25));
            Lift(.2f);
            Assert.IsTrue(ActiveAfter(25));
            Lift(.035f);
            Assert.IsTrue(ActiveAfter(2));
            Lift(0);
            Assert.IsFalse(ActiveAfter(1));
            Lift(.2f);
            Assert.IsTrue(ActiveAfter(25));
            fx.SetInteger(Direction, 1);
            Assert.IsFalse(ActiveAfter(1));
            fx.SetInteger(Direction, 0);
            Assert.IsFalse(ActiveAfter(8), "still blending");
            Assert.IsTrue(ActiveAfter(16));
            fx.SetBool(FootLock, true);
            Assert.IsFalse(ActiveAfter(1));
            fx.SetBool(FootLock, false);
            Assert.IsTrue(ActiveAfter(25));
            fx.SetBool("AFK", true);
            Assert.IsFalse(ActiveAfter(1));
            fx.SetBool("AFK", false);
            Assert.IsTrue(ActiveAfter(25));
            fx.SetBool(Enabled, false);
            Assert.IsFalse(ActiveAfter(1));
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
