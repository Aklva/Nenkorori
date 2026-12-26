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
        public bool breathing = true;
        public bool alignHead = true;

        [Range(46, 80)] public float rollAngle = 60;
        [Range(46, 80)] public float backAngle = 48;
        [Range(5, 75)] public float proneAngle = 15;
        [Range(25, 100)] public int turnConfirmationPercent = 50;
        [Min(0)] public float rollDelay = .05f;
        [Min(0)] public float blendTime = .22f;

        public bool autoCorrection = true;
        public Vector3 positionTolerance = new(.12f, .10f, .12f);
        public Vector3 angleTolerance = new(30, 40, 30);
        [Min(0)] public float correctionDelay = 10;
        [Min(.1f)] public float correctionHold = 30;
        [Min(.1f)] public float recoveryDelay = 1;
        [Min(0)] public float rollGrace = 3;
    }
}
