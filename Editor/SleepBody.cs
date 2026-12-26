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
                // A return to the back must be able to interrupt a remaining
                // side blend. Back transitions are added before the side ones.
                transition.interruptionSource = TransitionInterruptionSource.Destination;
                transition.orderedInterruption = true;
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
                state.motion = WithHeading(yaw => MotionFor(clips[preset, direction], samples[preset, direction],
                    unit, locked, useX, slot.position.y, yaw));
                var transition = Enter(state, true);
                transition.AddCondition(AnimatorConditionMode.Equals, preset, Preset);
                transition.AddCondition(AnimatorConditionMode.Equals, direction, Direction);
                transition.AddCondition(locked ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, FootLock);
            }
        }

        // Project the head-to-feet axis onto the floor. Use the same rotation
        // for the humanoid and the reference against which head drift is tested.
        internal static BlendTree WithHeading(System.Func<Quaternion, Motion> motion)
        {
            var tree = new BlendTree
            {
                name = "SleepPose Heading", blendType = BlendTreeType.SimpleDirectional2D,
                blendParameter = HeadingX, blendParameterY = HeadingZ
            };
            // Keep the difference between the linear RootT chord and the
            // rotational arc below 2% of the distance to the pivot.
            for (float angle = 0; angle < 360; angle += 22.5f)
            {
                var yaw = Quaternion.AngleAxis(angle, Vector3.up);
                var axis = yaw * Vector3.forward;
                var child = motion(yaw);
                if (angle == 0) tree.AddChild(child, Vector2.zero);
                tree.AddChild(child, new Vector2(axis.x, axis.z) * .5f);
            }
            return tree;
        }

        // Both trees use the same muscle curves. Free height places the head at the
        // measured height. Locked coordinates refer to the midpoint between ankles.
        static Motion MotionFor(AnimationClip pose, PoseSample sample, float unit, bool locked,
            bool useX, float heightAdjustment, Quaternion heading)
        {
            AnimationClip At(Vector3 delta)
            {
                var endpoint = Object.Instantiate(pose);
                endpoint.name = pose.name + (locked ? " Fixed" : " Free");
                SleepMotion.Place(endpoint, delta / unit, heading);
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
