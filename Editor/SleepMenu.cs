using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using static Solris.SleepPose.SleepParameters;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

namespace Solris.SleepPose
{
    internal static class SleepMenu
    {
        internal static void Install(SleepPoseSettings settings, AnimatorController controller, bool useX)
        {
            var host = settings.gameObject;
            var parameters = host.AddComponent<ModularAvatarParameters>();
            void Define(string name, ParameterSyncType type, float initial = 0, int bits = 8,
                bool local = false, bool saved = false, bool unsigned = false)
            {
                var parameter = new ParameterConfig
                {
                    nameOrPrefix = name, syncType = type, defaultValue = initial,
                    hasExplicitDefaultValue = true, localOnly = local, saved = saved,
                    bitWidth = bits, representation = unsigned ? ParameterRepresentation.Unsigned : ParameterRepresentation.Default,
                    useCustomLerpDuration = type == ParameterSyncType.Float,
                    customLerpDuration = name switch
                    {
                        FreeHeight or HeadingX or HeadingZ => .05f,
                        AnchorX or AnchorZ => settings.blendTime,
                        _ => 0
                    }
                };
                parameters.parameters.Add(parameter);
                if (controller.parameters.All(p => p.name != name))
                    controller.AddParameter(new AnimatorControllerParameter
                    {
                        name = name, defaultBool = initial != 0, defaultInt = (int)initial, defaultFloat = initial,
                        type = type == ParameterSyncType.Bool ? AnimatorControllerParameterType.Bool :
                            type == ParameterSyncType.Int ? AnimatorControllerParameterType.Int : AnimatorControllerParameterType.Float
                    });
            }

            Define(Enabled, ParameterSyncType.Bool);
            Define(FootLock, ParameterSyncType.Bool);
            Define(HandLock, ParameterSyncType.Bool);
            Define(AutoRoll, ParameterSyncType.Bool, 1, local: true, saved: true);
            if (settings.autoCorrection)
            {
                Define(AutoCorrect, ParameterSyncType.Bool, 1, local: true, saved: true);
                Define(Correcting, ParameterSyncType.Bool);
            }
            Define(Direction, ParameterSyncType.Int, bits: 2);
            Define(SelectDirection, ParameterSyncType.Int, local: true);
            Define(SelectPreset, ParameterSyncType.Int, local: true);
            int width = Mathf.Max(2, Mathf.CeilToInt(Mathf.Log(settings.presets.Count, 2)));
            Define(Preset, ParameterSyncType.Int, settings.initialPreset, width);
            Define(FreeHeight, ParameterSyncType.Float, .35f, unsigned: true);
            Define(HeadingX, ParameterSyncType.Float);
            Define(HeadingZ, ParameterSyncType.Float, 1);
            Define(Height, ParameterSyncType.Float, .3f, unsigned: true);
            if (useX) Define(AnchorX, ParameterSyncType.Float);
            Define(AnchorZ, ParameterSyncType.Float, .5f);

            var installer = host.AddComponent<ModularAvatarMenuInstaller>();
            installer.menuToAppend = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            installer.menuToAppend.name = "SleepPose";
            var menu = AddSubmenu(installer.menuToAppend, "睡眠");
            Toggle(menu, "睡眠モード", Enabled);
            Toggle(menu, "脚固定", FootLock);
            Toggle(menu, "手固定", HandLock);
            Toggle(menu, "自動寝返り", AutoRoll);
            if (settings.autoCorrection) Toggle(menu, "自動姿勢矯正", AutoCorrect);
            var poses = AddSubmenu(menu, "プリセット");
            for (int i = 0; i < settings.presets.Count; ++i)
            {
                if (poses.controls.Count == 7 && i < settings.presets.Count - 1) poses = AddSubmenu(poses, "次へ");
                var preset = settings.presets[i];
                Button(poses, string.IsNullOrWhiteSpace(preset.displayName) ? preset.name : preset.displayName, SelectPreset, i + 1);
            }
            var directions = AddSubmenu(menu, "手動姿勢");
            Button(directions, "仰向け", SelectDirection, 1);
            Button(directions, "左向き", SelectDirection, 2);
            Button(directions, "うつ伏せ", SelectDirection, 3);
            Button(directions, "右向き", SelectDirection, 4);
        }

        static VRCExpressionsMenu AddSubmenu(VRCExpressionsMenu parent, string label)
        {
            var menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            menu.name = label;
            parent.controls.Add(new Control { name = label, type = Control.ControlType.SubMenu, subMenu = menu });
            return menu;
        }

        static void Toggle(VRCExpressionsMenu menu, string label, string parameter) =>
            menu.controls.Add(new Control
            {
                name = label, type = Control.ControlType.Toggle, parameter = new Control.Parameter { name = parameter },
                value = 1
            });

        static void Button(VRCExpressionsMenu menu, string label, string parameter, int value) =>
            menu.controls.Add(new Control
            {
                name = label, type = Control.ControlType.Button, parameter = new Control.Parameter { name = parameter },
                value = value
            });
    }
}
