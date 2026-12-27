using System;
using UnityEngine;

namespace Solris.Nenkorori
{
    [Serializable]
    public sealed class PoseSlot
    {
        public AnimationClip clip;
        public bool mirror;
        public Vector3 position;
        public Vector3 rotation;
    }

    [CreateAssetMenu(menuName = "ねんころり/睡眠プリセット", fileName = "SleepPreset")]
    public sealed class SleepPreset : ScriptableObject
    {
        public string displayName;
        // Circular order, also used by the two-bit direction parameter.
        public PoseSlot[] poses = { new(), new(), new(), new() };
    }
}
