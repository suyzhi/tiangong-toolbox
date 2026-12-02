using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using A=SolidEdgeAssembly;
using F=SolidEdgeFramework;
using P=SolidEdgePart;
using G=SolidEdgeGeometry;
using S=SolidEdgeFrameworkSupport;
using W=System.Windows.Forms;

namespace TianGongCadSuite {
    // 原生 CAD 测试与界面状态测试。纯逻辑部分（含 Assert / checks）在 AutoHolePureTests.cs。
    public static partial class AutoHoleTests {
        // ---------- 界面状态回归（不需要 CAD） ----------
        // "参数面板"这一类问题都能在这里钉死：勾了盲孔深度框还是灰的、选了 M6 孔径不回填、
        // 换回通孔以后参数卡片里留一条空带 …… 全都不需要 CAD，直接断言控件状态。
        // 之前这些只能靠人眼看截图，所以漏了整整两个。
        public static void UiState(){
            checks = 0;
            using (var form = new AutoHoleForm(null, null)) {
                form.CreateControl();
                var all = new List<W.Control>();
                Collect(form, all);
                var through = Radio(all, "贯通");
                var blind = Radio(all, "盲孔");
                var threadFull = Radio(all, "全长");
                var threadPart = Radio(all, "指定深度");
                var chamfer = Chk(all, "孔口倒角");
                Assert(through != null && blind != null && chamfer != null, "窗口里有贯通/盲孔单选和孔口倒角勾选框");
                Assert(threadFull != null && threadPart != null, "窗口里有螺纹「全长 / 指定深度」单选");
                var kind = FindControl<Segmented>(form);
                Assert(kind != null && kind.Items.Count == 4 && kind.Items[0] == "通孔" && kind.Items[1] == "螺纹孔"
                       && kind.Items[2] == "圆柱沉孔" && kind.Items[3] == "锥形沉孔", "孔型是四段按钮：通孔/螺纹孔/圆柱沉孔/锥形沉孔");
                var bottom = Combo(all, new string[]{ "平底", "V 型底" });
                var size = Combo(all, new string[]{ "自定义" });
                Assert(bottom != null && size != null, "窗口里有孔底/规格下拉框");
                var dia = Num(all, 0.1M, 500M, 6M);
                var depth = Num(all, 0.1M, 2000M, 10M);
                var ang = Num(all, 30M, 179M, 118M);
                var tdepth = Num(all, 0.5M, 2000M, 12M);
                var chamferSet = Num(all, 0.1M, 20M, 0.5M);
                Assert(dia != null && depth != null && ang != null && tdepth != null && chamferSet != null,
                       "窗口里有孔径/深度/孔底角度/螺纹深度/倒角数值框");
                var grid = FindControl<FieldGrid>(form);
                Assert(grid != null, "孔参数由 FieldGrid 排版（行可以整行隐藏、自动顶上）");

                // ① 默认贯通：深度、孔底、孔底角度都不该能改
                Assert(through.Checked && !blind.Checked, "默认是贯通孔");
                Assert(!depth.Enabled && !bottom.Enabled && !ang.Enabled, "贯通时深度/孔底/孔底角度都禁用");

                // ② 改盲孔：深度和孔底必须立刻可用。
                //     原来 WriteBack() 在"没选中参考孔"这条路上直接 return，跳过了 ShowKindFields，
                //     深度框一直灰着 —— 用户勾了"盲孔"却填不了深度。
                blind.Checked = true;
                Assert(!through.Checked, "选盲孔后贯通自动取消（单选）");
                Assert(depth.Enabled, "改成盲孔后深度框必须可用（曾经是灰的）");
                Assert(bottom.Enabled, "改成盲孔后孔底下拉必须可用");
                Assert(!ang.Enabled, "平底时孔底角度仍然禁用");
                bottom.SelectedIndex = 1;
                Assert(ang.Enabled, "选 V 型底后孔底角度可用");
                bottom.SelectedIndex = 0;
                through.Checked = true;
                Assert(!depth.Enabled, "切回贯通后深度框又禁用");

                // ③ 孔口倒角：勾上以后倒角尺寸才能填
                Assert(!chamferSet.Enabled, "没勾倒角时倒角尺寸禁用");
                chamfer.Checked = true;
                Assert(chamfer.Checked && chamferSet.Enabled, "勾上孔口倒角后倒角尺寸可填");
                chamfer.Checked = false;

                // ④ 换孔型：螺纹/沉孔/锥孔那一行按孔型出现；倒角行跟着上下移，参数网格跟着变高变矮（中间不留空带）
                var threadRow = RowOf(grid, "螺纹"); var cboreRow = RowOf(grid, "沉孔"); var csinkRow = RowOf(grid, "锥孔"); var chamferRow = RowOf(grid, "倒角");
                Assert(threadRow != null && cboreRow != null && csinkRow != null && chamferRow != null, "螺纹/沉孔/锥孔/倒角四行都在（只是按孔型显示）");
                Assert(!threadRow.Shown && !cboreRow.Shown && !csinkRow.Shown, "通孔时螺纹/沉孔/锥孔行都隐藏");
                int h0 = grid.Height;
                int y0 = grid.TopOf(chamferRow);
                kind.SelectedIndex = 2;
                Assert(cboreRow.Shown && !csinkRow.Shown && !threadRow.Shown, "圆柱沉孔时只出现沉孔行");
                Assert(grid.TopOf(chamferRow) > y0, "圆柱沉孔时倒角行被顶下一行（给沉孔行让位）");
                Assert(grid.Height > h0, "多一行时参数网格变高");
                kind.SelectedIndex = 3;
                Assert(csinkRow.Shown && !cboreRow.Shown, "锥形沉孔时只出现锥孔行");
                Assert(!chamfer.Enabled, "锥形沉孔不叠加孔口倒角");
                kind.SelectedIndex = 0;
                Assert(grid.TopOf(chamferRow) == y0, "切回通孔后倒角行顶回原位");
                Assert(grid.Height == h0, "切回通孔后参数网格收回原高度，中间不留空带");

                // ⑤ 螺纹孔：选标准规格，孔径按表回填（草稿也一样），螺纹深度行出现、默认全长
                kind.SelectedIndex = 1;
                Assert(threadRow.Shown, "螺纹孔时出现螺纹深度行");
                int mi = IndexOfItem(size, "M6");
                Assert(mi > 0, "规格下拉里有 M6");
                size.SelectedIndex = mi;
                Assert(dia.Value == 4.917M, "选 M6 后孔径回填成内小径 4.917（不能被圆成 4.92），实得 " + dia.Value);
                // 动一下别的参数（规格会按控件现读重建）：仍然要是天工标准孔，否则天工孔命令里显示 *
                chamfer.Checked = true; chamfer.Checked = false;
                Assert(FindLabelContains(form, "天工标准孔：标准螺纹 M6") != null, "改过别的参数后，M6 螺纹孔仍是天工标准孔");
                Assert(threadFull.Checked, "螺纹默认全长（原来 CAD 默认只攻 2mm）");
                Assert(!tdepth.Enabled, "全长时螺纹深度框禁用");
                threadPart.Checked = true;
                Assert(tdepth.Enabled, "选「指定深度」后螺纹深度框可填");
                Assert(tdepth.Value == 12M, "M6 默认指定螺纹深度 = 2×公称直径 = 12，实得 " + tdepth.Value);
                var sec = FindControl<HoleSectionView>(form);
                var mdl = FindControl<HoleModelView>(form);
                Assert(sec != null && mdl != null, "窗口里有剖面视图和 3D 参考视图");
                Assert(sec.Shape != null && !sec.Shape.ThreadFull && Math.Abs(sec.Shape.ThreadDepthMm - 12) < 0.01,
                       "剖面的装饰螺纹按指定深度 12 画，实得 " + (sec.Shape == null ? "null" : sec.Shape.ThreadDepthMm.ToString(CultureInfo.InvariantCulture)));
                tdepth.Value = 8M;
                Assert(Math.Abs(sec.Shape.ThreadDepthMm - 8) < 0.01, "改螺纹深度后剖面立刻跟着变");
                // 盲孔 10 + 螺纹深 15：规格不成立 —— 视图拒画、编辑区红字说原因
                blind.Checked = true; depth.Value = 10M; tdepth.Value = 15M;
                Assert(sec.Shape.Problem.Contains("超过"), "盲孔里螺纹深度超过孔深时视图拒画并说明：" + sec.Shape.Problem);
                Assert(FindLabelPrefix(form, "⚠") != null, "编辑区用红字说出螺纹深度的问题");
                tdepth.Value = 8M;
                Assert(sec.Shape.Problem.Length == 0, "螺纹深度改回孔深以内后恢复正常");
                threadFull.Checked = true;
                Assert(sec.Shape.ThreadFull && Math.Abs(sec.Shape.ThreadDepthMm - 10) < 0.01, "盲孔全长螺纹 = 攻到孔底（10）");
                through.Checked = true;
                // 换规格：螺纹还是全长时，"指定深度"的默认值跟着新规格走（M8 → 16）
                size.SelectedIndex = IndexOfItem(size, "M8");
                threadPart.Checked = true;
                Assert(tdepth.Value == 16M, "换成 M8 后默认指定螺纹深度 = 16，实得 " + tdepth.Value);
                // 用户指定过的深度，换规格时保留
                tdepth.Value = 9M;
                size.SelectedIndex = IndexOfItem(size, "M6");
                Assert(tdepth.Value == 9M && threadPart.Checked, "手填的螺纹深度换规格时保留（实得 " + tdepth.Value + "）");
                threadFull.Checked = true;

                // ⑥ 换孔型同样按表重填：螺纹孔 M6 切成通孔 -> M6 的中等装配过孔 6.6
                kind.SelectedIndex = 0;
                Assert(Math.Abs((double)dia.Value - 6.6) < 0.01, "M6 螺纹孔切成通孔后孔径 = 过孔 6.6，实得 " + dia.Value);

                // ⑦ 按钮都在（别被排版挤没了）；没有装配时「同步孔位」不可用
                // 0.9.0：主按钮能打时写「开始打孔 N 个孔」；全部重选 / 撤销 / 改孔型收进「更多」菜单
                Assert(FindButtonPrefix(form, "开始打孔") != null, "有开始打孔按钮");
                Assert(FindButtonPrefix(form, "更多") != null, "有「更多」按钮（全部重选、撤销本次打孔、改孔型在它的菜单里）");
                Assert(FindButton(form, "移除") != null && FindButton(form, "清空") != null, "参考孔/打孔面卡片上有移除、清空按钮");
                var sync = FindButton(form, "同步孔位");
                Assert(sync != null && !sync.Enabled, "有「同步孔位」按钮，没有装配时不可用");
                Assert(FindButton(form, "检查") != null, "有「检查」关联孔按钮（0.7.8 起不再自动查，要点它）");
                var keep = Chk(all, "保持与参考孔关联");
                Assert(keep != null && keep.Checked && form.KeepLink, "「保持与参考孔关联」默认勾选");

                // ⑧ 孔形状参考的两个视图真的拿到了形状
                Assert(sec.Shape != null && mdl.Shape != null, "两个视图都拿到了孔形状");
                Assert(sec.Shape.Kind == HoleKind.Through && Math.Abs(sec.Shape.HoleDiameterMm - 6.6) < 0.01,
                       "剖面画的是通孔 Φ6.6，实得 " + sec.Shape.Summary);
                Assert(sec.Width > 0 && sec.Height > 0, "剖面视图有可画尺寸 " + sec.Width + "x" + sec.Height);
                Assert(mdl.Width > 0 && mdl.Height > 0, "3D 参考视图有可画尺寸 " + mdl.Width + "x" + mdl.Height);

                // ⑨ 改参数，形状要立刻跟着变
                kind.SelectedIndex = 2;
                Assert(sec.Shape.Kind == HoleKind.Counterbore, "换成圆柱沉孔后剖面跟着变");
                Assert(sec.Shape.MouthDiameterMm > sec.Shape.HoleDiameterMm, "沉孔的孔口比主孔大");
                dia.Value = 3.2M;
                Assert(Math.Abs(sec.Shape.HoleDiameterMm - 3.2) < 0.01, "改孔径后剖面立刻跟着变，实得 " + sec.Shape.HoleDiameterMm);
                blind.Checked = true;
                bottom.SelectedIndex = 1;
                chamfer.Checked = true;
                kind.SelectedIndex = 3;
                Assert(through.Checked && !blind.Checked && !through.Enabled && !blind.Enabled, "盲孔切到锥形沉孔：自动恢复贯通并禁用深度单选");
                Assert(!depth.Enabled && !bottom.Enabled && !ang.Enabled && !chamfer.Enabled && !chamfer.Checked,
                    "切到锥形沉孔：深度/孔底/孔底角/倒角全部同步禁用并清除");
                Assert(sec.Shape != null && sec.Shape.Through && !sec.Shape.Chamfer, "切到锥形沉孔后剖面变为贯通无倒角");
                kind.SelectedIndex = 0;

                // ⑩ 0.9.1：点平面的意思按页面定（参考孔页 = 认面上的孔，打孔面页 = 打孔面），不再有开关
                Assert(Chk(all, "点平面时自动识别面上的孔") == null, "「点平面时自动识别面上的孔」开关已去掉");
                Assert(form.PageForTest == 0 && form.ScanFaceOnPick, "开窗在参考孔页：点平面 = 认面上的孔");
                form.ScanFaceOnPick = false;
                Assert(form.PageForTest == 1, "测试开关 ScanFaceOnPick=false 翻到打孔面页");
                form.GoPageForTest(0);

                // ⑪ 有参考孔以后：Φ6.6（M6 过孔）自动反推成 M6 螺纹孔、螺纹全长；编辑区写明正在改哪一组
                form.AddReferenceForTest(6.6, 4);
                Assert(kind.SelectedIndex == 1, "Φ6.6 参考孔自动反推成螺纹孔（实得孔型 #" + kind.SelectedIndex + "）");
                Assert(threadFull.Checked, "自动反推出来的螺纹孔默认全长");
                Assert(FindLabelPrefix(form, "正在编辑：Φ6.6") != null, "编辑区写明正在改 Φ6.6 这一组");
                threadPart.Checked = true;
                Assert(form.UiSummary().Contains("螺纹深 12"), "改成指定深度后，参考孔组的规格跟着变：" + form.UiSummary());
                Assert(form.SelfCheck().Length == 0, "全部孔型 × 规格组合过一遍编辑器没有异常");

                // ⑫ 0.9.0 侧栏向导：四步，翻页立刻生效（动画只是盖在上面的一张图，状态是同步的）
                var rail = FindControl<StepRail>(form);
                Assert(rail != null && rail.Items.Count == 4 && rail.Items[0].Title == "参考孔" && rail.Items[3].Title == "预览并打孔", "左侧步骤栏四步：参考孔/打孔面/孔规格/预览并打孔");
                Assert(rail.Items[0].Done && rail.Items[0].Sub.Contains("4 个孔"), "有参考孔以后第 1 步打勾、小字写孔数：" + rail.Items[0].Sub);
                Assert(!rail.Items[1].Done, "还没点打孔面：第 2 步没打勾");
                form.GoPageForTest(1);
                Assert(form.PageForTest == 1 && rail.Selected == 1, "翻到第 2 步");
                var next = FindButtonPrefix(form, "下一步");
                Assert(next != null && next.Text == "下一步：孔规格", "还不能打孔时主按钮是「下一步：孔规格」，实得 " + (next == null ? "null" : next.Text));
                form.GoPageForTest(3);
                var drill = FindButtonPrefix(form, "开始打孔");
                Assert(drill != null && !drill.Enabled, "最后一步、还没有打孔面：开始打孔是灰的");
            }
            PatternUiState();
            CheckUiState();
            ResponsiveLayoutUiState();
            Console.WriteLine("AUTO-HOLE UI ASSERTIONS " + checks);
        }

        // 自动布局回归：多组参考孔、窄窗/矮窗、所有参数行展开时，零裁切、零兄弟控件遮挡、滚动后重排不错位
        static void ResponsiveLayoutUiState(){
            // 1. AutoHoleForm：12 组参考孔 + 沉孔/盲孔/倒角，在默认尺寸、最小尺寸与极窄/极矮尺寸下零遮挡零裁切
            using (var form = new AutoHoleForm(null, null)) {
                form.ShowInTaskbar = false;
                form.StartPosition = W.FormStartPosition.Manual;
                form.Location = new System.Drawing.Point(-20000, -20000);
                form.Show();
                W.Application.DoEvents();
                double[] dias = { 2.5, 3.2, 4.2, 5.0, 6.6, 8.5, 10.2, 11.0, 13.5, 16.0, 17.5, 22.0 };
                for (int i = 0; i < dias.Length; i++) form.AddReferenceForTest(dias[i], i + 2);
                form.GoPageForTest(2);
                var kind = FindControl<Segmented>(form);
                var all = new List<W.Control>(); Collect(form, all);
                var blind = Radio(all, "盲孔");
                var chamfer = Chk(all, "孔口倒角");
                kind.SelectedIndex = 2; blind.Checked = true; chamfer.Checked = true;
                W.Application.DoEvents();

                var tabs = FindControl<ChipTabs>(form);
                Assert(tabs != null && tabs.Count == 12 && tabs.VisibleChipCount == 12, "多组参考孔：ChipTabs 完整保留全部 12 组标签");
                Assert(tabs.Height > Ui.S(50), "多组参考孔：ChipTabs 自动多行折行增高，实得 " + tabs.Height);
                var selRect = tabs.ChipBounds(11);
                Assert(selRect.Top >= 0 && selRect.Bottom <= tabs.Height, "多组参考孔：最后一组（当前选中）自动滚入可视区域 " + selRect + " / H=" + tabs.Height);
                AssertNoOverlapOrGridClip("AutoHole p2 default", form);

                form.Size = form.MinimumSize;
                W.Application.DoEvents();
                AssertNoOverlapOrGridClip("AutoHole p2 minsize", form);

                // 强制缩小到极窄/极矮窗口，验证 SplitColumns 自动改为上下堆叠且依然零遮挡零裁切
                form.MinimumSize = new System.Drawing.Size(100, 100);
                form.Size = new System.Drawing.Size(Ui.S(760), Ui.S(500));
                W.Application.DoEvents();
                var split = FindControl<SplitColumns>(form);
                Assert(split != null && split.IsStacked(split.ClientSize.Width), "极窄窗口下 SplitColumns 自动改为上下堆叠，宽=" + (split == null ? 0 : split.ClientSize.Width));
                AssertNoOverlapOrGridClip("AutoHole p2 narrow-short", form);

                // 预览页：多组参考孔下自动增高且零遮挡
                form.GoPageForTest(3);
                W.Application.DoEvents();
                AssertNoOverlapOrGridClip("AutoHole p3 narrow-short", form);
                form.Close();
            }

            // 2. AutoHolePatternForm：排布页与孔规格页在最小尺寸与窄窗下零裁切零遮挡
            using (var form = new AutoHolePatternForm(null, (SolidEdgeAssembly.AssemblyDocument)null)) {
                form.ShowInTaskbar = false;
                form.StartPosition = W.FormStartPosition.Manual;
                form.Location = new System.Drawing.Point(-20000, -20000);
                form.Show();
                form.GoPageForTest(1);
                form.Size = form.MinimumSize;
                W.Application.DoEvents();
                AssertNoOverlapOrGridClip("Pattern p1 minsize", form);
                form.GoPageForTest(2);
                W.Application.DoEvents();
                AssertNoOverlapOrGridClip("Pattern p2 minsize", form);
                form.MinimumSize = new System.Drawing.Size(100, 100);
                form.Size = new System.Drawing.Size(Ui.S(760), Ui.S(500));
                form.GoPageForTest(1);
                W.Application.DoEvents();
                AssertNoOverlapOrGridClip("Pattern p1 narrow-short", form);
                form.Close();
            }

            // 3. HoleEditForm / AutoHoleCheckForm / HoleRulesForm / HoleCheckOptionsForm
            using (var form = new HoleEditForm(null, (SolidEdgeAssembly.AssemblyDocument)null)) {
                form.ShowInTaskbar = false; form.StartPosition = W.FormStartPosition.Manual; form.Location = new System.Drawing.Point(-20000, -20000);
                form.Show(); form.GoPageForTest(1); form.Size = form.MinimumSize; W.Application.DoEvents();
                AssertNoOverlapOrGridClip("HoleEdit p1 minsize", form);
                form.Close();
            }
            using (var form = new AutoHoleCheckForm(null, null)) {
                form.ShowInTaskbar = false; form.StartPosition = W.FormStartPosition.Manual; form.Location = new System.Drawing.Point(-20000, -20000);
                form.Show(); form.MinimumSize = new System.Drawing.Size(100, 100); form.Size = new System.Drawing.Size(Ui.S(760), Ui.S(440)); W.Application.DoEvents();
                AssertNoOverlapOrGridClip("HoleCheck short", form);
                form.Close();
            }
            using (var form = new HoleRulesForm(HoleRuleBook.Current)) {
                form.ShowInTaskbar = false; form.StartPosition = W.FormStartPosition.Manual; form.Location = new System.Drawing.Point(-20000, -20000);
                form.Show(); W.Application.DoEvents();
                AssertNoOverlapOrGridClip("HoleRules default", form);
                form.Size = form.MinimumSize; W.Application.DoEvents();
                AssertNoOverlapOrGridClip("HoleRules min", form);
                var dgv = FindControl<W.DataGridView>(form);
                Assert(dgv != null && dgv.Columns.Count > 0 && dgv.Columns[0].Width >= W.TextRenderer.MeasureText("全部规格", Ui.F9).Width + Ui.S(24),
                    "HoleRules 最小尺寸下「规格」列足够宽，不裁成「全部规...」：" + (dgv != null && dgv.Columns.Count > 0 ? dgv.Columns[0].Width.ToString() : "null"));
                form.Close();
            }
            using (var form = new HoleCheckOptionsForm(new HoleCheckOptions())) {
                form.ShowInTaskbar = false; form.StartPosition = W.FormStartPosition.Manual; form.Location = new System.Drawing.Point(-20000, -20000);
                form.Show(); W.Application.DoEvents();
                AssertNoOverlapOrGridClip("HoleCheckOptions default", form);
                form.Close();
            }

            // 4. VerticalStack 溢出时自动出现垂直滚动条（无水平滚动条），且滚动后重排必须保持 AutoScrollPosition 偏移，不跳回顶部也不发生重叠
            using (var host = new W.Form { ShowInTaskbar = false, StartPosition = W.FormStartPosition.Manual, Location = new System.Drawing.Point(-20000, -20000), ClientSize = new System.Drawing.Size(300, 160) }) {
                var vs = new VerticalStack { Dock = W.DockStyle.Fill, Padding = new W.Padding(0), Gap = 10, AutoScroll = true };
                var p1 = new W.Panel { Height = 100 }; var p2 = new W.Panel { Height = 100 }; var p3 = new W.Panel { Height = 100 };
                vs.Add(p1); vs.Add(p2); vs.Add(p3);
                host.Controls.Add(vs);
                host.Show(); W.Application.DoEvents();
                Assert(vs.VerticalScroll.Visible && !vs.HorizontalScroll.Visible,
                    "VerticalStack 内容超限时自动出现垂直滚动条且无水平滚动条：V=" + vs.VerticalScroll.Visible + " H=" + vs.HorizontalScroll.Visible);
                vs.AutoScrollPosition = new System.Drawing.Point(0, 60);
                vs.Relayout();
                W.Application.DoEvents();
                Assert(vs.AutoScrollPosition.Y <= -50 && p1.Top == vs.AutoScrollPosition.Y && p2.Top == p1.Bottom + 10 && p3.Top == p2.Bottom + 10,
                    "VerticalStack 滚动后重排保持滚动偏移且零重叠：p1=" + p1.Top + " p2=" + p2.Top + " p3=" + p3.Top + " scrollY=" + vs.AutoScrollPosition.Y);
                host.Close();
            }
        }

        static void AssertNoOverlapOrGridClip(string tag, W.Control root){
            var issues = new List<string>();
            InspectLayoutTree(root, "", issues);
            Assert(issues.Count == 0, tag + " 零遮挡零裁切" + (issues.Count > 0 ? "：" + string.Join(" | ", issues.Take(5).ToArray()) : ""));
        }
        static void InspectLayoutTree(W.Control parent, string path, List<string> issues){
            if (!parent.Visible) return;
            var vis = new List<W.Control>();
            foreach (W.Control c in parent.Controls) {
                if (!c.Visible || parent is W.UpDownBase) continue;
                vis.Add(c);
                string name = c.GetType().Name + (string.IsNullOrEmpty(c.Text) ? "" : "('" + (c.Text.Length > 14 ? c.Text.Substring(0, 14) : c.Text) + "')");
                // FieldGrid 内部行控件必须全部落在行宽与行高内（禁止水平/垂直裁切）
                if (parent.Parent is FieldGrid && c.Width > 0) {
                    if (c.Right > parent.ClientSize.Width + 2 || c.Bottom > parent.ClientSize.Height + 2 || c.Left < -1 || c.Top < -1)
                        issues.Add("FieldGrid裁切 " + path + "/" + name + " " + c.Bounds + " in " + parent.ClientSize);
                }
                InspectLayoutTree(c, path + "/" + name, issues);
            }
            for (int i = 0; i < vis.Count; i++) {
                for (int j = i + 1; j < vis.Count; j++) {
                    var a = vis[i]; var b = vis[j];
                    if (a is Toast || b is Toast || a is EmptyHint || b is EmptyHint) continue;
                    var inter = System.Drawing.Rectangle.Intersect(a.Bounds, b.Bounds);
                    if (inter.Width > 2 && inter.Height > 2)
                        issues.Add("重叠 " + path + ": " + a.GetType().Name + a.Bounds + " vs " + b.GetType().Name + b.Bounds);
                }
            }
        }

        static W.Label FindLabelContains(W.Control c, string text){
            foreach (W.Control k in c.Controls) {
                var l = k as W.Label;
                if (l != null && l.Text != null && l.Text.Contains(text)) return l;
                var deep = FindLabelContains(k, text);
                if (deep != null) return deep;
            }
            return null;
        }
        static FieldGrid.Row RowAny(W.Control root, string caption){
            foreach (var g in FindAll<FieldGrid>(root)) { var r = RowOf(g, caption); if (r != null) return r; }
            return null;
        }
        static List<T> FindAll<T>(W.Control c) where T : W.Control {
            var res = new List<T>();
            foreach (W.Control k in c.Controls) { var t = k as T; if (t != null) res.Add(t); res.AddRange(FindAll<T>(k)); }
            return res;
        }

        // 批量排孔窗口：同一套控件、按排布方式/孔型整行显隐、螺纹深度、天工标准孔提示
        static void PatternUiState(){
            using (var form = new AutoHolePatternForm(null, (SolidEdgeAssembly.AssemblyDocument)null)) {
                form.CreateControl();
                var all = new List<W.Control>();
                Collect(form, all);
                var segs = FindAll<Segmented>(form);
                var mode = segs.FirstOrDefault(s => s.Items.Contains("沿线等分"));
                var kind = segs.FirstOrDefault(s => s.Items.Contains("螺纹孔"));
                Assert(mode != null && mode.Items.Count == 3 && kind != null && kind.Items.Count == 4, "批量排孔：排布方式、孔型都是分段按钮");
                var countRow = RowAny(form, "孔数"); var pitchRow = RowAny(form, "间距"); var edgeRow = RowAny(form, "边距");
                var angleRow = RowAny(form, "起始角"); var threadRow = RowAny(form, "螺纹"); var slotRow = RowAny(form, "腰孔");
                Assert(countRow != null && pitchRow != null && edgeRow != null && angleRow != null && threadRow != null && slotRow != null, "批量排孔：各参数行都在");
                Assert(countRow.Shown && !pitchRow.Shown && edgeRow.Shown && !angleRow.Shown, "沿线等分：显示孔数、边距");
                mode.SelectedIndex = 1;
                Assert(!countRow.Shown && pitchRow.Shown && edgeRow.Shown && !angleRow.Shown, "沿线定距：显示间距、边距（不显示孔数）");
                mode.SelectedIndex = 2;
                Assert(countRow.Shown && !pitchRow.Shown && !edgeRow.Shown && angleRow.Shown && !slotRow.Shown, "圆周均布：显示孔数、起始角，不显示腰孔");
                mode.SelectedIndex = 0;
                Assert(slotRow.Shown, "沿线排布时可以排腰孔");
                var dia = all.OfType<W.NumericUpDown>().FirstOrDefault(n => n.Minimum == 0.1M && n.Maximum == 500M);
                Assert(dia != null && Math.Abs((double)dia.Value - 6.6) < 0.01, "默认 M6 通孔，孔径 = 过孔 6.6");
                Assert(FindLabelPrefix(form, "天工标准孔") != null, "默认孔是天工标准孔（常规螺钉间隙 M6）并写明");
                kind.SelectedIndex = 1;
                Assert(threadRow.Shown && dia.Value == 4.917M, "选螺纹孔：出现螺纹深度行，孔径 = 内小径 4.917（不被圆成 4.92）");
                Assert(FindLabelPrefix(form, "天工标准孔：标准螺纹 M6") != null, "批量排孔的 M6 螺纹孔是天工标准孔");
                var full = Radio(all, "全长"); var part = Radio(all, "指定深度");
                var tdepth = all.OfType<W.NumericUpDown>().FirstOrDefault(n => n.Minimum == 0.5M && n.Maximum == 2000M);
                Assert(full != null && full.Checked && part != null && tdepth != null && !tdepth.Enabled && tdepth.Value == 12M, "螺纹默认全长，指定深度默认 12");
                part.Checked = true;
                Assert(tdepth.Enabled, "选指定深度后可填");
                kind.SelectedIndex = 2;
                Assert(!threadRow.Shown && Math.Abs((double)dia.Value - 6.6) < 0.01, "圆柱沉孔：不显示螺纹行，孔径 6.6");
                dia.Value = 6.33M;
                Assert(FindLabelPrefix(form, "非标孔") != null, "改成表里没有的孔径：提示非标孔（天工里会显示 *）");
                Assert(FindButton(form, "开始打孔") != null && !FindButton(form, "开始打孔").Enabled, "还没选面时开始打孔不可用");
                var pThrough = Radio(all, "贯通"); var pBlind = Radio(all, "盲孔");
                var pDepth = all.OfType<W.NumericUpDown>().FirstOrDefault(n => n.Minimum == 0.5M && n.Maximum == 2000M && n != tdepth);
                if (pThrough != null && pBlind != null && pDepth != null) {
                    pBlind.Checked = true;
                    Assert(pDepth.Enabled, "批量排孔：盲孔下深度框可用");
                    kind.SelectedIndex = 3;
                    Assert(pThrough.Checked && !pBlind.Checked && !pDepth.Enabled, "批量排孔：盲孔切到锥形沉孔自动恢复贯通并禁用深度框");
                    kind.SelectedIndex = 0;
                    pBlind.Checked = true;
                    form.SlotForTest = true;
                    Assert(pThrough.Checked && !pBlind.Enabled && !pDepth.Enabled, "批量排孔：勾上腰孔自动禁用盲孔和深度框");
                    form.SlotForTest = false;
                }
            }
            using (var edit = new HoleEditForm(null, (SolidEdgeAssembly.AssemblyDocument)null)) {
                edit.SuppressDialogs = true;
                edit.CreateControl();
                edit.SetSpecForTest(HoleKind.Counterbore, "M8", 16);
                Assert(!edit.CurrentSpecForTest.Through, "改孔型：设置盲孔 M8 沉孔成功");
                edit.SetSpecForTest(HoleKind.Countersink, "M8", 16);
                Assert(edit.CurrentSpecForTest.Through, "改孔型：切到锥形沉孔强制恢复贯通");
            }
        }

        // 配孔检查窗口：筛选胶囊、孤孔默认不显示、详情列出每个孔
        static void CheckUiState(){
            using (var form = new AutoHoleCheckForm(null, null)) {
                form.CreateControl();
                var chips = FindAll<ToggleChip>(form);
                Assert(chips.Count == 4, "配孔检查：四个筛选胶囊");
                var unpaired = chips.FirstOrDefault(c => c.Text.StartsWith("孤孔"));
                var missingChip = chips.FirstOrDefault(c => c.Text.StartsWith("漏打孔"));
                Assert(unpaired != null && !unpaired.Checked && missingChip != null && missingChip.Checked, "孤孔默认不显示，漏打孔默认显示");
                Func<string, double, HoleRecord> rec = (p, d) => new HoleRecord { PartName = p, DiameterMm = d, Center = new V3(0.01, 0.02, 0.03), Axis = new V3(0, 0, 1) };
                var found = new List<HoleIssue>{
                    new HoleIssue { Kind = HoleIssueKind.MissingHole, Message = "A 上的 Φ6.6 孔轴线穿过了 B（疑似漏打孔）", Holes = new List<HoleRecord>{ rec("A", 6.6) } },
                    new HoleIssue { Kind = HoleIssueKind.Misaligned, Message = "同组孔最大偏心 0.5mm", Holes = new List<HoleRecord>{ rec("A", 6.6), rec("C", 4.917) } },
                    new HoleIssue { Kind = HoleIssueKind.Unpaired, Message = "孤孔 1", Holes = new List<HoleRecord>{ rec("D", 9) } },
                    new HoleIssue { Kind = HoleIssueKind.Unpaired, Message = "孤孔 2", Holes = new List<HoleRecord>{ rec("E", 9) } },
                };
                form.ShowIssuesForTest(found, 20, 8);
                Assert(form.ListedCount == 2, "默认只列漏打孔 + 孔偏了（孤孔隐藏），实得 " + form.ListedCount);
                Assert(unpaired.Text == "孤孔 2" && missingChip.Text == "漏打孔 1", "胶囊上写着各类数量：" + unpaired.Text + " / " + missingChip.Text);
                Assert(form.SummaryText.Contains("发现 2 处问题"), "结论只数显示的几类：" + form.SummaryText);
                unpaired.Checked = true;
                Assert(form.ListedCount == 4 && form.SummaryText.Contains("发现 4 处问题"), "点开孤孔胶囊：4 条，结论跟着变");
                missingChip.Checked = false;
                Assert(form.ListedCount == 3, "点掉漏打孔胶囊：剩 3 条");
                missingChip.Checked = true; unpaired.Checked = false;
                form.SelectForTest(1);
                Assert(form.DetailText.Contains("孔偏了") && form.DetailText.Contains("C") && form.DetailText.Contains("Φ4.92"), "详情列出涉及的每个孔：" + form.DetailText);
                form.ShowIssuesForTest(new List<HoleIssue>(), 5, 3);
                Assert(form.ListedCount == 0 && form.SummaryText.Contains("没有发现问题"), "没有问题时：列表空、结论写没有发现问题");
            }
        }

        static void Collect(W.Control c, List<W.Control> all){
            foreach (W.Control k in c.Controls) { all.Add(k); Collect(k, all); }
        }
        static W.CheckBox Chk(List<W.Control> all, string text){
            foreach (var c in all) { var b = c as W.CheckBox; if (b != null && b.Text == text) return b; }
            return null;
        }
        static W.RadioButton Radio(List<W.Control> all, string text){
            foreach (var c in all) { var b = c as W.RadioButton; if (b != null && b.Text == text) return b; }
            return null;
        }
        static FieldGrid.Row RowOf(FieldGrid grid, string caption){
            foreach (var r in grid.Rows) if (r.Caption.Text == caption) return r;
            return null;
        }
        static W.Label FindLabelPrefix(W.Control c, string prefix){
            foreach (W.Control k in c.Controls) {
                var l = k as W.Label;
                if (l != null && l.Text != null && l.Text.StartsWith(prefix)) return l;
                var deep = FindLabelPrefix(k, prefix);
                if (deep != null) return deep;
            }
            return null;
        }
        // 按"开头这几项"认下拉框：规格框是「自定义 + 9 个标准规格」，不能要求项数完全相等。
        static W.ComboBox Combo(List<W.Control> all, string[] items){
            foreach (var c in all) {
                var b = c as W.ComboBox;
                if (b == null || b.Items.Count < items.Length) continue;
                bool same = true;
                for (int i = 0; i < items.Length; i++) if ((string)b.Items[i] != items[i]) { same = false; break; }
                if (same) return b;
            }
            return null;
        }
        static int IndexOfItem(W.ComboBox c, string item){
            if (c == null) return -1;
            for (int i = 0; i < c.Items.Count; i++) if ((string)c.Items[i] == item) return i;
            return -1;
        }
        static W.NumericUpDown Num(List<W.Control> all, decimal min, decimal max, decimal value){
            foreach (var c in all) {
                var n = c as W.NumericUpDown;
                if (n != null && n.Minimum == min && n.Maximum == max && n.Value == value) return n;
            }
            return null;
        }
        static bool RowExists(W.Control root, string labelText){
            return FindLabel(root, labelText) != null;
        }
        static W.Label FindLabel(W.Control c, string text){
            foreach (W.Control k in c.Controls) {
                var l = k as W.Label;
                if (l != null && l.Text == text) return l;
                var deep = FindLabel(k, text);
                if (deep != null) return deep;
            }
            return null;
        }
        static T FindControl<T>(W.Control c) where T : W.Control {
            foreach (W.Control k in c.Controls) {
                var t = k as T;
                if (t != null) return t;
                var deep = FindControl<T>(k);
                if (deep != null) return deep;
            }
            return null;
        }
        static W.Button FindButtonPrefix(W.Control c, string prefix){
            foreach (W.Control k in c.Controls) {
                var b = k as W.Button;
                if (b != null && b.Text != null && b.Text.StartsWith(prefix)) return b;
                var deep = FindButtonPrefix(k, prefix);
                if (deep != null) return deep;
            }
            return null;
        }
        static W.Button FindButton(W.Control c, string text){
            foreach (W.Control k in c.Controls) {
                var b = k as W.Button;
                if (b != null && b.Text == text) return b;
                var deep = FindButton(k, text);
                if (deep != null) return deep;
            }
            return null;
        }

        // ---------- 原生：装配里跨零件照孔打孔 ----------
        const string CadHome = @"C:\Program Files\NDS\TianGong 2025";
        static string Template { get { return Path.Combine(CadHome, "Template", "ISO Metric", "iso metric part.par"); } }
        static object M = Type.Missing;

        // 按几何找标准 XY 基准面。不要按 RefPlanes.Item(n) 的序号猜——序号不是 XY/YZ/XZ 的顺序。
        static P.RefPlane FindXY(P.PartDocument part){
            foreach (P.RefPlane c in part.RefPlanes){
                Array n = new double[3], p = new double[3], u = new double[3];
                c.GetNormal(ref n); c.GetRootPoint(ref p); c.GetReferenceDirection(ref u);
                if (Math.Abs(D(n,2)-1)<1e-8 && Math.Abs(D(p,0))<1e-8 && Math.Abs(D(p,1))<1e-8 && Math.Abs(D(u,0)-1)<1e-8) return c;
            }
            return null;
        }

        static P.PartDocument BuildPlate(F.Application app, string name, double w, double h, double t, out P.Model model){
            var part = (P.PartDocument)app.Documents.Add("SolidEdge.PartDocument", Template);
            part.ModelingMode = P.ModelingModeConstants.seModelingModeOrdered;
            P.RefPlane plane = FindXY(part);
            if (plane == null) throw new InvalidOperationException("模板缺少标准 XY 基准面。");
            var profile = part.ProfileSets.Add().Profiles.Add(plane);
            var L = new S.Line2d[4];
            L[0]=profile.Lines2d.AddBy2Points(0,0,w,0); L[1]=profile.Lines2d.AddBy2Points(w,0,w,h);
            L[2]=profile.Lines2d.AddBy2Points(w,h,0,h); L[3]=profile.Lines2d.AddBy2Points(0,h,0,0);
            var rel = (S.Relations2d)profile.Relations2d;
            for (int i=0;i<4;i++){ rel.AddKeypoint(L[i],(int)SolidEdgeConstants.KeypointIndexConstants.igLineEnd,L[(i+1)%4],(int)SolidEdgeConstants.KeypointIndexConstants.igLineStart); if(i%2==0) rel.AddHorizontal(L[i]); else rel.AddVertical(L[i]); }
            rel.AddKeypointFix(L[0],(int)SolidEdgeConstants.KeypointIndexConstants.igLineStart);
            var dims = (S.Dimensions)profile.Dimensions; dims.Constraint=true; dims.AddLength(L[0]); dims.AddLength(L[1]);
            if (profile.End(P.ProfileValidationType.igProfileClosed) != 0) throw new InvalidOperationException("矩形轮廓未闭合。");
            Array arr = new object[]{profile};
            model = part.Models.AddFiniteExtrudedProtrusion(1, ref arr, P.FeaturePropertyConstants.igSymmetric, t);
            return part;
        }
        static double D(Array a,int i){ return Convert.ToDouble(a.GetValue(i)); }
        static double Vol(P.Model m){ return ((G.Body)m.Body).Volume; }

        // 找 Z=z 的水平面。必须同时按"法向沿 Z"筛选：
        //   - 平面的 root point 可以落在平面上的任意位置，只按 z 匹配会误中侧面
        //     （实测 x=0 的侧面 root point 的 z 正好是 +0.005，面积只有 1000mm²）
        //   - 拉伸件的下表面底层法向仍可能是 +Z（靠 IsParamReversed 表达朝向），
        //     所以法向只看绝对值，不看符号
        static G.Face PlanarFaceAtZ(P.Model m, double z){
            foreach (G.Face f in (G.Faces)((G.Body)m.Body).get_Faces(G.FeatureTopologyQueryTypeConstants.igQueryAll)){
                var pl = f.Geometry as G.Plane; if (pl == null) continue;
                Array p=new double[3], n=new double[3]; pl.GetPlaneData(ref p, ref n);
                if (Math.Abs(Math.Abs(D(n,2)) - 1) > 1e-6) continue;
                if (Math.Abs(D(p,2)-z) < 1e-6) return f;
            }
            return null;
        }
        static G.Edge CircularEdge(P.Model m){
            foreach (G.Edge e in (G.Edges)((G.Body)m.Body).get_Edges(G.FeatureTopologyQueryTypeConstants.igQueryAll))
                if (e.Geometry is G.Circle) return e;
            return null;
        }

        // 用底层 API 在 A 板上打一个 Φ8.5 的底孔（模拟"别人已经打好的孔"）
        static void TapHole(P.PartDocument part, P.Model model, double x, double y, double dia){
            var xy = FindXY(part);
            if (xy == null) throw new InvalidOperationException("找不到标准 XY 基准面，无法定位底孔。");
            var rp = part.RefPlanes.AddParallelByDistance(xy, 0.005, P.ReferenceElementConstants.igNormalSide, M, M, M, M);
            var prof = part.ProfileSets.Add().Profiles.Add(rp);
            double x2, y2; prof.Convert3DCoordinate(x, y, 0.005, out x2, out y2);
            prof.Holes2d.Add(x2, y2);
            if (prof.End(P.ProfileValidationType.igProfileClosed) != 0) throw new InvalidOperationException("孔轮廓未闭合。");
            var hd = part.HoleDataCollection.Add(P.FeaturePropertyConstants.igRegularHole, dia, M,M,M,M,M,M,M,M,M,M,M,M,M,M,M,M,M,M,M);
            P.Hole h = null;
            foreach (var side in new[]{P.FeaturePropertyConstants.igLeft, P.FeaturePropertyConstants.igRight}){
                h = model.Holes.AddThroughAll(prof, side, hd);
                if (h == null) continue;
                object dsc = null; var st = h.GetStatusEx(out dsc);
                if ((int)st == (int)P.FeatureStatusConstants.igFeatureOK) return;
                try { h.Delete(); } catch {}
            }
            throw new InvalidOperationException("底孔构造失败。");
        }

        public static void Native(F.Application app, string outputDir){
            checks = 0;
            bool createdInstance = false;
            if (app == null) {
                try { app = (F.Application)Marshal.GetActiveObject("SolidEdge.Application"); Console.WriteLine("AUTOHOLE attached to running CAD"); }
                catch { app = (F.Application)Activator.CreateInstance(Type.GetTypeFromProgID("SolidEdge.Application")); createdInstance = true; Console.WriteLine("AUTOHOLE started a new CAD instance"); }
                app.Visible = true; app.ScreenUpdating = true;
            }
            string dir = Path.GetFullPath(Path.Combine(outputDir, "autohole-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")));
            Directory.CreateDirectory(dir);
            A.AssemblyDocument asm = null; object original = null;
            try { original = app.ActiveDocument; } catch {}
            P.PartDocument a = null, b = null;
            try {
                asm = (A.AssemblyDocument)app.Documents.Add("SolidEdge.AssemblyDocument");
                asm.SaveAs(Path.Combine(dir, "HoleFixture.asm"));

                // A 板：带一个 Φ8.5 的 M10 螺纹底孔
                P.Model ma; a = BuildPlate(app, "A", 0.1, 0.1, 0.01, out ma);
                TapHole(a, ma, 0.05, 0.05, 0.0085);
                Assert(a.Models.Item(1).Holes.Count == 1, "A 板有一个底孔");
                double va0 = Vol(ma);
                a.SaveAs(Path.Combine(dir, "PlateA.par")); a.Close(false); a = null;

                // B 板：实心，20mm 厚（M10 沉孔深 11mm，10mm 板会被沉孔打穿，测不出两段）
                P.Model mb; b = BuildPlate(app, "B", 0.1, 0.1, 0.02, out mb);
                b.SaveAs(Path.Combine(dir, "PlateB.par")); b.Close(false); b = null;

                // 插入装配：A 在下，B 在上方 20mm
                asm.Activate();
                var occA = asm.Occurrences.AddByFilename(Path.Combine(dir, "PlateA.par"));
                Array mA = Transform.Identity.M; occA.PutMatrix(ref mA, true);
                var occB = asm.Occurrences.AddByFilename(Path.Combine(dir, "PlateB.par"));
                Array mB = Transform.Frame(new V3(0,0,0.02), new V3(1,0,0), new V3(0,1,0), new V3(0,0,1)).M;
                occB.PutMatrix(ref mB, true);
                Assert(asm.Occurrences.Count == 2, "装配内两个实例");

                // 取 A 的孔圆边做参考孔，取 B 的下表面做打孔面
                var docA = (P.PartDocument)occA.OccurrenceDocument;
                var docB = (P.PartDocument)occB.OccurrenceDocument;
                var edgeA = CircularEdge((P.Model)docA.Models.Item(1));
                Assert(edgeA != null, "读到 A 板的圆孔边线");
                var faceB = PlanarFaceAtZ((P.Model)docB.Models.Item(1), -0.010);   // 20mm 板的下表面
                Assert(faceB != null, "读到 B 板的下表面");

                var refA = asm.CreateReference(occA, edgeA);
                var refB = asm.CreateReference(occB, faceB);

                // 诊断：直接看底层圆几何返回了什么
                var circ = (G.Circle)edgeA.Geometry;
                Array cc = new double[3], ax = new double[3]; double rr = 0;
                circ.GetCircleData(ref cc, ref ax, out rr);
                Console.WriteLine("RAW circle centerLen=" + cc.Length + " [" + D(cc,0).ToString("0.#####") + "," + D(cc,1).ToString("0.#####") + "," + D(cc,2).ToString("0.#####") + "] axisLen=" + ax.Length + " [" + D(ax,0).ToString("0.#####") + "," + D(ax,1).ToString("0.#####") + "," + D(ax,2).ToString("0.#####") + "] r=" + rr.ToString("0.#####"));
                Array ax2 = new double[3]; circ.GetAxisVector(ref ax2);
                Console.WriteLine("RAW GetAxisVector [" + D(ax2,0).ToString("0.#####") + "," + D(ax2,1).ToString("0.#####") + "," + D(ax2,2).ToString("0.#####") + "]");

                var hole = AutoHoleReader.ReadReference(refA);
                Console.WriteLine("READ hole center=" + hole.Center + " axis=" + hole.Axis + " dia=" + hole.DiameterMm.ToString("0.###"));
                Assert(Math.Abs(hole.DiameterMm - 8.5) < 0.02, "参考孔直径读为 8.5mm，实读 " + hole.DiameterMm.ToString("0.###"));
                Assert(Math.Abs(Math.Abs(hole.Axis.Z) - 1) < 1e-6, "参考孔轴向为 Z，实读 " + hole.Axis);

                var target = AutoHoleReader.ReadTarget(refB);
                Assert(target.Part != null, "从面片反查到所属零件文档");
                Assert(target.PartName.Length > 0, "零件名非空：" + target.PartName);
                Assert(Math.Abs(Math.Abs(target.Plane.Normal.Z) - 1) < 1e-6, "打孔面法向为 Z");

                var match = HoleMatcher.Match(hole.DiameterMm);
                Assert(match.Row.Size == "M10" && match.Target.Kind == HoleKind.Counterbore, "Φ8.5 自动判为 M10 沉孔");

                var centre = AutoHoleReader.Intersect(hole, target);
                Assert(Math.Abs(centre.X - 0.05) < 1e-6 && Math.Abs(centre.Y - 0.05) < 1e-6, "孔心与参考孔同轴 " + centre);
                Assert(Math.Abs(centre.Z - 0.010) < 1e-6, "孔心落在 B 板下表面 z=10mm，实读 " + centre.Z.ToString("0.#####"));

                double vb0 = Vol((P.Model)docB.Models.Item(1));
                var res = AutoHoleWriter.Drill(target, match.Target, new V3[]{ centre });
                Assert(res.Created == 1, "在 B 板上打出 1 个孔（失败 " + res.Failures.Count + " 个：" + string.Join("；", res.Failures.ToArray()) + "）");
                Assert(res.Failures.Count == 0, "无失败项");

                double vb1 = Vol((P.Model)docB.Models.Item(1));
                double removed = vb0 - vb1;
                // 两段：沉孔Φ18 深11mm + 通孔Φ11 走完剩余 9mm
                double expect = Math.PI*0.009*0.009*0.011 + Math.PI*0.0055*0.0055*0.009;
                Assert(Math.Abs(removed - expect) / expect < 0.03,
                    "B 板切除体积符合「沉孔Φ18深11 + 通孔Φ11」两段（实 " + (removed*1e9).ToString("0.#") + " mm³ / 期 " + (expect*1e9).ToString("0.#") + " mm³）");
                Assert(((P.Model)docB.Models.Item(1)).Holes.Count == 1, "B 板新增 1 个孔特征");

                // A 板必须原封不动
                var docA2 = (P.PartDocument)occA.OccurrenceDocument;
                Assert(Math.Abs(Vol((P.Model)docA2.Models.Item(1)) - va0) < 1e-12, "A 板（参照件）未被改动");

                asm.Save();
                try { ((dynamic)app.ActiveWindow).View.Fit(); ((dynamic)app.ActiveWindow).View.SaveAsImage(Path.Combine(dir, "autohole.png"), 1200, 900); } catch {}
                Console.WriteLine("AUTO-HOLE NATIVE ASSERTIONS " + checks);
                Console.WriteLine("AUTO-HOLE ARTIFACTS " + dir);
            } finally {
                if (a != null) try { a.Close(false); } catch {}
                if (b != null) try { b.Close(false); } catch {}
                if (asm != null) try { asm.Close(false); } catch {}
                try { ((dynamic)original).Activate(); } catch {}
                if (createdInstance) { try { app.Quit(); } catch {} }
            }
        }

        // ---------- 原生：螺纹孔不能带锥面（2026-09-25 用户反馈的回归测试） ----------
        // 用户报的现象：打螺纹孔，出来的孔口有一个锥面，而且没设过任何锥度。
        // 根因：AddEx(igTappedHole,…) 会被 CAD 换成 igCounterdrillHole 并把保存下来的
        //       沉头尺寸（Φ13.71 / 90° / 深 50.8mm）灌进去。修法见 AutoHoleWriter.BuildHoleData。
        // 这个用例把"贯通螺纹孔 = 纯圆柱、0 个锥面"钉死成回归断言。
        public static void TappedNative(F.Application app, string outputDir){
            checks = 0;
            bool createdInstance = false;
            if (app == null) {
                try { app = (F.Application)Marshal.GetActiveObject("SolidEdge.Application"); Console.WriteLine("AUTOHOLE attached to running CAD"); }
                catch { app = (F.Application)Activator.CreateInstance(Type.GetTypeFromProgID("SolidEdge.Application")); createdInstance = true; Console.WriteLine("AUTOHOLE started a new CAD instance"); }
                app.Visible = true; app.ScreenUpdating = true;
            }
            string dir = Path.GetFullPath(Path.Combine(outputDir, "autohole-tapped-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")));
            Directory.CreateDirectory(dir);
            A.AssemblyDocument asm = null; object original = null;
            try { original = app.ActiveDocument; } catch {}
            P.PartDocument a = null, b = null;
            try {
                asm = (A.AssemblyDocument)app.Documents.Add("SolidEdge.AssemblyDocument");
                asm.SaveAs(Path.Combine(dir, "TappedFixture.asm"));

                // A 板：一个 Φ6.6 的 M6 过孔（= 参考孔）
                P.Model ma; a = BuildPlate(app, "TA", 0.1, 0.1, 0.01, out ma);
                TapHole(a, ma, 0.05, 0.05, 0.0066);
                a.SaveAs(Path.Combine(dir, "TappedA.par")); a.Close(false); a = null;

                // B 板：20mm 实心
                P.Model mb; b = BuildPlate(app, "TB", 0.1, 0.1, 0.02, out mb);
                b.SaveAs(Path.Combine(dir, "TappedB.par")); b.Close(false); b = null;

                asm.Activate();
                var occA = asm.Occurrences.AddByFilename(Path.Combine(dir, "TappedA.par"));
                Array mA = Transform.Identity.M; occA.PutMatrix(ref mA, true);
                var occB = asm.Occurrences.AddByFilename(Path.Combine(dir, "TappedB.par"));
                Array mB = Transform.Frame(new V3(0,0,0.02), new V3(1,0,0), new V3(0,1,0), new V3(0,0,1)).M;
                occB.PutMatrix(ref mB, true);

                var docA = (P.PartDocument)occA.OccurrenceDocument;
                var docB = (P.PartDocument)occB.OccurrenceDocument;
                var mdlB = (P.Model)docB.Models.Item(1);
                var edgeA = CircularEdge((P.Model)docA.Models.Item(1));
                Assert(edgeA != null, "读到 A 板的圆孔边线");
                var hole = AutoHoleReader.ReadReference(asm.CreateReference(occA, edgeA));
                Assert(Math.Abs(hole.DiameterMm - 6.6) < 0.05, "参考孔 Φ6.6，实读 " + hole.DiameterMm.ToString("0.###"));

                var match = HoleMatcher.Match(hole.DiameterMm);
                Assert(match.Row.Size == "M6" && !match.ReferenceIsTapped, "Φ6.6 判为 M6 过孔");
                Assert(match.Target.Kind == HoleKind.Tapped, "过孔 -> 目标件配螺纹孔");
                Assert(Math.Abs(match.Target.HoleDiameter - 4.917) < 1e-9, "M6 螺纹孔按内小径 Φ4.917 建模");
                Assert(match.Target.Bottom == HoleBottom.Flat && !match.Target.Chamfer, "自动规格默认平底、不倒角");

                var faceB = PlanarFaceAtZ(mdlB, -0.010);
                var target = AutoHoleReader.ReadTarget(asm.CreateReference(occB, faceB));
                var centre = AutoHoleReader.Intersect(hole, target);

                // ① 贯通螺纹孔：必须是纯圆柱，锥面数 = 0
                double v0 = Vol(mdlB);
                var res = AutoHoleWriter.Drill(target, match.Target, new V3[]{ centre });
                Assert(res.Created == 1, "贯通螺纹孔打出 1 个（失败 " + res.Failures.Count + "：" + string.Join("；", res.Failures.ToArray()) + "）");
                Assert(res.Audit.Length == 0, "自检没发现孔型被改写：" + res.Audit);
                double removed = v0 - Vol(mdlB);
                double expect = Math.PI * 0.0024585 * 0.0024585 * 0.02;
                Assert(Math.Abs(removed - expect) / expect < 0.01,
                    "贯通螺纹孔切除体积 = Φ4.917 圆柱（实 " + (removed*1e9).ToString("0.#") + " / 期 " + (expect*1e9).ToString("0.#") + " mm³）");
                Assert(Cones(mdlB) == 0, "贯通螺纹孔实体上没有锥面 —— 就是用户报的那个 bug");
                Assert(res.Method.Contains("螺纹孔") && res.Method.Contains("M6"), "结果里写明是 M6 螺纹孔：" + res.Method);

                var hd = (P.HoleData)mdlB.Holes.Item(1).HoleData;
                Assert(hd.HoleType == P.FeaturePropertyConstants.igRegularHole, "孔型是普通孔（螺纹走装饰螺纹），实为 " + hd.HoleType);
                Assert(hd.ThreadDescription != null && hd.ThreadDescription.Contains("M6"), "回读到螺纹规格 M6，实读 " + hd.ThreadDescription);

                // ② 盲孔 + 平底：锥面数仍然 0
                var faceB2 = PlanarFaceAtZ(mdlB, -0.010);
                var t2 = AutoHoleReader.ReadTarget(asm.CreateReference(occB, faceB2));
                var spec2 = match.Target.Clone(); spec2.Depth = 10; spec2.Bottom = HoleBottom.Flat;
                double v1 = Vol(mdlB);
                var res2 = AutoHoleWriter.Drill(t2, spec2, new V3[]{ new V3(0.03, 0.05, centre.Z) });
                Assert(res2.Created == 1, "平底盲孔打出 1 个（失败 " + string.Join("；", res2.Failures.ToArray()) + "）");
                double rem2 = v1 - Vol(mdlB);
                double exp2 = Math.PI * 0.0024585 * 0.0024585 * 0.01;
                Assert(Math.Abs(rem2 - exp2) / exp2 < 0.03, "平底盲孔深 10mm 体积吻合（实 " + (rem2*1e9).ToString("0.#") + " / 期 " + (exp2*1e9).ToString("0.#") + " mm³）");
                Assert(Cones(mdlB) == 0, "平底盲孔没有锥面");

                // ②b 用同一个 TargetFace 接着打第二批 —— 此时面对象已经失效。
                //     修复前这里会 E_FAIL（"无法在所选面上建立打孔基准面"），
                //     因为共面判断依赖失效的面片；现在改用装配坐标的纯平面数据来找已有基准面。
                var res2b = AutoHoleWriter.Drill(t2, spec2, new V3[]{ new V3(0.06, 0.07, centre.Z) });
                Assert(res2b.Created == 1, "同一个面接着打第二批孔（面对象已失效）也成功（失败：" + string.Join("；", res2b.Failures.ToArray()) + "）");

                // ③ 盲孔 + V 型底：应当有且只有 1 个锥面（钻尖），这是"要的时候必须有"
                var faceB3 = PlanarFaceAtZ(mdlB, -0.010);
                var t3 = AutoHoleReader.ReadTarget(asm.CreateReference(occB, faceB3));
                var spec3 = match.Target.Clone(); spec3.Depth = 10; spec3.Bottom = HoleBottom.VBottom;
                double v2 = Vol(mdlB);
                var res3 = AutoHoleWriter.Drill(t3, spec3, new V3[]{ new V3(0.07, 0.05, centre.Z) });
                Assert(res3.Created == 1, "V 底盲孔打出 1 个（失败 " + string.Join("；", res3.Failures.ToArray()) + "）");
                Assert(Cones(mdlB) == 1, "V 型盲孔有且只有 1 个锥面（钻尖），实得 " + Cones(mdlB));
                double rem3 = v2 - Vol(mdlB);
                double coneH = 0.0024585 / Math.Tan(59.0 * Math.PI / 180.0);
                double exp3 = Math.PI * 0.0024585 * 0.0024585 * (0.010 - coneH) + Math.PI * 0.0024585 * 0.0024585 * coneH / 3.0;
                Assert(Math.Abs(rem3 - exp3) / exp3 < 0.03, "V 底盲孔体积 = 圆柱段 + 钻尖（实 " + (rem3*1e9).ToString("0.#") + " / 期 " + (exp3*1e9).ToString("0.#") + " mm³）");

                // ③b 缓存失效回归（用户实机报的 RPC_E_DISCONNECTED）
                //     对同一张面打过孔以后，插件会把它建的基准面缓存起来（为了支持"同一张面打第二批"）。
                //     但零件被重新加载后，缓存里那份基准面就成了死对象；拿它建轮廓会报
                //     0x80010108 RPC_E_DISCONNECTED，而且重试同一个死对象永远失败。
                //     修法：缓存命中时先验证对象还活着。这里通过"关掉文档再重新打开"来制造死对象。
                {
                    asm.Save();
                    var faceR = PlanarFaceAtZ(mdlB, -0.010);
                    var tR = AutoHoleReader.ReadTarget(asm.CreateReference(occB, faceR));
                    var specR = match.Target.Clone();
                    var r0 = AutoHoleWriter.Drill(tR, specR, new V3[]{ new V3(0.03, 0.03, centre.Z) });
                    Assert(r0.Created == 1, "先打一批，让插件把基准面缓存起来（失败 " + string.Join("；", r0.Failures.ToArray()) + "）");

                    string asmPath = asm.FullName;
                    asm.Close(false);
                    for (int i = 0; i < 12; i++) { try { app.DoIdle(); } catch { } System.Threading.Thread.Sleep(150); }
                    asm = (A.AssemblyDocument)app.Documents.Open(asmPath);
                    asm.Activate();
                    occB = null;
                    foreach (A.Occurrence oc in asm.Occurrences) { try { if (oc.Name.StartsWith("TappedB")) occB = oc; } catch { } }
                    Assert(occB != null, "重新打开装配后找到 B 板实例");
                    var docB2 = (P.PartDocument)occB.OccurrenceDocument;
                    var mdlB2 = (P.Model)docB2.Models.Item(1);
                    var faceR2 = PlanarFaceAtZ(mdlB2, -0.010);
                    var tR2 = AutoHoleReader.ReadTarget(asm.CreateReference(occB, faceR2));
                    var r1 = AutoHoleWriter.Drill(tR2, specR, new V3[]{ new V3(0.05, 0.03, centre.Z) });
                    Assert(r1.Created == 1, "零件重新加载（缓存的基准面已成死对象）后仍能打孔（失败 " + string.Join("；", r1.Failures.ToArray()) + "）");
                    Assert(CountFailures(r1, "断开") == 0, "失败信息里不应再出现【对象已断开】");
                    mdlB = mdlB2; docB = docB2;
                }

                // ④ 孔口倒角：锥面变成 2 个（钻尖 + 倒角），这是显式要求才有的
                var faceB4 = PlanarFaceAtZ(mdlB, -0.010);
                var t4 = AutoHoleReader.ReadTarget(asm.CreateReference(occB, faceB4));
                var spec4 = match.Target.Clone(); spec4.Chamfer = true; spec4.ChamferSetback = 0.5; spec4.ChamferAngle = 45;
                var res4 = AutoHoleWriter.Drill(t4, spec4, new V3[]{ new V3(0.05, 0.07, centre.Z) });
                Assert(res4.Created == 1, "带孔口倒角的贯通螺纹孔打出 1 个（失败 " + string.Join("；", res4.Failures.ToArray()) + "）");
                double rem4 = Vol(mdlB);
                Assert(Cones(mdlB) == 2, "勾了孔口倒角才会多出 1 个锥面，实得 " + Cones(mdlB));

                asm.Save();
                Console.WriteLine("AUTO-HOLE TAPPED ASSERTIONS " + checks);
                Console.WriteLine("AUTO-HOLE ARTIFACTS " + dir);
            } finally {
                if (a != null) try { a.Close(false); } catch {}
                if (b != null) try { b.Close(false); } catch {}
                if (asm != null) try { asm.Close(false); } catch {}
                try { ((dynamic)original).Activate(); } catch {}
                if (createdInstance) { try { app.Quit(); } catch {} }
            }
        }

        static int CountFailures(DrillResult r, string keyword){
            int n = 0;
            foreach (var f in r.Failures) if (f != null && f.Contains(keyword)) n++;
            return n;
        }

        // 实体上的锥面个数。板件本身只有平面和圆柱，锥面全部来自孔特征。
        static int Cones(P.Model model){
            int n = 0;
            var body = (G.Body)model.Body;
            foreach (G.Face f in (G.Faces)body.get_Faces(G.FeatureTopologyQueryTypeConstants.igQueryAll)) {
                object geo = null;
                try { geo = f.Geometry; } catch { }
                if (geo is G.Cone) n++;
            }
            return n;
        }

        // ---------- 原生：本轮修复的回归（圆面 ContainsPoint / 沉孔+锥沉自检 / 配孔收集） ----------
        // 三件事必须真机验证，纯逻辑测不出来：
        // ① ContainsPoint 对"整圆边界的面"不再误判为面外（原来只采样直线端点，整圆的
        //    GetEndPoints 退化成一个点，包围盒比实际面小一圈）；
        // ② 全参数显式的沉孔/锥形沉孔配方真能建出正确几何（对角线级的回归：CAD 一旦
        //    把保存的旧参数灌进去，下面的直径/角度断言就会炸）；
        // ③ 通了孔的零件被 CollectAssemblyHoles 采出来是两条不同直径的圆边，
        //    HoleCheck.Run 不报配错孔。
        public static void FixesNative(F.Application app, string outputDir){
            checks = 0;
            bool createdInstance = false;
            if (app == null) {
                try { app = (F.Application)Marshal.GetActiveObject("SolidEdge.Application"); Console.WriteLine("AUTOHOLE attached to running CAD"); }
                catch { app = (F.Application)Activator.CreateInstance(Type.GetTypeFromProgID("SolidEdge.Application")); createdInstance = true; Console.WriteLine("AUTOHOLE started a new CAD instance"); }
                app.Visible = true; app.ScreenUpdating = true;
            }
            string dir = Path.GetFullPath(Path.Combine(outputDir, "autohole-fixes-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")));
            Directory.CreateDirectory(dir);
            A.AssemblyDocument asm = null; object original = null;
            try { original = app.ActiveDocument; } catch { }
            P.PartDocument a = null, b = null;
            try {
                asm = (A.AssemblyDocument)app.Documents.Add("SolidEdge.AssemblyDocument");
                asm.SaveAs(Path.Combine(dir, "FixesFixture.asm"));

                // A 板：一个 Φ6.6 的通孔（= 参考孔，也是"圆边界"的测试对象）
                P.Model ma; a = BuildPlate(app, "FA", 0.1, 0.1, 0.01, out ma);
                TapHole(a, ma, 0.05, 0.05, 0.0066);
                a.SaveAs(Path.Combine(dir, "FixesA.par")); a.Close(false); a = null;

                // B 板：20mm，沉孔打不穿才有两段
                P.Model mb; b = BuildPlate(app, "FB", 0.1, 0.1, 0.02, out mb);
                b.SaveAs(Path.Combine(dir, "FixesB.par")); b.Close(false); b = null;

                asm.Activate();
                var occA = asm.Occurrences.AddByFilename(Path.Combine(dir, "FixesA.par"));
                Array mA = Transform.Identity.M; occA.PutMatrix(ref mA, true);
                var occB = asm.Occurrences.AddByFilename(Path.Combine(dir, "FixesB.par"));
                Array mB = Transform.Frame(new V3(0,0,0.02), new V3(1,0,0), new V3(0,1,0), new V3(0,0,1)).M;
                occB.PutMatrix(ref mB, true);

                var docA = (P.PartDocument)occA.OccurrenceDocument;
                var docB = (P.PartDocument)occB.OccurrenceDocument;
                var mdlA = (P.Model)docA.Models.Item(1);
                var mdlB = (P.Model)docB.Models.Item(1);
                var edgeA = CircularEdge(mdlA);
                Assert(edgeA != null, "读到 A 板的圆孔边线");
                var hole = AutoHoleReader.ReadReference(asm.CreateReference(occA, edgeA));
                Assert(Math.Abs(hole.DiameterMm - 6.6) < 0.05, "参考孔 Φ6.6，实读 " + hole.DiameterMm.ToString("0.###"));

                // ① 圆面（整圆边界）的 ContainsPoint：包围盒必须包住整圆
                var faceTopA = PlanarFaceAtZ(mdlA, 0.005);
                Assert(faceTopA != null, "读到 A 板顶面");
                var targetA = AutoHoleReader.ReadTarget(asm.CreateReference(occA, faceTopA));
                Assert(FaceFrameReader.ContainsPoint(targetA, new V3(0.095, 0.05, 0.005)),
                       "圆面上的孔心（靠近圆周、在包围盒圆弧鼓出的一侧）判定为在面内 —— 原来会误判成面外被静默跳过");
                Assert(FaceFrameReader.ContainsPoint(targetA, new V3(0.05, 0.05, 0.005)), "圆心在面内");
                Assert(!FaceFrameReader.ContainsPoint(targetA, new V3(0.20, 0.05, 0.005)), "面外的点仍然判为不在面内");
                // 缓存：同一个 TargetFace 第二次调用必须给同样的答案（缓存键没写错）
                Assert(FaceFrameReader.ContainsPoint(targetA, new V3(0.095, 0.05, 0.005)), "第二次调用（走缓存）结果一致");
                Assert(!FaceFrameReader.ContainsPoint(targetA, new V3(-0.05, 0.05, 0.005)), "左侧面外的点判为不在面内");

                // ②-a 圆柱沉孔：全参数显式配方 + 回读自检
                var faceB = PlanarFaceAtZ(mdlB, -0.010);
                var targetB = AutoHoleReader.ReadTarget(asm.CreateReference(occB, faceB));
                var cb = new HoleSpec { Kind = HoleKind.Counterbore, ThreadSize = "M6",
                                        HoleDiameter = 5.5, CounterboreDiameter = 11.0, CounterboreDepth = 6.5, Depth = 0 };
                double v0 = Vol(mdlB);
                var rc = AutoHoleWriter.Drill(targetB, cb, new V3[]{ new V3(0.03, 0.05, -0.010) });
                Assert(rc.Created == 1, "圆柱沉孔打出 1 个（失败 " + string.Join("；", rc.Failures.ToArray()) + "）");
                Assert(rc.Audit.Length == 0, "沉孔自检通过（孔型/沉孔直径/沉孔深度都对得上）：" + rc.Audit);
                // 沉孔Φ11 深6.5（Φ5.5 走完剩余 13.5mm）
                double expectCb = Math.PI*0.0055*0.0055*0.0065 + Math.PI*0.00275*0.00275*0.0135;
                double gotCb = v0 - Vol(mdlB);
                Assert(Math.Abs(gotCb - expectCb) / expectCb < 0.03,
                    "沉孔切除体积符合「沉孔Φ11深6.5 + 通孔Φ5.5」（实 " + (gotCb*1e9).ToString("0.#") + " / 期 " + (expectCb*1e9).ToString("0.#") + " mm³）");
                var hdCb = (P.HoleData)((P.Hole)mdlB.Holes.Item(1)).HoleData;
                Assert(Math.Abs(hdCb.CounterboreDiameter*1000 - 11.0) < 0.05, "回读沉孔直径 11，实读 " + (hdCb.CounterboreDiameter*1000).ToString("0.###"));
                Assert(Math.Abs(hdCb.CounterboreDepth*1000 - 6.5) < 0.05, "回读沉孔深度 6.5，实读 " + (hdCb.CounterboreDepth*1000).ToString("0.###"));

                // ②-b 锥形沉孔：锥孔直径/角度必须回读到我们给的值
                var faceB2 = PlanarFaceAtZ(mdlB, -0.010);
                var targetB2 = AutoHoleReader.ReadTarget(asm.CreateReference(occB, faceB2));
                var cs = new HoleSpec { Kind = HoleKind.Countersink, ThreadSize = "M6",
                                        HoleDiameter = 5.0, CountersinkDiameter = 11.0, CountersinkAngle = 90, Depth = 0 };
                double v1 = Vol(mdlB);
                var rcs = AutoHoleWriter.Drill(targetB2, cs, new V3[]{ new V3(0.07, 0.05, -0.010) });
                Assert(rcs.Created == 1, "锥形沉孔打出 1 个（失败 " + string.Join("；", rcs.Failures.ToArray()) + "）");
                Assert(rcs.Audit.Length == 0, "锥形沉孔自检通过（锥孔直径/锥角都对得上）：" + rcs.Audit);
                // 锥座是从 Φ11 收口到 Φ5 的**圆台**（水平切法）：
                //   圆台高 h = (0.0055-0.0025)/tan(45°) = 0.003
                //   体积 = Φ5 通孔走完剩下的深度 + 圆台
                //   即 π·r²·(t-h) + π·h/3·(R² + R·r + r²)
                double csH = (0.0055 - 0.0025) / Math.Tan(45.0 * Math.PI / 180.0);
                double expectCs = Math.PI*0.0025*0.0025*(0.02 - csH)
                                + Math.PI*csH/3.0*(0.0055*0.0055 + 0.0055*0.0025 + 0.0025*0.0025);
                double gotCs = v1 - Vol(mdlB);
                Assert(Math.Abs(gotCs - expectCs) / expectCs < 0.03,
                    "锥沉切除体积符合「Φ5 通孔 + Φ11/90° 锥座」（实 " + (gotCs*1e9).ToString("0.#") + " / 期 " + (expectCs*1e9).ToString("0.#") + " mm³）");
                var hdCs = (P.HoleData)((P.Hole)mdlB.Holes.Item(2)).HoleData;
                Assert(Math.Abs(hdCs.CountersinkDiameter*1000 - 11.0) < 0.05, "回读锥孔直径 11，实读 " + (hdCs.CountersinkDiameter*1000).ToString("0.###"));
                Assert(Math.Abs(hdCs.CountersinkAngle - 90) < 0.5, "回读锥角 90°，实读 " + hdCs.CountersinkAngle.ToString("0.###"));
                Assert(hdCs.HoleType == P.FeaturePropertyConstants.igCountersinkHole, "孔型是锥形沉孔，实为 " + hdCs.HoleType);

                // ③ 采集 + 配孔检查：Φ18/Φ11 同轴 + 对方 Φ8.5，不能报配错孔
                asm.Save();
                var warnings = new List<string>();
                var collected = AutoHoleWriter.CollectAssemblyHoles(asm, out warnings);
                // B 板上的沉孔/锥沉都在 (30,50)/(70,50) 那条线上，A 板的孔在 (50,50)，
                // 所以"同一轴线上被采到 ≥2 条不同直径的圆边"说的是 B 的沉孔（Φ11 过孔 + Φ18 沉孔外径
                // 这类"同轴双直径"）—— 正是配孔检查假阳性的来源。
                Console.WriteLine("INFO 采集到 " + collected.Count + " 条圆边记录：");
                foreach (var h in collected)
                    Console.WriteLine("INFO   " + h.PartName + " Φ" + h.DiameterMm.ToString("0.###")
                        + " @(" + (h.Center.X*1000).ToString("0.#") + "," + (h.Center.Y*1000).ToString("0.#") + "," + (h.Center.Z*1000).ToString("0.#") + ")"
                        + " axis=(" + h.Axis.X.ToString("0.##") + "," + h.Axis.Y.ToString("0.##") + "," + h.Axis.Z.ToString("0.##") + ")");
                var allGroups = HoleCheck.GroupByAxis(collected);
                Console.WriteLine("INFO 分成 " + allGroups.Count + " 组：");
                foreach (var grp in allGroups) {
                    var sb = new List<string>();
                    foreach (var h in grp) sb.Add(h.PartName + " Φ" + h.DiameterMm.ToString("0.###") + "@x" + (h.Center.X*1000).ToString("0.#"));
                    Console.WriteLine("INFO   组[" + string.Join(" | ", sb.ToArray()) + "]");
                }
                var bMulti = 0;
                foreach (var grp in allGroups) {
                    int nb = 0; var dias = new List<double>();
                    foreach (var h in grp) if (h.PartName.StartsWith("FixesB") || h.PartName.StartsWith("FB")) { nb++; dias.Add(Math.Round(h.DiameterMm, 1)); }
                    if (nb >= 2 && dias.Distinct().Count() >= 2) bMulti++;
                }
                // B 板那条沉孔轴线上应当采到 Φ11（沉孔）与 Φ5.5（过孔）两条边 —— 而且必须**同组**。
                Assert(bMulti >= 1, "沉孔零件的同一条轴线上采到两条不同直径的圆边并归成一组（实得 " + bMulti
                       + " 组 / 共 " + collected.Count + " 条记录）");
                var conflicts = HoleCheck.Run(collected, null, false, null);
                int wrongSpec = 0;
                foreach (var it in conflicts) if (it.Kind == HoleIssueKind.WrongSpec) wrongSpec++;
                Assert(wrongSpec == 0, "沉孔 + 配做孔不报「配错孔」，实得 " + wrongSpec
                       + (wrongSpec > 0 ? "：" + conflicts[0].Message : ""));

                Console.WriteLine("AUTO-HOLE FIXES ASSERTIONS " + checks);
                Console.WriteLine("AUTO-HOLE ARTIFACTS " + dir);
            } finally {
                if (a != null) try { a.Close(false); } catch { }
                if (b != null) try { b.Close(false); } catch { }
                if (asm != null) try { asm.Close(false); } catch { }
                try { ((dynamic)original).Activate(); } catch { }
                if (createdInstance) { try { app.Quit(); } catch { } }
            }
        }

        // ---------- 原生：把三个窗口真实渲染出来截图（界面验收用） ----------
        // 窗口移到屏幕外再 Show()，用户看不到；PrintWindow 照样能抓到真实渲染结果。
        public static void ShotsNative(F.Application app, string outputDir){
            checks = 0;
            bool createdInstance = false;
            if (app == null) {
                try { app = (F.Application)Marshal.GetActiveObject("SolidEdge.Application"); Console.WriteLine("AUTOHOLE attached to running CAD"); }
                catch { app = (F.Application)Activator.CreateInstance(Type.GetTypeFromProgID("SolidEdge.Application")); createdInstance = true; Console.WriteLine("AUTOHOLE started a new CAD instance"); }
                app.Visible = true; app.ScreenUpdating = true;
            }
            string dir = Path.GetFullPath(Path.Combine(outputDir, "autohole-shots-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")));
            Directory.CreateDirectory(dir);
            A.AssemblyDocument asm = null; object original = null;
            try { original = app.ActiveDocument; } catch {}
            try {
                asm = (A.AssemblyDocument)app.Documents.Add("SolidEdge.AssemblyDocument");
                asm.Activate();
                // 让窗口里有内容可看：造一个假的"已选面 + 已选孔"状态不好造，
                // 所以这里只截"刚打开"的状态，重点看排版、配色和可用性。
                ShotForm(new AutoHoleForm(app, asm), Path.Combine(dir, "1-autohole.png"));
                ShotForm(new AutoHolePatternForm(app, asm), Path.Combine(dir, "2-pattern.png"));
                ShotForm(new AutoHoleCheckForm(app, asm), Path.Combine(dir, "3-check.png"));
                Console.WriteLine("AUTO-HOLE SHOT ASSERTIONS " + checks);
                Console.WriteLine("AUTO-HOLE ARTIFACTS " + dir);
            } finally {
                if (asm != null) try { asm.Close(false); } catch {}
                try { ((dynamic)original).Activate(); } catch {}
                if (createdInstance) { try { app.Quit(); } catch {} }
            }
        }

        static void ShotForm(System.Windows.Forms.Form f, string path){
            f.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
            // 必须放在屏幕内：窗口在屏幕外时 DWM 不建立绘制表面，PrintWindow 只能抓到空窗框。
            // 每个窗口只显示约 1 秒就关掉，用户基本看不到。
            f.Location = new System.Drawing.Point(120, 60);
            f.Show();
            f.Refresh();
            Pump(700);
            System.Windows.Forms.Application.DoEvents();
            var r = f.Bounds;
            Assert(f.Visible && r.Width > 200 && r.Height > 200, Path.GetFileName(path) + " 窗口尺寸正常 " + r.Width + "x" + r.Height);
            System.Windows.Forms.Application.DoEvents();
            using (var bmp = new System.Drawing.Bitmap(r.Width, r.Height))
            using (var g = System.Drawing.Graphics.FromImage(bmp)) {
                IntPtr hdc = g.GetHdc();
                bool ok = PrintWindow(f.Handle, hdc, 2);
                g.ReleaseHdc(hdc);
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                Assert(ok, Path.GetFileName(path) + " PrintWindow 成功");
            }
            f.Close(); Pump(300);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        // ---------- 原生：批量排孔 + 配孔检查 ----------
        public static void PatternNative(F.Application app, string outputDir){
            checks = 0;
            bool createdInstance = false;
            if (app == null) {
                try { app = (F.Application)Marshal.GetActiveObject("SolidEdge.Application"); Console.WriteLine("AUTOHOLE attached to running CAD"); }
                catch { app = (F.Application)Activator.CreateInstance(Type.GetTypeFromProgID("SolidEdge.Application")); createdInstance = true; Console.WriteLine("AUTOHOLE started a new CAD instance"); }
                app.Visible = true; app.ScreenUpdating = true;
            }
            string dir = Path.GetFullPath(Path.Combine(outputDir, "autohole-pattern-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")));
            Directory.CreateDirectory(dir);
            A.AssemblyDocument asm = null; object original = null;
            try { original = app.ActiveDocument; } catch {}
            P.PartDocument p = null;
            try {
                asm = (A.AssemblyDocument)app.Documents.Add("SolidEdge.AssemblyDocument");
                asm.SaveAs(Path.Combine(dir, "PatternFixture.asm"));
                P.Model model; p = BuildPlate(app, "P", 0.20, 0.10, 0.01, out model);
                p.SaveAs(Path.Combine(dir, "PlateP.par")); p.Close(false); p = null;

                asm.Activate();
                var occ = asm.Occurrences.AddByFilename(Path.Combine(dir, "PlateP.par"));
                Array m = Transform.Identity.M; occ.PutMatrix(ref m, true);
                var doc = (P.PartDocument)occ.OccurrenceDocument;
                var mdl = (P.Model)doc.Models.Item(1);
                var face = PlanarFaceAtZ(mdl, 0.005);           // 上表面
                Assert(face != null, "读到打孔面");
                var faceRef = asm.CreateReference(occ, face);

                var target = AutoHoleReader.ReadTarget(faceRef);
                Assert(target.Part != null, "打孔面反查到零件");
                Info2("面面积 " + (face.Area*1e6).ToString("0.#") + " mm²");
                foreach (G.Edge de in (G.Edges)face.Edges) {
                    Array ds = new double[3], de2 = new double[3];
                    try { de.GetEndPoints(ref ds, ref de2); } catch { Info2("  edge 端点读取失败"); continue; }
                    var q1 = target.Placement.Point(V3.From(ds)); var q2 = target.Placement.Point(V3.From(de2));
                    Info2("  edge " + (de.Geometry is G.Line ? "Line" : "Other") + " len=" + ((q2-q1).Length*1000).ToString("0.##") + "mm  " + q1 + " -> " + q2);
                }
                var frame = FaceFrameReader.Read(target);
                Info2("排孔方向长度 " + frame.LengthMm.ToString("0.##") + "mm  dir=" + frame.Direction);
                Assert(Math.Abs(frame.LengthMm - 200) < 0.5, "自动取到 200mm 长边，实读 " + frame.LengthMm.ToString("0.##"));
                Assert(Math.Abs(Math.Abs(frame.Direction.X) - 1) < 1e-6, "方向沿 X");

                // 等分 4 孔，边距 20mm，通孔 Φ6
                var spec = new HolePatternSpec { Kind = HolePatternKind.Divide, Count = 4, EdgeMm = 20 };
                var offs = HolePatternSolver.Offsets(frame.LengthMm, spec);
                Assert(offs.Length == 4, "等分 4 孔");
                var centres = new List<V3>();
                foreach (var o in offs) centres.Add(frame.At(o));
                var holeSpec = new HoleSpec { Kind = HoleKind.Through, HoleDiameter = 6.0, Depth = 0 };

                double v0 = Vol(mdl);
                var res = AutoHoleWriter.Drill(target, holeSpec, centres);
                Assert(res.Created == 4, "打出 4 个孔（失败 " + res.Failures.Count + "：" + string.Join("；", res.Failures.ToArray()) + "）");
                double got = v0 - Vol(mdl);
                double expect = 4 * Math.PI * 0.003 * 0.003 * 0.01;
                Assert(Math.Abs(got - expect) / expect < 0.03,
                    "4 个 Φ6 通孔体积吻合（实 " + (got*1e9).ToString("0.#") + " / 期 " + (expect*1e9).ToString("0.#") + " mm³）");

                // 配孔检查：采集 + 分组
                var warnings = new List<string>();
                var holes = AutoHoleWriter.CollectAssemblyHoles(asm, out warnings);
                Assert(holes.Count == 4, "采集到 4 个孔（通孔上下两条圆边已去重），实得 " + holes.Count);
                Assert(holes.TrueForAll(h => Math.Abs(h.DiameterMm - 6.0) < 0.01), "采集到的直径都是 6mm");
                var groups = HoleCheck.GroupByAxis(holes);
                Assert(groups.Count == 4, "4 个孔分属 4 条独立轴线，实得 " + groups.Count);
                var issues = HoleCheck.Run(holes, null, false, new List<string>{ occ.Name });
                Assert(issues.Count == 0, "同零件上的 4 个独立孔不报问题，实得 " + issues.Count);
                var issuesWithUnpaired = HoleCheck.Run(holes, null, true, new List<string>{ occ.Name });
                Assert(issuesWithUnpaired.Count == 4, "要求报孤孔时得 4 条，实得 " + issuesWithUnpaired.Count);

                // 打了 4 个孔以后，原来的面对象已失效，必须重新取一次
                var face2 = PlanarFaceAtZ(mdl, 0.005);
                Assert(face2 != null, "重新取到打孔面");
                var target2 = AutoHoleReader.ReadTarget(asm.CreateReference(occ, face2));
                Assert(target2.Part != null, "重取的面能反查到零件");

                // 圆周均布：R25 上 6 孔
                var cir = new HolePatternSpec { Kind = HolePatternKind.Circular, Count = 6 };
                var angs = HolePatternSolver.Angles(cir);
                var c2 = new List<V3>();
                var u = frame.Direction; var v = frame.Perp;
                var centre0 = new V3(0.10, 0.05, 0.005);
                // 半径 15mm：R25 的话会和上面那 4 个孔重叠（实测体积只有 78%），
                // 重叠孔是几何事实不是 bug，所以夹具要避开。
                foreach (var deg in angs) {
                    double rad = deg * Math.PI / 180.0;
                    c2.Add(centre0 + u * (0.015*Math.Cos(rad)) + v * (0.015*Math.Sin(rad)));
                }
                double v1 = Vol(mdl);
                var res2 = AutoHoleWriter.Drill(target2, holeSpec, c2);
                Assert(res2.Created == 6, "圆周均布打出 6 个孔（失败 " + res2.Failures.Count + "）");
                double got2 = v1 - Vol(mdl);
                double expect2 = 6 * Math.PI * 0.003 * 0.003 * 0.01;
                Assert(Math.Abs(got2 - expect2) / expect2 < 0.03,
                    "圆周 6 孔体积吻合（实 " + (got2*1e9).ToString("0.#") + " / 期 " + (expect2*1e9).ToString("0.#") + " mm³）");

                // 腰孔：通切
                // 再取一次面（上一批又改了模型）
                var face3 = PlanarFaceAtZ(mdl, 0.005);
                var target3 = AutoHoleReader.ReadTarget(asm.CreateReference(occ, face3));
                var slotDirLocal = target3.Placement.InverseNormal(frame.Direction);
                var slotCentre = target3.Placement.InverseLocal(frame.At(160));
                double v2 = Vol(mdl);
                string whySlot;
                bool slotOk = AutoHoleWriter.DrillSlotOne(target3, slotCentre, slotDirLocal, 30.0, 8.0, out whySlot);
                Assert(slotOk, "腰孔通切成功" + (slotOk ? "" : "：" + whySlot));
                double got3 = v2 - Vol(mdl);
                double slotExpect = (2*0.004*(0.030-0.008) + Math.PI*0.004*0.004) * 0.01;
                Assert(Math.Abs(got3 - slotExpect) / slotExpect < 0.05,
                    "腰孔体积吻合（实 " + (got3*1e9).ToString("0.#") + " / 期 " + (slotExpect*1e9).ToString("0.#") + " mm³）");

                asm.Save();
                Console.WriteLine("AUTO-HOLE PATTERN ASSERTIONS " + checks);
                Console.WriteLine("AUTO-HOLE ARTIFACTS " + dir);
            } finally {
                if (p != null) try { p.Close(false); } catch {}
                if (asm != null) try { asm.Close(false); } catch {}
                try { ((dynamic)original).Activate(); } catch {}
                if (createdInstance) { try { app.Quit(); } catch {} }
            }
        }
        static void Info2(string s){ Console.WriteLine("INFO " + s); }

        // ---------- 原生：窗口生命周期 ----------
        // 复现"点命令后窗口闪一下就没了"：宿主 ToolContext.Show 会调一次 StartPicking，
        // 如果窗口自己在 Shown 里又调一次，第二条原生命令会把第一条顶掉 -> Terminate() -> 窗口自关。
        public static void FormNative(F.Application app, string outputDir){
            checks = 0;
            bool createdInstance = false;
            if (app == null) {
                try { app = (F.Application)Marshal.GetActiveObject("SolidEdge.Application"); Console.WriteLine("AUTOHOLE attached to running CAD"); }
                catch { app = (F.Application)Activator.CreateInstance(Type.GetTypeFromProgID("SolidEdge.Application")); createdInstance = true; Console.WriteLine("AUTOHOLE started a new CAD instance"); }
                app.Visible = true; app.ScreenUpdating = true;
            }
            A.AssemblyDocument asm = null; object original = null;
            try { original = app.ActiveDocument; } catch {}
            try {
                asm = (A.AssemblyDocument)app.Documents.Add("SolidEdge.AssemblyDocument");
                asm.Activate();

                var f1 = new AutoHoleForm(app, asm);
                f1.Show(); Pump(700);
                Assert(f1.Visible && !f1.IsDisposed, "自动打孔窗口显示后仍然可见");
                string sc = f1.SelfCheck();
                Assert(sc.Length == 0, "自动打孔窗口自检（孔型 × 规格 全组合）：" + sc);
                f1.StartPicking(); Pump(700);
                Assert(f1.Visible && !f1.IsDisposed, "自动打孔 StartPicking 一次后窗口仍在");
                f1.StartPicking(); Pump(900);
                Assert(f1.Visible && !f1.IsDisposed, "自动打孔 StartPicking 重复调用后窗口仍在（幂等）");
                f1.Close(); Pump(300);
                Assert(f1.IsDisposed, "自动打孔窗口能正常关闭");

                var f2 = new AutoHolePatternForm(app, asm);
                f2.Show(); Pump(700);
                Assert(f2.Visible && !f2.IsDisposed, "批量排孔窗口显示后仍然可见");
                f2.StartPicking(); Pump(700);
                f2.StartPicking(); Pump(900);
                Assert(f2.Visible && !f2.IsDisposed, "批量排孔 StartPicking 重复调用后窗口仍在（幂等）");
                f2.Close(); Pump(300);

                var f3 = new AutoHoleCheckForm(app, asm);
                f3.Show(); Pump(700);
                Assert(f3.Visible && !f3.IsDisposed, "配孔检查窗口显示后仍然可见");
                f3.Close(); Pump(300);

                Console.WriteLine("AUTO-HOLE FORM ASSERTIONS " + checks);
            } finally {
                if (asm != null) try { asm.Close(false); } catch {}
                try { ((dynamic)original).Activate(); } catch {}
                if (createdInstance) { try { app.Quit(); } catch {} }
            }
        }


        // ---------- 原生：一次多选不同大小的参考孔 ----------
        public static void MultiNative(F.Application app, string outputDir){
            checks = 0;
            bool createdInstance = false;
            if (app == null) {
                try { app = (F.Application)Marshal.GetActiveObject("SolidEdge.Application"); Console.WriteLine("AUTOHOLE attached to running CAD"); }
                catch { app = (F.Application)Activator.CreateInstance(Type.GetTypeFromProgID("SolidEdge.Application")); createdInstance = true; Console.WriteLine("AUTOHOLE started a new CAD instance"); }
                app.Visible = true; app.ScreenUpdating = true;
            }
            string dir = Path.GetFullPath(Path.Combine(outputDir, "autohole-multi-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")));
            Directory.CreateDirectory(dir);
            A.AssemblyDocument asm = null; object original = null;
            try { original = app.ActiveDocument; } catch {}
            P.PartDocument a = null, b = null;
            try {
                asm = (A.AssemblyDocument)app.Documents.Add("SolidEdge.AssemblyDocument");
                asm.SaveAs(Path.Combine(dir, "MultiFixture.asm"));

                // A 板：20mm 厚，两个不同大小的孔
                P.Model ma; a = BuildPlate(app, "MA", 0.20, 0.10, 0.02, out ma);
                DrillFixtureHoles(a, ma, 0.010, new double[][]{
                    new double[]{ 0.05, 0.05, 0.0085 },   // M10 底孔
                    new double[]{ 0.15, 0.05, 0.0135 },   // M12 过孔
                });
                Assert(((P.Model)a.Models.Item(1)).Holes.Count == 2, "A 板有两个不同大小的孔");
                a.SaveAs(Path.Combine(dir, "MultiA.par")); a.Close(false); a = null;

                P.Model mb; b = BuildPlate(app, "MB", 0.20, 0.10, 0.02, out mb);
                b.SaveAs(Path.Combine(dir, "MultiB.par")); b.Close(false); b = null;

                asm.Activate();
                var occA = asm.Occurrences.AddByFilename(Path.Combine(dir, "MultiA.par"));
                Array m1 = Transform.Identity.M; occA.PutMatrix(ref m1, true);
                var occB = asm.Occurrences.AddByFilename(Path.Combine(dir, "MultiB.par"));
                Array m2 = Transform.Frame(new V3(0,0,0.04), new V3(1,0,0), new V3(0,1,0), new V3(0,0,1)).M;
                occB.PutMatrix(ref m2, true);

                var docA = (P.PartDocument)occA.OccurrenceDocument;
                var docB = (P.PartDocument)occB.OccurrenceDocument;
                var mdlA = (P.Model)docA.Models.Item(1);
                var mdlB = (P.Model)docB.Models.Item(1);

                // 读出 A 板上两个参考孔（多选）
                var refs = new List<ReferenceHole>();
                foreach (G.Edge e in (G.Edges)((G.Body)mdlA.Body).get_Edges(G.FeatureTopologyQueryTypeConstants.igQueryAll)) {
                    if (!(e.Geometry is G.Circle)) continue;
                    var hole = AutoHoleReader.ReadReference(asm.CreateReference(occA, e));
                    bool dup = false;
                    foreach (var r in refs) if (Math.Abs(r.DiameterMm - hole.DiameterMm) < 0.01) dup = true;
                    if (!dup) refs.Add(hole);
                }
                Assert(refs.Count == 2, "多选读到 2 个不同大小的参考孔，实得 " + refs.Count);
                refs.Sort((x,y) => x.DiameterMm.CompareTo(y.DiameterMm));
                Assert(Math.Abs(refs[0].DiameterMm - 8.5) < 0.02, "第一个 Φ8.5，实读 " + refs[0].DiameterMm.ToString("0.###"));
                Assert(Math.Abs(refs[1].DiameterMm - 13.5) < 0.02, "第二个 Φ13.5，实读 " + refs[1].DiameterMm.ToString("0.###"));

                var faceB = PlanarFaceAtZ(mdlB, -0.010);
                Assert(faceB != null, "读到 B 板下表面");
                var target = AutoHoleReader.ReadTarget(asm.CreateReference(occB, faceB));

                // 面内判断
                // ContainsPoint 判的是"投影到面平面之后是否落在面内"——沿法向的偏移不影响判断，
                // 因为调用方给的孔心本来就是轴线与面的交点，一定在平面上。这是刻意的语义。
                Assert(FaceFrameReader.ContainsPoint(target, new V3(0.10, 0.05, 0.030)), "面中心点判定为在面内");
                Assert(FaceFrameReader.ContainsPoint(target, new V3(0.10, 0.05, 5.0)), "沿法向偏移的点投影后仍在面内（刻意语义）");
                Assert(!FaceFrameReader.ContainsPoint(target, new V3(0.25, 0.05, 0.030)), "超出面右边界判定为不在面内");
                Assert(!FaceFrameReader.ContainsPoint(target, new V3(0.10, 0.15, 0.030)), "超出面上边界判定为不在面内");
                Assert(!FaceFrameReader.ContainsPoint(target, new V3(-0.05, 0.05, 0.030)), "超出面左边界判定为不在面内");

                // 收集请求（强制通孔，便于精确核对体积）
                var requests = new List<AutoHoleWriter.HoleRequest>();
                foreach (var r in refs) {
                    var centre = AutoHoleReader.Intersect(r, target);
                    Assert(FaceFrameReader.ContainsPoint(target, centre), "Φ" + r.DiameterMm.ToString("0.##") + " 投影落在 B 板面内");
                    var spec = HoleMatcher.FromRow(HoleMatcher.Match(r.DiameterMm).Row, HoleKind.Through);
                    requests.Add(new AutoHoleWriter.HoleRequest { Spec = spec, Centre = centre, Source = "Φ" + r.DiameterMm.ToString("0.##") });
                }
                Assert(requests.Count == 2, "两个参考孔各生成一个打孔请求");

                double v0 = Vol(mdlB);
                var res = AutoHoleWriter.DrillRequests(target, requests);
                Assert(res.Created == 2, "一次打出 2 个孔（失败 " + res.Failures.Count + "：" + string.Join("；", res.Failures.ToArray()) + "）");
                Assert(res.Failures.Count == 0, "无失败项");
                double got = v0 - Vol(mdlB);
                // 强制通孔：Φ8.5->M10 过孔 Φ11；Φ13.5->M12 过孔 Φ13.5；都穿 20mm
                double expect = Math.PI * (0.0055*0.0055 + 0.00675*0.00675) * 0.02;
                Assert(Math.Abs(got - expect) / expect < 0.03,
                    "两个不同大小的孔体积吻合（实 " + (got*1e9).ToString("0.#") + " / 期 " + (expect*1e9).ToString("0.#") + " mm³）");
                Assert(mdlB.Holes.Count == 2, "B 板新增 2 个孔特征，实得 " + mdlB.Holes.Count);

                // 有限深度（盲孔）：从 B 板上表面往下 5mm
                var faceTop = PlanarFaceAtZ(mdlB, 0.010);
                Assert(faceTop != null, "读到 B 板上表面");
                var targetTop = AutoHoleReader.ReadTarget(asm.CreateReference(occB, faceTop));
                var blindReq = new List<AutoHoleWriter.HoleRequest>{
                    new AutoHoleWriter.HoleRequest {
                        Spec = new HoleSpec { Kind = HoleKind.Through, HoleDiameter = 10.0, Depth = 5.0 },
                        Centre = new V3(0.10, 0.05, 0.050), Source = "盲孔Φ10深5" } };
                double vBlind = Vol(mdlB);
                var resBlind = AutoHoleWriter.DrillRequests(targetTop, blindReq);
                Assert(resBlind.Created == 1, "盲孔打出（失败：" + string.Join("；", resBlind.Failures.ToArray()) + "）");
                double gotBlind = vBlind - Vol(mdlB);
                double expectBlind = Math.PI * 0.005 * 0.005 * 0.005;
                Assert(Math.Abs(gotBlind - expectBlind) / expectBlind < 0.05,
                    "盲孔 Φ10 深 5mm 体积吻合（实 " + (gotBlind*1e9).ToString("0.#") + " / 期 " + (expectBlind*1e9).ToString("0.#") + " mm³）");

                // 自动模式（不强制孔型）：Φ8.5 应配沉孔，Φ13.5 应配螺纹孔
                var autoSpecs = new List<string>();
                foreach (var r in refs) autoSpecs.Add(HoleMatcher.Match(r.DiameterMm).Target.Summary);
                Assert(autoSpecs[0].Contains("沉孔"), "Φ8.5 自动配沉孔：" + autoSpecs[0]);
                Assert(autoSpecs[1].Contains("螺纹孔"), "Φ13.5 自动配螺纹孔：" + autoSpecs[1]);

                asm.Save();
                Console.WriteLine("AUTO-HOLE MULTI ASSERTIONS " + checks);
                Console.WriteLine("AUTO-HOLE ARTIFACTS " + dir);
            } finally {
                if (a != null) try { a.Close(false); } catch {}
                if (b != null) try { b.Close(false); } catch {}
                if (asm != null) try { asm.Close(false); } catch {}
                try { ((dynamic)original).Activate(); } catch {}
                if (createdInstance) { try { app.Quit(); } catch {} }
            }
        }

        // 在板的一面上一批打好几个孔（基准面只建一次）
        static void DrillFixtureHoles(P.PartDocument part, P.Model model, double z, double[][] holes){
            var xy = FindXY(part);
            if (xy == null) throw new InvalidOperationException("找不到标准 XY 基准面。");
            var rp = part.RefPlanes.AddParallelByDistance(xy, z, P.ReferenceElementConstants.igNormalSide, M, M, M, M);
            foreach (var h in holes) {
                var prof = part.ProfileSets.Add().Profiles.Add(rp);
                double x2, y2; prof.Convert3DCoordinate(h[0], h[1], z, out x2, out y2);
                prof.Holes2d.Add(x2, y2);
                if (prof.End(P.ProfileValidationType.igProfileClosed) != 0) throw new InvalidOperationException("夹具孔轮廓未闭合。");
                var hd = part.HoleDataCollection.Add(P.FeaturePropertyConstants.igRegularHole, h[2], M,M,M,M,M,M,M,M,M,M,M,M,M,M,M,M,M,M,M);
                bool done = false;
                foreach (var side in new[]{P.FeaturePropertyConstants.igLeft, P.FeaturePropertyConstants.igRight}) {
                    var hole = model.Holes.AddThroughAll(prof, side, hd);
                    if (hole == null) continue;
                    object dsc = null;
                    if ((int)hole.GetStatusEx(out dsc) == (int)P.FeatureStatusConstants.igFeatureOK) { done = true; break; }
                    try { hole.Delete(); } catch {}
                }
                if (!done) throw new InvalidOperationException("夹具孔构造失败 Φ" + h[2]);
            }
        }

        static void Pump(int ms){
            var until = DateTime.Now.AddMilliseconds(ms);
            while (DateTime.Now < until) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(20); }
        }
    }
}
