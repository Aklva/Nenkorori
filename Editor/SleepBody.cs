using UnityEditor.Animations;
using UnityEngine;
using static Solris.SleepPose.SleepParameters;
using Object = UnityEngine.Object;

namespace Solris.SleepPose
{
    internal static class SleepBody
    {
        internal const string Layer = "SleepPose Body";

        internal static void Build(AnimatorController controller, SleepPoseSettings settings,
            AnimationClip[,] clips, PoseSample[,] samples, float unit, bool useX)
        {
            var machine = new AnimatorStateMachine { name = Layer };
            var idle = machine.AddState("Off");
            idle.writeDefaultValues = true;
            machine.defaultState = idle;
            controller.AddLayer(new AnimatorControllerLayer
            {
                name = Layer, defaultWeight = 1, stateMachine = machine
            });

            AnimatorStateTransition Enter(AnimatorState state, bool active)
            {
                var transition = machine.AddAnyStateTransition(state);
                transition.canTransitionToSelf = false;
                transition.hasExitTime = false;
                transition.hasFixedDuration = true;
                transition.duration = settings.blendTime;
                transition.AddCondition(active ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, Enabled);
                return transition;
            }

            Enter(idle, false);
            for (int preset = 0; preset < settings.presets.Count; preset++)
            for (int direction = 0; direction < 4; direction++)
            for (int lockMode = 0; lockMode <= 1; lockMode++)
            {
                bool locked = lockMode == 1;
                var state = machine.AddState($"{preset}/{direction}/{(locked ? "Fixed" : "Free")}",
                    new Vector3(400 + direction * 260, 100 + (2 * preset + lockMode) * 70));
                state.iKOnFeet = false;
                state.writeDefaultValues = true;
                var slot = settings.presets[preset].poses[direction];
                state.motion = MotionFor(clips[preset, direction], samples[preset, direction], unit,
                    locked, useX, slot.position.y);
                var transition = Enter(state, true);
                transition.AddCondition(AnimatorConditionMode.Equals, preset, Preset);
                transition.AddCondition(AnimatorConditionMode.Equals, direction, Direction);
                transition.AddCondition(locked ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, FootLock);
            }
        }

        // Both trees use the same muscle curves. Free height places the head at the
        // measured height. Locked coordinates refer to the midpoint between ankles.
        internal static Motion MotionFor(AnimationClip pose, PoseSample sample, float unit, bool locked,
            bool useX, float heightAdjustment)
        {
            AnimationClip At(Vector3 delta)
            {
                var endpoint = Object.Instantiate(pose);
                endpoint.name = pose.name + (locked ? " Fixed" : " Free");
                SleepMotion.Translate(endpoint, delta / unit);
                return endpoint;
            }
            if (!locked)
            {
                Motion Follow(float y) => At(Vector3.up * (y - sample.head.y + heightAdjustment));
                return Blend(FreeHeight, Follow(MinHeight), Follow(MaxHeight));
            }

            Motion Vertical(float x, float z) => Blend(Height,
                At(new Vector3(x, MinHeight, z) - sample.feet),
                At(new Vector3(x, MaxHeight, z) - sample.feet));
            Motion Depth(float x) => Blend(AnchorZ, Vertical(x, -2), Vertical(x, 2), -1);
            return useX ? Blend(AnchorX, Depth(-2), Depth(2), -1) : Depth(0);
        }

        static BlendTree Blend(string parameter, Motion low, Motion high, float min = 0)
        {
            var tree = new BlendTree
            {
                name = parameter, blendParameter = parameter, blendType = BlendTreeType.Simple1D,
                useAutomaticThresholds = false
            };
            tree.AddChild(low, min);
            tree.AddChild(high, 1);
            return tree;
        }
    }
}
