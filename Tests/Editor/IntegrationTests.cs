using System.Collections.Generic;
using System.Linq;
using jp.unisakistudio.posingsystem;
using jp.unisakistudio.posingsystemeditor;
using nadena.dev.modular_avatar.core;
using NUnit.Framework;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using static Solris.Nenkorori.SleepParameters;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

namespace Solris.Nenkorori.Tests
{
    public sealed class IntegrationTests
    {
        GameObject avatar;
        AnimatorController controller;
        List<string> warnings;

        [SetUp]
        public void SetUp()
        {
            avatar = new GameObject("Avatar");
            controller = new AnimatorController();
            warnings = new List<string>();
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
            NenkororiPlugin.ExcludeRbs(avatar);
            Assert.AreEqual(1, avatar.transform.childCount);
            controller.AddParameter("rbs_foot_anchor", AnimatorControllerParameterType.Bool);
            var copy = Object.Instantiate(avatar);
            try
            {
                NenkororiPlugin.ExcludeRbs(copy);
                Assert.AreEqual(0, copy.transform.childCount);
                Assert.AreEqual(1, avatar.transform.childCount);
            }
            finally { Object.DestroyImmediate(copy); }
        }

        [Test]
        public void ReorderedPoseConditionsPreserveTheHighBitsAndVrMode()
        {
            const int id = 513;
            var parameters = PosingSystemConverter.SplitSyncParameters(id, id);
            var expected = KawaiiIntegration.PoseConditions(id, id);
            var entry = PosingSystemConverter.GetEntryTransitionConditions(parameters, true);
            var reordered = KawaiiIntegration.Ordered(entry.Reverse().ToArray());
            Assert.IsTrue(PosingSystemConverter.CompareTransitionConditions(reordered, expected));
            Assert.IsFalse(PosingSystemConverter.CompareTransitionConditions(reordered, KawaiiIntegration.PoseConditions(1, id)));
            var desktop = PosingSystemConverter.GetEntryTransitionConditions(parameters, false);
            Assert.IsFalse(PosingSystemConverter.CompareTransitionConditions(KawaiiIntegration.Ordered(desktop), expected));
        }

        [TestCase("USSPS_HeadTrackingSwitch", "HeadTrackingEnable", "Other")]
        [TestCase("Renamed", "HeadTrackingEnable", "HeadTrackingLock")]
        [TestCase("USSPS_HeadTrackingSwitch", "Renamed", "HeadTrackingLock")]
        public void UnknownLockLayoutIsReportedAndLeftAlone(string layer, string release, string condition)
        {
            controller.AddParameter("HeadTrackingLock", AnimatorControllerParameterType.Bool);
            controller.AddLayer(layer);
            var machine = controller.layers[0].stateMachine;
            var exit = machine.AddState(release).AddTransition(machine.AddState("Locked"));
            exit.AddCondition(AnimatorConditionMode.If, 0, condition);
            KawaiiIntegration.ReleaseLocksDuringSleep(new[] { controller }, warnings);
            Assert.IsEmpty(machine.anyStateTransitions);
            Assert.AreEqual(1, exit.conditions.Length);
            StringAssert.Contains("USSPS_HeadTrackingSwitch", warnings.Single());
        }

        [Test]
        public void NamesAloneDoNotActivateLocksOrBreathing()
        {
            controller.AddLayer("USSPS_HeadTrackingSwitch");
            controller.layers[0].stateMachine.AddState("HeadTrackingEnable");
            controller.AddLayer("USSPS_AdditiveBreathing");
            var machine = controller.layers[1].stateMachine;
            var other = machine.AddAnyStateTransition(machine.AddState("SitSleep"));
            KawaiiIntegration.ReleaseLocksDuringSleep(new[] { controller }, warnings);
            Assert.IsFalse(KawaiiIntegration.UseSleepingBreath(controller));
            Assert.IsEmpty(warnings);
            Assert.IsEmpty(controller.parameters);
            Assert.IsEmpty(other.conditions);
            Assert.IsEmpty(controller.layers[0].stateMachine.anyStateTransitions);
        }

        [TestCase("rbs_enable_suimin")]
        [TestCase("rbs_foot_anchor")]
        public void SingleRbsParameterNeverRemovesAChild(string name)
        {
            var child = new GameObject("Other");
            child.transform.SetParent(avatar.transform);
            child.AddComponent<ModularAvatarParameters>().parameters.Add(new ParameterConfig { nameOrPrefix = name });
            controller.AddParameter("rbs_foot_anchor", AnimatorControllerParameterType.Bool);
            child.AddComponent<ModularAvatarMergeAnimator>().animator = controller;
            NenkororiPlugin.ExcludeRbs(avatar);
            Assert.IsTrue(child);
        }

        [Test]
        public void WeakBreathingOnlyRunsInSleepWhenPosingBreathingIsMissing()
        {
            Assert.IsFalse(KawaiiIntegration.ConfigureBreathing(avatar.transform, new PosingSystem[0], warnings));
            Assert.IsEmpty(warnings);
            var merge = avatar.GetComponentInChildren<ModularAvatarMergeAnimator>();
            Assert.AreEqual(VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.AnimLayerType.Additive, merge.layerType);
            var breathing = (AnimatorController)merge.animator;
            var layer = breathing.layers.Single();
            Assert.AreEqual(AnimatorLayerBlendingMode.Additive, layer.blendingMode);
            var off = layer.stateMachine.defaultState;
            var on = off.transitions.Single().destinationState;
            Assert.IsTrue(on.motion && on.motion.isLooping);
            Assert.AreEqual(Enabled, off.transitions.Single().conditions.Single().parameter);
            Assert.AreEqual(AnimatorConditionMode.IfNot, on.transitions.Single().conditions.Single().mode);
            Assert.AreEqual(1, breathing.parameters.Length);
            Object.DestroyImmediate(breathing);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PosingBreathingUsesItsOwnSleepClipAndRespectsItsSwitch(bool toggle)
        {
            var system = avatar.AddComponent<PosingSystem>();
            system.features.breathing = system.additiveBreathing.enabled = true;
            Assert.IsTrue(KawaiiIntegration.ConfigureBreathing(avatar.transform, new[] { system }, warnings));
            Assert.IsNull(avatar.GetComponentInChildren<ModularAvatarMergeAnimator>());
            controller.AddLayer("USSPS_AdditiveBreathing");
            var machine = controller.layers[0].stateMachine;
            var standing = machine.AddState("Standing");
            var sleep = machine.AddState("SitSleep");
            if (toggle)
            {
                controller.AddParameter("USSPS_Breathing", AnimatorControllerParameterType.Bool);
                var disabled = machine.AddAnyStateTransition(machine.AddState("BreathingOff"));
                disabled.AddCondition(AnimatorConditionMode.IfNot, 0, "USSPS_Breathing");
            }
            var normal = machine.AddAnyStateTransition(standing);
            if (toggle) normal.AddCondition(AnimatorConditionMode.If, 0, "USSPS_Breathing");
            var regularSleep = machine.AddAnyStateTransition(sleep);
            regularSleep.AddCondition(AnimatorConditionMode.Equals, 3, "USSPS_Pose");
            Assert.IsTrue(KawaiiIntegration.UseSleepingBreath(controller));
            var enter = machine.anyStateTransitions.Single(t => t.destinationState == sleep && t != regularSleep);
            Assert.That(enter.conditions.Any(c => c.parameter == Enabled && c.mode == AnimatorConditionMode.If));
            Assert.That(enter.conditions.Any(c => c.parameter == "USSPS_Breathing"), Is.EqualTo(toggle));
            Assert.That(normal.conditions.Any(c => c.parameter == Enabled && c.mode == AnimatorConditionMode.IfNot));
            if (toggle) Assert.AreEqual(1, machine.anyStateTransitions[0].conditions.Length);
        }

        [Test]
        public void FourPresetMenuUsesTwoBitsForTheAnchorAndThirtyFourInTotal()
        {
            var settings = avatar.AddComponent<NenkororiSettings>();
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
            var settings = avatar.AddComponent<NenkororiSettings>();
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
                var entry = root.controls.Single();
                Assert.AreEqual("ねんころり", entry.name);
                var menu = entry.subMenu;
                Assert.AreEqual(Enabled, menu.controls.Single(c => c.name == "睡眠モード").parameter.name);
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
