using System.Collections.Generic;
using System.Linq;
using jp.unisakistudio.posingsystem;
using jp.unisakistudio.posingsystemeditor;
using nadena.dev.modular_avatar.core;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace Solris.Nenkorori
{
    internal static class KawaiiIntegration
    {
        // Match by the pose selector emitted on this build, not display names or
        // generated asset paths, which can both change after editing presets.
        internal static Dictionary<AnimationClip, (AnimationClip clip, bool side)> AdjustedClips(PosingSystem[] systems)
        {
            var result = new Dictionary<AnimationClip, (AnimationClip, bool)>();
            foreach (var system in systems)
            {
                var merge = PosingSystemConverter.GetCommonMergeAnimator(system);
                if (!merge || !(merge.animator is AnimatorController controller)) continue;
                var machine = controller.layers.FirstOrDefault(l => l.name == "USSPS_Locomotion")?.stateMachine;
                if (!machine) continue;
                var entries = Entries(machine).Where(e => e.destinationState &&
                    e.conditions.Any(c => c.parameter == "VRMode" && c.mode == AnimatorConditionMode.NotEqual)).ToArray();
                foreach (var pose in system.defines.SelectMany(group => group.animations))
                {
                    if (!pose.enabled || !(pose.animationClip is AnimationClip original) || !original) continue;
                    int id = pose.syncdParameterValue;
                    var entry = entries.FirstOrDefault(e => Matches(e.conditions, id));
                    var motion = entry?.destinationState.motion;
                    while (motion is BlendTree tree && tree.blendParameter == "FootHeight")
                        motion = tree.children.OrderBy(c => Mathf.Abs(.5f - c.threshold)).FirstOrDefault().motion;
                    if (!(motion is AnimationClip adjusted) || !adjusted) continue;
                    result[original] = (adjusted, false);
                    // Generated rolls contain the adjusted left, center and right at 0, .5 and 1.
                    if (pose.isRollover && pose.rolloverSideAnimation && adjusted.name.Contains("_USSPS_RolloverCentered"))
                        result.TryAdd(pose.rolloverSideAnimation, (adjusted, true));
                }
            }
            return result;
        }

        static IEnumerable<AnimatorTransition> Entries(AnimatorStateMachine machine) =>
            machine.entryTransitions.Concat(machine.stateMachines.SelectMany(child => Entries(child.stateMachine)));

        // When the posing system already owns breathing, keep its custom clip, fade and
        // optional expression toggle. Otherwise reuse the bundled weak clip only in bed.
        internal static bool ConfigureBreathing(Transform parent, PosingSystem[] systems)
        {
            if (systems.Any(PosingSystemFeatureUtility.UsesBreathing)) return true;
            var clip = PosingSystemConverter.ResolveAdditiveBreathingClip(new PosingSystem.AdditiveBreathingSettings
                { sitSleepLevel = PosingSystem.BreathingLevel.Weak }, PosingSystem.LocomotionTypeGroup.SitSleep);
            if (!clip) return false;
            var machine = new AnimatorStateMachine { name = "Nenkorori Breathing" };
            var controller = new AnimatorController { name = machine.name };
            controller.AddParameter(SleepParameters.Enabled, AnimatorControllerParameterType.Bool);
            var host = new GameObject(machine.name);
            host.transform.SetParent(parent, false);
            var merge = host.AddComponent<ModularAvatarMergeAnimator>();
            merge.layerType = VRCAvatarDescriptor.AnimLayerType.Additive;
            merge.pathMode = MergeAnimatorPathMode.Absolute;
            merge.animator = controller;
            var off = machine.AddState("Off");
            var on = machine.AddState("Breathe");
            on.motion = clip;
            controller.AddLayer(new AnimatorControllerLayer { name = machine.name, stateMachine = machine,
                defaultWeight = 1, blendingMode = AnimatorLayerBlendingMode.Additive });
            foreach (var t in new[] { off.AddTransition(on), on.AddTransition(off) })
            {
                t.hasExitTime = false;
                t.hasFixedDuration = true;
                t.duration = .35f;
                t.AddCondition(t.destinationState == on ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot,
                    0, SleepParameters.Enabled);
            }
            return false;
        }

        internal static void UseSleepingBreath(AnimatorController controller)
        {
            var machine = controller.layers.FirstOrDefault(l =>
                l.name == PosingSystemConverter.AdditiveBreathingLayerName)?.stateMachine;
            if (!machine) return;
            var sleep = machine.states.FirstOrDefault(s =>
                s.state.name == nameof(PosingSystem.LocomotionTypeGroup.SitSleep)).state;
            if (!sleep) return;
            if (!controller.parameters.Any(p => p.name == SleepParameters.Enabled))
                controller.AddParameter(SleepParameters.Enabled, AnimatorControllerParameterType.Bool);
            foreach (var t in machine.anyStateTransitions)
                if (t.destinationState.name != PosingSystemConverter.AdditiveBreathingDisabledStateName)
                    t.AddCondition(AnimatorConditionMode.IfNot, 0, SleepParameters.Enabled);
            var enter = machine.AddAnyStateTransition(sleep);
            enter.canTransitionToSelf = false;
            enter.hasExitTime = false;
            enter.hasFixedDuration = true;
            enter.duration = .35f;
            enter.AddCondition(AnimatorConditionMode.If, 0, SleepParameters.Enabled);
            const string toggle = PosingSystemConverter.AdditiveBreathingEnabledParameterName;
            if (controller.parameters.Any(p => p.name == toggle))
                enter.AddCondition(AnimatorConditionMode.If, 0, toggle);
        }

        static bool Matches(AnimatorCondition[] conditions, int id)
        {
            var low = conditions.FirstOrDefault(c => c.parameter == "USSPS_Pose" && c.mode == AnimatorConditionMode.Equals);
            if (string.IsNullOrEmpty(low.parameter) || (int)low.threshold != (id & 255)) return false;
            for (int bit = 0; bit < 8; bit++)
                if (conditions.Any(c => c.parameter == "USSPS_Pose" + bit && c.mode == AnimatorConditionMode.If)
                    != ((id & (256 << bit)) != 0)) return false;
            return true;
        }

        // Kawaii's tracking merger combines independent requests with logical OR.
        // Keep its preference values untouched and park only its own lock switches in
        // their existing release states. They re-evaluate the preferences on exit.
        internal static void ReleaseLocksDuringSleep(AnimatorController controller)
        {
            foreach (var layer in controller.layers)
            {
                string release = layer.name switch
                {
                    "USSPS_AutoLockHead" => "Tracking",
                    "USSPS_HeadTrackingSwitch" => "HeadTrackingEnable",
                    "USSPS_HandTrackingSwitch" => "HandTrackingEnable",
                    "USSPS_LocomotionSwitch" => "LocomotionEnable",
                    _ => null
                };
                if (release == null) continue;
                var machine = layer.stateMachine;
                var target = machine.states.FirstOrDefault(s => s.state.name == release).state;
                if (!target) continue;
                if (!controller.parameters.Any(p => p.name == SleepParameters.Enabled))
                    controller.AddParameter(SleepParameters.Enabled, AnimatorControllerParameterType.Bool);
                var park = machine.AddAnyStateTransition(target);
                park.canTransitionToSelf = false;
                park.duration = 0;
                park.hasExitTime = false;
                park.AddCondition(AnimatorConditionMode.If, 0, SleepParameters.Enabled);
                foreach (var transition in target.transitions)
                    transition.AddCondition(AnimatorConditionMode.IfNot, 0, SleepParameters.Enabled);
            }
        }
    }
}
