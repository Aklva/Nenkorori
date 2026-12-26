using System;
using UnityEngine;

namespace Solris.SleepPose
{
    [Serializable]
    public sealed class SleepPoseSlot
    {
        public AnimationClip clip;
        public bool mirror;
        public Vector3 position;
        public Vector3 rotation;
    }

    [CreateAssetMenu(menuName = "Sleep Pose/睡眠プリセット", fileName = "SleepPreset")]
    public sealed class SleepPreset : ScriptableObject
    {
        public string displayName;
        // Circular order, also used by the two-bit direction parameter.
        public SleepPoseSlot[] poses = { new(), new(), new(), new() };
    }
}
