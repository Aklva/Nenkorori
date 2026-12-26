using System.Collections.Generic;
using UnityEngine;
using VRC.SDKBase;

namespace Solris.SleepPose
{
    [DisallowMultipleComponent]
    [AddComponentMenu("Sleep Pose/Sleep Pose Settings")]
    public sealed class SleepPoseSettings : MonoBehaviour, IEditorOnly
    {
        public List<SleepPreset> presets = new();
        public int initialPreset;

        [Range(46, 75)] public float rollAngle = 50;
        [Min(0)] public float rollDelay = .25f;
        [Min(0)] public float blendTime = .5f;

        public bool autoCorrection = true;
        public Vector3 positionTolerance = new(.12f, .10f, .12f);
        public Vector3 angleTolerance = new(30, 40, 30);
        [Min(0)] public float correctionDelay = 10;
        [Min(.1f)] public float correctionHold = 30;
        [Min(.1f)] public float recoveryDelay = 1;
        [Min(0)] public float rollGrace = 3;
    }
}
