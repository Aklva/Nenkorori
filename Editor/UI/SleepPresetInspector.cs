using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Choice = Solris.Nenkorori.NenkororiSetup.Choice;
using static Solris.Nenkorori.SleepMotion;

namespace Solris.Nenkorori
{
    [CustomEditor(typeof(SleepPreset))]
    internal sealed class SleepPresetInspector : Editor
    {
        readonly Dictionary<AnimationClip, (MessageType type, string message)> checks = new();
        internal NenkororiSettings Settings;
        GameObject Avatar => Settings ? Settings.GetComponentInParent<VRCAvatarDescriptor>(true)?.gameObject : null;
        List<Choice> choices;
        int direction;

        void OnEnable()
        {
            EditorApplication.projectChanged += checks.Clear;
            AnimationUtility.onCurveWasModified += Invalidate;
        }

        void OnDisable()
        {
            EditorApplication.projectChanged -= checks.Clear;
            AnimationUtility.onCurveWasModified -= Invalidate;
        }

        void Invalidate(AnimationClip clip, EditorCurveBinding binding, AnimationUtility.CurveModifiedType change) =>
            checks.Remove(clip);

        internal static void Distance(SerializedProperty property, string label)
        {
            EditorGUI.BeginChangeCheck();
            var cm = EditorGUILayout.Vector3Field(label, property.vector3Value * 100f);
            if (EditorGUI.EndChangeCheck()) property.vector3Value = cm / 100f;
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("displayName"), new GUIContent("メニュー表示名"));
            var slots = serializedObject.FindProperty("poses");
            if (slots.arraySize != 4)
            {
                EditorGUILayout.HelpBox("寝姿勢は4方向必要です。", MessageType.Error);
                return;
            }
            choices ??= NenkororiSetup.Catalog(Avatar);
            using (new EditorGUILayout.HorizontalScope())
            {
                for (var i = 0; i < 4; i++)
                {
                    var slot = slots.GetArrayElementAtIndex(i);
                    var clip = slot.FindPropertyRelative("clip").objectReferenceValue as AnimationClip;
                    var entry = choices.Find(c => c.Clip == clip);
                    var label = !clip ? "未設定" : entry?.Label ?? clip.name;
                    using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true)))
                    {
                        if (GUILayout.Toggle(direction == i, Directions[i], EditorStyles.miniButton))
                            direction = i;
                        var rect = GUILayoutUtility.GetRect(0, 62, GUILayout.ExpandWidth(true));
                        var thumb = entry?.Thumbnail ? entry.Thumbnail : clip ? AssetPreview.GetAssetPreview(clip) : null;
                        if (GUI.Button(rect, new GUIContent(thumb ? "" : "選択…", label)))
                        {
                            direction = i;
                            Choose(rect);
                        }
                        if (thumb) GUI.DrawTexture(rect, thumb, ScaleMode.ScaleToFit);
                        var line = GUILayoutUtility.GetRect(0, 18, GUILayout.ExpandWidth(true));
                        GUI.Label(line, new GUIContent(label, label), EditorStyles.centeredGreyMiniLabel);
                    }
                }
            }
            var pose = slots.GetArrayElementAtIndex(direction);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PropertyField(pose.FindPropertyRelative("clip"), GUIContent.none);
                if (GUILayout.Button("一覧から選択", GUILayout.Width(96)))
                    Choose(GUILayoutUtility.GetLastRect());
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PropertyField(pose.FindPropertyRelative("mirror"), new GUIContent("左右反転"));
                if (direction is 1 or 3 && GUILayout.Button(Directions[4 - direction] + "を反転コピー"))
                {
                    var opposite = slots.GetArrayElementAtIndex(4 - direction);
                    pose.FindPropertyRelative("clip").objectReferenceValue = opposite.FindPropertyRelative("clip").objectReferenceValue;
                    pose.FindPropertyRelative("mirror").boolValue = !opposite.FindPropertyRelative("mirror").boolValue;
                    pose.FindPropertyRelative("position").vector3Value =
                        Vector3.Scale(opposite.FindPropertyRelative("position").vector3Value, new Vector3(-1, 1, 1));
                    pose.FindPropertyRelative("rotation").vector3Value =
                        Vector3.Scale(opposite.FindPropertyRelative("rotation").vector3Value, new Vector3(1, -1, -1));
                }
            }
            Distance(pose.FindPropertyRelative("position"), "位置補正（cm）");
            EditorGUILayout.PropertyField(pose.FindPropertyRelative("rotation"), new GUIContent("回転補正（°）"));
            serializedObject.ApplyModifiedProperties();
            var preset = (SleepPreset)target;
            bool ready = true;
            for (int d = 0; d < preset.poses.Length; d++)
            {
                var clip = preset.poses[d].clip;
                if (!clip) { ready = false; continue; }
                if (!checks.TryGetValue(clip, out var check)) checks[clip] = check = CheckClip(clip);
                if (check.type == MessageType.Error) ready = false;
                if (check.message != null) EditorGUILayout.HelpBox($"{SlotName(preset, d)}　{check.message}", check.type);
            }
            if (!Avatar) return;
            using (new EditorGUI.DisabledScope(!ready))
                if (GUILayout.Button("寝返りをプレビュー", GUILayout.Height(26)))
                    NenkororiPreview.Open(Avatar, Settings, preset, direction);
        }

        void Choose(Rect rect)
        {
            serializedObject.ApplyModifiedProperties();
            choices = NenkororiSetup.Catalog(Avatar);
            PopupWindow.Show(rect, new Picker((SleepPreset)target, direction, choices));
        }

        sealed class Picker : PopupWindowContent
        {
            readonly SleepPreset preset;
            readonly int slot;
            readonly List<Choice> catalog;
            readonly string[] groups;
            Vector2 scroll;
            int group;
            string query = "";

            public Picker(SleepPreset preset, int slot, List<Choice> choices)
            {
                this.preset = preset;
                this.slot = slot;
                catalog = choices;
                groups = new[] { "すべて" }.Concat(catalog.Select(c => c.Group).Distinct()).ToArray();
            }

            public override Vector2 GetWindowSize() => new(410, 420);

            public override void OnGUI(Rect rect)
            {
                EditorGUILayout.LabelField(Directions[slot] + "のポーズを選択", EditorStyles.boldLabel);
                EditorGUI.BeginChangeCheck();
                query = EditorGUILayout.TextField(query, EditorStyles.toolbarSearchField);
                group = GUILayout.Toolbar(group, groups);
                if (EditorGUI.EndChangeCheck()) scroll = Vector2.zero;
                using var view = new EditorGUILayout.ScrollViewScope(scroll);
                scroll = view.scrollPosition;
                var count = 0;
                foreach (var entry in catalog)
                {
                    if (!entry.Clip || group > 0 && groups[group] != entry.Group ||
                        (entry.Label + " " + entry.Clip.name).IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    count++;
                    var row = GUILayoutUtility.GetRect(0, 52, GUILayout.ExpandWidth(true));
                    var thumb = entry.Thumbnail ? entry.Thumbnail : AssetPreview.GetAssetPreview(entry.Clip);
                    if (GUI.Button(row, GUIContent.none) && preset)
                    {
                        Undo.RecordObject(preset, "寝姿勢を選択");
                        preset.poses[slot].clip = entry.Clip;
                        EditorUtility.SetDirty(preset);
                        editorWindow.Close();
                        GUIUtility.ExitGUI();
                    }
                    if (thumb) GUI.DrawTexture(new Rect(row.x + 5, row.y + 2, 48, 48), thumb, ScaleMode.ScaleToFit);
                    GUI.Label(new Rect(row.x + 60, row.y + 7, row.width - 60, 20), entry.Label, EditorStyles.boldLabel);
                    GUI.Label(new Rect(row.x + 60, row.y + 26, row.width - 60, 20), entry.Group + "  /  " + entry.Clip.name, EditorStyles.miniLabel);
                }
                if (count == 0) EditorGUILayout.HelpBox("該当する寝姿勢がありません。", MessageType.Info);
                if (AssetPreview.IsLoadingAssetPreviews()) editorWindow.Repaint();
            }
        }
    }
}
