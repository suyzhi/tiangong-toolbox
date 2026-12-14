using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using F = SolidEdgeFramework;
using A = SolidEdgeAssembly;

namespace TianGongCadSuite {
    // 嵌入式「标位置图」工作台控件（步骤②主界面，也供 LineupCadPageForm 复用）：
    // 把旧版左/右/顶共 19 个按钮收敛为：顶部页签条 + 超大 WYSIWYG 画布 + 右侧简洁清单，
    // 空态给出 3 个清晰入口，非高频页操作收进「管理本页 ▾」，右键画布/列表可直达单条微调。
    public sealed class LineupCadStudioPanel : Panel {
        readonly F.Application app;
        readonly A.AssemblyDocument assembly;
        readonly Func<LineupProject> getProject;
        readonly Action<LineupProject, string> commitProject;
        readonly Action<LineupRecord> locateRecord;
        readonly Action<bool> suspendOwner;
        readonly Action<string> reportStatus;

        static readonly StringFormat SfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        static readonly StringFormat SfCalloutLeft = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        static readonly StringFormat SfCalloutRight = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        LineupProject project;
        int activePageIndex = -1;
        Bitmap currentImage;
        Bitmap scaledImage;
        Size scaledImageSize;
        LineupCadPagePlan currentPlan;
        RectangleF canvasImageRect;
        RectangleF canvasPageRect;
        float canvasScale = 1f;
        bool syncing;
        bool capturing;
        readonly Timer saveDebounce = new Timer { Interval = 450 };
        bool hasPendingSave;
        string pendingSaveMsg = "";

        // 顶部页签条
        readonly Panel topBar = new Panel();
        readonly FlowLayoutPanel tabFlow = new FlowLayoutPanel();
        readonly Button btnDedupePages;
        readonly Button btnFloatCapture;
        readonly Button btnNewPage;
        readonly Button btnManagePage;
        readonly Action importExcel;
        readonly Action enterFloatingCapture;
        int lastHoverPointIdx = -1;
        readonly ContextMenuStrip newPageMenu = Ui.Menu();
        readonly ContextMenuStrip managePageMenu = Ui.Menu();
        readonly ContextMenuStrip pointMenu = Ui.Menu();

        // 空态引导
        readonly Panel emptyHost = new Panel();

        // 主编辑区（画布 + 可拖拽分隔条 + 右侧精简列表）
        readonly Panel workHost = new Panel();
        readonly Panel canvasScrollHost = new Panel();
        readonly CanvasPanel canvas = new CanvasPanel();
        readonly Panel canvasTopStrip = new Panel();
        readonly Label canvasHint = new Label();
        readonly Button btnZoomFit;
        readonly Button btnZoom130;
        readonly Button btnZoom180;
        float canvasZoomFactor = 0f; // 0 = 适应整页；>0 = 倍数放大并启用滚动条
        LineupLocationPoint draggingPoint;
        LineupLocationPoint hoveredPoint;
        bool dragWasUnresolved;
        bool dragChanged;

        readonly Panel rightPane = new Panel();
        Splitter rightSplit;
        bool userDraggedRightPane;
        readonly Label rightHeader = new Label();
        readonly TextBox pointSearchBox = new TextBox { BorderStyle = BorderStyle.FixedSingle };
        readonly Button btnPickItems;
        readonly Button btnAppendHw;
        readonly SmoothListBox pointList = new SmoothListBox();
        readonly Segmented sideSeg = new Segmented("左栏", "自动", "右栏");
        readonly Button btnTag;
        readonly Button btnLocate;
        readonly Button btnRemovePt;
        readonly ToolTip tips = new ToolTip { AutoPopDelay = 10000, InitialDelay = 250 };

        sealed class CanvasPanel : Panel {
            public CanvasPanel() {
                DoubleBuffered = true;
                ResizeRedraw = true;
                BackColor = Color.FromArgb(0xF4, 0xF5, 0xF7);
            }
        }

        sealed class PointListEntry {
            public LineupLocationPoint Point;
            public string Number = "";
            public string Description = "";
            public string SecondaryLine = "";
            public string FullLabel = "";
        }

        public LineupCadStudioPanel(
            F.Application host,
            A.AssemblyDocument doc,
            Func<LineupProject> getProjectFn,
            Action<LineupProject, string> commitProjectFn,
            Action<LineupRecord> locateRecordFn,
            Action<bool> suspendOwnerFn,
            Action<string> reportStatusFn,
            Action importExcelFn = null,
            Action enterFloatingCaptureFn = null) {

            app = host;
            assembly = doc;
            getProject = getProjectFn;
            commitProject = commitProjectFn;
            locateRecord = locateRecordFn;
            suspendOwner = suspendOwnerFn;
            reportStatus = reportStatusFn;
            importExcel = importExcelFn;
            enterFloatingCapture = enterFloatingCaptureFn;

            Dock = DockStyle.Fill;
            BackColor = Ui.Bg;
            Font = Ui.F9;

            btnDedupePages = Ui.Small("跨页去重");
            ((FlatButton)btnDedupePages).SetFore(Ui.Warn);
            btnDedupePages.Visible = false;
            btnFloatCapture = Ui.Secondary("去 CAD 摆视角", 108, 30);
            btnFloatCapture.Visible = enterFloatingCapture != null && app != null && assembly != null;
            btnNewPage = Ui.Primary("+ 新建图页 ▾", 118, 30);
            btnManagePage = Ui.Ghost("管理本页 ▾");
            ((FlatButton)btnManagePage).SetFore(Ui.Text2);
            btnZoomFit = Ui.Small("适应");
            btnZoom130 = Ui.Small("130%");
            btnZoom180 = Ui.Small("180%");
            btnPickItems = Ui.Small("选器件");
            btnAppendHw = Ui.Small("+ 补带 H/W");
            btnTag = Ui.Small("备忘");
            btnLocate = Ui.Small("CAD定位");
            btnRemovePt = Ui.Small("移除");
            ((FlatButton)btnTag).SetFore(Ui.Text2);
            ((FlatButton)btnLocate).SetFore(Ui.Text2);
            ((FlatButton)btnRemovePt).SetFore(Ui.Bad);

            BuildMenus();
            BuildLayout();
            saveDebounce.Tick += (s, e) => FlushPendingSave();
            Ui.EnableDoubleBuffer(this);
            Ui.EnableDoubleBuffer(workHost);
            Ui.EnableDoubleBuffer(canvasScrollHost);
            Ui.EnableDoubleBuffer(rightPane);
            Ui.EnableDoubleBuffer(pointList);
            SyncFromProject(true);
        }

        public bool HasPages { get { return project != null && project.CadPages != null && project.CadPages.Count > 0; } }
        public void FocusSearchBox() {
            if (pointSearchBox != null && pointSearchBox.Visible && pointSearchBox.CanFocus) {
                pointSearchBox.Focus();
                pointSearchBox.SelectAll();
            }
        }
        public void TriggerQuickCaptureCurrent() { Try(() => CreateNewPage(false)); }
        public bool TriggerQuickCaptureFromFloating() {
            try { return CreateNewPage(false); }
            catch (Exception ex) {
                MessageBox.Show(FindForm(), ex.Message, "CAD 位置图", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
        public void TriggerRecaptureCurrent() { Try(() => { RecaptureCurrentPage(); }); }
        public bool TriggerRecaptureFromFloating() {
            try { return RecaptureCurrentPage(); }
            catch (Exception ex) {
                MessageBox.Show(FindForm(), ex.Message, "CAD 位置图", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                // 销毁阶段刷盘必须容错，防止文件被占或装配已关闭导致抛异常跳过位图/定时器/菜单释放
                try { FlushPendingSave(); } catch { }
                saveDebounce.Dispose();
                DisposeImage();
                newPageMenu.Dispose();
                managePageMenu.Dispose();
                pointMenu.Dispose();
                tips.Dispose();
            }
            base.Dispose(disposing);
        }

        public void FlushPendingSave() {
            saveDebounce.Stop();
            if (!hasPendingSave) return;
            hasPendingSave = false;
            string msg = pendingSaveMsg;
            pendingSaveMsg = "";
            if (project != null) Persist(msg);
        }

        void SchedulePersist(string msg) {
            pendingSaveMsg = msg;
            hasPendingSave = true;
            saveDebounce.Stop();
            saveDebounce.Start();
            NotifySummary(msg);
        }

        // 外部切换到步骤②或 BOM 变更时刷新数据
        public void SyncFromProject(bool preservePageIndex = true) {
            FlushPendingSave();
            var latest = getProject != null ? getProject() : null;
            if (latest == null) return;
            project = LineupEntry.Clone(latest);
            if (project.CadPages == null) project.CadPages = new List<LineupCadPage>();
            int want = preservePageIndex ? activePageIndex : 0;
            if (project.CadPages.Count == 0) activePageIndex = -1;
            else if (want < 0 || want >= project.CadPages.Count) activePageIndex = 0;
            else activePageIndex = want;
            RefreshView();
        }

        void BuildMenus() {
            Action<ContextMenuStrip, string, Action> add = (m, t, act) => {
                var mi = new ToolStripMenuItem(t);
                mi.Click += (s, e) => Try(act);
                m.Items.Add(mi);
            };
            add(newPageMenu, "截取当前 CAD 画面（推荐）", () => CreateNewPage(false));
            add(newPageMenu, "切换正交等轴测并截图", () => CreateNewPage(true));
            newPageMenu.Items.Add(new ToolStripSeparator());
            add(newPageMenu, "从本地图片导入…", ImportImagePage);

            add(managePageMenu, "重拍当前页 CAD 底图", () => { RecaptureCurrentPage(); });
            add(managePageMenu, "一键均衡左右栏（恢复自动无交叉排布）", ResetAllSidesToAuto);
            add(managePageMenu, "重命名本页…", RenameCurrentPage);
            managePageMenu.Items.Add(new ToolStripSeparator());
            add(managePageMenu, "向前移一页", () => MoveCurrentPage(-1));
            add(managePageMenu, "向后移一页", () => MoveCurrentPage(1));
            managePageMenu.Items.Add(new ToolStripSeparator());
            add(managePageMenu, "删除当前页", DeleteCurrentPage);

            add(pointMenu, "放到左栏", () => SetSelectedSide("left"));
            add(pointMenu, "自动分配左右栏", () => SetSelectedSide(""));
            add(pointMenu, "放到右栏", () => SetSelectedSide("right"));
            pointMenu.Items.Add(new ToolStripSeparator());
            add(pointMenu, "填写备忘 / 接线箱号…", EditSelectedTag);
            add(pointMenu, "在 CAD 中定位该器件", LocateSelectedPointInCad);
            pointMenu.Items.Add(new ToolStripSeparator());
            add(pointMenu, "清除箭头坐标（重新点选）", ClearSelectedCoord);
            add(pointMenu, "从本页移除", RemoveSelectedPoint);
        }

        void BuildLayout() {
            // ---- 顶部页签条 ----
            topBar.Dock = DockStyle.Top;
            topBar.Height = Ui.S(46);
            topBar.BackColor = Ui.Bg;
            topBar.Padding = Ui.SPad(0, 6, 0, 6);
            topBar.Paint += (s, e) => {
                using (var p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, 0, topBar.Height - 1, topBar.Width, topBar.Height - 1);
            };

            tabFlow.Dock = DockStyle.Fill;
            tabFlow.WrapContents = false;
            tabFlow.AutoScroll = true;
            tabFlow.BackColor = Ui.Bg;
            tabFlow.Padding = Ui.SPad(0, 1, 0, 0);

            var topRight = new FlowLayoutPanel {
                Dock = DockStyle.Right, AutoSize = true, WrapContents = false,
                BackColor = Ui.Bg, Padding = Ui.SPad(6, 1, 0, 0)
            };
            btnDedupePages.Margin = Ui.SPad(0, 2, 6, 0);
            btnDedupePages.Click += (s, e) => Try(OpenCrossPageDedupe);
            tips.SetToolTip(btnDedupePages, "多张位置图包含重复编号：点击一键跨页去重，每个编号仅保留在最清晰的一页");
            btnFloatCapture.Margin = Ui.SPad(0, 0, 6, 0);
            btnFloatCapture.Click += (s, e) => Try(() => { if (enterFloatingCapture != null) enterFloatingCapture(); });
            tips.SetToolTip(btnFloatCapture, "暂时收起大窗口为右下角迷你截图条，方便自由旋转缩放天工三维后再一键截图");
            btnManagePage.Margin = Ui.SPad(0, 1, 6, 0);
            Ui.BindDropDownMenu(btnManagePage, managePageMenu);
            btnNewPage.Margin = Ui.SPad(0, 0, 0, 0);
            Ui.BindDropDownMenu(btnNewPage, newPageMenu);
            topRight.Controls.Add(btnDedupePages);
            topRight.Controls.Add(btnFloatCapture);
            topRight.Controls.Add(btnManagePage);
            topRight.Controls.Add(btnNewPage);

            topBar.Controls.Add(tabFlow);
            topBar.Controls.Add(topRight);

            // ---- 空态友好引导 ----
            emptyHost.Dock = DockStyle.Fill;
            emptyHost.BackColor = Ui.Bg;
            var emptyCard = new Card { Fill = true, Padding = Ui.SPad(28, 28, 28, 24) };
            emptyCard.Size = new Size(Ui.S(560), Ui.S(250));
            var eTitle = new Label {
                Text = "截取 CAD 视图并自动标好红色箭头",
                Font = Ui.F12B, ForeColor = Ui.Text, BackColor = Ui.Rail,
                AutoSize = false, TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Top, Height = Ui.S(34)
            };
            var eSub = new Label {
                Text = "先在天工三维把视角摆好，点下方按钮一键截图；\n已标记的 3D 模型（及气缸 H/W）会自动精准标好红箭头，也支持直接拖动红点微调！",
                Font = Ui.F9, ForeColor = Ui.Muted, BackColor = Ui.Rail,
                AutoSize = false, TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Top, Height = Ui.S(52)
            };
            var eBtnRow = new FlowLayoutPanel {
                Dock = DockStyle.Top, Height = Ui.S(52), WrapContents = false,
                BackColor = Ui.Rail, Padding = Ui.SPad(0, 10, 0, 0)
            };
            var bCur = Ui.Primary("截取当前 CAD 画面", 154, 36);
            var bFloat = Ui.Secondary("去 CAD 摆视角", 118, 36);
            var bIso = Ui.Secondary("正交等轴测截图", 122, 36);
            var bImg = Ui.Secondary("导入本地图片…", 114, 36);
            bFloat.Visible = enterFloatingCapture != null && app != null && assembly != null;
            bCur.Margin = Ui.SPad(0, 0, 8, 0);
            bFloat.Margin = Ui.SPad(0, 0, 8, 0);
            bIso.Margin = Ui.SPad(0, 0, 8, 0);
            bImg.Margin = new Padding(0);
            bCur.Click += (s, e) => Try(() => CreateNewPage(false));
            bFloat.Click += (s, e) => Try(() => { if (enterFloatingCapture != null) enterFloatingCapture(); });
            bIso.Click += (s, e) => Try(() => CreateNewPage(true));
            bImg.Click += (s, e) => Try(ImportImagePage);
            eBtnRow.Controls.AddRange(new Control[] { bCur, bFloat, bIso, bImg });
            Action centerEmptyButtons = () => {
                int sum = bCur.Width + bIso.Width + bImg.Width + Ui.S(16) + (bFloat.Visible ? (bFloat.Width + Ui.S(8)) : 0);
                int left = Math.Max(0, (eBtnRow.ClientSize.Width - sum) / 2);
                eBtnRow.Padding = new Padding(left, Ui.S(8), 0, 0);
            };
            eBtnRow.Resize += (s, e) => centerEmptyButtons();
            var eFoot = new Label {
                Text = "提示：若需要先旋转 CAD 视图再抓图，可点「去 CAD 摆视角」收起窗口；标完箭头后直接进「④ 导出 / 嵌入原表」。",
                Font = Ui.F8, ForeColor = Ui.Muted, BackColor = Ui.Rail,
                AutoSize = false, TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Bottom, Height = Ui.S(26)
            };
            emptyCard.Controls.Add(eFoot);
            emptyCard.Controls.Add(eBtnRow);
            emptyCard.Controls.Add(eSub);
            emptyCard.Controls.Add(eTitle);
            emptyHost.Controls.Add(emptyCard);
            emptyHost.Resize += (s, e) => {
                int wantCardW = bFloat.Visible ? 640 : 560;
                int w = Math.Min(Ui.S(wantCardW), Math.Max(Ui.S(360), emptyHost.ClientSize.Width - Ui.S(32)));
                int h = Ui.S(244);
                emptyCard.SetBounds((emptyHost.ClientSize.Width - w) / 2, Math.Max(Ui.S(24), (emptyHost.ClientSize.Height - h) / 2 - Ui.S(16)), w, h);
                centerEmptyButtons();
            };

            // ---- 主编辑区（左侧超大画布 + 右侧极简列表） ----
            workHost.Dock = DockStyle.Fill;
            workHost.BackColor = Ui.Bg;

            var centerPane = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(0xF4, 0xF5, 0xF7) };
            canvasTopStrip.Dock = DockStyle.Top;
            canvasTopStrip.Height = Ui.S(32);
            canvasTopStrip.BackColor = Color.FromArgb(0xF5, 0xF6, 0xFA);
            canvasTopStrip.Padding = Ui.SPad(10, 0, 8, 0);

            canvasHint.Dock = DockStyle.Fill;
            canvasHint.BackColor = Color.Transparent;
            canvasHint.ForeColor = Ui.Text2;
            canvasHint.Font = Ui.F8;
            canvasHint.TextAlign = ContentAlignment.MiddleLeft;
            canvasHint.AutoEllipsis = true;

            var zoomFlow = new FlowLayoutPanel {
                Dock = DockStyle.Right, AutoSize = true, WrapContents = false, BackColor = canvasTopStrip.BackColor, Padding = Ui.SPad(6, 3, 0, 0)
            };
            btnZoomFit.Margin = Ui.SPad(0, 0, 3, 0);
            btnZoom130.Margin = Ui.SPad(0, 0, 3, 0);
            btnZoom180.Margin = new Padding(0);
            btnZoomFit.Click += (s, e) => SetCanvasZoom(0f);
            btnZoom130.Click += (s, e) => SetCanvasZoom(1.3f);
            btnZoom180.Click += (s, e) => SetCanvasZoom(1.8f);
            tips.SetToolTip(btnZoomFit, "整页适应画布（也支持 Ctrl+滚轮缩放）");
            tips.SetToolTip(btnZoom130, "放大至 130% 便于精细调整密集箭头");
            tips.SetToolTip(btnZoom180, "放大至 180% 便于精准定位小传感器");
            zoomFlow.Controls.AddRange(new Control[] { btnZoomFit, btnZoom130, btnZoom180 });
            canvasTopStrip.Controls.Add(canvasHint);
            canvasTopStrip.Controls.Add(zoomFlow);
            centerPane.Resize += (s, e) => { UpdateCanvasHint(); UpdateCanvasBoundsForZoom(); };

            canvasScrollHost.Dock = DockStyle.Fill;
            canvasScrollHost.BackColor = Color.FromArgb(0xF4, 0xF5, 0xF7);
            canvasScrollHost.AutoScroll = true;
            canvasScrollHost.Resize += (s, e) => UpdateCanvasBoundsForZoom();
            canvasScrollHost.MouseWheel += CanvasMouseWheel;

            canvas.Dock = DockStyle.Fill;
            canvas.Cursor = Cursors.Cross;
            canvas.TabStop = true;
            canvas.Paint += PaintCanvas;
            canvas.MouseDown += CanvasMouseDown;
            canvas.MouseMove += CanvasMouseMove;
            canvas.MouseUp += CanvasMouseUp;
            canvas.MouseEnter += (s, e) => { if (Form.ActiveForm == FindForm() && !(FindForm() != null && FindForm().ActiveControl is TextBoxBase)) canvas.Focus(); };
            canvas.MouseLeave += (s, e) => { if (hoveredPoint != null) { hoveredPoint = null; canvas.Invalidate(); } };
            canvas.MouseWheel += CanvasMouseWheel;
            canvasScrollHost.Controls.Add(canvas);
            centerPane.Controls.Add(canvasScrollHost);
            centerPane.Controls.Add(canvasTopStrip);
            UpdateZoomButtonsVisual();

            int savedRightW;
            int initRightW = 264;
            if (int.TryParse(Choices.Get("lineup.cadright.w", ""), out savedRightW) && savedRightW >= 220 && savedRightW <= 420) {
                initRightW = savedRightW;
                userDraggedRightPane = true;
            }
            rightPane.Dock = DockStyle.Right;
            rightPane.Width = Ui.S(initRightW);
            rightPane.BackColor = Ui.Bg;
            rightPane.Padding = Ui.SPad(10, 6, 0, 0);
            rightPane.Paint += (s, e) => {
                using (var p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, 0, 0, 0, rightPane.Height);
            };
            rightSplit = new Splitter { Dock = DockStyle.Right, Width = Ui.S(6), MinSize = Ui.S(220), MinExtra = Ui.S(420), BackColor = Ui.Bg };
            rightSplit.SplitterMoved += (s, e) => {
                userDraggedRightPane = true;
                int lw = (int)Math.Round(rightPane.Width / Math.Max(1f, Ui.DpiScale));
                if (lw >= 220 && lw <= 420) Choices.Set("lineup.cadright.w", lw.ToString(System.Globalization.CultureInfo.InvariantCulture));
                canvas.Invalidate();
            };

            var rHeadRow = new Panel { Dock = DockStyle.Top, Height = Ui.S(32), BackColor = Ui.Bg };
            rightHeader.Dock = DockStyle.Fill;
            rightHeader.Font = Ui.F9B;
            rightHeader.ForeColor = Ui.Text;
            rightHeader.TextAlign = ContentAlignment.MiddleLeft;
            rightHeader.Text = "本页标注项";
            btnPickItems.Dock = DockStyle.Right;
            btnPickItems.Click += (s, e) => Try(EditPagePointsDialog);
            rHeadRow.Controls.Add(rightHeader);
            rHeadRow.Controls.Add(btnPickItems);

            var rSubRow = new Panel { Dock = DockStyle.Top, Height = Ui.S(28), BackColor = Ui.Bg, Visible = false };
            btnAppendHw.Dock = DockStyle.Left;
            btnAppendHw.Click += (s, e) => Try(AppendCylinderSensorsToPage);
            rSubRow.Controls.Add(btnAppendHw);
            btnAppendHw.Tag = rSubRow;

            var rSearchRow = new Panel { Dock = DockStyle.Top, Height = Ui.S(30), BackColor = Ui.Bg, Padding = Ui.SPad(0, 2, 0, 4) };
            pointSearchBox.Dock = DockStyle.Fill;
            pointSearchBox.Font = Ui.F8;
            pointSearchBox.TextChanged += (s, e) => RefreshPoints(CurrentPoint() == null ? null : CurrentPoint().Id);
            tips.SetToolTip(pointSearchBox, "输入编号、名称或型号快速筛选本页标注项");
            rSearchRow.Controls.Add(pointSearchBox);

            pointList.Dock = DockStyle.Fill;
            pointList.BorderStyle = BorderStyle.None;
            pointList.BackColor = Ui.Bg;
            pointList.DrawMode = DrawMode.OwnerDrawFixed;
            pointList.ItemHeight = Ui.S(42);
            pointList.IntegralHeight = false;
            pointList.DrawItem += DrawPointListItem;
            pointList.SelectedIndexChanged += (s, e) => {
                SyncSideControl();
                UpdateCanvasHint();
                canvas.Invalidate();
            };
            pointList.MouseUp += (s, e) => {
                if (e.Button != MouseButtons.Right) return;
                int idx = pointList.IndexFromPoint(e.Location);
                if (idx >= 0 && idx < pointList.Items.Count) {
                    pointList.SelectedIndex = idx;
                    pointMenu.Show(pointList, e.Location);
                }
            };
            pointList.MouseMove += (s, e) => {
                int idx = pointList.IndexFromPoint(e.Location);
                if (idx == lastHoverPointIdx) return;
                lastHoverPointIdx = idx;
                if (idx >= 0 && idx < pointList.Items.Count) {
                    var en = pointList.Items[idx] as PointListEntry;
                    tips.SetToolTip(pointList, en != null ? en.FullLabel : "");
                } else {
                    tips.SetToolTip(pointList, "");
                }
            };

            var rFooter = new Panel { Dock = DockStyle.Bottom, Height = Ui.S(76), BackColor = Ui.Bg, Padding = Ui.SPad(0, 8, 0, 2) };
            rFooter.Paint += (s, e) => {
                using (var p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, 0, 0, rFooter.Width, 0);
            };
            sideSeg.Dock = DockStyle.Top;
            sideSeg.Height = Ui.S(30);
            sideSeg.SelectedIndexChanged += (s, e) => {
                if (syncing) return;
                string side = sideSeg.SelectedIndex == 0 ? "left" : sideSeg.SelectedIndex == 2 ? "right" : "";
                Try(() => SetSelectedSide(side));
            };
            var miniOps = new FlowLayoutPanel {
                Dock = DockStyle.Bottom, Height = Ui.S(30), WrapContents = false, BackColor = Ui.Bg, Padding = Ui.SPad(0, 2, 0, 0)
            };
            btnTag.Margin = Ui.SPad(0, 0, 4, 0);
            btnLocate.Margin = Ui.SPad(0, 0, 4, 0);
            btnRemovePt.Margin = Ui.SPad(0, 0, 0, 0);
            btnTag.Click += (s, e) => Try(EditSelectedTag);
            btnLocate.Click += (s, e) => Try(LocateSelectedPointInCad);
            btnRemovePt.Click += (s, e) => Try(RemoveSelectedPoint);
            miniOps.Controls.AddRange(new Control[] { btnTag, btnLocate, btnRemovePt });
            rFooter.Controls.Add(sideSeg);
            rFooter.Controls.Add(miniOps);

            pointList.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Delete) { e.SuppressKeyPress = true; Try(ClearSelectedCoord); }
                else if (e.KeyCode == Keys.Left) { e.SuppressKeyPress = true; Try(() => SetSelectedSide("left")); }
                else if (e.KeyCode == Keys.Right) { e.SuppressKeyPress = true; Try(() => SetSelectedSide("right")); }
            };

            rightPane.Controls.Add(pointList);
            rightPane.Controls.Add(rSearchRow);
            rightPane.Controls.Add(rSubRow);
            rightPane.Controls.Add(rHeadRow);
            rightPane.Controls.Add(rFooter);

            workHost.Controls.Add(centerPane);
            workHost.Controls.Add(rightSplit);
            workHost.Controls.Add(rightPane);
            workHost.Resize += (s, e) => {
                int w = workHost.ClientSize.Width;
                if (w < Ui.S(400)) return;
                int maxR = Math.Max(Ui.S(220), w - Ui.S(440));
                if (!userDraggedRightPane) {
                    int target = w < Ui.S(980) ? Ui.S(232) : (w > Ui.S(1580) ? Ui.S(310) : Ui.S(264));
                    target = Math.Min(target, maxR);
                    if (Math.Abs(rightPane.Width - target) > Ui.S(4)) rightPane.Width = target;
                } else if (rightPane.Width > maxR) {
                    rightPane.Width = maxR;
                }
                canvas.Invalidate();
            };

            Controls.Add(workHost);
            Controls.Add(emptyHost);
            Controls.Add(topBar);
        }

        void DrawPointListItem(object sender, DrawItemEventArgs e) {
            if (e.Index < 0 || e.Index >= pointList.Items.Count) return;
            var g = e.Graphics;
            var entry = (PointListEntry)pointList.Items[e.Index];
            var pt = entry.Point;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            var outer = e.Bounds;
            g.FillRectangle(Ui.CachedBrush(Ui.Bg), outer);
            var card = new Rectangle(outer.X + 1, outer.Y + 2, outer.Width - 3, outer.Height - 4);
            if (selected) {
                Ui.FillRound(g, card, Ui.S(7), Ui.AccentSoft);
                Ui.DrawRound(g, card, Ui.S(7), Ui.AccentRing, 1);
            }

            // 左侧状态徽标：绿勾=已定位，橙点=待点选
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int ds = Ui.S(14);
            int cx = card.X + Ui.S(8), cy = card.Y + (card.Height - ds) / 2;
            var circle = new Rectangle(cx, cy, ds, ds);
            if (pt.State == "ok") {
                g.FillEllipse(Ui.CachedBrush(Ui.OkSoft), circle);
                Ui.DrawCheck(g, Rectangle.Inflate(circle, -Ui.S(3), -Ui.S(3)), Ui.Ok, 1.5f);
            } else {
                g.FillEllipse(Ui.CachedBrush(Ui.WarnSoft), circle);
                int dot = Ui.S(6);
                g.FillEllipse(Ui.CachedBrush(Color.FromArgb(0xD9, 0x77, 0x06)), cx + (ds - dot) / 2, cy + (ds - dot) / 2, dot, dot);
            }
            g.SmoothingMode = SmoothingMode.Default;

            int tx = cx + ds + Ui.S(8);
            int rightPad = Ui.S(34);
            string sideText = pt.Side == "left" ? "左" : pt.Side == "right" ? "右" : "";
            string numText = !string.IsNullOrWhiteSpace(entry.Number) ? entry.Number : (pt.Number ?? "");
            string title = numText + (string.IsNullOrWhiteSpace(pt.Tag) ? "" : " [" + pt.Tag.Trim() + "]");
            string sub = !string.IsNullOrWhiteSpace(entry.SecondaryLine)
                ? entry.SecondaryLine
                : (string.IsNullOrWhiteSpace(entry.Description)
                    ? (pt.State == "ok" ? "已定位" : "点左图设置箭头")
                    : entry.Description);

            TextRenderer.DrawText(g, title, selected ? Ui.F9B : Ui.F9,
                new Rectangle(tx, card.Y + Ui.S(3), Math.Max(10, card.Right - tx - rightPad), Ui.S(18)),
                selected ? Ui.Accent : Ui.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, sub, Ui.F8,
                new Rectangle(tx, card.Y + Ui.S(20), Math.Max(10, card.Right - tx - Ui.S(8)), Ui.S(16)),
                pt.State == "ok" ? Ui.Muted : Ui.Warn, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (sideText.Length > 0) {
                TextRenderer.DrawText(g, sideText, Ui.F8,
                    new Rectangle(card.Right - rightPad, card.Y + Ui.S(3), Ui.S(26), Ui.S(18)),
                    Ui.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
        }

        LineupCadPage CurrentPage() {
            if (project == null || project.CadPages == null || activePageIndex < 0 || activePageIndex >= project.CadPages.Count) return null;
            return project.CadPages[activePageIndex];
        }

        LineupLocationPoint CurrentPoint() {
            var item = pointList.SelectedItem as PointListEntry;
            return item == null ? null : item.Point;
        }

        void RefreshView() {
            RebuildPageTabs();
            bool hasPages = project != null && project.CadPages != null && project.CadPages.Count > 0;
            topBar.Visible = hasPages;
            btnManagePage.Visible = hasPages;
            emptyHost.Visible = !hasPages;
            workHost.Visible = hasPages;
            if (!hasPages) {
                DisposeImage();
                currentPlan = null;
                NotifySummary("尚无位置图页");
                return;
            }
            LoadActivePageImage();
            RefreshPoints(null);
            UpdateDedupeButton();
        }

        void UpdateDedupeButton() {
            if (btnDedupePages == null || project == null) return;
            var dups = LineupWorkflowOps.FindCrossPageDuplicates(project);
            bool hasDups = dups.Count > 0;
            btnDedupePages.Visible = hasDups;
            if (hasDups) {
                string txt = "跨页去重 (" + dups.Count + ")";
                if (btnDedupePages.Text != txt) {
                    btnDedupePages.Text = txt;
                    Ui.FitButton(btnDedupePages);
                }
            }
        }

        void OpenCrossPageDedupe() {
            if (project == null) return;
            FlushPendingSave();
            var keepMap = ShowCrossPageDedupeDialog(FindForm(), project, null, false);
            if (keepMap == null || keepMap.Count == 0) return;
            int removed = LineupWorkflowOps.ApplyDeduplication(project, keepMap, null);
            if (removed > 0) {
                Persist("跨页去重完成：已移除 " + removed + " 处重复标注");
                RefreshView();
            } else {
                UpdateDedupeButton();
            }
        }

        // 供「标位置图」工具栏与「嵌入原表格 / 导出 Excel」前统一复用的跨页编号去重对话框：
        // 返回 null 表示取消；返回空字典表示“暂不去重直接继续”；返回非空映射表示按选定保留页执行去重。
        internal static Dictionary<string, int> ShowCrossPageDedupeDialog(
            IWin32Window owner,
            LineupProject proj,
            List<int> scopePageIndices,
            bool allowSkipContinue) {

            var groups = LineupWorkflowOps.FindCrossPageDuplicates(proj, scopePageIndices);
            if (groups.Count == 0) return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            using (var d = new Form()) {
                Ui.Shell(d, "跨页重复编号去重（共 " + groups.Count + " 个编号）", 760, 480, 620, 380);
                d.FormBorderStyle = FormBorderStyle.Sizable;

                var top = new Panel { Dock = DockStyle.Top, Height = Ui.S(52), Padding = Ui.SPad(16, 10, 16, 6), BackColor = Ui.Rail };
                top.Controls.Add(new Label {
                    Dock = DockStyle.Fill, Font = Ui.F8, ForeColor = Ui.Text2, BackColor = Ui.Rail,
                    Text = "以下编号出现在多张位置图中。系统已自动优先淘汰未定位项并默认保留后建的局部图；\n你也可以在右侧下拉框里逐条改选要保留的图页，点击「应用去重」后其余图页中的重复编号将被移除。"
                });
                top.Paint += (s, e) => { using (var pen = new Pen(Ui.Line)) e.Graphics.DrawLine(pen, 0, top.Height - 1, top.Width, top.Height - 1); };

                var body = new Panel { Dock = DockStyle.Fill, Padding = Ui.SPad(16, 10, 16, 8), BackColor = Ui.Bg };
                var dgv = new DataGridView {
                    Dock = DockStyle.Fill,
                    AllowUserToAddRows = false,
                    AllowUserToDeleteRows = false,
                    RowHeadersVisible = false,
                    BackgroundColor = Color.White,
                    BorderStyle = BorderStyle.FixedSingle,
                    SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                    MultiSelect = false,
                    EnableHeadersVisualStyles = false,
                    EditMode = DataGridViewEditMode.EditOnEnter
                };
                dgv.ColumnHeadersDefaultCellStyle.BackColor = Ui.Rail;
                dgv.ColumnHeadersDefaultCellStyle.ForeColor = Ui.Muted;
                dgv.ColumnHeadersDefaultCellStyle.Font = Ui.F8;
                dgv.DefaultCellStyle.Font = Ui.F9;
                dgv.RowTemplate.Height = Ui.S(32);

                dgv.Columns.Add(new DataGridViewTextBoxColumn {
                    Name = "编号与器件", HeaderText = "重复编号（含名称 / 型号 / 所属气缸）",
                    ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable
                });
                dgv.Columns.Add(new DataGridViewTextBoxColumn {
                    Name = "出现页", HeaderText = "出现于",
                    ReadOnly = true, Width = Ui.S(165), SortMode = DataGridViewColumnSortMode.NotSortable
                });
                var keepCol = new DataGridViewComboBoxColumn {
                    Name = "保留页", HeaderText = "保留在哪一页（点此可改选）",
                    Width = Ui.S(220), FlatStyle = FlatStyle.Flat, SortMode = DataGridViewColumnSortMode.NotSortable
                };
                dgv.Columns.Add(keepCol);

                var rowChoices = new List<List<KeyValuePair<int, string>>>(groups.Count);
                for (int i = 0; i < groups.Count; i++) {
                    var grp = groups[i];
                    var choices = new List<KeyValuePair<int, string>>();
                    foreach (var occ in grp.Occurrences) {
                        string lbl = "第" + (occ.PageIndex + 1) + "页 · " + occ.PageName + (occ.IsLocated ? "（已定位）" : "（未定位）");
                        choices.Add(new KeyValuePair<int, string>(occ.PageIndex, lbl));
                    }
                    rowChoices.Add(choices);

                    string appear = string.Join("、", grp.Occurrences.Select(o => o.PageName).ToArray());
                    int rIdx = dgv.Rows.Add(grp.DisplayLabel, appear, null);
                    var cbCell = (DataGridViewComboBoxCell)dgv.Rows[rIdx].Cells[2];
                    foreach (var ch in choices) cbCell.Items.Add(ch.Value);
                    var defChoice = choices.FirstOrDefault(c => c.Key == grp.RecommendedKeepPageIndex);
                    cbCell.Value = !string.IsNullOrEmpty(defChoice.Value) ? defChoice.Value : choices[choices.Count - 1].Value;
                }
                dgv.CurrentCellDirtyStateChanged += (s, e) => {
                    if (dgv.IsCurrentCellDirty) dgv.CommitEdit(DataGridViewDataErrorContexts.Commit);
                };
                dgv.DataError += (s, e) => { e.ThrowException = false; };
                body.Controls.Add(dgv);

                bool applyDedupe = false;
                bool skipContinue = false;
                var footer = new ActionBar { Dock = DockStyle.Bottom, Height = Ui.S(58), Padding = Ui.SPad(16, 0, 16, 0) };
                var btnApply = Ui.Primary("应用去重（保留唯一）", 156, 36);
                btnApply.Click += (s, e) => { dgv.EndEdit(); applyDedupe = true; d.DialogResult = DialogResult.OK; d.Close(); };
                var btnCancel = Ui.Secondary("取消", 76, 34);
                btnCancel.Click += (s, e) => { d.DialogResult = DialogResult.Cancel; d.Close(); };
                footer.AddRight(btnCancel);
                if (allowSkipContinue) {
                    var btnSkip = Ui.Secondary("暂不去重直接继续", 136, 34);
                    btnSkip.Click += (s, e) => { skipContinue = true; d.DialogResult = DialogResult.OK; d.Close(); };
                    footer.AddRight(btnSkip);
                }
                footer.AddRight(btnApply);
                footer.Status.Text = "共 " + groups.Count + " 个编号在多页重复";
                d.AcceptButton = btnApply;
                d.CancelButton = btnCancel;

                d.Controls.Add(body);
                d.Controls.Add(top);
                d.Controls.Add(footer);

                if (d.ShowDialog(owner) != DialogResult.OK) return null;
                if (skipContinue || !applyDedupe) return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                dgv.EndEdit();
                var res = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < groups.Count; i++) {
                    string sel = Convert.ToString(dgv.Rows[i].Cells[2].Value ?? "");
                    var hit = rowChoices[i].FirstOrDefault(c => string.Equals(c.Value, sel, StringComparison.Ordinal));
                    res[groups[i].Number] = !string.IsNullOrEmpty(hit.Value) ? hit.Key : groups[i].RecommendedKeepPageIndex;
                }
                return res;
            }
        }

        void RebuildPageTabs() {
            tabFlow.SuspendLayout();
            Ui.DisposeChildren(tabFlow);
            var pages = project != null && project.CadPages != null ? project.CadPages : new List<LineupCadPage>();
            for (int i = 0; i < pages.Count; i++) {
                int idx = i;
                var pg = pages[i];
                int total = pg.Points == null ? 0 : pg.Points.Count;
                int ok = pg.Points == null ? 0 : pg.Points.Count(p => p.State == "ok");
                string label = (string.IsNullOrWhiteSpace(pg.Name) ? "图页" + (i + 1) : pg.Name) + "  " + ok + "/" + total;
                bool active = i == activePageIndex;
                var tab = new FlatButton(
                    label,
                    active ? Ui.AccentSoft : Ui.Subtle,
                    active ? Ui.Accent : Ui.Text2,
                    active ? Ui.AccentRing : Ui.Line,
                    TextRenderer.MeasureText(label, Ui.F9B).Width + Ui.S(24),
                    Ui.S(30));
                tab.Font = active ? Ui.F9B : Ui.F9;
                tab.Margin = Ui.SPad(0, 0, 6, 0);
                tab.Click += (s, e) => {
                    if (activePageIndex != idx) {
                        FlushPendingSave();
                        activePageIndex = idx;
                        SetCanvasZoom(0f);
                        RefreshView();
                    }
                };
                tabFlow.Controls.Add(tab);
            }
            tabFlow.ResumeLayout();
        }

        void UpdateActivePageTabLabel() {
            var pg = CurrentPage();
            if (pg == null || activePageIndex < 0 || activePageIndex >= tabFlow.Controls.Count) return;
            var tab = tabFlow.Controls[activePageIndex] as FlatButton;
            if (tab == null) return;
            int total = pg.Points == null ? 0 : pg.Points.Count;
            int ok = pg.Points == null ? 0 : pg.Points.Count(p => p.State == "ok");
            string label = (string.IsNullOrWhiteSpace(pg.Name) ? "图页" + (activePageIndex + 1) : pg.Name) + "  " + ok + "/" + total;
            if (tab.Text != label) {
                tab.Text = label;
                tab.Width = TextRenderer.MeasureText(label, Ui.F9B).Width + Ui.S(24);
            }
            rightHeader.Text = ok < total
                ? ("本页器件 (" + ok + "/" + total + " · 待点 " + (total - ok) + ")")
                : ("本页器件 (" + ok + "/" + total + " ✓)");
            rightHeader.ForeColor = ok < total ? Ui.Warn : Ui.Ok;
        }

        void LoadActivePageImage() {
            var pg = CurrentPage();
            DisposeImage();
            if (pg == null) return;
            string path = LineupProject.ResolveCadImagePath(project.AssemblyFile, pg.ImageFile);
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) {
                try {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var tmp = Image.FromStream(fs)) {
                        currentImage = new Bitmap(tmp);
                    }
                    if (pg.Width <= 0) pg.Width = currentImage.Width;
                    if (pg.Height <= 0) pg.Height = currentImage.Height;
                } catch { }
            }
        }

        Dictionary<string, LineupRecord> BuildRecordMapById() {
            var byId = new Dictionary<string, LineupRecord>(StringComparer.Ordinal);
            if (project != null && project.Records != null) {
                foreach (var r in project.Records)
                    if (r != null && !string.IsNullOrEmpty(r.Id) && !byId.ContainsKey(r.Id)) byId[r.Id] = r;
            }
            return byId;
        }

        void RefreshPoints(string selectId) {
            var pg = CurrentPage();
            var byId = BuildRecordMapById();
            string q = (pointSearchBox.Text ?? "").Trim();
            pointList.BeginUpdate();
            pointList.Items.Clear();
            int ok = 0, total = 0;
            if (pg != null && pg.Points != null) {
                total = pg.Points.Count;
                foreach (var pt in pg.Points) {
                    if (pt.State == "ok") ok++;
                    LineupRecord rec;
                    bool hasRec = byId.TryGetValue(pt.Id ?? "", out rec);
                    // 同步 BOM 最新编号与描述，避免重编号/换岛/一阀多缸后画布显示新号而右侧列表仍留旧号
                    string num = hasRec && !string.IsNullOrWhiteSpace(rec.Number) ? rec.Number.Trim() : (pt.Number ?? "").Trim();
                    if (num.Length > 0) pt.Number = num;
                    string desc = hasRec ? (rec.Description ?? "") : (pt.Description ?? "");
                    string sec = LineupWorkflowOps.FormatPointSecondary(project, rec, pt);
                    string full = LineupWorkflowOps.FormatPointFullLabel(project, rec, pt);
                    if (q.Length > 0) {
                        string mech = hasRec ? LineupWorkflowOps.RecordMechanism(rec) : "";
                        string hay = num + " " + desc + " " + sec + " " + full + " " + mech;
                        if (hay.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    }
                    pointList.Items.Add(new PointListEntry { Point = pt, Number = num, Description = desc, SecondaryLine = sec, FullLabel = full });
                }
            }
            pointList.EndUpdate();

            rightHeader.Text = ok < total
                ? ("本页器件 (" + ok + "/" + total + " · 待点 " + (total - ok) + ")")
                : (total > 0 ? "本页器件 (" + ok + "/" + total + " ✓)" : "本页器件 (0)");
            rightHeader.ForeColor = total == 0 ? Ui.Text : (ok < total ? Ui.Warn : Ui.Ok);
            UpdateAppendHwVisibility();

            if (selectId != null) {
                int idxMatch = -1;
                for (int i = 0; i < pointList.Items.Count; i++) {
                    if (((PointListEntry)pointList.Items[i]).Point.Id == selectId) { idxMatch = i; break; }
                }
                if (idxMatch >= 0) pointList.SelectedIndex = idxMatch;
                else if (pointList.Items.Count > 0) pointList.SelectedIndex = 0;
            } else if (pointList.Items.Count > 0) {
                int firstUnresolved = -1;
                for (int i = 0; i < pointList.Items.Count; i++) {
                    if (((PointListEntry)pointList.Items[i]).Point.State != "ok") { firstUnresolved = i; break; }
                }
                pointList.SelectedIndex = firstUnresolved >= 0 ? firstUnresolved : 0;
            }

            SyncSideControl();
            RebuildPlan();
            UpdateCanvasHint();
            UpdateDedupeButton();
            canvas.Invalidate();
            NotifySummary("就绪");
        }

        // 只在本页有气缸且 BOM 中存在尚未加入本页的 H/W 传感器时才显示「+ 补带 H/W」
        void UpdateAppendHwVisibility() {
            var host = btnAppendHw.Tag as Panel;
            if (host == null) return;
            var pg = CurrentPage();
            if (pg == null || pg.Points == null) { host.Visible = false; return; }
            var existingIds = new HashSet<string>(pg.Points.Select(p => p.Id));
            var byId = BuildRecordMapById();
            var sensors = project.Records.Where(r => LineupTableData.Category(r.Category) == "气缸传感器" && !existingIds.Contains(r.Id)).ToList();
            bool hasCandidate = false;
            if (sensors.Count > 0) {
                foreach (var pt in pg.Points) {
                    LineupRecord rec;
                    bool isCyl = (byId.TryGetValue(pt.Id ?? "", out rec) && LineupTableData.Category(rec.Category) == "气缸")
                        || LineupTableData.Category(pt.Category) == "气缸";
                    if (!isCyl) continue;
                    string cn = (rec != null && !string.IsNullOrWhiteSpace(rec.Number) ? rec.Number : pt.Number ?? "").Trim();
                    if (sensors.Any(s => (!string.IsNullOrEmpty(pt.Id) && s.CylinderId == pt.Id)
                        || (cn.Length > 0 && (s.Number ?? "").Trim().StartsWith(cn, StringComparison.OrdinalIgnoreCase)))) {
                        hasCandidate = true;
                        break;
                    }
                }
            }
            host.Visible = hasCandidate;
        }

        void SyncSideControl() {
            var pt = CurrentPoint();
            bool has = pt != null;
            LineupRecord rec = null;
            if (has) BuildRecordMapById().TryGetValue(pt.Id ?? "", out rec);
            sideSeg.Enabled = has;
            btnTag.Enabled = has;
            btnLocate.Enabled = has && app != null && rec != null && !string.IsNullOrEmpty(rec.ReferenceKey);
            btnRemovePt.Enabled = has;
            if (!has) return;
            syncing = true;
            sideSeg.SelectedIndex = pt.Side == "left" ? 0 : pt.Side == "right" ? 2 : 1;
            syncing = false;
        }

        void RebuildPlan() {
            var pg = CurrentPage();
            if (pg == null) { currentPlan = null; return; }
            var byId = new Dictionary<string, LineupRecord>();
            var byNum = new Dictionary<string, LineupRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in project.Records) {
                if (!byId.ContainsKey(r.Id)) byId[r.Id] = r;
                string k = (r.Number ?? "").Trim();
                if (k.Length > 0 && !byNum.ContainsKey(k)) byNum[k] = r;
            }
            currentPlan = LineupCadLayout.Solve(pg, 1, byId, byNum, null);
        }

        void UpdateCanvasHint() {
            var entry = pointList.SelectedItem as PointListEntry;
            var pt = entry == null ? null : entry.Point;
            string num = entry != null && !string.IsNullOrWhiteSpace(entry.FullLabel)
                ? entry.FullLabel
                : (entry != null && !string.IsNullOrWhiteSpace(entry.Number) ? entry.Number : (pt == null ? "" : (pt.Number ?? "")));
            canvasHint.AutoEllipsis = true;
            int w = canvasHint.Parent != null && canvasHint.Parent.ClientSize.Width > 0 ? canvasHint.Parent.ClientSize.Width : canvasHint.Width;
            bool compact = w > 0 && w < Ui.S(760);
            string fullText;
            string nextText;
            if (CurrentPage() == null) {
                fullText = "点击右上角「+ 新建图页 ▾」截取当前 CAD 视角或导入图片。";
                nextText = fullText;
            } else if (pt == null) {
                fullText = "本页还没有器件，点击右侧「选器件…」勾选要标注的 BOM 项。";
                nextText = fullText;
            } else if (pt.State == "ok") {
                fullText = "已定位「" + num + "」 · 直接拖动红点可微调箭头，或左键点图重设 · 右键换栏/备忘 · Ctrl+滚轮缩放";
                nextText = compact ? ("已定位「" + num + "」 · 拖动红点微调 · 右键改栏") : fullText;
            } else {
                fullText = "待定位「" + num + "」 · 直接在下方三维图上左键点选/拖动箭头落点（点完自动跳下一条）";
                nextText = compact ? ("待定位「" + num + "」 · 左键点图落点（自动跳下一条）") : fullText;
            }
            if (canvasHint.Text != nextText) canvasHint.Text = nextText;
            if (tips.GetToolTip(canvasHint) != fullText) tips.SetToolTip(canvasHint, fullText);
        }

        void Persist(string msg) {
            // 即时保存前先取消尚未触发的防抖定时器，防止 450ms 内再触发二次落盘、压入重复撤销栈并覆盖状态栏
            saveDebounce.Stop();
            hasPendingSave = false;
            pendingSaveMsg = "";
            if (commitProject != null) commitProject(LineupEntry.Clone(project), msg);
            NotifySummary(msg);
        }

        void NotifySummary(string msg) {
            if (reportStatus == null || project == null) return;
            var pages = project.CadPages ?? new List<LineupCadPage>();
            var byId = BuildRecordMapById();
            var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pg in pages) {
                if (pg == null || pg.Points == null) continue;
                foreach (var pt in pg.Points) {
                    if (pt == null) continue;
                    LineupRecord rec;
                    string num = (!string.IsNullOrEmpty(pt.Id) && byId.TryGetValue(pt.Id, out rec) && !string.IsNullOrWhiteSpace(rec.Number))
                        ? rec.Number.Trim()
                        : (pt.Number ?? "").Trim();
                    if (num.Length > 0) covered.Add(num);
                }
            }
            int totalBom = project.Records.Count(r => LineupTableData.Categories.Contains(LineupTableData.Category(r.Category)) && !string.IsNullOrWhiteSpace(r.Number));
            reportStatus(msg + " · 共 " + pages.Count + " 页位置图 · 已标 " + covered.Count + " / " + totalBom + " 项");
        }

        // ==================== WYSIWYG 预览画布绘制（与 Excel 导出完全同源） ====================
        void PaintCanvas(object sender, PaintEventArgs e) {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(Color.FromArgb(0xF4, 0xF5, 0xF7));
            if (currentPlan == null) return;

            int pad = Ui.S(14);
            float availW = Math.Max(100, canvas.ClientSize.Width - pad * 2);
            float availH = Math.Max(100, canvas.ClientSize.Height - pad * 2);
            float pageW = currentPlan.TotalWidthEmu;
            float pageH = currentPlan.TotalHeightEmu;
            canvasScale = Math.Min(availW / pageW, availH / pageH);
            float drawW = pageW * canvasScale;
            float drawH = pageH * canvasScale;
            float ox = pad + (availW - drawW) / 2f;
            float oy = pad + (availH - drawH) / 2f;
            canvasPageRect = new RectangleF(ox, oy, drawW, drawH);

            // 白纸底板与柔边
            g.FillRectangle(Ui.CachedBrush(Color.FromArgb(14, 0, 0, 0)), ox + 2, oy + 2, drawW, drawH);
            g.FillRectangle(Brushes.White, canvasPageRect);
            g.DrawRectangle(Ui.CachedPen(Color.FromArgb(0xD4, 0xD4, 0xD8), 1f), ox, oy, drawW, drawH);

            // 头部标题栏（严格同步公司模板 V3.0：左右 3 列白底粗体列头 + 中央 D..I 亮黄底粗黑框插图标题块）
            float hdrH = LineupCadLayout.RowTopEmu(3) * canvasScale;
            float col0 = ox;
            float col1 = ox + LineupCadLayout.ColLeftEmu(1) * canvasScale;
            float col2 = ox + LineupCadLayout.ColLeftEmu(2) * canvasScale;
            float imgColL = ox + LineupCadLayout.ColLeftEmu(LineupCadLayout.ImageFirstCol) * canvasScale;
            float imgColR = ox + LineupCadLayout.ColLeftEmu(LineupCadLayout.ImageLastColExcl) * canvasScale;
            float col10 = ox + LineupCadLayout.ColLeftEmu(10) * canvasScale;
            float col11 = ox + LineupCadLayout.ColLeftEmu(11) * canvasScale;
            float col12 = ox + drawW;
            var hdrLinePen = Ui.CachedPen(Color.FromArgb(0x22, 0x22, 0x22), 1.5f);
            var hdrDivPen = Ui.CachedPen(Color.FromArgb(0xB8, 0xBC, 0xC4), 1f);
            g.FillRectangle(Brushes.White, ox, oy, drawW, hdrH);
            g.FillRectangle(Ui.CachedBrush(Color.FromArgb(0xFF, 0xFF, 0x00)), imgColL, oy, imgColR - imgColL, hdrH);
            g.DrawRectangle(Ui.CachedPen(Color.FromArgb(0x88, 0x88, 0x88), 1f), ox, oy, drawW, hdrH);
            g.DrawLine(hdrDivPen, col1, oy, col1, oy + hdrH);
            g.DrawLine(hdrDivPen, col2, oy, col2, oy + hdrH);
            g.DrawLine(hdrDivPen, col10, oy, col10, oy + hdrH);
            g.DrawLine(hdrDivPen, col11, oy, col11, oy + hdrH);
            g.DrawRectangle(hdrLinePen, imgColL, oy, imgColR - imgColL, hdrH);
            string sta = !string.IsNullOrWhiteSpace(project.StationCode) ? project.StationCode : (project.NumberPrefix ?? "");
            string titleInfo = "插图区域  |  "
                + (string.IsNullOrWhiteSpace(project.ProjectCode) ? "" : project.ProjectCode + " · ")
                + (string.IsNullOrWhiteSpace(sta) ? "" : sta + " · ")
                + (string.IsNullOrWhiteSpace(project.LineCode) ? "" : project.LineCode + " · ")
                + (currentPlan.Page.Name ?? "总图");
            // 画布坐标按物理像素缩放，字体显式使用 GraphicsUnit.Pixel，避免 125%/150% 高 DPI 下被系统按 Point 二次放大裁切
            float hdrFontPx = Math.Max(8f, Math.Min(13f, hdrH * 0.30f));
            using (var fnt = new Font(Ui.Family, hdrFontPx, FontStyle.Bold, GraphicsUnit.Pixel)) {
                var br = Ui.CachedBrush(Color.Black);
                g.DrawString(titleInfo, fnt, br, new RectangleF(imgColL, oy, imgColR - imgColL, hdrH), SfCenter);
                g.DrawString("名称/描述", fnt, br, new RectangleF(col0, oy, col1 - col0, hdrH), SfCenter);
                g.DrawString("IO点位", fnt, br, new RectangleF(col1, oy, col2 - col1, hdrH), SfCenter);
                g.DrawString("SK编号", fnt, br, new RectangleF(col2, oy, imgColL - col2, hdrH), SfCenter);
                g.DrawString("SK编号", fnt, br, new RectangleF(imgColR, oy, col10 - imgColR, hdrH), SfCenter);
                g.DrawString("IO点位", fnt, br, new RectangleF(col10, oy, col11 - col10, hdrH), SfCenter);
                g.DrawString("名称/描述", fnt, br, new RectangleF(col11, oy, col12 - col11, hdrH), SfCenter);
            }

            // 中央底图（缓存与当前视口等大的预缩放位图，避免每次点选箭头都 CPU 重采样大图）
            float ix = ox + currentPlan.ImageLeftEmu * canvasScale;
            float iy = oy + currentPlan.ImageTopEmu * canvasScale;
            float iw = currentPlan.ImageWidthEmu * canvasScale;
            float ih = currentPlan.ImageHeightEmu * canvasScale;
            canvasImageRect = new RectangleF(ix, iy, iw, ih);
            if (currentImage != null) {
                int tw = Math.Max(1, (int)Math.Round(iw));
                int th = Math.Max(1, (int)Math.Round(ih));
                if (scaledImage == null || scaledImageSize.Width != tw || scaledImageSize.Height != th) {
                    if (scaledImage != null) { scaledImage.Dispose(); scaledImage = null; }
                    scaledImage = new Bitmap(tw, th, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (var sg = Graphics.FromImage(scaledImage)) {
                        sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        sg.DrawImage(currentImage, 0, 0, tw, th);
                    }
                    scaledImageSize = new Size(tw, th);
                }
                g.DrawImage(scaledImage, (int)Math.Round(ix), (int)Math.Round(iy), tw, th);
            } else {
                g.FillRectangle(Ui.CachedBrush(Color.FromArgb(0xF8, 0xFA, 0xFC)), canvasImageRect);
                g.DrawString("（底图文件缺失，可在右上角「管理本页 ▾ → 重拍底图」）", Ui.F9, Ui.CachedBrush(Ui.Muted), canvasImageRect, SfCenter);
            }
            // 中央 D..I 粗黑外框（与导出 Excel 一致）
            g.DrawRectangle(hdrLinePen, imgColL, oy + hdrH, imgColR - imgColL, drawH - hdrH);

            // 左右 3 列标注行（名称/描述 | IO点位 | SK编号）+ 红色箭头（与导出 Excel 1:1 同源，SK编号绝不被长描述截断）
            var selectedPt = CurrentPoint();
            float rowPx = LineupCadLayout.RowHeightEmu(3) * canvasScale;
            float fontPx = Math.Max(6f, Math.Min(12.5f, rowPx * 0.72f));
            var gridPen = Ui.CachedPen(Color.FromArgb(0xD4, 0xD4, 0xD8), 1f);
            using (var rowFont = new Font(Ui.Family, fontPx, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var numFont = new Font(Ui.Family, fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var arrowPen = new Pen(Color.FromArgb(0xE0, 0x00, 0x00), 1.8f))
            using (var hoverArrowPen = new Pen(Color.FromArgb(0xEA, 0x58, 0x0C), 2.3f))
            using (var selArrowPen = new Pen(Ui.Accent, 2.5f))
            using (var selRingPen = new Pen(Ui.Accent, 2.0f))
            using (var cap = new AdjustableArrowCap(4.5f, 5.5f, true)) {
                arrowPen.CustomEndCap = cap;
                hoverArrowPen.CustomEndCap = cap;
                selArrowPen.CustomEndCap = cap;

                foreach (var co in currentPlan.Callouts) {
                    int rowOff = co.ExcelRow - currentPlan.StartRow;
                    float ry = oy + LineupCadLayout.RowTopEmu(rowOff) * canvasScale;
                    float rh = LineupCadLayout.RowHeightEmu(rowOff) * canvasScale;
                    bool isSel = selectedPt != null && co.Point == selectedPt;
                    bool isHov = !isSel && hoveredPoint != null && co.Point == hoveredPoint;

                    Color rowBg = isSel ? Ui.AccentSoft : (isHov ? Color.FromArgb(0xFF, 0xF7, 0xED) : Color.White);
                    Color numBg = isSel ? Ui.AccentSoft : (isHov ? Color.FromArgb(0xFF, 0xF7, 0xED) : (co.HasArrow ? Color.White : Color.FromArgb(0xFF, 0xFB, 0xEB)));
                    Brush numFg = Ui.CachedBrush(isSel ? Ui.Accent : (co.HasArrow ? Ui.Text : Ui.Warn));
                    Brush descFg = Ui.CachedBrush(co.HasArrow ? Ui.Text : Ui.Warn);
                    Brush ioFg = Ui.CachedBrush(Ui.Muted);

                    string tagPart = string.IsNullOrWhiteSpace(co.Tag) ? "" : " [" + co.Tag.Trim() + "]";
                    string descText = (co.Description ?? "") + tagPart;
                    string ioText = co.Address ?? "";
                    string numText = co.Number ?? "";

                    if (co.Side == "left") {
                        var rDesc = new RectangleF(col0 + 1, ry, Math.Max(2, col1 - col0 - 1), rh);
                        var rIo = new RectangleF(col1, ry, Math.Max(2, col2 - col1), rh);
                        var rNum = new RectangleF(col2, ry, Math.Max(2, imgColL - col2 - 1), rh);
                        g.FillRectangle(Ui.CachedBrush(rowBg), rDesc);
                        g.FillRectangle(Ui.CachedBrush(rowBg), rIo);
                        g.FillRectangle(Ui.CachedBrush(numBg), rNum);
                        g.DrawRectangle(gridPen, rDesc.X, rDesc.Y, rDesc.Width, rDesc.Height);
                        g.DrawRectangle(gridPen, rIo.X, rIo.Y, rIo.Width, rIo.Height);
                        g.DrawRectangle(gridPen, rNum.X, rNum.Y, rNum.Width, rNum.Height);
                        if (descText.Length > 0) g.DrawString(descText, rowFont, descFg, RectangleF.Inflate(rDesc, -3, 0), SfCalloutLeft);
                        if (ioText.Length > 0) g.DrawString(ioText, rowFont, ioFg, RectangleF.Inflate(rIo, -2, 0), SfCenter);
                        if (numText.Length > 0) g.DrawString(numText, numFont, numFg, RectangleF.Inflate(rNum, -3, 0), SfCalloutLeft);
                    } else {
                        var rNum = new RectangleF(imgColR + 1, ry, Math.Max(2, col10 - imgColR - 1), rh);
                        var rIo = new RectangleF(col10, ry, Math.Max(2, col11 - col10), rh);
                        var rDesc = new RectangleF(col11, ry, Math.Max(2, col12 - col11 - 1), rh);
                        g.FillRectangle(Ui.CachedBrush(numBg), rNum);
                        g.FillRectangle(Ui.CachedBrush(rowBg), rIo);
                        g.FillRectangle(Ui.CachedBrush(rowBg), rDesc);
                        g.DrawRectangle(gridPen, rNum.X, rNum.Y, rNum.Width, rNum.Height);
                        g.DrawRectangle(gridPen, rIo.X, rIo.Y, rIo.Width, rIo.Height);
                        g.DrawRectangle(gridPen, rDesc.X, rDesc.Y, rDesc.Width, rDesc.Height);
                        if (numText.Length > 0) g.DrawString(numText, numFont, numFg, RectangleF.Inflate(rNum, -3, 0), SfCalloutRight);
                        if (ioText.Length > 0) g.DrawString(ioText, rowFont, ioFg, RectangleF.Inflate(rIo, -2, 0), SfCenter);
                        if (descText.Length > 0) g.DrawString(descText, rowFont, descFg, RectangleF.Inflate(rDesc, -3, 0), SfCalloutRight);
                    }

                    if (co.HasArrow) {
                        float sx = ox + co.StartX * canvasScale;
                        float sy = oy + co.StartY * canvasScale;
                        float ex = ox + co.EndX * canvasScale;
                        float ey = oy + co.EndY * canvasScale;
                        g.DrawLine(isSel ? selArrowPen : (isHov ? hoverArrowPen : arrowPen), sx, sy, ex, ey);
                        Color dotClr = isSel ? Ui.Accent : (isHov ? Color.FromArgb(0xEA, 0x58, 0x0C) : Color.FromArgb(0xE0, 0x00, 0x00));
                        float r = (isSel || isHov) ? 3.5f : 2.8f;
                        g.FillEllipse(Ui.CachedBrush(dotClr), sx - r, sy - r, r * 2f, r * 2f);
                        if (isSel) g.DrawEllipse(selRingPen, sx - 7f, sy - 7f, 14f, 14f);
                        else if (isHov) g.DrawEllipse(hoverArrowPen, sx - 6f, sy - 6f, 12f, 12f);
                    }
                }
            }
        }

        void SetCanvasZoom(float factor) {
            if (factor < 0.01f) factor = 0f;
            else factor = Math.Max(1.05f, Math.Min(2.5f, factor));
            if (Math.Abs(canvasZoomFactor - factor) < 0.01f) return;
            canvasZoomFactor = factor;
            UpdateCanvasBoundsForZoom();
            UpdateZoomButtonsVisual();
        }

        void UpdateZoomButtonsVisual() {
            Action<Button, bool> mark = (b, on) => {
                var fb = b as FlatButton;
                if (fb == null) return;
                fb.SetPalette(on ? Ui.AccentSoft : Ui.Subtle, on ? Ui.Accent : Ui.Text2, on ? Ui.AccentRing : Ui.Line);
            };
            mark(btnZoomFit, canvasZoomFactor < 0.01f);
            mark(btnZoom130, Math.Abs(canvasZoomFactor - 1.3f) < 0.15f);
            mark(btnZoom180, canvasZoomFactor >= 1.6f);
        }

        void UpdateCanvasBoundsForZoom() {
            if (canvasScrollHost.ClientSize.Width <= 0 || canvasScrollHost.ClientSize.Height <= 0) return;
            if (canvasZoomFactor < 0.01f) {
                if (canvas.Dock != DockStyle.Fill) {
                    canvas.Dock = DockStyle.Fill;
                    canvasScrollHost.AutoScrollPosition = Point.Empty;
                }
                canvas.Invalidate();
                return;
            }
            int cw = canvasScrollHost.ClientSize.Width;
            int ch = canvasScrollHost.ClientSize.Height;
            int targetW = Math.Max(cw, (int)Math.Round(cw * canvasZoomFactor));
            int targetH = Math.Max(ch, (int)Math.Round(ch * canvasZoomFactor));
            if (canvas.Dock != DockStyle.None) canvas.Dock = DockStyle.None;
            canvas.SetBounds(0, 0, targetW, targetH);
            canvas.Invalidate();
        }

        void CanvasMouseWheel(object sender, MouseEventArgs e) {
            if ((ModifierKeys & Keys.Control) != Keys.Control) return;
            var he = e as HandledMouseEventArgs;
            if (he != null) he.Handled = true;
            float cur = canvasZoomFactor < 0.01f ? 1.0f : canvasZoomFactor;
            float next = e.Delta > 0 ? Math.Min(2.5f, cur + 0.25f) : (cur - 0.25f <= 1.05f ? 0f : cur - 0.25f);
            SetCanvasZoom(next);
        }

        LineupCadCallout HitTestCalloutBox(Point loc) {
            if (currentPlan == null) return null;
            float ox = canvasPageRect.Left, oy = canvasPageRect.Top;
            float imgColL = ox + LineupCadLayout.ColLeftEmu(LineupCadLayout.ImageFirstCol) * canvasScale;
            float imgColR = ox + LineupCadLayout.ColLeftEmu(LineupCadLayout.ImageLastColExcl) * canvasScale;
            foreach (var co in currentPlan.Callouts) {
                int rowOff = co.ExcelRow - currentPlan.StartRow;
                float ry = oy + LineupCadLayout.RowTopEmu(rowOff) * canvasScale;
                float rh = LineupCadLayout.RowHeightEmu(rowOff) * canvasScale;
                RectangleF box = co.Side == "left"
                    ? new RectangleF(ox, ry, imgColL - ox, rh)
                    : new RectangleF(imgColR, ry, canvasPageRect.Right - imgColR, rh);
                if (box.Contains(loc)) return co;
            }
            return null;
        }

        LineupCadCallout HitTestCalloutDot(Point loc) {
            if (currentPlan == null) return null;
            float ox = canvasPageRect.Left, oy = canvasPageRect.Top;
            float hitR = Ui.S(11);
            float bestD2 = hitR * hitR;
            LineupCadCallout best = null;
            foreach (var co in currentPlan.Callouts) {
                if (!co.HasArrow || co.Point == null) continue;
                float sx = ox + co.StartX * canvasScale;
                float sy = oy + co.StartY * canvasScale;
                float dx = loc.X - sx, dy = loc.Y - sy;
                float d2 = dx * dx + dy * dy;
                if (d2 <= bestD2) {
                    bestD2 = d2;
                    best = co;
                }
            }
            return best;
        }

        void SelectPointInList(LineupLocationPoint pt) {
            if (pt == null) return;
            for (int i = 0; i < pointList.Items.Count; i++) {
                if (((PointListEntry)pointList.Items[i]).Point == pt) {
                    if (pointList.SelectedIndex != i) pointList.SelectedIndex = i;
                    return;
                }
            }
            // 若该点因搜索筛选暂不在可见列表，清空筛选后再选中
            if (pointSearchBox.Text.Length > 0) {
                pointSearchBox.Clear();
                for (int i = 0; i < pointList.Items.Count; i++) {
                    if (((PointListEntry)pointList.Items[i]).Point == pt) {
                        pointList.SelectedIndex = i;
                        return;
                    }
                }
            }
        }

        void CanvasMouseDown(object sender, MouseEventArgs e) {
            if (currentPlan == null) return;
            canvas.Focus();
            var hitBox = HitTestCalloutBox(e.Location);
            if (hitBox != null) {
                SelectPointInList(hitBox.Point);
                if (e.Button == MouseButtons.Right) pointMenu.Show(canvas, e.Location);
                return;
            }
            var hitDot = HitTestCalloutDot(e.Location);
            if (e.Button == MouseButtons.Right) {
                if (hitDot != null) SelectPointInList(hitDot.Point);
                if (CurrentPoint() != null) pointMenu.Show(canvas, e.Location);
                return;
            }
            if (e.Button != MouseButtons.Left) return;

            // 点中已有红点：选中该项并进入实时拖动微调模式（不会误把别的选中项瞬移过来）
            if (hitDot != null && hitDot.Point != null) {
                SelectPointInList(hitDot.Point);
                draggingPoint = hitDot.Point;
                dragWasUnresolved = false;
                dragChanged = false;
                canvas.Capture = true;
                canvas.Cursor = Cursors.SizeAll;
                return;
            }

            // 点在底图空白处：直接为当前选中项落点，并允许按住拖动微调
            if (canvasImageRect.Width > 10 && canvasImageRect.Height > 10 && canvasImageRect.Contains(e.Location)) {
                var pt = CurrentPoint();
                if (pt == null) return;
                draggingPoint = pt;
                dragWasUnresolved = pt.State != "ok";
                dragChanged = true;
                canvas.Capture = true;
                ApplyPointCoordsFromCanvas(pt, e.Location);
                RebuildPlan();
                canvas.Invalidate();
            }
        }

        void CanvasMouseMove(object sender, MouseEventArgs e) {
            if (currentPlan == null) return;
            if (draggingPoint != null && (e.Button & MouseButtons.Left) == MouseButtons.Left) {
                if (canvasImageRect.Width > 10 && canvasImageRect.Height > 10) {
                    ApplyPointCoordsFromCanvas(draggingPoint, e.Location);
                    dragChanged = true;
                    RebuildPlan();
                    canvas.Invalidate();
                }
                return;
            }

            var hitDot = HitTestCalloutDot(e.Location);
            var hitBox = hitDot == null ? HitTestCalloutBox(e.Location) : null;
            LineupLocationPoint nextHover = hitDot != null ? hitDot.Point : (hitBox != null ? hitBox.Point : null);
            Cursor wantCur = hitDot != null ? Cursors.SizeAll : (hitBox != null ? Cursors.Hand : (canvasImageRect.Contains(e.Location) ? Cursors.Cross : Cursors.Default));
            if (canvas.Cursor != wantCur) canvas.Cursor = wantCur;
            if (nextHover != hoveredPoint) {
                hoveredPoint = nextHover;
                if (hoveredPoint != null) {
                    var co = hitDot ?? hitBox;
                    string tip = (co != null ? (co.Number + (string.IsNullOrEmpty(co.Description) ? "" : " · " + co.Description)) : hoveredPoint.Number)
                        + (hitDot != null ? "\n按住左键拖动可微调箭头落点 · 右键换栏/备忘" : "\n左键选中 · 右键换栏/备忘");
                    tips.SetToolTip(canvas, tip);
                } else {
                    tips.SetToolTip(canvas, "");
                }
                canvas.Invalidate();
            }
        }

        void CanvasMouseUp(object sender, MouseEventArgs e) {
            if (draggingPoint == null) return;
            var pt = draggingPoint;
            bool wasUnresolved = dragWasUnresolved;
            bool changed = dragChanged;
            draggingPoint = null;
            dragWasUnresolved = false;
            dragChanged = false;
            canvas.Capture = false;
            canvas.Cursor = canvasImageRect.Contains(e.Location) ? Cursors.Cross : Cursors.Default;

            if (!changed) return;
            RebuildPlan();
            UpdateActivePageTabLabel();
            int curIdx = pointList.SelectedIndex;
            int nextIdx = curIdx;
            if (wasUnresolved && pointList.Items.Count > 0) {
                int cnt = pointList.Items.Count;
                for (int step = 1; step < cnt; step++) {
                    int candidate = (Math.Max(0, curIdx) + step) % cnt;
                    if (((PointListEntry)pointList.Items[candidate]).Point.State != "ok") { nextIdx = candidate; break; }
                }
            }
            if (nextIdx >= 0 && nextIdx < pointList.Items.Count && pointList.SelectedIndex != nextIdx)
                pointList.SelectedIndex = nextIdx;
            else {
                SyncSideControl();
                UpdateCanvasHint();
                canvas.Invalidate();
            }
            pointList.Invalidate();
            SchedulePersist("已调整 " + pt.Number + " 箭头落点");
        }

        void ApplyPointCoordsFromCanvas(LineupLocationPoint pt, Point loc) {
            pt.X = Math.Max(0.005, Math.Min(0.995, (loc.X - canvasImageRect.Left) / (double)canvasImageRect.Width));
            pt.Y = Math.Max(0.005, Math.Min(0.995, (loc.Y - canvasImageRect.Top) / (double)canvasImageRect.Height));
            pt.State = "ok";
            pt.Method = "manual";
            pt.Reason = "";
        }

        void ResetAllSidesToAuto() {
            var pg = CurrentPage();
            if (pg == null || pg.Points == null || pg.Points.Count == 0) return;
            foreach (var pt in pg.Points) pt.Side = "";
            Persist("已恢复本页左右栏自动均衡无交叉排布");
            RefreshPoints(CurrentPoint() == null ? null : CurrentPoint().Id);
        }

        // ==================== 页面操作 ====================
        bool CreateNewPage(bool useIsometric) {
            if (capturing) return false;
            LineupLocation.EnsureActiveAssemblyWindow(app, assembly);
            var picked = PromptNewPageOptions(useIsometric);
            if (picked == null) return false;

            // 抓图前先刷掉待落盘的防抖改动，防止 CapturePage 期间 Application.DoEvents 重入触发旧状态刷盘
            FlushPendingSave();
            LineupLocation.EnsureActiveAssemblyWindow(app, assembly);
            capturing = true;
            if (suspendOwner != null) suspendOwner(true);
            try {
                var page = LineupLocation.CapturePage(
                    app, assembly, project, picked.RecordIds, picked.PageName,
                    useIsometric, picked.ZoomToTargets, picked.AutoDetect,
                    msg => { if (reportStatus != null) reportStatus(msg); Application.DoEvents(); });
                project.CadPages.Add(page);
                activePageIndex = project.CadPages.Count - 1;
                Persist("已新建位置图「" + page.Name + "」（识别 " + page.Points.Count(p => p.State == "ok") + "/" + page.Points.Count + "）");
                RefreshView();
                return true;
            } finally {
                capturing = false;
                if (suspendOwner != null) suspendOwner(false);
            }
        }

        void ImportImagePage() {
            using (var ofd = new OpenFileDialog { Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp", Title = "选择三维截图文件" }) {
                if (ofd.ShowDialog(FindForm()) != DialogResult.OK) return;
                if (string.IsNullOrWhiteSpace(project.AssemblyFile))
                    throw new InvalidOperationException("请先保存装配后再导入位置图底图。");
                var picked = PromptNewPageOptions(false, true, Path.GetFileNameWithoutExtension(ofd.FileName));
                if (picked == null) return;
                string assets = LineupProject.CadAssetsDir(project.AssemblyFile);
                if (string.IsNullOrWhiteSpace(assets))
                    throw new InvalidOperationException("无法确定底图保存目录，请先保存装配。");
                Directory.CreateDirectory(assets);
                string ext = Path.GetExtension(ofd.FileName).ToLowerInvariant();
                if (ext != ".png" && ext != ".jpg" && ext != ".jpeg") ext = ".png";
                string fileName = "page-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ext;
                string dst = Path.Combine(assets, fileName);
                int w, h;
                using (var bmp = new Bitmap(ofd.FileName)) {
                    w = bmp.Width; h = bmp.Height;
                    if (ext == ".png") bmp.Save(dst, System.Drawing.Imaging.ImageFormat.Png);
                    else File.Copy(ofd.FileName, dst, true);
                }
                var pts = new List<LineupLocationPoint>();
                foreach (var r in project.Records.Where(x => picked.RecordIds.Contains(x.Id))) {
                    pts.Add(new LineupLocationPoint { Id = r.Id, Number = r.Number, Model = r.Model, Category = r.Category, Description = r.Description, State = "unresolved", Reason = "请在图上左键点选箭头位置" });
                }
                var page = new LineupCadPage { Name = picked.PageName, LineCode = project.LineCode, ImageFile = fileName, ViewMode = "image", Width = w, Height = h, Points = pts };
                project.CadPages.Add(page);
                activePageIndex = project.CadPages.Count - 1;
                Persist("已从图片新建「" + page.Name + "」");
                RefreshView();
            }
        }

        bool RecaptureCurrentPage() {
            if (capturing) return false;
            var pg = CurrentPage();
            if (pg == null) throw new InvalidOperationException("请先选择一页位置图。");
            LineupLocation.EnsureActiveAssemblyWindow(app, assembly);
            var ask = MessageBox.Show(FindForm(),
                "用当前 CAD 画面重拍「" + pg.Name + "」并重新识别各件位置吗？\n\n· 选「是」：重拍并自动重新识别坐标\n· 选「否」：仅更换底图，保留已有手动箭头",
                "重拍底图", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (ask == DialogResult.Cancel) return false;
            bool redetect = (ask == DialogResult.Yes);
            FlushPendingSave();
            LineupLocation.EnsureActiveAssemblyWindow(app, assembly);
            capturing = true;
            if (suspendOwner != null) suspendOwner(true);
            try {
                var oldPts = pg.Points ?? new List<LineupLocationPoint>();
                var ids = oldPts.Select(p => p.Id).ToList();
                var captured = LineupLocation.CapturePage(app, assembly, project, ids, pg.Name, false, false, redetect, null);
                pg.ImageFile = captured.ImageFile;
                pg.Width = captured.Width;
                pg.Height = captured.Height;
                if (redetect) {
                    // 重识别后按 Id（兜底按 Number）保留原有手工指定的左/右栏位与备忘标签，并保留未关联 BOM Id 的手工点
                    var oldById = new Dictionary<string, LineupLocationPoint>(StringComparer.Ordinal);
                    var oldByNum = new Dictionary<string, LineupLocationPoint>(StringComparer.OrdinalIgnoreCase);
                    foreach (var op in oldPts) {
                        if (op == null) continue;
                        if (!string.IsNullOrEmpty(op.Id) && !oldById.ContainsKey(op.Id)) oldById[op.Id] = op;
                        string on = (op.Number ?? "").Trim();
                        if (on.Length > 0 && !oldByNum.ContainsKey(on)) oldByNum[on] = op;
                    }
                    var matchedOld = new HashSet<LineupLocationPoint>();
                    foreach (var np in captured.Points) {
                        LineupLocationPoint prev = null;
                        if (!string.IsNullOrEmpty(np.Id)) oldById.TryGetValue(np.Id, out prev);
                        if (prev == null && !string.IsNullOrWhiteSpace(np.Number)) oldByNum.TryGetValue(np.Number.Trim(), out prev);
                        if (prev != null) {
                            np.Side = prev.Side ?? "";
                            np.Tag = prev.Tag ?? "";
                            matchedOld.Add(prev);
                        }
                    }
                    foreach (var op in oldPts) {
                        if (op != null && !matchedOld.Contains(op)) {
                            var keep = op.Copy();
                            keep.State = "unresolved";
                            keep.X = 0; keep.Y = 0; keep.Method = "";
                            keep.Reason = "重拍后未自动匹配到 BOM 项，请重新点选箭头位置";
                            captured.Points.Add(keep);
                        }
                    }
                    pg.Points = captured.Points;
                }
                Persist("已重拍「" + pg.Name + "」底图");
                RefreshView();
                return true;
            } finally {
                capturing = false;
                if (suspendOwner != null) suspendOwner(false);
            }
        }

        void RenameCurrentPage() {
            var pg = CurrentPage(); if (pg == null) return;
            string name = Ui.Prompt(FindForm(), "重命名位置图页", "机构名称 / 页标题：", pg.Name);
            if (string.IsNullOrWhiteSpace(name)) return;
            pg.Name = name.Trim();
            Persist("已重命名为「" + pg.Name + "」");
            RebuildPageTabs();
            RebuildPlan();
            canvas.Invalidate();
        }

        void MoveCurrentPage(int delta) {
            int i = activePageIndex, j = i + delta;
            if (i < 0 || j < 0 || j >= project.CadPages.Count) return;
            var tmp = project.CadPages[i]; project.CadPages[i] = project.CadPages[j]; project.CadPages[j] = tmp;
            activePageIndex = j;
            Persist("已调整图页顺序");
            RefreshView();
        }

        void DeleteCurrentPage() {
            int i = activePageIndex;
            if (i < 0 || i >= project.CadPages.Count) return;
            string name = project.CadPages[i].Name;
            if (MessageBox.Show(FindForm(), "确定删除位置图页「" + name + "」？（不会影响清单数据）", "删除位置图页", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            project.CadPages.RemoveAt(i);
            activePageIndex = project.CadPages.Count == 0 ? -1 : Math.Max(0, i - 1);
            Persist("已删除位置图页「" + name + "」");
            RefreshView();
        }

        // ==================== 标注项操作 ====================
        void EditPagePointsDialog() {
            var pg = CurrentPage(); if (pg == null) throw new InvalidOperationException("请先新建一页位置图。");
            var currentIds = new HashSet<string>(pg.Points.Select(p => p.Id));
            var selected = PickBomRecordsDialog("勾选「" + pg.Name + "」要标注的器件", currentIds);
            if (selected == null) return;
            var existingById = new Dictionary<string, LineupLocationPoint>(StringComparer.Ordinal);
            foreach (var p in pg.Points)
                if (p != null && !string.IsNullOrEmpty(p.Id) && !existingById.ContainsKey(p.Id)) existingById[p.Id] = p;
            var nextPts = new List<LineupLocationPoint>();
            var cylPtById = new Dictionary<string, LineupLocationPoint>(StringComparer.Ordinal);
            foreach (var r in project.Records.Where(x => selected.Contains(x.Id))) {
                LineupLocationPoint old;
                if (existingById.TryGetValue(r.Id, out old)) {
                    old.Number = r.Number; old.Model = r.Model; old.Category = r.Category; old.Description = r.Description;
                    nextPts.Add(old);
                    if (old.State == "ok" && LineupTableData.Category(r.Category) == "气缸" && !cylPtById.ContainsKey(r.Id))
                        cylPtById[r.Id] = old;
                } else {
                    nextPts.Add(new LineupLocationPoint { Id = r.Id, Number = r.Number, Model = r.Model, Category = r.Category, Description = r.Description, State = "unresolved", Reason = "请在图上点选箭头落点" });
                }
            }
            // 对新勾选的气缸 H/W 磁开，若所属气缸已在本页定位，直接自动继承坐标并按端位分别微错开，省去手工重标
            var byIdMap = BuildRecordMapById();
            var sensorPosSeq = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var pt in nextPts) {
                if (pt.State == "ok") continue;
                LineupRecord sr;
                if (!byIdMap.TryGetValue(pt.Id ?? "", out sr) || LineupTableData.Category(sr.Category) != "气缸传感器") continue;
                var parentCyl = LineupWorkflowOps.ResolveParentCylinder(project, sr);
                LineupLocationPoint cylPt;
                if (parentCyl == null || !cylPtById.TryGetValue(parentCyl.Id, out cylPt)) continue;
                string pos = (sr.Position ?? "").Trim().TrimStart('-', '_');
                if (string.IsNullOrEmpty(pos)) {
                    string sn = (sr.Number ?? "").Trim();
                    string cn = (parentCyl.Number ?? "").Trim();
                    if (cn.Length > 0 && sn.StartsWith(cn, StringComparison.OrdinalIgnoreCase)) pos = sn.Substring(cn.Length).TrimStart('-', '_');
                }
                string bucketKey = parentCyl.Id + "|" + (pos.Length > 0 ? pos.Substring(0, 1).ToUpperInvariant() : "O");
                int seq;
                sensorPosSeq.TryGetValue(bucketKey, out seq);
                sensorPosSeq[bucketKey] = seq + 1;
                double dx, dy;
                LineupLocation.ComputeSensorInheritOffset(pos, seq, out dx, out dy);
                pt.X = Math.Max(0.006, Math.Min(0.994, cylPt.X + dx));
                pt.Y = Math.Max(0.006, Math.Min(0.994, cylPt.Y + dy));
                pt.Side = cylPt.Side;
                pt.State = "ok";
                pt.Method = "3d-parent-cylinder";
                pt.Reason = "";
            }
            pg.Points = nextPts;
            Persist("已更新「" + pg.Name + "」器件（共 " + nextPts.Count + " 项）");
            RebuildPageTabs();
            RefreshPoints(null);
        }

        void SetSelectedSide(string side) {
            var pt = CurrentPoint(); if (pt == null) return;
            if (pt.Side == side) return;
            pt.Side = side;
            Persist("已调整 " + pt.Number + " 栏位");
            RefreshPoints(pt.Id);
        }

        void EditSelectedTag() {
            var pt = CurrentPoint(); if (pt == null) return;
            string tag = Ui.Prompt(FindForm(), "备忘 / 接线箱号", "填入该项备忘标签（如 1JB，留空清除）：", pt.Tag ?? "");
            if (tag == null) return;
            pt.Tag = tag.Trim();
            Persist("已更新 " + pt.Number + " 备忘");
            RefreshPoints(pt.Id);
        }

        void AppendCylinderSensorsToPage() {
            var pg = CurrentPage();
            if (pg == null) return;
            var existingIds = new HashSet<string>(pg.Points.Select(p => p.Id));
            var existingNums = new HashSet<string>(pg.Points.Select(p => (p.Number ?? "").Trim()).Where(s => s.Length > 0), StringComparer.OrdinalIgnoreCase);
            var sensors = project.Records.Where(r => LineupTableData.Category(r.Category) == "气缸传感器").ToList();
            var byId = BuildRecordMapById();
            var nextPts = new List<LineupLocationPoint>();
            int added = 0;
            foreach (var pt in pg.Points) {
                nextPts.Add(pt);
                LineupRecord rec;
                bool isCyl = (byId.TryGetValue(pt.Id ?? "", out rec) && LineupTableData.Category(rec.Category) == "气缸")
                    || LineupTableData.Category(pt.Category) == "气缸";
                if (!isCyl) continue;
                string cylNum = (rec != null && !string.IsNullOrWhiteSpace(rec.Number) ? rec.Number : pt.Number ?? "").Trim();
                var matched = sensors.Where(s => {
                    if (!string.IsNullOrEmpty(pt.Id) && s.CylinderId == pt.Id) return true;
                    var parent = LineupWorkflowOps.ResolveParentCylinder(project, s);
                    if (parent != null && (!string.IsNullOrEmpty(pt.Id) && parent.Id == pt.Id)) return true;
                    return cylNum.Length > 0 && System.Text.RegularExpressions.Regex.IsMatch((s.Number ?? "").Trim(), "^" + System.Text.RegularExpressions.Regex.Escape(cylNum) + "[-_]?[HWM][0-9]*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                }).OrderBy(s => s.Number, StringComparer.OrdinalIgnoreCase).ToList();
                var posSeqMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var s in matched) {
                    if (existingIds.Contains(s.Id) || (!string.IsNullOrWhiteSpace(s.Number) && existingNums.Contains(s.Number.Trim()))) continue;
                    string pos = (s.Position ?? "").Trim().TrimStart('-', '_');
                    if (string.IsNullOrEmpty(pos) && cylNum.Length > 0 && (s.Number ?? "").Trim().StartsWith(cylNum, StringComparison.OrdinalIgnoreCase)) {
                        pos = (s.Number ?? "").Trim().Substring(cylNum.Length).TrimStart('-', '_');
                    }
                    string bucket = pos.Length > 0 ? pos.Substring(0, 1).ToUpperInvariant() : "O";
                    int bSeq = 0;
                    posSeqMap.TryGetValue(bucket, out bSeq);
                    posSeqMap[bucket] = bSeq + 1;
                    double dx = 0, dy = 0;
                    if (pt.State == "ok") LineupLocation.ComputeSensorInheritOffset(pos, bSeq, out dx, out dy);
                    nextPts.Add(new LineupLocationPoint {
                        Id = s.Id, Number = s.Number, Model = s.Model, Category = s.Category, Description = s.Description,
                        Side = pt.Side,
                        State = pt.State == "ok" ? "ok" : "unresolved",
                        Method = pt.State == "ok" ? "3d-parent-cylinder" : "",
                        Reason = pt.State == "ok" ? "" : "继承自未定位气缸，请在图上点选位置",
                        X = pt.State == "ok" ? Math.Max(0.006, Math.Min(0.994, pt.X + dx)) : 0,
                        Y = pt.State == "ok" ? Math.Max(0.006, Math.Min(0.994, pt.Y + dy)) : 0
                    });
                    existingIds.Add(s.Id);
                    if (!string.IsNullOrWhiteSpace(s.Number)) existingNums.Add(s.Number.Trim());
                    added++;
                }
            }
            if (added == 0) { NotifySummary("本页气缸没有需要补充的 H/W 传感器"); return; }
            pg.Points = nextPts;
            Persist("已为本页气缸补带 " + added + " 条 H/W 传感器");
            RebuildPageTabs();
            RefreshPoints(null);
        }

        void ClearSelectedCoord() {
            var pt = CurrentPoint(); if (pt == null) return;
            pt.State = "unresolved"; pt.X = 0; pt.Y = 0; pt.Method = ""; pt.Reason = "已清除坐标，请重新点选";
            Persist("已清除 " + pt.Number + " 坐标");
            RebuildPageTabs();
            RefreshPoints(pt.Id);
        }

        void RemoveSelectedPoint() {
            var pg = CurrentPage(); var pt = CurrentPoint();
            if (pg == null || pt == null) return;
            pg.Points.Remove(pt);
            Persist("已从本页移除 " + pt.Number);
            RebuildPageTabs();
            RefreshPoints(null);
        }

        void LocateSelectedPointInCad() {
            var pt = CurrentPoint(); if (pt == null || locateRecord == null) return;
            var rec = project.Records.FirstOrDefault(r => r.Id == pt.Id);
            if (rec == null) throw new InvalidOperationException("找不到对应的清单记录。");
            locateRecord(rec);
        }

        // ==================== 精简版新建图页 / 勾选器件弹窗 ====================
        sealed class NewPageRequest {
            public string PageName = "总图";
            public List<string> RecordIds = new List<string>();
            public bool ZoomToTargets;
            public bool AutoDetect;
            public bool IncludeChildHw;
        }

        NewPageRequest PromptNewPageOptions(bool isIso, bool isImageImport = false, string defaultName = null) {
            string defName = !string.IsNullOrWhiteSpace(defaultName) ? defaultName : (project.CadPages.Count == 0 ? "总图" : "机构" + project.CadPages.Count);
            HashSet<string> visibleBoundIds = null;
            if (!isImageImport && app != null && assembly != null && project.Records.Any(r => !string.IsNullOrEmpty(r.ReferenceKey))) {
                try { visibleBoundIds = LineupLocation.FindVisibleBoundRecordIds(app, assembly, project); }
                catch { visibleBoundIds = null; }
            }

            using (var d = new Form()) {
                Ui.Shell(d, isImageImport ? "从图片新建位置图" : (isIso ? "正交等轴测新建位置图" : "截取当前 CAD 画面并标箭头"), 700, 560, 580, 460);
                d.FormBorderStyle = FormBorderStyle.Sizable;
                var ownerForm = FindForm();
                if (ownerForm != null && (ownerForm.Width < Ui.S(600) || ownerForm.Height < Ui.S(300)))
                    d.StartPosition = FormStartPosition.CenterScreen;

                bool hasHw = project.Records.Any(r => LineupTableData.Category(r.Category) == "气缸传感器" && !string.IsNullOrWhiteSpace(r.Number));
                var top = new Panel { Dock = DockStyle.Top, Height = Ui.S(isImageImport ? 56 : 108), Padding = Ui.SPad(16, 10, 16, 6), BackColor = Ui.Rail };
                var lbl = new Label { Text = "页标题 / 机构名", Left = Ui.S(16), Top = Ui.S(15), AutoSize = true, Font = Ui.F9B, ForeColor = Ui.Text2 };
                var chkZoom = new CheckBox { Text = "自动缩放到所选件", Top = Ui.S(14), AutoSize = true, Checked = isIso, Visible = !isImageImport, Anchor = AnchorStyles.Top | AnchorStyles.Right };
                var txtName = new TextBox { Left = Ui.S(136), Top = Ui.S(12), Width = Ui.S(220), Text = defName, BorderStyle = BorderStyle.FixedSingle, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                bool anyBound = project.Records.Any(r => !string.IsNullOrEmpty(r.ReferenceKey));
                var chkDetect = new CheckBox {
                    Text = anyBound ? "自动投影已标 3D 模型生成箭头（含未单绑磁开自动跟随所属气缸）" : "自动识别三维位置（当前尚未标记 3D 模型，截图后直接点图画箭头）",
                    Left = Ui.S(16), Top = Ui.S(46), AutoSize = true, Checked = !isImageImport && anyBound, Visible = !isImageImport, ForeColor = Ui.Text2
                };
                var chkHw = new CheckBox {
                    Text = "自动附带所选气缸的 H/W 磁开传感器（箭头自动排布在气缸旁）",
                    Left = Ui.S(16), Top = Ui.S(74), AutoSize = true, Checked = hasHw, Visible = !isImageImport && hasHw, ForeColor = Ui.Accent
                };
                top.Controls.AddRange(new Control[] { lbl, txtName, chkZoom, chkDetect, chkHw });
                top.Resize += (s, e) => {
                    if (isImageImport) {
                        txtName.Width = Math.Max(Ui.S(160), top.ClientSize.Width - Ui.S(154));
                    } else {
                        chkZoom.Left = Math.Max(Ui.S(320), top.ClientSize.Width - Ui.S(16) - chkZoom.Width);
                        txtName.Width = Math.Max(Ui.S(140), chkZoom.Left - txtName.Left - Ui.S(12));
                    }
                    int maxW = Math.Max(Ui.S(260), top.ClientSize.Width - Ui.S(32));
                    chkDetect.MaximumSize = new Size(maxW, Ui.S(26));
                    chkHw.MaximumSize = new Size(maxW, Ui.S(26));
                };
                top.Paint += (s, e) => { using (var p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, 0, top.Height - 1, top.Width, top.Height - 1); };

                var covered = new HashSet<string>(project.CadPages.SelectMany(pg => pg.Points ?? new List<LineupLocationPoint>()).Select(p => p.Id));
                var items = project.Records.Where(r => LineupWorkflowOps.IsMarkableRecord(r, true)).ToList();
                var checkedIds = new HashSet<string>();
                string smartHint = "勾选需要在这张图上标箭头的器件（建页后随时可增删）";
                int initTab = 2; // 0=已标3D, 1=未上图, 2=主器件, 3=全部

                if (visibleBoundIds != null && visibleBoundIds.Count > 0) {
                    foreach (var r in items) {
                        if (visibleBoundIds.Contains(r.Id) && !covered.Contains(r.Id)) checkedIds.Add(r.Id);
                    }
                    if (checkedIds.Count == 0) {
                        foreach (var r in items) if (visibleBoundIds.Contains(r.Id)) checkedIds.Add(r.Id);
                    }
                    initTab = 0;
                    smartHint = "已自动勾选当前 CAD 画面可见的 " + checkedIds.Count + " 个已标 3D 模型（可改选机构或手勾）";
                } else if (anyBound) {
                    foreach (var r in items) {
                        if (!string.IsNullOrEmpty(r.ReferenceKey) && !covered.Contains(r.Id)) checkedIds.Add(r.Id);
                    }
                    initTab = 0;
                    smartHint = "已默认勾选未上图的已标 3D 器件（共 " + checkedIds.Count + " 项）";
                } else {
                    foreach (var r in items) {
                        bool primary = LineupWorkflowOps.IsPrimaryMarkable(project, r);
                        if (project.CadPages.Count == 0 && primary && items.Count <= 50) checkedIds.Add(r.Id);
                        else if (covered.Count > 0 && !covered.Contains(r.Id) && primary && items.Count <= 50) checkedIds.Add(r.Id);
                    }
                    if (items.Count > 50 && checkedIds.Count == 0) {
                        smartHint = "清单共 " + items.Count + " 项：请先在上方「按机构」下拉选一个机构，或勾选本页要标的器件";
                    }
                    initTab = covered.Count > 0 ? 1 : 2;
                }

                var bottom = new ActionBar { Dock = DockStyle.Bottom, Height = Ui.S(58), Padding = Ui.SPad(16, 0, 16, 0) };
                Action updateCountStatus = () => {
                    int baseCnt = checkedIds.Count;
                    int totalCnt = (chkHw.Visible && chkHw.Checked && baseCnt > 0)
                        ? LineupWorkflowOps.ExpandWithChildSensors(project, checkedIds).Count
                        : baseCnt;
                    int extraHw = Math.Max(0, totalCnt - baseCnt);
                    if (baseCnt == 0) {
                        bottom.Status.ForeColor = Ui.Muted;
                        bottom.Status.Text = smartHint;
                    } else {
                        string txt = "已选 " + baseCnt + " 项"
                            + (extraHw > 0 ? (" + 自动带出 " + extraHw + " 条 H/W = 共 " + totalCnt + " 项") : "");
                        if (totalCnt > 45) {
                            bottom.Status.ForeColor = Ui.Warn;
                            txt += "（项数较多，建议按机构拆页更清晰）";
                        } else {
                            bottom.Status.ForeColor = Ui.Ok;
                        }
                        bottom.Status.Text = txt;
                    }
                };
                chkHw.CheckedChanged += (s, e) => updateCountStatus();

                var picker = BuildRecordChecklist(items, checkedIds, covered, initTab, visibleBoundIds, mech => {
                    if (!string.IsNullOrWhiteSpace(mech) && (txtName.Text.Trim() == defName || txtName.Text.Trim().StartsWith("机构", StringComparison.Ordinal) || txtName.Text.Trim() == "总图")) {
                        txtName.Text = mech;
                    }
                }, updateCountStatus);
                var ok = Ui.Primary(isImageImport ? "创建位置图" : "开始截图并标箭头", 148, 36);
                ok.Click += (s, e) => {
                    if (checkedIds.Count == 0) {
                        if (MessageBox.Show(d, "当前尚未勾选任何要标注的器件，是否仍先截取空白底图（建页后可点右侧「选器件」随时添加）？",
                            "尚未勾选器件", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    }
                    d.DialogResult = DialogResult.OK;
                    d.Close();
                };
                var cancel = Ui.Secondary("取消", 76, 34); cancel.DialogResult = DialogResult.Cancel;
                bottom.AddRight(cancel); bottom.AddRight(ok);
                updateCountStatus();
                d.AcceptButton = ok; d.CancelButton = cancel;

                d.Controls.Add(picker);
                d.Controls.Add(top);
                d.Controls.Add(bottom);

                if (d.ShowDialog(FindForm()) != DialogResult.OK) return null;
                var finalIds = items.Where(r => checkedIds.Contains(r.Id)).Select(r => r.Id).ToList();
                if (chkHw.Visible && chkHw.Checked && finalIds.Count > 0) {
                    finalIds = LineupWorkflowOps.ExpandWithChildSensors(project, finalIds);
                }
                return new NewPageRequest {
                    PageName = string.IsNullOrWhiteSpace(txtName.Text) ? defName : txtName.Text.Trim(),
                    RecordIds = finalIds,
                    ZoomToTargets = chkZoom.Checked,
                    AutoDetect = chkDetect.Checked,
                    IncludeChildHw = chkHw.Visible && chkHw.Checked
                };
            }
        }

        HashSet<string> PickBomRecordsDialog(string title, HashSet<string> preChecked) {
            using (var d = new Form()) {
                Ui.Shell(d, title, 680, 520, 540, 400);
                d.FormBorderStyle = FormBorderStyle.Sizable;
                var coveredOther = new HashSet<string>(project.CadPages.Where(pg => pg != CurrentPage()).SelectMany(pg => pg.Points ?? new List<LineupLocationPoint>()).Select(p => p.Id));
                var items = project.Records.Where(r => LineupWorkflowOps.IsMarkableRecord(r, true)).ToList();
                var checkedIds = new HashSet<string>(preChecked ?? Enumerable.Empty<string>());

                var bottom = new ActionBar { Dock = DockStyle.Bottom, Height = Ui.S(58), Padding = Ui.SPad(16, 0, 16, 0) };
                Action updatePickCount = () => {
                    bottom.Status.Text = "本页已选 " + checkedIds.Count + " 项（新勾选的气缸 H/W 若所属气缸已定位将自动跟标）";
                };
                var picker = BuildRecordChecklist(items, checkedIds, coveredOther, 2, null, null, updatePickCount);
                var ok = Ui.Primary("确定", 92, 36); ok.DialogResult = DialogResult.OK;
                var cancel = Ui.Secondary("取消", 76, 34); cancel.DialogResult = DialogResult.Cancel;
                bottom.AddRight(cancel); bottom.AddRight(ok);
                updatePickCount();
                d.AcceptButton = ok; d.CancelButton = cancel;
                d.Controls.Add(picker);
                d.Controls.Add(bottom);
                return d.ShowDialog(FindForm()) == DialogResult.OK ? checkedIds : null;
            }
        }

        // 统一简洁的器件勾选面板：支持按「机构名称」一键筛选与「只勾当前 CAD 画面可见已标件」
        Control BuildRecordChecklist(
            List<LineupRecord> items,
            HashSet<string> checkedIds,
            HashSet<string> coveredOther,
            int initFilterIndex,
            HashSet<string> visibleBoundIds,
            Action<string> onMechanismPicked,
            Action onCheckedChanged = null) {

            var host = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg, Padding = Ui.SPad(16, 8, 16, 8) };

            // 第一行：机构筛选 + 仅勾当前画面可见
            var mechRow = new Panel { Dock = DockStyle.Top, Height = Ui.S(34), BackColor = Ui.Bg, Padding = Ui.SPad(0, 2, 0, 4) };
            var lblMech = new Label { Text = "按机构：", Left = 0, Top = Ui.S(6), AutoSize = true, Font = Ui.F8, ForeColor = Ui.Text2 };
            var cmbMech = new ComboBox { Left = Ui.S(56), Top = Ui.S(2), Width = Ui.S(200), DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Font = Ui.F9 };
            cmbMech.Items.Add("全部机构");
            var mechStats = LineupWorkflowOps.ListMechanisms(project);
            foreach (var st in mechStats) cmbMech.Items.Add(st.Name);
            cmbMech.SelectedIndex = 0;

            var btnPickMechAll = Ui.Small("只勾该机构主件");
            ((FlatButton)btnPickMechAll).SetFore(Ui.Accent);
            btnPickMechAll.Top = Ui.S(2);
            btnPickMechAll.Left = cmbMech.Right + Ui.S(8);
            btnPickMechAll.Visible = false;

            var btnPickVisible = Ui.Small("只勾当前画面可见件" + (visibleBoundIds != null ? " (" + visibleBoundIds.Count + ")" : ""));
            ((FlatButton)btnPickVisible).SetFore(Ui.Ok);
            btnPickVisible.Dock = DockStyle.Right;
            btnPickVisible.Visible = visibleBoundIds != null && visibleBoundIds.Count > 0;

            mechRow.Controls.AddRange(new Control[] { lblMech, cmbMech, btnPickMechAll, btnPickVisible });
            mechRow.Visible = mechStats.Count > 0 || btnPickVisible.Visible;

            // 第二行：状态分段 + 搜索 + 全选/清空
            var bar = new Panel { Dock = DockStyle.Top, Height = Ui.S(38), BackColor = Ui.Bg };
            var seg = new Segmented("已标3D", "未上图", "主器件", "全部") { Height = Ui.S(30), Left = 0, Top = Ui.S(2) };
            seg.Width = seg.PreferredWidth + Ui.S(10);
            seg.SelectedIndex = Math.Max(0, Math.Min(3, initFilterIndex));

            var searchBox = new TextBox { Width = Ui.S(140), BorderStyle = BorderStyle.FixedSingle };
            var btnAll = Ui.Small("全选"); ((FlatButton)btnAll).SetFore(Ui.Text2);
            var btnNone = Ui.Small("清空"); ((FlatButton)btnNone).SetFore(Ui.Text2);
            var rightTools = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, BackColor = Ui.Bg, Top = 0 };
            searchBox.Margin = Ui.SPad(0, 3, 6, 0);
            btnAll.Margin = Ui.SPad(0, 2, 2, 0);
            btnNone.Margin = Ui.SPad(0, 2, 0, 0);
            rightTools.Controls.AddRange(new Control[] { searchBox, btnAll, btnNone });
            bar.Controls.Add(seg);
            bar.Controls.Add(rightTools);
            Action layoutBar = () => {
                int avail = bar.ClientSize.Width;
                if (avail <= 0) return;
                int btnW = btnAll.Width + btnNone.Width + Ui.S(14);
                bool needTwoRows = seg.Width + btnW + Ui.S(96) > avail;
                if (needTwoRows) {
                    seg.Location = new Point(0, Ui.S(2));
                    searchBox.Width = Math.Max(Ui.S(120), avail - btnW - Ui.S(6));
                    rightTools.Location = new Point(0, seg.Bottom + Ui.S(6));
                    bar.Height = rightTools.Bottom + Ui.S(6);
                } else {
                    seg.Location = new Point(0, Ui.S(2));
                    searchBox.Width = Math.Min(Ui.S(180), Math.Max(Ui.S(100), avail - seg.Width - btnW - Ui.S(14)));
                    rightTools.PerformLayout();
                    rightTools.Location = new Point(Math.Max(seg.Right + Ui.S(8), avail - rightTools.Width), Ui.S(1));
                    bar.Height = Ui.S(38);
                }
            };
            bar.Resize += (s, e) => layoutBar();
            layoutBar();

            var clb = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, Font = Ui.F9, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, HorizontalScrollbar = true };
            var rows = new List<LineupRecord>();
            bool updating = false;
            Action refresh = () => {
                updating = true;
                clb.Items.Clear(); rows.Clear();
                string q = (searchBox.Text ?? "").Trim();
                int mode = seg.SelectedIndex;
                string mechFilter = cmbMech.SelectedIndex <= 0 ? "" : Convert.ToString(cmbMech.SelectedItem);
                foreach (var r in items) {
                    string cat = LineupTableData.Category(r.Category);
                    if (mode == 0 && string.IsNullOrEmpty(r.ReferenceKey)) continue;
                    if (mode == 1 && coveredOther.Contains(r.Id)) continue;
                    if (mode == 2 && !LineupWorkflowOps.IsPrimaryMarkable(project, r)) continue;

                    string rMech = LineupWorkflowOps.RecordMechanism(r);
                    if (rMech.Length == 0) rMech = "未分机构";
                    if (mechFilter.Length > 0 && !string.Equals(rMech, mechFilter, StringComparison.OrdinalIgnoreCase)) continue;

                    if (q.Length > 0) {
                        var parentCyl = LineupWorkflowOps.ResolveParentCylinder(project, r);
                        string hay = (r.Number ?? "") + " " + (r.Description ?? "") + " " + (r.Notes ?? "") + " " + rMech + " " + (r.Model ?? "")
                            + (parentCyl == null ? "" : (" " + (parentCyl.Number ?? "") + " " + (parentCyl.Description ?? "") + " " + (parentCyl.Model ?? "")));
                        if (hay.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    }
                    rows.Add(r);
                    bool visNow = visibleBoundIds != null && visibleBoundIds.Contains(r.Id);
                    string badge = (visNow ? "[画面内] " : "") + (coveredOther.Contains(r.Id) ? "[已上图] " : "") + (string.IsNullOrEmpty(r.ReferenceKey) ? "" : "[3D] ");
                    string label = LineupWorkflowOps.FormatRecordLabel(project, r);
                    string tail = rMech.Length > 0 && rMech != "未分机构" ? (" · " + rMech) : "";
                    clb.Items.Add(badge + label + tail, checkedIds.Contains(r.Id));
                }
                updating = false;
            };
            clb.ItemCheck += (s, e) => {
                if (updating || e.Index < 0 || e.Index >= rows.Count) return;
                if (e.NewValue == CheckState.Checked) checkedIds.Add(rows[e.Index].Id);
                else checkedIds.Remove(rows[e.Index].Id);
                if (onCheckedChanged != null) onCheckedChanged();
            };
            cmbMech.SelectedIndexChanged += (s, e) => {
                string mf = cmbMech.SelectedIndex <= 0 ? "" : Convert.ToString(cmbMech.SelectedItem);
                btnPickMechAll.Visible = mf.Length > 0;
                if (mf.Length > 0 && onMechanismPicked != null) onMechanismPicked(mf);
                refresh();
            };
            btnPickMechAll.Click += (s, e) => {
                string mf = cmbMech.SelectedIndex <= 0 ? "" : Convert.ToString(cmbMech.SelectedItem);
                if (mf.Length == 0) return;
                checkedIds.Clear();
                foreach (var r in items) {
                    string rm = LineupWorkflowOps.RecordMechanism(r);
                    if (rm.Length == 0) rm = "未分机构";
                    if (string.Equals(rm, mf, StringComparison.OrdinalIgnoreCase) && LineupWorkflowOps.IsPrimaryMarkable(project, r))
                        checkedIds.Add(r.Id);
                }
                if (seg.SelectedIndex == 0) seg.SelectedIndex = 2;
                else refresh();
                if (onCheckedChanged != null) onCheckedChanged();
            };
            btnPickVisible.Click += (s, e) => {
                if (visibleBoundIds == null) return;
                checkedIds.Clear();
                foreach (var r in items) if (visibleBoundIds.Contains(r.Id)) checkedIds.Add(r.Id);
                cmbMech.SelectedIndex = 0;
                seg.SelectedIndex = 0;
                refresh();
                if (onCheckedChanged != null) onCheckedChanged();
            };
            seg.SelectedIndexChanged += (s, e) => refresh();
            searchBox.TextChanged += (s, e) => refresh();
            btnAll.Click += (s, e) => { updating = true; for (int i = 0; i < rows.Count; i++) { checkedIds.Add(rows[i].Id); clb.SetItemChecked(i, true); } updating = false; if (onCheckedChanged != null) onCheckedChanged(); };
            btnNone.Click += (s, e) => { updating = true; for (int i = 0; i < rows.Count; i++) { checkedIds.Remove(rows[i].Id); clb.SetItemChecked(i, false); } updating = false; if (onCheckedChanged != null) onCheckedChanged(); };
            refresh();

            host.Controls.Add(clb);
            host.Controls.Add(bar);
            host.Controls.Add(mechRow);
            return host;
        }

        void Try(Action act) {
            try { act(); }
            catch (Exception ex) {
                MessageBox.Show(FindForm(), ex.Message, "CAD 位置图", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void DisposeImage() {
            if (scaledImage != null) { scaledImage.Dispose(); scaledImage = null; scaledImageSize = Size.Empty; }
            if (currentImage != null) { currentImage.Dispose(); currentImage = null; }
        }
    }
}
