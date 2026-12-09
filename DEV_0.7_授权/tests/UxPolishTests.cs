using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using System.Xml;

namespace TianGongCadSuite {
    // 0.13.3 交互与便利性优化离线验证（不启动天工 CAD）：
    //   1. FolderPicker 现代 COM IFileDialog / IShellItem vtable 自检；
    //   2. QuickBomForm 批量查找替换 + Ctrl+Z 撤销 + Ctrl+Y 重做 + 复制粘贴 + ReuseIfOpen；
    //   3. DrawingForm 离线添加文件、关键词筛选、只选缺图、ReuseIfOpen。
    public static class UxPolishTests {
        static int passed;
        static void Check(bool ok, string label) {
            if (!ok) throw new Exception("UxPolishTests FAIL: " + label);
            passed++;
            Console.WriteLine("PASS: " + label);
        }

        public static void Run() {
            passed = 0;
            // 1. 现代文件夹选择器 COM vtable 绑定测试（不弹窗）
            string sysTemp = Path.GetTempPath();
            Check(FolderPicker.ProbeComSelfTest(sysTemp), "FolderPicker IFileDialog COM vtable self-test");
            Check(FolderPicker.ProbeComMultiSelfTest(sysTemp), "FolderPicker IFileOpenDialog multi-select COM vtable self-test");
            Check(FolderPicker.ResolveExistingDir(Path.Combine(sysTemp, "nonexistent-sub-a", "sub-b")).Length > 0, "FolderPicker resolves nearest existing parent dir");

            string tmpDir = Path.Combine(sysTemp, "tg-ux-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                string f1 = Path.Combine(tmpDir, "SK26.01-SD-10-001.par");
                string f2 = Path.Combine(tmpDir, "SK26.01-SD-10-002.par");
                string f3 = Path.Combine(tmpDir, "SK26.01-SD-10-003.par");
                string f4 = Path.Combine(tmpDir, "SK26.01-SD-10-004.par");
                string d1 = Path.Combine(tmpDir, "SK26.01-SD-10-001.dft");
                File.WriteAllText(f1, "dummy");
                File.WriteAllText(f2, "dummy");
                File.WriteAllText(f3, "dummy");
                File.WriteAllText(f4, "dummy");
                File.WriteAllText(d1, "dummy");

                // 2. QuickBomForm：批量查找替换 + Undo / Redo + 复制粘贴 + 复用
                using (var qb = new QuickBomForm(null)) {
                    qb.LoadFolder(tmpDir, true);
                    Check(qb.TestVisibleRowCount == 4, "QuickBomForm loaded 4 models from folder");
                    Check(qb.ReuseIfOpen(), "QuickBomForm ReuseIfOpen returns true");

                    string rr = qb.TestVerifyRedoAndReplace();
                    Check(rr.Contains("rep=2") && rr.Contains("afterRep=BETA-01/BETA-02") && rr.Contains("undo=ALPHA-01") && rr.Contains("redo=BETA-01"),
                        "QuickBomForm FindReplace + Undo + Redo: " + rr);

                    string cp = qb.TestVerifyCopyPasteAndPerf();
                    Check(cp.Contains("single=喷塑特注/喷塑特注") && cp.Contains("block=ECN-01/ECN-02/喷塑特注"),
                        "QuickBomForm Copy/Paste still intact: " + cp);
                    qb.TestForceClose();
                }

                // 2b. QuickBom 数量留空导出 + 非法数量拦阻 + Undo 还原
                VerifyQuickBomBlankQuantity(tmpDir, f1, d1);

                // 2c. QuickBom 预览默认关闭（即使 choices.tsv 已持久化 quickbom.preview = 1）
                VerifyQuickBomPreviewDefaultsOff();

                // 2d. QuickBom 属性卡默认/别名未同步识别、按钮启用与提交后消脏
                VerifyQuickBomUnsyncedPropWriteState(tmpDir, f1);

                // 3. DrawingForm：添加文件、关键词过滤、只选缺图、复用
                using (var df = new DrawingForm(null)) {
                    int added = df.TestAddFiles(new[] { f1, f2, f3, f4 }, false);
                    Check(added == 4 && df.TestVisibleCount == 4, "DrawingForm TestAddFiles loaded 4 models");
                    Check(df.ReuseIfOpen(), "DrawingForm ReuseIfOpen returns true");

                    df.TestSelectMissingOnly();
                    Check(df.TestCheckedCount == 3, "DrawingForm SelectMissingOnly checked 3 missing-draft parts (got " + df.TestCheckedCount + ")");

                    df.TestSetSearch("002");
                    Check(df.TestVisibleCount == 1, "DrawingForm search filter narrows to 1 item");
                    df.TestSetSearch("");
                    Check(df.TestVisibleCount == 4, "DrawingForm clearing search restores 4 items");

                    Check(df.TestDimensionStyle == "A4-国标-水平" || df.TestDimensionStyle == "A4-国标" || df.TestDimensionStyle == "A3-国标-水平" || df.TestDimensionStyle == "A3-国标",
                        "DrawingForm default dimension style is valid GB style (got " + df.TestDimensionStyle + ")");
                    df.TestSetDimensionStyle("A4-国标");
                    Check(df.TestDimensionStyle == "A4-国标", "DrawingForm supports switching to A4-国标");
                    df.TestSetDimensionStyle("A4-国标水平");
                    Check(df.TestDimensionStyle == "A4-国标-水平", "DrawingForm normalizes A4-国标水平 to A4-国标-水平");
                    df.TestSetDimensionStyle("A3-国标");
                    Check(df.TestDimensionStyle == "A3-国标", "DrawingForm supports switching to A3-国标");
                    df.TestSetDimensionStyle("A3-国标水平");
                    Check(df.TestDimensionStyle == "A3-国标-水平", "DrawingForm normalizes A3-国标水平 to A3-国标-水平");
                    df.TestCustomTemplate = @"C:\custom\MyTpl.dft";
                    Check(df.TestCustomTemplate == @"C:\custom\MyTpl.dft", "DrawingForm supports replacing custom drawing template");
                    df.TestCustomTemplate = "";
                    Check(df.TestCustomTemplate == "", "DrawingForm supports resetting to default template");
                }

                // 4. FormatConvertForm：默认方案 B（各自源文件夹原地输出）、多站位预览与模式切换
                string stA = Path.Combine(tmpDir, "ST01");
                string stB = Path.Combine(tmpDir, "ST02");
                string outAll = Path.Combine(tmpDir, "总输出");
                Directory.CreateDirectory(stA);
                Directory.CreateDirectory(stB);
                Directory.CreateDirectory(outAll);
                File.WriteAllText(Path.Combine(stA, "a.SLDASM"), "dummy");
                File.WriteAllText(Path.Combine(stB, "b.SLDASM"), "dummy");
                int prevGate = TianGongCadSuite.Licensing.LicenseTestHooks.GateOverride;
                TianGongCadSuite.Licensing.LicenseTestHooks.GateOverride = 0;
                try {
                    using (var fc = new FormatConvertForm()) {
                        fc.ShowInTaskbar = false;
                        fc.StartPosition = FormStartPosition.Manual;
                        fc.Location = new System.Drawing.Point(-20000, -20000);
                        fc.Show();
                        Check(fc.TestOutputMode == ConvertOutputMode.InPlace, "FormatConvertForm defaults to InPlace (Scheme B)");
                        fc.TestAddSources(new[] { stA, stB });
                        fc.GoPageForTest(1);
                        Application.DoEvents();
                        var ipDirs = fc.TestPreviewDirs();
                        Check(ipDirs.Count == 2 && ConvertPlanner.SameDir(ipDirs[0], stA) && ConvertPlanner.SameDir(ipDirs[1], stB),
                            "FormatConvertForm InPlace preview maps ST01->ST01 and ST02->ST02");
                        fc.TestSetOutputMode(ConvertOutputMode.PerInputSubfolder);
                        Application.DoEvents();
                        var subDirs = fc.TestPreviewDirs();
                        Check(subDirs.Count == 2
                            && ConvertPlanner.SameDir(subDirs[0], Path.Combine(stA, ConvertOptions.DefaultOutputSubfolder))
                            && ConvertPlanner.SameDir(subDirs[1], Path.Combine(stB, ConvertOptions.DefaultOutputSubfolder)),
                            "FormatConvertForm PerInputSubfolder preview maps each station to its own subfolder");
                        fc.TestSetOutputMode(ConvertOutputMode.SingleRoot);
                        fc.TestSetOutputRoot(outAll);
                        Application.DoEvents();
                        var singleDirs = fc.TestPreviewDirs();
                        Check(singleDirs.Count == 2
                            && ConvertPlanner.SameDir(singleDirs[0], Path.Combine(outAll, "ST01"))
                            && ConvertPlanner.SameDir(singleDirs[1], Path.Combine(outAll, "ST02")),
                            "FormatConvertForm SingleRoot multi-station preview separates ST01 and ST02");
                        fc.Size = fc.MinimumSize;
                        Application.DoEvents();
                        fc.Close();
                    }
                } finally {
                    TianGongCadSuite.Licensing.LicenseTestHooks.GateOverride = prevGate;
                }
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
            Console.WriteLine("UX POLISH TESTS PASSED " + passed);
        }

        static void VerifyQuickBomBlankQuantity(string modelDir, string targetModelPath, string targetDraftPath) {
            using (var qb = new QuickBomForm(null)) {
                qb.LoadFolder(modelDir, true);
                var gridField = typeof(QuickBomForm).GetField("grid", BindingFlags.Instance | BindingFlags.NonPublic);
                var undoMethod = typeof(QuickBomForm).GetMethod("PerformUndo", BindingFlags.Instance | BindingFlags.NonPublic);
                var colQtyField = typeof(QuickBomForm).GetField("ColQty", BindingFlags.Static | BindingFlags.NonPublic);
                var grid = (DataGridView)gridField.GetValue(qb);
                int colQty = (int)colQtyField.GetRawConstantValue();
                Check(grid.Columns[colQty].HeaderText != null && grid.Columns[colQty].HeaderText.Contains("数量"),
                    "QuickBomForm ColQty column header contains 数量");

                DataGridViewRow targetGridRow = null;
                WorkbenchRow targetRow = null;
                foreach (DataGridViewRow gr in grid.Rows) {
                    var rr = gr.Tag as WorkbenchRow;
                    if (rr != null && string.Equals(rr.Bom.ModelPath, targetModelPath, StringComparison.OrdinalIgnoreCase)) {
                        targetGridRow = gr;
                        targetRow = rr;
                        break;
                    }
                }
                Check(targetGridRow != null && targetRow != null, "QuickBomForm located target row for blank quantity regression");

                // 补齐必填图号/名称/材料/类别/工程图路径，确保后续 Validate 仅检验数量字段且完全无阻塞、无警告
                targetRow.Bom.Selected = true;
                targetRow.Bom.DraftPath = targetDraftPath;
                targetRow.SetPropValue("图号", "SK26.01-SD-10-001");
                targetRow.SetPropValue("零件名称", "底座垫片");
                targetRow.SetMaterial("Q235");
                targetRow.Bom.Category = 4;

                string origQty = targetRow.GetPropValue("数量");
                Check(origQty == "1", "QuickBomForm initial quantity before blanking is 1 (got " + origQty + ")");

                // 1. 清空数量 -> GetPropValue("") + BomRules.Validate 无任何阻塞或警告 + OpenXML E 格为空 + Undo 恢复
                targetGridRow.Cells[colQty].Value = "";
                Check(targetRow.GetPropValue("数量") == "", "QuickBomForm GetPropValue returns empty string after clearing quantity");
                Check(targetRow.Bom.QuantityBlank && targetRow.Bom.Quantity == 0 && string.IsNullOrEmpty(targetRow.Bom.QuantityInvalid),
                    "QuickBomForm blanking quantity sets QuantityBlank=true and Quantity=0");

                var cleanIssues = BomRules.Validate(new[] { targetRow.Bom }, new BomOptions());
                Check(cleanIssues.Count == 0,
                    "BomRules.Validate passes with 0 blocking and 0 warning issues when quantity is blank (got " + cleanIssues.Count + ")");

                string xlsxPath = Path.Combine(modelDir, "blank-qty-processing-list.xlsx");
                var header = new BomHeader { Customer = "测试", ProjectCode = "SK26.01", ProjectName = "底座垫片", ListTitle = "加工件清单" };
                BomXlsxWriter.WriteProcessingList(xlsxPath, header, new[] { targetRow.Bom }, new BomOptions());
                Check(File.Exists(xlsxPath), "BomXlsxWriter wrote blank-quantity xlsx");

                using (var za = ZipFile.OpenRead(xlsxPath)) {
                    var entry = za.GetEntry("xl/worksheets/sheet1.xml");
                    Check(entry != null, "Exported xlsx contains xl/worksheets/sheet1.xml");
                    using (var sr = new StreamReader(entry.Open(), Encoding.UTF8)) {
                        var doc = new XmlDocument();
                        doc.LoadXml(sr.ReadToEnd());
                        var ns = new XmlNamespaceManager(doc.NameTable);
                        ns.AddNamespace("m", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
                        XmlNode cellE5 = doc.SelectSingleNode("//m:c[@r='E5']", ns);
                        Check(cellE5 != null, "Exported sheet1.xml contains E5 quantity cell");
                        XmlNode vNode = cellE5.SelectSingleNode("m:v", ns);
                        string cellText = (cellE5.InnerText ?? "").Trim();
                        Check(vNode == null && cellText.Length == 0,
                            "Exported E5 cell is empty rather than defaulting to 1 (inner=" + cellText + ")");
                    }
                }

                // Undo 恢复原数量
                undoMethod.Invoke(qb, null);
                Check(targetRow.GetPropValue("数量") == origQty && !targetRow.Bom.QuantityBlank && targetRow.Bom.Quantity == 1,
                    "QuickBomForm Undo restores original quantity (" + targetRow.GetPropValue("数量") + ")");

                // 2. 非法非数字字符串必须阻断导出
                targetGridRow.Cells[colQty].Value = "abc";
                Check(targetRow.GetPropValue("数量") == "abc" && targetRow.Bom.QuantityInvalid == "abc",
                    "QuickBomForm invalid non-numeric quantity preserved as QuantityInvalid='abc'");
                var badIssues = BomRules.Validate(new[] { targetRow.Bom }, new BomOptions());
                bool hasBlockingInvalidQty = false;
                for (int i = 0; i < badIssues.Count; i++) {
                    if (badIssues[i].Blocking && badIssues[i].Message != null && badIssues[i].Message.Contains("abc")) {
                        hasBlockingInvalidQty = true;
                        break;
                    }
                }
                Check(hasBlockingInvalidQty, "BomRules.Validate emits Blocking error for invalid non-numeric quantity 'abc'");

                qb.TestForceClose();
            }
        }

        static void VerifyQuickBomPreviewDefaultsOff() {
            string choicesPath = SettingsFile.PathOf("choices.tsv");
            string choicesDir = Path.GetDirectoryName(choicesPath);
            bool hadChoices = File.Exists(choicesPath);
            byte[] origChoicesBytes = hadChoices ? File.ReadAllBytes(choicesPath) : null;
            int prevGate = TianGongCadSuite.Licensing.LicenseTestHooks.GateOverride;

            Type ct = typeof(Choices);
            object syncObj = ct.GetField("sync", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            object writeSyncObj = ct.GetField("writeSync", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            FieldInfo fCache = ct.GetField("cache", BindingFlags.Static | BindingFlags.NonPublic);
            FieldInfo fDirty = ct.GetField("dirty", BindingFlags.Static | BindingFlags.NonPublic);
            FieldInfo fTimer = ct.GetField("flushTimer", BindingFlags.Static | BindingFlags.NonPublic);

            Action resetChoicesCache = delegate() {
                lock (syncObj) {
                    var tm = fTimer.GetValue(null) as System.Threading.Timer;
                    if (tm != null) {
                        try { tm.Dispose(); } catch { }
                        fTimer.SetValue(null, null);
                    }
                    fDirty.SetValue(null, false);
                    fCache.SetValue(null, null);
                }
            };

            try {
                lock (writeSyncObj) {
                    resetChoicesCache();
                    if (!string.IsNullOrEmpty(choicesDir) && !Directory.Exists(choicesDir)) Directory.CreateDirectory(choicesDir);
                    File.WriteAllText(choicesPath, "quickbom.preview\t1\r\n", new UTF8Encoding(false));
                    SettingsFile.ClearUnreadable(choicesPath);
                }

                // 临时切回真实 Choices 读写状态，证明 choices.tsv 中已写有 quickbom.preview=1 时快速出清单预览仍默认关闭
                TianGongCadSuite.Licensing.LicenseTestHooks.GateOverride = -1;
                Check(string.Equals(Choices.Get("quickbom.preview", "0"), "1", StringComparison.Ordinal),
                    "Choices.Get reads quickbom.preview=1 from temporary choices.tsv");

                using (var qb = new QuickBomForm(null)) {
                    qb.ShowInTaskbar = false;
                    qb.StartPosition = FormStartPosition.Manual;
                    qb.Location = new System.Drawing.Point(-20000, -20000);

                    var previewField = typeof(QuickBomForm).GetField("preview", BindingFlags.Instance | BindingFlags.NonPublic);
                    var previewCtrl = (PartPreview)previewField.GetValue(qb);
                    Button toggleBtn = FindControlByText(qb, "显示预览", "隐藏预览") as Button;
                    Check(toggleBtn != null, "QuickBomForm exposes PartPreview toggle button");
                    Check(!previewCtrl.Visible && toggleBtn.Text == "显示预览",
                        "QuickBomForm preview defaults to OFF before Show() even when choices.tsv has quickbom.preview=1");

                    qb.Show();
                    Application.DoEvents();
                    Check(!previewCtrl.Visible && toggleBtn.Text == "显示预览",
                        "QuickBomForm preview stays OFF after Show() even when choices.tsv has quickbom.preview=1");

                    toggleBtn.PerformClick();
                    Application.DoEvents();
                    Check(previewCtrl.Visible && toggleBtn.Text == "隐藏预览",
                        "QuickBomForm preview toggle opens preview when explicitly clicked");

                    toggleBtn.PerformClick();
                    Application.DoEvents();
                    Check(!previewCtrl.Visible && toggleBtn.Text == "显示预览",
                        "QuickBomForm preview toggle closes preview again on second click");

                    qb.TestForceClose();
                }
            } finally {
                TianGongCadSuite.Licensing.LicenseTestHooks.GateOverride = prevGate;
                lock (writeSyncObj) {
                    resetChoicesCache();
                    if (hadChoices) {
                        if (!string.IsNullOrEmpty(choicesDir) && !Directory.Exists(choicesDir)) Directory.CreateDirectory(choicesDir);
                        File.WriteAllBytes(choicesPath, origChoicesBytes);
                    } else {
                        if (File.Exists(choicesPath)) File.Delete(choicesPath);
                    }
                    SettingsFile.ClearUnreadable(choicesPath);
                }
            }
        }

        static void VerifyQuickBomUnsyncedPropWriteState(string modelDir, string targetModelPath) {
            using (var qb = new QuickBomForm(null)) {
                qb.LoadFolder(modelDir, true);
                var rowsField = typeof(QuickBomForm).GetField("rows", BindingFlags.Instance | BindingFlags.NonPublic);
                var hostField = typeof(QuickBomForm).GetField("hostPropCardFields", BindingFlags.Instance | BindingFlags.NonPublic);
                var propFieldsField = typeof(QuickBomForm).GetField("propFields", BindingFlags.Instance | BindingFlags.NonPublic);
                var writeBtnField = typeof(QuickBomForm).GetField("writePropsBtn", BindingFlags.Instance | BindingFlags.NonPublic);
                var updateBtns = typeof(QuickBomForm).GetMethod("UpdateActionButtons", BindingFlags.Instance | BindingFlags.NonPublic);
                var hasPending = typeof(QuickBomForm).GetMethod("RowHasPendingPropWrite", BindingFlags.Instance | BindingFlags.NonPublic);

                var rows = (List<WorkbenchRow>)rowsField.GetValue(qb);
                var hostSet = (HashSet<string>)hostField.GetValue(qb);
                hostSet.Clear();
                foreach (var k in new[] { "图号", "零件名", "数量", "表面处理", "优先等级", "批次" }) hostSet.Add(k);
                var fields = new List<string> { "零件名", "作者", "项目名称", "表面处理", "优先等级", "加工优先等级", "批次", "数量", "图号" };
                propFieldsField.SetValue(qb, fields);

                WorkbenchRow target = null;
                foreach (var r in rows) {
                    if (string.Equals(r.Bom.ModelPath, targetModelPath, StringComparison.OrdinalIgnoreCase)) {
                        target = r;
                        r.Bom.Selected = true;
                        r.Prop.Problem = "";
                        r.Prop.Original["零件名称"] = "";
                        r.Prop.Original["图号"] = "";
                        r.Prop.Original["数量"] = "";
                        r.Prop.Original["表面处理"] = "";
                        r.Prop.Original["批次"] = "";
                        r.Prop.Original["优先等级"] = "";
                        r.Prop.Original["加工优先等级"] = "";
                        r.Bom.DrawingNo = "SK26.01-SD-10-001";
                        r.Bom.PartName = "V型块";
                        r.Bom.Quantity = 18;
                        r.Bom.Batch = "第一批";
                        r.Bom.Priority = "A";
                    } else {
                        r.Bom.Selected = false;
                    }
                }
                Check(target != null, "QuickBomForm located target row for unsynced property state check");

                updateBtns.Invoke(qb, null);
                var writeBtn = (Control)writeBtnField.GetValue(qb);
                Check((bool)hasPending.Invoke(qb, new object[] { target }), "QuickBomForm detects checked row with unsynced core defaults/aliases");
                Check(writeBtn.Enabled && writeBtn.Text.Contains("(1)"), "QuickBomForm enables writePropsBtn for unsynced checked row (text=" + writeBtn.Text + ")");

                HashSet<string> ow;
                var writes = WorkbenchRules.CollectPropWrites(target, fields, true, hostSet, true, out ow);
                target.Prop.Committed(writes);
                updateBtns.Invoke(qb, null);
                Check(!(bool)hasPending.Invoke(qb, new object[] { target }), "QuickBomForm clears pending prop state after Committed");
                Check(!writeBtn.Enabled, "QuickBomForm disables writePropsBtn once all properties are synced");

                // 验证「刷新属性」右上角按钮存在，且外部修改 零件名 后 MergeExternalProps 优先显示新值
                Control refreshBtn = FindControlByText(qb, "刷新属性", "刷新属性");
                Check(refreshBtn != null, "QuickBomForm exposes 刷新属性 header button");
                target.PreferredPropKeys = hostSet;
                var extFresh = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                    { "零件名称", "V型块" },
                    { "零件名", "213" },
                    { "图号", "SK26.01-SD-10-001" },
                    { "数量", "18" },
                    { "批次", "第一批" },
                    { "优先等级", "B" },
                    { "加工优先等级", "A" }
                };
                Check(target.MergeExternalProps(extFresh, "PA6G", "苏英治", ""), "QuickBomForm row merges updated CAD properties");
                Check(target.GetPropValue("零件名称") == "213" && target.GetPropValue("优先等级") == "B",
                    "QuickBomForm row displays updated host Property.xml values 213 / B");

                // 验证「标准命名」按钮存在，手动把输出目录改成普通目录后点「标准命名」可一键恢复标准格式并继续随表头联动
                Control stdNameBtn = FindControlByText(qb, "标准命名", "标准命名");
                Check(stdNameBtn != null, "QuickBomForm exposes 标准命名 button next to 浏览…");
                var tbOutField = typeof(QuickBomForm).GetField("tbOutput", BindingFlags.Instance | BindingFlags.NonPublic);
                var tbTitleField = typeof(QuickBomForm).GetField("tbListTitle", BindingFlags.Instance | BindingFlags.NonPublic);
                var tbOut = (TextBox)tbOutField.GetValue(qb);
                var tbTitle = (TextBox)tbTitleField.GetValue(qb);
                tbTitle.Text = "电缆型材架子";
                tbOut.Text = modelDir; // 模拟不小心改成了普通目录，触发 outputManuallyEdited = true
                var restoreMethod = typeof(QuickBomForm).GetMethod("RestoreStandardOutputName", BindingFlags.Instance | BindingFlags.NonPublic);
                restoreMethod.Invoke(qb, null);
                Check(tbOut.Text.StartsWith(modelDir, StringComparison.OrdinalIgnoreCase) && tbOut.Text.Contains("加工件清单（电缆型材架子）"),
                    "RestoreStandardOutputName restores standard output folder format under chosen directory: " + tbOut.Text);
                tbTitle.Text = "垫片";
                Check(tbOut.Text.StartsWith(modelDir, StringComparison.OrdinalIgnoreCase) && tbOut.Text.Contains("加工件清单（垫片）"),
                    "Header edit continues auto-updating output folder name under chosen base directory: " + tbOut.Text);

                // 验证自动静默保存范围：零件(1) / 钣金(4) / 装配(3) 允许自动保存，工程图(2) / null 排除
                Check(PropCardCad.IsAutoSavableOpenDoc(new FakeDocType(1)), "IsAutoSavableOpenDoc accepts PartDocument (1)");
                Check(PropCardCad.IsAutoSavableOpenDoc(new FakeDocType(4)), "IsAutoSavableOpenDoc accepts SheetMetalDocument (4)");
                Check(PropCardCad.IsAutoSavableOpenDoc(new FakeDocType(3)), "IsAutoSavableOpenDoc accepts AssemblyDocument (3)");
                Check(!PropCardCad.IsAutoSavableOpenDoc(new FakeDocType(2)), "IsAutoSavableOpenDoc excludes DraftDocument (2)");
                Check(!PropCardCad.IsAutoSavableOpenDoc(null), "IsAutoSavableOpenDoc rejects null");

                qb.TestForceClose();
            }
        }

        sealed class FakeDocType {
            public int Type { get; private set; }
            public FakeDocType(int type) { Type = type; }
        }

        static Control FindControlByText(Control root, string textA, string textB) {
            if (root == null) return null;
            if (root.Text == textA || root.Text == textB) return root;
            foreach (Control child in root.Controls) {
                Control hit = FindControlByText(child, textA, textB);
                if (hit != null) return hit;
            }
            return null;
        }
    }
}
