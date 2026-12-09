using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ExtraLimb.Body;
using ExtraLimb.Core;
using ExtraLimb.Experiment;
using ExtraLimb.Limb;
using ExtraLimb.Tracking;
using UnityEngine;
using UnityEngine.UIElements;

namespace ExtraLimb.UI
{
    /// <summary>
    /// 実験者パネル。UI Toolkit で、モニタの右にパネル、左上に大きな文字の表示を出す。パネルは画面（モニタ）にだけ描かれ、HMD には映らない。
    /// <list type="bullet">
    /// <item>左上の表示：条件と段階・残り時間（大きな数字と進み具合の線）、動かしている追加肢の設定（生やす位置｜入力の部位｜型｜ゲイン）と追跡が切れたときの札（赤）、
    /// 記録の状態、機器の異常（ITrackerProviderStatus のうち知らせることがあるものだけ）。</item>
    /// <item>パネルの上で、デモと実験を切り替える（WorkshopMode）。デモでは「デモ」の欄（今の設定のままの練習、トラッカーの確認、
    /// 生やす位置 × 入力部位 × 型の全組み合わせの一覧、実験で使う型の選択）を出す。実験モードでは、条件で決まる設定を変えるボタンを押せなくする。</item>
    /// <item>実験モードでは、パネルの上（見出しの下）に「次にやること」の欄を固定する（2026-12-09）。実験の流れ（準備：参加者ID → 体の寸法 →
    /// トラッカーの確認、ブロックごと：可動域 → 条件 → 休憩、終了）のどこにいるかを小さな札で示し、今やることを1文と、押すボタン1つ（キーを添える）で出す。
    /// その段階で使う入力欄（参加者ID・体の寸法・口頭評価・可動域の今の値）もこの欄に出す。下の欄は「調整・確認」としてたたんでおく。</item>
    /// <item>パネル：使う順に、参加者（ID・提示順・身長と肩幅）、デモまたは提示順の一覧、可動域、リーチング課題、追加肢、記録。
    /// たまに使う欄（表示、HMD へのメッセージ、入力の詳細、ログの再生、動作確認用のボタン、ホットキー）はたたんでおく。</item>
    /// </list>
    /// 実験者が読むので、手順に要らない情報（実装のステップ、クラス名、内部の値）は出さない。ボタンのキーは小さく添える。
    /// 選ぶもの（生やす位置・入力の部位・型・評価）はつながった切り替えボタンにし、次に押すボタンだけを塗る。
    /// ボタンからの操作は LimbSession などの公開のメソッドを呼び、出どころを panel として記録に残す。
    /// 字は Windows の日本語フォントを使う（UIFonts）。見た目は Resources/ExtraLimbUI/ExperimenterPanel.uss。
    /// </summary>
    [DefaultExecutionOrder(10060)]
    [RequireComponent(typeof(UIDocument))]
    public class ExperimenterPanel : MonoBehaviour
    {
        /// <summary>見た目（USS）を Resources から読むときのパス。</summary>
        public const string StyleResourcePath = "ExtraLimbUI/ExperimenterPanel";

        [Tooltip("空ならシーンから探す")]
        [SerializeField] LimbSession session;
        [Tooltip("空ならシーンから探す")]
        [SerializeField] ExperimentRecorder recorder;
        [Tooltip("空ならシーンから探す（なければ「動作確認用のボタン」の欄を出さない）")]
        [SerializeField] PracticeButtonBoard practice;
        [Tooltip("空ならシーンから探す")]
        [SerializeField] AvatarMirror mirror;
        [Tooltip("空なら同じ GameObject かシーンから探す")]
        [SerializeField] HotkeyMap hotkeys;
        [Tooltip("空ならシーンから探す")]
        [SerializeField] SpectatorCamera spectator;
        [Tooltip("空ならシーンから探す")]
        [SerializeField] DebugOverlay overlay;
        [Tooltip("空ならシーンから探す")]
        [SerializeField] HmdNotice notice;
        [Tooltip("空ならシーンから探す（なければ「条件の進行」の欄を出さない）")]
        [SerializeField] ConditionRunner runner;
        [Tooltip("空ならシーンから探す（なければ「ログの再生」の欄を出さない）")]
        [SerializeField] LogReplayer replayer;
        [Tooltip("空ならシーンから探す")]
        [SerializeField] ReachTask reach;
        [Tooltip("見た目。空なら Resources の StyleResourcePath から読む")]
        [SerializeField] StyleSheet styleSheet;
        [Tooltip("パネルを出すか（ホットキー H で切り替える）。左上の大きな表示はいつも出す")]
        [SerializeField] bool visible = true;
        [Tooltip("表示を更新する間隔（秒）")]
        [SerializeField] float refreshInterval = 0.066f;

        static readonly string[] HandAxisNames = { "右", "上", "前" };
        const string SelectedClass = "el-button--selected";
        const string MissingClass = "el-button--missing";
        const string PrimaryClass = "el-button--primary";
        // リッチテキストに使う色（USS の色にそろえる）
        const string LiveHex = "#5CC2BD", CautionHex = "#E0B15C", DangerHex = "#E8665C";

        UIDocument document;
        VisualElement root, panel, banner;
        bool built;
        float nextRefresh;

        // 左上の表示
        VisualElement bannerHeadline, bannerProgress, bannerProgressFill, bannerDevices;
        Label bannerMeta, bannerPhase, bannerTimer, bannerSub, bannerNext;
        readonly List<(VisualElement row, Label text, Label pill)> bannerLimbs = new List<(VisualElement, Label, Label)>();
        readonly List<Label> bannerDeviceLines = new List<Label>();
        readonly List<ITrackerProviderStatus> providers = new List<ITrackerProviderStatus>();
        TrackerMonitor monitor;

        // モード
        Button demoModeButton, experimentModeButton;

        // 参加者
        TextField participantField, rowField, heightField, shoulderField, handLengthField;
        Label planLabel, designLabel, participantMessage, bodyMessage, bodyHint;
        Button createPlanButton, bodyApplyButton;
        VisualElement idRow, bodyRow, handRow;
        // 体の寸法を「反映」したときの参加者ID（次にやることの欄で、参加者ごとに反映を押してもらう）
        string bodyConfirmedFor = "";

        // デモ（今の設定のままの練習、組み合わせの一覧、実験で使う型）
        Foldout demoSection;
        Label demoPhaseLabel, demoMessage;
        Button demoStartButton, demoAbortButton;
        readonly List<(Button button, int pointIndex, string pointId, BodySite site, MappingPreset preset)> comboButtons =
            new List<(Button, int, string, BodySite, MappingPreset)>();
        readonly List<(Button button, BodySite site, MappingPreset preset)> designChips = new List<(Button, BodySite, MappingPreset)>();

        // 次にやること（実験モード。パネルの上に固定し、下の欄をスクロールしても動かない。2026-12-09）
        enum FlowStep { Plan, Body, TrackerCheck, TrackerChecking, Load, Range, Ranging, Ready, Blocked, Settle, Running, Rating, Done, Break, Finished }
        enum FlowChip { Plan, Body, Trackers, Range, Condition, Break }
        VisualElement flowCard, flowProgress, flowInputs, flowSecondary, ratingBox;
        Label flowMeta, flowCondition, flowHeadline, flowDetail, flowLive, flowWarning, flowMessage;
        Button flowPrimary, flowPracticeButton, flowPrevButton, flowRedoButton, flowRangeAgainButton, flowCheckAgainButton,
            flowCheckCancelButton, flowRangeBackButton, flowRangeCancelButton, flowRecenterButton, flowAbortButton, flowRatingEditButton;
        // 終えた条件の評価を直すために、評価の欄を開いているか（段階か条件が変わると閉じる）
        bool ratingEditOpen;
        (FlowStep step, int index) ratingEditFor;
        Action flowPrimaryAction;
        // 左上の表示に出す「次：…」（実験モード、課題の途中は空）
        string flowNext = "";
        readonly List<(Label chip, FlowChip kind, int index, string text)> flowChips = new List<(Label, FlowChip, int, string)>();
        ConditionPlan chipsPlan;
        bool chipsBuilt;
        readonly Label[] ratingLabels = new Label[3];
        readonly Button[,] ratingButtons = new Button[3, ConditionRating.Max];
        // 次にやることの欄へ一時的に移している入力欄（参加者ID・体の寸法）→ 元の場所に置いた目印
        readonly Dictionary<VisualElement, VisualElement> borrowed = new Dictionary<VisualElement, VisualElement>();

        // デモのトラッカーの確認（入力の部位を順に動かしてもらう。左のトラッカーがなければ「左はなし」）
        Button trackerCheckButton, trackerCheckSkipLeftButton, trackerCheckCancelButton;
        Label trackerCheckLabel, trackerCheckList, layoutWarningLabel, leftLimbNoteLabel;

        // 提示順の一覧（実験モード）
        Foldout sequenceSection;
        VisualElement sequenceList;
        ConditionPlan listedPlan;
        readonly List<Button> sequenceButtons = new List<Button>();

        // 欄と初めの開閉（実験モードではたたみ、デモモードに戻すと初めの開閉に戻す）
        readonly List<(Foldout section, bool open)> foldouts = new List<(Foldout, bool)>();
        Label adjustHint;
        bool? shownExperiment;

        // 可動域のキャリブレーション（2026-12-02）
        Foldout rangeSection;
        Label rangeStatusLabel, rangeInstructionLabel, rangeLiveLabel, rangeAxesLabel, rangeGainsLabel;
        Button rangeStartButton, rangeCaptureButton, rangeBackButton, rangeCancelButton;
        VisualElement rangeButtonRow;

        // リーチング課題
        Foldout reachSection;
        Label reachRingLabel, reachReachableLabel, reachLiveLabel, reachMessageLabel;
        Button reachPlaceButton;
        Toggle reachIdleToggle, reachProbesToggle, practiceVisibleToggle;

        // 追加肢
        Foldout limbSection;
        VisualElement sideRow;
        Button rightButton, leftButton, twoLimbsButton, trackerListButton;
        Label attachState;
        readonly List<(Button button, AttachPointDefinition point)> attachButtons = new List<(Button, AttachPointDefinition)>();
        readonly List<(Button button, BodySite site)> siteButtons = new List<(Button, BodySite)>();
        Label channelStatus, assignHint, assignMessage;
        Button assignButton;
        VisualElement presetRow;
        readonly List<(Button button, MappingPreset preset)> presetButtons = new List<(Button, MappingPreset)>();
        BodySite? presetSite;
        Label axesLabel, gainLabel, forwardLabel, forwardMessage, limbLayoutWarning, limbLockNote;
        readonly Toggle[] invertToggles = new Toggle[3];
        // 実験モードでは押せない（条件で決まる設定を変える）ボタン
        readonly List<VisualElement> lockables = new List<VisualElement>();

        // 入力の詳細
        Foldout detailSection;
        Label inputLabel, referenceLabel, uLabel, instructionLabel, leverLabel, graspLabel;
        Button referenceButton;
        readonly Label[,] channelCells = new Label[InputChannelInfo.All.Length, 5];

        // 記録
        Label recordStatus, recordFolder, recordMessage;
        Button recordButton;

        // 表示・HMD へのメッセージ
        Toggle markerToggle, mirrorToggle, overlayToggle, overlayHmdToggle, autoForwardToggle;
        Label viewLabel, noticeLabel;
        TextField noticeField;

        // ログの再生
        Foldout replaySection;
        Label replayFolderLabel, replayStatusLabel, replayErrorLabel;
        Button replayPlayButton;
        readonly List<(Button button, float speed)> replaySpeedButtons = new List<(Button, float)>();

        // 動作確認用のボタン・ホットキー
        Label practiceLabel;
        VisualElement hotkeyList;

        /// <summary>パネルを出しているか（左上の大きな表示はいつも出す）。</summary>
        public bool Visible
        {
            get => visible;
            set
            {
                visible = value;
                if (panel != null) panel.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        /// <summary>パネルの文字の欄（身長など）に入力しているか。この間はホットキーを無視する。</summary>
        public bool IsTypingText
        {
            get
            {
                var focused = root?.panel?.focusController?.focusedElement as VisualElement;
                return focused != null && (focused is TextField || focused.GetFirstAncestorOfType<TextField>() != null);
            }
        }

        void OnEnable()
        {
            document = GetComponent<UIDocument>();
            if (session == null) session = FindFirstObjectByType<LimbSession>();
            if (recorder == null) recorder = FindFirstObjectByType<ExperimentRecorder>();
            if (practice == null) practice = FindFirstObjectByType<PracticeButtonBoard>();
            if (mirror == null) mirror = FindFirstObjectByType<AvatarMirror>();
            if (hotkeys == null) hotkeys = GetComponent<HotkeyMap>();
            if (hotkeys == null) hotkeys = FindFirstObjectByType<HotkeyMap>();
            if (spectator == null) spectator = FindFirstObjectByType<SpectatorCamera>();
            if (overlay == null) overlay = FindFirstObjectByType<DebugOverlay>();
            if (notice == null) notice = FindFirstObjectByType<HmdNotice>();
            if (runner == null) runner = FindFirstObjectByType<ConditionRunner>();
            if (replayer == null) replayer = FindFirstObjectByType<LogReplayer>();
            if (reach == null) reach = FindFirstObjectByType<ReachTask>();
            monitor = FindFirstObjectByType<TrackerMonitor>();
            if (styleSheet == null) styleSheet = Resources.Load<StyleSheet>(StyleResourcePath);
            // UIDocument を入れ直すと要素が作り直されるので、次の Update で組み立て直す
            built = false;
        }

        void Update()
        {
            if (!built) TryBuild();
            // 第三者視点はパネルの左に描く
            if (spectator != null) spectator.RightMarginPixels = built && visible && panel != null ? PanelWidth() : 0f;
            if (!built || Time.unscaledTime < nextRefresh) return;
            nextRefresh = Time.unscaledTime + refreshInterval;
            Refresh();
        }

        float PanelWidth()
        {
            float width = panel.resolvedStyle.width;
            return float.IsNaN(width) || width <= 0f ? 448f : width;
        }

        // ---- 組み立て ----

        void TryBuild()
        {
            if (document == null || document.rootVisualElement == null) return;
            // 追加肢の準備（LimbSession.Start）ができてから組み立てる
            if (session != null && session.Channels.Count == 0 && Time.frameCount < 300) return;

            var documentRoot = document.rootVisualElement;
            documentRoot.Clear();
            if (styleSheet != null && !documentRoot.styleSheets.Contains(styleSheet)) documentRoot.styleSheets.Add(styleSheet);
            UIFonts.ApplyJapanese(documentRoot);
            root = new VisualElement { pickingMode = PickingMode.Ignore };
            root.AddToClassList("el-root");
            root.style.position = Position.Absolute;
            root.style.left = root.style.right = root.style.top = root.style.bottom = 0;
            documentRoot.Add(root);

            providers.Clear();
            foreach (var behaviour in FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
                if (behaviour is ITrackerProviderStatus status) providers.Add(status);
            // 機器の状態は左上の表示に出すので、モニタは一覧を開いたときだけ描く
            if (monitor != null) monitor.StatusShownElsewhere = true;

            BuildBanner();
            BuildPanel();
            Visible = visible;
            built = true;
            Refresh();
        }

        // 左上の表示：条件と段階・残り時間（大きく）、進み具合の線、追加肢の設定、記録の状態、機器の異常
        void BuildBanner()
        {
            banner = Box("el-banner", root);
            bannerMeta = BannerLabel("el-banner__meta", banner);
            bannerHeadline = Box("el-banner__headline", banner);
            bannerPhase = BannerLabel("el-banner__phase", bannerHeadline);
            bannerTimer = BannerLabel("el-banner__timer", bannerHeadline);
            bannerProgress = Box("el-banner__progress", banner);
            bannerProgressFill = Box("el-banner__progress-fill", bannerProgress);
            bannerNext = BannerLabel("el-banner__next", banner);
            bannerLimbs.Clear();
            for (int i = 0; i < 2; i++)
            {
                var row = Box("el-banner__limb", banner);
                var text = BannerLabel("el-banner__limb-text", row);
                var pill = BannerLabel("el-pill", row);
                pill.AddToClassList("el-pill--danger");
                pill.text = "追跡切れ";
                bannerLimbs.Add((row, text, pill));
            }
            bannerSub = BannerLabel("el-banner__status", banner);
            bannerDevices = Box("el-banner__devices", banner);
            bannerDeviceLines.Clear();
        }

        static VisualElement Box(string className, VisualElement parent)
        {
            var element = new VisualElement { pickingMode = PickingMode.Ignore };
            element.AddToClassList(className);
            parent.Add(element);
            return element;
        }

        static Label BannerLabel(string className, VisualElement parent)
        {
            var label = new Label { pickingMode = PickingMode.Ignore };
            label.AddToClassList(className);
            parent.Add(label);
            return label;
        }

        void BuildPanel()
        {
            // 組み立て直すときは、前の要素の借り出しと開閉の状態を忘れる
            borrowed.Clear();
            shownExperiment = null;
            panel = new VisualElement();
            panel.AddToClassList("el-panel");
            var header = new VisualElement();
            header.AddToClassList("el-panel__header");
            var title = new Label("実験者パネル");
            title.AddToClassList("el-panel__title");
            header.Add(title);
            if (runner != null)
            {
                // デモ／実験の切り替え
                var modes = Segmented(header);
                modes.AddToClassList("el-segmented--mode");
                demoModeButton = Btn(modes, "デモ", () => runner.SetMode(WorkshopMode.Demo));
                experimentModeButton = Btn(modes, "実験", () => runner.SetMode(WorkshopMode.Experiment));
            }
            var hide = new Label("H で隠す");
            hide.AddToClassList("el-panel__hint");
            header.Add(hide);
            panel.Add(header);
            if (runner != null && session != null) BuildFlowCard(panel);
            var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            scroll.style.flexGrow = 1;
            panel.Add(scroll);
            root.Add(panel);

            if (session == null)
            {
                scroll.Add(Text("追加肢の設定が見つかりません（シーンに LimbSession がありません）", "el-warn"));
                return;
            }

            lockables.Clear();
            foldouts.Clear();
            if (runner != null)
            {
                adjustHint = Text("ここから下は調整・確認用です（実験は上の「次にやること」で進めます。ふだんは開かなくてかまいません）", "el-muted", scroll);
                adjustHint.AddToClassList("el-adjust-hint");
            }
            BuildParticipantSection(scroll);
            BuildDemoSection(scroll);
            BuildSequenceSection(scroll);
            BuildRangeSection(scroll);
            BuildReachSection(scroll);
            BuildLimbSection(scroll);
            BuildRecordSection(scroll);
            BuildDisplaySection(scroll);
            BuildNoticeSection(scroll);
            BuildDetailSection(scroll);
            BuildReplaySection(scroll);
            BuildPracticeSection(scroll);
            BuildHotkeySection(scroll);
        }

        void BuildParticipantSection(VisualElement parent)
        {
            var section = Section(parent, "参加者", true);
            if (runner != null)
            {
                idRow = Row(section);
                Text("参加者ID", "el-field-label", idRow);
                participantField = Field(idRow, 90);
                Text("順序", "el-field-label", idRow);
                rowField = Field(idRow, 60);
                rowField.textEdition.placeholder = "自動";
                createPlanButton = Btn(idRow, "提示順を作成", CreatePlan);
                participantMessage = Text("", "el-caution", section);
                planLabel = Text("", "el-muted", section);
                designLabel = Text("", "el-muted", section);
            }

            bodyRow = Row(section);
            Text("身長", "el-field-label", bodyRow);
            heightField = Field(bodyRow, 52);
            Text("cm", "el-unit", bodyRow);
            Text("肩幅", "el-field-label", bodyRow);
            shoulderField = Field(bodyRow, 52);
            Text("cm", "el-unit", bodyRow);
            // 手の長さ（手首のしわから中指の先まで。本来の手と追加肢の手の両方。2026-11-13）
            handRow = Row(section);
            Text("手の長さ", "el-field-label", handRow);
            handLengthField = Field(handRow, 52);
            Text("cm", "el-unit", handRow);
            bodyApplyButton = Btn(handRow, "反映", ApplyBodyDimensions);
            Btn(handRow, "初期値", () =>
            {
                session.ResetBodyDimensions();
                FillBodyFields();
            });
            bodyHint = Text("手の長さは手首のしわから中指の先まで（本来の手と追加肢の手に使う）", "el-muted", section);
            bodyMessage = Text("", "el-muted", section);
            FillBodyFields();
        }

        void CreatePlan()
        {
            int? row = null;
            string text = rowField.value != null ? rowField.value.Trim() : "";
            if (text.Length > 0)
            {
                if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) || number < 1)
                {
                    ShowText(participantMessage, "順序は 1 以上の数字を入れてください（空欄なら参加者IDから自動で決まります）");
                    return;
                }
                row = number - 1;
            }
            ShowText(participantMessage, "");
            runner.CreatePlan(participantField.value, row);
        }

        // デモ：今の設定のまま練習する。生やす位置 × 入力部位 × 型の全組み合わせを一覧から選び、実験で使う型（部位ごとに1つ）も選ぶ
        void BuildDemoSection(VisualElement parent)
        {
            if (runner == null) return;
            demoSection = Section(parent, "デモ", true);
            demoPhaseLabel = Text("", "el-phase", demoSection);
            var row = Row(demoSection);
            Btn(row, Key("Re-center", "Space・A"), () => session.RequestRecenter(), true);
            demoStartButton = Btn(row, Key("課題を開始", "Enter"), () => runner.StartPractice(), true);
            demoAbortButton = Btn(row, Key("中止", "Esc"), () => runner.Abort(), true);
            demoAbortButton.AddToClassList("el-button--danger");
            demoMessage = Text("", "el-caution", demoSection);

            // トラッカーの確認：出している追加肢の入力の部位を順に動かしてもらい、動いたトラッカーを割り当てる（左のトラッカーがなければ「左はなし」）
            layoutWarningLabel = Text("", "el-warn", demoSection);
            leftLimbNoteLabel = Text("", "el-caution", demoSection);
            trackerCheckLabel = Text("", "el-caution", demoSection);
            trackerCheckList = Text("", null, demoSection);
            var checkRow = Row(demoSection);
            trackerCheckButton = Btn(checkRow, "トラッカーの確認", () => runner.StartTrackerCheck(), true);
            trackerCheckSkipLeftButton = Btn(checkRow, "左はなし（右だけで行う）", () => runner.SkipLeftTrackers(), true);
            trackerCheckCancelButton = Btn(checkRow, "確認をやめる", () => runner.CancelTrackerCheck(), true);

            SubHeader(demoSection, "組み合わせ", "押すとその組み合わせになります");
            comboButtons.Clear();
            designChips.Clear();
            var mount = session.Primary?.Mount;
            if (mount == null)
            {
                Text("生やす位置が設定されていません", "el-muted", demoSection);
                return;
            }
            var points = mount.Registry.Points;
            var head = new VisualElement();
            head.AddToClassList("el-combo-row");
            head.AddToClassList("el-combo-row--head");
            demoSection.Add(head);
            Text("入力の部位・型", "el-combo-label", head);
            foreach (var point in points)
                if (point != null) Text(point.displayName, "el-combo-head", head);
            Text("実験", "el-combo-head", head).AddToClassList("el-combo-chipcol");
            foreach (var site in session.InputSites)
            {
                bool first = true;
                foreach (var preset in MappingPresets.ForSite(session.MappingPresetList, site))
                {
                    var comboRow = new VisualElement();
                    comboRow.AddToClassList("el-combo-row");
                    if (first) comboRow.AddToClassList("el-combo-row--site");
                    demoSection.Add(comboRow);
                    var label = new VisualElement();
                    label.AddToClassList("el-combo-label");
                    comboRow.Add(label);
                    Text(first ? BodySiteNames.Kind(site) : "", "el-combo-site", label);
                    Text(MappingPresets.ShortName(preset), "el-combo-type", label);
                    for (int i = 0; i < points.Count; i++)
                    {
                        var point = points[i];
                        if (point == null) continue;
                        int pointIndex = i;
                        var targetSite = site;
                        var targetPreset = preset;
                        var cell = Btn(comboRow, "", () => ApplyCombo(pointIndex, targetSite, targetPreset));
                        cell.AddToClassList("el-combo-cell");
                        comboButtons.Add((cell, pointIndex, point.id, site, preset));
                    }
                    var designSite = site;
                    var designPreset = preset;
                    var chip = Btn(comboRow, "実験", () => runner.SetExperimentMapping(designSite, designPreset));
                    chip.AddToClassList("el-button--chip");
                    designChips.Add((chip, site, preset));
                    first = false;
                }
            }
            Text("2本のときは、右の追加肢を右の部位、左の追加肢を左の同じ部位で動かします（左は右の鏡写し）。「実験」の印は、実験モードでその入力部位に使う型です（部位ごとに1つ。押して選びます）", "el-muted", demoSection);
        }

        // 一覧の組み合わせにする：生やす位置（左右とも）、右の追加肢の入力の部位と型（ゲインは型の初期値）。2本のときは左を右の鏡写しにする
        void ApplyCombo(int pointIndex, BodySite site, MappingPreset preset)
        {
            session.SelectSide(LimbSide.Right);
            session.SelectAttachPoint(pointIndex);
            session.SelectInputSite(site);
            session.SelectMappingPreset(preset);
            if (session.TwoLimbs) session.MirrorLeftFromRight();
        }

        // 次にやること（実験モード、2026-12-09）：実験の流れのどこにいるか（準備 → ブロックごとに可動域・条件・休憩 → 終了）を小さな札で示し、
        // 今やることを1文と、押すボタン1つ（キーを添える）で出す。その段階で使う入力欄（参加者ID・体の寸法・口頭評価）もここに出す。
        // パネルの見出しの下に固定し、下の欄（調整・確認）をスクロールしても動かない
        void BuildFlowCard(VisualElement parent)
        {
            flowCard = new VisualElement();
            flowCard.AddToClassList("el-flow");
            parent.Add(flowCard);
            var top = new VisualElement();
            top.AddToClassList("el-flow__top");
            flowCard.Add(top);
            Text("次にやること", "el-flow__title", top);
            flowMeta = Text("", "el-flow__meta", top);
            flowProgress = new VisualElement();
            flowProgress.AddToClassList("el-flow__progress");
            flowCard.Add(flowProgress);
            chipsBuilt = false;

            flowCondition = Text("", "el-flow__condition", flowCard);
            flowHeadline = Text("", "el-flow__headline", flowCard);
            flowDetail = Text("", "el-flow__detail", flowCard);
            flowLive = Text("", "el-flow__live", flowCard);
            flowWarning = Text("", "el-warn", flowCard);
            flowInputs = new VisualElement();
            flowInputs.AddToClassList("el-flow__inputs");
            flowCard.Add(flowInputs);
            BuildRating(flowInputs);
            flowMessage = Text("", "el-caution", flowCard);
            flowPrimary = Btn(flowCard, "", () => flowPrimaryAction?.Invoke());
            flowPrimary.AddToClassList(PrimaryClass);
            flowPrimary.AddToClassList("el-flow__primary");
            flowSecondary = Row(flowCard);
            flowSecondary.AddToClassList("el-flow__secondary");
            flowRecenterButton = Btn(flowSecondary, Key("今の姿勢で始める", "Space"), () => session.RequestRecenter());
            flowPracticeButton = Btn(flowSecondary, "練習する", () => runner.StartPractice());
            flowRedoButton = Btn(flowSecondary, Key("この条件をやり直す", "R"), () => runner.Redo());
            flowRatingEditButton = Btn(flowSecondary, "評価を直す", () => ratingEditOpen = !ratingEditOpen);
            flowRangeBackButton = Btn(flowSecondary, "1つ戻る", () => runner.BackRangePose());
            flowRangeAgainButton = Btn(flowSecondary, "可動域を測り直す", () => runner.StartRangeCalibration());
            flowCheckAgainButton = Btn(flowSecondary, "トラッカーの確認をやり直す", () => runner.StartTrackerCheck());
            flowPrevButton = Btn(flowSecondary, Key("前の条件へ", "Backspace"), () => runner.Previous());
            flowCheckCancelButton = Btn(flowSecondary, "確認をやめる", () => runner.CancelTrackerCheck());
            flowRangeCancelButton = Btn(flowSecondary, Key("やめる", "Esc"), () => runner.CancelRangeCalibration());
            flowAbortButton = Btn(flowSecondary, Key("中止", "Esc"), () => runner.Abort());
            flowAbortButton.AddToClassList("el-button--danger");
        }

        // 口頭評価（3項目 × 1〜7）。次にやることの欄の中に置き、評価の入力中と、評価を直せる間だけ出す
        void BuildRating(VisualElement parent)
        {
            ratingBox = new VisualElement();
            ratingBox.AddToClassList("el-flow__rating");
            parent.Add(ratingBox);
            for (int item = 0; item < ratingLabels.Length; item++)
            {
                var ratingRow = new VisualElement();
                ratingRow.AddToClassList("el-rating-row");
                ratingBox.Add(ratingRow);
                ratingLabels[item] = Text(ConditionRating.ItemNames[item], "el-rating-label", ratingRow);
                var scale = Segmented(ratingRow);
                scale.AddToClassList("el-segmented--compact");
                for (int value = ConditionRating.Min; value <= ConditionRating.Max; value++)
                {
                    int index = item, score = value;
                    ratingButtons[item, value - 1] = Btn(scale, value.ToString(CultureInfo.InvariantCulture), () => runner.SetRating(index, score));
                }
            }
        }

        // 提示順の一覧（実験モード）。押すとその条件を読み込む（やり直すとき・飛ばした条件に戻るとき）
        void BuildSequenceSection(VisualElement parent)
        {
            if (runner == null) return;
            sequenceSection = Section(parent, "提示順の一覧", false);
            Text("押すとその条件を読み込みます（ふだんは「次にやること」で順に進めます）", "el-muted", sequenceSection);
            sequenceList = new VisualElement();
            sequenceSection.Add(sequenceList);
        }

        // 流れの札：準備（参加者ID・体の寸法・トラッカー）と、ブロックごと（付け替え・可動域・条件の番号・休憩）
        void BuildFlowChips(ConditionPlan plan)
        {
            chipsPlan = plan;
            chipsBuilt = true;
            flowProgress.Clear();
            flowChips.Clear();
            var prep = ChipRow("準備");
            AddChip(prep, "参加者ID", FlowChip.Plan, 0);
            AddChip(prep, "体の寸法", FlowChip.Body, 0);
            AddChip(prep, "トラッカー", FlowChip.Trackers, 0);
            if (plan == null) return;
            for (int block = 0; block < plan.BlockCount; block++)
            {
                var site = BodySites.OnSide(runner.BlockSite(block), left: false);
                var row = ChipRow($"ブロック{block + 1}　{BodySiteNames.Kind(site)}");
                if (block > 0 && runner.TrackerGroupOf(block) != runner.TrackerGroupOf(block - 1)) AddChip(row, "付け替え", FlowChip.Trackers, block);
                if (session.UseRangeCalibration && RangeRecipes.Has(site)) AddChip(row, "可動域", FlowChip.Range, block);
                for (int i = 0; i < plan.Count; i++)
                    if (plan.conditions[i].block == block) AddChip(row, (i + 1).ToString(CultureInfo.InvariantCulture), FlowChip.Condition, i);
                if (block < plan.BlockCount - 1) AddChip(row, "休憩", FlowChip.Break, block);
            }
        }

        VisualElement ChipRow(string label)
        {
            var row = new VisualElement();
            row.AddToClassList("el-flow__chips");
            flowProgress.Add(row);
            var name = new Label(label);
            name.AddToClassList("el-flow__chips-label");
            row.Add(name);
            return row;
        }

        void AddChip(VisualElement row, string text, FlowChip kind, int index)
        {
            var chip = new Label(text);
            chip.AddToClassList("el-chip");
            row.Add(chip);
            flowChips.Add((chip, kind, index, text));
        }

        // 可動域のキャリブレーション：ブロックの始めに、トラッカーの確認の後で測る（このシーンで可動域を使うときだけ出す）
        void BuildRangeSection(VisualElement parent)
        {
            if (runner == null || !session.UseRangeCalibration) return;
            rangeSection = Section(parent, "可動域のキャリブレーション", true);
            rangeStatusLabel = Text("", null, rangeSection);
            rangeInstructionLabel = Text("", "el-caution", rangeSection);
            rangeLiveLabel = Text("", "el-muted", rangeSection);
            // 実験モードでは「次にやること」の欄で測る（このボタンの行と案内はデモモードだけ）
            var row = rangeButtonRow = Row(rangeSection);
            rangeStartButton = Btn(row, "可動域を測る", () => runner.StartRangeCalibration(), true);
            rangeCaptureButton = Btn(row, Key("記録", "B・トリガー"), () => runner.CaptureRangePose(), true);
            rangeBackButton = Btn(row, "1つ戻る", () => runner.BackRangePose(), true);
            rangeCancelButton = Btn(row, Key("やめる", "Esc"), () => runner.CancelRangeCalibration(), true);
            rangeAxesLabel = Text("", null, rangeSection);
            rangeGainsLabel = Text("", null, rangeSection);
            var help = Section(rangeSection, "ゲインの決め方と測り方", false);
            help.AddToClassList("el-section--sub");
            Text($"どの軸も、可動域の真ん中の {session.ReachFraction * 100f:F0}% にターゲットの範囲を合わせ、両端に {RangeGains.EndSlack(session.ReachFraction) * 100f:F0}% ずつ余裕を残すよう、軸と向きごとにゲインを決めます（端の姿勢まで動かしきらなくても一番外のターゲットに届く）。" +
                 "楽な姿勢が可動域の端になる軸（足首・膝の左右・上下・前後。左右は正面が左の端、脚を横へ45°開いた姿勢が右の端）は、楽な姿勢の側の余裕の分だけ、" +
                 "休めの手先をターゲットの範囲の外に置きます（足を床へ下ろしきらなくても下に届く）。" +
                 "実験モードでは左右を別々に測り（楽な姿勢の後、右の姿勢をすべて、続けて左の姿勢をすべて）、左の追加肢は左で測った値を使います（デモモードで左を測っていなければ、右で測った値を左右反転して使います）。" +
                 "2本のときは、ターゲットを左右で受け持ちます（右は正中より右と真ん中の列、左はその逆。真ん中の列から反対側へ少し先まで届く）。" +
                 "膝の前後は、並進の型なら膝を前へ出し、曲げ伸ばし（膝と足首の2点）・すねを振る型なら膝を伸ばして測ります（型を変えたら測り直し）。" +
                 "足首のトラッカーがあれば、測るたびにすねの振り（膝を曲げて座る → 膝を伸ばす）で体の前の向きも測り直します（可動域は体の前の向きで測るため）。" +
                 "足首・膝は楽な姿勢と膝を伸ばす姿勢で兼ね（膝の曲げ伸ばしは1回）、肩は始めに別に測ります",
                "el-muted", help);
        }

        void BuildReachSection(VisualElement parent)
        {
            if (reach == null) return;
            reachSection = Section(parent, "リーチング課題", true);
            reachRingLabel = Text("", null, reachSection);
            reachReachableLabel = Text("", null, reachSection);
            reachLiveLabel = Text("", null, reachSection);
            reachMessageLabel = Text("", "el-muted", reachSection);
            var row = Row(reachSection);
            reachPlaceButton = Btn(row, "今の姿勢で円を置き直す", () => reach.Place());
            reachProbesToggle = AddToggle(reachSection, "当たる範囲を表示（追加肢と本来の手の指先の球。参加者にも見える）", value => Act(() =>
            {
                reach.ShowProbes = value;
                session.Report(SessionEventTypes.ReachProbes, "session", "show", value ? "0" : "1", value ? "1" : "0",
                    value ? "当たる範囲を表示しました" : "当たる範囲を隠しました");
            }));
            reachIdleToggle = AddToggle(reachSection, "課題中以外もターゲットを表示", value => reach.ShowIdleTargets = value);
            if (practice != null) practiceVisibleToggle = AddToggle(reachSection, "動作確認用のボタンと立方体を表示", value => practice.Visible = value);
        }

        void BuildLimbSection(VisualElement parent)
        {
            limbSection = Section(parent, "追加肢", true);
            limbLockNote = Text("実験モードでは、条件で決まる設定（生やす位置・入力の部位・型・反転・ゲイン・2本目）は変えられません。変えるときはデモモードへ", "el-muted", limbSection);

            sideRow = Row(limbSection);
            var sides = Segmented(sideRow);
            rightButton = Btn(sides, Key("右", "→"), () => session.SelectSide(LimbSide.Right), true);
            leftButton = Btn(sides, Key("左", "←"), () => session.SelectSide(LimbSide.Left), true);
            twoLimbsButton = Btn(sideRow, "", () => session.SetTwoLimbs(!session.TwoLimbs));
            lockables.Add(twoLimbsButton);
            if (!session.HasLeftLimb) Show(sideRow, false);

            var attachHeader = SubHeader(limbSection, "生やす位置", null);
            attachState = Text("", "el-muted", attachHeader);
            var attachRow = Segmented(limbSection);
            attachButtons.Clear();
            var mount = session.Primary?.Mount;
            if (mount != null)
            {
                var points = mount.Registry.Points;
                for (int i = 0; i < points.Count; i++)
                {
                    var point = points[i];
                    if (point == null) continue;
                    int index = i;
                    var button = Btn(attachRow, Key(point.displayName, $"F{i + 1}"), () => session.SelectAttachPoint(index), true);
                    attachButtons.Add((button, point));
                    lockables.Add(button);
                }
            }
            else
            {
                attachState.text = "固定";
            }

            var siteHeader = SubHeader(limbSection, "入力の部位", "Ctrl+1〜4");
            if (monitor != null)
            {
                trackerListButton = Btn(siteHeader, "", () => monitor.ListOpen = !monitor.ListOpen);
                trackerListButton.AddToClassList("el-button--link");
            }
            var siteRow = Segmented(limbSection);
            siteButtons.Clear();
            foreach (var site in session.InputSites)
            {
                var target = site;
                var button = Btn(siteRow, BodySiteNames.Japanese(site), () => session.SelectInputSite(target), true);
                siteButtons.Add((button, site));
                lockables.Add(button);
            }
            channelStatus = Text("", "el-warn", limbSection);
            assignHint = Text("", "el-muted", limbSection);
            assignButton = Btn(limbSection, "", () => session.AssignRecentlyMovedTracker());
            assignButton.AddToClassList("el-button--block");
            assignMessage = Text("", "el-muted", limbSection);

            SubHeader(limbSection, "マッピングの型", "P で切り替え");
            presetRow = Segmented(limbSection);
            axesLabel = Text("", "el-muted", limbSection);

            var adjust = Row(limbSection);
            Text("反転", "el-field-label", adjust);
            for (int axis = 0; axis < 3; axis++)
            {
                int index = axis;
                var toggle = new Toggle { text = HandAxisNames[axis], focusable = false };
                toggle.AddToClassList("el-toggle");
                toggle.RegisterValueChangedCallback(evt =>
                {
                    var channel = session.Selected;
                    if (channel != null && channel.Config.axisMapping.IsInverted(index) != evt.newValue) Act(() => session.ToggleInverted(index));
                });
                adjust.Add(toggle);
                invertToggles[axis] = toggle;
            }
            var gain = Row(limbSection);
            gainLabel = Text("", "el-field-label", gain);
            gainLabel.style.minWidth = 76;
            lockables.Add(Btn(gain, Key("−0.5", "↓"), () => ChangeGain(-0.5f)));
            lockables.Add(Btn(gain, Key("＋0.5", "↑"), () => ChangeGain(0.5f)));

            var forward = Row(limbSection);
            forward.AddToClassList("el-row--nowrap");
            forwardLabel = Text("", null, forward);
            forwardLabel.style.flexGrow = 1;
            forwardLabel.style.flexShrink = 1;
            Btn(forward, Key("前の向きを記録", "F"), () => session.RequestRecordForward());
            autoForwardToggle = AddToggle(limbSection, "Re-center のときに左右のトラッカーから前の向きを求める（すねの振りで測っていなければ）",
                value => Act(() => session.AutoForwardFromSides = value));
            forwardMessage = Text("", "el-muted", limbSection);
            limbLayoutWarning = Text("", "el-warn", limbSection);
        }

        void BuildRecordSection(VisualElement parent)
        {
            var section = Section(parent, "記録", true);
            if (recorder == null)
            {
                Text("記録の機能がありません（シーンに ExperimentRecorder がありません）", "el-warn", section);
                return;
            }
            recordStatus = Text("", null, section);
            recordFolder = Text("", "el-muted", section);
            var row = Row(section);
            recordButton = Btn(row, "", () =>
            {
                if (recorder.IsRecording) recorder.StopRecording(ChangeOrigins.Panel);
                else recorder.StartRecording(ChangeOrigins.Panel);
            }, true);
            Btn(row, Key("マーカー", "K"), () => recorder.InsertMarker(ChangeOrigins.Panel), true);
            Btn(row, Key("設定を保存", "Ctrl+S"), () => recorder.SaveCurrentConfig(ChangeOrigins.Panel), true);
            recordMessage = Text("", "el-muted", section);
        }

        void BuildDisplaySection(VisualElement parent)
        {
            var section = Section(parent, "表示", false);
            if (spectator != null)
            {
                var view = Row(section);
                viewLabel = Text("", null, view);
                viewLabel.style.flexGrow = 1;
                Btn(view, Key("視点を切り替え", "V"), () => spectator.NextView());
            }
            if (mirror != null)
            {
                mirrorToggle = AddToggle(section, "鏡を表示（M）", value =>
                {
                    if (mirror.Visible != value) Act(() => HotkeyMap.ToggleMirror(mirror, session));
                });
            }
            if (overlay != null) overlayToggle = AddToggle(section, "モニタに補助表示（基準点・可動範囲など）", value => overlay.Show = value);
            if (spectator != null)
            {
                overlayHmdToggle = AddToggle(section, "補助表示を参加者（HMD）にも見せる", value =>
                {
                    if (spectator.OverlayInHmd != value) Act(() => spectator.OverlayInHmd = value);
                });
            }
            markerToggle = AddToggle(section, "手首の目標位置を表示（モニタのみ）", value => session.ShowTargetMarker = value);
        }

        void BuildNoticeSection(VisualElement parent)
        {
            if (notice == null) return;
            var section = Section(parent, "HMD へのメッセージ", false);
            var custom = Row(section);
            noticeField = new TextField { value = "" };
            noticeField.AddToClassList("el-field");
            noticeField.style.flexGrow = 1;
            custom.Add(noticeField);
            Btn(custom, "表示", () =>
            {
                if (!string.IsNullOrWhiteSpace(noticeField.value)) notice.Show(noticeField.value.Trim());
            });
            var presets = Row(section);
            Btn(presets, "「条件が変わります」", () => notice.Show("条件が変わります"));
            Btn(presets, "カウントダウン", () => notice.Countdown());
            Btn(presets, "消去", () => notice.Clear());
            noticeLabel = Text("", "el-muted", section);
        }

        void BuildDetailSection(VisualElement parent)
        {
            detailSection = Section(parent, "入力の詳細", false);
            inputLabel = Text("", null, detailSection);
            var reference = Row(detailSection);
            referenceLabel = Text("", null, reference);
            referenceLabel.style.flexGrow = 1;
            referenceButton = Btn(reference, "基準を切り替え", () => session.CycleReference());
            lockables.Add(referenceButton);
            uLabel = Text("", null, detailSection);

            var header = new VisualElement();
            header.AddToClassList("el-table-row");
            AddCell(header, "入力の値", "el-col-name");
            AddCell(header, "現在", "el-col-num");
            AddCell(header, "最小", "el-col-num");
            AddCell(header, "最大", "el-col-num");
            AddCell(header, "", "el-col-unit");
            AddCell(header, "手先", null);
            detailSection.Add(header);
            for (int i = 0; i < InputChannelInfo.All.Length; i++)
            {
                var row = new VisualElement();
                row.AddToClassList("el-table-row");
                channelCells[i, 0] = AddCell(row, InputChannelInfo.Describe(InputChannelInfo.All[i]), "el-col-name");
                channelCells[i, 1] = AddCell(row, "", "el-col-num");
                channelCells[i, 2] = AddCell(row, "", "el-col-num");
                channelCells[i, 3] = AddCell(row, "", "el-col-num");
                AddCell(row, InputChannelInfo.All[i].IsRotation() ? "°" : "cm", "el-col-unit");
                channelCells[i, 4] = AddCell(row, "", null);
                detailSection.Add(row);
            }
            Text("値は Re-center した時点からの変化", "el-muted", detailSection);
            instructionLabel = Text("", "el-muted", detailSection);
            leverLabel = Text("", "el-muted", detailSection);
            Btn(detailSection, "最小・最大をリセット", () => session.Selected?.ResetChannelRange()).AddToClassList("el-button--block");
            SubHeader(detailSection, "把持", "追加肢はトリガー、本来の手はグリップ（G は予備）");
            graspLabel = Text("", null, detailSection);
        }

        void BuildReplaySection(VisualElement parent)
        {
            if (replayer == null) return;
            replaySection = Section(parent, "ログの再生", false);
            replayFolderLabel = Text("", null, replaySection);
            var folderRow = Row(replaySection);
            Btn(folderRow, "新しい記録へ", () => replayer.SelectFolder(-1));
            Btn(folderRow, "古い記録へ", () => replayer.SelectFolder(1));
            Btn(folderRow, "一覧を更新", () => replayer.RefreshFolders());
            Btn(folderRow, "読み込み", () => replayer.BeginLoad(), true);
            replayStatusLabel = Text("", null, replaySection);
            var playRow = Row(replaySection);
            replayPlayButton = Btn(playRow, "再生", () => replayer.TogglePlay(), true);
            Btn(playRow, "−10秒", () => replayer.Skip(-10));
            Btn(playRow, "＋10秒", () => replayer.Skip(10));
            Btn(playRow, "終了（実機に戻す）", () => replayer.Stop());
            var speedRow = Row(replaySection);
            Text("速さ", "el-field-label", speedRow);
            var speeds = Segmented(speedRow);
            replaySpeedButtons.Clear();
            foreach (float value in new[] { 0.5f, 1f, 2f, 4f })
            {
                float speed = value;
                replaySpeedButtons.Add((Btn(speeds, $"×{value.ToString("0.#", CultureInfo.InvariantCulture)}", () => replayer.Speed = speed), speed));
            }
            replayErrorLabel = Text("", "el-muted", replaySection);
            Text("再生中は、記録したトラッカーの動き・設定・Re-center で追加肢を動かします。終了すると実機に戻ります（設定は再生の最後のまま）", "el-muted", replaySection);
        }

        void BuildPracticeSection(VisualElement parent)
        {
            if (practice == null) return;
            var section = Section(parent, "動作確認用のボタン", false);
            practiceLabel = Text("", null, section);
            var row = Row(section);
            Btn(row, "Re-center して並べ直す", () => session.RequestRecenter());
            Btn(row, "立方体を元の位置へ", () => practice.ResetCubes());
            Btn(row, "回数をリセット", () => practice.ResetCounts());
        }

        void BuildHotkeySection(VisualElement parent)
        {
            var section = Section(parent, "ホットキー", false);
            hotkeyList = new VisualElement();
            section.Add(hotkeyList);
            Text("実験モードでは、生やす位置・入力の部位・型・ゲイン・2本目のキーは効きません。デモモードの Enter は練習の開始です", "el-muted", section);
            Text("Unity エディタで使うときは、Game ビューの「Unity Shortcuts」をオフにしてください", "el-muted", section);
            FillHotkeys();
        }

        void FillHotkeys()
        {
            if (hotkeyList == null) return;
            hotkeyList.Clear();
            if (hotkeys == null)
            {
                hotkeyList.Add(Text("ホットキーが設定されていません", "el-warn"));
                return;
            }
            foreach (var entry in hotkeys.Entries())
            {
                var row = new VisualElement();
                row.AddToClassList("el-hotkey-row");
                Text(entry.action == "Rating" ? "1〜7" : ShortKeys(entry.keys), "el-hotkey-key", row);
                var description = Text(entry.description, null, row);
                description.style.flexShrink = 1;
                hotkeyList.Add(row);
            }
        }

        // 「Enter | Num Enter」のような表記を短くする（テンキーは省く）
        static string ShortKeys(string keys)
        {
            var parts = new List<string>();
            foreach (var raw in (keys ?? "").Split('|'))
            {
                string key = raw.Trim();
                if (key.Length == 0 || key.StartsWith("Num ", StringComparison.Ordinal)) continue;
                key = key.Replace("Control+", "Ctrl+").Replace("Page Down", "PgDn").Replace("Page Up", "PgUp")
                    .Replace("Escape", "Esc").Replace("Right Arrow", "→").Replace("Left Arrow", "←").Replace("Up Arrow", "↑").Replace("Down Arrow", "↓");
                if (key == "Right") key = "→";
                else if (key == "Left") key = "←";
                else if (key == "Up") key = "↑";
                else if (key == "Down") key = "↓";
                parts.Add(key);
            }
            return string.Join(" / ", parts);
        }

        void FillBodyFields()
        {
            var body = session.Body;
            if (body == null || !body.IsReady || heightField == null) return;
            heightField.SetValueWithoutNotify((body.Calibration.Height * 100f).ToString("F0", CultureInfo.InvariantCulture));
            shoulderField.SetValueWithoutNotify((body.Calibration.ShoulderWidth * 100f).ToString("F0", CultureInfo.InvariantCulture));
            handLengthField.SetValueWithoutNotify((body.Calibration.HandLength * 100f).ToString("0.#", CultureInfo.InvariantCulture));
        }

        void ApplyBodyDimensions()
        {
            if (TryParse(heightField.value, out float height) && TryParse(shoulderField.value, out float shoulder) && TryParse(handLengthField.value, out float hand))
            {
                session.ApplyBodyDimensions(height, shoulder, hand);
                var plan = runner != null ? runner.Plan : null;
                bodyConfirmedFor = plan != null ? plan.participantId : participantField != null && participantField.value != null ? participantField.value.Trim() : "";
            }
            else
                bodyMessage.text = "数字を入れてください";
        }

        void ChangeGain(float delta)
        {
            var channel = session.Selected;
            if (channel != null) session.SetPositionGain(channel.Config.positionGain + delta);
        }

        static bool TryParse(string text, out float value) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || float.TryParse(text, out value);

        // ---- 部品 ----

        /// <summary>ボタンの文字にキーを小さく添える。</summary>
        static string Key(string text, string key) => $"{text}  <size=11><alpha=#80>{key}";

        // 欄の中の小見出し。右に操作キーなどを小さく添える。返す行の右に小さなボタンを足せる
        static VisualElement SubHeader(VisualElement parent, string title, string hint)
        {
            var header = new VisualElement();
            header.AddToClassList("el-subheader");
            parent.Add(header);
            Text(title, "el-subheading", header);
            if (!string.IsNullOrEmpty(hint)) Text(hint, "el-muted", header);
            var spacer = new VisualElement();
            spacer.AddToClassList("el-spacer");
            header.Add(spacer);
            return header;
        }

        // つながった切り替えボタンの入れ物（選んでいるものを el-button--selected で示す）
        static VisualElement Segmented(VisualElement parent)
        {
            var group = new VisualElement();
            group.AddToClassList("el-segmented");
            parent.Add(group);
            return group;
        }

        // パネルからの操作：出どころを panel にして呼び、すぐに表示を更新する。
        // 文字の欄のフォーカスを外す（入力の後にホットキーが効くように）
        void Act(Action action)
        {
            if (session != null)
            {
                using (session.WithOrigin(ChangeOrigins.Panel)) action();
            }
            else
            {
                action();
            }
            root?.panel?.focusController?.focusedElement?.Blur();
            Refresh();
        }

        Foldout Section(VisualElement parent, string title, bool open)
        {
            var foldout = new Foldout { text = title, value = open };
            foldout.AddToClassList("el-section");
            foldouts.Add((foldout, open));
            // 見出しにフォーカスが残ると、Enter（課題の開始）で欄が開閉してしまう
            var header = foldout.Q<Toggle>();
            if (header != null) header.focusable = false;
            parent.Add(foldout);
            return foldout;
        }

        Toggle AddToggle(VisualElement parent, string text, Action<bool> onChange)
        {
            var toggle = new Toggle { text = text, focusable = false };
            toggle.AddToClassList("el-toggle");
            toggle.RegisterValueChangedCallback(evt => onChange(evt.newValue));
            parent.Add(toggle);
            return toggle;
        }

        static VisualElement Row(VisualElement parent)
        {
            var row = new VisualElement();
            row.AddToClassList("el-row");
            parent.Add(row);
            return row;
        }

        static Label Text(string text, string className = null, VisualElement parent = null)
        {
            var label = new Label(text);
            label.AddToClassList("el-text");
            if (className != null) label.AddToClassList(className);
            parent?.Add(label);
            return label;
        }

        static Label AddCell(VisualElement row, string text, string className)
        {
            var label = new Label(text);
            if (className != null) label.AddToClassList(className);
            row.Add(label);
            return label;
        }

        Button Btn(VisualElement parent, string text, Action onClick, bool grow = false)
        {
            // ボタンにフォーカスが残ると、Enter（課題の開始）でそのボタンも押されてしまうので、フォーカスを受けない
            var button = new Button(() => Act(onClick)) { text = text, focusable = false };
            button.AddToClassList("el-button");
            if (grow) button.AddToClassList("el-button--grow");
            parent.Add(button);
            return button;
        }

        static TextField Field(VisualElement parent, float width)
        {
            var field = new TextField { isDelayed = false };
            field.AddToClassList("el-field");
            field.style.width = width;
            parent.Add(field);
            return field;
        }

        static void SetText(TextElement element, string text)
        {
            if (element != null && element.text != text) element.text = text;
        }

        static void Show(VisualElement element, bool show)
        {
            if (element != null) element.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
        }

        // 文があれば出し、なければ隠す
        static void ShowText(TextElement element, string text)
        {
            if (element == null) return;
            SetText(element, text ?? "");
            Show(element, !string.IsNullOrEmpty(text));
        }

        static string ShortId(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            int colon = id.IndexOf(':');
            return colon >= 0 ? id.Substring(colon + 1) : id;
        }

        // ---- 表示の更新 ----

        void Refresh()
        {
            if (!built || session == null) return;
            // 次にやること（左上の表示の「次：…」にも使うので、パネルを隠していても求める）
            RefreshFlow();
            RefreshBanner();
            if (!visible) return;
            RefreshMode();
            RefreshParticipant();
            RefreshDemo();
            if (runner != null && runner.IsExperimentMode) RefreshSequenceList();
            RefreshRange();
            RefreshReach();
            var channel = session.Selected;
            if (channel != null)
            {
                RefreshLimb(channel);
                if (detailSection != null && detailSection.value) RefreshDetail(channel);
            }
            RefreshRecord();
            RefreshDisplay();
            RefreshReplay();
            RefreshPractice();
        }

        // トラッカーの確認の進み具合（済んだ部位はトラッカーの ID の末尾）
        static string TrackerCheckListText(TrackerCheck check)
        {
            var parts = new List<string>();
            for (int i = 0; i < check.Sites.Count; i++)
            {
                var site = check.Sites[i];
                string name = BodySiteNames.Japanese(site);
                if (check.TryGetFound(site, out string id)) parts.Add($"{name} 済（{ShortId(id)}）");
                else if (check.IsSkipped(site)) parts.Add($"{name} なし");
                else if (i == check.Index) parts.Add($"{name} ← 今");
                else parts.Add($"{name} まだ");
            }
            return string.Join("　", parts);
        }

        // 「条件の進行」の欄の、今の段階
        string RunnerPhaseText()
        {
            if (runner == null) return "";
            string prefix = runner.IsPractice ? "練習：" : "";
            switch (runner.Phase)
            {
                case TrialPhase.Ready: return "準備中：動かし方を説明 → 開始（参加者が止まると Re-center して始まります）";
                case TrialPhase.Settle:
                    return $"{prefix}参加者が止まるのを待っています（止まって {runner.SettleStillSeconds:F1}/{runner.SettleHoldTime:F1} 秒）。今の姿勢で始めるなら Space";
                case TrialPhase.Lead: return $"{prefix}まもなく前半（{Mathf.CeilToInt((float)runner.SecondsToSegmentStart)} 秒後）";
                case TrialPhase.Segment1: return $"{prefix}前半（追加肢のみ）　残り {Clock(runner.SegmentRemaining)}";
                case TrialPhase.Interlude: return $"{prefix}まもなく後半（{Mathf.CeilToInt((float)runner.SecondsToSegmentStart)} 秒後）";
                case TrialPhase.Segment2: return $"{prefix}後半（本来の手も可）　残り {Clock(runner.SegmentRemaining)}";
                case TrialPhase.Rating:
                    int cursor = runner.Rating.Cursor;
                    return cursor >= 0 ? $"口頭評価：「{ConditionRating.ItemNames[cursor]}」（{cursor + 1}/3）" : "口頭評価";
                case TrialPhase.Done: return "完了。次の条件へ（N）";
                case TrialPhase.Break: return $"休憩中 {Clock(runner.BreakElapsed)}（HMD を外す）。次のブロックへ（N）";
                case TrialPhase.Finished: return "すべての条件が終わりました";
                default: return runner.HasPlan ? "N で最初の条件を読み込みます" : "";
            }
        }

        // 左上の大きな表示の、段階の名前と時間（離れても読めるように短く）。time は残り（課題中）か経過（休憩）、progress は課題の進み具合（0〜1、なければ負）
        void RunnerBannerParts(out string phase, out string time, out float progress)
        {
            time = "";
            progress = -1f;
            float segment = Mathf.Max(1f, runner.Timing.segmentSeconds);
            switch (runner.Phase)
            {
                case TrialPhase.Ready: phase = "準備中"; break;
                case TrialPhase.Settle: phase = "止まるのを待っています"; break;
                case TrialPhase.Lead:
                    phase = "まもなく前半";
                    time = Mathf.CeilToInt((float)runner.SecondsToSegmentStart).ToString(CultureInfo.InvariantCulture);
                    progress = 0f;
                    break;
                case TrialPhase.Segment1:
                case TrialPhase.Segment2:
                    phase = runner.Phase == TrialPhase.Segment1 ? "前半　追加肢のみ" : "後半　両手も可";
                    time = Clock(runner.SegmentRemaining);
                    progress = 1f - Mathf.Clamp01((float)runner.SegmentRemaining / segment);
                    break;
                case TrialPhase.Interlude:
                    phase = "まもなく後半";
                    time = Mathf.CeilToInt((float)runner.SecondsToSegmentStart).ToString(CultureInfo.InvariantCulture);
                    progress = 1f;
                    break;
                case TrialPhase.Rating:
                    int cursor = runner.Rating.Cursor;
                    phase = cursor >= 0 ? $"口頭評価　{cursor + 1}/3" : "口頭評価";
                    break;
                case TrialPhase.Done: phase = "完了"; break;
                case TrialPhase.Break:
                    phase = "休憩";
                    time = Clock(runner.BreakElapsed);
                    break;
                case TrialPhase.Finished: phase = "すべての条件が終了"; break;
                default: phase = runner.HasPlan ? "準備中" : ""; break;
            }
        }

        static string Clock(double seconds)
        {
            int total = Mathf.Max(0, Mathf.CeilToInt((float)seconds));
            return $"{total / 60}:{total % 60:00}";
        }

        void RefreshBanner()
        {
            // モード、条件と段階（デモでは練習の間だけ段階を出す）
            bool demo = runner != null && !runner.IsExperimentMode;
            bool showRunner = runner != null && (runner.IsPractice || (!demo && runner.HasPlan));
            Show(bannerMeta, runner != null);
            Show(bannerHeadline, showRunner);
            Show(bannerProgress, false);
            if (runner != null)
            {
                var spec = runner.Current;
                SetText(bannerMeta, demo ? (runner.IsPractice ? "デモ　練習" : "デモ")
                    : runner.IsPractice ? "練習（条件に数えない）"
                    : spec != null ? $"条件 {spec.order + 1}/{runner.Plan.Count}　ブロック {spec.block + 1}/{runner.Plan.BlockCount}"
                    : runner.HasPlan ? runner.Plan.participantId
                    : "実験　提示順を作成してください");
            }
            if (showRunner)
            {
                RunnerBannerParts(out string phase, out string time, out float progress);
                SetText(bannerPhase, phase);
                SetText(bannerTimer, time);
                Show(bannerTimer, time.Length > 0);
                bool live = runner.IsRunning;
                bool attention = runner.Phase == TrialPhase.Rating || runner.Phase == TrialPhase.Break;
                bannerTimer.EnableInClassList("el-live", live);
                bannerTimer.EnableInClassList("el-caution", attention);
                bannerPhase.EnableInClassList("el-caution", attention);
                if (progress >= 0f)
                {
                    Show(bannerProgress, true);
                    bannerProgressFill.style.width = Length.Percent(progress * 100f);
                }
            }

            // 次にやること（実験モード。課題の途中は出さない）
            ShowText(bannerNext, runner != null && runner.IsExperimentMode && flowNext.Length > 0 ? "次：" + flowNext : "");

            // 追加肢の設定（2本のときは左右とも）
            int line = 0;
            foreach (var channel in session.Channels)
            {
                if (!channel.Active || line >= bannerLimbs.Count) continue;
                var (row, text, pill) = bannerLimbs[line++];
                Show(row, true);
                var preset = MappingPresets.Find(session.MappingPresetList, channel.Config.mappingPresetId);
                string attach = channel.Mount != null && channel.Mount.Current != null ? channel.Mount.Current.displayName : "—";
                string side = session.TwoLimbs ? $"{channel.Label}　" : "";
                SetText(text, $"{side}{attach}｜{BodySiteNames.Japanese(channel.Config.inputSite)}｜{(preset != null ? preset.displayName : "型なし")}｜ゲイン {channel.Config.positionGain:F1}");
                Show(pill, !channel.IsInputValid);
            }
            for (; line < bannerLimbs.Count; line++) Show(bannerLimbs[line].row, false);

            // 記録の状態など
            var sub = new StringBuilder();
            if (recorder != null && recorder.IsRecording)
            {
                var elapsed = TimeSpan.FromSeconds(recorder.ElapsedSeconds);
                sub.Append($"<color={DangerHex}>●</color>  記録中 {(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}");
                if (recorder.MarkerCount > 0) sub.Append($"　マーカー {recorder.MarkerCount}");
            }
            else if (runner != null && !runner.IsExperimentMode)
            {
                sub.Append("記録していません（L で開始）");
            }
            else
            {
                sub.Append($"<color={CautionHex}>記録していません（L で開始）</color>");
            }
            if (reach != null && reach.IsRunning) sub.Append($"　<color={LiveHex}>到達 {reach.Hits}</color>");
            if (session.TwoLimbs && session.Selected != null) sub.Append($"　操作中：{session.Selected.Label}");
            if (notice != null && notice.CurrentText.Length > 0) sub.Append($"　HMD：{notice.CurrentText}");
            if (replayer != null && replayer.IsLoaded) sub.Append($"　<color={LiveHex}>ログの再生 {(replayer.IsPlaying ? "▶" : "Ⅱ")} {Clock(replayer.Position)}</color>");
            SetText(bannerSub, sub.ToString());

            // 機器の異常（知らせることがある機器だけ）
            int shown = 0;
            foreach (var provider in providers)
            {
                if (provider == null || (provider is UnityEngine.Object unityObject && unityObject == null)) continue;
                string status = provider.StatusText;
                if (!provider.NeedsAttention || string.IsNullOrEmpty(status)) continue;
                if (shown >= bannerDeviceLines.Count)
                {
                    var label = BannerLabel("el-banner__device", bannerDevices);
                    bannerDeviceLines.Add(label);
                }
                var deviceLine = bannerDeviceLines[shown++];
                Show(deviceLine, true);
                SetText(deviceLine, $"<color={DangerHex}>●</color>  {provider.ProviderName}：{status}");
            }
            for (int i = shown; i < bannerDeviceLines.Count; i++) Show(bannerDeviceLines[i], false);
            Show(bannerDevices, shown > 0);

            // トラッカーの一覧（IMGUI）は左上の表示の下に出す
            if (monitor != null)
            {
                var bounds = banner.worldBound;
                if (!float.IsNaN(bounds.yMax)) monitor.GuiPosition = new Vector2(bounds.xMin, bounds.yMax + 10f);
                if (!float.IsNaN(bounds.xMin)) monitor.GuiMaxWidth = Screen.width - (visible ? PanelWidth() : 0f) - bounds.xMin - 12f;
            }
        }

        // モードの切り替えと、モードで出す欄
        void RefreshMode()
        {
            if (runner == null) return;
            bool experiment = runner.IsExperimentMode;
            bool canSwitch = !runner.IsRunning && runner.Phase != TrialPhase.Rating;
            demoModeButton.EnableInClassList(SelectedClass, !experiment);
            experimentModeButton.EnableInClassList(SelectedClass, experiment);
            demoModeButton.SetEnabled(canSwitch || !experiment);
            experimentModeButton.SetEnabled(canSwitch || experiment);
            Show(idRow, experiment);
            Show(planLabel, experiment && planLabel.text.Length > 0);
            Show(designLabel, experiment);
            if (!experiment) Show(participantMessage, false);
            Show(demoSection, !experiment);
            Show(sequenceSection, experiment);
            Show(adjustHint, experiment);
            // 実験モードに入ったら下の欄はたたむ（流れは「次にやること」の欄で進める）。デモモードに戻したら初めの開閉に戻す
            if (shownExperiment != experiment)
            {
                shownExperiment = experiment;
                foreach (var (section, open) in foldouts) section.value = !experiment && open;
            }
        }

        void RefreshDemo()
        {
            if (runner == null || demoSection == null || runner.IsExperimentMode) return;
            bool running = runner.IsRunning;
            SetText(demoPhaseLabel, runner.IsPractice ? RunnerPhaseText() : "今の設定のまま課題を試せます（Re-center → 課題を開始）");
            demoPhaseLabel.EnableInClassList("el-live", runner.Segment > 0);
            demoPhaseLabel.EnableInClassList("el-muted", !runner.IsPractice);
            demoStartButton.SetEnabled(!running && runner.Phase != TrialPhase.Rating);
            demoStartButton.EnableInClassList(PrimaryClass, !running);
            demoAbortButton.SetEnabled(running);
            ShowText(demoMessage, runner.Message);
            var check = runner.TrackerCheck;
            bool checking = check.IsActive;
            ShowText(trackerCheckLabel, checking
                ? ConditionRunner.CheckInstruction(check.CurrentSite) + (check.Hint.Length > 0 ? "\n" + check.Hint : "") +
                  (runner.CanSkipLeftTrackers ? "\n左のトラッカーを付けていなければ「左はなし」を押してください（左の部位らしい位置にトラッカーがなければ自動で飛ばします）" : "")
                : "");
            ShowText(trackerCheckList, checking ? TrackerCheckListText(check) : "");
            Show(trackerCheckButton, !checking);
            trackerCheckButton.SetEnabled(!running && runner.Phase != TrialPhase.Rating);
            Show(trackerCheckSkipLeftButton, runner.CanSkipLeftTrackers);
            Show(trackerCheckCancelButton, checking);
            ShowText(layoutWarningLabel, session.LayoutWarning);
            ShowText(leftLimbNoteLabel, runner.LeftLimbNote);
            if (!demoSection.value) return;

            var channel = session.Primary;
            var config = channel != null ? channel.Config : null;
            foreach (var (button, _, pointId, site, preset) in comboButtons)
            {
                bool current = config != null && config.attachPointId == pointId && config.inputSite == site
                               && config.mappingPresetId == preset.id && string.IsNullOrEmpty(config.inputSourceId);
                button.EnableInClassList(SelectedClass, current);
                button.SetEnabled(!running);
            }
            foreach (var (chip, site, preset) in designChips)
                chip.EnableInClassList(SelectedClass, runner.ExperimentMapping(site) == preset);
        }

        void RefreshParticipant()
        {
            if (participantMessage != null && participantMessage.text.Length == 0) Show(participantMessage, false);
            if (planLabel != null)
            {
                var plan = runner.Plan;
                if (plan != null && participantField != null && string.IsNullOrEmpty(participantField.value) && !IsTypingText)
                    participantField.SetValueWithoutNotify(plan.participantId);
                ShowText(planLabel, plan != null && runner.IsExperimentMode
                    ? $"{plan.participantId}　順序 {plan.latinRow + 1}/{plan.latinRowCount}：{plan.BlockOrderText}　完了 {runner.DoneCount}/{plan.Count}"
                    : "");
            }
            if (designLabel != null && runner.IsExperimentMode) SetText(designLabel, $"実験で使う型：{runner.DesignText()}（変えるときはデモモードで）");
            if (bodyMessage != null) ShowText(bodyMessage, session.BodyMessage);
        }

        // ---- 次にやること（実験モード、2026-12-09） ----

        // 体の寸法の段階が済んだか：この参加者の提示順を作ってから（または同じ参加者IDで）「反映」を押した。
        // 前の参加者の寸法のまま進まないよう、参加者ごとに押してもらう（アバターがなければ済みとみなす）
        bool BodyStepDone
        {
            get
            {
                var body = session.Body;
                if (body == null || !body.IsReady) return true;
                var plan = runner.Plan;
                return body.Calibration.IsCalibrated && plan != null && bodyConfirmedFor == plan.participantId;
            }
        }

        // 次に行う条件の番号（準備中・課題中・評価中なら今の条件、読み込む前・終えた後・休憩中は次の条件）。なければ -1
        int UpcomingFlowIndex()
        {
            var plan = runner.Plan;
            if (plan == null) return -1;
            var phase = runner.Phase;
            int current = runner.CurrentIndex;
            int index = current >= 0 && (phase == TrialPhase.Ready || runner.IsRunning || phase == TrialPhase.Rating) ? current : current + 1;
            return index >= 0 && index < plan.Count ? index : -1;
        }

        // 今の段階。途中のもの（トラッカーの確認・可動域・課題・評価）を先に、準備の済んでいないものを流れの順に
        FlowStep CurrentFlowStep()
        {
            var phase = runner.Phase;
            if (!runner.HasPlan) return FlowStep.Plan;
            if (runner.TrackerCheck.IsActive) return FlowStep.TrackerChecking;
            if (runner.IsRangeCalibrating) return FlowStep.Ranging;
            if (phase == TrialPhase.Settle) return FlowStep.Settle;
            if (runner.IsRunning) return FlowStep.Running;
            if (phase == TrialPhase.Rating) return FlowStep.Rating;
            if (phase == TrialPhase.Finished) return FlowStep.Finished;
            if (phase == TrialPhase.Break) return FlowStep.Break;
            if (!BodyStepDone) return FlowStep.Body;
            if (runner.NeedsTrackerCheck) return FlowStep.TrackerCheck;
            if (runner.Current == null || phase == TrialPhase.Idle) return FlowStep.Load;
            if (phase == TrialPhase.Done) return FlowStep.Done;
            if (runner.NeedsRangeCalibration) return FlowStep.Range;
            return runner.CanStart(out _) ? FlowStep.Ready : FlowStep.Blocked;
        }

        void RefreshFlow()
        {
            flowNext = "";
            if (flowCard == null || runner == null) return;
            bool experiment = runner.IsExperimentMode;
            Show(flowCard, experiment);
            if (!experiment)
            {
                GiveBackAll();
                return;
            }
            var plan = runner.Plan;
            var spec = runner.Current;
            var phase = runner.Phase;
            var step = CurrentFlowStep();
            int upcoming = UpcomingFlowIndex();
            var upcomingSpec = upcoming >= 0 ? plan.conditions[upcoming] : null;
            RefreshFlowChips(step, upcoming);
            SetText(flowMeta, plan != null ? $"{plan.participantId}　完了 {runner.DoneCount}/{plan.Count}" : "");

            string headline = "", detail = "", live = "", warning = "";
            string primaryLabel = "", primaryKey = "";
            Action primary = null;
            bool headlineWarn = false, detailWarn = false, rating = false;
            bool recenter = false, practiceButton = false, redo = false, rangeBack = false, rangeAgain = false, checkAgain = false, prev = false,
                checkCancel = false, rangeCancel = false, abort = false;
            var borrow = new List<VisualElement>();
            bool rangeUsed = upcomingSpec != null && session.UseRangeCalibration && RangeRecipes.Has(BodySites.OnSide(upcomingSpec.inputSite, left: false));

            switch (step)
            {
                case FlowStep.Plan:
                    headline = "参加者IDを入れて、提示順を作成";
                    detail = "順序（ブロックの並び）は、空欄なら参加者IDから自動で決まります";
                    borrow.Add(idRow);
                    borrow.Add(participantMessage);
                    primaryLabel = "提示順を作成";
                    primary = CreatePlan;
                    break;
                case FlowStep.Body:
                    headline = "身長・肩幅・手の長さを入れて、反映";
                    detail = "手の長さは手首のしわから中指の先まで（本来の手と追加肢の手に使います）。参加者ごとに入れ直します";
                    borrow.Add(bodyRow);
                    borrow.Add(handRow);
                    borrow.Add(bodyMessage);
                    primaryLabel = "反映";
                    primary = ApplyBodyDimensions;
                    break;
                case FlowStep.TrackerCheck:
                {
                    bool swap = upcomingSpec != null && runner.TrackerGroupOf(upcomingSpec.block) > 0;
                    headline = swap ? "トラッカーを付け替えて、トラッカーの確認" : "トラッカーを付けて、トラッカーの確認";
                    detail = TrackerPlanText(upcomingSpec) + "\n確認では、参加者に言われた部位だけを順に動かしてもらいます（HMD にも出ます）";
                    primaryLabel = "トラッカーの確認を始める";
                    primary = () => runner.StartTrackerCheck();
                    break;
                }
                case FlowStep.TrackerChecking:
                {
                    var check = runner.TrackerCheck;
                    string name = BodySiteNames.Japanese(check.CurrentSite);
                    headline = $"参加者に{name}を動かしてもらう";
                    detail = $"HMD：「{ConditionRunner.MovePrompt(check.CurrentSite)}」（{name}のトラッカーを手で軽く揺らしてもかまいません）" +
                             (check.Hint.Length > 0 ? "\n" + check.Hint : "");
                    live = TrackerCheckListText(check);
                    checkCancel = true;
                    break;
                }
                case FlowStep.Load:
                    headline = upcomingSpec != null
                        ? $"ブロック {upcomingSpec.block + 1}（{BodySiteNames.Kind(upcomingSpec.inputSite)}）の最初の条件を読み込む"
                        : "最初の条件を読み込む";
                    detail = "読み込むと HMD に「条件が変わります」と出ます" + (rangeUsed ? "。続けて可動域を測ります" : "");
                    primaryLabel = "読み込む";
                    primaryKey = "N";
                    primary = () => runner.Next();
                    checkAgain = true;
                    break;
                case FlowStep.Range:
                    headline = $"{BodySiteNames.Kind(runner.RangeSite)}の可動域を左右とも測る";
                    detail = "姿勢を1つずつ HMD で案内します（楽な姿勢の後、右の姿勢をすべて、続けて左の姿勢をすべて）。" +
                             "参加者がその姿勢で止まったら記録します（B か、参加者がコントローラーのトリガーを引く）。測るまで開始できません";
                    primaryLabel = "可動域を測る";
                    primaryKey = "B";
                    primary = () => runner.StartRangeCalibration();
                    checkAgain = true;
                    prev = runner.CurrentIndex > 0;
                    break;
                case FlowStep.Ranging:
                {
                    string text = RangeInstruction(out bool rangeWarn);
                    int newline = text.IndexOf('\n');
                    headline = newline >= 0 ? text.Substring(0, newline) : text;
                    detail = newline >= 0 ? text.Substring(newline + 1) : "";
                    bool unusable = runner.RangeRun.IsActive && runner.RangeRun.Current == null && !runner.IsMeasuringForward;
                    if (headline.Length == 0) headline = "記録しています";
                    headlineWarn = unusable;
                    detailWarn = rangeWarn;
                    live = RangeLiveText();
                    if (!unusable)
                    {
                        primaryLabel = "記録";
                        primaryKey = "B・トリガー";
                        primary = () => runner.CaptureRangePose();
                    }
                    rangeBack = true;
                    rangeCancel = true;
                    break;
                }
                case FlowStep.Ready:
                case FlowStep.Blocked:
                {
                    var preset = MappingPresets.Find(session.MappingPresetList, spec.mappingPresetId);
                    string how = preset != null && preset.instruction.Length > 0 ? $"動かし方：{preset.instruction}" : "";
                    if (step == FlowStep.Ready)
                    {
                        headline = "動かし方を伝えてから、開始";
                        detail = (how.Length > 0 ? how + "\n" : "") + "開始すると、参加者が楽な姿勢で止まったところで Re-center して始まります";
                        primaryLabel = "開始";
                        primaryKey = "Enter";
                        primary = () => runner.StartTrial();
                    }
                    else
                    {
                        runner.CanStart(out string reason);
                        headline = "まだ開始できません";
                        headlineWarn = true;
                        detail = "・" + reason.Replace("\n", "\n・");
                        detailWarn = true;
                    }
                    if (!runner.MatchesCurrent) warning = "今の設定が条件と異なります（R で読み込み直し）";
                    // 練習は始められるときだけ（入力を追跡できていないと練習も始められない）
                    practiceButton = step == FlowStep.Ready;
                    redo = !runner.MatchesCurrent;
                    rangeAgain = rangeUsed;
                    checkAgain = true;
                    prev = runner.CurrentIndex > 0;
                    break;
                }
                case FlowStep.Settle:
                    headline = (runner.IsPractice ? "練習：" : "") + "参加者が止まるのを待っています";
                    detail = $"HMD で楽な姿勢で止まるよう案内しています。止まって {runner.SettleStillSeconds:F1}/{runner.SettleHoldTime:F1} 秒で始まります";
                    recenter = true;
                    abort = true;
                    break;
                case FlowStep.Running:
                    headline = RunnerPhaseText();
                    detail = runner.Segment == 1 ? "追加肢だけで触れます（本来の手で触れても数えません）"
                        : runner.Segment == 2 ? "本来の手でも触れてかまいません" : "";
                    live = reach != null && reach.IsRunning ? $"到達 {reach.Hits}" : "";
                    abort = true;
                    break;
                case FlowStep.Rating:
                {
                    int cursor = runner.Rating.Cursor;
                    headline = cursor >= 0 ? $"口頭評価：「{ConditionRating.ItemNames[cursor]}」（{cursor + 1}/3）" : "口頭評価";
                    detail = "参加者に聞いて、1〜7 のキーかボタンで入れます（上の項目から順に進みます）";
                    rating = true;
                    redo = true;
                    break;
                }
                case FlowStep.Done:
                    headline = "次の条件へ";
                    detail = "次の条件を読み込むと HMD に「条件が変わります」と出ます";
                    rating = true;
                    redo = true;
                    primaryLabel = "次の条件へ";
                    primaryKey = "N";
                    primary = () => runner.Next();
                    break;
                case FlowStep.Break:
                {
                    headline = $"休憩　{Clock(runner.BreakElapsed)}";
                    bool swap = upcomingSpec != null && spec != null && runner.TrackerGroupOf(upcomingSpec.block) != runner.TrackerGroupOf(spec.block);
                    detail = "参加者に HMD を外してもらい、体調とこのブロックの感想を聞きます。" +
                             (upcomingSpec != null ? $"次はブロック {upcomingSpec.block + 1}（{BodySiteNames.Kind(upcomingSpec.inputSite)}）です" : "") +
                             (swap ? $"\n休憩の間に、トラッカーを{TrackerSitesText(runner.TrackerSitesForBlock(upcomingSpec.block))}へ付け替えます（次のブロックの前に確認します）" : "");
                    rating = true;
                    redo = true;
                    primaryLabel = "次のブロックへ";
                    primaryKey = "N";
                    primary = () => runner.Next();
                    break;
                }
                case FlowStep.Finished:
                    headline = "すべての条件が終わりました";
                    detail = "参加者に HMD を外してもらい、事後アンケートへ進みます";
                    rating = true;
                    break;
            }

            // 終えた条件の評価：ふだんは値だけを出し、「評価を直す」で 1〜7 のボタンを開く
            bool finishedRating = rating && step != FlowStep.Rating && runner.StatusOf(runner.CurrentIndex) == ConditionStatus.Done;
            if (ratingEditFor != (step, runner.CurrentIndex))
            {
                ratingEditFor = (step, runner.CurrentIndex);
                ratingEditOpen = false;
            }
            if (finishedRating)
            {
                var values = runner.Rating;
                var parts = new List<string>();
                for (int item = 0; item < ratingLabels.Length; item++)
                    parts.Add($"{ConditionRating.ItemNames[item]} {(values[item] > 0 ? values[item].ToString(CultureInfo.InvariantCulture) : "—")}");
                detail += (detail.Length > 0 ? "\n" : "") + $"条件 {runner.CurrentIndex + 1} の評価：" + string.Join("・", parts);
            }

            // 読み込んでいる条件（練習中は練習）
            bool showCondition = spec != null && (step == FlowStep.Range || step == FlowStep.Ranging || step == FlowStep.Ready || step == FlowStep.Blocked
                                                  || step == FlowStep.Settle || step == FlowStep.Running || step == FlowStep.Rating || step == FlowStep.Done);
            ShowText(flowCondition, runner.IsPractice ? "練習（条件に数えない。今の設定のまま）"
                : showCondition ? $"条件 {spec.order + 1}/{plan.Count}（ブロック {spec.block + 1}/{plan.BlockCount}・{spec.indexInBlock + 1}/{spec.blockSize}）　{spec.Label}"
                : "");
            ShowText(flowHeadline, headline);
            flowHeadline.EnableInClassList("el-flow__headline--warn", headlineWarn);
            ShowText(flowDetail, detail);
            flowDetail.EnableInClassList("el-warn", detailWarn);
            ShowText(flowLive, live);
            string layout = session.LayoutWarning ?? "";
            if (layout.Length > 0) warning = warning.Length > 0 ? warning + "\n" + layout : layout;
            ShowText(flowWarning, warning);
            ShowText(flowMessage, runner.Message);

            // その段階で使う入力欄をこの欄へ移す（使い終わったら元の欄へ戻す）
            foreach (var element in new List<VisualElement>(borrowed.Keys))
                if (!borrow.Contains(element)) GiveBack(element);
            foreach (var element in borrow) Borrow(element);
            Show(createPlanButton, !borrowed.ContainsKey(idRow));
            Show(bodyApplyButton, !borrowed.ContainsKey(handRow));

            // 口頭評価（評価の入力中と、終えた条件の評価を直せる間）
            bool editable = phase == TrialPhase.Rating || ((phase == TrialPhase.Done || phase == TrialPhase.Break || phase == TrialPhase.Finished)
                                                           && runner.StatusOf(runner.CurrentIndex) == ConditionStatus.Done);
            bool showRating = rating && editable && (step == FlowStep.Rating || ratingEditOpen);
            Show(ratingBox, showRating);
            Show(flowRatingEditButton, finishedRating);
            SetText(flowRatingEditButton, ratingEditOpen ? "評価を閉じる" : "評価を直す");
            if (showRating)
            {
                var values = runner.Rating;
                int cursor = phase == TrialPhase.Rating ? values.Cursor : -1;
                for (int item = 0; item < ratingLabels.Length; item++)
                {
                    ratingLabels[item].EnableInClassList("el-current", item == cursor);
                    for (int value = ConditionRating.Min; value <= ConditionRating.Max; value++)
                        ratingButtons[item, value - 1].EnableInClassList(SelectedClass, values[item] == value);
                }
            }

            // 押すボタン（1つ）と、脇のボタン
            flowPrimaryAction = primary;
            Show(flowPrimary, primary != null);
            if (primary != null) SetText(flowPrimary, primaryKey.Length > 0 ? Key(primaryLabel, primaryKey) : primaryLabel);
            Show(flowRecenterButton, recenter);
            Show(flowPracticeButton, practiceButton);
            Show(flowRedoButton, redo);
            Show(flowRangeBackButton, rangeBack);
            if (rangeBack)
            {
                var run = runner.RangeRun;
                flowRangeBackButton.SetEnabled(runner.IsMeasuringForward ? runner.ForwardStep > 0 : run.IsActive && (run.Index > 0 || runner.SeparateForwardPoseCount > 0));
            }
            Show(flowRangeAgainButton, rangeAgain);
            Show(flowCheckAgainButton, checkAgain);
            Show(flowPrevButton, prev);
            Show(flowCheckCancelButton, checkCancel);
            Show(flowRangeCancelButton, rangeCancel);
            Show(flowAbortButton, abort);
            Show(flowSecondary, recenter || practiceButton || redo || rangeBack || rangeAgain || checkAgain || prev || checkCancel || rangeCancel || abort || finishedRating);

            // 左上の表示に出す「次：…」（課題の途中と評価の入力中は、左上に段階が大きく出るので出さない）
            // 休憩は左上に「休憩」と経過時間が大きく出るので、押すボタンを出す
            flowNext = step == FlowStep.Settle || step == FlowStep.Running || step == FlowStep.Rating ? ""
                : step == FlowStep.Break ? $"{primaryLabel}（{primaryKey}）"
                : headline + (primaryKey.Length > 0 ? $"（{primaryKey}）" : "");
        }

        // 流れの札の状態：済み（✓を付けて灰色に塗る）・今（色を塗る）・まだ（枠だけ）・中止した条件（琥珀の枠）
        void RefreshFlowChips(FlowStep step, int upcoming)
        {
            var plan = runner.Plan;
            if (!chipsBuilt || plan != chipsPlan) BuildFlowChips(plan);
            var spec = runner.Current;
            int upcomingBlock = upcoming >= 0 ? plan.conditions[upcoming].block : spec != null ? spec.block : -1;
            bool checking = step == FlowStep.TrackerCheck || step == FlowStep.TrackerChecking;
            bool ranging = step == FlowStep.Range || step == FlowStep.Ranging;
            // 読み込む段階で、そのブロックの可動域がまだなら、可動域の札を「今」にする（読み込んだら続けて測る）
            if (step == FlowStep.Load && upcomingBlock >= 0 && session.UseRangeCalibration)
            {
                var blockSite = BodySites.OnSide(runner.BlockSite(upcomingBlock), left: false);
                if (RangeRecipes.Has(blockSite) && runner.MissingRangeSites(blockSite).Count > 0) ranging = true;
            }
            bool onCondition = step == FlowStep.Load || step == FlowStep.Ready || step == FlowStep.Blocked || step == FlowStep.Settle
                               || step == FlowStep.Running || step == FlowStep.Rating || step == FlowStep.Done;
            foreach (var (chip, kind, index, text) in flowChips)
            {
                bool done = false, now = false, aborted = false;
                switch (kind)
                {
                    case FlowChip.Plan:
                        done = runner.HasPlan;
                        now = step == FlowStep.Plan;
                        break;
                    case FlowChip.Body:
                        done = runner.HasPlan && BodyStepDone;
                        now = step == FlowStep.Body;
                        break;
                    case FlowChip.Trackers:
                        done = plan != null && TrackersVerified(index);
                        now = checking && upcomingBlock >= 0 && runner.TrackerGroupOf(upcomingBlock) == runner.TrackerGroupOf(index);
                        break;
                    case FlowChip.Range:
                        done = plan != null && runner.MissingRangeSites(runner.BlockSite(index)).Count == 0;
                        now = ranging && upcomingBlock == index;
                        break;
                    case FlowChip.Condition:
                    {
                        var status = runner.StatusOf(index);
                        now = onCondition && !runner.IsPractice && index == upcoming && !(step == FlowStep.Load && ranging);
                        done = status == ConditionStatus.Done && !now;
                        aborted = status == ConditionStatus.Aborted && !now;
                        break;
                    }
                    case FlowChip.Break:
                        now = step == FlowStep.Break && spec != null && spec.block == index;
                        done = spec != null && spec.block > index;
                        break;
                }
                SetText(chip, done && !now ? "✓" + text : text);
                chip.EnableInClassList("el-chip--done", done && !now);
                chip.EnableInClassList("el-chip--current", now);
                chip.EnableInClassList("el-chip--aborted", aborted);
            }
        }

        // そのブロックのトラッカーを、この参加者で確認したか
        bool TrackersVerified(int block)
        {
            var sites = runner.TrackerSitesForBlock(block);
            if (sites.Count == 0) return false;
            foreach (var site in sites)
                if (!runner.IsTrackerSiteVerified(site)) return false;
            return true;
        }

        // 付けておくトラッカーの説明（例：肩・膝・足首の左右（6台）。どのトラッカーをどこに付けてもかまいません）
        string TrackerPlanText(ConditionSpec upcomingSpec)
        {
            var sites = upcomingSpec != null ? runner.TrackerSitesForBlock(upcomingSpec.block) : runner.RequiredTrackerSites;
            string text = $"{TrackerSitesText(sites)}（{sites.Count}台）。どのトラッカーをどこに付けてもかまいません";
            if (runner.TrackerSwaps.Count > 0 && (upcomingSpec == null || runner.TrackerGroupOf(upcomingSpec.block) == 0))
                text += "（途中の休憩で付け替えます）";
            return text;
        }

        // 部位の左右の一覧（例：肩・膝・足首の左右）
        static string TrackerSitesText(IReadOnlyList<BodySite> sites)
        {
            var kinds = new List<string>();
            foreach (var site in sites)
            {
                string kind = BodySiteNames.Kind(site);
                if (!kinds.Contains(kind)) kinds.Add(kind);
            }
            return string.Join("・", kinds) + "の左右";
        }

        // 入力欄を「次にやること」の欄へ移す（元の場所には目印を置き、GiveBack で戻す）
        void Borrow(VisualElement element)
        {
            if (element == null || element.parent == flowInputs) return;
            if (!borrowed.ContainsKey(element) && element.parent != null)
            {
                var marker = new VisualElement { pickingMode = PickingMode.Ignore };
                marker.style.display = DisplayStyle.None;
                element.parent.Insert(element.parent.IndexOf(element), marker);
                borrowed[element] = marker;
            }
            flowInputs.Add(element);
        }

        void GiveBack(VisualElement element)
        {
            if (element == null || !borrowed.TryGetValue(element, out var marker)) return;
            borrowed.Remove(element);
            var home = marker.parent;
            if (home == null) return;
            home.Insert(home.IndexOf(marker), element);
            marker.RemoveFromHierarchy();
        }

        void GiveBackAll()
        {
            if (borrowed.Count > 0)
                foreach (var element in new List<VisualElement>(borrowed.Keys)) GiveBack(element);
            Show(createPlanButton, true);
            Show(bodyApplyButton, true);
        }

        void RefreshSequenceList()
        {
            var plan = runner.Plan;
            if (plan != listedPlan)
            {
                listedPlan = plan;
                sequenceList.Clear();
                sequenceButtons.Clear();
                if (plan != null)
                    for (int i = 0; i < plan.Count; i++)
                    {
                        int index = i;
                        var button = Btn(sequenceList, "", () => runner.Load(index));
                        button.AddToClassList("el-list-button");
                        sequenceButtons.Add(button);
                    }
            }
            if (plan == null || !sequenceSection.value) return;
            for (int i = 0; i < sequenceButtons.Count; i++)
            {
                var spec = plan.conditions[i];
                var status = runner.StatusOf(i);
                string mark = i == runner.CurrentIndex ? "▶" : status == ConditionStatus.Done ? "✓" : status == ConditionStatus.Aborted ? "×" : "・";
                int attempts = runner.AttemptsOf(i);
                SetText(sequenceButtons[i], $"{mark} {i + 1}　{spec.Label}" + (attempts > 1 ? $"（{attempts}回目）" : ""));
                sequenceButtons[i].EnableInClassList(SelectedClass, i == runner.CurrentIndex);
                sequenceButtons[i].SetEnabled(!runner.IsRunning);
            }
        }

        // 可動域の姿勢の数（左右を別々に測るときは、両側の姿勢＋片側の姿勢×2。実験モードか、左の追加肢を出していれば左右別々）
        int RangeStepCount(BodySite site, AxisMapping mapping)
        {
            var poses = RangeRecipes.For(site, mapping);
            bool both = runner.IsExperimentMode || session.TwoLimbs;
            if (!both) return poses.Count;
            int count = 0;
            foreach (var pose in poses) count += pose.Bilateral ? 1 : 2;
            return count;
        }

        void RefreshRange()
        {
            if (runner == null || rangeSection == null) return;
            var run = runner.RangeRun;
            // 測っている途中（始めにすねの振りで前の向きを測っている間も）
            bool active = runner.IsRangeCalibrating;
            bool measuringForward = runner.IsMeasuringForward;
            bool busy = runner.IsRunning || runner.Phase == TrialPhase.Rating || runner.TrackerCheck.IsActive;
            var site = runner.RangeSite;
            bool measurable = RangeRecipes.Has(site);
            var range = measurable ? session.RangeOf(site) : null;
            var leftRange = measurable && session.HasOwnRange(BodySites.Mirror(site)) ? session.RangeOf(BodySites.Mirror(site)) : null;
            Show(rangeButtonRow, !runner.IsExperimentMode);
            Show(rangeStartButton, !active);
            rangeStartButton.SetEnabled(!busy && measurable);
            SetText(rangeStartButton, range != null && runner.MissingRangeSites(site).Count == 0 ? "可動域を測り直す" : "可動域を測る");
            // 実験モードでは、そのブロックの条件を読み込んでから（右の追加肢の入力がその部位になってから）測る
            bool loaded = !runner.IsExperimentMode || runner.Phase == TrialPhase.Ready;
            rangeStartButton.EnableInClassList(PrimaryClass, runner.NeedsRangeCalibration && !runner.NeedsTrackerCheck && loaded);
            Show(rangeCaptureButton, active);
            rangeCaptureButton.EnableInClassList(PrimaryClass, active);
            Show(rangeBackButton, active);
            rangeBackButton.SetEnabled(measuringForward ? runner.ForwardStep > 0 : run.IsActive && (run.Index > 0 || runner.SeparateForwardPoseCount > 0));
            Show(rangeCancelButton, active);
            if (!rangeSection.value) return;

            // 部位ごとの済み・まだ
            var parts = new List<string>();
            foreach (var input in session.InputSites)
            {
                var right = BodySites.OnSide(input, left: false);
                if (!RangeRecipes.Has(right)) continue;
                // 左右を別々に測る（2026-12-09）。左が右の鏡写しのときは「右から」
                string leftState = session.HasOwnRange(BodySites.Mirror(right)) ? "済み" : session.HasOwnRange(right) ? "まだ（右から）" : "まだ";
                parts.Add($"{BodySiteNames.Kind(right)} 右{(session.HasOwnRange(right) ? "済み" : "まだ")}・左{leftState}");
            }
            SetText(rangeStatusLabel, parts.Count > 0 ? "測った部位：" + string.Join("　", parts) : "測る部位がありません");

            // 今の姿勢の案内と今の値（実験モードでは「次にやること」の欄に出す）
            bool demoRange = !runner.IsExperimentMode;
            bool rangeWarn = false;
            ShowText(rangeInstructionLabel, demoRange ? RangeInstruction(out rangeWarn) : "");
            rangeInstructionLabel.EnableInClassList("el-warn", demoRange && rangeWarn);
            ShowText(rangeLiveLabel, demoRange ? RangeLiveText() : "");
            var primary = session.Primary;

            // 測った可動域（その追加肢の型で）と、今のゲイン
            string axesText = "";
            if (range != null && primary != null && BodySites.OnSide(primary.Config.inputSite, left: false) == site)
            {
                axesText = $"可動域（{BodySiteNames.Japanese(range.site)}、{range.measuredAt}）：{RangeCalibration.Describe(RangeCalibration.Axes(range, primary.Config.axisMapping, false))}";
                LimbChannel leftChannel = null;
                foreach (var channel in session.Channels)
                    if (channel.Side == LimbSide.Left && channel.Active) leftChannel = channel;
                if (leftRange != null && leftChannel != null)
                    axesText += $"\n可動域（{BodySiteNames.Japanese(leftRange.site)}、{leftRange.measuredAt}）：{RangeCalibration.Describe(RangeCalibration.Axes(leftRange, leftChannel.Config.axisMapping, false))}";
            }
            else if (range != null)
            {
                axesText = $"可動域（{BodySiteNames.Japanese(site)}）：測り済み（{range.measuredAt}）";
            }
            ShowText(rangeAxesLabel, axesText);
            var gains = new StringBuilder();
            foreach (var channel in session.Channels)
            {
                if (!channel.Active) continue;
                if (gains.Length > 0) gains.Append('\n');
                var axisGains = channel.Gains;
                if (axisGains != null && axisGains.Any)
                    gains.Append($"{channel.Label}の追加肢のゲイン：{axisGains.Describe()}（ほかの軸は共通の {channel.Config.positionGain:F2}）" +
                                 (session.SplitsTargets(channel)
                                     ? $"\n　受け持ち：{(channel.Side == LimbSide.Left ? "左側" : "右側")}と真ん中の列（反対側へ {session.SideOverlapMeters * 100f:F0} cm 先まで）"
                                     : ""));
                else
                    gains.Append($"{channel.Label}の追加肢のゲイン：共通の {channel.Config.positionGain:F2}" +
                                 (!session.HasTaskTargets ? "（円を置くと可動域から決めます）" : session.RangeOf(channel.Config.inputSite) == null ? "（可動域がまだ）" : ""));
                if (channel.GainWarnings.Length > 0) gains.Append("\n　").Append(channel.GainWarnings.Replace("\n", "\n　"));
            }
            ShowText(rangeGainsLabel, gains.ToString());
            bool warn = false;
            foreach (var channel in session.Channels)
                if (channel.Active && channel.GainWarnings.Length > 0) warn = true;
            rangeGainsLabel.EnableInClassList("el-warn", warn);
        }

        // 可動域の今の姿勢の案内（測っていなければ、測る前の案内）。1行目は「部位　姿勢 n/全体：姿勢の名前」。
        // warn は、前の向きを測れない・可動域を使えないとき
        string RangeInstruction(out bool warn)
        {
            var run = runner.RangeRun;
            bool active = runner.IsRangeCalibrating;
            bool measuringForward = runner.IsMeasuringForward;
            var site = runner.RangeSite;
            bool measurable = RangeRecipes.Has(site);
            bool loaded = !runner.IsExperimentMode || runner.Phase == TrialPhase.Ready;
            string instruction = "";
            if (active)
            {
                // 姿勢の番号は、始めに別に測る前の向き（すねの振りの2つ。肩など）から数える。足首・膝は可動域の姿勢で兼ねる
                int offset = runner.SeparateForwardPoseCount;
                var mappingChannel = session.Primary;
                int rangeCount = run.IsActive ? run.Count : mappingChannel != null ? RangeStepCount(site, mappingChannel.Config.axisMapping) : 0;
                int total = offset + rangeCount;
                string siteName = runner.IsExperimentMode || session.TwoLimbs ? BodySiteNames.Kind(site) : BodySiteNames.Japanese(site);
                if (measuringForward)
                {
                    int step = runner.ForwardStep;
                    instruction = $"{siteName}　姿勢 {step + 1}/{total}：前の向き（すねの振り）・{ConditionRunner.ForwardPoseNames[step]}\n" +
                                  $"HMD：{runner.ForwardPrompt}\n参加者がその姿勢で止まったら B かコントローラーのトリガー" +
                                  (runner.ForwardError.Length > 0
                                      ? $"\n前の向きを測れません。もう一度伸ばしてもらって記録してください（膝を曲げるところからは「1つ戻る」）：\n・{runner.ForwardError.Replace("\n", "\n・")}"
                                      : "");
                }
                else
                {
                    var pose = run.Current;
                    if (pose != null)
                    {
                        var role = runner.RangeSharesForward ? pose.forwardRole : ForwardPoseRole.None;
                        string forwardNote = role == ForwardPoseRole.Bent ? "\n前の向き：ここで足首の位置も覚えます（膝を曲げて座る）"
                            : role == ForwardPoseRole.Extended ? "\n前の向き：ここで前の向きを求めてから、可動域を記録します（膝を伸ばす）"
                            : "";
                        string poseName = run.BothSides ? RangeRecipes.NameFor(pose, run.CurrentSide) : pose.name;
                        instruction = $"{siteName}　姿勢 {offset + run.Index + 1}/{total}：{poseName}\n" +
                                      $"HMD：{runner.CurrentRangePrompt.Replace("\n", "")}\n" +
                                      (pose.neutral ? "参加者が楽な姿勢で止まったら B かコントローラーのトリガー（ここで Re-center します。課題の始めもこの姿勢です）"
                                                    : "参加者がその姿勢で止まったら B かコントローラーのトリガー") +
                                      forwardNote +
                                      (role == ForwardPoseRole.Extended && runner.ForwardError.Length > 0
                                          ? $"\n前の向きを測れません。もう一度伸ばしてもらって記録してください（膝を曲げるところからは「1つ戻る」）：\n・{runner.ForwardError.Replace("\n", "\n・")}"
                                          : "");
                    }
                    else if (runner.RangeError.Length > 0)
                    {
                        instruction = $"可動域を使えません。「1つ戻る」で測り直してください：\n・{runner.RangeError.Replace("\n", "\n・")}";
                    }
                }
            }
            else if (runner.NeedsRangeCalibration)
            {
                string siteName = BodySiteNames.Japanese(site);
                instruction = runner.NeedsTrackerCheck ? $"トラッカーの確認の後で、{siteName}の可動域を測ってください（測るまで開始できません）"
                    : !loaded ? $"次の条件を読み込んでから（N）、{siteName}の可動域を測ってください（測るまで開始できません）"
                    : $"{siteName}の可動域をまだ測っていません。「可動域を測る」を押してください（測るまで開始できません）";
            }
            else if (!measurable && site != BodySite.Unknown)
            {
                instruction = $"{BodySiteNames.Japanese(site)}は可動域を測りません（今の共通のゲインのまま）";
            }
            bool forwardFailed = runner.ForwardError.Length > 0 &&
                                 (measuringForward || (runner.RangeSharesForward && run.Current != null && run.Current.forwardRole == ForwardPoseRole.Extended));
            warn = forwardFailed || (active && !measuringForward && run.Current == null);
            return instruction;
        }

        // 測っている間：今測っている側の入力の、手先の軸の値（その追加肢のマッピングの型を通した u）。両側の姿勢では右
        string RangeLiveText()
        {
            var run = runner.RangeRun;
            var primary = session.Primary;
            LimbChannel liveChannel = primary;
            if (run.IsActive && run.BothSides && run.CurrentSide == RangeSide.Left)
                foreach (var channel in session.Channels)
                    if (channel.Side == LimbSide.Left && channel.Active) liveChannel = channel;
            string live = "";
            if (run.IsActive && liveChannel != null)
            {
                var u = liveChannel.Pipeline.LastDisplacement * 100f;
                live = liveChannel.IsInputValid
                    ? string.Format(CultureInfo.InvariantCulture, "今の入力（{3}、手先の軸、楽な姿勢から）：左右 {0:+0.0;-0.0;0.0}　上下 {1:+0.0;-0.0;0.0}　前後 {2:+0.0;-0.0;0.0} cm",
                        u.x, u.y, u.z, liveChannel.Label)
                    : $"{liveChannel.Label}の追加肢の入力を追跡できていません：{liveChannel.StatusMessage}";
            }
            return live;
        }

        void RefreshReach()
        {
            if (reach == null || reachSection == null) return;
            reachIdleToggle?.SetValueWithoutNotify(reach.ShowIdleTargets);
            reachProbesToggle?.SetValueWithoutNotify(reach.ShowProbes);
            if (practice != null) practiceVisibleToggle?.SetValueWithoutNotify(practice.Visible);
            reachPlaceButton.SetEnabled(!reach.IsRunning);
            if (!reachSection.value) return;

            var ring = reach.Ring;
            SetText(reachRingLabel, reach.IsPlaced
                ? ring.Rows > 1
                    ? $"円：中心の高さ {ring.center.y * 100f:F0} cm　直径 手前 {ring.radius * 200f:F0} cm・奥 {ring.rowRadii[ring.Rows - 1] * 200f:F0} cm" +
                      $"　列の間 {Vector3.Distance(ring.rowCenters[0], ring.rowCenters[ring.Rows - 1]) * 100f:F0} cm"
                    : $"円：中心の高さ {ring.center.y * 100f:F0} cm　直径 {ring.radius * 200f:F0} cm"
                : "円はまだありません（最初の Re-center で置かれます）");
            reachRingLabel.EnableInClassList("el-caution", !reach.IsPlaced);

            int reachable = reach.CountReachable(out string unreachable);
            ShowText(reachReachableLabel, reachable < 0 ? "" : reachable == ring.Count
                ? $"追加肢が届くターゲット：{reachable}/{ring.Count}"
                : $"追加肢が届くターゲット：{reachable}/{ring.Count}（届かない：{unreachable}）");
            reachReachableLabel.EnableInClassList("el-ok", reachable >= 0 && reachable == ring.Count);
            reachReachableLabel.EnableInClassList("el-warn", reachable >= 0 && reachable < ring.Count);

            string live = "";
            if (reach.IsRunning)
            {
                live = $"{(reach.Segment == 1 ? "前半" : "後半")}　到達 {reach.Hits}" +
                       (reach.TargetTimeoutSeconds > 0f ? $"　時間切れ {reach.TimeoutsInSegment}" : "") +
                       $"　点灯中：{ring.Name(reach.LitIndex)}（{reach.LitSeconds:F1}" +
                       (reach.TargetTimeoutSeconds > 0f ? $" / {reach.TargetTimeoutSeconds:F0}" : "") + " 秒）";
                if (reach.Segment == 1 && reach.IgnoredInSegment > 0) live += $"\n本来の手で触れた回数（数えない）：{reach.IgnoredInSegment}";
                if (reach.LastEffector != EffectorKind.None) live += $"\n直前：{EffectorKinds.Japanese(reach.LastEffector)}　{reach.LastReachSeconds:F2} 秒";
            }
            else if (runner != null)
            {
                var hits1 = runner.HitsInSegment(1);
                var hits2 = runner.HitsInSegment(2);
                if (hits1.HasValue || hits2.HasValue)
                    live = $"前回の到達数：前半 {(hits1.HasValue ? hits1.Value.ToString(CultureInfo.InvariantCulture) : "—")}　後半 {(hits2.HasValue ? hits2.Value.ToString(CultureInfo.InvariantCulture) : "—")}";
            }
            ShowText(reachLiveLabel, live);
            reachLiveLabel.EnableInClassList("el-live", reach.IsRunning);
            ShowText(reachMessageLabel, reach.Message);
        }

        void RefreshLimb(LimbChannel channel)
        {
            var config = channel.Config;
            // 実験モードでは、条件で決まる設定を変えるボタンを押せなくする
            bool locked = runner != null && runner.ConditionSettingsLocked;
            Show(limbLockNote, locked);
            foreach (var element in lockables) element.SetEnabled(!locked);
            if (session.HasLeftLimb)
            {
                rightButton.EnableInClassList(SelectedClass, channel.Side == LimbSide.Right);
                leftButton.EnableInClassList(SelectedClass, channel.Side == LimbSide.Left);
                leftButton.SetEnabled(session.TwoLimbs);
                SetText(twoLimbsButton, Key(session.TwoLimbs ? "2本目を隠す" : "2本目を出す", "T"));
            }
            limbSection.text = session.TwoLimbs ? $"追加肢（{channel.Label}を設定中）" : "追加肢";

            // 生やす位置
            var mount = channel.Mount;
            if (mount != null)
            {
                var current = mount.Current;
                foreach (var (button, point) in attachButtons) button.EnableInClassList(SelectedClass, point == current);
                SetText(attachState, mount.IsTransitioning ? "付け替え中" : session.TwoLimbs ? "左右とも" : "");
            }

            // 入力の部位（トラッカーが見つからない部位は赤）
            // 左の追加肢では左の同じ部位を出す
            var registry = session.Registry;
            bool leftSide = channel.Side == LimbSide.Left;
            foreach (var (button, site) in siteButtons)
            {
                var actual = BodySites.OnSide(site, leftSide);
                SetText(button, BodySiteNames.Japanese(actual));
                bool available = registry != null && SourceSelector.SelectInput(registry, "", actual) != null;
                button.EnableInClassList(MissingClass, !available);
                button.EnableInClassList(SelectedClass, actual == config.inputSite && string.IsNullOrEmpty(config.inputSourceId));
            }
            if (trackerListButton != null) SetText(trackerListButton, monitor.ListOpen ? "トラッカーの一覧を閉じる" : "トラッカーの一覧");
            ShowText(channelStatus, channel.IsInputValid ? "" : channel.StatusMessage);
            RefreshAssign(channel);

            // マッピングの型（部位を変えたらボタンを作り直す）
            var presets = MappingPresets.ForSite(session.MappingPresetList, config.inputSite);
            if (presetSite != config.inputSite)
            {
                presetSite = config.inputSite;
                presetRow.Clear();
                presetButtons.Clear();
                foreach (var preset in presets)
                {
                    var target = preset;
                    presetButtons.Add((Btn(presetRow, preset.displayName, () => session.SelectMappingPreset(target), true), preset));
                }
                if (presets.Count == 0) Text("この部位の型はありません", "el-muted", presetRow);
            }
            foreach (var (button, preset) in presetButtons)
            {
                button.EnableInClassList(SelectedClass, preset.id == config.mappingPresetId);
                button.SetEnabled(!locked);
            }
            var mapping = config.axisMapping;
            SetText(axesLabel, $"手先の右 ← {mapping.DescribeAxis(0)}　上 ← {mapping.DescribeAxis(1)}　前 ← {mapping.DescribeAxis(2)}");
            for (int axis = 0; axis < 3; axis++)
            {
                invertToggles[axis].SetValueWithoutNotify(mapping.IsInverted(axis));
                invertToggles[axis].SetEnabled(mapping[axis].IsUsed && !locked);
            }
            SetText(gainLabel, $"ゲイン {config.positionGain:F1}");

            bool hasForward = channel.Pipeline.BodyFrame.HasForward;
            SetText(forwardLabel, hasForward ? $"前の向き：{(channel.ForwardSource.Length > 0 ? channel.ForwardSource : "記録済み")}" : "前の向き：未記録");
            forwardLabel.EnableInClassList("el-caution", !hasForward);
            forwardLabel.EnableInClassList("el-ok", hasForward);
            autoForwardToggle?.SetValueWithoutNotify(session.AutoForwardFromSides);
            string forwardText = channel.ForwardMessage;
            if (!hasForward && forwardText.Length == 0)
                forwardText = session.AutoForwardFromSides
                    ? "左右の同じ部位にトラッカーを付けると、Re-center のときに前の向きを求めます（F で記録もできます）"
                    : "入力の部位を前へ出してから記録してください";
            ShowText(forwardMessage, forwardText);
            ShowText(limbLayoutWarning, session.LayoutWarning);
        }

        // 振ったトラッカーを、設定している追加肢の入力の部位に割り当てる。困ったときだけ案内とボタンを出す
        void RefreshAssign(LimbChannel channel)
        {
            var config = channel.Config;
            var registry = session.Registry;
            string siteName = BodySiteNames.Japanese(config.inputSite);
            string recent = session.RecentlyMovedTracker;
            ITrackedPoseSource tracker = null;
            if (recent != null && (registry == null || !registry.TryGet(recent, out tracker))) recent = null;

            string hint = "";
            bool showButton = false;
            if (recent != null && tracker.Site == config.inputSite)
            {
                hint = $"振ったトラッカー（{ShortId(recent)}）は{siteName}に割り当て済みです";
            }
            else if (recent != null)
            {
                showButton = true;
                SetText(assignButton, $"振ったトラッカー（{ShortId(recent)}、今は{BodySiteNames.Japanese(tracker.Site)}）を{siteName}に割り当てる");
            }
            else if (channel.InputId == null)
            {
                hint = $"{siteName}に付けたトラッカーを振ると、割り当てのボタンが出ます";
            }
            ShowText(assignHint, hint);
            Show(assignButton, showButton);
            ShowText(assignMessage, session.AssignMessage);
        }

        void RefreshDetail(LimbChannel channel)
        {
            SetText(inputLabel, $"入力：{session.DescribeSource(channel.InputId)}");
            SetText(referenceLabel, $"基準：{session.DescribeSource(channel.ReferenceId)}");
            var u = channel.Pipeline.LastDisplacement * 100f;
            bool edge = channel.Pipeline.AtWorkspaceBoundary;
            SetText(uLabel, $"手先への入力：右 {u.x,6:F1}　上 {u.y,6:F1}　前 {u.z,6:F1} cm" + (edge ? "　（手先が可動範囲の端）" : ""));
            uLabel.EnableInClassList("el-caution", edge);

            var values = channel.Pipeline.LastChannels;
            var mapping = channel.Config.axisMapping;
            bool hasRange = channel.HasChannelRange;
            for (int i = 0; i < InputChannelInfo.All.Length; i++)
            {
                var inputChannel = InputChannelInfo.All[i];
                string used = "";
                for (int axis = 0; axis < 3; axis++)
                    if (mapping[axis].IsUsed && mapping[axis].channel == inputChannel)
                        used = $"→ {HandAxisNames[axis]}" + (mapping.IsInverted(axis) ? "（反転）" : "");
                bool isUsed = used.Length > 0;
                SetText(channelCells[i, 1], LimbChannel.DisplayValue(values, inputChannel).ToString("+0.0;-0.0", CultureInfo.InvariantCulture));
                SetText(channelCells[i, 2], hasRange ? channel.ChannelMin(i).ToString("+0.0;-0.0", CultureInfo.InvariantCulture) : "");
                SetText(channelCells[i, 3], hasRange ? channel.ChannelMax(i).ToString("+0.0;-0.0", CultureInfo.InvariantCulture) : "");
                SetText(channelCells[i, 4], used);
                for (int c = 0; c < 5; c++) channelCells[i, c].EnableInClassList("el-used", isUsed);
            }
            var preset = MappingPresets.Find(session.MappingPresetList, channel.Config.mappingPresetId);
            ShowText(instructionLabel, preset != null && preset.instruction.Length > 0 ? $"動かし方：{preset.instruction}" : "");
            ShowText(leverLabel, mapping.UsesRotation
                ? $"回転は {mapping.leverLength * 100f:F0} cm の長さに換算（10° で {mapping.leverLength * 10f * Mathf.Deg2Rad * 100f:F1} cm）"
                : "");
            RefreshGrasp();
        }

        void RefreshGrasp()
        {
            var grasp = session.Grasp;
            if (grasp == null)
            {
                SetText(graspLabel, "把持の機能がありません");
                return;
            }
            var text = new StringBuilder();
            foreach (var channel in session.Channels)
            {
                if (!channel.Active) continue;
                var grasper = grasp.GrasperFor(channel);
                if (grasper == null) continue;
                string side = channel.Config.grasp.hand == ControllerHand.Left ? "左" : "右";
                if (text.Length > 0) text.Append('\n');
                text.Append($"{channel.Label}の追加肢：{side}トリガー {grasp.TriggerValue(channel):F2}{(grasper.Pressed ? "（掴む）" : "")}　{(grasper.Held != null ? grasper.Held.name : "—")}");
            }
            if (grasp.LeftHand != null || grasp.RightHand != null)
            {
                text.Append('\n');
                text.Append($"本来の手：左グリップ {grasp.GripValue(ControllerHand.Left):F2} {(grasp.LeftHand != null && grasp.LeftHand.Held != null ? grasp.LeftHand.Held.name : "—")}");
                text.Append($"　右グリップ {grasp.GripValue(ControllerHand.Right):F2} {(grasp.RightHand != null && grasp.RightHand.Held != null ? grasp.RightHand.Held.name : "—")}");
            }
            if (grasp.KeyPressed) text.Append("\nG キーで掴んでいます");
            SetText(graspLabel, text.ToString());
        }

        void RefreshRecord()
        {
            if (recorder == null || recordButton == null) return;
            if (recorder.IsRecording)
            {
                var elapsed = TimeSpan.FromSeconds(recorder.ElapsedSeconds);
                SetText(recordStatus, $"<color={DangerHex}>●</color>  記録中 {(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}　マーカー {recorder.MarkerCount}");
                SetText(recordFolder, $"保存先：{System.IO.Path.GetFileName(recorder.CurrentDirectory)}");
            }
            else
            {
                SetText(recordStatus, "記録していません");
                SetText(recordFolder, $"保存先：{recorder.RootDirectory}");
            }
            recordStatus.EnableInClassList("el-warn", !recorder.IsRecording && (runner == null || runner.IsExperimentMode));
            SetText(recordButton, Key(recorder.IsRecording ? "記録を停止" : "記録を開始", "L"));
            ShowText(recordMessage, recorder.Message);
        }

        void RefreshDisplay()
        {
            markerToggle?.SetValueWithoutNotify(session.ShowTargetMarker);
            if (mirror != null) mirrorToggle?.SetValueWithoutNotify(mirror.Visible);
            if (overlay != null) overlayToggle?.SetValueWithoutNotify(overlay.Show);
            if (spectator != null)
            {
                overlayHmdToggle?.SetValueWithoutNotify(spectator.OverlayInHmd);
                SetText(viewLabel, $"モニタの視点：{spectator.ViewName}");
            }
            if (notice != null && noticeLabel != null)
            {
                string where = notice.OnHmd ? "" : "（HMD がないため、モニタに表示）";
                SetText(noticeLabel, notice.CurrentText.Length > 0 ? $"表示中{where}：{notice.CurrentText}" : "表示していません");
            }
        }

        void RefreshReplay()
        {
            if (replayer == null || replaySection == null || !replaySection.value) return;
            var folders = replayer.Folders;
            string selected = replayer.SelectedFolder;
            SetText(replayFolderLabel, selected != null
                ? $"記録：{System.IO.Path.GetFileName(selected)}（新しい順に {replayer.SelectedFolderIndex + 1}/{folders.Count}）"
                : "再生できる記録がありません");
            var log = replayer.Log;
            string status;
            if (replayer.IsLoading) status = $"読み込み中 {replayer.LoadProgress * 100f:F0}%";
            else if (replayer.Error.Length > 0) status = replayer.Error;
            else if (log == null) status = "読み込んでいません";
            else
            {
                status = $"{(replayer.IsPlaying ? "再生中" : "一時停止")} {Clock(replayer.Position)} / {Clock(replayer.Duration)}（×{replayer.Speed.ToString("0.#", CultureInfo.InvariantCulture)}）";
                if (!log.HasSavedState) status += "\n古い形式の記録のため、Re-center の時刻に合わせた近似で再生します";
            }
            SetText(replayStatusLabel, status);
            replayStatusLabel.EnableInClassList("el-warn", replayer.Error.Length > 0);
            replayStatusLabel.EnableInClassList("el-live", replayer.IsPlaying);
            SetText(replayPlayButton, replayer.IsPlaying ? "一時停止" : "再生");
            replayPlayButton.SetEnabled(log != null);
            foreach (var (button, speed) in replaySpeedButtons) button.EnableInClassList(SelectedClass, Mathf.Approximately(replayer.Speed, speed));
            ShowText(replayErrorLabel, replayer.ErrorSamples > 0
                ? $"記録とのずれ：平均 {replayer.MeanErrorMm:F1} mm、最大 {replayer.MaxErrorMm:F1} mm"
                : "");
        }

        void RefreshPractice()
        {
            if (practice == null || practiceLabel == null) return;
            SetText(practiceLabel, $"押した回数 {practice.Hits}　直前 {practice.LastSeconds:F2} 秒　次：{practice.TargetLabel}　立方体を掴んだ回数 {practice.Grabs}");
        }
    }
}
