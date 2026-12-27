using System.Linq;
using System.Collections.Generic;
using jp.unisakistudio.posingsystem;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Solris.Nenkorori.Tests
{
    public class UIEditorTests
    {
        [Test]
        public void SetupPrefabAndBuildPluginMatchTheInstalledPackage()
        {
            var package = PackageInfo.FindForAssembly(typeof(NenkororiSettings).Assembly);
            Assert.That(package.name, Is.EqualTo(NenkororiPlugin.Instance.QualifiedName));
            Assert.That(package.displayName, Is.EqualTo(NenkororiPlugin.Instance.DisplayName));

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(NenkororiSetup.PrefabPath);
            Assert.That(prefab, Is.Not.Null);
            Assert.That(prefab.name, Is.EqualTo(package.displayName));
            Assert.That(prefab.GetComponent<NenkororiSettings>(), Is.Not.Null);
        }

        [Test]
        public void BundledKawaiiPosesPopulateAllFourDefaultSets()
        {
            var catalog = NenkororiSetup.Catalog(null);
            Assert.That(catalog.Count(x => x.Clip.name.StartsWith("SitSleepUp_")), Is.GreaterThanOrEqualTo(17));
            Assert.That(catalog.Count(x => x.Clip.name.StartsWith("SitSleepDown_")), Is.GreaterThanOrEqualTo(16));
            var presets = NenkororiSetup.Defaults(catalog).ToList();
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
                        Assert.That(SleepMotion.CheckClip(slot.clip).type, Is.EqualTo(MessageType.None), preset.displayName);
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
        public void BundledCatalogHasCompleteRootAndMuscleCurves()
        {
            foreach (var choice in NenkororiSetup.Catalog(null))
                Assert.AreEqual(MessageType.None, SleepMotion.CheckClip(choice.Clip).type, choice.Clip.name);
        }

        [TestCase("RootT.y")]
        [TestCase("RootQ.w")]
        [TestCase("muscles")]
        public void ValidationUsesTheActualBuildClipAndIdentifiesTheSlot(string remove)
        {
            var go = new GameObject();
            var settings = go.AddComponent<NenkororiSettings>();
            var preset = NenkororiSetup.Defaults(NenkororiSetup.Catalog(null)).First();
            settings.presets.Add(preset);
            var original = preset.poses[2].clip;
            var bad = Object.Instantiate(original);
            try
            {
                foreach (var binding in AnimationUtility.GetCurveBindings(bad))
                    if (binding.propertyName == remove || remove == "muscles" && HumanTrait.MuscleName.Contains(binding.propertyName))
                        AnimationUtility.SetEditorCurve(bad, binding, null);
                var adjusted = new Dictionary<AnimationClip, (AnimationClip, bool)> { [original] = (bad, false) };
                var warnings = new List<string>();
                if (remove == "muscles")
                {
                    NenkororiPlugin.CheckClips(settings, adjusted, warnings);
                    StringAssert.Contains("筋肉", warnings.Single());
                }
                else
                {
                    var error = Assert.Throws<System.InvalidOperationException>(() =>
                        NenkororiPlugin.CheckClips(settings, adjusted, warnings));
                    StringAssert.Contains("標準・うつ伏せ", error.Message);
                    StringAssert.Contains(remove, error.Message);
                }
                warnings.Clear();
                adjusted[original] = default;
                NenkororiPlugin.CheckClips(settings, adjusted, warnings);
                StringAssert.Contains("標準・うつ伏せ", warnings.Single());
                adjusted.Clear();
                warnings.Clear();
                NenkororiPlugin.CheckClips(settings, adjusted, warnings);
                Assert.IsEmpty(warnings);
            }
            finally
            {
                Object.DestroyImmediate(bad);
                Object.DestroyImmediate(preset);
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void DisabledRolloverUsesTheConfiguredSideOrBundledFallback()
        {
            const string path = "Packages/jp.unisakistudio.kawaiiposing/可愛いポーズ.prefab";
            var source = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            try
            {
                var pose = source.GetComponentInChildren<PosingSystem>(true).defines.SelectMany(g => g.animations)
                    .First(p => p.animationClip && p.animationClip.name == "SitSleepUp_Straight");
                var bundled = pose.rolloverSideAnimation;
                var custom = NenkororiSetup.Catalog(null).First(c => c.Clip.name == "SleepRollSide_Cat").Clip;
                pose.isRollover = false;
                foreach (var side in new[] { custom, null })
                {
                    pose.rolloverSideAnimation = side;
                    var preset = NenkororiSetup.Defaults(NenkororiSetup.Catalog(source)).First();
                    try
                    {
                        Assert.AreSame(side ? side : bundled, preset.poses[1].clip);
                        Assert.AreSame(preset.poses[1].clip, preset.poses[3].clip);
                        Assert.IsTrue(preset.poses[3].mirror);
                    }
                    finally { Object.DestroyImmediate(preset); }
                }
            }
            finally { Object.DestroyImmediate(source); }
        }

        [Test]
        public void RestoringDefaultClipsKeepsUserEdits()
        {
            var preset = NenkororiSetup.Defaults(NenkororiSetup.Catalog(null)).First();
            var saved = Object.Instantiate(preset);
            try
            {
                saved.poses[1].clip = saved.poses[3].clip = null;
                saved.poses[1].position = Vector3.right * .05f;
                saved.poses[0].clip = preset.poses[2].clip;
                NenkororiSetup.RestoreMissingClips(saved, preset);
                Assert.AreSame(preset.poses[1].clip, saved.poses[1].clip);
                Assert.AreSame(preset.poses[3].clip, saved.poses[3].clip);
                Assert.IsTrue(saved.poses[3].mirror);
                Assert.AreEqual(Vector3.right * .05f, saved.poses[1].position);
                Assert.AreSame(preset.poses[2].clip, saved.poses[0].clip);
            }
            finally
            {
                Object.DestroyImmediate(saved);
                Object.DestroyImmediate(preset);
            }
        }

        [Test]
        public void CustomRolloverPairTakesPrecedenceOverBundledSide()
        {
            var catalog = NenkororiSetup.Catalog(null);
            var first = catalog.FindIndex(c => c.Clip.name == "SitSleepUp_Straight");
            var custom = catalog.First(c => c.Clip.name == "SleepRollSide_Cat").Clip;
            catalog[first] = new NenkororiSetup.Choice(catalog[first].Clip, "Renamed", "Group", null, custom);
            var preset = NenkororiSetup.Defaults(catalog).First();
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
                var selected = NenkororiInspector.MovedIndex(initial, from, to);
                Assert.That(order[selected], Is.EqualTo(initial));
            }
        }

        [Test]
        public void ScrubberInterpolatesAdjacentClipsAndWrapsAtProne()
        {
            Assert.That(NenkororiPreview.Weight(0, 0), Is.EqualTo(1));
            Assert.That(NenkororiPreview.Weight(1, -90), Is.EqualTo(1));
            Assert.That(NenkororiPreview.Weight(2, -180), Is.EqualTo(1));
            Assert.That(NenkororiPreview.Weight(2, 180), Is.EqualTo(1));
            Assert.That(NenkororiPreview.Weight(3, 90), Is.EqualTo(1));
            for (var angle = -180; angle <= 180; angle++)
            {
                var weights = Enumerable.Range(0, 4).Select(i => NenkororiPreview.Weight(i, angle)).ToArray();
                Assert.That(weights.Sum(), Is.EqualTo(1).Within(.00001f));
                Assert.That(weights.Count(w => w > 0), Is.LessThanOrEqualTo(2));
                Assert.That(weights[NenkororiPreview.NearestDirection(angle)], Is.EqualTo(weights.Max()));
            }
        }
    }
}
