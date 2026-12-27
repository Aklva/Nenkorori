using System.Runtime.CompilerServices;
using UnityEngine;

[assembly: InternalsVisibleTo("Solris.Nenkorori.Tests")]

namespace Solris.Nenkorori
{
    internal static class SleepParameters
    {
        internal const string Prefix = "Nenkorori/";
        public const string Enabled = Prefix + "Enabled";
        public const string Preset = Prefix + "Preset";
        public const string SelectPreset = Prefix + "SelectPreset";
        public const string SelectDirection = Prefix + "SelectDirection";
        public const string FootLock = Prefix + "FootLock";
        public const string AutoRoll = Prefix + "AutoRoll";
        public const string AutoCorrect = Prefix + "AutoCorrect";
        public const string HandLock = Prefix + "HandLock";
        public const string Direction = Prefix + "Direction";
        public const string AnchorDirection = Prefix + "AnchorDirection";
        public const string Correcting = Prefix + "Correcting";
        public const string FreeHeight = Prefix + "FreeHeight";
        public const string Height = Prefix + "Height";
        public const string AnchorX = Prefix + "AnchorX";
        public const string AnchorZ = Prefix + "AnchorZ";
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
