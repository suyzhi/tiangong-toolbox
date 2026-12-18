using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using F = SolidEdgeFramework;

namespace TianGongCadSuite {
    // 属性卡填写（命令 10）窗口：一行一个文件、一列一个自定义属性，像 Excel 一样改，点「写入」一次落盘。
    //
    // 好用的三招：选一片格子 → 上面输入框填值 → 「填入」；从 Excel 复制一块 → Ctrl+V；选中 → Delete 清空。
    // 改过的格子标黄，文件里还没有的属性标灰；只写改过的文件（标准件、外购件不会被碰）。
    // 表格右边是零件预览（PartPreview）：点一行看它长什么样，再决定填什么。
    public sealed class PropCardForm : Form, IBusyTool {
        static readonly Color EditedBg = Ui.WarnSoft;
        static readonly Color MissingBg = Ui.Subtle;
        const int FixedColumns = 2;   // 文件、材料

        readonly F.Application app;
        readonly PropCardCad cad;
        readonly List<PropCardRow> rows = new List<PropCardRow>();
        List<string> fields;
        readonly DataGridView grid = new DataGridView();
        readonly TextBox filter = new TextBox();
        readonly TextBox fillBox = new TextBox();
        readonly CheckBox fillMissing = new CheckBox();
        readonly Label status = new Label();
        readonly Button write;
        readonly Timer filterDebounce = new Timer { Interval = 140 };
        readonly ToolTip tips = new ToolTip { AutoPopDelay = 16000, InitialDelay = 300 };
        readonly CadKeyShield keyShield;
        bool loading, busy, columnsBuilt;
        DateTime lastAutoRefreshUtc = DateTime.MinValue;
        public bool Busy { get { return busy; } }
        public string BusyWhat { get { return "读写属性"; } }
        // 一百多个文件要读写十几秒到几十秒：期间隔一会儿泵一次消息（窗口禁用着，点不了），不然 Windows 把天工判成"未响应"
        readonly System.Diagnostics.Stopwatch pulse = new System.Diagnostics.Stopwatch();
        void Pulse(string text){
            if (pulse.IsRunning && pulse.ElapsedMilliseconds < 250) return;
            pulse.Restart();
            status.Text = text; status.Refresh();
            try { Application.DoEvents(); } catch { }
        }
        // 忙的时候预览放开文件：预览控件占着当前显示的文件，写属性会被它挡住
        void BeginBusy(){ busy = true; Enabled = false; Cursor = Cursors.WaitCursor; pulse.Reset(); preview.Hold(true); }
        void EndBusy(){ busy = false; Enabled = true; Cursor = Cursors.Default; preview.Hold(false); }

        public PropCardForm(F.Application application){
            app = application;
            cad = new PropCardCad(application);
            preview.App = application;
            fields = PropCardFields.Load(SettingsFile.PathOf(PropCardFields.FileName));
            Ui.Shell(this, Product.Title("属性卡填写"), 1440, 700, 860, 480);
            FormBorderStyle = FormBorderStyle.Sizable;
            keyShield = new CadKeyShield(this, () => busy, ResolveShieldShortcut);

            // ---- 0.9.0「D」：侧栏放文件来源、筛选；正文上面一行"把选中的格子填成"，下面表格；底部写入 ----
            Controls.Add(shell);
            var page = shell.AddPage("属性卡", "属性卡", "");
            int hReload = Ui.S(38), hAdd = Ui.S(30), hLf = Ui.S(20), hFilter = Ui.S(28);
            var top = new Panel { BackColor = Ui.Rail, Height = hReload + Ui.S(6) + hAdd + Ui.S(12) + hLf + Ui.S(4) + hFilter + Ui.S(4) };
            var reload = Ui.Secondary("载入当前文档", 200, 38); reload.Click += (s, e) => LoadActive();
            var add = Ui.Ghost("添加文件…"); add.Click += (s, e) => AddFiles();
            var lf = new Label { Text = "按文件名筛选", AutoSize = false, Font = Ui.F8, ForeColor = Ui.Text2, BackColor = Ui.Rail };
            filter.BorderStyle = BorderStyle.FixedSingle; filter.Font = Ui.F9;
            top.Controls.AddRange(new Control[] { reload, add, lf, filter });
            top.Resize += (s, e) => {
                int w = top.Width, y = 0;
                reload.SetBounds(0, y, w, hReload); y += hReload + Ui.S(6);
                add.SetBounds(0, y, w, hAdd); y += hAdd + Ui.S(12);
                lf.SetBounds(Ui.S(2), y, w, hLf); y += hLf + Ui.S(4);
                filter.SetBounds(0, y, w, hFilter);
            };
            shell.RailTop = top;
            // 侧栏中段：按状态筛（全部 / 改过未写入 / 缺属性 / 读取出错）
            shell.Rail.Visible = true;
            shell.Rail.Kind = StepRail.Mode.Nav;
            shell.Rail.Add("全部文件", "");
            shell.Rail.Add("改过未写入", "").Dot = Color.FromArgb(0xF5, 0x9E, 0x0B);
            shell.Rail.Add("缺属性", "").Dot = Color.FromArgb(0xA1, 0xA1, 0xAA);
            shell.Rail.Add("读取出错", "").Dot = Ui.Bad;
            shell.Rail.SelectedChanged += (s, e) => { if (grid.IsCurrentCellInEditMode) grid.EndEdit(); stateFilter = shell.Rail.Selected; Rebuild(); };
            filterDebounce.Tick += (s, e) => { filterDebounce.Stop(); if (!IsDisposed) Rebuild(); };
            filter.TextChanged += (s, e) => { filterDebounce.Stop(); filterDebounce.Start(); };
            // 侧栏底部：顺便补齐缺的属性
            var foot = new Panel { BackColor = Ui.Rail, Height = Ui.S(76) };
            fillMissing.Text = "写入时顺便补齐缺的属性（标题栏不再显示“错误：没有参考”）";
            fillMissing.Checked = true; Choices.Bind(fillMissing, "propcard.fillMissing"); fillMissing.AutoSize = false; fillMissing.BackColor = Ui.Rail; fillMissing.Font = Ui.F8;
            fillMissing.CheckAlign = ContentAlignment.TopLeft; fillMissing.TextAlign = ContentAlignment.TopLeft;
            fillMissing.Dock = DockStyle.Fill;
            foot.Controls.Add(fillMissing);
            shell.RailBottom = foot;

            // ---- 正文 ----
            var refresh = Ui.Small("刷新属性"); refresh.Click += (s, e) => RefreshFromCad();
            var remove = Ui.Small("移除选中行"); remove.Click += (s, e) => RemoveSelectedRows();
            var columns = Ui.Small("列…"); columns.Click += (s, e) => EditColumns();
            // 撤销修改 = 丢掉全部没写入的格子：手一滑点到就几十格白填，先问一句
            var revert = Ui.Small("撤销修改"); revert.Click += (s, e) => {
                if (grid.IsCurrentCellInEditMode) grid.EndEdit();
                int dirty = rows.Count(r => r.Dirty);
                if (dirty == 0) { status.Text = "没有未写入的修改。"; status.ForeColor = Ui.Muted; return; }
                if (MessageBox.Show(this, "丢掉 " + dirty + " 个文件里还没写入的修改？", "属性卡填写", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                foreach (var r in rows) { r.Edited.Clear(); r.ClearMaterialEdit(); } Rebuild();
            };
            foreach (var b2 in new[] { refresh, remove, columns, revert }) ((FlatButton)b2).SetFore(Ui.Text2);
            shell.AddHeader(page, refresh); shell.AddHeader(page, remove); shell.AddHeader(page, columns); shell.AddHeader(page, revert);
            var stack = new VerticalStack { Dock = DockStyle.Fill, Padding = new Padding(0), Gap = Ui.S(10), AutoScroll = false };
            page.Body.Controls.Add(stack);
            var bar = new Panel { Height = Ui.S(62), BackColor = Ui.Bg };
            var lv = new Label { Text = "把选中的格子填成", AutoSize = false, Font = Ui.F8, ForeColor = Ui.Text2, BackColor = Ui.Bg };
            var fill = Ui.Secondary("填入", 72, 30);
            string tipText = "Ctrl+V 粘贴（可从 Excel 整块复制）· Delete 清空 · 双击改单格";
            var tip = Ui.Muted8(tipText);
            tip.AutoSize = false; tip.AutoEllipsis = true; tip.TextAlign = ContentAlignment.MiddleLeft; tip.BackColor = Ui.Bg;
            tips.SetToolTip(tip, tipText);
            fillBox.BorderStyle = BorderStyle.FixedSingle; fillBox.Font = Ui.F9;
            lv.SetBounds(0, 0, Ui.S(220), Ui.S(22)); fillBox.SetBounds(0, Ui.S(26), Ui.S(240), Ui.S(30));
            fill.Location = new Point(fillBox.Right + Ui.S(10), Ui.S(25));
            bar.Controls.AddRange(new Control[] { lv, fillBox, fill, tip });
            bar.Resize += (s, e) => {
                int x = fill.Right + Ui.S(14);
                tip.SetBounds(x, Ui.S(26), Math.Max(Ui.S(40), bar.Width - x), Ui.S(28));
            };
            fill.Click += (s, e) => SetSelected(fillBox.Text);
            fillBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { SetSelected(fillBox.Text); e.SuppressKeyPress = true; } };
            var gridFrame = Ui.Card("", 0, "");
            gridFrame.Padding = Ui.SPad(2, 2, 2, 8);
            BuildGrid();
            gridFrame.Controls.Add(grid);
            shell.AddHeader(page, PartPreview.Attach(gridFrame, preview, "propcard.preview"));
            var legend = new Label { Text = "黄底 = 改过还没写入　灰底 = 文件里还没有这个属性", AutoSize = false, Height = Ui.S(24), Font = Ui.F8, ForeColor = Ui.Muted, BackColor = Ui.Bg };
            stack.Add(bar); stack.Add(gridFrame, true); stack.Add(legend);

            // ---- 底部 ----
            write = Ui.Primary("写入", 220, 44);
            var close = Ui.Secondary("关闭", 84, 38);
            write.Click += (s, e) => WriteAll();
            close.Click += (s, e) => Close();
            shell.Footer.Padding = Ui.SPad(28, 0, 20, 0);
            shell.Footer.AddRight(close); shell.Footer.AddRight(write);
            shell.Footer.Status = status;
            status.ForeColor = Ui.Muted;
            FormClosing += OnClosing;
            FormClosed += (s, e) => { keyShield.Dispose(); filterDebounce.Stop(); filterDebounce.Dispose(); tips.Dispose(); };
            Activated += (s, e) => TryAutoSyncOpenDocs();
            UpdateStatus();
        }
        Action ResolveShieldShortcut(Keys keyData){
            if (keyData == (Keys.Control | Keys.F)) return () => { if (!IsDisposed) { try { filter.Focus(); filter.SelectAll(); } catch { } } };
            if (grid.IsCurrentCellInEditMode) return null;
            if (keyData == (Keys.Control | Keys.V)) return Paste;
            if (keyData == (Keys.Control | Keys.C)) return CopySelectedCells;
            if (keyData == (Keys.Control | Keys.A)) return () => { if (!IsDisposed) grid.SelectAll(); };
            if (keyData == Keys.Delete) return () => SetSelected("");
            return null;
        }
        void CopySelectedCells(){
            if (busy || grid.SelectedCells.Count == 0) return;
            try {
                var data = grid.GetClipboardContent();
                if (data != null) {
                    string text = data.GetText();
                    if (!string.IsNullOrEmpty(text)) ClipboardUtil.SetText(text);
                }
            } catch { }
        }
        readonly WizardShell shell = new WizardShell { StepCaption = false };
        readonly PartPreview preview = new PartPreview();
        int stateFilter;   // 0 全部 / 1 改过未写入 / 2 缺属性 / 3 读取出错
        bool Missing(PropCardRow r){ foreach (var f in fields) if (!r.Has(f)) return true; return false; }
        bool RowNeedsWrite(PropCardRow r){ return r != null && r.Problem.Length == 0 && r.Locked.Length == 0 && (r.Dirty || r.HasUnsyncedStandardProps(fields)); }

        void BuildGrid(){
            grid.Dock = DockStyle.Fill;
            grid.BackgroundColor = Color.White; grid.BorderStyle = BorderStyle.None;
            grid.AllowUserToAddRows = false; grid.AllowUserToDeleteRows = false; grid.AllowUserToResizeRows = false;
            grid.RowHeadersVisible = false;
            grid.SelectionMode = DataGridViewSelectionMode.CellSelect; grid.MultiSelect = true;
            grid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            grid.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            grid.Font = Ui.F9;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Ui.Rail;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Ui.Muted;
            grid.ColumnHeadersDefaultCellStyle.Font = Ui.F8;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Ui.Rail;
            grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = 34;
            grid.GridColor = Color.FromArgb(0xEE, 0xEE, 0xF0);
            grid.RowTemplate.Height = 32;
            grid.DefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(0xE0, 0xE7, 0xFF);
            grid.DefaultCellStyle.SelectionForeColor = Ui.Text;
            grid.ShowCellToolTips = true;
            grid.CellBeginEdit += (s, e) => {
                if (busy) { e.Cancel = true; return; }
                var r = e.RowIndex >= 0 ? grid.Rows[e.RowIndex].Tag as PropCardRow : null;
                if (r != null && r.Problem.Length > 0) { e.Cancel = true; status.ForeColor = Ui.Warn; status.Text = "这个文件读取失败，不能改（" + r.Problem + "）"; }
                else if (r != null && r.Locked.Length > 0) { e.Cancel = true; status.ForeColor = Ui.Warn; status.Text = r.FileName + "：" + r.Locked; }
            };
            grid.CellValueChanged += (s, e) => {
                if (loading || e.RowIndex < 0 || e.ColumnIndex < FixedColumns) return;
                var cell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
                SetCell(grid.Rows[e.RowIndex], e.ColumnIndex, Convert.ToString(cell.Value));
                UpdateStatus();
            };
            grid.CellFormatting += OnFormat;
            grid.CellMouseEnter += OnCellMouseEnterToolTip;
            // 重建表格时（loading）当前格子会自己跳到第一行：不跟着预览（第一行常是总装配，要加载好几秒）；点了哪行才显示哪行
            grid.CurrentCellChanged += (s, e) => { if (!loading) ShowPreview(); };
            grid.CellClick += (s, e) => { if (e.RowIndex >= 0) ShowPreview(); };
            grid.KeyDown += (s, e) => {
                if (e.Control && e.KeyCode == Keys.V) { Paste(); e.Handled = true; }
                else if (e.Control && e.KeyCode == Keys.C) { CopySelectedCells(); e.Handled = true; }
                else if (e.KeyCode == Keys.Delete) { SetSelected(""); e.Handled = true; }
            };
            grid.SizeChanged += (s, e) => { if (!loading && columnsBuilt) ApplyFreezePane(); };
            grid.DataError += (s, e) => { e.ThrowException = false; };
            RebuildColumns();
        }

        // 当前行的文件显示在右边的预览里
        void ShowPreview(){
            var c = grid.CurrentCell;
            var r = c != null && c.RowIndex >= 0 && c.RowIndex < grid.Rows.Count ? grid.Rows[c.RowIndex].Tag as PropCardRow : null;
            preview.ShowFile(r == null ? "" : r.Path);
        }

        // ---------- 载入 ----------

        public void LoadActive(){
            string source;
            List<string> files;
            // 先问要不要丢掉没写入的修改，再收集：收集会把"哪些文件在 CAD 内存里"换成新文档的。
            // 原来先收集后问，用户点"否"留下旧修改，之后写入时按新文档去找已加载的零件 —— 找不到就写磁盘，
            // 正是 0.8.2 修掉的那个"加载后已被其他用户修改"对话框，一个文件弹一个。
            if (!ConfirmDiscard()) return;
            try { files = cad.Collect(out source); }
            catch (Exception e) { Log.Write("PropCardCollect", e); status.Text = "读当前文档失败：" + e.Message; return; }
            rows.Clear();
            shell.SetTitle("属性卡", source);
            ReadInto(files);
            if (cad.skippedSubs.Count > 0) {
                status.Text = "注意：" + cad.skippedSubs.Count + " 个子装配读不出来，里面的零件没收进来（" + string.Join("、", cad.skippedSubs.Take(3).ToArray()) + (cad.skippedSubs.Count > 3 ? " 等" : "") + "）。等天工加载完再点「载入当前文档」。";
                status.ForeColor = Ui.Warn;
            }
        }

        void AddFiles(){
            using (var dlg = new OpenFileDialog()) {
                dlg.Multiselect = true;
                dlg.Title = "添加要填属性的文件";
                dlg.Filter = "天工零件 / 钣金 / 装配|*.par;*.psm;*.asm";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                ReadInto(new List<string>(dlg.FileNames));
            }
        }

        // 逐个读属性，已在表里的跳过
        void ReadInto(List<string> files){
            var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows) have.Add(r.Path);
            BeginBusy();
            try {
                int n = 0;
                foreach (var f in files) {
                    n++;
                    Pulse("读取中 " + n + " / " + files.Count + " …");
                    if (!have.Add(f)) continue;
                    var row = cad.Read(f);
                    row.Locked = LockReason(f);
                    rows.Add(row);
                }
            } finally { EndBusy(); }
            Rebuild();
        }

        void RemoveSelectedRows(){
            if (grid.IsCurrentCellInEditMode) grid.EndEdit();
            var drop = new HashSet<PropCardRow>();
            foreach (DataGridViewCell c in grid.SelectedCells) drop.Add((PropCardRow)grid.Rows[c.RowIndex].Tag);
            if (drop.Count == 0) return;
            // 移掉的行里有改过没写入的：原来一声不响就丢了
            int dirty = drop.Count(r => r.Dirty);
            if (dirty > 0 && MessageBox.Show(this, "要移除的行里有 " + dirty + " 个文件改过还没写入，移除就丢掉这些修改。继续吗？", "属性卡填写",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            rows.RemoveAll(r => drop.Contains(r));
            Rebuild();
        }

        // 装配引用的标准件库（天工安装目录、Program Files 下）是所有项目共用的：整列填「项目名称」时把库里的螺钉也写了，
        // 保存装配时要么改了共用库、要么因为只读一个个弹框。这些行灰掉、不参与填值
        static string LockReason(string path){
            try {
                string full = System.IO.Path.GetFullPath(path);
                foreach (var root in new[]{ Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) }) {
                    if (string.IsNullOrEmpty(root)) continue;
                    if (full.StartsWith(root.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return "标准件库 / 程序目录里的共用文件，不写属性";
                }
            } catch { }
            return "";
        }

        // ---------- 表格 ----------

        void Rebuild(){
            // 写入 / 换筛选 / 改列以后表格是重建的：原来排序、滚动位置、当前格子全回到开头 ——
            // 一百多行的表按某列排好、填到一半点「写入」，又得重新排、重新找到刚才那一行（0.10.3）
            var sortCol = grid.SortedColumn; string sortField = sortCol == null ? null : (sortCol.Tag as string ?? "#" + sortCol.Index);
            var sortDir = grid.SortOrder == SortOrder.Descending ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
            int firstRow = -1; try { firstRow = grid.FirstDisplayedScrollingRowIndex; } catch { }
            PropCardRow curRow = grid.CurrentCell != null && grid.CurrentCell.RowIndex >= 0 ? grid.Rows[grid.CurrentCell.RowIndex].Tag as PropCardRow : null;
            string curField = grid.CurrentCell != null ? (grid.Columns[grid.CurrentCell.ColumnIndex].Tag as string ?? "#" + grid.CurrentCell.ColumnIndex) : null;
            RebuildRows();
            try {
                if (sortField != null) foreach (DataGridViewColumn c in grid.Columns) if ((c.Tag as string ?? "#" + c.Index) == sortField) { grid.Sort(c, sortDir); break; }
                if (curRow != null) foreach (DataGridViewRow r in grid.Rows) if (r.Tag == curRow) {
                    foreach (DataGridViewColumn c in grid.Columns) if ((c.Tag as string ?? "#" + c.Index) == curField && c.Visible) { grid.CurrentCell = r.Cells[c.Index]; break; }
                    break;
                }
                if (firstRow >= 0 && grid.Rows.Count > 0) grid.FirstDisplayedScrollingRowIndex = Math.Min(firstRow, grid.Rows.Count - 1);
            } catch (Exception e) { Log.Write("PropCardRestoreView", e.Message); }
        }
        void ApplyFreezePane(){
            if (grid.Columns.Count == 0) return;
            try {
                bool want = !(grid.ClientSize.Width > Ui.S(200) && grid.Columns[0].Width > grid.ClientSize.Width * 0.55);
                if (grid.Columns[0].Frozen != want) grid.Columns[0].Frozen = want;
            } catch { }
        }
        void RebuildColumns(){
            loading = true;
            grid.SuspendLayout();
            try {
                grid.Rows.Clear();
                grid.Columns.Clear();
                AddColumn("文件", null, 230, true);
                AddColumn("材料", null, 90, true);
                foreach (var f in fields) AddColumn(f, f, 80, false);
                Ui.FitGrid(grid);
                ApplyFreezePane();
                columnsBuilt = true;
            } finally { grid.ResumeLayout(); loading = false; }
        }

        void RebuildRows(){
            if (!columnsBuilt) RebuildColumns();
            loading = true;
            grid.SuspendLayout();
            try {
                grid.Rows.Clear();
                string key = filter.Text.Trim();
                var batch = new List<DataGridViewRow>(rows.Count);
                foreach (var r in rows) {
                    if (key.Length > 0 && r.FileName.IndexOf(key, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (stateFilter == 1 && !RowNeedsWrite(r)) continue;
                    if (stateFilter == 2 && (r.Problem.Length > 0 || !Missing(r))) continue;
                    if (stateFilter == 3 && r.Problem.Length == 0) continue;
                    var values = new object[FixedColumns + fields.Count];
                    values[0] = r.FileName; values[1] = r.Problem.Length > 0 ? "（读取失败）" : r.Material;
                    for (int i = 0; i < fields.Count; i++) values[FixedColumns + i] = r.Value(fields[i]);
                    var row = new DataGridViewRow();
                    row.CreateCells(grid, values);
                    row.Tag = r;
                    batch.Add(row);
                }
                if (batch.Count > 0) grid.Rows.AddRange(batch.ToArray());
            } finally { grid.ResumeLayout(); loading = false; }
            UpdateStatus();
        }

        DataGridViewTextBoxColumn AddColumn(string header, string field, int width, bool readOnly){
            var c = new DataGridViewTextBoxColumn { HeaderText = header, Tag = field, Width = width, ReadOnly = readOnly, SortMode = DataGridViewColumnSortMode.Automatic };
            if (readOnly) c.DefaultCellStyle.ForeColor = Ui.Muted;
            grid.Columns.Add(c);
            return c;
        }

        void OnFormat(object sender, DataGridViewCellFormattingEventArgs e){
            if (e.RowIndex < 0) return;
            var r = grid.Rows[e.RowIndex].Tag as PropCardRow;
            if (r == null) return;
            if (e.ColumnIndex < FixedColumns) {
                if (r.Locked.Length > 0) e.CellStyle.ForeColor = Ui.Muted;
                if (r.Problem.Length > 0) e.CellStyle.ForeColor = Ui.Bad;
                return;
            }
            string field = (string)grid.Columns[e.ColumnIndex].Tag;
            string targetKey, desiredVal;
            if (r.IsEdited(field)) e.CellStyle.BackColor = EditedBg;
            else if (r.TryGetUnsyncedStandardOrSiblingWrite(field, fields, out targetKey, out desiredVal)) e.CellStyle.BackColor = MissingBg;
            else if (!r.Has(field)) e.CellStyle.BackColor = MissingBg;
        }

        // 悬停进入单元格时按需写入 cell.ToolTipText（非 VirtualMode / 无 DataSource 的 DataGridView 不会触发 CellToolTipTextNeeded）
        void OnCellMouseEnterToolTip(object sender, DataGridViewCellEventArgs e){
            if (e.RowIndex < 0 || e.RowIndex >= grid.Rows.Count || e.ColumnIndex < 0 || e.ColumnIndex >= grid.Columns.Count) return;
            var r = grid.Rows[e.RowIndex].Tag as PropCardRow;
            if (r == null) return;
            string tip;
            if (e.ColumnIndex < FixedColumns) {
                tip = r.Problem.Length > 0 ? r.Problem : r.Locked.Length > 0 ? r.Path + "\r\n" + r.Locked : r.Path;
            } else {
                string field = (string)grid.Columns[e.ColumnIndex].Tag;
                string desiredStd, curStd, targetKey, desiredVal;
                if (r.IsEdited(field)) tip = "改过，还没写入";
                else if (r.IsStandardPropUnsynced(field, out desiredStd, out curStd)) tip = "文件标准属性「" + field + "」当前为「" + curStd + "」，与遗留属性「" + desiredStd + "」不一致，点「写入」即可同步到文件标准属性与工程图";
                else if (r.TryGetUnsyncedStandardOrSiblingWrite(field, fields, out targetKey, out desiredVal)) {
                    var fSpec = PropCardStandardProps.Find(field);
                    var tSpec = PropCardStandardProps.Find(targetKey);
                    bool sameTarget = string.Equals(targetKey, field, StringComparison.OrdinalIgnoreCase)
                        || (fSpec != null && tSpec != null && string.Equals(fSpec.CanonicalKey, tSpec.CanonicalKey, StringComparison.Ordinal));
                    if (!sameTarget) {
                        string curTarget = r.Value(targetKey);
                        tip = curTarget.Length > 0
                            ? ("标题栏关联属性「" + targetKey + "」当前为「" + curTarget + "」，点「写入」将同步写入「" + desiredVal + "」")
                            : ("标题栏关联属性「" + targetKey + "」尚未同步，点「写入」将同步写入「" + desiredVal + "」");
                    } else {
                        string kind = fSpec != null ? "文件标准属性" : "文件属性";
                        tip = kind + "「" + field + "」当前为「" + r.Value(field) + "」，点「写入」将同步写入「" + desiredVal + "」";
                    }
                }
                else if (!r.Has(field)) tip = "文件里还没有「" + field + "」这个属性";
                else tip = "";
            }
            var cell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
            if (!string.Equals(cell.ToolTipText ?? "", tip, StringComparison.Ordinal)) cell.ToolTipText = tip;
        }

        bool SetCell(DataGridViewRow gridRow, int column, string value, bool invalidate = true){
            if (column < FixedColumns) return false;
            var r = (PropCardRow)gridRow.Tag;
            if (r.Problem.Length > 0) return false;   // 读失败的文件不改（见 WriteAll）
            if (r.Locked.Length > 0) return false;    // 标准件库里的共用件：整列填值、粘贴都跳过
            string field = (string)grid.Columns[column].Tag;
            r.Set(field, value);
            loading = true;
            try { gridRow.Cells[column].Value = r.Value(field); } finally { loading = false; }
            if (invalidate) grid.InvalidateRow(gridRow.Index);
            return true;
        }

        void SetSelected(string value){
            if (grid.IsCurrentCellInEditMode) grid.EndEdit();
            int n = 0;
            grid.SuspendLayout();
            try {
                foreach (DataGridViewCell c in grid.SelectedCells) {
                    if (c.ColumnIndex < FixedColumns) continue;
                    if (SetCell(grid.Rows[c.RowIndex], c.ColumnIndex, value, false)) n++;
                }
            } finally { grid.ResumeLayout(); }
            if (n == 0) {
                status.ForeColor = Ui.Warn;
                status.Text = "先在表里选中可修改的格子（文件名、材料列及锁定/读取失败行不能改）";
            } else { grid.Invalidate(); UpdateStatus(); }
        }

        // 一个值：填满所有选中的格子；一块值：从选区左上角开始照搬
        void Paste(){
            if (busy || grid.IsCurrentCellInEditMode) return;
            bool clipBusy;
            string text = ClipboardUtil.GetText(out clipBusy);
            var block = PropCardFields.ParseClipboard(text);
            if (block.Count == 0) {
                if (clipBusy) { status.ForeColor = Ui.Warn; status.Text = "剪贴板正被其他程序占用，请重试一次 Ctrl+V。"; }
                return;
            }
            if (block.Count == 1 && block[0].Length == 1) { SetSelected(block[0][0]); return; }
            int top = int.MaxValue, left = int.MaxValue;
            foreach (DataGridViewCell c in grid.SelectedCells) { top = Math.Min(top, c.RowIndex); left = Math.Min(left, c.ColumnIndex); }
            if (top == int.MaxValue) return;
            grid.SuspendLayout();
            try {
                for (int i = 0; i < block.Count && top + i < grid.Rows.Count; i++)
                    for (int j = 0; j < block[i].Length && left + j < grid.Columns.Count; j++)
                        SetCell(grid.Rows[top + i], left + j, block[i][j], false);
            } finally { grid.ResumeLayout(); }
            grid.Invalidate();
            UpdateStatus();
        }

        void EditColumns(){
            if (grid.IsCurrentCellInEditMode) grid.EndEdit();
            string text = Ui.Prompt(this, "列", "要填的属性名，用顿号或逗号隔开（留空恢复默认）", PropCardFields.Join(fields));
            if (text == null) return;
            var next = PropCardFields.Parse(text);
            next = next.Count > 0 ? next : new List<string>(PropCardFields.Default);
            // 去掉的列上有改过还没写入的格子（0.8.5）：原来这些修改既不写、也不清，行一直标着"改过"，写入按钮永远灰不下去；
            // 标准属性别名切换（如 Author ↔ 作者 / Revision ↔ 版本号）仍视为同一列，保留待写入修改。
            int lost = 0;
            foreach (var r in rows) foreach (var k in r.Edited.Keys) if (!ColumnSetContainsKey(next, k)) lost++;
            if (lost > 0) {
                if (MessageBox.Show(this, "去掉的列里有 " + lost + " 个格子改过还没写入，去掉列就丢掉这些修改。继续吗？", "属性卡填写", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                foreach (var r in rows) foreach (var k in r.Edited.Keys.ToList()) if (!ColumnSetContainsKey(next, k)) r.Edited.Remove(k);
            }
            fields = next;
            try { PropCardFields.Save(SettingsFile.PathOf(PropCardFields.FileName), fields); } catch (Exception e) { Log.Write("PropCardFieldsSave", e); }
            RebuildColumns();
            Rebuild();
        }

        static bool ColumnSetContainsKey(IList<string> cols, string key){
            if (cols == null || string.IsNullOrEmpty(key)) return false;
            if (cols.Contains(key)) return true;
            var spec = PropCardStandardProps.Find(key);
            if (spec == null) return false;
            for (int i = 0; i < cols.Count; i++) {
                var cSpec = PropCardStandardProps.Find(cols[i]);
                if (cSpec != null && string.Equals(cSpec.CanonicalKey, spec.CanonicalKey, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        void TryAutoSyncOpenDocs(){
            if (busy || loading || IsDisposed || app == null || rows.Count == 0) return;
            if ((DateTime.UtcNow - lastAutoRefreshUtc).TotalMilliseconds < 800) return;
            lastAutoRefreshUtc = DateTime.UtcNow;
            cad.InvalidateOpenCache();
            int updated = 0;
            for (int i = 0; i < rows.Count; i++) {
                PropCardRow fresh;
                if (!cad.TryReadDirectOpenDoc(rows[i].Path, out fresh)) continue;
                if (rows[i].MergeOriginal(fresh.Original, fresh.StandardOriginal, fresh.Material, fresh.Problem)) updated++;
            }
            if (updated > 0) {
                Rebuild();
                status.Text = "已自动同步 " + updated + " 个天工打开文档的最新属性。";
                status.ForeColor = Ui.Ok;
            }
        }

        void RefreshFromCad(){
            if (busy || rows.Count == 0) return;
            if (grid.IsCurrentCellInEditMode) grid.EndEdit();
            BeginBusy();
            int updated = 0;
            try {
                cad.InvalidateOpenCache();
                for (int i = 0; i < rows.Count; i++) {
                    Pulse("刷新属性 " + (i + 1) + " / " + rows.Count + " …");
                    var fresh = cad.Read(rows[i].Path);
                    if (rows[i].MergeOriginal(fresh.Original, fresh.StandardOriginal, fresh.Material, fresh.Problem)) updated++;
                }
            } finally {
                lastAutoRefreshUtc = DateTime.UtcNow;
                EndBusy();
            }
            Rebuild();
            status.Text = updated > 0
                ? "已从天工刷新属性：更新 " + updated + " 个文件（保留未写入的修改）。"
                : "已核对全部 " + rows.Count + " 个文件，属性均为最新。";
            status.ForeColor = updated > 0 ? Ui.Ok : Ui.Muted;
        }

        // ---------- 写入 ----------

        void WriteAll(){
            if (grid.IsCurrentCellInEditMode) grid.EndEdit();
            if (!cad.Rebind()) {
                status.Text = "载入这张表的「" + cad.RootName + "」已经关掉了：在天工里重新打开它（设成当前文档）再点写入，表里改过的值都还在。";
                status.ForeColor = Ui.Bad;
                return;
            }
            var dirtyRows = rows.Where(r => r.Dirty || RowNeedsWrite(r)).ToArray();
            int ok = 0, total = 0, unsaved = 0;
            var problems = new List<string>();
            BeginBusy();
            write.Enabled = false;
            try {
                using (cad.BeginWriteSession(dirtyRows.Where(r => r.Problem.Length == 0).Select(r => r.Path))) {
                    foreach (var r in dirtyRows) {
                        total++;
                        // 读失败的文件不知道原来有哪些属性：照写的话「补齐」会把它原有的属性全当成缺的、写成空值
                        if (r.Problem.Length > 0) { problems.Add(r.FileName + "：读取失败的文件不写（" + r.Problem + "），请先点「载入当前文档」重读"); continue; }
                        Pulse("写入中 " + total + " …　" + r.FileName);
                        HashSet<string> overwriteKeys;
                        var writes = r.Writes(fields, fillMissing.Checked, true, out overwriteKeys);
                        if (writes.Count == 0) { total--; continue; }
                        string result = cad.Write(r, writes, overwriteKeys);
                        if (result == PropCardCad.SaveHint) { r.Committed(writes, overwriteKeys); ok++; unsaved++; }
                        else if (result.Length == 0) { r.Committed(writes, overwriteKeys); ok++; }
                        else problems.Add(r.FileName + "：" + result);
                    }
                }
            } finally {
                lastAutoRefreshUtc = DateTime.UtcNow;
                EndBusy();
            }
            Rebuild();
            status.Text = "写好 " + ok + " / " + total + " 个文件"
                + (unsaved > 0 ? "；其中 " + unsaved + " 个在 CAD 里开着，写进了 CAD，请回 CAD 按 Ctrl+S 保存（装配 / 工程图里的零件会一起保存）" : "")
                + (problems.Count > 0 ? "；" + problems.Count + " 个没写进去" : "");
            status.ForeColor = problems.Count > 0 || unsaved > 0 ? Ui.Warn : Ui.Ok;
            lastProblems = problems;
            if (problems.Count > 0 && !quiet) {
                var lines = problems.Count > 15 ? problems.GetRange(0, 15) : problems;
                MessageBox.Show(this, string.Join("\r\n", lines.ToArray()) + (problems.Count > 15 ? "\r\n……共 " + problems.Count + " 条，详见 panel.log" : ""),
                    "属性卡填写", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void UpdateStatus(){
            int files = 0, cells = 0, unsyncedOnly = 0;
            foreach (var r in rows) {
                if (r.Dirty) { files++; cells += r.Edited.Count; }
                else if (RowNeedsWrite(r)) { files++; unsyncedOnly++; }
            }
            write.Text = files > 0 ? "写入 " + files + " 个文件" : "写入";
            write.Enabled = files > 0;
            shell.Rail.SetCount(0, rows.Count.ToString(), false);
            shell.Rail.SetCount(1, files.ToString(), files == 0);
            int miss = rows.Count(r => r.Problem.Length == 0 && Missing(r)), bad = rows.Count(r => r.Problem.Length > 0);
            shell.Rail.SetCount(2, miss.ToString(), miss == 0);
            shell.Rail.SetCount(3, bad.ToString(), bad == 0);
            status.ForeColor = Ui.Muted;
            string detail = "";
            if (cells > 0 && unsyncedOnly > 0) detail = "　·　待写入 " + files + " 个文件（改了 " + cells + " 格 + " + unsyncedOnly + " 个待同步标准属性）";
            else if (cells > 0) detail = "　·　改了 " + files + " 个文件 " + cells + " 格";
            else if (unsyncedOnly > 0) detail = "　·　" + unsyncedOnly + " 个文件有标准属性待同步工程图";
            status.Text = rows.Count == 0 ? "没有文件：点左边的「载入当前文档」或「添加文件…」"
                : "共 " + rows.Count + " 个文件" + (grid.Rows.Count != rows.Count ? "（筛出 " + grid.Rows.Count + " 个）" : "") + detail;
        }

        bool ConfirmDiscard(){
            if (grid.IsCurrentCellInEditMode) grid.EndEdit();
            int files = 0;
            foreach (var r in rows) if (r.Dirty) files++;
            if (files == 0) return true;
            return MessageBox.Show(this, files + " 个文件的修改还没写入，继续就丢掉这些修改。继续吗？", "属性卡填写",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        }

        bool forceClose, quiet;
        List<string> lastProblems = new List<string>();
        void OnClosing(object sender, FormClosingEventArgs e){
            if (busy && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
            if (!forceClose && !ConfirmDiscard()) e.Cancel = true;
        }

#if TG_DEV_BUILD
        // 真机探针用（Diagnostics.PropCardFormTest）：走窗口的真实路径 —— 选中某列前 n 行 → 填入 → 写入
        internal string TestFillAndWrite(string field, string value, int rowCount){
            int col = -1;
            for (int i = 0; i < grid.Columns.Count; i++) if ((string)grid.Columns[i].Tag == field) col = i;
            if (col < 0) return "no column " + field;
            grid.ClearSelection();
            // 预览先显示第一行（用户点过一行就是这样）：预览控件占着这个文件，写属性时必须放开
            if (grid.Rows.Count > 0) { grid.CurrentCell = grid.Rows[0].Cells[0]; preview.TestShowNow(); }
            string held = "PREVIEW " + preview.TestState() + " | ";
            grid.ClearSelection();
            for (int i = 0; i < rowCount && i < grid.Rows.Count; i++) grid.Rows[i].Cells[col].Selected = true;
            quiet = true;
            fillBox.Text = value;
            SetSelected(value);
            string before = status.Text + " | button=" + write.Text;
            WriteAll();
            return held + "rows=" + rows.Count + " | " + before + " | after: " + status.Text + " | problems: " + string.Join(" ; ", lastProblems.ToArray());
        }
        internal void TestForceClose(){ forceClose = true; Close(); }
        internal PartPreview TestPreview { get { return preview; } }
        internal DataGridView TestGrid { get { return grid; } }
        // 截图用：改几格，让黄色 / 灰色都出现
        internal void TestEditSome(){
            for (int i = 0; i < 3 && i < grid.Rows.Count; i++) SetCell(grid.Rows[i], FixedColumns, "示例零件" + (i + 1));
            if (grid.Rows.Count > 4) SetCell(grid.Rows[4], FixedColumns + 2, "模组PACK实验室项目");
            UpdateStatus();
        }
#endif
    }
}
