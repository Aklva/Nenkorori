using System.Collections.Generic;
using System.Linq;
using jp.unisakistudio.posingsystem;
using jp.unisakistudio.posingsystemeditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Solris.SleepPose
{
    internal static class KawaiiIntegration
    {
        // Match by the pose selector emitted on this build, not display names or
        // generated asset paths, which can both change after editing presets.
        internal static Dictionary<AnimationClip, AnimationClip> AdjustedClips(PosingSystem[] systems)
        {
            var result = new Dictionary<AnimationClip, AnimationClip>();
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
                    if (motion is AnimationClip adjusted && adjusted) result[original] = adjusted;
                }
            }
            return result;
        }

        static IEnumerable<AnimatorTransition> Entries(AnimatorStateMachine machine) =>
            machine.entryTransitions.Concat(machine.stateMachines.SelectMany(child => Entries(child.stateMachine)));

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
