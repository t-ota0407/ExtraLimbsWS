using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ExtraLimb.Core;
using ExtraLimb.Limb;
using ExtraLimb.Tracking;
using UnityEngine;

namespace ExtraLimb.Experiment
{
    /// <summary>条件の進行の段階（Step 4-3）。</summary>
    public enum TrialPhase
    {
        /// <summary>条件を読み込んでいない（提示順がないか、1つ目を読み込む前）。</summary>
        Idle,

        /// <summary>条件を読み込んだ。Re-center と動かし方の説明をして、開始を待つ。</summary>
        Ready,

        /// <summary>前半の前の案内とカウントダウン。</summary>
        Lead,

        /// <summary>前半（追加肢だけ）。</summary>
        Segment1,

        /// <summary>後半の前の案内とカウントダウン。</summary>
        Interlude,

        /// <summary>後半（本来の腕も使う）。</summary>
        Segment2,

        /// <summary>口頭評価の入力を待つ。</summary>
        Rating,

        /// <summary>条件を終えた（次へを待つ）。</summary>
        Done,

        /// <summary>入力部位のブロックの間の休憩。</summary>
        Break,

        /// <summary>すべての条件を終えた。</summary>
        Finished,

        /// <summary>開始（または練習）の前に、参加者が楽な姿勢で止まるのを待つ。止まったら Re-center して Lead へ（2026-11-15）。</summary>
        Settle,
    }

    /// <summary>提示順の中の各条件の状態。</summary>
    public enum ConditionStatus
    {
        NotRun,
        Aborted,
        Done,
    }

    /// <summary>
    /// 条件の進行（Step 4-3、計画書の1.3〜1.5）。参加者IDから提示順を作り、条件を1つずつ読み込み、
    /// 前半1分（追加肢だけ）・後半1分（本来の腕も使う）を時間どおりに進め、口頭評価3項目を受け取る。
    /// <list type="bullet">
    /// <item>提示順：ConditionSequence（入力部位ごとのブロック。ブロックの順はラテン方格、ブロックの中はランダム）。sequence.json に保存する。</item>
    /// <item>条件の読み込み：右の追加肢の生やす位置・入力部位・マッピングの型（ゲインは型の初期値）を LimbSession.Apply で変える。2本目は隠す。</item>
    /// <item>課題の時間：TrialTimeline。HMD の案内とカウントダウンは IParticipantNotice（HmdNotice）に出す。前半・後半の始めと終わりは IConditionTask（Step 5-1）に知らせる。</item>
    /// <item>記録：できごとは LimbSession のイベント（events.csv）、条件ごとの1行は conditions.csv。</item>
    /// </list>
    /// 操作は実験者パネルとホットキー（N / Backspace（PageDown / PageUp でも）、Enter、Esc、R、B、数字キー）から呼ぶ。
    /// <para>
    /// モード（WorkshopMode、2026-11-12）：デモでは提示順を使わず、今の設定のままの練習（リーチング課題）だけを行う。
    /// 実験では、生やす位置 × 入力部位の条件（入力部位ごとの型は ExperimentDesign で1つ）を提示順どおりに進める。
    /// 2026-12-09 から入力部位は足首・膝・肩の3つ（肘を外した）で9条件・3ブロック。
    /// 実験モードに入ると記録を始め、読み込んである条件の設定に戻す。
    /// </para>
    /// <para>
    /// 追加肢は左右2本（2026-11-13）。条件の入力部位（右の部位で持つ）で右の追加肢を、左の同じ部位で左の追加肢を動かし、
    /// 左の設定は右を鏡に写す（LimbSession.MirrorLeftFromRight）。トラッカーは trackerCount 台（2026-12-09 から6台：左右の肩・膝・足首）。
    /// 全部の入力部位の左右が台数に収まれば最初に全部を付けて確認し、付け替えない。収まらなければ、提示順の順に台数に収まるブロックの組ごとに付け、
    /// 次の組の前の休憩で付け替える（TrackerGroups・TrackerSwaps。2026-11-13〜12-08 は4台で、3つ目のブロックの前に付け替えていた）。
    /// 実験モードでは左右どちらの入力も必須（2026-12-09）。左のトラッカーなしで右だけで行うのはデモモードだけ。
    /// </para>
    /// <para>
    /// 間違いを防ぐ仕組み（2026-11-15）：
    /// トラッカーは、付けた後と付け替えた後に「トラッカーの確認」（TrackerCheck。部位を1つずつ動かしてもらい、動いたトラッカーを割り当てる）をする。
    /// 開始（Enter）は、体の寸法・そのブロックの部位のトラッカーの確認・入力の追跡がそろっていなければ断り、理由を出す（CanStart）。
    /// 開始すると、参加者が楽な姿勢で止まるのを待って Re-center してから案内とカウントダウンに進む（Settle）。
    /// ブロックの最初の開始では、休憩で座り直したのに合わせてリーチング課題の円を置き直す（IConditionTask.Relayout）。
    /// </para>
    /// </summary>
    [DefaultExecutionOrder(10030)]
    public class ConditionRunner : MonoBehaviour
    {
        public const string ConditionsFileName = "conditions.csv";
        public const string SequenceFileName = "sequence";

        /// <summary>conditions.csv の列。時刻は events.csv の time と同じ（記録の開始からの秒）。</summary>
        public static readonly string[] ConditionColumns =
        {
            "participant", "latin_row", "order", "code", "block", "block_site", "index_in_block",
            "attach_point", "input_site", "mapping", "gain", "matches_condition", "attempt", "status",
            "loaded_time", "start_time", "seg1_start", "seg1_end", "seg2_start", "seg2_end",
            "seg1_hits", "seg2_hits", "rating_ease", "rating_body", "rating_fatigue", "recenter_requests", "note", "limbs",
            "limbs_driven",
        };

        [Tooltip("空なら同じ GameObject かシーンから探す")]
        [SerializeField] LimbSession session;
        [Tooltip("空ならシーンから探す")]
        [SerializeField] ExperimentRecorder recorder;
        [Tooltip("参加者への通知（IParticipantNotice）。空ならシーンから探す（HmdNotice）")]
        [SerializeField] MonoBehaviour noticeTarget;
        [Tooltip("課題（IConditionTask）。空ならシーンから探す（Step 5-1 のリーチング課題）")]
        [SerializeField] MonoBehaviour taskTarget;
        [SerializeField] TrialTiming timing = new TrialTiming();
        [SerializeField, Tooltip("参加者に付けておくトラッカーの台数。全部の入力部位の左右が収まれば、最初に全部を確認して付け替えない（2026-12-09 から6台）")]
        int trackerCount = 6;
        [Tooltip("提示順を作ったとき、記録を参加者IDの名前のフォルダで始め直す")]
        [SerializeField] bool restartRecordingWithParticipant = true;
        [Tooltip("再生を始めたときのモード。デモなら記録を自動で始めない（実験モードに切り替えたときに始める）")]
        [SerializeField] WorkshopMode startMode = WorkshopMode.Demo;
        [Tooltip("実験で入力部位ごとに使う型を保存するファイル（Application.persistentDataPath/ExtraLimb/ の下）")]
        [SerializeField] string designFileName = "experiment_design.json";

        [Header("HMD に出す文")]
        [SerializeField] string conditionChangedText = "条件が変わります";
        [SerializeField] string segment1Text = "追加肢だけで触れます";
        [SerializeField] string segment2Text = "次は両手も使えます";
        [SerializeField] string startText = "はじめ";
        [SerializeField] string endText = "おわり";
        [SerializeField] string abortText = "中断します";
        [SerializeField] string breakText = "休憩です";
        [SerializeField] string finishedText = "すべて終わりました";

        // 間違いを防ぐ仕組み（2026-11-15）。シーンに保存しないよう定数にする
        const float SettleMaxSpeed = 0.03f;
        const float SettleMaxAngularSpeed = 15f;
        const float SettleHoldSeconds = 0.5f;
        const float TrackerCheckPauseSeconds = 0.8f;
        const string SettleText = "楽な姿勢で止まってください";
        const string SettleFeetText = "楽な姿勢で、両足をそろえて止まってください";
        const string TrackerCheckDoneText = "確認できました";
        // 左の部位を確かめる番で、残りの左の部位に割り振れるトラッカーが足りない状態がこれ（秒）続いたら、左はトラッカーなしとして飛ばす（2026-11-20）
        const float LeftShortageSeconds = 1f;

        readonly TrackerCheck trackerCheck = new TrackerCheck();
        readonly StillnessDetector stillness = new StillnessDetector
            { MaxSpeed = SettleMaxSpeed, MaxAngularSpeed = SettleMaxAngularSpeed, HoldSeconds = SettleHoldSeconds };
        readonly HashSet<BodySite> verifiedSites = new HashSet<BodySite>();
        // トラッカーの確認で「トラッカーなし」とした左の部位（右の追加肢だけで行う。左の追加肢は止める。2026-11-20）
        readonly HashSet<BodySite> absentSites = new HashSet<BodySite>();
        float leftShortageSince = -1f;
        readonly List<(string, Vector3)> checkPositions = new List<(string, Vector3)>();
        readonly List<(string, bool, Pose)> settlePoses = new List<(string, bool, Pose)>();
        bool settlePractice, settledByHand;
        float trackerCheckResumeAt;
        int ringBlock = -1;

        // 可動域のキャリブレーション（2026-12-02）
        const string RangeDoneText = "記録できました";
        const string RangeWaitText = "少しお待ちください";
        readonly RangeCalibrationRun rangeRun = new RangeCalibrationRun();
        // 楽な姿勢を記録するときに自分で頼んだ Re-center（その Re-center ではやり直さない）
        bool rangeOwnRecenterPending;
        string rangeError = "";
        // 測っている間は、左右どちらかのコントローラーのトリガーでも記録する（B と同じ。2026-12-03）。記録できたらそのコントローラーを短く振動させる
        const float RangeTriggerOn = 0.6f, RangeTriggerOff = 0.4f;
        const float RangeHapticAmplitude = 0.5f, RangeHapticSeconds = 0.08f;
        readonly HysteresisSwitch[] rangeTriggers =
            { new HysteresisSwitch(RangeTriggerOn, RangeTriggerOff), new HysteresisSwitch(RangeTriggerOn, RangeTriggerOff) };

        readonly TrialTimeline timeline = new TrialTimeline();
        readonly List<TrialCue> cueBuffer = new List<TrialCue>();
        readonly ConditionRating rating = new ConditionRating();
        readonly CsvRow row = new CsvRow();
        readonly int?[] hits = new int?[2];

        ConditionPlan plan;
        ConditionStatus[] statuses = Array.Empty<ConditionStatus>();
        int[] attempts = Array.Empty<int>();
        int currentIndex = -1;
        TrialPhase phase = TrialPhase.Idle;
        TrialPhase phaseBeforePractice;
        bool practice;
        int practiceCount;
        bool matchesAtStart;
        int drivenAtStart;
        int recenterRequests;
        float breakStartedAt;
        double loadedAt = double.NaN, startedAt = double.NaN;
        double seg1Start = double.NaN, seg1End = double.NaN, seg2Start = double.NaN, seg2End = double.NaN;
        string message = "";
        IParticipantNotice notice;
        IConditionTask task;
        WorkshopMode mode;
        bool modeInitialized;
        ExperimentDesign design;

        /// <summary>今の提示順（なければ null）。</summary>
        public ConditionPlan Plan => plan;

        public bool HasPlan => plan != null && plan.Count > 0;

        /// <summary>読み込んでいる条件の番号（0 始まり。読み込んでいなければ -1）。</summary>
        public int CurrentIndex => currentIndex;

        /// <summary>読み込んでいる条件（なければ null）。</summary>
        public ConditionSpec Current => plan != null && currentIndex >= 0 && currentIndex < plan.Count ? plan.conditions[currentIndex] : null;

        public TrialPhase Phase => phase;

        /// <summary>課題の途中か（開始の前の待ち・案内・カウントダウン・前半・後半）。</summary>
        public bool IsRunning => phase == TrialPhase.Settle || phase == TrialPhase.Lead || phase == TrialPhase.Segment1 || phase == TrialPhase.Interlude
                                 || phase == TrialPhase.Segment2;

        /// <summary>練習（今の設定で、提示順に数えない）の途中か（開始の前の待ちを含む）。</summary>
        public bool IsPractice => practice || (phase == TrialPhase.Settle && settlePractice);

        /// <summary>トラッカーの確認（2026-11-15）。</summary>
        public TrackerCheck TrackerCheck => trackerCheck;

        /// <summary>開始の前に、参加者が止まり続けている秒。</summary>
        public float SettleStillSeconds => stillness.StillSeconds;

        /// <summary>開始の前の待ちで、止まったとみなすまでの秒。</summary>
        public float SettleHoldTime => SettleHoldSeconds;

        /// <summary>この提示順で、ブロックの始めに円を置き直した最後のブロック（まだなら -1）。</summary>
        public int RingBlock => ringBlock;

        /// <summary>今の区間（0＝区間の外、1＝前半、2＝後半）。</summary>
        public int Segment => timeline.Segment;

        /// <summary>本来の手で触れても数えるか（後半だけ）。</summary>
        public bool NaturalHandsCount => Segment == 2;

        /// <summary>今の区間の残りの秒。</summary>
        public double SegmentRemaining => timeline.SegmentRemaining(Now);

        /// <summary>次の区間（前半・後半）が始まるまでの秒（区間の前の案内・カウントダウンの間だけ。ほかは 0）。</summary>
        public double SecondsToSegmentStart
        {
            get
            {
                double now = Now;
                double start = phase == TrialPhase.Lead ? timeline.TimeOf(TrialCue.Segment1Start)
                    : phase == TrialPhase.Interlude ? timeline.TimeOf(TrialCue.Segment2Start) : double.NaN;
                return double.IsNaN(start) ? 0 : Math.Max(0, start - now);
            }
        }

        /// <summary>次の区切り（区間の始まりなど）までの秒。</summary>
        public double UntilNextCue => timeline.UntilNext(Now);

        public ConditionRating Rating => rating;

        public TrialTiming Timing => timing;

        /// <summary>最後のメッセージ（パネルに出す）。</summary>
        public string Message => message;

        /// <summary>条件を読み込んでから、実験者が Re-center した回数。</summary>
        public int RecenterRequestsSinceLoad => recenterRequests;

        /// <summary>休憩に入ってからの秒。</summary>
        public float BreakElapsed => phase == TrialPhase.Break ? Time.unscaledTime - breakStartedAt : 0f;

        /// <summary>前半・後半の到達数（課題がないか、まだなら null）。</summary>
        public int? HitsInSegment(int segment) => segment == 1 || segment == 2 ? hits[segment - 1] : null;

        public ConditionStatus StatusOf(int index) => index >= 0 && index < statuses.Length ? statuses[index] : ConditionStatus.NotRun;

        public int AttemptsOf(int index) => index >= 0 && index < attempts.Length ? attempts[index] : 0;

        /// <summary>練習をした回数（提示順を作り直すと0に戻る）。</summary>
        public int PracticeCount => practiceCount;

        /// <summary>終えた条件の数。</summary>
        public int DoneCount
        {
            get
            {
                int count = 0;
                foreach (var status in statuses)
                    if (status == ConditionStatus.Done) count++;
                return count;
            }
        }

        /// <summary>今の右の追加肢の設定が、読み込んだ条件と同じか（2本目を出していても違うとみなす）。</summary>
        public bool MatchesCurrent => Matches(Current);

        /// <summary>今のモード（デモ／実験）。</summary>
        public WorkshopMode Mode => mode;

        public bool IsExperimentMode => mode == WorkshopMode.Experiment;

        /// <summary>条件で決まる設定（生やす位置・入力部位・型・反転・ゲイン・2本目）を、パネルとホットキーから変えられないか（実験モード）。</summary>
        public bool ConditionSettingsLocked => IsExperimentMode;

        /// <summary>実験で入力部位ごとに使う型。</summary>
        public ExperimentDesign Design => design ??= new ExperimentDesign();

        /// <summary>実験で入力部位ごとに使う型を保存するファイル。</summary>
        public string DesignFilePath => Path.Combine(Application.persistentDataPath, "ExtraLimb", designFileName);

        /// <summary>モードを切り替えた直後。</summary>
        public event Action<WorkshopMode> ModeChanged;

        /// <summary>段階が変わった直後。</summary>
        public event Action<TrialPhase> PhaseChanged;

        /// <summary>条件を読み込んだ直後。</summary>
        public event Action<ConditionSpec> ConditionLoaded;

        /// <summary>前半（1）・後半（2）が始まった。2つ目の引数は、本来の手で触れても数えるか。</summary>
        public event Action<int, bool> SegmentStarted;

        /// <summary>前半（1）・後半（2）が終わった。</summary>
        public event Action<int> SegmentEnded;

        /// <summary>段階の表示名。</summary>
        public static string PhaseLabel(TrialPhase phase)
        {
            switch (phase)
            {
                case TrialPhase.Ready: return "準備（動かし方を伝える → 開始）";
                case TrialPhase.Settle: return "開始の前（参加者が止まるのを待って Re-center）";
                case TrialPhase.Lead: return "前半の前の案内とカウントダウン";
                case TrialPhase.Segment1: return "前半（追加肢だけ）";
                case TrialPhase.Interlude: return "後半の前の案内とカウントダウン";
                case TrialPhase.Segment2: return "後半（本来の腕も使う）";
                case TrialPhase.Rating: return "口頭評価の入力";
                case TrialPhase.Done: return "終了（次へ）";
                case TrialPhase.Break: return "休憩";
                case TrialPhase.Finished: return "すべて終了";
                default: return "条件を読み込んでいません";
            }
        }

        void OnEnable()
        {
            if (session == null) session = GetComponent<LimbSession>();
            if (session == null) session = FindFirstObjectByType<LimbSession>();
            if (recorder == null) recorder = FindFirstObjectByType<ExperimentRecorder>();
            if (session != null) session.EventRaised += OnSessionEvent;
            else Debug.LogWarning("[ExtraLimb] 条件の進行：LimbSession がシーンにありません", this);
            if (!modeInitialized)
            {
                modeInitialized = true;
                mode = startMode;
                LoadDesign();
                // 記録は実験モードで始める（ExperimentRecorder.Start より前に決める）
                if (recorder != null) recorder.AutoStart = mode == WorkshopMode.Experiment;
            }
        }

        void OnDisable()
        {
            if (session != null) session.EventRaised -= OnSessionEvent;
            if (timeline.Running) timeline.Stop();
        }

        void Start()
        {
            ResolveNotice();
            ResolveTask();
            // 追加肢は左右2本（LimbSession.Start で追加肢ができた後）
            if (session != null && session.HasLeftLimb) session.SetTwoLimbs(true);
        }

        void ResolveNotice()
        {
            if (notice != null) return;
            notice = noticeTarget as IParticipantNotice;
            if (notice == null) notice = FindInScene<IParticipantNotice>();
        }

        void ResolveTask()
        {
            if (task != null && !(task is UnityEngine.Object o && o == null)) return;
            task = taskTarget as IConditionTask;
            if (task == null) task = FindInScene<IConditionTask>();
        }

        static T FindInScene<T>() where T : class
        {
            foreach (var behaviour in FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
                if (behaviour is T found && behaviour.isActiveAndEnabled) return found;
            return null;
        }

        void OnSessionEvent(SessionEvent e)
        {
            if (e.type == SessionEventTypes.Recenter) OnRecenterDuringRange(e);
            if (e.type != SessionEventTypes.RecenterRequest) return;
            // 可動域の楽な姿勢の記録で頼んだ Re-center は、実験者の Re-center に数えない
            if (rangeOwnRecenterPending) return;
            recenterRequests++;
            // 開始の前の待ちの間に実験者が Re-center したら、今の姿勢のまま始める
            if (phase == TrialPhase.Settle && e.origin != ChangeOrigins.TrialStart && e.origin != ChangeOrigins.System) settledByHand = true;
        }

        // ---- モード ----

        /// <summary>
        /// デモ／実験を切り替える。課題の途中と口頭評価の入力中は切り替えない。
        /// 実験モードに入ると、記録していなければ記録を始め、2本目を隠し、準備中の条件があればその設定に戻す。
        /// </summary>
        public bool SetMode(WorkshopMode next)
        {
            if (next == mode) return true;
            if (IsRunning) return Fail("課題の途中です。中止（Esc）してから切り替えてください");
            if (phase == TrialPhase.Rating) return Fail("口頭評価を入れてから切り替えてください");
            var previous = mode;
            mode = next;
            if (next == WorkshopMode.Experiment && recorder != null && !recorder.IsRecording)
                recorder.StartRecording(session != null ? session.CurrentOrigin : ChangeOrigins.Api, plan?.participantId);
            Report(SessionEventTypes.Mode, "session", "mode", ModeKey(previous), ModeKey(next),
                next == WorkshopMode.Experiment ? "実験モードにしました" : "デモモードにしました");
            if (next == WorkshopMode.Experiment) RestoreConditionSettings();
            Say("");
            Debug.Log($"[ExtraLimb] {(next == WorkshopMode.Experiment ? "実験" : "デモ")}モードにしました");
            ModeChanged?.Invoke(next);
            return true;
        }

        // 実験モードに入ったとき：左右2本にする。準備中の条件があればその設定に、なければ左を右の鏡写しに戻す（デモで変えたものを戻す）
        void RestoreConditionSettings()
        {
            if (session == null) return;
            if (Current != null && phase == TrialPhase.Ready && !Matches(Current))
            {
                ApplySpec(Current);
                return;
            }
            if (session.HasLeftLimb)
            {
                session.SetTwoLimbs(true);
                session.MirrorLeftFromRight();
            }
        }

        /// <summary>実験モードで、条件で決まる設定を変えようとしたときに知らせる。</summary>
        public void NotifyLocked() => Say("実験モードでは条件の設定は変えられません（変えるときはデモモードへ）");

        static string ModeKey(WorkshopMode value) => value == WorkshopMode.Experiment ? "experiment" : "demo";

        bool RequireExperiment() => IsExperimentMode || Fail("デモモードでは使えません（実験モードに切り替えてください）");

        // ---- 実験で使う型 ----

        /// <summary>実験で入力部位 site に使う型（選んでいなければその部位の既定の型）。</summary>
        public MappingPreset ExperimentMapping(BodySite site) => session != null ? Design.Resolve(session.MappingPresetList, site) : null;

        /// <summary>実験で入力部位 site に使う型を選び、保存する（デモモードだけ）。作ってある提示順には、作り直すまで反映しない。</summary>
        public bool SetExperimentMapping(BodySite site, MappingPreset preset)
        {
            if (preset == null || session == null) return false;
            if (ConditionSettingsLocked)
            {
                NotifyLocked();
                return false;
            }
            var old = ExperimentMapping(site);
            if (old == preset) return false;
            Design.Set(site, preset.id);
            SaveDesign();
            string siteName = BodySiteNames.Kind(site);
            Report(SessionEventTypes.ExperimentMapping, "session", site.ToString(), old != null ? old.id : "", preset.id,
                $"実験で{siteName}に使う型を「{MappingPresets.ShortName(preset)}」にしました");
            bool planDiffers = false;
            if (plan != null)
                foreach (var condition in plan.conditions)
                    if (condition.inputSite == site && condition.mappingPresetId != preset.id) planDiffers = true;
            Say(planDiffers ? $"{siteName}の型を変えました。今の提示順に反映するには、実験モードで提示順を作り直してください" : "");
            return true;
        }

        void LoadDesign()
        {
            design = new ExperimentDesign();
            try
            {
                if (File.Exists(DesignFilePath)) design = ExperimentDesign.FromJson(File.ReadAllText(DesignFilePath));
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ExtraLimb] 実験で使う型を読めませんでした（既定の型を使います）：{DesignFilePath}\n{e.Message}", this);
            }
        }

        void SaveDesign()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DesignFilePath));
                File.WriteAllText(DesignFilePath, Design.ToJson());
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ExtraLimb] 実験で使う型を保存できませんでした：{DesignFilePath}\n{e.Message}", this);
            }
        }

        // ---- 提示順 ----

        /// <summary>
        /// 参加者IDから提示順を作る。row（ラテン方格の行、0 始まり）を省くと、IDの数字から決める。
        /// 記録を参加者IDの名前のフォルダで始め直し、提示順を sequence.json に保存する。1つ目の条件は「次へ」で読み込む。
        /// </summary>
        public bool CreatePlan(string participantId, int? row = null)
        {
            if (!IsExperimentMode) return Fail("提示順は実験モードで作ります");
            if (IsRunning)
            {
                Say("課題の途中です。中止（Esc）してから作り直してください");
                return false;
            }
            participantId = (participantId ?? "").Trim();
            if (participantId.Length == 0)
            {
                Say("参加者IDを入れてください");
                return false;
            }
            var mount = session != null ? session.Primary?.Mount : null;
            if (mount == null)
            {
                Say("生やす位置が設定されていないため、提示順を作れません");
                return false;
            }

            var attachPoints = new List<ConditionSequence.Option>();
            foreach (var point in mount.Registry.Points)
                if (point != null) attachPoints.Add(new ConditionSequence.Option(point.id, point.displayName));
            var presets = session.MappingPresetList;
            // 入力部位ごとの型は1つ（実験で使う型）。生やす位置 × 入力部位の条件になる
            var newPlan = ConditionSequence.Build(participantId, attachPoints, session.InputSites, site =>
            {
                var options = new List<ConditionSequence.Option>();
                var preset = Design.Resolve(presets, site);
                if (preset != null) options.Add(new ConditionSequence.Option(preset.id, MappingPresets.ShortName(preset)));
                return options;
            }, row);
            if (newPlan.Count == 0)
            {
                Say("条件がありません（生やす位置・入力部位・マッピングの型を確かめてください）");
                return false;
            }

            // 参加者が変わったら、トラッカーの確認と円はやり直す
            if (plan == null || plan.participantId != newPlan.participantId)
            {
                verifiedSites.Clear();
                absentSites.Clear();
                session?.SetHeldSites(absentSites);
            }
            ringBlock = -1;
            if (trackerCheck.IsActive) CancelTrackerCheck();
            if (IsRangeCalibrating) CancelRangeCalibration();
            plan = newPlan;
            statuses = new ConditionStatus[plan.Count];
            attempts = new int[plan.Count];
            currentIndex = -1;
            practiceCount = 0;
            rating.Clear();
            ResetTimes();
            SetPhase(TrialPhase.Idle);

            string origin = session.CurrentOrigin;
            if (recorder != null)
            {
                recorder.SessionLabel = participantId;
                if (restartRecordingWithParticipant && recorder.CurrentLabel != ExperimentLogger.Sanitize(participantId))
                {
                    if (recorder.IsRecording) recorder.StopRecording(origin);
                    recorder.StartRecording(origin, participantId);
                }
            }
            string order = $"{plan.latinRow + 1}/{plan.latinRowCount}：{plan.BlockOrderText}";
            Report(SessionEventTypes.Sequence, "session", participantId, "", order,
                $"提示順を作りました：{participantId}、ブロックの順 {order}、全{plan.Count}条件、型 {DesignText()}");
            recorder?.SaveJson(SequenceFileName, JsonUtility.ToJson(plan, true));
            // その参加者の可動域を読み込む（前の参加者の可動域は使わない）
            Say(LoadRanges(participantId));
            Debug.Log($"[ExtraLimb] 提示順：{participantId}、ブロックの順 {order}、全{plan.Count}条件");
            return true;
        }

        /// <summary>実験で使う型の一覧（右足首＝並進、…）。</summary>
        public string DesignText()
        {
            if (session == null) return "";
            var parts = new List<string>();
            foreach (var site in session.InputSites)
            {
                var preset = ExperimentMapping(site);
                parts.Add($"{BodySiteNames.Kind(site)}＝{(preset != null ? MappingPresets.ShortName(preset) : "なし")}");
            }
            return string.Join("、", parts);
        }

        // ---- 条件の読み込み ----

        /// <summary>提示順の index 番目（0 始まり）の条件を読み込む。課題の途中や評価の入力中は読み込まない。実験モードだけ。</summary>
        public bool Load(int index) => RequireExperiment() && Load(index, true);

        bool Load(int index, bool announce)
        {
            if (plan == null || index < 0 || index >= plan.Count) return false;
            if (IsRunning)
            {
                Say("課題の途中です。中止（Esc）してから");
                return false;
            }
            if (phase == TrialPhase.Rating && index != currentIndex)
            {
                Say("口頭評価を入れてから次へ進んでください（やめるときは Esc）");
                return false;
            }
            currentIndex = index;
            var spec = plan.conditions[index];
            // ほかの部位の可動域を測っている途中なら、やめる（入力の部位が変わる）
            if (IsRangeCalibrating && BodySites.OnSide(spec.inputSite, left: false) != RangeSite) CancelRangeCalibration();
            ApplySpec(spec);
            rating.Clear();
            ResetTimes();
            loadedAt = Elapsed();
            recenterRequests = 0;
            Report(SessionEventTypes.Condition, "condition", Number(index), "", spec.Label,
                $"条件 {index + 1}/{plan.Count}（ブロック {spec.Code}）を読み込みました：{spec.Label}");
            ResolveNotice();
            if (announce) notice?.Show(conditionChangedText, 0f);
            SetPhase(TrialPhase.Ready);
            ConditionLoaded?.Invoke(spec);
            Say("");
            return true;
        }

        void ApplySpec(ConditionSpec spec)
        {
            if (session == null || spec == null) return;
            session.SelectSide(LimbSide.Right);
            var channel = session.Primary;
            if (channel == null) return;
            var next = channel.Config.Clone();
            next.attachPointId = spec.attachPointId;
            next.inputSite = spec.inputSite;
            next.inputSourceId = "";
            var preset = MappingPresets.Find(session.MappingPresetList, spec.mappingPresetId);
            if (preset != null)
            {
                next.mappingPresetId = preset.id;
                next.axisMapping = preset.mapping;
                next.positionGain = preset.gain;
            }
            else
            {
                Debug.LogWarning($"[ExtraLimb] 条件の進行：マッピングの型「{spec.mappingPresetId}」が見つかりません", this);
            }
            session.Apply(channel, next);
            // 左の追加肢：右を鏡に写す（左の同じ部位で動かす）
            if (session.HasLeftLimb)
            {
                session.SetTwoLimbs(true);
                session.MirrorLeftFromRight();
            }
        }

        bool Matches(ConditionSpec spec)
        {
            var channel = session != null ? session.Primary : null;
            if (spec == null || channel == null) return false;
            var config = channel.Config;
            bool right = config.attachPointId == spec.attachPointId && config.inputSite == spec.inputSite
                         && string.IsNullOrEmpty(config.inputSourceId) && config.mappingPresetId == spec.mappingPresetId;
            return right && (!session.HasLeftLimb || (session.TwoLimbs && session.LeftMirrorsRight()));
        }

        // ---- トラッカーの付け替え（4台を左右2部位ずつ） ----

        /// <summary>ブロック b（0 始まり）の入力部位（右の部位）。提示順がなければ Unknown。</summary>
        public BodySite BlockSite(int block) => BlockSite(plan, block);

        /// <summary>参加者に付けておくトラッカーの台数（2026-12-09 から6台）。</summary>
        public int TrackerCount => trackerCount;

        /// <summary>最初に付けるトラッカーの部位（最初の組のブロックの部位の左右）。</summary>
        public IReadOnlyList<BodySite> FirstTrackerSites
        {
            get
            {
                var groups = TrackerGroups(plan, trackerCount);
                return groups.Count > 0 ? GroupSites(plan, groups[0]) : new List<BodySite>();
            }
        }

        /// <summary>
        /// 休憩で付け替える組（前の組の部位 → 次の組の部位。左右それぞれ）。全部の部位が台数に収まるとき（6台で3部位）は空。
        /// </summary>
        public IReadOnlyList<(BodySite from, BodySite to)> TrackerSwaps
        {
            get
            {
                var swaps = new List<(BodySite, BodySite)>();
                var groups = TrackerGroups(plan, trackerCount);
                for (int g = 1; g < groups.Count; g++)
                {
                    var from = GroupSites(plan, groups[g - 1]);
                    var to = GroupSites(plan, groups[g]);
                    for (int i = 0; i < Math.Min(from.Count, to.Count); i++) swaps.Add((from[i], to[i]));
                }
                return swaps;
            }
        }

        /// <summary>
        /// ブロックを、トラッカーを付けておく組に分ける（2026-12-09）。提示順の順に、部位の左右がトラッカーの台数に収まる間は同じ組にする。
        /// 全部が収まれば組は1つで付け替えない（6台で足首・膝・肩）。4台で4部位なら、前半2ブロックと後半2ブロックの2組になる。
        /// </summary>
        public static List<List<int>> TrackerGroups(ConditionPlan plan, int trackerCount)
        {
            var groups = new List<List<int>>();
            if (plan == null) return groups;
            int capacity = Math.Max(2, trackerCount);
            var current = new List<int>();
            var sites = new HashSet<BodySite>();
            for (int block = 0; block < plan.BlockCount; block++)
            {
                var site = BlockSite(plan, block);
                if (site == BodySite.Unknown) continue;
                int added = (sites.Contains(site) ? 0 : 1) + (sites.Contains(BodySites.Mirror(site)) ? 0 : 1);
                if (current.Count > 0 && sites.Count + added > capacity)
                {
                    groups.Add(current);
                    current = new List<int>();
                    sites.Clear();
                }
                current.Add(block);
                sites.Add(site);
                sites.Add(BodySites.Mirror(site));
            }
            if (current.Count > 0) groups.Add(current);
            return groups;
        }

        // 組のブロックの部位の左右（右、左の順）
        static List<BodySite> GroupSites(ConditionPlan plan, List<int> blocks)
        {
            var sites = new List<BodySite>();
            foreach (int block in blocks)
            {
                var site = BlockSite(plan, block);
                if (site == BodySite.Unknown || sites.Contains(site)) continue;
                sites.Add(site);
                sites.Add(BodySites.Mirror(site));
            }
            return sites;
        }

        static BodySite BlockSite(ConditionPlan plan, int block)
        {
            if (plan == null) return BodySite.Unknown;
            foreach (var condition in plan.conditions)
                if (condition.block == block) return condition.inputSite;
            return BodySite.Unknown;
        }

        /// <summary>ブロック block（0 始まり）が入るトラッカーの組の番号（0 始まり。提示順がなければ -1）。1以上なら、その組の前に付け替える。</summary>
        public int TrackerGroupOf(int block)
        {
            var groups = TrackerGroups(plan, trackerCount);
            for (int g = 0; g < groups.Count; g++)
                if (groups[g].Contains(block)) return g;
            return -1;
        }

        /// <summary>ブロック block（0 始まり）でトラッカーを付けておく部位（そのブロックが入る組の部位の左右。右、左の順）。</summary>
        public IReadOnlyList<BodySite> TrackerSitesForBlock(int block)
        {
            var groups = TrackerGroups(plan, trackerCount);
            foreach (var group in groups)
                if (group.Contains(block)) return GroupSites(plan, group);
            return new List<BodySite>();
        }

        // 次に行う条件（準備中・課題中なら今の条件）。なければ -1
        int UpcomingIndex => plan == null ? -1
            : phase == TrialPhase.Ready || IsRunning ? currentIndex
            : currentIndex + 1 < plan.Count ? currentIndex + 1 : -1;

        /// <summary>次に行う条件のブロックでトラッカーを付けておく部位（提示順がなければ空）。</summary>
        public IReadOnlyList<BodySite> RequiredTrackerSites
        {
            get
            {
                int upcoming = UpcomingIndex;
                return upcoming >= 0 ? TrackerSitesForBlock(plan.conditions[upcoming].block) : Array.Empty<BodySite>();
            }
        }

        /// <summary>その部位のトラッカーを、この参加者で確認したか。</summary>
        public bool IsTrackerSiteVerified(BodySite site) => verifiedSites.Contains(site);

        /// <summary>その部位を、トラッカーの確認で「トラッカーなし」にしたか（左だけ。右の追加肢だけで行う）。</summary>
        public bool IsTrackerSiteAbsent(BodySite site) => absentSites.Contains(site);

        // 確認が済んだ部位：トラッカーを割り当てたか、トラッカーなしにした（トラッカーなしはデモモードだけ。実験モードでは確認し直してもらう）
        bool IsTrackerSiteDone(BodySite site) => verifiedSites.Contains(site) || (!IsExperimentMode && absentSites.Contains(site));

        /// <summary>
        /// 左の追加肢を止めて右だけで行っているときの説明（左のトラッカーがない・追跡できない、または確認で「なし」にした）。なければ空。
        /// デモモードだけ（実験モードでは左の入力も必須で、開始できない理由に出る。2026-12-09）。
        /// </summary>
        public string LeftLimbNote
        {
            get
            {
                if (session == null || IsExperimentMode) return "";
                foreach (var channel in session.Channels)
                    if (channel.Side == LimbSide.Left && channel.Active && !channel.IsInputValid)
                        return $"右の追加肢だけで行います。左の追加肢は止めています：{channel.StatusMessage}";
                return "";
            }
        }

        /// <summary>
        /// トラッカーの確認が要るか：実験モードで、次に行う条件のブロックの部位に、まだ確認していない部位がある（最初の装着と、後半の前の付け替え）。
        /// 課題の途中・評価の入力中・確認の途中は false。
        /// </summary>
        public bool NeedsTrackerCheck
        {
            get
            {
                if (!IsExperimentMode || plan == null || IsRunning || phase == TrialPhase.Rating || trackerCheck.IsActive) return false;
                foreach (var site in RequiredTrackerSites)
                    if (!IsTrackerSiteDone(site)) return true;
                return false;
            }
        }

        // ---- トラッカーの確認（2026-11-15） ----

        /// <summary>
        /// トラッカーの確認を始める。実験モードで提示順があれば次に行うブロックの部位（2部位の左右）を、なければ動かしている追加肢の入力の部位を、
        /// 1つずつ確かめる。部位を挙げたら、参加者にその部位を動かしてもらうか、実験者がその部位のトラッカーを揺らす。
        /// </summary>
        public bool StartTrackerCheck()
        {
            if (IsRunning) return Fail("課題の途中です。中止（Esc）してから");
            if (phase == TrialPhase.Rating) return Fail("口頭評価を入れてから");
            if (IsRangeCalibrating) return Fail("可動域のキャリブレーションの途中です（やめてから）");
            var sites = RightFirst(IsExperimentMode && plan != null ? RequiredTrackerSites : DemoCheckSites());
            if (sites.Count == 0) return Fail("確かめる部位がありません");
            trackerCheck.Begin(sites);
            trackerCheckResumeAt = Time.unscaledTime;
            leftShortageSince = -1f;
            var names = new List<string>();
            foreach (var site in sites) names.Add(BodySiteNames.Japanese(site));
            Report(SessionEventTypes.TrackerCheck, "session", "start", "", string.Join(" ", names), $"トラッカーの確認を始めました：{string.Join("・", names)}");
            ResolveNotice();
            ShowCheckPrompt();
            Say("");
            return true;
        }

        // 右の部位を先に、左の部位を後に確かめる（左のトラッカーがないときは、右を確かめ終えた後で左をまとめて飛ばせる）
        static List<BodySite> RightFirst(IReadOnlyList<BodySite> sites)
        {
            var ordered = new List<BodySite>();
            foreach (var site in sites)
                if (!BodySites.IsLeft(site)) ordered.Add(site);
            foreach (var site in sites)
                if (BodySites.IsLeft(site)) ordered.Add(site);
            return ordered;
        }

        /// <summary>
        /// トラッカーの確認で、今は左の部位を確かめていて「左はなし」で飛ばせるか。デモモードだけ
        /// （実験モードでは左右どちらの入力も必須なので飛ばさない。自動で飛ばすのもデモモードだけ。2026-12-09）。
        /// </summary>
        public bool CanSkipLeftTrackers => !IsExperimentMode && trackerCheck.IsActive && BodySites.IsLeft(trackerCheck.CurrentSite);

        /// <summary>
        /// 左のトラッカーを付けずに行う：確認の残りの左の部位を「トラッカーなし」として飛ばす。左の追加肢は止め、右の追加肢だけで行う。
        /// 左の部位らしい位置（右の同じ部位と高さが近い所）にトラッカーがなければ確認が自動で飛ばすので、飛ばないときにこのボタンを使う。
        /// </summary>
        public bool SkipLeftTrackers() => SkipLeftTrackers(false);

        bool SkipLeftTrackers(bool automatic)
        {
            if (!CanSkipLeftTrackers) return Fail("左の部位を確かめているときに使えます");
            var names = new List<string>();
            while (trackerCheck.IsActive && BodySites.IsLeft(trackerCheck.CurrentSite))
                names.Add(BodySiteNames.Japanese(trackerCheck.Skip()));
            string text = string.Join("・", names);
            Report(SessionEventTypes.TrackerCheck, "session", "skip_left", automatic ? "auto" : "manual", text,
                automatic ? $"トラッカーの確認：左の部位らしい位置にトラッカーがないため、左（{text}）はトラッカーなしにしました"
                          : $"トラッカーの確認：左（{text}）はトラッカーなしにしました");
            trackerCheckResumeAt = Time.unscaledTime + TrackerCheckPauseSeconds;
            if (trackerCheck.IsComplete) FinishTrackerCheck();
            else ShowCheckPrompt();
            return true;
        }

        /// <summary>トラッカーの確認をやめる（割り当ては変えない）。</summary>
        public void CancelTrackerCheck()
        {
            if (!trackerCheck.IsActive) return;
            trackerCheck.Cancel();
            notice?.Clear();
            Report(SessionEventTypes.TrackerCheck, "session", "cancel", "", "", "トラッカーの確認をやめました");
            Say("トラッカーの確認をやめました（割り当ては変えていません）");
        }

        /// <summary>参加者に見せる、部位を動かしてもらう文。</summary>
        public static string MovePrompt(BodySite site) => $"{BodySiteNames.Japanese(site)}を少し動かしてください";

        /// <summary>実験者への案内。</summary>
        public static string CheckInstruction(BodySite site)
        {
            string name = BodySiteNames.Japanese(site);
            return $"{name}：参加者に{name}を動かしてもらうか、{name}のトラッカーを軽く揺らしてください";
        }

        List<BodySite> DemoCheckSites()
        {
            var sites = new List<BodySite>();
            if (session == null) return sites;
            foreach (var channel in session.Channels)
            {
                if (!channel.Active) continue;
                var site = BodySites.OnSide(channel.Config.inputSite, channel.Side == LimbSide.Left);
                if (site != BodySite.Unknown && !sites.Contains(site)) sites.Add(site);
            }
            return sites;
        }

        void ShowCheckPrompt()
        {
            if (trackerCheck.IsActive) notice?.Show(MovePrompt(trackerCheck.CurrentSite), 600f);
        }

        void UpdateTrackerCheck()
        {
            var registry = session != null ? session.Registry : null;
            if (registry == null) return;
            checkPositions.Clear();
            foreach (var source in registry.Sources)
                if (source is IAssignableSite && source.TryGetPose(out var pose)) checkPositions.Add((source.Id, pose.position));
            // 部位と部位の間は一息おく（前の部位を動かし終えるまでの動きを数えない）
            if (Time.unscaledTime < trackerCheckResumeAt)
            {
                trackerCheck.Observe(checkPositions);
                return;
            }
            if (UpdateLeftShortage()) return;
            var done = trackerCheck.Update(checkPositions);
            if (done == BodySite.Unknown) return;
            trackerCheck.TryGetFound(done, out string id);
            Report(SessionEventTypes.TrackerCheck, "session", done.ToString(), "", id, $"トラッカーの確認：{BodySiteNames.Japanese(done)}＝{id}");
            trackerCheckResumeAt = Time.unscaledTime + TrackerCheckPauseSeconds;
            if (trackerCheck.IsComplete) FinishTrackerCheck();
            else ShowCheckPrompt();
        }

        // 左の部位の番で、残りの左の部位に割り振れるトラッカー（確認を始めてから見えた、まだ決まっていないもの。
        // 右の同じ部位と高さが近く、ほどよく離れたもの：TrackerCheck.CanCoverRemaining）が足りない状態が続いたら、左をまとめて飛ばす
        bool UpdateLeftShortage()
        {
            if (!CanSkipLeftTrackers)
            {
                leftShortageSince = -1f;
                return false;
            }
            if (trackerCheck.CanCoverRemaining(Vector3.up))
            {
                leftShortageSince = -1f;
                return false;
            }
            if (leftShortageSince < 0f) leftShortageSince = Time.unscaledTime;
            if (Time.unscaledTime - leftShortageSince < LeftShortageSeconds) return false;
            leftShortageSince = -1f;
            return SkipLeftTrackers(true);
        }

        // 確かめた部位にトラッカーを割り当てる。前の部位（付け替える前の部位など）の割り当ては外れる。
        // トラッカーなしにした左の部位は、左の追加肢を止める（古い割り当てのトラッカーが残っていても使わない）
        void FinishTrackerCheck()
        {
            var bindings = TrackerBindingService.Find();
            var parts = new List<string>();
            foreach (var pair in trackerCheck.Found)
            {
                bindings?.Assign(pair.Value, pair.Key);
                verifiedSites.Add(pair.Key);
                parts.Add($"{BodySiteNames.Japanese(pair.Key)}＝{pair.Value}");
            }
            if (bindings != null) verifiedSites.RemoveWhere(site => !bindings.HasAssigned(site));
            foreach (var site in trackerCheck.Found.Keys) absentSites.Remove(site);
            foreach (var site in trackerCheck.Skipped)
            {
                absentSites.Add(site);
                verifiedSites.Remove(site);
                parts.Add($"{BodySiteNames.Japanese(site)}＝なし");
            }
            session?.SetHeldSites(absentSites);
            session?.ResetForwardBaseline();
            notice?.Show(TrackerCheckDoneText, 2f);
            string text = string.Join("、", parts);
            Report(SessionEventTypes.TrackerCheck, "session", "done", "", text, $"トラッカーの確認を終え、割り当てました：{text}");
            Say(bindings != null ? "" : "トラッカーの確認はできましたが、割り当てを保存する部品（TrackerBindingService）がありません");
        }

        /// <summary>トラッカーの割り当てを付け替える（前半の部位 → 後半の部位）。トラッカーは体の上で同じように付け替える。</summary>
        public bool SwapTrackers()
        {
            var bindings = TrackerBindingService.Find();
            if (bindings == null) return Fail("トラッカーの割り当てがありません（TrackerBindingService がシーンにありません）");
            if (IsRunning) return Fail("課題の途中は付け替えられません");
            var moved = new List<string>();
            foreach (var (from, to) in TrackerSwaps)
                if (bindings.MoveSite(from, to) != null) moved.Add($"{BodySiteNames.Japanese(from)}→{BodySiteNames.Japanese(to)}");
            if (moved.Count == 0) return Fail("付け替えるトラッカーがありません");
            string text = string.Join("、", moved);
            Report(SessionEventTypes.TrackerSwap, "session", "trackers", "", text, $"トラッカーの割り当てを付け替えました：{text}");
            Say($"トラッカーの割り当てを付け替えました：{text}");
            return true;
        }

        /// <summary>付け替えの案内（左足首 → 左肩 など）。</summary>
        public string TrackerSwapText()
        {
            var parts = new List<string>();
            foreach (var (from, to) in TrackerSwaps) parts.Add($"{BodySiteNames.Japanese(from)} → {BodySiteNames.Japanese(to)}");
            return string.Join("　", parts);
        }

        // ---- 前の向きを測る（すねの振り、2026-12-03）：可動域のキャリブレーションのたびに行う ----
        // 足首・膝は、可動域の楽な姿勢が「膝を曲げて座る」、膝を伸ばす姿勢が「膝を伸ばす」を兼ねる（膝の曲げ伸ばしは1回）。
        // 肩などほかの部位は、可動域の姿勢の前に「膝を曲げて座る」→「膝を伸ばす」を別に測る。

        /// <summary>前の向きを別に測るときの姿勢の名前（膝を曲げて座る → 膝を伸ばす）。可動域の姿勢の前に行う。</summary>
        public static readonly string[] ForwardPoseNames = { "膝を曲げて座る", "膝を伸ばす" };

        /// <summary>HMD の案内：膝を曲げて座る。</summary>
        public const string ForwardBentPrompt = "楽に座り、膝を曲げて、足の裏を床につけてください";

        /// <summary>HMD の案内：膝を伸ばす（両脚・右・左）。足首・膝の可動域で「膝を伸ばす」を兼ねるときも、両脚の足首があれば両脚を伸ばしてもらう。</summary>
        public const string ForwardExtendBothPrompt = "両膝を伸ばして、両足を前へ伸ばしてください";
        public const string ForwardExtendRightPrompt = "右膝を伸ばして、右足を前へ伸ばしてください";
        public const string ForwardExtendLeftPrompt = "左膝を伸ばして、左足を前へ伸ばしてください";

        // 前の向きを変えてから、膝を伸ばす姿勢の値を記録するまでに待つフレーム数（新しい体の軸で入力の値を計算し直すため）
        const int RangeDeferFrames = 2;

        int forwardStep = -1;
        string forwardReferenceId = "", forwardError = "";
        LegSample forwardBentRight, forwardBentLeft;
        // 今の可動域のキャリブレーションで測る部位と、前の向きを測るか・可動域の姿勢で兼ねるか
        BodySite rangePendingSite = BodySite.Unknown;
        bool rangeWithForward, rangeSharesForward;
        // 左右を別々に測るか（左の追加肢の入力が左の同じ部位で、追跡できているとき。実験モードでは必ず。2026-12-09）
        bool rangeBothSides;
        // 膝を伸ばす姿勢を記録するフレーム（前の向きを変えた後。待っていなければ −1）と、そのときに出す知らせ
        int rangeDeferredFrame = -1;
        string rangeDeferredMessage = "";

        /// <summary>可動域のキャリブレーションの始めに、前の向きを測っている途中か。</summary>
        public bool IsMeasuringForward => forwardStep >= 0;

        /// <summary>可動域のキャリブレーションの途中か（始めに前の向きを測っている間も含む）。</summary>
        public bool IsRangeCalibrating => rangeRun.IsActive || forwardStep >= 0;

        /// <summary>今の可動域のキャリブレーションで、可動域の姿勢の前に別に測る前の向きの姿勢の数（肩など：2。足首・膝は兼ねるので 0）。</summary>
        public int SeparateForwardPoseCount => IsRangeCalibrating && rangeWithForward && !rangeSharesForward ? ForwardPoseNames.Length : 0;

        /// <summary>今の可動域のキャリブレーションで、可動域の姿勢（楽な姿勢・膝を伸ばす）で前の向きも測るか（足首・膝）。</summary>
        public bool RangeSharesForward => IsRangeCalibrating && rangeSharesForward;

        /// <summary>別に測っている前の向きの姿勢（0＝膝を曲げて座る、1＝膝を伸ばす。測っていなければ −1）。</summary>
        public int ForwardStep => forwardStep;

        /// <summary>最後に「膝を伸ばす」を記録したときに断った理由（なければ空）。</summary>
        public string ForwardError => forwardError;

        /// <summary>別に測っている前の向きの姿勢の HMD の案内（測っていなければ空）。</summary>
        public string ForwardPrompt
        {
            get
            {
                if (forwardStep == 0) return ForwardBentPrompt;
                if (forwardStep != 1) return "";
                bool right = forwardBentRight.hasAnkle, left = forwardBentLeft.hasAnkle;
                return right && left ? ForwardExtendBothPrompt : left ? ForwardExtendLeftPrompt : ForwardExtendRightPrompt;
            }
        }

        /// <summary>
        /// 可動域のキャリブレーションの今の姿勢の HMD の案内（別に測る前の向きの姿勢も）。可動域の「膝を伸ばす」で前の向きも測るときは、
        /// 両脚の足首があれば両脚を伸ばしてもらう（片脚だけでは腿の開きの分、前がずれる）。測っていなければ空。
        /// </summary>
        public string CurrentRangePrompt
        {
            get
            {
                if (forwardStep >= 0) return ForwardPrompt;
                var pose = rangeRun.Current;
                if (pose == null) return "";
                if (rangeSharesForward && pose.forwardRole == ForwardPoseRole.Extended)
                {
                    bool right = forwardBentRight.hasAnkle, left = forwardBentLeft.hasAnkle;
                    if (right && left) return ForwardExtendBothPrompt;
                    if (left) return ForwardExtendLeftPrompt;
                }
                return RangePrompt(pose, rangeRun.BothSides ? rangeRun.CurrentSide : RangeSide.Both);
            }
        }

        // 前の向きを測る基準（右の追加肢の基準＝部屋）と、実験モードの参加者ID
        string ForwardReference => session != null && session.Primary != null ? session.Primary.ReferenceId : null;
        string ForwardParticipant => IsExperimentMode && plan != null ? plan.participantId ?? "" : "";

        /// <summary>
        /// 可動域のキャリブレーションの始めに前の向きを測れるか：右の追加肢の基準と同じ空間に足首のトラッカーがある（トラッカーなしにした部位は除く）。
        /// 測れなければ、前の向きは今のまま（左右の組・F・保存した向き）で可動域を測る。
        /// </summary>
        public bool CanMeasureForward
        {
            get
            {
                string reference = ForwardReference;
                return session != null && !string.IsNullOrEmpty(reference) && session.CanMeasureForward(reference);
            }
        }

        // 膝を曲げて座った姿勢の、足首（と膝）のトラッカーの位置を覚える
        bool SampleBentLegs()
        {
            if (session == null) return Fail("LimbSession がシーンにありません");
            if (!session.TrySampleLegs(forwardReferenceId, out var right, out var left, out _)) return Fail("基準（部屋）を追跡できていません");
            if (!right.hasAnkle && !left.hasAnkle) return Fail("足首のトラッカーを追跡できていません");
            forwardBentRight = right;
            forwardBentLeft = left;
            forwardError = "";
            Report(SessionEventTypes.ForwardCalibration, "session", "pose", "bent", LegsText(right, left), "前の向き：「膝を曲げて座る」を記録しました");
            return true;
        }

        // 膝を伸ばした姿勢で前の向きを求めて使う（保存し、同じ基準の追加肢すべてに使う）。測れなければ forwardError に理由を入れて false。
        // change は前の前の向きからの角度（度。前になければ −1）
        bool MeasureForwardFromExtended(out float change)
        {
            change = -1f;
            if (session == null) return Fail("LimbSession がシーンにありません");
            if (!session.TrySampleLegs(forwardReferenceId, out var right, out var left, out var up)) return Fail("基準（部屋）を追跡できていません");
            if (!right.hasAnkle && !left.hasAnkle) return Fail("足首のトラッカーを追跡できていません");
            var rightLeg = ShinSwingForward.Leg(forwardBentRight, right, up);
            var leftLeg = ShinSwingForward.Leg(forwardBentLeft, left, up);
            if (!ShinSwingForward.Combine(rightLeg, leftLeg, out var forward, out float disagreement, out string problem))
            {
                forwardError = problem;
                Report(SessionEventTypes.ForwardCalibration, "session", "failed", "", problem.Replace("\n", " / "), $"前の向きを測れません：{problem.Replace("\n", "、")}");
                return Fail($"前の向きを測れません。もう一度、膝を伸ばしてもらって記録してください（膝を曲げるところからは「1つ戻る」）：\n{problem}");
            }
            string detail = LegDetail("右脚", rightLeg) + LegDetail("左脚", leftLeg) +
                            (rightLeg.ok && leftLeg.ok ? $"左右の差 {disagreement:F0}°、平均" : "片脚");
            forwardError = "";
            change = session.ApplyMeasuredForward(forwardReferenceId, forward, ForwardParticipant, detail);
            return true;
        }

        static string ForwardMeasuredText(float change) =>
            change >= 0f ? $"前の向きを測りました（前回から {change:F0}°）" : "前の向きを測りました";

        // 別に測っている前の向きの今の姿勢を記録して次へ進む（CaptureRangePose から）。「膝を伸ばす」を記録したら前の向きを求めて使い、可動域の姿勢へ進む
        bool CaptureForwardPose()
        {
            if (forwardStep == 0)
            {
                if (!SampleBentLegs()) return false;
                forwardStep = 1;
                ShowForwardPrompt();
                Say("");
                return true;
            }
            if (!MeasureForwardFromExtended(out float change)) return false;
            forwardStep = -1;
            return BeginRangePoses(ForwardMeasuredText(change));
        }

        // 「膝を曲げて座る」から測り直す
        bool BackForwardPose()
        {
            if (forwardStep == 0) return Fail("最初の姿勢です");
            forwardStep = 0;
            forwardError = "";
            Report(SessionEventTypes.ForwardCalibration, "session", "back", "", "bent", "前の向き：「膝を曲げて座る」から測り直します");
            ShowForwardPrompt();
            Say("");
            return true;
        }

        void ShowForwardPrompt()
        {
            ResolveNotice();
            string prompt = ForwardPrompt;
            if (prompt.Length > 0) notice?.Show(prompt, 600f);
        }

        static string LegDetail(string name, LegForward leg)
        {
            if (!leg.ok) return "";
            return leg.usedKnee
                ? $"{name}：すね {leg.swingDegrees:F0}°・膝の動き {leg.kneeMove * 100f:F1} cm、"
                : $"{name}：足首 {leg.horizontalMove * 100f:F0} cm（膝のトラッカーなし）、";
        }

        static string LegsText(LegSample right, LegSample left) =>
            $"右 {(right.hasAnkle ? "足首" : "なし")}{(right.hasKnee ? "＋膝" : "")} 左 {(left.hasAnkle ? "足首" : "なし")}{(left.hasKnee ? "＋膝" : "")}";

        // ---- 可動域のキャリブレーション（2026-12-02） ----

        /// <summary>可動域のキャリブレーションの進行。</summary>
        public RangeCalibrationRun RangeRun => rangeRun;

        /// <summary>最後に測り終えたときに検証で断った理由（なければ空。「1つ戻る」で測り直す）。</summary>
        public string RangeError => rangeError;

        /// <summary>
        /// 可動域を測る部位（右の部位）。測っている間はその部位。実験モードで提示順があれば次に行う条件の入力部位、
        /// なければ右の追加肢の入力部位。
        /// </summary>
        public BodySite RangeSite
        {
            get
            {
                if (rangeRun.IsActive) return rangeRun.Site;
                if (forwardStep >= 0) return rangePendingSite;
                if (IsExperimentMode && plan != null)
                {
                    int upcoming = UpcomingIndex;
                    return upcoming >= 0 ? BodySites.OnSide(plan.conditions[upcoming].inputSite, left: false) : BodySite.Unknown;
                }
                var primary = session != null ? session.Primary : null;
                return primary != null ? BodySites.OnSide(primary.Config.inputSite, left: false) : BodySite.Unknown;
            }
        }

        /// <summary>
        /// 可動域のキャリブレーションが要るか：実験モードで、このシーンで可動域を使い、次に行う条件の入力部位が測る部位で、
        /// この参加者でまだ測っていない（ブロックの始め）。課題の途中・評価の入力中・測っている途中は false。
        /// </summary>
        public bool NeedsRangeCalibration
        {
            get
            {
                if (!IsExperimentMode || plan == null || session == null || !session.UseRangeCalibration) return false;
                if (IsRunning || phase == TrialPhase.Rating || IsRangeCalibrating) return false;
                var site = RangeSite;
                return RangeRecipes.Has(site) && MissingRangeSites(site).Count > 0;
            }
        }

        /// <summary>
        /// まだ測っていない部位（rightSite は右の部位）。実験モードでは左右とも、その部位そのもので測ってあること（2026-12-09）。
        /// デモモードでは右だけでよい（左は右を鏡に写して使う）。
        /// </summary>
        public List<BodySite> MissingRangeSites(BodySite rightSite)
        {
            var missing = new List<BodySite>();
            if (session == null || !RangeRecipes.Has(rightSite)) return missing;
            rightSite = BodySites.OnSide(rightSite, left: false);
            if (IsExperimentMode)
            {
                if (!session.HasOwnRange(rightSite)) missing.Add(rightSite);
                if (!session.HasOwnRange(BodySites.Mirror(rightSite))) missing.Add(BodySites.Mirror(rightSite));
            }
            else if (session.RangeOf(rightSite) == null)
            {
                missing.Add(rightSite);
            }
            return missing;
        }

        /// <summary>
        /// HMD に出す姿勢の案内。楽な姿勢では、課題の始めも同じ姿勢で止まることを添える。
        /// 片側ずつ測るとき（side が Right・Left）は「右肩を…」のように側を名指しする（2026-12-09）。
        /// </summary>
        public static string RangePrompt(RangePose pose, RangeSide side = RangeSide.Both)
        {
            if (pose == null) return "";
            return pose.neutral ? $"{pose.prompt}\n（課題の始めも、この姿勢で止まります）" : RangeRecipes.PromptFor(pose, side);
        }

        /// <summary>
        /// 可動域のキャリブレーションを始める（RangeSite の部位）。姿勢を1つずつ HMD で案内し、参加者がその姿勢をとったら
        /// 記録する（B・パネルのボタン・コントローラーのトリガー：CaptureRangePose）。測っている間も、追加肢は今のゲインのまま動く。
        /// 足首のトラッカーがあれば、すねの振りで前の向きも測る（2026-12-03）。足首・膝は可動域の楽な姿勢と膝を伸ばす姿勢で兼ね、
        /// 肩などは始めに「膝を曲げて座る → 膝を伸ばす」を別に測る。可動域は体の軸（前の向き）で測るので、測るたびに前の向きも測り直す。
        /// 測っている途中なら始めからやり直す。
        /// </summary>
        public bool StartRangeCalibration()
        {
            if (session == null) return Fail("LimbSession がシーンにありません");
            if (IsRunning) return Fail("課題の途中です。中止（Esc）してから");
            if (phase == TrialPhase.Rating) return Fail("口頭評価を入れてから");
            if (trackerCheck.IsActive) return Fail("トラッカーの確認の途中です");
            var site = RangeSite;
            if (site == BodySite.Unknown) return Fail("測る部位がありません（条件を読み込むか、入力の部位を選んでください）");
            string name = BodySiteNames.Japanese(site);
            if (!RangeRecipes.Has(site)) return Fail($"{name}は可動域を測りません（今のゲインのまま）");
            if (!PrimaryUses(site)) return Fail($"右の追加肢の入力を{name}にしてから始めてください（実験モードでは条件を読み込む：N）");
            // 左右を別々に測る：実験モードでは必ず（左の入力も必須）。デモでは左の入力を追跡できていれば
            var leftChannel = LeftChannelFor(site);
            if (IsExperimentMode && leftChannel == null)
                return Fail($"左の追加肢の入力を{BodySiteNames.Japanese(BodySites.Mirror(site))}にしてから始めてください（条件を読み込む：N）");
            if (IsExperimentMode && !leftChannel.IsInputValid) return Fail($"左の追加肢の入力を追跡できていません：{leftChannel.StatusMessage}");
            rangeBothSides = leftChannel != null && leftChannel.IsInputValid;
            rangeRun.Cancel();
            forwardStep = -1;
            forwardError = "";
            rangeError = "";
            rangeOwnRecenterPending = false;
            rangeDeferredFrame = -1;
            rangePendingSite = site;
            rangeWithForward = CanMeasureForward;
            rangeSharesForward = rangeWithForward && RangeRecipes.SharesForward(site);
            forwardBentRight = forwardBentLeft = LegSample.None;
            Report(SessionEventTypes.RangeCalibration, "session", "start", rangeBothSides ? "both" : "right", site.ToString(),
                $"可動域のキャリブレーションを始めました：{name}{(rangeBothSides ? "（左右を別々に）" : "（右だけ。左は右を鏡に写す）")}" +
                (rangeSharesForward ? "（楽な姿勢と膝を伸ばす姿勢で、すねの振りの前の向きも測ります）"
                    : rangeWithForward ? "（始めにすねの振りで前の向きを測ります）"
                    : "（足首のトラッカーがないため、前の向きは今のまま）"));
            if (rangeWithForward)
            {
                forwardReferenceId = ForwardReference;
                Report(SessionEventTypes.ForwardCalibration, "session", "start", "", forwardReferenceId,
                    rangeSharesForward ? "前の向きを測り始めました（すねの振り。可動域の姿勢で兼ねる）" : "前の向きを測り始めました（すねの振り）");
            }
            if (!rangeWithForward || rangeSharesForward) return BeginRangePoses("");
            forwardStep = 0;
            ShowForwardPrompt();
            Say("");
            return true;
        }

        // 可動域の姿勢を始める（前の向きを測った後、または足首のトラッカーがないとき）。message はパネルに出す
        bool BeginRangePoses(string message)
        {
            var site = rangePendingSite;
            if (session == null || session.Primary == null || !PrimaryUses(site))
            {
                CancelRangeCalibration();
                return Fail($"右の追加肢の入力が{BodySiteNames.Japanese(site)}ではありません。始め直してください");
            }
            // 測る姿勢は右の追加肢の型で決まる（膝の前後：並進なら「膝を前へ出す」、すねを振るなら「膝を伸ばす」）。
            // 前の向きも兼ねるときは、並進の型の膝でも膝を伸ばしてもらう（前の向きを測るためだけの姿勢）
            if (rangeBothSides && LeftChannelFor(site) == null)
            {
                CancelRangeCalibration();
                return Fail($"左の追加肢の入力が{BodySiteNames.Japanese(BodySites.Mirror(site))}ではありません。始め直してください");
            }
            rangeRun.Begin(site, session.Primary.Config.axisMapping, rangeSharesForward, rangeBothSides);
            rangeError = "";
            rangeOwnRecenterPending = false;
            ShowRangePrompt();
            Say(message);
            return true;
        }

        /// <summary>
        /// 今の姿勢を記録して次の姿勢へ進む（B）。始めに別に前の向きを測っている間はその姿勢を記録する。
        /// 楽な姿勢（可動域の1つ目）では、記録の前に Re-center する（ここが変位 0）。足首・膝では、楽な姿勢で足首の位置も覚え、
        /// 膝を伸ばす姿勢で前の向きを求めて使い、新しい体の軸での値をすぐ後（RangeDeferFrames 後）に記録する。
        /// すべて記録したら検証し、使えればその部位の可動域にして保存する。測っていなければ始める。
        /// </summary>
        public bool CaptureRangePose()
        {
            if (forwardStep >= 0) return CaptureForwardPose();
            if (!rangeRun.IsActive) return StartRangeCalibration();
            var pose = rangeRun.Current;
            if (pose == null) return FinishRangeCalibration();
            var channel = session != null ? session.Primary : null;
            var leftChannel = rangeRun.BothSides ? LeftChannelFor(rangeRun.Site) : null;
            var step = rangeRun.Steps[rangeRun.Index];
            string name = BodySiteNames.Japanese(rangeRun.Site);
            if (channel == null || !PrimaryUses(rangeRun.Site)) return Fail($"右の追加肢の入力が{name}ではありません。やめてから始め直してください");
            if (rangeRun.BothSides && leftChannel == null)
                return Fail($"左の追加肢の入力が{BodySiteNames.Japanese(BodySites.Mirror(rangeRun.Site))}ではありません。やめてから始め直してください");
            // 楽な姿勢は Re-center するので左右とも追跡できていること
            if ((step.RecordsRight || pose.neutral) && !channel.IsInputValid) return Fail($"右の追加肢の入力を追跡できていません：{channel.StatusMessage}");
            if (leftChannel != null && (step.RecordsLeft || pose.neutral) && !leftChannel.IsInputValid)
                return Fail($"左の追加肢の入力を追跡できていません：{leftChannel.StatusMessage}");
            if (rangeDeferredFrame >= 0) return Fail("記録しています。少しお待ちください");
            var role = rangeSharesForward ? pose.forwardRole : ForwardPoseRole.None;
            // 楽な姿勢が「膝を曲げて座る」を兼ねる：Re-center の前に足首の位置を覚える
            if (role == ForwardPoseRole.Bent && !SampleBentLegs()) return false;
            InputChannels values, leftValues = InputChannels.Zero;
            if (pose.neutral)
            {
                rangeOwnRecenterPending = true;
                session.RequestRecenter();
                values = InputChannels.Zero;
            }
            else
            {
                if (rangeOwnRecenterPending || !channel.Pipeline.IsRecentered || (leftChannel != null && !leftChannel.Pipeline.IsRecentered))
                    return Fail("Re-center がまだ済んでいません。もう一度押してください");
                if (role == ForwardPoseRole.Extended)
                {
                    // 膝を伸ばす姿勢が「膝を伸ばす」を兼ねる：前の向きを求めて使い、体の軸が変わった後の値で記録する（CompleteDeferredRangePose）
                    if (!MeasureForwardFromExtended(out float change)) return false;
                    rangeDeferredFrame = Time.frameCount + RangeDeferFrames;
                    rangeDeferredMessage = ForwardMeasuredText(change);
                    Say(rangeDeferredMessage);
                    return true;
                }
                values = channel.Pipeline.LastChannels;
                if (leftChannel != null) leftValues = leftChannel.Pipeline.LastChannels;
            }
            return RecordRangePose(pose, values, leftValues, "");
        }

        // 姿勢の値を記録して次の姿勢へ進む（すべて記録したら検証して終える）。message はパネルに出す。
        // 左右を別々に測るときは、その歩で測る側の値だけを記録する（両側の姿勢は左右とも）
        bool RecordRangePose(RangePose pose, InputChannels values, InputChannels leftValues, string message)
        {
            var step = rangeRun.Steps[rangeRun.Index];
            rangeRun.Capture(values, leftValues);
            var parts = new List<string>();
            if (step.RecordsRight) parts.Add((rangeRun.BothSides ? "右 " : "") + ChannelsText(values));
            if (rangeRun.BothSides && step.RecordsLeft) parts.Add("左 " + ChannelsText(leftValues));
            string valueText = string.Join(" / ", parts);
            string poseName = rangeRun.BothSides ? RangeRecipes.NameFor(pose, step.side) : pose.name;
            Report(SessionEventTypes.RangeCalibration, "session", "pose", pose.id + (rangeRun.BothSides ? "/" + step.side.ToString().ToLowerInvariant() : ""), valueText,
                pose.neutral ? $"可動域：「{poseName}」で Re-center しました" : $"可動域：「{poseName}」を記録しました（{valueText}）");
            if (rangeRun.IsComplete) return FinishRangeCalibration();
            ShowRangePrompt();
            Say(message);
            return true;
        }

        // 膝を伸ばす姿勢で前の向きを変えた後、新しい体の軸での入力の値でその姿勢を記録する
        void CompleteDeferredRangePose()
        {
            rangeDeferredFrame = -1;
            var pose = rangeRun.Current;
            var channel = session != null ? session.Primary : null;
            if (pose == null || channel == null || !PrimaryUses(rangeRun.Site)) return;
            var leftChannel = rangeRun.BothSides ? LeftChannelFor(rangeRun.Site) : null;
            if (!channel.IsInputValid)
            {
                Fail($"右の追加肢の入力を追跡できていません：{channel.StatusMessage}（前の向きは測れました。もう一度記録してください）");
                return;
            }
            if (rangeRun.BothSides && (leftChannel == null || !leftChannel.IsInputValid))
            {
                Fail($"左の追加肢の入力を追跡できていません{(leftChannel != null ? "：" + leftChannel.StatusMessage : "")}（前の向きは測れました。もう一度記録してください）");
                return;
            }
            RecordRangePose(pose, channel.Pipeline.LastChannels, leftChannel != null ? leftChannel.Pipeline.LastChannels : InputChannels.Zero, rangeDeferredMessage);
        }

        /// <summary>1つ前の姿勢に戻り、そこから記録し直す。前の向きを別に測ったときは、可動域の最初の姿勢から前の向きの「膝を伸ばす」に戻る。</summary>
        public bool BackRangePose()
        {
            if (forwardStep >= 0) return BackForwardPose();
            if (!rangeRun.IsActive) return Fail("可動域のキャリブレーションをしていません");
            rangeDeferredFrame = -1;
            if (rangeRun.Index == 0 && rangeWithForward && !rangeSharesForward)
            {
                // 膝を曲げて座った記録はそのまま。伸ばしたところから前の向きを測り直す
                rangeRun.Cancel();
                rangeError = "";
                rangeOwnRecenterPending = false;
                forwardStep = 1;
                forwardError = "";
                Report(SessionEventTypes.ForwardCalibration, "session", "back", "", "extended", "前の向き：「膝を伸ばす」から測り直します");
                ShowForwardPrompt();
                Say("");
                return true;
            }
            if (!rangeRun.Back()) return Fail("最初の姿勢です");
            rangeError = "";
            var pose = rangeRun.Current;
            string poseName = rangeRun.BothSides ? RangeRecipes.NameFor(pose, rangeRun.CurrentSide) : pose.name;
            Report(SessionEventTypes.RangeCalibration, "session", "back", "", pose.id, $"可動域：「{poseName}」から記録し直します");
            ShowRangePrompt();
            Say("");
            return true;
        }

        /// <summary>可動域のキャリブレーションをやめる（前に測った可動域があれば、そのまま使う。前の向きは今のまま）。</summary>
        public void CancelRangeCalibration()
        {
            if (!IsRangeCalibrating) return;
            var site = RangeSite;
            rangeRun.Cancel();
            forwardStep = -1;
            forwardError = "";
            rangeError = "";
            rangeOwnRecenterPending = false;
            rangeDeferredFrame = -1;
            notice?.Clear();
            Report(SessionEventTypes.RangeCalibration, "session", "cancel", "", site.ToString(), "可動域のキャリブレーションをやめました");
            Say(session != null && session.RangeOf(site) != null
                ? "可動域のキャリブレーションをやめました（前に測った可動域をそのまま使います）"
                : "可動域のキャリブレーションをやめました");
        }

        bool FinishRangeCalibration()
        {
            var channel = session != null ? session.Primary : null;
            string measuredAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
            var range = rangeRun.Build(measuredAt);
            if (range == null || channel == null) return Fail("可動域をまだ測り終えていません");
            var mapping = channel.Config.axisMapping;
            // 左右を別々に測ったときは、左の記録を左の追加肢の型で検証する（2026-12-09）
            var leftRange = rangeRun.BuildLeft(measuredAt);
            var leftChannel = leftRange != null ? LeftChannelFor(rangeRun.Site) : null;
            if (leftRange != null && leftChannel == null) return Fail("左の追加肢の入力が変わりました。始め直してください");
            var leftMapping = leftChannel != null ? leftChannel.Config.axisMapping : mapping;
            var errors = new List<string>();
            if (!RangeCalibration.Validate(range, mapping, RangeCalibration.MinRangeMeters(range.site), out string error))
                errors.Add(leftRange != null ? "右：" + error.Replace("\n", "\n右：") : error);
            if (leftRange != null && !RangeCalibration.Validate(leftRange, leftMapping, RangeCalibration.MinRangeMeters(leftRange.site), out string leftError))
                errors.Add("左：" + leftError.Replace("\n", "\n左："));
            if (errors.Count > 0)
            {
                string all = string.Join("\n", errors);
                rangeError = all;
                notice?.Show(RangeWaitText, 600f);
                Report(SessionEventTypes.RangeCalibration, "session", "failed", range.site.ToString(), all.Replace("\n", " / "),
                    $"可動域を使えません：{all.Replace("\n", "、")}");
                return Fail($"可動域を使えません。「1つ戻る」で測り直してください：\n{all}");
            }
            rangeRun.Finish();
            rangeError = "";
            session.SetRange(range);
            string text = RangeCalibration.Describe(RangeCalibration.Axes(range, mapping, false));
            string name = BodySiteNames.Japanese(range.site);
            if (leftRange != null)
            {
                session.SetRange(leftRange);
                text = $"右 {text}／左 {RangeCalibration.Describe(RangeCalibration.Axes(leftRange, leftMapping, false))}";
                name = $"{name}・{BodySiteNames.Japanese(leftRange.site)}";
            }
            string saveError = SaveRanges();
            notice?.Show(RangeDoneText, 2f);
            Report(SessionEventTypes.RangeCalibration, "session", "done", range.site.ToString(), text, $"可動域を測りました（{name}）：{text}");
            Say(saveError);
            return true;
        }

        // 右の追加肢の入力がその部位（右の部位）か
        bool PrimaryUses(BodySite site)
        {
            var channel = session != null ? session.Primary : null;
            return channel != null && BodySites.OnSide(channel.Config.inputSite, left: false) == site;
        }

        // 左の同じ部位を入力にしている、出している左の追加肢（site は右の部位）。なければ null
        LimbChannel LeftChannelFor(BodySite site)
        {
            if (session == null) return null;
            foreach (var channel in session.Channels)
                if (channel.Side == LimbSide.Left && channel.Active && BodySites.IsLeft(channel.Config.inputSite) &&
                    BodySites.OnSide(channel.Config.inputSite, left: false) == site) return channel;
            return null;
        }

        void ShowRangePrompt()
        {
            ResolveNotice();
            string prompt = CurrentRangePrompt;
            if (prompt.Length > 0) notice?.Show(prompt, 600f);
        }

        // 測っている途中に、楽な姿勢の記録とは別に右の追加肢が Re-center したら（Space、入力の切り替えなど）、変位の 0 が変わるので
        // 楽な姿勢から測り直す
        void OnRecenterDuringRange(SessionEvent e)
        {
            var primary = session != null ? session.Primary : null;
            if (primary == null || e.subject != primary.Subject) return;
            if (rangeOwnRecenterPending)
            {
                rangeOwnRecenterPending = false;
                return;
            }
            if (!rangeRun.IsActive || rangeRun.Index == 0) return;
            rangeRun.Begin(rangeRun.Site, primary.Config.axisMapping, rangeSharesForward, rangeRun.BothSides);
            rangeError = "";
            rangeDeferredFrame = -1;
            Report(SessionEventTypes.RangeCalibration, "session", "restart", "", rangeRun.Site.ToString(), "可動域：Re-center したので、楽な姿勢から測り直します");
            ShowRangePrompt();
            Say("Re-center したので、可動域は楽な姿勢から測り直します");
        }

        // 測った可動域を参加者IDのファイルと記録のフォルダに保存する。保存できなければその理由
        string SaveRanges()
        {
            if (session == null) return "";
            string id = plan != null ? plan.participantId : "";
            RangeCalibrationStore.Save(id, session.Ranges, out string error);
            recorder?.SaveJson(RangeCalibrationStore.RecordingFileName, RangeCalibrationStore.ToJson(id, session.Ranges));
            if (error.Length > 0) Debug.LogWarning($"[ExtraLimb] {error}", this);
            return error;
        }

        // 参加者の可動域を読み込む（前の参加者の可動域は消す）。読めなければその理由
        string LoadRanges(string participantId)
        {
            if (session == null) return "";
            session.ClearRanges();
            var ranges = RangeCalibrationStore.Load(participantId, out string error);
            if (error.Length > 0) Debug.LogWarning($"[ExtraLimb] {error}", this);
            if (ranges.Count == 0) return error;
            var sites = new List<string>();
            var names = new List<string>();
            foreach (var range in ranges)
            {
                session.SetRange(range);
                sites.Add(range.site.ToString());
                names.Add(BodySiteNames.Japanese(range.site));
            }
            Report(SessionEventTypes.RangeCalibration, "session", "loaded", "", string.Join(" ", sites),
                $"保存してあった可動域を読み込みました：{string.Join("・", names)}");
            recorder?.SaveJson(RangeCalibrationStore.RecordingFileName, RangeCalibrationStore.ToJson(participantId, session.Ranges));
            return error;
        }

        // 記録用：並進（cm）と回転ベクトル（度）
        static string ChannelsText(InputChannels values)
        {
            var t = values.translation * 100f;
            var r = values.rotation * Mathf.Rad2Deg;
            return string.Format(CultureInfo.InvariantCulture, "t=({0:F1},{1:F1},{2:F1})cm r=({3:F1},{4:F1},{5:F1})deg", t.x, t.y, t.z, r.x, r.y, r.z);
        }

        /// <summary>
        /// 次の条件を読み込む（N。PageDown でも。2026-12-09 に PageDown のない PC のため N を足した）。
        /// トラッカーの確認・可動域のキャリブレーションの途中は読み込まない（B の隣の N を押し間違えても進まない）。
        /// </summary>
        public bool Next()
        {
            if (!RequireExperiment()) return false;
            if (!HasPlan) return Fail("提示順がありません（参加者IDを入れて「提示順を作成」）");
            if (trackerCheck.IsActive) return Fail("トラッカーの確認の途中です（やめるときは「確認をやめる」）");
            if (IsRangeCalibrating) return Fail("可動域を測っている途中です（やめるときは Esc）");
            if (currentIndex + 1 >= plan.Count) return Fail("最後の条件です");
            return Load(currentIndex + 1);
        }

        /// <summary>前の条件を読み込む（Backspace。PageUp でも）。トラッカーの確認・可動域のキャリブレーションの途中は読み込まない。</summary>
        public bool Previous()
        {
            if (!RequireExperiment()) return false;
            if (!HasPlan) return Fail("提示順がありません");
            if (trackerCheck.IsActive) return Fail("トラッカーの確認の途中です（やめるときは「確認をやめる」）");
            if (IsRangeCalibrating) return Fail("可動域を測っている途中です（やめるときは Esc）");
            if (currentIndex <= 0) return Fail("最初の条件です");
            return Load(currentIndex - 1);
        }

        /// <summary>今の条件を読み込み直して、始めからやり直す（R）。HMD には通知を出さない。</summary>
        public bool Redo()
        {
            if (!RequireExperiment()) return false;
            if (IsRunning) return Fail("課題の途中です。中止（Esc）してから");
            if (Current == null) return Fail("条件を読み込んでいません");
            if (phase == TrialPhase.Rating) Abort();
            return Load(currentIndex, false);
        }

        // ---- 課題 ----

        /// <summary>
        /// 読み込んだ条件の課題を始める（Enter）：参加者が止まるのを待って Re-center → 案内 → カウントダウン → 前半 → 案内 → カウントダウン → 後半。
        /// 始められないとき（CanStart）は理由を出して断る。
        /// </summary>
        public bool StartTrial()
        {
            if (!CanStart(out string reason)) return Fail(reason);
            BeginSettle(false);
            return true;
        }

        /// <summary>今の設定のまま、同じ流れで練習する（提示順には数えない。評価は取らない）。</summary>
        public bool StartPractice()
        {
            if (IsRunning) return Fail("課題の途中です");
            if (phase == TrialPhase.Rating) return Fail("口頭評価を入れてから");
            if (trackerCheck.IsActive) return Fail("トラッカーの確認の途中です");
            if (IsRangeCalibrating) return Fail("可動域のキャリブレーションの途中です");
            var problems = new List<string>();
            AddTrackingProblems(problems);
            if (problems.Count > 0) return Fail(string.Join("\n", problems));
            phaseBeforePractice = phase;
            BeginSettle(true);
            return true;
        }

        /// <summary>
        /// 今の条件の課題を始められるか（2026-11-15）。体の寸法を入れてあり、そのブロックの部位のトラッカーを確認してあり、
        /// 動かしている追加肢の入力を追跡できていること。始められなければ、理由を改行で区切って reason に入れる。
        /// </summary>
        public bool CanStart(out string reason)
        {
            var problems = new List<string>();
            if (!IsExperimentMode)
            {
                problems.Add("デモモードでは使えません（実験モードに切り替えてください）");
            }
            else if (phase != TrialPhase.Ready || Current == null)
            {
                problems.Add(phase == TrialPhase.Idle || Current == null ? "先に条件を読み込んでください（次へ：N）"
                    : IsRunning ? "課題の途中です" : "この条件は終わっています（やり直しは R、次へは N）");
            }
            else
            {
                var body = session != null ? session.Body : null;
                if (body != null && body.IsReady && !body.Calibration.IsCalibrated) problems.Add("身長・肩幅・手の長さを入れて「反映」を押してください");
                if (trackerCheck.IsActive) problems.Add("トラッカーの確認の途中です");
                var missing = new List<string>();
                foreach (var site in TrackerSitesForBlock(Current.block))
                    if (!IsTrackerSiteDone(site)) missing.Add(BodySiteNames.Japanese(site));
                if (missing.Count > 0) problems.Add($"トラッカーの確認がまだです（{string.Join("・", missing)}）");
                if (IsRangeCalibrating) problems.Add("可動域のキャリブレーションの途中です");
                else if (session != null && session.UseRangeCalibration && RangeRecipes.Has(Current.inputSite))
                {
                    var missingRanges = MissingRangeSites(Current.inputSite);
                    if (missingRanges.Count > 0)
                        problems.Add($"可動域のキャリブレーションがまだです（{string.Join("・", missingRanges.ConvertAll(BodySiteNames.Japanese))}）");
                }
                AddTrackingProblems(problems);
            }
            reason = string.Join("\n", problems);
            return problems.Count == 0;
        }

        // 追加肢の入力を追跡できていること。実験モードでは左右とも必須（2026-12-09）。デモモードでは左はトラッカーがなくても始められる
        // （左の追加肢は止め、右だけで行う。LeftLimbNote）。
        // 左右の同じ部位のトラッカーがそろわず、前の向きも記録していなければ、前の向きを記録してもらう
        void AddTrackingProblems(List<string> problems)
        {
            if (session == null) return;
            foreach (var channel in session.Channels)
            {
                if (!channel.Active) continue;
                if (!channel.IsInputValid)
                {
                    if (channel.Side != LimbSide.Left || IsExperimentMode) problems.Add($"{channel.Label}の追加肢：{channel.StatusMessage}");
                    continue;
                }
                if (!channel.Pipeline.BodyFrame.HasForward && !session.HasForwardPair(channel.ReferenceId))
                    problems.Add($"{channel.Label}の追加肢：前の向きがまだありません（左右の同じ部位のトラッカーがないため自動で求められません）。" +
                                 $"参加者に前を向いてもらい、Re-center の後に入力の部位を前へ {session.MinForwardGestureMeters * 100f:F0} cm 以上出して F を押してください（一度記録すれば保存されます）");
            }
        }

        // ---- 開始の前の待ち（2026-11-15） ----

        void BeginSettle(bool isPractice)
        {
            settlePractice = isPractice;
            settledByHand = false;
            stillness.Reset();
            SetPhase(TrialPhase.Settle);
            ResolveNotice();
            notice?.Show(FeetPairOnly() ? SettleFeetText : SettleText, 600f);
            Report(SessionEventTypes.Settle, isPractice ? "practice" : "condition", "start", "", "", "参加者が止まるのを待っています（止まったら Re-center して始めます）");
            Say("");
        }

        // 前の向きを膝か足首の組から求めるとき（肩の組がないとき）は、両足をそろえてもらう。左右の組がなければ（右だけ）そろえなくてよい
        bool FeetPairOnly() => !PairTracked(BodySite.RightShoulder) && (PairTracked(BodySite.RightKnee) || PairTracked(BodySite.RightAnkle));

        bool PairTracked(BodySite rightSite)
        {
            var registry = session != null ? session.Registry : null;
            if (registry == null) return false;
            var leftSite = BodySites.Mirror(rightSite);
            if (session.IsSiteHeld(rightSite) || session.IsSiteHeld(leftSite)) return false;
            foreach (var space in new[] { PoseSpace.Replay, PoseSpace.SteamVR, PoseSpace.Virtual })
            {
                var right = registry.FindBySite(rightSite, space);
                var left = registry.FindBySite(leftSite, space);
                if (right != null && left != null && right.TryGetPose(out _) && left.TryGetPose(out _)) return true;
            }
            return false;
        }

        void UpdateSettle()
        {
            settlePoses.Clear();
            var registry = session != null ? session.Registry : null;
            if (session != null && registry != null)
            {
                foreach (var channel in session.Channels)
                {
                    if (!channel.Active || string.IsNullOrEmpty(channel.InputId)) continue;
                    // 止めている左の追加肢（トラッカーがない）は待たない
                    if (channel.Side == LimbSide.Left && !channel.IsInputValid) continue;
                    var pose = default(Pose);
                    bool tracked = registry.TryGet(channel.InputId, out var source) && source.TryGetPose(out pose);
                    settlePoses.Add((channel.InputId, tracked, pose));
                }
            }
            if (settledByHand || stillness.Update(settlePoses, Time.unscaledDeltaTime)) FinishSettle();
        }

        void FinishSettle()
        {
            bool byHand = settledByHand;
            notice?.Clear();
            bool newBlock = !settlePractice && IsExperimentMode && Current != null && Current.block != ringBlock;
            using (session != null ? session.WithOrigin(ChangeOrigins.TrialStart) : default)
            {
                // ブロックの最初の開始では、休憩で座り直したのに合わせてアバターも座り直す（Re-center と同じフレームで、追加肢の付け根が新しい体になる）
                if (newBlock) session?.SeatAvatar();
                if (!byHand) session?.RequestRecenter();
                Report(SessionEventTypes.Settle, settlePractice ? "practice" : "condition", byHand ? "manual" : "still", "", "",
                    byHand ? "実験者が Re-center したので始めます" : "参加者が止まったので Re-center して始めます");
            }
            // ブロックの最初の開始では、休憩で座り直したのに合わせて円を置き直す
            if (newBlock)
            {
                ResolveTask();
                task?.Relayout();
                ringBlock = Current.block;
            }
            BeginTrial(settlePractice);
        }

        void BeginTrial(bool isPractice)
        {
            practice = isPractice;
            if (practice) practiceCount++;
            else attempts[currentIndex]++;
            seg1Start = seg1End = seg2Start = seg2End = double.NaN;
            hits[0] = hits[1] = null;
            startedAt = Elapsed();
            matchesAtStart = practice || Matches(Current);
            drivenAtStart = DrivenLimbCount();
            ResolveNotice();
            ResolveTask();
            timeline.Start(Now, timing);
            if (practice)
                Report(SessionEventTypes.TrialStart, "practice", "", "", Int(practiceCount), $"練習を始めました（{practiceCount}回目）");
            else
                Report(SessionEventTypes.TrialStart, "condition", Number(currentIndex), "", Int(attempts[currentIndex]),
                    $"条件 {currentIndex + 1} の課題を始めました（{attempts[currentIndex]}回目）" + (matchesAtStart ? "" : "。設定が条件と違います"));
            SetPhase(TrialPhase.Lead);
            ProcessCues();
            Say("");
        }

        /// <summary>課題を中止する（Esc）。同じ条件の始め（準備）に戻る。評価の入力中なら評価を捨てる。開始の前の待ちならやめるだけ。</summary>
        public bool Abort()
        {
            if (IsRangeCalibrating && !IsRunning)
            {
                CancelRangeCalibration();
                return true;
            }
            if (phase == TrialPhase.Settle)
            {
                notice?.Clear();
                Report(SessionEventTypes.Settle, settlePractice ? "practice" : "condition", "abort", "", "", "開始の前の待ちをやめました");
                SetPhase(settlePractice ? phaseBeforePractice : TrialPhase.Ready);
                Say("開始をやめました");
                return true;
            }
            if (IsRunning)
            {
                var was = phase;
                timeline.Stop();
                task?.CancelSegment();
                notice?.Show(abortText, 2f);
                Report(SessionEventTypes.TrialAbort, practice ? "practice" : "condition", practice ? "" : Number(currentIndex), was.ToString(), "",
                    practice ? "練習を中止しました" : $"条件 {currentIndex + 1} の課題を中止しました（{PhaseLabel(was)}）");
                WriteRow(practice ? "practice_aborted" : "aborted");
                if (practice)
                {
                    practice = false;
                    SetPhase(phaseBeforePractice);
                    Say("練習を中止しました");
                }
                else
                {
                    if (StatusOf(currentIndex) != ConditionStatus.Done) statuses[currentIndex] = ConditionStatus.Aborted;
                    SetPhase(TrialPhase.Ready);
                    Say("中止しました");
                }
                return true;
            }
            if (phase == TrialPhase.Rating)
            {
                Report(SessionEventTypes.TrialAbort, "condition", Number(currentIndex), phase.ToString(), "", $"条件 {currentIndex + 1} の口頭評価をやめました");
                WriteRow("aborted");
                if (StatusOf(currentIndex) != ConditionStatus.Done) statuses[currentIndex] = ConditionStatus.Aborted;
                rating.Clear();
                SetPhase(TrialPhase.Ready);
                Say("評価を中止しました");
                return true;
            }
            return false;
        }

        void Update()
        {
            if (trackerCheck.IsActive) UpdateTrackerCheck();
            if (phase == TrialPhase.Settle) UpdateSettle();
            if (timeline.Running) ProcessCues();
            if (rangeDeferredFrame >= 0 && Time.frameCount >= rangeDeferredFrame) CompleteDeferredRangePose();
            UpdateRangeTriggers();
        }

        // 可動域を測っている間（始めの前の向きも）に、左右どちらかのコントローラーのトリガーを引いたら今の姿勢を記録する（B と同じ）。
        // 引いた瞬間に1回だけ記録する（引いたままでは続けて記録しない。測り始めたときにすでに引いていても記録しない）。
        // 測り始めるのはパネルか B（課題の把持でトリガーを引いても始まらないように）
        void UpdateRangeTriggers()
        {
            var input = ControllerInput.Provider;
            for (int i = 0; i < rangeTriggers.Length; i++)
            {
                var hand = (ControllerHand)i;
                bool wasPressed = rangeTriggers[i].State;
                bool pressed = rangeTriggers[i].Update(input.GetTrigger(hand));
                if (!pressed || wasPressed || !IsRangeCalibrating || IsRunning || phase == TrialPhase.Rating) continue;
                bool captured;
                using (session != null ? session.WithOrigin(ChangeOrigins.Trigger) : default)
                    captured = CaptureRangePose();
                if (captured) input.Vibrate(hand, RangeHapticAmplitude, RangeHapticSeconds);
            }
        }

        void ProcessCues()
        {
            cueBuffer.Clear();
            timeline.Advance(Now, cueBuffer);
            if (cueBuffer.Count == 0) return;
            using (session != null ? session.WithOrigin(ChangeOrigins.System) : default)
            {
                foreach (var cue in cueBuffer) HandleCue(cue);
            }
        }

        void HandleCue(TrialCue cue)
        {
            string subject = practice ? "practice" : "condition";
            switch (cue)
            {
                case TrialCue.LeadMessage:
                    notice?.Show(segment1Text, timing.leadMessageSeconds);
                    break;
                case TrialCue.Countdown1:
                case TrialCue.Countdown2:
                    notice?.Countdown(timing.countdown, startText);
                    break;
                case TrialCue.Segment1Start:
                    seg1Start = Elapsed();
                    SetPhase(TrialPhase.Segment1);
                    task?.BeginSegment(1, false);
                    Report(SessionEventTypes.SegmentStart, subject, "1", "", "", "前半（追加肢だけ）を始めました");
                    SegmentStarted?.Invoke(1, false);
                    break;
                case TrialCue.Segment1End:
                    seg1End = Elapsed();
                    hits[0] = task?.EndSegment(1);
                    Report(SessionEventTypes.SegmentEnd, subject, "1", "", hits[0].HasValue ? Int(hits[0].Value) : "",
                        "前半を終えました" + (hits[0].HasValue ? $"（到達 {hits[0].Value}）" : ""));
                    SegmentEnded?.Invoke(1);
                    SetPhase(TrialPhase.Interlude);
                    break;
                case TrialCue.InterludeMessage:
                    notice?.Show(segment2Text, timing.interludeMessageSeconds);
                    break;
                case TrialCue.Segment2Start:
                    seg2Start = Elapsed();
                    SetPhase(TrialPhase.Segment2);
                    task?.BeginSegment(2, true);
                    Report(SessionEventTypes.SegmentStart, subject, "2", "", "", "後半（本来の腕も使う）を始めました");
                    SegmentStarted?.Invoke(2, true);
                    break;
                case TrialCue.Segment2End:
                    seg2End = Elapsed();
                    hits[1] = task?.EndSegment(2);
                    Report(SessionEventTypes.SegmentEnd, subject, "2", "", hits[1].HasValue ? Int(hits[1].Value) : "",
                        "後半を終えました" + (hits[1].HasValue ? $"（到達 {hits[1].Value}）" : ""));
                    SegmentEnded?.Invoke(2);
                    notice?.Show(endText, 2f);
                    FinishTrial();
                    break;
            }
        }

        void FinishTrial()
        {
            if (practice)
            {
                WriteRow("practice");
                practice = false;
                SetPhase(phaseBeforePractice);
                Say("練習が終わりました");
                return;
            }
            rating.Clear();
            SetPhase(TrialPhase.Rating);
            Say("");
        }

        // ---- 口頭評価 ----

        /// <summary>次の項目に評価（1〜7）を入れる（数字キー）。3項目そろったら条件を終える。</summary>
        public bool EnterRating(int value)
        {
            if (phase != TrialPhase.Rating)
                return Fail(phase == TrialPhase.Done || phase == TrialPhase.Break || phase == TrialPhase.Finished
                    ? "評価を直すときは、パネルの数字のボタンを押してください"
                    : "今は評価の入力中ではありません");
            int item = rating.Enter(value);
            if (item < 0) return false;
            AfterRating(item);
            return true;
        }

        /// <summary>
        /// 項目 item に評価を入れる（パネル）。評価の入力中ならそのまま入れ、条件を終えた後なら直して conditions.csv に1行足す（status＝corrected）。
        /// </summary>
        public bool SetRating(int item, int value)
        {
            if (phase == TrialPhase.Rating)
            {
                if (!rating.Set(item, value)) return false;
                AfterRating(item);
                return true;
            }
            if ((phase == TrialPhase.Done || phase == TrialPhase.Break || phase == TrialPhase.Finished) && StatusOf(currentIndex) == ConditionStatus.Done)
            {
                int old = rating[item];
                if (old == value || !rating.Set(item, value)) return false;
                Report(SessionEventTypes.Rating, "condition", ConditionRating.ItemKeys[item], old > 0 ? Int(old) : "", Int(value),
                    $"条件 {currentIndex + 1} の「{ConditionRating.ItemNames[item]}」を {value} に直しました");
                WriteRow("corrected");
                Say($"「{ConditionRating.ItemNames[item]}」を {value} に直しました");
                return true;
            }
            return Fail("今は評価を入れられません");
        }

        void AfterRating(int item)
        {
            Report(SessionEventTypes.Rating, "condition", ConditionRating.ItemKeys[item], "", Int(rating[item]),
                $"条件 {currentIndex + 1}：「{ConditionRating.ItemNames[item]}」{rating[item]}");
            if (rating.IsComplete)
            {
                CompleteCondition();
                return;
            }
            Say("");
        }

        void CompleteCondition()
        {
            var spec = Current;
            statuses[currentIndex] = ConditionStatus.Done;
            WriteRow("done");
            Report(SessionEventTypes.ConditionDone, "condition", Number(currentIndex), "", rating.ToString(),
                $"条件 {currentIndex + 1}/{plan.Count} を終えました（評価 {rating}）");
            bool last = currentIndex >= plan.Count - 1;
            if (last)
            {
                SetPhase(TrialPhase.Finished);
                notice?.Show(finishedText, 3f);
                int remaining = plan.Count - DoneCount;
                Report(SessionEventTypes.Finished, "session", "", "", Int(DoneCount), "最後の条件を終えました");
                Say(remaining == 0 ? "" : $"終えていない条件が {remaining} あります（提示順の一覧から選べます）");
            }
            else if (plan.conditions[currentIndex + 1].block != spec.block)
            {
                breakStartedAt = Time.unscaledTime;
                SetPhase(TrialPhase.Break);
                notice?.Show(breakText, 3f);
                Report(SessionEventTypes.Break, "session", Number(spec.block), "", "", $"ブロック {spec.block + 1}/{plan.BlockCount}（{spec.inputSiteName}）を終えました。休憩");
                Say("");
            }
            else
            {
                SetPhase(TrialPhase.Done);
                Say("");
            }
        }

        // ---- 記録 ----

        void WriteRow(string status)
        {
            if (recorder == null || !recorder.IsRecording) return;
            var spec = practice ? null : Current;
            var config = session != null && session.Primary != null ? session.Primary.Config : null;
            string actual = config != null ? $"{config.attachPointId}|{config.inputSite}|{config.mappingPresetId}" : "";
            row.Clear()
                .Add(plan?.participantId ?? "")
                .Add(plan != null ? Number(plan.latinRow) : "")
                .Add(spec != null ? Number(spec.order) : "practice")
                .Add(spec?.Code ?? "")
                .Add(spec != null ? Number(spec.block) : "")
                .Add(spec != null ? spec.inputSite.ToString() : "")
                .Add(spec != null ? Number(spec.indexInBlock) : "")
                .Add(spec != null ? spec.attachPointId : config?.attachPointId ?? "")
                .Add(spec != null ? spec.inputSite.ToString() : config?.inputSite.ToString() ?? "")
                .Add(spec != null ? spec.mappingPresetId : config?.mappingPresetId ?? "");
            if (config != null) row.Add(config.positionGain, 2);
            else row.AddEmpty();
            row.Add(matchesAtStart)
                .Add(spec != null ? AttemptsOf(currentIndex) : practiceCount)
                .Add(status)
                .Add(loadedAt, 3).Add(startedAt, 3)
                .Add(seg1Start, 3).Add(seg1End, 3).Add(seg2Start, 3).Add(seg2End, 3);
            AddCount(hits[0]);
            AddCount(hits[1]);
            for (int i = 0; i < rating.Count; i++) AddCount(rating[i] > 0 ? rating[i] : (int?)null);
            row.Add(recenterRequests)
                .Add(spec != null && !matchesAtStart ? $"設定が条件と違う：{actual}" : "")
                .Add(session != null && session.TwoLimbs ? 2 : 1)
                .Add(drivenAtStart);
            recorder.WriteTableRow(ConditionsFileName, ConditionColumns, row);
        }

        // トラッカーで動かしている追加肢の数（左のトラッカーがなく、左を止めていれば 1）
        int DrivenLimbCount()
        {
            int count = 0;
            if (session != null)
                foreach (var channel in session.Channels)
                    if (channel.Active && channel.IsInputValid) count++;
            return count;
        }

        void AddCount(int? value)
        {
            if (value.HasValue) row.Add(value.Value);
            else row.AddEmpty();
        }

        double Elapsed() => recorder != null && recorder.IsRecording ? recorder.ElapsedSeconds : double.NaN;

        void ResetTimes()
        {
            loadedAt = startedAt = double.NaN;
            seg1Start = seg1End = seg2Start = seg2End = double.NaN;
            hits[0] = hits[1] = null;
        }

        void Report(string type, string subject, string key, string oldValue, string newValue, string text) =>
            session?.Report(type, subject, key, oldValue, newValue, text);

        void SetPhase(TrialPhase next)
        {
            if (phase == next) return;
            phase = next;
            PhaseChanged?.Invoke(next);
        }

        void Say(string text) => message = text ?? "";

        bool Fail(string text)
        {
            Say(text);
            return false;
        }

        // 課題の時刻は実時間（記録の時刻と同じ時計。フレームの途中で呼ばれても古い時刻にならない）
        static double Now => Time.realtimeSinceStartupAsDouble;

        // 記録には 1 始まりの番号を書く
        static string Number(int zeroBased) => (zeroBased + 1).ToString(CultureInfo.InvariantCulture);

        static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
