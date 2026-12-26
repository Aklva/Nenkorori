using System.Linq;
using nadena.dev.modular_avatar.core;
using NUnit.Framework;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using static Solris.SleepPose.SleepParameters;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

namespace Solris.SleepPose.Tests
{
    public sealed class IntegrationTests
    {
        GameObject avatar;
        AnimatorController controller;

        [SetUp]
        public void SetUp()
        {
            avatar = new GameObject("Avatar");
            controller = new AnimatorController();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(avatar);
            Object.DestroyImmediate(controller);
        }

        [Test]
        public void ExclusionRequiresBothRbsParametersAndMatchingControllerOnBuildCopy()
        {
            var child = new GameObject("Renamed");
            child.transform.SetParent(avatar.transform);
            var host = child.AddComponent<ModularAvatarParameters>();
            host.parameters.Add(new ParameterConfig { nameOrPrefix = "rbs_enable_suimin" });
            host.parameters.Add(new ParameterConfig { nameOrPrefix = "rbs_foot_anchor" });
            child.AddComponent<ModularAvatarMergeAnimator>().animator = controller;
            SleepPosePlugin.ExcludeRbs(avatar);
            Assert.AreEqual(1, avatar.transform.childCount);
            controller.AddParameter("rbs_foot_anchor", AnimatorControllerParameterType.Bool);
            var copy = Object.Instantiate(avatar);
            try
            {
                SleepPosePlugin.ExcludeRbs(copy);
                Assert.AreEqual(0, copy.transform.childCount);
                Assert.AreEqual(1, avatar.transform.childCount);
            }
            finally { Object.DestroyImmediate(copy); }
        }

        [Test]
        public void FourPresetMenuUsesTwoBitsForTheAnchorAndThirtyFourInTotal()
        {
            var settings = avatar.AddComponent<SleepPoseSettings>();
            for (int i = 0; i < 4; i++) settings.presets.Add(ScriptableObject.CreateInstance<SleepPreset>());
            SleepMenu.Install(settings, controller, false);
            try
            {
                var synced = avatar.GetComponent<ModularAvatarParameters>().parameters.Where(p => !p.localOnly).ToArray();
                var anchor = synced.Single(p => p.nameOrPrefix == AnchorDirection);
                Assert.AreEqual(ParameterSyncType.Int, anchor.syncType);
                Assert.AreEqual(2, anchor.bitWidth);
                Assert.IsFalse(anchor.saved);
                Assert.AreEqual(34, synced.Sum(p => p.syncType == ParameterSyncType.Bool ? 1 : p.bitWidth));
            }
            finally
            {
                DestroyMenu(avatar.GetComponent<ModularAvatarMenuInstaller>().menuToAppend);
                foreach (var preset in settings.presets) Object.DestroyImmediate(preset);
            }
        }

        [Test]
        public void PresetPagesReserveZeroForReleaseAndFitEightControls()
        {
            var settings = avatar.AddComponent<SleepPoseSettings>();
            settings.autoCorrection = false;
            for (int i = 0; i < 16; i++)
            {
                var preset = ScriptableObject.CreateInstance<SleepPreset>();
                preset.displayName = "Test " + i;
                settings.presets.Add(preset);
            }
            SleepMenu.Install(settings, controller, false);
            var root = avatar.GetComponent<ModularAvatarMenuInstaller>().menuToAppend;
            try
            {
                var menu = root.controls.Single().subMenu;
                Assert.IsFalse(menu.controls.Any(c => c.parameter?.name == AutoCorrect));
                var page = menu.controls.Single(c => c.name == "プリセット").subMenu;
                int count = 0;
                while (page)
                {
                    Assert.LessOrEqual(page.controls.Count, 8);
                    foreach (var button in page.controls.Where(c => c.type == Control.ControlType.Button))
                    {
                        Assert.AreEqual(SelectPreset, button.parameter.name);
                        Assert.AreEqual("Test " + count, button.name);
                        Assert.AreEqual(++count, button.value);
                    }
                    page = page.controls.SingleOrDefault(c => c.subMenu)?.subMenu;
                }
                Assert.AreEqual(16, count);
                var configs = avatar.GetComponent<ModularAvatarParameters>().parameters;
                Assert.IsTrue(configs.Single(p => p.nameOrPrefix == SelectPreset).localOnly);
                Assert.AreEqual(4, configs.Single(p => p.nameOrPrefix == Preset).bitWidth);
                Assert.IsFalse(configs.Any(p => p.nameOrPrefix == Correcting || p.nameOrPrefix == AnchorX));
            }
            finally
            {
                DestroyMenu(root);
                foreach (var preset in settings.presets) Object.DestroyImmediate(preset);
            }
        }

        static void DestroyMenu(VRCExpressionsMenu menu)
        {
            foreach (var control in menu.controls)
                if (control.subMenu) DestroyMenu(control.subMenu);
            Object.DestroyImmediate(menu);
        }
    }
}
