using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using F = SolidEdgeFramework;
using A = SolidEdgeAssembly;

namespace TianGongCadSuite {
    // 步骤 ②「标记 CAD 模型」专用工作台：
    //   · 面向「导入已有 Lineup → 标记 3D 模型 → 截图标箭头 → 导出」极简主流程；
    //   · 支持按「机构名称 / 状态 / 类别 / 关键词」快速筛选，自动过滤空白占位行；
    //   · 支持「贴边点选标记」模式：窗体自动贴靠屏幕右侧（390px 宽），把 75%+ 屏幕还给天工三维视口，
    //     在 CAD 中直接点模型即自动绑定当前行并跳下一条未标记项；
    //   · 支持「高亮已标模型」（一眼看出装配里哪些件已标/漏标）、「按型号自动匹配 3D」与冲突内联替换。
    public sealed class LineupModelMarkPanel : Panel {
        readonly F.Application app;
        readonly A.AssemblyDocument assembly;
        readonly Func<LineupProject> getProject;
        readonly Func<LineupModelCatalog> getCatalog;
        readonly Action<LineupProject, string, string> commitProject;
        readonly Action<LineupRecord> locateRecord;
        readonly Action<bool> toggleDockMode;
        readonly Action onGoNextStep;
        readonly Action onImportExcel;
        readonly Action onUndo;
        readonly Func<bool> canUndo;
        readonly Action<string, Color> showToast;
        readonly Action<string> reportStatus;

        LineupProject project;
        bool compactDock;
        bool syncingFilters;
        bool highlightAllActive;
        bool autoWatchOn = true;
        dynamic allHighlightSet;

        // 实时 CAD 选择监听
        readonly Timer watchTimer = new Timer { Interval = 220 };
        bool watchBusy;
        string watchFingerprint = "";
        string watchHandled = "";
        string conflictRecordId = "";
        LineupRecord pendingConflictCad;
        string islandSuggestSourceId = "";

        // 顶部摘要与主动作区
        readonly Panel headerBar = new Panel();
        readonly Label titleLabel = new Label();
        readonly SlimProgress progressBar = new SlimProgress();
        readonly FlowLayoutPanel actionFlow = new FlowLayoutPanel();
        readonly Button btnDockToggle;
        readonly Button btnAutoMatch;
        readonly Button btnHighlightAll;
        readonly Button btnSyncExcel;

        // 筛选区
        readonly Panel filterBar = new Panel();
        readonly ComboBox cmbMechanism = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };
        readonly Segmented segStatus = new Segmented("主器件", "未标记", "已标记", "含H/W");
        readonly ComboBox cmbCategory = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };
        readonly Panel searchHost = new Panel();
        readonly TextBox txtSearch = new TextBox { BorderStyle = BorderStyle.FixedSingle };
        readonly Button btnSearchClear;

        // 当前待标提示卡 + 内联动作
        readonly RoundBox targetCard = new RoundBox();
        readonly Label targetPrimaryLbl = new Label();
        readonly Label targetSubLbl = new Label();
        readonly Button btnWatchToggle;
        readonly Button btnBindNow;
        readonly Button btnSkipNext;
        readonly Button btnLocate;
        readonly Button btnUnbind;

        // 冲突内联提示条（支持「共用此模型 / 改绑到此行 / 跳到原行」，不弹打断式弹窗）
        readonly RoundBox conflictBar = new RoundBox();
        readonly Label conflictLbl = new Label();
        readonly Button btnConflictShare;
        readonly Button btnConflictReplace;
        readonly Button btnConflictJump;
        readonly Button btnConflictDismiss;

        // 同阀岛快捷共用提示条（绑定单片阀后自动提示一键共用给同阀岛其余未标阀片）
        readonly RoundBox islandBar = new RoundBox();
        readonly Label islandLbl = new Label();
        readonly Button btnIslandApply;
        readonly Button btnIslandDismiss;

        // 列表与右键菜单（无闪烁双缓冲列表）
        readonly SmoothListBox itemList = new SmoothListBox();
        readonly Label emptyLabel = new Label();
        readonly ContextMenuStrip rowMenu = Ui.Menu();
        readonly ToolTip tips = new ToolTip { AutoPopDelay = 10000, InitialDelay = 250 };

        // 贴边模式专用精简底栏
        readonly Panel dockFooter = new Panel();
        readonly Button btnDockUndo;
        readonly Button btnDockNext;

        sealed class MarkEntry {
            public LineupRecord Record;
            public string Number = "";
            public string Description = "";
            public string Model = "";
            public string Mechanism = "";
            public string Category = "";
            public string CadName = "";
            public bool IsBound;
            public int SharedCount;
            public string FullTooltip = "";
        }

        readonly List<MarkEntry> visibleEntries = new List<MarkEntry>();
        int lastHoverIdx = -1;

        public bool IsCompactDock { get { return compactDock; } }
        public int VisibleItemCount { get { return visibleEntries.Count; } }
        public string SelectedRecordId {
            get {
                var en = CurrentEntry();
                return en == null || en.Record == null ? "" : (en.Record.Id ?? "");
            }
        }
        public bool HighlightAllActive { get { return highlightAllActive; } }
        public bool AutoWatchEnabled {
            get { return autoWatchOn; }
            set {
                if (autoWatchOn == value) return;
                autoWatchOn = value;
                if (autoWatchOn) SeedCurrentCadSelection();
                UpdateWatchToggleVisual();
                UpdateWatchTimerState();
                UpdateTargetCard();
            }
        }
        internal bool HasConflictBannerForTest { get { return conflictBar.Visible; } }
        internal bool HasIslandBannerForTest { get { return islandBar.Visible; } }
        internal bool WatchToggleVisibleForTest { get { return btnWatchToggle.Visible; } }
        internal void SelectMechanismForTest(string mechanismName) {
            for (int i = 0; i < cmbMechanism.Items.Count; i++) {
                var ch = cmbMechanism.Items[i] as MechChoice;
                if (ch != null && string.Equals(ch.Name, mechanismName ?? "", StringComparison.OrdinalIgnoreCase)) {
                    cmbMechanism.SelectedIndex = i;
                    return;
                }
            }
        }
        internal void SelectStatusForTest(int statusIndex) {
            if (statusIndex >= 0 && statusIndex < 4) {
                segStatus.SelectedIndex = statusIndex;
                RebuildVisibleList(null);
            }
        }
        internal void SetSearchForTest(string query) { txtSearch.Text = query ?? ""; }
        internal void BindSelectedFromCadForTest() { BindSelectedFromCadManual(); }
        internal void PollCadSelectionForTest() { PollCadSelection(); }
        internal void UnbindSelectedForTest() { UnbindSelected(); }
        internal void ToggleHighlightAllForTest() { ToggleHighlightAllBound(); }
        internal void ResolveConflictReplaceForTest() { ResolveConflictByReplacing(); }
        internal void ResolveConflictShareForTest() { ResolveConflictBySharing(); }
        internal int ApplyBoundValveToIslandSiblingsForTest() { return ApplyCurrentValveToIslandSiblings(); }
        internal void RefreshHighlightAfterExternalChange() {
            UpdateDockUndoState();
            if (highlightAllActive) RefreshAllBoundHighlight();
        }
        public void FocusSearchBox() {
            if (txtSearch != null && txtSearch.Visible && txtSearch.CanFocus) {
                txtSearch.Focus();
                txtSearch.SelectAll();
            }
        }

        public LineupModelMarkPanel(
            F.Application host,
            A.AssemblyDocument doc,
            Func<LineupProject> getProjectFn,
            Func<LineupModelCatalog> getCatalogFn,
            Action<LineupProject, string, string> commitProjectFn,
            Action<LineupRecord> locateRecordFn,
            Action<bool> toggleDockModeFn,
            Action onGoNextStepFn,
            Action onImportExcelFn,
            Action onUndoFn,
            Action<string, Color> showToastFn,
            Action<string> reportStatusFn,
            Func<bool> canUndoFn = null) {

            app = host;
            assembly = doc;
            getProject = getProjectFn;
            getCatalog = getCatalogFn;
            commitProject = commitProjectFn;
            locateRecord = locateRecordFn;
            toggleDockMode = toggleDockModeFn;
            onGoNextStep = onGoNextStepFn;
            onImportExcel = onImportExcelFn;
            onUndo = onUndoFn;
            canUndo = canUndoFn;
            showToast = showToastFn;
            reportStatus = reportStatusFn;

            Dock = DockStyle.Fill;
            BackColor = Ui.Bg;
            Font = Ui.F9;

            btnDockToggle = Ui.Primary("贴边点选标记 CAD", 142, 32);
            btnAutoMatch = Ui.Secondary("按型号自动匹配 3D", 132, 32);
            btnHighlightAll = Ui.Secondary("高亮已标模型", 104, 32);
            btnSyncExcel = Ui.Small("导入 / 同步原表…");
            ((FlatButton)btnSyncExcel).SetFore(Ui.Accent);

            btnSearchClear = Ui.Small("×");
            ((FlatButton)btnSearchClear).SetFore(Ui.Muted);

            btnWatchToggle = Ui.Secondary("● 点选即绑", 96, 28);
            btnWatchToggle.Font = Ui.F8;
            btnBindNow = Ui.Primary("绑选中", 68, 28);
            btnBindNow.Font = Ui.F8;
            btnSkipNext = Ui.Secondary("跳过", 50, 28);
            btnSkipNext.Font = Ui.F8;
            ((FlatButton)btnSkipNext).SetFore(Ui.Text2);
            btnLocate = Ui.Secondary("定位", 50, 28);
            btnLocate.Font = Ui.F8;
            ((FlatButton)btnLocate).SetFore(Ui.Text2);
            btnUnbind = Ui.Secondary("解绑", 50, 28);
            btnUnbind.Font = Ui.F8;
            ((FlatButton)btnUnbind).SetFore(Ui.Bad);

            btnConflictShare = Ui.Primary("共用此模型", 88, 26);
            btnConflictShare.Font = Ui.F8;
            btnConflictReplace = Ui.Secondary("改绑到此行", 86, 26);
            btnConflictReplace.Font = Ui.F8;
            ((FlatButton)btnConflictReplace).SetFore(Ui.Warn);
            btnConflictJump = Ui.Secondary("跳原行", 62, 26);
            btnConflictJump.Font = Ui.F8;
            ((FlatButton)btnConflictJump).SetFore(Ui.Text2);
            btnConflictDismiss = Ui.Small("×");
            ((FlatButton)btnConflictDismiss).SetFore(Ui.Muted);

            btnIslandApply = Ui.Primary("同阀岛全部共用", 118, 26);
            btnIslandApply.Font = Ui.F8;
            btnIslandDismiss = Ui.Small("×");
            ((FlatButton)btnIslandDismiss).SetFore(Ui.Muted);

            btnDockUndo = Ui.Secondary("撤销", 64, 32);
            btnDockNext = Ui.Primary("完成标记，截图标箭头 →", 180, 34);

            BuildLayout();
            BuildContextMenu();

            watchTimer.Tick += (s, e) => PollCadSelection();
            VisibleChanged += (s, e) => {
                if (!Visible) {
                    watchTimer.Stop();
                    ClearAllBoundHighlight();
                } else {
                    UpdateWatchTimerState();
                }
            };

            Ui.EnableDoubleBuffer(this);
            Ui.EnableDoubleBuffer(itemList);
            SyncFromProject(null);
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                watchTimer.Stop();
                watchTimer.Dispose();
                ClearAllBoundHighlight();
                rowMenu.Dispose();
                tips.Dispose();
            }
            base.Dispose(disposing);
        }

        void BuildLayout() {
            // ---- 1. 顶部进度与主操作栏 ----
            headerBar.Dock = DockStyle.Top;
            headerBar.Height = Ui.S(52);
            headerBar.BackColor = Ui.Bg;
            headerBar.Padding = Ui.SPad(0, 4, 0, 6);

            var headLeft = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg };
            titleLabel.Dock = DockStyle.Top;
            titleLabel.Height = Ui.S(24);
            titleLabel.Font = Ui.F10B;
            titleLabel.ForeColor = Ui.Text;
            titleLabel.TextAlign = ContentAlignment.MiddleLeft;
            titleLabel.AutoEllipsis = true;
            titleLabel.Text = "标记 3D 模型";

            progressBar.Dock = DockStyle.Top;
            progressBar.Height = Ui.S(6);
            progressBar.Margin = Ui.SPad(0, 4, 0, 0);
            var progWrap = new Panel { Dock = DockStyle.Top, Height = Ui.S(12), Padding = Ui.SPad(0, 4, 16, 2), BackColor = Ui.Bg };
            progWrap.Controls.Add(progressBar);
            headLeft.Controls.Add(progWrap);
            headLeft.Controls.Add(titleLabel);

            actionFlow.Dock = DockStyle.Right;
            actionFlow.AutoSize = true;
            actionFlow.WrapContents = false;
            actionFlow.BackColor = Ui.Bg;
            actionFlow.Padding = Ui.SPad(6, 4, 0, 0);

            btnDockToggle.Margin = Ui.SPad(0, 0, 6, 0);
            btnAutoMatch.Margin = Ui.SPad(0, 0, 6, 0);
            btnHighlightAll.Margin = Ui.SPad(0, 0, 6, 0);
            btnSyncExcel.Margin = Ui.SPad(0, 2, 0, 0);

            btnDockToggle.Click += (s, e) => Try(() => { if (toggleDockMode != null) toggleDockMode(!compactDock); });
            btnAutoMatch.Click += (s, e) => Try(RunAutoMatchDialog);
            btnHighlightAll.Click += (s, e) => Try(ToggleHighlightAllBound);
            btnSyncExcel.Click += (s, e) => Try(() => { if (onImportExcel != null) { onImportExcel(); SyncFromProject(null); } });

            tips.SetToolTip(btnDockToggle, "将窗口收窄停靠到屏幕右侧，露出 75%+ 天工三维视口，边看模型边点选自动绑定");
            tips.SetToolTip(btnAutoMatch, "扫描当前装配并按型号/机构匹配未绑定的 Lineup 记录（弹窗确认后再写入，不盲目错绑）");
            tips.SetToolTip(btnHighlightAll, "在天工三维视口中一次性高亮当前筛选范围内所有已标记模型，直观检查是否漏标");
            tips.SetToolTip(btnSyncExcel, "导入或重新同步本地 / 加密 Lineup Excel（保留已标 3D 关联与位置图箭头）");

            actionFlow.Controls.AddRange(new Control[] { btnDockToggle, btnAutoMatch, btnHighlightAll, btnSyncExcel });
            headerBar.Controls.Add(headLeft);
            headerBar.Controls.Add(actionFlow);

            // ---- 2. 筛选栏（机构 + 状态 + 类别 + 搜索） ----
            filterBar.Dock = DockStyle.Top;
            filterBar.Height = Ui.S(40);
            filterBar.BackColor = Ui.Bg;
            filterBar.Padding = Ui.SPad(0, 2, 0, 6);

            cmbMechanism.Width = Ui.S(190);
            cmbMechanism.Font = Ui.F9;
            cmbMechanism.SelectedIndexChanged += (s, e) => { if (!syncingFilters) RebuildVisibleList(null); };

            segStatus.Height = Ui.S(30);
            segStatus.Width = Math.Max(Ui.S(220), segStatus.PreferredWidth + Ui.S(8));
            segStatus.SelectedIndex = 0;
            segStatus.SelectedIndexChanged += (s, e) => { if (!syncingFilters) RebuildVisibleList(null); };

            cmbCategory.Width = Ui.S(110);
            cmbCategory.Font = Ui.F9;
            cmbCategory.Items.AddRange(new object[] { "全部类别", "气缸", "普通传感器", "其他电气件", "阀片", "气缸传感器" });
            cmbCategory.SelectedIndex = 0;
            cmbCategory.SelectedIndexChanged += (s, e) => { if (!syncingFilters) RebuildVisibleList(null); };

            searchHost.Height = Ui.S(28);
            searchHost.Width = Ui.S(180);
            searchHost.BackColor = Ui.Bg;
            txtSearch.Dock = DockStyle.Fill;
            txtSearch.Font = Ui.F9;
            txtSearch.TextChanged += (s, e) => {
                btnSearchClear.Visible = txtSearch.Text.Length > 0;
                if (!syncingFilters) RebuildVisibleList(null);
            };
            btnSearchClear.Dock = DockStyle.Right;
            btnSearchClear.Width = Ui.S(24);
            btnSearchClear.Visible = false;
            btnSearchClear.Click += (s, e) => { txtSearch.Clear(); txtSearch.Focus(); };
            searchHost.Controls.Add(txtSearch);
            searchHost.Controls.Add(btnSearchClear);

            filterBar.Controls.AddRange(new Control[] { cmbMechanism, segStatus, cmbCategory, searchHost });
            filterBar.Resize += (s, e) => LayoutFilterBar();

            // ---- 3. 当前待标记提示卡 ----
            targetCard.Dock = DockStyle.Top;
            targetCard.Height = Ui.S(68);
            targetCard.Fill = Ui.AccentSoft;
            targetCard.Radius = Ui.S(8);
            targetCard.Padding = Ui.SPad(12, 8, 10, 8);

            var targetTextWrap = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
            targetPrimaryLbl.Dock = DockStyle.Top;
            targetPrimaryLbl.Height = Ui.S(24);
            targetPrimaryLbl.Font = Ui.F10B;
            targetPrimaryLbl.ForeColor = Ui.Accent;
            targetPrimaryLbl.BackColor = Color.Transparent;
            targetPrimaryLbl.TextAlign = ContentAlignment.MiddleLeft;
            targetPrimaryLbl.AutoEllipsis = true;

            targetSubLbl.Dock = DockStyle.Fill;
            targetSubLbl.Font = Ui.F8;
            targetSubLbl.ForeColor = Ui.Text2;
            targetSubLbl.BackColor = Color.Transparent;
            targetSubLbl.TextAlign = ContentAlignment.MiddleLeft;
            targetSubLbl.AutoEllipsis = true;

            targetTextWrap.Controls.Add(targetSubLbl);
            targetTextWrap.Controls.Add(targetPrimaryLbl);

            var targetBtns = new FlowLayoutPanel {
                Dock = DockStyle.Right, AutoSize = true, WrapContents = false, BackColor = Ui.AccentSoft, Padding = Ui.SPad(6, 10, 0, 0)
            };
            btnWatchToggle.Margin = Ui.SPad(0, 1, 5, 0);
            btnBindNow.Margin = Ui.SPad(0, 1, 4, 0);
            btnSkipNext.Margin = Ui.SPad(0, 1, 4, 0);
            btnLocate.Margin = Ui.SPad(0, 1, 4, 0);
            btnUnbind.Margin = Ui.SPad(0, 1, 0, 0);

            btnWatchToggle.Click += (s, e) => { AutoWatchEnabled = !AutoWatchEnabled; };
            tips.SetToolTip(btnWatchToggle, "切换「点选即绑 / 暂停」：需要点击隐藏外壳或检查模型时点此暂停（快捷键 P），避免误绑");
            btnBindNow.Click += (s, e) => Try(BindSelectedFromCadManual);
            btnSkipNext.Click += (s, e) => SelectNextUnbound(true);
            btnLocate.Click += (s, e) => Try(LocateSelectedInCad);
            btnUnbind.Click += (s, e) => Try(UnbindSelected);

            targetBtns.Controls.AddRange(new Control[] { btnWatchToggle, btnBindNow, btnSkipNext, btnLocate, btnUnbind });
            targetCard.Controls.Add(targetTextWrap);
            targetCard.Controls.Add(targetBtns);
            targetCard.Tag = targetBtns;
            targetCard.Resize += (s, e) => LayoutTargetCard();
            UpdateWatchToggleVisual();

            var cardGap = new Panel { Dock = DockStyle.Top, Height = Ui.S(6), BackColor = Ui.Bg };

            // ---- 4. 冲突内联提示条（默认隐藏；窄屏自动双行防止文字被按钮挤没） ----
            conflictBar.Dock = DockStyle.Top;
            conflictBar.Height = Ui.S(40);
            conflictBar.Fill = Ui.WarnSoft;
            conflictBar.Radius = Ui.S(7);
            conflictBar.Padding = Ui.SPad(10, 4, 8, 4);
            conflictBar.Visible = false;

            conflictLbl.Dock = DockStyle.Fill;
            conflictLbl.Font = Ui.F8;
            conflictLbl.ForeColor = Ui.Warn;
            conflictLbl.BackColor = Color.Transparent;
            conflictLbl.TextAlign = ContentAlignment.MiddleLeft;
            conflictLbl.AutoEllipsis = true;

            var confBtns = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, BackColor = Ui.WarnSoft, Padding = Ui.SPad(4, 2, 0, 0) };
            btnConflictShare.Margin = Ui.SPad(0, 0, 4, 0);
            btnConflictReplace.Margin = Ui.SPad(0, 0, 4, 0);
            btnConflictJump.Margin = Ui.SPad(0, 0, 4, 0);
            btnConflictDismiss.Margin = Ui.SPad(0, 0, 0, 0);
            tips.SetToolTip(btnConflictShare, "将同一 3D 模型同时绑定给当前行（不解绑原行；适用于同阀岛多片电磁阀、组合件等，截图时自动错开箭头）");
            tips.SetToolTip(btnConflictReplace, "解除原行的 3D 绑定，改为绑定到当前行");
            btnConflictShare.Click += (s, e) => Try(ResolveConflictBySharing);
            btnConflictReplace.Click += (s, e) => Try(ResolveConflictByReplacing);
            btnConflictJump.Click += (s, e) => Try(JumpToConflictRecord);
            btnConflictDismiss.Click += (s, e) => {
                ClearConflictBanner();
                try { if (assembly != null) assembly.SelectSet.RemoveAll(); } catch { }
                watchFingerprint = "";
                watchHandled = "";
            };
            confBtns.Controls.AddRange(new Control[] { btnConflictShare, btnConflictReplace, btnConflictJump, btnConflictDismiss });
            conflictBar.Controls.Add(conflictLbl);
            conflictBar.Controls.Add(confBtns);
            conflictBar.Tag = confBtns;
            conflictBar.Resize += (s, e) => LayoutConflictBar();

            // ---- 4b. 同阀岛快捷共用提示条（绑定单片阀后自动出现，一键套用到同阀岛其余未标阀片） ----
            islandBar.Dock = DockStyle.Top;
            islandBar.Height = Ui.S(38);
            islandBar.Fill = Ui.OkSoft;
            islandBar.Radius = Ui.S(7);
            islandBar.Padding = Ui.SPad(10, 4, 8, 4);
            islandBar.Visible = false;

            islandLbl.Dock = DockStyle.Fill;
            islandLbl.Font = Ui.F8;
            islandLbl.ForeColor = Ui.Ok;
            islandLbl.BackColor = Color.Transparent;
            islandLbl.TextAlign = ContentAlignment.MiddleLeft;
            islandLbl.AutoEllipsis = true;

            var islBtns = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, BackColor = Ui.OkSoft, Padding = Ui.SPad(4, 2, 0, 0) };
            btnIslandApply.Margin = Ui.SPad(0, 0, 4, 0);
            btnIslandDismiss.Margin = Ui.SPad(0, 0, 0, 0);
            btnIslandApply.Click += (s, e) => Try(() => ApplyCurrentValveToIslandSiblings());
            btnIslandDismiss.Click += (s, e) => ClearIslandBanner();
            islBtns.Controls.AddRange(new Control[] { btnIslandApply, btnIslandDismiss });
            islandBar.Controls.Add(islandLbl);
            islandBar.Controls.Add(islBtns);
            islandBar.Tag = islBtns;
            islandBar.Resize += (s, e) => LayoutIslandBar();

            // ---- 5. 列表主区域 ----
            var listHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(1) };
            listHost.Paint += (s, e) => { using (var p = new Pen(Ui.Line)) e.Graphics.DrawRectangle(p, 0, 0, listHost.Width - 1, listHost.Height - 1); };

            itemList.Dock = DockStyle.Fill;
            itemList.BorderStyle = BorderStyle.None;
            itemList.BackColor = Color.White;
            itemList.DrawMode = DrawMode.OwnerDrawFixed;
            itemList.ItemHeight = Ui.S(48);
            itemList.IntegralHeight = false;
            itemList.DrawItem += DrawItemRow;
            itemList.SelectedIndexChanged += (s, e) => {
                ClearConflictBanner();
                UpdateTargetCard();
            };
            itemList.DoubleClick += (s, e) => Try(OnListDoubleClick);
            itemList.MouseUp += (s, e) => {
                if (e.Button != MouseButtons.Right) return;
                int idx = itemList.IndexFromPoint(e.Location);
                if (idx >= 0 && idx < itemList.Items.Count) {
                    itemList.SelectedIndex = idx;
                    rowMenu.Show(itemList, e.Location);
                }
            };
            itemList.MouseMove += (s, e) => {
                int idx = itemList.IndexFromPoint(e.Location);
                if (idx == lastHoverIdx) return;
                lastHoverIdx = idx;
                if (idx >= 0 && idx < visibleEntries.Count) tips.SetToolTip(itemList, visibleEntries[idx].FullTooltip);
                else tips.SetToolTip(itemList, "");
            };
            itemList.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Try(OnListEnterKey); }
                else if (e.KeyCode == Keys.Space) { e.SuppressKeyPress = true; SelectNextUnbound(true); }
                else if (e.KeyCode == Keys.P && !e.Control && !e.Alt) { e.SuppressKeyPress = true; AutoWatchEnabled = !AutoWatchEnabled; }
                else if (e.KeyCode == Keys.Delete) { e.SuppressKeyPress = true; Try(UnbindSelected); }
            };

            emptyLabel.Dock = DockStyle.Fill;
            emptyLabel.TextAlign = ContentAlignment.MiddleCenter;
            emptyLabel.ForeColor = Ui.Muted;
            emptyLabel.Font = Ui.F9;
            emptyLabel.BackColor = Color.White;
            emptyLabel.Visible = false;

            listHost.Controls.Add(itemList);
            listHost.Controls.Add(emptyLabel);

            // ---- 6. 贴边模式专用底栏（仅在 compactDock 时显示） ----
            dockFooter.Dock = DockStyle.Bottom;
            dockFooter.Height = Ui.S(46);
            dockFooter.BackColor = Ui.Bg;
            dockFooter.Padding = Ui.SPad(0, 6, 0, 2);
            dockFooter.Visible = false;
            dockFooter.Paint += (s, e) => { using (var p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, 0, 0, dockFooter.Width, 0); };

            btnDockUndo.Dock = DockStyle.Left;
            btnDockUndo.Click += (s, e) => Try(() => { if (onUndo != null) onUndo(); });
            btnDockNext.Dock = DockStyle.Right;
            btnDockNext.Click += (s, e) => Try(() => { if (onGoNextStep != null) onGoNextStep(); });
            dockFooter.Controls.Add(btnDockUndo);
            dockFooter.Controls.Add(btnDockNext);

            Controls.Add(listHost);
            Controls.Add(islandBar);
            Controls.Add(conflictBar);
            Controls.Add(cardGap);
            Controls.Add(targetCard);
            Controls.Add(filterBar);
            Controls.Add(headerBar);
            Controls.Add(dockFooter);

            LayoutFilterBar();
            LayoutTargetCard();
            LayoutConflictBar();
            LayoutIslandBar();
        }

        void BuildContextMenu() {
            Action<string, Action, string> add = (t, act, tone) => {
                var mi = new ToolStripMenuItem(t);
                if (!string.IsNullOrEmpty(tone)) mi.Tag = tone;
                mi.Click += (s, e) => Try(act);
                rowMenu.Items.Add(mi);
            };
            add("绑定 CAD 当前选中模型到此行", BindSelectedFromCadManual, "accent");
            add("套用此阀片 3D 到同阀岛其余未标阀片", () => ApplyCurrentValveToIslandSiblings(), null);
            add("在 CAD 中定位并缩放此模型", LocateSelectedInCad, null);
            add("跳到下一条未标记项", () => SelectNextUnbound(true), null);
            rowMenu.Items.Add(new ToolStripSeparator());
            add("切换暂停 / 恢复「点选即绑」(P)", () => { AutoWatchEnabled = !AutoWatchEnabled; }, null);
            add("切换高亮所有已标模型", ToggleHighlightAllBound, null);
            add("解除此行 3D 绑定", UnbindSelected, "danger");
            Ui.StyleMenu(rowMenu);
        }

        public void SetCompactDock(bool compact) {
            if (compactDock == compact) return;
            compactDock = compact;
            btnDockToggle.Text = compact ? "恢复全宽" : "贴边点选标记 CAD";
            Ui.FitButton(btnDockToggle);
            btnAutoMatch.Visible = !compact;
            btnSyncExcel.Visible = !compact;
            dockFooter.Visible = compact;
            if (compact) {
                autoWatchOn = true;
                SeedCurrentCadSelection();
                UpdateWatchToggleVisual();
            }
            UpdateProgressHeader();
            UpdateHighlightButtonVisual();
            UpdateDockUndoState();
            UpdateWatchTimerState();
            LayoutFilterBar();
            LayoutTargetCard();
            LayoutConflictBar();
            LayoutIslandBar();
            UpdateTargetCard();
            itemList.Invalidate();
        }

        void UpdateWatchToggleVisual() {
            if (compactDock) btnWatchToggle.Text = autoWatchOn ? "● 即绑" : "⏸ 暂停";
            else btnWatchToggle.Text = autoWatchOn ? "● 点选即绑" : "⏸ 已暂停";
            var fb = btnWatchToggle as FlatButton;
            if (fb != null) {
                if (autoWatchOn) fb.SetPalette(Color.White, Ui.Accent, Ui.AccentRing);
                else fb.SetPalette(Ui.WarnSoft, Ui.Warn, Color.FromArgb(0xF5, 0x9E, 0x0B));
            }
            Ui.FitButton(btnWatchToggle);
        }

        void UpdateDockUndoState() {
            if (btnDockUndo != null && canUndo != null) btnDockUndo.Enabled = canUndo();
        }

        void LayoutConflictBar() {
            var btns = conflictBar.Tag as FlowLayoutPanel;
            if (btns == null) return;
            if (compactDock || conflictBar.ClientSize.Width < Ui.S(620)) {
                conflictLbl.Dock = DockStyle.Top;
                conflictLbl.Height = Ui.S(20);
                btns.Dock = DockStyle.Bottom;
                btns.Height = Ui.S(30);
                btns.Padding = Ui.SPad(0, 2, 0, 0);
                conflictBar.Height = Ui.S(58);
            } else {
                conflictLbl.Dock = DockStyle.Fill;
                btns.Dock = DockStyle.Right;
                btns.Padding = Ui.SPad(4, 2, 0, 0);
                conflictBar.Height = Ui.S(40);
            }
        }

        void LayoutIslandBar() {
            var btns = islandBar.Tag as FlowLayoutPanel;
            if (btns == null) return;
            if (compactDock || islandBar.ClientSize.Width < Ui.S(520)) {
                islandLbl.Dock = DockStyle.Top;
                islandLbl.Height = Ui.S(20);
                btns.Dock = DockStyle.Bottom;
                btns.Height = Ui.S(30);
                btns.Padding = Ui.SPad(0, 2, 0, 0);
                islandBar.Height = Ui.S(58);
            } else {
                islandLbl.Dock = DockStyle.Fill;
                btns.Dock = DockStyle.Right;
                btns.Padding = Ui.SPad(4, 2, 0, 0);
                islandBar.Height = Ui.S(38);
            }
        }

        void LayoutFilterBar() {
            int w = filterBar.ClientSize.Width;
            if (w <= 0) return;
            if (compactDock || w < Ui.S(640)) {
                // 窄/贴边双行紧凑布局
                int row1H = Ui.S(30);
                int gap = Ui.S(6);
                int halfW = Math.Max(Ui.S(110), (w - gap) / 2);
                cmbMechanism.SetBounds(0, Ui.S(2), halfW, Ui.S(26));
                searchHost.SetBounds(halfW + gap, Ui.S(2), Math.Max(Ui.S(100), w - halfW - gap), Ui.S(26));
                int segW = Math.Min(w, Math.Max(Ui.S(200), w - Ui.S(98)));
                segStatus.SetBounds(0, row1H + Ui.S(4), segW, Ui.S(28));
                cmbCategory.SetBounds(segW + gap, row1H + Ui.S(5), Math.Max(Ui.S(80), w - segW - gap), Ui.S(26));
                filterBar.Height = row1H + Ui.S(38);
            } else {
                // 全宽单行清爽布局
                int gap = Ui.S(8);
                int mechW = Math.Min(Ui.S(210), Math.Max(Ui.S(145), w / 5));
                int segW = Math.Max(Ui.S(230), segStatus.PreferredWidth + Ui.S(8));
                int catW = Ui.S(108);
                int srchW = Math.Max(Ui.S(120), w - mechW - segW - catW - gap * 3);
                cmbMechanism.SetBounds(0, Ui.S(4), mechW, Ui.S(26));
                segStatus.SetBounds(mechW + gap, Ui.S(2), segW, Ui.S(30));
                cmbCategory.SetBounds(mechW + gap + segW + gap, Ui.S(4), catW, Ui.S(26));
                searchHost.SetBounds(mechW + gap + segW + gap + catW + gap, Ui.S(4), srchW, Ui.S(26));
                filterBar.Height = Ui.S(38);
            }
        }

        void LayoutTargetCard() {
            var btns = targetCard.Tag as FlowLayoutPanel;
            if (btns == null) return;
            btnWatchToggle.Visible = app != null && assembly != null;
            UpdateWatchToggleVisual();
            bool narrow = compactDock || targetCard.ClientSize.Width < Ui.S(680);
            int gap = Ui.S(narrow ? 3 : 4);
            btnWatchToggle.Margin = new Padding(0, Ui.S(1), gap, 0);
            btnBindNow.Margin = new Padding(0, Ui.S(1), gap, 0);
            btnSkipNext.Margin = new Padding(0, Ui.S(1), gap, 0);
            btnLocate.Margin = new Padding(0, Ui.S(1), gap, 0);
            btnUnbind.Margin = new Padding(0, Ui.S(1), 0, 0);
            btnBindNow.Width = Ui.S(narrow ? 58 : 68);
            btnSkipNext.Width = Ui.S(narrow ? 44 : 50);
            btnLocate.Width = Ui.S(narrow ? 44 : 50);
            btnUnbind.Width = Ui.S(narrow ? 44 : 50);
            if (narrow) {
                btns.Dock = DockStyle.Bottom;
                btns.Height = Ui.S(32);
                btns.Padding = Ui.SPad(0, 4, 0, 0);
                targetCard.Height = Ui.S(92);
            } else {
                btns.Dock = DockStyle.Right;
                btns.Padding = Ui.SPad(6, 10, 0, 0);
                targetCard.Height = Ui.S(64);
            }
        }

        public void SyncFromProject(string selectId) {
            var latest = getProject != null ? getProject() : null;
            if (latest == null) return;
            project = LineupEntry.Clone(latest);
            ClearConflictBanner();
            ValidateIslandBanner();
            if (string.IsNullOrEmpty(selectId)) selectId = SelectedRecordId;
            RebuildMechanismDropdown();
            RebuildVisibleList(selectId);
            UpdateProgressHeader();
            UpdateDockUndoState();
            UpdateWatchTimerState();
        }

        void ValidateIslandBanner() {
            if (!islandBar.Visible) return;
            if (string.IsNullOrEmpty(islandSuggestSourceId) || project == null || project.Records == null) {
                ClearIslandBanner();
                return;
            }
            var src = project.Records.FirstOrDefault(r => r != null && r.Id == islandSuggestSourceId && !string.IsNullOrEmpty(r.ReferenceKey));
            if (src == null) {
                ClearIslandBanner();
                return;
            }
            var sibs = LineupWorkflowOps.FindSiblingIslandValves(project, src, true);
            if (sibs.Count == 0) {
                ClearIslandBanner();
            } else {
                string key = LineupNumbering.IslandKey(src.Number);
                islandLbl.Text = "阀岛 " + key + " 还有 " + sibs.Count + " 个未标阀片，可一键共用刚选中的阀岛 3D 模型";
                btnIslandApply.Text = "一键共用 (" + sibs.Count + "个)";
                Ui.FitButton(btnIslandApply);
            }
        }

        bool MaybeAutoPauseWhenAllPrimaryBound(LineupProject updated) {
            if (!autoWatchOn || updated == null || updated.Records == null) return false;
            int primTotal = 0, primUnbound = 0;
            foreach (var r in updated.Records) {
                if (!LineupWorkflowOps.IsPrimaryMarkable(updated, r)) continue;
                primTotal++;
                if (string.IsNullOrEmpty(r.ReferenceKey)) primUnbound++;
            }
            if (primTotal > 0 && primUnbound == 0) {
                AutoWatchEnabled = false;
                return true;
            }
            return false;
        }

        void RebuildMechanismDropdown() {
            syncingFilters = true;
            try {
                string prevMech = SelectedMechanismFilter();
                cmbMechanism.Items.Clear();
                var stats = LineupWorkflowOps.ListMechanisms(project);
                int totalPrim = stats.Sum(s => s.PrimaryTotalCount);
                int boundPrim = stats.Sum(s => s.PrimaryBoundCount);
                cmbMechanism.Items.Add(new MechChoice { Name = "", Display = "全部机构 (" + boundPrim + "/" + totalPrim + ")" });
                int selIdx = 0;
                foreach (var st in stats) {
                    var ch = new MechChoice {
                        Name = st.Name,
                        Display = st.Name + " (" + st.PrimaryBoundCount + "/" + st.PrimaryTotalCount + ")"
                    };
                    int idx = cmbMechanism.Items.Add(ch);
                    if (!string.IsNullOrEmpty(prevMech) && string.Equals(st.Name, prevMech, StringComparison.OrdinalIgnoreCase)) selIdx = idx;
                }
                cmbMechanism.SelectedIndex = selIdx;
            } finally {
                syncingFilters = false;
            }
        }

        sealed class MechChoice {
            public string Name = "";
            public string Display = "";
            public override string ToString() { return Display; }
        }

        string SelectedMechanismFilter() {
            var ch = cmbMechanism.SelectedItem as MechChoice;
            return ch == null ? "" : (ch.Name ?? "");
        }

        void RebuildVisibleList(string preserveId) {
            visibleEntries.Clear();
            string mechFilter = SelectedMechanismFilter();
            int statusMode = segStatus.SelectedIndex; // 0=主器件, 1=未标记, 2=已标记, 3=含H/W全部
            string catFilter = cmbCategory.SelectedIndex <= 0 ? "" : Convert.ToString(cmbCategory.SelectedItem);
            string q = (txtSearch.Text ?? "").Trim();

            if (project != null && project.Records != null) {
                var keyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var recAll in project.Records) {
                    if (recAll == null || string.IsNullOrEmpty(recAll.ReferenceKey)) continue;
                    int cnt;
                    keyCounts.TryGetValue(recAll.ReferenceKey, out cnt);
                    keyCounts[recAll.ReferenceKey] = cnt + 1;
                }
                foreach (var r in project.Records) {
                    bool includeHw = statusMode == 3 || catFilter == "气缸传感器";
                    if (includeHw) {
                        if (!LineupWorkflowOps.IsMarkableRecord(r, true)) continue;
                    } else {
                        if (!LineupWorkflowOps.IsPrimaryMarkable(project, r)) continue;
                    }
                    string cat = LineupTableData.Category(r.Category);
                    if (catFilter.Length > 0 && cat != catFilter) continue;
                    bool bound = !string.IsNullOrEmpty(r.ReferenceKey);
                    if (statusMode == 1 && bound) continue;
                    if (statusMode == 2 && !bound) continue;

                    string mech = LineupWorkflowOps.RecordMechanism(r);
                    if (mech.Length == 0) mech = "未分机构";
                    if (mechFilter.Length > 0 && !string.Equals(mech, mechFilter, StringComparison.OrdinalIgnoreCase)) continue;

                    if (q.Length > 0) {
                        var cyl = LineupWorkflowOps.ResolveParentCylinder(project, r);
                        string hay = (r.Number ?? "") + " " + (r.Description ?? "") + " " + (r.Model ?? "") + " " + mech + " " + cat
                            + (cyl == null ? "" : (" " + (cyl.Number ?? "") + " " + (cyl.Description ?? "")));
                        if (hay.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    }

                    string cadName = "";
                    int sharedCnt = 0;
                    if (bound) {
                        keyCounts.TryGetValue(r.ReferenceKey, out sharedCnt);
                        if (r.InstancePath != null && r.InstancePath.Length > 0) cadName = r.InstancePath[r.InstancePath.Length - 1];
                        else if (!string.IsNullOrEmpty(r.SourceFile)) cadName = Path.GetFileNameWithoutExtension(r.SourceFile);
                        else cadName = "已绑定 3D";
                    }

                    visibleEntries.Add(new MarkEntry {
                        Record = r,
                        Number = (r.Number ?? "").Trim(),
                        Description = (r.Description ?? "").Trim(),
                        Model = (r.Model ?? "").Trim(),
                        Mechanism = mech,
                        Category = cat,
                        CadName = cadName,
                        IsBound = bound,
                        SharedCount = sharedCnt,
                        FullTooltip = LineupWorkflowOps.FormatRecordLabel(project, r, true)
                            + (mech.Length > 0 ? "\n机构：" + mech : "")
                            + (bound ? ("\n已绑 3D：" + string.Join(" / ", r.InstancePath ?? new string[0]) + (sharedCnt > 1 ? ("（共 " + sharedCnt + " 项共用此模型）") : "")) : "\n尚未标记 3D 模型")
                    });
                }
            }

            itemList.BeginUpdate();
            itemList.Items.Clear();
            foreach (var en in visibleEntries) itemList.Items.Add(en);
            itemList.EndUpdate();

            bool hasAnyRecord = project != null && project.Records != null && project.Records.Any(r => LineupWorkflowOps.IsMarkableRecord(r, true));
            bool empty = visibleEntries.Count == 0;
            emptyLabel.Visible = empty;
            itemList.Visible = !empty;
            if (empty) {
                emptyLabel.Text = !hasAnyRecord
                    ? "当前还没有 Lineup 清单数据，请先在「① 导入清单」导入本地 / 加密表格。"
                    : (statusMode == 1 ? "✓ 当前筛选范围内所有器件均已标记完成！可直接点右下角「下一步：截图标箭头 →」。" : "当前筛选条件下没有匹配的器件，试试切换机构或清空搜索词。");
            } else {
                int selIdx = -1;
                if (!string.IsNullOrEmpty(preserveId)) {
                    for (int i = 0; i < visibleEntries.Count; i++) {
                        if (visibleEntries[i].Record.Id == preserveId) { selIdx = i; break; }
                    }
                }
                if (selIdx < 0) {
                    for (int i = 0; i < visibleEntries.Count; i++) {
                        if (!visibleEntries[i].IsBound) { selIdx = i; break; }
                    }
                }
                if (selIdx < 0) selIdx = 0;
                itemList.SelectedIndex = selIdx;
            }
            UpdateTargetCard();
        }

        void UpdateProgressHeader() {
            if (project == null || project.Records == null) return;
            var primary = project.Records.Where(r => LineupWorkflowOps.IsPrimaryMarkable(project, r)).ToList();
            int primTotal = primary.Count;
            int primBound = primary.Count(r => !string.IsNullOrEmpty(r.ReferenceKey));
            int allBound = project.Records.Count(r => LineupWorkflowOps.IsMarkableRecord(r, true) && !string.IsNullOrEmpty(r.ReferenceKey));
            int hwCount = project.Records.Count(r => LineupTableData.Category(r.Category) == "气缸传感器" && !string.IsNullOrWhiteSpace(r.Number) && LineupWorkflowOps.ResolveParentCylinder(project, r) != null);

            titleLabel.Text = compactDock
                ? ("已标 " + primBound + "/" + primTotal)
                : ("标记 CAD 模型 · 主器件已标 " + primBound + " / " + primTotal
                    + (allBound > primBound ? "（总已标 " + allBound + "）" : "")
                    + (hwCount > 0 ? "  ·  " + hwCount + " 条气缸 H/W 磁开截图时将自动跟随气缸生成箭头" : ""));

            progressBar.Maximum = Math.Max(1, primTotal);
            progressBar.Value = Math.Min(progressBar.Maximum, primBound);

            bool hasCad = app != null && assembly != null;
            btnDockToggle.Enabled = hasCad;
            btnAutoMatch.Enabled = hasCad && primTotal > 0;
            btnHighlightAll.Enabled = hasCad && allBound > 0;
            if (reportStatus != null) {
                reportStatus("标记 3D 模型 · 已标 " + primBound + "/" + primTotal + " 项主器件");
            }
        }

        MarkEntry CurrentEntry() {
            return itemList.SelectedItem as MarkEntry;
        }

        void UpdateTargetCard() {
            var en = CurrentEntry();
            bool hasCad = app != null && assembly != null;
            btnBindNow.Enabled = hasCad && en != null;
            btnSkipNext.Enabled = visibleEntries.Count > 1;
            btnLocate.Enabled = hasCad && en != null && en.IsBound;
            btnUnbind.Enabled = en != null && en.IsBound;

            if (en == null) {
                targetCard.Fill = Ui.Rail;
                var btnsNull = targetCard.Tag as FlowLayoutPanel;
                if (btnsNull != null) btnsNull.BackColor = targetCard.Fill;
                targetPrimaryLbl.ForeColor = Ui.Text2;
                targetPrimaryLbl.Text = "暂无待标记器件";
                targetSubLbl.Text = "请先导入 Lineup 表格，或切换上方机构/状态筛选条件。";
                targetCard.Invalidate();
                return;
            }

            if (en.IsBound) {
                targetCard.Fill = Ui.OkSoft;
                targetPrimaryLbl.ForeColor = Ui.Ok;
                targetPrimaryLbl.Text = "✓ 已标记：" + en.Number + (en.Description.Length > 0 ? " · " + en.Description : "");
                string sharedTip = en.SharedCount > 1 ? ("（" + en.SharedCount + "项共用）") : "";
                targetSubLbl.Text = "已关联 3D：" + en.CadName + sharedTip
                    + (hasCad ? (autoWatchOn ? "  |  重选零件可改绑，双击列表项可定位" : "  |  点选已暂停（可自由隐藏外壳/查看），点「定位」核对") : "");
            } else {
                targetCard.Fill = autoWatchOn ? Ui.AccentSoft : Ui.WarnSoft;
                targetPrimaryLbl.ForeColor = autoWatchOn ? Ui.Accent : Ui.Warn;
                targetPrimaryLbl.Text = (autoWatchOn ? "▶ 待标记：" : "⏸ 待标记：") + en.Number + (en.Description.Length > 0 ? " · " + en.Description : "");
                string meta = (en.Model.Length > 0 ? "型号 " + en.Model + " · " : "") + en.Mechanism;
                targetSubLbl.Text = hasCad
                    ? (autoWatchOn
                        ? (meta + "  ——  在 CAD 直接点击模型即自动绑定并跳下一条（需隐藏外壳请点「● 点选即绑」暂停）")
                        : (meta + "  ——  已暂停自动绑定：可自由隐藏遮挡外壳，选好模型后点「绑选中」或恢复点选"))
                    : (meta + "（离线模式）");
            }
            var btnsRef = targetCard.Tag as FlowLayoutPanel;
            if (btnsRef != null) btnsRef.BackColor = targetCard.Fill;
            targetCard.Invalidate();
        }

        void DrawItemRow(object sender, DrawItemEventArgs e) {
            if (e.Index < 0 || e.Index >= itemList.Items.Count) return;
            var g = e.Graphics;
            var en = (MarkEntry)itemList.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            var outer = e.Bounds;

            g.FillRectangle(Ui.CachedBrush(Color.White), outer);
            var card = new Rectangle(outer.X + Ui.S(4), outer.Y + Ui.S(2), outer.Width - Ui.S(8), outer.Height - Ui.S(4));
            if (selected) {
                Ui.FillRound(g, card, Ui.S(7), Ui.AccentSoft);
                Ui.DrawRound(g, card, Ui.S(7), Ui.AccentRing, 1);
            } else if (e.Index % 2 == 1) {
                Ui.FillRound(g, card, Ui.S(6), Color.FromArgb(0xFA, 0xFA, 0xFC));
            }

            // 状态圆标
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int ds = Ui.S(18);
            int cx = card.X + Ui.S(10), cy = card.Y + (card.Height - ds) / 2;
            var circle = new Rectangle(cx, cy, ds, ds);
            if (en.IsBound) {
                g.FillEllipse(Ui.CachedBrush(Ui.OkSoft), circle);
                Ui.DrawCheck(g, Rectangle.Inflate(circle, -Ui.S(4), -Ui.S(4)), Ui.Ok, 1.8f);
            } else {
                g.FillEllipse(Ui.CachedBrush(Ui.WarnSoft), circle);
                int dot = Ui.S(7);
                g.FillEllipse(Ui.CachedBrush(Color.FromArgb(0xD9, 0x77, 0x06)), cx + (ds - dot) / 2, cy + (ds - dot) / 2, dot, dot);
            }
            g.SmoothingMode = SmoothingMode.Default;

            int tx = cx + ds + Ui.S(10);
            int rightColW = compactDock || card.Width < Ui.S(520) ? Ui.S(92) : Ui.S(240);
            int mainW = Math.Max(Ui.S(80), card.Right - tx - rightColW - Ui.S(10));

            string line1 = en.Number + (en.Description.Length > 0 ? "  " + en.Description : "");
            string line2 = (en.Model.Length > 0 ? en.Model + "  ·  " : "") + en.Category + (en.Mechanism.Length > 0 ? "  ·  " + en.Mechanism : "");

            TextRenderer.DrawText(g, line1, selected ? Ui.F9B : Ui.F9,
                new Rectangle(tx, card.Y + Ui.S(4), mainW, Ui.S(20)),
                selected ? Ui.Accent : Ui.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            TextRenderer.DrawText(g, line2, Ui.F8,
                new Rectangle(tx, card.Y + Ui.S(24), mainW, Ui.S(18)),
                Ui.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            // 右侧显示 3D 绑定状态（共用模型附带 ×N 标注）
            var rightRect = new Rectangle(card.Right - rightColW - Ui.S(8), card.Y + Ui.S(4), rightColW, card.Height - Ui.S(8));
            string badge = en.IsBound
                ? ("✓ " + en.CadName + (en.SharedCount > 1 ? (" (×" + en.SharedCount + ")") : ""))
                : "待标记";
            TextRenderer.DrawText(g, badge, Ui.F8, rightRect,
                en.IsBound ? Ui.Ok : Ui.Faint,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        // ==================== CAD 监听与绑定逻辑 ====================
        void UpdateWatchTimerState() {
            bool shouldRun = Visible && app != null && assembly != null && autoWatchOn;
            if (shouldRun && !watchTimer.Enabled) {
                SeedCurrentCadSelection();
                watchTimer.Start();
            } else if (!shouldRun && watchTimer.Enabled) {
                watchTimer.Stop();
            }
        }

        void SeedCurrentCadSelection() {
            watchFingerprint = "";
            watchHandled = "";
            if (assembly == null) return;
            try {
                if (assembly.SelectSet.Count == 1) {
                    var tmp = new LineupRecord();
                    LineupCad.CaptureOccurrence(assembly.SelectSet.Item(1), tmp);
                    watchFingerprint = tmp.ReferenceKey ?? "";
                    watchHandled = watchFingerprint;
                }
            } catch { }
        }

        void PollCadSelection() {
            if (watchBusy || !Visible || app == null || assembly == null || !autoWatchOn) return;
            watchBusy = true;
            try {
                int count = 0;
                try { count = assembly.SelectSet.Count; } catch { return; }
                if (count == 0) {
                    watchFingerprint = "";
                    watchHandled = "";
                    return;
                }
                if (count != 1) return;

                var captured = new LineupRecord();
                try {
                    LineupCad.CaptureOccurrence(assembly.SelectSet.Item(1), captured);
                } catch {
                    return;
                }
                string fp = captured.ReferenceKey ?? "";
                if (fp.Length == 0) return;
                if (fp != watchFingerprint) {
                    // 连续两拍稳定再触发，避免框选或快速切换瞬态误触发
                    watchFingerprint = fp;
                    return;
                }
                if (fp == watchHandled) return;
                watchHandled = fp;

                var en = CurrentEntry();
                if (en == null || en.Record == null) return;
                BindCadCaptureToRecord(en.Record.Id, captured, true);
            } catch (COMException) {
                watchFingerprint = "";
                watchHandled = "";
            } catch (Exception ex) {
                if (showToast != null) showToast(ex.Message, Ui.Warn);
            } finally {
                watchBusy = false;
            }
        }

        void BindSelectedFromCadManual() {
            if (app == null || assembly == null) throw new InvalidOperationException("当前未连接天工 CAD 装配。");
            var en = CurrentEntry();
            if (en == null || en.Record == null) throw new InvalidOperationException("请先在列表中选择一条要标记的记录。");
            var captured = new LineupRecord();
            LineupCad.Capture(assembly, captured);
            BindCadCaptureToRecord(en.Record.Id, captured, true);
        }

        void BindCadCaptureToRecord(string recordId, LineupRecord captured, bool autoAdvance) {
            var next = LineupEntry.Clone(project);
            var rec = next.Records.FirstOrDefault(r => r.Id == recordId);
            if (rec == null) return;

            if (!string.IsNullOrEmpty(rec.ReferenceKey) && string.Equals(rec.ReferenceKey, captured.ReferenceKey, StringComparison.Ordinal)) {
                ClearConflictBanner();
                try { if (assembly != null) assembly.SelectSet.RemoveAll(); } catch { }
                watchFingerprint = "";
                watchHandled = "";
                if (showToast != null) showToast("该 3D 模型已绑定到 " + rec.Number + "，无需重复绑定", Ui.Muted);
                return;
            }

            var conflict = next.Records.FirstOrDefault(r => r.Id != recordId && !string.IsNullOrEmpty(r.ReferenceKey) && r.ReferenceKey == captured.ReferenceKey);
            if (conflict != null) {
                ShowConflictBanner(conflict, captured);
                return;
            }

            ClearConflictBanner();
            rec.ReferenceKey = captured.ReferenceKey;
            rec.SourceFile = captured.SourceFile;
            rec.InstancePath = captured.InstancePath;

            // 若刚绑定的是阀片，检查同一阀岛是否还有其他未标阀片，弹出无打断一键共用条（省去对同一阀岛反复点选）
            var siblingValves = LineupWorkflowOps.FindSiblingIslandValves(next, rec, true);

            string nextFocusId = autoAdvance ? FindNextUnboundIdAfter(recordId) : recordId;
            if (string.IsNullOrEmpty(nextFocusId)) nextFocusId = recordId;

            if (commitProject != null) commitProject(next, nextFocusId, "已标记 3D：" + rec.Number);
            try { if (assembly != null) assembly.SelectSet.RemoveAll(); } catch { }
            watchFingerprint = "";
            watchHandled = "";

            SyncFromProject(nextFocusId);
            if (siblingValves.Count > 0) ShowIslandSuggestBanner(rec, siblingValves.Count);
            else ClearIslandBanner();
            if (highlightAllActive) RefreshAllBoundHighlight();
            bool allDonePaused = MaybeAutoPauseWhenAllPrimaryBound(next);
            if (showToast != null) {
                if (allDonePaused) showToast("✓ 全部主器件已标记完成！已自动暂停点选即绑，可前往「③ 截图标箭头」", Ui.Ok);
                else showToast("✓ 已标记 " + rec.Number + (nextFocusId != recordId ? "，已自动跳到下一条" : ""), Ui.Ok);
            }
        }

        void ShowIslandSuggestBanner(LineupRecord boundValve, int siblingCount) {
            if (boundValve == null || siblingCount <= 0) { ClearIslandBanner(); return; }
            string key = LineupNumbering.IslandKey(boundValve.Number);
            islandSuggestSourceId = boundValve.Id;
            islandLbl.Text = "阀岛 " + key + " 还有 " + siblingCount + " 个未标阀片，可一键共用刚选中的阀岛 3D 模型";
            btnIslandApply.Text = "一键共用 (" + siblingCount + "个)";
            Ui.FitButton(btnIslandApply);
            islandBar.Visible = true;
            LayoutIslandBar();
        }

        void ClearIslandBanner() {
            islandSuggestSourceId = "";
            if (islandBar.Visible) islandBar.Visible = false;
        }

        int ApplyCurrentValveToIslandSiblings() {
            if (project == null || project.Records == null) return 0;
            LineupRecord src = null;
            if (!string.IsNullOrEmpty(islandSuggestSourceId)) {
                src = project.Records.FirstOrDefault(r => r.Id == islandSuggestSourceId && !string.IsNullOrEmpty(r.ReferenceKey));
            }
            if (src == null) {
                var en = CurrentEntry();
                if (en != null && en.Record != null && !string.IsNullOrEmpty(en.Record.ReferenceKey)) src = en.Record;
            }
            if (src == null || LineupTableData.Category(src.Category) != "阀片") {
                throw new InvalidOperationException("请先选中一条已绑定 3D 模型的阀片记录。");
            }
            var next = LineupEntry.Clone(project);
            var nextSrc = next.Records.FirstOrDefault(r => r.Id == src.Id);
            var siblings = LineupWorkflowOps.FindSiblingIslandValves(next, nextSrc, true);
            if (siblings.Count == 0) {
                ClearIslandBanner();
                if (showToast != null) showToast("同一阀岛下已没有未标记的阀片。", Ui.Muted);
                return 0;
            }
            foreach (var sib in siblings) {
                sib.ReferenceKey = nextSrc.ReferenceKey;
                sib.SourceFile = nextSrc.SourceFile;
                sib.InstancePath = nextSrc.InstancePath == null ? new string[0] : (string[])nextSrc.InstancePath.Clone();
            }
            var boundNow = new HashSet<string>(siblings.Select(s => s.Id), StringComparer.Ordinal);
            boundNow.Add(nextSrc.Id);
            string key = LineupNumbering.IslandKey(nextSrc.Number);
            ClearIslandBanner();
            string nextFocus = FindNextUnboundIdAfter(nextSrc.Id, boundNow);
            if (commitProject != null) commitProject(next, nextFocus, "阀岛 " + key + " 其余 " + siblings.Count + " 个阀片已共用此 3D 模型");
            SyncFromProject(nextFocus);
            if (highlightAllActive) RefreshAllBoundHighlight();
            bool allDonePaused = MaybeAutoPauseWhenAllPrimaryBound(next);
            if (showToast != null) {
                if (allDonePaused) showToast("✓ 阀岛 " + key + " 及全部主器件均已标记完成！已自动暂停点选即绑", Ui.Ok);
                else showToast("✓ 阀岛 " + key + " 共 " + (siblings.Count + 1) + " 个阀片已全部标记完成！", Ui.Ok);
            }
            return siblings.Count;
        }

        string FindNextUnboundIdAfter(string currentId, HashSet<string> treatAsBound = null) {
            int curIdx = -1;
            for (int i = 0; i < visibleEntries.Count; i++) {
                if (visibleEntries[i].Record.Id == currentId) { curIdx = i; break; }
            }
            if (curIdx < 0) return "";
            for (int step = 1; step < visibleEntries.Count; step++) {
                int idx = (curIdx + step) % visibleEntries.Count;
                var en = visibleEntries[idx];
                if (!en.IsBound && (treatAsBound == null || !treatAsBound.Contains(en.Record.Id))) return en.Record.Id;
            }
            return "";
        }

        void SelectNextUnbound(bool wrap) {
            if (visibleEntries.Count == 0) return;
            int cur = Math.Max(0, itemList.SelectedIndex);
            for (int step = 1; step < visibleEntries.Count; step++) {
                int idx = cur + step;
                if (idx >= visibleEntries.Count) {
                    if (!wrap) break;
                    idx %= visibleEntries.Count;
                }
                if (!visibleEntries[idx].IsBound) {
                    itemList.SelectedIndex = idx;
                    return;
                }
            }
            if (cur + 1 < visibleEntries.Count) itemList.SelectedIndex = cur + 1;
        }

        void ShowConflictBanner(LineupRecord conflict, LineupRecord captured) {
            conflictRecordId = conflict.Id;
            pendingConflictCad = captured.Copy();
            conflictLbl.Text = "所选 3D 已标为「" + conflict.Number + (string.IsNullOrWhiteSpace(conflict.Description) ? "" : " · " + conflict.Description) + "」，可共用或改绑：";
            conflictBar.Visible = true;
            LayoutConflictBar();
            if (reportStatus != null) reportStatus(conflictLbl.Text);
        }

        void ClearConflictBanner() {
            conflictRecordId = "";
            pendingConflictCad = null;
            if (conflictBar.Visible) conflictBar.Visible = false;
        }

        void ResolveConflictBySharing() {
            var en = CurrentEntry();
            if (en == null || en.Record == null || pendingConflictCad == null) { ClearConflictBanner(); return; }
            var next = LineupEntry.Clone(project);
            var target = next.Records.FirstOrDefault(r => r.Id == en.Record.Id);
            if (target == null) return;
            target.ReferenceKey = pendingConflictCad.ReferenceKey;
            target.SourceFile = pendingConflictCad.SourceFile;
            target.InstancePath = pendingConflictCad.InstancePath == null ? new string[0] : (string[])pendingConflictCad.InstancePath.Clone();

            var siblingValves = LineupWorkflowOps.FindSiblingIslandValves(next, target, true);
            string nextFocusId = FindNextUnboundIdAfter(target.Id);
            if (string.IsNullOrEmpty(nextFocusId)) nextFocusId = target.Id;

            ClearConflictBanner();
            if (commitProject != null) commitProject(next, nextFocusId, "已共用 3D 模型到 " + target.Number);
            try { if (assembly != null) assembly.SelectSet.RemoveAll(); } catch { }
            watchFingerprint = "";
            watchHandled = "";
            SyncFromProject(nextFocusId);
            if (siblingValves.Count > 0) ShowIslandSuggestBanner(target, siblingValves.Count);
            if (highlightAllActive) RefreshAllBoundHighlight();
            bool allDonePaused = MaybeAutoPauseWhenAllPrimaryBound(next);
            if (showToast != null) {
                if (allDonePaused) showToast("✓ 全部主器件已标记完成！已自动暂停点选即绑", Ui.Ok);
                else showToast("✓ 已将同一 3D 模型共用绑定到 " + target.Number + "（截图时箭头自动错开）", Ui.Ok);
            }
        }

        void ResolveConflictByReplacing() {
            var en = CurrentEntry();
            if (en == null || en.Record == null || pendingConflictCad == null) { ClearConflictBanner(); return; }
            var next = LineupEntry.Clone(project);
            var oldOwner = next.Records.FirstOrDefault(r => r.Id == conflictRecordId);
            if (oldOwner != null) {
                oldOwner.ReferenceKey = "";
                oldOwner.SourceFile = "";
                oldOwner.InstancePath = new string[0];
            }
            var target = next.Records.FirstOrDefault(r => r.Id == en.Record.Id);
            if (target == null) return;
            target.ReferenceKey = pendingConflictCad.ReferenceKey;
            target.SourceFile = pendingConflictCad.SourceFile;
            target.InstancePath = pendingConflictCad.InstancePath;

            string nextFocusId = FindNextUnboundIdAfter(target.Id);
            if (string.IsNullOrEmpty(nextFocusId)) nextFocusId = target.Id;

            ClearConflictBanner();
            if (commitProject != null) commitProject(next, nextFocusId, "已改绑 3D 模型到 " + target.Number);
            try { if (assembly != null) assembly.SelectSet.RemoveAll(); } catch { }
            watchFingerprint = "";
            watchHandled = "";
            SyncFromProject(nextFocusId);
            if (highlightAllActive) RefreshAllBoundHighlight();
            if (showToast != null) showToast("✓ 已将模型改绑到 " + target.Number, Ui.Ok);
        }

        void JumpToConflictRecord() {
            string id = conflictRecordId;
            ClearConflictBanner();
            try { if (assembly != null) assembly.SelectSet.RemoveAll(); } catch { }
            watchFingerprint = "";
            watchHandled = "";
            if (string.IsNullOrEmpty(id)) return;
            for (int i = 0; i < visibleEntries.Count; i++) {
                if (visibleEntries[i].Record.Id == id) { itemList.SelectedIndex = i; return; }
            }
            // 不在当前筛选中则自动放宽筛选后选中
            syncingFilters = true;
            cmbMechanism.SelectedIndex = 0;
            cmbCategory.SelectedIndex = 0;
            segStatus.SelectedIndex = 3;
            txtSearch.Clear();
            syncingFilters = false;
            RebuildVisibleList(id);
        }

        void UnbindSelected() {
            var en = CurrentEntry();
            if (en == null || en.Record == null || !en.IsBound) return;
            var next = LineupEntry.Clone(project);
            var rec = next.Records.FirstOrDefault(r => r.Id == en.Record.Id);
            if (rec == null) return;
            rec.ReferenceKey = "";
            rec.SourceFile = "";
            rec.InstancePath = new string[0];
            if (commitProject != null) commitProject(next, rec.Id, "已解除 " + rec.Number + " 的 3D 绑定");
            SyncFromProject(rec.Id);
            if (highlightAllActive) RefreshAllBoundHighlight();
            if (showToast != null) showToast("已解除 " + rec.Number + " 的 3D 绑定", Ui.Muted);
        }

        void LocateSelectedInCad() {
            var en = CurrentEntry();
            if (en == null || en.Record == null) return;
            if (!en.IsBound) throw new InvalidOperationException("该器件尚未标记 3D 模型。");
            if (locateRecord != null) locateRecord(en.Record);
        }

        void OnListEnterKey() {
            var en = CurrentEntry();
            if (en == null) return;
            if (en.IsBound && app != null && assembly != null && (assembly.SelectSet == null || assembly.SelectSet.Count == 0)) {
                LocateSelectedInCad();
            } else {
                BindSelectedFromCadManual();
            }
        }

        void OnListDoubleClick() {
            var en = CurrentEntry();
            if (en == null) return;
            if (en.IsBound && app != null && assembly != null) {
                LocateSelectedInCad();
            } else if (!compactDock && app != null && assembly != null && toggleDockMode != null) {
                toggleDockMode(true);
            }
        }

        // ==================== 一键高亮全部已标 3D 模型 ====================
        void ToggleHighlightAllBound() {
            if (highlightAllActive) {
                ClearAllBoundHighlight();
                if (showToast != null) showToast("已清除已标模型高亮", Ui.Muted);
            } else {
                highlightAllActive = true;
                int cnt = RefreshAllBoundHighlight();
                if (cnt == 0) {
                    ClearAllBoundHighlight();
                    if (showToast != null) showToast("当前列表中还没有已标记的 3D 模型", Ui.Muted);
                } else if (showToast != null) {
                    showToast("已在 CAD 中高亮显示 " + cnt + " 个已标模型（便于核对漏标）", Ui.Ok);
                }
            }
        }

        int RefreshAllBoundHighlight() {
            DeleteHighlightSetOnly();
            if (!highlightAllActive || assembly == null) return 0;
            var boundRecs = visibleEntries.Where(e => e.IsBound).Select(e => e.Record).ToList();
            if (boundRecs.Count == 0 && project != null) {
                boundRecs = project.Records.Where(r => !string.IsNullOrEmpty(r.ReferenceKey)).ToList();
            }
            if (boundRecs.Count == 0) return 0;
            int added = 0;
            try {
                allHighlightSet = assembly.HighlightSets.Add();
                allHighlightSet.Color = 0x00FF66; // 亮绿青色，和选中高亮清晰区分
                foreach (var r in boundRecs) {
                    try {
                        var target = LineupCad.ResolveTarget(assembly, r);
                        if (target != null) {
                            allHighlightSet.AddItem(LineupCad.HighlightTarget(target));
                            added++;
                        }
                    } catch { }
                }
                if (added > 0) allHighlightSet.Draw();
                else DeleteHighlightSetOnly();
            } catch {
                DeleteHighlightSetOnly();
                added = 0;
            }
            UpdateHighlightButtonVisual();
            return added;
        }

        void DeleteHighlightSetOnly() {
            object prev = allHighlightSet;
            allHighlightSet = null;
            if (prev != null) {
                try { ((dynamic)prev).Delete(); } catch { }
            }
        }

        public void ClearAllBoundHighlight() {
            highlightAllActive = false;
            DeleteHighlightSetOnly();
            UpdateHighlightButtonVisual();
        }

        void UpdateHighlightButtonVisual() {
            btnHighlightAll.Text = compactDock
                ? (highlightAllActive ? "清高亮 ✓" : "高亮已标")
                : (highlightAllActive ? "清除高亮 ✓" : "高亮已标模型");
            var fb = btnHighlightAll as FlatButton;
            if (fb != null) fb.SetFore(highlightAllActive ? Ui.Ok : Ui.Text);
            Ui.FitButton(btnHighlightAll);
        }

        // ==================== 按型号自动匹配 3D 模型 ====================
        void RunAutoMatchDialog() {
            if (app == null || assembly == null) throw new InvalidOperationException("当前未连接天工 CAD 装配。");
            var catalog = getCatalog != null ? getCatalog() : null;
            var prevCur = Cursor;
            Cursor = Cursors.WaitCursor;
            List<LineupCadScanItem> scanned;
            try {
                scanned = LineupCad.ScanAssembly(assembly, project, catalog);
            } finally {
                Cursor = prevCur;
            }

            var stubs = scanned.Where(s => !s.AlreadyBound).Select(s => new LineupScanStub {
                ReferenceKey = s.ReferenceKey,
                SourceFile = s.SourceFile,
                InstancePath = s.InstancePath,
                Category = s.Category,
                Model = s.Model,
                Description = s.Description,
                Mechanism = s.Mechanism,
                DisplayPath = s.DisplayPath
            }).ToList();

            var suggestions = LineupWorkflowOps.MatchScannedCandidatesToRecords(project, stubs);
            if (suggestions.Count == 0) {
                if (showToast != null) showToast("未找到可按型号自动匹配的未标 3D 器件，请直接用「贴边点选标记 CAD」点选。", Ui.Muted);
                return;
            }

            using (var d = new Form()) {
                Ui.Shell(d, "按型号自动匹配 3D 模型（共 " + suggestions.Count + " 项建议）", 780, 480, 620, 380);
                d.FormBorderStyle = FormBorderStyle.Sizable;

                var top = new Panel { Dock = DockStyle.Top, Height = Ui.S(46), Padding = Ui.SPad(16, 8, 16, 6), BackColor = Ui.Rail };
                top.Controls.Add(new Label {
                    Dock = DockStyle.Fill, Font = Ui.F8, ForeColor = Ui.Text2, BackColor = Ui.Rail,
                    Text = "唯一匹配的器件已默认勾选；同型号存在多个实例的器件默认不勾选，避免错号（建议用「贴边点选标记 CAD」逐个确认）。"
                });
                top.Paint += (s, e) => { using (var p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, 0, top.Height - 1, top.Width, top.Height - 1); };

                var clb = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, Font = Ui.F9, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, HorizontalScrollbar = true };
                foreach (var sg in suggestions) {
                    string line = sg.Record.Number + " · " + sg.Record.Description + " (" + sg.Record.Model + ")"
                        + "  ⇄  " + sg.Candidate.DisplayPath + "   [" + sg.Reason + "]";
                    clb.Items.Add(line, sg.DefaultChecked);
                }

                var body = new Panel { Dock = DockStyle.Fill, Padding = Ui.SPad(16, 10, 16, 8), BackColor = Ui.Bg };
                body.Controls.Add(clb);

                var foot = new ActionBar { Dock = DockStyle.Bottom, Height = Ui.S(58), Padding = Ui.SPad(16, 0, 16, 0) };
                var bAll = Ui.Small("全选"); ((FlatButton)bAll).SetFore(Ui.Text2);
                var bUniq = Ui.Small("只选唯一匹配"); ((FlatButton)bUniq).SetFore(Ui.Accent);
                var bNone = Ui.Small("全不选"); ((FlatButton)bNone).SetFore(Ui.Muted);
                bAll.Click += (s, e) => { for (int i = 0; i < clb.Items.Count; i++) clb.SetItemChecked(i, true); };
                bUniq.Click += (s, e) => { for (int i = 0; i < clb.Items.Count; i++) clb.SetItemChecked(i, suggestions[i].DefaultChecked); };
                bNone.Click += (s, e) => { for (int i = 0; i < clb.Items.Count; i++) clb.SetItemChecked(i, false); };
                foot.AddLeft(bAll); foot.AddLeft(bUniq); foot.AddLeft(bNone);

                var ok = Ui.Primary("应用选中绑定", 132, 36); ok.DialogResult = DialogResult.OK;
                var cancel = Ui.Secondary("取消", 76, 34); cancel.DialogResult = DialogResult.Cancel;
                foot.AddRight(cancel); foot.AddRight(ok);
                d.AcceptButton = ok; d.CancelButton = cancel;
                d.Controls.Add(body); d.Controls.Add(top); d.Controls.Add(foot);

                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                var next = LineupEntry.Clone(project);
                var byId = next.Records.ToDictionary(r => r.Id, StringComparer.Ordinal);
                var usedKeys = new HashSet<string>(next.Records.Where(r => !string.IsNullOrEmpty(r.ReferenceKey)).Select(r => r.ReferenceKey), StringComparer.Ordinal);
                int applied = 0;
                for (int i = 0; i < clb.Items.Count; i++) {
                    if (!clb.GetItemChecked(i)) continue;
                    var sg = suggestions[i];
                    LineupRecord target;
                    if (!byId.TryGetValue(sg.Record.Id, out target)) continue;
                    if (!usedKeys.Add(sg.Candidate.ReferenceKey)) continue;
                    target.ReferenceKey = sg.Candidate.ReferenceKey;
                    target.SourceFile = sg.Candidate.SourceFile;
                    target.InstancePath = sg.Candidate.InstancePath == null ? new string[0] : (string[])sg.Candidate.InstancePath.Clone();
                    applied++;
                }
                if (applied == 0) return;
                if (commitProject != null) commitProject(next, null, "按型号自动绑定 " + applied + " 个 3D 模型");
                SyncFromProject(null);
                if (highlightAllActive) RefreshAllBoundHighlight();
                bool allDonePaused = MaybeAutoPauseWhenAllPrimaryBound(next);
                if (showToast != null) {
                    if (allDonePaused) showToast("✓ 已自动绑定 " + applied + " 个 3D 模型，全部主器件已标齐并自动暂停点选即绑", Ui.Ok);
                    else showToast("✓ 已自动绑定 " + applied + " 个 3D 模型（可随时解绑或撤销）", Ui.Ok);
                }
            }
        }

        void Try(Action act) {
            try { act(); }
            catch (Exception ex) {
                string msg = ex.Message;
                if (showToast != null) showToast(msg, Ui.Warn);
                else MessageBox.Show(FindForm(), msg, "标记 CAD 模型", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
