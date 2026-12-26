using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace Solris.SleepPose
{
    // Sample only the temporary humanoid used for preview or build.
    internal static class SleepMotion
    {
        static EditorCurveBinding Binding(string key) => EditorCurveBinding.FloatCurve("", typeof(Animator), key);

        static float Read(AnimationClip clip, string key)
        {
            var curve = AnimationUtility.GetEditorCurve(clip, Binding(key));
            if (curve == null)
                throw new InvalidOperationException($"Sleep Pose: {clip.name} に {key} がありません。Humanoid の寝姿勢を指定してください。");
            return curve.Evaluate(clip.length * .5f);
        }

        static void Write(AnimationClip clip, string key, float value) =>
            AnimationUtility.SetEditorCurve(clip, Binding(key), AnimationCurve.Constant(0, 1, value));

        internal static AnimationClip Bake(Animator avatar, SleepPoseSlot slot, AnimationClip adjustedClip = null)
        {
            var source = adjustedClip != null ? adjustedClip : slot.clip;
            var result = new AnimationClip { name = "SleepPose " + slot.clip.name, frameRate = 60 };
            try
            {
                // Kawaii's generated roll has its original pose at the midpoint.
                // Leave expression, gaze and gesture curves to their respective layers.
                var muscles = HumanTrait.MuscleName;
                foreach (var binding in AnimationUtility.GetCurveBindings(source))
                {
                    if (binding.type != typeof(Animator) || binding.path != "") continue;
                    var property = binding.propertyName;
                    if (property.StartsWith("Jaw ") || property.Contains(" Eye ") ||
                        Array.IndexOf(muscles, property) < 0) continue;
                    float value = AnimationUtility.GetEditorCurve(source, binding).Evaluate(source.length * .5f);
                    if (slot.mirror)
                    {
                        if (property.StartsWith("Left ")) property = "Right " + property.Substring(5);
                        else if (property.StartsWith("Right ")) property = "Left " + property.Substring(6);
                        else if (property.Contains("Left-Right")) value = -value;
                    }
                    Write(result, property, value);
                }

                var q = new Quaternion(Read(source, "RootQ.x"), Read(source, "RootQ.y"),
                    Read(source, "RootQ.z"), Read(source, "RootQ.w")).normalized;
                if (slot.mirror) q = new Quaternion(q.x, -q.y, -q.z, q.w);
                WriteRotation(result, q);
                Write(result, "RootT.x", 0);
                Write(result, "RootT.y", Read(source, "RootT.y"));
                Write(result, "RootT.z", 0);
                var settings = AnimationUtility.GetAnimationClipSettings(result);
                settings.loopBlendOrientation = settings.loopBlendPositionXZ = settings.loopBlendPositionY = true;
                settings.keepOriginalOrientation = settings.keepOriginalPositionXZ = settings.keepOriginalPositionY = true;
                AnimationUtility.SetAnimationClipSettings(result, settings);

                // The authored back, side and prone clips have different headings.
                var pose = Measure(avatar, result);
                var axis = pose.feet - pose.head;
                float yaw = -Mathf.Atan2(axis.x, axis.z) * Mathf.Rad2Deg;
                WriteRotation(result, Quaternion.Euler(slot.rotation) * Quaternion.AngleAxis(yaw, Vector3.up) * q);
                var centered = Measure(avatar, result);
                var displacement = slot.position - Vector3.ProjectOnPlane(centered.head, Vector3.up);
                Translate(result, displacement / Unit(avatar, result, centered));
                return result;
            }
            catch
            {
                Object.DestroyImmediate(result);
                throw;
            }
        }

        static void WriteRotation(AnimationClip clip, Quaternion rotation)
        {
            for (int i = 0; i < 4; ++i) Write(clip, "RootQ." + "xyzw"[i], rotation[i]);
        }

        internal static void Translate(AnimationClip clip, Vector3 offset)
        {
            for (int i = 0; i < 3; ++i)
            {
                var key = "RootT." + "xyz"[i];
                Write(clip, key, Read(clip, key) + offset[i]);
            }
        }

        // Measure retargeted metres per unit of RootT on this avatar.
        internal static float Unit(Animator avatar, AnimationClip clip, PoseSample baseline)
        {
            var trial = Object.Instantiate(clip);
            try
            {
                Translate(trial, Vector3.up * .25f);
                float response = (Measure(avatar, trial).hips.y - baseline.hips.y) * 4;
                if (!(response > .001f)) throw new InvalidOperationException($"Sleep Pose: {clip.name} の高さを測定できません。");
                return response;
            }
            finally { Object.DestroyImmediate(trial); }
        }

        internal static void MatchFeet(Animator avatar, AnimationClip clip, Vector3 target)
        {
            var sample = Measure(avatar, clip);
            Translate(clip, (target - sample.feet) / Unit(avatar, clip, sample));
        }

        internal static PoseSample Measure(Animator avatar, AnimationClip clip)
        {
            var root = avatar.transform;
            var graph = PlayableGraph.Create("Sleep Pose sample");
            try
            {
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                avatar.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                avatar.applyRootMotion = false;
                var playable = AnimationClipPlayable.Create(graph, clip);
                playable.SetApplyFootIK(false);
                playable.SetApplyPlayableIK(false);
                AnimationPlayableOutput.Create(graph, "Pose", avatar).SetSourcePlayable(playable);
                graph.Evaluate(0);
                Vector3 Position(HumanBodyBones bone) => root.InverseTransformPoint(avatar.GetBoneTransform(bone).position);
                return new PoseSample
                {
                    head = Position(HumanBodyBones.Head),
                    hips = Position(HumanBodyBones.Hips),
                    feet = (Position(HumanBodyBones.LeftFoot) + Position(HumanBodyBones.RightFoot)) * .5f,
                    headRotation = Quaternion.Inverse(root.rotation) * avatar.GetBoneTransform(HumanBodyBones.Head).rotation
                };
            }
            finally { graph.Destroy(); }
        }
    }
}
