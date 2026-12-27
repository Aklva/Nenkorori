using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace Solris.Nenkorori
{
    [CustomEditor(typeof(NenkororiSettings))]
    internal sealed class NenkororiInspector : Editor
    {
        ReorderableList list;
        SerializedProperty presets, initial;
        Editor presetInspector;
        bool showRoll = true, showCorrection = true;
        NenkororiSettings Settings => (NenkororiSettings)target;

        void OnEnable()
        {
            presets = serializedObject.FindProperty("presets");
            initial = serializedObject.FindProperty("initialPreset");
            list = new ReorderableList(serializedObject, presets, true, true, true, true)
            {
                index = initial.intValue,
                elementHeight = EditorGUIUtility.singleLineHeight + 6,
                drawHeaderCallback = r => EditorGUI.LabelField(r, "睡眠プリセット   （ドラッグで並べ替え）"),
                drawElementCallback = (r, i, _, _) =>
                {
                    r.y += 3;
                    r.height = EditorGUIUtility.singleLineHeight;
                    EditorGUI.PropertyField(r, presets.GetArrayElementAtIndex(i), GUIContent.none);
                },
                onAddCallback = _ => Add(null),
                onRemoveCallback = l =>
                {
                    var index = l.index;
                    presets.GetArrayElementAtIndex(index).objectReferenceValue = null;
                    presets.DeleteArrayElementAtIndex(index);
                    if (index < initial.intValue) initial.intValue--;
                    initial.intValue = Mathf.Min(initial.intValue, Mathf.Max(0, presets.arraySize - 1));
                    l.index = Mathf.Min(index, presets.arraySize - 1);
                },
                onReorderCallbackWithDetails = (_, from, to) =>
                    initial.intValue = MovedIndex(initial.intValue, from, to)
            };
        }

        internal static int MovedIndex(int index, int from, int to)
        {
            if (index == from) return to;
            if (from < index && index <= to) return index - 1;
            if (to <= index && index < from) return index + 1;
            return index;
        }

        void OnDisable()
        {
            if (presetInspector) DestroyImmediate(presetInspector);
        }

        void Add(SleepPreset preset)
        {
            var index = presets.arraySize++;
            presets.GetArrayElementAtIndex(index).objectReferenceValue = preset;
            list.index = index;
        }

        void SaveNew(SleepPreset source)
        {
            var name = source ? source.name + " のコピー" : "新しい睡眠プリセット";
            var path = EditorUtility.SaveFilePanelInProject("睡眠プリセットを保存", name, "asset", "");
            if (string.IsNullOrEmpty(path)) return;
            // Shared assets can also be referenced by other outfits.
            if (File.Exists(path))
            {
                EditorUtility.DisplayDialog("睡眠プリセット", "既存のアセットを上書きできません。別の名前を指定してください。", "OK");
                return;
            }
            var preset = source ? Instantiate(source) : CreateInstance<SleepPreset>();
            preset.displayName = Path.GetFileNameWithoutExtension(path);
            AssetDatabase.CreateAsset(preset, path);
            Add(preset);
        }

        public override void OnInspectorGUI()
        {
            var avatar = Settings.GetComponentInParent<VRCAvatarDescriptor>(true);
            if (!avatar)
                EditorGUILayout.HelpBox("アバターの直下に置き、標準プリセットを追加してください。", MessageType.Info);
            serializedObject.Update();
            list.DoLayoutList();
            var selected = list.index >= 0 && list.index < presets.arraySize
                ? presets.GetArrayElementAtIndex(list.index).objectReferenceValue as SleepPreset : null;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("新規作成")) SaveNew(null);
                using (new EditorGUI.DisabledScope(!selected))
                    if (GUILayout.Button("複製")) SaveNew(selected);
                if (GUILayout.Button("標準を追加"))
                {
                    serializedObject.ApplyModifiedProperties();
                    NenkororiSetup.AddDefaults(Settings, NenkororiSetup.Catalog(avatar ? avatar.gameObject : null));
                    serializedObject.Update();
                    if (list.index < 0) list.index = initial.intValue;
                }
            }
            serializedObject.ApplyModifiedProperties();
            if (Settings.presets.Count > 0)
            {
                var names = Settings.presets.Select(p => !p ? "未設定" :
                    string.IsNullOrWhiteSpace(p.displayName) ? p.name : p.displayName).ToArray();
                initial.intValue = EditorGUILayout.Popup("初期プリセット", initial.intValue, names);
                if (Settings.presets.Any(p => !p || p.poses?.Length != 4 || p.poses.Any(s => s == null || !s.clip)))
                    EditorGUILayout.HelpBox("未設定のプリセットまたはポーズがあります。ビルド前に4方向を設定してください。", MessageType.Warning);
            }
            if (selected)
            {
                EditorGUILayout.Space();
                CreateCachedEditor(selected, typeof(SleepPresetInspector), ref presetInspector);
                ((SleepPresetInspector)presetInspector).Settings = Settings;
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    EditorGUILayout.LabelField("共有アセットの編集", EditorStyles.boldLabel);
                    presetInspector.OnInspectorGUI();
                }
            }

            var alignHead = serializedObject.FindProperty("alignHead");
            alignHead.boolValue = EditorGUILayout.ToggleLeft("首の向きの違いによる姿勢崩れを抑制", alignHead.boolValue);
            if (alignHead.boolValue)
                EditorGUILayout.HelpBox("頭の追跡中は寝姿勢に合わせて首と頭の向きを補正します。自動姿勢矯正で頭を固定する間は元のポーズの向きに戻します。", MessageType.Info);

            Field("breathing", "睡眠中の呼吸");
            if (serializedObject.FindProperty("breathing").boolValue)
                EditorGUILayout.HelpBox("可愛いポーズの呼吸が有効なら寝姿勢の設定とスイッチを使います。無効なら睡眠中だけ「弱」を流します。", MessageType.Info);

            showRoll = EditorGUILayout.BeginFoldoutHeaderGroup(showRoll, "自動寝返り");
            if (showRoll)
            {
                Field("rollAngle", "横向き・耳の傾き（°）");
                Field("backAngle", "仰向け・顔の上向き（°）");
                Field("proneAngle", "うつ伏せ・顔の下向き（°）");
                Field("turnConfirmationPercent", "旋回後に必要な傾き（%）");
                int percent = serializedObject.FindProperty("turnConfirmationPercent").intValue;
                float Angle(string name) => SleepControls.ConfirmationAngle(serializedObject.FindProperty(name).floatValue, percent);
                EditorGUILayout.HelpBox(
                    $"脚固定オフで旋回したときの目安\n横向き {Angle("rollAngle"):0.##}°　仰向け {Angle("backAngle"):0.##}°　うつ伏せ {Angle("proneAngle"):0.##}°\n" +
                    "旋回後も姿勢が変わりにくい場合は割合を下げます。開始時と脚固定中は上の3つの角度をそのまま使います。",
                    MessageType.Info);
                Field("rollDelay", "確定までの時間（秒）");
                Field("blendTime", "遷移時間（秒）");
            }
            EditorGUILayout.EndFoldoutHeaderGroup();
            showCorrection = EditorGUILayout.BeginFoldoutHeaderGroup(showCorrection, "自動姿勢矯正  ・  脚固定中のみ");
            if (showCorrection)
            {
                Field("autoCorrection", "有効");
                using (new EditorGUI.DisabledScope(!serializedObject.FindProperty("autoCorrection").boolValue))
                {
                    SleepPresetInspector.Distance(serializedObject.FindProperty("positionTolerance"), "位置の許容範囲（±cm）");
                    Clamp("positionTolerance", .001f, 1f);
                    Field("angleTolerance", "角度の許容範囲（±°）");
                    Clamp("angleTolerance", .1f, 89.9f);
                    EditorGUILayout.LabelField("X  ピッチ       Y  ヨー       Z  ロール", EditorStyles.miniLabel);
                    Field("correctionDelay", "逸脱許容時間（秒）");
                    Field("correctionHold", "矯正保持時間（秒）");
                    Field("recoveryDelay", "追跡復帰の猶予（秒）");
                    Field("rollGrace", "寝返り後の猶予（秒）");
                }
            }
            EditorGUILayout.EndFoldoutHeaderGroup();
            serializedObject.ApplyModifiedProperties();
        }

        void Field(string path, string label) =>
            EditorGUILayout.PropertyField(serializedObject.FindProperty(path), new GUIContent(label));

        void Clamp(string path, float min, float max)
        {
            var p = serializedObject.FindProperty(path);
            var value = p.vector3Value;
            var corrected = Vector3.Max(Vector3.one * min, Vector3.Min(Vector3.one * max, value));
            if (!value.Equals(corrected)) p.vector3Value = corrected;
        }
    }
}
