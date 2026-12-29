using System;
using System.Linq;
using jp.unisakistudio.posingsystem;
using nadena.dev.ndmf;
using nadena.dev.ndmf.platform;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDK3.Dynamics.Contact.Components;
using Object = UnityEngine.Object;
using static Solris.Nenkorori.SleepParameters;
using Layer = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.AnimLayerType;

namespace Solris.Nenkorori.Tests
{
    public sealed class AvatarBuildTests
    {
        const string Robot = "Packages/com.vrchat.avatars/Samples/Dynamics/Robot Avatar/Tutorial_Robot_Avatar_Dynamics_Demo_v1.fbx";
        const string Kawaii = "Packages/jp.unisakistudio.kawaiiposing/可愛いポーズ.prefab";

        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, false)]
        public void SleepControlsSurviveTheAvatarBuild(bool withPoses, bool breathing)
        {
            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(Robot));
            var presets = NenkororiSetup.Defaults(NenkororiSetup.Catalog(null)).ToList();
            try
            {
                var animator = root.GetComponent<Animator>();
                animator.runtimeAnimatorController = null;
                var descriptor = root.AddComponent<VRCAvatarDescriptor>();
                descriptor.autoFootsteps = false;
                descriptor.autoLocomotion = true;
                descriptor.lipSync = VRC.SDKBase.VRC_AvatarDescriptor.LipSyncStyle.VisemeParameterOnly;
                descriptor.ViewPosition = root.transform.InverseTransformPoint(animator.GetBoneTransform(HumanBodyBones.Head).position);
                descriptor.customizeAnimationLayers = true;
                descriptor.baseAnimationLayers = new[] { Layer.Base, Layer.Additive, Layer.Gesture, Layer.Action, Layer.FX }
                    .Select(type => new VRCAvatarDescriptor.CustomAnimLayer { type = type, isDefault = true }).ToArray();
                descriptor.specialAnimationLayers = Array.Empty<VRCAvatarDescriptor.CustomAnimLayer>();
                if (withPoses)
                {
                    var poses = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(Kawaii), root.transform)
                        .GetComponentInChildren<PosingSystem>();
                    if (!poses.thumbnailPackObject) poses.thumbnailPackObject = Texture2D.whiteTexture;
                    poses.features.breathing = poses.additiveBreathing.enabled = breathing;
                }
                var settings = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(NenkororiSetup.PrefabPath),
                    root.transform).GetComponent<NenkororiSettings>();
                settings.presets.AddRange(presets);

                using var assets = new OverrideTemporaryDirectoryScope(null);
                var build = AvatarProcessor.ProcessAvatar(root, AmbientPlatform.CurrentPlatform);
                Assert.IsTrue(build.Successful);
                var state = build.GetState<NenkororiPlugin.BuildState>();
                Assert.IsEmpty(state.warnings);
                Assert.AreEqual(withPoses ? 16 : 0, state.adjustedCount);
                var layers = descriptor.baseAnimationLayers.Select(l => l.animatorController).OfType<AnimatorController>()
                    .SelectMany(c => c.layers).ToArray();
                Assert.IsTrue(layers.Any(l => l.name == SleepBody.Layer));
                Assert.IsTrue(layers.Any(l => l.name == SleepRoll.Layer));
                var names = new[] { "USSPS_LocomotionSwitch", "USSPS_HeadTrackingSwitch",
                    "USSPS_HandTrackingSwitch", "USSPS_AutoLockHead" };
                var locks = layers.Where(l => names.Contains(l.name)).ToArray();
                Assert.AreEqual(withPoses ? 4 : 0, locks.Length);
                Assert.IsTrue(locks.All(HasSleepSwitch));

                var breath = layers.Single(l => l.name == (breathing ? "USSPS_AdditiveBreathing" : "Nenkorori Breathing"));
                if (breathing)
                {
                    Assert.IsTrue(HasSleepSwitch(breath));
                    Assert.IsFalse(layers.Any(l => l.name == "Nenkorori Breathing"));
                }
                Assert.AreEqual(20, root.GetComponentsInChildren<VRCContactReceiver>(true)
                    .Count(c => c.parameter.StartsWith(Prefix)));
                Assert.AreEqual(34, descriptor.expressionParameters.parameters
                    .Where(p => p.networkSynced && p.name.StartsWith(Prefix))
                    .Sum(p => p.valueType == VRCExpressionParameters.ValueType.Bool ? 1 : (int)p.bitWidth));
            }
            finally
            {
                Object.DestroyImmediate(root);
                foreach (var preset in presets) Object.DestroyImmediate(preset);
            }
        }

        static bool HasSleepSwitch(AnimatorControllerLayer layer) =>
            layer.stateMachine.anyStateTransitions.Any(t =>
                t.conditions.Any(c => c.parameter == Enabled && c.mode == AnimatorConditionMode.If));
    }
}
