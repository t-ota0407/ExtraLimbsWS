using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace ExtraLimb.Core
{
    /// <summary>可動域の端（手先の軸の低い側＝左・下・手前、高い側＝右・上・奥）。</summary>
    public enum RangeEnd
    {
        Low = 0,
        High = 1,
    }

    /// <summary>姿勢が決める、手先の軸（0=右、1=上、2=前）の端。</summary>
    [Serializable]
    public struct RangeEndEffect
    {
        public int axis;
        public RangeEnd end;

        public RangeEndEffect(int axis, RangeEnd end)
        {
            this.axis = axis;
            this.end = end;
        }
    }

    /// <summary>その姿勢を測るマッピングの型（2026-12-03）。</summary>
    public enum RangePoseCondition
    {
        /// <summary>どの型でも測る。</summary>
        Always = 0,

        /// <summary>手先の前後が入力の並進（前へ動かすなど）の型だけ。</summary>
        ForwardByTranslation = 1,

        /// <summary>手先の前後が入力の角度（すねの傾き、膝の曲げ伸ばしなど）の型だけ。</summary>
        ForwardByRotation = 2,
    }

    /// <summary>
    /// 可動域の姿勢を、すねの振りで前の向きを測る姿勢としても使うか（2026-12-03）。足首・膝では、楽な姿勢（座って足を床につける）が
    /// 「膝を曲げて座る」、膝を伸ばす姿勢が「膝を伸ばす」を兼ねる（膝の曲げ伸ばしを2回しない）。
    /// </summary>
    public enum ForwardPoseRole
    {
        None = 0,

        /// <summary>膝を曲げて座る（足首の位置を覚える）。</summary>
        Bent = 1,

        /// <summary>膝を伸ばす（ここで前の向きを求めてから、可動域の値を記録する）。</summary>
        Extended = 2,
    }

    /// <summary>
    /// 可動域の姿勢を測る側（2026-12-09）。左右を別々に測るとき、楽な姿勢と前の向きを兼ねる姿勢（膝を曲げて座る・膝を伸ばす）は
    /// 両側を一度に（Both）、ほかの姿勢は右の姿勢をすべて測ってから左を測る。
    /// </summary>
    public enum RangeSide
    {
        Right = 0,
        Left = 1,
        Both = 2,
    }

    /// <summary>可動域のキャリブレーションの1歩（姿勢と、測る側）。</summary>
    public readonly struct RangeStep
    {
        public readonly RangePose pose;
        public readonly RangeSide side;

        public RangeStep(RangePose pose, RangeSide side)
        {
            this.pose = pose;
            this.side = side;
        }

        public bool RecordsRight => side != RangeSide.Left;
        public bool RecordsLeft => side != RangeSide.Right;
    }

    /// <summary>可動域を測る姿勢の1つ。</summary>
    public sealed class RangePose
    {
        /// <summary>記録に使うID。</summary>
        public readonly string id;

        /// <summary>実験者向けの短い名前（「足を伸ばす」）。</summary>
        public readonly string name;

        /// <summary>参加者（HMD）への案内。</summary>
        public readonly string prompt;

        /// <summary>楽な姿勢（ここで Re-center し、変位 0 とする）か。</summary>
        public readonly bool neutral;

        /// <summary>この姿勢で決める端。</summary>
        public readonly RangeEndEffect[] ends;

        /// <summary>この姿勢を測る型。</summary>
        public readonly RangePoseCondition condition;

        /// <summary>すねの振りで前の向きを測る姿勢を兼ねるか。</summary>
        public readonly ForwardPoseRole forwardRole;

        public RangePose(string id, string name, string prompt, bool neutral, params RangeEndEffect[] ends)
            : this(id, name, prompt, neutral, RangePoseCondition.Always, ForwardPoseRole.None, ends)
        {
        }

        public RangePose(string id, string name, string prompt, bool neutral, RangePoseCondition condition, params RangeEndEffect[] ends)
            : this(id, name, prompt, neutral, condition, ForwardPoseRole.None, ends)
        {
        }

        public RangePose(string id, string name, string prompt, bool neutral, RangePoseCondition condition, ForwardPoseRole forwardRole,
            params RangeEndEffect[] ends)
        {
            this.id = id;
            this.name = name;
            this.prompt = prompt;
            this.neutral = neutral;
            this.condition = condition;
            this.forwardRole = forwardRole;
            this.ends = ends ?? Array.Empty<RangeEndEffect>();
        }

        /// <summary>前の向きを測るためだけの姿勢か（可動域の端を決めない。前の向きを測るときだけ行う）。</summary>
        public bool ForwardOnly => !neutral && ends.Length == 0;

        /// <summary>
        /// 左右を別々に測るときも両側を一度に測る姿勢か（楽な姿勢と、すねの振りの前の向きを兼ねる・前の向きのためだけの姿勢。2026-12-09）。
        /// 前の向きは両脚を伸ばして測るので、膝を伸ばす姿勢は両脚で行う。
        /// </summary>
        public bool Bilateral => neutral || forwardRole != ForwardPoseRole.None || ForwardOnly;

        /// <summary>その型でこの姿勢を測るか。</summary>
        public bool AppliesTo(AxisMapping mapping)
        {
            bool forwardByRotation = mapping.forward.channel.IsRotation();
            switch (condition)
            {
                case RangePoseCondition.ForwardByTranslation: return !forwardByRotation;
                case RangePoseCondition.ForwardByRotation: return forwardByRotation;
                default: return true;
            }
        }
    }

    /// <summary>
    /// 部位ごとの可動域を測る姿勢の並び（2026-12-02）。右の部位で書く（左の部位で動かす左の追加肢は、右で測った値を鏡に写して使う）。
    /// 楽な姿勢（1つ目）がどちらかの端になる軸は「片側」で、手先の休めの位置をターゲットの範囲の端より少し外にずらす（RangeGains）。
    /// 足首・膝の左右は、正面（楽な姿勢）を左の端、足を床につけたまま脚を横（右）へ45°くらい開いた姿勢を右の端とする片側の軸
    /// （2026-12-03。左へ振る姿勢は測らない。案内は足首も膝も同じ）。
    /// 肘は測らない（今のゲインのまま）。肩の x（上体のひねり）も測らない。
    /// 足首・膝は、楽な姿勢と膝を伸ばす姿勢で、すねの振りによる前の向きも測る（ForwardPoseRole。2026-12-03）。
    /// 前の向きを決めてから残りの姿勢を記録するので、膝を伸ばす姿勢は楽な姿勢のすぐ後に置く。
    /// </summary>
    public static class RangeRecipes
    {
        const int X = 0, Y = 1, Z = 2;

        static readonly RangePose[] Ankle =
        {
            new RangePose("ankle_down", "足を下ろす（楽な姿勢）", "楽に座り、足先を正面に向けて、足を床に下ろしてください", true,
                RangePoseCondition.Always, ForwardPoseRole.Bent,
                new RangeEndEffect(X, RangeEnd.Low), new RangeEndEffect(Y, RangeEnd.Low), new RangeEndEffect(Z, RangeEnd.Low)),
            new RangePose("ankle_extend", "足を伸ばす", "膝を伸ばして、足を前へ伸ばしてください", false,
                RangePoseCondition.Always, ForwardPoseRole.Extended,
                new RangeEndEffect(Y, RangeEnd.High), new RangeEndEffect(Z, RangeEnd.High)),
            new RangePose("ankle_right", "横へ45°開く", "足を床につけたまま、脚を横へ45°くらい開いてください", false,
                new RangeEndEffect(X, RangeEnd.High)),
        };

        static readonly RangePose[] Knee =
        {
            new RangePose("knee_down", "足裏を床につける（楽な姿勢）", "楽に座り、膝を正面に向けて、足の裏を床につけてください", true,
                RangePoseCondition.Always, ForwardPoseRole.Bent,
                new RangeEndEffect(X, RangeEnd.Low), new RangeEndEffect(Y, RangeEnd.Low), new RangeEndEffect(Z, RangeEnd.Low)),
            // 前後は型で測る姿勢を変える（2026-12-03）。並進の型（トラッカーを腿に付ける）では、膝を伸ばしても腿は動かず
            // 2 cm に届かないので、膝そのものを前へ出す。曲げ伸ばしの型（膝と足首の2点）・すねを振る型（トラッカーをすねに付ける）は膝を伸ばす。
            // 並進の型でも、前の向きを測るときは膝を伸ばしてもらう（可動域の端は決めない）
            new RangePose("knee_extend_front", "膝を伸ばす（前の向き）", "膝を伸ばして、足を前へ伸ばしてください", false,
                RangePoseCondition.ForwardByTranslation, ForwardPoseRole.Extended),
            new RangePose("knee_extend", "膝を伸ばす", "膝を伸ばして、足を前へ伸ばしてください", false,
                RangePoseCondition.ForwardByRotation, ForwardPoseRole.Extended,
                new RangeEndEffect(Z, RangeEnd.High)),
            new RangePose("knee_forward", "膝を前へ出す", "足を床につけたまま、膝を前へ出してください", false, RangePoseCondition.ForwardByTranslation,
                new RangeEndEffect(Z, RangeEnd.High)),
            new RangePose("knee_raise", "膝を30°くらい上げる", "膝を30°くらい持ち上げてください", false,
                new RangeEndEffect(Y, RangeEnd.High)),
            new RangePose("knee_right", "横へ45°開く", "足を床につけたまま、脚を横へ45°くらい開いてください", false,
                new RangeEndEffect(X, RangeEnd.High)),
        };

        static readonly RangePose[] Shoulder =
        {
            new RangePose("shoulder_rest", "楽な姿勢", "楽に座り、肩の力を抜いてください", true),
            new RangePose("shoulder_up", "すくめる", "肩をできるだけ上へすくめてください", false,
                new RangeEndEffect(Y, RangeEnd.High)),
            new RangePose("shoulder_down", "下げる", "肩をできるだけ下げてください", false,
                new RangeEndEffect(Y, RangeEnd.Low)),
            new RangePose("shoulder_forward", "前へ出す", "肩をできるだけ前へ出してください", false,
                new RangeEndEffect(Z, RangeEnd.High)),
            new RangePose("shoulder_back", "後ろへ引く", "肩をできるだけ後ろへ引いてください", false,
                new RangeEndEffect(Z, RangeEnd.Low)),
        };

        /// <summary>
        /// 部位の姿勢の並び（左の部位は右と同じ）。測らない部位は空。型によって測る姿勢（RangePose.condition）も、
        /// 前の向きを測るためだけの姿勢（RangePose.ForwardOnly）も、すべて含む。
        /// </summary>
        public static IReadOnlyList<RangePose> For(BodySite site)
        {
            switch (BodySites.OnSide(site, left: false))
            {
                case BodySite.RightAnkle: return Ankle;
                case BodySite.RightKnee: return Knee;
                case BodySite.RightShoulder: return Shoulder;
                default: return Array.Empty<RangePose>();
            }
        }

        /// <summary>
        /// その型で測る、部位の姿勢の並び（膝の前後は、並進の型なら「膝を前へ出す」、曲げ伸ばし・すねを振る型なら「膝を伸ばす」）。
        /// 前の向きを測るためだけの姿勢は含まない（可動域の計算・検証の並び）。
        /// </summary>
        public static IReadOnlyList<RangePose> For(BodySite site, AxisMapping mapping) => For(site, mapping, false);

        /// <summary>
        /// その型で測る姿勢の並び。withForward が true なら、すねの振りで前の向きも測る並び
        /// （前の向きを測るためだけの姿勢も含む。並進の型の膝では「膝を伸ばす（前の向き）」）。
        /// </summary>
        public static IReadOnlyList<RangePose> For(BodySite site, AxisMapping mapping, bool withForward)
        {
            var all = For(site);
            var list = new List<RangePose>(all.Count);
            foreach (var pose in all)
                if (pose.AppliesTo(mapping) && (withForward || !pose.ForwardOnly)) list.Add(pose);
            return list;
        }

        /// <summary>その部位の可動域を測るか。</summary>
        public static bool Has(BodySite site) => For(site).Count > 0;

        // 片側ずつ測るときの案内（{0}＝右・左、{1}＝外向き＝右・左）。ほかの姿勢は「右：」「左：」を前に付ける
        static readonly Dictionary<string, string> SidePrompts = new Dictionary<string, string>
        {
            { "shoulder_up", "{0}肩をできるだけ上へすくめてください" },
            { "shoulder_down", "{0}肩をできるだけ下げてください" },
            { "shoulder_forward", "{0}肩をできるだけ前へ出してください" },
            { "shoulder_back", "{0}肩をできるだけ後ろへ引いてください" },
            { "ankle_right", "足を床につけたまま、{0}脚を{1}へ45°くらい開いてください" },
            { "knee_forward", "足を床につけたまま、{0}膝を前へ出してください" },
            { "knee_raise", "{0}膝を30°くらい持ち上げてください" },
            { "knee_right", "足を床につけたまま、{0}脚を{1}へ45°くらい開いてください" },
        };

        /// <summary>
        /// その側で測るときの HMD の案内（2026-12-09）。両側（Both）は姿勢の案内のまま。片側は「右肩を…」「左脚を左へ…」のように側を名指しする。
        /// </summary>
        public static string PromptFor(RangePose pose, RangeSide side)
        {
            if (pose == null) return "";
            if (side == RangeSide.Both) return pose.prompt;
            string name = side == RangeSide.Left ? "左" : "右";
            return SidePrompts.TryGetValue(pose.id, out var format)
                ? string.Format(CultureInfo.InvariantCulture, format, name, name)
                : $"{name}：{pose.prompt}";
        }

        /// <summary>その側で測るときの、実験者向けの名前（片側は「右：すくめる」）。</summary>
        public static string NameFor(RangePose pose, RangeSide side)
        {
            if (pose == null) return "";
            return side == RangeSide.Both ? pose.name : $"{(side == RangeSide.Left ? "左" : "右")}：{pose.name}";
        }

        /// <summary>
        /// その部位の可動域の姿勢で、すねの振りによる前の向きも測るか（足首・膝：楽な姿勢が「膝を曲げて座る」を兼ねる）。
        /// false なら、前の向きは可動域の姿勢の前に別に測る（肩）。
        /// </summary>
        public static bool SharesForward(BodySite site)
        {
            foreach (var pose in For(site))
                if (pose.forwardRole == ForwardPoseRole.Bent) return true;
            return false;
        }
    }

    /// <summary>1つの姿勢で記録した入力の6つの値（体の軸、Re-center からの変位）。</summary>
    [Serializable]
    public class RangePoseRecord
    {
        public string poseId;

        /// <summary>並進（m）。x=右、y=上、z=前。</summary>
        public Vector3 translation;

        /// <summary>回転ベクトル（rad、体の軸）。</summary>
        public Vector3 rotation;

        /// <summary>膝の曲げ伸ばし（rad。膝と足首のトラッカーで測ったときだけ。2026-12-03）。</summary>
        public float kneeExtension;

        public RangePoseRecord() { }

        public RangePoseRecord(string poseId, InputChannels channels)
        {
            this.poseId = poseId;
            translation = channels.translation;
            rotation = channels.rotation;
            kneeExtension = channels.kneeExtension;
        }

        public InputChannels Channels => new InputChannels(translation, rotation, kneeExtension);
    }

    /// <summary>
    /// 1つの部位（右の部位）で測った可動域。姿勢ごとの入力の6つの値をそのまま持ち、手先の軸の値（u）は使うときにマッピングの型で求める
    /// （型を変えても測り直さずに済む）。
    /// </summary>
    [Serializable]
    public class SiteRange
    {
        public BodySite site;

        /// <summary>測った日時（ISO 8601）。</summary>
        public string measuredAt = "";

        public List<RangePoseRecord> poses = new List<RangePoseRecord>();

        public RangePoseRecord Find(string poseId)
        {
            foreach (var pose in poses)
                if (pose.poseId == poseId) return pose;
            return null;
        }
    }

    /// <summary>手先の1つの軸の可動域（マッピングの型を通した後の変位 u、m）。</summary>
    public struct RangeAxis
    {
        /// <summary>両方の端を測ったか。</summary>
        public bool calibrated;

        /// <summary>楽な姿勢がどちらかの端になっているか（片側の軸）。</summary>
        public bool oneSided;

        /// <summary>片側の軸で、楽な姿勢がどちらの端か。</summary>
        public RangeEnd neutralEnd;

        /// <summary>低い端（左・下・手前）の姿勢の u。</summary>
        public float uLow;

        /// <summary>高い端（右・上・奥）の姿勢の u。</summary>
        public float uHigh;

        /// <summary>低い端・高い端の名前（姿勢の名前）。</summary>
        public string lowPose, highPose;

        public float U(RangeEnd end) => end == RangeEnd.Low ? uLow : uHigh;
    }

    /// <summary>可動域の記録から、手先の軸ごとの可動域を求める。</summary>
    public static class RangeCalibration
    {
        /// <summary>測った向きの動きの最小（m）。これより小さければ測り直してもらう。</summary>
        public const float DefaultMinRangeMeters = 0.02f;

        /// <summary>
        /// 肩の、測った向きの動きの最小（m）。肩は下げる・後ろへ引く動きがもともと小さく、2 cm では測り直しになりやすいので少し緩める
        /// （2026-12-09）。小さい可動域ほどゲインが大きくなり、トラッカーの揺れも手先で大きくなるので、緩めすぎない。
        /// </summary>
        public const float ShoulderMinRangeMeters = 0.015f;

        /// <summary>部位ごとの、測った向きの動きの最小（m）。肩は ShoulderMinRangeMeters、ほか（足首・膝）は DefaultMinRangeMeters。</summary>
        public static float MinRangeMeters(BodySite site) =>
            BodySites.OnSide(site, left: false) == BodySite.RightShoulder ? ShoulderMinRangeMeters : DefaultMinRangeMeters;

        static readonly string[] AxisNames = { "左右", "上下", "前後" };

        /// <summary>手先の軸の名前（左右・上下・前後）。</summary>
        public static string AxisName(int axis) => axis >= 0 && axis < 3 ? AxisNames[axis] : axis.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// 入力の6つの値を左右の鏡に写す（右の部位の動きを、左の同じ部位の左右対称な動きにする）。
        /// 並進は右（x）が逆、回転ベクトル（軸性ベクトル）は x 成分（前へ傾ける）がそのままで、y（ひねり）・z（横へ傾ける）が逆になる。
        /// 膝の曲げ伸ばしはそのまま。
        /// </summary>
        public static InputChannels Mirror(InputChannels channels)
        {
            var t = channels.translation;
            var r = channels.rotation;
            return new InputChannels(new Vector3(-t.x, t.y, t.z), new Vector3(r.x, -r.y, -r.z), channels.kneeExtension);
        }

        /// <summary>
        /// 手先の3軸の可動域。mapping はその追加肢のマッピングの型（左の追加肢なら鏡に写した型）。
        /// mirror が true なら、反対側で測った記録を鏡に写して使う（右で測った記録を左の追加肢に使うとき）。
        /// 姿勢の端は右の部位で書いてあるので、左で測った記録（2026-12-09 から左右を別々に測る）と、鏡に写した記録では、左右の軸の端を入れ替える。
        /// </summary>
        public static RangeAxis[] Axes(SiteRange range, AxisMapping mapping, bool mirror)
        {
            var axes = new RangeAxis[3];
            if (range == null) return axes;
            bool flipX = BodySites.IsLeft(range.site) != mirror;
            var hasLow = new bool[3];
            var hasHigh = new bool[3];
            // 型で測らない姿勢の記録（型を変える前に測ったもの）は使わない
            foreach (var pose in RangeRecipes.For(range.site, mapping))
            {
                Vector3 u;
                if (pose.neutral)
                {
                    u = Vector3.zero;
                }
                else
                {
                    var record = range.Find(pose.id);
                    if (record == null) continue;
                    var channels = mirror ? Mirror(record.Channels) : record.Channels;
                    u = mapping.Apply(channels);
                }
                foreach (var effect in pose.ends)
                {
                    int axis = effect.axis;
                    var end = flipX && axis == 0 ? Opposite(effect.end) : effect.end;
                    if (end == RangeEnd.Low)
                    {
                        axes[axis].uLow = u[axis];
                        axes[axis].lowPose = pose.name;
                        hasLow[axis] = true;
                    }
                    else
                    {
                        axes[axis].uHigh = u[axis];
                        axes[axis].highPose = pose.name;
                        hasHigh[axis] = true;
                    }
                    if (pose.neutral)
                    {
                        axes[axis].oneSided = true;
                        axes[axis].neutralEnd = end;
                    }
                }
            }
            for (int axis = 0; axis < 3; axis++) axes[axis].calibrated = hasLow[axis] && hasHigh[axis];
            return axes;
        }

        /// <summary>
        /// 測った可動域が使えるか。測った向きの動きが minRange（m）より小さい、または両側の軸で楽な姿勢が両端の間にないときは false
        /// （error に測り直す姿勢を書く）。
        /// </summary>
        public static bool Validate(SiteRange range, AxisMapping mapping, float minRange, out string error)
        {
            if (range == null)
            {
                error = "可動域がありません";
                return false;
            }
            var problems = new List<string>();
            var axes = Axes(range, mapping, false);
            foreach (var pose in RangeRecipes.For(range.site, mapping))
                if (!pose.neutral && range.Find(pose.id) == null) problems.Add($"「{pose.name}」をまだ記録していません");
            for (int axis = 0; axis < 3; axis++)
            {
                var a = axes[axis];
                if (!a.calibrated) continue;
                if (a.oneSided)
                {
                    var moving = Opposite(a.neutralEnd);
                    float u = a.U(moving);
                    if (Mathf.Abs(u) < minRange)
                        problems.Add($"{AxisName(axis)}：「{(moving == RangeEnd.Low ? a.lowPose : a.highPose)}」の動きが小さすぎます（{Cm(u)} cm）");
                    continue;
                }
                bool small = false;
                if (Mathf.Abs(a.uLow) < minRange)
                {
                    problems.Add($"{AxisName(axis)}：「{a.lowPose}」の動きが小さすぎます（{Cm(a.uLow)} cm）");
                    small = true;
                }
                if (Mathf.Abs(a.uHigh) < minRange)
                {
                    problems.Add($"{AxisName(axis)}：「{a.highPose}」の動きが小さすぎます（{Cm(a.uHigh)} cm）");
                    small = true;
                }
                if (!small && Mathf.Sign(a.uLow) == Mathf.Sign(a.uHigh))
                    problems.Add($"{AxisName(axis)}：「{a.lowPose}」と「{a.highPose}」が楽な姿勢から同じ向きに動いています（{Cm(a.uLow)} cm、{Cm(a.uHigh)} cm）");
            }
            error = string.Join("\n", problems);
            return problems.Count == 0;
        }

        /// <summary>手先の3軸の可動域の説明（左右 −12〜+15 cm、上下 0〜+30 cm（片側）など）。</summary>
        public static string Describe(RangeAxis[] axes)
        {
            var parts = new List<string>();
            for (int axis = 0; axis < 3 && axes != null && axis < axes.Length; axis++)
            {
                var a = axes[axis];
                if (!a.calibrated) continue;
                parts.Add($"{AxisName(axis)} {Cm(a.uLow)}〜{Cm(a.uHigh)} cm{(a.oneSided ? "（片側）" : "")}");
            }
            return parts.Count > 0 ? string.Join("、", parts) : "測った軸なし";
        }

        public static RangeEnd Opposite(RangeEnd end) => end == RangeEnd.Low ? RangeEnd.High : RangeEnd.Low;

        static string Cm(float meters) => (meters * 100f).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 可動域のキャリブレーションの進行（姿勢を1つずつ案内し、実験者の合図で記録する）。MonoBehaviour に依存しない。
    /// 楽な姿勢（neutral）では入力の値を 0 として記録する（記録の直前に Re-center するため）。
    /// 左右を別々に測るとき（bothSides、2026-12-09）は、両側を一度に測る姿勢（RangePose.Bilateral）の後に、右の姿勢をすべて、
    /// 続けて左の姿勢をすべて測る。右の記録から右の部位の、左の記録から左の部位の可動域を作る。
    /// </summary>
    public class RangeCalibrationRun
    {
        readonly List<RangeStep> steps = new List<RangeStep>();
        // 歩ごとの記録（右・左。その歩で測らない側は null）
        readonly List<(RangePoseRecord right, RangePoseRecord left)> captured = new List<(RangePoseRecord, RangePoseRecord)>();
        readonly List<RangePose> poses = new List<RangePose>();

        /// <summary>測る部位（右の部位）。</summary>
        public BodySite Site { get; private set; } = BodySite.Unknown;
        public bool IsActive { get; private set; }

        /// <summary>左右を別々に測っているか（false なら右だけを測る）。</summary>
        public bool BothSides { get; private set; }

        /// <summary>今の歩の番号（0 始まり）。すべて記録したら Count。</summary>
        public int Index { get; private set; }

        /// <summary>歩の並び（姿勢と測る側）。</summary>
        public IReadOnlyList<RangeStep> Steps => steps;

        /// <summary>歩ごとの姿勢（左右を別々に測るときは、片側の姿勢が右・左の2回出てくる）。</summary>
        public IReadOnlyList<RangePose> Poses => poses;

        public int Count => steps.Count;
        public RangePose Current => IsActive && Index < steps.Count ? steps[Index].pose : null;

        /// <summary>今の歩で測る側（測っていなければ Right）。</summary>
        public RangeSide CurrentSide => IsActive && Index < steps.Count ? steps[Index].side : RangeSide.Right;

        public bool IsComplete => IsActive && Index >= steps.Count;

        /// <summary>右の記録（記録した順）。</summary>
        public IReadOnlyList<RangePoseRecord> Records
        {
            get
            {
                var list = new List<RangePoseRecord>();
                foreach (var (right, _) in captured)
                    if (right != null) list.Add(right);
                return list;
            }
        }

        /// <summary>左の記録（記録した順。左右を別々に測るときだけ）。</summary>
        public IReadOnlyList<RangePoseRecord> LeftRecords
        {
            get
            {
                var list = new List<RangePoseRecord>();
                foreach (var (_, left) in captured)
                    if (left != null) list.Add(left);
                return list;
            }
        }

        /// <summary>始める（並進の型として、右だけ）。測らない部位なら false。</summary>
        public bool Begin(BodySite site) => Begin(site, AxisMapping.Identity);

        /// <summary>
        /// 始める。mapping は右の追加肢のマッピングの型（型で測る姿勢が変わる）。withForward なら、すねの振りで前の向きも測る並び
        /// （RangeRecipes.For）。bothSides なら左右を別々に測る。測らない部位なら false。
        /// </summary>
        public bool Begin(BodySite site, AxisMapping mapping, bool withForward = false, bool bothSides = false)
        {
            var list = RangeRecipes.For(site, mapping, withForward);
            if (list.Count == 0) return false;
            Site = BodySites.OnSide(site, left: false);
            BothSides = bothSides;
            steps.Clear();
            poses.Clear();
            if (!bothSides)
            {
                foreach (var pose in list) steps.Add(new RangeStep(pose, RangeSide.Right));
            }
            else
            {
                foreach (var pose in list)
                    if (pose.Bilateral) steps.Add(new RangeStep(pose, RangeSide.Both));
                foreach (var side in new[] { RangeSide.Right, RangeSide.Left })
                    foreach (var pose in list)
                        if (!pose.Bilateral) steps.Add(new RangeStep(pose, side));
            }
            foreach (var step in steps) poses.Add(step.pose);
            captured.Clear();
            Index = 0;
            IsActive = true;
            return true;
        }

        /// <summary>今の姿勢を記録して次へ進む（右だけ測るとき）。楽な姿勢では channels を使わず 0 にする。</summary>
        public bool Capture(InputChannels channels) => Capture(channels, InputChannels.Zero);

        /// <summary>
        /// 今の姿勢を記録して次へ進む。right・left は右・左の追加肢の入力の値（その歩で測る側だけ使う）。楽な姿勢では 0 にする。
        /// </summary>
        public bool Capture(InputChannels right, InputChannels left)
        {
            if (!IsActive || Index >= steps.Count) return false;
            var step = steps[Index];
            if (captured.Count > Index) captured.RemoveRange(Index, captured.Count - Index);
            var pose = step.pose;
            var rightRecord = step.RecordsRight ? new RangePoseRecord(pose.id, pose.neutral ? InputChannels.Zero : right) : null;
            var leftRecord = BothSides && step.RecordsLeft ? new RangePoseRecord(pose.id, pose.neutral ? InputChannels.Zero : left) : null;
            captured.Add((rightRecord, leftRecord));
            Index++;
            return true;
        }

        /// <summary>1つ前の歩に戻る（その歩から記録し直す）。</summary>
        public bool Back()
        {
            if (!IsActive || Index == 0) return false;
            Index--;
            if (captured.Count > Index) captured.RemoveRange(Index, captured.Count - Index);
            return true;
        }

        public void Cancel()
        {
            IsActive = false;
            captured.Clear();
            Index = 0;
        }

        /// <summary>記録から右の部位の可動域を作る（すべて記録したときだけ）。</summary>
        public SiteRange Build(string measuredAt)
        {
            if (!IsComplete) return null;
            return new SiteRange { site = Site, measuredAt = measuredAt ?? "", poses = new List<RangePoseRecord>(Records) };
        }

        /// <summary>記録から左の部位の可動域を作る（左右を別々に測り、すべて記録したときだけ。ほかは null）。</summary>
        public SiteRange BuildLeft(string measuredAt)
        {
            if (!IsComplete || !BothSides) return null;
            return new SiteRange { site = BodySites.Mirror(Site), measuredAt = measuredAt ?? "", poses = new List<RangePoseRecord>(LeftRecords) };
        }

        /// <summary>終える（Build の後に呼ぶ）。</summary>
        public void Finish()
        {
            IsActive = false;
            Index = 0;
        }
    }
}
