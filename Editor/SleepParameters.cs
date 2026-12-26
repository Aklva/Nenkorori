using System.Runtime.CompilerServices;
using UnityEngine;

[assembly: InternalsVisibleTo("Solris.SleepPose.Tests")]

namespace Solris.SleepPose
{
    internal static class SleepParameters
    {
        public const string Enabled = "SleepPose/Enabled";
        public const string Preset = "SleepPose/Preset";
        public const string SelectPreset = "SleepPose/SelectPreset";
        public const string SelectDirection = "SleepPose/SelectDirection";
        public const string FootLock = "SleepPose/FootLock";
        public const string AutoRoll = "SleepPose/AutoRoll";
        public const string AutoCorrect = "SleepPose/AutoCorrect";
        public const string HandLock = "SleepPose/HandLock";
        public const string Direction = "SleepPose/Direction";
        public const string Correcting = "SleepPose/Correcting";
        public const string FreeHeight = "SleepPose/FreeHeight";
        public const string HeadingX = "SleepPose/HeadingX";
        public const string HeadingZ = "SleepPose/HeadingZ";
        public const string Height = "SleepPose/Height";
        public const string AnchorX = "SleepPose/AnchorX";
        public const string AnchorZ = "SleepPose/AnchorZ";
        public const float MinHeight = -.5f;
        public const float MaxHeight = 1.5f;
    }

    // Poses are measured in avatar space, before any live tracking or height correction.
    internal struct PoseSample
    {
        public Vector3 head, hips, feet;
        public Quaternion headRotation;
    }
}
