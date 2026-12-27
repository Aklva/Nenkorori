using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace Solris.Nenkorori
{
    internal sealed class NenkororiPreview : EditorWindow
    {
        GameObject source;
        NenkororiSettings settings;
        SleepPreset preset;
        PreviewRenderUtility preview;
        Animator animator;
        PlayableGraph graph;
        AnimationMixerPlayable mixer;
        readonly AnimationClip[] motions = new AnimationClip[4];
        readonly SleepRoll.Frame[] frames = new SleepRoll.Frame[4];
        float angle, yaw = 90, pitch = 24, zoom = 1, scale;
        int anchorDirection;
        bool playing, lockFeet, floor = true, markHead;
        string inputError;
        double time;

        internal static void Open(GameObject avatar, NenkororiSettings settings, SleepPreset preset, int direction)
        {
            var window = GetWindow<NenkororiPreview>("寝返りプレビュー");
            window.minSize = new Vector2(440, 350);
            window.source = avatar;
            window.settings = settings;
            window.preset = preset;
            window.anchorDirection = direction;
            window.angle = Mathf.DeltaAngle(0, -90f * direction);
            window.playing = false;
            window.Rebuild();
            window.Show();
        }

        void OnDisable()
        {
            if (graph.IsValid()) graph.Destroy();
            foreach (var clip in motions) if (clip) DestroyImmediate(clip);
            preview?.Cleanup();
            preview = null;
        }

        void Rebuild()
        {
            OnDisable();
            inputError = null;
            if (preset.poses?.Length != 4)
            {
                inputError = "寝姿勢は4方向必要です。";
                return;
            }
            for (int d = 0; d < 4; d++)
            {
                var check = SleepMotion.CheckClip(preset.poses[d]?.clip);
                if (check.type != MessageType.Error) continue;
                inputError = $"{SleepMotion.SlotName(preset, d)}　{check.message}";
                return;
            }
            try
            {
                preview = new PreviewRenderUtility();
                // Keep the copy inactive until all editor behaviours have been disabled.
                var stage = new GameObject("Nenkorori Preview") { hideFlags = HideFlags.HideAndDontSave };
                stage.SetActive(false);
                preview.AddSingleGO(stage);
                var clone = Instantiate(source, stage.transform, false);
                clone.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                animator = clone.GetComponent<Animator>();
                foreach (var behaviour in clone.GetComponentsInChildren<Behaviour>(true))
                    if (behaviour) behaviour.enabled = behaviour == animator;
                foreach (var renderer in clone.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    renderer.updateWhenOffscreen = true;
                animator.runtimeAnimatorController = null;
                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                clone.SetActive(true);
                stage.SetActive(true);
                scale = animator.humanScale;
                bool alignHead = settings && settings.alignHead;
                var neutralFace = alignHead ? SleepMotion.NeutralFace(animator) : Quaternion.identity;
                for (int i = 0; i < motions.Length; i++)
                    motions[i] = SleepMotion.Bake(animator, preset.poses[i],
                        headTarget: alignHead ? SleepMotion.HeadTarget(i, neutralFace) : null);
                if (lockFeet)
                {
                    var feet = SleepMotion.Measure(animator, motions[anchorDirection]).feet;
                    for (int i = 0; i < motions.Length; i++)
                        if (i != anchorDirection) SleepMotion.MatchFeet(animator, motions[i], feet);
                }
                graph = PlayableGraph.Create("Nenkorori Preview");
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                mixer = AnimationMixerPlayable.Create(graph, motions.Length);
                AnimationPlayableOutput.Create(graph, "Pose", animator).SetSourcePlayable(mixer);
                for (int i = 0; i < motions.Length; i++)
                {
                    var input = AnimationClipPlayable.Create(graph, motions[i]);
                    input.SetApplyFootIK(false);
                    graph.Connect(input, 0, mixer, i);
                }
                for (int i = 0; i < motions.Length; i++)
                {
                    mixer.SetInputWeight(i, 1);
                    graph.Evaluate(0);
                    frames[i] = new SleepRoll.Frame(animator);
                    mixer.SetInputWeight(i, 0);
                }
            }
            catch
            {
                OnDisable();
                throw;
            }
        }

        Vector3 Bone(HumanBodyBones bone) => animator.GetBoneTransform(bone).position;

        internal static float Weight(int direction, float degrees) =>
            Mathf.Clamp01(1f - Mathf.Abs(Mathf.DeltaAngle(-90f * direction, degrees)) / 90f);

        internal static int NearestDirection(float degrees) =>
            (4 - Mathf.RoundToInt(Mathf.DeltaAngle(0, degrees) / 90f)) % 4;

        void Update()
        {
            if (!playing || preview == null) return;
            angle = Mathf.DeltaAngle(0, angle + (float)(EditorApplication.timeSinceStartup - time) * 45f);
            time = EditorApplication.timeSinceStartup;
            Repaint();
        }

        void OnGUI()
        {
            if (inputError != null && source && preset)
            {
                EditorGUILayout.HelpBox(inputError, MessageType.Error);
                if (GUILayout.Button("編集を反映")) Rebuild();
                return;
            }
            if (!source || !preset || preview == null)
            {
                EditorGUILayout.HelpBox("睡眠プリセットを選び、インスペクターからプレビューを開いてください。", MessageType.Info);
                return;
            }
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                EditorGUILayout.LabelField(preset.displayName, EditorStyles.boldLabel);
                if (GUILayout.Button("編集を反映", EditorStyles.toolbarButton)) Rebuild();
            }
            if (preview == null) return;
            var rect = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            var e = Event.current;
            if (rect.Contains(e.mousePosition) && e.type == EventType.MouseDrag)
            {
                yaw += e.delta.x * .5f;
                pitch = Mathf.Clamp(pitch + e.delta.y * .5f, -75, 89);
                e.Use();
                Repaint();
            }
            if (rect.Contains(e.mousePosition) && e.type == EventType.ScrollWheel)
            {
                zoom = Mathf.Clamp(zoom + e.delta.y * .04f, .3f, 2f);
                e.Use();
                Repaint();
            }
            if (e.type == EventType.Repaint) DrawAvatar(rect);
            using (new EditorGUILayout.HorizontalScope())
                for (int i = -2; i <= 2; i++)
                    if (GUILayout.Button(SleepMotion.Directions[(4 - i) % 4]))
                    {
                        playing = false;
                        angle = i * 90;
                    }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(playing ? "停止" : "自動再生", GUILayout.Width(80)))
                {
                    time = EditorApplication.timeSinceStartup;
                    playing = !playing;
                }
                angle = EditorGUILayout.Slider(angle, -180, 180);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                lockFeet = GUILayout.Toggle(lockFeet, "脚固定");
                if (EditorGUI.EndChangeCheck())
                {
                    if (lockFeet) anchorDirection = NearestDirection(angle);
                    Rebuild();
                }
                floor = GUILayout.Toggle(floor, "床");
                markHead = GUILayout.Toggle(markHead, "頭の位置");
                GUILayout.FlexibleSpace();
                GUILayout.Label("ドラッグで回転・ホイールで拡大", EditorStyles.miniLabel);
            }
            EditorGUILayout.HelpBox("4方向のクリップを補間した表示です。ビルド時の衣装統合、体型補正、VRChatのIKは含みません。", MessageType.None);
        }

        void DrawAvatar(Rect rect)
        {
            var stage = animator.transform.parent;
            stage.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            var target = Vector3.zero;
            float height = 0;
            float other = 0;
            for (int i = 0; i < 4; i++)
            {
                float weight = Weight(i, angle);
                mixer.SetInputWeight(i, weight);
                target += weight * frames[i].Pivot(lockFeet);
                height += weight * frames[i].lowest;
                other += weight * frames[i].Pivot(!lockFeet).y;
            }
            graph.Evaluate(0);
            var pose = new SleepRoll.Frame(animator);
            var pitchCorrection = pose.SupportTilt(height - target.y, other - target.y, lockFeet);
            var shift = target - pitchCorrection * pose.Pivot(lockFeet);
            stage.SetPositionAndRotation(animator.transform.TransformVector(shift), pitchCorrection);
            var camera = preview.camera;
            var rotation = Quaternion.Euler(pitch, yaw, 0);
            camera.orthographic = true;
            camera.orthographicSize = scale * zoom * Mathf.Max(.85f, 1.3f * rect.height / rect.width);
            camera.transform.SetPositionAndRotation(new Vector3(0, .25f, .85f) * scale - rotation * Vector3.forward * 5 * scale, rotation);
            camera.nearClipPlane = .01f;
            camera.farClipPlane = 10 * scale;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.14f, .15f, .17f);
            preview.ambientColor = Color.gray;
            preview.lights[0].intensity = 1f;
            preview.lights[0].transform.rotation = rotation;
            preview.BeginPreview(rect, GUIStyle.none);
            try { preview.Render(); }
            finally { preview.EndAndDrawPreview(rect); }

            Vector2 Project(Vector3 point)
            {
                var p = camera.WorldToViewportPoint(point);
                return new Vector2(p.x * rect.width, (1 - p.y) * rect.height);
            }
            GUI.BeginGroup(rect);
            using (new Handles.DrawingScope(new Color(1f, 1f, 1f, .15f)))
                if (floor)
                    for (var i = -5; i <= 5; i++)
                    {
                        float x = i * .2f;
                        Handles.DrawLine(Project(new Vector3(x, 0, 0) * scale), Project(new Vector3(x, 0, 2) * scale));
                        Handles.DrawLine(Project(new Vector3(-1, 0, 1 + x) * scale), Project(new Vector3(1, 0, 1 + x) * scale));
                    }
            if (markHead)
                using (new Handles.DrawingScope(Color.cyan))
                    Handles.DrawWireDisc(Project(Bone(HumanBodyBones.Head)), Vector3.forward, 9);
            GUI.EndGroup();
        }
    }
}
