using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.Constraint.Components;
using VRC.SDK3.Dynamics.Contact.Components;

namespace Solris.SleepPose
{
    // Face proximity is a projection in a scaled box. Unlike world distances it
    // stays normalized when the user changes avatar scale in VRChat.
    internal sealed class SleepSensors
    {
        internal const string Face = "SleepPose/FaceUp", Ear = "SleepPose/RightEarUp";
        internal const string Crown = "SleepPose/CrownUp";
        internal const string RootX = "SleepPose/RootX", RootZ = "SleepPose/RootZ";
        internal const string CrownAlongBed = "SleepPose/CrownAlongBed";
        internal const string Pitch = "SleepPose/Pitch";
        internal static readonly string[] Position = { "SleepPose/X", "SleepPose/Y", "SleepPose/Z" };
        internal static readonly string[] Limits =
            { "SleepPose/YawLeft", "SleepPose/YawRight", "SleepPose/RollLeft", "SleepPose/RollRight" };

        const float Radius = .001f, Arm = .12f;
        internal const float PositionSpan = 3, DirectionSpan = 2.2f;
        internal readonly Transform root;
        readonly Transform probes, headingSource, headingReference, expectedHead, expectedOffset;
        readonly Quaternion boneToFace;
        const string RaisedBack = "Raised back";
        static readonly HumanBodyBones[] BackBones =
        {
            HumanBodyBones.Hips, HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg,
            HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest
        };

        internal SleepSensors(Transform avatar, Transform head, Transform hips, SleepPoseSettings settings, Quaternion neutralFace)
        {
            root = Child(avatar, "SleepPose Sensors");
            root.SetParent(settings.transform, true);
            probes = Child(root, "Probes");
            var center = Follow(probes, head);
            var rotation = Child(center, "Head rotation");
            rotation.rotation = head.rotation;
            FollowRotation(rotation, head);

            // Neutral rig axes can differ from the positive Z facing direction.
            boneToFace = neutralFace;
            var face = Child(rotation, "Face");
            face.localRotation = boneToFace;
            var origin = Sender(center, Vector3.zero);
            var forward = Sender(face, Vector3.forward * Arm);
            var right = Sender(face, Vector3.right * Arm);
            var span = SleepParameters.MaxHeight - SleepParameters.MinHeight;
            Receiver(probes, origin, SleepControls.LiveHeight, Vector3.up, span, SleepParameters.MinHeight + span / 2);
            Receiver(center, forward, Face, Vector3.up, Arm * DirectionSpan);
            Receiver(center, right, Ear, Vector3.up, Arm * DirectionSpan);
            var crown = Sender(face, Vector3.up * Arm);
            Receiver(center, crown, Crown, Vector3.up, Arm * DirectionSpan);

            // Share the head position so root yaw and the crown can both be
            // measured against the same frozen rotation, without translation.
            headingSource = Child(probes, "Bed axis");
            headingReference = Child(center, "Heading reference");
            FollowRotation(headingReference, headingSource);
            var facing = Sender(center, Vector3.forward * Arm);
            Receiver(headingReference, facing, RootX, Vector3.right, Arm * DirectionSpan);
            Receiver(headingReference, facing, RootZ, Vector3.forward, Arm * DirectionSpan);
            Receiver(headingReference, crown, CrownAlongBed, Vector3.back, Arm * DirectionSpan);
            if (!settings.autoCorrection) return;

            expectedOffset = Child(Follow(probes, hips), "Expected offset");
            for (int axis = 0; axis < 3; axis++)
            {
                var unit = Vector3.zero;
                unit[axis] = 1;
                Receiver(expectedOffset, origin, Position[axis], unit, PositionSpan);
            }

            expectedHead = Child(center, "Expected rotation");
            var up = Sender(expectedHead, Vector3.up * Arm);
            // For a relative ZXY rotation, forward.y is -sin(pitch).
            // forward.xz and the inverse rotation's up.xy carry yaw and roll.
            // Two boundary planes per angle test atan2 without angle wrapping.
            Receiver(expectedHead, forward, Pitch, Vector3.up, Arm * DirectionSpan);
            float yaw = settings.angleTolerance.y * Mathf.Deg2Rad;
            float roll = settings.angleTolerance.z * Mathf.Deg2Rad;
            for (int i = 0; i < 2; i++)
            {
                int sign = 2 * i - 1;
                Receiver(expectedHead, forward, Limits[i],
                    new Vector3(sign * Mathf.Cos(yaw), 0, -Mathf.Sin(yaw)), Arm * DirectionSpan);
                Receiver(face, up, Limits[i + 2],
                    new Vector3(sign * Mathf.Cos(roll), -Mathf.Sin(roll), 0), Arm * DirectionSpan);
            }
        }

        // Take the rotations from the same retargeted pose as the head height.
        // The references turn with the avatar, independently of the frozen bed axis.
        internal static AnimationClip BackReference(Animator rig, int preset)
        {
            var clip = new AnimationClip { name = "SleepPose Raised back " + preset };
            clip.SetCurve(RaisedBack, typeof(GameObject), "m_IsActive", AnimationCurve.Constant(0, 1, 1));
            foreach (var bone in BackBones)
            {
                var joint = rig.GetBoneTransform(bone);
                if (!joint) continue;
                var rotation = Quaternion.Inverse(rig.transform.rotation) * joint.rotation;
                for (int i = 0; i < 4; i++)
                    clip.SetCurve(RaisedBack + "/" + bone, typeof(Transform), "m_LocalRotation." + "xyzw"[i],
                        AnimationCurve.Constant(0, 1, rotation[i]));
            }
            return clip;
        }

        internal Transform CreateBackTargets(out AnimationClip release)
        {
            var targets = Child(root, RaisedBack);
            targets.gameObject.SetActive(false);
            release = new AnimationClip { name = "SleepPose Release back" };
            release.SetCurve(RaisedBack, typeof(GameObject), "m_IsActive", AnimationCurve.Constant(0, 1, 0));
            return targets;
        }

        internal static void InstallBackConstraints(Animator avatar, Transform targets)
        {
            // Constraints solve from ancestors to descendants. Capture the tracked
            // neck before changing any torso joint, then cancel that transform
            // immediately so the pelvis still inherits the original armature pose.
            var hips = avatar.GetBoneTransform(HumanBodyBones.Hips);
            var neck = avatar.GetBoneTransform(HumanBodyBones.Neck);
            if (!neck) neck = avatar.GetBoneTransform(HumanBodyBones.Head);
            var parent = hips.parent;
            var tracked = Child(parent, "SleepPose Tracked neck");
            var frame = Child(tracked, "SleepPose Armature");
            CopyPose(tracked, neck);
            CopyPose(frame, parent);
            foreach (var bone in BackBones)
            {
                var joint = avatar.GetBoneTransform(bone);
                if (!joint) continue;
                // Turning the pelvis alone would swing the legs a second time.
                // Keep the thigh axes in avatar space and leave spine flexion free.
                var source = Child(targets, bone.ToString());
                var constraint = FollowRotation(joint, source, onSource: true);
                constraint.AffectsRotationX = bone is HumanBodyBones.Hips
                    or HumanBodyBones.LeftUpperLeg or HumanBodyBones.RightUpperLeg;
            }
            // Keep the head and its eye offset in the same world pose as tracking.
            CopyPose(neck, tracked);

            BindHips(avatar, hips, tracked, frame);

            void CopyPose(Transform target, Transform source)
            {
                var constraint = targets.gameObject.AddComponent<VRCParentConstraint>();
                constraint.TargetTransform = target;
                constraint.Sources.Add(new VRCConstraintSource(source, 1));
                constraint.AffectsPositionX = constraint.AffectsPositionY = constraint.AffectsPositionZ = true;
                constraint.AffectsRotationX = constraint.AffectsRotationY = constraint.AffectsRotationZ = true;
                constraint.GlobalWeight = 1;
                constraint.Locked = constraint.IsActive = true;
            }
        }

        static void BindHips(Animator avatar, Transform hips, Transform tracked, Transform frame)
        {
            // Mecanim binds bones by path. Build just the mapped hierarchy so
            // duplicate bone names on clothing and constraints cannot interfere.
            var description = avatar.avatar.humanDescription;
            var skeleton = description.skeleton.ToList();
            var index = skeleton.FindIndex(b => b.name == hips.name);
            // A fresh entry keeps the bind pose without the old parent path.
            var old = skeleton[index];
            skeleton[index] = new SkeletonBone
            {
                name = old.name, position = old.position, rotation = old.rotation, scale = old.scale
            };
            foreach (var bone in new[] { tracked, frame })
                skeleton.Insert(index++, new SkeletonBone
                    { name = bone.name, rotation = Quaternion.identity, scale = Vector3.one });
            description.skeleton = skeleton.ToArray();

            var rig = new GameObject(skeleton[0].name);
            var copies = new Dictionary<Transform, Transform> { [avatar.transform] = rig.transform };
            Transform Copy(Transform joint)
            {
                if (copies.TryGetValue(joint, out var copy)) return copy;
                var parent = joint == hips ? frame : joint.parent;
                copy = Child(Copy(parent), joint.name);
                copy.SetLocalPositionAndRotation(joint.localPosition, joint.localRotation);
                copy.localScale = joint.localScale;
                copies.Add(joint, copy);
                return copy;
            }
            try
            {
                for (var bone = HumanBodyBones.Hips; bone < HumanBodyBones.LastBone; bone++)
                {
                    var joint = avatar.GetBoneTransform(bone);
                    if (joint) Copy(joint);
                }
                var bound = AvatarBuilder.BuildHumanAvatar(rig, description);
                if (!bound.isValid || !bound.isHuman)
                    throw new InvalidOperationException("Sleep Pose: 旋回補正用の Humanoid を生成できません。");
                // Assigning an Avatar resets the instance to its imported pose.
                // Preserve adjustments made in the scene and by earlier passes.
                var pose = avatar.GetComponentsInChildren<Transform>(true)
                    .Select(t => (joint: t, t.localPosition, t.localRotation, t.localScale)).ToArray();
                hips.SetParent(frame, false);
                avatar.avatar = bound;
                foreach (var p in pose)
                {
                    p.joint.SetLocalPositionAndRotation(p.localPosition, p.localRotation);
                    p.joint.localScale = p.localScale;
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(rig); }
        }

        // The corrected body axis is the zero heading even when a reset or
        // unlock occurs on the side or face down.
        internal AnimationClip BedAxis(int direction)
        {
            var clip = new AnimationClip { name = "SleepPose bed axis " + direction };
            var path = UnityEditor.AnimationUtility.CalculateTransformPath(headingSource, root);
            var yaw = SleepBody.Yaw(direction);
            for (int i = 0; i < 4; i++)
                clip.SetCurve(path, typeof(Transform), "m_LocalRotation." + "xyzw"[i],
                    AnimationCurve.Constant(0, 1, yaw[i]));
            return clip;
        }

        internal AnimationClip Heading(bool frozen)
        {
            var clip = new AnimationClip { name = frozen ? "SleepPose hold heading" : "SleepPose align heading" };
            var path = UnityEditor.AnimationUtility.CalculateTransformPath(headingReference, root);
            clip.SetCurve(path, typeof(VRCRotationConstraint), nameof(VRCRotationConstraint.FreezeToWorld),
                AnimationCurve.Constant(0, 1, frozen ? 1 : 0));
            return clip;
        }

        internal AnimationClip Reference(PoseSample sample, bool active, int anchor = 0)
        {
            var clip = new AnimationClip { name = active ? "SleepPose reference" : "SleepPose off" };
            clip.SetCurve(probes.name, typeof(GameObject), "m_IsActive", AnimationCurve.Constant(0, 1, active ? 1 : 0));
            if (expectedHead == null) return clip;
            var yaw = SleepBody.Yaw(anchor);
            var q = yaw * sample.headRotation * boneToFace;
            var offset = yaw * (sample.head - sample.hips);
            void Set(Transform target, string property, float value)
            {
                var path = UnityEditor.AnimationUtility.CalculateTransformPath(target, root);
                clip.SetCurve(path, typeof(Transform), property, AnimationCurve.Constant(0, 1, value));
            }
            for (int i = 0; i < 4; i++)
            {
                Set(expectedHead, "m_LocalRotation." + "xyzw"[i], q[i]);
                if (i < 3) Set(expectedOffset, "m_LocalPosition." + "xyz"[i], offset[i]);
            }
            return clip;
        }

        static Transform Child(Transform parent, string name)
        {
            var child = new GameObject(name).transform;
            child.SetParent(parent, false);
            return child;
        }

        static VRCRotationConstraint FollowRotation(Transform target, Transform source, bool onSource = false)
        {
            var constraint = (onSource ? source : target).gameObject.AddComponent<VRCRotationConstraint>();
            if (onSource) constraint.TargetTransform = target;
            constraint.Sources.Add(new VRCConstraintSource(source, 1));
            constraint.AffectsRotationX = constraint.AffectsRotationY = constraint.AffectsRotationZ = true;
            constraint.RebakeOffsetsWhenUnfrozen = false;
            constraint.GlobalWeight = 1;
            constraint.Locked = constraint.IsActive = true;
            return constraint;
        }

        static Transform Follow(Transform root, Transform bone)
        {
            var target = Child(root, bone.name + " position");
            target.position = bone.position;
            var constraint = target.gameObject.AddComponent<VRCPositionConstraint>();
            constraint.Sources.Add(new VRCConstraintSource(bone, 1));
            constraint.AffectsPositionX = constraint.AffectsPositionY = constraint.AffectsPositionZ = true;
            constraint.GlobalWeight = 1;
            constraint.Locked = constraint.IsActive = true;
            return target;
        }

        static string Sender(Transform parent, Vector3 offset)
        {
            var sender = Child(parent, "Probe " + parent.childCount).gameObject.AddComponent<VRCContactSender>();
            sender.localOnly = true;
            sender.shapeType = ContactBase.ShapeType.Sphere;
            sender.position = offset;
            sender.radius = Radius;
            var tag = "SleepPose" + Guid.NewGuid().ToString("N");
            sender.collisionTags.Add(tag);
            return tag;
        }

        static void Receiver(Transform parent, string tag, string parameter, Vector3 axis, float span, float center = 0)
        {
            var receiver = Child(parent, parameter.Substring("SleepPose/".Length)).gameObject.AddComponent<VRCContactReceiver>();
            receiver.allowSelf = receiver.localOnly = receiver.useFaceProximity = true;
            receiver.allowOthers = false;
            receiver.receiverType = ContactReceiver.ReceiverType.Proximity;
            receiver.shapeType = ContactBase.ShapeType.Box;
            receiver.rotation = Quaternion.LookRotation(axis, Mathf.Abs(axis.y) > .9f ? Vector3.forward : Vector3.up);
            // Proximity uses the forward surface of the sender, not its center.
            receiver.position = axis * (center + Radius);
            receiver.size = Vector3.one * span;
            receiver.parameter = parameter;
            receiver.collisionTags.Add(tag);
        }
    }
}
