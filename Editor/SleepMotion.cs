using System;
using System.Collections.Generic;
using System.Linq;
using jp.unisakistudio.posingsystemeditor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace Solris.Nenkorori
{
    // Sample only the temporary humanoid used for preview or build.
    internal static class SleepMotion
    {
        internal static readonly string[] Directions = { "仰向け", "左向き", "うつ伏せ", "右向き" };
        static readonly string[] RequiredCurves = { "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w", "RootT.y" };
        static readonly HashSet<string> Muscles = HumanTrait.MuscleName
            .Where(name => !name.StartsWith("Jaw ") && !name.Contains(" Eye ")).ToHashSet();

        internal static string SlotName(SleepPreset preset, int direction) =>
            $"{(string.IsNullOrWhiteSpace(preset.displayName) ? preset.name : preset.displayName)}・{Directions[direction]}";

        // humanMotion stays true even when a required root curve is missing.
        internal static (MessageType type, string message) CheckClip(AnimationClip clip)
        {
            if (!clip) return (MessageType.Error, "クリップが未設定です。");
            var curves = AnimationUtility.GetCurveBindings(clip)
                .Where(b => b.type == typeof(Animator) && b.path == "")
                .Select(b => b.propertyName).ToHashSet();
            var missing = RequiredCurves.Where(key => !curves.Contains(key)).ToArray();
            if (missing.Length > 0)
                return (MessageType.Error, $"「{clip.name}」に {string.Join("、", missing)} がありません。");
            if (!curves.Overlaps(Muscles))
                return (MessageType.Warning, $"「{clip.name}」に身体の筋肉カーブがありません。姿勢を確認してください。");
            return default;
        }

        static EditorCurveBinding Binding(string key) => EditorCurveBinding.FloatCurve("", typeof(Animator), key);

        static float Read(AnimationClip clip, string key, float time = 0)
        {
            var curve = AnimationUtility.GetEditorCurve(clip, Binding(key));
            if (curve == null)
                throw new InvalidOperationException($"[ねんころり] {clip.name} に {key} がありません。Humanoid の寝姿勢を指定してください。");
            return curve.Evaluate(time);
        }

        static void Write(AnimationClip clip, string key, float value) =>
            AnimationUtility.SetEditorCurve(clip, Binding(key), AnimationCurve.Constant(0, 1, value));

        // In bed space the crown points towards the pillow (-Z). Rotating around
        // the bed axis puts the right ear up on the left side and down on the right.
        internal static Quaternion HeadTarget(int direction, Quaternion boneToFace) =>
            Quaternion.AngleAxis(90 * direction, Vector3.forward) *
            Quaternion.LookRotation(Vector3.up, Vector3.back) * Quaternion.Inverse(boneToFace);

        internal static AnimationClip Bake(Animator avatar, PoseSlot slot, AnimationClip adjustedClip = null,
            bool rollSide = false, Quaternion? headTarget = null, AnimationClip originalHead = null)
        {
            var source = adjustedClip != null ? adjustedClip : slot.clip;
            float time = source.length * (rollSide ? (slot.mirror ? 1f : 0f) : .5f);
            bool mirror = slot.mirror && !rollSide;
            var result = new AnimationClip { name = "Nenkorori " + slot.clip.name, frameRate = 60 };
            try
            {
                // Kawaii's generated roll has its original pose at the midpoint.
                // Leave expression, gaze and gesture curves to their respective layers.
                foreach (var binding in AnimationUtility.GetCurveBindings(source))
                {
                    if (binding.type != typeof(Animator) || binding.path != "") continue;
                    var property = binding.propertyName;
                    if (!Muscles.Contains(property)) continue;
                    float value = AnimationUtility.GetEditorCurve(source, binding).Evaluate(time);
                    if (mirror)
                    {
                        if (property.StartsWith("Left ")) property = "Right " + property.Substring(5);
                        else if (property.StartsWith("Right ")) property = "Left " + property.Substring(6);
                        else if (property.Contains("Left-Right")) value = -value;
                    }
                    Write(result, property, value);
                }

                var q = Rotation(source, time);
                if (mirror) q = new Quaternion(q.x, -q.y, -q.z, q.w);
                WriteRotation(result, q);
                Write(result, "RootT.x", 0);
                Write(result, "RootT.y", Read(source, "RootT.y", time));
                Write(result, "RootT.z", 0);
                var settings = AnimationUtility.GetAnimationClipSettings(result);
                settings.loopBlendOrientation = settings.loopBlendPositionXZ = settings.loopBlendPositionY = true;
                settings.keepOriginalOrientation = settings.keepOriginalPositionXZ = settings.keepOriginalPositionY = true;
                AnimationUtility.SetAnimationClipSettings(result, settings);

                // The authored back, side and prone clips have different headings.
                var yaw = BedRotation(Measure(avatar, result));
                if (headTarget.HasValue)
                    yaw = AlignHead(avatar, result, yaw, headTarget.Value, originalHead);
                WriteRotation(result, Quaternion.Euler(slot.rotation) * yaw * q);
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

        static Quaternion BedRotation(PoseSample pose)
        {
            var axis = pose.feet - pose.head;
            return Quaternion.AngleAxis(-Mathf.Atan2(axis.x, axis.z) * Mathf.Rad2Deg, Vector3.up);
        }

        static Quaternion AlignHead(Animator avatar, AnimationClip clip, Quaternion yaw, Quaternion target,
            AnimationClip originalHead)
        {
            var head = avatar.GetBoneTransform(HumanBodyBones.Head);
            var names = HumanTrait.MuscleName;
            var muscles = PosingSystemFaceForwardUtility.Muscles;
            if (originalHead)
                foreach (var i in muscles)
                    Write(originalHead, names[i], AnimationUtility.GetEditorCurve(clip, Binding(names[i]))?.Evaluate(0) ?? 0);

            // Measure leaves the sampled pose on the disposable rig. Moving the
            // neck shifts the head pivot, so refine the bed axis before centering.
            using var handler = new HumanPoseHandler(avatar.avatar, avatar.transform);
            var pose = new HumanPose();
            handler.GetHumanPose(ref pose);
            // GetHumanPose returns world rotation. SetHumanPose inside Solve
            // applies the avatar rotation again unless we remove it here.
            pose.bodyRotation = Quaternion.Inverse(avatar.transform.rotation) * pose.bodyRotation;
            for (int pass = 0; pass < 3; pass++)
            {
                var goal = avatar.transform.rotation * Quaternion.Inverse(yaw) * target;
                PosingSystemFaceForwardUtility.Solve(handler, head, goal, ref pose);
                foreach (var i in muscles) Write(clip, names[i], pose.muscles[i]);
                var next = BedRotation(Measure(avatar, clip));
                if (Quaternion.Angle(yaw, next) < .1f) return next;
                yaw = next;
            }
            return yaw;
        }

        internal static Quaternion Rotation(AnimationClip clip, float time = 0) => new Quaternion(
            Read(clip, "RootQ.x", time), Read(clip, "RootQ.y", time),
            Read(clip, "RootQ.z", time), Read(clip, "RootQ.w", time)).normalized;

        // Use only the disposable calibration rig. Scene poses may include a neck tilt.
        internal static Quaternion NeutralFace(Animator avatar)
        {
            using var handler = new HumanPoseHandler(avatar.avatar, avatar.transform);
            var neutral = new HumanPose { muscles = new float[HumanTrait.MuscleCount],
                bodyPosition = Vector3.up, bodyRotation = Quaternion.identity };
            handler.SetHumanPose(ref neutral);
            return Quaternion.Inverse(avatar.GetBoneTransform(HumanBodyBones.Head).rotation) * avatar.transform.rotation;
        }

        static void WriteRotation(AnimationClip clip, Quaternion rotation)
        {
            for (int i = 0; i < 4; ++i) Write(clip, "RootQ." + "xyzw"[i], rotation[i]);
        }

        internal static void Place(AnimationClip clip, Vector3 offset, Quaternion heading)
        {
            var position = Translation(clip);
            position = heading * (position + offset);
            if (heading != Quaternion.identity) WriteRotation(clip, heading * Rotation(clip));
            for (int i = 0; i < 3; ++i)
                Write(clip, "RootT." + "xyz"[i], position[i]);
        }

        internal static Vector3 Translation(AnimationClip clip) => new Vector3(
            Read(clip, "RootT.x"), Read(clip, "RootT.y"), Read(clip, "RootT.z"));

        static void Translate(AnimationClip clip, Vector3 offset) => Place(clip, offset, Quaternion.identity);

        // Measure retargeted metres per unit of RootT on this avatar.
        internal static float Unit(Animator avatar, AnimationClip clip, PoseSample baseline)
        {
            var trial = Object.Instantiate(clip);
            try
            {
                Translate(trial, Vector3.up * .25f);
                float response = (Measure(avatar, trial).hips.y - baseline.hips.y) * 4;
                if (!(response > .001f)) throw new InvalidOperationException($"[ねんころり] {clip.name} の高さを測定できません。");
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
            var graph = PlayableGraph.Create("Nenkorori sample");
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
