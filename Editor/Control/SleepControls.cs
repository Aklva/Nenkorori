using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using static Solris.SleepPose.SleepParameters;
using static UnityEditor.Animations.AnimatorConditionMode;
using Change = VRC.SDKBase.VRC_AvatarParameterDriver.ChangeType;
using Parameter = VRC.SDKBase.VRC_AvatarParameterDriver.Parameter;
using Tracking = VRC.SDKBase.VRC_AnimatorTrackingControl.TrackingType;

namespace Solris.SleepPose
{
    internal static class SleepControls
    {
        internal const string LiveHeight = "SleepPose/LiveHeight";
        const string Local = "IsLocal", NewPose = "SleepPose/NewPose", Rolling = "SleepPose/Rolling";
        const float Valid = .001f;

        internal static void Build(AnimatorController controller, Animator avatar, SleepPoseSettings settings,
            PoseSample[,] samples)
        {
            var sensors = new SleepSensors(avatar.transform, avatar.GetBoneTransform(HumanBodyBones.Head),
                avatar.GetBoneTransform(HumanBodyBones.Hips), settings);
            Build(controller, sensors, settings, samples);
        }

        internal static void Build(AnimatorController controller, SleepSensors sensors, SleepPoseSettings settings,
            PoseSample[,] samples)
        {
            var fx = new AnimatorController { name = "SleepPose Sensors" };
            var merge = sensors.root.gameObject.AddComponent<ModularAvatarMergeAnimator>();
            merge.animator = fx;
            merge.layerType = VRCAvatarDescriptor.AnimLayerType.FX;
            merge.pathMode = MergeAnimatorPathMode.Relative;

            foreach (var c in new[] { controller, fx })
            {
                foreach (string name in new[] { Enabled, FootLock, HandLock, AutoRoll, AutoCorrect, Correcting })
                    c.AddParameter(new AnimatorControllerParameter
                    {
                        name = name, type = AnimatorControllerParameterType.Bool,
                        defaultBool = name == AutoRoll || name == AutoCorrect && settings.autoCorrection
                    });
                c.AddParameter(new AnimatorControllerParameter
                    { name = Preset, type = AnimatorControllerParameterType.Int, defaultInt = settings.initialPreset });
                c.AddParameter(Direction, AnimatorControllerParameterType.Int);
                c.AddParameter(AnchorDirection, AnimatorControllerParameterType.Int);
                foreach (string name in new[] { FreeHeight, Height, AnchorX, AnchorZ })
                    c.AddParameter(new AnimatorControllerParameter
                    {
                        name = name, type = AnimatorControllerParameterType.Float,
                        defaultFloat = name == FreeHeight ? .35f : name == Height ? .3f : name == AnchorZ ? .5f : 0
                    });
            }
            fx.AddParameter(Local, AnimatorControllerParameterType.Bool);
            fx.AddParameter(NewPose, AnimatorControllerParameterType.Bool);
            fx.AddParameter(Rolling, AnimatorControllerParameterType.Bool);
            foreach (var sensor in sensors.root.GetComponentsInChildren<VRC.SDK3.Dynamics.Contact.Components.VRCContactReceiver>())
                fx.AddParameter(sensor.parameter, AnimatorControllerParameterType.Float);
            Selection(fx, SelectPreset, settings.presets.Count);
            Selection(fx, SelectDirection, 4);
            LockDirection(fx);
            References(fx, sensors, samples, settings.autoCorrection);
            Heights(fx, samples, settings);
            AnchorPosition(fx, samples);
            Turn(fx, settings);
            if (settings.autoCorrection) Correction(fx, settings);
            TrackingLayers(controller, settings.autoCorrection);
        }

        static AnimatorStateMachine Layer(AnimatorController controller, string name)
        {
            var machine = new AnimatorStateMachine { name = "SleepPose " + name };
            controller.AddLayer(new AnimatorControllerLayer
                { name = machine.name, defaultWeight = 1, stateMachine = machine });
            return machine;
        }

        static AnimatorStateTransition When(AnimatorStateTransition t, params AnimatorCondition[] conditions)
        {
            t.duration = 0;
            t.hasExitTime = false;
            t.canTransitionToSelf = false;
            t.conditions = conditions;
            return t;
        }

        static AnimatorCondition Check(string key, AnimatorConditionMode mode, float threshold = 0) =>
            new() { parameter = key, mode = mode, threshold = threshold };

        static AnimatorStateTransition Go(AnimatorState from, AnimatorState to, params AnimatorCondition[] conditions) =>
            When(from.AddTransition(to), conditions);

        // Give timed states a real motion. Empty states have no reliable clock.
        static void After(AnimatorController controller, AnimatorState from, AnimatorState to, float seconds)
        {
            var transition = Go(from, to);
            transition.hasExitTime = true;
            transition.exitTime = 1;
            var clock = "SleepPose/Clock/" + from.name;
            controller.AddParameter(clock, AnimatorControllerParameterType.Float);
            var clip = new AnimationClip { name = from.name };
            clip.SetCurve("", typeof(Animator), clock, AnimationCurve.Linear(0, 0, 1, 1));
            from.motion = clip;
            from.speed = 1f / Mathf.Max(.01f, seconds);
        }

        static Parameter Set(string key, float value) => new() { name = key, type = Change.Set, value = value };

        static void Drive(AnimatorState state, params Parameter[] parameters)
        {
            var driver = state.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            driver.parameters.AddRange(parameters);
        }

        // Menu buttons reset to zero on release. Only the chosen value is synchronized.
        // A manual direction must also stop automatic turns until the user re-enables them.
        static void Selection(AnimatorController fx, string key, int count)
        {
            fx.AddParameter(key, AnimatorControllerParameterType.Int);
            var machine = Layer(fx, key == SelectPreset ? "Select preset" : "Select direction");
            var idle = machine.AddState("Idle");
            for (int index = 0; index < count; index++)
            {
                var choose = machine.AddState("Select " + index);
                Go(idle, choose, Check(Local, If), Check(key, AnimatorConditionMode.Equals, index + 1));
                if (key == SelectPreset) Drive(choose, Set(Preset, index));
                else Drive(choose, Set(AutoRoll, 0), Set(Direction, index));
                Go(choose, idle, Check(key, NotEqual, index + 1));
            }
        }

        static void LockDirection(AnimatorController fx)
        {
            var machine = Layer(fx, "Lock direction");
            var off = machine.AddState("Off");
            When(machine.AddAnyStateTransition(off), Check(Enabled, IfNot));

            // Base can see FootLock before FX runs. Keep the upcoming anchor
            // aligned while free, then latch once even on a pre-locked start.
            for (int d = 0; d < 4; d++)
            {
                var free = machine.AddState($"Free {d}");
                Drive(free, Set(AnchorDirection, d));
                When(machine.AddAnyStateTransition(free), Check(Local, If), Check(Enabled, If),
                    Check(FootLock, IfNot), Check(Direction, AnimatorConditionMode.Equals, d));
            }
            var held = machine.AddState("Locked");
            Drive(held, new Parameter { name = AnchorDirection, type = Change.Copy, source = Direction });
            When(machine.AddAnyStateTransition(held), Check(Local, If), Check(Enabled, If), Check(FootLock, If));
        }

        static void References(AnimatorController fx, SleepSensors sensors, PoseSample[,] samples, bool correction)
        {
            var machine = Layer(fx, "Calibration");
            var off = machine.AddState("Off");
            off.motion = sensors.Reference(samples[0, 0], false);
            When(machine.AddAnyStateTransition(off), Check(Enabled, IfNot));
            var on = machine.AddState("On");
            on.motion = sensors.Reference(samples[0, 0], true);
            var activate = When(machine.AddAnyStateTransition(on), Check(Local, If), Check(Enabled, If));
            if (!correction) return;
            activate.AddCondition(IfNot, 0, FootLock);

            // Only a locked pose needs a correction target. Rotate both its
            // expected offset and head rotation by the captured quarter-turn.
            for (int p = 0; p < samples.GetLength(0); p++)
            for (int d = 0; d < 4; d++)
            for (int anchor = 0; anchor < 4; anchor++)
            {
                var state = machine.AddState($"Reference {p}-{d}-{anchor}");
                state.motion = sensors.Reference(samples[p, d], true, anchor);
                Drive(state, Set(NewPose, 1));
                When(machine.AddAnyStateTransition(state), Check(Local, If), Check(Enabled, If),
                    Check(FootLock, If), Check(AnchorDirection, AnimatorConditionMode.Equals, anchor),
                    Check(Preset, AnimatorConditionMode.Equals, p), Check(Direction, AnimatorConditionMode.Equals, d));
            }
        }

        static void Heights(AnimatorController fx, PoseSample[,] samples, SleepPoseSettings settings)
        {
            var machine = Layer(fx, "Height");
            var idle = machine.AddState("Off");
            var follow = machine.AddState("Sample height");
            var repeat = machine.AddState("Refresh height");
            var held = machine.AddState("Anchored");
            var valid = Check(LiveHeight, Greater, Valid);
            When(machine.AddAnyStateTransition(idle), Check(Enabled, IfNot));
            Go(idle, follow, Check(Local, If), Check(Enabled, If), Check(FootLock, IfNot), valid);
            Go(held, follow, Check(FootLock, IfNot), valid);
            Go(held, idle, Check(FootLock, IfNot), Check(LiveHeight, Less, Valid));
            Parameter Sample() => new() { name = FreeHeight, type = Change.Copy, source = LiveHeight };
            Drive(follow, Sample());
            Drive(repeat, Sample());
            Go(follow, idle, Check(LiveHeight, Less, Valid));
            Go(repeat, idle, Check(LiveHeight, Less, Valid));

            // Capture the ankle height just once. Keep a separate free height so
            // blending between locked and free clips never changes its units.
            for (int p = 0; p < samples.GetLength(0); p++)
            for (int d = 0; d < 4; d++)
            {
                var capture = machine.AddState($"Anchor {p}-{d}");
                var sample = samples[p, d];
                float offset = (sample.feet.y - sample.head.y + settings.presets[p].poses[d].position.y)
                    / (MaxHeight - MinHeight);
                Drive(capture, Sample(), new Parameter
                    {
                        name = Height, type = Change.Copy, source = LiveHeight, convertRange = true,
                        sourceMin = -offset, sourceMax = 1 - offset, destMin = 0, destMax = 1
                    });
                foreach (var state in new[] { idle, follow, repeat })
                    Go(state, capture, Check(Local, If), Check(Enabled, If), Check(FootLock, If), valid,
                        Check(Preset, AnimatorConditionMode.Equals, p), Check(Direction, AnimatorConditionMode.Equals, d));
                Go(capture, held, Check(FootLock, If));
                Go(capture, follow, Check(FootLock, IfNot), valid);
                Go(capture, idle, Check(FootLock, IfNot), Check(LiveHeight, Less, Valid));
            }
            After(fx, follow, repeat, 1f / 30);
            After(fx, repeat, follow, 1f / 30);
        }

        // Turning holds the ankle midpoint. Choosing a different preset
        // deliberately changes the leg reach, without sampling head height.
        static void AnchorPosition(AnimatorController fx, PoseSample[,] samples)
        {
            var machine = Layer(fx, "Foot position");
            var idle = machine.AddState("Off");
            When(machine.AddAnyStateTransition(idle), Check(Enabled, IfNot));
            When(machine.AddAnyStateTransition(idle), Check(FootLock, IfNot));
            for (int p = 0; p < samples.GetLength(0); ++p)
            {
                var held = machine.AddState($"Fixed {p}");
                Go(held, idle, Check(Preset, NotEqual, p));
                for (int d = 0; d < 4; ++d)
                {
                    var capture = machine.AddState($"Reach {p}-{d}");
                    var feet = samples[p, d].feet;
                    Drive(capture, Set(AnchorX, Mathf.Clamp(feet.x / 2, -1, 1)),
                        Set(AnchorZ, Mathf.Clamp(feet.z / 2, -1, 1)));
                    Go(idle, capture, Check(Local, If), Check(Enabled, If), Check(FootLock, If),
                        Check(Preset, AnimatorConditionMode.Equals, p), Check(Direction, AnimatorConditionMode.Equals, d));
                    Go(capture, held, Check(FootLock, If));
                }
            }
        }

        static void Turn(AnimatorController fx, SleepPoseSettings settings)
        {
            var machine = Layer(fx, "Roll");
            var idle = machine.AddState("Observe");
            Drive(idle, Set(Rolling, 0));
            foreach (string key in new[] { Enabled, AutoRoll })
                When(machine.AddAnyStateTransition(idle), Check(key, IfNot));
            When(machine.AddAnyStateTransition(idle), Check(Correcting, If));
            void Detect(int d, string label, params AnimatorCondition[] bounds)
            {
                var candidate = machine.AddState("Turning " + label);
                var commit = machine.AddState("Turned " + label);
                Drive(candidate, Set(Rolling, 1));
                Drive(commit, Set(Direction, d));
                var enter = Go(idle, candidate, Check(Local, If), Check(Enabled, If), Check(AutoRoll, If),
                    Check(Correcting, IfNot), Check(Direction, NotEqual, d));
                // Every bound must hold throughout the dwell time.
                foreach (var bound in bounds)
                {
                    // Unity only has strict comparisons. Include the configured
                    // angle even when its sensor projection is rounded to float.
                    var limit = bound.threshold + (bound.mode == Greater ? -1e-6f : 1e-6f);
                    enter.AddCondition(bound.mode, limit, bound.parameter);
                    Go(candidate, idle, Check(bound.parameter, bound.mode == Greater ? Less : Greater, limit));
                }
                After(fx, candidate, commit, settings.rollDelay);
                Go(commit, idle, Check(Rolling, If));
            }

            // A shallow downward gaze can also have an upright crown. Leave a
            // gap between entry and release so held poses cannot alternate.
            static float Projection(float degrees) =>
                .5f + Mathf.Sin(degrees * Mathf.Deg2Rad) / SleepSensors.DirectionSpan;
            float release = Mathf.Max(2, settings.proneAngle - 5);
            float sideRelease = settings.rollAngle - 5;
            // The crown is within 40 degrees of vertical.
            Detect(0, "upright", Check(SleepSensors.Crown, Greater, Projection(90 - 40)),
                Check(SleepSensors.Face, Greater, Projection(-release)));
            Detect(0, "back", Check(SleepSensors.Face, Greater, Projection(settings.backAngle)));
            Detect(1, "left", Check(SleepSensors.Ear, Greater, Projection(settings.rollAngle)));
            Detect(3, "right", Check(SleepSensors.Ear, Greater, Valid),
                Check(SleepSensors.Ear, Less, Projection(-settings.rollAngle)));
            Detect(2, "prone", Check(SleepSensors.Face, Greater, Valid),
                Check(SleepSensors.Face, Less, Projection(-settings.proneAngle)),
                Check(SleepSensors.Ear, Greater, Projection(-sideRelease)),
                Check(SleepSensors.Ear, Less, Projection(sideRelease)));
        }

        static void Correction(AnimatorController fx, SleepPoseSettings settings)
        {
            var machine = Layer(fx, "Correction");
            var idle = machine.AddState("Off");
            var grace = machine.AddState("Settle");
            var ready = machine.AddState("Monitor");
            var delayed = machine.AddState("Outside tolerance");
            var hold = machine.AddState("Correct");
            var resume = machine.AddState("Resume tracking");
            Drive(idle, Set(Correcting, 0));
            Drive(grace, Set(Correcting, 0), Set(NewPose, 0));
            Drive(hold, Set(Correcting, 1));
            Drive(resume, Set(Correcting, 0));

            var required = new[] { Local, Enabled, FootLock, AutoCorrect };
            var sensors = SleepSensors.Position.Concat(SleepSensors.Limits).Append(SleepSensors.Pitch).ToArray();
            var armed = required.Select(key => Check(key, If)).Concat(sensors.Select(key => Check(key, Greater, Valid)))
                .Append(Check(Rolling, IfNot)).ToArray();
            foreach (var key in required) When(machine.AddAnyStateTransition(idle), Check(key, IfNot));
            foreach (var key in sensors) When(machine.AddAnyStateTransition(idle), Check(key, Less, Valid));
            When(machine.AddAnyStateTransition(idle), Check(Rolling, If));
            Go(idle, grace, armed);
            var restart = When(machine.AddAnyStateTransition(grace), armed.Append(Check(NewPose, If)).ToArray());
            restart.canTransitionToSelf = true;
            After(fx, grace, ready, Mathf.Max(settings.blendTime, settings.rollGrace));

            var inside = new List<AnimatorCondition>();
            void Limit(string key, AnimatorConditionMode beyond, float value)
            {
                Go(ready, delayed, Check(key, beyond, value));
                // Animator provides strict comparisons only. Treat a sample
                // exactly on the configured boundary as back in tolerance.
                inside.Add(Check(key, beyond == Less ? Greater : Less, value + (beyond == Less ? -1e-6f : 1e-6f)));
            }
            void Symmetric(string key, float range)
            {
                Limit(key, Less, .5f - range);
                Limit(key, Greater, .5f + range);
            }
            for (int axis = 0; axis < 3; axis++)
                Symmetric(SleepSensors.Position[axis], settings.positionTolerance[axis] / SleepSensors.PositionSpan);
            Symmetric(SleepSensors.Pitch, Mathf.Sin(settings.angleTolerance.x * Mathf.Deg2Rad) / SleepSensors.DirectionSpan);
            foreach (var key in SleepSensors.Limits) Limit(key, Greater, .5f);
            Go(delayed, ready, inside.ToArray());
            After(fx, delayed, hold, settings.correctionDelay);
            After(fx, hold, resume, settings.correctionHold);
            After(fx, resume, ready, settings.recoveryDelay);
        }

        static void TrackingLayers(AnimatorController controller, bool correction)
        {
            void Switch(string name, System.Action<AnimatorState, bool> configure, params string[] keys)
            {
                var machine = Layer(controller, name);
                var released = machine.AddState("Released");
                var active = machine.AddState("Active");
                configure(released, false);
                configure(active, true);
                Go(released, active, keys.Select(k => Check(k, If)).ToArray());
                foreach (var key in keys) Go(active, released, Check(key, IfNot));
            }

            static Tracking Mode(bool active) => active ? Tracking.Animation : Tracking.Tracking;
            Switch("Legs", (state, active) =>
            {
                var t = state.AddStateMachineBehaviour<VRCAnimatorTrackingControl>();
                t.trackingHip = t.trackingLeftFoot = t.trackingRightFoot = Mode(active);
            }, Enabled);
            Switch("Locomotion", (state, active) =>
                state.AddStateMachineBehaviour<VRCAnimatorLocomotionControl>().disableLocomotion = active, Enabled, FootLock);
            Switch("Hands", (state, active) =>
            {
                var t = state.AddStateMachineBehaviour<VRCAnimatorTrackingControl>();
                t.trackingLeftHand = t.trackingRightHand = Mode(active);
            }, Enabled, HandLock);
            if (correction)
                Switch("Head", (state, active) =>
                    state.AddStateMachineBehaviour<VRCAnimatorTrackingControl>().trackingHead = Mode(active),
                    Enabled, FootLock, Correcting);
        }
    }
}
