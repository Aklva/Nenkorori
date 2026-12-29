using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using static Solris.Nenkorori.SleepParameters;
using static UnityEditor.Animations.AnimatorConditionMode;
using Change = VRC.SDKBase.VRC_AvatarParameterDriver.ChangeType;
using Parameter = VRC.SDKBase.VRC_AvatarParameterDriver.Parameter;
using Tracking = VRC.SDKBase.VRC_AnimatorTrackingControl.TrackingType;

namespace Solris.Nenkorori
{
    internal static class SleepControls
    {
        internal const string LiveHeight = Prefix + "LiveHeight";
        const string Local = "IsLocal", NewPose = Prefix + "NewPose", Rolling = Prefix + "Rolling";
        const string RollMode = Prefix + "RollMode";
        const string HeadingLocked = Prefix + "HeadingLocked";
        const int Inactive = 0, HeadOnly = 1, WithHeading = 2;
        const float Valid = .001f;
        static readonly string[] HeadInputs = { SleepSensors.Face, SleepSensors.Ear, SleepSensors.Crown };
        static readonly string[] HeadingInputs =
        {
            SleepSensors.RootX, SleepSensors.RootZ, SleepSensors.CrownAlongBed,
            SleepSensors.CrownX, SleepSensors.CrownBack
        };

        internal static void Build(AnimatorController controller, Animator avatar, NenkororiSettings settings,
            PoseSample[,] samples, Quaternion neutralFace, AnimationClip[,] originalHeads)
        {
            var chest = avatar.GetBoneTransform(HumanBodyBones.UpperChest);
            if (!chest) chest = avatar.GetBoneTransform(HumanBodyBones.Chest);
            var sensors = new SleepSensors(avatar.transform, avatar.GetBoneTransform(HumanBodyBones.Head),
                avatar.GetBoneTransform(HumanBodyBones.Hips), chest, settings, neutralFace);
            Build(controller, sensors, settings, samples, originalHeads);
        }

        internal static void Build(AnimatorController controller, SleepSensors sensors, NenkororiSettings settings,
            PoseSample[,] samples, AnimationClip[,] originalHeads = null)
        {
            var fx = new AnimatorController { name = "Nenkorori Sensors" };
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
            LockDirection(fx, sensors);
            MeasurementSpace(fx, sensors);
            References(fx, sensors, samples, settings.autoCorrection);
            Heights(fx, samples, settings);
            AnchorPosition(fx, samples);
            Heading(fx, sensors, settings);
            Turn(fx, settings);
            Legs(fx, sensors.turnPreset);
            if (settings.autoCorrection) Correction(fx, settings);
            TrackingLayers(controller, settings.autoCorrection, originalHeads);
        }

        static AnimatorStateMachine Layer(AnimatorController controller, string name, AvatarMask mask = null)
        {
            var machine = new AnimatorStateMachine { name = "Nenkorori " + name };
            controller.AddLayer(new AnimatorControllerLayer
                { name = machine.name, defaultWeight = 1, stateMachine = machine, avatarMask = mask });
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
        static void After(AnimatorController controller, AnimatorState from, AnimatorState to, float seconds,
            params AnimatorCondition[] conditions)
        {
            var transition = Go(from, to, conditions);
            transition.hasExitTime = true;
            transition.exitTime = 1;
            from.speed = 1f / Mathf.Max(.01f, seconds);
            if (from.motion != null) return; // Existing one-second constant clip.
            var clock = Prefix + "Clock/" + from.name;
            controller.AddParameter(clock, AnimatorControllerParameterType.Float);
            var clip = new AnimationClip { name = from.name };
            clip.SetCurve("", typeof(Animator), clock, AnimationCurve.Linear(0, 0, 1, 1));
            from.motion = clip;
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

        static void LockDirection(AnimatorController fx, SleepSensors sensors)
        {
            var machine = Layer(fx, "Lock direction");
            var off = machine.AddState("Off");
            When(machine.AddAnyStateTransition(off), Check(Enabled, IfNot));

            // Base can see FootLock before FX runs. Keep the upcoming anchor
            // aligned while free, then latch once even on a pre-locked start.
            for (int d = 0; d < 4; d++)
            {
                var free = machine.AddState($"Free {d}");
                free.motion = sensors.BedAxis(d);
                Drive(free, Set(AnchorDirection, d));
                When(machine.AddAnyStateTransition(free), Check(Local, If), Check(Enabled, If),
                    Check(FootLock, IfNot), Check(Direction, AnimatorConditionMode.Equals, d));
            }
            var held = machine.AddState("Locked");
            Drive(held, new Parameter { name = AnchorDirection, type = Change.Copy, source = Direction });
            When(machine.AddAnyStateTransition(held), Check(Local, If), Check(Enabled, If), Check(FootLock, If));
        }

        // Keep small avatars out of the same collision cells as the sleepers.
        // Only the offset changes. Probe sizes still scale with the avatar.
        static void MeasurementSpace(AnimatorController fx, SleepSensors sensors)
        {
            const string scale = "ScaleFactorInverse";
            fx.AddParameter(new AnimatorControllerParameter
                { name = scale, type = AnimatorControllerParameterType.Float, defaultFloat = 1 });
            var tree = new BlendTree
            {
                name = "Nenkorori measurement space", blendType = BlendTreeType.Simple1D,
                blendParameter = scale, useAutomaticThresholds = false
            };
            tree.AddChild(sensors.MeasurementOffset(1), 1);
            tree.AddChild(sensors.MeasurementOffset(16), 16);
            Layer(fx, "Measurement").AddState("Position probes").motion = tree;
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

        static void Heights(AnimatorController fx, PoseSample[,] samples, NenkororiSettings settings)
        {
            var machine = Layer(fx, "Height");
            var idle = machine.AddState("Off");
            var follow = machine.AddState("Sample height");
            var repeat = machine.AddState("Refresh height");
            var gap = machine.AddState("Keep last height");
            var held = machine.AddState("Anchored");
            var valid = Check(LiveHeight, Greater, Valid);
            When(machine.AddAnyStateTransition(idle), Check(Enabled, IfNot));
            // A pre-locked start still needs the first reading of this session.
            Go(idle, follow, Check(Local, If), Check(Enabled, If), valid);
            Go(idle, gap, Check(Local, If), Check(Enabled, If), Check(FootLock, IfNot));
            Go(gap, follow, Check(FootLock, IfNot), valid);
            void Release(AnimatorState state)
            {
                Go(state, follow, Check(FootLock, IfNot), valid);
                Go(state, gap, Check(FootLock, IfNot));
            }
            Release(held);
            Parameter Sample() => new() { name = FreeHeight, type = Change.Copy, source = LiveHeight };
            Drive(follow, Sample());
            Drive(repeat, Sample());

            // The free tree already displays the last valid sample. Latch that
            // height once, even if contact is lost on the frame of the lock.
            for (int p = 0; p < samples.GetLength(0); p++)
            for (int d = 0; d < 4; d++)
            {
                var capture = machine.AddState($"Anchor {p}-{d}");
                var sample = samples[p, d];
                float offset = (sample.feet.y - sample.head.y + settings.presets[p].poses[d].position.y)
                    / (MaxHeight - MinHeight);
                Drive(capture, new Parameter
                {
                    name = Height, type = Change.Copy, source = FreeHeight, convertRange = true,
                    sourceMin = -offset, sourceMax = 1 - offset, destMin = 0, destMax = 1
                });
                foreach (var state in new[] { follow, repeat, gap })
                    Go(state, capture, Check(FootLock, If),
                        Check(Preset, AnimatorConditionMode.Equals, p), Check(Direction, AnimatorConditionMode.Equals, d));
                Go(capture, held, Check(FootLock, If));
                Release(capture);
            }
            Go(follow, gap, Check(LiveHeight, Less, Valid));
            Go(repeat, gap, Check(LiveHeight, Less, Valid));
            After(fx, follow, repeat, 1f / 30);
            After(fx, repeat, follow, 1f / 30);
        }

        // Turning holds the ankle midpoint. Choosing a different preset
        // deliberately changes the leg reach, without sampling head height.
        static void AnchorPosition(AnimatorController fx, PoseSample[,] samples)
        {
            var machine = Layer(fx, "Foot position");
            var idle = machine.AddState("Off");
            var changed = machine.AddState("Change preset");
            When(machine.AddAnyStateTransition(idle), Check(Enabled, IfNot));
            When(machine.AddAnyStateTransition(idle), Check(FootLock, IfNot));
            for (int p = 0; p < samples.GetLength(0); ++p)
            {
                var held = machine.AddState($"Fixed {p}");
                Go(held, changed, Check(Preset, NotEqual, p));
                for (int d = 0; d < 4; ++d)
                {
                    var sample = samples[p, d];
                    var preset = Check(Preset, AnimatorConditionMode.Equals, p);
                    var direction = Check(Direction, AnimatorConditionMode.Equals, d);
                    AnimatorState Capture(int anchor)
                    {
                        var capture = machine.AddState($"Reach {p}-{d}-{anchor}");
                        var feet = SleepBody.Anchor(sample, anchor);
                        Drive(capture, Set(AnchorX, Mathf.Clamp(feet.x / 2, -1, 1)),
                            Set(AnchorZ, Mathf.Clamp(feet.z / 2, -1, 1)));
                        Go(capture, held, Check(FootLock, If));
                        return capture;
                    }

                    // On entry the lock driver is still capturing Direction. A
                    // later preset change must use the original locked heading.
                    var initial = Capture(d);
                    Go(idle, initial, Check(Local, If), Check(Enabled, If), Check(FootLock, If), preset, direction);
                    if (Mathf.Abs(sample.head.x) < .001f && Mathf.Abs(sample.head.z) < .001f)
                        Go(changed, initial, preset, direction);
                    else
                        for (int anchor = 0; anchor < 4; anchor++)
                            Go(changed, anchor == d ? initial : Capture(anchor), preset, direction,
                                Check(AnchorDirection, AnimatorConditionMode.Equals, anchor));
                }
            }
        }

        // Root yaw is the inverse of the pose's quarter-turn compensation.
        // Leave a ten-degree gap at each diagonal so adjacent poses cannot alternate.
        static AnimatorCondition Facing(int direction, bool fromCrown = false, float tolerance = 40)
        {
            // When the crown points to the pillow, its avatar-local (x, -z)
            // equals the root's (sin yaw, cos yaw) in bed space.
            float limit = Mathf.Cos(tolerance * Mathf.Deg2Rad) / SleepSensors.DirectionSpan;
            string x = fromCrown ? SleepSensors.CrownX : SleepSensors.RootX;
            string z = fromCrown ? SleepSensors.CrownBack : SleepSensors.RootZ;
            bool positive = direction == 0 || direction == 3;
            return Check(direction % 2 == 0 ? z : x,
                positive ? Greater : Less, positive ? .5f + limit : .5f - limit);
        }

        static AnimatorCondition Opposite(AnimatorCondition bound) =>
            Check(bound.parameter, bound.mode switch
            {
                Greater => Less, Less => Greater, If => IfNot, IfNot => If,
                AnimatorConditionMode.Equals => NotEqual, NotEqual => AnimatorConditionMode.Equals,
                _ => throw new System.ArgumentOutOfRangeException(nameof(bound))
            }, bound.threshold);

        // Only a known world heading can disambiguate a crown in the diagonal gap.
        static AnimatorCondition SupportsTurn(int direction) => Facing(direction, fromCrown: true, tolerance: 50);

        static AnimatorCondition AlongBed(float tolerance = 40) => Check(SleepSensors.CrownAlongBed, Greater,
            .5f + Mathf.Cos(tolerance * Mathf.Deg2Rad) / SleepSensors.DirectionSpan);

        static void Heading(AnimatorController fx, SleepSensors sensors, NenkororiSettings settings)
        {
            fx.AddParameter(RollMode, AnimatorControllerParameterType.Int);
            fx.AddParameter(HeadingLocked, AnimatorControllerParameterType.Bool);
            fx.AddParameter("AFK", AnimatorControllerParameterType.Bool);
            fx.AddParameter("VRMode", AnimatorControllerParameterType.Int);
            fx.AddParameter("TrackingType", AnimatorControllerParameterType.Int);
            var machine = Layer(fx, "Heading");
            var follow = sensors.Heading(false);
            var freeze = sensors.Heading(true);
            AnimatorState State(string name, int mode, AnimationClip motion, bool locked = false)
            {
                var state = machine.AddState(name);
                state.motion = motion;
                Drive(state, Set(RollMode, mode), Set(HeadingLocked, locked ? 1 : 0));
                return state;
            }

            var off = State("Off", Inactive, follow);
            var start = State("Initial pose", HeadOnly, follow);
            var locked = State("Foot lock", HeadOnly, follow, locked: true);
            var lost = State("Tracking lost", Inactive, follow);
            var align = State("Align to bed", Inactive, follow);
            var watch = State("Watch heading", WithHeading, freeze);
            var diagonal = State("Between headings", WithHeading, freeze);
            var mismatch = State("Unconfirmed turn", WithHeading, freeze);
            var gap = State("Wait for contacts", Inactive, freeze);
            var active = new[] { Local, Enabled, AutoRoll };
            foreach (var key in active)
                When(machine.AddAnyStateTransition(off), Check(key, IfNot));
            var enabled = active.Select(key => Check(key, If)).ToArray();
            When(machine.AddAnyStateTransition(lost), enabled.Append(Check("AFK", If)).ToArray());
            When(machine.AddAnyStateTransition(lost), enabled.Append(Check("VRMode", AnimatorConditionMode.Equals, 1))
                .Append(Check("TrackingType", Less, 3)).ToArray());

            // Only a deliberate start may choose an initial pose by head alone.
            // On reset or unlock, retain the pose and reacquire its world axis.
            var inputs = HeadInputs.Concat(HeadingInputs).ToArray();
            foreach (var state in new[] { off, lost })
            foreach (var tracking in new[] { Check("VRMode", AnimatorConditionMode.Equals, 0), Check("TrackingType", Greater, 2) })
            {
                var ready = enabled.Append(Check("AFK", IfNot)).Append(tracking);
                Go(state, locked, ready.Append(Check(FootLock, If))
                    .Concat(HeadInputs.Select(key => Check(key, Greater, Valid))).ToArray());
                Go(state, state == off ? start : align, ready.Append(Check(FootLock, IfNot))
                    .Concat(inputs.Select(key => Check(key, Greater, Valid))).ToArray());
            }
            Go(locked, lost, Check(FootLock, IfNot));
            foreach (var key in HeadInputs) Go(locked, lost, Check(key, Less, Valid));
            // A dropped collision says nothing about tracking or the bed axis.
            // Cancel the dwell without capturing the middle of a turn as forward.
            Go(gap, locked, Check(FootLock, If));
            Go(gap, watch, inputs.Select(key => Check(key, Greater, Valid)).ToArray());
            foreach (var state in new[] { start, align, watch, diagonal, mismatch })
            {
                Go(state, locked, Check(FootLock, If));
                // Retry head-only selection only while the initial pose is undecided.
                var missing = state == start ? off : state == align ? lost : gap;
                foreach (var key in inputs) Go(state, missing, Check(key, Less, Valid));
            }
            After(fx, start, align, settings.rollDelay + .12f);
            After(fx, align, watch, .1f);

            // In three-point tracking the root can turn long before the ear
            // reaches its threshold. A roll keeps the crown pointing along
            // the bed. A snap turn rotates the crown and the root together.
            var onAxis = AlongBed();
            var offAxis = Opposite(onAxis);
            var between = Enumerable.Range(0, 4).Select(d => Opposite(Facing(d))).ToArray();
            Go(watch, diagonal, between.Append(offAxis).ToArray());
            Go(diagonal, watch, onAxis);
            Go(mismatch, watch, onAxis);
            Go(mismatch, diagonal, between);
            Go(mismatch, watch, Check(Rolling, If));
            for (int d = 0; d < 4; d++)
            {
                Go(diagonal, watch, Facing(d));
                // A snap preserves the crown relative to the root. If the crown
                // instead supports the new heading, wait for the tilt to catch up.
                Go(watch, mismatch, Check(Direction, NotEqual, d), Facing(d), offAxis,
                    Opposite(SupportsTurn(d)), Check(Rolling, IfNot));
                Go(mismatch, watch, Facing(d), SupportsTurn(d));
                Go(mismatch, watch, Check(Direction, AnimatorConditionMode.Equals, d), Facing(d));
            }
            After(fx, diagonal, align, 1.2f);
            After(fx, mismatch, align, .35f);
        }

        internal static float ConfirmationAngle(float angle, int percent) => Mathf.Max(5, angle * percent / 100);

        static float Projection(float degrees) =>
            .5f + Mathf.Sin(degrees * Mathf.Deg2Rad) / SleepSensors.DirectionSpan;

        static void Turn(AnimatorController fx, NenkororiSettings settings)
        {
            var machine = Layer(fx, "Roll");
            var idle = machine.AddState("Observe");
            Drive(idle, Set(Rolling, 0));
            foreach (string key in new[] { Local, Enabled, AutoRoll })
                When(machine.AddAnyStateTransition(idle), Check(key, IfNot));
            When(machine.AddAnyStateTransition(idle), Check(Correcting, If));
            When(machine.AddAnyStateTransition(idle), Check(RollMode, AnimatorConditionMode.Equals, Inactive));
            // Selection and Heading drivers run after transition evaluation.
            // Cancel directly on their inputs, including the last dwell frame.
            When(machine.AddAnyStateTransition(idle), Check(SelectDirection, NotEqual, 0));
            // HeadOnly is shared by the initial pose and foot lock. A change of
            // lock invalidates the pending turn even if RollMode stays the same.
            When(machine.AddAnyStateTransition(idle), Check(FootLock, If), Check(HeadingLocked, IfNot));
            When(machine.AddAnyStateTransition(idle), Check(FootLock, IfNot), Check(HeadingLocked, If));
            When(machine.AddAnyStateTransition(idle), Check("AFK", If));
            When(machine.AddAnyStateTransition(idle), Check("VRMode", AnimatorConditionMode.Equals, 1),
                Check("TrackingType", Less, 3));
            foreach (var key in HeadInputs)
                When(machine.AddAnyStateTransition(idle), Check(key, Less, Valid));
            foreach (var key in HeadingInputs)
                When(machine.AddAnyStateTransition(idle), Check(FootLock, IfNot), Check(key, Less, Valid));
            var commits = new AnimatorState[4];
            for (int d = 0; d < commits.Length; d++)
            {
                commits[d] = machine.AddState($"Turned {d}");
                Drive(commits[d], Set(Direction, d));
                Go(commits[d], idle, Check(Rolling, If));
            }

            void Detect(int mode, int d, string label, bool requireHeading, params AnimatorCondition[] bounds)
            {
                var candidate = machine.AddState($"Turning {label} {mode}");
                Drive(candidate, Set(Rolling, 1));
                var enter = Go(idle, candidate, Check(Correcting, IfNot), Check(RollMode, AnimatorConditionMode.Equals, mode),
                    Check(Direction, NotEqual, d));
                Go(candidate, idle, Check(RollMode, NotEqual, mode));
                void Require(AnimatorCondition bound)
                {
                    // Allow for world-space rounding of the displaced probes.
                    const float epsilon = 1e-5f;
                    bound.threshold += bound.mode == Greater ? -epsilon : epsilon;
                    enter.AddCondition(bound.mode, bound.threshold, bound.parameter);
                    Go(candidate, idle, Opposite(bound));
                }
                void Bound(AnimatorCondition condition)
                {
                    if (condition.mode == Less) Require(Check(condition.parameter, Greater, Valid));
                    Require(condition);
                }
                if (mode == WithHeading && requireHeading) Bound(Facing(d));
                foreach (var bound in bounds) Bound(bound);
                After(fx, candidate, commits[d], settings.rollDelay);
            }

            // A shallow downward gaze can also have an upright crown. Leave a
            // gap between entry and release so held poses cannot alternate.
            float Confirm(float angle) => ConfirmationAngle(angle, settings.turnConfirmationPercent);
            float sideRelease = settings.rollAngle - 5;
            foreach (int mode in new[] { HeadOnly, WithHeading })
            {
                float prone = mode == WithHeading ? Confirm(settings.proneAngle) : settings.proneAngle;
                float release = Mathf.Max(2, prone - 5);
                Detect(mode, 0, "upright", false, Check(SleepSensors.Crown, Greater, Projection(50)),
                    Check(SleepSensors.Face, Greater, Projection(-release)));
                Detect(mode, 2, "prone", true,
                    Check(SleepSensors.Face, Less, Projection(-prone)),
                    Check(SleepSensors.Ear, Greater, Projection(-sideRelease)),
                    Check(SleepSensors.Ear, Less, Projection(sideRelease)));
            }

            void LyingPose(int d, string label, string sensor, float angle)
            {
                AnimatorCondition Tilt(float degrees) =>
                    Check(sensor, d == 3 ? Less : Greater, Projection(d == 3 ? -degrees : degrees));
                Detect(HeadOnly, d, label, false, Tilt(angle));
                Detect(WithHeading, d, label, true, Tilt(angle));

                // Entry or tracking recovery can freeze a side as forward. Only
                // override that reference with full tilt and a clear local axis.
                // Heading will then realign using the committed pose.
                Detect(WithHeading, d, "recover " + label, false, Opposite(AlongBed()),
                    Facing(d, fromCrown: true), Tilt(angle));

                if (settings.turnConfirmationPercent == 100) return;
                var shallow = Tilt(Confirm(angle));
                Detect(WithHeading, d, "shallow " + label, true, AlongBed(), shallow);
                // Widen the horizontal allowance only. An upright head tilted
                // 45 degrees can otherwise meet both projections during a snap.
                Detect(WithHeading, d, "oblique " + label, true, AlongBed(50), SupportsTurn(d),
                    Check(SleepSensors.Crown, Less, Projection(40)), shallow);
            }
            LyingPose(0, "back", SleepSensors.Face, settings.backAngle);
            LyingPose(1, "left", SleepSensors.Ear, settings.rollAngle);
            LyingPose(3, "right", SleepSensors.Ear, settings.rollAngle);
        }

        static void Correction(AnimatorController fx, NenkororiSettings settings)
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

        // Keep the hip request in the same controller as the local contacts.
        // No expression parameter or cross-layer pulse is needed.
        static void Legs(AnimatorController fx, int preset)
        {
            var machine = Layer(fx, "Legs");
            AnimatorState Pose(string name, Tracking hips, Tracking feet)
            {
                var state = machine.AddState(name);
                var control = state.AddStateMachineBehaviour<VRCAnimatorTrackingControl>();
                control.trackingHip = hips;
                control.trackingLeftFoot = control.trackingRightFoot = feet;
                return state;
            }

            var released = Pose("Released", Tracking.Tracking, Tracking.Tracking);
            var active = Pose("Active", Tracking.Animation, Tracking.Animation);
            When(machine.AddAnyStateTransition(released), Check(Enabled, IfNot));
            Go(released, active, Check(Enabled, If));
            if (preset < 0) return;

            fx.AddParameter("Grounded", AnimatorControllerParameterType.Bool);
            foreach (var input in new[] { "Upright", "VelocityMagnitude", "AngularY" })
                fx.AddParameter(input, AnimatorControllerParameterType.Float);

            var wait = Pose("Wait for turn", Tracking.Animation, Tracking.NoChange);
            var turning = machine.AddState("Turning");
            var settle = machine.AddState("Settle after turn");
            var reset = Pose("Realign hips", Tracking.Tracking, Tracking.NoChange);
            var desktop = Check("VRMode", AnimatorConditionMode.Equals, 0);
            var vr = Check("VRMode", AnimatorConditionMode.Equals, 1);
            var standing = Check("Upright", Greater, .8f);
            var threePoint = Check("TrackingType", AnimatorConditionMode.Equals, 3);
            var ready = new[]
            {
                Check(Local, If), Check("Grounded", If), Check("AFK", IfNot), Check(FootLock, IfNot),
                Check(Direction, AnimatorConditionMode.Equals, 0), Check(Preset, AnimatorConditionMode.Equals, preset)
            };
            // An already twisted VR pose gets one check on entry. After that
            // only a fresh turn can trigger another correction.
            Go(active, settle, ready.Append(vr).Append(threePoint).ToArray());
            Go(active, wait, ready.Append(desktop).Append(standing).ToArray());
            foreach (var condition in ready)
                When(machine.AddAnyStateTransition(active), Check(Enabled, If), Opposite(condition));
            When(machine.AddAnyStateTransition(active), Check(Enabled, If), vr, Opposite(threePoint));
            When(machine.AddAnyStateTransition(active), Check(Enabled, If), desktop, Opposite(standing));

            const float angular = .001f, speed = .02f, delay = .4f;
            var still = Check("VelocityMagnitude", Less, speed);
            foreach (var state in new[] { turning, settle })
                Go(state, wait, Check("VelocityMagnitude", Greater, speed));
            foreach (var state in new[] { wait, settle })
            {
                Go(state, turning, still, Check("AngularY", Greater, angular));
                Go(state, turning, still, Check("AngularY", Less, -angular));
            }
            Go(turning, settle, still, Check("AngularY", Greater, -angular), Check("AngularY", Less, angular));

            // An absent contact reads zero and must not count as a negative lean.
            foreach (int sign in new[] { 1, -1 })
            {
                var twist = new[]
                {
                    Check(SleepSensors.HipTurn, Greater, Valid), Check(SleepSensors.ChestTurn, Greater, Valid),
                    Check(SleepSensors.HipTurn, sign > 0 ? Greater : Less, Projection(sign * 2)),
                    Check(SleepSensors.ChestTurn, sign > 0 ? Less : Greater, Projection(-sign * .75f))
                };
                After(fx, settle, reset, delay, twist.Append(desktop).ToArray());
                After(fx, settle, reset, delay, twist.Append(vr)
                    .Append(Check(SleepSensors.HeadTurn, Greater, Projection(-24.25f)))
                    .Append(Check(SleepSensors.HeadTurn, Less, Projection(24.25f))).ToArray());
            }
            After(fx, settle, wait, delay);
            Go(reset, wait, Check(Enabled, If)); // One evaluation at any frame rate.
        }

        static void TrackingLayers(AnimatorController controller, bool correction, AnimationClip[,] originalHeads)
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
            Switch("Locomotion", (state, active) =>
                state.AddStateMachineBehaviour<VRCAnimatorLocomotionControl>().disableLocomotion = active, Enabled, FootLock);
            Switch("Hands", (state, active) =>
            {
                var t = state.AddStateMachineBehaviour<VRCAnimatorTrackingControl>();
                t.trackingLeftHand = t.trackingRightHand = Mode(active);
            }, Enabled, HandLock);
            if (!correction) return;
            if (originalHeads == null)
            {
                Switch("Head", (state, active) =>
                    state.AddStateMachineBehaviour<VRCAnimatorTrackingControl>().trackingHead = Mode(active),
                    Enabled, FootLock, Correcting);
                return;
            }

            // During a correction the animation takes back the head. Restore just
            // its authored muscles, sharing the same clip across all anchor yaws.
            var mask = new AvatarMask { name = "Nenkorori Head" };
            for (var part = AvatarMaskBodyPart.Root; part < AvatarMaskBodyPart.LastBodyPart; part++)
                mask.SetHumanoidBodyPartActive(part, part == AvatarMaskBodyPart.Head);
            var machine = Layer(controller, "Head", mask);
            var released = machine.AddState("Released");
            released.AddStateMachineBehaviour<VRCAnimatorTrackingControl>().trackingHead = Tracking.Tracking;
            foreach (var key in new[] { Enabled, FootLock, Correcting })
                When(machine.AddAnyStateTransition(released), Check(key, IfNot));
            for (int p = 0; p < originalHeads.GetLength(0); p++)
            for (int d = 0; d < 4; d++)
            {
                var hold = machine.AddState($"Original {p}/{d}");
                hold.motion = originalHeads[p, d];
                hold.AddStateMachineBehaviour<VRCAnimatorTrackingControl>().trackingHead = Tracking.Animation;
                When(machine.AddAnyStateTransition(hold), Check(Enabled, If), Check(FootLock, If), Check(Correcting, If),
                    Check(Preset, AnimatorConditionMode.Equals, p), Check(Direction, AnimatorConditionMode.Equals, d));
            }
        }
    }
}
