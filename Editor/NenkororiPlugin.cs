using System;
using System.Collections.Generic;
using System.Linq;
using jp.unisakistudio.posingsystem;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

[assembly: ExportsPlugin(typeof(Solris.Nenkorori.NenkororiPlugin))]

namespace Solris.Nenkorori
{
    public sealed class NenkororiPlugin : Plugin<NenkororiPlugin>
    {
        const string PosingPlugin = "jp.unisakistudio.posingsystemeditor.posingsystemconverter";
        internal const string PackageId = "org.solris.nenkorori";
        public override string QualifiedName => PackageId;
        public override string DisplayName => "ねんころり";

        protected override void Configure()
        {
            // The posing system generates adjusted clips in Resolving and merges all
            // Tracking/Locomotion requests in Generating. Add our requests in between.
            InPhase(BuildPhase.Resolving).AfterPlugin(PosingPlugin)
                .Run("Build sleep controls", Build);
            InPhase(BuildPhase.Optimizing).AfterPlugin(PosingPlugin)
                .BeforePlugin("com.anatawa12.avatar-optimizer")
                .Run("Coordinate sleep and pose controls", FinalizeControllers);
        }

        internal sealed class BuildState
        {
            public bool installed;
            public bool hasPosingSystem;
            public bool usePosingBreathing;
            public int adjustedCount;
            public readonly List<string> warnings = new();
        }

        static void Build(BuildContext context)
        {
            var root = context.AvatarRootObject;
            var active = root.GetComponentsInChildren<NenkororiSettings>().Where(s => s.enabled).ToArray();
            if (active.Length == 0) return;
            if (active.Length > 1) throw new InvalidOperationException("「ねんころり」はアバターごとに1つだけ有効にしてください。");
            var settings = active[0];
            var animator = root.GetComponent<Animator>();
            Validate(settings, animator);
            ExcludeRbs(root);
            var systems = root.GetComponentsInChildren<PosingSystem>()
                .Where(s => s.isActiveAndEnabled && !s.CompareTag("EditorOnly")).ToArray();
            foreach (var system in systems) system.mergeTrackingControl = true;
            var adjusted = KawaiiIntegration.AdjustedClips(systems);
            var state = context.GetState<BuildState>();
            state.hasPosingSystem = systems.Length != 0;
            CheckClips(settings, adjusted, state.warnings);
            var samples = new PoseSample[settings.presets.Count, 4];
            var clips = new AnimationClip[settings.presets.Count, 4];
            var originalHeads = settings.alignHead && settings.autoCorrection
                ? new AnimationClip[settings.presets.Count, 4] : null;
            // Keep editor behaviours inactive while the sampling copy is created.
            var stage = new GameObject("Nenkorori calibration") { hideFlags = HideFlags.HideAndDontSave };
            stage.SetActive(false);
            float unit = 0;
            bool useX = false;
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
                    if (source.clip) state.adjustedCount++;
                    if (originalHeads != null)
                        originalHeads[i, d] = new AnimationClip { name = $"Nenkorori Original head {i}/{d}" };
                    var clip = clips[i, d] = SleepMotion.Bake(probe, slot, source.clip, source.side,
                        settings.alignHead ? SleepMotion.HeadTarget(d, neutralFace) : null, originalHeads?[i, d]);
                    var sample = samples[i, d] = SleepMotion.Measure(probe, clip);
                    if (unit == 0) unit = SleepMotion.Unit(probe, clip, sample);
                    for (int anchor = 0; anchor < 4; anchor++)
                        useX |= Mathf.Abs(SleepBody.Anchor(sample, anchor).x) > .001f;
                }

                var controller = new AnimatorController { name = "Nenkorori" };
                SleepBody.Build(controller, settings, clips, samples, unit, useX);
                SleepRoll.Build(controller, probe, clips, unit, settings.blendTime);
                if (settings.breathing)
                    state.usePosingBreathing = KawaiiIntegration.ConfigureBreathing(settings.transform, systems, state.warnings);
                // Position tolerances are specified in metres at the uploaded avatar scale.
                settings.positionTolerance /= animator.transform.lossyScale.y;
                SleepControls.Build(controller, animator, settings, samples, neutralFace, originalHeads);
                SleepMenu.Install(settings, controller, useX);
                var merge = settings.gameObject.AddComponent<ModularAvatarMergeAnimator>();
                merge.animator = controller;
                merge.layerType = VRCAvatarDescriptor.AnimLayerType.Base;
                merge.layerPriority = 10000;
                merge.pathMode = MergeAnimatorPathMode.Absolute;
                Debug.Log($"[ねんころり] {settings.presets.Count} プリセットを生成しました。可愛いポーズの補正済みクリップは {state.adjustedCount}/{clips.Length} 枠です。");
                state.installed = true;
                Object.DestroyImmediate(settings);
            }
            finally
            {
                foreach (var clip in clips) if (clip) Object.DestroyImmediate(clip);
                Object.DestroyImmediate(stage);
            }
        }

        internal static void Validate(NenkororiSettings settings, Animator animator)
        {
            if (!animator || !animator.isHuman || !animator.avatar.isValid)
                throw new InvalidOperationException("「ねんころり」には有効な Humanoid アバターが必要です。");
            if (settings.presets.Count is < 1 or > 255)
                throw new InvalidOperationException("[ねんころり] プリセットを1～255件登録してください。「標準を追加」で初期設定を作成できます。");
            if (settings.initialPreset < 0 || settings.initialPreset >= settings.presets.Count)
                throw new InvalidOperationException("[ねんころり] 初期プリセットを選択してください。");
            for (int i = 0; i < settings.presets.Count; i++)
            {
                var preset = settings.presets[i];
                if (!preset || preset.poses?.Length != 4)
                    throw new InvalidOperationException($"[ねんころり] {i + 1} 番目のプリセットに4方向の寝姿勢を設定してください。");
                for (int d = 0; d < 4; d++)
                    if (preset.poses[d] == null || !preset.poses[d].clip)
                        throw new InvalidOperationException($"[ねんころり] {SleepMotion.SlotName(preset, d)} のクリップが未設定です。");
            }
        }

        internal static void CheckClips(NenkororiSettings settings,
            Dictionary<AnimationClip, (AnimationClip clip, bool side)> adjusted, List<string> warnings)
        {
            var checks = new Dictionary<AnimationClip, (MessageType type, string message)>();
            foreach (var preset in settings.presets)
            for (int d = 0; d < 4; d++)
            {
                var original = preset.poses[d].clip;
                if (adjusted.TryGetValue(original, out var source) && !source.clip)
                    warnings.Add($"{SleepMotion.SlotName(preset, d)} の補正済みポーズが見つからないため「{original.name}」を使います。");
                var clip = source.clip ? source.clip : original;
                if (!checks.TryGetValue(clip, out var check)) checks[clip] = check = SleepMotion.CheckClip(clip);
                if (check.message == null) continue;
                var message = $"{SleepMotion.SlotName(preset, d)}　{check.message}";
                if (check.type == MessageType.Error) throw new InvalidOperationException("[ねんころり] " + message);
                warnings.Add(message);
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
                {
                    var path = AnimationUtility.CalculateTransformPath(host.transform, root.transform);
                    Debug.Log($"[ねんころり] RBS の「{path}」とその子をビルド用コピーから除外します。");
                    Object.DestroyImmediate(host.gameObject);
                }
            }
        }

        static void FinalizeControllers(BuildContext context)
        {
            var state = context.GetState<BuildState>();
            if (!state.installed) return;
            var root = context.AvatarRootObject;
            if (state.hasPosingSystem)
            {
                var controllers = root.GetComponent<VRCAvatarDescriptor>().baseAnimationLayers
                    .Select(l => l.animatorController).OfType<AnimatorController>()
                    .Where(c => context.IsTemporaryAsset(c)).Distinct().ToArray();
                KawaiiIntegration.ReleaseLocksDuringSleep(controllers, state.warnings);
                if (state.usePosingBreathing && !controllers.Any(KawaiiIntegration.UseSleepingBreath))
                    state.warnings.Add("呼吸の寝姿勢への切り替え先が見つかりません。既存の呼吸を維持します。");
            }
            if (state.warnings.Count == 0) return;
            var version = PackageInfo.FindForAssembly(typeof(PosingSystem).Assembly)?.version;
            Debug.LogWarning($"[ねんころり] {root.name}（ポーズシステム {version}）\n" +
                string.Join("\n", state.warnings.Distinct()), root);
        }
    }
}
