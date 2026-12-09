using System;
using System.Collections.Generic;
using ExtraLimb.Body;
using ExtraLimb.Core;
using ExtraLimb.Limb;
using ExtraLimb.Tracking;
using UnityEngine;

namespace ExtraLimb.Experiment
{
    /// <summary>
    /// 追加肢（右、必要なら左も）を、入力（例：右足首）の基準（部屋か腰トラッカー）に対する変位で動かす。1本ぶんの計算は LimbChannel が持つ。
    /// 自分のアバター（VRIK）が体を解き終えた直後に、変位→制御則→IK の順で計算するので、根元が1フレーム遅れない。
    /// アバターがないシーンでは LateUpdate で計算する。
    /// <list type="bullet">
    /// <item>2本目（左）：フェーズA・Bは右の1本、C・Dで2本（計画書の決定事項#14）。左は右の4台のうち右とは別の部位で動かし、左トリガーで掴む。生やす位置は左右対称（F1〜F3 で両方が変わる）。</item>
    /// <item>パネルで「設定する追加肢」を選ぶ。入力の部位・型・反転・ゲイン・基準・前を記録・割り当ては、選んだ追加肢に効く。Re-center は両方に効く。</item>
    /// <item>入力は部位（config.inputSite）からトラッカーを探し、基準は指定がなければ部屋（SourceSelector）。「前を記録」の結果は基準ごとに保存する（TrackerBindingService）。</item>
    /// <item>制御は位置制御だけで、入力の動きはマッピングの型（MappingPreset）で手先の3軸に写す（決定事項#20・#21）。</item>
    /// <item>把持は GraspRig（右トリガーで右の追加肢、左トリガーで左の追加肢、グリップで本来の手、G キーは予備）。シーンになければ起動時に追加する。</item>
    /// <item>設定の変更はすべて Apply(channel, config) を通る（Step 4-1）。パネル・ホットキー・ほかのスクリプト・起動時のどこから変えても、
    /// 変わった項目ごとに EventRaised（config）を出し、設定の版（Revision）を進める。どこから変えたか（origin）も一緒に出す。
    /// Re-center・前を記録・割り当て・2本目の表示などのできごとも EventRaised で出す。記録は ExperimentRecorder が受け持つ。</item>
    /// </list>
    /// <para>操作は、実験者パネル（ExtraLimb.UI の ExperimenterPanel）とホットキー（HotkeyMap）から、このクラスの公開のメソッドを呼ぶ（Step 4-2）。
    /// 呼ぶ側は WithOrigin で出どころ（panel / key:…）を付ける。</para>
    /// </summary>
    [DefaultExecutionOrder(10010)]
    public class LimbSession : MonoBehaviour, ISourceSelection
    {
        [SerializeField] TrackerRegistryHost registryHost;
        [Tooltip("空ならシーンから探す")]
        [SerializeField] SelfAvatarRig avatar;
        [Tooltip("右の追加肢。空ならシーンから探す")]
        [SerializeField] ExtraLimbRig limb;
        [SerializeField] LimbRuntimeConfig config = new LimbRuntimeConfig();

        [Header("2本目（左の追加肢）")]
        [Tooltip("左の追加肢。空ならシーンから探す")]
        [SerializeField] ExtraLimbRig leftLimb;
        [Tooltip("左の追加肢も動かすか。左は右の設定を鏡に写したもの（左の同じ部位で動かす）。実験モードでは常に2本（ConditionRunner が出す）")]
        [SerializeField] bool twoLimbs;
        [SerializeField] LimbRuntimeConfig leftConfig = new LimbRuntimeConfig
        {
            inputSite = BodySite.RightKnee,
            grasp = new GraspTriggerConfig { hand = ControllerHand.Left },
        };

        [Header("入力の部位（Ctrl+1〜の順）")]
        // 実験とデモで使う入力部位（右の部位。左の追加肢は左の同じ部位）。2026-12-09 に肘を外した（トラッカーは左右の肩・膝・足首の6台）
        [SerializeField] BodySite[] inputSites = { BodySite.RightAnkle, BodySite.RightKnee, BodySite.RightShoulder };

        [Header("マッピングの型")]
        [Tooltip("空なら Resources の mappingPresetResourcePath から読む（ファイル名の順）")]
        [SerializeField] MappingPreset[] mappingPresets;
        [SerializeField] string mappingPresetResourcePath = "ExtraLimbMappings";

        [Header("把持")]
        [Tooltip("GraspRig がこの GameObject になければ、起動時に追加する")]
        [SerializeField] bool createGraspRig = true;

        [Header("トラッカーの割り当て（振ってから押す）")]
        [Tooltip("この速さ（cm/s）を超えたトラッカーを「振った」とみなす")]
        [SerializeField] float movingThresholdCmPerSecond = 15f;
        [Tooltip("振ってからこの秒数の間、割り当てのボタンを出す")]
        [SerializeField] float recentMotionSeconds = 4f;

        [Header("前の向き")]
        [Tooltip("前を記録するのに必要な、水平の変位（cm）")]
        [SerializeField] float minForwardGestureCm = 5f;
        [Tooltip("Re-center のときに、左右の同じ部位のトラッカーを結ぶ線から前の向きを求める（2026-11-13）。組がなければ保存した前の向きのまま。" +
                 "すねの振りで前を測ってあれば（可動域の測定の始め。2026-12-03）、そちらを使い、左右の組は付け間違いの確認にだけ使う")]
        [SerializeField] bool autoForwardFromSides = true;
        [Tooltip("左右のトラッカーの水平の間隔がこれ（cm）より短ければ、その組は使わない")]
        [SerializeField] float minSideSeparationCm = 15f;

        [Header("表示")]
        [Tooltip("手首のIKターゲットの目印（右は水色、左は桃色の球）を出すか")]
        [SerializeField] bool showTargetMarker = true;

        [Header("可動域のキャリブレーション（2026-12-02）")]
        [Tooltip("参加者ごとに入力の部位の可動域を測り、可動域の真ん中の reachFraction の中で指先がすべてのターゲットに届くように、軸ごと・向きごとのゲインを決める。" +
                 "オフなら今までどおり共通の位置ゲイン")]
        [SerializeField] bool useRangeCalibration;
        [Tooltip("可動域のうち、ターゲットの範囲に使う割合。残りを両端に同じだけ余裕として残す（既定 0.8 = 片側 10%、両側で 20%。2026-12-03）。" +
                 "どの軸も、端の姿勢より可動域の幅の (1 − この値)/2 手前で、指先（触れる球の中心）が一番外のターゲットの中心に届く。" +
                 "楽な姿勢が端になる軸（足首・膝）では、楽な姿勢の側も同じだけ余裕を持たせる（足を床へ下ろしきらなくても一番下のターゲットに届く）")]
        [SerializeField, Range(0.1f, 1f)] float reachFraction = RangeGains.DefaultReachFraction;
        [Tooltip("楽な姿勢が可動域の端になる軸で、休めの手先をターゲットの範囲の端より外に出す最小の量（範囲の幅に対する比）。" +
                 "ふつうは楽な姿勢の側の余裕の分で、それより外に出る")]
        [SerializeField, Range(0f, 0.5f)] float restOutsideMargin = RangeGains.DefaultRestOutsideMargin;
        [Tooltip("左右の追加肢を出しているとき、ターゲットを左右で受け持つ（右の追加肢は正中より右と真ん中の列、左はその逆）。" +
                 "ゲインはその範囲で決める。オフなら、どちらの追加肢もすべてのターゲットに届くゲイン（2026-12-09）")]
        [SerializeField] bool splitTargetsBySide = true;
        [Tooltip("左右で受け持つときの重なり：真ん中の列から反対側へ、何 cm 先まで届くようにするか（2026-12-09）")]
        [SerializeField, Range(0f, 30f)] float sideOverlapCm = 5f;

        static readonly Color[] MarkerColors = { new Color(0.3f, 0.9f, 1f), new Color(1f, 0.45f, 0.85f) };

        TrackerRegistry registry;
        BodyFrameProvider body;
        TrackerBindingService bindings;
        GraspRig grasp;
        readonly List<LimbChannel> channels = new List<LimbChannel>();
        LimbChannel left;
        int selected;
        readonly SourceMotionTracker motion = new SourceMotionTracker();
        string assignMessage = "";
        bool tickedAfterBody;
        int lastTickFrame = -1;
        string bodyMessage = "";

        // 可動域（右の部位ごと）と、ゲインを決めるときのターゲットの位置（ワールド）
        readonly Dictionary<BodySite, SiteRange> ranges = new Dictionary<BodySite, SiteRange>();
        Vector3[] taskTargets;
        // ターゲットの円の正中（中心）と参加者の右（左右で受け持つときに使う）
        Vector3 taskMidline, taskRight;
        bool hasTaskMidline;
        // 触れたかを決める指先の球の半径（球の中心は見た目の指先から指の付け根の向きへこれだけ戻った点）
        float taskContactRadius;

        // 今の変更がどこから来たか（ホットキーとパネルの処理の間だけ書き換える）
        string origin = ChangeOrigins.Api;
        int revision;

        static readonly string[] HandAxisNames = { "右", "上", "前" };

        /// <summary>動かしている追加肢（右が先頭）。</summary>
        public IReadOnlyList<LimbChannel> Channels => channels;

        /// <summary>右の追加肢（仮のボタンなどはこれを使う）。</summary>
        public LimbChannel Primary => channels.Count > 0 ? channels[0] : null;

        /// <summary>パネルとホットキーで設定する追加肢。</summary>
        public LimbChannel Selected => channels.Count > 0 ? channels[Mathf.Clamp(selected, 0, channels.Count - 1)] : null;

        /// <summary>左の追加肢も動かしているか。</summary>
        public bool TwoLimbs => left != null && left.Active;

        /// <summary>左の追加肢があるか（2本目を出せるか）。</summary>
        public bool HasLeftLimb => left != null;

        /// <summary>右の追加肢の設定。</summary>
        public LimbRuntimeConfig Config => Primary != null ? Primary.Config : config;
        public LimbControlPipeline Pipeline => Primary?.Pipeline;
        public ExtraLimbRig Limb => Primary != null ? Primary.Limb : limb;
        public LimbMountController Mount => Primary?.Mount;
        public bool IsInputValid => Primary != null && Primary.IsInputValid;

        // モニタは、パネルで選んでいる追加肢と同じ入力・基準を表示する
        string ISourceSelection.InputId => Selected?.InputId;
        string ISourceSelection.ReferenceId => Selected?.ReferenceId;

        /// <summary>把持の入力と手。</summary>
        public GraspRig Grasp => grasp;

        /// <summary>トラッカーの割り当てと「前の向き」の保存先（なければ null）。</summary>
        public TrackerBindingService Bindings => bindings;

        /// <summary>入力ソースの一覧（なければ null）。</summary>
        public TrackerRegistry Registry => registry;

        /// <summary>参加者の体の寸法を扱う部品（なければ null）。</summary>
        public BodyFrameProvider Body => body;

        /// <summary>入力の部位の候補（パネルのボタンとホットキー Ctrl+1〜 の順）。</summary>
        public IReadOnlyList<BodySite> InputSites => inputSites;

        /// <summary>最近振ったトラッカーのID（割り当て用。なければ null）。</summary>
        public string RecentlyMovedTracker => registry != null ? motion.RecentlyMoved(Time.unscaledTime, recentMotionSeconds) : null;

        /// <summary>割り当ての結果のメッセージ。</summary>
        public string AssignMessage => assignMessage;

        /// <summary>身長・肩幅の反映の結果のメッセージ。</summary>
        public string BodyMessage => bodyMessage;

        /// <summary>直近のフレームで、体を解いた直後に計算したか（false なら LateUpdate で計算）。</summary>
        public bool TickedAfterBody => tickedAfterBody;

        /// <summary>手首のIKターゲットの目印を出すか。</summary>
        public bool ShowTargetMarker
        {
            get => showTargetMarker;
            set => showTargetMarker = value;
        }

        internal float MinForwardGestureMeters => minForwardGestureCm * 0.01f;

        // ---- 可動域とゲイン（2026-12-02） ----

        /// <summary>可動域から軸ごとのゲインを決めるか（シーンごとの設定）。</summary>
        public bool UseRangeCalibration
        {
            get => useRangeCalibration;
            set
            {
                if (useRangeCalibration == value) return;
                useRangeCalibration = value;
                InvalidateGains();
            }
        }

        /// <summary>可動域のうち、ターゲットの範囲に使う割合（両端に (1 − この値)/2 ずつ余裕を残す）。</summary>
        public float ReachFraction
        {
            get => reachFraction;
            set
            {
                reachFraction = Mathf.Clamp(value, 0.1f, 1f);
                InvalidateGains();
            }
        }

        /// <summary>片側の軸で、休めの手先をターゲットの範囲の端より外に出す最小の量（範囲の幅に対する比）。</summary>
        public float RestOutsideMargin
        {
            get => restOutsideMargin;
            set
            {
                restOutsideMargin = Mathf.Clamp(value, 0f, 0.5f);
                InvalidateGains();
            }
        }

        /// <summary>測ってある可動域（測った部位ごと。2026-12-09 から左の部位も左で測る）。</summary>
        public IEnumerable<SiteRange> Ranges => ranges.Values;

        /// <summary>
        /// 部位の可動域。その部位で測ったものがなければ、左の部位なら右で測ったもの（使うときに鏡に写す。range.site で見分ける）。
        /// なければ null。
        /// </summary>
        public SiteRange RangeOf(BodySite site)
        {
            if (ranges.TryGetValue(site, out var range)) return range;
            ranges.TryGetValue(BodySites.OnSide(site, left: false), out range);
            return range;
        }

        /// <summary>その部位そのもので測った可動域があるか（左の部位で、右を鏡に写したものは数えない。2026-12-09）。</summary>
        public bool HasOwnRange(BodySite site) => ranges.ContainsKey(site);

        /// <summary>可動域を入れる（同じ部位は置き換える）。ゲインは次の計算で決め直す。</summary>
        public void SetRange(SiteRange range)
        {
            if (range == null) return;
            ranges[range.site] = range;
            InvalidateGains();
        }

        /// <summary>測った可動域をすべて消す（参加者が変わったとき）。</summary>
        public void ClearRanges()
        {
            if (ranges.Count == 0) return;
            ranges.Clear();
            InvalidateGains();
        }

        /// <summary>
        /// ゲインを決めるときのターゲットの位置（ワールド）。リーチング課題が円を置いたときに入れる。null なら共通のゲイン。
        /// contactRadius は触れたかを決める指先の球の半径（ReachTask.FingertipProbeCenter と同じ球で、その中心をターゲットの中心に合わせる）。
        /// </summary>
        public void SetTaskTargets(IReadOnlyList<Vector3> worldTargets, float contactRadius = 0f) =>
            SetTaskTargets(worldTargets, contactRadius, null, null);

        /// <summary>
        /// ゲインを決めるときのターゲットの位置（ワールド）と、円の正中の点・参加者の右（左右で受け持つときに使う。2026-12-09）。
        /// </summary>
        public void SetTaskTargets(IReadOnlyList<Vector3> worldTargets, float contactRadius, Vector3? midline, Vector3? right)
        {
            hasTaskMidline = midline.HasValue && right.HasValue && right.Value.sqrMagnitude > 1e-6f;
            taskMidline = midline ?? Vector3.zero;
            taskRight = hasTaskMidline ? right.Value.normalized : Vector3.right;
            if (worldTargets == null || worldTargets.Count == 0)
            {
                taskTargets = null;
            }
            else
            {
                taskTargets = new Vector3[worldTargets.Count];
                for (int i = 0; i < taskTargets.Length; i++) taskTargets[i] = worldTargets[i];
            }
            taskContactRadius = Mathf.Max(0f, contactRadius);
            InvalidateGains();
        }

        /// <summary>ゲインを決めるターゲットがあるか。</summary>
        public bool HasTaskTargets => taskTargets != null;

        void InvalidateGains()
        {
            foreach (var channel in channels) channel.InvalidateGains();
        }

        /// <summary>
        /// その追加肢の軸ごとのゲイン（可動域のキャリブレーションを使わない、可動域・ターゲットがない、測らない部位なら null）。
        /// 可動域は、その追加肢のマッピングの型で手先の軸の値にする（左の追加肢は左で測った値。なければ右で測った値を鏡に写す）。
        /// 左右の追加肢を出しているときは、ターゲットを左右で受け持つ（TargetsFor。2026-12-09）。
        /// ターゲットは、今の追加肢の根元の座標で「指先の球の中心がターゲットの中心に来る手首の位置」に直す（制御則が動かすのは手首なので）。
        /// そのために腕を解くので、呼んだ後は同じフレームのうちに腕を解き直す（LimbChannel.Tick がこの後で解く）。
        /// </summary>
        internal AxisGains ComputeGains(LimbChannel channel, List<string> warnings)
        {
            if (!useRangeCalibration || taskTargets == null || channel?.Limb == null || !channel.Limb.IsReady) return null;
            var site = channel.Config.inputSite;
            var range = RangeOf(site);
            if (range == null || !RangeRecipes.Has(site)) return null;
            // 左の追加肢で、左で測った記録がなければ右の記録を鏡に写す
            bool mirror = BodySites.IsLeft(site) != BodySites.IsLeft(range.site);
            var axes = RangeCalibration.Axes(range, channel.Config.axisMapping, mirror);
            var goals = WristGoals(channel);
            var gains = RangeGains.Compute(axes, channel.Pipeline.BasePosition, goals, reachFraction, restOutsideMargin, warnings);
            return gains.Any ? gains : null;
        }

        /// <summary>ターゲットごとに、指先の球の中心がターゲットの中心に来る手首の位置（根元の座標。手首は届く範囲に収める）。</summary>
        internal Vector3[] WristGoals(LimbChannel channel)
        {
            var targets = TargetsFor(channel);
            if (targets == null || channel?.Limb == null) return null;
            var limb = channel.Limb;
            var workspace = channel.Pipeline.Workspace;
            Func<Vector3, Vector3> clamp = workspace != null ? workspace.Clamp : (Func<Vector3, Vector3>)null;
            Vector3 ContactCenter(Vector3 wrist)
            {
                limb.ContactAtWrist(wrist, out var contact, out var direction);
                return ReachTask.FingertipProbeCenter(contact, direction, taskContactRadius);
            }
            var goals = new Vector3[targets.Length];
            for (int i = 0; i < goals.Length; i++)
                goals[i] = RangeGains.WristGoalFor(limb.WorldToFrame(targets[i]), ContactCenter, clamp);
            return goals;
        }

        /// <summary>左右で受け持つときの重なり（m）。真ん中の列から反対側へ、この距離の先まで届く。</summary>
        public float SideOverlapMeters
        {
            get => sideOverlapCm * 0.01f;
            set
            {
                sideOverlapCm = Mathf.Clamp(value * 100f, 0f, 30f);
                InvalidateGains();
            }
        }

        /// <summary>
        /// その追加肢がターゲットを左右で受け持つか（2026-12-09）：受け持つ設定で、円の正中が分かっていて、
        /// もう一方の追加肢も出していて入力のトラッカーがあるとき（左のトラッカーがなく右だけで行うときは、右がすべてを受け持つ）。
        /// </summary>
        public bool SplitsTargets(LimbChannel channel)
        {
            if (!splitTargetsBySide || !hasTaskMidline || channel == null) return false;
            foreach (var other in channels)
            {
                if (other == channel || !other.Active || string.IsNullOrEmpty(other.InputId)) continue;
                if (IsSiteHeld(other.Config.inputSite)) continue;
                return true;
            }
            return false;
        }

        /// <summary>
        /// その追加肢のゲインを決めるターゲット（ワールド）。左右で受け持つときは、自分の側と真ん中の列だけにし、
        /// 真ん中の列は反対側へ SideOverlapMeters だけずらした点も足す（そこまで届くようにする）。受け持たないときはすべて。
        /// </summary>
        internal Vector3[] TargetsFor(LimbChannel channel)
        {
            if (taskTargets == null) return null;
            if (!SplitsTargets(channel)) return taskTargets;
            return RangeGains.SideTargets(taskTargets, taskMidline, taskRight, channel.Side == LimbSide.Left, SideOverlapMeters).ToArray();
        }

        /// <summary>
        /// 前の向きを左右のトラッカーから求める組の優先順（右の部位で書く。左はその鏡）。肩は胴の向きそのもの。膝は座ると太ももが前を向く。
        /// 足首は足の置き方で、肘は腕の置き方でずれやすいので後にする。
        /// </summary>
        static readonly BodySite[] ForwardPairPriority = { BodySite.RightShoulder, BodySite.RightKnee, BodySite.RightAnkle, BodySite.RightElbow };

        /// <summary>Re-center のときに、左右の同じ部位のトラッカーを結ぶ線から前の向きを求めるか。</summary>
        public bool AutoForwardFromSides
        {
            get => autoForwardFromSides;
            set
            {
                if (autoForwardFromSides == value) return;
                autoForwardFromSides = value;
                Raise(SessionEventTypes.Config, "session", "auto_forward", Bool(!value), Bool(value),
                    value ? "Re-center のときに左右のトラッカーから前の向きを求めます" : "前の向きを左右のトラッカーから求めるのをやめました（F で記録した向きを使います）");
                Revise(SessionEventTypes.Config);
            }
        }

        /// <summary>
        /// 左右の同じ部位のトラッカー（基準と同じ空間で、両方追跡できているもの）を ForwardPairPriority の順に探し、
        /// 結ぶ線から前の向き（基準の座標）を求める。見つからなければ false。pairName は部位の名前（「膝」など）。
        /// </summary>
        internal bool TryForwardFromSides(string referenceId, Pose referencePose, Vector3 up, out Vector3 forward, out string pairName, out float separation)
        {
            forward = Vector3.zero;
            pairName = "";
            separation = 0f;
            if (registry == null || !registry.TryGet(referenceId, out var reference)) return false;
            foreach (var rightSite in ForwardPairPriority)
            {
                if (IsSiteHeld(rightSite) || IsSiteHeld(BodySites.Mirror(rightSite))) continue;
                var right = registry.FindBySite(rightSite, reference.Space);
                var left = registry.FindBySite(BodySites.Mirror(rightSite), reference.Space);
                if (right == null || left == null || !right.TryGetPose(out var rightPose) || !left.TryGetPose(out var leftPose)) continue;
                var rightPoint = NeutralPoseCalibrator.ToReferenceLocal(referencePose, rightPose).position;
                var leftPoint = NeutralPoseCalibrator.ToReferenceLocal(referencePose, leftPose).position;
                if (!BodyFrameCalibrator.TryForwardFromSides(rightPoint, leftPoint, up, minSideSeparationCm * 0.01f, out forward, out separation)) continue;
                pairName = BodySiteNames.Kind(rightSite);
                return true;
            }
            return false;
        }

        /// <summary>基準と同じ空間に、前の向きを求められる左右の同じ部位のトラッカーの組（両方追跡できているもの）があるか。</summary>
        public bool HasForwardPair(string referenceId)
        {
            if (registry == null || !registry.TryGet(referenceId, out var reference)) return false;
            foreach (var rightSite in ForwardPairPriority)
            {
                if (IsSiteHeld(rightSite) || IsSiteHeld(BodySites.Mirror(rightSite))) continue;
                var right = registry.FindBySite(rightSite, reference.Space);
                var left = registry.FindBySite(BodySites.Mirror(rightSite), reference.Space);
                if (right != null && left != null && right.TryGetPose(out _) && left.TryGetPose(out _)) return true;
            }
            return false;
        }

        readonly HashSet<BodySite> heldSites = new HashSet<BodySite>();

        /// <summary>
        /// トラッカーなしにした部位（トラッカーの確認で、左のトラッカーを付けずに右だけで行うとしたとき。2026-11-20）。
        /// その部位を入力にする追加肢は止め、前の向きやトラッカーの位置の確認にも使わない（古い割り当てのトラッカーが残っていても）。
        /// </summary>
        public void SetHeldSites(IEnumerable<BodySite> sites)
        {
            var next = new HashSet<BodySite>(sites ?? Array.Empty<BodySite>());
            if (next.SetEquals(heldSites)) return;
            heldSites.Clear();
            heldSites.UnionWith(next);
            var names = new List<string>();
            foreach (var site in heldSites) names.Add(BodySiteNames.Japanese(site));
            string text = string.Join(" ", names);
            Raise(SessionEventTypes.TrackerCheck, "session", "held", "", text,
                heldSites.Count > 0 ? $"トラッカーなしの部位（追加肢を止めます）：{string.Join("・", names)}" : "トラッカーなしの部位はありません", ChangeOrigins.System);
        }

        /// <summary>トラッカーなしにした部位か（SetHeldSites）。</summary>
        public bool IsSiteHeld(BodySite site) => heldSites.Contains(site);

        // 左右のトラッカーから求めた前の向きを保存する（組が使えなくなったときに使う）
        internal void SaveForward(LimbChannel source)
        {
            if (bindings != null) bindings.SaveForward(source.ReferenceId, source.Pipeline.BodyFrame.Forward, ForwardCalibration.Sides);
        }

        // ---- すねの振りで前の向きを測る（2026-12-03） ----

        /// <summary>
        /// すねの振りで測った前の向き（その基準のもの）。左右の組や保存した向きより優先し、全部の追加肢・条件で使う。
        /// </summary>
        public bool TryGetMeasuredForward(string referenceId, out ForwardCalibration calibration)
        {
            calibration = null;
            return bindings != null && !string.IsNullOrEmpty(referenceId)
                && bindings.TryGetForwardCalibration(referenceId, out calibration) && calibration.IsMeasured;
        }

        /// <summary>基準と同じ空間に、前の向きを測るのに使える足首のトラッカーがあるか（トラッカーなしにした部位は除く）。</summary>
        public bool CanMeasureForward(string referenceId)
        {
            if (registry == null || !registry.TryGet(referenceId, out var reference)) return false;
            foreach (var ankle in new[] { BodySite.RightAnkle, BodySite.LeftAnkle })
                if (!IsSiteHeld(ankle) && registry.FindBySite(ankle, reference.Space) != null) return true;
            return false;
        }

        /// <summary>
        /// 左右の脚の足首と膝のトラッカーの位置（基準の座標）と、基準の座標の上。追跡できていない・トラッカーなしにした部位は使わない。
        /// 基準を追跡できなければ false。
        /// </summary>
        public bool TrySampleLegs(string referenceId, out LegSample right, out LegSample left, out Vector3 up)
        {
            right = left = LegSample.None;
            up = Vector3.up;
            if (registry == null || !registry.TryGet(referenceId, out var reference) || !reference.TryGetPose(out var referencePose)) return false;
            up = Quaternion.Inverse(referencePose.rotation) * Vector3.up;
            right = SampleLeg(reference.Space, referencePose, BodySite.RightAnkle, BodySite.RightKnee);
            left = SampleLeg(reference.Space, referencePose, BodySite.LeftAnkle, BodySite.LeftKnee);
            return true;
        }

        LegSample SampleLeg(PoseSpace space, Pose referencePose, BodySite ankleSite, BodySite kneeSite)
        {
            if (!TrySitePoint(space, referencePose, ankleSite, out var ankle)) return LegSample.None;
            return TrySitePoint(space, referencePose, kneeSite, out var knee) ? LegSample.WithKnee(ankle, knee) : LegSample.AnkleOnly(ankle);
        }

        bool TrySitePoint(PoseSpace space, Pose referencePose, BodySite site, out Vector3 point)
        {
            point = Vector3.zero;
            if (IsSiteHeld(site)) return false;
            var source = registry.FindBySite(site, space);
            if (source == null || !source.TryGetPose(out var pose)) return false;
            point = NeutralPoseCalibrator.ToReferenceLocal(referencePose, pose).position;
            return true;
        }

        /// <summary>
        /// すねの振りで測った前の向きを保存し、同じ基準を使うすべての追加肢に使う。前の前の向きからの角度（度。前になければ −1）を返す。
        /// </summary>
        public float ApplyMeasuredForward(string referenceId, Vector3 forward, string participantId, string detail)
        {
            float change = -1f;
            if (bindings != null && bindings.TryGetForward(referenceId, out var previous)) change = Vector3.Angle(previous, forward);
            string measuredAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            if (bindings != null) bindings.SaveForward(referenceId, forward, ForwardCalibration.ShinSwing, participantId, measuredAt);
            foreach (var channel in channels)
                if (channel.ReferenceId == referenceId) channel.UseForward(forward, "すねの振りで測定", "すねの振りで測った前の向きを使っています");
            string text = $"すねの振りで前の向きを測りました（{detail}" + (change >= 0f ? $"、前の向きから {change:F0}°）" : "）");
            Debug.Log($"[ExtraLimb] {text}。体の前＝基準の座標で {forward.ToString("F2")}");
            Raise(SessionEventTypes.Forward, "session", referenceId, "", $"{forward.x:F4} {forward.y:F4} {forward.z:F4}", text);
            return change;
        }

        /// <summary>前の向きが前回の Re-center からこれ（度）以上変わったら知らせる。</summary>
        public const float MaxForwardChangeDegrees = 10f;

        string layoutWarning = "";
        int layoutCheckFrame = -1;
        bool forwardBaselinePending;
        int forwardBaselineFrame = -1;

        /// <summary>
        /// 次の Re-center では、前の向きを前回と比べない（トラッカーの確認で割り当てを直した後。
        /// 直す前の前の向きと比べると、直したことを付け間違いと知らせてしまう）。
        /// </summary>
        public void ResetForwardBaseline() => forwardBaselinePending = true;

        // ResetForwardBaseline の後の最初の Re-center のフレーム（2本の追加肢）なら true
        internal bool ConsumeForwardBaselineReset()
        {
            if (forwardBaselinePending)
            {
                forwardBaselinePending = false;
                forwardBaselineFrame = Time.frameCount;
            }
            return forwardBaselineFrame == Time.frameCount;
        }

        /// <summary>直近の Re-center で見つけたトラッカーの付け間違いの疑い（なければ空。複数なら改行で区切る。2026-11-15）。</summary>
        public string LayoutWarning => layoutWarning;

        /// <summary>
        /// Re-center の直後に、トラッカーの位置から付け間違いを探す（TrackerLayoutCheck：同じ側の高さの順、左右）。
        /// 前の向きが前回から MaxForwardChangeDegrees 以上変わったときも知らせる。同じフレームの2本目の追加肢では調べ直さない。
        /// </summary>
        internal void CheckTrackerLayout(LimbChannel source, Pose referencePose, float forwardChangeDegrees, string forwardPair)
        {
            if (layoutCheckFrame == Time.frameCount) return;
            layoutCheckFrame = Time.frameCount;
            if (registry == null || !registry.TryGet(source.ReferenceId, out var reference)) return;
            var trackers = new List<(BodySite, Vector3)>();
            foreach (var tracker in registry.Sources)
            {
                if (tracker.Space != reference.Space || TrackerLayoutCheck.HeightRank(tracker.Site) == 0 || IsSiteHeld(tracker.Site)
                    || !tracker.TryGetPose(out var pose)) continue;
                trackers.Add((tracker.Site, NeutralPoseCalibrator.ToReferenceLocal(referencePose, pose).position));
            }
            var frame = source.Pipeline.BodyFrame;
            var problems = new List<string>();
            var found = TrackerLayoutCheck.Find(trackers, frame.Up, frame.Right);
            // 前の向きがほぼ逆になった：前の向きを求めた組が左右逆に付いている。体の左右が逆なので、ほかの組の左右の判定は当てにならない
            bool flipped = forwardChangeDegrees >= 90f;
            if (flipped)
            {
                string pair = string.IsNullOrEmpty(forwardPair) ? "どこか" : forwardPair;
                problems.Add($"前の向きが前回から {forwardChangeDegrees:F0}° 変わりました。左右の{pair}のトラッカーが左右逆に付いているようです");
                found.RemoveAll(problem => problem.Contains("左右逆"));
            }
            else if (forwardChangeDegrees >= MaxForwardChangeDegrees)
            {
                problems.Add($"前の向きが前回から {forwardChangeDegrees:F0}° 変わりました（座り方か、トラッカーの付け方を確かめてください）");
            }
            problems.AddRange(found);
            if (problems.Count > 0) problems.Add("→ 条件の進行の欄で「トラッカーの確認」をやり直してください");
            string text = string.Join("\n", problems);
            if (problems.Count > 0)
            {
                Debug.LogWarning($"[ExtraLimb] トラッカーの位置の確認：{text.Replace("\n", " / ")}");
                Raise(SessionEventTypes.TrackerLayout, "session", "warning", "", text.Replace("\n", " / "), $"トラッカーの付け間違いの疑い：{text.Replace("\n", " / ")}",
                    ChangeOrigins.System);
            }
            layoutWarning = text;
        }

        /// <summary>使えるマッピングの型（全部位）。</summary>
        public IReadOnlyList<MappingPreset> MappingPresetList => mappingPresets;

        /// <summary>選んでいる追加肢のマッピングの型。なければ null。</summary>
        public MappingPreset CurrentMappingPreset => Selected != null ? MappingPresets.Find(mappingPresets, Selected.Config.mappingPresetId) : null;

        /// <summary>右の追加肢を Re-center して、基準位置で腕を解いた直後。</summary>
        public event Action Recentered;

        /// <summary>毎フレーム、右の追加肢を解いた直後。</summary>
        public event Action LimbSolved;

        /// <summary>右の追加肢の付け替えが終わったか、体の寸法が変わった直後（腕を解いた後）。</summary>
        public event Action MountChanged;

        /// <summary>設定の変更とできごと（イベントログの1行）。設定の変更は、変わった項目ごとに1つ出す。</summary>
        public event Action<SessionEvent> EventRaised;

        /// <summary>設定の版が進んだ直後。引数はきっかけ（イベントの種類）。記録は、ここで設定の全体を書く。</summary>
        public event Action<string> Revised;

        /// <summary>設定の版。設定・2本目の表示・身長と肩幅が変わるたびに1つ増える（フレームCSVの rev 列）。</summary>
        public int Revision => revision;

        /// <summary>パネル・ホットキーの処理の中なら panel / key:…、ほかのスクリプトから呼ばれたなら api。</summary>
        public string CurrentOrigin => origin;

        /// <summary>
        /// using の間だけ、変更の出どころを origin にする。ほかの部品のパネルのボタンから LimbSession を操作するときに使う
        /// （例：using (session.WithOrigin(ChangeOrigins.Panel)) session.RequestRecenter();）。
        /// </summary>
        public OriginScope WithOrigin(string newOrigin) => new OriginScope(this, newOrigin);

        /// <summary>WithOrigin の戻り値。Dispose で元の出どころに戻す。</summary>
        public readonly struct OriginScope : IDisposable
        {
            readonly LimbSession session;
            readonly string previous;

            internal OriginScope(LimbSession session, string origin)
            {
                this.session = session;
                previous = session != null ? session.origin : null;
                if (session != null) session.origin = origin ?? ChangeOrigins.Api;
            }

            public void Dispose()
            {
                if (session != null) session.origin = previous ?? ChangeOrigins.Api;
            }
        }

        void Awake()
        {
            if (mappingPresets == null || mappingPresets.Length == 0)
            {
                mappingPresets = Resources.LoadAll<MappingPreset>(mappingPresetResourcePath);
                Array.Sort(mappingPresets, (a, b) => string.CompareOrdinal(a.name, b.name));
            }
            if (mappingPresets.Length == 0) Debug.LogWarning($"[ExtraLimb] マッピングの型が見つかりません（Resources/{mappingPresetResourcePath}）。並進そのままで動かします", this);
            grasp = GetComponent<GraspRig>();
            if (grasp == null && createGraspRig) grasp = gameObject.AddComponent<GraspRig>();
        }

        void OnEnable()
        {
            registryHost = TrackerRegistryHost.Resolve(registryHost);
            registry = registryHost != null ? registryHost.Registry : null;
            if (registry == null) Debug.LogError("[ExtraLimb] TrackerRegistryHost がシーンにないため、追加肢を動かせません", this);
            if (avatar == null) avatar = FindFirstObjectByType<SelfAvatarRig>();
            if (limb == null || leftLimb == null)
            {
                foreach (var candidate in FindObjectsByType<ExtraLimbRig>(FindObjectsSortMode.None))
                {
                    if (candidate.Side == LimbSide.Right && limb == null) limb = candidate;
                    else if (candidate.Side == LimbSide.Left && leftLimb == null) leftLimb = candidate;
                }
            }
            if (limb == null) Debug.LogError("[ExtraLimb] 右の ExtraLimbRig がシーンにないため、追加肢を動かせません", this);
            if (bindings == null) bindings = TrackerBindingService.Find();
            if (avatar != null) avatar.BodySolved += OnBodySolved;
        }

        void OnDisable()
        {
            if (avatar != null) avatar.BodySolved -= OnBodySolved;
        }

        void OnBodySolved() => Tick(afterBody: true);

        void Start()
        {
            origin = ChangeOrigins.System;
            try
            {
                StartChannels();
            }
            finally
            {
                origin = ChangeOrigins.Api;
            }
        }

        void StartChannels()
        {
            if (limb == null || !limb.IsReady) return;
            var right = AddChannel(limb, config);
            right.Recentered += () => Recentered?.Invoke();
            right.LimbSolved += () => LimbSolved?.Invoke();
            right.MountChanged += () => MountChanged?.Invoke();
            if (leftLimb != null && leftLimb.IsReady)
            {
                // 左は右を鏡に写す（生やす位置は左右対称、入力は左の同じ部位、型は鏡に写したもの）
                left = AddChannel(leftLimb, MirrorForLeft(right.Config, leftConfig));
                left.SetActive(false);
                if (twoLimbs) SetTwoLimbs(true);
            }

            body = right.Mount != null ? right.Mount.Registry.Body : FindFirstObjectByType<BodyFrameProvider>();
            if (body != null) body.CalibrationChanged += OnCalibrationChanged;
            ApplyHandLengthToLimbs();
        }

        // 追加肢の手を、本来の手と同じ長さにする（アバターの大きさが変わったときも入れ直す）
        void ApplyHandLengthToLimbs()
        {
            if (body == null || !body.IsReady) return;
            foreach (var channel in channels)
                if (channel.Limb != null) channel.Limb.HandLength = body.Calibration.HandLength;
        }

        LimbChannel AddChannel(ExtraLimbRig rig, LimbRuntimeConfig channelConfig)
        {
            var channel = new LimbChannel(this, rig, channelConfig);
            channels.Add(channel);
            channel.Start(MarkerColors[(channels.Count - 1) % MarkerColors.Length]);
            // 設定の型がその部位のものでなければ、部位の既定の型にする
            if (MappingPresets.Find(MappingPresets.ForSite(mappingPresets, channel.Config.inputSite), channel.Config.mappingPresetId) == null)
                SelectMappingPreset(channel, MappingPresets.Default(mappingPresets, channel.Config.inputSite));
            return channel;
        }

        void OnDestroy()
        {
            foreach (var channel in channels) channel.Dispose();
            if (body != null) body.CalibrationChanged -= OnCalibrationChanged;
        }

        void OnCalibrationChanged()
        {
            ApplyHandLengthToLimbs();
            foreach (var channel in channels) channel.OnGeometryChanged();
        }

        // ---- 追加肢の選択と2本目 ----

        /// <summary>パネルとホットキーで設定する追加肢を選ぶ（0=右、1=左）。</summary>
        public void Select(int index)
        {
            if (index < 0 || index >= channels.Count || !channels[index].Active) return;
            var previous = Selected;
            selected = index;
            assignMessage = "";
            if (previous != Selected)
                Raise(SessionEventTypes.Select, Selected.Subject, "selected", previous?.Subject, Selected.Subject, $"{Selected.Label}の追加肢を設定します");
        }

        /// <summary>右・左の追加肢を、設定する追加肢に選ぶ（その側の追加肢を動かしていなければ何もしない）。</summary>
        public void SelectSide(LimbSide side)
        {
            for (int i = 0; i < channels.Count; i++)
                if (channels[i].Side == side) Select(i);
        }

        /// <summary>
        /// 左の追加肢を動かすか。出すときは右の設定を鏡に写す（MirrorLeftFromRight）。止めると隠し、選択を右に戻す。
        /// 実験（2026-11-13 から左右2本）では常に出す。
        /// </summary>
        public void SetTwoLimbs(bool on)
        {
            if (left == null || TwoLimbs == on) return;
            left.SetActive(on);
            // 左右で受け持つかが変わるので、ゲインを決め直す
            InvalidateGains();
            Raise(SessionEventTypes.TwoLimbs, left.Subject, "active", Bool(!on), Bool(on), on ? "左の追加肢を出しました" : "左の追加肢を隠しました");
            if (on)
            {
                MirrorLeftFromRight();
            }
            else if (Selected == left)
            {
                Select(0);
            }
            Revise(SessionEventTypes.TwoLimbs);
            Debug.Log($"[ExtraLimb] 左の追加肢を{(on ? "動かします" : "隠します")}");
        }

        /// <summary>
        /// 左の追加肢の設定を、右の設定を鏡に写したものにする（生やす位置は同じ、入力は左の同じ部位、型は鏡に写す、ゲインは同じ）。
        /// 左の把持トリガーなど、左だけの設定は残す。
        /// </summary>
        public void MirrorLeftFromRight()
        {
            if (left == null || Primary == null || left == Primary) return;
            Apply(left, MirrorForLeft(Primary.Config, left.Config));
        }

        /// <summary>右の設定 right を鏡に写した、左の追加肢の設定（leftCurrent の把持トリガーとフィルタは残す）。</summary>
        public static LimbRuntimeConfig MirrorForLeft(LimbRuntimeConfig right, LimbRuntimeConfig leftCurrent)
        {
            var next = right.Clone();
            next.inputSite = BodySites.OnSide(right.inputSite, left: true);
            next.inputSourceId = "";
            next.axisMapping = right.axisMapping.Mirrored();
            if (leftCurrent != null)
            {
                next.grasp = leftCurrent.Clone().grasp;
                next.filter = leftCurrent.Clone().filter;
            }
            return next;
        }

        /// <summary>左の追加肢が、右の設定を鏡に写したものになっているか。</summary>
        public bool LeftMirrorsRight()
        {
            if (left == null || Primary == null) return false;
            var expected = MirrorForLeft(Primary.Config, left.Config);
            var config = left.Config;
            return config.attachPointId == expected.attachPointId && config.inputSite == expected.inputSite
                   && string.IsNullOrEmpty(config.inputSourceId) && config.mappingPresetId == expected.mappingPresetId
                   && Mathf.Approximately(config.positionGain, expected.positionGain);
        }

        // ---- 設定 ----

        /// <summary>選んでいる追加肢の設定を差し替える。</summary>
        public void Apply(LimbRuntimeConfig newConfig) => Apply(Selected, newConfig);

        /// <summary>
        /// 追加肢1本の設定を差し替える（複製して持つ）。設定の変更はすべてここを通る（計画書の設計方針、Step 4-1）。
        /// 変わった項目ごとにイベント（config）を出し、何か変わっていれば設定の版を1つ進める。
        /// Attach Point が見つからないなどで設定どおりにならなかった項目は、実際の値を記録する。
        /// </summary>
        public void Apply(LimbChannel channel, LimbRuntimeConfig newConfig)
        {
            if (channel == null || newConfig == null) return;
            var before = channel.Config.Clone();
            channel.Apply(newConfig);
            var changes = ConfigFields.Diff(before, channel.Config);
            if (changes.Count == 0) return;
            foreach (var change in changes)
                Raise(SessionEventTypes.Config, channel.Subject, change.path, change.oldValue, change.newValue,
                    $"{channel.Label}の追加肢：{change.path} を {change.oldValue} から {change.newValue} に");
            Revise(SessionEventTypes.Config);
        }

        /// <summary>F1〜 に対応する Attach Point（0 始まり、AttachPointRegistry の順）へ付け替える。左右とも同じ位置にする。</summary>
        public void SelectAttachPoint(int index)
        {
            var mount = Primary?.Mount;
            if (mount == null) return;
            var definition = mount.Registry.Get(index);
            if (definition == null) return;
            foreach (var channel in channels)
            {
                if (channel.Config.attachPointId == definition.id) continue;
                var next = channel.Config.Clone();
                next.attachPointId = definition.id;
                Apply(channel, next);
            }
            Debug.Log($"[ExtraLimb] 追加肢：生やす位置を「{definition.displayName}」（{definition.id}）に変えます");
        }

        /// <summary>
        /// 選んでいる追加肢の入力の部位を変える（Ctrl+1〜）。トラッカーは部位の割り当てから探す。変えたら Re-center する。
        /// マッピングの型とゲインは、その部位の既定の型のものにする。
        /// </summary>
        public void SelectInputSite(BodySite site)
        {
            var channel = Selected;
            // 左の追加肢は左の同じ部位で動かす（一覧は右の部位で持っている）
            if (channel != null) site = BodySites.OnSide(site, channel.Side == LimbSide.Left);
            if (channel == null || (site == channel.Config.inputSite && string.IsNullOrEmpty(channel.Config.inputSourceId))) return;
            var next = channel.Config.Clone();
            next.inputSite = site;
            next.inputSourceId = "";
            var preset = MappingPresets.Default(mappingPresets, site);
            if (preset != null) SetPreset(next, preset);
            Apply(channel, next);
            Debug.Log($"[ExtraLimb] {channel.Label}の追加肢：入力を「{BodySiteNames.Japanese(site)}」にします（型：{(preset != null ? preset.displayName : "なし")}）");
        }

        /// <summary>選んでいる追加肢のマッピングの型を選ぶ。型の割り当てとゲインの初期値を設定に入れる（軸ごとの反転は消える）。</summary>
        public void SelectMappingPreset(MappingPreset preset) => SelectMappingPreset(Selected, preset);

        void SelectMappingPreset(LimbChannel channel, MappingPreset preset)
        {
            if (channel == null || preset == null) return;
            var next = channel.Config.Clone();
            SetPreset(next, preset);
            Apply(channel, next);
            Debug.Log($"[ExtraLimb] {channel.Label}の追加肢：マッピングの型を「{preset.displayName}」（{preset.id}）にします。{preset.mapping}、Gp {preset.gain:F1}");
        }

        /// <summary>選んでいる追加肢を、同じ入力の部位の次のマッピングの型にする（P）。</summary>
        public void CycleMappingPreset()
        {
            var channel = Selected;
            if (channel != null) SelectMappingPreset(channel, MappingPresets.Next(mappingPresets, channel.Config.inputSite, channel.Config.mappingPresetId));
        }

        /// <summary>選んでいる追加肢の、手先の軸（0=右、1=上、2=前）の向きを反転する。</summary>
        public void ToggleInverted(int axis)
        {
            var channel = Selected;
            if (channel == null || axis < 0 || axis > 2 || !channel.Config.axisMapping[axis].IsUsed) return;
            var next = channel.Config.Clone();
            next.axisMapping = channel.Config.axisMapping.WithInverted(axis);
            Apply(channel, next);
            Debug.Log($"[ExtraLimb] {channel.Label}の追加肢：手先の{HandAxisNames[axis]}を{(next.axisMapping.IsInverted(axis) ? "反転" : "元の向き")}にします（{next.axisMapping}）");
        }

        static void SetPreset(LimbRuntimeConfig target, MappingPreset preset)
        {
            target.mappingPresetId = preset.id;
            target.axisMapping = MappingPresets.MappingFor(preset, target.inputSite);
            target.positionGain = preset.gain;
        }

        /// <summary>選んでいる追加肢の位置ゲイン G_p を変える（0.5〜5）。</summary>
        public void SetPositionGain(float gain)
        {
            var channel = Selected;
            if (channel == null) return;
            var next = channel.Config.Clone();
            next.positionGain = Mathf.Clamp(gain, 0.5f, 5f);
            Apply(channel, next);
        }

        /// <summary>
        /// 最近振ったトラッカーを、選んでいる追加肢の入力の部位に割り当てる。その部位を使っていたトラッカーは未割り当てに戻る。
        /// 割り当てると入力が変わるので、次の計算で Re-center する。
        /// </summary>
        public bool AssignRecentlyMovedTracker()
        {
            var channel = Selected;
            if (channel == null) return false;
            string id = motion.RecentlyMoved(Time.unscaledTime, recentMotionSeconds);
            string site = BodySiteNames.Japanese(channel.Config.inputSite);
            if (bindings == null || id == null)
            {
                assignMessage = bindings == null ? "TrackerBindingService がないため割り当てられません" : $"{site}のトラッカーを振ってから押してください";
                return false;
            }
            string previous = bindings.Assign(id, channel.Config.inputSite);
            motion.ClearRecent();
            assignMessage = $"{id} を「{site}」にしました" + (previous != null ? $"（{previous} は未割り当てに戻しました）" : "");
            Raise(SessionEventTypes.TrackerAssign, channel.Subject, channel.Config.inputSite.ToString(), previous, id, assignMessage);
            return true;
        }

        /// <summary>選んでいる追加肢の基準を順に切り替える：部屋 → 入力と同じ空間の腰（・胸）のトラッカー → 部屋。</summary>
        public void CycleReference()
        {
            var channel = Selected;
            if (channel == null || registry == null || !registry.TryGet(channel.InputId, out var input)) return;
            var options = new List<string> { "" };
            foreach (var source in registry.Sources)
                if (source.Space == input.Space && source.Id != input.Id && (source.Site == BodySite.Waist || source.Site == BodySite.Chest))
                    options.Add(source.Id);
            int index = options.IndexOf(channel.Config.referenceSourceId ?? "");
            var next = channel.Config.Clone();
            next.referenceSourceId = options[(index + 1) % options.Count];
            Apply(channel, next);
        }

        /// <summary>参加者の身長・肩幅（cm）を入れて、アバターと Attach Point を拡縮する（手の長さはそのまま）。</summary>
        public bool ApplyBodyDimensions(float heightCm, float shoulderWidthCm)
        {
            if (body == null || !body.IsReady) return false;
            return ApplyBodyDimensions(heightCm, shoulderWidthCm, body.Calibration.HandLength * 100f);
        }

        /// <summary>参加者の身長・肩幅・手の長さ（cm）を入れて、アバターと Attach Point、本来の手と追加肢の手を拡縮する。</summary>
        public bool ApplyBodyDimensions(float heightCm, float shoulderWidthCm, float handLengthCm)
        {
            if (body == null) return false;
            var old = BodyValuesCm();
            bool ok = body.ApplyBodyDimensions(heightCm * 0.01f, shoulderWidthCm * 0.01f, RoundHandCm(handLengthCm) * 0.01f);
            bodyMessage = ok
                ? $"反映しました（アバターの拡縮 {body.Calibration.AvatarScale:F2}）"
                : $"範囲外です（身長 {BodyCalibration.MinHeight * 100f:F0}〜{BodyCalibration.MaxHeight * 100f:F0} cm、肩幅 {BodyCalibration.MinShoulderWidth * 100f:F0}〜{BodyCalibration.MaxShoulderWidth * 100f:F0} cm、" +
                  $"手の長さ {BodyCalibration.MinHandLength * 100f:F0}〜{BodyCalibration.MaxHandLength * 100f:F0} cm）";
            if (ok) RaiseBodyChange(old);
            return ok;
        }

        /// <summary>身長・肩幅をモデルの大きさに、手の長さを初期値に戻す。</summary>
        public void ResetBodyDimensions()
        {
            if (body == null) return;
            var old = BodyValuesCm();
            body.ResetBodyDimensions();
            bodyMessage = "モデルの大きさに戻しました";
            RaiseBodyChange(old);
        }

        /// <summary>手の長さ（cm。手首から中指の先まで。本来の手と追加肢の手の両方）を変える。範囲外なら false。</summary>
        public bool SetHandLength(float handLengthCm)
        {
            if (body == null) return false;
            var old = BodyValuesCm();
            bool ok = body.SetHandLength(RoundHandCm(handLengthCm) * 0.01f);
            bodyMessage = ok ? "" : $"手の長さは {BodyCalibration.MinHandLength * 100f:F0}〜{BodyCalibration.MaxHandLength * 100f:F0} cm にしてください";
            if (ok) RaiseBodyChange(old);
            return ok;
        }

        // 手の長さは 0.1 cm 単位にする
        static float RoundHandCm(float cm) => Mathf.Round(cm * 10f) / 10f;

        (float height, float shoulder, float hand) BodyValuesCm() =>
            (body.Calibration.Height * 100f, body.Calibration.ShoulderWidth * 100f, body.Calibration.HandLength * 100f);

        void RaiseBodyChange((float height, float shoulder, float hand) old)
        {
            float height = body.Calibration.Height * 100f, shoulder = body.Calibration.ShoulderWidth * 100f;
            bool changed = false;
            float hand = body.Calibration.HandLength * 100f;
            if (!Mathf.Approximately(old.hand, hand))
            {
                Raise(SessionEventTypes.Body, "session", "hand_length_cm", Number(old.hand), Number(hand), $"手の長さを {hand:F1} cm に");
                changed = true;
            }
            if (!Mathf.Approximately(old.height, height))
            {
                Raise(SessionEventTypes.Body, "session", "height_cm", Number(old.height), Number(height), $"身長を {height:F1} cm に（アバターの拡縮 {body.Calibration.AvatarScale:F3}）");
                changed = true;
            }
            if (!Mathf.Approximately(old.shoulder, shoulder))
            {
                Raise(SessionEventTypes.Body, "session", "shoulder_width_cm", Number(old.shoulder), Number(shoulder), $"肩幅を {shoulder:F1} cm に");
                changed = true;
            }
            if (changed) Revise(SessionEventTypes.Body);
        }

        /// <summary>
        /// 次の計算で、動かしているすべての追加肢の今の姿勢を変位0にする。
        /// 実験者・参加者の Re-center では、アバターもその姿勢で座り直す（SelfAvatarRig.Seat。2026-12-03）。
        /// 課題の開始の自動の Re-center では座り直さない（同じブロックの条件で追加肢の付け根が動かないように。ブロックの最初は ConditionRunner が座り直す）。
        /// </summary>
        public void RequestRecenter()
        {
            if (origin != ChangeOrigins.TrialStart && origin != ChangeOrigins.System && origin != ChangeOrigins.Replay) SeatAvatar();
            foreach (var channel in channels) channel.RequestRecenter();
            Raise(SessionEventTypes.RecenterRequest, TwoLimbs ? "both" : Primary?.Subject, message: "Re-center を頼みました");
        }

        /// <summary>参加者のアバター（なければ null）。</summary>
        public SelfAvatarRig Avatar => avatar;

        /// <summary>アバターを今の頭の位置と向きで座り直させる（座った姿勢のとき。次に体を解くときから効く）。</summary>
        public void SeatAvatar()
        {
            if (avatar == null || !avatar.Seated || !avatar.Seat()) return;
            string pelvis = avatar.TryGetSeatPelvis(out var pose)
                ? $"{Number(pose.position.x * 100f)} {Number(pose.position.y * 100f)} {Number(pose.position.z * 100f)}"
                : "";
            Raise(SessionEventTypes.Body, "session", "seat_pelvis_cm", "", pelvis, $"アバターを今の頭の位置で座り直させました（腰 {pelvis} cm）");
        }

        /// <summary>次の計算で、選んでいる追加肢の入力の変位の水平成分を「前」として記録する。</summary>
        public void RequestRecordForward()
        {
            var channel = Selected;
            if (channel == null) return;
            channel.RequestRecordForward();
            Raise(SessionEventTypes.ForwardRequest, channel.Subject, message: "前の記録を頼みました");
        }

        // 前を記録したら保存し、同じ基準を使うほかの追加肢にも同じ前の向きを使う
        internal void OnForwardRecorded(LimbChannel source)
        {
            if (bindings != null) bindings.SaveForward(source.ReferenceId, source.Pipeline.BodyFrame.Forward);
            foreach (var channel in channels)
                if (channel != source && channel.ReferenceId == source.ReferenceId) channel.LoadForward();
        }

        // ---- イベント ----

        /// <summary>イベントを出す。origin を省くと、今の変更の出どころ（panel / key:… / api / system）。</summary>
        internal void Raise(string type, string subject, string key = "", string oldValue = "", string newValue = "", string message = "", string originOverride = null)
        {
            EventRaised?.Invoke(new SessionEvent(type, subject, originOverride ?? origin, key, oldValue, newValue, message));
        }

        /// <summary>
        /// ほかの部品（実験者パネルなど）のできごとをイベントとして出す（記録に残る）。出どころは今の出どころ（WithOrigin で付ける）。
        /// </summary>
        public void Report(string type, string subject, string key = "", string oldValue = "", string newValue = "", string message = "") =>
            Raise(type, subject, key, oldValue, newValue, message);

        void Revise(string reason)
        {
            revision++;
            Revised?.Invoke(reason);
        }

        static string Bool(bool value) => value ? "true" : "false";
        static string Number(float value) => ConfigFields.FormatValue((float)Math.Round(value, 2));

        /// <summary>今の設定の全体（記録用）。</summary>
        public SessionSnapshot CreateSnapshot(string reason = "")
        {
            var snapshot = new SessionSnapshot
            {
                revision = revision,
                reason = reason ?? "",
                twoLimbs = TwoLimbs,
                selected = Selected?.Subject ?? "",
                autoForwardFromSides = autoForwardFromSides,
                limbs = new LimbSnapshot[channels.Count],
            };
            if (body != null && body.IsReady)
            {
                snapshot.heightCm = body.Calibration.Height * 100f;
                snapshot.shoulderWidthCm = body.Calibration.ShoulderWidth * 100f;
                snapshot.avatarScale = body.Calibration.AvatarScale;
                snapshot.handLengthCm = body.Calibration.HandLength * 100f;
            }
            for (int i = 0; i < channels.Count; i++)
            {
                var channel = channels[i];
                var pipeline = channel.Pipeline;
                var neutral = pipeline.Calibrator.NeutralLocalPose;
                snapshot.limbs[i] = new LimbSnapshot
                {
                    limb = channel.Subject,
                    active = channel.Active,
                    inputId = channel.InputId ?? "",
                    referenceId = channel.ReferenceId ?? "",
                    config = channel.Config.Clone(),
                    stateSaved = true,
                    recentered = pipeline.Calibrator.IsCalibrated,
                    neutralPosition = neutral.position,
                    neutralRotation = neutral.rotation,
                    hasForward = pipeline.BodyFrame.HasForward,
                    forward = pipeline.BodyFrame.HasForward ? pipeline.BodyFrame.Forward : Vector3.zero,
                    hasKneeSegment = pipeline.KneeExtension.HasNeutral,
                    kneeSegment = pipeline.KneeExtension.NeutralSegment,
                    axisGains = pipeline.AxisGains,
                };
            }
            return snapshot;
        }

        // ---- 毎フレーム ----

        void Update()
        {
            if (registry == null) return;
            motion.ThresholdMetersPerSecond = movingThresholdCmPerSecond * 0.01f;
            motion.Update(registry, Time.unscaledDeltaTime, Time.unscaledTime, source => source is IAssignableSite);
        }

        // 体を解いた通知が来なかったフレーム（アバターがないなど）はここで計算する。実行順を VRIK（9998）より後にしてある
        void LateUpdate()
        {
            if (lastTickFrame != Time.frameCount) Tick(afterBody: false);
        }

        void Tick(bool afterBody)
        {
            if (lastTickFrame == Time.frameCount) return;
            lastTickFrame = Time.frameCount;
            tickedAfterBody = afterBody;
            if (registry == null) return;
            foreach (var channel in channels) channel.Tick(registry, showTargetMarker);
        }

        // ---- 表示 ----

        internal Transform CreateMarker(string markerName, Color color, float size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = markerName;
            Destroy(go.GetComponent<Collider>());
            // IKターゲットの目印は実験者のための可視化なので、モニタにだけ描く（Step 4-2b）
            go.layer = DisplayLayers.MonitorOnly;
            go.transform.SetParent(transform, false);
            go.transform.localScale = Vector3.one * size;
            var material = new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default"));
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            material.color = color;
            go.GetComponent<Renderer>().material = material;
            return go.transform;
        }

        /// <summary>ソースの表示名（例：右足首（LHR-…・SteamVR）、部屋（SteamVR））。</summary>
        public string DescribeSource(string id)
        {
            if (id == null || registry == null || !registry.TryGet(id, out var source)) return "なし";
            if (source is FixedPoseSource) return $"部屋（{source.Space}）";
            return $"{BodySiteNames.Japanese(source.Site)}（{id}・{source.Space}）";
        }
    }
}
