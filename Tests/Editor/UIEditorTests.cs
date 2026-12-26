using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Solris.SleepPose.Tests
{
    public class UIEditorTests
    {
        [Test]
        public void BundledKawaiiPosesPopulateAllFourDefaultSets()
        {
            var catalog = SleepPoseSetup.Catalog(null);
            Assert.That(catalog.Count(x => x.Clip.name.StartsWith("SitSleepUp_")), Is.GreaterThanOrEqualTo(17));
            Assert.That(catalog.Count(x => x.Clip.name.StartsWith("SitSleepDown_")), Is.GreaterThanOrEqualTo(16));
            var presets = SleepPoseSetup.Defaults(catalog).ToList();
            try
            {
                Assert.That(presets.Count, Is.EqualTo(4));
                foreach (var preset in presets)
                {
                    Assert.That(preset.poses.Length, Is.EqualTo(4));
                    foreach (var slot in preset.poses)
                        Assert.That(slot.clip && slot.clip.humanMotion, Is.True, preset.displayName);
                    var left = preset.poses[1];
                    var right = preset.poses[3];
                    if (left.clip == right.clip) Assert.That(left.mirror, Is.Not.EqualTo(right.mirror));
                }
            }
            finally
            {
                foreach (var preset in presets) Object.DestroyImmediate(preset);
            }
        }

        [Test]
        public void CorrectedDefaultsDoNotTriggerAnotherDirection()
        {
            const string robot = "Packages/com.vrchat.avatars/Samples/Dynamics/Robot Avatar/Tutorial_Robot_Avatar_Dynamics_Demo_v1.fbx";
            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(robot));
            var presets = SleepPoseSetup.Defaults(SleepPoseSetup.Catalog(null)).ToList();
            try
            {
                var animator = root.GetComponent<Animator>();
                animator.runtimeAnimatorController = null;
                var head = animator.GetBoneTransform(HumanBodyBones.Head);
                var face = Quaternion.Inverse(head.rotation) * root.transform.rotation;
                var angle = root.AddComponent<SleepPoseSettings>().rollAngle;
                var threshold = Mathf.Sin(angle * Mathf.Deg2Rad);
                foreach (var preset in presets)
                for (int direction = 0; direction < 4; direction++)
                {
                    var clip = SleepMotion.Bake(animator, preset.poses[direction]);
                    try
                    {
                        var q = SleepMotion.Measure(animator, clip).headRotation * face;
                        float forward = (q * Vector3.forward).y;
                        float right = (q * Vector3.right).y;
                        float[] projections = { forward, right, -forward, -right };
                        for (int other = 0; other < 4; other++)
                            if (direction != other)
                                Assert.That(projections[other], Is.LessThan(threshold), $"{preset.displayName} {clip.name} → {other}");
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
        public void ReorderingKeepsInitialPreset()
        {
            for (var initial = 0; initial < 4; initial++)
            for (var from = 0; from < 4; from++)
            for (var to = 0; to < 4; to++)
            {
                var order = Enumerable.Range(0, 4).ToList();
                order.RemoveAt(from);
                order.Insert(to, from);
                var selected = SleepPoseInspector.MovedIndex(initial, from, to);
                Assert.That(order[selected], Is.EqualTo(initial));
            }
        }

        [Test]
        public void ScrubberInterpolatesAdjacentClipsAndWrapsAtProne()
        {
            Assert.That(SleepPosePreview.Weight(0, 0), Is.EqualTo(1));
            Assert.That(SleepPosePreview.Weight(1, -90), Is.EqualTo(1));
            Assert.That(SleepPosePreview.Weight(2, -180), Is.EqualTo(1));
            Assert.That(SleepPosePreview.Weight(2, 180), Is.EqualTo(1));
            Assert.That(SleepPosePreview.Weight(3, 90), Is.EqualTo(1));
            for (var angle = -180; angle <= 180; angle++)
            {
                var weights = Enumerable.Range(0, 4).Select(i => SleepPosePreview.Weight(i, angle)).ToArray();
                Assert.That(weights.Sum(), Is.EqualTo(1).Within(.00001f));
                Assert.That(weights.Count(w => w > 0), Is.LessThanOrEqualTo(2));
                Assert.That(weights[SleepPosePreview.NearestDirection(angle)], Is.EqualTo(weights.Max()));
            }
        }
    }
}
