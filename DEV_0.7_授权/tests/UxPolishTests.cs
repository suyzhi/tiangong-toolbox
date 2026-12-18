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
                        SilentUiTestHost.ShowSilent(fc);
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

                    SilentUiTestHost.ShowSilent(qb);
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

                // 仅修改「材料」列时必须启用「写入属性」按钮并标记行待写入；CommitMaterial 后恢复禁用
                target.Prop.Material = "#45";
                target.Bom.Material = "#45";
                target.Bom.BaselineMaterial = "#45";
                target.Bom.BaselineMaterialLoaded = true;
                target.SetMaterial("SUS304不锈钢");
                updateBtns.Invoke(qb, null);
                Check((bool)hasPending.Invoke(qb, new object[] { target }), "QuickBomForm detects Material-only edit as pending prop write");
                Check(writeBtn.Enabled && writeBtn.Text.Contains("(1)"), "QuickBomForm enables writePropsBtn for Material-only edit (text=" + writeBtn.Text + ")");
                target.CommitMaterial("SUS304不锈钢");
                updateBtns.Invoke(qb, null);
                Check(!(bool)hasPending.Invoke(qb, new object[] { target }), "QuickBomForm clears pending prop state after CommitMaterial");
                Check(!writeBtn.Enabled, "QuickBomForm disables writePropsBtn once Material is committed");

                // 零件有 MechanicalModeling 材料槽位但槽位为空、仅 Custom["材料"] 非空时，必须启用「写入属性」按钮；显式清空也必须保持启用
                target.Prop.Material = "";
                target.Prop.Original["材料"] = "Q235-B";
                target.Bom.Material = "Q235-B";
                target.Bom.BaselineMaterial = "";
                target.Bom.BaselineMaterialLoaded = true;
                target.Bom.HasMechanicalMaterialSlot = true;
                updateBtns.Invoke(qb, null);
                Check((bool)hasPending.Invoke(qb, new object[] { target }), "QuickBomForm flags empty-MM + Custom 材料 as pending prop write");
                Check(writeBtn.Enabled && writeBtn.Text.Contains("(1)"), "QuickBomForm enables writePropsBtn for empty-MM + Custom 材料");
                target.SetMaterial("");
                updateBtns.Invoke(qb, null);
                Check(target.IsMaterialEdited && (bool)hasPending.Invoke(qb, new object[] { target }) && writeBtn.Enabled,
                    "QuickBomForm keeps writePropsBtn enabled when clearing empty-MM + Custom 材料");
                target.Prop.Original["材料"] = "";
                target.CommitMaterial("");
                updateBtns.Invoke(qb, null);
                Check(!(bool)hasPending.Invoke(qb, new object[] { target }) && !writeBtn.Enabled, "QuickBomForm clears pending state once cleared empty-MM material is committed");
                target.Prop.Material = "";
                target.Prop.Original["材料"] = "Q235-B";
                target.Bom.Material = "Q235-B";
                target.CommitMaterial("Q235-B");
                updateBtns.Invoke(qb, null);
                Check(!(bool)hasPending.Invoke(qb, new object[] { target }) && !writeBtn.Enabled, "QuickBomForm clears pending state once empty-MM material is committed");

                // 读取失败行在补读属性合并后恢复 CanWriteProps 且不产生虚假待写入状态
                target.Prop.Problem = "读属性失败：共享违例";
                target.Bom.ReadProblem = target.Prop.Problem;
                target.Prop.Material = "";
                target.Bom.Material = "";
                target.Bom.BaselineMaterial = "";
                updateBtns.Invoke(qb, null);
                Check(!target.CanWriteProps && !writeBtn.Enabled, "QuickBomForm disables writePropsBtn when row has ReadProblem");
                Check(target.MergeExternalProps(new Dictionary<string, string>(target.Prop.Original, StringComparer.OrdinalIgnoreCase), "Q235-B", true, "", ""),
                    "QuickBomForm row recovers cleanly via MergeExternalProps");
                updateBtns.Invoke(qb, null);
                Check(target.CanWriteProps && target.Prop.Problem == "" && target.Bom.ReadProblem == "" && !writeBtn.Enabled,
                    "QuickBomForm restores CanWriteProps after recovery without false pending write");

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

                // 验证标准属性「作者」脱节（SummaryInformation=admin + 遗留 Custom[作者]=苏英治）触发写入按钮并在 CommitPropWrites 后清除
                target.Prop.StandardOriginal["作者"] = "admin";
                target.Prop.Original["作者"] = "苏英治";
                target.Prop.Original["设计"] = "";
                updateBtns.Invoke(qb, null);
                Check((bool)hasPending.Invoke(qb, new object[] { target }) && writeBtn.Enabled,
                    "QuickBomForm enables writePropsBtn for unsynced SummaryInformation 作者=admin vs Custom 作者=苏英治");
                HashSet<string> owAuthUi;
                var wAuthUi = WorkbenchRules.CollectPropWrites(target, fields, false, hostSet, true, out owAuthUi);
                target.CommitPropWrites(wAuthUi);
                updateBtns.Invoke(qb, null);
                Check(!(bool)hasPending.Invoke(qb, new object[] { target }) && !writeBtn.Enabled,
                    "QuickBomForm clears writePropsBtn after CommitPropWrites syncs 作者 & 设计");

                // 验证已改名文件但 Custom[图号] 仍滞留非编码中文名（如 手柄盒）时自动显示新图号并启用写入按钮
                target.Prop.Original["图号"] = "手柄盒";
                target.Bom.DrawingNo = "SK26.01-SD-10-001";
                updateBtns.Invoke(qb, null);
                Check(target.GetPropValue("图号") == "SK26.01-SD-10-001" && (bool)hasPending.Invoke(qb, new object[] { target }) && writeBtn.Enabled,
                    "QuickBomForm shows company-coded filename and enables writePropsBtn over stale 手柄盒 图号");
                target.CommitPropWrites(new[] { new KeyValuePair<string, string>("图号", "SK26.01-SD-10-001") });
                updateBtns.Invoke(qb, null);
                Check(!writeBtn.Enabled, "QuickBomForm clears stale 图号 pending state after commit");

                // 验证修改八大类（ColCat）同步标记 零件八大类 待写入并启用写入按钮，且 Ctrl+Z 可撤销、Delete 不会误推空撤销步
                target.Prop.Original["零件八大类"] = "1类大焊接件";
                target.Bom.Category = 1;
                target.Bom.CategoryManual = true;
                target.Bom.CategoryReason = "来自属性卡";
                target.SetCategory(6, true);
                updateBtns.Invoke(qb, null);
                Check(target.IsCategoryEdited && (bool)hasPending.Invoke(qb, new object[] { target }) && writeBtn.Enabled,
                    "QuickBomForm enables writePropsBtn when Category changes on part with 零件八大类");

                var applyCellText = typeof(QuickBomForm).GetMethod("ApplyCellText", BindingFlags.Instance | BindingFlags.NonPublic);
                var colCat = (int)typeof(QuickBomForm).GetField("ColCat", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                Check(!(bool)applyCellText.Invoke(qb, new object[] { target, colCat, "" }),
                    "ApplyCellText returns false when clearing ColCat with empty string (prevents bogus undo step)");
                Check((bool)applyCellText.Invoke(qb, new object[] { target, colCat, "8" }) && target.Bom.Category == 8,
                    "ApplyCellText returns true when applying valid category 8 to ColCat");

                // 验证隐藏孪生键「设计」与脱节标准属性「作者」在工具提示文案上准确提示将写入的新值而非旧 admin
                var rebuildGrid = typeof(QuickBomForm).GetMethod("RebuildGrid", BindingFlags.Instance | BindingFlags.NonPublic);
                var gridObj = (DataGridView)typeof(QuickBomForm).GetField("grid", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb);
                var colPropFields = (string[])typeof(QuickBomForm).GetField("colPropFields", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb);
                target.RevertAllEdits();
                target.Prop.Original.Remove("作者");
                target.Prop.StandardOriginal["作者"] = "admin";
                target.Prop.Original["设计"] = "苏英治";
                rebuildGrid.Invoke(qb, null);
                int authCol = -1;
                for (int ci = 0; ci < colPropFields.Length; ci++) if (colPropFields[ci] == "作者") { authCol = ci; break; }
                int targetRowIdx = -1;
                for (int ri = 0; ri < gridObj.Rows.Count; ri++) if (gridObj.Rows[ri].Tag == target) { targetRowIdx = ri; break; }
                Check(authCol >= 0 && targetRowIdx >= 0, "QuickBomForm located target row and 作者 column for tooltip check");
                var mCellEnter = typeof(DataGridView).GetMethod("OnCellMouseEnter", BindingFlags.Instance | BindingFlags.NonPublic);
                var getTip = typeof(DataGridViewCell).GetMethod("GetToolTipText", BindingFlags.Instance | BindingFlags.NonPublic);
                mCellEnter.Invoke(gridObj, new object[] { new DataGridViewCellEventArgs(authCol, targetRowIdx) });
                string authTip = Convert.ToString(getTip.Invoke(gridObj.Rows[targetRowIdx].Cells[authCol], new object[] { targetRowIdx })) ?? "";
                Check(authTip.Contains("苏英治"),
                    "QuickBomForm real hover tooltip on 作者 explains writing 苏英治 from sibling 设计 (got: " + authTip + ")");

                // 验证未勾选行即使存在未同步标准属性也不启用写入按钮、不弹出误导性待写入提示
                target.Bom.Selected = false;
                updateBtns.Invoke(qb, null);
                Check(!(bool)hasPending.Invoke(qb, new object[] { target }) && !writeBtn.Enabled,
                    "QuickBomForm does not enable writePropsBtn for unselected row with unsynced fields");
                mCellEnter.Invoke(gridObj, new object[] { new DataGridViewCellEventArgs(authCol, targetRowIdx) });
                string unselTip = Convert.ToString(getTip.Invoke(gridObj.Rows[targetRowIdx].Cells[authCol], new object[] { targetRowIdx })) ?? "";
                Check(!unselTip.Contains("同步写入"),
                    "QuickBomForm suppresses pending-sync tooltip on unselected row (got: " + unselTip + ")");

                qb.TestForceClose();
            }

            // 验证独立属性卡窗口（PropCardForm）对脱节标准属性（SummaryInformation=admin vs 遗留 Custom=苏英治）直接启用写入按钮且悬停提示生效
            using (var pf = new PropCardForm(null)) {
                var pfRows = (List<PropCardRow>)typeof(PropCardForm).GetField("rows", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pf);
                var pfFields = (List<string>)typeof(PropCardForm).GetField("fields", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pf);
                var pfGrid = (DataGridView)typeof(PropCardForm).GetField("grid", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pf);
                var pfWriteBtn = (Control)typeof(PropCardForm).GetField("write", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pf);
                var pfRebuildCols = typeof(PropCardForm).GetMethod("RebuildColumns", BindingFlags.Instance | BindingFlags.NonPublic);
                var pfRebuild = typeof(PropCardForm).GetMethod("Rebuild", BindingFlags.Instance | BindingFlags.NonPublic);
                var pfUpdate = typeof(PropCardForm).GetMethod("UpdateStatus", BindingFlags.Instance | BindingFlags.NonPublic);
                pfFields.Clear();
                pfFields.Add("零件名");
                pfFields.Add("作者");
                pfRebuildCols.Invoke(pf, null);
                var pr = new PropCardRow { Path = targetModelPath };
                pr.StandardOriginal["作者"] = "admin";
                pr.Original["作者"] = "苏英治";
                pfRows.Add(pr);
                pfRebuild.Invoke(pf, null);
                Check(pfWriteBtn.Enabled, "PropCardForm enables 写入 button immediately for unsynced standard 作者");
                var mCellEnter = typeof(DataGridView).GetMethod("OnCellMouseEnter", BindingFlags.Instance | BindingFlags.NonPublic);
                var getTip = typeof(DataGridViewCell).GetMethod("GetToolTipText", BindingFlags.Instance | BindingFlags.NonPublic);
                int pfAuthCol = -1;
                for (int ci = 0; ci < pfGrid.Columns.Count; ci++) if (string.Equals(Convert.ToString(pfGrid.Columns[ci].Tag), "作者", StringComparison.Ordinal)) { pfAuthCol = ci; break; }
                Check(pfAuthCol >= 0 && pfGrid.Rows.Count == 1, "PropCardForm built 作者 column and row for hover tooltip test");
                mCellEnter.Invoke(pfGrid, new object[] { new DataGridViewCellEventArgs(pfAuthCol, 0) });
                string pfTip = Convert.ToString(getTip.Invoke(pfGrid.Rows[0].Cells[pfAuthCol], new object[] { 0 })) ?? "";
                Check(pfTip.Contains("admin") && pfTip.Contains("苏英治"),
                    "PropCardForm real hover tooltip explains unsynced admin vs 苏英治 (got: " + pfTip + ")");
                HashSet<string> pfOw;
                var pfWrites = pr.Writes(pfFields, false, true, out pfOw);
                pr.Committed(pfWrites, pfOw);
                pfUpdate.Invoke(pf, null);
                Check(!pfWriteBtn.Enabled, "PropCardForm disables 写入 button once unsynced standard 作者 is committed");

                // Round 2 回归：独立属性卡检测 Custom["设计"]="admin" vs StandardOriginal["作者"]="苏英治"、反向脱节、以及 版本号1 ↔ 版本号 脱节
                pfRows.Clear();
                var prGenDesign = new PropCardRow { Path = targetModelPath };
                prGenDesign.StandardOriginal["作者"] = "苏英治";
                prGenDesign.Original["设计"] = "admin";
                pfRows.Add(prGenDesign);
                pfRebuild.Invoke(pf, null);
                Check(pfWriteBtn.Enabled, "PropCardForm enables 写入 button when Custom[设计]=admin lags behind StandardOriginal[作者]=苏英治");
                mCellEnter.Invoke(pfGrid, new object[] { new DataGridViewCellEventArgs(pfAuthCol, 0) });
                string pfGenTip = Convert.ToString(getTip.Invoke(pfGrid.Rows[0].Cells[pfAuthCol], new object[] { 0 })) ?? "";
                Check(pfGenTip.Contains("设计") && pfGenTip.Contains("admin") && pfGenTip.Contains("苏英治"),
                    "PropCardForm tooltip explains syncing hidden 设计=admin -> 苏英治 (got: " + pfGenTip + ")");
                HashSet<string> pfGenOw;
                var pfGenWrites = prGenDesign.Writes(pfFields, false, true, out pfGenOw);
                prGenDesign.Committed(pfGenWrites, pfGenOw);
                pfUpdate.Invoke(pf, null);
                Check(!pfWriteBtn.Enabled && prGenDesign.Original["设计"] == "苏英治",
                    "PropCardForm commits hidden 设计=苏英治 and clears pending state");

                pfRows.Clear();
                var prRev = new PropCardRow { Path = targetModelPath };
                prRev.StandardOriginal["版本号"] = "";
                prRev.Original["版本号1"] = "B";
                pfRows.Add(prRev);
                pfRebuild.Invoke(pf, null);
                Check(pfWriteBtn.Enabled, "PropCardForm enables 写入 button when Custom[版本号1]=B lags behind StandardOriginal[版本号]");
                HashSet<string> pfRevOw;
                var pfRevWrites = prRev.Writes(pfFields, false, true, out pfRevOw);
                prRev.Committed(pfRevWrites, pfRevOw);
                pfUpdate.Invoke(pf, null);
                Check(!pfWriteBtn.Enabled && prRev.StandardOriginal["版本号"] == "B",
                    "PropCardForm repairs StandardOriginal[版本号]=B from Custom[版本号1]");

                // Round 2 回归：独立属性卡在单元格编辑态中切换左侧状态导航（shell.Rail）须先 EndEdit，不丢失刚输入的值
                SilentUiTestHost.ShowSilent(pf);
                int pfPartCol = -1;
                for (int ci = 0; ci < pfGrid.Columns.Count; ci++) if (string.Equals(Convert.ToString(pfGrid.Columns[ci].Tag), "零件名", StringComparison.Ordinal)) { pfPartCol = ci; break; }
                Check(pfPartCol >= 0, "PropCardForm located 零件名 column for rail-switch EndEdit test");
                pfGrid.CurrentCell = pfGrid.Rows[0].Cells[pfPartCol];
                pfGrid.BeginEdit(true);
                Check(pfGrid.IsCurrentCellInEditMode, "PropCardForm entered cell edit mode");
                var editTb = pfGrid.EditingControl as TextBox;
                Check(editTb != null, "PropCardForm EditingControl is TextBox");
                editTb.Text = "切筛选不丢输入";
                var pfShell = (WizardShell)typeof(PropCardForm).GetField("shell", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pf);
                var mRailClick = typeof(StepRail).GetMethod("OnMouseClick", BindingFlags.Instance | BindingFlags.NonPublic);
                int clickY = pfShell.Rail.ItemHeight + Ui.S(2) + pfShell.Rail.ItemHeight / 2;
                mRailClick.Invoke(pfShell.Rail, new object[] { new MouseEventArgs(MouseButtons.Left, 1, 12, clickY, 0) });
                Check(pfShell.Rail.Selected == 1 && !pfGrid.IsCurrentCellInEditMode && prRev.Value("零件名") == "切筛选不丢输入" && prRev.Dirty,
                    "PropCardForm rail switch commits active cell edit instead of losing text");
                prRev.Edited.Clear();
                pf.Close();
            }

            // Round 2 回归：QuickBomForm 添加文件与拖入文件时，若项目号已填但输出目录为空，自动补全默认输出目录；若已有手动目录则保留
            VerifyQuickBomAddAndDropOutputAutoFill(modelDir);

            // Round 3 回归：BatchRenameForm 编辑态下切筛选 / 勾跟随 / 关闭确认均先 EndEdit 不丢输入；PropCardForm 切标准属性别名列保留编辑
            VerifyBatchRenameEndEditAndAliasColumnKeep(targetModelPath);

            // 验证 BomCad.Export 输出目录等于源目录时跳过自复制，绝不截断/损坏源模型与工程图
            VerifyBomCadSelfOverwriteGuard();

            VerifyQuickBomMemoryAndCodeRequestSelection(modelDir);
            VerifyLineupExportPanelHiddenRefresh();
            VerifyDrawingOptionsForwardingAndBatchFilter();
        }

        static void VerifyQuickBomAddAndDropOutputAutoFill(string modelDir) {
            var sampleFiles = Directory.GetFiles(modelDir, "*.par");
            if (sampleFiles.Length == 0) sampleFiles = Directory.GetFiles(modelDir, "*.psm");
            Check(sampleFiles.Length >= 1, "found sample model file in modelDir for QuickBom Add/Drop test");

            // 1. AddFiles 路径：tbProjectCode 非空且 tbOutput / tbListTitle 为空 -> 自动填出默认输出目录并推断清单名称
            using (var qb = new QuickBomForm(null)) {
                var tbProj = (TextBox)typeof(QuickBomForm).GetField("tbProjectCode", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb);
                var tbOut = (TextBox)typeof(QuickBomForm).GetField("tbOutput", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb);
                var tbTitle = (TextBox)typeof(QuickBomForm).GetField("tbListTitle", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb);
                tbProj.Text = "SK26.01";
                tbTitle.Text = "";
                tbOut.Text = "";
                Check(string.IsNullOrWhiteSpace(tbOut.Text), "precondition: tbOutput is blank while tbProjectCode=SK26.01");
                int added = qb.TestAppendFiles(sampleFiles[0]);
                string expectedDirName = Path.GetFileName(modelDir.TrimEnd('\\', '/'));
                Check(added == 1 && !string.IsNullOrWhiteSpace(tbOut.Text) && tbOut.Text.Contains("SK26.01"),
                    "QuickBomForm AddFiles populates blank tbOutput when tbProjectCode is already filled (got: " + tbOut.Text + ")");
                Check(string.Equals(tbTitle.Text.Trim(), expectedDirName, StringComparison.OrdinalIgnoreCase) && tbOut.Text.Contains(expectedDirName),
                    "QuickBomForm AddFiles infers blank tbListTitle from source folder when tbProjectCode is pre-filled (title=" + tbTitle.Text + ", out=" + tbOut.Text + ")");

                // 已有手动自定义输出目录后再追加其他文件：保留手动目录不被覆盖
                string customDir = Path.Combine(modelDir, "用户手动输出目录");
                tbOut.Text = customDir;
                if (sampleFiles.Length >= 2) {
                    qb.TestAppendFiles(sampleFiles[1]);
                    Check(tbOut.Text == customDir, "QuickBomForm AddFiles preserves non-empty manual tbOutput");
                }
                qb.TestForceClose();
            }

            // 2. DragDrop 路径：tbProjectCode 非空且 tbOutput 为空 -> 拖入文件同样自动补全输出目录
            using (var qb2 = new QuickBomForm(null)) {
                var tbProj = (TextBox)typeof(QuickBomForm).GetField("tbProjectCode", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb2);
                var tbOut = (TextBox)typeof(QuickBomForm).GetField("tbOutput", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb2);
                tbProj.Text = "SK26.01";
                tbOut.Text = "";
                qb2.TestSimulateDragDrop(sampleFiles[0]);
                Check(!string.IsNullOrWhiteSpace(tbOut.Text) && tbOut.Text.Contains("SK26.01"),
                    "QuickBomForm DragDrop populates blank tbOutput when tbProjectCode is already filled (got: " + tbOut.Text + ")");
                qb2.TestForceClose();
            }
        }

        static void VerifyBatchRenameEndEditAndAliasColumnKeep(string targetModelPath) {
            // 1. BatchRenameForm：编辑态下切左侧筛选（shell.Rail）与切换跟随复选框须先 EndEdit 不丢失刚输入的新文件名
            using (var br = new BatchRenameForm(null)) {
                var brRows = (List<RenameRow>)typeof(BatchRenameForm).GetField("rows", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(br);
                var brGrid = (DataGridView)typeof(BatchRenameForm).GetField("grid", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(br);
                var brShell = (WizardShell)typeof(BatchRenameForm).GetField("shell", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(br);
                var brFollow = (CheckBox)typeof(BatchRenameForm).GetField("follow", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(br);
                var brQuiet = typeof(BatchRenameForm).GetField("quiet", BindingFlags.Instance | BindingFlags.NonPublic);
                var brAddPaths = typeof(BatchRenameForm).GetMethod("AddPaths", BindingFlags.Instance | BindingFlags.NonPublic);
                brQuiet.SetValue(br, true);
                brAddPaths.Invoke(br, new object[] { new List<string> { targetModelPath } });
                SilentUiTestHost.ShowSilent(br);
                Application.DoEvents();
                Check(brRows.Count >= 1 && brGrid.Rows.Count >= 1, "BatchRenameForm loaded target file for EndEdit test");

                brGrid.CurrentCell = brGrid.Rows[0].Cells[2];
                brGrid.BeginEdit(true);
                Check(brGrid.IsCurrentCellInEditMode, "BatchRenameForm entered cell edit mode on NewBase column");
                var editTb = brGrid.EditingControl as TextBox;
                Check(editTb != null, "BatchRenameForm EditingControl is TextBox");
                editTb.Text = "SK26.01-BR-RAIL-001";
                var mRailClick = typeof(StepRail).GetMethod("OnMouseClick", BindingFlags.Instance | BindingFlags.NonPublic);
                int clickY = brShell.Rail.ItemHeight + Ui.S(2) + brShell.Rail.ItemHeight / 2;
                mRailClick.Invoke(brShell.Rail, new object[] { new MouseEventArgs(MouseButtons.Left, 1, 12, clickY, 0) });
                Check(brShell.Rail.Selected == 1 && !brGrid.IsCurrentCellInEditMode && brRows[0].NewBase == "SK26.01-BR-RAIL-001" && brRows[0].Changed,
                    "BatchRenameForm rail switch commits active cell edit instead of losing new filename");

                // 再次进入编辑态并切换「跟随改名」复选框，确认也不丢失新输入
                brGrid.CurrentCell = brGrid.Rows[0].Cells[2];
                brGrid.BeginEdit(true);
                var editTb2 = brGrid.EditingControl as TextBox;
                Check(editTb2 != null, "BatchRenameForm re-entered cell edit mode");
                editTb2.Text = "SK26.01-BR-FOLLOW-002";
                brFollow.Checked = !brFollow.Checked;
                Check(!brGrid.IsCurrentCellInEditMode && brRows[0].NewBase == "SK26.01-BR-FOLLOW-002",
                    "BatchRenameForm follow checkbox toggle commits active cell edit instead of losing new filename");

                brRows[0].Revert();
                br.Close();
            }

            // 2. PropCardForm.ColumnSetContainsKey：标准属性别名列切换（Author ↔ 作者、Revision ↔ 版本号）视为同一列不误丢编辑
            var mColKeep = typeof(PropCardForm).GetMethod("ColumnSetContainsKey", BindingFlags.Static | BindingFlags.NonPublic);
            Check(mColKeep != null, "PropCardForm exposes ColumnSetContainsKey helper");
            Check((bool)mColKeep.Invoke(null, new object[] { new List<string> { "零件名", "作者", "版本号" }, "Author" })
                && (bool)mColKeep.Invoke(null, new object[] { new List<string> { "零件名", "Author", "Revision" }, "作者" })
                && (bool)mColKeep.Invoke(null, new object[] { new List<string> { "零件名", "作者", "版本号" }, "Revision" })
                && !(bool)mColKeep.Invoke(null, new object[] { new List<string> { "零件名", "版本号" }, "Author" }),
                "PropCardForm ColumnSetContainsKey preserves edited standard property across Chinese/English alias column switches");
        }

        static void VerifyBomCadSelfOverwriteGuard() {
            string tmpDir = Path.Combine(Path.GetTempPath(), "tg-ux-selfcopy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                string srcPar = Path.Combine(tmpDir, "SK26.01-SELF-001.par");
                string srcDft = Path.Combine(tmpDir, "SK26.01-SELF-001.dft");
                File.WriteAllText(srcPar, "PAR-ORIGINAL-CONTENT", Encoding.UTF8);
                File.WriteAllText(srcDft, "DFT-ORIGINAL-CONTENT", Encoding.UTF8);

                var item = new BomItem {
                    Selected = true,
                    ModelPath = srcPar,
                    DraftPath = srcDft,
                    DrawingNo = "SK26.01-SELF-001",
                    PartName = "测试自保护件",
                    Material = "Q235-B",
                    Quantity = 1,
                    Category = 4
                };
                var opt = new BomOptions {
                    OutputFolder = tmpDir,
                    OverwriteExisting = true,
                    IncludeProcessingList = false,
                    IncludeCodeRequest = false,
                    IncludeNative3d = true,
                    IncludeDraft = true,
                    IncludeDwg = false,
                    IncludeJpg = false,
                    IncludePdf = false,
                    IncludeStep = false
                };
                var sum = new BomCad(null).Export(new BomHeader { ProjectCode = "SK26.01" }, new[] { item }, opt, null, null, () => false);
                Check(sum.Errors.Count == 0 && sum.FilesSkipped >= 2 && sum.Warnings.Count >= 2,
                    "BomCad.Export skips self-copy when OutputFolder==sourceDir with warnings (skipped=" + sum.FilesSkipped + ", warn=" + sum.Warnings.Count + ")");
                Check(File.ReadAllText(srcPar, Encoding.UTF8) == "PAR-ORIGINAL-CONTENT"
                    && File.ReadAllText(srcDft, Encoding.UTF8) == "DFT-ORIGINAL-CONTENT",
                    "BomCad.Export preserves original source .par and .dft content intact on same-dir export");
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        static void VerifyDrawingOptionsForwardingAndBatchFilter() {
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
                    if (File.Exists(choicesPath)) File.Delete(choicesPath);
                    SettingsFile.ClearUnreadable(choicesPath);
                }
                TianGongCadSuite.Licensing.LicenseTestHooks.GateOverride = -1;

                Choices.Set("drawing.template", @"C:\saved\A4-Custom.dft");
                Choices.Set("drawing.dimstyle", "A3-国标-水平");
                Choices.Set("drawing.autobreak", "0");
                Choices.Set("drawing.autoholetable", "0");
                Choices.Set("drawing.automultisheet", "0");
                Choices.Set("drawing.tol.pin", "0");
                Choices.Set("drawing.tol.bearing", "0");
                Choices.Set("drawing.tol.rail", "0");
                Choices.Set("drawing.tol.gdt", "0");
                Choices.Set("drawing.tol.rough", "0");
                Choices.Set("drawing.autotechreq", "0");
                Choices.Set("drawing.stdaudit", "0");
                Choices.Set("drawing.exportpdf", "1");
                Choices.Set("drawing.exportsheetdxf", "1");

                var loaded = DrawingOptions.LoadFromChoices(@"C:\custom\A3-SK.dft");
                Check(loaded.TemplatePath == @"C:\custom\A3-SK.dft"
                    && loaded.DimensionStyle == "A3-国标-水平"
                    && !loaded.AutoBreakView
                    && !loaded.AutoHoleTable
                    && !loaded.AutoDetailView
                    && !loaded.AutoMultiSheet
                    && !loaded.TolPinHoles
                    && !loaded.TolBearings
                    && !loaded.TolGuideRails
                    && !loaded.TolDatumsAndGdt
                    && !loaded.TolRoughness
                    && !loaded.AutoTechRequirements
                    && !loaded.StandardsAudit
                    && loaded.ExportSameDirPdf
                    && loaded.ExportSheetMetalDxf,
                    "DrawingOptions.LoadFromChoices forwards all persisted Wave2/Wave3/Wave4 flags to QuickBomForm");

                var loadedSavedTpl = DrawingOptions.LoadFromChoices();
                Check(loadedSavedTpl.TemplatePath == @"C:\saved\A4-Custom.dft",
                    "DrawingOptions.LoadFromChoices uses persisted drawing.template when no override is supplied");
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

            string tmpDir = Path.Combine(Path.GetTempPath(), "tg-ux-dwgbatch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                string fAsm = Path.Combine(tmpDir, "SK26.01-SD-15-009.asm");
                string fSub1 = Path.Combine(tmpDir, "SK26.01-SD-15-009-1.par");
                string fSub2 = Path.Combine(tmpDir, "SK26.01-SD-15-009_2.par");
                string fPart = Path.Combine(tmpDir, "SK26.01-SD-15-014.par");
                string fFrame = Path.Combine(tmpDir, "框架_1.asm");
                foreach (var fp in new[] { fAsm, fSub1, fSub2, fPart, fFrame }) File.WriteAllText(fp, "");

                using (var df = new DrawingForm(null)) {
                    int added = df.TestAddFiles(new[] { fAsm, fSub1, fSub2, fPart }, false);
                    Check(added == 4 && df.TestVisibleCount == 4 && df.TestCheckedCount == 2,
                        "DrawingForm folder/batch add checks weldment .asm + independent part (2) and unchecks internal weld sub-pieces (got checked=" + df.TestCheckedCount + ")");
                }

                // 分批拖入子目录零件后再拖入父焊件 .asm（无视添加先后顺序，自动回溯取消焊件拆分下料子件，同时保留用户显式添加项）
                string subDir = Path.Combine(tmpDir, "sub");
                Directory.CreateDirectory(subDir);
                string fSubDirPart = Path.Combine(subDir, "SK26.01-SD-15-025-1.par");
                string fExplicit = Path.Combine(subDir, "客户特指件.par");
                string fAsm025 = Path.Combine(tmpDir, "SK26.01-SD-15-025.asm");
                foreach (var fp in new[] { fSubDirPart, fExplicit, fAsm025 }) File.WriteAllText(fp, "");
                using (var df2 = new DrawingForm(null)) {
                    df2.TestAddFiles(new[] { fExplicit }, true);
                    df2.TestAddFiles(new[] { fSubDirPart, fPart }, false);
                    Check(df2.TestCheckedCount == 3, "before parent weldment .asm arrives, sub-piece is tentatively checked");
                    df2.TestAddFiles(new[] { fAsm025 }, false);
                    Check(df2.TestVisibleCount == 4 && df2.TestCheckedCount == 3,
                        "after parent weldment 025.asm is appended, 025-1.par is unchecked while explicit item + 025.asm + 014.par (3) stay checked (got " + df2.TestCheckedCount + ")");
                }
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        static void VerifyLineupExportPanelHiddenRefresh() {
            string tmp = Path.Combine(Path.GetTempPath(), "tg-ux-lineup-src-" + Guid.NewGuid().ToString("N") + ".xlsx");
            File.WriteAllText(tmp, "dummy");
            try {
                var p = new LineupProject {
                    SourceWorkbookPath = tmp,
                    LastEmbedBatch = new LineupEmbedBatch {
                        WorkbookPath = tmp, SheetName = "LineUP第三版_CAD",
                        BatchTag = "TG_CAD_TEST_01", StartRow = 1, EndRow = 41
                    }
                };
                p.CadPages.Add(new LineupCadPage { Name = "总图" });
                using (var panel = new LineupExportPanel(
                    () => p,
                    (next, msg) => { },
                    id => { },
                    () => { },
                    () => { },
                    () => { },
                    () => { },
                    o => { },
                    o => { },
                    o => { })) {
                    // 面板隐藏时刷新（模拟切换步骤②→步骤③时先刷新再置 Visible=true）
                    panel.Visible = false;
                    panel.RefreshFromProject();
                    var lbl = (Label)typeof(LineupExportPanel).GetField("sourceLabel", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(panel);
                    var rb = (Button)typeof(LineupExportPanel).GetField("btnRollbackSource", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(panel);
                    Check(lbl != null && lbl.Text.Contains(Path.GetFileName(tmp)),
                        "LineupExportPanel populates sourceLabel even while parent panel is hidden");
                    // Show in a dummy container to verify btnRollbackSource was actually toggled visible
                    using (var host = new Form { Width = 900, Height = 650 }) {
                        host.Controls.Add(panel);
                        panel.Visible = true;
                        SilentUiTestHost.ShowSilent(host);
                        Check(rb != null && rb.Visible, "LineupExportPanel shows btnRollbackSource after hidden-parent refresh");
                        host.Close();
                    }
                }
            } finally {
                try { File.Delete(tmp); } catch { }
            }
        }

        static void VerifyQuickBomMemoryAndCodeRequestSelection(string modelDir) {
            string memDir = Path.Combine(Path.GetTempPath(), "tg-ux-mem-" + Guid.NewGuid().ToString("N"));
            string customBase = Path.Combine(memDir, "定制交付位置");
            string otherModelDir = Path.Combine(memDir, "其他装配目录");
            string memStorePath = Path.Combine(memDir, "quickbom-memory.tsv");
            Directory.CreateDirectory(customBase);
            Directory.CreateDirectory(otherModelDir);
            File.WriteAllText(Path.Combine(otherModelDir, "SK99.01-ZZ-01-001.par"), "");
            File.WriteAllText(Path.Combine(otherModelDir, "SK99.01-ZZ-01-001.dft"), "");

            try {
                // 会话 1：加载 modelDir，修改表头字段、交期、输出目录、取消某行「编码申请」、手改八大类与备注，然后关闭窗口
                using (var qb1 = new QuickBomForm(null)) {
                    qb1.MemoryStorePathOverride = memStorePath;
                    qb1.LoadFolder(modelDir, true);

                    var grid = (DataGridView)typeof(QuickBomForm).GetField("grid", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb1);
                    var chkCodeReq = (CheckBox)typeof(QuickBomForm).GetField("chkCodeReq", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb1);
                    var colCodeReq = (int)typeof(QuickBomForm).GetField("ColCodeReq", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                    var rows = (List<WorkbenchRow>)typeof(QuickBomForm).GetField("rows", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb1);

                    // 勾选「同时生成编码申请表」后，「编码申请」列在属性视图/清单视图均立即可见；取消勾选则隐藏
                    qb1.TestSwitchCols(2);
                    chkCodeReq.Checked = false;
                    Check(!grid.Columns[colCodeReq].Visible, "ColCodeReq hidden when chkCodeReq is unchecked");
                    chkCodeReq.Checked = true;
                    Check(grid.Columns[colCodeReq].Visible, "ColCodeReq visible in 属性 view when chkCodeReq is checked");
                    qb1.TestSwitchCols(3);
                    Check(grid.Columns[colCodeReq].Visible, "ColCodeReq visible in 清单 view when chkCodeReq is checked");

                    // 把第一个勾选零件排除出编码申请（模拟库内标准件），同时验证计数文案与 Ctrl+Z 撤销
                    var selectedRows = new List<WorkbenchRow>();
                    foreach (var r in rows) if (r.Bom.Selected) selectedRows.Add(r);
                    Check(selectedRows.Count >= 2, "Test folder has at least 2 selected parts for code request check");

                    var tbCustomer = (TextBox)typeof(QuickBomForm).GetField("tbCustomer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb1);
                    var tbStation = (TextBox)typeof(QuickBomForm).GetField("tbStationNo", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb1);
                    var tbSeq = (TextBox)typeof(QuickBomForm).GetField("tbSeqNo", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb1);
                    var tbTitle = (TextBox)typeof(QuickBomForm).GetField("tbListTitle", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb1);
                    var tbEng = (TextBox)typeof(QuickBomForm).GetField("tbEngineer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb1);
                    var dpDelivery = (DateTimePicker)typeof(QuickBomForm).GetField("dpDelivery", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb1);
                    var tbOut = (TextBox)typeof(QuickBomForm).GetField("tbOutput", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb1);
                    var restoreMethod = typeof(QuickBomForm).GetMethod("RestoreStandardOutputName", BindingFlags.Instance | BindingFlags.NonPublic);
                    var refreshMethod = typeof(QuickBomForm).GetMethod("RefreshAllVisibleRowsInPlace", BindingFlags.Instance | BindingFlags.NonPublic);
                    var saveMemMethod = typeof(QuickBomForm).GetMethod("SaveCurrentSourceMemory", BindingFlags.Instance | BindingFlags.NonPublic);

                    tbCustomer.Text = "丰田雷克萨斯";
                    tbStation.Text = "C10";
                    tbSeq.Text = "05";
                    tbTitle.Text = "线缆架子";
                    tbEng.Text = "苏英治";
                    dpDelivery.Value = new DateTime(2026, 12, 28);
                    tbOut.Text = customBase;
                    restoreMethod.Invoke(qb1, null);

                    selectedRows[0].Bom.IncludeInCodeRequest = false;
                    selectedRows[0].Bom.Remark = "库内标准件不申编码";
                    selectedRows[1].Bom.Category = 8;
                    selectedRows[1].Bom.CategoryManual = true;
                    refreshMethod.Invoke(qb1, null);
                    Check(chkCodeReq.Text.Contains((selectedRows.Count - 1) + "/" + selectedRows.Count),
                        "chkCodeReq displays live code-request count (" + chkCodeReq.Text + ")");

                    // 同时验证 BomCad.Export 生成的加工件清单采用 加工件清单（线缆架子） 命名，且编码申请表只包含勾选申请的零件
                    string expDir = Path.Combine(memDir, "export_check");
                    var header = new BomHeader {
                        Customer = tbCustomer.Text, ProjectCode = "SK26.01", StationNo = tbStation.Text,
                        SequenceNo = tbSeq.Text, ListTitle = tbTitle.Text, EngineerName = tbEng.Text,
                        IssueDate = new DateTime(2026, 12, 10), DeliveryDate = dpDelivery.Value
                    };
                    var expOpt = new BomOptions {
                        OutputFolder = expDir, IncludeProcessingList = true, IncludeCodeRequest = true,
                        IncludeNative3d = false, IncludeDraft = false, IncludeDwg = false, IncludeJpg = false, IncludePdf = false, IncludeStep = false
                    };
                    var bomList = new List<BomItem>();
                    foreach (var r in selectedRows) bomList.Add(r.Bom);
                    var sum = new BomCad(null).Export(header, bomList, expOpt, null, null, () => false);
                    Check(Path.GetFileName(sum.ListXlsxPath) == "SK26.01-C10-05-加工件清单（线缆架子）-苏英治-20261210.xlsx",
                        "Exported processing list uses 加工件清单（XXX） naming: " + Path.GetFileName(sum.ListXlsxPath));
                    Check(sum.CodeRequestItemsCount == selectedRows.Count - 1 && File.Exists(sum.CodeXlsxPath),
                        "Exported code request count excludes unchecked part (" + sum.CodeRequestItemsCount + ")");
                    using (var z = System.IO.Compression.ZipFile.OpenRead(sum.CodeXlsxPath))
                    using (var sr = new StreamReader(z.GetEntry("xl/sharedStrings.xml").Open(), Encoding.UTF8)) {
                        string sst = sr.ReadToEnd();
                        Check(!sst.Contains(selectedRows[0].Bom.DrawingNo), "CodeRequest excludes unchecked standard part " + selectedRows[0].Bom.DrawingNo);
                        Check(sst.Contains(selectedRows[1].Bom.DrawingNo), "CodeRequest includes checked part " + selectedRows[1].Bom.DrawingNo);
                    }

                    saveMemMethod.Invoke(qb1, null);
                    qb1.TestForceClose();
                }

                // 会话 2：重新打开同一个 modelDir，验证表头、交期、输出父目录、以及行内不申编码/备注/手动八大类全部自动恢复；
                // 再切到另一个 otherModelDir，验证不会把 modelDir 的输出目录和表头污染到其他装配！
                using (var qb2 = new QuickBomForm(null)) {
                    qb2.MemoryStorePathOverride = memStorePath;
                    qb2.LoadFolder(modelDir, true);

                    var tbCustomer = (TextBox)typeof(QuickBomForm).GetField("tbCustomer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb2);
                    var tbStation = (TextBox)typeof(QuickBomForm).GetField("tbStationNo", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb2);
                    var tbSeq = (TextBox)typeof(QuickBomForm).GetField("tbSeqNo", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb2);
                    var tbTitle = (TextBox)typeof(QuickBomForm).GetField("tbListTitle", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb2);
                    var tbEng = (TextBox)typeof(QuickBomForm).GetField("tbEngineer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb2);
                    var dpDelivery = (DateTimePicker)typeof(QuickBomForm).GetField("dpDelivery", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb2);
                    var tbOut = (TextBox)typeof(QuickBomForm).GetField("tbOutput", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb2);
                    var rows = (List<WorkbenchRow>)typeof(QuickBomForm).GetField("rows", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(qb2);

                    Check(tbCustomer.Text == "丰田雷克萨斯" && tbStation.Text == "C10" && tbSeq.Text == "05"
                        && tbTitle.Text == "线缆架子" && tbEng.Text == "苏英治"
                        && dpDelivery.Value.Date == new DateTime(2026, 12, 28),
                        "QuickBomForm restores remembered header fields and delivery date on reopening same source");
                    Check(tbOut.Text.StartsWith(customBase, StringComparison.OrdinalIgnoreCase) && tbOut.Text.Contains("加工件清单（线缆架子）"),
                        "QuickBomForm restores remembered output base directory with standard naming: " + tbOut.Text);

                    bool sawExcluded = false, sawManualCat8 = false;
                    foreach (var r in rows) {
                        if (r.Bom.Selected && !r.Bom.IncludeInCodeRequest && r.Bom.Remark == "库内标准件不申编码") sawExcluded = true;
                        if (r.Bom.Selected && r.Bom.Category == 8 && r.Bom.CategoryManual) sawManualCat8 = true;
                    }
                    Check(sawExcluded && sawManualCat8, "QuickBomForm restores per-row IncludeInCodeRequest, Remark, and manual Category");

                    // 切换到全新的其他目录，不能泄漏上一个目录的定制输出位置与清单名称
                    qb2.LoadFolder(otherModelDir, true);
                    Check(!tbOut.Text.StartsWith(customBase, StringComparison.OrdinalIgnoreCase) && tbTitle.Text != "线缆架子",
                        "Switching to a brand-new folder does not leak previous assembly memory: " + tbOut.Text);

                    qb2.TestForceClose();
                }
            } finally {
                try { Directory.Delete(memDir, true); } catch { }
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
