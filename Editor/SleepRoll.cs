using System.Linq;
using jp.unisakistudio.posingsystemeditor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using static Solris.Nenkorori.SleepParameters;
using Object = UnityEngine.Object;

namespace Solris.Nenkorori
{
    // Correct the nonlinear motion of a point on the skeleton during a linear
    // Animator crossfade. Only the root delta is baked, in the body's own axes.
    // It is independent of the live height, anchor position and captured yaw.
    internal static class SleepRoll
    {
        const int Steps = 24;
        internal const string Layer = "Nenkorori Roll offset";

        internal static void Build(AnimatorController controller, Animator rig, AnimationClip[,] clips,
            float unit, float seconds)
        {
            if (seconds <= 0) return;
            var machine = new AnimatorStateMachine { name = Layer };
            controller.AddLayer(new AnimatorControllerLayer { name = Layer, stateMachine = machine,
                defaultWeight = 1, blendingMode = AnimatorLayerBlendingMode.Additive });
            var zero = PosingSystemConverter.RootOffsetClip(Vector3.zero, Quaternion.identity, "Nenkorori Neutral");
            AnimatorState State(string name, Motion motion)
            {
                var state = machine.AddState(name);
                state.motion = motion;
                state.writeDefaultValues = false;
                return state;
            }
            AnimatorStateTransition Go(AnimatorState from, AnimatorState to)
            {
                var t = from.AddTransition(to);
                t.hasExitTime = false;
                t.hasFixedDuration = true;
                t.duration = 0;
                return t;
            }
            var off = State("Off", zero);
            var rest = Enumerable.Range(0, 4).Select(d => State("Rest " + d, zero)).ToArray();
            var stop = machine.AddAnyStateTransition(off);
            stop.hasExitTime = false;
            stop.canTransitionToSelf = false;
            stop.duration = 0;
            stop.AddCondition(AnimatorConditionMode.IfNot, 0, Enabled);
            for (int d = 0; d < 4; d++)
            {
                var start = Go(off, rest[d]);
                start.AddCondition(AnimatorConditionMode.If, 0, Enabled);
                start.AddCondition(AnimatorConditionMode.Equals, d, Direction);
            }
            for (int p = 0; p < clips.GetLength(0); p++)
            for (int from = 0; from < 4; from++)
            for (int to = from + 1; to < 4; to++)
            {
                var offsets = Bake(rig, clips[p, from], clips[p, to], from, to, unit, zero);
                void Turn(int a, int b, bool locked)
                {
                    var state = State($"{p} {(locked ? "fixed" : "free")} {a} to {b}", locked ? offsets.locked : offsets.free);
                    // A negative state speed starts a non-looping clip at its end.
                    bool reverse = a > b;
                    state.speed = (reverse ? -1 : 1) / seconds;
                    var enter = Go(rest[a], state);
                    enter.AddCondition(AnimatorConditionMode.Equals, b, Direction);
                    enter.AddCondition(AnimatorConditionMode.Equals, p, Preset);
                    enter.AddCondition(locked ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, FootLock);

                    // If interrupted, fade the current delta out over the new blend.
                    // Never resume a partially played curve from a different pose.
                    void Cancel(AnimatorConditionMode mode, int value, string key)
                    {
                        var t = Go(state, off);
                        t.duration = seconds;
                        t.AddCondition(mode, value, key);
                    }
                    Cancel(AnimatorConditionMode.NotEqual, b, Direction);
                    Cancel(AnimatorConditionMode.NotEqual, p, Preset);
                    Cancel(locked ? AnimatorConditionMode.IfNot : AnimatorConditionMode.If, 0, FootLock);
                    var done = Go(state, rest[b]);
                    done.hasExitTime = true;
                    done.exitTime = reverse ? 0 : 1;
                }
                Turn(from, to, false);
                Turn(to, from, false);
                Turn(from, to, true);
                Turn(to, from, true);
            }
        }

        // Sample the roll along +Z before applying any live quarter-turn. Blending
        // two already-yawed bodies can otherwise send the legs through the floor.
        static (AnimationClip free, AnimationClip locked) Bake(Animator rig, AnimationClip a, AnimationClip b,
            int from, int to, float unit, AnimationClip zero)
        {
            var graph = PlayableGraph.Create("Nenkorori roll sampling");
            try
            {
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var mixer = AnimationMixerPlayable.Create(graph, 2);
                AnimationPlayableOutput.Create(graph, "Roll", rig).SetSourcePlayable(mixer);
                void Add(AnimationClip clip, int i)
                {
                    var playable = AnimationClipPlayable.Create(graph, clip);
                    playable.SetApplyFootIK(false);
                    playable.SetApplyPlayableIK(false);
                    graph.Connect(playable, 0, mixer, i);
                }
                Add(a, 0);
                Add(b, 1);
                var frames = new Frame[Steps + 1];
                for (int i = 0; i <= Steps; i++)
                {
                    float t = (float)i / Steps;
                    mixer.SetInputWeight(0, 1 - t);
                    mixer.SetInputWeight(1, t);
                    graph.Evaluate(0);
                    frames[i] = new Frame(rig);
                }
                var qa = SleepMotion.Rotation(a);
                var qb = SleepMotion.Rotation(b);
                var pa = SleepMotion.Translation(a) * unit;
                var pb = SleepMotion.Translation(b) * unit;

                AnimationClip Offset(bool locked)
                {
                    var yawA = locked ? Quaternion.identity : SleepBody.Yaw(from);
                    var yawB = locked ? Quaternion.identity : SleepBody.Yaw(to);
                    var start = yawA * frames[0].Pivot(locked);
                    var end = yawB * frames[Steps].Pivot(locked);
                    var curves = Enumerable.Range(0, 7).Select(_ => new AnimationCurve()).ToArray();
                    for (int i = 0; i <= Steps; i++)
                    {
                        float t = (float)i / Steps;
                        var target = Vector3.Lerp(start, end, t);
                        float floor = Mathf.Lerp(frames[0].lowest, frames[Steps].lowest, t) - target.y;
                        float other = Mathf.Lerp(frames[0].Pivot(!locked).y, frames[Steps].Pivot(!locked).y, t);
                        var pitch = frames[i].SupportTilt(floor, other - target.y, locked);
                        var orient = Quaternion.Slerp(yawA, yawB, t) * pitch;
                        var radius = frames[i].Pivot(locked) - Vector3.Lerp(pa, pb, t);
                        var desired = target - orient * radius;
                        // Undo the root transform the Base crossfade already supplies.
                        var origin = Vector3.Lerp(yawA * pa, yawB * pb, t);
                        var inverse = Quaternion.Inverse(Quaternion.Lerp(yawA * qa, yawB * qb, t));
                        var translation = inverse * (desired - origin) / unit;
                        var turn = inverse * orient * Quaternion.Lerp(qa, qb, t);
                        for (int axis = 0; axis < 3; axis++) curves[axis].AddKey(t, translation[axis]);
                        for (int axis = 0; axis < 4; axis++) curves[3 + axis].AddKey(t, turn[axis]);
                    }
                    var result = Object.Instantiate(zero);
                    result.name = $"Nenkorori Roll {a.name} {from}-{to} {(locked ? "fixed" : "free")}";
                    for (int axis = 0; axis < curves.Length; axis++)
                    {
                        var property = axis < 3 ? "RootT." + "xyz"[axis] : "RootQ." + "xyzw"[axis - 3];
                        AnimationUtility.SetEditorCurve(result, EditorCurveBinding.FloatCurve("", typeof(Animator), property), curves[axis]);
                    }
                    AnimationUtility.SetAdditiveReferencePose(result, zero, 0);
                    return result;
                }
                return (Offset(false), Offset(true));
            }
            finally { graph.Destroy(); }
        }

        internal readonly struct Frame
        {
            static readonly HumanBodyBones[] Support = {
                HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest,
                HumanBodyBones.Head, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
                HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg,
                HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg
            };
            readonly Vector3 head, feet;
            readonly Vector3[] points;
            internal readonly float lowest;

            internal Frame(Animator rig)
            {
                Vector3 Local(Transform t) => rig.transform.InverseTransformPoint(t.position);
                head = Local(rig.GetBoneTransform(HumanBodyBones.Head));
                feet = (Local(rig.GetBoneTransform(HumanBodyBones.LeftFoot)) +
                    Local(rig.GetBoneTransform(HumanBodyBones.RightFoot))) * .5f;
                points = Support.Select(rig.GetBoneTransform).Where(t => t).Select(Local).ToArray();
                lowest = points.Min(v => v.y);
            }

            internal Vector3 Pivot(bool locked) => locked ? feet : head;

            // Solve dy * cos(a) + reach * sin(a) = height about the fixed pivot.
            // A low shoulder near the head must not lever the feet off the bed.
            internal Quaternion SupportTilt(float floor, float otherHeight, bool locked)
            {
                float sign = locked ? -1 : 1;
                float Tilt(Vector3 d, float height)
                {
                    float reach = sign * d.z;
                    float radius = Mathf.Sqrt(d.y * d.y + reach * reach);
                    return Mathf.Asin(Mathf.Clamp(height / radius, -1, 1)) - Mathf.Atan2(d.y, reach);
                }
                float angle = 0;
                foreach (var point in points)
                {
                    var d = point - Pivot(locked);
                    if (sign * d.z > 0 && d.y < floor)
                        angle = Mathf.Max(angle, Tilt(d, floor));
                }
                var other = Pivot(!locked) - Pivot(locked);
                if (sign * other.z > .1f)
                    angle = Mathf.Clamp(angle, Tilt(other, otherHeight - .03f), Tilt(other, otherHeight + .03f));
                return Quaternion.AngleAxis(-sign * Mathf.Clamp(angle * Mathf.Rad2Deg, -15, 15), Vector3.right);
            }
        }
    }
}
