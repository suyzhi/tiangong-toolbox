using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using A=SolidEdgeAssembly;
using F=SolidEdgeFramework;

namespace TianGongCadSuite {
    // 「一键出图」窗口（0.11.0，命令 13；0.13.3 全面增强）：
    //   · 支持载入当前打开的零件 / 钣金 / 装配，也支持直接添加文件、扫描文件夹或从资源管理器拖放模型；
    //   · 工具栏提供关键词搜索（Ctrl+F）、全选 / 全不选 / 只选加工件 / 只选缺图 / 只选失败项、刷新已有图状态；
    //   · 右侧挂载 3D 零件预览（PartPreview），点一行实时看三维模型，不用靠图号盲猜；
    //   · 右键支持打开工程图、在天工打开三维模型、定位文件、仅为此项出图、批量勾选与移除；
    //   · 支持窗口复用（再点功能区不丢进度）、窗口位置/大小记忆与全局快捷键护盾。
    public sealed class DrawingForm : Form, IBusyTool {
        const string Title = "一键出图";
        readonly F.Application app;
        readonly ListView list = new ListView();
        readonly PartPreview preview = new PartPreview();
        readonly ContextMenuStrip menu = Ui.Menu();
        readonly Label head = new Label(), status = new Label(), hint = new Label();
        readonly TextBox searchBox = new TextBox { BorderStyle = BorderStyle.FixedSingle, Font = Ui.F9 };
        readonly Button searchClearBtn = Ui.Small("×");
        readonly CheckBox overwrite = new CheckBox(), openAfter = new CheckBox();
        readonly CheckBox autoBreak = new CheckBox(), autoHoleTable = new CheckBox();
        readonly Button btnTolRules = Ui.Small("出图规则…");
        readonly Button btnTemplate = Ui.Small("替换模板…");
        readonly Button btnResetTemplate = Ui.Small("恢复默认");
        readonly ComboBox dimStyleBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = Ui.F9 };
        string customTemplate = "";
        bool tolPinHoles = true, tolBearings = true, tolGuideRails = true, tolDatumsAndGdt = true, tolRoughness = true, autoMultiSheet = true;
        bool autoTechReq = true, standardsAudit = true, exportSameDirPdf = false, exportSheetDxf = false;
        readonly SlimProgress bar = new SlimProgress { Visible = false };
        readonly FlatButton run = (FlatButton)Ui.Primary("出图", 128, 40);
        readonly Button close = Ui.Secondary("关闭", 90, 36);
        readonly ToolTip tips = new ToolTip { AutoPopDelay = 15000, InitialDelay = 300 };
        readonly Timer searchDebounce = new Timer { Interval = 140 };
        readonly CadKeyShield keyShield;
        readonly VerticalStack body = new VerticalStack { Dock = DockStyle.Fill, Padding = Ui.SPad(18, 12, 18, 8), Gap = Ui.S(8), AutoScroll = false };

        readonly List<DrawingJob> jobs = new List<DrawingJob>();
        readonly List<Control> busyLockControls = new List<Control>();
        string topProject = "";
        string lastFolder = "";
        string lastPreviewPath = "";
        bool rebuilding, busy, stop;

        public bool Busy { get { return busy; } }
        public string BusyWhat { get { return "出图"; } }

        public DrawingForm(F.Application application) {
            app = application;
            preview.App = application;
            Ui.Shell(this, Product.Title(Title), 1240, 680, 860, 480);
            run.MinimumSize = new Size(Ui.S(116), 0);
            FormBorderStyle = FormBorderStyle.Sizable;
            AllowDrop = true;
            DragEnter += OnFormDragEnter;
            DragDrop += OnFormDragDrop;
            keyShield = new CadKeyShield(this, () => busy, ResolveShortcut);
            WindowStateStore.Bind(this, "drawing");

            // ---- 顶部标题与来源按钮行 ----
            var topBar = new Panel { Height = Ui.S(34), BackColor = Ui.Bg };
            head.AutoSize = false; head.Font = Ui.F10B; head.ForeColor = Ui.Text; head.BackColor = Ui.Bg;
            head.TextAlign = ContentAlignment.MiddleLeft; head.AutoEllipsis = true;
            var btnReload = Ui.Small("载入当前文档"); btnReload.Click += (s, e) => LoadActive();
            var btnAdd = Ui.Small("添加文件…"); btnAdd.Click += (s, e) => AddFiles();
            var btnScan = Ui.Small("扫描文件夹…"); btnScan.Click += (s, e) => ScanFolder();
            foreach (var b in new[] { btnReload, btnAdd, btnScan }) { ((FlatButton)b).SetFore(Ui.Text2); busyLockControls.Add(b); }

            // 主表卡片 + 右侧 3D 预览
            var listFrame = Ui.Card("", 0, "");
            listFrame.Padding = Ui.SPad(2, 2, 2, 2);
            InitListView();
            listFrame.Controls.Add(list);
            var btnPreviewToggle = PartPreview.Attach(listFrame, preview, "drawing.preview");

            var topBtns = new Control[] { btnReload, btnAdd, btnScan, btnPreviewToggle };
            topBar.Controls.Add(head);
            foreach (var b in topBtns) topBar.Controls.Add(b);
            topBar.Resize += (s, e) => {
                int rx = topBar.Width;
                for (int i = topBtns.Length - 1; i >= 0; i--) {
                    var b = topBtns[i];
                    rx -= b.Width;
                    b.Location = new Point(rx, (topBar.Height - b.Height) / 2);
                    rx -= Ui.S(4);
                }
                head.SetBounds(0, 0, Math.Max(40, rx - Ui.S(8)), topBar.Height);
            };
            body.Add(topBar);

            // ---- 快捷筛选与批量勾选工具栏 ----
            var tools = new FlowLayoutPanel {
                Height = Ui.S(36), MinimumSize = new Size(0, Ui.S(34)), Tag = "autoheight",
                FlowDirection = FlowDirection.LeftToRight, WrapContents = true,
                BackColor = Ui.Bg, Margin = new Padding(0), Padding = new Padding(0)
            };

            var searchWrap = new Panel { Width = Ui.S(210), Height = Ui.S(28), BackColor = Ui.Bg, Margin = Ui.SPad(0, 2, 8, 2) };
            ((FlatButton)searchClearBtn).SetFore(Ui.Muted);
            searchClearBtn.Width = Ui.S(24);
            searchClearBtn.Height = Ui.S(26);
            searchClearBtn.Visible = false;
            tips.SetToolTip(searchClearBtn, "清空筛选 (Esc)");
            searchClearBtn.Click += (s, e) => { if (busy) return; searchBox.Text = ""; searchDebounce.Stop(); RebuildList(); try { list.Focus(); } catch { } };
            searchBox.SetBounds(0, 0, searchWrap.Width, Ui.S(26));
            searchClearBtn.SetBounds(searchWrap.Width - searchClearBtn.Width, 0, searchClearBtn.Width, Ui.S(26));
            searchDebounce.Tick += (s, e) => { searchDebounce.Stop(); if (!IsDisposed && !busy) RebuildList(); };
            searchBox.TextChanged += (s, e) => {
                if (busy) return;
                bool show = searchBox.Text.Length > 0;
                if (searchClearBtn.Visible != show) {
                    searchClearBtn.Visible = show;
                    searchBox.Width = show ? searchWrap.Width - searchClearBtn.Width - Ui.S(2) : searchWrap.Width;
                }
                searchDebounce.Stop();
                searchDebounce.Start();
            };
            busyLockControls.Add(searchBox);
            busyLockControls.Add(searchClearBtn);
            searchBox.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Escape) {
                    if (searchBox.Text.Length > 0) searchBox.Text = "";
                    try { list.Focus(); } catch { }
                    e.SuppressKeyPress = true;
                }
            };
            searchWrap.Controls.Add(searchBox);
            searchWrap.Controls.Add(searchClearBtn);
            tips.SetToolTip(searchBox, "按文件名 / 类型 / 结果搜索 (Ctrl+F)");

            var bAll = Ui.Small("全选"); bAll.Click += (s, e) => SetVisibleChecked(j => true);
            var bNone = Ui.Small("全不选"); bNone.Click += (s, e) => SetVisibleChecked(j => false);
            var bCustom = Ui.Small("只选加工件"); bCustom.Click += (s, e) => SetVisibleChecked(j => string.IsNullOrEmpty(j.Reason));
            var bMissing = Ui.Small("只选缺图"); bMissing.Click += (s, e) => SetVisibleChecked(j => !j.HasDrawing && string.IsNullOrEmpty(j.Reason));
            var bFailed = Ui.Small("只选失败项"); bFailed.Click += (s, e) => SetVisibleChecked(j => j.Result != null && !j.Result.Ok);
            var bRefresh = Ui.Small("刷新已有图"); bRefresh.Click += (s, e) => RefreshHasDrawing();
            tips.SetToolTip(bMissing, "勾选所有尚未生成同名 .dft 的加工件，最适合给装配补图。");
            tips.SetToolTip(bFailed, "勾选刚才出图失败的条目以便单独重试。");
            foreach (var b in new[] { bAll, bNone, bCustom, bMissing, bFailed, bRefresh }) {
                ((FlatButton)b).SetFore(Ui.Text2);
                b.Margin = Ui.SPad(0, 3, 2, 2);
                busyLockControls.Add(b);
            }
            tools.Controls.Add(searchWrap);
            tools.Controls.AddRange(new Control[] { bAll, bNone, bCustom, bMissing, bFailed, bRefresh });
            body.Add(tools);

            hint.AutoSize = false; hint.Height = Ui.S(22); hint.Font = Ui.F8; hint.ForeColor = Ui.Muted; hint.BackColor = Ui.Bg; hint.AutoEllipsis = true;
            body.Add(hint);

            body.Add(listFrame, true);

            // ---- 底部选项 ----
            var opts = new FlowLayoutPanel { Height = Ui.S(34), FlowDirection = FlowDirection.LeftToRight, BackColor = Ui.Bg, WrapContents = true, Tag = "autoheight", MinimumSize = new Size(0, Ui.S(32)) };
            var lblStyle = new Label { Text = "尺寸样式：", AutoSize = true, Font = Ui.F9, ForeColor = Ui.Text2, Margin = Ui.SPad(0, 6, 4, 0) };
            dimStyleBox.Width = Ui.S(126);
            dimStyleBox.Margin = Ui.SPad(0, 2, 10, 0);
            foreach (var st in DrawingStyleRules.DimensionStyleChoices) dimStyleBox.Items.Add(st);
            string savedStyle = DrawingStyleRules.NormalizePreferredStyle(Choices.Get("drawing.dimstyle", DrawingStyleRules.DefaultDimensionStyle));
            int styleIdx = dimStyleBox.Items.IndexOf(savedStyle);
            dimStyleBox.SelectedIndex = styleIdx >= 0 ? styleIdx : 0;
            dimStyleBox.SelectionChangeCommitted += (s, e) => Choices.Set("drawing.dimstyle", SelectedDimensionStyle());
            tips.SetToolTip(dimStyleBox, "新建工程图统一使用的尺寸样式（默认 A4-国标-水平，可选 A4/A3 国标及水平样式，不再沿用模板默认的 A4-孔 / A3-孔 / A4-水平2）。");

            customTemplate = DrawingTemplates.GetSavedCustomTemplate();
            ((FlatButton)btnTemplate).SetFore(Ui.Text2);
            btnTemplate.Margin = Ui.SPad(0, 2, 4, 0);
            btnTemplate.Click += (s, e) => PickCustomTemplate();
            ((FlatButton)btnResetTemplate).SetFore(Ui.Muted);
            btnResetTemplate.Margin = Ui.SPad(0, 2, 12, 0);
            btnResetTemplate.Click += (s, e) => ResetCustomTemplate();
            tips.SetToolTip(btnResetTemplate, "恢复使用默认工程图模板（" + DrawingTemplates.DefaultFileName + "）。");
            UpdateTemplateUi();

            // 覆盖开关默认每次打开窗口均不勾选（不持久化到 choices.tsv），防止上次勾过覆盖导致跨会话误覆写已有人工图纸
            overwrite.Text = "覆盖已有图"; overwrite.AutoSize = true; overwrite.Checked = false; overwrite.Font = Ui.F9; overwrite.Margin = Ui.SPad(0, 5, 14, 0);
            tips.SetToolTip(overwrite, "已有同名工程图时覆盖原文件；不勾选则另存为「名字(自动).dft」。");
            openAfter.Text = "出完打开"; openAfter.AutoSize = true; openAfter.Checked = true; openAfter.Font = Ui.F9; openAfter.Margin = Ui.SPad(0, 5, 14, 0);
            tips.SetToolTip(openAfter, "出图完成后在天工打开工程图（批量 > 3 张时仅打开最后一张）。");
            autoBreak.Text = "细长件断裂"; autoBreak.AutoSize = true; autoBreak.Checked = LoadFlag("drawing.autobreak", true); autoBreak.Font = Ui.F9; autoBreak.Margin = Ui.SPad(0, 5, 14, 0);
            autoBreak.CheckedChanged += (s, e) => SaveFlag("drawing.autobreak", autoBreak.Checked);
            tips.SetToolTip(autoBreak, "长宽比 ≥5 且比例 <1:2 的细长件自动扫描中间均匀空段插入断裂视图并放大比例。");
            autoHoleTable.Text = "多孔孔表"; autoHoleTable.AutoSize = true; autoHoleTable.Checked = LoadFlag("drawing.autoholetable", true); autoHoleTable.Font = Ui.F9; autoHoleTable.Margin = Ui.SPad(0, 5, 12, 0);
            autoHoleTable.CheckedChanged += (s, e) => SaveFlag("drawing.autoholetable", autoHoleTable.Checked);
            tips.SetToolTip(autoHoleTable, "主视图含 ≥16 个孔的大板自动切换规范孔表（相对统一 3D 基准 0,0），保持主视图清爽。");

            tolPinHoles = LoadFlag("drawing.tol.pin", true);
            tolBearings = LoadFlag("drawing.tol.bearing", true);
            tolGuideRails = LoadFlag("drawing.tol.rail", true);
            tolDatumsAndGdt = LoadFlag("drawing.tol.gdt", true);
            tolRoughness = LoadFlag("drawing.tol.rough", true);
            autoMultiSheet = LoadFlag("drawing.automultisheet", true);
            autoTechReq = LoadFlag("drawing.autotechreq", true);
            standardsAudit = LoadFlag("drawing.stdaudit", true);
            exportSameDirPdf = LoadFlag("drawing.exportpdf", false);
            exportSheetDxf = LoadFlag("drawing.exportsheetdxf", false);
            ((FlatButton)btnTolRules).SetFore(Ui.Text2);
            btnTolRules.Margin = Ui.SPad(0, 2, 0, 0);
            btnTolRules.Click += (s, e) => EditToleranceRules();
            tips.SetToolTip(btnTolRules, "配置智能公差、多页补图、按工艺大类生成技术要求/焊高表、规范自查及同步导出 PDF/钣金 DXF。");

            busyLockControls.Add(dimStyleBox);
            busyLockControls.Add(btnTemplate);
            busyLockControls.Add(btnResetTemplate);
            busyLockControls.Add(overwrite);
            busyLockControls.Add(openAfter);
            busyLockControls.Add(autoBreak);
            busyLockControls.Add(autoHoleTable);
            busyLockControls.Add(btnTolRules);
            opts.Controls.Add(lblStyle); opts.Controls.Add(dimStyleBox); opts.Controls.Add(btnTemplate); opts.Controls.Add(btnResetTemplate);
            opts.Controls.Add(overwrite); opts.Controls.Add(openAfter);
            opts.Controls.Add(autoBreak); opts.Controls.Add(autoHoleTable); opts.Controls.Add(btnTolRules);
            body.Add(opts);

            bar.Height = Ui.S(8); body.Add(bar);

            var actions = new ActionBar { Dock = DockStyle.Bottom, Height = Ui.S(64), Padding = Ui.SPad(18, 0, 18, 0) };
            run.Click += (s, e) => { if (busy) stop = true; else RunSelected(); };
            close.Click += (s, e) => Close();
            actions.AddRight(close); actions.AddRight(run);
            actions.Status = status;
            status.TextChanged += (s, e) => tips.SetToolTip(status, status.Text);
            status.ForeColor = Ui.Muted;

            Controls.Add(body); Controls.Add(actions);

            FormClosing += (s, e) => { if (busy) { stop = true; e.Cancel = true; } };
            FormClosed += (s, e) => { searchDebounce.Stop(); searchDebounce.Dispose(); keyShield.Dispose(); tips.Dispose(); menu.Dispose(); };
            UpdateSummaryAndButton();
        }

        void InitListView() {
            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.CheckBoxes = true;
            list.FullRowSelect = true;
            list.GridLines = false;
            list.HideSelection = false;
            list.MultiSelect = true;
            list.BorderStyle = BorderStyle.None;
            list.Font = Ui.F9;
            list.Columns.Add("文件", 280);
            list.Columns.Add("类型", 56);
            list.Columns.Add("已有图纸", 76);
            list.Columns.Add("结果", 220);
            list.Columns.Add("需要人工确认", 320);
            Ui.FitListView(list);
            list.DoubleClick += (s, e) => OpenSelectedDrawing();
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter && !busy) { OpenSelectedDrawing(); e.Handled = true; } };
            list.ItemChecked += OnListItemChecked;
            list.SelectedIndexChanged += (s, e) => ShowSelectedPreview();
            list.MouseUp += OnListMouseUp;
        }

        internal bool ReuseIfOpen() {
            if (IsDisposed) return false;
            if (!busy) {
                SyncSavedTemplateAndStyle();
                status.Text = "窗口一直开着（如需切换为当前 CAD 文档，点右上角「载入当前文档」）。";
                status.ForeColor = Ui.Accent;
            }
            return true;
        }

        void SyncSavedTemplateAndStyle() {
            customTemplate = DrawingTemplates.GetSavedCustomTemplate();
            UpdateTemplateUi();
            string savedStyle = DrawingStyleRules.NormalizePreferredStyle(Choices.Get("drawing.dimstyle", DrawingStyleRules.DefaultDimensionStyle));
            int idx = dimStyleBox.Items.IndexOf(savedStyle);
            if (idx >= 0 && dimStyleBox.SelectedIndex != idx) dimStyleBox.SelectedIndex = idx;
        }

        void UpdateTemplateUi() {
            string desc = DrawingTemplates.DescribeTemplate(customTemplate);
            hint.Text = "工程图模板：" + desc + " · 点一行右侧预览三维 · 双击打开工程图 · 右键单件重跑 · 可直接拖入零件或文件夹";
            btnResetTemplate.Visible = customTemplate.Length > 0;
            btnTemplate.Margin = customTemplate.Length > 0 ? Ui.SPad(0, 2, 4, 0) : Ui.SPad(0, 2, 12, 0);
            string fullTip = customTemplate.Length > 0
                ? ("当前自定义工程图模板：\r\n" + customTemplate + "\r\n点击可更换其他 .dft 模板（与出图清单工作台同步）。")
                : ("当前使用默认工程图模板：" + DrawingTemplates.DefaultFileName + "\r\n点击可替换为任意自定义 .dft 模板（与出图清单工作台同步）。");
            tips.SetToolTip(btnTemplate, fullTip);
            tips.SetToolTip(hint, fullTip);
            body.PerformLayout();
        }

        void PickCustomTemplate() {
            if (busy) return;
            using (var dlg = new OpenFileDialog {
                Title = "选择替换的工程图模板 (.dft)",
                Filter = "天工工程图模板 (*.dft)|*.dft|所有文件 (*.*)|*.*"
            }) {
                string initDir = "";
                try { if (customTemplate.Length > 0) initDir = Path.GetDirectoryName(customTemplate) ?? ""; } catch { }
                if (string.IsNullOrEmpty(initDir) || !Directory.Exists(initDir)) {
                    string skDir = Path.Combine(DrawingTemplates.Root(), "SK先惠");
                    initDir = Directory.Exists(skDir) ? skDir : DrawingTemplates.Root();
                }
                if (!string.IsNullOrEmpty(initDir) && Directory.Exists(initDir)) dlg.InitialDirectory = initDir;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                customTemplate = (dlg.FileName ?? "").Trim();
                DrawingTemplates.SetSavedCustomTemplate(customTemplate);
                UpdateTemplateUi();
                status.Text = "已替换工程图模板：" + Path.GetFileName(customTemplate);
                status.ForeColor = Ui.Ok;
            }
        }

        void ResetCustomTemplate() {
            if (busy) return;
            customTemplate = "";
            DrawingTemplates.SetSavedCustomTemplate("");
            UpdateTemplateUi();
            status.Text = "已恢复默认工程图模板（" + DrawingTemplates.DefaultFileName + "）。";
            status.ForeColor = Ui.Muted;
        }

        Action ResolveShortcut(Keys keyData) {
            if (keyData == (Keys.Control | Keys.F)) {
                return () => { if (!IsDisposed) { try { searchBox.Focus(); searchBox.SelectAll(); } catch { } } };
            }
            return null;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
            if (!busy && keyData == (Keys.Control | Keys.F)) {
                try { searchBox.Focus(); searchBox.SelectAll(); } catch { }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ---- 载入来源（当前文档 / 添加文件 / 扫描文件夹 / 拖放） ----

        public void LoadActive() {
            if (busy) return;
            jobs.Clear();
            topProject = "";
            lastPreviewPath = "";

            object doc = null;
            try { doc = app == null ? null : app.ActiveDocument; } catch { }
            string file = "";
            try { file = doc == null ? "" : (string)((dynamic)doc).FullName; } catch { }

            if (doc == null || file.Length == 0 || !File.Exists(file) || !IsSupportedModel(file)) {
                head.Text = "未打开适用模型 —— 可点「添加文件…」「扫描文件夹…」或直接拖入零件/装配";
                status.Text = "就绪。支持 .par / .psm / .asm 文件批量出图。";
                status.ForeColor = Ui.Muted;
                RebuildList();
                return;
            }

            lastFolder = Path.GetDirectoryName(file) ?? "";
            bool dirty = false;
            try { dirty = (bool)((dynamic)doc).Dirty; } catch { }
            var asm = doc as A.AssemblyDocument;
            topProject = DrawingBatch.Project(Path.GetFileNameWithoutExtension(file));
            var dftDirCache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            jobs.Add(new DrawingJob { File = file, Kind = DrawingBatch.KindOf(file), Count = 1, Selected = true, ExplicitSelected = true, HasDrawing = DrawingBatch.HasDrawingCached(file, dftDirCache) });
            if (asm != null) {
                var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                Collect(asm, file, counts);
                var existsCache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in counts.OrderBy(k => Path.GetFileName(k.Key), StringComparer.OrdinalIgnoreCase)) {
                    // 跳过磁盘上已缺失的断链子件，避免默认勾进批量队列后逐个报错
                    if (!FileExistsCached(kv.Key, existsCache)) continue;
                    string why;
                    bool custom = DrawingBatch.Custom(kv.Key, topProject, out why);
                    jobs.Add(new DrawingJob { File = kv.Key, Kind = DrawingBatch.KindOf(kv.Key), Count = kv.Value, Selected = custom, Reason = why, HasDrawing = DrawingBatch.HasDrawingCached(kv.Key, dftDirCache) });
                }
                DrawingBatch.ApplyBatchContext(jobs, topProject, 1);
                if (string.IsNullOrEmpty(topProject)) {
                    topProject = DrawingBatch.InferDominantProject(jobs.Select(j => j.File));
                }
            }
            RebuildList();
            head.Text = (asm != null ? "装配 " : "") + Path.GetFileName(file);
            if (dirty) {
                status.Text = "注意：当前文档有未保存修改 —— 工程图按磁盘版本出，如需带上修改请先在天工按 Ctrl+S 保存。";
                status.ForeColor = Ui.Warn;
            } else {
                status.Text = "已载入 " + jobs.Count + " 项（默认勾选 " + jobs.Count(j => j.Selected) + " 张）。";
                status.ForeColor = Ui.Muted;
            }
            openAfter.Checked = asm == null;
            SelectFirstForPreview();
        }

        void AddFiles() {
            if (busy) return;
            using (var dlg = new OpenFileDialog {
                Title = "添加要出图的三维模型",
                Multiselect = true,
                Filter = "天工模型 (*.par;*.psm;*.asm)|*.par;*.psm;*.asm|所有文件 (*.*)|*.*"
            }) {
                if (!string.IsNullOrEmpty(lastFolder) && Directory.Exists(lastFolder)) dlg.InitialDirectory = lastFolder;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                int added = AppendModelFiles(dlg.FileNames, true);
                if (added > 0 && dlg.FileNames.Length > 0) lastFolder = Path.GetDirectoryName(dlg.FileNames[0]) ?? lastFolder;
                status.Text = added > 0 ? ("已添加 " + added + " 个模型。") : "选中的文件已在列表中。";
                status.ForeColor = Ui.Muted;
            }
        }

        void ScanFolder() {
            if (busy) return;
            string dir = FolderPicker.Pick(this, "选择包含要出图模型的文件夹（递归扫描 .par / .psm / .asm）", lastFolder, "drawing.scan");
            if (string.IsNullOrEmpty(dir)) return;
            lastFolder = dir;
            int skippedDirs;
            var found = ScanModelsInFolder(dir, out skippedDirs);
            if (found.Count == 0) {
                status.Text = skippedDirs > 0
                    ? ("该文件夹下没有找到可用模型（另有 " + skippedDirs + " 个无权限或超长路径子目录被跳过）。")
                    : "该文件夹下没有找到 .par / .psm / .asm 模型文件。";
                status.ForeColor = Ui.Warn;
                return;
            }
            if (jobs.Count > 0) {
                var ask = MessageBox.Show(this,
                    "扫描到 " + found.Count + " 个模型文件：\r\n• 点「是」：替换当前列表\r\n• 点「否」：追加到当前列表",
                    Title, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (ask == DialogResult.Cancel) return;
                if (ask == DialogResult.Yes) { jobs.Clear(); topProject = ""; lastPreviewPath = ""; }
            }
            int added = AppendModelFiles(found, false);
            head.Text = "文件夹「" + Path.GetFileName(dir.TrimEnd('\\', '/')) + "」";
            status.Text = "已扫描并载入 " + added + " 个模型（默认勾选加工件）" + (skippedDirs > 0 ? "；另有 " + skippedDirs + " 个受限/超长子目录已跳过。" : "。");
            status.ForeColor = skippedDirs > 0 ? Ui.Warn : Ui.Muted;
            SelectFirstForPreview();
        }

        void OnFormDragEnter(object sender, DragEventArgs e) {
            if (!busy && e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            else e.Effect = DragDropEffects.None;
        }

        void OnFormDragDrop(object sender, DragEventArgs e) {
            if (busy || e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var dropped = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (dropped == null || dropped.Length == 0) return;

            var models = new List<string>();
            bool fromFolder = false;
            int skippedDirs = 0;
            foreach (string raw in dropped) {
                if (string.IsNullOrEmpty(raw)) continue;
                if (Directory.Exists(raw)) {
                    fromFolder = true;
                    int sk;
                    models.AddRange(ScanModelsInFolder(raw, out sk));
                    skippedDirs += sk;
                } else if (File.Exists(raw) && IsSupportedModel(raw)) {
                    models.Add(raw);
                }
            }
            if (models.Count == 0) {
                status.Text = "拖入的内容里没有可出图的 .par / .psm / .asm 文件。";
                status.ForeColor = Ui.Warn;
                return;
            }
            int added = AppendModelFiles(models, !fromFolder);
            if (jobs.Count > 0 && string.IsNullOrEmpty(head.Text)) head.Text = "已添加模型";
            status.Text = (added > 0 ? ("已拖入并新增 " + added + " 个模型") : "拖入的模型已在列表中") + (skippedDirs > 0 ? "（另有 " + skippedDirs + " 个受限子目录已跳过）。" : "。");
            status.ForeColor = skippedDirs > 0 ? Ui.Warn : Ui.Muted;
            SelectFirstForPreview();
        }

        static bool IsSupportedModel(string path) {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            return ext == ".par" || ext == ".psm" || ext == ".asm";
        }

        // 显式栈安全遍历目录：跳过符号链接/目录联接防止循环，单目录异常（无权限/超长路径）仅计数跳过，绝不中断整棵树扫描
        static List<string> ScanModelsInFolder(string dir, out int skippedDirs) {
            skippedDirs = 0;
            var res = new List<string>();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return res;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0) {
                string cur = stack.Pop();
                string key;
                try { key = Path.GetFullPath(cur).TrimEnd('\\', '/'); } catch { skippedDirs++; continue; }
                if (!visited.Add(key)) continue;
                try {
                    foreach (string f in Directory.EnumerateFiles(cur)) {
                        string name = Path.GetFileName(f) ?? "";
                        if (name.StartsWith("~$", StringComparison.Ordinal)) continue;
                        if (IsSupportedModel(f) && !DrawingBatch.IsStructuralFrameInternalFile(f)) res.Add(f);
                    }
                } catch { skippedDirs++; continue; }
                try {
                    foreach (string sub in Directory.EnumerateDirectories(cur)) {
                        try {
                            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                            stack.Push(sub);
                        } catch { skippedDirs++; }
                    }
                } catch { skippedDirs++; }
            }
            res.Sort((a, b) => WorkbenchRules.NaturalCompare(Path.GetFileName(a), Path.GetFileName(b)));
            return res;
        }

        int AppendModelFiles(IEnumerable<string> paths, bool selectAllExplicit) {
            var pathList = paths != null ? paths.Where(p => !string.IsNullOrEmpty(p)).ToList() : new List<string>();
            var existing = new HashSet<string>(jobs.Select(j => j.File), StringComparer.OrdinalIgnoreCase);
            var dftDirCache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var allKnownFiles = jobs.Select(j => j.File).Concat(pathList).ToList();
            if (!selectAllExplicit && string.IsNullOrEmpty(topProject)) {
                topProject = DrawingBatch.InferDominantProject(allKnownFiles);
            }
            var asmStems = allKnownFiles
                .Where(p => p.EndsWith(".asm", StringComparison.OrdinalIgnoreCase) && !DrawingBatch.IsStructuralFrameInternalFile(p))
                .Select(p => Path.GetFileNameWithoutExtension(p) ?? "")
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            int added = 0;
            foreach (string f in pathList) {
                if (!File.Exists(f) || !IsSupportedModel(f)) continue;
                if (!existing.Add(f)) continue;
                string why;
                bool custom = DrawingBatch.Custom(f, topProject, out why, asmStems);
                jobs.Add(new DrawingJob {
                    File = f,
                    Kind = DrawingBatch.KindOf(f),
                    Count = 1,
                    Selected = selectAllExplicit || custom,
                    ExplicitSelected = selectAllExplicit,
                    Reason = selectAllExplicit ? "" : why,
                    HasDrawing = DrawingBatch.HasDrawingCached(f, dftDirCache)
                });
                added++;
            }
            if (added > 0) {
                if (!selectAllExplicit) {
                    DrawingBatch.ApplyBatchContext(jobs, topProject, 0);
                }
                RebuildList();
            }
            return added;
        }

        // 按目录一次枚举缓存判断文件是否存在，避免大装配在 DLP 加密盘上逐件 File.Exists 卡顿
        static bool FileExistsCached(string path, Dictionary<string, HashSet<string>> dirCache) {
            if (string.IsNullOrEmpty(path)) return false;
            try {
                string dir = Path.GetDirectoryName(path) ?? "";
                string name = Path.GetFileName(path) ?? "";
                if (dir.Length == 0 || name.Length == 0) return false;
                HashSet<string> files;
                if (!dirCache.TryGetValue(dir, out files)) {
                    files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try {
                        if (Directory.Exists(dir))
                            foreach (string f in Directory.GetFiles(dir)) files.Add(Path.GetFileName(f));
                    } catch { }
                    dirCache[dir] = files;
                }
                return files.Contains(name);
            } catch { return false; }
        }

        // 收集装配里的全部有效加工/子装文件（对齐 AssemblyParts 的隐藏/参考过滤）：
        //   1. 跳过隐藏、仅参考、不计物理属性与已抑制实例（如运动范围包络件）；
        //   2. 跳过结构框架内部子装（框架_1.asm）及 Frames\ 下料构件；
        //   3. 对识别为铝型材框架或焊接件的 .asm，不将其内部原始型材/方管/无图号板材及 <ParentStem>-1 焊件拆分下料子件展开为独立出图任务。
        static void Collect(A.AssemblyDocument asm, string asmPath, Dictionary<string, int> counts) {
            var subMemo = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
            CollectAsm(asm, asmPath, counts, 0, subMemo);
        }

        static void CollectAsm(A.AssemblyDocument asm, string asmPath, Dictionary<string, int> counts, int depth, Dictionary<string, Dictionary<string, int>> subMemo) {
            if (asm == null || depth > 8) return;
            string parentStem = string.IsNullOrEmpty(asmPath) ? "" : (Path.GetFileNameWithoutExtension(asmPath) ?? "");
            bool isFabricationAsm = false;
            try {
                var af = DrawingModelRead.ReadAssemblyFrameFacts(asm, asmPath);
                var role = DrawingStandardsRules.ClassifyAssemblyRole(af);
                isFabricationAsm = (role == AssemblyDrawingRole.AluminumProfileFrame || role == AssemblyDrawingRole.WeldmentFrame);
            } catch { }

            foreach (A.Occurrence occ in asm.Occurrences) {
                if (IsIgnoredOcc(occ)) continue;
                string f = ""; try { f = occ.OccurrenceFileName ?? ""; } catch { }
                if (f.Length == 0 || DrawingBatch.IsStructuralFrameInternalFile(f)) continue;
                string childStem = Path.GetFileNameWithoutExtension(f) ?? "";
                if (isFabricationAsm && !DrawingStandardsRules.IsDistinctProjectManufacturedChild(childStem, parentStem)) {
                    continue;
                }
                AddCount(counts, f, 1);
                bool sub = false;
                try { sub = occ.Subassembly; } catch { sub = f.EndsWith(".asm", StringComparison.OrdinalIgnoreCase); }
                if (!sub) continue;

                Dictionary<string, int> cached;
                if (subMemo.TryGetValue(f, out cached)) {
                    foreach (var kv in cached) AddCount(counts, kv.Key, kv.Value);
                    continue;
                }
                var local = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                bool walked = false;
                try {
                    var d = occ.OccurrenceDocument as A.AssemblyDocument;
                    if (d != null) {
                        CollectAsm(d, f, local, depth + 1, subMemo);
                        walked = true;
                    }
                } catch { }
                if (!walked) {
                    try {
                        var subs = occ.SubOccurrences;
                        if (subs != null && subs.Count > 0) {
                            CollectSubs(subs, childStem, local, depth + 1, subMemo);
                            walked = true;
                        }
                    } catch { }
                }
                subMemo[f] = local;
                foreach (var kv in local) AddCount(counts, kv.Key, kv.Value);
            }
        }

        static void CollectSubs(A.SubOccurrences subs, string parentStem, Dictionary<string, int> counts, int depth, Dictionary<string, Dictionary<string, int>> subMemo) {
            if (subs == null || depth > 8) return;
            bool hasFabParent = DrawingBatch.IsPotentialFabricationAsmStem(parentStem);
            int n = 0; try { n = subs.Count; } catch { }
            for (int i = 1; i <= n; i++) {
                A.SubOccurrence s = null; try { s = subs.Item(i); } catch { }
                if (s == null || IsIgnoredSub(s)) continue;
                string f = ""; try { f = s.SubOccurrenceFileName ?? ""; } catch { }
                if (f.Length == 0 || DrawingBatch.IsStructuralFrameInternalFile(f)) continue;
                string childStem = Path.GetFileNameWithoutExtension(f) ?? "";
                if (DrawingBatch.IsRawMemberOrGussetFile(f, hasFabParent)
                    || DrawingStandardsRules.IsInternalSubPieceOfParent(childStem, parentStem)) {
                    continue;
                }
                AddCount(counts, f, 1);
                bool sub = false;
                try { sub = s.Subassembly; } catch { sub = f.EndsWith(".asm", StringComparison.OrdinalIgnoreCase); }
                if (!sub) continue;

                Dictionary<string, int> cached;
                if (subMemo.TryGetValue(f, out cached)) {
                    foreach (var kv in cached) AddCount(counts, kv.Key, kv.Value);
                    continue;
                }
                var local = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                bool walked = false;
                try {
                    var d = s.SubOccurrenceDocument as A.AssemblyDocument;
                    if (d != null) {
                        CollectAsm(d, f, local, depth + 1, subMemo);
                        walked = true;
                    }
                } catch { }
                if (!walked) {
                    try {
                        var childSubs = s.SubOccurrences;
                        if (childSubs != null && childSubs.Count > 0) {
                            CollectSubs(childSubs, childStem, local, depth + 1, subMemo);
                            walked = true;
                        }
                    } catch { }
                }
                subMemo[f] = local;
                foreach (var kv in local) AddCount(counts, kv.Key, kv.Value);
            }
        }

        static void AddCount(Dictionary<string, int> map, string file, int delta) {
            int cur; map.TryGetValue(file, out cur); map[file] = cur + delta;
        }

        static bool IsIgnoredOcc(A.Occurrence o) {
            try { if (!o.Visible) return true; } catch { }
            try { if (o.ReferenceOnly) return true; } catch { }
            try { if (o.DisplayAsReference) return true; } catch { }
            try { if (!o.IncludeInPhysicalProperties) return true; } catch { }
            return false;
        }

        static bool IsIgnoredSub(A.SubOccurrence s) {
            try { if (!s.Visible) return true; } catch { }
            try { if (s.ExcludeFromPhysicalProperties) return true; } catch { }
            return false;
        }

        // ---- 列表渲染与筛选 ----

        void RebuildList() {
            if (busy) return;
            rebuilding = true;
            list.BeginUpdate();
            try {
                string kw = (searchBox.Text ?? "").Trim();
                list.Items.Clear();
                var batch = new List<ListViewItem>(jobs.Count);
                foreach (var j in jobs) {
                    if (kw.Length > 0 && !MatchesSearch(j, kw)) continue;
                    batch.Add(MakeListItem(j));
                }
                if (batch.Count > 0) list.Items.AddRange(batch.ToArray());
            } finally {
                list.EndUpdate();
                rebuilding = false;
            }
            UpdateSummaryAndButton();
        }

        static bool MatchesSearch(DrawingJob j, string kw) {
            if ((Path.GetFileName(j.File) ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if ((j.Kind ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if ((j.Reason ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if ((j.Status ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        static ListViewItem MakeListItem(DrawingJob j) {
            string colResult = BuildResultText(j);
            string colNotes = j.Result != null ? string.Join("；", j.Result.Notes.Where(n => !n.StartsWith("视图 ")).Take(4)) : "";
            var it = new ListViewItem(new[] {
                Path.GetFileName(j.File) + (j.Count > 1 ? "  ×" + j.Count : ""),
                j.Kind,
                j.HasDrawing ? "有" : "缺",
                colResult,
                colNotes
            });
            it.Checked = j.Selected;
            it.Tag = j;
            ApplyItemColor(it, j);
            return it;
        }

        static string BuildResultText(DrawingJob j) {
            if (j.Status.Length > 0) return j.Status;
            if (j.Result != null) {
                var o = j.Result;
                return o.Ok ? (o.Sheet + " " + o.Scale + "　尺寸 " + o.Dimensions + "　完成度 " + (int)Math.Round(o.Completeness * 100) + "%") : "失败";
            }
            return j.Reason.Length > 0 ? "（" + j.Reason + "，默认不出）" : "";
        }

        static void ApplyItemColor(ListViewItem it, DrawingJob j) {
            if (j.Result != null) {
                var o = j.Result;
                it.ForeColor = !o.Ok ? Ui.Bad : (o.Completeness < 0.9 || o.Failed > 0 ? Ui.Warn : Ui.Ok);
            } else {
                it.ForeColor = j.Selected ? Ui.Text : Ui.Muted;
            }
        }

        void RefreshItemVisual(ListViewItem it) {
            var j = it.Tag as DrawingJob;
            if (j == null) return;
            it.SubItems[2].Text = j.HasDrawing ? "有" : "缺";
            it.SubItems[3].Text = BuildResultText(j);
            it.SubItems[4].Text = j.Result != null ? string.Join("；", j.Result.Notes.Where(n => !n.StartsWith("视图 ")).Take(4)) : "";
            ApplyItemColor(it, j);
        }

        void OnListItemChecked(object sender, ItemCheckedEventArgs e) {
            if (rebuilding || e.Item == null) return;
            var j = e.Item.Tag as DrawingJob;
            if (busy) {
                // 出图期间禁止用户篡改勾选状态，立即还原复选框视觉
                if (j != null && e.Item.Checked != j.Selected) {
                    rebuilding = true;
                    try { e.Item.Checked = j.Selected; } finally { rebuilding = false; }
                }
                return;
            }
            if (j != null) {
                j.Selected = e.Item.Checked;
                ApplyItemColor(e.Item, j);
            }
            UpdateSummaryAndButton();
        }

        void SetVisibleChecked(Func<DrawingJob, bool> pred) {
            if (busy) return;
            rebuilding = true;
            list.BeginUpdate();
            try {
                foreach (ListViewItem it in list.Items) {
                    var j = it.Tag as DrawingJob;
                    if (j == null) continue;
                    bool on = pred(j);
                    j.Selected = on;
                    if (it.Checked != on) it.Checked = on;
                    ApplyItemColor(it, j);
                }
            } finally {
                list.EndUpdate();
                rebuilding = false;
            }
            UpdateSummaryAndButton();
        }

        void RefreshHasDrawing() {
            if (busy) return;
            // 按目录一次枚举 .dft，避免公司加密盘上逐文件 File.Exists 慢 I/O，并与载入/双击打开口径统一
            var dirCache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            int foundNew = 0;
            foreach (var j in jobs) {
                bool had = j.HasDrawing;
                j.HasDrawing = DrawingBatch.HasDrawingCached(j.File, dirCache);
                if (!had && j.HasDrawing) foundNew++;
            }
            list.BeginUpdate();
            try {
                foreach (ListViewItem it in list.Items) RefreshItemVisual(it);
            } finally {
                list.EndUpdate();
            }
            UpdateSummaryAndButton();
            status.Text = foundNew > 0 ? ("已刷新：新发现 " + foundNew + " 张工程图。") : "已刷新全部工程图状态。";
            status.ForeColor = foundNew > 0 ? Ui.Ok : Ui.Muted;
        }

        void UpdateSummaryAndButton() {
            int total = jobs.Count;
            int sel = jobs.Count(j => j.Selected);
            int missingSel = jobs.Count(j => j.Selected && !j.HasDrawing);
            if (!busy) {
                run.Text = sel > 0 ? "出图 (" + sel + ")" : "出图";
                run.Enabled = sel > 0 && app != null;
                Ui.FitButton(run);
            }
            if (total > 0 && !busy && string.IsNullOrEmpty(searchBox.Text)) {
                tips.SetToolTip(run, "勾选 " + sel + " 项（其中缺图 " + missingSel + " 项）");
            }
        }

        void SelectFirstForPreview() {
            if (list.Items.Count > 0 && list.SelectedItems.Count == 0) {
                list.Items[0].Selected = true;
            }
            ShowSelectedPreview();
        }

        void ShowSelectedPreview() {
            if (rebuilding || busy) return;
            if (list.SelectedItems.Count == 0) {
                if (lastPreviewPath.Length > 0) {
                    lastPreviewPath = "";
                    preview.ShowFile("");
                }
                return;
            }
            var j = list.SelectedItems[0].Tag as DrawingJob;
            if (j == null) return;
            string p = j.File ?? "";
            if (string.Equals(p, lastPreviewPath, StringComparison.OrdinalIgnoreCase)) return;
            lastPreviewPath = p;
            preview.ShowFile(p);
        }

        // ---- 右键菜单 ----

        void OnListMouseUp(object sender, MouseEventArgs e) {
            if (busy || e.Button != MouseButtons.Right) return;
            var hit = list.HitTest(e.Location);
            if (hit.Item != null && !hit.Item.Selected) {
                list.SelectedItems.Clear();
                hit.Item.Selected = true;
            }
            if (list.SelectedItems.Count == 0) return;

            var selItems = list.SelectedItems.Cast<ListViewItem>().ToList();
            var firstJob = selItems[0].Tag as DrawingJob;
            if (firstJob == null) return;
            string dftPath = ResolveDrawingPath(firstJob);

            Ui.DisposeItems(menu.Items);
            var mOpenDft = menu.Items.Add("打开工程图 (.dft)", null, (s, ev) => OpenPathInCad(dftPath));
            mOpenDft.Enabled = dftPath.Length > 0 && File.Exists(dftPath) && app != null;

            var mOpenModel = menu.Items.Add("在天工中打开三维模型", null, (s, ev) => OpenPathInCad(firstJob.File));
            mOpenModel.Enabled = File.Exists(firstJob.File) && app != null;

            var mLoc = menu.Items.Add("在资源管理器中定位文件", null, (s, ev) => {
                if (File.Exists(firstJob.File)) {
                    try { Process.Start("explorer.exe", "/select,\"" + firstJob.File + "\""); } catch { }
                }
            });
            mLoc.Enabled = File.Exists(firstJob.File);

            menu.Items.Add(new ToolStripSeparator());
            string runLabel = selItems.Count == 1 ? "仅为此项出图" : "仅为选中的 " + selItems.Count + " 项出图";
            var mRunOne = menu.Items.Add(runLabel, null, (s, ev) => RunItems(selItems));
            mRunOne.Enabled = app != null;

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("勾选选中项", null, (s, ev) => SetItemsChecked(selItems, true));
            menu.Items.Add("取消勾选选中项", null, (s, ev) => SetItemsChecked(selItems, false));
            menu.Items.Add("从列表移除选中项", null, (s, ev) => {
                var drop = new HashSet<DrawingJob>(selItems.Select(x => x.Tag as DrawingJob).Where(x => x != null));
                jobs.RemoveAll(drop.Contains);
                RebuildList();
                ShowSelectedPreview();
            });

            menu.Show(Cursor.Position);
        }

        void SetItemsChecked(IList<ListViewItem> items, bool on) {
            rebuilding = true;
            list.BeginUpdate();
            try {
                foreach (var it in items) {
                    var j = it.Tag as DrawingJob;
                    if (j != null) { j.Selected = on; if (it.Checked != on) it.Checked = on; ApplyItemColor(it, j); }
                }
            } finally { list.EndUpdate(); rebuilding = false; }
            UpdateSummaryAndButton();
        }

        // ---- 执行出图 ----

        void RunSelected() {
            var todo = new List<ListViewItem>();
            // 若当前有筛选，只跑全部已勾选的 jobs（保证可见项实时更新；未显示的勾选行也同步处理）
            var itemMap = new Dictionary<DrawingJob, ListViewItem>();
            foreach (ListViewItem it in list.Items) {
                var j = it.Tag as DrawingJob;
                if (j != null) itemMap[j] = it;
            }
            var selectedJobs = jobs.Where(j => j.Selected).ToList();
            if (selectedJobs.Count == 0) {
                status.Text = "没有勾选要出图的文件。";
                status.ForeColor = Ui.Warn;
                return;
            }
            RunJobList(selectedJobs, itemMap);
        }

        void RunItems(IList<ListViewItem> targetItems) {
            var itemMap = new Dictionary<DrawingJob, ListViewItem>();
            var targetJobs = new List<DrawingJob>();
            foreach (var it in targetItems) {
                var j = it.Tag as DrawingJob;
                if (j != null) { targetJobs.Add(j); itemMap[j] = it; }
            }
            if (targetJobs.Count > 0) RunJobList(targetJobs, itemMap);
        }

        string SelectedDimensionStyle() {
            var s = dimStyleBox.SelectedItem as string;
            return DrawingStyleRules.NormalizePreferredStyle(s);
        }

        void SetBusyUi(bool on) {
            foreach (var c in busyLockControls) {
                if (c != null && !c.IsDisposed) c.Enabled = !on;
            }
        }

        ListViewItem FindListItem(DrawingJob j, Dictionary<DrawingJob, ListViewItem> itemMap) {
            ListViewItem it;
            if (itemMap.TryGetValue(j, out it) && it != null && it.ListView == list) return it;
            foreach (ListViewItem cur in list.Items) {
                if (ReferenceEquals(cur.Tag, j)) { itemMap[j] = cur; return cur; }
            }
            return null;
        }

        void RunJobList(IList<DrawingJob> todo, Dictionary<DrawingJob, ListViewItem> itemMap) {
            if (busy || todo.Count == 0) return;
            if (app == null) { status.Text = "未连接到天工 CAD。"; status.ForeColor = Ui.Bad; return; }
            // 在进入批量循环前快照选项并做覆盖二次确认，防止中途误改选项或误覆写已有人工工程图
            bool optOverwrite = overwrite.Checked;
            bool optOpenAfter = openAfter.Checked;
            bool optAutoBreak = autoBreak.Checked;
            bool optAutoHoleTable = autoHoleTable.Checked;
            bool optAutoMultiSheet = autoMultiSheet;
            bool optTolPin = tolPinHoles, optTolBearing = tolBearings, optTolRail = tolGuideRails, optTolGdt = tolDatumsAndGdt, optTolRough = tolRoughness;
            bool optAutoTech = autoTechReq, optStdAudit = standardsAudit, optExportPdf = exportSameDirPdf, optExportDxf = exportSheetDxf;
            string optStyle = SelectedDimensionStyle();
            string optTemplate = (customTemplate ?? "").Trim();
            if (optTemplate.Length > 0 && !File.Exists(optTemplate)) {
                MessageBox.Show(this,
                    "当前设置的自定义工程图模板不存在：\r\n" + optTemplate + "\r\n\r\n请点「替换模板…」重新选择，或点「恢复默认」切回 " + DrawingTemplates.DefaultFileName + "。",
                    Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (optOverwrite) {
                int existingDft = 0;
                foreach (var j in todo) {
                    try { if (File.Exists(Path.ChangeExtension(j.File, ".dft"))) existingDft++; } catch { }
                }
                if (existingDft > 0) {
                    var confirm = MessageBox.Show(this,
                        "当前已勾选「覆盖已有同名工程图」，本次出图将直接替换已有的 " + existingDft + " 张同名 .dft 图纸（原文件不可撤销）。\r\n\r\n确认继续覆盖出图吗？",
                        Title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                    if (confirm != DialogResult.Yes) return;
                }
            }
            // 同目录同名不同扩展（如 Foo.asm 与 Foo.par / Foo.psm）同批出图时自动按类型区分输出文件名，避免后出覆盖先出
            var stemCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var j in todo) {
                string sk = (Path.GetDirectoryName(j.File) ?? "") + "|" + (Path.GetFileNameWithoutExtension(j.File) ?? "");
                int n; stemCounts.TryGetValue(sk, out n); stemCounts[sk] = n + 1;
            }

            busy = true;
            stop = false;
            searchDebounce.Stop();
            SetBusyUi(true);
            preview.Hold(true);
            run.Text = "停止";
            run.Enabled = true;
            close.Enabled = false;
            bar.Visible = true;
            bar.Maximum = todo.Count;
            bar.Value = 0;

            int done = 0, ok = 0;
            bool keepEach = optOpenAfter && todo.Count <= 3;
            try {
                for (int idx = 0; idx < todo.Count; idx++) {
                    if (stop) { status.Text = "已停止。"; status.ForeColor = Ui.Warn; break; }
                    var j = todo[idx];
                    status.Text = "正在出图 " + (done + 1) + "/" + todo.Count + "：" + Path.GetFileName(j.File);
                    status.ForeColor = Ui.Muted;
                    j.Status = "出图中…";
                    var it = FindListItem(j, itemMap);
                    if (it != null) { RefreshItemVisual(it); it.EnsureVisible(); }
                    Application.DoEvents();

                    bool isLast = idx == todo.Count - 1;
                    bool keep = keepEach || (optOpenAfter && isLast);
                    string stemKey = (Path.GetDirectoryName(j.File) ?? "") + "|" + (Path.GetFileNameWithoutExtension(j.File) ?? "");
                    int stemDup;
                    bool hasStemCollision = stemCounts.TryGetValue(stemKey, out stemDup) && stemDup > 1;
                    var opt = new DrawingOptions {
                        TemplatePath = optTemplate,
                        Overwrite = optOverwrite,
                        Close = !keep,
                        DimensionStyle = optStyle,
                        OutputName = hasStemCollision ? (Path.GetFileNameWithoutExtension(j.File) + "(" + j.Kind + ")") : null,
                        AutoBreakView = optAutoBreak,
                        AutoHoleTable = optAutoHoleTable,
                        AutoDetailView = optAutoMultiSheet,
                        AutoMultiSheet = optAutoMultiSheet,
                        TolPinHoles = optTolPin,
                        TolBearings = optTolBearing,
                        TolGuideRails = optTolRail,
                        TolDatumsAndGdt = optTolGdt,
                        TolRoughness = optTolRough,
                        AutoTechRequirements = optAutoTech,
                        StandardsAudit = optStdAudit,
                        ExportSameDirPdf = optExportPdf,
                        ExportSheetMetalDxf = optExportDxf
                    };
                    var o = j.Kind == "装配" ? DrawingMaker.Assembly(app, j.File, opt) : DrawingMaker.Part(app, j.File, opt);
                    j.Result = o;
                    j.Status = "";
                    if (o.Ok) {
                        ok++;
                        j.HasDrawing = DrawingBatch.HasDrawing(j.File) || (!string.IsNullOrEmpty(o.Output) && File.Exists(o.Output));
                    }
                    it = FindListItem(j, itemMap);
                    if (it != null) RefreshItemVisual(it);
                    done++;
                    bar.Value = done;
                    Application.DoEvents();
                }
                if (!stop) {
                    status.Text = "出完了：成功 " + ok + " 张" + (done - ok > 0 ? "，失败 " + (done - ok) + " 张" : "") + "。双击一行可打开对应工程图。";
                    status.ForeColor = (done - ok) > 0 ? Ui.Warn : Ui.Ok;
                }
            } catch (Exception e) {
                status.Text = "出图中断：" + e.Message;
                status.ForeColor = Ui.Bad;
                Log.Write("DrawingForm", e);
            } finally {
                busy = false;
                SetBusyUi(false);
                close.Enabled = true;
                bar.Visible = false;
                preview.Hold(false);
                UpdateSummaryAndButton();
            }
        }

        static string ResolveDrawingPath(DrawingJob j) {
            if (j == null) return "";
            if (j.Result != null && !string.IsNullOrEmpty(j.Result.Output) && File.Exists(j.Result.Output)) return j.Result.Output;
            // 与列表「已有图纸」状态列保持同一解析口径：同时支持 .dft 与 (自动).dft
            return DrawingBatch.FindDrawing(j.File);
        }

        void OpenSelectedDrawing() {
            if (busy || list.SelectedItems.Count == 0) return;
            var j = list.SelectedItems[0].Tag as DrawingJob;
            string f = ResolveDrawingPath(j);
            if (f.Length == 0) {
                status.Text = "该零件还没有对应的 .dft 工程图，可右键选择「仅为此项出图」。";
                status.ForeColor = Ui.Muted;
                return;
            }
            OpenPathInCad(f);
        }

        void OpenPathInCad(string f) {
            if (busy || string.IsNullOrEmpty(f) || !File.Exists(f) || app == null) return;
            preview.Hold(true);
            try {
                app.Documents.Open(f);
                status.Text = "已在天工中打开：" + Path.GetFileName(f);
                status.ForeColor = Ui.Ok;
            } catch (Exception e) {
                MessageBox.Show(this, "打不开：" + e.Message, Title);
            } finally {
                preview.Hold(false);
            }
        }

        static bool LoadFlag(string key, bool defVal) {
            string s = Choices.Get(key, defVal ? "1" : "0");
            return !string.Equals(s, "0", StringComparison.Ordinal);
        }

        static void SaveFlag(string key, bool val) {
            Choices.Set(key, val ? "1" : "0");
        }

        // 精简公差、绘图规范与同步导出规则弹窗（保持主窗口清爽，零新增列）
        void EditToleranceRules() {
            if (busy) return;
            using (var dlg = new Form()) {
                Ui.Shell(dlg, "智能公差与出图规范", 520, 520, 480, 480);
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.StartPosition = FormStartPosition.CenterParent;

                var stack = new VerticalStack { Dock = DockStyle.Fill, Padding = Ui.SPad(18, 14, 18, 10), Gap = Ui.S(6), AutoScroll = false };
                var note = new Label {
                    AutoSize = false, MinimumSize = new Size(0, Ui.S(34)), Tag = "autoheight", Font = Ui.F8, ForeColor = Ui.Muted, BackColor = Ui.Bg,
                    Text = "按绘图规范自动补充公差、技术要求与工艺自查（非金属/钣金/大跨距>1500mm 自动放宽门控）："
                };
                stack.Add(note);

                Func<string, bool, CheckBox> mk = (txt, on) => new CheckBox {
                    Text = txt, Checked = on, AutoSize = false, Height = Ui.S(25), Font = Ui.F9, ForeColor = Ui.Text, BackColor = Ui.Bg
                };
                var cPin = mk("定位销孔自动加 H7 + 位置度（大跨距/非金属/钣金自动门控）", tolPinHoles);
                var cBear = mk("轴承座孔 H7 / 轴承轴颈 k6 / 定位销外径 g6（非金属放宽 f8）", tolBearings);
                var cRail = mk("导轨安装面平面度 0.02 + 靠山垂直度 0.02", tolGuideRails);
                var cGdt = mk("自动标注基准（避开剖面字母 A）与大底板平面度 / 形位公差", tolDatumsAndGdt);
                var cRough = mk("配合面自动标注粗糙度（Ra3.2 / 轴承位 Ra1.6）", tolRoughness);
                var cMulti = mk("底面/背面/斜孔溢出与密孔详图自动建第 2 页", autoMultiSheet);
                foreach (var c in new[] { cPin, cBear, cRail, cGdt, cRough, cMulti }) stack.Add(c);

                var secTitle = new Label {
                    AutoSize = false, Height = Ui.S(22), Font = Ui.F9B, ForeColor = Ui.Text2, BackColor = Ui.Bg,
                    Text = "绘图规范与同步导出", TextAlign = ContentAlignment.BottomLeft
                };
                stack.Add(secTitle);
                var cTech = mk("按零件大类生成/净化技术要求（薄板去 C1、焊接件附焊高表）", autoTechReq);
                var cAudit = mk("启用工艺红线与图面门禁自查（盲孔退刀/材质处理/属性断链）", standardsAudit);
                var cPdf = mk("出图时同步在同目录导出多页 PDF", exportSameDirPdf);
                var cDxf = mk("钣金件同步导出 1:1 纯展开轮廓 DXF（同名同目录）", exportSheetDxf);
                foreach (var c in new[] { cTech, cAudit, cPdf, cDxf }) stack.Add(c);

                var barBtns = new ActionBar { Dock = DockStyle.Bottom, Height = Ui.S(54), Padding = Ui.SPad(18, 0, 18, 0) };
                var bReset = Ui.Secondary("全部默认", 88, 32);
                var bCancel = Ui.Secondary("取消", 76, 32);
                var bOk = Ui.Primary("确定", 84, 34);
                bReset.Click += (s, e) => {
                    cPin.Checked = cBear.Checked = cRail.Checked = cGdt.Checked = cRough.Checked = cMulti.Checked = true;
                    cTech.Checked = cAudit.Checked = true;
                    cPdf.Checked = cDxf.Checked = false;
                };
                bCancel.Click += (s, e) => { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };
                bOk.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; dlg.Close(); };
                barBtns.AddLeft(bReset);
                barBtns.AddRight(bCancel);
                barBtns.AddRight(bOk);
                dlg.AcceptButton = bOk;
                dlg.CancelButton = bCancel;
                dlg.Controls.Add(stack);
                dlg.Controls.Add(barBtns);

                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                tolPinHoles = cPin.Checked; SaveFlag("drawing.tol.pin", tolPinHoles);
                tolBearings = cBear.Checked; SaveFlag("drawing.tol.bearing", tolBearings);
                tolGuideRails = cRail.Checked; SaveFlag("drawing.tol.rail", tolGuideRails);
                tolDatumsAndGdt = cGdt.Checked; SaveFlag("drawing.tol.gdt", tolDatumsAndGdt);
                tolRoughness = cRough.Checked; SaveFlag("drawing.tol.rough", tolRoughness);
                autoMultiSheet = cMulti.Checked; SaveFlag("drawing.automultisheet", autoMultiSheet);
                autoTechReq = cTech.Checked; SaveFlag("drawing.autotechreq", autoTechReq);
                standardsAudit = cAudit.Checked; SaveFlag("drawing.stdaudit", standardsAudit);
                exportSameDirPdf = cPdf.Checked; SaveFlag("drawing.exportpdf", exportSameDirPdf);
                exportSheetDxf = cDxf.Checked; SaveFlag("drawing.exportsheetdxf", exportSheetDxf);
            }
        }

#if TG_DEV_BUILD
        internal int TestAddFiles(IEnumerable<string> files, bool explicitSelect) { return AppendModelFiles(files, explicitSelect); }
        internal void TestSetSearch(string text) { searchBox.Text = text ?? ""; RebuildList(); }
        internal void TestSelectMissingOnly() { SetVisibleChecked(j => !j.HasDrawing && string.IsNullOrEmpty(j.Reason)); }
        internal int TestVisibleCount { get { return list.Items.Count; } }
        internal int TestCheckedCount { get { return jobs.Count(j => j.Selected); } }
        internal string TestDimensionStyle { get { return SelectedDimensionStyle(); } }
        internal string TestCustomTemplate { get { return customTemplate; } set { customTemplate = (value ?? "").Trim(); UpdateTemplateUi(); } }
        internal bool TestAutoBreak { get { return autoBreak.Checked; } set { autoBreak.Checked = value; } }
        internal bool TestAutoHoleTable { get { return autoHoleTable.Checked; } set { autoHoleTable.Checked = value; } }
        internal void TestSetDimensionStyle(string style) {
            int idx = dimStyleBox.Items.IndexOf(DrawingStyleRules.NormalizePreferredStyle(style));
            if (idx >= 0) dimStyleBox.SelectedIndex = idx;
        }
#endif
    }
}
