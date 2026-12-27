using System;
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
        internal const string HeadTurn = "SleepPose/HeadTurn", ChestTurn = "SleepPose/ChestTurn",
            HipTurn = "SleepPose/HipTurn";
        internal const string Pitch = "SleepPose/Pitch";
        internal static readonly string[] Position = { "SleepPose/X", "SleepPose/Y", "SleepPose/Z" };
        internal static readonly string[] Limits =
            { "SleepPose/YawLeft", "SleepPose/YawRight", "SleepPose/RollLeft", "SleepPose/RollRight" };

        const float Radius = .001f, Arm = .12f;
        internal const float PositionSpan = 3, DirectionSpan = 2.2f;
        internal readonly Transform root;
        internal readonly int turnPreset;
        readonly Transform probes, headingSource, headingReference, expectedHead, expectedOffset;
        readonly Quaternion boneToFace;

        internal SleepSensors(Transform avatar, Transform head, Transform hips, Transform chest,
            SleepPoseSettings settings, Quaternion neutralFace)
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
            // Presets can be renamed or reordered. Only the straight supine
            // pose has a neutral chest and hip axis for this test.
            turnPreset = chest ? settings.presets.FindIndex(p => p.poses[0].clip &&
                p.poses[0].clip.name == "SitSleepUp_Straight") : -1;
            if (turnPreset >= 0)
            {
                // Project each bone's right axis onto the bed. Unlike Euler yaw
                // this stays defined when the face points straight up.
                Receiver(center, right, HeadTurn, Vector3.back, Arm * DirectionSpan);
                MeasureTurn(chest, ChestTurn);
                MeasureTurn(hips, HipTurn);
            }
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

            void MeasureTurn(Transform bone, string parameter)
            {
                var axis = Child(probes, bone.name + " rotation");
                axis.rotation = bone.rotation;
                FollowRotation(axis, bone);
                var tag = Sender(axis, bone.InverseTransformDirection(avatar.right) * Arm);
                Receiver(probes, tag, parameter, Vector3.back, Arm * DirectionSpan);
            }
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

        static void FollowRotation(Transform target, Transform source)
        {
            var constraint = target.gameObject.AddComponent<VRCRotationConstraint>();
            constraint.Sources.Add(new VRCConstraintSource(source, 1));
            constraint.AffectsRotationX = constraint.AffectsRotationY = constraint.AffectsRotationZ = true;
            constraint.RebakeOffsetsWhenUnfrozen = false;
            constraint.GlobalWeight = 1;
            constraint.Locked = constraint.IsActive = true;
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
