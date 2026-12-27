using UnityEditor.Animations;
using UnityEngine;
using static Solris.Nenkorori.SleepParameters;
using Object = UnityEngine.Object;

namespace Solris.Nenkorori
{
    internal static class SleepBody
    {
        internal const string Layer = "Nenkorori Body";

        // Slots run back, left, prone, right. The normalized pose points along +Z.
        internal static Quaternion Yaw(int direction) => Quaternion.AngleAxis(90f * direction, Vector3.up);

        // Baking centers the head at the slot's X/Z offset. The anchor tree
        // rotates bed coordinates, so only the head-to-feet vector turns.
        internal static Vector3 Anchor(PoseSample sample, int direction) =>
            sample.feet - sample.head + Quaternion.Inverse(Yaw(direction)) * sample.head;

        internal static void Build(AnimatorController controller, NenkororiSettings settings,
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
            {
                void Pose(int? anchor)
                {
                    var mode = anchor.HasValue ? $"Fixed {anchor}" : "Free";
                    var row = 5 * preset + (anchor.HasValue ? anchor.Value + 1 : 0);
                    var state = machine.AddState($"{preset}/{direction}/{mode}",
                        new Vector3(400 + direction * 260, 100 + row * 70));
                    state.iKOnFeet = false;
                    state.writeDefaultValues = true;
                    var slot = settings.presets[preset].poses[direction];
                    state.motion = MotionFor(clips[preset, direction], samples[preset, direction],
                        unit, anchor.HasValue, useX, slot.position, Yaw(anchor ?? direction));
                    var transition = Enter(state, true);
                    transition.AddCondition(AnimatorConditionMode.Equals, preset, Preset);
                    transition.AddCondition(AnimatorConditionMode.Equals, direction, Direction);
                    transition.AddCondition(anchor.HasValue ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, FootLock);
                    if (anchor.HasValue)
                        transition.AddCondition(AnimatorConditionMode.Equals, anchor.Value, AnchorDirection);
                }

                Pose(null);
                for (int anchor = 0; anchor < 4; anchor++) Pose(anchor);
            }
        }

        // Both trees use the same muscle curves. Free height places the head at the
        // measured height. Locked coordinates refer to the midpoint between ankles.
        static Motion MotionFor(AnimationClip pose, PoseSample sample, float unit, bool locked,
            bool useX, Vector3 adjustment, Quaternion heading)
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
                // Place rotates the whole clip. Keep the requested displacement in avatar space.
                var offset = Quaternion.Inverse(heading) * adjustment - sample.head;
                Motion Follow(float y) => At(Vector3.up * y + offset);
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
