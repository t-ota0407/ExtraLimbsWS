using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace ExtraLimb.Core
{
    /// <summary>
    /// 手先の軸ごと・向きごとの位置ゲインと、休めの位置のずれ（2026-12-02、可動域のキャリブレーション）。
    /// 位置制御で p_t = p_b + restOffset + Σ G_axis · u_axis（G は u_axis が 0 以上なら gainPositive、負なら gainNegative）。
    /// 測っていない軸（calibrated が false）は、今までどおり共通の位置ゲイン G_p を使う。
    /// </summary>
    [Serializable]
    public class AxisGains
    {
        /// <summary>軸（0=右、1=上、2=前）ごとに、このゲインを使うか。</summary>
        public bool[] calibrated = new bool[3];

        /// <summary>u の成分が 0 以上のときのゲイン。</summary>
        public Vector3 gainPositive;

        /// <summary>u の成分が負のときのゲイン。</summary>
        public Vector3 gainNegative;

        /// <summary>休めの位置 p_b に足すずれ（片側の軸で、休めの位置をターゲットの範囲の端より外に出す）。</summary>
        public Vector3 restOffset;

        public bool IsCalibrated(int axis) => calibrated != null && axis >= 0 && axis < calibrated.Length && calibrated[axis];

        public bool Any => IsCalibrated(0) || IsCalibrated(1) || IsCalibrated(2);

        /// <summary>軸 axis で、u の成分 value に掛けるゲイン（測っていない軸は fallbackGain）。</summary>
        public float GainFor(int axis, float value, float fallbackGain)
        {
            if (!IsCalibrated(axis)) return fallbackGain;
            return value >= 0f ? gainPositive[axis] : gainNegative[axis];
        }

        /// <summary>手先のターゲット（制限の前）。</summary>
        public Vector3 Apply(Vector3 basePosition, Vector3 u, float fallbackGain)
        {
            var p = basePosition;
            for (int axis = 0; axis < 3; axis++)
            {
                float offset = IsCalibrated(axis) ? restOffset[axis] : 0f;
                p[axis] += offset + GainFor(axis, u[axis], fallbackGain) * u[axis];
            }
            return p;
        }

        /// <summary>説明（右 +2.1／−1.8、上 3.2（休め −4.0 cm）など）。</summary>
        public string Describe()
        {
            var parts = new List<string>();
            for (int axis = 0; axis < 3; axis++)
            {
                if (!IsCalibrated(axis)) continue;
                string gains = Mathf.Approximately(gainPositive[axis], gainNegative[axis])
                    ? F(gainPositive[axis])
                    : $"＋側 {F(gainPositive[axis])}／−側 {F(gainNegative[axis])}";
                string rest = Mathf.Abs(restOffset[axis]) > 1e-4f ? $"（休め {(restOffset[axis] * 100f).ToString("+0.0;-0.0", CultureInfo.InvariantCulture)} cm）" : "";
                parts.Add($"{RangeCalibration.AxisName(axis)} {gains}{rest}");
            }
            return parts.Count > 0 ? string.Join("、", parts) : "なし";
        }

        static string F(float value) => value.ToString("0.00", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 可動域とターゲットの位置から、軸ごと・向きごとの位置ゲインを決める（2026-12-02）。
    /// 制御則が動かすのは手首だが、触れたかは指先の球で決めるので、ターゲットごとに「指先の球の中心がターゲットの中心に来る手首の位置」
    /// （WristGoalFor）を求め、それをターゲットの位置として渡す。
    /// どの軸も、可動域（一方の端の姿勢から他方の端の姿勢まで）の真ん中の reachFraction（0.8）にターゲットの範囲を合わせ、
    /// 両端に同じだけ余裕（片側 (1 − reachFraction)/2、既定 10%、両側で 20%）を残す（2026-12-03）。
    /// <list type="bullet">
    /// <item>ターゲットの端：追加肢の根元の座標で、軸ごとのターゲット（を触るときの手首の位置）の最小 eLow と最大 eHigh。</item>
    /// <item>両側の軸（楽な姿勢が両端の間）：休めの位置は p_b のまま。低い端の姿勢より可動域の幅の 10% 手前で eLow、高い端の姿勢より 10% 手前で eHigh に届くゲイン（向きごと）。
    /// 片方の向きの可動域が小さく、余裕を取るとその向きの半分より小さくなるときは、その向きの可動域の半分で届く（警告を出す）。
    /// p_b がターゲットの範囲の外なら、楽な姿勢が（余裕を除いた）可動域の中にある割合と同じ位置へ休めの位置をずらす（警告を出す）。</item>
    /// <item>片側の軸（楽な姿勢が端）：楽な姿勢に近い側の端のターゲットに可動域の 10%、遠い側の端に 90% で届くゲイン（両向き同じ）。
    /// 休めの位置は近い側の端より外になる（既定なら、範囲の幅の 1/8 外）。足を床へ下ろしきらない、正面へ戻しきらないなど、楽な姿勢へぴったり戻らなくても近い側の端に届く。
    /// 外に出る量が範囲の幅×restOutsideMargin より小さければ（reachFraction が 1 に近いとき）、休めの位置をその分だけ外に出し、遠い側の端に可動域の (1 − 余裕) 倍で届くゲイン。</item>
    /// </list>
    /// </summary>
    public static class RangeGains
    {
        /// <summary>
        /// 可動域のうち、ターゲットの範囲に使う割合。残りを両端に同じだけ余裕として残す
        /// （2026-12-03：0.9 では可動域の端近くまで動かす必要があったので 0.8 にし、どの軸も両端に 10% ずつの余裕に揃えた）。
        /// </summary>
        public const float DefaultReachFraction = 0.8f;
        public const float DefaultRestOutsideMargin = 0.05f;

        /// <summary>両側の軸で、片方の向きの端のターゲットに届く入力の最小（その向きの可動域の割合）。</summary>
        public const float MinDirectionFraction = 0.5f;

        /// <summary>可動域の片側の端に残す余裕（可動域の幅に対する割合）。(1 − reachFraction) / 2（既定 0.1）。</summary>
        public static float EndSlack(float reachFraction) => (1f - Mathf.Clamp(reachFraction, 0.1f, 1f)) * 0.5f;

        /// <summary>
        /// 触れる点（指先の球の中心）が target に来る手首の位置を求める（どれも追加肢の根元の座標、2026-12-02）。
        /// contactOf は手首の位置から触れる点を返す（腕を解いて求める。手の向きは腕の姿勢で変わる）。clamp は手首を届く範囲に収める（null なら収めない）。
        /// 手首を「触れる点とターゲットのずれ」だけ動かすことを、ずれが小さくなる間だけ繰り返す（大きくなるときは動かす量を半分にする）。
        /// 届かないターゲットでは、触れる点が最も近づいた手首の位置を返す。
        /// </summary>
        public static Vector3 WristGoalFor(Vector3 target, Func<Vector3, Vector3> contactOf, Func<Vector3, Vector3> clamp = null,
            int maxIterations = 40, float tolerance = 5e-4f)
        {
            if (contactOf == null) return target;
            var wrist = clamp != null ? clamp(target) : target;
            var error = target - contactOf(wrist);
            float size = error.magnitude;
            float step = 1f;
            for (int i = 0; i < maxIterations && size > tolerance && step > 1e-3f; i++)
            {
                var next = wrist + error * step;
                if (clamp != null) next = clamp(next);
                var nextError = target - contactOf(next);
                float nextSize = nextError.magnitude;
                if (nextSize < size)
                {
                    wrist = next;
                    error = nextError;
                    size = nextSize;
                    step = Mathf.Min(1f, step * 1.5f);
                }
                else
                {
                    step *= 0.5f;
                }
            }
            return wrist;
        }

        /// <summary>
        /// ゲインを決める。axes は RangeCalibration.Axes の結果、basePosition は休めの位置 p_b、
        /// targets はターゲットの位置（ふつうは WristGoalFor で求めた、指先がターゲットに来る手首の位置。どれも追加肢の根元の座標）。
        /// reachFraction は可動域のうちターゲットの範囲に使う割合（両端に (1 − reachFraction)/2 ずつ余裕を残す）。
        /// 使えない軸は calibrated を false にし、warnings に理由を足す。
        /// </summary>
        public static AxisGains Compute(RangeAxis[] axes, Vector3 basePosition, IReadOnlyList<Vector3> targets,
            float reachFraction, float restOutsideMargin, List<string> warnings = null)
        {
            var gains = new AxisGains();
            if (axes == null || targets == null || targets.Count == 0) return gains;
            float reach = Mathf.Clamp(reachFraction, 0.1f, 1f);
            float slack = EndSlack(reach);
            float margin = Mathf.Max(0f, restOutsideMargin);
            for (int axis = 0; axis < 3 && axis < axes.Length; axis++)
            {
                var a = axes[axis];
                if (!a.calibrated) continue;
                float eLow = float.PositiveInfinity, eHigh = float.NegativeInfinity;
                foreach (var target in targets)
                {
                    eLow = Mathf.Min(eLow, target[axis]);
                    eHigh = Mathf.Max(eHigh, target[axis]);
                }
                float span = eHigh - eLow;
                string name = RangeCalibration.AxisName(axis);
                if (span < 1e-4f)
                {
                    warnings?.Add($"{name}：ターゲットに幅がないため、ゲインを決めません");
                    continue;
                }
                float rest = basePosition[axis];
                float gainPositive, gainNegative;
                if (a.oneSided)
                {
                    var moving = RangeCalibration.Opposite(a.neutralEnd);
                    float u = a.U(moving);
                    if (Mathf.Abs(u) < 1e-5f)
                    {
                        warnings?.Add($"{name}：可動域がないため、ゲインを決めません");
                        continue;
                    }
                    float nearEdge = a.neutralEnd == RangeEnd.Low ? eLow : eHigh;
                    float farEdge = moving == RangeEnd.High ? eHigh : eLow;
                    // 近い側の端に可動域の slack 倍、遠い側の端に (1 − slack) 倍で届く（その間の reach 倍にターゲットの範囲を合わせる）
                    gainPositive = gainNegative = (farEdge - nearEdge) / (reach * u);
                    rest = nearEdge - gainPositive * slack * u;
                    if (Mathf.Abs(nearEdge - rest) < margin * span)
                    {
                        // 外に出る量が小さい：休めの位置を範囲の幅×margin だけ外に出し、遠い側の端に (1 − slack) 倍で届く
                        rest = a.neutralEnd == RangeEnd.Low ? eLow - margin * span : eHigh + margin * span;
                        gainPositive = gainNegative = (farEdge - rest) / ((1f - slack) * u);
                    }
                }
                else
                {
                    if (Mathf.Abs(a.uLow) < 1e-5f || Mathf.Abs(a.uHigh) < 1e-5f || Mathf.Sign(a.uLow) == Mathf.Sign(a.uHigh))
                    {
                        warnings?.Add($"{name}：楽な姿勢が可動域の両端の間にないため、ゲインを決めません");
                        continue;
                    }
                    // 両端の姿勢より、可動域の幅の slack 倍だけ楽な姿勢の側で、端のターゲットに届く
                    float slackU = slack * Mathf.Abs(a.uHigh - a.uLow);
                    float uLow = Inward(a.uLow, slackU, name, a.lowPose, warnings);
                    float uHigh = Inward(a.uHigh, slackU, name, a.highPose, warnings);
                    if (rest < eLow || rest > eHigh)
                    {
                        // 休めの位置がターゲットの範囲の外：楽な姿勢が（余裕を除いた）可動域の中にある割合と同じ位置に置く（片側に届かなくなるのを防ぐ）
                        float t = Mathf.Clamp01(-uLow / (uHigh - uLow));
                        float moved = eLow + span * t;
                        warnings?.Add($"{name}：休めの位置がターゲットの範囲の外にあるため、範囲の中へ {((moved - rest) * 100f).ToString("+0.0;-0.0", CultureInfo.InvariantCulture)} cm ずらしました");
                        rest = moved;
                    }
                    float gainHigh = (eHigh - rest) / uHigh;
                    float gainLow = (eLow - rest) / uLow;
                    if (a.uHigh > 0f)
                    {
                        gainPositive = gainHigh;
                        gainNegative = gainLow;
                    }
                    else
                    {
                        gainPositive = gainLow;
                        gainNegative = gainHigh;
                    }
                }
                gains.calibrated[axis] = true;
                gains.gainPositive[axis] = gainPositive;
                gains.gainNegative[axis] = gainNegative;
                gains.restOffset[axis] = rest - basePosition[axis];
            }
            return gains;
        }

        /// <summary>
        /// 左右の追加肢でターゲットを受け持つとき（2026-12-09）の、片方の追加肢のターゲット。midline は円の正中の点、right は参加者の右。
        /// 自分の側（left なら左）と真ん中の列（正中から centerTolerance 以内）だけを残し、真ん中の列は反対側へ overlap だけずらした点も足す
        /// （ゲインを決める範囲の内側の端を、正中から overlap 先にする）。残るものがなければ targets をそのまま返す。
        /// </summary>
        public static List<Vector3> SideTargets(IReadOnlyList<Vector3> targets, Vector3 midline, Vector3 right, bool left, float overlap,
            float centerTolerance = 0.01f)
        {
            var list = new List<Vector3>();
            if (targets == null) return list;
            var axis = right.sqrMagnitude > 1e-6f ? right.normalized : Vector3.right;
            float sign = left ? -1f : 1f;
            overlap = Mathf.Max(0f, overlap);
            foreach (var target in targets)
            {
                // 自分の側が正
                float lateral = Vector3.Dot(target - midline, axis) * sign;
                if (lateral < -centerTolerance) continue;
                list.Add(target);
                if (overlap > 0f && lateral <= centerTolerance) list.Add(target - axis * (sign * overlap));
            }
            if (list.Count == 0) list.AddRange(targets);
            return list;
        }

        /// <summary>
        /// 両側の軸で、楽な姿勢（0）から端の姿勢 u へ向かう入力を、端から slackU だけ楽な姿勢の側へ寄せる。
        /// その向きの可動域の MinDirectionFraction 倍より小さくはしない（警告を出す）。
        /// </summary>
        static float Inward(float u, float slackU, string axisName, string pose, List<string> warnings)
        {
            float size = Mathf.Abs(u);
            float use = size - slackU;
            if (use < MinDirectionFraction * size)
            {
                use = MinDirectionFraction * size;
                warnings?.Add($"{axisName}：「{pose}」の向きの可動域が小さいため、その向きの端のターゲットには、その向きの可動域の {(MinDirectionFraction * 100f).ToString("0", CultureInfo.InvariantCulture)}% で届くようにしました");
            }
            return Mathf.Sign(u) * use;
        }
    }
}
