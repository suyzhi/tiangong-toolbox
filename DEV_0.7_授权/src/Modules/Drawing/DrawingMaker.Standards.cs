using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using A=SolidEdgeAssembly;
using D=SolidEdgeDraft;
using F=SolidEdgeFramework;
using P=SolidEdgePart;
using S=SolidEdgeFrameworkSupport;

namespace TianGongCadSuite {
    // Wave 4 绘图规范落地与工艺/图面交付自查（部分类）：
    //   1. 按零件工艺大类替换/生成无脏数据的「技术要求」（薄板 t≤2mm 去 C1、焊接件附气保焊与去应力、非金属明注表面处理无）；
    //   2. 焊接骨架/焊件自动避让插入标准「焊高对照表」（3→2 / 4–5→3 / 6–9→4 / 10–14→5 / 15–25→6）；
    //   3. 盲螺纹退刀余量、铝件有效旋合深、厚板刨槽红线、材料×热处理×表面处理自洽、-A/-G 变更返修与纸面内文字门禁审计；
    //   4. 钣金件同步导出 1:1 纯展开轮廓 DXF（同名同目录）。
    public static partial class DrawingMaker {
        // 计算一组孔圆之间的最大中心跨距（毫米，用于 >1500mm 超长底板定位销公差门控）
        static double GroupMaxSpanMm(IEnumerable<DwgEdge> circles){
            if (circles == null) return 0;
            var list = circles.Where(c => c != null && c.Kind == DwgKind.Circle).ToList();
            if (list.Count < 2) return 0;
            double maxD2 = 0;
            for (int i = 0; i < list.Count; i++) {
                for (int j = i + 1; j < list.Count; j++) {
                    double dx = list[i].Cx - list[j].Cx;
                    double dy = list[i].Cy - list[j].Cy;
                    double d2 = dx * dx + dy * dy;
                    if (d2 > maxD2) maxD2 = d2;
                }
            }
            return Math.Sqrt(maxD2) * 1000.0;
        }

        // 1. 按零件工艺大类自动替换/生成「技术要求」：
        // 在左下角技术要求专属区（A4: x∈[8,95]mm, y∈[6.5,41.5]mm；A3: x∈[11,212]mm, y∈[6.5,41.5]mm）创建带自动换行的 TextBox，
        // 闭环校核实际渲染外框不越底边、不侵入右侧标题栏（A4 x≥97mm / A3 x≥219mm），成功后再删除模板自带含脏词的旧 TechnicalRequirements。
        static void ApplyTechRequirements(D.DraftDocument dft, D.Sheet sheet1, SheetZones zones, ModelFacts facts,
            string modelPath, DrawingRevisionInfo rev, bool hasPrecisionFit, bool hasMachinedDatumOnWeld,
            DrawingOptions opt, DrawingOutcome o, bool isAssembly, bool hasEngraving = true){
            if (opt == null || !opt.AutoTechRequirements || dft == null || sheet1 == null) return;
            try {
                try { dft.Activate(); sheet1.Activate(); } catch { }
                string stem = Path.GetFileNameWithoutExtension(modelPath ?? "");
                DrawingProcessCategory cat = isAssembly ? DrawingProcessCategory.Assembly
                    : (facts != null ? facts.ProcessCategory : DrawingProcessCategory.MachinedSmall);
                DrawingMaterialFamily mat = isAssembly ? DrawingMaterialFamily.Unknown
                    : (facts != null ? facts.MaterialFamily : DrawingMaterialFamily.Unknown);
                DrawingMeta meta = facts != null ? facts.ToMeta(stem) : new DrawingMeta { FileStem = stem };
                string sheetSize = zones != null ? zones.Name : "A4";
                double minThickMm = 0;
                if (facts != null) {
                    minThickMm = facts.SheetThicknessMm > 0.05
                        ? facts.SheetThicknessMm
                        : Math.Min(facts.Size[0], Math.Min(facts.Size[1], facts.Size[2])) * 1000.0;
                }

                var numberedLines = DrawingStandardsRules.BuildTechRequirements(
                    cat, mat, meta, sheetSize, minThickMm, hasPrecisionFit, hasMachinedDatumOnWeld, rev, !isAssembly && hasEngraving);
                if (numberedLines.Count == 0) return;

                string blockText = DrawingStandardsRules.FormatTechRequirementsBlock(numberedLines);
                bool isA4 = string.Equals(sheetSize, "A4", StringComparison.OrdinalIgnoreCase);
                double sw = zones != null ? zones.Width : (isA4 ? 0.297 : 0.420);
                double boxX = isA4 ? 0.008 : 0.011;
                double boxYTop = 0.0415;
                double boxYMin = 0.0065;
                double boxW = isA4 ? 0.085 : Math.Min(0.198, Math.Max(0.110, sw * 0.47));

                var oldTrs = new List<S.TechnicalRequirement>();
                try {
                    var trs = (S.TechnicalRequirements)sheet1.TechnicalRequirements;
                    for (int i = 1; i <= trs.Count; i++) {
                        try { oldTrs.Add(trs.Item(i)); } catch { }
                    }
                } catch { }

                // 闭环放置带自动换行的技术要求文本框：逐级微调字高并清除默认下划线，确保全部内容严守左下技术要求区（y≥6.5mm 且不跨入标题栏）
                double[] fontSteps = isA4 ? new[] { 0.0020, 0.0018, 0.0016, 0.0014 } : new[] { 0.0025, 0.0022, 0.0019, 0.0016 };
                var tbs = (S.TextBoxes)sheet1.TextBoxes;
                S.TextBox placedTb = null;
                foreach (double sz in fontSteps) {
                    S.TextBox tb = null;
                    try {
                        tb = tbs.Add(boxX, boxYTop, 0);
                        try { tb.BorderType = S.TextBorderTypeConstants.igTextBorderNone; } catch { }
                        try { tb.VerticalAlignment = S.TextVerticalAlignmentConstants.igTextVtAlignTop; } catch { }
                        try { tb.TextControlType = S.TextControlTypeConstants.igTextWrap; } catch { }
                        try { tb.Width = boxW; } catch { }
                        try { tb.Edit.UnderLine = false; tb.Edit.TextSize = sz; tb.Edit.LineSpacing = 1.15; } catch { }
                        tb.Text = blockText;
                        try {
                            tb.Edit.SetSelect(0, 0, S.TextSelectConstants.seTextSelectAll);
                            tb.Edit.UnderLine = false;
                            tb.Edit.TextSize = sz;
                            tb.Edit.LineSpacing = 1.15;
                        } catch { }
                        // 某些天工版本需要在写入文本后再重设一次自动换行与宽度
                        try { tb.TextControlType = S.TextControlTypeConstants.igTextWrap; tb.Width = boxW; } catch { }
                        double rx0, ry0, rx1, ry1;
                        tb.Range(out rx0, out ry0, out rx1, out ry1);
                        if (placedTb != null) { try { placedTb.Delete(); } catch { } }
                        placedTb = tb;
                        if (ry0 >= boxYMin && rx1 <= boxX + boxW + 0.004) break;
                    } catch (Exception tbEx) {
                        if (tb != null && !ReferenceEquals(tb, placedTb)) { try { tb.Delete(); } catch { } }
                        Log.Write("DrawingTechReqTextBox", tbEx);
                    }
                }

                if (placedTb != null) {
                    foreach (var old in oldTrs) {
                        try { old.Delete(); } catch { }
                    }
                    o.Notes.Add("技术要求 已按「" + DrawingStandardsRules.ProcessCategoryLabel(cat) + "」更新 " + numberedLines.Count + " 条");
                }
            } catch (Exception ex) {
                Log.Write("DrawingTechRequirements", ex);
            }
        }

        // 2. 焊接骨架/焊件自动放置紧凑「焊高对照表」（优先避让落位在第 1 页空白区，放不下时返回 false 交给第 2 页尝试）
        static bool PlaceWeldHeightTable(D.DraftDocument dft, D.Sheet sheet, DwgWriter w, SheetZones z,
            ModelFacts facts, DrawingOptions opt, DrawingOutcome o){
            if (opt == null || !opt.AutoTechRequirements || facts == null) return false;
            if (facts.ProcessCategory != DrawingProcessCategory.Weldment) return false;
            if (dft == null || sheet == null || w == null || z == null) return false;

            const double tw = 0.048, th = 0.032;
            double[] spot = FindFreeWeldTableSpot(z, w.Space, tw, th);
            if (spot == null) return false;
            // Tables.SetOrigin 锚定表格左上角（x0, y1）
            if (w.WeldHeightTable(dft, sheet, spot[0], spot[3])) {
                o.Notes.Add("焊接规范 已附标准「焊高对照表」（按较薄件壁厚查表，K≤1.2t_min）");
                return true;
            }
            return false;
        }

        static double[] FindFreeWeldTableSpot(SheetZones z, DwgSpace space, double w, double h){
            var cands = new List<double[]> {
                new[] { z.Iso[2] - w - 0.002, z.Main[1] + 0.002, z.Iso[2] - 0.002, z.Main[1] + 0.002 + h },
                new[] { z.Iso[0] + 0.002, z.Main[1] + 0.002, z.Iso[0] + 0.002 + w, z.Main[1] + 0.002 + h },
                new[] { z.Main[2] - w - 0.004, z.Main[1] + 0.002, z.Main[2] - 0.004, z.Main[1] + 0.002 + h },
                new[] { z.Main[2] - w - 0.004, z.Main[3] - h - 0.002, z.Main[2] - 0.004, z.Main[3] - 0.002 },
                new[] { z.Main[0] + 0.004, z.Main[3] - h - 0.002, z.Main[0] + 0.004 + w, z.Main[3] - 0.002 },
                new[] { z.Main[0] + 0.004, z.Main[1] + 0.002, z.Main[0] + 0.004 + w, z.Main[1] + 0.002 + h }
            };
            // 追加 Iso 区上方及网格候选
            if (z.Iso[3] - z.Iso[1] > h + 0.004) {
                cands.Add(new[] { z.Iso[2] - w - 0.002, z.Iso[3] - h - 0.002, z.Iso[2] - 0.002, z.Iso[3] - 0.002 });
                cands.Add(new[] { z.Iso[0] + 0.002, z.Iso[3] - h - 0.002, z.Iso[0] + 0.002 + w, z.Iso[3] - 0.002 });
            }
            if (space == null) return cands[0];
            foreach (var r in cands) {
                if (r[0] >= 0.006 && r[1] >= z.Main[1] && r[2] <= z.Width - 0.006 && r[3] <= z.Height - 0.010
                    && space.InsideAndClearOfViews(r) && space.Free(r)) {
                    return r;
                }
            }
            // 2D 网格兜底扫描：优先从右下/中下空白区向上、向左寻找不与任何视图、标题栏、技术要求或尺寸重叠的 48×29mm 净空
            for (double y = z.Main[1] + 0.002; y <= z.Height - h - 0.012; y += 0.010) {
                for (double x = z.Iso[2] - w - 0.002; x >= z.Main[0] + 0.008; x -= 0.014) {
                    var r = new[] { x, y, x + w, y + h };
                    if (space.InsideAndClearOfViews(r) && space.Free(r)) return r;
                }
            }
            return null;
        }

        // 2.5 型材框架 / 方管焊接架自动放置带下划线的截面规格说明（如「使用40*40铝型材」「使用40*40*3方管焊接」，与公司人图完全一致）
        static bool PlaceFrameMaterialSpecNote(D.Sheet sheet, SheetZones z, DwgSpace space, string specText, DrawingOutcome o){
            if (sheet == null || z == null || string.IsNullOrEmpty(specText)) return false;
            try {
                bool isA4 = string.Equals(z.Name, "A4", StringComparison.OrdinalIgnoreCase);
                double fontSz = isA4 ? 0.0032 : 0.0040;
                double estW = Math.Max(0.036, DwgSpace.TextWidth(specText) * (isA4 ? 1.18 : 1.35) + 0.006);
                double estH = isA4 ? 0.0068 : 0.0082;
                var cands = new List<double[]> {
                    new[] { z.Main[2] - estW - 0.002, z.Main[3] - estH - 0.002, z.Main[2] - 0.002, z.Main[3] - 0.002 },
                    new[] { z.Iso[0] - estW * 0.45, z.Iso[3] - estH - 0.001, z.Iso[0] + estW * 0.55, z.Iso[3] - 0.001 },
                    new[] { z.Iso[0] + 0.002, z.Iso[3] - estH - 0.001, z.Iso[0] + 0.002 + estW, z.Iso[3] - 0.001 },
                    new[] { z.Main[2] - estW - 0.004, z.Main[1] + 0.004, z.Main[2] - 0.004, z.Main[1] + 0.004 + estH },
                    new[] { z.Iso[0] + 0.002, z.Main[1] + 0.004, z.Iso[0] + 0.002 + estW, z.Main[1] + 0.004 + estH }
                };
                double[] spot = null;
                foreach (var r in cands) {
                    if (r[0] < 0.008 || r[1] < z.Main[1] || r[2] > z.Width - 0.008 || r[3] > z.Height - 0.012) continue;
                    if (space != null && (!space.InsideAndClearOfViews(r) || !space.Free(r))) continue;
                    spot = r;
                    break;
                }
                if (spot == null && space != null) {
                    // 网格扫描上中空白带寻找不碰任何视图与已有尺寸的位置
                    for (double y = z.Main[3] - estH - 0.002; y >= z.Main[1] + 0.012 && spot == null; y -= 0.010) {
                        for (double x = z.Main[2] - estW; x >= z.Main[0] + 0.040; x -= 0.015) {
                            var r = new[] { x, y, x + estW, y + estH };
                            if (space.InsideAndClearOfViews(r) && space.Free(r)) { spot = r; break; }
                        }
                    }
                }
                if (spot == null) return false;

                var tbs = (S.TextBoxes)sheet.TextBoxes;
                var tb = tbs.Add(spot[0], spot[3], 0);
                try { tb.BorderType = S.TextBorderTypeConstants.igTextBorderNone; } catch { }
                try { tb.VerticalAlignment = S.TextVerticalAlignmentConstants.igTextVtAlignTop; } catch { }
                try { tb.Edit.TextSize = fontSz; tb.Edit.UnderLine = true; } catch { }
                tb.Text = specText;
                try {
                    tb.Edit.SetSelect(0, 0, S.TextSelectConstants.seTextSelectAll);
                    tb.Edit.TextSize = fontSz;
                    tb.Edit.UnderLine = true;
                } catch { }
                double rx0, ry0, rx1, ry1;
                tb.Range(out rx0, out ry0, out rx1, out ry1);
                if (space != null) space.Add(rx0 - 0.0015, ry0 - 0.0015, rx1 + 0.0015, ry1 + 0.0015);
                if (o != null) o.Notes.Add("规格说明 已标注「" + specText + "」");
                return true;
            } catch (Exception ex) {
                Log.Write("DrawingFrameSpecNote", ex);
                return false;
            }
        }

        static readonly object matLibCacheLock = new object();
        static string[] cachedMatLibNames;

        static readonly string[][] TitleBlockAliasGroups = {
            new[] { "零件名称", "零件名", "名称", "图纸名称" },
            new[] { "图号", "零件图号" },
            new[] { "表面处理", "材料处理" },
            new[] { "优先等级", "加工优先等级" },
            new[] { "版本号1", "版本号" },
            new[] { "设计", "作者" },
            new[] { "材料", "材质", "Material" }
        };

        static readonly string[] TitleBlockRequiredCustomKeys = {
            "零件名称", "零件名", "设计", "作者", "项目名称", "表面处理", "材料处理",
            "优先等级", "加工优先等级", "批次", "版本号1", "版本号", "数量",
            "图号", "零件图号", "子装配体图号", "总装配图号", "材料", "规格", "备注"
        };

        internal sealed class PreLinkPropAuditSnapshot {
            public bool HadOriginalPartName;
            public bool HadOriginalMaterial;
            public string OriginalMaterial = "";
            public string OriginalSurface = "";
            public string OriginalPartName = "";
        }

        // 2.8 在 dft.ModelLinks.Add(modelPath) 之前预处理模型文件属性、材质与物理质量：
        // 实测天工 ModelLinks.Add 会以 ReadOnly=true 后台加载 ModelDocument 并锁定磁盘属性快照；
        // 因此必须在建立 ModelLink 之前完成：
        //   1) 记录原始是否缺「零件名称 / 材料」快照（供盘后 RunStandardsPreflightAudit 忠实提示用户，绝不掩盖缺项）；
        //   2) 若模型已在 app.Documents 中以可写态打开：直接同步内存属性、套用材质、计算质量，并在原本非 Dirty 时静默 Save；
        //   3) 若模型在磁盘未打开：经 SolidEdge.FileProperties 毫秒级补齐模板引用的全部 Custom 键（消除「错误: 没有参考」）与双向别名，
        //      对缺 MechanicalModeling 材质或未算物理质量的 .par/.psm 短暂后台打开套用材质并算质量后保存关闭，使标题栏「材料」「重量」与 SK-BOM 一次到位。
        static PreLinkPropAuditSnapshot PrepareModelPropertiesBeforeLink(F.Application app, string modelPath){
            var snap = new PreLinkPropAuditSnapshot();
            if (app == null || string.IsNullOrEmpty(modelPath) || !File.Exists(modelPath)) return snap;
            string fullPath = modelPath;
            try { fullPath = Path.GetFullPath(modelPath); } catch { }
            bool isAsm = fullPath.EndsWith(".asm", StringComparison.OrdinalIgnoreCase);

            // 检查是否已在 CAD 顶层可写打开
            object openDoc = FindTopWritableOpenDoc(app, fullPath);
            if (openDoc != null) {
                CaptureAuditSnapshotFromOpenDoc(openDoc, snap);
                if (WorkbenchRules.LockReason(fullPath, true).Length == 0) {
                    bool wasDirty = SafeDocBool(openDoc, "Dirty");
                    AssemblyDrawingRole? roleHint = null;
                    AssemblyFrameFacts af0 = null;
                    if (isAsm) {
                        af0 = DrawingModelRead.ReadAssemblyFrameFacts(openDoc, fullPath);
                        roleHint = DrawingStandardsRules.ClassifyAssemblyRole(af0);
                        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        SyncBomChildDocsInMemory(app, openDoc as A.AssemblyDocument, 0, seen);
                    }
                    SyncSingleDocPropertiesInMemory(app, openDoc, fullPath, roleHint, af0);
                    if (!wasDirty && !SafeDocBool(openDoc, "InPlaceActivated")) {
                        try { openDoc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, openDoc, null); } catch { }
                    }
                }
                return snap;
            }

            // 未打开的磁盘文件：先读取原始属性快照，锁定/只读文件绝不改写；
            // 若磁盘文件受企业透明加密（%TSD-Header-###%）保护且当前宿主/组件无法经 SolidEdge.FileProperties 直接打开 OLE 流，
            // 自动回退到天工进程 Documents.Open 先采集真实原始快照再同步属性别名与空键，彻底杜绝「错误: 没有参考」及假缺项告警。
            bool locked = WorkbenchRules.LockReason(fullPath, true).Length > 0;
            bool needOpenForMatOrMass = false;
            bool isAluFrameHint = false;
            bool filePropsOk = SyncClosedFileViaFileProperties(fullPath, isAsm, locked, snap, out needOpenForMatOrMass, out isAluFrameHint);

            if (!locked && !isAsm && (needOpenForMatOrMass || !filePropsOk)) {
                object tempDoc = null;
                try {
                    tempDoc = app.Documents.Open(fullPath);
                    Idle(app);
                    if (tempDoc != null) {
                        if (!filePropsOk) CaptureAuditSnapshotFromOpenDoc(tempDoc, snap);
                        if (!SafeDocBool(tempDoc, "ReadOnly")) {
                            SyncSingleDocPropertiesInMemory(app, tempDoc, fullPath, null);
                            try { tempDoc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, tempDoc, null); } catch { }
                        }
                    }
                } catch (Exception ex) {
                    Log.Write("DrawingPreLinkPartMatMass", ex);
                } finally {
                    if (tempDoc != null) { try { ((F.SolidEdgeDocument)tempDoc).Close(false); } catch { } Idle(app); }
                }
            } else if (!locked && isAsm) {
                // 对未打开的 .asm：若为铝型材框架补齐「自制铝型材/无」，若为 BOM 总装则一并预同步未锁定的子零件属性与材质/质量，使 SK-BOM 名称/材料/单重全部填满
                object tempAsmObj = null;
                try {
                    tempAsmObj = app.Documents.Open(fullPath);
                    Idle(app);
                    var tempAsm = tempAsmObj as A.AssemblyDocument;
                    if (tempAsm != null) {
                        if (!filePropsOk) CaptureAuditSnapshotFromOpenDoc(tempAsm, snap);
                        if (!SafeDocBool(tempAsm, "ReadOnly")) {
                            var af = DrawingModelRead.ReadAssemblyFrameFacts(tempAsm, fullPath);
                            var role = DrawingStandardsRules.ClassifyAssemblyRole(af);
                            var childPaths = role == AssemblyDrawingRole.BomAssembly
                                ? CollectDirectBomChildPaths(tempAsm)
                                : new List<string>();
                            if (childPaths.Count > 0) {
                                try { ((F.SolidEdgeDocument)tempAsm).Close(false); tempAsmObj = null; Idle(app); } catch { }
                                for (int ci = 0; ci < childPaths.Count; ci++) {
                                    PrepareModelPropertiesBeforeLink(app, childPaths[ci]);
                                }
                                tempAsmObj = app.Documents.Open(fullPath);
                                Idle(app);
                                tempAsm = tempAsmObj as A.AssemblyDocument;
                                if (tempAsm != null) {
                                    af = DrawingModelRead.ReadAssemblyFrameFacts(tempAsm, fullPath);
                                    role = DrawingStandardsRules.ClassifyAssemblyRole(af);
                                }
                            }
                            if (tempAsm != null && !SafeDocBool(tempAsm, "ReadOnly")) {
                                SyncSingleDocPropertiesInMemory(app, tempAsm, fullPath, role, af);
                                try { tempAsm.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, tempAsm, null); } catch { }
                            }
                        }
                    }
                } catch (Exception ex) {
                    Log.Write("DrawingPreLinkAsmSync", ex);
                } finally {
                    if (tempAsmObj != null) { try { ((F.SolidEdgeDocument)tempAsmObj).Close(false); } catch { } Idle(app); }
                }
            }
            return snap;
        }

        static List<string> CollectDirectBomChildPaths(A.AssemblyDocument asm){
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectChildPathsRec(asm, 0, list, seen, 0);
            return list;
        }

        static void CollectChildPathsRec(A.AssemblyDocument asm, int depth, List<string> list, HashSet<string> seen, int maxDepth = 4){
            if (asm == null || depth > maxDepth) return;
            A.Occurrences occs = null;
            try { occs = asm.Occurrences; } catch { return; }
            if (occs == null) return;
            int n = 0; try { n = occs.Count; } catch { return; }
            for (int i = 1; i <= n; i++) {
                A.Occurrence occ = null;
                try { occ = occs.Item(i); } catch { continue; }
                if (occ == null) continue;
                string fn = ""; try { fn = occ.OccurrenceFileName ?? ""; } catch { }
                if (fn.Length == 0 || !File.Exists(fn)) continue;
                string full = fn;
                try { full = Path.GetFullPath(fn); } catch { }
                if (WorkbenchRules.LockReason(full, true).Length > 0) continue;
                bool isSub = false;
                try { isSub = occ.Subassembly; } catch { isSub = full.EndsWith(".asm", StringComparison.OrdinalIgnoreCase); }
                if (isSub && depth < maxDepth) {
                    A.AssemblyDocument sub = null;
                    try { sub = occ.OccurrenceDocument as A.AssemblyDocument; } catch { }
                    if (sub != null) CollectChildPathsRec(sub, depth + 1, list, seen, maxDepth);
                }
                if (seen.Add(full)) list.Add(full);
            }
        }

        static object FindTopWritableOpenDoc(F.Application app, string fullPath){
            try {
                var docs = app.Documents;
                for (int i = 1; i <= docs.Count; i++) {
                    object d = docs.Item(i);
                    if (d == null || d is D.DraftDocument) continue;
                    string fn = "";
                    try { fn = Convert.ToString(d.GetType().InvokeMember("FullName", BindingFlags.GetProperty, null, d, null)) ?? ""; } catch { }
                    if (fn.Length > 0 && string.Equals(Path.GetFullPath(fn), fullPath, StringComparison.OrdinalIgnoreCase)) {
                        if (!SafeDocBool(d, "ReadOnly")) return d;
                    }
                }
            } catch { }
            return null;
        }

        static void CaptureAuditSnapshotFromOpenDoc(object doc, PreLinkPropAuditSnapshot snap){
            string mat, surf, heat, pname, cat8;
            DrawingModelRead.ReadModelPropertiesForAudit(doc, out mat, out surf, out heat, out pname, out cat8);
            snap.OriginalPartName = pname ?? "";
            snap.OriginalMaterial = mat ?? "";
            snap.OriginalSurface = surf ?? "";
            snap.HadOriginalPartName = snap.OriginalPartName.Length > 0;
            snap.HadOriginalMaterial = snap.OriginalMaterial.Length > 0;
        }

        static bool HasPlaintextOleCompoundHeader(string fullPath){
            try {
                byte[] hdr = new byte[8];
                using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
                    if (fs.Read(hdr, 0, 8) < 8) return false;
                }
                return hdr[0] == 0xD0 && hdr[1] == 0xCF && hdr[2] == 0x11 && hdr[3] == 0xE0
                    && hdr[4] == 0xA1 && hdr[5] == 0xB1 && hdr[6] == 0x1A && hdr[7] == 0xE1;
            } catch {
                return false;
            }
        }

        static bool SyncClosedFileViaFileProperties(string fullPath, bool isAsm, bool readOnlyInspect,
            PreLinkPropAuditSnapshot snap, out bool needOpenForMatOrMass, out bool isAluFrameHint){
            needOpenForMatOrMass = false;
            isAluFrameHint = false;
            if (!HasPlaintextOleCompoundHeader(fullPath)) return false;
            object sets = null;
            try {
                var t = Type.GetTypeFromProgID("SolidEdge.FileProperties");
                if (t == null) return false;
                sets = Activator.CreateInstance(t);
                sets.GetType().InvokeMember("Open", BindingFlags.InvokeMethod, null, sets, new object[] { fullPath, readOnlyInspect });
                object custom = sets.GetType().InvokeMember("Item", BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, sets, new object[] { "Custom" });
                int cCount = Convert.ToInt32(custom.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, custom, null));
                var existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var idxMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < cCount; i++) {
                    try {
                        object p = custom.GetType().InvokeMember("Item", BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, custom, new object[] { i });
                        string pn = (Convert.ToString(p.GetType().InvokeMember("Name", BindingFlags.GetProperty, null, p, null)) ?? "").Trim();
                        string pv = (Convert.ToString(p.GetType().InvokeMember("Value", BindingFlags.GetProperty, null, p, null)) ?? "").Trim();
                        if (pn.Length > 0 && !existing.ContainsKey(pn)) {
                            existing[pn] = pv;
                            idxMap[pn] = i;
                        }
                    } catch { }
                }

                string mechMat = ReadFilePropSetValue0(sets, "MechanicalModeling", "Material", "材料");
                string summaryTitle = ReadFilePropSetValue0(sets, "SummaryInformation", "标题", "Title");
                string projNameSys = ReadFilePropSetValue0(sets, "ProjectInformation", "Project Name", "项目名称");

                string origName = FirstNonEmpty(existing, "零件名称", "零件名", "名称", "图纸名称");
                if (origName.Length == 0 && summaryTitle.Length > 0) origName = summaryTitle;
                string origMat = mechMat.Length > 0 ? mechMat : FirstNonEmpty(existing, "材料", "材质", "Material");
                string origSurf = FirstNonEmpty(existing, "表面处理", "材料处理");
                string cat8 = FirstNonEmpty(existing, "零件八大类", "八大类");
                snap.OriginalPartName = origName;
                snap.OriginalMaterial = origMat;
                snap.OriginalSurface = origSurf;
                snap.HadOriginalPartName = origName.Length > 0;
                snap.HadOriginalMaterial = origMat.Length > 0;
                string stemName = Path.GetFileNameWithoutExtension(fullPath) ?? "";
                isAluFrameHint = isAsm && (cat8.IndexOf("型材", StringComparison.Ordinal) >= 0 || origMat.IndexOf("铝型材", StringComparison.Ordinal) >= 0);
                bool isWeldFrameHint = isAsm && !isAluFrameHint && (cat8.IndexOf("焊", StringComparison.Ordinal) >= 0
                    || origSurf.IndexOf("喷塑", StringComparison.Ordinal) >= 0 || origSurf.IndexOf("喷漆", StringComparison.Ordinal) >= 0
                    || ((origName + " " + stemName).IndexOf("焊", StringComparison.Ordinal) >= 0
                        && (origName + " " + stemName).IndexOf("焊接小车", StringComparison.Ordinal) < 0));

                if (!isAsm) {
                    string densStr;
                    bool zeroDens = !existing.TryGetValue("密度", out densStr) || densStr.StartsWith("0.000", StringComparison.Ordinal);
                    if ((mechMat.Length == 0 && origMat.Length > 0) || zeroDens) {
                        needOpenForMatOrMass = true;
                    }
                }
                if (readOnlyInspect) return true;

                bool changed = false;
                for (int g = 0; g < TitleBlockAliasGroups.Length; g++) {
                    var grp = TitleBlockAliasGroups[g];
                    string val = FirstNonEmpty(existing, grp);
                    if (val.Length == 0 && string.Equals(grp[0], "零件名称", StringComparison.Ordinal)) {
                        if (summaryTitle.Length > 0) val = summaryTitle;
                        else val = DrawingStandardsRules.InferPartNameFromFileStem(stemName);
                    } else if (val.Length == 0 && string.Equals(grp[0], "材料", StringComparison.Ordinal)) {
                        if (mechMat.Length > 0) val = mechMat;
                        else if (isAluFrameHint) val = "自制铝型材";
                        else if (isWeldFrameHint) val = "Q235-B";
                    } else if (val.Length == 0 && string.Equals(grp[0], "表面处理", StringComparison.Ordinal) && isAluFrameHint) {
                        val = "无";
                    }
                    if (val.Length > 0) {
                        for (int k = 0; k < grp.Length; k++) {
                            string key = grp[k];
                            string cur;
                            if (!existing.TryGetValue(key, out cur)) {
                                custom.GetType().InvokeMember("Add", BindingFlags.InvokeMethod, null, custom, new object[] { key, val });
                                existing[key] = val;
                                changed = true;
                            } else if (cur.Length == 0 && idxMap.ContainsKey(key)) {
                                object p = custom.GetType().InvokeMember("Item", BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, custom, new object[] { idxMap[key] });
                                p.GetType().InvokeMember("Value", BindingFlags.SetProperty, null, p, new object[] { val });
                                existing[key] = val;
                                changed = true;
                            }
                        }
                    }
                }
                // 同步 SummaryInformation.标题（SK-BOM 明细栏「名称」列绑定 %{标题|R} = pset=0,pid=2）与 ProjectInformation
                string finalName = FirstNonEmpty(existing, "零件名称", "零件名", "名称", "图纸名称");
                if (finalName.Length > 0 && summaryTitle.Length == 0) {
                    if (WriteFilePropSetIfEmpty0(sets, "SummaryInformation", finalName, "标题", "Title")) changed = true;
                }
                string finalProj = FirstNonEmpty(existing, "项目名称");
                if (finalProj.Length > 0 && projNameSys.Length == 0) {
                    if (WriteFilePropSetIfEmpty0(sets, "ProjectInformation", finalProj, "Project Name", "项目名称")) changed = true;
                } else if (finalProj.Length == 0 && projNameSys.Length > 0 && idxMap.ContainsKey("项目名称")) {
                    object p = custom.GetType().InvokeMember("Item", BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, custom, new object[] { idxMap["项目名称"] });
                    p.GetType().InvokeMember("Value", BindingFlags.SetProperty, null, p, new object[] { projNameSys });
                    existing["项目名称"] = projNameSys;
                    changed = true;
                }
                for (int i = 0; i < TitleBlockRequiredCustomKeys.Length; i++) {
                    string req = TitleBlockRequiredCustomKeys[i];
                    if (!existing.ContainsKey(req)) {
                        custom.GetType().InvokeMember("Add", BindingFlags.InvokeMethod, null, custom, new object[] { req, "" });
                        existing[req] = "";
                        changed = true;
                    }
                }
                if (changed) {
                    sets.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, sets, null);
                }
                return true;
            } catch (Exception ex) {
                Log.Write("DrawingSyncFileProps", ex);
                return false;
            } finally {
                if (sets != null) {
                    try { sets.GetType().InvokeMember("Close", BindingFlags.InvokeMethod, null, sets, null); } catch { }
                    try { Marshal.FinalReleaseComObject(sets); } catch { }
                }
            }
        }

        static string FirstNonEmpty(Dictionary<string, string> dict, params string[] keys){
            for (int i = 0; i < keys.Length; i++) {
                string v;
                if (dict.TryGetValue(keys[i], out v) && !string.IsNullOrEmpty(v)) return v;
            }
            return "";
        }

        // 2.9 工程图已建好后刷新属性文本缓存（供标题栏 / 公差表 / 明细表渲染）
        static void SyncModelPropertiesForTitleBlock(F.Application app, D.DraftDocument dft, object modelDoc, string modelPath, AssemblyDrawingRole? asmRole, AssemblyFrameFacts asmFacts = null){
            if (modelDoc == null) return;
            try {
                var asm = modelDoc as A.AssemblyDocument;
                if (asm != null) {
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    SyncBomChildDocsInMemory(app, asm, 0, seen);
                }
                SyncSingleDocPropertiesInMemory(app, modelDoc, modelPath, asmRole, asmFacts);
                if (dft != null) {
                    try { dft.UpdatePropertyTextCacheAndDisplay(); }
                    catch { try { dft.UpdatePropertyTextDisplay(); } catch { } }
                }
            } catch (Exception ex) {
                Log.Write("DrawingSyncTitleBlockProps", ex);
            }
        }

        // .asm 文档在天工中没有 MechanicalModeling.Material 系统属性，导致 A4-SK图纸.dft / A3-SK图纸.dft 标题栏 Block 里的 %{材料|R1} 渲染为空白；
        // 在确认关联 .asm 已具备 Custom["材料"] 属性键后，将标题栏里的 %{材料|R1} 动态改绑为 %{材料/CP|R1}（保持模型属性卡动态关联，绝不手打死字）。
        static void BindAssemblyMaterialInTitleBlock(D.DraftDocument dft, D.Sheet sheet, object asmDoc){
            if (dft == null || sheet == null || asmDoc == null) return;
            if (!HasCustomPropertyKey(asmDoc, "材料")) return;
            bool rebound = false;
            try {
                rebound |= RebindMaterialFormulaOnSheet(sheet);
                D.Sheet bg = null;
                try { bg = sheet.Background; } catch { }
                if (bg != null) rebound |= RebindMaterialFormulaOnSheet(bg);
                if (rebound) {
                    try { dft.UpdatePropertyTextCacheAndDisplay(); }
                    catch { try { dft.UpdatePropertyTextDisplay(); } catch { } }
                }
            } catch (Exception ex) {
                Log.Write("DrawingBindAsmMaterial", ex);
            }
        }

        static bool HasCustomPropertyKey(object doc, string keyName){
            if (doc == null || string.IsNullOrEmpty(keyName)) return false;
            try {
                var sets = PropCardCad.DocPropertySets(doc);
                var custom = sets.Item("Custom");
                for (int i = 1; i <= custom.Count; i++) {
                    try {
                        if (string.Equals((custom.Item(i).Name ?? "").Trim(), keyName, StringComparison.OrdinalIgnoreCase)) return true;
                    } catch { }
                }
            } catch { }
            return false;
        }

        internal static bool HasNonEmptyCustomProperty(object doc, string keyName){
            if (doc == null || string.IsNullOrEmpty(keyName)) return false;
            try {
                var sets = PropCardCad.DocPropertySets(doc);
                var custom = sets.Item("Custom");
                for (int i = 1; i <= custom.Count; i++) {
                    try {
                        var p = custom.Item(i);
                        if (string.Equals((p.Name ?? "").Trim(), keyName, StringComparison.OrdinalIgnoreCase)) {
                            string v = (Convert.ToString(p.get_Value()) ?? "").Trim();
                            if (v.Length > 0) return true;
                        }
                    } catch { }
                }
            } catch { }
            return false;
        }

        static bool RebindMaterialFormulaOnSheet(D.Sheet s){
            if (s == null) return false;
            bool changed = false;
            try {
                var bs = (S.Balloons)s.Balloons;
                for (int i = 1; i <= bs.Count; i++) {
                    try {
                        var bl = bs.Item(i);
                        string raw = bl.BalloonText ?? "";
                        string next = MapAssemblyMaterialFormula(raw);
                        if (next != null) { bl.BalloonText = next; changed = true; }
                    } catch { }
                }
            } catch { }
            try {
                var tbs = (S.TextBoxes)s.TextBoxes;
                for (int i = 1; i <= tbs.Count; i++) {
                    try {
                        var tb = tbs.Item(i);
                        string raw = tb.Text ?? "";
                        string next = MapAssemblyMaterialFormula(raw);
                        if (next != null) { tb.Text = next; changed = true; }
                    } catch { }
                }
            } catch { }
            try {
                var sls = s.BlockLabels;
                if (sls != null) {
                    for (int i = 1; i <= sls.Count; i++) {
                        try {
                            var lbl = sls.Item(i);
                            string raw = lbl.value ?? "";
                            string next = MapAssemblyMaterialFormula(raw);
                            if (next != null) { lbl.value = next; changed = true; }
                        } catch { }
                    }
                }
            } catch { }
            try {
                changed |= RebindBlockOccurrences(s.BlockOccurrences, 0);
            } catch { }
            return changed;
        }

        static bool RebindBlockOccurrences(D.BlockOccurrences occs, int depth){
            if (occs == null || depth > 4) return false;
            bool changed = false;
            int occCount = 0;
            try { occCount = occs.Count; } catch { return false; }
            for (int o = 1; o <= occCount; o++) {
                try {
                    var occ = occs.Item(o);
                    try {
                        var blos = occ.BlockLabelOccurrences;
                        if (blos != null) {
                            for (int i = 1; i <= blos.Count; i++) {
                                try {
                                    var blo = blos.Item(i);
                                    string raw = blo.value ?? "";
                                    string next = MapAssemblyMaterialFormula(raw);
                                    if (next != null) { blo.value = next; changed = true; }
                                } catch { }
                            }
                        }
                    } catch { }
                    var views = occ.Block.Views;
                    for (int v = 1; v <= views.Count; v++) {
                        var bv = views.Item(v);
                        try {
                            var bbs = (S.Balloons)bv.Balloons;
                            for (int i = 1; i <= bbs.Count; i++) {
                                var bl = bbs.Item(i);
                                string raw = bl.BalloonText ?? "";
                                string next = MapAssemblyMaterialFormula(raw);
                                if (next != null) { bl.BalloonText = next; changed = true; }
                            }
                        } catch { }
                        try {
                            var btbs = (S.TextBoxes)bv.TextBoxes;
                            for (int i = 1; i <= btbs.Count; i++) {
                                var tb = btbs.Item(i);
                                string raw = tb.Text ?? "";
                                string next = MapAssemblyMaterialFormula(raw);
                                if (next != null) { tb.Text = next; changed = true; }
                            }
                        } catch { }
                        try {
                            var bls = bv.BlockLabels;
                            if (bls != null) {
                                for (int i = 1; i <= bls.Count; i++) {
                                    try {
                                        var lbl = bls.Item(i);
                                        string raw = lbl.value ?? "";
                                        string next = MapAssemblyMaterialFormula(raw);
                                        if (next != null) { lbl.value = next; changed = true; }
                                    } catch { }
                                }
                            }
                        } catch { }
                        try {
                            changed |= RebindBlockOccurrences(bv.BlockOccurrences, depth + 1);
                        } catch { }
                    }
                } catch { }
            }
            return changed;
        }

        static string MapAssemblyMaterialFormula(string raw){
            return DrawingStandardsRules.RebindAssemblyMaterialFormula(raw);
        }

        static void SyncBomChildDocsInMemory(F.Application app, A.AssemblyDocument asm, int depth, HashSet<string> seen){
            if (asm == null || depth > 4) return;
            A.Occurrences occs = null;
            try { occs = asm.Occurrences; } catch { return; }
            if (occs == null) return;
            int n = 0; try { n = occs.Count; } catch { return; }
            for (int i = 1; i <= n; i++) {
                A.Occurrence occ = null;
                try { occ = occs.Item(i); } catch { continue; }
                if (occ == null) continue;
                string fn = ""; try { fn = occ.OccurrenceFileName ?? ""; } catch { }
                string key = fn;
                try { if (fn.Length > 0) key = Path.GetFullPath(fn); } catch { }
                if (key.Length > 0 && !seen.Add(key)) continue;
                object childDoc = null;
                try { childDoc = occ.OccurrenceDocument; } catch { continue; }
                if (childDoc == null) continue;
                SyncSingleDocPropertiesInMemory(app, childDoc, fn, null);
                var subAsm = childDoc as A.AssemblyDocument;
                if (subAsm != null) SyncBomChildDocsInMemory(app, subAsm, depth + 1, seen);
            }
        }

        static void SyncSingleDocPropertiesInMemory(F.Application app, object doc, string path, AssemblyDrawingRole? asmRole, AssemblyFrameFacts asmFacts = null){
            if (doc == null) return;
            if (!string.IsNullOrEmpty(path) && WorkbenchRules.LockReason(path, false).Length > 0) return;
            if (SafeDocBool(doc, "ReadOnly")) return;

            bool isAluFrame = asmRole.HasValue && asmRole.Value == AssemblyDrawingRole.AluminumProfileFrame;
            bool isWeldFrame = asmRole.HasValue && asmRole.Value == AssemblyDrawingRole.WeldmentFrame;
            string matCandidate = "";
            string nameCandidate = "";
            try {
                var sets = PropCardCad.DocPropertySets(doc);
                var custom = sets.Item("Custom");
                var existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                int count = custom.Count;
                for (int i = 1; i <= count; i++) {
                    try {
                        var p = custom.Item(i);
                        string pn = (p.Name ?? "").Trim();
                        if (pn.Length > 0 && !existing.ContainsKey(pn)) {
                            existing[pn] = (Convert.ToString(p.get_Value()) ?? "").Trim();
                        }
                    } catch { }
                }
                string mechMat = ReadMechanicalMaterialSafe(sets);
                if (mechMat.Length > 0) matCandidate = mechMat;
                string summaryTitle = ReadDocPropSetValue1(sets, "SummaryInformation", "标题", "Title");
                string projNameSys = ReadDocPropSetValue1(sets, "ProjectInformation", "Project Name", "项目名称");

                var writes = new List<KeyValuePair<string, string>>();
                var overwrite = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int g = 0; g < TitleBlockAliasGroups.Length; g++) {
                    var grp = TitleBlockAliasGroups[g];
                    string val = "";
                    for (int k = 0; k < grp.Length; k++) {
                        string v;
                        if (existing.TryGetValue(grp[k], out v) && v.Length > 0) { val = v; break; }
                    }
                    if (val.Length == 0 && string.Equals(grp[0], "零件名称", StringComparison.Ordinal)) {
                        if (summaryTitle.Length > 0) val = summaryTitle;
                        else if (!string.IsNullOrEmpty(path)) val = DrawingStandardsRules.InferPartNameFromFileStem(Path.GetFileNameWithoutExtension(path));
                    } else if (val.Length == 0 && string.Equals(grp[0], "材料", StringComparison.Ordinal)) {
                        if (mechMat.Length > 0) val = mechMat;
                        else if (isAluFrame) val = "自制铝型材";
                        else if (isWeldFrame) val = DrawingStandardsRules.InferWeldmentMaterial(asmFacts);
                    } else if (val.Length == 0 && string.Equals(grp[0], "表面处理", StringComparison.Ordinal) && isAluFrame) {
                        val = "无";
                    }
                    if (string.Equals(grp[0], "材料", StringComparison.Ordinal) && val.Length > 0 && matCandidate.Length == 0) {
                        matCandidate = val;
                    }
                    if (string.Equals(grp[0], "零件名称", StringComparison.Ordinal) && val.Length > 0) {
                        nameCandidate = val;
                    }
                    if (val.Length > 0) {
                        for (int k = 0; k < grp.Length; k++) {
                            string key = grp[k];
                            string cur;
                            if (!existing.TryGetValue(key, out cur) || cur.Length == 0) {
                                if (planned.Add(key)) {
                                    writes.Add(new KeyValuePair<string, string>(key, val));
                                    overwrite[key] = val;
                                }
                            }
                        }
                    }
                }

                string curProjCustom;
                if ((!existing.TryGetValue("项目名称", out curProjCustom) || curProjCustom.Length == 0) && projNameSys.Length > 0 && planned.Add("项目名称")) {
                    writes.Add(new KeyValuePair<string, string>("项目名称", projNameSys));
                    overwrite["项目名称"] = projNameSys;
                }

                for (int i = 0; i < TitleBlockRequiredCustomKeys.Length; i++) {
                    string req = TitleBlockRequiredCustomKeys[i];
                    if (!existing.ContainsKey(req) && planned.Add(req)) {
                        writes.Add(new KeyValuePair<string, string>(req, ""));
                    }
                }

                if (writes.Count > 0) {
                    PropCardCad.PutDoc(custom, writes, overwrite);
                    try { custom.Save(); } catch { }
                    try { sets.Save(); } catch { }
                }

                // 同步 SummaryInformation.标题（SK-BOM「名称」列绑定 %{标题|R}）与 ProjectInformation.Project Name
                if (nameCandidate.Length > 0 && summaryTitle.Length == 0) {
                    TryWriteDocPropSetIfEmpty1(sets, "SummaryInformation", nameCandidate, "标题", "Title");
                }
                string finalProjDoc = FirstNonEmpty(existing, "项目名称");
                if (finalProjDoc.Length > 0 && projNameSys.Length == 0) {
                    TryWriteDocPropSetIfEmpty1(sets, "ProjectInformation", finalProjDoc, "Project Name", "项目名称");
                }

                // 尝试将材质同步进天工 MechanicalModeling / 材料库（解决零件图标题栏「材料」格空白）
                if (matCandidate.Length > 0) {
                    TryEnsurePartMaterialAndMass(app, doc, sets, matCandidate, nameCandidate);
                } else {
                    TryEnsurePartMaterialAndMass(app, doc, sets, "", nameCandidate);
                }
            } catch (Exception ex) {
                Log.Write("DrawingSyncSingleDocProps", ex);
            }
        }

        static bool SafeDocBool(object doc, string propName){
            try {
                object v = doc.GetType().InvokeMember(propName, BindingFlags.GetProperty, null, doc, null);
                return v != null && Convert.ToBoolean(v);
            } catch { return false; }
        }

        // SolidEdge.FileProperties 集合下标从 0 起算：安全枚举读写，绝不越界或直接按不存在的名字硬取
        static string ReadFilePropSetValue0(object sets, string setName, params string[] propNames){
            if (sets == null || string.IsNullOrEmpty(setName) || propNames == null || propNames.Length == 0) return "";
            try {
                int sc = Convert.ToInt32(sets.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, sets, null));
                for (int s = 0; s < sc; s++) {
                    object set = sets.GetType().InvokeMember("Item", BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, sets, new object[] { s });
                    string sn = (Convert.ToString(set.GetType().InvokeMember("Name", BindingFlags.GetProperty, null, set, null)) ?? "").Trim();
                    if (!string.Equals(sn, setName, StringComparison.OrdinalIgnoreCase)) continue;
                    int pc = Convert.ToInt32(set.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, set, null));
                    for (int i = 0; i < pc; i++) {
                        try {
                            object p = set.GetType().InvokeMember("Item", BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, set, new object[] { i });
                            string pn = (Convert.ToString(p.GetType().InvokeMember("Name", BindingFlags.GetProperty, null, p, null)) ?? "").Trim();
                            for (int k = 0; k < propNames.Length; k++) {
                                if (string.Equals(pn, propNames[k], StringComparison.OrdinalIgnoreCase)) {
                                    string v = (Convert.ToString(p.GetType().InvokeMember("Value", BindingFlags.GetProperty, null, p, null)) ?? "").Trim();
                                    if (v.Length > 0) return v;
                                }
                            }
                        } catch { }
                    }
                }
            } catch { }
            return "";
        }

        static bool WriteFilePropSetIfEmpty0(object sets, string setName, string newValue, params string[] propNames){
            if (sets == null || string.IsNullOrEmpty(setName) || string.IsNullOrEmpty(newValue) || propNames == null || propNames.Length == 0) return false;
            try {
                int sc = Convert.ToInt32(sets.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, sets, null));
                for (int s = 0; s < sc; s++) {
                    object set = sets.GetType().InvokeMember("Item", BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, sets, new object[] { s });
                    string sn = (Convert.ToString(set.GetType().InvokeMember("Name", BindingFlags.GetProperty, null, set, null)) ?? "").Trim();
                    if (!string.Equals(sn, setName, StringComparison.OrdinalIgnoreCase)) continue;
                    int pc = Convert.ToInt32(set.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, set, null));
                    for (int i = 0; i < pc; i++) {
                        try {
                            object p = set.GetType().InvokeMember("Item", BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, set, new object[] { i });
                            string pn = (Convert.ToString(p.GetType().InvokeMember("Name", BindingFlags.GetProperty, null, p, null)) ?? "").Trim();
                            for (int k = 0; k < propNames.Length; k++) {
                                if (string.Equals(pn, propNames[k], StringComparison.OrdinalIgnoreCase)) {
                                    string cur = (Convert.ToString(p.GetType().InvokeMember("Value", BindingFlags.GetProperty, null, p, null)) ?? "").Trim();
                                    if (cur.Length == 0) {
                                        p.GetType().InvokeMember("Value", BindingFlags.SetProperty, null, p, new object[] { newValue });
                                        return true;
                                    }
                                    return false;
                                }
                            }
                        } catch { }
                    }
                }
            } catch { }
            return false;
        }

        // 内存文档 F.PropertySets 下标从 1 起算：严格 1..Count 枚举，防止加密文件上 Item(0)/不存在属性引发 FWKAUTO 崩溃
        static string ReadDocPropSetValue1(F.PropertySets sets, string setName, params string[] propNames){
            if (sets == null || string.IsNullOrEmpty(setName) || propNames == null || propNames.Length == 0) return "";
            try {
                for (int s = 1; s <= sets.Count; s++) {
                    var set = sets.Item(s);
                    string sn = ""; try { sn = set.Name ?? ""; } catch { }
                    if (!string.Equals(sn, setName, StringComparison.OrdinalIgnoreCase)) continue;
                    for (int j = 1; j <= set.Count; j++) {
                        try {
                            var p = set.Item(j);
                            string pn = (p.Name ?? "").Trim();
                            for (int k = 0; k < propNames.Length; k++) {
                                if (string.Equals(pn, propNames[k], StringComparison.OrdinalIgnoreCase)) {
                                    string v = (Convert.ToString(p.get_Value()) ?? "").Trim();
                                    if (v.Length > 0) return v;
                                }
                            }
                        } catch { }
                    }
                }
            } catch { }
            return "";
        }

        static bool TryWriteDocPropSetIfEmpty1(F.PropertySets sets, string setName, string newValue, params string[] propNames){
            if (sets == null || string.IsNullOrEmpty(setName) || string.IsNullOrEmpty(newValue) || propNames == null || propNames.Length == 0) return false;
            try {
                for (int s = 1; s <= sets.Count; s++) {
                    var set = sets.Item(s);
                    string sn = ""; try { sn = set.Name ?? ""; } catch { }
                    if (!string.Equals(sn, setName, StringComparison.OrdinalIgnoreCase)) continue;
                    for (int j = 1; j <= set.Count; j++) {
                        try {
                            var p = set.Item(j);
                            string pn = (p.Name ?? "").Trim();
                            for (int k = 0; k < propNames.Length; k++) {
                                if (string.Equals(pn, propNames[k], StringComparison.OrdinalIgnoreCase)) {
                                    string cur = (Convert.ToString(p.get_Value()) ?? "").Trim();
                                    if (cur.Length == 0) {
                                        object valObj = newValue;
                                        p.set_Value(ref valObj);
                                        try { set.Save(); } catch { }
                                        try { sets.Save(); } catch { }
                                        return true;
                                    }
                                    return false;
                                }
                            }
                        } catch { }
                    }
                }
            } catch { }
            return false;
        }

        static string ReadMechanicalMaterialSafe(F.PropertySets sets){
            if (sets == null) return "";
            try {
                for (int s = 1; s <= sets.Count; s++) {
                    var set = sets.Item(s);
                    string sn = ""; try { sn = set.Name ?? ""; } catch { }
                    if (!string.Equals(sn, "MechanicalModeling", StringComparison.OrdinalIgnoreCase)) continue;
                    for (int j = 1; j <= set.Count; j++) {
                        try {
                            var p = set.Item(j);
                            if (string.Equals(p.Name, "Material", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(p.Name, "材料", StringComparison.Ordinal)) {
                                string v = (Convert.ToString(p.get_Value()) ?? "").Trim();
                                if (v.Length > 0) return v;
                            }
                        } catch { }
                    }
                }
            } catch { }
            return "";
        }

        static void TryWriteMechanicalMaterialProp(F.PropertySets sets, string matValue){
            if (sets == null || string.IsNullOrEmpty(matValue)) return;
            try {
                for (int s = 1; s <= sets.Count; s++) {
                    var set = sets.Item(s);
                    string sn = ""; try { sn = set.Name ?? ""; } catch { }
                    if (!string.Equals(sn, "MechanicalModeling", StringComparison.OrdinalIgnoreCase)) continue;
                    for (int j = 1; j <= set.Count; j++) {
                        try {
                            var p = set.Item(j);
                            if (string.Equals(p.Name, "Material", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(p.Name, "材料", StringComparison.Ordinal)) {
                                string cur = (Convert.ToString(p.get_Value()) ?? "").Trim();
                                if (cur.Length == 0) {
                                    object valObj = matValue;
                                    p.set_Value(ref valObj);
                                    try { set.Save(); } catch { }
                                    try { sets.Save(); } catch { }
                                }
                                return;
                            }
                        } catch { }
                    }
                }
            } catch { }
        }

        static void TryEnsurePartMaterialAndMass(F.Application app, object doc, F.PropertySets sets, string matText, string partName){
            var fam = DrawingStandardsRules.ClassifyMaterial(matText, partName);
            double defaultDens = DefaultDensityForFamily(fam);

            bool isPartOrPsm = (doc is P.PartDocument) || (doc is P.SheetMetalDocument);
            if (isPartOrPsm && app != null && !string.IsNullOrEmpty(matText)) {
                try {
                    F.MatTable mt = app.GetMaterialTable();
                    if (mt != null) {
                        string curMat = "";
                        try { mt.GetCurrentMaterialName(doc, out curMat); } catch { }
                        if (string.IsNullOrWhiteSpace(curMat)) {
                            bool applied = false;
                            try { mt.ApplyMaterial(doc, matText); applied = true; } catch { }
                            if (!applied) {
                                string libMatch = FindMatchingLibraryMaterial(mt, matText, fam);
                                if (!string.IsNullOrEmpty(libMatch)) {
                                    try { mt.ApplyMaterial(doc, libMatch); applied = true; } catch { }
                                }
                            }
                        }
                    }
                } catch { }
            }
            if (!string.IsNullOrEmpty(matText)) {
                TryWriteMechanicalMaterialProp(sets, matText);
            }

            if (isPartOrPsm) {
                try {
                    P.Models models = doc is P.PartDocument ? ((P.PartDocument)doc).Models : ((P.SheetMetalDocument)doc).Models;
                    if (models != null && models.Count >= 1) {
                        var mdl = models.Item(1);
                        int st = 0;
                        double dens = 0, acc = 0.05, vol = 0, area = 0, mass = 0, accAch = 0;
                        Array cog = new double[3], cov = new double[3], gmoi = new double[6], pmoi = new double[3], paxes = new double[9], rog = new double[3];
                        try {
                            mdl.GetPhysicalProperties(out st, out dens, out acc, out vol, out area, out mass, ref cog, ref cov, ref gmoi, ref pmoi, ref paxes, ref rog, out accAch);
                        } catch { mass = 0; }
                        if (mass <= 1e-9) {
                            double useDens = dens > 100.0 ? dens : defaultDens;
                            mdl.ComputePhysicalProperties(useDens, 0.05, out vol, out area, out mass, ref cog, ref cov, ref gmoi, ref pmoi, ref paxes, ref rog, out accAch, out st);
                        }
                    }
                } catch { }
            } else if (doc is A.AssemblyDocument) {
                try {
                    var asm = (A.AssemblyDocument)doc;
                    object pp = asm.PhysicalProperties;
                    if (pp != null) pp.GetType().InvokeMember("Update", BindingFlags.InvokeMethod, null, pp, null);
                } catch { }
            }
        }

        static double DefaultDensityForFamily(DrawingMaterialFamily fam){
            switch (fam) {
                case DrawingMaterialFamily.StainlessSteel:
                case DrawingMaterialFamily.FreeCutStainless:
                    return 7930.0;
                case DrawingMaterialFamily.Aluminum:
                case DrawingMaterialFamily.AluminumProfile:
                    return 2700.0;
                case DrawingMaterialFamily.CopperAlloy:
                    return 8500.0;
                case DrawingMaterialFamily.NonMetal:
                    return 1200.0;
                default:
                    return 7850.0;
            }
        }

        static string FindMatchingLibraryMaterial(F.MatTable mt, string rawMat, DrawingMaterialFamily fam){
            string[] names = GetCachedLibraryMaterials(mt);
            if (names == null || names.Length == 0) return "";
            string clean = (rawMat ?? "").Trim();
            for (int i = 0; i < names.Length; i++) {
                if (string.Equals(names[i], clean, StringComparison.OrdinalIgnoreCase)) return names[i];
            }
            string[] probes = BuildMaterialSearchTokens(clean, fam);
            for (int p = 0; p < probes.Length; p++) {
                string tok = probes[p];
                if (tok.Length == 0) continue;
                for (int i = 0; i < names.Length; i++) {
                    if (names[i].IndexOf(tok, StringComparison.OrdinalIgnoreCase) >= 0) return names[i];
                }
            }
            return "";
        }

        static string[] GetCachedLibraryMaterials(F.MatTable mt){
            lock (matLibCacheLock) {
                if (cachedMatLibNames != null) return cachedMatLibNames;
                var list = new List<string>();
                try {
                    int n = 0;
                    object raw = null;
                    mt.GetMaterialList(out n, out raw);
                    var arr = raw as Array;
                    if (arr != null) {
                        foreach (object item in arr) {
                            string s = (Convert.ToString(item) ?? "").Trim();
                            if (s.Length > 0) list.Add(s);
                        }
                    }
                } catch { }
                cachedMatLibNames = list.ToArray();
                return cachedMatLibNames;
            }
        }

        static string[] BuildMaterialSearchTokens(string clean, DrawingMaterialFamily fam){
            var t = new List<string>();
            if (!string.IsNullOrEmpty(clean)) {
                t.Add(clean);
                var m = Regex.Match(clean, @"[A-Za-z0-9#.\-]+");
                if (m.Success && m.Value.Length >= 2) t.Add(m.Value);
            }
            switch (fam) {
                case DrawingMaterialFamily.StainlessSteel:
                case DrawingMaterialFamily.FreeCutStainless:
                    t.AddRange(new[] { "304", "SUS304", "1Cr18Ni9", "不锈钢", "Stainless" });
                    break;
                case DrawingMaterialFamily.Aluminum:
                case DrawingMaterialFamily.AluminumProfile:
                    t.AddRange(new[] { "6061", "6063", "5083", "铝", "Aluminum" });
                    break;
                case DrawingMaterialFamily.CopperAlloy:
                    t.AddRange(new[] { "H62", "黄铜", "铜", "Brass", "Copper" });
                    break;
                case DrawingMaterialFamily.NonMetal:
                    t.AddRange(new[] { "POM", "PA6", "尼龙", "聚甲醛", "Nylon", "塑料" });
                    break;
                case DrawingMaterialFamily.ToolSteel:
                    t.AddRange(new[] { "Cr12MoV", "Cr12", "GCr15", "钢", "Steel" });
                    break;
                default:
                    t.AddRange(new[] { "Q235", "45", "碳钢", "钢", "Steel" });
                    break;
            }
            return t.ToArray();
        }

        // 3. Wave 4 工艺红线与图面交付第一层自动审计（仅输出简明核查提示至 o.Notes，绝不阻塞保存）
        static void RunStandardsPreflightAudit(D.DraftDocument dft, D.Sheet sheet1, ModelFacts facts,
            List<ModelHole> holes, string modelPath, DrawingRevisionInfo rev, bool hasPrecisionFit,
            DrawingOptions opt, DrawingOutcome o, bool isAssembly, PreLinkPropAuditSnapshot preSnap = null){
            if (opt == null || !opt.StandardsAudit || o == null) return;
            try {
                string stem = Path.GetFileNameWithoutExtension(modelPath ?? "");
                DrawingProcessCategory cat = isAssembly ? DrawingProcessCategory.Assembly
                    : (facts != null ? facts.ProcessCategory : DrawingProcessCategory.MachinedSmall);
                DrawingMaterialFamily mat = isAssembly ? DrawingMaterialFamily.Unknown
                    : (facts != null ? facts.MaterialFamily : DrawingMaterialFamily.Unknown);

                if (rev != null && !string.IsNullOrEmpty(rev.Note)) {
                    o.Notes.Add(rev.Note);
                }

                if (!isAssembly && facts != null) {
                    var meta = facts.ToMeta(stem);
                    if (preSnap != null) {
                        if (!preSnap.HadOriginalPartName && string.IsNullOrEmpty(DrawingStandardsRules.InferPartNameFromFileStem(stem))) {
                            meta.PartName = "";
                        }
                        if (!preSnap.HadOriginalMaterial && !facts.IsAssemblyFabrication) meta.Material = "";
                    }
                    double maxSizeMm = Math.Max(facts.Size[0], Math.Max(facts.Size[1], facts.Size[2])) * 1000.0;
                    foreach (var n in DrawingStandardsRules.AuditTappedHoles(holes, mat, facts.Size)) o.Notes.Add(n);
                    foreach (var n in DrawingStandardsRules.AuditSheetMetal(facts, cat)) o.Notes.Add(n);
                    foreach (var n in DrawingStandardsRules.AuditMaterialAndSurface(cat, mat, meta, hasPrecisionFit, maxSizeMm)) o.Notes.Add(n);
                }

                // 扫描图纸纸面范围（0..sheetW, 0..sheetH）内的文字及背景页引线显示文本，校验是否存在「错误: 没有参考」
                if (sheet1 != null) {
                    var sheetTexts = CollectInBoundsSheetTexts(sheet1, opt != null && opt.Save);
                    foreach (var issue in DrawingStandardsRules.AuditSheetTexts(sheetTexts, cat, mat)) {
                        o.Notes.Add(issue);
                    }
                }
            } catch (Exception ex) {
                Log.Write("DrawingStandardsAudit", ex);
            }
        }

        static List<string> CollectInBoundsSheetTexts(D.Sheet sheet, bool includeSavedBlockOccurrences = false){
            var texts = new List<string>();
            if (sheet == null) return texts;
            double sw = 0.420, sh = 0.297;
            try { sw = sheet.SheetSetup.SheetWidth; sh = sheet.SheetSetup.SheetHeight; } catch { }
            CollectFromOneSheet(sheet, sw, sh, texts, includeSavedBlockOccurrences);
            // 同步扫描背景页上所有实际渲染出的 TextBoxes、属性球标及纸面内的标题栏图块（排除越出纸面外的公差查询参考块）
            try {
                var bg = sheet.Background;
                if (bg != null) {
                    CollectFromOneSheet(bg, sw, sh, texts, includeSavedBlockOccurrences);
                }
            } catch { }
            return texts;
        }

        static void CollectFromOneSheet(D.Sheet s, double sw, double sh, List<string> texts, bool includeBlockOccurrences){
            if (s == null) return;
            try {
                var tbs = (S.TextBoxes)s.TextBoxes;
                for (int i = 1; i <= tbs.Count; i++) {
                    try {
                        var tb = tbs.Item(i);
                        double a, b, c, d; tb.Range(out a, out b, out c, out d);
                        double cx = (a + c) * 0.5, cy = (b + d) * 0.5;
                        if (cx < -0.002 || cx > sw + 0.002 || cy < -0.002 || cy > sh + 0.002) continue;
                        string t = (tb.Text ?? "").Trim();
                        if (t.Length > 0) texts.Add(t);
                    } catch { }
                }
            } catch { }
            try {
                var bs = (S.Balloons)s.Balloons;
                for (int i = 1; i <= bs.Count; i++) {
                    try {
                        var bl = bs.Item(i);
                        double a, b, c, d; bl.Range(out a, out b, out c, out d);
                        double cx = (a + c) * 0.5, cy = (b + d) * 0.5;
                        if (cx < -0.002 || cx > sw + 0.002 || cy < -0.002 || cy > sh + 0.002) continue;
                        string disp = "";
                        try { disp = (bl.BalloonDisplayedText ?? "").Trim(); } catch { }
                        if (disp.Length == 0) try { disp = (bl.BalloonText ?? "").Trim(); } catch { }
                        if (disp.Length > 0) texts.Add(disp);
                    } catch { }
                }
            } catch { }
            try {
                var trs = (S.TechnicalRequirements)s.TechnicalRequirements;
                for (int i = 1; i <= trs.Count; i++) {
                    try {
                        var tr = trs.Item(i);
                        double ox, oy, oz; tr.GetOrigin(out ox, out oy, out oz);
                        if (ox < -0.005 || ox > sw + 0.005 || oy < -0.005 || oy > sh + 0.005) continue;
                        try {
                            string title = (tr.GetDisplayedTitle() ?? "").Trim();
                            if (title.Length > 0) texts.Add(title);
                        } catch { }
                        try {
                            var raw = tr.GetDisplayedDetails();
                            var arr = raw as Array;
                            if (arr != null) {
                                foreach (object item in arr) {
                                    string line = Convert.ToString(item) ?? "";
                                    if (line.Trim().Length > 0) texts.Add(line.Trim());
                                }
                            } else if (raw != null) {
                                string line = Convert.ToString(raw) ?? "";
                                if (line.Trim().Length > 0) texts.Add(line.Trim());
                            }
                        } catch { }
                    } catch { }
                }
            } catch { }
            if (includeBlockOccurrences) {
                CollectBlockOccurrenceTexts(s.BlockOccurrences, sw, sh, true, 0, texts);
            }
        }

        static void CollectBlockOccurrenceTexts(D.BlockOccurrences occs, double sw, double sh, bool checkBounds, int depth, List<string> texts){
            if (occs == null || depth > 4) return;
            try {
                for (int o = 1; o <= occs.Count; o++) {
                    try {
                        var occ = occs.Item(o);
                        if (checkBounds) {
                            double ox0, oy0, ox1, oy1;
                            occ.Range(out ox0, out oy0, out ox1, out oy1);
                            double ocx = (ox0 + ox1) * 0.5, ocy = (oy0 + oy1) * 0.5;
                            if (ocx < -0.002 || ocx > sw + 0.002 || ocy < -0.002 || ocy > sh + 0.002) continue;
                        }
                        try {
                            var blos = occ.BlockLabelOccurrences;
                            if (blos != null) {
                                for (int i = 1; i <= blos.Count; i++) {
                                    string disp = "";
                                    try { disp = (blos.Item(i).DisplayedText ?? "").Trim(); } catch { }
                                    if (disp.Length > 0 && !disp.StartsWith("%{", StringComparison.Ordinal)) texts.Add(disp);
                                }
                            }
                        } catch { }
                        var views = occ.Block.Views;
                        for (int v = 1; v <= views.Count; v++) {
                            var bv = views.Item(v);
                            try {
                                var btbs = (S.TextBoxes)bv.TextBoxes;
                                for (int i = 1; i <= btbs.Count; i++) {
                                    string t = (btbs.Item(i).Text ?? "").Trim();
                                    if (t.Length > 0 && !t.StartsWith("%{", StringComparison.Ordinal)) texts.Add(t);
                                }
                            } catch { }
                            try {
                                var bbs = (S.Balloons)bv.Balloons;
                                for (int i = 1; i <= bbs.Count; i++) {
                                    string disp = "";
                                    try { disp = (bbs.Item(i).BalloonDisplayedText ?? "").Trim(); } catch { }
                                    if (disp.Length > 0 && !disp.StartsWith("%{", StringComparison.Ordinal)) texts.Add(disp);
                                }
                            } catch { }
                            try {
                                CollectBlockOccurrenceTexts(bv.BlockOccurrences, sw, sh, false, depth + 1, texts);
                            } catch { }
                        }
                    } catch { }
                }
            } catch { }
        }

        // 4. 钣金件同步导出 1:1 纯展开轮廓 DXF（同名同目录，仅在启用 opt.ExportSheetMetalDxf 时执行）
        static void TryExportSheetMetalDxf(object model, string targetDftPath, DrawingOptions opt, DrawingOutcome o){
            if (opt == null || !opt.ExportSheetMetalDxf || model == null) return;
            var psm = model as P.SheetMetalDocument;
            if (psm == null) return;
            try {
                int flatCount = 0;
                try { flatCount = psm.FlatPatternModels.Count; } catch { }
                if (flatCount == 0) {
                    o.Notes.Add("DXF 钣金件尚未建立展平模型，未能导出 1:1 展开 DXF（请先在三维中执行「展平」）");
                    return;
                }
                string dxfPath = Path.ChangeExtension(targetDftPath, ".dxf");
                string dxfDir = Path.GetDirectoryName(dxfPath);
                if (!string.IsNullOrEmpty(dxfDir) && !Directory.Exists(dxfDir)) Directory.CreateDirectory(dxfDir);
                bool exported = false;
                try {
                    psm.Models.SaveAsFlatDXFEx(dxfPath, null, null, null, true);
                    exported = File.Exists(dxfPath);
                } catch {
                    try {
                        ((dynamic)psm.Models).SaveAsFlatDXFEx(dxfPath, Type.Missing, Type.Missing, Type.Missing, true);
                        exported = File.Exists(dxfPath);
                    } catch (Exception ex2) {
                        o.Notes.Add("DXF 钣金展开导出失败：" + ex2.Message);
                        Log.Write("DrawingExportSheetDxf", ex2);
                        return;
                    }
                }
                if (exported) o.Notes.Add("DXF 已同步导出 1:1 钣金展开轮廓：" + Path.GetFileName(dxfPath));
                else o.Notes.Add("DXF 钣金展开导出未生成文件，请检查展平状态");
            } catch (Exception ex) {
                o.Notes.Add("DXF 钣金展开导出异常：" + ex.Message);
                Log.Write("DrawingExportSheetDxf", ex);
            }
        }
    }
}
