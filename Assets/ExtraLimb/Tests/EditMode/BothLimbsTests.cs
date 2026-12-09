using System.Collections.Generic;
using System.Linq;
using ExtraLimb.Core;
using ExtraLimb.Experiment;
using NUnit.Framework;
using UnityEngine;

namespace ExtraLimb.Tests.EditMode
{
    /// <summary>
    /// 追加肢を左右2本とも使う（2026-12-09）：トラッカー6台（左右の肩・膝・足首）での付け方、左右別々の可動域、
    /// ターゲットの左右の受け持ち。
    /// </summary>
    public class BothLimbsTests
    {
        const float Tol = 1e-4f;

        static readonly List<ConditionSequence.Option> AttachPoints = new List<ConditionSequence.Option>
        {
            new ConditionSequence.Option("shoulder_top", "肩の上"),
            new ConditionSequence.Option("flank", "脇腹"),
            new ConditionSequence.Option("head", "頭部"),
        };

        static ConditionPlan Plan(string id, params BodySite[] sites) =>
            ConditionSequence.Build(id, AttachPoints, sites, site => new List<ConditionSequence.Option> { new ConditionSequence.Option("m", "型") });

        static readonly BodySite[] ThreeSites = { BodySite.RightAnkle, BodySite.RightKnee, BodySite.RightShoulder };

        // ---- 条件とトラッカーの組 ----

        [Test]
        public void ThreeSites_MakeNineConditionsInThreeBlocks_WithSixLatinRows()
        {
            var plan = Plan("P01", ThreeSites);
            Assert.That(plan.Count, Is.EqualTo(9));
            Assert.That(plan.BlockCount, Is.EqualTo(3));
            Assert.That(plan.latinRowCount, Is.EqualTo(6), "奇数の3部位のつり合いの取れたラテン方格は6通り");
        }

        [Test]
        public void SixTrackers_CoverAllSitesInOneGroup()
        {
            var plan = Plan("P01", ThreeSites);
            var groups = ConditionRunner.TrackerGroups(plan, 6);
            Assert.That(groups.Count, Is.EqualTo(1), "6台なら付け替えない");
            Assert.That(groups[0], Is.EqualTo(new[] { 0, 1, 2 }));
        }

        [Test]
        public void FourTrackers_WithFourSites_SwapAfterTwoBlocks()
        {
            var plan = Plan("P01", BodySite.RightAnkle, BodySite.RightKnee, BodySite.RightShoulder, BodySite.RightElbow);
            var groups = ConditionRunner.TrackerGroups(plan, 4);
            Assert.That(groups.Count, Is.EqualTo(2), "4台で4部位なら、今までどおり前半2ブロックと後半2ブロック");
            Assert.That(groups[0], Is.EqualTo(new[] { 0, 1 }));
            Assert.That(groups[1], Is.EqualTo(new[] { 2, 3 }));
        }

        // ---- 可動域を左右別々に測る ----

        [Test]
        public void RangeRun_BothSides_MeasuresRestOnce_ThenRight_ThenLeft()
        {
            var run = new RangeCalibrationRun();
            Assert.That(run.Begin(BodySite.RightShoulder, AxisMapping.Identity, false, bothSides: true), Is.True);
            var steps = run.Steps.Select(s => (s.pose.id, s.side)).ToList();
            Assert.That(steps[0], Is.EqualTo(("shoulder_rest", RangeSide.Both)));
            Assert.That(steps.Skip(1).Take(4).All(s => s.side == RangeSide.Right), Is.True);
            Assert.That(steps.Skip(5).Take(4).All(s => s.side == RangeSide.Left), Is.True);
            Assert.That(run.Count, Is.EqualTo(9));

            // 右の記録は右の値、左の記録は左の値だけ
            var r = new InputChannels(new Vector3(0f, 0.05f, 0f), Vector3.zero);
            var l = new InputChannels(new Vector3(0f, 0.03f, 0f), Vector3.zero);
            run.Capture(r, l);                                   // 楽な姿勢：両方 0
            for (int i = 0; i < 4; i++) run.Capture(r, l);        // 右
            for (int i = 0; i < 4; i++) run.Capture(r, l);        // 左
            var right = run.Build("t");
            var left = run.BuildLeft("t");
            Assert.That(right.site, Is.EqualTo(BodySite.RightShoulder));
            Assert.That(left.site, Is.EqualTo(BodySite.LeftShoulder));
            Assert.That(right.poses.Count, Is.EqualTo(5));
            Assert.That(left.poses.Count, Is.EqualTo(5));
            Assert.That(right.Find("shoulder_up").translation.y, Is.EqualTo(0.05f).Within(Tol));
            Assert.That(left.Find("shoulder_up").translation.y, Is.EqualTo(0.03f).Within(Tol));
            Assert.That(left.Find("shoulder_rest").translation, Is.EqualTo(Vector3.zero));
        }

        [Test]
        public void RangeRun_BothSides_ExtendsBothLegsTogether()
        {
            // 足首：楽な姿勢と「足を伸ばす」（前の向きも測る）は両脚で、「横へ45°開く」だけ片側ずつ
            var run = new RangeCalibrationRun();
            Assert.That(run.Begin(BodySite.RightAnkle, AxisMapping.Identity, true, bothSides: true), Is.True);
            var steps = run.Steps.Select(s => (s.pose.id, s.side)).ToList();
            Assert.That(steps, Is.EqualTo(new[]
            {
                ("ankle_down", RangeSide.Both), ("ankle_extend", RangeSide.Both), ("ankle_right", RangeSide.Right), ("ankle_right", RangeSide.Left),
            }));
        }

        [Test]
        public void RangeRun_RightOnly_KeepsOldBehaviour()
        {
            var run = new RangeCalibrationRun();
            Assert.That(run.Begin(BodySite.RightAnkle), Is.True);
            Assert.That(run.BothSides, Is.False);
            Assert.That(run.Steps.All(s => s.side == RangeSide.Right), Is.True);
            run.Capture(InputChannels.Zero);
            run.Capture(new InputChannels(new Vector3(0f, 0.2f, 0.3f), Vector3.zero));
            run.Capture(new InputChannels(new Vector3(0.12f, 0f, 0f), Vector3.zero));
            Assert.That(run.Build("t"), Is.Not.Null);
            Assert.That(run.BuildLeft("t"), Is.Null, "右だけなら左は作らない");
        }

        [Test]
        public void PromptFor_NamesTheSide()
        {
            var shrug = RangeRecipes.For(BodySite.RightShoulder).First(p => p.id == "shoulder_up");
            Assert.That(RangeRecipes.PromptFor(shrug, RangeSide.Right), Is.EqualTo("右肩をできるだけ上へすくめてください"));
            Assert.That(RangeRecipes.PromptFor(shrug, RangeSide.Left), Is.EqualTo("左肩をできるだけ上へすくめてください"));
            Assert.That(RangeRecipes.PromptFor(shrug, RangeSide.Both), Is.EqualTo(shrug.prompt));
            var open = RangeRecipes.For(BodySite.RightAnkle).First(p => p.id == "ankle_right");
            Assert.That(RangeRecipes.PromptFor(open, RangeSide.Left), Is.EqualTo("足を床につけたまま、左脚を左へ45°くらい開いてください"));
            Assert.That(RangeRecipes.NameFor(open, RangeSide.Right), Is.EqualTo("右：横へ45°開く"));
        }

        [Test]
        public void Axes_LeftMeasuredRange_FlipsTheLateralEnds()
        {
            // 左足首：外（左）へ開くと x が負。左の追加肢の型（並進は鏡に写しても同じ）で、左右の軸は高い側が楽な姿勢の片側の軸になる
            var left = new SiteRange
            {
                site = BodySite.LeftAnkle,
                poses = new List<RangePoseRecord>
                {
                    new RangePoseRecord("ankle_down", InputChannels.Zero),
                    new RangePoseRecord("ankle_extend", new InputChannels(new Vector3(0f, 0.2f, 0.3f), Vector3.zero)),
                    new RangePoseRecord("ankle_right", new InputChannels(new Vector3(-0.12f, 0f, 0f), Vector3.zero)),
                },
            };
            var mapping = AxisMapping.Identity.Mirrored();
            var axes = RangeCalibration.Axes(left, mapping, false);
            Assert.That(axes[0].calibrated && axes[0].oneSided, Is.True);
            Assert.That(axes[0].neutralEnd, Is.EqualTo(RangeEnd.High), "左の追加肢では楽な姿勢が右（内側）の端");
            Assert.That(axes[0].uLow, Is.EqualTo(-0.12f).Within(Tol));
            Assert.That(RangeCalibration.Validate(left, mapping, RangeCalibration.MinRangeMeters(left.site), out string error), Is.True, error);

            // 同じ動きを右で測って鏡に写したもの（今までの左）と同じ可動域になる
            var right = new SiteRange
            {
                site = BodySite.RightAnkle,
                poses = new List<RangePoseRecord>
                {
                    new RangePoseRecord("ankle_down", InputChannels.Zero),
                    new RangePoseRecord("ankle_extend", new InputChannels(new Vector3(0f, 0.2f, 0.3f), Vector3.zero)),
                    new RangePoseRecord("ankle_right", new InputChannels(new Vector3(0.12f, 0f, 0f), Vector3.zero)),
                },
            };
            var mirrored = RangeCalibration.Axes(right, mapping, true);
            for (int axis = 0; axis < 3; axis++)
            {
                Assert.That(mirrored[axis].neutralEnd, Is.EqualTo(axes[axis].neutralEnd), $"軸 {axis}");
                Assert.That(mirrored[axis].uLow, Is.EqualTo(axes[axis].uLow).Within(Tol), $"軸 {axis}");
                Assert.That(mirrored[axis].uHigh, Is.EqualTo(axes[axis].uHigh).Within(Tol), $"軸 {axis}");
            }
        }

        // ---- ターゲットの左右の受け持ち ----

        // 正中 x=0 の円（半径 0.4、8か所）
        static List<Vector3> Ring()
        {
            var list = new List<Vector3>();
            for (int k = 0; k < 8; k++)
            {
                float angle = Mathf.PI * 0.5f - k * Mathf.PI / 4f;
                list.Add(new Vector3(0.4f * Mathf.Cos(angle), 1f + 0.4f * Mathf.Sin(angle), 0.5f));
            }
            return list;
        }

        [Test]
        public void SideTargets_KeepOwnSideAndCenter_WithOverlap()
        {
            var ring = Ring();
            var right = RangeGains.SideTargets(ring, new Vector3(0f, 1f, 0.5f), Vector3.right, left: false, overlap: 0.05f);
            // 右側の3つ（右上・右・右下）＋真ん中の2つ（上・下）＋真ん中を左へ 5 cm ずらした2点
            Assert.That(right.Count, Is.EqualTo(7));
            Assert.That(right.Min(t => t.x), Is.EqualTo(-0.05f).Within(Tol), "内側の端は正中から 5 cm 左");
            Assert.That(right.Max(t => t.x), Is.EqualTo(0.4f).Within(Tol));
            Assert.That(right.Min(t => t.y), Is.EqualTo(0.6f).Within(Tol), "上下の範囲は全部のときと同じ");
            Assert.That(right.Max(t => t.y), Is.EqualTo(1.4f).Within(Tol));

            var left = RangeGains.SideTargets(ring, new Vector3(0f, 1f, 0.5f), Vector3.right, left: true, overlap: 0.05f);
            Assert.That(left.Count, Is.EqualTo(7));
            Assert.That(left.Max(t => t.x), Is.EqualTo(0.05f).Within(Tol));
            Assert.That(left.Min(t => t.x), Is.EqualTo(-0.4f).Within(Tol));

            var noOverlap = RangeGains.SideTargets(ring, new Vector3(0f, 1f, 0.5f), Vector3.right, left: false, overlap: 0f);
            Assert.That(noOverlap.Count, Is.EqualTo(5));
        }

        [Test]
        public void SideTargets_OneSidedLateralAxis_RestsNearTheCenter()
        {
            // 足首の左右（楽な姿勢が内側の端の片側の軸）：全部を受け持つと楽な姿勢の手先は反対側の端の外、受け持てば正中の少し先
            var axes = new RangeAxis[3];
            axes[0] = new RangeAxis { calibrated = true, oneSided = true, neutralEnd = RangeEnd.Low, uLow = 0f, uHigh = 0.12f };
            var ring = Ring();
            var all = RangeGains.Compute(axes, Vector3.zero, ring, 0.8f, 0.05f);
            var side = RangeGains.Compute(axes, Vector3.zero, RangeGains.SideTargets(ring, new Vector3(0f, 1f, 0.5f), Vector3.right, false, 0.05f), 0.8f, 0.05f);
            Assert.That(all.restOffset.x, Is.LessThan(-0.4f), "全部を受け持つと、右の追加肢の休めの手先は左端より外");
            Assert.That(side.restOffset.x, Is.GreaterThan(-0.15f).And.LessThan(-0.05f), "受け持てば、正中から 5 cm 先より少し外");
            Assert.That(side.gainPositive.x, Is.LessThan(all.gainPositive.x), "受け持つ範囲が狭い分ゲインが小さい");
        }
    }
}
