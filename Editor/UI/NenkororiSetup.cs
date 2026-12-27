using System.Collections.Generic;
using System.Linq;
using jp.unisakistudio.posingsystem;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace Solris.Nenkorori
{
    internal static class NenkororiSetup
    {
        const string Menu = "GameObject/ねんころり/睡眠ポーズを追加";
        internal const string PrefabPath = "Packages/" + NenkororiPlugin.PackageId + "/Runtime/ねんころり.prefab";
        const string Folder = "Assets/Nenkorori/Presets";

        [MenuItem(Menu, true)]
        static bool CanInstall() => SelectedAvatar() != null;

        static VRCAvatarDescriptor SelectedAvatar()
        {
            var selection = Selection.activeGameObject;
            return selection && !EditorUtility.IsPersistent(selection)
                ? selection.GetComponentInParent<VRCAvatarDescriptor>(true) : null;
        }

        [MenuItem(Menu, false, 49)]
        static void Setup()
        {
            var avatar = SelectedAvatar();
            if (avatar) Selection.activeGameObject = Install(avatar.gameObject).gameObject;
        }

        internal static NenkororiSettings Install(GameObject avatar)
        {
            var existing = avatar.GetComponentInChildren<NenkororiSettings>(true);
            if (existing) return existing;
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            var go = (GameObject)PrefabUtility.InstantiatePrefab(asset, avatar.transform);
            Undo.RegisterCreatedObjectUndo(go, "睡眠ポーズを追加");
            var settings = go.GetComponent<NenkororiSettings>();
            AddDefaults(settings, Catalog(avatar));
            return settings;
        }

        internal static List<Choice> Catalog(GameObject avatar)
        {
            const string kawaii = "Packages/jp.unisakistudio.kawaiiposing/可愛いポーズ.prefab";
            var source = avatar ? avatar.GetComponentInChildren<PosingSystem>(true) : null;
            if (!source)
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(kawaii);
                if (asset) source = asset.GetComponentInChildren<PosingSystem>(true);
            }
            var choices = new List<Choice>();
            if (!source) return choices;
            foreach (var group in source.defines.Where(g => g.locomotionTypeValue is 32 or 33))
            foreach (var item in group.animations)
            {
                if (item.animationClip is AnimationClip clip && clip)
                    choices.Add(new Choice(clip, item.displayName, group.menuName, item.previewImage ? item.previewImage : item.icon,
                        item.rolloverSideAnimation));
                if (item.rolloverSideAnimation)
                    choices.Add(new Choice(item.rolloverSideAnimation, item.displayName + "の横向き", "寝返り用", null));
            }
            return choices;
        }

        internal sealed class Choice
        {
            public readonly AnimationClip Clip, Side;
            public readonly string Label, Group;
            public readonly Texture2D Thumbnail;

            public Choice(AnimationClip clip, string label, string group, Texture2D thumbnail, AnimationClip side = null)
            {
                Clip = clip;
                Side = side;
                Label = label;
                Group = group;
                Thumbnail = thumbnail;
            }
        }

        // Clip names are stable across the localized and user-renamed pose menus.
        internal static IEnumerable<SleepPreset> Defaults(List<Choice> choices)
        {
            var bundled = Catalog(null);
            Choice Default(string name) => bundled.Find(c => c.Clip.name == name);
            Choice Find(string name) => choices.Find(c => c.Clip.name == name) ?? Default(name);
            SleepPreset Make(string name, string back, string prone, string left = null, string right = null)
            {
                var preset = ScriptableObject.CreateInstance<SleepPreset>();
                preset.displayName = name;
                var centerName = "SitSleepUp_" + back;
                var center = Find(centerName);
                var side = center?.Side;
                if (!side && left == null) side = Default(centerName)?.Side;
                preset.poses[0].clip = center?.Clip;
                preset.poses[1].clip = left == null ? side : Find(left)?.Clip;
                preset.poses[2].clip = Find("SitSleepDown_" + prone)?.Clip;
                preset.poses[3].clip = right == null ? side : Find(right)?.Clip;
                preset.poses[3].mirror = right == null;
                return preset;
            }
            // Some prone clips rest the cheek on the ground. Keep their head
            // tilt out of the side-roll sector when tracking resumes.
            yield return Make("標準", "Straight", "Gudari3");
            yield return Make("リラックス", "Sleep", "Ikidaore");
            yield return Make("丸まり", "Hizatate", "Uzukumari");
            yield return Make("抱きつき", "Dakishime", "Huse", "SitSleepUp_NekoLeft", "SitSleepUp_NekoRight");
        }

        // Previously, turning off rollover could leave both side slots empty
        // in the shared default asset. Keep existing clips and adjustments.
        internal static void RestoreMissingClips(SleepPreset saved, SleepPreset preset)
        {
            for (int d = 0; d < preset.poses.Length; d++)
            {
                if (saved.poses[d].clip || !preset.poses[d].clip) continue;
                Undo.RecordObject(saved, "標準プリセットの未設定ポーズを補完");
                saved.poses[d].clip = preset.poses[d].clip;
                EditorUtility.SetDirty(saved);
            }
        }

        internal static void AddDefaults(NenkororiSettings settings, List<Choice> choices)
        {
            if (!AssetDatabase.IsValidFolder("Assets/Nenkorori")) AssetDatabase.CreateFolder("Assets", "Nenkorori");
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/Nenkorori", "Presets");
            Undo.RecordObject(settings, "標準プリセットを設定");
            foreach (var preset in Defaults(choices))
            {
                var path = $"{Folder}/{preset.displayName}.asset";
                var saved = AssetDatabase.LoadAssetAtPath<SleepPreset>(path);
                if (saved)
                {
                    RestoreMissingClips(saved, preset);
                    Object.DestroyImmediate(preset);
                }
                else
                {
                    AssetDatabase.CreateAsset(preset, AssetDatabase.GenerateUniqueAssetPath(path));
                    saved = preset;
                }
                if (!settings.presets.Contains(saved)) settings.presets.Add(saved);
            }
            PrefabUtility.RecordPrefabInstancePropertyModifications(settings);
        }
    }
}
