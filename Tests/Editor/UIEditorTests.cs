using System.Linq;
using NUnit.Framework;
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
                var rolls = catalog.Where(c => c.Side).ToArray();
                Assert.That(rolls.Length, Is.EqualTo(3));
                foreach (var roll in rolls)
                {
                    var paired = presets.Single(p => p.poses[0].clip == roll.Clip);
                    Assert.AreSame(roll.Side, paired.poses[1].clip);
                    Assert.AreSame(roll.Side, paired.poses[3].clip);
                    Assert.IsFalse(paired.poses[1].mirror);
                    Assert.IsTrue(paired.poses[3].mirror);
                }
                Assert.AreEqual("抱きつき", presets[3].displayName);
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
        public void CustomRolloverPairTakesPrecedenceOverBundledSide()
        {
            var catalog = SleepPoseSetup.Catalog(null);
            var first = catalog.FindIndex(c => c.Clip.name == "SitSleepUp_Straight");
            var custom = catalog.First(c => c.Clip.name == "SleepRollSide_Cat").Clip;
            catalog[first] = new SleepPoseSetup.Choice(catalog[first].Clip, "Renamed", "Group", null, custom);
            var preset = SleepPoseSetup.Defaults(catalog).First();
            try
            {
                Assert.AreSame(custom, preset.poses[1].clip);
                Assert.AreSame(custom, preset.poses[3].clip);
            }
            finally { Object.DestroyImmediate(preset); }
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
