using System;
using System.Linq;
using jp.unisakistudio.posingsystem;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

[assembly: ExportsPlugin(typeof(Solris.SleepPose.SleepPosePlugin))]

namespace Solris.SleepPose
{
    public sealed class SleepPosePlugin : Plugin<SleepPosePlugin>
    {
        const string PosingPlugin = "jp.unisakistudio.posingsystemeditor.posingsystemconverter";
        internal const string PackageId = "org.solris.sleep-pose";
        public override string QualifiedName => PackageId;
        public override string DisplayName => "Sleep Pose";

        protected override void Configure()
        {
            // The posing system generates adjusted clips in Resolving and merges all
            // Tracking/Locomotion requests in Generating. Add our requests in between.
            InPhase(BuildPhase.Resolving).AfterPlugin(PosingPlugin)
                .Run("Build sleep controls", Build);
            // Move the hips only after outfit armatures have merged. Let NDMF
            // remap animation paths for the entire skeleton on the build copy.
            InPhase(BuildPhase.Transforming).AfterPlugin("nadena.dev.modular-avatar.late-transform-stages")
                .WithRequiredExtension(typeof(AnimatorServicesContext), sequence =>
                    sequence.Run("Preserve the tracked head during turns", context =>
                    {
                        var targets = context.GetState<BuildState>().backTargets;
                        if (!targets) return;
                        var rig = context.AvatarRootObject.GetComponent<Animator>();
                        SleepSensors.InstallBackConstraints(rig, targets);
                        context.AssetSaver.SaveAsset(rig.avatar);
                    }));
            InPhase(BuildPhase.Optimizing).AfterPlugin(PosingPlugin)
                .BeforePlugin("com.anatawa12.avatar-optimizer")
                .Run("Coordinate sleep and pose controls", FinalizeControllers);
        }

        sealed class BuildState
        {
            public Transform backTargets;
            public bool usePosingBreathing;
        }

        static void Build(BuildContext context)
        {
            var root = context.AvatarRootObject;
            var active = root.GetComponentsInChildren<SleepPoseSettings>().Where(s => s.enabled).ToArray();
            if (active.Length == 0) return;
            if (active.Length > 1) throw new InvalidOperationException("Sleep Pose はアバターごとに1つだけ有効にしてください。");
            var settings = active[0];
            var animator = root.GetComponent<Animator>();
            Validate(settings, animator);
            ExcludeRbs(root);
            var systems = root.GetComponentsInChildren<PosingSystem>();
            foreach (var system in systems) system.mergeTrackingControl = true;
            var adjusted = KawaiiIntegration.AdjustedClips(systems);
            var samples = new PoseSample[settings.presets.Count, 4];
            var clips = new AnimationClip[settings.presets.Count, 4];
            var backReferences = new AnimationClip[settings.presets.Count];
            var originalHeads = settings.alignHead && settings.autoCorrection
                ? new AnimationClip[settings.presets.Count, 4] : null;
            // Keep editor behaviours inactive while the sampling copy is created.
            var stage = new GameObject("Sleep Pose calibration") { hideFlags = HideFlags.HideAndDontSave };
            stage.SetActive(false);
            float unit = 0;
            bool useX = false;
            int adjustedCount = 0;
            try
            {
                var copy = Object.Instantiate(root, stage.transform, false);
                var probe = copy.GetComponent<Animator>();
                copy.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                foreach (var behaviour in copy.GetComponentsInChildren<Behaviour>(true))
                    if (behaviour != null) behaviour.enabled = behaviour == probe;
                probe.runtimeAnimatorController = null;
                copy.SetActive(true);
                stage.SetActive(true);
                var neutralFace = SleepMotion.NeutralFace(probe);
                for (int i = 0; i < settings.presets.Count; ++i)
                for (int d = 0; d < 4; ++d)
                {
                    var slot = settings.presets[i].poses[d];
                    adjusted.TryGetValue(slot.clip, out var source);
                    if (source.clip) adjustedCount++;
                    if (originalHeads != null)
                        originalHeads[i, d] = new AnimationClip { name = $"SleepPose Original head {i}/{d}" };
                    var clip = clips[i, d] = SleepMotion.Bake(probe, slot, source.clip, source.side,
                        settings.alignHead ? SleepMotion.HeadTarget(d, neutralFace) : null, originalHeads?[i, d]);
                    var sample = samples[i, d] = SleepMotion.Measure(probe, clip);
                    if (d == 0) backReferences[i] = SleepSensors.BackReference(probe, i);
                    if (unit == 0) unit = SleepMotion.Unit(probe, clip, sample);
                    useX |= Mathf.Abs(sample.feet.x) > .001f;
                }

                var controller = new AnimatorController { name = "SleepPose" };
                SleepBody.Build(controller, settings, clips, samples, unit, useX);
                SleepRoll.Build(controller, probe, clips, unit, settings.blendTime);
                var state = context.GetState<BuildState>();
                if (settings.breathing)
                    state.usePosingBreathing = KawaiiIntegration.ConfigureBreathing(settings.transform, systems);
                // Position tolerances are specified in metres at the uploaded avatar scale.
                settings.positionTolerance /= animator.transform.lossyScale.y;
                state.backTargets = SleepControls.Build(controller, animator, settings, samples, neutralFace, originalHeads, backReferences);
                SleepMenu.Install(settings, controller, useX);
                var merge = settings.gameObject.AddComponent<ModularAvatarMergeAnimator>();
                merge.animator = controller;
                merge.layerType = VRCAvatarDescriptor.AnimLayerType.Base;
                merge.layerPriority = 10000;
                merge.pathMode = MergeAnimatorPathMode.Absolute;
                Debug.Log($"[Sleep Pose] {settings.presets.Count} プリセットを生成しました。可愛いポーズの補正済みクリップは {adjustedCount}/{clips.Length} 枠です。");
                Object.DestroyImmediate(settings);
            }
            finally
            {
                foreach (var clip in clips) if (clip) Object.DestroyImmediate(clip);
                Object.DestroyImmediate(stage);
            }
        }

        internal static void Validate(SleepPoseSettings settings, Animator animator)
        {
            if (!animator || !animator.isHuman || !animator.avatar.isValid)
                throw new InvalidOperationException("Sleep Pose には有効な Humanoid アバターが必要です。");
            if (settings.presets.Count is < 1 or > 255)
                throw new InvalidOperationException("Sleep Pose: プリセットを1～255件登録してください。「標準を追加」で初期設定を作成できます。");
            if (settings.initialPreset < 0 || settings.initialPreset >= settings.presets.Count)
                throw new InvalidOperationException("Sleep Pose: 初期プリセットを選択してください。");
            for (int i = 0; i < settings.presets.Count; i++)
            {
                var preset = settings.presets[i];
                if (!preset || preset.poses?.Length != 4 || preset.poses.Any(p => p == null || !p.clip))
                    throw new InvalidOperationException($"Sleep Pose: {i + 1} 番目のプリセットに4方向の寝姿勢を設定してください。");
            }
        }

        // Only the avatar's build copy is modified. Identify RBS by its own MA parameters
        // and controller, so renaming or localizing the prefab is harmless.
        internal static void ExcludeRbs(GameObject root)
        {
            foreach (var host in root.GetComponentsInChildren<ModularAvatarParameters>(true))
            {
                if (!host || host.gameObject == root ||
                    !host.parameters.Any(p => p.nameOrPrefix == "rbs_enable_suimin") ||
                    !host.parameters.Any(p => p.nameOrPrefix == "rbs_foot_anchor")) continue;
                if (host.GetComponentsInChildren<ModularAvatarMergeAnimator>(true).Any(m =>
                        m.animator is AnimatorController c && c.parameters.Any(p => p.name == "rbs_foot_anchor")))
                    Object.DestroyImmediate(host.gameObject);
            }
        }

        static void FinalizeControllers(BuildContext context)
        {
            var state = context.GetState<BuildState>();
            if (!state.backTargets) return;
            var descriptor = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
            foreach (var layer in descriptor.baseAnimationLayers)
            {
                if (!(layer.animatorController is AnimatorController controller) || !context.IsTemporaryAsset(controller)) continue;
                KawaiiIntegration.ReleaseLocksDuringSleep(controller);
                if (state.usePosingBreathing) KawaiiIntegration.UseSleepingBreath(controller);
            }
        }
    }
}
