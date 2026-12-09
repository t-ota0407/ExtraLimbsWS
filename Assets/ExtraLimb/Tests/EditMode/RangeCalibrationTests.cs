using System.Collections.Generic;
using System.Linq;
using ExtraLimb.Core;
using ExtraLimb.Experiment;
using NUnit.Framework;
using UnityEngine;

namespace ExtraLimb.Tests.EditMode
{
    /// <summary>可動域のキャリブレーション（2026-12-02）：姿勢の並び、端の割り当て、検証、左右の反転、保存。</summary>
    public class RangeCalibrationTests
    {
        const float Tol = 1e-5f;

        static SiteRange Ankle(Vector3 extend, Vector3 right) => new SiteRange
        {
            site = BodySite.RightAnkle,
            poses = new List<RangePoseRecord>
            {
                new RangePoseRecord("ankle_down", InputChannels.Zero),
                new RangePoseRecord("ankle_extend", new InputChannels(extend, Vector3.zero)),
                new RangePoseRecord("ankle_right", new InputChannels(right, Vector3.zero)),
            },
        };

        static SiteRange TypicalAnkle() => Ankle(new Vector3(0f, 0.2f, 0.3f), new Vector3(0.12f, 0f, 0f));

        // ---- 姿勢の並び ----

        [Test]
        public void Recipes_FirstPoseIsNeutralAndElbowHasNone()
        {
            foreach (var site in new[] { BodySite.RightAnkle, BodySite.RightKnee, BodySite.RightShoulder })
            {
                var poses = RangeRecipes.For(site);
                Assert.That(poses.Count, Is.GreaterThanOrEqualTo(3), site.ToString());
                Assert.That(poses[0].neutral, Is.True, $"{site}：1つ目は楽な姿勢");
                for (int i = 1; i < poses.Count; i++) Assert.That(poses[i].neutral, Is.False);
            }
            Assert.That(RangeRecipes.Has(BodySite.RightElbow), Is.False);
            Assert.That(RangeRecipes.For(BodySite.LeftKnee), Is.SameAs(RangeRecipes.For(BodySite.RightKnee)), "左の部位は右と同じ並び");
        }

        [Test]
        public void Recipes_AnkleAndKnee_LeftEndIsNeutral_RightEndIs45Degrees()
        {
            // 足首・膝の左右：正面（楽な姿勢）が左の端、脚を横へ45°開いた姿勢が右の端。左へ振る姿勢はない（2026-12-03）
            foreach (var site in new[] { BodySite.RightAnkle, BodySite.RightKnee })
            {
                var poses = RangeRecipes.For(site);
                var lowEnds = new List<string>();
                var highEnds = new List<string>();
                foreach (var pose in poses)
                foreach (var effect in pose.ends)
                {
                    if (effect.axis != 0) continue;
                    (effect.end == RangeEnd.Low ? lowEnds : highEnds).Add(pose.id);
                }
                Assert.That(lowEnds, Is.EqualTo(new[] { poses[0].id }), $"{site}：左の端は楽な姿勢だけ");
                Assert.That(highEnds.Count, Is.EqualTo(1), site.ToString());
                StringAssert.EndsWith("_right", highEnds[0]);
            }
        }

        // ---- 端の割り当て ----

        [Test]
        public void Axes_AnkleWithIdentity_AllAxesOneSidedFromNeutral()
        {
            var axes = RangeCalibration.Axes(TypicalAnkle(), AxisMapping.Identity, false);

            for (int axis = 0; axis < 3; axis++)
            {
                Assert.That(axes[axis].calibrated, Is.True, RangeCalibration.AxisName(axis));
                Assert.That(axes[axis].oneSided, Is.True, RangeCalibration.AxisName(axis));
                Assert.That(axes[axis].neutralEnd, Is.EqualTo(RangeEnd.Low));
                Assert.That(axes[axis].uLow, Is.EqualTo(0f).Within(Tol));
            }
            Assert.That(axes[0].uHigh, Is.EqualTo(0.12f).Within(Tol), "横へ45°開く");
            Assert.That(axes[1].uHigh, Is.EqualTo(0.2f).Within(Tol));
            Assert.That(axes[2].uHigh, Is.EqualTo(0.3f).Within(Tol));
        }

        [Test]
        public void Axes_OldRecordWithLeftPose_IgnoresIt()
        {
            // 前の並び（左へ45°あり）で保存した可動域も、左右は楽な姿勢〜横へ45°開いた姿勢として使う
            var range = TypicalAnkle();
            range.poses.Add(new RangePoseRecord("ankle_left", new InputChannels(new Vector3(-0.1f, 0f, 0f), Vector3.zero)));
            var axes = RangeCalibration.Axes(range, AxisMapping.Identity, false);

            Assert.That(axes[0].oneSided, Is.True);
            Assert.That(axes[0].uLow, Is.EqualTo(0f).Within(Tol));
            Assert.That(axes[0].uHigh, Is.EqualTo(0.12f).Within(Tol));
            Assert.That(RangeCalibration.Validate(range, AxisMapping.Identity, RangeCalibration.DefaultMinRangeMeters, out string error), Is.True, error);
        }

        [Test]
        public void Axes_ShoulderDoesNotMeasureRight()
        {
            var range = new SiteRange
            {
                site = BodySite.RightShoulder,
                poses = new List<RangePoseRecord>
                {
                    new RangePoseRecord("shoulder_rest", InputChannels.Zero),
                    new RangePoseRecord("shoulder_up", new InputChannels(new Vector3(0f, 0.06f, 0f), Vector3.zero)),
                    new RangePoseRecord("shoulder_down", new InputChannels(new Vector3(0f, -0.03f, 0f), Vector3.zero)),
                    new RangePoseRecord("shoulder_forward", new InputChannels(new Vector3(0f, 0f, 0.05f), Vector3.zero)),
                    new RangePoseRecord("shoulder_back", new InputChannels(new Vector3(0f, 0f, -0.04f), Vector3.zero)),
                },
            };
            var axes = RangeCalibration.Axes(range, AxisMapping.Identity, false);

            Assert.That(axes[0].calibrated, Is.False, "肩の左右は測らない（共通のゲイン）");
            Assert.That(axes[1].calibrated && !axes[1].oneSided, Is.True);
            Assert.That(axes[2].calibrated && !axes[2].oneSided, Is.True);
            Assert.That(axes[1].uLow, Is.EqualTo(-0.03f).Within(Tol));
            Assert.That(axes[2].uHigh, Is.EqualTo(0.05f).Within(Tol));
            Assert.That(RangeCalibration.Validate(range, AxisMapping.Identity, RangeCalibration.DefaultMinRangeMeters, out string error), Is.True, error);
        }

        [Test]
        public void Axes_UseTheMappingOfTheLimb()
        {
            // 膝の型：前 ← 前へ傾ける×(−1)、てこ 0.3 m。膝を伸ばす（すねが後ろへ傾く、rotation.x が負）で手先は前へ
            var mapping = new AxisMapping(
                new ChannelAssignment(InputChannel.MoveRight),
                new ChannelAssignment(InputChannel.MoveUp),
                new ChannelAssignment(InputChannel.TiltForward, -1f), 0.3f);
            var range = new SiteRange
            {
                site = BodySite.RightKnee,
                poses = new List<RangePoseRecord>
                {
                    new RangePoseRecord("knee_down", InputChannels.Zero),
                    new RangePoseRecord("knee_raise", new InputChannels(new Vector3(0f, 0.08f, 0f), Vector3.zero)),
                    new RangePoseRecord("knee_extend", new InputChannels(Vector3.zero, new Vector3(-1f, 0f, 0f))),
                    new RangePoseRecord("knee_right", new InputChannels(new Vector3(0.1f, 0f, 0f), Vector3.zero)),
                },
            };
            var axes = RangeCalibration.Axes(range, mapping, false);

            Assert.That(axes[2].oneSided, Is.True);
            Assert.That(axes[2].uHigh, Is.EqualTo(0.3f).Within(Tol));
            Assert.That(axes[1].uHigh, Is.EqualTo(0.08f).Within(Tol));
            Assert.That(axes[0].oneSided && axes[0].neutralEnd == RangeEnd.Low, Is.True, "左右：正面が左の端");
            Assert.That(axes[0].uHigh, Is.EqualTo(0.1f).Within(Tol));
            Assert.That(RangeCalibration.Validate(range, mapping, RangeCalibration.DefaultMinRangeMeters, out string error), Is.True, error);
        }

        // ---- 検証 ----

        [Test]
        public void Validate_AcceptsTypicalRange()
        {
            Assert.That(RangeCalibration.Validate(TypicalAnkle(), AxisMapping.Identity, RangeCalibration.DefaultMinRangeMeters, out string error), Is.True, error);
        }

        [Test]
        public void Validate_RejectsSmallMovement()
        {
            var range = Ankle(new Vector3(0f, 0.01f, 0.3f), new Vector3(0.12f, 0f, 0f));
            Assert.That(RangeCalibration.Validate(range, AxisMapping.Identity, RangeCalibration.DefaultMinRangeMeters, out string error), Is.False);
            StringAssert.Contains("上下", error);
            StringAssert.Contains("足を伸ばす", error);
        }

        [Test]
        public void Validate_RejectsSmallRightTurn()
        {
            var range = Ankle(new Vector3(0f, 0.2f, 0.3f), new Vector3(0.01f, 0f, 0f));
            Assert.That(RangeCalibration.Validate(range, AxisMapping.Identity, RangeCalibration.DefaultMinRangeMeters, out string error), Is.False);
            StringAssert.Contains("左右", error);
            StringAssert.Contains("横へ45°開く", error);
        }

        static SiteRange Shoulder(float down) => new SiteRange
        {
            site = BodySite.RightShoulder,
            poses = new List<RangePoseRecord>
            {
                new RangePoseRecord("shoulder_rest", InputChannels.Zero),
                new RangePoseRecord("shoulder_up", new InputChannels(new Vector3(0f, 0.06f, 0f), Vector3.zero)),
                new RangePoseRecord("shoulder_down", new InputChannels(new Vector3(0f, down, 0f), Vector3.zero)),
                new RangePoseRecord("shoulder_forward", new InputChannels(new Vector3(0f, 0f, 0.05f), Vector3.zero)),
                new RangePoseRecord("shoulder_back", new InputChannels(new Vector3(0f, 0f, -0.04f), Vector3.zero)),
            },
        };

        [Test]
        public void Validate_ShoulderAllowsSmallerMovement()
        {
            // 肩は下げる・後ろへ引く動きが小さいので、最小を 1.5 cm にする（足首・膝は 2 cm のまま。2026-12-09）
            Assert.That(RangeCalibration.MinRangeMeters(BodySite.RightShoulder), Is.EqualTo(0.015f).Within(Tol));
            Assert.That(RangeCalibration.MinRangeMeters(BodySite.LeftShoulder), Is.EqualTo(0.015f).Within(Tol));
            Assert.That(RangeCalibration.MinRangeMeters(BodySite.RightAnkle), Is.EqualTo(RangeCalibration.DefaultMinRangeMeters).Within(Tol));
            Assert.That(RangeCalibration.MinRangeMeters(BodySite.RightKnee), Is.EqualTo(RangeCalibration.DefaultMinRangeMeters).Within(Tol));

            var range = Shoulder(-0.016f);
            Assert.That(RangeCalibration.Validate(range, AxisMapping.Identity, RangeCalibration.MinRangeMeters(range.site), out string error), Is.True, error);
            Assert.That(RangeCalibration.Validate(range, AxisMapping.Identity, RangeCalibration.DefaultMinRangeMeters, out error), Is.False, "2 cm では足りない");

            range = Shoulder(-0.014f);
            Assert.That(RangeCalibration.Validate(range, AxisMapping.Identity, RangeCalibration.MinRangeMeters(range.site), out error), Is.False, "1.5 cm より小さい");
            StringAssert.Contains("下げる", error);
        }

        [Test]
        public void Validate_RejectsBothEndsOnSameSide()
        {
            // 両側の軸（肩の上下）で、すくめる・下げるが楽な姿勢から同じ向きに動いている
            var range = new SiteRange
            {
                site = BodySite.RightShoulder,
                poses = new List<RangePoseRecord>
                {
                    new RangePoseRecord("shoulder_rest", InputChannels.Zero),
                    new RangePoseRecord("shoulder_up", new InputChannels(new Vector3(0f, 0.06f, 0f), Vector3.zero)),
                    new RangePoseRecord("shoulder_down", new InputChannels(new Vector3(0f, 0.03f, 0f), Vector3.zero)),
                    new RangePoseRecord("shoulder_forward", new InputChannels(new Vector3(0f, 0f, 0.05f), Vector3.zero)),
                    new RangePoseRecord("shoulder_back", new InputChannels(new Vector3(0f, 0f, -0.04f), Vector3.zero)),
                },
            };
            Assert.That(RangeCalibration.Validate(range, AxisMapping.Identity, RangeCalibration.DefaultMinRangeMeters, out string error), Is.False);
            StringAssert.Contains("上下", error);
        }

        [Test]
        public void Validate_RejectsMissingPose()
        {
            var range = TypicalAnkle();
            range.poses.RemoveAt(2);
            Assert.That(RangeCalibration.Validate(range, AxisMapping.Identity, RangeCalibration.DefaultMinRangeMeters, out string error), Is.False);
            StringAssert.Contains("横へ45°開く", error);
        }

        // ---- 左右の反転 ----

        [Test]
        public void Mirror_LeftLimbSwapsRightEnds()
        {
            var left = RangeCalibration.Axes(TypicalAnkle(), AxisMapping.Identity.Mirrored(), true);

            // 右の足首を右へ振った（+12 cm）のを鏡に写すと、左の足首を左へ振った動き（−12 cm）で、左の追加肢の低い端。
            // 正面（楽な姿勢）は左の追加肢では右（高い）の端
            Assert.That(left[0].oneSided, Is.True);
            Assert.That(left[0].neutralEnd, Is.EqualTo(RangeEnd.High));
            Assert.That(left[0].uLow, Is.EqualTo(-0.12f).Within(Tol));
            Assert.That(left[0].uHigh, Is.EqualTo(0f).Within(Tol));
            Assert.That(left[1].uHigh, Is.EqualTo(0.2f).Within(Tol));
            Assert.That(left[2].uHigh, Is.EqualTo(0.3f).Within(Tol));
            Assert.That(left[1].oneSided && left[2].oneSided, Is.True);
        }

        [Test]
        public void Gains_AnkleRightTurnReachesRightEdge_LeftLimbMirrors()
        {
            // ターゲット（手首の位置）の x は −0.2〜+0.2。休めの手先は、右の追加肢では左の端の外、左の追加肢では右の端の外
            var targets = new List<Vector3> { new Vector3(-0.2f, 0f, 0.3f), new Vector3(0.2f, 0.2f, 0.5f) };
            const float reach = RangeGains.DefaultReachFraction, margin = RangeGains.DefaultRestOutsideMargin;

            float near = RangeGains.EndSlack(reach), far = 1f - near;
            var right = RangeGains.Compute(RangeCalibration.Axes(TypicalAnkle(), AxisMapping.Identity, false), Vector3.zero, targets, reach, margin);
            Assert.That(right.IsCalibrated(0), Is.True);
            Assert.That(right.Apply(Vector3.zero, Vector3.zero, 1f).x, Is.LessThan(-0.2f - margin * 0.4f), "正面＝左の端の外");
            Assert.That(right.Apply(Vector3.zero, new Vector3(near * 0.12f, 0f, 0f), 1f).x, Is.EqualTo(-0.2f).Within(Tol), "右へ45°の 10% で左の端（正面へ戻しきらなくても届く）");
            Assert.That(right.Apply(Vector3.zero, new Vector3(far * 0.12f, 0f, 0f), 1f).x, Is.EqualTo(0.2f).Within(Tol), "右へ45°の 90%（両端に 10% ずつ余裕）で右の端");

            var left = RangeGains.Compute(RangeCalibration.Axes(TypicalAnkle(), AxisMapping.Identity.Mirrored(), true), Vector3.zero, targets, reach, margin);
            Assert.That(left.Apply(Vector3.zero, Vector3.zero, 1f).x, Is.GreaterThan(0.2f + margin * 0.4f), "正面＝右の端の外");
            Assert.That(left.Apply(Vector3.zero, new Vector3(near * -0.12f, 0f, 0f), 1f).x, Is.EqualTo(0.2f).Within(Tol), "左へ45°の 10% で右の端");
            Assert.That(left.Apply(Vector3.zero, new Vector3(far * -0.12f, 0f, 0f), 1f).x, Is.EqualTo(-0.2f).Within(Tol), "左へ45°の 90% で左の端");
        }

        [Test]
        public void Mirror_MatchesMirroredMappingForRotationChannels()
        {
            // 右ひねり（TwistRight）で右へ動かす型：右の部位を右へひねった値を鏡に写すと、左の型では左へ（負）
            var mapping = new AxisMapping(new ChannelAssignment(InputChannel.TwistRight), default, default, 0.3f);
            var right = new InputChannels(Vector3.zero, new Vector3(0f, 0.5f, 0f));
            float uRight = mapping.Apply(right).x;
            float uLeft = mapping.Mirrored().Apply(RangeCalibration.Mirror(right)).x;
            Assert.That(uRight, Is.EqualTo(0.15f).Within(Tol));
            Assert.That(uLeft, Is.EqualTo(-uRight).Within(Tol));
        }

        // ---- 進行 ----

        [Test]
        public void Run_RecordsNeutralAsZeroAndCanGoBack()
        {
            var run = new RangeCalibrationRun();
            Assert.That(run.Begin(BodySite.LeftAnkle), Is.True);
            Assert.That(run.Site, Is.EqualTo(BodySite.RightAnkle), "左の部位でも右として記録する");
            Assert.That(run.Current.neutral, Is.True);

            run.Capture(new InputChannels(new Vector3(0.3f, 0.3f, 0.3f), Vector3.one));
            Assert.That(run.Records[0].translation, Is.EqualTo(Vector3.zero), "楽な姿勢は 0");
            run.Capture(new InputChannels(new Vector3(0f, 0.5f, 0.5f), Vector3.zero));
            Assert.That(run.Back(), Is.True);
            Assert.That(run.Current.id, Is.EqualTo("ankle_extend"));
            Assert.That(run.Records.Count, Is.EqualTo(1));
            run.Capture(new InputChannels(new Vector3(0f, 0.2f, 0.3f), Vector3.zero));
            Assert.That(run.Build("x"), Is.Null, "終わるまで作らない");
            run.Capture(new InputChannels(new Vector3(0.12f, 0f, 0f), Vector3.zero));
            Assert.That(run.IsComplete, Is.True);

            var range = run.Build("2026-12-02T10:00:00");
            Assert.That(range.poses.Count, Is.EqualTo(3));
            Assert.That(range.Find("ankle_extend").translation.y, Is.EqualTo(0.2f).Within(Tol));
            Assert.That(range.Find("ankle_right").translation.x, Is.EqualTo(0.12f).Within(Tol));
            run.Finish();
            Assert.That(run.IsActive, Is.False);
        }

        // 膝の「すねを振る」型：前 ← 前へ傾ける×(−1)、てこ 0.3 m
        static AxisMapping KneeShin => new AxisMapping(
            new ChannelAssignment(InputChannel.MoveRight),
            new ChannelAssignment(InputChannel.MoveUp),
            new ChannelAssignment(InputChannel.TiltForward, -1f), 0.3f);

        [Test]
        public void Recipes_KneeForwardPoseDependsOnMapping()
        {
            // 並進の型（トラッカーを腿に付ける）では膝を伸ばしても腿は動かないので、膝を前へ出す。すねを振る型は膝を伸ばす（2026-12-03）
            var translate = RangeRecipes.For(BodySite.RightKnee, AxisMapping.Identity).Select(p => p.id).ToArray();
            Assert.That(translate, Is.EqualTo(new[] { "knee_down", "knee_forward", "knee_raise", "knee_right" }));
            var shin = RangeRecipes.For(BodySite.LeftKnee, KneeShin.Mirrored()).Select(p => p.id).ToArray();
            Assert.That(shin, Is.EqualTo(new[] { "knee_down", "knee_extend", "knee_raise", "knee_right" }), "左の追加肢（鏡に写した型）でも同じ");
            Assert.That(RangeRecipes.For(BodySite.RightAnkle, KneeShin).Count, Is.EqualTo(RangeRecipes.For(BodySite.RightAnkle).Count), "足首は型によらない");

            var run = new RangeCalibrationRun();
            Assert.That(run.Begin(BodySite.RightKnee, AxisMapping.Identity), Is.True);
            Assert.That(run.Poses.Select(p => p.id), Does.Contain("knee_forward").And.Not.Contain("knee_extend"));
        }

        [Test]
        public void Axes_KneeWithTranslate_UsesKneeForward()
        {
            var range = new SiteRange
            {
                site = BodySite.RightKnee,
                poses = new List<RangePoseRecord>
                {
                    new RangePoseRecord("knee_down", InputChannels.Zero),
                    new RangePoseRecord("knee_raise", new InputChannels(new Vector3(0f, 0.15f, 0f), Vector3.zero)),
                    new RangePoseRecord("knee_forward", new InputChannels(new Vector3(0f, 0.02f, 0.09f), Vector3.zero)),
                    new RangePoseRecord("knee_right", new InputChannels(new Vector3(0.2f, 0f, 0f), Vector3.zero)),
                },
            };
            var axes = RangeCalibration.Axes(range, AxisMapping.Identity, false);
            Assert.That(axes[2].calibrated && axes[2].oneSided, Is.True);
            Assert.That(axes[2].uHigh, Is.EqualTo(0.09f).Within(Tol));
            Assert.That(axes[2].highPose, Is.EqualTo("膝を前へ出す"));
            Assert.That(RangeCalibration.Validate(range, AxisMapping.Identity, RangeCalibration.DefaultMinRangeMeters, out string error), Is.True, error);

            // 型をすねを振るに変えたら、膝を前へ出した記録は使わず、膝を伸ばすを測り直してもらう
            Assert.That(RangeCalibration.Axes(range, KneeShin, false)[2].calibrated, Is.False);
            Assert.That(RangeCalibration.Validate(range, KneeShin, RangeCalibration.DefaultMinRangeMeters, out error), Is.False);
            StringAssert.Contains("膝を伸ばす", error);
        }

        [Test]
        public void Recipes_AnkleAndKnee_ShareKneeBendWithForward()
        {
            // 足首・膝は、楽な姿勢が「膝を曲げて座る」、すぐ次の膝を伸ばす姿勢が「膝を伸ばす」を兼ねる（膝の曲げ伸ばしは1回。2026-12-03）。
            // 前の向きを決めてから残りの姿勢を記録するので、膝を伸ばす姿勢は2つ目
            Assert.That(RangeRecipes.SharesForward(BodySite.RightAnkle) && RangeRecipes.SharesForward(BodySite.LeftKnee), Is.True);
            Assert.That(RangeRecipes.SharesForward(BodySite.RightShoulder), Is.False, "肩は前の向きを別に測る");
            foreach (var site in new[] { BodySite.RightAnkle, BodySite.RightKnee })
            foreach (var mapping in new[] { AxisMapping.Identity, KneeShin, KneeBend })
            {
                var poses = RangeRecipes.For(site, mapping, true);
                Assert.That(poses[0].neutral && poses[0].forwardRole == ForwardPoseRole.Bent, Is.True, $"{site}：楽な姿勢が膝を曲げて座る");
                Assert.That(poses[1].forwardRole, Is.EqualTo(ForwardPoseRole.Extended), $"{site}：2つ目が膝を伸ばす");
                Assert.That(poses.Count(p => p.forwardRole == ForwardPoseRole.Extended), Is.EqualTo(1), $"{site}：膝を伸ばすのは1回");
            }

            // 並進の型の膝は、可動域では膝を前へ出すので、前の向きを測るときだけ膝を伸ばしてもらう（可動域の端は決めない）
            var withForward = RangeRecipes.For(BodySite.RightKnee, AxisMapping.Identity, true).Select(p => p.id).ToArray();
            Assert.That(withForward, Is.EqualTo(new[] { "knee_down", "knee_extend_front", "knee_forward", "knee_raise", "knee_right" }));
            Assert.That(RangeRecipes.For(BodySite.RightKnee, AxisMapping.Identity).Select(p => p.id), Does.Not.Contain("knee_extend_front"),
                "前の向きを測らなければ（足首のトラッカーがない）入れない");
            Assert.That(RangeRecipes.For(BodySite.RightKnee, KneeBend, true).Select(p => p.id), Does.Not.Contain("knee_extend_front"));

            // 前の向きを測るためだけの姿勢の記録があっても、可動域はほかの姿勢で決まる
            var run = new RangeCalibrationRun();
            Assert.That(run.Begin(BodySite.RightKnee, AxisMapping.Identity, true), Is.True);
            run.Capture(InputChannels.Zero);
            run.Capture(new InputChannels(new Vector3(0f, 0.01f, 0.01f), Vector3.zero));
            run.Capture(new InputChannels(new Vector3(0f, 0.02f, 0.09f), Vector3.zero));
            run.Capture(new InputChannels(new Vector3(0f, 0.15f, 0f), Vector3.zero));
            run.Capture(new InputChannels(new Vector3(0.2f, 0f, 0f), Vector3.zero));
            var range = run.Build("2026-12-03T20:00:00");
            Assert.That(range, Is.Not.Null);
            Assert.That(RangeCalibration.Validate(range, AxisMapping.Identity, RangeCalibration.DefaultMinRangeMeters, out string error), Is.True, error);
            Assert.That(RangeCalibration.Axes(range, AxisMapping.Identity, false)[2].uHigh, Is.EqualTo(0.09f).Within(Tol), "前後は膝を前へ出す");
        }

        // 膝の「曲げ伸ばしで前後」の型：前 ← 膝を伸ばす（膝と足首の2点、2026-12-03）
        static AxisMapping KneeBend => new AxisMapping(
            new ChannelAssignment(InputChannel.MoveRight),
            new ChannelAssignment(InputChannel.MoveUp),
            new ChannelAssignment(InputChannel.ExtendKnee), 0.3f);

        [Test]
        public void Axes_KneeBend_UsesKneeExtendWithExtension()
        {
            var poses = RangeRecipes.For(BodySite.RightKnee, KneeBend).Select(p => p.id).ToArray();
            Assert.That(poses, Is.EqualTo(new[] { "knee_down", "knee_extend", "knee_raise", "knee_right" }));

            var range = new SiteRange
            {
                site = BodySite.RightKnee,
                poses = new List<RangePoseRecord>
                {
                    new RangePoseRecord("knee_down", InputChannels.Zero),
                    new RangePoseRecord("knee_raise", new InputChannels(new Vector3(0f, 0.15f, 0f), Vector3.zero)),
                    // 膝を伸ばしても腿のトラッカーはほとんど動かないが、曲げ伸ばし（1.2 rad）で測れる
                    new RangePoseRecord("knee_extend", new InputChannels(new Vector3(0f, 0.005f, 0.01f), new Vector3(0.05f, 0f, 0f), 1.2f)),
                    new RangePoseRecord("knee_right", new InputChannels(new Vector3(0.2f, 0f, 0f), Vector3.zero)),
                },
            };
            var axes = RangeCalibration.Axes(range, KneeBend, false);
            Assert.That(axes[2].calibrated && axes[2].oneSided, Is.True);
            Assert.That(axes[2].neutralEnd, Is.EqualTo(RangeEnd.Low), "楽な姿勢（膝を曲げて座る）が手前の端");
            Assert.That(axes[2].uHigh, Is.EqualTo(1.2f * 0.3f).Within(Tol), "伸ばした姿勢が奥の端");
            Assert.That(RangeCalibration.Validate(range, KneeBend, RangeCalibration.DefaultMinRangeMeters, out string error), Is.True, error);

            // 左の追加肢（鏡に写した型と記録）でも、曲げ伸ばしの向きは変わらない
            var left = RangeCalibration.Axes(range, KneeBend.Mirrored(), true);
            Assert.That(left[2].uHigh, Is.EqualTo(1.2f * 0.3f).Within(Tol));
            Assert.That(RangeCalibration.Mirror(new InputChannels(Vector3.zero, Vector3.zero, 0.7f)).kneeExtension, Is.EqualTo(0.7f));

            // 曲げ伸ばしを測る前の記録（並進の型で測ったもの）は使えない
            var old = new SiteRange { site = BodySite.RightKnee, poses = new List<RangePoseRecord>(range.poses) };
            old.poses[2] = new RangePoseRecord("knee_extend", new InputChannels(new Vector3(0f, 0.005f, 0.01f), Vector3.zero));
            Assert.That(RangeCalibration.Validate(old, KneeBend, RangeCalibration.DefaultMinRangeMeters, out error), Is.False);
            StringAssert.Contains("膝を伸ばす", error);
        }

        [Test]
        public void PoseRecord_KeepsKneeExtensionThroughJson()
        {
            var record = new RangePoseRecord("knee_extend", new InputChannels(Vector3.zero, Vector3.zero, 1.1f));
            var copy = JsonUtility.FromJson<RangePoseRecord>(JsonUtility.ToJson(record));
            Assert.That(copy.Channels.kneeExtension, Is.EqualTo(1.1f));
        }

        [Test]
        public void Run_DoesNotStartForElbow()
        {
            var run = new RangeCalibrationRun();
            Assert.That(run.Begin(BodySite.RightElbow), Is.False);
            Assert.That(run.IsActive, Is.False);
        }

        // ---- 保存 ----

        [Test]
        public void Store_JsonRoundTrip()
        {
            var ankle = TypicalAnkle();
            ankle.measuredAt = "2026-12-02T10:00:00";
            string json = RangeCalibrationStore.ToJson("P01", new[] { ankle });
            var loaded = RangeCalibrationStore.FromJson(json);

            Assert.That(loaded.Count, Is.EqualTo(1));
            Assert.That(loaded[0].site, Is.EqualTo(BodySite.RightAnkle));
            Assert.That(loaded[0].measuredAt, Is.EqualTo("2026-12-02T10:00:00"));
            Assert.That(loaded[0].poses.Count, Is.EqualTo(3));
            Assert.That(loaded[0].Find("ankle_extend").translation.z, Is.EqualTo(0.3f).Within(Tol));
            Assert.That(RangeCalibrationStore.FromJson(""), Is.Empty);
        }

        [Test]
        public void Store_PathUsesSanitizedParticipantId()
        {
            StringAssert.EndsWith("P_01.json", RangeCalibrationStore.PathFor("P 01"));
            Assert.That(RangeCalibrationStore.PathFor("  "), Is.Null);
        }
    }
}
