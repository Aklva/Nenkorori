using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using static Solris.SleepPose.SleepParameters;

namespace Solris.SleepPose.Tests
{
    public sealed class SleepBodyTests
    {
        const string Robot = "Packages/com.vrchat.avatars/Samples/Dynamics/Robot Avatar/Tutorial_Robot_Avatar_Dynamics_Demo_v1.fbx";
        GameObject root;
        Animator avatar;
        SleepPreset preset;
        SleepPoseSettings settings;
        readonly AnimationClip[,] clips = new AnimationClip[1, 4];
        readonly PoseSample[,] samples = new PoseSample[1, 4];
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
            settings.blendTime = .1f;
            preset = SleepPoseSetup.Defaults(SleepPoseSetup.Catalog(null)).First();
            settings.presets.Add(preset);
            for (var i = 0; i < 4; i++)
            {
                clips[0, i] = SleepMotion.Bake(avatar, preset.poses[i]);
                samples[0, i] = SleepMotion.Measure(avatar, clips[0, i]);
            }
        }

        [TearDown]
        public void Cleanup()
        {
            if (graph.IsValid()) graph.Destroy();
            foreach (var clip in clips) if (clip) Object.DestroyImmediate(clip);
            if (controller) Object.DestroyImmediate(controller);
            if (preset) Object.DestroyImmediate(preset);
            if (root) Object.DestroyImmediate(root);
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
            SleepMenu.Install(settings, controller, true);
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
