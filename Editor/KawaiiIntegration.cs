using System;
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
            var result = new Dictionary<AnimationClip, (AnimationClip clip, bool side)>();
            foreach (var system in systems)
            {
                var merge = PosingSystemConverter.GetCommonMergeAnimator(system);
                var controller = merge ? merge.animator as AnimatorController : null;
                var machine = controller?.layers.FirstOrDefault(l => l.name == "USSPS_Locomotion")?.stateMachine;
                var entries = machine ? Entries(machine).Where(e => e.destinationState)
                    .Select(e => (conditions: Ordered(e.conditions), state: e.destinationState)).ToArray() : null;
                int maxId = PosingSystemConverter.GetMaxSyncedParameterValue(system.GetComponentInParent<VRCAvatarDescriptor>());
                foreach (var pose in system.defines.SelectMany(group => group.animations))
                {
                    if (!pose.enabled || !(pose.animationClip is AnimationClip original) || !original) continue;
                    // A null value marks a configured pose whose generated motion is missing.
                    result.TryAdd(original, default);
                    var side = pose.isRollover ? pose.rolloverSideAnimation : null;
                    if (side) result.TryAdd(side, default);
                    if (entries == null) continue;
                    var expected = PoseConditions(pose.syncdParameterValue, maxId);
                    var state = entries.FirstOrDefault(e =>
                        PosingSystemConverter.CompareTransitionConditions(e.conditions, expected)).state;
                    var motion = state?.motion;
                    while (motion is BlendTree tree && tree.blendParameter == "FootHeight")
                        motion = tree.children.OrderBy(c => Mathf.Abs(.5f - c.threshold)).FirstOrDefault().motion;
                    if (!(motion is AnimationClip adjusted) || !adjusted) continue;
                    result[original] = (adjusted, false);
                    // Generated rolls contain the adjusted left, center and right at 0, .5 and 1.
                    if (side && !result[side].clip && adjusted.name.Contains("_USSPS_RolloverCentered"))
                        result[side] = (adjusted, true);
                }
            }
            return result;
        }

        static IEnumerable<AnimatorTransition> Entries(AnimatorStateMachine machine) =>
            machine.entryTransitions.Concat(machine.stateMachines.SelectMany(child => Entries(child.stateMachine)));

        // Transition conditions are ANDed. A prebuilt controller may store them in a different order.
        internal static AnimatorCondition[] Ordered(AnimatorCondition[] conditions) =>
            conditions.OrderBy(c => c.parameter, StringComparer.Ordinal).ThenBy(c => c.mode).ToArray();

        internal static AnimatorCondition[] PoseConditions(int id, int maxId) =>
            Ordered(PosingSystemConverter.GetEntryTransitionConditions(
                PosingSystemConverter.SplitSyncParameters(id, maxId), true));

        // When the posing system already owns breathing, keep its custom clip, fade and
        // optional expression toggle. Otherwise reuse the bundled weak clip only in bed.
        internal static bool ConfigureBreathing(Transform parent, PosingSystem[] systems, List<string> warnings)
        {
            if (systems.Any(PosingSystemFeatureUtility.UsesBreathing)) return true;
            var clip = PosingSystemConverter.ResolveAdditiveBreathingClip(new PosingSystem.AdditiveBreathingSettings
                { sitSleepLevel = PosingSystem.BreathingLevel.Weak }, PosingSystem.LocomotionTypeGroup.SitSleep);
            if (!clip)
            {
                warnings.Add("睡眠中の呼吸に必要な「弱」のクリップが見つかりません。");
                return false;
            }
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

        internal static bool UseSleepingBreath(AnimatorController controller)
        {
            var machine = controller.layers.FirstOrDefault(l =>
                l.name == PosingSystemConverter.AdditiveBreathingLayerName)?.stateMachine;
            if (!machine) return false;
            var sleep = machine.states.FirstOrDefault(s =>
                s.state.name == nameof(PosingSystem.LocomotionTypeGroup.SitSleep)).state;
            var transitions = machine.anyStateTransitions;
            if (!sleep || transitions.Any(t => !t.destinationState) ||
                !transitions.Any(t => t.destinationState == sleep && t.conditions.Any(c =>
                    c.parameter == "USSPS_Pose" && c.mode == AnimatorConditionMode.Equals))) return false;
            if (!controller.parameters.Any(p => p.name == SleepParameters.Enabled))
                controller.AddParameter(SleepParameters.Enabled, AnimatorControllerParameterType.Bool);
            foreach (var t in transitions)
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
            return true;
        }

        static readonly (string layer, string release, string parameter, string label)[] Locks =
        {
            ("USSPS_AutoLockHead", "Tracking", "USSPS_AutoLockHead", "頭の自動固定"),
            ("USSPS_HeadTrackingSwitch", "HeadTrackingEnable", "HeadTrackingLock", "頭の固定"),
            ("USSPS_HandTrackingSwitch", "HandTrackingEnable", "HandTrackingLock", "手の固定"),
            ("USSPS_LocomotionSwitch", "LocomotionEnable", "LocomotionLock", "移動の固定")
        };

        // Kawaii's tracking merger combines independent requests with logical OR.
        // Keep its preference values untouched and park only its own lock switches in
        // their existing release states. They re-evaluate the preferences on exit.
        internal static void ReleaseLocksDuringSleep(AnimatorController[] controllers, List<string> warnings)
        {
            var parameters = controllers.SelectMany(c => c.parameters).Select(p => p.name).ToHashSet();
            foreach (var (layer, release, parameter, label) in Locks)
            {
                if (!parameters.Contains(parameter)) continue;
                var matches = (from c in controllers
                               from l in c.layers
                               where l.name == layer
                               from s in l.stateMachine.states
                               where s.state.name == release && s.state.transitions.Any(t =>
                                   t.conditions.Any(condition => condition.parameter == parameter))
                               select (controller: c, machine: l.stateMachine, target: s.state)).ToArray();
                if (matches.Length != 1)
                {
                    warnings.Add($"{label}の解除先を特定できません（{layer}）。睡眠中も固定が残る場合があります。");
                    continue;
                }
                var (controller, machine, target) = matches[0];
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
